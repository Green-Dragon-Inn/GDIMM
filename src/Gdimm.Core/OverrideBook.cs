using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace Gdimm.Core;

/// <summary>
/// Which games want which DLL override in one Wine prefix, kept in the prefix itself: a game and its expansion often
/// share one, and an override one of them lets go of can still be needed by the other. What was set before any game
/// wanted it is kept here too, for when the last one lets go.
/// </summary>
sealed class OverrideBook
{
    public sealed record Holder(string Name, string Dir);
    public sealed record Entry(string Value, string? Previous, IReadOnlyList<Holder> Games);

    public Dictionary<string, Entry> Dlls { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FileIn(string prefix) => Path.Combine(prefix, ".gdimm-overrides.json");

    /// <summary>Empty when there is no such file (an older GDIMM set the overrides) or it can't be read: each game's own record then counts.</summary>
    public static OverrideBook Load(string prefix)
    {
        var book = new OverrideBook();
        if (SafeFile.Look(FileIn(prefix)) != Thing.File) return book;
        try
        {
            foreach (var (dll, node) in JsonNode.Parse(File.ReadAllText(FileIn(prefix)))!["dlls"]!.AsObject())
                book.Dlls[dll] = new Entry(node!["value"]!.GetValue<string>(), node["previous"]?.GetValue<string>(),
                    [.. node["games"]!.AsArray().Select(g => new Holder(g!["name"]!.GetValue<string>(), g["dir"]!.GetValue<string>()))]);
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            book.Dlls.Clear();
        }
        // as in a game's record: these go into Wine's registry as they are
        foreach (var (dll, entry) in book.Dlls.Where(d => new[] { d.Key, d.Value.Value, d.Value.Previous }.Any(t => t?.Any(c => c == '"' || char.IsControl(c)) == true)).ToList()) book.Dlls.Remove(dll);
        return book;
    }

    /// <summary>A game's record is put away: it wants nothing any more. What is set in Wine stays as it is, like everything else of those mods.</summary>
    public static void Forget(string prefix, GameContext ctx)
    {
        var none = new Dictionary<string, OverrideEntry>();
        Load(prefix).Settle(prefix, ctx, none, none);
    }

    void Save(string prefix)
    {
        if (Dlls.Count == 0)
        {
            SafeFile.Clear(FileIn(prefix));
            return;
        }
        var dlls = new JsonObject(Dlls.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Select(d => new KeyValuePair<string, JsonNode?>(d.Key, new JsonObject
        {
            ["value"] = d.Value.Value, ["previous"] = d.Value.Previous,
            ["games"] = new JsonArray([.. d.Value.Games.Select(g => (JsonNode)new JsonObject { ["name"] = g.Name, ["dir"] = g.Dir })]),
        })));
        AtomicFile.WriteAllText(FileIn(prefix), new JsonObject { ["format"] = 1, ["dlls"] = dlls }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool Lists(string dll, GameContext ctx) => Dlls.TryGetValue(dll, out var entry) && entry.Games.Any(g => Folders.Same(g.Dir, ctx.GameDir));

    /// <summary>The other games that need it. One whose folder is gone, or has no mods in it any more (no .gdimm), needs nothing.</summary>
    public IReadOnlyList<Holder> Others(string dll, GameContext ctx) =>
        Dlls.TryGetValue(dll, out var entry) ? [.. entry.Games.Where(g => !Folders.Same(g.Dir, ctx.GameDir) && Directory.Exists(Path.Combine(g.Dir, ".gdimm")))] : [];

    /// <summary>Writes down that this game wants exactly these overrides from now on.</summary>
    public void Settle(string prefix, GameContext ctx, IReadOnlyDictionary<string, OverrideEntry> wanted, IReadOnlyDictionary<string, OverrideEntry> before)
    {
        var changed = false;
        foreach (var dll in Dlls.Keys.Where(d => !wanted.ContainsKey(d) && (before.ContainsKey(d) || Lists(d, ctx))).ToList())
        {
            var others = Others(dll, ctx);
            if (others.Count == 0) Dlls.Remove(dll);
            else Dlls[dll] = Dlls[dll] with { Games = others };
            changed = true;
        }
        foreach (var (dll, want) in wanted)
        {
            if (Lists(dll, ctx) && Dlls[dll].Value == want.Value && Dlls[dll].Previous == want.Previous) continue;
            Dlls[dll] = new Entry(want.Value, want.Previous, [.. Others(dll, ctx), new Holder(ctx.Game.Name, ctx.GameDir)]);
            changed = true;
        }
        if (changed) Save(prefix);
    }
}

static class Folders
{
    /// <summary>Whether two paths lead to one folder, also through links (Steam's ~/.steam/steam is one).</summary>
    public static bool Same(string? a, string? b)
    {
        if (a is null || b is null) return a == b;
        if (!OperatingSystem.IsWindows()) return Real(a) == Real(b);
        // one folder can have a drive's letter in front or a server's name, and Windows itself says that it is one
        return string.Equals(Real(a), Real(b), StringComparison.OrdinalIgnoreCase) || WindowsId(a) is { } one && WindowsId(b) is { } other && one == other;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileFacts
    {
        public uint Attributes, CreatedLow, CreatedHigh, ReadLow, ReadHigh, WrittenLow, WrittenHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle WindowsOpen(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
    [DllImport("kernel32", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WindowsFacts(SafeFileHandle file, out FileFacts facts);

    /// <summary>What Windows tells one folder from another by, whatever way leads to it; null when it isn't there or can't be looked at.</summary>
    static (uint Volume, uint High, uint Low)? WindowsId(string folder)
    {
        const uint shareAll = 7, openExisting = 3, folders = 0x02000000;
        using var handle = WindowsOpen(OneDrive.Long(folder), 0, shareAll, IntPtr.Zero, openExisting, folders, IntPtr.Zero);
        return !handle.IsInvalid && WindowsFacts(handle, out var facts) && (facts.IndexHigh | facts.IndexLow) != 0 ? (facts.Volume, facts.IndexHigh, facts.IndexLow) : null;
    }

    /// <summary>The path without any link in it.</summary>
    public static string Real(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            var real = Path.GetPathRoot(path)!;
            foreach (var part in path[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                real = Path.Combine(real, part);
                if (new DirectoryInfo(real).ResolveLinkTarget(true) is { } target) real = Real(target.FullName);
            }
            return real;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}
