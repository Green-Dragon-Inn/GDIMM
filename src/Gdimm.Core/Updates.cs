using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>A newer version of a mod or plugin that its feed announces.</summary>
public sealed record Available(string Kind, string Id, string Name, ModVersion Version, ModVersion Current, string Url, string? Sha256, long Size, string GameKey, string GameName)
{
    /// <summary>Set when it was found by asking the address it was once installed from (FromAddress): then it is fetched by those rules.</summary>
    internal Offered? Pasted { get; init; }
    /// <summary>Set for a mod that was imported: the address to import the new version from. It is no package, so it can't just be fetched and added.</summary>
    public string? ImportFrom => Pasted?.Package?.Page;

    public string FileName
    {
        get
        {
            var name = Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.Segments[^1]) : Path.GetFileName(Url);
            var extension = Kind == "plugin" ? ManagerInfo.PluginExtension : ManagerInfo.PackageExtension;
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name = $"{Id} {Version}{extension}";
            return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '\\' or '/' ? '_' : c));
        }
    }
}

/// <summary>One line of a feed. Url is as it stands there; the name and the game are what the feed calls them.</summary>
record FeedEntry(string Kind, string Id, string Name, ModVersion Version, string? Game, string Url, string? Sha256, long Size, IReadOnlyList<string>? Keys = null);

/// <summary>
/// Updates work without a server of our own. Whoever makes mods keeps a small "feed" file next to the mod files, anywhere
/// that serves plain files: a GitHub release, a web folder, a shared network folder. A mod names its feed's address; the
/// manager reads the feed, and offers what is newer than what the player has.
/// </summary>
public static class Updates
{
    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GDIMM/" + ManagerInfo.Version);
        return client;
    }

    static bool IsWeb(string address) => address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    static string LocalPath(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : address;

    /// <summary>The address a feed entry's "url" stands for: as it is when complete, else next to the feed.</summary>
    internal static string Resolve(string feed, string url)
    {
        // a file that is uploaded to a GitHub release gets dots for the spaces in its name
        if (!IsWeb(url) && FromAddress.InRelease(feed)) url = url.Replace(' ', '.');
        if (IsWeb(url) || Path.IsPathRooted(url) || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return url;
        if (IsWeb(feed)) return new Uri(new Uri(feed), string.Join('/', url.Split('/').Select(Uri.EscapeDataString))).ToString();
        return Path.Combine(Path.GetDirectoryName(LocalPath(feed)) ?? "", url);
    }

    /// <summary>What a feed offers: (kind, id) → the newest entry.</summary>
    public static async Task<List<(string Kind, string Id, ModVersion Version, string Url, string? Sha256, long Size)>> ReadFeed(string address, CancellationToken cancel = default)
    {
        string text;
        try
        {
            text = IsWeb(address) ? await Http.GetStringAsync(address, cancel) : await File.ReadAllTextAsync(LocalPath(address), cancel);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or NotSupportedException)
        {
            throw new GdimmException($"Couldn't read {address}: {e.Message}");
        }
        return [.. Parse(text, address).Select(e => (e.Kind, e.Id, e.Version, Resolve(address, e.Url), e.Sha256, e.Size))];
    }

    internal static List<FeedEntry> Parse(string text, string address)
    {
        var entries = new List<FeedEntry>();
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root || root["format"]?.GetValue<string>() != ManagerInfo.FeedFormat) throw new JsonException();
            foreach (var item in root["packages"] as JsonArray ?? [])
            {
                if (item is not JsonObject o) continue;
                var kind = o["kind"]?.GetValue<string>() ?? "mod";
                var id = o["id"]?.GetValue<string>();
                var url = o["url"]?.GetValue<string>();
                if (id is null || url is null || !ModVersion.TryParse(o["version"]?.GetValue<string>(), out var version)) continue;
                entries.Add(new(kind, id, o["name"]?.GetValue<string>() ?? id, version, o["game"]?.GetValue<string>(), url, o["sha256"]?.GetValue<string>(), o["size"]?.GetValue<long>() ?? 0,
                    o["keys"] is JsonArray { Count: <= 8 } keys && keys.All(k => k is JsonValue v && v.TryGetValue<string>(out var text) && Regex.IsMatch(text, "^[0-9a-f]{64}\\z")) ? [.. keys.Select(k => k!.GetValue<string>()).Order(StringComparer.Ordinal)] : null));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new GdimmException($"{address} is not a GDIMM feed (made with: gdimm-cli feed FOLDER).");
        }
        return entries;
    }

    /// <summary>Asks every feed that the installed mods and plugins name, once each. Feeds that can't be read are reported, not fatal.</summary>
    /// <param name="source">for one that names no feed: the address it was installed from (Manager.SourceOf), which is asked instead</param>
    /// <param name="thunderstore">Manager.AsksThunderstore: without it, what was imported from a page there isn't asked about</param>
    public static async Task<(List<Available> Found, List<string> Problems)> Check(IEnumerable<Package> mods, IEnumerable<PluginInfo> plugins, Func<string, string, string, string?>? source = null, bool thunderstore = false, CancellationToken cancel = default)
    {
        var wanted = new List<(string Kind, string Id, string Name, ModVersion Current, string Feed, GameRef Game)>();
        foreach (var mod in mods)
            if (mod.Manifest.Updates is { } feed) wanted.Add(("mod", mod.Manifest.Id, mod.Manifest.Name, mod.Manifest.Version, feed, mod.Manifest.Game));
        foreach (var plugin in plugins)
            if (plugin.Updates is { } feed) wanted.Add(("plugin", plugin.Id, plugin.Name, plugin.Version, feed, plugin.Game));
        var pasted = new List<(string Kind, string Id, string Name, ModVersion Current, string From, GameRef Game)>();
        foreach (var mod in mods)
            if (mod.Manifest.Updates is null && source?.Invoke("mod", mod.Manifest.Id, mod.Manifest.Game.Key) is { } from) pasted.Add(("mod", mod.Manifest.Id, mod.Manifest.Name, mod.Manifest.Version, from, mod.Manifest.Game));
        foreach (var plugin in plugins)
            if (plugin.Updates is null && source?.Invoke("plugin", plugin.Id, plugin.Game.Key) is { } from) pasted.Add(("plugin", plugin.Id, plugin.Name, plugin.Version, from, plugin.Game));
        var found = new List<Available>();
        var problems = new List<string>();
        foreach (var group in pasted.GroupBy(p => p.From))
        {
            if (!thunderstore && Uri.TryCreate(group.Key, UriKind.Absolute, out var page) && FromAddress.IsThunderstorePage(page)) continue;
            try
            {
                var there = await FromAddress.Look(group.Key, cancel, thunderstore);
                foreach (var have in group)
                {
                    var newest = there.Files.Select(f => (File: f, Version: f.VersionOf(have.Kind, have.Id, have.Name))).Where(f => f.Version is { Label: null }).OrderByDescending(f => f.Version).FirstOrDefault();
                    if (newest.Version is { } version && version > have.Current)
                        found.Add(new Available(have.Kind, have.Id, have.Name, version, have.Current, newest.File.Url, newest.File.Sha256, newest.File.Size, have.Game.Key, have.Game.Name) { Pasted = newest.File });
                }
            }
            catch (GdimmException e)
            {
                problems.Add(e.Message);
            }
        }
        foreach (var group in wanted.GroupBy(w => w.Feed))
        {
            List<(string Kind, string Id, ModVersion Version, string Url, string? Sha256, long Size)> entries;
            try
            {
                entries = await ReadFeed(group.Key, cancel);
            }
            catch (GdimmException e)
            {
                problems.Add(e.Message);
                continue;
            }
            foreach (var have in group)
            {
                var newest = entries.Where(e => e.Kind == have.Kind && e.Id == have.Id).OrderByDescending(e => e.Version).FirstOrDefault();
                if (newest.Id is not null && newest.Version > have.Current)
                    found.Add(new Available(have.Kind, have.Id, have.Name, newest.Version, have.Current, newest.Url, newest.Sha256, newest.Size, have.Game.Key, have.Game.Name));
            }
        }
        return (found, problems);
    }

    /// <summary>Fetches the file into the folder. It is checked against the feed's hash; the manager checks its insides again when it is added.</summary>
    /// <param name="canon">Manager.Canon: a game can have more than one id</param>
    public static async Task<string> Download(Available item, string folder, Action<long, long>? progress = null, CancellationToken cancel = default, Func<string, string>? canon = null)
    {
        // what is another mod, or an older version under a newer number, is no update of this one, and no signature would be missed in it
        void Expect(string kind, string id, string name, ModVersion version, string game)
        {
            canon ??= key => key;
            // the same id for another game is another maker's mod, not a newer version of this one
            if (kind != item.Kind || id != item.Id || !version.Equals(item.Version) || canon(game) != canon(item.GameKey))
                throw new GdimmException($"What was downloaded as {item.Name} {item.Version} is {name} {version}{(id == item.Id && version.Equals(item.Version) ? " for another game" : "")} instead. It was deleted.");
        }
        if (item.ImportFrom is { } again) throw new GdimmException($"{item.Name} was imported. Import the new version the same way: {again}");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, item.FileName);
        if (item.Pasted is { } pasted)
        {
            using var place = new FromAddress.Landing(folder);
            var (here, problems) = await FromAddress.Get([pasted], place, progress is null ? null : (_, done, total) => progress(done, total), cancel);
            if (problems.Count > 0) throw new GdimmException(problems[0]);
            Expect(here[0].Kind, here[0].Id!, here[0].Name, here[0].Version!, here[0].GameKey!);
            SafeFile.MoveOver(here[0].File!, target);
            return target;
        }
        var partial = target + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = SafeFile.Create(partial))
            {
                Stream input;
                long total = item.Size;
                HttpResponseMessage? response = null;
                if (IsWeb(item.Url))
                {
                    response = await Http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
                    response.EnsureSuccessStatusCode();
                    total = response.Content.Headers.ContentLength ?? total;
                    input = await response.Content.ReadAsStreamAsync(cancel);
                }
                else
                {
                    input = File.OpenRead(LocalPath(item.Url));
                    total = input.Length;
                }
                await using (input)
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                        done += read;
                        progress?.Invoke(done, total);
                    }
                }
                response?.Dispose();
            }
            if (item.Sha256 is { Length: > 0 } wanted && !Hex.Of(hash.GetHashAndReset()).Equals(wanted, StringComparison.OrdinalIgnoreCase))
                throw new GdimmException($"{item.Name} {item.Version} arrived damaged (it is not the file its feed describes). Try again.");
            if (item.Kind == "plugin" && PluginInfo.Open(partial) is var plugin) Expect("plugin", plugin.Id, plugin.Name, plugin.Version, plugin.Game.Key);
            else if (Package.Open(partial).Manifest is var mod) Expect("mod", mod.Id, mod.Name, mod.Version, mod.Game.Key);
            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"Couldn't download {item.Name} {item.Version}: {e.Message}");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new GdimmException($"What was downloaded as {item.Name} {item.Version} is no {item.Kind} for GDIMM, or is damaged. It was deleted.");
        }
        finally
        {
            SafeFile.Clear(partial);
        }
    }

    /// <summary>
    /// Writes feed.json for a folder of released .gdimod and .gdiplugin files: the newest of each. Put the folder's contents
    /// where the mods' "updates" address points (baseUrl is only needed when the files are served from somewhere else than the feed).
    /// </summary>
    public static (string File, int Count) WriteFeed(string folder, string? outputFile, string? baseUrl)
    {
        var newest = new Dictionary<string, (string Kind, string Id, string Name, ModVersion Version, string Game, string File, Signatures Signed)>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.Ordinal))
        {
            (string Kind, string Id, string Name, ModVersion Version, string Game, string File, Signatures Signed) entry;
            if (file.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase))
            {
                var package = Package.Open(file);
                entry = ("mod", package.Manifest.Id, package.Manifest.Name, package.Manifest.Version, package.Manifest.Game.Name, file, package.Signatures);
            }
            else if (file.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase))
            {
                var plugin = PluginInfo.Open(file);
                entry = ("plugin", plugin.Id, plugin.Name, plugin.Version, plugin.Game.Name, file, plugin.Signatures);
            }
            else continue;
            entry.Signed.Check($"{entry.Name} {entry.Version}");
            if (entry.Version.Label is not null) continue;      // test builds are not announced
            var key = entry.Kind + ":" + entry.Id;
            if (!newest.TryGetValue(key, out var have) || entry.Version > have.Version) newest[key] = entry;
        }
        var packages = new JsonArray();
        foreach (var entry in newest.Values.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entry.File);
            packages.Add((JsonNode)new JsonObject
            {
                ["kind"] = entry.Kind, ["id"] = entry.Id, ["name"] = entry.Name, ["version"] = entry.Version.ToString(), ["game"] = entry.Game,
                ["url"] = baseUrl is null ? name : baseUrl.TrimEnd('/') + "/" + Uri.EscapeDataString(name),
                ["sha256"] = Hashing.Sha256File(entry.File), ["size"] = new FileInfo(entry.File).Length,
                ["keys"] = new JsonArray([.. entry.Signed.Keys.Select(k => (JsonNode)k)]),      // empty: not signed
            });
        }
        var feed = new JsonObject { ["format"] = ManagerInfo.FeedFormat, ["packages"] = packages };
        outputFile ??= Path.Combine(folder, "feed.json");
        AtomicFile.WriteAllText(outputFile, feed.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        return (outputFile, packages.Count);
    }
}
