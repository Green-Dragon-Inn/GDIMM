using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the manager tells a plugin about its game, what it writes down about a plugin that fails, two managers at once, and the menu entry.</summary>
public class HostTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    static Dictionary<string, byte[]> File1(string name) => Sandbox.Files(("files/" + name, name));

    // ---- two managers on one home folder

    [Fact]
    public void Two_managers_that_change_different_things_in_turn_keep_each_others_changes()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, File1("a.dll"));
        sb.AddMod("b.mod", "1.0.0", CopyAll, File1("b.dll"));
        sb.AddMod("c.mod", "1.0.0", CopyAll, File1("c.dll"));
        sb.Manager.SetEnabledIds(Sandbox.Key, ["c.mod"]);
        var window = sb.Manager;
        var line = new Manager(window.Home);

        window.SetOption("theme", "dark");
        line.SetEnabled(Sandbox.Key, "a.mod", true);                    // another part of the file
        window.SetEnabled(Sandbox.Key, "b.mod", true);                  // the same list
        line.SetPinned(Sandbox.Key, "a.mod", "1.0.0", true);
        window.SetEnabled(Sandbox.Key, "c.mod", false);
        line.SetOption("tint", "green");
        window.SetChosenDir(window.Library()[0].Manifest.Game, sb.GameDir);
        line.SetOption("theme", "light");                               // the same thing: whoever was last

        foreach (var manager in new[] { line, new Manager(window.Home) })
        {
            Assert.Equal(["a.mod", "b.mod"], manager.EnabledIds(Sandbox.Key).Order());
            Assert.Equal("green", manager.Option("tint", ""));
            Assert.Equal("light", manager.Option("theme", ""));
            Assert.Equal(["1.0.0"], manager.Pinned(Sandbox.Key, "a.mod").Select(v => v.ToString()));
            Assert.Equal(sb.GameDir, manager.ChosenDir(Sandbox.Key));
        }
    }

    [Fact]
    public void Two_managers_can_save_at_the_same_moment()
    {
        using var sb = new Sandbox();
        var home = sb.Manager.Home;
        Parallel.For(0, 8, n =>
        {
            var manager = new Manager(home);
            for (var i = 0; i < 10; i++) manager.SetOption($"option_{n}_{i}", "x");
        });
        var after = new Manager(home);
        for (var n = 0; n < 8; n++)
            for (var i = 0; i < 10; i++) Assert.Equal("x", after.Option($"option_{n}_{i}", ""));
    }

    [Fact]
    public void A_manager_that_stays_open_catches_up_with_mods_that_another_one_added()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, File1("a.dll"));
        var line = new Manager(sb.Manager.Home);
        Assert.False(line.CatchUp());
        Assert.Single(line.Library());
        sb.AddMod("b.mod", "1.0.0", CopyAll, File1("b.dll"));
        Assert.True(line.CatchUp());
        Assert.Equal(["a.mod", "b.mod"], line.Library().Select(p => p.Manifest.Id));
        Assert.False(line.CatchUp());
    }

    [Fact]
    public void A_config_that_cannot_be_read_is_kept_aside_and_does_not_stop_a_save()
    {
        using var sb = new Sandbox();
        sb.Manager.SetOption("theme", "dark");
        var file = Path.Combine(sb.Manager.Home, "config.json");
        File.WriteAllText(file, "{ broken");
        sb.Manager.SetOption("tint", "green");
        Assert.Equal("{ broken", File.ReadAllText(file + ".unreadable"));
        var after = new Manager(sb.Manager.Home);
        Assert.Equal(("dark", "green"), (after.Option("theme", ""), after.Option("tint", "")));
    }

    [Fact]
    public void While_one_manager_applies_another_neither_recovers_its_journal_nor_applies()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "dll-override", "dlls": { "winhttp": "native,builtin" } } ]""", File1("winhttp.dll"));
        sb.AddMod("b.mod", "1.0.0", CopyAll, File1("b.dll"));
        _ = sb.Game;
        sb.Manager.SetEnabledIds(Sandbox.Key, ["a.mod"]);
        var other = new Manager(sb.Manager.Home);
        var othersPlan = other.Plan(other.Game(Sandbox.Key));
        var steps = new List<string>();
        sb.Manager.Apply(sb.Manager.Plan(sb.Game), step =>
        {
            // "Wine settings" is said after the last file, when the journal is complete and the state isn't saved yet
            steps.Add(step);
            Assert.Empty(other.State(othersPlan.Context).Applied);
            Assert.True(File.Exists(GameState.JournalFile(othersPlan.Context)));
            Assert.Contains("Another GDIMM", Assert.Throws<GdimmException>(() => other.Apply(othersPlan)).Message);
        });
        Assert.Contains("Wine settings", steps);
        Assert.Equal(["a.mod"], other.State(othersPlan.Context).Applied.Select(a => a.Id));
        Assert.False(File.Exists(GameState.JournalFile(othersPlan.Context)));
        sb.Apply();
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    // ---- the version in use

    [Fact]
    public void Removing_a_version_leaves_the_choice_of_another_one_alone()
    {
        using var sb = new Sandbox();
        foreach (var version in new[] { "1.0.0", "1.1.0", "1.2.0", "1.3.0" }) sb.AddMod("a.mod", version, CopyAll, Sandbox.Files(("files/a.dll", version)));
        string InUse() => sb.Manager.Library().Single().Manifest.Version.ToString();
        sb.Manager.UseVersion(Sandbox.Key, "a.mod", "1.2.0");
        sb.Manager.Remove(Sandbox.Key, "a.mod", "1.1.0");
        Assert.Equal("1.2.0", InUse());
        sb.Manager.Remove(Sandbox.Key, "a.mod", "1.2.0");      // the chosen one itself: the newest of what is left
        Assert.Equal("1.3.0", InUse());
        sb.AddMod("a.mod", "1.4.0", CopyAll, Sandbox.Files(("files/a.dll", "1.4.0")));
        sb.Manager.UseVersion(Sandbox.Key, "a.mod", "1.0.0");
        sb.Manager.Remove(Sandbox.Key, "a.mod");
        Assert.Empty(sb.Manager.Library());
        Assert.DoesNotContain("a.mod", File.ReadAllText(Path.Combine(sb.Manager.Home, "config.json")));
    }

    // ---- what a plugin is told

    [Fact]
    public void A_plugin_is_told_which_mods_are_on_and_in_the_game_and_whether_Apply_has_something_to_do()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, File1("a.dll"), "\"multiplayer\": \"everyone\"");
        sb.AddMod("b.mod", "1.0.0", CopyAll, File1("b.dll"), "\"multiplayer\": \"local\"");
        var view = new PluginView(sb.Manager, sb.Game.Context!);
        Assert.Equal([new("a.mod", "a.mod", "1.0.0", false, null), new("b.mod", "b.mod", "1.0.0", false, null)], view.Mods);
        Assert.False(view.HasUnappliedChanges);
        Assert.Equal("VANILLA", view.Fingerprint);

        sb.Manager.SetEnabledIds(Sandbox.Key, ["a.mod", "b.mod"]);
        Assert.True(view.HasUnappliedChanges);
        Assert.All(view.Mods, m => Assert.True(m is { On: true, InGame: false }));
        sb.Manager.Apply(sb.Manager.Plan(sb.Game), _ => Assert.True(view.HasUnappliedChanges));
        Assert.False(view.HasUnappliedChanges);
        Assert.All(view.Mods, m => Assert.True(m is { On: true, InGame: true, VersionInGame: "1.0.0" }));
        var applied = sb.State.Applied;
        Assert.Equal((Fingerprint.OfAll(applied), Fingerprint.Of(applied)), (view.Fingerprint, view.MultiplayerFingerprint));
        Assert.NotEqual(view.Fingerprint, view.MultiplayerFingerprint);

        // a newer version in the list, a game file somebody changed, a mod whose file left the list
        sb.AddMod("a.mod", "1.1.0", CopyAll, Sandbox.Files(("files/a.dll", "newer")));
        Assert.Equal(new GameMod("a.mod", "a.mod", "1.1.0", true, "1.0.0"), view.Mods[0]);
        Assert.True(view.HasUnappliedChanges);
        sb.Apply("a.mod", "b.mod");
        File.Delete(sb.PathOf("b.dll"));
        Assert.True(view.HasUnappliedChanges);
        File.Delete(sb.Manager.Library().Single(p => p.Manifest.Id == "b.mod").Location);
        sb.Manager.Refresh();
        Assert.Contains(new GameMod("b.mod", "b.mod", "1.0.0", false, "1.0.0"), view.Mods);

        File.WriteAllText(sb.PathOf(".gdimm/state.json"), "{ broken");
        Assert.True(view.HasUnappliedChanges);
    }

    [Fact]
    public void A_plugin_gets_paths_as_the_manager_resolves_them()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, File1("a.dll"));
        sb.Write("Data/Options.INI", "x");
        var ctx = sb.Game.Context!;
        var view = new PluginView(sb.Manager, ctx);
        Assert.Equal(sb.PathOf(OperatingSystem.IsWindows() ? "data/options.ini" : "Data/Options.INI"), view.PathOf("data\\options.ini"));
        Assert.Equal(sb.PathOf(OperatingSystem.IsWindows() ? "data/new.ini" : "Data/new.ini"), view.PathOf("data/new.ini"));
        Assert.Equal(sb.GameDir, view.PathOf(""));
        Assert.Throws<InvalidOperationException>(() => view.PathOf("../elsewhere"));
        Assert.Throws<ArgumentException>(() => view.FolderOf("desktop"));
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(Path.Combine(sb.Prefix, "drive_c", "users", "steamuser", "Documents"), view.FolderOf("documents"));
        Assert.Equal(Path.Combine(sb.Prefix, "drive_c", "users", "steamuser", "AppData", "LocalLow"), view.FolderOf("locallow"));
        Assert.Null(new PluginView(sb.Manager, new GameContext(ctx.Game, ctx.GameDir, "proton", null, null)).FolderOf("documents"));
        Assert.Null(new PluginView(sb.Manager, new GameContext(ctx.Game, ctx.GameDir, "linux", null, null)).FolderOf("documents"));
    }

    // ---- what a plugin throws

    /// <summary>Loaded as a plugin from this very library.</summary>
    public sealed class Breaks : IPlugin, IFileMaker, IFileBuilder
    {
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [];
        public IReadOnlyList<string> Makes => ["sig"];
        public IReadOnlyList<string> Builds => ["pack", "never"];
        public byte[] Make(string name, byte[]? original, byte[] source) => throw new InvalidDataException("the stamp has no room");
        public BuildPlan Plan(string name, BuildJob job) => name == "never" ? throw new InvalidDataException("not with this game") : new(["data.pak"], []);
        public void Build(string name, BuildJob job, IBuildOutput output) => throw new InvalidDataException("the pack is full");
    }

    public sealed class NeverStarts : IPlugin
    {
        public NeverStarts() => throw new InvalidDataException("no luck today");
        public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [];
    }

    static void AddPlugin(Sandbox sb, string id, Type type)
    {
        var dir = Path.Combine(sb.Root, "plugin-" + id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "The Stamper", "version": "1.2.3", "game": {{Sandbox.GameJson}}, "assembly": "P.dll", "type": "{{type.FullName}}" }
            """);
        File.Copy(typeof(HostTests).Assembly.Location, Path.Combine(dir, "P.dll"));
        var file = Path.Combine(sb.Root, id + ".gdiplugin");
        PluginInfo.Pack(dir, file);
        sb.Manager.Add(file);
        PluginCode.Forget(id);
    }

    [Fact]
    public void What_a_plugin_throws_is_in_the_log_whole_and_the_player_reads_its_name_and_the_message()
    {
        using var sb = new Sandbox();
        var before = ErrorLog.LogFile;
        ErrorLog.LogFile = Path.Combine(sb.Root, "errors.log");
        try
        {
            AddPlugin(sb, "test.breaks", typeof(Breaks));
            sb.Write("a.pak", "the game's");
            sb.Write("a.sig", "sig");
            sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "derive", "file": "{game}/a.sig", "from": "{game}/a.pak", "with": "test.breaks/sig" } ]""", File1("a.pak"));
            sb.AddMod("b.mod", "1.0.0", """[ { "op": "build", "with": "test.breaks/pack", "from": "files" } ]""", File1("b.txt"));
            sb.AddMod("c.mod", "1.0.0", """[ { "op": "build", "with": "test.breaks/never", "from": "files" } ]""", File1("c.txt"));

            var said = Assert.Single(sb.PlanFor("a.mod").Blocking).Message;
            Assert.Contains("the plugin The Stamper couldn't make {game}/a.sig: the stamp has no room", said);
            Assert.DoesNotContain("test.breaks", said);
            _ = sb.PlanFor("a.mod");
            Assert.Contains("not with this game", Assert.Single(sb.PlanFor("c.mod").Blocking).Message);
            var plan = sb.PlanFor("b.mod");
            Assert.Contains("The plugin The Stamper couldn't build the game's files: the pack is full", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);

            var log = File.ReadAllText(ErrorLog.LogFile);
            Assert.Contains("the plugin test.breaks 1.2.3 (The Stamper), making 'sig'", log);
            Assert.Contains("the plugin test.breaks 1.2.3 (The Stamper), planning 'never'", log);
            Assert.Contains("the plugin test.breaks 1.2.3 (The Stamper), building 'pack'", log);
            Assert.Contains("System.IO.InvalidDataException: the stamp has no room", log);
            Assert.Contains("HostTests.Breaks.Make(", log);      // the stack
            Assert.Equal(2, log.Split("the stamp has no room").Length);      // planned several times, written once

            AddPlugin(sb, "test.never", typeof(NeverStarts));
            var never = sb.Manager.Plugins().Single(p => p.Id == "test.never");
            Assert.Equal("no luck today", Assert.Throws<GdimmException>(() => PluginCode.Load(never)).Message);
            Assert.Contains("NeverStarts..ctor()", File.ReadAllText(ErrorLog.LogFile));

            ErrorLog.FromPlugin(never, "the lobby answered 503");
            Assert.Contains("the plugin test.never 1.2.3 (The Stamper) says" + Environment.NewLine + "the lobby answered 503", File.ReadAllText(ErrorLog.LogFile));
        }
        finally
        {
            ErrorLog.LogFile = before;
            PluginCode.Forget("test.breaks");
            PluginCode.Forget("test.never");
        }
    }

    // ---- the menu entry

    [Fact]
    public void The_menu_entry_names_the_program_and_its_picture_and_can_be_taken_away_again()
    {
        using var sb = new Sandbox();
        var data = Path.Combine(sb.Root, "data");
        var programs = Path.Combine(sb.Root, "my games", "GDIMM 100%");
        Assert.Contains("There is no GDIMM program", Assert.Throws<GdimmException>(() => DesktopEntry.Write(sb.Root, data)).Message);
        Assert.False(Directory.Exists(data));

        Directory.CreateDirectory(programs);
        File.WriteAllText(Path.Combine(programs, "GDIMM"), "");
        var written = DesktopEntry.Write(programs, data);
        Assert.Equal(written, DesktopEntry.Write(programs, data));      // again: the same files
        var lines = File.ReadAllLines(Path.Combine(data, "applications", "gdimm.desktop"));
        Assert.Equal("[Desktop Entry]", lines[0]);
        if (!OperatingSystem.IsWindows()) Assert.Contains($"Exec=\"{programs.Replace("%", "%%")}/GDIMM\"", lines);
        Assert.Contains("StartupWMClass=GDIMM", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("MimeType"));
        var icon = lines.Single(l => l.StartsWith("Icon="))["Icon=".Length..];
        if (!OperatingSystem.IsWindows()) Assert.Equal("PNG"u8.ToArray(), File.ReadAllBytes(icon)[1..4]);
        Assert.Contains("Exec=\"/a\\\\\"b\\\\$c\\\\\\\\d\"", DesktopEntry.Text("/a\"b$c\\d", "/i.png"));

        Assert.Equal(written, DesktopEntry.Remove(data));
        Assert.All(written, f => Assert.False(File.Exists(f)));
        Assert.Empty(DesktopEntry.Remove(data));
    }

    [Fact]
    public void The_menu_entry_goes_where_XDG_DATA_HOME_says()
    {
        var before = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "xdg-test");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", folder);
            Assert.Equal(folder, DesktopEntry.DataHome());
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", "not/a/whole/path");
            Assert.EndsWith("share", DesktopEntry.DataHome());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", before);
        }
    }
}
