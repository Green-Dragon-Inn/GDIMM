using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// How a game has to be started for a mod to work: with arguments, with variables, or through a program in the game's folder (a
/// loader's start script). It counts only when the game is started from this manager; Steam's own launch options are never read or written.
/// </summary>
/// <param name="Through">gets the game's own program and then the arguments, like a script before Steam's %command%</param>
/// <param name="Program">which of the game's files is its own program, when the probe doesn't say</param>
public sealed record LaunchOp(IReadOnlyList<string> Args, TargetPath? Through, TargetPath? Program, IReadOnlyDictionary<string, string> Env, Condition? When) : Op(When)
{
    /// <summary>It can't go through Steam, which takes arguments for a game and nothing else.</summary>
    public bool Direct => Through is not null || Env.Count > 0;

    public string Words => string.Join("; ", new[]
    {
        Args.Count > 0 ? "with " + string.Join(' ', Args) : null,
        Through is null ? null : $"through {Through}",
        Env.Count > 0 ? "with " + string.Join(", ", Env.Select(e => e.Key + "=" + e.Value)) : null,
    }.OfType<string>());
}

/// <summary>
/// What the "launch" steps of several mods come to together, and how the game is started with that.
///
/// A mod is data, and this must not become a way to run commands. So only a file in the game's own folder is ever started, by its
/// whole path and without a shell, and arguments are handed over one by one. The one place where that isn't in our hands is Steam:
/// it starts a game on Linux with a shell's command line. What a shell reads as more than text isn't given to it (NotThroughSteam).
/// </summary>
public sealed class Launch
{
    public const string Since = "0.9.3";

    readonly GameContext _ctx;
    /// <summary>The mods that say how the game is started, in the order their arguments stand in.</summary>
    public IReadOnlyList<(string Id, string Name)> Mods { get; private init; } = [];
    public IReadOnlyList<string> Args { get; private init; } = [];
    public IReadOnlyList<(string Name, string Value)> Env { get; private init; } = [];
    /// <summary>The whole paths of the program it is started through, and of the game's own.</summary>
    public string? Through { get; private init; }
    public string? Program { get; private init; }
    /// <summary>Why it can't be started like that.</summary>
    public IReadOnlyList<Problem> Problems { get; private init; } = [];
    /// <summary>Mods in the game whose build isn't in the list any more, so nobody knows what it says about starting.</summary>
    public IReadOnlyList<string> Unknown { get; internal set; } = [];

    /// <summary>Any mod says something. Without that, the game is started as ever.</summary>
    public bool Any => Mods.Count > 0;
    public bool Direct => Through is not null || Env.Count > 0 || !BySteam(_ctx);

    Launch(GameContext ctx) => _ctx = ctx;

    static bool BySteam(GameContext ctx) => ctx is { Game.SteamAppId: not null, BuildId: not null };

    // ---- what mod.json may say

    // a folder of ours with what follows it, or a setting's value. A path ends at a ":" or ";", which divide paths in a list
    static readonly Regex Token = new(@"\{(game|documents|appdata|localappdata|locallow|config|data)\}((?:[/\\][^:;]*)?)|\{setting\.([A-Za-z0-9_]+)\}");
    /// <summary>A variable's value that is nothing but files in the game's folder.</summary>
    static readonly Regex OnlyGameFiles = new(@"^\{game\}[/\\][^{}:;]+(?:[:;]\{game\}[/\\][^{}:;]+)*\z");
    static readonly Regex Setting = new(@"\{setting\.([A-Za-z0-9_]+)\}");

    /// <summary>
    /// Variables with which a program, a shell or the system can be made to load or run something else, or to take another place for
    /// its own. A mod may set one only to files in {game}, where it can put its programs anyway: LD_PRELOAD and LD_LIBRARY_PATH are
    /// what BepInEx needs. "*" is any ending. No such list is ever complete; a loader's own variables (DOORSTOP_…) have to stay possible.
    /// </summary>
    static readonly string[] OnlyInGame =
    [
        "LD_*", "DYLD_*", "GCONV_PATH", "LOCPATH", "GLIBC_TUNABLES",                                   // the system's loader: libraries into every program
        "PATH", "PATHEXT", "SHELL", "COMSPEC", "BASH_ENV", "ENV", "ZDOTDIR", "IFS", "PS4", "SHELLOPTS", "BASHOPTS", "PROMPT_COMMAND", "BASH_*",      // which programs are found, and what shells run first
        "PYTHON*", "PERL*", "RUBY*", "NODE_*", "LUA_*", "CLASSPATH", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "JAVA_OPTS",          // languages: code before the program's own
        "DOTNET_*", "CORECLR_*", "COR_*", "COMPLUS_*", "MONO_*",                                       // .NET: startup hooks and profilers
        "WINE*", "PROTON_*", "STEAM_*", "PRESSURE_VESSEL_*", "UMU_*",                                  // Steam's, Proton's and Wine's own, for which a mod has "dll-override"
        "VK_*", "LIBGL_*", "__EGL_*", "__GLX_*", "GBM_*", "LIBVA_*", "VDPAU_*", "MESA_LOADER_*", "OCL_ICD_*", "SDL_DYNAMIC_API", "SDL3_DYNAMIC_API",     // drivers and layers are libraries
        "GTK_*", "GIO_*", "GST_*", "QT_*", "ALSA_*", "LADSPA_PATH", "OPENSSL_*", "SSL_*", "CURL_*",    // modules, and whom a connection trusts
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "FTP_PROXY",                             // where connections go
        "HOME", "USER", "LOGNAME", "XDG_*", "TMPDIR", "TMP", "TEMP", "DBUS_*", "SSH_*", "GIT_*", "EDITOR", "VISUAL", "PAGER", "BROWSER",             // whose files, and which helpers
        "GAME_DEBUGGER", "DEBUGGER", "LESSOPEN", "LESSCLOSE", "MANPAGER", "SUDO_ASKPASS", "TERMINAL", "TERM_PROGRAM",                               // start scripts and helpers run what these name
        "SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "PROGRAMFILES*", "COMMONPROGRAMFILES*", "PSMODULEPATH", "__COMPAT_LAYER",
    ];

    /// <summary>These say which game it is, and where this manager looks: nobody's but ours.</summary>
    static readonly string[] Ours = ["SteamAppId", "SteamGameId", "SteamOverlayGameId", "GDIMM_*"];

    static bool In(string[] list, string name) =>
        list.Any(l => l.EndsWith('*') ? name.StartsWith(l[..^1], StringComparison.OrdinalIgnoreCase) : name.Equals(l, StringComparison.OrdinalIgnoreCase));

    /// <summary>What can't be in any text that is handed to a program or shown to the player as one; null when it is fine.</summary>
    static string? NotText(string text) =>
        text.EnumerateRunes().Any(r => System.Text.Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            || text.Contains('\uFFFD') ? "has a character that can't be seen (a line break, a tab or the like)"
        : text.Contains("%command%", StringComparison.OrdinalIgnoreCase) ? "has Steam's own %command% in it: write only what comes after the game's program, or name a \"through\""
        : text.Length > 2000 ? "is too long" : null;

    static string? WrongText(string text, IReadOnlyList<SettingDef> settings)
    {
        if (NotText(text) is { } wrong) return wrong;
        foreach (Match m in Setting.Matches(text))
            if (settings.All(s => s.Id != m.Groups[1].Value)) return KnownKeys.NoSetting(m.Groups[1].Value, settings.Select(s => s.Id));
        foreach (Match m in Token.Matches(text).Where(m => m.Groups[1].Success))
        {
            var below = Setting.Replace(m.Groups[2].Value, "x");
            if (below.Contains('{') || below.Contains('}')) return "has more in braces behind a folder than settings: write an argument of its own for each path";
            try { PathRules.Normalize(below, text); }
            catch (GdimmException e) { return e.Message; }
        }
        return Setting.Replace(Token.Replace(text, ""), "").IndexOfAny(['{', '}']) >= 0
            ? $"has something in braces that isn't known here. There are {string.Join(", ", TargetPath.Roots.Select(r => "{" + r + "}"))} and {{setting.ID}}" : null;
    }

    internal static LaunchOp? Read(Manifest.Reader reader, JsonObject o, string where, IReadOnlyList<SettingDef> settings, Condition? when)
    {
        var errors = reader.Errors.Count;
        var args = reader.StrList(o, "args", where);
        foreach (var arg in args)
            if ((arg.Trim().Length == 0 ? "is empty" : WrongText(arg, settings)) is { } wrong) reader.Error(where + "args", $"'{Manifest.Clean(arg)}' {wrong}");
        TargetPath? InGame(string key)
        {
            if (reader.Str(o, key, where) is not { } text) return null;
            var path = reader.Try(where + key, () => TargetPath.Parse(text));
            if (path is null or { Root: "game" }) return path;
            reader.Error(where + key, $"'{text}' must be a file in {{game}}: nothing else is ever started for a mod");
            return null;
        }
        var (through, program) = (InGame("through"), InGame("program"));
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (o["env"] is JsonObject vars)
            foreach (var (name, node) in vars)
            {
                var at = where + "env." + Manifest.Clean(name);
                if (node is not JsonValue v || !v.TryGetValue<string>(out var value)) reader.Error(at, "must be text in quotes");
                else if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]{0,127}\z")) reader.Error(at, "is not the name of a variable: letters, digits and _, and no digit first");
                else if (In(Ours, name)) reader.Error(at, "is set by the manager itself");
                else if (WrongText(value, settings) is { } wrong) reader.Error(at, $"'{Manifest.Clean(value)}' {wrong}");
                else if (In(OnlyInGame, name) && !value.Split(':', ';').All(p => Regex.IsMatch(p, @"^\{game\}[/\\][^{}]+\z")))
                    reader.Error(at, "can make programs load or run something else, so a mod can only set it to files in {game}, like \"{game}/folder/file\"");
                else if (!In(OnlyInGame, name) && !OnlyGameFiles.IsMatch(value) && !Regex.IsMatch(value, @"^(?:[A-Za-z0-9._+=,@-]|\{setting\.[A-Za-z0-9_]+\})*\z"))
                    reader.Error(at, "can only be a plain word (letters, digits and ._+=,@-) or files in {game}, like \"{game}/folder/file\": a variable is not a way to point a program at something outside the game");
                else if (!env.TryAdd(name, value)) reader.Error(at, "is there twice, in other capitals");
            }
        else if (o["env"] is not null) reader.Error(where + "env", "must be an object like { \"DOORSTOP_ENABLED\": \"1\" }");
        if (args.Count == 0 && through is null && env.Count == 0 && reader.Errors.Count == errors) reader.Error(where, "needs \"args\", \"through\" or \"env\": what the game has to be started with");
        if (args.Count > 100 || env.Count > 100) reader.Error(where, "has more than 100 arguments or variables");
        return reader.Errors.Count > errors ? null : new LaunchOp(args, through, program, env, when);
    }

    // ---- what only Steam makes dangerous

    /// <summary>Options of Steam's own program that do something there. ("-console" and "-dev" are Steam's too, harmless, and the arguments games know best.)</summary>
    static readonly string[] SteamsOwn = ["applaunch", "silent", "shutdown", "exitsteam", "login", "logout", "install", "uninstall", "script", "reset", "srt-logger-opened", "child-update-ui", "child-update-ui-socket", "foreground", "inhibitbootstrap",
        "forcesteamupdate", "forcepackagedownload", "overridepackageurl", "clientbeta", "clearbeta", "master_ipc_name_override", "fs_log", "fs_logbins", "userchooser", "bigpicture", "tenfoot", "gamepadui", "vrdisable", "vrskip"];

    /// <summary>
    /// Why an argument isn't given to Steam, or null. Steam has no sign for "only the game's from here on", so nothing that it could
    /// take for an option of its own goes there. On Linux it puts the arguments into a command line that a shell reads, each in single
    /// quotes: tried with the real client on 2027-01-01 with a space, ; $ &amp; ' " * | &gt; # ! \ % $(…) and `…`, and every one came to the game
    /// as it was given (0.9.3 had allowed letters and little else, for want of that trial). What Windows' client does was not tried.
    /// </summary>
    static string? NotThroughSteam(string arg, bool shell)
    {
        if (arg.Contains("steam:", StringComparison.OrdinalIgnoreCase)) return "has an address of Steam's in it, and Steam itself could follow that";
        foreach (var word in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var option = word.TrimStart('-');
            var name = option.Split('=')[0];
            if (option.Length < word.Length && (In(SteamsOwn, name) || name.StartsWith("cef-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("steam", StringComparison.OrdinalIgnoreCase)))
                return $"has '{word}' in it, an option of Steam's own program, and Steam could take it for itself";
        }
        var bad = shell ? default : arg.FirstOrDefault(c => c is '"' or '%');
        return bad == default ? null : $"has the character {bad} in it, and Steam starts a game with a command line in which that could mean something else";
    }

    /// <summary>For whoever makes the mod: what no manager would start, and what would only go wrong at a player's.</summary>
    internal static IEnumerable<string> Mistakes(Package package)
    {
        var m = package.Manifest;
        var steam = m.Game.SteamAppId is not null;
        foreach (var op in m.Install.OfType<LaunchOp>())
        {
            var on = op.When?.Platforms is { Count: > 0 } platforms ? platforms : ["windows", "proton", "linux"];
            if (op.Direct && on.Contains("proton"))
                yield return "a launch step with \"through\" or \"env\" can't be for \"proton\": Steam passes on arguments only, and without Steam a Windows game on Linux misses what it runs in. Say \"when\": { \"platform\": [\"linux\"] }. For a loader's DLL there is the step \"dll-override\"";
            if (op.Direct && steam && on.Contains("windows"))
                yield return "a launch step with \"through\" or \"env\" can't be for \"windows\" when the game is Steam's: Steam passes on arguments only, and its copy protection starts the game again without them. Say \"when\": { \"platform\": [\"linux\"] }";
            foreach (var (name, file) in new[] { ("through", op.Through), ("program", op.Program) })
                foreach (var platform in on)
                    if (file is not null && WrongKind(file.Rel, platform) is { } kind) { yield return $"a launch step's \"{name}\", {file}, {kind}"; break; }
            if (op.Through is { } through && on.Contains("linux"))
            {
                var copies = m.Install.OfType<CopyOp>().Where(c => package.Expand(c.From).Any(f => (f.Relative.Length == 0 ? c.To : c.To.Combine(f.Relative)).Key == through.Key)).ToList();
                if (copies.Count > 0 && !copies.Any(c => c.Executable)) yield return $"{through} is what the game is started through, so the copy step that brings it needs \"executable\": true";
            }
            if ((op.Direct || !steam) && op.Program is null && !on.Any(p => m.Game.Probe.Any(probe => WrongKind(probe, p) is null)))
                yield return $"a launch step has to say which file is the game's own program, like \"program\": \"{{game}}/Game\": the probe ({string.Join(", ", m.Game.Probe)}) isn't one";
            if (op.Direct || !steam) continue;
            foreach (var arg in op.Args)
            {
                // the values the maker knows of: the default, and every choice
                var tries = new List<string> { Token.Replace(arg, t => t.Groups[1].Success ? "x" + t.Groups[2].Value.Replace('\\', '/') : t.Value) };
                foreach (var id in Setting.Matches(arg).Select(s => s.Groups[1].Value).Distinct())
                {
                    var def = m.Settings.First(s => s.Id == id);
                    tries = [.. tries.SelectMany(t => def.Choices.Select(c => c.Value).Append(def.Default).Distinct().Select(v => t.Replace("{setting." + id + "}", def.Render(v))))];
                    if (tries.Count > 500) break;
                }
                if (tries.Select(t => NotThroughSteam(t, shell: on.Any(p => p != "windows"))).FirstOrDefault(w => w is not null) is { } wrong) yield return $"the launch step's argument '{arg}' {wrong}";
            }
        }
    }

    /// <summary>Windows hands a .bat its arguments as a line that is read again, so there only an .exe is started.</summary>
    static string? WrongKind(string file, string platform)
    {
        var kind = Path.GetExtension(file).ToLowerInvariant();
        return platform != "linux" ? kind == ".exe" ? null : "must be an .exe on Windows"
            : kind is ".exe" or ".bat" or ".cmd" or ".com" or ".msi" or ".dll" ? "is a program for Windows and can't be started by a game's Linux version"
            : kind is "" or ".sh" or ".x86_64" or ".x86" or ".x64" or ".bin" or ".bin64" or ".appimage" or ".py" or ".bash" || kind[1..].All(char.IsAsciiDigit) ? null : "doesn't look like a program";
    }

    // ---- together

    /// <param name="mods">those that count, each after the ones it needs (Planner.Order)</param>
    /// <param name="there">whether a file of the game is there (or will be, after the Apply that is planned)</param>
    internal static Launch Of(GameContext ctx, IReadOnlyList<EnabledMod> mods, OffLimits offLimits, Func<TargetPath, string, bool> there)
    {
        var steps = mods.SelectMany(m => m.Manifest.Install.OfType<LaunchOp>().Where(op => Planner.Holds(op.When, ctx, m)).Select(op => (Mod: m, Op: op))).ToList();
        if (steps.Count == 0) return new Launch(ctx);
        var problems = new List<Problem>();
        void Block(ProblemKind kind, string message, params string[] ids) => problems.Add(new Problem(Severity.Blocking, message, [.. ids.Distinct()], kind));
        static string Both(EnabledMod a, EnabledMod b) => a.Id == b.Id ? a.Manifest.Name : $"{a.Manifest.Name} and {b.Manifest.Name}";

        var bySteam = BySteam(ctx);
        var direct = steps.Any(s => s.Op.Direct) || !bySteam;
        if (steps.FirstOrDefault(s => s.Op.Direct) is { Mod: not null } first && (ctx.Platform == "proton" || ctx.Platform == "windows" && bySteam))
            Block(ProblemKind.Other, $"{first.Mod.Manifest.Name} wants {ctx.Game.Name} started {(first.Op.Through is null ? "with variables" : "through " + first.Op.Through)}, and that can't be done {(ctx.Platform == "proton" ? "for a Windows game on Linux" : "for Steam's games on Windows")}: only arguments can be passed on.", first.Mod.Id);

        // one file each, whoever names it
        (EnabledMod Mod, TargetPath File)? One(Func<LaunchOp, TargetPath?> of, string what)
        {
            (EnabledMod Mod, TargetPath File)? one = null;
            foreach (var (mod, op) in steps)
            {
                if (of(op) is not { } file) continue;
                if (one is null) one = (mod, file);
                else if (one.Value.File.Key != file.Key) Block(ProblemKind.Conflict, $"{Both(one.Value.Mod, mod)} {(one.Value.Mod.Id == mod.Id ? "wants" : "want")} {what}: {one.Value.File} and {file}. Only one of them can be.", one.Value.Mod.Id, mod.Id);
            }
            return one;
        }
        var through = One(op => op.Through, "the game started through different programs");
        var program = One(op => op.Program, "different files to be the game's own program");

        string? Checked(EnabledMod mod, TargetPath file)
        {
            try
            {
                var path = ctx.Resolve(file);
                if (Refused(ctx, offLimits, path) is { } why) Block(ProblemKind.Other, $"{mod.Manifest.Name} wants to start {file}, and that isn't done: {why}.", mod.Id);
                else if (WrongKind(file.Rel, ctx.Platform) is { } kind) Block(ProblemKind.Other, $"{mod.Manifest.Name} wants to start {file}, and that {kind}.", mod.Id);
                else if (!there(file, path)) Block(ProblemKind.Missing, $"{mod.Manifest.Name} needs {ctx.Game.Name} to be started with {file}, and there is no such file, also not once the mods are in.", mod.Id);
                else return path;
            }
            catch (GdimmException e) { Block(ProblemKind.Other, $"{mod.Manifest.Name}: {e.Message}.", mod.Id); }
            return null;
        }
        var throughPath = through is { } t ? Checked(t.Mod, t.File) : null;
        string? programPath = null;
        if (program is { } p) programPath = Checked(p.Mod, p.File);
        else if (direct)
        {
            if (ctx.Game.Probe.FirstOrDefault(f => WrongKind(f, ctx.Platform) is null && File.Exists(GameContext.ResolveIn(ctx.GameDir, f))) is { } probe) programPath = Checked(steps[0].Mod, new TargetPath("game", probe));
            // with arguments alone the mod can still go in: it is a Steam game's mod, and this copy isn't Steam's. Only Play can't do it
            else problems.Add(new Problem(steps.Any(s => s.Op.Direct) ? Severity.Blocking : Severity.Warning,
                $"{steps[0].Mod.Manifest.Name} doesn't say which file is {ctx.Game.Name}'s own program, so the game can't be started from here the way it needs. Its maker has to add that (\"program\").", [steps[0].Mod.Id]));
        }

        // a path as the program it is for sees it
        string Folder(Match token, EnabledMod mod)
        {
            var below = PathRules.Normalize(Planner.Render(token.Groups[2].Value, mod), token.Value);
            var root = token.Groups[1].Value;
            var path = below.Length > 0 ? ctx.Resolve(new TargetPath(root, below)) : ctx.RootDir(root, out var whyNot) ?? throw new GdimmException(whyNot);
            return ctx.Platform == "proton" ? InWine(ctx, path) : path;
        }
        // the setting's value is put in as it is: what looks like a folder or a setting in it is its text
        string Text(string template, EnabledMod mod) => Token.Replace(template, m => m.Groups[1].Success ? Folder(m, mod) : Planner.Render(m.Value, mod));

        var lists = new List<List<string>>();
        var env = new List<(string Name, string Value, EnabledMod Mod)>();
        foreach (var (mod, op) in steps)
        {
            try
            {
                var args = op.Args.Select(a => Text(a, mod)).Where(a => a.Length > 0).ToList();
                foreach (var arg in args)
                    if ((NotText(arg) ?? (direct ? null : NotThroughSteam(arg, shell: !OperatingSystem.IsWindows()))) is { } wrong)
                        throw new GdimmException($"the argument '{Manifest.Clean(arg)}', with which the game has to be started, {wrong}");
                // the same list again is the same wish; the same word in another list is not ("-mod A", "-mod B")
                if (args.Count > 0 && !lists.Any(l => l.SequenceEqual(args))) lists.Add(args);
                foreach (var (name, template) in op.Env)
                {
                    var value = Text(template, mod);
                    if (NotText(value) is { } wrong) throw new GdimmException($"the variable {name}, with which the game has to be started, {wrong}");
                    if (In(OnlyInGame, name) || OnlyGameFiles.IsMatch(template)) CheckInGame(ctx, offLimits, name, template);
                    // any other variable is a word: no path out of the game, and nothing that a script could read as a command
                    else if (!Regex.IsMatch(value, @"^[A-Za-z0-9._+=,@-]*\z")) throw new GdimmException($"the variable {name}, with which the game has to be started, can only be a plain word (letters, digits and ._+=,@-) or files in the game's folder");
                    var had = env.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (had.Mod is null) env.Add((name, value, mod));
                    else if (had.Value != value) Block(ProblemKind.Conflict, $"{Both(had.Mod, mod)} {(had.Mod.Id == mod.Id ? "wants" : "want")} the game started with different values for {name}.", had.Mod.Id, mod.Id);
                }
            }
            catch (GdimmException e) { Block(ProblemKind.Other, $"{mod.Manifest.Name}: {e.Message.TrimEnd('.')}.", mod.Id); }
        }
        return new Launch(ctx)
        {
            Mods = [.. steps.Select(s => (s.Mod.Id, s.Mod.Manifest.Name)).Distinct()], Args = [.. lists.SelectMany(l => l)], Env = [.. env.Select(e => (e.Name, e.Value))],
            Through = throughPath, Program = programPath, Problems = problems,
        };
    }

    /// <summary>When it can't even be looked at (links that lead round in a circle): that is why it can't be started.</summary>
    internal static Launch Broken(GameContext ctx, IReadOnlyList<EnabledMod> mods, string why) =>
        new(ctx) { Mods = [.. mods.Select(m => (m.Id, m.Manifest.Name))], Problems = [new Problem(Severity.Blocking, why, [.. mods.Select(m => m.Id)])] };

    static string InWine(GameContext ctx, string path)
    {
        var c = ctx.PrefixDir is null ? null : Path.Combine(ctx.PrefixDir, "drive_c");
        return (c is not null && path.StartsWith(c + "/", StringComparison.Ordinal) ? "C:" + path[c.Length..] : "Z:" + path).Replace('/', '\\');
    }

    /// <summary>A variable that loads things: every path in it is really in the game's folder, and stays one path where it is read.</summary>
    static void CheckInGame(GameContext ctx, OffLimits offLimits, string name, string template)
    {
        foreach (var part in template.Split(':', ';'))
        {
            var path = ctx.Resolve(TargetPath.Parse(part));
            if (Refused(ctx, offLimits, path) is { } why) throw new GdimmException($"{name} can't be set to {part}: {why}");
            // the system's loader divides its lists at these, and would look for the pieces elsewhere
            if (!OperatingSystem.IsWindows() && (path.Contains(':') || path.Contains(';') || path.Contains('$') || name.Equals("LD_PRELOAD", StringComparison.OrdinalIgnoreCase) && path.Any(char.IsWhiteSpace)))
                throw new GdimmException($"{name} can't be set to {path}: the system would read that as more than one path, because of the space, :, ; or $ in it");
        }
    }

    static readonly string[] Systems = ["/usr", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/libx32", "/etc", "/var/lib/flatpak", "/proc", "/sys", "/dev"];

    /// <summary>Why a file isn't started for a mod, by where it really is; null when it may be.</summary>
    static string? Refused(GameContext ctx, OffLimits offLimits, string path)
    {
        var compare = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var (real, game) = (OffLimits.Real(path), OffLimits.Real(ctx.GameDir));
        if (!real.StartsWith(Path.TrimEndingDirectorySeparator(game) + Path.DirectorySeparatorChar, compare)) return $"it leads out of the game's folder, to {real}";
        if (offLimits.Why(path) is { } why) return why;
        // a mod says itself where its game usually is: /usr with bin/sh in it is no game
        return !OperatingSystem.IsWindows() && Systems.Any(s => real.StartsWith(s + "/", compare)) ? "it is one of the system's own programs" : null;
    }

    // ---- starting

    /// <summary>What is run, with what. Throws with a sentence for the player when it can't be.</summary>
    public ProcessStartInfo Command()
    {
        if (Problems.Count > 0) throw new GdimmException(Problems[0].Message);
        if (!Direct)
        {
            if (Pretend.Steam is not null && Pretend.SteamProgram is null) throw new GdimmException(Pretend.NoPlay);
            var (steam, before) = Steam.Program() ?? throw new GdimmException("Steam's own program wasn't found on this PC, so the game can't be started through it.");
            var ask = new ProcessStartInfo(steam) { UseShellExecute = false };
            foreach (var arg in (string[])[.. before, "-applaunch", _ctx.Game.SteamAppId.ToString()!, .. Args]) ask.ArgumentList.Add(arg);
            return ask;
        }
        foreach (var file in new[] { Through, Program }.OfType<string>())
        {
            if (!File.Exists(file)) throw new GdimmException($"There is no {Path.GetFileName(file)} in the game's folder any more. Apply the mods again.");
            if (_ctx.Platform == "linux" && CantRun(file) is { } why) throw new GdimmException($"{file} can't be started: {why}.");
        }
        var env = Env.ToDictionary(e => e.Name, e => e.Value);
        if (BySteam(_ctx))
        {
            if (!Steam.IsRunning()) throw new GdimmException($"Start Steam first, and sign in. The mods in {_ctx.Game.Name} need it to be started without Steam's Play button, and then the game only finds Steam when it is running already.");
            env["SteamAppId"] = env["SteamGameId"] = _ctx.Game.SteamAppId.ToString()!;
        }
        var start = GameStart.Command(_ctx, Through ?? Program!, Through is null ? Args : [Program!, .. Args], env);
        start.WorkingDirectory = _ctx.GameDir;
        return start;
    }

    static string? CantRun(string file)
    {
        try
        {
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0) return "it isn't allowed to run (its permissions)";
            using var stream = File.OpenRead(file);
            Span<byte> head = stackalloc byte[4];
            head = head[..stream.ReadAtLeast(head, 4, throwOnEndOfStream: false)];
            return head.StartsWith("#!"u8) || head.StartsWith("\u007fELF"u8) ? null : "it is neither a program for Linux nor a script that begins with #!";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    public void Start()
    {
        var start = Command();
        try { using var process = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception e) { throw new GdimmException($"{Path.GetFileName(start.FileName)} couldn't be started: {e.Message}"); }
    }

    // ---- in words

    /// <summary>What starting from the manager does differently, in a sentence or two.</summary>
    public string Words => Started + " " + Else;

    /// <summary>The same with what matters most first, for a place where the end can be cut off.</summary>
    public string Short => $"{Else} {(Direct && BySteam(_ctx) ? "From here there is no Steam overlay. " : "")}{Started}";

    /// <summary>What happens when it is started in another way.</summary>
    string Else => $"{(BySteam(_ctx) ? "From Steam’s own Play button" : "Started any other way,")} {PlanReport.Names([.. Mods.Select(m => m.Name)])} {(Mods.Count == 1 ? "doesn’t" : "don’t")} load.";

    string Started
    {
        get
        {
            var with = new List<string>();
            if (Through is not null) with.Add("through " + Path.GetRelativePath(_ctx.GameDir, Through).Replace('\\', '/'));
            var given = Env.Select(e => e.Name + "=" + e.Value).Concat(Args).ToList();
            if (given.Count > 0) with.Add("with: " + string.Join(' ', given.Select(g => g.Contains(' ') ? $"“{g}”" : g)));
            return $"Started from here {string.Join(" ", with)}{(Direct && BySteam(_ctx) ? ", without the Steam overlay and your own launch options" : "")}.";
        }
    }

    /// <summary>The same as a text for the game's launch options in Steam, for a player who wants Steam's own button to do it. Only ever shown and copied. null for a game that isn't Steam's.</summary>
    public string? SteamOption
    {
        get
        {
            if (!Any || Problems.Count > 0 || !BySteam(_ctx)) return null;
            return string.Join(' ', [.. Env.Select(e => e.Name + "=" + Quoted(e.Value)), .. Through is null ? Array.Empty<string>() : [Quoted(Through)], "%command%", .. Args.Select(Quoted)]);
        }
    }

    static string Quoted(string text) => text.Length > 0 && text.All(c => char.IsLetterOrDigit(c) || "-_+=.,:/@".Contains(c) || c == '\\' && OperatingSystem.IsWindows()) ? text
        : OperatingSystem.IsWindows() ? "\"" + text + (text.EndsWith('\\') ? "\\" : "") + "\"" : "'" + text.Replace("'", "'\\''") + "'";
}
