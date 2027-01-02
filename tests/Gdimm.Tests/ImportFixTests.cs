using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What a review of importing found: claims that weren't true, ids that could be taken, and zips and rules that are made to cost time or memory.</summary>
public sealed class ImportFixTests : IDisposable
{
    static readonly byte[] Dll = [.. "MZ"u8, .. new byte[200]];
    const string Clear = "No programs or scripts of a known kind were found.";
    readonly Sandbox _sb = new();
    int _counter;

    public ImportFixTests() => _sb.AddMod("testgame.any", "1", "[]");

    public void Dispose() => _sb.Dispose();

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    string Folder() => Directory.CreateDirectory(Path.Combine(_sb.Root, "fix", (_counter++).ToString())).FullName;

    string Zip(params (string Path, byte[] Data)[] files)
    {
        var file = Path.Combine(Folder(), "Mod-1.0.zip");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, data) in files)
        {
            using var stream = zip.CreateEntry(path).Open();
            stream.Write(data);
        }
        return file;
    }

    Import Look(string zip, string way = "{game}/Mods") => new(_sb.Manager, _sb.Game, ForeignZip.Open(zip), new ImportChoices { Way = way });

    static string Said(Import import) => string.Join("\n", import.Lines.Select(l => l.Text));
    static string Refused(Action act) => Assert.Throws<GdimmException>(act).Message;

    // ---- what the summary says of code

    [Theory]
    [InlineData("a.pyc")]
    [InlineData("s.rpy")]
    [InlineData("x.MJS")]
    [InlineData("m.cs")]
    [InlineData("l.luac")]
    [InlineData("w.wasm")]
    [InlineData("p.pex")]
    [InlineData("g.gd")]
    [InlineData("a.lua")]
    [InlineData("b.bat")]
    public void ScriptsThatALoaderMayRunAreNamed(string file)
    {
        var import = Look(Zip((file, Bytes("x")), ("b.png", Bytes("y"))));
        Assert.Equal([file], import.Scripts);
        Assert.Empty(import.Programs);
        Assert.False(import.NoCodeFound);
        Assert.Contains("scripts or code the game's loader may run: " + file, Said(import));
        Assert.Contains(import.Lines, l => l.Warn && l.Text.Contains(file));
        Assert.DoesNotContain(Clear, Said(import));
    }

    [Fact]
    public void ProgramsAndScriptsAreToldApart()
    {
        var import = Look(Zip(("a.dll", Dll), ("run", Bytes("#!/bin/sh\n")), ("c.pyc", Dll), ("d.nut", Bytes("x"))));
        Assert.Equal(["a.dll", "c.pyc"], import.Programs);      // by what it is, whatever it is called
        Assert.Equal(["d.nut", "run"], import.Scripts);
        Assert.Contains("program code that will run with the game: a.dll, c.pyc", Said(import));

        import = Look(Zip(("a.png", Bytes("x"))));
        Assert.True(import.NoCodeFound);
        Assert.Contains(Clear + " A game or its loader can still treat other files as code.", Said(import));
    }

    [Fact]
    public void WhatALoaderMayRunIsStillOrdinaryDataOutsideTheGame()
    {
        // saves and settings have such files, and nothing there runs them
        Assert.Equal(["{appdata}/a.cs", "{appdata}/b.as"], Look(Zip(("a.cs", Bytes("x")), ("b.as", Bytes("x")), ("c.lua", Bytes("x"))), "{appdata}").Files.Select(f => f.To.ToString()));
    }

    public static TheoryData<string, byte[]> Archives => new()
    {
        { "zip", [.. "PK\u0003\u0004"u8, 1, 2] }, { "gzip", [0x1F, 0x8B, 8, 0] }, { "xz", [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0] }, { "bzip2", Bytes("BZh91AY") }, { "cab", Bytes("MSCF\0\0") },
        { "7z", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C] }, { "rar", Bytes("Rar!\u001a\u0007") }, { "tar", [.. new byte[257], .. "ustar\0"u8, .. new byte[249]] },
    };

    [Theory]
    [MemberData(nameof(Archives))]
    public void AnArchiveInsideIsNeverPassedOver(string kind, byte[] data)
    {
        var import = Look(Zip(("data.pak", data), ("b.png", Bytes("y"))));
        Assert.True(import.Archives is ["data.pak"], kind);
        Assert.False(import.NoCodeFound);
        Assert.Contains("1 file is an archive itself, and wasn't looked into: data.pak", Said(import));
        Assert.DoesNotContain(Clear, Said(import));
    }

    [Fact]
    public void ScriptsThatANewerVersionBringsAreSaid()
    {
        _sb.Manager.Add(Look(Zip(("a.png", Bytes("x")))).Make(Folder()));
        var zip = Zip(("a.png", Bytes("x")), ("b.rpy", Bytes("x")));
        var newer = new Import(_sb.Manager, _sb.Game, ForeignZip.Open(zip), new ImportChoices { Way = "{game}/Mods", Version = "2" });
        Assert.Contains("Scripts that 1.0 didn't have: b.rpy", Said(newer));
    }

    // ---- ids

    /// <summary>A .gdimod with what an import has in it, changed by hand.</summary>
    string ByHand(Action<JsonObject> change, Action<string>? after = null)
    {
        var folder = Folder();
        Directory.CreateDirectory(Path.Combine(folder, "files/game"));
        File.WriteAllText(Path.Combine(folder, "files/game/a.txt"), "x");
        var json = JsonNode.Parse(Look(Zip(("a.txt", Bytes("x")))).ManifestText())!.AsObject();
        change(json);
        File.WriteAllText(Path.Combine(folder, "mod.json"), json.ToJsonString());
        var made = Path.Combine(Folder(), "sent.gdimod");
        Package.Pack(folder, made, imported: true);
        after?.Invoke(made);
        return made;
    }

    [Fact]
    public async Task AnImportsIdIsOnlyTakenFromWhatImportingMakes()
    {
        async Task<string> Added(string file)
        {
            async Task Ask() { await foreach (var _ in _sb.Manager.AddAsking(file, null, _ => Task.FromResult(true), new HashSet<string>())) { } }
            var asked = (await Assert.ThrowsAsync<GdimmException>(Ask)).Message;
            Assert.Equal(asked, Refused(() => _sb.Manager.Add(file)));
            Assert.Contains("are for zips a manager imported", asked);
            return asked;
        }
        Assert.Contains("imported from", await Added(ByHand(j => j.Remove("imported"))));
        foreach (var (key, value) in new[]
                 {
                     ("updates", "\"https://example.org/feed.json\""), ("overrides", "[ \"testgame.any\" ]"), ("load_before", "[ \"testgame.any\" ]"), ("orders", """{ "~mods": { "wins": "last" } }"""),
                     ("loads_from", "[ \"{game}/Mods\" ]"), ("settings", """[ { "id": "a", "label": "A", "type": "boolean", "default": false } ]"""), ("conflicts", "[ \"testgame.any\" ]"),
                     ("imports", """[ { "kind": "x", "rules": [ { "from": "**", "to": "{game}" } ] } ]"""),
                 })
            Assert.Contains($"has \"{key}\"", await Added(ByHand(j => (j[key], j["min_manager"]) = (JsonNode.Parse(value), "0.9.5"))));
        foreach (var step in new[]
                 {
                     """{ "op": "remove", "file": "{game}/game.exe" }""", """{ "op": "lines", "file": "{game}/a.ini", "add": ["x"], "create": true }""",
                     """{ "op": "copy", "from": "files/game", "to": "{game}/B", "executable": true }""", """{ "op": "launch", "args": ["-x"] }""",
                 })
            Assert.Contains("other steps than plain copies", await Added(ByHand(j =>
            {
                j["install"]!.AsArray().Add(JsonNode.Parse(step));
                j["min_manager"] = "0.9.5";
            })));
        var key1 = Path.Combine(_sb.Root, "maker.pem");
        Assert.Contains("is signed", await Added(ByHand(_ => { }, file => Signatures.Sign(file, [MakerKey.Make(key1)]))));
        Assert.DoesNotContain(_sb.Manager.Library(), p => p.Manifest.Id.StartsWith("imported."));

        // and what a friend's manager made is a mod like any other
        Assert.Single(_sb.Manager.Add(Look(Zip(("a.txt", Bytes("x")))).Make(Folder())));
    }

    // ---- names

    [Theory]
    [InlineData("x.py\u200B")]
    [InlineData("ann\u202Etxt.dll")]
    [InlineData("a\u2028b.txt")]
    [InlineData("a\u2029b.txt")]
    [InlineData("x.py\uFE0F")]
    [InlineData("x.py\u3164")]
    [InlineData("in\u2066side/a.txt")]
    public void ANameThatShowsAsAnotherIsRefused(string name)
    {
        Assert.Contains("doesn't show, or that turns the text around", Refused(() => ForeignZip.Open(Zip(("good.txt", Bytes("x")), (name, Bytes("x"))))));
    }

    [Fact]
    public void NamesInOtherLanguagesAreFine() => Assert.Equal(3, ForeignZip.Open(Zip(("Größe é.txt", Bytes("x")), ("漢字/かな.txt", Bytes("x")), ("Привет.txt", Bytes("x")))).Items.Count);

    // ---- sizes

    [Fact]
    public void AListOfFilesThatIsTooLongIsRefusedBeforeItIsRead()
    {
        string Many(int count)
        {
            var file = Path.Combine(Folder(), "Mod-1.0.zip");
            using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
            for (var i = 0; i < count; i++) zip.CreateEntry("f" + i);
            return file;
        }
        // 70000 need the larger form of a zip's end as well
        foreach (var count in new[] { 50_001, 70_000 })
        {
            var file = Many(count);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Contains("more than 50000 files", Refused(() => ForeignZip.Open(file)));
            Assert.True(ForeignZip.Is(file));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 << 20);
            Assert.Contains("more than 50000 files", Refused(() => _sb.Manager.Add(file)));
            Assert.Equal(count, ForeignZip.Open(file, large: true).Items.Count);
        }

        // one that says it has five
        var lying = Many(50_001);
        var data = File.ReadAllBytes(lying);
        var end = data.AsSpan(data.AsSpan().LastIndexOf("PK\u0005\u0006"u8));
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], 5);
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], 5);
        File.WriteAllBytes(lying, data);
        Assert.Contains("more than 50000 files", Refused(() => ForeignZip.Open(lying)));

        // few files, and a list that is said to be huge
        var huge = Zip(("a.txt", Bytes("x")));
        data = File.ReadAllBytes(huge);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.AsSpan().LastIndexOf("PK\u0005\u0006"u8) + 12), 1u << 30);
        File.WriteAllBytes(huge, data);
        foreach (var large in new[] { false, true }) Assert.Contains("list of files is larger", Refused(() => ForeignZip.Open(huge, large: large)));
    }

    [Fact]
    public void ALoadersRulesHaveLimits()
    {
        static string Rule(int patterns) => $$"""{ "from": [ {{string.Join(", ", Enumerable.Range(0, patterns).Select(i => $"\"a{i}/**\""))}} ], "to": "{game}" }""";
        static string Block(int rules, int patterns) => $$"""{ "kind": "x", "rules": [ {{string.Join(", ", Enumerable.Repeat(Rule(patterns), rules))}} ] }""";
        static string Json(int blocks, int rules, int patterns) =>
            $$"""{ "format": "gdimm-1", "id": "a.b", "name": "A", "version": "1", "game": {{Sandbox.GameJson}}, "install": [], "imports": [ {{string.Join(", ", Enumerable.Repeat(Block(rules, patterns), blocks))}} ] }""";
        foreach (var (blocks, rules, patterns, says) in new[] { (17, 1, 1, "16 at most"), (1, 65, 1, "64 at most"), (1, 1, 65, "64 at most"), (1, 5, 60, "more than 256") })
        {
            Assert.Contains(says, Refused(() => Manifest.Parse(Json(blocks, rules, patterns), "mod.json", making: true)));
            // a finished loader stays usable without them
            Assert.Empty(Manifest.Parse(Json(blocks, rules, patterns), "mod.json").Imports);
        }
        Assert.Equal(16, Manifest.Parse(Json(16, 4, 4), "mod.json", making: true).Imports.Count);
    }

    [Fact]
    public void WorkingItOutStopsWhenNobodyWaitsForIt()
    {
        var zip = ForeignZip.Open(Zip(("a.txt", Bytes("x"))));
        Assert.Throws<OperationCanceledException>(() => new Import(_sb.Manager, _sb.Game, zip, new ImportChoices { Way = "{game}/Mods" }, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ALongListOfNeedsIsCutShort()
    {
        var manifest = new JsonObject { ["name"] = "Mod", ["version_number"] = "1.0.0", ["dependencies"] = new JsonArray([.. Enumerable.Range(0, 1000).Select(i => (JsonNode)$"Team-Lib{i}-1.0.0")]) };
        var import = Look(Zip(("manifest.json", Bytes(manifest.ToJsonString())), ("a.txt", Bytes("x"))));
        Assert.Equal(100, import.Needs.Count);
        Assert.Equal(100, import.Json["requires"]!.AsArray().Count);
        Assert.Single(import.Lines, l => l.Text.Contains("900 more mods"));
    }

    [Fact]
    public void WhatIsWrittenIsTheKindOfFileThatWasShown()
    {
        var zip = ForeignZip.Open(Zip(("a.txt", Dll), ("b.txt", Bytes("x"))));
        var (a, b) = (zip.Items[0], zip.Items[1]);
        zip.Extract([(a, Path.Combine(Folder(), "a")), (b, Path.Combine(Folder(), "b"))]);
        // as if it had been something harmless when it was looked at
        Assert.Contains("another kind of file", Refused(() => zip.Extract([(a with { Program = null }, Path.Combine(Folder(), "a"))])));
        Assert.Contains("another kind of file", Refused(() => zip.Extract([(b with { Archive = true }, Path.Combine(Folder(), "b"))])));
    }

    // ---- Thunderstore

    [Theory]
    [InlineData("https://thunderstore.io/c/valheim/p/Team/Mod/")]
    [InlineData("https://valheim.thunderstore.io/package/Team/Mod/")]
    [InlineData("https://thunderstore.io/package/download/Team/Mod/1.2.3/")]
    [InlineData("https://thunderstore.io/c/valheim/")]
    public async Task APageThereIsOnlyLookedUpWhenThatIsSwitchedOn(string address)
    {
        Assert.False(_sb.Manager.AsksThunderstore);
        var asked = false;
        using var server = new System.Net.HttpListener();
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var web = $"http://127.0.0.1:{((System.Net.IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        server.Prefixes.Add(web + "/");
        server.Start();
        _ = server.GetContextAsync().ContinueWith(t => asked |= t.IsCompletedSuccessfully);
        Environment.SetEnvironmentVariable("GDIMM_RELEASES", web);
        try
        {
            var said = (await Assert.ThrowsAsync<GdimmException>(() => FromAddress.Look(address, thunderstore: _sb.Manager.AsksThunderstore))).Message;
            Assert.Contains("aren't looked up in this version", said);
            Assert.Contains("dropped on the window", said);
            Assert.False(asked);
        }
        finally { Environment.SetEnvironmentVariable("GDIMM_RELEASES", null); }
        _sb.Manager.SetOption("thunderstore", "true");
        Assert.True(_sb.Manager.AsksThunderstore);
    }

    [Fact]
    public async Task ALinkToAZipThereIsALinkLikeAnyOther()
    {
        var file = Assert.Single((await FromAddress.Look("https://gcdn.thunderstore.io/live/repository/packages/Team-Mod-1.2.3.zip")).Files);
        Assert.Equal(("zip", "Team-Mod-1.2.3.zip", null), (file.Kind, file.Name, file.Package));
    }
}
