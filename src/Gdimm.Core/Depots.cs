using System.Buffers.Binary;
using System.Text;

namespace Gdimm.Core;

/// <summary>One file as Steam installed it. The path has forward slashes.</summary>
public sealed record DepotFile(string Path, long Size, uint Flags)
{
    public bool IsFolder => (Flags & 64) != 0;
    /// <summary>The game's settings file or a link: another size than Steam's is no change to repair.</summary>
    public bool MayDiffer => (Flags & (1 | 2 | 512)) != 0;
}

/// <summary>
/// Steam's own list of what a depot contains (depotcache/DEPOT_MANIFEST.manifest in Steam's folder): the files of the
/// installed version, by name and size. It says which files in a game's folder come from Steam, without asking Steam.
/// </summary>
public static class DepotManifest
{
    const uint Payload = 0x71F617D0, Metadata = 0x1F4812BE, End = 0x32C415AB;

    public static IReadOnlyList<DepotFile> Read(byte[] data)
    {
        try
        {
            ReadOnlySpan<byte> rest = data;
            var files = new List<DepotFile>();
            var (payloads, complete) = (0, false);
            while (rest.Length >= 4)
            {
                var magic = BinaryPrimitives.ReadUInt32LittleEndian(rest);
                if (magic == End)
                {
                    complete = true;
                    break;
                }
                var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]));
                var section = rest.Slice(8, length);
                rest = rest[(8 + length)..];
                if (magic == Payload)
                {
                    payloads++;
                    while (Field(ref section, out var field, out _, out var value))
                        if (field == 1) files.Add(FileOf(value));
                }
                else if (magic == Metadata)
                {
                    while (Field(ref section, out var field, out var number, out _))
                        if (field == 4 && number != 0) throw new GdimmException("the file names in Steam's list are encrypted");
                }
            }
            if (payloads == 0 || !complete) throw new GdimmException("Steam's list of the game's files is not complete");
            return files;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new GdimmException("Steam's list of the game's files can't be read");
        }
    }

    static DepotFile FileOf(ReadOnlySpan<byte> entry)
    {
        var (name, size, flags) = ("", 0L, 0u);
        while (Field(ref entry, out var field, out var number, out var value))
        {
            if (field == 1) name = Encoding.UTF8.GetString(value).TrimEnd('\0').Replace('\\', '/').Trim('/');
            else if (field == 2) size = (long)number;
            else if (field == 3) flags = (uint)number;
        }
        if (name.Length == 0) throw new GdimmException("Steam's list of the game's files has a file without a name");
        return new DepotFile(name, size, flags);
    }

    /// <summary>The next field of a protocol buffer: a number, or a run of bytes.</summary>
    static bool Field(ref ReadOnlySpan<byte> data, out int field, out ulong number, out ReadOnlySpan<byte> value)
    {
        field = 0;
        number = 0;
        value = default;
        if (data.IsEmpty) return false;
        var tag = Number(ref data);
        field = (int)(tag >> 3);
        switch (tag & 7)
        {
            case 0:
                number = Number(ref data);
                break;
            case 1:
                data = data[8..];
                break;
            case 2:
                var length = checked((int)Number(ref data));
                value = data[..length];
                data = data[length..];
                break;
            case 5:
                data = data[4..];
                break;
            default:
                throw new GdimmException("Steam's list of the game's files can't be read");
        }
        return true;
    }

    static ulong Number(ref ReadOnlySpan<byte> data)
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var b = data[0];
            data = data[1..];
            result |= (ulong)(b & 127) << shift;
            if (b < 128) return result;
        }
        throw new OverflowException();
    }
}

/// <summary>What Steam installed into one game's folder.</summary>
public sealed class SteamFiles
{
    public Dictionary<string, DepotFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The folders those files are in, without the game's folder itself.</summary>
    public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The same without the folders that Steam makes empty, for the game to put its own files in.</summary>
    public HashSet<string> FoldersWithFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    void Add(DepotFile file)
    {
        if (file.IsFolder) Folders.Add(file.Path);
        // two depots can bring the same file; which one won is for Steam to know, so either size is right
        else if (!Files.TryAdd(file.Path, file) && Files[file.Path].Size != file.Size) Files[file.Path] = file with { Flags = file.Flags | 1 };
        for (var at = file.Path.LastIndexOf('/'); at > 0; at = file.Path.LastIndexOf('/', at - 1))
        {
            Folders.Add(file.Path[..at]);
            if (!file.IsFolder) FoldersWithFiles.Add(file.Path[..at]);
        }
    }

    /// <summary>Reads Steam's lists for the installed version of a game. When one is missing nothing is guessed: that is an error.</summary>
    public static SteamFiles Of(int appId, string gameDir)
    {
        const string instead = "Steam's \"Verify integrity of game files\" still works; what other mods added has to be deleted by hand.";
        var installed = Steam.Games().FirstOrDefault(g => g.AppId == appId) ?? throw new GdimmException("Steam doesn't have this game installed.");
        var steamapps = Path.Combine(installed.Library, "steamapps");
        var result = new SteamFiles();
        var caches = Steam.Roots().Concat(Steam.Libraries()).Select(r => Path.Combine(r, "depotcache")).Distinct().Where(Directory.Exists).ToList();
        // games can share a folder (a game and its expansion): then the files of all of them are Steam's
        foreach (var manifest in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
        {
            VdfNode? state;
            try { state = VdfNode.Parse(File.ReadAllText(manifest))["AppState"]; }
            catch (GdimmException) { continue; }
            if (state?["installdir"]?.Value is not { Length: > 0 } folder || !Path.Combine(steamapps, "common", folder).Equals(installed.Dir, StringComparison.OrdinalIgnoreCase)) continue;
            var name = state["name"]?.Value ?? "The game";
            // 4: fully installed; the others: an update is running or being written
            if (!long.TryParse(state["StateFlags"]?.Value, out var flags) || (flags & 4) == 0 || (flags & (256 | 1024 | 0x100000 | 0x200000)) != 0)
                throw new GdimmException($"Steam is still installing or updating {name}. Try again when it has finished.");
            foreach (var (depot, info) in state["InstalledDepots"]?.Children ?? [])
            {
                var file = info["manifest"]?.Value is { Length: > 0 } id && id.All(char.IsAsciiDigit) && depot.All(char.IsAsciiDigit)
                    ? caches.Select(c => Path.Combine(c, $"{depot}_{id}.manifest")).FirstOrDefault(File.Exists) : null;
                if (file is null) throw new GdimmException($"Steam's list of the files of {name} isn't on this PC (depot {depot}), so GDIMM can't tell which files are Steam's. {instead}");
                try
                {
                    foreach (var entry in DepotManifest.Read(File.ReadAllBytes(file))) result.Add(entry);
                }
                catch (GdimmException e)
                {
                    throw new GdimmException($"{name}: {e.Message} ({Path.GetFileName(file)}). {instead}");
                }
            }
        }
        if (result.Files.Count == 0) throw new GdimmException($"Steam has no list of this game's files. {instead}");
        return result;
    }
}
