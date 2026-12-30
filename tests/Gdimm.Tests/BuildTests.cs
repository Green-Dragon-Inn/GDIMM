using System.Text;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>
/// Mods hand files to a plugin ("build"), and the plugin writes the game's own files from them: for games that keep
/// everything inside data files with an index beside them. The plugin here does a small one of those.
/// </summary>
public class BuildTests
{
    /// <summary>Writes every given file into data/mods.pak, and the game's data/index.txt again with a line for each.</summary>
    sealed class Packer : IFileBuilder
    {
        public int Plans, Builds_;
        public IReadOnlyList<string> Builds => ["pack"];

        public BuildPlan Plan(string name, BuildJob job)
        {
            Plans++;
            if (File.Exists(Path.Combine(job.Game.GameDir, "other-tool.json"))) throw new InvalidOperationException("Another tool's mods are in the game. Take them out with that tool first.");
            using var index = job.OpenOriginal("data/index.txt") ?? throw new InvalidOperationException("The game has no data/index.txt.");
            return new BuildPlan(["data/mods.pak", "data/index.txt"], ["data/index.txt"]);
        }

        public void Build(string name, BuildJob job, IBuildOutput output)
        {
            Builds_++;
            using var pak = output.Create("data/mods.pak");
            var lines = new StringBuilder();
            using (var original = new StreamReader(job.OpenOriginal("data/index.txt")!)) lines.Append(original.ReadToEnd());
            foreach (var file in job.Files)
            {
                lines.Append($"{file.Name} at {pak.Position}\n");
                using var data = file.Open();
                data.CopyTo(pak);
            }
            using var index = new StreamWriter(output.Create("data/index.txt"));
            index.Write(lines.ToString());
        }
    }

    const string Give = """[ { "op": "build", "with": "test.support/pack", "from": "files", "as": "chara" } ]""";

    static Packer With(Sandbox sb)
    {
        var packer = new Packer();
        sb.Manager.TestBuilders = (plugin, name) => plugin == "test.support" && name == "pack" ? (packer, "build-1") : null;
        sb.Write("data/index.txt", "stock index\n");
        sb.Write("data/game.pak", "the game's own data");
        return packer;
    }

    [Fact]
    public void Files_of_two_mods_become_the_games_own_files_and_all_off_takes_them_out_again()
    {
        using var sb = new Sandbox();
        var packer = With(sb);
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA"), ("files/tail/scales.tex", "BB")));
        sb.AddMod("b.mod", "1.0.0", Give, Sandbox.Files(("files/eyes.mtrl", "C")));

        sb.Apply("a.mod", "b.mod");
        Assert.Equal("CAAAABB", sb.Read("data/mods.pak"));      // in the order of their names: eyes, face, tail/scales
        Assert.Equal("stock index\nchara/eyes.mtrl at 0\nchara/face.tex at 1\nchara/tail/scales.tex at 5\n", sb.Read("data/index.txt"));
        Assert.Equal("the game's own data", sb.Read("data/game.pak"));
        Assert.Equal(1, packer.Builds_);
        Assert.Equal(["a.mod", "b.mod"], sb.State.Files["game:data/mods.pak"].Owners);
        Assert.NotNull(sb.State.Files["game:data/index.txt"].Original);      // the game's own index is kept
        Assert.False(Directory.Exists(Path.Combine(sb.GameDir, ".gdimm", "building")));

        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void Nothing_is_built_to_find_out_that_nothing_has_to_be_built()
    {
        using var sb = new Sandbox();
        var packer = With(sb);
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA")));
        sb.AddMod("b.mod", "1.0.0", Give, Sandbox.Files(("files/eyes.mtrl", "C")));
        Assert.False(sb.PlanFor("a.mod").NothingToDo);
        Assert.Equal(0, packer.Builds_);      // working out what Apply would do builds nothing

        sb.Apply("a.mod");
        for (var i = 0; i < 5; i++) Assert.True(sb.PlanFor("a.mod").NothingToDo);
        sb.Restart();      // the manager is closed and opened: what it knows is what is written down in the game's folder
        sb.Manager.TestBuilders = (_, _) => (packer, "build-1");
        Assert.True(sb.PlanFor("a.mod").NothingToDo);
        Assert.Equal(1, packer.Builds_);

        // another mod's files, or a newer plugin, are another job: then it is built again, once
        sb.Apply("a.mod", "b.mod");
        Assert.Equal(2, packer.Builds_);
        sb.Manager.TestBuilders = (_, _) => (packer, "build-2");
        Assert.False(sb.PlanFor("a.mod", "b.mod").NothingToDo);
        sb.Apply("a.mod", "b.mod");
        Assert.Equal(3, packer.Builds_);
        sb.Apply("b.mod");
        Assert.Equal("C", sb.Read("data/mods.pak"));
        Assert.Equal(["b.mod"], sb.State.Files["game:data/mods.pak"].Owners);
    }

    [Fact]
    public void The_same_name_from_two_mods_is_fine_when_it_is_the_same_file_and_a_conflict_when_it_is_not()
    {
        using var sb = new Sandbox();
        With(sb);
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA")));
        sb.AddMod("b.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA"), ("files/b.tex", "B")));
        sb.AddMod("c.mod", "1.0.0", Give, Sandbox.Files(("files/Face.TEX", "other")));
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("BAAAA", sb.Read("data/mods.pak"));

        var before = sb.Snapshot();
        var plan = sb.PlanFor("a.mod", "c.mod");
        Assert.False(plan.CanApply);
        var problem = Assert.Single(plan.Blocking);
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Contains("both give the plugin 'test.support' the same files", problem.Message);
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void A_game_update_and_Steams_check_are_noticed_and_built_on()
    {
        using var sb = new Sandbox();
        var packer = With(sb);
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA")));
        sb.Apply("a.mod");

        // Steam's "Verify integrity": the game's own index is back, the built data file is gone
        sb.Write("data/index.txt", "stock index\n");
        File.Delete(sb.PathOf("data/mods.pak"));
        sb.Apply("a.mod");
        Assert.Equal("stock index\nchara/face.tex at 0\n", sb.Read("data/index.txt"));
        Assert.Equal(2, packer.Builds_);

        // a game update put another index there: the mods are built onto that one, and all off leaves that one
        sb.Write("data/index.txt", "the next version's index\n");
        var plan = sb.PlanFor("a.mod");
        Assert.Contains(plan.Notes, n => n.Contains("changed outside GDIMM"));
        sb.Apply("a.mod");
        Assert.Equal("the next version's index\nchara/face.tex at 0\n", sb.Read("data/index.txt"));
        sb.Apply();
        Assert.Equal("the next version's index\n", sb.Read("data/index.txt"));
        Assert.False(sb.Exists("data/mods.pak"));
    }

    [Fact]
    public void Without_the_plugin_or_when_it_refuses_nothing_is_touched_and_the_reason_is_said()
    {
        using var sb = new Sandbox();
        With(sb);
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA")));
        var before = sb.Snapshot();

        sb.Write("other-tool.json", "{}");
        var plan = sb.PlanFor("a.mod");
        Assert.False(plan.CanApply);
        Assert.Contains("Another tool's mods are in the game", Assert.Single(plan.Blocking).Message);
        File.Delete(sb.PathOf("other-tool.json"));

        sb.Manager.TestBuilders = null;
        plan = sb.PlanFor("a.mod");
        Assert.Equal(ProblemKind.Missing, Assert.Single(plan.Blocking).Kind);
        Assert.Contains("needs the plugin 'test.support'", plan.Blocking.Single().Message);
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void A_file_the_plugin_builds_is_the_plugins_alone()
    {
        using var sb = new Sandbox();
        With(sb);
        sb.AddMod("a.mod", "1.0.0", Give, Sandbox.Files(("files/face.tex", "AAAA")));
        sb.AddMod("copy.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}/data" } ]""", Sandbox.Files(("files/index.txt", "an index of my own")));
        var plan = sb.PlanFor("a.mod", "copy.mod");
        Assert.False(plan.CanApply);
        Assert.Equal(ProblemKind.Conflict, Assert.Single(plan.Blocking).Kind);
    }

    [Fact]
    public void A_setting_chooses_which_files_are_given()
    {
        using var sb = new Sandbox();
        With(sb);
        sb.AddMod("a.mod", "1.0.0", """
            [ { "op": "build", "with": "test.support/pack", "from": "files/black", "as": "chara", "when": { "setting": { "colour": "black" } } },
              { "op": "build", "with": "test.support/pack", "from": "files/white", "as": "chara", "when": { "setting": { "colour": "white" } } } ]
            """, Sandbox.Files(("files/black/scales.tex", "black"), ("files/white/scales.tex", "white")),
            """ "settings": [ { "id": "colour", "label": "Scale colour", "type": "choice", "default": "black", "choices": [ { "value": "black", "label": "Black" }, { "value": "white", "label": "White" } ] } ] """);
        sb.Apply("a.mod");
        Assert.Equal("black", sb.Read("data/mods.pak"));
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "colour", "white");
        sb.Apply("a.mod");
        Assert.Equal("white", sb.Read("data/mods.pak"));
    }
}
