using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>A folder of the player's (Documents, in the tests {data}) is somewhere else at "all off" than it was at Apply.</summary>
public class MovedTests
{
    /// <summary>A game made for Linux, whose {data} is in one folder first and in another later.</summary>
    sealed class Player : IDisposable
    {
        public Sandbox Box { get; } = new();
        public string Old => Path.Combine(Box.Root, "old", "data");
        public string New => Path.Combine(Box.Root, "new", "data");

        public Player()
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));
            Live("old");
        }

        public void Live(string where)
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", Path.Combine(Box.Root, where));
            Directory.CreateDirectory(Path.Combine(Box.Root, where, "data"));
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }

        public void AddMod(string id, string install, params (string Path, string Text)[] files)
        {
            var folder = Box.ModFolder(id, "1.0.0", install, Sandbox.Files(files));
            var manifest = Path.Combine(folder, "mod.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"game.exe\"", "\"bin/game\""));
            var file = Path.Combine(Box.Root, id + ".gdimod");
            Package.Pack(folder, file);
            Box.Manager.Add(file);
        }

        /// <summary>A map, and a file that replaces one of the player's.</summary>
        public void AddMaps()
        {
            Write(Old, "Game/own.txt", "the player's");
            AddMod("a.maps", """[ { "op": "copy", "from": "files", "to": "{data}/Game" } ]""", ("files/maps/a.map", "a map"), ("files/own.txt", "the mod's"));
        }

        public static void Write(string root, string rel, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, rel))!);
            File.WriteAllText(Path.Combine(root, rel), text);
        }

        public static string[] Files(string root) => [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal)];

        public Plan AllOff()
        {
            Box.Manager.SetEnabledIds(Sandbox.Key, []);
            var plan = Box.Manager.Plan(Box.Game);
            Assert.True(plan.CanApply, PlanReport.Problems(plan));
            return plan;
        }
    }

    static string Moved(Plan plan) => Assert.Single(plan.Notes, n => n.Contains("when the mods went in"));

    [Fact]
    public void All_off_takes_the_files_out_where_they_are()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        var plan = it.AllOff();
        var note = Moved(plan);
        Assert.Contains($"was at {it.Old} when the mods went in and is at {it.New} now", note);
        Assert.Contains("Game/maps/a.map", note);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("is gone"));
        it.Box.Manager.Apply(plan);
        Assert.Equal(["Game/own.txt"], Player.Files(it.Old));
        Assert.Equal("the player's", File.ReadAllText(Path.Combine(it.Old, "Game/own.txt")));
        Assert.False(Directory.Exists(Path.Combine(it.Old, "Game/maps")));
        Assert.Empty(Player.Files(it.New));
        Assert.False(Directory.Exists(it.Box.PathOf(".gdimm")));
        Assert.Contains("is the normal game again", it.Box.Manager.WithoutMods(it.Box.Game, held: false));
    }

    [Fact]
    public void Apply_moves_the_mods_files_to_the_new_place()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        Moved(it.Box.Apply("a.maps"));
        Assert.Equal(["Game/own.txt"], Player.Files(it.Old));
        Assert.Equal("the player's", File.ReadAllText(Path.Combine(it.Old, "Game/own.txt")));
        Assert.Equal(["Game/maps/a.map", "Game/own.txt"], Player.Files(it.New));
        Assert.DoesNotContain(it.Box.Manager.Plan(it.Box.Game).Notes, n => n.Contains("when the mods went in"));
        it.Box.Manager.Apply(it.AllOff());
        Assert.Empty(Player.Files(it.New));
    }

    [Fact]
    public void A_folder_that_was_moved_with_all_that_is_in_it_is_only_noted()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        Directory.Delete(it.New);
        Directory.Move(it.Old, it.New);
        var plan = it.AllOff();
        Moved(plan);
        it.Box.Manager.Apply(plan);
        Assert.Equal(["Game/own.txt"], Player.Files(it.New));
        Assert.False(Directory.Exists(Path.Combine(it.New, "Game/maps")));
        Assert.Equal("the player's", File.ReadAllText(Path.Combine(it.New, "Game/own.txt")));
    }

    [Fact]
    public void Copies_at_the_old_place_are_named_and_left()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        foreach (var file in Player.Files(it.Old)) Player.Write(it.New, file, File.ReadAllText(Path.Combine(it.Old, file)));
        var plan = it.AllOff();
        Assert.Contains("has copies of what mods had put there", Moved(plan));
        it.Box.Manager.Apply(plan);
        Assert.Equal(2, Player.Files(it.Old).Length);
        Assert.Equal(["Game/own.txt"], Player.Files(it.New));
    }

    [Fact]
    public void A_file_that_was_changed_there_stays_and_what_it_replaced_is_kept()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        Player.Write(it.Old, "Game/own.txt", "changed since");
        it.Live("new");
        var plan = it.AllOff();
        Assert.Contains(Path.Combine(it.Old, "Game", "own.txt") + " (changed since)", Moved(plan));
        it.Box.Manager.Apply(plan);
        Assert.Equal(["Game/own.txt"], Player.Files(it.Old));
        Assert.Equal("changed since", File.ReadAllText(Path.Combine(it.Old, "Game/own.txt")));
        Assert.Equal("the player's", File.ReadAllText(Assert.Single(plan.Kept)));
        Assert.Contains(Path.Combine(it.Old, "Game", "own.txt"), it.Box.Manager.WithoutMods(it.Box.Game, held: false));
    }

    [Fact]
    public void A_file_that_a_mod_took_away_comes_back_where_it_was()
    {
        using var it = new Player();
        Player.Write(it.Old, "Game/intro.txt", "the intro");
        it.AddMod("a.nointro", """[ { "op": "remove", "file": "{data}/Game/intro.txt" } ]""");
        it.Box.Apply("a.nointro");
        Assert.Empty(Player.Files(it.Old));
        it.Live("new");
        it.Box.Manager.Apply(it.AllOff());
        Assert.Equal(["Game/intro.txt"], Player.Files(it.Old));
        Assert.Empty(Player.Files(it.New));
    }

    [Fact]
    public void Records_without_the_places_behave_as_before()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        var file = it.Box.PathOf(".gdimm/state.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(it.Old, state["roots"]!["data"]!.ToString());
        Assert.Single(state["roots"]!.AsObject());
        state.Remove("roots");
        File.WriteAllText(file, state.ToJsonString());
        it.Box.MarkRecord();
        it.Live("new");
        var plan = it.AllOff();
        Assert.Contains(plan.Notes, n => n.Contains("is gone"));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("when the mods went in"));
    }

    [Fact]
    public void Nothing_is_touched_in_a_place_that_is_off_limits()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        // a record that names a folder no mod could ever have had
        var bad = Path.Combine(it.Box.Root, "other", ".gdimm");
        Player.Write(bad, "Game/maps/a.map", "a map");
        var file = it.Box.PathOf(".gdimm/state.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!;
        state["roots"]!["data"] = bad;
        File.WriteAllText(file, state.ToJsonString());
        it.Box.MarkRecord();
        it.Live("new");
        var plan = it.AllOff();
        Assert.Contains("the manager keeps its records of a game there", Moved(plan));
        it.Box.Manager.Apply(plan);
        Assert.True(File.Exists(Path.Combine(bad, "Game/maps/a.map")));
    }

    [Fact]
    public void An_Apply_that_stops_halfway_still_knows_the_old_place()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        var maps = Path.Combine(it.Old, "Game/maps");
        it.Box.State.Save(it.Box.Game.Context!);      // as Apply does before it changes anything
        Assert.Equal(2, it.Box.State.LeftBehind.Count);
        // and when the power goes right after the file did
        File.Delete(Path.Combine(maps, "a.map"));
        File.WriteAllText(it.Box.PathOf(".gdimm/journal.jsonl"), new JsonObject { ["key"] = "data:game/maps/a.map", ["entry"] = null, ["back_to"] = "", ["at"] = it.Old }.ToJsonString() + "\n");
        it.Box.MarkRecord();
        Assert.Equal("Game/own.txt", Assert.Single(it.Box.State.LeftBehind).Entry.Rel);
        it.Box.Manager.Apply(it.AllOff());
        Assert.Equal("the player's", File.ReadAllText(Path.Combine(it.Old, "Game/own.txt")));
        Assert.False(Directory.Exists(maps));
        Assert.False(Directory.Exists(it.Box.PathOf(".gdimm")));
    }

    [Fact]
    public void Back_at_the_old_place_after_a_stop_the_files_are_on_record_as_ever()
    {
        using var it = new Player();
        it.AddMaps();
        it.Box.Apply("a.maps");
        it.Live("new");
        it.Box.State.Save(it.Box.Game.Context!);
        it.Live("old");
        Assert.Empty(it.Box.State.LeftBehind);
        Assert.Equal(2, it.Box.State.Files.Count);
        it.Box.Manager.Apply(it.AllOff());
        Assert.Equal(["Game/own.txt"], Player.Files(it.Old));
    }

    [Fact]
    public void Another_prefix_is_still_the_matter_of_its_own_rule()
    {
        using var box = new Sandbox();
        box.AddMod("a.maps", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{documents}/Game" } ]""", Sandbox.Files(("files/a.map", "a map")));
        box.Apply("a.maps");
        // the prefix was moved with what is in it: nothing to say
        var moved = Path.Combine(box.Root, "moved-pfx");
        Directory.Move(box.Prefix, moved);
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", moved);
        var plan = box.Manager.Plan(box.Game);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("when the mods went in"));
        Assert.True(plan.NothingToDo);
        // another one, while the first is still there: only that is said, and nothing is done
        Directory.Move(moved, box.Prefix);
        Directory.CreateDirectory(Path.Combine(box.Root, "pfx2", "drive_c", "users", "steamuser", "Documents"));
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", Path.Combine(box.Root, "pfx2"));
        plan = box.PlanFor();
        Assert.False(plan.CanApply);
        Assert.Contains("are in another Wine prefix", Assert.Single(plan.Problems).Message);
        Assert.Empty(plan.Notes);
    }

    [Fact]
    public void Documents_that_move_inside_one_prefix_are_followed()
    {
        using var box = new Sandbox();
        var user = Path.Combine(box.Prefix, "drive_c", "users", "steamuser");
        Directory.Move(Path.Combine(user, "Documents"), Path.Combine(user, "My Documents"));
        box.AddMod("a.maps", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{documents}/Game" } ]""", Sandbox.Files(("files/a.map", "a map")));
        box.Apply("a.maps");
        Directory.CreateDirectory(Path.Combine(user, "Documents"));
        var plan = box.PlanFor();
        Assert.Contains("Your Documents folder was at " + Path.Combine(user, "My Documents"), Moved(plan));
        box.Manager.Apply(plan);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(user, "My Documents")));
    }
}
