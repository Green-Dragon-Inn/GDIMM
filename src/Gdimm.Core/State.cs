using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

public sealed record OriginalInfo(string Sha256, long Size)
{
    /// <summary>On Linux: the file's permissions, so a program that is put back can be run again. The Applier fills it in; a plan doesn't know it, so it doesn't count when two are compared.</summary>
    public UnixFileMode? Mode { get; init; }

    public bool Equals(OriginalInfo? other) => other is not null && Sha256 == other.Sha256 && Size == other.Size;
    public override int GetHashCode() => HashCode.Combine(Sha256, Size);
}

/// <summary>One file in the game that the manager has changed, and what was there before.</summary>
public sealed record FileEntry
{
    public required string Root { get; init; }
    /// <summary>The path below the root, in the spelling it has on disk.</summary>
    public required string Rel { get; init; }
    /// <summary>The game's own file, kept in .gdimm/originals under its hash; null when there was no such file.</summary>
    public OriginalInfo? Original { get; init; }
    /// <summary>What the manager put there; "" when it removed the file.</summary>
    public required string DeployedSha { get; init; }
    public long DeployedSize { get; init; }
    public required IReadOnlyList<string> Owners { get; init; }
    /// <summary>A file the player may edit.</summary>
    public bool Config { get; init; }
    /// <summary>The player has edited it: the mod's own copy is never put over it again.</summary>
    public bool Customized { get; init; }
    /// <summary>
    /// For a file that a plugin built: what it was built from, as one number. The same again means the file needn't be
    /// built to know that it would come out the same.
    /// </summary>
    public string? Recipe { get; init; }
    /// <summary>
    /// For a file that only "ini" steps change: the keys they set, to what, and what was there before, so that a file the game has
    /// saved since can be told apart into the player's settings and the mods'. Null for other files, and in records that older managers wrote.
    /// </summary>
    public IReadOnlyList<IniKey>? IniKeys { get; init; }
    /// <summary>For such a file, when "lines" steps change it too: the lines that weren't there before the mods. Null when there are none.</summary>
    public IReadOnlyList<AddedLine>? AddedLines { get; init; }
    /// <summary>For a file the player may edit that only patches change: the bytes they changed. Null for every other file.</summary>
    public IReadOnlyList<PatchedBytes>? Bytes { get; init; }
    /// <summary>For a file the player may edit: the mod's own file that was last put there, before other steps changed it. Null in records that older managers wrote.</summary>
    public string? ConfigSha { get; init; }
    /// <summary>What counts as the original was written over a mod's file by something else: it can have some of the mod in it.</summary>
    public bool WrittenOver { get; init; }
    /// <summary>The game or the player has moved the mods' lines or values, or written them in its own way: they stay as they are now, and new ones go after them.</summary>
    public bool Arranged { get; init; }
    /// <summary>On Linux: the file was to get the permission to run, and it had no effect (a drive that knows no such thing). It isn't tried again until the file is written anew.</summary>
    public bool CantRun { get; init; }

    /// <summary>The name has the mod's number in an order in it ("order" in a copy step): it is the manager's own making, and the mod can have another number at the next Apply.</summary>
    public bool Numbered { get; init; }

    /// <summary>A mod's file that is the player's to edit. With an original it was the player's from the start, and no mod's (records from 0.9.0 and before say otherwise).</summary>
    internal bool PlayersOwn => Config && Original is null;

    public string Key => Root + ":" + Rel.ToLowerInvariant();
    public string Shown => "{" + Root + "}/" + Rel;

    public bool SameAs(FileEntry? other) =>
        other is not null && Root == other.Root && Rel == other.Rel && Original == other.Original && DeployedSha == other.DeployedSha &&
        Config == other.Config && Numbered == other.Numbered && Recipe == other.Recipe && (IniKeys ?? []).SequenceEqual(other.IniKeys ?? []) &&
        (AddedLines ?? []).SequenceEqual(other.AddedLines ?? []) && Arranged == other.Arranged && (Bytes ?? []).SequenceEqual(other.Bytes ?? []) && WrittenOver == other.WrittenOver && Owners.SequenceEqual(other.Owners);      // not Customized: the file itself shows that, until the manager next writes it

    /// <summary>Whether two records say the same about the mods' part in a file that the game has saved in between: the same values and lines from the same mods.</summary>
    public bool SameModsPart(FileEntry other)
    {
        static IEnumerable<IniKey> Keys(FileEntry e) => (e.IniKeys ?? []).Select(k => k with { NewSection = false });
        static IEnumerable<AddedLine> Lines(FileEntry e) => (e.AddedLines ?? []).Select(l => l with { NewSection = false });
        return IniKeys is null == other.IniKeys is null && Config == other.Config && WrittenOver == other.WrittenOver && Owners.SequenceEqual(other.Owners) && (Bytes ?? []).SequenceEqual(other.Bytes ?? []) &&
               Keys(this).ToHashSet().SetEquals(Keys(other)) && Lines(this).ToHashSet().SetEquals(Lines(other));
    }

    public JsonObject ToJson() => new()
    {
        ["root"] = Root, ["rel"] = Rel,
        ["original"] = Original is null ? null : new JsonObject { ["sha256"] = Original.Sha256, ["size"] = Original.Size, ["mode"] = (int?)Original.Mode },
        ["deployed"] = DeployedSha, ["size"] = DeployedSize,
        ["owners"] = new JsonArray([.. Owners.Select(o => (JsonNode)o)]),
        ["config"] = Config, ["customized"] = Customized, ["recipe"] = Recipe,
        ["ini"] = IniKeys is null ? null : new JsonArray([.. IniKeys.Select(k => (JsonNode)new JsonObject { ["section"] = k.Section, ["key"] = k.Key, ["before"] = k.Before, ["new_section"] = k.NewSection, ["set"] = k.Set })]),
        ["lines"] = AddedLines is null ? null : new JsonArray([.. AddedLines.Select(l => (JsonNode)new JsonObject { ["section"] = l.Section, ["line"] = l.Line, ["new_section"] = l.NewSection })]),
        ["arranged"] = Arranged, ["cant_run"] = CantRun,
        ["bytes"] = Bytes is null ? null : new JsonArray([.. Bytes.Select(b => (JsonNode)new JsonObject { ["at"] = b.At, ["before"] = b.Before, ["set"] = b.Set })]),
        ["config_sha"] = ConfigSha, ["written_over"] = WrittenOver, ["numbered"] = Numbered,
    };

    /// <summary>A saved original is found under its hash. Anything else in that place could name a file anywhere on the disk.</summary>
    static string NameOfSaved(string sha) => sha.Length == 64 && sha.All(char.IsAsciiHexDigitLower) ? sha : throw new JsonException();

    /// <summary>A path below one of the folders that files go into, and not into the manager's own. No manager ever wrote another one down.</summary>
    static string RootOf(JsonObject o)
    {
        var (root, rel) = (o["root"]!.GetValue<string>(), o["rel"]!.GetValue<string>());
        return (root == "game" || Moved.Roots.Contains(root)) && Moved.IsBelow(rel) && !rel.Split('/', '\\').Contains(".gdimm", StringComparer.OrdinalIgnoreCase) ? root : throw new OddPath($"{{{root}}}/{rel}");
    }

    public static FileEntry FromJson(JsonObject o) => new()
    {
        Root = RootOf(o), Rel = o["rel"]!.GetValue<string>(),
        Original = o["original"] is JsonObject orig ? new OriginalInfo(NameOfSaved(orig["sha256"]!.GetValue<string>()), orig["size"]!.GetValue<long>()) { Mode = (UnixFileMode?)orig["mode"]?.GetValue<int>() } : null,
        DeployedSha = o["deployed"]!.GetValue<string>(), DeployedSize = o["size"]?.GetValue<long>() ?? 0,
        Owners = [.. (o["owners"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
        Config = o["config"]?.GetValue<bool>() ?? false, Customized = o["customized"]?.GetValue<bool>() ?? false, Recipe = o["recipe"]?.GetValue<string>(),
        IniKeys = o["ini"] is not JsonArray ini ? null : [.. ini.Select(k => new IniKey(k!["section"]!.GetValue<string>(), k["key"]!.GetValue<string>(), k["before"]?.GetValue<string>(), k["new_section"]!.GetValue<bool>(), k["set"]?.GetValue<string>()))],
        AddedLines = o["lines"] is not JsonArray lines ? null : [.. lines.Select(l => new AddedLine(l!["section"]?.GetValue<string>(), l["line"]!.GetValue<string>(), l["new_section"]!.GetValue<bool>()))],
        Arranged = o["arranged"]?.GetValue<bool>() ?? false, CantRun = o["cant_run"]?.GetValue<bool>() ?? false,
        Bytes = o["bytes"] is not JsonArray bytes ? null : [.. bytes.Select(b => new PatchedBytes(b!["at"]!.GetValue<long>(), b["before"]!.GetValue<string>(), b["set"]!.GetValue<string>()))],
        ConfigSha = o["config_sha"]?.GetValue<string>(), WrittenOver = o["written_over"]?.GetValue<bool>() ?? false, Numbered = o["numbered"]?.GetValue<bool>() ?? false,
    };
}

/// <summary>A plugin that made files for a mod, in the build that made them.</summary>
public sealed record UsedPlugin(string Id, string Name, string Version, string Build);

/// <summary>A mod as it is in the game right now.</summary>
public sealed record AppliedMod(string Id, string Name, string Version, string ContentId, Multiplayer Multiplayer, IReadOnlyDictionary<string, string> Settings)
{
    /// <summary>The settings that differ from the mod's defaults, as "a=1;b=x" (values escaped like in a web address, so the text has no spaces).</summary>
    public string SettingsText => string.Join(';', Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + Uri.EscapeDataString(s.Value)));

    /// <summary>The ids of those of Settings that are the player's own ("personal" in mod.json) and needn't be the same for everyone. (Since 0.9.3.)</summary>
    public IReadOnlyList<string> Personal { get; init; } = [];
    /// <summary>The same mod without the player's own settings: what has to be the same for everyone.</summary>
    internal AppliedMod Shared => Personal.Count == 0 ? this : this with { Settings = Settings.Where(s => !Personal.Contains(s.Key)).ToDictionary(), Personal = [] };

    // What a record from before 0.7.0 doesn't have: it is read as "none", and the next Apply writes it down.
    /// <summary>The plugins its "derive" and "build" steps use, by id.</summary>
    public IReadOnlyList<UsedPlugin> Plugins { get; init; } = [];
    /// <summary>The parts of it that were left out because the game's own file is another version (only_if_crc): "{game}/data/a.scd:lua/a.lua".</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
    /// <summary>For a "local" mod: the ids of the mods everyone needs whose files it changes.</summary>
    public IReadOnlyList<string> ChangesFilesOf { get; init; } = [];
    /// <summary>The ids of the mods that brought something this one brings differently, and lost: the player's ranking or this mod's "overrides" says that its own is used. (Since 0.8.0.)</summary>
    public IReadOnlyList<string> WinsOver { get; init; } = [];
    /// <summary>
    /// Those of WinsOver that this mod isn't put over itself: what it brings is used because another mod, which brings the
    /// same, goes over them. By the loser's id, that other mod's. Only for words: the files are the same, and so is the code.
    /// </summary>
    public IReadOnlyDictionary<string, string> WonThrough { get; init; } = new Dictionary<string, string>();

    /// <summary>Where its lines stand in lists that were put into another order. None for a list that is as the manager wrote it. (Since 0.9.1.)</summary>
    public IReadOnlyList<ListPlace> ListOrder { get; init; } = [];

    /// <summary>Whether it counts in the multiplayer fingerprint: everyone needs it, or it changes the files of a mod that everyone needs.</summary>
    public bool Counts => Multiplayer == Multiplayer.Everyone || ChangesFilesOf.Count > 0;
}

/// <summary>
/// The place of a mod's line in a list, or of its files in a named order, where that is another one than these mods have by
/// themselves: because of the player's ranking or a "load_after", or because the player or the game has moved the lines.
/// </summary>
/// <param name="List">the file, and the section in it when the line belongs in one: "{game}/mods.txt", "{game}/a.ini[Mods]"</param>
/// <param name="Should">its place among all mods' lines there as the manager puts them in, from 1; the same on every PC with these mods</param>
/// <param name="Stands">its place among them as they stand</param>
public sealed record ListPlace(string List, int Should, int Stands)
{
    /// <summary>What List begins with when it is a named order, whose places are the numbers in the names of files: "order:~mods". (Since 0.9.5.)</summary>
    public const string OfNames = "order:";
}

public sealed record OverrideEntry(string Dll, string? Previous, string Value, IReadOnlyList<string> Owners);

/// <summary>
/// What the manager has done to one game. It lives in the game folder (.gdimm), so it stays with the game
/// when the manager is moved, updated or run from another copy.
/// </summary>
public sealed class GameState
{
    public Dictionary<string, FileEntry> Files { get; } = new(StringComparer.Ordinal);
    public List<AppliedMod> Applied { get; set; } = [];
    public Dictionary<string, OverrideEntry> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> CreatedDirs { get; } = [];
    public string? BuildId { get; set; }
    /// <summary>Where each root besides "game" was at the last Apply ("documents": "/home/…/Documents"). Empty in records from before 0.9.5: then nobody knows.</summary>
    internal Dictionary<string, string> Roots { get; } = new(StringComparer.Ordinal);
    /// <summary>What the home of the manager that reads this marks its records with.</summary>
    internal RecordKey? Key { get; private set; }
    /// <summary>
    /// The player said "use it" of a record that wasn't this home's (Manager.UseRecord). It stays so until the last mod is out: what it puts back
    /// behind a link that leads out of the game's folder is then treated as outside that folder, which it is.
    /// </summary>
    internal bool TakenOver { get; set; }
    /// <summary>Files that went off the record because their folder was at a place that isn't the player's own, or is none here, and have a saved original.</summary>
    internal List<FileEntry> Unplaced { get; } = [];
    /// <summary>The folders that files were on record for and that this game has none of here ("documents", for a game made for Linux).</summary>
    internal List<string> NoSuchRoots { get; } = [];
    /// <summary>For a folder with a mod's number in its name that the manager made ("game:mods/001"): the id of the mod whose folder it was at the last Apply.</summary>
    internal Dictionary<string, string> NumberedDirs { get; } = new(StringComparer.Ordinal);
    /// <summary>Only between an Apply that stopped and the next one: what has gone along to another such folder already, and the id of the mod it belongs to.</summary>
    internal Dictionary<string, string> WentAlong { get; } = new(StringComparer.Ordinal);
    /// <summary>The roots that are somewhere else now than at the last Apply, and where they were.</summary>
    internal List<(string Root, string From)> Moves { get; } = [];
    /// <summary>The files that are still where such a folder was. They are not among Files: the new place has none of them.</summary>
    internal List<LeftBehind> LeftBehind { get; } = [];
    /// <summary>The folders the manager made there ("documents:mods/new").</summary>
    internal List<(string Folder, string Dir)> LeftDirs { get; } = [];
    /// <summary>Every file on record, wherever it lies: what the saved originals are kept for.</summary>
    internal IEnumerable<FileEntry> Recorded => Files.Values.Concat(LeftBehind.Select(l => l.Entry));
    /// <summary>The Wine prefix the mods were applied in. null: there was none, or an older GDIMM wrote this and didn't say.</summary>
    public string? Prefix { get; set; }
    /// <summary>The game was given another prefix, and the one its mods are in still exists.</summary>
    public string? OtherPrefix { get; private set; }
    /// <summary>Which records these are: another Apply writes others. A plan is only good for the ones it was made from.</summary>
    public string Stamp { get; private set; } = "";
    /// <summary>Another GDIMM is applying mods to this game right now: the files and the records are in between.</summary>
    public bool Busy { get; private set; }
    /// <summary>The game was given another prefix, and the one its mods were in is gone: what was recorded of it is dropped.</summary>
    public string? LostPrefix { get; private set; }
    /// <summary>The files that went off the record with that prefix and have a saved original: it is nowhere else now.</summary>
    internal List<FileEntry> Lost { get; } = [];

    /// <summary>Nothing of the mods is on record. A folder they made that other files are in since is no reason to keep records.</summary>
    public bool IsEmpty => Files.Count == 0 && LeftBehind.Count == 0 && Applied.Count == 0 && Overrides.Count == 0;

    static string StateFile(GameContext ctx) => Path.Combine(ctx.StateDir, "state.json");
    public static string JournalFile(GameContext ctx) => Path.Combine(ctx.StateDir, "journal.jsonl");
    public static string BackupFile(GameContext ctx, string sha256) => Path.Combine(ctx.StateDir, "originals", sha256);

    /// <summary>Whether an original is saved. A link under its name isn't one, wherever it leads.</summary>
    internal static bool IsSaved(GameContext ctx, string sha256) => SafeFile.Look(BackupFile(ctx, sha256)) == Thing.File;

    /// <summary>A saved original, when it is still what its name says.</summary>
    internal static byte[]? ReadSaved(GameContext ctx, string sha256)
    {
        if (!IsSaved(ctx, sha256)) return null;
        using var stream = SafeFile.OpenRead(BackupFile(ctx, sha256));
        if (stream.Length > Array.MaxLength) return null;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return Hashing.Sha256(data) == sha256 ? data : null;
    }

    /// <summary>The same for one of any size. It is compared through the same opening that it is then read from.</summary>
    internal static FileStream? OpenSaved(GameContext ctx, string sha256)
    {
        if (!IsSaved(ctx, sha256)) return null;
        var stream = SafeFile.OpenRead(BackupFile(ctx, sha256));
        if (Hashing.Sha256(stream) == sha256)
        {
            stream.Position = 0;
            return stream;
        }
        stream.Dispose();
        return null;
    }

    /// <summary>
    /// What is on record of a game. A record that isn't this home's own isn't read into anything and nothing is written, here or in the game's
    /// folder: that is a RecordUndecided, until the player has said what to do with it (Records).
    /// </summary>
    public static GameState Load(GameContext ctx, HashCache hashes, RecordKey key)
    {
        var found = Records.Look(ctx, key);
        if (found.Problem is { } problem) throw problem;
        var state = found.State ?? new GameState();
        state.Key = key;
        // an Apply has the journal open: it is being done right now, not cut short
        if (found.Busy) state.Busy = true;
        else if (found.Lines.Count > 0)
            try { state.Recover(ctx, hashes, found.Lines); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"An Apply in this game was cut short, and GDIMM can't write down now how far it came: {e.Message}"); }
        var prefix = state.Prefix;
        state.CheckPrefix(ctx);
        Moved.Look(ctx, state, otherPrefix: prefix is not null && !Folders.Same(prefix, ctx.PrefixDir));
        state.Stamp = StampOf(ctx);
        return state;
    }

    /// <summary>What a state.json says, as plain data: nothing is looked up, and nothing is done.</summary>
    internal static GameState Read(JsonObject root)
    {
        var state = new GameState();
        foreach (var item in root["files"] as JsonArray ?? [])
        {
            var entry = FileEntry.FromJson((JsonObject)item!);
            state.Files[entry.Key] = entry;
        }
        foreach (var item in root["applied"] as JsonArray ?? [])
        {
            var o = (JsonObject)item!;
            var settings = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var s in o["settings"] as JsonObject ?? []) settings[s.Key] = s.Value!.GetValue<string>();
            state.Applied.Add(new AppliedMod(o["id"]!.GetValue<string>(), o["name"]!.GetValue<string>(), o["version"]!.GetValue<string>(),
                o["content_id"]!.GetValue<string>(), Enum.Parse<Multiplayer>(o["multiplayer"]!.GetValue<string>()), settings)
            {
                Personal = [.. (o["personal"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
                Plugins = [.. (o["plugins"] as JsonArray ?? []).Select(n => new UsedPlugin(n!["id"]!.GetValue<string>(), n["name"]!.GetValue<string>(), n["version"]!.GetValue<string>(), n["build"]!.GetValue<string>()))],
                LeftOut = [.. (o["left_out"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
                ChangesFilesOf = [.. (o["changes_files_of"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
                WinsOver = [.. (o["wins_over"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
                WonThrough = (o["won_through"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value!.GetValue<string>()),
                ListOrder = [.. (o["list_order"] as JsonArray ?? []).Select(n => new ListPlace(n!["list"]!.GetValue<string>(), n["should"]!.GetValue<int>(), n["stands"]!.GetValue<int>()))],
            });
        }
        foreach (var item in root["dll_overrides"] as JsonArray ?? [])
        {
            var o = (JsonObject)item!;
            var entry = new OverrideEntry(o["dll"]!.GetValue<string>(), o["previous"]?.GetValue<string>(), o["value"]!.GetValue<string>(),
                [.. (o["owners"] as JsonArray ?? []).Select(n => n!.GetValue<string>())]);
            // these go into Wine's registry as they are: one with a quotation mark or a new line in it could write anything there
            if (new[] { entry.Dll, entry.Previous, entry.Value }.All(t => t is null || !t.Any(c => c == '"' || char.IsControl(c)))) state.Overrides[entry.Dll] = entry;
        }
        foreach (var (dir, mod) in root["numbered_dirs"] as JsonObject ?? []) state.NumberedDirs[dir] = mod!.GetValue<string>();
        foreach (var (path, mod) in root["went_along"] as JsonObject ?? []) state.WentAlong[path] = mod!.GetValue<string>();
        foreach (var item in root["created_dirs"] as JsonArray ?? []) if (item!.GetValue<string>() is var made && Moved.IsFolder(made)) state.CreatedDirs.Add(made);
        state.BuildId = root["build_id"]?.GetValue<string>();
        state.Prefix = root["prefix"]?.GetValue<string>();
        state.TakenOver = root["taken_over"]?.GetValue<bool>() ?? false;
        foreach (var (name, at) in PlacesIn(root["roots"])) state.Roots[name] = at;
        state.LeftBehind.AddRange((root["left_behind"] as JsonArray ?? []).Select(item => new LeftBehind(item!["folder"]!.GetValue<string>(), FileEntry.FromJson((JsonObject)item["file"]!))).Where(l => Moved.IsPlace(l.Entry.Root, l.Folder)));
        state.LeftDirs.AddRange((root["left_dirs"] as JsonArray ?? []).Select(item => (Folder: item!["folder"]!.GetValue<string>(), Dir: item["dir"]!.GetValue<string>())).Where(d => Moved.IsFolder(d.Dir) && Moved.IsPlace(d.Dir[..d.Dir.IndexOf(':')], d.Folder)));
        return state;
    }

    /// <summary>Where the folders outside the game were.</summary>
    static IEnumerable<(string Root, string At)> PlacesIn(JsonNode? roots) =>
        (roots as JsonObject ?? []).Where(r => r.Value is not null).Select(r => (r.Key, At: r.Value!.GetValue<string>())).Where(r => Moved.IsPlace(r.Key, r.At));

    /// <summary>Whether a line of a journal that isn't this home's could be one of a journal at all: else it throws what reading a damaged record throws.</summary>
    internal static void CheckLine(JsonObject o)
    {
        foreach (var name in new[] { "prefix", "key", "created_dir", "along", "to", "mod", "stays", "back_to", "at", "holds" }) _ = o[name]?.GetValue<string>();
        foreach (var root in o["roots"] as JsonObject ?? []) _ = root.Value!.GetValue<string>();
        if (o["entry"] is JsonObject entry) FileEntry.FromJson(entry);
    }

    /// <summary>
    /// Whether anything of the manager's is in a game's folder, without knowing which game it is: what a plugin asks about a
    /// folder that isn't its own game's. Null when there are records and they can't be read.
    /// </summary>
    public static bool? HasFilesIn(string gameDir)
    {
        try
        {
            var dir = Path.Combine(gameDir, ".gdimm");
            if (SafeFile.Look(dir) == Thing.Nothing) return false;
            if (Records.OddIn(dir) is not null) return null;
            if (SafeFile.Look(Path.Combine(dir, "journal.jsonl")) != Thing.Nothing) return true;      // being applied, or cut short: something is in there
            var file = Path.Combine(dir, "state.json");
            if (SafeFile.Look(file) == Thing.Nothing) return false;
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root) return null;
            return root["files"] is JsonArray { Count: > 0 } || root["dll_overrides"] is JsonArray { Count: > 0 } || root["applied"] is JsonArray { Count: > 0 };
        }
        catch (Exception e) when (Records.IsDamage(e))
        {
            return null;
        }
    }

    /// <summary>What a record is known by (Stamp): "" when there is none.</summary>
    internal static string StampOf(GameContext ctx)
    {
        try { return SafeFile.Look(StateFile(ctx)) == Thing.File ? Hashing.Sha256File(StateFile(ctx)) : ""; }
        catch (IOException) { return "?"; }
    }

    internal static bool InPrefix(string root) => root is "documents" or "appdata" or "localappdata" or "locallow";

    /// <summary>
    /// Files are on record by the folder's name ({documents}), and with another prefix that is another folder. So a
    /// record from another prefix is either still true there (OtherPrefix) or about nothing any more (LostPrefix).
    /// </summary>
    void CheckPrefix(GameContext ctx)
    {
        if (Prefix is null || Folders.Same(Prefix, ctx.PrefixDir)) return;
        var used = Overrides.Count > 0 || Files.Values.Any(f => InPrefix(f.Root));
        if (used && (Directory.Exists(Path.Combine(Prefix, "drive_c")) || File.Exists(Path.Combine(Prefix, "user.reg"))))
        {
            OtherPrefix = Prefix;
            return;
        }
        if (used && StillHolds(ctx))
        {
            Prefix = ctx.PrefixDir;      // the prefix was moved with what is in it (a library renamed, a drive mounted elsewhere): the records are true of it
            return;
        }
        if (used) LostPrefix = Prefix;
        foreach (var file in Files.Values.Where(f => InPrefix(f.Root)).ToList())
        {
            if (file.Original is { } original && IsSaved(ctx, original.Sha256)) Lost.Add(file);
            Files.Remove(file.Key);
        }
        Overrides.Clear();
        CreatedDirs.RemoveAll(d => InPrefix(d[..d.IndexOf(':')]));
        Prefix = ctx.PrefixDir;
    }

    /// <summary>Whether the prefix the game has now holds what is on record: a file the manager put there, or one of its Wine settings.</summary>
    bool StillHolds(GameContext ctx)
    {
        if (ctx.PrefixDir is null) return false;
        try
        {
            foreach (var file in Files.Values.Where(f => InPrefix(f.Root) && f.DeployedSha.Length > 0))
            {
                var path = ctx.Resolve(new TargetPath(file.Root, file.Rel));
                if (File.Exists(path) && new FileInfo(path).Length == file.DeployedSize && Hashing.Sha256File(path) == file.DeployedSha) return true;
            }
            if (Overrides.Count == 0) return false;
            var now = WineReg.Read(Path.Combine(ctx.PrefixDir, "user.reg"));
            return Overrides.Values.Any(o => now.GetValueOrDefault(o.Dll) == o.Value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
        {
            return false;
        }
    }

    /// <summary>
    /// An Apply that was cut short (a crash, the power) leaves its journal: each line says what one file was about to become.
    /// Files are replaced in one step, so each is either still the old one or completely the new one, and the file itself says which.
    /// What it was still writing (temporary files, a plugin's output, folders with nothing in them yet) is removed.
    /// </summary>
    /// <param name="lines">the journal's, which have been found to be this home's own</param>
    void Recover(GameContext ctx, HashCache hashes, IReadOnlyList<JsonObject> lines)
    {
        var journal = JournalFile(ctx);
        var unclear = false;
        var made = new List<string>();
        // what goes along: one after the other, so all but the last are done
        (string From, string To, string Mod)? along = null;
        void WasDone((string From, string To, string Mod) move)
        {
            WentAlong.Remove(move.From);
            WentAlong[move.To] = move.Mod;
        }
        foreach (var o in lines)
        {
            try
            {
                if (o["prefix"] is JsonValue prefix)
                {
                    // the game may have been given another prefix since: these files are in the one from then
                    Prefix = prefix.GetValue<string>();
                    ctx = new GameContext(ctx.Game, ctx.GameDir, ctx.Platform, Prefix, ctx.BuildId);
                    continue;
                }
                if (o["roots"] is JsonObject roots)
                {
                    // the same for the player's own folders
                    foreach (var (name, at) in PlacesIn(roots)) Roots[name] = at;
                    ctx = ctx.With(Roots);
                    continue;
                }
                if (o["created_dir"] is JsonValue dir)
                {
                    if (!Moved.IsFolder(dir.GetValue<string>())) continue;
                    made.Add(dir.GetValue<string>());
                    if (!CreatedDirs.Contains(made[^1])) CreatedDirs.Add(made[^1]);
                    continue;
                }
                if (o["along"] is JsonValue from)
                {
                    if (along is { } before) WasDone(before);
                    along = (from.GetValue<string>(), o["to"]!.GetValue<string>(), o["mod"]!.GetValue<string>());
                    continue;
                }
                if (o["stays"] is not null)
                {
                    along = null;
                    continue;
                }
                if (o["key"]?.GetValue<string>() is not { } key) continue;
                if (o["at"]?.GetValue<string>() is { } folder)
                {
                    if (LeftBehind.Find(l => l.Is(folder, key)) is not { } left) continue;
                    var old = left.PathIn(ctx);
                    Discard(old + ".gdimm-new");
                    if ((hashes.Of(old)?.Sha ?? "") == o["back_to"]!.GetValue<string>()) LeftBehind.Remove(left);
                    continue;
                }
                var planned = o["entry"] is JsonObject e ? FileEntry.FromJson(e) : null;
                var current = Files.GetValueOrDefault(key);
                var target = planned ?? current;
                if (target is null) continue;
                if (!target.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    unclear = true;
                    continue;
                }
                key = target.Key;
                var path = ctx.Resolve(new TargetPath(target.Root, target.Rel));
                Discard(path + ".gdimm-new");
                var onDisk = hashes.Of(path)?.Sha ?? "";
                if (planned is not null)
                {
                    // one that the player changed has what they wrote in it, and not what the mod brought
                    if (onDisk == (o["holds"]?.GetValue<string>() ?? planned.DeployedSha)) Files[key] = planned;
                }
                else if (onDisk == (o["back_to"]?.GetValue<string>() ?? current!.Original?.Sha256 ?? "")) Files.Remove(key);
            }
            catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or GdimmException or OddPath)
            {
                unclear |= e is GdimmException;
            }
        }
        if (along is { } last && PathOf(last.From) is { } source && PathOf(last.To) is { } goal)
            try { if (!Path.Exists(ctx.Resolve(source)) && Path.Exists(ctx.Resolve(goal))) WasDone(last); }
            catch (GdimmException) { }
        RemoveUnfinished(ctx);
        RemoveEmptyDirs(ctx, made);
        if (IsEmpty && !unclear)
        {
            AtomicFile.DeleteFolder(ctx.StateDir);      // it was cut short before it changed anything
            return;
        }
        Save(ctx);
        SafeFile.Clear(journal);
    }

    /// <summary>A path from its key; null when it leads nowhere.</summary>
    static TargetPath? PathOf(string key) => Moved.IsFolder(key) ? new TargetPath(key[..key.IndexOf(':')], key[(key.IndexOf(':') + 1)..]) : null;

    /// <summary>What an Apply that stopped had begun to write in the manager's own folder.</summary>
    internal static void RemoveUnfinished(GameContext ctx)
    {
        try
        {
            var building = Path.Combine(ctx.StateDir, "building");
            if (SafeFile.Look(building) != Thing.Nothing) AtomicFile.DeleteFolder(building);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var originals = Path.Combine(ctx.StateDir, "originals");
        if (SafeFile.Look(originals) == Thing.Folder)
            foreach (var file in Directory.GetFiles(originals, "*.gdimm-new")) Discard(file);
    }

    /// <summary>Deletes a leftover file, if it is there and can be deleted: one that stays is untidy, and no reason to stop. Of a link, the link.</summary>
    internal static void Discard(string path)
    {
        try { if (SafeFile.Look(path) is Thing.File or Thing.Link) AtomicFile.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Removes those of these folders (which the manager made) that are empty again.</summary>
    internal void RemoveEmptyDirs(GameContext ctx, IEnumerable<string> dirs)
    {
        foreach (var created in dirs.Distinct().OrderByDescending(d => d.Length).ToList())
        {
            var split = created.IndexOf(':');
            var root = ctx.RootDir(created[..split], out _);
            if (root is null) continue;
            var dir = Path.Combine(root, created[(split + 1)..]);
            if (SafeFile.Look(dir) != Thing.Folder) CreatedDirs.Remove(created);      // gone, or something else now: a link is nobody's to delete
            else if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                CreatedDirs.Remove(created);
            }
        }
    }

    public void Save(GameContext ctx)
    {
        SafeFile.Folder(ctx.StateDir);
        var root = new JsonObject
        {
            ["format"] = 1,
            ["manager"] = ManagerInfo.Version,
            ["game"] = ctx.Game.Key,
            ["build_id"] = BuildId,
            ["prefix"] = Prefix,
            ["roots"] = new JsonObject(Roots.Where(r => Files.Values.Any(f => f.Root == r.Key) || CreatedDirs.Any(d => d.StartsWith(r.Key + ":", StringComparison.Ordinal)))
                .OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new KeyValuePair<string, JsonNode?>(r.Key, r.Value))),
            ["applied"] = new JsonArray([.. Applied.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id, ["name"] = a.Name, ["version"] = a.Version, ["content_id"] = a.ContentId, ["multiplayer"] = a.Multiplayer.ToString(),
                ["settings"] = new JsonObject(a.Settings.Select(s => new KeyValuePair<string, JsonNode?>(s.Key, s.Value))),
                ["personal"] = new JsonArray([.. a.Personal.Select(x => (JsonNode)x)]),
                ["plugins"] = new JsonArray([.. a.Plugins.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["version"] = p.Version, ["build"] = p.Build })]),
                ["left_out"] = new JsonArray([.. a.LeftOut.Select(x => (JsonNode)x)]),
                ["changes_files_of"] = new JsonArray([.. a.ChangesFilesOf.Select(x => (JsonNode)x)]),
                ["wins_over"] = new JsonArray([.. a.WinsOver.Select(x => (JsonNode)x)]),
                ["won_through"] = new JsonObject(a.WonThrough.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => new KeyValuePair<string, JsonNode?>(w.Key, w.Value))),
                ["list_order"] = new JsonArray([.. a.ListOrder.Select(x => (JsonNode)new JsonObject { ["list"] = x.List, ["should"] = x.Should, ["stands"] = x.Stands })]),
            })]),
            ["files"] = new JsonArray([.. Files.Values.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (JsonNode)f.ToJson())]),
            ["dll_overrides"] = new JsonArray([.. Overrides.Values.Select(o => (JsonNode)new JsonObject
            {
                ["dll"] = o.Dll, ["previous"] = o.Previous, ["value"] = o.Value, ["owners"] = new JsonArray([.. o.Owners.Select(x => (JsonNode)x)]),
            })]),
            ["created_dirs"] = new JsonArray([.. CreatedDirs.Select(d => (JsonNode)d)]),
        };
        var numbered = NumberedDirs.Where(d => CreatedDirs.Any(c => c.Equals(d.Key, StringComparison.OrdinalIgnoreCase))).OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new KeyValuePair<string, JsonNode?>(d.Key, d.Value)).ToList();
        if (numbered.Count > 0) root["numbered_dirs"] = new JsonObject(numbered);
        // only between an Apply that stopped and the next one
        if (WentAlong.Count > 0) root["went_along"] = new JsonObject(WentAlong.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => new KeyValuePair<string, JsonNode?>(w.Key, w.Value)));
        if (LeftBehind.Count > 0) root["left_behind"] = new JsonArray([.. LeftBehind.Select(l => (JsonNode)new JsonObject { ["folder"] = l.Folder, ["file"] = l.Entry.ToJson() })]);
        if (LeftDirs.Count > 0) root["left_dirs"] = new JsonArray([.. LeftDirs.Select(d => (JsonNode)new JsonObject { ["folder"] = d.Folder, ["dir"] = d.Dir })]);
        if (TakenOver) root["taken_over"] = true;
        AtomicFile.WriteAllText(StateFile(ctx), Records.Marked(root, ctx, Key ?? throw new InvalidOperationException("a record is only written by the home that read it")));
    }
}

/// <summary>SHA-256 of files, remembered while the file's size and time stay the same.</summary>
public sealed class HashCache
{
    readonly Dictionary<string, (long Length, long Ticks, string Sha)> _known = new(StringComparer.Ordinal);

    public (string Sha, long Size)? Of(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        var ticks = info.LastWriteTimeUtc.Ticks;
        if (_known.TryGetValue(path, out var k) && k.Length == info.Length && k.Ticks == ticks) return (k.Sha, k.Length);
        // a pipe has no size, and reading it would wait for ever
        if (info.Length == 0 && !SafeFile.IsOrdinary(path)) throw new IOException($"{path} is not an ordinary file.");
        var sha = Hashing.Sha256File(path);
        _known[path] = (info.Length, ticks, sha);
        return (sha, info.Length);
    }

    public void Forget(string path) => _known.Remove(path);

    /// <summary>A file has another name now, or a second one: what is known of it holds there too, as long as its size and time are the same.</summary>
    public void Carry(string from, string to)
    {
        if (_known.TryGetValue(from, out var known)) _known[to] = known;
        else _known.Remove(to);
    }

    /// <summary>A file that was just written, with the hash that was worked out while writing: it needn't be read again to know it.</summary>
    public void Remember(string path, string sha)
    {
        var info = new FileInfo(path);
        if (info.Exists) _known[path] = (info.Length, info.LastWriteTimeUtc.Ticks, sha);
    }
}

/// <summary>
/// Wine's DLL overrides in a Proton prefix (user.reg). A mod that comes in as winhttp.dll, version.dll, dinput8.dll...
/// is only loaded on Linux when Wine is told to prefer the game folder's copy. Setting it here replaces the
/// "paste WINEDLLOVERRIDES=... into the launch options" step.
/// </summary>
public static class WineReg
{
    const string SectionName = @"[Software\\Wine\\DllOverrides]";

    static bool IsSection(string line) =>
        line.StartsWith(SectionName, StringComparison.OrdinalIgnoreCase) && (line.Length == SectionName.Length || line[SectionName.Length] == ' ');

    static (string Name, string Value)? ParseValue(string line)
    {
        if (!line.StartsWith('"')) return null;
        var end = line.IndexOf("\"=\"", 1, StringComparison.Ordinal);
        if (end < 0 || !line.EndsWith('"') || line.Length < end + 4) return null;
        return (line[1..end], line[(end + 3)..^1]);
    }

    public static Dictionary<string, string> Read(string userReg)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inside = false;
        if (!SafeFile.IsOrdinary(userReg)) throw new GdimmException($"{userReg} is not an ordinary file, so its Wine settings can't be read.");
        foreach (var line in File.ReadLines(userReg, Encoding.Latin1))
        {
            if (!inside)
            {
                inside = IsSection(line);
                continue;
            }
            if (line.Length == 0 || line.StartsWith('[')) break;
            if (ParseValue(line) is { } value) values[value.Name] = value.Value;
        }
        return values;
    }

    /// <summary>Sets (or with a null value removes) overrides, and leaves every other line of the file as it was.</summary>
    public static void Apply(string userReg, IReadOnlyList<(string Dll, string? Value)> edits)
    {
        if (edits.Count == 0) return;
        var text = File.ReadAllText(userReg, Encoding.Latin1);
        var lines = text.Split('\n').ToList();
        var start = lines.FindIndex(IsSection);
        if (start < 0)
        {
            if (edits.All(e => e.Value is null)) return;
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            lines.Add("");
            lines.Add($"{SectionName} {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            lines.Add($"#time={DateTime.UtcNow.ToFileTimeUtc():x}");
            start = lines.Count - 2;
            lines.Add("");
        }
        var end = start + 1;
        while (end < lines.Count && lines[end].Length > 0 && !lines[end].StartsWith('[')) end++;
        foreach (var (dll, value) in edits)
        {
            var at = -1;
            for (var i = start + 1; i < end; i++)
                if (ParseValue(lines[i]) is { } v && v.Name.Equals(dll, StringComparison.OrdinalIgnoreCase)) at = i;
            if (value is null)
            {
                if (at >= 0) { lines.RemoveAt(at); end--; }
            }
            else if (at >= 0) lines[at] = $"\"{dll}\"=\"{value}\"";
            else { lines.Insert(end, $"\"{dll}\"=\"{value}\""); end++; }
        }
        SafeFile.Copy(userReg, userReg + ".gdimm-backup");
        AtomicFile.WriteAllBytes(userReg, Encoding.Latin1.GetBytes(string.Join('\n', lines)));
    }
}
