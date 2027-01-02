using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the review of 0.9.5 found: records from somebody else, old places that can't be written to, numbered files that were changed, big containers.</summary>
public class Review095Tests
{
    // ---- folders that moved, by a record that isn't this manager's own

    /// <summary>A game made for Linux whose {data} can be in several places.</summary>
    sealed class Player : IDisposable
    {
        public Sandbox Box { get; } = new();
        public Player()
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));
            Live("old");
        }

        public string At(string rel) => Path.Combine(Box.Root, rel.Replace('/', Path.DirectorySeparatorChar));
        public void Live(string where)
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", At(where));
            Directory.CreateDirectory(At(where + "/data"));
        }

        public void Write(string rel, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(rel))!);
            File.WriteAllText(At(rel), text);
        }

        public void AddMod(string id, string install, params (string, string)[] files)
        {
            var folder = Box.ModFolder(id, "1.0.0", install, Sandbox.Files(files));
            File.WriteAllText(Path.Combine(folder, "mod.json"), File.ReadAllText(Path.Combine(folder, "mod.json")).Replace("\"game.exe\"", "\"bin/game\""));
            Package.Pack(folder, At(id + ".gdimod"));
            Box.Manager.Add(At(id + ".gdimod"));
        }

        /// <summary>A file that replaces one of the player's, and a new one in a folder of its own. In the game, with {data} in "old".</summary>
        public void Play()
        {
            Write("old/data/Game/own.txt", "the player's");
            AddMod("a.maps", """[ { "op": "copy", "from": "files", "to": "{data}/Game" } ]""", ("files/maps/a.map", "a map"), ("files/own.txt", "the mod's"));
            Box.Apply("a.maps");
        }

        public void Record(Action<JsonObject> change)
        {
            var state = JsonNode.Parse(Box.Read(".gdimm/state.json"))!.AsObject();
            change(state);
            Box.Write(".gdimm/state.json", state.ToJsonString());
        }

        public string[] Files(string root) => [.. Directory.GetFiles(At(root), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(At(root), f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }
    }

    [Theory]
    [InlineData("somebody else's")]
    [InlineData(null)]
    public void A_record_from_somebody_else_leads_to_no_folder(string? writtenBy)
    {
        using var it = new Player();
        it.Play();
        // a folder that the mods were never in, with files as the record has them
        it.Write("other/Game/own.txt", "the mod's");
        it.Write("other/Game/maps/a.map", "a map");
        Directory.CreateDirectory(it.At("other/empty"));
        it.Live("new");
        it.Record(state =>
        {
            state["written_by"] = writtenBy;
            state["roots"]!["data"] = it.At("other");
            state["left_behind"] = new JsonArray(new JsonObject { ["folder"] = it.At("other"), ["file"] = state["files"]![1]!.DeepClone() });
            state["left_dirs"] = new JsonArray(new JsonObject { ["folder"] = it.At("other"), ["dir"] = "data:empty" });
        });
        foreach (var on in new string[][] { [], ["a.maps"] })
            Assert.Equal(ProblemKind.Record, Assert.Single(it.Box.PlanFor(on).Blocking).Kind);
        Assert.Throws<RecordUndecided>(() => it.Box.Manager.Apply(it.Box.PlanFor()));
        var away = it.Box.Manager.PutRecordAway(it.Box.Game);
        Assert.True(it.Box.PlanFor().NothingToDo);
        Assert.Equal(["Game/maps/a.map", "Game/own.txt"], it.Files("other"));
        Assert.Equal("the mod's", File.ReadAllText(it.At("other/Game/own.txt")));
        Assert.True(Directory.Exists(it.At("other/empty")));
        Assert.Empty(it.Files("new"));
        Assert.Equal("the player's", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(away, "originals")))));      // it is nowhere else
        Assert.False(it.Box.Exists(".gdimm"));
    }

    [Fact]
    public void A_record_that_is_used_is_this_managers_own()
    {
        using var it = new Player();
        it.Play();
        it.Live("new");
        it.Record(state => state["written_by"] = "somebody else's");
        it.Box.Manager.UseRecord(it.Box.Game, it.Box.Manager.RecordToDecide(it.Box.Game)!);
        it.Box.Apply("a.maps");      // nothing is to do after it, and nothing is said any more
        Assert.Empty(it.Box.Manager.Plan(it.Box.Game).Notes);
        Assert.Equal(["Game/own.txt"], it.Files("old/data"));
        Assert.Equal(["Game/maps/a.map", "Game/own.txt"], it.Files("new/data"));
        it.Record(state => Assert.Equal(it.At("new/data"), state["roots"]!["data"]!.ToString()));
        // and from here it is followed like any other
        it.Live("newer");
        it.Box.Apply("a.maps");
        Assert.Empty(it.Files("new/data"));
        Assert.Equal(2, it.Files("newer/data").Length);
    }

    [Fact]
    public void A_journal_from_somebody_else_leads_to_no_folder_either()
    {
        using var it = new Player();
        it.Play();
        it.Write("other/Game/own.txt", "the mod's");
        it.Box.Write(".gdimm/journal.jsonl", new JsonObject { ["roots"] = new JsonObject { ["data"] = it.At("other"), ["game"] = it.At("other") } }.ToJsonString() + "\n" + """{ "created_dir": "data:../../x" }""" + "\n");
        Assert.Equal(ProblemKind.Record, Assert.Single(it.Box.PlanFor().Blocking).Kind);
        it.Box.Manager.UseRecord(it.Box.Game, it.Box.Manager.RecordToDecide(it.Box.Game)!);
        it.Box.Manager.Apply(it.Box.PlanFor());
        // the files are where {data} is, and what lies at the other place is left
        Assert.Equal("the player's", File.ReadAllText(it.At("old/data/Game/own.txt")));
        Assert.Equal("the mod's", File.ReadAllText(it.At("other/Game/own.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]      // files at such paths: no manager writes that, so nothing of the record is used
    public void In_the_managers_own_record_too_only_known_roots_and_paths_below_them_count(bool files)
    {
        using var it = new Player();
        it.Play();
        foreach (var dir in new[] { "outside", "other" }) Directory.CreateDirectory(it.At(dir));
        it.Live("new");
        it.Record(state =>
        {
            state["roots"]!["game"] = it.At("other");
            var (file, other) = (state["files"]![0]!.DeepClone(), state["files"]![0]!.DeepClone());
            (file["rel"], other["rel"]) = ("../../own.txt", it.At("other/x"));
            if (files) state["left_behind"] = new JsonArray(new[] { file, other }.Select(f => (JsonNode)new JsonObject { ["folder"] = it.At("old/data"), ["file"] = f }).ToArray());
            state["left_dirs"] = new JsonArray(new[] { "data:../../outside", "data:" + it.At("outside"), "game:outside", "nonsense", "data:" }.Select(d => (JsonNode)new JsonObject { ["folder"] = it.At("old/data"), ["dir"] = d }).ToArray());
            state["created_dirs"]!.AsArray().Add("data:../../outside");
        });
        if (files)
        {
            Assert.Contains("can't be used: it names", Assert.Throws<RecordUndecided>(() => it.Box.State).Message);
            return;
        }
        it.Box.MarkRecord();
        var state = it.Box.State;
        Assert.DoesNotContain("game", state.Roots.Keys);
        Assert.DoesNotContain(state.LeftBehind, l => l.Entry.Rel.Contains("..") || Path.IsPathRooted(l.Entry.Rel));
        it.Box.Manager.Apply(it.Box.PlanFor());
        Assert.True(Directory.Exists(it.At("outside")));
        Assert.Equal(["Game/own.txt"], it.Files("old/data"));
    }

    [Fact]
    public void No_program_is_put_back_at_an_old_place()
    {
        using var it = new Player();
        it.Write("old/data/Game/tool.py", "print()");
        it.AddMod("a.none", """[ { "op": "remove", "file": "{data}/Game/tool.py" } ]""");
        it.Box.Apply("a.none");
        it.Live("new");
        var plan = it.Box.PlanFor();
        Assert.Contains(plan.Notes, n => n.Contains("what was there before it is a .py file, and GDIMM puts none outside the game's folder"));
        it.Box.Manager.Apply(plan);
        Assert.Empty(it.Files("old/data"));
        Assert.Equal("print()", File.ReadAllText(Assert.Single(plan.Kept)));
    }

    [Fact]
    public void Two_managers_on_one_home_have_one_mark_and_the_games_record_has_it()
    {
        using var it = new Player();
        var home = it.At("fresh-home");
        var all = new Manager[6];
        Parallel.For(0, all.Length, n => all[n] = new Manager(home));
        foreach (var manager in all) manager.CatchUp();
        it.Play();
        var key = File.ReadAllText(Path.Combine(home, "record.key"));
        Assert.Single(Directory.GetFiles(home, "record.key"));
        all[0].MarkRecord(it.Box.Game.Context!);      // what one of them has marked is every one's, and no other home's
        foreach (var manager in all) Assert.Equal(2, manager.State(it.Box.Game.Context!).Files.Count);
        Assert.Throws<RecordUndecided>(() => it.Box.State);
        Assert.Equal(key, File.ReadAllText(Path.Combine(home, "record.key")));
        it.Record(state => Assert.DoesNotContain(key.Trim(), state.ToJsonString()));
    }

    // ---- old places that can't be written to, or aren't the player's

    static bool CantTellReadOnly => OperatingSystem.IsWindows() || Environment.UserName == "root";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_old_place_that_is_read_only_stops_nothing(bool on)
    {
        if (CantTellReadOnly) return;
        using var it = new Player();
        it.Play();
        it.Box.Write("extra.txt", "x");
        it.Live("new");
        string[] locked = ["old/data/Game/maps", "old/data/Game"];
        foreach (var dir in locked) File.SetUnixFileMode(it.At(dir), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var plan = on ? it.Box.Apply("a.maps") : it.Box.PlanFor();
            if (!on) it.Box.Manager.Apply(plan);
            Assert.Equal([.. new[] { "Game/maps/a.map", "Game/own.txt" }.Select(f => $"{it.At("old/data/" + f)} stays, because GDIMM isn't allowed to change it")], plan.NotTakenOut.Order(StringComparer.Ordinal));
            Assert.Equal("the player's", File.ReadAllText(Assert.Single(plan.Kept)));
            Assert.Equal(on ? 2 : 0, it.Files("new/data").Length);
            if (!on) Assert.Contains(it.At("old/data/Game/own.txt"), it.Box.Manager.WithoutMods(it.Box.Game, held: false));
            Assert.Equal(on, it.Box.Exists(".gdimm/state.json"));
        }
        finally { foreach (var dir in locked.Reverse()) File.SetUnixFileMode(it.At(dir), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.Equal("the mod's", File.ReadAllText(it.At("old/data/Game/own.txt")));
    }

    [Fact]
    public void An_old_folder_that_cant_be_removed_is_named()
    {
        if (CantTellReadOnly) return;
        using var it = new Player();
        it.Play();
        it.Live("new");
        File.SetUnixFileMode(it.At("old/data/Game"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var plan = it.Box.PlanFor();
            it.Box.Manager.Apply(plan);
            Assert.Contains(plan.NotTakenOut, s => s.StartsWith(it.At("old/data/Game/maps") + " stays, because"));
            Assert.Contains(it.At("old/data/Game/maps") + "/", it.Box.Manager.LeftIn(it.Box.Game));
        }
        finally { File.SetUnixFileMode(it.At("old/data/Game"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void A_place_outside_the_players_own_folders_is_only_noted_even_when_it_can_be_written_to()
    {
        using var it = new Player();
        it.Play();
        it.Live("new");
        Moved.Profile = () => it.At("new");
        var plan = it.Box.Apply("a.maps");
        Assert.Contains("GDIMM does nothing there, because it isn't in a folder of your own", Assert.Single(plan.Notes, n => n.Contains("when the mods went in")));
        Assert.Equal("the mod's", File.ReadAllText(it.At("old/data/Game/own.txt")));
        Assert.Equal("a map", File.ReadAllText(it.At("old/data/Game/maps/a.map")));
        Assert.Equal(2, it.Files("new/data").Length);
        Assert.Equal("the player's", File.ReadAllText(Assert.Single(plan.Kept)));
        it.Box.Apply();
        Assert.Empty(it.Files("new/data"));
    }

    [Fact]
    public void One_folder_by_two_names_hasnt_moved()
    {
        using var it = new Player();
        it.Play();
        if (OperatingSystem.IsWindows())
        {
            Assert.True(Folders.Same(it.At("old"), it.At("OLD")));
            Assert.True(Folders.Same(it.At("old"), @"\\localhost\" + it.At("old").Replace(':', '$')));
            Assert.False(Folders.Same(it.At("old"), it.At("home")));
            it.Record(state => state["roots"]!["data"] = it.At("OLD/data"));
        }
        else
        {
            Directory.CreateSymbolicLink(it.At("link"), it.At("old"));
            Assert.False(Folders.Same(it.At("old"), it.At("OLD")));
            it.Live("link");
        }
        Assert.Empty(it.Box.PlanFor("a.maps").Notes);
    }

    // ---- files with a number in their name

    static string Pak(string name) => $$"""[ { "op": "copy", "from": "files/mod.pak", "to": "{game}/Mods/{order}{{name}}.pak", "order": "x" } ]""";
    static void AddPak(Sandbox sb, string id, string name, string extra = "") => sb.AddMod(id, "1.0.0", Pak(name), Sandbox.Files(("files/mod.pak", "pak of " + id)), extra);
    static void AddFolder(Sandbox sb, string id) => sb.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files", "to": "{game}/Mods/{order}_{{id}}", "order": "x" } ]""", Sandbox.Files(("files/mod.pak", "pak of " + id), ("files/data/more.txt", id)));
    static string[] Mods(Sandbox sb) => [.. sb.Snapshot().Keys.Where(f => f.StartsWith("Mods/")).Select(f => f[5..]).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_numbered_file_that_was_changed_outside_never_becomes_the_games_own(bool named)
    {
        using var sb = new Sandbox();
        sb.Write("Mods/own.pak", "the player's");
        var before = sb.Snapshot();
        void Fresh(params string[] on)
        {
            using var fresh = new Sandbox();
            fresh.Write("Mods/own.pak", "the player's");
            foreach (var id in new[] { "cc", "bb", "aa" }) AddPak(fresh, id, named ? "_" + id : "");
            fresh.Apply(on);
            Assert.Equal(fresh.Snapshot(), sb.Snapshot());
            Assert.All(sb.State.Files.Values, f => Assert.Null(f.Original));
        }
        foreach (var id in new[] { "aa", "bb", "cc" }) AddPak(sb, id, named ? "_" + id : "");
        sb.Apply("aa", "bb");
        sb.Write(named ? "Mods/001_aa.pak" : "Mods/001.pak", "edited");
        var plan = sb.Apply("aa", "bb", "cc");
        Assert.Empty(plan.Notes);      // it is still aa's, under the same number: the player's change stays
        Assert.Equal("edited", sb.Read(named ? "Mods/001_aa.pak" : "Mods/001.pak"));
        plan = sb.Apply("bb", "cc");      // a goes, and the others move up
        Assert.DoesNotContain(plan.Notes, n => n.Contains("the game's own"));
        Assert.Contains("was changed outside GDIMM. Its name has a mod's number", Assert.Single(plan.Notes));
        Assert.Equal("edited", File.ReadAllText(Assert.Single(plan.Kept)));
        Fresh("bb", "cc");
        sb.Write(named ? "Mods/002_cc.pak" : "Mods/002.pak", "edited again");
        plan = sb.Apply();       // the mods that could tell the name are off now
        Assert.Equal("edited again", File.ReadAllText(Assert.Single(plan.Kept)));
        Assert.Equal(before, sb.Snapshot());
        Assert.False(sb.Exists(".gdimm"));
        sb.Apply("aa", "bb");
        Fresh("aa", "bb");
    }

    [Fact]
    public void A_changed_file_that_is_what_the_next_mod_brings_needs_no_keeping()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb" }) AddPak(sb, id, "");
        sb.Apply("bb");
        sb.Write("Mods/001.pak", "pak of aa");
        var plan = sb.Apply("aa", "bb");
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Kept);
        Assert.Equal("pak of bb", sb.Read("Mods/002.pak"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_that_only_gets_another_number_is_renamed(bool named)
    {
        using var sb = new Sandbox();
        string Name(int number, string id) => $"Mods/{number:000}{(named ? "_" + id : "")}.pak";
        foreach (var id in new[] { "aa", "bb", "cc", "dd" }) AddPak(sb, id, named ? "_" + id : "");
        sb.Apply("bb", "cc", "dd");
        var long_ago = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);      // a copy would be new
        foreach (var (n, id) in new[] { (1, "bb"), (2, "cc"), (3, "dd") }) File.SetLastWriteTimeUtc(sb.PathOf(Name(n, id)), long_ago);
        sb.Apply("aa", "bb", "cc", "dd");
        foreach (var (n, id) in new[] { (1, "aa"), (2, "bb"), (3, "cc"), (4, "dd") })
        {
            Assert.Equal("pak of " + id, sb.Read(Name(n, id)));
            Assert.Equal(id != "aa", File.GetLastWriteTimeUtc(sb.PathOf(Name(n, id))) == long_ago);
        }
        // two that change places: where only the number tells them apart, one has to be copied
        sb.Manager.RankOver(Sandbox.Key, "cc", "dd");
        sb.Apply("aa", "bb", "cc", "dd");
        Assert.Equal(("pak of dd", "pak of cc"), (sb.Read(Name(3, "dd")), sb.Read(Name(4, "cc"))));
        Assert.Equal(named ? 2 : 1, new[] { Name(3, "dd"), Name(4, "cc") }.Count(f => File.GetLastWriteTimeUtc(sb.PathOf(f)) == long_ago));
        sb.Apply();
        Assert.Equal(["game.exe"], sb.Snapshot().Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Renaming_that_is_cut_short_can_be_carried_on_or_taken_back(bool named)
    {
        for (var stop = 1; stop <= (named ? 7 : 4); stop++)
            foreach (var on in new[] { true, false })
            {
                using var sb = new Sandbox();
                foreach (var id in new[] { "aa", "bb", "cc", "dd" }) AddPak(sb, id, named ? "_" + id : "");
                sb.Apply("bb", "cc", "dd");
                sb.Manager.SetEnabledIds(Sandbox.Key, ["aa", "bb", "cc", "dd"]);
                var said = 0;
                Assert.Throws<GdimmException>(() => sb.Manager.Apply(sb.Manager.Plan(sb.Game), _ => { if (++said == stop) throw new IOException("the drive is gone"); }));
                var (now, state) = (sb.Snapshot(), sb.State);
                Assert.Equal(now.Keys.Where(f => f != "game.exe").Order(StringComparer.Ordinal), state.Files.Values.Select(f => f.Rel).Order(StringComparer.Ordinal));
                Assert.All(state.Files.Values, f => Assert.Equal(f.DeployedSha, Hashing.Sha256File(sb.PathOf(f.Rel))));
                string[] ids = on ? ["aa", "bb", "cc", "dd"] : ["bb", "cc", "dd"];
                Assert.Empty(sb.PlanFor(ids).Notes);
                sb.Apply(ids);
                Assert.Equal([.. ids.Select((id, n) => $"{n + 1:000}{(named ? "_" + id : "")}.pak")], Mods(sb));
                Assert.Equal(ids.Select(id => "pak of " + id), Mods(sb).Select(f => sb.Read("Mods/" + f)));
                sb.Apply();
                Assert.Equal(["game.exe"], sb.Snapshot().Keys);
            }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_a_crash_the_journal_tells_which_name_the_file_has(bool renamed)
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb" }) AddPak(sb, id, "_" + id);
        sb.Apply("bb");
        var old = sb.State.Files["game:mods/001_bb.pak"];
        sb.Write(".gdimm/journal.jsonl", new JsonObject { ["key"] = "game:mods/002_bb.pak", ["entry"] = (old with { Rel = "Mods/002_bb.pak" }).ToJson() }.ToJsonString() + "\n" +
            new JsonObject { ["key"] = old.Key, ["entry"] = null, ["back_to"] = "" }.ToJsonString() + "\n");
        sb.MarkRecord();
        if (renamed) File.Move(sb.PathOf("Mods/001_bb.pak"), sb.PathOf("Mods/002_bb.pak"));
        Assert.Equal(renamed ? "Mods/002_bb.pak" : "Mods/001_bb.pak", Assert.Single(sb.State.Files.Values).Rel);
        Assert.Empty(sb.Apply("aa", "bb").Notes);
        Assert.Equal(["001_aa.pak", "002_bb.pak"], Mods(sb));
    }

    [Fact]
    public void What_the_player_has_in_a_numbered_folder_goes_along()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb" }) AddFolder(sb, id);
        sb.Apply("bb");
        sb.Write("Mods/001_bb/sub/save.dat", "a save");
        sb.Write("Mods/001_bb/data/mine.cfg", "settings");
        Directory.CreateDirectory(sb.PathOf("Mods/001_bb/empty"));
        var plan = sb.Apply("aa", "bb");
        Assert.Contains("What no mod brought and is in {game}/Mods/001_bb (data/mine.cfg, empty, sub) goes along to {game}/Mods/002_bb.", Assert.Single(plan.Notes));
        Assert.Equal(["001_aa/data/more.txt", "001_aa/mod.pak", "002_bb/data/mine.cfg", "002_bb/data/more.txt", "002_bb/mod.pak", "002_bb/sub/save.dat"], Mods(sb));
        Assert.False(Directory.Exists(sb.PathOf("Mods/001_bb")));
        Assert.True(Directory.Exists(sb.PathOf("Mods/002_bb/empty")));
        // off, and on again under another number: it is still the same mod's folder
        sb.Apply("aa");
        Assert.Equal("a save", sb.Read("Mods/002_bb/sub/save.dat"));
        sb.Manager.RankOver(Sandbox.Key, "aa", "bb");
        sb.Apply("aa", "bb");
        Assert.Equal("a save", sb.Read("Mods/001_bb/sub/save.dat"));
        Assert.False(Directory.Exists(sb.PathOf("Mods/002_bb")));
        sb.Apply();
        Assert.Equal(["001_bb/data/mine.cfg", "001_bb/sub/save.dat"], Mods(sb));
    }

    [Fact]
    public void Where_the_new_folder_has_such_a_file_the_players_stays_and_a_note_says_so()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb" }) AddFolder(sb, id);
        sb.Apply("bb");
        sb.Write("Mods/001_bb/save.dat", "one");
        sb.Write("Mods/002_bb/save.dat", "another");
        sb.Write("Mods/001_cc/save.dat", "no mod's folder");
        var plan = sb.Apply("aa", "bb");
        Assert.Contains("stays in {game}/Mods/001_bb where something of the same name is there already: save.dat.", Assert.Single(plan.Notes));
        Assert.Equal(("one", "another"), (sb.Read("Mods/001_bb/save.dat"), sb.Read("Mods/002_bb/save.dat")));
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
    }

    // ---- what is said about the order

    const string Everyone = """ "multiplayer": "everyone" """;
    static string Line(string line) => $$"""[ { "op": "lines", "file": "{game}/mods.txt", "add": ["{{line}}"] } ]""";

    [Fact]
    public void A_list_that_the_ranking_puts_into_another_order_gets_a_note()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb", "cc" }) sb.AddMod(id, "1.0.0", Line(id));
        sb.Apply("aa", "bb");
        Assert.Empty(sb.Apply("aa", "bb", "cc").Notes);
        sb.Manager.RankOver(Sandbox.Key, "aa", "bb");
        Assert.Contains("The mods' lines in {game}/mods.txt get another order: the mod priority counts for them.", Assert.Single(sb.Apply("aa", "bb", "cc").Notes));
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        Assert.Empty(sb.Apply("aa", "bb").Notes);      // one less is no other order
    }

    [OrderFact]
    public void A_ranked_pair_that_the_mods_have_the_other_way_round_is_noted_once()
    {
        using var sb = new Sandbox();
        sb.AddMod("aa", "1.0.0", Line("aa"));
        sb.AddMod("bb", "1.0.0", """[ { "op": "lines", "file": "{game}/mods.txt", "add": ["bb"] }, { "op": "lines", "file": "{game}/more.txt", "add": ["bb"] } ]""", extra: """ "load_after": ["aa"] """);
        sb.AddMod("cc", "1.0.0", "[]", extra: """ "requires": ["aa"] """);
        sb.Manager.RankOver(Sandbox.Key, "aa", ["bb", "cc"]);
        var plan = sb.PlanFor("aa", "bb", "cc");
        Assert.Equal("aa is above bb in the mod priority, but bb is loaded after it: it says that it is loaded after aa.", Assert.Single(plan.Notes));
        Assert.Equal(2, plan.Order.Overruled.Count);      // the game is told of no order between a and c: only whoever asks for the order sees that
    }

    [OrderFact]
    public void Unranked_mods_record_no_places_where_the_first_one_wins()
    {
        (string Code, string All, IReadOnlyList<AppliedMod> Applied) Of(string rules, params string[] ranked)
        {
            using var sb = new Sandbox();
            sb.AddMod("loader", "1.0.0", "[]", extra: Everyone + $$""", "orders": { "x": { "wins": "{{rules}}" } } """);
            foreach (var id in new[] { "aa", "bb", "cc" }) AddPak(sb, id, "_" + id, Everyone + """, "requires": ["loader"] """);
            if (ranked.Length > 0) sb.Manager.RankOver(Sandbox.Key, ranked[0], ranked[1]);
            sb.Apply("loader", "aa", "bb", "cc");
            return (Fingerprint.Of(sb.State.Applied), Fingerprint.OfAll(sb.State.Applied), sb.State.Applied);
        }
        foreach (var rules in new[] { "first", "last" })
        {
            var plain = Of(rules);
            Assert.All(plain.Applied, a => Assert.Empty(a.ListOrder));
            Assert.Equal(plain.Code, Of(rules, "cc", "aa").Code);      // as they are anyway
            var turned = Of(rules, "aa", "cc");
            Assert.NotEqual(plain.Code, turned.Code);
            // cc, aa, bb: counted from the weakest, wherever the names run
            Assert.Equal([(1, 2), (2, 3), (3, 1)], turned.Applied.SelectMany(a => a.ListOrder).Select(p => (p.Should, p.Stands)));
        }
    }

    [OrderFact]
    public void Mods_that_only_meet_in_an_order_can_be_put_into_the_ranking()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "aa", "bb", "cc" }) AddPak(sb, id, "_" + id);
        sb.AddMod("ll", "1.0.0", Line("ll"));
        sb.AddMod("nn", "1.0.0", "[]");
        AddPak(sb, "off", "_off");
        sb.Apply("aa", "bb", "cc", "ll", "nn");
        List<string> Left() => [.. sb.Manager.Rankable(sb.Game).Select(m => m.Id)];
        Assert.Equal(["aa", "bb", "cc", "ll"], Left());
        // it goes where it stands already: adding alone changes nothing in the game
        foreach (var id in new[] { "cc", "aa", "bb" }) sb.Manager.Rank(sb.Game, id);
        Assert.Equal(["cc", "bb", "aa"], sb.Manager.Ranking(Sandbox.Key));
        Assert.Equal(["ll"], Left());
        Assert.True(sb.Manager.Plan(sb.Game).NothingToDo);
        sb.Manager.MoveRanked(Sandbox.Key, "aa", up: true);
        sb.Apply("aa", "bb", "cc", "ll", "nn");
        Assert.Equal(["001_bb.pak", "002_aa.pak", "003_cc.pak"], Mods(sb));
        sb.Manager.Rank(sb.Game, "aa");      // it has its place
        Assert.Equal(["cc", "aa", "bb"], sb.Manager.Ranking(Sandbox.Key));
        Assert.Throws<GdimmException>(() => sb.Manager.Rank(sb.Game, "not.there"));
    }

    // ---- big containers

    static byte[] Zip(int files, string text)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            for (var n = 0; n < files; n++)
            {
                using var stream = zip.CreateEntry($"d/{n}", CompressionLevel.NoCompression).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        return memory.ToArray();
    }

    static void AddZip(Sandbox sb, string id, byte[] data) => sb.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files/it", "to": "{game}/Paks/{{id}}.pak" } ]""", new() { ["files/it"] = data });
    static List<string> Inside(Plan plan) => [.. plan.Notes.Where(n => n.Contains("inside a container"))];

    [Fact]
    public void A_zip_with_too_many_entries_isnt_compared_and_lists_dont_pile_up()
    {
        using var sb = new Sandbox();
        AddZip(sb, "aa", Zip(200_001, "1"));
        AddZip(sb, "bb", Zip(3, "2"));
        Assert.Empty(Inside(sb.PlanFor("aa", "bb")));
        // what is under the limit is, with .NET's zip64 as well
        foreach (var id in new[] { "cc", "dd", "ee", "ff", "gg", "hh" }) AddZip(sb, id, Zip(150_000, id));
        Assert.Contains("cc and dd each have 150000 files of the same name inside a container (d/0, d/1, d/2, …)", Inside(sb.PlanFor("cc", "dd", "ee", "ff", "gg", "hh"))[0]);
        Assert.InRange(Containers.Held, 1, 24 * 1024 * 1024);
    }

    [Fact]
    public void A_container_that_takes_too_much_unpacking_is_looked_into_once_it_is_in_the_game()
    {
        using var sb = new Sandbox();
        AddZip(sb, "aa", Zip(2000, "one"));
        AddZip(sb, "bb", Zip(2000, "two"));
        var usual = Containers.MostUnpacked;
        try
        {
            Containers.MostUnpacked = 50_000;
            Assert.Empty(Inside(sb.PlanFor("aa")));
            var plan = sb.Apply("aa", "bb");
            Assert.Equal("{game}/Paks/aa.pak (from aa), {game}/Paks/bb.pak (from bb): too large to look into before they are in the game. Whether another mod has files of the same name inside a container is not known until then.", Assert.Single(Inside(plan)));
            Assert.Contains("aa and bb each have 2000 files of the same name", Assert.Single(Inside(sb.Manager.Plan(sb.Game))));
        }
        finally { Containers.MostUnpacked = usual; }
    }
}
