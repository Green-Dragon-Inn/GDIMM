namespace Gdimm.Core;

/// <summary>A file the manager put into a folder of the player's (Documents, say) that is somewhere else now, and where that folder was then.</summary>
sealed record LeftBehind(string Folder, FileEntry Entry)
{
    public bool Is(string folder, string key) => Folder == folder && Entry.Key == key;
    public string PathIn(GameContext ctx) => ctx.With(new Dictionary<string, string> { [Entry.Root] = Folder }).Resolve(new TargetPath(Entry.Root, Entry.Rel));
}

/// <summary>
/// A file is on record by the name of its folder ({documents}), and the player, or OneDrive, can move that folder. What the
/// manager put into it can have stayed behind: then it is taken out where it is. The game's own folder is no matter of this (its
/// record moves with it), and neither is another Wine prefix (GameState.CheckPrefix), which brings other folders of every name.
/// </summary>
static class Moved
{
    public static readonly string[] Roots = ["documents", "appdata", "localappdata", "locallow", "config", "data"];

    /// <summary>The player's home folder. The tests, which live in the temporary folder, put their own in.</summary>
    internal static Func<string> Profile { get; set; } = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Whether a record can name this place for this root.</summary>
    internal static bool IsPlace(string root, string folder) => Roots.Contains(root) && Path.IsPathFullyQualified(folder);

    /// <summary>Whether a path in a record leads to something below a folder and nowhere else.</summary>
    internal static bool IsBelow(string rel) => !Path.IsPathRooted(rel) && !rel.Contains(':') && rel.Split('/', '\\').All(p => p is not ("" or "." or ".."));

    /// <summary>The same for a folder as the record has it ("data:mods/new").</summary>
    internal static bool IsFolder(string dir) => dir.IndexOf(':') is > 0 and var at && (dir[..at] == "game" || Roots.Contains(dir[..at])) && IsBelow(dir[(at + 1)..]);

    /// <summary>
    /// Whether the manager does anything at a place where a folder was before: only below the player's own home folder, or in the game's
    /// prefix. What lies elsewhere can be another account's, whether or not it can be written to.
    /// </summary>
    static bool IsOwn(GameContext ctx, string folder)
    {
        try
        {
            var real = OffLimits.Real(folder);
            return new[] { Profile(), ctx.PrefixDir }.Any(dir => !string.IsNullOrEmpty(dir) && OffLimits.Real(dir) is var own && own != Path.GetPathRoot(own) && OffLimits.Inside(real, own, exact: !OperatingSystem.IsWindows()));
        }
        catch (GdimmException) { return false; }
    }

    /// <summary>Compares where the folders are with where they were at the last Apply, and sets the files apart that are still at the old place and not at the new one.</summary>
    /// <param name="otherPrefix">the game has another prefix than at the last Apply. Its folders are in another place then, and what that means is decided already</param>
    public static void Look(GameContext ctx, GameState state, bool otherPrefix)
    {
        if (state.OtherPrefix is not null || state.Busy) return;
        // a record from a game for another system (Manager.UseRecord)
        foreach (var root in state.Files.Values.Select(f => f.Root).Concat(state.CreatedDirs.Select(d => d[..d.IndexOf(':')])).Distinct().Where(r => r != "game" && !Pretend.Roots(windows: ctx.Platform != "linux").Contains(r)).ToList())
        {
            state.NoSuchRoots.Add(root);
            foreach (var file in state.Files.Values.Where(f => f.Root == root).ToList()) TakeOff(ctx, state, file);
            state.CreatedDirs.RemoveAll(d => d.StartsWith(root + ":", StringComparison.Ordinal));
            state.Roots.Remove(root);
        }
        // an Apply stopped halfway, and the folder is back where it was: what was left behind is in its place again
        foreach (var left in state.LeftBehind.Where(l => Folders.Same(l.Folder, ctx.RootDir(l.Entry.Root, out _))).ToList())
        {
            state.LeftBehind.Remove(left);
            if (state.Files.TryGetValue(left.Entry.Key, out var other) && state.Roots.TryGetValue(other.Root, out var its) && !Folders.Same(its, left.Folder)) state.LeftBehind.Add(new(its, other));
            state.Files[left.Entry.Key] = left.Entry;
        }
        foreach (var (root, from) in state.Roots.ToList())
        {
            if (ctx.RootDir(root, out _) is not { } now || Folders.Same(from, now)) continue;
            state.Roots[root] = now;
            if (otherPrefix && GameState.InPrefix(root)) continue;
            state.Moves.Add((root, from));
            if (!IsOwn(ctx, from)) Unplace(ctx, state, root);
            if (!IsOwn(ctx, from) || !CanLook(root, from)) continue;
            var then = ctx.With(new Dictionary<string, string> { [root] = from });
            foreach (var file in state.Files.Values.Where(f => f.Root == root).ToList())
            {
                string here, there;
                try { (here, there) = (ctx.Resolve(new TargetPath(root, file.Rel)), then.Resolve(new TargetPath(root, file.Rel))); }
                catch (GdimmException) { continue; }
                if (File.Exists(here)) continue;
                // one that the manager took away is missing at both places: it was where its folder is
                if (!File.Exists(there) && !Denied(there) && (file.DeployedSha.Length > 0 || Directory.Exists(there) || Directory.Exists(Path.GetDirectoryName(here)) || !Directory.Exists(Path.GetDirectoryName(there)))) continue;
                state.Files.Remove(file.Key);
                state.LeftBehind.Add(new(from, file));
            }
            foreach (var dir in state.CreatedDirs.Where(d => d.StartsWith(root + ":", StringComparison.Ordinal) && Directory.Exists(Path.Combine(from, d[(root.Length + 1)..]))).ToList())
            {
                state.LeftDirs.Add((from, dir));
                if (!state.Files.Keys.Any(k => k.StartsWith(dir.ToLowerInvariant() + "/", StringComparison.Ordinal))) state.CreatedDirs.Remove(dir);
            }
        }
    }

    /// <summary>Files that aren't here, and were at a place where nothing is done: they are off the record. Their originals belong there, and not here.</summary>
    static void Unplace(GameContext ctx, GameState state, string root)
    {
        foreach (var file in state.Files.Values.Where(f => f.Root == root).ToList())
        {
            try { if (File.Exists(ctx.Resolve(new TargetPath(root, file.Rel)))) continue; }
            catch (GdimmException) { continue; }
            TakeOff(ctx, state, file);
        }
    }

    static void TakeOff(GameContext ctx, GameState state, FileEntry file)
    {
        state.Files.Remove(file.Key);
        if (file.Original is { } original && GameState.IsSaved(ctx, original.Sha256)) state.Unplaced.Add(file);
    }

    /// <summary>Not from a pretend setup into the real folders: nothing of the real PC is used in one.</summary>
    static bool CanLook(string root, string from) =>
        Path.IsPathFullyQualified(from) && (Directory.Exists(from) || Denied(from)) && (Pretend.Folder(root) is null || !OffLimits.Pc.Here().Roots.Any(r => Folders.Same(r.Dir, from)));

    /// <summary>Whether it can't even be seen if there is something: that is not the same as nothing.</summary>
    static bool Denied(string path)
    {
        try
        {
            SafeFile.Look(path);
            return false;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return false; }
    }

    /// <summary>Takes out what was left behind, and says so. It goes before everything else: the new place can get a file of the same name.</summary>
    public static void Plan(GameContext ctx, GameState state, Plan plan, HashCache hashes)
    {
        var places = state.Moves.Concat(state.LeftBehind.Select(l => (l.Entry.Root, l.Folder))).Concat(state.LeftDirs.Select(d => (d.Dir[..d.Dir.IndexOf(':')], d.Folder))).Distinct().ToList();
        if (places.Count + state.NoSuchRoots.Count == 0) return;
        plan.AppliedChanged = true;      // where the folders are now has to go on record
        if (state.NoSuchRoots.Count > 0)
            plan.Notes.Add($"This game's record also names files in {Some([.. state.NoSuchRoots.Select(r => $"{{{r}}}")])}. {(ctx.Platform == "linux" ? "The Linux version of a game" : "A Windows game")} has no such folder here: nothing is done about them, and the next Apply takes them off the record.");
        if (state.Unplaced.Count > 0)
        {
            plan.Dropped.AddRange(state.Unplaced);
            plan.Notes.Add($"What was there before the mods ({Some([.. state.Unplaced.Select(f => f.Shown)])}) isn't thrown away: Apply moves it to {plan.SetAsideDir}");
        }
        var actions = new List<FileAction>();
        foreach (var (root, from) in places)
        {
            var (taken, stays, kept, before) = (new List<string>(), new List<string>(), new List<string>(), false);
            foreach (var left in state.LeftBehind.Where(l => l.Entry.Root == root && l.Folder == from).OrderBy(l => l.Entry.Key, StringComparer.Ordinal))
            {
                var (entry, target) = (left.Entry, new TargetPath(root, left.Entry.Rel));
                var original = entry.Original;
                var saved = original is not null && GameState.IsSaved(ctx, original.Sha256);
                var path = Path.Combine(from, entry.Rel.Replace('/', Path.DirectorySeparatorChar));
                string? why;
                try
                {
                    path = left.PathIn(ctx);
                    why = !IsOwn(ctx, from) ? "it isn't in a folder of your own" : plan.OffLimits.Why(path) ?? OffLimits.Why(target);
                    var sha = why is not null ? null : SafeFile.Look(path) == Thing.Nothing ? "" : hashes.Of(path)?.Sha ?? "";      // Look says it when that can't be seen
                    if (sha is not null && sha == (original?.Sha256 ?? "")) continue;      // it is as it was before the mods already
                    if (sha is not null) why = sha != entry.DeployedSha ? ChangedSince : original is not null && !saved ? "what was there before it is not saved any more"
                        : original is not null && OffLimits.Program(entry.Rel, () => SafeFile.OpenRead(GameState.BackupFile(ctx, original.Sha256))) is { } program ? $"what was there before it is {program}, and GDIMM puts none outside the game's folder" : null;
                }
                catch (GdimmException e) { why = e.Message; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "it can't be read"; }
                if (why is null)
                {
                    actions.Add(new FileAction(entry.Key, path, target, original is null ? new Absent() : new InBackup(original.Sha256, original.Size), null, null, left));
                    plan.Changes.Add(new Change(original is null ? ChangeKind.Delete : ChangeKind.Restore, path, original is null ? "" : "what was there before"));
                    taken.Add(entry.Rel);
                    before |= original is not null;
                    continue;
                }
                stays.Add($"{path} ({why})");
                plan.StaysElsewhere.Add((path, why));
                if (!saved) continue;
                plan.Dropped.Add(entry);
                kept.Add(entry.Rel);
            }
            var here = ctx.RootDir(root, out _);
            var note = $"{(root == "documents" ? "Your Documents folder" : $"The folder for {{{root}}}")} was at {from} when the mods went in{(here is null ? "." : $" and is at {here} now.")}";
            if (taken.Count > 0) note += $" What mods had put there and is still there ({Some(taken)}) is taken out there{(before ? ", and what was there before is put back" : "")}.";
            if (stays.Count > 0) note += $" {(stays.Count == 1 ? "This file stays as it is" : "These files stay as they are")}: {Some(stays)}.";
            if (kept.Count > 0) note += $" What was there before the mods ({Some(kept)}) isn't thrown away: Apply moves it to {plan.SetAsideDir}";
            var mine = state.Moves.Contains((root, from)) ? state.Files.Values.Where(f => f.Root == root && f.DeployedSha.Length > 0).ToList() : [];
            if (!IsOwn(ctx, from)) note += " GDIMM does nothing there, because it isn't in a folder of your own. What mods had put there may still be in it.";
            else if (!CanLook(root, from))
            {
                if (mine.Any(f => !Path.Exists(GameContext.ResolveIn(here!, f.Rel)))) note += " GDIMM can't look there now, so what mods had put there may still be in it.";
            }
            else if (mine.Where(f => CopyOf(f, from, hashes)).Select(f => f.Rel).ToList() is { Count: > 0 } copies)
                note += $" The old folder has copies of what mods had put there ({Some(copies)}). GDIMM leaves them: they are yours to delete.";
            plan.Notes.Add(note);
        }
        plan.Actions.InsertRange(0, actions);
    }

    /// <summary>The one reason that isn't about the place: the same as for a changed file in the game's folder.</summary>
    internal const string ChangedSince = "changed since";

    static string Some(List<string> names) => string.Join(", ", names.Take(4)) + (names.Count > 4 ? $" and {names.Count - 4} more" : "");

    static bool CopyOf(FileEntry file, string folder, HashCache hashes)
    {
        try { return GameContext.ResolveIn(folder, file.Rel) is var path && new FileInfo(path) is { Exists: true } info && info.Length == file.DeployedSize && hashes.Of(path)?.Sha == file.DeployedSha; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Something at an old place couldn't be taken out. It is said, and nothing stops because of it.</summary>
    public static void Stays(Plan plan, string path, Exception e)
    {
        var why = (e is UnauthorizedAccessException ? "GDIMM isn't allowed to change it" : e is GdimmException ? e.Message : $"it couldn't be changed: {e.Message}").TrimEnd('.');
        plan.StaysElsewhere.Add((path, why));
        plan.NotTakenOut.Add($"{path} stays, because {why}");
    }

    /// <summary>After an Apply: the folders the mods made at the old places go when they are empty, and the old places are off the record.</summary>
    public static void Forget(GameState state, Plan plan)
    {
        foreach (var (folder, dir) in state.LeftDirs.OrderByDescending(d => d.Dir.Length))
        {
            var path = Path.Combine(folder, dir[(dir.IndexOf(':') + 1)..]);
            try
            {
                if (SafeFile.Look(path) == Thing.Folder && !Directory.EnumerateFileSystemEntries(path).Any() && IsOwn(plan.Context, folder) && plan.OffLimits.Why(path) is null) Directory.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stays(plan, path, e); }      // an empty folder that stays is untidy, and no reason to stop
        }
        state.LeftDirs.Clear();
        state.LeftBehind.Clear();
        state.Moves.Clear();
    }
}
