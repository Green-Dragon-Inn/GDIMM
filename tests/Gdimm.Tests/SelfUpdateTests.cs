using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>The manager's own updates, against a pretend GitHub on this PC and pretend programs in a temporary folder.</summary>
public sealed class SelfUpdateTests : IDisposable
{
    const string Running = "0.8.2", New = "9.9.9";
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "gdimm-test-" + Guid.NewGuid().ToString("N"))).FullName;
    readonly HttpListener _server = new();
    readonly string _address;
    readonly Dictionary<string, byte[]> _files = [];
    readonly Dictionary<string, string> _elsewhere = [];      // addresses that lead on to another
    readonly List<(string Path, string Headers)> _asked = [];
    // two keys for all the tests: making one takes a while
    static readonly RSA Key = RSA.Create(3072), OtherKey = RSA.Create(3072);

    public SelfUpdateTests()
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
        _server.Close();
        if (!OperatingSystem.IsWindows())
            foreach (var dir in Directory.GetDirectories(_dir)) File.SetUnixFileMode(dir, (UnixFileMode)0b111_101_101);
        Directory.Delete(_dir, recursive: true);
    }

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    static string Here => SelfUpdate.ThisSystem!;
    static ReleaseKey Public(RSA key, string algorithm = ReleaseKey.RsaPssSha256) => new(algorithm, key.ExportSubjectPublicKeyInfoPem());
    static readonly IReadOnlyList<ReleaseKey> Keys = [Public(Key)];
    static byte[] Sign(RSA key, byte[] data) => key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    string Json(string version, bool draft = false, bool pre = false, long size = 1 << 20) => new JsonObject
    {
        ["tag_name"] = "v" + version, ["draft"] = draft, ["prerelease"] = pre, ["body"] = "What changed", ["html_url"] = _address + "/page",
        ["assets"] = new JsonArray([.. new[] { $"GDIMM-{version}-windows-modkit.zip", $"GDIMM-{version}-linux-modkit.tar.gz", $"GDIMM-{version}-modkit-windows.zip", $"GDIMM-{version}-modkit-linux.tar.gz",
                $"GDIMM-{version}-windows.zip", $"GDIMM-{version}-linux.tar.gz", "SHA256SUMS.txt", "SHA256SUMS.txt.sig" }
            .Select(name => new JsonObject { ["name"] = name, ["size"] = size, ["browser_download_url"] = $"{_address}/files/{name}" })]),
    }.ToJsonString();

    static byte[] Tar(params (string Name, string Text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var gz = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz))
            foreach (var (name, text) in files) tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Bytes(text)) });
        return bytes.ToArray();
    }

    static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Bytes(text));
            }
        return bytes.ToArray();
    }

    static byte[] Pack(string system, params (string Name, string Text)[] files) => system == "windows" ? Zip(files) : Tar(files);
    static byte[] Good(string system) => Pack(system, (SelfUpdate.ProgramName(system), "new"), ("LICENSE.txt", "MIT"));
    static string SumsOf(byte[] archive, string system, string version = New) =>
        $"{new string('0', 64)}  GDIMM-{version}-{system}-modkit.zip\n{Hashing.Sha256(archive)}  {SelfUpdate.ArchiveName(version, system)}\n";

    /// <summary>Puts a release on the pretend GitHub: its answer, its archive for the system, the hashes and the signature. Without anything said, all of it is right.</summary>
    ManagerRelease Publish(string system, byte[] archive, string? sums = null, string version = New, long? size = null)
    {
        var json = Json(version, size: size ?? archive.Length);
        _files["/releases/latest"] = Bytes(json);
        _files["/files/" + SelfUpdate.ArchiveName(version, system)] = archive;
        _files["/files/SHA256SUMS.txt"] = Bytes(sums ?? SumsOf(archive, system, version));
        _files["/files/SHA256SUMS.txt.sig"] = Sign(Key, _files["/files/SHA256SUMS.txt"]);
        return SelfUpdate.Read(json, new Uri(_address + "/releases/latest"), system)!;
    }

    string Programs => Path.Combine(_dir, "programs");

    /// <summary>A pretend installed manager in a folder of its own.</summary>
    string Installed(string text = "old")
    {
        var program = Path.Combine(Directory.CreateDirectory(Programs).FullName, "GDIMM");
        File.WriteAllText(program, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, (UnixFileMode)0b111_101_000);
        return program;
    }

    /// <summary>Fetching is refused, says that nothing was changed, and that is true. Returns what it says.</summary>
    async Task<string> Refused(ManagerRelease release, string system, string running = Running, IReadOnlyList<ReleaseKey>? keys = null)
    {
        var program = Installed();
        string said;
        using (var place = new SelfUpdate.Workplace(program))
        {
            said = (await Assert.ThrowsAsync<GdimmException>(() => SelfUpdate.Fetch(release, running, system, place, keys ?? Keys))).Message;
            Assert.EndsWith("Nothing was changed.", said);
            Assert.False(File.Exists(Path.Combine(place.Dir, SelfUpdate.ProgramName(system))) && !said.Contains("more than one"));
        }
        Assert.Equal("old", File.ReadAllText(program));
        Assert.Equal([program], Directory.GetFileSystemEntries(Programs));      // nothing is left beside it
        return said;
    }

    bool WasAsked(string path)
    {
        lock (_asked) return _asked.Any(a => a.Path == path);
    }

    // ---- looking

    [Theory]
    [InlineData("0.9.0", true)]
    [InlineData("0.8.10", true)]
    [InlineData("0.8.2", false)]
    [InlineData("0.8.2.0", false)]
    [InlineData("0.8.1", false)]
    [InlineData("0.9.0-beta1", false)]
    [InlineData("nightly", false)]
    public async Task Only_a_newer_release_is_offered(string version, bool offered)
    {
        _files["/releases/latest"] = Bytes(Json(version));
        var (newer, problem) = await SelfUpdate.Look(Running);
        Assert.Null(problem);
        Assert.Equal(offered ? version : null, newer?.Version.ToString());
        // the page to open is ours by its address, whatever the answer says its page is
        if (offered) Assert.Equal(("What changed", SelfUpdate.ReleasesPage + "/tag/v" + version), (newer!.Notes, newer.Page));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Drafts_and_pre_releases_are_not_offered(bool draft, bool pre)
    {
        _files["/releases/latest"] = Bytes(Json(New, draft, pre));
        Assert.Equal((null, null), await SelfUpdate.Look(Running));
    }

    [Fact]
    public async Task Not_found_is_nothing_newer_and_no_server_is_no_exception()
    {
        Assert.Equal((null, null), await SelfUpdate.Look(Running));
        async Task NoAnswer()
        {
            var (newer, problem) = await SelfUpdate.Look(Running);
            Assert.Null(newer);
            Assert.NotNull(problem);
        }
        _files["/releases/latest"] = Bytes("<html>");
        await NoAnswer();
        _files["/releases/latest"] = Bytes(Json(New) + new string(' ', 1 << 20));      // far more than such an answer has
        await NoAnswer();
        _server.Stop();
        await NoAnswer();
    }

    [Fact]
    public async Task Nothing_but_the_programs_name_and_version_is_sent()
    {
        await SelfUpdate.Look(Running);
        var (path, headers) = Assert.Single(_asked);
        Assert.Equal("/releases/latest", path);
        Assert.Equal([$"Host: {_address[7..]}", "User-Agent: GDIMM/" + ManagerInfo.Version], headers.Split('\n').Order());
    }

    [Theory]
    [InlineData("https://api.github.com/repos/x", true)]
    [InlineData("https://github.com/x/releases/download/v1/x.zip", true)]
    [InlineData("https://release-assets.githubusercontent.com/x?y=z", true)]
    [InlineData("http://github.com/x", false)]
    [InlineData("https://github.com:8443/x", false)]
    [InlineData("https://someone@github.com/x", false)]
    [InlineData("https://github.com@evil.example/x", false)]
    [InlineData("https://github.com.evil.example/x", false)]
    [InlineData("https://evilgithub.com/x", false)]
    [InlineData("https://evilgithubusercontent.com/x", false)]
    [InlineData("https://gist.github.com/x", false)]
    [InlineData("http://127.0.0.1/x", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("file:///etc/passwd", false)]
    public void Only_GitHub_is_asked_and_only_by_https(string address, bool allowed)
    {
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", null);
        Assert.Equal(allowed, SelfUpdate.Allowed(new Uri(address)));
        // the same for what a release says of itself
        var json = Json(New).Replace($"{_address}/files/{SelfUpdate.ArchiveName(New, "linux")}", address).Replace(_address + "/page", address);
        var release = SelfUpdate.Read(json, new Uri("https://api.github.com/x"), "linux")!;
        Assert.Equal(allowed, release.Archive is not null);
        Assert.Equal(SelfUpdate.ReleasesPage + "/tag/v" + New, release.Page);      // never the page the answer names
        Assert.Null(release.Sums);
    }

    [Theory]
    [InlineData("http://gdimm.invalid/repo")]      // http is for a server on this PC
    [InlineData("ftp://127.0.0.1/repo")]
    [InlineData("nonsense")]
    public async Task Another_place_to_look_must_be_safe_too(string place)
    {
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", place);
        var (newer, problem) = await SelfUpdate.Look(Running);
        Assert.Null(newer);
        Assert.NotNull(problem);
        Assert.False(SelfUpdate.Allowed(new Uri("http://gdimm.invalid/repo")));
        Assert.False(SelfUpdate.Allowed(new Uri(_address)));
    }

    [Theory]
    [InlineData("windows", "GDIMM-9.9.9-windows.zip")]
    [InlineData("linux", "GDIMM-9.9.9-linux.tar.gz")]
    public void Each_system_gets_the_players_download_and_never_the_modkit(string system, string name)
    {
        var from = new Uri(_address + "/releases/latest");
        var release = SelfUpdate.Read(Json(New), from, system)!;
        Assert.Equal($"{_address}/files/{name}", release.Archive!.ToString());
        Assert.True(release.CanDownload);
        // only the kits are there
        var kits = Json(New).Replace($"\"{name}\"", "\"something-else\"");
        Assert.False(SelfUpdate.Read(kits, from, system)!.CanDownload);
        Assert.False(SelfUpdate.Read(Json(New), from, null)!.CanDownload);
    }

    // ---- when it asks

    [Fact]
    public async Task At_start_it_asks_once_an_hour_at_most_and_by_hand_always()
    {
        _files["/releases/latest"] = Bytes(Json(New));
        var manager = new Manager(Path.Combine(_dir, "home"));
        var now = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        async Task<bool> Offers(bool byHand, DateTime when) => (await SelfUpdate.Ask(manager, Running, byHand, when)).Newer is not null;

        Assert.True(await Offers(false, now));
        Assert.False(await Offers(false, now.AddMinutes(59)));
        manager = new Manager(Path.Combine(_dir, "home"));      // after closing and starting again
        Assert.False(await Offers(false, now.AddMinutes(59)));
        Assert.Single(_asked);
        Assert.True(await Offers(true, now.AddMinutes(1)));
        Assert.Equal(2, _asked.Count);
        Assert.True(await Offers(false, now.AddMinutes(61)));
        Assert.True(await Offers(false, now.AddDays(-30)));      // the clock was a month ahead

        manager.SetOption("check_updates", "false");
        Assert.False(await Offers(false, now.AddDays(9)));
        Assert.True(await Offers(true, now.AddDays(9)));
    }

    [Fact]
    public async Task A_version_that_was_left_is_offered_only_by_hand_and_a_newer_one_again()
    {
        _files["/releases/latest"] = Bytes(Json(New));
        var manager = new Manager(Path.Combine(_dir, "home"));
        var now = DateTime.UtcNow;
        SelfUpdate.Leave(manager, (await SelfUpdate.Ask(manager, Running, false, now)).Newer!);
        Assert.Null((await SelfUpdate.Ask(manager, Running, false, now.AddDays(2))).Newer);
        Assert.NotNull((await SelfUpdate.Ask(manager, Running, true, now.AddDays(2))).Newer);
        _files["/releases/latest"] = Bytes(Json("9.9.10"));
        Assert.NotNull((await SelfUpdate.Ask(manager, Running, false, now.AddDays(4))).Newer);
    }

    // ---- getting it

    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    public async Task The_program_is_downloaded_checked_and_unpacked(string system)
    {
        var good = Good(system);      // one archive for both: packed twice, it can come out a byte longer or shorter
        var release = Publish(system, good);
        // GitHub answers a download with the address it is really at
        _elsewhere["/files/" + SelfUpdate.ArchiveName(New, system)] = "/storage/1";
        _files["/storage/1"] = good;
        var sums = _files["/files/SHA256SUMS.txt"] = Bytes(SumsOf(_files["/storage/1"], system));
        _files["/files/SHA256SUMS.txt.sig"] = Sign(Key, sums);
        using var place = new SelfUpdate.Workplace(Installed());
        long last = 0;
        var fresh = await SelfUpdate.Fetch(release, Running, system, place, [Public(Key, "a later one"), Public(OtherKey), .. Keys], (done, _) => last = done);      // one of the keys is enough
        Assert.Equal("new", File.ReadAllText(fresh));
        Assert.Equal(release.Size, last);
        Assert.False(File.Exists(Path.Combine(place.Dir, "LICENSE.txt")));
    }

    [Fact]
    public async Task Without_a_signature_of_ours_nothing_is_even_downloaded()
    {
        var release = Publish(Here, Good(Here));
        var sums = _files["/files/SHA256SUMS.txt"];
        const string signature = "/files/SHA256SUMS.txt.sig";
        Assert.Contains("isn't signed", await Refused(release with { Signature = null }, Here));
        _files.Remove(signature);
        Assert.Contains("isn't signed", await Refused(release, Here));

        async Task NotOurs(IReadOnlyList<ReleaseKey>? keys = null) => Assert.Contains("not one of ours", await Refused(release, Here, keys: keys));
        _files[signature] = Sign(OtherKey, sums);
        await NotOurs();
        _files[signature] = Bytes("signed, honestly");
        await NotOurs();
        _files[signature] = [];
        await NotOurs();
        _files[signature] = Key.SignData(sums, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);      // the right key, the wrong padding
        await NotOurs();
        _files[signature] = Sign(Key, [.. sums, (byte)'\n']);      // every byte counts
        await NotOurs();
        _files[signature] = Sign(Key, sums);
        await NotOurs([]);
        await NotOurs([Public(Key, "a later one")]);      // an algorithm this build doesn't know is no match
        await NotOurs([new ReleaseKey(ReleaseKey.RsaPssSha256, "no key")]);
        using (var small = RSA.Create(2048))
        {
            _files[signature] = Sign(small, sums);
            await NotOurs([Public(small)]);
        }
        _files[signature] = Sign(Key, sums);
        await NotOurs(ReleaseKeys.All);
        // through the way the window takes, which has the built-in keys whatever GDIMM_RELEASES says
        using (var place = new SelfUpdate.Workplace(Installed()))
            Assert.Contains("not one of ours", (await Assert.ThrowsAsync<GdimmException>(() => SelfUpdate.Fetch(release, Running, Here, place))).Message);
        Assert.False(WasAsked("/files/" + SelfUpdate.ArchiveName(New, Here)));
    }

    [Fact]
    public async Task What_openssl_signs_is_accepted()
    {
        // the command that signs a release, as it is in ReleaseKeys: both sides have to agree on the padding and the salt
        var openssl = new System.Diagnostics.ProcessStartInfo("openssl") { RedirectStandardError = true };
        var release = Publish(Here, Good(Here));
        var (key, sums, signature) = (Path.Combine(_dir, "key.pem"), Path.Combine(_dir, "sums"), Path.Combine(_dir, "sig"));
        File.WriteAllText(key, Key.ExportPkcs8PrivateKeyPem());
        File.WriteAllBytes(sums, _files["/files/SHA256SUMS.txt"]);
        foreach (var arg in new[] { "dgst", "-sha256", "-sigopt", "rsa_padding_mode:pss", "-sigopt", "rsa_pss_saltlen:-1", "-sign", key, "-out", signature, sums }) openssl.ArgumentList.Add(arg);
        try
        {
            using var process = System.Diagnostics.Process.Start(openssl)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        catch (System.ComponentModel.Win32Exception) { return; }      // a PC without openssl
        _files["/files/SHA256SUMS.txt.sig"] = File.ReadAllBytes(signature);
        using var place = new SelfUpdate.Workplace(Installed());
        Assert.Equal("new", File.ReadAllText(await SelfUpdate.Fetch(release, Running, Here, place, Keys)));
    }

    [Fact]
    public async Task Signed_hashes_must_name_the_download_and_fit_it()
    {
        var archive = Good(Here);
        var name = SelfUpdate.ArchiveName(New, Here);
        Assert.Contains("doesn't name", await Refused(Publish(Here, archive, $"{Hashing.Sha256(archive)}  other-{name}\n"), Here));
        Assert.Contains("doesn't name", await Refused(Publish(Here, archive, ""), Here));
        Assert.Contains("doesn't name", await Refused(Publish(Here, archive, SumsOf(archive, Here) + SumsOf(archive, Here, "9.9.8")), Here));
        Assert.False(WasAsked("/files/" + name));
        Assert.Contains("damaged", await Refused(Publish(Here, archive, $"{new string('a', 64)}  {name}\n"), Here));
        var release = Publish(Here, archive);
        _files.Remove("/files/SHA256SUMS.txt");
        Assert.Contains("is missing", await Refused(release, Here));
    }

    [Fact]
    public void The_list_of_hashes_is_read_line_by_line()
    {
        var (a, b) = (new string('a', 64), new string('b', 64));
        const string x = "GDIMM-1.2.3-windows.zip";
        (ModVersion, string)? right = (ModVersion.Parse("1.2.3"), a);
        Assert.Equal(right, SelfUpdate.ArchiveIn($"{b}  {x}.part\r\n{a.ToUpperInvariant()}  {x}\r\n{b}  GDIMM-1.2.3-linux.tar.gz\r\n", "windows"));
        Assert.Equal(right, SelfUpdate.ArchiveIn($"{a} *{x}", "windows"));
        Assert.Null(SelfUpdate.ArchiveIn($"{a}  {x}\n{b}  {x}\n", "windows"));
        Assert.Null(SelfUpdate.ArchiveIn($"{a[1..]}  {x}\n{x}\n", "windows"));
        Assert.Null(SelfUpdate.ArchiveIn($"{a}  GDIMM-1.2.3-modkit-windows.zip\n{a}  GDIMM-1.2.3-windows-modkit.zip\n{a}  GDIMM-x-windows.zip\n", "windows"));
    }

    [Fact]
    public async Task Never_back_to_an_older_version_and_never_the_same_again()
    {
        // all of these were really released and signed once
        var archive = Good(Here);
        Assert.Contains("not newer", await Refused(Publish(Here, archive, version: "0.8.1"), Here));
        Assert.Contains("not newer", await Refused(Publish(Here, archive, version: Running), Here));
        Assert.Contains("not newer", await Refused(Publish(Here, archive), Here, running: "unknown"));
        // an old release under a new number: the tag and the file's name say 9.9.9, what was signed says 0.8.1
        var release = Publish(Here, archive, SumsOf(archive, Here, "0.8.1"));
        Assert.Contains("signed as version 0.8.1", await Refused(release, Here));
        Assert.False(WasAsked("/files/" + SelfUpdate.ArchiveName(New, Here)));
    }

    [Fact]
    public async Task A_step_to_another_server_is_not_taken()
    {
        var release = Publish(Here, Good(Here));
        var name = "/files/" + SelfUpdate.ArchiveName(New, Here);
        var port = new Uri(_address).Port;
        foreach (var next in new[] { $"http://localhost:{port}/storage/1", "https://evil.example/x", "file:///etc/passwd" })
        {
            _elsewhere[name] = next;
            Assert.Contains("not a place GDIMM gets its updates from", await Refused(release, Here));
        }
        _elsewhere[name] = name;
        Assert.Contains("on and on", await Refused(release, Here));
        Assert.False(WasAsked("/storage/1"));
        _elsewhere["/releases/latest"] = $"http://localhost:{port}/releases/latest";
        Assert.Null((await SelfUpdate.Look(Running)).Newer);
    }

    [Fact]
    public async Task Too_much_is_refused()
    {
        var archive = Good(Here);
        Assert.Contains("larger than it should be", await Refused(Publish(Here, archive, size: archive.Length - 1), Here));
        Assert.Contains("size", await Refused(Publish(Here, archive, size: 0), Here));
        Assert.Contains("size", await Refused(Publish(Here, archive, size: SelfUpdate.LargestArchive + 1), Here));
        Assert.Contains("too large", await Refused(Publish(Here, archive, SumsOf(archive, Here) + new string('\n', 1 << 16)), Here));
        var release = Publish(Here, archive);
        _files["/files/SHA256SUMS.txt.sig"] = new byte[70_000];
        Assert.Contains("too large", await Refused(release, Here));
    }

    [Theory]
    [InlineData("windows", "../GDIMM.exe")]
    [InlineData("windows", "..\\evil.exe")]
    [InlineData("windows", "C:/evil.exe")]
    [InlineData("windows", "/evil.exe")]
    [InlineData("linux", "../GDIMM")]
    [InlineData("linux", "a/../../evil")]
    [InlineData("linux", "/tmp/evil")]
    public async Task An_archive_with_a_path_that_leads_out_is_refused_whole(string system, string path) =>
        Assert.Contains("not a release of GDIMM", await Refused(Publish(system, Pack(system, (path, "evil"), (SelfUpdate.ProgramName(system), "new"))), system));

    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    public async Task An_archive_without_exactly_one_program_at_its_top_is_refused(string system)
    {
        var name = SelfUpdate.ProgramName(system);
        Assert.Contains("there is no", await Refused(Publish(system, Pack(system, ("GDIMM-9.9.9/" + name, "new"), ("gdimm-cli", "x"))), system));
        Assert.Contains("Couldn't unpack", await Refused(Publish(system, Bytes("this is no archive at all")), system));
        Assert.Contains("more than one", await Refused(Publish(system, Pack(system, (name, "one"), (name, "two"))), system));
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    public async Task A_link_in_the_archive_is_refused(TarEntryType kind)
    {
        using var bytes = new MemoryStream();
        using (var gz = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz)) tar.WriteEntry(new PaxTarEntry(kind, "GDIMM") { LinkName = "/bin/sh" });
        Assert.Contains("not a release of GDIMM", await Refused(Publish("linux", bytes.ToArray()), "linux"));
    }

    [Fact]
    public async Task Stopping_leaves_nothing_behind()
    {
        var release = Publish(Here, Good(Here));
        using var stop = new CancellationTokenSource();
        using (var place = new SelfUpdate.Workplace(Installed()))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfUpdate.Fetch(release, Running, Here, place, Keys, (_, _) => stop.Cancel(), stop.Token));
        Assert.Single(Directory.GetFileSystemEntries(Programs));
    }

    [Fact]
    public async Task A_program_that_does_not_run_here_or_is_another_version_is_not_used()
    {
        if (OperatingSystem.IsWindows()) return;      // the pretend programs are shell scripts
        var program = Installed("#!/bin/sh\necho 9.9.9\n");
        async Task<string> Fails(string version, int milliseconds = 20_000) =>
            (await Assert.ThrowsAsync<GdimmException>(() => SelfUpdate.TryOut(program, ModVersion.Parse(version), TimeSpan.FromMilliseconds(milliseconds)))).Message;
        await SelfUpdate.TryOut(program, ModVersion.Parse(New), TimeSpan.FromSeconds(20));
        Assert.Contains("it says it is 9.9.9", await Fails("9.9.10"));
        File.WriteAllText(program, "#!/bin/sh\nexit 3\n");
        Assert.Contains("code 3", await Fails(New));
        File.WriteAllText(program, "#!/bin/sh\nexec sleep 30\n");
        Assert.Contains("doesn't answer", await Fails(New, 300));
        File.WriteAllBytes(program, [1, 2, 3]);
        await Fails(New);
    }

    // ---- putting it in place

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_new_program_takes_the_old_ones_place_and_can_be_taken_back(bool moveAside)
    {
        var program = Installed();
        void Check(string text)
        {
            Assert.Equal(text, File.ReadAllText(program));
            if (!OperatingSystem.IsWindows()) Assert.Equal((UnixFileMode)0b111_101_000, File.GetUnixFileMode(program));
        }
        var place = new SelfUpdate.Workplace(program);
        var fresh = Path.Combine(place.Dir, "GDIMM");
        File.WriteAllText(fresh, "new");
        var putBack = SelfUpdate.Swap(program, fresh, moveAside);
        Check("new");
        Assert.Equal(moveAside, File.Exists(program + ".gdimm-old"));
        putBack();
        Check("old");

        File.WriteAllText(fresh, "newer");
        SelfUpdate.Swap(program, fresh, moveAside);
        place.Dispose();
        // the next start removes what is left, and only that
        File.WriteAllText(program + ".old", "the player's own copy");
        Assert.True(SelfUpdate.CleanUp(program));
        Assert.Equal([program, program + ".old"], Directory.GetFileSystemEntries(Programs).Order());
        Check("newer");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void When_the_move_fails_the_old_program_is_there_again(bool moveAside)
    {
        var program = Installed();
        using var place = new SelfUpdate.Workplace(program);
        // the new file is gone (an antivirus took it), which shows only once the old one was moved aside
        var e = Assert.Throws<GdimmException>(() => SelfUpdate.Swap(program, Path.Combine(place.Dir, "GDIMM"), moveAside));
        Assert.Contains("The old one is still there.", e.Message);
        Assert.Equal("old", File.ReadAllText(program));
        Assert.False(File.Exists(program + ".gdimm-old"));
    }

    [Fact]
    public void An_update_that_goes_on_in_another_window_is_left_alone()
    {
        var program = Installed();
        using (var place = new SelfUpdate.Workplace(program))
        {
            Assert.Contains("Another window", Assert.Throws<GdimmException>(() => new SelfUpdate.Workplace(program)).Message);
            Assert.False(SelfUpdate.CleanUp(program));
            Assert.True(Directory.Exists(place.Dir));
        }
        // one that was cut short is not in the way
        Directory.CreateDirectory(Path.Combine(Programs, ".gdimm-update"));
        File.WriteAllText(Path.Combine(Programs, ".gdimm-update", "download"), "half");
        Assert.True(SelfUpdate.CleanUp(program));
        Assert.Single(Directory.GetFileSystemEntries(Programs));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_is_said_in_a_sentence()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var program = Installed();
        File.SetUnixFileMode(Programs, (UnixFileMode)0b101_101_101);
        Assert.Contains("may not write to its folder", Assert.Throws<GdimmException>(() => new SelfUpdate.Workplace(program)).Message);
        Assert.Equal("old", File.ReadAllText(program));
    }

    [Fact]
    public void Only_the_published_program_is_replaced()
    {
        var program = Installed();
        Assert.True(SelfUpdate.CanReplace(program, ""));
        Assert.False(SelfUpdate.CanReplace(program, typeof(SelfUpdate).Assembly.Location));      // as these tests run, and "dotnet GDIMM.dll"
        Assert.False(SelfUpdate.CanReplace(null, ""));
    }

    // ---- from the review of the update path

    [Theory]
    [InlineData("SHA256SUMS.txt.sig")]
    [InlineData("SHA256SUMS.txt")]
    [InlineData("GDIMM-0.9.0-linux.tar.gz")]
    [InlineData("GDIMM-0.9.0-windows.zip")]
    public async Task A_release_that_cant_be_installed_is_not_announced(string missing)
    {
        // without its signature, its list or its download there would be nothing to do but fetch something by hand
        if (missing.Contains(SelfUpdate.ThisSystem == "windows" ? "linux" : "windows")) return;
        var json = (JsonObject)JsonNode.Parse(Json("0.9.0"))!;
        var assets = (JsonArray)json["assets"]!;
        assets.Remove(assets.First(a => a!["name"]!.GetValue<string>() == missing));
        _files["/releases/latest"] = Bytes(json.ToJsonString());
        var (newer, problem) = await SelfUpdate.Look(Running);
        Assert.Null(problem);
        Assert.Null(newer);
    }

    [Fact]
    public void The_work_folder_is_made_new_and_is_never_somebody_elses()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Installed();
        var work = Path.Combine(Path.GetDirectoryName(program)!, ".gdimm-update");
        // a folder that was there before, with something planted in it
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "version.dll"), "planted");
        using (var place = new SelfUpdate.Workplace(program))
        {
            Assert.False(File.Exists(Path.Combine(place.Dir, "version.dll")));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(place.Dir));
        }
        // a link to somewhere else under that name
        var elsewhere = Path.Combine(_dir, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(work, elsewhere);
        using (var place = new SelfUpdate.Workplace(program))
        {
            Assert.Null(new DirectoryInfo(place.Dir).LinkTarget);
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
    }

    [Fact]
    public async Task A_new_program_that_was_changed_after_the_check_is_not_put_in_place()
    {
        var system = SelfUpdate.ThisSystem ?? "linux";
        var release = Publish(system, Good(system));
        using var place = new SelfUpdate.Workplace(Installed());
        var fresh = await SelfUpdate.Fetch(release, Running, system, place, Keys);
        place.StillChecked(fresh);
        File.WriteAllText(fresh, "something else");
        Assert.Contains("changed after it was checked", Assert.Throws<GdimmException>(() => place.StillChecked(fresh)).Message);
    }

    [Fact]
    public void What_is_cleared_away_at_start_is_a_file_of_ours_and_not_a_link()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Installed();
        var victim = Path.Combine(_dir, "victim");
        File.WriteAllText(victim, "not ours");
        File.SetUnixFileMode(victim, UnixFileMode.UserRead);
        File.CreateSymbolicLink(program + ".gdimm-old", victim);
        SelfUpdate.CleanUp(program);
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(victim));
        Assert.Equal("not ours", File.ReadAllText(victim));
    }
}
