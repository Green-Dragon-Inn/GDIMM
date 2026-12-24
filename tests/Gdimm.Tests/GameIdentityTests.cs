using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>One game that two mod makers named differently.</summary>
public class GameIdentityTests
{
    static GameRef Custom(string id, string name, params string[] probe) => new("game:" + id, null, name, probe, []);

    /// <summary>Packs a mod for a game named the way the test says, and adds it.</summary>
    static void AddModFor(Sandbox sb, string gameJson, string modId, string file)
    {
        var dir = Path.Combine(sb.Root, "src-" + modId);
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        File.WriteAllText(Path.Combine(dir, "mod.json"), $$"""
            { "format": "gdimm-1", "id": "{{modId}}", "name": "{{modId}}", "version": "1.0.0", "game": {{gameJson}},
              "install": [ { "op": "copy", "from": "files", "to": "{game}" } ] }
            """);
        File.WriteAllText(Path.Combine(dir, "files", file), modId);
        var packed = Path.Combine(sb.Root, modId + ".gdimod");
        Package.Pack(dir, packed);
        sb.Manager.Add(packed);
    }

    const string One = """{ "id": "bfme-two", "name": "Battle for Middle-earth 2", "probe": "game.exe" }""";
    const string Other = """{ "id": "lotr-bfme2", "name": "LOTR: BFME II", "probe": "game.exe" }""";

    [Fact]
    public void The_list_of_known_games_catches_a_game_named_differently()
    {
        // in the list under this very id, or by its Steam number: fine
        Assert.Null(KnownGames.Check(Custom("bfme2", "BFME 2", "lotrbfme2.exe")).Problem);
        Assert.Null(KnownGames.Check(new GameRef("steam:12810", 12810, "Overlord 2", ["Overlord2.exe"], [])).Problem);

        // the same game file under a made-up id
        var renamed = KnownGames.Check(Custom("lotr-bfme2", "LOTR BFME II", "lotrbfme2.exe"));
        Assert.Contains("\"id\": \"bfme2\"", renamed.Problem);
        Assert.Contains("--new-game", renamed.Problem);
        // a Steam game given an id of somebody's own, found by its file, wherever in the folder the mod says it is
        Assert.Contains("\"steam_appid\": 111900", KnownGames.Check(Custom("gome", "GOME", "GOME.exe")).Problem);
        // the same name, another file
        Assert.Contains("\"id\": \"bfme2\"", KnownGames.Check(Custom("bfme-ii", "The Battle for Middle-Earth II", "game.dat")).Problem);

        // a game nobody has listed: a Steam game needs nothing; another gets the line to add
        var steam = KnownGames.Check(new GameRef("steam:99999", 99999, "Some Game", ["some.exe"], []));
        Assert.Null(steam.Problem);
        Assert.Null(steam.Hint);
        var fresh = KnownGames.Check(Custom("my-old-game", "My \"Old\" Game", "old.exe"));
        Assert.Null(fresh.Problem);
        Assert.Contains("""{ "id": "my-old-game", "name": "My \"Old\" Game", "probe": ["old.exe"] }""", fresh.Hint);
    }

    [Fact]
    public void An_id_the_list_calls_another_name_for_a_game_shows_under_that_game()
    {
        using var sb = new Sandbox();
        var list = Path.Combine(sb.Root, "more-games.json");
        File.WriteAllText(list, """{ "games": [ { "id": "bfme-two", "name": "Battle for Middle-earth 2", "probe": ["game.exe"], "also": ["lotr-bfme2"] } ] }""");
        Environment.SetEnvironmentVariable("GDIMM_GAMES", list);
        KnownGames.Reload();
        try
        {
            Assert.Contains("old name", KnownGames.Check(Custom("lotr-bfme2", "x", "game.exe")).Problem);
            AddModFor(sb, One, "a.mod", "a.dll");
            AddModFor(sb, Other, "b.mod", "b.dll");
            var game = Assert.Single(sb.Manager.Games());
            Assert.Equal(("game:bfme-two", 2), (game.Game.Key, game.ModCount));
            Assert.Empty(sb.Manager.JoinedTo(game.Game.Key));      // the list says so; nothing was joined here that could be taken back
        }
        finally
        {
            Environment.SetEnvironmentVariable("GDIMM_GAMES", null);
            KnownGames.Reload();
        }
    }

    [Fact]
    public void A_game_whose_file_is_in_another_games_folder_is_offered_as_the_same_and_joined_when_the_player_says_so()
    {
        using var sb = new Sandbox();
        AddModFor(sb, One, "a.mod", "a.dll");
        AddModFor(sb, Other, "b.mod", "b.dll");
        var first = sb.Manager.Games().Single(g => g.Game.Key == "game:bfme-two");
        sb.Manager.SetChosenDir(first.Game, sb.GameDir);
        sb.Manager.SetEnabledIds("game:lotr-bfme2", ["b.mod"]);
        sb.Manager.SetEnabledIds("game:bfme-two", ["a.mod"]);

        // found and not found: two games, and a guess, but nothing done on a file name alone
        Assert.Equal(2, sb.Manager.Games().Count);
        var hint = Assert.Single(sb.Manager.SameGameHints());
        Assert.Equal(("game:lotr-bfme2", "game:bfme-two", "game.exe"), (hint.Missing.Game.Key, hint.Found.Game.Key, hint.File));

        var kept = sb.Manager.MarkSame(hint.Missing.Game.Key, hint.Found.Game.Key);
        Assert.Equal("game:bfme-two", kept);
        var game = Assert.Single(sb.Manager.Games());
        Assert.Equal(2, game.ModCount);
        Assert.NotNull(game.Context);
        Assert.Equal(["game:lotr-bfme2"], sb.Manager.JoinedTo(kept));
        Assert.Empty(sb.Manager.SameGameHints());
        // what was switched on under either id is on, and both mods go into the one game
        Assert.Equal(["a.mod", "b.mod"], sb.Manager.EnabledIds("game:lotr-bfme2"));
        var plan = sb.Manager.Plan(game);
        Assert.True(plan.CanApply, string.Join(" | ", plan.Blocking.Select(p => p.Message)));
        sb.Manager.Apply(plan);
        Assert.True(sb.Exists("a.dll") && sb.Exists("b.dll"));
        Assert.Equal(2, sb.Manager.State(game.Context!).Applied.Count);

        // a second start of the manager still knows
        sb.Restart();
        Assert.Single(sb.Manager.Games());

        sb.Manager.Separate("game:lotr-bfme2");
        Assert.Equal(2, sb.Manager.Games().Count);
        Assert.Throws<GdimmException>(() => sb.Manager.Separate("game:lotr-bfme2"));
    }

    [Fact]
    public void Two_ids_that_are_the_same_folder_are_joined_without_asking_and_Steams_number_is_the_one_kept()
    {
        using var sb = new Sandbox();
        // the game is in a Steam library under number 555; one mod names it by that, the other by an id of its maker's own
        var steam = Path.Combine(sb.Root, "steam");
        var installed = Path.Combine(steam, "steamapps", "common", "Some Game");
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(installed, "game.exe"), "the game");
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_555.acf"), """ "AppState" { "appid" "555" "name" "Some Game" "installdir" "Some Game" "buildid" "1" } """);
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", steam);

        AddModFor(sb, """{ "steam_appid": 555, "name": "Some Game", "probe": "game.exe" }""", "a.mod", "a.dll");
        AddModFor(sb, """{ "id": "somegame", "name": "SomeGame (GOG)", "probe": "game.exe" }""", "b.mod", "b.dll");
        Assert.Equal(2, sb.Manager.Games().Count);
        Assert.Empty(sb.Manager.JoinNotes);

        // the player points the second one at its folder, which is the first one's
        sb.Manager.SetChosenDir(sb.Manager.Game("game:somegame").Game, installed);
        var game = Assert.Single(sb.Manager.Games());
        Assert.Equal(("steam:555", "Some Game", 2), (game.Game.Key, game.Game.Name, game.ModCount));
        Assert.Contains("same folder", Assert.Single(sb.Manager.JoinNotes));
        Assert.Equal("1", game.Context!.BuildId);
        Assert.Equal(["a.mod", "b.mod"], sb.Manager.Mods(game).Select(m => m.Id).Order());
    }
}
