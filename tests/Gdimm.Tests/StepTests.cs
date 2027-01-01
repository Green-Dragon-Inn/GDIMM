using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Lines in a text file, what a copy or remove expects, one delta for each version of the game, new folders' spelling, and drives without permissions.</summary>
public class StepTests
{
    static string Lines(string add, string more = "") => $$"""[ { "op": "lines", "file": "{game}/plugins.txt", "add": [{{add}}]{{more}} } ]""";
    const string InPaths = """, "section": "Core.System" """;

    static string Refused(Action act) => Assert.Throws<GdimmException>(act).Message;

    // ---- lines

    [Theory]
    [InlineData("Game.esm\r\nPatch.esp\r\n", "\r\n", "\r\n")]
    [InlineData("Game.esm\nPatch.esp", "\n", "")]
    [InlineData("Game.esm\nPatch.esp\n", "\n", "\n")]
    public void Two_mods_put_their_lines_into_one_list_and_all_off_gives_it_back_as_it_was(string stock, string newLine, string end)
    {
        using var sb = new Sandbox();
        sb.Write("plugins.txt", stock);
        // the ids sort the other way round than the lines: what decides is what one can see in the file
        sb.AddMod("a.mod", "1.0.0", Lines("\"Zebra.esp\", \"Alpha.esp\""));
        sb.AddMod("b.mod", "1.0.0", Lines("\"Bear.esp\", \" patch.ESP \""));      // the second one is there already
        sb.Apply("a.mod", "b.mod");
        var both = string.Join(newLine, "Game.esm", "Patch.esp", "Bear.esp", "Zebra.esp", "Alpha.esp") + end;
        Assert.Equal(both, sb.Read("plugins.txt"));
        Assert.Equal(["Bear.esp", "Zebra.esp", "Alpha.esp"], sb.State.Files["game:plugins.txt"].AddedLines!.Select(l => l.Line));

        sb.Apply("a.mod");
        Assert.Equal(string.Join(newLine, "Game.esm", "Patch.esp", "Zebra.esp", "Alpha.esp") + end, sb.Read("plugins.txt"));
        sb.Apply("a.mod", "b.mod");      // one after the other or both at once: the same file
        Assert.Equal(both, sb.Read("plugins.txt"));
        sb.Apply();
        Assert.Equal(stock, sb.Read("plugins.txt"));
        Assert.False(sb.Exists(".gdimm"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_needed_mods_lines_come_first_and_one_line_from_two_mods_is_there_once()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.patch", "1.0.0", Lines("\"A patch.esp\", \"Shared.esm\""), extra: """ "requires": ["m.between"] """);
        sb.AddMod("m.between", "1.0.0", """[ { "op": "copy", "from": "x.txt", "to": "{game}/x.txt" } ]""", Sandbox.Files(("x.txt", "x")), """ "requires": ["z.base"] """);
        sb.AddMod("z.base", "1.0.0", Lines("\"Z base.esm\", \"shared.esm\""));
        sb.Apply("a.patch", "m.between", "z.base");
        Assert.Equal("Z base.esm\nshared.esm\nA patch.esp\n", sb.Read("plugins.txt"));
        sb.Apply();
        Assert.False(sb.Exists("plugins.txt"));      // the mods had made it
    }

    [Fact]
    public void A_local_mod_never_moves_the_lines_of_a_mod_that_everyone_needs()
    {
        using var sb = new Sandbox();
        sb.AddMod("e.mod", "1.0.0", Lines("\"M.esp\", \"B.esp\""), extra: """ "multiplayer": "everyone" """);
        sb.AddMod("l.same", "1.0.0", Lines("\"B.esp\""));
        sb.AddMod("l.more", "1.0.0", Lines("\"A.esp\""));
        sb.Apply("e.mod");
        var code = Fingerprint.Of(sb.State.Applied);
        sb.Apply("e.mod", "l.same");
        Assert.Equal("M.esp\nB.esp\n", sb.Read("plugins.txt"));
        Assert.Equal(code, Fingerprint.Of(sb.State.Applied));
        sb.Apply("e.mod", "l.more");
        Assert.Equal("M.esp\nB.esp\nA.esp\n", sb.Read("plugins.txt"));
        Assert.NotEqual(code, Fingerprint.Of(sb.State.Applied));
    }

    [Fact]
    public void Lines_go_into_a_section_beside_keys_of_the_same_name_and_a_missing_section_is_made()
    {
        const string stock = "[Core.System]\r\nPaths=../Content\r\nPaths=../Engine\r\n\r\n[Url]\r\nPort=7777\r\n";
        using var sb = new Sandbox();
        sb.Write("plugins.txt", stock);
        sb.AddMod("a.mod", "1.0.0", Lines("\"Paths=../Mods/{setting.dir}\", \"paths=../engine\", \"{setting.extra}\"", InPaths), extra: """
            "settings": [ { "id": "dir", "label": "Dir", "type": "text", "default": "A" }, { "id": "extra", "label": "Extra", "type": "text", "default": "" } ]
            """);
        sb.AddMod("b.mod", "1.0.0", Lines("\"Port=1\"", """, "section": "New" """));
        sb.AddMod("c.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/plugins.txt", "set": { "Url": { "Port": "8888" }, "New": { "Key": "1" } } } ]""");
        sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Equal("[Core.System]\r\nPaths=../Content\r\nPaths=../Engine\r\nPaths=../Mods/A\r\n\r\n[Url]\r\nPort=8888\r\n\r\n[New]\r\nKey=1\r\nPort=1\r\n", sb.Read("plugins.txt"));

        // the game saves a value of its own: only what the mods brought goes
        sb.Write("plugins.txt", sb.Read("plugins.txt").Replace("[Url]", "[Url]\r\nHost=x"));
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "dir", "B");
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("[Core.System]\r\nPaths=../Content\r\nPaths=../Engine\r\nPaths=../Mods/B\r\n\r\n[Url]\r\nHost=x\r\nPort=7777\r\n\r\n[New]\r\nPort=1\r\n", sb.Read("plugins.txt"));
        sb.Write("plugins.txt", sb.Read("plugins.txt").Replace("Host=x", "Host=y"));
        sb.Apply();
        Assert.Equal(stock.Replace("[Url]", "[Url]\r\nHost=y"), sb.Read("plugins.txt"));
    }

    [Fact]
    public void A_value_that_a_line_repeats_still_gets_its_old_value_back()
    {
        using var sb = new Sandbox();
        sb.Write("plugins.txt", "[Core.System]\nPaths=a\n");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/plugins.txt", "set": { "Core.System": { "Paths": "x" } } } ]""");
        sb.AddMod("b.mod", "1.0.0", Lines("\"Paths=x\"", InPaths));
        sb.Apply("a.mod", "b.mod");
        sb.Write("plugins.txt", "[Core.System]\nPaths=x\nMore=1\n");
        sb.Apply();
        Assert.Equal("[Core.System]\nPaths=a\nMore=1\n", sb.Read("plugins.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_the_game_and_the_player_did_to_the_list_stays(bool applyBetween)
    {
        using var sb = new Sandbox();
        sb.Write("plugins.txt", "Game.esm\nOld.esp\n");
        sb.AddMod("a.mod", "1.0.0", Lines("\"A.esp\""));
        sb.AddMod("b.mod", "1.0.0", Lines("\"B.esp\""));
        sb.AddMod("c.mod", "1.0.0", Lines("\"C.esp\""));
        sb.Apply("a.mod", "b.mod");
        sb.Write("plugins.txt", "B.esp\nGame.esm\na.ESP\nPlayers.esp\n");      // moved, one taken out, one added
        if (applyBetween)
        {
            var plan = sb.PlanFor("a.mod", "b.mod");
            Assert.Empty(plan.Changes);      // every line is there: only the record learns the new order, which counts in the codes
            sb.Apply("a.mod", "b.mod");
            Assert.Equal("B.esp\nGame.esm\na.ESP\nPlayers.esp\n", sb.Read("plugins.txt"));      // the player's order, not ours
            sb.Restart();
            sb.Apply("b.mod", "c.mod");
            Assert.Equal("B.esp\nGame.esm\nPlayers.esp\nC.esp\n", sb.Read("plugins.txt"));
        }
        sb.Apply();
        Assert.Equal("Game.esm\nPlayers.esp\n", sb.Read("plugins.txt"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_line_that_was_taken_out_comes_back_while_the_mod_is_on_and_stays_out_after_all_off()
    {
        using var sb = new Sandbox();
        sb.Write("plugins.txt", "Game.esm\n");
        sb.AddMod("a.mod", "1.0.0", Lines("\"A.esp\""));
        sb.Apply("a.mod");
        sb.Write("plugins.txt", "Game.esm\nNew.esp\n");
        sb.Apply("a.mod");
        Assert.Equal("Game.esm\nNew.esp\nA.esp\n", sb.Read("plugins.txt"));
        sb.Write("plugins.txt", "Game.esm\n");
        sb.Apply();
        Assert.Equal("Game.esm\n", sb.Read("plugins.txt"));
    }

    [Fact]
    public void A_list_that_the_mods_made_goes_unless_something_else_is_in_it()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Lines("\"A.esp\", \"B.esp\""));
        sb.Apply("a.mod");
        Assert.Equal("A.esp\nB.esp\n", sb.Read("plugins.txt"));
        sb.WriteBytes("plugins.txt", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("B.esp\r\nA.esp\r\n\r\n")]);      // written by the game in its own way
        sb.Apply("a.mod");
        Assert.StartsWith("B.esp\r\nA.esp", sb.Read("plugins.txt"));
        sb.Apply();
        Assert.False(sb.Exists("plugins.txt"));

        sb.Apply("a.mod");
        sb.Write("plugins.txt", "A.esp\nMine.esp\nB.esp\n");
        sb.Apply();
        Assert.Equal("Mine.esp\n", sb.Read("plugins.txt"));
    }

    [Fact]
    public void Create_false_wants_the_file_to_be_there_and_a_mod_that_brings_it_will_do()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Lines("\"A.esp\"", """, "create": false"""));
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "plugins.txt", "to": "{game}/plugins.txt" } ]""", Sandbox.Files(("plugins.txt", "B.esp\n")));
        sb.AddMod("c.mod", "1.0.0", """[ { "op": "remove", "file": "{game}/plugins.txt" } ]""");
        var plan = sb.PlanFor("a.mod");
        Assert.Contains("that the game doesn't have", Assert.Single(plan.Blocking).Message);
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("B.esp\nA.esp\n", sb.Read("plugins.txt"));
        plan = sb.PlanFor("a.mod", "c.mod");
        Assert.Equal("c.mod removes files that a.mod changes", Assert.Single(plan.Blocking).Message);
        sb.Apply();
        Assert.False(sb.Exists("plugins.txt"));
    }

    [Fact]
    public void Letters_are_written_as_the_file_has_them()
    {
        var utf16 = new UnicodeEncoding(false, true);
        byte[] U16(string s) => [.. utf16.GetPreamble(), .. utf16.GetBytes(s)];
        (string?, string)[] add = [(null, "Zoë.esp")];
        Assert.Equal(U16("a\r\nZoë.esp\r\n"), IniEditor.AddLines(U16("a\r\n"), add));
        Assert.Equal(Encoding.Latin1.GetBytes("é\nZoë.esp\n"), IniEditor.AddLines(Encoding.Latin1.GetBytes("é\n"), add));
        Assert.Equal(Encoding.UTF8.GetBytes("a\nZoë.esp\n"), IniEditor.AddLines("a\n"u8.ToArray(), add));
        Assert.Contains("can't hold", Refused(() => IniEditor.AddLines(Encoding.Latin1.GetBytes("é\n"), [(null, "Мод.esp")])));
    }

    [Fact]
    public void Whatever_is_put_in_comes_out_again_byte_for_byte()
    {
        var random = new Random(7);
        string[] stock = ["a", "b=1", "", "[S]", "p=1", "p=2", "[T]", "é"], sections = ["S", "T", "New", "Other", ""];
        for (var round = 0; round < 3000; round++)
        {
            var newLine = random.Next(2) == 0 ? "\n" : "\r\n";
            var text = string.Join(newLine, Enumerable.Range(0, random.Next(8)).Select(_ => stock[random.Next(stock.Length)])) + (random.Next(2) == 0 ? newLine : "");
            if (text.EndsWith(newLine + newLine) || text == newLine) continue;      // an empty line at the very end can go with a section that was made after it
            var original = (random.Next(2) == 0 ? Encoding.UTF8 : Encoding.Latin1).GetBytes(text);
            var set = Enumerable.Range(0, random.Next(3)).Select(_ => (sections[random.Next(5)], "pqb"[random.Next(3)].ToString(), random.Next(3).ToString())).ToList();
            var add = Enumerable.Range(0, random.Next(4)).Select(_ => (Section: random.Next(3) == 0 ? null : sections[random.Next(5)], "pq"[random.Next(2)] + "=" + random.Next(4))).OrderBy(a => a.Section is null ? 0 : 1).ToList();
            var ini = set.Count == 0 ? original : IniEditor.Apply(original, set);
            var modded = IniEditor.AddLines(ini, add);
            var keys = IniEditor.Compare(original, modded, set.Select(s => (s.Item1, s.Item2)));
            var lines = IniEditor.Missing(ini, add);
            var shown = $"{Convert.ToHexString(original)} {text} | {string.Join(" ", set)} | {string.Join(" ", add)}";
            Assert.True(IniEditor.TakeOut(modded, keys, original, lines).SequenceEqual(original), shown);
            Assert.Equal(modded, IniEditor.AddLines(modded, add));
        }
    }

    [Fact]
    public void A_list_that_is_shuffled_again_and_again_always_settles()
    {
        var random = new Random(3);
        using var sb = new Sandbox();
        sb.Write("plugins.txt", "one\ntwo\n[S]\nk=1\n");
        sb.AddMod("a.mod", "1.0.0", Lines("\"a1\", \"a2\""));
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/plugins.txt", "set": { "S": { "k": "2", "n": "3" }, "New": { "x": "1" } } } ]""");
        sb.AddMod("c.mod", "1.0.0", Lines("\"c1\"", """, "section": "S" """));
        sb.AddMod("d.mod", "1.0.0", Lines("\"d1\"", """, "section": "New" """));
        string[] ids = ["a.mod", "b.mod", "c.mod", "d.mod"];
        for (var round = 0; round < 60; round++)
        {
            sb.Apply([.. ids.Where(_ => random.Next(3) > 0)]);      // checks that nothing is left to do
            var lines = sb.Read("plugins.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (random.Next(2) == 0) lines = [.. lines.OrderBy(_ => random.Next())];
            if (random.Next(4) == 0) lines.RemoveAt(random.Next(lines.Count));
            if (lines.Count == 0 || random.Next(4) == 0) lines.Add("own" + round);
            sb.Write("plugins.txt", string.Join('\n', lines) + "\n");
        }
        sb.Apply();
        Assert.DoesNotMatch("(?m)^(a1|a2)$", sb.Read("plugins.txt"));      // the others can have been shuffled out of their section: those are not known any more
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void Mistakes_in_a_lines_step_are_said()
    {
        using var sb = new Sandbox();
        string Said(string step) => Refused(() => sb.AddMod("a.mod", "1.0.0", step));
        Assert.Contains("add: is missing", Said(Lines("")));
        Assert.Contains("one line with something in it", Said(Lines("\" \"")));
        Assert.Contains("no setting 'nope'", Said(Lines("\"{setting.nope}\"")));
        Assert.Contains("without brackets", Said(Lines("\"a\"", """, "section": "[S]" """)));
        Assert.Contains("begin another section", Said(Lines("\"[T]\"", InPaths)));
        Assert.Contains("must be true or false", Said(Lines("\"a\"", """, "create": "no" """)));
        Assert.Contains("Did you mean 'section'?", Said(Lines("\"a\"", """, "sektion": "S" """)));
        // what an older manager says about a step it doesn't know
        Assert.Contains("'linez' is not a step this manager knows", Said("""[ { "op": "linez" } ]"""));
    }

    // ---- expect on copy and remove

    [Fact]
    public void A_copy_and_a_remove_can_say_which_file_of_the_game_they_are_for()
    {
        string v1 = Hashing.Sha256Text("v1"), v2 = Hashing.Sha256Text("v2");
        using var sb = new Sandbox();
        sb.Write("a.dll", "v1");
        sb.Write("intro.bik", "v1");
        string Steps(string expect) => $$"""
            [ { "op": "copy", "from": "files/a.dll", "to": "{game}/a.dll", "expect": {{expect}} }, { "op": "remove", "file": "{game}/intro.bik", "expect": {{expect}} } ]
            """;
        var files = Sandbox.Files(("files/a.dll", "modded"));
        sb.AddMod("a.mod", "1.0.0", Steps($"[\"{v1.ToUpperInvariant()}\"]"), files);
        sb.Apply("a.mod");
        Assert.Equal("modded", sb.Read("a.dll"));
        Assert.False(sb.Exists("intro.bik"));

        // the game is updated: the old files don't go over the new ones
        sb.Write("a.dll", "v2");
        sb.Write("intro.bik", "v2");
        var problem = Assert.Single(sb.PlanFor("a.mod").Blocking);
        Assert.Equal(ProblemKind.GameFiles, problem.Kind);
        Assert.Contains("made for a different version of these files", problem.Message);
        Assert.Equal(["{game}/a.dll", "{game}/intro.bik"], problem.Files!);
        sb.AddMod("a.mod", "1.0.1", Steps($"[\"{v1}\", \"{v2}\"]"), files);
        sb.Apply("a.mod");
        sb.Apply();
        Assert.Equal("v2", sb.Read("a.dll"));
        Assert.Equal("v2", sb.Read("intro.bik"));

        // a file the game doesn't have
        File.Delete(sb.PathOf("a.dll"));
        File.Delete(sb.PathOf("intro.bik"));
        Assert.Equal(2, Assert.Single(sb.PlanFor("a.mod").Blocking).Files!.Count);
        sb.AddMod("a.mod", "1.0.2", Steps($"[\"{v2}\", \"absent\"]"), files);
        sb.Apply("a.mod");
        Assert.Equal("modded", sb.Read("a.dll"));
        sb.Apply();
        Assert.False(sb.Exists("a.dll"));
    }

    [Fact]
    public void Expect_is_about_one_file()
    {
        using var sb = new Sandbox();
        string Said(string more, params (string, string)[] files) =>
            Refused(() => sb.AddMod("a.mod", "1.0.0", $$"""[ { "op": "copy", "from": "files", "to": "{game}", {{more}} } ]""", Sandbox.Files(files)));
        Assert.Contains("copies 2 files", Said(""" "expect": ["absent"] """, ("files/a", "a"), ("files/b", "b")));
        Assert.Contains("or \"absent\"", Said(""" "expect": ["1234"] """, ("files/a", "a")));
        Assert.Contains("doesn't go with", Said(""" "expect": ["absent"], "mode": "config" """, ("files/a", "a")));
        Assert.DoesNotContain("absent", Refused(() => sb.AddMod("p.mod", "1.0.0", """[ { "op": "patch", "file": "{game}/a", "expect": ["absent"], "bytes": [ { "offset": 0, "old": "41", "new": "42" } ] } ]""")).Replace("'absent'", ""));
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}", "expect": "absent" } ]""", Sandbox.Files(("files/a", "a")));
        sb.Apply("a.mod");
    }

    // ---- one mod, several versions of the game

    [Fact]
    public void Of_several_deltas_the_one_for_this_version_of_the_game_is_used()
    {
        byte[] Version(string v) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("the game's program ", 50)) + v);
        const string step = """[ { "op": "delta", "file": "{game}/run.exe", "patch": ["p/1.gdelta", "p/2.gdelta"] } ]""";
        using var sb = new Sandbox();
        var patches = new Dictionary<string, byte[]> { ["p/1.gdelta"] = Delta.Create(Version("1"), Version("1, modded")), ["p/2.gdelta"] = Delta.Create(Version("2"), Version("2, modded")) };
        sb.AddMod("a.mod", "1.0.0", step, patches);
        foreach (var v in new[] { "1", "2" })
        {
            sb.WriteBytes("run.exe", Version(v));
            sb.Apply("a.mod");
            Assert.EndsWith(v + ", modded", sb.Read("run.exe"));
            sb.Apply();
            Assert.Equal(Version(v), File.ReadAllBytes(sb.PathOf("run.exe")));
        }
        sb.WriteBytes("run.exe", Version("3"));
        Assert.Contains("made for a different version of these files", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);

        Assert.Contains("names 'p/2.gdelta', which is not in the package", Refused(() => sb.AddMod("b.mod", "1.0.0", step, new() { ["p/1.gdelta"] = patches["p/1.gdelta"] })));
        Assert.Contains("'p/2.gdelta' is not a GDIMM delta", Refused(() => sb.AddMod("b.mod", "1.0.0", step, new() { ["p/1.gdelta"] = patches["p/1.gdelta"], ["p/2.gdelta"] = [1, 2] })));
        Assert.Contains("the same version of the game's file as 'p/1.gdelta'", Refused(() => sb.AddMod("b.mod", "1.0.0", step, new() { ["p/1.gdelta"] = patches["p/1.gdelta"], ["p/2.gdelta"] = patches["p/1.gdelta"] })));
        Assert.Contains("is empty", Refused(() => sb.AddMod("b.mod", "1.0.0", """[ { "op": "delta", "file": "{game}/run.exe", "patch": [] } ]""")));
    }

    // ---- one spelling for a new folder

    [Fact]
    public void A_new_folder_has_one_spelling()
    {
        if (OperatingSystem.IsWindows()) return;      // there it is one folder anyway
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "a.txt", "to": "{game}/Mods/Sub/a.txt" }, { "op": "copy", "from": "a.txt", "to": "{game}/mods/b.txt" } ]""", Sandbox.Files(("a.txt", "a")));
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "a.txt", "to": "{game}/MODS/sub/c.txt" } ]""", Sandbox.Files(("a.txt", "a")));
        sb.Apply("a.mod", "b.mod");
        var folder = Path.GetFileName(Assert.Single(Directory.GetDirectories(sb.GameDir), d => !d.EndsWith(".gdimm")));
        var sub = Path.GetFileName(Assert.Single(Directory.GetDirectories(sb.PathOf(folder))));
        Assert.Equal(new HashSet<string> { $"{folder}/b.txt", $"{folder}/{sub}/a.txt", $"{folder}/{sub}/c.txt" }, sb.State.Files.Values.Select(f => f.Rel).ToHashSet());
        Assert.All(sb.State.Files.Values, f => Assert.True(sb.Exists(f.Rel)));
        sb.Apply();
        Assert.False(Directory.Exists(sb.PathOf(folder)));

        // a folder that exists is matched as before
        Directory.CreateDirectory(sb.PathOf("mOdS"));
        sb.Apply("a.mod", "b.mod");
        Assert.True(sb.Exists("mOdS/b.txt"));
        sb.Apply();
    }

    // ---- a drive that can't store permissions

    [Fact]
    public void On_a_drive_without_permissions_a_program_is_tried_once()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "run.sh", "to": "{game}/run.sh", "executable": true } ]""", Sandbox.Files(("run.sh", "#!/bin/sh")));
        var tried = 0;
        AtomicFile.ChangeMode = (_, _) => tried++;      // what an NTFS drive with a fixed mask does: no error, and no change
        try
        {
            sb.Apply("a.mod");      // checks that nothing is left to do
            Assert.Equal(1, tried);
            Assert.True(sb.State.Files["game:run.sh"].CantRun);
            sb.Restart();
            Assert.True(sb.PlanFor("a.mod").NothingToDo);
        }
        finally
        {
            AtomicFile.ChangeMode = AtomicFile.RealChangeMode;
        }
        // written anew on a drive that can: it is asked for again, and noticed when it is lost
        sb.Apply();
        sb.Apply("a.mod");
        Assert.True(File.GetUnixFileMode(sb.PathOf("run.sh")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(sb.State.Files["game:run.sh"].CantRun);
        File.SetUnixFileMode(sb.PathOf("run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.False(sb.PlanFor("a.mod").NothingToDo);
    }

    // ---- records from before

    [Fact]
    public void A_record_without_the_new_fields_is_read_as_before()
    {
        using var sb = new Sandbox();
        sb.Write("plugins.txt", "[S]\nk=1\n");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/plugins.txt", "set": { "S": { "k": "2" } } }, { "op": "copy", "from": "x.txt", "to": "{game}/x.txt" } ]""", Sandbox.Files(("x.txt", "x")));
        sb.AddMod("b.mod", "1.0.0", Lines("\"l=1\"", """, "section": "S" """));
        sb.Apply("a.mod");
        var file = sb.PathOf(".gdimm/state.json");
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var entry in root["files"]!.AsArray())
            foreach (var key in new[] { "lines", "arranged", "cant_run" }) Assert.True(entry!.AsObject().Remove(key));
        File.WriteAllText(file, root.ToJsonString());
        sb.Restart();
        Assert.True(sb.PlanFor("a.mod").NothingToDo);

        sb.Write("plugins.txt", "[S]\nk=2\nown=1\n");
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("[S]\nk=2\nown=1\nl=1\n", sb.Read("plugins.txt"));
        sb.Apply();
        Assert.Equal("[S]\nk=1\nown=1\n", sb.Read("plugins.txt"));
    }
}
