using System.Runtime.Versioning;
using System.Text;

namespace Gdimm.Core;

/// <summary>Valve's text format for libraryfolders.vdf and appmanifest_*.acf.</summary>
public sealed class VdfNode
{
    public string? Value { get; private init; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? this[string key] => Children.GetValueOrDefault(key);

    public static VdfNode Parse(string text)
    {
        var position = 0;
        var root = new VdfNode();
        ReadChildren(text, ref position, root, topLevel: true);
        return root;
    }

    static void ReadChildren(string text, ref int position, VdfNode into, bool topLevel)
    {
        while (true)
        {
            var key = Token(text, ref position);
            if (key is null)
            {
                if (topLevel) return;
                throw new GdimmException("a Steam file ends in the middle of a block");
            }
            if (key == "}" && !topLevel) return;
            var value = Token(text, ref position) ?? throw new GdimmException("a Steam file ends after a key");
            if (value == "{")
            {
                var child = new VdfNode();
                ReadChildren(text, ref position, child, topLevel: false);
                into.Children[key] = child;
            }
            else into.Children[key] = new VdfNode { Value = value };
        }
    }

    static string? Token(string text, ref int position)
    {
        while (position < text.Length)
        {
            var c = text[position];
            if (char.IsWhiteSpace(c)) position++;
            else if (c == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                while (position < text.Length && text[position] != '\n') position++;
            }
            else break;
        }
        if (position >= text.Length) return null;
        if (text[position] is '{' or '}') return text[position++].ToString();
        var sb = new StringBuilder();
        if (text[position] == '"')
        {
            position++;
            while (position < text.Length && text[position] != '"')
            {
                if (text[position] == '\\' && position + 1 < text.Length)
                {
                    position++;
                    sb.Append(text[position] switch { 'n' => '\n', 't' => '\t', var other => other });
                }
                else sb.Append(text[position]);
                position++;
            }
            position++;
            return sb.ToString();
        }
        while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
            sb.Append(text[position++]);
        return sb.ToString();
    }
}

public sealed record SteamGame(int AppId, string Name, string Dir, string BuildId, string Library)
{
    /// <summary>When Steam last finished installing or updating it, as its record says; null when it doesn't.</summary>
    public DateTime? UpdatedAt { get; init; }
}

public static class Steam
{
    /// <summary>Folders that may hold a Steam installation. GDIMM_STEAM_ROOTS replaces them (for tests and odd setups).</summary>
    public static IReadOnlyList<string> Roots()
    {
        var candidates = new List<string>();
        if (Pretend.Steam is { } fromEnvironment) candidates.AddRange(fromEnvironment.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        else if (OperatingSystem.IsWindows())
        {
            candidates.AddRange(RegistryRoots());
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            candidates.AddRange(
            [
                Path.Combine(home, ".local/share/Steam"),
                Path.Combine(home, ".steam/steam"),
                Path.Combine(home, ".steam/root"),
                Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam"),
                Path.Combine(home, "snap/steam/common/.local/share/Steam"),
            ]);
        }
        return Distinct(candidates.Where(c => Directory.Exists(Path.Combine(c, "steamapps"))));
    }

    [SupportedOSPlatform("windows")]
    static IEnumerable<string> RegistryRoots()
    {
        var places = new (Microsoft.Win32.RegistryKey Hive, string Key, string Name)[]
        {
            (Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
        };
        foreach (var (hive, key, name) in places)
        {
            string? value = null;
            try
            {
                using var k = hive.OpenSubKey(key);
                value = k?.GetValue(name) as string;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            if (!string.IsNullOrEmpty(value)) yield return value.Replace('/', '\\');
        }
    }

    /// <summary>Steam's own program, and what comes before its options; null when it isn't found. With a pretend Steam, what stands in for it.</summary>
    public static (string File, string[] Before)? Program()
    {
        if (Pretend.Steam is not null) return Pretend.SteamProgram is { } instead ? (instead, []) : null;
        if (Roots().FirstOrDefault() is not { } root) return null;
        if (OperatingSystem.IsWindows()) return Path.Combine(root, "steam.exe") is var exe && File.Exists(exe) ? (exe, []) : null;
        if (root.Contains("/com.valvesoftware.Steam/")) return GameStart.OnPath("flatpak") is { } flatpak ? (flatpak, ["run", "com.valvesoftware.Steam"]) : null;
        if (root.Contains("/snap/steam/")) return GameStart.OnPath("snap") is { } snap ? (snap, ["run", "steam"]) : null;
        return (GameStart.OnPath("steam") ?? Path.Combine(root, "steam.sh")) is var steam && File.Exists(steam) ? (steam, []) : null;
    }

    /// <summary>Whether Steam runs. A pretend one does while the process runs whose number is in its steam.pid.</summary>
    public static bool IsRunning()
    {
        if (Pretend.Steam is not null)
        {
            var file = Path.Combine(Pretend.Steam.Split(Path.PathSeparator)[0], "steam.pid");
            if (!File.Exists(file) || !int.TryParse(File.ReadAllText(file), out var pid)) return false;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException) { return false; }
        }
        var found = System.Diagnostics.Process.GetProcessesByName("steam");
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    /// <summary>The same folder reached through a link (~/.steam/steam) counts once.</summary>
    static List<string> Distinct(IEnumerable<string> folders)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var folder in folders)
        {
            string real;
            try
            {
                real = Path.GetFullPath(new DirectoryInfo(folder).ResolveLinkTarget(true)?.FullName ?? folder);
            }
            catch (IOException)
            {
                real = Path.GetFullPath(folder);
            }
            real = Path.TrimEndingDirectorySeparator(real);
            if (seen.Add(real)) result.Add(real);
        }
        return result;
    }

    public static IReadOnlyList<string> Libraries()
    {
        var libraries = new List<string>();
        foreach (var root in Roots())
        {
            libraries.Add(root);
            foreach (var vdf in new[] { "steamapps/libraryfolders.vdf", "config/libraryfolders.vdf" })
            {
                var path = Path.Combine(root, vdf);
                if (!File.Exists(path)) continue;
                try
                {
                    var folders = VdfNode.Parse(File.ReadAllText(path))["libraryfolders"];
                    if (folders is null) continue;
                    foreach (var entry in folders.Children.Values)
                    {
                        var library = entry["path"]?.Value ?? entry.Value;       // old files have "1" "D:\\Games" directly
                        if (!string.IsNullOrEmpty(library)) libraries.Add(library);
                    }
                }
                catch (Exception e) when (e is IOException or GdimmException or UnauthorizedAccessException) { }
            }
        }
        return Distinct(libraries.Where(l => Directory.Exists(Path.Combine(l, "steamapps"))));
    }

    public static IReadOnlyList<SteamGame> Games()
    {
        var games = new Dictionary<int, SteamGame>();
        foreach (var library in Libraries())
        {
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(Path.Combine(library, "steamapps"), "appmanifest_*.acf").ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var manifest in manifests)
            {
                try
                {
                    var state = VdfNode.Parse(File.ReadAllText(manifest))["AppState"];
                    if (state is null || !int.TryParse(state["appid"]?.Value, out var appId)) continue;
                    var installDir = state["installdir"]?.Value;
                    if (string.IsNullOrEmpty(installDir)) continue;
                    var dir = Path.Combine(library, "steamapps", "common", installDir);
                    if (!Directory.Exists(dir)) continue;
                    games.TryAdd(appId, new SteamGame(appId, state["name"]?.Value ?? installDir, dir, state["buildid"]?.Value ?? "", library)
                    {
                        UpdatedAt = long.TryParse(state["LastUpdated"]?.Value, out var seconds) && seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null,
                    });
                }
                catch (Exception e) when (e is IOException or GdimmException or UnauthorizedAccessException) { }
            }
        }
        return [.. games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The library a game's folder lies in (…/steamapps/common/Game); null for a folder that is somewhere else.</summary>
    static string? LibraryOf(string gameDir) =>
        new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir))).Parent is { Name: var common, Parent: { Name: var steamapps, Parent: { } library } } &&
        common.Equals("common", StringComparison.OrdinalIgnoreCase) && steamapps.Equals("steamapps", StringComparison.OrdinalIgnoreCase) ? library.FullName : null;

    /// <summary>
    /// The folder Proton keeps a Windows game's "C: drive" in, when the game has been started at least once. Steam has it in the
    /// library the game is in. One in another library is mostly left over from before the game was moved, and only used when there is no other.
    /// </summary>
    public static string? ProtonPrefix(int appId, string? gameDir = null)
    {
        var own = gameDir is null ? null : LibraryOf(gameDir);
        foreach (var library in (own is null ? [] : new[] { own }).Concat(Libraries()))
        {
            var prefix = Path.Combine(library, "steamapps", "compatdata", appId.ToString(), "pfx");
            if (Directory.Exists(prefix)) return prefix;
        }
        return null;
    }
}
