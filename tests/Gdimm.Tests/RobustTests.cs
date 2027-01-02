using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What must hold when things go wrong around an Apply: permissions, a cut, a full drive, another Wine prefix, a shared one.</summary>
public class RobustTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const UnixFileMode Program = (UnixFileMode)0b111_101_101, Plain = (UnixFileMode)0b110_100_100;      // 755 and 644

    [UnsupportedOSPlatform("windows")]
    static UnixFileMode Mode(Sandbox sb, string rel) => File.GetUnixFileMode(sb.PathOf(rel));

    // ---- 1: permissions

    [Fact]
    public void A_patched_or_replaced_program_can_still_be_run_and_so_can_the_original_that_comes_back()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.Write("run.x86_64", "ABCDEFGH");
        sb.Write("tool.sh", "#!/bin/sh");
        sb.Write("gone.sh", "#!/bin/sh");
        foreach (var file in new[] { "run.x86_64", "tool.sh", "gone.sh" }) File.SetUnixFileMode(sb.PathOf(file), Program);
        sb.AddMod("a.mod", "1.0.0", """
            [ { "op": "patch", "file": "{game}/run.x86_64", "bytes": [ { "offset": 0, "old": "41", "new": "5a" } ] },
              { "op": "copy", "from": "files", "to": "{game}" }, { "op": "remove", "file": "{game}/gone.sh" } ]
            """, Sandbox.Files(("files/tool.sh", "#!/bin/bash")));
        sb.Apply("a.mod");
        Assert.Equal("ZBCDEFGH", sb.Read("run.x86_64"));
        Assert.Equal(Program, Mode(sb, "run.x86_64"));
        Assert.Equal(Program, Mode(sb, "tool.sh"));
        File.SetUnixFileMode(sb.PathOf("tool.sh"), Plain);      // the original's own is on record, whatever became of the mod's file
        sb.Restart();
        sb.Apply();
        Assert.Equal("ABCDEFGH", sb.Read("run.x86_64"));
        foreach (var file in new[] { "run.x86_64", "tool.sh", "gone.sh" }) Assert.Equal(Program, Mode(sb, file));
    }

    [Fact]
    public void A_copy_step_can_bring_a_program()
    {
        using var sb = new Sandbox();
        sb.Write("old.sh", "the game's");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(sb.PathOf("old.sh"), Plain);
        var files = Sandbox.Files(("bin/start.sh", "#!/bin/sh"), ("bin/old.sh", "#!/bin/sh 2"), ("readme.txt", "text"));
        const string rest = """, { "op": "copy", "from": "readme.txt", "to": "{game}/readme.txt" } ]""";
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "bin", "to": "{game}" }""" + rest, files);
        sb.Apply("a.mod");
        // the next version differs in nothing but that: it is still something to apply
        sb.AddMod("a.mod", "1.0.1", """[ { "op": "copy", "from": "bin", "to": "{game}", "executable": true }""" + rest, files);
        sb.Apply("a.mod");
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(Program, Mode(sb, "start.sh") | Program);
            Assert.True(Mode(sb, "start.sh").HasFlag(UnixFileMode.UserExecute));
            Assert.True(Mode(sb, "old.sh").HasFlag(UnixFileMode.UserExecute));
            Assert.False(Mode(sb, "readme.txt").HasFlag(UnixFileMode.UserExecute));
            File.SetUnixFileMode(sb.PathOf("start.sh"), Plain);
            Assert.False(sb.PlanFor("a.mod").NothingToDo);
        }
        sb.Apply();
        Assert.False(sb.Exists("start.sh"));
        if (!OperatingSystem.IsWindows()) Assert.Equal(Plain, Mode(sb, "old.sh"));
        Assert.Contains("must be true or false", Assert.Throws<GdimmException>(() => sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "bin", "to": "{game}", "executable": "yes" } ]""", files)).Message);
    }

    // ---- 2: cut short

    static void CutShort(Sandbox sb, params string[] lines)
    {
        Directory.CreateDirectory(Path.Combine(sb.GameDir, ".gdimm", "building"));
        Directory.CreateDirectory(Path.Combine(sb.GameDir, ".gdimm", "originals"));
        File.WriteAllText(sb.PathOf(".gdimm/building/0.built"), "half of a big file");
        File.WriteAllText(sb.PathOf(".gdimm/originals/abc.gdimm-new"), "half of an original");
        File.WriteAllLines(sb.PathOf(".gdimm/journal.jsonl"), lines);
        sb.MarkRecord();
    }

    static string Line(string root, string rel, string text) =>
        new JsonObject { ["key"] = $"{root}:{rel}", ["entry"] = new FileEntry { Root = root, Rel = rel, DeployedSha = Hashing.Sha256Text(text), Owners = ["a.mod"] }.ToJson() }.ToJsonString();

    [Fact]
    public void An_Apply_that_was_cut_short_leaves_no_litter()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/mod/1.bin", "one"), ("files/mod/deep/2.bin", "two")));
        var before = sb.Snapshot();
        _ = sb.Game;
        CutShort(sb, """{"created_dir":"game:mod"}""", Line("game", "mod/1.bin", "one"), """{"created_dir":"game:mod/deep"}""", Line("game", "mod/deep/2.bin", "two"));
        sb.Write("mod/1.bin", "one");
        sb.Write("mod/deep/2.bin.gdimm-new", "tw");
        sb.Restart();

        Assert.Equal(["game:mod/1.bin"], sb.State.Files.Keys);      // that one was done
        Assert.Equal(["game:mod"], sb.State.CreatedDirs);
        Assert.False(Directory.Exists(sb.PathOf("mod/deep")));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm/building")));
        Assert.Empty(Directory.GetFiles(sb.PathOf(".gdimm/originals")));
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
        Assert.False(Directory.Exists(sb.PathOf("mod")));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));

        // cut before anything was in place: nothing at all is left, without an Apply
        CutShort(sb, """{"created_dir":"game:mod"}""", Line("game", "mod/1.bin", "one"));
        sb.Write("mod/1.bin.gdimm-new", "o");
        Assert.True(sb.PlanFor().NothingToDo);
        Assert.Equal(before, sb.Snapshot());
        Assert.False(Directory.Exists(sb.PathOf("mod")));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void Looking_at_a_game_while_an_Apply_runs_removes_nothing_of_it()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/1.bin", "one")));
        _ = sb.Game;
        CutShort(sb, Line("game", "1.bin", "one"));
        sb.Write("1.bin.gdimm-new", "on");
        using (new FileStream(sb.PathOf(".gdimm/journal.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read)) _ = sb.State;
        Assert.True(sb.Exists("1.bin.gdimm-new"));
        Assert.True(sb.Exists(".gdimm/building/0.built"));
        _ = sb.State;
        Assert.False(sb.Exists("1.bin.gdimm-new"));
    }

    // ---- 3: a full drive

    static T OnDrives<T>(Func<string, (string, long)?> drives, Func<T> act)
    {
        Applier.DriveOf = drives;
        try { return act(); }
        finally { Applier.DriveOf = Applier.RealDrive; }
    }

    [Fact]
    public void Apply_says_beforehand_when_the_drive_has_too_little_room()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("big.pak", new byte[3 << 20]);
        sb.AddMod("a.mod", "1.0.0", CopyAll, new() { ["files/big.pak"] = Enumerable.Repeat((byte)7, 4 << 20).ToArray(), ["files/new.pak"] = new byte[1 << 20] });
        var before = sb.Snapshot();
        var plan = sb.PlanFor("a.mod");
        // the original (3 MB) is saved without being copied, and stays: the new file (4 MB) and the small one need room
        var message = OnDrives(_ => ("one", (5 << 20) - 1), () => Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
        Assert.Contains("needs 5 MB", message);
        Assert.Contains("5 MB is free", message);
        Assert.Contains("Nothing in the game was changed", message);
        Assert.Equal(before, sb.Snapshot());
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));

        OnDrives(_ => ("one", 5 << 20), () => sb.Apply("a.mod"));
        // taking mods out needs none: the original is moved back
        OnDrives(_ => ("one", 0), () => sb.Apply());
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void Each_drive_is_looked_at_by_itself()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "a", "to": "{game}/a" }, { "op": "copy", "from": "b", "to": "{documents}/b" } ]""",
            new() { ["a"] = new byte[2 << 20], ["b"] = new byte[3 << 20] });
        var plan = sb.PlanFor("a.mod");
        Assert.Contains("needs 5 MB", OnDrives(_ => ("one", 4 << 20), () => Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message));
        Assert.Contains("needs 3 MB", OnDrives(f => (f == sb.GameDir ? "game" : "prefix", 2 << 20), () => Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message));
        OnDrives(f => (f == sb.GameDir ? "game" : "prefix", 3 << 20), () => sb.Apply("a.mod"));
        Assert.NotNull(Applier.RealDrive(Path.Combine(sb.Root, "not", "there")));
    }

    [Fact]
    public void A_drive_that_is_full_is_not_taken_for_a_running_game()
    {
        if (!OperatingSystem.IsLinux()) return;
        var full = Assert.ThrowsAny<IOException>(() =>
        {
            using var device = new FileStream("/dev/full", FileMode.Open, FileAccess.Write);
            device.Write(new byte[1 << 20]);
        });
        Assert.True(Applier.IsDiskFull(full));
        Assert.False(Applier.IsDiskFull(new IOException("The process cannot access the file")));
        Assert.False(Applier.IsDiskFull(new UnauthorizedAccessException()));
    }

    // ---- 4: contents that aren't what was planned

    [Fact]
    public void Contents_that_changed_after_the_plan_are_not_written()
    {
        using var sb = new Sandbox();
        sb.Write("sum.txt", "stock");
        sb.Manager.TestMakers = (_, _) => (_, source) => [.. source, 1];
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "derive", "file": "{game}/sum.txt", "from": "{game}/a.dll", "with": "test.plugin/sum" } ]""",
            Sandbox.Files(("files/a.dll", "a")));
        var before = sb.Snapshot();
        var plan = sb.PlanFor("a.mod");
        // a plugin no longer gets the plan's own bytes, so this is what a mistake of the manager itself would look like
        plan.Actions.Select(a => a.Source).OfType<InMemory>().Single().Data[0] ^= 1;
        Assert.Contains("not what was planned", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
        Assert.Equal("stock", sb.Read("sum.txt"));
        Assert.False(sb.Exists("sum.txt.gdimm-new"));
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    // ---- 5: another prefix

    static string NewPrefix(Sandbox sb, string name)
    {
        var prefix = Path.Combine(sb.Root, name);
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", "Documents"));
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return prefix;
    }

    const string InPrefix = """[ { "op": "copy", "from": "files/a.ini", "to": "{documents}/Game/a.ini" }, { "op": "copy", "from": "files/a.dll", "to": "{game}/a.dll" }, { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""";

    [Fact]
    public void A_prefix_that_was_moved_with_everything_in_it_is_still_the_prefix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var p1 = NewPrefix(sb, "p1");
        var moved = Path.Combine(sb.Root, "moved");
        sb.AddMod("a.mod", "1.0.0", InPrefix, Sandbox.Files(("files/a.ini", "x"), ("files/a.dll", "a")));
        var game = sb.Game.Game;
        sb.Manager.SetChosenPrefix(game, p1);
        sb.Apply("a.mod");

        // the library was renamed, or its drive is mounted somewhere else now
        Directory.Move(p1, moved);
        sb.Manager.SetChosenPrefix(game, moved);
        var plan = sb.PlanFor("a.mod");
        Assert.Empty(plan.Problems);
        Assert.DoesNotContain(plan.Notes, n => n.Contains(p1));
        sb.Apply();
        Assert.False(File.Exists(Path.Combine(moved, "drive_c", "users", "steamuser", "Documents", "Game", "a.ini")));
        Assert.Empty(WineReg.Read(Path.Combine(moved, "user.reg")));
        Assert.False(sb.Exists(".gdimm"));
    }

    [Fact]
    public void Another_prefix_waits_until_the_mods_are_out_of_the_old_one_or_the_old_one_is_gone()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var (p1, p2) = (NewPrefix(sb, "p1"), NewPrefix(sb, "p2"));
        sb.AddMod("a.mod", "1.0.0", InPrefix, Sandbox.Files(("files/a.ini", "x"), ("files/a.dll", "a")));
        string Ini(string prefix) => Path.Combine(prefix, "drive_c", "users", "steamuser", "Documents", "Game", "a.ini");
        var game = sb.Game.Game;
        sb.Manager.SetChosenPrefix(game, p1);
        sb.Apply("a.mod");
        Assert.True(File.Exists(Ini(p1)));

        // the same prefix by another way in is the same prefix
        Directory.CreateSymbolicLink(Path.Combine(sb.Root, "link"), sb.Root);
        sb.Manager.SetChosenPrefix(game, Path.Combine(sb.Root, "link", "p1"));
        Assert.True(sb.PlanFor("a.mod").NothingToDo);

        sb.Manager.SetChosenPrefix(game, p2);
        foreach (var plan in new[] { sb.PlanFor("a.mod"), sb.PlanFor() })
        {
            Assert.Contains(p1, Assert.Single(plan.Problems).Message);
            Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan));
        }
        Assert.True(File.Exists(Ini(p1)));

        sb.Manager.SetChosenPrefix(game, p1);
        sb.Apply();
        Assert.False(File.Exists(Ini(p1)));
        Assert.Empty(WineReg.Read(Path.Combine(p1, "user.reg")));
        sb.Manager.SetChosenPrefix(game, p2);
        sb.Apply("a.mod");
        Assert.True(File.Exists(Ini(p2)));

        // wiped, and a new one made
        Directory.Delete(p2, recursive: true);
        sb.Manager.SetChosenPrefix(game, p1);
        var next = sb.PlanFor("a.mod");
        Assert.Contains(p2, Assert.Single(next.Notes));
        sb.Apply("a.mod");
        Assert.True(File.Exists(Ini(p1)));
        Assert.Equal("native", WineReg.Read(Path.Combine(p1, "user.reg"))["msvcr71"]);
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);
        sb.Apply();
        Assert.False(File.Exists(Ini(p1)));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_record_without_a_prefix_is_taken_to_be_about_the_one_in_use()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", InPrefix, Sandbox.Files(("files/a.ini", "x"), ("files/a.dll", "a")));
        sb.Apply("a.mod");
        var file = sb.PathOf(".gdimm/state.json");
        var state = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal(sb.Prefix, state["prefix"]!.GetValue<string>());
        state.Remove("prefix");
        File.WriteAllText(file, state.ToJsonString());
        sb.MarkRecord();
        Assert.True(sb.PlanFor("a.mod").NothingToDo);
        sb.Apply();
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void An_Apply_cut_short_is_picked_up_in_the_prefix_it_was_working_in()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", InPrefix, Sandbox.Files(("files/a.ini", "x"), ("files/a.dll", "a")));
        _ = sb.Game;
        CutShort(sb, new JsonObject { ["prefix"] = sb.Prefix }.ToJsonString(), new JsonObject { ["roots"] = new JsonObject() }.ToJsonString(), """{"created_dir":"documents:Game"}""", Line("documents", "Game/a.ini", "x"));
        var documents = Path.Combine(sb.Prefix, "drive_c", "users", "steamuser", "Documents", "Game");
        Directory.CreateDirectory(documents);
        File.WriteAllText(Path.Combine(documents, "a.ini"), "x");
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", NewPrefix(sb, "p2"));
        Assert.Contains(sb.Prefix, Assert.Single(sb.PlanFor().Problems).Message);
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", sb.Prefix);
        sb.Apply();
        Assert.False(Directory.Exists(documents));
    }

    // ---- 6: two games in one prefix

    /// <summary>A second pretend game in the same prefix, with a mod of its own.</summary>
    static void AddSecondGame(Sandbox sb, string value)
    {
        Directory.CreateDirectory(SecondDir(sb));
        File.WriteAllText(Path.Combine(SecondDir(sb), "second.exe"), "the second game");
        var src = Path.Combine(sb.Root, "src", "second" + value);
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "mod.json"), $$"""
            { "format": "gdimm-1", "id": "second.mod", "name": "Second Mod", "version": "1.0.0", "game": { "id": "second", "name": "Second Game", "probe": "second.exe" },
              "install": [ { "op": "dll-override", "dlls": { "msvcr71": "{{value}}" } } ] }
            """);
        var file = Path.Combine(sb.Root, "second.gdimod");
        Package.Pack(src, file);
        sb.Manager.Add(file);
        sb.Manager.SetChosenDir(sb.Manager.Library().First(p => p.Manifest.Id == "second.mod").Manifest.Game, SecondDir(sb));
    }

    static string SecondDir(Sandbox sb) => Path.Combine(sb.Root, "second");

    static Plan Second(Sandbox sb, bool on)
    {
        sb.Manager.SetEnabledIds("game:second", on ? ["second.mod"] : []);
        return sb.Manager.Plan(sb.Manager.Game("game:second"));
    }

    static string? Setting(Sandbox sb) => WineReg.Read(sb.UserReg).GetValueOrDefault("msvcr71");
    static string Book(Sandbox sb) => Path.Combine(sb.Prefix, ".gdimm-overrides.json");

    static Sandbox TwoGames(string second = "native")
    {
        var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""");
        sb.Manager.SetChosenDir(sb.Manager.Library()[0].Manifest.Game, sb.GameDir);
        AddSecondGame(sb, second);
        return sb;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_setting_two_games_need_stays_until_the_last_one_lets_go(bool firstGoesFirst)
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = TwoGames();
        WineReg.Apply(sb.UserReg, [("msvcr71", "builtin")]);
        var before = File.ReadAllText(sb.UserReg);
        sb.Apply("a.mod");
        sb.Manager.Apply(Second(sb, on: true));
        Assert.True(Second(sb, on: true).NothingToDo);

        if (firstGoesFirst) Assert.Contains("Second Game needs it too", Assert.Single(sb.Apply().Notes));
        else sb.Manager.Apply(Second(sb, on: false));
        Assert.Equal("native", Setting(sb));
        if (firstGoesFirst) sb.Manager.Apply(Second(sb, on: false));
        else sb.Apply();
        Assert.Equal(before, File.ReadAllText(sb.UserReg));
        Assert.False(File.Exists(Book(sb)));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_prefix_from_before_there_was_a_list_gets_one()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = TwoGames();
        sb.Apply("a.mod");
        // as an older GDIMM left it: no list, and the second game took the first one's setting for what was there before
        File.Delete(Book(sb));
        sb.Manager.Apply(Second(sb, on: true));
        Assert.Contains("\"previous\": \"native\"", File.ReadAllText(Book(sb)));
        Assert.False(sb.PlanFor("a.mod").NothingToDo);      // the first one isn't on the list yet
        sb.Apply("a.mod");
        sb.Manager.Apply(Second(sb, on: false));
        Assert.Equal("native", Setting(sb));
        sb.Apply();
        Assert.Null(Setting(sb));

        // a list that can't be read is like none
        sb.Apply("a.mod");
        File.WriteAllText(Book(sb), "not json");
        sb.Apply();
        Assert.Null(Setting(sb));
    }

    [Fact]
    public void A_game_that_is_gone_holds_no_setting()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = TwoGames();
        sb.Manager.Apply(Second(sb, on: true));
        sb.Apply("a.mod");
        Directory.Delete(SecondDir(sb), recursive: true);
        sb.Apply();
        Assert.Null(Setting(sb));
        Assert.False(File.Exists(Book(sb)));
    }

    [Fact]
    public void Two_games_that_want_different_settings_for_one_dll_are_both_named()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = TwoGames(second: "builtin");
        sb.Apply("a.mod");
        var problem = Assert.Single(Second(sb, on: true).Blocking);
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Contains("Second Game and Test Game", problem.Message);
        Assert.Contains("msvcr71.dll", problem.Message);
        sb.Apply();
        sb.Manager.Apply(Second(sb, on: true));
        Assert.Equal("builtin", Setting(sb));
    }
}
