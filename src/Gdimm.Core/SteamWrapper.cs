using System.Buffers.Binary;

namespace Gdimm.Core;

/// <summary>
/// Steam's DRM wrapper leaves many programs with their code encrypted on the disk; it is only readable in the running game.
/// This only tells that it is so, to say the right reason why a patch finds nothing. Nothing here takes the wrapper off.
/// </summary>
public static class SteamWrapper
{
    public const string Explained = "Steam's DRM wrapper keeps this program's code encrypted on the disk, so no patch can find anything in it, in any version of the game. " +
        "A mod for it has to change the code in memory while the game runs: as a library that a mod loader loads";

    /// <summary>
    /// Whether a Windows program has the wrapper's section (.bind) and its code looks like noise. Half of the programs that have the
    /// section have their code in plain form, and those can be patched.
    /// </summary>
    public static bool Encrypts(ReadOnlySpan<byte> exe)
    {
        if (exe.Length < 0x40 || !exe.StartsWith("MZ"u8)) return false;
        var pe = BinaryPrimitives.ReadUInt32LittleEndian(exe[0x3C..]);
        if (pe > exe.Length - 24 || !exe[(int)pe..].StartsWith("PE\0\0"u8)) return false;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(exe[((int)pe + 6)..]);
        var at = (long)pe + 24 + BinaryPrimitives.ReadUInt16LittleEndian(exe[((int)pe + 20)..]);
        var (wrapped, noise) = (false, false);
        for (var i = 0; i < count && at + 40 <= exe.Length; i++, at += 40)
        {
            var section = exe.Slice((int)at, 40);
            if (section[..8].TrimEnd((byte)0).SequenceEqual(".bind"u8))
            {
                wrapped = true;
                continue;
            }
            const uint code = 0x20;
            var (size, start) = (BinaryPrimitives.ReadUInt32LittleEndian(section[16..]), BinaryPrimitives.ReadUInt32LittleEndian(section[20..]));
            if ((BinaryPrimitives.ReadUInt32LittleEndian(section[36..]) & code) == 0 || size < 1024 || start >= exe.Length) continue;
            noise |= Entropy(exe.Slice((int)start, (int)Math.Min(Math.Min(size, 1 << 20), exe.Length - start))) > 7.5;      // measured: 8.0 encrypted, 6.4 to 6.7 plain
        }
        return wrapped && noise;
    }

    /// <summary>Bits of news in a byte: 8 for noise.</summary>
    static double Entropy(ReadOnlySpan<byte> data)
    {
        Span<int> counts = stackalloc int[256];
        counts.Clear();
        foreach (var b in data) counts[b]++;
        var sum = 0.0;
        foreach (var n in counts)
            if (n > 0) sum -= (double)n / data.Length * Math.Log2((double)n / data.Length);
        return sum;
    }
}
