using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Mods and plugins that their makers sign: what a signature is, and what the manager does when it changes.</summary>
public sealed class SigningTests : IDisposable
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    static readonly (MakerKey Key, string Pem) Anns = NewKey();
    static readonly MakerKey Ann = Anns.Key, Bob = NewKey().Key;

    readonly Sandbox _sb = new();
    int _counter;

    public void Dispose() => _sb.Dispose();

    static (MakerKey Key, string Pem) NewKey()
    {
        var dir = Directory.CreateTempSubdirectory("gdimm-test-key-").FullName;
        var key = MakerKey.Make(Path.Combine(dir, "key.pem"));
        var pem = File.ReadAllText(Path.Combine(dir, "key.pem"));
        Directory.Delete(dir, recursive: true);
        return (key, pem);
    }

    string OutFile(string extension) => Path.Combine(Directory.CreateDirectory(Path.Combine(_sb.Root, "out")).FullName, $"made-{_counter++}{extension}");

    string Mod(string version, MakerKey[] keys, string id = "test.mod", string content = "", string extra = "")
    {
        var file = OutFile(".gdimod");
        Package.Pack(_sb.ModFolder(id, version, CopyAll, Sandbox.Files(("files/a.dll", "a" + version + content), ("docs/read.md", "read")), extra), file);
        if (keys.Length > 0) Signatures.Sign(file, keys);
        return file;
    }

    string PluginFolder(string version, string id = "test.tools")
    {
        var dir = Path.Combine(_sb.Root, "plugin-" + _counter++);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "format": "gdimm-plugin-1", "id": "{{id}}", "name": "Test Tools", "version": "{{version}}",
              "game": {{Sandbox.GameJson}}, "assembly": "TestTools.dll", "type": "TestTools.Plugin" }
            """);
        File.WriteAllText(Path.Combine(dir, "TestTools.dll"), "library " + version);
        return dir;
    }

    string Plugin(string version, params MakerKey[] keys)
    {
        var file = OutFile(".gdiplugin");
        PluginInfo.Pack(PluginFolder(version), file);
        if (keys.Length > 0) Signatures.Sign(file, keys);
        return file;
    }

    static string Comment(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        return zip.Comment;
    }

    /// <summary>The same zip with another comment.</summary>
    static void SetComment(string file, string comment)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
        zip.Comment = comment;
    }

    static void Rewrite(string file, string entry, Func<string, string> change)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
        string text;
        using (var reader = new StreamReader(zip.GetEntry(entry)!.Open())) text = reader.ReadToEnd();
        zip.GetEntry(entry)!.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
        writer.Write(change(text));
    }

    string Add(string file, bool? says = null) => string.Join("\n", _sb.Manager.Add(file, says is null ? null : _ => says).Select(r => r.Message));
    string Refused(string file) => Assert.Throws<GdimmException>(() => Add(file, true)).Message;
    /// <summary>Adds files as the window and the command line do: each question is answered with what is said of that file's label.</summary>
    (List<string> Asked, List<string> Added) Drop(Func<string, bool> says, params string[] files)
    {
        var (asked, added, declined) = (new List<string>(), new List<string>(), new HashSet<string>());
        foreach (var file in files)
            foreach (var result in _sb.Manager.AddAsking(file, null, other =>
            {
                asked.Add(other.Question);
                return Task.FromResult(says(other.Label));
            }, declined).ToBlockingEnumerable()) added.Add(result.Message);
        return (asked, added);
    }

    List<string> Asks(string file) => Drop(_ => false, file).Asked;

    string Zip(params string[] files)
    {
        var zip = OutFile(".zip");
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        for (var i = 0; i < files.Length; i++) z.CreateEntryFromFile(files[i], i + Path.GetExtension(files[i]));
        return zip;
    }

    string InUse => _sb.Manager.ModsFor(Sandbox.Key).Single(p => p.Manifest.Id == "test.mod").Manifest.Version.ToString();
    JsonObject Config => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(_sb.Root, "home", "config.json")))!;
    string[] Remembered(string place) => [.. (Config["keys"]?[place] as JsonObject ?? []).Select(k => k.Key).Where(k => k != "version")];
    const string ModPlace = "mod:" + Sandbox.Key + "/test.mod";

    // ---- the signature

    [Fact]
    public void Signing_changes_nothing_but_the_end_of_the_file()
    {
        var file = Mod("1.0", []);
        var (before, plain) = (File.ReadAllBytes(file), Package.Open(file));
        Assert.False(plain.Signatures.Signed);
        Assert.Equal([Ann.Fingerprint], Signatures.Sign(file, [Ann]).Keys);
        var signed = Package.Open(file);
        Assert.Equal([Ann.Fingerprint], signed.Signatures.Keys);
        Assert.Equal((plain.ContentId, plain.ContentHash), (signed.ContentId, signed.ContentHash));
        Assert.Equal(before[..^2], File.ReadAllBytes(file)[..(before.Length - 2)]);

        var plugin = Plugin("1.0");
        var id = PluginInfo.Open(plugin).ContentId;
        Signatures.Sign(plugin, [Ann]);
        Assert.Equal(id, PluginInfo.Open(plugin).ContentId);
        Assert.True(PluginInfo.Open(plugin).Signatures.Signed);
    }

    [Fact]
    public void The_fingerprint_of_a_game_is_the_same_with_a_signed_mod()
    {
        (string, string) Codes(MakerKey[] keys)
        {
            Add(Mod("1.0", keys));
            Assert.Equal(keys.Length > 0, _sb.Manager.ModsFor(Sandbox.Key).Single().Signatures.Signed);
            _sb.Apply("test.mod");
            var codes = (Fingerprint.Of(_sb.State.Applied), Fingerprint.OfAll(_sb.State.Applied));
            _sb.Apply();
            _sb.Manager.Remove(Sandbox.Key, "test.mod");
            return codes;
        }
        Assert.Equal(Codes([]), Codes([Ann]));
    }

    [Fact]
    public void A_file_that_was_changed_after_signing_is_refused_whatever_is_said()
    {
        // each of these leaves the build id alone: the version, a document, and for a plugin its plugin.json
        var version = Mod("1.0", [Ann]);
        Rewrite(version, "mod.json", t => t.Replace("\"1.0\"", "\"9.0\""));
        Assert.True(Package.Open(version).Signatures.Wrong);
        Assert.Contains("changed after it was signed", Refused(version));

        var document = Mod("1.0", [Ann], extra: "\"docs\": [ \"docs/read.md\" ]");
        var id = Package.Open(document).ContentId;
        Rewrite(document, "docs/read.md", _ => "evil");
        Rewrite(document, "index.json", t => t.Replace(Hashing.Sha256Text("read"), Hashing.Sha256Text("evil")));
        Assert.Equal(id, Package.Open(document).ContentId);
        Assert.Contains("changed after", Refused(document));

        var plugin = Plugin("1.0", Ann);
        Rewrite(plugin, "plugin.json", t => t.Replace("TestTools.Plugin", "TestTools.Other"));
        Assert.Contains("changed after", Refused(plugin));
        Assert.Contains("changed after", Assert.Throws<GdimmException>(() => Asks(plugin)).Message);      // and nobody is asked about it

        // a file whose contents aren't what the index says is damaged, as before
        var file = Mod("1.0", [Ann]);
        Rewrite(file, "files/a.dll", _ => "b1.0");
        Assert.Contains("damaged", Refused(file));
        Assert.Empty(_sb.Manager.Library());
        Assert.Empty(_sb.Manager.Plugins());
    }

    [Fact]
    public void A_signature_fits_one_package_only()
    {
        var (one, other) = (Mod("1.0", [Ann]), Mod("1.1", []));
        SetComment(other, Comment(one));
        Assert.Contains("changed after", Refused(other));

        // the kind is part of what is signed, with everything else the same
        var files = new[] { new PayloadFile("a", 1, new string('0', 64)) };
        Assert.NotEqual(Signatures.About("mod", "c", "m", files), Signatures.About("plugin", "c", "m", files));
        var plugin = Plugin("1.0");
        SetComment(plugin, Comment(one));
        Assert.Contains("changed after", Refused(plugin));
    }

    [Fact]
    public void Nobody_can_put_a_key_beside_the_makers()
    {
        // both signatures are real ones for this very package, but Ann's says that hers is the only key
        var (ann, bob) = (Mod("1.0", [Ann]), Mod("1.0", [Bob]));
        var both = (JsonObject)JsonNode.Parse(Comment(ann))!;
        both["signatures"]!.AsArray().Add(JsonNode.Parse(Comment(bob))!["signatures"]![0]!.DeepClone());
        SetComment(ann, both.ToJsonString());
        Assert.True(Package.Open(ann).Signatures.Wrong);

        // and with the tool it takes the key that is there already
        var file = Mod("1.0", [Ann]);
        Assert.Contains("sign with both", Assert.Throws<GdimmException>(() => Signatures.Sign(file, [Bob])).Message);
        Assert.Equal(2, Signatures.Sign(file, [Ann, Bob]).Keys.Count);

        // nor take one of two away
        var one = (JsonObject)JsonNode.Parse(Comment(file))!;
        one["signatures"]!.AsArray().RemoveAt(0);
        SetComment(file, one.ToJsonString());
        Assert.True(Package.Open(file).Signatures.Wrong);
    }

    [Fact]
    public void A_small_key_and_an_unknown_algorithm_count_as_nothing()
    {
        var file = Mod("1.0", []);
        var about = Package.Open(file).About;
        using var small = RSA.Create(2048);
        var pem = small.ExportSubjectPublicKeyInfoPem();
        var text = Encoding.UTF8.GetBytes(about + $"key={Hashing.Sha256(small.ExportSubjectPublicKeyInfo())}\n");
        var comment = new JsonObject
        {
            ["format"] = "gdimm-signatures-1",
            ["signatures"] = new JsonArray(new JsonObject { ["algorithm"] = "rsa-pss-sha256", ["key"] = pem, ["signature"] = Convert.ToBase64String(small.SignData(text, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) }),
        };
        SetComment(file, comment.ToJsonString());
        Assert.Equal((false, false), (Package.Open(file).Signatures.Signed, Package.Open(file).Signatures.Wrong));

        var other = Mod("1.0", [Ann]);
        SetComment(other, Comment(other).Replace("rsa-pss-sha256", "ml-dsa-65"));
        Assert.Equal((false, false), (Package.Open(other).Signatures.Signed, Package.Open(other).Signatures.Wrong));

        File.WriteAllText(Path.Combine(_sb.Root, "small.pem"), small.ExportPkcs8PrivateKeyPem());
        Assert.Contains("too small", Assert.Throws<GdimmException>(() => MakerKey.Load(Path.Combine(_sb.Root, "small.pem"))).Message);
        File.WriteAllText(Path.Combine(_sb.Root, "public.pem"), Ann.PublicPem);
        Assert.Contains("no private key", Assert.Throws<GdimmException>(() => MakerKey.Load(Path.Combine(_sb.Root, "public.pem"))).Message);
    }

    [Fact]
    public void A_block_that_cant_be_read_is_never_a_signature()
    {
        var good = Comment(Mod("1.0", [Ann]));
        // meant to be ours and not readable: refused. A signed file was damaged, and saying "not signed" would hide that
        foreach (var bad in new[]
        {
            "gdimm-signatures-1", good[..^5], good + "x", good + good, "{ \"format\": \"gdimm-signatures-1\" }",
            "{ \"format\": \"gdimm-signatures-1\", \"signatures\": [] }", "{ \"format\": \"gdimm-signatures-1\", \"signatures\": [ 5, null ] }",
            "gdimm-signatures-1" + new string('[', 60000), Regex.Replace(good, "\"signature\":\"....", "\"signature\":\"AAAA"),
            good.Replace("\"format\"", "\"signatures\":[],\"format\""), good.Replace("BEGIN PUBLIC", "BEGIN PRIVATE"),
        })
        {
            var file = Mod("1.0", []);
            SetComment(file, bad);
            Assert.True(Package.Open(file).Signatures.Wrong, bad[..Math.Min(80, bad.Length)]);
            Assert.Contains("changed after", Refused(file));
        }
        // any other comment, and a later format: a file without a signature
        foreach (var strange in new[] { "made with some zip program", new string('x', 65000), "{ \"format\": \"gdimm-signatures-2\", \"signatures\": 7 }" })
        {
            var file = Mod("1.0", []);
            SetComment(file, strange);
            Assert.Equal((false, false), (Package.Open(file).Signatures.Signed, Package.Open(file).Signatures.Wrong));
        }
    }

    [Fact]
    public void A_plugin_with_two_files_of_one_name_is_damaged()
    {
        var file = Plugin("1.0", Ann);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(zip.CreateEntry("TestTools.dll").Open())) writer.Write("evil");
        Assert.Contains("twice", Refused(file));
    }

    // ---- the keys the manager knows

    [Fact]
    public void The_first_key_is_remembered_and_the_same_one_is_fine_later()
    {
        Assert.Contains("It is signed (key " + Signatures.Short(Ann.Fingerprint), Add(Mod("1.0", [Ann])));
        _sb.Restart();
        Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));
        Assert.EndsWith("first seen with this version", _sb.Manager.SignatureOf(_sb.Manager.Library().Single()));
        Assert.Contains("same key as before", Assert.Single(Drop(_ => false, Mod("1.1", [Ann])).Added));
        Assert.EndsWith("the same key as version 1.0", _sb.Manager.SignatureOf(_sb.Manager.Library().Single()));

        Add(Plugin("1.0", Ann));
        Assert.Contains("same key as before", Add(Plugin("1.1", Ann)));
        Assert.Equal([Ann.Fingerprint], Remembered("plugin:test.tools"));
        Assert.EndsWith("the same key as version 1.0", _sb.Manager.SignatureOf(_sb.Manager.Plugins().Single()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_key_or_none_is_a_question(bool otherKey)
    {
        MakerKey[] keys = otherKey ? [Bob] : [];
        Add(Mod("1.0", [Ann]));
        Add(Plugin("1.0", Ann));
        var (mod, plugin) = (Mod("1.1", keys), Plugin("1.1", keys));
        foreach (var file in new[] { mod, plugin })
        {
            var asked = Assert.Single(Asks(file));
            Assert.Contains(otherKey ? "signed with another key" : "This file is not signed", asked);
            Assert.DoesNotContain("its maker", asked);
            Assert.Contains(otherKey ? "its key is the one that counts" : "no key counts", asked);
            Assert.StartsWith("“", asked);
            Assert.Contains("not added", Assert.Throws<GdimmException>(() => _sb.Manager.Add(file)).Message);
            Assert.Empty(_sb.Manager.Add(file, _ => false));
        }
        Assert.Equal(("1.0", "1.0"), (InUse, _sb.Manager.Plugins().Single().Version.ToString()));
        Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));

        // the same in a zip, which adds only what was agreed to
        var (questions, added) = Drop(label => label.StartsWith("test.mod"), Zip(mod, plugin));
        Assert.Equal(2, questions.Count);
        Assert.Contains("Updated", Assert.Single(added));
        Assert.Contains("Updated", Add(plugin, true));

        // a yes counts from then on
        Assert.Equal(keys.Select(k => k.Fingerprint), Remembered(ModPlace));
        Assert.Equal(keys.Select(k => k.Fingerprint), Remembered("plugin:test.tools"));
        Assert.Empty(Asks(Mod("1.2", keys)));
        if (otherKey) Assert.Single(Asks(Mod("1.3", [Ann])));
    }

    [Fact]
    public void Unsigned_stays_as_it_was_and_can_become_signed()
    {
        Assert.DoesNotContain("sign", Add(Mod("1.0", [])));
        Assert.DoesNotContain("sign", Add(Mod("1.1", [])));
        Assert.False(Config.ContainsKey("keys"));
        Assert.Contains("It is signed", Add(Mod("1.2", [Ann])));
        Assert.Single(Asks(Mod("1.3", [])));
    }

    [Fact]
    public void Two_signatures_replace_a_key()
    {
        Add(Mod("1.0", [Ann]));
        Assert.Contains("a new key", Add(Mod("1.1", [Ann, Bob])));
        Assert.Contains("same key", Add(Mod("1.2", [Bob])));
        // what was retired doesn't open the door any more
        Assert.Single(Asks(Mod("1.3", [Ann])));
        // two keys of which none is known are as strange as one
        Assert.Single(Asks(Mod("1.3", [Ann, MakerKey.Make(Path.Combine(_sb.Root, "third.pem"))])));
    }

    [Fact]
    public void Removing_forgets_the_key()
    {
        Add(Mod("1.0", [Ann]));
        Add(Plugin("1.0", Ann));
        _sb.Manager.Remove(Sandbox.Key, "test.mod");
        _sb.Manager.RemovePlugin("test.tools");
        Assert.Empty(Config["keys"]!.AsObject());
        Assert.Empty(Config["signed_plugins"]!.AsObject());
        Add(Mod("1.0", []));
        Add(Plugin("1.0", Bob));
        Assert.Equal([Bob.Fingerprint], Remembered("plugin:test.tools"));
    }

    [Fact]
    public void The_key_is_found_when_the_game_has_another_name_since()
    {
        Add(Mod("1.0", [Ann]));
        _sb.Manager.MarkSame(Sandbox.Key, "steam:999999");
        Assert.Single(Asks(Mod("1.1", [])));
        _sb.Manager.Remove("steam:999999", "test.mod");
        Assert.Empty(Config["keys"]!.AsObject());
    }

    [Fact]
    public void An_old_config_and_another_manager_beside_this_one_are_fine()
    {
        File.WriteAllText(Path.Combine(_sb.Root, "home", "config.json"), """{ "options": { "theme": "dark" }, "games": {} }""");
        _sb.Restart();
        Add(Mod("1.0", [Ann]));
        var other = new Manager(Path.Combine(_sb.Root, "home"));
        other.Add(Plugin("1.0", Bob));
        _sb.Manager.SetOption("tint", "green");
        Assert.Equal("dark", _sb.Manager.Option("theme", ""));
        Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));
        Assert.Equal([Bob.Fingerprint], Remembered("plugin:test.tools"));

        // one of them agrees to a new key: the old one doesn't come back from the other
        other.Add(Mod("1.1", [Bob]), _ => true);
        _sb.Manager.SetOption("tint", "blue");
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
    }

    // ---- updates

    [Fact]
    public async Task An_update_is_the_mod_and_version_it_was_announced_as()
    {
        Add(Mod("1.0", [Ann]));
        async Task<string> Get(string file, string version, string kind = "mod")
        {
            var item = new Available(kind, "test.mod", "Test", ModVersion.Parse(version), ModVersion.Parse("1.0"), file, null, 0, Sandbox.Key, "Test Game");
            return await Updates.Download(item, _sb.Manager.DownloadsDir);
        }
        // another mod under this one's name would be its first version here, and an old one under a new number is signed all right
        Assert.Contains("instead", (await Assert.ThrowsAsync<GdimmException>(() => Get(Mod("1.1", [], id: "evil.mod"), "1.1"))).Message);
        Assert.Contains("instead", (await Assert.ThrowsAsync<GdimmException>(() => Get(Mod("0.9", [Ann]), "1.1"))).Message);
        Assert.Contains("instead", (await Assert.ThrowsAsync<GdimmException>(() => Get(Plugin("1.1"), "1.1", "plugin"))).Message);
        Assert.Empty(Directory.EnumerateFiles(_sb.Manager.DownloadsDir));

        // nobody is asked: it isn't added
        var file = await Get(Mod("1.1", []), "1.1");
        Assert.Throws<GdimmException>(() => _sb.Manager.Add(file));
        Assert.Equal("1.0", InUse);
    }

    [Fact]
    public void A_feed_says_what_is_signed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sb.Root, "release")).FullName;
        File.Copy(Mod("1.0", [Ann]), Path.Combine(folder, "a.gdimod"));
        File.Copy(Plugin("1.0"), Path.Combine(folder, "b.gdiplugin"));
        var text = File.ReadAllText(Updates.WriteFeed(folder, null, null).File);
        var entries = Updates.Parse(text, "feed");
        Assert.Equal([Ann.Fingerprint], entries.Single(e => e.Kind == "mod").Keys);
        Assert.Empty(entries.Single(e => e.Kind == "plugin").Keys!);
        Assert.Null(Updates.Parse(text.Replace(Ann.Fingerprint, "\u202e"), "feed").Single(e => e.Kind == "mod").Keys);
        Assert.Null(Updates.Parse(text.Replace("\"keys\"", "\"other\""), "feed")[0].Keys);
    }

    static (int Code, string Text) Cli(string input, params string[] args)
    {
        var cli = Path.Combine(AppContext.BaseDirectory, "gdimm-cli.dll");
        var info = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(cli);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(info)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEnd() + errors.Result;
        process.WaitForExit();
        return (process.ExitCode, text);
    }

    [Fact]
    public void The_command_line_needs_a_flag_of_its_own_when_nobody_is_asked()
    {
        var home = Path.Combine(_sb.Root, "home");
        var folder = Directory.CreateDirectory(Path.Combine(_sb.Root, "release")).FullName;
        var updates = $"\"updates\": {JsonValue.Create(Path.Combine(folder, "feed.json")).ToJsonString()}";
        Add(Mod("1.0", [Ann], extra: updates));
        var next = Path.Combine(folder, "next.gdimod");
        File.Copy(Mod("1.1", [Bob], extra: updates), next);
        Updates.WriteFeed(folder, null, null);

        foreach (var args in new string[][] { ["add", next, "--yes"], ["add", next], ["updates", "--install"], ["updates", "--install", "--yes", "--trust-plugins"] })
        {
            var (code, said) = Cli("", ["--home", home, .. args]);
            Assert.Contains("signed with another key", said);
            // nobody could be asked: that is told apart from a no
            Assert.Equal(args is ["add", _] ? 0 : 1, code);
            _sb.Restart();
            Assert.Equal("1.0", InUse);
        }
        Assert.Equal(1, Cli("", "--home", home, "add", next, "--yes").Code);
        Assert.Contains("Updated", Cli("", "--home", home, "updates", "--install", "--trust-key-change").Text);
        _sb.Restart();
        Assert.Equal("1.1", InUse);
        Assert.Contains("Updated", Cli("y\n", "--home", home, "add", Mod("1.2", [])).Text);
    }

    // ---- what the security review found

    string Version(string place) => Config["keys"]![place]!["version"]!.GetValue<string>();

    [Fact]
    public void An_older_file_brings_no_retired_key_back()
    {
        Add(Mod("1.0", [Ann]));
        Add(Mod("2.0", [Ann, Bob]));
        Add(Mod("3.0", [Bob]));
        _sb.Manager.Remove(Sandbox.Key, "test.mod", "2.0");
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
        var (old, evil) = (Mod("2.0", [Ann, Bob]), Mod("4.0", [Ann], content: "evil"));
        // as two files, as a zip, and on the command line
        foreach (var files in new string[][] { [old, evil], [Zip(old, evil)] })
        {
            var (asked, added) = Drop(_ => false, files);
            Assert.Contains("4.0", Assert.Single(asked));
            Assert.Contains("Went back", Assert.Single(added));
            Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
            Assert.Equal("3.0", Version(ModPlace));
            _sb.Manager.UseVersion(Sandbox.Key, "test.mod", "3.0");
            _sb.Manager.Remove(Sandbox.Key, "test.mod", "2.0");
        }
        var home = _sb.Manager.Home;
        Assert.Equal(1, Cli("", "--home", home, "add", "--yes", Zip(old, evil)).Code);
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
        _sb.Restart();
        Assert.Equal("2.0", InUse);
        Assert.Equal(1, Cli("", "--home", home, "add", "--yes", old, evil).Code);
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
        // the flag is a yes, and then the newer file's key is the one that counts
        Assert.Equal(0, Cli("", "--home", home, "add", "--yes", Zip(old, evil), "--trust-key-change").Code);
        Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));
        Assert.Equal("4.0", Version(ModPlace));
    }

    [Theory]
    [InlineData("0.9", false)]
    [InlineData("0.9", true)]
    [InlineData("3.0", false)]
    [InlineData("3.0", true)]
    public void A_yes_to_a_file_that_isnt_newer_leaves_the_keys_alone(string version, bool retired)
    {
        MakerKey[] keys = retired ? [Ann] : [];
        Add(Mod("3.0", [Bob]));
        Add(Plugin("3.0", Bob));
        foreach (var file in new[] { Mod(version, keys, content: "other"), Changed(version, keys) })
        {
            var (asked, added) = Drop(_ => true, file);
            Assert.Contains("newer versions are still expected to have the key you have", Assert.Single(asked));
            Assert.Contains("still expected", Assert.Single(added));
        }
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
        Assert.Equal([Bob.Fingerprint], Remembered("plugin:test.tools"));
        Assert.Equal(("3.0", "3.0"), (Version(ModPlace), Version("plugin:test.tools")));
        // and the plugin that is there now is shown as what it is
        Assert.Equal(!retired, _sb.Manager.SignatureOf(_sb.Manager.Plugins().Single()) == "Not signed");
        Assert.Single(Asks(Mod("3.1", keys)));
        Assert.Empty(Asks(Mod("3.1", [Bob])));
    }

    string Changed(string version, MakerKey[] keys)
    {
        var dir = PluginFolder(version);
        File.WriteAllText(Path.Combine(dir, "TestTools.dll"), "another library " + version);
        var file = OutFile(".gdiplugin");
        PluginInfo.Pack(dir, file);
        if (keys.Length > 0) Signatures.Sign(file, keys);
        return file;
    }

    [Fact]
    public void Keys_without_a_version_are_taken_to_be_the_newest_versions()
    {
        Add(Mod("1.0", [Ann]));
        Add(Mod("3.0", [Ann]));
        var config = Config;
        config["keys"]![ModPlace]!.AsObject().Remove("version");
        File.WriteAllText(Path.Combine(_sb.Root, "home", "config.json"), config.ToJsonString());
        _sb.Restart();
        Add(Mod("2.0", [Bob]), true);
        Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));
        Add(Mod("4.0", [Bob]), true);
        Assert.Equal([Bob.Fingerprint], Remembered(ModPlace));
    }

    [Fact]
    public void A_mod_that_isnt_signed_isnt_bound_to_an_older_files_key()
    {
        Add(Mod("2.0", []));
        Assert.Contains("not newer", Add(Mod("1.0", [Bob])));
        Assert.Empty(Asks(Mod("2.1", [])));
        // nor after a yes that dropped the key
        Add(Plugin("1.0", Ann));
        Add(Plugin("2.0"), true);
        Add(Plugin("1.5", Bob));
        Assert.Empty(Remembered("plugin:test.tools"));
        Add(Plugin("2.1", Ann));
        Assert.Equal([Ann.Fingerprint], Remembered("plugin:test.tools"));
    }

    [Fact]
    public void A_no_stays_a_no_whatever_an_earlier_file_changed()
    {
        Add(Mod("1.0", [Ann]));
        var (old, evil) = (Mod("0.9", []), Mod("9.0", [Bob], content: "evil"));
        foreach (var files in new string[][] { [old, evil], [Zip(old, evil)] })
        {
            var (asked, _) = Drop(label => label.EndsWith("0.9"), files);
            Assert.Contains("“test.mod 9.0”", asked[^1]);
            Assert.DoesNotContain(_sb.Manager.VersionsOf(Sandbox.Key, "test.mod"), p => p.Manifest.Version.ToString() == "9.0");
            Assert.Equal([Ann.Fingerprint], Remembered(ModPlace));
        }
        // here the state does change between the two: the same file again would need no question any more, and the no still holds
        var unsigned = Mod("2.0", []);
        var drop = Drop(label => label.EndsWith("2.0"), evil, unsigned, evil);
        Assert.Equal(2, drop.Asked.Count);
        Assert.Contains("2.0", Assert.Single(drop.Added));
        Assert.Equal("2.0", InUse);
    }

    [Fact]
    public void A_question_that_only_comes_up_on_the_way_is_asked()
    {
        // nothing is known at first; the first file brings a key, and the second doesn't have it
        var (asked, added) = Drop(_ => true, Zip(Mod("1.0", [Ann]), Mod("1.1", [])));
        Assert.Contains("“test.mod 1.1”", Assert.Single(asked));
        Assert.Equal(2, added.Count);
    }

    /// <summary>A zip with these entries, in this order, signed as a whole.</summary>
    static void Entries(string file, params (string Name, string Text)[] entries)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
        foreach (var (name, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
    }

    [Theory]
    [InlineData("/TestTools.dll")]
    [InlineData("a//b.dll")]
    [InlineData("a\\b.dll")]
    [InlineData("/index.json", "index.json")]
    [InlineData("index.json", "index.json")]
    [InlineData("plugin.json")]
    [InlineData("PLUGIN.JSON")]
    [InlineData("testtools.dll")]
    [InlineData("../evil.dll")]
    [InlineData("a", "a/b.dll")]
    [InlineData(".hidden")]
    public void A_hostile_plugin_leaves_the_old_one_and_nothing_else(params string[] names)
    {
        Add(Plugin("1.0", Ann));
        var before = File.ReadAllText(Path.Combine(_sb.Manager.PluginsDir, "test.tools", "TestTools.dll"));
        var file = Plugin("1.1");
        Entries(file, [.. names.Select(n => (n, "evil"))]);
        Assert.Throws<GdimmException>(() => Add(file, true));
        Assert.Throws<GdimmException>(() => Drop(_ => true, file));
        _sb.Restart();
        Assert.Equal("1.0", _sb.Manager.Plugins().Single().Version.ToString());
        Assert.Equal(before, File.ReadAllText(Path.Combine(_sb.Manager.PluginsDir, "test.tools", "TestTools.dll")));
        Assert.Equal(["test.tools"], Directory.EnumerateFileSystemEntries(_sb.Manager.PluginsDir).Select(Path.GetFileName));
        Assert.Equal([Ann.Fingerprint], Remembered("plugin:test.tools"));
    }

    [Fact]
    public void Nothing_but_a_sentence_comes_out_of_a_hostile_mod()
    {
        foreach (var index in new[] { "{ \"files\": { \"files/a.dll\": { \"size\": \"x\" } } }", "{ \"files\": 5 }", "[", "{ \"files\": {}, \"files\": {} }", "{ \"files\": { \"files/a.dll\": { \"size\": 1e99 } } }" })
        {
            var file = Mod("1.0", []);
            Rewrite(file, "index.json", _ => index);
            Assert.Throws<GdimmException>(() => Add(file, true));
            Assert.Throws<GdimmException>(() => Drop(_ => true, file));
        }
        Assert.Empty(Directory.EnumerateFiles(_sb.Manager.ModsDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Every_common_form_of_a_private_key_is_found()
    {
        using var rsa = RSA.Create(2048);
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000);
        var pfx = certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12, "x");
        byte[][] keys =
        [
            Encoding.ASCII.GetBytes("Bag Attributes\n    localKeyID: 01\nKey Attributes: <No Attributes>\n" + pem),
            Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\r\n" + pem.Replace("\n", "\r\n")),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(pem)], Encoding.Unicode.GetBytes("x\n" + pem), [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(pem)],
            [.. new byte[5 << 20], .. Encoding.ASCII.GetBytes("\n" + pem)],
            Encoding.ASCII.GetBytes(rsa.ExportRSAPrivateKeyPem()), Encoding.ASCII.GetBytes(curve.ExportECPrivateKeyPem()), Encoding.ASCII.GetBytes(rsa.ExportEncryptedPkcs8PrivateKeyPem("x", pbe)),
            Encoding.ASCII.GetBytes("-----BEGIN RSA PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\n"),
            rsa.ExportPkcs8PrivateKey(), rsa.ExportRSAPrivateKey(), curve.ExportPkcs8PrivateKey(), curve.ExportECPrivateKey(), rsa.ExportEncryptedPkcs8PrivateKey("x", pbe), pfx,
        ];
        void Look(string name, byte[] data) => MakerKey.NotAmong("x", [(name, () => new MemoryStream(data))]);
        for (var i = 0; i < keys.Length; i++)
        {
            var data = keys[i];
            Assert.True(Record.Exception(() => Look("a.dat", data)) is GdimmException, $"key {i} was not found");
        }
        Assert.Throws<GdimmException>(() => Look("mine.PFX", [1]));

        // what is no private key: a certificate, a public key, a game's own .key file, a program that knows the words, a text about them
        foreach (var data in new[]
        {
            certificate.RawData, rsa.ExportSubjectPublicKeyInfo(), rsa.ExportRSAPublicKey(), curve.ExportSubjectPublicKeyInfo(), Encoding.ASCII.GetBytes(certificate.ExportCertificatePem()),
            Encoding.ASCII.GetBytes("KEY V1  \0\0"), Encoding.ASCII.GetBytes("\0-----BEGIN RSA PRIVATE KEY-----\0-----END RSA PRIVATE KEY-----\0"),
            Encoding.UTF8.GetBytes("It begins with\n-----BEGIN PRIVATE KEY-----\n…\n"), [],
        }) Look("chitin.key", data);

        // a finished file isn't signed with one in it either
        var file = Mod("1.0", []);
        Entries(file, ("notes.txt", pem));
        Assert.Contains("a private key in 'notes.txt'", Assert.Throws<GdimmException>(() => Signatures.Sign(file, [Ann])).Message);
        Assert.Equal("", Comment(file));
    }

    [Fact]
    public void Updates_that_were_left_out_show_in_the_exit_code()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sb.Root, "release")).FullName;
        string Feeding(string version)
        {
            var dir = PluginFolder(version);
            var json = File.ReadAllText(Path.Combine(dir, "plugin.json"));
            File.WriteAllText(Path.Combine(dir, "plugin.json"), json.Replace("\"assembly\"", $"\"updates\": {JsonValue.Create(Path.Combine(folder, "feed.json")).ToJsonString()}, \"assembly\""));
            var file = OutFile(".gdiplugin");
            PluginInfo.Pack(dir, file);
            return file;
        }
        Add(Feeding("1.0"));
        File.Copy(Feeding("1.1"), Path.Combine(folder, "next.gdiplugin"));
        Updates.WriteFeed(folder, null, null);
        Assert.Equal(0, Cli("", "--home", _sb.Manager.Home, "updates").Code);
        Assert.Equal(1, Cli("", "--home", _sb.Manager.Home, "updates", "--install").Code);
        Assert.Equal(0, Cli("", "--home", _sb.Manager.Home, "updates", "--install", "--trust-plugins").Code);
    }

    [Fact]
    public void Two_games_that_are_joined_dont_lend_each_other_their_keys()
    {
        Add(Mod("1.0", [Ann]));
        var config = Config;
        config["keys"]!["mod:steam:999999/test.mod"] = new JsonObject { ["version"] = "1.0", [Bob.Fingerprint] = "1.0" };
        File.WriteAllText(Path.Combine(_sb.Root, "home", "config.json"), config.ToJsonString());
        _sb.Restart();
        Assert.Empty(Asks(Mod("1.1", [Ann])));
        _sb.Manager.Remove(Sandbox.Key, "test.mod", "1.1");
        _sb.Manager.MarkSame(Sandbox.Key, "steam:999999");
        Assert.Single(Asks(Mod("1.1", [Ann])));
        Assert.Single(Asks(Mod("1.1", [Bob])));
    }

    // ---- for makers

    [Fact]
    public void A_folder_with_a_private_key_in_it_isnt_packed()
    {
        var pem = Anns.Pem;
        foreach (var text in new[] { pem, "\uFEFF\n" + pem, "-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n" })
        {
            var mod = _sb.ModFolder("test.mod", "1.0", CopyAll, Sandbox.Files(("files/a.dll", "a"), ("notes/mine.txt", text)));
            Assert.Contains("a private key in 'notes/mine.txt'", Assert.Throws<GdimmException>(() => Package.Pack(mod, OutFile(".gdimod"))).Message);
        }
        var plugin = PluginFolder("1.0");
        File.WriteAllText(Path.Combine(plugin, "key.pem"), pem);
        Assert.Contains("a private key in 'key.pem'", Assert.Throws<GdimmException>(() => PluginInfo.Pack(plugin, OutFile(".gdiplugin"))).Message);
        // a public one may be handed out
        File.WriteAllText(Path.Combine(plugin, "key.pem"), Ann.PublicPem);
        PluginInfo.Pack(plugin, OutFile(".gdiplugin"));
    }

    [Fact]
    public void Keygen_makes_a_key_once_and_for_its_owner_only()
    {
        var file = Path.Combine(_sb.Root, "settings", "gdimm", "maker-key.pem");
        var key = MakerKey.Make(file);
        var text = File.ReadAllText(file);
        Assert.Contains("nothing is written over it", Assert.Throws<GdimmException>(() => MakerKey.Make(file)).Message);
        Assert.Equal(text, File.ReadAllText(file));
        Assert.Equal(key.Fingerprint, MakerKey.Load(file).Fingerprint);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        Environment.SetEnvironmentVariable(MakerKey.Variable, file);
        try { Assert.Equal(key.Fingerprint, MakerKey.Load().Fingerprint); }
        finally { Environment.SetEnvironmentVariable(MakerKey.Variable, null); }
    }
}
