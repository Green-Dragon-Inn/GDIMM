using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>The command line as the maker of a mod or a plugin uses it, called as it is, and what a plugin can ask of the manager since 0.9.0.</summary>
public class MakerTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    static Dictionary<string, byte[]> OneFile => Sandbox.Files(("files/a.dll", "a"));

    /// <summary>Runs gdimm-cli. What it printed, errors too.</summary>
    static (int Code, string Said) Cli(params string[] args)
    {
        var (console, errors) = (Console.Out, Console.Error);
        using var text = new StringWriter();
        Console.SetOut(text);
        Console.SetError(text);
        try { return ((int)Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [args])!, text.ToString()); }
        finally
        {
            Console.SetOut(console);
            Console.SetError(errors);
        }
    }

    static string Edit(string file, string from, string to)
    {
        var text = File.ReadAllText(file);
        Assert.Contains(from, text);
        File.WriteAllText(file, text.Replace(from, to));
        return file;
    }

    /// <summary>A folder with a plugin from this very library: one that makes no mistakes, or one of the others below.</summary>
    static string PluginFolder(Sandbox sb, Type type, string name = "dist", string id = "test.maker", string extra = "", string above = "plugin")
    {
        var dir = Path.Combine(sb.Root, above, name);
        Directory.CreateDirectory(dir);
        if (!extra.Contains("min_manager")) extra += "\"min_manager\": \"0.6.8\",";      // what other classes in this library use
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "Maker's Tools", "version": "1.0.0", "game": {{Sandbox.GameJson}}, {{extra}} "assembly": "P.dll", "type": "{{type.FullName}}" }
            """);
        File.Copy(typeof(MakerTests).Assembly.Location, Path.Combine(dir, "P.dll"), overwrite: true);
        PluginCode.Forget(id);
        return dir;
    }

    sealed class Page(string title, Func<View> build) : IPluginPage
    {
        public string Title => title;
        public View Build() => build();
    }

    public sealed class Good : IPlugin
    {
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            host.Say("hello from " + host.Game.Name);
            return [new Page("First", () => new View()), new Page("Second", () => new View())];
        }
    }
    public sealed class NoPages : IPlugin
    {
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => throw new InvalidDataException("no saves here");
    }
    public sealed class BadPage : IPlugin
    {
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new Page("Broken", () => throw new InvalidDataException("nothing to draw"))];
    }
    public sealed class NoStart : IPlugin
    {
        public NoStart() => throw new InvalidDataException("no luck");
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [];
    }

    // ---- options and help

    [Fact]
    public void An_option_is_never_a_name_and_every_command_explains_itself()
    {
        using var sb = new Sandbox();
        var here = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(sb.Root);
        try
        {
            var before = Directory.GetFileSystemEntries(sb.Root).Order().ToList();
            var (code, said) = Cli("init", "--help");
            Assert.Equal(0, code);
            Assert.Contains("gdimm-cli init DIR --plugin", said);
            Assert.DoesNotContain("gdimm-cli pack", said);
            (code, said) = Cli("init", "--plugn", "x");
            Assert.Equal(1, code);
            Assert.Contains("init has no option --plugn", said);
            Assert.Contains("gdimm-cli init DIR", said);
            foreach (var command in new[] { "pack", "try", "inspect", "add", "option", "feed", "sign", "keygen", "sha256", "delta", "status", "on", "games" })
            {
                Assert.Equal(1, Cli(command, "--nonsense", "--home", sb.Manager.Home).Code);
                Assert.StartsWith("  gdimm-cli " + command, Cli(command, "-h").Said);
            }
            Assert.Contains("needs a value", Cli("pack", "x", "-o", "--release").Said);
            Assert.Contains("needs a value", Cli("games", "--home", "--yes-please").Said);
            Assert.Contains("is not a command", Cli("zork", "--x", "--home", sb.Manager.Home).Said);
            Assert.Equal(before, Directory.GetFileSystemEntries(sb.Root).Order());
        }
        finally { Directory.SetCurrentDirectory(here); }
    }

    [Fact]
    public void A_switch_takes_what_people_type_and_a_value_can_begin_with_a_minus()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, OneFile, """ "settings": [ { "id": "fog", "type": "boolean", "default": false }, { "id": "n", "type": "integer", "default": 1 }, { "id": "t", "type": "text", "default": "x" } ] """);
        string Set(string id, string value)
        {
            var (code, said) = Cli("option", "Test", "a.mod", id, value, "--home", sb.Manager.Home);
            return code == 0 ? new Manager(sb.Manager.Home).SettingsOf(Sandbox.Key, "a.mod").GetValueOrDefault(id, "default") : said;
        }
        foreach (var word in new[] { "on", "YES", "1", "true" })
        {
            Assert.Equal("true", Set("fog", word));
            Assert.Equal("default", Set("fog", "default"));
        }
        foreach (var word in new[] { "off", "no", "0", "False" })
        {
            Set("fog", "on");
            Assert.Equal("default", Set("fog", word));
        }
        Assert.Contains("use true or false", Set("fog", "maybe"));
        Assert.Equal("-5", Set("n", "-5"));
        Assert.Equal("yes", Set("t", "yes"));      // only a switch
    }

    // ---- init

    [Fact]
    public void The_id_that_init_writes_is_as_the_guide_says()
    {
        using var sb = new Sandbox();
        var dir = Path.Combine(sb.Root, "m");
        Assert.Equal(0, Cli("init", dir).Code);
        var text = File.ReadAllText(Path.Combine(dir, "mod.json"));
        Assert.Contains("\"id\": \"thegame.mymod\"", text);
        Assert.Contains("a short name for the game, a dot, the mod", text);
        Edit(Path.Combine(dir, "mod.json"), "\"steam_appid\": 0", "\"steam_appid\": 4242");
        File.WriteAllText(Path.Combine(dir, "files", "a.txt"), "a");
        Assert.Contains("OK.", Cli("try", dir).Said);
    }

    [Fact]
    public void The_plugin_that_init_writes_builds_packs_and_has_its_page()
    {
        using var sb = new Sandbox();
        Directory.CreateDirectory(Path.Combine(sb.Root, "plugin-api"));
        File.Copy(typeof(IPlugin).Assembly.Location, Path.Combine(sb.Root, "plugin-api", "Gdimm.Plugin.Api.dll"));
        var dir = Path.Combine(sb.Root, "my first-plugin");
        var (code, said) = Cli("init", dir, "--plugin");
        Assert.Equal(0, code);
        Assert.Contains("dotnet build", said);
        Assert.DoesNotContain("note:", said);
        Assert.False(File.Exists(Path.Combine(dir, "mod.json")));
        Assert.Contains("already there", Cli("init", dir, "--plugin").Said);

        using (var build = Process.Start(new ProcessStartInfo("dotnet", ["build", Path.Combine(dir, "MyFirstPlugin.csproj"), "-c", "Release", "-o", Path.Combine(dir, "out"), "-nodeReuse:false"]) { RedirectStandardOutput = true })!)
        {
            var output = build.StandardOutput.ReadToEnd();
            build.WaitForExit();
            Assert.True(build.ExitCode == 0, output);
            Assert.Contains("0 Warning(s)", output);
        }
        Assert.False(File.Exists(Path.Combine(dir, "out", "Gdimm.Plugin.Api.dll")));
        var dist = Directory.CreateDirectory(Path.Combine(dir, "dist")).FullName;
        File.Copy(Path.Combine(dir, "out", "MyFirstPlugin.dll"), Path.Combine(dist, "MyFirstPlugin.dll"));
        File.Copy(Edit(Path.Combine(dir, "plugin.json"), "\"steam_appid\": 0", "\"steam_appid\": 4242"), Path.Combine(dist, "plugin.json"));
        (code, said) = Cli("try", dist);
        Assert.True(code == 0, said);
        Assert.Contains("what is on its page: My page. That works.", said);
        (code, said) = Cli("pack", dist, "-o", sb.Root + "/");
        Assert.True(code == 0, said);
        Assert.Single(Directory.GetFiles(sb.Root, "My-Plugin-0.1.0-dev.*.gdiplugin"));
    }

    // ---- try

    [Fact]
    public void Try_loads_a_plugin_asks_for_its_pages_and_says_what_it_did_not_try()
    {
        using var sb = new Sandbox();
        var (code, said) = Cli("try", PluginFolder(sb, typeof(Good)));
        Assert.Equal(0, code);
        Assert.Contains("Trying the plugin Maker's Tools 1.0.0 in a pretend Test Game", said);
        Assert.Contains("hello from Test Game", said);
        Assert.Contains("First, Second. That works.", said);
        Assert.Contains("Not tried: what the buttons", said);
        Assert.Contains("--keep", said);

        foreach (var (type, words) in new[] { (typeof(NoPages), "failed while making its pages (CreatePages): no saves here"), (typeof(BadPage), "describing its page 'Broken' (Build): nothing to draw"), (typeof(NoStart), "can't be loaded: no luck") })
        {
            (code, said) = Cli("try", PluginFolder(sb, type));
            Assert.NotEqual(0, code);
            Assert.Contains("PROBLEM: the plugin Maker's Tools", said);
            Assert.Contains(words, said);
            Assert.DoesNotContain("OK", said);
        }
        // with a mod beside it, too
        (code, said) = Cli("try", PluginFolder(sb, typeof(BadPage)), sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile));
        Assert.Equal(3, code);
        Assert.Contains("exactly as they were.", said);
        Assert.DoesNotContain("OK", said);
        PluginCode.Forget("test.maker");
    }

    const string Switched = """[ { "op": "copy", "from": "files", "to": "{game}", "when": { "setting": { "fog": "true" } } } ]""";
    const string Fog = """ "settings": [ { "id": "fog", "label": "Fog", "type": "boolean", "default": false }, { "id": "n", "label": "Number", "type": "integer", "default": 1, "max": 5 } ] """;

    [Fact]
    public void Try_says_when_a_mod_changes_nothing_and_takes_other_settings()
    {
        using var sb = new Sandbox();
        var (a, b) = (sb.ModFolder("a.mod", "1.0.0", Switched, OneFile, Fog), sb.ModFolder("b.mod", "1.0.0", CopyAll, Sandbox.Files(("files/b.dll", "b")), Fog));
        var (code, said) = Cli("try", a);
        Assert.Equal(0, code);
        Assert.Contains("with the settings as they are, this changes nothing in the game. Its steps depend on fog (now false)", said);
        Assert.DoesNotContain("OK", said);

        (code, said) = Cli("try", a, "--set", "fog=on", "--set", "n=3");
        Assert.Equal(0, code);
        Assert.Contains("{game}/a.dll", said);
        Assert.Contains("Tried with fog=true, n=3.", said);
        Assert.Contains("OK.", said);

        Assert.Contains("has no setting 'frog' (it has: fog, n)", Cli("try", a, "--set", "frog=on").Said);
        Assert.Contains("Number: the largest value is 5", Cli("try", a, "--set", "n=9").Said);
        Assert.Contains("write it as ID=VALUE", Cli("try", a, "--set", "fog").Said);
        Assert.Contains("a.mod.fog or b.mod.fog", Cli("try", a, b, "--set", "fog=on").Said);
        Assert.Contains("there is no mod 'c.mod'", Cli("try", a, b, "--set", "c.mod.fog=on").Said);
        (code, said) = Cli("try", a, b, "--set", "a.mod.fog=on");
        Assert.Equal(0, code);
        Assert.Contains("{game}/a.dll", said);
    }

    [Fact]
    public void Try_says_when_the_game_has_the_mods_files_already()
    {
        using var sb = new Sandbox();
        sb.Write("a.dll", "a");
        var mod = sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile);
        var (code, said) = Cli("try", mod, "--from", sb.GameDir);
        Assert.Equal(0, code);
        Assert.Contains("a.mod: the game already has these files, exactly as they are in the mod, so nothing is changed.", said);
        Assert.DoesNotContain("OK", said);
        sb.Write("a.dll", "another");
        Assert.Contains("OK.", Cli("try", mod, "--from", sb.GameDir).Said);
    }

    [Fact]
    public void Try_keep_says_how_to_look_at_it_and_leaves_the_real_places_alone()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var before = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            // a Linux game's {config} is the player's own folder, unless it is a pretend one
            var mine = Path.Combine(sb.Root, "my-config");
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", mine);
            var dir = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{config}/thegame" } ]""", OneFile);
            Edit(Path.Combine(dir, "mod.json"), "\"game.exe\"", "\"bin/game\"");
            var (code, said) = Cli("try", dir, "--keep");
            Assert.True(code == 0, said);
            Assert.Contains("{config}/thegame/a.dll", said);
            Assert.False(Directory.Exists(mine));
            Assert.Equal(mine, Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

            var root = said.Split('\n').Single(l => l.StartsWith("Kept: "))["Kept: ".Length..];
            try
            {
                foreach (var (name, folder) in new[] { ("GDIMM_HOME", "home"), ("GDIMM_STEAM_ROOTS", "no-steam"), ("GDIMM_PREFIX", "pfx"), ("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data") })
                    Assert.Contains($"{name}='{Path.Combine(root, folder)}'", said);
                Assert.Contains($"rm -r '{root}'", said);
                // what the window finds there
                Assert.Equal(Path.Combine(root, "game"), new Manager(Path.Combine(root, "home")).Game(Sandbox.Key).Context!.GameDir);
            }
            finally { Directory.Delete(root, recursive: true); }
        }
        finally { Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", before); }
    }

    // ---- pack

    [Fact]
    public void Pack_refuses_a_wrong_kind_of_text_and_a_manager_that_does_not_exist_yet()
    {
        using var sb = new Sandbox();
        foreach (var extra in new[] { "\"description\": 5", "\"homepage\": true", "\"after_install\": [\"x\"]", "\"updates\": 1" })
            Assert.Contains("must be text in quotes", Cli("pack", sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile, extra)).Said);
        Assert.Contains("authors: must be a list of texts", Cli("pack", sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile, "\"authors\": 5")).Said);
        foreach (var (extra, words) in new[] { ("\"description\": 5,", "description: must be text in quotes"), ("\"authors\": [5],", "authors: must be a list of texts"), ("\"min_manager\": \"99.0\",", $"asks for GDIMM 99.0, and this is {ManagerInfo.Version}") })
        {
            var (code, said) = Cli("pack", PluginFolder(sb, typeof(Good), extra: extra));
            Assert.Equal(1, code);
            Assert.Contains(words, said);
        }
        Assert.Contains($"asks for GDIMM 99.0, and this is {ManagerInfo.Version}", Cli("pack", sb.ModFolder("a.mod", "1.0.0", CopyAll, OneFile, "\"min_manager\": \"99.0\"")).Said);
    }

    [Fact]
    public void Pack_names_both_files_it_looks_for()
    {
        using var sb = new Sandbox();
        foreach (var command in new[] { "pack", "inspect", "try" })
        {
            var (code, said) = Cli(command, sb.GameDir);
            Assert.Equal(1, code);
            Assert.Contains("mod.json", said);
            Assert.Contains("plugin.json", said);
        }
        Assert.Contains("no such folder", Cli("pack", sb.PathOf("nowhere"), "--bump", "patch").Said);
    }

    [Theory]
    [InlineData("Map: Wetaskiwin, Alberta", "Map-Wetaskiwin-Alberta")]
    [InlineData("Zombies Aren't Real", "Zombies-Arent-Real")]
    [InlineData("  Dr. Who - v1.5 ... ", "Dr-Who-v1.5")]
    [InlineData("My_Mod", "My_Mod")]
    [InlineData("中文", "a.mod")]
    public void A_packed_file_has_a_tidy_name_without_spaces(string name, string stem) => Assert.Equal(stem + "-1.0.0.gdimod", PackName.For(name, "a.mod", "1.0.0", ".gdimod"));

    [Fact]
    public void A_releases_files_are_recognised_by_their_new_names_and_by_the_old_ones()
    {
        string? Version(string file, string name) => new Offered("mod", null, file, null, null, "", 0, "", "", null, false).VersionOf("mod", "a.mod", name)?.ToString();
        const string map = "Map: Wetaskiwin, Alberta";
        Assert.Equal("1.0.0", Version(PackName.For(map, "a.mod", "1.0.0", ".gdimod"), map));
        Assert.Equal("1.0.0-dev.1a2b3c4d", Version("Map-Wetaskiwin-Alberta-1.0.0-dev.1a2b3c4d.gdimod", map));
        Assert.Equal("1.0.0", Version("Map_ Wetaskiwin_ Alberta 1.0.0.gdimod", map));      // packed before 0.9.0
        Assert.Equal("1.0.0", Version("Map_.Wetaskiwin_.Alberta.1.0.0.gdimod", map));      // and uploaded to GitHub
        Assert.Equal("1.0.0", Version("中文 1.0.0.gdimod".Replace("中文", "__"), "中文"));
        Assert.Null(Version("Map-2-1.0.0.gdimod", "Map"));
        Assert.Equal("1.0.0", Version("Map-2-1.0.0.gdimod", "Map 2"));
    }

    [Fact]
    public void The_record_of_a_plugins_releases_outlives_the_folder_of_built_files()
    {
        using var sb = new Sandbox();
        var (dist, record) = (PluginFolder(sb, typeof(Good)), Path.Combine(sb.Root, "plugin", ".gdimm-releases.test.maker.json"));
        string[] pack = ["pack", dist, "--release", "-o", Path.Combine(sb.Root, "out") + "/"];
        var (code, said) = Cli(pack);
        Assert.True(code == 0, said);
        Assert.Contains($"{record} records it: commit that file", said);
        Assert.False(File.Exists(Path.Combine(dist, ".gdimm-releases.json")));

        Directory.Delete(dist, recursive: true);
        PluginFolder(sb, typeof(Good));
        Assert.Equal(0, Cli(pack).Code);      // the same again
        File.WriteAllText(Path.Combine(dist, "more.txt"), "x");
        (code, said) = Cli(pack);
        Assert.Equal(1, code);
        Assert.Contains("was already released with other contents", said);

        // one from before, in the folder itself, counts and is taken along
        File.Move(record, Path.Combine(dist, ".gdimm-releases.json"));
        Assert.Contains("was already released with other contents", Cli(pack).Said);
        Edit(Path.Combine(dist, "plugin.json"), "\"version\": \"1.0.0\"", "\"version\": \"1.0.1\"");
        Assert.Equal(0, Cli(pack).Code);
        Assert.Equal(["1.0.0", "1.0.1"], JsonNode.Parse(File.ReadAllText(record))!.AsObject().Select(v => v.Key));

        // a folder with the source in it keeps its own
        var whole = PluginFolder(sb, typeof(Good), "whole", above: "other");
        File.WriteAllText(Path.Combine(whole, "Plugin.cs"), "// source");
        Assert.Equal(0, Cli("pack", whole, "--release", "-o", Path.Combine(sb.Root, "out") + "/").Code);
        Assert.True(File.Exists(Path.Combine(whole, ".gdimm-releases.json")));
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(sb.Root, "other")));
        PluginCode.Forget("test.maker");
    }

    // ---- what a plugin can ask of the host

    // asked for by name: AuthorTests takes this very library for a plugin's, one that uses nothing newer than 0.6.8
    static IReadOnlyList<string> FilesOf(GameMod mod) => (IReadOnlyList<string>)typeof(GameMod).GetProperty("Files")!.GetValue(mod)!;

    [Fact]
    public void A_plugin_is_told_which_files_a_mod_has_in_the_game()
    {
        using var sb = new Sandbox();
        sb.Write("old.txt", "the game's");
        sb.Write("Maps/own.map", "the player's");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "remove", "file": "{game}/old.txt" } ]""", Sandbox.Files(("files/maps/a.map", "a"), ("files/shared.dll", "s")));
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "copy", "from": "doc.ini", "to": "{documents}/Game/doc.ini" } ]""", Sandbox.Files(("files/shared.dll", "s"), ("doc.ini", "x")));
        var view = new PluginView(sb.Manager, sb.Game.Context!);
        Assert.All(view.Mods, m => Assert.Empty(FilesOf(m)));
        sb.Apply("a.mod", "b.mod");
        Assert.Equal([OperatingSystem.IsWindows() ? "{game}/maps/a.map" : "{game}/Maps/a.map", "{game}/shared.dll"], FilesOf(view.Mods[0]));
        Assert.Equal(["{documents}/Game/doc.ini", "{game}/shared.dll"], FilesOf(view.Mods[1]));
        Assert.Equal(view.Mods, view.Mods);      // two answers about the same are the same
        sb.Apply("b.mod");
        Assert.Empty(FilesOf(view.Mods[0]));
        File.WriteAllText(sb.PathOf(".gdimm/state.json"), "{ broken");
        Assert.All(view.Mods, m => Assert.Empty(FilesOf(m)));
    }

    [Fact]
    public void A_plugin_can_have_a_folder_shown_and_nothing_else()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, OneFile);
        sb.Write("Maps/own.map", "x");
        var view = new PluginView(sb.Manager, sb.Game.Context!);
        var slash = Path.DirectorySeparatorChar;
        Assert.Equal(sb.GameDir + slash, view.FolderToOpen(""));
        Assert.Equal(sb.PathOf("Maps") + slash, view.FolderToOpen("Maps/"));
        Assert.Equal(sb.Root + slash, view.FolderToOpen(sb.Root));
        foreach (var no in new[] { "game.exe", sb.PathOf("game.exe"), "nowhere", "../pfx", "https://example.org/", "steam://run/1" })
            Assert.Throws<InvalidOperationException>(() => view.FolderToOpen(no));
    }

    /// <summary>A plugin's library whose code asks for one member of the API.</summary>
    static void Library(string file, MethodInfo member)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("P"), typeof(object).Assembly);
        var type = assembly.DefineDynamicModule("P").DefineType("P.Plugin", TypeAttributes.Public | TypeAttributes.Class, typeof(object), [typeof(IPlugin)]);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        var code = type.DefineMethod("CreatePages", MethodAttributes.Public | MethodAttributes.Virtual, typeof(IReadOnlyList<IPluginPage>), [typeof(IPluginHost)]).GetILGenerator();
        code.Emit(OpCodes.Callvirt, member);      // it is read, never run
        code.Emit(OpCodes.Ldnull);
        code.Emit(OpCodes.Ret);
        type.CreateType();
        assembly.Save(file);
    }

    [Fact]
    public void A_plugin_that_uses_what_came_with_0_9_0_has_to_say_so()
    {
        using var sb = new Sandbox();
        foreach (var (shown, member) in new[] { ("host.OpenFolder", typeof(IPluginHost).GetMethod("OpenFolder")!), ("host.ShowMods", typeof(IPluginHost).GetMethod("ShowMods")!), ("GameMod.Files", typeof(GameMod).GetProperty("Files")!.GetMethod!) })
        {
            var dir = Path.Combine(sb.Root, shown);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
                { "format": "gdimm-plugin-1", "id": "test.new", "name": "New", "version": "1.0.0", "game": {{Sandbox.GameJson}}, "min_manager": "0.8.5", "assembly": "P.dll", "type": "P.Plugin" }
                """);
            Library(Path.Combine(dir, "P.dll"), member);
            Assert.Contains($"it uses {shown}, which GDIMM has since 0.9.0", Assert.Throws<GdimmException>(() => PluginCode.CheckLibrary(PluginInfo.Open(dir, making: true))).Message);
            // not "making": the manager these tests are of can be one from before that number
            Edit(Path.Combine(dir, "plugin.json"), "0.8.5", "0.9.0");
            PluginCode.CheckLibrary(PluginInfo.Open(dir));
        }
    }

    [Fact]
    public void A_handler_that_holds_the_window_up_is_written_down_once()
    {
        using var sb = new Sandbox();
        var before = ErrorLog.LogFile;
        ErrorLog.LogFile = Path.Combine(sb.Root, "errors.log");
        try
        {
            var plugin = PluginInfo.Open(PluginFolder(sb, typeof(Good), id: "test.slow"));
            ErrorLog.Slow(plugin, "the button 'Quick'", TimeSpan.FromSeconds(0.9));
            Assert.False(File.Exists(ErrorLog.LogFile));
            ErrorLog.Slow(plugin, "the button 'Load'", TimeSpan.FromSeconds(6.04));
            ErrorLog.Slow(plugin, "the button 'Load'", TimeSpan.FromSeconds(7));
            ErrorLog.Slow(plugin, "the input 'name'", TimeSpan.FromSeconds(2));
            var log = File.ReadAllText(ErrorLog.LogFile);
            Assert.Contains("the plugin test.slow 1.0.0 (Maker's Tools)", log);
            Assert.Contains("the button 'Load' held the window up for 6.0 s.", log);
            Assert.Equal(3, log.Split("held the window up").Length);
        }
        finally { ErrorLog.LogFile = before; }
    }
}
