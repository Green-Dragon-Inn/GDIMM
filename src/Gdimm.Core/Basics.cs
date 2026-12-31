using System.Globalization;
using System.Reflection;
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
    /// <summary>The file is either the old one or the complete new one, never half written.</summary>
    public static void WriteAllBytes(string path, byte[] data)
    {
        var tmp = path + ".gdimm-new";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(data);
            f.Flush(true);
        }
        SetMode(tmp, ModeOf(path));
        MakeWritable(path);
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));

    /// <summary>Windows neither replaces nor deletes a file that is marked read-only.</summary>
    public static void MakeWritable(string path)
    {
        if (!File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    /// <summary>Who may read, write and run a file, on Linux and macOS; null on Windows and when there is no such file.</summary>
    public static UnixFileMode? ModeOf(string path) => OperatingSystem.IsWindows() || !File.Exists(path) ? null : File.GetUnixFileMode(path);

    /// <summary>How a file's permissions are changed. The tests put their own in, for a drive that takes the change and keeps nothing of it.</summary>
    internal static Action<string, UnixFileMode> ChangeMode { get; set; } = RealChangeMode;

    internal static void RealChangeMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    public static void SetMode(string path, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows() || mode is not { } wanted || ModeOf(path) == wanted) return;
        try { ChangeMode(path, wanted); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // a drive that knows no such thing (a Windows one)
    }

    /// <summary>The same permissions, and whoever may read the file may also run it.</summary>
    public static UnixFileMode Runnable(UnixFileMode mode) => mode | (UnixFileMode)(((int)mode & 0b100_100_100) >> 2);
}

/// <summary>A number of bytes for people: 1.2 MB.</summary>
public static class ByteSize
{
    public static string Of(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.00} GB" : bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";
}
