using System.Runtime.InteropServices;

namespace Gdimm.Core;

/// <summary>
/// The places where no mod may put, change or remove a file. A mod is data: what it brings runs when the game runs and not
/// otherwise. So it has no business where the system starts things by itself, in other programs, or in this manager's own folders.
///
/// A path is compared as it really is: with every link followed, without Windows' short names (STARTU~1), and with capitals
/// counting as small letters everywhere, which only ever refuses more. The list can't be complete, because any program may have a
/// folder from which it loads things. That is what the second rule is for: outside {game} a mod can't put a program at all (Program).
/// </summary>
public sealed class OffLimits
{
    /// <param name="NotGames">a game, or its Wine prefix, can itself be in there: then what is inside that is its own</param>
    sealed record Place(string Root, string Below, string Why, bool NotGames = false);

    const string AtStart = "the system starts what is in there by itself, without the game";
    const string Menu = "the system keeps its menu and the programs it starts there";
    const string Shell = "a shell runs what is in there whenever one is opened";
    const string Desktop = "the desktop runs what is in there, without the game";
    const string Manager = "it is this manager's own folder";
    const string Other = "another program runs what is in there";

    /// <summary>What is off limits below the folders that a mod can name. This is also what the maker of a mod is told, whatever system they are on.</summary>
    static readonly Place[] Listed =
    [
        // ---- Windows, and the same folders in a Wine prefix
        new("appdata", "Microsoft/Windows", Menu),                       // Start Menu/Programs/Startup runs at login; the rest of it is Windows' own
        new("localappdata", "Microsoft/Windows", Menu),
        new("localappdata", "Microsoft/WindowsApps", Other),             // on the PATH: a program there is found by its bare name
        new("localappdata", "Programs", Other),                          // programs installed for one user
        new("localappdata", "Temp", "programs unpack there what they run, this manager too", NotGames: true),      // Temp/.net/GDIMM has the manager's own libraries
        new("documents", "WindowsPowerShell", Shell),                    // profile.ps1, and modules that load by themselves
        new("documents", "PowerShell", Shell),
        new("appdata", "Microsoft/Word/STARTUP", Other),                 // Office opens what is in these, macros and all
        new("appdata", "Microsoft/Excel/XLSTART", Other),
        new("appdata", "Microsoft/Templates", Other),
        new("appdata", "Microsoft/AddIns", Other),
        new("appdata", "Microsoft/Outlook", Other),
        new("appdata", "Python", Other),                                 // site-packages: a .pth file there runs with every Python
        new("appdata", "GDIMM", Manager),                                // mods, plugins, config.json, the maker's key

        // ---- Linux: the settings
        new("config", "autostart", AtStart),
        new("config", "autostart-scripts", AtStart),                     // KDE's older one
        new("config", "plasma-workspace", AtStart),                      // KDE: env and shutdown scripts
        new("config", "systemd", AtStart),                               // the user's own services and timers
        new("config", "containers", AtStart),                            // containers/systemd makes services, too
        new("config", "user-tmpfiles.d", AtStart),
        new("config", "environment.d", AtStart),                         // variables for everything that is started: LD_PRELOAD is one
        new("config", "fish", Shell),
        new("config", "zsh", Shell),
        new("config", "bash", Shell),
        new("config", "nushell", Shell),
        new("config", "elvish", Shell),
        new("config", "xonsh", Shell),
        new("config", "powershell", Shell),
        new("config", "openbox", Desktop),                               // window managers: their settings name programs to start
        new("config", "labwc", Desktop),
        new("config", "i3", Desktop),
        new("config", "sway", Desktop),
        new("config", "hypr", Desktop),
        new("config", "niri", Desktop),
        new("config", "river", Desktop),
        new("config", "awesome", Desktop),
        new("config", "bspwm", Desktop),
        new("config", "sxhkd", Desktop),
        new("config", "qtile", Desktop),
        new("config", "git", Other),                                     // git's settings can name programs to run
        new("config", "gdimm", Manager),                                 // the maker's key

        // ---- Linux: the data
        new("data", "applications", Desktop),                            // menu entries, and what opens which kind of file
        new("data", "dbus-1", AtStart),                                  // services that start when something asks for them
        new("data", "systemd", AtStart),
        new("data", "user-tmpfiles.d", AtStart),
        new("data", "kservices5", Desktop),
        new("data", "kservices6", Desktop),
        new("data", "kio", Desktop),                                     // entries of the file manager's menus
        new("data", "plasma", Desktop),                                  // parts of the desktop itself
        new("data", "kwin", Desktop),
        new("data", "gnome-shell", Desktop),
        new("data", "cinnamon", Desktop),
        new("data", "nautilus", Desktop),
        new("data", "nautilus-python", Desktop),
        new("data", "nemo", Desktop),
        new("data", "fish", Shell),
        new("data", "bash-completion", Shell),
        new("data", "flatpak", Other),
        new("data", "Steam", "it is Steam's own folder; a mod names its own game's with {game}", NotGames: true),
        new("data", "gdimm", Manager),                                   // mods, plugins, config.json
    ];

    /// <summary>What the manager has in its home. Named one by one only when a game lies in that folder, too.</summary>
    static readonly string[] InHome = ["mods", "plugins", "plugin-data", "downloads", "set-aside", "config.json", "config.json.lock", "config.json.unreadable", "record.key", "record.key.lock", "errors.log"];

    /// <summary>Where things are on this PC. The tests put their own in.</summary>
    internal sealed record Pc
    {
        /// <summary>The player's home folder.</summary>
        public required string Home { get; init; }
        /// <summary>The real folders behind the roots, besides those a game's own context names: a pretend setup names others, and the real ones stay off limits.</summary>
        public IReadOnlyList<(string Root, string Dir)> Roots { get; init; } = [];
        /// <summary>Folders of the system's that are off limits whole.</summary>
        public IReadOnlyList<(string Dir, string Why)> Whole { get; init; } = [];
        /// <summary>The folders the running manager is in.</summary>
        public IReadOnlyList<string> Program { get; init; } = [];

        public static Pc Here()
        {
            static string Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            var home = Special(Environment.SpecialFolder.UserProfile);
            var roots = new List<(string Root, string Dir)>();
            var whole = new List<(string Dir, string Why)>();
            if (OperatingSystem.IsWindows())
            {
                roots.AddRange([("documents", Special(Environment.SpecialFolder.MyDocuments)), ("appdata", Special(Environment.SpecialFolder.ApplicationData)), ("localappdata", Special(Environment.SpecialFolder.LocalApplicationData))]);
                // the registry can have them somewhere else than in {appdata}; the "common" ones are for all users
                foreach (var menu in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup }) whole.Add((Special(menu), Menu));
                whole.Add((Special(Environment.SpecialFolder.Windows), "it is Windows' own folder"));
            }
            else
            {
                // with XDG_… set for this program alone, the desktop still uses the ordinary ones
                roots.AddRange([("config", Path.Combine(home, ".config")), ("data", Path.Combine(home, ".local", "share"))]);
                if (Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config) roots.Add(("config", config));
                if (Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data) roots.Add(("data", data));
                whole.AddRange([("/etc", AtStart), ("/var/spool", AtStart), (Path.Combine(home, "bin"), Other)]);      // /etc/xdg/autostart and much more; cron; a folder on the PATH
            }
            return new Pc
            {
                Home = home, Roots = [.. roots.Where(r => r.Dir.Length > 0)], Whole = [.. whole.Where(w => w.Dir.Length > 0)],
                Program = [.. new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) }.OfType<string>().Where(p => p.Length > 0).Distinct()],
            };
        }
    }

    readonly List<(string Dir, string Why, bool NotGames)> _places = [];
    readonly List<string> _own = [];          // the game's folder and its prefix
    readonly List<string> _settings = [];     // the folders that {config} and {data} stand for
    readonly string _home, _game;
    readonly string? _prefix, _driveC;
    readonly bool _native;

    /// <param name="home">the manager's home (Manager.Home); null when there is none to keep mods out of</param>
    public OffLimits(GameContext ctx, string? home) : this(ctx, home, Pc.Here()) { }

    internal OffLimits(GameContext ctx, string? home, Pc pc)
    {
        _home = Real(pc.Home);
        _game = Real(ctx.GameDir);
        _prefix = ctx.PrefixDir is null ? null : Real(ctx.PrefixDir);
        _driveC = ctx.PrefixDir is null ? null : Real(Path.Combine(ctx.PrefixDir, "drive_c"));
        _native = ctx.Platform == "linux";
        _own.Add(_game);
        if (_driveC is not null) _own.Add(_driveC);

        var named = new[] { "documents", "appdata", "localappdata", "locallow", "config", "data" }.Select(r => (Root: r, Dir: ctx.RootDir(r, out _)!)).Where(r => r.Dir is not null).ToList();
        foreach (var (root, dir) in named.Concat(pc.Roots).Concat(InPrefix(ctx.PrefixDir)).Distinct())
        {
            if (root is "config" or "data") _settings.Add(Real(dir));
            foreach (var place in Listed.Where(p => p.Root == root))
            {
                // a pretend setup lies in the real Temp on Windows; only the manager's own part of that is off limits then
                var below = place.Below == "Temp" && Pretend.Steam is not null && !named.Contains((root, dir)) ? "Temp/.net" : place.Below;
                _places.Add((Real(Path.Combine(dir, below.Replace('/', Path.DirectorySeparatorChar))), place.Why, place.NotGames));
            }
        }
        foreach (var (dir, why) in pc.Whole) _places.Add((Real(dir), why, false));
        if (_driveC is not null)
            foreach (var dir in new[] { "windows", "ProgramData/Microsoft/Windows" }) _places.Add((Real(Path.Combine(_driveC, dir)), Menu, false));

        // a manager that was put into a game's folder, or above it, can't have all of that for itself: then only what is its own is off limits
        bool HasGames(string dir) => named.Select(n => Real(n.Dir)).Append(_game).Any(d => Inside(d, dir));
        if (home is not null)
        {
            var at = Real(home);
            if (!HasGames(at)) _places.Add((at, Manager, false));
            else foreach (var name in InHome) _places.Add((Real(Path.Combine(at, name)), Manager, false));
        }
        foreach (var dir in pc.Program.Select(Real))
        {
            if (!HasGames(dir)) _places.Add((dir, "this manager runs from there", false));
            else
            {
                foreach (var name in new[] { "GDIMM", "gdimm-cli" })
                    foreach (var ending in new[] { "", ".exe", ".gdimm-old", ".exe.gdimm-old" }) _places.Add((Path.Combine(dir, name + ending), "it is this manager itself", false));
                foreach (var name in new[] { "gdimm-data", ".gdimm-update" }) _places.Add((Path.Combine(dir, name), Manager, false));
            }
        }
        _places.Add((Real(MakerKey.DefaultFile), "it is a maker's own key", false));
    }

    /// <summary>The Windows folders of every user there is in a prefix. Wine has used the older names, too.</summary>
    static IEnumerable<(string Root, string Dir)> InPrefix(string? prefix)
    {
        if (prefix is null) yield break;
        string[] users = [];
        try { users = Directory.GetDirectories(Path.Combine(prefix, "drive_c", "users")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var user in users)
            foreach (var (root, below) in new[]
                     {
                         ("documents", "Documents"), ("documents", "My Documents"), ("appdata", "AppData/Roaming"), ("appdata", "Application Data"),
                         ("localappdata", "AppData/Local"), ("localappdata", "Local Settings/Application Data"),
                     })
                yield return (root, Path.Combine(user, below.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>Why a mod may not touch a file, as the end of a sentence; null when it may.</summary>
    public string? Why(string path)
    {
        try
        {
            // a link under the file's own name leads to one place and is itself in another: what is written takes the link's place
            return WhyReal(Real(path)) ?? (LinkTarget(path) is null || Path.GetDirectoryName(Path.GetFullPath(path)) is not { } dir ? null : WhyReal(Path.Combine(Real(dir), Path.GetFileName(path))));
        }
        catch (GdimmException e) { return e.Message; }
    }

    string? WhyReal(string real)
    {
        var own = _own.Any(dir => Inside(real, dir));
        foreach (var (dir, why, notGames) in _places)
            if (Inside(real, dir) && !(notGames && _own.Any(mine => Inside(real, mine) && Inside(mine, dir)))) return why;
        var parts = real.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        // by its name also when a link, or a short name, led there: any game's records, and any user's menu on any drive
        if (parts.Contains(".gdimm", StringComparer.OrdinalIgnoreCase)) return "the manager keeps its records of a game there";
        for (var i = 0; i + 2 < parts.Length; i++)
            if (Same(parts[i], "Microsoft") && Same(parts[i + 1], "Windows") && Same(parts[i + 2], "Start Menu")) return Menu;
        if (_prefix is not null && Inside(real, _prefix) && !own) return "Wine keeps its own files there";      // user.reg and system.reg can name programs to start
        if (own || !Inside(real, _home)) return null;
        // in the home folder itself: .bashrc, .profile, .zshrc, .xprofile, .ssh, .local/bin and whatever else programs keep there.
        // (Wine's "My Documents" can be the home folder, so a mod can name these without any link)
        if (_settings.Any(dir => !Inside(_home, dir) && Inside(real, dir, exact: !OperatingSystem.IsWindows()))) return null;
        if (Path.GetRelativePath(_home, real).StartsWith('.')) return "shells and other programs keep there what they run";
        return _native ? "it is in your home folder, outside the folders for settings and data" : null;
    }

    /// <summary>The same for a path as a mod spells it, for whoever makes the mod: it is so on every PC.</summary>
    public static string? Why(TargetPath path) =>
        Listed.FirstOrDefault(p => p.Root == path.Root && (Same(path.Rel, p.Below) || path.Rel.StartsWith(p.Below + "/", StringComparison.OrdinalIgnoreCase)))?.Why;

    // ---- programs

    /// <summary>Scripts and the like, which nothing in the file itself gives away. A library or an .exe is known by its contents.</summary>
    static readonly string[] Scripts = [".bat", ".cmd", ".com", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".lnk", ".pif", ".reg", ".sh", ".desktop",
        ".scr", ".cpl", ".msi", ".msc", ".url", ".scf", ".library-ms", ".appref-ms", ".jar", ".py", ".pyw", ".pl", ".rb", ".lua", ".php", ".tcl", ".service", ".timer", ".socket", ".path", ".bash", ".zsh", ".fish", ".csh", ".ksh", ".command", ".app", ".workflow", ".applescript", ".scpt"];

    /// <summary>
    /// What a game's loader or engine may run besides those. Only for telling the player what is in a zip (Import.cs): they are ordinary data
    /// of mods in saves and settings, so unlike Scripts they are refused nowhere.
    /// </summary>
    static readonly string[] Loaded = [".pyc", ".pyo", ".rpy", ".rpyc", ".mjs", ".cjs", ".cs", ".csx", ".luac", ".wasm", ".class", ".psc", ".pex", ".nut", ".gd", ".gdc", ".as", ".sq"];

    /// <summary>How much of a file's beginning Program needs to see.</summary>
    internal const int Head = 64;

    /// <summary>
    /// What kind of program a file is, or null. Mods bring programs into {game} all the time. Outside it they have saves, settings and
    /// data, and a program there is one that something else than the game could run: a library beside another program's .exe is enough.
    /// </summary>
    internal static string? Program(string name, ReadOnlySpan<byte> head) => Native(head) ?? (head.StartsWith("#!"u8) ? "a script"
        : Scripts.Contains(Path.GetExtension(name).ToLowerInvariant()) ? $"a {Path.GetExtension(name).ToLowerInvariant()} file" : null);

    /// <summary>It is no program by itself, but a script or the like, which the game or its loader may run.</summary>
    internal static bool MayBeRun(string name, ReadOnlySpan<byte> head) =>
        Native(head) is null && (Program(name, head) is not null || Loaded.Contains(Path.GetExtension(name).ToLowerInvariant()));

    static string? Native(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("MZ"u8) && head.Length >= Head) return "a program or library for Windows";
        if (head.StartsWith("\u007fELF"u8)) return "a program or library for Linux";
        if (head.Length >= 4 && Convert.ToHexString(head[..4]) is "FEEDFACE" or "FEEDFACF" or "CEFAEDFE" or "CFFAEDFE" or "CAFEBABE") return "a program or library for macOS";
        return null;
    }

    internal static string? Program(string name, Func<Stream> open)
    {
        var head = new byte[Head];
        using var stream = open();
        return Program(name, head.AsSpan(0, stream.ReadAtLeast(head, Head, throwOnEndOfStream: false)));
    }

    // ---- paths

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    internal static bool Inside(string path, string dir, bool exact = false)
    {
        var compare = exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return path.StartsWith(dir, compare) && (path.Length == dir.Length || Path.EndsInDirectorySeparator(dir) || path[dir.Length] == Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// The path without any link in it and, on Windows, with the long names. What doesn't exist yet stays as it is spelled.
    /// (Folders.Real gives the path back as it was when a part can't be looked at; here the other parts still count.)
    /// </summary>
    internal static string Real(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (var hops = 0; hops < 64; hops++)
        {
            var at = Path.GetPathRoot(path)!;
            var parts = path[at.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string? next = null;
            for (var i = 0; i < parts.Length && next is null; i++)
            {
                var above = at;
                at = Path.Combine(at, parts[i]);
                if (LinkTarget(at) is { } target) next = Path.GetFullPath(Path.Combine([above, target, .. parts[(i + 1)..]]));
            }
            if (next is null) return LongName(path);
            path = Path.TrimEndingDirectorySeparator(next);
        }
        throw new GdimmException("links lead round in a circle there");
    }

    static string? LinkTarget(string path)
    {
        try { return new FileInfo(path).LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [DllImport("kernel32", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int WindowsLongName(string path, [Out] char[] name, int length);

    static string LongName(string path)
    {
        if (!OperatingSystem.IsWindows() || !path.Contains('~')) return path;
        for (var (there, rest) = (path, ""); there is not null; (rest, there) = (Path.Combine(Path.GetFileName(there), rest), Path.GetDirectoryName(there)!))
        {
            if (!Path.Exists(there)) continue;
            var name = new char[32768];
            var length = WindowsLongName(OneDrive.Long(there), name, name.Length);
            if (length <= 0 || length >= name.Length) return path;
            var full = new string(name, 0, length);
            // the long form of a path, \\?\C:\… or \\?\UNC\server\…, back to the ordinary one
            full = full.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + full[8..] : full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..] : full;
            return Path.TrimEndingDirectorySeparator(Path.Combine(full, rest));
        }
        return path;
    }
}
