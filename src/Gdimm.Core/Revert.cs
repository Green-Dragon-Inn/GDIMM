using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

public sealed record FoundFile(string Rel, long Size);

/// <summary>A game's folder compared with what Steam installed into it. Looking changes nothing.</summary>
public sealed class RevertScan
{
    public required GameContext Context { get; init; }
    /// <summary>Not from Steam: these are moved out.</summary>
    public List<FoundFile> Extra { get; } = [];
    /// <summary>Not from Steam either, but they look like the game's own saves, settings, logs and caches: these stay.</summary>
    public List<FoundFile> Kept { get; } = [];
    /// <summary>The game's files with another size than Steam's. Steam puts them right.</summary>
    public List<FoundFile> Changed { get; } = [];
    public List<string> Missing { get; } = [];
    /// <summary>Mods that this manager put in: they are taken out the ordinary way, before anything else.</summary>
    public List<AppliedMod> Mods { get; } = [];
    /// <summary>GDIMM's own records of the game can't be used, so its folder goes out with the rest.</summary>
    public bool RecordsBroken { get; set; }
    public int SteamFiles { get; set; }
    internal HashSet<string> SteamFolders { get; init; } = [];

    public bool IsClean => NothingToMove && !GameFilesDiffer;
    /// <summary>The first step has nothing to do: no mods of this manager's in the game, and nothing that isn't Steam's.</summary>
    public bool NothingToMove => Extra.Count == 0 && Mods.Count == 0;
    /// <summary>What only Steam's check, the second step, puts right. A file that was changed and kept its size isn't seen here.</summary>
    public bool GameFilesDiffer => Changed.Count > 0 || Missing.Count > 0;

    static string Files(int n) => n == 1 ? "1 file" : $"{n} files";

    /// <summary>The highest folder above the file that isn't Steam's: a mod's folder is one line, not hundreds.</summary>
    internal string TopOf(string rel)
    {
        for (var at = rel.IndexOf('/'); at > 0; at = rel.IndexOf('/', at + 1))
            if (!SteamFolders.Contains(rel[..at])) return rel[..(at + 1)];
        return rel;
    }

    void List(StringBuilder text, IEnumerable<FoundFile> files)
    {
        foreach (var group in files.GroupBy(f => TopOf(f.Rel)).OrderBy(g => g.Key.EndsWith('/') ? 0 : 1).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            text.AppendLine($"  {group.Key}{(group.Key.EndsWith('/') ? $"   ({Files(group.Count())}, {ByteSize.Of(group.Sum(f => f.Size))})" : "")}");
    }

    /// <summary>What was found, to read before anything is done, and to send to someone who helps.</summary>
    public string Text()
    {
        var text = new StringBuilder();
        text.AppendLine($"{Context.Game.Name}, Steam build {Context.BuildId}");
        text.AppendLine(Context.GameDir);
        void Section(string title, string what)
        {
            text.AppendLine();
            text.AppendLine(title);
            if (what.Length > 0) text.AppendLine(what);
        }
        if (NothingToMove) Section("NOTHING TO MOVE OUT", "Every file in the folder is one of Steam's, or looks like the game's own saves, settings, logs or caches.");
        if (Mods.Count > 0)
        {
            Section($"MODS THAT GDIMM PUT IN ({Mods.Count})", "They are taken out first. Your switches stay as they are.");
            foreach (var mod in Mods) text.AppendLine($"  {mod.Name} {mod.Version}");
        }
        if (Extra.Count > 0)
        {
            Section($"NOT FROM STEAM ({Files(Extra.Count)}, {ByteSize.Of(Extra.Sum(f => f.Size))})", "Moved out of the game folder.");
            List(text, Extra);
        }
        text.AppendLine();
        text.Append(GameFiles());
        if (Kept.Count > 0)
        {
            Section($"LEFT ALONE ({Files(Kept.Count)})", "Not from Steam, but they look like the game's own saves, settings, logs or caches.");
            foreach (var file in Kept.Take(200)) text.AppendLine("  " + file.Rel);
            if (Kept.Count > 200) text.AppendLine($"  and {Kept.Count - 200} more");
        }
        if (Extra.Any(f => TopOf(f.Rel) != f.Rel))
        {
            Section("EVERY FILE THAT IS MOVED", "");
            foreach (var file in Extra) text.AppendLine("  " + file.Rel);
        }
        return PlanReport.Tidy(text.ToString());
    }

    /// <summary>Why Steam's check is a step of its own, in a sentence for where it is offered.</summary>
    public const string CheckTakesLong = "It reads the whole game, which takes a while for a big game or on a slow drive.";

    /// <summary>
    /// What is known about the game's own files without reading them, so the player can tell whether Steam's check
    /// is worth its time: most leftovers are files beside the game's, and those are gone after the first step.
    /// </summary>
    public string GameFiles()
    {
        var text = new StringBuilder();
        text.AppendLine("THE GAME'S OWN FILES");
        if (!GameFilesDiffer)
        {
            text.AppendLine("They are all there, in the sizes Steam installed them in: nothing looks changed.");
            text.AppendLine("A file that was changed and kept its size is only found by Steam's check. " + CheckTakesLong);
            text.AppendLine("It is needed when something patched the game itself, or when the game doesn't run as it should.");
            return text.ToString();
        }
        var parts = new List<string>();
        if (Changed.Count > 0) parts.Add($"{Changed.Count} {(Changed.Count == 1 ? "has" : "have")} another size than Steam's");
        if (Missing.Count > 0) parts.Add($"{Missing.Count} {(Missing.Count == 1 ? "is" : "are")} missing");
        text.AppendLine(char.ToUpperInvariant(string.Join(", ", parts)[0]) + string.Join(", ", parts)[1..] + ". Only Steam's check puts that right; until then nothing is done to them.");
        text.AppendLine(CheckTakesLong + (Changed.Count > 0 ? " A copy of what is changed is kept before it starts." : ""));
        foreach (var file in Changed) text.AppendLine($"  {file.Rel}   (changed)");
        foreach (var file in Missing) text.AppendLine($"  {file}   (missing)");
        return text.ToString();
    }
}

/// <param name="Folder">Where the files went, null when there were none to move.</param>
public sealed record RevertResult(string? Folder, int Moved);

/// <summary>
/// Back to the game as Steam installed it, whoever changed it: other mod managers, installs by hand, or this one.
/// In two steps, because the second is slow and often not needed. First, what isn't Steam's is moved into a folder
/// next to the game's, from where it can be put back: nothing is deleted, and it takes no time. Then, if the player
/// wants it, Steam's own "Verify integrity" repairs the game's files; the changed ones are copied before it starts.
/// </summary>
public static partial class Revert
{
    const string Mark = " (removed by GDIMM ", Record = "gdimm-revert.json", MovedDir = "files", ChangedDir = "changed game files";

    // where mod loaders live: nothing in there is the game's own
    [GeneratedRegex(@"^(\.?bepinex.*|melonloader|mods|~mods|plugins|doorstop_libs|dotnet|reframework|ue4ss|.*modmanager.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LoaderFolder();

    [GeneratedRegex(@"^(saves?|saved|save[ _-]?(games?|data|files?|slots?)|saved[ _-]?games?|sav|steam_cloud|users?|userdata|user[ _-]?data|profiles?)$", RegexOptions.IgnoreCase)]
    private static partial Regex SaveFolder();

    [GeneratedRegex(@"(\.(sav|save|es3)([._-].*)?$)|^playerprefs|savefile|^(save|savegame|autosave|quicksave|profile|progress)[ _-]?\d*\.(bin|dat|json|xml|txt|ini|bak)$", RegexOptions.IgnoreCase)]
    private static partial Regex SaveFile();

    [GeneratedRegex(@"^(logs?|\.?cache|shadercache|crash(es|reports?|dumps?)?|dumps?|screenshots?|config|cfg|settings|runreports|gameguard|easyanticheat|battleye|_commonredist)$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnFolder();

    [GeneratedRegex(@"(\.(log|dmp|mdmp|blob|dxvk-cache|upipelinecache|ushaderprecache)$)|^(vkd3d-proton|shader)\.cache|^output_log\.txt$|^(settings|config|options|user|preferences|prefs|graphics|input|keybinds?|controls)\.(ini|cfg|json|xml|txt)$|^installscript\.vdf$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnFile();

    /// <summary>
    /// Whether a file that Steam didn't install is likely the game's own work. Saves are looked for everywhere except in a mod
    /// loader's folders; settings, logs and caches only in the game's own folders, because a mod's folder has those too.
    /// </summary>
    static bool LooksLikeTheGamesOwn(string rel, SteamFiles steam, HashSet<string> cloudFolders)
    {
        var parts = rel.Split('/');
        if (parts.SkipLast(1).Any(p => LoaderFolder().IsMatch(p))) return false;
        if (parts[^1].Equals("steam_autocloud.vdf", StringComparison.OrdinalIgnoreCase)) return true;
        var path = "";
        var inOwnFolders = true;      // so far, every folder on the way is one that Steam made
        foreach (var part in parts.SkipLast(1))
        {
            path = path.Length == 0 ? part : path + "/" + part;
            // a folder for saves counts even when Steam made it: Steam can make it empty, for the game to fill
            if (cloudFolders.Contains(path) || SaveFolder().IsMatch(part)) return true;
            if (inOwnFolders && OwnFolder().IsMatch(part) && !steam.FoldersWithFiles.Contains(path)) return true;
            inOwnFolders &= steam.Folders.Contains(path);
        }
        return SaveFile().IsMatch(parts[^1]) || inOwnFolders && OwnFile().IsMatch(parts[^1]);
    }

    /// <summary>Every file below a folder. A link counts as one file: what it leads to isn't in the game's folder.</summary>
    static IEnumerable<(string Rel, long Size, bool Link)> Walk(string dir, string below = "")
    {
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var rel = below + entry.Name;
            if (entry.LinkTarget is not null) yield return (rel, 0, true);
            else if (entry is FileInfo file) yield return (rel, file.Length, false);
            else foreach (var inside in Walk(entry.FullName, rel + "/")) yield return inside;
        }
    }

    /// <param name="state">What this manager has in the game; null when its records can't be used.</param>
    public static RevertScan Look(GameContext ctx, GameState? state)
    {
        if (ctx.Game.SteamAppId is not { } appId || ctx.BuildId is null)
            throw new GdimmException($"{ctx.Game.Name} isn't run by Steam here, so there is no list of its original files to go back to.");
        var steam = SteamFiles.Of(appId, ctx.GameDir);
        var scan = new RevertScan { Context = ctx, SteamFiles = steam.Files.Count, SteamFolders = steam.Folders, RecordsBroken = state is null };
        if (state is not null) scan.Mods.AddRange(state.Applied);
        var mine = state?.Files.Values.Where(f => f.Root == "game").ToDictionary(f => f.Rel, StringComparer.OrdinalIgnoreCase) ?? [];

        List<(string Rel, long Size, bool Link)> found;
        try
        {
            found = [.. Walk(ctx.GameDir).Where(f => state is null || !f.Rel.StartsWith(".gdimm/", StringComparison.Ordinal))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"The game's folder can't be read: {e.Message}");
        }
        // Steam Cloud leaves this file in the folders it keeps in step: everything in there is a save
        var cloud = found.Where(f => f.Rel.EndsWith("/steam_autocloud.vdf", StringComparison.OrdinalIgnoreCase)).Select(f => f.Rel[..f.Rel.LastIndexOf('/')])
            .Where(d => !steam.FoldersWithFiles.Contains(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Linux can have "Data/a" and "data/a" side by side; the one that is spelled like Steam's is Steam's, so that one comes first
        foreach (var file in found.OrderBy(f => steam.Files.TryGetValue(f.Rel, out var s) && s.Path == f.Rel ? 0 : 1))
        {
            // under a mod's file lies what the mod found there: that comes back when the mod goes, and it needn't be Steam's
            var size = file.Size;
            if (mine.TryGetValue(file.Rel, out var entry) && !entry.Customized)
            {
                if (entry.Original is null) continue;      // nothing was there: the file goes with the mod
                size = entry.Original.Size;
            }
            if (steam.Files.TryGetValue(file.Rel, out var original) && seen.Add(file.Rel))
            {
                if (!file.Link && !original.MayDiffer && original.Size != size) scan.Changed.Add(new FoundFile(file.Rel, size));
            }
            else (LooksLikeTheGamesOwn(file.Rel, steam, cloud) ? scan.Kept : scan.Extra).Add(new FoundFile(file.Rel, size));
        }
        scan.Missing.AddRange(steam.Files.Values.Where(f => !seen.Contains(f.Path) && !f.MayDiffer && !(mine.TryGetValue(f.Path, out var e) && e.Original is not null)).Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase));
        foreach (var list in new[] { scan.Extra, scan.Kept, scan.Changed }) list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Rel, b.Rel));
        return scan;
    }

    /// <summary>The game's folder itself, when Steam's library only has a link to it: the moved files belong on the same drive.</summary>
    static string RealDir(GameContext ctx) =>
        Path.TrimEndingDirectorySeparator(new DirectoryInfo(ctx.GameDir).ResolveLinkTarget(true)?.FullName ?? ctx.GameDir);

    static string At(string dir, string rel) => Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>File.Move, for a link too: that is moved itself, whatever it leads to.</summary>
    static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (new DirectoryInfo(from) is { LinkTarget: { } target } link && link.Exists)
        {
            try { Directory.Move(from, to); }
            catch (IOException)      // another drive: a link of the same kind there
            {
                Directory.CreateSymbolicLink(to, target);
                link.Delete();
            }
        }
        else
        {
            AtomicFile.MakeWritable(from);
            File.Move(from, to);
        }
    }

    /// <summary>A new folder next to the game's for what is taken out of it, with a note in it that says what it is.</summary>
    static string NewFolder(GameContext ctx)
    {
        var now = DateTime.Now;
        string folder;
        do folder = RealDir(ctx) + Mark + now.ToString("yyyy-MM-dd HH.mm.ss") + ")";
        while (SafeFile.Look(folder) != Thing.Nothing && (now = now.AddSeconds(1)) > DateTime.MinValue);
        Directory.CreateDirectory(folder);
        SafeFile.WriteText(Path.Combine(folder, Record), new JsonObject
        {
            ["format"] = 1, ["manager"] = ManagerInfo.Version, ["game"] = ctx.Game.Key, ["build_id"] = ctx.BuildId, ["date"] = now.ToString("yyyy-MM-dd HH:mm:ss"),
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        SafeFile.WriteText(Path.Combine(folder, "READ ME.txt"), $"""
            GDIMM took these files out of the folder of {ctx.Game.Name}, because Steam didn't install them.

            "{MovedDir}" has them in the same folders they were in. "{ChangedDir}" has copies of the game's own files that
            were changed, made before Steam's check put its own in their place.

            To put them back: GDIMM, the "..." of the game, "Revert to the original game", "Put back".
            If the game works and you miss nothing, delete this folder.
            """.ReplaceLineEndings());
        return folder;
    }

    /// <summary>The first step: what Steam didn't install goes out of the game's folder. The game's own files are not touched.</summary>
    internal static RevertResult MoveOut(RevertScan scan, Action<string>? progress)
    {
        if (scan.Extra.Count == 0) return new RevertResult(null, 0);
        var ctx = scan.Context;
        var folder = "";
        try
        {
            folder = NewFolder(ctx);
            var step = 0;
            foreach (var file in scan.Extra)
            {
                progress?.Invoke($"{++step}/{scan.Extra.Count}  {file.Rel}");
                Move(At(ctx.GameDir, file.Rel), At(Path.Combine(folder, MovedDir), file.Rel));
            }
            // the folders they were in, where those are empty now
            foreach (var top in scan.Extra.Select(f => scan.TopOf(f.Rel)).Where(t => t.EndsWith('/')).Distinct()) DeleteEmpty(At(ctx.GameDir, top.TrimEnd('/')));
            return new RevertResult(folder, scan.Extra.Count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"Stopped: {e.Message} What was moved until then is in {folder}. Nothing is lost: try again, or put it back.");
        }
    }

    /// <summary>
    /// Before the second step: copies of the game's files that have another size than Steam's, which Steam's check is
    /// about to replace. They stay in the game too, so it still has a file in each place until Steam has put its own there.
    /// </summary>
    /// <param name="into">The folder the first step moved files to just now, so both lie together; null for a folder of their own.</param>
    /// <returns>The folder the copies are in; <paramref name="into"/> as it was given when no file is changed.</returns>
    internal static string? KeepChanged(RevertScan scan, string? into, Action<string>? progress)
    {
        if (scan.Changed.Count == 0) return into;
        var ctx = scan.Context;
        var folder = into ?? "";
        try
        {
            if (into is null || !Directory.Exists(into)) folder = NewFolder(ctx);
            var step = 0;
            foreach (var file in scan.Changed)
            {
                progress?.Invoke($"{++step}/{scan.Changed.Count}  {file.Rel}");
                var copy = At(Path.Combine(folder, ChangedDir), file.Rel);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                if (SafeFile.Look(At(ctx.GameDir, file.Rel)) != Thing.File) continue;      // a link since it was looked at: what it leads to isn't the game's
                SafeFile.Copy(At(ctx.GameDir, file.Rel), copy);
            }
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"Stopped: {e.Message} The game's files are as they were. What was copied until then is in {folder}.");
        }
    }

    static void DeleteEmpty(string dir)
    {
        if (!Directory.Exists(dir) || new DirectoryInfo(dir).LinkTarget is not null) return;
        foreach (var inside in Directory.GetDirectories(dir)) DeleteEmpty(inside);
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>The folders with files that were taken out of this game before, the newest first.</summary>
    public static IReadOnlyList<string> Earlier(GameContext ctx)
    {
        try
        {
            var dir = RealDir(ctx);
            return [.. new DirectoryInfo(Path.GetDirectoryName(dir)!).EnumerateDirectories()
                .Where(d => d.Name.StartsWith(Path.GetFileName(dir) + Mark, StringComparison.OrdinalIgnoreCase) && SafeFile.Look(d.FullName) == Thing.Folder && SafeFile.Look(Path.Combine(d.FullName, Record)) == Thing.File)
                .Select(d => d.FullName).OrderDescending(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Puts back what was taken out. A file that is there again by now stays, and so does the moved one in its folder.</summary>
    /// <returns>How many files are back, and how many stayed in the folder.</returns>
    internal static (int Back, int Stayed) PutBack(GameContext ctx, string folder)
    {
        if (!Earlier(ctx).Contains(folder)) throw new GdimmException($"{folder} isn't a folder that GDIMM moved files of {ctx.Game.Name} to.");
        var (back, stayed) = (0, 0);
        // such a folder can have come with the game's from somebody else, and the game's can have a link in it that leads out
        var behind = new Records.Behind(ctx);
        bool Stays(string rel) => behind.LeadsTo(rel) is not null || rel.Split('/')[0].Equals(".gdimm", StringComparison.OrdinalIgnoreCase);
        try
        {
            var sameBuild = (JsonNode.Parse(File.ReadAllText(Path.Combine(folder, Record))) as JsonObject)?["build_id"]?.GetValue<string>() == ctx.BuildId;
            var moved = Path.Combine(folder, MovedDir);
            foreach (var file in Directory.Exists(moved) ? Walk(moved).ToList() : [])
            {
                var to = At(ctx.GameDir, file.Rel);
                if (SafeFile.Look(to) != Thing.Nothing || Stays(file.Rel)) stayed++;
                else
                {
                    Move(At(moved, file.Rel), to);
                    back++;
                }
            }
            var changed = Path.Combine(folder, ChangedDir);
            foreach (var file in Directory.Exists(changed) ? Walk(changed).ToList() : [])
            {
                // a changed file of another version of the game would break this one
                if (!sameBuild || file.Link || Stays(file.Rel)) stayed++;
                else
                {
                    var to = At(ctx.GameDir, file.Rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    SafeFile.MoveOver(At(changed, file.Rel), to);
                    back++;
                }
            }
            if (stayed == 0)
            {
                DeleteEmpty(moved);
                DeleteEmpty(changed);
                foreach (var own in new[] { Record, "READ ME.txt" }) SafeFile.Clear(Path.Combine(folder, own));
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new GdimmException($"Stopped: {e.Message} The rest is still in {folder}.");
        }
        return (back, stayed);
    }
}
