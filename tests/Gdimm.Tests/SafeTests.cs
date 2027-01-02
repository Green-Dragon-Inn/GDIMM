using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What a mod can't reach, which plugins are loaded, and the other defects that research on 0.9.0 found.</summary>
public class SafeTests
{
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

    /// <summary>The sandbox with a game made for Linux, and folders that stand for the player's own. Everything a mod here tries to plant is a text.</summary>
    sealed class Own : IDisposable
    {
        public Sandbox Box { get; } = new();
        public string Folders => Path.Combine(Box.Root, "own");
        public string At(string rel) => Path.Combine(Folders, rel.Replace('/', Path.DirectorySeparatorChar));
        int _count;

        /// <param name="homeInData">the manager's home is where it is without GDIMM_HOME: in {data}</param>
        public Own(bool homeInData = false)
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));      // or it would be the Windows one
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", Folders);
            Manager = homeInData ? new Manager(At("data/gdimm")) : Box.Manager;
        }

        public Manager Manager { get; private set; }
        public void Restart() => Manager = new Manager(Manager.Home);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }

        /// <summary>A finished mod whose steps "pack" would have refused, as somebody who means harm makes one.</summary>
        public void AddHostile(string install, params (string Path, string Text)[] files)
        {
            var id = "bad.mod" + _count++;
            var folder = Box.ModFolder(id, "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}/x" } ]""", Sandbox.Files([("files/x.txt", "inert"), .. files]));
            var manifest = Path.Combine(folder, "mod.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"game.exe\"", "\"bin/game\""));
            var file = Path.Combine(Box.Root, id + ".gdimod");
            Package.Pack(folder, file);
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
            {
                var root = JsonNode.Parse(File.ReadAllText(manifest))!;
                root["install"] = JsonNode.Parse(install);
                zip.GetEntry("mod.json")!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("mod.json").Open());
                writer.Write(root.ToJsonString());
            }
            Manager.Add(file);
            var game = Manager.ModsFor(Sandbox.Key)[0].Manifest.Game;
            Manager.SetChosenDir(game, Box.GameDir);
            Manager.SetEnabledIds(Sandbox.Key, [id]);
        }

        public Plan Plan() => Manager.Plan(Manager.Game(Sandbox.Key));
    }

    static readonly string[] LinuxPlaces =
    [
        "{config}/autostart/x.txt", "{config}/AutoStart/x.txt", "{config}/systemd/user/x.service", "{config}/environment.d/x.conf", "{config}/fish/config.fish", "{config}/plasma-workspace/env/x.txt",
        "{config}/git/config", "{config}/gdimm/maker-key.pem", "{data}/applications/x.txt", "{data}/dbus-1/services/x.service", "{data}/systemd/user/x.service", "{data}/gnome-shell/extensions/x/extension.txt",
        "{data}/gdimm/config.json", "{data}/gdimm/plugins/x.y/plugin.json", "{data}/Steam/steam.cfg",
    ];

    static readonly string[] WindowsPlaces =
    [
        "{appdata}/Microsoft/Windows/Start Menu/Programs/Startup/x.txt", "{appdata}/microsoft/windows/start menu/programs/startup/x.txt", "{appdata}/GDIMM/config.json", "{appdata}/GDIMM/plugins/x.y/plugin.json",
        "{documents}/WindowsPowerShell/profile.txt", "{documents}/PowerShell/Modules/x/x.txt", "{localappdata}/Temp/.net/GDIMM/abc/lib.txt", "{localappdata}/Microsoft/WindowsApps/x.txt", "{localappdata}/Programs/Editor/x.txt",
        "{appdata}/Microsoft/Word/STARTUP/x.txt",
    ];

    public static TheoryData<string> Linux => [.. LinuxPlaces];
    public static TheoryData<string> Windows => [.. WindowsPlaces];

    // ---- 1a: where no mod may put anything

    [Theory]
    [MemberData(nameof(Linux))]
    public void A_native_games_mod_cant_plant_anything_that_runs_without_the_game(string to)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own();
        own.AddHostile($$"""[ { "op": "copy", "from": "files/x.txt", "to": "{{to}}" } ]""");
        var plan = own.Plan();
        var problem = Assert.Single(plan.Blocking);
        Assert.Contains("bad.mod0 wants to change files in a place that is off limits to mods", problem.Message);
        Assert.Equal(to, Assert.Single(problem.Files!));
        Assert.Throws<GdimmException>(() => own.Manager.Apply(plan));
        Assert.False(Directory.Exists(own.Folders) && Directory.EnumerateFiles(own.Folders, "*", SearchOption.AllDirectories).Any());
        // and whoever makes such a mod is told before anybody has it
        var folder = own.Box.ModFolder("made.mod", "1.0.0", $$"""[ { "op": "copy", "from": "files/x.txt", "to": "{{to}}" } ]""", Sandbox.Files(("files/x.txt", "inert")));
        Assert.Contains($"{to} is off limits to mods", Assert.Throws<GdimmException>(() => Package.Open(folder)).Message);
        Assert.Contains("is off limits to mods", Cli("pack", folder, "-o", own.Box.Root).Said);
        Assert.Contains("is off limits to mods", Cli("try", folder).Said);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void A_windows_games_mod_cant_either_on_windows_or_in_a_prefix(string to)
    {
        using var own = new Own();
        var path = TargetPath.Parse(to);
        Assert.NotNull(OffLimits.Why(path));
        foreach (var platform in new[] { "windows", "proton" })
        {
            var ctx = new GameContext(new GameRef(Sandbox.Key, null, "Test Game", ["game.exe"], []), own.Box.GameDir, platform, platform == "proton" ? own.Box.Prefix : null, null);
            var limits = new OffLimits(ctx, own.Manager.Home);
            Assert.NotNull(limits.Why(ctx.Resolve(path)));
            Assert.Null(limits.Why(ctx.Resolve(TargetPath.Parse("{documents}/My Games/Test Game/a.ini"))));
            Assert.Null(limits.Why(ctx.Resolve(TargetPath.Parse("{localappdata}/TestGame/Saved/Config/Engine.ini"))));
            Assert.Null(limits.Why(ctx.Resolve(TargetPath.Parse("{appdata}/Microsoft Games/Test/a.cfg"))));
            Assert.Null(limits.Why(ctx.Resolve(TargetPath.Parse("{game}/version.dll"))));
        }
    }

    [Theory]
    [InlineData("""{ "op": "copy", "from": "files/x.txt", "to": "{config}/autostart/a.txt" }""")]
    [InlineData("""{ "op": "copy", "from": "files/x.txt", "to": "{config}/autostart/a.txt", "mode": "config" }""")]
    [InlineData("""{ "op": "remove", "file": "{config}/autostart/a.txt" }""")]
    [InlineData("""{ "op": "patch", "file": "{config}/autostart/a.txt", "bytes": [ { "offset": 0, "old": "61", "new": "62" } ] }""")]
    [InlineData("""{ "op": "delta", "file": "{config}/autostart/a.txt", "patch": "files/x.txt" }""")]
    [InlineData("""{ "op": "ini", "file": "{config}/autostart/a.txt", "set": { "S": { "a": "1" } } }""")]
    [InlineData("""{ "op": "lines", "file": "{config}/autostart/a.txt", "add": ["x"] }""")]
    [InlineData("""{ "op": "archive", "file": "{config}/autostart/a.txt", "create": true, "add": [ { "entry": "a", "text": "x" } ] }""")]
    [InlineData("""{ "op": "derive", "file": "{config}/autostart/a.txt", "from": "{game}/bin/game", "with": "test.support/sum" }""")]
    public void It_is_so_for_every_kind_of_step(string step)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own();
        Directory.CreateDirectory(own.At("config/autostart"));
        File.WriteAllText(own.At("config/autostart/a.txt"), "abc");
        own.AddHostile($"[ {step} ]");
        Assert.Contains(own.Plan().Blocking, p => p.Message.Contains("off limits to mods"));
        Assert.Equal("abc", File.ReadAllText(own.At("config/autostart/a.txt")));
    }

    [Fact]
    public void A_link_to_such_a_place_is_followed_and_looked_at_again_right_before_writing()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own();
        Directory.CreateDirectory(own.At("config/autostart"));
        Directory.CreateSymbolicLink(own.Box.PathOf("mods"), own.At("config/autostart"));
        own.AddHostile("""[ { "op": "copy", "from": "files/x.txt", "to": "{game}/mods/x.txt" } ]""");
        Assert.Contains($"{{game}}/mods/x.txt (it leads to {own.At("config/autostart/x.txt")})", Assert.Single(own.Plan().Blocking).Files!);

        // the folder becomes a link between the plan and the Apply
        Directory.Delete(own.Box.PathOf("mods"));
        Directory.CreateDirectory(own.Box.PathOf("mods"));
        var plan = own.Plan();
        Assert.True(plan.CanApply);
        Directory.Delete(own.Box.PathOf("mods"));
        Directory.CreateSymbolicLink(own.Box.PathOf("mods"), own.At("config/autostart"));
        Assert.Contains("off limits", Assert.Throws<GdimmException>(() => own.Manager.Apply(plan)).Message);
        Assert.Empty(Directory.EnumerateFiles(own.At("config/autostart")));

        // a link to anywhere else is the player's own doing
        Directory.Delete(own.Box.PathOf("mods"));
        Directory.CreateDirectory(Path.Combine(own.Box.Root, "big disk"));
        Directory.CreateSymbolicLink(own.Box.PathOf("mods"), Path.Combine(own.Box.Root, "big disk"));
        own.Manager.Apply(own.Plan());
        Assert.True(File.Exists(Path.Combine(own.Box.Root, "big disk", "x.txt")));
    }

    [Fact]
    public void The_real_folders_stay_off_limits_and_the_home_folder_with_them()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own();
        var home = Path.Combine(own.Box.Root, "me");
        var pc = new OffLimits.Pc { Home = home, Roots = [("config", Path.Combine(home, ".config")), ("data", Path.Combine(home, ".local/share"))], Whole = [("/etc", "x"), (Path.Combine(home, "bin"), "x")], Program = [Path.Combine(home, "Apps/GDIMM")] };
        GameContext Game(string dir, string platform, string? prefix = null) => new(new GameRef(Sandbox.Key, null, "Test Game", ["game.exe"], []), Path.Combine(home, dir), platform, prefix, null);

        // a Steam library in the hidden folder Steam has: the game there is the game's, and the rest isn't
        var native = new OffLimits(Game(".local/share/Steam/steamapps/common/Game", "linux"), Path.Combine(home, ".local/share/gdimm"), pc);
        string? Native(string rel) => native.Why(Path.Combine(home, rel));
        Assert.Null(Native(".local/share/Steam/steamapps/common/Game/bin/libmod.so"));
        Assert.Null(Native(".config/unity3d/Maker/Game/prefs"));
        Assert.Null(Native(".local/share/Game/saves/1.sav"));
        foreach (var rel in new[] { ".bashrc", ".profile", ".zshrc", ".xprofile", ".ssh/authorized_keys", ".local/bin/ls", "bin/ls", "Documents/a.txt", ".local/share/Steam/steamapps/common/Other/a.txt", ".local/share/gdimm/mods/a.gdimod", ".config/autostart/a.desktop", ".config/fish/config.fish", "Apps/GDIMM/lib.so", "Games/Other/.gdimm/state.json" })
            Assert.True(Native(rel) is not null, rel);
        Assert.NotNull(native.Why("/etc/xdg/autostart/x.desktop"));

        // plain Wine's "My Documents" can be the home folder itself
        var prefix = Path.Combine(home, ".wine");
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c/users/me"));
        Directory.CreateSymbolicLink(Path.Combine(prefix, "drive_c/users/me/Documents"), home);
        var wine = new OffLimits(Game(".wine/drive_c/Game", "proton", prefix), null, pc);
        string? InWine(string rel) => wine.Why(Path.Combine(prefix, "drive_c", rel));
        Assert.Null(InWine("Game/dinput8.dll"));
        Assert.Null(InWine("users/me/Documents/Game/options.ini"));
        Assert.Null(InWine("users/me/AppData/Roaming/Game/options.ini"));
        foreach (var rel in new[] { "users/me/Documents/.bashrc", "users/me/Documents/.config/autostart/x", "users/me/AppData/Roaming/Microsoft/Windows/Start Menu/Programs/Startup/x", "ProgramData/Microsoft/Windows/Start Menu/Programs/Startup/x", "windows/system32/x.dll", "../user.reg" })
            Assert.True(InWine(rel) is not null, rel);
    }

    [Fact]
    public void A_manager_that_lies_in_or_above_the_games_folder_keeps_only_its_own_files()
    {
        using var own = new Own();
        var ctx = new GameContext(new GameRef(Sandbox.Key, null, "Test Game", ["game.exe"], []), own.Box.GameDir, "proton", null, null);
        foreach (var dir in new[] { own.Box.GameDir, own.Box.Root })
        {
            var limits = new OffLimits(ctx, Path.Combine(dir, "gdimm-data"), new OffLimits.Pc { Home = own.At("home"), Program = [dir] });
            Assert.Null(limits.Why(own.Box.PathOf("version.dll")));
            foreach (var mine in new[] { "GDIMM.exe", "gdimm-cli", "gdimm-data/config.json", ".gdimm-update/download" }) Assert.True(limits.Why(Path.Combine(dir, mine)) is not null, mine);
        }
        Assert.NotNull(new OffLimits(ctx, null, new OffLimits.Pc { Home = own.At("home"), Program = [own.Box.PathOf("tools")] }).Why(own.Box.PathOf("tools/version.dll")));
    }

    [Fact]
    public void Programs_go_into_the_game_and_nowhere_else()
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var (name, text) in new[] { ("a.dat", "#!/bin/sh\n"), ("a.dat", "\x7f" + "ELF and more"), ("a.dll", "MZ" + new string(' ', 100)), ("a.desktop", "inert"), ("A.PS1", "inert") })
        {
            using var own = new Own();
            own.AddHostile($$"""[ { "op": "copy", "from": "files/p", "to": "{config}/Test Game" } ]""", ($"files/p/{name}", text), ("files/p/a.txt", "fine"));
            var problem = Assert.Single(own.Plan().Blocking);
            Assert.Contains("a program outside the game's folder", problem.Message);
            Assert.Equal($"{{config}}/Test Game/{name}", Assert.Single(problem.Files!));
            var folder = own.Box.ModFolder("made.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{config}/Test Game" } ]""", Sandbox.Files(($"files/{name}", text)));
            Assert.Contains("mods can put programs only into {game}", Assert.Throws<GdimmException>(() => Package.Open(folder)).Message);
            own.AddHostile("""[ { "op": "copy", "from": "files/p", "to": "{game}/mods" } ]""", ($"files/p/{name}", text));
            Assert.True(own.Plan().CanApply);
        }
        // text that a step writes counts, too
        using var lines = new Own();
        lines.AddHostile("""[ { "op": "lines", "file": "{config}/Test Game/run", "add": ["#!/bin/sh"] } ]""");
        Assert.Contains("a script", Assert.Single(lines.Plan().Blocking).Message);
    }

    [Fact]
    public void What_an_older_manager_let_a_mod_plant_still_goes_out()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own();
        own.AddHostile("""[ { "op": "copy", "from": "files/x.txt", "to": "{config}/harmless/x.txt" } ]""");
        own.Manager.Apply(own.Plan());
        // as 0.9.0 would have written it
        Directory.Move(own.At("config/harmless"), own.At("config/autostart"));
        var state = own.Box.PathOf(".gdimm/state.json");
        File.WriteAllText(state, File.ReadAllText(state).Replace("harmless", "autostart"));
        own.Manager.MarkRecord(own.Manager.Game(Sandbox.Key).Context!);
        own.Manager.Apply(own.Manager.Plan(own.Manager.Game(Sandbox.Key), allOff: true));
        Assert.False(Directory.Exists(own.At("config/autostart")));
    }

    // ---- 1b: only plugins that were added

    static void PlantPlugin(string plugins, string id = "test.maker", string folder = "")
    {
        var dir = Path.Combine(plugins, folder.Length > 0 ? folder : id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "Planted", "version": "1.0.0", "game": {{Sandbox.GameJson}}, "assembly": "P.dll", "type": "P" }
            """);
        File.WriteAllText(Path.Combine(dir, "P.dll"), "a dummy library");
    }

    [Fact]
    public void A_mod_cant_plant_a_plugin_or_write_the_record_of_them()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var own = new Own(homeInData: true);
        own.AddHostile("""[ { "op": "copy", "from": "files/plug", "to": "{data}/gdimm/plugins/test.planted" }, { "op": "remove", "file": "{data}/gdimm/config.json" } ]""", ("files/plug/plugin.json", "{}"), ("files/plug/P.dll", "a dummy"));
        Assert.Equal(3, Assert.Single(own.Plan().Blocking).Files!.Count);
        Assert.Empty(own.Manager.Plugins());
    }

    [Fact]
    public void A_folder_that_nobody_added_is_shown_and_not_loaded()
    {
        using var sb = new Sandbox();
        PlantPlugin(sb.Manager.PluginsDir);
        sb.Restart();
        Assert.Empty(sb.Manager.Plugins());
        Assert.Empty(sb.Manager.PluginsFor(Sandbox.Key));
        Assert.Empty(sb.Manager.Games());
        var stray = Assert.Single(sb.Manager.StrayPlugins());
        Assert.Equal("not added by you: not loaded", stray.Message);
        var said = Cli("plugins", "--home", sb.Manager.Home).Said;
        Assert.Contains("No plugins.", said);
        Assert.Contains("not added by you: not loaded", said);
        Assert.Contains($"gdimm-cli add \"{stray.Folder}\"", said);

        // the way that is named there makes it one that was added
        Assert.Equal(0, Cli("add", stray.Folder, "--home", sb.Manager.Home).Code);
        sb.Restart();
        Assert.Equal("test.maker", Assert.Single(sb.Manager.Plugins()).Id);
        Assert.Empty(sb.Manager.StrayPlugins());

        // the same files under another name are not that plugin
        PlantPlugin(sb.Manager.PluginsDir, folder: "elsewhere");
        sb.Manager.Refresh();
        Assert.Single(sb.Manager.Plugins());
        sb.Manager.RemoveStray(Assert.Single(sb.Manager.StrayPlugins()).Folder);
        Assert.Empty(sb.Manager.StrayPlugins());
        Assert.Single(sb.Manager.Plugins());
        Assert.Throws<GdimmException>(() => sb.Manager.RemoveStray(sb.Manager.ModsDir));
    }

    [Theory]
    [InlineData("P.dll")]
    [InlineData("plugin.json")]
    [InlineData("new.dll")]
    public void A_plugin_that_was_changed_since_is_not_loaded_until_it_is_added_again(string file)
    {
        using var sb = new Sandbox();
        PlantPlugin(Path.Combine(sb.Root, "dist"), folder: "p");
        sb.Manager.Add(Path.Combine(sb.Root, "dist", "p"));
        var path = Path.Combine(sb.Manager.PluginsDir, "test.maker", file);
        File.WriteAllText(path, File.Exists(path) ? File.ReadAllText(path) + " " : "x");
        sb.Manager.Refresh();
        Assert.Empty(sb.Manager.Plugins());
        Assert.Equal("changed since you added it: not loaded", Assert.Single(sb.Manager.StrayPlugins()).Message);

        // whoever makes it builds it somewhere and adds that folder each time
        sb.Manager.Add(Path.Combine(sb.Root, "dist", "p"));
        Assert.Single(sb.Manager.Plugins());
        File.WriteAllText(Path.Combine(sb.Root, "dist", "p", "P.dll"), "the next build");
        Assert.Contains("another build", Assert.Single(sb.Manager.Add(Path.Combine(sb.Root, "dist", "p"))).Message);
        Assert.Equal("the next build", File.ReadAllText(Assert.Single(sb.Manager.Plugins()).AssemblyPath));

        sb.Manager.RemovePlugin("test.maker");
        PlantPlugin(sb.Manager.PluginsDir);
        sb.Manager.Refresh();
        Assert.False(Assert.Single(sb.Manager.StrayPlugins()).Changed);
    }

    [Fact]
    public void What_is_shown_of_a_plugin_that_is_not_loaded_claims_no_signature_it_has_not()
    {
        using var sb = new Sandbox();
        PlantPlugin(Path.Combine(sb.Root, "dist"), folder: "p");
        var (key, file) = (MakerKey.Make(Path.Combine(sb.Root, "maker.key")), Path.Combine(sb.Root, "p.gdiplugin"));
        PluginInfo.Pack(Path.Combine(sb.Root, "dist", "p"), file);
        Signatures.Sign(file, [key]);
        sb.Manager.Add(file);

        // switched off, all that its plugin.json and the record say is still there to show
        sb.Manager.SwitchPlugin("test.maker", false);
        var off = Assert.Single(sb.Manager.Plugins());
        Assert.StartsWith("Signed, key ", sb.Manager.SignatureOf(off));

        // other files in its place have its id, and with it what the manager remembers of the signed ones: that is not said of these
        File.WriteAllText(off.AssemblyPath, "somebody else's");
        sb.Manager.Refresh();
        var changed = Assert.Single(sb.Manager.StrayPlugins());
        Assert.Equal((off.Name, off.Version, off.Location), (changed.Plugin.Name, changed.Plugin.Version, changed.Plugin.Location));
        Assert.StartsWith("None for these files", changed.Signature);
        Assert.StartsWith("Changed since you added it: not loaded.", changed.Explained);

        PlantPlugin(sb.Manager.PluginsDir, id: "test.planted");
        sb.Manager.Refresh();
        var planted = Assert.Single(sb.Manager.StrayPlugins(), s => !s.Changed);
        Assert.StartsWith("Not known", planted.Signature);
        Assert.StartsWith("Not added by you: not loaded.", planted.Explained);
    }

    [Fact]
    public void Code_that_changed_after_it_was_looked_at_is_not_run()
    {
        using var sb = new Sandbox();
        PlantPlugin(Path.Combine(sb.Root, "dist"), id: "test.late", folder: "p");
        sb.Manager.Add(Path.Combine(sb.Root, "dist", "p"));
        var info = Assert.Single(sb.Manager.Plugins());
        File.Copy(typeof(MakerTests).Assembly.Location, info.AssemblyPath, overwrite: true);
        try { Assert.Contains("was changed", Assert.Throws<GdimmException>(() => PluginCode.Load(info)).Message); }
        finally { PluginCode.Forget("test.late"); }
    }

    [Fact]
    public void Plugins_from_before_are_taken_over_once_and_never_again()
    {
        using var sb = new Sandbox();
        var home = Path.Combine(sb.Root, "old home");
        PlantPlugin(Path.Combine(home, "plugins"));
        File.WriteAllText(Path.Combine(home, "config.json"), """{ "options": { "theme": "dark" } }""");
        Assert.Equal("test.maker", Assert.Single(new Manager(home).Plugins()).Id);

        PlantPlugin(Path.Combine(home, "plugins"), id: "test.later");
        Assert.Equal("test.maker", Assert.Single(new Manager(home).Plugins()).Id);
        Assert.Equal("test.later", Assert.Single(new Manager(home).StrayPlugins()).Plugin.Id);
        Assert.Equal("dark", new Manager(home).Option("theme", ""));

        // choices that can't be read say nothing about a first start
        File.WriteAllText(Path.Combine(home, "config.json"), "{ broken");
        Assert.Empty(new Manager(home).Plugins());

        // a home with no plugins has had its first start, too
        var empty = Path.Combine(sb.Root, "new home");
        _ = new Manager(empty);
        PlantPlugin(Path.Combine(empty, "plugins"));
        Assert.Empty(new Manager(empty).Plugins());
    }

    // ---- 2: a pattern that isn't there

    const string Find = """[ { "op": "patch", "file": "{game}/a.bin", "find": [ { "pattern": "0f 84 ?? ?? 00 00 8b c1", "replace": "90 e9 ?? ?? 00 00 ?? ??" } ] } ]""";

    [Fact]
    public void New_bytes_that_are_there_by_accident_are_not_taken_for_the_patch()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("a.bin", [1, 2, 0x90, 0xe9, 5, 6, 0, 0, 7, 8]);
        sb.AddMod("a.mod", "1.0.0", Find);
        Assert.Contains("this isn't the version of the game the mod was made for", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
        // not even when all of it fits: who did it isn't known
        sb.WriteBytes("a.bin", [1, 2, 0x90, 0xe9, 5, 6, 0, 0, 0x8b, 0xc1]);
        Assert.Contains("something else than GDIMM has patched the file already", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
    }

    [Fact]
    public void Two_mods_with_the_same_pattern_are_still_fine_together()
    {
        using var sb = new Sandbox();
        byte[] stock = [1, 2, 0x0f, 0x84, 5, 6, 0, 0, 0x8b, 0xc1, 9];
        sb.WriteBytes("a.bin", stock);
        sb.AddMod("a.mod", "1.0.0", Find);
        sb.AddMod("b.mod", "1.0.0", Find);
        sb.Apply("a.mod", "b.mod");
        Assert.Equal<byte>([1, 2, 0x90, 0xe9, 5, 6, 0, 0, 0x8b, 0xc1, 9], File.ReadAllBytes(sb.PathOf("a.bin")));
        sb.Apply("b.mod");
        sb.Apply();
        Assert.Equal(stock, File.ReadAllBytes(sb.PathOf("a.bin")));
    }

    // ---- 3: the prefix in the game's own library

    [Fact]
    public void The_prefix_is_the_one_in_the_library_the_game_is_in()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var sb = new Sandbox();
        var (first, second) = (Path.Combine(sb.Root, "one"), Path.Combine(sb.Root, "two"));
        string Pfx(string library) => Path.Combine(library, "steamapps", "compatdata", "222", "pfx");
        Directory.CreateDirectory(Pfx(first));      // left over from before the game was moved
        Directory.CreateDirectory(Path.Combine(second, "steamapps", "common", "Moved"));
        File.WriteAllText(Path.Combine(second, "steamapps", "common", "Moved", "game.exe"), "x");
        File.WriteAllText(Path.Combine(second, "steamapps", "appmanifest_222.acf"), """ "AppState" { "appid" "222" "name" "Moved" "installdir" "Moved" "buildid" "7" } """);
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", first + Path.PathSeparator + second);
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var game = new GameRef("steam:222", 222, "Moved", ["game.exe"], []);
        Assert.Equal(Pfx(first), GameContext.Locate(game, null, out _)!.PrefixDir);      // there is no other
        Directory.CreateDirectory(Pfx(second));
        Assert.Equal(Pfx(second), GameContext.Locate(game, null, out _)!.PrefixDir);
        Assert.Equal(Pfx(second), GameContext.Locate(game, Path.Combine(second, "steamapps", "common", "Moved"), out _)!.PrefixDir);
    }

    // ---- 4: many files

    [Fact]
    public void A_mod_of_many_files_is_added_and_applied_in_moments_and_nothing_stays_open()
    {
        using var sb = new Sandbox();
        sb.AddMod("big.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}/data" } ]""", Enumerable.Range(0, 6000).ToDictionary(i => $"files/{i / 100}/{i}.txt", i => Encoding.UTF8.GetBytes("file " + i)));
        var package = Assert.Single(sb.Manager.Library());
        var watch = Stopwatch.StartNew();
        package.VerifyAll();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"{watch.Elapsed}");      // it took 35 s, and now a fraction of one
        sb.Apply("big.mod");
        Assert.Equal("file 5999", sb.Read("data/59/5999.txt"));

        // kept open by one thread: another one, and a plugin, read the same file all the same
        using (Package.KeepOpen([package]))
        {
            using var first = package.OpenApart("files/0/1.txt");
            Assert.Equal("file 2", package.ReadText("files/0/2.txt"));
            Assert.Equal("file 3", Task.Run(() => package.ReadText("files/0/3.txt")).Result);
            Assert.Equal("file 1", new StreamReader(first).ReadToEnd());
        }
        using (new FileStream(package.Location, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }      // free to be replaced
        Assert.Equal("file 4", package.ReadText("files/0/4.txt"));
    }

    // ---- 5: an update that brings a file of the name a mod added

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void An_update_that_brings_a_file_a_mod_had_added_holds_the_mod(bool listed, bool anotherBuild)
    {
        using var box = new RevertTests.SteamBox(null);
        var folder = box.Box.ModFolder("my.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/Data/patch_1.pak", "from GDIMM")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        box.Manager.Add(Package.Pack(folder, Path.Combine(box.Box.Root, "my.gdimod")).Location);
        var key = box.Game.Game.Key;
        box.Manager.SetEnabledIds(key, ["my.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        box.Write("Data/patch_1.pak", "the game's own patch");
        box.Appmanifest(build: anotherBuild ? "78" : "77");
        if (listed) box.WriteManifest([.. box.Original.Select(f => (f.Key, (long)f.Value.Length, 0u)), ("Data/patch_1.pak", 20L, 0u)]);
        var plan = box.Manager.Plan(box.Game);
        if (!listed || !anotherBuild)
        {
            Assert.Empty(plan.Held);      // nothing says that it is the game's
            return;
        }
        Assert.Equal("my.mod", Assert.Single(plan.Held).Id);
        box.Manager.Apply(plan);
        Assert.Equal("the game's own patch", box.Read("Data/patch_1.pak"));
        // and it is the original from then on
        box.Manager.ApplyAnyway(box.Game, "my.mod");
        box.Manager.Apply(box.Manager.Plan(box.Game));
        Assert.Equal("from GDIMM", box.Read("Data/patch_1.pak"));
        box.Manager.Apply(box.Manager.Plan(box.Game, allOff: true));
        Assert.Equal("the game's own patch", box.Read("Data/patch_1.pak"));
    }

    // ---- 6: a list in another order

    static string Line(string line) => $$"""[ { "op": "lines", "file": "{game}/Mods.txt", "add": ["{{line}}"] } ]""";
    const string Everyone = """ "multiplayer": "everyone" """;

    static Sandbox WithList(params string[] order)
    {
        var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", Line("A"), extra: Everyone);
        sb.AddMod("b.mod", "1.0.0", Line("B"), extra: Everyone);
        sb.AddMod("c.own", "1.0.0", Line("C"));
        sb.Apply("a.mod", "b.mod", "c.own");
        Assert.Equal("A\nB\nC\n", sb.Read("Mods.txt"));
        if (order.Length == 0) return sb;
        sb.Write("Mods.txt", string.Join("\n", order) + "\n");
        sb.Apply("a.mod", "b.mod", "c.own");
        Assert.Equal(string.Join("\n", order) + "\n", sb.Read("Mods.txt"));
        return sb;
    }

    [Fact]
    public void Lists_in_different_orders_have_different_codes_and_compare_says_so()
    {
        (string Multiplayer, string All, string Report, IReadOnlyList<AppliedMod> Applied) Of(params string[] order)
        {
            using var sb = WithList(order);
            sb.Restart();      // as it is read from the record
            var applied = sb.State.Applied;
            return (Fingerprint.Of(applied), Fingerprint.OfAll(applied), sb.Manager.Report(sb.Game), applied);
        }
        var plain = Of();
        var mine = Of("A", "mine", "B", "C");      // a line of the player's own between them changes nothing in the order
        Assert.Equal((plain.Multiplayer, plain.All), (mine.Multiplayer, mine.All));

        var turned = Of("B", "A", "C");
        Assert.NotEqual(plain.Multiplayer, turned.Multiplayer);
        Assert.NotEqual(plain.All, turned.All);
        foreach (var (here, there) in new[] { (plain, turned), (turned, plain) })
            Assert.Contains("lines in mods.txt are in another order here than there", Assert.Single(Fingerprint.Compare(here.Applied, Fingerprint.ParseReport(there.Report)!)));
        Assert.Empty(Fingerprint.Compare(turned.Applied, Fingerprint.ParseReport(Of("B", "A", "C").Report.Replace("\n", " "))!));

    }

    [Fact]
    public void A_list_of_mods_that_not_everyone_needs_only_counts_in_the_code_over_all_mods()
    {
        (string Multiplayer, string All, string Report, IReadOnlyList<AppliedMod> Applied) Of(bool turned)
        {
            using var sb = new Sandbox();
            sb.AddMod("a.own", "1.0.0", Line("A"));
            sb.AddMod("b.own", "1.0.0", Line("B"));
            sb.Apply("a.own", "b.own");
            if (turned) sb.Write("Mods.txt", "B\nA\n");
            if (turned) sb.Apply("a.own", "b.own");
            var applied = sb.State.Applied;
            return (Fingerprint.Of(applied), Fingerprint.OfAll(applied), sb.Manager.Report(sb.Game), applied);
        }
        var (plain, moved) = (Of(false), Of(true));
        Assert.Equal(plain.Multiplayer, moved.Multiplayer);
        Assert.NotEqual(plain.All, moved.All);
        Assert.Empty(Fingerprint.Compare(plain.Applied, Fingerprint.ParseReport(moved.Report)!));
        Assert.Single(Fingerprint.CompareLocalOrders(plain.Applied, Fingerprint.ParseReport(moved.Report)!));
    }

    // ---- 7: what is left out of a package, and programs that Steam's wrapper keeps encrypted

    [Fact]
    public void Pack_names_the_files_with_a_dot_that_it_leaves_out()
    {
        using var sb = new Sandbox();
        var folder = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.txt", "a"), ("files/.hidden", "b"), (".gitignore", "x"), (".git/config", "x"), ("files/.cfg/c.txt", "c")));
        var (code, said) = Cli("pack", folder, "-o", sb.Root);
        Assert.True(code == 0, said);
        Assert.Contains("2 files are not in the package, because names that begin with a dot are left out: files/.cfg/c.txt, files/.hidden", said);
        File.Delete(Path.Combine(folder, "files", ".hidden"));
        Directory.Delete(Path.Combine(folder, "files", ".cfg"), recursive: true);
        Assert.DoesNotContain("begin with a dot", Cli("pack", folder, "-o", sb.Root).Said);
    }

    /// <summary>The head of a Windows program with one section of code and another one, and nothing that could run.</summary>
    static byte[] Exe(string second, bool noise)
    {
        var exe = new byte[0x400 + 0x4000];
        "MZ"u8.CopyTo(exe);
        BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(exe.AsSpan(0x80));
        BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(0x86), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(0x94), 0xE0);
        var at = 0x80 + 24 + 0xE0;
        foreach (var (name, flags) in new[] { (".text", 0x60000020u), (second, 0xE0000020u) })
        {
            Encoding.ASCII.GetBytes(name).CopyTo(exe.AsSpan(at));
            BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(at + 16), name == ".text" ? 0x4000 : 0);
            BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(at + 20), 0x400);
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(at + 36), flags);
            at += 40;
        }
        if (noise) new Random(1).NextBytes(exe.AsSpan(0x400));
        else for (var i = 0x400; i < exe.Length; i++) exe[i] = (byte)(i % 40);
        return exe;
    }

    [Fact]
    public void A_program_that_steams_wrapper_encrypts_is_called_that_and_not_another_version()
    {
        Assert.True(SteamWrapper.Encrypts(Exe(".bind", noise: true)));
        Assert.False(SteamWrapper.Encrypts(Exe(".bind", noise: false)));      // wrapped, and its code can be read
        Assert.False(SteamWrapper.Encrypts(Exe(".data", noise: true)));
        Assert.False(SteamWrapper.Encrypts("MZ"u8));
        Assert.False(SteamWrapper.Encrypts(Exe(".bind", noise: true).AsSpan(0, 0x90)));

        using var sb = new Sandbox();
        sb.WriteBytes("a.bin", Exe(".bind", noise: true));
        sb.AddMod("a.mod", "1.0.0", Find);
        var said = Assert.Single(sb.PlanFor("a.mod").Blocking).Message;
        Assert.Contains("DRM wrapper", said);
        Assert.Contains("in memory while the game runs", said);
        Assert.DoesNotContain("version of the game the mod was made for", said);
        Assert.Contains("DRM wrapper", Cli("try", sb.ModFolder("a.mod", "1.0.0", Find), "--from", sb.GameDir).Said);
        sb.WriteBytes("a.bin", Exe(".bind", noise: false));
        Assert.Contains("version of the game the mod was made for", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
    }
}
