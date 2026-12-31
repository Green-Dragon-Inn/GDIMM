using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>
/// A plugin: a page of tools for one game, made by one of us and added to the manager like a mod. It is for what a mod
/// can't be, because a mod is only a list of file changes: reading a game's saves, trading codes between players,
/// starting the game in a special way.
///
/// A plugin is a program (a .NET library the manager loads). It can do whatever the player can. That is a deliberate
/// difference from mods, and the manager says so when one is added.
/// </summary>
public sealed class PluginInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required ModVersion Version { get; init; }
    public required IReadOnlyList<string> Authors { get; init; }
    public required string Description { get; init; }
    public required GameRef Game { get; init; }
    /// <summary>The library to load, and the class in it that is the plugin.</summary>
    public required string AssemblyFile { get; init; }
    public required string TypeName { get; init; }
    public ModVersion? MinManager { get; init; }
    public string? Updates { get; init; }
    /// <summary>The folder (an installed or unpacked plugin) or the .gdiplugin file.</summary>
    public required string Location { get; init; }
    public required IReadOnlyDictionary<string, PayloadFile> Files { get; init; }
    /// <summary>Made from every file but the game's pictures: new pictures alone don't make another build.</summary>
    public required string ContentId { get; init; }

    /// <summary>The game's icon or banner, when the plugin brings one.</summary>
    public PayloadFile? Art(ArtKind kind) => Game.Picture(kind) is { } path ? Files.GetValueOrDefault(path) : null;

    public byte[] ReadFile(string path)
    {
        byte[] data;
        if (IsFolder) data = File.ReadAllBytes(Path.Combine(Location, path.Replace('/', Path.DirectorySeparatorChar)));
        else
        {
            using var zip = ZipFile.OpenRead(Location);
            using var stream = zip.GetEntry(path)!.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            data = memory.ToArray();
        }
        return Hashing.Sha256(data) == Files[path].Sha256 ? data : throw new GdimmException($"{Label} was changed ('{path}').");
    }

    public string Label => $"{Name} {Version}";
    public bool IsFolder => Directory.Exists(Location);
    public string AssemblyPath => Path.Combine(Location, AssemblyFile.Replace('/', Path.DirectorySeparatorChar));

    public static bool IsPluginFile(string path) =>
        path.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase) || (Directory.Exists(path) && File.Exists(Path.Combine(path, "plugin.json")));

    static PluginInfo Parse(string json, string shown, string location, Dictionary<string, PayloadFile> files, bool making = false)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = !making }) as JsonObject
                   ?? throw new GdimmException($"{shown}: expected a JSON object");
        }
        catch (JsonException e)
        {
            throw new GdimmException($"{shown} is not valid JSON: {e.Message}");
        }
        var reader = new Manifest.Reader();
        var format = reader.Str(root, "format", "", required: true);
        if (format is not null && format != ManagerInfo.PluginFormat)
            throw new GdimmException($"{shown}: this manager reads \"{ManagerInfo.PluginFormat}\", the plugin says \"{format}\": it needs a newer GDIMM");
        var id = reader.Str(root, "id", "", required: true) ?? "";
        if (id.Length > 0 && !Manifest.IdPattern.IsMatch(id)) reader.Error("id", $"'{id}' must be 2-64 of a-z 0-9 . _ - (example: ats.convoy)");
        var name = reader.Str(root, "name", "", required: true) ?? "";
        ModVersion? version = null;
        if (reader.Str(root, "version", "", required: true) is { } v) version = reader.Try("version", () => ModVersion.Parse(v));
        ModVersion? minManager = null;
        if (reader.Str(root, "min_manager", "") is { } mm) minManager = reader.Try("min_manager", () => ModVersion.Parse(mm));
        var game = reader.ReadGame(root);
        var assembly = reader.Str(root, "assembly", "", required: true);
        var type = reader.Str(root, "type", "", required: true);
        var cleanAssembly = assembly is null ? null : reader.Try("assembly", () => PathRules.Normalize(assembly, assembly));
        if (cleanAssembly is not null && !files.ContainsKey(cleanAssembly)) reader.Error("assembly", $"'{cleanAssembly}' is not in the plugin");
        if (making)
        {
            KnownKeys.Check(root, plugin: true, reader.Error);
            if (reader.Str(root, "updates", "") is { } feed && !Uri.TryCreate(feed, UriKind.Absolute, out _)) reader.Error("updates", "must be the full address of a feed file, like https://example.org/mods/feed.json");
        }
        if (reader.Errors.Count > 0)
            throw new GdimmException($"{shown} has {(reader.Errors.Count == 1 ? "a problem" : reader.Errors.Count + " problems")}:\n  " + string.Join("\n  ", reader.Errors));

        var pictures = ArtRules.Kinds.Select(k => game!.Picture(k)).Where(p => p is not null && p != cleanAssembly).ToHashSet();
        var hash = new StringBuilder("gdimm-plugin-content-1\n").Append(id).Append('\n');
        foreach (var file in files.Values.Where(f => !pictures.Contains(f.Path)).OrderBy(f => f.Path, StringComparer.Ordinal)) hash.Append(file.Path).Append('|').Append(file.Size).Append('|').Append(file.Sha256).Append('\n');
        return new PluginInfo
        {
            Id = id, Name = Manifest.Clean(name), Version = version!, Authors = reader.StrList(root, "authors", ""), Description = reader.Str(root, "description", "") ?? "",
            Game = game!, AssemblyFile = cleanAssembly!, TypeName = type!, MinManager = minManager, Updates = reader.Str(root, "updates", ""),
            Location = location, Files = files, ContentId = Hashing.Sha256Text(hash.ToString())[..8],
        };
    }

    /// <param name="making">for whoever makes the plugin: a key the format doesn't know is a mistake. An added plugin is a folder too, so the folder alone doesn't say it</param>
    public static PluginInfo Open(string path, bool making = false)
    {
        var shown = Path.GetFileName(path.TrimEnd('/', '\\'));
        var files = new Dictionary<string, PayloadFile>(StringComparer.Ordinal);
        if (Directory.Exists(path))
        {
            var manifest = Path.Combine(path, "plugin.json");
            if (!File.Exists(manifest)) throw new GdimmException($"{shown}: there is no plugin.json in this folder");
            foreach (var full in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(path, full).Replace('\\', '/');
                if (rel is "plugin.json" or "index.json" || rel.Split('/').Any(p => p.StartsWith('.')) || rel.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase)) continue;
                if (making) PathRules.Normalize(rel, rel);      // a name that can't be unpacked everywhere is said now, not when a friend adds the plugin
                files[rel] = new PayloadFile(rel, new FileInfo(full).Length, Hashing.Sha256File(full));
            }
            return Parse(File.ReadAllText(manifest), shown + "/plugin.json", Path.GetFullPath(path), files, making);
        }
        if (!File.Exists(path)) throw new GdimmException($"{path}: no such file");
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = zip.GetEntry("plugin.json") ?? throw new GdimmException($"{shown} is not a GDIMM plugin: there is no plugin.json in it");
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName is "plugin.json" or "index.json" || entry.FullName.EndsWith('/')) continue;
                var clean = PathRules.Normalize(entry.FullName, entry.FullName);
                using var stream = entry.Open();
                files[clean] = new PayloadFile(clean, entry.Length, Hashing.Sha256(stream));
            }
            using var reader = new StreamReader(manifest.Open(), Encoding.UTF8);
            return Parse(reader.ReadToEnd(), shown, Path.GetFullPath(path), files);
        }
        catch (InvalidDataException)
        {
            throw new GdimmException($"{shown} is damaged or not a plugin file. Download it again");
        }
    }

    /// <summary>Makes the .gdiplugin from a folder with plugin.json and the built library. The same folder gives the same file.</summary>
    public static PluginInfo Pack(string folder, string outputFile, Func<JsonObject, bool>? stamp = null)
    {
        var source = Open(folder, making: true);
        ArtRules.CheckForPacking(source.Label, source.Game, path => source.Files.ContainsKey(path) ? source.ReadFile(path) : null);
        var manifestBytes = File.ReadAllBytes(Path.Combine(folder, "plugin.json"));
        if (stamp is not null)
        {
            var json = (JsonObject)JsonNode.Parse(manifestBytes, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            if (stamp(json)) manifestBytes = Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputFile))!);
        var tmp = outputFile + ".gdimm-new";
        using (var stream = new FileStream(tmp, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] data)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var s = entry.Open();
                s.Write(data);
            }
            Add("plugin.json", manifestBytes);
            foreach (var file in source.Files.Values.OrderBy(f => f.Path, StringComparer.Ordinal))
                Add(file.Path, File.ReadAllBytes(Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar))));
        }
        File.Move(tmp, outputFile, overwrite: true);
        return Open(outputFile);
    }

    /// <summary>Unpacks a .gdiplugin into the manager's plugins folder, in place of an older version of it.</summary>
    public PluginInfo InstallInto(string pluginsDir)
    {
        var target = Path.Combine(pluginsDir, Id);
        var staging = target + ".gdimm-new";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        if (IsFolder)
        {
            File.Copy(Path.Combine(Location, "plugin.json"), Path.Combine(staging, "plugin.json"));
            foreach (var file in Files.Values)
            {
                var to = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(Location, file.Path.Replace('/', Path.DirectorySeparatorChar)), to);
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(Location);
            zip.GetEntry("plugin.json")!.ExtractToFile(Path.Combine(staging, "plugin.json"));
            foreach (var file in Files.Values)
            {
                // the names were checked when the plugin was opened: none of them leaves the folder
                var to = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                zip.GetEntry(file.Path)!.ExtractToFile(to);
            }
        }
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.Move(staging, target);
        return Open(target);
    }
}
