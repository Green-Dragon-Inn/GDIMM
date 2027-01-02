using System.Buffers.Binary;
using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Back to the game as Steam installed it, on a pretend Steam library with Steam's own kind of file lists.</summary>
public class RevertTests
{
    /// <summary>A Steam library with one game in it, as Steam writes it: the game, its appmanifest and its depot's list of files.</summary>
    internal sealed class SteamBox : IDisposable
    {
        public Sandbox Box { get; } = new();
        public string Steam => Path.Combine(Box.Root, "steam");
        public string Dir => Path.Combine(Steam, "steamapps", "common", "Test Game");
        public string Cache => Path.Combine(Steam, "depotcache");
        public Dictionary<string, string> Original { get; } = new()
        {
            ["game.exe"] = "the game", ["Data/a.pak"] = "stock a", ["Data/b.pak"] = "stock b", ["Data/config/base.ini"] = "stock", ["bin/tool.exe"] = "tool",
        };
        public Manager Manager => Box.Manager;
        public GameInfo Game => Manager.Games().Single();
        public GameContext Context => Game.Context!;

        public SteamBox(string? modFile = "Mods/mine.dll")
        {
            Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Steam);
            Directory.CreateDirectory(Cache);
            foreach (var (path, text) in Original) Write(path, text);
            Appmanifest();
            WriteManifest([.. Original.Select(f => (f.Key, (long)f.Value.Length, 0u)), ("steam_cloud", 0L, 64u), ("Data", 0L, 64u)]);
            if (modFile is not null) AddMod("my.mod", (modFile, "from GDIMM"));
        }

        public void Dispose() => Box.Dispose();

        public void Appmanifest(string flags = "4", string build = "77", bool saysWhen = true) => File.WriteAllText(Path.Combine(Steam, "steamapps", "appmanifest_4242.acf"), $$"""
            "AppState" { "appid" "4242" "name" "Test Game" "StateFlags" "{{flags}}" "installdir" "Test Game" {{(saysWhen ? $"\"LastUpdated\" \"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\"" : "")}} "buildid" "{{build}}"
              "InstalledDepots" { "4243" { "manifest" "1234567890123456789" "size" "1" } } }
            """);

        public void AddMod(string id, params (string Path, string Text)[] files)
        {
            var dir = Path.Combine(Box.Root, "src-" + id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "mod.json"), $$"""
                { "format": "gdimm-1", "id": "{{id}}", "name": "{{id}}", "version": "1.0.0",
                  "game": { "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" },
                  "install": [ { "op": "copy", "from": "files", "to": "{game}", "mode": "new" } ] }
                """);
            foreach (var (path, text) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, "files", path))!);
                File.WriteAllText(Path.Combine(dir, "files", path), text);
            }
            Package.Pack(dir, Path.Combine(Box.Root, id + ".gdimod"));
            Manager.Add(Path.Combine(Box.Root, id + ".gdimod"));
        }

        public void Write(string rel, string text)
        {
            var path = Path.Combine(Dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public bool Has(string rel) => File.Exists(Path.Combine(Dir, rel));
        public string Read(string rel) => File.ReadAllText(Path.Combine(Dir, rel));

        public SortedDictionary<string, string> Snapshot() => new(Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Dir, f).Replace('\\', '/'), File.ReadAllText), StringComparer.Ordinal);

        public void WriteManifest(IEnumerable<(string Path, long Size, uint Flags)> files, bool encrypted = false) =>
            File.WriteAllBytes(Path.Combine(Cache, "4243_1234567890123456789.manifest"), Manifest(files, encrypted));
    }

    static byte[] Number(ulong value)
    {
        var bytes = new List<byte>();
        for (; value >= 128; value >>= 7) bytes.Add((byte)(value | 128));
        bytes.Add((byte)value);
        return [.. bytes];
    }

    static byte[] Bytes(int field, byte[] data) => [.. Number((ulong)(field << 3 | 2)), .. Number((ulong)data.Length), .. data];
    static byte[] Value(int field, ulong value) => [.. Number((ulong)(field << 3)), .. Number(value)];

    /// <summary>A depot's list as Steam stores it, with the parts this manager doesn't use (hashes, chunks, a signature) in it too.</summary>
    static byte[] Manifest(IEnumerable<(string Path, long Size, uint Flags)> files, bool encrypted = false)
    {
        byte[] Section(uint magic, byte[] data)
        {
            var head = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(head, magic);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)data.Length);
            return [.. head, .. data];
        }
        var payload = files.SelectMany(f => Bytes(1,
        [
            .. Bytes(1, Encoding.UTF8.GetBytes(f.Path.Replace('/', '\\'))), .. Value(2, (ulong)f.Size), .. Value(3, f.Flags), .. Bytes(4, new byte[20]), .. Bytes(5, new byte[20]),
            .. Bytes(6, [.. Bytes(1, new byte[20]), 0x15, 1, 2, 3, 4]),
        ])).ToArray();
        return [.. Section(0x71F617D0, payload), .. Section(0x1F4812BE, [.. Value(1, 4243), .. Value(4, encrypted ? 1u : 0u)]), .. Section(0x1B81B817, [1, 2, 3]), 0xAB, 0x15, 0xC4, 0x32];
    }

    static string[] Names(IEnumerable<FoundFile> files) => [.. files.Select(f => f.Rel)];

    [Fact]
    public void What_others_put_in_moves_out_and_can_be_put_back()
    {
        using var box = new SteamBox();
        box.Write("winhttp.dll", "loader");
        box.Write("BepInEx/plugins/Old/Old.dll", "old mod");
        box.Write("BepInEx/config/save.sav", "a loader's folder has nothing of the game's");
        box.Write("Data/zz_mod.pak", "an extra pak");
        Directory.CreateDirectory(Path.Combine(box.Dir, "BepInEx", "cache"));
        box.Write("Data/a.pak", "changed by another manager");
        File.Delete(Path.Combine(box.Dir, "bin", "tool.exe"));
        var before = box.Snapshot();

        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(["BepInEx/config/save.sav", "BepInEx/plugins/Old/Old.dll", "Data/zz_mod.pak", "winhttp.dll"], Names(scan.Extra));
        Assert.Equal(["Data/a.pak"], Names(scan.Changed));
        Assert.Equal(["bin/tool.exe"], scan.Missing);
        Assert.Empty(scan.Kept);
        Assert.Contains("BepInEx/   (2 files", scan.Text());
        Assert.Equal(before, box.Snapshot());      // looking changes nothing

        var result = box.Manager.Revert(box.Game);
        Assert.Equal(4, result.Moved);
        Assert.Equal(["Data/a.pak", "Data/b.pak", "Data/config/base.ini", "game.exe"], box.Snapshot().Keys);
        Assert.False(Directory.Exists(Path.Combine(box.Dir, "BepInEx")));
        Assert.Equal(Path.GetDirectoryName(box.Dir), Path.GetDirectoryName(result.Folder));      // beside the game, not in it
        Assert.Equal("old mod", File.ReadAllText(Path.Combine(result.Folder!, "files", "BepInEx", "plugins", "Old", "Old.dll")));
        Assert.Equal("changed by another manager", box.Read("Data/a.pak"));      // the game's own files are the second step's
        Assert.False(Directory.Exists(Path.Combine(result.Folder!, "changed game files")));

        // the second step, Steam's check: a copy of what it is about to replace, beside what was moved. Then second thoughts
        Assert.Equal(result.Folder, box.Manager.KeepChangedFiles(box.Game, result.Folder));
        Assert.Equal("changed by another manager", box.Read("Data/a.pak"));      // until Steam has put its own there, the game still has a file in that place
        box.Write("Data/a.pak", box.Original["Data/a.pak"]);
        Assert.Equal([result.Folder!], Revert.Earlier(box.Context));
        Assert.Equal((5, 0), box.Manager.PutBack(box.Game, result.Folder!));
        Assert.Equal(before, box.Snapshot());
        Assert.False(Directory.Exists(result.Folder));
        Assert.Empty(Revert.Earlier(box.Context));
    }

    [Fact]
    public void A_hand_installed_mod_blocks_with_one_problem_and_after_the_revert_it_applies()
    {
        using var box = new SteamBox(modFile: null);
        box.AddMod("coop", ("winhttp.dll", "new loader"), ("BepInEx/coop.dll", "new"), ("BepInEx/art/face.png", "png"));
        box.Write("winhttp.dll", "old loader");
        box.Write("BepInEx/coop.dll", "old");
        box.Write("BepInEx/art/face.png", "old png");
        box.Manager.SetEnabledIds("steam:4242", ["coop"]);

        var plan = box.Manager.Plan(box.Game);
        var problem = Assert.Single(plan.Blocking);
        Assert.Equal(ProblemKind.UnexpectedFiles, problem.Kind);
        Assert.Equal(3, problem.Files!.Count);
        Assert.StartsWith("Unexpected files in the game folder (3).", PlanReport.Brief(plan));
        var text = box.Manager.Describe(box.Game, plan);
        Assert.Single(text.Split('\n'), l => l.StartsWith("UNEXPECTED FILES IN THE GAME FOLDER (3)"));
        Assert.Contains("    BepInEx/art/face.png", text);
        Assert.Contains("Revert to the original game", text);
        Assert.Contains("coop 1.0.0", text);

        box.Manager.Revert(box.Game);
        plan = box.Manager.Plan(box.Game);      // still switched on: ready to apply
        Assert.True(plan.CanApply);
        box.Manager.Apply(plan);
        Assert.Equal("new loader", box.Read("winhttp.dll"));
    }

    [Fact]
    public void Saves_settings_and_logs_of_the_game_stay_where_they_are()
    {
        using var box = new SteamBox();
        string[] own =
        [
            "Data/Saves/7656/Slot1.es3", "Data/PlayerPrefs.es3", "slot.sav", "save.bin", "settings.ini", "game.log", "vkd3d-proton.cache.write", "logs/today.txt",
            "steam_cloud/progress/one.map",                              // in a folder that Steam makes, empty
            "Odd/Place/steam_autocloud.vdf", "Odd/Place/inside/thing.x",      // Steam Cloud keeps this folder: whatever is in it is a save
            "SNAppData/SavedGames/slot0/baked.zip",                      // in a folder that isn't Steam's
        ];
        string[] mods = ["MyMod/settings.ini", "MyMod/MyMod.log", "Mods/saves/x.sav", "Data/config/extra.cfg", "doorstop_config.ini"];
        foreach (var file in own.Concat(mods)) box.Write(file, "x");
        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(own.Order(StringComparer.OrdinalIgnoreCase), Names(scan.Kept));
        Assert.Equal(mods.Order(StringComparer.OrdinalIgnoreCase), Names(scan.Extra));
        box.Manager.Revert(box.Game);
        Assert.All(own, f => Assert.True(box.Has(f), f));
        Assert.All(mods, f => Assert.False(box.Has(f), f));
    }

    [Fact]
    public void The_managers_own_mods_go_out_first_and_stay_switched_on()
    {
        using var box = new SteamBox();
        box.Manager.SetEnabledIds("steam:4242", ["my.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        box.Write("winhttp.dll", "loader");
        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(["my.mod"], scan.Mods.Select(m => m.Id));
        Assert.Equal(["winhttp.dll"], Names(scan.Extra));
        Assert.Equal(1, box.Manager.Revert(box.Game).Moved);
        Assert.Equal(box.Original.Keys.Order(StringComparer.Ordinal), box.Snapshot().Keys);
        Assert.Equal(["my.mod"], box.Manager.EnabledIds("steam:4242"));
        Assert.Empty(box.Manager.State(box.Context).Applied);
        Assert.True(box.Manager.LookForRevert(box.Game).IsClean);
        Assert.Null(box.Manager.Revert(box.Game).Folder);      // nothing to move: no empty folder is left behind
    }

    [Fact]
    public void What_lay_under_a_mods_file_is_listed_before_and_moved_after()
    {
        using var box = new SteamBox(modFile: null);
        box.Write("Data/a.pak", "changed by another manager");      // GDIMM takes these two for the game's own
        box.Write("version.dll", "somebody's loader");
        var dir = Path.Combine(box.Box.Root, "src-over");
        Directory.CreateDirectory(Path.Combine(dir, "files", "Data"));
        File.WriteAllText(Path.Combine(dir, "mod.json"), """
            { "format": "gdimm-1", "id": "over", "name": "over", "version": "1.0.0", "game": { "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" },
              "install": [ { "op": "copy", "from": "files", "to": "{game}" } ] }
            """);
        foreach (var file in new[] { "Data/a.pak", "Data/b.pak", "version.dll", "new.dll" }) File.WriteAllText(Path.Combine(dir, "files", file), "over");
        Package.Pack(dir, Path.Combine(box.Box.Root, "over.gdimod"));
        box.Manager.Add(Path.Combine(box.Box.Root, "over.gdimod"));
        box.Manager.SetEnabledIds("steam:4242", ["over"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));

        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(["Data/a.pak"], Names(scan.Changed));
        Assert.Equal(["version.dll"], Names(scan.Extra));
        var folder = box.Manager.Revert(box.Game).Folder!;
        Assert.Equal("somebody's loader", File.ReadAllText(Path.Combine(folder, "files", "version.dll")));
        Assert.Equal("changed by another manager", box.Read("Data/a.pak"));      // what lay under the mod's file is back, and still not Steam's
        box.Manager.KeepChangedFiles(box.Game, folder);
        Assert.Equal("changed by another manager", File.ReadAllText(Path.Combine(folder, "changed game files", "Data", "a.pak")));
        Assert.Equal(box.Original.Keys.Order(StringComparer.Ordinal), box.Snapshot().Keys);
        Assert.Equal("stock b", box.Read("Data/b.pak"));
    }

    [Fact]
    public void It_is_the_way_out_when_the_managers_records_are_broken()
    {
        using var box = new SteamBox();
        box.Manager.SetEnabledIds("steam:4242", ["my.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        box.Write(".gdimm/state.json", "{ not json");
        Assert.ThrowsAny<GdimmException>(() => box.Manager.Plan(box.Game));
        Assert.Contains("can't be read", box.Manager.Describe(box.Game, null));
        box.Manager.Revert(box.Game);
        Assert.Equal(box.Original.Keys.Order(StringComparer.Ordinal), box.Snapshot().Keys);
        Assert.True(box.Manager.Plan(box.Game).CanApply);
    }

    [Fact]
    public void Without_a_complete_list_from_Steam_nothing_is_guessed_or_touched()
    {
        using var box = new SteamBox();
        box.Write("winhttp.dll", "loader");
        var before = box.Snapshot();
        var list = Path.Combine(box.Cache, "4243_1234567890123456789.manifest");
        var good = File.ReadAllBytes(list);
        void Refused(string why)
        {
            Assert.Contains(why, Assert.Throws<GdimmException>(() => box.Manager.Revert(box.Game)).Message);
            Assert.Equal(before, box.Snapshot());
        }
        for (var length = 0; length < good.Length; length += 7)      // cut short anywhere: never half a list
        {
            File.WriteAllBytes(list, good[..length]);
            Refused("Steam's list");
        }
        box.WriteManifest([("abc", 1, 0)], encrypted: true);
        Refused("encrypted");
        File.Delete(list);
        Refused("isn't on this PC");
        File.WriteAllBytes(list, good);
        box.Appmanifest(flags: "1026");
        Refused("still installing or updating");
        box.Appmanifest();
        Assert.Equal(1, box.Manager.Revert(box.Game).Moved);
    }

    [Fact]
    public void Steams_check_is_a_step_of_its_own_and_the_scan_says_whether_it_is_needed()
    {
        using var box = new SteamBox();
        box.Write("winhttp.dll", "a loader, beside the game's files");
        var scan = box.Manager.LookForRevert(box.Game);
        Assert.False(scan.NothingToMove);
        Assert.False(scan.GameFilesDiffer);
        Assert.Contains("nothing looks changed", scan.Text());

        // the first step leaves a folder that is clean, with nothing for Steam's check to do and nothing copied for it
        var moved = box.Manager.Revert(box.Game).Folder!;
        scan = box.Manager.LookForRevert(box.Game);
        Assert.True(scan.IsClean);
        Assert.Equal(moved, box.Manager.KeepChangedFiles(box.Game, moved));
        Assert.Null(box.Manager.KeepChangedFiles(box.Game));
        Assert.Equal([moved], Revert.Earlier(box.Context));

        // a patched game: nothing to move, and the first step does nothing at all. Steam's check is what it needs
        box.Write("game.exe", "patched by an installer");
        File.Delete(Path.Combine(box.Dir, "bin", "tool.exe"));
        var before = box.Snapshot();
        scan = box.Manager.LookForRevert(box.Game);
        Assert.True(scan.NothingToMove);
        Assert.True(scan.GameFilesDiffer);
        Assert.Contains("1 has another size than Steam's, 1 is missing", scan.GameFiles());
        Assert.Null(box.Manager.Revert(box.Game).Folder);
        Assert.Equal(before, box.Snapshot());
        var kept = box.Manager.KeepChangedFiles(box.Game)!;
        Assert.NotEqual(moved, kept);
        Assert.Equal("patched by an installer", File.ReadAllText(Path.Combine(kept, "changed game files", "game.exe")));
        Assert.Equal(before, box.Snapshot());      // copied, not moved: Steam replaces them
    }

    [Fact]
    public void Putting_back_never_writes_over_what_is_there_now()
    {
        using var box = new SteamBox();
        box.Write("winhttp.dll", "old");
        box.Write("old.asi", "old");
        box.Write("Data/a.pak", "changed by a mod");
        var folder = box.Manager.Revert(box.Game).Folder!;
        box.Manager.KeepChangedFiles(box.Game, folder);
        box.Write("winhttp.dll", "newer");
        box.Write("Data/a.pak", "the next version's");
        box.Appmanifest(build: "78");      // the game was updated since: the old changed file doesn't belong in it
        Assert.Equal((1, 2), box.Manager.PutBack(box.Game, folder));
        Assert.Equal("newer", box.Read("winhttp.dll"));
        Assert.Equal("the next version's", box.Read("Data/a.pak"));
        Assert.Equal("old", box.Read("old.asi"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "files", "winhttp.dll")));

        box.Manager.SetEnabledIds("steam:4242", ["my.mod"]);
        box.Manager.Apply(box.Manager.Plan(box.Game));
        Assert.Contains("All off", Assert.Throws<GdimmException>(() => box.Manager.PutBack(box.Game, folder)).Message);
        Assert.Throws<GdimmException>(() => Revert.PutBack(box.Context, box.Dir));
    }

    [Fact]
    public void Links_are_moved_themselves_and_what_they_lead_to_is_left_alone()
    {
        if (OperatingSystem.IsWindows()) return;      // making links needs special rights there
        using var box = new SteamBox();
        var outside = Path.Combine(box.Box.Root, "elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "mine");
        Directory.CreateSymbolicLink(Path.Combine(box.Dir, "linked"), outside);
        File.CreateSymbolicLink(Path.Combine(box.Dir, "file.lnk"), Path.Combine(outside, "precious.txt"));
        File.CreateSymbolicLink(Path.Combine(box.Dir, "broken.lnk"), "nowhere");
        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(["broken.lnk", "file.lnk", "linked"], Names(scan.Extra));
        var folder = box.Manager.Revert(box.Game).Folder!;
        Assert.True(box.Manager.LookForRevert(box.Game).IsClean);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "precious.txt")));
        Assert.Equal((3, 0), box.Manager.PutBack(box.Game, folder));
        Assert.Equal(outside, new DirectoryInfo(Path.Combine(box.Dir, "linked")).LinkTarget);
        Assert.Equal("nowhere", new FileInfo(Path.Combine(box.Dir, "broken.lnk")).LinkTarget);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "precious.txt")));
    }

    [Fact]
    public void Spelling_does_not_matter_but_a_second_folder_in_other_capitals_is_not_Steams()
    {
        if (OperatingSystem.IsWindows()) return;
        using var box = new SteamBox();
        File.Move(Path.Combine(box.Dir, "game.exe"), Path.Combine(box.Dir, "Game.EXE"));
        box.Write("data/a.pak", "a mod unpacked on Linux");
        var scan = box.Manager.LookForRevert(box.Game);
        Assert.Equal(["data/a.pak"], Names(scan.Extra));
        Assert.Empty(scan.Changed);
        Assert.Empty(scan.Missing);
    }

    [Fact]
    public void A_game_that_Steam_does_not_run_has_nothing_to_go_back_to()
    {
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.dll", "a")));
        Assert.False(Manager.CanRevert(sb.Game));
        Assert.Contains("isn't run by Steam", Assert.Throws<GdimmException>(() => sb.Manager.Revert(sb.Game)).Message);
    }

    [Fact]
    public void Many_files_with_the_same_trouble_are_one_problem()
    {
        using var sb = new Sandbox();
        var many = Enumerable.Range(0, 40).Select(i => $"files/f{i:00}.dll").ToArray();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files([.. many.Select(f => (f, "a"))]));
        sb.AddMod("b.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files([.. many.Select(f => (f, "b"))]));
        sb.AddMod("c.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/c.dll", "c")), """ "requires": [ "gone.mod" ] """);
        var plan = sb.PlanFor("a.mod", "b.mod", "c.mod");
        Assert.Equal([ProblemKind.Missing, ProblemKind.Conflict], plan.Blocking.Select(p => p.Kind));
        Assert.Equal(40, plan.Blocking.Last().Files!.Count);
        Assert.Equal("Something a mod needs isn't there (1) · Mods that can't be on together (40)", PlanReport.Brief(plan));
        var text = PlanReport.Problems(plan);
        Assert.True(text.IndexOf("SOMETHING A MOD NEEDS", StringComparison.Ordinal) < text.IndexOf("MODS THAT CAN'T BE ON TOGETHER", StringComparison.Ordinal));
        Assert.Single(text.Split('\n'), l => l.Contains("both install the same files"));
    }

    [Fact]
    public void The_text_for_a_friend_does_not_name_the_players_home_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal("~" + Path.DirectorySeparatorChar + "Games", PlanReport.Tidy(Path.Combine(home, "Games")));
    }
}
