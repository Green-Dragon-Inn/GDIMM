using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

public class EngineTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    [Fact]
    public void Install_and_all_off_leaves_the_game_exactly_as_it_was()
    {
        using var sb = new Sandbox();
        sb.Write("data/config.pak", "original pak");
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/data/config.pak", "modded pak"), ("files/mods/new/a.dll", "dll")));

        sb.Apply("a.mod");
        Assert.Equal("modded pak", sb.Read("data/config.pak"));
        Assert.Equal("dll", sb.Read("mods/new/a.dll"));
        Assert.Single(sb.State.Applied);

        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
        Assert.False(Directory.Exists(sb.PathOf("mods")), "folders the manager made are removed again");
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")), "nothing of the manager stays in a normal game");
    }

    [Fact]
    public void The_same_file_from_two_mods_is_shared_and_stays_while_either_is_on()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/loader.dll", "loader"), ("files/a.dll", "a")));
        sb.AddMod("b.mod", "1.0.0", CopyAll, Sandbox.Files(("files/loader.dll", "loader"), ("files/b.dll", "b")));
        sb.Apply("a.mod", "b.mod");
        Assert.Equal(["a.mod", "b.mod"], sb.State.Files["game:loader.dll"].Owners);
        sb.Apply("b.mod");
        Assert.True(sb.Exists("loader.dll"));
        Assert.False(sb.Exists("a.dll"));
        sb.Apply();
        Assert.False(sb.Exists("loader.dll"));
    }

    [Fact]
    public void Two_mods_with_different_contents_for_one_file_are_a_conflict_and_nothing_changes()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/shared.dll", "one")));
        sb.AddMod("b.mod", "1.0.0", CopyAll, Sandbox.Files(("files/Shared.DLL", "two")));      // other capitals: still the same file
        var before = sb.Snapshot();
        var plan = sb.PlanFor("a.mod", "b.mod");
        Assert.False(plan.CanApply);
        var problem = Assert.Single(plan.Blocking);
        Assert.Contains("both install", problem.Message);
        Assert.Equal(["a.mod", "b.mod"], problem.ModIds.Order());
        Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan));
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void Requirements_versions_and_declared_conflicts_are_checked()
    {
        using var sb = new Sandbox();
        sb.AddMod("lib.mod", "1.4.0", CopyAll, Sandbox.Files(("files/lib.dll", "lib")));
        sb.AddMod("needs.new", "1.0.0", CopyAll, Sandbox.Files(("files/n.dll", "n")), """ "requires": [ { "id": "lib.mod", "version": ">=1.10" } ] """);
        sb.AddMod("needs.ok", "1.0.0", CopyAll, Sandbox.Files(("files/o.dll", "o")), """ "requires": [ "lib.mod" ], "conflicts": [ "needs.new" ] """);

        Assert.Contains("needs lib.mod, which is off", Assert.Single(sb.PlanFor("needs.ok").Blocking).Message);
        Assert.Equal(["lib.mod"], sb.Manager.EnableWithRequirements(Sandbox.Key, "needs.ok"));
        Assert.True(sb.Manager.Plan(sb.Game).CanApply);
        Assert.Contains("you have 1.4.0", Assert.Single(sb.PlanFor("needs.new", "lib.mod").Blocking).Message);      // 1.4 is older than 1.10
        Assert.True(sb.PlanFor("needs.ok", "lib.mod").CanApply);
        Assert.Contains(sb.PlanFor("needs.ok", "needs.new", "lib.mod").Blocking, p => p.Message.Contains("can't be on together"));
    }

    [Fact]
    public void Steam_verify_is_noticed_and_Apply_puts_the_mod_back()
    {
        using var sb = new Sandbox();
        sb.Write("engine.dll", "original engine");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/engine.dll", "modded engine")));
        sb.Apply("a.mod");
        sb.Write("engine.dll", "original engine");       // Steam's "Verify integrity of game files"

        var plan = sb.Manager.Plan(sb.Game);
        Assert.Contains(plan.Notes, n => n.Contains("game's own file again"));
        sb.Manager.Apply(plan);
        Assert.Equal("modded engine", sb.Read("engine.dll"));
        sb.Apply();
        Assert.Equal("original engine", sb.Read("engine.dll"));
    }

    [Fact]
    public void After_a_game_update_the_new_file_is_the_original_that_all_off_restores()
    {
        using var sb = new Sandbox();
        sb.Write("engine.dll", "engine v1");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/engine.dll", "modded engine")));
        sb.Apply("a.mod");
        sb.Write("engine.dll", "engine v2 from an update");

        var plan = sb.Manager.Plan(sb.Game);
        Assert.Contains(plan.Notes, n => n.Contains("changed outside GDIMM"));
        sb.Manager.Apply(plan);
        Assert.Equal("modded engine", sb.Read("engine.dll"));
        sb.Apply();
        Assert.Equal("engine v2 from an update", sb.Read("engine.dll"));
    }

    [Fact]
    public void A_mod_file_deleted_by_antivirus_is_noticed_and_put_back()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/winhttp.dll", "proxy")));
        sb.Apply("a.mod");
        File.Delete(sb.PathOf("winhttp.dll"));
        var plan = sb.Manager.Plan(sb.Game);
        Assert.Contains(plan.Notes, n => n.Contains("antivirus"));
        sb.Manager.Apply(plan);
        Assert.True(sb.Exists("winhttp.dll"));
    }

    [Fact]
    public void Updating_a_mod_replaces_its_files_and_drops_the_ones_it_no_longer_has()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "v1"), ("files/old.dll", "old")));
        sb.Apply("a.mod");
        sb.AddMod("a.mod", "1.1.0", CopyAll, Sandbox.Files(("files/a.dll", "v2"), ("files/new.dll", "new")));
        Assert.Contains("1.0.0 in the game", sb.Manager.Mods(sb.Game).Single().Status);
        sb.Apply("a.mod");
        Assert.Equal("v2", sb.Read("a.dll"));
        Assert.False(sb.Exists("old.dll"));
        Assert.True(sb.Exists("new.dll"));
        Assert.Equal("1.1.0", sb.State.Applied.Single().Version);
    }

    [Fact]
    public void Every_version_is_kept_the_one_added_last_is_used_and_any_of_them_can_be_chosen()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.2.0", CopyAll, Sandbox.Files(("files/a.dll", "v1.2.0")));
        sb.Apply("a.mod");

        // an update is dropped in: it is used, the old one is kept, and the game follows with Apply
        Assert.Contains("1.2.0 is kept", sb.Manager.Add(Pack(sb, "1.3.0", "v1.3.0 with a regression")).Single().Message);
        Assert.Equal("1.3.0", sb.Manager.Mods(sb.Game).Single().Manifest.Version.ToString());
        Assert.Contains("1.2.0 in the game", sb.Manager.Mods(sb.Game).Single().Status);
        sb.Apply("a.mod");
        Assert.Equal("v1.3.0 with a regression", sb.Read("a.dll"));

        // going back is choosing the old one; nobody has to find its file again
        Assert.Equal(["1.3.0", "1.2.0"], sb.Manager.VersionsOf(Sandbox.Key, "a.mod").Select(p => p.Manifest.Version.ToString()));
        sb.Manager.UseVersion(Sandbox.Key, "a.mod", "1.2.0");
        sb.Apply("a.mod");
        Assert.Equal("v1.2.0", sb.Read("a.dll"));
        Assert.Equal("1.2.0", sb.State.Applied.Single().Version);
        Assert.Throws<GdimmException>(() => sb.Manager.UseVersion(Sandbox.Key, "a.mod", "9.9.9"));

        // an older file that is dropped in is used too: what someone adds is what they mean
        Assert.Contains("Went back", sb.Manager.Add(Pack(sb, "1.1.0", "v1.1.0")).Single().Message);
        Assert.Equal("1.1.0", sb.Manager.Mods(sb.Game).Single().Manifest.Version.ToString());
        // and so is one that was there all along
        Assert.Contains("in use again", sb.Manager.Add(Pack(sb, "1.3.0", "v1.3.0 with a regression")).Single().Message);
        Assert.Equal("1.3.0", sb.Manager.Mods(sb.Game).Single().Manifest.Version.ToString());
        Assert.Equal(3, sb.Manager.VersionsOf(Sandbox.Key, "a.mod").Count);

        // test builds stand next to each other, each under its own label
        sb.Manager.Add(Pack(sb, "1.4.0-dev.aaaa1111", "try one"));
        sb.Manager.Add(Pack(sb, "1.4.0-dev.bbbb2222", "try two"));
        Assert.Equal(5, sb.Manager.VersionsOf(Sandbox.Key, "a.mod").Count);
        sb.Manager.UseVersion(Sandbox.Key, "a.mod", "1.4.0-dev.aaaa1111");
        sb.Apply("a.mod");
        Assert.Equal("try one", sb.Read("a.dll"));

        // a second start of the manager still uses the chosen one, not the newest
        sb.Restart();
        Assert.Equal("1.4.0-dev.aaaa1111", sb.Manager.Mods(sb.Game).Single().Manifest.Version.ToString());

        // one version can go; the one in the game can't until something else is
        Assert.Contains("is the one in the game", Assert.Throws<GdimmException>(() => sb.Manager.Remove(Sandbox.Key, "a.mod", "1.4.0-dev.aaaa1111")).Message);
        sb.Manager.Remove(Sandbox.Key, "a.mod", "1.1.0");
        Assert.Equal(4, sb.Manager.VersionsOf(Sandbox.Key, "a.mod").Count);
        Assert.Contains("still in the game", Assert.Throws<GdimmException>(() => sb.Manager.Remove(Sandbox.Key, "a.mod")).Message);
        sb.Apply();
        sb.Manager.Remove(Sandbox.Key, "a.mod");
        Assert.Empty(sb.Manager.Library());

        static string Pack(Sandbox sb, string version, string content)
        {
            var file = Path.Combine(sb.Root, $"a-{version}-{Guid.NewGuid():N}.gdimod");
            Package.Pack(sb.ModFolder("a.mod", version, CopyAll, Sandbox.Files(("files/a.dll", content))), file);
            return file;
        }
    }

    [Fact]
    public void The_same_version_number_with_other_contents_is_called_out()
    {
        using var sb = new Sandbox();
        var first = sb.AddMod("a.mod", "1.2.0", CopyAll, Sandbox.Files(("files/a.dll", "one")));
        var twin = Path.Combine(sb.Root, "twin.gdimod");
        var twinPackage = Package.Pack(sb.ModFolder("a.mod", "1.2.0", CopyAll, Sandbox.Files(("files/a.dll", "two"))), twin);
        Assert.NotEqual(first.ContentId, twinPackage.ContentId);
        Assert.Contains("same version number", sb.Manager.Add(twin).Single().Message);
        Assert.Single(sb.Manager.VersionsOf(Sandbox.Key, "a.mod"));      // one number, one file: the build added last
    }

    [Fact]
    public void A_config_file_keeps_the_players_edits_through_updates_and_removal()
    {
        using var sb = new Sandbox();
        const string install = """[ { "op": "copy", "from": "files/mod.dll", "to": "{game}/mod.dll" }, { "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini", "mode": "config" } ]""";
        sb.AddMod("a.mod", "1.0.0", install, Sandbox.Files(("files/mod.dll", "v1"), ("files/mod.ini", "speed=1\n")));
        sb.Apply("a.mod");
        Assert.Equal("speed=1\n", sb.Read("mod.ini"));

        sb.Write("mod.ini", "speed=9\n");                 // the player edits it
        Assert.True(sb.Manager.Plan(sb.Game).NothingToDo);
        sb.AddMod("a.mod", "1.1.0", install, Sandbox.Files(("files/mod.dll", "v2"), ("files/mod.ini", "speed=1\nnew=1\n")));
        sb.Apply("a.mod");
        Assert.Equal("v2", sb.Read("mod.dll"));
        Assert.Equal("speed=9\n", sb.Read("mod.ini"));

        var off = sb.Apply();
        Assert.Contains(off.Changes, c => c.Kind == ChangeKind.Keep);
        Assert.Equal("speed=9\n", sb.Read("mod.ini"));
        Assert.False(sb.Exists("mod.dll"));
    }

    [Fact]
    public void An_untouched_config_file_is_updated_and_removed_like_any_other()
    {
        using var sb = new Sandbox();
        const string install = """[ { "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini", "mode": "config" } ]""";
        sb.AddMod("a.mod", "1.0.0", install, Sandbox.Files(("files/mod.ini", "speed=1\n")));
        sb.Apply("a.mod");
        sb.AddMod("a.mod", "1.1.0", install, Sandbox.Files(("files/mod.ini", "speed=2\n")));
        sb.Apply("a.mod");
        Assert.Equal("speed=2\n", sb.Read("mod.ini"));
        sb.Apply();
        Assert.False(sb.Exists("mod.ini"));
    }

    [Fact]
    public void A_config_file_the_player_already_had_is_never_touched()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "mine=1\n");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini", "mode": "config" } ]""", Sandbox.Files(("files/mod.ini", "speed=1\n")));
        sb.Apply("a.mod");
        Assert.Equal("mine=1\n", sb.Read("mod.ini"));
        sb.Apply();
        Assert.Equal("mine=1\n", sb.Read("mod.ini"));
    }

    [Fact]
    public void Settings_are_written_into_the_ini_and_change_the_fingerprint()
    {
        using var sb = new Sandbox();
        const string extra = """
            "multiplayer": "everyone",
            "settings": [ { "id": "cap", "label": "Unit cap", "type": "integer", "default": 500, "min": 100, "max": 9000 },
                          { "id": "fog", "label": "Fog", "type": "boolean", "default": true, "true": "on", "false": "off" } ]
            """;
        const string install = """
            [ { "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini" },
              { "op": "ini", "file": "{game}/mod.ini", "set": { "Rules": { "UnitCap": "{setting.cap}", "Fog": "{setting.fog}" } } } ]
            """;
        sb.AddMod("a.mod", "1.0.0", install, Sandbox.Files(("files/mod.ini", "; rules\r\n[Rules]\r\nUnitCap = 1\r\n\r\n[Other]\r\nx=1\r\n")), extra);
        sb.Apply("a.mod");
        Assert.Equal("; rules\r\n[Rules]\r\nUnitCap = 500\r\nFog=on\r\n\r\n[Other]\r\nx=1\r\n", sb.Read("mod.ini"));
        var defaults = Fingerprint.Of(sb.State.Applied);

        Assert.Throws<GdimmException>(() => sb.Manager.SetSetting(Sandbox.Key, "a.mod", "cap", "99999"));
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "cap", "2000");
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "fog", "false");
        Assert.Contains("settings changed", sb.Manager.Mods(sb.Game).Single().Status);
        sb.Apply("a.mod");
        Assert.Contains("UnitCap = 2000\r\nFog=off", sb.Read("mod.ini"));
        Assert.NotEqual(defaults, Fingerprint.Of(sb.State.Applied));
        Assert.Equal("cap=2000;fog=false", sb.State.Applied.Single().SettingsText);

        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "cap", null);
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "fog", null);
        sb.Apply("a.mod");
        Assert.Equal(defaults, Fingerprint.Of(sb.State.Applied));
    }

    [Fact]
    public void A_hotkey_is_chosen_by_name_and_written_the_way_the_mod_reads_it()
    {
        using var sb = new Sandbox();
        const string extra = """
            "settings": [ { "id": "menu", "label": "Menu key", "type": "key", "default": "F8" },
                          { "id": "unity", "label": "Toggle key", "type": "key", "default": 45, "write": "name" } ]
            """;
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/mod.ini", "set": { "Keys": { "Menu": "{setting.menu}", "Toggle": "{setting.unity}" } } } ]""", null, extra);
        var defs = sb.Manager.ModsFor(Sandbox.Key).Single().Manifest.Settings;
        Assert.Equal("119", defs[0].Default);
        Assert.Equal("F8", defs[0].Shown(defs[0].Default));
        sb.Apply("a.mod");
        Assert.Equal("[Keys]\nMenu=119\nToggle=Insert\n", sb.Read("mod.ini"));

        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "menu", "f10");        // by name, any capitals
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "unity", "75");         // or by code
        Assert.Contains("not a key", Assert.Throws<GdimmException>(() => sb.Manager.SetSetting(Sandbox.Key, "a.mod", "menu", "the any key")).Message);
        sb.Apply("a.mod");
        Assert.Equal("[Keys]\nMenu=121\nToggle=K\n", sb.Read("mod.ini"));
        Assert.Equal("menu=121;unity=75", sb.State.Applied.Single().SettingsText);
    }

    [Fact]
    public void A_game_that_isnt_on_Steam_is_found_in_the_folder_the_player_names_with_the_prefix_around_it()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        // a game installed into its own prefix, run by plain Wine: the user folder has the Linux user's name
        var prefix = Path.Combine(sb.Root, "own-prefix", "pfx");
        var gameDir = Path.Combine(prefix, "drive_c", "Games", "Test Game");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "Public"));
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "frodo", "AppData", "Roaming"));
        File.WriteAllText(Path.Combine(gameDir, "game.exe"), "the game");
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files/options.ini", "to": "{appdata}/My Game Files/options.ini" }, { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""",
            Sandbox.Files(("files/options.ini", "x=1")));

        var game = sb.Manager.Library()[0].Manifest.Game;
        Assert.Null(sb.Manager.Game(Sandbox.Key).Context);
        Assert.Contains("select the folder", sb.Manager.Game(Sandbox.Key).WhyNot);
        Assert.Contains("doesn't look like", Assert.Throws<GdimmException>(() => sb.Manager.SetChosenDir(game, sb.Root)).Message);
        sb.Manager.SetChosenDir(game, gameDir);
        var ctx = sb.Manager.Game(Sandbox.Key).Context!;
        Assert.Equal("proton", ctx.Platform);
        Assert.Equal(prefix, ctx.PrefixDir);

        sb.Manager.SetEnabledIds(Sandbox.Key, ["a.mod"]);
        sb.Manager.Apply(sb.Manager.Plan(sb.Manager.Game(Sandbox.Key)));
        Assert.Equal("x=1", File.ReadAllText(Path.Combine(prefix, "drive_c", "users", "frodo", "AppData", "Roaming", "My Game Files", "options.ini")));
        Assert.Equal("native", WineReg.Read(Path.Combine(prefix, "user.reg"))["msvcr71"]);

        // a prefix named by hand wins; Proton's compatdata folder is accepted for its pfx
        Assert.Contains("not a Wine or Proton prefix", Assert.Throws<GdimmException>(() => sb.Manager.SetChosenPrefix(game, sb.GameDir)).Message);
        sb.Manager.SetChosenPrefix(game, sb.Root);          // sb.Root has the prefix in "pfx", like a compatdata folder
        Assert.Equal(sb.Prefix, sb.Manager.Game(Sandbox.Key).Context!.PrefixDir);
    }

    [Fact]
    public void Byte_patches_apply_combine_and_come_out_again()
    {
        using var sb = new Sandbox();
        var exe = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();
        sb.WriteBytes("game.exe", exe);
        var sha = Hashing.Sha256(exe);
        string Patch(int offset, string newHex) =>
            $$"""[ { "op": "patch", "file": "{game}/game.exe", "expect": ["{{sha}}"], "bytes": [ { "offset": {{offset}}, "old": "{{Hex.Of(exe.AsSpan(offset, 2))}}", "new": "{{newHex}}" } ] } ]""";
        sb.AddMod("a.mod", "1.0.0", Patch(100, "9090"));
        sb.AddMod("b.mod", "1.0.0", Patch(200, "ebfe"));
        sb.AddMod("same.as.a", "1.0.0", Patch(100, "9090"));
        sb.AddMod("clash.a", "1.0.0", Patch(100, "cccc"));

        sb.Apply("a.mod", "b.mod", "same.as.a");
        var patched = File.ReadAllBytes(sb.PathOf("game.exe"));
        Assert.Equal("9090", Hex.Of(patched.AsSpan(100, 2)));
        Assert.Equal("ebfe", Hex.Of(patched.AsSpan(200, 2)));
        Assert.Equal(exe.Length, patched.Length);

        var clash = sb.PlanFor("a.mod", "clash.a");
        Assert.Contains("can't both change", Assert.Single(clash.Blocking).Message);

        sb.Apply("b.mod");                                  // from the original each time: a's patch is gone, b's stays
        patched = File.ReadAllBytes(sb.PathOf("game.exe"));
        Assert.Equal(Hex.Of(exe.AsSpan(100, 2)), Hex.Of(patched.AsSpan(100, 2)));
        Assert.Equal("ebfe", Hex.Of(patched.AsSpan(200, 2)));
        sb.Apply();
        Assert.Equal(exe, File.ReadAllBytes(sb.PathOf("game.exe")));
    }

    [Fact]
    public void A_patch_made_for_another_version_of_the_game_is_refused()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("game.exe", new byte[1000]);
        sb.AddMod("a.mod", "1.0.0", $$"""[ { "op": "patch", "file": "{game}/game.exe", "expect": ["{{new string('a', 64)}}"], "bytes": [ { "offset": 10, "old": "0000", "new": "9090" } ] } ]""");
        Assert.Contains("different version", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
    }

    [Fact]
    public void A_pattern_patch_finds_its_bytes_wherever_they_are()
    {
        using var sb = new Sandbox();
        var exe = new byte[2000];
        new Random(5).NextBytes(exe);
        byte[] code = [0x0f, 0x84, 0x12, 0x34, 0x00, 0x00, 0x8b, 0xc1];
        code.CopyTo(exe, 777);
        sb.WriteBytes("game.exe", exe);
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "patch", "file": "{game}/game.exe", "find": [ { "pattern": "0f 84 ?? ?? 00 00 8b c1", "replace": "90 e9 ?? ?? 00 00 ?? ??" } ] } ]""");
        sb.Apply("a.mod");
        Assert.Equal("90e9123400008bc1", Hex.Of(File.ReadAllBytes(sb.PathOf("game.exe")).AsSpan(777, 8)));
        sb.Apply();
        Assert.Equal(exe, File.ReadAllBytes(sb.PathOf("game.exe")));
    }

    [Fact]
    public void A_delta_turns_the_original_exe_into_the_modded_one_without_shipping_it()
    {
        using var sb = new Sandbox();
        var random = new Random(11);
        var original = new byte[300_000];
        random.NextBytes(original);
        var modded = original.ToList();
        modded[5000] ^= 0xff;                                              // a byte changed in place
        modded.InsertRange(120_000, Encoding.ASCII.GetBytes("new code cave with the co-op hooks"));      // everything after it moves
        modded.AddRange(new byte[4096]);                                   // a new section at the end
        var target = modded.ToArray();

        var delta = Delta.Create(original, target);
        Assert.True(delta.Length < 6000, $"the delta has {delta.Length} bytes for a few changes");
        Assert.Equal(target, Delta.Apply(original, delta));

        sb.WriteBytes("game.exe", original);
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "delta", "file": "{game}/game.exe", "patch": "patches/game.exe.gdelta" } ]""",
            new Dictionary<string, byte[]> { ["patches/game.exe.gdelta"] = delta });
        sb.Apply("a.mod");
        Assert.Equal(target, File.ReadAllBytes(sb.PathOf("game.exe")));
        sb.Apply();
        Assert.Equal(original, File.ReadAllBytes(sb.PathOf("game.exe")));

        original[0] ^= 1;                                                  // another version of the game
        sb.WriteBytes("game.exe", original);
        Assert.Contains("different version", Assert.Single(sb.PlanFor("a.mod").Blocking).Message);
    }

    [Fact]
    public void Proton_dll_overrides_are_set_and_put_back_and_the_rest_of_the_registry_is_untouched()
    {
        using var sb = new Sandbox();
        var before = File.ReadAllText(sb.UserReg);
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "dll-override", "dlls": { "winhttp": "native,builtin", "atl100": "native" } } ]""",
            Sandbox.Files(("files/winhttp.dll", "proxy")));
        if (OperatingSystem.IsWindows())
        {
            sb.Apply("a.mod");                             // on Windows there is nothing to set
            Assert.Equal(before, File.ReadAllText(sb.UserReg));
            return;
        }
        sb.Apply("a.mod");
        var values = WineReg.Read(sb.UserReg);
        Assert.Equal("native,builtin", values["winhttp"]);
        Assert.Equal("native", values["atl100"]);
        Assert.Contains("[Software\\\\Other] 1\n\"x\"=\"y\"", File.ReadAllText(sb.UserReg));
        sb.Apply();
        Assert.Equal(before, File.ReadAllText(sb.UserReg));
    }

    [Fact]
    public void Steps_can_depend_on_the_platform_and_on_settings()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """
            [ { "op": "copy", "from": "files/win.dll", "to": "{game}/win.dll", "when": { "platform": ["windows"] } },
              { "op": "copy", "from": "files/proton.dll", "to": "{game}/proton.dll", "when": { "platform": ["proton"] } },
              { "op": "copy", "from": "files/extra.dll", "to": "{game}/extra.dll", "when": { "setting": { "extra": true } } } ]
            """, Sandbox.Files(("files/win.dll", "w"), ("files/proton.dll", "p"), ("files/extra.dll", "e")),
            """ "settings": [ { "id": "extra", "label": "Extra", "type": "boolean", "default": false } ] """);
        sb.Apply("a.mod");
        Assert.Equal(OperatingSystem.IsWindows(), sb.Exists("win.dll"));
        Assert.Equal(!OperatingSystem.IsWindows(), sb.Exists("proton.dll"));
        Assert.False(sb.Exists("extra.dll"));
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "extra", "true");
        sb.Apply("a.mod");
        Assert.True(sb.Exists("extra.dll"));
    }

    [Fact]
    public void On_Linux_a_mod_uses_the_folder_spelling_the_game_has()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.Write("Data/Language/ENGLISH/text.pak", "original");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/data/language/English/text.pak", "modded"), ("files/data/language/English/extra.pak", "x")));
        sb.Apply("a.mod");
        Assert.Equal("modded", sb.Read("Data/Language/ENGLISH/text.pak"));
        Assert.True(sb.Exists("Data/Language/ENGLISH/extra.pak"));
        Assert.False(Directory.Exists(sb.PathOf("data")), "no second folder with other capitals, which the game would never look in");
        sb.Apply();
        Assert.Equal("original", sb.Read("Data/Language/ENGLISH/text.pak"));
    }

    [Fact]
    public void A_remove_step_takes_a_game_file_away_and_all_off_brings_it_back()
    {
        using var sb = new Sandbox();
        sb.Write("movies/intro.bik", "a long intro");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "remove", "file": "{game}/movies/intro.bik" } ]""");
        sb.Apply("a.mod");
        Assert.False(sb.Exists("movies/intro.bik"));
        sb.Apply();
        Assert.Equal("a long intro", sb.Read("movies/intro.bik"));
    }

    [Fact]
    public void An_Apply_that_was_cut_short_is_picked_up_from_its_journal()
    {
        using var sb = new Sandbox();
        sb.Write("engine.dll", "original engine");
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/engine.dll", "modded engine"), ("files/b.dll", "b")));
        sb.Apply("a.mod");
        var ctx = sb.Game.Context!;
        var entry = sb.State.Files["game:engine.dll"];

        // as if the power went after engine.dll was put back but before the record was saved:
        // the journal says "engine.dll: about to become the original again", the record still says "modded"
        File.WriteAllText(GameState.JournalFile(ctx), $$"""{"key":"game:engine.dll","entry":null}""" + "\n");
        sb.MarkRecord();
        File.Copy(GameState.BackupFile(ctx, entry.Original!.Sha256), sb.PathOf("engine.dll"), overwrite: true);

        sb.Restart();
        Assert.False(sb.State.Files.ContainsKey("game:engine.dll"));
        Assert.False(File.Exists(GameState.JournalFile(ctx)));
        // without the journal, the manager would have taken the restored file for a game update; with it, all is in order
        var plan = sb.PlanFor();
        Assert.Empty(plan.Notes);
        sb.Manager.Apply(plan);
        Assert.Equal(before, sb.Snapshot());
    }

    [Theory]
    [InlineData("{0}/game.exe")]                                   // started straight from its folder
    [InlineData("Z:{1}\\game.exe")]                                // as Wine names a running Windows game
    public void Nothing_is_changed_while_the_game_runs(string commandLine)
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")));
        var plan = sb.PlanFor("a.mod");
        var fake = string.Format(commandLine, sb.GameDir, sb.GameDir.Replace('/', '\\'));
        using var game = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("bash") { ArgumentList = { "-c", "exec -a \"$0\" sleep 30", fake } })!;
        try
        {
            Thread.Sleep(300);
            Assert.Equal(["game.exe"], sb.Game.Context!.RunningProcesses());
            Assert.Contains("Close Test Game first", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
            Assert.False(sb.Exists("a.dll"));
        }
        finally
        {
            game.Kill();
            game.WaitForExit();
        }
        Assert.Empty(sb.Game.Context!.RunningProcesses());
        sb.Manager.Apply(plan);
        Assert.True(sb.Exists("a.dll"));
    }

    [Fact]
    public void The_game_is_never_left_half_changed_when_a_package_turns_out_damaged()
    {
        using var sb = new Sandbox();
        sb.Write("a.dll", "original a");
        var package = sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", new string('m', 5000)), ("files/z.dll", new string('z', 5000))));
        // the file in the list is damaged after it was added and checked
        var bytes = File.ReadAllBytes(package.Location);
        var at = Encoding.Latin1.GetString(bytes).LastIndexOf("files/z.dll", StringComparison.Ordinal);
        using (var zip = System.IO.Compression.ZipFile.Open(package.Location, System.IO.Compression.ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("files/z.dll")!;
            entry.Delete();
            using var s = zip.CreateEntry("files/z.dll").Open();
            s.Write(Encoding.UTF8.GetBytes(new string('!', 5000)));
        }
        Assert.True(at > 0);
        sb.Manager.Refresh();
        sb.Manager.SetEnabledIds(Sandbox.Key, ["a.mod"]);
        var plan = sb.Manager.Plan(sb.Game);
        Assert.Contains("damaged", Assert.Throws<GdimmException>(() => sb.Manager.Apply(plan)).Message);
        Assert.False(sb.Exists("z.dll"));
        Assert.False(File.Exists(sb.PathOf("z.dll.gdimm-new")));
        // what did get done is on record, and going back works
        sb.Apply();
        Assert.Equal("original a", sb.Read("a.dll"));
    }

    [Fact]
    public void Going_back_to_what_is_in_the_game_undoes_switches_settings_and_versions()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.2.0", CopyAll, Sandbox.Files(("files/a.dll", "v1.2.0")));
        sb.AddMod("b.mod", "1.0.0", """
            [ { "op": "copy", "from": "files/b.dll", "to": "{game}/b.dll" },
              { "op": "copy", "from": "files/extra.dll", "to": "{game}/extra.dll", "when": { "setting": { "extra": true } } } ]
            """, Sandbox.Files(("files/b.dll", "b"), ("files/extra.dll", "e")),
            """ "settings": [ { "id": "extra", "label": "Extra", "type": "boolean", "default": false } ] """);
        sb.AddMod("c.mod", "1.0.0", """[ { "op": "copy", "from": "files/c.dll", "to": "{game}/c.dll" } ]""", Sandbox.Files(("files/c.dll", "c")));
        sb.Manager.SetSetting(Sandbox.Key, "b.mod", "extra", "true");
        sb.Apply("a.mod", "b.mod");

        // the player switches mods around, changes a setting and takes a newer version, and applies none of it
        var newer = Path.Combine(sb.Root, "a-1.3.0.gdimod");
        Package.Pack(sb.ModFolder("a.mod", "1.3.0", CopyAll, Sandbox.Files(("files/a.dll", "v1.3.0"))), newer);
        sb.Manager.Add(newer);
        sb.Manager.SetSetting(Sandbox.Key, "b.mod", "extra", null);
        sb.Manager.SetEnabledIds(Sandbox.Key, ["b.mod", "c.mod"]);
        Assert.False(sb.Manager.Plan(sb.Game).NothingToDo);

        sb.Manager.BackToApplied(sb.Game);
        Assert.True(sb.Manager.Plan(sb.Game).NothingToDo);
        Assert.Equal(["a.mod", "b.mod"], sb.Manager.EnabledIds(Sandbox.Key));
        Assert.Equal("1.2.0", sb.Manager.Mods(sb.Game).First(m => m.Id == "a.mod").Manifest.Version.ToString());
        Assert.Equal("true", sb.Manager.SettingsOf(Sandbox.Key, "b.mod")["extra"]);
        Assert.Equal(2, sb.Manager.VersionsOf(Sandbox.Key, "a.mod").Count);      // the newer file stays in the list
    }
}
