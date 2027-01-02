using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// A mod or plugin at an address: first as the address tells of it (Id, Version and Game are null where it doesn't say),
/// and after the download as the file itself says (File is set). Kind is "mod", "plugin", or "zip" for a zip of them. A zip that has
/// none of them in it is an "import" after the download, for whoever can go on from there (ForeignZip).
/// </summary>
/// <param name="Where">the host it comes from, or the GitHub repository, for the player to read</param>
/// <param name="Local">it was found on this PC, where http is good enough</param>
public sealed record Offered(string Kind, string? Id, string Name, ModVersion? Version, string? Game, string By, long Size, string Where, string Url, string? Sha256, bool Local)
{
    /// <summary>The game's key, once the file is here and has been read; a mod's id only counts within its game.</summary>
    public string? GameKey { get; init; }
    public string? File { get; init; }
    /// <summary>The fingerprints of the keys it is signed with, in order: before the download as its feed says, or null when nothing says it.</summary>
    public IReadOnlyList<string>? Keys { get; init; }
    /// <summary>The file is exactly what was said of it before the download, so who agreed to that has agreed to this.</summary>
    public bool AsSaid { get; init; }
    /// <summary>Set when the address is a package's on Thunderstore.</summary>
    public ThunderstorePackage? Package { get; init; }
    /// <summary>Everything a player has to know to decide is known.</summary>
    public bool Described => Id is not null && Version is not null && Game is not null;
    public string Label => Version is null ? Name : $"{Name} {Version}";
    /// <summary>What it is, for the line under its name.</summary>
    public string Facts => (Kind is "zip" or "import" ? "Zip file" : Kind == "plugin" ? "Plugin" : "Mod") + (Game is null ? ", its game is known after the download" : " for " + Game)
        + (By.Length > 0 ? " · by " + By : "") + (Size > 0 ? " · " + ByteSize.Of(Size) : "") + " · from " + Where;

    /// <summary>
    /// Which version of an installed mod or plugin this is; null when it is something else. A release without a feed has
    /// only file names, and those begin with the mod's name ("gdimm-cli pack" makes them so: "My-Mod-1.0.0", and before 0.9.0
    /// "My Mod 1.0.0", where GitHub puts dots for the spaces).
    /// </summary>
    internal ModVersion? VersionOf(string kind, string id, string name)
    {
        if (Package is { } package) return kind == "mod" && Import.IsFrom(id, package) ? Version : null;
        if (kind != Kind) return null;
        if (Id is not null) return Id == id ? Version : null;
        var (whole, stem) = (Path.GetFileNameWithoutExtension(Name), PackName.Stem(name, id) + "-");
        // "Map-2-1.0.0" is version 1.0.0 of "Map 2", not version 2-1.0.0 of "Map"
        if (whole.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && ModVersion.TryParse(whole[stem.Length..], out var named) && !(named.Label is { } label && char.IsAsciiDigit(label[0]))) return named;
        static string Plain(string text) => Regex.Replace(text, "[^A-Za-z0-9-]", ".");
        var (file, start) = (Plain(whole), Plain(name) + ".");
        return file.StartsWith(start, StringComparison.OrdinalIgnoreCase) && ModVersion.TryParse(file[start.Length..], out var version) ? version : null;
    }

    /// <summary>One line about its signature; null for a zip.</summary>
    public string? Signed(Manager manager) => Kind is "zip" or "import" ? null
        : Keys is null ? "Whether it is signed is known after the download."
        : File is not null ? manager.SignedLine(Kind, Id!, GameKey!, Keys)
        : Keys.Count == 0 ? "Not signed, its feed says." : $"Signed, its feed says (key {new Signatures(Keys, false).Shown}).";

    /// <summary>What the player has of it, for the list to choose from. Needed is false when they have this version or a newer one.</summary>
    public (string? Words, bool Needed) Have(Manager manager)
    {
        var mine = manager.Library().Select(p => (Kind: "mod", p.Manifest.Id, p.Manifest.Name, p.Manifest.Version, Game: p.Manifest.Game.Key, GameName: p.Manifest.Game.Name))
            .Concat(manager.Plugins().Select(p => (Kind: "plugin", p.Id, p.Name, p.Version, Game: p.Game.Key, GameName: p.Game.Name)));
        foreach (var have in mine)
        {
            if (VersionOf(have.Kind, have.Id, have.Name) is not { } version) continue;
            // a mod of the same id for another game is not this one
            if (GameKey is not null && have.Kind == "mod" && manager.Canon(have.Game) != manager.Canon(GameKey)) continue;
            if (GameKey is null && Game is { Length: > 0 } && have.Kind == "mod" && !string.Equals(Manifest.Clean(have.GameName), Game, StringComparison.OrdinalIgnoreCase)) continue;
            return have.Version.Equals(version) ? ("You have this version.", false)
                : have.Version > version ? ($"You have {have.Version}, which is newer.", false) : ($"You have {have.Version}.", true);
        }
        return (null, true);
    }
}

/// <summary>What there is at an address. Again is the address to ask for newer versions, or null when it is only one file.</summary>
public sealed record Found(IReadOnlyList<Offered> Files, string? Again);

/// <summary>
/// Mods and plugins from an address the player pastes: a file, a feed, or a GitHub repository. It is looked up, shown,
/// fetched, shown again if the file isn't what was said, and then added like any file (Manager.Add). A server is asked with a
/// plain GET, by https only at every step, and what it says is never a path or a command, only text to show.
/// </summary>
public static class FromAddress
{
    const string Works = "What works is the address of a .gdimod or .gdiplugin file (or a .zip of them), of a feed.json, or of a GitHub repository.";
    public const string Warning = "A plugin is a program: it runs inside the manager and can do anything you can do on this PC. Add it only if you know who made it.";

    const int Most = 50, LargestAnswer = 4 << 20;
    // GitHub takes files up to 2 GB
    internal static long LargestFile { get; set; } = 4L << 30;
    internal static long LargestTogether { get; set; } = 8L << 30;
    const long LargestUnpacked = 20L << 30;
    static readonly TimeSpan LongestDownload = TimeSpan.FromHours(6);

    // ---- the address

    /// <summary>Whether a word on the command line is an address and not a file.</summary>
    public static bool IsAddress(string text) => text.Contains("://") || Regex.IsMatch(text, @"^(www\.)?github\.com/", RegexOptions.IgnoreCase) && !File.Exists(text);

    /// <summary>https, or plain http on this PC when what was asked for is on this PC too. Nothing with a name or password in it.</summary>
    internal static bool Allowed(Uri address, bool local) =>
        address.IsAbsoluteUri && address.UserInfo.Length == 0 && (address.Scheme == Uri.UriSchemeHttps || local && address.Scheme == Uri.UriSchemeHttp && address.IsLoopback);

    static Uri Read(string text)
    {
        text = text.Trim();
        if (text.Length == 0) throw new GdimmException("Paste an address first. " + Works);
        // copied without its beginning, as some browsers show it
        if (!text.Contains("://") && Regex.IsMatch(text, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+/")) text = "https://" + text;
        if (text.Any(char.IsWhiteSpace) || !Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Host.Length == 0) throw new GdimmException($"“{Shown(text)}” is not a web address. {Works}");
        if (address.UserInfo.Length > 0) throw new GdimmException("That address has a user name or password in it. GDIMM doesn't use such addresses.");
        if (!Allowed(address, local: true)) throw new GdimmException($"That address begins with {address.Scheme}://. GDIMM only fetches from https:// addresses.");
        return address;
    }

    /// <summary>Text from a server, for a line in a window or a terminal: nothing in it that moves or hides other text, and not endless.</summary>
    static string Shown(string text)
    {
        var clean = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (clean.Length >= 100) return clean + "…";
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            clean.Append(rune.ToString());
        }
        return clean.ToString().Trim();
    }

    /// <summary>The host as it really is (letters that only look like others show as xn--…), and on GitHub whose repository.</summary>
    static string WhereIs(Uri address)
    {
        var parts = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return OnGitHub(address) && parts.Length > 1 ? $"github.com/{parts[0]}/{parts[1]}" : address.IdnHost + (address.IsDefaultPort ? "" : ":" + address.Port);
    }

    static bool OnGitHub(Uri address) => address.IsDefaultPort && address.Host is "github.com" or "www.github.com";

    /// <summary>Whether a feed is one of the files of a release on GitHub.</summary>
    internal static bool InRelease(string feed) => Uri.TryCreate(feed, UriKind.Absolute, out var address) && address.AbsolutePath.Contains("/releases/")
        && (OnGitHub(address) || SelfUpdate.OtherPlace is { } other && feed.StartsWith(other + "/", StringComparison.Ordinal));

    /// <summary>The repository ("OWNER/REPO") and the release's tag, or null for the latest; null for an address that isn't a repository's or its releases'.</summary>
    static (string Repository, string? Tag)? Repository(Uri address)
    {
        if (!OnGitHub(address)) return null;
        var parts = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        if (!Regex.IsMatch(parts[0] + "/" + name, "^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")) return null;
        var rest = parts[2..];
        if (rest is [] or ["releases"] or ["releases", "latest"]) return (parts[0] + "/" + name, null);
        return rest is ["releases", "tag", _, ..] ? (parts[0] + "/" + name, string.Join('/', rest[2..])) : null;      // a tag can have a / in it
    }

    static string KindOf(string file) =>
        file.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase) ? "mod" : file.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase) ? "plugin"
        : file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "";

    static string Why(Exception e) => e is HttpRequestException { StatusCode: { } code }
        ? code switch
        {
            System.Net.HttpStatusCode.NotFound => "there is nothing at that address.",
            System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests => $"the server refuses to answer ({(int)code}). It may have been asked too often: try again later.",
            _ => $"the server answered with an error ({(int)code}).",
        }
        : SelfUpdate.Said(e);

    // ---- looking

    /// <summary>What is there. Nothing of it is downloaded yet, and there is always at least one. Throws a sentence for the player when there is nothing that can be used.</summary>
    /// <param name="thunderstore">Manager.AsksThunderstore: without it, nothing but a file is asked for there</param>
    public static async Task<Found> Look(string text, CancellationToken cancel = default, bool thunderstore = false)
    {
        var address = Read(text);
        try
        {
            if (Repository(address) is { } repository) return await LookOnGitHub(repository.Repository, repository.Tag, cancel);
            if (!thunderstore && IsThunderstorePage(address)) throw new GdimmException("Pages on thunderstore.io aren't looked up in this version of GDIMM, but the zip that you download from the page can be dropped on the window.");
            if (OnThunderstore(address) is { } package) return await LookOnThunderstore(package.Team, package.Name, package.Version, cancel);
            var file = Uri.UnescapeDataString(address.Segments[^1]);
            if (KindOf(file) is { Length: > 0 } kind) return new([new(kind, null, Shown(file), null, null, "", 0, WhereIs(address), address.AbsoluteUri, null, address.Scheme == Uri.UriSchemeHttp)], null);
            return await LookAtPage(address, cancel);
        }
        // a cancellation that isn't the player's is a server that doesn't answer
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new GdimmException($"Couldn't look at {WhereIs(address)}: {Why(e)}");
        }
    }

    /// <summary>Something that doesn't say by its name what it is: a feed, or nothing for us.</summary>
    static async Task<Found> LookAtPage(Uri address, CancellationToken cancel)
    {
        var local = address.Scheme == Uri.UriSchemeHttp;
        var answer = await SelfUpdate.GetSmall(address, LargestAnswer, cancel, a => Allowed(a, local)) ?? throw new GdimmException($"There is nothing at that address on {WhereIs(address)}. {Works}");
        var text = Encoding.UTF8.GetString(answer).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!text.StartsWith('{'))
            throw new GdimmException($"There is {(text.StartsWith('<') ? "a web page" : "a file that is no mod, plugin or feed")} at that address on {WhereIs(address)}. {Works}");
        return ReadFeed(text, address, local) is { Count: > 0 } files ? new(files, address.AbsoluteUri) : throw new GdimmException($"The feed on {WhereIs(address)} lists no mods or plugins.");
    }

    static List<Offered> ReadFeed(string text, Uri address, bool local)
    {
        var files = new List<Offered>();
        // the newest of each, as a feed is meant to have
        foreach (var entry in Updates.Parse(text, address.AbsoluteUri).Where(e => e.Kind is "mod" or "plugin").GroupBy(e => (e.Kind, e.Id)).Select(g => g.MaxBy(e => e.Version)!))
        {
            var name = Shown(entry.Name);
            if (!Uri.TryCreate(Updates.Resolve(address.AbsoluteUri, entry.Url), UriKind.Absolute, out var at) || !Allowed(at, local))
                throw new GdimmException($"The feed on {WhereIs(address)} names an address for {name} that GDIMM doesn't use: only https:// addresses without a name or password in them are.");
            files.Add(new(entry.Kind, Shown(entry.Id), name, entry.Version, entry.Game is null ? null : Shown(entry.Game), "", Math.Max(0, entry.Size), WhereIs(at), at.AbsoluteUri, entry.Sha256 is { Length: > 0 } sha ? sha : null, local) { Keys = entry.Keys });
        }
        return NotTooMany(files, address);
    }

    static List<Offered> NotTooMany(List<Offered> files, Uri address) =>
        files.Count <= Most ? files : throw new GdimmException($"There are {files.Count} mods and plugins at that address on {WhereIs(address)}. GDIMM takes at most {Most} from one address.");

    static async Task<Found> LookOnGitHub(string repository, string? tag, CancellationToken cancel)
    {
        // GDIMM_RELEASES puts another server in GitHub's place, for the tests: see SelfUpdate
        var (web, api) = (SelfUpdate.OtherPlace ?? "https://github.com", SelfUpdate.OtherPlace ?? "https://api.github.com");
        var local = web.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        bool May(Uri a) => Allowed(a, local);
        var home = "github.com/" + repository;
        var again = "https://" + home;

        var feedAt = new Uri($"{web}/{repository}/releases/{(tag is null ? "latest/download" : "download/" + tag)}/feed.json");
        if (await SelfUpdate.GetSmall(feedAt, LargestAnswer, cancel, May) is { } feed)
        {
            List<Offered> listed = [];
            try { listed = ReadFeed(Encoding.UTF8.GetString(feed).TrimStart('\uFEFF'), feedAt, local); }
            catch (GdimmException) when (!IsFeed(feed)) { }      // somebody else's feed.json: the release may have mods all the same
            if (listed.Count > 0) return new(listed, again);
        }

        var releaseAt = new Uri($"{api}/repos/{repository}/releases/{(tag is null ? "latest" : "tags/" + tag)}");
        if (await SelfUpdate.GetSmall(releaseAt, LargestAnswer, cancel, May) is not { } answer)
            throw new GdimmException(tag is null ? $"No release was found at {home}. Either nothing was released there yet, or there is no such repository, or it is private. (A pre-release is only used when the address of that release is pasted.)"
                : $"There is no release {Shown(Uri.UnescapeDataString(tag))} at {home}.");
        try
        {
            if (JsonNode.Parse(answer) is not JsonObject release) throw new JsonException();
            var called = Shown(release["tag_name"]?.GetValue<string>() ?? "");
            if (release["draft"]?.GetValue<bool>() == true || tag is null && release["prerelease"]?.GetValue<bool>() == true)
                throw new GdimmException($"The release {called} at {home} isn't published yet, or is a pre-release. A pre-release is only used when the address of that release is pasted.");
            var (files, others) = (new List<Offered>(), new List<string>());
            foreach (var asset in (release["assets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var name = asset["name"]?.GetValue<string>() ?? "";
                if (KindOf(name) is not ("mod" or "plugin")) others.Add(Shown(name));
                else if (Uri.TryCreate(asset["browser_download_url"]?.GetValue<string>(), UriKind.Absolute, out var at) && May(at))
                {
                    var sha = asset["digest"]?.GetValue<string>() is { } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest[7..] : null;
                    files.Add(new(KindOf(name), null, Shown(name), null, null, "", Math.Max(0, asset["size"]?.GetValue<long>() ?? 0), home, at.AbsoluteUri, sha, local));
                }
            }
            if (files.Count > 0) return new(NotTooMany(files, new Uri(again)), again);
            throw new GdimmException($"The release {called} at {home} has no mods or plugins for GDIMM in it{(others.Count == 0 ? "" : ", only " + string.Join(", ", others.Take(4)) + (others.Count > 4 ? $" and {others.Count - 4} more" : ""))}. {Works}");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new GdimmException($"GitHub's answer about {home} was not a release.");
        }
    }

    // ---- Thunderstore: the one site whose packages are looked up by name, because it needs no key and no login for that. What comes
    // from there is an ordinary zip for Import, by the same rules as from any address: https at every step (its downloads are on
    // another host, ccdn or gcdn.thunderstore.io, which it leads on to), and the same limits. It gives no hash of a file.

    // Whether it may be asked is an option, off for now (Manager.AsksThunderstore). A link to a .zip there is a link like any other.

    static bool AtThunderstore(Uri address) => address.Host == "thunderstore.io" || address.Host.EndsWith(".thunderstore.io", StringComparison.Ordinal);

    internal static bool IsThunderstorePage(Uri address) => AtThunderstore(address) && KindOf(Uri.UnescapeDataString(address.Segments[^1])).Length == 0;

    /// <summary>The package that an address on the site is about: a page (/c/GAME/p/TEAM/NAME/, /package/TEAM/NAME/, also at GAME.thunderstore.io) or a download of one version.</summary>
    internal static (string Team, string Name, string? Version)? OnThunderstore(Uri address)
    {
        if (!address.IsDefaultPort || address.Scheme != Uri.UriSchemeHttps || !AtThunderstore(address)) return null;
        var parts = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var (team, name, version) = parts switch
        {
            ["c", _, "p", var t, var n, ..] => (t, n, null),
            ["package", "download", var t, var n, var v] => (t, n, v),
            ["package", var t, var n] => (t, n, null),
            ["package", var t, var n, var v] => (t, n, char.IsAsciiDigit(v[0]) ? v : null),
            _ => ("", "", (string?)null),
        };
        return Regex.IsMatch(team, @"^[A-Za-z0-9_.-]{1,64}\z") && team.Trim('.').Length > 0 && Regex.IsMatch(name, @"^[A-Za-z0-9_]{1,128}\z") && (version is null || Regex.IsMatch(version, @"^\d{1,9}\.\d{1,9}\.\d{1,9}\z")) ? (team, name, version) : null;
    }

    static async Task<Found> LookOnThunderstore(string team, string name, string? version, CancellationToken cancel)
    {
        // GDIMM_RELEASES puts another server in the site's place, for the tests, as it does for GitHub
        var web = SelfUpdate.OtherPlace ?? "https://thunderstore.io";
        var local = web.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        const string Where = "thunderstore.io";
        var answer = await SelfUpdate.GetSmall(new Uri($"{web}/api/experimental/package/{team}/{name}/"), LargestAnswer, cancel, a => Allowed(a, local))
            ?? throw new GdimmException($"There is no package {name} by {team} on {Where}.");
        try
        {
            if (JsonNode.Parse(answer) is not JsonObject package || package["latest"] is not JsonObject latest) throw new JsonException();
            // spelled as the site spells it: the mod's id is made from it
            var (owner, called, newest) = (package["namespace"]!.GetValue<string>(), package["name"]!.GetValue<string>(), latest["version_number"]!.GetValue<string>());
            if (!owner.Equals(team, StringComparison.OrdinalIgnoreCase) || !called.Equals(name, StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(newest, @"^\d{1,9}\.\d{1,9}\.\d{1,9}\z")) throw new JsonException();
            List<string> communities = [.. (package["community_listings"] as JsonArray ?? []).OfType<JsonObject>().Select(c => c["community"]!.GetValue<string>()).Take(50)];
            var from = new ThunderstorePackage(owner, called, communities);
            var wanted = version ?? newest;
            // the address is made here, and not taken from the answer
            return new([new("zip", null, $"{owner}-{called}-{wanted}.zip", ModVersion.Parse(wanted), null, owner, 0, Where, $"{web}/package/download/{owner}/{called}/{wanted}/", null, local) { Package = from }], from.Page);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException or ArgumentException)
        {
            throw new GdimmException($"{Where}'s answer about {name} by {team} was not a package.");
        }
    }

    static bool IsFeed(byte[] text)
    {
        try { return Updates.Parse(Encoding.UTF8.GetString(text).TrimStart('\uFEFF'), "") is not null; }
        catch (GdimmException) { return false; }
    }

    // ---- fetching

    /// <summary>A folder of its own for what arrives, under names of ours. It is gone when this is disposed; one that a crash left goes after a day.</summary>
    public sealed class Landing : IDisposable
    {
        public string Dir { get; }

        /// <param name="downloads">the manager's downloads folder (not the system's temporary one, which can be in memory)</param>
        public Landing(string downloads)
        {
            var all = Path.Combine(downloads, "arriving");
            Dir = Path.Combine(all, Guid.NewGuid().ToString("N"));
            try
            {
                if (Directory.Exists(all))
                    foreach (var old in Directory.GetDirectories(all).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1))) Remove(old);
                Directory.CreateDirectory(Dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"Couldn't use {all}: {e.Message}"); }
        }

        public void Dispose() => Remove(Dir);

        static void Remove(string dir)
        {
            try { if (Directory.Exists(dir)) AtomicFile.DeleteFolder(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Downloads what was chosen and looks into it. Here is what arrived, as the files themselves say, zips taken apart;
    /// AsSaid tells which of it is just what the address said. What didn't arrive or is no mod or plugin is deleted and named in Problems.
    /// </summary>
    /// <param name="imports">a zip without a mod or plugin in it is wanted too, to import it; else it is no use</param>
    public static async Task<(IReadOnlyList<Offered> Here, IReadOnlyList<string> Problems)> Get(IEnumerable<Offered> chosen, Landing place, Action<Offered, long, long>? progress = null, CancellationToken cancel = default, bool imports = false)
    {
        var (here, problems, room) = (new List<Offered>(), new List<string>(), LargestTogether);
        foreach (var item in chosen)
        {
            var file = OwnName(place, item.Kind);
            try
            {
                room -= await Fetch(item, file, Math.Min(room, LargestFile), progress, cancel);
                here.AddRange(await Task.Run(() => LookInto(item, file, place, imports), cancel));
            }
            catch (GdimmException e)
            {
                problems.Add($"{e.Message.Replace(Path.GetFileName(file), item.Name).TrimEnd('.')}. It came from {item.Where} and was not kept.");
                File.Delete(file);
            }
        }
        if (here.Count > Most) throw new GdimmException($"There are {here.Count} mods and plugins in that. GDIMM takes at most {Most} from one address.");
        return (here, problems);
    }

    static string OwnName(Landing place, string kind) =>
        Path.Combine(place.Dir, Guid.NewGuid().ToString("N") + (kind == "plugin" ? ManagerInfo.PluginExtension : kind == "mod" ? ManagerInfo.PackageExtension : ".zip"));

    static async Task<long> Fetch(Offered item, string file, long most, Action<Offered, long, long>? progress, CancellationToken cancel)
    {
        GdimmException TooLarge() => new($"{item.Label} is larger than the {ByteSize.Of(most)} GDIMM takes");
        if (item.Size > most) throw TooLarge();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(SelfUpdate.Patience);
            using var response = await SelfUpdate.Get(new Uri(item.Url), limit.Token, a => Allowed(a, item.Local));
            response.EnsureSuccessStatusCode();
            var total = item.Size > 0 ? item.Size : response.Content.Headers.ContentLength ?? 0;
            if (total > most) throw TooLarge();
            await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var clock = Stopwatch.StartNew();
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, limit.Token)) > 0)
            {
                done += read;
                if (done > most) throw TooLarge();
                if (item.Size > 0 && done > item.Size) throw new GdimmException($"{item.Label} is larger than it was said to be");
                if (clock.Elapsed > LongestDownload) throw new HttpRequestException("it takes far too long");
                limit.CancelAfter(SelfUpdate.Patience);      // for the next piece
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                progress?.Invoke(item, done, total);
            }
            if (item.Sha256 is { } wanted && !Hex.Of(hash.GetHashAndReset()).Equals(wanted, StringComparison.OrdinalIgnoreCase))
                throw new GdimmException($"{item.Label} arrived damaged (it is not the file that was announced). Try again");
            return done;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException || e is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new GdimmException($"Couldn't download {item.Label}: {Why(e)}");
        }
    }

    /// <summary>What a downloaded file is by what is in it. A mod that is really a plugin doesn't open: each kind opens as what it came as.</summary>
    static List<Offered> LookInto(Offered item, string file, Landing place, bool imports = false)
    {
        try
        {
            // a mod for GDIMM can have more files than a zip of mods, or one to import, is taken with
            if (ZipList.TooLong(file, large: item.Kind != "zip") is { } tooLong) throw new GdimmException($"{item.Name} can't be used: {tooLong}");
            using (var zip = ZipFile.OpenRead(file))
            {
                // the sizes a zip says are the most that is ever unpacked of it
                if (zip.Entries.Sum(e => e.Length) > LargestUnpacked || (zip.GetEntry("plugin.json")?.Length ?? 0) > LargestAnswer) throw new GdimmException($"{item.Name} would be far too large unpacked");
                if (item.Kind == "zip")
                {
                    var inside = zip.Entries.Where(e => KindOf(e.Name) is "mod" or "plugin").ToList();
                    // what it is made of and where that goes is asked when it is imported
                    if (inside.Count == 0 && imports) return [item with { Kind = "import", File = file, Size = new FileInfo(file).Length, AsSaid = true }];
                    if (inside.Count == 0) throw new GdimmException($"{item.Name} has no .gdimod or .gdiplugin file in it. If it is a mod made for something else, import it: gdimm-cli import, or the window");
                    if (inside.Count > Most) throw new GdimmException($"{item.Name} has {inside.Count} mods and plugins in it. GDIMM takes at most {Most} from one address");
                    var all = new List<Offered>();
                    foreach (var entry in inside)
                    {
                        var one = item with { Kind = KindOf(entry.Name), Name = Shown(entry.Name) };
                        var own = OwnName(place, one.Kind);
                        entry.ExtractToFile(own);
                        try { all.AddRange(LookInto(one, own, place)); }
                        catch (GdimmException e) { throw new GdimmException(e.Message.Replace(Path.GetFileName(own), one.Name)); }
                    }
                    return all;
                }
            }
            Offered said;
            if (item.Kind == "plugin")
            {
                var plugin = PluginInfo.Open(file);
                plugin.Signatures.Check(Shown(plugin.Label));
                said = item with { Id = plugin.Id, Name = Shown(plugin.Name), Version = plugin.Version, Game = Shown(plugin.Game.Name), By = Shown(string.Join(", ", plugin.Authors)), GameKey = plugin.Game.Key, Keys = plugin.Signatures.Keys };
            }
            else
            {
                var package = Package.Open(file);
                var manifest = package.Manifest;
                package.Signatures.Check(Shown(package.Label));
                Import.CheckAdded(package);
                said = item with { Id = manifest.Id, Name = Shown(manifest.Name), Version = manifest.Version, Game = Shown(manifest.Game.Name), By = Shown(string.Join(", ", manifest.Authors)), GameKey = manifest.Game.Key, Keys = package.Signatures.Keys };
            }
            // an id and a version have only letters, digits, dots and dashes: a name the messages can speak of
            var named = Path.Combine(place.Dir, $"{said.Id} {said.Version}{Path.GetExtension(file)}");
            if (File.Exists(named)) named = file;
            else File.Move(file, named);
            return [said with { File = named, Size = new FileInfo(named).Length, AsSaid = (item.Id, item.Name, item.Game) == (said.Id, said.Name, said.Game) && said.Version!.Equals(item.Version) && (item.Keys is null || item.Keys.SequenceEqual(said.Keys!)) }];
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException or NotSupportedException)
        {
            throw new GdimmException($"{item.Name} is not a {(item.Kind == "zip" ? "zip file" : item.Kind + " for GDIMM")}, or is damaged");
        }
    }
}
