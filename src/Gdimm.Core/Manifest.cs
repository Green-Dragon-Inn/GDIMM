using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>Who needs a mod for a multiplayer game to work.</summary>
public enum Multiplayer
{
    /// <summary>Only changes your own game or screen. Not part of the fingerprint.</summary>
    Local,
    /// <summary>Only the host needs it. Not part of the fingerprint.</summary>
    Host,
    /// <summary>Every player needs the same build with the same settings.</summary>
    Everyone,
}

public sealed record GameRef(string Key, int? SteamAppId, string Name, IReadOnlyList<string> Probe, IReadOnlyList<string> TestedBuilds)
{
    /// <summary>Pictures of the game that come in this package, for the manager's window: paths in the package.</summary>
    public string? Icon { get; init; }
    public string? Banner { get; init; }
    /// <summary>Where the game usually is, for a game that Steam can't point to: see GameHints.</summary>
    public IReadOnlyList<string> LookIn { get; init; } = [];

    public string? Picture(ArtKind kind) => kind == ArtKind.Icon ? Icon : Banner;
}

public sealed record Requirement(string Id, VersionRange? Range);

public enum SettingType { Integer, Boolean, Choice, Text, Key }

public sealed record SettingChoice(string Value, string Label);

public sealed record SettingDef(
    string Id, string Label, SettingType Type, string Default, long? Min, long? Max,
    IReadOnlyList<SettingChoice> Choices, string? Note, string TrueText, string FalseText, bool KeyAsName = false, string Section = "")
{
    /// <summary>It is the player's own (a hotkey, a UI scale) and may differ between friends: it doesn't count in the multiplayer fingerprint.</summary>
    public bool Personal { get; init; }

    /// <summary>The value as the manager stores it: a key becomes its key code, whatever way it was written.</summary>
    public string Normalize(string value) => Type == SettingType.Key && KeyNames.TryParse(value, out var code) ? code.ToString() : value;

    /// <summary>What somebody types on the command line: "on", "yes" and "1" are true for a switch.</summary>
    public string Typed(string value) => Type != SettingType.Boolean ? value : value.ToLowerInvariant() switch { "on" or "yes" or "1" or "true" => "true", "off" or "no" or "0" or "false" => "false", _ => value };

    /// <summary>The value as a player reads it: "F8" for the key 119.</summary>
    public string Shown(string value) => Type switch
    {
        SettingType.Key when int.TryParse(value, out var code) => KeyNames.Name(code),
        SettingType.Choice => Choices.FirstOrDefault(c => c.Value == value)?.Label ?? value,
        SettingType.Boolean => value == "true" ? "on" : "off",
        _ => value,
    };

    /// <summary>null when the value is fine, else what is wrong with it.</summary>
    public string? Check(string value)
    {
        switch (Type)
        {
            case SettingType.Integer:
                if (!long.TryParse(value, out var n)) return $"{Label}: '{value}' is not a whole number";
                if (Min is { } min && n < min) return $"{Label}: the smallest value is {min}";
                if (Max is { } max && n > max) return $"{Label}: the largest value is {max}";
                return null;
            case SettingType.Boolean:
                return value is "true" or "false" ? null : $"{Label}: use true or false";
            case SettingType.Key:
                return KeyNames.TryParse(value, out _) ? null : $"{Label}: '{value}' is not a key (examples: F8, K, Insert, Numpad5)";
            case SettingType.Choice:
                return Choices.Any(c => c.Value == value) ? null : $"{Label}: '{value}' is not one of {string.Join(", ", Choices.Select(c => c.Value))}";
            default:
                return value.Contains('\n') || value.Contains('\r') ? $"{Label}: one line only" : null;
        }
    }

    /// <summary>The value as it is written into the game's files.</summary>
    public string Render(string value) => Type switch
    {
        SettingType.Boolean => value == "true" ? TrueText : FalseText,
        SettingType.Key when KeyAsName && int.TryParse(value, out var code) => KeyNames.Name(code),
        _ => value,
    };
}

/// <summary>A step is only done when all of this holds.</summary>
public sealed record Condition(IReadOnlyList<string>? Platforms, IReadOnlyDictionary<string, string>? Settings);

public enum CopyMode
{
    /// <summary>The mod's file wins; what was there before is kept as the original and put back when the mod goes.</summary>
    Replace,
    /// <summary>A file the player may edit: it is installed if missing, and the player's own edits are never overwritten.</summary>
    Config,
    /// <summary>The file must not exist in the game already.</summary>
    New,
}

/// <summary>A place in one of the folders a mod may write to, e.g. "{game}/x86/mods/RandomAI.dll".</summary>
public sealed record TargetPath(string Root, string Rel)
{
    public static readonly string[] Roots = ["game", "documents", "appdata", "localappdata", "locallow", "config", "data"];

    /// <summary>Two spellings of one file (Windows doesn't tell them apart) give the same key.</summary>
    public string Key => Root + ":" + Rel.ToLowerInvariant();

    public override string ToString() => "{" + Root + "}/" + Rel;

    public TargetPath Combine(string relative) => new(Root, Rel.Length == 0 ? relative : Rel + "/" + relative);

    /// <summary>". Did you mean {game}?" for a folder that isn't one; nothing when none is like it.</summary>
    static string Nearest(string name)
    {
        var word = Regex.Replace(name.ToLowerInvariant(), "[^a-z]", "");
        // {gamedir}, {docs}, {mydocuments}: more than a slip, and still clear
        var root = Roots.FirstOrDefault(r => r == word) ?? KnownKeys.Nearest(word, Roots) ?? (word.Length < 3 ? null : Roots.FirstOrDefault(r => r != "data" && word.Contains(r) || r.StartsWith(word[..3], StringComparison.Ordinal)));
        return root is null ? "" : $". Did you mean {{{root}}}?";
    }

    public static TargetPath Parse(string text, bool allowRootItself = false)
    {
        var match = Regex.Match(text, @"^\{([^{}/\\]+)\}(?:[/\\](.*))?$", RegexOptions.Singleline);
        if (!match.Success) throw new GdimmException($"'{text}': a path starts with the folder it is in, like {{game}}/bin/file.dll");
        var root = match.Groups[1].Value;
        if (!Roots.Contains(root)) throw new GdimmException($"'{text}': unknown folder {{{root}}}{Nearest(root)} (known: {string.Join(", ", Roots.Select(r => "{" + r + "}"))})");
        var rel = match.Groups[2].Success ? PathRules.Normalize(match.Groups[2].Value, text) : "";
        if (rel.Length == 0 && !allowRootItself) throw new GdimmException($"'{text}': name a file or folder inside {{{root}}}");
        return new TargetPath(root, rel);
    }
}

public static class PathRules
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// A relative path with forward slashes that can't leave its folder and works on Windows and Linux.
    /// Mods come from other people: this is what keeps a package from writing outside the folders it names.
    /// </summary>
    public static string Normalize(string path, string shownAs)
    {
        var parts = path.Split('/', '\\');
        var kept = new List<string>();
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (part is "." or "..") throw new GdimmException($"'{shownAs}': '.' and '..' are not allowed in paths");
            if (part.IndexOfAny([':', '*', '?', '"', '<', '>', '|', '\0']) >= 0 || part.Any(char.IsControl))
                throw new GdimmException($"'{shownAs}': '{part}' has a character that file names can't have");
            if (part.EndsWith('.') || part.EndsWith(' ') || part.StartsWith(' '))
                throw new GdimmException($"'{shownAs}': '{part}' starts or ends with a space or dot");
            var stem = part.Split('.')[0];
            if (Reserved.Contains(stem)) throw new GdimmException($"'{shownAs}': '{part}' is a reserved name on Windows");
            if (part.Equals(".gdimm", StringComparison.OrdinalIgnoreCase)) throw new GdimmException($"'{shownAs}': .gdimm is the manager's own folder");
            kept.Add(part);
        }
        return string.Join('/', kept);
    }
}

public sealed record BytePatch(long Offset, byte[] Old, byte[] New, string? Name);

/// <summary>Find a byte pattern ("0f 84 ?? ?? 00 00", ?? is any byte) and overwrite it ("eb 56 ?? ?? 90 90", ?? keeps the byte).</summary>
public sealed record FindPatch(string Pattern, string Replace, int Occurrences, string? Name);

/// <summary>A folder that the game, or a mod loader in it, loads everything from. Only: the names of the files that count ("*.dll"); none: every file.</summary>
public sealed record LoadsFrom(TargetPath In, IReadOnlyList<string> Only);

/// <summary>A text that comes with the mod for the player to read in the manager: a readme, a list of what each cheat does.</summary>
public sealed record DocRef(string Title, string File);

public abstract record Op(Condition? When);
public sealed record CopyOp(string From, TargetPath To, CopyMode Mode, Condition? When) : Op(When)
{
    /// <summary>The files are programs or scripts: on Linux they get the permission to run.</summary>
    public bool Executable { get; init; }
    /// <summary>Hashes of the versions of the game's own file that this one may replace, and "absent" when the game may have none; empty: any.</summary>
    public IReadOnlyList<string> Expect { get; init; } = [];
    /// <summary>The named order whose number takes the place of {order} in To, where the game goes by the names of the files. null: To is as it is.</summary>
    public string? Order { get; init; }
}
public sealed record RemoveOp(TargetPath File, Condition? When) : Op(When)
{
    /// <summary>As for a copy step.</summary>
    public IReadOnlyList<string> Expect { get; init; } = [];
}
public sealed record PatchOp(TargetPath File, IReadOnlyList<string> Expect, IReadOnlyList<BytePatch> Bytes, IReadOnlyList<FindPatch> Find, Condition? When) : Op(When);
/// <summary>Patches: one for each version of the game's file that the mod is for. The one that was made from the player's is used.</summary>
public sealed record DeltaOp(TargetPath File, IReadOnlyList<string> Patches, Condition? When) : Op(When);
public sealed record IniOp(TargetPath File, IReadOnlyList<(string Section, string Key, string Value)> Set, Condition? When) : Op(When);
/// <summary>
/// Lines that have to be in a text file, whoever else puts some there. Section: the part of an ini-style file they
/// belong in ("" is what comes before the first header); null: anywhere in the file. Create: the file is made if there is none.
/// </summary>
public sealed record LinesOp(TargetPath File, string? Section, IReadOnlyList<string> Add, bool Create, Condition? When) : Op(When);
public sealed record DllOverrideOp(IReadOnlyDictionary<string, string> Dlls, Condition? When) : Op(When);

/// <summary>
/// One entry for an archive: a file of the package ("from"; with Deflated it is already compressed the way a zip stores
/// it), or a text with {setting.x} in it. OnlyIfCrc: the original entry's checksum; when the player's differs, this
/// entry is left out. Overrides: mods whose version of this entry this one already contains.
/// </summary>
public sealed record ArchiveEntry(string Entry, string? From, bool Deflated, string? Text, uint? OnlyIfCrc, IReadOnlyList<string> Overrides);

/// <summary>Replace entries inside a zip archive of the game, or add some. Create: the archive is made if the game has none.</summary>
public sealed record ArchiveOp(TargetPath File, IReadOnlyList<string> Expect, bool Create, IReadOnlyList<ArchiveEntry> Replace, IReadOnlyList<ArchiveEntry> Add, Condition? When) : Op(When);

/// <summary>
/// A file that is worked out from another file once all mods have changed that one: a checksum or signature file the
/// game checks. How it is worked out is one game's own business, so a plugin does it: "plugin.id/name".
/// </summary>
public sealed record DeriveOp(TargetPath File, TargetPath From, string With, Condition? When) : Op(When)
{
    public string PluginId => With[..With.IndexOf('/')];
    public string MakerName => With[(With.IndexOf('/') + 1)..];
}

/// <summary>
/// Files that are handed to a plugin, which puts them into the game in the game's own way (into its data files, say):
/// every file below From, under the name As/…. What becomes of them is the plugin's business: "plugin.id/name".
/// </summary>
public sealed record BuildOp(string From, string As, string With, Condition? When) : Op(When)
{
    public string PluginId => With[..With.IndexOf('/')];
    public string BuilderName => With[(With.IndexOf('/') + 1)..];
}

/// <summary>mod.json: everything the manager knows about a mod. It is data only: a package can't run code.</summary>
public sealed class Manifest
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required ModVersion Version { get; init; }
    public required IReadOnlyList<string> Authors { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<string> Changes { get; init; }
    public string? Homepage { get; init; }
    public string? AfterInstall { get; init; }
    public string? SourceCommit { get; init; }
    public required GameRef Game { get; init; }
    public required Multiplayer Multiplayer { get; init; }
    public required IReadOnlyList<Requirement> Requires { get; init; }
    /// <summary>Plugins it needs, and which versions of them are good enough.</summary>
    public IReadOnlyList<Requirement> RequiresPlugins { get; init; } = [];
    public required IReadOnlyList<string> Conflicts { get; init; }
    /// <summary>The mods whose files, archive entries and settings this one's are used over, when both bring them (a patch that makes mods fit together).</summary>
    public IReadOnlyList<string> Overrides { get; init; } = [];
    /// <summary>The mods that are loaded before this one when they are on, and those that are loaded after it. Unlike Requires it switches nothing on (LoadOrder).</summary>
    public IReadOnlyList<string> LoadAfter { get; init; } = [];
    public IReadOnlyList<string> LoadBefore { get; init; } = [];
    /// <summary>What it says about named orders, by their names.</summary>
    public IReadOnlyDictionary<string, OrderRules> Orders { get; init; } = new Dictionary<string, OrderRules>();
    public ModVersion? MinManager { get; init; }
    /// <summary>The version of the game it was made for, as people say it: "0.219.14 (Ashlands)". It decides nothing.</summary>
    public string? MadeFor { get; init; }
    public IReadOnlyList<LoadsFrom> LoadsFrom { get; init; } = [];
    /// <summary>For a loader: where the files of ordinary zips made for it go (Import.cs). Nothing for the mod itself.</summary>
    public IReadOnlyList<ImportRules> Imports { get; init; } = [];
    public required IReadOnlyList<SettingDef> Settings { get; init; }
    public required IReadOnlyList<Op> Install { get; init; }
    public IReadOnlyList<DocRef> Docs { get; init; } = [];
    /// <summary>Where newer versions are announced: the address of a feed file (see docs/PACKAGE_FORMAT.md).</summary>
    public string? Updates { get; init; }
    public required JsonObject Json { get; init; }

    public static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9._-]{1,63}\z");      // \z and not $: a line break at the end is no part of an id

    /// <param name="making">for whoever makes the mod: a key the format doesn't know is a mistake, not something to leave alone</param>
    public static Manifest Parse(string json, string shownAs, bool making = false)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = !making });
        }
        catch (JsonException e)
        {
            throw new GdimmException($"{shownAs} is not valid JSON: {e.Message}");
        }
        if (node is not JsonObject root) throw new GdimmException($"{shownAs}: expected a JSON object");
        var reader = new Reader { Making = making };
        var manifest = reader.Read(root);
        if (making && reader.FormatIs(root, ManagerInfo.Format))
        {
            KnownKeys.Check(root, plugin: false, reader.Error);
            KnownKeys.CheckSettings(root, reader.Errors);
            KnownKeys.CheckMinManager(manifest?.MinManager, reader.Error);
        }
        // an older manager passes these over in silence (and the mod then does something else there), or reads them as a mistake of the file
        if (making && manifest is not null)
        {
            (string What, string Since)? newest = null;
            void Uses(bool it, string what, string since)
            {
                if (it && (newest is null || ModVersion.Parse(since) > ModVersion.Parse(newest.Value.Since))) newest = (what, since);
            }
            Uses(manifest.Install.OfType<CopyOp>().Any(c => c.Executable), "\"executable\" in a copy step", "0.7.0");
            Uses(manifest.RequiresPlugins.Count > 0, "\"requires_plugins\"", "0.7.0");
            Uses(manifest.Install.Any(op => op is CopyOp { Expect.Count: > 0 } or RemoveOp { Expect.Count: > 0 }), "\"expect\" in a copy or remove step", "0.8.0");
            Uses(manifest.Install.Any(op => op is LinesOp), "a \"lines\" step", "0.8.0");
            Uses(manifest.Install.Any(op => op is DeltaOp { Patches.Count: > 1 }), "a delta step with several patches", "0.8.0");
            Uses(manifest.Overrides.Count > 0, "\"overrides\"", "0.8.0");
            Uses(manifest.Settings.Any(s => s.Personal), "\"personal\" in a setting", "0.9.3");
            Uses(manifest.Install.Any(op => op is LaunchOp), "a \"launch\" step", Launch.Since);
            Uses(manifest.LoadAfter.Count > 0, "\"load_after\"", LoadOrder.Since);
            Uses(manifest.LoadBefore.Count > 0, "\"load_before\"", LoadOrder.Since);
            Uses(manifest.Orders.Count > 0, "\"orders\"", LoadOrder.Since);
            Uses(manifest.Install.OfType<CopyOp>().Any(c => c.Order is not null), "\"order\" in a copy step", LoadOrder.Since);
            if (newest is var (what, since) && (manifest.MinManager is null || manifest.MinManager < ModVersion.Parse(since)))
                reader.Error("min_manager", $"the mod uses {what}, which GDIMM has since {since}. Say so: \"min_manager\": \"{since}\"");
        }
        if (reader.Errors.Count > 0)
            throw new GdimmException($"{shownAs} has {(reader.Errors.Count == 1 ? "a problem" : reader.Errors.Count + " problems")}:\n  " + string.Join("\n  ", reader.Errors));
        return manifest!;
    }

    /// <summary>
    /// A name as it can be shown and printed: no control characters, none that turn the direction of the text round, and
    /// not endless. It comes from whoever made the file, and since 0.8.5 that can be whoever is behind a pasted address.
    /// </summary>
    public static string Clean(string text, int most = 100)
    {
        var clean = new System.Text.StringBuilder();
        foreach (var rune in text.Trim().EnumerateRunes())
        {
            if (clean.Length >= most) return clean + "…";
            if (System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) continue;
            clean.Append(rune);
        }
        return clean.ToString();
    }

    internal sealed class Reader
    {
        public readonly List<string> Errors = [];
        public bool Making { get; init; }

        public void Error(string where, string what) => Errors.Add($"{where}: {what}");

        public bool FormatIs(JsonObject root, string format) => root["format"] is JsonValue v && v.TryGetValue<string>(out var said) && said == format;

        public string? Str(JsonObject o, string key, string where, bool required = false)
        {
            if (o[key] is null)
            {
                if (required) Error(where + key, "is missing");
                return null;
            }
            if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            Error(where + key, "must be text in quotes");
            return null;
        }

        public List<string> StrList(JsonObject o, string key, string where)
        {
            var list = new List<string>();
            switch (o[key])
            {
                case null:
                    break;
                case JsonValue v when v.TryGetValue<string>(out var single):
                    list.Add(single);
                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        if (item is JsonValue iv && iv.TryGetValue<string>(out var s)) list.Add(s);
                        else Error(where + key, "must be a list of texts");
                    }
                    break;
                default:
                    Error(where + key, "must be a list of texts");
                    break;
            }
            return list;
        }

        static string Scalar(JsonNode? node) => node switch
        {
            null => "",
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
            _ => node.ToJsonString(),
        };

        public T? Try<T>(string where, Func<T> parse) where T : class
        {
            try { return parse(); }
            catch (GdimmException e) { Error(where, e.Message); return null; }
        }

        public Manifest? Read(JsonObject root)
        {
            var format = Str(root, "format", "", required: true);
            if (format is not null && format != ManagerInfo.Format)
            {
                Error("format", $"this manager reads \"{ManagerInfo.Format}\", the package says \"{format}\": it needs a newer GDIMM");
                return null;
            }

            var id = Str(root, "id", "", required: true) ?? "";
            if (id.Length > 0 && !IdPattern.IsMatch(id)) Error("id", $"'{id}' must be 2-64 of a-z 0-9 . _ - and start with a letter or digit (example: gome.randomai)");

            var name = Str(root, "name", "", required: true) ?? "";
            if (name.Trim().Length == 0 && root["name"] is not null) Error("name", "is empty");

            ModVersion? version = null;
            var versionText = Str(root, "version", "", required: true);
            if (versionText is not null) version = Try("version", () => ModVersion.Parse(versionText));

            ModVersion? minManager = null;
            if (Str(root, "min_manager", "") is { } mm) minManager = Try("min_manager", () => ModVersion.Parse(mm));

            var multiplayer = Multiplayer.Local;
            switch (Str(root, "multiplayer", ""))
            {
                case null or "local": break;
                case "host": multiplayer = Multiplayer.Host; break;
                case "everyone": multiplayer = Multiplayer.Everyone; break;
                case var other: Error("multiplayer", $"'{other}' must be \"everyone\" (all players need it), \"host\" or \"local\""); break;
            }

            var game = ReadGame(root);
            var settings = ReadSettings(root);
            var requires = ReadRequires(root, "requires", "mod");
            var requiresPlugins = ReadRequires(root, "requires_plugins", "plugin");
            var install = ReadInstall(root, settings);
            var docs = new List<DocRef>();
            if (root["docs"] is JsonArray docList)
            {
                for (var i = 0; i < docList.Count; i++)
                {
                    var where = $"docs[{i}]";
                    string? file;
                    string? title = null;
                    if (docList[i] is JsonValue dv && dv.TryGetValue<string>(out var plain)) file = plain;
                    else if (docList[i] is JsonObject d)
                    {
                        file = Str(d, "file", where + ".", required: true);
                        title = Str(d, "title", where + ".");
                    }
                    else
                    {
                        Error(where, "must be a file in the package, or { \"title\": ..., \"file\": ... }");
                        continue;
                    }
                    if (file is null) continue;
                    var clean = Try(where, () => PathRules.Normalize(file, file));
                    if (clean is { Length: > 0 }) docs.Add(new DocRef(title ?? Path.GetFileNameWithoutExtension(clean), clean));
                }
            }
            else if (root["docs"] is not null) Error("docs", "must be a list");
            var updates = Str(root, "updates", "");
            if (updates is not null && !Uri.TryCreate(updates, UriKind.Absolute, out _)) Error("updates", "must be the full address of a feed file, like https://example.org/mods/feed.json");

            var madeFor = Str(root, "made_for", "") is { } said && Clean(said) is { Length: > 0 } words ? words : null;
            var loadsFrom = ReadLoadsFrom(root);
            var imports = ReadImports(root);

            if (Errors.Count > 0 || version is null || game is null) return null;
            string? commit = null;
            if (root["build"] is JsonObject build) commit = Str(build, "commit", "build.");
            return new Manifest
            {
                Id = id, Name = Clean(name), Version = version,
                Authors = StrList(root, "authors", ""),
                Description = Str(root, "description", "") ?? "",
                Changes = StrList(root, "changes", ""),
                Homepage = Str(root, "homepage", ""),
                AfterInstall = Str(root, "after_install", ""),
                SourceCommit = commit,
                Game = game, Multiplayer = multiplayer, Requires = requires, RequiresPlugins = requiresPlugins,
                Conflicts = StrList(root, "conflicts", ""), Overrides = StrList(root, "overrides", ""),
                LoadAfter = StrList(root, "load_after", ""), LoadBefore = StrList(root, "load_before", ""), Orders = ReadOrders(root),
                MinManager = minManager, MadeFor = madeFor, LoadsFrom = loadsFrom, Imports = imports, Settings = settings, Install = install, Docs = docs, Updates = updates, Json = root,
            };
        }

        public GameRef? ReadGame(JsonObject root)
        {
            if (root["game"] is not JsonObject g)
            {
                Error("game", "is missing: say which game this is for, e.g. { \"steam_appid\": 12810, \"name\": \"Overlord II\", \"probe\": \"Overlord2.exe\" }");
                return null;
            }
            int? appId = null;
            if (g["steam_appid"] is JsonValue av)
            {
                if (av.TryGetValue<int>(out var n) && n > 0) appId = n;
                else Error("game.steam_appid", "must be the number from the game's Steam store address");
            }
            var customId = Str(g, "id", "game.");
            if (appId is null && customId is null) Error("game", "needs steam_appid (or an id of your own for a game that isn't on Steam)");
            if (customId is not null && !IdPattern.IsMatch(customId)) Error("game.id", "must be 2-64 of a-z 0-9 . _ -");
            var gameName = Str(g, "name", "game.", required: true) ?? "";
            var probes = new List<string>();
            foreach (var p in StrList(g, "probe", "game."))
            {
                if (Try("game.probe", () => PathRules.Normalize(p, p)) is { Length: > 0 } clean) probes.Add(clean);
            }
            if (probes.Count == 0) Error("game.probe", "name a file that is always in the game folder (usually its exe), so a wrong folder is noticed");
            var key = appId is { } a ? "steam:" + a : "game:" + customId;
            string? Picture(string name)
            {
                if (Str(g, name, "game.") is not { } path) return null;
                var clean = Try("game." + name, () => PathRules.Normalize(path, path));
                if (clean is null) return null;
                if (Regex.IsMatch(clean, @"\.(png|jpe?g)$", RegexOptions.IgnoreCase)) return clean;
                Error("game." + name, $"'{path}' must be a .png or .jpg file in the package");
                return null;
            }
            var lookIn = new List<string>();
            foreach (var place in StrList(g, "look_in", "game."))
            {
                if (GameHints.Check(place) is { } wrong) Error("game.look_in", $"'{place}' {wrong}");
                else lookIn.Add(place.Trim().Replace('\\', '/'));
            }
            return new GameRef(key, appId, gameName, probes, StrList(g, "tested_builds", "game.")) { Icon = Picture("icon"), Banner = Picture("banner"), LookIn = lookIn };
        }

        List<LoadsFrom> ReadLoadsFrom(JsonObject root)
        {
            var list = new List<LoadsFrom>();
            if (root["loads_from"] is null) return list;
            if (root["loads_from"] is not JsonArray arr)
            {
                Error("loads_from", "must be a list");
                return list;
            }
            for (var i = 0; i < arr.Count; i++)
            {
                var where = $"loads_from[{i}]";
                string? folder;
                List<string> only = [];
                if (arr[i] is JsonValue v && v.TryGetValue<string>(out var plain)) folder = plain;
                else if (arr[i] is JsonObject o)
                {
                    folder = Str(o, "in", where + ".", required: true);
                    only = StrList(o, "only", where + ".");
                    foreach (var name in only.Where(n => n.Length == 0 || n.Contains('/') || n.Contains('\\'))) Error(where + ".only", $"'{name}' must be the name of a file, like \"*.dll\" (* is any text)");
                }
                else
                {
                    Error(where, "must be a folder like \"{game}/BepInEx/plugins\", or { \"in\": ..., \"only\": [\"*.dll\"] }");
                    continue;
                }
                if (folder is not null && Try(where, () => TargetPath.Parse(folder)) is { } target) list.Add(new LoadsFrom(target, only));
            }
            return list;
        }

        /// <summary>
        /// The mod itself does without these, so in a finished package one that can't be read is passed over whole: a newer
        /// manager's rules are not half followed. Whoever makes the mod is told.
        /// </summary>
        List<ImportRules> ReadImports(JsonObject root)
        {
            // every pattern is tried on every file of a zip, and a zip can have tens of thousands
            const int mostBlocks = 16, most = 64, mostPatterns = 256;
            var patternsInAll = 0;
            var list = new List<ImportRules>();
            if (root["imports"] is null) return list;
            var before = Errors.Count;
            void Done(int errors) { if (!Making) Errors.RemoveRange(errors, Errors.Count - errors); }
            if (root["imports"] is not JsonArray arr)
            {
                Error("imports", "must be a list");
                Done(before);
                return list;
            }
            if (arr.Count > mostBlocks)
            {
                Error("imports", $"has {arr.Count} entries, and can have {mostBlocks} at most");
                Done(before);
                return list;
            }
            for (var i = 0; i < arr.Count; i++)
            {
                var (where, errors) = ($"imports[{i}].", Errors.Count);
                List<string> Patterns(JsonObject o, string key, string at)
                {
                    var patterns = StrList(o, key, at);
                    if (patterns.Count > most)
                    {
                        Error(at + key, $"has {patterns.Count} patterns, and can have {most} at most");
                        return [];
                    }
                    if ((patternsInAll += patterns.Count) > mostPatterns) Error(at + key, $"is where the patterns become more than {mostPatterns}, which is the most that all entries of imports can have together");
                    foreach (var pattern in patterns) if (ImportPattern.Check(pattern) is { } wrong) Error(at + key, $"'{pattern}' {wrong}");
                    return patterns;
                }
                if (arr[i] is not JsonObject block) Error($"imports[{i}]", "must be an object");
                else
                {
                    var kind = Str(block, "kind", where, required: true) ?? "";
                    if (kind.Length > 0 && (!Regex.IsMatch(kind, @"^[a-z0-9][a-z0-9_-]{0,31}\z") || kind is "mirror" or "into")) Error(where + "kind", $"'{kind}' must be up to 32 of a-z 0-9 _ -, and not mirror or into");
                    var rules = new List<ImportRule>();
                    if (block["rules"] is not JsonArray { Count: > 0 } ruleList) Error(where + "rules", "must be a list with at least one rule: { \"from\": ..., \"to\": ... }");
                    else if (ruleList.Count > most) Error(where + "rules", $"has {ruleList.Count} rules, and can have {most} at most");
                    else
                        for (var n = 0; n < ruleList.Count; n++)
                        {
                            var at = $"{where}rules[{n}].";
                            if (ruleList[n] is not JsonObject rule)
                            {
                                Error($"{where}rules[{n}]", "must be an object");
                                continue;
                            }
                            var from = Patterns(rule, "from", at);
                            if (from.Count == 0) Error(at + "from", "is missing: say which files, like \"plugins/**\"");
                            var mode = Str(rule, "mode", at) switch { null or "replace" => CopyMode.Replace, "config" => CopyMode.Config, "new" => CopyMode.New, _ => (CopyMode?)null };
                            if (mode is null) Error(at + "mode", "must be \"replace\", \"config\" or \"new\"");
                            if (Str(rule, "to", at, required: true) is not { } text || Try(at + "to", () => TargetPath.Parse(text, allowRootItself: true)) is not { } to) continue;
                            if (to.Rel.Replace("{name}", "").IndexOfAny(['{', '}']) >= 0) Error(at + "to", $"'{text}': only {{name}} can stand in it, for the imported mod's own folder");
                            if (OffLimits.Why(to) is { } why) Error(at + "to", $"{to} is off limits to mods: {why}");
                            rules.Add(new ImportRule(from, to, mode ?? CopyMode.Replace));
                        }
                    var read = new ImportRules(kind, Str(block, "community", where), Patterns(block, "when_has", where), Patterns(block, "stands_for", where), rules, Patterns(block, "ignore", where));
                    if (Errors.Count == errors) list.Add(read);
                }
                Done(errors);
            }
            return list;
        }

        /// <summary>The name of an order. Capitals make no difference, as in the folder it often has its name from.</summary>
        string? OrderName(string text, string where)
        {
            if (Regex.IsMatch(text, @"^[A-Za-z0-9~_.+/-]{1,64}\z")) return text.ToLowerInvariant();
            Error(where, $"'{text}' must be a name of letters, digits and ~ _ . + / -, like the folder that the files go to: \"~mods\"");
            return null;
        }

        Dictionary<string, OrderRules> ReadOrders(JsonObject root)
        {
            var orders = new Dictionary<string, OrderRules>(StringComparer.Ordinal);
            if (root["orders"] is null) return orders;
            if (root["orders"] is not JsonObject all)
            {
                Error("orders", "must be an object like { \"~mods\": { \"wins\": \"last\" } }");
                return orders;
            }
            foreach (var (key, value) in all)
            {
                if (OrderName(key, "orders") is not { } name) continue;
                var where = $"orders.{key}.";
                if (value is not JsonObject o)
                {
                    Error("orders." + key, "must be an object like { \"wins\": \"last\", \"width\": 3 }");
                    continue;
                }
                var wins = Str(o, "wins", where);
                if (wins is not (null or "last" or "first")) Error(where + "wins", "must be \"last\" (of two files with the same thing in them, the game uses the one whose name comes later) or \"first\"");
                int? width = null;
                if (o["width"] is { } digits)
                {
                    if (digits is JsonValue v && v.TryGetValue<int>(out var n) && n is >= 1 and <= OrderRules.MostWidth) width = n;
                    else Error(where + "width", $"must be how many digits the number has, 1 to {OrderRules.MostWidth}");
                }
                if (!orders.TryAdd(name, new OrderRules(wins is null ? null : wins == "last", width))) Error("orders." + key, "is there twice");
            }
            return orders;
        }

        List<Requirement> ReadRequires(JsonObject root, string key, string what)
        {
            var list = new List<Requirement>();
            if (root[key] is null) return list;
            if (root[key] is not JsonArray arr)
            {
                Error(key, "must be a list");
                return list;
            }
            for (var i = 0; i < arr.Count; i++)
            {
                var where = $"{key}[{i}]";
                string? reqId;
                string? range = null;
                if (arr[i] is JsonValue v && v.TryGetValue<string>(out var plain)) reqId = plain;
                else if (arr[i] is JsonObject o)
                {
                    reqId = Str(o, "id", where + ".", required: true);
                    range = Str(o, "version", where + ".");
                }
                else
                {
                    Error(where, $"must be a {what} id or {{ \"id\": ..., \"version\": \">=1.0\" }}");
                    continue;
                }
                if (reqId is null) continue;
                VersionRange? parsed = null;
                if (range is not null) parsed = Try(where + ".version", () => VersionRange.Parse(range));
                list.Add(new Requirement(reqId, parsed));
            }
            return list;
        }

        List<SettingDef> ReadSettings(JsonObject root)
        {
            var list = new List<SettingDef>();
            if (root["settings"] is null) return list;
            if (root["settings"] is not JsonArray arr)
            {
                Error("settings", "must be a list");
                return list;
            }
            for (var i = 0; i < arr.Count; i++)
            {
                var where = $"settings[{i}].";
                if (arr[i] is not JsonObject o)
                {
                    Error($"settings[{i}]", "must be an object");
                    continue;
                }
                var id = Str(o, "id", where, required: true) ?? "";
                if (id.Length > 0 && !Regex.IsMatch(id, "^[A-Za-z0-9_]{1,48}$")) Error(where + "id", "must be letters, digits and _");
                if (list.Any(s => s.Id == id)) Error(where + "id", $"'{id}' is used twice");
                var type = Str(o, "type", where, required: true) switch
                {
                    "integer" => SettingType.Integer,
                    "boolean" => SettingType.Boolean,
                    "choice" => SettingType.Choice,
                    "text" => SettingType.Text,
                    "key" => SettingType.Key,
                    null => SettingType.Text,
                    var other => Fail(where + "type", $"'{other}' must be integer, boolean, choice, text or key"),
                };
                var choices = new List<SettingChoice>();
                if (o["choices"] is JsonArray ca)
                {
                    foreach (var c in ca)
                    {
                        if (c is JsonObject co) choices.Add(new SettingChoice(Scalar(co["value"]), Str(co, "label", where + "choices.") ?? Scalar(co["value"])));
                        else choices.Add(new SettingChoice(Scalar(c), Scalar(c)));
                    }
                }
                if (type == SettingType.Choice && choices.Count == 0) Error(where + "choices", "a choice needs its list of choices");
                if (o["default"] is null) Error(where + "default", "is missing");
                long? Num(string key) => o[key] is JsonValue nv && nv.TryGetValue<long>(out var n) ? n : null;
                var writeAs = Str(o, "write", where);
                if (writeAs is not (null or "code" or "name")) Error(where + "write", "must be \"code\" (the Windows key code, like 119) or \"name\" (like F8)");
                var def = new SettingDef(id, Str(o, "label", where) ?? id, type, Scalar(o["default"]), Num("min"), Num("max"), choices,
                    Str(o, "note", where), Str(o, "true", where) ?? "1", Str(o, "false", where) ?? "0", writeAs == "name", Str(o, "section", where) ?? "")
                {
                    Personal = o["personal"] is JsonValue pv && pv.TryGetValue<bool>(out var personal) && personal,
                };
                def = def with { Default = def.Normalize(def.Default) };
                if (o["default"] is not null && def.Check(def.Default) is { } problem) Error(where + "default", problem);
                list.Add(def);
            }
            return list;

            SettingType Fail(string where, string what)
            {
                Error(where, what);
                return SettingType.Text;
            }
        }

        Condition? ReadWhen(JsonObject o, string where, List<SettingDef> settings)
        {
            if (o["when"] is null) return null;
            if (o["when"] is not JsonObject w)
            {
                Error(where + "when", "must be an object like { \"platform\": [\"windows\"] }");
                return null;
            }
            List<string>? platforms = null;
            Dictionary<string, string>? wanted = null;
            foreach (var pair in w)
            {
                switch (pair.Key)
                {
                    case "platform":
                        platforms = StrList(w, "platform", where + "when.");
                        foreach (var p in platforms)
                            if (p is not ("windows" or "proton" or "linux")) Error(where + "when.platform", $"'{p}' must be windows, proton (the Windows game on Linux) or linux (the game's own Linux version)");
                        break;
                    case "setting":
                        wanted = [];
                        if (pair.Value is JsonObject so)
                        {
                            foreach (var s in so)
                            {
                                if (settings.All(d => d.Id != s.Key)) Error(where + "when.setting", KnownKeys.NoSetting(s.Key, settings.Select(x => x.Id)));
                                wanted[s.Key] = Scalar(s.Value);
                            }
                        }
                        else Error(where + "when.setting", "must be an object like { \"windowed\": true }");
                        break;
                    default:
                        Error(where + "when." + pair.Key, "unknown condition (known: platform, setting)." + KnownKeys.Suggest(pair.Key, ["platform", "setting"]));
                        break;
                }
            }
            return new Condition(platforms, wanted);
        }

        List<Op> ReadInstall(JsonObject root, List<SettingDef> settings)
        {
            var ops = new List<Op>();
            if (root["install"] is not JsonArray arr)
            {
                Error("install", "is missing: the list of steps that put the mod into the game" + (root["requires"] is JsonArray { Count: > 0 } ? ". A mod that only switches on the ones it requires says \"install\": []" : ""));
                return ops;
            }
            for (var i = 0; i < arr.Count; i++)
            {
                var where = $"install[{i}].";
                if (arr[i] is not JsonObject o)
                {
                    Error($"install[{i}]", "must be an object");
                    continue;
                }
                var when = ReadWhen(o, where, settings);
                TargetPath? Target(string key, bool rootOk = false)
                {
                    var text = Str(o, key, where, required: true);
                    return text is null ? null : Try(where + key, () => TargetPath.Parse(text, rootOk));
                }
                List<string> Expect(bool absentOk)
                {
                    var expect = StrList(o, "expect", where).Select(e => e.ToLowerInvariant()).ToList();
                    foreach (var e in expect)
                        if (!Regex.IsMatch(e, "^[0-9a-f]{64}$") && !(absentOk && e == "absent"))
                            Error(where + "expect", $"must be SHA-256 hashes of the original file (64 hex digits; 'gdimm-cli sha256 FILE' prints one){(absentOk ? ", or \"absent\" when the game may have no such file" : "")}");
                    return expect;
                }
                switch (Str(o, "op", where, required: true))
                {
                    case null:
                        break;
                    case "copy":
                    {
                        var from = Str(o, "from", where, required: true);
                        // the number is put in when the mods are: as far as a path's rules go, any digit stands for it
                        var order = Str(o, "order", where) is { } named ? OrderName(named, where + "order") : null;
                        var to = Target("to", rootOk: true);
                        if (order is not null && to is not null)
                        {
                            if (to.Rel.Split(LoadOrder.Token).Length != 2) Error(where + "to", $"needs {LoadOrder.Token} once, where the mod's number in the order goes: {{game}}/Mods/{LoadOrder.Token}_MyMod.pak");
                            else Try(where + "to", () => TargetPath.Parse("{" + to.Root + "}/" + to.Rel.Replace(LoadOrder.Token, "1")));
                        }
                        var mode = Str(o, "mode", where) switch
                        {
                            null or "replace" => CopyMode.Replace,
                            "config" => CopyMode.Config,
                            "new" => CopyMode.New,
                            var other => FailMode(where, other),
                        };
                        var executable = false;
                        if (o["executable"] is { } run && !(run is JsonValue rv && rv.TryGetValue(out executable))) Error(where + "executable", "must be true or false");
                        var cleanFrom = from is null ? null : Try(where + "from", () => PathRules.Normalize(from, from));
                        if (cleanFrom is { Length: 0 }) Error(where + "from", "name a file or folder inside the package");
                        var expect = Expect(absentOk: true);
                        if (expect.Count > 0 && mode == CopyMode.Config) Error(where + "expect", "doesn't go with \"mode\": \"config\", which never replaces a file that is there");
                        if (order is not null && mode == CopyMode.Config) Error(where + "order", "doesn't go with \"mode\": \"config\", and doesn't need it: what the player changes in a file with a number of the order stays, and goes along to the mod's next number. Only when the mod goes, the file can't stay there");
                        if (order is not null && expect.Count > 0) Error(where + "order", "doesn't go with \"expect\": a file with a number of the order never takes the place of one of the game's");
                        if (cleanFrom is { Length: > 0 } && to is not null) ops.Add(new CopyOp(cleanFrom, to, mode, when) { Executable = executable, Expect = expect, Order = order });
                        break;
                    }
                    case "remove":
                        if (Target("file") is { } removed) ops.Add(new RemoveOp(removed, when) { Expect = Expect(absentOk: true) });
                        break;
                    case "patch":
                    {
                        var file = Target("file");
                        var bytes = new List<BytePatch>();
                        var find = new List<FindPatch>();
                        if (o["bytes"] is JsonArray ba)
                        {
                            for (var b = 0; b < ba.Count; b++)
                            {
                                var bw = $"{where}bytes[{b}].";
                                if (ba[b] is not JsonObject bo) { Error(bw, "must be an object"); continue; }
                                if (bo["offset"] is not JsonValue ov || !ov.TryGetValue<long>(out var offset) || offset < 0) { Error(bw + "offset", "must be the position in the file, counted in bytes from 0"); continue; }
                                var oldHex = Str(bo, "old", bw, required: true);
                                var newHex = Str(bo, "new", bw, required: true);
                                if (oldHex is null || newHex is null) continue;
                                var oldBytes = Try(bw + "old", () => Hex.Parse(oldHex));
                                var newBytes = Try(bw + "new", () => Hex.Parse(newHex));
                                if (oldBytes is null || newBytes is null) continue;
                                if (oldBytes.Length != newBytes.Length || oldBytes.Length == 0) { Error(bw, "old and new must have the same number of bytes (a patch can't change the file's size; use a delta for that)"); continue; }
                                bytes.Add(new BytePatch(offset, oldBytes, newBytes, Str(bo, "name", bw)));
                            }
                        }
                        if (o["find"] is JsonArray fa)
                        {
                            for (var f = 0; f < fa.Count; f++)
                            {
                                var fw = $"{where}find[{f}].";
                                if (fa[f] is not JsonObject fo) { Error(fw, "must be an object"); continue; }
                                var pattern = Str(fo, "pattern", fw, required: true);
                                var replace = Str(fo, "replace", fw, required: true);
                                if (pattern is null || replace is null) continue;
                                var count = fo["occurrences"] is JsonValue cv && cv.TryGetValue<int>(out var c) ? c : 1;
                                var patch = new FindPatch(pattern, replace, count, Str(fo, "name", fw));
                                if (Try(fw, () => BytePatcher.Compile(patch)) is not null) find.Add(patch);
                            }
                        }
                        if (bytes.Count + find.Count == 0) Error(where, "a patch needs \"bytes\" or \"find\"");
                        var expect = Expect(absentOk: false);
                        if (file is not null) ops.Add(new PatchOp(file, expect, bytes, find, when));
                        break;
                    }
                    case "delta":
                    {
                        var file = Target("file");
                        var patches = new List<string>();
                        if (o["patch"] is null) Error(where + "patch", "is missing");
                        if (o["patch"] is JsonArray { Count: 0 }) Error(where + "patch", "is empty: name a file in the package");
                        foreach (var patch in StrList(o, "patch", where))
                        {
                            var clean = Try(where + "patch", () => PathRules.Normalize(patch, patch));
                            if (clean is { Length: > 0 }) patches.Add(clean);
                            else if (clean is not null && o["patch"] is JsonArray) Error(where + "patch", "has an empty name: each one is a file in the package");
                        }
                        if (file is not null && patches.Count > 0) ops.Add(new DeltaOp(file, patches, when));
                        break;
                    }
                    case "ini":
                    {
                        var file = Target("file");
                        var set = new List<(string, string, string)>();
                        if (o["set"] is JsonObject sections)
                        {
                            foreach (var section in sections)
                            {
                                if (section.Value is not JsonObject keys) { Error(where + "set." + section.Key, "must be an object of key: value"); continue; }
                                foreach (var kv in keys)
                                {
                                    var value = Scalar(kv.Value);
                                    foreach (Match m in Regex.Matches(value, @"\{setting\.([A-Za-z0-9_]+)\}"))
                                        if (settings.All(s => s.Id != m.Groups[1].Value)) Error($"{where}set.{section.Key}.{kv.Key}", KnownKeys.NoSetting(m.Groups[1].Value, settings.Select(d => d.Id)));
                                    set.Add((section.Key, kv.Key, value));
                                }
                            }
                        }
                        if (set.Count == 0) Error(where + "set", "is missing: { \"Section\": { \"Key\": \"value\" } }");
                        if (file is not null) ops.Add(new IniOp(file, set, when));
                        break;
                    }
                    case "lines":
                    {
                        var file = Target("file");
                        var section = Str(o, "section", where)?.Trim();
                        if (section is not null && section.IndexOfAny(['[', ']', '\n', '\r']) >= 0) Error(where + "section", "must be the section's name as it is, without brackets: Core.System");
                        var add = StrList(o, "add", where);
                        if (o["add"] is null or JsonArray { Count: 0 }) Error(where + "add", "is missing: the lines that have to be in the file, like [\"MyMod.esp\"]");
                        foreach (var line in add)
                        {
                            if (line.Trim().Length == 0 || line.Contains('\n') || line.Contains('\r')) Error(where + "add", $"'{line}' must be one line with something in it");
                            if (section is not null && line.TrimStart().StartsWith('[')) Error(where + "add", $"'{line}' would begin another section: name that one in \"section\"");
                            foreach (Match m in Regex.Matches(line, @"\{setting\.([A-Za-z0-9_]+)\}"))
                                if (settings.All(s => s.Id != m.Groups[1].Value)) Error(where + "add", KnownKeys.NoSetting(m.Groups[1].Value, settings.Select(d => d.Id)));
                        }
                        var create = true;
                        if (o["create"] is { } make && !(make is JsonValue mv && mv.TryGetValue(out create))) Error(where + "create", "must be true or false");
                        if (file is not null) ops.Add(new LinesOp(file, section, add, create, when));
                        break;
                    }
                    case "archive":
                    {
                        var file = Target("file");
                        var expect = new List<string>();
                        if (o["expect"] is JsonArray ea)
                            foreach (var e in ea.Select(Scalar))
                            {
                                if (!Regex.IsMatch(e, "^[0-9a-f]{64}$")) Error(where + "expect", "must be SHA-256 hashes of the original file (64 hex digits; 'gdimm-cli sha256 FILE' prints one)");
                                else expect.Add(e);
                            }
                        List<ArchiveEntry> Entries(string key, bool textOk)
                        {
                            var list = new List<ArchiveEntry>();
                            if (o[key] is null) return list;
                            if (o[key] is not JsonArray entries) { Error(where + key, "must be a list of entries"); return list; }
                            for (var n = 0; n < entries.Count; n++)
                            {
                                var ew = $"{where}{key}[{n}].";
                                if (entries[n] is not JsonObject eo) { Error(ew, "must be an object"); continue; }
                                var name = Str(eo, "entry", ew, required: true);
                                if (name is null) continue;
                                if (name.Length == 0 || name.Length > 512 || name.Contains("..") || name.StartsWith('/') || name.StartsWith('\\') || name.Any(char.IsControl))
                                { Error(ew + "entry", $"'{name}' is not the name of an entry in an archive"); continue; }
                                var from = Str(eo, "from", ew);
                                var cleanFrom = from is null ? null : Try(ew + "from", () => PathRules.Normalize(from, from));
                                var text = eo["text"] is null ? null : Scalar(eo["text"]);
                                if ((from is null) == (text is null)) { Error(ew, textOk ? "needs either \"from\" (a file of the package) or \"text\"" : "needs \"from\": a file of the package"); continue; }
                                if (text is not null && !textOk) { Error(ew + "text", "only an added entry can be a text; a replaced one comes from a file"); continue; }
                                if (text is not null)
                                    foreach (Match m in Regex.Matches(text, @"\{setting\.([A-Za-z0-9_]+)\}"))
                                        if (settings.All(st => st.Id != m.Groups[1].Value)) Error(ew + "text", KnownKeys.NoSetting(m.Groups[1].Value, settings.Select(d => d.Id)));
                                var packed = Str(eo, "packed", ew);
                                if (packed is not (null or "deflate")) Error(ew + "packed", "can only be \"deflate\": the file is already compressed the way a zip stores it. Leave it out for an ordinary file");
                                if (packed is not null && text is not null) Error(ew + "packed", "is for a file, not for a text");
                                uint? crc = null;
                                if (Str(eo, "only_if_crc", ew) is { } crcText)
                                {
                                    if (Regex.IsMatch(crcText, "^[0-9a-fA-F]{8}$")) crc = Convert.ToUInt32(crcText, 16);
                                    else Error(ew + "only_if_crc", "must be the original entry's CRC-32 as 8 hex digits");
                                }
                                var over = new List<string>();
                                if (eo["overrides"] is JsonArray oa)
                                    foreach (var id in oa.Select(Scalar))
                                    {
                                        if (IdPattern.IsMatch(id)) over.Add(id);
                                        else Error(ew + "overrides", $"'{id}' is not a mod id");
                                    }
                                if (from is null || cleanFrom is { Length: > 0 }) list.Add(new ArchiveEntry(name, cleanFrom, packed == "deflate", text, crc, over));
                            }
                            return list;
                        }
                        var replace = Entries("replace", textOk: false);
                        var add = Entries("add", textOk: true);
                        var create = o["create"] is JsonValue cv && cv.TryGetValue<bool>(out var c) && c;
                        if (replace.Count == 0 && add.Count == 0) Error(where, "needs \"replace\" or \"add\": the entries to put into the archive");
                        if (create && replace.Count > 0) Error(where + "create", "an archive that is made from nothing has no entries to replace: use \"add\"");
                        foreach (var twice in replace.Concat(add).GroupBy(e => ZipEdit.KeyOf(e.Entry)).Where(g => g.Count() > 1))
                            Error(where, $"the entry '{twice.First().Entry}' is named twice");
                        if (file is not null) ops.Add(new ArchiveOp(file, expect, create, replace, add, when));
                        break;
                    }
                    case "derive":
                    {
                        var file = Target("file");
                        var from = Target("from");
                        var with = Str(o, "with", where, required: true);
                        if (with is not null && !Regex.IsMatch(with, "^[a-z0-9][a-z0-9._-]{1,63}/[a-z0-9_-]{1,32}$"))
                        {
                            Error(where + "with", $"'{with}' must name a plugin and what it makes: plugin.id/name");
                            with = null;
                        }
                        if (file is not null && from is not null && file.Key == from.Key) Error(where + "from", "is the file itself");
                        if (file is not null && from is not null && with is not null) ops.Add(new DeriveOp(file, from, with, when));
                        break;
                    }
                    case "build":
                    {
                        var from = Str(o, "from", where, required: true);
                        var given = Str(o, "as", where) ?? "";
                        var with = Str(o, "with", where, required: true);
                        if (with is not null && !Regex.IsMatch(with, "^[a-z0-9][a-z0-9._-]{1,63}/[a-z0-9_-]{1,32}$"))
                        {
                            Error(where + "with", $"'{with}' must name a plugin and what it builds: plugin.id/name");
                            with = null;
                        }
                        var cleanFrom = from is null ? null : Try(where + "from", () => PathRules.Normalize(from, from));
                        var cleanAs = given.Length == 0 ? "" : Try(where + "as", () => PathRules.Normalize(given, given));
                        if (cleanFrom is not null && cleanAs is not null && with is not null) ops.Add(new BuildOp(cleanFrom, cleanAs, with, when));
                        break;
                    }
                    case "dll-override":
                    {
                        var dlls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (o["dlls"] is JsonObject d)
                        {
                            foreach (var kv in d)
                            {
                                var value = Scalar(kv.Value);
                                if (!Regex.IsMatch(kv.Key, @"^\*?[A-Za-z0-9_.+-]{1,64}$")) Error(where + "dlls", $"'{kv.Key}' is not a DLL name (write winhttp, not winhttp.dll)");
                                else if (kv.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) Error(where + "dlls", $"write '{kv.Key[..^4]}', without .dll");
                                if (value is not ("native,builtin" or "builtin,native" or "native" or "builtin" or "")) Error(where + "dlls." + kv.Key, "must be \"native,builtin\" (the usual one), \"native\", \"builtin\", \"builtin,native\" or \"\" (off)");
                                dlls[kv.Key] = value;
                            }
                        }
                        if (dlls.Count == 0) Error(where + "dlls", "is missing: { \"winhttp\": \"native,builtin\" }");
                        ops.Add(new DllOverrideOp(dlls, when));
                        break;
                    }
                    case "launch":
                        if (Launch.Read(this, o, where, settings, when) is { } launch) ops.Add(launch);
                        break;
                    case var other:
                        Error(where + "op", $"'{other}' is not a step this manager knows (copy, remove, patch, delta, ini, lines, archive, derive, build, dll-override, launch)");
                        break;
                }
            }
            return ops;

            CopyMode FailMode(string where, string? other)
            {
                Error(where + "mode", $"'{other}' must be replace, config or new");
                return CopyMode.Replace;
            }
        }
    }
}
