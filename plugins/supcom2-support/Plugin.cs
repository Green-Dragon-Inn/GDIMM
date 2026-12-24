using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gdimm.Plugins;

namespace SupCom2Support;

/// <summary>
/// The game's .enc stamps. At startup the game checks lua.scd, bp.scd and uncompiled_lua.scd against the file of the
/// same name with .enc behind it, and says "mod detected" when one doesn't fit.
///
///   .enc = base64( IV (8 bytes) + 3DES-CBC( key, IV, the archive's MD5 as 32 hex digits, without its first 8 ) )
///
/// The key is the game's own: two-key 3DES (encrypt with the first, decrypt with the second, encrypt with the first).
/// The cipher is written out in Des.cs instead of asked of the system: Wine doesn't have it, and what Windows and
/// Linux offer for a cipher this old is theirs to change.
/// A new stamp keeps the IV of the game's original one, so the same archive always gets the same stamp.
/// </summary>
public static class EncStamp
{
    static readonly byte[] KeySource = Encoding.ASCII.GetBytes("x99d#k8&9kk872h^kl1),[u!%l349u@asd");

    // encrypt with the first key, decrypt with the second, encrypt with the first
    static readonly ulong[] K1 = Des.Subkeys(KeySource.AsSpan(3, 8));
    static readonly ulong[] K2 = Des.Subkeys(KeySource.AsSpan(17, 8));

    static ulong Encrypt(ulong block) => Des.Block(Des.Block(Des.Block(block, K1), K2, reverse: true), K1);
    static ulong Decrypt(ulong block) => Des.Block(Des.Block(Des.Block(block, K1, reverse: true), K2), K1, reverse: true);

    /// <summary>The 24 characters the stamp holds, encrypted: an MD5 as 32 hex digits without its first 8.</summary>
    public static string StampText(string md5Hex, ReadOnlySpan<byte> iv)
    {
        var plain = Encoding.ASCII.GetBytes(md5Hex.ToLowerInvariant()[8..]);
        var stamp = new byte[8 + plain.Length];
        iv.CopyTo(stamp);
        var previous = BinaryPrimitives.ReadUInt64BigEndian(iv);
        for (var at = 0; at < plain.Length; at += 8)
        {
            previous = Encrypt(BinaryPrimitives.ReadUInt64BigEndian(plain.AsSpan(at)) ^ previous);
            BinaryPrimitives.WriteUInt64BigEndian(stamp.AsSpan(8 + at), previous);
        }
        return Convert.ToBase64String(stamp);
    }

    static string Md5Of(byte[] archive) => Convert.ToHexString(MD5.HashData(archive)).ToLowerInvariant();

    static byte[]? Raw(byte[]? stampFile)
    {
        if (stampFile is null) return null;
        try
        {
            var raw = Convert.FromBase64String(Encoding.ASCII.GetString(stampFile).Trim());
            return raw.Length == 32 ? raw : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static byte[] Make(byte[]? originalStamp, byte[] archive)
    {
        var raw = Raw(originalStamp) ?? throw new InvalidOperationException("the game's own stamp for this archive is missing or damaged. Steam's \"Verify integrity of game files\" brings it back");
        return Encoding.ASCII.GetBytes(StampText(Md5Of(archive), raw.AsSpan(0, 8)));
    }

    /// <summary>Does the stamp fit the archive, the way the game checks it?</summary>
    public static bool Fits(byte[]? stampFile, byte[] archive)
    {
        if (Raw(stampFile) is not { } raw) return false;
        var plain = new byte[24];
        var previous = BinaryPrimitives.ReadUInt64BigEndian(raw);
        for (var at = 0; at < 24; at += 8)
        {
            var block = BinaryPrimitives.ReadUInt64BigEndian(raw.AsSpan(8 + at));
            BinaryPrimitives.WriteUInt64BigEndian(plain.AsSpan(at), Decrypt(block) ^ previous);
            previous = block;
        }
        return plain.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Md5Of(archive)[8..]));
    }
}

public sealed class Plugin : IPlugin, IFileMaker
{
    public IReadOnlyList<string> Makes { get; } = ["enc"];

    public byte[] Make(string name, byte[]? original, byte[] source) => EncStamp.Make(original, source);

    public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new CheckPage(host)];
}

/// <summary>
/// "Is the game ready for mods from this manager?" The mods used to be installed with the SupCom 2 Mod Manager, which
/// keeps its own copies of the game's files. Both managers in one game don't mix, so this page says what the old one
/// still has in the game, and whether the game would accept its scripts as they are.
/// </summary>
sealed class CheckPage(IPluginHost host) : IPluginPage
{
    public string Title => "Game check";

    /// <summary>The archives the game checks against their stamps.</summary>
    static readonly string[] Checked = ["lua.scd", "bp.scd", "uncompiled_lua.scd"];

    static string? Find(string dir, string name) =>
        Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)) : null;

    public View Build()
    {
        var view = new View();
        var game = host.Game.GameDir;

        var old = new Section("The SupCom 2 Mod Manager", "The manager these mods were installed with before. A game can be looked after by one manager at a time.");
        var names = OldManagersMods(game, out var problem);
        if (problem is not null) old.Add(new Text(problem, Tone.Warn));
        else if (names is null) old.Add(new Text("It has never been used on this game, or has left nothing behind.", Tone.Good));
        else if (names.Count == 0) old.Add(new Text("It has no mods in this game any more.", Tone.Good));
        else
        {
            old.Add(new Text($"It still has {names.Count} mod{(names.Count == 1 ? "" : "s")} in this game: {string.Join(", ", names)}.", Tone.Problem));
            old.Add(new Text("Open the SupCom 2 Mod Manager, switch every mod off and apply. After that this manager can take over; until then it refuses, so the two don't mix.", Tone.Normal));
        }
        view.Add(old);

        var stamps = new Section("What the game checks when it starts", "Each of these archives has to fit its .enc stamp, or the game says \"mod detected\".");
        var data = Find(game, "gamedata");
        foreach (var name in Checked)
        {
            var archive = data is null ? null : Find(data, name);
            var stamp = data is null ? null : Find(data, name + ".enc");
            if (archive is null) stamps.Add(new Text($"{name}: not there.", Tone.Problem));
            else
            {
                bool fits;
                try
                {
                    fits = EncStamp.Fits(stamp is null ? null : File.ReadAllBytes(stamp), File.ReadAllBytes(archive));
                }
                catch (IOException)
                {
                    fits = false;
                }
                stamps.Add(fits ? new Text($"{name}: fits its stamp.", Tone.Good) : new Text($"{name}: does not fit its stamp. Apply your mods again; if that doesn't help, use Steam's \"Verify integrity of game files\".", Tone.Problem));
            }
        }
        stamps.Add(new Button("Check again", host.Refresh));
        view.Add(stamps);
        return view;
    }

    /// <summary>The names of the mods the old manager says it has in the game; null when there is no record of it at all.</summary>
    static List<string>? OldManagersMods(string game, out string? problem)
    {
        problem = null;
        var folder = Find(game, "SC2ModManager_backup");
        var file = folder is null ? null : Find(folder, "sc2mm_state.json");
        if (file is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file).TrimStart('\uFEFF'));
            var names = new List<string>();
            if (doc.RootElement.TryGetProperty("mods", out var mods) && mods.ValueKind == JsonValueKind.Array)
                foreach (var mod in mods.EnumerateArray())
                    names.Add(mod.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?");
            return names;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            problem = "Its record in the game folder can't be read (" + e.Message + "). Open the SupCom 2 Mod Manager and look there.";
            return [];
        }
    }
}
