using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>What a mod.json says about a named order ("orders"). null: it doesn't say.</summary>
/// <param name="LastWins">whether the game uses the last file by name, or the first, when two have the same thing in them</param>
/// <param name="Width">how many digits a number in a file's name has</param>
public sealed record OrderRules(bool? LastWins, int? Width)
{
    public const bool UsuallyLastWins = true;
    public const int UsualWidth = 3, MostWidth = 6;
}

/// <summary>A mod's place in the order of a game's mods.</summary>
/// <param name="Why">why it comes after the one before it; null for the first</param>
/// <param name="Settled">false when nothing says which of the two comes first</param>
public sealed record OrderPlace(string ModId, string Name, string? Why, bool Settled);

/// <summary>Where the order is written into the game: a list file, or the numbers in the names of files.</summary>
/// <param name="What">"~mods" for a named order, "{game}/plugins.txt" for a list</param>
/// <param name="Mods">the mods as they stand there, each with its number (empty in a list)</param>
/// <param name="LastWins">what the order's rules say; null for a list: nobody says how the game reads it</param>
/// <param name="Arranged">the list was put into another order by the player or the game, and stays like that</param>
public sealed record WrittenOrder(string What, IReadOnlyList<(string Number, string Name)> Mods, bool? LastWins, bool Arranged);

/// <summary>The order of a game's mods for whoever wants to see it.</summary>
/// <param name="Overruled">where the mods themselves want it otherwise than the player's ranking has it</param>
public sealed record GameOrder(IReadOnlyList<OrderPlace> Mods, IReadOnlyList<WrittenOrder> Written, IReadOnlyList<string> Overruled);

/// <summary>
/// The one order of a game's mods, for everything the game itself reads in an order.
/// <para>
/// First is loaded first, and is the weakest: a mod further down has the last word over those before it. So what a mod needs
/// comes before it, "load_after" means "I go over that one", and the player's ranking, which has the highest first, is read from
/// its end: the highest comes last. Where the game uses the first one it finds, whoever writes the order down turns it round,
/// and nobody else has to think of it.
/// </para>
/// <para>
/// What counts, the stronger first: "requires"; "load_after" and "load_before"; the ranking, for two mods that are both in it. Where none of
/// them says anything, the two are tied, and each place the order is written to has its own way to put tied mods in a row.
/// </para>
/// </summary>
sealed class LoadOrder
{
    /// <summary>The first manager that knows "load_after", "load_before", "orders" and a copy step's "order".</summary>
    public const string Since = "0.9.5";
    /// <summary>Stands for the mod's number in the "to" of a copy step.</summary>
    public const string Token = "{order}";

    readonly List<EnabledMod> _mods;
    readonly Dictionary<string, int> _at;
    readonly Ranking _ranking;
    readonly bool[,] _needs;      // [a, b]: a needs b, directly or through others
    readonly bool[,] _after;      // [a, b]: a comes after b, for whatever reason
    readonly List<List<int>> _circles = [];

    /// <param name="highestFirst">the player's ranking</param>
    public LoadOrder(IEnumerable<EnabledMod> mods, IReadOnlyList<string> highestFirst)
    {
        // tied mods: those that everyone needs first, so that a friend's local mod doesn't come between them
        _mods = [.. mods.OrderBy(m => m.Manifest.Multiplayer == Multiplayer.Everyone ? 0 : 1).ThenBy(m => m.Id, StringComparer.Ordinal)];
        _at = Enumerable.Range(0, _mods.Count).ToDictionary(i => _mods[i].Id, StringComparer.Ordinal);
        _ranking = new Ranking(highestFirst, _mods.ToDictionary(m => m.Id, StringComparer.Ordinal));
        _needs = Reach(Needed);
        if (!_mods.Any(m => m.Manifest.LoadAfter.Count + m.Manifest.LoadBefore.Count > 0)) _after = (bool[,])_needs.Clone();
        else
        {
            _after = Reach(Before);
            FindCircles();
        }
        // the ranking last, pair by pair, the closest ones first: a pair that the mods themselves have the other way round is passed over
        var ranked = Enumerable.Range(0, _mods.Count).Where(i => _ranking.Has(_mods[i])).OrderBy(i => _ranking.PlaceOf(_mods[i])).ToList();
        for (var apart = 1; apart < ranked.Count; apart++)
            for (var i = 0; i + apart < ranked.Count; i++)
                if (!_after[ranked[i], ranked[i + apart]] && !_after[ranked[i + apart], ranked[i]]) Put(ranked[i], ranked[i + apart]);
    }

    IEnumerable<int> Indexes(IEnumerable<string> ids) => ids.Where(_at.ContainsKey).Select(id => _at[id]);
    IEnumerable<int> Needed(int mod) => Indexes(_mods[mod].Manifest.Requires.Select(r => r.Id));
    /// <summary>Those that a mod comes after because one of the two says so.</summary>
    IEnumerable<int> Said(int mod) => Indexes(_mods[mod].Manifest.LoadAfter)
        .Concat(Enumerable.Range(0, _mods.Count).Where(o => _mods[o].Manifest.LoadBefore.Contains(_mods[mod].Id))).Where(o => o != mod).Distinct();
    IEnumerable<int> Before(int mod) => Needed(mod).Concat(Said(mod)).Distinct();

    bool[,] Reach(Func<int, IEnumerable<int>> next)
    {
        var reach = new bool[_mods.Count, _mods.Count];
        var direct = Enumerable.Range(0, _mods.Count).Select(i => next(i).ToList()).ToList();
        for (var from = 0; from < _mods.Count; from++)
        {
            var open = new Stack<int>(direct[from]);
            while (open.TryPop(out var at))
            {
                if (reach[from, at]) continue;
                reach[from, at] = true;
                foreach (var further in direct[at]) open.Push(further);
            }
        }
        return reach;
    }

    /// <summary>One comes after another from here on, and with it all that comes after the one and before the other.</summary>
    void Put(int later, int earlier)
    {
        for (var a = 0; a < _mods.Count; a++)
        {
            if (a != later && !_after[a, later]) continue;
            for (var b = 0; b < _mods.Count; b++)
                if (b == earlier || _after[earlier, b]) _after[a, b] = true;
        }
    }

    /// <summary>
    /// Mods that each have to come after the other. Two that need each other are none: they say that they belong together and
    /// nothing about an order, and were always allowed.
    /// </summary>
    void FindCircles()
    {
        var done = new HashSet<int>();
        for (var mod = 0; mod < _mods.Count; mod++)
        {
            if (!_after[mod, mod] || done.Contains(mod)) continue;
            var together = Enumerable.Range(0, _mods.Count).Where(o => _after[mod, o] && _after[o, mod]).ToList();
            done.UnionWith(together);
            foreach (var later in together)
            {
                if (Said(later).Where(together.Contains).Cast<int?>().FirstOrDefault() is not { } earlier) continue;
                _circles.Add([later, .. Way(earlier, later, Before)]);      // it ends with the one it begins with
                break;
            }
        }
    }

    /// <summary>The shortest way from one mod to another that comes before it, both of them in it.</summary>
    static List<int> Way(int from, int to, Func<int, IEnumerable<int>> next)
    {
        var cameFrom = new Dictionary<int, int> { [from] = from };
        var open = new Queue<int>([from]);
        while (open.TryDequeue(out var at) && at != to)
            foreach (var further in next(at))
                if (cameFrom.TryAdd(further, at)) open.Enqueue(further);
        var way = new List<int> { to };
        while (way[^1] != from) way.Add(cameFrom[way[^1]]);
        way.Reverse();
        return way;
    }

    /// <summary>What is wrong with what the mods say about their order.</summary>
    public IEnumerable<Problem> Problems()
    {
        foreach (var circle in _circles)
        {
            var names = circle.Select(i => _mods[i].Manifest.Name).ToList();
            yield return new Problem(Severity.Blocking, $"{PlanReport.Names([.. names.SkipLast(1)])} can't be put into one order: {string.Join(", ", names.Zip(names.Skip(1), (later, earlier) => $"{later} has to be loaded after {earlier}"))}.",
                [.. circle.SkipLast(1).Select(i => _mods[i].Id)], ProblemKind.Conflict) { Fix = "Switch one of them off. Their makers have to agree on what they say in \"load_after\" and \"load_before\"." };
        }
        foreach (var name in _mods.SelectMany(m => m.Manifest.Orders.Keys).Distinct().Order(StringComparer.Ordinal))
        {
            var said = _mods.Where(m => m.Manifest.Orders.ContainsKey(name)).Select(m => (Mod: m, Rules: m.Manifest.Orders[name])).ToList();
            foreach (var (what, of) in new (string, Func<OrderRules, string?>)[]
                     { ("which one wins", r => r.LastWins switch { true => "the last", false => "the first", _ => null }), ("how many digits its numbers have", r => r.Width?.ToString()) })
            {
                var given = said.Where(s => of(s.Rules) is not null).ToList();
                if (given.FirstOrDefault(s => of(s.Rules) != of(given[0].Rules)) is not { Mod: not null } other) continue;
                yield return new Problem(Severity.Blocking, $"{given[0].Mod.Manifest.Name} and {other.Mod.Manifest.Name} say different things about the order '{name}', {what}: {of(given[0].Rules)}, and {of(other.Rules)}.",
                    [given[0].Mod.Id, other.Mod.Id], ProblemKind.Conflict) { Fix = "Switch one of them off. Their makers have to agree: best, only the mod that the others need says it." };
            }
        }
    }

    /// <summary>Puts things of mods into the order. Tied ones stay as near as can be to how they are given.</summary>
    /// <param name="byNeeds">only by what the mods need: the order that is the same for everyone who has these mods</param>
    public List<T> Sort<T>(IEnumerable<T> things, Func<T, string> modId, bool byNeeds = false)
    {
        var after = byNeeds ? _needs : _after;
        var all = things.Select(t => (Thing: t, Mod: _at[modId(t)])).ToList();
        var sorted = new List<T>();
        var placed = new bool[all.Count];
        void Place(int i)
        {
            if (placed[i]) return;
            placed[i] = true;
            for (var other = 0; other < all.Count; other++)
                if (after[all[i].Mod, all[other].Mod]) Place(other);
            sorted.Add(all[i].Thing);
        }
        for (var i = 0; i < all.Count; i++) Place(i);
        return sorted;
    }

    // ---- numbers in the names of files

    public bool LastWins(string order) => _mods.Select(m => m.Manifest.Orders.GetValueOrDefault(order)?.LastWins).FirstOrDefault(w => w is not null) ?? OrderRules.UsuallyLastWins;
    int Width(string order) => _mods.Select(m => m.Manifest.Orders.GetValueOrDefault(order)?.Width).FirstOrDefault(w => w is not null) ?? OrderRules.UsualWidth;

    /// <summary>
    /// The mods with their numbers, and what is wrong with those. In each named order, the mods that put a file there are counted from 1,
    /// as the game's alphabet should have them. Nothing but the mods that are on and the ranking decides a number: not what was
    /// there before, or the same choices would give two players different names.
    /// </summary>
    public List<EnabledMod> Numbered(IEnumerable<EnabledMod> mods, GameContext ctx, List<Problem> problems)
    {
        var numbers = _mods.ToDictionary(m => m.Id, _ => new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        List<string> OrdersOf(EnabledMod mod) => [.. mod.Manifest.Install.OfType<CopyOp>().Where(c => c.Order is not null && Planner.Holds(c.When, ctx, mod) && mod.Package.Expand(c.From).Any()).Select(c => c.Order!).Distinct()];
        foreach (var order in _mods.SelectMany(m => OrdersOf(m).Select(name => (Name: name, Mod: m))).GroupBy(o => o.Name, o => o.Mod))
        {
            var there = Sort(order, m => m.Id);
            if (!LastWins(order.Key)) there.Reverse();
            var width = Width(order.Key);
            if (there.Count.ToString().Length > width)
                problems.Add(new Problem(Severity.Blocking, $"{there.Count} mods are in the order '{order.Key}', and its numbers have only {width} digit{(width == 1 ? "" : "s")}. Switch some of them off.", [.. there.Select(m => m.Id)]));
            for (var i = 0; i < there.Count; i++) numbers[there[i].Id][order.Key] = (i + 1).ToString().PadLeft(width, '0');
        }
        return [.. mods.Select(m => numbers[m.Id].Count == 0 ? m : m with { Numbers = numbers[m.Id] })];
    }

    /// <summary>Whether a file's name is one that this mod gives to its files, with whatever number.</summary>
    public static bool HadNumber(EnabledMod mod, string key) => mod.Manifest.Install.OfType<CopyOp>().Where(c => c.Order is not null)
        .Any(c => Regex.IsMatch(key, "^" + string.Join("[0-9]+", c.To.Key.Split(Token).Select(Regex.Escape)) + "(/|\\z)"));

    /// <summary>Under which names a file of this mod's with a number in its name would be now: one for each copy step that can have given it that name.</summary>
    public static IEnumerable<string> KeysNow(EnabledMod mod, string key)
    {
        foreach (var copy in mod.Manifest.Install.OfType<CopyOp>().Where(c => c.Order is not null && mod.Numbers.ContainsKey(c.Order)))
            if (Regex.Match(key, "^" + string.Join("[0-9]+", copy.To.Key.Split(Token).Select(Regex.Escape)) + "(?<rest>/.*|\\z)", RegexOptions.Singleline) is { Success: true } match)
                yield return mod.To(copy).Key + match.Groups["rest"].Value;
    }

    /// <summary>Every named order with the mods in it, as the game's alphabet has them.</summary>
    public static IEnumerable<(string Name, List<EnabledMod> Stands)> Named(IReadOnlyList<EnabledMod> numbered) =>
        numbered.SelectMany(m => m.Numbers.Select(n => (Order: n.Key, Number: n.Value, Mod: m))).GroupBy(n => n.Order).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, g.OrderBy(n => int.Parse(n.Number)).Select(n => n.Mod).ToList()));

    /// <summary>The place of each mod in a named order, for the record: nothing when it is the one that everybody with these mods has (see ListPlace).</summary>
    public IEnumerable<(string ModId, ListPlace Place)> Places(string order, List<EnabledMod> stands)
    {
        // counted from the weakest, whoever wins: where the first one does, the names have the strongest first
        var now = stands.Select(m => m.Id).ToList();
        if (!LastWins(order)) now.Reverse();
        var should = Sort(_mods.Select(m => m.Id).Where(now.Contains), id => id, byNeeds: true);
        return should.SequenceEqual(now) ? [] : should.Select((id, i) => (id, new ListPlace(ListPlace.OfNames + order, i + 1, now.IndexOf(id) + 1)));
    }

    // ---- for whoever wants to see it

    public GameOrder Show(IReadOnlyList<WrittenOrder> written)
    {
        var row = Sort(_mods, m => m.Id).Select(m => _at[m.Id]).ToList();
        var places = row.Select((mod, i) =>
        {
            var why = i == 0 ? null : Why(mod, row[i - 1]);
            return new OrderPlace(_mods[mod].Id, _mods[mod].Manifest.Name, i == 0 ? null : why ?? "nothing says which of the two comes first", i == 0 || why is not null);
        }).ToList();
        return new GameOrder(places, written, [.. Overruled().Select(o => o.Text)]);
    }

    /// <summary>The ranked pairs that the mods themselves have the other way round, each once.</summary>
    public IEnumerable<(string High, string Low, string Text)> Overruled()
    {
        var row = Sort(_mods, m => m.Id).Select(m => _at[m.Id]).ToList();
        foreach (var high in row.Where(i => _ranking.Has(_mods[i])))
            foreach (var low in row.Where(i => _ranking.Has(_mods[i]) && _ranking.PlaceOf(_mods[i]) > _ranking.PlaceOf(_mods[high]) && _after[i, high]))
                yield return (_mods[high].Id, _mods[low].Id, $"{_mods[high].Manifest.Name} is above {_mods[low].Manifest.Name} in the mod priority, but {_mods[low].Manifest.Name} is loaded after it: {Why(low, high)}.");
    }

    /// <summary>Why one mod comes after another: null when nothing says that it does.</summary>
    string? Why(int later, int earlier)
    {
        if (!_after[later, earlier]) return null;
        if (Direct(later, earlier) is { } reason) return reason;
        var way = Way(later, earlier, at => Enumerable.Range(0, _mods.Count).Where(o => Direct(at, o) is not null));
        return "because of " + PlanReport.Names([.. way.Skip(1).SkipLast(1).Select(i => _mods[i].Manifest.Name)]) + ", which " + (way.Count == 3 ? "comes" : "come") + " between them";
    }

    string? Direct(int later, int earlier)
    {
        var name = _mods[earlier].Manifest.Name;
        if (Needed(later).Contains(earlier)) return $"it needs {name}";
        if (_mods[later].Manifest.LoadAfter.Contains(_mods[earlier].Id)) return $"it says that it is loaded after {name}";
        if (_mods[earlier].Manifest.LoadBefore.Contains(_mods[later].Id)) return $"{name} says that it is loaded before it";
        return _after[later, earlier] && _ranking.Beats(_mods[later], _mods[earlier]) == Reason.Ranked ? $"it is above {name} in the mod priority" : null;
    }
}
