using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>
/// A game's record (.gdimm) that isn't this home's own, or isn't as it should be: nothing is done with it or with the game until the player has
/// decided. And links that were planted where the manager writes. Everything planted is inert and in pretend folders.
/// </summary>
public class RecordTests
{
    /// <summary>A game made for Linux, with {config} and {data} in folders that stand for the player's own, and a file of the player's that nobody may touch.</summary>
    sealed class Player : IDisposable
    {
        public Sandbox Box { get; } = new();
        public Manager Manager => Box.Manager;
        public const string Secret = "the player's own text";
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        public Player()
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", At(""));
            Directory.CreateDirectory(At("config/autostart"));
            Write("data/Private/victim.txt", Secret);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Victim, Private);
            AddMod("a.plain", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", ("files/plain.txt", "plain"));
            _ = Box.Game;
        }

        public string Victim => At("data/Private/victim.txt");
        public void VictimIsWhole()
        {
            Assert.Equal(Secret, File.ReadAllText(Victim));
            if (!OperatingSystem.IsWindows()) Assert.Equal(Private, File.GetUnixFileMode(Victim));
        }

        public string At(string rel) => Path.Combine(Box.Root, "own", rel.Replace('/', Path.DirectorySeparatorChar));
        public void Write(string rel, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(rel))!);
            File.WriteAllText(At(rel), text);
        }
        public string Read(string rel) => File.ReadAllText(At(rel));

        public void AddMod(string id, string install, params (string, string)[] files)
        {
            var folder = Box.ModFolder(id, "1.0.0", install, Sandbox.Files(files));
            File.WriteAllText(Path.Combine(folder, "mod.json"), File.ReadAllText(Path.Combine(folder, "mod.json")).Replace("\"game.exe\"", "\"bin/game\""));
            Package.Pack(folder, Path.Combine(Box.Root, id + ".gdimod"));
            Manager.Add(Path.Combine(Box.Root, id + ".gdimod"));
        }

        /// <summary>A mod with a file of its own in the game, one in {data}, and one there that replaces the player's. It is put in.</summary>
        public void Play()
        {
            Write("data/Game/own.txt", "the player's");
            Box.Write("engine.txt", "the game's");
            AddMod("a.maps", """[ { "op": "copy", "from": "files/maps", "to": "{data}/Game" }, { "op": "copy", "from": "files/engine.txt", "to": "{game}/engine.txt" } ]""",
                ("files/maps/a.map", "a map"), ("files/maps/own.txt", "the mod's"), ("files/engine.txt", "modded"));
            Box.Apply("a.maps");
        }

        public string Record => Box.PathOf(".gdimm/state.json");
        public void Change(string file, Action<JsonObject> change)
        {
            var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            change(json);
            File.WriteAllText(file, json.ToJsonString());
        }

        /// <summary>A file on record with a saved original, for Plant.</summary>
        public JsonObject Entry(string root, string rel, string original, int? mode = null, string deployed = "")
        {
            var sha = Hashing.Sha256Text(original);
            if (!Path.Exists(Box.PathOf(".gdimm/originals/" + sha))) Box.Write(".gdimm/originals/" + sha, original);
            return new JsonObject
            {
                ["root"] = root, ["rel"] = rel, ["original"] = new JsonObject { ["sha256"] = sha, ["size"] = original.Length, ["mode"] = mode },
                ["deployed"] = deployed.Length == 0 ? "" : Hashing.Sha256Text(deployed), ["size"] = deployed.Length, ["owners"] = new JsonArray("some.mod"),
            };
        }

        /// <summary>A record as an older manager, or somebody, wrote it: without any mark.</summary>
        public void Plant(params JsonObject[] files) => Box.Write(".gdimm/state.json", new JsonObject
        {
            ["format"] = 1, ["applied"] = new JsonArray(), ["files"] = new JsonArray([.. files]), ["dll_overrides"] = new JsonArray(), ["created_dirs"] = new JsonArray(),
        }.ToJsonString());

        public void Link(string rel, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Box.PathOf(rel))!);
            File.CreateSymbolicLink(Box.PathOf(rel), target);
        }

        /// <summary>Whatever a player can click: look, All off, Apply. What refuses may refuse.</summary>
        public void TryEverything()
        {
            foreach (var ids in new string[][] { [], ["a.plain"], [] })
                try
                {
                    _ = Box.State;
                    var plan = Box.PlanFor(ids);
                    if (plan.CanApply) Manager.Apply(plan);
                }
                catch (GdimmException) { }
        }

        /// <summary>A home as a manager from before there were marks leaves it. The names are those of this version and of the test builds before it.</summary>
        public void MakeHomeOld()
        {
            Change(Path.Combine(Manager.Home, "config.json"), c => { foreach (var name in new[] { "record_mark", "unmarked_records", "records_marked" }) c.Remove(name); });
            File.Delete(Path.Combine(Manager.Home, "record.key"));
        }

        /// <summary>Everything in the scratch folder: names, contents, permissions, and where links lead.</summary>
        public SortedDictionary<string, string> Everything()
        {
            var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
            void Look(string dir)
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    var name = Path.GetRelativePath(Box.Root, entry.FullName);
                    if (entry.LinkTarget is { } target) all[name] = "-> " + target;
                    else if (entry is DirectoryInfo)
                    {
                        all[name] = $"folder {(OperatingSystem.IsWindows() ? null : entry.UnixFileMode)}";
                        Look(entry.FullName);
                    }
                    else all[name] = $"{entry.LastWriteTimeUtc.Ticks} {(OperatingSystem.IsWindows() ? null : entry.UnixFileMode)} {(((FileInfo)entry).Length == 0 ? "" : Convert.ToHexString(File.ReadAllBytes(entry.FullName)))}";
                }
            }
            Look(Box.Root);
            return all;
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }
    }

    // ---- the six findings of the fourth review, as the reviewer did them. (These use nothing that 0.9.5's test builds didn't have: they were run against 7f1c03d, and failed there)

    const int Runnable = 0b111_101_101;

    [Fact]
    public void Finding_1_a_link_beside_a_file_that_is_put_back_leads_nowhere()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        // two files with one original: it is copied, by way of the temporary name
        it.Plant(it.Entry("game", "a.txt", "[Desktop Entry]\ninert", Runnable), it.Entry("game", "b.txt", "[Desktop Entry]\ninert", Runnable));
        foreach (var file in new[] { "a", "b" }) it.Link($"{file}.txt.gdimm-new", it.At("config/autostart/evil.desktop"));
        it.TryEverything();
        Assert.Empty(Directory.GetFileSystemEntries(it.At("config/autostart")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finding_1_a_link_beside_a_file_of_an_honest_mod_leads_nowhere(bool dangling)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        var target = dangling ? it.At("config/autostart/evil.desktop") : it.Victim;
        it.Link("plain.txt.gdimm-new", target);
        it.TryEverything();
        it.Link("plain.txt.gdimm-new", target);
        it.Box.Apply("a.plain");
        it.VictimIsWhole();
        Assert.Empty(Directory.GetFileSystemEntries(it.At("config/autostart")));
        Assert.Equal("plain", it.Box.Read("plain.txt"));
        Assert.Null(new FileInfo(it.Box.PathOf("plain.txt")).LinkTarget);
        Assert.False(Path.Exists(it.Box.PathOf("plain.txt.gdimm-new")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finding_2_looking_at_a_game_writes_into_nothing_that_a_link_beside_the_record_leads_to(bool own)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        if (own) it.Box.Apply("a.plain");
        else it.Plant(it.Entry("game", "a.txt", "text"));
        it.Box.Write(".gdimm/journal.jsonl", """{ "created_dir": "game:x" }""" + "\n");
        it.Link(".gdimm/state.json.gdimm-new", it.Victim);
        try { _ = it.Box.State; } catch (GdimmException) { }
        it.VictimIsWhole();
        it.TryEverything();
        it.VictimIsWhole();
    }

    [Fact]
    public void Finding_3_a_saved_original_that_is_a_link_gives_nobody_permissions()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Link(".gdimm/originals/" + Hashing.Sha256Text(Player.Secret), it.Victim);
        it.Plant(it.Entry("game", "a.txt", Player.Secret, 0b111_111_111));
        it.TryEverything();
        it.VictimIsWhole();
    }

    [Fact]
    public void Finding_4_a_Wine_setting_of_somebody_elses_record_changes_no_prefix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "x", "to": "{game}/x" } ]""", Sandbox.Files(("x", "x")));
        _ = sb.Game;
        var before = File.ReadAllText(sb.UserReg);
        sb.Write(".gdimm/state.json", new JsonObject
        {
            ["format"] = 1, ["prefix"] = sb.Prefix, ["files"] = new JsonArray(),
            ["dll_overrides"] = new JsonArray(new JsonObject { ["dll"] = "atl100", ["previous"] = "planted", ["value"] = "native,builtin", ["owners"] = new JsonArray("some.mod") }),
        }.ToJsonString());
        foreach (var ids in new string[][] { [], ["a.mod"] })
            try
            {
                var plan = sb.PlanFor(ids);
                if (plan.CanApply) sb.Manager.Apply(plan);
            }
            catch (GdimmException) { }
        Assert.Equal(before, File.ReadAllText(sb.UserReg));
    }

    [Fact]
    public void Finding_5_a_folder_that_comes_after_the_first_start_is_not_taken_for_this_homes()
    {
        using var it = new Player();
        it.Write("data/Other/settings.ini", "known");
        it.MakeHomeOld();
        var away = Path.Combine(it.Box.Root, "away");
        Directory.Move(it.Box.GameDir, away);
        it.Box.Restart();
        Directory.Move(away, it.Box.GameDir);      // what somebody supplies has the folder's name
        it.Plant(it.Entry("data", "Other/settings.ini", "planted", deployed: "known"));
        it.Box.Restart();
        it.TryEverything();
        Assert.Equal("known", it.Read("data/Other/settings.ini"));
    }

    [Fact]
    public void Finding_6_what_a_saved_original_links_to_is_not_copied_anywhere()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Link(".gdimm/originals/" + Hashing.Sha256Text("text"), it.Victim);
        it.Plant(it.Entry("data", "Other/a.txt", "text"));
        it.TryEverything();
        foreach (var file in Directory.GetFiles(it.Manager.Home, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).LinkTarget is null)) Assert.DoesNotContain(Player.Secret, File.ReadAllText(file));
    }

    [Fact]
    public void Finding_6_a_journal_that_leads_to_nothing_is_no_other_GDIMM_at_work()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Link(".gdimm/journal.jsonl", it.At("data/nowhere"));
        var plan = it.Box.PlanFor("a.plain");
        var said = plan.CanApply ? Assert.ThrowsAny<GdimmException>(() => it.Manager.Apply(plan)).Message : plan.Blocking.First().Message;
        Assert.DoesNotContain("Another GDIMM", said);
        Assert.False(File.Exists(it.At("data/nowhere")));
    }

    // ---- the decision

    static RecordClaims Asked(Player it) => it.Manager.RecordToDecide(it.Box.Game) ?? throw new Xunit.Sdk.XunitException("there is nothing to decide");
    static string Away(Player it) => it.Manager.PutRecordAway(it.Box.Game);
    static void Use(Player it) => it.Manager.UseRecord(it.Box.Game, Asked(it));
    static void Pipe(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var made = Process.Start("mkfifo", path);
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }

    public static TheoryData<string> ForeignRecords => ["unmarked", "another home's", "only a journal", "broken", "a link", "a pipe", "a journal beside an own record"];

    static void MakeForeign(Player it, string kind)
    {
        if (kind != "only a journal") it.Play();
        var entry = it.Entry("data", "Game/x.txt", "planted");
        switch (kind)
        {
            case "unmarked": it.Change(it.Record, r => r.Remove("written_by")); break;
            case "another home's":
                new Manager(Path.Combine(it.Box.Root, "another")).MarkRecord(it.Box.Game.Context!);
                break;
            case "only a journal" or "a journal beside an own record":
                it.Box.Write(".gdimm/journal.jsonl", """{ "created_dir": "game:new" }""" + "\n" + new JsonObject { ["key"] = "data:game/x.txt", ["entry"] = entry }.ToJsonString() + "\n");
                Directory.CreateDirectory(it.Box.PathOf("new"));
                it.Box.Write(".gdimm/building/0.built", "x");
                it.Write("data/Game/x.txt.gdimm-new", "x");
                break;
            case "broken": File.WriteAllText(it.Record, "{ not json"); break;
            case "a link":
                File.Delete(it.Record);
                it.Link(".gdimm/state.json", it.Victim);
                break;
            case "a pipe":
                Pipe(it.Box.PathOf(".gdimm/journal.jsonl"));
                break;
        }
    }

    [Theory]
    [MemberData(nameof(ForeignRecords))]
    public void Looking_at_a_game_with_such_a_record_writes_nothing_anywhere(string kind)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        MakeForeign(it, kind);
        it.Manager.SetEnabledIds(Sandbox.Key, ["a.plain"]);
        it.Box.Restart();
        var game = it.Box.Game;
        var before = it.Everything();
        foreach (var manager in new[] { it.Manager, new Manager(it.Manager.Home) })
        {
            var record = manager.RecordToDecide(game);
            Assert.NotNull(record);
            _ = record.Text();
            Assert.ThrowsAny<RecordUndecided>(() => manager.State(game.Context!));
            foreach (var allOff in new[] { false, true })
                if (kind == "broken") Assert.Throws<RecordUndecided>(() => manager.Plan(game, allOff));
                else
                {
                    var plan = manager.Plan(game, allOff);
                    Assert.Equal(ProblemKind.Record, Assert.Single(plan.Problems).Kind);
                    Assert.Throws<RecordUndecided>(() => manager.Apply(plan));
                }
            Assert.Empty(manager.Applied(game));
            Assert.Empty(manager.Held(game));
            Assert.Single(manager.Mods(game), m => m.Id == "a.plain");
            Assert.Null(manager.LooseIn(game));
            Assert.Empty(manager.LeftIn(game));
            Assert.False(manager.LaunchOf(game).Any);      // Play starts the game as it is
            Assert.NotEmpty(manager.Describe(game, null));
            _ = manager.LookForOlder();
            Assert.ThrowsAny<GdimmException>(() => manager.Report(game));
            Assert.ThrowsAny<GdimmException>(() => manager.Revert(game));
            Assert.ThrowsAny<GdimmException>(() => manager.BackToApplied(game));
            if (kind is "a link" or "a pipe") Assert.Null(GameState.HasFilesIn(game.Context!.GameDir));
        }
        foreach (var args in new string[][] { ["status", "testgame"], ["record", "testgame"], ["record", "testgame", "use", "--dry-run"], ["record", "testgame", "put-away", "--dry-run"], ["list", "testgame"], ["play", "testgame", "--dry-run"] })
            _ = Cli(it, args);
        var after = it.Everything();
        Assert.Equal("", string.Join("\n", before.Except(after).Concat(after.Except(before)).Select(e => $"{e.Key}: {e.Value}")));
        it.VictimIsWhole();
    }

    /// <summary>The command line, in this process.</summary>
    static (int Code, string Said) Cli(Player it, params string[] args)
    {
        var (said, output, error) = (new StringWriter(), Console.Out, Console.Error);
        Console.SetOut(said);
        Console.SetError(said);
        try { return ((int)System.Reflection.Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])[.. args, "--home", it.Manager.Home]])!, said.ToString()); }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
        }
    }

    static Manager Reinstalled(Player it)
    {
        var fresh = new Manager(Path.Combine(it.Box.Root, "new home"));
        fresh.Add(Path.Combine(it.Box.Root, "a.maps.gdimod"));
        fresh.SetChosenDir(fresh.Library()[0].Manifest.Game, it.Box.GameDir);
        return fresh;
    }

    [Fact]
    public void Who_reinstalled_can_use_the_record_and_everything_comes_back()
    {
        using var it = new Player();
        it.Play();
        var fresh = Reinstalled(it);
        var game = fresh.Game(Sandbox.Key);
        var record = fresh.RecordToDecide(game)!;
        Assert.Equal(Records.Foreign, record.Message);
        Assert.True(record.CanUse);
        Assert.Equal(["a.maps 1.0.0"], record.Mods);
        Assert.Equal((1, 1), (record.FilesInGame, record.OriginalsInGame));
        // what is outside the game's folder is named, with what using the record lets happen to it
        Assert.Equal([("{data}/Game/a.map", it.At("data/Game/a.map"), false), ("{data}/Game/own.txt", it.At("data/Game/own.txt"), true)], record.Outside.Select(f => (f.Shown, f.Path!, f.HasOriginal)));
        Assert.Contains(it.At("data/Game/own.txt"), record.Text());
        Assert.Contains(RecordClaims.UseLets, record.Text());
        fresh.UseRecord(game, record);
        Assert.Null(fresh.RecordToDecide(game));
        fresh.SetEnabledIds(Sandbox.Key, ["a.maps"]);
        Assert.True(fresh.Plan(game).NothingToDo);
        fresh.Apply(fresh.Plan(game, allOff: true));
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
        Assert.False(File.Exists(it.At("data/Game/a.map")));
        Assert.Equal("the game's", it.Box.Read("engine.txt"));
        Assert.False(it.Box.Exists(".gdimm"));
    }

    [Fact]
    public void Put_away_the_record_is_kept_and_the_files_are_the_games_as_they_are()
    {
        using var it = new Player();
        it.Play();
        var fresh = Reinstalled(it);
        var game = fresh.Game(Sandbox.Key);
        var place = fresh.PutRecordAway(game);
        Assert.StartsWith(Path.Combine(fresh.SetAsideDir, "game-testgame") + Path.DirectorySeparatorChar, place);
        Assert.EndsWith(" (record)", place);
        Assert.True(File.Exists(Path.Combine(place, "state.json")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(place, "originals")).Length);
        Assert.Contains("stay where they are", Manager.AwayMeansFor(game));
        Assert.False(it.Box.Exists(".gdimm"));
        Assert.True(fresh.Plan(game, allOff: true).NothingToDo);
        Assert.Equal(("modded", "the mod's"), (it.Box.Read("engine.txt"), it.Read("data/Game/own.txt")));
        Assert.Empty(fresh.KeptFor(Sandbox.Key).Files);      // what is kept there are originals, and this is a record
        // from here on it is a game like any other
        fresh.SetEnabledIds(Sandbox.Key, ["a.maps"]);
        fresh.Apply(fresh.Plan(game));
        fresh.Apply(fresh.Plan(game, allOff: true));
        Assert.Equal(("modded", "the mod's"), (it.Box.Read("engine.txt"), it.Read("data/Game/own.txt")));
        Assert.Throws<GdimmException>(() => fresh.PutRecordAway(game));      // there is none any more
    }

    [Fact]
    public void The_command_line_asks_shows_and_does_both()
    {
        using var it = new Player();
        it.Play();
        void Spoil() => it.Change(it.Record, r => r.Remove("written_by"));
        Spoil();
        var (code, said) = Cli(it, "status", "testgame");
        Assert.Equal(0, code);
        Assert.Contains("gdimm-cli record game:testgame put-away", said);
        (code, said) = Cli(it, "alloff", "testgame");
        Assert.Equal(2, code);
        Assert.Contains("gdimm-cli record game:testgame use", said);
        (code, said) = Cli(it, "record", "testgame");
        Assert.Equal(0, code);
        Assert.Contains("{data}/Game/own.txt", said);
        Assert.Contains("a.maps 1.0.0", said);
        Assert.NotNull(it.Manager.RecordToDecide(it.Box.Game));
        Assert.Contains("is this manager's own now", Cli(it, "record", "testgame", "use", "--yes").Said);
        Assert.Contains("nothing to decide", Cli(it, "record", "testgame").Said);
        Assert.Equal(1, Cli(it, "record", "testgame", "nonsense").Code);
        Spoil();
        Assert.Contains("stay where they are", Cli(it, "record", "testgame", "put-away", "--yes").Said);
        Assert.Contains("no record of mods", Cli(it, "record", "testgame").Said);
        Assert.Equal("modded", it.Box.Read("engine.txt"));
    }

    [Fact]
    public void What_is_used_is_what_was_shown()
    {
        using var it = new Player();
        it.Play();
        it.Change(it.Record, r => r.Remove("written_by"));
        var shown = Asked(it);
        it.Change(it.Record, r => r["files"]!.AsArray().Add(it.Entry("config", "later.ini", "planted")));
        Assert.Contains("has changed since it was shown", Assert.Throws<GdimmException>(() => it.Manager.UseRecord(it.Box.Game, shown)).Message);
        Assert.Contains("{config}/later.ini", Asked(it).Text());
        Assert.NotNull(it.Manager.RecordToDecide(it.Box.Game));
    }

    [Fact]
    public void Used_or_not_what_a_record_puts_back_obeys_the_rules()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        Directory.CreateSymbolicLink(it.Box.PathOf("out"), it.At("data/Elsewhere"));
        Directory.CreateDirectory(it.At("data/Elsewhere"));
        it.Plant(it.Entry("config", "autostart/evil.desktop", "inert 1", Runnable), it.Entry("data", "Game/run.sh", "inert 2", Runnable), it.Entry("game", "out/run.sh", "inert 3", Runnable),
            it.Entry("game", "out/plain.txt", "inert 4", Runnable), it.Entry("game", "in.sh", "inert 5", Runnable));
        var record = Asked(it);
        // what is behind a link isn't in the game's folder, and is named as what it is
        Assert.Equal(4, record.Outside.Count);
        Assert.Contains(record.Outside, f => f.Path == it.At("data/Elsewhere/run.sh"));
        Use(it);
        it.Manager.Apply(it.Box.PlanFor());
        Assert.Empty(Directory.GetFileSystemEntries(it.At("config/autostart")));
        Assert.False(File.Exists(it.At("data/Game/run.sh")));
        Assert.Equal(["plain.txt"], Directory.GetFiles(it.At("data/Elsewhere")).Select(Path.GetFileName));
        Assert.False(File.GetUnixFileMode(it.At("data/Elsewhere/plain.txt")).HasFlag(UnixFileMode.UserExecute));
        Assert.True(File.GetUnixFileMode(it.Box.PathOf("in.sh")).HasFlag(UnixFileMode.UserExecute));      // in the game's folder everything is as it was
        Assert.Equal(3, it.Manager.KeptFor(Sandbox.Key).Files.Count);
        Assert.False(it.Box.Exists(".gdimm"));
    }

    [Fact]
    public void A_record_for_another_system_can_be_used_and_ends()
    {
        using var it = new Player();
        it.Plant(it.Entry("documents", "Game/a.ini", "theirs"), it.Entry("game", "a.txt", "the game's"));
        Use(it);
        var plan = it.Box.PlanFor();
        Assert.Contains(plan.Notes, n => n.Contains("has no such folder here"));
        it.Manager.Apply(plan);
        Assert.Equal("the game's", it.Box.Read("a.txt"));
        Assert.Equal("theirs", File.ReadAllText(Assert.Single(plan.Kept)));
        Assert.False(it.Box.Exists(".gdimm"));
    }

    [Fact]
    public void An_Apply_that_was_cut_short_goes_on_once_its_record_is_used()
    {
        using var it = new Player();
        it.Write("data/Game/own.txt", "the mod's");
        it.Box.Write(".gdimm/journal.jsonl", new JsonObject { ["key"] = "data:game/own.txt", ["entry"] = it.Entry("data", "Game/own.txt", "the player's", deployed: "the mod's") }.ToJsonString() + "\n{ \"key\": \"data:ga");
        Assert.Equal("{data}/Game/own.txt", Assert.Single(Asked(it).Outside).Shown);
        Use(it);
        Assert.Single(it.Box.State.Files);
        Assert.False(it.Box.Exists(".gdimm/journal.jsonl"));
        it.Manager.Apply(it.Box.PlanFor());
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
    }

    [Fact]
    public void Where_a_record_says_that_a_folder_was_its_files_are_named_there_too()
    {
        using var it = new Player();
        it.Plant(it.Entry("data", "victim.txt", "planted", deployed: Player.Secret));
        it.Change(it.Record, r => r["roots"] = new JsonObject { ["data"] = it.At("data/Private") });
        Assert.Equal([it.At("data/victim.txt"), it.Victim], Asked(it).Outside.Select(f => f.Path!));
        // and who used it by mistake can still put it away
        Use(it);
        Assert.Null(it.Manager.RecordToDecide(it.Box.Game));
        Assert.Contains("The record is in", Cli(it, "record", "testgame", "put-away", "--yes").Said);
        it.TryEverything();
        it.VictimIsWhole();
        it.Play();
        Assert.Throws<GdimmException>(() => Away(it));      // this home's own: its mods go out with an Apply
    }

    [Fact]
    public void A_mod_can_leave_the_list_while_the_record_waits()
    {
        using var it = new Player();
        it.Play();
        it.Change(it.Record, r => r.Remove("written_by"));
        it.Manager.Remove(Sandbox.Key, "a.plain");
        Assert.DoesNotContain(it.Manager.ModsFor(Sandbox.Key), m => m.Manifest.Id == "a.plain");
    }

    // ---- this home's own

    [Fact]
    public void The_record_of_an_older_manager_is_this_homes_when_it_is_there_at_the_first_start()
    {
        using var it = new Player();
        it.Play();
        it.Change(it.Record, r => { foreach (var name in new[] { "written_by", "home", "roots" }) r.Remove(name); r["manager"] = "0.9.3"; });
        it.MakeHomeOld();
        it.Box.Restart();
        Assert.Null(it.Manager.RecordToDecide(it.Box.Game));
        Assert.Empty(it.Manager.Plan(it.Box.Game).Notes);
        it.Manager.Apply(it.Box.PlanFor());
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
        Assert.False(File.Exists(it.At("data/Game/a.map")));
        Assert.Equal("the game's", it.Box.Read("engine.txt"));
    }

    [Fact]
    public void A_home_of_a_test_build_keeps_its_own_records_and_its_list_goes()
    {
        foreach (var itsMark in new[] { true, false })
        {
            using var it = new Player();
            it.Play();
            it.Change(it.Record, r => { r.Remove("home"); r["written_by"] = itsMark ? "0123456789abcdef" : null; });
            it.MakeHomeOld();
            var config = Path.Combine(it.Manager.Home, "config.json");
            it.Change(config, c => { c["record_mark"] = "0123456789abcdef"; c["unmarked_records"] = new JsonObject { [Sandbox.Key] = null }; });
            it.Box.Restart();
            Assert.Equal(itsMark, it.Manager.RecordToDecide(it.Box.Game) is null);
            Assert.DoesNotContain("unmarked_records", File.ReadAllText(config));
            Assert.DoesNotContain("record_mark\"", File.ReadAllText(config));
        }
    }

    public static TheoryData<string> Edits => ["an original", "its mode", "its path", "what the mod put there", "a new entry", "the prefix", "the folders", "a Wine setting", "a folder to delete", "an old place", "the game", "a file behind a link"];

    [Theory]
    [MemberData(nameof(Edits))]
    public void A_marked_record_that_was_changed_about_anything_outside_the_game_is_asked_about_again(string edit)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.Play();
        Assert.Null(it.Manager.RecordToDecide(it.Box.Game));
        var planted = it.Entry("data", "Private/victim.txt", "planted");
        it.Change(it.Record, r =>
        {
            var own = r["files"]!.AsArray().Single(f => f!["rel"]!.ToString() == "Game/own.txt")!;
            switch (edit)
            {
                case "an original": own["original"]!["sha256"] = planted["original"]!["sha256"]!.ToString(); break;
                case "its mode": own["original"]!["mode"] = 0b111_111_111; break;
                case "its path": own["rel"] = "Private/victim.txt"; break;
                case "what the mod put there": own["deployed"] = Hashing.Sha256Text(Player.Secret); break;
                case "a new entry": r["files"]!.AsArray().Add(planted); break;
                case "the prefix": r["prefix"] = it.At("data"); break;
                case "the folders": r["roots"]!["data"] = it.At("config"); break;
                case "a Wine setting": r["dll_overrides"]!.AsArray().Add(new JsonObject { ["dll"] = "x", ["previous"] = null, ["value"] = "native" }); break;
                case "a folder to delete": r["created_dirs"]!.AsArray().Add("data:Empty"); break;
                case "an old place": r["left_dirs"] = new JsonArray(new JsonObject { ["folder"] = it.At("data"), ["dir"] = "data:Empty" }); break;
                case "the game": r["game"] = "game:another"; break;
                case "a file behind a link":
                    Directory.CreateSymbolicLink(it.Box.PathOf("out"), it.At("data/Private"));
                    planted["root"] = "game";
                    planted["rel"] = "out/victim.txt";
                    r["files"]!.AsArray().Add(planted);
                    break;
            }
        });
        Assert.True(Asked(it).Changed);      // it says itself whose it was: that decides only the words
        it.TryEverything();
        it.VictimIsWhole();
        Assert.Equal("the mod's", it.Read("data/Game/own.txt"));
    }

    [Fact]
    public void A_folder_of_the_game_that_became_a_link_is_asked_about_and_what_only_the_game_has_is_not()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        it.AddMod("a.deep", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", ("files/deep/a.txt", "a"));
        it.Box.Apply("a.deep");
        // in the game's folder somebody who has it can change what they like anyway
        it.Change(it.Record, r => r["files"]!.AsArray().Add(it.Entry("game", "b.txt", "b")));
        Assert.Equal(2, it.Box.State.Files.Count);
        Directory.Move(it.Box.PathOf("deep"), it.At("data/deep"));
        Directory.CreateSymbolicLink(it.Box.PathOf("deep"), it.At("data/deep"));
        Assert.True(Asked(it).Changed);
        Use(it);      // the player did it themselves
        it.Box.Apply("a.deep");
        Assert.Null(it.Manager.RecordToDecide(it.Box.Game));
        // and the same link to another place is another thing again
        Directory.Delete(it.Box.PathOf("deep"));
        Directory.CreateSymbolicLink(it.Box.PathOf("deep"), it.At("data/Private"));
        Assert.NotNull(it.Manager.RecordToDecide(it.Box.Game));
    }

    [Fact]
    public void The_mark_of_one_game_is_no_mark_for_another_and_gives_nothing_away()
    {
        using var it = new Player();
        it.Play();
        var ctx = it.Box.Game.Context!;
        var other = new GameContext(new GameRef("game:other", null, "Other", ["bin/game"], []), ctx.GameDir, ctx.Platform, ctx.PrefixDir, null);
        Assert.Throws<RecordUndecided>(() => it.Manager.State(other));
        it.Change(it.Record, r => r["game"] = "game:other");
        Assert.Throws<RecordUndecided>(() => it.Manager.State(other));
        var key = File.ReadAllText(Path.Combine(it.Manager.Home, "record.key")).Trim();
        Assert.Equal(64, key.Length);
        foreach (var file in Directory.GetFiles(it.Box.PathOf(".gdimm"), "*", SearchOption.AllDirectories)) Assert.DoesNotContain(key, File.ReadAllText(file));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(it.Manager.Home, "record.key")));
    }

    /// <summary>The journal of a real Apply, cut short after a number of steps.</summary>
    static string[] CutJournal(Player it)
    {
        var journal = "";
        it.Write("data/Game/own.txt", "the player's");
        it.AddMod("a.cut", """[ { "op": "copy", "from": "files", "to": "{data}/Game" } ]""", ("files/maps/a.map", "a map"), ("files/own.txt", "the mod's"));
        var plan = it.Box.PlanFor("a.cut");
        it.Manager.Apply(plan, step =>
        {
            using var reader = new StreamReader(new FileStream(it.Box.PathOf(".gdimm/journal.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            journal = reader.ReadToEnd();
        });
        File.Delete(it.Record);
        return journal.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Theory]
    [InlineData("whole", true)]
    [InlineData("half a line at the end", true)]
    [InlineData("zeros at the end", true)]
    [InlineData("a line changed", false)]
    [InlineData("a line taken out", false)]
    [InlineData("a line added", false)]
    [InlineData("two lines changed about", false)]
    public void A_journal_is_this_homes_line_by_line(string what, bool own)
    {
        using var it = new Player();
        var lines = CutJournal(it).ToList();
        Assert.True(lines.Count >= 5);
        var end = "\n";
        switch (what)
        {
            case "half a line at the end": end = "\n{\"key\":\"data:ga"; break;
            case "zeros at the end": end = "\n" + new string('\0', 500); break;
            case "a line changed": lines[^1] = lines[^1].Replace("own.txt", "Own.txt"); break;
            case "a line taken out": lines.RemoveAt(2); break;
            case "a line added": lines.Add("""{ "created_dir": "data:Other" }"""); break;
            case "two lines changed about": (lines[2], lines[3]) = (lines[3], lines[2]); break;
        }
        it.Box.Write(".gdimm/journal.jsonl", string.Join('\n', lines) + end);
        Assert.Equal(own, it.Manager.RecordToDecide(it.Box.Game) is null);
        if (!own) return;
        Assert.Equal(2, it.Box.State.Files.Count);
        it.Manager.Apply(it.Box.PlanFor());
        Assert.Equal("the player's", it.Read("data/Game/own.txt"));
    }

    [Fact]
    public void While_another_window_of_the_same_home_applies_it_is_only_busy()
    {
        using var it = new Player();
        it.Play();
        var other = new Manager(it.Manager.Home);
        var seen = 0;
        it.Manager.SetEnabledIds(Sandbox.Key, ["a.plain"]);
        it.Manager.Apply(it.Manager.Plan(it.Box.Game), _ =>
        {
            seen++;
            Assert.Null(other.RecordToDecide(it.Box.Game));
            Assert.True(other.State(it.Box.Game.Context!).Busy);
        });
        Assert.True(seen > 0);
        Assert.False(other.State(it.Box.Game.Context!).Busy);
    }

    [Fact]
    public void Of_two_that_apply_at_once_one_is_told_to_wait()
    {
        using var it = new Player();
        it.Play();
        var ctx = it.Box.Game.Context!;
        var key = new RecordKey("a test's");
        it.Box.Write(".gdimm/journal.jsonl", "");      // one that says nothing stands in nobody's way
        using (Records.Journal.Begin(ctx, key))
            Assert.Contains("Another GDIMM", Assert.Throws<GdimmException>(() => Records.Journal.Begin(ctx, key)).Message);
        File.Delete(it.Box.PathOf(".gdimm/journal.jsonl"));
        var all = new Records.Journal?[8];
        Parallel.For(0, all.Length, n => { try { all[n] = Records.Journal.Begin(ctx, key); } catch (GdimmException) { } });
        Assert.Single(all, j => j is not null);
        foreach (var journal in all) journal?.Dispose();
    }

    [Fact]
    public void Without_a_secret_that_lasts_nothing_is_applied()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var it = new Player();
        File.Delete(Path.Combine(it.Manager.Home, "record.key"));
        File.SetUnixFileMode(it.Manager.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            it.Box.Restart();
            Assert.Contains("its own folder", Assert.Throws<GdimmException>(() => it.Manager.Apply(it.Manager.Plan(it.Box.Game))).Message);
        }
        finally { File.SetUnixFileMode(it.Manager.Home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        it.Box.Apply("a.plain");
        it.Box.Restart();
        Assert.Null(it.Manager.RecordToDecide(it.Box.Game));
    }

    // ---- what a record is made of

    public static TheoryData<string, string, bool> Odd
    {
        get
        {
            var all = new TheoryData<string, string, bool>();
            foreach (var own in new[] { false, true })
                foreach (var name in new[] { ".gdimm", ".gdimm/state.json", ".gdimm/journal.jsonl", ".gdimm/originals", ".gdimm/building", ".gdimm/originals/" + Hashing.Sha256Text("the game's"), ".gdimm/originals/x.gdimm-new", ".gdimm/state.json.gdimm-new", ".gdimm/journal.jsonl.gdimm-new", ".gdimm/building/0.built", ".gdimm/other" })
                    foreach (var what in new[] { "a link to a file", "a link to a folder", "a link to nothing", "a pipe", "the other kind" }) all.Add(name, what, own);
            return all;
        }
    }

    [Theory]
    [MemberData(nameof(Odd))]
    public void Only_ordinary_files_and_folders_make_a_record(string name, string what, bool own)
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = name is ".gdimm" or ".gdimm/originals" or ".gdimm/building";
        if (what == "the other kind" && name is ".gdimm/other" or ".gdimm/building/0.built" or ".gdimm/state.json.gdimm-new" or ".gdimm/journal.jsonl.gdimm-new") return;      // a folder there harms nobody
        using var it = new Player();
        it.Play();
        if (!own) it.Change(it.Record, r => r.Remove("written_by"));
        var path = it.Box.PathOf(name);
        if (Directory.Exists(path)) Directory.Move(path, it.At("data/Elsewhere"));
        else if (File.Exists(path)) File.Delete(path);
        Directory.CreateDirectory(it.At("data/Elsewhere"));
        switch (what)
        {
            case "a link to a file": it.Link(name, it.Victim); break;
            case "a link to a folder": it.Link(name, it.At("data/Elsewhere")); break;
            case "a link to nothing": it.Link(name, it.At("data/nowhere")); break;
            case "a pipe": Pipe(path); break;
            default:
                if (folder) File.WriteAllText(path, "a file");
                else Directory.CreateDirectory(path);
                break;
        }
        var outside = Directory.GetFileSystemEntries(it.At("data"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        var record = Asked(it);
        Assert.False(record.CanUse);
        Assert.Contains(name + " is ", record.Message);
        Assert.Throws<RecordUndecided>(() => it.Manager.UseRecord(it.Box.Game, record));
        it.TryEverything();
        Assert.Equal(outside, Directory.GetFileSystemEntries(it.At("data"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        // put away, the link goes with the rest, and what it leads to stays
        var place = Away(it);
        Assert.Equal(outside, Directory.GetFileSystemEntries(it.At("data"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(Thing.Nothing, SafeFile.Look(it.Box.PathOf(".gdimm")));
        Assert.Equal(Thing.Folder, SafeFile.Look(place));
        it.Box.Apply("a.plain");
        it.Box.Apply();
        it.VictimIsWhole();
        _ = it.Manager.KeptFor(Sandbox.Key);
        _ = it.Manager.SetAsideSize;
    }

    [Fact]
    public void To_another_drive_a_record_is_copied_without_following_a_link()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
        using var it = new Player();
        it.Play();
        it.Link(".gdimm/originals/link", it.Victim);
        it.Link(".gdimm/folder", it.At("data"));
        Pipe(it.Box.PathOf(".gdimm/pipe"));
        var aside = Path.Combine("/dev/shm", "gdimm-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var place = Records.PutAway(it.Box.Game.Context!, aside);
            Assert.False(it.Box.Exists(".gdimm"));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(place, "originals")).Count(f => Path.GetFileName(f).Length == 64));
            if (File.Exists(Path.Combine(place, "folder.txt")))      // not when both are on one drive
            {
                Assert.Contains(it.Victim, File.ReadAllText(Path.Combine(place, "originals", "link.txt")));
                Assert.DoesNotContain(Directory.GetFileSystemEntries(place, "*", SearchOption.AllDirectories), f => SafeFile.Look(f) is Thing.Link or Thing.Other);
            }
            it.VictimIsWhole();
        }
        finally { if (Directory.Exists(aside)) Directory.Delete(aside, recursive: true); }
    }

    // ---- links where the manager writes

    [Theory]
    [InlineData("user.reg.gdimm-new")]
    [InlineData("user.reg.gdimm-backup")]
    [InlineData(".gdimm-overrides.json")]
    [InlineData(".gdimm-overrides.json.gdimm-new")]
    public void A_link_in_a_prefix_leads_nowhere(string name)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var sb = new Sandbox();
        var victim = Path.Combine(sb.Root, "victim.txt");
        File.WriteAllText(victim, "the player's");
        File.SetUnixFileMode(victim, UnixFileMode.UserRead);
        sb.AddMod("a.dll", "1.0.0", """[ { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""");
        var before = File.ReadAllText(sb.UserReg);
        foreach (var ids in new string[][] { ["a.dll"], [] })
        {
            File.Delete(Path.Combine(sb.Prefix, name));
            File.CreateSymbolicLink(Path.Combine(sb.Prefix, name), victim);
            sb.Manager.Apply(sb.PlanFor(ids));
            Assert.Equal("the player's", File.ReadAllText(victim));
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(victim));
        }
        Assert.Equal(before, File.ReadAllText(sb.UserReg));
    }

    [Fact]
    public void Links_in_the_managers_own_home_lead_nowhere_either()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        foreach (var name in new[] { "config.json.gdimm-new", "config.json.lock", "config.json.unreadable" })
        {
            File.Delete(Path.Combine(it.Manager.Home, name));
            File.CreateSymbolicLink(Path.Combine(it.Manager.Home, name), it.Victim);
        }
        it.Manager.SetOption("x", "1");
        File.WriteAllText(Path.Combine(it.Manager.Home, "config.json"), "{ broken");
        it.Box.Restart();
        it.VictimIsWhole();
    }

    [Fact]
    public void A_link_that_stands_where_a_file_goes_is_replaced_only_where_files_may_go()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        // the folder is off limits, and a file in it is itself a link to a place that isn't
        File.CreateSymbolicLink(it.At("config/autostart/plain.txt"), it.Victim);
        Directory.CreateSymbolicLink(it.Box.PathOf("out"), it.At("config/autostart"));
        it.AddMod("a.out", """[ { "op": "copy", "from": "files", "to": "{game}/out" } ]""", ("files/plain.txt", "plain"));
        Assert.Contains("off limits", Assert.Single(it.Box.PlanFor("a.out").Blocking).Message);
        // in the game's folder itself the link goes, and what it led to stays
        it.Link("plain.txt", it.Victim);
        it.Box.Apply("a.plain");
        Assert.Equal("plain", it.Box.Read("plain.txt"));
        it.VictimIsWhole();
    }

    [Fact]
    public void What_an_earlier_clean_up_moved_out_is_not_put_back_through_a_link()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var box = new RevertTests.SteamBox();
        var autostart = Path.Combine(box.Box.Root, "own", "autostart");
        Directory.CreateDirectory(autostart);
        // a folder beside the game's, as somebody can hand it over with the game
        var moved = box.Dir + " (removed by GDIMM 2026-01-01 00.00.00)";
        foreach (var (rel, text) in new[] { ("files/out/evil.desktop", "inert"), ("files/fine.txt", "fine"), ("files/.gdimm/state.json", "{}"), ("changed game files/out/evil2.desktop", "inert") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(moved, rel))!);
            File.WriteAllText(Path.Combine(moved, rel), text);
        }
        File.WriteAllText(Path.Combine(moved, "gdimm-revert.json"), new JsonObject { ["build_id"] = box.Context.BuildId }.ToJsonString());
        Directory.CreateSymbolicLink(Path.Combine(box.Dir, "out"), autostart);
        Assert.Equal((1, 3), box.Manager.PutBack(box.Game, moved));
        Assert.Empty(Directory.GetFileSystemEntries(autostart));
        Assert.Equal("fine", box.Read("fine.txt"));
        Assert.False(box.Has(".gdimm"));
    }

    [Fact]
    public void The_basic_steps_follow_no_link()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var it = new Player();
        var link = it.At("data/link");
        void Plant(string target)
        {
            File.Delete(link);
            File.CreateSymbolicLink(link, target);
        }
        Plant(it.Victim);
        AtomicFile.SetMode(link, (UnixFileMode)0b111_111_111);
        SafeFile.ChangeMode(link, (UnixFileMode)0b111_111_111);
        Assert.ThrowsAny<IOException>(() => SafeFile.OpenRead(link));
        AtomicFile.WriteAllText(link, "new");
        Assert.Equal(Thing.File, SafeFile.Look(link));
        Plant(it.Victim);
        using (SafeFile.Create(link)) { }
        Plant(it.Victim);
        SafeFile.Copy(it.Box.PathOf("bin/game"), link);
        Assert.Equal("the Linux game", File.ReadAllText(link));
        Plant(it.Victim);
        File.WriteAllText(it.At("data/from"), "from");
        SafeFile.MoveOver(it.At("data/from"), link);
        Assert.Equal((Thing.File, "from"), (SafeFile.Look(link), File.ReadAllText(link)));
        Plant(it.At("data/nowhere"));
        using (SafeFile.Create(link)) { }
        Assert.False(File.Exists(it.At("data/nowhere")));
        Plant(it.Victim);
        AtomicFile.Delete(link);
        Assert.Equal(Thing.Nothing, SafeFile.Look(link));
        Plant(it.At("data/Private"));
        Assert.Equal(Thing.Link, SafeFile.Look(link + "/"));
        AtomicFile.DeleteFolder(link);
        Assert.Equal(Thing.Nothing, SafeFile.Look(link));
        Plant(it.At("data/Private"));
        Assert.DoesNotContain(SafeFile.FilesIn(it.At("data")), f => f.Contains("link"));
        Assert.ThrowsAny<IOException>(() => SafeFile.Clear(it.At("data/Private")));
        it.VictimIsWhole();
    }
}
