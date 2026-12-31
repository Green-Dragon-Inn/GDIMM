using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Whose is used when mods bring the same thing differently: the player's ranking, and a mod's own "overrides".</summary>
public class RankTests
{
    const string Everyone = """ "multiplayer": "everyone" """;
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    static string Over(params string[] ids) => $""" "overrides": [ {string.Join(", ", ids.Select(i => $"\"{i}\""))} ] """;

    static string Ini(string key, string value) => $$$"""[ { "op": "ini", "file": "{game}/mod.ini", "set": { "S": { "{{{key}}}": "{{{value}}}" } } } ]""";

    static string Join(params string[] installs) => "[" + string.Join(",", installs.Select(i => i.Trim()[1..^1])) + "]";

    static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in entries)
            {
                using var data = zip.CreateEntry(name).Open();
                data.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    static string EntryText(Sandbox sb, string name)
    {
        using var zip = ZipFile.OpenRead(sb.PathOf("data.zip"));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    /// <summary>A mod that brings shared.txt with its own id in it, and one file more.</summary>
    static void Whole(Sandbox sb, string id, string extra = "") =>
        sb.AddMod(id, "1.0.0", CopyAll, Sandbox.Files(("files/shared.txt", id), ($"files/{id}.txt", "own")), extra);

    static Problem Refused(Sandbox sb, params string[] ids)
    {
        var plan = sb.PlanFor(ids);
        Assert.False(plan.CanApply);
        return Assert.Single(plan.Blocking);
    }

    static void Rank(Sandbox sb, params string[] ids)
    {
        foreach (var id in sb.Manager.Ranking(Sandbox.Key)) sb.Manager.Unrank(Sandbox.Key, id);
        for (var i = 1; i < ids.Length; i++) sb.Manager.RankOver(Sandbox.Key, ids[i - 1], ids[i]);
        Assert.Equal(ids, sb.Manager.Ranking(Sandbox.Key));
    }

    static AppliedMod Applied(Sandbox sb, string id) => sb.State.Applied.Single(a => a.Id == id);

    // ---- the list

    [Fact]
    public void A_wins_over_B_changes_as_little_of_the_list_as_it_can()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "a.a", "b.b", "c.c", "d.d" }) Whole(sb, id);
        void Over(string winner, string loser, params string[] then)
        {
            sb.Manager.RankOver(Sandbox.Key, winner, loser);
            Assert.Equal(then, sb.Manager.Ranking(Sandbox.Key));
        }
        Over("a.a", "b.b", "a.a", "b.b");
        Over("c.c", "b.b", "a.a", "c.c", "b.b");             // only the loser was in it
        Over("a.a", "d.d", "a.a", "d.d", "c.c", "b.b");      // only the winner was
        Over("a.a", "b.b", "a.a", "d.d", "c.c", "b.b");      // so already
        Over("b.b", "d.d", "a.a", "b.b", "d.d", "c.c");      // the wrong way round
        sb.Manager.MoveRanked(Sandbox.Key, "d.d", up: true);
        sb.Manager.MoveRanked(Sandbox.Key, "a.a", up: false);
        sb.Manager.MoveRanked(Sandbox.Key, "d.d", up: true);
        sb.Manager.MoveRanked(Sandbox.Key, "c.c", up: false);
        Assert.Equal(["d.d", "a.a", "b.b", "c.c"], sb.Manager.Ranking(Sandbox.Key));
        sb.Manager.Unrank(Sandbox.Key, "a.a");
        sb.Restart();
        Assert.Equal(["d.d", "b.b", "c.c"], sb.Manager.Ranking(Sandbox.Key));
        Assert.Throws<GdimmException>(() => sb.Manager.Unrank(Sandbox.Key, "a.a"));
        Assert.Throws<GdimmException>(() => sb.Manager.RankOver(Sandbox.Key, "a.a", "a.a"));
        Assert.Throws<GdimmException>(() => sb.Manager.RankOver(Sandbox.Key, "a.a", "nobody"));
    }

    // ---- who wins

    [Fact]
    public void Two_mods_conflict_until_they_are_ranked()
    {
        using var sb = new Sandbox();
        var before = sb.Snapshot();
        Whole(sb, "a.mod");
        Whole(sb, "b.mod");
        Whole(sb, "c.mod");
        var problem = Refused(sb, "a.mod", "b.mod");
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Equal("b.mod and a.mod both install the same files, with different contents", problem.Message);
        Assert.Equal(["a.mod", "b.mod"], problem.CanWin.Order());
        Assert.Contains("choose whose is used", PlanReport.Problems(sb.PlanFor("a.mod", "b.mod")));

        Rank(sb, "b.mod", "a.mod");
        var plan = sb.Apply("a.mod", "b.mod");
        Assert.Equal("b.mod", sb.Read("shared.txt"));
        Assert.True(sb.Exists("a.mod.txt"));      // the rest of the loser is in
        Assert.Equal("b.mod is above a.mod in the mod priority: its own is used and a.mod's is left out for 1 file (shared.txt).", Assert.Single(plan.Notes));
        Assert.Equal(["a.mod"], Applied(sb, "b.mod").WinsOver);
        Assert.Empty(Applied(sb, "a.mod").WinsOver);

        // one that isn't ranked stays a conflict with either
        Assert.Contains("c.mod", Refused(sb, "a.mod", "b.mod", "c.mod").ModIds);
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void With_three_mods_the_next_one_wins_when_the_winner_is_switched_off_or_removed()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "a.mod", "b.mod", "c.mod" }) Whole(sb, id);
        Rank(sb, "b.mod", "c.mod", "a.mod");
        Assert.Equal(2, sb.Apply("a.mod", "b.mod", "c.mod").Notes.Count);
        Assert.Equal("b.mod", sb.Read("shared.txt"));
        Assert.Equal(["a.mod", "c.mod"], Applied(sb, "b.mod").WinsOver);
        Assert.Empty(Applied(sb, "c.mod").WinsOver);

        sb.Apply("a.mod", "c.mod");
        Assert.Equal("c.mod", sb.Read("shared.txt"));
        sb.Manager.Remove(Sandbox.Key, "b.mod");
        Assert.Equal(["c.mod", "a.mod"], sb.Manager.Ranking(Sandbox.Key));
        sb.Apply("a.mod");
        Assert.Equal("a.mod", sb.Read("shared.txt"));
        sb.Manager.Remove(Sandbox.Key, "c.mod");
        Assert.Equal(["a.mod"], sb.Manager.Ranking(Sandbox.Key));
    }

    [Fact]
    public void Ini_keys_are_won_one_by_one_and_another_mods_change_stays()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\nA=0\nB=0\nC=0\n");
        sb.AddMod("a.mod", "1.0.0", Join(Ini("Fov", "90"), Ini("A", "1")));
        sb.AddMod("b.mod", "1.0.0", Join(Ini("fov", "120"), Ini("B", "1")));
        sb.AddMod("c.mod", "1.0.0", Ini("C", "1"));
        Assert.Equal(2, Refused(sb, "a.mod", "b.mod", "c.mod").CanWin.Count);
        Rank(sb, "a.mod", "b.mod");
        var note = Assert.Single(sb.Apply("a.mod", "b.mod", "c.mod").Notes);
        Assert.Contains("for 1 setting (mod.ini: [S] Fov)", note);
        Assert.Equal("[S]\nFov=90\nA=1\nB=1\nC=1\n", sb.Read("mod.ini"));
        Rank(sb, "b.mod", "a.mod");
        sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Contains("=120", sb.Read("mod.ini"));
        sb.Apply();
        Assert.Equal("[S]\nFov=60\nA=0\nB=0\nC=0\n", sb.Read("mod.ini"));
    }

    [Fact]
    public void The_ranking_is_stronger_than_the_order_that_requires_gives_and_agreeing_with_it_changes_nothing()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.AddMod("z.base", "1.0.0", Ini("Fov", "90"));
        sb.AddMod("a.tweak", "1.0.0", Ini("Fov", "120"), extra: """ "requires": [ "z.base" ] """);
        sb.Apply("a.tweak", "z.base");
        var code = Fingerprint.OfAll(sb.State.Applied);
        Rank(sb, "a.tweak", "z.base");
        Assert.True(sb.PlanFor("a.tweak", "z.base").NothingToDo);
        Rank(sb, "z.base", "a.tweak");
        sb.Apply("a.tweak", "z.base");
        Assert.Contains("Fov=90", sb.Read("mod.ini"));
        Assert.NotEqual(code, Fingerprint.OfAll(sb.State.Applied));
    }

    [Fact]
    public void Archive_entries_that_are_replaced_or_added_can_be_won()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("data.zip", Zip(("a.txt", "stock a"), ("b.txt", "stock b")));
        string Entries(string a, string more) => $$"""
            [ { "op": "archive", "file": "{game}/data.zip", "replace": [ { "entry": "a.txt", "from": "f.txt"{{a}} }{{more}} ], "add": [ { "entry": "new.txt", "from": "f.txt" } ] } ]
            """;
        foreach (var id in new[] { "a.mod", "c.mod" }) sb.AddMod(id, "1.0.0", Entries("", ""), Sandbox.Files(("f.txt", id)));
        sb.AddMod("b.mod", "1.0.0", Entries("", """, { "entry": "b.txt", "from": "f.txt" }"""), Sandbox.Files(("f.txt", "b.mod")));
        sb.AddMod("d.merged", "1.0.0", """[ { "op": "archive", "file": "{game}/data.zip", "replace": [ { "entry": "a.txt", "from": "f.txt", "overrides": [ "a.mod" ] } ] } ]""", Sandbox.Files(("f.txt", "merged")));
        Assert.Equal(2, Refused(sb, "a.mod", "b.mod").CanWin.Count);
        Rank(sb, "a.mod", "c.mod", "b.mod");
        var plan = sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Equal(("a.mod", "b.mod", "a.mod"), (EntryText(sb, "a.txt"), EntryText(sb, "b.txt"), EntryText(sb, "new.txt")));
        Assert.Equal(2, plan.Notes.Count);
        Assert.Contains("for 2 archive entries (data.zip: a.txt, data.zip: new.txt)", plan.Notes[0]);

        // an entry that says it contains the other's stays the stronger word
        Rank(sb, "a.mod", "d.merged");
        sb.Apply("a.mod", "d.merged");
        Assert.Equal("merged", EntryText(sb, "a.txt"));
        Assert.All(sb.State.Applied, a => Assert.Empty(a.WinsOver));
    }

    sealed class Joiner : IFileBuilder
    {
        public IReadOnlyList<string> Builds => ["join"];
        public BuildPlan Plan(string name, BuildJob job) => new(["all.pak"], []);
        public void Build(string name, BuildJob job, IBuildOutput output)
        {
            using var all = output.Create("all.pak");
            foreach (var file in job.Files)
            {
                using var data = file.Open();
                data.CopyTo(all);
            }
        }
    }

    [Fact]
    public void Files_given_to_a_plugin_can_be_won_and_the_plugin_builds_again()
    {
        using var sb = new Sandbox();
        sb.Manager.TestBuilders = (_, _) => (new Joiner(), "x");
        const string give = """[ { "op": "build", "with": "test.support/join", "from": "files" } ]""";
        sb.AddMod("a.mod", "1.0.0", give, Sandbox.Files(("files/face.tex", "A")), Everyone);
        sb.AddMod("b.mod", "1.0.0", give, Sandbox.Files(("files/Face.tex", "B"), ("files/hair.tex", "b")), Everyone);
        sb.AddMod("l.mod", "1.0.0", give, Sandbox.Files(("files/face.tex", "L")));
        Assert.Equal(["a.mod", "b.mod"], Refused(sb, "a.mod", "b.mod").CanWin.Order());
        Rank(sb, "a.mod", "b.mod");
        Assert.Contains("for 1 file (face.tex)", Assert.Single(sb.Apply("a.mod", "b.mod").Notes));
        Assert.Equal("Ab", sb.Read("all.pak"));
        var code = Fingerprint.Of(sb.State.Applied);
        Rank(sb, "b.mod", "a.mod");
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("Bb", sb.Read("all.pak"));
        Assert.NotEqual(code, Fingerprint.Of(sb.State.Applied));
        Assert.Equal(["b.mod"], sb.State.Files["game:all.pak"].Owners);      // nothing of a.mod is in it

        // all that everyone's mod gave was won by a local one, which counts then
        Rank(sb, "l.mod", "a.mod");
        sb.Apply("a.mod", "l.mod");
        Assert.Equal("L", sb.Read("all.pak"));
        Assert.Equal(["a.mod"], Applied(sb, "l.mod").ChangesFilesOf);
    }

    // ---- what no ranking settles

    [Fact]
    public void What_isnt_one_value_against_another_stays_refused()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("game.exe", new byte[4096]);
        string Patch(string hex) => $$"""[ { "op": "patch", "file": "{game}/game.exe", "bytes": [ { "offset": 10, "old": "0000", "new": "{{hex}}" } ] } ]""";
        void Delta(string id, byte value)
        {
            var to = new byte[4096];
            to[7] = value;
            sb.AddMod(id, "1.0.0", """[ { "op": "delta", "file": "{game}/game.exe", "patch": "exe.gdelta" } ]""", new() { ["exe.gdelta"] = Core.Delta.Create(new byte[4096], to) });
        }
        sb.AddMod("a.patch", "1.0.0", Patch("9090"));
        sb.AddMod("b.patch", "1.0.0", Patch("cccc"));
        Delta("a.delta", 1);
        Delta("b.delta", 2);
        sb.AddMod("a.put", "1.0.0", CopyAll, Sandbox.Files(("files/x.txt", "x")));
        sb.AddMod("b.rem", "1.0.0", """[ { "op": "remove", "file": "{game}/x.txt" } ]""");
        sb.Write("x.txt", "stock");
        foreach (var (one, other) in new[] { ("a.patch", "b.patch"), ("a.delta", "b.delta"), ("a.put", "b.rem") })
            foreach (var ranking in new[] { new[] { one, other }, [other, one] })
            {
                Rank(sb, ranking);
                var problem = Refused(sb, one, other);
                Assert.Equal(ProblemKind.Conflict, problem.Kind);
                Assert.Empty(problem.CanWin);
            }
    }

    [Fact]
    public void A_mod_that_changes_the_file_it_brings_cant_lose_it_but_can_win()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.plain", "1.0.0", CopyAll, Sandbox.Files(("files/mod.ini", "[S]\nFov=1\n")));
        sb.AddMod("b.edits", "1.0.0", Join(CopyAll, Ini("Fov", "90")), Sandbox.Files(("files/mod.ini", "[S]\nFov=2\nMine=1\n")));
        Assert.Equal(["b.edits"], Refused(sb, "a.plain", "b.edits").CanWin);
        Rank(sb, "a.plain", "b.edits");
        var problem = Refused(sb, "a.plain", "b.edits");
        Assert.Contains("b.edits has more steps for them", problem.Message);
        Assert.Equal(["b.edits"], problem.CanWin);
        sb.Manager.RankOver(Sandbox.Key, "b.edits", "a.plain");
        sb.Apply("a.plain", "b.edits");
        Assert.Equal("[S]\nFov=90\nMine=1\n", sb.Read("mod.ini"));
    }

    [Fact]
    public void A_program_that_lost_doesnt_make_the_winners_file_one()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Whole(sb, "a.mod");
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}", "executable": true } ]""", Sandbox.Files(("files/shared.txt", "b.mod")));
        Rank(sb, "a.mod", "b.mod");
        sb.Apply("a.mod", "b.mod");
        Assert.False(File.GetUnixFileMode(sb.PathOf("shared.txt")).HasFlag(UnixFileMode.UserExecute));
        Rank(sb, "b.mod", "a.mod");
        sb.Apply("a.mod", "b.mod");
        Assert.True(File.GetUnixFileMode(sb.PathOf("shared.txt")).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void Two_ids_of_one_game_keep_their_rankings_one_after_the_other()
    {
        using var sb = new Sandbox();
        Whole(sb, "a.mod");
        Whole(sb, "b.mod");
        Rank(sb, "b.mod", "a.mod");
        Assert.Equal("game:another", sb.Manager.MarkSame(Sandbox.Key, "game:another"));
        Assert.Equal(["b.mod", "a.mod"], sb.Manager.Ranking(Sandbox.Key));
    }

    // ---- what the author declares

    [Fact]
    public void A_mod_that_overrides_others_wins_without_a_ranking_and_the_ranking_is_stronger()
    {
        using var sb = new Sandbox();
        Whole(sb, "a.mod");
        Whole(sb, "b.mod");
        Whole(sb, "c.patch", Over("a.mod", "b.mod"));
        Whole(sb, "d.mod", Over("e.mod"));
        Whole(sb, "e.mod", Over("d.mod"));
        // a patch for two mods that don't go together without it
        Refused(sb, "a.mod", "b.mod");
        var plan = sb.Apply("a.mod", "b.mod", "c.patch");
        Assert.Equal("c.patch", sb.Read("shared.txt"));
        Assert.Contains("c.patch is made to go over a.mod: its own is used", plan.Notes[0]);
        Assert.Equal(["a.mod", "b.mod"], Applied(sb, "c.patch").WinsOver);

        Rank(sb, "a.mod", "c.patch");
        sb.Apply("a.mod", "c.patch");
        Assert.Equal("a.mod", sb.Read("shared.txt"));
        // each over the other is nobody's word
        Assert.Equal(2, Refused(sb, "d.mod", "e.mod").CanWin.Count);
    }

    [Fact]
    public void Mods_that_override_each_other_in_a_circle_are_a_conflict_that_a_ranking_ends()
    {
        using var sb = new Sandbox();
        Whole(sb, "a.mod", Over("b.mod"));
        Whole(sb, "b.mod", Over("c.mod"));
        Whole(sb, "c.mod", Over("a.mod"));
        for (var asked = 0; !sb.PlanFor("a.mod", "b.mod", "c.mod").CanApply; asked++)
        {
            Assert.True(asked < 3);
            var problem = Refused(sb, "a.mod", "b.mod", "c.mod");
            sb.Manager.RankOver(Sandbox.Key, problem.CanWin[0], problem.ModIds.Single(id => id != problem.CanWin[0]));
        }
        sb.Apply("a.mod", "b.mod", "c.mod");
    }

    [Fact]
    public void The_key_is_known_and_its_mistakes_are_named_to_the_maker()
    {
        using var sb = new Sandbox();
        string Try(string extra) => Assert.Throws<GdimmException>(() => Whole(sb, "a.mod", extra)).Message;
        Assert.Contains("Did you mean 'overrides'?", Try(""" "override": [ "b.mod" ] """));
        Assert.Contains("must be a list", Try(""" "overrides": "b.mod" """));
        Assert.Contains("overrides names the mod itself", Try(Over("a.mod")));
        Assert.Contains("overrides names 'B mod'", Try(Over("B mod")));
    }

    // ---- the fingerprint

    [Fact]
    public void Codes_stay_when_nothing_is_contested_and_differ_when_another_mod_wins()
    {
        using var sb = new Sandbox();
        sb.AddMod("sim.mod", "1.0.0", CopyAll, Sandbox.Files(("files/sim.dll", "sim")), Everyone);
        sb.AddMod("ui.mod", "1.0.0", CopyAll, Sandbox.Files(("files/ui.dll", "ui")));
        sb.Apply("sim.mod", "ui.mod");
        var (code, all) = (Fingerprint.Of(sb.State.Applied), Fingerprint.OfAll(sb.State.Applied));
        Assert.Equal(("E98E-3C41", "C324-6AC9"), (code, all));
        Rank(sb, "sim.mod", "ui.mod");
        Assert.True(sb.PlanFor("sim.mod", "ui.mod").NothingToDo);

        Whole(sb, "a.mod", Everyone);
        Whole(sb, "b.mod", Everyone);
        Rank(sb, "a.mod", "b.mod");
        sb.Apply("a.mod", "b.mod");
        var here = sb.State.Applied;
        Rank(sb, "b.mod", "a.mod");
        sb.Apply("a.mod", "b.mod");
        var there = sb.State.Applied;
        Assert.NotEqual(Fingerprint.Of(here), Fingerprint.Of(there));
        Assert.NotEqual(Fingerprint.OfAll(here), Fingerprint.OfAll(there));

        var report = Fingerprint.Report("Game", there);
        Assert.Contains("b.mod's files are used over those of: a.mod", report);
        // as it comes out of a chat, on one line
        var parsed = Fingerprint.ParseReport(report.Replace("\n", " "))!;
        Assert.Contains("here a.mod wins over b.mod, there b.mod wins over a.mod.", Assert.Single(Fingerprint.Compare(here, parsed)));
        Assert.Empty(Fingerprint.Compare(there, parsed));
    }

    [Fact]
    public void A_local_mod_that_wins_over_one_that_everyone_needs_counts_and_one_that_loses_doesnt()
    {
        using var sb = new Sandbox();
        Whole(sb, "sim.mod", Everyone);
        Whole(sb, "ui.mod");
        sb.Apply("sim.mod");
        var alone = sb.State.Applied;
        Rank(sb, "sim.mod", "ui.mod");
        sb.Apply("sim.mod", "ui.mod");
        var loses = sb.State.Applied;
        Assert.Equal(Fingerprint.Of(alone), Fingerprint.Of(loses));      // a friend without ui.mod has the same files of sim.mod
        Assert.NotEqual(Fingerprint.OfAll(alone), Fingerprint.OfAll(loses));
        Assert.Empty(Fingerprint.Compare(alone, Fingerprint.ParseReport(Fingerprint.Report("Game", loses))!));

        Rank(sb, "ui.mod", "sim.mod");
        sb.Apply("sim.mod", "ui.mod");
        var wins = sb.State.Applied;
        Assert.Equal(["sim.mod"], wins.Single(a => a.Id == "ui.mod").ChangesFilesOf);
        Assert.Contains("ui.mod's files are used over those of: sim.mod", Fingerprint.Report("Game", wins));
        Assert.NotEqual(Fingerprint.Of(alone), Fingerprint.Of(wins));
        var differences = Fingerprint.Compare(loses, Fingerprint.ParseReport(Fingerprint.Report("Game", wins))!);
        Assert.Contains(differences, d => d.Contains("here sim.mod wins over ui.mod, there ui.mod wins over sim.mod"));
        Assert.Equal("They have ui.mod 1.0.0, which changes files of sim.mod; you don't.", Assert.Single(Fingerprint.Compare(alone, Fingerprint.ParseReport(Fingerprint.Report("Game", wins))!)));
    }

    [Fact]
    public void A_record_without_the_new_field_is_read_as_nothing_won()
    {
        using var sb = new Sandbox();
        Whole(sb, "a.mod");
        Whole(sb, "b.mod");
        sb.Apply("a.mod");
        var file = Path.Combine(sb.GameDir, ".gdimm", "state.json");
        void Strip()
        {
            var root = JsonNode.Parse(File.ReadAllText(file))!;
            foreach (var mod in root["applied"]!.AsArray()) Assert.True(mod!.AsObject().Remove("wins_over"));
            File.WriteAllText(file, root.ToJsonString());
        }
        Strip();
        Assert.True(sb.PlanFor("a.mod").NothingToDo);
        Rank(sb, "a.mod", "b.mod");
        sb.Apply("a.mod", "b.mod");
        Strip();
        Assert.All(sb.State.Applied, a => Assert.Empty(a.WinsOver));
        var plan = sb.PlanFor("a.mod", "b.mod");
        Assert.False(plan.NothingToDo);
        Assert.Empty(plan.Changes);
    }
}
