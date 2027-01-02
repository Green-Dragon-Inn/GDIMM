using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gdimm.Core;

namespace Gdimm.Cli;

static class Program
{
    const string Help = """
        gdimm-cli: the Green Dragon Inn Mod Manager, command line

        FOR PLAYERS
          gdimm-cli games                      the games on this PC that have mods in the list
          gdimm-cli add FILE...                add mods (.gdimod files, or a zip of them) and plugins (.gdiplugin)
          gdimm-cli add URL...                 the same from an address: one of those files, a feed.json, or a GitHub
                                               repository (its latest release). Shows what it found and asks first. With
                                               --yes it adds mods; a plugin is a program, and needs --trust-plugins as well
                                               A file that isn't signed as the version you have is asked about too, and so is
                                               one with the same id from somebody else; with --yes it needs --trust-key-change
          gdimm-cli import FILE|URL --game GAME   add an ordinary .zip that was made for something else. Shows where its files would
                                               go and what is in it, and asks first. URL: a link to a .zip. With --dry-run it
                                               only shows it, and the mod.json it would get
          gdimm-cli import FILE --into FOLDER  the zip's files go into this folder, like "{game}/Mods"; with --without-outer not the
                                               one folder that they are all in. --rule KIND: as the loader mod for that kind says,
                                               or "mirror", like the game's own folder
          gdimm-cli import FILE --name NAME --version VERSION --id ID   when the zip doesn't say it, or wrongly
          gdimm-cli import FILE --only-me      friends needn't have it. --without-needs: don't ask for the mods it names.
                                               --large: take a zip that is over the limits
          gdimm-cli updates [--install]        look for newer versions of your mods and plugins; with --install, get them
                                               (mods only: a plugin's newer version needs --trust-plugins as well, and one
                                               that isn't signed as the version you have needs --trust-key-change)
          gdimm-cli update-check               whether there is a newer GDIMM, and where. It only looks. Ends with 0 when
                                               there is none, 1 when there is one, 2 when it couldn't tell
          gdimm-cli list [GAME]                the mods and whether each is on
          gdimm-cli on GAME ID...              switch mods on, with the mods they need, and apply
          gdimm-cli off GAME ID...             switch mods off and apply. One that others need stays unless they are named
                                               too, or with --with-dependants, which switches those off as well
          gdimm-cli set GAME ID...             exactly these on, all others off
          gdimm-cli alloff GAME                back to the normal game
          gdimm-cli revert GAME                clean the game's folder, whoever changed it: other mod managers, installs by
                                               hand, GDIMM. Shows what it finds and asks first. Files that aren't Steam's
                                               are moved out, not deleted. The game's own files are not touched
          gdimm-cli revert GAME --verify       the same, and then Steam checks the game's own files and repairs them: that
                                               reads the whole game. For when the game itself was patched
          gdimm-cli revert GAME --put-back     put back what the last revert moved out
          gdimm-cli apply GAME                 make the game match the list again (after a game update, or Steam's Verify)
          gdimm-cli play GAME                  start the game, the way its mods need it. With --dry-run it only shows what would
                                               be started: the program, each argument and each variable on a line of its own
          gdimm-cli status GAME                what is in the game now, and its fingerprint
          gdimm-cli record GAME                when a game's folder has a record of mods from another GDIMM: what that record says.
                                               It only reads, and nothing is done with the game before you have chosen
          gdimm-cli record GAME use            the record is yours: use it. Shows first which files outside the game's folder that
                                               lets GDIMM write, and asks
          gdimm-cli record GAME put-away       it came from somebody else, or can't be used: move it out of the game's folder.
                                               The game is taken as it is then
          gdimm-cli compare GAME [FILE]        compare with a friend's status (pasted, or from a file). With only their
                                               fingerprint it says whether it is the same, and not what differs
          gdimm-cli option GAME ID [NAME [VALUE]]   a mod's settings; VALUE "default" resets one
          gdimm-cli rank GAME                  the mod priority, highest first: whose files are used when mods bring the same
                                               ones differently, and what it decides now
          gdimm-cli rank GAME ID over ID...    the first one wins over the second, and over any more that are named
          gdimm-cli rank GAME ID up|down|off   move a mod in the priority, or take it out of it
          gdimm-cli order GAME                 the order in which the game is given the mods that are on, and why
          gdimm-cli anyway GAME ID             put a mod back in that is held since a game update changed files it replaces
          gdimm-cli versions GAME ID           the versions of a mod you have, their size, and which are kept and why
          gdimm-cli use GAME ID VERSION        go back (or forward) to another version of a mod, and apply
          gdimm-cli keep GAME ID VERSION [off]   pin a version: it is kept whatever the limit for older versions; "off" unpins it
          gdimm-cli limit [none|250MB|500MB|1GB|5GB|all]   how much room each mod's older versions may take. The version in
                                               use, the newest, the one before it and pinned ones are always kept
          gdimm-cli thunderstore [on|off]      whether "import" takes the address of a mod's page on thunderstore.io, and "updates"
                                               asks there for newer versions of what came from one. Off unless you switch it on
          gdimm-cli cleanup [GAME]             delete the older versions that are over the limit now. Shows them and asks first
          gdimm-cli remove GAME ID [VERSION]   take a mod out of the list: all of it, or one version
          gdimm-cli plugins                    the plugins that are added, and which are switched off
          gdimm-cli plugins on|off ID...       switch plugins on or off. One that is off isn't loaded: it has no pages, and
                                               mods that need it can't be applied. Its data and its updates stay
          gdimm-cli folder GAME [DIR|auto]     say where a game is, when Steam doesn't know it
          gdimm-cli same GAME GAME             two entries are one game under different ids: show their mods together
          gdimm-cli separate ID                take that back (ID as "gdimm-cli games" shows it, like game:lotr-bfme2)
          gdimm-cli prefix GAME [DIR|auto]     Linux: the Wine/Proton prefix of a game that Steam doesn't run
          gdimm-cli desktop-entry [--remove]   Linux: put GDIMM into the desktop's application menu, or take it out again

        FOR MOD MAKERS
          gdimm-cli init DIR                   start a mod: writes an example mod.json
          gdimm-cli init DIR --plugin          start a plugin: a small one that can be built as it is. Make DIR beside the
                                               kit's plugin-api folder
          gdimm-cli pack DIR [-o OUT]          build the .gdimod, or the .gdiplugin for a folder with plugin.json
                                           (a test build: its version gets a -dev label)
          gdimm-cli pack DIR --release         build a release; refuses a version number that was already used
          gdimm-cli pack DIR --with-private-keys   pack although a private key is among the files (it is refused otherwise)
          gdimm-cli pack DIR --bump patch|minor|major [--release]   raise the version in mod.json first
          gdimm-cli pack DIR --sign [KEYFILE]  sign it as well, so that players' managers notice a later version that isn't
                                               yours. Without KEYFILE: the file GDIMM_MAKER_KEY names, or the one keygen made
          gdimm-cli keygen [FILE]              make the key to sign with. Once: keep it, and keep it secret
          gdimm-cli sign FILE... [--key KEYFILE]   sign finished files. To go over to a new key, sign with both for a while:
                                               --key OLD --key NEW
          gdimm-cli inspect FILE|DIR           what a mod is and what it would do, and whether it is signed
          gdimm-cli try FILE... [--from DIR]   put mods into a throwaway pretend game, show what they do, take them out again
                                               and check nothing is left. --from: a real game folder to copy the files from
                                               that the mods patch or replace. Nothing real is touched. A plugin is loaded
                                               and asked for its pages
          gdimm-cli try FILE... --set ID=VALUE   with another value for a setting, as often as needed (MODID.ID=VALUE with
                                               several mods)
          gdimm-cli try FILE... --keep         leave the pretend game there, and say how to open the manager's window on it: to
                                               see a mod or a plugin's page without touching a real game
          gdimm-cli delta ORIGINAL MODIFIED -o FILE   the difference between two versions of a file, for a "delta" step
          gdimm-cli sha256 FILE...             hashes for a patch step's "expect"
          gdimm-cli feed DIR [--base-url URL]  write feed.json for a folder of released files, for the mods' "updates" address
          gdimm-cli steam                      every Steam game found on this PC, with its number and build
          gdimm-cli known                      the ids we have agreed on for games (games.json); pack checks against them
          gdimm-cli version                    which version of gdimm-cli this is

        GAME is a part of the game's name, its Steam number, or its id when it isn't on Steam. A command with --help shows its own lines of this.
        Options: --dry-run (show, change nothing), --home DIR (another list of mods), --yes
        """;

    /// <summary>The options that each command knows beside the ones for all of them; "=" is after those that a value follows.</summary>
    static readonly Dictionary<string, string> Options = new()
    {
        ["add"] = "--trust-plugins --trust-key-change",
        ["import"] = "--game= --into= --rule= --name= --version= --id= --without-outer --only-me --without-needs --large --trust-key-change",
        ["updates"] = "--install --trust-plugins --trust-key-change",
        ["off"] = "--with-dependants",
        ["revert"] = "--put-back --verify",
        ["desktop-entry"] = "--remove",
        ["init"] = "--plugin",
        ["pack"] = "-o= --output= --bump= --release --new-game --sign --with-private-keys",
        ["sign"] = "--key= --with-private-keys",
        ["try"] = "--from= --set= --keep",
        ["delta"] = "-o= --output=",
        ["feed"] = "-o= --base-url=",
    };

    /// <summary>A command's own lines of the help. Empty for what isn't a command.</summary>
    static string UsageOf(string command)
    {
        var lines = new List<string>();
        var its = false;
        foreach (var line in Help.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith("gdimm-cli ")) its = (text + " ").StartsWith($"gdimm-cli {command} ");
            else if (!line.StartsWith("   ")) its = false;
            if (its) lines.Add(line);
        }
        return string.Join('\n', lines);
    }

    /// <summary>An option that the command doesn't know is a mistake, and never the name of a file or a folder. True when the command's help was asked for.</summary>
    static bool Explained(string command, List<string> args)
    {
        if (UsageOf(command) is not { Length: > 0 } usage) return false;      // not a command: that is said below
        if (args.Any(a => a is "--help" or "-h"))
        {
            Console.WriteLine(usage);
            return true;
        }
        var known = Options.GetValueOrDefault(command, "").Split(' ');
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith('-') || command == "option" && i == 3) continue;      // a setting's value can be -5
            if (known.Contains(args[i] + "=")) i++;
            else if (!known.Contains(args[i])) throw new GdimmException($"{command} has no option {args[i]}.\n{usage}\n(A file or folder whose name begins with a - is written ./{args[i]})");
        }
        return false;
    }

    static bool _dryRun;
    static bool _yes;

    static int Main(string[] argv)
    {
        var args = new List<string>(argv);
        string? home = null;
        _dryRun = Flag(args, "--dry-run") || Flag(args, "-n");
        _yes = Flag(args, "--yes") || Flag(args, "-y");
        _leftOut = false;
        Declined.Clear();
        if (args.Count == 0 || args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(Help);
            return 0;
        }
        try
        {
            home = Take(args, "--home");
            if (args.Count == 0) throw new GdimmException("Say what to do: 'gdimm-cli help' lists the commands.");
            var command = args[0];
            args.RemoveAt(0);
            if (Explained(command, args)) return 0;
            switch (command)
            {
                case "version": Console.WriteLine($"gdimm-cli {ManagerInfo.Shown}, package format {ManagerInfo.Format}"); return 0;
                case "update-check": return UpdateCheck();
                case "init": return Init(args);
                case "pack": MakerKey.KeysAreMeant = Flag(args, "--with-private-keys"); return Pack(args);
                case "desktop-entry": return MenuEntry(Flag(args, "--remove"));
                case "inspect": return Inspect(args);
                case "keygen": return MakeKey(args);
                case "sign": MakerKey.KeysAreMeant = Flag(args, "--with-private-keys"); return Sign(args);
                case "try": return Try(args);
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
            ErrorLog.LogFile = Path.Combine(manager.Home, "errors.log");
            if (Pretend.Ignored is { } ignored) Console.Error.WriteLine("note: " + ignored);
            foreach (var problem in manager.LibraryProblems) Console.Error.WriteLine("note: " + problem);
            switch (command)
            {
                case "games": return Games(manager);
                case "add":
                {
                    var trust = Flag(args, "--trust-plugins");
                    var trustKeys = Flag(args, "--trust-key-change");
                    if (args.Count == 0) throw new GdimmException("add: name the mod files");
                    var code = 0;
                    foreach (var file in args)
                    {
                        if (FromAddress.IsAddress(file)) code = Math.Max(code, AddFrom(manager, file, trust, trustKeys).GetAwaiter().GetResult());
                        else foreach (var result in Add(manager, file, trustKeys, ask: !_yes)) Console.WriteLine(result.Message);
                    }
                    return _leftOut ? Math.Max(code, 1) : code;
                }
                case "thunderstore":
                    if (args is not ([] or ["on" or "off"])) throw new GdimmException("usage: gdimm-cli thunderstore [on|off]");
                    if (args.Count > 0 && !_dryRun) manager.SetOption("thunderstore", args[0] == "on" ? "true" : "false");
                    Console.WriteLine($"Pages on thunderstore.io are {(manager.AsksThunderstore ? "" : "not ")}looked up.");
                    return 0;
                case "import": return ImportZip(manager, args).GetAwaiter().GetResult();
                case "list": return List(manager, args);
                case "plugins":
                    if (args.Count > 0) return SwitchPlugins(manager, args);
                    foreach (var plugin in manager.Plugins()) Console.WriteLine($"{plugin.Id,-28} {plugin.Version,-12} {plugin.Name}  (for {plugin.Game.Name})  {(manager.PluginOff(plugin.Id) ? "switched off" : "on")}");
                    if (manager.Plugins().Count == 0) Console.WriteLine("No plugins.");
                    foreach (var stray in manager.StrayPlugins())
                        Console.WriteLine($"{stray.Plugin.Id,-28} {stray.Plugin.Version,-12} {stray.Plugin.Name}  ({stray.Message})\n" +
                                          $"  If you know what it is, add it: gdimm-cli add \"{stray.Folder}\"   Else delete that folder.");
                    return 0;
                case "updates": return CheckUpdates(manager, Flag(args, "--install"), Flag(args, "--trust-plugins"), Flag(args, "--trust-key-change"));
                case "on" or "off" or "set" or "alloff" or "apply": return Switch(manager, command, args);
                case "revert": return RevertGame(manager, args, Flag(args, "--put-back"), Flag(args, "--verify"));
                case "status": return Status(manager, args);
                case "record": return Record(manager, args);
                case "play": return Play(manager, args);
                case "compare": return Compare(manager, args);
                case "option": return Option(manager, args);
                case "rank": return Rank(manager, args);
                case "order": return Order(manager, args);
                case "anyway": return Anyway(manager, args);
                case "remove":
                    Need(args, 2, "remove GAME ID [VERSION]");
                {
                    var key = manager.FindGame(args[0]).Game.Key;
                    var ranked = manager.Ranking(key).Contains(args[1]);
                    manager.Remove(key, args[1], args.Count > 2 ? args[2] : null);
                    Console.WriteLine("Removed." + (ranked && !manager.Ranking(key).Contains(args[1]) ? " " + Manager.RankForgotten : ""));
                    return 0;
                }
                case "versions":
                {
                    Need(args, 2, "versions GAME ID");
                    var game = manager.FindGame(args[0]);
                    var versions = manager.VersionsOf(game.Game.Key, args[1]);
                    if (versions.Count == 0) throw new GdimmException($"There is no mod '{args[1]}' for {game.Game.Name}.");
                    var judged = manager.JudgeVersions(game, args[1]);
                    foreach (var v in judged)
                        Console.WriteLine($"  {(v.Why.Contains("in use") ? "*" : " ")} {v.Version,-24} build {v.Package.ContentId}  {ByteSize.Of(v.Size),9}   {(v.Older ? "older" + (v.Goes ? ", over the limit" : "") : "kept: " + string.Join(", ", v.Why))}");
                    var limit = manager.VersionLimit;
                    var older = judged.Where(v => v.Older).ToList();
                    Console.WriteLine($"Older versions: {(older.Count == 0 ? "none" : ByteSize.Of(older.Sum(v => v.Size)))}. The limit for a mod: {(limit.Bytes is null ? "none, everything is kept" : limit.Bytes == 0 ? "no older versions" : limit.Label)} (gdimm-cli limit).");
                    if (judged.Any(v => v.Goes)) Console.WriteLine("Those over the limit go when a version of this mod is added, or with: gdimm-cli cleanup " + Quoted(args[0]));
                    Console.WriteLine("* = the version in use. Another one: gdimm-cli use " + Quoted(args[0]) + " " + args[1] + " VERSION");
                    return 0;
                }
                case "use":
                {
                    Need(args, 3, "use GAME ID VERSION");
                    var game = manager.FindGame(args[0]);
                    var putBack = manager.VersionAsNow(game.Game.Key, args[1]);
                    manager.UseVersion(game.Game.Key, args[1], args[2]);
                    Console.WriteLine($"Using {args[1]} {args[2]}.");
                    if (game.Context is null) return 0;
                    var inUse = false;
                    try
                    {
                        var ended = ApplyNow(manager, manager.Game(game.Game.Key));
                        inUse = ended == 0 && !_dryRun;
                        return ended;
                    }
                    finally
                    {
                        if (!inUse)
                        {
                            putBack();      // a refused change leaves the choice as it was
                            Console.WriteLine($"The version in use stays {manager.ModsFor(game.Game.Key).First(p => p.Manifest.Id == args[1]).Manifest.Version}.");
                        }
                    }
                }
                case "keep":
                {
                    Need(args, 3, "keep GAME ID VERSION [off]");
                    if (args.Count > 3 && args[3] != "off") throw new GdimmException("usage: gdimm-cli keep GAME ID VERSION [off]");
                    var on = args.Count == 3;
                    manager.SetPinned(manager.FindGame(args[0]).Game.Key, args[1], args[2], on);
                    Console.WriteLine(on ? $"{args[1]} {args[2]} is pinned: it is kept until you remove it." : $"{args[1]} {args[2]} is not pinned any more.");
                    return 0;
                }
                case "limit":
                    if (args.Count > 0)
                        manager.SetVersionLimit(OlderVersions.Limits.FirstOrDefault(l => l.Id.Equals(string.Concat(args), StringComparison.OrdinalIgnoreCase))
                            ?? throw new GdimmException($"The limit is one of: {string.Join(", ", OlderVersions.Limits.Select(l => l.Id))}."));
                    Console.WriteLine($"Each mod's older versions may take: {manager.VersionLimit.Label}");
                    return 0;
                case "cleanup": return CleanUp(manager, args);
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
                    throw new GdimmException($"'{command}' is not a command. 'gdimm-cli help' lists them.");
            }
        }
        catch (GdimmException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally
        {
            if (ErrorLog.Written) Console.Error.WriteLine(ErrorLog.Where);
        }
    }

    static string? Take(List<string> args, string name)
    {
        var at = args.IndexOf(name);
        if (at < 0) return null;
        if (at + 1 >= args.Count) throw new GdimmException($"{name} needs a value");
        var value = args[at + 1];
        if (value.StartsWith('-')) throw new GdimmException($"{name} needs a value, and {value} is an option. (A file or folder whose name begins with a - is written ./{value})");
        args.RemoveRange(at, 2);
        return value;
    }

    static bool Flag(List<string> args, string name) => args.Remove(name);

    /// <summary>A name in a command that is printed for the player to paste.</summary>
    static string Quoted(string text) => text.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._:-".Contains(c)) ? $"\"{text}\"" : text;

    static void Need(List<string> args, int count, string usage)
    {
        if (args.Count < count) throw new GdimmException("usage: gdimm-cli " + usage);
    }

    // ---- players

    static int SwitchPlugins(Manager manager, List<string> args)
    {
        if (args[0] is not ("on" or "off") || args.Count < 2) throw new GdimmException("usage: gdimm-cli plugins [on|off ID...]");
        var on = args[0] == "on";
        var plugins = new List<PluginInfo>();
        // all of them are looked up first: a mistyped id changes nothing
        foreach (var id in args.Skip(1))
            plugins.Add(manager.Plugins().FirstOrDefault(p => p.Id == id)
                ?? throw new GdimmException(manager.StrayPlugins().FirstOrDefault(s => s.Plugin.Id == id) is { } stray ? $"The plugin '{id}' was {stray.Message}. 'gdimm-cli plugins' has more." : $"There is no plugin '{id}'. 'gdimm-cli plugins' lists them."));
        foreach (var plugin in plugins)
        {
            if (manager.PluginOff(plugin.Id) != on)
            {
                Console.WriteLine($"{plugin.Name} is already {(on ? "on" : "off")}.");
                continue;
            }
            if (!_dryRun) manager.SwitchPlugin(plugin.Id, on);
            Console.WriteLine($"{plugin.Name} {(_dryRun ? "would be" : "is")} switched {(on ? "on" : "off. Mods that need it can't be applied until it is on again. A manager window that is open stops it when you switch to it")}.");
        }
        return 0;
    }

    static int Games(Manager manager)
    {
        var games = manager.Games();
        if (manager.PretendLine() is { } pretend) Console.WriteLine("note: " + pretend);
        foreach (var note in manager.JoinNotes) Console.WriteLine("note: " + note);
        manager.JoinNotes.Clear();
        if (games.Count == 0) Console.WriteLine("No mods in the list yet. Add one: gdimm-cli add FILE.gdimod");
        foreach (var game in games)
        {
            var joined = manager.JoinedTo(game.Game.Key);
            Console.WriteLine($"{game.Game.Name}  ({game.Game.Key}, {game.ModCount} mod{(game.ModCount == 1 ? "" : "s")}){(joined.Count > 0 ? "   also holds: " + string.Join(", ", joined) : "")}");
            Console.WriteLine(game.Context is { } ctx
                ? $"    {ctx.GameDir}  [{ctx.Platform}{(ctx.BuildId is { Length: > 0 } b ? ", build " + b : "")}]"
                : "    " + game.WhyNot);
        }
        foreach (var (missing, found, file) in manager.SameGameHints())
            Console.WriteLine($"note: {missing.Game.Name} wasn't found, but its {file} is in the folder of {found.Game.Name}. If they are the same game:  gdimm-cli same \"{missing.Game.Key}\" \"{found.Game.Key}\"");
        return 0;
    }

    static int List(Manager manager, List<string> args)
    {
        var games = args.Count > 0 ? [manager.FindGame(args[0])] : manager.Games();
        foreach (var game in games)
        {
            Console.WriteLine(game.Game.Name + (game.Context is null ? "  (" + game.WhyNot + ")" : ""));
            foreach (var mod in manager.Mods(game))
            {
                var kept = manager.VersionsOf(game.Game.Key, mod.Id).Count;
                Console.WriteLine($"  [{(mod.Enabled ? "x" : " ")}] {mod.Id,-28} {mod.Manifest.Version,-22} {mod.Manifest.Name}  ({mod.Status}{(kept > 1 ? $"; {kept} versions kept" : "")})");
            }
        }
        return 0;
    }

    static int Switch(Manager manager, string command, List<string> args)
    {
        var dependantsToo = Flag(args, "--with-dependants");
        Need(args, command is "alloff" or "apply" ? 1 : 2, command + " GAME" + (command is "alloff" or "apply" ? "" : " ID..."));
        var game = manager.FindGame(args[0]);
        var key = game.Game.Key;
        var known = manager.ModsFor(key).Select(p => p.Manifest.Id).ToList();
        var ids = args.Skip(1).ToList();
        foreach (var id in ids)
            if (!known.Contains(id)) throw new GdimmException($"There is no mod '{id}' for {game.Game.Name}. It has: {string.Join(", ", known)}.");
        string Names(IEnumerable<string> those) => string.Join(" and ", those.Select(id => manager.ModsFor(key).FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Name ?? id));
        if (command == "off" && manager.NeededBy(key, ids) is { Count: > 0 } needing)
        {
            if (!dependantsToo)
                throw new GdimmException($"{Names(needing)} {(needing.Count == 1 ? "is on and needs" : "are on and need")} what you switch off. Nothing was changed. Switch {(needing.Count == 1 ? "it" : "them")} off too:\n  gdimm-cli off {Quoted(args[0])} {string.Join(' ', ids)} --with-dependants");
            Console.WriteLine($"{Names(needing)} {(needing.Count == 1 ? "needs" : "need")} what you switch off, so {(needing.Count == 1 ? "that is" : "those are")} switched off too.");
            ids.AddRange(needing);
        }
        var putBack = manager.SwitchesAsNow(key);
        switch (command)
        {
            case "on":
                foreach (var id in ids)
                    if (manager.EnableWithRequirements(key, id) is { Count: > 0 } also && also.Except(ids).ToList() is { Count: > 0 } others)
                        Console.WriteLine($"{Names([id])} needs {Names(others)}, so {(others.Count == 1 ? "that is" : "those are")} switched on too.");
                break;
            case "off":
                if (manager.Disable(key, [.. ids]) is { Count: > 0 } idle)
                    Console.WriteLine($"{Names(idle)} {(idle.Count == 1 ? "was" : "were")} only on because another mod needed {(idle.Count == 1 ? "it" : "them")}, so {(idle.Count == 1 ? "that is" : "those are")} switched off too.");
                break;
            case "set": manager.Choose(key, ids); break;
            case "alloff": manager.SetEnabledIds(key, []); break;
        }
        int code;
        try
        {
            code = ApplyNow(manager, game);
        }
        catch
        {
            putBack();      // a refused change leaves the list as it was, and so does one that went wrong
            throw;
        }
        if (code != 0 || _dryRun) putBack();
        return code;
    }

    static int ApplyNow(Manager manager, GameInfo game)
    {
        var plan = manager.Plan(game);
        if (!plan.CanApply)
        {
            Console.Error.WriteLine("Can't apply. Nothing was changed.\n");
            Console.Error.Write(PlanReport.Problems(plan) + HowToSettle(game, plan) + HowToLift(game, plan) + (manager.RecordToDecide(game) is { } record ? HowToDecide(game, record) : ""));
            return 2;
        }
        if (!_dryRun) manager.NoteUpdate(plan);
        // when the last mod goes out, what is said after it names the files that are no mod's
        var saidAfter = plan is { NewApplied.Count: 0, NothingToDo: false } && !_dryRun ? plan.Loose?.Text : null;
        foreach (var note in plan.Notes.Where(n => n != saidAfter)) Console.WriteLine("note: " + note);
        foreach (var warning in plan.Warnings) Console.WriteLine("warning: " + warning.Message);
        foreach (var change in plan.Changes) Console.WriteLine("  " + change);
        if (_dryRun)
        {
            Console.WriteLine(plan.Summary() + " (dry run: nothing was changed)");
            Console.Write(HowToLift(game, plan));
            return 0;
        }
        if (plan.NothingToDo)
        {
            Console.WriteLine(plan.Summary());
            Console.Write(HowToLift(game, plan));
            return 0;
        }
        var before = manager.State(plan.Context).Applied;
        manager.Apply(plan);
        var applied = manager.State(plan.Context).Applied;
        Console.WriteLine(applied.Count == 0 ? "Done. " + manager.WithoutMods(game, held: plan.Held.Count > 0) : "Done.");
        foreach (var line in Fingerprints(applied)) Console.WriteLine(line);
        foreach (var file in plan.KeptWords) Console.WriteLine("Kept for you: " + file);
        foreach (var stays in plan.NotTakenOut) Console.WriteLine(stays + ".");
        foreach (var words in manager.FirstWords(manager.Game(game.Game.Key), before)) Console.WriteLine(words);
        Console.Write(HowToLift(game, plan));
        return 0;
    }

    static string[] Fingerprints(IReadOnlyList<AppliedMod> applied) =>
        [$"{Fingerprint.AllLabel}:    {Fingerprint.OfAll(applied)}", $"{Fingerprint.MultiplayerLabel}: {Fingerprint.Of(applied)}"];

    static int UpdateCheck()
    {
        Console.WriteLine($"This is GDIMM {ManagerInfo.Shown}.");
        var (newer, problem) = SelfUpdate.Look(ManagerInfo.Version).GetAwaiter().GetResult();
        if (problem is not null)
        {
            Console.Error.WriteLine("note: " + problem);
            Console.WriteLine("Couldn't tell whether there is a newer version.");
            return 2;
        }
        Console.WriteLine(newer is null ? "No newer version is known." : $"GDIMM {newer.Version} is out: {newer.Page}");
        return newer is null ? 0 : 1;
    }

    static bool _leftOut;
    static readonly HashSet<string> Declined = [];

    /// <summary>
    /// Adds a file. One that isn't signed as what is there is asked about: only a person says yes to it, or the flag that is for
    /// nothing else.
    /// </summary>
    /// <param name="ask">somebody is there to be asked</param>
    static IEnumerable<AddResult> Add(Manager manager, string file, bool trustKeys, bool ask)
    {
        Task<bool> Signer(OtherSigner other)
        {
            Console.WriteLine(other.Question);
            if (trustKeys) return Task.FromResult(true);
            if (ask) return Task.FromResult(Agreed("  Add it all the same?"));
            Console.Error.WriteLine("  It was not added. If you know why it is so, say --trust-key-change as well.");
            _leftOut = true;
            return Task.FromResult(false);
        }
        return manager.AddAsking(file, null, Signer, Declined).ToBlockingEnumerable();
    }

    /// <summary>Adds what is at an address, after showing it. Ends with 1 when something was left out that nobody said no to.</summary>
    static async Task<int> AddFrom(Manager manager, string address, bool trustPlugins, bool trustKeys)
    {
        var code = 0;
        // the same question before the download, where the address tells all there is to know, and after it where it didn't
        List<Offered> Choose(IEnumerable<Offered> items)
        {
            var chosen = new List<Offered>();
            foreach (var item in items)
            {
                var (have, needed) = item.Have(manager);
                Console.WriteLine($"{item.Label}\n  {item.Facts}{(have is null ? "" : "\n  " + have)}{(item.Signed(manager) is { } signed ? "\n  " + signed : "")}");
                if (item.Kind == "plugin") Console.WriteLine("  " + FromAddress.Warning);
                if (_dryRun) chosen.Add(item);
                else if (_yes && item.Kind == "plugin" && !trustPlugins)
                {
                    Console.Error.WriteLine($"  Not added: --yes alone doesn't add a plugin. If you know who made it, say --trust-plugins as well.");
                    code = 1;
                }
                else if (_yes ? needed : Agreed(!item.Described ? "  Download it?" : item.Kind == "plugin" ? "  Add this plugin?" : "  Add it?")) chosen.Add(item);
            }
            return chosen;
        }

        var found = await FromAddress.Look(address, thunderstore: manager.AsksThunderstore);
        var asked = found.Files.Count > 1 || found.Files[0].Described;
        var chosen = asked ? Choose(found.Files) : found.Files;
        if (_dryRun && chosen.All(c => c.Described) || chosen.Count == 0)
        {
            Console.WriteLine(_dryRun ? "Nothing was downloaded or added (--dry-run)." : "Nothing was added.");
            return code;
        }
        using var place = new FromAddress.Landing(manager.DownloadsDir);
        foreach (var item in chosen) Console.WriteLine($"Downloading {item.Label}{(item.Size > 0 ? $" ({ByteSize.Of(item.Size)})" : "")} from {item.Where}…");
        var (here, problems) = await FromAddress.Get(chosen, place);
        foreach (var problem in problems) Console.Error.WriteLine(problem);
        if (problems.Count > 0) code = 1;
        var sure = here.Where(h => h.AsSaid).ToList();
        if (here.Count > sure.Count) sure.AddRange(Choose(here.Where(h => !h.AsSaid)));
        if (_dryRun) Console.WriteLine("Nothing was added (--dry-run).");
        else if (sure.Count == 0) Console.WriteLine("Nothing was added.");
        else
            foreach (var result in sure.SelectMany(item => Add(manager, item.File!, trustKeys, ask: !_yes)))
                Console.WriteLine(result.Message + (manager.RememberSource(result, found.Again) is { } once ? " " + once : ""));
        return code;
    }

    /// <summary>Makes a mod of an ordinary zip and adds it, after showing what it is and where it goes.</summary>
    static async Task<int> ImportZip(Manager manager, List<string> args)
    {
        var (gameName, into, rule, trustKeys) = (Take(args, "--game"), Take(args, "--into"), Take(args, "--rule"), Flag(args, "--trust-key-change"));
        if (into is not null && rule is not null) throw new GdimmException("--into names a folder and --rule a layout: say one of them.");
        if (into is not null && !into.StartsWith('{')) throw new GdimmException($"--into {into}: begin with the folder it is in, like \"{{game}}/Mods\"");
        var choices = new ImportChoices
        {
            Way = into ?? rule, Name = Take(args, "--name"), Version = Take(args, "--version"), Id = Take(args, "--id"),
            WithoutOuter = Flag(args, "--without-outer"), OnlyMe = Flag(args, "--only-me"), WithoutNeeds = Flag(args, "--without-needs"),
        };
        var large = Flag(args, "--large");
        Need(args, 1, "import FILE|URL --game GAME [--into \"{game}/FOLDER\"] [--name NAME] [--version VERSION]");
        using var place = new FromAddress.Landing(manager.DownloadsDir);
        var (file, name, again) = (args[0], Path.GetFileName(args[0]), (string?)null);
        var fetched = FromAddress.IsAddress(args[0]);
        if (fetched)
        {
            var found = await FromAddress.Look(args[0], thunderstore: manager.AsksThunderstore);
            if (found.Files is not [{ Kind: "zip" } zipThere]) throw new GdimmException($"What is at that address isn't an ordinary zip: gdimm-cli add {args[0]}");
            Console.WriteLine($"Downloading {zipThere.Name} from {zipThere.Where}…");
            var (here, problems) = await FromAddress.Get(found.Files, place, imports: true);
            if (problems.Count > 0) throw new GdimmException(problems[0]);
            if (here is not [{ Kind: "import" } item]) throw new GdimmException($"That zip has mods or plugins for GDIMM in it, and needs no import: gdimm-cli add {args[0]}");
            (file, name, again) = (item.File!, item.Name, found.Again);
            choices = choices with { From = item.Package };
        }
        else if (!File.Exists(file)) throw new GdimmException($"{file}: no such file");
        else if (!ForeignZip.Is(file))
        {
            // a mod of ours, or a zip of them
            if (_dryRun) throw new GdimmException($"{name} is for GDIMM already, and needs no import: gdimm-cli inspect, gdimm-cli add");
            foreach (var result in Add(manager, file, trustKeys, ask: !_yes)) Console.WriteLine(result.Message);
            return _leftOut ? 1 : 0;
        }
        var game = gameName is not null ? manager.FindGame(gameName) : (choices.From is { } package ? Import.GameFor(manager, package) : null)
            ?? throw new GdimmException($"A zip doesn't say which game it is for. Say it with --game: {(manager.Games() is { Count: > 0 } games ? string.Join(", ", games.Select(g => g.Game.Name)) : "but there is no game in the list yet; add a mod for it first, such as its loader")}.");
        var zip = ForeignZip.Open(file, name, large);
        var import = new Import(manager, game, zip, choices);
        if (!_yes && !_dryRun)
        {
            // where the zip itself says it, it is right
            if (zip.Described is null && choices.Name is null && Asked($"Name [{import.Name}]: ") is { Length: > 0 } called) choices = choices with { Name = called };
            if (zip.Described?.Version is null && choices.Version is null && Asked($"Version{(import.Version is { } v ? $" [{v}]" : "")}: ") is { Length: > 0 } version) choices = choices with { Version = version };
            import = new Import(manager, game, zip, choices);
        }
        if (import.Way is null)
        {
            var (inZip, inGame) = import.ToChoose();
            Console.WriteLine($"{(import.Ways.Count > 1 ? $"Several mods say where such a zip goes: choose with --rule {string.Join(" or --rule ", import.Ways.Select(w => w.Id))}." : $"Nothing says where the files of {Manifest.Clean(name)} go.")}\n\nIn the zip:\n  {string.Join("\n  ", inZip)}\n\nFolders of {game.Game.Name}:\n  {string.Join("\n  ", inGame)}\n");
            if (!_yes && !_dryRun && Asked("Put it into which folder? (nothing: stop) ") is { Length: > 0 } folder) import = new Import(manager, game, zip, choices = choices with { Way = folder });
            if (import.Way is null)
            {
                Console.Error.WriteLine("Not added. Say the folder with --into, like --into \"{game}/Mods\".");
                return 1;
            }
        }
        Console.Write(import.Text());
        if (_dryRun)
        {
            if (import.Problem is not null) Console.WriteLine("It can't be added like this: " + import.Problem);
            Console.WriteLine($"\nmod.json:\n{import.ManifestText()}\nNothing was added (--dry-run).");
            return import.Problem is null ? 0 : 1;
        }
        if (import.Problem is not null) throw new GdimmException(import.Problem);
        if (!Agreed("Add it?"))
        {
            Console.WriteLine("Nothing was added.");
            return 0;
        }
        foreach (var result in Add(manager, import.Make(place.Dir), trustKeys, ask: !_yes))
            Console.WriteLine(result.Message + (fetched && manager.RememberSource(result, again) is { } once ? " " + once : ""));
        return _leftOut ? 1 : 0;
    }

    static string? Asked(string question)
    {
        Console.Write(question);
        return Console.ReadLine()?.Trim();
    }

    static int CheckUpdates(Manager manager, bool install, bool trustPlugins, bool trustKeys)
    {
        var (found, problems) = Updates.Check(manager.NewestOfEach(), manager.Plugins(), manager.SourceOf, manager.AsksThunderstore).GetAwaiter().GetResult();
        foreach (var problem in problems) Console.Error.WriteLine("note: " + problem);
        if (found.Count == 0) Console.WriteLine("Nothing newer than what you have.");
        foreach (var item in found)
        {
            Console.WriteLine($"{item.Name}: {item.Current} → {item.Version}   ({item.GameName})");
            if (!install) continue;
            if (item.ImportFrom is { } again)
            {
                // what is in it, and where that goes, is looked at anew each time
                Console.WriteLine($"  Not installed: it was imported. Look at the new version with  gdimm-cli import {again} --game {Quoted(item.GameName)}");
                _leftOut = true;
                continue;
            }
            if (item.Kind == "plugin" && !trustPlugins)
            {
                // a plugin is a program: a newer one is as much a decision as the first was
                Console.WriteLine("  Not installed: a plugin is only updated with  gdimm-cli updates --install --trust-plugins");
                _leftOut = true;
                continue;
            }
            var file = Updates.Download(item, manager.DownloadsDir, canon: manager.Canon).GetAwaiter().GetResult();
            foreach (var result in Add(manager, file, trustKeys, ask: false)) Console.WriteLine("  " + result.Message);
            File.Delete(file);
        }
        if (found.Count > 0 && !install) Console.WriteLine("Get them with: gdimm-cli updates --install");
        else if (found.Any(f => f.Kind == "mod") && install) Console.WriteLine("Mods that are on: put the new version into the game with  gdimm-cli apply GAME");
        return _leftOut ? 1 : 0;
    }

    static bool Agreed(string question)
    {
        if (_yes) return true;
        Console.Write(question + " [y/N] ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    static int CleanUp(Manager manager, List<string> args)
    {
        var scan = manager.LookForOlder(args.Count > 0 ? manager.FindGame(args[0]).Game.Key : null);
        Console.WriteLine($"Older versions take {(scan.Older.Count == 0 ? "no room" : ByteSize.Of(scan.Room))}. The limit for each mod: {manager.VersionLimit.Label}");
        foreach (var name in scan.LeftAlone) Console.WriteLine($"note: what is in {name} can't be told right now, so its mods' versions all stay.");
        if (scan.Going.Count == 0)
        {
            Console.WriteLine("Nothing to clean up.");
            return 0;
        }
        foreach (var line in scan.Lines()) Console.WriteLine("  " + line);
        if (_dryRun)
        {
            Console.WriteLine($"{scan.Summary()} (dry run: nothing was changed)");
            return 0;
        }
        if (!Agreed($"Delete {scan.Summary()}?")) return 0;
        Console.WriteLine(manager.CleanUp(scan).Message());
        return 0;
    }

    static int RevertGame(Manager manager, List<string> args, bool putBack, bool verify)
    {
        Need(args, 1, "revert GAME [--verify] [--put-back]");
        var game = manager.FindGame(args[0]);
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        if (putBack)
        {
            var folder = Revert.Earlier(ctx).FirstOrDefault() ?? throw new GdimmException($"Nothing was moved out of {game.Game.Name}.");
            Console.WriteLine(folder);
            if (_dryRun || !Agreed("Put these files back into the game?")) return 0;
            var (back, stayed) = manager.PutBack(game, folder);
            Console.WriteLine($"Put back {back} file{(back == 1 ? "" : "s")}." + (stayed > 0 ? $" {stayed} stayed in the folder: the game has files in those places again, or is another version now." : ""));
            return 0;
        }
        var scan = manager.LookForRevert(game);
        Console.Write(scan.Text());
        Console.WriteLine();
        if (_dryRun)
        {
            Console.WriteLine("Dry run: nothing was changed.");
            return 0;
        }
        // the first step: what isn't Steam's goes out. It is quick, and most of the time it is all that is needed
        string? moved = null;
        if (!scan.NothingToMove)
        {
            if (!Agreed("Take GDIMM's mods out and move out what isn't Steam's?")) return 0;
            var result = manager.Revert(game, step => { });
            moved = result.Folder;
            if (moved is not null) Console.WriteLine($"Moved {result.Moved} file{(result.Moved == 1 ? "" : "s")} to {moved}");
            scan = manager.LookForRevert(game);
        }
        // the second step, only when asked for: it reads the whole game
        if (!verify)
        {
            Console.WriteLine(scan.GameFilesDiffer
                ? $"The game's own files are not as Steam installed them ({scan.Changed.Count} changed, {scan.Missing.Count} missing). Steam's check puts them right:  gdimm-cli revert \"{args[0]}\" --verify"
                : $"The game's own files look unchanged. If the game was patched all the same, Steam's check finds it:  gdimm-cli revert \"{args[0]}\" --verify");
            return 0;
        }
        if (!Agreed("Let Steam check the game's own files? " + RevertScan.CheckTakesLong)) return 0;
        if (scan.Changed.Count > 0) Console.WriteLine($"Copied {scan.Changed.Count} changed file{(scan.Changed.Count == 1 ? "" : "s")} to {manager.KeepChangedFiles(game, moved)}");
        if (Manager.VerifyAddress(game) is { } address)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
                Console.WriteLine("Asked Steam to check the game's own files. Wait until it has finished, then apply your mods.");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Console.WriteLine($"Couldn't reach Steam ({e.Message}). In Steam: the game's Properties, Installed Files, \"Verify integrity of game files\".");
            }
        }
        else Console.WriteLine("A pretend Steam library: the real Steam isn't asked to check anything.");
        return 0;
    }

    static int Status(Manager manager, List<string> args)
    {
        Need(args, 1, "status GAME");
        var game = manager.FindGame(args[0]);
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        if (manager.PretendLine() is { } pretend) Console.WriteLine("note: " + pretend);
        Console.WriteLine($"{ctx.GameDir}  [{ctx.Platform}{(ctx.BuildId is { Length: > 0 } b ? ", build " + b : "")}]");
        if (ctx.Platform == "proton") Console.WriteLine("prefix: " + (ctx.PrefixDir ?? "not known (gdimm-cli prefix GAME DIR)"));
        if (manager.RecordToDecide(game) is { } record)
        {
            Console.Write($"\n{record.Message}\n" + HowToDecide(game, record));
            return 0;
        }
        Console.Write(manager.Report(game));
        var plan = manager.Plan(game);
        if (!_dryRun) manager.NoteUpdate(plan);
        if (plan.Loose is { } loose) plan.Notes.Remove(loose.Text);      // the report above has it
        if (PlanReport.Problems(plan) is { Length: > 0 } problems) Console.Write((plan.CanApply ? "" : "\nCan't be applied as it is.\n") + "\n" + problems + HowToSettle(game, plan) + "\n");
        if (!plan.NothingToDo && plan.CanApply) Console.WriteLine("Not applied yet: " + plan.Summary());
        var state = manager.State(ctx);
        if (state.Files.Count > 0) Console.WriteLine($"{state.Files.Count} file{(state.Files.Count == 1 ? "" : "s")} changed in the game; {state.Files.Values.Count(f => f.Original is not null)} original{(state.Files.Values.Count(f => f.Original is not null) == 1 ? "" : "s")} saved in .gdimm");
        Console.Write(HowStarted(args[0], manager.LaunchOf(game)));
        if (state.Applied.Count == 0 && manager.LeftIn(game) is { Count: > 0 }) Console.WriteLine(manager.WithoutMods(game, held: false));
        foreach (var kept in manager.KeptWords(game.Game.Key)) Console.WriteLine(kept);
        Console.Write(HowToLift(game, plan));
        return 0;
    }

    /// <summary>The commands that answer what to do with a record that isn't this manager's.</summary>
    static string HowToDecide(GameInfo game, RecordClaims record)
    {
        var name = game.Game.SteamAppId?.ToString() ?? game.Game.Key;
        return $"\n  gdimm-cli record {name}            what the record says\n" + (record.CanUse ? $"  gdimm-cli record {name} use        it is yours: use it\n" : "") + $"  gdimm-cli record {name} put-away   move it out of the game's folder\n";
    }

    static int Record(Manager manager, List<string> args)
    {
        const string usage = "record GAME [use|put-away]";
        Need(args, 1, usage);
        if (args.Count > 2 || args.Count == 2 && args[1] is not ("use" or "put-away")) throw new GdimmException("usage: gdimm-cli " + usage);
        var game = manager.FindGame(args[0]);
        if (game.Context is null) throw new GdimmException(game.WhyNot);
        var record = manager.RecordToDecide(game);
        if (record is null && !(args is [_, "put-away"] && manager.CanPutRecordAway(game)))
        {
            Console.WriteLine($"There is nothing to decide for {game.Game.Name}: {(manager.State(game.Context).IsEmpty ? "its folder has no record of mods" : "the record in its folder is this manager's own")}.");
            return 0;
        }
        if (args.Count == 1)
        {
            if (record!.CanUse) Console.WriteLine(record.Message + "\n");
            Console.Write(record.Text() + HowToDecide(game, record));
            return 0;
        }
        if (args[1] == "use")
        {
            if (!record!.CanUse) throw new GdimmException(record.Message);
            Console.WriteLine(record.Text());
            if (_dryRun || !Agreed("Use this record?"))
            {
                Console.WriteLine("Nothing was changed.");
                return 0;
            }
            manager.UseRecord(game, record);
            Console.WriteLine($"The record is this manager's own now. gdimm-cli status {Quoted(args[0])} shows what is in the game.");
            return 0;
        }
        Console.WriteLine($"The record is moved out of the game's folder, and the game is taken as it is now. {Manager.AwayMeansFor(game)}");
        if (_dryRun || !Agreed("Put it away?"))
        {
            Console.WriteLine("Nothing was changed.");
            return 0;
        }
        Console.WriteLine("The record is in " + manager.PutRecordAway(game));
        return 0;
    }

    /// <summary>What starting the game from here does differently while mods in it ask for that. Empty when none does.</summary>
    static string HowStarted(string asked, Launch launch)
    {
        var text = string.Concat(launch.Unknown.Select(name => $"{name} is in the game in a build that isn't in your list any more, so what it needs the game started with isn't known. Apply again.\n"));
        if (!launch.Any) return text;
        if (launch.Problems.Count > 0) return text + $"It can't be started from here as the mods need it: {launch.Problems[0].Message}\n";
        return text + launch.Words.Replace('’', '\'') + $" (gdimm-cli play {Quoted(asked)})\n" +
               (launch.SteamOption is { } option ? $"For Steam's own button, if you want that too, put this into the game's launch options in Steam yourself (GDIMM never does), and take it out again when the mod goes:\n  {option}\n" : "");
    }

    static int Play(Manager manager, List<string> args)
    {
        Need(args, 1, "play GAME [--dry-run]");
        var game = manager.FindGame(args[0]);
        var launch = manager.LaunchOf(game);
        foreach (var name in launch.Unknown) Console.Error.WriteLine($"note: {name} is in the game in a build that isn't in your list any more, so what it needs the game started with isn't known. Apply again.");
        if (!launch.Any)
        {
            if (Manager.PlayAddress(game) is not { } address)
                throw new GdimmException(Pretend.Steam is not null && Manager.RunBySteam(game) ? Pretend.NoPlay : $"Steam doesn't run {game.Game.Name}, and no mod in it says how it is started: start it the way you always do.");
            if (_dryRun) Console.WriteLine($"opens: {address}");
            else
            {
                try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new GdimmException($"Couldn't reach Steam: {e.Message}"); }
                Console.WriteLine($"Asked Steam to start {game.Game.Name}.");
            }
            return 0;
        }
        if (_dryRun)
        {
            var start = launch.Command();
            Console.WriteLine($"program:  {start.FileName}");
            foreach (var argument in start.ArgumentList) Console.WriteLine($"argument: {argument}");
            foreach (var (name, value) in start.Environment.Where(e => Environment.GetEnvironmentVariable(e.Key) != e.Value).OrderBy(e => e.Key, StringComparer.Ordinal)) Console.WriteLine($"variable: {name}={value}");
            if (start.WorkingDirectory.Length > 0) Console.WriteLine($"folder:   {start.WorkingDirectory}");
            return 0;
        }
        launch.Start();
        Console.WriteLine(launch.Direct ? $"Started {game.Game.Name}." : $"Asked Steam to start {game.Game.Name}.");
        return 0;
    }

    static int Compare(Manager manager, List<string> args)
    {
        Need(args, 1, "compare GAME [FILE]");
        var game = manager.FindGame(args[0]);
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        var text = args.Count > 1 ? File.ReadAllText(args[1]) : Console.In.ReadToEnd();
        if (Fingerprint.ParseReport(text) is null && Fingerprint.ParseCode(text) is { } code)
        {
            var here = manager.State(ctx).Applied;
            Console.WriteLine($"You: {Fingerprint.Of(here)}   They: {code}");
            var same = code == Fingerprint.Of(here);
            Console.WriteLine(same ? "The same mods that everyone needs. You can play together." : code == Fingerprint.OfAll(here) ? "All mods are the same. You can play together." : Fingerprint.OnlyACode);
            return same || code == Fingerprint.OfAll(here) ? 0 : 3;
        }
        var theirs = Fingerprint.ParseReport(text) ?? throw new GdimmException("That isn't a GDIMM status. Ask your friend for what gdimm-cli status gives (in the window: \"Copy mod list\", with the advanced details on).");
        var mine = manager.State(ctx).Applied;
        var differences = Fingerprint.Compare(mine, theirs, manager.Held(game), mod => manager.SettingsShown(game.Game.Key, mod));
        var personal = Fingerprint.ComparePersonal(mine, theirs, mod => manager.SettingsShown(game.Game.Key, mod));
        Console.WriteLine($"You: {Fingerprint.Of(mine)}   They: {theirs.Fingerprint}");
        if (differences.Count == 0) Console.WriteLine("The same mods that everyone needs. You can play together.");
        if (differences.Count == 0 && theirs.All is { } all) Console.WriteLine(all == Fingerprint.OfAll(mine) ? "All the other mods are the same, too." : personal.Count > 0 ? "What not everyone needs to have the same differs, which doesn't matter for playing together." : "The mods that not everyone needs differ, which doesn't matter for playing together.");
        foreach (var difference in differences.Count == 0 ? Fingerprint.CompareLocalOrders(mine, theirs) : differences) Console.WriteLine("  " + difference);
        foreach (var setting in personal) Console.WriteLine("  " + setting);
        if (theirs.SteamBuild is { } build && ctx.BuildId is { Length: > 0 } own && own != build) Console.WriteLine($"The game itself is another version: Steam build {own} here, {build} there.");
        return differences.Count == 0 ? 0 : 3;
    }

    /// <summary>For conflicts that a ranking settles: the commands that do it, one for each mod that can be let win over all the others.</summary>
    static string HowToSettle(GameInfo game, Plan plan)
    {
        var name = game.Game.SteamAppId?.ToString() ?? game.Game.Key;
        var commands = plan.Blocking.SelectMany(p => p.Choices.Select(c => $"  gdimm-cli rank {name} {c.ModId} over {string.Join(' ', c.Over)}")).Distinct().ToList();
        return commands.Count == 0 ? "" : $"\nTo have them on together, choose whose is used, then try again:\n{string.Join('\n', commands)}\n";
    }

    /// <summary>For mods that are held: which they are, and the commands that put them in all the same.</summary>
    static string HowToLift(GameInfo game, Plan plan)
    {
        if (plan.Held.Count == 0) return "";
        var name = game.Game.SteamAppId?.ToString() ?? game.Game.Key;
        return $"\nHeld since the game was updated: {string.Join(", ", plan.Held.Select(h => h.Name))}. To put {(plan.Held.Count == 1 ? "it" : "one")} into the game all the same, say so with this, and then apply:\n" +
               string.Concat(plan.Held.Where(h => h.Needs is null).Select(h => $"  gdimm-cli anyway {name} {h.Id}\n"));
    }

    static int Anyway(Manager manager, List<string> args)
    {
        Need(args, 2, "anyway GAME ID");
        if (_dryRun) throw new GdimmException("anyway changes nothing in the game, so there is no dry run of it. See what it comes to with: gdimm-cli apply GAME --dry-run");
        var game = manager.FindGame(args[0]);
        if (game.Context is null) throw new GdimmException(game.WhyNot);
        foreach (var mod in manager.ApplyAnyway(game, args[1])) Console.WriteLine($"{mod.Name} isn't held any more. It stays like that until another game update changes its files.");
        var plan = manager.Plan(game);
        Console.Write(HowToSettle(game, plan) + HowToLift(game, plan));
        if (!plan.CanApply) Console.WriteLine("It can't be applied as it is: gdimm-cli status " + Quoted(args[0]));
        else if (!plan.NothingToDo) Console.WriteLine("Not applied yet: gdimm-cli apply " + Quoted(args[0]));
        return 0;
    }

    static int Rank(Manager manager, List<string> args)
    {
        const string usage = "rank GAME [ID over ID... | ID up|down|off]";
        Need(args, 1, usage);
        var game = manager.FindGame(args[0]);
        var key = game.Game.Key;
        if (args.Count > 1)
        {
            if (_dryRun) throw new GdimmException("rank changes nothing in the game, so there is no dry run of it. See what it comes to with: gdimm-cli apply GAME --dry-run");
            if (args.Count >= 4 && args[2] == "over" && manager.AlsoAbove(key, args[1], [.. args.Skip(3)]) is { Count: > 0 } also)
                Console.WriteLine($"This also puts {args[1]} above {PlanReport.Names(also)}, which stood above it: where those differ, its own is used from now on.");
            if (args.Count == 4 && args[2] == "over") manager.RankOver(key, args[1], args[3]);
            else if (args.Count > 4 && args[2] == "over") manager.RankOver(key, args[1], [.. args.Skip(3)]);
            else if (args.Count == 3 && args[2] is "up" or "down") manager.MoveRanked(key, args[1], args[2] == "up");
            else if (args.Count == 3 && args[2] == "off") manager.Unrank(key, args[1]);
            else throw new GdimmException("usage: gdimm-cli " + usage);
        }
        var ranking = manager.Ranking(key);
        var mods = manager.Mods(game);
        if (ranking.Count == 0) Console.WriteLine($"No mod of {game.Game.Name} is ranked: two mods that bring the same thing differently can't be on together.");
        else Console.WriteLine($"Mod priority for {game.Game.Name}, highest first. Where these mods bring the same thing differently, the highest that is on wins:");
        for (var i = 0; i < ranking.Count; i++)
        {
            var mod = mods.FirstOrDefault(m => m.Id == ranking[i]);
            Console.WriteLine($"  {i + 1}. {ranking[i],-28} {mod?.Manifest.Name}{(mod is null ? "(not in the list)" : mod.Enabled ? "" : "  (off)")}");
        }
        if (game.Context is null) return 0;
        var plan = manager.Plan(game);
        foreach (var pair in plan.Settled) Console.WriteLine("  " + pair.Note);
        var open = plan.Blocking.Where(p => p.Choices.Count > 0).ToList();
        foreach (var problem in open) Console.WriteLine($"  Not decided yet: {PlanReport.Question(problem)}.");
        if (plan.Settled.Count == 0 && open.Count == 0)
            Console.WriteLine(plan.CanApply ? "The mods that are on bring nothing that it has to decide now." : "There is nothing now that it can decide. What is in the way of the mods: gdimm-cli status " + args[0]);
        Console.Write(HowToSettle(game, plan));
        if (plan is { CanApply: true, NothingToDo: false }) Console.WriteLine("Not applied yet: gdimm-cli apply " + Quoted(args[0]));
        return 0;
    }

    static int Order(Manager manager, List<string> args)
    {
        Need(args, 1, "order GAME");
        var game = manager.FindGame(args[0]);
        var plan = manager.Plan(game);
        var order = plan.Order;
        if (order.Mods.Count == 0)
        {
            Console.WriteLine($"No mod of {game.Game.Name} is on.");
            return 0;
        }
        Console.WriteLine($"The order of the mods of {game.Game.Name} that are on. Each is loaded after the ones above it, and goes over them:");
        for (var i = 0; i < order.Mods.Count; i++)
        {
            var mod = order.Mods[i];
            Console.WriteLine($"  {i + 1,3}. {mod.ModId,-28} {mod.Name}{(mod.Why is null ? "" : $"   ({mod.Why})")}");
        }
        foreach (var overruled in order.Overruled) Console.WriteLine("  Not as you ranked them: " + overruled);
        foreach (var problem in plan.Blocking) Console.WriteLine("  In the way: " + problem.Message);
        Console.WriteLine(order.Written.Count == 0 ? "\nThe game is told nothing of it: no two of these mods add lines to one list, and none has files that are named by an order." : "\nWhere the game reads it:");
        foreach (var written in order.Written)
            Console.WriteLine(written.LastWins is { } last
                ? $"  file names, '{written.What}' (the {(last ? "last" : "first")} one wins): {string.Join(", ", written.Mods.Select(m => $"{m.Number} {m.Name}"))}"
                : $"  lines in {written.What}: {(written.Arranged ? "you or the game have put them into an order of their own, and it stays. New ones go to the end. GDIMM's would be " : "")}{string.Join(", ", written.Mods.Select(m => m.Name))}");
        if (order.Mods.Any(m => m is { Settled: false })) Console.WriteLine($"\nWhere nothing says which of two comes first, you can: gdimm-cli rank {Quoted(args[0])} ID over ID");
        if (plan is { CanApply: true, NothingToDo: false }) Console.WriteLine("Not applied yet: gdimm-cli apply " + Quoted(args[0]));
        return 0;
    }

    static int Option(Manager manager, List<string> args)
    {
        Need(args, 2, "option GAME ID [NAME [VALUE]]");
        var game = manager.FindGame(args[0]);
        var mod = manager.Mods(game).FirstOrDefault(m => m.Id == args[1]) ?? throw new GdimmException($"There is no mod '{args[1]}' for {game.Game.Name}.");
        if (args.Count >= 4)
        {
            manager.SetSetting(game.Game.Key, mod.Id, args[2], args[3] == "default" ? null : mod.Manifest.Settings.FirstOrDefault(s => s.Id == args[2])?.Typed(args[3]) ?? args[3]);
            Console.WriteLine("Saved. It takes effect with the next apply: gdimm-cli apply " + Quoted(args[0]));
            return 0;
        }
        var values = EnabledMod.Of(mod.Package, mod.Settings).Settings;
        if (mod.Manifest.Settings.Count == 0) Console.WriteLine($"{mod.Manifest.Name} has no settings.");
        foreach (var def in mod.Manifest.Settings.Where(d => args.Count < 3 || d.Id == args[2]))
        {
            var range = def.Type switch
            {
                SettingType.Integer => $"a number{(def.Min is { } lo ? " from " + lo : "")}{(def.Max is { } hi ? " to " + hi : "")}",
                SettingType.Boolean => "true or false (on and off do, too)",
                SettingType.Choice => string.Join(" | ", def.Choices.Select(c => c.Value)),
                SettingType.Key => "a key, like F8 or K",
                _ => "text",
            };
            string Show(string v) => def.Type == SettingType.Key ? def.Shown(v) : v;
            Console.WriteLine($"{def.Id} = {Show(values[def.Id])}{(values[def.Id] == def.Default ? "" : $"  (default {Show(def.Default)})")}\n    {def.Label}: {range}{(def.Personal ? "; only you, friends can have another" : "")}{(def.Note is null ? "" : "\n    " + def.Note)}");
        }
        return 0;
    }

    static int MenuEntry(bool remove)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.WriteLine(OperatingSystem.IsWindows()
                ? "Windows doesn't need this: right-click GDIMM.exe and choose \"Pin to Start\"."
                : "This is for Linux desktops only.");
            return 0;
        }
        var data = DesktopEntry.DataHome();
        if (_dryRun)
        {
            Console.WriteLine($"Would {(remove ? "remove" : "write")} {DesktopEntry.EntryFile(data)} and {DesktopEntry.IconFile(data)}");
            return 0;
        }
        if (remove)
        {
            var gone = DesktopEntry.Remove(data);
            foreach (var file in gone) Console.WriteLine("Removed " + file);
            if (gone.Count == 0) Console.WriteLine("There is no menu entry to remove.");
            return 0;
        }
        foreach (var file in DesktopEntry.Write(AppContext.BaseDirectory, data)) Console.WriteLine("Wrote " + file);
        Console.WriteLine("The Green Dragon Inn Mod Manager is in the application menu now. It starts the program in this folder: when you move the folder, or use another version's, run this again from there.");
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
        var plugin = Flag(args, "--plugin");
        Need(args, 1, "init DIR [--plugin]");
        var dir = args[0];
        if (plugin) return PluginTemplate.Write(dir);
        var file = Path.Combine(dir, "mod.json");
        if (File.Exists(file)) throw new GdimmException($"{file} is already there.");
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        File.WriteAllText(file, """
            {
              "format": "gdimm-1",
              // a short name for the game, a dot, the mod: lowercase. It can never change once friends have the mod
              "id": "thegame.mymod",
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
        Console.WriteLine($"Wrote {file}. Put the mod's files into {Path.Combine(dir, "files")}, then: gdimm-cli pack \"{dir}\"\nEvery step and field: docs/PACKAGE_FORMAT.md");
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

    static int MakeKey(List<string> args)
    {
        var file = args.Count > 0 ? args[0] : MakerKey.DefaultFile;
        var key = MakerKey.Make(file);
        Console.WriteLine($"""
            {Path.GetFullPath(file)}
              key {Signatures.Short(key.Fingerprint)}

            Keep this file secret: whoever has it can make versions of your mods that pass for yours.
            Keep a copy of it somewhere else, and never in a mod's folder.
            If it is lost, make a new one: players are then asked once whether they want the version with the other key.

            Sign with it: gdimm-cli pack DIR --release --sign{(args.Count > 0 ? $" \"{file}\"" : "")}
            """);
        return 0;
    }

    static int Sign(List<string> args)
    {
        var keys = new List<MakerKey>();
        while (Take(args, "--key") is { } file) keys.Add(MakerKey.Load(file));
        Need(args, 1, "sign FILE... [--key KEYFILE]");
        if (keys.Count == 0) keys.Add(MakerKey.Load());
        foreach (var file in args) Console.WriteLine($"{file}\n  signed, key {Signatures.Sign(file, keys).Shown}");
        return 0;
    }

    /// <summary>"--sign", or "--sign KEYFILE". What follows it is the key's file unless it is a folder, which is the one to pack.</summary>
    static MakerKey? SignWith(List<string> args)
    {
        var at = args.IndexOf("--sign");
        if (at < 0) return null;
        args.RemoveAt(at);
        if (at >= args.Count || args[at].StartsWith('-') || Directory.Exists(args[at])) return MakerKey.Load();
        var file = args[at];
        args.RemoveAt(at);
        return MakerKey.Load(file);
    }

    /// <summary>Signs what was just packed, or says why that would be good.</summary>
    static void SignPacked(string file, MakerKey? key, bool release, bool plugin)
    {
        if (key is not null) Console.WriteLine($"  Signed, key {Signatures.Sign(file, [key]).Shown}");
        else if (release)
            Console.WriteLine(plugin
                ? "  note: it is not signed. A plugin is a program, so whoever takes over the place you publish it at could run theirs on every player's PC as your next version. Please sign it: \"gdimm-cli keygen\" once, then pack with --sign."
                : "  note: it is not signed. Signed, a later version that isn't from you is noticed: \"gdimm-cli keygen\" once, then pack with --sign.");
    }

    static string SignatureLine(Signatures signed) => signed.Wrong ? "signature: NOT VALID. The file was changed after it was signed, or is damaged; no manager adds it"
        : signed.Signed ? $"signed, and the signature is valid: key {signed.Shown}" : "not signed";

    static int Pack(List<string> args)
    {
        var output = Take(args, "-o") ?? Take(args, "--output");
        var bump = Take(args, "--bump");
        var release = Flag(args, "--release");
        _newGame = Flag(args, "--new-game");
        var key = SignWith(args);
        Need(args, 1, "pack DIR [-o OUT] [--release] [--bump patch|minor|major] [--sign [KEYFILE]]");
        var dir = Path.GetFullPath(args[0]);
        if (!Directory.Exists(dir)) throw new GdimmException($"{args[0]}: there is no such folder. pack makes the file from a folder with a mod.json or a plugin.json in it");
        if (!File.Exists(Path.Combine(dir, "mod.json")) && !File.Exists(Path.Combine(dir, "plugin.json"))) throw new GdimmException($"{args[0]}: there is no mod.json (for a mod) and no plugin.json (for a plugin) in this folder");
        if (File.Exists(Path.Combine(dir, "plugin.json")) && !File.Exists(Path.Combine(dir, "mod.json"))) return PackPlugin(dir, args[0], output, bump, release, key);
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
        var record = new ReleaseRecord(dir);
        var ledger = record.Versions;
        var releasedAs = ledger[manifest.Version.ToString()] is JsonObject r ? r["content_id"]?.GetValue<string>() : null;
        var isTheRelease = releasedAs == source.ContentId;
        if (release && releasedAs is not null && !isTheRelease)
            throw new GdimmException($"{manifest.Name} {manifest.Version} was already released with other contents (build {releasedAs}; this is {source.ContentId}).\n" +
                                     "Two different mods must not share a version number. Raise it: gdimm-cli pack DIR --release --bump patch");
        var newer = ledger.Select(p => p.Key).Where(v => ModVersion.TryParse(v, out _)).Select(ModVersion.Parse).Where(v => v > manifest.Version).ToList();
        if (release && newer.Count > 0) throw new GdimmException($"{manifest.Version} is lower than {newer.Max()}, which was already released. Raise the version.");

        var (commit, dirty) = Git(dir);
        if (release && dirty) Console.WriteLine("warning: there are uncommitted changes in this folder; the release won't match any commit.");
        var label = release || isTheRelease || manifest.Version.Label is not null ? null : "dev." + source.ContentId;
        var packagedVersion = label is null ? manifest.Version.ToString() : manifest.Version + "-" + label;

        var fileName = PackName.For(manifest.Name, manifest.Id, packagedVersion, ManagerInfo.PackageExtension);
        var outFile = output is null ? Path.Combine(Directory.GetCurrentDirectory(), fileName)
            : Directory.Exists(output) || output.EndsWith('/') || output.EndsWith('\\') ? Path.Combine(output, fileName) : output;

        var package = Package.Pack(dir, outFile, json =>
        {
            json["version"] = packagedVersion;
            if (commit is not null) json["build"] = new JsonObject { ["commit"] = commit, ["dirty"] = dirty };
            return true;
        });

        if (release && releasedAs is null) record.Add(manifest.Version, source.ContentId, commit);
        Console.WriteLine($"{outFile}");
        Console.WriteLine($"  {package.Manifest.Name} {package.Manifest.Version}  build {package.ContentId}  ({package.Files.Count} files, {new FileInfo(outFile).Length / 1024.0:0.#} KB)");
        SignPacked(outFile, key, release, plugin: false);
        if (label is not null)
            Console.WriteLine($"  A test build. For the file you hand to friends: gdimm-cli pack \"{args[0]}\" --release" +
                              (releasedAs is not null ? " --bump patch   (" + manifest.Version + " is already out)" : ""));
        else if (release) Console.WriteLine($"  Released. {Path.GetFileName(record.File)} records it: commit that file with the mod.");
        ArtNotes(package.Manifest.Game, package.ReadFile);
        HiddenNote(dir);
        foreach (var unused in package.Unused()) Console.WriteLine("  note: " + unused);
        EncryptedNote(source);
        if (hint is not null) Console.WriteLine("\nnote: " + hint);
        return 0;
    }

    static void HiddenNote(string dir)
    {
        const int named = 5;
        if (Package.Hidden(dir) is not { Count: > 0 } hidden) return;
        Console.WriteLine($"  note: {(hidden.Count == 1 ? "a file is" : $"{hidden.Count} files are")} not in the package, because names that begin with a dot are left out: {string.Join(", ", hidden.Take(named))}{(hidden.Count > named ? ", …" : "")}");
    }

    /// <summary>When the game is on this PC: whether a pattern of the mod's is meant for a program whose code can't be read on the disk.</summary>
    static void EncryptedNote(Package package)
    {
        var files = package.Manifest.Install.OfType<PatchOp>().Where(p => p.Find.Count > 0 && p.File.Root == "game").Select(p => p.File).DistinctBy(f => f.Key).ToList();
        if (files.Count == 0 || GameContext.Locate(package.Manifest.Game, null, out _) is not { } game) return;
        foreach (var file in files)
        {
            try
            {
                if (SteamWrapper.Encrypts(File.ReadAllBytes(game.Resolve(file)))) Console.WriteLine($"  warning: {file} as it is on this PC: {SteamWrapper.Explained}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException) { }
        }
    }

    /// <summary>What a packed mod or plugin brings as pictures of its game, and what could be better about them.</summary>
    static void ArtNotes(GameRef game, Func<string, byte[]> read)
    {
        if (game.Icon is null || game.Banner is null)
            Console.WriteLine($"  Without {(game.Icon is null && game.Banner is null ? "an icon or a banner" : game.Icon is null ? "an icon" : "a banner")} for the game (optional): \"game\": {{ \"icon\": \"art/icon.png\", \"banner\": \"art/banner.jpg\" }}");
        foreach (var kind in ArtRules.Kinds)
            if (game.Picture(kind) is { } path && ArtRules.Advice(kind, read(path)) is { } advice) Console.WriteLine("  note: " + advice);
    }

    static string ArtLine(ArtKind kind, string path, byte[] data)
    {
        var size = ArtRules.Measure(data);
        return $"{ArtRules.Word(kind)}: {path}  ({size?.Width}×{size?.Height}, {data.Length / 1024.0:0.#} KB)";
    }

    /// <summary>The same rules as for a mod: a test build is labelled, a released version number is never reused for other contents.</summary>
    static int PackPlugin(string dir, string shown, string? output, string? bump, bool release, MakerKey? key)
    {
        var manifestFile = Path.Combine(dir, "plugin.json");
        if (bump is not null)
        {
            var text = File.ReadAllText(manifestFile);
            var old = PluginInfo.Open(dir, making: true).Version;
            var next = old.Bump(bump);
            var pattern = new Regex("(\"version\"\\s*:\\s*\")" + Regex.Escape(old.ToString()) + "\"");
            if (!pattern.IsMatch(text)) throw new GdimmException($"Couldn't find \"version\": \"{old}\" in plugin.json to raise it.");
            File.WriteAllText(manifestFile, pattern.Replace(text, "${1}" + next + "\"", 1));
            Console.WriteLine($"Version: {old} → {next}");
        }
        var source = PluginInfo.Open(dir, making: true);
        PluginCode.CheckLibrary(source);
        var hint = CheckGame(source.Game);
        if (source.Version.Label is not null && release) throw new GdimmException($"{source.Version} has a label; a release is a plain version like 1.2.0.");
        var record = new ReleaseRecord(dir, source.Id);
        var releasedAs = record.Versions[source.Version.ToString()] is JsonObject r ? r["content_id"]?.GetValue<string>() : null;
        var isTheRelease = releasedAs == source.ContentId;
        if (release && releasedAs is not null && !isTheRelease)
            throw new GdimmException($"{source.Name} {source.Version} was already released with other contents (build {releasedAs}; this is {source.ContentId}).\n" +
                                     "Two different plugins must not share a version number. Raise it: " + (Path.GetDirectoryName(record.File) == dir ? "gdimm-cli pack DIR --release --bump patch" : "\"version\" in the plugin.json that is copied into this folder, then build it again"));
        var (commit, dirty) = Git(dir);
        var label = release || isTheRelease || source.Version.Label is not null ? null : "dev." + source.ContentId;
        var packagedVersion = label is null ? source.Version.ToString() : source.Version + "-" + label;
        var fileName = PackName.For(source.Name, source.Id, packagedVersion, ManagerInfo.PluginExtension);
        var outFile = output is null ? Path.Combine(Directory.GetCurrentDirectory(), fileName)
            : Directory.Exists(output) || output.EndsWith('/') || output.EndsWith('\\') ? Path.Combine(output, fileName) : output;
        var packed = PluginInfo.Pack(dir, outFile, json =>
        {
            json["version"] = packagedVersion;
            if (commit is not null) json["build"] = new JsonObject { ["commit"] = commit, ["dirty"] = dirty };
            return true;
        });
        // written for a known release, too, when it is on record only in the folder of built files: that goes with the next build
        if (release && (releasedAs is null || !File.Exists(record.File))) record.Add(source.Version, source.ContentId, commit);
        Console.WriteLine(outFile);
        Console.WriteLine($"  plugin {packed.Name} {packed.Version}  build {packed.ContentId}  ({packed.Files.Count} files, {new FileInfo(outFile).Length / 1024.0:0.#} KB)");
        SignPacked(outFile, key, release, plugin: true);
        if (label is not null) Console.WriteLine($"  A test build. For the file you hand to friends: gdimm-cli pack \"{shown}\" --release");
        else if (release) Console.WriteLine($"  Released. {record.File} records it: commit that file with the plugin.");
        ArtNotes(packed.Game, packed.ReadFile);
        HiddenNote(dir);
        if (hint is not null) Console.WriteLine("\nnote: " + hint);
        return 0;
    }

    static int Inspect(List<string> args)
    {
        Need(args, 1, "inspect FILE|DIR");
        if (PluginInfo.IsPluginFile(args[0]))
        {
            var plugin = PluginInfo.Open(args[0], making: Directory.Exists(args[0]));
            if (plugin.IsFolder) PluginCode.CheckLibrary(plugin);
            Console.WriteLine($"plugin {plugin.Name} {plugin.Version}   id {plugin.Id}   build {plugin.ContentId}");
            if (!plugin.IsFolder) Console.WriteLine(SignatureLine(plugin.Signatures));
            Console.WriteLine($"for {plugin.Game.Name} ({plugin.Game.Key})");
            if (plugin.Authors.Count > 0) Console.WriteLine("by " + string.Join(", ", plugin.Authors));
            if (plugin.Description.Length > 0) Console.WriteLine("\n" + plugin.Description);
            Console.WriteLine($"\nA plugin is a program: {plugin.AssemblyFile}, class {plugin.TypeName}. It can do whatever you can.");
            foreach (var file in plugin.Files.Values) Console.WriteLine($"  {file.Path}  ({file.Size} bytes)");
            foreach (var kind in ArtRules.Kinds)
                if (plugin.Art(kind) is { } picture) Console.WriteLine(ArtLine(kind, picture.Path, plugin.ReadFile(picture.Path)));
            return 0;
        }
        var package = Package.Open(args[0]);
        var m = package.Manifest;
        if (!package.IsFolder) package.VerifyAll();
        Console.WriteLine($"{m.Name} {m.Version}   id {m.Id}   build {package.ContentId}{(m.SourceCommit is null ? "" : "   commit " + m.SourceCommit)}");
        if (!package.IsFolder) Console.WriteLine(SignatureLine(package.Signatures));
        Console.WriteLine($"for {m.Game.Name} ({m.Game.Key}; found by {string.Join(" or ", m.Game.Probe)})");
        if (m.Game.LookIn.Count > 0) Console.WriteLine($"looked for in {string.Join(", ", m.Game.LookIn.Select(GameHints.Shown))}");
        if (m.MadeFor is { } madeFor) Console.WriteLine("made for the game's version " + madeFor);
        foreach (var rules in m.Imports) Console.WriteLine($"players can import ordinary zips for {rules.Kind}: {string.Join(", ", rules.Rules.Select(r => $"{string.Join(" ", r.From)} → {r.To}"))}");
        if (m.LoadsFrom.Count > 0) Console.WriteLine("the game loads everything from " + string.Join(", ", m.LoadsFrom.Select(l => l.In + (l.Only.Count > 0 ? $" ({string.Join(", ", l.Only)})" : ""))));
        if (m.Authors.Count > 0) Console.WriteLine("by " + string.Join(", ", m.Authors));
        if (m.Homepage is { Length: > 0 } homepage) Console.WriteLine("homepage: " + Manifest.Clean(homepage));
        Console.WriteLine("multiplayer: " + m.Multiplayer switch
        {
            Multiplayer.Everyone => "every player needs it (part of the fingerprint)",
            Multiplayer.Host => "only the host needs it",
            _ => "only changes your own game",
        });
        if (m.Description.Length > 0) Console.WriteLine("\n" + m.Description);
        foreach (var change in m.Changes) Console.WriteLine("  - " + change);
        if (m.Requires.Count > 0) Console.WriteLine("needs: " + string.Join(", ", m.Requires.Select(r => r.Id + (r.Range is null ? "" : " " + r.Range))));
        if (m.RequiresPlugins.Count > 0) Console.WriteLine("needs the plugin: " + string.Join(", ", m.RequiresPlugins.Select(r => r.Id + (r.Range is null ? "" : " " + r.Range))));
        if (m.Conflicts.Count > 0) Console.WriteLine("not together with: " + string.Join(", ", m.Conflicts));
        if (m.Overrides.Count > 0) Console.WriteLine("wins over: " + string.Join(", ", m.Overrides));
        if (m.LoadAfter.Count > 0) Console.WriteLine("loaded after, when they are on: " + string.Join(", ", m.LoadAfter));
        if (m.LoadBefore.Count > 0) Console.WriteLine("loaded before, when they are on: " + string.Join(", ", m.LoadBefore));
        foreach (var (name, rules) in m.Orders)
            Console.WriteLine($"the order '{name}': the {(rules.LastWins ?? OrderRules.UsuallyLastWins ? "last" : "first")} file by name wins, {rules.Width ?? OrderRules.UsualWidth} digits");
        if (m.Settings.Count > 0) Console.WriteLine("settings: " + string.Join(", ", m.Settings.Select(s => $"{s.Id} ({s.Type.ToString().ToLowerInvariant()}, default {s.Default}{(s.Personal ? ", personal" : "")})")));
        if (m.AfterInstall is { Length: > 0 } after) Console.WriteLine("says once it is in the game: " + after);
        foreach (var (kind, picture) in package.Art) Console.WriteLine(ArtLine(kind, picture.Path, package.ReadFile(picture.Path)));
        Console.WriteLine(m.Install.Count > 0 ? "\nsteps:" : m.Requires.Count > 0 ? "\nno steps: it only switches on the mods it needs" : "\nno steps: it changes nothing in the game");
        foreach (var op in m.Install)
        {
            var when = op.When is null ? "" : "   [only " + string.Join(", ", new[]
            {
                op.When.Platforms is { Count: > 0 } platforms ? "on " + string.Join("/", platforms) : null,
                op.When.Settings is { Count: > 0 } wanted ? "when " + string.Join(", ", wanted.Select(x => x.Key + "=" + x.Value)) : null,
            }.Where(x => x is not null)) + "]";
            Console.WriteLine("  " + op switch
            {
                CopyOp c => $"copy {c.From} → {c.To}  ({package.Expand(c.From).Count()} file(s){(c.Mode == CopyMode.Replace ? "" : ", " + c.Mode.ToString().ToLowerInvariant())}{(c.Executable ? ", executable" : "")}{Expecting(c.Expect)}{(c.Order is null ? "" : $", {{order}} is its number in '{c.Order}'")})",
                RemoveOp r => $"remove {r.File}{(r.Expect.Count > 0 ? $"  ({Expecting(r.Expect)[2..]})" : "")}",
                PatchOp p => $"patch {p.File}  ({p.Bytes.Count + p.Find.Count} change(s))",
                DeltaOp d => $"delta {d.File}  ({string.Join("; ", d.Patches.Select(p => $"{p}, {package.Files[p].Size} bytes"))})",
                IniOp i => $"set {string.Join(", ", i.Set.Select(s => (s.Section.Length > 0 ? "[" + s.Section + "] " : "") + s.Key + "=" + s.Value))} in {i.File}",
                LinesOp l => $"lines {l.File}{(l.Section is null ? "" : l.Section.Length == 0 ? " before the first section" : $" [{l.Section}]")}  (has to have {string.Join(", ", l.Add.Select(x => $"\"{x}\""))}{(l.Create ? "" : "; the file must be there")})",
                DllOverrideOp d => $"Proton: load the game folder's {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))}",
                ArchiveOp a => $"archive {a.File}  ({(a.Create ? "made if missing; " : "")}{a.Replace.Count} entr{(a.Replace.Count == 1 ? "y" : "ies")} replaced, {a.Add.Count} added)",
                DeriveOp d => $"derive {d.File} from {d.From}  (by the plugin {d.PluginId}: {d.MakerName})",
                LaunchOp l => $"launch  starts the game {l.Words}  (only when it is started from GDIMM)",
                BuildOp b => $"build   the files in {b.From}{(b.As.Length > 0 ? " as " + b.As + "/…" : "")}  (by the plugin {b.PluginId}: {b.BuilderName})",
                _ => op.ToString(),
            } + when);
        }
        return 0;
        static string Expecting(IReadOnlyList<string> expect) => expect.Count == 0 ? "" : $", only for {expect.Count} known version{(expect.Count == 1 ? "" : "s")} of the original";
    }

    /// <summary>
    /// The test a mod maker runs before handing a file out: a pretend game in a temporary folder, with its own pretend Wine
    /// prefix and no Steam, so nothing of the real PC is in reach. The mods go in, what happened is shown, they come out,
    /// and the folder is compared with how it was.
    /// </summary>
    static int Try(List<string> args)
    {
        var from = Take(args, "--from");
        var keep = Flag(args, "--keep");
        var set = new List<string>();
        while (Take(args, "--set") is { } value) set.Add(value);
        Need(args, 1, "try FILE... [--from GAME_DIR] [--set ID=VALUE] [--keep]");
        var root = Path.Combine(Path.GetTempPath(), "gdimm-try-" + Guid.NewGuid().ToString("N")[..8]);
        var gameDir = Path.Combine(root, "game");
        var prefix = Path.Combine(root, "pfx");
        Directory.CreateDirectory(gameDir);
        foreach (var dir in new[] { "Documents", "AppData/Roaming", "AppData/Local", "AppData/LocalLow" })
            Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", dir));
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\DllOverrides] 1\n#time=1\n\n");
        var pretend = new List<(string Name, string Value)> { ("GDIMM_HOME", Path.Combine(root, "home")), ("GDIMM_STEAM_ROOTS", Path.Combine(root, "no-steam")), ("GDIMM_PREFIX", prefix) };
        // the player's own folders, on every system: {documents}, {config} and the others are in there, each under its name
        var own = Pretend.Roots(OperatingSystem.IsWindows());
        pretend.Add((Pretend.FoldersVariable, root));
        foreach (var name in own) Directory.CreateDirectory(Path.Combine(root, name));
        if (OperatingSystem.IsLinux()) pretend.AddRange([("XDG_CONFIG_HOME", Path.Combine(root, "config")), ("XDG_DATA_HOME", Path.Combine(root, "data"))]);
        var asBefore = pretend.Select(v => (v.Name, Value: Environment.GetEnvironmentVariable(v.Name))).ToList();
        var (ready, modsToo) = (false, false);
        foreach (var (name, value) in pretend) Environment.SetEnvironmentVariable(name, value);
        try
        {
            var manager = new Manager(Path.Combine(root, "home"));
            foreach (var file in args)
            {
                // a folder is packed first, as a test build
                var name = Path.Combine(root, Guid.NewGuid().ToString("N")[..6]);
                var packed = !Directory.Exists(file) ? file
                    : PluginInfo.IsPluginFile(file) && !Package.LooksLikePackage(file) ? PackedPlugin(file, name + ManagerInfo.PluginExtension)
                    : Package.Pack(file, name + ManagerInfo.PackageExtension).Location;
                foreach (var result in manager.Add(packed)) Console.WriteLine(result.Message);
            }
            static string PackedPlugin(string folder, string to)
            {
                var plugin = PluginInfo.Pack(folder, to);
                PluginCode.CheckLibrary(plugin);
                return plugin.Location;
            }
            foreach (var plugin in manager.Plugins())
            {
                PluginCode.Forget(plugin.Id);
                try { PluginCode.Load(plugin); }
                catch (GdimmException e) { throw new GdimmException($"PROBLEM: the plugin {plugin.Name} can't be loaded: {e.Message}"); }
            }
            foreach (var plugin in manager.Plugins())
                if (PluginCode.CheckNames(plugin) is { } wrong) Console.WriteLine("warning: " + wrong);
            var games = manager.Games();
            if (games.Count != 1) throw new GdimmException($"These mods are for {games.Count} games ({string.Join(", ", games.Select(g => g.Game.Name))}); try one game's mods at a time.");
            var game = games[0];
            var mods = manager.ModsFor(game.Game.Key);

            // the pretend game: the file the game is known by, and from a real folder the files the mods work on
            var probe = game.Game.Probe[0];
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(gameDir, probe))!);
            File.WriteAllText(Path.Combine(gameDir, probe), "a pretend game");
            if (from is not null)
            {
                if (GameContext.MatchProbe(game.Game, from) is null) throw new GdimmException($"{from} doesn't look like {game.Game.Name}: there is no {string.Join(" or ", game.Game.Probe)} in it.");
                var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { probe };
                var builds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var mod in mods)
                {
                    foreach (var op in mod.Manifest.Install)
                    {
                        switch (op)
                        {
                            case BuildOp b: builds.Add(b.With); break;
                            case PatchOp { File.Root: "game" } p: wanted.Add(p.File.Rel); break;
                            case DeltaOp { File.Root: "game" } d: wanted.Add(d.File.Rel); break;
                            case RemoveOp { File.Root: "game" } r: wanted.Add(r.File.Rel); break;
                            case IniOp { File.Root: "game" } i: wanted.Add(i.File.Rel); break;
                            case LinesOp { File.Root: "game" } l: wanted.Add(l.File.Rel); break;
                            case ArchiveOp { File.Root: "game" } a: wanted.Add(a.File.Rel); break;
                            case DeriveOp { File.Root: "game" } d:
                                wanted.Add(d.File.Rel);
                                if (d.From.Root == "game") wanted.Add(d.From.Rel);
                                break;
                            case LaunchOp l:
                                foreach (var started in new[] { l.Through, l.Program }.OfType<TargetPath>()) wanted.Add(started.Rel);
                                break;
                            case CopyOp { To.Root: "game" } c:
                                foreach (var (_, relative) in mod.Expand(c.From)) wanted.Add(relative.Length == 0 ? c.To.Rel : c.To.Combine(relative).Rel);
                                break;
                        }
                    }
                }
                // what a plugin builds: it says itself, looking at the real game, which of the game's files it reads and writes
                foreach (var with in builds)
                {
                    var (pluginId, name) = (with[..with.IndexOf('/')], with[(with.IndexOf('/') + 1)..]);
                    if (manager.PluginsFor(game.Game.Key).FirstOrDefault(p => p.Id == pluginId) is not { } plugin || PluginCode.Builder(plugin, name) is not { } found)
                    {
                        Console.WriteLine($"These mods need the plugin '{pluginId}' to be put in: name its .gdiplugin file here with the mods.");
                        continue;
                    }
                    var files = mods.SelectMany(m => m.Manifest.Install.OfType<BuildOp>().Where(o => o.With == with).SelectMany(o => m.Expand(o.From).Select(f =>
                        new Gdimm.Plugins.GivenFile(o.As.Length > 0 && f.Relative.Length > 0 ? o.As + "/" + f.Relative : f.Relative.Length > 0 ? f.Relative : o.As, f.File.Size, f.File.Sha256, () => m.OpenApart(f.File.Path)))))
                        .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
                    var job = new Gdimm.Plugins.BuildJob(new Gdimm.Plugins.GameFacts(game.Game.Name, from, OperatingSystem.IsWindows() ? "windows" : "proton", null, null), files, rel =>
                    {
                        wanted.Add(rel = PathRules.Normalize(rel, rel));      // copied from the real game below: it may not lead out of it
                        var real = GameContext.ResolveIn(from, rel);
                        return File.Exists(real) ? File.OpenRead(real) : null;
                    });
                    try
                    {
                        // an answer that breaks a rule is said below, when the manager plans
                        if (found.Builder.Plan(name, job) is { Reads: not null, Writes: not null } planned)
                            wanted.UnionWith(planned.Reads.Concat(planned.Writes).Select(f => PathRules.Normalize(f, f)));
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"The plugin {plugin.Name} says about {from}: {e.Message}");
                    }
                }
                var copied = 0;
                foreach (var rel in wanted)
                {
                    var real = GameContext.ResolveIn(from, rel);
                    if (!File.Exists(real)) continue;
                    var to = Path.Combine(gameDir, Path.GetRelativePath(from, real));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(real, to, overwrite: true);
                    copied++;
                }
                Console.WriteLine($"Copied {copied} of the game's own files from {from} (the ones these mods work on).");
            }
            manager.SetChosenDir(game.Game, gameDir);
            game = manager.Game(game.Game.Key);
            var ctx = game.Context!;
            (ready, modsToo) = (true, mods.Count > 0);
            // what is tried below with the settings that were asked for
            var changed = set.Select(text => Trial.Set(manager, game.Game.Key, mods, text)).ToHashSet();
            var trying = mods.Select(m => m.Label).Concat(manager.Plugins().Select(p => "the plugin " + p.Label));
            Console.WriteLine($"\nTrying {string.Join(", ", trying)} in a pretend {game.Game.Name}, as {ctx.Platform switch { "proton" => "the Windows game on Linux", "linux" => "the Linux version", _ => "on Windows" }}.");
            if (from is null && mods.Any(m => m.Manifest.Install.Any(op => op is PatchOp or DeltaOp or ArchiveOp { Create: false } or LinesOp { Create: false } or CopyOp { Expect.Count: > 0 } or RemoveOp { Expect.Count: > 0 } or DeriveOp or BuildOp)))
                Console.WriteLine("These mods work on files of the game. A pretend game doesn't have them: name a real game folder with --from to copy them from.");

            bool PluginsWork()
            {
                var all = true;
                foreach (var plugin in manager.Plugins())
                {
                    Console.WriteLine();
                    var (pages, problem) = Trial.Pages(manager, plugin, ctx, text => Console.WriteLine($"  {plugin.Name} says: {text}"));
                    if (problem is not null) Console.WriteLine("PROBLEM: " + problem);
                    else Console.WriteLine($"The plugin {plugin.Name} was loaded and asked {(pages.Count == 0 ? "for its pages: it has none." : $"what is on its page{(pages.Count == 1 ? "" : "s")}: {string.Join(", ", pages)}. That works.")}");
                    all &= problem is null;
                }
                if (manager.Plugins().Count > 0) Console.WriteLine("Not tried: what the buttons and inputs on a plugin's pages do, and how the pages look. " +
                    (keep ? "How to see them is said below." : "To see them, run this again with --keep."));
                return all;
            }

            if (mods.Count == 0)
            {
                var work = PluginsWork();
                Console.WriteLine("No mod was given, so nothing was put into the pretend game" + (manager.Plugins().Any(p => PluginCode.Load(p) is Gdimm.Plugins.IFileMaker or Gdimm.Plugins.IFileBuilder)
                    ? ", and what the plugin makes for mods wasn't tried: name a mod that uses it, too." : "."));
                if (work) Console.WriteLine("\nOK, as far as it was tried.");
                return work ? 0 : 3;
            }

            Dictionary<string, string> Snapshot() =>
                Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(f => own.Concat(["game", "pfx"]).Contains(Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)[0]) && !f.EndsWith(".gdimm-backup"))
                    .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => Hashing.Sha256File(f) + " " + AtomicFile.ModeOf(f));
            var before = Snapshot();

            manager.SetEnabledIds(game.Game.Key, mods.Select(m => m.Manifest.Id));
            var plan = manager.Plan(game);
            foreach (var warning in plan.Warnings) Console.WriteLine("warning: " + warning.Message);
            if (!plan.CanApply)
            {
                Console.Error.Write(PlanReport.Problems(plan));
                return 2;
            }
            Console.WriteLine(plan.Changes.Count > 0 ? "\nApply:" : "\nApply changes nothing:");
            foreach (var change in plan.Changes) Console.WriteLine("  " + change);
            foreach (var nothing in Trial.NothingChanged(plan, [.. mods.Select(m => EnabledMod.Of(m, manager.SettingsOf(game.Game.Key, m.Manifest.Id)))])) Console.WriteLine("  " + nothing);
            if (plan.Launch is { Problems.Count: 0 } launch) Console.WriteLine("  " + launch.Words.Replace('’', '\''));
            manager.Apply(plan);
            var applied = manager.State(ctx).Applied;
            foreach (var line in Fingerprints(applied)) Console.WriteLine(line);
            foreach (var mod in mods.Where(m => m.Manifest.Settings.Count > 0))
            {
                var chosen = EnabledMod.Of(mod, manager.SettingsOf(game.Game.Key, mod.Manifest.Id)).Settings;
                var mine = mod.Manifest.Settings.Where(s => changed.Contains((mod.Manifest.Id, s.Id))).ToList();
                var rest = mod.Manifest.Settings.Except(mine).Select(s => s.Id).ToList();
                Console.WriteLine($"{mod.Manifest.Name} has settings." + (mine.Count > 0 ? $" Tried with {string.Join(", ", mine.Select(s => $"{s.Id}={chosen[s.Id]}"))}." : "")
                    + (rest.Count > 0 ? $" Tried at {(rest.Count == 1 ? "its default" : "their defaults")}: {string.Join(", ", rest)} (--set ID=VALUE tries another value)." : ""));
            }
            var skipped = mods.SelectMany(m => m.Manifest.Install).Count(op => op.When?.Platforms is { Count: > 0 } only && !only.Contains(ctx.Platform));
            if (skipped > 0) Console.WriteLine($"{skipped} step{(skipped == 1 ? " is" : "s are")} for another system and {(skipped == 1 ? "was" : "were")} not tried here.");

            var again = manager.Plan(manager.Game(game.Game.Key));
            if (!again.NothingToDo) Console.WriteLine("PROBLEM: right after Apply there is still something to apply: " + string.Join(", ", again.Changes));

            var pluginsWork = PluginsWork();

            void Switch(IEnumerable<string> ids)
            {
                manager.SetEnabledIds(game.Game.Key, ids);
                manager.Apply(manager.Plan(manager.Game(game.Game.Key)));
            }
            // a plugin has to build the same files from the same job, every time: all is taken out, built once more and compared
            var varies = false;
            if (mods.Any(m => m.Manifest.Install.Any(op => op is BuildOp)))
            {
                Dictionary<string, string> InGame() => Snapshot().Where(f => !f.Key.StartsWith("game/.gdimm/", StringComparison.Ordinal)).ToDictionary();
                var first = InGame();
                Switch([]);
                Switch(mods.Select(m => m.Manifest.Id));
                var second = InGame();
                foreach (var file in first.Keys.Union(second.Keys).Where(k => first.GetValueOrDefault(k) != second.GetValueOrDefault(k)).OrderBy(k => k))
                {
                    varies = true;
                    Console.WriteLine($"PROBLEM: built twice from the same files, {file} came out different. A plugin's Build must always give the same: no dates, no random numbers.");
                }
            }

            Switch([]);
            var after = Snapshot();
            var differences = before.Keys.Union(after.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).OrderBy(k => k).ToList();
            if (differences.Count == 0 && again.NothingToDo && !varies)
            {
                Console.WriteLine(plan.Changes.Count > 0 ? "\nAll off: the pretend game, its prefix and the player's pretend folders are exactly as they were." + (pluginsWork ? " OK." : "")
                    : "\nNothing was put into the game, so taking it out again wasn't tried either.");
                return pluginsWork ? 0 : 3;
            }
            foreach (var difference in differences) Console.WriteLine($"PROBLEM: after All off, {difference} is {(before.ContainsKey(difference) ? after.ContainsKey(difference) ? before[difference][..64] == after[difference][..64] ? "the same, with other permissions" : "changed" : "gone" : "left behind")}.");
            return 3;
        }
        finally
        {
            foreach (var (name, value) in asBefore) Environment.SetEnvironmentVariable(name, value);
            if (keep && ready) Console.WriteLine(HowToSee(root, pretend, modsToo));      // before that there is nothing to see in it
            else Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>After "try --keep": the manager's window on the pretend game, and on nothing else.</summary>
    static string HowToSee(string root, List<(string Name, string Value)> pretend, bool mods)
    {
        var windows = OperatingSystem.IsWindows();
        // the window isn't in the mod kit: it is the players' own download
        var beside = Path.Combine(AppContext.BaseDirectory, windows ? "GDIMM.exe" : "GDIMM");
        var program = File.Exists(beside) ? beside : windows ? @"C:\path\to\GDIMM.exe" : "/path/to/GDIMM";
        string Quoted(string text) => windows ? $"'{text.Replace("'", "''")}'" : $"'{text.Replace("'", "'\\''")}'";
        if (windows) pretend = [.. pretend.Where(v => v.Name != "GDIMM_PREFIX")];
        var start = windows
            ? string.Concat(pretend.Select(v => $"  $env:{v.Name} = {Quoted(v.Value)}\n")) + $"  & {Quoted(program)}"
            : string.Concat(pretend.Select(v => $"  {v.Name}={Quoted(v.Value)} \\\n")) + $"  {Quoted(program)}";
        return $"""

            Kept: {root}
            To see it in the manager's window{(windows ? ", in a PowerShell window of its own (what is set there stays set in it)" : "")}:

            {start}

            {(File.Exists(beside) ? "" : "GDIMM is the program that players use, a download of its own: write where yours is.\n")}{(mods ? "The mods are in its list, switched off.\n" : "")}Your own list of mods and your Steam games are not used: GDIMM_HOME is where the manager then keeps its list, its
            settings and the plugins' data, and GDIMM_STEAM_ROOTS the only place where it looks for Steam, which isn't there.
            {(windows
                ? $"GDIMM_PRETEND_FOLDERS has the folders that stand for your own: {string.Join(", ", Pretend.Roots(windows: true).Select(r => $"{{{r}}} is {r}"))}."
                : "GDIMM_PREFIX is the Wine prefix; a Windows game's {documents} and the others are in there. GDIMM_PRETEND_FOLDERS has the folders\nthat stand for your own, config for {config} and data for {data}, and the XDG ones say the same to plugins.")}
            A plugin is a program, and can still reach everything.
            When you are done, delete it: {(windows ? "Remove-Item -Recurse -Force " : "rm -r ")}{Quoted(root)}
            """;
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
