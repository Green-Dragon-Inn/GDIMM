using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Gdimm.Core;

public static class BytePatcher
{
    public sealed record Compiled(byte[] Pattern, bool[] PatternWild, byte[] Replace, bool[] ReplaceKeep);

    static (byte[] Bytes, bool[] Wild) ParsePattern(string text)
    {
        var tokens = text.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1 && tokens[0].Length > 2)
        {
            // "0f84??00" without spaces
            var joined = tokens[0];
            if (joined.Length % 2 != 0) throw new GdimmException($"'{text}' has an odd number of digits");
            tokens = Enumerable.Range(0, joined.Length / 2).Select(i => joined.Substring(i * 2, 2)).ToArray();
        }
        var bytes = new byte[tokens.Length];
        var wild = new bool[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i] is "??" or "?") wild[i] = true;
            else if (tokens[i].Length == 2 && Uri.IsHexDigit(tokens[i][0]) && Uri.IsHexDigit(tokens[i][1])) bytes[i] = Convert.ToByte(tokens[i], 16);
            else throw new GdimmException($"'{text}': '{tokens[i]}' is neither a hex byte nor ??");
        }
        return (bytes, wild);
    }

    public static Compiled Compile(FindPatch patch)
    {
        var (pattern, wild) = ParsePattern(patch.Pattern);
        var (replace, keep) = ParsePattern(patch.Replace);
        if (pattern.Length == 0) throw new GdimmException("the pattern is empty");
        if (pattern.Length != replace.Length) throw new GdimmException("pattern and replace must have the same number of bytes");
        if (wild.Count(w => !w) < 4) throw new GdimmException("the pattern needs at least 4 fixed bytes, or it would match almost anywhere");
        if (patch.Occurrences < 1) throw new GdimmException("occurrences must be 1 or more");
        return new Compiled(pattern, wild, replace, keep);
    }

    static List<int> FindAll(byte[] data, byte[] pattern, bool[] wild)
    {
        var found = new List<int>();
        var anchor = Array.FindIndex(wild, w => !w);
        var first = pattern[anchor];
        var span = data.AsSpan();
        var from = anchor;
        while (from <= data.Length - (pattern.Length - anchor))
        {
            var hit = span[from..].IndexOf(first);
            if (hit < 0) break;
            var start = from + hit - anchor;
            var ok = start + pattern.Length <= data.Length;
            for (var i = 0; ok && i < pattern.Length; i++)
                if (!wild[i] && data[start + i] != pattern[i]) ok = false;
            if (ok) found.Add(start);
            from += hit + 1;
        }
        return found;
    }

    /// <summary>Changes data in place. Bytes that already have their new value are left alone, so two mods may bring the same patch.</summary>
    public static void Apply(byte[] data, PatchOp op, string fileShown)
    {
        foreach (var patch in op.Bytes)
        {
            var what = patch.Name is null ? $"the patch at {patch.Offset}" : $"the patch '{patch.Name}'";
            if (patch.Offset + patch.Old.Length > data.Length)
                throw new GdimmException($"{fileShown} is too short for {what}: this isn't the version of the game the mod was made for");
            var there = data.AsSpan((int)patch.Offset, patch.Old.Length);
            if (there.SequenceEqual(patch.New)) continue;
            if (!there.SequenceEqual(patch.Old))
                throw new GdimmException($"{fileShown}: {what} expects {Hex.Of(patch.Old)} but the file has {Hex.Of(there)}: this isn't the version of the game the mod was made for, or another mod changed the same bytes");
            patch.New.CopyTo(there);
        }
        foreach (var patch in op.Find)
        {
            var what = patch.Name is null ? $"the pattern {patch.Pattern}" : $"the patch '{patch.Name}'";
            var compiled = Compile(patch);
            var hits = FindAll(data, compiled.Pattern, compiled.PatternWild);
            if (hits.Count == 0)
            {
                // already patched? look for the replacement, with the kept bytes as wildcards
                var done = FindAll(data, compiled.Replace, compiled.ReplaceKeep);
                if (done.Count == patch.Occurrences) continue;
                throw new GdimmException($"{fileShown}: {what} was not found: this isn't a version of the game the mod supports");
            }
            if (hits.Count != patch.Occurrences)
                throw new GdimmException($"{fileShown}: {what} was found {hits.Count} times, the mod expects {patch.Occurrences}");
            foreach (var hit in hits)
                for (var i = 0; i < compiled.Replace.Length; i++)
                    if (!compiled.ReplaceKeep[i]) data[hit + i] = compiled.Replace[i];
        }
    }
}

/// <summary>
/// A binary difference between two versions of a file. A mod that changes the game's exe ships this instead of the exe:
/// it is small, it holds none of the game's own code, and it only applies to exactly the file it was made from.
/// </summary>
public static class Delta
{
    static readonly byte[] Magic = "GDELTA1\n"u8.ToArray();
    const int Block = 32;
    const int MinMatch = 24;

    public sealed record Header(long SourceSize, string SourceSha256, long TargetSize, string TargetSha256);

    public static byte[] Create(byte[] source, byte[] target)
    {
        using var output = new MemoryStream();
        output.Write(Magic);
        Span<byte> number = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(number, source.Length);
        output.Write(number);
        output.Write(System.Security.Cryptography.SHA256.HashData(source));
        BinaryPrimitives.WriteInt64LittleEndian(number, target.Length);
        output.Write(number);
        output.Write(System.Security.Cryptography.SHA256.HashData(target));

        // where each block of the source starts, by its hash
        var index = new Dictionary<uint, List<int>>();
        for (var at = 0; at + Block <= source.Length; at += Block)
        {
            var h = HashOf(source, at);
            if (!index.TryGetValue(h, out var list)) index[h] = list = [];
            if (list.Count < 8) list.Add(at);
        }

        uint power = 1;
        for (var i = 1; i < Block; i++) power *= 31;

        var position = 0;
        var literalStart = 0;
        uint rolling = 0;
        var rollingAt = -1;
        while (position < target.Length)
        {
            var bestOffset = -1;
            var bestLength = 0;
            if (position < source.Length)
            {
                // most changed files keep most bytes where they were
                var same = source.AsSpan(position).CommonPrefixLength(target.AsSpan(position));
                if (same >= MinMatch) { bestOffset = position; bestLength = same; }
            }
            if (bestLength < Block && position + Block <= target.Length)
            {
                if (rollingAt == position - 1 && rollingAt >= 0)
                    rolling = (rolling - (uint)target[position - 1] * power) * 31u + (uint)target[position + Block - 1];
                else
                    rolling = HashOf(target, position);
                rollingAt = position;
                if (index.TryGetValue(rolling, out var candidates))
                {
                    foreach (var candidate in candidates)
                    {
                        var length = source.AsSpan(candidate).CommonPrefixLength(target.AsSpan(position));
                        if (length > bestLength) { bestOffset = candidate; bestLength = length; }
                    }
                }
            }
            if (bestLength >= MinMatch)
            {
                // the match may reach back into bytes that were about to be stored as they are
                while (bestOffset > 0 && position > literalStart && source[bestOffset - 1] == target[position - 1])
                {
                    bestOffset--; position--; bestLength++;
                }
                Literal(output, target, literalStart, position - literalStart);
                output.WriteByte(1);
                Varint(output, bestOffset);
                Varint(output, bestLength);
                position += bestLength;
                literalStart = position;
                rollingAt = -1;
            }
            else position++;
        }
        Literal(output, target, literalStart, target.Length - literalStart);
        output.WriteByte(0);
        return output.ToArray();
    }

    public static Header ReadHeader(ReadOnlySpan<byte> delta)
    {
        if (delta.Length < Magic.Length + 80 || !delta[..Magic.Length].SequenceEqual(Magic))
            throw new GdimmException("not a GDIMM delta file (make one with: gdimm-cli delta ORIGINAL MODIFIED -o FILE)");
        var p = Magic.Length;
        var sourceSize = BinaryPrimitives.ReadInt64LittleEndian(delta[p..]);
        var sourceHash = Hex.Of(delta.Slice(p + 8, 32));
        var targetSize = BinaryPrimitives.ReadInt64LittleEndian(delta[(p + 40)..]);
        var targetHash = Hex.Of(delta.Slice(p + 48, 32));
        if (sourceSize < 0 || targetSize is < 0 or > int.MaxValue) throw new GdimmException("the delta file is damaged");
        return new Header(sourceSize, sourceHash, targetSize, targetHash);
    }

    public static byte[] Apply(byte[] source, byte[] delta)
    {
        var header = ReadHeader(delta);
        if (source.Length != header.SourceSize || Hashing.Sha256(source) != header.SourceSha256)
            throw new GdimmException("the file is not the one this change was made from");
        var target = new byte[header.TargetSize];
        var written = 0;
        var p = Magic.Length + 80;
        while (true)
        {
            if (p >= delta.Length) throw new GdimmException("the delta file is damaged (it ends too early)");
            var tag = delta[p++];
            if (tag == 0) break;
            if (tag == 1)
            {
                var offset = ReadVarint(delta, ref p);
                var length = ReadVarint(delta, ref p);
                if (offset + length > source.Length || written + length > target.Length) throw new GdimmException("the delta file is damaged");
                Buffer.BlockCopy(source, (int)offset, target, written, (int)length);
                written += (int)length;
            }
            else if (tag == 2)
            {
                var length = ReadVarint(delta, ref p);
                if (p + length > delta.Length || written + length > target.Length) throw new GdimmException("the delta file is damaged");
                Buffer.BlockCopy(delta, p, target, written, (int)length);
                p += (int)length;
                written += (int)length;
            }
            else throw new GdimmException("the delta file is damaged");
        }
        if (written != target.Length || Hashing.Sha256(target) != header.TargetSha256)
            throw new GdimmException("the delta file is damaged (the result is not the file it should make)");
        return target;
    }

    static uint HashOf(byte[] data, int at)
    {
        uint h = 0;
        for (var i = 0; i < Block; i++) h = h * 31u + (uint)data[at + i];
        return h;
    }

    static void Literal(Stream output, byte[] data, int start, int length)
    {
        if (length <= 0) return;
        output.WriteByte(2);
        Varint(output, length);
        output.Write(data, start, length);
    }

    static void Varint(Stream output, long value)
    {
        var v = (ulong)value;
        while (v >= 0x80)
        {
            output.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        output.WriteByte((byte)v);
    }

    static long ReadVarint(byte[] data, ref int p)
    {
        ulong value = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            if (p >= data.Length) throw new GdimmException("the delta file is damaged");
            var b = data[p++];
            value |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0) return (long)value;
        }
        throw new GdimmException("the delta file is damaged");
    }
}

/// <summary>A value that mods set in an .ini file, and what was there before them.</summary>
/// <param name="Before">The value the file had without mods; null when it had no such key.</param>
/// <param name="NewSection">The file had no such section: it goes with the last thing in it.</param>
/// <param name="Set">The value the mods gave it, as it stands in the file; null in a record that doesn't say.</param>
public sealed record IniKey(string Section, string Key, string? Before, bool NewSection, string? Set);

/// <summary>A line that mods put into a text file that didn't have it.</summary>
/// <param name="Section">The section it was put into; null when it could be anywhere in the file.</param>
/// <param name="NewSection">The file had no such section: it goes with the last thing in it.</param>
public sealed record AddedLine(string? Section, string Line, bool NewSection);

/// <summary>Sets values in an .ini/.cfg file and leaves every other line, comment and the line endings as they were.</summary>
public static class IniEditor
{
    public static byte[] Apply(byte[] original, IEnumerable<(string Section, string Key, string Value)> changes)
    {
        var file = Read(original);
        foreach (var (section, key, value) in changes) Set(file.Lines, section, key, value);
        return Write(file);
    }

    /// <summary>What a file has under the keys that mods set, without the mods and with them. original: null when there is no such file.</summary>
    public static List<IniKey> Compare(byte[]? original, byte[] modded, IEnumerable<(string Section, string Key)> keys)
    {
        var lines = original is null ? [] : Read(original).Lines;
        var with = Read(modded).Lines;
        var result = new List<IniKey>();
        foreach (var (section, key) in keys)
        {
            if (result.Any(r => r.Section.Equals(section, StringComparison.OrdinalIgnoreCase) && r.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new IniKey(section, key, ValueOf(lines, section, key), FindSection(lines, section) is null, ValueOf(with, section, key)));
        }
        return result;
    }

    /// <summary>
    /// The file as it is now, with each of these keys as it was before the mods: its old value, or gone when there was none.
    /// A key that no longer has the value the mods gave it was changed by the player or the game: it stays as it is.
    /// </summary>
    /// <param name="original">The file as it was before the mods, if there is one: it tells how letters like é are to be written when none are left in the file.</param>
    /// <param name="added">Lines that go, too. One that isn't there any more was taken out by the player or the game.</param>
    public static byte[] TakeOut(byte[] now, IReadOnlyList<IniKey> keys, byte[]? original, IReadOnlyList<AddedLine>? added = null)
    {
        var file = Read(now);
        if (now.All(b => b < 0x80) && original is not null && Read(original).Encoding is UTF8Encoding { Preamble.Length: 0 } utf8) file = file with { Encoding = utf8 };
        var lines = file.Lines;
        foreach (var line in (added ?? []).Reverse())      // they were put in after the values
        {
            if (Part(lines, line.Section) is not { } part) continue;
            // a line that was put in without a section went to the end of the file: of several, the last one is the mods'
            var found = part.End <= part.Start ? -1 : line.Section is null
                ? lines.FindLastIndex(part.End - 1, part.End - part.Start, l => l.Trim().Equals(line.Line.Trim(), StringComparison.OrdinalIgnoreCase))
                : FindLine(lines, part.Start, part.End, line.Line);
            if (found is >= 0 and var there)
            {
                lines.RemoveAt(there);
                part.End--;
            }
            if (line.NewSection) RemoveIfEmpty(lines, part.Start, part.End);
        }
        foreach (var known in keys)
        {
            var value = ValueOf(lines, known.Section, known.Key);
            if (known.Set is not null && value is not null && !SameValue(value, known.Set)) continue;
            if (known.Before is not null)
            {
                if (known.Set is not null && value is null) continue;      // taken out by the player or the game
                Set(lines, known.Section, known.Key, known.Before);
                continue;
            }
            if (FindSection(lines, known.Section) is not { } section) continue;
            var (start, end) = section;
            for (int at; (at = FindKey(lines, start, end, known.Key)) >= 0; end--) lines.RemoveAt(at);
            if (known.NewSection) RemoveIfEmpty(lines, start, end);
        }
        return Write(file);
    }

    /// <summary>A section that came with the mods and has nothing else in it goes, with the empty line that was put before it.</summary>
    static void RemoveIfEmpty(List<string> lines, int start, int end)
    {
        if (lines[start..end].Any(l => l.Trim().Length > 0)) return;
        var last = end == lines.Count;
        lines.RemoveRange(start - 1, end - start + 1);
        if (last && lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
    }

    /// <summary>
    /// Puts each line at the end of its section (null: of the file), before empty lines there, unless it is there already.
    /// The file keeps its encoding; one with only plain letters so far gets UTF-8 when a line has others.
    /// </summary>
    public static byte[] AddLines(byte[] original, IEnumerable<(string? Section, string Line)> add)
    {
        var file = Read(original);
        var lines = file.Lines;
        var changed = false;
        foreach (var (section, line) in add)
        {
            if (section is not null && line.TrimStart().StartsWith('[')) throw new GdimmException($"the line '{line}' can't be put into a section, because it would begin another one");
            if (Part(lines, section) is not { } part)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add("[" + section + "]");
                part = (lines.Count, lines.Count);
            }
            if (FindLine(lines, part.Start, part.End, line) >= 0) continue;
            if (file.Encoding == Encoding.Latin1 && line.Any(c => c >= 0x80) && original.All(b => b < 0x80)) file = file with { Encoding = new UTF8Encoding(false) };
            if (file.Encoding == Encoding.Latin1 && line.Any(c => c > 0xFF)) throw new GdimmException($"the line '{line}' has letters that the file can't hold in the encoding it has");
            var at = part.End;
            while (at > part.Start && lines[at - 1].Trim().Length == 0) at--;
            lines.Insert(at, line);
            changed = true;
        }
        return changed ? Write(file) : original;
    }

    /// <summary>Those of the lines that a file doesn't have: the ones AddLines puts in.</summary>
    public static List<AddedLine> Missing(byte[] file, IEnumerable<(string? Section, string Line)> add)
    {
        var lines = Read(file).Lines;
        var result = new List<AddedLine>();
        foreach (var (section, line) in add)
        {
            var part = Part(lines, section);
            if (part is { } p && FindLine(lines, p.Start, p.End, line) >= 0 || result.Any(r => SameLine(r, section, line))) continue;
            result.Add(new AddedLine(section, line, part is null));
            // the next one is looked for in the file with this one in it: a line that went to the end of the file stands
            // in the last section, and a later step that wants it there has it
            file = AddLines(file, [(section, line)]);
            lines = Read(file).Lines;
        }
        return result;
    }

    /// <summary>Whether the mods' lines were moved: taken out and put in again, those that are still there would stand somewhere else.</summary>
    public static bool Moved(byte[] now, IReadOnlyList<IniKey> keys, IReadOnlyList<AddedLine> added)
    {
        var with = TakeOut(now, keys, null);
        var gone = Missing(with, added.Select(l => (l.Section, l.Line)));
        var again = AddLines(TakeOut(now, keys, null, added), added.Where(l => !gone.Any(g => SameLine(g, l.Section, l.Line))).Select(l => (l.Section, l.Line)));
        return !again.AsSpan().SequenceEqual(with);
    }

    public static bool SameLine(AddedLine known, string? section, string line) =>
        string.Equals(known.Section, section, StringComparison.OrdinalIgnoreCase) && known.Line.Trim().Equals(line.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Nothing but empty lines, whatever the encoding.</summary>
    public static bool IsBlank(byte[] file) => Read(file).Lines.All(l => l.Trim().Length == 0);

    static (int Start, int End)? Part(List<string> lines, string? section) => section is null ? (0, lines.Count) : FindSection(lines, section);

    static int FindLine(List<string> lines, int start, int end, string line) =>
        lines.FindIndex(start, end - start, l => l.Trim().Equals(line.Trim(), StringComparison.OrdinalIgnoreCase));

    sealed record IniText(List<string> Lines, Encoding Encoding, string NewLine, bool EndsWithNewLine);

    static IniText Read(byte[] original)
    {
        Encoding encoding = Encoding.Latin1;      // keeps every byte of a file that has no byte-order mark
        var skip = 0;
        if (original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF) { encoding = new UTF8Encoding(true); skip = 3; }
        else if (original.Length >= 2 && original[0] == 0xFF && original[1] == 0xFE) { encoding = new UnicodeEncoding(false, true); skip = 2; }
        else if (IsUtf8(original)) encoding = new UTF8Encoding(false);

        var text = encoding.GetString(original, skip, original.Length - skip);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var endsWithNewline = text.EndsWith('\n');
        if (endsWithNewline || text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return new IniText(lines, encoding, newline, endsWithNewline || original.Length == 0);
    }

    static byte[] Write(IniText file)
    {
        var result = string.Join(file.NewLine, file.Lines) + (file.EndsWithNewLine && file.Lines.Count > 0 ? file.NewLine : "");
        return [.. file.Encoding.GetPreamble(), .. file.Encoding.GetBytes(result)];
    }

    /// <summary>The lines of a section, [Start, End), without its header; the section "" is what comes before the first header.</summary>
    static (int Start, int End)? FindSection(List<string> lines, string section)
    {
        var start = 0;
        if (section.Length > 0)
        {
            start = 1 + lines.FindIndex(l => l.Trim() is var t && t.StartsWith('[') && t.EndsWith(']') && t[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
            if (start == 0) return null;
        }
        var end = start;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        return (start, end);
    }

    static string? ValueOf(List<string> lines, string section, string key) =>
        FindSection(lines, section) is { } s && FindKey(lines, s.Start, s.End, key) is >= 0 and var at ? lines[at][(lines[at].IndexOf('=') + 1)..].TrimStart() : null;

    /// <summary>A game that saves its settings may write a value it left alone in its own way: 110 as 110.000000, true as True, x as "x".</summary>
    static bool SameValue(string a, string b)
    {
        (a, b) = (Bare(a), Bare(b));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) || Number(a) is { } x && Number(b) is { } y && x == y;
        static string Bare(string v) => v.Trim() is ['"', .., '"'] quoted ? quoted[1..^1] : v.Trim();
        static double? Number(string v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    static int FindKey(List<string> lines, int start, int end, string key)
    {
        for (var i = start; i < end; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith(';') || trimmed.StartsWith('#') || trimmed.StartsWith("//")) continue;
            var eq = line.IndexOf('=');
            if (eq >= 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    static void Set(List<string> lines, string section, string key, string value)
    {
        if (FindSection(lines, section) is not { } found)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[" + section + "]");
            lines.Add(key + "=" + value);
            return;
        }
        var (start, end) = found;
        var at = FindKey(lines, start, end, key);
        if (at >= 0)
        {
            var eq = lines[at].IndexOf('=');
            var afterEq = lines[at][(eq + 1)..];
            var padding = afterEq.Length - afterEq.TrimStart().Length;
            lines[at] = lines[at][..(eq + 1)] + afterEq[..padding] + value;
            return;
        }
        var insertAt = end;
        while (insertAt > start && lines[insertAt - 1].Trim().Length == 0) insertAt--;
        lines.Insert(insertAt, key + "=" + value);
    }

    static bool IsUtf8(byte[] data)
    {
        if (data.All(b => b < 0x80)) return false;      // plain ASCII: Latin-1 does the same and can't fail
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(data);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
