using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>The game's icon and banner: packed with mods and plugins, chosen by the player, and never part of what a mod is.</summary>
public class ArtTests
{
    const string Copy = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    /// <summary>As much of a PNG as says how big it is; the tail makes two of the same size different pictures.</summary>
    static byte[] Png(int width, int height, string tail = "")
    {
        var data = new byte[33];
        ((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R']).CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        return [.. data, .. Encoding.UTF8.GetBytes(tail)];
    }

    static byte[] Jpeg(int width, int height) =>
        [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 2, 0xFF, 0xFF, 0xDB, 0, 3, 9, 0xFF, 0xC2, 0, 11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 0, 0, 0];

    static string Game(string pictures) => Sandbox.GameJson.Replace(" }", pictures + " }");

    /// <summary>A mod folder like the sandbox makes, with pictures named in its "game".</summary>
    static string Folder(Sandbox sb, string id, string version, string pictures, params (string Path, byte[] Data)[] files)
    {
        var all = new Dictionary<string, byte[]> { ["files/" + id + ".dll"] = Encoding.UTF8.GetBytes(id) };
        foreach (var (path, data) in files) all[path] = data;
        var dir = sb.ModFolder(id, version, Copy, all);
        var json = Path.Combine(dir, "mod.json");
        File.WriteAllText(json, File.ReadAllText(json).Replace(Sandbox.GameJson, Game(pictures)));
        return dir;
    }

    const string Both = ", \"icon\": \"art/icon.png\", \"banner\": \"art/banner.jpg\"";

    static Package Add(Sandbox sb, string dir)
    {
        var file = Path.Combine(sb.Root, "out", Guid.NewGuid().ToString("N") + ".gdimod");
        var package = Package.Pack(dir, file);
        sb.Manager.Add(file);
        return package;
    }

    [Fact]
    public void Pictures_are_packed_and_read_back_and_are_not_part_of_the_build()
    {
        using var sb = new Sandbox();
        var bare = Package.Open(Folder(sb, "a.mod", "1.0.0", ""));
        var with = Add(sb, Folder(sb, "a.mod", "1.0.0", Both, ("art/icon.png", Png(128, 128)), ("art/banner.jpg", Jpeg(924, 348))));
        Assert.Equal(bare.ContentId, with.ContentId);
        Assert.Equal(["files/a.mod.dll"], with.Files.Keys);
        Assert.Equal(Png(128, 128), with.ReadFile("art/icon.png"));
        Assert.Equal((924, 348), ArtRules.Measure(with.ReadFile(with.Art[ArtKind.Banner].Path)));
        with.VerifyAll();

        // a manager from before pictures reads only "files": it must find the same build there
        using var zip = ZipFile.OpenRead(with.Location);
        using var reader = new StreamReader(zip.GetEntry("index.json")!.Open());
        var index = JsonNode.Parse(reader.ReadToEnd())!;
        Assert.Equal(["files/a.mod.dll"], index["files"]!.AsObject().Select(f => f.Key));
        Assert.Equal(["art/banner.jpg", "art/icon.png"], index["art"]!.AsObject().Select(f => f.Key));
    }

    [Fact]
    public void Pictures_dont_go_into_the_game()
    {
        using var sb = new Sandbox();
        Add(sb, Folder(sb, "a.mod", "1.0.0", Both, ("art/icon.png", Png(128, 128)), ("art/banner.jpg", Jpeg(924, 348))));
        sb.Apply("a.mod");
        Assert.Equal(["a.mod.dll", "game.exe"], sb.Snapshot().Keys.Order());
    }

    [Fact]
    public void A_picture_that_a_step_also_installs_is_still_installed_and_counted()
    {
        using var sb = new Sandbox();
        var one = Add(sb, Folder(sb, "a.mod", "1.0.0", ", \"icon\": \"files/logo.png\"", ("files/logo.png", Png(64, 64))));
        var other = Package.Open(Folder(sb, "a.mod", "1.0.0", ", \"icon\": \"files/logo.png\"", ("files/logo.png", Png(64, 64, "x"))));
        Assert.NotEqual(one.ContentId, other.ContentId);
        sb.Apply("a.mod");
        Assert.True(sb.Exists("logo.png"));
        Assert.Single(sb.Manager.ArtFor(Sandbox.Key, ArtKind.Icon));
    }

    [Theory]
    [InlineData("art/icon.png", "not in the package")]
    [InlineData("art/text.png", "not a PNG or JPEG")]
    [InlineData("art/huge.png", "4096")]
    [InlineData("art/heavy.png", "KB at most")]
    public void A_picture_that_cant_be_used_stops_the_packing(string path, string says)
    {
        using var sb = new Sandbox();
        var dir = Folder(sb, "a.mod", "1.0.0", $", \"icon\": \"{path}\"", ("art/text.png", "hello"u8.ToArray()), ("art/huge.png", Png(50000, 50000)), ("art/heavy.png", Png(128, 128, new string('x', 600 * 1024))));
        var e = Assert.Throws<GdimmException>(() => Package.Pack(dir, Path.Combine(sb.Root, "x.gdimod")));
        Assert.Contains(says, e.Message);
    }

    [Theory]
    [InlineData("../icon.png")]
    [InlineData("art/icon.svg")]
    public void A_picture_has_to_be_a_png_or_jpg_inside_the_package(string path)
    {
        using var sb = new Sandbox();
        var e = Assert.Throws<GdimmException>(() => Package.Open(Folder(sb, "a.mod", "1.0.0", $", \"icon\": \"{path}\"")));
        Assert.Contains("game.icon", e.Message);
    }

    [Fact]
    public void The_player_chooses_among_the_pictures_the_mods_bring()
    {
        using var sb = new Sandbox();
        Assert.Null(sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner));
        const string banner = ", \"banner\": \"b.png\"";
        Add(sb, Folder(sb, "a.mod", "1.0.0", banner, ("b.png", Png(924, 348, "rare"))));
        Add(sb, Folder(sb, "b.mod", "1.0.0", banner, ("b.png", Png(924, 348, "usual"))));
        Add(sb, Folder(sb, "c.mod", "1.0.0", banner, ("b.png", Png(924, 348, "usual"))));

        var all = sb.Manager.ArtFor(Sandbox.Key, ArtKind.Banner);
        Assert.Equal(2, all.Count);
        Assert.Equal(["b.mod", "c.mod"], all[0].Ids);      // the one most mods bring is first, and is used
        Assert.Equal(all[0].Sha256, sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner)!.Sha256);
        Assert.False(sb.Manager.ArtIsChosen(Sandbox.Key, ArtKind.Banner));

        sb.Manager.ChooseArt(Sandbox.Key, ArtKind.Banner, all[1]);
        sb.Restart();
        Assert.True(sb.Manager.ArtIsChosen(Sandbox.Key, ArtKind.Banner));
        Assert.Equal(Png(924, 348, "rare"), sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner)!.Read());

        // the mod it came from has a new picture in its next version: the choice follows
        Add(sb, Folder(sb, "a.mod", "1.1.0", banner, ("b.png", Png(924, 348, "newer"))));
        Assert.Equal(Png(924, 348, "newer"), sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner)!.Read());

        sb.Manager.ChooseArt(Sandbox.Key, ArtKind.Banner, null);
        Assert.Null(sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner));
        sb.Manager.ResetArt(Sandbox.Key, ArtKind.Banner);
        Assert.Equal(["b.mod", "c.mod"], sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner)!.Ids);

        // the chosen one goes away with its mod: back to what there is
        sb.Manager.ChooseArt(Sandbox.Key, ArtKind.Banner, sb.Manager.ArtFor(Sandbox.Key, ArtKind.Banner)[1]);
        sb.Manager.Remove(Sandbox.Key, "a.mod");
        Assert.Equal(["b.mod", "c.mod"], sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Banner)!.Ids);
    }

    [Fact]
    public void A_plugin_brings_pictures_too()
    {
        using var sb = new Sandbox();
        string Plugin(string icon)
        {
            var dir = Path.Combine(sb.Root, "plugin-" + icon);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
                { "format": "gdimm-plugin-1", "id": "a.plugin", "name": "P", "version": "1.0.0", "game": {{Game(", \"icon\": \"icon.png\"")}}, "assembly": "P.dll", "type": "P" }
                """);
            File.WriteAllText(Path.Combine(dir, "P.dll"), "code");
            File.WriteAllBytes(Path.Combine(dir, "icon.png"), Png(128, 128, icon));
            var file = Path.Combine(sb.Root, icon + ".gdiplugin");
            PluginInfo.Pack(dir, file);
            return file;
        }
        Assert.Equal(PluginInfo.Open(Plugin("one")).ContentId, PluginInfo.Open(Plugin("two")).ContentId);
        sb.Manager.Add(Plugin("one"));
        Assert.Equal(Png(128, 128, "one"), sb.Manager.ArtInUse(Sandbox.Key, ArtKind.Icon)!.Read());
    }

    [Fact]
    public void Advice_is_about_shape_and_size()
    {
        Assert.Null(ArtRules.Advice(ArtKind.Icon, Png(128, 128)));
        Assert.Contains("not square", ArtRules.Advice(ArtKind.Icon, Png(128, 100)));
        Assert.Null(ArtRules.Advice(ArtKind.Banner, Jpeg(924, 348)));
        Assert.Null(ArtRules.Advice(ArtKind.Banner, Jpeg(460, 215)));      // Steam's header: a little is cut off, which is fine
        Assert.Contains("cut off", ArtRules.Advice(ArtKind.Banner, Jpeg(600, 900)));
        Assert.Contains("only 231", ArtRules.Advice(ArtKind.Banner, Jpeg(231, 87)));
    }

    [Fact]
    public void There_is_a_fingerprint_for_all_mods_and_one_for_those_everyone_needs()
    {
        var none = new Dictionary<string, string>();
        var sim = new AppliedMod("sim.mod", "Sim", "1.0.0", "aaaaaaaa", Multiplayer.Everyone, none);
        var ui = new AppliedMod("ui.mod", "UI", "1.0.0", "bbbbbbbb", Multiplayer.Local, none);
        var host = new AppliedMod("host.mod", "Host", "1.0.0", "cccccccc", Multiplayer.Host, none);
        Assert.Equal(Fingerprint.Vanilla, Fingerprint.OfAll([]));
        Assert.NotEqual(Fingerprint.Vanilla, Fingerprint.OfAll([ui]));
        Assert.Equal(Fingerprint.Of([sim]), Fingerprint.OfAll([sim]));      // one set of mods, one code
        Assert.NotEqual(Fingerprint.OfAll([sim]), Fingerprint.OfAll([sim, host]));
        Assert.Equal(Fingerprint.OfAll([ui, sim, host]), Fingerprint.OfAll([host, sim, ui]));

        var reported = Fingerprint.ParseReport(Fingerprint.Report("Game", [sim, ui]))!;
        Assert.Equal((Fingerprint.Of([sim]), Fingerprint.OfAll([sim, ui])), (reported.Fingerprint, reported.All));
        Assert.Null(Fingerprint.ParseReport("GDIMM 0.3.1 | Game | fingerprint 4F62-58BE\n+ a.mod 1.0.0 [aaaaaaaa]  (A)\n")!.All);
    }

    [Fact]
    public void The_same_build_under_another_version_number_is_no_difference()
    {
        var none = new Dictionary<string, string>();
        AppliedMod[] mine = [new("sim.mod", "Sim", "1.0.0", "aaaaaaaa", Multiplayer.Everyone, none)];
        AppliedMod[] theirs = [mine[0] with { Version = "1.0.0.1" }];
        Assert.Empty(Fingerprint.Compare(mine, Fingerprint.ParseReport(Fingerprint.Report("Game", theirs))!));
    }
}
