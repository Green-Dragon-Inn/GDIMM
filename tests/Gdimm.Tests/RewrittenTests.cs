using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Files that mods changed and that the game, the player or an update has written since.</summary>
public class RewrittenTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string Fov = """[ { "op": "ini", "file": "{game}/opt.ini", "set": { "Video": { "Fov": "110" } } } ]""";

    static string Ini(string section, string key, string value) =>
        $$$"""[ { "op": "ini", "file": "{game}/opt.ini", "set": { "{{{section}}}": { "{{{key}}}": "{{{value}}}" } } } ]""";

    [Fact]
    public void Settings_the_game_saved_stay_and_all_off_takes_only_the_mods_value_out()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "; options\r\n[Video]\r\nFov = 90\r\n[Audio]\r\nVolume=5\r\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "; options\r\n[Video]\r\nFov = 110\r\n[Audio]\r\nVolume=9\r\nMuted=0\r\n");      // the player turns it up in the game

        var plan = sb.PlanFor("a.mod");
        Assert.Contains(plan.Notes, n => n.Contains("changes are kept"));
        sb.Manager.Apply(plan);
        Assert.Equal("; options\r\n[Video]\r\nFov = 110\r\n[Audio]\r\nVolume=9\r\nMuted=0\r\n", sb.Read("opt.ini"));
        plan = sb.PlanFor("a.mod");
        Assert.True(plan.NothingToDo);
        Assert.Empty(plan.Notes);

        sb.Apply();
        Assert.Equal("; options\r\n[Video]\r\nFov = 90\r\n[Audio]\r\nVolume=9\r\nMuted=0\r\n", sb.Read("opt.ini"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void All_off_right_after_the_game_saved_its_settings_does_the_same()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=9\n");
        sb.Apply();
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", sb.Read("opt.ini"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void Of_two_mods_that_set_keys_in_a_rewritten_file_one_can_go()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVsync=1\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.AddMod("b.mod", "1.0.0", Ini("Video", "Vsync", "0"));
        sb.Apply("a.mod", "b.mod");
        sb.Write("opt.ini", "[Video]\nFov=110\nVsync=0\nVolume=9\n");
        sb.Apply("b.mod");
        Assert.Equal("[Video]\nFov=90\nVsync=0\nVolume=9\n", sb.Read("opt.ini"));
        sb.Write("opt.ini", "[Video]\nFov=80\nVsync=0\nVolume=2\n");      // and once more, now that Fov is the player's own again
        sb.Apply();
        Assert.Equal("[Video]\nFov=80\nVsync=1\nVolume=2\n", sb.Read("opt.ini"));
    }

    [Fact]
    public void Keys_and_sections_that_came_with_the_mods_go_again()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Audio]\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Ini("Audio", "Boost", "2"));
        sb.AddMod("b.mod", "1.0.0", Ini("Cheats", "Menu", "1"));
        sb.AddMod("c.mod", "1.0.0", Ini("Video", "Fov", "110"));
        sb.Apply("a.mod", "b.mod", "c.mod");
        // the game puts its lines in its own order, and saves something of its own in one of the new sections
        sb.Write("opt.ini", "[Audio]\nBoost=2\nVolume=9\n\n[Cheats]\nMenu=1\n\n[Video]\nFov=110\nWidth=800\n");
        sb.Apply();
        Assert.Equal("[Audio]\nVolume=9\n\n[Video]\nWidth=800\n", sb.Read("opt.ini"));
    }

    [Fact]
    public void A_settings_file_that_came_with_the_mods_goes_unless_the_game_put_something_in_it()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\r\nFov = 110\r\n\r\n");
        sb.Apply();
        Assert.False(sb.Exists("opt.ini"));

        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\nFov=110\n\n[Audio]\nVolume=9\n");
        sb.Apply();
        Assert.Equal("[Audio]\nVolume=9\n", sb.Read("opt.ini"));
    }

    [Fact]
    public void Taking_keys_out_undoes_setting_them_byte_for_byte()
    {
        var utf16 = new UnicodeEncoding(false, true);
        foreach (var original in new[]
        {
            Encoding.UTF8.GetBytes("; Jörg\r\n[A]\r\nName = Zoë \r\n\r\n[B]\r\nx=1"),
            Encoding.Latin1.GetBytes("[A]\nName=Zoë\n"),
            [.. utf16.GetPreamble(), .. utf16.GetBytes("[A]\r\nName=Zoë\r\n")],
            Encoding.UTF8.GetBytes("[A]\nName=Zoë\n"),      // the only letter that tells the encoding is in the value that mods replace
            [],
        })
        {
            (string, string, string)[] set = [("A", "Name", "x"), ("A", "New", "1"), ("a", "new", "2"), ("C", "k", "1"), ("C", "l", "2"), ("D", "m", "3")];
            var modded = IniEditor.Apply(original, set);
            var keys = IniEditor.Compare(original, modded, set.Select(s => (s.Item1, s.Item2)));
            Assert.Equal(5, keys.Count);
            Assert.Equal(original, IniEditor.TakeOut(modded, keys, original));
        }
    }

    [Fact]
    public void An_all_off_that_was_cut_short_after_the_settings_were_put_back_is_picked_up()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=9\n");
        var ctx = sb.Game.Context!;
        var record = File.ReadAllText(Path.Combine(ctx.StateDir, "state.json"));
        var journal = "";
        // the journal as it is once the file is in place: read when the step after it is announced
        sb.AddMod("z.mod", "1.0.0", CopyAll, Sandbox.Files(("files/z.dll", "z")));
        var plan = sb.PlanFor("z.mod");
        sb.Manager.Apply(plan, step =>
        {
            if (!step.Contains("z.dll")) return;
            using var reader = new StreamReader(new FileStream(GameState.JournalFile(ctx), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            journal = reader.ReadToEnd();
        });
        Assert.Contains("opt.ini", journal);
        File.Delete(sb.PathOf("z.dll"));
        File.WriteAllText(Path.Combine(ctx.StateDir, "state.json"), record);
        File.WriteAllText(GameState.JournalFile(ctx), journal);

        sb.Restart();
        Assert.False(sb.State.Files.ContainsKey("game:opt.ini"));
        sb.Apply();
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", sb.Read("opt.ini"));
    }

    [Fact]
    public void The_original_that_was_worked_out_is_kept_with_the_others()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=9\n");
        sb.Apply("a.mod");      // the file is right as it is: only the record changes
        var original = sb.State.Files["game:opt.ini"].Original!;
        var kept = Assert.Single(Directory.GetFiles(sb.PathOf(".gdimm/originals")));
        Assert.Equal(original.Sha256, Path.GetFileName(kept));
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", File.ReadAllText(kept));
        Assert.Equal(original.Size, new FileInfo(kept).Length);
    }

    [Fact]
    public void A_record_from_an_older_manager_is_worked_out_from_the_mods_that_are_on()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        ForgetKeys(sb);
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=9\n");
        sb.Apply("a.mod");
        Assert.Equal(new IniKey("Video", "Fov", "90", false, "110"), Assert.Single(sb.State.Files["game:opt.ini"].IniKeys!));
        sb.Apply();
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", sb.Read("opt.ini"));

        // with the mod already switched off nothing tells which keys were its: the file counts as the game's, as before
        sb.Apply("a.mod");
        ForgetKeys(sb);
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=2\n");
        var plan = sb.Apply();
        Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        Assert.Equal("[Video]\nFov=110\nVolume=2\n", sb.Read("opt.ini"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mods_own_key_that_the_player_changed_is_the_players_after_all_off(bool applyBetween)
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVsync=1\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.AddMod("b.mod", "1.0.0", Fov);      // the same value from two mods
        sb.AddMod("c.mod", "1.0.0", Ini("Video", "Vsync", "0"));
        sb.AddMod("d.mod", "1.0.0", Ini("New", "x", "1"));
        sb.Apply("a.mod", "b.mod", "c.mod", "d.mod");
        Assert.Equal(3, sb.State.Files["game:opt.ini"].IniKeys!.Count);
        sb.Write("opt.ini", "[Video]\nFov=100\nVsync=0\n\n[New]\nx=2\n");
        if (applyBetween)
        {
            sb.Apply("a.mod", "b.mod", "c.mod", "d.mod");
            Assert.Equal("[Video]\nFov=110\nVsync=0\n\n[New]\nx=1\n", sb.Read("opt.ini"));
        }
        sb.Apply();
        Assert.Equal("[Video]\nFov=100\nVsync=1\n\n[New]\nx=2\n", sb.Read("opt.ini"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mods_own_key_that_the_player_took_out_stays_out_after_all_off(bool applyBetween)
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        sb.Write("opt.ini", "[Video]\nVolume=9\n");
        if (applyBetween)
        {
            sb.Apply("a.mod");
            Assert.Equal("[Video]\nVolume=9\nFov=110\n", sb.Read("opt.ini"));
        }
        sb.Apply();
        Assert.Equal("[Video]\nVolume=9\n", sb.Read("opt.ini"));
    }

    [Theory]
    [InlineData("110", "110.000000")]
    [InlineData("true", "\"True\"")]
    public void A_mods_value_that_the_game_only_wrote_in_its_own_way_is_still_the_mods(string set, string saved)
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\n");
        sb.AddMod("a.mod", "1.0.0", Ini("Video", "Fov", set));
        sb.Apply("a.mod");
        sb.Write("opt.ini", $"[Video]\nFov={saved}\nVolume=9\n");
        sb.Apply();
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", sb.Read("opt.ini"));
    }

    [Fact]
    public void A_record_that_doesnt_say_what_the_mods_set_puts_the_old_value_back()
    {
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\nVolume=5\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        var file = sb.PathOf(".gdimm/state.json");
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.True(root["files"]![0]!["ini"]![0]!.AsObject().Remove("set"));
        File.WriteAllText(file, root.ToJsonString());
        sb.Write("opt.ini", "[Video]\nFov=100\nVolume=9\n");
        sb.Apply();
        Assert.Equal("[Video]\nFov=90\nVolume=9\n", sb.Read("opt.ini"));
    }

    static void ForgetKeys(Sandbox sb)
    {
        var file = sb.PathOf(".gdimm/state.json");
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var entry in root["files"]!.AsArray()) entry!.AsObject().Remove("ini");
        File.WriteAllText(file, root.ToJsonString());
    }

    // A game from Steam can patch itself with its own launcher: Steam's build number stays, and the files are new all the
    // same. So an unchanged build number says nothing about a changed file, and the file as it is now is the game's own.
    [Fact]
    public void A_Steam_game_that_patched_itself_keeps_its_new_file()
    {
        using var game = new SteamGame("1");
        game.Write("data.index", "index v1");
        game.Add("a.mod", ("files/data.index", "modded index"));
        game.Apply("a.mod");
        game.Write("data.index", "index v2");

        var plan = game.Plan("a.mod");
        Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        game.Box.Manager.Apply(plan);
        Assert.Equal("modded index", game.Read("data.index"));
        game.Apply();
        Assert.Equal("index v2", game.Read("data.index"));
        Assert.False(Directory.Exists(Path.Combine(game.Dir, ".gdimm")));
    }

    [Fact]
    public void An_older_record_with_its_mods_off_is_planned_without_reading_the_saved_original()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var sb = new Sandbox();
        sb.Write("opt.ini", "[Video]\nFov=90\n");
        sb.AddMod("a.mod", "1.0.0", Fov);
        sb.Apply("a.mod");
        ForgetKeys(sb);
        sb.Write("opt.ini", "[Video]\nFov=110\nVolume=9\n");
        var saved = Directory.GetFiles(sb.PathOf(".gdimm/originals")).Single();
        File.SetUnixFileMode(saved, UnixFileMode.None);
        try
        {
            // nothing says which keys were the mods', so the file is the game's as it is: the rule for every other file
            var plan = sb.PlanFor();
            Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        }
        finally
        {
            File.SetUnixFileMode(saved, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Theory]
    [InlineData("2", true)]       // Steam updated the game
    [InlineData("1", false)]      // a record without a build number
    public void After_a_game_update_or_when_nobody_knows_the_file_as_it_is_now_is_the_games_own(string build, bool recorded)
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        if (!recorded)
        {
            var file = Path.Combine(game.Dir, ".gdimm", "state.json");
            var root = JsonNode.Parse(File.ReadAllText(file))!;
            root["build_id"] = null;
            File.WriteAllText(file, root.ToJsonString());
        }
        game.SetBuild(build);
        game.Write("engine.dll", "engine v2");
        var plan = game.Plan("a.mod");
        Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        game.Box.Manager.Apply(plan);
        Assert.Equal(recorded ? "engine v2" : "modded engine", game.Read("engine.dll"));      // after an update the mod is held: HoldTests
        game.Apply();
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    [Fact]
    public void A_replaced_file_of_a_game_that_isnt_Steams_is_the_games_own_once_it_changes()
    {
        using var sb = new Sandbox();
        sb.Write("engine.dll", "patch 1.0");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/engine.dll", "modded engine")));
        sb.Apply("a.mod");
        sb.Write("engine.dll", "patch 1.1");
        var plan = sb.Apply();
        Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        Assert.Equal("patch 1.1", sb.Read("engine.dll"));
    }

    /// <summary>A pretend game in a pretend Steam library, with a build number.</summary>
    sealed class SteamGame : IDisposable
    {
        const string Key = "steam:555";
        public Sandbox Box { get; } = new();
        string Steam => Path.Combine(Box.Root, "steam");
        public string Dir => Path.Combine(Steam, "steamapps", "common", "Some Game");

        public SteamGame(string build)
        {
            Directory.CreateDirectory(Dir);
            Write("game.exe", "the game");
            SetBuild(build);
            Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Steam);
        }

        public void Dispose() => Box.Dispose();

        public void SetBuild(string build) => File.WriteAllText(Path.Combine(Steam, "steamapps", "appmanifest_555.acf"),
            $$""" "AppState" { "appid" "555" "name" "Some Game" "installdir" "Some Game" "LastUpdated" "{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}" "buildid" "{{build}}" } """);

        public void Write(string file, string text) => File.WriteAllText(Path.Combine(Dir, file), text);
        public string Read(string file) => File.ReadAllText(Path.Combine(Dir, file));

        public void Add(string id, params (string Path, string Text)[] files)
        {
            var folder = Box.ModFolder(id, "1.0.0", CopyAll, Sandbox.Files(files));
            var manifest = Path.Combine(folder, "mod.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 555, "name": "Some Game", "probe": "game.exe" }"""));
            var file = Path.Combine(Box.Root, id + ".gdimod");
            Package.Pack(folder, file);
            Box.Manager.Add(file);
        }

        public Plan Plan(params string[] ids)
        {
            Box.Manager.SetEnabledIds(Key, ids);
            return Box.Manager.Plan(Box.Manager.Game(Key));
        }

        public void Apply(params string[] ids)
        {
            Box.Manager.Apply(Plan(ids));
            Assert.True(Plan(ids).NothingToDo);
        }
    }
}
