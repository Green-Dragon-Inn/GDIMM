using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What two makers ran into who ported a real mod pack and built many small conflicting mods: files that several sides write to, and what Apply and All off say.</summary>
public class Round2Tests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string ConfigCopy = """{ "op": "copy", "from": "files/b.cfg", "to": "{game}/b.cfg", "mode": "config" }""";
    const string Players = "Range = 3\nKey = MYKEY\n";
    const string Mods = "Range = 10\nKey = F1\n";
    const string Spawn = """[ { "op": "ini", "file": "{game}/b.cfg", "set": { "Main": { "Spawn": "Disabled" } } } ]""";

    static (int Code, string Said) Cli(Sandbox sb, params string[] args)
    {
        var (output, error, text) = (Console.Out, Console.Error, new StringWriter());
        Console.SetOut(text);
        Console.SetError(text);
        try { return ((int)System.Reflection.Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])[.. args, "--home", Path.Combine(sb.Root, "home")]])!, text.ToString()); }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            sb.Manager.CatchUp();
        }
    }

    /// <summary>After any Apply: planning again without touching anything says that nothing is to do, also for a manager that was just started, and applying again changes no file.</summary>
    static void Settled(Sandbox sb)
    {
        var files = sb.Snapshot();
        for (var i = 0; i < 2; i++)
        {
            var plan = sb.Manager.Plan(sb.Game);
            Assert.True(plan.CanApply, PlanReport.Problems(plan));
            Assert.True(plan.NothingToDo, string.Join(", ", plan.Changes));
            sb.Manager.Apply(plan);
            sb.Restart();
        }
        Assert.Equal(files, sb.Snapshot());
    }

    static Plan On(Sandbox sb, params string[] ids)
    {
        var plan = sb.Apply(ids);
        Settled(sb);
        return plan;
    }

    // ---- 1: a config copy and another step on one file

    /// <summary>A second step on b.cfg that changes the range, and what it makes of a value.</summary>
    static string Step(string kind) => kind switch
    {
        "ini" => """{ "op": "ini", "file": "{game}/b.cfg", "set": { "": { "Range": "50" } } }""",
        "lines" => """{ "op": "lines", "file": "{game}/b.cfg", "add": ["Extra = 1"] }""",
        "patch" => """{ "op": "patch", "file": "{game}/b.cfg", "find": [ { "pattern": "52 61 6e 67 65 20 3d 20 ??", "replace": "?? ?? ?? ?? ?? ?? ?? ?? 39" } ] }""",
        _ => throw new ArgumentException(kind),
    };

    static string With(string kind, string text) => kind switch
    {
        "ini" => System.Text.RegularExpressions.Regex.Replace(text, "Range = .*", "Range = 50"),
        "lines" => text + "Extra = 1\n",
        _ => System.Text.RegularExpressions.Regex.Replace(text, "Range = .", "Range = 9"),
    };

    static string[] TwoMods(Sandbox sb, string kind, bool oneMod, string version = "1.0.0", string file = Mods)
    {
        sb.AddMod("m.mod", version, oneMod ? $"[ {ConfigCopy}, {Step(kind)} ]" : $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", file)));
        if (oneMod) return ["m.mod"];
        if (version == "1.0.0") sb.AddMod("a.tweak", "1.0.0", $"[ {Step(kind)} ]");
        return ["m.mod", "a.tweak"];
    }

    [Theory]
    [InlineData("ini", true, true)]
    [InlineData("ini", true, false)]
    [InlineData("ini", false, true)]
    [InlineData("ini", false, false)]
    [InlineData("lines", true, true)]
    [InlineData("lines", false, false)]
    [InlineData("patch", true, true)]
    [InlineData("patch", false, true)]
    [InlineData("patch", false, false)]
    public void The_players_file_stays_theirs_beside_a_config_copy_and_another_step(string kind, bool oneMod, bool applyBetween)
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", Players);
        var ids = TwoMods(sb, kind, oneMod);
        var plan = On(sb, ids);
        Assert.Contains(plan.Notes, n => n.Contains("was there already"));
        Assert.Equal(With(kind, Players), sb.Read("b.cfg"));

        sb.Write("b.cfg", "# mine\n" + With(kind, Players).Replace("MYKEY", "EDITED"));
        if (applyBetween)
        {
            On(sb, ids);
            Assert.Equal("# mine\n" + With(kind, Players.Replace("MYKEY", "EDITED")), sb.Read("b.cfg"));
            TwoMods(sb, kind, oneMod, "2.0.0", "Range = 11\nKey = F2\nNew = 1\n");
            On(sb, ids);
            Assert.Equal("# mine\n" + With(kind, Players.Replace("MYKEY", "EDITED")), sb.Read("b.cfg"));
        }
        On(sb);
        Assert.Equal("# mine\n" + Players.Replace("MYKEY", "EDITED"), sb.Read("b.cfg"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
        Assert.Empty(sb.Manager.KeptFor(Sandbox.Key).Files);
    }

    [Theory]
    [InlineData("ini", true)]
    [InlineData("ini", false)]
    [InlineData("lines", false)]
    [InlineData("patch", false)]
    public void A_config_file_that_was_put_in_and_edited_stays_the_players_too(string kind, bool oneMod)
    {
        using var sb = new Sandbox();
        var ids = TwoMods(sb, kind, oneMod);
        On(sb, ids);
        Assert.Equal(With(kind, Mods), sb.Read("b.cfg"));
        // not touched: the newer version's file comes, with the other step done to it
        const string second = "Range = 11\nKey = F2\nNew = 1\n";
        TwoMods(sb, kind, oneMod, "2.0.0", second);
        Assert.Empty(On(sb, ids).NotUpdated);
        Assert.Equal(With(kind, second), sb.Read("b.cfg"));

        var edited = second.Replace("F2", "EDITED");
        sb.Write("b.cfg", "# mine\n" + With(kind, edited));
        On(sb, ids);
        Assert.Equal("# mine\n" + With(kind, edited), sb.Read("b.cfg"));
        TwoMods(sb, kind, oneMod, "3.0.0", "Range = 12\nKey = F3\n");
        var plan = On(sb, ids);
        Assert.Equal(["{game}/b.cfg"], plan.NotUpdated);
        Assert.Contains(plan.Notes, n => n.Contains("m.mod 3.0.0 brings for it was not put in"));
        Assert.Equal("# mine\n" + With(kind, edited), sb.Read("b.cfg"));

        On(sb);
        Assert.Equal("# mine\n" + edited, sb.Read("b.cfg"));
        Assert.Equal(["b.cfg"], sb.Manager.LeftIn(sb.Game));
    }

    [Theory]
    [InlineData("ini")]
    [InlineData("lines")]
    [InlineData("patch")]
    public void Either_mod_of_an_edited_config_file_can_go_first(string kind)
    {
        foreach (var first in new[] { "m.mod", "a.tweak" })
        {
            using var sb = new Sandbox();
            TwoMods(sb, kind, oneMod: false);
            On(sb, "m.mod", "a.tweak");
            var edited = Mods.Replace("F1", "EDITED");
            sb.Write("b.cfg", With(kind, edited));
            On(sb, first);
            Assert.Equal(first == "m.mod" ? edited : With(kind, edited), sb.Read("b.cfg"));
            On(sb, "m.mod", "a.tweak");
            Assert.Equal(With(kind, edited), sb.Read("b.cfg"));
            On(sb);
            Assert.Equal(edited, sb.Read("b.cfg"));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Whatever_the_player_the_program_and_the_switches_do_it_settles_and_each_keeps_their_own(int seed)
    {
        using var sb = new Sandbox();
        var random = new Random(seed);
        if (seed % 2 == 0) sb.Write("b.cfg", "[A]\nown = first\nk0 = old\n\n[B]\nk2 = old\n");
        for (var v = 0; v < 3; v++) sb.AddMod("m.mod", $"1.{v}.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", $"[A]\nown = first\nk0 = def{v}\nk1 = def{v}\n\n[B]\nk2 = def{v}\n")));
        sb.AddMod("t.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/b.cfg", "set": { "A": { "k0": "MOD", "k1": "true" } } } ]""");
        sb.AddMod("u.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/b.cfg", "set": { "B": { "k2": "MOD", "k3": "MOD" }, "C": { "k4": "MOD" } } }, { "op": "lines", "file": "{game}/b.cfg", "section": "B", "add": ["LineMOD"] } ]""");
        On(sb, "m.mod", "t.mod", "u.mod");
        string[] all = ["m.mod", "t.mod", "u.mod"];
        var own = "first";
        for (var step = 0; step < 40; step++)
        {
            var text = sb.Exists("b.cfg") ? sb.Read("b.cfg") : "";
            switch (random.Next(4))
            {
                case 0 when text.Contains("own = "):
                    sb.Write("b.cfg", text.Replace("own = " + own, "own = " + (own = "p" + step)));
                    break;
                case 1:      // the program writes the file anew, in its own way
                    sb.Write("b.cfg", "## written by the program\n\n" + string.Concat(text.Split('\n').Where(l => l.Trim().Length > 0 && !l.StartsWith('#'))
                        .Select(l => l.StartsWith('[') ? $"{l}\n\n" : $"# about it\n{l.Split('=')[0].Trim()}{(l.Contains('=') ? " = " + l.Split('=')[1].Trim().Replace("true", "True") : "")}\n\n")));
                    if (text.Length > 0) Settled(sb);
                    break;
                case 2:
                    sb.Manager.UseVersion(Sandbox.Key, "m.mod", $"1.{random.Next(3)}.0");
                    break;
                default:
                    var on = all.Where(_ => random.Next(3) > 0).ToArray();
                    if (!sb.Exists("b.cfg")) own = "first";
                    On(sb, on);
                    break;
            }
            On(sb, [.. sb.Manager.EnabledIds(Sandbox.Key)]);
            if (!sb.Exists("b.cfg")) { own = "first"; continue; }
            text = sb.Read("b.cfg");
            if (text.Contains("own = ")) Assert.Contains("own = " + own, text);
            else own = "first";
            var ids = sb.Manager.EnabledIds(Sandbox.Key);
            foreach (var (id, keys) in new[] { ("t.mod", new[] { "k0" }), ("u.mod", ["k2", "k3", "k4"]) })
                foreach (var key in keys) Assert.Equal(ids.Contains(id) ? 1 : 0, text.Split('\n').Count(l => l.Replace(" ", "") == key + "=MOD"));
            Assert.Equal(ids.Contains("u.mod") ? 1 : 0, text.Split('\n').Count(l => l.Trim() == "LineMOD"));
        }
        On(sb);
        Assert.DoesNotContain("MOD", sb.Exists("b.cfg") ? sb.Read("b.cfg") : "");
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_delta_made_from_the_players_file_is_applied_to_it_every_time()
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", Players);
        sb.AddMod("m.mod", "1.0.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", Mods)));
        var wanted = Players.Replace("3", "50");
        sb.AddMod("d.mod", "1.0.0", """[ { "op": "delta", "file": "{game}/b.cfg", "patch": "b.gdelta" } ]""", new() { ["b.gdelta"] = Delta.Create(Encoding.UTF8.GetBytes(Players), Encoding.UTF8.GetBytes(wanted)) });
        On(sb, "m.mod", "d.mod");
        Assert.Equal(wanted, sb.Read("b.cfg"));
        On(sb, "m.mod");
        Assert.Equal(Players, sb.Read("b.cfg"));
        On(sb, "m.mod", "d.mod");
        sb.Write("b.cfg", wanted.Replace("MYKEY", "EDITED"));
        Assert.False(sb.PlanFor("m.mod", "d.mod").CanApply);      // it isn't the file the delta was made from
        On(sb);
        Assert.Equal(wanted.Replace("MYKEY", "EDITED"), sb.Read("b.cfg"));      // what in it is the delta's, nothing says
    }

    [Fact]
    public void A_record_that_an_older_manager_left_halfway_gives_the_players_file_back()
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", Players);
        TwoMods(sb, "ini", oneMod: false);
        sb.Apply("m.mod", "a.tweak");
        // as 0.9.0 left it after the second Apply: the mod's whole file, with the value in it, on record as the mods' config
        sb.Write("b.cfg", With("ini", Mods));
        var file = sb.PathOf(".gdimm/state.json");
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        var entry = root["files"]![0]!.AsObject();
        (entry["config"], entry["deployed"], entry["ini"]) = (true, Hashing.Sha256File(sb.PathOf("b.cfg")), null);
        File.WriteAllText(file, root.ToJsonString());
        On(sb, "m.mod", "a.tweak");
        Assert.Equal(With("ini", Players), sb.Read("b.cfg"));
        On(sb);
        Assert.Equal(Players, sb.Read("b.cfg"));
    }

    [Fact]
    public void A_config_copy_that_has_no_part_still_cant_be_on_with_a_mod_that_brings_another_file_or_removes_it()
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", Players);
        sb.AddMod("m.mod", "1.0.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", Mods)));
        sb.AddMod("r.mod", "1.0.0", CopyAll, Sandbox.Files(("files/b.cfg", "other")));
        sb.AddMod("x.mod", "1.0.0", """[ { "op": "remove", "file": "{game}/b.cfg" } ]""");
        Assert.False(sb.PlanFor("m.mod", "r.mod").CanApply);
        Assert.False(sb.PlanFor("m.mod", "x.mod").CanApply);
    }

    // ---- 2: programs that write their settings file anew

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_value_that_the_program_writes_in_its_own_way_is_nothing_to_do(bool config)
    {
        using var sb = new Sandbox();
        const string stock = "## Settings\n\n[Main]\n\n## Who comes\n# Setting type: Toggle\nSpawn = Enabled\n\n[Other]\nx = 1\n";
        if (config) sb.AddMod("m.mod", "1.0.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", "[Main]\nOld=1\n")));
        sb.AddMod("a.mod", "1.0.0", Spawn);
        string[] ids = config ? ["a.mod", "m.mod"] : ["a.mod"];
        On(sb, ids);
        // the program fills its file in, with comments and blanks of its own
        var written = stock.Replace("Enabled", "Disabled");
        sb.Write("b.cfg", written);
        Settled(sb);
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        sb.Write("b.cfg", written.Replace("x = 1", "x = 2").Replace("Disabled", "\"disabled\""));
        Settled(sb);

        // the player changes it: it is put right where it stands
        sb.Write("b.cfg", written);
        On(sb, ids);
        sb.AddMod("z.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/b.cfg", "set": { "Other": { "y": "1" } } } ]""");
        On(sb, [.. ids, "z.mod"]);
        Assert.Equal(written + "y=1\n", sb.Read("b.cfg"));
        sb.Write("b.cfg", stock);
        On(sb, [.. ids, "z.mod"]);
        Assert.Equal(written + "y=1\n", sb.Read("b.cfg"));
        On(sb);
        Assert.Equal(stock, sb.Read("b.cfg"));
    }

    [Fact]
    public void Another_spelling_of_the_mods_own_value_is_still_written()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Spawn);
        On(sb, "a.mod");
        sb.AddMod("a.mod", "1.1.0", Spawn.Replace("Disabled", "DISABLED"));
        On(sb, "a.mod");
        Assert.Equal("[Main]\nSpawn=DISABLED\n", sb.Read("b.cfg"));
    }

    [Theory]
    [InlineData("[A]\n; how far\n  Range = 3 ; meters\n\nz=1\n", "[A]\n; how far\n  Range = 50 ; meters\n\nz=1\n")]
    [InlineData("[A]\n# how far\nRange\t=\t3\t# meters\n", "[A]\n# how far\nRange\t=\t50\n")]
    [InlineData("[A]\n# how far\nRange = a ; b\n", "[A]\n# how far\nRange = 50\n")]      // no comment in a file that uses #
    [InlineData("[A]\nRange = \"a ; b\" ; c\n", "[A]\nRange = 50 ; c\n")]
    [InlineData("[A]\nRange=http://x\n// y\n", "[A]\nRange=50\n// y\n")]
    [InlineData("[A]\nz=1\n\n[B]\n", "[A]\nz=1\nRange=50\n\n[B]\n")]
    [InlineData("[B]\nz=1\n", "[B]\nz=1\n\n[A]\nRange=50\n")]
    public void A_value_is_changed_where_it_stands_and_comes_back_byte_for_byte(string stock, string modded)
    {
        foreach (var value in new[] { "50", "", "x ; y # z" })
        {
            var original = Encoding.UTF8.GetBytes(stock);
            var changed = IniEditor.Apply(original, [("A", "Range", value)]);
            if (value == "50") Assert.Equal(modded, Encoding.UTF8.GetString(changed));
            var keys = IniEditor.Compare(original, changed, [("A", "Range")]);
            Assert.Equal(stock, Encoding.UTF8.GetString(IniEditor.TakeOut(changed, keys, original)));
        }
    }

    [Fact]
    public void An_empty_header_is_the_unnamed_section()
    {
        using var sb = new Sandbox();
        const string stock = "## Written by BepInEx\n\n[]\n\n## On or off\nActive = true\n\n[B]\nx = 1\n";
        sb.Write("b.cfg", stock);
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/b.cfg", "set": { "": { "Active": "false", "New": "1" } } }, { "op": "lines", "file": "{game}/b.cfg", "section": "", "add": ["Line = 2", "## Written by BepInEx"] } ]""");
        On(sb, "a.mod");
        Assert.Equal("## Written by BepInEx\n\n[]\n\n## On or off\nActive = false\nNew=1\nLine = 2\n\n[B]\nx = 1\n", sb.Read("b.cfg"));
        On(sb);
        Assert.Equal(stock, sb.Read("b.cfg"));

        // written before the first header, and moved under an empty one by the program
        sb.Write("b.cfg", "[B]\nx = 1\n");
        On(sb, "a.mod");
        Assert.StartsWith("Active=false\nNew=1\nLine = 2\n", sb.Read("b.cfg"));
        sb.Write("b.cfg", "## Written by BepInEx\n\n[]\n\nActive = false\n\nNew = 1\n\nLine = 2\n\n[B]\n\nx = 1\n");
        var turned = sb.Manager.Plan(sb.Game);      // the mod's two lines stand the other way round now: no file changes, the record learns the order
        Assert.Empty(turned.Changes);
        sb.Manager.Apply(turned);
        Settled(sb);
        On(sb);
        Assert.DoesNotContain("Active", sb.Read("b.cfg"));
        Assert.DoesNotContain("Line", sb.Read("b.cfg"));
        Assert.Contains("x = 1", sb.Read("b.cfg"));
    }

    [Fact]
    public void A_newer_versions_config_file_that_stays_out_is_named()
    {
        using var sb = new Sandbox();
        sb.AddMod("m.mod", "1.0.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", "[Main]\na=1\n")));
        On(sb, "m.mod");
        sb.Write("b.cfg", "## Settings\n[Main]\na = 1\n");      // the mod itself did that
        Settled(sb);
        sb.AddMod("m.mod", "2.0.0", $"[ {ConfigCopy} ]", Sandbox.Files(("files/b.cfg", "[Main]\na=1\nb=2\n")));
        var (code, said) = Cli(sb, "on", "Test Game", "m.mod");
        Assert.Equal(0, code);
        Assert.Contains("{game}/b.cfg was changed since a mod put it there (by you, or by the mod itself when it ran)", said);
        Assert.Contains("m.mod 2.0.0 brings for it was not put in", said);
        Settled(sb);
    }

    // ---- 3: applying and all off

    [Fact]
    public void A_file_where_another_has_a_folder_is_refused_before_anything_is_changed()
    {
        using var sb = new Sandbox();
        sb.AddMod("file.mod", "1.0.0", CopyAll, Sandbox.Files(("files/plugins/Thing", "file")));
        sb.AddMod("folder.mod", "1.0.0", CopyAll, Sandbox.Files(("files/plugins/Thing/x.dll", "x")));
        void Refused(string says, params string[] ids)
        {
            var before = sb.Snapshot();
            var plan = sb.PlanFor(ids);
            var problem = Assert.Single(plan.Blocking);
            Assert.Contains(says, problem.Message);
            Assert.Contains("plugins/thing", PlanReport.Problems(plan), StringComparison.OrdinalIgnoreCase);
            Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan));
            Assert.Equal(before, sb.Snapshot());
        }
        Refused("file.mod puts a file where folder.mod has a folder", "file.mod", "folder.mod");
        On(sb, "file.mod");
        Refused("file.mod puts a file where folder.mod has a folder", "file.mod", "folder.mod");
        // one after the other is fine, both ways
        On(sb, "folder.mod");
        Assert.Equal("x", sb.Read("plugins/Thing/x.dll"));
        On(sb, "file.mod");
        Assert.Equal("file", sb.Read("plugins/Thing"));
        On(sb);
        sb.Write("plugins/Thing/mine.txt", "mine");
        Refused("a folder of your own", "file.mod");
        Directory.Delete(sb.PathOf("plugins"), recursive: true);
        sb.Write("plugins/Thing", "mine");
        Refused("a file of your own", "folder.mod");
    }

    [Fact]
    public void A_file_of_the_players_that_gave_way_to_a_folder_comes_back()
    {
        using var sb = new Sandbox();
        sb.Write("thing", "mine");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "remove", "file": "{game}/thing" } ]""");
        sb.AddMod("b.mod", "1.0.0", CopyAll, Sandbox.Files(("files/thing/sub/x.dll", "x")));
        On(sb, "a.mod", "b.mod");
        On(sb);
        Assert.Equal("mine", sb.Read("thing"));
    }

    [Fact]
    public void A_refused_use_leaves_the_version_that_was_chosen()
    {
        using var sb = new Sandbox();
        sb.AddMod("lib.mod", "1.0.0", CopyAll, Sandbox.Files(("files/lib.dll", "1")));
        sb.AddMod("lib.mod", "2.0.0", CopyAll, Sandbox.Files(("files/lib.dll", "2")));
        sb.AddMod("needs.mod", "1.0.0", CopyAll, Sandbox.Files(("files/n.dll", "n")), """ "requires": [ { "id": "lib.mod", "version": ">=2.0.0" } ] """);
        On(sb, "lib.mod", "needs.mod");
        var (code, said) = Cli(sb, "use", "Test Game", "lib.mod", "1.0.0");
        Assert.Equal(2, code);
        Assert.Contains("The version in use stays 2.0.0", said);
        Assert.Contains("Get the newer version of lib.mod: >=2.0.0. You have 1.0.0.", said);
        Assert.DoesNotContain("ask whoever", said);
        Settled(sb);
        Cli(sb, "use", "Test Game", "lib.mod", "1.0.0", "--dry-run");
        Settled(sb);
        Assert.Equal("2.0.0", sb.Manager.ModsFor(Sandbox.Key).First(p => p.Manifest.Id == "lib.mod").Manifest.Version.ToString());
    }

    [Fact]
    public void Nothing_of_the_managers_stays_when_other_files_are_in_a_mods_folders_and_all_off_says_what_does()
    {
        using var sb = new Sandbox();
        sb.Write("mine.map", "the player's");
        sb.AddMod("a.mod", "1.0.0", $$"""[ { "op": "copy", "from": "files/BepInEx", "to": "{game}/BepInEx" }, { "op": "copy", "from": "files/mine.map", "to": "{game}/mine.map" }, {{ConfigCopy}} ]""",
            Sandbox.Files(("files/BepInEx/core/a.dll", "a"), ("files/mine.map", "the mod's"), ("files/b.cfg", Mods)));
        On(sb, "a.mod");
        sb.Write("BepInEx/LogOutput.log", "written by the program");
        sb.Write("mine.map", "the mod's, saved by the game");
        sb.Write("b.cfg", Mods + "more\n");
        var (code, said) = Cli(sb, "alloff", "Test Game");
        Assert.Equal(0, code);
        Assert.DoesNotContain("normal game", said);
        Assert.Contains("No mods are in Test Game now, but 3 things of theirs stay: b.cfg, mine.map, BepInEx/.", said);
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
        Assert.Equal("written by the program", sb.Read("BepInEx/LogOutput.log"));
        Assert.Equal(["b.cfg", "mine.map", "BepInEx/"], sb.Manager.LeftIn(sb.Game));
        // once they are gone, it is
        Directory.Delete(sb.PathOf("BepInEx"), recursive: true);
        File.Delete(sb.PathOf("b.cfg"));
        sb.Write("mine.map", "the player's");
        Assert.Empty(sb.Manager.LeftIn(sb.Game));
        Cli(sb, "on", "Test Game", "a.mod");
        Assert.Contains("Test Game is the normal game again.", Cli(sb, "alloff", "Test Game").Said);
    }

    [Fact]
    public void A_file_that_was_written_over_and_applied_over_still_counts_at_all_off()
    {
        using var sb = new Sandbox();
        sb.Write("a.map", "the player's");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.map", "the mod's")));
        On(sb, "a.mod");
        sb.Write("a.map", "saved by the game");
        On(sb, "a.mod");
        On(sb);
        Assert.Equal("saved by the game", sb.Read("a.map"));
        Assert.Equal(["a.map"], sb.Manager.LeftIn(sb.Game));
    }

    [Fact]
    public void After_install_is_said_once_for_each_version()
    {
        using var sb = new Sandbox();
        void Add(string id, string version) => sb.AddMod(id, version, CopyAll, Sandbox.Files(("files/" + id + ".dll", version)), $"\"after_install\": \"Press {id} {version}.\"");
        Add("a.mod", "1.0.0");
        Add("b.mod", "1.0.0");
        sb.Apply();
        var said = Cli(sb, "on", "Test Game", "a.mod", "b.mod").Said;
        Assert.Contains("a.mod: Press a.mod 1.0.0.", said);
        Assert.Contains("b.mod: Press b.mod 1.0.0.", said);
        Cli(sb, "alloff", "Test Game");
        Assert.DoesNotContain("Press", Cli(sb, "on", "Test Game", "a.mod", "b.mod").Said);
        Add("a.mod", "1.1.0");
        said = Cli(sb, "apply", "Test Game").Said;
        Assert.Contains("Press a.mod 1.1.0.", said);
        Assert.DoesNotContain("Press b.mod", said);
    }

    [Fact]
    public void A_restored_file_is_called_the_games_own_only_when_Steam_says_so()
    {
        using var sb = new Sandbox();
        sb.Write("a.map", "the player's");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.map", "the mod's")));
        On(sb, "a.mod");
        Assert.Equal("what was there before", Assert.Single(sb.PlanFor().Changes).Detail);

        using var box = new RevertTests.SteamBox(modFile: null);
        var folder = box.Box.ModFolder("s.mod", "1.0.0", CopyAll, Sandbox.Files(("files/Data/a.pak", "modded"), ("files/mine.map", "modded")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        Package.Pack(folder, Path.Combine(box.Box.Root, "s.gdimod"));
        box.Manager.Add(Path.Combine(box.Box.Root, "s.gdimod"));
        box.Write("mine.map", "the player's");
        box.Manager.SetEnabledIds("steam:4242", ["s.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        Assert.Equal([("{game}/Data/a.pak", "the game's own file"), ("{game}/mine.map", "what was there before")], box.Manager.Plan(box.Game, allOff: true).Changes.Select(c => (c.Path, c.Detail)).Order());
    }

    // ---- 4: the command line and small things

    [Fact]
    public void On_brings_what_a_mod_needs_and_off_takes_it_away_again()
    {
        using var sb = new Sandbox();
        sb.AddMod("lib.mod", "1.0.0", CopyAll, Sandbox.Files(("files/lib.dll", "l")));
        foreach (var id in new[] { "a.mod", "b.mod" })
            sb.AddMod(id, "1.0.0", CopyAll, Sandbox.Files(("files/" + id, id)), """ "requires": [ { "id": "lib.mod" } ] """);
        _ = sb.Game;
        string[] Enabled() => [.. sb.Manager.EnabledIds(Sandbox.Key)];
        var (code, said) = Cli(sb, "on", "Test Game", "a.mod");
        Assert.Equal(0, code);
        Assert.Contains("a.mod needs lib.mod, so that is switched on too.", said);
        Cli(sb, "on", "Test Game", "b.mod");

        (code, said) = Cli(sb, "off", "Test Game", "lib.mod");
        Assert.Equal(1, code);
        Assert.Contains("a.mod and b.mod are on and need what you switch off.", said);
        Assert.Contains("gdimm-cli off \"Test Game\" lib.mod --with-dependants", said);
        Assert.Equal(["a.mod", "b.mod", "lib.mod"], Enabled());

        Cli(sb, "off", "Test Game", "b.mod");
        Assert.Equal(["a.mod", "lib.mod"], Enabled());
        Cli(sb, "off", "Test Game", "a.mod", "--dry-run");
        Assert.Equal(["a.mod", "lib.mod"], Enabled());
        Assert.Contains("lib.mod was only on because another mod needed it", Cli(sb, "off", "Test Game", "a.mod").Said);
        Assert.Empty(Enabled());

        // put back with the window's Cancel it is still there for the other only
        Cli(sb, "on", "Test Game", "a.mod");
        Assert.Equal(["lib.mod"], sb.Manager.Disable(Sandbox.Key, "a.mod"));
        sb.Manager.BackToApplied(sb.Game);
        Assert.Equal(["lib.mod"], sb.Manager.Disable(Sandbox.Key, "a.mod"));

        // switched on by the player in between: then it is theirs
        Cli(sb, "on", "Test Game", "a.mod");
        Cli(sb, "on", "Test Game", "lib.mod");
        Cli(sb, "off", "Test Game", "a.mod");
        Assert.Equal(["lib.mod"], Enabled());
        Cli(sb, "on", "Test Game", "a.mod");
        Assert.Equal(0, Cli(sb, "off", "Test Game", "lib.mod", "--with-dependants").Code);
        Assert.Empty(Enabled());
    }

    [Fact]
    public void Commands_to_paste_have_a_games_name_in_quotes()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a", "a")), """ "settings": [ { "id": "power", "type": "key", "label": "Power key", "default": "F8" } ] """);
        _ = sb.Game;
        Assert.Contains("gdimm-cli apply \"Test Game\"", Cli(sb, "option", "Test Game", "a.mod", "power", "G").Said);
        Assert.Contains("gdimm-cli use \"Test Game\" a.mod VERSION", Cli(sb, "versions", "Test Game", "a.mod").Said);

        // and a key is shown as its name
        Cli(sb, "on", "Test Game", "a.mod");
        var status = Cli(sb, "status", "Test Game").Said;
        Assert.Contains("set to: Power key: G", status);
        Assert.Equal("71", Fingerprint.ParseReport(status)!.Mods.Single().Settings["power"]);      // a friend's manager reads it as before
        var friends = Path.Combine(sb.Root, "friend.txt");
        File.WriteAllText(friends, status.Replace("~ a.mod", "+ a.mod").Replace("power=71", "power=72"));
        Assert.Contains("Power key: H", string.Join("\n", Fingerprint.Compare([.. sb.State.Applied.Select(a => a with { Multiplayer = Multiplayer.Everyone })],
            Fingerprint.ParseReport(File.ReadAllText(friends))!, shown: m => sb.Manager.SettingsShown(Sandbox.Key, m))));
    }

    [Fact]
    public void A_mod_that_needs_a_newer_manager_says_to_update_it()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "a.gdimod");
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a", "a"))), file, json => { json["min_manager"] = "99.0.0"; return true; });
        sb.Manager.Add(file);
        var text = PlanReport.Problems(sb.PlanFor("a.mod"));
        Assert.Contains($"What helps: Update GDIMM: this is {ManagerInfo.Version}, and a.mod needs 99.0.0 or newer.", text);
        Assert.DoesNotContain("ask whoever", text);
    }

    [Fact]
    public void A_patch_that_doesnt_fit_says_whose_doing_it_is()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("x.bin", [1, 2, 3, 4, 5, 6, 7, 8]);
        static string Patch(int offset, string old, string now) => $$"""[ { "op": "patch", "file": "{game}/x.bin", "bytes": [ { "offset": {{offset}}, "old": "{{old}}", "new": "{{now}}" } ] } ]""";
        sb.AddMod("a.mod", "1.0.0", Patch(1, "0203", "aaaa"));
        sb.AddMod("b.mod", "1.0.0", Patch(6, "07", "bb"));
        sb.AddMod("c.mod", "1.0.0", Patch(2, "03", "cc"));
        sb.AddMod("d.mod", "1.0.0", Patch(4, "99", "dd"));
        var clash = PlanReport.Problems(sb.PlanFor("a.mod", "b.mod", "c.mod"));
        Assert.Contains("c.mod and a.mod can't both change the same files", clash);
        Assert.Contains("a.mod has changed the same bytes", clash);
        Assert.DoesNotContain("version of the game", clash);
        var version = PlanReport.Problems(sb.PlanFor("a.mod", "b.mod", "d.mod"));
        Assert.Contains("this isn't the version of the game the mod was made for", version);
        Assert.DoesNotContain("can't both", version);
        Assert.DoesNotContain("another mod", version);
    }

    [Fact]
    public void Inspect_says_that_a_copy_is_executable()
    {
        using var sb = new Sandbox();
        var dir = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}", "executable": true } ]""", Sandbox.Files(("files/run.sh", "x")), "\"after_install\": \"Press F8.\"");
        var said = Cli(sb, "inspect", dir).Said;
        Assert.Contains("(1 file(s), executable)", said);
        Assert.Contains("Press F8.", said);
    }

    [Theory]
    [InlineData("a.ini", "z.rem")]
    [InlineData("z.ini", "a.rem")]
    public void A_value_in_a_file_that_another_mod_removes_is_refused(string ini, string remove)
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", Players);
        sb.AddMod(ini, "1.0.0", Spawn);
        sb.AddMod(remove, "1.0.0", """[ { "op": "remove", "file": "{game}/b.cfg" } ]""");
        var problem = Assert.Single(sb.PlanFor(ini, remove).Blocking);
        Assert.Contains($"{remove} removes files that {ini} changes", problem.Message);
    }
}
