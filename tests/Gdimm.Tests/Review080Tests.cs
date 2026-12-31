using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What the review of 0.8.0 found, each as the case it was found with.</summary>
public class Review080Tests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    [Fact]
    public void A_plan_made_before_somebody_else_applied_is_not_carried_out()
    {
        using var sb = new Sandbox();
        sb.Write("s.ini", "[S]\nk=0\n");
        sb.AddMod("a.one", "1.0.0", """[ { "op": "ini", "file": "{game}/s.ini", "set": { "S": { "k": "1" } } } ]""");
        sb.AddMod("b.two", "1.0.0", """[ { "op": "ini", "file": "{game}/s.ini", "set": { "S": { "z": "2" } } } ]""");
        var early = sb.PlanFor("b.two");      // worked out against the game without mods
        sb.Apply("a.one");                    // ... and then another manager applied
        Assert.Contains("since this was worked out", Assert.Throws<GdimmException>(() => sb.Manager.Apply(early)).Message);
        Assert.Equal("[S]\nk=1\n", sb.Read("s.ini"));
        sb.Apply();
        Assert.Equal("[S]\nk=0\n", sb.Read("s.ini"));
        Assert.False(Directory.Exists(sb.PathOf(".gdimm")));
    }

    [Fact]
    public void A_line_that_two_steps_ask_for_is_on_record_once_and_the_players_own_stays()
    {
        using var sb = new Sandbox();
        sb.Write("e.ini", "[Mine]\nA=1\n[Last]\nX=1\n");
        // without a section the line goes to the end of the file, which is inside [Last]; the second step finds it there
        sb.AddMod("a.mod", "1.0.0", """
            [ { "op": "lines", "file": "{game}/e.ini", "add": ["+Path=a"] },
              { "op": "lines", "file": "{game}/e.ini", "section": "Last", "add": ["+Path=a"] } ]
            """);
        sb.Apply("a.mod");
        Assert.Equal("[Mine]\nA=1\n[Last]\nX=1\n+Path=a\n", sb.Read("e.ini"));
        sb.Write("e.ini", "[Mine]\nA=1\n+Path=a\n[Last]\nX=1\n+Path=a\n");      // the player wants it in their own section too
        sb.Apply();
        Assert.Equal("[Mine]\nA=1\n+Path=a\n[Last]\nX=1\n", sb.Read("e.ini"));
    }

    [Fact]
    public void The_same_files_give_the_same_code_wherever_a_second_winner_stands()
    {
        string CodeWith(params string[] ranking)
        {
            using var sb = new Sandbox();
            sb.AddMod("w.mod", "1.0.0", CopyAll, Sandbox.Files(("files/x.txt", "ours")));
            sb.AddMod("s.mod", "1.0.0", CopyAll, Sandbox.Files(("files/x.txt", "ours")));
            sb.AddMod("l.mod", "1.0.0", CopyAll, Sandbox.Files(("files/x.txt", "theirs")));
            for (var i = 1; i < ranking.Length; i++) sb.Manager.RankOver(Sandbox.Key, ranking[i - 1], ranking[i]);
            Assert.Equal(ranking, sb.Manager.Ranking(Sandbox.Key));
            sb.Apply("w.mod", "s.mod", "l.mod");
            Assert.Equal("ours", sb.Read("x.txt"));
            return Fingerprint.OfAll(sb.State.Applied);
        }
        Assert.Equal(CodeWith("w.mod", "s.mod", "l.mod"), CodeWith("w.mod", "l.mod", "s.mod"));
    }

    [Fact]
    public void A_file_that_is_the_mods_own_already_is_not_another_version_of_the_game()
    {
        using var sb = new Sandbox();
        sb.Write("new.txt", "the mod's");      // put there by hand, or the records were lost
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files/new.txt", "to": "{game}/new.txt", "expect": ["absent"] } ]""", Sandbox.Files(("files/new.txt", "the mod's")));
        Assert.True(sb.PlanFor("a.mod").CanApply);
        sb.Write("new.txt", "something else");
        Assert.False(sb.PlanFor("a.mod").CanApply);
    }

    [Theory]
    [InlineData("""[ { "op": "copy", "from": "files/a.txt", "to": "{game}/a.txt", "expect": ["absent"] } ]""", "", "0.8.0")]
    [InlineData("""[ { "op": "lines", "file": "{game}/l.txt", "add": ["x"] } ]""", "", "0.8.0")]
    [InlineData("""[ { "op": "copy", "from": "files", "to": "{game}" } ]""", "\"overrides\": [\"b.mod\"], ", "0.8.0")]
    [InlineData("""[ { "op": "copy", "from": "files", "to": "{game}", "executable": true } ]""", "", "0.7.0")]
    public void What_an_older_manager_would_pass_over_has_to_come_with_min_manager(string install, string more, string since)
    {
        using var sb = new Sandbox();
        var files = Sandbox.Files(("files/a.txt", "a"));
        var refused = Assert.Throws<GdimmException>(() => sb.AddMod("a.mod", "1.0.0", install, files, more + "\"min_manager\": \"0.6.0\""));
        Assert.Contains($"\"min_manager\": \"{since}\"", refused.Message);
        sb.AddMod("a.mod", "1.0.0", install, files, more + $"\"min_manager\": \"{since}\"");
    }
}
