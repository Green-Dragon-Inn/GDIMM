using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the second review of 0.9.5 found: records that were planted, changed files with a number in their name, what goes along, names in zips, lists of containers. Everything planted here is inert.</summary>
public class Review095bTests
{
    /// <summary>A game made for Linux, with {config} and {data} in folders that stand for the player's own.</summary>
    sealed class Player : IDisposable
    {
        public Sandbox Box { get; } = new();

        public Player()
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", At(""));
            AddMod("a.plain", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", ("files/plain.txt", "plain"));
            _ = Box.Game;
        }

        public string At(string rel) => Path.Combine(Box.Root, "own", rel.Replace('/', Path.DirectorySeparatorChar));
        public void Write(string rel, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(rel))!);
            File.WriteAllText(At(rel), text);
        }
        public string Read(string rel) => File.ReadAllText(At(rel));
        public string[] Files() => !Directory.Exists(At("")) ? [] : [.. Directory.GetFiles(At(""), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(At(""), f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

        public void AddMod(string id, string install, params (string, string)[] files)
        {
            var folder = Box.ModFolder(id, "1.0.0", install, Sandbox.Files(files));
            File.WriteAllText(Path.Combine(folder, "mod.json"), File.ReadAllText(Path.Combine(folder, "mod.json")).Replace("\"game.exe\"", "\"bin/game\""));
            Package.Pack(folder, Path.Combine(Box.Root, id + ".gdimod"));
            Box.Manager.Add(Path.Combine(Box.Root, id + ".gdimod"));
        }

        /// <summary>A mod with a file of its own in the game, one in {data}, and one there that replaces the player's. It is put in.</summary>
        public void Play()
        {
            Write("data/Game/own.txt", "the player's");
            AddMod("a.maps", """[ { "op": "copy", "from": "files/maps", "to": "{data}/Game" }, { "op": "copy", "from": "files/in.txt", "to": "{game}/in.txt" } ]""",
                ("files/maps/a.map", "a map"), ("files/maps/own.txt", "the mod's"), ("files/in.txt", "in the game"));
            Box.Apply("a.maps");
        }

        public JsonObject Json(string file) => JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        public void Change(string file, Action<JsonObject> change)
        {
            var json = Json(file);
            change(json);
            File.WriteAllText(file, json.ToJsonString());
        }
        public string Record => Box.PathOf(".gdimm/state.json");
        public string Config => Path.Combine(Box.Manager.Home, "config.json");
        public string? MarkInRecord => Json(Record)["written_by"]?.ToString();
        public bool Asked => Box.Manager.RecordToDecide(Box.Game) is not null;

        /// <summary>As a manager from before 0.9.5 left the record and its home.</summary>
        public void MakeOld(bool home = true)
        {
            Change(Record, r => { r.Remove("written_by"); r.Remove("roots"); });
            if (!home) return;
            Change(Config, c => c.Remove("records_marked"));
            File.Delete(Path.Combine(Box.Manager.Home, "record.key"));
        }

        /// <summary>A .gdimm folder with one file on record that is to be put back.</summary>
        public void Plant(string root, string rel, string original, bool marked, string deployed = "", int? mode = null)
        {
            var sha = Hashing.Sha256(Encoding.UTF8.GetBytes(original));
            Box.Write(".gdimm/originals/" + sha, original);
            Box.Write(".gdimm/state.json", new JsonObject
            {
                ["format"] = 1, ["applied"] = new JsonArray(), ["dll_overrides"] = new JsonArray(), ["created_dirs"] = new JsonArray(),
                ["files"] = new JsonArray(new JsonObject
                {
                    ["root"] = root, ["rel"] = rel, ["original"] = new JsonObject { ["sha256"] = sha, ["size"] = original.Length, ["mode"] = mode },
                    ["deployed"] = deployed.Length == 0 ? "" : Hashing.Sha256(Encoding.UTF8.GetBytes(deployed)), ["size"] = deployed.Length, ["owners"] = new JsonArray("some.mod"),
                }),
            }.ToJsonString());
            if (marked) Box.MarkRecord();
        }

        public Plan AllOff()
        {
            var plan = Box.PlanFor();
            Assert.True(plan.CanApply, PlanReport.Problems(plan));
            Box.Manager.Apply(plan);
            Assert.True(Box.Manager.Plan(Box.Game).NothingToDo);
            return plan;
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }
    }

    // ---- 1: a record that somebody planted

    [Theory]
    [InlineData("config", "autostart/evil3.desktop")]
    [InlineData("data", "bin/run.sh")]
    [InlineData("data", "Other/settings.ini")]
    [InlineData("game", "link/evil2.desktop")]
    public void A_planted_record_writes_nothing_outside_the_game(string root, string rel)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var on in new[] { false, true })
        {
            using var it = new Player();
            it.Write("data/Other/settings.ini", "known");
            Directory.CreateDirectory(it.At("config"));
            Directory.CreateDirectory(it.At("elsewhere"));
            if (root == "game") Directory.CreateSymbolicLink(it.Box.PathOf("link"), it.At("elsewhere"));
            it.Plant(root, rel, "planted", false, rel.EndsWith("ini") ? "known" : "", mode: 0b111_101_101);
            Assert.Equal(ProblemKind.Record, Assert.Single(it.Box.PlanFor(on ? ["a.plain"] : []).Blocking).Kind);
            Assert.EndsWith("/" + rel, Assert.Single(it.Box.Manager.RecordToDecide(it.Box.Game)!.Outside).Shown);
            var away = it.Box.Manager.PutRecordAway(it.Box.Game);
            it.Box.Apply(on ? ["a.plain"] : []);
            Assert.Equal(["data/Other/settings.ini"], it.Files());
            Assert.Equal("known", it.Read("data/Other/settings.ini"));
            Assert.Equal("planted", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(away, "originals")))));
            Assert.Equal(on, it.Box.Exists(".gdimm/state.json"));
        }
    }

    [Theory]
    [InlineData("config", "autostart/evil3.desktop", "inert", "the system starts what is in there by itself")]
    [InlineData("config", "autostart/plain.txt", "inert", "the system starts what is in there by itself")]
    [InlineData("data", "bin/run.sh", "inert", "it is a .sh file")]
    [InlineData("data", "bin/run.txt", "#!/bin/sh", "it is a script")]
    [InlineData("game", "link/evil2.txt", "inert", "the system starts what is in there by itself")]
    public void With_the_right_mark_what_is_put_back_obeys_the_rules_too(string root, string rel, string text, string why)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var there in new[] { "", "the mod's", "changed" })
        {
            using var it = new Player();
            Directory.CreateDirectory(it.At("config/autostart"));
            Directory.CreateSymbolicLink(it.Box.PathOf("link"), it.At("config/autostart"));
            it.Plant(root, rel, text, true, deployed: there.Length > 0 ? "the mod's" : "");
            var real = root == "game" ? "config/autostart/evil2.txt" : root + "/" + rel;
            if (there.Length > 0) it.Write(real, there);
            var plan = it.AllOff();
            if (there == "changed")
            {
                // it counts as the player's own from here on, as everywhere: nothing is written
                Assert.Equal("changed", it.Read(real));
                Assert.Equal(text, File.ReadAllText(Assert.Single(plan.Kept)));
                continue;
            }
            Assert.Empty(it.Files());      // what a mod put there goes, as long as it is that
            Assert.Contains(why, Assert.Single(plan.Notes, n => n.Contains("isn't put back")));
            Assert.Contains("isn't thrown away: Apply moves it to", Assert.Single(plan.Notes));
            Assert.Equal(text, File.ReadAllText(Assert.Single(plan.Kept)));
            Assert.False(it.Box.Exists(".gdimm/state.json"));
        }
    }

    [Fact]
    public void A_file_outside_the_game_is_put_back_without_the_permission_to_run()
    {
        if (OperatingSystem.IsWindows()) return;
        using var it = new Player();
        it.Plant("data", "Game/a.txt", "the player's", true, mode: 0b111_111_111);
        File.SetUnixFileMode(Assert.Single(Directory.GetFiles(it.Box.PathOf(".gdimm/originals"))), (UnixFileMode)0b111_101_101);
        it.AllOff();
        Assert.Equal("the player's", it.Read("data/Game/a.txt"));
        Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(it.At("data/Game/a.txt")) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute));
    }

    [Fact]
    public void What_is_put_back_is_looked_at_again_right_before_it_is_written()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Box.Write("conf/a.txt", "the game's");
        it.AddMod("a.conf", """[ { "op": "copy", "from": "files/a.txt", "to": "{game}/conf/a.txt" } ]""", ("files/a.txt", "the mod's"));
        it.Box.Apply("a.conf");
        var plan = it.Box.PlanFor();
        Directory.Delete(it.Box.PathOf("conf"), recursive: true);
        Directory.CreateDirectory(it.At("config/autostart"));
        Directory.CreateSymbolicLink(it.Box.PathOf("conf"), it.At("config/autostart"));
        Assert.Contains("is a link to another place now", Assert.Throws<RecordUndecided>(() => it.Box.Manager.Apply(plan)).Message);
        Assert.Empty(it.Files());
        it.Box.Manager.UseRecord(it.Box.Game, it.Box.Manager.RecordToDecide(it.Box.Game)!);
        plan = it.AllOff();
        Assert.Empty(it.Files());
        Assert.Equal("the game's", File.ReadAllText(Assert.Single(plan.Kept)));
    }

    [Fact]
    public void A_cut_before_the_mods_file_goes_leaves_the_saved_one_findable()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Plant("config", "autostart/a.txt", "before", true, "the mod's");
        it.Write("config/autostart/a.txt", "the mod's");
        var plan = it.Box.PlanFor();
        Assert.Throws<GdimmException>(() => it.Box.Manager.Apply(plan, said => { if (said.StartsWith("1/")) throw new IOException("cut"); }));
        plan = it.AllOff();
        Assert.Empty(it.Files());
        Assert.Equal("before", File.ReadAllText(Assert.Single(plan.Kept)));
        Assert.Single(it.Box.Manager.KeptFor(Sandbox.Key).Files);      // not twice
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_planted_journal_does_no_more_than_a_planted_record(bool withRecord)
    {
        using var it = new Player();
        it.Plant("data", "Other/a.txt", "planted", false, "known");
        var entry = it.Json(it.Record)["files"]![0]!.DeepClone();
        entry["rel"] = "Other/b.txt";
        foreach (var file in new[] { "a", "b" }) it.Write($"data/Other/{file}.txt", "known");
        it.Box.Write(".gdimm/journal.jsonl", new JsonObject { ["key"] = "data:other/b.txt", ["entry"] = entry }.ToJsonString() + "\n" + """{ "created_dir": "data:Other" }""" + "\n");
        if (!withRecord) File.Delete(it.Record);
        for (var look = 0; look < 3; look++)      // looking writes nothing
            Assert.Throws<RecordUndecided>(() => it.Box.State);
        Assert.Equal(withRecord ? 2 : 1, it.Box.Manager.RecordToDecide(it.Box.Game)!.Outside.Count);
        Assert.Equal(withRecord, File.Exists(it.Record));
        var away = it.Box.Manager.PutRecordAway(it.Box.Game);
        Assert.True(File.Exists(Path.Combine(away, "journal.jsonl")));
        it.AllOff();
        Assert.Equal(["known", "known"], new[] { "a", "b" }.Select(f => it.Read($"data/Other/{f}.txt")));
        Assert.False(it.Box.Exists(".gdimm/state.json"));
    }

    [Theory]
    [InlineData("../own/data/x.txt")]
    [InlineData("a/../../x.txt")]
    [InlineData(".gdimm/x.txt")]
    public void A_record_with_paths_that_lead_out_can_only_be_put_away(string rel)
    {
        using var it = new Player();
        it.Plant("data", rel, "planted", false);
        var record = it.Box.Manager.RecordToDecide(it.Box.Game)!;
        Assert.False(record.CanUse);
        Assert.Contains("GDIMM never writes such a path", record.Message);
        Assert.Throws<RecordUndecided>(() => it.Box.Manager.UseRecord(it.Box.Game, record));
        it.Box.Manager.PutRecordAway(it.Box.Game);
        it.AllOff();
        Assert.Empty(it.Files());
    }

    [Fact]
    public void A_saved_original_has_a_hash_for_a_name_and_lies_in_the_games_folder()
    {
        using var it = new Player();
        it.Write("data/mine.txt", "the player's");
        it.Plant("game", "x.txt", "planted", false);
        it.Change(it.Record, r => r["files"]![0]!["original"]!["sha256"] = it.At("data/mine.txt"));
        Assert.Contains("can't be read", Assert.Throws<RecordUndecided>(() => it.Box.State).Message);
        if (OperatingSystem.IsWindows()) return;
        it.Plant("game", "x.txt", "planted", false);
        Directory.Delete(it.Box.PathOf(".gdimm/originals"), recursive: true);
        Directory.CreateSymbolicLink(it.Box.PathOf(".gdimm/originals"), it.At("data"));
        Assert.Contains("is a link to another place", Assert.Single(it.Box.PlanFor("a.plain").Blocking).Message);
        Assert.Equal("the player's", it.Read("data/mine.txt"));
    }

    [Fact]
    public void A_Wine_setting_from_a_record_cant_bring_lines_of_its_own()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.dll", "1.0.0", """[ { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""");
        sb.Apply("a.dll");
        var state = JsonNode.Parse(sb.Read(".gdimm/state.json"))!;
        state["dll_overrides"]![0]!["previous"] = "x\"\n\n[Software\\\\Microsoft\\\\Windows\\\\CurrentVersion\\\\Run] 1\n\"a\"=\"b";
        sb.Write(".gdimm/state.json", state.ToJsonString());
        Assert.Throws<RecordUndecided>(() => sb.State);
        sb.MarkRecord();      // nor when it is used
        Assert.Empty(sb.State.Overrides);
    }

    // ---- which old records are believed

    [Fact]
    public void The_first_start_puts_the_mark_into_the_records_of_this_home()
    {
        using var it = new Player();
        it.Play();
        it.MakeOld();
        it.Box.Restart();
        Assert.NotNull(it.MarkInRecord);
        Assert.False(it.Asked);
        Assert.Empty(it.Box.Manager.Plan(it.Box.Game).Notes);
        var plan = it.AllOff();
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Kept);
        Assert.Equal(["data/Game/own.txt"], it.Files());
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
        Assert.False(it.Box.Exists("in.txt"));
    }

    [Fact]
    public void A_record_without_a_mark_that_comes_later_has_to_be_decided_on()
    {
        using var it = new Player();
        it.Play();
        it.MakeOld();
        it.Box.Restart();
        it.MakeOld(home: false);      // somebody else's copy of the folder, say
        it.Box.Restart();
        Assert.Null(it.MarkInRecord);
        Assert.True(it.Asked);
        Assert.Equal("the mod's", it.Read("data/Game/own.txt"));
        Assert.True(it.Box.Exists("in.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_game_that_is_away_at_the_first_start_has_to_be_decided_on_when_it_is_back(bool sameFolder)
    {
        using var it = new Player();
        it.Play();
        it.MakeOld();
        var away = Path.Combine(it.Box.Root, "away");
        Directory.Move(it.Box.GameDir, away);
        it.Box.Restart();
        it.Box.Restart();
        Assert.Null(it.Box.Manager.Game(Sandbox.Key).Context);
        if (sameFolder) Directory.Move(away, it.Box.GameDir);
        else it.Box.Manager.SetChosenDir(it.Box.Manager.Library()[0].Manifest.Game, away);
        var game = it.Box.Manager.Game(Sandbox.Key);
        it.Box.Manager.UseRecord(game, it.Box.Manager.RecordToDecide(game)!);
        Assert.Equal(3, it.Box.Manager.State(game.Context!).Files.Count);
    }

    [Fact]
    public void An_Apply_of_an_older_manager_that_was_cut_short_is_believed_with_its_record()
    {
        using var it = new Player();
        it.Play();
        var record = it.Json(it.Record);
        var entry = record["files"]!.AsArray().First(f => f!["rel"]!.ToString() == "Game/own.txt")!.DeepClone();
        record["files"]!.AsArray().RemoveAll(f => f!["rel"]!.ToString() == "Game/own.txt");
        File.WriteAllText(it.Record, record.ToJsonString());
        it.MakeOld();
        it.Box.Write(".gdimm/journal.jsonl", new JsonObject { ["key"] = "data:game/own.txt", ["entry"] = entry }.ToJsonString() + "\n");
        it.Box.Restart();
        Assert.Equal(3, it.Box.State.Files.Count);
        it.AllOff();
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
    }

    [Fact]
    public void A_record_that_cant_be_written_to_now_is_asked_about()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var it = new Player();
        it.Play();
        it.MakeOld();
        File.SetUnixFileMode(it.Box.PathOf(".gdimm"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            it.Box.Restart();
            Assert.True(it.Asked);
            Assert.Null(it.MarkInRecord);
            Assert.Contains("couldn't be written", Assert.Throws<GdimmException>(() => it.Box.Manager.UseRecord(it.Box.Game, it.Box.Manager.RecordToDecide(it.Box.Game)!)).Message);
        }
        finally { File.SetUnixFileMode(it.Box.PathOf(".gdimm"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        it.Box.Manager.UseRecord(it.Box.Game, it.Box.Manager.RecordToDecide(it.Box.Game)!);
        Assert.Equal(3, it.Box.State.Files.Count);
        Assert.NotNull(it.MarkInRecord);
    }

    [Fact]
    public void Two_managers_that_start_at_once_mark_the_record_with_one_mark()
    {
        using var it = new Player();
        it.Play();
        it.MakeOld();
        var all = new Manager[6];
        Parallel.For(0, all.Length, n => all[n] = new Manager(it.Box.Manager.Home));
        foreach (var manager in all)
        {
            Assert.Equal(3, manager.State(it.Box.Game.Context!).Files.Count);
        }
        it.Box.Restart();
        it.AllOff();
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
    }

    [Fact]
    public void What_was_remembered_of_a_record_still_holds_with_the_mark_in_it()
    {
        using var it = new Player();
        it.Play();
        it.MakeOld();
        it.Change(it.Config, c => c["games"]![Sandbox.Key]!["seen_build"] = new JsonObject { ["build"] = "7", ["records"] = Hashing.Sha256File(it.Record) });
        it.Box.Restart();
        Assert.Equal(Hashing.Sha256File(it.Record), it.Json(it.Config)["games"]![Sandbox.Key]!["seen_build"]!["records"]!.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void In_a_new_home_the_record_can_be_used_or_put_away(bool use)
    {
        using var it = new Player();
        it.Play();
        var fresh = new Manager(Path.Combine(it.Box.Root, "new home"));
        fresh.Add(Path.Combine(it.Box.Root, "a.maps.gdimod"));
        fresh.SetChosenDir(fresh.Library()[0].Manifest.Game, it.Box.GameDir);
        var game = fresh.Game(Sandbox.Key);
        Assert.False(fresh.Plan(game, allOff: true).CanApply);
        if (use) fresh.UseRecord(game, fresh.RecordToDecide(game)!);
        else fresh.PutRecordAway(game);
        fresh.Apply(fresh.Plan(game, allOff: true));
        Assert.Equal(use ? ["bin/game"] : ["bin/game", "in.txt"], it.Box.Snapshot().Keys.Order(StringComparer.Ordinal));
        Assert.False(it.Box.Exists(".gdimm"));
        Assert.Equal(use ? ["data/Game/own.txt"] : ["data/Game/a.map", "data/Game/own.txt"], it.Files());
        Assert.Equal(use ? "the player's" : "the mod's", it.Read("data/Game/own.txt"));
    }

    // ---- 2 and 3: numbers in names

    static void AddFolder(Sandbox sb, string id, string name = "", string version = "1.0.0", string cfg = "speed=1") => sb.AddMod(id, version, $$"""[ { "op": "copy", "from": "files", "to": "{game}/Mods/{order}{{name}}", "order": "x" } ]""",
        Sandbox.Files(("files/mod.pak", "pak of " + id), ("files/mod.cfg", $"{id} {cfg}")));
    static string[] Mods(Sandbox sb) => [.. sb.Snapshot().Keys.Where(f => f.StartsWith("Mods/")).Select(f => f[5..]).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_players_change_to_a_numbered_file_stays_and_goes_along(bool named)
    {
        using var sb = new Sandbox();
        string Cfg(int n, string id) => $"Mods/{n:000}{(named ? "_" + id : "")}/mod.cfg";
        foreach (var id in new[] { "aa", "bb", "cc" }) AddFolder(sb, id, named ? "_" + id : "");
        sb.Apply("bb", "cc");
        sb.Write(Cfg(1, "bb"), "bb speed=9");
        sb.Write(Cfg(2, "cc"), "cc speed=8");
        for (var again = 0; again < 2; again++)
        {
            var same = sb.PlanFor("bb", "cc");
            Assert.True(same.NothingToDo);
            Assert.Empty(same.Notes);
        }
        var plan = sb.Apply("aa", "bb", "cc");
        Assert.Empty(plan.Kept);
        Assert.Contains(plan.Notes, n => n.Contains($"{{game}}/{Cfg(1, "bb")} was changed outside GDIMM") && n.EndsWith($"goes along as it is, to {{game}}/{Cfg(2, "bb")}."));
        Assert.Equal(("aa speed=1", "bb speed=9", "cc speed=8"), (sb.Read(Cfg(1, "aa")), sb.Read(Cfg(2, "bb")), sb.Read(Cfg(3, "cc"))));
        Assert.Equal(6, Mods(sb).Length);
        sb.Manager.RankOver(Sandbox.Key, "bb", "cc");      // those two change places
        plan = sb.Apply("aa", "bb", "cc");
        if (named)
        {
            Assert.Empty(plan.Kept);
            Assert.Equal(("cc speed=8", "bb speed=9"), (sb.Read(Cfg(2, "cc")), sb.Read(Cfg(3, "bb"))));
        }
        else
        {
            // each waits for the other's name: one goes along, and one is kept for the player
            var one = File.ReadAllText(Assert.Single(plan.Kept));
            string[] both = [sb.Read(Cfg(2, "cc")), sb.Read(Cfg(3, "bb"))];
            Assert.Equal(one == "cc speed=8" ? ["cc speed=1", "bb speed=9"] : ["cc speed=8", "bb speed=1"], both);
        }
        sb.Write(Cfg(3, "bb"), "bb speed=7");
        plan = sb.Apply("aa", "cc");      // the mod goes: then it can't stay
        Assert.Contains("bb speed=7", plan.Kept.Select(File.ReadAllText));
        Assert.DoesNotContain("bb speed=7", Mods(sb).Select(f => sb.Read("Mods/" + f)));
        sb.Apply();
        Assert.Equal(["game.exe"], sb.Snapshot().Keys);
        Assert.False(sb.Exists(".gdimm/state.json"));
    }

    [Fact]
    public void A_newer_version_of_the_mod_leaves_a_changed_numbered_file()
    {
        using var sb = new Sandbox();
        AddFolder(sb, "aa");
        sb.Apply("aa");
        sb.Write("Mods/001/mod.cfg", "mine");
        AddFolder(sb, "aa", version: "1.1.0", cfg: "speed=2");
        var plan = sb.Apply("aa");
        Assert.Equal("mine", sb.Read("Mods/001/mod.cfg"));
        Assert.Contains("the file that aa 1.1.0 brings for it was not put in", Assert.Single(plan.Notes));
        Assert.Equal(["{game}/Mods/001/mod.cfg"], plan.NotUpdated);
        sb.Write("Mods/001/mod.cfg", "aa speed=2");      // what the new one brings: nobody's change any more
        sb.Apply("aa");
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        sb.Apply();
        Assert.Equal(["game.exe"], sb.Snapshot().Keys);
    }

    [Fact]
    public void Where_the_old_names_have_to_go_first_a_changed_file_is_kept_apart()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb" }) AddFolder(sb, id);
        sb.AddMod("zz", "1.0.0", """[ { "op": "copy", "from": "files/f", "to": "{game}/thing" } ]""", Sandbox.Files(("files/f", "a file")));
        sb.AddMod("yy", "1.0.0", """[ { "op": "copy", "from": "files/f", "to": "{game}/thing/f" } ]""", Sandbox.Files(("files/f", "in a folder")));
        sb.Apply("bb", "zz");
        sb.Write("Mods/001/mod.cfg", "mine");
        var plan = sb.Apply("aa", "bb", "yy");
        Assert.Equal("mine", File.ReadAllText(Assert.Single(plan.Kept)));
        Assert.Equal(("aa speed=1", "bb speed=1", "in a folder"), (sb.Read("Mods/001/mod.cfg"), sb.Read("Mods/002/mod.cfg"), sb.Read("thing/f")));
    }

    static void Copy(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories).Prepend(from)) Directory.CreateDirectory(to + dir[from.Length..]);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = File.Create(to + file[from.Length..]);
            source.CopyTo(copy);
        }
    }

    /// <summary>Cuts an Apply short at every step there is: once as an error that stops it, once as the power going, and looks at what the next one makes of it.</summary>
    static void AtEveryStep(Action<Sandbox> before, string[] on, Action<Sandbox> after, int atLeast)
    {
        foreach (var power in new[] { false, true })
            for (var stop = 1; ; stop++)
            {
                using var sb = new Sandbox();
                before(sb);
                sb.Manager.SetEnabledIds(Sandbox.Key, on);
                var (said, cut) = (0, Path.Combine(sb.Root, "cut"));
                void Said(string _)
                {
                    if (++said != stop) return;
                    if (!power) throw new IOException("the drive is gone");
                    Copy(sb.GameDir, cut);
                }
                try { sb.Manager.Apply(sb.Manager.Plan(sb.Game), Said); }
                catch (GdimmException) when (!power) { }
                if (said < stop)
                {
                    Assert.True(stop > atLeast, $"only {stop - 1} steps");
                    break;
                }
                if (power)
                {
                    Directory.Delete(sb.GameDir, recursive: true);
                    Directory.Move(cut, sb.GameDir);
                    sb.Restart();
                }
                sb.Apply(on);
                after(sb);
            }
    }

    [Fact]
    public void Cut_short_anywhere_every_save_ends_up_with_its_mod()
    {
        AtEveryStep(sb =>
        {
            foreach (var id in new[] { "aa", "bb", "cc" }) AddFolder(sb, id);
            sb.Apply("bb", "cc");
            foreach (var (n, id) in new[] { (1, "bb"), (2, "cc") })
            {
                sb.Write($"Mods/00{n}/save.dat", "save of " + id);
                sb.Write($"Mods/00{n}/sub/more.dat", "more of " + id);
                sb.Write($"Mods/00{n}/mod.cfg", "changed " + id);
            }
        }, ["aa", "bb", "cc"], sb =>
        {
            Assert.Equal(["001/mod.cfg", "001/mod.pak", "002/mod.cfg", "002/mod.pak", "002/save.dat", "002/sub/more.dat", "003/mod.cfg", "003/mod.pak", "003/save.dat", "003/sub/more.dat"], Mods(sb));
            foreach (var (n, id) in new[] { (2, "bb"), (3, "cc") })
                Assert.Equal(("save of " + id, "more of " + id, "changed " + id, "pak of " + id), (sb.Read($"Mods/00{n}/save.dat"), sb.Read($"Mods/00{n}/sub/more.dat"), sb.Read($"Mods/00{n}/mod.cfg"), sb.Read($"Mods/00{n}/mod.pak")));
            Assert.Equal("aa speed=1", sb.Read("Mods/001/mod.cfg"));
            Assert.Empty(sb.State.WentAlong);
            Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        }, atLeast: 9);
    }

    [Fact]
    public void Two_that_change_places_change_their_saves_too()
    {
        AtEveryStep(sb =>
        {
            foreach (var id in new[] { "aa", "bb" }) AddFolder(sb, id);
            sb.Apply("aa", "bb");
            foreach (var (n, id) in new[] { (1, "aa"), (2, "bb") }) sb.Write($"Mods/00{n}/save.dat", "save of " + id);
            sb.Write("Mods/001/only.dat", "aa's alone");
            sb.Manager.RankOver(Sandbox.Key, "aa", "bb");
        }, ["aa", "bb"], sb =>
        {
            Assert.Equal(["001/mod.cfg", "001/mod.pak", "001/save.dat", "002/mod.cfg", "002/mod.pak", "002/only.dat", "002/save.dat"], Mods(sb));
            Assert.Equal(("save of bb", "save of aa"), (sb.Read("Mods/001/save.dat"), sb.Read("Mods/002/save.dat")));
            Assert.Equal(("pak of bb", "pak of aa"), (sb.Read("Mods/001/mod.pak"), sb.Read("Mods/002/mod.pak")));
        }, atLeast: 8);
    }

    [Fact]
    public void A_mod_that_was_off_finds_its_folder_again_by_the_record()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb", "cc" }) AddFolder(sb, id);
        sb.Apply("aa", "bb");
        sb.Write("Mods/002/save.dat", "save of bb");
        sb.Apply("aa");
        Assert.Equal(["001/mod.cfg", "001/mod.pak", "002/save.dat"], Mods(sb));
        // the folder becomes another mod's, and bb comes back behind it
        sb.Manager.RankOver(Sandbox.Key, "bb", "cc");
        var plan = sb.Apply("aa", "bb", "cc");
        Assert.Contains("goes along to {game}/Mods/003", Assert.Single(plan.Notes));
        Assert.Equal("save of bb", sb.Read("Mods/003/save.dat"));
        Assert.False(sb.Exists("Mods/002/save.dat"));
    }

    // ---- 4: names in a zip

    [Theory]
    [InlineData("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645.txt")]                     // Persian, "I want"
    [InlineData("PDF\u200C\u0647\u0627.txt")]                                                // Persian after Latin letters
    [InlineData("\u0915\u094D\u200D\u0937.txt")]                                             // Devanagari
    [InlineData("\u0DC1\u0DCA\u200D\u0DBB\u0DD3.txt")]                                       // Sinhala
    [InlineData("\u0D28\u0D4D\u200D\u0D31.txt")]                                             // Malayalam
    [InlineData("\u2764\uFE0F.png")]                                                         // a red heart
    [InlineData("1\uFE0F\u20E3.png")]                                                        // the key 1
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467.png")]                           // a family
    [InlineData("\U0001F3F3\uFE0F\u200D\U0001F308.png")]                                     // the rainbow flag
    [InlineData("\U0001F9D1\U0001F3FD\u200D\U0001F680.png")]                                 // an astronaut with a skin colour
    [InlineData("\U0001F3F4\U000E0067\U000E0062\U000E0073\U000E0063\U000E0074\U000E007F.png")]      // Scotland
    [InlineData("\u1820\u180B\u1821.txt")]                                                   // Mongolian
    [InlineData("\u845B\U000E0100.txt")]                                                     // a Japanese name
    [InlineData("\U0001FAFF.png")]                                                           // an emoji that may be newer than this program
    [InlineData("a\uE000b.txt")]                                                             // for private use
    [InlineData("a\u0378b.txt")]                                                             // not given to any letter yet
    public void Ordinary_names_can_be_imported(string name)
    {
        Assert.Null(ForeignZip.Unseen(name));
        Assert.Null(ForeignZip.Unseen("folder/" + name));
    }

    [Theory]
    [InlineData("\u202A")] [InlineData("\u202B")] [InlineData("\u202C")] [InlineData("\u202D")] [InlineData("\u202E")] [InlineData("\u2066")] [InlineData("\u2067")] [InlineData("\u2068")] [InlineData("\u2069")]
    [InlineData("\u200B")] [InlineData("\u2060")] [InlineData("\u2061")] [InlineData("\u2064")] [InlineData("\uFEFF")] [InlineData("\u00AD")] [InlineData("\u061C")] [InlineData("\u200E")] [InlineData("\u200F")]
    [InlineData("\u115F")] [InlineData("\u1160")] [InlineData("\u3164")] [InlineData("\uFFA0")] [InlineData("\u2028")] [InlineData("\u2029")]
    [InlineData("\u200C")] [InlineData("\u200D")] [InlineData("\uFE0E")] [InlineData("\uFE0F")] [InlineData("\u180B")] [InlineData("\U000E0067")] [InlineData("\U000E007F")] [InlineData("\U000E0001")] [InlineData("\U000E0100")]
    public void What_hides_or_turns_a_name_around_is_refused(string hidden)
    {
        Assert.NotNull(ForeignZip.Unseen($"mod{hidden}.dll"));
        Assert.NotNull(ForeignZip.Unseen($"mo{hidden}d.dll"));
        Assert.NotNull(ForeignZip.Unseen($"{hidden}mod.dll"));
        Assert.NotNull(ForeignZip.Unseen($"a/{hidden}"));
    }

    [Theory]
    [InlineData("\u0645\u200C.txt")]                                       // nothing after it to be kept apart from
    [InlineData("\u0645\u200C\u200C\u062E.txt")]
    [InlineData("\u2764\uFE0F\uFE0F.png")]
    [InlineData("\U0001F3F4\U000E0067\U000E0062.png")]                     // a flag without its end
    [InlineData("\U0001F3F4\U000E007F.png")]                               // and one with nothing in it
    [InlineData("\U0001F3F4\U000E0067\U000E007F\U000E0067.png")]
    public void Half_of_such_a_sequence_is_refused(string name) => Assert.NotNull(ForeignZip.Unseen(name));

    // ---- 5: containers

    static byte[] Zip(int files, string text, string names = "d/")
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            for (var n = 0; n < files; n++)
            {
                using var stream = zip.CreateEntry(names + n, CompressionLevel.NoCompression).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        return memory.ToArray();
    }

    static Package AddZip(Sandbox sb, string id, byte[] data) => sb.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files/it", "to": "{game}/Paks/{{id}}.pak" } ]""", new() { ["files/it"] = data });
    static List<string> Inside(Plan plan) => [.. plan.Notes.Where(n => n.Contains("inside a container"))];

    [Fact]
    public void The_list_of_a_container_is_known_by_its_mod_and_not_by_the_hash_it_claims()
    {
        using var sb = new Sandbox();
        var theirs = AddZip(sb, "bb", Zip(3, "two"));
        AddZip(sb, "cc", Zip(3, "three"));
        AddZip(sb, "aa", Zip(3, "one", "other/"));
        var sha = theirs.Files["files/it"].Sha256;
        // aa says that its container is bb's, and is looked into first
        foreach (var file in Directory.GetFiles(sb.Manager.ModsDir, "aa*", SearchOption.AllDirectories))
        {
            using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
            var entry = zip.Entries.Single(e => e.Name.EndsWith(".json") && e.Name != "mod.json");
            string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            var index = JsonNode.Parse(text)!;
            index["files"]!["files/it"]!["sha256"] = sha;
            var name = entry.FullName;
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(index.ToJsonString());
        }
        sb.Restart();
        Assert.Equal(sha, sb.Manager.ModsFor(Sandbox.Key).Single(p => p.Manifest.Id == "aa").Files["files/it"].Sha256);
        Assert.Contains("bb and cc each have 3 files of the same name", Assert.Single(Inside(sb.PlanFor("aa", "bb", "cc"))));
    }

    [Fact]
    public void Lists_that_dont_fit_into_memory_together_are_said_to_be_too_large()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb", "cc", "dd" }) AddZip(sb, id, Zip(1000, id, id == "dd" ? "d/" : id is "aa" or "bb" ? "d/" : "other/"));
        var usual = Containers.MostLists;
        try
        {
            Containers.MostLists = 160_000;
            foreach (var inGame in new[] { false, true })
            {
                var notes = Inside(inGame ? sb.Manager.Plan(sb.Game) : sb.Apply("aa", "bb", "cc", "dd"));
                Assert.Contains("aa and bb each have 1000 files of the same name", notes[0]);
                Assert.Equal("{game}/Paks/cc.pak (from cc), {game}/Paks/dd.pak (from dd): too large to look into. Whether another mod has files of the same name inside a container is not known.", notes[1]);
            }
        }
        finally { Containers.MostLists = usual; }
        Assert.Contains(Inside(sb.Manager.Plan(sb.Game)), n => n.Contains("aa and dd each have 1000 files"));
    }
}
