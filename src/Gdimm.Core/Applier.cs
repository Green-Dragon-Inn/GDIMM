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
    static void CheckRoom(GameContext ctx, Plan plan, GameState state)
    {
        var drives = new Dictionary<string, (string Folder, long Free, long Used, long Most)>();
        var driveOfRoot = new Dictionary<string, string?>();
        // a root, or the whole path of the folder that one was before
        static string Place(FileAction action) => action.Left?.Folder ?? action.Target.Root;
        string? FolderOf(string root) => Path.IsPathRooted(root) ? root : ctx.RootDir(root, out _);
        void Write(string root, long bytes)
        {
            if (!driveOfRoot.TryGetValue(root, out var drive))
            {
                var folder = root == Aside ? plan.SetAsideDir : FolderOf(root);
                var found = folder is null ? null : DriveOf(folder);
                driveOfRoot[root] = drive = found?.Drive;
                if (found is { } f) drives.TryAdd(f.Drive, (folder!, f.Free, 0, 0));
            }
            if (drive is null) return;
            var (at, free, used, most) = drives[drive];
            used += Math.Sign(bytes) * ((Math.Abs(bytes) + 4095) / 4096 * 4096);      // files take whole blocks
            drives[drive] = (at, free, used, Math.Max(most, used));
        }
        var toKeep = 0L;
        // an original on the game's own drive is saved and put back by its name alone: that takes no room, and frees none
        var links = OneDrive.KnowsLinks(ctx.GameDir);
        var home = DriveOf(ctx.GameDir)?.Drive;
        bool OnHome(string root) => root == "game" || home is not null && FolderOf(root) is { } folder && DriveOf(folder)?.Drive == home;
        bool ByName(string root) => links && OnHome(root);      // moving back needs no second name, so any drive can do that
        var shared = SharedOriginals(plan, state);
        // what is kept for the player is moved where it can be, and copied to another drive
        var asideIsHome = home is not null && DriveOf(plan.SetAsideDir)?.Drive == home;
        // these are moved, and what goes by its name alone leaves no room behind
        var byNameOnly = plan.Actions.Where(a => a.From is not null).Select(a => a.From!.Value.Key).ToHashSet();
        if (asideIsHome) byNameOnly.UnionWith(plan.Aside.Select(a => a.File.Key));
        else
            foreach (var (_, file) in plan.Aside)
            {
                Write(Aside, file.Original!.Size);
                toKeep += file.Original.Size;
            }
        foreach (var (file, needed) in plan.Dropped.Zip(StillNeeded(plan, state)))
            if (needed || !asideIsHome)
            {
                Write(Aside, file.Original!.Size);
                toKeep += file.Original.Size;
            }
        var saved = new HashSet<string>();
        foreach (var action in plan.Actions)
        {
            var byName = false;
            if (action.BackupFirst is { } original && saved.Add(original.Sha256) && !GameState.IsSaved(ctx, original.Sha256))
            {
                byName = ByName(Place(action));
                if (!byName) Write("game", original.Size);
            }
            if (action.Source is not Made && action.From is null && !(action.Source is InBackup back && !shared.Contains(back.Sha) && OnHome(Place(action)))) Write(Place(action), Planner.SizeOf(action.Source));
            if (!byName && !byNameOnly.Contains(action.Key) && new FileInfo(action.AbsPath) is { Exists: true } old) Write(Place(action), -old.Length);
        }
        var full = drives.Values.Where(d => d.Most > d.Free).Select(d => $"Apply needs {ByteSize.Of(d.Most)} on the drive of {d.Folder}, and {ByteSize.Of(d.Free)} is free.").ToList();
        if (full.Count == 0) return;
        var aside = driveOfRoot.GetValueOrDefault(Aside) is { } its && drives[its] is var d2 && d2.Most > d2.Free ? " " + RoomToKeep(plan, toKeep) : "";
        throw new GdimmException($"There isn't enough room. {string.Join(" ", full)}{aside} Nothing in the game was changed.");
    }

    const string Aside = "set aside";      // no root has a space in its name

    /// <summary>What helps when originals can't be kept for the player: without this nobody would know how to get the mods out again.</summary>
    static string RoomToKeep(Plan plan, long bytes) =>
        $"{ByteSize.Of(bytes)} of it is for files that are kept for you in {plan.SetAsideDir}. Make room on that drive, or look through that folder: " +
        "what is in it is yours to delete, and GDIMM never does. Then this goes on.";

    /// <summary>For each of plan.Dropped in turn: whether something else needs the same saved original, now or after this Apply.</summary>
    static IEnumerable<bool> StillNeeded(Plan plan, GameState state)
    {
        var after = plan.Actions.Select(a => a.NewEntry?.Original?.Sha256).Concat(plan.EntryUpdates.Values.Select(e => e?.Original?.Sha256)).OfType<string>().Concat(plan.NewOriginals.Keys).ToHashSet();
        for (var i = 0; i < plan.Dropped.Count; i++)
        {
            var sha = plan.Dropped[i].Original!.Sha256;
            var done = plan.Dropped.Take(i + 1).Select(f => f.Key).ToHashSet();
            yield return plan.NotBack.Contains(plan.Dropped[i].Key) || after.Contains(sha) || plan.Dropped.Skip(i + 1).Any(f => f.Original!.Sha256 == sha) || state.Recorded.Any(f => f.Original?.Sha256 == sha && !done.Contains(f.Key));
        }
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
        // loading the state clears away the journal of an Apply that was cut short. One that is there now is being written by another GDIMM, and
        // whatever else has come into the manager's own folder since is no more to be used than it was then
        var key = state.Key ?? throw new InvalidOperationException("the record has to be read first");
        var record = Records.Look(ctx, key);
        if (record.Problem is { } problem) throw problem;
        if (record.Busy || record.Lines.Count > 0) throw Records.InUse(ctx);

        // looked at again, here and before each file: a folder can have become a link since the plan was made
        void KeepOut(FileAction action)
        {
            // what was left where a folder was before is looked at when its turn comes: it never stops the others
            if (action.Left is not null) return;
            KeepClear(action.AbsPath, plan.OffLimits, ctx, action.Target);
            if (plan.OffLimits.Why(action.AbsPath) is { } why)
            {
                // what an older manager let a mod put there is taken away, as long as it is still that
                if (action is { NewEntry: null, Source: Absent } && hashes.Of(action.AbsPath)?.Sha is var there && (there is null || there == state.Files.GetValueOrDefault(action.Key)?.DeployedSha)) return;
                throw new GdimmException(action.NewEntry is not null ? $"{action.Target} is off limits to mods: {why}. It was not written." : $"{action.Target} can't be put back: {why}. It was not changed. Look again, then apply.");
            }
            string? program = null;
            try { if (Planner.Outside(action.Target, action.AbsPath, action.Source, state, ctx)) program = Planner.ProgramIn(action.Target, action.Source, ctx); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // then it can't be written either, and that says why
            if (program is not null) throw new GdimmException($"{action.Target} is {program}, and GDIMM puts none outside the game's folder. It was not written.{Planner.BehindLink(action.Target)}");
        }
        foreach (var action in plan.Actions) KeepOut(action);

        using var open = Package.KeepOpen(plan.Actions.SelectMany(a => a.Source switch { InPackage p => [p.Package], Made m => m.Group.Mods.Select(g => g.Package), _ => (IEnumerable<Package>)[] }));
        var originals = Path.Combine(ctx.StateDir, "originals");
        try
        {
            CheckRoom(ctx, plan, state);
            state.Prefix = ctx.PrefixDir;
            foreach (var root in Moved.Roots)
                if (ctx.RootDir(root, out _) is { } now) state.Roots[root] = now;
            // what lies where the player's folders were is on record as that before the new places get files of the same names
            if (state.LeftBehind.Count > 0) state.Save(ctx);
            SafeFile.Folder(ctx.StateDir);
            SafeFile.Folder(originals);
            if (OperatingSystem.IsWindows()) File.SetAttributes(ctx.StateDir, File.GetAttributes(ctx.StateDir) | FileAttributes.Hidden);
            // originals that no file of the game holds as such (settings the game saved, without the mods' values): kept before any record names them
            foreach (var (sha, data) in plan.NewOriginals)
                if (GameState.ReadSaved(ctx, sha) is null) AtomicFile.WriteAllBytes(GameState.BackupFile(ctx, sha), data);
            // keeps the journal in use until the state is saved: another GDIMM that looks at the game doesn't take this for an Apply that was cut short
            using (var journal = Records.Journal.Begin(ctx, key))
            {
                void Log(JsonObject line) => journal.Log(line);
                void Sync() => journal.Sync();
                if (ctx.PrefixDir is not null) Log(new JsonObject { ["prefix"] = ctx.PrefixDir });
                Log(new JsonObject { ["roots"] = new JsonObject(state.Roots.Select(r => new KeyValuePair<string, JsonNode?>(r.Key, r.Value))) });

                // what plugins build is built first, all of it, beside the game: the game's own files are still as they were
                // then, so the plugin reads what it was promised, and a plugin that fails has changed nothing
                var building = Path.Combine(ctx.StateDir, "building");
                var builtFiles = new Dictionary<(BuildGroup Group, string Output), (string Path, string Sha, long Size)>();
                foreach (var group in plan.Actions.Select(a => a.Source).OfType<Made>().Select(m => m.Group).Distinct())
                {
                    progress?.Invoke($"The plugin {group.PluginName} is building {group.Writes.Count} file{(group.Writes.Count == 1 ? "" : "s")} from {group.Job.Files.Count}");
                    if (builtFiles.Count == 0)
                    {
                        if (SafeFile.Look(building) != Thing.Nothing) AtomicFile.DeleteFolder(building);
                        SafeFile.Folder(building);
                    }
                    using var output = new BuildOutput(building, builtFiles.Count, group.Writes);
                    try
                    {
                        group.Builder.Build(group.Name, group.Job, output);
                    }
                    catch (Exception e)
                    {
                        output.Dispose();
                        AtomicFile.DeleteFolder(building);
                        throw new GdimmException((e is GdimmException ? BuildOutput.Mistake(group.PluginName, e.Message) : $"The plugin {group.PluginName} couldn't build the game's files: {e.Message}") + " Nothing in the game was changed.");
                    }
                    output.Dispose();
                    foreach (var file in group.Writes)
                    {
                        if (output.PathOf(file) is not { } made)
                        {
                            AtomicFile.DeleteFolder(building);
                            throw new GdimmException(BuildOutput.Mistake(group.PluginName, $"its Plan names {file} in Writes, but its Build didn't write it") + " Nothing in the game was changed.");
                        }
                        builtFiles[(group, file)] = (made, Hashing.Sha256File(made), new FileInfo(made).Length);
                    }
                }

                if (builtFiles.Count > 0) CheckRoom(ctx, plan, state);      // again, now that what was built has taken its room

                KeepDropped(plan, state, hashes, progress);
                var shared = SharedOriginals(plan, state);
                var named = new HashSet<string>();      // the folders that are in the journal
                // Saves what an action replaces, and writes down what it will do. False when something had to be copied for that
                bool Prepare(ref FileAction action)
                {
                    var copied = false;
                    var known = state.Files.GetValueOrDefault(action.Key)?.Original;
                    if (action.NewEntry?.Original is { } kept)
                        action = action with { NewEntry = action.NewEntry with { Original = kept with { Mode = action.BackupFirst is not null ? AtomicFile.ModeOf(action.AbsPath) : kept == known ? known.Mode : null } } };
                    if (action.BackupFirst is { } original)
                    {
                        // one that is there already is looked at: a cut Apply can have left it as a second name of a file that was written to since
                        var backup = GameState.BackupFile(ctx, original.Sha256);
                        if (hashes.Of(backup)?.Sha != original.Sha256)
                        {
                            GameState.Discard(backup);
                            // the game's file gets a second name here and keeps its own until the mod's takes its place: nothing is copied,
                            // there is a file in the game at every moment, and it is the very same file that comes back
                            var changed = false;
                            if (OneDrive.Link(action.AbsPath, backup))
                            {
                                hashes.Carry(action.AbsPath, backup);
                                changed = hashes.Of(backup)?.Sha != original.Sha256;
                                if (changed) AtomicFile.Delete(backup);
                            }
                            else
                            {
                                copied = true;
                                using (var source = File.OpenRead(action.AbsPath)) changed = CopyHashed(source, backup + ".gdimm-new") != original.Sha256;
                                if (changed) AtomicFile.Delete(backup + ".gdimm-new");
                                else File.Move(backup + ".gdimm-new", backup, overwrite: true);
                            }
                            if (changed) throw new GdimmException($"{action.Target} changed while GDIMM was working. Is the game or Steam updating it? Nothing was lost; try again.");
                        }
                    }
                    foreach (var missing in action.Source is Absent ? [] : MissingParents(ctx, action.Target.Root, action.AbsPath))
                        if (named.Add(missing.Name)) Log(new JsonObject { ["created_dir"] = missing.Name });
                    var line = new JsonObject { ["key"] = action.Key, ["entry"] = action.NewEntry?.ToJson() };
                    if (action.NewEntry is null) line["back_to"] = Planner.ShaOf(action.Source);      // not always the original on record: see NewOriginals
                    else if (Planner.ShaOf(action.Source) is var holds && holds != action.NewEntry.DeployedSha) line["holds"] = holds;      // as the player changed it
                    Log(line);
                    if (action.From is { } before) Log(new JsonObject { ["key"] = before.Key, ["entry"] = null, ["back_to"] = "" });      // it gets another name
                    return !copied;
                }

                var done = 0;
                var (next, synced) = (0, 0);
                var ready = new Queue<FileAction>();
                while (next < plan.Actions.Count || ready.Count > 0)
                {
                    // a few at a time, because the disk takes its time for each Sync. Each file itself says whether its turn had come (GameState.Recover)
                    for (var more = ready.Count == 0; more && next < plan.Actions.Count; next++)
                    {
                        var planned = plan.Actions[next];
                        // a built file's hash is known only now: its record gets it before anything is written down
                        var coming = planned.Source is Made toPlace && builtFiles[(toPlace.Group, toPlace.Output)] is var its
                            ? planned with { NewEntry = planned.NewEntry! with { DeployedSha = its.Sha, DeployedSize = its.Size } }
                            : planned;
                        // what was copied takes room until the file it is of is replaced (CheckRoom): that one's turn is now
                        if (coming.Left is null) more = Prepare(ref coming) && ready.Count + 1 < AtOnce;
                        ready.Enqueue(coming);
                    }
                    if (synced != next)
                    {
                        Sync();
                        synced = next;
                    }
                    var action = ready.Dequeue();
                    progress?.Invoke($"{++done}/{plan.Actions.Count}  {action.Target}");
                    if (action.Left is { } left)
                    {
                        try { TakeOut(plan, action, left, shared, hashes, line => { Log(line); Sync(); }); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
                        {
                            GameState.Discard(action.AbsPath + ".gdimm-new");
                            Moved.Stays(plan, action.AbsPath, e);
                            if (left.Entry.Original is not null) plan.Kept = [.. plan.Kept, SetAside.Keep(ctx, left.Entry, plan.SetAsideDir, Moment(), needed: true, hashes)];
                        }
                        state.LeftBehind.RemoveAll(l => l.Is(left.Folder, action.Key));
                        continue;
                    }
                    KeepOut(action);
                    var mode = AtomicFile.ModeOf(action.AbsPath);
                    // a file that is put back gets its own permissions again, any other those of the file it replaces
                    mode = action.NewEntry is null ? state.Files.GetValueOrDefault(action.Key)?.Original?.Mode ?? mode : mode ?? action.NewEntry.Original?.Mode;
                    // outside the game's folder nothing gets the permission to run, and the record has no say in it
                    if (Planner.Outside(action.Target, action.AbsPath, action.Source, state, ctx)) mode = ModeOutside(action.AbsPath, ctx, action.Source);

                    var putBack = false;      // also: renamed. What is known of the file holds under its new name
                    if (action.Source is Absent)
                    {
                        if (File.Exists(action.AbsPath) || SafeFile.Look(action.AbsPath) == Thing.Link) AtomicFile.Delete(action.AbsPath);
                    }
                    else
                    {
                        // a folder of the mods' that is empty now, where this file goes
                        if (Directory.Exists(action.AbsPath)) state.RemoveEmptyDirs(ctx, state.CreatedDirs.Where(d => (d.ToLowerInvariant() + "/").StartsWith(action.Key + "/", StringComparison.Ordinal)));
                        foreach (var created in CreateParents(ctx, action.Target.Root, action.AbsPath))      // each is named before it is made
                        {
                            if (named.Add(created))
                            {
                                Log(new JsonObject { ["created_dir"] = created });
                                Sync();
                            }
                            if (!state.CreatedDirs.Contains(created)) state.CreatedDirs.Add(created);
                        }
                        // an original that nothing else needs is moved back, in one step: after a cut it is either still saved or in its place
                        putBack = action.Source is InBackup last && !shared.Contains(last.Sha) && PutBack(GameState.BackupFile(ctx, last.Sha), action.AbsPath, last.Sha, mode, hashes);
                        if (action.From is { } old && hashes.Of(old.Path)?.Sha == Planner.ShaOf(action.Source))
                        {
                            // both names are written down: after a cut the file has the one or the other
                            AtomicFile.MakeWritable(action.AbsPath);
                            putBack = OneDrive.Move(old.Path, action.AbsPath);
                            if (putBack)
                            {
                                hashes.Forget(old.Path);
                                state.Files.Remove(old.Key);
                            }
                        }
                        if (!putBack)
                        {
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
                                    using (var source = SafeFile.OpenRead(GameState.BackupFile(ctx, backup.Sha))) written = CopyHashed(source, tmp);
                                    break;
                                case OnDisk there:
                                    // it couldn't be renamed. It goes from its old name when that one's turn comes
                                    using (var source = File.OpenRead(there.Path)) written = CopyHashed(source, tmp);
                                    break;
                                default:
                                    throw new InvalidOperationException();
                            }
                            if (written != wanted)
                            {
                                AtomicFile.Delete(tmp);
                                throw new GdimmException(action.Source switch
                                {
                                    InPackage damaged => $"{damaged.Package.Label} is damaged ('{damaged.File.Path}' is not what its index says). Add the mod's file again.",
                                    InMemory => $"{action.Target} was not written: its new contents are not what was planned. A plugin changed data it was only given to read. Tell the plugin's author.",
                                    OnDisk => $"{action.Target} changed while GDIMM was working. Nothing was lost; try again.",
                                    _ => $"The saved original of {action.Target} is damaged. Use Steam's \"Verify integrity of game files\", then Apply again.",
                                });
                            }
                            AtomicFile.SetMode(tmp, mode);
                            SafeFile.MoveOver(tmp, action.AbsPath);
                        }
                    }
                    hashes.Forget(action.AbsPath);
                    if (putBack) hashes.Remember(action.AbsPath, Planner.ShaOf(action.Source));
                    if (action.Source is Made) hashes.Remember(action.AbsPath, action.NewEntry!.DeployedSha);      // a data file is big: not read a third time to know its hash
                    if (action.NewEntry is null) state.Files.Remove(action.Key);
                    else state.Files[action.Key] = action.NewEntry;
                }
                if (Directory.Exists(building)) AtomicFile.DeleteFolder(building);

                foreach (var (from, to, path, modId) in plan.Along)
                {
                    progress?.Invoke($"{from} goes along to {to}");
                    var (place, logged) = (ctx.Resolve(to), false);
                    try
                    {
                        if (plan.OffLimits.Why(place) is { } why) throw new GdimmException(why);
                        if (SafeFile.Look(place) != Thing.Nothing) throw new GdimmException($"there is something at {place} now");
                        foreach (var created in CreateParents(ctx, to.Root, place))
                        {
                            Log(new JsonObject { ["created_dir"] = created });
                            Sync();
                            if (!state.CreatedDirs.Contains(created)) state.CreatedDirs.Add(created);
                        }
                        Log(new JsonObject { ["along"] = from.Key, ["to"] = to.Key, ["mod"] = modId });
                        Sync();
                        logged = true;
                        if (Directory.Exists(path)) Directory.Move(path, place);
                        else File.Move(path, place);
                        // until all of it is done, the folder's record says whose it was before, and this whose the thing is that came into it
                        state.WentAlong.Remove(from.Key);
                        state.WentAlong[to.Key] = modId;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
                    {
                        // it is where it was: no reason to stop
                        if (logged) Log(new JsonObject { ["stays"] = from.Key });
                        // with its own name again, if it had to wait
                        if (path.EndsWith(Planner.OnItsWay, StringComparison.Ordinal) && path[..^Planner.OnItsWay.Length] is var before && !Path.Exists(before))
                            try { Directory.Move(path, before); }
                            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
                        Moved.Stays(plan, path, e);
                    }
                }

                // the journal stays open until the state is saved: another GDIMM that looks at the game doesn't take this for an Apply that was cut short
                foreach (var (file, entry) in plan.EntryUpdates)
                {
                    if (entry is null) state.Files.Remove(file);
                    else state.Files[file] = entry.Original is { } same && state.Files.GetValueOrDefault(file)?.Original is { } before && same == before ? entry with { Original = before } : entry;
                }
                foreach (var (dir, modId) in plan.NumberedDirs) state.NumberedDirs[dir] = modId;
                state.WentAlong.Clear();
                foreach (var wanted in plan.Executables)
                    if (state.Files.TryGetValue(wanted, out var program) && ctx.Resolve(new TargetPath(program.Root, program.Rel)) is var path && Planner.ReallyInGame(path, ctx) && AtomicFile.ModeOf(path) is { } mode)
                    {
                        AtomicFile.SetMode(path, AtomicFile.Runnable(mode));
                        state.Files[wanted] = program with { CantRun = AtomicFile.ModeOf(path) is { } now && AtomicFile.Runnable(now) != now };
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

                Moved.Forget(state, plan);
                state.Applied = [.. plan.NewApplied];
                state.BuildId = ctx.BuildId;
                state.Save(ctx);
            }
            Finish(ctx, state);
            if (state.IsEmpty) plan.StaysFolders = [.. state.CreatedDirs];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // what was done so far is recorded, so the next Apply (or All off) carries on from here
            foreach (var action in plan.Actions) GameState.Discard(action.AbsPath + ".gdimm-new");
            GameState.RemoveUnfinished(ctx);
            try { Finish(ctx, state, keepEverything: true); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            var hint = e is UnauthorizedAccessException
                ? OperatingSystem.IsWindows()
                    ? " Windows didn't allow the change. Close the game and whatever else may have the file open, and try again. If the game is in a protected folder (like C:\\Program Files), start GDIMM with \"Run as administrator\"."
                    : " You don't have permission to change that folder."
                : IsDiskFull(e) ? " The drive is full: make room on it."
                : " Is the game still running, or is another program using the file?";
            throw new GdimmException($"Apply stopped: {e.Message}{hint} No file is half-written; press Apply to carry on, or All off to go back.");
        }
    }

    /// <summary>Takes a mod's file out where a folder of the player's was before, and puts back what was there. It is the old file or the whole new one at every moment.</summary>
    static void TakeOut(Plan plan, FileAction action, LeftBehind left, HashSet<string> shared, HashCache hashes, Action<JsonObject> log)
    {
        var path = action.AbsPath;
        if (plan.OffLimits.Why(path) is { } why) throw new GdimmException(why);
        KeepClear(path, plan.OffLimits, plan.Context, action.Target);
        if (Planner.ProgramIn(action.Target, action.Source, plan.Context) is { } program) throw new GdimmException($"what was there before it is {program}");
        if ((hashes.Of(path)?.Sha ?? "") != left.Entry.DeployedSha) throw new GdimmException("it changed while GDIMM was working");
        log(new JsonObject { ["key"] = action.Key, ["entry"] = null, ["back_to"] = Planner.ShaOf(action.Source), ["at"] = left.Folder });
        if (action.Source is not InBackup backup) AtomicFile.Delete(path);
        else
        {
            var (mode, saved) = (ModeOutside(path, plan.Context, backup), GameState.BackupFile(plan.Context, backup.Sha));
            if (shared.Contains(backup.Sha) || !PutBack(saved, path, backup.Sha, mode, hashes))
            {
                using (var source = SafeFile.OpenRead(saved))
                    if (CopyHashed(source, path + ".gdimm-new") != backup.Sha) throw new GdimmException("the saved original of it is damaged");
                AtomicFile.SetMode(path + ".gdimm-new", mode);
                SafeFile.MoveOver(path + ".gdimm-new", path);
            }
        }
        hashes.Forget(path);
    }

    /// <summary>The permissions for a file outside the game's folder: those of the one that is there, else of the saved one, and never that to run it.</summary>
    static UnixFileMode? ModeOutside(string path, GameContext ctx, Content source) =>
        AtomicFile.NotRunnable(AtomicFile.ModeOf(path) ?? (source is InBackup saved ? AtomicFile.ModeOf(GameState.BackupFile(ctx, saved.Sha)) : null));

    /// <summary>The name of the folder for what one Apply sets aside.</summary>
    static string Moment() => DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The saved originals that more than one file needs, or that a file will need after this Apply: putting one back has to leave it where it is.</summary>
    static HashSet<string> SharedOriginals(Plan plan, GameState state) =>
    [
        .. state.Recorded.Where(f => f.Original is not null).GroupBy(f => f.Original!.Sha256).Where(g => g.Count() > 1).Select(g => g.Key),
        .. plan.Actions.Select(a => a.NewEntry?.Original?.Sha256).Concat(plan.EntryUpdates.Values.Select(e => e?.Original?.Sha256)).OfType<string>(),
        .. plan.NewOriginals.Keys,
    ];

    /// <summary>Moves a saved original back to its place. False when that can't be done in one step (another drive), or when it isn't what it should be: then it is copied, and that says what is wrong.</summary>
    static bool PutBack(string saved, string place, string sha, UnixFileMode? mode, HashCache hashes)
    {
        if (SafeFile.Look(saved) != Thing.File) return false;
        hashes.Forget(saved);      // read again: its size and time say nothing about a file that somebody else can have put there
        if (hashes.Of(saved)?.Sha != sha) return false;
        // under another name the same file is somewhere else as well, and its permissions there are nobody's to change: then a copy is made
        if (mode is not null && AtomicFile.ModeOf(saved) != mode && SafeFile.NamesOf(saved) > 1) return false;
        AtomicFile.SetMode(saved, mode);
        AtomicFile.MakeWritable(place);
        return OneDrive.Move(saved, place);
    }

    /// <summary>
    /// Before anything in the game changes: the originals that nothing will put back are kept for the player. One that nothing else
    /// needs is moved. When the Apply is cut short after that, the record still names it, and it is where the player finds it: the
    /// next plan takes the file in the game for the game's own all the same.
    /// </summary>
    static void KeepDropped(Plan plan, GameState state, HashCache hashes, Action<string>? progress)
    {
        var moment = Moment();
        var kept = new List<string>();
        foreach (var (file, needed) in plan.Dropped.Zip(StillNeeded(plan, state)))
        {
            progress?.Invoke($"Keeping what was {file.Shown} before the mods");
            try
            {
                kept.Add(SetAside.Keep(plan.Context, file, plan.SetAsideDir, moment, needed, hashes));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new GdimmException($"What was {file.Shown} before the mods couldn't be moved to {plan.SetAsideDir}: {e.Message}{(IsDiskFull(e) ? " " + RoomToKeep(plan, file.Original!.Size) : "")} Nothing in the game was changed.");
            }
        }
        foreach (var (path, file) in plan.Aside)
        {
            progress?.Invoke($"Keeping {file.Shown} as it was changed");
            try
            {
                kept.Add(SetAside.Keep(plan.Context, file, plan.SetAsideDir, moment, needed: false, hashes, path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new GdimmException($"{file.Shown} couldn't be moved to {plan.SetAsideDir}: {e.Message}{(IsDiskFull(e) ? " " + RoomToKeep(plan, file.Original!.Size) : "")} No mod's file was changed.");
            }
        }
        plan.Kept = kept;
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
            var needed = state.Recorded.Where(f => f.Original is not null).Select(f => f.Original!.Sha256).ToHashSet();
            if (SafeFile.Look(originals) == Thing.Folder)
                foreach (var file in Directory.EnumerateFiles(originals))
                    if (!needed.Contains(Path.GetFileName(file))) AtomicFile.Delete(file);
        }
        if (state.IsEmpty && !keepEverything)
        {
            // back to the normal game: leave nothing behind
            SafeFile.Clear(journal);
            if (SafeFile.Look(ctx.StateDir) != Thing.Nothing) AtomicFile.DeleteFolder(ctx.StateDir);
            return;
        }
        state.Save(ctx);
        SafeFile.Clear(journal);
    }

    /// <summary>How many actions are written down before the first of them is done.</summary>
    const int AtOnce = 256;

    /// <summary>Makes the folders a file goes into, naming each before.</summary>
    static IEnumerable<string> CreateParents(GameContext ctx, string root, string absPath)
    {
        foreach (var (name, path) in MissingParents(ctx, root, absPath))
        {
            yield return name;
            Directory.CreateDirectory(path);
        }
    }

    static IEnumerable<(string Name, string Path)> MissingParents(GameContext ctx, string root, string absPath)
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
        return missing.Select(dir => (root + ":" + Path.GetRelativePath(rootDir, dir).Replace('\\', '/'), dir));
    }

    /// <summary>
    /// The name that a file is written under before it takes its own place: what stands there is the manager's from an Apply that was cut short, or it
    /// was put there. A link goes now, by its name alone, and the place has to be one that files may be written to. Every folder above is a folder.
    /// </summary>
    static void KeepClear(string path, OffLimits limits, GameContext ctx, TargetPath target)
    {
        var tmp = path + ".gdimm-new";
        switch (SafeFile.Look(tmp))
        {
            case Thing.Link or Thing.Other: SafeFile.Clear(tmp); break;
            case Thing.Folder: throw new GdimmException($"{target} can't be written: there is a folder where GDIMM writes the new one first, {tmp}. Move it away, then apply.");
        }
        if (limits.Why(tmp) is { } why && limits.Why(path) is null) throw new GdimmException($"{target} can't be written: {why}. Nothing was written there.");
        for (var dir = Path.GetDirectoryName(path); dir is not null && dir.Length >= (ctx.RootDir(target.Root, out _)?.Length ?? 0) && dir != Path.GetPathRoot(dir); dir = Path.GetDirectoryName(dir))
            if (SafeFile.Look(dir) is var thing && thing == Thing.Other || thing == Thing.Link && !Directory.Exists(dir))
                throw new GdimmException($"{target} can't be written: {dir} is {(thing == Thing.Link ? "a link that leads to no folder" : "not a folder")}.");
    }

    static string CopyHashed(Stream source, string destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var output = SafeFile.Create(destination))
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
        var stream = SafeFile.Create(path, FileShare.None, FileAccess.ReadWrite);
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
