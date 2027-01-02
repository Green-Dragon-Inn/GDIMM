using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

// An ordinary zip, made for something else or for installing by hand, becomes an ordinary .gdimod: a mod.json is written for it,
// with copy steps and nothing else, and the files are packed by Package.Pack. From there on it is a mod like any other, so a
// zip can't do anything that a .gdimod couldn't. Nothing in it is ever run.

/// <summary>Which files of a zip go where. To is a folder; {name} in it is the imported mod's own name.</summary>
public sealed record ImportRule(IReadOnlyList<string> From, TargetPath To, CopyMode Mode);

/// <summary>An entry of a loader mod's "imports": how zips that are made for that loader are laid out.</summary>
/// <param name="Community">what Thunderstore calls the game in its addresses</param>
/// <param name="WhenHas">it is about a zip that has a file like one of these; none: about any zip that a rule places something of</param>
/// <param name="StandsFor">packages on Thunderstore ("TEAM-NAME") that this loader mod is there instead of</param>
public sealed record ImportRules(string Kind, string? Community, IReadOnlyList<string> WhenHas, IReadOnlyList<string> StandsFor, IReadOnlyList<ImportRule> Rules, IReadOnlyList<string> Ignore);

/// <summary>
/// Names a zip's files, counted from its top: "*.dll" (files at the top), "plugins/**" (all below a folder), "**/*.dll" (files in any
/// folder), "**" (everything). What ** stands for at the end is kept below the target; folders before the last part aren't.
/// </summary>
static class ImportPattern
{
    public static string? Check(string pattern)
    {
        var parts = pattern.Split('/');
        if (pattern.Length is 0 or > 200) return "must be a name or pattern like \"plugins/**\", \"*.dll\" or \"**/*.dll\"";
        if (parts.Any(p => p.Length == 0 || p is "." or "..") || pattern.Contains('\\')) return "must be a path inside the zip, with / between folders";
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Contains("**") && (parts[i] != "**" || i > 0 && i < parts.Length - 1)) return "can have ** only as its first part or its last";
        return null;
    }

    /// <summary>The path below the target that a file gets, or null when the pattern isn't about it.</summary>
    public static string? Match(string pattern, string path)
    {
        var match = Made.GetOrAdd(pattern, Make).Match(path);
        return match.Success ? match.Groups[1].Value : null;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Made = new(StringComparer.Ordinal);

    static Regex Make(string pattern)
    {
        static string Part(string part) => Regex.Escape(part).Replace(@"\*", "[^/]*");
        var parts = pattern.Split('/').ToList();
        var below = parts[^1] == "**";
        if (below) parts.RemoveAt(parts.Count - 1);
        var anywhere = parts.Count > 0 && parts[0] == "**";
        if (anywhere) parts.RemoveAt(0);
        var last = below || parts.Count == 0 ? ".+" : Part(parts[^1]);
        if (!below && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        // in time that grows with the length of the name only, whatever the pattern
        return new Regex("^" + (anywhere ? "(?:.*?/)??" : "") + string.Concat(parts.Select(p => Part(p) + "/")) + $"({last})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }

    /// <summary>It begins with a name, so it says something about how the zip is laid out.</summary>
    public static bool Anchored(string pattern) => !pattern.StartsWith("**", StringComparison.Ordinal);
}

/// <summary>
/// How long a zip's list of files is, found out before the zip is opened: ZipArchive makes an object of every entry in the list
/// before it can be asked how many there are. The list is walked, because the number that stands at its end can be a lie.
/// </summary>
static class ZipList
{
    const int MostFiles = 50_000;
    const long MostBytes = 32L << 20, MostBytesMeant = 64L << 20;

    /// <summary>Why it is too long, as a part of a sentence. Null when it isn't, and for what is no zip: opening it says that.</summary>
    /// <param name="large">more files than usual are meant to be in it</param>
    public static string? TooLong(Stream zip, bool large = false)
    {
        var (files, bytes) = (large ? long.MaxValue : MostFiles, large ? MostBytesMeant : MostBytes);
        foreach (var (at, saidFiles, saidBytes) in Ends(zip))
        {
            var (count, size) = Walk(zip, at, files, bytes);
            if (Math.Max(count, saidFiles) > files) return $"it has more than {files} files in it, and GDIMM takes no more";
            if (Math.Max(size, saidBytes) > bytes) return $"its list of files is larger than {ByteSize.Of(bytes)}, and GDIMM takes no more";
        }
        return null;
    }

    public static string? TooLong(string file, bool large = false)
    {
        using var stream = File.OpenRead(file);
        return TooLong(stream, large);
    }

    /// <summary>Where the list begins, and how long it is said to be: as the zip's end says, and as its larger form (zip64) does, when it has one.</summary>
    static List<(long At, long Files, long Bytes)> Ends(Stream zip)
    {
        var ends = new List<(long, long, long)>();
        // the end has 22 bytes and a comment of up to 65535; what leads to the larger form stands before it
        var tail = new byte[Math.Min(zip.Length, 22 + 65535 + 8192)];
        if (tail.Length < 22) return ends;
        zip.Position = zip.Length - tail.Length;
        zip.ReadExactly(tail);
        var end = tail.AsSpan(0, tail.Length - 18).LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0) return ends;
        var last = tail.AsSpan(end);
        var (files, bytes, at) = (BinaryPrimitives.ReadUInt16LittleEndian(last[10..]), BinaryPrimitives.ReadUInt32LittleEndian(last[12..]), BinaryPrimitives.ReadUInt32LittleEndian(last[16..]));
        // all ones: the larger form says it
        ends.Add((at, files == ushort.MaxValue ? 0 : files, bytes == uint.MaxValue ? 0 : bytes));
        var locator = tail.AsSpan(0, end).LastIndexOf("PK\u0006\u0007"u8);
        if (locator < 0 || locator + 16 > tail.Length) return ends;
        var where = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(locator + 8));
        var larger = new byte[56];
        if (where < 0 || where > zip.Length - larger.Length) return ends;
        zip.Position = where;
        zip.ReadExactly(larger);
        static long Number(ReadOnlySpan<byte> from) => (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(from), long.MaxValue);
        if (larger.AsSpan().StartsWith("PK\u0006\u0006"u8)) ends.Add((Number(larger.AsSpan(48)), Number(larger.AsSpan(32)), Number(larger.AsSpan(40))));
        return ends;
    }

    static (long Files, long Bytes) Walk(Stream zip, long at, long mostFiles, long mostBytes)
    {
        var (files, bytes) = (0L, 0L);
        if (at >= zip.Length) return (0, 0);
        zip.Position = at;
        var list = new BufferedStream(zip, 1 << 16);
        Span<byte> entry = stackalloc byte[46];
        while (files <= mostFiles && bytes <= mostBytes && list.ReadAtLeast(entry, entry.Length, throwOnEndOfStream: false) == entry.Length && entry.StartsWith("PK\u0001\u0002"u8))
        {
            var more = BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
            list.Seek(more, SeekOrigin.Current);
            (files, bytes) = (files + 1, bytes + entry.Length + more);
        }
        return (files, bytes);
    }
}

/// <summary>A package on Thunderstore, from an address.</summary>
/// <param name="Communities">the games there that list it</param>
public sealed record ThunderstorePackage(string Team, string Name, IReadOnlyList<string> Communities)
{
    public string Slug => Import.Slug(Team + "-" + Name);
    public string Page => $"https://thunderstore.io/package/{Team}/{Name}/";
}

/// <summary>
/// A zip that is no package of ours, looked into and not unpacked. Whatever in it could only be there to do harm, or would mean
/// one thing on Windows and another on Linux, is a reason to refuse all of it.
/// </summary>
public sealed class ForeignZip
{
    /// <param name="Index">its place in the zip</param>
    /// <param name="Program">what kind of program or script it is, when mods may put it only into the game's folder</param>
    /// <param name="Script">it is a script or code that the game or its loader may run, and no program by itself</param>
    public sealed record Item(int Index, string Path, long Size, uint Crc, string? Program, bool Script, bool Archive);

    /// <summary>How much of a file's beginning is looked at: a tar says what it is at 257.</summary>
    const int Head = 512;
    const int MostNeeds = 100;
    internal static long LargestUnpacked { get; set; } = 20L << 30;
    /// <summary>A zip that grows more than this many times over, beyond SmallEnough, is one that is made to fill the disk.</summary>
    const int MostGrowth = 200;
    internal static long SmallEnough { get; set; } = 256L << 20;

    public string File { get; }
    /// <summary>What the file is called, also when it lies under another name since it was downloaded.</summary>
    public string Name { get; }
    public string Sha256 { get; }
    public IReadOnlyList<Item> Items { get; }
    /// <summary>What systems put into zips by themselves.</summary>
    public IReadOnlyList<string> Junk { get; }
    /// <summary>The one folder that everything is in, besides texts about the mod.</summary>
    public string? Outer { get; }
    /// <summary>Thunderstore's own description of the package, when it has one.</summary>
    public (string Name, string? Version, string Description, string? Homepage, IReadOnlyList<string> Needs, int MoreNeeds)? Described { get; }
    internal Dictionary<string, (IReadOnlyList<string> Programs, IReadOnlyList<string> Scripts)> KnownPrograms { get; } = [];

    static readonly string[] Others = [".7z", ".rar"];

    /// <summary>A file that could be imported: a zip without a .gdimod or .gdiplugin in it, or what people take for one.</summary>
    public static bool Is(string path)
    {
        if (!System.IO.File.Exists(path)) return false;
        if (Others.Contains(Path.GetExtension(path).ToLowerInvariant())) return true;
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            if (ZipList.TooLong(path) is not null) return true;
            using var zip = ZipFile.OpenRead(path);
            return !zip.Entries.Any(e => e.Name.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return true; }      // and opening it says what is wrong with it
    }

    /// <param name="large">the player has said that it may be as large as it is</param>
    public static ForeignZip Open(string path, string? name = null, bool large = false) => Manager.Reading(name ?? path, () => new ForeignZip(path, name ?? Path.GetFileName(path), large));

    ForeignZip(string path, string name, bool large)
    {
        (File, Name) = (path, name);
        var shown = Manifest.Clean(name);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> head = stackalloc byte[6];
        var got = stream.ReadAtLeast(head, 6, throwOnEndOfStream: false);
        if (head[..got].StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]) || head[..got].StartsWith("Rar!"u8) || Others.Contains(Path.GetExtension(name).ToLowerInvariant()))
            throw new GdimmException($"{shown} is a {(head[..got].StartsWith("Rar!"u8) || name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ? ".rar" : ".7z")} file, and GDIMM only reads zip files. Unpack it, pack what was in it as a .zip, and add that.");
        stream.Position = 0;
        Sha256 = Hashing.Sha256(stream);

        GdimmException Refused(string why) => new($"{shown} can't be imported: {why}.");
        const string perhaps = " If you know that it is right, the command line takes it: gdimm-cli import FILE --large";
        if (ZipList.TooLong(stream, large) is { } tooLong) throw Refused(tooLong + (large ? "" : "." + perhaps));
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        long all = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 0 || entry.Length > long.MaxValue - all) throw Refused("the sizes it gives can't be right");
            all += entry.Length;
        }
        if (!large && all > LargestUnpacked) throw Refused($"it would be {ByteSize.Of(all)} unpacked, and GDIMM takes at most {ByteSize.Of(LargestUnpacked)}.{perhaps}");
        // against the size of the file: entries can share their data, and then their own packed sizes say nothing
        if (!large && all > SmallEnough && all / Math.Max(1, stream.Length) > MostGrowth)
            throw Refused($"it is {ByteSize.Of(stream.Length)} and would be {ByteSize.Of(all)} unpacked. Files that grow like that are made to fill a disk.{perhaps}");

        var items = new List<Item>();
        var junk = new List<string>();
        var start = new byte[Head];
        var (files, folders) = (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        for (var i = 0; i < zip.Entries.Count; i++)
        {
            var entry = zip.Entries[i];
            var said = entry.FullName;
            var folder = said.EndsWith('/') || said.EndsWith('\\');
            if (said.StartsWith('/') || said.StartsWith('\\')) throw Refused($"it names a file by a place on the whole disk ({Manifest.Clean(said)})");
            if (Unseen(said) is { } unseen) throw Refused($"the name of a file in it has a character that doesn't show, or that turns the text around (U+{unseen.Value:X4} in {Manifest.Clean(said)})");
            string clean;
            try { clean = PathRules.Normalize(said, Manifest.Clean(said)); }
            catch (GdimmException e) { throw Refused("it has a file whose name can't be used: " + Manifest.Clean(e.Message.TrimEnd('.'), 300)); }
            if (clean.Length == 0) throw Refused("it has a file without a name");
            // what Unix zips say of a file: a link, a device and the like are never made, and never read as a file either
            var type = entry.ExternalAttributes >> 16 & 0xF000;
            if (type is not (0 or 0x8000 or 0x4000) || !folder && type == 0x4000 || (entry.ExternalAttributes & 0x400) != 0) throw Refused($"{Shown(clean)} in it is {(type is 0xA000 or 0x8000 or 0 ? "a link to another place" : "no ordinary file")}");
            if (entry.IsEncrypted) throw Refused("it is locked with a password. Unpack it, and pack what was in it as a .zip without one");
            for (var at = clean.IndexOf('/'); at > 0; at = clean.IndexOf('/', at + 1)) folders.TryAdd(clean[..at], clean);
            if (folder)
            {
                folders.TryAdd(clean, clean);
                continue;
            }
            if (!files.TryAdd(clean, clean))
                throw Refused(files[clean] == clean ? $"it has two files called {Shown(clean)}" : $"{Shown(files[clean])} and {Shown(clean)} in it differ only in capitals, and Windows has one name for both");
            if (clean.StartsWith("__MACOSX/", StringComparison.Ordinal) || Path.GetFileName(clean).ToLowerInvariant() is ".ds_store" or "thumbs.db" or "desktop.ini")
            {
                junk.Add(clean);
                continue;
            }
            try
            {
                using var data = entry.Open();
                var read = data.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
                var (program, script, archive) = KindOf(clean, start.AsSpan(0, read));
                items.Add(new Item(i, clean, entry.Length, entry.Crc32, program, script, archive));
            }
            catch (InvalidDataException) { throw Refused($"{Shown(clean)} in it can't be read: it is damaged, or packed in a way GDIMM doesn't know"); }
        }
        if (files.Keys.FirstOrDefault(folders.ContainsKey) is { } both) throw Refused($"{Shown(both)} is a file and a folder in it");
        if (items.Count == 0) throw Refused("there are no files in it");
        (Items, Junk) = ([.. items.OrderBy(f => f.Path, StringComparer.Ordinal)], junk);
        var inside = items.Where(f => f.Path.Contains('/') || !Import.About(f.Path)).Select(f => f.Path.Contains('/') ? f.Path[..f.Path.IndexOf('/')] : "").Distinct(StringComparer.Ordinal).ToList();
        Outer = inside is [{ Length: > 0 } one] ? one : null;

        foreach (var where in new[] { "manifest.json", Outer + "/manifest.json" })
            if (Described is null && items.FirstOrDefault(f => f.Path == where) is { Size: < 1 << 20 } manifest)
            {
                using var text = new StreamReader(zip.Entries[manifest.Index].Open(), Encoding.UTF8);
                var buffer = new char[manifest.Size];
                Described = ReadDescription(new string(buffer, 0, text.ReadBlock(buffer)));
            }
    }

    /// <summary>What a file is by its name and its beginning.</summary>
    static (string? Program, bool Script, bool Archive) KindOf(string path, ReadOnlySpan<byte> head) => (OffLimits.Program(path, head), OffLimits.MayBeRun(path, head), IsArchive(head));

    static bool IsArchive(ReadOnlySpan<byte> head) =>
        head.StartsWith("PK\u0003\u0004"u8) || head.StartsWith("PK\u0005\u0006"u8) || head.StartsWith("PK\u0007\u0008"u8)      // zip, also an empty one and one in parts
        || head.StartsWith("Rar!"u8) || head.StartsWith("MSCF"u8) || head.StartsWith("BZh"u8) || head.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF])      // rar, cab, bzip2, 7z
        || head.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) || head.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A]) || head.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD])      // gzip, xz, zstd
        || head.Length > 262 && head[257..].StartsWith("ustar"u8);      // tar

    /// <summary>
    /// A character in a name that the player wouldn't see, or that makes them read another name than the one the file gets. Some that show
    /// as nothing belong to how a language or an emoji is written: those count only where they do.
    /// </summary>
    internal static Rune? Unseen(string name)
    {
        var all = name.EnumerateRunes().ToList();
        static bool IsSign(Rune r) => r.Value >= 0x80 && (Rune.IsSymbol(r) || r.Value >= 0x1F000 && Rune.GetUnicodeCategory(r) == UnicodeCategory.OtherNotAssigned);      // an emoji can be newer than this program
        static bool IsJoined(Rune r) => Rune.IsLetter(r) || IsSign(r) || r.Value is 0xFE0E or 0xFE0F || Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
        for (var i = 0; i < all.Count; i++)
        {
            var (rune, before, after) = (all[i], i > 0 ? all[i - 1] : default, i + 1 < all.Count ? all[i + 1] : default);
            var fine = rune.Value switch
            {
                // joins two characters or keeps them apart: Persian, the scripts of India, emoji made of several. In Latin letters it says nothing
                0x200C or 0x200D => IsJoined(before) && IsJoined(after) && (before.Value >= 0x250 || after.Value >= 0x250),
                // as text or as a picture: after what can be either
                0xFE0E or 0xFE0F => before.Value is >= '0' and <= '9' or '#' or '*' or 0x203C or 0x2049 or 0x2139 || IsSign(before),
                >= 0x180B and <= 0x180D => before.Value is >= 0x1820 and <= 0x18AA,      // the forms of a Mongolian letter
                >= 0xE0100 and <= 0xE01EF => before.Value is >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF,      // those of a Chinese character, in Japanese names
                // the flags of Scotland and the like: a black flag, letters that don't show, and their end
                >= 0xE0020 and <= 0xE007F => InFlag(all, i),
                // turns the text around
                0x061C or 0x200E or 0x200F or >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 => false,
                // shows as nothing, or as an empty place
                0x00AD or 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or 0x180E or 0x180F or 0x200B or >= 0x2060 and <= 0x206F or 0x3164 or >= 0xFE00 and <= 0xFE0F or 0xFEFF or 0xFFA0
                    or >= 0xFFF0 and <= 0xFFFB or >= 0x1BCA0 and <= 0x1BCA3 or >= 0x1D173 and <= 0x1D17A or >= 0xE0000 and <= 0xE0FFF => false,
                _ => Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator),
            };
            if (!fine) return rune;
        }
        return null;
    }

    /// <summary>
    /// A name from the zip for the player to read: as it is, with the characters that don't show and that belong there (Unseen). What the import
    /// refuses never gets that far; should a text with such a character come here all the same, it loses it like any other (Manifest.Clean).
    /// </summary>
    public static string Shown(string name, int most = 100)
    {
        if (Unseen(name) is not null || name.Any(char.IsControl)) return Manifest.Clean(name, most);
        name = name.Trim();
        var (shown, length) = (new List<string>(), 0);
        foreach (var rune in name.EnumerateRunes())
        {
            if (length >= most)
            {
                // not in the middle of what belongs together
                while (shown.Count > 0 && Unseen(string.Concat(shown)) is not null) shown.RemoveAt(shown.Count - 1);
                return string.Concat(shown) + "…";
            }
            shown.Add(rune.ToString());
            length += rune.Utf16SequenceLength;
        }
        return name;
    }

    static bool InFlag(List<Rune> all, int at)
    {
        static bool IsTag(Rune r) => r.Value is >= 0xE0020 and <= 0xE007E;
        var (start, end) = (at - 1, at);
        while (start >= 0 && IsTag(all[start])) start--;
        while (end < all.Count && IsTag(all[end])) end++;
        return start >= 0 && all[start].Value == 0x1F3F4 && end < all.Count && all[end].Value == 0xE007F && end > start + 1;
    }

    /// <summary>Thunderstore's manifest.json. Another program's file of that name is none.</summary>
    static (string, string?, string, string?, IReadOnlyList<string>, int)? ReadDescription(string text)
    {
        static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || Str(o, "name") is not { Length: > 0 and <= 128 } name || Str(o, "version_number") is not { } version || !Regex.IsMatch(name, @"^[A-Za-z0-9_]+\z")) return null;
            var home = Str(o, "website_url") is { Length: < 500 } url && Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" ? url : null;
            var needs = (o["dependencies"] as JsonArray ?? []).Select(d => d is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).Distinct().ToList();
            return (name, ModVersion.TryParse(version, out _) ? version : null, Str(o, "description") ?? "", home, [.. needs.Take(MostNeeds)], Math.Max(0, needs.Count - MostNeeds));
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Writes files out of the zip. It has to be the same zip still, and no file may be anything else than the zip said of it:
    /// what was shown to the player is what is written.
    /// </summary>
    internal void Extract(IEnumerable<(Item Item, string To)> files) => Manager.Reading(Name, () =>
    {
        using var stream = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Hashing.Sha256(stream) != Sha256) throw new GdimmException($"{Manifest.Clean(Name)} was changed while it was being imported. Try again.");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var (buffer, head) = (new byte[1 << 16], new byte[Head]);
        foreach (var (item, to) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var input = zip.Entries[item.Index].Open();
            using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var (done, crc) = (0L, 0u);
            for (int n; done <= item.Size && (n = input.Read(buffer, 0, buffer.Length)) > 0; done += n)
            {
                crc = ZipEdit.Crc32(buffer.AsSpan(0, n), crc);
                if (done < Head) buffer.AsSpan(0, (int)Math.Min(n, Head - done)).CopyTo(head.AsSpan((int)done));
                if (done + n <= item.Size) output.Write(buffer, 0, n);
            }
            if (done != item.Size || crc != item.Crc) throw new GdimmException($"{Manifest.Clean(Name)} is damaged: {Shown(item.Path)} in it is not what the zip says it is. Download it again.");
            // the file can have been changed again since it was compared, and a checksum like this one can be made to fit
            if (KindOf(item.Path, head.AsSpan(0, (int)Math.Min(done, Head))) != (item.Program, item.Script, item.Archive))
                throw new GdimmException($"{Manifest.Clean(Name)} was changed while it was being imported: {Shown(item.Path)} in it is another kind of file than what was shown. Try again.");
        }
        return true;
    });

    /// <summary>
    /// What a file's name says: "Team-Name-1.2.3" (Thunderstore), "Name-1234-1-2-3-1699999999" (Nexus: name, number there, version, time),
    /// "Name-1.2.3", "Name_v2". A version is only taken where it is clearly one.
    /// </summary>
    public static (string Name, string? Version) ReadName(string file)
    {
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"\s*\(\d{1,3}\)$", "").Trim();
        if (Regex.Match(stem, @"^(.+?)-\d{1,7}-(\d{1,5}(?:-\d{1,5}){0,3})-\d{9,11}$") is { Success: true } nexus) return (Words(nexus.Groups[1].Value), nexus.Groups[2].Value.Replace('-', '.'));
        if (Regex.Match(stem, @"^(.+?)[-_ ]+(?:v(\d{1,9}(?:\.\d{1,9}){0,3})|(\d{1,9}(?:\.\d{1,9}){1,3}))$", RegexOptions.IgnoreCase) is { Success: true } plain) return (Words(plain.Groups[1].Value), plain.Groups[2].Value + plain.Groups[3].Value);
        return (Words(stem), null);
    }

    internal static string Words(string name) => Manifest.Clean(name.Replace('_', ' '));
}

/// <summary>What the player has chosen about a zip. Null and false: as the zip and the game say.</summary>
public sealed record ImportChoices
{
    /// <summary>A way to lay it out: the kind of a loader's rules, "mirror", or a folder like "{game}/Mods".</summary>
    public string? Way { get; init; }
    /// <summary>With a folder: what is in the zip's one outer folder goes there, without that folder.</summary>
    public bool WithoutOuter { get; init; }
    public string? Name { get; init; }
    public string? Version { get; init; }
    public string? Id { get; init; }
    /// <summary>Friends needn't have it. Nothing in a zip says so, and to take it for needed is the error that only costs a question.</summary>
    public bool OnlyMe { get; init; }
    /// <summary>The mods it names don't have to be there. (Its loader does.)</summary>
    public bool WithoutNeeds { get; init; }
    public ThunderstorePackage? From { get; init; }
}

/// <summary>One way to lay a zip out.</summary>
/// <param name="Id">what stands in the package, and what chooses it</param>
public sealed record ImportWay(string Id, string Label)
{
    internal Package? Loader { get; init; }
    internal ImportRules? Rules { get; init; }
}

/// <summary>What importing a zip would make, worked out without writing anything. Make does it.</summary>
public sealed class Import
{
    public const string IdPrefix = "imported.";
    public const string Mirror = "mirror";

    /// <param name="Base">the folder that the rule, or the player, names: for telling where things go</param>
    public sealed record Placed(ForeignZip.Item Item, TargetPath To, string Base, CopyMode Mode);

    /// <param name="Have">the version in the list; null when it isn't there</param>
    public sealed record Need(string Id, string Name, string? AtLeast, ModVersion? Have);

    public ForeignZip Zip { get; }
    public GameInfo Game { get; }
    public string Id { get; }
    public string Name { get; }
    /// <summary>Null when nothing says it and the player has to.</summary>
    public ModVersion? Version { get; }
    /// <summary>The ways there are, besides a folder that the player names.</summary>
    public IReadOnlyList<ImportWay> Ways { get; }
    /// <summary>The one that is used; null when the player has to say where it goes.</summary>
    public ImportWay? Way { get; }
    public IReadOnlyList<Placed> Files { get; } = [];
    public IReadOnlyList<(string Path, string Why)> Left { get; } = [];
    public IReadOnlyList<string> Programs { get; } = [];
    /// <summary>Scripts and the like, which are no programs by themselves, and which the game or its loader may run.</summary>
    public IReadOnlyList<string> Scripts { get; } = [];
    /// <summary>Archives among its files: what is in them isn't known.</summary>
    public IReadOnlyList<string> Archives { get; } = [];
    /// <summary>Nothing of it is known to be code, or could hide some.</summary>
    public bool NoCodeFound => Programs.Count + Scripts.Count + Archives.Count == 0;
    public IReadOnlyList<Need> Needs { get; } = [];
    /// <summary>What it says it needs, where that names no package.</summary>
    public IReadOnlyList<string> NotUnderstood { get; } = [];
    /// <summary>Why it can't be made like this, as a sentence; null when it can, or when only the way is missing.</summary>
    public string? Problem { get; }
    /// <summary>What it is and what it would do, a sentence each; Warn for what somebody should think about.</summary>
    public IReadOnlyList<(string Text, bool Warn)> Lines { get; } = [];
    public JsonObject Json { get; } = [];

    // ---- names

    /// <summary>A name as a part of an id: a-z, 0-9, _ and single hyphens. A name that has none of those becomes a number made from it.</summary>
    public static string Slug(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9_]+", "-").Trim('-');
        return slug.Trim('_').Length > 0 ? slug : "x" + Hashing.Sha256Text(name)[..8];
    }

    static string Fit(string text, int most) => text.Length <= most ? text : text[..(most - 9)].TrimEnd('-') + "-" + Hashing.Sha256Text(text)[..8];

    /// <summary>imported.GAME.NAME: no maker's mod begins like that (Package.Pack, CheckAdded), so an import never takes the place of one.</summary>
    public static string IdFor(string game, string slug)
    {
        game = Fit(game, 24);
        return IdPrefix + game + "." + Fit(slug, 64 - IdPrefix.Length - game.Length - 1);
    }

    /// <summary>
    /// A file with an import's id is only added when it is what importing makes, as friends send it to each other: copy steps and
    /// nothing that reaches further than its own files. Else anybody could take the id that a zip from Thunderstore will get.
    /// </summary>
    internal static void CheckAdded(Package package)
    {
        var m = package.Manifest;
        if (!m.Id.StartsWith(IdPrefix, StringComparison.Ordinal)) return;
        string[] made = ["format", "id", "name", "version", "authors", "description", "game", "multiplayer", "homepage", "requires", "install", "imported"];      // as Describe writes them
        var why = RuleOf(package) is null ? "doesn't say what it was imported from"
            : m.Install.Any(op => op is not CopyOp { When: null, Executable: false, Order: null, Expect.Count: 0 }) ? "has other steps than plain copies"
            : package.Signatures.Signed ? "is signed"
            : m.Json.Where(k => k.Value is not null && !made.Contains(k.Key) && KnownKeys.InMod(k.Key)).Select(k => $"has \"{k.Key}\"").FirstOrDefault();
        if (why is not null) throw new GdimmException($"{Manifest.Clean(package.Label)} can't be added: its id, '{m.Id}', is one of those that are for zips a manager imported, and this file {why}, which an imported zip never does.");
    }

    static string GamePart(GameRef game) => game.Key[(game.Key.IndexOf(':') + 1)..];

    /// <summary>Whether a mod in the list was imported from this package on Thunderstore.</summary>
    internal static bool IsFrom(string id, ThunderstorePackage package) =>
        id.StartsWith(IdPrefix, StringComparison.Ordinal) && id.LastIndexOf('.') is var at && at >= IdPrefix.Length && id == IdFor(id[IdPrefix.Length..at], package.Slug);

    /// <summary>A text or picture about the mod, at the top of the zip: no part of it, and every other zip has one of the same name.</summary>
    internal static bool About(string path) => path.ToLowerInvariant() is "manifest.json" or "icon.png"
        || Regex.IsMatch(path, @"^(read[ _-]?me|change[ _-]?log|licen[cs]es?|copying|credits|install(ation)?([ _-]instructions)?)([ ._-][^/]*)?$", RegexOptions.IgnoreCase) && Path.GetExtension(path).ToLowerInvariant() is "" or ".txt" or ".md" or ".rtf" or ".pdf" or ".html";

    static readonly Regex Dependency = new(@"^([A-Za-z0-9_.-]{1,64}-[A-Za-z0-9_]{1,128})-(\d{1,9}(?:\.\d{1,9}){1,3})\z");

    /// <summary>The game in the list that a package on Thunderstore is for: the one of a mod that was imported from it, or that a loader mod names the community of.</summary>
    public static GameInfo? GameFor(Manager manager, ThunderstorePackage package)
    {
        var keys = manager.Library().Where(p => IsFrom(p.Manifest.Id, package)).Concat(manager.Library().Where(p => p.Manifest.Imports.Any(i => i.Community is { } c && package.Communities.Contains(c, StringComparer.OrdinalIgnoreCase))))
            .Select(p => manager.Canon(p.Manifest.Game.Key)).Distinct().ToList();
        return keys.Count == 1 ? manager.Game(keys[0]) : null;
    }

    // ---- working it out

    readonly CancellationToken _cancel;

    /// <param name="cancel">for the window, which works it out anew at every change: a loader's rules and a zip can make it take a while</param>
    public Import(Manager manager, GameInfo game, ForeignZip zip, ImportChoices choices, CancellationToken cancel = default)
    {
        (Zip, Game, _cancel) = (zip, game, cancel);
        var mods = manager.ModsFor(game.Game.Key);

        // who it is
        var file = ForeignZip.ReadName(zip.Name);
        var (team, called) = (choices.From?.Team, choices.From?.Name ?? zip.Described?.Name);
        var said = zip.Described?.Version ?? file.Version;
        // "Team-Name-1.2.3.zip", as Thunderstore names its downloads: the zip itself doesn't say whose it is
        if (team is null && called is not null && Regex.Match(Regex.Replace(Path.GetFileNameWithoutExtension(zip.Name), @"\s*\(\d{1,3}\)$", ""), $@"^([A-Za-z0-9_.-]{{1,64}})-{called}-[\d.]+$") is { Success: true } whose) team = whose.Groups[1].Value;
        Name = choices.Name is { } chosen && Manifest.Clean(chosen) is { Length: > 0 } own ? own : called is not null ? ForeignZip.Words(called) : file.Name.Length > 0 ? file.Name : "Imported mod";
        var slug = Slug(called is null ? Name : team is null ? called : team + "-" + called);
        if (choices.Id is { } id)
        {
            slug = id.StartsWith(IdPrefix, StringComparison.Ordinal) ? id[(id.LastIndexOf('.') + 1)..] : id;
            if (slug != Slug(slug) || slug.Length > 64) throw new GdimmException($"'{id}': the id of an imported mod is {IdFor(GamePart(game.Game), "NAME")}, and NAME has only a-z 0-9 _ and single hyphens.");
        }
        Id = IdFor(GamePart(game.Game), slug);
        slug = Id[(Id.LastIndexOf('.') + 1)..];
        if (choices.Version is { } typed ? typed.Trim().Length > 0 : said is not null)
        {
            if (ModVersion.TryParse(choices.Version ?? said, out var version)) Version = version;
            else Problem = $"“{Manifest.Clean(choices.Version ?? said!)}” is not a version: use numbers like 1.2.0.";
        }
        else Problem = "The zip doesn't say which version it is. Say it yourself, as where you got it from does: numbers like 1.2.0.";

        // where it goes
        var needs = zip.Described?.Needs ?? [];
        Ways = FindWays(mods, needs);
        var before = mods.FirstOrDefault(m => m.Manifest.Id == Id);
        Way = Choose(choices.Way, before, needs, out var lastTime);
        if (Way is null) return;
        string? problem = null;
        (Files, Left) = Way.Rules is { } rules ? Place(rules, slug, ref problem) : Place(Way, choices.WithoutOuter || lastTime && WasWithoutOuter(before!), ref problem);
        Problem ??= problem ?? (Files.Count == 0 ? "Nothing of it would go into the game." : CantGo(manager));
        IReadOnlyList<string> Which(Func<ForeignZip.Item, bool> which) => [.. Files.Where(f => which(f.Item)).Select(f => f.To.Rel[(f.To.Rel.LastIndexOf('/') + 1)..])];
        (Programs, Scripts, Archives) = (Which(i => i is { Program: not null, Script: false }), Which(i => i.Script), Which(i => i.Archive));

        // what it needs: the same for everybody who imports this zip, whatever they have
        var (list, unclear) = (new SortedDictionary<string, Need>(StringComparer.Ordinal), new List<string>());
        void Needed(string modId, string name, string? atLeast)
        {
            if (modId == Id || list.TryGetValue(modId, out var there) && (atLeast is null || there.AtLeast is null || ModVersion.Parse(there.AtLeast) >= ModVersion.Parse(atLeast))) return;
            var have = mods.FirstOrDefault(m => m.Manifest.Id == modId)?.Manifest;
            list[modId] = new Need(modId, have?.Name ?? name, atLeast, have?.Version);
        }
        if (Way.Loader is { } loader) Needed(loader.Manifest.Id, loader.Manifest.Name, null);
        foreach (var need in needs)
        {
            if (Dependency.Match(need) is not { Success: true } parts) unclear.Add(Manifest.Clean(need));
            else if (LoaderFor(mods, parts.Groups[1].Value) is { } instead) Needed(instead.Manifest.Id, instead.Manifest.Name, null);      // the numbers of a loader's package aren't the loader mod's
            else if (!choices.WithoutNeeds) Needed(IdFor(GamePart(game.Game), Slug(parts.Groups[1].Value)), parts.Groups[1].Value, parts.Groups[2].Value);
        }
        (Needs, NotUnderstood) = ([.. list.Values], unclear);

        Json = Describe(team, choices);
        Lines = [.. Tell(manager, mods, before, team, lastTime)];
    }

    /// <summary>One after the other, for as long as anybody waits for it.</summary>
    IEnumerable<T> Each<T>(IEnumerable<T> all)
    {
        foreach (var one in all)
        {
            _cancel.ThrowIfCancellationRequested();
            yield return one;
        }
    }

    /// <summary>The loader mod that is there instead of a package on Thunderstore ("TEAM-NAME").</summary>
    static Package? LoaderFor(IReadOnlyList<Package> mods, string package) =>
        mods.Where(m => m.Manifest.Imports.Any(i => i.StandsFor.Any(s => ImportPattern.Match(s, package) is not null))).MinBy(m => m.Manifest.Id, StringComparer.Ordinal);

    List<ImportWay> FindWays(IReadOnlyList<Package> mods, IReadOnlyList<string> needs)
    {
        var ways = new List<(ImportWay Way, bool Named)>();
        foreach (var mod in mods.Where(m => m.Manifest.Id != Id).OrderBy(m => m.Manifest.Id, StringComparer.Ordinal))
            foreach (var rules in mod.Manifest.Imports)
            {
                if (rules.WhenHas.Count > 0 && !Each(Zip.Items).Any(f => rules.WhenHas.Any(p => ImportPattern.Match(p, f.Path) is not null))) continue;
                string? unused = null;
                if (Place(rules, "x", ref unused).Files.Count == 0) continue;
                var named = needs.Any(n => Dependency.Match(n) is { Success: true } d && rules.StandsFor.Any(s => ImportPattern.Match(s, d.Groups[1].Value) is not null));
                ways.Add((new ImportWay($"{rules.Kind}@{mod.Manifest.Id}", $"As {mod.Manifest.Name} says ({rules.Kind})") { Loader = mod, Rules = rules }, named));
            }
        // a loader that the zip names itself: what others would make of it doesn't count
        if (ways.Any(w => w.Named)) ways.RemoveAll(w => !w.Named);
        var all = ways.Select(w => w.Way).ToList();
        if (LooksLikeGame() is not null) all.Add(new ImportWay(Mirror, "Into the game's own folders, as in the zip"));
        return all;
    }

    /// <summary>Whether what is at the zip's top, or in its one outer folder, is what the game's folder has. The part of the paths that isn't the game's, or null when it is something else.</summary>
    string? LooksLikeGame()
    {
        if (Game.Context is not { } ctx) return null;
        foreach (var outer in Zip.Outer is { } one ? new[] { "", one + "/" } : [""])
        {
            var paths = Zip.Items.Where(f => !About(f.Path)).Select(f => f.Path[outer.Length..]).Where(p => !About(p)).ToList();
            var folders = paths.Where(p => p.Contains('/')).Select(p => p[..p.IndexOf('/')]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (folders.Any(f => !Directory.Exists(GameContext.ResolveIn(ctx.GameDir, f)))) continue;
            // files alone say little: each of them has to be one that the game has
            if (folders.Count > 0 || paths.Count > 0 && paths.All(f => File.Exists(GameContext.ResolveIn(ctx.GameDir, f)))) return outer;
        }
        return null;
    }

    ImportWay? Choose(string? wanted, Package? before, IReadOnlyList<string> needs, out bool lastTime)
    {
        lastTime = false;
        if (wanted is not null)
        {
            if (!wanted.StartsWith('{'))
            {
                var fitting = Ways.Where(w => w.Id == wanted || w.Rules?.Kind == wanted).ToList();
                return fitting.Count == 1 ? fitting[0] : throw new GdimmException(fitting.Count > 1 ? $"Several mods say where '{wanted}' zips go: say {string.Join(" or ", fitting.Select(w => w.Id))}."
                    : $"{Manifest.Clean(Zip.Name)} can't be laid out as '{Manifest.Clean(wanted)}'. {(Ways.Count == 0 ? "Name the folder it goes into, like {game}/Mods." : $"It can be: {string.Join(", ", Ways.Select(w => w.Id))}, or a folder like {{game}}/Mods.")}");
            }
            return Into(wanted);
        }
        // a loader's rules go before the game's folders, which the loader's own are among
        var loaders = Ways.Where(w => w.Rules is not null).ToList();
        if (loaders.Count == 1) return loaders[0];
        if (loaders.Count > 1) return null;
        if (Ways.Count > 0) return Ways[0];
        if (before is null || RuleOf(before) is not { } rule || !rule.StartsWith("into:{", StringComparison.Ordinal)) return null;
        lastTime = true;
        try { return Into(rule[5..].Replace(OuterLeft, "", StringComparison.Ordinal)); }
        catch (GdimmException) { return null; }
    }

    const string OuterLeft = " without its outer folder";

    static ImportWay Into(string folder)
    {
        var to = TargetPath.Parse(folder.Trim(), allowRootItself: true);
        return new ImportWay("into:" + (to.Rel.Length == 0 ? "{" + to.Root + "}" : to.ToString()), "Into " + (to.Rel.Length == 0 ? "{" + to.Root + "}" : to.ToString()));
    }

    static string? RuleOf(Package package) => (package.Manifest.Json["imported"] as JsonObject)?["rule"] is JsonValue v && v.TryGetValue<string>(out var rule) ? rule : null;
    static bool WasWithoutOuter(Package package) => RuleOf(package)?.EndsWith(OuterLeft, StringComparison.Ordinal) == true;

    // ---- laying it out

    (IReadOnlyList<Placed> Files, IReadOnlyList<(string, string)> Left) Place(ImportRules rules, string slug, ref string? problem)
    {
        // the outer folder is no part of the layout, unless the rules speak of it
        var outer = Zip.Outer is { } one && !Each(Zip.Items).Any(f => rules.Rules.Any(r => r.From.Any(p => ImportPattern.Anchored(p) && ImportPattern.Match(p, f.Path) is not null))) ? one + "/" : "";
        return Lay(f =>
        {
            var path = f.Path.StartsWith(outer, StringComparison.Ordinal) ? f.Path[outer.Length..] : f.Path;
            if (rules.Ignore.Any(p => ImportPattern.Match(p, path) is not null)) return (null, "", default, "the loader's rules leave it out");
            foreach (var rule in rules.Rules)
                foreach (var from in rule.From)
                    if (ImportPattern.Match(from, path) is { } rest)
                    {
                        var to = TargetPath.Parse($"{{{rule.To.Root}}}/{rule.To.Rel.Replace("{name}", slug)}", allowRootItself: true);
                        return (to.Combine(rest), to.ToString().TrimEnd('/'), rule.Mode, "");
                    }
            return (null, "", default, "no rule of the loader says where it goes");
        }, ref problem);
    }

    (IReadOnlyList<Placed> Files, IReadOnlyList<(string, string)> Left) Place(ImportWay way, bool withoutOuter, ref string? problem)
    {
        var outer = way.Id == Mirror ? LooksLikeGame()! : withoutOuter && Zip.Outer is { } one ? one + "/" : "";
        var into = way.Id == Mirror ? new TargetPath("game", "") : TargetPath.Parse(way.Id["into:".Length..], allowRootItself: true);
        return Lay(f =>
        {
            var path = f.Path.StartsWith(outer, StringComparison.Ordinal) ? f.Path[outer.Length..] : f.Path;
            if (About(f.Path) || About(path)) return (null, "", default, "it is about the mod, and no part of it");
            var to = into.Combine(path);
            return (to, way.Id == Mirror && path.Contains('/') ? "{game}/" + path[..path.IndexOf('/')] : into.ToString().TrimEnd('/'), CopyMode.Replace, "");
        }, ref problem);
    }

    (IReadOnlyList<Placed> Files, IReadOnlyList<(string, string)> Left) Lay(Func<ForeignZip.Item, (TargetPath? To, string Base, CopyMode Mode, string Why)> where, ref string? problem)
    {
        var (files, left) = (new Dictionary<string, Placed>(StringComparer.Ordinal), new List<(string, string)>());
        foreach (var name in Zip.Junk) left.Add((name, "a system put it there"));
        foreach (var item in Each(Zip.Items))
        {
            var (to, start, mode, why) = where(item);
            if (to is null)
            {
                left.Add((item.Path, why));
                continue;
            }
            PathRules.Normalize(to.Rel, to.ToString());
            if (OffLimits.Why(to) is { } not) left.Add((item.Path, $"{to} is off limits to mods: {not}"));
            else if (to.Root != "game" && item.Program is { } program) left.Add((item.Path, $"it is {program}, and mods can put programs only into the game's folder"));
            else if (to.Rel.Split('/').Any(p => p.StartsWith('.'))) left.Add((item.Path, "a mod has no files or folders whose names begin with a dot"));
            else if (files.TryAdd(to.Key, new Placed(item, to, start, mode))) { }
            else if (files[to.Key].Item is var other && (other.Size, other.Crc) == (item.Size, item.Crc)) left.Add((item.Path, $"it is the same as {other.Path}"));
            else problem ??= $"{ForeignZip.Shown(files[to.Key].Item.Path)} and {ForeignZip.Shown(item.Path)} in the zip are different files, and both would become {ForeignZip.Shown(to.ToString())}. Choose another way to lay it out, or ask its maker.";
        }
        foreach (var placed in files.Values)
            for (var at = placed.To.Key.IndexOf('/'); at > 0; at = placed.To.Key.IndexOf('/', at + 1))
                if (files.ContainsKey(placed.To.Key[..at])) problem ??= $"{ForeignZip.Shown(placed.To.ToString()[..(at + 2)])} would be a file and a folder.";
        return ([.. files.Values.OrderBy(f => f.To.ToString(), StringComparer.Ordinal)], left);
    }

    /// <summary>What applying would refuse on this PC, said now. (The Planner looks at every file again, each time.)</summary>
    string? CantGo(Manager manager)
    {
        if (Game.Context is not { } ctx) return null;
        var limits = new OffLimits(ctx, manager.Home);
        foreach (var to in Files.DistinctBy(f => f.To.Key[..Math.Max(0, f.To.Key.LastIndexOf('/'))]).Select(f => f.To))
        {
            try
            {
                if (limits.Why(ctx.Resolve(to)) is { } why) return $"{ForeignZip.Shown(to.ToString())} is off limits to mods: {why}.";
            }
            catch (GdimmException e) { return e.Message; }
        }
        return null;
    }

    // ---- what comes of it

    JsonObject Describe(string? team, ImportChoices choices)
    {
        // everybody who imports the same zip in the same way gets the same text here. The build id comes from the id, the game, who needs
        // it, what it needs, the steps and the files, so what this PC calls the game doesn't count
        var game = new JsonObject();
        if (Game.Game.SteamAppId is { } app) game["steam_appid"] = app;
        else game["id"] = GamePart(Game.Game);
        game["name"] = Game.Game.Name;
        game["probe"] = new JsonArray([.. Game.Game.Probe.Select(p => (JsonNode)p)]);
        if (Game.Game.LookIn.Count > 0) game["look_in"] = new JsonArray([.. Game.Game.LookIn.Select(p => (JsonNode)p)]);
        var from = Manifest.Clean(Zip.Name);
        var about = Manifest.Clean(Zip.Described?.Description ?? "", 250);
        var json = new JsonObject
        {
            ["format"] = ManagerInfo.Format, ["id"] = Id, ["name"] = Name, ["version"] = Version?.ToString() ?? "",
            // without the file's name: that is another one for every version, and would read as another maker
            ["authors"] = new JsonArray(team is null ? "unknown (imported from a zip)" : team),
            ["description"] = (about.Length > 0 ? about.TrimEnd() + "\n\n" : "") + $"Imported from {from}{(choices.From is null ? "" : $", from {choices.From.Page}")}.",
            ["game"] = game, ["multiplayer"] = choices.OnlyMe ? "local" : "everyone",
        };
        if ((Zip.Described?.Homepage ?? choices.From?.Page) is { } home) json["homepage"] = home;
        if (Needs.Count > 0) json["requires"] = new JsonArray([.. Needs.Select(n => n.AtLeast is null ? (JsonNode)n.Id : new JsonObject { ["id"] = n.Id, ["version"] = ">=" + n.AtLeast })]);
        json["install"] = new JsonArray([.. Files.GroupBy(f => (f.Mode, f.To.Root)).OrderBy(g => g.Key.Mode).ThenBy(g => g.Key.Root, StringComparer.Ordinal).Select(g =>
        {
            var step = new JsonObject { ["op"] = "copy", ["from"] = FolderFor(g.Key.Mode, g.Key.Root), ["to"] = "{" + g.Key.Root + "}" };
            if (g.Key.Mode != CopyMode.Replace) step["mode"] = Word(g.Key.Mode);
            return (JsonNode)step;
        })]);
        var rule = Way!.Loader is { } loader ? $"{Way.Id} {loader.ContentId}" : Way.Id + (choices.WithoutOuter && Way.Id != Mirror && Zip.Outer is not null ? OuterLeft : "");
        json["imported"] = new JsonObject { ["file"] = from, ["from_sha256"] = Zip.Sha256, ["rule"] = rule };
        return json;
    }

    static string Word(CopyMode mode) => mode switch { CopyMode.Config => "config", CopyMode.New => "new", _ => "files" };
    static string FolderFor(CopyMode mode, string root) => Word(mode) + "/" + root;

    static string Names(IEnumerable<string> names, int most = 6)
    {
        var all = names.Select(n => ForeignZip.Shown(n)).ToList();
        return string.Join(", ", all.Take(most)) + (all.Count > most ? $" and {all.Count - most} more" : "");
    }

    static string Count(int files) => files == 1 ? "1 file" : $"{files} files";

    IEnumerable<(string, bool)> Tell(Manager manager, IReadOnlyList<Package> mods, Package? before, string? team, bool lastTime)
    {
        yield return (Way!.Rules is not null ? $"Laid out as “{Way.Loader!.Manifest.Name}” says for {Way.Rules.Kind} zips."
            : Way.Id == Mirror ? "Laid out like the game's own folder." : $"Goes {char.ToLowerInvariant(Way.Label[0])}{Way.Label[1..]}, {(lastTime ? "as the version you have did" : "as you chose")}.", false);
        foreach (var group in Files.GroupBy(f => (f.Base, f.Mode)).OrderBy(g => g.Key.Base, StringComparer.Ordinal))
            yield return ($"{Count(group.Count())} ({ByteSize.Of(group.Sum(f => f.Item.Size))}) into {ForeignZip.Shown(group.Key.Base)}{(group.Key.Mode == CopyMode.Config ? ", where a file that is there already stays as it is" : "")}: {Names(group.Select(f => f.To.ToString()[group.Key.Base.Length..].TrimStart('/')), 4)}", false);
        if (Programs.Count > 0) yield return ($"Contains program code that will run with the game: {Names(Programs, 8)}. It can do anything you can do on this PC, so add it only if you trust where it came from.", true);
        if (Scripts.Count > 0) yield return ($"Contains scripts or code the game's loader may run: {Names(Scripts, 8)}.{(Programs.Count > 0 ? "" : " When they are run, they can do anything you can do on this PC, so add them only if you trust where they came from.")}", true);
        if (Archives.Count > 0) yield return ($"{(Archives.Count == 1 ? "1 file is an archive itself, and wasn't" : $"{Archives.Count} files are archives themselves, and weren't")} looked into: {Names(Archives, 4)}. There can be programs or scripts in {(Archives.Count == 1 ? "it" : "them")}.", true);
        if (NoCodeFound) yield return ("No programs or scripts of a known kind were found. A game or its loader can still treat other files as code.", false);
        if (Zip.Items.Any(f => f.Path.EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase)))
            yield return ("It has an installer with choices (FOMOD), which GDIMM doesn't read: this puts in all of its files, also those that are meant as alternatives. Better unpack it, and pack only what you want.", true);
        foreach (var group in Left.GroupBy(l => l.Why)) yield return ($"Left out: {Names(group.Select(l => l.Path))} ({ForeignZip.Shown(group.Key, 300)}).", false);

        // whose files it puts itself in the place of
        var mine = Files.Where(f => f.Mode != CopyMode.Config).ToDictionary(f => f.To.Key);
        var theirs = new List<(string Mod, string File)>();
        foreach (var mod in Each(mods.Where(m => m.Manifest.Id != Id)))
            foreach (var copy in mod.Manifest.Install.OfType<CopyOp>())
                foreach (var (_, relative) in mod.Expand(copy.From))
                    if (mine.TryGetValue((relative.Length == 0 ? copy.To : copy.To.Combine(relative)).Key, out var same)) theirs.Add((mod.Manifest.Name, same.To.ToString()));
        if (Game.Context is { } ctx)
        {
            IReadOnlyDictionary<string, FileEntry> placed = new Dictionary<string, FileEntry>();
            try { placed = manager.State(ctx).Files; }
            catch (GdimmException) { }      // applying says so
            var there = Each(mine.Values).Where(f =>
            {
                if (placed.TryGetValue(f.To.Key, out var entry)) return entry.Original is not null;
                try { return File.Exists(ctx.Resolve(f.To)); }
                catch (GdimmException) { return false; }
            }).Select(f => f.To.ToString()).ToList();
            if (there.Count > 0) yield return ($"Takes the place of {Count(there.Count)} that the game has now: {Names(there, 4)}. What was there is kept, and comes back when it is switched off.", false);
        }
        foreach (var group in theirs.Distinct().GroupBy(t => t.Mod))
            yield return ($"“{group.Key}” brings {(group.Count() == 1 ? "a file" : Count(group.Count()))} of the same name ({Names(group.Select(g => g.File), 3)}). When both are on and they differ, you are asked whose is used.", false);

        foreach (var need in Needs)
        {
            var wants = $"Needs {Manifest.Clean(need.Name)}{(need.AtLeast is null ? "" : $" {need.AtLeast} or newer")}";
            yield return need.Have is null ? ($"{wants}, which isn't in your list as an import. Import that too, or it can't be applied.", true)
                : need.AtLeast is not null && need.Have < ModVersion.Parse(need.AtLeast) ? ($"{wants}, and you have {need.Have}. Import the newer one too, or it can't be applied.", true)
                : ($"{wants}, which you have.", false);
        }
        if (NotUnderstood.Count > 0) yield return ($"Says it also needs: {Names(NotUnderstood)}. GDIMM doesn't know what that is.", true);
        if (Zip.Described is { MoreNeeds: > 0 and var more }) yield return ($"Names {more} more mods that it needs, beyond the first {Zip.Described.Value.Needs.Count}. Those were left out.", true);
        if (Zip.Described is not null && team is null) yield return ("The zip doesn't say whose package on Thunderstore it is, so another import that needs it won't recognise it.", false);

        if (before is null) yield break;
        var (old, oldScripts) = ProgramsOf(before);
        yield return ($"Counts as another version of “{Manifest.Clean(before.Manifest.Name)}”: you have {(before.Manifest.Version.Equals(Version) ? "this same version number already, and this takes its place" : before.Manifest.Version)}.", false);
        if (old.Count == 0 && Programs.Count > 0) yield return ($"New: {before.Manifest.Version} had no program code, and this has.", true);
        else if (old.Count > 0 && Programs.Count == 0) yield return ($"{before.Manifest.Version} had programs, and this has none.", false);
        else if (Programs.Except(old, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } programs) yield return ($"Programs that {before.Manifest.Version} didn't have: {Names(programs)}.", false);
        if (Scripts.Except(oldScripts, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } scripts) yield return ($"Scripts that {before.Manifest.Version} didn't have: {Names(scripts)}.", old.Count + oldScripts.Count == 0);
        static string Top(TargetPath to) => "{" + to.Root + "}/" + string.Join('/', to.Rel.Split('/')[..^1].Take(2));
        var places = before.Manifest.Install.OfType<CopyOp>().SelectMany(c => before.Expand(c.From).Select(f => Top(f.Relative.Length == 0 ? c.To : c.To.Combine(f.Relative)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Files.Select(f => Top(f.To)).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !places.Contains(p)).ToList() is { Count: > 0 } elsewhere) yield return ($"Puts files where {before.Manifest.Version} had none: {Names(elsewhere)}.", false);
    }

    /// <summary>The names of the programs and the scripts in a package that is in the list.</summary>
    (IReadOnlyList<string> Programs, IReadOnlyList<string> Scripts) ProgramsOf(Package package)
    {
        var key = package.Location + package.ContentId;
        if (Zip.KnownPrograms.TryGetValue(key, out var known)) return known;
        using var open = Package.KeepOpen([package]);
        var (programs, scripts) = (new List<string>(), new List<string>());
        var start = new byte[OffLimits.Head];
        foreach (var file in Each(package.Files.Keys))
        {
            using var data = package.OpenFile(file);
            var head = start.AsSpan(0, data.ReadAtLeast(start, start.Length, throwOnEndOfStream: false));
            if (OffLimits.MayBeRun(file, head)) scripts.Add(file[(file.LastIndexOf('/') + 1)..]);
            else if (OffLimits.Program(file, head) is not null) programs.Add(file[(file.LastIndexOf('/') + 1)..]);
        }
        return Zip.KnownPrograms[key] = (programs, scripts);
    }

    /// <summary>All of it as text, for the command line.</summary>
    public string Text() => $"{Name} {Version}  ({Id}) for {Game.Game.Name}\n" + string.Concat(Lines.Select(l => $"  {(l.Warn ? "! " : "")}{l.Text}\n"))
        + (Json["multiplayer"]?.ToString() == "everyone" ? "  Counts as a mod that everyone you play with needs. If that isn't so: --only-me\n" : "")
        + (Needs.Any(n => n is { AtLeast: not null, Have: null }) ? "  To leave out what it needs, when you have it some other way: --without-needs\n" : "");

    /// <summary>For whoever has to say where it goes: what is at the top of the zip, and the game's own folders.</summary>
    public (IReadOnlyList<string> InZip, IReadOnlyList<string> InGame) ToChoose()
    {
        var inZip = new List<string>();
        foreach (var top in Zip.Items.GroupBy(f => f.Path.Contains('/') ? f.Path[..f.Path.IndexOf('/')] : ""))
            if (top.Key.Length == 0) inZip.AddRange(top.Select(f => ForeignZip.Shown(f.Path)));
            else
            {
                inZip.Add($"{ForeignZip.Shown(top.Key)}/  ({Count(top.Count())})");
                inZip.AddRange(top.Select(f => f.Path[(top.Key.Length + 1)..]).Select(p => p.Contains('/') ? p[..(p.IndexOf('/') + 1)] : p).Distinct().Take(12).Select(p => "    " + ForeignZip.Shown(p)));
            }
        string[] folders = [];
        try { folders = Game.Context is { } ctx ? [.. Directory.EnumerateDirectories(ctx.GameDir).Select(d => Path.GetFileName(d)).Where(n => !n.StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (inZip, ["{game}", .. folders.Select(f => "{game}/" + f)]);
    }

    /// <summary>Makes the .gdimod in a folder that is thrown away afterwards (FromAddress.Landing). Adding it is done like with any other.</summary>
    public string Make(string folder)
    {
        if (Way is null) throw new GdimmException("Say first where it goes.");
        if (Problem is not null) throw new GdimmException(Problem);
        var work = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            Zip.Extract(Files.Select(f => (f.Item, Path.Combine(work, Path.Combine((FolderFor(f.Mode, f.To.Root) + "/" + f.To.Rel).Split('/'))))));
            System.IO.File.WriteAllText(Path.Combine(work, "mod.json"), ManifestText());
            var made = Path.Combine(folder, $"{Id} {Version}{ManagerInfo.PackageExtension}");
            Package.Pack(work, made, imported: true);
            return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"Couldn't unpack {Manifest.Clean(Zip.Name)}: {e.Message}"); }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public string ManifestText() => Json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
}
