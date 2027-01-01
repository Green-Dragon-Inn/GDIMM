using System.Buffers.Binary;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// What a .gdimod or .gdiplugin says about who made it. The signatures stand in the zip file's own comment, which is no part
/// of what is in the package: the build id is the same with and without them, also in managers that don't know them.
/// Each signs the same short text (<see cref="Text"/>), which names the package's contents and every key it is signed with. So a
/// signature fits no other package, and nobody can add their key beside the maker's without the maker's own.
/// </summary>
/// <param name="Keys">fingerprints of the keys whose signatures fit, in order; empty for a file that isn't signed</param>
/// <param name="Wrong">it carries a signature that doesn't fit it: it was changed after it was signed, or is damaged</param>
public sealed record Signatures(IReadOnlyList<string> Keys, bool Wrong)
{
    public static readonly Signatures None = new([], false);

    const string Family = "gdimm-signatures", Format = Family + "-1";
    const int Most = 8;

    public bool Signed => Keys.Count > 0;

    /// <summary>A fingerprint as it is shown: its first 16 digits. Compared is always the whole of it.</summary>
    public static string Short(string fingerprint) => string.Join(' ', fingerprint[..16].Chunk(4).Select(c => new string(c)));

    public string Shown => string.Join(" and ", Keys.Select(Short));

    /// <summary>The one thing that is refused whatever the player says: a file that isn't what was signed.</summary>
    internal void Check(string label)
    {
        if (Wrong) throw new GdimmException($"{label} was changed after it was signed, or is damaged, so it can't be added. Download it again, from where its maker publishes it.");
    }

    /// <summary>Which file exactly: what is in it, and whose signatures it has.</summary>
    internal string Contents(string about) => Hashing.Sha256Text(about + string.Join('\n', Keys));

    /// <summary>What is signed, but for the keys: which package this is, all of it. The version and the name are in the manifest, which the build id leaves out.</summary>
    /// <param name="content">the whole hash that the build id is the beginning of</param>
    /// <param name="manifest">the SHA-256 of mod.json or plugin.json as it is in the package</param>
    internal static string About(string kind, string content, string manifest, IEnumerable<PayloadFile> files)
    {
        var list = string.Concat(files.DistinctBy(f => f.Path).OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => $"{f.Path}|{f.Size}|{f.Sha256}\n"));
        return $"gdimm-signed-1\nkind={kind}\ncontent={content}\nmanifest={manifest}\nfiles={Hashing.Sha256Text(list)}\n";
    }

    static byte[] Text(string about, IEnumerable<string> keys) => Encoding.UTF8.GetBytes(about + string.Concat(keys.Order(StringComparer.Ordinal).Select(k => $"key={k}\n")));

    /// <summary>
    /// The signatures in a zip's comment. A comment that isn't ours, and signatures made in a way this manager doesn't know or
    /// with a key that is too small, are as good as none. One that is meant to be ours and can't be read, or doesn't fit, is Wrong.
    /// </summary>
    internal static Signatures Read(string comment, string about)
    {
        if (!comment.Contains(Family, StringComparison.Ordinal)) return None;
        var wrong = new Signatures([], true);
        try
        {
            if (JsonNode.Parse(comment, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is not JsonObject root) return wrong;
            if (root["format"]!.GetValue<string>() != Format) return None;      // a later way to write them
            var list = root["signatures"]!.AsArray();
            if (list.Count is 0 or > Most) return wrong;
            var all = list.Select(s => (Algorithm: s!["algorithm"]!.GetValue<string>(), Key: PublicKey(s["key"]!.GetValue<string>()), Signature: Convert.FromBase64String(s["signature"]!.GetValue<string>()))).ToList();
            var fingerprints = all.Select(s => Hashing.Sha256(s.Key)).ToList();
            if (fingerprints.Distinct().Count() != all.Count) return wrong;
            var text = Text(about, fingerprints);
            var fit = new List<string>();
            for (var i = 0; i < all.Count; i++)
            {
                // written anew from the bytes the fingerprint was made of, so that the key that is checked is the key that is named
                var key = new ReleaseKey(all[i].Algorithm, PemEncoding.WriteString("PUBLIC KEY", all[i].Key));
                if (!key.Counts) continue;
                if (!key.Signed(text, all[i].Signature)) return wrong;
                fit.Add(fingerprints[i]);
            }
            return fit.Count == 0 ? None : new([.. fit.Order(StringComparer.Ordinal)], false);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException)
        {
            return wrong;
        }
    }

    static byte[] PublicKey(string pem)
    {
        var at = PemEncoding.Find(pem);
        return pem[at.Label] == "PUBLIC KEY" ? Convert.FromBase64String(pem[at.Base64Data]) : throw new FormatException();
    }

    /// <summary>Signs a finished file with these keys, in place of the signatures it has. Returns what it is signed with.</summary>
    public static Signatures Sign(string file, IReadOnlyList<MakerKey> keys)
    {
        var (about, before, label) = Look(file);
        keys = [.. keys.DistinctBy(k => k.Fingerprint)];
        // the signatures name each other's keys, so one that is there can't stay as it is beside a new one
        if (before.Keys.FirstOrDefault(k => keys.All(mine => mine.Fingerprint != k)) is { } missing)
            throw new GdimmException($"{label} is signed already, with the key {Short(missing)}. To replace that key, sign with both, the old one and the new one: gdimm-cli sign FILE --key OLD --key NEW. (To leave the old one out, pack the file again.)");
        using (var zip = ZipFile.OpenRead(file)) MakerKey.NotAmong(label, zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => (e.FullName, (Func<Stream>)e.Open)));
        var text = Text(about, keys.Select(k => k.Fingerprint));
        var list = new JsonArray([.. keys.Select(k => (JsonNode)new JsonObject { ["algorithm"] = ReleaseKey.RsaPssSha256, ["key"] = k.PublicPem, ["signature"] = Convert.ToBase64String(k.Sign(text)) })]);
        var comment = new JsonObject { ["format"] = Format, ["signatures"] = list }.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var tmp = file + ".gdimm-new";
        try
        {
            File.Copy(file, tmp, overwrite: true);
            SetComment(tmp, Encoding.UTF8.GetBytes(comment));
            var after = Look(tmp).Signatures;
            if (after.Wrong || after.Keys.Count != keys.Count) throw new GdimmException($"{label} couldn't be signed: the signature doesn't fit when it is read back.");
            File.Move(tmp, file, overwrite: true);
            return after;
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    static (string About, Signatures Signatures, string Label) Look(string file)
    {
        if (Directory.Exists(file)) throw new GdimmException($"{file} is a folder. Pack it first, or sign as you pack: gdimm-cli pack DIR --sign");
        if (file.Replace(".gdimm-new", "").EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase))
        {
            var plugin = PluginInfo.Open(file);
            return (plugin.About, plugin.Signatures, plugin.Label);
        }
        var package = Package.Open(file);
        package.VerifyAll();
        return (package.About, package.Signatures, package.Label);
    }

    /// <summary>Writes a zip's comment and touches nothing else of it. It is the last thing in the file, after a record that ends with its length.</summary>
    static void SetComment(string file, byte[] comment)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        const int record = 22;
        var tail = new byte[Math.Min(stream.Length, record + ushort.MaxValue)];
        stream.Seek(-tail.Length, SeekOrigin.End);
        stream.ReadExactly(tail);
        var at = tail.Length - record;
        while (at >= 0 && !(tail.AsSpan(at, 4).SequenceEqual("PK\x05\x06"u8) && at + record + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(at + 20)) == tail.Length)) at--;
        if (at < 0) throw new GdimmException($"{Path.GetFileName(file)} is damaged: its end is missing");
        if (comment.Length > ushort.MaxValue) throw new GdimmException("That is too many signatures for one file.");
        stream.SetLength(stream.Length - tail.Length + at + record - 2);
        stream.Seek(0, SeekOrigin.End);
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)comment.Length);
        stream.Write(length);
        stream.Write(comment);
    }
}

/// <summary>The key a maker signs with: a file with an RSA private key (PEM), which stays with them.</summary>
public sealed class MakerKey
{
    public const string Variable = "GDIMM_MAKER_KEY";
    const int Bits = 3072;

    readonly RSA _key;
    public string Fingerprint { get; }
    public string PublicPem { get; }

    MakerKey(RSA key)
    {
        _key = key;
        var bytes = key.ExportSubjectPublicKeyInfo();
        (Fingerprint, PublicPem) = (Hashing.Sha256(bytes), PemEncoding.WriteString("PUBLIC KEY", bytes));
    }

    internal byte[] Sign(byte[] text) => _key.SignData(text, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    /// <summary>The file GDIMM_MAKER_KEY names, else one in the user's own settings, away from any mod's folder.</summary>
    public static string DefaultFile => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } named ? named
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), OperatingSystem.IsWindows() ? "GDIMM" : "gdimm", "maker-key.pem");

    public static MakerKey Make(string file)
    {
        file = Path.GetFullPath(file);
        GdimmException Taken() => new($"{file} is already there, and nothing is written over it: players know your mods by that key. For another key, name another file: gdimm-cli keygen FILE");
        if (File.Exists(file)) throw Taken();
        var key = RSA.Create(Bits);
        try
        {
            var dir = Path.GetDirectoryName(file)!;
            if (!Directory.Exists(dir))
            {
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
                else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(file, how);
            stream.Write(Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem() + "\n"));
        }
        catch (IOException) when (File.Exists(file)) { throw Taken(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"Couldn't write {file}: {e.Message}"); }
        return new(key);
    }

    /// <param name="file">null: the default one</param>
    public static MakerKey Load(string? file = null)
    {
        file ??= DefaultFile;
        if (!File.Exists(file)) throw new GdimmException($"There is no key at {file}. Make one with: gdimm-cli keygen");
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(file));
            key.ExportParameters(includePrivateParameters: true);      // a public key is no use here
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"{file} has no private key that GDIMM can sign with. It has to be an RSA key without a password, as \"gdimm-cli keygen\" makes it.");
        }
        if (key.KeySize < Bits) throw new GdimmException($"The key in {file} is too small ({key.KeySize} bits). It has to have at least {Bits}.");
        return new(key);
    }

    const int Searched = 16 << 20;

    // a line of its own with key material under it: a program that only has such a line among its texts isn't one
    static readonly Regex PemKey = new(@"(?:^|[\r\n\uFEFF]|\u00EF\u00BB\u00BF)[ \t]*-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----[ \t]*\r?\n\s*(?:[A-Za-z0-9+/=]+[ \t]*(?:[\r\n]|$)|[A-Za-z0-9-]+: )");

    /// <summary>
    /// A private key among a package's files would be handed to everybody. This is a guard against an accident and no more: it
    /// knows PEM text anywhere in the first 16 MB of a file (ASCII, UTF-8 or UTF-16), a file that is one key in DER form, and PKCS#12.
    /// </summary>
    /// <summary>The maker has said that a private key among the files is meant (a test server's own, say): the guard stands down.</summary>
    public static bool KeysAreMeant { get; set; }

    internal static void NotAmong(string label, IEnumerable<(string Name, Func<Stream> Open)> files)
    {
        if (KeysAreMeant) return;
        foreach (var (name, open) in files)
        {
            byte[] start;
            bool whole;
            using (var stream = open())
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[1 << 16];
                int read;
                while (memory.Length < Searched && (read = stream.Read(buffer)) > 0) memory.Write(buffer, 0, read);
                whole = memory.Length < Searched;
                start = memory.ToArray();
            }
            // not every .key: games have files of that name
            if (Path.GetExtension(name).ToLowerInvariant() is ".pfx" or ".p12" || HasPemKey(start) || whole && IsDerKey(start))
                throw new GdimmException($"{label}: there is a private key in '{name}', and everybody who gets the package would have it. Take it out. Your own signing key belongs somewhere else, like {DefaultFile}. (If the package really has to bring this file, say --with-private-keys.)");
        }
    }

    static bool HasPemKey(byte[] data)
    {
        foreach (var encoding in new[] { Encoding.Latin1, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var (words, wide) = (encoding.GetBytes("PRIVATE KEY"), encoding == Encoding.Latin1 ? 1 : 2);
            for (var at = 0; data.AsSpan(at).IndexOf(words) is >= 0 and var next; at += words.Length)
            {
                at += next;
                var from = Math.Max(at % wide, at - 200 * wide);
                var text = encoding.GetString(data, from, Math.Min(data.Length - from, 600 * wide));
                if (PemKey.IsMatch(text)) return true;
            }
        }
        return false;
    }

    /// <summary>One ASN.1 sequence, from the first byte to the last, that begins as private keys and PKCS#12 files do, and certificates and public keys don't.</summary>
    static bool IsDerKey(byte[] data)
    {
        try
        {
            var file = new AsnReader(data, AsnEncodingRules.BER);
            var inside = file.ReadSequence();
            if (file.HasData) return false;
            if (inside.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                // encrypted PKCS#8: how it is encrypted (PKCS#5 or PKCS#12), and the rest as one lump
                var how = inside.ReadSequence().ReadObjectIdentifier();
                return (how.StartsWith("1.2.840.113549.1.5.", StringComparison.Ordinal) || how.StartsWith("1.2.840.113549.1.12.1.", StringComparison.Ordinal)) && inside.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString);
            }
            if (!inside.TryReadInt32(out var version)) return false;
            var next = inside.PeekTag();
            if (next.HasSameClassAndValue(Asn1Tag.Integer)) return version is 0 or 1 && inside.ReadIntegerBytes().Length >= 64 && inside.ReadIntegerBytes().Length > 0;      // RSA
            if (next.HasSameClassAndValue(Asn1Tag.PrimitiveOctetString)) return version == 1 && inside.ReadOctetString().Length is >= 20 and <= 66;      // elliptic curve
            if (!next.HasSameClassAndValue(Asn1Tag.Sequence)) return false;
            var kind = inside.ReadSequence().ReadObjectIdentifier();
            return version == 3 ? kind.StartsWith("1.2.840.113549.1.7.", StringComparison.Ordinal)      // PKCS#12
                : version is 0 or 1 && inside.HasData && inside.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString);      // PKCS#8
        }
        catch (Exception e) when (e is AsnContentException or InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>A file that doesn't have the signature the earlier versions of the same mod or plugin had, or that goes by another name or maker under their id: only a person can say whether that is all right.</summary>
/// <param name="Contents">which file exactly the question is about</param>
public sealed record OtherSigner(string Kind, string Id, string Label, string Contents, string Question)
{
    /// <summary>What the question is about, in a few words.</summary>
    public string Title { get; init; } = "Not signed as before";
    /// <summary>The same as one sentence, for a question that is about the key first.</summary>
    internal string Also { get; init; } = "";
}
