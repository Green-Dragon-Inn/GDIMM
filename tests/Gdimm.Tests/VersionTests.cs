using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Which versions of a mod stay on the PC, and which are let go when there is no room for them.</summary>
public class VersionTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string Id = "a.mod";

    /// <summary>Builds a version (each is about 20 KB, and none packs smaller) and adds it. Returns what the manager said.</summary>
    static string Add(Sandbox sb, string version, string id = Id)
    {
        var data = new byte[20_000];
        new Random((id + version).Sum(c => c) * 31 + version[^1]).NextBytes(data);
        var file = Path.Combine(sb.Root, $"{id}-{version}-{Guid.NewGuid():N}.gdimod");
        Package.Pack(sb.ModFolder(id, version, CopyAll, new() { ["files/" + id + ".dll"] = data }), file);
        return sb.Manager.Add(file).Single().Message;
    }

    /// <summary>A sandbox whose game is found, with versions that were added while everything was kept.</summary>
    static Sandbox With(params string[] versions)
    {
        var sb = new Sandbox();
        sb.Manager.SetVersionLimit(OlderVersions.Limits.Single(l => l.Bytes is null));
        foreach (var version in versions) Add(sb, version);
        if (versions.Length > 0) _ = sb.Game;
        return sb;
    }

    static string[] Versions(Sandbox sb, string id = Id) => [.. sb.Manager.VersionsOf(Sandbox.Key, id).Select(p => p.Manifest.Version.ToString())];
    static long SizeOf(Sandbox sb, string version) => new FileInfo(sb.Manager.VersionsOf(Sandbox.Key, Id).Single(p => p.Manifest.Version.ToString() == version).Location).Length;

    [Fact]
    public void In_use_newest_previous_and_pinned_stay_and_the_oldest_go_first()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0", "1.3.0", "1.4.0", "1.5.0", "1.6.0");
        sb.Manager.UseVersion(Sandbox.Key, Id, "1.1.0");
        sb.Manager.SetPinned(Sandbox.Key, Id, "1.0.0", true);
        var why = sb.Manager.JudgeVersions(sb.Game, Id).ToDictionary(v => v.Version, v => string.Join(", ", v.Why));
        Assert.Equal("newest", why["1.6.0"]);
        Assert.Equal("previous", why["1.5.0"]);
        Assert.Equal("in use", why["1.1.0"]);
        Assert.Equal("pinned", why["1.0.0"]);
        Assert.Equal("", why["1.3.0"]);

        // exactly as much as the limit is not too much; one byte more is, and then one goes: the oldest
        var room = SizeOf(sb, "1.2.0") + SizeOf(sb, "1.3.0") + SizeOf(sb, "1.4.0");
        sb.Manager.TestLimit = room;
        Assert.Empty(sb.Manager.LookForOlder().Going);
        sb.Manager.TestLimit = room - 1;
        var scan = sb.Manager.LookForOlder();
        Assert.Equal(["1.2.0"], scan.Going.Select(v => v.Version));
        Assert.Equal(room, scan.Room);
        sb.Manager.CleanUp(scan);
        Assert.Equal(["1.6.0", "1.5.0", "1.4.0", "1.3.0", "1.1.0", "1.0.0"], Versions(sb));
        Assert.Equal("1.1.0", sb.Manager.Library().Single().Manifest.Version.ToString());
    }

    [Fact]
    public void Adding_a_version_lets_go_of_older_ones_and_says_so()
    {
        using var sb = With("1.0.0", "1.0.1", "1.0.2", "1.0.3");
        sb.Manager.TestLimit = SizeOf(sb, "1.0.2");
        var freed = ByteSize.Of(SizeOf(sb, "1.0.0") + SizeOf(sb, "1.0.1"));
        var said = Add(sb, "1.0.4");
        Assert.Equal(["1.0.4", "1.0.3", "1.0.2"], Versions(sb));
        Assert.Contains("1.0.3 is kept, in case you want to go back.", said);
        Assert.EndsWith($"Let go of 2 older versions (1.0.0, 1.0.1), {freed}. Settings has the limit for older versions.", said);
        sb.Manager.TestLimit = 0;
        Assert.DoesNotContain("Let go", Add(sb, "1.0.4"));      // the same file again: nothing was added
    }

    [Fact]
    public void The_message_does_not_promise_a_version_that_was_let_go()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        sb.Manager.UseVersion(Sandbox.Key, Id, "1.0.0");
        sb.Manager.TestLimit = 0;
        var said = Add(sb, "1.3.0");
        Assert.Equal(["1.3.0", "1.2.0"], Versions(sb));
        Assert.DoesNotContain("is kept", said);
        Assert.Contains("(1.0.0, 1.1.0)", said);
    }

    [Fact]
    public void The_limit_is_an_option_from_none_to_everything()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        Assert.Null(sb.Manager.VersionLimit.Bytes);
        Assert.DoesNotContain("Let go", Add(sb, "1.3.0"));
        Assert.Equal(4, Versions(sb).Length);
        Assert.Empty(sb.Manager.LookForOlder().Going);

        sb.Manager.SetVersionLimit(OlderVersions.Limits.Single(l => l.Bytes == 0));
        sb.Restart();
        Assert.Equal("None", sb.Manager.VersionLimit.Label);
        Assert.Equal(4, Versions(sb).Length);      // a new start, or another limit, lets go of nothing by itself
        Add(sb, "1.4.0");
        Assert.Equal(["1.4.0", "1.3.0"], Versions(sb));

        using var fresh = new Sandbox();
        Assert.Equal(500L << 20, fresh.Manager.VersionLimit.Bytes);
    }

    [Fact]
    public void A_pin_holds_over_the_limit_and_goes_only_by_hand()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        sb.Manager.SetPinned(Sandbox.Key, Id, "1.0.0", true);
        sb.Restart();
        sb.Manager.TestLimit = 0;
        Add(sb, "1.3.0");
        Assert.Equal(["1.3.0", "1.2.0", "1.0.0"], Versions(sb));

        sb.Manager.SetPinned(Sandbox.Key, Id, "1.0.0", false);
        Assert.Equal(["1.0.0"], sb.Manager.LookForOlder().Going.Select(v => v.Version));
        sb.Manager.SetPinned(Sandbox.Key, Id, "1.0.0", true);
        sb.Manager.Remove(Sandbox.Key, Id, "1.0.0");
        Assert.Empty(sb.Manager.Pinned(Sandbox.Key, Id));      // the pin goes with the version
        Assert.Contains("no version 9.9.9", Assert.Throws<GdimmException>(() => sb.Manager.SetPinned(Sandbox.Key, Id, "9.9.9", true)).Message);
    }

    [Fact]
    public void The_version_in_the_game_is_never_let_go()
    {
        using var sb = With("1.0.0");
        sb.Apply(Id);
        Add(sb, "1.1.0");
        Add(sb, "1.2.0");
        sb.Manager.TestLimit = 0;
        Add(sb, "1.3.0");
        Assert.Equal(["1.3.0", "1.2.0", "1.0.0"], Versions(sb));
        Assert.Equal(["in the game"], sb.Manager.JudgeVersions(sb.Game, Id).Last().Why);

        // out of the game it is an older version like any other
        sb.Apply(Id);
        Assert.Equal(["1.0.0"], sb.Manager.LookForOlder().Going.Select(v => v.Version));
    }

    [Fact]
    public void Nothing_goes_when_what_is_in_the_game_cannot_be_known()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        sb.Manager.TestLimit = 0;
        Directory.Move(sb.GameDir, sb.GameDir + "-away");
        Add(sb, "1.3.0");
        Assert.Equal(4, Versions(sb).Length);
        var scan = sb.Manager.LookForOlder();
        Assert.Empty(scan.Going);
        Assert.Equal(["Test Game"], scan.LeftAlone);
        Assert.Equal(2, scan.Older.Count);
    }

    [Fact]
    public void Cleaning_up_goes_through_every_mod_and_only_takes_what_was_asked_about()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        foreach (var version in new[] { "1.0.0", "1.1.0", "1.2.0", "1.3.0" }) Add(sb, version, "b.mod");
        Add(sb, "1.0.0", "c.mod");
        sb.Manager.TestLimit = 0;
        var scan = sb.Manager.LookForOlder();
        Assert.StartsWith("3 versions of 2 mods, ", scan.Summary());
        Assert.Equal(2, scan.Lines().Count);

        // chosen between the question and the answer: it stays
        sb.Manager.UseVersion(Sandbox.Key, "b.mod", "1.0.0");
        var letGo = sb.Manager.CleanUp(scan);
        Assert.Equal(2, letGo.Gone.Count);
        Assert.Equal(["1.2.0", "1.1.0"], Versions(sb));
        Assert.Equal(["1.3.0", "1.2.0", "1.0.0"], Versions(sb, "b.mod"));
        Assert.Equal(["1.0.0"], Versions(sb, "c.mod"));
    }

    [Fact]
    public void A_file_that_cannot_be_deleted_is_skipped_and_named()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;      // there a folder can't be closed this way
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        var shut = Path.Combine(sb.Manager.ModsDir, "shut");
        Directory.CreateDirectory(shut);
        File.Move(sb.Manager.VersionsOf(Sandbox.Key, Id)[^1].Location, Path.Combine(shut, "old.gdimod"));
        sb.Manager.Refresh();
        sb.Manager.TestLimit = 0;
        File.SetUnixFileMode(shut, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var said = Add(sb, "1.3.0");
            Assert.Contains("Let go of 1 older version (1.1.0)", said);
            Assert.Contains("Couldn't delete 1.0.0", said);
            Assert.Equal(["1.3.0", "1.2.0", "1.0.0"], Versions(sb));
        }
        finally
        {
            File.SetUnixFileMode(shut, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Test_builds_of_one_number_are_as_old_as_their_files()
    {
        // their labels are made from their contents, so the alphabet says nothing about which came first
        using var sb = With("1.0.0-dev.cccc", "1.0.0-dev.aaaa", "1.0.0-dev.bbbb");
        var minutes = 0;
        foreach (var label in new[] { "cccc", "aaaa", "bbbb" })
            File.SetLastWriteTimeUtc(sb.Manager.VersionsOf(Sandbox.Key, Id).Single(p => p.Manifest.Version.Label == "dev." + label).Location, new DateTime(2026, 1, 1, 0, minutes++, 0, DateTimeKind.Utc));
        Assert.Equal(["1.0.0-dev.bbbb", "1.0.0-dev.aaaa", "1.0.0-dev.cccc"], Versions(sb));
        sb.Manager.TestLimit = 0;
        Add(sb, "1.0.0-dev.0000");
        Assert.Equal(["1.0.0-dev.0000", "1.0.0-dev.bbbb"], Versions(sb));
        Add(sb, "1.0.0");
        Assert.Equal(["1.0.0", "1.0.0-dev.0000"], Versions(sb));
    }

    [Fact]
    public void A_config_file_without_pins_loads_and_pins_follow_a_game_under_another_id()
    {
        using var sb = With("1.0.0", "1.1.0", "1.2.0");
        var config = Path.Combine(sb.Manager.Home, "config.json");
        File.WriteAllText(config, """{ "games": { "game:testgame": { "enabled": ["a.mod"], "use": { "a.mod": "1.1.0" } } } }""");
        sb.Restart();
        Assert.Empty(sb.Manager.Pinned(Sandbox.Key, Id));
        Assert.Equal("1.1.0", sb.Manager.Library().Single().Manifest.Version.ToString());
        sb.Manager.SetPinned(Sandbox.Key, Id, "1.0.0", true);

        // the two ids turn out to be one game: the pin and the version in use come along, asked for by either id
        Assert.Equal("game:another", sb.Manager.MarkSame("game:another", Sandbox.Key));
        sb.Restart();
        Assert.Equal(["1.0.0"], sb.Manager.Pinned(Sandbox.Key, Id).Select(v => v.ToString()));
        Assert.Equal(["1.0.0"], sb.Manager.Pinned("game:another", Id).Select(v => v.ToString()));
        Assert.Equal("1.1.0", sb.Manager.Library().Single().Manifest.Version.ToString());
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(config))!["games"]!["game:another"]!["keep"]);
    }
}
