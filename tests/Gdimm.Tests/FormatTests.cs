using System.IO.Compression;
using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

public class FormatTests
{
    static string Manifest(string install = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", string version = "1.0.0", string extra = "") => $$"""
        { "format": "gdimm-1", "id": "a.mod", "name": "A", "version": "{{version}}", "game": {{Sandbox.GameJson}}, {{extra}} "install": {{install}} }
        """;

    [Theory]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("2.0.0-beta1", "2.0.0", -1)]
    [InlineData("1.5.1-dev.ab12cd34", "1.5.0", 1)]
    [InlineData("1.0.0.1", "1.0.0", 1)]
    public void Versions_compare_number_by_number(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(ModVersion.Parse(a).CompareTo(ModVersion.Parse(b))));

    [Theory]
    [InlineData("")]
    [InlineData("v1.0")]
    [InlineData("1.0 final")]
    [InlineData("latest")]
    [InlineData("1..0")]
    [InlineData("1.2.3.4.5")]
    public void A_version_that_cant_be_compared_is_refused(string version) =>
        Assert.Throws<GdimmException>(() => Core.Manifest.Parse(Manifest(version: version), "mod.json"));

    [Fact]
    public void Version_ranges()
    {
        Assert.True(VersionRange.Parse(">=1.2 <2").Allows(ModVersion.Parse("1.10.3")));
        Assert.False(VersionRange.Parse(">=1.2 <2").Allows(ModVersion.Parse("2.0")));
        Assert.True(VersionRange.Parse("1.5.0").Allows(ModVersion.Parse("1.5")));
        Assert.Equal("1.3.0", ModVersion.Parse("1.2.7").Bump("minor").ToString());
    }

    [Theory]
    [InlineData("{game}/../outside.dll")]
    [InlineData("{game}/sub/../../outside.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/System32/evil.dll")]
    [InlineData("{game}/C:/evil.dll")]
    [InlineData("{home}/.bashrc")]
    [InlineData("{game}/.gdimm/state.json")]
    [InlineData("{game}/CON.txt")]
    [InlineData("{game}")]
    public void A_path_that_leaves_its_folder_is_refused(string path)
    {
        var e = Assert.Throws<GdimmException>(() => Core.Manifest.Parse(Manifest($$"""[ { "op": "remove", "file": "{{path}}" } ]"""), "mod.json"));
        Assert.Contains("install[0]", e.Message);
    }

    [Fact]
    public void Every_problem_in_a_manifest_is_reported_at_once_with_where_it_is()
    {
        var e = Assert.Throws<GdimmException>(() => Core.Manifest.Parse("""
            { "format": "gdimm-1", "id": "Bad Id", "name": "A", "game": { "name": "G" },
              "install": [ { "op": "explode" }, { "op": "patch", "file": "{game}/a.exe", "bytes": [ { "offset": 1, "old": "00", "new": "0000" } ] } ] }
            """, "mod.json"));
        Assert.Contains("version: is missing", e.Message);
        Assert.Contains("id:", e.Message);
        Assert.Contains("game.probe", e.Message);
        Assert.Contains("install[0].op", e.Message);
        Assert.Contains("install[1].bytes[0]", e.Message);
    }

    [Fact]
    public void A_newer_package_format_says_so()
    {
        var e = Assert.Throws<GdimmException>(() => Core.Manifest.Parse("""{ "format": "gdimm-2", "id": "a.mod" }""", "mod.json"));
        Assert.Contains("needs a newer GDIMM", e.Message);
    }

    [Fact]
    public void A_mod_whose_files_differ_only_in_capitals_is_not_packed()
    {
        if (!OperatingSystem.IsLinux()) return;     // only a system that tells the two names apart can make such a folder
        using var sb = new Sandbox();
        var dir = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/Data/Readme.txt", "one"), ("files/data/readme.txt", "two")));
        var e = Assert.Throws<GdimmException>(() => Package.Pack(dir, Path.Combine(sb.Root, "a.gdimod")));
        Assert.Contains("differ only in capitals", e.Message);
    }

    [Fact]
    public void Packing_the_same_folder_twice_gives_the_same_file_byte_for_byte()
    {
        using var sb = new Sandbox();
        var dir = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/b.dll", "b"), ("files/a/a.dll", "a")));
        var one = Path.Combine(sb.Root, "one.gdimod");
        var two = Path.Combine(sb.Root, "two.gdimod");
        Package.Pack(dir, one);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "files", "b.dll"), DateTime.UtcNow.AddDays(3));
        Package.Pack(dir, two);
        Assert.Equal(File.ReadAllBytes(one), File.ReadAllBytes(two));
    }

    [Fact]
    public void The_content_id_follows_what_the_mod_does_not_what_it_says_about_itself()
    {
        using var sb = new Sandbox();
        string Id(string version, string content, string description) =>
            Package.Open(sb.ModFolder("a.mod", version, """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.dll", content)), $"\"description\": \"{description}\"")).ContentId;
        var baseline = Id("1.0.0", "one", "first");
        Assert.Equal(baseline, Id("1.0.1", "one", "reworded"));      // same files and steps: the same build
        Assert.NotEqual(baseline, Id("1.0.0", "two", "first"));      // same version number, other files: another build
    }

    [Fact]
    public void A_damaged_download_is_refused_when_it_is_added()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "a.gdimod");
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.dll", new string('x', 3000)))), file);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            zip.GetEntry("files/a.dll")!.Delete();
            using var s = zip.CreateEntry("files/a.dll").Open();
            s.Write(Encoding.UTF8.GetBytes(new string('y', 3000)));      // same size, other contents
        }
        Assert.Contains("damaged", Assert.Throws<GdimmException>(() => sb.Manager.Add(file)).Message);
        Assert.Empty(sb.Manager.Library());

        File.WriteAllText(file, "this is not a zip");
        Assert.Contains("damaged or not a mod", Assert.Throws<GdimmException>(() => sb.Manager.Add(file)).Message);
    }

    [Fact]
    public void A_step_that_names_a_file_the_package_doesnt_have_is_refused()
    {
        using var sb = new Sandbox();
        var dir = sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files/missing.dll", "to": "{game}/missing.dll" } ]""");
        Assert.Contains("not in the package", Assert.Throws<GdimmException>(() => Package.Open(dir)).Message);
    }

    [Fact]
    public void A_zip_of_several_mods_adds_them_all()
    {
        using var sb = new Sandbox();
        var bundle = Path.Combine(sb.Root, "bundle.zip");
        using (var zip = ZipFile.Open(bundle, ZipArchiveMode.Create))
        {
            foreach (var id in new[] { "a.mod", "b.mod" })
            {
                var file = Path.Combine(sb.Root, id + ".gdimod");
                Package.Pack(sb.ModFolder(id, "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/" + id + ".dll", id))), file);
                zip.CreateEntryFromFile(file, "mods/" + id + ".gdimod");
            }
        }
        Assert.Equal(2, sb.Manager.Add(bundle).Count);
        Assert.Equal(["a.mod", "b.mod"], sb.Manager.ModsFor(Sandbox.Key).Select(p => p.Manifest.Id).Order());
    }

    [Fact]
    public void The_fingerprint_counts_what_every_player_needs_and_nothing_else()
    {
        var sim = new AppliedMod("sim.mod", "Sim", "1.0.0", "aaaaaaaa", Multiplayer.Everyone, new Dictionary<string, string>());
        var ui = new AppliedMod("ui.mod", "UI", "1.0.0", "bbbbbbbb", Multiplayer.Local, new Dictionary<string, string>());
        Assert.Equal(Fingerprint.Vanilla, Fingerprint.Of([]));
        Assert.Equal(Fingerprint.Vanilla, Fingerprint.Of([ui]));
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", Fingerprint.Of([sim]));
        Assert.Equal(Fingerprint.Of([sim]), Fingerprint.Of([ui, sim]));
        Assert.Equal(Fingerprint.Of([sim]), Fingerprint.Of([sim with { Version = "1.0.1", Name = "Renamed" }]));      // the same files under another label
        Assert.NotEqual(Fingerprint.Of([sim]), Fingerprint.Of([sim with { ContentId = "cccccccc" }]));
        Assert.NotEqual(Fingerprint.Of([sim]), Fingerprint.Of([sim with { Settings = new Dictionary<string, string> { ["cap"] = "2000" } }]));
    }

    [Fact]
    public void A_friends_pasted_status_is_compared_mod_by_mod()
    {
        var settings = new Dictionary<string, string> { ["cap"] = "2000", ["exclude"] = "Bert, Saruman (both)" };
        List<AppliedMod> mine =
        [
            new("coop.mod", "Co-op Campaign", "3.14.0", "11111111", Multiplayer.Everyone, new Dictionary<string, string>()),
            new("cap.mod", "Unit cap", "1.1.0", "22222222", Multiplayer.Everyone, settings),
            new("same.mod", "Same", "1.0.0", "33333333", Multiplayer.Everyone, new Dictionary<string, string>()),
            new("colours.mod", "My colours", "1.0.0", "44444444", Multiplayer.Local, new Dictionary<string, string>()),
        ];
        List<AppliedMod> theirs =
        [
            new("coop.mod", "Co-op Campaign", "3.13.0", "99999999", Multiplayer.Everyone, new Dictionary<string, string>()),
            new("cap.mod", "Unit cap", "1.1.0", "22222222", Multiplayer.Everyone, new Dictionary<string, string>()),
            new("same.mod", "Same", "1.0.0", "3333333f", Multiplayer.Everyone, new Dictionary<string, string>()),
            new("extra.mod", "Shared economy", "1.0.1", "55555555", Multiplayer.Everyone, new Dictionary<string, string>()),
        ];
        var pasted = "Jello: here's mine\n> " + Fingerprint.Report("Supreme Commander 2", theirs).Replace("\n", "\r\n> ");      // as it comes out of a chat
        var parsed = Fingerprint.ParseReport(pasted)!;
        Assert.Equal(Fingerprint.Of(theirs), parsed.Fingerprint);
        Assert.Equal(4, parsed.Mods.Count);

        var differences = Fingerprint.Compare(mine, parsed);
        Assert.Equal(4, differences.Count);
        Assert.Contains(differences, d => d.Contains("you have 3.14.0, they have 3.13.0"));
        Assert.Contains(differences, d => d.Contains("different settings") && d.Contains("cap=2000"));
        Assert.Contains(differences, d => d.Contains("same version number, but different files"));
        Assert.Contains(differences, d => d.Contains("They have Shared economy"));
        Assert.Empty(Fingerprint.Compare(mine, Fingerprint.ParseReport(Fingerprint.Report("x", mine))!));
        Assert.Equal("Bert, Saruman (both)", Fingerprint.ParseReport(Fingerprint.Report("x", mine))!.Mods.Single(m => m.Id == "cap.mod").Settings["exclude"]);
        Assert.Null(Fingerprint.ParseReport("lol what"));

        // all on one line, and a name with brackets in it
        var joined = Fingerprint.ParseReport(Fingerprint.Report("x", [mine[0] with { Name = "Rogue Nanites (Xbox 360 behaviour)" }, mine[1]]).Replace("\n", " "))!;
        Assert.Equal(["cap.mod", "coop.mod"], joined.Mods.Select(m => m.Id));
        Assert.Equal("Rogue Nanites (Xbox 360 behaviour)", joined.Mods[1].Name);
        Assert.Equal("2000", joined.Mods[0].Settings["cap"]);
    }

    [Fact]
    public void An_ini_edit_keeps_comments_spacing_line_ends_and_encoding()
    {
        var original = Encoding.Latin1.GetBytes("; settings for Jörg\r\n[Display]\r\n; the mode\r\nMode = fullscreen\r\n\r\n[Game]\r\nSolo=1\r\n");
        var edited = IniEditor.Apply(original, [("display", "mode", "windowed"), ("Game", "New", "5"), ("Log", "Level", "2"), ("", "Top", "1")]);
        Assert.Equal("; settings for Jörg\r\nTop=1\r\n[Display]\r\n; the mode\r\nMode = windowed\r\n\r\n[Game]\r\nSolo=1\r\nNew=5\r\n\r\n[Log]\r\nLevel=2\r\n", Encoding.Latin1.GetString(edited));
        Assert.Equal("[A]\nk=v\n", Encoding.UTF8.GetString(IniEditor.Apply([], [("A", "k", "v")])));
    }

    [Fact]
    public void Steam_files_are_read_and_the_same_library_reached_twice_counts_once()
    {
        using var sb = new Sandbox();
        var steam = Path.Combine(sb.Root, "steam");
        var second = Path.Combine(sb.Root, "second library");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps", "common", "My Game"));
        Directory.CreateDirectory(Path.Combine(second, "steamapps", "common", "Other Game", "bin"));
        Directory.CreateDirectory(Path.Combine(second, "steamapps", "compatdata", "222", "pfx"));
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
                // a comment
                "0" { "path" "{{steam.Replace("\\", "\\\\")}}" "apps" { "111" "5" } }
                "1" { "path" "{{second.Replace("\\", "\\\\")}}" }
            }
            """);
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_111.acf"), """ "AppState" { "appid" "111" "name" "My \"Game\"" "installdir" "My Game" "buildid" "42" } """);
        File.WriteAllText(Path.Combine(second, "steamapps", "appmanifest_222.acf"), """ "AppState" { "appid" "222" "name" "Other Game" "installdir" "Other Game" "buildid" "7" "UserConfig" { "language" "english" } } """);
        File.WriteAllText(Path.Combine(second, "steamapps", "appmanifest_333.acf"), """ "AppState" { "appid" "333" "name" "Not installed" "installdir" "Gone" } """);
        File.WriteAllText(Path.Combine(second, "steamapps", "common", "Other Game", "bin", "other.exe"), "x");
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", steam + Path.PathSeparator + steam + Path.DirectorySeparatorChar);

        var games = Steam.Games();
        Assert.Equal(2, games.Count);
        Assert.Equal("My \"Game\"", games.Single(g => g.AppId == 111).Name);
        Assert.Equal("42", games.Single(g => g.AppId == 111).BuildId);
        Assert.Equal(Path.Combine(second, "steamapps", "compatdata", "222", "pfx"), Steam.ProtonPrefix(222));

        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var game = new GameRef("steam:222", 222, "Other Game", ["bin/other.exe"], []);
        var ctx = GameContext.Locate(game, null, out _)!;
        Assert.Equal("7", ctx.BuildId);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("proton", ctx.Platform);
            Assert.EndsWith(Path.Combine("pfx", "drive_c", "users", "steamuser", "Documents"), ctx.RootDir("documents", out _));
            Assert.Null(ctx.RootDir("config", out var why));
            Assert.Contains("when", why);
        }
        Assert.Null(GameContext.Locate(new GameRef("steam:222", 222, "Other Game", ["wrong.exe"], []), null, out var whyNot));
        Assert.Contains("doesn't look like", whyNot);
    }
}

public class PluginAndUpdateTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    static string PluginFolder(Sandbox sb, string version, string dll = "pretend library")
    {
        var dir = Path.Combine(sb.Root, "plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "test.tools", "name": "Test Tools", "version": "{{version}}", "authors": ["me"],
              "game": {{Sandbox.GameJson}}, "assembly": "TestTools.dll", "type": "TestTools.Plugin" }
            """);
        File.WriteAllText(Path.Combine(dir, "TestTools.dll"), dll);
        return dir;
    }

    [Fact]
    public void A_plugin_is_packed_added_listed_with_its_game_updated_and_removed()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "tools.gdiplugin");
        var packed = PluginInfo.Pack(PluginFolder(sb, "1.0.0"), file);
        Assert.Equal("test.tools", packed.Id);
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(PluginInfo.Pack(PluginFolder(sb, "1.0.0"), Path.Combine(sb.Root, "again.gdiplugin")).Location));

        var added = sb.Manager.Add(file).Single();
        Assert.NotNull(added.Plugin);
        Assert.Null(added.ModId);
        var installed = sb.Manager.Plugins().Single();
        Assert.True(File.Exists(installed.AssemblyPath));
        Assert.Equal("pretend library", File.ReadAllText(installed.AssemblyPath));
        // a game that has only a plugin is listed, and is found once its folder is named
        var game = sb.Manager.Games().Single();
        Assert.Equal(0, game.ModCount);
        Assert.Null(game.Context);
        sb.Manager.SetChosenDir(game.Game, sb.GameDir);
        Assert.NotNull(sb.Manager.Games().Single().Context);

        var newer = Path.Combine(sb.Root, "newer.gdiplugin");
        PluginInfo.Pack(PluginFolder(sb, "1.1.0", "newer library"), newer);
        Assert.Contains("1.0.0 → 1.1.0", sb.Manager.Add(newer).Single().Message);
        Assert.Equal("newer library", File.ReadAllText(sb.Manager.Plugins().Single().AssemblyPath));
        Assert.Contains("Went back", sb.Manager.Add(file).Single().Message);      // a plugin has one version at a time: the one added last
        Assert.Equal("pretend library", File.ReadAllText(sb.Manager.Plugins().Single().AssemblyPath));

        sb.Manager.RemovePlugin("test.tools");
        Assert.Empty(sb.Manager.Plugins());
        Assert.Empty(sb.Manager.Games());
    }

    [Fact]
    public void A_zip_of_mods_and_a_plugin_is_added_in_one_go_and_the_plugin_can_be_left_out()
    {
        using var sb = new Sandbox();
        var a = Path.Combine(sb.Root, "A 1.0.0.gdimod");
        var b = Path.Combine(sb.Root, "B 1.0.0.gdimod");
        var plugin = Path.Combine(sb.Root, "Tools 1.0.0.gdiplugin");
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.dll", "a"))), a);
        Package.Pack(sb.ModFolder("b.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/b.dll", "b"))), b);
        PluginInfo.Pack(PluginFolder(sb, "1.0.0"), plugin);
        var bundle = Path.Combine(sb.Root, "everything.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(bundle, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var file in new[] { a, b, plugin }) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, "in a folder/" + Path.GetFileName(file));

        // the window asks about each plugin, also about one in a zip. Said no to it: the mods still come in
        PluginInfo? inside = null;
        var added = sb.Manager.AddAsking(bundle, plugin => { inside = plugin; return Task.FromResult(false); }, _ => Task.FromResult(false), new HashSet<string>()).ToBlockingEnumerable().ToList();
        Assert.Equal(2, added.Count);
        Assert.Empty(sb.Manager.Plugins());
        Assert.Equal(["a.mod", "b.mod"], sb.Manager.ModsFor(Sandbox.Key).Select(m => m.Manifest.Id).Order());

        // said yes
        Assert.Equal(3, sb.Manager.Add(bundle).Count);
        Assert.Equal(inside!.Id, Assert.Single(sb.Manager.Plugins()).Id);
    }

    [Fact]
    public void A_plugin_file_cant_put_its_files_outside_its_folder()
    {
        using var sb = new Sandbox();
        var file = Path.Combine(sb.Root, "evil.gdiplugin");
        PluginInfo.Pack(PluginFolder(sb, "1.0.0"), file);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            using var s = zip.CreateEntry("../../outside.dll").Open();
            s.Write("x"u8);
        }
        Assert.Throws<GdimmException>(() => sb.Manager.Add(file));
        Assert.False(File.Exists(Path.Combine(sb.Root, "outside.dll")));
        Assert.Empty(sb.Manager.Plugins());
    }

    [Fact]
    public void Documents_come_with_a_mod_and_dont_make_it_another_build()
    {
        using var sb = new Sandbox();
        const string extra = """ "docs": [ { "title": "Read me", "file": "docs/README.md" }, "docs/CHANGES.md" ] """;
        var files = Sandbox.Files(("files/a.dll", "a"), ("docs/README.md", "# Hello\n\nText."), ("docs/CHANGES.md", "# Changes"));
        var package = sb.AddMod("a.mod", "1.0.0", CopyAll, files, extra);
        Assert.Equal(["Read me", "CHANGES"], package.Manifest.Docs.Select(d => d.Title));
        Assert.StartsWith("# Hello", package.ReadText("docs/README.md"));
        Assert.Equal(1, package.InstalledFiles);
        sb.Apply("a.mod");
        Assert.False(Directory.Exists(sb.PathOf("docs")), "documents are for reading in the manager; they don't go into the game");

        var reworded = Package.Open(sb.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a"), ("docs/README.md", "# Hello again"), ("docs/CHANGES.md", "# Changes")), extra));
        Assert.Equal(package.ContentId, reworded.ContentId);
        Assert.Contains("not in the package", Assert.Throws<GdimmException>(() => Package.Open(sb.ModFolder("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "a")), extra))).Message);
    }

    [Fact]
    public async Task A_feed_announces_newer_versions_and_the_download_is_checked_against_it()
    {
        using var sb = new Sandbox();
        var shared = Path.Combine(sb.Root, "shared folder");
        Directory.CreateDirectory(shared);
        var feed = Path.Combine(shared, "feed.json");
        var extra = $"\"updates\": \"{new Uri(feed)}\"";
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a.dll", "one")), extra);
        sb.AddMod("quiet.mod", "1.0.0", CopyAll, Sandbox.Files(("files/q.dll", "q")));      // names no feed: never asked about

        // the maker releases 1.1.0 and 1.2.0, and a test build that must not be announced
        foreach (var (version, content) in new[] { ("1.1.0", "two"), ("1.2.0", "three"), ("1.3.0-dev.abcd1234", "four") })
            Package.Pack(sb.ModFolder("a.mod", version, CopyAll, Sandbox.Files(("files/a.dll", content)), extra), Path.Combine(shared, $"A {version}.gdimod"));
        Assert.Equal(1, Updates.WriteFeed(shared, null, null).Count);

        var (found, problems) = await Updates.Check(sb.Manager.NewestOfEach(), sb.Manager.Plugins());
        Assert.Empty(problems);
        var item = Assert.Single(found);
        Assert.Equal(("a.mod", "1.2.0", "1.0.0"), (item.Id, item.Version.ToString(), item.Current.ToString()));

        var file = await Updates.Download(item, sb.Manager.DownloadsDir);
        Assert.Contains("1.0.0 → 1.2.0", sb.Manager.Add(file).Single().Message);
        Assert.Empty((await Updates.Check(sb.Manager.NewestOfEach(), sb.Manager.Plugins())).Found);

        // a file that isn't the one the feed describes is refused and not kept
        var damaged = item with { Sha256 = new string('0', 64) };
        Assert.Contains("damaged", (await Assert.ThrowsAsync<GdimmException>(() => Updates.Download(damaged, sb.Manager.DownloadsDir))).Message);
        Assert.Empty(Directory.GetFiles(sb.Manager.DownloadsDir, "*.part"));

        // a feed that can't be reached is reported, and isn't the end of the check
        File.Delete(feed);
        Assert.Single((await Updates.Check(sb.Manager.NewestOfEach(), sb.Manager.Plugins())).Problems);
    }
}
