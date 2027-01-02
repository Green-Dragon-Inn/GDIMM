using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>
/// What a manager's home marks the records of its games with. The secret itself stays in the home: a game's record carries a code that
/// only this secret makes, for this one game. So a folder that is handed on gives nothing away that fits another game's record.
/// </summary>
/// <param name="canon">Manager.Canon: a record can have been written while the game was known by another id</param>
public sealed class RecordKey(string secret, Func<string, string>? canon = null)
{
    internal static string NewSecret() => Hex.Of(RandomNumberGenerator.GetBytes(32));
    internal static bool IsSecret(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigitLower);

    internal bool IsFor(string named, GameContext ctx) => (canon?.Invoke(named) ?? named) == ctx.Game.Key;

    string Code(string game, string what, string text) =>
        Hex.Of(HMACSHA256.HashData(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("gdimm-record-1\n" + game)), Encoding.UTF8.GetBytes(what + "\n" + text)));

    internal string ForState(string game, string bound) => Code(game, "state", bound);
    /// <summary>Each line of a journal has the one before it in its code: none can be taken out, put in or moved.</summary>
    internal string ForLine(string game, string before, string line) => Code(game, "journal", before + "\n" + line);

    /// <summary>The same in every record of the game: what this home's are known by, whatever is in them.</summary>
    internal string ForHome(string game) => Code(game, "home", "");

    internal static bool Same(string? one, string other) => one is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(one), Encoding.UTF8.GetBytes(other));
}

/// <summary>A game's record isn't used until the player has said what to do with it. Nothing of it was believed, and nothing was written.</summary>
/// <param name="canUse">false: something about it is wrong, and it can only be put away</param>
/// <param name="unreadable">it is damaged, and not somebody else's by what it says</param>
/// <param name="changed">this home wrote it once, and it isn't as it was then</param>
public sealed class RecordUndecided(string message, bool canUse, bool unreadable = false, bool changed = false) : GdimmException(message)
{
    public bool Changed => changed;
    public bool CanUse => canUse;
    public bool Unreadable => unreadable;
}

/// <summary>A file outside the game's folder that a record names, and what using the record lets All off do with it.</summary>
public sealed record ClaimedFile(string Shown, string? Path, bool HasOriginal)
{
    public override string ToString() => Shown + (Path is null ? "" : $"  ({Path})") + (HasOriginal ? ": what was there before is put back" : ": deleted, if it is still the mod's");
}

/// <summary>What a record says, read as plain data. Nothing of it was checked against the game or done.</summary>
public sealed class RecordClaims
{
    /// <summary>Why it has to be decided on, as the player reads it.</summary>
    public required string Message { get; init; }
    public required bool CanUse { get; init; }
    /// <summary>This home wrote it once, and something has changed it since.</summary>
    public bool Changed { get; init; }
    /// <summary>Which record this was: what is used is what was shown.</summary>
    public required string Stamp { get; init; }
    public string? Manager { get; init; }
    public IReadOnlyList<string> Mods { get; init; } = [];
    public int FilesInGame { get; init; }
    public int OriginalsInGame { get; init; }
    public IReadOnlyList<ClaimedFile> Outside { get; init; } = [];
    public IReadOnlyList<string> WineSettings { get; init; } = [];
    /// <summary>The Wine prefix and the player's folders that it says were somewhere else than they are.</summary>
    public IReadOnlyList<string> Places { get; init; } = [];
    public bool NamesOutside => Outside.Count + WineSettings.Count > 0;

    public const string UseLets = "Using the record lets “All off”, and an Apply without these mods, write or delete them. If you don't know them, put the record away instead.";

    static string Count(int n, string one) => n == 1 ? "1 " + one : $"{n} {one}s";

    public string Text()
    {
        var text = new StringBuilder();
        void Section(string title, IEnumerable<string> lines)
        {
            if (text.Length > 0) text.AppendLine();
            text.AppendLine(title);
            foreach (var line in lines) text.AppendLine("  " + line);
        }
        if (!CanUse)
        {
            text.AppendLine(Message);
            return text.ToString();
        }
        Section($"MODS IT SAYS ARE IN THE GAME ({Mods.Count})", Mods.Count == 0 ? ["none"] : Mods);
        Section("FILES IN THE GAME'S FOLDER", [$"{Count(FilesInGame, "file")} put in or changed, {Count(OriginalsInGame, "original")} saved"]);
        if (Outside.Count > 0)
        {
            Section($"FILES OUTSIDE THE GAME'S FOLDER ({Outside.Count})", Outside.Select(f => f.ToString()));
            text.AppendLine(UseLets);
        }
        else Section("FILES OUTSIDE THE GAME'S FOLDER", ["none"]);
        if (WineSettings.Count > 0) Section($"WINE SETTINGS IT SAYS IT CHANGED ({WineSettings.Count})", WineSettings);
        if (Places.Count > 0) Section("FOLDERS THAT WERE SOMEWHERE ELSE", Places);
        if (Manager is not null) Section("WRITTEN BY", ["GDIMM " + Manager]);
        return text.ToString();
    }
}

/// <summary>
/// A game's record lies in the game's folder (.gdimm), and that folder can come from somebody else. So before anything of it is used, it is
/// looked at here: whether it is made of ordinary files only, and whether it carries this home's mark. Looking writes nothing. A
/// record that doesn't pass is left alone, and so is the game, until the player has chosen: use it, or put it away.
/// </summary>
static class Records
{
    const long Largest = 512L << 20;      // a hundred thousand files make fifty megabytes

    internal const string Foreign = "This game's folder has a record of mods from another GDIMM (another PC, another account, or a manager whose folder was deleted). If it is yours, use it. If the folder came from somebody else, put the record away.";
    /// <summary>For one that this home wrote. It says so itself, which somebody it was given to can leave as it is: so it is a matter of words only.</summary>
    internal const string Changed = "The record of mods in this game's folder isn't as GDIMM left it: something has changed it, or a folder of the game is a link to another place now. If you did that, use it. If the folder was with somebody else meanwhile, put the record away.";

    /// <summary>What was found in a game's .gdimm.</summary>
    internal sealed class Found
    {
        /// <summary>state.json as it was read, and the same understood; null when there is none.</summary>
        public JsonObject? Root { get; set; }
        public GameState? State { get; set; }
        /// <summary>The lines of the journal of an Apply that was cut short, or is going on now.</summary>
        public List<JsonObject> Lines { get; set; } = [];
        /// <summary>Another GDIMM has the journal open: it is applying right now.</summary>
        public bool Busy { get; set; }
        /// <summary>Why it isn't used; null when it is this home's own, or when there is none.</summary>
        public RecordUndecided? Problem { get; set; }
        public string Stamp { get; set; } = "";
    }

    static string JournalOf(string dir) => Path.Combine(dir, "journal.jsonl");

    /// <summary>What in a .gdimm folder isn't as a manager leaves it, as a sentence; null when all of it is made of ordinary files and folders.</summary>
    internal static string? OddIn(string dir)
    {
        static string Said(string name, Thing thing, bool folder) => $"{name} {thing switch { Thing.Link => "is a link to another place", Thing.Other => "is neither a file nor a folder", Thing.Folder => "is a folder", _ => folder ? "is not a folder" : "is not a file" }}";
        string? In(string folder, string shown, bool top, bool flat)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                var (file, thing) = (Path.GetFileName(path), SafeFile.Look(path));
                var name = shown + "/" + Manifest.Clean(file);
                if (thing is Thing.Link or Thing.Other) return Said(name, thing, false);
                bool Is(string its) => top && file.Equals(its, StringComparison.OrdinalIgnoreCase);
                if (thing == Thing.Folder && (flat || Is("state.json") || Is("journal.jsonl"))) return Said(name, thing, false);
                if (thing == Thing.File && (Is("originals") || Is("building"))) return Said(name, thing, true);
                if (thing == Thing.Folder && In(path, name, top: false, flat: Is("originals")) is { } inside) return inside;
            }
            return null;
        }
        return SafeFile.Look(dir) switch { Thing.Nothing => null, Thing.Folder => In(dir, ".gdimm", top: true, flat: false), var thing => Said(".gdimm", thing, true) };
    }

    static string ReadText(string path, FileShare share)
    {
        using var stream = SafeFile.OpenRead(path, share);
        if (stream.Length > Largest) throw new InvalidDataException("it is far too large");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Somebody has the file open. Any other reason why it can't be opened lasts, and is no Apply that is going on.</summary>
    internal static bool IsInUse(IOException e) => (e.HResult & 0xFFFF) is var code && (OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35);

    /// <summary>Reads what is there and judges it. Writes nothing.</summary>
    internal static Found Look(GameContext ctx, RecordKey key)
    {
        var found = new Found();
        var (stateFile, journal) = (Path.Combine(ctx.StateDir, "state.json"), JournalOf(ctx.StateDir));
        RecordUndecided Unreadable(string file) => new($"GDIMM's record of what it changed in this game can't be read ({file}). Put it away, and the game is taken as it is now: files that mods put in stay where they are. \"Revert to the original game\" takes them out as well. For a game that isn't from Steam: repair or reinstall it.", canUse: false, unreadable: true);
        try
        {
            if (OddIn(ctx.StateDir) is { } odd)
            {
                found.Problem = new($"The record of mods in this game's folder can't be used: {odd}, and GDIMM makes none like that there. The folder may have come from somebody else, or something has changed it. Put the record away, and the game is taken as it is now.", canUse: false);
                return found;
            }
            if (SafeFile.Look(stateFile) == Thing.File)
            {
                var text = ReadText(stateFile, FileShare.ReadWrite | FileShare.Delete);
                found.Stamp = StampOf(text);
                found.Root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException();
                found.State = GameState.Read(found.Root);
            }
        }
        catch (OddPath e)
        {
            found.Problem = new($"The record of mods in this game's folder can't be used: it names {e.Message}, and GDIMM never writes such a path. The folder may have come from somebody else, or something has changed it. Put the record away, and the game is taken as it is now.", canUse: false);
            return found;
        }
        catch (Exception e) when (IsDamage(e))
        {
            found.Problem = Unreadable(stateFile);
            return found;
        }

        var own = found.Root is null || IsMarked(found.Root, ctx, key);
        try
        {
            if (SafeFile.Look(journal) == Thing.File)
            {
                string? text = null;
                try { text = ReadText(journal, FileShare.None); }
                catch (IOException e) when (IsInUse(e)) { found.Busy = true; }
                // it is being written to right now: what is there so far shows whose it is
                if (found.Busy)
                    try { text = ReadText(journal, FileShare.ReadWrite | FileShare.Delete); }
                    catch (IOException e) when (IsInUse(e)) { text = ""; }
                (found.Lines, var signed) = Lines(text!, ctx, key);
                own &= signed;
                if (!signed) foreach (var line in found.Lines) GameState.CheckLine(line);
                found.Stamp += text!.Length == 0 ? "" : " " + StampOf(text);
            }
        }
        catch (OddPath e)
        {
            found.Problem = new($"The record of mods in this game's folder can't be used: it names {e.Message}, and GDIMM never writes such a path. Put the record away, and the game is taken as it is now.", canUse: false);
            return found;
        }
        catch (Exception e) when (IsDamage(e))
        {
            found.Problem = Unreadable(journal);
            return found;
        }
        if (!own)
        {
            var changed = (found.Root ?? found.Lines[0]) is var o && o["home"] is JsonValue home && home.TryGetValue<string>(out var its) && RecordKey.Same(its, key.ForHome(ctx.Game.Key));
            found.Problem = new(changed ? Changed : Foreign, canUse: true, changed: changed);
        }
        return found;
    }

    internal static bool IsDamage(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or NullReferenceException or InvalidOperationException or InvalidCastException or ArgumentException or FormatException or OverflowException;

    internal static string StampOf(string text) => Hashing.Sha256Text(text);

    // ---- the mark

    /// <summary>
    /// What the mark in state.json is made over: everything by which the record could make the manager do something outside the game's folder.
    /// Whoever changes any of it has no record of this home's any more. What is in the game's folder isn't in it, because whoever
    /// can change the record can change those files as well. But what only looks as if it were, and is behind a link, counts as outside,
    /// with the place the link leads to.
    /// </summary>
    static string Bound(JsonObject root, GameContext ctx)
    {
        var places = new Behind(ctx);
        JsonNode? Files(JsonNode? file)
        {
            if (file!["root"]!.GetValue<string>() != "game") return file.DeepClone();
            return places.LeadsTo(file["rel"]!.GetValue<string>()) is { } at ? new JsonObject { ["at"] = at, ["file"] = file.DeepClone() } : null;
        }
        JsonNode? Dirs(JsonNode? dir)
        {
            var name = dir!.GetValue<string>();
            if (!name.StartsWith("game:", StringComparison.Ordinal)) return dir.DeepClone();
            return places.LeadsTo(name[5..]) is { } at ? new JsonObject { ["at"] = at, ["dir"] = name } : null;
        }
        static JsonArray Of(JsonNode? list, Func<JsonNode?, JsonNode?> pick) => new([.. (list as JsonArray ?? []).Select(pick).Where(n => n is not null)]);
        static JsonObject Outer(JsonNode? map) => new((map as JsonObject ?? []).Where(p => !p.Key.StartsWith("game:", StringComparison.Ordinal)).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
        static JsonNode? All(JsonNode? node) => node?.DeepClone();
        return CanonicalJson.Of(new JsonObject
        {
            ["files"] = Of(root["files"], Files), ["created_dirs"] = Of(root["created_dirs"], Dirs),
            ["prefix"] = All(root["prefix"]), ["roots"] = All(root["roots"]) ?? new JsonObject(), ["dll_overrides"] = Of(root["dll_overrides"], All),
            ["left_behind"] = Of(root["left_behind"], All), ["left_dirs"] = Of(root["left_dirs"], All),
            ["numbered_dirs"] = Outer(root["numbered_dirs"]), ["went_along"] = Outer(root["went_along"]), ["taken_over"] = root["taken_over"]?.GetValue<bool>() ?? false,
        });
    }

    static bool IsMarked(JsonObject root, GameContext ctx, RecordKey key)
    {
        try
        {
            return root["written_by"] is JsonValue by && by.TryGetValue<string>(out var mark) && root["game"] is JsonValue of && of.TryGetValue<string>(out var game) &&
                   key.IsFor(game, ctx) && RecordKey.Same(mark, key.ForState(game, Bound(root, ctx)));
        }
        catch (Exception e) when (IsDamage(e) || e is GdimmException) { return false; }
    }

    /// <summary>The record as it goes into state.json, with the mark.</summary>
    internal static string Marked(JsonObject root, GameContext ctx, RecordKey key)
    {
        var how = new JsonSerializerOptions { WriteIndented = true };
        root["game"] = ctx.Game.Key;
        root["home"] = key.ForHome(ctx.Game.Key);
        root["written_by"] = null;
        // made over what will be read, and not over what is written: a name can have letters that don't come back the same
        root["written_by"] = key.ForState(ctx.Game.Key, Bound((JsonObject)JsonNode.Parse(root.ToJsonString(how))!, ctx));
        return root.ToJsonString(how);
    }

    /// <summary>
    /// The lines of a journal, and whether they are this home's. After a power cut the end of it can be half a line, or nothing but zeros:
    /// that is left out. Lines that could be read and don't have the right code are somebody else's.
    /// </summary>
    static (List<JsonObject> Lines, bool Signed) Lines(string text, GameContext ctx, RecordKey key)
    {
        var all = new List<JsonObject>();
        foreach (var line in text.Split('\n'))
        {
            try { if (JsonNode.Parse(line) is JsonObject o) all.Add(o); }
            catch (Exception e) when (e is JsonException or ArgumentException) { }
        }
        if (all.Count == 0) return (all, true);
        try
        {
            if (all[0]["game"] is not JsonValue of || !of.TryGetValue<string>(out var game) || !key.IsFor(game, ctx)) return (all, false);
            var (before, places, signed) = ("", new Behind(ctx), new List<JsonObject>());
            foreach (var line in all)
            {
                var bare = (JsonObject)line.DeepClone();
                bare.Remove("mark");
                if (line["mark"] is not JsonValue mark || !mark.TryGetValue<string>(out var its) || !RecordKey.Same(its, key.ForLine(game, before, CanonicalJson.Of(bare)))) return (all, false);
                // a link that was put into the game's folder since makes another file of it
                if (places.Of(line) != line["behind"]?.GetValue<string>()) return (all, false);
                before = its;
                signed.Add(bare);
            }
            return (signed, true);
        }
        catch (Exception e) when (IsDamage(e) || e is GdimmException) { return (all, false); }
    }

    /// <summary>The journal of an Apply: each line is on record before what it describes is done, and carries the mark. It is held open until the Apply is over.</summary>
    internal sealed class Journal : IDisposable
    {
        readonly FileStream _file;
        readonly StreamWriter _writer;
        readonly GameContext _ctx;
        readonly RecordKey _key;
        readonly Behind _places;
        string _before = "";

        /// <summary>Begins the journal of an Apply. Of two GDIMMs that come here at once only one gets the name.</summary>
        public static Journal Begin(GameContext ctx, RecordKey key)
        {
            var path = GameState.JournalFile(ctx);
            try
            {
                // one that says nothing (the power went right after it was made). It goes while it is held, so nobody else's is taken away
                if (SafeFile.Look(path) == Thing.File)
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None)) AtomicFile.Delete(path);
                return new Journal(ctx, key, SafeFile.CreateNew(path, FileShare.Read));
            }
            catch (IOException e) when (IsInUse(e) || SafeFile.Look(path) != Thing.Nothing) { throw InUse(ctx); }
        }

        Journal(GameContext ctx, RecordKey key, FileStream file)
        {
            (_ctx, _key, _places) = (ctx, key, new Behind(ctx));
            _file = file;
            _writer = new StreamWriter(_file);
            Log(new JsonObject { ["game"] = ctx.Game.Key, ["home"] = key.ForHome(ctx.Game.Key), ["begun"] = Guid.NewGuid().ToString("N") });
        }

        public void Log(JsonObject line)
        {
            if (_places.Of(line) is { } behind) line["behind"] = behind;
            var text = line.ToJsonString();
            line["mark"] = _before = _key.ForLine(_ctx.Game.Key, _before, CanonicalJson.Of(JsonNode.Parse(text)));
            _writer.WriteLine(line.ToJsonString());
            _writer.Flush();
        }

        /// <summary>What is written down has to be on the disk before it is done: after a power cut nothing else tells of a file that was renamed or put there.</summary>
        public void Sync() => _file.Flush(true);

        public void Dispose() => _writer.Dispose();

        /// <summary>Writes the lines of a journal anew, with this home's mark.</summary>
        public static void Rewrite(GameContext ctx, RecordKey key, IEnumerable<JsonObject> lines)
        {
            var (file, tmp) = (GameState.JournalFile(ctx), GameState.JournalFile(ctx) + ".gdimm-new");
            using (var journal = new Journal(ctx, key, SafeFile.Create(tmp)))
            {
                foreach (var line in lines)
                {
                    var bare = (JsonObject)line.DeepClone();
                    foreach (var name in new[] { "mark", "behind", "written_by" }) bare.Remove(name);
                    if (bare.ContainsKey("begun") || bare.Count == 0) continue;
                    journal.Log(bare);
                }
                journal.Sync();
            }
            File.Move(tmp, file, overwrite: true);
        }
    }

    /// <summary>Finds what only looks as if it were in the game's folder: a link on the way leads out of it.</summary>
    internal sealed class Behind(GameContext ctx)
    {
        readonly string _game = OffLimits.Real(ctx.GameDir);
        readonly Dictionary<string, string?> _known = new(StringComparer.Ordinal) { [""] = null };

        /// <summary>The folder where such a file really lies; null for one that is in the game's folder.</summary>
        public string? LeadsTo(string rel)
        {
            var dir = rel.LastIndexOf('/') is > 0 and var at ? rel[..at] : "";
            if (_known.TryGetValue(dir, out var known)) return known;
            string real;
            try { real = OffLimits.Real(ctx.Resolve(new TargetPath("game", dir))); }
            catch (GdimmException e) { return _known[dir] = e.Message; }      // links in a circle: nowhere in the game's folder
            return _known[dir] = OffLimits.Inside(real, _game, exact: !OperatingSystem.IsWindows()) ? null : real;
        }

        /// <summary>The same for what a journal's line is about.</summary>
        public string? Of(JsonObject line)
        {
            var places = new[] { line["key"], line["created_dir"], line["along"], line["to"] }.OfType<JsonValue>().Select(v => v.GetValue<string>())
                .Where(k => k.StartsWith("game:", StringComparison.Ordinal)).Select(k => LeadsTo(k[5..])).OfType<string>().ToList();
            return places.Count == 0 ? null : string.Join("\n", places);
        }
    }

    // ---- what the player decides

    /// <summary>What the record says, for the player to decide. Only what was read is looked at; nothing is done.</summary>
    internal static RecordClaims Claims(GameContext ctx, Found found)
    {
        var problem = found.Problem!;
        if (!problem.CanUse) return new RecordClaims { Message = problem.Message, CanUse = false, Stamp = found.Stamp };
        var state = found.State ?? new GameState();
        var behind = new Behind(ctx);
        var files = state.Files.Values.ToDictionary(f => f.Key);
        foreach (var line in found.Lines)
            if (line["entry"] is JsonObject entry && FileEntry.FromJson(entry) is var planned && (!files.TryGetValue(planned.Key, out var known) || known.Original is null)) files[planned.Key] = planned;
        var roots = found.Lines.SelectMany(l => l["roots"] as JsonObject ?? []).Select(r => (r.Key, At: r.Value!.GetValue<string>())).Concat(state.Roots.Select(r => (r.Key, At: r.Value))).Where(r => Moved.IsPlace(r.Key, r.At)).Distinct().ToList();
        var outside = new List<ClaimedFile>();
        var inGame = new List<FileEntry>();
        foreach (var file in files.Values.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            string? path = null;
            if (file.Root == "game" && behind.LeadsTo(file.Rel) is null)
            {
                inGame.Add(file);
                continue;
            }
            try { path = file.Root == "game" ? Path.Combine(behind.LeadsTo(file.Rel)!, file.Rel[(file.Rel.LastIndexOf('/') + 1)..]) : ctx.Resolve(new TargetPath(file.Root, file.Rel)); }
            catch (GdimmException) { }      // there is no such folder for this game here
            outside.Add(new(Manifest.Clean(file.Shown, 300), path is null ? null : Manifest.Clean(path, 500), file.Original is not null));
            // where the record says that this folder was then, the file is looked for as well (Moved)
            foreach (var (_, at) in roots.Where(r => r.Key == file.Root && !(ctx.RootDir(r.Key, out _) is { } now && Folders.Same(r.At, now))))
                outside.Add(new(Manifest.Clean(file.Shown, 300), Manifest.Clean(Path.Combine(at, file.Rel), 500), file.Original is not null));
        }
        foreach (var left in state.LeftBehind) outside.Add(new(Manifest.Clean(left.Entry.Shown, 300), Manifest.Clean(Path.Combine(left.Folder, left.Entry.Rel), 500), left.Entry.Original is not null));
        var prefixes = found.Lines.Select(l => (l["prefix"] as JsonValue)?.GetValue<string>()).Append(state.Prefix).OfType<string>().Distinct();
        return new RecordClaims
        {
            Message = problem.Message, CanUse = true, Changed = problem.Changed, Stamp = found.Stamp,
            Manager = (found.Root?["manager"] as JsonValue)?.TryGetValue<string>(out var by) == true ? Manifest.Clean(by) : null,
            Mods = [.. state.Applied.Select(a => Manifest.Clean($"{a.Name} {a.Version}"))],
            FilesInGame = inGame.Count, OriginalsInGame = inGame.Count(f => f.Original is not null), Outside = outside,
            WineSettings = [.. state.Overrides.Values.Select(o => Manifest.Clean($"{o.Dll}.dll: “{o.Value}” now, {(o.Previous is null ? "nothing" : $"“{o.Previous}”")} before", 200))],
            Places = [.. prefixes.Where(p => !Folders.Same(p, ctx.PrefixDir)).Select(p => "Wine prefix: " + Manifest.Clean(p, 500)), .. roots.Where(r => !(ctx.RootDir(r.Key, out _) is { } now && Folders.Same(r.At, now))).Select(r => $"{{{r.Key}}}: {Manifest.Clean(r.At, 500)}")],
        };
    }

    internal static GdimmException InUse(GameContext ctx) => new($"Another GDIMM (a window, or the command line) is applying mods to {ctx.Game.Name} right now. Wait until it is done, then try again.");

    /// <summary>Another GDIMM has the journal open, whoever's it is. What is a link or a pipe is nobody's, and isn't opened.</summary>
    static void NotInUse(GameContext ctx)
    {
        if (SafeFile.Look(ctx.StateDir) != Thing.Folder || SafeFile.Look(GameState.JournalFile(ctx)) != Thing.File) return;
        try { using var _ = new FileStream(GameState.JournalFile(ctx), FileMode.Open, FileAccess.Read, FileShare.None); }
        catch (IOException e) when (IsInUse(e)) { throw InUse(ctx); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Makes a record that was read this home's own.</summary>
    /// <param name="takenOver">the player said so, of a record that can be somebody else's: what is behind a link is then never written as a program (GameState.TakenOver)</param>
    internal static void Mark(GameContext ctx, RecordKey key, Found found, bool takenOver)
    {
        NotInUse(ctx);
        try
        {
            if (found.Lines.Count > 0) Journal.Rewrite(ctx, key, found.Lines);
            // without a state.json the journal alone says what there is
            if (found.Root is null && !takenOver) return;
            var root = (JsonObject)(found.Root?.DeepClone() ?? new JsonObject { ["format"] = 1, ["manager"] = ManagerInfo.Version });
            if (takenOver) root["taken_over"] = true;
            AtomicFile.WriteAllText(Path.Combine(ctx.StateDir, "state.json"), Marked(root, ctx, key));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"The record couldn't be written: {e.Message} It is as it was."); }
    }

    /// <summary>A folder in "set aside" that has a record in it has this at the end of its name.</summary>
    internal const string AwaySuffix = " (record)";

    /// <summary>
    /// Moves a game's whole .gdimm into a folder of the player's. Nothing in it is believed and no link in it is followed: on the same drive it
    /// only gets another name, and to another drive files and folders are copied and of a link it is written down where it leads.
    /// </summary>
    /// <returns>where it is now</returns>
    internal static string PutAway(GameContext ctx, string aside)
    {
        NotInUse(ctx);
        var moment = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
        var place = Path.Combine(aside, moment + AwaySuffix);
        for (var n = 2; SafeFile.Look(place) != Thing.Nothing; n++) place = Path.Combine(aside, $"{moment} ({n}){AwaySuffix}");
        try
        {
            var thing = SafeFile.Look(ctx.StateDir);
            if (thing == Thing.Nothing) throw new GdimmException($"There is no record in {ctx.GameDir}.");
            Directory.CreateDirectory(aside);
            if (thing == Thing.Folder && OneDrive.MoveFolder(ctx.StateDir, place))
            {
                if (OperatingSystem.IsWindows()) File.SetAttributes(place, File.GetAttributes(place) & ~FileAttributes.Hidden);
                return place;
            }
            var half = place + ".gdimm-new";
            try
            {
                Directory.CreateDirectory(half);
                if (thing == Thing.Folder) CopyAway(ctx.StateDir, half);
                else CopyOne(ctx.StateDir, Path.Combine(half, "gdimm"), thing);
                Directory.Move(half, place);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { if (SafeFile.Look(half) == Thing.Folder) AtomicFile.DeleteFolder(half); }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
                throw;
            }
            if (thing == Thing.Folder) AtomicFile.DeleteFolder(ctx.StateDir);
            else SafeFile.Clear(ctx.StateDir);
            return place;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"The record couldn't be moved to {place}: {e.Message}{(Applier.IsDiskFull(e) ? " Make room on that drive." : "")} Nothing in the game was changed.");
        }
    }

    static void CopyAway(string from, string to)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(from))
        {
            var (name, thing) = (Path.Combine(to, Path.GetFileName(path)), SafeFile.Look(path));
            if (thing != Thing.Folder) CopyOne(path, name, thing);
            else
            {
                Directory.CreateDirectory(name);
                CopyAway(path, name);
            }
        }
    }

    static void CopyOne(string from, string to, Thing thing)
    {
        if (thing == Thing.File) SafeFile.Copy(from, to);
        else SafeFile.WriteText(to + ".txt", thing == Thing.Link ? $"This was a link to {new FileInfo(from).LinkTarget}\n" : "This was neither a file nor a folder.\n");
    }
}

/// <summary>A path that no GDIMM writes into a record. The message is the path, to show.</summary>
sealed class OddPath(string path) : Exception($"“{Manifest.Clean(path, 200)}”");
