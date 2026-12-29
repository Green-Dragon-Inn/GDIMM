using System.Buffers.Binary;

namespace Gdimm.Core;

/// <summary>The two pictures of its game a mod or plugin can bring for the manager's window. Neither goes into the game.</summary>
public enum ArtKind
{
    /// <summary>Square, for the list on the left.</summary>
    Icon,
    /// <summary>Wide, for the game's tile in the Library: the shape Steam uses in its search results (231×87).</summary>
    Banner,
}

/// <summary>What a picture has to be. Checked when a mod is packed, and again before the window draws one: mods come from other people.</summary>
public static class ArtRules
{
    /// <summary>Width by height of a banner: Steam's small capsule, 231×87.</summary>
    public const double BannerShape = 231.0 / 87.0;
    const int MaxSide = 4096;

    public static readonly ArtKind[] Kinds = [ArtKind.Icon, ArtKind.Banner];

    public static string Word(ArtKind kind) => kind == ArtKind.Icon ? "icon" : "banner";

    static long MaxBytes(ArtKind kind) => kind == ArtKind.Icon ? 512 * 1024 : 2 * 1024 * 1024;

    /// <summary>Width and height from the file's own header; null when it is neither a PNG nor a JPEG.</summary>
    public static (int Width, int Height)? Measure(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (data.Length >= 24 && data[..8].SequenceEqual(png) && data[12..16].SequenceEqual("IHDR"u8))
            return (BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        // a JPEG is a row of blocks, each with its length; the one that starts the picture (SOF) has the size
        var at = 2;
        while (at + 9 < data.Length)
        {
            if (data[at] != 0xFF) return null;
            var marker = data[at + 1];
            if (marker == 0xFF) { at++; continue; }                                  // padding
            if (marker is 0x01 or >= 0xD0 and <= 0xD8) { at += 2; continue; }        // blocks without a length
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]));
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2) return null;
            at += 2 + length;
        }
        return null;
    }

    /// <summary>null when the picture can be used, else why not.</summary>
    public static string? Problem(ArtKind kind, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes(kind)) return $"is {data.Length / 1024} KB; {(kind == ArtKind.Icon ? "an icon" : "a banner")} can be {MaxBytes(kind) / 1024} KB at most";
        if (Measure(data) is not var (width, height)) return "is not a PNG or JPEG picture";
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide) return $"is {width}×{height}; {MaxSide}×{MaxSide} is the most";
        return null;
    }

    /// <summary>What the mod maker should know about a picture that can be used but won't look its best; null when it is fine.</summary>
    public static string? Advice(ArtKind kind, ReadOnlySpan<byte> data)
    {
        if (Measure(data) is not var (width, height)) return null;
        if (kind == ArtKind.Icon)
            return width != height ? $"the icon is {width}×{height}, not square: its edges will be cut off" : width < 32 ? $"the icon is only {width}×{height}: 128×128 looks sharp everywhere" : null;
        var shape = (double)width / height;
        if (shape is < 2.1 or > 3.2) return $"the banner is {width}×{height}: a good part of it will be cut off. The shape is 231×87, like 924×348";
        return width < 400 ? $"the banner is only {width}×{height}: 924×348 looks sharp everywhere" : null;
    }

    /// <summary>Stops a package from being made with a picture that isn't there or can't be used.</summary>
    internal static void CheckForPacking(string label, GameRef game, Func<string, byte[]?> read)
    {
        foreach (var kind in Kinds)
        {
            if (game.Picture(kind) is not { } path) continue;
            var data = read(path) ?? throw new GdimmException($"{label}: game.{Word(kind)} names '{path}', which is not in the package");
            if (Problem(kind, data) is { } problem) throw new GdimmException($"{label}: game.{Word(kind)}: '{path}' {problem}");
        }
    }
}

/// <summary>One picture there is for a game, and which mods and plugins bring it (the same picture from several is one).</summary>
public sealed record GameArt(ArtKind Kind, string Sha256, IReadOnlyList<string> From, IReadOnlyList<string> Ids, Func<byte[]> ReadFile)
{
    /// <summary>The picture's bytes, checked against the package's index and against what a picture may be.</summary>
    public byte[] Read()
    {
        var data = ReadFile();
        if (ArtRules.Problem(Kind, data) is { } problem) throw new GdimmException($"The {ArtRules.Word(Kind)} from {From[0]} {problem}.");
        return data;
    }
}
