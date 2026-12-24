using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gdimm.Core;

namespace Gdimm.Cli;

static class Program
{
    const string Help = """
        gdimm: the Green Dragon Inn Mod Manager, command line

        FOR PLAYERS
          gdimm games                      the games on this PC that have mods in the list
          gdimm add FILE...                add mods (.gdimod files, or a zip of them) and plugins (.gdiplugin)
          gdimm updates [--install]        look for newer versions of your mods and plugins; with --install, get them
          gdimm list [GAME]                the mods and whether each is on
          gdimm on GAME ID...              switch mods on and apply
          gdimm off GAME ID...             switch mods off and apply
          gdimm set GAME ID...             exactly these on, all others off
          gdimm alloff GAME                back to the normal game
          gdimm apply GAME                 make the game match the list again (after a game update, or Steam's Verify)
          gdimm status GAME                what is in the game now, and its fingerprint
          gdimm compare GAME [FILE]        compare with a friend's status (pasted, or from a file)
          gdimm option GAME ID [NAME [VALUE]]   a mod's settings; VALUE "default" resets one
          gdimm remove GAME ID             take a mod's file out of the list
          gdimm folder GAME [DIR|auto]     say where a game is, when Steam doesn't know it
          gdimm same GAME GAME             two entries are one game under different ids: show their mods together
          gdimm separate ID                take that back (ID as "gdimm games" shows it, like game:lotr-bfme2)
          gdimm prefix GAME [DIR|auto]     Linux: the Wine/Proton prefix of a game that Steam doesn't run

        FOR MOD MAKERS
          gdimm init DIR                   start a mod: writes an example mod.json
          gdimm pack DIR [-o OUT]          build the .gdimod, or the .gdiplugin for a folder with plugin.json
                                           (a test build: its version gets a -dev label)
          gdimm pack DIR --release         build a release; refuses a version number that was already used
          gdimm pack DIR --bump patch|minor|major [--release]   raise the version in mod.json first
          gdimm inspect FILE|DIR           what a mod is and what it would do
          gdimm delta ORIGINAL MODIFIED -o FILE   the difference between two versions of a file, for a "delta" step
          gdimm sha256 FILE...             hashes for a patch step's "expect"
          gdimm feed DIR [--base-url URL]  write feed.json for a folder of released files, for the mods' "updates" address
          gdimm plugins                    the plugins that are added
          gdimm steam                      every Steam game found on this PC, with its number and build
          gdimm known                      the ids we have agreed on for games (games.json); pack checks against them

        GAME is a part of the game's name, or its Steam number.
        Options: --dry-run (show, change nothing), --home DIR (another list of mods), --yes
        """;

    static bool _dryRun;
    static bool _yes;

    static int Main(string[] argv)
    {
        var args = new List<string>(argv);
        string? home = Take(args, "--home");
        _dryRun = Flag(args, "--dry-run") || Flag(args, "-n");
        _yes = Flag(args, "--yes") || Flag(args, "-y");
        if (args.Count == 0 || args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(Help);
            return 0;
        }
        try
        {
            var command = args[0];
            args.RemoveAt(0);
            switch (command)
            {
                case "version": Console.WriteLine($"gdimm {ManagerInfo.Version} (package format {ManagerInfo.Format})"); return 0;
                case "init": return Init(args);
                case "pack": return Pack(args);
                case "inspect": return Inspect(args);
                case "delta": return MakeDelta(args);
                case "feed":
                {
                    var baseUrl = Take(args, "--base-url");
                    var output = Take(args, "-o");
                    Need(args, 1, "feed DIR [-o FILE] [--base-url URL]");
                    var (file, count) = Updates.WriteFeed(args[0], output, baseUrl);
                    Console.WriteLine($"{file}: {count} package{(count == 1 ? "" : "s")}. Upload it next to the files; a mod's \"updates\" is this file's address.");
                    return 0;
                }
                case "sha256":
                    foreach (var file in args) Console.WriteLine($"{Hashing.Sha256File(file)}  {file}");
                    return 0;
                case "known":
                    foreach (var game in KnownGames.All)
                        Console.WriteLine($"{game.Key,-16} {game.Name}   ({string.Join(", ", game.Probe)}){(game.Also.Count > 0 ? "   also: " + string.Join(", ", game.Also) : "")}");
                    return 0;
                case "steam":
                    foreach (var game in Steam.Games()) Console.WriteLine($"{game.AppId,-9} build {game.BuildId,-10} {game.Name}\n{"",-30}{game.Dir}");
                    return 0;
            }
            var manager = new Manager(home);
            foreach (var problem in manager.LibraryProblems) Console.Error.WriteLine("note: " + problem);
            switch (command)
            {
                case "games": return Games(manager);
                case "add":
                    if (args.Count == 0) throw new GdimmException("add: name the mod files");
                    var older = Flag(args, "--older");
                    foreach (var file in args)
                        foreach (var result in manager.Add(file, allowOlder: older)) Console.WriteLine(result.Message);
                    return 0;
                case "list": return List(manager, args);
                case "plugins":
                    foreach (var plugin in manager.Plugins()) Console.WriteLine($"{plugin.Id,-28} {plugin.Version,-12} {plugin.Name}  (for {plugin.Game.Name})");
                    if (manager.Plugins().Count == 0) Console.WriteLine("No plugins.");
                    return 0;
                case "updates": return CheckUpdates(manager, Flag(args, "--install"));
                case "on" or "off" or "set" or "alloff" or "apply": return Switch(manager, command, args);
                case "status": return Status(manager, args);
                case "compare": return Compare(manager, args);
                case "option": return Option(manager, args);
                case "remove":
                    Need(args, 2, "remove GAME ID");
                    manager.Remove(manager.FindGame(args[0]).Game.Key, args[1]);
                    Console.WriteLine("Removed.");
                    return 0;
                case "folder": return Folder(manager, args);
                case "same":
                {
                    Need(args, 2, "same GAME GAME");
                    var (one, other) = (manager.FindGame(args[0]), manager.FindGame(args[1]));
                    if (one.Game.Key == other.Game.Key) throw new GdimmException($"Both of those are {one.Game.Name}.");
                    var kept = manager.MarkSame(one.Game.Key, other.Game.Key);
                    var game = manager.Game(kept);
                    Console.WriteLine($"{one.Game.Name} and {other.Game.Name} are one game now, shown as {game.Game.Name} ({kept}) with {game.ModCount} mods.");
                    return 0;
                }
                case "separate":
                    Need(args, 1, "separate ID");
                    manager.Separate(args[0]);
                    Console.WriteLine($"{args[0]} is a game of its own again.");
                    return 0;
                case "prefix":
                {
                    Need(args, 1, "prefix GAME [DIR|auto]");
                    var game = manager.FindGame(args[0]);
                    if (args.Count > 1) manager.SetChosenPrefix(game.Game, args[1] == "auto" ? null : args[1]);
                    game = manager.Game(game.Game.Key);
                    Console.WriteLine(game.Context?.PrefixDir ?? (game.Context is null ? game.WhyNot : game.Context.Platform == "proton" ? "No prefix known for this game." : "This game doesn't run in Wine here."));
                    return 0;
                }
                default:
                    throw new GdimmException($"'{command}' is not a command. 'gdimm help' lists them.");
            }
        }
        catch (GdimmException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    static string? Take(List<string> args, string name)
    {
        var at = args.IndexOf(name);
        if (at < 0) return null;
        if (at + 1 >= args.Count) throw new GdimmException($"{name} needs a value");
        var value = args[at + 1];
        args.RemoveRange(at, 2);
        return value;
    }

    static bool Flag(List<string> args, string name) => args.Remove(name);

    static void Need(List<string> args, int count, string usage)
    {
        if (args.Count < count) throw new GdimmException("usage: gdimm " + usage);
    }

    // ---- players

    static int Games(Manager manager)
    {
        var games = manager.Games();
        foreach (var note in manager.JoinNotes) Console.WriteLine("note: " + note);
        manager.JoinNotes.Clear();
        if (games.Count == 0) Console.WriteLine("No mods in the list yet. Add one: gdimm add FILE.gdimod");
        foreach (var game in games)
        {
            var joined = manager.JoinedTo(game.Game.Key);
            Console.WriteLine($"{game.Game.Name}  ({game.Game.Key}, {game.ModCount} mod{(game.ModCount == 1 ? "" : "s")}){(joined.Count > 0 ? "   also holds: " + string.Join(", ", joined) : "")}");
            Console.WriteLine(game.Context is { } ctx
                ? $"    {ctx.GameDir}  [{ctx.Platform}{(ctx.BuildId is { Length: > 0 } b ? ", build " + b : "")}]"
                : "    " + game.WhyNot);
        }
        foreach (var (missing, found, file) in manager.SameGameHints())
            Console.WriteLine($"note: {missing.Game.Name} wasn't found, but its {file} is in the folder of {found.Game.Name}. If they are the same game:  gdimm same \"{missing.Game.Key}\" \"{found.Game.Key}\"");
        return 0;
    }

    static int List(Manager manager, List<string> args)
    {
        var games = args.Count > 0 ? [manager.FindGame(args[0])] : manager.Games();
        foreach (var game in games)
        {
            Console.WriteLine(game.Game.Name + (game.Context is null ? "  (" + game.WhyNot + ")" : ""));
            foreach (var mod in manager.Mods(game))
                Console.WriteLine($"  [{(mod.Enabled ? "x" : " ")}] {mod.Id,-28} {mod.Manifest.Version,-22} {mod.Manifest.Name}  ({mod.Status})");
        }
        return 0;
    }

    static int Switch(Manager manager, string command, List<string> args)
    {
        Need(args, command is "alloff" or "apply" ? 1 : 2, command + " GAME" + (command is "alloff" or "apply" ? "" : " ID..."));
        var game = manager.FindGame(args[0]);
        var key = game.Game.Key;
        var known = manager.ModsFor(key).Select(p => p.Manifest.Id).ToList();
        var ids = args.Skip(1).ToList();
        foreach (var id in ids)
            if (!known.Contains(id)) throw new GdimmException($"There is no mod '{id}' for {game.Game.Name}. It has: {string.Join(", ", known)}.");
        var before = manager.EnabledIds(key);
        switch (command)
        {
            case "on": manager.SetEnabledIds(key, before.Concat(ids)); break;
            case "off": manager.SetEnabledIds(key, before.Except(ids)); break;
            case "set": manager.SetEnabledIds(key, ids); break;
            case "alloff": manager.SetEnabledIds(key, []); break;
        }
        int code;
        try
        {
            code = ApplyNow(manager, game);
        }
        catch (GdimmException)
        {
            manager.SetEnabledIds(key, before);      // a refused change leaves the list as it was
            throw;
        }
        if (code != 0 || _dryRun) manager.SetEnabledIds(key, before);
        return code;
    }

    static int ApplyNow(Manager manager, GameInfo game)
    {
        var plan = manager.Plan(game);
        foreach (var note in plan.Notes) Console.WriteLine("note: " + note);
        foreach (var warning in plan.Warnings) Console.WriteLine("warning: " + warning.Message);
        if (!plan.CanApply)
        {
            foreach (var problem in plan.Blocking) Console.Error.WriteLine("can't apply: " + problem.Message);
            return 2;
        }
        foreach (var change in plan.Changes) Console.WriteLine("  " + change);
        if (_dryRun)
        {
            Console.WriteLine(plan.Summary() + " (dry run: nothing was changed)");
            return 0;
        }
        if (plan.NothingToDo)
        {
            Console.WriteLine(plan.Summary());
            return 0;
        }
        var before = manager.State(plan.Context).Applied.Select(a => a.Id).ToHashSet();
        manager.Apply(plan);
        var applied = manager.State(plan.Context).Applied;
        Console.WriteLine(applied.Count == 0 ? $"Done. {game.Game.Name} is the normal game again." : $"Done. Fingerprint: {Fingerprint.Of(applied)}");
        foreach (var mod in manager.Mods(manager.Game(game.Game.Key)).Where(m => m.Applied is not null && !before.Contains(m.Id) && m.Manifest.AfterInstall is not null))
            Console.WriteLine($"{mod.Manifest.Name}: {mod.Manifest.AfterInstall}");
        return 0;
    }

    static int CheckUpdates(Manager manager, bool install)
    {
        var (found, problems) = Updates.Check(manager.Library(), manager.Plugins()).GetAwaiter().GetResult();
        foreach (var problem in problems) Console.Error.WriteLine("note: " + problem);
        if (found.Count == 0) Console.WriteLine("Nothing newer than what you have.");
        foreach (var item in found)
        {
            Console.WriteLine($"{item.Name}: {item.Current} → {item.Version}   ({item.GameName})");
            if (!install) continue;
            var file = Updates.Download(item, manager.DownloadsDir).GetAwaiter().GetResult();
            foreach (var result in manager.Add(file)) Console.WriteLine("  " + result.Message);
            File.Delete(file);
        }
        if (found.Count > 0 && !install) Console.WriteLine("Get them with: gdimm updates --install");
        else if (found.Any(f => f.Kind == "mod") && install) Console.WriteLine("Mods that are on: put the new version into the game with  gdimm apply GAME");
        return 0;
    }

    static int Status(Manager manager, List<string> args)
    {
        Need(args, 1, "status GAME");
        var game = manager.FindGame(args[0]);
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        Console.WriteLine($"{ctx.GameDir}  [{ctx.Platform}{(ctx.BuildId is { Length: > 0 } b ? ", build " + b : "")}]");
        if (ctx.Platform == "proton") Console.WriteLine("prefix: " + (ctx.PrefixDir ?? "not known (gdimm prefix GAME DIR)"));
        Console.Write(manager.Report(game));
        var plan = manager.Plan(game);
        foreach (var note in plan.Notes) Console.WriteLine("note: " + note);
        foreach (var problem in plan.Problems) Console.WriteLine((problem.Severity == Severity.Blocking ? "problem: " : "warning: ") + problem.Message);
        if (!plan.NothingToDo && plan.CanApply) Console.WriteLine("Not applied yet: " + plan.Summary());
        var state = manager.State(ctx);
        if (state.Files.Count > 0) Console.WriteLine($"{state.Files.Count} file{(state.Files.Count == 1 ? "" : "s")} changed in the game; {state.Files.Values.Count(f => f.Original is not null)} original{(state.Files.Values.Count(f => f.Original is not null) == 1 ? "" : "s")} saved in .gdimm");
        return 0;
    }

    static int Compare(Manager manager, List<string> args)
    {
        Need(args, 1, "compare GAME [FILE]");
        var game = manager.FindGame(args[0]);
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        var text = args.Count > 1 ? File.ReadAllText(args[1]) : Console.In.ReadToEnd();
        var theirs = Fingerprint.ParseReport(text) ?? throw new GdimmException("That isn't a GDIMM status. Ask your friend for what 'Copy' (or gdimm status) gives.");
        var mine = manager.State(ctx).Applied;
        var differences = Fingerprint.Compare(mine, theirs);
        Console.WriteLine($"You: {Fingerprint.Of(mine)}   They: {theirs.Fingerprint}");
        if (differences.Count == 0) Console.WriteLine("The same. You can play together.");
        foreach (var difference in differences) Console.WriteLine("  " + difference);
        return differences.Count == 0 ? 0 : 3;
    }

    static int Option(Manager manager, List<string> args)
    {
        Need(args, 2, "option GAME ID [NAME [VALUE]]");
        var game = manager.FindGame(args[0]);
        var mod = manager.Mods(game).FirstOrDefault(m => m.Id == args[1]) ?? throw new GdimmException($"There is no mod '{args[1]}' for {game.Game.Name}.");
        if (args.Count >= 4)
        {
            manager.SetSetting(game.Game.Key, mod.Id, args[2], args[3] == "default" ? null : args[3]);
            Console.WriteLine("Saved. It takes effect with the next apply: gdimm apply " + args[0]);
            return 0;
        }
        var values = EnabledMod.Of(mod.Package, mod.Settings).Settings;
        if (mod.Manifest.Settings.Count == 0) Console.WriteLine($"{mod.Manifest.Name} has no settings.");
        foreach (var def in mod.Manifest.Settings.Where(d => args.Count < 3 || d.Id == args[2]))
        {
            var range = def.Type switch
            {
                SettingType.Integer => $"a number{(def.Min is { } lo ? " from " + lo : "")}{(def.Max is { } hi ? " to " + hi : "")}",
                SettingType.Boolean => "true or false",
                SettingType.Choice => string.Join(" | ", def.Choices.Select(c => c.Value)),
                SettingType.Key => "a key, like F8 or K",
                _ => "text",
            };
            string Show(string v) => def.Type == SettingType.Key ? def.Shown(v) : v;
            Console.WriteLine($"{def.Id} = {Show(values[def.Id])}{(values[def.Id] == def.Default ? "" : $"  (default {Show(def.Default)})")}\n    {def.Label}: {range}{(def.Note is null ? "" : "\n    " + def.Note)}");
        }
        return 0;
    }

    static int Folder(Manager manager, List<string> args)
    {
        Need(args, 1, "folder GAME [DIR|auto]");
        var game = manager.FindGame(args[0]);
        if (args.Count > 1) manager.SetChosenDir(game.Game, args[1] == "auto" ? null : args[1]);
        game = manager.Game(game.Game.Key);
        Console.WriteLine(game.Context?.GameDir ?? game.WhyNot);
        return game.Context is null ? 1 : 0;
    }

    // ---- mod makers

    static int Init(List<string> args)
    {
        Need(args, 1, "init DIR");
        var dir = args[0];
        var file = Path.Combine(dir, "mod.json");
        if (File.Exists(file)) throw new GdimmException($"{file} is already there.");
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        File.WriteAllText(file, """
            {
              "format": "gdimm-1",
              "id": "yourname.modname",
              "name": "My Mod",
              "version": "0.1.0",
              "authors": ["you"],
              "description": "One paragraph for players: what the mod does.",
              "changes": ["one line per thing it changes"],
              "game": { "steam_appid": 0, "name": "The Game", "probe": "TheGame.exe" },

              // who needs it in a multiplayer game: "everyone", "host" or "local" (only your own game or screen)
              "multiplayer": "local",

              "install": [
                // everything in the package's files/ folder goes into the game folder
                { "op": "copy", "from": "files", "to": "{game}" }
              ]
            }

            """.Replace("\r\n", "\n"));
        Console.WriteLine($"Wrote {file}. Put the mod's files into {Path.Combine(dir, "files")}, then: gdimm pack \"{dir}\"\nEvery step and field: docs/PACKAGE_FORMAT.md");
        return 0;
    }

    static bool _newGame;

    /// <summary>
    /// Is the game named the way we agreed? A mod that names a known game differently would show as a second game in
    /// everyone's manager, so it isn't packed. Returns what to tell the maker of a mod for a game nobody has listed yet.
    /// </summary>
    static string? CheckGame(GameRef game)
    {
        var check = KnownGames.Check(game);
        if (check.Problem is not null && !_newGame) throw new GdimmException(check.Problem);
        return check.Hint;
    }

    static string LedgerFile(string dir) => Path.Combine(dir, ".gdimm-releases.json");

    static (string? Commit, bool Dirty) Git(string dir)
    {
        string? Run(string arguments)
        {
            try
            {
                var info = new ProcessStartInfo("git", arguments) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                using var process = Process.Start(info);
                if (process is null) return null;
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return process.ExitCode == 0 ? output : null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                return null;
            }
        }
        var commit = Run("rev-parse --short=10 HEAD")?.Trim();
        if (string.IsNullOrEmpty(commit)) return (null, false);
        return (commit, !string.IsNullOrWhiteSpace(Run("status --porcelain -- .")));
    }

    static int Pack(List<string> args)
    {
        var output = Take(args, "-o") ?? Take(args, "--output");
        var bump = Take(args, "--bump");
        var release = Flag(args, "--release");
        _newGame = Flag(args, "--new-game");
        Need(args, 1, "pack DIR [-o OUT] [--release] [--bump patch|minor|major]");
        var dir = Path.GetFullPath(args[0]);
        if (File.Exists(Path.Combine(dir, "plugin.json")) && !File.Exists(Path.Combine(dir, "mod.json"))) return PackPlugin(dir, args[0], output, bump, release);
        var manifestFile = Path.Combine(dir, "mod.json");

        if (bump is not null)
        {
            var text = File.ReadAllText(manifestFile);
            var old = Package.Open(dir).Manifest.Version;
            var next = old.Bump(bump);
            var pattern = new Regex("(\"version\"\\s*:\\s*\")" + Regex.Escape(old.ToString()) + "\"");
            if (!pattern.IsMatch(text)) throw new GdimmException($"Couldn't find \"version\": \"{old}\" in mod.json to raise it.");
            File.WriteAllText(manifestFile, pattern.Replace(text, "${1}" + next + "\"", 1));
            Console.WriteLine($"Version: {old} → {next}");
        }

        var source = Package.Open(dir);
        var manifest = source.Manifest;
        var hint = CheckGame(manifest.Game);
        if (manifest.Version.Label is not null && release) throw new GdimmException($"{manifest.Version} has a label; a release is a plain version like 1.2.0.");

        // the record of what each released version number contained
        var ledger = File.Exists(LedgerFile(dir)) ? JsonNode.Parse(File.ReadAllText(LedgerFile(dir))) as JsonObject ?? [] : [];
        var releasedAs = ledger[manifest.Version.ToString()] is JsonObject r ? r["content_id"]?.GetValue<string>() : null;
        var isTheRelease = releasedAs == source.ContentId;
        if (release && releasedAs is not null && !isTheRelease)
            throw new GdimmException($"{manifest.Name} {manifest.Version} was already released with other contents (build {releasedAs}; this is {source.ContentId}).\n" +
                                     "Two different mods must not share a version number. Raise it: gdimm pack DIR --release --bump patch");
        var newer = ledger.Select(p => p.Key).Where(v => ModVersion.TryParse(v, out _)).Select(ModVersion.Parse).Where(v => v > manifest.Version).ToList();
        if (release && newer.Count > 0) throw new GdimmException($"{manifest.Version} is lower than {newer.Max()}, which was already released. Raise the version.");

        var (commit, dirty) = Git(dir);
        if (release && dirty) Console.WriteLine("warning: there are uncommitted changes in this folder; the release won't match any commit.");
        var label = release || isTheRelease || manifest.Version.Label is not null ? null : "dev." + source.ContentId;
        var packagedVersion = label is null ? manifest.Version.ToString() : manifest.Version + "-" + label;

        var fileName = Regex.Replace(manifest.Name, @"[^A-Za-z0-9._ -]", "_").Trim() + " " + packagedVersion + ManagerInfo.PackageExtension;
        var outFile = output is null ? Path.Combine(Directory.GetCurrentDirectory(), fileName)
            : Directory.Exists(output) || output.EndsWith('/') || output.EndsWith('\\') ? Path.Combine(output, fileName) : output;

        var package = Package.Pack(dir, outFile, json =>
        {
            json["version"] = packagedVersion;
            if (commit is not null) json["build"] = new JsonObject { ["commit"] = commit, ["dirty"] = dirty };
            return true;
        });

        if (release && releasedAs is null)
        {
            ledger[manifest.Version.ToString()] = new JsonObject { ["content_id"] = source.ContentId, ["commit"] = commit, ["date"] = DateTime.Now.ToString("yyyy-MM-dd") };
            File.WriteAllText(LedgerFile(dir), ledger.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        Console.WriteLine($"{outFile}");
        Console.WriteLine($"  {package.Manifest.Name} {package.Manifest.Version}  build {package.ContentId}  ({package.Files.Count} files, {new FileInfo(outFile).Length / 1024.0:0.#} KB)");
        if (label is not null)
            Console.WriteLine($"  A test build. For the file you hand to friends: gdimm pack \"{args[0]}\" --release" +
                              (releasedAs is not null ? " --bump patch   (" + manifest.Version + " is already out)" : ""));
        else if (release) Console.WriteLine($"  Released. {Path.GetFileName(LedgerFile(dir))} records it: commit that file with the mod.");
        if (hint is not null) Console.WriteLine("\nnote: " + hint);
        return 0;
    }

    /// <summary>The same rules as for a mod: a test build is labelled, a released version number is never reused for other contents.</summary>
    static int PackPlugin(string dir, string shown, string? output, string? bump, bool release)
    {
        var manifestFile = Path.Combine(dir, "plugin.json");
        if (bump is not null)
        {
            var text = File.ReadAllText(manifestFile);
            var old = PluginInfo.Open(dir).Version;
            var next = old.Bump(bump);
            var pattern = new Regex("(\"version\"\\s*:\\s*\")" + Regex.Escape(old.ToString()) + "\"");
            if (!pattern.IsMatch(text)) throw new GdimmException($"Couldn't find \"version\": \"{old}\" in plugin.json to raise it.");
            File.WriteAllText(manifestFile, pattern.Replace(text, "${1}" + next + "\"", 1));
            Console.WriteLine($"Version: {old} → {next}");
        }
        var source = PluginInfo.Open(dir);
        var hint = CheckGame(source.Game);
        if (source.Version.Label is not null && release) throw new GdimmException($"{source.Version} has a label; a release is a plain version like 1.2.0.");
        var ledger = File.Exists(LedgerFile(dir)) ? JsonNode.Parse(File.ReadAllText(LedgerFile(dir))) as JsonObject ?? [] : [];
        var releasedAs = ledger[source.Version.ToString()] is JsonObject r ? r["content_id"]?.GetValue<string>() : null;
        var isTheRelease = releasedAs == source.ContentId;
        if (release && releasedAs is not null && !isTheRelease)
            throw new GdimmException($"{source.Name} {source.Version} was already released with other contents (build {releasedAs}; this is {source.ContentId}).\n" +
                                     "Two different plugins must not share a version number. Raise it: gdimm pack DIR --release --bump patch");
        var (commit, dirty) = Git(dir);
        var label = release || isTheRelease || source.Version.Label is not null ? null : "dev." + source.ContentId;
        var packagedVersion = label is null ? source.Version.ToString() : source.Version + "-" + label;
        var fileName = Regex.Replace(source.Name, @"[^A-Za-z0-9._ -]", "_").Trim() + " " + packagedVersion + ManagerInfo.PluginExtension;
        var outFile = output is null ? Path.Combine(Directory.GetCurrentDirectory(), fileName)
            : Directory.Exists(output) || output.EndsWith('/') || output.EndsWith('\\') ? Path.Combine(output, fileName) : output;
        var packed = PluginInfo.Pack(dir, outFile, json =>
        {
            json["version"] = packagedVersion;
            if (commit is not null) json["build"] = new JsonObject { ["commit"] = commit, ["dirty"] = dirty };
            return true;
        });
        if (release && releasedAs is null)
        {
            ledger[source.Version.ToString()] = new JsonObject { ["content_id"] = source.ContentId, ["commit"] = commit, ["date"] = DateTime.Now.ToString("yyyy-MM-dd") };
            File.WriteAllText(LedgerFile(dir), ledger.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        Console.WriteLine(outFile);
        Console.WriteLine($"  plugin {packed.Name} {packed.Version}  build {packed.ContentId}  ({packed.Files.Count} files, {new FileInfo(outFile).Length / 1024.0:0.#} KB)");
        if (label is not null) Console.WriteLine($"  A test build. For the file you hand to friends: gdimm pack \"{shown}\" --release");
        if (hint is not null) Console.WriteLine("\nnote: " + hint);
        return 0;
    }

    static int Inspect(List<string> args)
    {
        Need(args, 1, "inspect FILE|DIR");
        if (PluginInfo.IsPluginFile(args[0]))
        {
            var plugin = PluginInfo.Open(args[0]);
            Console.WriteLine($"plugin {plugin.Name} {plugin.Version}   id {plugin.Id}   build {plugin.ContentId}");
            Console.WriteLine($"for {plugin.Game.Name} ({plugin.Game.Key})");
            if (plugin.Authors.Count > 0) Console.WriteLine("by " + string.Join(", ", plugin.Authors));
            if (plugin.Description.Length > 0) Console.WriteLine("\n" + plugin.Description);
            Console.WriteLine($"\nA plugin is a program: {plugin.AssemblyFile}, class {plugin.TypeName}. It can do whatever you can.");
            foreach (var file in plugin.Files.Values) Console.WriteLine($"  {file.Path}  ({file.Size} bytes)");
            return 0;
        }
        var package = Package.Open(args[0]);
        var m = package.Manifest;
        if (!package.IsFolder) package.VerifyAll();
        Console.WriteLine($"{m.Name} {m.Version}   id {m.Id}   build {package.ContentId}{(m.SourceCommit is null ? "" : "   commit " + m.SourceCommit)}");
        Console.WriteLine($"for {m.Game.Name} ({m.Game.Key}; found by {string.Join(" or ", m.Game.Probe)})");
        if (m.Authors.Count > 0) Console.WriteLine("by " + string.Join(", ", m.Authors));
        Console.WriteLine("multiplayer: " + m.Multiplayer switch
        {
            Multiplayer.Everyone => "every player needs it (part of the fingerprint)",
            Multiplayer.Host => "only the host needs it",
            _ => "only changes your own game",
        });
        if (m.Description.Length > 0) Console.WriteLine("\n" + m.Description);
        foreach (var change in m.Changes) Console.WriteLine("  - " + change);
        if (m.Requires.Count > 0) Console.WriteLine("needs: " + string.Join(", ", m.Requires.Select(r => r.Id + (r.Range is null ? "" : " " + r.Range))));
        if (m.Conflicts.Count > 0) Console.WriteLine("not together with: " + string.Join(", ", m.Conflicts));
        if (m.Settings.Count > 0) Console.WriteLine("settings: " + string.Join(", ", m.Settings.Select(s => $"{s.Id} ({s.Type.ToString().ToLowerInvariant()}, default {s.Default})")));
        Console.WriteLine("\nsteps:");
        foreach (var op in m.Install)
        {
            var when = op.When is null ? "" : "   [only " + string.Join(", ", new[]
            {
                op.When.Platforms is { Count: > 0 } platforms ? "on " + string.Join("/", platforms) : null,
                op.When.Settings is { Count: > 0 } wanted ? "when " + string.Join(", ", wanted.Select(x => x.Key + "=" + x.Value)) : null,
            }.Where(x => x is not null)) + "]";
            Console.WriteLine("  " + op switch
            {
                CopyOp c => $"copy {c.From} → {c.To}  ({package.Expand(c.From).Count()} file(s){(c.Mode == CopyMode.Replace ? "" : ", " + c.Mode.ToString().ToLowerInvariant())})",
                RemoveOp r => $"remove {r.File}",
                PatchOp p => $"patch {p.File}  ({p.Bytes.Count + p.Find.Count} change(s))",
                DeltaOp d => $"delta {d.File}  ({d.Patch}, {package.Files[d.Patch].Size} bytes)",
                IniOp i => $"set {string.Join(", ", i.Set.Select(s => (s.Section.Length > 0 ? "[" + s.Section + "] " : "") + s.Key + "=" + s.Value))} in {i.File}",
                DllOverrideOp d => $"Proton: load the game folder's {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))}",
                _ => op.ToString(),
            } + when);
        }
        return 0;
    }

    static int MakeDelta(List<string> args)
    {
        var output = Take(args, "-o") ?? Take(args, "--output");
        Need(args, 2, "delta ORIGINAL MODIFIED -o FILE");
        if (output is null) throw new GdimmException("delta: say where to write it with -o FILE");
        var original = File.ReadAllBytes(args[0]);
        var modified = File.ReadAllBytes(args[1]);
        var delta = Delta.Create(original, modified);
        if (!Delta.Apply(original, delta).AsSpan().SequenceEqual(modified)) throw new GdimmException("internal error: the delta doesn't rebuild the modified file");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllBytes(output, delta);
        Console.WriteLine($"{output}: {delta.Length} bytes (the modified file has {modified.Length})");
        Console.WriteLine($"  made from  {Hashing.Sha256(original)}  {Path.GetFileName(args[0])}");
        Console.WriteLine($"  gives      {Hashing.Sha256(modified)}  {Path.GetFileName(args[1])}");
        return 0;
    }
}
