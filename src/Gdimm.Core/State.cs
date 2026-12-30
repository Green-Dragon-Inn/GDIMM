using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

public sealed record OriginalInfo(string Sha256, long Size);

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

    public string Key => Root + ":" + Rel.ToLowerInvariant();
    public string Shown => "{" + Root + "}/" + Rel;

    public bool SameAs(FileEntry? other) =>
        other is not null && Root == other.Root && Rel == other.Rel && Original == other.Original && DeployedSha == other.DeployedSha &&
        Config == other.Config && Recipe == other.Recipe && (IniKeys ?? []).SequenceEqual(other.IniKeys ?? []) && Owners.SequenceEqual(other.Owners);      // not Customized: the file itself shows that, until the manager next writes it

    public JsonObject ToJson() => new()
    {
        ["root"] = Root, ["rel"] = Rel,
        ["original"] = Original is null ? null : new JsonObject { ["sha256"] = Original.Sha256, ["size"] = Original.Size },
        ["deployed"] = DeployedSha, ["size"] = DeployedSize,
        ["owners"] = new JsonArray([.. Owners.Select(o => (JsonNode)o)]),
        ["config"] = Config, ["customized"] = Customized, ["recipe"] = Recipe,
        ["ini"] = IniKeys is null ? null : new JsonArray([.. IniKeys.Select(k => (JsonNode)new JsonObject { ["section"] = k.Section, ["key"] = k.Key, ["before"] = k.Before, ["new_section"] = k.NewSection, ["set"] = k.Set })]),
    };

    public static FileEntry FromJson(JsonObject o) => new()
    {
        Root = o["root"]!.GetValue<string>(), Rel = o["rel"]!.GetValue<string>(),
        Original = o["original"] is JsonObject orig ? new OriginalInfo(orig["sha256"]!.GetValue<string>(), orig["size"]!.GetValue<long>()) : null,
        DeployedSha = o["deployed"]!.GetValue<string>(), DeployedSize = o["size"]?.GetValue<long>() ?? 0,
        Owners = [.. (o["owners"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
        Config = o["config"]?.GetValue<bool>() ?? false, Customized = o["customized"]?.GetValue<bool>() ?? false, Recipe = o["recipe"]?.GetValue<string>(),
        IniKeys = o["ini"] is not JsonArray ini ? null : [.. ini.Select(k => new IniKey(k!["section"]!.GetValue<string>(), k["key"]!.GetValue<string>(), k["before"]?.GetValue<string>(), k["new_section"]!.GetValue<bool>(), k["set"]?.GetValue<string>()))],
    };
}

/// <summary>A plugin that made files for a mod, in the build that made them.</summary>
public sealed record UsedPlugin(string Id, string Name, string Version, string Build);

/// <summary>A mod as it is in the game right now.</summary>
public sealed record AppliedMod(string Id, string Name, string Version, string ContentId, Multiplayer Multiplayer, IReadOnlyDictionary<string, string> Settings)
{
    /// <summary>The settings that differ from the mod's defaults, as "a=1;b=x" (values escaped like in a web address, so the text has no spaces).</summary>
    public string SettingsText => string.Join(';', Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + Uri.EscapeDataString(s.Value)));

    // What a record from before 0.6.9 doesn't have: it is read as "none", and the next Apply writes it down.
    /// <summary>The plugins its "derive" and "build" steps use, by id.</summary>
    public IReadOnlyList<UsedPlugin> Plugins { get; init; } = [];
    /// <summary>The parts of it that were left out because the game's own file is another version (only_if_crc): "{game}/data/a.scd:lua/a.lua".</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
    /// <summary>For a "local" mod: the ids of the mods everyone needs whose files it changes.</summary>
    public IReadOnlyList<string> ChangesFilesOf { get; init; } = [];

    /// <summary>Whether it counts in the multiplayer fingerprint: everyone needs it, or it changes the files of a mod that everyone needs.</summary>
    public bool Counts => Multiplayer == Multiplayer.Everyone || ChangesFilesOf.Count > 0;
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

    public bool IsEmpty => Files.Count == 0 && Applied.Count == 0 && Overrides.Count == 0 && CreatedDirs.Count == 0;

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
                        Plugins = [.. (o["plugins"] as JsonArray ?? []).Select(n => new UsedPlugin(n!["id"]!.GetValue<string>(), n["name"]!.GetValue<string>(), n["version"]!.GetValue<string>(), n["build"]!.GetValue<string>()))],
                        LeftOut = [.. (o["left_out"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
                        ChangesFilesOf = [.. (o["changes_files_of"] as JsonArray ?? []).Select(n => n!.GetValue<string>())],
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
            }
            catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or InvalidCastException or ArgumentException)
            {
                throw new GdimmException($"GDIMM's record of what it changed in this game can't be read ({file}). \"Revert to the original game\" puts this right. For a game that isn't from Steam: repair or reinstall it, and delete its .gdimm folder.");
            }
        }
        state.Recover(ctx, hashes);
        return state;
    }

    /// <summary>
    /// An Apply that was cut short (a crash, the power) leaves its journal: each line says what one file was about to become.
    /// Files are replaced in one step, so each is either still the old one or completely the new one, and the file itself says which.
    /// </summary>
    void Recover(GameContext ctx, HashCache hashes)
    {
        var journal = JournalFile(ctx);
        if (!File.Exists(journal)) return;
        foreach (var line in File.ReadAllLines(journal))
        {
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o) continue;
                if (o["created_dir"] is JsonValue dir)
                {
                    if (!CreatedDirs.Contains(dir.GetValue<string>())) CreatedDirs.Add(dir.GetValue<string>());
                    continue;
                }
                var key = o["key"]!.GetValue<string>();
                var planned = o["entry"] is JsonObject e ? FileEntry.FromJson(e) : null;
                var current = Files.GetValueOrDefault(key);
                var target = planned ?? current;
                if (target is null) continue;
                var onDisk = hashes.Of(ctx.Resolve(new TargetPath(target.Root, target.Rel)))?.Sha ?? "";
                if (planned is not null)
                {
                    if (onDisk == planned.DeployedSha) Files[key] = planned;
                }
                else if (onDisk == (o["back_to"]?.GetValue<string>() ?? current!.Original?.Sha256 ?? "")) Files.Remove(key);
            }
            catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or GdimmException) { }
        }
        Save(ctx);
        File.Delete(journal);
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
            ["applied"] = new JsonArray([.. Applied.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id, ["name"] = a.Name, ["version"] = a.Version, ["content_id"] = a.ContentId, ["multiplayer"] = a.Multiplayer.ToString(),
                ["settings"] = new JsonObject(a.Settings.Select(s => new KeyValuePair<string, JsonNode?>(s.Key, s.Value))),
                ["plugins"] = new JsonArray([.. a.Plugins.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["version"] = p.Version, ["build"] = p.Build })]),
                ["left_out"] = new JsonArray([.. a.LeftOut.Select(x => (JsonNode)x)]),
                ["changes_files_of"] = new JsonArray([.. a.ChangesFilesOf.Select(x => (JsonNode)x)]),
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
