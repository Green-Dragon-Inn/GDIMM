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

    /// <summary>How a refusal ends when the file is another one than the mod knows. The planner says it better when it was another mod.</summary>
    internal const string NotTheVersion = "this isn't the version of the game the mod was made for";
    /// <summary>
    /// What a pattern was made for and isn't there any more is done already only when that is certain: the new bytes are there as
    /// often as the step says, and at each of these places the pattern itself was there before another patch of this same run. New
    /// bytes alone can be anything, and a step that took them for its own work would quietly do nothing.
    /// </summary>
    static bool DoneBefore(byte[] data, Compiled patch, List<int> there, int occurrences, IReadOnlyList<byte[]> stages) =>
        there.Count == occurrences && stages.Any(before => before.Length == data.Length && there.All(at =>
            Enumerable.Range(0, patch.Pattern.Length).All(i => patch.PatternWild[i] || before[at + i] == patch.Pattern[i])));

    /// <summary>Changes data in place. Bytes that already have their new value are left alone, so two mods may bring the same patch.</summary>
    /// <param name="stages">the file as it was before each patch that was made in it so far</param>
    public static void Apply(byte[] data, PatchOp op, string fileShown, IReadOnlyList<byte[]>? stages = null)
    {
        foreach (var patch in op.Bytes)
        {
            var what = patch.Name is null ? $"the patch at {patch.Offset}" : $"the patch '{patch.Name}'";
            if (patch.Offset + patch.Old.Length > data.Length)
                throw new GdimmException($"{fileShown} is too short for {what}: {NotTheVersion}");
            var there = data.AsSpan((int)patch.Offset, patch.Old.Length);
            if (there.SequenceEqual(patch.New)) continue;
            if (!there.SequenceEqual(patch.Old))
                throw new GdimmException($"{fileShown}: {what} expects {Hex.Of(patch.Old)} but the file has {Hex.Of(there)}: {NotTheVersion}");
            patch.New.CopyTo(there);
        }
        foreach (var patch in op.Find)
        {
            var what = patch.Name is null ? $"the pattern {patch.Pattern}" : $"the patch '{patch.Name}'";
            var compiled = Compile(patch);
            var hits = FindAll(data, compiled.Pattern, compiled.PatternWild);
            if (hits.Count == 0)
            {
                var there = compiled.ReplaceKeep.All(k => k) ? [] : FindAll(data, compiled.Replace, compiled.ReplaceKeep);
                if (DoneBefore(data, compiled, there, patch.Occurrences, stages ?? [])) continue;
                if (SteamWrapper.Encrypts(data)) throw new GdimmException($"{fileShown}: {what} was not found. {SteamWrapper.Explained}");
                throw new GdimmException($"{fileShown}: {what} was not found" +
                    (there.Count == patch.Occurrences ? ". If something else than GDIMM has patched the file already, let Steam verify the game's files and try again. Otherwise " : ": ") + NotTheVersion);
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

/// <summary>Bytes that a patch changed in a file the player may edit, with a few unchanged ones around them, so they are found again after an edit elsewhere in it. Both as hex.</summary>
public sealed record PatchedBytes(long At, string Before, string Set)
{
    const int Around = 4;

    /// <summary>What a patch changed. Null when the two don't have the same size.</summary>
    public static List<PatchedBytes>? Compare(byte[] before, byte[] after)
    {
        if (before.Length != after.Length) return null;
        var result = new List<PatchedBytes>();
        for (var i = 0; i < before.Length; i++)
        {
            if (before[i] == after[i]) continue;
            var last = i;
            for (var j = i + 1; j < before.Length && j <= last + 2 * Around; j++)
                if (before[j] != after[j]) last = j;
            var (start, end) = (Math.Max(0, i - Around), Math.Min(before.Length, last + 1 + Around));
            result.Add(new PatchedBytes(start, Hex.Of(before.AsSpan(start, end - start)), Hex.Of(after.AsSpan(start, end - start))));
            i = last;
        }
        return result;
    }

    /// <summary>The file with these bytes as they were before the patch. Those that aren't there any more, or can't be told from others, stay as they are.</summary>
    public static byte[] TakeOut(byte[] now, IReadOnlyList<PatchedBytes> patched)
    {
        var result = (byte[])now.Clone();
        foreach (var (at, before, set) in patched)
        {
            var (old, its) = (Convert.FromHexString(before), Convert.FromHexString(set));
            var place = at + its.Length <= now.Length && now.AsSpan((int)at, its.Length).SequenceEqual(its) ? (int)at : now.AsSpan().IndexOf(its);
            if (place < 0 || place != at && now.AsSpan(place + 1).IndexOf(its) >= 0) continue;
            old.CopyTo(result, place);
        }
        return result;
    }
}

/// <summary>A value that mods set in an .ini file, and what was there before them.</summary>
/// <param name="Before">The value the file had without mods; null when it had no such key.</param>
/// <param name="NewSection">The file had no such section: it goes with the last thing in it.</param>
/// <param name="Set">The value the mods gave it, as they wrote it; null in a record that doesn't say.</param>
public sealed record IniKey(string Section, string Key, string? Before, bool NewSection, string? Set);

/// <summary>A line that mods put into a text file that didn't have it.</summary>
/// <param name="Section">The section it was put into; null when it could be anywhere in the file.</param>
/// <param name="NewSection">The file had no such section: it goes with the last thing in it.</param>
public sealed record AddedLine(string? Section, string Line, bool NewSection);

/// <summary>Sets values in an .ini/.cfg file and leaves every other line, comment and the line endings as they were.</summary>
public static class IniEditor
{
    /// <param name="written">what mods have set in this file before. A value the game has since written in its own way is the same one and stays as the game has it</param>
    public static byte[] Apply(byte[] original, IEnumerable<(string Section, string Key, string Value)> changes, IReadOnlyList<IniKey>? written = null)
    {
        var file = Read(original);
        foreach (var (section, key, value) in changes)
        {
            if (written?.Any(k => k.Set == value.TrimStart() && SameKey(k, section, key)) == true && Has(file.Lines, section, key, value)) continue;
            Set(file.Lines, section, key, value);
        }
        return Write(file);
    }

    internal static bool SameKey(IniKey known, string section, string key) =>
        known.Section.Equals(section, StringComparison.OrdinalIgnoreCase) && known.Key.Equals(key, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a file has under the keys that mods set, without the mods and with them. original: null when there is no such file.</summary>
    public static List<IniKey> Compare(byte[]? original, byte[] modded, IEnumerable<(string Section, string Key)> keys)
    {
        var lines = original is null ? [] : Read(original).Lines;
        var with = Read(modded).Lines;
        var result = new List<IniKey>();
        foreach (var (section, key) in keys)
        {
            if (result.Any(r => SameKey(r, section, key))) continue;
            var (before, set) = (ValueOf(lines, section, key), ValueOf(with, section, key));
            // a value that took the place of the comment behind the old one: then the comment belongs to what was there before
            if (before is not null && before.Value.Comment != set?.Comment) (before, set) = ((before.Value.Value + before.Value.Comment, ""), set is null ? null : (set.Value.Value + set.Value.Comment, ""));
            result.Add(new IniKey(section, key, before?.Value, FindSection(lines, section) is null, set?.Value));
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
            var found = line.Section is not null ? FindLine(lines, line.Section, line.Line) : part.End <= part.Start ? -1
                : lines.FindLastIndex(part.End - 1, part.End - part.Start, l => l.Trim().Equals(line.Line.Trim(), StringComparison.OrdinalIgnoreCase));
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
            if (known.Set is not null && value is not null && !Has(lines, known.Section, known.Key, known.Set)) continue;
            if (known.Before is not null)
            {
                if (known.Set is not null && value is null) continue;      // taken out by the player or the game
                Set(lines, known.Section, known.Key, known.Before, whole: known.Set is not null && CommentAt(lines, known.Set) < known.Set.Length);
                continue;
            }
            for (int at; (at = FindKey(lines, known.Section, known.Key)) >= 0;) lines.RemoveAt(at);
            if (known.NewSection && FindSection(lines, known.Section) is { } section) RemoveIfEmpty(lines, section.Start, section.End);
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
            if (FindLine(lines, section, line) >= 0) continue;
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
            if (FindLine(lines, section, line) >= 0 || result.Any(r => SameLine(r, section, line))) continue;
            result.Add(new AddedLine(section, line, part is null));
            // the next one is looked for in the file with this one in it: a line that went to the end of the file stands
            // in the last section, and a later step that wants it there has it
            file = AddLines(file, [(section, line)]);
            lines = Read(file).Lines;
        }
        return result;
    }

    /// <summary>Whether the mods' lines or values were moved or written in another way: taken out and put in again, those that are still there would stand somewhere else, or look different.</summary>
    public static bool Moved(byte[] now, IReadOnlyList<IniKey> keys, IReadOnlyList<AddedLine> added)
    {
        var values = TakeOut(now, [], null, added);
        var lines = Read(values).Lines;
        var still = keys.Where(k => k.Set is not null && Has(lines, k.Section, k.Key, k.Set)).ToList();
        if (!Apply(TakeOut(values, still, null), still.Select(k => (k.Section, k.Key, k.Set!))).AsSpan().SequenceEqual(values)) return true;
        var with = TakeOut(now, keys, null);
        var gone = Missing(with, added.Select(l => (l.Section, l.Line)));
        var again = AddLines(TakeOut(now, keys, null, added), added.Where(l => !gone.Any(g => SameLine(g, l.Section, l.Line))).Select(l => (l.Section, l.Line)));
        return !again.AsSpan().SequenceEqual(with);
    }

    /// <summary>Where in a file a line stands; -1 when it isn't there.</summary>
    public static int PlaceOf(byte[] file, string? section, string line)
    {
        var lines = Read(file).Lines;
        return FindLine(lines, section, line);
    }

    public static bool SameLine(AddedLine known, string? section, string line) =>
        string.Equals(known.Section, section, StringComparison.OrdinalIgnoreCase) && known.Line.Trim().Equals(line.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Nothing but empty lines, whatever the encoding.</summary>
    public static bool IsBlank(byte[] file) => Read(file).Lines.All(l => l.Trim().Length == 0);

    static (int Start, int End)? Part(List<string> lines, string? section) => section is null ? (0, lines.Count) : FindSection(lines, section);

    static int FindLine(List<string> lines, string? section, string line)
    {
        int In((int Start, int End) part) => lines.FindIndex(part.Start, part.End - part.Start, l => l.Trim().Equals(line.Trim(), StringComparison.OrdinalIgnoreCase));
        var at = Part(lines, section) is { } its ? In(its) : -1;
        return at < 0 && section is "" ? In((0, FirstHeader(lines))) : at;
    }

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

    static int FirstHeader(List<string> lines) => lines.FindIndex(l => l.TrimStart().StartsWith('[')) is >= 0 and var at ? at : lines.Count;

    /// <summary>The lines of a section, [Start, End), without its header; the section "" is what comes under the header [] (BepInEx writes one), or before the first header when there is no such one.</summary>
    static (int Start, int End)? FindSection(List<string> lines, string section)
    {
        var start = 1 + lines.FindIndex(l => l.Trim() is var t && t.Length > 1 && t.StartsWith('[') && t.EndsWith(']') && t[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
        if (start == 0 && section.Length > 0) return null;
        var end = start;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        return (start, end);
    }

    /// <summary>A key's value, and the comment behind it with the blanks before that.</summary>
    static (string Value, string Comment)? ValueOf(List<string> lines, string section, string key)
    {
        if (FindKey(lines, section, key) is not (>= 0 and var at)) return null;
        var text = lines[at][(lines[at].IndexOf('=') + 1)..].TrimStart();
        var end = CommentAt(lines, text);
        return (text[..end], text[end..]);
    }

    /// <summary>Whether a key has this value, in whatever way it is written.</summary>
    static bool Has(List<string> lines, string section, string key, string value) =>
        ValueOf(lines, section, key) is { } there && (SameValue(there.Value, value) || SameValue(there.Value + there.Comment, value));

    /// <summary>
    /// Where the comment behind a value begins, with the blanks before it; the text's end when there is none. Only ";" is
    /// taken for one, and only in a file that has whole lines beginning with it: "#" and "//" stand in values all the time
    /// ("#1 fan", a colour, an address), and the files that have lines of them (BepInEx's) have no comments behind values.
    /// </summary>
    static int CommentAt(List<string> lines, string text)
    {
        // behind a value in quotes nothing of these is the value's any more
        var quoted = text.StartsWith('"') && text.IndexOf('"', 1) > 0;
        var marks = quoted ? [";", "#", "//"] : new[] { ";" }.Where(m => lines.Any(l => l.TrimStart().StartsWith(m, StringComparison.Ordinal))).ToList();
        if (marks.Count == 0) return text.Length;
        var from = quoted ? text.IndexOf('"', 1) + 1 : 1;
        for (var i = from; i < text.Length; i++)
            if (char.IsWhiteSpace(text[i - 1]) && marks.Any(m => string.CompareOrdinal(text, i, m, 0, m.Length) == 0)) return text[..i].TrimEnd().Length;
        return text.Length;
    }

    /// <summary>A game that saves its settings may write a value it left alone in its own way: 110 as 110.000000, true as True, x as "x".</summary>
    internal static bool SameValue(string a, string b)
    {
        (a, b) = (Bare(a), Bare(b));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) || Number(a) is { } x && Number(b) is { } y && x == y;
        static string Bare(string v) => v.Trim() is ['"', .., '"'] quoted ? quoted[1..^1] : v.Trim();
        // exactly, and only plain numbers: an id of 17 digits isn't its neighbour, and 007 or 1e3 may be a name
        static decimal? Number(string v) => v.TrimStart('-', '+') is not ['0', >= '0' and <= '9', ..] &&
            decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    static int FindKey(List<string> lines, string section, string key)
    {
        var at = FindSection(lines, section) is { } s ? FindKey(lines, s.Start, s.End, key) : -1;
        return at < 0 && section.Length == 0 ? FindKey(lines, 0, FirstHeader(lines), key) : at;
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

    /// <param name="whole">what stands there as a comment is a part of the value, and goes with it</param>
    static void Set(List<string> lines, string section, string key, string value, bool whole = false)
    {
        if (FindSection(lines, section) is not { } found)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[" + section + "]");
            lines.Add(key + "=" + value);
            return;
        }
        var (start, end) = found;
        var at = FindKey(lines, section, key);
        if (at >= 0)
        {
            var eq = lines[at].IndexOf('=');
            var afterEq = lines[at][(eq + 1)..];
            var padding = afterEq.Length - afterEq.TrimStart().Length;
            // what stands behind the old value as a comment stays, unless the new one has something like it itself
            var comment = whole || value.Length == 0 || CommentAt(lines, value) < value.Length ? "" : ValueOf(lines, section, key)!.Value.Comment;
            lines[at] = lines[at][..(eq + 1)] + afterEq[..padding] + value + comment;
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
