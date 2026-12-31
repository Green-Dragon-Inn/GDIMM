using System.IO.Compression;
using System.Text;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the maker of a mod or a plugin gets wrong, and is told: when it is packed or tried, or else with the plugin's name on it.</summary>
public class AuthorTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    static Dictionary<string, byte[]> OneFile => Sandbox.Files(("files/a.dll", "a"), ("files/plain.lua", "return { colour = 1 }"));

    static string PackError(string install, Dictionary<string, byte[]>? files = null, string extra = "")
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "a.gdimod");
        var message = Assert.Throws<GdimmException>(() => Package.Pack(sb.ModFolder("a.mod", "1.0.0", install, files ?? OneFile, extra), file)).Message;
        Assert.False(File.Exists(file));
        return message;
    }

    // ---- files that aren't there, or can't be used

    [Fact]
    public void A_build_step_has_to_name_files_that_are_in_the_package()
    {
        Assert.Contains("a build step names 'flies', which is not in the package", PackError("""[ { "op": "build", "with": "test.support/pack", "from": "flies" } ]"""));
        Assert.Contains("is empty", PackError("""[ { "op": "build", "with": "test.support/pack", "from": "" } ]"""));
        Assert.Contains("install[0].as", PackError("""[ { "op": "build", "with": "test.support/pack", "from": "files", "as": "../chara" } ]"""));
        var twice = PackError("""[ { "op": "build", "with": "t.s/pack", "from": "one", "as": "x" }, { "op": "build", "with": "t.s/pack", "from": "two", "as": "x" } ]""",
            Sandbox.Files(("one/a.tex", "1"), ("two/A.tex", "2")));
        Assert.Contains("'one/a.tex' and 'two/A.tex' are different files, and both are given to the plugin 't.s'", twice);
    }

    [Theory]
    [InlineData("""{ "op": "delta", "file": "{game}/a.exe", "patch": "files/a.dll" }""", "not a GDIMM delta file")]
    [InlineData("""{ "op": "delta", "file": "{game}/a.exe", "patch": "" }""", "install[0].patch: is empty")]
    [InlineData("""{ "op": "archive", "file": "{game}/a.zip", "add": [ { "entry": "a", "from": "files/plain.lua", "packed": "deflate" } ] }""", "'files/plain.lua' is not a deflate stream")]
    [InlineData("""{ "op": "archive", "file": "{game}/a.zip", "create": true, "add": [ { "entry": "a", "from": "" } ] }""", "install[0].add[0].from: is empty")]
    [InlineData("""{ "op": "archive", "file": "{game}/a.zip", "expect": "00", "add": [ { "entry": "a", "from": "files/a.dll" } ] }""", "install[0].expect: must be a list")]
    [InlineData("""{ "op": "copy", "from": "files/a.dll", "to": "{game}" }""", "needs a file name to copy to, like {game}/a.dll")]
    [InlineData("""{ "op": "copy", "from": "files", "to": "{game}", "when": { "setting": { "mode": "windwoed" } } }""", "a value that the setting 'mode' never has")]
    [InlineData("""{ "op": "copy", "from": "files", "to": "{game}", "when": { "setting": { "key": "F8" } } }""", "write the key's code there, \"119\"")]
    public void A_step_that_could_never_work_is_refused(string step, string says)
    {
        Assert.Contains(says, PackError($"[ {step} ]", extra: """
            "settings": [ { "id": "mode", "type": "choice", "default": "windowed", "choices": [ "windowed", "fullscreen" ] }, { "id": "key", "type": "key", "default": "F8" } ]
            """));
    }

    // ---- keys

    [Theory]
    [InlineData("""{ "op": "copy", "from": "files", "to": "{game}", "wen": { "platform": ["windows"] } }""", "install[0].wen: 'wen' is not something a copy step can have. Did you mean 'when'?")]
    [InlineData("""{ "op": "copy", "from": "files", "to": "{game}", "mod": "config" }""", "Did you mean 'mode'?")]
    [InlineData("""{ "op": "remove", "file": "{game}/a", "mode": "config" }""", "'mode' is not something a remove step can have. It can have: op, when, file, expect.")]
    [InlineData("""{ "op": "copy", "form": "files", "to": "{game}" }""", "Did you mean 'from'?")]
    [InlineData("""{ "op": "copy", "from": "files", "to": "{game}", "when": { "platfrom": ["windows"] } }""", "Did you mean 'platform'?")]
    [InlineData("""{ "op": "patch", "file": "{game}/a", "find": [ { "pattern": "01 02 03 04", "replace": "01 02 03 05", "occurences": 2 } ] }""", "install[0].find[0].occurences")]
    [InlineData("""{ "op": "archive", "file": "{game}/a", "add": [ { "entry": "a", "from": "files/a.dll", "override": ["b.mod"] } ] }""", "install[0].add[0].override")]
    [InlineData("""{ "op": "copy", "from": "files", "from": "files", "to": "{game}" }""", "from")]
    public void A_key_that_a_step_does_not_know_stops_the_packing(string step, string says) => Assert.Contains(says, PackError($"[ {step} ]"));

    [Theory]
    [InlineData("\"mutliplayer\": \"everyone\"", "mutliplayer: 'mutliplayer' is not something a mod.json can have. Did you mean 'multiplayer'?")]
    [InlineData("\"requires\": [ { \"id\": \"b.mod\", \"verison\": \">=1.0\" } ]", "requires[0].verison")]
    [InlineData("\"requires\": [ \"B Mod\" ]", "'B Mod', which can't be the id of a mod")]
    [InlineData("\"conflicts\": [ \"a.mod\" ]", "conflicts names the mod itself")]
    [InlineData("\"docs\": [ { \"name\": \"x\", \"file\": \"files/a.dll\" } ]", "docs[0].name")]
    [InlineData("\"settings\": [ { \"id\": \"a\", \"type\": \"integer\", \"default\": 1, \"maximum\": 5 } ]", "settings[0].maximum")]
    [InlineData("\"settings\": [ { \"id\": \"a\", \"type\": \"integer\", \"default\": 1, \"max\": \"5\" } ]", "settings[0].max: must be a whole number")]
    [InlineData("\"settings\": [ { \"id\": \"a\", \"type\": \"choice\", \"default\": \"x\", \"choices\": [ { \"value\": \"x\", \"lable\": \"X\" } ] } ]", "settings[0].choices[0].lable")]
    public void So_does_one_anywhere_else_in_the_file(string extra, string says) => Assert.Contains(says, PackError(CopyAll, extra: extra));

    [Fact]
    public void Names_that_the_author_chooses_are_free_and_so_are_comments()
    {
        using var sb = new Sandbox();
        var package = Package.Pack(sb.ModFolder("a.mod", "1.0.0", """
            [ { "op": "ini", "file": "{game}/a.ini", "set": { "Any Section": { "AnyKey": 1 } } },     // a note of my own
              { "op": "dll-override", "dlls": { "whatever": "native" } } ]
            """, extra: "\"homepage\": \"x\", \"build\": { \"commit\": \"abc\", \"dirty\": false }"), Path.Combine(sb.Root, "a.gdimod"));
        Assert.Equal(2, package.Manifest.Install.Count);
    }

    /// <summary>Changes one file inside a finished package, as if another manager had made it.</summary>
    static void Rewrite(string file, string entry, Func<string, string> change)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
        var old = zip.GetEntry(entry)!;
        string text;
        using (var reader = new StreamReader(old.Open())) text = reader.ReadToEnd();
        old.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
        writer.Write(change(text));
    }

    [Fact]
    public void A_finished_mod_with_keys_from_a_newer_manager_is_added_and_applied()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "a.gdimod");
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile), file);
        Rewrite(file, "mod.json", json => json.Replace("\"op\": \"copy\",", "\"op\": \"copy\", \"colour\": \"blue\",").Replace("\"format\":", "\"from_the_future\": 1, \"format\":"));
        sb.Manager.Add(file);
        Assert.NotNull(sb.Manager.ModsFor(Sandbox.Key).Single().Manifest.Json["from_the_future"]);
        sb.Apply("a.mod");
        Assert.Equal("a", sb.Read("a.dll"));
    }

    [Fact]
    public void A_finished_mod_whose_build_step_names_nothing_still_loads()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "a.gdimod");
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", """[ { "op": "build", "with": "test.support/pack", "from": "files" } ]""", OneFile), file);
        Rewrite(file, "mod.json", json => json.Replace("\"files\"", "\"flies\""));
        Assert.Equal("a.mod", Package.Open(file).Manifest.Id);
    }

    // ---- plugins: the file

    static string PluginFolder(Sandbox sb, string extra = "", string type = "SupCom2Support.Plugin", byte[]? library = null)
    {
        var dir = Path.Combine(sb.Root, "plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "test.support", "name": "Test Support", "version": "1.0.0", "game": {{Sandbox.GameJson}}, {{extra}}
              "assembly": "P.dll", "type": "{{type}}" }
            """);
        File.WriteAllBytes(Path.Combine(dir, "P.dll"), library ?? "code"u8.ToArray());
        return dir;
    }

    [Fact]
    public void A_plugin_json_is_checked_when_it_is_packed_and_not_when_the_plugin_is_added()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "p.gdiplugin");
        var wrong = PluginFolder(sb, "\"min_manger\": \"0.6.8\",");
        Assert.Contains("'min_manger' is not something a plugin.json can have. Did you mean 'min_manager'?", Assert.Throws<GdimmException>(() => PluginInfo.Pack(wrong, file)).Message);

        PluginInfo.Pack(PluginFolder(sb), file);
        Rewrite(file, "plugin.json", json => json.Replace("\"format\":", "\"from_the_future\": 1, \"format\":"));
        sb.Manager.Add(file);
        sb.Restart();      // it is read again from its folder among the added plugins
        Assert.Equal("Test Support", Assert.Single(sb.Manager.Plugins()).Name);
        Assert.Empty(sb.Manager.LibraryProblems);
    }

    /// <summary>Uses what came with 0.6.7 and 0.6.8, and is what no plugin can be: made with something it needs.</summary>
    public sealed class NeedsSomething(IPluginHost host) : IPlugin
    {
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost _) { host.Start("a.exe"); return []; }
    }

    [Fact]
    public void The_class_a_plugin_names_has_to_be_a_plugin_and_min_manager_has_to_fit_what_it_uses()
    {
        using var sb = new Sandbox();
        var supcom = File.ReadAllBytes(typeof(SupCom2Support.Plugin).Assembly.Location);
        string? Error(string dir)
        {
            try { PluginCode.CheckLibrary(PluginInfo.Open(dir, making: true)); return null; }
            catch (GdimmException e) { return e.Message; }
        }
        Assert.Null(Error(PluginFolder(sb, library: supcom)));
        Assert.Contains("which is not in P.dll. The plugin in it is SupCom2Support.Plugin", Error(PluginFolder(sb, library: supcom, type: "SupCom2Support.Plugn")));
        Assert.Contains("is not a .NET library", Error(PluginFolder(sb)));
        var tests = File.ReadAllBytes(typeof(AuthorTests).Assembly.Location);
        Assert.Contains("is not a plugin", Error(PluginFolder(sb, library: tests, type: "Gdimm.Tests.AuthorTests")));
        const string nested = "Gdimm.Tests.AuthorTests+NeedsSomething";
        Assert.Contains("host.Start, which GDIMM has since 0.6.8", Error(PluginFolder(sb, library: tests, type: nested)));
        Assert.Null(Error(PluginFolder(sb, "\"min_manager\": \"0.6.8\",", nested, tests)));
    }

    // ---- plugins: Plan and Build

    sealed class Rude(Func<BuildJob, BuildPlan> plan, Action<BuildJob, IBuildOutput> build) : IFileBuilder
    {
        public IReadOnlyList<string> Builds => ["pack"];
        public BuildPlan Plan(string name, BuildJob job) => plan(job);
        public void Build(string name, BuildJob job, IBuildOutput output) => build(job, output);
    }

    static void Put(IBuildOutput output, string file, string text)
    {
        using var stream = output.Create(file);
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>What a player reads when a plugin does this. The game has to be as it was.</summary>
    static string Said(Func<BuildJob, BuildPlan> plan, Action<BuildJob, IBuildOutput> build)
    {
        using var sb = new Sandbox();
        sb.Write("data/index.txt", "index");
        sb.Write("data/other.txt", "other");
        var file = Path.Combine(sb.Root, "p.gdiplugin");
        PluginInfo.Pack(PluginFolder(sb), file);
        sb.Manager.Add(file);
        sb.Manager.TestBuilders = (_, _) => (new Rude(plan, build), "build-1");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "build", "with": "test.support/pack", "from": "files" } ]""", OneFile);
        var before = sb.Snapshot();
        var made = sb.PlanFor("a.mod");
        var message = made.CanApply ? Assert.Throws<GdimmException>(() => sb.Manager.Apply(made)).Message : Assert.Single(made.Blocking).Message;
        Assert.Equal(before, sb.Snapshot());
        Assert.False(Directory.Exists(Path.Combine(sb.GameDir, ".gdimm", "building")));
        Assert.StartsWith("The plugin Test Support ", message);
        return message;
    }

    [Fact]
    public void Build_opens_only_what_Plan_named_in_Reads_and_Plan_opens_anything()
    {
        static BuildPlan LooksAtBoth(BuildJob job, params string[] reads)
        {
            job.OpenOriginal("data/index.txt")!.Dispose();
            job.OpenOriginal("data/other.txt")!.Dispose();
            return new BuildPlan(["data/mods.pak"], reads);
        }
        static void Build(BuildJob job, IBuildOutput output)
        {
            using var other = new StreamReader(job.OpenOriginal("data/other.txt")!);
            Put(output, "data/mods.pak", other.ReadToEnd());
        }
        var message = Said(job => LooksAtBoth(job, "data/index.txt"), Build);
        Assert.Contains("has a mistake that its author has to fix: its Build opens the game's data/other.txt, which its Plan didn't name in Reads", message);
        Assert.Contains("add it to Reads", message);

        // named, in any spelling, it can be opened
        using var sb = new Sandbox();
        sb.Write("data/index.txt", "index");
        sb.Write("data/other.txt", "other");
        sb.Manager.TestBuilders = (_, _) => (new Rude(job => LooksAtBoth(job, @"Data\other.txt"), Build), "build-1");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "build", "with": "test.support/pack", "from": "files" } ]""", OneFile);
        sb.Apply("a.mod");
        Assert.Equal("other", sb.Read("data/mods.pak"));
    }

    [Fact]
    public void Every_broken_rule_is_said_with_the_plugins_name()
    {
        static BuildPlan Pak(BuildJob _) => new(["data/mods.pak"], []);
        static void Nothing(BuildJob _, IBuildOutput __) { }
        Assert.Contains("its Build writes data/else.pak, which its Plan didn't name in Writes", Said(Pak, (_, output) => Put(output, "data/else.pak", "x")));
        Assert.Contains("its Build creates data/mods.pak twice", Said(Pak, (_, output) => { Put(output, "data/mods.pak", "x"); Put(output, "data/mods.pak", "x"); }));
        Assert.Contains("its Plan names data/mods.pak in Writes, but its Build didn't write it", Said(Pak, Nothing));
        Assert.Contains("couldn't build the game's files: The disk is tired.", Said(Pak, (_, _) => throw new InvalidOperationException("The disk is tired.")));
        Assert.Contains("its Plan didn't say which files", Said(_ => null!, Nothing));
        Assert.Contains("its Plan names no file in Writes", Said(_ => new BuildPlan([], []), Nothing));
        Assert.Contains("its Plan names data/A.pak twice in Writes", Said(_ => new BuildPlan(["data/A.pak", "data\\a.pak"], []), Nothing));
        Assert.Contains("'../a.pak': '.' and '..' are not allowed", Said(_ => new BuildPlan(["../a.pak"], []), Nothing));
        Assert.Contains("an empty path in Writes", Said(_ => new BuildPlan(["/"], []), Nothing));
        Assert.Contains("can't put these mods' files into the game: Not today.", Said(_ => throw new InvalidOperationException("Not today."), Nothing));
    }
}
