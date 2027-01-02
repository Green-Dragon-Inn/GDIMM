using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Mods that say something about the order can only be packed by a manager that knows it: before 0.9.5 these tests are skipped.</summary>
sealed class OrderFact : FactAttribute
{
    public OrderFact() => Skip = ModVersion.Parse(ManagerInfo.Version) < ModVersion.Parse(LoadOrder.Since) ? $"needs version {LoadOrder.Since} (-p:Version={LoadOrder.Since})" : null;
}

/// <summary>The one order of a game's mods, and how the game gets it: lines in a list, and numbers in the names of files.</summary>
public class OrderByTests
{
    const string Everyone = """ "multiplayer": "everyone" """;
    static string Line(string line) => $$"""[ { "op": "lines", "file": "{game}/mods.txt", "add": ["{{line}}"] } ]""";
    static string Pak(string name = "") => $$"""[ { "op": "copy", "from": "files/mod.pak", "to": "{game}/Paks/~mods/{order}_{{name}}P.pak", "order": "~mods" } ]""";
    static Dictionary<string, byte[]> Its(string text) => Sandbox.Files(("files/mod.pak", text));
    static void AddPak(Sandbox sb, string id, string extra = "") => sb.AddMod(id, "1.0.0", Pak(id + "_"), Its("pak of " + id), extra);

    static List<string> Paks(Sandbox sb) => !Directory.Exists(sb.PathOf("Paks/~mods")) ? [] : [.. Directory.EnumerateFileSystemEntries(sb.PathOf("Paks/~mods")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];
    static List<string> Folders(Sandbox sb) => [.. Directory.EnumerateDirectories(sb.GameDir, "*", SearchOption.AllDirectories).Select(d => Path.GetRelativePath(sb.GameDir, d)).Where(d => !d.StartsWith(".gdimm")).Order(StringComparer.Ordinal)];
    static List<string> OrderOf(Plan plan) => [.. plan.Order.Mods.Select(m => m.ModId)];

    static IEnumerable<T[]> Permutations<T>(T[] all) =>
        all.Length <= 1 ? [all] : all.SelectMany((first, i) => Permutations<T>([.. all.Take(i), .. all.Skip(i + 1)]).Select(rest => (T[])[first, .. rest]));

    /// <summary>A mod that is there and not in any file: for the order alone.</summary>
    static EnabledMod Mod(Sandbox sb, string id, string extra = "") => EnabledMod.Of(Package.Open(sb.ModFolder(id, "1.0.0", "[]", extra: extra)), null);
    static List<string> Order(IEnumerable<EnabledMod> mods, params string[] ranked) => [.. new LoadOrder(mods, ranked).Show([]).Mods.Select(m => m.ModId)];

    // ---- what the order is

    [OrderFact]
    public void Needs_come_first_then_what_the_mods_say_then_the_ranking_from_its_end_and_adding_order_never_counts()
    {
        using var sb = new Sandbox();
        EnabledMod[] mods =
        [
            Mod(sb, "a.top", """ "requires": ["y.lib"] """),
            Mod(sb, "b.first", """ "load_before": ["a.top", "not.there"] """),
            Mod(sb, "c.late", """ "load_after": ["z.base", "nor.this"] """),
            Mod(sb, "y.lib"),
            Mod(sb, "z.base"),
        ];
        foreach (var some in Permutations(mods))
        {
            Assert.Equal(["b.first", "y.lib", "a.top", "z.base", "c.late"], Order(some));
            // the highest of the ranking is loaded last; what the mods say is stronger
            Assert.Equal(["z.base", "c.late", "b.first", "y.lib", "a.top"], Order(some, "a.top", "b.first", "c.late"));
            Assert.Equal(["z.base", "c.late", "y.lib", "b.first", "a.top"], Order(some, "b.first", "y.lib", "a.top", "c.late"));
        }
        var shown = new LoadOrder(mods, ["b.first", "a.top"]).Show([]);
        Assert.Contains("b.first is above a.top in the mod priority, but a.top is loaded after it: b.first says that it is loaded before it.", Assert.Single(shown.Overruled));
        Assert.Equal("it needs y.lib", shown.Mods.Single(m => m.ModId == "a.top").Why);
        Assert.Equal("it says that it is loaded after z.base", shown.Mods.Single(m => m.ModId == "c.late").Why);
        Assert.Equal([shown.Mods[0].ModId, "a.top", "c.late"], shown.Mods.Where(m => m.Settled).Select(m => m.ModId));
    }

    [Fact]
    public void The_ranking_holds_for_every_pair_it_can_hold_for()
    {
        using var sb = new Sandbox();
        // "x" isn't ranked and needs the high one: that must not pull the high one in front of the low one
        EnabledMod[] mods = [Mod(sb, "a.x", """ "requires": ["m.high"] """), Mod(sb, "m.high"), Mod(sb, "z.low"), Mod(sb, "e.all", Everyone)];
        foreach (var some in Permutations(mods))
        {
            Assert.Equal(["e.all", "m.high", "a.x", "z.low"], Order(some));
            Assert.Equal(["e.all", "z.low", "m.high", "a.x"], Order(some, "m.high", "z.low"));
        }
        // the low one needs the high one: only that pair gives way
        EnabledMod[] three = [Mod(sb, "h1"), Mod(sb, "m1"), Mod(sb, "l1", """ "requires": ["h1"] """)];
        foreach (var some in Permutations(three)) Assert.Equal(["m1", "h1", "l1"], Order(some, "h1", "m1", "l1"));
        Assert.Equal("it is above m1 in the mod priority", new LoadOrder(three, ["h1", "m1", "l1"]).Show([]).Mods[1].Why);
    }

    [OrderFact]
    public void Mods_that_each_have_to_come_after_the_other_are_refused_by_name()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", "[]", extra: """ "load_after": ["c.mod"] """);
        sb.AddMod("b.mod", "1.0.0", "[]", extra: """ "requires": ["a.mod"] """);
        sb.AddMod("c.mod", "1.0.0", "[]", extra: """ "load_after": ["b.mod"] """);
        sb.AddMod("d.mod", "1.0.0", "[]", extra: """ "load_after": ["c.mod"] """);
        var problem = Assert.Single(sb.PlanFor("a.mod", "b.mod", "c.mod", "d.mod").Blocking);
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Equal(["a.mod", "b.mod", "c.mod"], problem.ModIds.Order());
        Assert.Equal("a.mod, c.mod and b.mod can't be put into one order: a.mod has to be loaded after c.mod, c.mod has to be loaded after b.mod, b.mod has to be loaded after a.mod.", problem.Message);
        Assert.Contains("Switch one of them off", problem.Fix);
        sb.Apply("a.mod", "b.mod", "d.mod");      // it switches nothing on, and without the third one there is no circle
    }

    [Fact]
    public void Two_mods_that_need_each_other_are_no_circle()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Line("A"), extra: """ "requires": ["b.mod"] """);
        sb.AddMod("b.mod", "1.0.0", Line("B"), extra: """ "requires": ["a.mod"] """);
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("B\nA\n", sb.Read("mods.txt"));      // as 0.9.4 wrote it
        Assert.All(sb.State.Applied, a => Assert.Empty(a.ListOrder));
    }

    // ---- lines

    [Fact]
    public void Lines_go_by_the_ranking_and_the_code_says_so_only_then()
    {
        (string Text, string Code, string All, string Report, IReadOnlyList<AppliedMod> Applied) Of(params string[] ranked)
        {
            using var sb = new Sandbox();
            sb.Write("mods.txt", "Game\n");
            foreach (var id in new[] { "a.mod", "b.mod" }) sb.AddMod(id, "1.0.0", Line(id[..1]), extra: Everyone);
            sb.AddMod("c.own", "1.0.0", Line("c"));
            sb.Apply("a.mod", "b.mod", "c.own");
            if (ranked.Length > 0) sb.Manager.RankOver(Sandbox.Key, ranked[0], [.. ranked.Skip(1)]);
            sb.Apply("a.mod", "b.mod", "c.own");
            sb.Restart();
            var got = (sb.Read("mods.txt"), Fingerprint.Of(sb.State.Applied), Fingerprint.OfAll(sb.State.Applied), sb.Manager.Report(sb.Game), sb.State.Applied);
            sb.Apply();
            Assert.Equal("Game\n", sb.Read("mods.txt"));
            return got;
        }
        var (plain, same, turned, own) = (Of(), Of("b.mod", "a.mod"), Of("a.mod", "b.mod"), Of("a.mod", "c.own"));
        Assert.Equal("Game\na\nb\nc\n", plain.Text);
        Assert.Equal((plain.Text, plain.Code, plain.All), (same.Text, same.Code, same.All));
        Assert.All(same.Applied, a => Assert.Empty(a.ListOrder));
        Assert.Equal("Game\nb\na\nc\n", turned.Text);
        Assert.NotEqual(plain.Code, turned.Code);
        Assert.Contains("lines in mods.txt are in another order here than there", Assert.Single(Fingerprint.Compare(plain.Applied, Fingerprint.ParseReport(turned.Report)!)));
        // a local mod that adds to a list of the others' counts like them, as ever
        Assert.Equal("Game\nc\na\nb\n", own.Text);
        Assert.NotEqual(plain.Code, own.Code);
        Assert.NotEqual(plain.All, own.All);
    }

    [OrderFact]
    public void Lines_go_by_load_after_in_every_order_of_adding()
    {
        var texts = new HashSet<string>();
        var codes = new HashSet<string>();
        foreach (var ids in Permutations<string>(["a.mod", "b.mod", "c.mod"]))
        {
            using var sb = new Sandbox();
            foreach (var id in ids) sb.AddMod(id, "1.0.0", Line(id[..1]), extra: Everyone + (id == "a.mod" ? """, "load_after": ["c.mod"] """ : ""));
            var on = new List<string>();
            foreach (var id in ids)
            {
                on.Add(id);
                sb.Apply([.. on]);
            }
            texts.Add(sb.Read("mods.txt"));
            codes.Add(Fingerprint.Of(sb.State.Applied));
        }
        Assert.Equal("c\na\nb\n", Assert.Single(texts));
        Assert.Single(codes);
    }

    [Fact]
    public void A_list_the_player_has_rearranged_stays_as_it_is_whatever_the_ranking_says()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "a.mod", "b.mod", "c.mod" }) sb.AddMod(id, "1.0.0", Line(id[..1]));
        sb.Apply("a.mod", "b.mod", "c.mod");
        sb.Write("mods.txt", "b\nc\na\n");
        sb.Apply("a.mod", "b.mod", "c.mod");
        sb.Manager.RankOver(Sandbox.Key, "b.mod", "a.mod");
        sb.Apply("a.mod", "b.mod", "c.mod");
        sb.Manager.RankOver(Sandbox.Key, "b.mod", "c.mod");
        var plan = sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.True(Assert.Single(plan.Order.Written).Arranged);
        Assert.Equal("b\nc\na\n", sb.Read("mods.txt"));
        sb.Apply();
        Assert.False(sb.Exists("mods.txt"));
    }

    // ---- names with a number

    [OrderFact]
    public void Files_are_numbered_in_the_order_and_renamed_when_it_changes()
    {
        using var sb = new Sandbox();
        sb.Write("Paks/game.pak", "the game's");
        var (before, folders) = (sb.Snapshot(), Folders(sb));
        foreach (var id in new[] { "a", "b", "c" }) AddPak(sb, id + ".mod");
        sb.Apply("a.mod", "c.mod");
        Assert.Equal(["001_a.mod_P.pak", "002_c.mod_P.pak"], Paks(sb));

        var plan = sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Equal(["001_a.mod_P.pak", "002_b.mod_P.pak", "003_c.mod_P.pak"], Paks(sb));
        Assert.Contains("another number", Assert.Single(plan.Changes, c => c.Kind == ChangeKind.Delete).Detail);
        Assert.Equal("pak of c.mod", sb.Read("Paks/~mods/003_c.mod_P.pak"));
        Assert.All(sb.State.Files.Values, f => Assert.Null(f.Original));      // no renamed file is taken for the player's

        sb.Manager.RankOver(Sandbox.Key, "a.mod", "c.mod");
        sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Equal(["001_c.mod_P.pak", "002_a.mod_P.pak", "003_b.mod_P.pak"], Paks(sb));
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
        Assert.Equal(folders, Folders(sb));
    }

    [OrderFact]
    public void Any_way_to_a_choice_of_mods_gives_the_same_files_as_a_fresh_install_of_it()
    {
        string[] ids = ["a1", "b1", "c1", "d1", "e1", "f1"];
        static void Add(Sandbox sb, string id)
        {
            // half of them have nothing but the number to tell their names apart: what was one mod's file becomes another's
            var install = id is "a1" or "c1" or "e1" ? Pak() : $$"""
                [ { "op": "copy", "from": "files", "to": "{game}/Paks/~mods/{order}_{{id}}", "order": "~mods" }, { "op": "lines", "file": "{game}/mods.txt", "add": ["{{id}}"] } ]
                """;
            sb.AddMod(id, "1.0.0", install, Sandbox.Files(("files/mod.pak", "pak of " + id), ("files/sub/more.txt", id)),
                id switch { "b1" => Everyone + """, "load_after": ["e1"] """, "c1" => """ "load_before": ["a1"] """, "d1" => """ "requires": ["f1"] """, "e1" or "f1" => Everyone, _ => "" });
        }
        using var sb = new Sandbox();
        sb.Write("mods.txt", "Game\n");
        sb.Write("Paks/game.pak", "the game's");
        var (before, folders) = (sb.Snapshot(), Folders(sb));
        foreach (var id in ids) Add(sb, id);
        var random = new Random(5);
        for (var round = 0; round < 25; round++)
        {
            if (random.Next(2) == 0)
            {
                var two = ids.OrderBy(_ => random.Next()).Take(2).ToArray();
                sb.Manager.RankOver(Sandbox.Key, two[0], two[1]);
            }
            var on = ids.Where(_ => random.Next(3) > 0).ToHashSet();
            if (on.Contains("d1")) on.Add("f1");
            sb.Apply([.. on]);

            using var fresh = new Sandbox();
            fresh.Write("mods.txt", "Game\n");
            fresh.Write("Paks/game.pak", "the game's");
            foreach (var id in ids.Reverse()) Add(fresh, id);
            var ranking = sb.Manager.Ranking(Sandbox.Key);
            for (var i = ranking.Count - 1; i > 0; i--) fresh.Manager.RankOver(Sandbox.Key, ranking[i - 1], ranking[i]);
            Assert.Equal(ranking, fresh.Manager.Ranking(Sandbox.Key));
            fresh.Apply([.. on]);
            Assert.Equal(fresh.Snapshot(), sb.Snapshot());
            Assert.Equal(Folders(fresh), Folders(sb));
            Assert.Equal(Fingerprint.Of(fresh.State.Applied), Fingerprint.Of(sb.State.Applied));
            Assert.Equal(Fingerprint.OfAll(fresh.State.Applied), Fingerprint.OfAll(sb.State.Applied));
        }
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
        Assert.Equal(folders, Folders(sb));
    }

    [OrderFact]
    public void Where_the_first_one_wins_the_numbers_run_the_other_way()
    {
        using var sb = new Sandbox();
        sb.AddMod("loader", "1.0.0", "[]", extra: """ "orders": { "~Mods": { "wins": "first", "width": 2 } } """);
        foreach (var id in new[] { "a.mod", "b.mod" }) AddPak(sb, id, """ "requires": ["loader"] """);
        sb.Manager.RankOver(Sandbox.Key, "a.mod", "b.mod");
        var plan = sb.Apply("loader", "a.mod", "b.mod");
        Assert.Equal(["01_a.mod_P.pak", "02_b.mod_P.pak"], Paks(sb));      // a.mod is the highest: the game finds it first
        Assert.Equal(["loader", "b.mod", "a.mod"], OrderOf(plan));
        Assert.False(Assert.Single(plan.Order.Written).LastWins);
    }

    [OrderFact]
    public void Two_mods_that_say_different_things_about_an_order_cant_be_on_together()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.loader", "1.0.0", "[]", extra: """ "orders": { "~mods": { "wins": "first" } } """);
        sb.AddMod("b.loader", "1.0.0", "[]", extra: """ "orders": { "~MODS": { "wins": "last" } } """);
        sb.AddMod("c.loader", "1.0.0", "[]", extra: """ "orders": { "~mods": { "width": 1 } } """);
        var problem = Assert.Single(sb.PlanFor("a.loader", "b.loader", "c.loader").Blocking);
        Assert.Equal("a.loader and b.loader say different things about the order '~mods', which one wins: the first, and the last.", problem.Message);
        for (var i = 0; i < 10; i++) AddPak(sb, "mod" + i);
        sb.Apply(["a.loader", "c.loader", .. Enumerable.Range(0, 9).Select(i => "mod" + i)]);      // what one says and the other doesn't is no quarrel
        Assert.Contains("10 mods are in the order '~mods', and its numbers have only 1 digit", Assert.Single(sb.PlanFor(["c.loader", .. Enumerable.Range(0, 10).Select(i => "mod" + i)]).Blocking).Message);
    }

    [OrderFact]
    public void A_file_that_is_there_under_a_numbered_name_is_never_replaced()
    {
        using var sb = new Sandbox();
        AddPak(sb, "a.mod");
        AddPak(sb, "b.mod");
        foreach (var text in new[] { "the player's", "pak of b.mod" })      // not even when it is the same: nobody would rename it later
        {
            sb.Write("Paks/~mods/002_b.mod_P.pak", text);
            var problem = Assert.Single(sb.PlanFor("a.mod", "b.mod").Blocking);
            Assert.Equal(ProblemKind.UnexpectedFiles, problem.Kind);
            Assert.Equal("{game}/Paks/~mods/002_b.mod_P.pak", Assert.Single(problem.Files!));
        }
        sb.Apply("b.mod");      // as the first one it has another name
        Assert.Equal(["001_b.mod_P.pak", "002_b.mod_P.pak"], Paks(sb));
        sb.Apply();
        Assert.Equal(["002_b.mod_P.pak"], Paks(sb));
    }

    [OrderFact]
    public void A_numbered_file_that_was_changed_or_deleted_outside_is_seen_when_it_is_renamed()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "a", "b", "c" }) AddPak(sb, id + ".mod");
        sb.Apply("b.mod", "c.mod");
        File.Delete(sb.PathOf("Paks/~mods/001_b.mod_P.pak"));
        sb.Write("Paks/~mods/002_c.mod_P.pak", "somebody's");
        var plan = sb.Apply("a.mod", "b.mod", "c.mod");
        Assert.Contains(plan.Notes, n => n.Contains("001_b.mod_P.pak is gone"));
        Assert.Contains(plan.Notes, n => n.Contains("002_c.mod_P.pak was changed outside GDIMM") && n.Contains("goes along as it is, to {game}/Paks/~mods/003_c.mod_P.pak"));
        Assert.Equal(["001_a.mod_P.pak", "002_b.mod_P.pak", "003_c.mod_P.pak"], Paks(sb));
        Assert.Empty(plan.Kept);
        Assert.Equal("somebody's", sb.Read("Paks/~mods/003_c.mod_P.pak"));
    }

    [OrderFact]
    public void Friends_with_another_ranking_get_other_codes_and_compare_says_why()
    {
        (string Code, string All, string Report, IReadOnlyList<AppliedMod> Applied) Of(string[] on, params string[] ranked)
        {
            using var sb = new Sandbox();
            foreach (var id in new[] { "a.mod", "b.mod" }) AddPak(sb, id, Everyone);
            AddPak(sb, "c.own");
            if (ranked.Length > 0) sb.Manager.RankOver(Sandbox.Key, ranked[0], [.. ranked.Skip(1)]);
            sb.Apply(on);
            sb.Restart();
            return (Fingerprint.Of(sb.State.Applied), Fingerprint.OfAll(sb.State.Applied), sb.Manager.Report(sb.Game), sb.State.Applied);
        }
        string[] both = ["a.mod", "b.mod"], all = ["a.mod", "b.mod", "c.own"];
        var (plain, turned) = (Of(both), Of(both, "a.mod", "b.mod"));
        Assert.Equal(plain.Code, Of(both, "b.mod", "a.mod").Code);      // ranked as they are anyway
        Assert.NotEqual(plain.Code, turned.Code);
        foreach (var (here, there) in new[] { (plain, turned), (turned, plain) })
            Assert.Equal("The mods in the order '~mods' are loaded in another order here than there. Set the same mod priority on both sides, then Apply.",
                Assert.Single(Fingerprint.Compare(here.Applied, Fingerprint.ParseReport(there.Report.Replace("\n", " "))!)));
        Assert.Empty(Fingerprint.Compare(turned.Applied, Fingerprint.ParseReport(Of(both, "a.mod", "b.mod").Report)!));
        // a local mod in the same order, wherever it stands, changes the numbers and not who comes before whom
        foreach (var with in new[] { Of(all), Of(all, "b.mod", "c.own", "a.mod"), Of(all, "a.mod", "c.own") }) Assert.Equal(plain.Code, with.Code);
        Assert.NotEqual(Of(all).All, Of(all, "a.mod", "c.own").All);
    }

    // ---- the package

    [OrderFact]
    public void What_a_mod_says_about_the_order_is_in_its_build_id_and_signatures_still_name_the_old_hash()
    {
        using var sb = new Sandbox();
        Package Of(string extra = "") => Package.Open(sb.ModFolder("a.mod", "1.0.0", "[]", extra: extra));
        var plain = Of();
        Assert.Equal(plain.ContentHash[..8], plain.ContentId);
        Assert.Equal(plain.ContentId, Of(""" "load_after": [], "orders": {} """).ContentId);
        var ids = new[] { Of(""" "load_after": ["bb"] """), Of(""" "load_before": ["bb"] """), Of(""" "orders": { "x": { "wins": "first" } } """), Of(""" "orders": { "x": { "wins": "last" } } """), plain };
        Assert.Equal(ids.Length, ids.Select(p => p.ContentId).Distinct().Count());
        Assert.All(ids, p => Assert.Equal(plain.ContentHash, p.ContentHash));      // what an older manager works out, so it can say what it needs
    }

    [OrderFact]
    public void Makers_are_told_what_cant_work()
    {
        using var sb = new Sandbox();
        string Said(string install, string extra = "") => Assert.Throws<GdimmException>(() => Package.Open(sb.ModFolder("a.mod", "1.0.0", install, Its("x"), extra))).Message;
        static string Copy(string to, string more) => $$"""[ { "op": "copy", "from": "files/mod.pak", "to": "{{to}}"{{more}} } ]""";
        const string By = """, "order": "~mods" """;
        Assert.Contains("needs {order} once", Said(Copy("{game}/a.pak", By)));
        Assert.Contains("needs {order} once", Said(Copy("{game}/{order}/{order}.pak", By)));
        Assert.Contains("say which order the number is from", Said(Copy("{game}/{order}.pak", "")));
        Assert.Contains("must be a name of letters", Said(Copy("{game}/{order}.pak", """, "order": "my mods" """)));
        Assert.Contains("reserved name", Said(Copy("{game}/COM{order}.pak", By)));
        Assert.Contains("doesn't go with \"mode\": \"config\"", Said(Copy("{game}/{order}.pak", By + """, "mode": "config" """)));
        Assert.Contains("doesn't go with \"expect\"", Said(Copy("{game}/{order}.pak", By + """, "expect": ["absent"] """)));
        Assert.Contains("must be \"last\"", Said("[]", """ "orders": { "x": { "wins": "highest" } } """));
        Assert.Contains("1 to 6", Said("[]", """ "orders": { "x": { "width": 0 } } """));
        Assert.Contains("Did you mean 'width'?", Said("[]", """ "orders": { "x": { "widht": 2 } } """));
        Assert.Contains("names the mod itself", Said("[]", """ "load_after": ["a.mod"] """));
        Assert.Contains("is in load_after and in load_before", Said("[]", """ "load_after": ["b.mod"], "load_before": ["b.mod"] """));
        Assert.Contains("always loaded before it", Said("[]", """ "requires": ["b.mod"], "load_before": ["b.mod"] """));
        foreach (var (install, extra, what) in new[] { ("[]", """ "load_after": ["b.mod"], """, "load_after"), ("[]", """ "load_before": ["b.mod"], """, "load_before"), ("[]", """ "orders": { "x": {} }, """, "orders"), (Pak(), "", "order") })
            Assert.Contains($"the mod uses \"{what}\"", Said(install, extra + """ "min_manager": "0.9.3" """));
    }

    // ---- from an older manager

    [OrderFact]
    public void A_mod_that_had_a_fixed_name_gets_a_number_with_its_next_version()
    {
        using var sb = new Sandbox();
        sb.Write("Paks/~mods/own.pak", "the player's");
        var before = sb.Snapshot();
        foreach (var id in new[] { "a.mod", "b.mod" })
            sb.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files/mod.pak", "to": "{game}/Paks/~mods/{{id}}_P.pak" }, { "op": "lines", "file": "{game}/mods.txt", "add": ["{{id}}"] } ]""", Its("pak of " + id), Everyone);
        sb.Apply("a.mod", "b.mod");
        var code = Fingerprint.Of(sb.State.Applied);
        sb.Write(".gdimm/state.json", sb.Read(".gdimm/state.json").Replace($"\"manager\": \"{ManagerInfo.Version}\"", "\"manager\": \"0.9.4\""));
        sb.Restart();
        Assert.True(sb.PlanFor("a.mod", "b.mod").NothingToDo);
        Assert.Equal(code, Fingerprint.Of(sb.State.Applied));

        sb.AddMod("a.mod", "1.1.0", Pak("a.mod_"), Its("pak of a.mod"), Everyone);
        var plan = sb.Apply("a.mod", "b.mod");
        Assert.Equal(["001_a.mod_P.pak", "b.mod_P.pak", "own.pak"], Paks(sb));
        Assert.Equal("", Assert.Single(plan.Changes, c => c.Kind == ChangeKind.Delete).Detail);
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }
}
