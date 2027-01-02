using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the fourth review of 0.9.5 found: a link in the game's folder that leads out of it.</summary>
public class Review095dTests
{
    static readonly byte[] Elf = [0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0x3e, 0];
    const string Copy = """[ { "op": "copy", "from": "files", "to": "{game}/Mods", "executable": true } ]""";

    [Fact]
    public void A_mods_program_doesnt_go_through_a_link_out_of_the_games_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var outside = Path.Combine(sb.Root, "another game");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(sb.PathOf("Mods"), outside);
        sb.AddMod("a.loader", "1.0.0", Copy, new() { ["files/loader.so"] = Elf });
        var plan = sb.PlanFor("a.loader");
        Assert.False(plan.CanApply);
        Assert.Contains("a link that leads out of the game's folder", Assert.Single(plan.Blocking).Message);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void Data_goes_through_the_players_link_and_comes_out_again_and_nothing_there_can_run()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        var outside = Path.Combine(sb.Root, "other disk");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(sb.PathOf("Mods"), outside);
        sb.AddMod("a.data", "1.0.0", Copy, Sandbox.Files(("files/map.txt", "a map")));
        sb.Apply("a.data");
        var there = Path.Combine(outside, "map.txt");
        Assert.Equal("a map", File.ReadAllText(there));
        Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(there) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute));
        sb.Apply();
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void In_a_real_folder_of_the_game_a_mods_program_goes_in_and_can_run()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.loader", "1.0.0", Copy, new() { ["files/loader.so"] = Elf });
        sb.Apply("a.loader");
        Assert.NotEqual((UnixFileMode)0, File.GetUnixFileMode(sb.PathOf("Mods/loader.so")) & UnixFileMode.UserExecute);
    }
}
