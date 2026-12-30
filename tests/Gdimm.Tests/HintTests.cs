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

/// <summary>A Windows game on Linux is known for one, and its programs are started through Wine in its prefix.</summary>
public class StartTests
{
    static GameInfo GameAt(Sandbox sb, string dir, string probe)
    {
        var src = Path.Combine(sb.Root, "src-start");
        Directory.CreateDirectory(Path.Combine(src, "files"));
        File.WriteAllText(Path.Combine(src, "mod.json"), $$"""
            { "format": "gdimm-1", "id": "start.mod", "name": "start", "version": "1.0.0",
              "game": { "id": "startgame", "name": "Start Game", "probe": "{{probe}}" },
              "install": [ { "op": "copy", "from": "files", "to": "{game}" } ] }
            """);
        File.WriteAllText(Path.Combine(src, "files", "mod.dll"), "mod");
        Package.Pack(src, Path.Combine(sb.Root, "start.gdimod"));
        sb.Manager.Add(Path.Combine(sb.Root, "start.gdimod"));
        var game = sb.Manager.Games().Single(g => g.Game.Key == "game:startgame");
        sb.Manager.SetChosenDir(game.Game, dir);
        return sb.Manager.Game("game:startgame");
    }

    [Fact]
    public void A_game_known_by_a_data_file_is_still_a_Windows_game_when_its_folder_holds_Windows_programs()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var dir = Path.Combine(sb.Root, "avp");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "GAME.REZ"), "data");
        File.WriteAllText(Path.Combine(dir, "lithtech.exe"), "MZ");
        Assert.Equal("proton", GameAt(sb, dir, "GAME.REZ").Context!.Platform);

        // a game made for Linux can bring an .exe too: its Linux program beside it says what it is
        File.WriteAllBytes(Path.Combine(dir, "game.x86_64"), [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0]);
        sb.Manager.Refresh();
        Assert.Equal("linux", sb.Manager.Game("game:startgame").Context!.Platform);
    }

    [Fact]
    public void A_Windows_program_is_started_through_Wine_in_the_games_prefix_or_through_the_Proton_that_made_it()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var dir = Path.Combine(sb.Root, "avp");
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        File.WriteAllText(Path.Combine(dir, "GAME.REZ"), "data");
        File.WriteAllText(Path.Combine(dir, "Play Game.exe"), "MZ");
        File.WriteAllText(Path.Combine(dir, "bin", "tool.sh"), "#!/bin/sh");
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var game = GameAt(sb, dir, "Play Game.exe");

        // no prefix is known: it says what to do, in words a plugin can show as they are
        Assert.Contains("Select Wine prefix", Assert.Throws<GdimmException>(() => GameStart.Command(game.Context!, "Play Game.exe")).Message);
        Assert.Contains("There is no nothing.exe", Assert.Throws<GdimmException>(() => GameStart.Command(game.Context!, "nothing.exe")).Message);

        // a prefix that Proton made is run by that Proton, and capitals in the program's name don't matter
        var compat = Path.Combine(sb.Root, "compatdata", "1");
        var proton = Path.Combine(sb.Root, "Proton 10");
        Directory.CreateDirectory(Path.Combine(compat, "pfx", "drive_c"));
        Directory.CreateDirectory(Path.Combine(proton, "files"));
        File.WriteAllText(Path.Combine(compat, "pfx", "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(proton, "proton"), "#!/usr/bin/env python3");
        File.WriteAllText(Path.Combine(compat, "config_info"), $"10.0\n{proton}/files/share/fonts/\n");
        sb.Manager.SetChosenPrefix(game.Game, compat);
        var start = GameStart.Command(sb.Manager.Game("game:startgame").Context!, "play game.EXE", ["-windowed", "two words"], new Dictionary<string, string> { ["ROOM"] = "7" });
        Assert.Equal(Path.Combine(proton, "proton"), start.FileName);
        Assert.Equal(["run", Path.Combine(dir, "Play Game.exe"), "-windowed", "two words"], start.ArgumentList);
        Assert.Equal(compat, start.Environment["STEAM_COMPAT_DATA_PATH"]);
        Assert.Equal("7", start.Environment["ROOM"]);
        Assert.Equal(dir, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);

        // a program for Linux is started as it is
        Assert.Equal(Path.Combine(dir, "bin", "tool.sh"), GameStart.Command(sb.Manager.Game("game:startgame").Context!, "bin/tool.sh").FileName);
    }
}
