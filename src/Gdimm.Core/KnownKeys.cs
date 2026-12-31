using System.Text.Json.Nodes;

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
        ["a mod.json"] = "format id name version authors description changes homepage after_install game multiplayer requires requires_plugins conflicts overrides min_manager settings install docs updates build",
        ["a plugin.json"] = "format id name version authors description game assembly type min_manager updates build",
        ["the build note"] = "commit dirty",      // written by "pack"
        ["the game"] = "steam_appid id name probe tested_builds icon banner look_in",
        ["an entry of requires"] = "id version",
        ["a document"] = "title file",
        ["a setting"] = "id label type default min max choices note true false write section",
        ["a choice"] = "value label",
        ["a copy step"] = "op when from to mode executable expect",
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
    };

    /// <summary>Values of the wrong kind that reading passes over in silence, as if the key weren't there.</summary>
    static string? WrongKind(string what, string key, JsonNode value) => (what, key) switch
    {
        (_, "min" or "max") when value is not JsonValue v || !v.TryGetValue<long>(out _) => "must be a whole number, without quotes",
        (_, "occurrences") when value is not JsonValue v || !v.TryGetValue<int>(out _) => "must be a whole number, without quotes",
        (_, "create") when value is not JsonValue v || !v.TryGetValue<bool>(out _) => "must be true or false, without quotes",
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

    /// <summary>" Did you mean 'when'?", or null when nothing known is close to it.</summary>
    public static string? Suggest(string key, IEnumerable<string> known)
    {
        var (nearest, distance) = known.Select(k => (k, Distance(key.ToLowerInvariant(), k))).MinBy(k => k.Item2);
        return distance <= (key.Length < 5 ? 1 : 2) ? $" Did you mean '{nearest}'?" : null;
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
