using System.Text;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>A mod that is switched on, with the player's settings for it (every setting has a value).</summary>
public sealed record EnabledMod(Package Package, IReadOnlyDictionary<string, string> Settings)
{
    public Manifest Manifest => Package.Manifest;
    public string Id => Package.Manifest.Id;
    /// <summary>Its number in each named order it puts files into, as it stands in their names: worked out for each plan (LoadOrder.Numbered).</summary>
    internal IReadOnlyDictionary<string, string> Numbers { get; init; } = new Dictionary<string, string>();

    /// <summary>Where a copy step puts its file or folder, with the mod's number in it where the step has one.</summary>
    internal TargetPath To(CopyOp copy) => copy.Order is not null && Numbers.TryGetValue(copy.Order, out var number) ? copy.To with { Rel = copy.To.Rel.Replace(LoadOrder.Token, number) } : copy.To;

    public static EnabledMod Of(Package package, IReadOnlyDictionary<string, string>? chosen)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var def in package.Manifest.Settings)
            settings[def.Id] = chosen is not null && chosen.TryGetValue(def.Id, out var value) && def.Check(value) is null ? value : def.Default;
        return new EnabledMod(package, settings);
    }

    /// <summary>Only what differs from the defaults: the defaults are the same game files as without settings.</summary>
    public IReadOnlyDictionary<string, string> NonDefaultSettings()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var def in Manifest.Settings)
            if (Settings[def.Id] != def.Default) result[def.Id] = Settings[def.Id];
        return result;
    }

    public AppliedMod ToApplied() => new(Id, Manifest.Name, Manifest.Version.ToString(), Package.ContentId, Manifest.Multiplayer, NonDefaultSettings())
    {
        Personal = [.. Manifest.Settings.Where(d => d.Personal && Settings[d.Id] != d.Default).Select(d => d.Id).Order(StringComparer.Ordinal)],
    };
}

public enum Severity { Blocking, Warning }

/// <summary>What sort of problem it is. Problems are shown by sort, in this order.</summary>
public enum ProblemKind { Record, UnexpectedFiles, GameFiles, Missing, Conflict, NotReady, Other }

/// <param name="Files">The files it is about, when it is about files: one problem names all of them, instead of one problem for each.</param>
public sealed record Problem(Severity Severity, string Message, IReadOnlyList<string> ModIds, ProblemKind Kind = ProblemKind.Other, IReadOnlyList<string>? Files = null)
{
    /// <summary>
    /// For a conflict that the player's ranking can settle (Manager.RankOver): which of the mods in ModIds can be let
    /// win, and over which. Mostly all; fewer when another can't be left out. Empty for everything a ranking doesn't settle.
    /// </summary>
    public IReadOnlyList<UseChoice> Choices { get; internal set; } = [];
    public IReadOnlyList<string> CanWin => [.. Choices.Select(c => c.ModId)];
    /// <summary>When it is about files that mods bring: each mod's own copy.</summary>
    public IReadOnlyList<ModFile> Copies => _copies;
    internal readonly List<ModFile> _copies = [];
    /// <summary>What helps with this one, when that is something else than what helps with its kind.</summary>
    public string? Fix { get; init; }
}

/// <summary>One mod's copy of a file that others bring differently. Facts: what can be known of it without running it. It is read when it is asked for.</summary>
public sealed record ModFile(string File, string ModId, string Name, Lazy<string> Facts);

public enum ChangeKind { Add, Replace, Patch, Update, Restore, Delete, Keep, Setting }

public sealed record Change(ChangeKind Kind, string Path, string Detail)
{
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant(),-8} {Path}{(Detail.Length > 0 ? "  (" + Detail + ")" : "")}";
}

abstract record Content;
sealed record Absent : Content;
sealed record OnDisk(string Path, string Sha, long Size) : Content;
sealed record InBackup(string Sha, long Size) : Content;
sealed record InPackage(Package Package, PayloadFile File) : Content;
sealed record InMemory(byte[] Data, string Sha) : Content;
/// <summary>
/// A file that a plugin builds when it is applied. It isn't built to plan: what it will be is known by what it is made
/// from (Recipe). KnownSha is the hash it had when it was last built from exactly that, so a file that is there and
/// right is seen to be right without building it again.
/// </summary>
sealed record Made(BuildGroup Group, string Output, string Recipe, string? KnownSha, long KnownSize) : Content;

/// <summary>Everything one plugin builds in one go: the files of all mods that give it some, and the game's files it writes from them.</summary>
sealed class BuildGroup
{
    public required string PluginId { get; init; }
    /// <summary>The plugin as a message names it.</summary>
    public required string PluginName { get; init; }
    public required string Name { get; init; }
    public required Gdimm.Plugins.IFileBuilder Builder { get; init; }
    public required Gdimm.Plugins.BuildJob Job { get; init; }
    public required IReadOnlyList<EnabledMod> Mods { get; init; }
    public required IReadOnlyList<string> Writes { get; init; }
    public required string Recipe { get; init; }
}

/// <param name="Left">for a file that lies where a folder of the player's was before: then AbsPath is there, and not where Target is now</param>
sealed record FileAction(string Key, string AbsPath, TargetPath Target, Content Source, FileEntry? NewEntry, OriginalInfo? BackupFirst, LeftBehind? Left = null)
{
    /// <summary>The same file under another number: it is renamed, when it is still that file by then, and not copied out of the package again.</summary>
    public (string Key, string Path)? From { get; init; }
    /// <summary>For a file with a number in its name that the player changed, and that goes along to its mod's next number: the mod's own file, for when that can't be done.</summary>
    public InPackage? Instead { get; init; }
}

/// <summary>What an Apply would do. Making a plan changes nothing; it can be shown first.</summary>
public sealed class Plan
{
    public required GameContext Context { get; init; }
    public List<Problem> Problems { get; } = [];
    public List<Change> Changes { get; } = [];
    public List<string> Notes { get; } = [];
    public List<AppliedMod> NewApplied { get; init; } = [];
    /// <summary>Files in the folders the game loads everything from that no mod brought. It is the last of the notes, too.</summary>
    public LooseFiles? Loose { get; internal set; }
    internal List<FileAction> Actions { get; } = [];
    /// <summary>The mods that are switched on and were left out of this plan because a game update changed files they replace.</summary>
    public IReadOnlyList<HeldMod> Held { get; internal set; } = [];
    /// <summary>Mods that are switched off and go out with this plan, or are out already, and are held all the same for when they are switched on again.</summary>
    internal IReadOnlyList<HeldMod> HeldOff { get; set; } = [];
    /// <summary>The game was updated since its records were written, and the update left the files alone that mods replace (Manager.NoteUpdate).</summary>
    internal bool LeftAlone { get; set; }
    /// <summary>The records this plan was made from (GameState.Stamp).</summary>
    internal string StateStamp { get; set; } = "";
    internal Dictionary<string, FileEntry?> EntryUpdates { get; } = [];
    internal List<(string Dll, string? Value)> OverrideEdits { get; } = [];
    internal Dictionary<string, OverrideEntry> NewOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Originals that were worked out instead of found in the game, by hash: Apply stores them with the others.</summary>
    internal Dictionary<string, byte[]> NewOriginals { get; } = [];
    /// <summary>The files whose saved original is dropped without going back into the game, as they were on record: Apply keeps those originals in SetAsideDir.</summary>
    internal List<FileEntry> Dropped { get; } = [];
    /// <summary>Those of them (by key) that would go back into the game, and may not. They are copied: should the Apply be cut short, the next plan looks at the saved one again.</summary>
    internal HashSet<string> NotBack { get; } = new(StringComparer.Ordinal);
    /// <summary>Files under a mod's number that were changed outside, as they are now (Original): Apply moves them to SetAsideDir before anything takes their place.</summary>
    internal List<(string Path, FileEntry File)> Aside { get; } = [];
    /// <summary>What no mod brought and lies in a folder with a mod's number in its name: it goes along when the number changes.</summary>
    /// <remarks>In this order: what is in the way of one has gone along itself before. ModId: whose it is.</remarks>
    internal List<(TargetPath From, TargetPath To, string Path, string ModId)> Along { get; } = [];
    /// <summary>The folders with a mod's number in their name, as they are after this Apply, and the id of each one's mod (GameState.NumberedDirs).</summary>
    internal Dictionary<string, string> NumberedDirs { get; } = new(StringComparer.Ordinal);
    /// <summary>Where no mod may put anything: Apply looks once more, right before it writes.</summary>
    internal OffLimits OffLimits { get; init; } = null!;
    /// <summary>Where such originals of this game go.</summary>
    public required string SetAsideDir { get; init; }
    /// <summary>After Apply: where the originals are that it set aside.</summary>
    public IReadOnlyList<string> Kept { get; internal set; } = [];
    /// <summary>The same, each with what it is.</summary>
    public IEnumerable<string> KeptWords => Kept.Select(f => $"{f}  ({(SetAside.IsChanged(SetAsideDir, f) ? "a mod's file, as it was changed" : "what was there before the mods")})");
    /// <summary>Files that a newer version of a mod brings with this plan and that are not put in, because the one in the game was changed since.</summary>
    public List<string> NotUpdated { get; } = [];
    /// <summary>Files of the mods' that stay in the game though their mods go, because something else wrote to them. Sha: for one that the game had a file of its own for, as it is then; else null. Why: when it stays for another reason.</summary>
    public List<(TargetPath File, string? Sha, string? Why)> Stays { get; } = [];
    /// <summary>The same for files in a folder of the player's that is somewhere else now, as whole paths, each with the reason.</summary>
    internal List<(string Path, string Why)> StaysElsewhere { get; } = [];
    /// <summary>How many files of the mods' stay, as a sentence; null when none does.</summary>
    public string? StaysWords => (Stays.Count + StaysElsewhere.Count, Stays.All(s => s.Why is null) && StaysElsewhere.All(s => s.Why == Moved.ChangedSince)) switch
    {
        (0, _) => null,
        (1, var changed) => $"1 file {(changed ? "that was changed since" : "of theirs")} stays.",
        (var many, var changed) => $"{many} files {(changed ? "that were changed since" : "of theirs")} stay.",
    };
    /// <summary>After Apply: what couldn't be taken out of such a folder, each with the reason, as sentences without their full stop.</summary>
    public List<string> NotTakenOut { get; } = [];
    /// <summary>After Apply: the folders the mods made that are still there ("game:mods/new").</summary>
    internal IReadOnlyList<string> StaysFolders { get; set; } = [];
    /// <summary>The files (by key) that get the permission to run, on Linux.</summary>
    internal HashSet<string> Executables { get; } = new(StringComparer.Ordinal);
    internal bool AppliedChanged { get; set; }
    /// <summary>How the game is started from here once this is applied. null: no mod says anything about it.</summary>
    public Launch? Launch { get; internal set; }
    /// <summary>The parts of mods that are left out because the game's own file is another version (only_if_crc), by mod.</summary>
    internal List<(string ModId, string Part)> LeftOut { get; } = [];
    /// <summary>What two mods brought differently and the ranking or an "overrides" settled.</summary>
    internal List<Win> Wins { get; } = [];
    /// <summary>The same for the player, by pair of mods. It is in the notes, too.</summary>
    public IReadOnlyList<SettledPair> Settled { get; internal set; } = [];
    /// <summary>What the player's ranking decides now, thing by thing.</summary>
    public IReadOnlyList<SettledThing> Ranked { get; internal set; } = [];
    /// <summary>The files (by key) where the player's own stays, whatever the mods bring.</summary>
    internal HashSet<string> OwnStays { get; } = new(StringComparer.Ordinal);
    /// <summary>Lists that stand in another order than the record knows, and whose record this plan leaves as it is.</summary>
    internal HashSet<string> ArrangedNow { get; } = new(StringComparer.Ordinal);

    /// <summary>The order of the mods that are on, and where the game is told of it.</summary>
    public GameOrder Order { get; internal set; } = new([], [], []);

    public bool CanApply => Problems.All(p => p.Severity != Severity.Blocking);
    public bool NothingToDo => Actions.Count == 0 && EntryUpdates.Count == 0 && OverrideEdits.Count == 0 && Along.Count == 0 && !AppliedChanged;
    public IEnumerable<Problem> Blocking => Problems.Where(p => p.Severity == Severity.Blocking);
    public IEnumerable<Problem> Warnings => Problems.Where(p => p.Severity == Severity.Warning);

    public string Summary()
    {
        if (!CanApply) return "Can't apply: " + PlanReport.Brief(this);
        if (NothingToDo) return "The game matches your choices.";
        var parts = new List<string>();
        void Count(string word, params ChangeKind[] kinds)
        {
            var n = Changes.Count(c => kinds.Contains(c.Kind));
            if (n > 0) parts.Add($"{word} {n} file{(n == 1 ? "" : "s")}");
        }
        Count("add", ChangeKind.Add);
        Count("replace", ChangeKind.Replace, ChangeKind.Update);
        Count("patch", ChangeKind.Patch);
        Count("put back", ChangeKind.Restore);
        Count("remove", ChangeKind.Delete);
        var settings = Changes.Count(c => c.Kind == ChangeKind.Setting);
        if (settings > 0) parts.Add($"change {settings} Wine setting{(settings == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Apply will update GDIMM's records." : "Apply will " + string.Join(", ", parts) + ".";
    }
}

/// <summary>Makes a file from another one (a "derive" step). original: the game's own version of the file, null when it has none.</summary>
public delegate byte[] FileMaker(byte[]? original, byte[] source);

public static class Planner
{
    abstract record Contribution(EnabledMod Mod);
    sealed record Derived(EnabledMod Mod, DeriveOp Op) : Contribution(Mod);
    sealed record Put(EnabledMod Mod, PayloadFile File, CopyMode Mode, IReadOnlyList<string> Expect, bool Numbered) : Contribution(Mod);
    sealed record Rem(EnabledMod Mod, IReadOnlyList<string> Expect) : Contribution(Mod);
    sealed record Xform(EnabledMod Mod, Op Op) : Contribution(Mod);
    sealed record Built(EnabledMod Mod, BuildGroup Group, string Output) : Contribution(Mod);
    sealed class Chain(TargetPath target)
    {
        public TargetPath Target = target;
        public List<Contribution> Steps = [];
    }

    /// <summary>The name of an archive's entry as AppliedMod.LeftOut has it: as the mod spells it, so it is the same on every PC.</summary>
    static string PartName(ArchiveOp op, ArchiveEntry entry) => op.File + ":" + entry.Entry.Replace('\\', '/');

    /// <summary>
    /// Adds to the record of the mods what the fingerprint needs to know besides the mods themselves: the builds of the
    /// plugins that make their files, the parts that were left out, which mods they won over, and which "local" mods change files of a mod that everyone needs.
    /// </summary>
    static void Describe(Plan plan, List<EnabledMod> mods, Dictionary<string, Chain> chains, List<(string With, EnabledMod Mod, string Name, string Sha)> gifts, Func<string, PluginInfo?>? plugins)
    {
        // what lost to another mod's is not in the game. (Files and settings that lost are out of the chains already)
        var lost = plan.Wins.Where(w => w.Slot == Slot.Entry).Select(w => (w.Loser.Id, w.Place, w.Part)).ToHashSet();
        // what a step does to its file, as places in it and what comes to stand there
        IEnumerable<(EnabledMod Mod, string Place, string Value)> Effects(Contribution step)
        {
            var mod = step.Mod;
            return step switch
            {
                Put put => [(mod, "", put.File.Sha256 + (put.Mode == CopyMode.Config ? " config" : ""))],
                Rem => [(mod, "", "removed")],
                Derived derived => [(mod, "", derived.Op.From.Key + " " + derived.Op.With)],
                Built built => gifts.Where(g => g.With == built.Group.PluginId + "/" + built.Group.Name).Select(g => (g.Mod, "given " + g.Name.ToLowerInvariant(), g.Sha)),
                Xform { Op: PatchOp patch } => patch.Bytes.Select(b => (mod, "at " + b.Offset, Hex.Of(b.New))).Concat(patch.Find.Select(f => (mod, "find " + f.Pattern, f.Replace + " " + f.Occurrences))),
                Xform { Op: DeltaOp delta } => [(mod, "delta", string.Join(' ', delta.Patches.Select(p => mod.Package.Files[p].Sha256)))],
                Xform { Op: IniOp ini } => ini.Set.Select(s => (mod, "[" + s.Section.ToLowerInvariant() + "] " + s.Key.ToLowerInvariant(), Render(s.Value, mod))),
                Xform { Op: LinesOp lines } => Rendered(lines, mod).Select(l => (mod, "line [" + l.Section?.ToLowerInvariant() + "] " + l.Line.Trim().ToLowerInvariant(), l.Line)),
                Xform { Op: ArchiveOp archive } => archive.Replace.Concat(archive.Add).Where(e => !plan.LeftOut.Contains((mod.Id, PartName(archive, e))) && !lost.Contains((mod.Id, archive.File.Key, PartName(archive, e))))
                    .Select(e => (mod, "entry " + ZipEdit.KeyOf(e.Entry), e.Text is not null ? "text " + Render(e.Text, mod) : mod.Package.Files[e.From!].Sha256)),
                _ => throw new InvalidOperationException(),
            };
        }
        var effects = chains.ToDictionary(c => c.Key, c => c.Value.Steps.SelectMany(Effects).ToList(), StringComparer.Ordinal);

        // the files of the mods that everyone needs, and the files those are made from
        var needed = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void Need(string key, string modId)
        {
            if (!needed.TryGetValue(key, out var by)) needed[key] = by = new(StringComparer.Ordinal);
            if (!by.Add(modId) || !chains.TryGetValue(key, out var chain)) return;
            foreach (var derived in chain.Steps.OfType<Derived>()) Need(derived.Op.From.Key, modId);
        }
        foreach (var (key, all) in effects)
            foreach (var effect in all.Where(e => e.Mod.Manifest.Multiplayer == Multiplayer.Everyone)) Need(key, effect.Mod.Id);
        // a file stays one that everyone needs when another mod's is used for it: whoever changes it has changed what everyone has
        foreach (var win in plan.Wins.Where(w => w.Loser.Manifest.Multiplayer == Multiplayer.Everyone))
            foreach (var key in win.Slot != Slot.Gift ? [win.Place] : chains.Where(c => c.Value.Steps.OfType<Built>().Any(b => b.Group.PluginId + "/" + b.Group.Name == win.Place)).Select(c => c.Key))
                Need(key, win.Loser.Id);

        var changes = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var (key, by) in needed)
        {
            if (!effects.TryGetValue(key, out var all)) continue;
            var theirs = all.Where(e => e.Mod.Manifest.Multiplayer == Multiplayer.Everyone).ToLookup(e => e.Place, e => e.Value);
            foreach (var effect in all.Where(e => e.Mod.Manifest.Multiplayer == Multiplayer.Local))
            {
                // the same thing from both (a loader that several mods bring) changes nothing
                if (theirs[effect.Place].Any() && theirs[effect.Place].All(v => v == effect.Value)) continue;
                if (!changes.TryGetValue(effect.Mod.Id, out var whose)) changes[effect.Mod.Id] = whose = new(StringComparer.Ordinal);
                whose.UnionWith(by);
            }
        }

        for (var i = 0; i < mods.Count; i++)
        {
            var mod = mods[i];
            // a step for another system counts too, so that Windows and Linux give the same code
            var used = mod.Manifest.Install.Where(op => op.When?.Settings is not { } wanted || wanted.All(w => mod.Settings.GetValueOrDefault(w.Key) == w.Value))
                .Select(op => op switch { DeriveOp d => d.PluginId, BuildOp b => b.PluginId, _ => null }).OfType<string>().Distinct().Order(StringComparer.Ordinal);
            plan.NewApplied[i] = plan.NewApplied[i] with
            {
                Plugins = [.. used.Select(id => plugins?.Invoke(id)).OfType<PluginInfo>().Select(p => new UsedPlugin(p.Id, p.Name, p.Version.ToString(), p.ContentId))],
                LeftOut = [.. plan.LeftOut.Where(l => l.ModId == mod.Id).Select(l => l.Part).Distinct().Order(StringComparer.Ordinal)],
                ChangesFilesOf = [.. changes.GetValueOrDefault(mod.Id) ?? []],
                // an entry that contains the other's is the mods' own doing and the same everywhere: that is no news
                WinsOver = [.. plan.Wins.Where(w => w.Winner.Id == mod.Id && w.Why != Reason.Contains).Select(w => w.Loser.Id).Distinct().Order(StringComparer.Ordinal)],
                WonThrough = plan.Wins.Where(w => w.Winner.Id == mod.Id && w.Why != Reason.Contains).GroupBy(w => w.Loser.Id)
                    .Where(g => g.All(w => w.Through is not null)).ToDictionary(g => g.Key, g => g.Select(w => w.Through!.Id).Order(StringComparer.Ordinal).First()),
            };
        }
    }

    /// <summary>
    /// For the lists that are in another order than these mods have by themselves (the player's ranking, a "load_after", or the player or the
    /// game has rearranged them): where each mod's lines stand among all the mods', and where they would. The same for named orders.
    /// </summary>
    static void DescribeOrder(Plan plan, GameState state, Dictionary<string, Chain> chains, Dictionary<string, (Content Content, string OriginalSha)> finals, LoadOrder order, IReadOnlyList<EnabledMod> mods)
    {
        var written = new List<WrittenOrder>();
        var together = new List<HashSet<string>>();      // the mods in each place the order is written to
        LoadOrder? unranked = null;
        void Remember(string modId, ListPlace place)
        {
            var index = plan.NewApplied.FindIndex(a => a.Id == modId);
            plan.NewApplied[index] = plan.NewApplied[index] with { ListOrder = [.. plan.NewApplied[index].ListOrder, place] };
        }
        foreach (var (name, stands) in LoadOrder.Named(mods))
        {
            written.Add(new WrittenOrder(name, [.. stands.Select(m => (m.Numbers[name], m.Manifest.Name))], order.LastWins(name), false));
            together.Add([.. stands.Select(m => m.Id)]);
            foreach (var (modId, place) in order.Places(name, stands)) Remember(modId, place);
        }
        foreach (var (key, chain) in chains.Where(c => c.Value.Steps.Any(s => s is Xform { Op: LinesOp })).OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var entry = plan.Actions.FirstOrDefault(a => a.Key == key)?.NewEntry ?? (plan.EntryUpdates.TryGetValue(key, out var updated) ? updated : state.Files.GetValueOrDefault(key));
            var steps = chain.Steps.OfType<Xform>().Where(s => s.Op is LinesOp).Select(s => (s.Mod, (LinesOp)s.Op)).ToList();
            var (byNeeds, asItIs) = (LinesOf(steps, order, byNeeds: true), LinesOf(steps, order));
            var arranged = entry is not null && (entry.Arranged || plan.ArrangedNow.Contains(key));
            together.Add([.. asItIs.Select(b => b.Mod.Id)]);
            if (!arranged && state.Files.GetValueOrDefault(key)?.AddedLines is { } had && entry?.AddedLines is { } gets && InAnotherOrder(had, gets) &&
                !LinesOf(steps, unranked ??= new LoadOrder(mods, [])).Select(b => b.Mod.Id).SequenceEqual(asItIs.Select(b => b.Mod.Id)))
                plan.Notes.Add($"The mods' lines in {chain.Target} get another order: the mod priority counts for them. What is higher in it is loaded later, so its lines come further down.");
            if (asItIs.Select(b => b.Mod.Id).Distinct().Count() > 1)
                written.Add(new WrittenOrder(chain.Target.ToString(), [.. asItIs.Select(b => b.Mod).DistinctBy(m => m.Id).Select(m => ("", m.Manifest.Name))], null, arranged));
            if (entry is not { AddedLines: { Count: > 1 } added } || !arranged && byNeeds.Select(b => b.Mod.Id).SequenceEqual(asItIs.Select(b => b.Mod.Id)) || !finals.TryGetValue(key, out var final) || final.Content is Absent or Made) continue;
            var file = $"{{{chain.Target.Root}}}/{key[(key.IndexOf(':') + 1)..]}";      // in small letters: two mods, and two PCs, can spell it differently
            var data = Materialize(final.Content, plan.Context);
            var wanted = byNeeds.SelectMany(b => b.Add.Select(a => (b.Mod, a.Section, a.Line))).Where(l => added.Any(a => IniEditor.SameLine(a, l.Section, l.Line))).ToList();
            foreach (var part in wanted.GroupBy(l => l.Section?.ToLowerInvariant()))
            {
                var lines = part.Select(l => l.Line.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var at = lines.Select(l => IniEditor.PlaceOf(data, part.First().Section, l)).ToList();
                var stands = at.Select(a => at.Count(b => b < a) + 1).ToList();
                if (stands.SequenceEqual(stands.Order())) continue;
                foreach (var (mod, _, line) in part)
                {
                    var n = lines.FindIndex(l => l.Equals(line.Trim(), StringComparison.OrdinalIgnoreCase));
                    Remember(mod.Id, new ListPlace(file + (part.Key is null ? "" : $"[{part.Key}]"), n + 1, stands[n]));
                }
            }
        }
        plan.Order = order.Show(written);
        // where neither list nor number has both of them, the game is told of no order between the two
        plan.Notes.AddRange(order.Overruled().Where(o => together.Any(t => t.Contains(o.High) && t.Contains(o.Low))).Select(o => o.Text));
    }

    /// <summary>Whether the lines that are in both stand in another order in one than in the other.</summary>
    static bool InAnotherOrder(IReadOnlyList<AddedLine> one, IReadOnlyList<AddedLine> other) =>
        !one.Where(a => other.Any(b => IniEditor.SameLine(a, b.Section, b.Line))).Zip(other.Where(a => one.Any(b => IniEditor.SameLine(a, b.Section, b.Line)))).All(p => IniEditor.SameLine(p.First, p.Second.Section, p.Second.Line));

    internal static bool Holds(Condition? when, GameContext ctx, EnabledMod mod)
    {
        if (when is null) return true;
        if (when.Platforms is { Count: > 0 } platforms && !platforms.Contains(ctx.Platform)) return false;
        if (when.Settings is not null)
            foreach (var wanted in when.Settings)
                if (!mod.Settings.TryGetValue(wanted.Key, out var has) || has != wanted.Value) return false;
        return true;
    }

    internal static string Render(string template, EnabledMod mod) =>
        Regex.Replace(template, @"\{setting\.([A-Za-z0-9_]+)\}", m =>
        {
            var def = mod.Manifest.Settings.First(s => s.Id == m.Groups[1].Value);
            return def.Render(mod.Settings[def.Id]);
        });

    /// <summary>Mods in the order they are put in: what a mod needs comes before it, otherwise by id.</summary>
    internal static List<EnabledMod> Order(IReadOnlyList<EnabledMod> enabled)
    {
        var byId = enabled.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var ordered = new List<EnabledMod>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Visit(EnabledMod mod)
        {
            if (!seen.Add(mod.Id)) return;
            foreach (var requirement in mod.Manifest.Requires.OrderBy(r => r.Id, StringComparer.Ordinal))
                if (byId.TryGetValue(requirement.Id, out var needed)) Visit(needed);
            ordered.Add(mod);
        }
        foreach (var mod in enabled.OrderBy(m => m.Id, StringComparer.Ordinal)) Visit(mod);
        return ordered;
    }

    /// <summary>
    /// One file's steps by kind: what puts, removes or makes the whole file first, then deltas, then what changes something
    /// in it. So it doesn't matter how the mods' ids sort. What a mod does before its own whole-file step stays before it.
    /// </summary>
    /// <param name="deltasLast">For a delta that was made from the file as another mod's patch leaves it: mods with a delta come after the others.</param>
    static List<Contribution> ByKind(List<Contribution> steps, bool deltasLast)
    {
        var lastWhole = new Dictionary<string, int>(StringComparer.Ordinal);
        var lastDelta = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i] is Put or Rem or Derived) lastWhole[steps[i].Mod.Id] = i;
            else if (steps[i] is Xform { Op: DeltaOp }) lastDelta[steps[i].Mod.Id] = i;
        }
        int Rank(Contribution step, int at)
        {
            if (at <= lastWhole.GetValueOrDefault(step.Mod.Id, -1)) return 0;
            var delta = lastDelta.GetValueOrDefault(step.Mod.Id, -1);
            return deltasLast ? delta < 0 ? 1 : 2 : at <= delta ? 1 : 2;
        }
        return [.. steps.Select((step, at) => (Step: step, Rank: Rank(step, at))).OrderBy(x => x.Rank).Select(x => x.Step)];
    }

    /// <summary>
    /// The values that mods set in one ini file: two mods with different values for one key can't be on together, unless
    /// one of them needs the other. Then its value is the one that is used, and a note says so. (What the ranking
    /// settles is settled before: SettleSettings.)
    /// </summary>
    static void CheckIni(Dictionary<string, List<(EnabledMod Mod, string Value, string Shown)>> values, TargetPath target, Ranking ranking, Plan plan)
    {
        var settled = new List<(EnabledMod Winner, EnabledMod Loser, string Shown)>();
        foreach (var set in values.Values)
            for (var later = 1; later < set.Count; later++)
                for (var earlier = 0; earlier < later; earlier++)
                {
                    var (winner, value, shown) = set[later];
                    var loser = set[earlier].Mod;
                    if (set[earlier].Value == value) continue;
                    if (!ranking.Needs(winner, loser.Id))
                    {
                        List<(EnabledMod Mod, string Value)> all = [.. set.Select(v => (v.Mod, v.Value))];
                        var (one, other) = new Contest(all, ranking, needs: true).Open;
                        (winner, loser, shown) = (set[one].Mod, set[other].Mod, set[one].Shown);
                        var named = Contest.Named(all, one, other);
                        throw new Clash($"{PlanReport.Names([.. named.Select(m => m.Manifest.Name)])} set the same settings to different values", loser, winner, $"{target}: {shown}")
                            { Among = named, Choices = Contest.Choices(all, ranking, needs: true) };
                    }
                    if (later == set.Count - 1) settled.Add((winner, loser, $"{shown} = {value}"));
                }
        foreach (var pair in settled.GroupBy(x => (Winner: x.Winner.Id, Loser: x.Loser.Id)))
        {
            var (winner, loser, _) = pair.First();
            plan.Notes.Add($"{winner.Manifest.Name} and {loser.Manifest.Name} set the same settings in {target} to different values. {winner.Manifest.Name} needs {loser.Manifest.Name}, so its values are used: {string.Join(", ", pair.Select(x => x.Shown))}.");
        }
    }

    /// <summary>What a "lines" step puts in, with the player's settings; a line that is nothing but an empty setting is left out.</summary>
    static IEnumerable<(string? Section, string Line)> Rendered(LinesOp op, EnabledMod mod) =>
        op.Add.Select(line => (op.Section, Line: Render(line, mod))).Where(l => l.Line.Trim().Length > 0);

    /// <summary>
    /// Every mod's lines for one file, in the order they go in. A mod's own lines stay together, in its order. What a mod
    /// needs comes before it, and so on as LoadOrder has it. Where that says nothing, mods that everyone needs come before the
    /// others, so that a friend's local mod doesn't move their lines; then the lines' own text decides. Never a mod's name: it can change without the mod being another
    /// build, and equal fingerprints have to mean equal files. Lines for the end of the file come before those for a
    /// section, which may have to be made there.
    /// </summary>
    static List<(EnabledMod Mod, List<(string? Section, string Line)> Add)> LinesOf(IEnumerable<(EnabledMod Mod, LinesOp Op)> steps, LoadOrder order, bool byNeeds = false)
    {
        var blocks = steps.GroupBy(s => s.Mod.Id).Select(g => (g.First().Mod, Add: g.SelectMany(s => Rendered(s.Op, s.Mod)).ToList()))
            .OrderBy(b => b.Mod.Manifest.Multiplayer == Multiplayer.Everyone ? 0 : 1)
            .ThenBy(b => string.Join('\n', b.Add.Select(a => a.Line + "\t" + a.Section)).ToLowerInvariant(), StringComparer.Ordinal).ThenBy(b => b.Mod.Id, StringComparer.Ordinal).ToList();
        var ordered = order.Sort(blocks, b => b.Mod.Id, byNeeds);
        return [.. new[] { true, false }.SelectMany(end => ordered.Select(b => (b.Mod, b.Add.Where(a => a.Section is null == end).ToList()))).Where(b => b.Item2.Count > 0)];
    }

    /// <summary>
    /// Several mods put a file of their own in one place: the ranking or an "overrides" says whose is used, and the others'
    /// steps for that file are taken out. When it isn't settled, the reason is returned, for the place where it shows.
    /// </summary>
    static Clash? SettleFile(Chain chain, Ranking ranking, Plan plan)
    {
        // what each mod's own steps end in, when they put the file
        var puts = chain.Steps.GroupBy(s => s.Mod.Id).Select(g => g.LastOrDefault(s => s is Put or Rem or Derived)).OfType<Put>().ToList();
        if (puts.Select(p => p.File.Sha256).Distinct().Count() < 2) return null;
        List<(EnabledMod Mod, string Value)> all = [.. puts.Select(p => (p.Mod, p.File.Sha256))];
        var contest = new Contest(all, ranking);
        // a mod that also patches or edits the file made those steps for its own one: without it, half of the mod would be left
        bool CanLose(EnabledMod mod) => chain.Steps.Where(s => s.Mod.Id == mod.Id).All(s => s is Put or Rem);
        var losers = contest.Winner < 0 ? [] : contest.Losers.ToList();
        var stuck = losers.FindIndex(l => !CanLose(puts[l].Mod));
        if (contest.Winner >= 0 && stuck < 0)
        {
            plan.Wins.AddRange(contest.Wins(Slot.File, chain.Target.Key, chain.Target.ToString()));
            chain.Steps.RemoveAll(s => losers.Any(l => puts[l].Mod.Id == s.Mod.Id));
            return null;
        }
        var (a, b) = contest.Winner < 0 ? contest.Open : (Math.Max(losers[stuck], contest.Winner), Math.Min(losers[stuck], contest.Winner));
        var (mod, other) = (puts[a].Mod, puts[b].Mod);
        var named = Contest.Named(all, a, b);
        var reason = string.Concat(named.Where(m => !CanLose(m)).Select(m => $". {m.Manifest.Name} has more steps for them that are made for its own ones, so those can't be left out"));
        return new Clash($"{Contest.Say(named, "install the same files, with different contents")}{reason}", other, mod)
            { Among = named, Choices = Contest.Choices(all, ranking, canLose: CanLose), Copies = [.. puts.Select(p => (p.Mod, p.File))] };
    }

    /// <summary>The same for single settings in an ini file: the values that lose are taken out of their steps. What isn't settled stays, for CheckIni to refuse.</summary>
    static void SettleSettings(Chain chain, Ranking ranking, Plan plan)
    {
        static string PlaceOf(string section, string key) => section.Trim() + "\n" + key.Trim();
        var values = new Dictionary<string, List<(EnabledMod Mod, string Value, string Shown)>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < chain.Steps.Count; i++)
        {
            var mod = chain.Steps[i].Mod;
            if (chain.Steps[i] is not Xform { Op: IniOp ini } || chain.Steps.Skip(i).Any(s => s.Mod.Id == mod.Id && s is Put or Rem or Derived)) continue;
            foreach (var (section, key, value) in ini.Set)
            {
                if (!values.TryGetValue(PlaceOf(section, key), out var set)) values[PlaceOf(section, key)] = set = [];
                set.RemoveAll(v => v.Mod.Id == mod.Id);
                set.Add((mod, Render(value, mod), section.Trim().Length == 0 ? key.Trim() : $"[{section.Trim()}] {key.Trim()}"));
            }
        }
        foreach (var (place, set) in values)
        {
            if (set.All(v => v.Value == set[0].Value)) continue;
            var contest = new Contest([.. set.Select(v => (v.Mod, v.Value))], ranking, needs: true);
            if (contest.Winner < 0) continue;
            // when the mods' own "requires" gives the same value, nothing had to be settled
            var byThemselves = !set.Where((v, later) => set.Take(later).Any(w => w.Value != v.Value && !ranking.Needs(v.Mod, w.Mod.Id))).Any();
            if (byThemselves && set[contest.Winner].Value == set[^1].Value) continue;
            plan.Wins.AddRange(contest.Wins(Slot.Setting, chain.Target.Key, $"{chain.Target}: {set[contest.Winner].Shown}"));
            var losers = contest.Losers.Select(l => set[l].Mod.Id).ToHashSet();
            for (var i = chain.Steps.Count - 1; i >= 0; i--)
            {
                if (chain.Steps[i] is not Xform { Op: IniOp ini } step || !losers.Contains(step.Mod.Id)) continue;
                var left = ini.Set.Where(s => !PlaceOf(s.Section, s.Key).Equals(place, StringComparison.OrdinalIgnoreCase)).ToList();
                if (left.Count == ini.Set.Count) continue;
                if (left.Count == 0) chain.Steps.RemoveAt(i);
                else chain.Steps[i] = step with { Op = ini with { Set = left } };
            }
        }
    }

    sealed record SteamList(string Which, SteamFiles Files);
    static volatile SteamList? _lastList;

    /// <param name="knownNames">The names of mods that are in the list but off, so a message can say "needs GOME Mod Loader" instead of its id.</param>
    /// <param name="sameGame">Turns a game's key into the one it is kept under, for mods that name the same game differently.</param>
    /// <param name="ranked">The mods the player has ranked, highest first: whose is used when they bring the same thing differently.</param>
    /// <param name="setAside">Where originals go that nothing puts back (Plan.Dropped).</param>
    /// <param name="knownBuild">The game's build when its files were last seen to be as the manager left them (Holds.Updated).</param>
    /// <param name="home">The manager's home, which mods are kept out of.</param>
    /// <param name="switchedOff">Whether the player switched a plugin off: then it is not asked for anything.</param>
    public static Plan Build(GameContext ctx, GameState state, IReadOnlyList<EnabledMod> enabled, HashCache hashes, string setAside, string? knownBuild, IReadOnlyDictionary<string, string>? knownNames = null,
        Func<string, string>? sameGame = null, Func<string, string, FileMaker?>? makers = null,
        Func<string, string, (Gdimm.Plugins.IFileBuilder Builder, string Build)?>? builders = null, Func<string, PluginInfo?>? plugins = null,
        IReadOnlyList<string>? ranked = null, string? home = null, Func<string, bool>? switchedOff = null)
    {
        var mods = Order(enabled);
        var order = new LoadOrder(mods, ranked ?? []);
        var wrongOrder = order.Problems().ToList();
        mods = order.Numbered(mods, ctx, wrongOrder);
        using var open = Package.KeepOpen(mods.Select(m => m.Package));
        var plan = new Plan { Context = ctx, SetAsideDir = setAside, OffLimits = new OffLimits(ctx, home), NewApplied = [.. mods.Select(m => m.ToApplied())] };
        void Block(ProblemKind kind, string message, params string[] modIds) => plan.Problems.Add(new Problem(Severity.Blocking, message, modIds, kind));
        plan.StateStamp = state.Stamp;
        if (state.Busy) Block(ProblemKind.NotReady, $"Another GDIMM (a window, or the command line) is applying mods to {ctx.Game.Name} right now. Wait until it is done, then look again.");
        // the same trouble with many files is one problem with a list of files
        var bundles = new Dictionary<(ProblemKind, string, string), (Problem Problem, List<string> Files)>();
        void BlockFile(FileTrouble trouble, string file, params string[] modIds)
        {
            // what a mod as a whole lacks is said once, and not again for its files
            if (plan.Problems.Any(p => p.Files is null && p.Message.TrimEnd('.') == trouble.Message && p.ModIds.Intersect(modIds).Any())) return;
            var clash = trouble as Clash;
            var choices = clash?.Choices ?? [];
            if (clash is { Among.Count: > 0 }) modIds = [.. clash.Among.Select(m => m.Id)];
            var about = (trouble.Kind, trouble.Message, string.Join(' ', modIds) + "|" + string.Join(' ', choices.Select(c => c.ModId)));
            if (!bundles.TryGetValue(about, out var bundle))
            {
                var files = new List<string>();
                bundles[about] = bundle = (new Problem(Severity.Blocking, trouble.Message, modIds, trouble.Kind, files) { Choices = choices }, files);
                plan.Problems.Add(bundle.Problem);
            }
            // one choice is for all of its files
            else bundle.Problem.Choices = [.. bundle.Problem.Choices.Zip(choices, (had, now) => had with { Over = [.. had.Over.Union(now.Over)] })];
            bundle.Files.Add(file);
            bundle.Problem._copies.AddRange((clash?.Copies ?? []).Select(c => new ModFile(file, c.Mod.Id, c.Mod.Manifest.Name, new(() => Libraries.Facts(c.Mod.Package, c.File)))));
        }

        // null when the plugin is on, or isn't there at all
        string? IsOff(EnabledMod mod, string pluginId) => plugins?.Invoke(pluginId) is { } off && switchedOff?.Invoke(pluginId) == true
            ? $"{mod.Manifest.Name} needs the plugin {off.Name}, which is switched off (switch it on under the list of mods, under Settings, or with: gdimm-cli plugins on {pluginId})" : null;

        plan.Problems.AddRange(wrongOrder);

        // ---- do the mods fit this manager, this game and each other
        var byId = mods.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var ranking = new Ranking(ranked ?? [], byId);
        var managerVersion = ModVersion.Parse(ManagerInfo.Version);
        var declared = new HashSet<(string, string)>();      // pairs of which one says that it can't be on with the other, and both spellings of each
        foreach (var mod in mods)
        {
            var m = mod.Manifest;
            if ((sameGame?.Invoke(m.Game.Key) ?? m.Game.Key) != ctx.Game.Key) Block(ProblemKind.Other, $"{m.Name} is for {m.Game.Name}, not for {ctx.Game.Name}.", m.Id);
            if (m.MinManager is { } min && min > managerVersion) plan.Problems.Add(new Problem(Severity.Blocking, $"{m.Name} needs GDIMM {min} or newer; this is {ManagerInfo.Version}.", [m.Id], ProblemKind.Missing)
                { Fix = $"Update GDIMM: this is {ManagerInfo.Version}, and {m.Name} needs {min} or newer." });
            foreach (var requirement in m.Requires)
            {
                if (!byId.TryGetValue(requirement.Id, out var needed))
                    Block(ProblemKind.Missing, knownNames is not null && knownNames.TryGetValue(requirement.Id, out var known)
                        ? $"{m.Name} needs {known}, which is off."
                        : $"{m.Name} needs the mod '{requirement.Id}'{(requirement.Range is null ? "" : " " + requirement.Range)}, which is not in your list. Ask whoever gave you {m.Name} for it.", m.Id);
                else if (requirement.Range is { } range && !range.Allows(needed.Manifest.Version))
                    plan.Problems.Add(new Problem(Severity.Blocking, $"{m.Name} needs {needed.Manifest.Name} {range}; you have {needed.Manifest.Version}.", [m.Id, needed.Id], ProblemKind.Missing)
                    { Fix = range.WantsNewer(needed.Manifest.Version) ? $"Get the newer version of {needed.Manifest.Name}: {range}. You have {needed.Manifest.Version}." : $"Use another version of {needed.Manifest.Name}: {range}. You have {needed.Manifest.Version}." });
            }
            foreach (var requirement in m.RequiresPlugins)
            {
                var wanted = requirement.Range is null ? "" : " " + requirement.Range;
                if (plugins?.Invoke(requirement.Id) is not { } plugin)
                    Block(ProblemKind.Missing, $"{m.Name} needs the plugin '{requirement.Id}'{wanted}, which is not added. Ask whoever gave you {m.Name} for it.", m.Id);
                else if (IsOff(mod, requirement.Id) is { } off) Block(ProblemKind.Missing, off + ".", m.Id);
                else if (requirement.Range is { } range && !range.Allows(plugin.Version))
                    Block(ProblemKind.Missing, $"{m.Name} needs the plugin {plugin.Name}{wanted}; you have {plugin.Version}. Ask whoever gave you {m.Name} for that version.", m.Id);
            }
            foreach (var conflict in m.Conflicts)
                if (byId.TryGetValue(conflict, out var other) && declared.Add((m.Id, other.Id)) && declared.Add((other.Id, m.Id))) Block(ProblemKind.Conflict, $"{m.Name} and {other.Manifest.Name} can't be on together.", m.Id, other.Id);
            if (m.Game.TestedBuilds.Count > 0 && !string.IsNullOrEmpty(ctx.BuildId) && !m.Game.TestedBuilds.Contains(ctx.BuildId))
                plan.Problems.Add(new Problem(Severity.Warning, $"{m.Name} was tested with build {string.Join(", ", m.Game.TestedBuilds)} of the game; yours is {ctx.BuildId}. It may still work.", [m.Id], ProblemKind.GameFiles));
        }

        // ---- what each mod wants, file by file
        var chains = new Dictionary<string, Chain>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, (string Value, List<string> Owners)>(StringComparer.OrdinalIgnoreCase);
        // what mods hand to plugins ("build" steps): by plugin and builder, each file under the name it was given, from every mod that gives it
        var given = new Dictionary<string, Dictionary<string, List<(string Name, PayloadFile File, EnabledMod Mod)>>>(StringComparer.Ordinal);
        var givers = new Dictionary<string, List<EnabledMod>>(StringComparer.Ordinal);
        var gifts = new List<(string With, EnabledMod Mod, string Name, string Sha)>();      // every file every mod gives, also the shared ones
        Chain ChainOf(TargetPath target)
        {
            if (!chains.TryGetValue(target.Key, out var chain)) chains[target.Key] = chain = new Chain(target);
            return chain;
        }
        foreach (var mod in mods)
        {
            foreach (var op in mod.Manifest.Install)
            {
                if (!Holds(op.When, ctx, mod)) continue;
                switch (op)
                {
                    case CopyOp copy:
                        foreach (var (file, relative) in mod.Package.Expand(copy.From))
                        {
                            if (relative.Length == 0 && copy.To.Rel.Length == 0)
                            {
                                Block(ProblemKind.Other, $"{mod.Manifest.Name}: the copy of the file '{copy.From}' needs a file name to copy to.", mod.Id);
                                continue;
                            }
                            // a name with a number in it is the manager's own making: a file that is there under it is somebody else's, and not one to replace
                            ChainOf(relative.Length == 0 ? mod.To(copy) : mod.To(copy).Combine(relative)).Steps.Add(new Put(mod, file, copy.Order is null ? copy.Mode : CopyMode.New, copy.Expect, copy.Order is not null));
                        }
                        break;
                    case RemoveOp remove:
                        ChainOf(remove.File).Steps.Add(new Rem(mod, remove.Expect));
                        break;
                    case PatchOp patch:
                        ChainOf(patch.File).Steps.Add(new Xform(mod, patch));
                        break;
                    case DeltaOp delta:
                        ChainOf(delta.File).Steps.Add(new Xform(mod, delta));
                        break;
                    case IniOp ini:
                        ChainOf(ini.File).Steps.Add(new Xform(mod, ini));
                        break;
                    case LinesOp lines:
                        ChainOf(lines.File).Steps.Add(new Xform(mod, lines));
                        break;
                    case ArchiveOp archive:
                        ChainOf(archive.File).Steps.Add(new Xform(mod, archive));
                        break;
                    case DeriveOp derive:
                        ChainOf(derive.File).Steps.Add(new Derived(mod, derive));
                        break;
                    case BuildOp build:
                    {
                        // the files are only collected here: what a plugin builds, it builds from all mods' files at once
                        if (!given.TryGetValue(build.With, out var files)) given[build.With] = files = new(StringComparer.OrdinalIgnoreCase);
                        foreach (var (file, relative) in mod.Package.Expand(build.From))
                        {
                            var name = relative.Length == 0 ? build.As.Length > 0 ? build.As : file.Path[(file.Path.LastIndexOf('/') + 1)..]
                                : build.As.Length > 0 ? build.As + "/" + relative : relative;
                            gifts.Add((build.With, mod, name, file.Sha256));
                            if (!files.TryGetValue(name, out var have)) files[name] = have = [];
                            if (have.Find(h => h.Mod.Id == mod.Id) is not { Mod: not null } own) have.Add((name, file, mod));
                            else if (own.File.Sha256 != file.Sha256)
                                Block(ProblemKind.Other, $"{mod.Manifest.Name} gives the plugin '{build.PluginId}' two different files as '{name}'.", mod.Id);
                        }
                        if (!givers.TryGetValue(build.With, out var who)) givers[build.With] = who = [];
                        if (!who.Contains(mod)) who.Add(mod);
                        break;
                    }
                    case DllOverrideOp dlls when ctx.Platform == "proton":
                        foreach (var (dll, value) in dlls.Dlls)
                        {
                            if (!overrides.TryGetValue(dll, out var have)) overrides[dll] = (value, [mod.Id]);
                            else if (have.Value == value) have.Owners.Add(mod.Id);
                            else Block(ProblemKind.Conflict, $"{mod.Manifest.Name} and {byId[have.Owners[0]].Manifest.Name} want different Wine settings for {dll}.dll.", mod.Id, have.Owners[0]);
                        }
                        break;
                }
            }
        }

        // ---- what several mods bring differently, where the ranking or an "overrides" says whose is used: the others' is taken out here
        var unsettled = new Dictionary<string, Clash>(StringComparer.Ordinal);
        foreach (var (key, chain) in chains)
        {
            if (chain.Steps.Count < 2) continue;
            if (SettleFile(chain, ranking, plan) is { } clash) unsettled[key] = clash;
            SettleSettings(chain, ranking, plan);
        }
        foreach (var (with, files) in given)
        {
            foreach (var (name, have) in files)
            {
                if (have.All(h => h.File.Sha256 == have[0].File.Sha256)) continue;
                List<(EnabledMod Mod, string Value)> all = [.. have.Select(h => (h.Mod, h.File.Sha256))];
                var contest = new Contest(all, ranking);
                if (contest.Winner < 0)
                {
                    var named = Contest.Named(all, contest.Open.Later, contest.Open.Earlier);
                    BlockFile(new Clash(Contest.Say(named, $"give the plugin '{with[..with.IndexOf('/')]}' the same files, with different contents"), have[contest.Open.Earlier].Mod)
                        { Among = named, Choices = Contest.Choices(all, ranking), Copies = [.. have.Select(h => (h.Mod, h.File))] }, name);
                    continue;
                }
                plan.Wins.AddRange(contest.Wins(Slot.Gift, with, name));
                var losers = contest.Losers.Select(l => have[l].Mod.Id).ToHashSet();
                gifts.RemoveAll(g => g.With == with && losers.Contains(g.Mod.Id) && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                have.RemoveAll(h => losers.Contains(h.Mod.Id));
            }
            // a mod that nothing is left of has no part in what the plugin builds
            givers[with].RemoveAll(m => plan.Wins.Any(w => w.Slot == Slot.Gift && w.Place == with && w.Loser.Id == m.Id) && !gifts.Any(g => g.With == with && g.Mod.Id == m.Id));
        }

        // a file that only "ini" and "lines" steps change and that the game has saved since: as it is now, with the keys that still
        // have the mods' values as they were before the mods, and without the lines that came with them. Null when it isn't such a file, or when it isn't known which keys the mods had set
        Content? WithoutIniKeys(FileEntry known, string path)
        {
            var steps = Beside(chains.GetValueOrDefault(known.Key)?.Steps ?? []);
            if (!known.Config && known.Bytes is null && known.IniKeys is null && !OnlyIni(steps)) return null;
            var keys = known.IniKeys;
            if (known.Config && keys is null && known.Bytes is null) return null;      // nothing says what in it is the mods'
            if (keys is null && known.Bytes is null && steps.Count == 0) return null;      // an older record with its mods off: nothing says which keys were theirs
            // settings files are small. Whatever is bigger than this is no settings file, and is not read to find out
            const long MostForSettings = 16 * 1024 * 1024;
            if ((known.Original?.Size ?? 0) > MostForSettings || known.DeployedSize > MostForSettings) return null;
            try
            {
                if (new FileInfo(path).Length > MostForSettings) return null;
                if (known.Bytes is not null)
                {
                    var unpatched = PatchedBytes.TakeOut(File.ReadAllBytes(path), known.Bytes);
                    return new InMemory(unpatched, Hashing.Sha256(unpatched));
                }
                var before = known.Original is null ? null : GameState.ReadSaved(ctx, known.Original.Sha256);
                if (keys is null)
                {
                    // a record from an older manager: the mods' steps tell, if they are still the ones that made the file
                    if (known.Original is not null && before is null) return null;
                    var made = WithIni(steps, before, known.Shown);      // such a manager knew no "lines" steps
                    if (Hashing.Sha256(made) != known.DeployedSha) return null;
                    keys = IniKeysOf(steps, before, made);
                }
                var without = IniEditor.TakeOut(File.ReadAllBytes(path), keys, before, known.AddedLines);
                if (known.Original is null && !known.Config && IniEditor.IsBlank(without)) return new Absent();      // the mods made it, and nothing else is in it
                return new InMemory(without, Hashing.Sha256(without));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
            {
                return null;      // it can't be read as settings: the rules for any other file decide
            }
        }

        // ---- what plugins build: which of the game's files each will write, from all the files it was given
        // the game's own version of a file, whatever is in its place now: what a plugin builds from
        Content OriginalOf(TargetPath wanted)
        {
            var known = state.Files.GetValueOrDefault(wanted.Key);
            string path;
            try { path = ctx.Resolve(known is not null ? new TargetPath(known.Root, known.Rel) : wanted); }
            catch (GdimmException) { return new Absent(); }
            var now = hashes.Of(path);
            Content AsItIs() => now is null ? new Absent() : new OnDisk(path, now.Value.Sha, now.Value.Size);
            if (known is null) return AsItIs();
            // changed since the last Apply: the same rules as below, file by file
            if (!known.PlayersOwn && now is not null && now.Value.Sha != known.DeployedSha && now.Value.Sha != known.Original?.Sha256)
            {
                if (WithoutIniKeys(known, path) is { } without) return without;
                return AsItIs();
            }
            if (known.Original is null) return new Absent();
            if (now?.Sha == known.Original.Sha256) return AsItIs();
            return GameState.IsSaved(ctx, known.Original.Sha256) ? new InBackup(known.Original.Sha256, known.Original.Size) : new Absent();
        }
        foreach (var (with, files) in given.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var (pluginId, name) = (with[..with.IndexOf('/')], with[(with.IndexOf('/') + 1)..]);
            var who = givers[with];
            var ids = who.Select(m => m.Id).ToArray();
            if (plan.Problems.Any(p => p.Severity == Severity.Blocking && p.ModIds.Intersect(ids).Any())) continue;      // what is wrong with its files is already said
            if (IsOff(who[0], pluginId) is { } off)
            {
                Block(ProblemKind.Missing, off + ".", ids);
                continue;
            }
            if (builders?.Invoke(pluginId, name) is not { } found)
            {
                Block(ProblemKind.Missing, $"{who[0].Manifest.Name} needs the plugin '{pluginId}', which is not added (or is too old to build '{name}'), to put its files into the game", ids);
                continue;
            }
            var pluginName = plugins?.Invoke(pluginId)?.Name ?? $"'{pluginId}'";
            var read = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string>? reads = null;      // what Plan named in Reads, once it has answered: from then on nothing else can be opened
            Stream? OpenOriginal(string gameFile)
            {
                var clean = PathRules.Normalize(gameFile, gameFile);
                if (reads is not null && !reads.Contains(clean))
                    throw new GdimmException($"its Build opens the game's {gameFile}, which its Plan didn't name in Reads, so a game update to that file would go unnoticed. The author has to add it to Reads");
                var content = OriginalOf(new TargetPath("game", clean));
                read[gameFile.Replace('\\', '/')] = ShaOf(content);
                return content switch
                {
                    OnDisk d => File.OpenRead(d.Path),
                    InBackup b => GameState.OpenSaved(ctx, b.Sha) ?? throw Damaged(new TargetPath("game", clean)),
                    InMemory m => new MemoryStream(m.Data, writable: false),
                    _ => null,
                };
            }
            var job = new Gdimm.Plugins.BuildJob(new Gdimm.Plugins.GameFacts(ctx.Game.Name, ctx.GameDir, ctx.Platform, ctx.PrefixDir, ctx.BuildId),
                [.. files.Values.Select(f => f[0]).OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => new Gdimm.Plugins.GivenFile(f.Name, f.File.Size, f.File.Sha256, () => f.Mod.Package.OpenApart(f.File.Path)))],
                OpenOriginal);
            List<string> writes;
            try
            {
                var planned = found.Builder.Plan(name, job);
                if (planned?.Writes is null || planned.Reads is null) throw new GdimmException("its Plan didn't say which files it writes and which it reads");
                foreach (var file in planned.Reads) if (!read.ContainsKey(file)) OpenOriginal(file)?.Dispose();
                if (planned.Writes.Count == 0) throw new GdimmException("its Plan names no file in Writes, so these mods' files would go nowhere");
                writes = [.. planned.Writes.Select(file => PathRules.Normalize(file, file))];
                if (writes.Contains("")) throw new GdimmException("its Plan names an empty path in Writes");
                if (writes.GroupBy(w => w, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new GdimmException($"its Plan names {twice.Key} twice in Writes");
                reads = new(planned.Reads.Select(file => PathRules.Normalize(file, file)), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                // what the plugin says is for the player: a game it can't work on as it is, another tool's mods in the way
                Block(ProblemKind.Other, e is GdimmException ? BuildOutput.Mistake(pluginName, e.Message) : $"The plugin {pluginName} can't put these mods' files into the game: {e.Message}", ids);
                continue;
            }
            var recipe = Hashing.Sha256Text(string.Join('\n',
                [with, found.Build, .. job.Files.Select(f => f.Name + "\t" + f.Sha256), "from", .. read.Select(r => r.Key.ToLowerInvariant() + "\t" + r.Value), "to", .. writes.Select(w => w.ToLowerInvariant())]));
            var group = new BuildGroup { PluginId = pluginId, PluginName = pluginName, Name = name, Builder = found.Builder, Job = job, Mods = who, Writes = writes, Recipe = recipe };
            foreach (var file in writes) ChainOf(new TargetPath("game", file)).Steps.Add(new Built(who[0], group, file));
        }

        // a file that a game update brought: what was there before is the game's old version, which nobody needs. An update only
        // writes Steam's own files, so one that isn't on Steam's list was written by the game before the update came, and what was
        // under the mod there can be the player's. Without the list nobody knows whose it is, and then it is kept
        SteamFiles? steams = null;
        var looked = false;
        bool BroughtByUpdate(FileEntry file, string path) => file.Root == "game" && Gdimm.Core.Holds.Updated(ctx, knownBuild) && Gdimm.Core.Holds.ByUpdate(ctx, path) && IsSteams(file);
        bool IsSteams(FileEntry file)
        {
            if (!looked && ctx.Game.SteamAppId is { } appId)
            {
                looked = true;
                try { steams = SteamFiles.Of(appId, ctx.GameDir); }
                catch (Exception e) when (e is GdimmException or IOException or UnauthorizedAccessException) { }
            }
            return steams?.Files.ContainsKey(file.Rel) == true;
        }
        // the same for showing it only: the list is long, and isn't read for every look at a game
        bool KnownAsSteams(FileEntry file)
        {
            if (file.Root != "game" || ctx.Game.SteamAppId is null || string.IsNullOrEmpty(ctx.BuildId)) return false;
            var which = ctx.GameDir + "\n" + ctx.BuildId;
            if (_lastList is { } last && last.Which == which) return last.Files.Files.ContainsKey(file.Rel);
            var its = IsSteams(file);
            if (steams is not null) _lastList = new(which, steams);
            return its;
        }

        // ---- files under a mod's number that were changed outside: as long as the mod is on, they are the player's to have, under whatever number
        var numbered = new Dictionary<string, (FileEntry Entry, OnDisk File, EnabledMod Mod)>(StringComparer.Ordinal);      // by the key they have after this
        foreach (var file in state.Files.Values.Where(f => f is { Numbered: true, Config: false, Original: null, DeployedSha.Length: > 0 }))
        {
            string path;
            (string Sha, long Size)? now;
            try { now = hashes.Of(path = ctx.Resolve(new TargetPath(file.Root, file.Rel))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException) { continue; }      // below it is said
            if (now is not { } its || its.Sha == file.DeployedSha || BroughtByUpdate(file, path)) continue;
            IEnumerable<PayloadFile> BroughtTo(string key, string modId) => chains.GetValueOrDefault(key)?.Steps.OfType<Put>().Where(p => p.Numbered && p.Mod.Id == modId).Select(p => p.File) ?? [];
            // what the mods bring there now isn't the player's, whoever put it there
            if (chains.GetValueOrDefault(file.Key)?.Steps.OfType<Put>().Any(p => p.File.Sha256 == its.Sha) == true) continue;
            foreach (var mod in file.Owners.Select(byId.GetValueOrDefault).OfType<EnabledMod>())
                if (LoadOrder.KeysNow(mod, file.Key).FirstOrDefault(k => BroughtTo(k, mod.Id).Any()) is { } key && numbered.TryAdd(key, (file, new OnDisk(path, its.Sha, its.Size), mod))) break;
        }
        var goesAlong = numbered.Where(n => n.Key != n.Value.Entry.Key).Select(n => n.Value.Entry.Key).ToHashSet(StringComparer.Ordinal);

        // ---- file by file: what is there, what should be there, what to do about it
        // a file that is made from another one comes after it: it needs to know what became of that one
        var finals = new Dictionary<string, (Content Content, string OriginalSha)>(StringComparer.Ordinal);
        var ownerOf = new Dictionary<string, EnabledMod?>(StringComparer.Ordinal);      // whose each of those is; null: nobody's but the player's or the game's
        var failedKeys = new HashSet<string>(StringComparer.Ordinal);
        var newFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        var circular = new HashSet<string>(StringComparer.Ordinal);
        int Depth(string key)      // how many files come before it, each made from the one before
        {
            if (depths.TryGetValue(key, out var known))
            {
                if (known < 0) circular.Add(key);
                return known;
            }
            if (!chains.TryGetValue(key, out var c)) return 0;
            depths[key] = -1;
            return depths[key] = c.Steps.OfType<Derived>().Select(d => Depth(d.Op.From.Key) + 1).DefaultIfEmpty(0).Max();
        }
        foreach (var key in chains.Keys.Union(state.Files.Keys).OrderBy(Depth).ThenBy(k => k, StringComparer.Ordinal).ToList())
        {
            var chain = chains.GetValueOrDefault(key);
            if (chain is not null && chain.Steps.OfType<Derived>().Any(d => failedKeys.Contains(d.Op.From.Key)))
            {
                failedKeys.Add(key);      // what it is made from can't be made: that is already said
                continue;
            }
            var entry = state.Files.GetValueOrDefault(key);
            var involved = chain?.Steps.Select(s => s.Mod.Id).Distinct().ToArray() ?? [];
            // an existing record keeps its spelling of the path; a new file takes the mod's
            var target = entry is not null ? new TargetPath(entry.Root, entry.Rel) : chain!.Target;
            if (circular.Contains(key))
            {
                BlockFile(new FileTrouble(ProblemKind.Other, $"{string.Join(" and ", chain!.Steps.Select(s => s.Mod.Manifest.Name).Distinct())}: these files are to be made from a file that is itself made from them"), target.ToString(), involved);
                failedKeys.Add(key);
                continue;
            }
            string abs;
            try
            {
                abs = ctx.Resolve(target, newFolders);
            }
            catch (GdimmException e)
            {
                if (chain is not null && plan.Problems.All(p => p.Message != e.Message)) Block(ProblemKind.NotReady, e.Message, involved);
                failedKeys.Add(key);
                continue;
            }
            // taking a file away again that an older manager let a mod put there is fine: then there is no chain
            if (chain is not null && plan.OffLimits.Why(abs) is { } offLimits)
            {
                BlockFile(new FileTrouble(ProblemKind.Other, $"{string.Join(" and ", chain.Steps.Select(s => s.Mod.Manifest.Name).Distinct())} wants to change files in a place that is off limits to mods: {offLimits}"), Where(target, abs, ctx), involved);
                failedKeys.Add(key);
                continue;
            }
            (string Sha, long Size)? disk;
            try
            {
                disk = hashes.Of(abs);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                BlockFile(Unreadable(), target.ToString(), involved.Length > 0 ? involved : [.. entry!.Owners]);
                failedKeys.Add(key);
                continue;
            }
            var diskSha = disk?.Sha ?? "";
            var recorded = entry;
            // the player's own file was there before a mod's "config" copy: that copy has no part in it, whatever a record from 0.9.0 or before says
            if (entry is { Config: true, Original: not null }) entry = entry with { Config = false, Customized = false };
            var configs = chain?.Steps.OfType<Put>().Where(p => p.Mode == CopyMode.Config).ToList() ?? [];
            string? savedNote = null;
            var aside = false;             // a mod's file under its number that was changed: it makes room, and isn't thrown away
            InMemory? settled = null;      // the original, when it was worked out from a file the game has saved
            var arranged = entry is { Arranged: true } && diskSha == entry.DeployedSha;      // the mods' lines stay where the game or the player has put them

            // has something else changed the file since the last Apply?
            if (entry is not null && !entry.Config && diskSha != entry.DeployedSha)
            {
                if (entry.Original is { } known && diskSha == known.Sha256)
                    plan.Notes.Add($"{entry.Shown} is the game's own file again (Steam's \"Verify integrity\" does that).");
                else if (entry.Original is null && disk is null)
                    plan.Notes.Add($"{entry.Shown} is gone. Something outside GDIMM deleted it; antivirus programs do that to mod files.");
                else if (disk is null && GameState.IsSaved(ctx, entry.Original!.Sha256))
                    plan.Notes.Add($"{entry.Shown} is gone. Something outside GDIMM deleted it. What was there before the mods is saved all the same, {(chain is null ? "and Apply puts it back" : "and comes back when the mods go; until then Apply puts the mods' file there again")}.");
                else if (disk is not null && WithoutIniKeys(entry, abs) is { } without)
                {
                    plan.Notes.Add(savedNote = $"{entry.Shown} was changed outside GDIMM (games save their settings like that). Those changes are kept; a value or line that a mod sets is the mod's for as long as the mod is on.");
                    arranged = (entry.IniKeys is not null || entry.AddedLines is { Count: > 0 }) && (entry.Arranged || IniEditor.Moved(File.ReadAllBytes(abs), entry.IniKeys ?? [], entry.AddedLines ?? []));
                    settled = without as InMemory;
                    entry = entry with { Original = settled is null ? null : new OriginalInfo(settled.Sha, settled.Data.Length) };
                }
                // the player's change stays with the mod it was made to: here, or under the mod's next number
                else if (goesAlong.Contains(key) || numbered.TryGetValue(key, out var stays) && stays.Entry == entry) { }
                // nobody but the manager gives a file such a name, and the next number would leave it there for the game to load
                else if (entry.Original is null && (entry.Numbered || entry.Owners.Any(o => byId.GetValueOrDefault(o) is { } its && LoadOrder.HadNumber(its, key))) && !BroughtByUpdate(entry, abs)) aside = true;
                else
                {
                    var before = entry.Original is { } saved && GameState.IsSaved(ctx, saved.Sha256);
                    var brought = BroughtByUpdate(entry, abs);
                    var old = before && brought;
                    if (before && !old) plan.Dropped.Add(entry);
                    plan.Notes.Add($"{entry.Shown} was changed outside GDIMM (a game update?). The file as it is now counts as the game's own from here on.{(old ? " Its previous version was the game's own before the update and is not kept." : before ? $" What was there before the mods isn't thrown away: Apply moves it to {setAside}" : "")}");
                    entry = entry with { Original = disk is null ? null : new OriginalInfo(disk.Value.Sha, disk.Value.Size), WrittenOver = disk is not null && !brought };
                }
            }
            // a file for the player to edit that a mod did put there, and that was changed since: as it is without what other steps did to it
            Content? theirs = null;
            if (entry is { Config: true } && disk is not null && (entry.Customized || diskSha != entry.DeployedSha))
            {
                entry = entry with { Customized = true };
                theirs = WithoutIniKeys(entry, abs);
                if (theirs is null || ShaOf(theirs) == diskSha) theirs = new OnDisk(abs, diskSha, disk.Value.Size);
                if (chain is not null && configs.Count == 0)
                {
                    // the mod that brought it is gone or brings it in another way now, and others work on it: it is the player's own from here on
                    plan.Notes.Add($"{entry.Shown} was changed after a mod had put it there. It is kept as it is, and counts as your own from here on.");
                    arranged = entry.IniKeys is not null && IniEditor.Moved(File.ReadAllBytes(abs), entry.IniKeys, entry.AddedLines ?? []);
                    settled = theirs as InMemory;
                    entry = entry with { Config = false, Customized = false, WrittenOver = true, Original = new OriginalInfo(ShaOf(theirs), SizeOf(theirs)) };
                    theirs = null;
                }
            }

            // why this can't be written here, or (for nothing) why what is here can't be taken away
            string? WhyNotBack(Content back)
            {
                if (back is Absent && diskSha == recorded!.DeployedSha) return null;
                if (plan.OffLimits.Why(abs) is { } why) return why;
                try { return Outside(target, abs, back, state, ctx) && ProgramIn(target, back, ctx) is { } program ? $"it is {program}, and GDIMM puts none outside the game's folder" : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "it can't be read"; }
            }

            void PutAside()
            {
                if (!aside) return;
                plan.Aside.Add((abs, recorded! with { Original = new OriginalInfo(diskSha, disk!.Value.Size) }));
                plan.Notes.Add(NumberedAside(recorded, setAside));
            }

            Content original;
            if (entry is null) original = disk is null ? new Absent() : new OnDisk(abs, disk.Value.Sha, disk.Value.Size);
            else if (entry.Original is null) original = new Absent();
            else if (diskSha == entry.Original.Sha256) original = new OnDisk(abs, entry.Original.Sha256, entry.Original.Size);
            else if (settled is not null) original = settled;
            else
            {
                original = new InBackup(entry.Original.Sha256, entry.Original.Size);
                if (!GameState.IsSaved(ctx, entry.Original.Sha256))
                {
                    BlockFile(new FileTrouble(ProblemKind.NotReady, "The originals that GDIMM saved of these files are gone from the game's .gdimm folder (let Steam verify the game's files, then Apply again)"), entry.Shown, [.. entry.Owners]);
                    failedKeys.Add(key);
                    continue;
                }
            }
            var originalInfo = original switch
            {
                OnDisk d => new OriginalInfo(d.Sha, d.Size),
                InBackup b => new OriginalInfo(b.Sha, b.Size),
                InMemory m => new OriginalInfo(m.Sha, m.Data.Length),
                _ => null,
            };

            // ---- what the mods make of it
            var start = original;
            var steps = chain?.Steps ?? [];
            // a file for the player to edit that was there first stays: a mod's "config" copy, and what the same mod did before it, has no
            // part in it, now and at every later plan. (Mods that can't be on together can't here either: that mustn't depend on what a player has)
            if (configs.Count > 0 && original is not Absent && !unsettled.ContainsKey(key) && steps.All(s => s is not Rem || configs.All(c => c.Mod.Id == s.Mod.Id)))
            {
                steps = [.. steps.Where((s, at) => steps.FindLastIndex(p => p is Put { Mode: CopyMode.Config } && p.Mod.Id == s.Mod.Id) is var last && at > last)];
                if (!steps.Any(s => s is Put)) plan.OwnStays.Add(key);      // for what is said about the priority: no mod's copy is used here
                if (configs[^1].File.Sha256 != originalInfo!.Sha256 && !steps.Any(s => s is Put))
                    plan.Notes.Add($"{target} was there already and is for the player to edit, so it was left as it is. {configs[^1].Mod.Manifest.Name}'s own version of it is not in the game.");
            }
            var beside = Beside(steps);
            // the file as it is now: what is still wanted stays in its place; the rest goes, and what is new is put in below
            InMemory InPlace(Content without)
            {
                var values = beside.Select(s => ((Xform)s).Op).OfType<IniOp>().SelectMany(o => o.Set).ToList();
                var lines = beside.SelectMany(s => ((Xform)s).Op is LinesOp o ? Rendered(o, s.Mod) : []).ToList();
                var now = IniEditor.TakeOut(File.ReadAllBytes(abs),
                    [.. (recorded!.IniKeys ?? []).Where(k => !values.Any(v => IniEditor.SameKey(k, v.Section, v.Key)))],
                    without is Absent ? null : Materialize(without, ctx),
                    [.. (recorded.AddedLines ?? []).Where(k => !lines.Any(l => IniEditor.SameLine(k, l.Section, l.Line)))]);
                return new InMemory(now, Hashing.Sha256(now));
            }
            arranged &= steps.Count > 0 && OnlyIni(steps);
            if (arranged) start = InPlace(original);
            var edited = theirs is not null && beside.Count > 0 && OnlyIni(beside) && recorded!.IniKeys is not null;
            // what a "config" copy comes to: the file as the player has it, else the mod's own
            var startOfTheirs = edited ? InPlace(theirs!) : theirs;
            var written = arranged || edited ? recorded!.IniKeys : null;
            // the steps in the order of the mods; when that is refused, by kind: a mod may put the file that one before it changes
            var byKind = ByKind(steps, deltasLast: false);
            var orders = new Queue<List<Contribution>>();
            foreach (var other in new[] { byKind, ByKind(steps, deltasLast: true) })
                if (!other.SequenceEqual(steps) && !orders.Any(o => o.SequenceEqual(other))) orders.Enqueue(other);
            Action? refusal = null;      // what is said when no order works: what is wrong with the one by kind
            var refusedByClash = false;
            Action? clashAtFirst = null; // unless the mods' own order showed two mods that can't be on together: that is the reason then
            var notesBefore = plan.Notes.Count;
            var leftOutBefore = plan.LeftOut.Count;
            var winsBefore = plan.Wins.Count;
        again:;
            var current = start;
            var owners = new List<string>();
            var config = false;
            var patched = false;
            string? putSha = null;
            EnabledMod? putBy = null;
            (FileEntry Entry, OnDisk File, EnabledMod Mod)? changed = null;      // a numbered file as the player has it
            InPackage? instead = null;
            Content? configBase = null;
            var ownStays = false;      // the player's own file is there instead of the one that putBy brings
            EnabledMod? removedBy = null;
            var replaced = false;      // a step for the whole file was there: it isn't the game's own any more
            var iniValues = new Dictionary<string, List<(EnabledMod Mod, string Value, string Shown)>>(StringComparer.OrdinalIgnoreCase);
            var changedBy = new List<EnabledMod>();
            var failed = false;
            string? derivedWith = null;
            var pending = new List<(EnabledMod Mod, ArchiveOp Op)>();
            var stages = new List<byte[]>();      // the file before each patch: what shows that a later one is done already
            var toAdd = new List<(EnabledMod Mod, LinesOp Op)>();      // every mod's lines go in together, after everything else
            void Refuse(Action say, bool clash = false)
            {
                failed = true;
                if (refusal is null && clash) clashAtFirst = say;
                if (refusal is null || steps.SequenceEqual(byKind)) (refusal, refusedByClash) = (say, clash);
            }
            for (var s = 0; s <= steps.Count; s++)
            {
                var step = s < steps.Count ? steps[s] : null;
                var mod = step?.Mod ?? (pending.Count > 0 ? pending[^1].Mod : toAdd.Count > 0 ? toAdd[0].Mod : null)!;
                try
                {
                    // a file that a plugin builds is the plugin's alone: it doesn't exist yet while this is worked out
                    if (step is not null && (current is Made || step is Built && (putBy is not null || changedBy.Count > 0 || pending.Count > 0)))
                    {
                        var other = step is Built ? putBy ?? (changedBy.Count > 0 ? changedBy[^1] : pending[^1].Mod) : (current as Made)!.Group.Mods[0];
                        var plugin = step is Built b ? b.Group.PluginId : (current as Made)!.Group.PluginId;
                        throw new Clash($"{(step is Built ? other : mod).Manifest.Name} changes files that the plugin '{plugin}' builds for {(step is Built ? mod : other).Manifest.Name}", other);
                    }
                    if (pending.Count > 0 && step is not Xform { Op: ArchiveOp })
                    {
                        // every mod's entries for this archive are in: it is put together once
                        var built = BuildArchive(current is Absent ? null : Materialize(current, ctx), pending, target, plan, ranking);
                        current = new InMemory(built, Hashing.Sha256(built));
                        patched = true;
                        changedBy.AddRange(pending.Select(p => p.Mod));
                        pending.Clear();
                    }
                    if (step is null)
                    {
                        CheckIni(iniValues, target, ranking, plan);
                        if (toAdd.Count == 0) break;
                        if (current is Made built) throw new Clash($"{mod.Manifest.Name} changes files that the plugin '{built.Group.PluginId}' builds for {built.Group.Mods[0].Manifest.Name}", built.Group.Mods[0]);
                        if (current is Absent && removedBy is not null && toAdd.FirstOrDefault(l => l.Mod.Id != removedBy.Id).Mod is { } loser)
                            throw new Clash($"{removedBy.Manifest.Name} removes files that {loser.Manifest.Name} changes", removedBy, loser);
                        // one mod that makes the file is enough: for the others it is there then
                        if (current is Absent && toAdd.All(l => !l.Op.Create)) throw new FileTrouble(ProblemKind.GameFiles, $"{mod.Manifest.Name} changes files that the game doesn't have");
                        var text = current is Absent ? [] : Materialize(current, ctx);
                        foreach (var (by, add) in LinesOf(toAdd, order))
                        {
                            mod = by;      // for what is said when it fails
                            text = IniEditor.AddLines(text, add);
                        }
                        current = new InMemory(text, Hashing.Sha256(text));
                        patched = true;
                        break;
                    }
                    switch (step)
                    {
                        case Put put:
                            if (originalInfo?.Sha256 != put.File.Sha256) CheckOriginal(put.Expect, originalInfo, mod);      // already the mod's own file: nothing is replaced
                            if (removedBy is not null && removedBy.Id != mod.Id)
                                throw new Clash($"{removedBy.Manifest.Name} removes files that {mod.Manifest.Name} installs", removedBy);
                            if (putBy is not null && putBy.Id != mod.Id)
                            {
                                if (put.File.Sha256 == putSha && changedBy.Count == 0)
                                {
                                    if (!owners.Contains(mod.Id)) owners.Add(mod.Id);      // the same file from two mods: shared
                                    continue;
                                }
                                throw unsettled.GetValueOrDefault(key) ?? new Clash($"{mod.Manifest.Name} and {putBy.Manifest.Name} both install the same files, with different contents", putBy);
                            }
                            if (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } patcher)
                                throw new Clash($"{mod.Manifest.Name} replaces files that {patcher.Manifest.Name} changes", patcher);
                            if (put.Mode == CopyMode.New && entry is null && disk is not null)
                                throw new FileTrouble(ProblemKind.UnexpectedFiles, $"{mod.Manifest.Name} wants to put its own files here");
                            config |= put.Mode == CopyMode.Config;
                            // a file the player may edit: theirs wins over the mod's, once it differs from what was installed
                            var ownFile = new InPackage(mod.Package, put.File);
                            current = put.Mode == CopyMode.Config && startOfTheirs is not null ? startOfTheirs : ownFile;
                            configBase = put.Mode == CopyMode.Config ? theirs ?? ownFile : null;
                            (changed, instead) = (null, null);
                            if (put.Numbered && numbered.TryGetValue(key, out var players) && players.Mod.Id == mod.Id && players.File.Sha != put.File.Sha256)
                            {
                                (changed, instead) = (players, ownFile);
                                current = players.File;
                            }
                            putSha = put.File.Sha256;
                            putBy = mod;
                            ownStays = current is OnDisk && ShaOf(current) != putSha;
                            removedBy = null;
                            replaced = true;
                            iniValues.Clear();
                            break;
                        case Rem removal:
                            CheckOriginal(removal.Expect, originalInfo, mod);
                            if (putBy is not null && putBy.Id != mod.Id)
                                throw new Clash($"{mod.Manifest.Name} removes files that {putBy.Manifest.Name} installs", putBy);
                            if (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } user)
                                throw new Clash($"{mod.Manifest.Name} removes files that {user.Manifest.Name} changes", user);
                            current = new Absent();
                            (putBy, putSha) = (null, null);
                            removedBy = mod;
                            replaced = true;
                            iniValues.Clear();
                            break;
                        case Xform { Op: LinesOp lines }:
                            toAdd.Add((mod, lines));
                            break;
                        case Xform { Op: ArchiveOp archive }:
                            if (current is Absent && !archive.Create && pending.Count == 0)
                                throw removedBy is not null && removedBy.Id != mod.Id ? new Clash($"{removedBy.Manifest.Name} removes files that {mod.Manifest.Name} changes", removedBy) : new FileTrouble(ProblemKind.GameFiles, $"{mod.Manifest.Name} changes files that the game doesn't have");
                            if (archive.Expect.Count > 0 && !replaced && originalInfo is not null && !archive.Expect.Contains(originalInfo.Sha256))
                                throw WrongVersion(mod);
                            pending.Add((mod, archive));
                            break;
                        case Built built:
                        {
                            // this file's own number: what all of it is built from, and which of the files it is
                            var recipe = Hashing.Sha256Text(built.Group.Recipe + "\n" + built.Output.ToLowerInvariant())[..32];
                            var asBefore = recorded is not null && recorded.Recipe == recipe;
                            current = new Made(built.Group, built.Output, recipe, asBefore ? recorded!.DeployedSha : null, asBefore ? recorded!.DeployedSize : 0);
                            patched = true;
                            changedBy.AddRange(built.Group.Mods);
                            foreach (var giver in built.Group.Mods) if (!owners.Contains(giver.Id)) owners.Add(giver.Id);
                            break;
                        }
                        case Derived derived:
                        {
                            // the file it is made from: as the mods leave it, or as the game has it when no mod touches it
                            if (!finals.TryGetValue(derived.Op.From.Key, out var from) || ShaOf(from.Content) == from.OriginalSha) break;      // that one is the game's own: so is this
                            if (from.Content is Absent) throw new GdimmException($"{mod.Manifest.Name}: {derived.Op.From} is taken away, so {target} can't be made from it.");
                            if (derivedWith == derived.Op.With) break;      // the same from another mod: once is enough
                            if (derivedWith is not null) throw new Clash($"{mod.Manifest.Name} and {changedBy[^1].Manifest.Name} make the same files in different ways", changedBy[^1]);
                            if (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } before)
                                throw new Clash($"{mod.Manifest.Name} makes files anew that {before.Manifest.Name} changes", before);
                            if (IsOff(mod, derived.Op.PluginId) is { } off) throw new FileTrouble(ProblemKind.Missing, off);
                            var maker = makers?.Invoke(derived.Op.PluginId, derived.Op.MakerName)
                                ?? throw new FileTrouble(ProblemKind.Missing, $"{mod.Manifest.Name} needs the plugin '{derived.Op.PluginId}', which is not added (or is too old to make '{derived.Op.MakerName}'), to make files");
                            var makerName = plugins?.Invoke(derived.Op.PluginId)?.Name ?? $"'{derived.Op.PluginId}'";
                            byte[] made;
                            try
                            {
                                // the plugin gets arrays of its own, and what it gives back is copied: it may write into them
                                made = maker(original is Absent ? null : [.. Materialize(original, ctx)], [.. Materialize(from.Content, ctx)])?.ToArray()
                                    ?? throw new GdimmException($"{mod.Manifest.Name}: the plugin {makerName} was asked to make {target} and gave nothing back. That is a mistake in the plugin.");
                            }
                            catch (Exception e) when (e is not GdimmException)
                            {
                                throw new GdimmException($"{mod.Manifest.Name}: the plugin {makerName} couldn't make {target}: {e.Message}");
                            }
                            current = new InMemory(made, Hashing.Sha256(made));
                            patched = true;
                            changedBy.Add(mod);
                            derivedWith = derived.Op.With;
                            replaced = true;
                            iniValues.Clear();
                            break;
                        }
                        case Xform transform:
                            if (current is Absent && transform.Op is IniOp && (removedBy is null || removedBy.Id == mod.Id)) current = new InMemory([], Hashing.Sha256([]));      // settings for a file that isn't there yet: it is made
                            if (current is Absent)
                                throw removedBy is not null && removedBy.Id != mod.Id ? new Clash($"{removedBy.Manifest.Name} removes files that {mod.Manifest.Name} changes", removedBy) : new FileTrouble(ProblemKind.GameFiles, $"{mod.Manifest.Name} changes files that the game doesn't have");
                            if (transform.Op is PatchOp { Expect.Count: > 0 } expecting && !replaced && originalInfo is not null &&
                                !expecting.Expect.Contains(originalInfo.Sha256))
                                throw WrongVersion(mod);
                            var input = Materialize(current, ctx);
                            byte[] output;
                            try
                            {
                                if (transform.Op is PatchOp or DeltaOp) stages.Add(input);
                                output = Transform(transform, input, target.ToString(), written, stages);
                            }
                            catch (GdimmException e) when (transform.Op is PatchOp && e.Message.EndsWith(BytePatcher.NotTheVersion, StringComparison.Ordinal))
                            {
                                // the file isn't what the patch knows: whose doing that is, is found by taking the other mods' steps one by one
                                string Because(string what) => e.Message[..^BytePatcher.NotTheVersion.Length] + what;
                                var whole = steps.FindLastIndex(s, s + 1, x => x is Put or Derived or Xform { Op: DeltaOp });
                                var file = Materialize(whole >= 0 && steps[whole] is Put by ? by.Mode == CopyMode.Config && startOfTheirs is not null ? startOfTheirs : new InPackage(by.Mod.Package, by.File) : start, ctx);
                                bool Fits(byte[] data)
                                {
                                    try { Transform(transform, data, "", null, stages); return true; }
                                    catch (GdimmException) { return false; }
                                }
                                if (whole >= 0 && steps[whole] is not Put)
                                {
                                    if (steps[whole].Mod.Id == mod.Id) throw;
                                    throw new Clash($"{mod.Manifest.Name} and {steps[whole].Mod.Manifest.Name} can't both change the same files", steps[whole].Mod, at: Because($"{steps[whole].Mod.Manifest.Name} has changed the file"));
                                }
                                if (!Fits(file))
                                {
                                    if (putBy is null || putBy.Id == mod.Id) throw;
                                    throw new GdimmException(Because($"this is the file that {putBy.Manifest.Name} puts there, and not the one the mod was made for"));
                                }
                                foreach (var earlier in steps.Take(s).Skip(whole + 1).OfType<Xform>().Where(x => x.Op is PatchOp or IniOp))
                                {
                                    file = Transform(earlier, file, target.ToString());
                                    if (earlier.Mod.Id != mod.Id && !Fits(file))
                                        throw new Clash($"{mod.Manifest.Name} and {earlier.Mod.Manifest.Name} can't both change the same files", earlier.Mod, at: Because($"{earlier.Mod.Manifest.Name} has changed the same bytes"));
                                }
                                throw;
                            }
                            catch (GdimmException e) when (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } earlier)
                            {
                                throw new Clash($"{mod.Manifest.Name} and {earlier.Manifest.Name} can't both change the same files", earlier, at: e is FileTrouble ? null : e.Message);
                            }
                            current = new InMemory(output, Hashing.Sha256(output));
                            patched = true;
                            changedBy.Add(mod);
                            replaced |= transform.Op is DeltaOp;
                            foreach (var (section, name, value) in (transform.Op as IniOp)?.Set ?? [])
                            {
                                var place = section.Trim() + "\n" + name.Trim();
                                if (!iniValues.TryGetValue(place, out var set)) iniValues[place] = set = [];
                                set.RemoveAll(v => v.Mod.Id == mod.Id);      // of one mod's own values the last one counts
                                set.Add((mod, Render(value, mod), section.Trim().Length == 0 ? name.Trim() : $"[{section.Trim()}] {name.Trim()}"));
                            }
                            break;
                    }
                    if (!owners.Contains(mod.Id)) owners.Add(mod.Id);
                }
                catch (Clash clash)
                {
                    Refuse(() => BlockFile(clash, clash.At ?? target.ToString(), (clash.Mod ?? mod).Id, clash.Other.Id), clash: true);
                    break;
                }
                catch (FileTrouble trouble)
                {
                    Refuse(() => BlockFile(trouble, target.ToString(), mod.Id));
                    break;
                }
                catch (GdimmException e)
                {
                    Refuse(() => Block(ProblemKind.GameFiles, e.Message.StartsWith(mod.Manifest.Name, StringComparison.Ordinal) ? e.Message : $"{mod.Manifest.Name}: {e.Message}", mod.Id));
                    break;
                }
                catch (OutOfMemoryException)
                {
                    // read, but its text or the changed file doesn't fit any more
                    var size = SizeOf(current);
                    Refuse(() => BlockFile(TooBig(size), target.ToString(), mod.Id));
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // the game's files are read in Materialize, which says it better: this is the mod's own package
                    Refuse(() => Block(ProblemKind.NotReady, $"{mod.Manifest.Name}: a file couldn't be read. {e.Message}", mod.Id));
                    break;
                }
            }
            if (failed)
            {
                plan.Notes.RemoveRange(notesBefore, plan.Notes.Count - notesBefore);
                plan.LeftOut.RemoveRange(leftOutBefore, plan.LeftOut.Count - leftOutBefore);
                plan.Wins.RemoveRange(winsBefore, plan.Wins.Count - winsBefore);
                if (orders.TryDequeue(out var next))
                {
                    steps = next;
                    goto again;
                }
                // "these two can't be on together" says more than what went wrong with another order of the same two
                (clashAtFirst is not null && !refusedByClash ? clashAtFirst : refusal!)();
                failedKeys.Add(key);
                continue;
            }
            finals[key] = (current, originalInfo?.Sha256 ?? "");
            if (Outside(target, abs, current, state, ctx) && ShaOf(current) != (originalInfo?.Sha256 ?? "") && ProgramIn(target, current, ctx) is { } program)
            {
                BlockFile(new FileTrouble(ProblemKind.Other, $"{string.Join(" and ", chain!.Steps.Select(s => s.Mod.Manifest.Name).Distinct())} wants to put a program outside the game's folder ({program}), where something else than the game could run it. Mods can't do that.{BehindLink(target).TrimEnd('.')}"), target.ToString(), involved);
                failedKeys.Add(key);
                continue;
            }
            ownerOf[key] = owners.Count > 0 ? byId[owners[0]] : null;
            if (ownStays && putBy is not null) plan.OwnStays.Add(key);
            // a file for the player to edit that was there before the mod ever was: the mod's own isn't in the game, and nothing else shows that
            if (entry is null && config && current is OnDisk && putBy is not null && ShaOf(current) != putSha)
                plan.Notes.Add($"{target} was there already and is for the player to edit, so it was left as it is. {putBy.Manifest.Name}'s own version of it is not in the game.");

            var wantedSha = ShaOf(current);
            var wantsOriginal = chain is null || wantedSha == (originalInfo?.Sha256 ?? "");
            if (wantsOriginal)
            {
                if (recorded is null) continue;      // the mod's file is what the game has anyway: nothing to do, nothing to remember
                // what is put back obeys the same rules as what a mod puts there: a record can be somebody else's, or from before these rules
                if (!(theirs is OnDisk && chain is null) && diskSha != (originalInfo?.Sha256 ?? "") && WhyNotBack(theirs is not null && chain is null ? theirs : original) is { } whyNot)
                {
                    var saved = recorded.Original is { } before && GameState.IsSaved(ctx, before.Sha256) && !plan.Dropped.Contains(recorded);
                    if (saved) plan.Dropped.Add(recorded);
                    plan.NotBack.Add(key);
                    var kept = saved ? $" What was there before the mods isn't thrown away: Apply moves it to {setAside}" : "";
                    // a mod's file goes all the same, as long as it is still the one that was put there
                    if (disk is not null && diskSha == recorded.DeployedSha && theirs is null)
                    {
                        plan.Actions.Add(new FileAction(key, abs, target, new Absent(), null, null));
                        plan.Changes.Add(new Change(ChangeKind.Delete, recorded.Shown, "what was there before isn't put back"));
                        plan.Notes.Add($"{Where(target, abs, ctx)} is taken out, and what was there before isn't put back: {whyNot}.{kept}");
                        continue;
                    }
                    plan.EntryUpdates[key] = null;
                    if (disk is null) plan.Notes.Add($"What was {Where(target, abs, ctx)} before the mods isn't put back: {whyNot}.{kept}");
                    else
                    {
                        plan.Stays.Add((target, null, whyNot));
                        plan.Changes.Add(new Change(ChangeKind.Keep, recorded.Shown, "GDIMM changes nothing there"));
                        plan.Notes.Add($"{Where(target, abs, ctx)} isn't as GDIMM put it there, and stays as it is: {whyNot}.{kept}");
                    }
                    continue;
                }
                if (theirs is not null && chain is null)
                {
                    plan.Stays.Add((target, null, null));
                    if (theirs is OnDisk) plan.EntryUpdates[key] = null;
                    else plan.Actions.Add(new FileAction(key, abs, target, theirs, null, null));
                    plan.Changes.Add(new Change(ChangeKind.Keep, recorded.Shown, theirs is OnDisk ? "you changed this file, so it stays" : "you changed this file, so it stays, without what other mods set in it"));
                    continue;
                }
                // its mod is still on, and brings the file under another number now
                var renumbered = chain is null ? recorded.Owners.Select(byId.GetValueOrDefault).FirstOrDefault(m => m is not null && LoadOrder.HadNumber(m, key)) : null;
                if (renumbered is not null && entry!.WrittenOver && original is not Absent)
                    plan.Notes.Add($"{recorded.Shown} isn't as GDIMM put it there, so it stays. {renumbered.Manifest.Name} has another number in the order now, and its own file goes in beside it. The game may load both: delete the old one if you don't need it.");
                // what is there then was written over a mod's file: nobody knows how much of the mod is in it
                if (entry!.WrittenOver && original is not Absent) plan.Stays.Add((target, recorded.Original is null && recorded.DeployedSha.Length > 0 ? null : ShaOf(original), null));
                if (diskSha == (originalInfo?.Sha256 ?? "")) plan.EntryUpdates[key] = null;
                else
                {
                    PutAside();
                    plan.Actions.Add(new FileAction(key, abs, target, original, null, null));
                    plan.Changes.Add(original is Absent
                        ? new Change(ChangeKind.Delete, recorded.Shown, renumbered is null ? "" : $"{renumbered.Manifest.Name} has another number in the order now")
                        : new Change(ChangeKind.Restore, recorded.Shown, original is InMemory ? "as it is now, without the mods' values" : KnownAsSteams(recorded) ? "the game's own file" : "what was there before"));
                }
                continue;
            }

            if (original is InMemory computed) plan.NewOriginals[computed.Sha] = computed.Data;
            var keptTheirs = current is OnDisk;      // only a player-edited config gets here still on disk
            // what was put in last, and whether this plan brings another one that stays out
            var putIn = recorded?.ConfigSha ?? (recorded is { Config: true, IniKeys: null, Bytes: null } && beside.Count == 0 ? recorded.DeployedSha : null);
            if (config && theirs is not null && putBy is not null && putIn is not null && putIn != putSha && ShaOf(theirs) != putSha)
            {
                plan.Notes.Add($"{recorded!.Shown} was changed since a mod put it there (by you, or by the mod itself when it ran), so it stays as it is: the file that {putBy.Manifest.Name} {putBy.Manifest.Version} brings for it was not put in.");
                if (state.Applied.Any(a => a.Id == putBy.Id && a.ContentId != putBy.Package.ContentId)) plan.NotUpdated.Add(recorded.Shown);
            }
            var ground = config ? configBase! : original;      // what the other steps worked on
            byte[]? Ground() => ground is Absent ? null : Materialize(ground, ctx);
            var newEntry = new FileEntry
            {
                Root = target.Root, Rel = Path.GetRelativePath(ctx.RootDir(target.Root, out _)!, abs).Replace('\\', '/'),
                Original = originalInfo,
                DeployedSha = changed is { } its ? its.Entry.DeployedSha : keptTheirs ? recorded?.DeployedSha ?? wantedSha : wantedSha,
                DeployedSize = changed is { } its2 ? its2.Entry.DeployedSize : keptTheirs ? recorded?.DeployedSize ?? SizeOf(current) : SizeOf(current),
                Owners = owners, Config = config, Customized = config && theirs is not null || changed is not null, Recipe = (current as Made)?.Recipe,
                IniKeys = !OnlyIni(beside) ? null : beside.Count == 0 ? [] : IniKeysOf(beside, Ground(), Materialize(current, ctx)),
                AddedLines = OnlyIni(beside) && toAdd.Count > 0
                    ? IniEditor.Missing(WithIni(beside, Ground(), target.ToString()), LinesOf(toAdd, order).SelectMany(l => l.Add)) : null,
                Bytes = configs.Count > 0 && beside.Count > 0 && beside.All(s => s is Xform { Op: PatchOp }) ? PatchedBytes.Compare(Ground() ?? [], Materialize(current, ctx)) : null,
                ConfigSha = !config ? null : theirs is null ? putSha : putIn,
                WrittenOver = entry?.WrittenOver ?? false,
                Arranged = arranged, CantRun = recorded?.CantRun ?? false, Numbered = steps.Any(s => s is Put { Numbered: true }),
            };
            if (changed is { } player)
            {
                if (player.Entry.DeployedSha != putSha)
                {
                    plan.Notes.Add($"{player.Entry.Shown} was changed since a mod put it there (by you, or by the mod itself when it ran), so it stays as it is: the file that {putBy!.Manifest.Name} {putBy.Manifest.Version} brings for it was not put in.");
                    if (state.Applied.Any(a => a.Id == putBy.Id && a.ContentId != putBy.Package.ContentId)) plan.NotUpdated.Add(player.Entry.Shown);
                }
                if (player.Entry.Key != key) plan.Notes.Add($"{player.Entry.Shown} was changed outside GDIMM. {putBy!.Manifest.Name} has another number in the order now, and the file goes along as it is, to {newEntry.Shown}.");
            }
            // the game saved the file, and every value and line of the mods' is still in it: nothing is to do, and the record is as good as it was
            if (diskSha == wantedSha && recorded is not null && diskSha != recorded.DeployedSha && (recorded.IniKeys is not null || recorded.Bytes is not null) && newEntry.SameModsPart(recorded))
            {
                if (savedNote is not null) plan.Notes.Remove(savedNote);
                if (arranged) plan.ArrangedNow.Add(key);      // the record stays as it was, and the order of the lines is told all the same
                continue;
            }
            if (diskSha == wantedSha)
            {
                if (!newEntry.SameAs(recorded)) plan.EntryUpdates[key] = newEntry;
                continue;
            }
            var names = string.Join(", ", owners.Select(o => byId[o].Manifest.Name));
            PutAside();
            plan.Actions.Add(new FileAction(key, abs, target, current, newEntry, original is OnDisk ? originalInfo : null)
                { From = changed is { } moving && moving.Entry.Key != key ? (moving.Entry.Key, moving.File.Path) : null, Instead = changed is null ? null : instead });
            plan.Changes.Add(new Change(
                current is Absent ? ChangeKind.Delete : recorded is not null && (diskSha == recorded.DeployedSha || aside) ? ChangeKind.Update :
                disk is null ? ChangeKind.Add : patched && putBy is null ? ChangeKind.Patch : ChangeKind.Replace,
                newEntry.Shown, names));
        }

        if (CheckFolders(ctx, state, plan, chains, finals, ownerOf)) FindRenames(plan, state, hashes);
        else for (var i = 0; i < plan.Actions.Count; i++) plan.Actions[i] = NotAlong(plan, state, plan.Actions[i]);      // the old names go first then
        FindAlong(ctx, state, plan, chains, mods);
        SayWhatStays(ctx, state, plan, chains, mods);
        // two mods that say themselves that they can't be on together: no choice makes them, and what else they don't agree about is no news
        bool Declared(Problem p) => p.ModIds.Any(a => p.ModIds.Any(b => declared.Contains((a, b))));
        plan.Problems.RemoveAll(p => p is { Kind: ProblemKind.Conflict, Files: not null, ModIds.Count: 2 } && Declared(p));
        foreach (var problem in plan.Problems.Where(p => p.Choices.Count > 0 && Declared(p))) problem.Choices = [];
        plan.Settled = [.. Contest.Pairs(plan.Wins, plan.OwnStays)];
        plan.Ranked = [.. Contest.ByThing(plan.Wins, plan.OwnStays)];
        plan.Notes.AddRange(plan.Settled.Select(s => s.Note));
        List<(TargetPath, EnabledMod, PayloadFile)> copied = [.. chains.Values.SelectMany(c => c.Steps.OfType<Put>().GroupBy(p => p.Mod.Id).Select(g => (c.Target, g.Last().Mod, g.Last().File)))];
        plan.Notes.AddRange(Libraries.SameName(copied));
        bool Used(string modId, TargetPath archive, string part) => !plan.LeftOut.Contains((modId, part)) && !plan.Wins.Any(w => w.Slot == Slot.Entry && w.Loser.Id == modId && w.Place == archive.Key && w.Part == part);
        plan.Notes.AddRange(Containers.SameInside(copied,
            chains.Values.SelectMany(c => c.Steps.OfType<Xform>().Where(x => x.Op is ArchiveOp).Select(x => (c.Target, x.Mod, ((ArchiveOp)x.Op).Replace.Concat(((ArchiveOp)x.Op).Add).Where(e => Used(x.Mod.Id, c.Target, PartName((ArchiveOp)x.Op, e)))))),
            (at, sha) =>
            {
                try { return state.Files.GetValueOrDefault(at.Key)?.DeployedSha == sha && ctx.Resolve(at) is var path && hashes.Of(path)?.Sha == sha ? File.OpenRead(path) : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException) { return null; }
            }));
        PlanOverrides(ctx, state, plan, overrides, byId);
        if (Launch.Of(ctx, mods, plan.OffLimits, (file, path) => finals.TryGetValue(file.Key, out var final) ? final.Content is not Absent : File.Exists(path)) is { Any: true } launch)
        {
            plan.Launch = launch;
            plan.Problems.AddRange(launch.Problems);
        }
        Describe(plan, mods, chains, gifts, plugins);
        DescribeOrder(plan, state, chains, finals, order, mods);
        static (string, string, string, string, string) Known(AppliedMod a) =>
            (a.Version, Fingerprint.LineOf(a), string.Join(' ', a.ChangesFilesOf), string.Join(' ', a.WonThrough.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => w.Key + "=" + w.Value)), string.Join(' ', a.ListOrder));
        if (!plan.NewApplied.Select(Known).SequenceEqual(state.Applied.Select(Known))) plan.AppliedChanged = true;
        PlanExecutables(ctx, state, plan, mods);
        Moved.Plan(ctx, state, plan, hashes);
        PlanPrefix(ctx, state, plan);
        return plan;
    }

    /// <summary>
    /// A file where somebody else has a folder of the same name, or the other way round: both can't be there. Files that go out
    /// with this plan are no reason, and then they have to go first.
    /// </summary>
    /// <returns>Whether the order of the actions is free.</returns>
    static bool CheckFolders(GameContext ctx, GameState state, Plan plan, Dictionary<string, Chain> chains, Dictionary<string, (Content Content, string OriginalSha)> finals, Dictionary<string, EnabledMod?> ownerOf)
    {
        bool There(string key) => finals.TryGetValue(key, out var final) && final.Content is not Absent;
        string Shown(string key) => (chains.GetValueOrDefault(key)?.Target.ToString() ?? state.Files.GetValueOrDefault(key)?.Shown)!;
        var found = new Dictionary<(EnabledMod? File, EnabledMod? Folder), SortedSet<string>>();
        void Clash(EnabledMod? file, EnabledMod? folder, string path)
        {
            if (!found.TryGetValue((file, folder), out var paths)) found[(file, folder)] = paths = new(StringComparer.Ordinal);
            paths.Add(path);
        }
        foreach (var key in finals.Keys.Where(There))
            for (var at = key.LastIndexOf('/'); at > 0; at = key.LastIndexOf('/', at - 1))
                if (There(key[..at])) Clash(ownerOf[key[..at]], ownerOf[key], Shown(key[..at]));
        // what is on the disk and on nobody's list
        var goingFirst = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in plan.Actions.Where(a => a.Source is not Absent))
        {
            var root = ctx.RootDir(action.Target.Root, out _)!;
            string KeyOf(string path) => action.Target.Root + ":" + Path.GetRelativePath(root, path).Replace('\\', '/').ToLowerInvariant();
            for (var dir = Path.GetDirectoryName(action.AbsPath)!; dir.Length > root.Length && seen.Add(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir)!)
            {
                if (!File.Exists(dir)) continue;
                if (!finals.ContainsKey(KeyOf(dir))) Clash(null, ownerOf[action.Key], new TargetPath(action.Target.Root, Path.GetRelativePath(root, dir).Replace('\\', '/')).ToString());
                goingFirst = true;
            }
            if (!Directory.Exists(action.AbsPath)) continue;
            goingFirst = true;
            var made = state.CreatedDirs.Select(d => d.ToLowerInvariant()).ToHashSet();
            if (Directory.EnumerateFiles(action.AbsPath, "*", SearchOption.AllDirectories).Select(KeyOf).All(finals.ContainsKey) &&
                Directory.EnumerateDirectories(action.AbsPath, "*", SearchOption.AllDirectories).Append(action.AbsPath).Select(KeyOf).All(made.Contains)) continue;
            Clash(ownerOf[action.Key], null, action.Target.ToString());
        }
        foreach (var ((file, folder), paths) in found)
            plan.Problems.Add(new Problem(Severity.Blocking, (file?.Manifest.Name, folder?.Manifest.Name) switch
            {
                (null, null) => "These files can't be put back: there are folders of the same name in their place now, with files in them that GDIMM didn't put there. Move those folders away",
                (var mod, null) => $"{mod} puts a file where there is a folder of your own (or of the game's) with the same name",
                (null, var mod) => $"{mod} needs a folder where there is a file of your own (or of the game's) with the same name",
                var (one, other) when file!.Id == folder!.Id => $"{one} puts both a file and a folder of the same name into the game",
                var (one, other) => $"{one} puts a file where {other} has a folder of the same name",
            }, [.. new[] { file?.Id, folder?.Id }.OfType<string>().Distinct()], file is not null && folder is not null ? ProblemKind.Conflict : ProblemKind.Other, [.. paths]));
        if (!goingFirst) return true;
        var inOrder = plan.Actions.OrderBy(a => a.Source is Absent ? 0 : 1).ToList();
        plan.Actions.Clear();
        plan.Actions.AddRange(inOrder);
        return false;
    }

    static string NumberedAside(FileEntry file, string setAside) =>
        $"{file.Shown} was changed outside GDIMM. Its name has a mod's number in the order, which can be another mod's later, so it doesn't stay there: Apply moves it to {setAside}";

    /// <summary>A changed file that can't go along to its mod's next number after all: it is set aside, and the mod's own goes in.</summary>
    static FileAction NotAlong(Plan plan, GameState state, FileAction action)
    {
        if (action is not { Instead: { } own, From: { } from, Source: OnDisk file }) return action;
        var old = state.Files[from.Key];
        plan.Aside.Add((from.Path, old with { Original = new OriginalInfo(file.Sha, file.Size) }));
        plan.Notes.RemoveAll(n => n.StartsWith(old.Shown + " was changed", StringComparison.Ordinal));
        plan.NotUpdated.Remove(old.Shown);
        plan.Notes.Add(NumberedAside(old, plan.SetAsideDir));
        return action with { Source = own, From = null, Instead = null, NewEntry = action.NewEntry! with { DeployedSha = own.File.Sha256, DeployedSize = own.File.Size, Customized = false } };
    }

    /// <summary>
    /// Files that only get another number are renamed. The one that takes a file has to come before whatever happens at that file's
    /// old name; where they wait for each other in a circle, one of them is copied out of its package as ever.
    /// </summary>
    static void FindRenames(Plan plan, GameState state, HashCache hashes)
    {
        var there = new Dictionary<string, Queue<(string Key, string Path)>>(StringComparer.Ordinal);      // by contents
        foreach (var action in plan.Actions)
            if (state.Files.GetValueOrDefault(action.Key) is { Numbered: true, Original: null, DeployedSha.Length: > 0 } old && ShaOf(action.Source) != old.DeployedSha && hashes.Of(action.AbsPath)?.Sha == old.DeployedSha)
            {
                if (!there.TryGetValue(old.DeployedSha, out var all)) there[old.DeployedSha] = all = new();
                all.Enqueue((action.Key, action.AbsPath));
            }
        // those the player changed are only where they are, and nowhere to be copied from
        var from = plan.Actions.Where(a => a.From is not null).ToDictionary(a => a.Key, a => a.From!.Value, StringComparer.Ordinal);
        if (there.Count + from.Count == 0) return;
        foreach (var action in plan.Actions)
            if (action is { Source: InPackage, NewEntry: { Numbered: true, Original: null } } && there.GetValueOrDefault(ShaOf(action.Source)) is { Count: > 0 } all) from[action.Key] = all.Dequeue();
        var taker = from.ToDictionary(f => f.Value.Key, f => f.Key, StringComparer.Ordinal);
        var byKey = plan.Actions.ToDictionary(a => a.Key, StringComparer.Ordinal);
        var seen = new Dictionary<string, bool>(StringComparer.Ordinal);      // true: it is in the row
        var row = new List<string>();
        foreach (var action in plan.Actions)
        {
            var waiting = new Stack<string>();
            for (var key = action.Key; key is not null && !seen.ContainsKey(key); key = taker.GetValueOrDefault(key))
            {
                seen[key] = false;
                waiting.Push(key);
            }
            // whoever takes the last one's file is waiting itself: one of them has to be first, and best one that can be copied
            if (waiting.TryPeek(out var last) && taker.GetValueOrDefault(last) is { } first && !seen[first])
            {
                var circle = waiting.Reverse().ToList();      // each takes the file of the one before it
                var copied = Math.Max(0, circle.FindIndex(k => byKey[k].Instead is null));
                from.Remove(circle[copied]);
                byKey[circle[copied]] = NotAlong(plan, state, byKey[circle[copied]]);
                waiting = new(circle.Skip(copied).Concat(circle.Take(copied)));
            }
            while (waiting.TryPop(out var next))
            {
                seen[next] = true;
                row.Add(next);
            }
        }
        plan.Actions.Clear();
        plan.Actions.AddRange(row.Select(k => from.TryGetValue(k, out var source) ? byKey[k] with { From = source } : byKey[k]));
    }

    /// <summary>
    /// A folder whose name has the mod's number in it gets another name with another number, by its files being put into a new one.
    /// What no mod brought and lies in the old one (a save, the mod's own settings) goes along, where that place is free.
    /// </summary>
    static void FindAlong(GameContext ctx, GameState state, Plan plan, Dictionary<string, Chain> chains, List<EnabledMod> mods)
    {
        var folders = new List<(EnabledMod Mod, string Root, string Rel, Regex Old)>();
        foreach (var mod in mods)
            foreach (var copy in mod.Manifest.Install.OfType<CopyOp>().Where(c => c.Order is not null && mod.Numbers.ContainsKey(c.Order) && Holds(c.When, ctx, mod)))
            {
                var parts = copy.To.Rel.Split('/');
                var at = Array.FindIndex(parts, p => p.Contains(LoadOrder.Token));
                if (at == parts.Length - 1 && mod.Package.Expand(copy.From).All(f => f.Relative.Length == 0)) continue;      // a file has the number, and no folder
                var rel = string.Join('/', mod.To(copy).Rel.Split('/').Take(at + 1));
                if (folders.Any(f => f.Mod.Id == mod.Id && f.Root == copy.To.Root && f.Rel == rel)) continue;
                folders.Add((mod, copy.To.Root, rel, new Regex("^" + string.Join("[0-9]+", string.Join('/', parts.Take(at + 1)).Split(LoadOrder.Token).Select(Regex.Escape)) + "\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
            }
        foreach (var its in folders.GroupBy(f => f.Root + ":" + f.Rel.ToLowerInvariant(), StringComparer.Ordinal))
            if (its.Select(f => f.Mod.Id).Distinct().Count() == 1) plan.NumberedDirs[its.Key] = its.First().Mod.Id;
        // an Apply that stopped has left it half done: the records have to be put right, whatever else there is to do
        if (state.WentAlong.Count > 0 || plan.NumberedDirs.Any(d => state.NumberedDirs.TryGetValue(d.Key, out var before) && before != d.Value)) plan.AppliedChanged = true;
        if (folders.Count == 0) return;
        static bool Under(IEnumerable<string> keys, string key) => keys.Any(k => k.StartsWith(key + "/", StringComparison.Ordinal));
        // the folder a mod has now instead of this one; null when it isn't on, or has none like it
        (EnabledMod Mod, string Now)? FolderOf(string modId, string root, string rel) =>
            folders.Where(f => f.Mod.Id == modId && f.Root == root && f.Old.IsMatch(rel)).ToList() is [var one] ? (one.Mod, one.Rel) : null;
        var made = state.CreatedDirs.Select(d => d.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var found = new List<(int Folder, string Name, EnabledMod Mod, TargetPath From, TargetPath To, string Path, string There)>();
        var goals = new HashSet<string>(StringComparer.Ordinal);
        var said = new List<(EnabledMod Mod, string Place, string Now, bool SayStays, List<string> Along, List<string> Stays)>();
        foreach (var created in state.CreatedDirs)
        {
            var (root, rel) = (created[..created.IndexOf(':')], created[(created.IndexOf(':') + 1)..]);
            var old = created.ToLowerInvariant();
            if (!folders.Any(f => f.Root == root && f.Old.IsMatch(rel))) continue;
            // whose it was: that is on record. Else the files in it say it, or there has to be only one mod that it can have been
            var owners = state.Files.Values.Where(f => f.Key.StartsWith(old + "/", StringComparison.Ordinal)).SelectMany(f => f.Owners).ToHashSet(StringComparer.Ordinal);
            (EnabledMod Mod, string Now)? whose = null;
            if (state.NumberedDirs.TryGetValue(old, out var known)) whose = FolderOf(known, root, rel);
            else if (folders.Where(f => f.Root == root && f.Old.IsMatch(rel) && (owners.Count == 0 || owners.Contains(f.Mod.Id))).ToList() is [var one] &&
                     !folders.Any(f => f.Root == root && f.Rel.Equals(rel, StringComparison.OrdinalIgnoreCase) && (owners.Count == 0 || f.Mod.Id == one.Mod.Id))) whose = (one.Mod, one.Rel);
            void Look(string folder, string below, (EnabledMod Mod, string Now)? whose)
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.Ordinal))
                {
                    var name = below + Path.GetFileName(path);
                    var from = new TargetPath(root, rel + "/" + name);
                    if (state.Files.ContainsKey(from.Key) || chains.ContainsKey(from.Key)) continue;
                    // something that had gone along already when an Apply was stopped
                    var its = state.WentAlong.TryGetValue(from.Key, out var modId) ? FolderOf(modId, root, rel) : whose;
                    var real = modId is not null && name.EndsWith(OnItsWay, StringComparison.Ordinal) ? name[..^OnItsWay.Length] : name;
                    var isFolder = Directory.Exists(path) && new FileInfo(path).LinkTarget is null;
                    if (its is not { } to || to.Now.Equals(rel, StringComparison.OrdinalIgnoreCase) && real == name)
                    {
                        if (isFolder && Under(state.WentAlong.Keys, from.Key)) Look(path, name + "/", its);
                        continue;
                    }
                    var goal = new TargetPath(root, to.Now + "/" + real);
                    var there = ctx.Resolve(goal);
                    if (isFolder && (made.Contains(from.Key) || Under(state.Files.Keys, from.Key) || Under(chains.Keys, from.Key) || Under(chains.Keys, goal.Key) || Under(state.WentAlong.Keys, from.Key) || Directory.Exists(there)))
                    {
                        Look(path, name + "/", its);
                        continue;
                    }
                    var place = $"{{{root}}}/{rel}";
                    var at = said.FindIndex(s => s.Mod.Id == to.Mod.Id && s.Place == place);
                    if (at < 0)
                    {
                        at = said.Count;
                        said.Add((to.Mod, place, $"{{{root}}}/{to.Now}", owners.Count > 0, [], []));
                    }
                    if (chains.ContainsKey(goal.Key) || new FileInfo(path).LinkTarget is not null || plan.OffLimits.Why(there) is not null || !goals.Add(goal.Key)) said[at].Stays.Add(real);
                    else found.Add((at, real, to.Mod, from, goal, path, there));
                }
            }
            try { if (ctx.Resolve(new TargetPath(root, rel)) is var at && Directory.Exists(at)) Look(at, "", whose); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException) { }      // then it stays where it is, and nothing is lost
        }

        // where something is in the way that goes along itself, that one goes first. In a circle one of them gets another name until the others are through
        var byKey = Enumerable.Range(0, found.Count).ToDictionary(i => found[i].From.Key, StringComparer.Ordinal);
        int InTheWay(int of)
        {
            for (var key = found[of].To.Key; key.Contains('/'); key = key[..key.LastIndexOf('/')])
                if (byKey.TryGetValue(key, out var other)) return other;
            return -1;
        }
        var can = new bool?[found.Count];
        for (var start = 0; start < found.Count; start++)
        {
            var row = new List<int>();
            var (next, free) = (start, true);
            while (can[next] is null && !row.Contains(next))
            {
                row.Add(next);
                if (!Path.Exists(found[next].There)) break;
                if (InTheWay(next) is not (>= 0 and var other))
                {
                    free = false;
                    break;
                }
                next = other;
            }
            if (can[next] is { } before) free = before;
            var circle = free && can[next] is null && Path.Exists(found[row[^1]].There) ? next : -1;      // the one that the last in the row waits for, and that waits for it
            (TargetPath At, string Path)? waiting = null;
            if (circle >= 0)
            {
                var (_, _, mod, its, _, path, _) = found[circle];
                waiting = (its with { Rel = its.Rel + OnItsWay }, path + OnItsWay);
                if (Path.Exists(waiting.Value.Path)) (free, circle) = (false, -1);
                else plan.Along.Add((its, waiting.Value.At, path, mod.Id));
            }
            for (var i = row.Count - 1; i >= 0; i--)
            {
                var (folder, name, mod, from, to, path, _) = found[row[i]];
                can[row[i]] = free;
                (free ? said[folder].Along : said[folder].Stays).Add(name);
                if (free) plan.Along.Add(row[i] == circle ? (waiting!.Value.At, to, waiting.Value.Path, mod.Id) : (from, to, path, mod.Id));
            }
        }
        static string Some(List<string> names) => string.Join(", ", names.Order(StringComparer.Ordinal).Take(4)) + (names.Count > 4 ? $" and {names.Count - 4} more" : "");
        foreach (var (mod, place, now, sayStays, along, stays) in said)
        {
            if (along.Count > 0) plan.Notes.Add($"{mod.Manifest.Name} has another number in the order now. What no mod brought and is in {place} ({Some(along)}) goes along to {now}.");
            if (stays.Count > 0 && sayStays) plan.Notes.Add($"{mod.Manifest.Name} has another number in the order now, and its files go to {now}. What no mod brought stays in {place} where something of the same name is there already: {Some(stays)}.");
        }
    }

    /// <summary>What no mod brought and lies in a numbered folder of a mod that goes out with this plan: it stays there, and that is said once.</summary>
    static void SayWhatStays(GameContext ctx, GameState state, Plan plan, Dictionary<string, Chain> chains, List<EnabledMod> mods)
    {
        foreach (var gone in state.Applied.Where(a => mods.All(m => m.Id != a.Id)))
            foreach (var dir in state.CreatedDirs.Where(d => state.NumberedDirs.GetValueOrDefault(d.ToLowerInvariant()) == gone.Id).Order(StringComparer.Ordinal))
            {
                var folder = new TargetPath(dir[..dir.IndexOf(':')], dir[(dir.IndexOf(':') + 1)..]);
                try
                {
                    var at = ctx.Resolve(folder);
                    var own = SafeFile.FilesIn(at).Select(f => Path.GetRelativePath(at, f).Replace('\\', '/'))
                        .Where(f => folder.Combine(f).Key is var key && !state.Files.ContainsKey(key) && !chains.ContainsKey(key)).Order(StringComparer.Ordinal).ToList();
                    if (own.Count > 0)
                        plan.Notes.Add($"{gone.Name} goes out. What no mod brought and is in {folder} ({string.Join(", ", own.Take(4))}{(own.Count > 4 ? $" and {own.Count - 4} more" : "")}) is yours, and stays there.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException) { }      // nothing is done there either way
            }
    }

    /// <summary>At the end of a name for as long as the thing waits for its place.</summary>
    internal const string OnItsWay = ".gdimm-along";

    /// <summary>Something is wrong with one file. The message says it without the file's name, so that all files with the same trouble become one problem.</summary>
    class FileTrouble(ProblemKind kind, string message) : GdimmException(message)
    {
        public ProblemKind Kind { get; } = kind;
    }

    sealed class Clash(string message, EnabledMod other, EnabledMod? mod = null, string? at = null) : FileTrouble(ProblemKind.Conflict, message)
    {
        public EnabledMod Other { get; } = other;
        public EnabledMod? Mod { get; } = mod;
        public string? At { get; } = at;
        /// <summary>All the mods it is between, when they can be more than these two.</summary>
        public IReadOnlyList<EnabledMod> Among { get; init; } = [];
        /// <summary>Which of them the player's ranking can let win (Problem.Choices).</summary>
        public IReadOnlyList<UseChoice> Choices { get; init; } = [];
        public IReadOnlyList<(EnabledMod Mod, PayloadFile File)> Copies { get; init; } = [];
    }

    /// <summary>A path as the mod names it, and where it really is when a link leads somewhere else.</summary>
    static string Where(TargetPath target, string path, GameContext ctx)
    {
        try
        {
            var root = ctx.RootDir(target.Root, out _)!;
            var real = OffLimits.Real(path);
            return real == Path.Combine(OffLimits.Real(root), Path.GetRelativePath(root, path)) ? target.ToString() : $"{target} (it leads to {real})";
        }
        catch (GdimmException) { return target.ToString(); }
    }

    /// <summary>What kind of program a file is that is to be written there, or null.</summary>
    internal static string? ProgramIn(TargetPath target, Content content, GameContext ctx) => content switch
    {
        InBackup b => OffLimits.Program(target.Rel, () => SafeFile.OpenRead(GameState.BackupFile(ctx, b.Sha))),
        InPackage p => OffLimits.Program(target.Rel, () => p.Package.OpenFile(p.File.Path)),
        InMemory m => OffLimits.Program(target.Rel, () => new MemoryStream(m.Data, writable: false)),
        _ => null,      // it is taken away, or it is the player's own and stays
    };

    /// <summary>
    /// Whether the rules for what lies outside the game's folder count for a file: no program is written there, and nothing gets the permission to
    /// run. A folder in the game's folder that is a link leading out of it has no say in that: it can be the player's own, and it can
    /// have come with a folder from somebody else, and then a mod's library would land in another game's folder, able to run. So what
    /// is written behind such a link is outside, whichever root it is named by: data goes there, programs don't. Taking a file away
    /// and leaving one as it is are not writing.
    /// </summary>
    internal static bool Outside(TargetPath target, string path, Content content, GameState state, GameContext ctx) =>
        target.Root != "game" || content is not (Absent or OnDisk) && !ReallyInGame(path, ctx);

    /// <summary>Whether a file lies in the game's folder when the links on the way to it are followed.</summary>
    internal static bool ReallyInGame(string path, GameContext ctx) =>
        OffLimits.Inside(OffLimits.Real(Path.GetDirectoryName(path)!), OffLimits.Real(ctx.GameDir), exact: !OperatingSystem.IsWindows());

    /// <summary>For the refusal of a program that a target in {game} would put behind a link out of the game's folder: what the player can do.</summary>
    internal static string BehindLink(TargetPath target) => target.Root != "game" ? "" :
        " A folder on the way there is a link that leads out of the game's folder. If it is your own, put a real folder in its place; if the game's folder came from somebody else, delete the link.";

    static FileTrouble Unreadable() => new(ProblemKind.NotReady, "GDIMM can't read these files. The game may be running, or another program is using them: close it and try again");

    static FileTrouble TooBig(long size) => new(ProblemKind.GameFiles, $"These files are too big to be changed in place ({ByteSize.Of(size)}). A mod can replace or remove files this big, but not patch them, edit them or make others from them");

    /// <summary>For "copy" and "remove": whether the game's own file is one of those the mod says it is for.</summary>
    static void CheckOriginal(IReadOnlyList<string> expect, OriginalInfo? original, EnabledMod mod)
    {
        if (expect.Count > 0 && !expect.Contains(original?.Sha256 ?? "absent")) throw WrongVersion(mod);
    }

    static FileTrouble WrongVersion(EnabledMod mod) => new(ProblemKind.GameFiles, $"{mod.Manifest.Name} was made for a different version of these files");

    /// <summary>
    /// One archive with every enabled mod's entries in it. The same entry from two mods is fine when it is the same
    /// contents, when one of the two says it already contains the other's ("overrides"), and when the ranking or a mod's
    /// "overrides" says whose is used; otherwise they can't be on together.
    /// </summary>
    static byte[] BuildArchive(byte[]? input, List<(EnabledMod Mod, ArchiveOp Op)> pending, TargetPath target, Plan plan, Ranking ranking)
    {
        Dictionary<string, ZipEntryInfo> stock;
        try
        {
            stock = input is null ? [] : ZipEdit.Index(input).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        }
        catch (GdimmException e)
        {
            throw new GdimmException($"{target} {e.Message}.");
        }
        ZipEdit.NewEntry Load(EnabledMod mod, ArchiveEntry spec)
        {
            if (spec.Text is not null) return ZipEdit.FromPlain(spec.Entry, Encoding.UTF8.GetBytes(Render(spec.Text, mod)));
            var data = mod.Package.ReadFile(spec.From!);
            return spec.Deflated ? ZipEdit.FromDeflated(spec.Entry, data, $"{mod.Manifest.Name}: {spec.From}") : ZipEdit.FromPlain(spec.Entry, data);
        }
        var replace = new Dictionary<string, (ZipEdit.NewEntry Entry, EnabledMod Mod, ArchiveEntry Spec)>(StringComparer.Ordinal);
        var add = new List<(ZipEdit.NewEntry Entry, EnabledMod Mod)>();
        // every mod's own version of an entry, by the entry's key, and the entries that the mods themselves don't agree about
        var brought = new Dictionary<string, List<(ZipEdit.NewEntry Entry, EnabledMod Mod, ArchiveEntry Spec, string Part)>>(StringComparer.Ordinal);
        var contested = new List<string>();
        void Bring(string key, ZipEdit.NewEntry entry, EnabledMod mod, ArchiveEntry spec, ArchiveOp op)
        {
            if (!brought.TryGetValue(key, out var all)) brought[key] = all = [];
            all.RemoveAll(b => b.Mod.Id == mod.Id);
            all.Add((entry, mod, spec, PartName(op, spec)));
        }
        int Settle(string key, string words, bool contains)
        {
            var all = brought[key];
            List<(EnabledMod Mod, string Value)> values = [.. all.Select(b => (b.Mod, all.FindIndex(x => x.Entry.SameAs(b.Entry)).ToString()))];
            Func<int, int, bool>? has = contains ? (a, b) => all[a].Spec.Overrides.Contains(all[b].Mod.Id) : null;
            var contest = new Contest(values, ranking, has);
            if (contest.Winner < 0)
            {
                var (later, earlier) = (all[contest.Open.Later], all[contest.Open.Earlier]);
                var named = Contest.Named(values, contest.Open.Later, contest.Open.Earlier);
                throw new Clash(Contest.Say(named, $"{words}, with different contents"), earlier.Mod, later.Mod, $"{target}: {later.Spec.Entry}") { Among = named, Choices = Contest.Choices(values, ranking, has) };
            }
            plan.Wins.AddRange(contest.Wins(Slot.Entry, target.Key, $"{target}: {all[contest.Winner].Spec.Entry}", l => all[l].Part));
            return contest.Winner;
        }
        foreach (var (mod, op) in pending)
        {
            foreach (var spec in op.Replace)
            {
                var key = ZipEdit.KeyOf(spec.Entry);
                if (!stock.TryGetValue(key, out var there))
                    throw new GdimmException($"{mod.Manifest.Name} replaces '{spec.Entry}' in {target}, but the archive has no such entry: this isn't the version of the game the mod was made for.");
                if (spec.OnlyIfCrc is { } crc && there.Crc != crc)
                {
                    plan.Notes.Add($"{mod.Manifest.Name}: '{spec.Entry}' in {target} is not the version the mod was made for, so that part of the mod is left out.");
                    plan.LeftOut.Add((mod.Id, PartName(op, spec)));
                    continue;
                }
                var entry = Load(mod, spec);
                Bring(key, entry, mod, spec, op);
                if (replace.TryGetValue(key, out var have) && have.Mod.Id != mod.Id)
                {
                    if (have.Entry.SameAs(entry) || have.Spec.Overrides.Contains(mod.Id)) continue;
                    if (!spec.Overrides.Contains(have.Mod.Id))
                    {
                        if (!contested.Contains(key)) contested.Add(key);
                        continue;
                    }
                }
                replace[key] = (entry, mod, spec);
            }
            foreach (var spec in op.Add)
            {
                var key = ZipEdit.KeyOf(spec.Entry);
                if (stock.ContainsKey(key))
                    throw new GdimmException($"{mod.Manifest.Name} adds '{spec.Entry}' to {target}, which already has it. An entry the archive has is changed with \"replace\".");
                var entry = Load(mod, spec);
                Bring(key, entry, mod, spec, op);
                var same = add.FindIndex(a => a.Entry.Key == key);
                if (same >= 0)
                {
                    if (add[same].Entry.SameAs(entry)) continue;
                    if (add[same].Mod.Id == mod.Id) throw new Clash($"{mod.Manifest.Name} and {mod.Manifest.Name} both add the same files to an archive, with different contents", mod, mod, $"{target}: {spec.Entry}");
                    if (!contested.Contains(key)) contested.Add(key);
                    continue;
                }
                add.Add((entry, mod));
            }
        }
        foreach (var key in contested)
        {
            var adds = !replace.ContainsKey(key);
            var used = brought[key][Settle(key, adds ? "add the same files to an archive" : "replace the same files in an archive", contains: !adds)];
            if (adds) add[add.FindIndex(a => a.Entry.Key == key)] = (used.Entry, used.Mod);
            else replace[key] = (used.Entry, used.Mod, used.Spec);
        }
        if (input is not null && replace.Count == 0 && add.Count == 0) return input;      // every part was left out: the archive stays as it is
        try
        {
            return ZipEdit.Build(input, replace.ToDictionary(r => r.Key, r => r.Value.Entry, StringComparer.Ordinal), [.. add.Select(a => a.Entry)]);
        }
        catch (GdimmException e)
        {
            throw new GdimmException($"{target} {e.Message}.");
        }
    }

    static void PlanOverrides(GameContext ctx, GameState state, Plan plan, Dictionary<string, (string Value, List<string> Owners)> wanted, Dictionary<string, EnabledMod> byId)
    {
        var book = ctx.PrefixDir is null ? new OverrideBook() : OverrideBook.Load(ctx.PrefixDir);
        var listed = book.Dlls.Keys.Where(d => book.Lists(d, ctx)).ToList();
        if (wanted.Count == 0 && state.Overrides.Count == 0 && listed.Count == 0) return;
        var userReg = ctx.PrefixDir is null ? null : Path.Combine(ctx.PrefixDir, "user.reg");
        if (userReg is null || !File.Exists(userReg))
        {
            if (wanted.Count > 0)
                plan.Problems.Add(new Problem(Severity.Blocking,
                    ctx.Game.SteamAppId is null || ctx.BuildId is null
                        ? $"{byId[wanted.First().Value.Owners[0]].Manifest.Name} needs a Wine setting, and GDIMM doesn't know which Wine or Proton prefix {ctx.Game.Name} runs in. Choose it (the folder with drive_c and user.reg)."
                        : $"{byId[wanted.First().Value.Owners[0]].Manifest.Name} needs a Proton setting, and {ctx.Game.Name} has no Proton folder yet. Start the game once from Steam, close it, then Apply.",
                    [.. wanted.SelectMany(w => w.Value.Owners).Distinct()], ProblemKind.NotReady));
            return;
        }
        var now = WineReg.Read(userReg);
        // what was set before any game's mods wanted something: the prefix's own list knows, else (an older GDIMM's) this game's record
        string? Before(string dll)
        {
            var known = state.Overrides.GetValueOrDefault(dll);
            if (book.Dlls.GetValueOrDefault(dll) is { } entry && (known is not null || listed.Contains(dll, StringComparer.OrdinalIgnoreCase) || book.Others(dll, ctx).Count > 0 || now.GetValueOrDefault(dll) == entry.Value))
                // the game that came second in an older GDIMM took the first one's setting for what was there before
                return entry.Previous == entry.Value && known is not null ? known.Previous : entry.Previous;
            return known is not null ? known.Previous : now.GetValueOrDefault(dll);
        }
        foreach (var (dll, (value, owners)) in wanted)
        {
            var others = book.Others(dll, ctx);
            if (others.Count > 0 && book.Dlls[dll].Value != value)
            {
                plan.Problems.Add(new Problem(Severity.Blocking,
                    $"{ctx.Game.Name} and {others[0].Name} share one Wine prefix, and their mods want different Wine settings for {dll}.dll: {byId[owners[0]].Manifest.Name} wants \"{value}\", {others[0].Name} has \"{book.Dlls[dll].Value}\". Switch the mod off in one of the two games.",
                    owners, ProblemKind.Conflict));
                continue;
            }
            plan.NewOverrides[dll] = new OverrideEntry(dll, Before(dll), value, owners);
            if (now.GetValueOrDefault(dll) == value) continue;
            plan.OverrideEdits.Add((dll, value));
            plan.Changes.Add(new Change(ChangeKind.Setting, $"Wine: use the game folder's {dll}.dll", string.Join(", ", owners.Select(o => byId[o].Manifest.Name))));
        }
        foreach (var dll in state.Overrides.Keys.Union(listed, StringComparer.OrdinalIgnoreCase))
        {
            if (wanted.ContainsKey(dll)) continue;
            if (book.Others(dll, ctx) is { Count: > 0 } others)
            {
                plan.Notes.Add($"The Wine setting for {dll}.dll stays: {string.Join(", ", others.Select(o => o.Name))} needs it too, in the same prefix.");
                continue;
            }
            if (now.GetValueOrDefault(dll) != (state.Overrides.GetValueOrDefault(dll)?.Value ?? book.Dlls[dll].Value)) continue;      // changed by hand since: leave it
            plan.OverrideEdits.Add((dll, Before(dll)));
            plan.Changes.Add(new Change(ChangeKind.Setting, $"Wine: {dll}.dll as before", ""));
        }
        if (!plan.NewOverrides.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(state.Overrides.Keys) ||
            !plan.NewOverrides.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(listed)) plan.AppliedChanged = true;
    }

    /// <summary>Why nothing can be done while the game's mods are in another prefix than the one it has now; null when they aren't.</summary>
    internal static string? InOtherPrefix(GameContext ctx, GameState state) => state.OtherPrefix is not { } other || ctx.Platform != "proton" ? null
        : $"The mods of {ctx.Game.Name} are in another Wine prefix: {other}. Choose that one again and switch all mods off there first; after that, change the prefix.";

    /// <summary>The game was given another Wine prefix since the last Apply (GameState.CheckPrefix).</summary>
    static void PlanPrefix(GameContext ctx, GameState state, Plan plan)
    {
        if (state.LostPrefix is { } lost)
        {
            plan.Notes.Add($"The Wine prefix the mods were put into is gone ({lost}), so what they had changed in it is off the record. {(ctx.PrefixDir is null ? "" : $"From here on it is {ctx.PrefixDir}.")}{(state.Lost.Count == 0 ? "" : $" What was there before the mods ({string.Join(", ", state.Lost.Select(f => f.Shown))}) isn't thrown away: Apply moves it to {plan.SetAsideDir}")}".TrimEnd());
            plan.Dropped.AddRange(state.Lost);
            plan.AppliedChanged = true;
        }
        if (InOtherPrefix(ctx, state) is not { } elsewhere) return;
        // everything above was worked out against the wrong folders: only this one thing is true
        plan.Problems.Clear();
        plan.Notes.Clear();
        plan.Changes.Clear();
        plan.Problems.Add(new Problem(Severity.Blocking, elsewhere, [], ProblemKind.NotReady));
    }

    /// <summary>Files a mod wants to be programs. One that is in the game already without being one is something to do.</summary>
    static void PlanExecutables(GameContext ctx, GameState state, Plan plan, List<EnabledMod> mods)
    {
        if (OperatingSystem.IsWindows() || !plan.CanApply) return;
        var written = plan.Actions.Select(a => a.Key).ToHashSet();
        var lost = plan.Wins.Where(w => w.Slot == Slot.File).Select(w => (w.Loser.Id, w.Place)).ToHashSet();
        foreach (var mod in mods)
            foreach (var copy in mod.Manifest.Install.OfType<CopyOp>().Where(c => c.Executable && c.To.Root == "game" && Holds(c.When, ctx, mod)))
                foreach (var (_, relative) in mod.Package.Expand(copy.From))
                {
                    var key = (relative.Length == 0 ? mod.To(copy) : mod.To(copy).Combine(relative)).Key;
                    if (lost.Contains((mod.Id, key)) || !plan.Executables.Add(key) || written.Contains(key)) continue;
                    if ((plan.EntryUpdates.TryGetValue(key, out var updated) ? updated : state.Files.GetValueOrDefault(key)) is not { CantRun: false } entry) continue;
                    var there = ctx.Resolve(new TargetPath(entry.Root, entry.Rel));
                    if (ReallyInGame(there, ctx) && AtomicFile.ModeOf(there) is { } mode && AtomicFile.Runnable(mode) != mode) plan.AppliedChanged = true;
                }
    }

    /// <param name="written">as for IniEditor.Apply</param>
    /// <param name="stages">the file as it was before each of the patches so far</param>
    static byte[] Transform(Xform step, byte[] input, string shown, IReadOnlyList<IniKey>? written = null, IReadOnlyList<byte[]>? stages = null)
    {
        switch (step.Op)
        {
            case PatchOp patch:
                var copy = (byte[])input.Clone();
                BytePatcher.Apply(copy, patch, shown, stages);
                return copy;
            case DeltaOp delta:
                var sha = Hashing.Sha256(input);
                var already = false;      // it is the result of one of them
                foreach (var patch in delta.Patches)
                {
                    var data = step.Mod.Package.ReadFile(patch);
                    var header = Delta.ReadHeader(data);
                    if (input.Length == header.SourceSize && sha == header.SourceSha256) return Delta.Apply(input, data);
                    already |= sha == header.TargetSha256;
                }
                return already ? input : throw WrongVersion(step.Mod);
            case IniOp ini:
                return IniEditor.Apply(input, ini.Set.Select(s => (s.Section, s.Key, Render(s.Value, step.Mod))), written);
            default:
                throw new InvalidOperationException();
        }
    }

    static byte[] ReadGameFile(string path, long size)
    {
        if (size > Array.MaxLength) throw TooBig(size);
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unreadable();
        }
    }

    static byte[] ReadSaved(GameContext ctx, InBackup saved)
    {
        try { return GameState.ReadSaved(ctx, saved.Sha) ?? throw Damaged(null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Unreadable(); }
    }

    static FileTrouble Damaged(TargetPath? file) => new(ProblemKind.NotReady, $"The saved original of {(file is null ? "these files" : file.ToString())} is damaged. Use Steam's \"Verify integrity of game files\", then Apply again");

    static bool OnlyIni(List<Contribution> steps) => steps.All(s => s is Xform { Op: IniOp or LinesOp });

    /// <summary>The steps without the "config" copies: what is done to a file that is the player's to edit.</summary>
    static List<Contribution> Beside(List<Contribution> steps) => steps.Any(s => s is Put { Mode: CopyMode.Config }) ? [.. steps.Where(s => s is not Put { Mode: CopyMode.Config })] : steps;

    /// <summary>The file with what the "ini" steps among these set, and no more.</summary>
    static byte[] WithIni(List<Contribution> steps, byte[]? original, string shown) =>
        steps.OfType<Xform>().Where(s => s.Op is IniOp).Aggregate(original ?? [], (data, step) => Transform(step, data, shown));

    /// <summary>The keys that these "ini" steps set, with what the file has there without mods and with them.</summary>
    static List<IniKey> IniKeysOf(List<Contribution> steps, byte[]? original, byte[] modded)
    {
        var set = steps.OfType<Xform>().SelectMany(s => ((s.Op as IniOp)?.Set ?? []).Select(v => (v.Section, v.Key, Value: Render(v.Value, s.Mod).TrimStart()))).ToList();
        // as the mods wrote it, when the file has that value in the game's own way of writing
        return [.. IniEditor.Compare(original, modded, set.Select(s => (s.Section, s.Key)))
            .Select(k => set.Last(s => IniEditor.SameKey(k, s.Section, s.Key)).Value is var value && k.Set is not null && IniEditor.SameValue(k.Set, value) ? k with { Set = value } : k)];
    }

    internal static byte[] Materialize(Content content, GameContext ctx) => content switch
    {
        OnDisk d => ReadGameFile(d.Path, d.Size),
        InBackup b => b.Size > Array.MaxLength ? throw TooBig(b.Size) : ReadSaved(ctx, b),
        InPackage p => p.File.Size > Array.MaxLength ? throw TooBig(p.File.Size) : p.Package.ReadFile(p.File.Path),
        InMemory m => m.Data,
        Made m => throw new GdimmException($"{m.Output} is built by the plugin '{m.Group.PluginId}' when the mods are applied, so nothing else can be made from it."),
        _ => throw new InvalidOperationException(),
    };

    internal static string ShaOf(Content content) => content switch
    {
        OnDisk d => d.Sha, InBackup b => b.Sha, InPackage p => p.File.Sha256, InMemory m => m.Sha, Made m => m.KnownSha ?? "to build:" + m.Recipe, _ => "",
    };

    internal static long SizeOf(Content content) => content switch
    {
        OnDisk d => d.Size, InBackup b => b.Size, InPackage p => p.File.Size, InMemory m => m.Data.Length, Made m => m.KnownSize, _ => 0,
    };
}
