using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// Where a mod or plugin says its game usually is: "look_in" in its game block. Steam tells the manager where a Steam
/// game is; a game from a disc or another shop is wherever its installer put it, and whoever made the mod knows where
/// that tends to be far better than the player does. The manager only goes and looks in the places named: it doesn't
/// search drives. A place counts when the game's own file (its probe) is in it.
///
/// A place is one of:
///   C:/BFME2                               a folder on that drive
///   ?:/BFME2                               the same on every drive there is
///   {programfiles}/Electronic Arts/Game    in Program Files, and in Program Files (x86)
///   {home}/Games/game  or  ~/Games/game    below the player's own folder
///   /opt/game                              a folder on Linux
///   HKLM/SOFTWARE/Maker/Game/InstallPath   on Windows, a value in the registry that holds the folder (HKLM or HKCU)
/// On Linux, the places with a drive letter and {programfiles} are looked for inside the Wine prefixes the manager
/// can think of: the one chosen for the game, ~/.wine, and those under ~/Games and of Bottles.
/// With a pretend Steam library (Pretend) no place is looked in: what would be found there is a real game.
/// </summary>
public static partial class GameHints
{
    [GeneratedRegex(@"^([A-Za-z?]):/(.*)$")]
    private static partial Regex OnDrive();

    [GeneratedRegex(@"^(HKLM|HKCU)/(.+)/([^/]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex InRegistry();

    /// <summary>For the tests, whose Steam is always a pretend one: looks in the places all the same.</summary>
    internal static bool EvenPretend { get; set; }

    static string Slashes(string hint) => hint.Trim().Replace('\\', '/');

    /// <summary>What is wrong with a place as a mod wrote it, for the one who packs the mod. null when it is fine.</summary>
    public static string? Check(string hint)
    {
        var place = Slashes(hint);
        if (place.Length == 0) return "is empty";
        if (place.Split('/').Contains("..")) return "must not have '..' in it";
        if (InRegistry().IsMatch(place) || OnDrive().IsMatch(place)) return null;
        if (place.StartsWith("{programfiles}/", StringComparison.OrdinalIgnoreCase) || place.StartsWith("{home}/", StringComparison.OrdinalIgnoreCase) || place.StartsWith("~/", StringComparison.Ordinal)) return null;
        if (place.StartsWith('/') && place.Length > 1) return null;
        return "must be a whole path: C:/Folder, ?:/Folder (any drive), {programfiles}/Folder, {home}/Folder, /folder, or a registry value like HKLM/SOFTWARE/Maker/Game/InstallPath";
    }

    /// <summary>The place as it is shown to the player: the way it was written, with the slashes of this system where it is a path here.</summary>
    public static string Shown(string hint)
    {
        var place = Slashes(hint);
        return OperatingSystem.IsWindows() || InRegistry().IsMatch(place) || OnDrive().IsMatch(place) ? place.Replace('/', '\\') : place;
    }

    /// <summary>The folders on this PC that a place stands for. They need not exist.</summary>
    /// <param name="prefix">On Linux, the Wine prefix chosen for the game, when there is one: it is looked in first.</param>
    public static IEnumerable<string> Folders(string hint, string? prefix = null)
    {
        var place = Slashes(hint);
        if (Check(place) is not null) yield break;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (place.StartsWith("~/", StringComparison.Ordinal) || place.StartsWith("{home}/", StringComparison.OrdinalIgnoreCase))
        {
            yield return Below(home, place[(place.IndexOf('/') + 1)..]);
            yield break;
        }
        if (OperatingSystem.IsWindows())
        {
            if (InRegistry().Match(place) is { Success: true } value)
            {
                foreach (var folder in RegistryValues(value.Groups[1].Value, value.Groups[2].Value, value.Groups[3].Value)) yield return folder;
            }
            else if (OnDrive().Match(place) is { Success: true } drive)
            {
                var rest = drive.Groups[2].Value.Replace('/', '\\');
                if (drive.Groups[1].Value != "?") yield return $"{drive.Groups[1].Value.ToUpperInvariant()}:\\{rest}";
                else foreach (var root in Drives()) yield return Path.Combine(root, rest);
            }
            else if (place.StartsWith("{programfiles}/", StringComparison.OrdinalIgnoreCase))
            {
                var rest = place["{programfiles}/".Length..].Replace('/', '\\');
                foreach (var files in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(Environment.GetFolderPath).Where(f => f.Length > 0).Distinct())
                    yield return Path.Combine(files, rest);
            }
            yield break;      // a Linux folder means nothing here
        }
        if (place.StartsWith('/'))
        {
            yield return place;
            yield break;
        }
        // a Windows place, on Linux: the same folder inside each Wine prefix there may be
        foreach (var wine in Prefixes(prefix, home))
        {
            if (OnDrive().Match(place) is { Success: true } drive)
            {
                var letters = drive.Groups[1].Value == "?" ? DriveLetters(wine) : [drive.Groups[1].Value.ToLowerInvariant()];
                foreach (var letter in letters)
                    if (DriveRoot(wine, letter) is { } root) yield return Below(root, drive.Groups[2].Value);
            }
            else if (place.StartsWith("{programfiles}/", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var files in new[] { "Program Files (x86)", "Program Files" })
                    yield return Below(Path.Combine(wine, "drive_c", files), place["{programfiles}/".Length..]);
            }
        }
    }

    /// <summary>A path below a folder. On Linux a part that is spelled in other capitals there is found all the same, as Windows would.</summary>
    static string Below(string root, string rest) => OperatingSystem.IsWindows() ? Path.Combine(root, rest.Replace('/', '\\')) : GameContext.ResolveIn(root, rest);

    static IEnumerable<string> Drives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var drive in drives)
            if (drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady) yield return drive.RootDirectory.FullName;
    }

    static IEnumerable<string> RegistryValues(string hive, string key, string name)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        var root = hive.Equals("HKCU", StringComparison.OrdinalIgnoreCase) ? Microsoft.Win32.RegistryHive.CurrentUser : Microsoft.Win32.RegistryHive.LocalMachine;
        // old games are 32-bit programs and wrote into the 32-bit half of the registry: both halves are asked
        foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry32, Microsoft.Win32.RegistryView.Registry64 })
        {
            string? value = null;
            try
            {
                using var hiveKey = Microsoft.Win32.RegistryKey.OpenBaseKey(root, view);
                using var k = hiveKey.OpenSubKey(key.Replace('/', '\\'));
                value = k?.GetValue(name) as string;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            if (!string.IsNullOrWhiteSpace(value)) yield return value.Trim().Trim('"').TrimEnd('\\', '/');
        }
    }

    /// <summary>The Wine prefixes a game may have been installed into, the likeliest first.</summary>
    static IEnumerable<string> Prefixes(string? chosen, string home)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<string?> named = [chosen, Environment.GetEnvironmentVariable("GDIMM_PREFIX"), Environment.GetEnvironmentVariable("WINEPREFIX"), Path.Combine(home, ".wine")];
        foreach (var prefix in named)
            if (!string.IsNullOrEmpty(prefix) && Directory.Exists(Path.Combine(prefix, "drive_c")) && seen.Add(Path.GetFullPath(prefix))) yield return prefix;
        // where Lutris and Bottles put theirs by default: one folder per game
        foreach (var many in new[] { Path.Combine(home, "Games"), Path.Combine(home, ".local/share/bottles/bottles"), Path.Combine(home, ".var/app/com.usebottles.bottles/data/bottles/bottles") })
        {
            List<string> inside = [];
            try
            {
                if (Directory.Exists(many)) inside = [.. Directory.EnumerateDirectories(many).Order(StringComparer.Ordinal)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (var prefix in inside)
                if (Directory.Exists(Path.Combine(prefix, "drive_c")) && seen.Add(Path.GetFullPath(prefix))) yield return prefix;
        }
    }

    /// <summary>The drives a prefix has, but for Z: that is the whole Linux system, which no installer of a game chose.</summary>
    static List<string> DriveLetters(string prefix)
    {
        var letters = new List<string> { "c" };
        try
        {
            var devices = Path.Combine(prefix, "dosdevices");
            if (Directory.Exists(devices))
                letters.AddRange(Directory.EnumerateFileSystemEntries(devices).Select(Path.GetFileName).OfType<string>()
                    .Where(n => n.Length == 2 && n[1] == ':' && char.IsAsciiLetter(n[0]) && n[0] is not ('c' or 'z')).Select(n => n[..1]).Order());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return letters;
    }

    static string? DriveRoot(string prefix, string letter)
    {
        if (letter == "c") return Path.Combine(prefix, "drive_c");
        var device = Path.Combine(prefix, "dosdevices", letter + ":");
        return Directory.Exists(device) ? device : null;
    }
}
