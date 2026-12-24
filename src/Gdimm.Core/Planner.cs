using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>A mod that is switched on, with the player's settings for it (every setting has a value).</summary>
public sealed record EnabledMod(Package Package, IReadOnlyDictionary<string, string> Settings)
{
    public Manifest Manifest => Package.Manifest;
    public string Id => Package.Manifest.Id;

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

    public AppliedMod ToApplied() => new(Id, Manifest.Name, Manifest.Version.ToString(), Package.ContentId, Manifest.Multiplayer, NonDefaultSettings());
}

public enum Severity { Blocking, Warning }

public sealed record Problem(Severity Severity, string Message, IReadOnlyList<string> ModIds);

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

sealed record FileAction(string Key, string AbsPath, TargetPath Target, Content Source, FileEntry? NewEntry, OriginalInfo? BackupFirst);

/// <summary>What an Apply would do. Making a plan changes nothing; it can be shown first.</summary>
public sealed class Plan
{
    public required GameContext Context { get; init; }
    public List<Problem> Problems { get; } = [];
    public List<Change> Changes { get; } = [];
    public List<string> Notes { get; } = [];
    public List<AppliedMod> NewApplied { get; init; } = [];
    internal List<FileAction> Actions { get; } = [];
    internal Dictionary<string, FileEntry?> EntryUpdates { get; } = [];
    internal List<(string Dll, string? Value)> OverrideEdits { get; } = [];
    internal Dictionary<string, OverrideEntry> NewOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool AppliedChanged { get; set; }

    public bool CanApply => Problems.All(p => p.Severity != Severity.Blocking);
    public bool NothingToDo => Actions.Count == 0 && EntryUpdates.Count == 0 && OverrideEdits.Count == 0 && !AppliedChanged;
    public IEnumerable<Problem> Blocking => Problems.Where(p => p.Severity == Severity.Blocking);
    public IEnumerable<Problem> Warnings => Problems.Where(p => p.Severity == Severity.Warning);

    public string Summary()
    {
        if (!CanApply) return "Can't apply: " + Blocking.First().Message;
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

public static class Planner
{
    abstract record Contribution(EnabledMod Mod);
    sealed record Put(EnabledMod Mod, PayloadFile File, CopyMode Mode) : Contribution(Mod);
    sealed record Rem(EnabledMod Mod) : Contribution(Mod);
    sealed record Xform(EnabledMod Mod, Op Op) : Contribution(Mod);
    sealed class Chain(TargetPath target)
    {
        public TargetPath Target = target;
        public List<Contribution> Steps = [];
    }

    static bool Holds(Condition? when, GameContext ctx, EnabledMod mod)
    {
        if (when is null) return true;
        if (when.Platforms is { Count: > 0 } platforms && !platforms.Contains(ctx.Platform)) return false;
        if (when.Settings is not null)
            foreach (var wanted in when.Settings)
                if (!mod.Settings.TryGetValue(wanted.Key, out var has) || has != wanted.Value) return false;
        return true;
    }

    static string Render(string template, EnabledMod mod) =>
        Regex.Replace(template, @"\{setting\.([A-Za-z0-9_]+)\}", m =>
        {
            var def = mod.Manifest.Settings.First(s => s.Id == m.Groups[1].Value);
            return def.Render(mod.Settings[def.Id]);
        });

    /// <summary>Mods in the order they are put in: what a mod needs comes before it, otherwise by id.</summary>
    static List<EnabledMod> Order(IReadOnlyList<EnabledMod> enabled)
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

    /// <param name="knownNames">The names of mods that are in the list but off, so a message can say "needs GOME Mod Loader" instead of its id.</param>
    /// <param name="sameGame">Turns a game's key into the one it is kept under, for mods that name the same game differently.</param>
    public static Plan Build(GameContext ctx, GameState state, IReadOnlyList<EnabledMod> enabled, HashCache hashes, IReadOnlyDictionary<string, string>? knownNames = null,
        Func<string, string>? sameGame = null)
    {
        var mods = Order(enabled);
        var plan = new Plan { Context = ctx, NewApplied = [.. mods.Select(m => m.ToApplied())] };
        plan.AppliedChanged = !plan.NewApplied.Select(a => (a.Id, a.Version, a.ContentId, a.SettingsText))
            .SequenceEqual(state.Applied.Select(a => (a.Id, a.Version, a.ContentId, a.SettingsText)));
        void Block(string message, params string[] modIds) => plan.Problems.Add(new Problem(Severity.Blocking, message, modIds));
        void Warn(string message, params string[] modIds) => plan.Problems.Add(new Problem(Severity.Warning, message, modIds));

        // ---- do the mods fit this manager, this game and each other
        var byId = mods.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var managerVersion = ModVersion.Parse(ManagerInfo.Version);
        foreach (var mod in mods)
        {
            var m = mod.Manifest;
            if ((sameGame?.Invoke(m.Game.Key) ?? m.Game.Key) != ctx.Game.Key) Block($"{m.Name} is for {m.Game.Name}, not for {ctx.Game.Name}.", m.Id);
            if (m.MinManager is { } min && min > managerVersion) Block($"{m.Name} needs GDIMM {min} or newer; this is {ManagerInfo.Version}.", m.Id);
            foreach (var requirement in m.Requires)
            {
                if (!byId.TryGetValue(requirement.Id, out var needed))
                    Block(knownNames is not null && knownNames.TryGetValue(requirement.Id, out var known)
                        ? $"{m.Name} needs {known}, which is off."
                        : $"{m.Name} needs the mod '{requirement.Id}'{(requirement.Range is null ? "" : " " + requirement.Range)}, which is not in your list. Ask whoever gave you {m.Name} for it.", m.Id);
                else if (requirement.Range is { } range && !range.Allows(needed.Manifest.Version))
                    Block($"{m.Name} needs {needed.Manifest.Name} {range}; you have {needed.Manifest.Version}.", m.Id, needed.Id);
            }
            foreach (var conflict in m.Conflicts)
                if (byId.TryGetValue(conflict, out var other)) Block($"{m.Name} and {other.Manifest.Name} can't be on together.", m.Id, other.Id);
            if (m.Game.TestedBuilds.Count > 0 && !string.IsNullOrEmpty(ctx.BuildId) && !m.Game.TestedBuilds.Contains(ctx.BuildId))
                Warn($"{m.Name} was tested with build {string.Join(", ", m.Game.TestedBuilds)} of the game; yours is {ctx.BuildId}. It may still work.", m.Id);
        }

        // ---- what each mod wants, file by file
        var chains = new Dictionary<string, Chain>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, (string Value, List<string> Owners)>(StringComparer.OrdinalIgnoreCase);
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
                                Block($"{mod.Manifest.Name}: the copy of the file '{copy.From}' needs a file name to copy to.", mod.Id);
                                continue;
                            }
                            ChainOf(relative.Length == 0 ? copy.To : copy.To.Combine(relative)).Steps.Add(new Put(mod, file, copy.Mode));
                        }
                        break;
                    case RemoveOp remove:
                        ChainOf(remove.File).Steps.Add(new Rem(mod));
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
                    case DllOverrideOp dlls when ctx.Platform == "proton":
                        foreach (var (dll, value) in dlls.Dlls)
                        {
                            if (!overrides.TryGetValue(dll, out var have)) overrides[dll] = (value, [mod.Id]);
                            else if (have.Value == value) have.Owners.Add(mod.Id);
                            else Block($"{mod.Manifest.Name} and {byId[have.Owners[0]].Manifest.Name} want different Wine settings for {dll}.dll.", mod.Id, have.Owners[0]);
                        }
                        break;
                }
            }
        }

        // ---- file by file: what is there, what should be there, what to do about it
        foreach (var key in chains.Keys.Union(state.Files.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            var chain = chains.GetValueOrDefault(key);
            var entry = state.Files.GetValueOrDefault(key);
            var involved = chain?.Steps.Select(s => s.Mod.Id).Distinct().ToArray() ?? [];
            // an existing record keeps its spelling of the path; a new file takes the mod's
            var target = entry is not null ? new TargetPath(entry.Root, entry.Rel) : chain!.Target;
            string abs;
            try
            {
                abs = ctx.Resolve(target);
            }
            catch (GdimmException e)
            {
                if (chain is not null) Block(e.Message, involved);
                continue;
            }
            var disk = hashes.Of(abs);
            var diskSha = disk?.Sha ?? "";
            var recorded = entry;

            // has something else changed the file since the last Apply?
            if (entry is not null && !entry.Config && diskSha != entry.DeployedSha)
            {
                if (entry.Original is { } known && diskSha == known.Sha256)
                    plan.Notes.Add($"{entry.Shown} is the game's own file again (Steam's \"Verify integrity\" does that).");
                else if (entry.Original is null && disk is null)
                    plan.Notes.Add($"{entry.Shown} is gone. Something outside GDIMM deleted it; antivirus programs do that to mod files.");
                else
                {
                    plan.Notes.Add($"{entry.Shown} was changed outside GDIMM (a game update?). The file as it is now counts as the game's own from here on.");
                    entry = entry with { Original = disk is null ? null : new OriginalInfo(disk.Value.Sha, disk.Value.Size) };
                }
            }
            if (entry is not null && entry.Config && disk is not null && diskSha != entry.DeployedSha) entry = entry with { Customized = true };

            Content original;
            if (entry is null) original = disk is null ? new Absent() : new OnDisk(abs, disk.Value.Sha, disk.Value.Size);
            else if (entry.Original is null) original = new Absent();
            else if (diskSha == entry.Original.Sha256) original = new OnDisk(abs, entry.Original.Sha256, entry.Original.Size);
            else
            {
                original = new InBackup(entry.Original.Sha256, entry.Original.Size);
                if (!File.Exists(GameState.BackupFile(ctx, entry.Original.Sha256)))
                {
                    Block($"The saved original of {entry.Shown} is missing from the game's .gdimm folder. Use Steam's \"Verify integrity of game files\", then Apply again.", [.. entry.Owners]);
                    continue;
                }
            }
            var originalInfo = original switch
            {
                OnDisk d => new OriginalInfo(d.Sha, d.Size),
                InBackup b => new OriginalInfo(b.Sha, b.Size),
                _ => null,
            };

            // ---- what the mods make of it
            var current = original;
            var owners = new List<string>();
            var config = false;
            var patched = false;
            string? putSha = null;
            EnabledMod? putBy = null;
            var changedBy = new List<EnabledMod>();
            var failed = false;
            foreach (var step in chain?.Steps ?? [])
            {
                var mod = step.Mod;
                try
                {
                    switch (step)
                    {
                        case Put put:
                            if (putBy is not null && putBy.Id != mod.Id)
                            {
                                if (put.File.Sha256 == putSha && changedBy.Count == 0)
                                {
                                    if (!owners.Contains(mod.Id)) owners.Add(mod.Id);      // the same file from two mods: shared
                                    continue;
                                }
                                throw new Clash($"{mod.Manifest.Name} and {putBy.Manifest.Name} both install {target}, with different contents.", putBy);
                            }
                            if (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } patcher)
                                throw new Clash($"{mod.Manifest.Name} replaces {target}, which {patcher.Manifest.Name} changes.", patcher);
                            if (put.Mode == CopyMode.New && entry is null && disk is not null)
                                throw new GdimmException($"{mod.Manifest.Name} adds {target}, but the game already has a file there.");
                            config |= put.Mode == CopyMode.Config;
                            // a file the player may edit: theirs wins over the mod's, once it differs from what was installed
                            var keepTheirs = put.Mode == CopyMode.Config && disk is not null && (entry is null || entry.Customized);
                            current = keepTheirs ? new OnDisk(abs, disk!.Value.Sha, disk.Value.Size) : new InPackage(mod.Package, put.File);
                            putSha = put.File.Sha256;
                            putBy = mod;
                            break;
                        case Rem:
                            if (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } user)
                                throw new Clash($"{mod.Manifest.Name} removes {target}, which {user.Manifest.Name} changes.", user);
                            current = new Absent();
                            break;
                        case Xform transform:
                            if (current is Absent && transform.Op is IniOp) current = new InMemory([], Hashing.Sha256([]));      // settings for a file that isn't there yet: it is made
                            if (current is Absent)
                                throw new GdimmException($"{mod.Manifest.Name} changes {target}, but the game has no such file.");
                            if (transform.Op is PatchOp { Expect.Count: > 0 } expecting && putBy is null && changedBy.Count == 0 && originalInfo is not null &&
                                !expecting.Expect.Contains(originalInfo.Sha256))
                                throw new GdimmException($"{mod.Manifest.Name} was made for a different version of {target.Rel.Split('/')[^1]}. Use Steam's \"Verify integrity of game files\"; if this message stays, the mod doesn't support your version of the game.");
                            var input = Materialize(current, ctx);
                            byte[] output;
                            try
                            {
                                output = Transform(transform, input, target.ToString());
                            }
                            catch (GdimmException e) when (changedBy.FirstOrDefault(c => c.Id != mod.Id) is { } earlier)
                            {
                                throw new Clash($"{mod.Manifest.Name} and {earlier.Manifest.Name} can't both change {target}: {e.Message}", earlier);
                            }
                            current = new InMemory(output, Hashing.Sha256(output));
                            patched = true;
                            changedBy.Add(mod);
                            break;
                    }
                    if (!owners.Contains(mod.Id)) owners.Add(mod.Id);
                }
                catch (Clash clash)
                {
                    Block(clash.Message, mod.Id, clash.Other.Id);
                    failed = true;
                    break;
                }
                catch (GdimmException e)
                {
                    Block(e.Message.StartsWith(mod.Manifest.Name, StringComparison.Ordinal) ? e.Message : $"{mod.Manifest.Name}: {e.Message}", mod.Id);
                    failed = true;
                    break;
                }
            }
            if (failed) continue;

            var wantedSha = ShaOf(current);
            var wantsOriginal = chain is null || wantedSha == (originalInfo?.Sha256 ?? "");
            if (wantsOriginal)
            {
                if (recorded is null) continue;      // the mod's file is what the game has anyway: nothing to do, nothing to remember
                if (recorded.Config && recorded.Original is null && disk is not null && entry!.Customized && chain is null)
                {
                    plan.EntryUpdates[key] = null;
                    plan.Changes.Add(new Change(ChangeKind.Keep, recorded.Shown, "you changed this file, so it stays"));
                }
                else if (diskSha == (originalInfo?.Sha256 ?? "")) plan.EntryUpdates[key] = null;
                else
                {
                    plan.Actions.Add(new FileAction(key, abs, target, original, null, null));
                    plan.Changes.Add(original is Absent
                        ? new Change(ChangeKind.Delete, recorded.Shown, "")
                        : new Change(ChangeKind.Restore, recorded.Shown, "the game's own file"));
                }
                continue;
            }

            var keptTheirs = current is OnDisk;      // only a player-edited config gets here still on disk
            var newEntry = new FileEntry
            {
                Root = target.Root, Rel = Path.GetRelativePath(ctx.RootDir(target.Root, out _)!, abs).Replace('\\', '/'),
                Original = originalInfo,
                DeployedSha = keptTheirs ? recorded?.DeployedSha ?? wantedSha : wantedSha,
                DeployedSize = keptTheirs ? recorded?.DeployedSize ?? SizeOf(current) : SizeOf(current),
                Owners = owners, Config = config, Customized = entry?.Customized ?? false,
            };
            if (diskSha == wantedSha)
            {
                if (!newEntry.SameAs(recorded)) plan.EntryUpdates[key] = newEntry;
                continue;
            }
            var names = string.Join(", ", owners.Select(o => byId[o].Manifest.Name));
            plan.Actions.Add(new FileAction(key, abs, target, current, newEntry, original is OnDisk ? originalInfo : null));
            plan.Changes.Add(new Change(
                current is Absent ? ChangeKind.Delete : recorded is not null && diskSha == recorded.DeployedSha ? ChangeKind.Update :
                disk is null ? ChangeKind.Add : patched && putBy is null ? ChangeKind.Patch : ChangeKind.Replace,
                newEntry.Shown, names));
        }

        PlanOverrides(ctx, state, plan, overrides, byId);
        return plan;
    }

    sealed class Clash(string message, EnabledMod other) : Exception(message)
    {
        public EnabledMod Other { get; } = other;
    }

    static void PlanOverrides(GameContext ctx, GameState state, Plan plan, Dictionary<string, (string Value, List<string> Owners)> wanted, Dictionary<string, EnabledMod> byId)
    {
        if (wanted.Count == 0 && state.Overrides.Count == 0) return;
        var userReg = ctx.PrefixDir is null ? null : Path.Combine(ctx.PrefixDir, "user.reg");
        if (userReg is null || !File.Exists(userReg))
        {
            if (wanted.Count > 0)
                plan.Problems.Add(new Problem(Severity.Blocking,
                    ctx.Game.SteamAppId is null || ctx.BuildId is null
                        ? $"{byId[wanted.First().Value.Owners[0]].Manifest.Name} needs a Wine setting, and GDIMM doesn't know which Wine or Proton prefix {ctx.Game.Name} runs in. Choose it (the folder with drive_c and user.reg)."
                        : $"{byId[wanted.First().Value.Owners[0]].Manifest.Name} needs a Proton setting, and {ctx.Game.Name} has no Proton folder yet. Start the game once from Steam, close it, then Apply.",
                    [.. wanted.SelectMany(w => w.Value.Owners).Distinct()]));
            return;
        }
        var now = WineReg.Read(userReg);
        foreach (var (dll, (value, owners)) in wanted)
        {
            var known = state.Overrides.GetValueOrDefault(dll);
            var previous = known is not null ? known.Previous : now.GetValueOrDefault(dll);
            plan.NewOverrides[dll] = new OverrideEntry(dll, previous, value, owners);
            if (now.GetValueOrDefault(dll) == value) continue;
            plan.OverrideEdits.Add((dll, value));
            plan.Changes.Add(new Change(ChangeKind.Setting, $"Wine: use the game folder's {dll}.dll", string.Join(", ", owners.Select(o => byId[o].Manifest.Name))));
        }
        foreach (var known in state.Overrides.Values)
        {
            if (wanted.ContainsKey(known.Dll)) continue;
            if (now.GetValueOrDefault(known.Dll) != known.Value) continue;      // changed by hand since: leave it
            plan.OverrideEdits.Add((known.Dll, known.Previous));
            plan.Changes.Add(new Change(ChangeKind.Setting, $"Wine: {known.Dll}.dll as before", ""));
        }
        if (!plan.NewOverrides.Keys.OrderBy(k => k).SequenceEqual(state.Overrides.Keys.OrderBy(k => k), StringComparer.OrdinalIgnoreCase)) plan.AppliedChanged = true;
    }

    static byte[] Transform(Xform step, byte[] input, string shown)
    {
        switch (step.Op)
        {
            case PatchOp patch:
                var copy = (byte[])input.Clone();
                BytePatcher.Apply(copy, patch, shown);
                return copy;
            case DeltaOp delta:
                var data = step.Mod.Package.ReadFile(delta.Patch);
                var header = Delta.ReadHeader(data);
                if (Hashing.Sha256(input) == header.TargetSha256) return input;       // already the result
                if (input.Length != header.SourceSize || Hashing.Sha256(input) != header.SourceSha256)
                    throw new GdimmException($"{shown} is not the version this mod was made for. Use Steam's \"Verify integrity of game files\"; if this message stays, the mod doesn't support your version of the game.");
                return Delta.Apply(input, data);
            case IniOp ini:
                return IniEditor.Apply(input, ini.Set.Select(s => (s.Section, s.Key, Render(s.Value, step.Mod))));
            default:
                throw new InvalidOperationException();
        }
    }

    internal static byte[] Materialize(Content content, GameContext ctx) => content switch
    {
        OnDisk d => File.ReadAllBytes(d.Path),
        InBackup b => File.ReadAllBytes(GameState.BackupFile(ctx, b.Sha)),
        InPackage p => p.Package.ReadFile(p.File.Path),
        InMemory m => m.Data,
        _ => throw new InvalidOperationException(),
    };

    internal static string ShaOf(Content content) => content switch
    {
        OnDisk d => d.Sha, InBackup b => b.Sha, InPackage p => p.File.Sha256, InMemory m => m.Sha, _ => "",
    };

    internal static long SizeOf(Content content) => content switch
    {
        OnDisk d => d.Size, InBackup b => b.Size, InPackage p => p.File.Size, InMemory m => m.Data.Length, _ => 0,
    };
}
