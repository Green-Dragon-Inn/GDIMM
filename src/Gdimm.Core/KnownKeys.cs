using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// What a mod.json and a plugin.json can say, and where. Whoever makes a package is told about a key that isn't here: a
/// misspelt "when" would otherwise make its step unconditional, and nobody would know. A finished package is not checked:
/// a newer manager may have made it, and what this one doesn't know it leaves alone (min_manager says when that won't do).
/// </summary>
static class KnownKeys
{
    /// <summary>The keys of each kind of object. A new key goes into its line here, and is read in Manifest.cs.</summary>
    static readonly Dictionary<string, string> Of = new(StringComparer.Ordinal)
    {
        ["a mod.json"] = "format id name version authors description changes homepage after_install game multiplayer requires requires_plugins conflicts overrides load_after load_before orders min_manager made_for loads_from imports settings install docs updates build imported",
        ["a plugin.json"] = "format id name version authors description homepage game assembly type min_manager updates build",
        ["the build note"] = "commit dirty",      // written by "pack"
        ["the game"] = "steam_appid id name probe tested_builds icon banner look_in",
        ["an entry of requires"] = "id version",
        ["an entry of loads_from"] = "in only",
        ["an entry of imports"] = "kind community when_has stands_for rules ignore",
        ["a rule for imports"] = "from to mode",
        ["the import note"] = "file from_sha256 rule",      // written by importing a zip
        ["an entry of orders"] = "wins width",
        ["a document"] = "title file",
        ["a setting"] = "id label type default min max choices note true false write section personal",
        ["a choice"] = "value label",
        ["a copy step"] = "op when from to mode executable expect order",
        ["a remove step"] = "op when file expect",
        ["a patch step"] = "op when file expect bytes find",
        ["an entry of bytes"] = "offset old new name",
        ["an entry of find"] = "pattern replace occurrences name",
        ["a delta step"] = "op when file patch",
        ["an ini step"] = "op when file set",
        ["a lines step"] = "op when file section add create",
        ["an archive step"] = "op when file expect create replace add",
        ["an entry for an archive"] = "entry from packed text only_if_crc overrides",
        ["a derive step"] = "op when file from with",
        ["a build step"] = "op when from as with",
        ["a dll-override step"] = "op when dlls",
        ["a launch step"] = "op when args through program env",
    };

    internal static bool InMod(string key) => Of["a mod.json"].Split(' ').Contains(key);

    /// <summary>Values of the wrong kind that reading passes over in silence, as if the key weren't there.</summary>
    static string? WrongKind(string what, string key, JsonNode value) => (what, key) switch
    {
        (_, "min" or "max") when value is not JsonValue v || !v.TryGetValue<long>(out _) => "must be a whole number, without quotes",
        (_, "occurrences") when value is not JsonValue v || !v.TryGetValue<int>(out _) => "must be a whole number, without quotes",
        (_, "create" or "personal") when value is not JsonValue v || !v.TryGetValue<bool>(out _) => "must be true or false, without quotes",
        (_, "bytes" or "find" or "choices" or "overrides") or ("an archive step", "expect") when value is not JsonArray => "must be a list: [ … ]",
        ("a delta step", "patch") or ("a document", "file") or ("an entry for an archive", "from") when IsEmpty(value) => "is empty: name a file in the package",
        ("a build step", "from") when IsEmpty(value) => "is empty: name a file or folder inside the package",
        _ => null,
    };

    static bool IsEmpty(JsonNode value) => value is JsonValue v && v.TryGetValue<string>(out var text) && text.Trim('/', '\\').Length == 0;

    /// <summary>Reports every key of a mod.json or plugin.json that the format doesn't know: where it is, and what is wrong.</summary>
    public static void Check(JsonObject root, bool plugin, Action<string, string> error)
    {
        void Look(JsonNode? node, string what, string where)
        {
            if (node is not JsonObject o) return;      // something else than an object is allowed there, or reading it has said so
            var known = Of[what].Split(' ');
            foreach (var (key, value) in o)
            {
                if (!known.Contains(key)) error(where + key, $"'{key}' is not something {what} can have.{Suggest(key, known) ?? $" It can have: {string.Join(", ", known)}."}");
                else if (value is not null && WrongKind(what, key, value) is { } wrong) error(where + key, wrong);
            }
        }
        void Each(JsonNode? list, string what, string where)
        {
            if (list is not JsonArray items) return;
            for (var i = 0; i < items.Count; i++) Look(items[i], what, $"{where}[{i}].");
        }

        Look(root, plugin ? "a plugin.json" : "a mod.json", "");
        Look(root["game"], "the game", "game.");
        Look(root["build"], "the build note", "build.");
        if (plugin) return;
        Each(root["requires"], "an entry of requires", "requires");
        Each(root["requires_plugins"], "an entry of requires", "requires_plugins");
        Each(root["loads_from"], "an entry of loads_from", "loads_from");
        Each(root["imports"], "an entry of imports", "imports");
        if (root["imports"] is JsonArray imports)
            for (var i = 0; i < imports.Count; i++) Each((imports[i] as JsonObject)?["rules"], "a rule for imports", $"imports[{i}].rules");
        Look(root["imported"], "the import note", "imported.");
        foreach (var (name, rules) in root["orders"] as JsonObject ?? []) Look(rules, "an entry of orders", $"orders.{name}.");
        Each(root["docs"], "a document", "docs");
        Each(root["settings"], "a setting", "settings");
        if (root["settings"] is JsonArray settings)
            for (var i = 0; i < settings.Count; i++) Each((settings[i] as JsonObject)?["choices"], "a choice", $"settings[{i}].choices");
        if (root["install"] is not JsonArray install) return;
        for (var i = 0; i < install.Count; i++)
        {
            if (install[i] is not JsonObject step || step["op"] is not JsonValue op || !op.TryGetValue<string>(out var name)) continue;
            // "when" isn't here: reading it refuses what it doesn't know, in finished packages too
            var what = (name is "ini" or "archive" ? "an " : "a ") + name + " step";
            if (!Of.ContainsKey(what)) continue;      // a step nobody knows is an error already
            Look(step, what, $"install[{i}].");
            if (name == "patch")
            {
                Each(step["bytes"], "an entry of bytes", $"install[{i}].bytes");
                Each(step["find"], "an entry of find", $"install[{i}].find");
            }
            if (name == "archive")
                foreach (var list in new[] { "replace", "add" }) Each(step[list], "an entry for an archive", $"install[{i}].{list}");
        }
    }

    /// <summary>A package that asks for a newer manager than the one it is made with: no player's manager would take it, and nothing here can tell whether it is right.</summary>
    public static void CheckMinManager(ModVersion? min, Action<string, string> error)
    {
        if (min is not null && min > ModVersion.Parse(ManagerInfo.Version))
            error("min_manager", $"asks for GDIMM {min}, and this is {ManagerInfo.Version}: managers older than {min} refuse the file. Write {ManagerInfo.Version} or an older one, or make it with a newer kit");
    }

    /// <summary>" Did you mean 'when'?", or null when nothing known is close to it.</summary>
    public static string? Suggest(string key, IEnumerable<string> known) => Nearest(key, known) is { } nearest ? $" Did you mean '{nearest}'?" : null;

    /// <summary>The known word that this one was probably meant to be, or null.</summary>
    public static string? Nearest(string key, IEnumerable<string> known)
    {
        var (nearest, distance) = known.Select(k => (k, Distance(key.ToLowerInvariant(), k.ToLowerInvariant()))).DefaultIfEmpty(("", int.MaxValue)).MinBy(k => k.Item2);
        return distance <= (key.Length < 5 ? 1 : 2) ? nearest : null;
    }

    public static string NoSetting(string id, IEnumerable<string> settings) => $"there is no setting '{id}'.{Suggest(id, settings) ??
        (settings.Any() ? $" The mod has: {string.Join(", ", settings)}." : " The mod has no \"settings\".")}";

    // {setting.x} as it has to be, and what is written when it goes wrong: {settings.x}, {setting x}, {setting:x}, {Setting.x}
    static readonly Regex Right = new(@"^\{setting\.[A-Za-z0-9_]+\}$"), Likely = new(@"\{\s*settings?(?:\s*[.:]\s*|\s+)([A-Za-z0-9_-]+)\s*\}", RegexOptions.IgnoreCase);

    /// <summary>
    /// Reports every {setting.x} that would stay in the game's files as it is written: a misspelt one, and one in a place
    /// where the player's value is not put in. (That a rightly written one names a setting, reading the step has checked.)
    /// </summary>
    public static void CheckSettings(JsonObject root, List<string> errors)
    {
        var ids = (root["settings"] as JsonArray ?? []).Select(s => (s as JsonObject)?["id"] is JsonValue v && v.TryGetValue<string>(out var id) ? id : null).OfType<string>().ToList();
        void NotHere(string text, string where)
        {
            var found = Likely.Matches(text).DistinctBy(m => m.Value).ToList();
            // a path with this in it is refused for its form, too, which says less
            if (found.Count > 0) errors.RemoveAll(e => e.StartsWith(where + ": '", StringComparison.Ordinal));
            foreach (var m in found)
                errors.Add($"{where}: '{m.Value}' would stay as it is written: a setting's value is only put into the values of an \"ini\" step, the lines of a \"lines\" step, the \"args\" and \"env\" of a \"launch\" step and the \"text\" of an entry that is added to an archive." +
                           (where.StartsWith("install[", StringComparison.Ordinal) ? $" Here, write one step for each value, with \"when\": {{ \"setting\": {{ \"{m.Groups[1].Value}\": … }} }}" : ""));
        }
        // code: the text goes into a file as it is, and in Lua {settings.x} is a table. It is a mistake when the mod has such a setting
        void Here(string text, string where, bool code = false)
        {
            foreach (var m in Likely.Matches(text).Where(m => !Right.IsMatch(m.Value)).DistinctBy(m => m.Value))
            {
                var name = m.Groups[1].Value;
                var id = ids.Contains(name) ? name : Nearest(name, ids);
                // a file's own text can have such a thing in it for itself (Lua's "{ settings.width }"): it is a slip only when
                // the mod has a setting of that name, or nearly
                if (!code && id is not null) errors.Add($"{where}: '{m.Value}' would stay as it is written. Did you mean '{{setting.{id}}}'?");
                else if (id == name) errors.Add($"{where}: '{m.Value}' would stay as it is written. Did you mean '{{setting.{id}}}'? If the file really has to say that, bring it as a file, with \"from\"");
            }
        }
        // inserted: the player's values are put into the texts in there. Never into a name
        void Look(JsonNode? node, string where, bool inserted = false)
        {
            if (node is JsonObject o)
                foreach (var (key, value) in o)
                {
                    NotHere(key, where + "." + key);
                    Look(value, where + "." + key, inserted);
                }
            else if (node is JsonArray list)
                for (var i = 0; i < list.Count; i++) Look(list[i], $"{where}[{i}]", inserted);
            else if (node is JsonValue v && v.TryGetValue<string>(out var text))
            {
                if (inserted) Here(text, where);
                else NotHere(text, where);
            }
        }
        // these are shown to the player as they are. (The description and the changes are, too, but they can speak of such a thing.)
        foreach (var key in new[] { "settings", "loads_from" }) Look(root[key], key);
        // what the player reads after installing may speak of anything in braces (a file called {settings.ini}); it is a slip
        // only when it names one of the mod's own settings, whose value will not be put in
        if (root["after_install"] is JsonValue after && after.TryGetValue<string>(out var afterText))
            foreach (var m in Likely.Matches(afterText).Where(m => ids.Contains(m.Groups[1].Value)).DistinctBy(m => m.Value))
                errors.Add($"after_install: '{m.Value}' would stay as it is written: the player's value isn't put into this text.");
        if (root["install"] is not JsonArray install) return;
        for (var i = 0; i < install.Count; i++)
        {
            if (install[i] is not JsonObject step) continue;
            var op = step["op"] is JsonValue said && said.TryGetValue<string>(out var name) ? name : "";
            foreach (var (key, value) in step)
            {
                var where = $"install[{i}].{key}";
                if ((op, key) is ("archive", "add") && value is JsonArray entries)
                {
                    for (var n = 0; n < entries.Count; n++)
                        foreach (var (part, content) in entries[n] as JsonObject ?? [])
                            if (part == "text" && content is JsonValue t && t.TryGetValue<string>(out var text)) Here(text, $"{where}[{n}].text", code: true);
                            else Look(content, $"{where}[{n}].{part}");
                }
                else Look(value, where, inserted: (op, key) is ("ini", "set") or ("lines", "add") or ("launch", "args" or "env"));
            }
        }
    }

    /// <summary>How many letters have to be added, left out, changed or swapped with the next one to make one word of the other.</summary>
    static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}
