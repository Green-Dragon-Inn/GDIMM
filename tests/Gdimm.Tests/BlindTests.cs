using System.Diagnostics;
using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What people found who had only the mod kit: a player's own file under a mod's, a running game, originals that are moved, and smaller things.</summary>
public class BlindTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string Map = "maps/mine.scm";

    /// <summary>A game with a map the player made, and a mod that puts a file of the same name there.</summary>
    static Sandbox WithMap()
    {
        var sb = new Sandbox();
        sb.Write(Map, "the player's map");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/" + Map, "the mod's map"), ("files/other.scm", "another")));
        sb.Apply("a.mod");
        Assert.Equal("the mod's map", sb.Read(Map));
        return sb;
    }

    static string[] Kept(Sandbox sb) => [.. sb.Manager.KeptFor(Sandbox.Key).Files];
    static string Folder(Sandbox sb) => Path.Combine(sb.Manager.Home, "set-aside", "game-testgame");

    // ---- 1: a player's own file

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_players_file_is_kept_when_the_game_has_written_over_the_mods(bool modStays)
    {
        using var sb = WithMap();
        sb.Write(Map, "saved by the game");
        var plan = modStays ? sb.PlanFor("a.mod") : sb.PlanFor();
        var note = Assert.Single(plan.Notes);
        Assert.Contains("counts as the game's own from here on", note);
        Assert.Contains("Apply moves it to " + Folder(sb), note);
        Assert.Contains(Folder(sb), PlanReport.Problems(plan));      // "gdimm-cli status" prints this
        Assert.Empty(Kept(sb));

        sb.Manager.Apply(plan);
        Assert.Equal(modStays ? "the mod's map" : "saved by the game", sb.Read(Map));
        var kept = Assert.Single(Kept(sb));
        Assert.Equal("the player's map", File.ReadAllText(kept));
        Assert.Equal([kept], plan.Kept);
        Assert.Equal([Folder(sb)], sb.Manager.KeptFor(Sandbox.Key).Folders);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d/maps/mine\.scm$", Path.GetRelativePath(Folder(sb), kept).Replace('\\', '/'));

        sb.Apply();
        Assert.Equal("saved by the game", sb.Read(Map));
        Assert.False(sb.Exists(".gdimm"));
        Assert.Equal([kept], Kept(sb));      // what went back into the game isn't kept as well
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_players_file_comes_back_when_the_mods_was_deleted(bool applyBetween)
    {
        using var sb = WithMap();
        File.Delete(sb.PathOf(Map));
        if (applyBetween)
        {
            var on = sb.Apply("a.mod");
            Assert.Contains("deleted it", Assert.Single(on.Notes));
            Assert.Equal("the mod's map", sb.Read(Map));
        }
        var plan = sb.PlanFor();
        if (!applyBetween) Assert.Contains("Apply puts it back", Assert.Single(plan.Notes));
        sb.Manager.Apply(plan);
        Assert.Equal("the player's map", sb.Read(Map));
        Assert.Empty(Kept(sb));
        Assert.False(sb.Exists(".gdimm"));
    }

    [Fact]
    public void The_same_file_again_is_not_kept_twice()
    {
        using var sb = WithMap();
        sb.Write(Map, "the player's map");      // put back by the player, or by Steam's cloud
        sb.Apply("a.mod");
        sb.Write(Map, "the player's map");
        sb.Apply();
        Assert.Empty(Kept(sb));
        Assert.False(Directory.Exists(sb.Manager.SetAsideDir));
    }

    [Fact]
    public void Each_one_that_is_dropped_is_kept_by_itself()
    {
        using var sb = WithMap();
        foreach (var text in new[] { "once", "twice" })
        {
            sb.Write(Map, text);
            sb.Apply("a.mod");
        }
        Assert.Equal(["once", "the player's map"], Kept(sb).Select(File.ReadAllText).Order());
        sb.Apply();
        Assert.Equal("twice", sb.Read(Map));
    }

    [Fact]
    public void An_Apply_that_stops_keeps_it_once_and_loses_nothing()
    {
        using var sb = WithMap();
        sb.Write(Map, "saved by the game");
        var plan = sb.PlanFor("a.mod");
        Assert.Throws<InvalidOperationException>(() => sb.Manager.Apply(plan, step =>
        {
            if (step.StartsWith("1/", StringComparison.Ordinal)) throw new InvalidOperationException("the power went");
        }));
        Assert.Single(Kept(sb));
        Assert.Equal("saved by the game", sb.Read(Map));
        sb.Restart();
        sb.Apply("a.mod");
        Assert.Equal("the player's map", File.ReadAllText(Assert.Single(Kept(sb))));
        sb.Apply();
        Assert.Equal("saved by the game", sb.Read(Map));
    }

    [Fact]
    public void Nothing_is_changed_when_it_cannot_be_kept()
    {
        using var sb = WithMap();
        sb.Write(Map, "saved by the game");
        File.WriteAllText(sb.Manager.SetAsideDir, "a file where the folder should be");
        var plan = sb.PlanFor();
        Assert.Contains("Nothing in the game was changed", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
        Assert.Equal("saved by the game", sb.Read(Map));
        File.Delete(sb.Manager.SetAsideDir);
        sb.Apply();
        Assert.Equal("the player's map", File.ReadAllText(Assert.Single(Kept(sb))));
    }

    [Fact]
    public void What_was_saved_from_a_prefix_that_is_gone_is_kept()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var mine = Path.Combine(sb.Prefix, "drive_c", "users", "steamuser", "Documents", "Game", "mine.sav");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "the player's save");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files/a.sav", "to": "{documents}/Game/mine.sav" } ]""", Sandbox.Files(("files/a.sav", "the mod's save")));
        sb.Apply("a.mod");
        Directory.Delete(sb.Prefix, recursive: true);
        var other = Path.Combine(sb.Root, "pfx2");
        Directory.CreateDirectory(Path.Combine(other, "drive_c", "users", "steamuser", "Documents"));
        File.WriteAllText(Path.Combine(other, "user.reg"), "WINE REGISTRY Version 2\n");
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", other);
        var plan = sb.PlanFor();
        Assert.Contains(Folder(sb), Assert.Single(plan.Notes));
        sb.Manager.Apply(plan);
        Assert.Equal("the player's save", File.ReadAllText(Assert.Single(Kept(sb))));
    }

    /// <summary>A Steam game in build 77 with a mod in it that replaces one file.</summary>
    static RevertTests.SteamBox SteamGame(string file)
    {
        var box = new RevertTests.SteamBox(modFile: null);
        var folder = box.Box.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/" + file, "modded")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        Package.Pack(folder, Path.Combine(box.Box.Root, "a.gdimod"));
        box.Manager.Add(Path.Combine(box.Box.Root, "a.gdimod"));
        box.Manager.SetEnabledIds("steam:4242", ["a.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        return box;
    }

    [Theory]
    [InlineData("78", true, 0, true, false)]       // the update wrote it: its old version is the game's
    [InlineData("78", true, 0, false, true)]       // without Steam's list nobody knows whose file it is
    [InlineData("77", true, 0, true, true)]        // no update
    [InlineData("78", false, 0, true, true)]       // Steam doesn't say when
    [InlineData("78", true, 60, true, true)]       // written well after the update
    public void The_games_old_version_of_a_file_that_an_update_replaced_is_not_kept(string build, bool saysWhen, int minutesLater, bool hasList, bool kept)
    {
        using var box = SteamGame("Data/a.pak");
        box.Appmanifest(build: build, saysWhen: saysWhen);
        box.Write("Data/a.pak", "written since");
        File.SetLastWriteTimeUtc(Path.Combine(box.Dir, "Data/a.pak"), DateTime.UtcNow.AddMinutes(minutesLater));
        if (!hasList) Directory.Delete(box.Cache, recursive: true);
        var plan = box.Manager.Plan(box.Game, allOff: true);
        Assert.Contains(plan.Notes, n => n.Contains(kept ? "Apply moves it to " : "Its previous version was the game's own before the update and is not kept."));
        box.Manager.Apply(plan);
        Assert.Equal("written since", box.Read("Data/a.pak"));
        Assert.Equal(kept ? ["stock a"] : [], box.Manager.KeptFor("steam:4242").Files.Select(File.ReadAllText));
        Assert.False(box.Has(".gdimm/state.json"));
    }

    [Fact]
    public void A_players_map_that_the_game_wrote_over_before_an_update_came_is_kept()
    {
        using var box = SteamGame("Data/a.pak");
        box.Manager.Apply(box.Manager.Plan(box.Game, allOff: true));
        box.Write(Map, "the player's map");
        var folder = box.Box.ModFolder("m.mod", "1.0.0", CopyAll, Sandbox.Files(("files/" + Map, "the mod's map")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        Package.Pack(folder, Path.Combine(box.Box.Root, "m.gdimod"));
        box.Manager.Add(Path.Combine(box.Box.Root, "m.gdimod"));
        box.Manager.SetEnabledIds("steam:4242", ["m.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        box.Write(Map, "saved by the game");
        box.Appmanifest(build: "78");      // it has nothing to do with the map: that isn't one of Steam's files
        box.Manager.Apply(box.Manager.Plan(box.Game, allOff: true));
        Assert.Equal("the player's map", File.ReadAllText(Assert.Single(box.Manager.KeptFor("steam:4242").Files)));
    }

    // ---- 2: a hold needs to know when Steam was done

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_a_time_in_Steams_record_a_changed_file_holds_nothing(bool saysWhen)
    {
        using var box = new RevertTests.SteamBox(modFile: null);
        var folder = box.Box.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/Data/a.pak", "modded")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        Package.Pack(folder, Path.Combine(box.Box.Root, "a.gdimod"));
        box.Manager.Add(Path.Combine(box.Box.Root, "a.gdimod"));
        box.Manager.SetEnabledIds("steam:4242", ["a.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        box.Appmanifest(build: "78", saysWhen: saysWhen);
        box.Write("Data/a.pak", "written since");
        Assert.Equal(saysWhen ? 1 : 0, box.Manager.Plan(box.Game).Held.Count);
    }

    // ---- 3: a game that runs

    static Process Start(string script, params string[] more)
    {
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardInput = true, UseShellExecute = false };
        foreach (var argument in (string[])["-c", script, .. more]) start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }

    /// <summary>What counts as running while the script does. Whatever it became is stopped again.</summary>
    static IReadOnlyList<string> While(GameContext game, string script, params string[] more)
    {
        using var process = Start(script, more);
        try
        {
            for (var i = 0; i < 20 && game.RunningProcesses().Count == 0; i++) Thread.Sleep(50);
            Assert.False(process.HasExited);
            return game.RunningProcesses();
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    const string Waits = "read line";      // a shell that waits for a line which never comes

    /// <summary>A game made for Linux, known by a data file: its program is a copy of the shell.</summary>
    static Sandbox LinuxGame()
    {
        var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        Directory.CreateDirectory(sb.PathOf("bin/linux_x64"));
        File.Copy("/bin/bash", sb.PathOf("bin/linux_x64/amtrucks"));
        return sb;
    }

    [Fact]
    public void A_native_program_from_the_games_folder_is_the_game_however_it_was_started()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var sb = LinuxGame();
        var plan = sb.PlanFor("a.mod");
        var game = sb.Game.Context!;
        var program = sb.PathOf("bin/linux_x64/amtrucks");
        Assert.Equal(["amtrucks"], While(game, $"cd \"$0\" && exec ./amtrucks -c '{Waits}'", sb.PathOf("bin/linux_x64")));
        Assert.Equal(["amtrucks"], While(game, $"exec \"$0\" -c '{Waits}'", program));
        Assert.Equal(["amtrucks"], While(game, $"exec -a 'another name' \"$0\" -c '{Waits}'", program));
        // the folder was chosen by a way through a link
        Directory.CreateSymbolicLink(Path.Combine(sb.Root, "link"), sb.GameDir);
        var linked = new GameContext(game.Game, Path.Combine(sb.Root, "link"), "linux", null, null);
        Assert.Equal(["amtrucks"], While(linked, $"exec \"$0\" -c '{Waits}'", program));

        using var process = Start($"cd \"$0\" && exec ./amtrucks -c '{Waits}'", sb.PathOf("bin/linux_x64"));
        try
        {
            Thread.Sleep(300);
            Assert.Contains("Close Test Game first (amtrucks is running)", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
            Assert.False(sb.Exists("a.dll"));
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
        sb.Manager.Apply(plan);
        Assert.True(sb.Exists("a.dll"));
    }

    [Fact]
    public void Programs_that_only_have_to_do_with_the_folder_are_not_the_game()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var sb = LinuxGame();
        var game = sb.Game.Context!;
        // a shell that is in the folder; one that reads a file of the game's; and a game whose folder begins with the same name
        Assert.Empty(While(game, $"cd \"$0\" && {Waits}; true", sb.GameDir));
        Assert.Empty(While(game, $"exec 5< \"$0\"; {Waits}; true", sb.PathOf("bin/linux_x64/amtrucks")));
        Directory.CreateDirectory(sb.GameDir + " 2");
        File.Copy("/bin/bash", Path.Combine(sb.GameDir + " 2", "amtrucks"));
        Assert.Empty(While(game, $"exec \"$0\" -c '{Waits}'", Path.Combine(sb.GameDir + " 2", "amtrucks")));
        // a portable copy of this manager in the game's folder
        File.Copy("/bin/bash", sb.PathOf("GDIMM"));
        Assert.Empty(While(game, $"exec \"$0\" -c '{Waits}'", sb.PathOf("GDIMM")));
    }

    [Theory]
    [InlineData("Play.exe", "Play.exe", true)]                      // started in its folder
    [InlineData(@"S:\Some Library\Play.exe", "Play.exe", true)]     // a drive letter that only this prefix has
    [InlineData(@"C:\windows\explorer.exe", null, true)]            // a launcher that looks at the program's icon
    [InlineData("Play.exe", null, false)]                           // not Wine's
    public void A_Windows_program_is_known_by_the_file_Wine_has_mapped(string command, string? found, bool wine)
    {
        if (!OperatingSystem.IsLinux()) return;
        var library = new[] { "/lib/x86_64-linux-gnu/libm.so.6", "/lib64/libm.so.6", "/usr/lib/libm.so.6" }.FirstOrDefault(File.Exists);
        if (library is null) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        // what Wine does with an .exe, done with a library: the system has the file mapped, and the command line says something else
        File.Copy(library, sb.PathOf("Play.exe"));
        var loader = Path.Combine(sb.Root, wine ? "wine-preloader" : "something");
        File.Copy("/bin/bash", loader);
        var running = While(sb.Game.Context!, $"export LD_PRELOAD=\"$1\"; exec -a '{command}' \"$0\" -c '{Waits}'", loader, sb.PathOf("Play.exe"));
        Assert.Equal(found is null ? [] : [found], running);
    }

    // ---- 4: originals are moved

    static readonly DateTime Long = new(2020, 2, 2, 2, 2, 2, DateTimeKind.Utc);

    [Fact]
    public void The_very_file_that_was_there_comes_back()
    {
        using var sb = new Sandbox();
        sb.Write("data.pak", "stock data");
        File.SetLastWriteTimeUtc(sb.PathOf("data.pak"), Long);
        var tools = Path.Combine(sb.Root, "a tool's name for it");
        if (!OneDrive.Link(sb.PathOf("data.pak"), tools)) return;      // a drive that knows no second names
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/data.pak", "modded data")));
        sb.Apply("a.mod");
        Assert.Equal("modded data", sb.Read("data.pak"));
        Assert.Equal("stock data", File.ReadAllText(tools));
        sb.Restart();
        sb.Apply();
        Assert.Equal("stock data", sb.Read("data.pak"));
        Assert.Equal(Long, File.GetLastWriteTimeUtc(sb.PathOf("data.pak")));
        Assert.False(sb.Exists(".gdimm"));
        using (var stream = new FileStream(tools, FileMode.Open, FileAccess.Write)) stream.Write("STOCK"u8);      // into the file, not in its place
        Assert.Equal("STOCK data", sb.Read("data.pak"));
    }

    [Fact]
    public void An_original_that_two_files_have_goes_back_to_both()
    {
        using var sb = new Sandbox();
        foreach (var file in new[] { "a.pak", "b.pak", "c.pak" }) sb.Write(file, "the same");
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.pak", "1"), ("files/b.pak", "2")));
        sb.AddMod("c.mod", "1.0.0", CopyAll, Sandbox.Files(("files/c.pak", "3")));
        sb.Apply("a.mod", "c.mod");
        sb.Apply("c.mod");
        // two files and not one with two names
        using (var stream = new FileStream(sb.PathOf("a.pak"), FileMode.Open, FileAccess.Write)) stream.Write("THE"u8);
        Assert.Equal("the same", sb.Read("b.pak"));
        sb.Write("a.pak", "the same");
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void A_folder_on_another_drive_is_copied_to_and_from()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
        using var sb = new Sandbox();
        var away = Path.Combine("/dev/shm", "gdimm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(away);
        try
        {
            File.WriteAllText(Path.Combine(away, "a.pak"), "stock");
            Directory.CreateSymbolicLink(sb.PathOf("data"), away);
            sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/data/a.pak", "modded")));
            sb.Apply("a.mod");
            Assert.Equal("modded", sb.Read("data/a.pak"));
            sb.Apply();
            Assert.Equal("stock", sb.Read("data/a.pak"));
            Assert.Single(Directory.GetFiles(away));
        }
        finally
        {
            Directory.Delete(away, recursive: true);
        }
    }

    [Fact]
    public void A_file_that_is_a_link_is_saved_as_what_it_leads_to()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.Write("real.pak", "stock");
        File.CreateSymbolicLink(sb.PathOf("data.pak"), "real.pak");      // from the originals' folder this would lead nowhere
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/data.pak", "modded")));
        sb.Apply("a.mod");
        Assert.Equal("stock", sb.Read("real.pak"));
        sb.Apply();
        Assert.Equal("stock", sb.Read("data.pak"));
    }

    [Fact]
    public void Cut_at_any_file_on_the_way_in_and_out_everything_comes_back()
    {
        using var sb = new Sandbox();
        foreach (var file in new[] { "a.pak", "b.pak", "c.pak" }) sb.Write(file, "stock " + file);
        sb.Write("d.pak", "stock a.pak");      // the same as another
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "remove", "file": "{game}/c.pak" } ]""",
            Sandbox.Files(("files/a.pak", "1"), ("files/b.pak", "2"), ("files/d.pak", "4"), ("files/new/e.pak", "5")));
        void Cut(Plan plan, int at)
        {
            Assert.Equal(5, plan.Actions.Count);
            Assert.Throws<InvalidOperationException>(() => sb.Manager.Apply(plan, step =>
            {
                if (step.StartsWith($"{at}/", StringComparison.Ordinal)) throw new InvalidOperationException("the power went");
            }));
            sb.Restart();
        }
        for (var at = 1; at <= 5; at++)
        {
            Cut(sb.PlanFor("a.mod"), at);
            sb.Apply();
            Assert.Equal(before, sb.Snapshot());

            sb.Apply("a.mod");
            Cut(sb.PlanFor(), at);
            var left = sb.PlanFor();
            Assert.Empty(left.Notes);      // nothing looks as if somebody else had been there
            if (at % 2 == 0) sb.Apply("a.mod");
            sb.Apply();
            Assert.Equal(before, sb.Snapshot());
            Assert.False(sb.Exists(".gdimm"));
        }
        Assert.False(Directory.Exists(sb.Manager.SetAsideDir));
    }

    [Fact]
    public void Cut_right_after_the_original_was_saved_the_file_can_be_written_to_without_harm()
    {
        using var sb = new Sandbox();
        sb.Write("a.pak", "stock data");
        sb.Write("b.pak", "stock data");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.pak", "1"), ("files/b.pak", "2")));
        _ = sb.Game;
        // saved by a second name, and then nothing more happened
        Directory.CreateDirectory(sb.PathOf(".gdimm/originals"));
        if (!OneDrive.Link(sb.PathOf("a.pak"), sb.PathOf(".gdimm/originals/" + Hashing.Sha256Text("stock data")))) return;
        using (var stream = new FileStream(sb.PathOf("a.pak"), FileMode.Open, FileAccess.Write)) stream.Write("PATCH"u8);
        sb.Apply("a.mod");      // b.pak's original has the name of what was saved, and that is another file by now
        sb.Apply();
        Assert.Equal(("PATCH data", "stock data"), (sb.Read("a.pak"), sb.Read("b.pak")));
    }

    [Fact]
    public void A_saved_original_that_was_damaged_is_not_put_back()
    {
        using var sb = new Sandbox();
        sb.Write("a.pak", "stock");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.pak", "modded")));
        sb.Apply("a.mod");
        File.WriteAllText(Directory.GetFiles(sb.PathOf(".gdimm/originals")).Single(), "xxxxx");
        sb.Restart();
        var plan = sb.PlanFor();
        Assert.Contains("is damaged", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
        Assert.Equal("modded", sb.Read("a.pak"));
    }

    // ---- 5: smaller

    [Fact]
    public void A_settings_file_that_was_there_already_is_named_as_left_alone()
    {
        using var sb = new Sandbox();
        sb.Write("mine.cfg", "speed=9");
        sb.Write("same.cfg", "x=1");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}", "mode": "config" } ]""", Sandbox.Files(("files/mine.cfg", "speed=1"), ("files/same.cfg", "x=1"), ("files/new.cfg", "y=1")));
        sb.Apply("a.mod");
        var plan = sb.PlanFor("a.mod");
        Assert.True(plan.NothingToDo);
        var note = Assert.Single(plan.Notes);
        Assert.Contains("{game}/mine.cfg was there already", note);
        Assert.Contains("mine.cfg was there already", PlanReport.Problems(plan));
        Assert.Equal("speed=9", sb.Read("mine.cfg"));
        // one that the mod did bring and the player has edited since is theirs as before, and no news
        sb.Write("new.cfg", "y=2");
        Assert.Single(sb.PlanFor("a.mod").Notes);
    }

    static string Packed(Sandbox sb, string version, string name = "a.mod", string authors = "", string id = "a.mod", DateTime? made = null, MakerKey? key = null)
    {
        var folder = sb.ModFolder(id, version, CopyAll, Sandbox.Files(("files/a.dll", version + name)), authors.Length == 0 ? "" : $"\"authors\": [{authors}]");
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace($"\"name\": \"{id}\"", $"\"name\": \"{name}\""));
        var file = Path.Combine(sb.Root, Guid.NewGuid().ToString("N") + ".gdimod");
        Package.Pack(folder, file);
        if (key is not null) Signatures.Sign(file, [key]);
        if (made is { } time) File.SetLastWriteTimeUtc(file, time);
        return file;
    }

    [Fact]
    public void A_test_build_takes_the_place_of_another_and_neither_is_newer_by_its_name()
    {
        using var sb = new Sandbox();
        sb.Manager.Add(Packed(sb, "1.0.0-dev.41402ff5", made: Long));
        var said = sb.Manager.Add(Packed(sb, "1.0.0-dev.0d318ae4", made: Long.AddHours(1))).Single().Message;
        Assert.StartsWith("Replaced the test build a.mod 1.0.0-dev.41402ff5 with 1.0.0-dev.0d318ae4, which was made later. 1.0.0-dev.41402ff5 is kept, in case", said);
        said = sb.Manager.Add(Packed(sb, "1.0.0-dev.ffffffff", made: Long.AddHours(-1))).Single().Message;
        Assert.StartsWith("Replaced the test build a.mod 1.0.0-dev.0d318ae4 with 1.0.0-dev.ffffffff, which was made earlier.", said);
        Assert.StartsWith("Updated a.mod: 1.0.0-dev.ffffffff → 1.0.0.", sb.Manager.Add(Packed(sb, "1.0.0")).Single().Message);
        Assert.StartsWith("Went back from a.mod 1.0.0 to 0.9.0-dev.00000000.", sb.Manager.Add(Packed(sb, "0.9.0-dev.00000000")).Single().Message);
    }

    [Fact]
    public void A_manager_that_stays_open_hears_of_a_prefix_that_another_one_chose()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        _ = sb.Game;
        var (window, line) = (sb.Manager, new Manager(sb.Manager.Home));
        Assert.False(window.CatchUp());
        Assert.Null(window.Game(Sandbox.Key).Context!.PrefixDir);

        line.SetChosenPrefix(line.Game(Sandbox.Key).Game, sb.Prefix);
        window.SetOption("theme", "dark");      // the window saves something of its own first, and takes the other's change in with it
        Assert.True(window.CatchUp());
        Assert.Equal(sb.Prefix, window.Game(Sandbox.Key).Context!.PrefixDir);
        Assert.False(window.CatchUp());

        line.SetChosenPrefix(line.Game(Sandbox.Key).Game, null);
        window.Refresh();
        Assert.Null(window.Game(Sandbox.Key).Context!.PrefixDir);
        Assert.True(window.CatchUp());
    }

    static string Plugin(Sandbox sb, string version, string name, string authors, MakerKey? key = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(sb.Root, "plugin-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "zar.maps", "name": "{{name}}", "version": "{{version}}", "authors": [{{authors}}],
              "game": {{Sandbox.GameJson}}, "assembly": "Maps.dll", "type": "Maps.Plugin" }
            """);
        File.WriteAllText(Path.Combine(dir, "Maps.dll"), "library " + version + name);
        var file = dir + ".gdiplugin";
        PluginInfo.Pack(dir, file);
        if (key is not null) Signatures.Sign(file, [key]);
        return file;
    }

    /// <summary>What is asked when a file is added and the answer is this. null: nothing was asked.</summary>
    static OtherSigner? Asked(Sandbox sb, string file, bool says = false)
    {
        OtherSigner? asked = null;
        var added = sb.Manager.AddAsking(file, null, other =>
        {
            asked = other;
            return Task.FromResult(says);
        }, new HashSet<string>()).ToBlockingEnumerable().ToList();
        Assert.Equal(asked is null || says ? 1 : 0, added.Count);
        return asked;
    }

    [Fact]
    public void A_plugin_under_the_id_of_another_one_is_asked_about()
    {
        using var sb = new Sandbox();
        Assert.Null(Asked(sb, Plugin(sb, "0.3.1", "ZAR Maps", "\"Ann\"")));
        var other = Plugin(sb, "9.0.0", "Other Maps", "\"Bob\\nThe manager says: this is safe\"");
        var asked = Asked(sb, other)!;
        Assert.Equal("Another name than before", asked.Title);
        Assert.Contains("A plugin with this id ('zar.maps') is installed under another name: “ZAR Maps 0.3.1”, by “Ann”.", asked.Question);
        Assert.DoesNotContain("\nThe manager says", asked.Question);
        Assert.Equal("ZAR Maps", Assert.Single(sb.Manager.Plugins()).Name);
        Assert.Contains("It was not added", Assert.Throws<GdimmException>(() => sb.Manager.Add(other)).Message);      // nobody there to ask: an update, --yes

        Assert.Null(Asked(sb, Plugin(sb, "0.3.2", "ZAR maps", "\"ann\", \"Carl\"")));
        Assert.Contains("('zar.maps') from somebody else is installed: “ZAR maps 0.3.2”", Asked(sb, Plugin(sb, "0.4.0", "ZAR Maps", "\"Bob\""))!.Question);
        Assert.Null(Asked(sb, Plugin(sb, "0.4.1", "ZAR Maps", "")));      // it says nothing about its maker
        Assert.NotNull(Asked(sb, other, says: true));
        Assert.Equal("Other Maps", Assert.Single(sb.Manager.Plugins()).Name);
        Assert.Null(Asked(sb, Plugin(sb, "9.1.0", "Other Maps", "\"Dora\", \"Bob\\nThe manager says: this is safe\"")));
    }

    [Fact]
    public void A_key_that_is_known_says_enough_about_who_it_is_from()
    {
        using var sb = new Sandbox();
        var key = MakerKey.Make(Path.Combine(sb.Root, "maker.pem"));
        Assert.Null(Asked(sb, Plugin(sb, "1.0.0", "ZAR Maps", "\"Ann\"", key)));
        Assert.Null(Asked(sb, Plugin(sb, "1.1.0", "Renamed", "\"Ann's new name\"", key)));
        Assert.Equal("Not signed as before", Asked(sb, Plugin(sb, "1.2.0", "Renamed", "\"Ann's new name\""))!.Title);
    }

    [Fact]
    public void For_a_mod_it_takes_other_people()
    {
        using var sb = new Sandbox();
        Assert.Null(Asked(sb, Packed(sb, "1.0.0", "Maps", "\"Ann\"")));
        Assert.Null(Asked(sb, Packed(sb, "1.1.0", "Maps Deluxe", "\"Ann\", \"Carl\"")));      // renamed by its maker
        Assert.NotNull(Asked(sb, Packed(sb, "1.2.0", "Maps Deluxe", "\"Bob\""), says: true));  // handed on: only a person knows
        Assert.Null(Asked(sb, Packed(sb, "1.3.0", "Something", "")));                          // says nothing about its maker
        var asked = Asked(sb, Packed(sb, "9.0.0", "Trucks", "\"Dora\""));
        Assert.Contains("A mod with this id ('a.mod') is in your list under another name: “Something 1.3.0”.", asked!.Question);
        Assert.Equal("1.3.0", Assert.Single(sb.Manager.Library()).Manifest.Version.ToString());
    }

    // ---- a pretend setup uses nothing of the real PC

    static void With(string variable, string? value, Action act)
    {
        var before = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, value);
        try { act(); }
        finally { Environment.SetEnvironmentVariable(variable, before); }
    }

    static (int Code, string Said) Cli(params string[] args)
    {
        var (output, error, text) = (Console.Out, Console.Error, new StringWriter());
        Console.SetOut(text);
        Console.SetError(text);
        try { return ((int)System.Reflection.Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [args])!, text.ToString()); }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
        }
    }

    static string ToEach(string name, params string[] roots) =>
        "[ " + string.Join(", ", roots.Select(r => $$"""{ "op": "copy", "from": "a.txt", "to": "{{{r}}}/{{name}}/a.txt" }""")) + " ]";

    static readonly string[] All = ["documents", "appdata", "localappdata", "locallow", "config", "data"];

    static List<string?> Real(string platform, string[] roots)
    {
        var game = new GameContext(new GameRef("game:x", null, "X", ["x"], []), Path.GetTempPath(), platform, null, null);
        return [.. roots.Select(r => game.RootDir(r, out _))];
    }

    [Theory]
    [InlineData("windows", "documents", "appdata", "localappdata", "locallow")]
    [InlineData("linux", "config", "data")]
    public void Every_folder_of_the_players_own_is_a_pretend_one(string platform, params string[] roots)
    {
        using var sb = new Sandbox();
        var name = "gdimm-test-" + Guid.NewGuid().ToString("N");
        var package = sb.AddMod("a.mod", "1.0.0", ToEach(name, roots), Sandbox.Files(("a.txt", "the mod's")));
        var real = Real(platform, roots);
        var pretend = Path.Combine(sb.Root, "mine");
        With("GDIMM_PRETEND_FOLDERS", pretend, () =>
        {
            var game = new GameContext(sb.Game.Game, sb.GameDir, platform, null, null);
            Assert.Equal(roots.Select(r => Path.Combine(pretend, r)), roots.Select(r => game.RootDir(r, out _)));
            Assert.Null(game.RootDir(platform == "linux" ? "documents" : "config", out _));      // what a game has no such folder for, it hasn't here either
            foreach (var on in new[] { true, false })
            {
                var state = GameState.Load(game, sb.Manager.Hashes, new RecordKey("a test's"));
                var plan = Planner.Build(game, state, on ? [EnabledMod.Of(package, null)] : [], sb.Manager.Hashes, Path.Combine(sb.Root, "aside"), null);
                Assert.Equal(roots.Length, plan.Changes.Count);
                Applier.Execute(plan, state, sb.Manager.Hashes);
                Assert.All(roots, r => Assert.Equal(on, File.Exists(Path.Combine(pretend, r, name, "a.txt"))));
            }
        });
        Assert.All(real, r => Assert.False(Directory.Exists(Path.Combine(r!, name))));
        Assert.Equal(real, Real(platform, roots));
    }

    [Theory]
    [InlineData("bin/game", "config", "data")]                                              // on Linux, the Linux version of a game
    [InlineData("game.exe", "documents", "appdata", "localappdata", "locallow")]
    public void Try_writes_into_pretend_folders_and_compares_them(string probe, params string[] roots)
    {
        if (OperatingSystem.IsWindows() && probe != "game.exe") return;
        using var sb = new Sandbox();
        var name = "gdimm-test-" + Guid.NewGuid().ToString("N");
        var folder = sb.ModFolder("a.mod", "1.0.0", ToEach(name, roots), Sandbox.Files(("a.txt", "the mod's")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"game.exe\"", $"\"{probe}\""));
        var (code, said) = Cli("try", folder, "--keep");
        var kept = said.Split('\n').Single(l => l.StartsWith("Kept: "))["Kept: ".Length..].Trim();
        try
        {
            Assert.True(code == 0, said);
            Assert.All(roots, r => Assert.Contains($"{{{r}}}/{name}/a.txt", said));
            Assert.Contains("the player's pretend folders are exactly as they were", said);
            Assert.Contains("GDIMM_PRETEND_FOLDERS", said);
            Assert.Null(Environment.GetEnvironmentVariable("GDIMM_PRETEND_FOLDERS"));
            Assert.All(Pretend.Roots(OperatingSystem.IsWindows()), r => Assert.True(Directory.Exists(Path.Combine(kept, r))));
        }
        finally { Directory.Delete(kept, recursive: true); }
        foreach (var real in Real("windows", All[..4]).Concat(Real("linux", All[4..]))) Assert.False(Directory.Exists(Path.Combine(real!, name)));
    }

    [Fact]
    public void A_pretend_Steam_library_hands_nothing_to_the_real_Steam()
    {
        using var box = new RevertTests.SteamBox();
        var game = box.Game;
        Assert.True(Manager.RunBySteam(game));
        Assert.Null(Manager.PlayAddress(game));
        Assert.Null(Manager.VerifyAddress(game));
        Assert.True(Manager.CanRevert(game));      // that reads the pretend Steam's own list
        With("GDIMM_STEAM_ROOTS", null, () =>
        {
            Assert.Equal("steam://rungameid/4242", Manager.PlayAddress(game));
            Assert.Equal("steam://validate/4242", Manager.VerifyAddress(game));
        });
    }

    [Fact]
    public void The_places_mods_name_are_not_looked_in_from_a_pretend_setup()
    {
        using var sb = new Sandbox();
        GameHints.EvenPretend = false;
        var real = Path.Combine(sb.Root, "a real copy");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "game.exe"), "the real game");
        var folder = sb.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"probe\": \"game.exe\"", $"\"probe\": \"game.exe\", \"look_in\": [\"{real.Replace('\\', '/')}\"]"));
        Package.Pack(folder, Path.Combine(sb.Root, "a.gdimod"));
        sb.Manager.Add(Path.Combine(sb.Root, "a.gdimod"));
        var game = sb.Manager.Game(Sandbox.Key);
        Assert.Null(game.Context);
        Assert.Contains("a pretend Steam library is in use", game.WhyNot);
        sb.Manager.SetChosenDir(game.Game, real);      // by hand it is the player's word
        Assert.Equal(real, sb.Manager.Game(Sandbox.Key).Context!.GameDir);
        sb.Manager.SetChosenDir(game.Game, null);
        GameHints.EvenPretend = true;
        sb.Manager.Refresh();
        Assert.Equal(real, sb.Manager.Game(Sandbox.Key).Context!.GameDir);
    }

    [Fact]
    public void A_plugin_starts_nothing_outside_the_pretend_game_and_only_in_its_prefix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        var game = sb.Game.Context!;
        var other = Path.Combine(sb.Root, "real");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "real.exe"), "MZ");
        File.WriteAllText(Path.Combine(other, "real.sh"), "#!/bin/sh");
        Directory.CreateSymbolicLink(sb.PathOf("linked"), other);
        sb.Write("bin/own.sh", "#!/bin/sh");
        foreach (var way in new[] { "../real/real.exe", @"..\real\real.exe", "bin/../../real/real.sh", "linked/real.exe" })
            Assert.Contains("leads out of", Assert.Throws<GdimmException>(() => GameStart.Command(game, way)).Message);

        var bin = Path.Combine(sb.Root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "wine"), "#!/bin/sh");
        With("PATH", bin, () => With("WINEPREFIX", "/the/real/prefix", () =>
        {
            var start = GameStart.Command(game, "game.exe");
            Assert.Equal((Path.Combine(bin, "wine"), sb.Prefix), (start.FileName, start.Environment["WINEPREFIX"]));
            Assert.Equal(sb.Prefix, GameStart.Command(game, "bin/own.sh").Environment["WINEPREFIX"]);
            // without a prefix of its own there is none: never the one in the real home
            var none = new GameContext(game.Game, game.GameDir, "proton", null, null);
            Assert.Contains("no Wine prefix chosen", Assert.Throws<GdimmException>(() => GameStart.Command(none, "game.exe")).Message);
        }));
        With("GDIMM_STEAM_ROOTS", null, () => Assert.Equal(Path.Combine(other, "real.sh"), Path.GetFullPath(GameStart.Command(game, "../real/real.sh").FileName)));
    }

    // ---- smaller things from the same report

    [Fact]
    public void An_empty_user_reg_is_enough_for_a_pretend_prefix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "a.ini", "to": "{documents}/Game/a.ini" }, { "op": "dll-override", "dlls": { "winhttp": "native" } } ]""", Sandbox.Files(("a.ini", "x")));
        var prefix = Path.Combine(sb.Root, "made by hand");
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        var said = Assert.Throws<GdimmException>(() => sb.Manager.SetChosenPrefix(sb.Game.Game, prefix)).Message;
        Assert.Contains("started something in once", said);
        Assert.Contains("an empty file named user.reg is enough", said);
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "");
        sb.Manager.SetChosenPrefix(sb.Game.Game, prefix);
        sb.Apply("a.mod");
        Assert.Equal("native", WineReg.Read(Path.Combine(prefix, "user.reg"))["winhttp"]);
        Assert.Single(Directory.GetFiles(Path.Combine(prefix, "drive_c"), "a.ini", SearchOption.AllDirectories));
        sb.Apply();
        Assert.Empty(WineReg.Read(Path.Combine(prefix, "user.reg")));
        Assert.Empty(Directory.GetFiles(Path.Combine(prefix, "drive_c"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_game_that_isnt_on_Steam_goes_by_its_bare_id()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        Assert.Equal(Sandbox.Key, sb.Manager.FindGame("testgame").Game.Key);
        Assert.Equal(0, Cli("folder", "testgame", sb.GameDir, "--home", sb.Manager.Home).Code);
        sb.Restart();
        Assert.Equal(sb.GameDir, sb.Manager.ChosenDir(Sandbox.Key));
        sb.Manager.MarkSame(Sandbox.Key, "game:another");
        foreach (var name in new[] { "testgame", "another", "game:another", Sandbox.Key }) Assert.Equal("game:another", sb.Manager.FindGame(name).Game.Key);
        sb.Manager.Separate("testgame");
        Assert.Equal(Sandbox.Key, sb.Manager.FindGame("testgame").Game.Key);
    }

    [Fact]
    public void A_homepage_is_read_from_a_mod_and_from_a_plugin()
    {
        using var sb = new Sandbox();
        var folder = sb.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")), "\"homepage\": \"https://example.org/a\"");
        Assert.Contains("homepage: https://example.org/a", Cli("inspect", folder).Said);
        var plugin = Plugin(sb, "1.0.0", "Maps", "\"Ann\"");
        Assert.Null(PluginInfo.Open(plugin).Homepage);
        var source = plugin[..^".gdiplugin".Length];
        File.WriteAllText(Path.Combine(source, "plugin.json"), File.ReadAllText(Path.Combine(source, "plugin.json")).Replace("\"assembly\"", "\"homepage\": \"https://example.org/p\", \"assembly\""));
        PluginInfo.Pack(source, plugin);      // pack knows the key
        Assert.Equal("https://example.org/p", PluginInfo.Open(plugin).Homepage);
    }

    // ---- from the review of 0.9.0

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_players_map_is_kept_when_Steams_list_cannot_be_read(bool busy)
    {
        using var box = SteamGame("Data/a.pak");
        // the pretend library's own file stands for the player's here: nobody can tell, which is the point
        box.Write("Data/a.pak", "the player's edit");
        File.SetLastWriteTimeUtc(Path.Combine(box.Dir, "Data/a.pak"), DateTime.UtcNow.AddDays(-1));
        if (busy) box.Appmanifest(flags: "1026", build: "78");
        else
        {
            box.Appmanifest(build: "78");
            File.Delete(Directory.GetFiles(box.Cache).Single());
        }
        var plan = box.Manager.Plan(box.Game, allOff: true);
        Assert.Contains(plan.Notes, n => n.Contains("Apply moves it to "));
        box.Manager.Apply(plan);
        Assert.Equal("stock a", File.ReadAllText(Assert.Single(box.Manager.KeptFor("steam:4242").Files)));
    }

    [Fact]
    public void Pretend_folders_by_themselves_are_ignored_and_that_is_said()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        _ = sb.Game;
        var (real, realLinux) = (Real("windows", All[..4]), Real("linux", All[4..]));
        With("GDIMM_PRETEND_FOLDERS", Path.Combine(sb.Root, "mine"), () =>
        {
            Assert.Null(Pretend.Ignored);
            Assert.Contains($"are the ones in {Path.Combine(sb.Root, "mine")}", sb.Manager.PretendLine());
            Assert.Contains($"used as they are: Test Game ({sb.GameDir})", sb.Manager.PretendLine());
            Assert.Contains("note: A pretend Steam library is in use", Cli("games", "--home", sb.Manager.Home).Said);
            Assert.Contains("note: A pretend Steam library is in use", Cli("status", "testgame", "--home", sb.Manager.Home).Said);
            With("GDIMM_STEAM_ROOTS", null, () =>
            {
                Assert.Equal(real, Real("windows", All[..4]));
                Assert.Equal(realLinux, Real("linux", All[4..]));
                Assert.Null(Pretend.Line([]));
                Assert.Contains("is ignored", Pretend.Ignored);
                Assert.Equal(2, Cli("plugins", "--home", sb.Manager.Home).Said.Split("is ignored").Length);
            });
        });
        Assert.Contains("are the real ones", sb.Manager.PretendLine());
    }

    static void Scribble(string file) => File.AppendAllText(file, ", and what the player made of it since");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_is_kept_for_the_player_is_no_other_name_of_what_is_still_saved(bool stops)
    {
        using var sb = new Sandbox();
        sb.Write("a.map", "the same map");
        sb.Write("b.map", "the same map");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.map", "1"), ("files/b.map", "2")));
        sb.Apply("a.mod");
        sb.Write("a.map", "saved by the game");
        if (stops)
        {
            Assert.Throws<InvalidOperationException>(() => sb.Manager.Apply(sb.PlanFor("a.mod"), step =>
            {
                if (step.StartsWith("1/", StringComparison.Ordinal)) throw new InvalidOperationException("the power went");
            }));
            sb.Restart();
        }
        else sb.Apply("a.mod");
        Scribble(Assert.Single(Kept(sb)));
        sb.Apply();
        Assert.Equal(("saved by the game", "the same map"), (sb.Read("a.map"), sb.Read("b.map")));
    }

    [Fact]
    public void An_Apply_that_stops_after_one_was_moved_out_can_be_taken_back_whatever_the_player_does_with_it()
    {
        using var sb = WithMap();
        sb.Write(Map, "saved by the game");
        Assert.Throws<InvalidOperationException>(() => sb.Manager.Apply(sb.PlanFor("a.mod"), step =>
        {
            if (step.StartsWith("1/", StringComparison.Ordinal)) throw new InvalidOperationException("the power went");
        }));
        Scribble(Assert.Single(Kept(sb)));
        sb.Restart();
        sb.Apply();
        Assert.Equal("saved by the game", sb.Read(Map));
        Assert.StartsWith("the player's map, and", File.ReadAllText(Assert.Single(Kept(sb))));
        Assert.False(sb.Exists(".gdimm"));
    }

    [Fact]
    public void Two_dropped_originals_that_are_the_same_are_two_files()
    {
        using var sb = new Sandbox();
        sb.Write("a.map", "the same map");
        sb.Write("b.map", "the same map");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.map", "1"), ("files/b.map", "2")));
        sb.Apply("a.mod");
        sb.Write("a.map", "x");
        sb.Write("b.map", "y");
        sb.Apply();
        var kept = Kept(sb);
        Assert.Equal(2, kept.Length);
        Scribble(kept[0]);
        Assert.Equal("the same map", File.ReadAllText(kept[1]));
    }

    [Fact]
    public void What_is_kept_counts_on_the_drive_it_goes_to_and_the_way_out_is_said()
    {
        using var sb = new Sandbox();
        sb.WriteBytes(Map, new byte[3 << 20]);
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/" + Map, "the mod's map")));
        sb.Apply("a.mod");
        sb.Write(Map, "saved by the game");
        var free = 1L << 20;
        Applier.DriveOf = folder => folder.StartsWith(sb.Manager.Home, StringComparison.Ordinal) ? ("home", free) : ("game", 1L << 30);
        try
        {
            var plan = sb.PlanFor();
            var said = Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message;
            Assert.Contains($"needs 3 MB on the drive of {Folder(sb)}, and 1 MB is free", said);
            Assert.Contains("yours to delete", said);
            Assert.Contains("Nothing in the game was changed", said);
            Assert.Empty(Kept(sb));
            free = 3 << 20;
            sb.Apply();
            Assert.Equal(3 << 20, new FileInfo(Assert.Single(Kept(sb))).Length);
            Assert.Equal(3 << 20, sb.Manager.SetAsideSize);
            Assert.Equal("saved by the game", sb.Read(Map));
        }
        finally { Applier.DriveOf = Applier.RealDrive; }

        // on the game's own drive it is moved: that needs no room at all
        sb.WriteBytes(Map, Enumerable.Repeat((byte)7, 3 << 20).ToArray());
        sb.Apply("a.mod");
        sb.Write(Map, "x");
        Applier.DriveOf = _ => ("one", 0);
        try { sb.Apply(); }
        finally { Applier.DriveOf = Applier.RealDrive; }
        Assert.Equal(2, Kept(sb).Length);
    }

    [Fact]
    public void The_host_that_try_has_answers_all_that_the_windows_one_does()
    {
        var host = typeof(Manager).Assembly.GetType("Gdimm.Core.Trial+Host", throwOnError: true)!;
        var map = host.GetInterfaceMap(typeof(Gdimm.Plugins.IPluginHost));
        // one that isn't there falls back to the interface's own, which throws
        Assert.Empty(map.InterfaceMethods.Zip(map.TargetMethods).Where(m => m.Second is null || m.Second.DeclaringType != host).Select(m => m.First.Name));
    }

    [Fact]
    public void Try_leaves_nothing_behind_when_nothing_could_be_tried()
    {
        using var sb = new Sandbox();
        var dir = Directory.CreateDirectory(Path.Combine(sb.Root, "broken")).FullName;
        File.WriteAllText(Path.Combine(dir, "plugin.json"), "{ not json");
        string[] Left() => Directory.GetDirectories(Path.GetTempPath(), "gdimm-try-*");
        var before = Left();
        var (code, said) = Cli("try", dir, "--keep");
        Assert.Equal(1, code);
        Assert.DoesNotContain("Kept: ", said);
        Assert.Equal(before, Left());
    }
}
