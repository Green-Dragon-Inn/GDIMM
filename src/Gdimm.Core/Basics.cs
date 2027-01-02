using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>An error whose message is meant to be read by the player or the mod author as it is.</summary>
public class GdimmException(string message) : Exception(message);

public static class ManagerInfo
{
    // "0.3.0+1a2b3c4": the version from Directory.Build.props and the commit the build was made from
    static readonly string Built = typeof(ManagerInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
    public static readonly string Version = Built.Split('+')[0];
    /// <summary>The commit this build was made from, with "-dirty" when files were changed since; empty when it isn't known.</summary>
    public static readonly string Commit = Built.Contains('+') ? Built[(Built.IndexOf('+') + 1)..] : "";
    /// <summary>For people: "0.3.0 (1a2b3c4)".</summary>
    public static string Shown => Commit.Length == 0 ? Version : $"{Version} ({Commit})";
    public const string Format = "gdimm-1";
    public const string PackageExtension = ".gdimod";
    public const string PluginExtension = ".gdiplugin";
    public const string PluginFormat = "gdimm-plugin-1";
    public const string FeedFormat = "gdimm-feed-1";
}

public static class Hex
{
    public static byte[] Parse(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (!Uri.IsHexDigit(c)) throw new GdimmException($"'{text}' is not hexadecimal");
            clean.Append(c);
        }
        if (clean.Length % 2 != 0) throw new GdimmException($"'{text}' has an odd number of hex digits");
        return Convert.FromHexString(clean.ToString());
    }

    public static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);
}

public static class Hashing
{
    public static string Sha256(ReadOnlySpan<byte> data) => Hex.Of(SHA256.HashData(data));

    public static string Sha256(Stream stream) => Hex.Of(SHA256.HashData(stream));

    public static string Sha256File(string path)
    {
        using var f = File.OpenRead(path);
        return Sha256(f);
    }

    public static string Sha256Text(string text) => Sha256(Encoding.UTF8.GetBytes(text));
}

/// <summary>
/// A mod's version: one to four numbers with an optional label, "1.5", "1.5.0", "2.0.0-beta2".
/// Compared number by number (1.10 is newer than 1.9); a version with a label is older than the same one without.
/// </summary>
public sealed class ModVersion : IComparable<ModVersion>, IEquatable<ModVersion>
{
    public IReadOnlyList<int> Numbers { get; }
    public string? Label { get; }

    ModVersion(int[] numbers, string? label) { Numbers = numbers; Label = label; }

    public static bool TryParse(string? text, out ModVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        string? label = null;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            label = text[(dash + 1)..];
            text = text[..dash];
            if (label.Length == 0 || label.Length > 32 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')) return false;
        }
        var parts = text.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length is 0 or > 9 || !parts[i].All(char.IsAsciiDigit)) return false;
            numbers[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
        }
        version = new ModVersion(numbers, label);
        return true;
    }

    public static ModVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new GdimmException($"'{text}' is not a version (use numbers like 1.2.0, optionally with a label: 1.2.0-beta1)");

    /// <summary>The next version: part is "major", "minor" or "patch". The result always has three numbers and no label.</summary>
    public ModVersion Bump(string part)
    {
        int N(int i) => i < Numbers.Count ? Numbers[i] : 0;
        return part switch
        {
            "major" => new ModVersion([N(0) + 1, 0, 0], null),
            "minor" => new ModVersion([N(0), N(1) + 1, 0], null),
            "patch" => new ModVersion([N(0), N(1), N(2) + 1], null),
            _ => throw new GdimmException($"'{part}': bump is major, minor or patch"),
        };
    }

    public int CompareTo(ModVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < 4; i++)
        {
            var a = i < Numbers.Count ? Numbers[i] : 0;
            var b = i < other.Numbers.Count ? other.Numbers[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        if (Label == other.Label) return 0;
        if (Label is null) return 1;
        if (other.Label is null) return -1;
        return string.CompareOrdinal(Label, other.Label);
    }

    public bool Equals(ModVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => Equals(obj as ModVersion);
    public override int GetHashCode() => ToString().GetHashCode();
    public override string ToString() => string.Join('.', Numbers) + (Label is null ? "" : "-" + Label);

    public static bool operator <(ModVersion a, ModVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(ModVersion a, ModVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(ModVersion a, ModVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ModVersion a, ModVersion b) => a.CompareTo(b) >= 0;
}

/// <summary>Which versions of another mod are good enough: "&gt;=1.2", "&gt;=1.2 &lt;2", "1.5.0" (exactly that one).</summary>
public sealed class VersionRange
{
    readonly List<(string Op, ModVersion Version)> _parts = [];
    readonly string _text;

    VersionRange(string text) { _text = text; }

    public static VersionRange Parse(string text)
    {
        var range = new VersionRange(text.Trim());
        foreach (var raw in text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var op = "=";
            var rest = raw;
            foreach (var candidate in new[] { ">=", "<=", ">", "<", "=" })
            {
                if (!raw.StartsWith(candidate, StringComparison.Ordinal)) continue;
                op = candidate;
                rest = raw[candidate.Length..];
                break;
            }
            if (!ModVersion.TryParse(rest, out var version))
                throw new GdimmException($"'{text}' is not a version range (examples: \">=1.2\", \">=1.2 <2\", \"1.5.0\")");
            range._parts.Add((op, version));
        }
        if (range._parts.Count == 0) throw new GdimmException("a version range can't be empty");
        return range;
    }

    public bool Allows(ModVersion version) => _parts.All(p => p.Op switch
    {
        ">=" => version >= p.Version,
        "<=" => version <= p.Version,
        ">" => version > p.Version,
        "<" => version < p.Version,
        _ => version.Equals(p.Version),
    });

    /// <summary>Whether a version that isn't allowed is too old.</summary>
    public bool WantsNewer(ModVersion version) => _parts.Any(p => p.Op is ">=" or ">" or "=" && version < p.Version);

    public override string ToString() => _text;
}

public static class CanonicalJson
{
    /// <summary>The same JSON value always gives the same text: object keys sorted, no whitespace.</summary>
    public static string Of(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(node, sb);
        return sb.ToString();
    }

    static void Write(JsonNode? node, StringBuilder sb)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject obj:
                sb.Append('{');
                var first = true;
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(JsonValue.Create(pair.Key).ToJsonString()).Append(':');
                    Write(pair.Value, sb);
                }
                sb.Append('}');
                break;
            case JsonArray arr:
                sb.Append('[');
                for (var i = 0; i < arr.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(arr[i], sb);
                }
                sb.Append(']');
                break;
            default:
                sb.Append(node.ToJsonString());
                break;
        }
    }
}

public static class AtomicFile
{
    /// <summary>The file is either the old one or the complete new one, never half written. A link that stands there is replaced, and not followed.</summary>
    public static void WriteAllBytes(string path, byte[] data)
    {
        var tmp = path + ".gdimm-new";
        using (var f = SafeFile.Create(tmp))
        {
            f.Write(data);
            f.Flush(true);
        }
        SetMode(tmp, ModeOf(path));
        MakeWritable(path);
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));

    /// <summary>Windows neither replaces nor deletes a file that is marked read-only. Elsewhere that is the folder's matter, and nothing is done.</summary>
    public static void MakeWritable(string path)
    {
        if (!OperatingSystem.IsWindows() || SafeFile.Look(path) != Thing.File) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    /// <summary>Deletes a file, also one that is marked read-only. Of a link, the link.</summary>
    public static void Delete(string path)
    {
        if (SafeFile.Look(path) == Thing.Link)
        {
            SafeFile.DeleteLink(path);
            return;
        }
        MakeWritable(path);
        File.Delete(path);
    }

    /// <summary>Deletes a folder with all that is in it, and nothing that a link in it leads to. The saved originals can be a game's own files by another name, and those of a CD are read-only.</summary>
    public static void DeleteFolder(string dir)
    {
        if (SafeFile.Look(dir) == Thing.Link)
        {
            SafeFile.DeleteLink(dir);
            return;
        }
        // by hand, and links first and by their name: on Windows a junction in it made Directory.Delete empty the folder and then fail
        // ("Access to the path is denied"), and what a link leads to is nobody's to delete from here
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            switch (SafeFile.Look(entry))
            {
                case Thing.Link: SafeFile.DeleteLink(entry); break;
                case Thing.Folder: DeleteFolder(entry); break;
                default:
                    MakeWritable(entry);
                    File.Delete(entry);
                    break;
            }
        Directory.Delete(dir);
    }

    /// <summary>Who may read, write and run a file, on Linux and macOS; null on Windows and when there is no such file.</summary>
    public static UnixFileMode? ModeOf(string path) => OperatingSystem.IsWindows() || !File.Exists(path) ? null : File.GetUnixFileMode(path);

    /// <summary>How a file's permissions are changed. The tests put their own in, for a drive that takes the change and keeps nothing of it.</summary>
    internal static Action<string, UnixFileMode> ChangeMode { get; set; } = RealChangeMode;

    internal static void RealChangeMode(string path, UnixFileMode mode) => SafeFile.ChangeMode(path, mode);

    /// <summary>Only for an ordinary file: what a link leads to isn't the manager's to change.</summary>
    public static void SetMode(string path, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows() || mode is not { } wanted || SafeFile.Look(path) != Thing.File || ModeOf(path) == wanted) return;
        try { ChangeMode(path, wanted); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // a drive that knows no such thing (a Windows one)
    }

    /// <summary>The same permissions without that to run it: what a file outside the game's folder gets.</summary>
    public static UnixFileMode? NotRunnable(UnixFileMode? mode) =>
        mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);

    /// <summary>The same permissions, and whoever may read the file may also run it.</summary>
    public static UnixFileMode Runnable(UnixFileMode mode) => mode | (UnixFileMode)(((int)mode & 0b100_100_100) >> 2);
}

/// <summary>
/// What takes no time and no room, because it is done to a file's name and not to its contents. It works within one drive only,
/// and each says false where it can't be done. (.NET's own File.Move copies then, and a copy can be cut short halfway.)
/// </summary>
static class OneDrive
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    static extern int UnixLink([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    static extern int UnixRename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    [DllImport("kernel32", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WindowsLink(string name, string existing, IntPtr security);
    [DllImport("kernel32", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WindowsMove(string from, string to, int flags);
    const int ReplaceExisting = 1;

    /// <summary>A path of any length, for Windows' own functions.</summary>
    internal static string Long(string path)
    {
        path = Path.GetFullPath(path);      // with this system's slashes, and without what Windows leaves out of names itself
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    /// <summary>Gives a file a second name. Not for a link: what it leads to is the file then, and where it lies matters.</summary>
    public static bool Link(string file, string name)
    {
        if (new FileInfo(file) is not { Exists: true, LinkTarget: null }) return false;
        try { return OperatingSystem.IsWindows() ? WindowsLink(Long(name), Long(file), IntPtr.Zero) : UnixLink(file, name) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>Moves a file, over one that is there: in one step, or not at all.</summary>
    public static bool Move(string from, string to)
    {
        if (new FileInfo(from) is not { Exists: true, LinkTarget: null }) return false;
        try { return OperatingSystem.IsWindows() ? WindowsMove(Long(from), Long(to), ReplaceExisting) : UnixRename(from, to) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>The same for a whole folder, to a name that nothing has. A link isn't moved.</summary>
    public static bool MoveFolder(string from, string to)
    {
        if (SafeFile.Look(from) != Thing.Folder || SafeFile.Look(to) != Thing.Nothing) return false;
        try { return OperatingSystem.IsWindows() ? WindowsMove(Long(from), Long(to), 0) : UnixRename(from, to) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>Whether a folder's drive is of a kind that knows second names. Only to work out beforehand how much room is needed.</summary>
    public static bool KnowsLinks(string folder)
    {
        try
        {
            while (!Directory.Exists(folder)) folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException();
            var kind = new DriveInfo(folder).DriveFormat.ToLowerInvariant();
            return kind is "btrfs" or "xfs" or "zfs" or "f2fs" or "tmpfs" or "apfs" or "bcachefs" || kind.StartsWith("ext2", StringComparison.Ordinal) || kind is "ext3" or "ext4" || kind.StartsWith("ntfs", StringComparison.Ordinal) || kind.StartsWith("overlay", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>A number of bytes for people: 1.2 MB.</summary>
public static class ByteSize
{
    public static string Of(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.00} GB" : bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";
}
