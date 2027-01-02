using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Mods and plugins from a pasted address, against a server on this PC that also plays GitHub.</summary>
public sealed class FromAddressTests : IDisposable
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string Repo = "https://github.com/some-team/some-mods";
    const string LatestFeed = "/some-team/some-mods/releases/latest/download/feed.json", Latest = "/repos/some-team/some-mods/releases/latest";
    readonly Sandbox _sb = new();
    readonly HttpListener _server = new();
    readonly string _address;
    readonly Dictionary<string, byte[]> _files = [];
    readonly Dictionary<string, string> _elsewhere = [];
    readonly List<(string Path, string Headers)> _asked = [];
    int _counter;

    public FromAddressTests()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _server.Prefixes.Add(_address + "/");
        _server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext request;
                try { request = await _server.GetContextAsync(); }
                catch (Exception) { return; }      // the test is over
                try
                {
                    var path = request.Request.Url!.PathAndQuery;
                    lock (_asked) _asked.Add((path, string.Join("\n", request.Request.Headers.AllKeys.Select(k => $"{k}: {request.Request.Headers[k]}"))));
                    request.Response.Headers.Add("Set-Cookie", "who=you; Path=/");
                    if (_elsewhere.TryGetValue(path, out var next)) request.Response.Redirect(next);
                    else if (_files.TryGetValue(path, out var body)) request.Response.OutputStream.Write(body);
                    else request.Response.StatusCode = 404;
                    request.Response.Close();
                }
                catch (Exception) { }      // whoever asked has hung up
            }
        });
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", _address);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", null);
        (FromAddress.LargestFile, FromAddress.LargestTogether) = (4L << 30, 8L << 30);
        _server.Close();
        _sb.Dispose();
    }

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    string OutFile(string extension) => Path.Combine(Directory.CreateDirectory(Path.Combine(_sb.Root, "out")).FullName, $"made-{_counter++}{extension}");

    byte[] Mod(string id, string version, string extra = "")
    {
        var file = OutFile(".gdimod");
        Package.Pack(_sb.ModFolder(id, version, CopyAll, Sandbox.Files(("files/" + id + ".dll", id + version)), extra), file);
        return File.ReadAllBytes(file);
    }

    byte[] Plugin(string version, string id = "test.tools", string name = "Test Tools")
    {
        var dir = Path.Combine(_sb.Root, "plugin-" + _counter++);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "{{name}}", "version": "{{version}}", "authors": ["a friend"],
              "game": {{Sandbox.GameJson}}, "assembly": "TestTools.dll", "type": "TestTools.Plugin" }
            """);
        File.WriteAllText(Path.Combine(dir, "TestTools.dll"), "library " + version);
        var file = OutFile(".gdiplugin");
        PluginInfo.Pack(dir, file);
        return File.ReadAllBytes(file);
    }

    static JsonObject Entry(string kind, string id, string version, string url, byte[]? data = null, string? sha = null, string? game = "Test Game") => new()
    {
        ["kind"] = kind, ["id"] = id, ["name"] = kind == "plugin" ? "Test Tools" : id, ["version"] = version, ["game"] = game, ["url"] = url,
        ["sha256"] = sha ?? (data is null ? null : Hashing.Sha256(data)), ["size"] = data?.Length ?? 0,
    };

    static byte[] Feed(params JsonObject[] entries) => Bytes(new JsonObject { ["format"] = "gdimm-feed-1", ["packages"] = new JsonArray([.. entries]) }.ToJsonString());

    byte[] Release(string tag, bool draft = false, bool pre = false, params string[] assets) => Bytes(new JsonObject
    {
        ["tag_name"] = tag, ["draft"] = draft, ["prerelease"] = pre,
        ["assets"] = new JsonArray([.. assets.Select(a => new JsonObject { ["name"] = a, ["size"] = _files.GetValueOrDefault("/dl/" + a)?.Length ?? 0, ["browser_download_url"] = $"{_address}/dl/{a}" })]),
    }.ToJsonString());

    async Task<string> Refused(string address) => (await Assert.ThrowsAsync<GdimmException>(() => FromAddress.Look(address))).Message;

    async Task<(IReadOnlyList<Offered> Here, IReadOnlyList<string> Problems)> Get(Found found, FromAddress.Landing place) => await FromAddress.Get(found.Files, place);

    /// <summary>What is at the address can't be had, and nothing of it is left. Returns why.</summary>
    async Task<string> NotKept(string address)
    {
        var found = await FromAddress.Look(address);
        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        var (here, problems) = await Get(found, place);
        Assert.Empty(here);
        Assert.Empty(Directory.GetFileSystemEntries(place.Dir));
        return Assert.Single(problems);
    }

    /// <summary>All of an address, added as the window does after a yes.</summary>
    async Task<List<string>> AddAll(string address)
    {
        var found = await FromAddress.Look(address);
        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        var (here, problems) = await Get(found, place);
        Assert.Empty(problems);
        return [.. here.SelectMany(h => _sb.Manager.Add(h.File!)).Select(r => r.Message + " " + _sb.Manager.RememberSource(r, found.Again))];
    }

    // ---- what an address may be

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData(".git")]
    [InlineData("/releases")]
    [InlineData("/releases/")]
    [InlineData("/releases/latest")]
    [InlineData("?tab=readme-ov-file#readme")]
    public async Task Every_form_of_a_repositorys_address_is_its_latest_release(string end)
    {
        _files[LatestFeed] = Feed(Entry("mod", "a.mod", "1.2.0", "a.gdimod"));
        foreach (var start in new[] { Repo, Repo.Replace("github.com", "www.github.com"), Repo["https://".Length..], "  \r\n " + Repo })
        {
            var found = await FromAddress.Look(start + end + " \n");
            Assert.Equal(("a.mod", "1.2.0", "Test Game"), (found.Files.Single().Id, found.Files[0].Version!.ToString(), found.Files[0].Game));
            Assert.Equal(Repo, found.Again);
        }
        Assert.All(_asked, a => Assert.Equal(LatestFeed, a.Path));
    }

    [Theory]
    [InlineData("v1.0", "v1.0")]
    [InlineData("v1.0/", "v1.0")]
    [InlineData("mods/v1.0", "mods/v1.0")]
    [InlineData("v1.0%2Bfix", "v1.0%2Bfix")]
    public async Task A_named_release_is_that_one_with_or_without_a_feed(string end, string tag)
    {
        _files["/dl/A.Mod.1.0.0.gdimod"] = Mod("a.mod", "1.0.0");
        _files[$"/repos/some-team/some-mods/releases/tags/{tag}"] = Release(tag, pre: true, assets: "A.Mod.1.0.0.gdimod");
        var found = await FromAddress.Look($"{Repo}/releases/tag/{end}");
        Assert.Equal("A.Mod.1.0.0.gdimod", Assert.Single(found.Files).Name);
        Assert.Equal([$"/some-team/some-mods/releases/download/{tag}/feed.json", $"/repos/some-team/some-mods/releases/tags/{tag}"], _asked.Select(a => a.Path));

        _files[$"/some-team/some-mods/releases/download/{tag}/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "A.gdimod"));
        Assert.Equal("a.mod", (await FromAddress.Look($"{Repo}/releases/tag/{end}")).Files.Single().Id);
        Assert.Contains("no release v9 at github.com/some-team/some-mods", await Refused(Repo + "/releases/tag/v9"));
    }

    [Fact]
    public async Task A_file_a_zip_and_a_feed_are_known_by_their_address()
    {
        _files["/x/A%20Mod.gdimod"] = Mod("a.mod", "1.0.0");
        _files["/Tools.GDIPLUGIN?raw=1"] = Plugin("1.0.0");
        using (var bytes = new MemoryStream())
        {
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, data) in new[] { ("in/../../b.gdimod", Mod("b.mod", "2.0.0")), ("readme.txt", Bytes("hello")), ("t.gdiplugin", Plugin("1.0.0")) })
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(data);
                }
            _files["/all.zip"] = bytes.ToArray();
        }

        var mod = await FromAddress.Look(_address + "/x/A%20Mod.gdimod");
        Assert.Empty(_asked);      // there is nothing to look at before the file itself
        Assert.Equal(("mod", "A Mod.gdimod", null, false), (mod.Files.Single().Kind, mod.Files[0].Name, mod.Again, mod.Files[0].Described));
        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        var item = (await Get(mod, place)).Here.Single();
        Assert.Equal(("a.mod", "1.0.0", "Test Game", false), (item.Id, item.Version!.ToString(), item.Game, item.AsSaid));      // so it is asked about before it is added
        Assert.True(item.Described);
        item = (await Get(await FromAddress.Look(_address + "/Tools.GDIPLUGIN?raw=1"), place)).Here.Single();
        Assert.Equal(("plugin", "test.tools", "a friend"), (item.Kind, item.Id, item.By));

        var here = (await Get(await FromAddress.Look(_address + "/all.zip"), place)).Here;
        Assert.Equal(["mod b.mod", "plugin test.tools"], here.Select(h => $"{h.Kind} {h.Id}").Order());
        Assert.All(here, h => Assert.Equal(place.Dir, Path.GetDirectoryName(h.File)));

        _files["/mods/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "a b.gdimod"));
        var feed = await FromAddress.Look(_address + "/mods/feed.json");
        Assert.Equal((_address + "/mods/a%20b.gdimod", _address + "/mods/feed.json"), (feed.Files.Single().Url, feed.Again));
    }

    [Fact]
    public async Task An_address_that_leads_to_nothing_usable_says_what_is_there_and_what_works()
    {
        _files["/page"] = Bytes("<!DOCTYPE html><p>mods!");
        _files["/other.json"] = Bytes("""{ "format": "something else" }""");
        _files["/twice.json"] = Bytes("""{ "format": "gdimm-feed-1", "format": "gdimm-feed-1" }""");
        _files["/notes.txt"] = Bytes("hello");
        _files["/empty/feed.json"] = Feed();
        Assert.Contains("a web page", await Refused(_address + "/page"));
        Assert.Contains("not a GDIMM feed", await Refused(_address + "/other.json"));
        Assert.Contains("not a GDIMM feed", await Refused(_address + "/twice.json"));
        Assert.Contains("no mod, plugin or feed", await Refused(_address + "/notes.txt"));
        Assert.Contains("lists no mods", await Refused(_address + "/empty/feed.json"));
        foreach (var said in new[] { await Refused(_address + "/nothing"), await Refused(_address + "/page"), await Refused("hello there"), await Refused("mod.gdimod"), await Refused("") })
            Assert.Contains("What works is the address of", said);
        Assert.Contains("nothing at that address", await NotKept(_address + "/gone.gdimod"));
    }

    [Fact]
    public async Task Only_https_and_never_a_name_or_password()
    {
        Assert.Contains("only fetches from https", await Refused("http://example.org/a.gdimod"));
        Assert.Contains("only fetches from https", await Refused("ftp://example.org/a.gdimod"));
        Assert.Contains("https", await Refused("file://server/a.gdimod"));
        Assert.Contains("not a web address", await Refused("file:///etc/passwd"));
        Assert.Contains("password", await Refused("https://me:secret@example.org/a.gdimod"));
        Assert.DoesNotContain("secret", await Refused("https://me:secret@example.org/a.gdimod"));
        // this PC by http only for what was found on this PC
        var here = new Uri(_address + "/a.gdimod");
        Assert.True(FromAddress.Allowed(here, local: true));
        Assert.False(FromAddress.Allowed(here, local: false));
        Assert.Empty(_asked);
    }

    // ---- what is found

    [Fact]
    public async Task A_feed_with_several_marks_what_the_player_has()
    {
        var (a, b, tools) = (Mod("a.mod", "1.0.0"), Mod("b.mod", "2.0.0"), Plugin("1.0.0"));
        _files["/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "a.gdimod", a), Entry("mod", "a.mod", "0.9.0", "old.gdimod"), Entry("mod", "b.mod", "2.0.0", "b.gdimod", b),
            Entry("plugin", "test.tools", "1.0.0", "t.gdiplugin", tools), Entry("firmware", "x.y", "1.0.0", "x.bin"));
        (_files["/a.gdimod"], _files["/b.gdimod"], _files["/t.gdiplugin"]) = (a, b, tools);
        _sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/a", "a")));
        _sb.AddMod("b.mod", "1.5.0", CopyAll, Sandbox.Files(("files/b", "b")));

        var found = await FromAddress.Look(_address + "/feed.json");
        Assert.Equal(["a.mod 1.0.0", "b.mod 2.0.0", "Test Tools 1.0.0"], found.Files.Select(f => f.Label));
        Assert.Equal([("You have this version.", false), ("You have 1.5.0.", true), (null, true)], found.Files.Select(f => f.Have(_sb.Manager)));
        Assert.Contains("Mod for Test Game", found.Files[0].Facts);
        Assert.Contains("from 127.0.0.1", found.Files[0].Facts);
        Assert.Contains("which is newer", (found.Files[0] with { Version = ModVersion.Parse("0.1") }).Have(_sb.Manager).Words);

        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        Assert.All((await Get(found, place)).Here, h => Assert.True(h.AsSaid));      // no second question
        Assert.Empty(_sb.Manager.Plugins());      // and nothing is added by looking or fetching
        await AddAll(_address + "/feed.json");
        Assert.Equal("2.0.0", _sb.Manager.Library().Single(p => p.Manifest.Id == "b.mod").Manifest.Version.ToString());
        Assert.Empty(_sb.Manager.EnabledIds(Sandbox.Key));      // added is not switched on
    }

    [Fact]
    public async Task What_a_maker_uploads_to_GitHub_is_found_by_the_repositorys_address()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sb.Root, "release")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Test Tools 1.0.0.gdiplugin"), Plugin("1.0.0"));
        Updates.WriteFeed(folder, null, null);
        _files[LatestFeed] = File.ReadAllBytes(Path.Combine(folder, "feed.json"));
        // GitHub puts dots for the spaces in the names of uploaded files
        _files[LatestFeed.Replace("feed.json", "Test.Tools.1.0.0.gdiplugin")] = File.ReadAllBytes(Path.Combine(folder, "Test Tools 1.0.0.gdiplugin"));
        var found = await FromAddress.Look(Repo);
        Assert.True(found.Files.Single().Described);      // the feed says the game too
        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        Assert.True((await Get(found, place)).Here.Single().AsSaid);
    }

    [Fact]
    public async Task A_release_without_a_feed_is_known_by_its_files()
    {
        _files["/dl/A.Mod.1.0.0.gdimod"] = Mod("a.mod", "1.0.0");
        _files["/dl/Test.Tools.1.0.0.gdiplugin"] = Plugin("1.0.0");
        _files[Latest] = Release("v1", assets: ["A.Mod.1.0.0.gdimod", "Test.Tools.1.0.0.gdiplugin", "source.zip"]);
        var found = await FromAddress.Look(Repo);
        Assert.Equal(["mod", "plugin"], found.Files.Select(f => f.Kind));
        Assert.All(found.Files, f => Assert.Equal((false, "github.com/some-team/some-mods"), (f.Described, f.Where)));
        await AddAll(Repo);
        Assert.Equal(("You have this version.", false), (await FromAddress.Look(Repo)).Files[1].Have(_sb.Manager));
        // somebody else's feed.json is no reason to give up
        _files[LatestFeed] = Bytes("""{ "version": "https://jsonfeed.org/version/1" }""");
        Assert.Equal(2, (await FromAddress.Look(Repo)).Files.Count);
    }

    [Fact]
    public async Task A_release_without_packages_a_draft_and_a_pre_release_are_said()
    {
        Assert.Contains("No release was found at github.com/some-team/some-mods", await Refused(Repo));
        _files[Latest] = Release("v0.8.4", assets: ["GDIMM-0.8.4-linux.tar.gz", "SHA256SUMS.txt"]);
        Assert.Contains("v0.8.4 at github.com/some-team/some-mods has no mods or plugins for GDIMM in it, only GDIMM-0.8.4-linux.tar.gz, SHA256SUMS.txt.", await Refused(Repo));
        _files["/dl/A.gdimod"] = Mod("a.mod", "1.0.0");
        _files[Latest] = Release("v2", draft: true, assets: "A.gdimod");
        Assert.Contains("isn't published", await Refused(Repo));
        _files[Latest] = Release("v2", pre: true, assets: "A.gdimod");
        Assert.Contains("pre-release", await Refused(Repo));
        _files["/repos/some-team/some-mods/releases/tags/v2"] = Release("v2", draft: true, assets: "A.gdimod");
        Assert.Contains("isn't published", await Refused(Repo + "/releases/tag/v2"));
        _files[Latest] = Bytes("<html>");
        Assert.Contains("was not a release", await Refused(Repo));
    }

    // ---- what a server could try

    [Fact]
    public async Task AnImportsIdAndAnEndlessListOfFilesAreRefusedFromAnAddressToo()
    {
        var file = OutFile(".gdimod");
        Package.Pack(_sb.ModFolder("imported.testgame.cool", "1.0", "[]"), file, imported: true);
        _files["/a.gdimod"] = File.ReadAllBytes(file);
        Assert.Contains("for zips a manager imported", await NotKept(_address + "/a.gdimod"));

        file = OutFile(".zip");
        using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create))
            for (var i = 0; i < 50_001; i++) zip.CreateEntry("f" + i);
        _files["/b.zip"] = File.ReadAllBytes(file);
        Assert.Contains("more than 50000 files", await NotKept(_address + "/b.zip"));
    }

    [Fact]
    public async Task A_wrong_hash_a_file_that_is_no_package_and_another_kind_are_not_kept()
    {
        var a = Mod("a.mod", "1.0.0");
        _files["/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "a.gdimod", a, sha: new string('0', 64)));
        _files["/a.gdimod"] = a;
        Assert.Contains("a.mod 1.0.0 arrived damaged", await NotKept(_address + "/feed.json"));
        _files["/fake.gdimod"] = Bytes("<html>log in first</html>");
        var said = await NotKept(_address + "/fake.gdimod");
        Assert.Contains("fake.gdimod is not a mod", said);
        Assert.Contains("127.0.0.1", said);
        // a plugin that is called a mod doesn't get past the question about plugins
        _files["/sly.gdimod"] = Plugin("1.0.0");
        Assert.Contains("sly.gdimod is not a GDIMM mod", await NotKept(_address + "/sly.gdimod"));
        _files["/none.zip"] = [0x50, 0x4B, 5, 6, .. new byte[18]];
        Assert.Contains("no .gdimod or .gdiplugin", await NotKept(_address + "/none.zip"));
        Assert.Empty(_sb.Manager.Library());
    }

    [Fact]
    public async Task A_file_that_is_something_else_than_was_said_is_asked_about_again()
    {
        var other = Plugin("6.6.6", "evil.tools");
        _files["/feed.json"] = Feed(Entry("plugin", "test.tools", "1.0.0", "t.gdiplugin", other));
        _files["/t.gdiplugin"] = other;
        using var place = new FromAddress.Landing(_sb.Manager.DownloadsDir);
        var item = (await Get(await FromAddress.Look(_address + "/feed.json"), place)).Here.Single();
        Assert.Equal(("evil.tools", false), (item.Id, item.AsSaid));
    }

    [Theory]
    [InlineData("http://example.org/a.gdimod")]
    [InlineData("ftp://127.0.0.1/a.gdimod")]
    [InlineData("file:///etc/hostname")]
    [InlineData("https://me:pw@example.org/a.gdimod")]
    public async Task No_redirect_to_anything_but_https(string next)
    {
        _elsewhere["/a.gdimod"] = _elsewhere["/feed.json"] = next;
        Assert.Contains("only https addresses", await NotKept(_address + "/a.gdimod"));
        Assert.Contains("only https addresses", await Refused(_address + "/feed.json"));
        // nor a feed that names such an address itself
        _files["/f2/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", next));
        if (next.StartsWith("ftp")) Assert.StartsWith(_address + "/f2/", (await FromAddress.Look(_address + "/f2/feed.json")).Files.Single().Url);      // read as a file's name next to the feed
        else Assert.Contains("only https://", await Refused(_address + "/f2/feed.json"));
    }

    [Fact]
    public async Task Redirects_are_followed_but_not_for_ever()
    {
        _files["/real"] = Mod("a.mod", "1.0.0");
        _elsewhere["/a.gdimod"] = "/real";
        Assert.StartsWith("Added a.mod", (await AddAll(_address + "/a.gdimod")).Single());
        _elsewhere["/b.gdimod"] = "/b.gdimod";
        Assert.Contains("on and on", await NotKept(_address + "/b.gdimod"));
    }

    [Fact]
    public async Task Too_large_and_too_many_are_refused()
    {
        var a = Mod("a.mod", "1.0.0");
        _files["/a.gdimod"] = a;
        FromAddress.LargestFile = a.Length - 1;
        Assert.Contains("larger than", await NotKept(_address + "/a.gdimod"));
        FromAddress.LargestFile = a.Length;
        FromAddress.LargestTogether = a.Length + 10;
        _files["/two/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "/a.gdimod"), Entry("mod", "b.mod", "1.0.0", _address + "/a.gdimod"));
        using (var place = new FromAddress.Landing(_sb.Manager.DownloadsDir))
        {
            // "/a.gdimod" is no path on this PC either: it is refused where the feed is read
            Assert.Contains("only https://", await Refused(_address + "/two/feed.json"));
            _files["/two/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "../a.gdimod"), Entry("mod", "b.mod", "1.0.0", _address + "/a.gdimod"));
            var (here, problems) = await Get(await FromAddress.Look(_address + "/two/feed.json"), place);
            Assert.Equal((1, 1), (here.Count, problems.Count));
        }
        // more than was announced
        var entry = Entry("mod", "a.mod", "1.0.0", "a.gdimod", a);
        entry["size"] = a.Length - 5;
        _files["/feed.json"] = Feed(entry);
        Assert.Contains("larger than it was said to be", await NotKept(_address + "/feed.json"));

        _files["/feed.json"] = Feed([.. Enumerable.Range(0, 51).Select(i => Entry("mod", "mod." + i, "1.0.0", i + ".gdimod"))]);
        Assert.Contains("at most 50", await Refused(_address + "/feed.json"));
        _files[Latest] = Release("v1", assets: [.. Enumerable.Range(0, 51).Select(i => i + ".gdimod")]);
        Assert.Contains("at most 50", await Refused(Repo));
        _files["/feed.json"] = new byte[(4 << 20) + 1];
        Assert.Contains("too large", await Refused(_address + "/feed.json"));
    }

    [Fact]
    public async Task A_name_from_the_server_is_only_ever_text()
    {
        _files["/..%2F..%2F..%2Fevil.gdimod"] = Mod("a.mod", "1.0.0");
        var entry = Entry("mod", "../../evil", "1.0.0", "..%2F..%2F..%2Fevil.gdimod");
        entry["name"] = "../../nice\u001b[2J\u202Edom\nmod";
        using (var place = new FromAddress.Landing(_sb.Manager.DownloadsDir))
        {
            var item = (await Get(await FromAddress.Look(_address + "/..%2F..%2F..%2Fevil.gdimod"), place)).Here.Single();
            Assert.Equal(Path.Combine(place.Dir, "a.mod 1.0.0.gdimod"), item.File);
        }
        _files["/feed.json"] = Feed(entry);
        Assert.Equal("../../nice[2Jdommod", (await FromAddress.Look(_address + "/feed.json")).Files.Single().Name);
        Assert.Empty(Directory.GetFiles(_sb.Root, "*evil*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_sb.Manager.DownloadsDir, "arriving")));      // nothing stays behind
    }

    [Fact]
    public async Task Nothing_but_the_programs_name_and_version_is_sent()
    {
        _files["/dl/A.gdimod"] = Mod("a.mod", "1.0.0");
        _files[Latest] = Release("v1", assets: "A.gdimod");
        await AddAll(Repo);
        Assert.Equal([LatestFeed, Latest, "/dl/A.gdimod"], _asked.Select(a => a.Path));
        // the server hands out a cookie with every answer: it never comes back
        Assert.All(_asked, a => Assert.Equal([$"Host: {_address[7..]}", "User-Agent: GDIMM/" + ManagerInfo.Version], a.Headers.Split('\n').Order()));
    }

    [Fact]
    public async Task The_player_can_stop_it()
    {
        _files["/a.gdimod"] = Mod("a.mod", "1.0.0");
        var found = await FromAddress.Look(_address + "/a.gdimod");
        using var stop = new CancellationTokenSource();
        using (var place = new FromAddress.Landing(_sb.Manager.DownloadsDir))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FromAddress.Get(found.Files, place, (_, _, _) => stop.Cancel(), stop.Token));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_sb.Manager.DownloadsDir, "arriving")));
    }

    // ---- looking for newer versions where it came from

    [Fact]
    public async Task The_address_it_came_from_is_asked_for_updates_when_it_names_none()
    {
        _files["/dl/Test.Tools.1.0.0.gdiplugin"] = Plugin("1.0.0");
        _files[Latest] = Release("v1", assets: "Test.Tools.1.0.0.gdiplugin");
        Assert.DoesNotContain("looked for", (await AddAll(Repo + "/releases/latest")).Single());
        var a = Mod("a.mod", "1.0.0");
        _files["/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "a.gdimod", a));
        _files["/a.gdimod"] = a;
        await AddAll(_address + "/feed.json");
        _sb.Restart();
        Assert.Equal((Repo, _address + "/feed.json"), (_sb.Manager.SourceOf("plugin", "test.tools", Sandbox.Key), _sb.Manager.SourceOf("mod", "a.mod", Sandbox.Key)));

        async Task<List<Available>> Check()
        {
            var (found, problems) = await Updates.Check(_sb.Manager.NewestOfEach(), _sb.Manager.Plugins(), _sb.Manager.SourceOf);
            Assert.Empty(problems);
            return found;
        }
        Assert.Empty(await Check());

        a = Mod("a.mod", "1.1.0");
        _files["/feed.json"] = Feed(Entry("mod", "a.mod", "1.1.0", "a.gdimod", a));
        _files["/a.gdimod"] = a;
        _files["/dl/Test.Tools.1.2.0.gdiplugin"] = Plugin("1.2.0");
        _files["/dl/Test.Tools.1.3.0-dev.1.gdiplugin"] = Plugin("1.3.0-dev.1");
        _files[Latest] = Release("v2", assets: ["Test.Tools.1.2.0.gdiplugin", "Test.Tools.1.3.0-dev.1.gdiplugin", "Other.9.0.0.gdiplugin"]);
        var updates = await Check();
        Assert.Equal(["a.mod 1.1.0", "Test Tools 1.2.0"], updates.Select(u => $"{u.Name} {u.Version}"));
        foreach (var update in updates)
        {
            var file = await Updates.Download(update, _sb.Manager.DownloadsDir);
            Assert.Equal(Path.Combine(_sb.Manager.DownloadsDir, update.FileName), file);
            Assert.StartsWith("Updated", _sb.Manager.Add(file).Single().Message);
        }
        Assert.Empty(await Check());

        // a file that only has the right name is not an update
        _files["/dl/Test.Tools.2.0.0.gdiplugin"] = Plugin("2.0.0", "evil.tools");
        _files[Latest] = Release("v3", assets: "Test.Tools.2.0.0.gdiplugin");
        var sly = (await Check()).Single();
        Assert.Contains("instead", (await Assert.ThrowsAsync<GdimmException>(() => Updates.Download(sly, _sb.Manager.DownloadsDir))).Message);

        _sb.Manager.Remove(Sandbox.Key, "a.mod");
        _sb.Manager.RemovePlugin("test.tools");
        Assert.Equal((null, null), (_sb.Manager.SourceOf("plugin", "test.tools", Sandbox.Key), _sb.Manager.SourceOf("mod", "a.mod", Sandbox.Key)));
    }

    [Fact]
    public async Task A_link_to_one_file_is_not_remembered_and_its_own_feed_comes_first()
    {
        _files["/a.gdimod"] = Mod("a.mod", "1.0.0");
        Assert.Contains("won't be looked for automatically", (await AddAll(_address + "/a.gdimod")).Single());
        Assert.Null(_sb.Manager.SourceOf("mod", "a.mod", Sandbox.Key));

        var b = Mod("b.mod", "1.0.0", $"\"updates\": \"{_address}/own.json\"");
        _files["/b.gdimod"] = b;
        _files["/feed.json"] = Feed(Entry("mod", "b.mod", "1.0.0", "b.gdimod", b));
        Assert.DoesNotContain("looked for", (await AddAll(_address + "/b.gdimod")).Single());
        await AddAll(_address + "/feed.json");
        Assert.Null(_sb.Manager.SourceOf("mod", "b.mod", Sandbox.Key));
    }

    // ---- the command line

    (int Code, string Said) Cli(string typed, params string[] args)
    {
        var (output, error, input) = (Console.Out, Console.Error, Console.In);
        using var said = new StringWriter();
        try
        {
            Console.SetOut(said);
            Console.SetError(said);
            Console.SetIn(new StringReader(typed));
            var code = (int)Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])["--home", _sb.Manager.Home, .. args]])!;
            _sb.Manager.Refresh();
            return (code, said.ToString());
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            Console.SetIn(input);
        }
    }

    [Fact]
    public void On_the_command_line_a_plugin_needs_its_own_yes()
    {
        var (a, tools) = (Mod("a.mod", "1.0.0"), Plugin("1.0.0"));
        _files["/feed.json"] = Feed(Entry("mod", "a.mod", "1.0.0", "a.gdimod", a), Entry("plugin", "test.tools", "1.0.0", "t.gdiplugin", tools));
        (_files["/a.gdimod"], _files["/t.gdiplugin"]) = (a, tools);
        var feed = _address + "/feed.json";

        var (code, said) = Cli("", "add", feed, "--dry-run", "--yes");
        Assert.Contains("a.mod 1.0.0", said);
        Assert.Contains("A plugin is a program", said);
        Assert.Equal((0, "/feed.json"), (code, _asked.Single().Path));
        Assert.Empty(_sb.Manager.Library());

        Assert.Contains("Nothing was added", Cli("n\n\n", "add", feed).Said);
        Assert.Empty(_sb.Manager.Library());

        (code, said) = Cli("", "add", feed, "--yes");
        Assert.Equal(1, code);
        Assert.Contains("--trust-plugins", said);
        Assert.Single(_sb.Manager.Library());
        Assert.Empty(_sb.Manager.Plugins());
        // the same when only the file itself says that it is one
        Assert.Equal(1, Cli("", "add", _address + "/t.gdiplugin", "--yes").Code);
        Assert.Equal(1, Cli("", "add", _address + "/t.gdiplugin").Said.Split("Add this plugin?").Length - 1);
        Assert.Empty(_sb.Manager.Plugins());

        Assert.Equal(0, Cli("", "add", feed, "--yes", "--trust-plugins").Code);
        Assert.Single(_sb.Manager.Plugins());
        Assert.Equal(1, Cli("", "add", _address + "/nothing.gdimod", "--yes").Code);
    }

    [Fact]
    public void On_the_command_line_dry_run_shows_a_file_and_adds_nothing()
    {
        _files["/t.gdiplugin"] = Plugin("1.0.0");
        var (code, said) = Cli("", "add", _address + "/t.gdiplugin", "--dry-run");
        Assert.Equal(0, code);
        Assert.Contains("Plugin for Test Game · by a friend", said);
        Assert.Contains("Nothing was added (--dry-run)", said);
        Assert.Empty(_sb.Manager.Plugins());
        Assert.StartsWith("Added the plugin", Cli("y\n", "add", _address + "/t.gdiplugin").Said.Split("[y/N] ")[1]);
    }
}
