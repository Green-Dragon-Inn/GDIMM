using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Ordinary zips that become mods. All of the archives are made here.</summary>
public sealed class ImportTests : IDisposable
{
    const string Loader = "testgame.loader";
    const string Rules = """
        "imports": [ { "kind": "bepinex", "community": "test-game", "when_has": ["**/*.dll"], "stands_for": ["BepInEx-BepInExPack*"],
          "rules": [
            { "from": ["BepInEx/plugins/**", "plugins/**"], "to": "{game}/BepInEx/plugins/{name}" },
            { "from": ["BepInEx/patchers/**", "patchers/**"], "to": "{game}/BepInEx/patchers/{name}/" },
            { "from": ["BepInEx/config/**", "config/**"], "to": "{game}/BepInEx/config", "mode": "config" },
            { "from": "**/*", "to": "{game}/BepInEx/plugins/{name}" } ],
          "ignore": ["manifest.json", "icon.png", "README.md", "CHANGELOG.md"] } ]
        """;
    static readonly byte[] Dll = [.. "MZ"u8, .. new byte[200]];
    readonly Sandbox _sb = new();
    int _counter;

    public void Dispose()
    {
        (ForeignZip.LargestUnpacked, ForeignZip.SmallEnough) = (20L << 30, 256L << 20);
        _sb.Dispose();
    }

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    string Zip(string name, params (string Path, byte[] Data)[] files) => Zip(name, null, files);

    string Zip(string name, Action<ZipArchiveEntry>? each, params (string Path, byte[] Data)[] files)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_sb.Root, "zips", (_counter++).ToString())).FullName, name);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, data) in files)
        {
            var entry = zip.CreateEntry(path);
            each?.Invoke(entry);
            using var stream = entry.Open();
            stream.Write(data);
        }
        return file;
    }

    static byte[] Described(string name, string version, params string[] needs) => Bytes(new JsonObject
    {
        ["name"] = name, ["version_number"] = version, ["website_url"] = "", ["description"] = "What it does.", ["dependencies"] = new JsonArray([.. needs.Select(n => (JsonNode)n)]),
    }.ToJsonString());

    string FromThunderstore(string version = "1.2.3", params string[] needs) => Zip($"Team-Cool_Mod-{version}.zip",
        ("manifest.json", Described("Cool_Mod", version, needs.Length > 0 ? needs : ["BepInEx-BepInExPack-5.4.2100"])), ("icon.png", Bytes("png")), ("README.md", Bytes("# hello")),
        ("plugins/Cool.dll", Dll), ("plugins/art/a.png", Bytes("a")), ("config/cool.cfg", Bytes("x=1")));

    void AddLoader(Sandbox? sb = null, string id = Loader, string rules = Rules, string file = "core.dll") =>
        (sb ?? _sb).AddMod(id, "5.4.0", $$"""[ { "op": "copy", "from": "files", "to": "{game}/BepInEx/core" } ]""", new() { ["files/" + file] = Dll }, rules);

    Import Look(string zip, ImportChoices? choices = null, Sandbox? sb = null) => new((sb ?? _sb).Manager, (sb ?? _sb).Game, ForeignZip.Open(zip), choices ?? new());

    AddResult AddIt(Import import, Sandbox? sb = null) => Assert.Single((sb ?? _sb).Manager.Add(import.Make(Directory.CreateDirectory(Path.Combine(_sb.Root, "made", (_counter++).ToString())).FullName)));

    static string[] Targets(Import import) => [.. import.Files.Select(f => f.To.ToString())];
    static string Said(Import import) => string.Join("\n", import.Lines.Select(l => l.Text));
    string Refused(string zip) => Assert.Throws<GdimmException>(() => ForeignZip.Open(zip)).Message;

    // ---- the rules

    [Theory]
    [InlineData("*.dll", "a.dll", "a.dll")]
    [InlineData("*.dll", "x/a.dll", null)]
    [InlineData("**/*.dll", "a.dll", "a.dll")]
    [InlineData("**/*.dll", "x/y/A.DLL", "A.DLL")]
    [InlineData("plugins/**", "Plugins/x/a.dll", "x/a.dll")]
    [InlineData("plugins/**", "my/plugins/a.dll", null)]
    [InlineData("**/plugins/**", "my/plugins/a/plugins/b", "a/plugins/b")]
    [InlineData("**/*", "x/y/z.txt", "z.txt")]
    [InlineData("**", "x/y/z.txt", "x/y/z.txt")]
    [InlineData("a.b", "aXb", null)]
    public void APatternSaysWhichFilesAndWhatIsKeptOfTheirPaths(string pattern, string path, string? rest) => Assert.Equal(rest, ImportPattern.Match(pattern, path));

    [Fact]
    public void APatternTakesNoTimeWhateverItIs()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(ImportPattern.Match(string.Concat(Enumerable.Repeat("*a", 60)), new string('a', 5000) + "b"));
        Assert.True(clock.ElapsedMilliseconds < 3000);
    }

    [Theory]
    [InlineData("""{ "kind": "x", "rules": [] }""", "rules")]
    [InlineData("""{ "kind": "mirror", "rules": [ { "from": "**", "to": "{game}" } ] }""", "kind")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "a/**/b", "to": "{game}" } ] }""", "only as its first")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "../**", "to": "{game}" } ] }""", "path inside the zip")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "**", "to": "{game}/../x" } ] }""", "not allowed")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "**", "to": "{game}/{version}" } ] }""", "only {name}")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "**", "to": "{config}/autostart" } ] }""", "off limits")]
    [InlineData("""{ "kind": "x", "rules": [ { "from": "**", "to": "{game}", "when": 1 } ] }""", "'when'")]
    [InlineData("""{ "kind": "x", "rule": [], "rules": [ { "from": "**", "to": "{game}" } ] }""", "'rule'")]
    public void TheMakerOfALoaderIsToldWhatIsWrongWithItsRules(string block, string says)
    {
        var json = $$"""{ "format": "gdimm-1", "id": "a.b", "name": "A", "version": "1", "game": {{Sandbox.GameJson}}, "install": [], "imports": [ {{block}} ] }""";
        Assert.Contains(says, Assert.Throws<GdimmException>(() => Manifest.Parse(json, "mod.json", making: true)).Message);
        // a finished loader stays usable, and rules that this manager can't follow whole are not followed at all
        if (!says.StartsWith('\'')) Assert.Empty(Manifest.Parse(json, "mod.json").Imports);
    }

    // ---- where it goes

    [Fact]
    public void AZipForALoaderIsLaidOutAsTheLoaderModSays()
    {
        AddLoader();
        var import = Look(FromThunderstore());
        Assert.Null(import.Problem);
        Assert.Equal(["{game}/BepInEx/config/cool.cfg", "{game}/BepInEx/plugins/team-cool_mod/Cool.dll", "{game}/BepInEx/plugins/team-cool_mod/art/a.png"], Targets(import));
        Assert.Equal(("imported.testgame.team-cool_mod", "Cool Mod", "1.2.3"), (import.Id, import.Name, import.Version!.ToString()));
        Assert.Equal(["Cool.dll"], import.Programs);
        Assert.Contains("README.md", Said(import));
        Assert.Contains("program code that will run with the game: Cool.dll", Said(import));

        AddIt(import);
        Assert.Equal(["game.exe"], _sb.Snapshot().Keys);
        var before = _sb.Snapshot();
        _sb.Apply(Loader, import.Id);
        Assert.Equal("x=1", _sb.Read("BepInEx/config/cool.cfg"));
        Assert.True(_sb.Exists("BepInEx/plugins/team-cool_mod/Cool.dll"));
        _sb.Apply();
        Assert.Equal(before, _sb.Snapshot());

        var manifest = _sb.Manager.ModsFor(Sandbox.Key).First(p => p.Manifest.Id == import.Id).Manifest;
        Assert.Equal([Loader], manifest.Requires.Select(r => r.Id));
        Assert.Equal(["Team"], manifest.Authors);
        Assert.Null(manifest.MinManager);
        Assert.StartsWith($"bepinex@{Loader} ", manifest.Json["imported"]!["rule"]!.ToString());
    }

    [Fact]
    public void AnOuterFolderAndLooseFilesAreUnderstood()
    {
        AddLoader();
        Assert.Equal(["{game}/BepInEx/patchers/mod/P.dll", "{game}/BepInEx/plugins/mod/M.dll"],
            Targets(Look(Zip("Mod-1.0.zip", ("Mod 1.0/BepInEx/plugins/M.dll", Dll), ("Mod 1.0/patchers/P.dll", Dll), ("Mod 1.0/README.md", Bytes("x"))))));
        Assert.Equal(["{game}/BepInEx/plugins/mod/M.dll"], Targets(Look(Zip("Mod-1.0.zip", ("plugins/M.dll", Dll)))));
        // flattened, as Thunderstore's own managers do it
        Assert.Equal(["{game}/BepInEx/plugins/mod/M.dll", "{game}/BepInEx/plugins/mod/t.json"], Targets(Look(Zip("Mod-1.0.zip", ("files/M.dll", Dll), ("files/x/t.json", Bytes("{}"))))));
        // two files that would become one are a problem, unless they are the same
        Assert.Contains("both would become", Look(Zip("Mod-1.0.zip", ("a/M.dll", Dll), ("b/M.dll", [.. Dll, 1]))).Problem);
        Assert.Null(Look(Zip("Mod-1.0.zip", ("a/M.dll", Dll), ("b/M.dll", Dll))).Problem);
    }

    [Fact]
    public void AZipLikeTheGamesFolderGoesOntoIt()
    {
        _sb.AddMod("testgame.any", "1", "[]");
        _sb.Write("Data/a.txt", "the game's");
        var import = Look(Zip("Skies-123-1-4-1699999999.zip", ("Skies v1.4/readme.txt", Bytes("hi")), ("Skies v1.4/data/a.txt", Bytes("mine")), ("Skies v1.4/data/b/c.txt", Bytes("new"))));
        Assert.Equal(Import.Mirror, import.Way!.Id);
        Assert.Equal(("Skies", "1.4"), (import.Name, import.Version!.ToString()));
        Assert.Equal(["{game}/data/a.txt", "{game}/data/b/c.txt"], Targets(import));
        Assert.Contains("Takes the place of 1 file", Said(import));
        Assert.Contains("No programs or scripts of a known kind were found", Said(import));
        AddIt(import);
        _sb.Apply(import.Id);
        Assert.Equal("mine", _sb.Read("Data/a.txt"));
        _sb.Apply();
        Assert.Equal("the game's", _sb.Read("Data/a.txt"));
    }

    [Fact]
    public void WhatNothingSaysIsAsked()
    {
        _sb.AddMod("testgame.any", "1", "[]");
        _sb.Write("Data/a.txt", "x");
        var zip = Zip("Trees.zip", ("Trees/oak.mesh", Bytes("x")), ("Trees/deep/a.png", Bytes("y")));
        var import = Look(zip);
        Assert.Null(import.Way);
        Assert.Empty(import.Ways);
        Assert.Contains("{game}/Data", import.ToChoose().InGame);
        Assert.Throws<GdimmException>(() => import.Make(_sb.Root));

        var chosen = new ImportChoices { Way = "{game}/Mods" };
        Assert.Contains("which version", Look(zip, chosen).Problem);
        Assert.Contains("is not a version", Look(zip, chosen with { Version = "new" }).Problem);
        Assert.Equal(["{game}/Mods/Trees/deep/a.png", "{game}/Mods/Trees/oak.mesh"], Targets(Look(zip, chosen with { Version = "1" })));
        var without = Look(zip, chosen with { Version = "1", WithoutOuter = true });
        Assert.Equal(["{game}/Mods/deep/a.png", "{game}/Mods/oak.mesh"], Targets(without));
        AddIt(without);
        // the next version goes where the first went, and it is said
        var next = Look(zip, new ImportChoices { Version = "2" });
        Assert.Equal(Targets(without), Targets(next));
        Assert.Contains("as the version you have did", Said(next));
        foreach (var bad in new[] { "{game}/../x", "{nowhere}/x", "nonsense", "bepinex" }) Assert.Throws<GdimmException>(() => Look(zip, chosen with { Way = bad }));
    }

    [Fact]
    public void TwoLoadersAreAQuestionUnlessTheZipNamesOne()
    {
        AddLoader();
        AddLoader(id: "testgame.other", rules: Rules.Replace("\"bepinex\"", "\"melon\"").Replace("BepInEx-BepInExPack*", "Lava-Melon"), file: "other.dll");
        var zip = Zip("Mod-1.0.zip", ("plugins/M.dll", Dll));
        Assert.Null(Look(zip).Way);
        Assert.Equal(2, Look(zip).Ways.Count);
        Assert.Equal("melon@testgame.other", Look(zip, new ImportChoices { Way = "melon" }).Way!.Id);
        Assert.Equal("bepinex@" + Loader, Look(FromThunderstore()).Way!.Id);
    }

    // ---- who it is

    [Theory]
    [InlineData("Mass Farming-11-1-9-1699999999.zip", "Mass Farming", "1.9")]
    [InlineData("Foo-Bar-1.2.3.zip", "Foo-Bar", "1.2.3")]
    [InlineData("Foo_v2 (1).zip", "Foo", "2")]
    [InlineData("My_Mod_1.0.zip", "My Mod", "1.0")]
    [InlineData("Map-2.zip", "Map-2", null)]
    [InlineData("Catch 22.zip", "Catch 22", null)]
    public void AFilesNameIsReadWithCare(string file, string name, string? version) => Assert.Equal((name, version), ForeignZip.ReadName(file));

    [Fact]
    public void AnImportsIdIsOfItsOwnKind()
    {
        Assert.Equal("imported.testgame.a-b_c", Import.IdFor("testgame", Import.Slug("A b_C!")));
        foreach (var name in new[] { new string('x', 200), "漢字", "..", "" }) Assert.Matches(Manifest.IdPattern, Import.IdFor(new string('g', 64), Import.Slug(name)));
        Assert.NotEqual(Import.Slug("漢字"), Import.Slug("かな"));
        Assert.NotEqual(Import.IdFor("g", new string('x', 200)), Import.IdFor("g", new string('x', 201)));
        // no maker's mod gets one
        var folder = _sb.ModFolder("imported.testgame.fake", "1.0", "[]");
        Assert.Contains("imported.", Assert.Throws<GdimmException>(() => Package.Pack(folder, Path.Combine(_sb.Root, "x.gdimod"))).Message);
        AddLoader();
        Assert.Throws<GdimmException>(() => Look(FromThunderstore(), new ImportChoices { Id = "testgame.loader" }));
        Assert.Equal("imported.testgame.mine", Look(FromThunderstore(), new ImportChoices { Id = "mine" }).Id);
    }

    [Fact]
    public void WhatItNeedsIsTheSameForEverybodyWhoImportsIt()
    {
        AddLoader();
        var zip = FromThunderstore("1.2.3", "BepInEx-BepInExPack-5.4.2100", "Other-Lib-2.0.0", "what is this");
        var import = Look(zip);
        Assert.Equal(["imported.testgame.other-lib", Loader], import.Needs.Select(n => n.Id));
        Assert.Contains("Needs Other-Lib 2.0.0 or newer, which isn't in your list", Said(import));
        Assert.Contains("what is this", Said(import));
        var build = Package.Open(import.Make(_sb.Root)).ContentId;
        AddIt(Look(Zip("Other-Lib-2.1.0.zip", ("manifest.json", Described("Lib", "2.1.0")), ("Lib.dll", Dll))));
        import = Look(zip);
        Assert.Contains("Needs Lib 2.0.0 or newer, which you have", Said(import));
        Assert.Equal(build, Package.Open(import.Make(_sb.Root)).ContentId);
        Assert.Equal([Loader], Look(zip, new ImportChoices { WithoutNeeds = true }).Needs.Select(n => n.Id));
    }

    [Fact]
    public void ANewerImportIsAnUpdateAndSaysWhatIsNewInKind()
    {
        AddLoader();
        (string, byte[]) About(string version) => ("manifest.json", Described("Cool", version, "BepInEx-BepInExPack-5.4.2100"));
        AddIt(Look(Zip("Team-Cool-1.5.0.zip", About("1.5.0"), ("a.json", Bytes("{}"))), new ImportChoices { Way = "{game}/BepInEx/plugins" }));
        var import = Look(Zip("Team-Cool-1.6.0.zip", About("1.6.0"), ("a.json", Bytes("{}")), ("New.dll", Dll)));
        Assert.Contains("New: 1.5.0 had no program code, and this has.", Said(import));
        Assert.StartsWith("Updated Cool: 1.5.0 → 1.6.0.", AddIt(import).Message);      // and nobody is asked whether it is somebody else's
        // a zip that doesn't say whose it is, in two versions under two names of files
        AddIt(Look(Zip("Free-1.0.zip", ("plugins/F.dll", Dll))));
        Assert.StartsWith("Updated Free: 1.0 → 1.1.", AddIt(Look(Zip("Free-1.1.zip", ("plugins/F.dll", Dll)))).Message);
    }

    [Fact]
    public void FriendsWhoImportTheSameZipGetTheSameBuild()
    {
        AddLoader();
        var zip = FromThunderstore();
        var mine = File.ReadAllBytes(Look(zip).Make(Directory.CreateDirectory(Path.Combine(_sb.Root, "one")).FullName));
        var import = Look(zip);
        AddIt(import);
        _sb.Apply(Loader, import.Id);
        var (code, report) = (Fingerprint.OfAll(_sb.State.Applied), _sb.Manager.Report(_sb.Game));
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        using var friend = new Sandbox();
        AddLoader(friend);
        File.SetLastWriteTime(zip, DateTime.Now.AddDays(-3));
        var theirs = Look(zip, sb: friend).Make(Directory.CreateDirectory(Path.Combine(friend.Root, "two")).FullName);
        Assert.Equal(mine, File.ReadAllBytes(theirs));
        friend.Manager.Add(theirs);
        friend.Apply(Loader, import.Id);
        Assert.Equal(code, Fingerprint.OfAll(friend.State.Applied));

        // imported in another way it is another build, and that is what is said
        friend.Manager.Add(Look(zip, new ImportChoices { Way = "{game}/Mods" }, friend).Make(friend.Root));
        friend.Apply(Loader, import.Id);
        Assert.Contains("imported it differently", Assert.Single(Fingerprint.Compare(friend.State.Applied, Fingerprint.ParseReport(report)!)));
    }

    [Fact]
    public void OnlyTheGamesFolderTakesPrograms()
    {
        _sb.AddMod("testgame.any", "1", "[]");
        var import = Look(Zip("X-1.0.zip", ("a.dll", Dll), ("b.sh", Bytes("echo")), ("Microsoft/Windows/Start Menu/x.txt", Bytes("x")), (".hidden", Bytes("x")), ("ok.txt", Bytes("x"))), new ImportChoices { Way = "{appdata}" });
        Assert.Equal(["{appdata}/ok.txt"], Targets(import));
        Assert.Contains(import.Left, l => l.Path == "a.dll" && l.Why.Contains("only into the game's folder"));
        Assert.Contains(import.Left, l => l.Path == "b.sh");
        Assert.Contains(import.Left, l => l.Path.EndsWith("x.txt") && l.Why.Contains("off limits"));
        Assert.Contains(import.Left, l => l.Path == ".hidden");
        Assert.Contains("Nothing of it", Look(Zip("X-1.0.zip", ("a.dll", Dll)), new ImportChoices { Way = "{appdata}" }).Problem);
        // a link in the game's folder that leads out of it
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateSymbolicLink(_sb.PathOf("out"), Path.Combine(_sb.Root, "home"));
        Assert.Contains("off limits", Look(Zip("X-1.0.zip", ("a.txt", Dll)), new ImportChoices { Way = "{game}/out" }).Problem);
    }

    // ---- zips that are made to do harm

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("..\\..\\evil.txt")]
    [InlineData("/etc/evil")]
    [InlineData("\\\\server\\evil")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:\\evil.txt")]
    [InlineData("a\0b.txt")]
    [InlineData("a\nb.txt")]
    [InlineData("a\u001b[2Jb.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("x/NUL.txt")]
    [InlineData("trailing. ")]
    [InlineData(".gdimm/state.json")]
    [InlineData("../")]
    public void ANameThatLeadsElsewhereIsRefused(string name)
    {
        var said = Refused(Zip("Bad-1.0.zip", ("good.txt", Bytes("x")), (name, Bytes(name == "../" ? "" : "x"))));
        Assert.Contains("can't be imported", said);
        Assert.DoesNotContain(said, char.IsControl);
    }

    [Fact]
    public void FilesThatCantBothBeThereAreRefused()
    {
        Assert.Contains("only in capitals", Refused(Zip("Bad-1.0.zip", ("a/B.txt", Bytes("x")), ("A/b.txt", Bytes("y")))));
        Assert.Contains("two files called", Refused(Zip("Bad-1.0.zip", ("a.txt", Bytes("x")), ("a.txt", Bytes("y")))));
        Assert.Contains("two files called", Refused(Zip("Bad-1.0.zip", ("a/b.txt", Bytes("x")), ("a\\b.txt", Bytes("y")))));
        Assert.Contains("a file and a folder", Refused(Zip("Bad-1.0.zip", ("a", Bytes("x")), ("A/b.txt", Bytes("y")))));
        Assert.Contains("no files", Refused(Zip("Bad-1.0.zip", ("a/", []))));
    }

    [Fact]
    public void LinksDevicesAndLockedFilesAreRefused()
    {
        foreach (var type in new[] { 0xA000, 0x6000, 0x1000, 0x4000 })
            Assert.Contains("can't be imported", Refused(Zip("Bad-1.0.zip", e => e.ExternalAttributes = (type | 0x1FF) << 16, ("plugins/x", Bytes("/etc/passwd")))));
        Assert.Contains("a link to", Refused(Zip("Bad-1.0.zip", e => e.ExternalAttributes = 0x400, ("plugins/x", Bytes("x")))));
        ForeignZip.Open(Zip("Good-1.0.zip", e => e.ExternalAttributes = 0x81ED << 16, ("plugins/x", Bytes("x"))));
        var locked = Zip("Bad-1.0.zip", ("a.txt", Bytes("x")));
        Change(locked, (local, central) => { local[6] |= 1; central[8] |= 1; });
        Assert.Contains("password", Refused(locked));
    }

    /// <summary>Changes the headers of a zip with one file.</summary>
    static void Change(string file, ChangeHeaders change)
    {
        var data = File.ReadAllBytes(file);
        change(data, data.AsSpan(data.AsSpan().IndexOf("PK\u0001\u0002"u8)));
        File.WriteAllBytes(file, data);
    }

    delegate void ChangeHeaders(Span<byte> local, Span<byte> central);

    [Fact]
    public void AZipThatGrowsOrLiesIsRefused()
    {
        _sb.AddMod("testgame.any", "1", "[]");
        ForeignZip.SmallEnough = 1 << 20;
        var bomb = Zip("Bad-1.0.zip", ("a.bin", new byte[8 << 20]));
        Assert.Contains("fill a disk", Refused(bomb));
        Assert.Single(ForeignZip.Open(bomb, large: true).Items);
        ForeignZip.LargestUnpacked = 1000;
        Assert.Contains("at most", Refused(Zip("Bad-1.0.zip", ("a.bin", System.Security.Cryptography.RandomNumberGenerator.GetBytes(2000)))));
        ForeignZip.LargestUnpacked = 20L << 30;

        string Making(ChangeHeaders change)
        {
            var file = Zip("Bad-1.0.zip", ("a.bin", Bytes(new string('x', 5000) + "end")));
            Change(file, change);
            return Assert.Throws<GdimmException>(() => Look(file, new ImportChoices { Way = "{game}/Mods" }).Make(Directory.CreateDirectory(Path.Combine(_sb.Root, "lie")).FullName)).Message;
        }
        // it says that it is smaller than it is, larger, or something else
        foreach (var size in new uint[] { 10, 9000 }) Assert.Contains("damaged", Making((_, central) => BinaryPrimitives.WriteUInt32LittleEndian(central[24..], size)));
        Assert.Contains("damaged", Making((_, central) => central[16] ^= 1));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_sb.Root, "lie")));
    }

    [Fact]
    public void AZipThatChangedSinceItWasShownIsNotUsed()
    {
        _sb.AddMod("testgame.any", "1", "[]");
        var file = Zip("X-1.0.zip", ("a.txt", Bytes("x")));
        var import = Look(file, new ImportChoices { Way = "{game}/Mods" });
        File.Copy(Zip("X-1.0.zip", ("a.txt", Dll)), file, overwrite: true);
        Assert.Contains("was changed", Assert.Throws<GdimmException>(() => import.Make(_sb.Root)).Message);
    }

    [Fact]
    public void OtherArchivesAreNamedForWhatTheyAre()
    {
        string Raw(string name, byte[] data)
        {
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_sb.Root, "raw")).FullName, name);
            File.WriteAllBytes(file, data);
            return file;
        }
        Assert.Contains(".7z file", Refused(Raw("a.7z", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4])));
        Assert.Contains(".rar file", Refused(Raw("really.zip", Bytes("Rar!\u001a\u0007"))));
        Assert.Contains("damaged", Refused(Raw("broken.zip", Bytes("PK, but no zip at all"))));
        Assert.Contains("damaged", Refused(Raw("empty.zip", [])));
        Assert.True(ForeignZip.Is(Path.Combine(_sb.Root, "raw", "a.7z")));
        // a mod of ours in a zip is added as before
        var made = Path.Combine(_sb.Root, "A.gdimod");
        Package.Pack(_sb.ModFolder("testgame.a", "1", "[]"), made);
        Assert.False(ForeignZip.Is(Zip("Both.zip", ("x/A.gdimod", File.ReadAllBytes(made)))));
        Assert.False(ForeignZip.Is(made));
    }

    // ---- Thunderstore, played by a server on this PC

    [Theory]
    [InlineData("https://thunderstore.io/c/valheim/p/Team/Mod/", "Team/Mod/")]
    [InlineData("https://thunderstore.io/c/valheim/p/Team/Mod/versions/", "Team/Mod/")]
    [InlineData("https://valheim.thunderstore.io/package/Team/Mod/", "Team/Mod/")]
    [InlineData("https://thunderstore.io/package/download/Team/Mod/1.2.3/", "Team/Mod/1.2.3")]
    [InlineData("https://thunderstore.io/package/Team/Mod/1.2.3/", "Team/Mod/1.2.3")]
    [InlineData("https://thunderstore.io/package/Team/Mo%2Fd/", null)]
    [InlineData("https://thunderstore.io/c/valheim/", null)]
    [InlineData("https://thunderstore.io.evil.example/package/Team/Mod/", null)]
    [InlineData("https://eviltunderstore.io/package/Team/Mod/", null)]
    [InlineData("http://thunderstore.io/package/Team/Mod/", null)]
    public void APackagesAddressIsRecognised(string address, string? package) =>
        Assert.Equal(package, FromAddress.OnThunderstore(new Uri(address)) is { } p ? $"{p.Team}/{p.Name}/{p.Version}" : null);

    [Fact]
    public async Task APackageIsFoundByItsPageAndItsUpdatesToo()
    {
        AddLoader();
        var version = "1.2.3";
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var web = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add(web + "/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext request;
                try { request = await server.GetContextAsync(); }
                catch (Exception) { return; }
                var path = request.Request.Url!.AbsolutePath;
                if (path == "/api/experimental/package/team/cool_mod/" || path == "/api/experimental/package/Team/Cool_Mod/")
                    request.Response.OutputStream.Write(Bytes($$"""{ "namespace": "Team", "name": "Cool_Mod", "latest": { "version_number": "{{version}}", "download_url": "https://elsewhere.example/x" }, "community_listings": [ { "community": "test-game" } ] }"""));
                else if (path == $"/package/download/Team/Cool_Mod/{version}/") request.Response.Redirect("/cdn/file.zip");
                else if (path == "/cdn/file.zip") request.Response.OutputStream.Write(File.ReadAllBytes(FromThunderstore(version)));
                else request.Response.StatusCode = 404;
                request.Response.Close();
            }
        });
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", web);
        try
        {
            var found = await FromAddress.Look("https://thunderstore.io/c/test-game/p/team/cool_mod/", thunderstore: true);
            using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
            // whoever only takes mods of ours is told, and nothing is kept
            Assert.Contains("import it", Assert.Single((await FromAddress.Get(found.Files, place)).Problems));
            var item = Assert.Single((await FromAddress.Get(found.Files, place, imports: true)).Here);
            Assert.Equal(("import", "Team-Cool_Mod-1.2.3.zip"), (item.Kind, item.Name));
            _ = _sb.Game;
            Assert.Equal(Sandbox.Key, Import.GameFor(_sb.Manager, item.Package!)!.Game.Key);
            var import = new Import(_sb.Manager, _sb.Game, ForeignZip.Open(item.File!, item.Name), new ImportChoices { From = item.Package });
            Assert.Null(_sb.Manager.RememberSource(AddIt(import), found.Again));

            async Task<List<Available>> Newer() => (await Updates.Check(_sb.Manager.NewestOfEach(), [], _sb.Manager.SourceOf, _sb.Manager.AsksThunderstore)).Found;
            version = "1.3.0";
            Assert.Empty(await Newer());      // it isn't asked unless that was switched on
            _sb.Manager.SetOption("thunderstore", "true");
            version = "1.2.3";
            Assert.Empty(await Newer());
            version = "1.3.0";
            var update = Assert.Single(await Newer());
            Assert.Equal((import.Id, "1.3.0", "https://thunderstore.io/package/Team/Cool_Mod/"), (update.Id, update.Version.ToString(), update.ImportFrom));
            // it is looked at again, and never fetched and added by itself
            await Assert.ThrowsAsync<GdimmException>(() => Updates.Download(update, _sb.Manager.DownloadsDir));
            Assert.Contains("no package", (await Assert.ThrowsAsync<GdimmException>(() => FromAddress.Look("https://thunderstore.io/package/Team/Nothing/", thunderstore: true))).Message);
        }
        finally { Environment.SetEnvironmentVariable("GDIMM_RELEASES", null); }
    }
}
