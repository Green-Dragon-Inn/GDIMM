using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Where a mod came from is asked for its newer versions: that must not be something another address can take over.</summary>
public class SourceTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    static string Packed(Sandbox sb, string id, string version, string text, string? otherGame = null)
    {
        var folder = sb.ModFolder(id, version, CopyAll, Sandbox.Files(("files/a.txt", text)));
        var manifest = Path.Combine(folder, "mod.json");
        if (otherGame is not null) File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, $$"""{ "id": "{{otherGame}}", "name": "Another Game", "probe": "other.exe" }"""));
        var file = Path.Combine(sb.Root, $"{id}-{version}-{otherGame ?? "test"}.gdimod");
        Package.Pack(folder, file);
        return file;
    }

    [Fact]
    public void A_mod_of_the_same_id_for_another_game_has_a_source_of_its_own()
    {
        using var sb = new Sandbox();
        var theirs = sb.Manager.Add(Packed(sb, "cool.fix", "1.0.0", "maker B's")).Single();                       // from a file: no source
        var other = sb.Manager.Add(Packed(sb, "cool.fix", "1.0.0", "somebody else's", otherGame: "othergame")).Single();
        sb.Manager.RememberSource(other, "https://example.org/feed.json");
        Assert.Equal("https://example.org/feed.json", sb.Manager.SourceOf("mod", "cool.fix", other.GameKey));
        Assert.Null(sb.Manager.SourceOf("mod", "cool.fix", theirs.GameKey));
        // and taking the one out leaves the other's alone
        sb.Manager.RememberSource(theirs, "https://maker-b.example/feed.json");
        sb.Manager.Remove(other.GameKey, "cool.fix");
        Assert.Equal("https://maker-b.example/feed.json", sb.Manager.SourceOf("mod", "cool.fix", theirs.GameKey));
    }

    [Fact]
    public void Another_address_that_brings_what_is_there_already_does_not_become_its_source()
    {
        using var sb = new Sandbox();
        var file = Packed(sb, "a.mod", "1.0.0", "a");
        var first = sb.Manager.Add(file).Single();
        Assert.True(first.New);
        Assert.Null(sb.Manager.RememberSource(first, "https://first.example/feed.json"));

        // the very same file, mirrored somewhere else
        var again = sb.Manager.Add(file).Single();
        Assert.False(again.New);
        Assert.Contains("first.example", sb.Manager.RememberSource(again, "https://mirror.example/feed.json"));
        Assert.Equal("https://first.example/feed.json", sb.Manager.SourceOf("mod", "a.mod", first.GameKey));

        // a newer version from there doesn't take the source over either, and the player is told where it is still looked for
        var newer = sb.Manager.Add(Packed(sb, "a.mod", "1.1.0", "b")).Single();
        Assert.Contains("first.example", sb.Manager.RememberSource(newer, "https://mirror.example/feed.json"));
        Assert.Equal("https://first.example/feed.json", sb.Manager.SourceOf("mod", "a.mod", first.GameKey));
    }

    [Fact]
    public void A_file_that_was_there_already_is_not_given_a_source_it_never_had()
    {
        using var sb = new Sandbox();
        var file = Packed(sb, "a.mod", "1.0.0", "a");
        sb.Manager.Add(file);
        sb.Manager.RememberSource(sb.Manager.Add(file).Single(), "https://mirror.example/feed.json");
        Assert.Null(sb.Manager.SourceOf("mod", "a.mod", Sandbox.Key));
    }

    [Theory]
    [InlineData("ok.id\n")]
    [InlineData("ok.id\r\n")]
    public void An_id_ends_where_it_ends(string id) => Assert.False(Manifest.IdPattern.IsMatch(id));

    [Fact]
    public void A_name_is_cleaned_of_what_would_garble_a_line()
    {
        Assert.Equal("Nice Mod", Manifest.Clean("  Ni\u0007ce \u202EMod\n"));
        Assert.Equal(101, Manifest.Clean(new string('x', 500)).Length);
    }
}

/// <summary>From the second review of signing: the same id under another game's name, a version that is gone, a plugin left aside.</summary>
public class SigningReviewTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    static string Packed(Sandbox sb, string version, string text, MakerKey? key, string? otherGame = null)
    {
        var folder = sb.ModFolder("test.mod", version, CopyAll, Sandbox.Files(("files/a.txt", text)));
        var manifest = Path.Combine(folder, "mod.json");
        // another name for a game, with a way to the same folder: the manager takes the two for one
        if (otherGame is not null) File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson,
            $$"""{ "id": "{{otherGame}}", "name": "Test Game", "probe": "game.exe", "look_in": ["{{sb.GameDir.Replace("\\", "/")}}"] }"""));
        var file = Path.Combine(sb.Root, $"test.mod-{version}-{otherGame ?? "own"}.gdimod");
        Package.Pack(folder, file);
        if (key is not null) Signatures.Sign(file, [key]);
        return file;
    }

    [Fact]
    public void A_file_with_a_signed_mods_id_under_another_name_for_the_game_is_asked_about()
    {
        using var sb = new Sandbox();
        var maker = MakerKey.Make(Path.Combine(sb.Root, "maker.pem"));
        sb.Manager.Add(Packed(sb, "3.0.0", "the real one", maker), _ => true);
        var evil = Packed(sb, "9.0.0", "somebody else's", null, otherGame: "aaa");
        OtherSigner? asked = null;
        Assert.Empty(sb.Manager.Add(evil, other => { asked = other; return false; }));
        Assert.NotNull(asked);
        Assert.Contains("another game", asked!.Question);
        // and the automatic ways never answer it
        Assert.Throws<GdimmException>(() => sb.Manager.Add(evil));
        Assert.Equal("3.0.0", sb.Manager.ModsFor(Sandbox.Key).Single(p => p.Manifest.Id == "test.mod").Manifest.Version.ToString());
    }

    [Fact]
    public void A_mod_of_the_same_id_for_another_game_with_the_same_key_is_not_asked_about()
    {
        using var sb = new Sandbox();
        var maker = MakerKey.Make(Path.Combine(sb.Root, "maker.pem"));
        sb.Manager.Add(Packed(sb, "3.0.0", "one", maker), _ => true);
        var asked = false;
        Assert.NotEmpty(sb.Manager.Add(Packed(sb, "1.0.0", "the same maker's, for another game", maker, otherGame: "zzz"), _ => { asked = true; return false; }));
        Assert.False(asked);
    }

    [Fact]
    public void When_the_version_the_keys_came_from_is_removed_the_newest_that_is_left_stands_for_it()
    {
        using var sb = new Sandbox();
        var (maker, other) = (MakerKey.Make(Path.Combine(sb.Root, "maker.pem")), MakerKey.Make(Path.Combine(sb.Root, "other.pem")));
        sb.Manager.Add(Packed(sb, "3.0.0", "real", maker), _ => true);
        sb.Manager.Add(Packed(sb, "999999999.9.0", "a wrong file, taken once", other), _ => true);
        sb.Manager.Remove(Sandbox.Key, "test.mod", "999999999.9.0");
        // a version after 3.0.0 is "newer" again, so a yes to it counts, and one with a remembered key needs none
        var asked = 0;
        Assert.NotEmpty(sb.Manager.Add(Packed(sb, "3.1.0", "wrong again", other), _ => { asked++; return true; }));
        Assert.Equal(0, asked);
        Assert.NotEmpty(sb.Manager.Add(Packed(sb, "3.2.0", "real", maker), _ => { asked++; return true; }));
        Assert.Equal(1, asked);
        Assert.Empty(sb.Manager.Add(Packed(sb, "3.3.0", "wrong", other), _ => false));
    }
}
