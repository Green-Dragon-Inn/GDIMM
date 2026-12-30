using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Equal codes mean equal files: what the fingerprint is made of besides the mods and their settings.</summary>
public class FingerprintTests
{
    const string Everyone = """ "multiplayer": "everyone" """;
    const string Stamp = """[ { "op": "ini", "file": "{game}/a.ini", "set": { "S": { "a": "1" } } }, { "op": "derive", "file": "{game}/a.sum", "from": "{game}/a.ini", "with": "test.support/sum" } ]""";

    /// <summary>Puts a plugin into the manager's folder. Its library is only a text: what it makes comes from the test hooks.</summary>
    static void AddPlugin(Sandbox sb, string version, string id = "test.support")
    {
        var dir = Path.Combine(sb.Manager.PluginsDir, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "Test Support", "version": "{{version}}", "game": {{Sandbox.GameJson}}, "assembly": "support.dll", "type": "Support" }
            """);
        File.WriteAllText(Path.Combine(dir, "support.dll"), "the library of " + version);
        sb.Manager.Refresh();
        sb.Manager.TestMakers = (_, _) => (_, source) => Encoding.UTF8.GetBytes(version + " " + Hashing.Sha256(source));
    }

    static string Ini(string file, string key, string value) => $$$"""[ { "op": "ini", "file": "{game}/{{{file}}}", "set": { "S": { "{{{key}}}": "{{{value}}}" } } } ]""";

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

    /// <summary>As the record was written by GDIMM 0.6.8.</summary>
    static void ToOldRecord(Sandbox sb)
    {
        var file = Path.Combine(sb.GameDir, ".gdimm", "state.json");
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var mod in root["applied"]!.AsArray())
            foreach (var field in new[] { "plugins", "left_out", "changes_files_of" }) Assert.True(mod!.AsObject().Remove(field));
        File.WriteAllText(file, root.ToJsonString());
    }

    [Fact]
    public void Plain_mods_keep_the_codes_they_had_in_0_6_8()
    {
        using var sb = new Sandbox();
        const string copy = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
        // the shared loader is in both: the same file from a local mod is no change to the other one's
        sb.AddMod("sim.mod", "1.0.0", copy, Sandbox.Files(("files/sim.dll", "sim"), ("files/loader.dll", "loader")),
            Everyone + """, "settings": [ { "id": "cap", "type": "integer", "default": 500 } ] """);
        sb.AddMod("ui.mod", "1.0.0", copy, Sandbox.Files(("files/ui.dll", "ui"), ("files/loader.dll", "loader")));
        sb.AddMod("host.mod", "1.0.0", copy, Sandbox.Files(("files/host.dll", "host")), """ "multiplayer": "host" """);
        sb.Manager.SetSetting(Sandbox.Key, "sim.mod", "cap", "2000");
        sb.Apply("sim.mod", "ui.mod", "host.mod");
        Assert.Equal("A529-CC46", Fingerprint.Of(sb.State.Applied));
        Assert.Equal("7301-0460", Fingerprint.OfAll(sb.State.Applied));
    }

    [Fact]
    public void Another_build_of_the_plugin_that_makes_a_mods_files_is_another_code()
    {
        using var sb = new Sandbox();
        sb.Write("a.sum", "stock");
        AddPlugin(sb, "1.0.1");
        sb.AddMod("a.mod", "1.0.0", Stamp, extra: Everyone);
        sb.AddMod("plain.mod", "1.0.0", Ini("b.ini", "k", "1"), extra: Everyone);
        sb.Apply("a.mod", "plain.mod");
        var mine = sb.State.Applied;
        Assert.Equal("1.0.1", Assert.Single(mine.Single(a => a.Id == "a.mod").Plugins).Version);
        Assert.Empty(mine.Single(a => a.Id == "plain.mod").Plugins);

        AddPlugin(sb, "1.0.2");
        Assert.False(sb.PlanFor("a.mod", "plain.mod").NothingToDo);
        sb.Apply("a.mod", "plain.mod");
        var theirs = sb.State.Applied;
        Assert.NotEqual(Fingerprint.Of(mine), Fingerprint.Of(theirs));
        Assert.NotEqual(Fingerprint.OfAll(mine), Fingerprint.OfAll(theirs));

        // as it comes out of a chat, on one line
        var parsed = Fingerprint.ParseReport(Fingerprint.Report("Game", theirs, "12345").Replace("\n", " "))!;
        Assert.Equal("12345", parsed.SteamBuild);
        Assert.Equal("Different version of the plugin Test Support: 1.0.1 here, 1.0.2 there. It makes files of a.mod.", Assert.Single(Fingerprint.Compare(mine, parsed)));
        Assert.Empty(Fingerprint.Compare(theirs, parsed));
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
    public void Files_built_by_a_plugin_count_its_build_and_a_local_mod_that_adds_to_them()
    {
        using var sb = new Sandbox();
        AddPlugin(sb, "1.0.0");
        sb.Manager.TestBuilders = (_, _) => (new Joiner(), "x");
        const string give = """[ { "op": "build", "with": "test.support/join", "from": "files" } ]""";
        sb.AddMod("sim.mod", "1.0.0", give, Sandbox.Files(("files/sim.tex", "S")), Everyone);
        sb.AddMod("same.mod", "1.0.0", give, Sandbox.Files(("files/sim.tex", "S")));
        sb.AddMod("hud.mod", "1.0.0", give, Sandbox.Files(("files/hud.tex", "H")));
        sb.Apply("sim.mod");
        var alone = Fingerprint.Of(sb.State.Applied);
        Assert.Equal("test.support", Assert.Single(sb.State.Applied.Single().Plugins).Id);
        sb.Apply("sim.mod", "same.mod");
        Assert.Equal(alone, Fingerprint.Of(sb.State.Applied));      // it gives nothing that isn't there already
        sb.Apply("sim.mod", "hud.mod");
        Assert.NotEqual(alone, Fingerprint.Of(sb.State.Applied));
    }

    [Fact]
    public void A_part_that_was_left_out_is_another_code_and_the_report_names_it()
    {
        using var sb = new Sandbox();
        var stock = Zip(("lua/a b.lua", "a = 1"), ("lua/b.lua", "b = 1"));
        var crc = ZipEdit.Index(stock).Single(e => e.Name == "lua/a b.lua").Crc.ToString("x8");
        sb.WriteBytes("data/s.scd", stock);
        sb.AddMod("a.mod", "1.0.0", $$"""
            [ { "op": "archive", "file": "{game}/data/s.scd", "replace": [ { "entry": "lua\\a b.lua", "from": "a.lua", "only_if_crc": "{{crc}}" }, { "entry": "lua/b.lua", "from": "b.lua" } ] } ]
            """, Sandbox.Files(("a.lua", "a = 2"), ("b.lua", "b = 2")), Everyone);
        sb.Apply("a.mod");
        var whole = sb.State.Applied;
        Assert.Empty(whole.Single().LeftOut);

        sb.Apply();
        sb.WriteBytes("data/s.scd", Zip(("lua/a b.lua", "a = 1 -- another edition"), ("lua/b.lua", "b = 1")));
        sb.Apply("a.mod");
        var partly = sb.State.Applied;
        Assert.Equal("{game}/data/s.scd:lua/a b.lua", Assert.Single(partly.Single().LeftOut));
        Assert.NotEqual(Fingerprint.Of(whole), Fingerprint.Of(partly));

        var report = Fingerprint.Report("Game", partly);
        Assert.Contains("left out, the game's own file is another version", report);
        Assert.Contains("1 part is left out in their game and not in yours (data/s.scd:lua/a b.lua)", Assert.Single(Fingerprint.Compare(whole, Fingerprint.ParseReport(report)!)));
        Assert.Empty(Fingerprint.Compare(partly, Fingerprint.ParseReport(report)!));
    }

    [Fact]
    public void A_local_mod_counts_when_it_changes_a_file_of_a_mod_that_everyone_needs()
    {
        using var sb = new Sandbox();
        sb.Write("game.ini", "[S]\nspeed=1\ncap=1\n");
        sb.AddMod("sim.mod", "1.0.0", Ini("game.ini", "cap", "9"), extra: Everyone);
        sb.AddMod("a.hud", "1.0.0", Ini("game.ini", "speed", "5"));
        sb.AddMod("own.hud", "1.0.0", Ini("hud.ini", "speed", "5"));
        sb.AddMod("same.hud", "1.0.0", Ini("game.ini", "cap", "9"));
        sb.Apply("sim.mod");
        var alone = sb.State.Applied;
        sb.Apply("sim.mod", "own.hud", "same.hud");      // a file of its own, and a change that is there already
        Assert.Equal(Fingerprint.Of(alone), Fingerprint.Of(sb.State.Applied));

        sb.Apply("sim.mod", "a.hud");
        var both = sb.State.Applied;
        Assert.Equal(["sim.mod"], both.Single(a => a.Id == "a.hud").ChangesFilesOf);
        Assert.NotEqual(Fingerprint.Of(alone), Fingerprint.Of(both));
        var report = Fingerprint.Report("Game", both);
        Assert.Contains("+ a.hud", report);
        Assert.Contains("it changes files of: sim.mod", report);
        Assert.Equal("They have a.hud 1.0.0, which changes files of sim.mod; you don't.", Assert.Single(Fingerprint.Compare(alone, Fingerprint.ParseReport(report)!)));
        Assert.Empty(Fingerprint.Compare(both, Fingerprint.ParseReport(report)!));

        sb.Apply("a.hud");      // alone it is only a local mod
        Assert.Equal(Fingerprint.Vanilla, Fingerprint.Of(sb.State.Applied));
    }

    [Fact]
    public void A_local_mod_counts_when_a_file_everyone_needs_is_made_from_the_one_it_changes()
    {
        using var sb = new Sandbox();
        sb.Write("a.sum", "stock");
        sb.Write("a.ini", "[S]\nx=1\n");
        AddPlugin(sb, "1.0.0");
        sb.AddMod("sum.mod", "1.0.0", """[ { "op": "derive", "file": "{game}/a.sum", "from": "{game}/a.ini", "with": "test.support/sum" } ]""", extra: Everyone);
        sb.AddMod("hud.mod", "1.0.0", Ini("a.ini", "x", "2"));
        sb.Apply("sum.mod", "hud.mod");
        Assert.True(sb.State.Applied.Single(a => a.Id == "hud.mod").Counts);
    }

    [Fact]
    public void A_record_of_0_6_8_keeps_its_code_until_the_next_Apply_which_touches_no_file()
    {
        using var sb = new Sandbox();
        sb.Write("a.sum", "stock");
        AddPlugin(sb, "1.0.0");
        sb.AddMod("a.mod", "1.0.0", Stamp, extra: Everyone);
        sb.AddMod("plain.mod", "1.0.0", Ini("b.ini", "k", "1"), extra: Everyone);
        sb.Apply("plain.mod");
        ToOldRecord(sb);
        Assert.True(sb.PlanFor("plain.mod").NothingToDo);      // most games: nothing to do, nothing to see

        sb.Apply("a.mod");
        var now = sb.State.Applied;
        ToOldRecord(sb);
        var old = sb.State.Applied;
        Assert.NotEqual(Fingerprint.Of(now), Fingerprint.Of(old));
        Assert.Contains("An older GDIMM didn't write that down: you should update GDIMM, press Apply", Assert.Single(Fingerprint.Compare(old, Fingerprint.ParseReport(Fingerprint.Report("Game", now))!)));

        var plan = sb.PlanFor("a.mod");
        Assert.True(plan.CanApply);
        Assert.Empty(plan.Changes);
        Assert.Equal("Apply will update GDIMM's records.", plan.Summary());
        sb.Apply("a.mod");
        Assert.Equal(Fingerprint.Of(now), Fingerprint.Of(sb.State.Applied));
    }

    [Fact]
    public void Codes_that_differ_are_never_called_the_same()
    {
        AppliedMod[] mine = [new("sim.mod", "Sim", "1.0.0", "aaaaaaaa", Multiplayer.Everyone, new Dictionary<string, string>())];
        var theirs = Fingerprint.ParseReport(Fingerprint.Report("Game", mine).Replace(Fingerprint.Of(mine), "0000-0000"))!;
        Assert.Contains("the lists don't show why", Assert.Single(Fingerprint.Compare(mine, theirs)));
    }

    [Fact]
    public void A_mod_says_which_version_of_a_plugin_it_needs()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Ini("a.ini", "k", "1"), extra: """ "requires_plugins": [ { "id": "test.support", "version": ">=1.2" } ] """);
        var problem = Assert.Single(sb.PlanFor("a.mod").Blocking);
        Assert.Equal(ProblemKind.Missing, problem.Kind);
        Assert.Contains("a.mod needs the plugin 'test.support' >=1.2, which is not added.", problem.Message);
        AddPlugin(sb, "1.1.9");
        Assert.Contains("a.mod needs the plugin Test Support >=1.2; you have 1.1.9.", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
        AddPlugin(sb, "1.2.0");
        sb.Apply("a.mod");
        var wrong = Assert.Throws<GdimmException>(() => sb.AddMod("b.mod", "1.0.0", Ini("a.ini", "k", "1"), extra: """ "requires_plugins": [ 5 ] """));
        Assert.Contains("requires_plugins[0]: must be a plugin id", wrong.Message);
    }
}
