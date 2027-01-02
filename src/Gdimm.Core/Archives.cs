using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Gdimm.Core;

/// <summary>One entry of a zip archive, as its directory and its own header describe it.</summary>
public sealed record ZipEntryInfo(string Name, byte[] NameBytes, uint ExternalAttributes, ushort DirTime, ushort DirDate,
    int Offset, int RawLength, ushort Flag, ushort Method, ushort Time, ushort Date, uint Crc, uint CompressedSize, uint Size, int DirOffset, int DirLength)
{
    public string Key => ZipEdit.KeyOf(Name);
}

/// <summary>
/// Changes entries inside a zip archive without unpacking it. Many games keep their files in archives that are zips
/// under another name (Supreme Commander's .scd). A mod that changes three scripts in a 5 MB archive ships the three
/// scripts; the archive is put together here, from the game's own one, every time.
///
/// Everything that isn't replaced is copied byte for byte, in the original order, so the result depends on nothing but
/// the original and the new entries: the same on every PC and every system. Nothing is compressed here for the same
/// reason. An entry comes already deflated from the package, or is written as deflate's "stored" blocks, which any
/// reader of a zip understands.
/// </summary>
public static class ZipEdit
{
    /// <summary>What goes into an archive: the raw deflate stream of a file, with its checksum and real size.</summary>
    public sealed record NewEntry(string Name, byte[] Deflated, uint Crc, uint Size)
    {
        public string Key => KeyOf(Name);
        public bool SameAs(NewEntry other) => Crc == other.Crc && Size == other.Size && Deflated.AsSpan().SequenceEqual(other.Deflated);
    }

    /// <summary>Archives name entries with either slash and in any capitals; the game doesn't tell them apart.</summary>
    public static string KeyOf(string name) => name.Replace('\\', '/').ToLowerInvariant();

    static readonly uint[] CrcTable = MakeCrcTable();

    static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    /// <param name="before">the checksum of what came before this piece</param>
    public static uint Crc32(ReadOnlySpan<byte> data, uint before = 0)
    {
        var crc = before ^ 0xFFFFFFFFu;
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>A file as a deflate stream that isn't compressed: "stored" blocks of up to 65535 bytes.</summary>
    public static byte[] StoredDeflate(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream(data.Length + 5 * (data.Length / 65535 + 1));
        var at = 0;
        do
        {
            var length = Math.Min(65535, data.Length - at);
            var last = at + length == data.Length;
            output.WriteByte(last ? (byte)1 : (byte)0);
            output.WriteByte((byte)length);
            output.WriteByte((byte)(length >> 8));
            output.WriteByte((byte)~length);
            output.WriteByte((byte)(~length >> 8));
            output.Write(data.Slice(at, length));
            at += length;
        } while (at < data.Length);
        return output.ToArray();
    }

    public static byte[] Inflate(byte[] deflated, string shown)
    {
        try
        {
            using var input = new DeflateStream(new MemoryStream(deflated), CompressionMode.Decompress);
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new GdimmException($"{shown} is not a deflate stream (\"packed\": \"deflate\" means the file is already compressed the way a zip stores it)");
        }
    }

    public static NewEntry FromPlain(string name, byte[] data) => new(name, StoredDeflate(data), Crc32(data), (uint)data.Length);

    /// <summary>An entry that comes compressed from the package. It is unpacked once here, to know its size and checksum and that it is sound.</summary>
    public static NewEntry FromDeflated(string name, byte[] deflated, string shown)
    {
        var plain = Inflate(deflated, shown);
        return new NewEntry(name, deflated, Crc32(plain), (uint)plain.Length);
    }

    static ushort U16(byte[] z, int at) => BinaryPrimitives.ReadUInt16LittleEndian(z.AsSpan(at));
    static uint U32(byte[] z, int at) => BinaryPrimitives.ReadUInt32LittleEndian(z.AsSpan(at));

    static int FindEnd(byte[] z)
    {
        for (var i = z.Length - 22; i >= Math.Max(0, z.Length - 65557); i--)
            if (U32(z, i) == 0x06054b50) return i;
        throw new GdimmException("is not a zip archive");
    }

    /// <summary>The entries of an archive, in the order of its directory.</summary>
    public static List<ZipEntryInfo> Index(byte[] z)
    {
        var end = FindEnd(z);
        var count = U16(z, end + 10);
        var at = (long)U32(z, end + 16);
        if (count == 0xFFFF || at == 0xFFFFFFFF) throw new GdimmException("is a zip64 archive, which the manager can't change yet");
        var entries = new List<ZipEntryInfo>(count);
        for (var n = 0; n < count; n++)
        {
            if (at + 46 > z.Length || U32(z, (int)at) != 0x02014b50) throw new GdimmException("has a damaged directory");
            var p = (int)at;
            int nameLength = U16(z, p + 28), extraLength = U16(z, p + 30), commentLength = U16(z, p + 32);
            var nameBytes = z.AsSpan(p + 46, nameLength).ToArray();
            var local = (long)U32(z, p + 42);
            if (local + 30 > z.Length || U32(z, (int)local) != 0x04034b50) throw new GdimmException("has a damaged entry");
            var l = (int)local;
            var flag = U16(z, l + 6);
            if ((flag & 8) != 0) throw new GdimmException("is written in a way the manager can't change yet (sizes after the data)");
            var compressed = U32(z, l + 18);
            var raw = 30L + U16(z, l + 26) + U16(z, l + 28) + compressed;
            if (local + raw > z.Length) throw new GdimmException("has a damaged entry");
            entries.Add(new ZipEntryInfo(
                (flag & 0x800) != 0 ? Encoding.UTF8.GetString(nameBytes) : Encoding.Latin1.GetString(nameBytes), nameBytes,
                U32(z, p + 38), U16(z, p + 12), U16(z, p + 14), l, (int)raw, flag, U16(z, l + 8), U16(z, l + 10), U16(z, l + 12), U32(z, l + 14), compressed, U32(z, l + 22), p, 46 + nameLength + extraLength + commentLength));
            at += 46 + nameLength + extraLength + commentLength;
        }
        return entries;
    }

    const ushort FixedDate = (1 << 5) | 1;      // 1 January 1980: a new entry has no time of its own, so the same input gives the same archive

    /// <summary>
    /// The archive with entries replaced and others added at the end. <paramref name="stock"/> is null for an archive
    /// that is made from nothing.
    /// </summary>
    public static byte[] Build(byte[]? stock, IReadOnlyDictionary<string, NewEntry> replace, IReadOnlyList<NewEntry> add)
    {
        var index = stock is null ? [] : Index(stock);
        var body = new MemoryStream((stock?.Length ?? 0) + replace.Values.Sum(r => r.Deflated.Length) + add.Sum(a => a.Deflated.Length) + 1024);
        var directory = new MemoryStream();
        var buffer = new byte[46];
        var total = 0;

        void Local(ushort flag, ushort time, ushort date, NewEntry entry, byte[] name)
        {
            var b = buffer.AsSpan(0, 30);
            BinaryPrimitives.WriteUInt32LittleEndian(b, 0x04034b50);
            BinaryPrimitives.WriteUInt16LittleEndian(b[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(b[6..], flag);
            BinaryPrimitives.WriteUInt16LittleEndian(b[8..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(b[10..], time);
            BinaryPrimitives.WriteUInt16LittleEndian(b[12..], date);
            BinaryPrimitives.WriteUInt32LittleEndian(b[14..], entry.Crc);
            BinaryPrimitives.WriteUInt32LittleEndian(b[18..], (uint)entry.Deflated.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(b[22..], entry.Size);
            BinaryPrimitives.WriteUInt16LittleEndian(b[26..], (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(b[28..], 0);
            body.Write(b);
            body.Write(name);
            body.Write(entry.Deflated);
        }

        void Listed(ushort flag, ushort method, ushort time, ushort date, uint crc, uint compressed, uint size, byte[] name, uint attributes, long offset)
        {
            if (offset > uint.MaxValue) throw new GdimmException("would become larger than 4 GB, which the manager can't write yet");
            var b = buffer.AsSpan(0, 46);
            b.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(b, 0x02014b50);
            BinaryPrimitives.WriteUInt16LittleEndian(b[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(b[6..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(b[8..], flag);
            BinaryPrimitives.WriteUInt16LittleEndian(b[10..], method);
            BinaryPrimitives.WriteUInt16LittleEndian(b[12..], time);
            BinaryPrimitives.WriteUInt16LittleEndian(b[14..], date);
            BinaryPrimitives.WriteUInt32LittleEndian(b[16..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(b[20..], compressed);
            BinaryPrimitives.WriteUInt32LittleEndian(b[24..], size);
            BinaryPrimitives.WriteUInt16LittleEndian(b[28..], (ushort)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(b[38..], attributes);
            BinaryPrimitives.WriteUInt32LittleEndian(b[42..], (uint)offset);
            directory.Write(b);
            directory.Write(name);
            total++;
        }

        foreach (var entry in index)
        {
            var offset = body.Length;
            if (replace.TryGetValue(entry.Key, out var with))
            {
                // the entry keeps its name as the archive spells it, and its date
                Local(0, entry.DirTime, entry.DirDate, with, entry.NameBytes);
                Listed(0, 8, entry.DirTime, entry.DirDate, with.Crc, (uint)with.Deflated.Length, with.Size, entry.NameBytes, entry.ExternalAttributes, offset);
            }
            else
            {
                // untouched: its data and its line in the directory are copied as they are, only its place in the file is new
                if (offset > uint.MaxValue) throw new GdimmException("would become larger than 4 GB, which the manager can't write yet");
                body.Write(stock!, entry.Offset, entry.RawLength);
                var line = stock.AsSpan(entry.DirOffset, entry.DirLength).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(line.AsSpan(42), (uint)offset);
                directory.Write(line);
                total++;
            }
        }
        foreach (var entry in add)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var flag = (ushort)(name.Length == entry.Name.Length ? 0 : 0x800);
            var offset = body.Length;
            Local(flag, 0, FixedDate, entry, name);
            Listed(flag, 8, 0, FixedDate, entry.Crc, (uint)entry.Deflated.Length, entry.Size, name, 0, offset);
        }
        if (total >= 0xFFFF) throw new GdimmException("would have more than 65534 entries, which the manager can't write yet");

        // the archive's own comment stays
        var comment = Array.Empty<byte>();
        if (stock is not null)
        {
            var end = FindEnd(stock);
            comment = stock.AsSpan(end + 22, Math.Min(U16(stock, end + 20), stock.Length - end - 22)).ToArray();
        }
        var directoryOffset = body.Length;
        if (directoryOffset > uint.MaxValue) throw new GdimmException("would become larger than 4 GB, which the manager can't write yet");
        directory.Position = 0;
        directory.CopyTo(body);
        var tail = buffer.AsSpan(0, 22);
        tail.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(tail, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(tail[8..], (ushort)total);
        BinaryPrimitives.WriteUInt16LittleEndian(tail[10..], (ushort)total);
        BinaryPrimitives.WriteUInt32LittleEndian(tail[12..], (uint)directory.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(tail[16..], (uint)directoryOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(tail[20..], (ushort)comment.Length);
        body.Write(tail);
        body.Write(comment);
        return body.ToArray();
    }
}
