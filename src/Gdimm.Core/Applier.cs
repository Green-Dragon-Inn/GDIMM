using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

public static class Applier
{
    /// <summary>Which drive a folder is on, and how much is free there; null when that can't be known. The tests put their own in.</summary>
    internal static Func<string, (string Drive, long Free)?> DriveOf { get; set; } = RealDrive;

    internal static (string Drive, long Free)? RealDrive(string folder)
    {
        try
        {
            while (!Directory.Exists(folder)) folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException();
            var drive = new DriveInfo(folder);
            if (drive.TotalSize <= 0) return null;      // some network and FUSE folders say nothing: not known, so not checked
            var free = drive.AvailableFreeSpace;
            // Linux doesn't say which drive a folder is on; two folders where the same is free of the same are on one
            return (OperatingSystem.IsWindows() ? drive.Name : $"{drive.TotalSize}/{free}", free);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Stops when a drive has too little room for what Apply writes. It goes through the files in Apply's own order: a new
    /// file is whole beside the old one before the old one goes. So a full drive doesn't keep anybody from taking mods out.
    /// What a plugin builds counts by what it replaces only: it lies on the drive already when it is put in place.
    /// </summary>
    static void CheckRoom(GameContext ctx, Plan plan)
    {
        var drives = new Dictionary<string, (string Folder, long Free, long Used, long Most)>();
        var driveOfRoot = new Dictionary<string, string?>();
        void Write(string root, long bytes)
        {
            if (!driveOfRoot.TryGetValue(root, out var drive))
            {
                var folder = ctx.RootDir(root, out _);
                var found = folder is null ? null : DriveOf(folder);
                driveOfRoot[root] = drive = found?.Drive;
                if (found is { } f) drives.TryAdd(f.Drive, (folder!, f.Free, 0, 0));
            }
            if (drive is null) return;
            var (at, free, used, most) = drives[drive];
            used += Math.Sign(bytes) * ((Math.Abs(bytes) + 4095) / 4096 * 4096);      // files take whole blocks
            drives[drive] = (at, free, used, Math.Max(most, used));
        }
        var saved = new HashSet<string>();
        foreach (var action in plan.Actions)
        {
            if (action.BackupFirst is { } original && saved.Add(original.Sha256) && !File.Exists(GameState.BackupFile(ctx, original.Sha256))) Write("game", original.Size);
            if (action.Source is not Made) Write(action.Target.Root, Planner.SizeOf(action.Source));
            if (new FileInfo(action.AbsPath) is { Exists: true } old) Write(action.Target.Root, -old.Length);
        }
        var full = drives.Values.Where(d => d.Most > d.Free).Select(d => $"Apply needs {ByteSize.Of(d.Most)} on the drive of {d.Folder}, and {ByteSize.Of(d.Free)} is free.").ToList();
        if (full.Count > 0) throw new GdimmException($"There isn't enough room. {string.Join(" ", full)} Nothing in the game was changed.");
    }

    internal static bool IsDiskFull(Exception e) =>
        e is IOException && (OperatingSystem.IsWindows() ? (e.HResult & 0xFFFF) is 39 or 112 : e.HResult == 28 || e.HResult == (OperatingSystem.IsMacOS() ? 69 : 122));      // no space left; quota used up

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
        // loading the state clears away the journal of an Apply that was cut short. One that is still there is being written by another GDIMM
        if (File.Exists(GameState.JournalFile(ctx))) throw new GdimmException($"Another GDIMM (a window, or the command line) is applying mods to {ctx.Game.Name} right now. Wait until it is done, then try again.");

        var originals = Path.Combine(ctx.StateDir, "originals");
        try
        {
            CheckRoom(ctx, plan);
            state.Prefix = ctx.PrefixDir;
            Directory.CreateDirectory(originals);
            if (OperatingSystem.IsWindows()) File.SetAttributes(ctx.StateDir, File.GetAttributes(ctx.StateDir) | FileAttributes.Hidden);
            // originals that no file of the game holds as such (settings the game saved, without the mods' values): kept before any record names them
            foreach (var (sha, data) in plan.NewOriginals)
                if (!File.Exists(GameState.BackupFile(ctx, sha))) AtomicFile.WriteAllBytes(GameState.BackupFile(ctx, sha), data);
            // keeps the journal in use until the state is saved: another GDIMM that looks at the game doesn't take this for an Apply that was cut short
            using var busy = new FileStream(GameState.JournalFile(ctx), FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);
            using (var journal = new StreamWriter(new FileStream(GameState.JournalFile(ctx), FileMode.Append, FileAccess.Write, FileShare.Read)))
            {
                void Log(JsonObject line)
                {
                    journal.WriteLine(line.ToJsonString());
                    journal.Flush();
                }
                if (ctx.PrefixDir is not null) Log(new JsonObject { ["prefix"] = ctx.PrefixDir });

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

                if (builtFiles.Count > 0) CheckRoom(ctx, plan);      // again, now that what was built has taken its room

                var done = 0;
                foreach (var planned in plan.Actions)
                {
                    // a built file's hash is known only now: its record gets it before anything is written down
                    var action = planned.Source is Made toPlace && builtFiles[(toPlace.Group, toPlace.Output)] is var ready
                        ? planned with { NewEntry = planned.NewEntry! with { DeployedSha = ready.Sha, DeployedSize = ready.Size } }
                        : planned;
                    progress?.Invoke($"{++done}/{plan.Actions.Count}  {action.Target}");
                    var mode = AtomicFile.ModeOf(action.AbsPath);
                    var known = state.Files.GetValueOrDefault(action.Key)?.Original;
                    if (action.NewEntry?.Original is { } kept)
                        action = action with { NewEntry = action.NewEntry with { Original = kept with { Mode = action.BackupFirst is not null ? mode : kept == known ? known.Mode : null } } };
                    // a file that is put back gets its own permissions again, any other those of the file it replaces
                    mode = action.NewEntry is null ? known?.Mode ?? mode : mode ?? action.NewEntry.Original?.Mode;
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
                        foreach (var created in CreateParents(ctx, action.Target.Root, action.AbsPath))      // each is named before it is made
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
                                using (var source = new MemoryStream(memory.Data, writable: false)) written = CopyHashed(source, tmp);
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
                            throw new GdimmException(action.Source switch
                            {
                                InPackage damaged => $"{damaged.Package.Label} is damaged ('{damaged.File.Path}' is not what its index says). Add the mod's file again.",
                                InMemory => $"{action.Target} was not written: its new contents are not what was planned. A plugin changed data it was only given to read. Tell the plugin's author.",
                                _ => $"The saved original of {action.Target} is damaged. Use Steam's \"Verify integrity of game files\", then Apply again.",
                            });
                        }
                        AtomicFile.SetMode(tmp, mode);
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
                else state.Files[key] = entry.Original is { } same && state.Files.GetValueOrDefault(key)?.Original is { } before && same == before ? entry with { Original = before } : entry;
            }
            foreach (var key in plan.Executables)
                if (state.Files.TryGetValue(key, out var program) && ctx.Resolve(new TargetPath(program.Root, program.Rel)) is var path && AtomicFile.ModeOf(path) is { } mode)
                {
                    AtomicFile.SetMode(path, AtomicFile.Runnable(mode));
                    state.Files[key] = program with { CantRun = AtomicFile.ModeOf(path) is { } now && AtomicFile.Runnable(now) != now };
                }

            if (ctx.PrefixDir is { } prefix && File.Exists(Path.Combine(prefix, "user.reg")))
            {
                // who needs what is written down first: cut short between the two, the next Apply still knows what was there before
                var book = OverrideBook.Load(prefix);
                var edits = plan.OverrideEdits.Where(e => plan.NewOverrides.ContainsKey(e.Dll) || book.Others(e.Dll, ctx).Count == 0).ToList();
                book.Settle(prefix, ctx, plan.NewOverrides, state.Overrides);
                if (edits.Count > 0)
                {
                    progress?.Invoke("Wine settings");
                    WineReg.Apply(Path.Combine(prefix, "user.reg"), edits);
                }
            }
            state.Overrides.Clear();
            foreach (var (dll, entry) in plan.NewOverrides) state.Overrides[dll] = entry;

            state.Applied = [.. plan.NewApplied];
            state.BuildId = ctx.BuildId;
            state.Save(ctx);
            busy.Dispose();
            Finish(ctx, state);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // what was done so far is recorded, so the next Apply (or All off) carries on from here
            foreach (var action in plan.Actions) GameState.Discard(action.AbsPath + ".gdimm-new");
            GameState.RemoveUnfinished(ctx);
            try { Finish(ctx, state, keepEverything: true); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            var hint = e is UnauthorizedAccessException
                ? OperatingSystem.IsWindows()
                    ? " Windows didn't allow the change. If the game is in a protected folder (like C:\\Program Files), start GDIMM with \"Run as administrator\"."
                    : " You don't have permission to change that folder."
                : IsDiskFull(e) ? " The drive is full: make room on it."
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
            state.RemoveEmptyDirs(ctx, state.CreatedDirs);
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
            yield return root + ":" + Path.GetRelativePath(rootDir, create).Replace('\\', '/');
            Directory.CreateDirectory(create);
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
