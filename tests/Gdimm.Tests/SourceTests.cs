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
