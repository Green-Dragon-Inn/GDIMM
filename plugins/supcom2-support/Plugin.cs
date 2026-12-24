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
/// A new stamp keeps the IV of the game's original one, so the same archive always gets the same stamp.
/// </summary>
public static class EncStamp
{
    static readonly byte[] KeySource = Encoding.ASCII.GetBytes("x99d#k8&9kk872h^kl1),[u!%l349u@asd");

    static TripleDES Cipher()
    {
        var k1 = KeySource.AsSpan(3, 8);
        var k2 = KeySource.AsSpan(17, 8);
        var key = new byte[24];
        k1.CopyTo(key);
        k2.CopyTo(key.AsSpan(8));
        k1.CopyTo(key.AsSpan(16));
        var des = TripleDES.Create();
        des.Mode = CipherMode.CBC;
        des.Padding = PaddingMode.None;
        des.Key = key;
        return des;
    }

    static byte[] Plain(byte[] archive) => Encoding.ASCII.GetBytes(Convert.ToHexString(MD5.HashData(archive)).ToLowerInvariant()[8..]);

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
        var iv = raw.AsSpan(0, 8).ToArray();
        using var des = Cipher();
        var encrypted = des.EncryptCbc(Plain(archive), iv, PaddingMode.None);
        var stamp = new byte[32];
        iv.CopyTo(stamp, 0);
        encrypted.CopyTo(stamp, 8);
        return Encoding.ASCII.GetBytes(Convert.ToBase64String(stamp));
    }

    /// <summary>Does the stamp fit the archive, the way the game checks it?</summary>
    public static bool Fits(byte[]? stampFile, byte[] archive)
    {
        if (Raw(stampFile) is not { } raw) return false;
        using var des = Cipher();
        return des.DecryptCbc(raw.AsSpan(8), raw.AsSpan(0, 8), PaddingMode.None).AsSpan().SequenceEqual(Plain(archive));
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
