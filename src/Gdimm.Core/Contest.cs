namespace Gdimm.Core;

/// <summary>What was contested: a whole file, a setting in an ini file, an entry of an archive, or a file that is given to a plugin.</summary>
enum Slot { File, Setting, Entry, Gift }

enum Reason { Needs, Contains, Declared, Ranked }

/// <summary>One thing that several mods brought differently, and one of the mods whose own was left out for it.</summary>
/// <param name="Place">the file it is about, by its key; for a gift, the plugin's builder</param>
/// <param name="Part">an entry as AppliedMod.LeftOut has it, or the name of a gift: as the loser spells it</param>
/// <param name="Main">false for a mod that brings the same as the winner and also wins: the player is told about one of them</param>
/// <param name="Through">for such a mod, when nothing puts it over the loser itself: the mod that carried what both bring</param>
sealed record Win(EnabledMod Winner, EnabledMod Loser, Reason Why, Slot Slot, string Place, string Part, string Shown, bool Main, EnabledMod? Through = null);

/// <summary>One answer to "whose is used?": ranked above all of Over (Manager.RankOver), this mod's own is used for the thing that was asked about.</summary>
public sealed record UseChoice(string ModId, string Name, IReadOnlyList<string> Over);

/// <summary>What the ranking settles now: for these things, whose is used (the one that decided it first, then mods that bring the same) and whose are left out.</summary>
/// <param name="OwnStays">the player's own file is there and stays, so no mod's is used</param>
public sealed record SettledThing(IReadOnlyList<string> Things, IReadOnlyList<string> Used, IReadOnlyList<string> LeftOut, bool OwnStays);

/// <summary>What came of all the contests between two mods.</summary>
public sealed record SettledPair(string WinnerId, string LoserId, string Note);

/// <summary>
/// Who wins when several mods bring a whole value for the same thing: the player's ranking says so for the mods that are
/// in it, else a mod's own "overrides". Nothing else decides: two mods that neither covers can't be on together.
/// </summary>
sealed class Ranking
{
    readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
    readonly IReadOnlyDictionary<string, EnabledMod> _mods;

    public Ranking(IReadOnlyList<string> highestFirst, IReadOnlyDictionary<string, EnabledMod> mods)
    {
        foreach (var id in highestFirst) _places.TryAdd(id, _places.Count);
        _mods = mods;
    }

    /// <summary>The ranking as it would be with a mod above all of these others.</summary>
    public Ranking With(EnabledMod winner, IEnumerable<EnabledMod> losers) =>
        new(Raise([.. _places.OrderBy(p => p.Value).Select(p => p.Key)], winner.Id, [.. losers.Select(l => l.Id)]), _mods);

    /// <summary>
    /// Puts a mod above all of some others, and no higher than that. Those that weren't in the list come below the ones that
    /// were: nobody has said yet that they win over anything.
    /// </summary>
    public static List<string> Raise(IReadOnlyList<string> highestFirst, string winner, IReadOnlyList<string> losers)
    {
        var ids = highestFirst.ToList();
        var highest = ids.FindIndex(losers.Contains);
        var at = ids.IndexOf(winner);
        if (at < 0) ids.Insert(highest < 0 ? ids.Count : highest, winner);
        else if (highest >= 0 && highest < at)
        {
            ids.RemoveAt(at);
            ids.Insert(highest, winner);
        }
        var below = ids.FindLastIndex(losers.Contains);
        ids.InsertRange((below < 0 ? ids.IndexOf(winner) : below) + 1, losers.Where(l => !ids.Contains(l)).Distinct().ToList());
        return ids;
    }

    /// <summary>
    /// The mods that Raise takes the winner past without anybody having named them: they stood above it and weren't asked about.
    /// What was chosen between it and them before is turned round by that, which one list can't avoid and has to be said.
    /// </summary>
    public static List<string> Passed(IReadOnlyList<string> highestFirst, string winner, IReadOnlyList<string> losers)
    {
        var was = highestFirst.ToList().IndexOf(winner);
        if (was < 0) return [];
        var now = Raise(highestFirst, winner, losers);
        return [.. highestFirst.Take(was).Where(id => !losers.Contains(id) && now.IndexOf(id) > now.IndexOf(winner))];
    }

    public int PlaceOf(EnabledMod mod) => _places.GetValueOrDefault(mod.Id, int.MaxValue);
    public bool Has(EnabledMod mod) => _places.ContainsKey(mod.Id);

    public Reason? Beats(EnabledMod a, EnabledMod b)
    {
        if (Has(a) && Has(b)) return PlaceOf(a) < PlaceOf(b) ? Reason.Ranked : null;
        return a.Manifest.Overrides.Contains(b.Id) && !b.Manifest.Overrides.Contains(a.Id) ? Reason.Declared : null;
    }

    /// <summary>Whether a mod needs another one, directly or through others.</summary>
    public bool Needs(EnabledMod mod, string id) => Needs(mod, id, []);

    bool Needs(EnabledMod mod, string id, HashSet<string> seen) =>
        seen.Add(mod.Id) && mod.Manifest.Requires.Any(q => q.Id == id || _mods.TryGetValue(q.Id, out var needed) && Needs(needed, id, seen));
}

/// <summary>One thing that can only have one value, and the mods that bring one for it, in the order of the mods.</summary>
sealed class Contest
{
    readonly IReadOnlyList<(EnabledMod Mod, string Value)> _all;
    readonly Reason?[,] _beats;

    /// <summary>The one whose value is used; -1 when that isn't decided.</summary>
    public int Winner { get; } = -1;
    /// <summary>When it isn't decided: two of them that the player could decide between.</summary>
    public (int Later, int Earlier) Open { get; }

    /// <param name="contains">an archive entry that says it has the other one in it: stronger than the ranking</param>
    /// <param name="needs">for ini values, a mod's own values come after those of a mod it needs: weaker than anything else</param>
    public Contest(IReadOnlyList<(EnabledMod Mod, string Value)> all, Ranking ranking, Func<int, int, bool>? contains = null, bool needs = false)
    {
        _all = all;
        var n = all.Count;
        _beats = new Reason?[n, n];
        for (var a = 0; a < n; a++)
            for (var b = a + 1; b < n; b++)
            {
                if (!Differ(a, b)) continue;
                var (one, other) = (contains?.Invoke(a, b) == true, contains?.Invoke(b, a) == true);
                if (one != other) (_beats[a, b], _beats[b, a]) = (one ? Reason.Contains : null, other ? Reason.Contains : null);
                else (_beats[a, b], _beats[b, a]) = (ranking.Beats(all[a].Mod, all[b].Mod), ranking.Beats(all[b].Mod, all[a].Mod));
                if (!needs || Decided(a, b)) continue;
                if (ranking.Needs(all[b].Mod, all[a].Mod.Id)) _beats[b, a] = Reason.Needs;
                else if (ranking.Needs(all[a].Mod, all[b].Mod.Id)) _beats[a, b] = Reason.Needs;
            }

        var others = Enumerable.Range(0, n).ToList();
        bool Strong(int a, int b) => _beats[a, b] is Reason.Ranked or Reason.Declared;
        foreach (var w in others.OrderBy(i => ranking.PlaceOf(all[i].Mod)))
        {
            var losers = others.Where(l => Differ(w, l)).ToList();
            if (losers.Any(l => _beats[w, l] is null)) continue;
            // it is the value that is used, so who brings the same loses nothing and needn't be settled with the losers, when it
            // is the ranking or an "overrides" that beats them. Else it has to be, whichever way
            if (others.Any(same => !Differ(w, same) && losers.Any(l => !Strong(w, l) && !Decided(same, l)))) continue;
            // two that both lose needn't be settled with each other, when it is the ranking or an "overrides" that beats both
            if (losers.Any(l => losers.Any(m => Differ(l, m) && !Decided(l, m) && !(Strong(w, l) && Strong(w, m))))) continue;
            Winner = w;
            return;
        }
        // mods in the ranking that contain each other's entries in a circle: the ranking has the last word
        if (all.All(c => ranking.Has(c.Mod)))
        {
            Winner = others.MinBy(i => ranking.PlaceOf(all[i].Mod));
            return;
        }
        var pairs = others.SelectMany(later => Enumerable.Range(0, later).Where(earlier => Differ(later, earlier)).Select(earlier => (later, earlier))).ToList();
        Open = pairs.Any(p => !Decided(p.later, p.earlier)) ? pairs.First(p => !Decided(p.later, p.earlier))
            : pairs.First(p => !ranking.Has(all[p.later].Mod) || !ranking.Has(all[p.earlier].Mod));      // they beat each other in a circle
    }

    bool Decided(int a, int b) => _beats[a, b] is not null || _beats[b, a] is not null;
    bool Differ(int a, int b) => _all[a].Value != _all[b].Value;

    /// <summary>The ones whose own is left out.</summary>
    public IEnumerable<int> Losers => Enumerable.Range(0, _all.Count).Where(l => Differ(Winner, l));

    /// <summary>Who won over whom, for the record.</summary>
    /// <param name="part">a loser's own name for the thing</param>
    public IEnumerable<Win> Wins(Slot slot, string place, string shown, Func<int, string>? part = null)
    {
        foreach (var l in Losers)
            for (var w = 0; w < _all.Count; w++)
                if (w == Winner || !Differ(w, Winner))
                    yield return new Win(_all[w].Mod, _all[l].Mod, _beats[w, l] ?? Reason.Ranked, slot, place, part?.Invoke(l) ?? "", shown, w == Winner,
                        w == Winner || _beats[w, l] is not null ? null : _all[Winner].Mod);
    }

    /// <summary>Which of them the player can choose, so that it is what is used: tried out with the ranking as the choice would make it.</summary>
    /// <param name="canLose">whether a mod's own can be left out</param>
    public static IReadOnlyList<UseChoice> Choices(IReadOnlyList<(EnabledMod Mod, string Value)> all, Ranking ranking, Func<int, int, bool>? contains = null, bool needs = false, Func<EnabledMod, bool>? canLose = null)
    {
        var choices = new List<UseChoice>();
        foreach (var (mod, value) in all)
        {
            var over = all.Where(o => o.Value != value).Select(o => o.Mod).ToList();
            if (canLose is not null && !over.All(canLose)) continue;
            var then = new Contest(all, ranking.With(mod, over), contains, needs);
            if (then.Winner >= 0 && all[then.Winner].Value == value) choices.Add(new UseChoice(mod.Id, mod.Manifest.Name, [.. over.Select(o => o.Id)]));
        }
        return choices;
    }

    /// <summary>The mods a question names: the two it is between, or all of them when they are more.</summary>
    public static IReadOnlyList<EnabledMod> Named(IReadOnlyList<(EnabledMod Mod, string Value)> all, int later, int earlier) =>
        all.Count == 2 ? [all[later].Mod, all[earlier].Mod] : [.. all.Select(a => a.Mod)];

    /// <summary>"A and B both install the same files", "A, B and C install the same files".</summary>
    public static string Say(IReadOnlyList<EnabledMod> mods, string what) =>
        $"{PlanReport.Names([.. mods.Select(m => m.Manifest.Name)])} {(mods.Count == 2 ? "both " : "")}{what}";

    /// <summary>One sentence or two for each pair of mods, however many files it is about.</summary>
    /// <param name="ownStays">the files where the player's own stays, whatever the mods bring</param>
    public static IEnumerable<SettledPair> Pairs(IReadOnlyList<Win> wins, IReadOnlySet<string> ownStays)
    {
        var same = SameAs(wins);
        foreach (var pair in wins.Where(w => w.Main).GroupBy(w => (Winner: w.Winner.Id, Loser: w.Loser.Id, w.Why, Same: string.Join('\n', same[(w.Slot, w.Place, w.Shown)]), Stays: w.Slot == Slot.File && ownStays.Contains(w.Place))))
        {
            var (winner, loser) = (pair.First().Winner.Manifest.Name, pair.First().Loser.Manifest.Name);
            var why = pair.Key.Why switch
            {
                Reason.Ranked => $"{winner} is above {loser} in the mod priority",
                Reason.Declared => $"{winner} is made to go over {loser}",
                Reason.Contains => $"{winner} contains {loser}'s changes",
                _ => $"{winner} needs {loser}",
            };
            var things = pair.GroupBy(w => w.Slot switch { Slot.Setting => "setting", Slot.Entry => "archive entry", _ => "file" })
                .Select(g => g.Count() == 1 ? "1 " + g.Key : $"{g.Count()} {g.Key.Replace("entry", "entrie")}s");
            var all = pair.Select(w => w.Shown.Replace("{game}/", "", StringComparison.Ordinal)).ToList();
            var too = pair.Key.Same.Length == 0 ? [] : pair.Key.Same.Split('\n');
            var where = $"{string.Join(" and ", things)} ({string.Join(", ", all.Take(3))}{(all.Count > 3 ? ", …" : "")})";
            yield return new SettledPair(pair.Key.Winner, pair.Key.Loser, pair.Key.Stays
                ? $"{why}, but your own file is there and stays as it is: no mod's is used for {where}."
                : $"{why}: its own{(too.Length == 0 ? "" : $", which {PlanReport.Names(too)} {(too.Length == 1 ? "brings" : "bring")} too,")} is used and {loser}'s is left out for {where}.");
        }
    }

    /// <summary>The names of the mods that bring what won without having decided it, for each thing.</summary>
    static ILookup<(Slot, string, string), string> SameAs(IEnumerable<Win> wins) =>
        wins.Where(w => !w.Main).Select(w => (Thing: (w.Slot, w.Place, w.Shown), w.Winner.Manifest.Name)).Distinct().ToLookup(x => x.Thing, x => x.Name);

    /// <summary>What the ranking decides now, thing by thing; things with the same mods are together.</summary>
    public static IEnumerable<SettledThing> ByThing(IReadOnlyList<Win> wins, IReadOnlySet<string> ownStays)
    {
        var same = SameAs(wins);
        return wins.Where(w => w.Main).GroupBy(w => (w.Slot, w.Place, w.Shown)).Where(g => g.Any(w => w.Why == Reason.Ranked))
            .Select(g => (Thing: g.Key.Shown.Replace("{game}/", "", StringComparison.Ordinal), Used: (string[])[g.First().Winner.Manifest.Name, .. same[g.Key]],
                LeftOut: g.Select(w => w.Loser.Manifest.Name).ToArray(), Stays: g.Key.Slot == Slot.File && ownStays.Contains(g.Key.Place)))
            .GroupBy(t => (string.Join('\n', t.Used), string.Join('\n', t.LeftOut), t.Stays))
            .Select(g => new SettledThing([.. g.Select(t => t.Thing)], g.First().Used, g.First().LeftOut, g.Key.Stays));
    }
}
