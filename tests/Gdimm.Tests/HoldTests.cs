using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>A mod that replaces a file which a game update has changed is held: all of it stays out until the player says otherwise.</summary>
public class HoldTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    /// <summary>The game in build 1 with a.mod in it, which replaces engine.dll and brings extra.dll; then an update to build 2 that has a new engine.dll.</summary>
    static SteamGame Updated(string extra = "")
    {
        var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, extra, ("files/engine.dll", "modded engine"), ("files/extra.dll", "extra"));
        game.Apply("a.mod");
        Assert.Equal("modded engine", game.Read("engine.dll"));
        game.Update("2", ("engine.dll", "engine v2"));
        return game;
    }

    [Fact]
    public void After_an_update_the_mod_is_held_and_all_of_it_comes_out()
    {
        using var game = Updated();
        var plan = game.Plan();
        Assert.True(plan.CanApply);
        var held = Assert.Single(plan.Held);
        Assert.Equal(("a.mod", "1", "2", 1), (held.Id, held.From, held.To, held.Count));
        var said = Assert.Single(plan.Warnings).Message;
        Assert.Contains("build 1 to 2", said);
        Assert.Contains("engine.dll", said);
        Assert.DoesNotContain("tested", said);
        Assert.Equal("held since a game update, will be taken out", game.Mod("a.mod").Status);

        game.Manager.Apply(plan);
        Assert.Equal("engine v2", game.Read("engine.dll"));
        Assert.False(game.Exists("extra.dll"));
        Assert.False(game.Exists(".gdimm"));

        // nothing in the game tells of it any more: the hold is in config.json, for the next start of the manager, too
        game.Box.Restart();
        plan = game.Plan();
        Assert.True(plan.NothingToDo);
        Assert.Equal("a.mod", Assert.Single(plan.Held).Id);
        Assert.Contains("build 1 to 2", plan.Held[0].Message);
        Assert.Contains("a.mod", game.Manager.EnabledIds(SteamGame.Key));
        Assert.Equal("held since a game update", game.Mod("a.mod").Status);

        // and another update that has nothing to do with it doesn't end it
        game.Update("3");
        Assert.Equal("2", Assert.Single(game.Plan().Held).To);
    }

    [Fact]
    public void The_builds_the_mod_was_tested_with_are_named()
    {
        using var game = new SteamGame("1");
        game.Tested = """, "tested_builds": ["1"]""";
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        game.Update("2", ("engine.dll", "engine v2"));
        Assert.Contains("tested with build 1.", Assert.Single(game.Plan().Warnings).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Apply_anyway_puts_it_over_the_new_file_until_another_update(bool applyFirst)
    {
        using var game = Updated();
        if (applyFirst) game.Apply();
        Assert.Equal("a.mod", Assert.Single(game.Manager.ApplyAnyway(game.Info, "a.mod")).Id);
        game.Box.Restart();
        Assert.Empty(game.Plan().Held);
        Assert.Contains("isn't held", Assert.Throws<GdimmException>(() => game.Manager.ApplyAnyway(game.Info, "a.mod")).Message);
        game.Apply();
        Assert.Equal("modded engine", game.Read("engine.dll"));
        Assert.Equal("extra", game.Read("extra.dll"));
        Assert.Empty(game.Plan().Held);
        Assert.Null(game.Choices["held"]);
        Assert.Null(game.Choices["anyway"]);

        game.Update("3", ("engine.dll", "engine v3"));
        var held = Assert.Single(game.Plan().Held);
        Assert.Equal(("2", "3"), (held.From, held.To));
        game.Apply();
        Assert.Equal("engine v3", game.Read("engine.dll"));
    }

    [Fact]
    public void Anyway_that_wasnt_applied_before_the_next_update_counts_only_for_its_own()
    {
        using var game = Updated();
        game.Manager.ApplyAnyway(game.Info, "a.mod");
        game.Update("3", ("engine.dll", "engine v3"));
        Assert.Single(game.Plan().Held);
    }

    [Fact]
    public void After_anyway_all_off_gives_the_updates_file_back()
    {
        using var game = Updated();
        game.Manager.ApplyAnyway(game.Info, "a.mod");
        game.Apply();
        game.Apply([]);
        Assert.Equal("engine v2", game.Read("engine.dll"));
        Assert.False(game.Exists(".gdimm"));
    }

    [Fact]
    public void A_mod_that_removes_a_file_is_held_when_the_update_brings_it_back()
    {
        using var game = new SteamGame("1");
        game.Write("intro.bik", "intro v1");
        game.Add("a.mod", "1.0.0", """[ { "op": "remove", "file": "{game}/intro.bik" } ]""");
        game.Apply("a.mod");
        Assert.False(game.Exists("intro.bik"));
        game.Update("2", ("intro.bik", "intro v2"));
        Assert.Single(game.Plan().Held);
        game.Apply();
        Assert.Equal("intro v2", game.Read("intro.bik"));
        game.Manager.ApplyAnyway(game.Info, "a.mod");
        game.Apply();
        Assert.False(game.Exists("intro.bik"));
    }

    [Fact]
    public void A_file_that_the_update_took_away_holds_the_mod_too()
    {
        using var game = Updated();
        File.Delete(Path.Combine(game.Dir, "engine.dll"));
        Assert.Single(game.Plan().Held);
        game.Apply();
        Assert.Equal("engine v1", game.Read("engine.dll"));      // who took it away isn't known: what was saved goes back, so that nothing is lost
    }

    [Fact]
    public void When_Steam_doesnt_say_when_it_updated_nothing_says_that_the_update_wrote_the_file()
    {
        using var game = new SteamGame("1") { Ago = null };
        game.Update("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        game.Update("2", ("engine.dll", "engine v2"));
        var plan = game.Plan();
        Assert.Empty(plan.Held);
        Assert.Contains(plan.Notes, n => n.Contains("counts as the game's own"));
        game.Apply();
        Assert.Equal("modded engine", game.Read("engine.dll"));
        game.Apply([]);
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    [Fact]
    public void What_needs_a_held_mod_is_held_with_it_and_lifted_with_it()
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("z.loader", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Add("a.menu", "1.0.0", CopyAll, "\"requires\": [\"z.loader\"]", ("files/menu.dll", "menu"));
        game.Add("a.more", "1.0.0", CopyAll, "\"requires\": [\"a.menu\"]", ("files/more.dll", "more"));
        game.Add("b.alone", "1.0.0", CopyAll, "", ("files/alone.dll", "alone"));
        string[] all = ["z.loader", "a.menu", "a.more", "b.alone"];
        game.Apply(all);
        game.Update("2", ("engine.dll", "engine v2"));

        var plan = game.Plan();
        Assert.True(plan.CanApply);
        Assert.Equal(["z.loader", "a.menu", "a.more"], plan.Held.Select(h => h.Id));
        Assert.Equal([null, "z.loader", "a.menu"], plan.Held.Select(h => h.Needs));
        Assert.Contains(plan.Warnings, w => w.Message.Contains("a.menu is held: it needs z.loader"));
        game.Apply();
        Assert.Equal("b.alone", Assert.Single(game.State.Applied).Id);
        Assert.False(game.Exists("menu.dll"));
        Assert.Equal("alone", game.Read("alone.dll"));
        Assert.Equal(3, game.Plan().Held.Count);

        Assert.Equal(["a.more", "a.menu", "z.loader"], game.Manager.ApplyAnyway(game.Info, "a.more").Select(h => h.Id));
        game.Apply();
        Assert.Equal(4, game.State.Applied.Count);
        Assert.Equal("modded engine", game.Read("engine.dll"));
    }

    [Fact]
    public void Of_two_mods_only_the_one_whose_file_changed_is_held()
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Write("sound.dll", "sound v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Add("b.mod", "1.0.0", CopyAll, "", ("files/sound.dll", "modded sound"));
        game.Apply("a.mod", "b.mod");
        var code = Fingerprint.OfAll(game.State.Applied);
        var report = game.Manager.Report(game.Info);
        game.Update("2", ("engine.dll", "engine v2"));
        game.Apply();
        Assert.Equal("b.mod", Assert.Single(game.State.Applied).Id);
        Assert.Equal("modded sound", game.Read("sound.dll"));
        Assert.Equal("a.mod", Assert.Single(game.Plan().Held).Id);
        Assert.NotEqual(code, Fingerprint.OfAll(game.State.Applied));
        Assert.Equal("2", game.State.BuildId);
        Assert.Contains("b.mod", report);
    }

    [Fact]
    public void Comparing_with_a_friend_says_that_the_mod_is_held()
    {
        using var game = Updated("\"multiplayer\": \"everyone\"");
        var theirs = game.Manager.Report(game.Info);
        game.Apply();
        var held = game.Manager.Held(game.Info);
        Assert.Equal(Fingerprint.Vanilla, Fingerprint.Of(game.Manager.Applied(game.Info)));
        var here = Assert.Single(Fingerprint.Compare(game.Manager.Applied(game.Info), Fingerprint.ParseReport(theirs)!, held));
        Assert.Contains("They have a.mod 1.0.0. Yours is on, but held", here);
        var there = Assert.Single(Fingerprint.Compare([new AppliedMod("a.mod", "a.mod", "1.0.0", game.Mod("a.mod").Package.ContentId, Multiplayer.Everyone, new Dictionary<string, string>())],
            Fingerprint.ParseReport(game.Manager.Report(game.Info))!));
        Assert.Equal("You have a.mod 1.0.0; they don't.", there);
    }

    [Fact]
    public void A_mod_whose_file_lost_to_a_held_ones_is_held_with_it()
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "engine of a"));
        game.Add("b.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "engine of b"));
        game.Manager.RankOver(SteamGame.Key, "a.mod", "b.mod");
        game.Apply("a.mod", "b.mod");
        game.Update("2", ("engine.dll", "engine v2"));
        Assert.Equal(["a.mod", "b.mod"], game.Plan().Held.Select(h => h.Id));      // else b's old file would go over the new one now
        game.Apply();
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    [Fact]
    public void Switching_it_off_and_on_again_does_not_lift_the_hold()
    {
        using var game = Updated();
        game.Apply();
        Assert.Empty(game.Plan([]).Held);          // off: nothing is held out of the game
        Assert.NotNull(game.Choices["held"]);      // ... but it is on record
        Assert.Single(game.Plan("a.mod").Held);    // on again: still held, and the update's file stays
        game.Apply();
        Assert.Equal("engine v2", game.Read("engine.dll"));
        game.Manager.ApplyAnyway(game.Info, "a.mod");
        game.Apply();
        Assert.Equal("modded engine", game.Read("engine.dll"));
    }

    [Fact]
    public void A_mod_that_is_switched_off_right_after_the_update_is_held_for_when_it_comes_back()
    {
        using var game = Updated();
        var plan = game.Plan([]);                  // "all off" is the first thing done after the update
        Assert.Contains(plan.Notes, n => n.Contains("it is held"));
        game.Manager.Apply(plan);
        Assert.Equal("engine v2", game.Read("engine.dll"));
        Assert.Single(game.Plan("a.mod").Held);
        game.Apply();
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    [Fact]
    public void A_mod_that_was_not_in_the_game_is_the_players_choice_for_the_game_as_it_is()
    {
        using var game = Updated();
        game.Add("n.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "another engine"));
        var plan = game.Plan("n.mod");
        Assert.Empty(plan.Held);
        game.Manager.Apply(plan);
        Assert.Equal("another engine", game.Read("engine.dll"));
        game.Manager.Apply(game.Plan([]));
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    [Fact]
    public void A_file_that_was_written_well_after_Steam_finished_the_update_is_not_the_updates()
    {
        using var game = new SteamGame("1");
        game.Write("settings.cfg", "defaults");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/settings.cfg", "modded settings"), ("files/extra.dll", "extra"));
        game.Apply("a.mod");
        // an update that touches nothing of the mod's, finished an hour ago; then the game saves its settings on the way out
        game.Ago = TimeSpan.FromHours(1);
        game.Update("2");
        game.Write("settings.cfg", "saved by the game");
        Assert.Empty(game.Plan("a.mod").Held);

        // the same file, written while Steam was at it, is the update's
        File.SetLastWriteTimeUtc(Path.Combine(game.Dir, "settings.cfg"), DateTime.UtcNow.AddHours(-1));
        game.Box.Restart();
        Assert.Single(game.Plan("a.mod").Held);
    }

    [Fact]
    public void A_change_of_the_switches_that_is_taken_back_leaves_the_hold()
    {
        using var game = Updated();
        game.Apply();
        var putBack = game.Manager.SwitchesAsNow(SteamGame.Key);
        game.Manager.SetEnabledIds(SteamGame.Key, []);
        putBack();
        Assert.Single(game.Plan().Held);

        // "Cancel" in the window: the mod isn't in the game, but the player's switch is on
        game.Manager.BackToApplied(game.Info);
        Assert.Contains("a.mod", game.Manager.EnabledIds(SteamGame.Key));
        Assert.Single(game.Plan().Held);
    }

    [Fact]
    public void Removing_the_mod_ends_the_hold()
    {
        using var game = Updated();
        var file = Path.Combine(game.Box.Root, "again.gdimod");
        File.Copy(game.Mod("a.mod").Package.Location, file);
        game.Add("b.mod", "1.0.0", CopyAll, "", ("files/b.dll", "b"));      // so that the game stays in the list
        game.Apply();
        game.Manager.Remove(SteamGame.Key, "a.mod");
        Assert.Null(game.Choices["held"]);
        game.Manager.Add(file);
        Assert.Empty(game.Plan("a.mod").Held);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_newer_version_of_the_mod_ends_the_hold(bool applyFirst)
    {
        using var game = Updated();
        if (applyFirst) game.Apply();
        game.Add("a.mod", "1.1.0", CopyAll, "", ("files/engine.dll", "engine v2, modded"));
        Assert.Empty(game.Plan().Held);
        game.Apply();
        Assert.Equal("engine v2, modded", game.Read("engine.dll"));
        Assert.False(game.Exists("extra.dll"));
        Assert.Null(game.Choices["held"]);
    }

    [Fact]
    public void After_Steams_verify_the_mod_is_put_back()
    {
        using var game = Updated();
        game.Write("engine.dll", "engine v1");      // the build is another one, but this file is the one from before
        var plan = game.Plan();
        Assert.Empty(plan.Held);
        game.Manager.Apply(plan);
        Assert.Equal("modded engine", game.Read("engine.dll"));
        Assert.Equal("2", game.State.BuildId);
    }

    [Theory]
    [InlineData("1", "1")]       // the game patched itself, or somebody else changed the file
    [InlineData("1", null)]      // a record without a build number
    [InlineData("", "1")]        // Steam doesn't say
    public void Without_two_different_build_numbers_nothing_is_held(string now, string? recorded)
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        if (recorded is null) game.EditState(root => root["build_id"] = null);
        game.Update(now, ("engine.dll", "engine v2"));
        Assert.Empty(game.Plan().Held);
        game.Apply();
        Assert.Equal("modded engine", game.Read("engine.dll"));
    }

    [Fact]
    public void In_a_game_that_isnt_Steams_nothing_is_held()
    {
        using var sb = new Sandbox();
        sb.Write("engine.dll", "patch 1.0");
        sb.AddMod("a.mod", "1.0.0", CopyAll, Sandbox.Files(("files/engine.dll", "modded engine")));
        sb.Apply("a.mod");
        sb.Write("engine.dll", "patch 1.1");
        Assert.Empty(sb.PlanFor("a.mod").Held);
        sb.Apply("a.mod");
        Assert.Equal("modded engine", sb.Read("engine.dll"));
    }

    [Theory]
    [InlineData("""{ "op": "copy", "from": "files/engine.dll", "to": "{game}/engine.dll", "expect": ["SHA"] }""")]
    [InlineData("""{ "op": "remove", "file": "{game}/engine.dll", "expect": ["SHA"] }""")]
    public void A_mod_that_says_which_version_it_is_for_is_refused_and_not_held(string step)
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Write("sound.dll", "sound v1");
        game.Add("a.mod", "1.0.0", $$"""[ {{step.Replace("SHA", Hashing.Sha256Text("engine v1"))}}, { "op": "copy", "from": "files/sound.dll", "to": "{game}/sound.dll" } ]""", "",
            ("files/engine.dll", "modded engine"), ("files/sound.dll", "modded sound"));
        game.Apply("a.mod");
        game.Update("2", ("engine.dll", "engine v2"), ("sound.dll", "sound v2"));
        var plan = game.Plan();
        Assert.Empty(plan.Held);
        Assert.Contains("different version", Assert.Single(plan.Blocking).Message);
        Assert.Contains("isn't held", Assert.Throws<GdimmException>(() => game.Manager.ApplyAnyway(game.Info, "a.mod")).Message);
    }

    [Fact]
    public void Files_that_are_the_players_too_and_files_the_game_never_had_hold_nothing()
    {
        using var game = new SteamGame("1");
        game.Write("mine.cfg", "a=1");
        game.Write("opt.ini", "[V]\nx=1\n");
        game.Write("list.ini", "[P]\none\n");
        game.Add("a.mod", "1.0.0", """
            [ { "op": "copy", "from": "files/mine.cfg", "to": "{game}/mine.cfg", "mode": "config" },
              { "op": "copy", "from": "files/new.dll", "to": "{game}/new.dll" },
              { "op": "ini", "file": "{game}/opt.ini", "set": { "V": { "x": "2" } } },
              { "op": "lines", "file": "{game}/list.ini", "section": "P", "add": ["two"] } ]
            """, "", ("files/mine.cfg", "a=2"), ("files/new.dll", "new"));
        game.Apply("a.mod");
        game.Update("2", ("mine.cfg", "a=3"), ("new.dll", "the game's own now"), ("opt.ini", "[V]\nx=2\ny=5\n"), ("list.ini", "[P]\none\ntwo\nthree\n"));
        Assert.Empty(game.Plan().Held);
        game.Apply();
        Assert.Equal("new", game.Read("new.dll"));
        Assert.Equal("a=3", game.Read("mine.cfg"));
    }

    // Apply has nothing to do after an update that touched none of the mods' files, so the build in state.json stays the old one.
    [Fact]
    public void An_update_that_left_the_mods_files_alone_isnt_blamed_for_a_later_change()
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        var early = game.Plan([]);
        game.Update("2");
        var record = game.StateText;
        var plan = game.Plan("a.mod");
        Assert.True(plan.NothingToDo);
        game.Manager.NoteUpdate(plan);
        Assert.Equal(record, game.StateText);
        Assert.True(game.Plan().NothingToDo);
        var config = game.ConfigText;
        game.Manager.NoteUpdate(game.Plan());      // once is enough
        Assert.Equal(config, game.ConfigText);

        game.Write("engine.dll", "engine v2, by the game's own launcher");
        game.Box.Restart();
        Assert.Empty(game.Plan().Held);

        // the next real update is one again
        game.Update("3", ("engine.dll", "engine v3"));
        Assert.Equal(("2", "3"), (Assert.Single(game.Plan().Held).From, game.Plan().Held[0].To));

        // and a plan from before is still one for these records
        game.Update("2", ("engine.dll", "modded engine"));
        game.Manager.Apply(early);
        Assert.Equal("engine v1", game.Read("engine.dll"));
    }

    [Fact]
    public void An_update_that_did_change_the_file_isnt_noted_as_one_that_didnt()
    {
        using var game = Updated();
        var config = game.ConfigText;
        game.Manager.NoteUpdate(game.Plan());
        Assert.Equal(config, game.ConfigText);
        Assert.Single(game.Plan().Held);
    }

    [Fact]
    public void Planning_writes_nothing()
    {
        using var game = Updated();
        game.Plan("a.mod");
        var (config, state) = (game.ConfigText, game.StateText);
        Assert.Single(game.Manager.Plan(game.Info).Held);
        game.Manager.Plan(game.Info, allOff: true);
        Assert.Single(game.Manager.Held(game.Info));
        Assert.Equal((config, state), (game.ConfigText, game.StateText));
        Assert.Equal("engine v2", game.Read("engine.dll"));
        Assert.Null(game.Choices["held"]);
    }

    [Fact]
    public void An_apply_that_stops_halfway_keeps_the_hold()
    {
        using var game = new SteamGame("1");
        game.Write("engine.txt", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.txt", "engine v1 modded"));
        game.Add("b.mod", "1.0.0", """[ { "op": "patch", "file": "{game}/engine.txt", "bytes": [ { "offset": 0, "old": "65", "new": "45" } ] } ]""");
        game.Apply("a.mod", "b.mod");
        game.Update("2", ("engine.txt", "engine v2"));
        game.Add("c.mod", "1.0.0", CopyAll, "", ("files/z.dll", "z"));
        var plan = game.Plan("a.mod", "b.mod", "c.mod");
        // b's step is done, and with it the record of the file says nothing of the update any more; then z.dll can't be written
        Assert.Throws<GdimmException>(() => game.Manager.Apply(plan, step =>
        {
            if (step.Contains("z.dll")) Directory.CreateDirectory(Path.Combine(game.Dir, "z.dll.gdimm-new"));
        }));
        Assert.Equal("Engine v2", game.Read("engine.txt"));
        Assert.Equal("1", game.State.BuildId);
        var left = Path.Combine(game.Dir, "z.dll.gdimm-new");
        if (Directory.Exists(left)) Directory.Delete(left);
        Assert.Equal("a.mod", Assert.Single(game.Plan().Held).Id);
        game.Apply();
        Assert.Equal("Engine v2", game.Read("engine.txt"));
        Assert.Equal("a.mod", Assert.Single(game.Plan().Held).Id);
    }

    [Fact]
    public void Going_back_to_the_original_game_keeps_the_hold()
    {
        using var game = Updated();
        game.Manager.Apply(game.Manager.Plan(game.Info, allOff: true));      // the first step of a revert: the switches stay on
        Assert.Equal("engine v2", game.Read("engine.dll"));
        Assert.Single(game.Plan().Held);
    }

    [Fact]
    public void Records_and_choices_from_0_8_0_are_read_as_they_are()
    {
        using var game = new SteamGame("1");
        game.Write("engine.dll", "engine v1");
        game.Add("a.mod", "1.0.0", CopyAll, "", ("files/engine.dll", "modded engine"));
        game.Apply("a.mod");
        foreach (var name in new[] { "held", "anyway", "seen_build" }) Assert.Null(game.Choices[name]);      // nothing new is written without need
        game.EditState(root => root["manager"] = "0.8.0");
        game.Box.Restart();
        Assert.True(game.Plan().NothingToDo);
        game.Update("2", ("engine.dll", "engine v2"));
        Assert.Single(game.Plan().Held);
        game.Apply();
        Assert.Equal("engine v2", game.Read("engine.dll"));
    }

    /// <summary>A pretend game in a pretend Steam library, with a build number that an update changes.</summary>
    sealed class SteamGame : IDisposable
    {
        public const string Key = "steam:556";
        public Sandbox Box { get; } = new();
        public Manager Manager => Box.Manager;
        string Steam => Path.Combine(Box.Root, "steam");
        public string Dir => Path.Combine(Steam, "steamapps", "common", "Some Game");
        /// <summary>More for the mods' "game" part.</summary>
        public string Tested { get; set; } = "";
        /// <summary>How long ago Steam finished the next Update, as its record says; null: the record doesn't say.</summary>
        public TimeSpan? Ago { get; set; } = TimeSpan.Zero;

        public SteamGame(string build)
        {
            Directory.CreateDirectory(Dir);
            Write("game.exe", "the game");
            Update(build);
            Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Steam);
        }

        public void Dispose() => Box.Dispose();

        public void Update(string build, params (string File, string Text)[] files)
        {
            var finished = Ago is { } ago ? $"\"LastUpdated\" \"{(DateTimeOffset.UtcNow - ago).ToUnixTimeSeconds()}\"" : "";
            File.WriteAllText(Path.Combine(Steam, "steamapps", "appmanifest_556.acf"),
                $$""" "AppState" { "appid" "556" "name" "Some Game" "installdir" "Some Game" {{finished}} "buildid" "{{build}}" } """);
            foreach (var (file, text) in files) Write(file, text);
        }

        public void Write(string file, string text) => File.WriteAllText(Path.Combine(Dir, file), text);
        public string Read(string file) => File.ReadAllText(Path.Combine(Dir, file));
        public bool Exists(string file) => Path.Exists(Path.Combine(Dir, file));

        string StateFile => Path.Combine(Dir, ".gdimm", "state.json");
        public string StateText => File.ReadAllText(StateFile);
        public string ConfigText => File.ReadAllText(Path.Combine(Manager.Home, "config.json"));
        public JsonNode Choices => JsonNode.Parse(ConfigText)!["games"]![Key]!;
        public void EditState(Action<JsonNode> edit)
        {
            var root = JsonNode.Parse(StateText)!;
            edit(root);
            File.WriteAllText(StateFile, root.ToJsonString());
        }

        public void Add(string id, string version, string install, string extra = "", params (string Path, string Text)[] files)
        {
            var folder = Box.ModFolder(id, version, install, Sandbox.Files(files), extra);
            var manifest = Path.Combine(folder, "mod.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, $$"""{ "steam_appid": 556, "name": "Some Game", "probe": "game.exe"{{Tested}} }"""));
            var file = Path.Combine(Box.Root, $"{id} {version}.gdimod");
            Package.Pack(folder, file);
            Manager.Add(file);
        }

        public GameInfo Info => Manager.Game(Key);
        public GameState State => Manager.State(Info.Context!);
        public ModInfo Mod(string id) => Manager.Mods(Info).First(m => m.Id == id);

        /// <summary>The plan for the switches as they are.</summary>
        public Plan Plan() => Manager.Plan(Info);
        public Plan Plan(params string[] ids)
        {
            Manager.SetEnabledIds(Key, ids);
            return Plan();
        }

        public void Apply()
        {
            var plan = Plan();
            Assert.True(plan.CanApply, string.Join(" | ", plan.Blocking.Select(p => p.Message)));
            Manager.Apply(plan);
            Assert.True(Plan().NothingToDo);
        }
        public void Apply(params string[] ids)
        {
            Manager.SetEnabledIds(Key, ids);
            Apply();
        }
    }
}
