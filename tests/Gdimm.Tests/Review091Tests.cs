using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the review of 0.9.1 found, each as it was done.</summary>
public class Review091Tests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    static string Ini(string key, string value) => $$"""[ { "op": "ini", "file": "{game}/b.cfg", "set": { "": { "{{key}}": "{{value}}" } } } ]""";

    [Fact]
    public void A_mods_value_doesnt_stay_in_the_players_file_when_another_mod_replaced_it_in_between()
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", "k1=own\nk2=own\n");
        sb.AddMod("t.mod", "1.0.0", Ini("k1", "MOD"));
        sb.AddMod("r.mod", "1.0.0", CopyAll, Sandbox.Files(("files/b.cfg", "whole\n")));
        sb.Apply("t.mod");
        sb.Write("b.cfg", "k1=MOD\nk2=mine\n");      // the player, in another line
        sb.Apply("t.mod");
        sb.Apply("r.mod");
        sb.Apply("t.mod");
        sb.Apply();
        Assert.Equal("k1=own\nk2=mine\n", sb.Read("b.cfg"));
    }

    [Theory]
    [InlineData("# a file of BepInEx\nGreeting = Hello #1 fan\n", "Hi", "Greeting = Hi\n")]
    [InlineData("Binds = W ; S\n", "X", "Binds = X\n")]
    [InlineData("// notes\nArgs = -a //b\n", "-c", "Args = -c\n")]
    [InlineData("; notes\nSpeed = 1 ; slow\n", "2", "Speed = 2 ; slow\n")]
    public void Only_a_real_comment_stays_behind_a_value(string file, string value, string line)
    {
        using var sb = new Sandbox();
        sb.Write("b.cfg", file);
        var key = line[..line.IndexOf(' ')];
        sb.AddMod("t.mod", "1.0.0", Ini(key, value));
        sb.Apply("t.mod");
        Assert.EndsWith(line, sb.Read("b.cfg"));
        sb.Apply();
        Assert.Equal(file, sb.Read("b.cfg"));
    }

    [Theory]
    [InlineData("110", "110.000000", true)]
    [InlineData("-1.50", "-1.5", true)]
    [InlineData("true", "True", true)]
    [InlineData("\"x y\"", "x y", true)]
    [InlineData("76561198000000001", "76561198000000002", false)]
    [InlineData("1e3", "1000", false)]
    [InlineData("007", "7", false)]
    [InlineData("0.5", "0.50", true)]
    public void Numbers_are_the_same_only_when_they_are(string a, string b, bool same) => Assert.Equal(same, IniEditor.SameValue(a, b));

    [Fact]
    public void A_choice_says_which_earlier_one_it_turns_round()
    {
        Assert.Equal(["b"], Ranking.Passed(["a", "b", "w"], "w", ["a", "n"]));
        Assert.Equal(["w", "a", "n", "b"], Ranking.Raise(["a", "b", "w"], "w", ["a", "n"]));
        Assert.Empty(Ranking.Passed(["a", "b", "w"], "a", ["b", "w"]));
        Assert.Empty(Ranking.Passed(["a", "b"], "w", ["b"]));
    }

    [Fact]
    public void A_file_is_read_to_the_size_the_package_says_and_no_further()
    {
        using var sb = new Sandbox();
        var package = sb.AddMod("big.mod", "1.0.0", CopyAll, Sandbox.Files(("files/lib.dll", "small"), ("files/none.dll", "")));
        Assert.Equal("small", System.Text.Encoding.UTF8.GetString(package.ReadFile("files/lib.dll")));
        Assert.Empty(package.ReadFile("files/none.dll"));
    }
}
