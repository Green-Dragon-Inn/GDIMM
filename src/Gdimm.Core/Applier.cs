using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

public static class Applier
{
    /// <summary>
    /// Makes the game match the plan. Before a file of the game is touched, it is saved; every file is replaced in one step;
    /// and each step is written down first, so a run that is cut short can be picked up or undone.
    /// </summary>
    public static void Execute(Plan plan, GameState state, HashCache hashes, Action<string>? progress = null)
    {
        var ctx = plan.Context;
        if (!plan.CanApply) throw new GdimmException(PlanReport.Brief(plan));
        if (plan.NothingToDo) return;
        var running = ctx.RunningProcesses();
        if (running.Count > 0) throw new GdimmException($"Close {ctx.Game.Name} first ({string.Join(", ", running)} is running). Its files can't be changed while it runs.");

        var originals = Path.Combine(ctx.StateDir, "originals");
        try
        {
            Directory.CreateDirectory(originals);
            if (OperatingSystem.IsWindows()) File.SetAttributes(ctx.StateDir, File.GetAttributes(ctx.StateDir) | FileAttributes.Hidden);
            // originals that no file of the game holds as such (settings the game saved, without the mods' values): kept before any record names them
            foreach (var (sha, data) in plan.NewOriginals)
                if (!File.Exists(GameState.BackupFile(ctx, sha))) AtomicFile.WriteAllBytes(GameState.BackupFile(ctx, sha), data);
            using (var journal = new StreamWriter(new FileStream(GameState.JournalFile(ctx), FileMode.Append, FileAccess.Write, FileShare.Read)))
            {
                void Log(JsonObject line)
                {
                    journal.WriteLine(line.ToJsonString());
                    journal.Flush();
                }

                // what plugins build is built first, all of it, beside the game: the game's own files are still as they were
                // then, so the plugin reads what it was promised, and a plugin that fails has changed nothing
                var building = Path.Combine(ctx.StateDir, "building");
                var builtFiles = new Dictionary<(BuildGroup Group, string Output), (string Path, string Sha, long Size)>();
                foreach (var group in plan.Actions.Select(a => a.Source).OfType<Made>().Select(m => m.Group).Distinct())
                {
                    progress?.Invoke($"The plugin {group.PluginName} is building {group.Writes.Count} file{(group.Writes.Count == 1 ? "" : "s")} from {group.Job.Files.Count}");
                    if (builtFiles.Count == 0)
                    {
                        if (Directory.Exists(building)) Directory.Delete(building, recursive: true);
                        Directory.CreateDirectory(building);
                    }
                    using var output = new BuildOutput(building, builtFiles.Count, group.Writes);
                    try
                    {
                        group.Builder.Build(group.Name, group.Job, output);
                    }
                    catch (Exception e)
                    {
                        output.Dispose();
                        Directory.Delete(building, recursive: true);
                        throw new GdimmException((e is GdimmException ? BuildOutput.Mistake(group.PluginName, e.Message) : $"The plugin {group.PluginName} couldn't build the game's files: {e.Message}") + " Nothing in the game was changed.");
                    }
                    output.Dispose();
                    foreach (var file in group.Writes)
                    {
                        if (output.PathOf(file) is not { } made)
                        {
                            Directory.Delete(building, recursive: true);
                            throw new GdimmException(BuildOutput.Mistake(group.PluginName, $"its Plan names {file} in Writes, but its Build didn't write it") + " Nothing in the game was changed.");
                        }
                        builtFiles[(group, file)] = (made, Hashing.Sha256File(made), new FileInfo(made).Length);
                    }
                }

                var done = 0;
                foreach (var planned in plan.Actions)
                {
                    // a built file's hash is known only now: its record gets it before anything is written down
                    var action = planned.Source is Made toPlace && builtFiles[(toPlace.Group, toPlace.Output)] is var ready
                        ? planned with { NewEntry = planned.NewEntry! with { DeployedSha = ready.Sha, DeployedSize = ready.Size } }
                        : planned;
                    progress?.Invoke($"{++done}/{plan.Actions.Count}  {action.Target}");
                    if (action.BackupFirst is { } original)
                    {
                        var backup = GameState.BackupFile(ctx, original.Sha256);
                        if (!File.Exists(backup))
                        {
                            using (var source = File.OpenRead(action.AbsPath))
                                if (CopyHashed(source, backup + ".gdimm-new") != original.Sha256)
                                {
                                    File.Delete(backup + ".gdimm-new");
                                    throw new GdimmException($"{action.Target} changed while GDIMM was working. Is the game or Steam updating it? Nothing was lost; try again.");
                                }
                            File.Move(backup + ".gdimm-new", backup, overwrite: true);
                        }
                    }
                    var line = new JsonObject { ["key"] = action.Key, ["entry"] = action.NewEntry?.ToJson() };
                    if (action.NewEntry is null) line["back_to"] = Planner.ShaOf(action.Source);      // not always the original on record: see NewOriginals
                    Log(line);

                    if (action.Source is Absent)
                    {
                        AtomicFile.MakeWritable(action.AbsPath);
                        File.Delete(action.AbsPath);
                    }
                    else
                    {
                        foreach (var created in CreateParents(ctx, action.Target.Root, action.AbsPath))
                        {
                            Log(new JsonObject { ["created_dir"] = created });
                            if (!state.CreatedDirs.Contains(created)) state.CreatedDirs.Add(created);
                        }
                        var tmp = action.AbsPath + ".gdimm-new";
                        var wanted = Planner.ShaOf(action.Source);
                        string written;
                        switch (action.Source)
                        {
                            case Made made:
                                // it lies beside the game already, on the same drive: it is moved, not copied
                                (tmp, written) = (builtFiles[(made.Group, made.Output)].Path, action.NewEntry!.DeployedSha);
                                wanted = written;
                                break;
                            case InMemory memory:
                                File.WriteAllBytes(tmp, memory.Data);
                                written = memory.Sha;
                                break;
                            case InPackage package:
                                using (var source = package.Package.OpenFile(package.File.Path)) written = CopyHashed(source, tmp);
                                break;
                            case InBackup backup:
                                using (var source = File.OpenRead(GameState.BackupFile(ctx, backup.Sha))) written = CopyHashed(source, tmp);
                                break;
                            default:
                                throw new InvalidOperationException();
                        }
                        if (written != wanted)
                        {
                            File.Delete(tmp);
                            throw new GdimmException(action.Source is InPackage damaged
                                ? $"{damaged.Package.Label} is damaged ('{damaged.File.Path}' is not what its index says). Add the mod's file again."
                                : $"The saved original of {action.Target} is damaged. Use Steam's \"Verify integrity of game files\", then Apply again.");
                        }
                        AtomicFile.MakeWritable(action.AbsPath);
                        File.Move(tmp, action.AbsPath, overwrite: true);
                    }
                    hashes.Forget(action.AbsPath);
                    if (action.Source is Made) hashes.Remember(action.AbsPath, action.NewEntry!.DeployedSha);      // a data file is big: not read a third time to know its hash
                    if (action.NewEntry is null) state.Files.Remove(action.Key);
                    else state.Files[action.Key] = action.NewEntry;
                }
                if (Directory.Exists(building)) Directory.Delete(building, recursive: true);
            }

            foreach (var (key, entry) in plan.EntryUpdates)
            {
                if (entry is null) state.Files.Remove(key);
                else state.Files[key] = entry;
            }

            if (plan.OverrideEdits.Count > 0)
            {
                progress?.Invoke("Wine settings");
                WineReg.Apply(Path.Combine(ctx.PrefixDir!, "user.reg"), plan.OverrideEdits);
            }
            state.Overrides.Clear();
            foreach (var (dll, entry) in plan.NewOverrides) state.Overrides[dll] = entry;

            state.Applied = [.. plan.NewApplied];
            state.BuildId = ctx.BuildId;
            Finish(ctx, state);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // what was done so far is recorded, so the next Apply (or All off) carries on from here
            try { Finish(ctx, state, keepEverything: true); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            var hint = e is UnauthorizedAccessException
                ? OperatingSystem.IsWindows()
                    ? " Windows didn't allow the change. If the game is in a protected folder (like C:\\Program Files), start GDIMM with \"Run as administrator\"."
                    : " You don't have permission to change that folder."
                : " Is the game still running, or is another program using the file?";
            throw new GdimmException($"Apply stopped: {e.Message}{hint} No file is half-written; press Apply to carry on, or All off to go back.");
        }
    }

    static void Finish(GameContext ctx, GameState state, bool keepEverything = false)
    {
        var journal = GameState.JournalFile(ctx);
        if (!keepEverything)
        {
            // folders the manager made, once they are empty again
            foreach (var created in state.CreatedDirs.OrderByDescending(d => d.Length).ToList())
            {
                var split = created.IndexOf(':');
                var root = ctx.RootDir(created[..split], out _);
                if (root is null) continue;
                var dir = Path.Combine(root, created[(split + 1)..]);
                if (!Directory.Exists(dir)) state.CreatedDirs.Remove(created);
                else if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                    state.CreatedDirs.Remove(created);
                }
            }
            // originals nobody needs any more
            var originals = Path.Combine(ctx.StateDir, "originals");
            var needed = state.Files.Values.Where(f => f.Original is not null).Select(f => f.Original!.Sha256).ToHashSet();
            if (Directory.Exists(originals))
                foreach (var file in Directory.EnumerateFiles(originals))
                    if (!needed.Contains(Path.GetFileName(file))) File.Delete(file);
        }
        if (state.IsEmpty && !keepEverything)
        {
            // back to the normal game: leave nothing behind
            if (File.Exists(journal)) File.Delete(journal);
            if (Directory.Exists(ctx.StateDir)) Directory.Delete(ctx.StateDir, recursive: true);
            return;
        }
        state.Save(ctx);
        if (File.Exists(journal)) File.Delete(journal);
    }

    static IEnumerable<string> CreateParents(GameContext ctx, string root, string absPath)
    {
        var rootDir = ctx.RootDir(root, out _)!;
        var missing = new List<string>();
        var dir = Path.GetDirectoryName(absPath)!;
        while (!Directory.Exists(dir) && dir.Length > rootDir.Length)
        {
            missing.Add(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
        missing.Reverse();
        foreach (var create in missing)
        {
            Directory.CreateDirectory(create);
            yield return root + ":" + Path.GetRelativePath(rootDir, create).Replace('\\', '/');
        }
    }

    static string CopyHashed(Stream source, string destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[1 << 20];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
            output.Flush(true);
        }
        return Hex.Of(hash.GetHashAndReset());
    }
}

/// <summary>Where a plugin writes what it builds: files beside the game, in the manager's own folder, until Apply moves them into place.</summary>
sealed class BuildOutput(string dir, int first, IReadOnlyList<string> writes) : Gdimm.Plugins.IBuildOutput, IDisposable
{
    /// <summary>A plugin broke a rule of building: whose mistake it is and which rule, in a sentence a player can pass on.</summary>
    internal static string Mistake(string plugin, string rule) => $"The plugin {plugin} has a mistake that its author has to fix: {rule}.";

    readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Stream> _open = [];

    public Stream Create(string gameFile)
    {
        var name = PathRules.Normalize(gameFile, gameFile);
        if (!writes.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new GdimmException($"its Build writes {gameFile}, which its Plan didn't name in Writes");
        if (_paths.ContainsKey(name)) throw new GdimmException($"its Build creates {gameFile} twice");
        var path = Path.Combine(dir, (first + _paths.Count) + ".built");
        _paths[name] = path;
        var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        _open.Add(stream);
        return stream;
    }

    public string? PathOf(string gameFile) => _paths.GetValueOrDefault(gameFile);

    public void Dispose()
    {
        foreach (var stream in _open) stream.Dispose();
        _open.Clear();
    }
}
