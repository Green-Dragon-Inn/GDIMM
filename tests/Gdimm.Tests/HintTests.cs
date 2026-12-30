using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>A mod says where its game usually is ("look_in"), for the games Steam can't point to.</summary>
public class HintTests
{
    /// <summary>Adds a mod for a game of its own, with what its game block says besides the id, name and probe.</summary>
    static void AddMod(Sandbox sb, string id, string game, string lookIn)
    {
        var dir = Path.Combine(sb.Root, "src-" + id);
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        File.WriteAllText(Path.Combine(dir, "mod.json"), $$"""
            { "format": "gdimm-1", "id": "{{id}}", "name": "{{id}}", "version": "1.0.0",
              "game": { "id": "{{game}}", "name": "Hinted Game", "probe": "hinted.exe", "look_in": {{lookIn}} },
              "install": [ { "op": "copy", "from": "files", "to": "{game}" } ] }
            """);
        File.WriteAllText(Path.Combine(dir, "files", id + ".dll"), id);
        Package.Pack(dir, Path.Combine(sb.Root, id + ".gdimod"));
        sb.Manager.Add(Path.Combine(sb.Root, id + ".gdimod"));
    }

    static string Install(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "hinted.exe"), "the game");
        return folder;
    }

    static string Slashes(string path) => path.Replace('\\', '/');

    [Fact]
    public void A_game_that_Steam_does_not_know_is_found_in_a_place_its_mod_names()
    {
        using var sb = new Sandbox();
        var where = Install(Path.Combine(sb.Root, "elsewhere", "Hinted Game"));
        AddMod(sb, "a.mod", "hinted", $"""[ "{Slashes(Path.Combine(sb.Root, "nowhere"))}", "{Slashes(where)}" ]""");
        var game = sb.Manager.Games().Single(g => g.Game.Key == "game:hinted");
        Assert.Equal(where, game.Context?.GameDir);

        // and it can be modded there like any other
        sb.Manager.SetEnabledIds("game:hinted", ["a.mod"]);
        sb.Manager.Apply(sb.Manager.Plan(game));
        Assert.True(File.Exists(Path.Combine(where, "a.mod.dll")));
    }

    [Fact]
    public void A_folder_the_player_chose_counts_before_any_place_a_mod_names()
    {
        using var sb = new Sandbox();
        var hinted = Install(Path.Combine(sb.Root, "hinted"));
        var chosen = Install(Path.Combine(sb.Root, "chosen"));
        AddMod(sb, "a.mod", "hinted", $"""[ "{Slashes(hinted)}" ]""");
        var game = sb.Manager.Games().Single(g => g.Game.Key == "game:hinted");
        sb.Manager.SetChosenDir(game.Game, chosen);
        Assert.Equal(chosen, sb.Manager.Game("game:hinted").Context?.GameDir);
    }

    [Fact]
    public void When_the_game_is_in_none_of_the_places_the_reason_names_them_and_a_second_mod_can_know_better()
    {
        using var sb = new Sandbox();
        AddMod(sb, "a.mod", "hinted", $"""[ "{Slashes(Path.Combine(sb.Root, "nowhere"))}" ]""");
        var game = sb.Manager.Games().Single(g => g.Game.Key == "game:hinted");
        Assert.Null(game.Context);
        Assert.Contains("isn't in the place its mods name either", game.WhyNot);
        Assert.Contains("nowhere", game.WhyNot);
        Assert.EndsWith("select the folder it is installed in.", game.WhyNot);

        // every mod and plugin for the game may know another place: all of them are looked in
        var where = Install(Path.Combine(sb.Root, "second"));
        AddMod(sb, "b.mod", "hinted", $"""[ "{Slashes(where)}" ]""");
        Assert.Equal(where, sb.Manager.Game("game:hinted").Context?.GameDir);
    }

    [Fact]
    public void On_Linux_a_Windows_place_is_looked_for_inside_the_Wine_prefix_whatever_its_capitals()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var onC = Install(Path.Combine(sb.Prefix, "drive_c", "BFME2"));
        AddMod(sb, "a.mod", "hinted", """[ "C:\\bfme2" ]""");
        Assert.Equal(onC, sb.Manager.Game("game:hinted").Context?.GameDir);
        Assert.Equal(sb.Prefix, sb.Manager.Game("game:hinted").Context?.PrefixDir);
        Assert.Equal("proton", sb.Manager.Game("game:hinted").Context?.Platform);
    }

    [Fact]
    public void Any_drive_and_Program_Files_are_places_too()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        AddMod(sb, "a.mod", "hinted", """[ "?:/Games/Hinted", "{programfiles}/Maker/Hinted Game" ]""");
        Assert.Null(sb.Manager.Game("game:hinted").Context);
        var inFiles = Install(Path.Combine(sb.Prefix, "drive_c", "Program Files (x86)", "Maker", "Hinted Game"));
        sb.Manager.Refresh();      // "Refresh games" in the window: the places are looked in again
        Assert.Equal(inFiles, sb.Manager.Game("game:hinted").Context?.GameDir);
    }

    [Theory]
    [InlineData("BFME2")]                 // where below?
    [InlineData("../BFME2")]
    [InlineData("C:/Games/../Windows")]
    [InlineData("HKLM/InstallPath")]      // a key and a value, at least
    [InlineData("")]
    public void A_place_has_to_be_a_whole_path(string place)
    {
        var e = Assert.Throws<GdimmException>(() => Manifest.Parse($$"""
            { "format": "gdimm-1", "id": "a.mod", "name": "a", "version": "1.0.0",
              "game": { "id": "hinted", "name": "Hinted Game", "probe": "hinted.exe", "look_in": [ "{{place}}" ] },
              "install": [ { "op": "copy", "from": "files", "to": "{game}" } ] }
            """, "mod.json"));
        Assert.Contains("game.look_in", e.Message);
    }

    [Theory]
    [InlineData("C:/BFME2")]
    [InlineData("?:\\\\BFME2")]
    [InlineData("{programfiles}/Electronic Arts/The Battle for Middle-earth (tm) II")]
    [InlineData("~/Games/bfme2")]
    [InlineData("/opt/games/bfme2")]
    [InlineData("HKLM/SOFTWARE/Electronic Arts/The Battle for Middle-earth II/InstallPath")]
    public void These_are_places(string place) => Assert.Null(GameHints.Check(place.Replace("\\\\", "\\")));
}
