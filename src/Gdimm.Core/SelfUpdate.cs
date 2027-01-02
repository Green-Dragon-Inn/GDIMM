using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>A release of the manager itself, as GitHub tells of it: nothing here is to be trusted before Fetch has checked it. An address is null when there is none that may be used.</summary>
public sealed record ManagerRelease(ModVersion Version, string Notes, string Page, Uri? Archive, Uri? Sums, Uri? Signature, long Size)
{
    public bool CanDownload => Archive is not null && Sums is not null;
}

/// <summary>
/// The manager's own updates, from its releases on GitHub (scripts/release.sh makes them). Everything that isn't a
/// window is here: asking, choosing the file, checking it, unpacking it, and putting it where the old program was.
/// A plain GET is all that is sent, with the program's name and version.
///
/// It has to hold when the place the files come from is taken over, so nothing a server says is believed. The list of
/// hashes must be signed with a key that is built in (ReleaseKeys); the version and the archive's hash are taken from that list;
/// the archive must have that hash; and the version must be newer than the running one.
/// </summary>
public static class SelfUpdate
{
    const string Releases = "https://api.github.com/repos/Green-Dragon-Inn/GDIMM";
    public const string ReleasesPage = "https://github.com/Green-Dragon-Inn/GDIMM/releases";
    const string SumsName = "SHA256SUMS.txt", SignatureName = SumsName + ".sig";
    // the published program is about 50 MB, packed or not
    internal const long LargestArchive = 300L << 20;
    const long LargestProgram = 500L << 20;
    const int LargestAnswer = 1 << 20, LargestSums = 64 << 10, LargestSignature = 64 << 10;
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    static readonly TimeSpan LongestDownload = TimeSpan.FromHours(1);

    // no cookies: GitHub's download pages hand some out, and they would be sent back. Where an answer leads on to is looked at in Get
    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };      // each request has its own limit
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GDIMM/" + ManagerInfo.Version);
        return client;
    }

    /// <summary>
    /// GDIMM_RELEASES names another place to look for releases, for the tests and for trying a release out. This is no way in:
    /// whoever can set an environment variable for the program can already run programs as the player. And what comes from there
    /// must be signed with a built-in key all the same; the tests hand theirs over in code.
    /// </summary>
    internal static string? OtherPlace => Environment.GetEnvironmentVariable("GDIMM_RELEASES") is { Length: > 0 } other ? other.TrimEnd('/') : null;

    /// <summary>GitHub by https and nothing else; or the one server that GDIMM_RELEASES names, by https or on this PC.</summary>
    internal static bool Allowed(Uri address)
    {
        if (!address.IsAbsoluteUri || address.UserInfo.Length > 0) return false;
        var secure = address.Scheme == Uri.UriSchemeHttps;
        if (OtherPlace is { } other && Uri.TryCreate(other, UriKind.Absolute, out var place) && place.Scheme == address.Scheme && place.Authority == address.Authority)
            return secure || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback;
        return secure && address.IsDefaultPort && (address.Host is "github.com" or "api.github.com" || address.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));
    }

    /// <summary>Asks for an address, and goes where the answer leads on to, looking at every step first.</summary>
    /// <param name="allowed">for what isn't the manager's own (FromAddress): which addresses may be asked</param>
    internal static async Task<HttpResponseMessage> Get(Uri address, CancellationToken cancel, Func<Uri, bool>? allowed = null)
    {
        for (var step = 0; step < 6; step++)
        {
            if (!(allowed ?? Allowed)(address))
                throw new HttpRequestException(allowed is null ? $"{address.GetLeftPart(UriPartial.Authority)} is not a place GDIMM gets its updates from"
                    : $"it leads on to {address.Scheme}://{address.IdnHost}, and only https addresses without a name or password in them are used");
            var response = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } next) return response;
            response.Dispose();
            address = new Uri(address, next);
        }
        throw new HttpRequestException("the address leads on and on");
    }

    /// <summary>A small file, whole. Null when there is none.</summary>
    internal static async Task<byte[]?> GetSmall(Uri address, int most, CancellationToken cancel, Func<Uri, bool>? allowed = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Patience);
        using var response = await Get(address, limit.Token, allowed);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
        var data = new byte[most + 1];
        var length = await input.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, limit.Token);
        return length <= most ? data[..length] : throw new HttpRequestException("the answer is far too large");
    }

    /// <summary>What went wrong, as a sentence among others.</summary>
    internal static string Said(Exception e) => e is OperationCanceledException ? "there was no answer in time." : e.Message.TrimEnd('.', ' ') + ".";

    // ---- is there a newer one

    /// <summary>"windows" or "linux", as in the names of a release's files; null on a system there is no release for.</summary>
    public static string? ThisSystem => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : null;

    /// <summary>The players' download for a system: exactly this name, so never the kit for mod makers.</summary>
    public static string ArchiveName(string version, string system) => $"GDIMM-{version}-{system}{(system == "windows" ? ".zip" : ".tar.gz")}";

    public static string ProgramName(string system) => system == "windows" ? "GDIMM.exe" : "GDIMM";

    /// <summary>What GitHub says about its latest release. Null when that isn't one for players: a draft, a pre-release, a tag that is no version.</summary>
    internal static ManagerRelease? Read(string json, Uri from, string? system)
    {
        if (JsonNode.Parse(json) is not JsonObject root) throw new JsonException();
        if (root["draft"]?.GetValue<bool>() == true || root["prerelease"]?.GetValue<bool>() == true) return null;
        var tag = root["tag_name"]?.GetValue<string>() ?? "";
        var number = tag.StartsWith('v') ? tag[1..] : tag;
        if (!ModVersion.TryParse(number, out var version) || version.Label is not null) return null;

        var archive = system is null ? "" : ArchiveName(number, system);
        var assets = (root["assets"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        JsonObject? Asset(string name) => assets.FirstOrDefault(a => a["name"]?.GetValue<string>() == name);
        Uri? At(JsonObject? asset) => Uri.TryCreate(from, asset?["browser_download_url"]?.GetValue<string>() ?? "?", out var uri) && asset is not null && Allowed(uri) ? uri : null;
        // shown as a link to click. Not what the answer says its page is: that may be anywhere on GitHub, in anybody's repository
        var page = ReleasesPage + "/tag/v" + Uri.EscapeDataString(number);
        var file = Asset(archive);
        return new ManagerRelease(version, root["body"]?.GetValue<string>() ?? "", page, At(file), At(Asset(SumsName)), At(Asset(SignatureName)), file?["size"]?.GetValue<long>() ?? 0);
    }

    /// <summary>
    /// Asks for the latest release. Newer is null when there is none newer than the running version, or none is known:
    /// for as long as the repository is private the answer is "not found". Problem says why there was no answer at all.
    /// </summary>
    public static async Task<(ManagerRelease? Newer, string? Problem)> Look(string running, CancellationToken cancel = default)
    {
        try
        {
            var address = new Uri((OtherPlace ?? Releases) + "/releases/latest");
            if (await GetSmall(address, LargestAnswer, cancel) is not { } answer) return (null, null);
            var release = Read(Encoding.UTF8.GetString(answer), address, ThisSystem);
            // a release without the download for this system, its list of hashes or its signature can't be installed, so it
            // isn't announced either: a notice that can only send the player off to get something by hand helps nobody but
            // whoever put such a release there
            if (ThisSystem is not null && release is not null && release is not { Archive: not null, Sums: not null, Signature: not null }) return (null, null);
            return (release is not null && ModVersion.TryParse(running, out var have) && release.Version > have ? release : null, null);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UriFormatException)
        {
            return (null, "Couldn't ask for a newer version of the manager: " + Said(e));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return (null, "Couldn't ask for a newer version of the manager: the answer was not a release.");
        }
    }

    const string AskedOption = "manager_asked", LeftOption = "manager_left";

    /// <summary>
    /// The same for the window. At start it asks only with "Check for updates on start" on, at most once an hour, and says nothing of
    /// a version the player has left. When the player asks, none of that counts.
    /// </summary>
    public static async Task<(ManagerRelease? Newer, string? Problem)> Ask(Manager manager, string running, bool byHand, DateTime now)
    {
        if (!byHand)
        {
            if (manager.Option("check_updates", "true") != "true") return (null, null);
            // a time that is still to come is from a clock that was wrong
            if (long.TryParse(manager.Option(AskedOption, ""), out var asked) && now.Ticks - asked is >= 0 and < TimeSpan.TicksPerHour) return (null, null);
        }
        try { manager.SetOption(AskedOption, now.Ticks.ToString()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
        {
            if (!byHand) return (null, null);      // it would ask at every start
        }
        var answer = await Task.Run(() => Look(running));
        var left = !byHand && answer.Newer is { } newer && ModVersion.TryParse(manager.Option(LeftOption, ""), out var version) && newer.Version <= version;
        return left ? (null, null) : answer;
    }

    /// <summary>The player doesn't want this version now: it isn't offered at start again. A newer one is.</summary>
    public static void Leave(Manager manager, ManagerRelease release) => manager.SetOption(LeftOption, release.Version.ToString());

    // ---- getting it

    /// <summary>
    /// Only the published program, which is one file, can be replaced by one. Started from a build folder the program is a
    /// library among others, and that library says where it is; inside the one file it has no place of its own.
    /// </summary>
    public static bool CanReplace(string? program, string libraryLocation) => program is not null && libraryLocation.Length == 0 && File.Exists(program);

    static string WorkDir(string program) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(program))!, ".gdimm-update");
    static string Aside(string program) => program + ".gdimm-old";
    static FileStream Lock(string dir)
    {
        var file = Path.Combine(dir, "lock");
        if (SafeFile.Look(file) is Thing.Link or Thing.Other) SafeFile.Clear(file);
        return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>
    /// The folder beside the program where the new one is made ready: on the same drive, so that putting it in place is
    /// only a new name. It is this manager's alone, and gone when this is disposed.
    /// </summary>
    public sealed class Workplace : IDisposable
    {
        public string Program { get; }
        public string Dir { get; }
        /// <summary>The hash of the new program as it was unpacked from the checked download.</summary>
        internal string? FreshSha { get; set; }

        /// <summary>Just before the new program takes the old one's place: it has to be the file that was checked, still.</summary>
        public void StillChecked(string fresh)
        {
            if (FreshSha is null || SafeFile.Look(fresh) != Thing.File || Hashing.Sha256File(fresh) != FreshSha)
                throw new GdimmException("The new program was changed after it was checked, so it was not installed. Nothing was changed. Something on this PC is interfering with the manager's folder.");
        }
        readonly FileStream _lock;

        public Workplace(string program)
        {
            (Program, Dir) = (program, WorkDir(program));
            var cant = $"GDIMM can't update itself here: it may not write to its folder, {Path.GetDirectoryName(Dir)}. Nothing was changed. Move the program to a folder of yours, or put the new version there yourself.";
            try
            {
                // whatever stands there was not put there by this update: a folder somebody else made, or a link to
                // somewhere else, would be a place where the new program can be swapped before it is started
                var there = SafeFile.Look(Dir);
                if (there is not (Thing.Folder or Thing.Nothing)) SafeFile.Clear(Dir);
                else if (there == Thing.Folder)
                {
                    try { using (Lock(Dir)) { } }
                    catch (IOException) { throw new GdimmException("Another window of the manager is updating it right now. Nothing was changed by this one."); }
                    AtomicFile.DeleteFolder(Dir);
                }
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Dir);
                else Directory.CreateDirectory(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                if (SafeFile.Look(Dir) != Thing.Folder) throw new GdimmException(cant);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException(cant); }
            try { _lock = Lock(Dir); }
            catch (UnauthorizedAccessException) { throw new GdimmException(cant); }
            catch (IOException) { throw new GdimmException("Another window of the manager is updating it right now. Nothing was changed by this one."); }
        }

        public void Dispose()
        {
            _lock.Dispose();
            try { AtomicFile.DeleteFolder(Dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // CleanUp takes it at the next start
        }
    }

    /// <summary>Removes what an update left beside the program: on Windows the old one, which can't be deleted while it runs. False when something is still in use.</summary>
    public static bool CleanUp(string program)
    {
        try
        {
            var (old, work) = (Aside(program), WorkDir(program));
            if (SafeFile.Look(old) != Thing.Nothing && File.Exists(program)) Discard(old);
            switch (SafeFile.Look(work))
            {
                case Thing.Nothing: return true;
                case Thing.Folder:
                    using (Lock(work)) { }      // an update that is going on in another window keeps it
                    AtomicFile.DeleteFolder(work);
                    return true;
                default: SafeFile.Clear(work); return true;      // a link, and not what it leads to
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Of a link, the link.</summary>
    static void Discard(string file)
    {
        if (SafeFile.Look(file) != Thing.Folder) AtomicFile.Delete(file);
    }

    /// <summary>
    /// The players' download for a system in a SHA256SUMS.txt: which version it is, by its name, and its hash.
    /// Null when there is none, or more than one.
    /// </summary>
    internal static (ModVersion Version, string Sha256)? ArchiveIn(string sums, string system)
    {
        var found = new List<(ModVersion, string)>();
        foreach (var line in sums.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            // "<64 hex digits>  <name>"; a star before the name stands for "read as binary"
            if (line.Length < 67 || line[64] != ' ' || line[65] is not (' ' or '*') || !line[..64].All(Uri.IsHexDigit)) continue;
            var parts = line[66..].Split('-');
            if (parts.Length == 3 && ModVersion.TryParse(parts[1], out var version) && line[66..] == ArchiveName(parts[1], system)) found.Add((version, line[..64].ToLowerInvariant()));
        }
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Downloads a release into the workplace, checks it and takes the program out of it. Returns the new program's file.</summary>
    /// <param name="running">the version that runs now: only a newer one is taken, whatever is offered</param>
    public static Task<string> Fetch(ManagerRelease release, string running, string system, Workplace place, Action<long, long>? progress = null, CancellationToken cancel = default) =>
        Fetch(release, running, system, place, ReleaseKeys.All, progress, cancel);

    internal static async Task<string> Fetch(ManagerRelease release, string running, string system, Workplace place, IReadOnlyList<ReleaseKey> keys, Action<long, long>? progress = null, CancellationToken cancel = default)
    {
        GdimmException Refused(string why) => new($"GDIMM {release.Version} was not installed: {why} Nothing was changed.");
        if (release is not { Archive: { } from, Sums: { } sumsAt }) throw Refused("it has no download for this system.");
        try
        {
            // first who made it, then what it is, and only then the download itself
            if (release.Signature is null || await GetSmall(release.Signature, LargestSignature, cancel) is not { } signature)
                throw Refused("it isn't signed, so there is no telling who made it.");
            var sums = await GetSmall(sumsAt, LargestSums, cancel) ?? throw Refused($"its {SumsName} is missing.");
            if (!keys.Any(k => k.Signed(sums, signature))) throw Refused("its signature is not one of ours. Don't install it by hand either before you know why.");
            if (ArchiveIn(Encoding.UTF8.GetString(sums), system) is not { } signed) throw Refused($"its {SumsName} doesn't name the download for this system.");
            if (!signed.Version.Equals(release.Version)) throw Refused($"its files are signed as version {signed.Version}.");
            if (!ModVersion.TryParse(running, out var have) || signed.Version <= have) throw Refused($"it is not newer than the {running} you have.");
            if (release.Size is <= 0 or > LargestArchive) throw Refused("the size of its download can't be right.");

            // one stream from the first byte to the last: what is unpacked is what was checked
            await using var archive = new FileStream(Path.Combine(place.Dir, "download"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(Patience);
            using (var response = await Get(from, limit.Token))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
                var clock = Stopwatch.StartNew();
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, limit.Token)) > 0)
                {
                    done += read;
                    if (done > release.Size) throw Refused("its download is larger than it should be.");
                    if (clock.Elapsed > LongestDownload) throw new HttpRequestException("it takes far too long");
                    limit.CancelAfter(Patience);      // for the next piece
                    hash.AppendData(buffer, 0, read);
                    await archive.WriteAsync(buffer.AsMemory(0, read), cancel);
                    progress?.Invoke(done, release.Size);
                }
            }
            if (Hex.Of(hash.GetHashAndReset()) != signed.Sha256) throw Refused("the download arrived damaged (it is not the file that was signed). Try again.");
            archive.Position = 0;
            var fresh = Unpack(archive, system, place.Dir);
            place.FreshSha = Hashing.Sha256File(fresh);
            return fresh;
        }
        // a cancellation that isn't the player's is a server that doesn't answer
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException || e is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new GdimmException($"Couldn't download GDIMM {release.Version}: {Said(e)} Nothing was changed.");
        }
    }

    /// <summary>
    /// Takes the one program out of a release's archive and writes nothing else. An archive in which any name leads out of
    /// the folder, or that has links in it, or not exactly one program at its top, is not one of ours and is refused whole.
    /// </summary>
    internal static string Unpack(Stream archive, string system, string dir)
    {
        var program = ProgramName(system);
        var target = Path.Combine(dir, program);
        var found = 0;

        void Take(string name, bool plainFile, bool folder, long size, Func<Stream?> open)
        {
            var parts = name.Split('/');
            if (name.Length == 0 || name[0] == '/' || name.Contains('\\') || name.Contains(':') || parts.Contains("..") || !plainFile && !folder)
                throw new GdimmException($"The download is not a release of GDIMM: it has \"{name}\" in it. Nothing was changed.");
            if (size > LargestProgram) throw new InvalidDataException("it is far too large");
            if (folder || (name.StartsWith("./") ? name[2..] : name) != program) return;
            if (++found > 1) return;
            using var input = open() ?? Stream.Null;
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                if ((done += read) > LargestProgram) throw new InvalidDataException("it is far too large");
                output.Write(buffer, 0, read);
            }
            output.Flush(true);      // all of it is on the drive before it takes the old one's place
        }

        try
        {
            if (system == "windows")
            {
                using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
                foreach (var entry in zip.Entries)
                {
                    var kind = (entry.ExternalAttributes >> 16) & 0xF000;      // what it was on a Unix system: 0 not said, 8 a file, 4 a folder
                    var folder = entry.FullName.EndsWith('/');
                    Take(entry.FullName, !folder && kind is 0 or 0x8000, folder, entry.Length, entry.Open);
                }
            }
            else
            {
                using var unzipped = new GZipStream(archive, CompressionMode.Decompress);
                using var tar = new TarReader(unzipped);
                while (tar.GetNextEntry() is { } entry)
                    Take(entry.Name, entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile, entry.EntryType == TarEntryType.Directory, entry.Length, () => entry.DataStream);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            throw new GdimmException($"Couldn't unpack the download: {Said(e)} Nothing was changed.");
        }
        if (found != 1) throw new GdimmException($"The download is not a release of GDIMM: {(found == 0 ? $"there is no {program} in it" : $"it has more than one {program} in it")}. Nothing was changed.");
        AtomicFile.SetMode(target, (UnixFileMode)0b111_101_101);
        return target;
    }

    /// <summary>
    /// Starts the new program once, only to say its version (App's Program.cs answers without opening a window), while the
    /// old one is still in place: a program that doesn't run on this PC never gets there. It has a second use. The old
    /// program can't load parts of itself any more once its file was replaced, and starting a program is such a part.
    /// </summary>
    public static async Task TryOut(string program, ModVersion version, TimeSpan patience)
    {
        var why = "";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, "--version") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            using var late = new CancellationTokenSource(patience);
            try
            {
                var said = (await process.StandardOutput.ReadToEndAsync(late.Token)).Trim();
                await process.WaitForExitAsync(late.Token);
                if (process.ExitCode != 0) why = $"it ended with code {process.ExitCode}";
                else if (said.Length > 0 && !(ModVersion.TryParse(said, out var its) && its.Equals(version))) why = "it says it is " + said[..Math.Min(40, said.Length)];
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                why = "it doesn't answer";
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            why = e.Message;
        }
        if (why.Length > 0) throw new GdimmException($"GDIMM {version} doesn't work on this PC ({why}). Nothing was changed.");
    }

    /// <summary>
    /// Puts the new program where the running one is, and returns what takes that back. With <paramref name="moveAside"/>
    /// (Windows, where a running program can't be written over but can be given another name) the old one is moved aside first.
    /// Without, the new one takes the name in one step, and there is a program under it at every moment.
    /// </summary>
    public static Action Swap(string program, string fresh, bool moveAside)
    {
        var old = moveAside ? Aside(program) : fresh + ".before";
        if (AtomicFile.ModeOf(program) is { } mode) AtomicFile.SetMode(fresh, AtomicFile.Runnable(mode));
        void PutBack()
        {
            for (var round = 0; ; round++)
            {
                try
                {
                    File.Move(old, program, overwrite: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // something looks at the file for a moment, as antivirus programs do
                    if (round == 10) throw new GdimmException($"The update failed, and the old program couldn't be given its name back: {Said(e)} It is still there: rename {old} to {Path.GetFileName(program)}.");
                    Thread.Sleep(200);
                }
            }
        }
        try
        {
            if (moveAside)
            {
                if (SafeFile.Look(old) != Thing.Nothing) Discard(old);
                File.Move(program, old);
            }
            else SafeFile.Copy(program, old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"The new version couldn't be put in place: {Said(e)} Nothing was changed. If other windows of the manager are open, close them and try again.");
        }
        try
        {
            File.Move(fresh, program, overwrite: !moveAside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (moveAside) PutBack();
            throw new GdimmException($"The new version couldn't be put in place: {Said(e)} The old one is still there.");
        }
        return PutBack;
    }
}
