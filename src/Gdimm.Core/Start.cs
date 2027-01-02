using System.Diagnostics;

namespace Gdimm.Core;

/// <summary>
/// Starts one of a game's programs the way this PC needs it. On Windows a program is simply started. On Linux a
/// Windows program can't be: it runs inside Wine or Proton, in the game's prefix. A plugin that starts the game with
/// .NET's own Process.Start works where it was written and nowhere else, so the manager does it for all of them.
/// (Handing an .exe to the desktop to "open" on Linux ends in the desktop's refusal: KDE answers "For security
/// reasons, launching executables is not allowed in this context".)
/// </summary>
public static class GameStart
{
    static bool IsWindowsProgram(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".bat" or ".cmd" or ".com" or ".msi";

    /// <summary>
    /// The Protons that can run a prefix, the one that last ran it first: another one would convert the prefix.
    /// Only a prefix that Proton made (…/compatdata/N/pfx) is run with Proton; any other with wine.
    /// </summary>
    public static IReadOnlyList<string> Protons(string? prefix)
    {
        var found = new List<string>();
        void Add(string? dir)
        {
            if (dir is not null && File.Exists(Path.Combine(dir, "proton")) && !found.Contains(dir)) found.Add(dir);
        }
        if (prefix is null || Path.GetFileName(Path.TrimEndingDirectorySeparator(prefix)) != "pfx") return found;
        try
        {
            // Proton writes the paths of its own files here; ".../files/share/fonts/" is the first
            var info = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(prefix))!, "config_info");
            if (File.Exists(info))
                foreach (var line in File.ReadLines(info).Take(8))
                    if (line.IndexOf("/files/", StringComparison.Ordinal) is > 0 and var at) Add(line[..at]);
            foreach (var steam in Steam.Roots())
                foreach (var root in new[] { Path.Combine(steam, "steamapps", "common"), Path.Combine(steam, "compatibilitytools.d") }.Where(Directory.Exists))
                    foreach (var dir in Directory.GetDirectories(root, "*Proton*").Order(StringComparer.Ordinal)) Add(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    internal static string? OnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, program)).FirstOrDefault(File.Exists);

    /// <summary>What to run, with what, to start the program. Throws with a sentence for the player when it can't be started on this PC as it is.</summary>
    /// <param name="program">A path from the game's folder, or a whole path.</param>
    public static ProcessStartInfo Command(GameContext ctx, string program, IEnumerable<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var path = Path.IsPathRooted(program) ? program : GameContext.ResolveIn(ctx.GameDir, program.Replace('\\', '/'));
        if (!File.Exists(path)) throw new GdimmException($"There is no {program} in {ctx.GameDir}.");
        // "../" or a link could lead from a pretend game to a real one
        var within = Folders.Real(ctx.GameDir) + Path.DirectorySeparatorChar;
        if (Pretend.Steam is not null && !Path.IsPathRooted(program) && !Folders.Real(path).StartsWith(within, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new GdimmException($"{program} leads out of {ctx.GameDir}. A pretend Steam library is in use (GDIMM_STEAM_ROOTS is set), and then only what is in the pretend game's folder is started like that.");
        var start = new ProcessStartInfo { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        // a .bat needs nothing special on either: Windows runs it when asked to start it, and so does Wine. (Giving it
        // to cmd /c by hand goes wrong as soon as its folder has a space in its name.)
        if (OperatingSystem.IsWindows()) start.FileName = path;
        else if (!IsWindowsProgram(path)) start.FileName = path;
        else
        {
            var prefix = ctx.PrefixDir ?? throw new GdimmException(
                $"{Path.GetFileName(path)} needs Wine, and {ctx.Game.Name} has no Wine prefix chosen. Choose one under the game's ⋯: “Select Wine prefix” (the folder with drive_c and user.reg in it).");
            if (Protons(prefix).FirstOrDefault() is { } proton)
            {
                start.FileName = Path.Combine(proton, "proton");
                start.ArgumentList.Add("run");
                start.Environment["STEAM_COMPAT_DATA_PATH"] = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(prefix))!;
                start.Environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = "";      // Proton stops without it, empty is fine
            }
            else
            {
                start.FileName = OnPath("wine") ?? throw new GdimmException($"{Path.GetFileName(path)} is a Windows program and Wine isn't installed on this PC (there is no “wine” to run it with). Install Wine, or put the game into Steam and let Proton run it.");
                start.Environment["WINEPREFIX"] = prefix;
            }
            start.ArgumentList.Add(path);
            // settings of the .NET this manager runs on are not for programs in the prefix
            foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("DOTNET_", StringComparison.Ordinal)).ToList()) start.Environment.Remove(name);
        }
        // a script of a pretend game that calls Wine itself gets the pretend prefix, not the one this manager was started with
        if (Pretend.Steam is not null && ctx.PrefixDir is { } pretend) start.Environment["WINEPREFIX"] = pretend;
        foreach (var argument in arguments ?? []) start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
        return start;
    }

    const int NeedsAdministrator = 740;      // Windows' number for "this program wants to be asked about"

    public static Process Run(GameContext ctx, string program, IEnumerable<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = Command(ctx, program, arguments, environment);
        try
        {
            return Process.Start(start) ?? throw new GdimmException($"{Path.GetFileName(program)} didn't start.");
        }
        catch (System.ComponentModel.Win32Exception e) when (OperatingSystem.IsWindows() && e.NativeErrorCode == NeedsAdministrator)
        {
            // it is set to run as administrator: only Windows' own shell can start it then, and it asks the player first.
            // What the shell starts doesn't get our environment. A plugin that gave one counts on it (which room to join),
            // so starting without it would look like it worked and wouldn't have.
            if (environment is { Count: > 0 })
                throw new GdimmException($"{Path.GetFileName(program)} is set to run as administrator, and Windows then starts it without what this page has to tell it. Take that off: right-click the file, Properties, Compatibility, “Run this program as an administrator”.");
            var asked = new ProcessStartInfo { UseShellExecute = true, FileName = start.FileName, WorkingDirectory = start.WorkingDirectory };
            foreach (var argument in start.ArgumentList) asked.ArgumentList.Add(argument);
            try
            {
                return Process.Start(asked) ?? throw new GdimmException($"{Path.GetFileName(program)} didn't start.");
            }
            catch (System.ComponentModel.Win32Exception again)
            {
                throw new GdimmException($"{Path.GetFileName(program)} couldn't be started: {again.Message}");
            }
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new GdimmException($"{Path.GetFileName(program)} couldn't be started: {e.Message}");
        }
    }
}
