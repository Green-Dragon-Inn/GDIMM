using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Gdimm.Core;

/// <summary>
/// What a mod's copy of a file says about itself, so that a player who has to choose between two knows more than the mods'
/// names. A library is only read, its headers and no more; nothing of it is loaded or run.
/// </summary>
static class Libraries
{
    /// <param name="Kind">whether it is a .NET library, one of another kind, or no library that can be read</param>
    /// <param name="Name">the name a .NET library is known by to the programs that use it</param>
    sealed record Header(Kind Kind, string? Name, string? Version);
    enum Kind { Unknown, Native, Net }

    const long Most = 32 * 1024 * 1024;      // the file is unpacked for it: bigger ones aren't looked into
    static readonly ConcurrentDictionary<string, Header> Seen = new(StringComparer.Ordinal);      // by the file's hash

    static bool IsLibrary(string path) => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>"mod version 1.2.0, 48 KB, file version 13.0.1.0"</summary>
    public static string Facts(Package package, PayloadFile file)
    {
        var facts = new List<string> { $"mod version {package.Manifest.Version}", file.Size < 10240 ? $"{file.Size} bytes" : ByteSize.Of(file.Size) };
        try
        {
            if (package.DateOf(file.Path) is { } date) facts.Add("from " + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        if ((IsLibrary(file.Path) || file.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) && Of(package, file).Version is { } version) facts.Add("file version " + version);
        return string.Join(", ", facts);
    }

    /// <summary>
    /// Libraries of one name from several mods, in different places below one folder (not the game's folder itself): each is
    /// a file of its own, so nothing is in the way of both, but a mod loader that looks into every folder uses only one of them.
    /// Left out are libraries that aren't .NET ones, which are loaded by their place, and .NET ones that only have the file's name in common.
    /// </summary>
    public static IEnumerable<string> SameName(IReadOnlyList<(TargetPath At, EnabledMod Mod, PayloadFile File)> files)
    {
        static string[] FolderOf(TargetPath at) => at.Rel.Split('/')[..^1];
        foreach (var group in files.Where(f => IsLibrary(f.At.Rel)).GroupBy(f => f.At.Rel[(f.At.Rel.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase))
        {
            var all = group.ToList();
            bool Meets((TargetPath At, EnabledMod Mod, PayloadFile File) a, (TargetPath At, EnabledMod Mod, PayloadFile File) b)
            {
                if (a.Mod.Id == b.Mod.Id || a.File.Sha256 == b.File.Sha256 || a.At.Root != b.At.Root || a.At.Key == b.At.Key) return false;
                var (one, other) = (FolderOf(a.At), FolderOf(b.At));
                if (one.Length == 0 || other.Length == 0 || !one[0].Equals(other[0], StringComparison.OrdinalIgnoreCase)) return false;
                var (x, y) = (Of(a.Mod.Package, a.File), Of(b.Mod.Package, b.File));
                return x.Kind != Kind.Native && y.Kind != Kind.Native && (x.Name is null || y.Name is null || x.Name.Equals(y.Name, StringComparison.OrdinalIgnoreCase));
            }
            var met = all.Where(a => all.Any(b => Meets(a, b))).OrderBy(a => a.At.Rel, StringComparer.Ordinal).ToList();
            if (met.Count == 0) continue;
            var places = met.DistinctBy(m => m.At.Key).Select(m => string.Join('/', FolderOf(m.At)) + (Of(m.Mod.Package, m.File).Version is { } version ? $": version {version}" : "")).ToList();
            yield return $"{PlanReport.Names([.. met.Select(m => m.Mod.Manifest.Name).Distinct()])} each bring their own {group.Key}, and they are not the same ({string.Join("; ", places.Take(4))}{(places.Count > 4 ? "; …" : "")}). " +
                         "All of them go in. Many mod loaders use only one of several libraries with one name, so if one of these mods doesn't work, this can be why.";
        }
    }

    static Header Of(Package package, PayloadFile file)
    {
        if (Seen.TryGetValue(file.Sha256, out var known)) return known;
        var header = new Header(Kind.Unknown, null, null);
        if (file.Size > Most) return header;
        try { header = Read(package.ReadFile(file.Path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or GdimmException) { return header; }      // the mod's file can't be read now: what needs it says so
        return Seen[file.Sha256] = header;
    }

    static Header Read(byte[] data)
    {
        if (data is not [(byte)'M', (byte)'Z', ..]) return new(Kind.Unknown, null, null);
        try
        {
            using var pe = new PEReader(new MemoryStream(data, writable: false));
            if (pe.PEHeaders.PEHeader is null) return new(Kind.Unknown, null, null);
            var version = VersionOf(pe);
            if (!pe.HasMetadata || pe.GetMetadataReader() is not { IsAssembly: true } metadata) return new(Kind.Native, null, version);
            var assembly = metadata.GetAssemblyDefinition();
            return new(Kind.Net, metadata.GetString(assembly.Name), version ?? assembly.Version.ToString());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new(Kind.Unknown, null, null);      // whatever is wrong with it, it is a mod's file and not read for anything that matters
        }
    }

    /// <summary>The version that Windows shows in a file's properties: a few numbers with a mark before them, among its resources.</summary>
    static string? VersionOf(PEReader pe)
    {
        if (pe.PEHeaders.PEHeader!.ResourceTableDirectory is not { Size: > 0 } at) return null;
        var found = pe.GetSectionData(at.RelativeVirtualAddress).GetContent().AsSpan();
        found = found[..Math.Min(found.Length, at.Size)];
        var mark = found.IndexOf((ReadOnlySpan<byte>)[0xBD, 0x04, 0xEF, 0xFE, 0x00, 0x00, 0x01, 0x00]);
        if (mark < 0 || found.Length < mark + 16) return null;
        var (high, low) = (BinaryPrimitives.ReadUInt32LittleEndian(found[(mark + 8)..]), BinaryPrimitives.ReadUInt32LittleEndian(found[(mark + 12)..]));
        return (high, low) == (0, 0) ? null : $"{high >> 16}.{high & 0xFFFF}.{low >> 16}.{low & 0xFFFF}";
    }
}
