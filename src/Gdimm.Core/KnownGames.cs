using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>A game in the list of agreed ids (games.json).</summary>
public sealed record KnownGame(string Key, int? SteamAppId, string Name, IReadOnlyList<string> Probe, IReadOnlyList<string> Also)
{
    /// <summary>How a mod names this game, to show a mod maker.</summary>
    public string HowToName => SteamAppId is { } id ? $"\"steam_appid\": {id}" : $"\"id\": \"{Key["game:".Length..]}\"";
}

/// <summary>What the list says about the game a mod names.</summary>
public sealed record GameCheck(KnownGame? Known, string? Problem, string? Hint);

/// <summary>
/// The ids we use for games. A mod names its game; if two people name the same game differently, the manager sees two
/// games. A Steam game is named by Steam's number, which can't differ. Every other game has only an id somebody made up,
/// and this list is where that id is agreed on: gdimm-cli pack checks against it.
/// The list is games.json in the repository, carried inside the program; GDIMM_GAMES names a file with more.
/// </summary>
public static class KnownGames
{
    static List<KnownGame>? _all;

    public static IReadOnlyList<KnownGame> All => _all ??= Load();

    /// <summary>For tests, and after GDIMM_GAMES changed.</summary>
    public static void Reload() => _all = null;

    static List<KnownGame> Load()
    {
        var games = new List<KnownGame>();
        using (var stream = typeof(KnownGames).Assembly.GetManifestResourceStream("games.json"))
        {
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                Read(reader.ReadToEnd(), games, "the built-in games.json");
            }
        }
        if (Environment.GetEnvironmentVariable("GDIMM_GAMES") is { Length: > 0 } extra && File.Exists(extra)) Read(File.ReadAllText(extra), games, extra);
        return games;
    }

    static void Read(string json, List<KnownGame> into, string shown)
    {
        try
        {
            var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
            foreach (var item in root?["games"] as JsonArray ?? [])
            {
                if (item is not JsonObject o) continue;
                int? appId = o["steam_appid"] is JsonValue a && a.TryGetValue<int>(out var n) ? n : null;
                var id = o["id"]?.GetValue<string>();
                if (appId is null && id is null) continue;
                var key = appId is { } app ? "steam:" + app : "game:" + id;
                List<string> Strings(string name) => o[name] switch
                {
                    JsonArray list => [.. list.Select(x => x!.GetValue<string>())],
                    JsonValue single => [single.GetValue<string>()],
                    _ => [],
                };
                // "also" may be written as ids (lotr-bfme2) or as keys (game:lotr-bfme2, steam:123)
                var also = Strings("also").Select(x => x.Contains(':') ? x : "game:" + x).ToList();
                into.RemoveAll(g => g.Key == key);
                into.Add(new KnownGame(key, appId, o["name"]?.GetValue<string>() ?? key, Strings("probe"), also));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException)
        {
            throw new GdimmException($"{shown} can't be read: {e.Message}");
        }
    }

    /// <summary>The key a game is really known by, when the given one is listed as another name for it.</summary>
    public static string? CanonicalOf(string key) => All.FirstOrDefault(g => g.Also.Contains(key))?.Key;

    static string Plain(string name) => new([.. name.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    public static GameCheck Check(GameRef game)
    {
        if (All.FirstOrDefault(g => g.Key == game.Key) is { } known) return new GameCheck(known, null, null);
        if (All.FirstOrDefault(g => g.Also.Contains(game.Key)) is { } renamed)
            return new GameCheck(renamed, $"'{game.Key}' is an old name for {renamed.Name}. In mod.json's \"game\", write {renamed.HowToName} instead.", null);

        // not in the list under this id: is it there under another?
        var files = game.Probe.Select(p => p.Split('/')[^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clash = All.FirstOrDefault(g => g.Probe.Any(p => files.Contains(p.Split('/')[^1]))) ?? All.FirstOrDefault(g => Plain(g.Name) == Plain(game.Name));
        if (clash is not null)
        {
            var why = clash.Probe.Any(p => files.Contains(p.Split('/')[^1]))
                ? $"a game with {clash.Probe.First(p => files.Contains(p.Split('/')[^1])).Split('/')[^1]} in it"
                : $"a game called {clash.Name}";
            return new GameCheck(clash,
                $"The list of known games already has {why}: {clash.Name}, named by {clash.HowToName}. This mod names its game differently ({game.Key}).\n" +
                $"If it is that game, write {clash.HowToName} in mod.json's \"game\", so the manager shows both mods under one game.\n" +
                "If it really is another game, pack with --new-game.", null);
        }
        if (game.SteamAppId is not null) return new GameCheck(null, null, null);
        static string Quoted(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var probes = string.Join(", ", game.Probe.Select(Quoted));
        return new GameCheck(null, null,
            $"'{game.Key[5..]}' is a new id for a game that isn't on Steam. Tell whoever else mods this game, and add it to GDIMM's games.json so nobody names it differently:\n" +
            $"    {{ \"id\": \"{game.Key[5..]}\", \"name\": {Quoted(game.Name)}, \"probe\": [{probes}] }}");
    }
}
