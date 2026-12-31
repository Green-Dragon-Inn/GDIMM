namespace Gdimm.Core;

/// <summary>What was contested: a whole file, a setting in an ini file, an entry of an archive, or a file that is given to a plugin.</summary>
enum Slot { File, Setting, Entry, Gift }

enum Reason { Needs, Contains, Declared, Ranked }

/// <summary>One thing that several mods brought differently, and one of the mods whose own was left out for it.</summary>
/// <param name="Place">the file it is about, by its key; for a gift, the plugin's builder</param>
/// <param name="Part">an entry as AppliedMod.LeftOut has it, or the name of a gift: as the loser spells it</param>
/// <param name="Main">false for a mod that brings the same as the winner and also wins: the player is told about one of them</param>
sealed record Win(EnabledMod Winner, EnabledMod Loser, Reason Why, Slot Slot, string Place, string Part, string Shown, bool Main);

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
            // who brings the winner's value too has to be settled with the losers as well, whichever way
            if (others.Any(same => !Differ(w, same) && losers.Any(l => !Decided(same, l)))) continue;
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
                if (w == Winner || !Differ(w, Winner) && _beats[w, l] is not null)
                    yield return new Win(_all[w].Mod, _all[l].Mod, _beats[w, l] ?? Reason.Ranked, slot, place, part?.Invoke(l) ?? "", shown, w == Winner);
    }

    /// <summary>One sentence or two for each pair of mods, however many files it is about.</summary>
    public static IEnumerable<SettledPair> Pairs(IEnumerable<Win> wins)
    {
        foreach (var pair in wins.Where(w => w.Main).GroupBy(w => (Winner: w.Winner.Id, Loser: w.Loser.Id, w.Why)))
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
            yield return new SettledPair(pair.Key.Winner, pair.Key.Loser,
                $"{why}: its own is used and {loser}'s is left out for {string.Join(" and ", things)} ({string.Join(", ", all.Take(3))}{(all.Count > 3 ? ", …" : "")}).");
        }
    }
}
