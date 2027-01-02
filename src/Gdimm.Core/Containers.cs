using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// A look into the containers that mods add to a game: zips under any name (.scd, .pk3, some .pak) and EA's .big. A game that
/// opens all of them uses one version of each file inside, so two mods can be in each other's way without bringing one file
/// of the same name. Only the lists of what is inside are read, and nothing is unpacked from them. What is in a container comes from whoever made
/// the mod: no number in it is believed before it is compared with the file's own length.
/// </summary>
static class Containers
{
    enum Kind { Other, Zip, Big }

    /// <summary>The list of a container, packed: one can have 200,000 names, and as many objects for each would be a hundred megabytes.</summary>
    sealed class Inside(Kind kind, List<(byte[] Name, long Size, uint Crc, long Offset)>? few = null)
    {
        public Kind Kind { get; } = kind;
        public int Count { get; private set; }
        byte[] _names = [];
        int[] _ends = [];
        long[] _sizes = [], _offsets = [];
        uint[] _crcs = [];
        int _length;

        public Inside Packed()
        {
            foreach (var (name, size, crc, offset) in few ?? []) Add(name, size, crc, offset);
            return Trim();
        }

        /// <param name="crc">of a zip's entry; 0 when it isn't known (an encrypted entry may not say)</param>
        /// <param name="offset">where it lies in a .big</param>
        public void Add(ReadOnlySpan<byte> name, long size, uint crc, long offset)
        {
            if (Count == _ends.Length) Resize(Math.Max(16, Count * 2));
            if (_length + name.Length > _names.Length) Array.Resize(ref _names, Math.Max(256, Math.Max(_names.Length * 2, _length + name.Length)));
            name.CopyTo(_names.AsSpan(_length));
            (_ends[Count], _sizes[Count]) = (_length += name.Length, size);
            if (Kind == Kind.Big) _offsets[Count] = offset;
            else _crcs[Count] = crc;
            Count++;
        }

        void Resize(int to)
        {
            Array.Resize(ref _ends, to);
            Array.Resize(ref _sizes, to);
            if (Kind == Kind.Big) Array.Resize(ref _offsets, to);
            else Array.Resize(ref _crcs, to);
        }

        public Inside Trim()
        {
            Resize(Count);
            Array.Resize(ref _names, _length);
            return this;
        }

        /// <summary>As the container spells it.</summary>
        public ReadOnlySpan<byte> Name(int at) => _names.AsSpan((at == 0 ? 0 : _ends[at - 1])..(_ends[at]));
        public string NameOf(int at) => (Kind == Kind.Big ? Encoding.Latin1 : Encoding.UTF8).GetString(Name(at));
        public int KeyOf(int at, Span<char> into) => Key(into[..(Kind == Kind.Big ? Encoding.Latin1 : Encoding.UTF8).GetChars(Name(at), into)]);
        public long SizeOf(int at) => _sizes[at];
        public uint CrcOf(int at) => _crcs[at];
        public long OffsetOf(int at) => _offsets[at];
        public long Bytes => _names.Length + 4L * (_ends.Length + _crcs.Length) + 8L * (_sizes.Length + _offsets.Length);
    }

    sealed record Box(TargetPath At, EnabledMod Mod, PayloadFile? File, Inside Inside);

    /// <summary>What a mod's file is known by here. Its hash alone is only what the mod says of it, and another mod can say the same of another file.</summary>
    static string Name(EnabledMod mod, PayloadFile file) => $"{mod.Id}\n{mod.Package.ContentId}\n{file.Path}\n{file.Sha256}";

    /// <summary>What can be a container, by its name: no other file is opened to find out. What kind it is, its contents say.</summary>
    static readonly string[] Endings = [".scd", ".zip", ".pk3", ".pk4", ".pak", ".big"];

    const int MostEntries = 200_000, MostName = 1024, MostList = 16 * 1024 * 1024;
    /// <summary>For one plan: a container that is packed in the mod's file has to be unpacked to get to its list. The tests put less in.</summary>
    internal static long MostUnpacked { get; set; } = 512L << 20;
    const long MostCompared = 64 * 1024 * 1024;    // for one plan: what is read to tell apart files of one size in .big containers
    const int MostParts = 20_000;                  // and how many such files
    /// <summary>For one plan: what the lists of all containers may take in memory, with the names that are compared. The tests put less in.</summary>
    internal static long MostLists { get; set; } = 64L << 20;
    const int PerName = 80, PerPlace = 12;         // what a name takes besides its letters, and each place it is in
    const long MostHeld = 24 * 1024 * 1024;        // of lists, between two plans
    const int MostResults = 8;

    static readonly Inside Nothing = new(Kind.Other);
    /// <summary>A container that would take more unpacking than one plan does.</summary>
    static readonly Inside TooMuch = new(Kind.Other);
    /// <summary>One whose list doesn't fit beside those of the others.</summary>
    static readonly Inside NoRoom = new(Kind.Other);

    /// <summary>Lists that were read, by what the container is known by (Name), the one used last at the end.</summary>
    static readonly List<(string Container, Inside Inside)> Seen = [];
    static readonly ConcurrentDictionary<(string Container, long Offset, long Size), string> SeenParts = new();
    /// <summary>What was said about the same containers before: most plans differ from the last one in something else.</summary>
    static readonly ConcurrentDictionary<string, IReadOnlyList<string>> Said = new(StringComparer.Ordinal);

    /// <summary>How many bytes of lists are held. For the tests.</summary>
    internal static long Held { get { lock (Seen) return Seen.Sum(s => s.Inside.Bytes); } }

    /// <summary>What a container says about itself or its mod. Every mod's has one, and no game takes one for the other's.</summary>
    static readonly Regex AboutItself = new(@"^(meta-inf/.*|(read[ _-]?me|licen[cs]e|copying|notice|credits|authors|change[ _-]?(log|s)|mod|mod[ _-]?(info|desc)|manifest|about|description|info|preview|thumbnail|icon|pack)(\.(txt|md|rtf|htm|html|pdf|json|xml|lua|toml|yml|yaml|ini|cfg|mcmeta|png|jpg|jpeg|dds|tga))?)$", RegexOptions.CultureInvariant);

    /// <param name="files">what mods copy, and where to</param>
    /// <param name="steps">what "archive" steps put into an archive of the game's own</param>
    /// <param name="inGame">opens the file in the game when it is the very one with this hash: there it lies unpacked. Else null</param>
    public static IEnumerable<string> SameInside(IReadOnlyList<(TargetPath At, EnabledMod Mod, PayloadFile File)> files,
        IEnumerable<(TargetPath At, EnabledMod Mod, IEnumerable<ArchiveEntry> Entries)> steps, Func<TargetPath, string, Stream?> inGame)
    {
        var containers = files.Where(f => Endings.Contains(Path.GetExtension(f.At.Rel), StringComparer.OrdinalIgnoreCase)).OrderBy(f => f.At.Key, StringComparer.Ordinal).ThenBy(f => f.Mod.Id, StringComparer.Ordinal).ToList();
        if (containers.Count == 0) return [];
        var changes = steps.Select(s => (s.At, s.Mod, Entries: s.Entries.ToList())).ToList();
        if (containers.Select(c => c.Mod.Id).Concat(changes.Select(c => c.Mod.Id)).Distinct().Count() < 2) return [];
        // everything that what is said depends on
        var question = Hashing.Sha256Text(string.Join('\n', containers.Select(c => $"{c.At}\t{c.File.Sha256}\t{c.Mod.Id}\t{c.Mod.Manifest.Name}")
            .Concat(changes.Select(c => $"{c.At}\t{c.Mod.Package.ContentId}\t{c.Mod.Id}\t{c.Mod.Manifest.Name}\t{string.Join('\t', c.Mod.Settings.OrderBy(s => s.Key, StringComparer.Ordinal))}\t{string.Join('\t', c.Entries.Select(e => e.Entry))}"))));
        if (Said.TryGetValue(question, out var before)) return before;
        if (SeenParts.Count > 2 * MostParts) SeenParts.Clear();

        var whole = true;      // whether everything could be looked at: else another plan can know more
        var unpack = MostUnpacked;
        Stream Open(TargetPath at, EnabledMod mod, PayloadFile file) => inGame(at, file.Sha256) ?? mod.Package.OpenFile(file.Path);
        var boxes = new List<Box>();
        var notes = new List<string>();
        // every name that is in a container, once, and a chain of where it is: names are looked up as they are read, and most are never text of their own
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var byName = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        var last = new List<int>();                                       // by name: the last of its places
        var places = new List<(int Box, int At, int Before)>();
        var letters = new char[Encoding.UTF8.GetMaxCharCount(MostName)];
        var held = 0L;
        void Add(Box box)
        {
            held += box.Inside.Bytes + (long)PerPlace * box.Inside.Count;
            for (var at = 0; at < box.Inside.Count; at++)
            {
                var key = letters.AsSpan(0, box.Inside.KeyOf(at, letters));
                if (!byName.TryGetValue(key, out var id))
                {
                    byName[key] = id = last.Count;
                    last.Add(-1);
                    held += PerName + 2 * key.Length;
                }
                if (last[id] >= 0 && places[last[id]].Box == boxes.Count) continue;      // the first of one name in a container counts
                places.Add((boxes.Count, at, last[id]));
                last[id] = places.Count - 1;
            }
            boxes.Add(box);
        }
        var unseen = new List<(TargetPath At, EnabledMod Mod, bool NoRoom)>();
        foreach (var (at, mod, file) in containers)
        {
            var inside = held >= MostLists ? NoRoom : Of(Name(mod, file), file, () => Open(at, mod, file), ref unpack, ref whole);
            if (held + inside.Bytes > MostLists) inside = NoRoom;
            if (ReferenceEquals(inside, TooMuch) || ReferenceEquals(inside, NoRoom)) unseen.Add((at, mod, ReferenceEquals(inside, NoRoom)));
            else if (inside.Count > 0) Add(new(at, mod, file, inside));
        }
        if (unseen.Count > 0)
        {
            whole = false;
            unseen.RemoveAll(u => !containers.Any(c => c.Mod.Id != u.Mod.Id && OnePlace(c.At, u.At)));
            foreach (var some in unseen.GroupBy(u => u.NoRoom).Select(g => g.ToList()))
                notes.Add($"{string.Join(", ", some.Take(3).Select(u => $"{u.At} (from {u.Mod.Manifest.Name})"))}{(some.Count > 3 ? $" and {some.Count - 3} more" : "")}: too large to look into" +
                          (some[0].NoRoom ? ". Whether another mod has files of the same name inside a container is not known."
                              : $" before {(some.Count == 1 ? "it is" : "they are")} in the game. Whether another mod has files of the same name inside a container is not known until then."));
        }
        foreach (var (at, mod, entries) in changes)
        {
            // only what a container has too is worth reading
            var hit = new Dictionary<string, (byte[], long, uint, long)>(StringComparer.Ordinal);
            foreach (var entry in entries)
                if (KeyOf(entry.Entry) is var key && ids.TryGetValue(key, out var id) && PlacesOf(id).Any(p => boxes[p.Box].File is not null && boxes[p.Box].Mod.Id != mod.Id) && Brought(mod, entry) is { } its) hit[key] = its;
            if (hit.Count > 0) Add(new(at, mod, null, new Inside(Kind.Zip, [.. hit.Values]).Packed()));
        }

        List<(int Box, int At)> PlacesOf(int id)
        {
            var all = new List<(int, int)>();
            for (var p = last[id]; p >= 0; p = places[p].Before) all.Add((places[p].Box, places[p].At));
            all.Reverse();
            return all;
        }
        bool Meet(Box a, Box b) => a.Mod.Id != b.Mod.Id && a.Inside.Kind == b.Inside.Kind && a.At.Key != b.At.Key && (a.File is null ? b.File is not null : a.File.Sha256 != b.File?.Sha256) && OnePlace(a.At, b.At);
        var meets = new Dictionary<(int, int), bool>();
        // one after the other and never all at once: two containers can have all of their names in common
        IEnumerable<(int Name, int A, int AtA, int B, int AtB)> Met()
        {
            foreach (var (key, id) in ids)
            {
                if (places[last[id]].Before < 0) continue;
                List<(int Box, int At)>? who = null;
                for (var q = last[id]; who is null && q >= 0; q = places[q].Before)
                    for (var p = places[q].Before; p >= 0; p = places[p].Before)
                        if (Meets(places[p].Box, places[q].Box)) { who = PlacesOf(id); break; }
                if (who is null || (!key.Contains('/') || key.StartsWith("meta-inf/", StringComparison.Ordinal)) && AboutItself.IsMatch(key)) continue;
                for (var i = 0; i < who.Count; i++)
                    for (var j = i + 1; j < who.Count; j++)
                        if (Meets(who[i].Box, who[j].Box)) yield return (id, who[i].Box, who[i].At, who[j].Box, who[j].At);
            }
        }
        bool Meets(int a, int b) => meets.TryGetValue((a, b), out var known) ? known : meets[(a, b)] = Meet(boxes[a], boxes[b]);

        // in a .big only the size is listed. Where that is the same, the files themselves tell, as far as that is soon done
        // (both of a pair or neither: one alone says nothing)
        var (left, parts) = (MostCompared, MostParts);
        var toRead = new Dictionary<int, HashSet<int>>();
        if (boxes.Count(b => b.Inside.Kind == Kind.Big) > 1)
            foreach (var (_, a, atA, b, atB) in Met())
            {
                if (boxes[a].Inside.Kind != Kind.Big || boxes[a].Inside.SizeOf(atA) is var size && (size != boxes[b].Inside.SizeOf(atB) || size == 0)) continue;
                var missing = new[] { (Box: a, At: atA), (Box: b, At: atB) }.Where(m => !SeenParts.ContainsKey(Part(boxes[m.Box], m.At)) && toRead.GetValueOrDefault(m.Box)?.Contains(m.At) != true).ToList();
                if (missing.Count * size > left || missing.Count > parts)
                {
                    whole = false;
                    continue;
                }
                left -= missing.Count * size;
                parts -= missing.Count;
                foreach (var (box, at) in missing)
                {
                    if (!toRead.TryGetValue(box, out var its)) toRead[box] = its = [];
                    its.Add(at);
                }
            }
        foreach (var (box, its) in toRead) whole &= ReadParts(boxes[box], its, () => Open(boxes[box].At, boxes[box].Mod, boxes[box].File!), ref unpack);

        // true: they differ; false: they are the same; null: nobody has looked
        static bool? Differ(Box a, int atA, Box b, int atB)
        {
            var size = a.Inside.SizeOf(atA);
            if (size != b.Inside.SizeOf(atB)) return true;
            if (size == 0) return false;
            if (a.Inside.Kind == Kind.Zip) return a.Inside.CrcOf(atA) is var x && b.Inside.CrcOf(atB) is var y && (x == 0 || y == 0) ? null : x != y;
            return SeenParts.TryGetValue(Part(a, atA), out var one) && SeenParts.TryGetValue(Part(b, atB), out var other) ? one != other : null;
        }
        var pairs = new Dictionary<(string, string), Pair>();
        var order = new List<Pair>();
        foreach (var (name, a, atA, b, atB) in Met())
        {
            var (x, y) = (boxes[a], boxes[b]);
            if (Differ(x, atA, y, atB) is var differ && differ == false) continue;
            var who = string.CompareOrdinal(x.Mod.Id, y.Mod.Id) < 0 ? (x.Mod.Id, y.Mod.Id) : (y.Mod.Id, x.Mod.Id);
            if (!pairs.TryGetValue(who, out var pair)) order.Add(pairs[who] = pair = new());
            pair.Add(name, x, atA, y, differ is null);
        }
        notes.InsertRange(0, order.Select(Say));
        if (whole)
        {
            if (Said.Count >= MostResults) Said.Clear();
            Said[question] = notes;
        }
        return notes;
    }

    /// <summary>In one folder of the game's, with what is below it, or in the game's folder itself.</summary>
    static bool OnePlace(TargetPath a, TargetPath b)
    {
        if (a.Root != b.Root) return false;
        var (one, other) = (a.Rel.Split('/'), b.Rel.Split('/'));
        return one.Length == 1 || other.Length == 1 || one[0].Equals(other[0], StringComparison.OrdinalIgnoreCase);
    }

    static (string, long, long) Part(Box box, int at) => (Name(box.Mod, box.File!), box.Inside.OffsetOf(at), box.Inside.SizeOf(at));

    /// <summary>What two mods have in common, as far as the note needs it: how many names, and the first few.</summary>
    sealed class Pair
    {
        public const int Shown = 3;
        readonly List<string> _sure = [], _unsure = [];
        public readonly List<(Box A, Box B)> Boxes = [];
        readonly HashSet<(Box, Box)> _known = [];
        int _name = -1;
        bool _isUnsure;
        public int Count { get; private set; }
        public int Unsure { get; private set; }

        /// <summary>All that is found for one name comes in one go.</summary>
        public void Add(int name, Box a, int atA, Box b, bool unsure)
        {
            if (_known.Add((a, b))) Boxes.Add((a, b));
            if (name == _name && (unsure || !_isUnsure)) return;
            if (name == _name) Unsure--;
            else
            {
                Count++;
                if (unsure) Unsure++;
            }
            (_name, _isUnsure) = (name, unsure);
            if ((unsure ? _unsure : _sure) is { Count: < Shown } few) few.Add(a.Inside.NameOf(atA));
        }

        public IReadOnlyList<string> Names => [.. _sure.Concat(_unsure).Distinct().Take(Shown)];
    }

    static string Say(Pair pair)
    {
        static string List(IReadOnlyList<string> of, int count) => string.Join(", ", of.Take(Pair.Shown)) + (count > Pair.Shown ? ", …" : "");
        var all = pair.Boxes;
        var (one, other) = (all[0].A.Mod, all[0].B.Mod);
        string In(EnabledMod mod) => all.SelectMany(m => new[] { m.A, m.B }).Where(b => b.Mod.Id == mod.Id).Select(b => b.At.ToString()).Distinct().ToList() is var its ? List(its, its.Count) : "";
        var count = pair.Count == 1 ? "a file" : $"{pair.Count} files";
        var text = $"{one.Manifest.Name} and {other.Manifest.Name} each have {count} of the same name inside a container ({List([.. pair.Names.Select(n => Manifest.Clean(n))], pair.Count)}): {In(one)} and {In(other)}. " +
                   (pair.Unsure == 0 ? pair.Count == 1 ? "The two are not the same. " : "They are not the same. "
                       : pair.Unsure == pair.Count ? "They may differ. " : $"They are not the same ({pair.Unsure} of them only may differ). ") +
                   "Both mods go in, and the game uses one version of each. ";
        // the order that EA's own source has for Generals, and that the makers of Battle for Middle-earth mods go by. It is about one folder
        static string Folder(Box box) => box.At.Key[..(box.At.Key.LastIndexOf('/') + 1)];
        if (!all.All(m => m.A.Inside.Kind == Kind.Big && m.A.At.Root == "game" && Folder(m.A) == Folder(m.B)))
            return text + "Which one is for the game to decide; mostly the order of the containers' file names does it.";
        var first = all.Select(m => string.CompareOrdinal(m.A.At.Key, m.B.At.Key) < 0 ? m.A : m.B).DistinctBy(b => b.At.Key).ToList();
        return text + "The Generals and Battle for Middle-earth games take the one from the container whose file name comes first" + (first.Count == 1 ? $": {first[0].At.Rel.Split('/')[^1]}, from {first[0].Mod.Manifest.Name}." : ".");
    }

    static string KeyOf(string name) => ZipEdit.KeyOf(name).TrimStart('/');

    /// <summary>The same in place: how long the key at the beginning is.</summary>
    static int Key(Span<char> name)
    {
        var start = 0;
        while (start < name.Length && name[start] is '/' or '\\') start++;
        for (var i = start; i < name.Length; i++) name[i - start] = name[i] == '\\' ? '/' : char.ToLowerInvariant(name[i]);
        return name.Length - start;
    }

    /// <summary>What an "archive" step brings for one entry, as a zip would list it. Null when it can't be read now: what needs it says so.</summary>
    static (byte[] Name, long Size, uint Crc, long)? Brought(EnabledMod mod, ArchiveEntry entry)
    {
        try
        {
            var name = Encoding.UTF8.GetBytes(entry.Entry);
            if (entry.From is not null && mod.Package.Files[entry.From].Size > MostList) return (name, mod.Package.Files[entry.From].Size, 0, 0);
            var data = entry.Text is not null ? Encoding.UTF8.GetBytes(Planner.Render(entry.Text, mod)) : mod.Package.ReadFile(entry.From!);
            if (!entry.Deflated) return (name, data.Length, ZipEdit.Crc32(data), 0);
            // piece by piece: a few bytes can unpack to more than fits into memory
            using var plain = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
            var (buffer, size, crc) = (new byte[1 << 16], 0L, 0u);
            for (int n; (n = plain.Read(buffer, 0, buffer.Length)) > 0; size += n)
            {
                if (size > MostUnpacked) return null;
                crc = ZipEdit.Crc32(buffer.AsSpan(0, n), crc);
            }
            return (name, size, crc, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or GdimmException) { return null; }
    }

    /// <param name="name">what the file is known by</param>
    /// <param name="unpack">how much may still be unpacked for this plan</param>
    /// <param name="whole">false from here on when the file couldn't be read now</param>
    static Inside Of(string name, PayloadFile file, Func<Stream> open, ref long unpack, ref bool whole)
    {
        lock (Seen)
            if (Seen.FindIndex(s => s.Container == name) is >= 0 and var at)
            {
                var known = Seen[at];
                Seen.RemoveAt(at);
                Seen.Add(known);
                return known.Inside;
            }
        Inside inside;
        try
        {
            using var stream = open();
            try { inside = Read(stream, file.Size, ref unpack); }
            catch (Exception e) when (e is not (OutOfMemoryException or UnauthorizedAccessException or IOException) || e is EndOfStreamException) { inside = Nothing; }      // damaged, or made to look so: the game has to get along with it, this needn't
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or GdimmException)
        {
            whole = false;
            return Nothing;      // the mod's file can't be read now: what needs it says so
        }
        catch (OutOfMemoryException) { return NoRoom; }      // little is left, whoever has the rest
        if (ReferenceEquals(inside, TooMuch)) return inside;
        lock (Seen)
        {
            Seen.Add((name, inside));
            while (Seen.Count > 1 && Seen.Sum(s => s.Inside.Bytes + 200) > MostHeld) Seen.RemoveAt(0);
        }
        return inside;
    }

    /// <param name="length">how long the file is, whatever it says itself</param>
    static Inside Read(Stream stream, long length, ref long unpack)
    {
        var magic = new byte[4];
        if (length < 16 || stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) < 4) return Nothing;
        if (magic is [(byte)'P', (byte)'K', 3, 4] or [(byte)'P', (byte)'K', 5, 6])
        {
            if (stream.CanSeek) return ReadZip(length, (at, bytes) =>
            {
                stream.Position = at;
                stream.ReadExactly(bytes);
            });
            // the list is at the end. From a file that is packed itself there is no way there but through it
            if (length > unpack) return TooMuch;
            unpack -= length;
            var end = Last(stream, magic, length);
            return ReadZip(length, (at, bytes) =>
            {
                if (at < length - end.Length) throw new InvalidDataException();
                end.AsSpan((int)(at - (length - end.Length)), bytes.Length).CopyTo(bytes);
            });
        }
        return magic is [(byte)'B', (byte)'I', (byte)'G', (byte)'F' or (byte)'4'] ? ReadBig(stream, length) : Nothing;
    }

    /// <summary>The list of a zip, read here and not by .NET's ZipArchive, which makes an object of some hundred bytes for every entry.</summary>
    /// <param name="read">fills a buffer with what is at a place in the file</param>
    static Inside ReadZip(long length, Action<long, byte[]> read)
    {
        byte[] Bytes(long at, long count)
        {
            if (at < 0 || count < 0 || at + count > length) throw new InvalidDataException();
            var bytes = new byte[count];
            read(at, bytes);
            return bytes;
        }
        static ushort Two(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadUInt16LittleEndian(from[at..]);
        static uint Four(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadUInt32LittleEndian(from[at..]);
        static long Eight(ReadOnlySpan<byte> from, int at) => BinaryPrimitives.ReadInt64LittleEndian(from[at..]);

        // the end record, with a comment of up to 64 KB after it
        var tail = Bytes(Math.Max(0, length - 22 - ushort.MaxValue), Math.Min(length, 22 + ushort.MaxValue));
        var end = tail.Length - 22;
        while (end >= 0 && (Four(tail, end) != 0x06054b50 || end + 22 + Two(tail, end + 20) > tail.Length)) end--;
        if (end < 0) throw new InvalidDataException();
        long count = Two(tail, end + 10), size = Four(tail, end + 12), start = Four(tail, end + 16);
        if (count == ushort.MaxValue || size == uint.MaxValue || start == uint.MaxValue)
        {
            var at = length - tail.Length + end - 20;
            if (at >= 0 && Bytes(at, 20) is var locator && Four(locator, 0) == 0x07064b50)
            {
                var big = Bytes(Eight(locator, 8), 56);
                if (Four(big, 0) != 0x06064b50) throw new InvalidDataException();
                (count, size, start) = (Eight(big, 32), Eight(big, 40), Eight(big, 48));
            }
        }
        if (count is < 0 or > MostEntries || size > MostList) return Nothing;
        var list = Bytes(start, size);
        var inside = new Inside(Kind.Zip);
        for (long n = 0, at = 0; n < count; n++)
        {
            if (at + 46 > list.Length) throw new InvalidDataException();
            var entry = list.AsSpan((int)at);
            var (name, extra) = (Two(entry, 28), Two(entry, 30));
            at += 46 + name + extra + Two(entry, 32);
            if (Four(entry, 0) != 0x02014b50 || at > list.Length) throw new InvalidDataException();
            long its = Four(entry, 24);
            if (its == uint.MaxValue)
                for (var x = 46 + name; x + 4 <= 46 + name + extra; x += 4 + Two(entry, x + 2))
                    if (Two(entry, x) == 1 && Two(entry, x + 2) >= 8 && x + 12 <= 46 + name + extra) its = Eight(entry, x + 4);
            if (name is > 0 and <= MostName && entry[46 + name - 1] is not ((byte)'/' or (byte)'\\')) inside.Add(entry.Slice(46, name), its, Four(entry, 16), 0);
        }
        return inside.Trim();
    }

    /// <summary>Reads a stream to its end and gives the last of it.</summary>
    /// <param name="begun">what was read of it before</param>
    static byte[] Last(Stream stream, byte[] begun, long length)
    {
        // whole when it is small; else a ring, put in order at the end
        const int room = MostList + (1 << 17);
        var ring = new byte[(int)Math.Min(length, room)];
        begun.CopyTo(ring, 0);
        long at = begun.Length;
        while (at < length)
        {
            var place = (int)(at % ring.Length);
            var read = stream.Read(ring, place, (int)Math.Min(ring.Length - place, length - at));
            if (read == 0) throw new InvalidDataException();
            at += read;
        }
        if (stream.ReadByte() >= 0) throw new InvalidDataException();
        var first = (int)(at % ring.Length);
        if (first == 0) return ring;
        var all = new byte[ring.Length];
        ring.AsSpan(first).CopyTo(all);
        ring.AsSpan(0, first).CopyTo(all.AsSpan(ring.Length - first));
        return all;
    }

    /// <summary>"BIGF" or "BIG4", the length, how many files, where the first one is; then for each file where it is, how long it is, and its name with a zero after it.</summary>
    static Inside ReadBig(Stream stream, long length)
    {
        using var input = new BufferedStream(stream, 1 << 16);
        Span<byte> numbers = stackalloc byte[12];
        input.ReadExactly(numbers);
        var count = BinaryPrimitives.ReadUInt32BigEndian(numbers[4..]);
        if (count > MostEntries || 16 + count * 9L > length) return Nothing;
        var inside = new Inside(Kind.Big);
        var name = new byte[MostName];
        long read = 16;
        for (var n = 0; n < count; n++)
        {
            input.ReadExactly(numbers[..8]);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(numbers), size = BinaryPrimitives.ReadUInt32BigEndian(numbers[4..]);
            if (size > 0 && offset + size > length) return Nothing;
            var letters = 0;
            for (int b; (b = input.ReadByte()) != 0; name[letters++] = (byte)b)
                if (b < 0 || letters == MostName) return Nothing;
            if ((read += 9 + letters) > MostList) return Nothing;
            if (letters > 0) inside.Add(name.AsSpan(0, letters), size, 0, offset);
        }
        return inside.Trim();
    }

    /// <summary>Reads files inside a .big to know whether they are the same as others, in the order they lie there. False when not all could be read.</summary>
    static bool ReadParts(Box box, IEnumerable<int> entries, Func<Stream> open, ref long unpack)
    {
        long at = 0;
        var (all, packed) = (true, false);
        try
        {
            using var stream = open();
            packed = !stream.CanSeek;
            var buffer = new byte[1 << 16];
            foreach (var (offset, size) in entries.Select(e => (Offset: box.Inside.OffsetOf(e), Size: box.Inside.SizeOf(e))).OrderBy(e => e.Offset))
            {
                if (!packed) stream.Position = at = offset;
                else if (offset < at) continue;      // one that lies over another: no sound container has that
                else if (offset + size > unpack)
                {
                    all = false;
                    break;
                }
                for (; at < offset; at += stream.ReadAtLeast(buffer.AsSpan(0, (int)Math.Min(buffer.Length, offset - at)), 1)) { }
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                for (var rest = size; rest > 0;)
                {
                    var read = stream.ReadAtLeast(buffer.AsSpan(0, (int)Math.Min(buffer.Length, rest)), 1);
                    hash.AppendData(buffer, 0, read);
                    rest -= read;
                    at += read;
                }
                SeenParts[(Name(box.Mod, box.File!), offset, size)] = Hex.Of(hash.GetHashAndReset());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or GdimmException) { all = false; }      // then nobody knows, and it is said like that
        if (packed) unpack -= at;
        return all;
    }
}
