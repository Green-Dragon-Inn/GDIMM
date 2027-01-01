using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What an agent found who built sixty small mods that get in each other's way: the priority, and what is said about it.</summary>
public class Rank2Tests
{
    const string Everyone = """ "multiplayer": "everyone" """;
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    static string Ini(string value) => $$$"""[ { "op": "ini", "file": "{game}/mod.ini", "set": { "S": { "Fov": "{{{value}}}" } } } ]""";

    static void Lib(Sandbox sb, string id, string? text = null, string extra = "", string file = "lib.dll") =>
        sb.AddMod(id, "1.0.0", CopyAll, Sandbox.Files(("files/" + file, text ?? id)), extra);

    static Problem Asked(Sandbox sb, params string[] ids)
    {
        var plan = sb.PlanFor(ids);
        Assert.False(plan.CanApply);
        return plan.Blocking.First(p => p.Choices.Count > 0);
    }

    static void Use(Sandbox sb, Problem asked, string id) => sb.Manager.RankOver(Sandbox.Key, id, asked.Choices.Single(c => c.ModId == id).Over);

    static void Rank(Sandbox sb, params string[] ids)
    {
        foreach (var id in sb.Manager.Ranking(Sandbox.Key)) sb.Manager.Unrank(Sandbox.Key, id);
        for (var i = 1; i < ids.Length; i++) sb.Manager.RankOver(Sandbox.Key, ids[i - 1], ids[i]);
        Assert.Equal(ids, sb.Manager.Ranking(Sandbox.Key));
    }

    static AppliedMod Applied(Sandbox sb, string id) => sb.State.Applied.Single(a => a.Id == id);

    static (int Code, string Said) Cli(Sandbox sb, params string[] args)
    {
        var (output, error, home, text) = (Console.Out, Console.Error, Environment.GetEnvironmentVariable("GDIMM_HOME"), new StringWriter());
        Console.SetOut(text);
        Console.SetError(text);
        Environment.SetEnvironmentVariable("GDIMM_HOME", sb.Manager.Home);
        try { return ((int)Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [args])!, text.ToString()); }
        finally
        {
            Environment.SetEnvironmentVariable("GDIMM_HOME", home);
            Console.SetOut(output);
            Console.SetError(error);
        }
    }

    static IEnumerable<string[]> Orders(string[] of) => of.Length == 1 ? [of] : of.SelectMany(first => Orders([.. of.Where(x => x != first)]).Select(rest => (string[])[first, .. rest]));

    // ---- 1: "use X's" means that X's is used

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Whose_is_chosen_last_is_used_in_whatever_order_the_questions_came(int count)
    {
        string[] all = [.. new[] { "lib.a", "lib.b", "lib.c", "lib.d" }.Take(count)];
        using var sb = new Sandbox();
        foreach (var id in all) Lib(sb, id);
        // the mods are switched on one after the other, and each time the newest one is chosen: the reported sequence
        foreach (var order in Orders(all))
        {
            foreach (var id in sb.Manager.Ranking(Sandbox.Key)) sb.Manager.Unrank(Sandbox.Key, id);
            for (var on = 2; on <= count; on++)
            {
                var asked = Asked(sb, order[..on]);
                Assert.Equal(order[..on].Order(), asked.ModIds.Order());
                Assert.Equal(order[..on].Order(), asked.CanWin.Order());
                Use(sb, asked, order[on - 1]);
                var plan = sb.Apply(order[..on]);
                Assert.Equal(order[on - 1], sb.Read("lib.dll"));
                Assert.Equal(on - 1, plan.Notes.Count);
                Assert.All(plan.Notes, n => Assert.StartsWith(order[on - 1] + " is above ", n));
            }
        }
        // all at once: one question, one answer
        foreach (var chosen in all)
        {
            foreach (var id in sb.Manager.Ranking(Sandbox.Key)) sb.Manager.Unrank(Sandbox.Key, id);
            Use(sb, Asked(sb, all), chosen);
            sb.Apply(all);
            Assert.Equal(chosen, sb.Read("lib.dll"));
        }
    }

    [Fact]
    public void The_question_names_all_of_them()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "lib.a", "lib.b", "lib.c" }) Lib(sb, id);
        Rank(sb, "lib.b", "lib.a");
        Assert.Equal("lib.a, lib.b and lib.c install the same files, with different contents: lib.dll", PlanReport.Question(Asked(sb, "lib.a", "lib.b", "lib.c")));
        Assert.Equal("A, B, C and 2 others", PlanReport.Names(["A", "B", "C", "D", "E"]));
    }

    [Fact]
    public void A_setting_an_archive_entry_and_a_third_mods_place_follow_the_same_rule()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.AddMod("i.a", "1.0.0", Ini("70"));
        sb.AddMod("i.b", "1.0.0", Ini("80"));
        sb.AddMod("i.c", "1.0.0", Ini("90"));
        Rank(sb, "i.b", "i.a");
        var asked = Asked(sb, "i.a", "i.b", "i.c");
        Assert.Equal(["i.a", "i.b", "i.c"], asked.CanWin.Order());
        Use(sb, asked, "i.c");
        sb.Apply("i.a", "i.b", "i.c");
        Assert.Contains("Fov=90", sb.Read("mod.ini"));
        Assert.Equal(["i.c", "i.b", "i.a"], sb.Manager.Ranking(Sandbox.Key));      // the other two keep their order
    }

    [Fact]
    public void Raising_a_mod_moves_nothing_else()
    {
        static string Raised(string list, string winner, string losers) => string.Concat(Ranking.Raise([.. list.Select(c => c.ToString())], winner, [.. losers.Select(c => c.ToString())]));
        Assert.Equal("cab", Raised("", "c", "ab"));
        Assert.Equal("cba", Raised("ba", "c", "ab"));
        Assert.Equal("xcbya", Raised("xbyca", "c", "ba"));
        Assert.Equal("cxba", Raised("cxb", "c", "ba"));       // above already; a is new, and comes last of them
        Assert.Equal("xcd", Raised("xc", "c", "d"));
    }

    // ---- 2: the value is what wins

    [Fact]
    public void A_mod_whose_copy_another_one_carried_is_not_said_to_win()
    {
        using var sb = new Sandbox();
        Lib(sb, "lib.a", "one", Everyone);
        Lib(sb, "lib.b", "two", Everyone);
        Lib(sb, "lib.c", "three", Everyone);
        Lib(sb, "lib.same", "one", Everyone);
        string[] all = ["lib.a", "lib.b", "lib.c", "lib.same"];
        Rank(sb, "lib.same", "lib.c", "lib.a", "lib.b");
        var plan = sb.Apply(all);
        Assert.Equal("one", sb.Read("lib.dll"));
        Assert.Contains("lib.same is above lib.c in the mod priority: its own, which lib.a brings too, is used and lib.c's is left out for 1 file (lib.dll).", plan.Notes);
        var settled = Assert.Single(plan.Ranked);
        Assert.Equal(["lib.dll"], settled.Things);
        Assert.Equal(["lib.same", "lib.a"], settled.Used);
        Assert.Equal(["lib.b", "lib.c"], settled.LeftOut.Order());

        // the record has it, and the code doesn't change for it
        Assert.Equal(["lib.b", "lib.c"], Applied(sb, "lib.a").WinsOver);
        Assert.Equal("lib.same", Assert.Single(Applied(sb, "lib.a").WonThrough, w => w.Key == "lib.c").Value);
        Assert.Single(Applied(sb, "lib.a").WonThrough);      // over lib.b it is ranked itself
        Assert.Empty(Applied(sb, "lib.same").WonThrough);
        var here = sb.State.Applied;
        var report = Fingerprint.Report("Game", here);
        Assert.Contains("lib.a's files are used over those of: lib.b,lib.c (over lib.c only because lib.same brings the same and goes over it)", report);
        var parsed = Fingerprint.ParseReport(report.Replace("\n", " "))!;
        Assert.Empty(Fingerprint.Compare(here, parsed));
        Assert.Equal(["lib.b", "lib.c"], parsed.Mods.Single(m => m.Id == "lib.a").WinsOver);
        Assert.Equal("lib.same", parsed.Mods.Single(m => m.Id == "lib.a").WonThrough["lib.c"]);

        Rank(sb, "lib.a", "lib.same", "lib.c", "lib.b");
        Assert.False(sb.PlanFor(all).NothingToDo);      // the same files and the same code, but the words on record have changed
        sb.Apply(all);
        Assert.Equal(Fingerprint.Of(here), Fingerprint.Of(sb.State.Applied));

        // a friend for whom lib.c wins hears of the mod that decides, once
        Rank(sb, "lib.c", "lib.same", "lib.a", "lib.b");
        sb.Apply(all);
        Assert.Equal("three", sb.Read("lib.dll"));
        var said = Fingerprint.Compare(sb.State.Applied, parsed);
        Assert.Contains(said, d => d.Contains("here lib.c wins over lib.same, there lib.same wins over lib.c."));
        Assert.DoesNotContain(said, d => d.Contains("lib.a wins over lib.c"));
    }

    [Fact]
    public void A_mod_that_brings_the_chosen_copy_too_needs_no_place_of_its_own()
    {
        using var sb = new Sandbox();
        Lib(sb, "lib.a", "one");
        Lib(sb, "lib.b", "two");
        Lib(sb, "lib.same", "one");
        string[] all = ["lib.a", "lib.b", "lib.same"];
        Assert.Contains("lib.same's: mod version 1.0.0, 3 bytes, the same as lib.a's", PlanReport.Problems(sb.PlanFor(all)));
        Use(sb, Asked(sb, all), "lib.a");
        Assert.Equal(["lib.a", "lib.b"], sb.Manager.Ranking(Sandbox.Key));
        sb.Apply(all);
        Assert.Equal("one", sb.Read("lib.dll"));
        Assert.Equal("lib.a", Applied(sb, "lib.same").WonThrough["lib.b"]);
        var code = Fingerprint.OfAll(sb.State.Applied);
        foreach (var ranking in new[] { new[] { "lib.a", "lib.same", "lib.b" }, ["lib.a", "lib.b", "lib.same"], ["lib.same", "lib.b", "lib.a"] })
        {
            Rank(sb, ranking);
            sb.Apply(all);
            Assert.Equal(("one", code), (sb.Read("lib.dll"), Fingerprint.OfAll(sb.State.Applied)));
        }
        Rank(sb, "lib.a", "lib.b");
        Asked(sb, "lib.same", "lib.b");      // without lib.a it is a question, as it was
    }

    // ---- 3: advice that can be followed

    [Fact]
    public void Only_the_choice_that_works_is_offered()
    {
        using var sb = new Sandbox();
        var edits = CopyAll.Trim()[..^1] + "," + Ini("90").Trim()[1..];
        sb.AddMod("w.whole", "1.0.0", CopyAll, Sandbox.Files(("files/mod.ini", "[S]\nFov=1\n")));
        sb.AddMod("x.edits", "1.0.0", edits, Sandbox.Files(("files/mod.ini", "[S]\nFov=2\nMine=1\n")));
        sb.AddMod("y.edits", "1.0.0", edits, Sandbox.Files(("files/mod.ini", "[S]\nFov=3\nMine=2\n")));
        Rank(sb, "w.whole", "x.edits");
        var asked = Asked(sb, "w.whole", "x.edits");
        Assert.Equal("x.edits", Assert.Single(asked.Choices).ModId);
        var text = PlanReport.Problems(sb.PlanFor("w.whole", "x.edits"));
        Assert.Contains("They can be on together if x.edits's is used", text);
        Assert.DoesNotContain("when you choose whose is used", text);
        Use(sb, asked, "x.edits");
        sb.Apply("w.whole", "x.edits");

        // two that both can't be left out: no ranking helps, and none is offered
        var plan = sb.PlanFor("x.edits", "y.edits");
        Assert.Empty(Assert.Single(plan.Blocking).Choices);
        text = PlanReport.Problems(plan);
        Assert.Contains("What helps: Switch one of them off.", text);
        Assert.DoesNotContain("priority", text);
        Assert.All(sb.PlanFor("w.whole", "x.edits", "y.edits").Blocking, p => Assert.Empty(p.Choices));
    }

    [Fact]
    public void Choosing_comes_before_switching_off()
    {
        using var sb = new Sandbox();
        Lib(sb, "lib.a");
        Lib(sb, "lib.b");
        Assert.Contains("What helps: Choose whose is used, as it says below. Or switch one of them off.", PlanReport.Problems(sb.PlanFor("lib.a", "lib.b")));
    }

    [Fact]
    public void Two_mods_that_both_refuse_the_other_are_one_problem_and_no_choice()
    {
        using var sb = new Sandbox();
        Lib(sb, "lib.a", extra: """ "conflicts": [ "lib.b" ] """);
        Lib(sb, "lib.b", extra: """ "conflicts": [ "lib.a" ] """);
        Lib(sb, "lib.c");
        var plan = sb.PlanFor("lib.a", "lib.b");
        Assert.Equal("lib.a and lib.b can't be on together.", Assert.Single(plan.Blocking).Message);
        Assert.DoesNotContain("more)", PlanReport.Brief(plan));
        Assert.All(sb.PlanFor("lib.a", "lib.b", "lib.c").Blocking, p => Assert.Empty(p.Choices));
        Assert.Equal(2, Asked(sb, "lib.a", "lib.c").Choices.Count);
    }

    [Fact]
    public void The_command_line_says_what_is_open_and_how_one_wins_over_all()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "lib.a", "lib.b", "lib.c" }) Lib(sb, id);
        _ = sb.Game;
        sb.PlanFor("lib.a", "lib.b", "lib.c");
        var said = Cli(sb, "rank", Sandbox.Key).Said;
        Assert.DoesNotContain("nothing that it has to decide", said);
        Assert.Contains("Not decided yet: lib.a, lib.b and lib.c install the same files, with different contents: lib.dll.", said);
        var command = $"gdimm-cli rank {Sandbox.Key} lib.c over lib.a lib.b";
        Assert.Contains(command, said);
        said = Cli(sb, command.Split(' ')[1..]).Said;
        Assert.Contains("lib.c is above lib.a", said);
        Assert.DoesNotContain("Not decided", said);
        sb.Restart();
        sb.Apply("lib.a", "lib.b", "lib.c");
        Assert.Equal("lib.c", sb.Read("lib.dll"));
        // two ids keep their plain meaning
        Cli(sb, "rank", Sandbox.Key, "lib.b", "over", "lib.a");
        sb.Restart();
        Assert.Equal(["lib.c", "lib.b", "lib.a"], sb.Manager.Ranking(Sandbox.Key));
        sb.PlanFor("lib.a");
        Assert.Contains("nothing that it has to decide now", Cli(sb, "rank", Sandbox.Key).Said);
        sb.Apply();
        Assert.Contains("asked again", Cli(sb, "remove", Sandbox.Key, "lib.c").Said);
    }

    [Fact]
    public void A_note_doesnt_say_that_a_file_is_used_that_isnt()
    {
        using var sb = new Sandbox();
        sb.Write("mod.cfg", "the player's");
        sb.AddMod("c.config", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}", "mode": "config" } ]""", Sandbox.Files(("files/mod.cfg", "c")));
        Lib(sb, "r.replace", "r", file: "mod.cfg");
        Rank(sb, "c.config", "r.replace");
        var plan = sb.PlanFor("c.config", "r.replace");
        Assert.True(plan.CanApply);
        if (plan.Changes.Count > 0) return;      // another rule for a player's own file would put one in, and then the note is about that
        Assert.Contains("c.config is above r.replace in the mod priority, but your own file is there and stays as it is: no mod's is used for 1 file (mod.cfg).", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("its own is used"));
        Assert.True(Assert.Single(plan.Ranked).OwnStays);

        File.Delete(sb.PathOf("mod.cfg"));
        Assert.Contains("its own is used", Assert.Single(sb.Apply("c.config", "r.replace").Notes));
        Assert.Equal("c", sb.Read("mod.cfg"));
    }

    // ---- 4: telling the player and their friends

    [Fact]
    public void A_bare_code_says_no_more_than_that_it_is_another_one()
    {
        using var sb = new Sandbox();
        Lib(sb, "lib.a", extra: Everyone);
        sb.Apply("lib.a");
        var mine = Fingerprint.Of(sb.State.Applied);
        Assert.Equal(mine, Fingerprint.ParseCode($" {mine.Replace("-", "").ToLowerInvariant()}\n"));
        Assert.Null(Fingerprint.ParseCode("lib.a"));
        var file = Path.Combine(sb.Root, "theirs.txt");
        (int, string) Compared(string text)
        {
            File.WriteAllText(file, text);
            return Cli(sb, "compare", Sandbox.Key, file);
        }
        var (code, said) = Compared("1234-ABCD");
        Assert.Equal(3, code);
        Assert.Contains("Not the same. Paste the whole list to see where.", said);
        Assert.DoesNotContain("ifferent mods", said);
        Assert.Equal(0, Compared(mine).Item1);
        // the first line of a list without the list
        (code, said) = Compared("GDIMM 0.9.0 | Game | fingerprint 1234-ABCD | all mods 1234-ABCD");
        Assert.Equal(3, code);
        Assert.Contains(Fingerprint.OnlyACode, said);
        Assert.DoesNotContain("they don't", said);
    }

    static byte[] Library(string name, string version)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = Version.Parse(version) }, typeof(object).Assembly);
        assembly.DefineDynamicModule(name);
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();
    }

    static Dictionary<string, byte[]> At(string path, byte[] data) => new() { ["files/" + path] = data };

    [Fact]
    public void Each_copy_says_what_can_be_known_of_it()
    {
        using var sb = new Sandbox();
        var real = typeof(Manager).Assembly.Location;
        sb.AddMod("lib.a", "1.0.0", CopyAll, At("lib.dll", File.ReadAllBytes(real)));
        sb.AddMod("lib.b", "2.5.0", CopyAll, At("lib.dll", Library("Lib", "3.4.5.6")));
        Lib(sb, "lib.c", "no library at all");
        var copies = Asked(sb, "lib.a", "lib.b", "lib.c").Copies.ToDictionary(c => c.ModId, c => c.Facts.Value);
        Assert.Equal($"mod version 1.0.0, {ByteSize.Of(new FileInfo(real).Length)}, file version {FileVersionInfo.GetVersionInfo(real).FileVersion}", copies["lib.a"]);
        Assert.EndsWith("bytes, file version 3.4.5.6", copies["lib.b"]);
        Assert.Equal("mod version 1.0.0, 17 bytes", copies["lib.c"]);      // packing gives every file the same date: that is no date
        Assert.Contains("lib.b's: mod version 2.5.0, ", PlanReport.Problems(sb.PlanFor("lib.a", "lib.b", "lib.c")));
    }

    [Fact]
    public void Two_versions_of_one_library_in_two_mods_folders_get_a_note()
    {
        using var sb = new Sandbox();
        var (old, newer) = (Library("JsonLib", "12.0.0.0"), Library("JsonLib", "13.0.0.0"));
        sb.AddMod("m.a", "1.0.0", CopyAll, At("BepInEx/plugins/A/JsonLib.dll", old));
        sb.AddMod("m.b", "1.0.0", CopyAll, At("BepInEx/plugins/B/jsonlib.dll", newer));
        sb.AddMod("m.equal", "1.0.0", CopyAll, At("BepInEx/plugins/C/JsonLib.dll", old));
        sb.AddMod("m.named", "1.0.0", CopyAll, At("BepInEx/plugins/D/JsonLib.dll", Library("Something.Else", "1.0.0.0")));
        sb.AddMod("m.top", "1.0.0", CopyAll, At("JsonLib.dll", newer));
        sb.AddMod("m.elsewhere", "1.0.0", CopyAll, At("Other/JsonLib.dll", newer));
        // without the header that makes it a .NET library: one like a game's own plugins
        var native = (byte[])newer.Clone();
        var optional = BitConverter.ToInt32(native, 0x3C) + 24;
        Array.Clear(native, optional + (BitConverter.ToUInt16(native, optional) == 0x20B ? 112 : 96) + 14 * 8, 8);
        sb.AddMod("m.native", "1.0.0", CopyAll, At("BepInEx/plugins/E/JsonLib.dll", native));

        var note = Assert.Single(sb.Apply("m.a", "m.b").Notes);
        Assert.StartsWith("m.a and m.b each bring their own JsonLib.dll, and they are not the same (BepInEx/plugins/A: version 12.0.0.0; BepInEx/plugins/B: version 13.0.0.0).", note);
        foreach (var other in new[] { "m.equal", "m.named", "m.top", "m.elsewhere", "m.native" }) Assert.Empty(sb.Apply("m.a", other).Notes);
        // what can't be read as a library goes by its name
        Lib(sb, "t.a", "1", file: "mods/a/x.dll");
        Lib(sb, "t.b", "2", file: "mods/b/x.dll");
        Assert.Single(sb.Apply("t.a", "t.b").Notes);
    }

    // ---- 5: the same maker?

    static string Packed(Sandbox sb, string version, string name, string author, MakerKey? key = null)
    {
        var folder = sb.ModFolder("fov.fix", version, CopyAll, Sandbox.Files(("files/a.dll", version + name + author)), author.Length == 0 ? "" : $"\"authors\": [\"{author}\"]");
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"name\": \"fov.fix\"", $"\"name\": \"{name}\""));
        var file = Path.Combine(sb.Root, Guid.NewGuid().ToString("N") + ".gdimod");
        Package.Pack(folder, file);
        if (key is not null) Signatures.Sign(file, [key]);
        return file;
    }

    static OtherSigner? WhoAsks(Sandbox sb, string file, bool says = false)
    {
        OtherSigner? asked = null;
        _ = sb.Manager.AddAsking(file, null, other =>
        {
            asked = other;
            return Task.FromResult(says);
        }, new HashSet<string>()).ToBlockingEnumerable().ToList();
        return asked;
    }

    [Fact]
    public void Another_maker_is_a_question_also_under_the_same_name()
    {
        using var sb = new Sandbox();
        Assert.Null(WhoAsks(sb, Packed(sb, "1.0.0", "Fov Fix", "Ann")));
        var asked = WhoAsks(sb, Packed(sb, "1.1.0", "Fov Fix", "Mallory"))!;
        Assert.Equal("Somebody else's than before", asked.Title);
        Assert.Contains("from somebody else is in your list: “Fov Fix 1.0.0”, by “Ann”", asked.Question);
        Assert.Equal("1.0.0", Assert.Single(sb.Manager.Library()).Manifest.Version.ToString());
        Assert.Null(WhoAsks(sb, Packed(sb, "1.2.0", "Fov Fix", "")));             // says nothing about its maker
        Assert.Null(WhoAsks(sb, Packed(sb, "1.3.0", "Field of view", "ann")));    // another name alone
        Assert.NotNull(WhoAsks(sb, Packed(sb, "1.4.0", "Field of view", "Mallory")));
    }

    [Fact]
    public void The_question_about_a_key_says_what_else_is_different()
    {
        using var sb = new Sandbox();
        var (ann, other) = (MakerKey.Make(Path.Combine(sb.Root, "ann.pem")), MakerKey.Make(Path.Combine(sb.Root, "other.pem")));
        Assert.Null(WhoAsks(sb, Packed(sb, "1.0.0", "Fov Fix", "Ann", ann)));
        string Question(string name, string author, MakerKey? key)
        {
            var asked = WhoAsks(sb, Packed(sb, "1.1.0", name, author, key))!;
            Assert.Equal("Not signed as before", asked.Title);
            Assert.Contains("signed with the key", asked.Question);
            return asked.Question;
        }
        Assert.DoesNotContain("It also", Question("Fov Fix", "Ann", other));
        Assert.Contains("It also names other makers (Mallory): what you have is “Fov Fix 1.0.0”, by “Ann”.", Question("Fov Fix", "Mallory", other));
        Assert.Contains("It also has another name: what you have is", Question("View", "Ann", null));
        Assert.Contains("It also has another name and names other makers (Mallory)", Question("View", "Mallory", null));
        Assert.Null(WhoAsks(sb, Packed(sb, "1.1.0", "View", "Ann's new name", ann)));      // the same key says enough
    }
}
