using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

public sealed record PayloadFile(string Path, long Size, string Sha256);

/// <summary>
/// A mod: one .gdimod file (a zip with mod.json, index.json and the mod's files), or the same thing as a folder.
/// </summary>
public sealed class Package
{
    public string Location { get; }
    public bool IsFolder { get; }
    public Manifest Manifest { get; }
    public IReadOnlyDictionary<string, PayloadFile> Files { get; }
    /// <summary>The game's icon and banner, when the mod brings them. They are for the manager's window and are not among <see cref="Files"/>.</summary>
    public IReadOnlyDictionary<ArtKind, PayloadFile> Art { get; }

    /// <summary>
    /// Eight hex digits that name what this build does to the game: the steps, the settings and every file's contents.
    /// The name, description, pictures and version number are not part of it, so two builds that say "1.5.0" but differ are told apart,
    /// and a re-release with only a new description is the same build.
    /// </summary>
    public string ContentId { get; }
    /// <summary>
    /// The whole of what the build id is the beginning of. Only for a mod that has something to say about the order of mods, the build id is
    /// made from this and that: signatures name this hash, and an older manager would take a file with another one for a forged one
    /// instead of saying that the mod needs a newer GDIMM.
    /// </summary>
    internal string ContentHash { get; }

    /// <summary>What the maker signed, when this file is signed (never a folder).</summary>
    public Signatures Signatures { get; private set; } = Signatures.None;
    internal string About { get; private set; } = "";

    public string Label => $"{Manifest.Name} {Manifest.Version}";
    /// <summary>How much the mod puts into the game, and in how many files.</summary>
    public long InstalledSize { get; }
    public int InstalledFiles { get; }

    /// <param name="pictures">files the index lists as pictures; in a folder they are still among the others</param>
    Package(string location, bool isFolder, Manifest manifest, Dictionary<string, PayloadFile> files, Dictionary<string, PayloadFile>? pictures = null)
    {
        Location = location;
        IsFolder = isFolder;
        Manifest = manifest;
        Files = files;
        var art = new Dictionary<ArtKind, PayloadFile>();
        foreach (var kind in ArtRules.Kinds)
            if (manifest.Game.Picture(kind) is { } path && ((pictures?.GetValueOrDefault(path) ?? files.GetValueOrDefault(path)) is { } picture)) art[kind] = picture;
        // a picture is not one of the mod's files, unless a step happens to put that same file into the game
        foreach (var picture in art.Values)
            if (!NamedByStep(manifest, picture.Path)) files.Remove(picture.Path);
        Art = art;
        CheckReferences();
        // what the mod does to the game: the files its steps name. Its documents can be reworded without becoming another build
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in manifest.Install)
        {
            if (op is CopyOp copy) used.UnionWith(Expand(copy.From).Select(f => f.File.Path));
            else if (op is DeltaOp delta) used.UnionWith(delta.Patches);
            else if (op is ArchiveOp archive) used.UnionWith(archive.Replace.Concat(archive.Add).Select(e => e.From).OfType<string>());
        }
        var docs = manifest.Docs.Select(d => d.File).ToHashSet(StringComparer.Ordinal);
        ContentHash = ComputeContentHash(manifest, files.Values.Where(f => used.Contains(f.Path) || !docs.Contains(f.Path)));
        var order = string.Concat(new[] { ("load_after", manifest.LoadAfter.Count), ("load_before", manifest.LoadBefore.Count), ("orders", manifest.Orders.Count) }
            .Where(k => k.Item2 > 0).Select(k => $"{k.Item1}={CanonicalJson.Of(manifest.Json[k.Item1])}\n"));
        ContentId = (order.Length == 0 ? ContentHash : Hashing.Sha256Text($"gdimm-order-1\ncontent={ContentHash}\n{order}"))[..8];
        InstalledSize = files.Values.Where(f => used.Contains(f.Path)).Sum(f => f.Size);
        InstalledFiles = files.Values.Count(f => used.Contains(f.Path));
    }

    static bool NamedByStep(Manifest manifest, string path) => manifest.Install.Any(op => op switch
    {
        CopyOp copy => path == copy.From || path.StartsWith(copy.From + "/", StringComparison.Ordinal),
        DeltaOp delta => delta.Patches.Contains(path),
        ArchiveOp archive => archive.Replace.Concat(archive.Add).Any(e => e.From == path),
        BuildOp build => path == build.From || path.StartsWith(build.From + "/", StringComparison.Ordinal),
        _ => false,
    });

    static readonly DateTimeOffset ZipTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static bool LooksLikePackage(string path) =>
        Directory.Exists(path) ? File.Exists(Path.Combine(path, "mod.json")) : path.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase);

    public static Package Open(string path)
    {
        var shown = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (Directory.Exists(path))
        {
            var manifestPath = Path.Combine(path, "mod.json");
            if (!File.Exists(manifestPath)) throw new GdimmException($"{shown}: there is no mod.json (for a mod) and no plugin.json (for a plugin) in this folder");
            var manifest = Manifest.Parse(File.ReadAllText(manifestPath), shown + "/mod.json", making: true);
            var files = new Dictionary<string, PayloadFile>(StringComparer.Ordinal);
            foreach (var file in PayloadOf(path))
            {
                var full = Path.Combine(path, file.Replace('/', Path.DirectorySeparatorChar));
                files[file] = new PayloadFile(file, new FileInfo(full).Length, Hashing.Sha256File(full));
            }
            return new Package(Path.GetFullPath(path), true, manifest, files);
        }
        if (!File.Exists(path)) throw new GdimmException($"{path}: no such file");
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifestEntry = zip.GetEntry("mod.json") ?? throw new GdimmException($"{shown} is not a GDIMM mod: there is no mod.json in it");
            var indexEntry = zip.GetEntry("index.json") ?? throw new GdimmException($"{shown} is not a GDIMM mod: there is no index.json in it (build it with 'gdimm-cli pack')");
            var manifest = Manifest.Parse(ReadText(manifestEntry), shown);
            if (JsonNode.Parse(ReadText(indexEntry)) is not JsonObject index || index["files"] is not JsonObject list)
                throw new GdimmException($"{shown} is damaged: its index.json can't be read");
            Dictionary<string, PayloadFile> Listed(JsonObject entries)
            {
                var files = new Dictionary<string, PayloadFile>(StringComparer.Ordinal);
                foreach (var pair in entries)
                {
                    var clean = PathRules.Normalize(pair.Key, pair.Key);
                    if (clean != pair.Key || pair.Value is not JsonObject info) throw new GdimmException($"{shown} is damaged: bad index entry '{pair.Key}'");
                    var size = info["size"]?.GetValue<long>() ?? -1;
                    var sha = info["sha256"]?.GetValue<string>() ?? "";
                    var entry = zip.GetEntry(pair.Key);
                    if (entry is null || entry.Length != size || sha.Length != 64)
                        throw new GdimmException($"{shown} is damaged: '{pair.Key}' is missing or has the wrong size. Download it again");
                    files[pair.Key] = new PayloadFile(pair.Key, size, sha);
                }
                return files;
            }
            var package = new Package(Path.GetFullPath(path), false, manifest, Listed(list), Listed(index["art"] as JsonObject ?? []));
            using var written = manifestEntry.Open();
            package.About = Signatures.About("mod", package.ContentHash, Hashing.Sha256(written), package.Files.Values.Concat(package.Art.Values));
            package.Signatures = Signatures.Read(zip.Comment, package.About);
            return package;
        }
        catch (InvalidDataException)
        {
            throw new GdimmException($"{shown} is damaged or not a mod file. Download it again");
        }
        catch (JsonException)
        {
            throw new GdimmException($"{shown} is damaged: its index.json can't be read");
        }
    }

    static string ReadText(ZipArchiveEntry entry)
    {
        if (entry.Length > 4 * 1024 * 1024) throw new GdimmException($"{entry.FullName} is far too big to be real");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>.git, .gitignore, ...: never packed.</summary>
    static bool IsHidden(string rel) => rel.Split('/').Any(part => part.StartsWith('.'));

    /// <summary>For whoever packs a folder: the files that stay out because of the dot their name, or their folder's, begins with. Git's own and the record of releases are meant to.</summary>
    public static IReadOnlyList<string> Hidden(string folder) =>
    [
        .. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
            .Where(rel => IsHidden(rel) && !rel.Split('/').Any(part => part.StartsWith(".git", StringComparison.Ordinal)) && !rel.StartsWith(".gdimm-releases", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
    ];

    static IEnumerable<string> PayloadOf(string folder)
    {
        foreach (var full in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(folder, full).Replace('\\', '/');
            if (rel is "mod.json" or "index.json") continue;
            if (IsHidden(rel)) continue;
            if (rel.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase)) continue;
            yield return PathRules.Normalize(rel, rel);
        }
    }

    static string ComputeContentHash(Manifest manifest, IEnumerable<PayloadFile> files)
    {
        var sb = new StringBuilder("gdimm-content-1\n");
        sb.Append("id=").Append(manifest.Id).Append('\n');
        sb.Append("game=").Append(manifest.Game.Key).Append('\n');
        foreach (var key in new[] { "multiplayer", "requires", "conflicts", "settings", "install" })
            sb.Append(key).Append('=').Append(CanonicalJson.Of(manifest.Json[key])).Append('\n');
        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            sb.Append(file.Path).Append('|').Append(file.Size).Append('|').Append(file.Sha256).Append('\n');
        return Hashing.Sha256Text(sb.ToString());
    }

    /// <summary>The package's files a "copy" step names: the file itself, or everything below the folder.</summary>
    public IEnumerable<(PayloadFile File, string Relative)> Expand(string from)
    {
        if (Files.TryGetValue(from, out var single))
        {
            yield return (single, "");
            yield break;
        }
        var prefix = from + "/";
        foreach (var file in Files.Values.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(f => f.Path, StringComparer.Ordinal))
            yield return (file, file.Path[prefix.Length..]);
    }

    void CheckReferences()
    {
        var problems = new List<string>();
        foreach (var op in Manifest.Install)
        {
            switch (op)
            {
                case CopyOp copy when !Expand(copy.From).Any():
                    problems.Add($"a copy step names '{copy.From}', which is not in the package");
                    break;
                case CopyOp { Expect.Count: > 0 } copy when Expand(copy.From).Count() is > 1 and var several:
                    problems.Add($"a copy step with \"expect\" copies {several} files ('{copy.From}'): its hashes are about one file, so give that file a copy step of its own");
                    break;
                case DeltaOp delta:
                    problems.AddRange(delta.Patches.Where(p => !Files.ContainsKey(p)).Select(p => $"a delta step names '{p}', which is not in the package"));
                    break;
                case ArchiveOp archive:
                    foreach (var entry in archive.Replace.Concat(archive.Add))
                        if (entry.From is not null && !Files.ContainsKey(entry.From)) problems.Add($"an archive step names '{entry.From}', which is not in the package");
                    break;
            }
        }
        foreach (var doc in Manifest.Docs)
            if (!Files.ContainsKey(doc.File)) problems.Add($"the document '{doc.File}' is not in the package");
        if (IsFolder) problems.AddRange(MakersMistakes());
        if (problems.Count > 0) throw new GdimmException($"{Label}: " + string.Join("; ", problems));
    }

    /// <summary>
    /// What only the maker of a mod is told, because the mod can be read all the same: steps that would quietly do nothing.
    /// A folder is a mod that is being made; a finished package that has one of these stays as usable as it was.
    /// </summary>
    IEnumerable<string> MakersMistakes()
    {
        foreach (var op in Manifest.Install)
        {
            if (op is BuildOp build && !Expand(build.From).Any()) yield return $"a build step names '{build.From}', which is not in the package";
            if (op is CopyOp { To.Rel: "" } copy && Files.ContainsKey(copy.From)) yield return $"the copy of the file '{copy.From}' needs a file name to copy to, like {copy.To}{copy.From[(copy.From.LastIndexOf('/') + 1)..]}";
            // a personal value may end up in an ini key and nowhere else: a line, a file in an archive or what the game is started with is the game itself
            var texts = op switch
            {
                LinesOp lines => lines.Add,
                ArchiveOp archive => [.. archive.Replace.Concat(archive.Add).Select(e => e.Text ?? "")],
                LaunchOp launch => [.. launch.Args, .. launch.Env.Values],
                _ => (IReadOnlyList<string>)[],
            };
            foreach (var personal in Manifest.Settings.Where(s => s.Personal && texts.Any(t => t.Contains("{setting." + s.Id + "}", StringComparison.Ordinal))))
                yield return $"the setting '{personal.Id}' is \"personal\", but a step that isn't an \"ini\" one writes its value. Friends could then have different files and the same multiplayer code: take \"personal\" out of the setting, or set the value with an \"ini\" step";
            foreach (var (id, value) in op.When?.Settings ?? new Dictionary<string, string>())
            {
                // steps compare with the value as it is stored: anything else is never true
                var def = Manifest.Settings.First(s => s.Id == id);
                if (def.Check(value) is { } wrong) yield return $"a step's \"when\" waits for a value that the setting '{id}' never has ({wrong})";
                else if (def.Personal && op is not IniOp)
                    yield return $"the setting '{id}' is \"personal\", but whether a step that isn't an \"ini\" one is done depends on it. Friends could then have different files and the same multiplayer code: take \"personal\" out of the setting, or the setting out of that step's \"when\"";
                else if (def.Normalize(value) != value) yield return $"a step's \"when\" compares the setting '{id}' with '{value}': write the key's code there, \"{def.Normalize(value)}\"";
            }
        }
        foreach (var overwritten in Overwritten()) yield return overwritten;
        foreach (var offLimits in NotForMods()) yield return offLimits;
        foreach (var launch in Launch.Mistakes(this)) yield return launch;
        foreach (var id in Manifest.Requires.Select(r => r.Id).Concat(Manifest.Conflicts))
            if (!Manifest.IdPattern.IsMatch(id)) yield return $"requires or conflicts names '{id}', which can't be the id of a mod (2-64 of a-z 0-9 . _ -)";
        foreach (var id in Manifest.Overrides)
        {
            if (!Manifest.IdPattern.IsMatch(id)) yield return $"overrides names '{id}', which can't be the id of a mod (2-64 of a-z 0-9 . _ -)";
            if (id == Manifest.Id) yield return "overrides names the mod itself";
            if (Manifest.Conflicts.Contains(id)) yield return $"'{id}' is in overrides and in conflicts: two mods that can't be on together have nothing to override";
        }
        foreach (var (key, ids) in new[] { ("load_after", Manifest.LoadAfter), ("load_before", Manifest.LoadBefore) })
            foreach (var id in ids)
            {
                if (!Manifest.IdPattern.IsMatch(id)) yield return $"{key} names '{id}', which can't be the id of a mod (2-64 of a-z 0-9 . _ -)";
                if (id == Manifest.Id) yield return $"{key} names the mod itself";
            }
        foreach (var id in Manifest.LoadBefore.Distinct())
        {
            if (Manifest.LoadAfter.Contains(id)) yield return $"'{id}' is in load_after and in load_before: it can only be one of them";
            if (Manifest.Requires.Any(r => r.Id == id)) yield return $"'{id}' is in requires and in load_before: what a mod requires is always loaded before it";
        }
        if (Manifest.Install.OfType<CopyOp>().FirstOrDefault(c => c.Order is null && c.To.Rel.Contains(LoadOrder.Token, StringComparison.OrdinalIgnoreCase)) is { } unnumbered)
            yield return $"the copy to {unnumbered.To} would put a file with '{LoadOrder.Token}' in its name into the game: say which order the number is from, like \"order\": \"~mods\"";
        if (Manifest.Conflicts.Contains(Manifest.Id)) yield return "conflicts names the mod itself, so it could never be switched on";
    }

    /// <summary>Steps that no manager carries out (OffLimits), by what can be told without the player's PC.</summary>
    IEnumerable<string> NotForMods()
    {
        foreach (var op in Manifest.Install)
        {
            var copied = op is CopyOp copy ? Expand(copy.From).Select(f => (To: f.Relative.Length == 0 ? copy.To : copy.To.Combine(f.Relative), f.File)).ToList() : [];
            var target = op switch { RemoveOp o => o.File, PatchOp o => o.File, DeltaOp o => o.File, IniOp o => o.File, LinesOp o => o.File, ArchiveOp o => o.File, DeriveOp o => o.File, _ => (TargetPath?)null };
            foreach (var to in copied.Select(c => c.To).Concat(target is { } one ? [one] : []))
                if (OffLimits.Why(to) is { } why)
                {
                    yield return $"{to} is off limits to mods: {why}";
                    break;
                }
            foreach (var (to, file) in copied.Where(c => c.To.Root != "game"))
                if (OffLimits.Program(to.Rel, () => File.OpenRead(Path.Combine(Location, file.Path.Replace('/', Path.DirectorySeparatorChar)))) is { } program)
                {
                    yield return $"'{file.Path}' is {program}, and mods can put programs only into {{game}}, not to {to}";
                    break;
                }
        }
    }

    /// <summary>
    /// Copy steps that put different files in one place: the later one's is the one that is there, and nothing would say so.
    /// Two steps that are never both done are fine, and so is a step that is done in fewer cases than the one before it:
    /// that is the way to write "this file, but another one when …".
    /// </summary>
    IEnumerable<string> Overwritten()
    {
        string[] all = ["windows", "proton", "linux"];
        IReadOnlyList<string> On(CopyOp op) => op.When?.Platforms is { Count: > 0 } platforms ? platforms : all;
        IReadOnlyDictionary<string, string> With(CopyOp op) => op.When?.Settings ?? new Dictionary<string, string>();
        bool BothDone(CopyOp a, CopyOp b) => On(a).Intersect(On(b)).Any() && With(a).All(s => !With(b).TryGetValue(s.Key, out var other) || other == s.Value);
        bool Within(CopyOp a, CopyOp b) => On(a).All(On(b).Contains) && With(b).All(s => With(a).TryGetValue(s.Key, out var same) && same == s.Value);

        var before = new Dictionary<string, List<(int Step, PayloadFile File)>>(StringComparer.Ordinal);
        var pairs = new Dictionary<(int, int), (string First, int Count)>();
        var steps = Manifest.Install.OfType<CopyOp>().ToList();
        for (var step = 0; step < steps.Count; step++)
        {
            var op = steps[step];
            foreach (var (file, relative) in Expand(op.From))
            {
                var target = (relative.Length == 0 ? op.To : op.To.Combine(relative)).ToString();      // as it is spelled: "pack" has a message of its own for capitals
                if (!before.TryGetValue(target, out var there)) before[target] = there = [];
                foreach (var (at, other) in there)
                {
                    if (other.Sha256 == file.Sha256 || !BothDone(steps[at], op) || Within(op, steps[at]) && !Within(steps[at], op)) continue;
                    pairs[(at, step)] = pairs.TryGetValue((at, step), out var known) ? (known.First, known.Count + 1) : ($"'{other.Path}' and '{file.Path}' are different files, and both are copied to {target}", 1);
                }
                there.Add((step, file));
            }
        }
        foreach (var (first, count) in pairs.Values)
            yield return $"{first}{(count > 1 ? $" (and so it is with {count - 1} more of these two steps' files)" : "")}. Only the later one would be there: take one out, or say in each step's \"when\" when it is done";
    }

    /// <summary>For whoever makes the mod: what is in it and does nothing. It may be meant, so it is no reason to refuse the mod.</summary>
    public IReadOnlyList<string> Unused()
    {
        var notes = new List<string>();
        var written = Manifest.Install.SelectMany(op => op switch
        {
            IniOp ini => ini.Set.Select(s => s.Value),
            LinesOp lines => lines.Add,
            ArchiveOp archive => archive.Add.Select(e => e.Text).OfType<string>(),
            LaunchOp launch => launch.Args.Concat(launch.Env.Values),
            _ => [],
        }).ToList();
        var settings = Manifest.Settings.Select(s => s.Id)
            .Where(id => !Manifest.Install.Any(op => op.When?.Settings?.ContainsKey(id) == true) && !written.Any(text => text.Contains("{setting." + id + "}", StringComparison.Ordinal))).ToList();
        if (settings.Count > 0)
            notes.Add($"no step uses the setting{(settings.Count == 1 ? "" : "s")} {string.Join(", ", settings.Select(id => $"'{id}'"))}: the player can change {(settings.Count == 1 ? "it" : "them")} and nothing happens. Write {{setting.{settings[0]}}} into a step, ask for it in a \"when\", or take {(settings.Count == 1 ? "it" : "them")} out.");

        const int named = 3;
        var files = Files.Keys.Where(f => !NamedByStep(Manifest, f) && Manifest.Docs.All(d => d.File != f) && Art.Values.All(a => a.Path != f) && !IsLicence(f)).Order(StringComparer.Ordinal).ToList();
        if (files.Count > 0)
            notes.Add($"no step uses {(files.Count == 1 ? "a file" : $"{files.Count} files")} of the package: {string.Join(", ", files.Take(named))}{(files.Count > named ? ", …" : "")}. Name {(files.Count == 1 ? "it in a step or in \"docs\", or leave it" : "them in a step or in \"docs\", or leave them")} out.");
        return notes;
    }

    /// <summary>A licence goes with what it is about, and nothing has to use it.</summary>
    static bool IsLicence(string path) =>
        Regex.IsMatch(path[(path.LastIndexOf('/') + 1)..], @"^(licen[cs]es?|copying|notices?|third[ _-]?party[ _-]?(notices?|licen[cs]es?))([ ._-].*)?$", RegexOptions.IgnoreCase);

    /// <summary>Files of the package that a step can't use as they are. Applying says so too, but then it is a player who reads it.</summary>
    void CheckContents()
    {
        foreach (var op in Manifest.Install)
        {
            var patch = "";
            try
            {
                var sources = new Dictionary<string, string>();
                foreach (var file in (op as DeltaOp)?.Patches ?? [])
                {
                    patch = $"'{file}' is ";
                    var source = Delta.ReadHeader(ReadFile(file)).SourceSha256;
                    if (!sources.TryAdd(source, file)) throw new GdimmException($"made from the same version of the game's file as '{sources[source]}': only one of the two would ever be used");
                }
                if (op is ArchiveOp archive)
                    foreach (var entry in archive.Replace.Concat(archive.Add).Where(e => e.Deflated && e.From is not null)) ZipEdit.Inflate(ReadFile(entry.From!), $"'{entry.From}'");
            }
            catch (GdimmException e)
            {
                throw new GdimmException($"{Label}: {patch}{e.Message}");
            }
        }
        // one mod's build steps that are always done, giving one name twice: the plugin can only get one of the files
        var given = new Dictionary<string, PayloadFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var build in Manifest.Install.OfType<BuildOp>().Where(b => b.When is null))
            foreach (var (file, relative) in Expand(build.From))
            {
                var name = string.Join('/', new[] { build.As, relative }.Where(p => p.Length > 0));
                if (name.Length == 0) name = file.Path[(file.Path.LastIndexOf('/') + 1)..];
                if (!given.TryAdd(build.With + "\n" + name, file) && given[build.With + "\n" + name] is var other && other.Sha256 != file.Sha256)
                    throw new GdimmException($"{Label}: '{other.Path}' and '{file.Path}' are different files, and both are given to the plugin '{build.PluginId}' as '{name}'. Rename or remove one.");
            }
    }

    PayloadFile? Find(string path) => Files.GetValueOrDefault(path) ?? Art.Values.FirstOrDefault(p => p.Path == path);

    /// <summary>
    /// The package's file, open for as long as one piece of work reads much from it: opening it reads the whole list of what is in
    /// it, and doing that for every file takes forever with thousands of them. Only the thread that does the work uses it, because
    /// a zip can't be read by two at once. It is opened when the first file is asked for, and never stays open between two pieces
    /// of work: on Windows an open file can't be replaced or deleted.
    /// </summary>
    sealed class Held(Package package) : IDisposable
    {
        readonly int _thread = Environment.CurrentManagedThreadId;
        ZipArchive? _zip;

        public bool Mine => _thread == Environment.CurrentManagedThreadId;
        public ZipArchive Zip => _zip ??= ZipFile.OpenRead(package.Location);

        public void Dispose()
        {
            package._held = null;
            _zip?.Dispose();
        }
    }

    Held? _held;

    sealed class All(List<Held> held) : IDisposable
    {
        public void Dispose() { foreach (var one in held) one.Dispose(); }
    }

    /// <summary>Until this is disposed, each of the packages is opened once at most for all that this thread reads from it.</summary>
    public static IDisposable KeepOpen(IEnumerable<Package> packages)
    {
        var held = new List<Held>();
        foreach (var package in packages.Distinct())
            // one that is kept open already stays with whoever does that
            if (!package.IsFolder && new Held(package) is var mine && Interlocked.CompareExchange(ref package._held, mine, null) is null) held.Add(mine);
        return new All(held);
    }

    /// <summary>For a plugin, which may read several files at once and on threads of its own: a stream that has nothing to do with any other.</summary>
    public Stream OpenApart(string path) =>
        _held is { Mine: true } && Find(path) is { Size: <= 1 << 20 } ? new MemoryStream(ReadFile(path), writable: false) : OpenFile(path, apart: true);

    public Stream OpenFile(string path) => OpenFile(path, apart: false);

    Stream OpenFile(string path, bool apart)
    {
        if (Find(path) is null) throw new GdimmException($"{Label}: '{path}' is not in the package");
        if (IsFolder) return File.OpenRead(Path.Combine(Location, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!apart && _held is { Mine: true } held) return held.Zip.GetEntry(path)!.Open();
        var zip = ZipFile.OpenRead(Location);
        return new OwningStream(zip.GetEntry(path)!.Open(), zip);
    }

    /// <summary>When a file in it was last changed; null when that isn't known. Packing gives every file one and the same date, so that equal mods are equal files.</summary>
    public DateTime? DateOf(string path)
    {
        if (IsFolder) return File.GetLastWriteTime(Path.Combine(Location, path.Replace('/', Path.DirectorySeparatorChar)));
        using var zip = ZipFile.OpenRead(Location);
        var date = zip.GetEntry(path)?.LastWriteTime.DateTime;
        return date == ZipTime.DateTime ? null : date;
    }

    public string ReadText(string path)
    {
        var data = ReadFile(path);
        var skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(data, skip, data.Length - skip);
    }

    public byte[] ReadFile(string path)
    {
        using var stream = OpenFile(path);
        using var memory = new MemoryStream();
        // no more than the index says: a file that is bigger than that is damaged anyway, and one made to be so could be of any size
        var size = Find(path)!.Size;
        var buffer = new byte[81920];
        for (int n; memory.Length <= size && (n = stream.Read(buffer, 0, buffer.Length)) > 0;) memory.Write(buffer, 0, n);
        var data = memory.ToArray();
        if (data.LongLength != size || Hashing.Sha256(data) != Find(path)!.Sha256) throw new GdimmException($"{Label} is damaged ('{path}' is not what its index says). Download it again");
        return data;
    }

    /// <summary>Reads every file and compares it with the index. Done once, when a mod is added.</summary>
    public void VerifyAll()
    {
        using var open = KeepOpen([this]);
        foreach (var file in Files.Values.Concat(Art.Values).DistinctBy(f => f.Path))
        {
            using var stream = OpenFile(file.Path);
            if (Hashing.Sha256(stream) != file.Sha256) throw new GdimmException($"{Label} is damaged ('{file.Path}' is not what its index says). Download it again");
        }
    }

    sealed class OwningStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); owner.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Makes the .gdimod from a folder with mod.json. The same folder always gives the same file, byte for byte.
    /// </summary>
    /// <param name="imported">made by the manager itself from a player's zip: only such a package has an id that begins with "imported."</param>
    public static Package Pack(string folder, string outputFile, Func<JsonObject, bool>? stamp = null, bool imported = false)
    {
        var source = Open(folder);
        if (!imported && source.Manifest.Id.StartsWith(Import.IdPrefix, StringComparison.Ordinal))
            throw new GdimmException($"{source.Label}: '{source.Manifest.Id}' begins with '{Import.IdPrefix}', which is for zips that players import themselves. Give the mod an id of its own (game.mod).");
        ArtRules.CheckForPacking(source.Label, source.Manifest.Game, path => source.Find(path) is null ? null : source.ReadFile(path));
        source.CheckContents();
        MakerKey.NotAmong(source.Label, source.Files.Values.Concat(source.Art.Values).Select(f => (f.Path, (Func<Stream>)(() => source.OpenFile(f.Path)))));
        // Windows has one name for Data/Readme.txt and data/readme.txt. A mod that installs both would lose one there,
        // and the manager on Linux follows the same rule, so nobody would see it happen.
        var spellings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var copy in source.Manifest.Install.OfType<CopyOp>())
        {
            foreach (var (_, relative) in source.Expand(copy.From))
            {
                var target = "{" + copy.To.Root + "}/" + (relative.Length == 0 ? copy.To.Rel : copy.To.Combine(relative).Rel);
                if (spellings.TryAdd(target, target) || spellings[target] == target) continue;
                throw new GdimmException($"{spellings[target]} and {target} differ only in capitals. Windows has one name for both, so only one of them would be installed: rename or remove one.");
            }
        }
        var manifestBytes = File.ReadAllBytes(Path.Combine(folder, "mod.json"));
        if (stamp is not null)
        {
            // the packaged mod.json may differ from the folder's in what doesn't change the mod: the version label, the build note
            var json = (JsonObject)JsonNode.Parse(manifestBytes, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            if (stamp(json)) manifestBytes = Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        var tmp = outputFile + ".gdimm-new";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputFile))!);
        using (var stream = SafeFile.Create(tmp, access: FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] data)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
                entry.LastWriteTime = ZipTime;
                using var s = entry.Open();
                s.Write(data);
            }
            Add("mod.json", manifestBytes);
            // pictures have a list of their own. Managers from before 0.4 don't read it, so they see the same build with the same fingerprint
            var pictures = source.Art.Values.Where(p => !source.Files.ContainsKey(p.Path)).DistinctBy(p => p.Path).ToList();
            static JsonObject Index(IEnumerable<PayloadFile> files) => new(files.OrderBy(f => f.Path, StringComparer.Ordinal)
                .Select(f => new KeyValuePair<string, JsonNode?>(f.Path, new JsonObject { ["size"] = f.Size, ["sha256"] = f.Sha256 })));
            var indexJson = new JsonObject { ["packed_by"] = "gdimm " + ManagerInfo.Version, ["content_id"] = source.ContentId, ["files"] = Index(source.Files.Values) };
            if (pictures.Count > 0) indexJson["art"] = Index(pictures);
            Add("index.json", Encoding.UTF8.GetBytes(indexJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            foreach (var file in source.Files.Values.Concat(pictures).OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(file.Path, CompressionLevel.SmallestSize);
                entry.LastWriteTime = ZipTime;
                using var s = entry.Open();
                using var input = source.OpenFile(file.Path);
                input.CopyTo(s);
            }
        }
        File.Move(tmp, outputFile, overwrite: true);
        return Open(outputFile);
    }
}
