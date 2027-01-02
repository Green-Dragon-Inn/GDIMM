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

    /// <summary>A mod's file that is the player's to edit. With an original it was the player's from the start, and no mod's (records from 0.9.0 and before say otherwise).</summary>
    internal bool PlayersOwn => Config && Original is null;

    public string Key => Root + ":" + Rel.ToLowerInvariant();
    public string Shown => "{" + Root + "}/" + Rel;

    public bool SameAs(FileEntry? other) =>
        other is not null && Root == other.Root && Rel == other.Rel && Original == other.Original && DeployedSha == other.DeployedSha &&
        Config == other.Config && Recipe == other.Recipe && (IniKeys ?? []).SequenceEqual(other.IniKeys ?? []) &&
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
        ["config_sha"] = ConfigSha, ["written_over"] = WrittenOver,
    };

    public static FileEntry FromJson(JsonObject o) => new()
    {
        Root = o["root"]!.GetValue<string>(), Rel = o["rel"]!.GetValue<string>(),
        Original = o["original"] is JsonObject orig ? new OriginalInfo(orig["sha256"]!.GetValue<string>(), orig["size"]!.GetValue<long>()) { Mode = (UnixFileMode?)orig["mode"]?.GetValue<int>() } : null,
        DeployedSha = o["deployed"]!.GetValue<string>(), DeployedSize = o["size"]?.GetValue<long>() ?? 0,
        Owners = [.. (o["owners"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
        Config = o["config"]?.GetValue<bool>() ?? false, Customized = o["customized"]?.GetValue<bool>() ?? false, Recipe = o["recipe"]?.GetValue<string>(),
        IniKeys = o["ini"] is not JsonArray ini ? null : [.. ini.Select(k => new IniKey(k!["section"]!.GetValue<string>(), k["key"]!.GetValue<string>(), k["before"]?.GetValue<string>(), k["new_section"]!.GetValue<bool>(), k["set"]?.GetValue<string>()))],
        AddedLines = o["lines"] is not JsonArray lines ? null : [.. lines.Select(l => new AddedLine(l!["section"]?.GetValue<string>(), l["line"]!.GetValue<string>(), l["new_section"]!.GetValue<bool>()))],
        Arranged = o["arranged"]?.GetValue<bool>() ?? false, CantRun = o["cant_run"]?.GetValue<bool>() ?? false,
        Bytes = o["bytes"] is not JsonArray bytes ? null : [.. bytes.Select(b => new PatchedBytes(b!["at"]!.GetValue<long>(), b["before"]!.GetValue<string>(), b["set"]!.GetValue<string>()))],
        ConfigSha = o["config_sha"]?.GetValue<string>(), WrittenOver = o["written_over"]?.GetValue<bool>() ?? false,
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
/// The place of a mod's line in a list that the player (or the game) has put into another order than the manager would.
/// </summary>
/// <param name="List">the file, and the section in it when the line belongs in one: "{game}/mods.txt", "{game}/a.ini[Mods]"</param>
/// <param name="Should">its place among all mods' lines there as the manager puts them in, from 1; the same on every PC with these mods</param>
/// <param name="Stands">its place among them as they stand</param>
public sealed record ListPlace(string List, int Should, int Stands);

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
    public bool IsEmpty => Files.Count == 0 && Applied.Count == 0 && Overrides.Count == 0;

    static string StateFile(GameContext ctx) => Path.Combine(ctx.StateDir, "state.json");
    public static string JournalFile(GameContext ctx) => Path.Combine(ctx.StateDir, "journal.jsonl");
    public static string BackupFile(GameContext ctx, string sha256) => Path.Combine(ctx.StateDir, "originals", sha256);

    public static GameState Load(GameContext ctx, HashCache hashes)
    {
        var state = new GameState();
        var file = StateFile(ctx);
        if (File.Exists(file))
        {
            JsonObject root;
            try
            {
                root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new JsonException();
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
                    state.Overrides[entry.Dll] = entry;
                }
                foreach (var item in root["created_dirs"] as JsonArray ?? []) state.CreatedDirs.Add(item!.GetValue<string>());
                state.BuildId = root["build_id"]?.GetValue<string>();
                state.Prefix = root["prefix"]?.GetValue<string>();
            }
            catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or InvalidCastException or ArgumentException)
            {
                throw new GdimmException($"GDIMM's record of what it changed in this game can't be read ({file}). \"Revert to the original game\" puts this right. For a game that isn't from Steam: repair or reinstall it, and delete its .gdimm folder.");
            }
        }
        state.Recover(ctx, hashes);
        state.CheckPrefix(ctx);
        try { state.Stamp = File.Exists(file) ? Hashing.Sha256File(file) : ""; }
        catch (IOException) { state.Stamp = "?"; }
        return state;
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
            if (!Directory.Exists(dir)) return false;
            if (File.Exists(Path.Combine(dir, "journal.jsonl"))) return true;      // being applied, or cut short: something is in there
            var file = Path.Combine(dir, "state.json");
            if (!File.Exists(file)) return false;
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root) return null;
            return root["files"] is JsonArray { Count: > 0 } || root["dll_overrides"] is JsonArray { Count: > 0 } || root["applied"] is JsonArray { Count: > 0 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    static bool InPrefix(string root) => root is "documents" or "appdata" or "localappdata" or "locallow";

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
            if (file.Original is { } original && File.Exists(BackupFile(ctx, original.Sha256))) Lost.Add(file);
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
    void Recover(GameContext ctx, HashCache hashes)
    {
        var journal = JournalFile(ctx);
        if (!File.Exists(journal)) return;
        string[] lines;
        try
        {
            using var reader = new StreamReader(new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.None));
            lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            Busy = true;
            return;      // an Apply has it open: it is being done right now, not cut short
        }
        var stateDir = ctx.StateDir;
        var unclear = false;
        var made = new List<string>();
        foreach (var line in lines)
        {
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o) continue;
                if (o["prefix"] is JsonValue prefix)
                {
                    // the game may have been given another prefix since: these files are in the one from then
                    Prefix = prefix.GetValue<string>();
                    ctx = new GameContext(ctx.Game, ctx.GameDir, ctx.Platform, Prefix, ctx.BuildId);
                    continue;
                }
                if (o["created_dir"] is JsonValue dir)
                {
                    made.Add(dir.GetValue<string>());
                    if (!CreatedDirs.Contains(made[^1])) CreatedDirs.Add(made[^1]);
                    continue;
                }
                var key = o["key"]!.GetValue<string>();
                var planned = o["entry"] is JsonObject e ? FileEntry.FromJson(e) : null;
                var current = Files.GetValueOrDefault(key);
                var target = planned ?? current;
                if (target is null) continue;
                var path = ctx.Resolve(new TargetPath(target.Root, target.Rel));
                Discard(path + ".gdimm-new");
                var onDisk = hashes.Of(path)?.Sha ?? "";
                if (planned is not null)
                {
                    if (onDisk == planned.DeployedSha) Files[key] = planned;
                }
                else if (onDisk == (o["back_to"]?.GetValue<string>() ?? current!.Original?.Sha256 ?? "")) Files.Remove(key);
            }
            catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or GdimmException)
            {
                unclear |= e is GdimmException;
            }
        }
        RemoveUnfinished(ctx);
        RemoveEmptyDirs(ctx, made);
        if (IsEmpty && !unclear)
        {
            AtomicFile.DeleteFolder(stateDir);      // it was cut short before it changed anything
            return;
        }
        Save(ctx);
        File.Delete(journal);
    }

    /// <summary>What an Apply that stopped had begun to write in the manager's own folder.</summary>
    internal static void RemoveUnfinished(GameContext ctx)
    {
        Discard(Path.Combine(ctx.StateDir, "building"));
        var originals = Path.Combine(ctx.StateDir, "originals");
        if (Directory.Exists(originals))
            foreach (var file in Directory.GetFiles(originals, "*.gdimm-new")) Discard(file);
    }

    /// <summary>Deletes a leftover, if it is there and can be deleted: one that stays is untidy, and no reason to stop.</summary>
    internal static void Discard(string path)
    {
        try
        {
            if (File.Exists(path)) AtomicFile.Delete(path);
            else if (Directory.Exists(path)) AtomicFile.DeleteFolder(path);
        }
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
            if (!Directory.Exists(dir)) CreatedDirs.Remove(created);
            else if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                CreatedDirs.Remove(created);
            }
        }
    }

    public void Save(GameContext ctx)
    {
        Directory.CreateDirectory(ctx.StateDir);
        var root = new JsonObject
        {
            ["format"] = 1,
            ["manager"] = ManagerInfo.Version,
            ["game"] = ctx.Game.Key,
            ["build_id"] = BuildId,
            ["prefix"] = Prefix,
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
        AtomicFile.WriteAllText(StateFile(ctx), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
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
        File.Copy(userReg, userReg + ".gdimm-backup", overwrite: true);
        AtomicFile.WriteAllBytes(userReg, Encoding.Latin1.GetBytes(string.Join('\n', lines)));
    }
}
