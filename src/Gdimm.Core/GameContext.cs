using System.Diagnostics;

namespace Gdimm.Core;

/// <summary>One game on this PC: where it is, which kind of build it is, and where its other folders are.</summary>
public sealed class GameContext
{
    public GameRef Game { get; }
    public string GameDir { get; }
    /// <summary>"windows", "proton" (the Windows game on Linux) or "linux" (the game's own Linux version).</summary>
    public string Platform { get; }
    public string? PrefixDir { get; }
    public string? BuildId { get; }
    /// <summary>When Steam last finished updating the game; null for a game that isn't Steam's, or when Steam doesn't say.</summary>
    public DateTime? UpdatedAt { get; init; }
    public string StateDir => Path.Combine(GameDir, ".gdimm");

    public GameContext(GameRef game, string gameDir, string platform, string? prefixDir, string? buildId)
    {
        Game = game;
        GameDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
        Platform = platform;
        PrefixDir = prefixDir;
        BuildId = buildId;
    }

    /// <summary>Folders that a root stands for here whatever the PC says now: where they were when the mods went in.</summary>
    IReadOnlyDictionary<string, string> _placed = new Dictionary<string, string>();

    /// <summary>The same game with some of its roots somewhere else.</summary>
    internal GameContext With(IReadOnlyDictionary<string, string> placed) => new(Game, GameDir, Platform, PrefixDir, BuildId) { UpdatedAt = UpdatedAt, _placed = placed };

    /// <summary>The probe file found in the folder (in the spelling it has there), or null when this isn't the game.</summary>
    public static string? MatchProbe(GameRef game, string dir)
    {
        foreach (var probe in game.Probe)
        {
            var path = ResolveIn(dir, probe);
            if (File.Exists(path)) return probe;
        }
        return null;
    }

    /// <summary>Finds the game: the folder the player chose, else Steam.</summary>
    public static GameContext? Locate(GameRef game, string? chosenDir, out string whyNot) => Locate(game, chosenDir, null, out whyNot);

    /// <summary>
    /// The Wine prefix a game folder is inside of, for games installed into their own prefix (pfx/drive_c/Game):
    /// the folder that has drive_c and user.reg in it.
    /// </summary>
    public static string? PrefixAround(string gameDir)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(gameDir)); dir?.Parent is not null; dir = dir.Parent)
            if (dir.Name.Equals("drive_c", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(dir.Parent.FullName, "user.reg")))
                return dir.Parent.FullName;
        return null;
    }

    public static GameContext? Locate(GameRef game, string? chosenDir, string? chosenPrefix, out string whyNot)
    {
        whyNot = "";
        string? dir = null;
        string? buildId = null;
        if (!string.IsNullOrEmpty(chosenDir))
        {
            if (!Directory.Exists(chosenDir)) { whyNot = $"The folder chosen for {game.Name} is gone: {chosenDir}"; return null; }
            dir = chosenDir;
        }
        DateTime? updatedAt = null;
        if (game.SteamAppId is { } appId)
        {
            var steam = Steam.Games().FirstOrDefault(g => g.AppId == appId);
            if (steam is not null)
            {
                dir ??= steam.Dir;
                if (SamePath(dir, steam.Dir)) (buildId, updatedAt) = (steam.BuildId, steam.UpdatedAt);
            }
        }
        if (dir is null)
        {
            var libraries = Steam.Libraries().Count;
            var pretend = Pretend.Steam is null ? "" : " Only the pretend Steam library was searched (GDIMM_STEAM_ROOTS is set).";
            whyNot = game.SteamAppId is null
                ? $"{game.Name} isn't a Steam game, so the manager can't find it by itself: select the folder it is installed in."
                : libraries == 0
                    ? $"Steam was not found on this PC, so {game.Name} wasn't either. Select the game's folder.{pretend}"
                    : $"{game.Name} is not installed in {(libraries == 1 ? "Steam's library" : $"any of Steam's {libraries} libraries")}. Install it, or select its folder.{pretend}";
            return null;
        }
        var probe = MatchProbe(game, dir);
        if (probe is null)
        {
            whyNot = $"{dir} doesn't look like {game.Name}: there is no {string.Join(" or ", game.Probe)} in it.";
            return null;
        }
        string platform;
        string? prefix = null;
        if (OperatingSystem.IsWindows()) platform = "windows";
        else
        {
            var windowsBuild = probe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || probe.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || HoldsOnlyWindowsPrograms(dir);
            platform = windowsBuild ? "proton" : "linux";
            if (windowsBuild)
            {
                // the one named by hand, else Steam's for this game, else the one the game is installed inside of
                prefix = Environment.GetEnvironmentVariable("GDIMM_PREFIX");
                if (string.IsNullOrEmpty(prefix)) prefix = chosenPrefix;
                if (string.IsNullOrEmpty(prefix) && buildId is not null) prefix = Steam.ProtonPrefix(game.SteamAppId!.Value, dir);
                if (string.IsNullOrEmpty(prefix)) prefix = PrefixAround(dir);
                if (string.IsNullOrEmpty(prefix)) prefix = game.SteamAppId is { } id ? Steam.ProtonPrefix(id, dir) : null;
            }
        }
        return new GameContext(game, dir, platform, prefix, buildId) { UpdatedAt = updatedAt };
    }

    /// <summary>
    /// On Linux: whether a game's folder is a Windows game's, when the file its mods know it by doesn't say (a data file,
    /// not an .exe). It is one when programs for Windows lie in it and none for Linux. A game made for Linux that brings
    /// an .exe (the ones written in .NET do) also has its Linux program beside it, and counts as what it is.
    /// </summary>
    static bool HoldsOnlyWindowsPrograms(string dir)
    {
        try
        {
            var windows = false;
            Span<byte> head = stackalloc byte[4];
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles().Take(2000))
            {
                var kind = file.Extension.ToLowerInvariant();
                if (kind == ".exe") windows = true;
                else if (kind is "" or ".x86_64" or ".x86" or ".bin" or ".sh" or ".so" or ".appimage")
                {
                    if (kind is ".sh" or ".appimage") return false;
                    using var stream = file.OpenRead();
                    if (stream.Read(head) == 4 && head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F') return false;
                }
            }
            return windows;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The folder a {root} stands for on this PC, or null with the reason when this game has no such folder here.</summary>
    public string? RootDir(string root, out string whyNot)
    {
        whyNot = "";
        if (root == "game") return GameDir;
        if (_placed.TryGetValue(root, out var placed)) return placed;
        switch (Platform)
        {
            case "windows":
                if (Pretend.Roots(windows: true).Contains(root) && Pretend.Folder(root) is { } instead) return instead;
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                switch (root)
                {
                    case "documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    case "appdata": return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    case "localappdata": return local;
                    case "locallow": return Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow");
                }
                break;
            case "proton":
                if (root is "documents" or "appdata" or "localappdata" or "locallow")
                {
                    if (PrefixDir is null)
                    {
                        whyNot = Game.SteamAppId is null
                            ? $"GDIMM doesn't know which Wine or Proton prefix {Game.Name} runs in. Choose it (the folder with drive_c and user.reg)."
                            : $"{Game.Name} has no Proton folder yet. Start the game once from Steam, close it, then try again.";
                        return null;
                    }
                    var user = WineUserDir(PrefixDir);
                    return root switch
                    {
                        "documents" => FirstExisting(Path.Combine(user, "Documents"), Path.Combine(user, "My Documents")),
                        "appdata" => FirstExisting(Path.Combine(user, "AppData", "Roaming"), Path.Combine(user, "Application Data")),
                        "localappdata" => FirstExisting(Path.Combine(user, "AppData", "Local"), Path.Combine(user, "Local Settings", "Application Data")),
                        _ => Path.Combine(user, "AppData", "LocalLow"),
                    };
                }
                break;
            default:
                if (Pretend.Roots(windows: false).Contains(root) && Pretend.Folder(root) is { } other) return other;
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                switch (root)
                {
                    case "config": return Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".config");
                    case "data": return Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
                }
                break;
        }
        whyNot = $"{{{root}}} doesn't exist for {(Platform == "linux" ? "the Linux version of a game" : "a Windows game")}; the mod needs a \"when\" for this step.";
        return null;
    }

    /// <summary>Proton's user is always "steamuser"; plain Wine uses the Linux user's name.</summary>
    static string WineUserDir(string prefix)
    {
        var users = Path.Combine(prefix, "drive_c", "users");
        var steamUser = Path.Combine(users, "steamuser");
        if (Directory.Exists(steamUser) || !Directory.Exists(users)) return steamUser;
        var own = Path.Combine(users, Environment.UserName);
        if (Directory.Exists(own)) return own;
        return Directory.EnumerateDirectories(users).FirstOrDefault(d => !Path.GetFileName(d).Equals("Public", StringComparison.OrdinalIgnoreCase)) ?? steamUser;
    }

    static string FirstExisting(params string[] paths) => paths.FirstOrDefault(Directory.Exists) ?? paths[0];

    /// <summary>
    /// The path below dir in the spelling that exists there. Windows games don't tell "Mods" from "mods"; Linux does,
    /// and a second folder with other capitals would never be seen by the game.
    /// </summary>
    /// <param name="newFolders">
    /// The folders that don't exist yet, as they will be made: the first path through one says how it is spelled, and
    /// every later one with the same list follows it. So one plan never makes both "Mods" and "mods".
    /// </param>
    public static string ResolveIn(string dir, string relative, Dictionary<string, string>? newFolders = null)
    {
        var path = dir;
        var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var exact = Path.Combine(path, part);
            if (!OperatingSystem.IsWindows() && !File.Exists(exact) && !Directory.Exists(exact) && Directory.Exists(path))
            {
                string? match = null;
                try
                {
                    match = Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName).FirstOrDefault(n => string.Equals(n, part, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (match is not null) exact = Path.Combine(path, match);
            }
            if (newFolders is not null && i < parts.Length - 1 && !OperatingSystem.IsWindows() && !Directory.Exists(exact) &&
                !newFolders.TryAdd(Path.Combine(path, part.ToLowerInvariant()), exact)) exact = newFolders[Path.Combine(path, part.ToLowerInvariant())];
            path = exact;
        }
        return path;
    }

    public string Resolve(TargetPath target, Dictionary<string, string>? newFolders = null)
    {
        var root = RootDir(target.Root, out var whyNot) ?? throw new GdimmException(whyNot);
        var path = ResolveIn(root, target.Rel, newFolders);
        // a link inside the game folder could still lead elsewhere
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new GdimmException($"{target} would end up outside its folder");
        return full;
    }

    /// <summary>The names of running programs that belong to this game, so files aren't changed under it.</summary>
    public IReadOnlyList<string> RunningProcesses()
    {
        var found = new List<string>();
        var exeNames = Game.Probe.Where(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Select(p => p.Split('/')[^1]).ToList();
        if (OperatingSystem.IsWindows())
        {
            var there = Folders.Real(GameDir);      // a library can be a link to another drive, and Windows names the program where it really is
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.Id == Environment.ProcessId) continue;
                    var file = process.MainModule?.FileName;
                    // a copy of this manager that lies in the game's folder isn't the game
                    if (file is null || IsManager(file)) continue;
                    if (new[] { GameDir, there }.Any(d => file.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) found.Add(Path.GetFileName(file));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                finally { process.Dispose(); }
            }
            return [.. found.Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        if (!Directory.Exists("/proc")) return found;
        var self = Environment.ProcessId.ToString();
        var windowsStyle = GameDir.Replace('/', '\\');
        var real = Folders.Real(GameDir);      // as the system names it, whatever links lead there
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            var pid = Path.GetFileName(dir);
            if (pid == self || !pid.All(char.IsAsciiDigit)) continue;
            try
            {
                var program = ProgramOf(dir);
                if (program is not null && program.StartsWith(real + "/", StringComparison.Ordinal))
                {
                    // the game's own Linux program, however it was started. A copy of this manager that lies in the game's folder isn't the game
                    if (!IsManager(program)) found.Add(Path.GetFileName(program));
                    continue;
                }
                var argv = File.ReadAllText(Path.Combine(dir, "cmdline")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (argv.Length == 0) continue;
                // the game's own Linux program, or a Windows program that Wine runs: its path as Linux or as Wine spells it
                bool Inside(string argument) =>
                    argument.StartsWith(GameDir + "/", StringComparison.Ordinal) || argument.Contains(windowsStyle + "\\", StringComparison.OrdinalIgnoreCase);
                var hit = Inside(argv[0]) ? argv[0] : argv.FirstOrDefault(a => a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Inside(a));
                if (hit is null)
                {
                    // Wine with another drive letter for the library: the exe's name, with the game's folder somewhere on the line. That alone
                    // is also true of ANOTHER copy of the game in a folder of the same name (C:\BFME2 in another prefix), which then kept
                    // this one from being changed: so the program file that the process really has open decides
                    var name = argv[0].Replace('\\', '/').Split('/')[^1];
                    if (exeNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
                        string.Join(' ', argv).Contains(Path.GetFileName(GameDir), StringComparison.OrdinalIgnoreCase)) hit = WindowsProgram(dir, argv[0], real);
                }
                if (hit is null && program is not null && IsWine(program)) hit = WindowsProgram(dir, argv[0], real);
                if (hit is not null) found.Add(hit.Replace('\\', '/').Split('/')[^1]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return [.. found.Distinct()];
    }

    /// <summary>The file a process runs, as Linux knows it; null for one that isn't this user's. A file that was replaced since is named all the same.</summary>
    static string? ProgramOf(string process)
    {
        try
        {
            const string gone = " (deleted)";
            return new FileInfo(Path.Combine(process, "exe")).LinkTarget is not { } file ? null : file.EndsWith(gone, StringComparison.Ordinal) ? file[..^gone.Length] : file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The window or the command line of this manager, by its file's name.</summary>
    internal static bool IsManager(string program)
    {
        var name = program[(program.LastIndexOfAny(['/', '\\']) + 1)..];
        return OperatingSystem.IsWindows() ? name.Equals("GDIMM.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("gdimm-cli.exe", StringComparison.OrdinalIgnoreCase) : name is "GDIMM" or "gdimm-cli";
    }

    static bool IsWine(string program) => Path.GetFileName(program) is var name && (name.StartsWith("wine", StringComparison.Ordinal) || name.Contains("preloader", StringComparison.Ordinal));

    /// <summary>
    /// The Windows program that a process of Wine's runs, when it lies in the folder. The command line may have a drive letter of
    /// the prefix's own, or no folder at all. But Wine maps the beginning of every program file, and Linux tells which file that is.
    /// It has to have the name the command line begins with: a launcher also maps programs, to show their icons.
    /// </summary>
    static string? WindowsProgram(string process, string command, string folder)
    {
        var name = command.Replace('\\', '/').Split('/')[^1];
        foreach (var line in File.ReadLines(Path.Combine(process, "maps")))
            if (line.IndexOf('/') is > 0 and var at && line[at..] is var file && file.StartsWith(folder + "/", StringComparison.Ordinal) && Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase) &&
                file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !file.Contains("/drive_c/windows/", StringComparison.OrdinalIgnoreCase)) return name;      // a prefix in the game's folder has Wine's own programs
        return null;
    }
}
