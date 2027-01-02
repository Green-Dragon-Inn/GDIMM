using System.Reflection;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>A plugin that the player switched off: nothing of it runs, the mods that need it say so, and all the rest of it stays.</summary>
public class PluginOffTests
{
    const string Id = "test.switched";
    const string CallsFile = "GDIMM_TEST_PLUGIN_CALLS";

    /// <summary>Loaded as a plugin from this very library, and writes down what of it is run. A copy that is loaded has statics of its own, so into a file.</summary>
    public sealed class Tells : IPlugin, IFileMaker, IFileBuilder
    {
        static void Note(string what) => File.AppendAllText(Environment.GetEnvironmentVariable(CallsFile)!, what + "\n");
        public Tells() => Note("loaded");
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            Note("pages");
            return [];
        }
        public IReadOnlyList<string> Makes => ["sum"];
        public IReadOnlyList<string> Builds => ["join"];
        public byte[] Make(string name, byte[]? original, byte[] source)
        {
            Note("make");
            return [(byte)source.Length];
        }
        public BuildPlan Plan(string name, BuildJob job)
        {
            Note("plan");
            return new(["all.pak"], []);
        }
        public void Build(string name, BuildJob job, IBuildOutput output)
        {
            Note("build");
            using var all = output.Create("all.pak");
            all.WriteByte(1);
        }
    }

    /// <summary>A sandbox with the plugin in it, and what the plugin wrote down.</summary>
    sealed class Box : IDisposable
    {
        public readonly Sandbox Sb = new();
        string Calls => Path.Combine(Sb.Root, "calls.txt");

        public Box()
        {
            Environment.SetEnvironmentVariable(CallsFile, Calls);
            Add("1.0.0");
        }

        public string Pack(string version, string extra = "")
        {
            var dir = Path.Combine(Sb.Root, "plugin-" + version);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
                { "format": "gdimm-plugin-1", "id": "{{Id}}", "name": "The Switched", "version": "{{version}}", "game": {{Sandbox.GameJson}}, {{extra}} "assembly": "P.dll", "type": "{{typeof(Tells).FullName}}" }
                """);
            File.Copy(typeof(Tells).Assembly.Location, Path.Combine(dir, "P.dll"), overwrite: true);
            var file = Path.Combine(Sb.Root, "packed", $"{Id}-{version}.gdiplugin");
            PluginInfo.Pack(dir, file);
            return file;
        }

        public string Add(string version, string extra = "")
        {
            var said = Assert.Single(Sb.Manager.Add(Pack(version, extra))).Message;
            PluginCode.Forget(Id);
            return said;
        }

        /// <summary>What was run since this was last asked.</summary>
        public string[] Called()
        {
            if (!File.Exists(Calls)) return [];
            var lines = File.ReadAllLines(Calls);
            File.Delete(Calls);
            return [.. lines.Distinct()];
        }

        public void Switch(bool on)
        {
            Sb.Manager.SwitchPlugin(Id, on);
            PluginCode.Forget(Id);      // as the window does
        }

        public (int Code, string Said) Cli(params string[] args)
        {
            var (output, error, text) = (Console.Out, Console.Error, new StringWriter());
            Console.SetOut(text);
            Console.SetError(text);
            try { return ((int)Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])[.. args, "--home", Sb.Manager.Home]])!, text.ToString()); }
            finally
            {
                Console.SetOut(output);
                Console.SetError(error);
            }
        }

        public void Dispose()
        {
            PluginCode.Forget(Id);
            Environment.SetEnvironmentVariable(CallsFile, null);
            Sb.Dispose();
        }
    }

    const string Sum = $$"""[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "derive", "file": "{game}/a.sum", "from": "{game}/a.txt", "with": "{{Id}}/sum" } ]""";
    const string Join = $$"""[ { "op": "build", "with": "{{Id}}/join", "from": "files" } ]""";
    const string Needs = $$"""
        "requires_plugins": [ { "id": "{{Id}}" } ]
        """;
    static Dictionary<string, byte[]> Text(string name) => Sandbox.Files(("files/" + name, name));

    [Theory]
    [InlineData(Sum, "")]
    [InlineData(Join, "")]
    [InlineData(Sum, Needs)]
    [InlineData(Join, Needs)]
    [InlineData("""[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Needs)]
    public void A_mod_that_needs_a_plugin_that_is_off_waits_and_says_where_to_switch_it_on(string install, string extra)
    {
        using var box = new Box();
        var sb = box.Sb;
        sb.Write("a.txt", "the game's");
        sb.Write("a.sum", "s");
        sb.AddMod("a.mod", "1.0.0", install, Text("a.txt"), extra);
        sb.Apply("a.mod");
        var inGame = sb.Snapshot();
        box.Called();

        box.Switch(false);
        var plan = sb.PlanFor("a.mod");
        var problem = Assert.Single(plan.Blocking);
        Assert.Equal(ProblemKind.Missing, problem.Kind);
        Assert.Contains("a.mod needs the plugin The Switched, which is switched off (switch it on under the list of mods, under Settings, or with: gdimm-cli plugins on test.switched)", problem.Message);
        Assert.DoesNotContain("not added", PlanReport.Problems(plan));
        Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan));
        Assert.Equal(inGame, sb.Snapshot());      // what is in the game stays
        Assert.Empty(box.Called());

        // the mod can be taken out without the plugin, and nothing of the plugin is run for that
        sb.Apply();
        Assert.Equal("the game's", sb.Read("a.txt"));
        Assert.Empty(box.Called());

        box.Switch(true);
        sb.Apply("a.mod");
        Assert.Equal(inGame, sb.Snapshot());
    }

    [Fact]
    public void A_plugin_that_is_off_is_not_loaded_and_works_again_when_it_is_on()
    {
        using var box = new Box();
        var sb = box.Sb;
        sb.AddMod("a.mod", "1.0.0", Sum, Text("a.txt"));
        box.Switch(false);
        Assert.False(sb.PlanFor("a.mod").CanApply);
        Assert.Empty(box.Called());
        // it is still there, and so is its game
        Assert.Equal(Id, Assert.Single(sb.Manager.PluginsFor(Sandbox.Key)).Id);
        Assert.Empty(sb.Manager.StrayPlugins());

        box.Switch(true);
        sb.Apply("a.mod");
        Assert.Equal(["loaded", "make"], box.Called());
        Assert.Throws<GdimmException>(() => sb.Manager.SwitchPlugin("test.nobody", false));
    }

    [Fact]
    public void The_choice_survives_a_restart_and_a_second_manager()
    {
        using var box = new Box();
        var window = box.Sb.Manager;
        var line = new Manager(window.Home);
        line.SetOption("theme", "dark");
        window.SwitchPlugin(Id, false);
        line.SetOption("tint", "green");      // saves with what it knew before
        Assert.True(line.PluginOff(Id));
        box.Sb.Restart();
        Assert.True(box.Sb.Manager.PluginOff(Id));
        Assert.Equal("dark", box.Sb.Manager.Option("theme", ""));

        line.SwitchPlugin(Id, true);
        Assert.True(window.PluginOff(Id));
        Assert.True(window.CatchUp());
        Assert.False(window.PluginOff(Id));
        window.SetOption("tint", "");
        Assert.False(new Manager(window.Home).PluginOff(Id));
    }

    [Fact]
    public async Task An_update_of_a_plugin_that_is_off_is_offered_and_leaves_it_off()
    {
        using var box = new Box();
        var feed = Path.Combine(box.Sb.Root, "packed", "feed.json");
        box.Add("1.1.0", $"\"updates\": {JsonValue.Create(new Uri(feed).AbsoluteUri).ToJsonString()},");
        box.Switch(false);
        box.Pack("1.2.0");
        Updates.WriteFeed(Path.GetDirectoryName(feed)!, null, null);
        var (found, _) = await Updates.Check([], box.Sb.Manager.Plugins());
        Assert.Equal((Id, "1.2.0"), (Assert.Single(found).Id, found[0].Version.ToString()));

        Assert.EndsWith("Updated the plugin The Switched: 1.1.0 → 1.2.0. It is still switched off.", box.Add("1.2.0"));
        Assert.True(box.Sb.Manager.PluginOff(Id));
        Assert.Equal("1.2.0", Assert.Single(box.Sb.Manager.Plugins()).Version.ToString());
        box.Sb.Restart();
        Assert.True(box.Sb.Manager.PluginOff(Id));
        Assert.Empty(box.Called());
    }

    [Fact]
    public void Removing_a_plugin_forgets_that_it_was_off()
    {
        using var box = new Box();
        box.Switch(false);
        box.Sb.Manager.RemovePlugin(Id);
        Assert.DoesNotContain(Id, File.ReadAllText(Path.Combine(box.Sb.Manager.Home, "config.json")));
        Assert.DoesNotContain("switched off", box.Add("1.0.0"));
        Assert.False(box.Sb.Manager.PluginOff(Id));

        // the same when its files were changed, and its folder is deleted as one that isn't what was added
        box.Switch(false);
        File.WriteAllText(Path.Combine(box.Sb.Manager.PluginsDir, Id, "new.dll"), "x");
        box.Sb.Manager.Refresh();
        box.Sb.Manager.RemoveStray(Assert.Single(box.Sb.Manager.StrayPlugins()).Folder);
        Assert.False(box.Sb.Manager.PluginOff(Id));
    }

    [Fact]
    public void The_command_line_shows_and_switches_it()
    {
        using var box = new Box();
        bool Off() => new Manager(box.Sb.Manager.Home).PluginOff(Id);
        Assert.DoesNotContain("switched off", box.Cli("plugins").Said);

        var (code, said) = box.Cli("plugins", "off", Id, "--dry-run");
        Assert.Equal((0, false), (code, Off()));
        Assert.Contains("would be switched off", said);
        (code, said) = box.Cli("plugins", "off", Id);
        Assert.Equal((0, true), (code, Off()));
        Assert.Contains("The Switched is switched off.", said);
        Assert.Contains("switched off", box.Cli("plugins").Said);
        Assert.Contains("already off", box.Cli("plugins", "off", Id).Said);

        (code, said) = box.Cli("plugins", "on", Id, "test.nobody");      // all or nothing
        Assert.Equal((1, true), (code, Off()));
        Assert.Contains("There is no plugin 'test.nobody'", said);
        foreach (var wrong in new string[][] { ["plugins", "off"], ["plugins", Id] })
        {
            (code, said) = box.Cli(wrong);
            Assert.Equal(1, code);
            Assert.Contains("usage: gdimm-cli plugins [on|off ID...]", said);
        }
        Assert.Equal(0, box.Cli("plugins", "on", Id).Code);
        Assert.False(Off());
        Assert.Contains("gdimm-cli plugins on|off ID...", box.Cli("plugins", "--help").Said);
        Assert.Empty(box.Called());
    }
}
