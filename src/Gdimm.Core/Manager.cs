using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gdimm.Core;

/// <summary>
/// A fingerprint: eight characters that stand for a set of mods. Two players see the same one exactly when the mods in it
/// are the same builds with the same settings, and what came of them is the same: made by the same builds of the plugins they
/// use, with the same parts left out and the same mods' files used where two bring them differently. There are two: one over the mods every player needs, which friends compare
/// before they start a game, and one over every mod in the game.
/// </summary>
public static class Fingerprint
{
    public const string Vanilla = "VANILLA";
    public const string AllLabel = "Fingerprint (All Mods)";
    public const string MultiplayerLabel = "Fingerprint (Multiplayer)";

    /// <summary>The multiplayer one: only the mods that every player needs, and those that change files of such a mod. Without the settings that are the player's own.</summary>
    public static string Of(IEnumerable<AppliedMod> applied) => Code(applied.Where(a => a.Counts).Select(a => a.Shared));

    /// <summary>Every mod in the game. The same as the multiplayer one when every mod is one that everyone needs, and no personal setting is changed.</summary>
    public static string OfAll(IEnumerable<AppliedMod> applied) => Code(applied);

    static string Code(IEnumerable<AppliedMod> applied)
    {
        var mods = applied.ToList();
        var lines = Among(mods)
            .OrderBy(a => a.Id, StringComparer.Ordinal)
            .Select(LineOf).ToList();
        if (lines.Count == 0) return Vanilla;
        lines.AddRange(Orders(mods).Select(o => $"order {Uri.EscapeDataString(o.Key)} {o.Value}"));
        var hash = Hashing.Sha256Text("gdimm-fp1\n" + string.Join('\n', lines)).ToUpperInvariant();
        return hash[..4] + "-" + hash[4..8];
    }

    /// <summary>
    /// The lists in which these mods' lines stand in another order than the manager puts them in, each with that order: "2,1,3" says
    /// that the line that would be second is first. Only these mods' lines count, so a local mod's line that was moved doesn't show among
    /// those everyone needs. A list in the manager's order isn't here: nothing says more than the mods themselves, and codes stay as they were.
    /// </summary>
    internal static SortedDictionary<string, string> Orders(IReadOnlyList<AppliedMod> mods)
    {
        var orders = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var list in mods.SelectMany(m => m.ListOrder).Distinct().GroupBy(p => p.List))
        {
            var should = list.Select(p => p.Should).Distinct().Order().ToList();
            var stands = list.OrderBy(p => p.Stands).ThenBy(p => p.Should).Select(p => should.IndexOf(p.Should) + 1).ToList();
            if (!stands.SequenceEqual(stands.Order())) orders[list.Key] = string.Join(',', stands);
        }
        return orders;
    }

    /// <summary>The lists that two players with the same mods have in different orders, in sentences.</summary>
    /// <param name="counting">only what counts in the multiplayer code, or only the rest</param>
    static List<string> CompareOrders(IReadOnlyList<AppliedMod> mine, IReadOnlyList<AppliedMod> theirs, bool counting)
    {
        static HashSet<string> Differing(SortedDictionary<string, string> here, SortedDictionary<string, string> there) =>
            [.. here.Keys.Union(there.Keys).Where(k => here.GetValueOrDefault(k) != there.GetValueOrDefault(k))];
        var among = Differing(Orders([.. mine.Where(m => m.Counts)]), Orders([.. theirs.Where(m => m.Counts)]));
        var lists = counting ? among : Differing(Orders(mine), Orders(theirs)).Except(among);
        return [.. lists.Order(StringComparer.Ordinal).Select(list => list.StartsWith(ListPlace.OfNames, StringComparison.Ordinal)
            ? $"The mods in the order '{list[ListPlace.OfNames.Length..]}' are loaded in another order here than there. Set the same mod priority on both sides, then Apply."
            : $"The mods' lines in {list.Replace("{game}/", "")} are in another order here than there, and in such a list the order often says what is loaded first. " +
            "Set the same mod priority and put them in the same order on both sides, then Apply. (Without an order of your own: switch the mods off, Apply, and switch them on again.)")];
    }

    /// <summary>For two players who can play together: the lists that only differ in the order of lines of mods that not everyone needs.</summary>
    public static IReadOnlyList<string> CompareLocalOrders(IReadOnlyList<AppliedMod> mine, Reported theirs) => CompareOrders(mine, theirs.Mods, counting: false);

    /// <summary>
    /// The mods of one code, each with what it won over the others in it. Winning over a mod that doesn't count is left out:
    /// a friend without that mod has the same files.
    /// </summary>
    static IEnumerable<AppliedMod> Among(IReadOnlyList<AppliedMod> mods) =>
        mods.Select(a => a.WinsOver.Count == 0 ? a : a with { WinsOver = [.. a.WinsOver.Where(id => mods.Any(m => m.Id == id))] });

    /// <summary>What one mod gives to the code. A mod without plugins, with every part in and nothing contested gives what it always gave, so its code stays.</summary>
    internal static string LineOf(AppliedMod a) => $"{a.Id}|{a.ContentId}|{a.SettingsText}" +
        string.Concat(a.Plugins.OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => $"|plugin {p.Id} {p.Build}")) +
        string.Concat(a.LeftOut.Order(StringComparer.Ordinal).Select(p => "|left out " + Uri.EscapeDataString(p))) +
        string.Concat(a.WinsOver.Order(StringComparer.Ordinal).Select(id => "|wins over " + id));

    // a part's name in the report: readable, and without spaces, so it is found again in a text that a chat program has rearranged
    static string Packed(string part) => part.Replace("%", "%25").Replace(" ", "%20");

    /// <summary>What the report says about a mod under its line. ParseReport reads these again.</summary>
    internal static IEnumerable<string> Details(AppliedMod mod) =>
    [
        .. mod.Personal.Count == 0 ? [] : (string[])[$"personal, doesn't have to be the same: {string.Join(',', mod.Personal)}"],
        .. mod.Plugins.Select(p => $"files made by the plugin {p.Id} {p.Version} [{p.Build}] ({p.Name})"),
        .. mod.LeftOut.Select(p => $"left out, the game's own file is another version: {Packed(p)}"),
        .. mod.ChangesFilesOf.Count == 0 ? [] : (string[])[$"counts for everyone, it changes files of: {string.Join(',', mod.ChangesFilesOf)}"],
        .. mod.ListOrder.GroupBy(p => p.List).Select(g => g.Key.StartsWith(ListPlace.OfNames, StringComparison.Ordinal) ? $"its place in the order {Packed(g.Key[ListPlace.OfNames.Length..])} is another one than by itself: {string.Join(',', g.Select(p => $"{p.Should}@{p.Stands}"))}" : $"the list {Packed(g.Key)} was put into another order; its lines: {string.Join(',', g.Select(p => $"{p.Should}@{p.Stands}"))}"),
        .. mod.WinsOver.Count == 0 ? [] : (string[])[$"{mod.Name}'s files are used over those of: {string.Join(',', mod.WinsOver)}" +
            (mod.WonThrough.Count == 0 ? "" : $" ({string.Join("; ", mod.WonThrough.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"over {w.Key} only because {w.Value} brings the same and goes over it"))})")],
    ];

    /// <summary>A fingerprint that stands alone in a text, without a list of mods: "4F62-58BE", with or without the line. Null when it isn't one.</summary>
    public static string? ParseCode(string text)
    {
        var code = Regex.Match(text.Trim().ToUpperInvariant(), @"^([0-9A-F]{4})-?([0-9A-F]{4})$|^VANILLA$|^NORMAL$");
        return !code.Success ? null : code.Groups[1].Success ? code.Groups[1].Value + "-" + code.Groups[2].Value : Vanilla;
    }

    /// <summary>What is said about a code that is another one: it can be other mods, other settings or another priority, and the code doesn't say.</summary>
    public const string OnlyACode = "Not the same. Paste the whole list to see where.";

    /// <summary>Text to paste into a chat: the fingerprint and the list of mods behind it.</summary>
    /// <param name="steamBuild">the game's own build, as Steam numbers it</param>
    /// <param name="loose">files that no mod brought and the game loads all the same: the codes know nothing of them, so they are named</param>
    /// <param name="shown">a mod's settings as a player reads them; the line itself has them as the code counts them</param>
    public static string Report(string gameName, IReadOnlyList<AppliedMod> applied, string? steamBuild = null, Func<AppliedMod, string>? shown = null, LooseFiles? loose = null)
    {
        var sb = new StringBuilder();
        sb.Append($"GDIMM {ManagerInfo.Version} | {gameName} | fingerprint {Of(applied)} | all mods {OfAll(applied)}{(string.IsNullOrEmpty(steamBuild) ? "" : " | Steam build " + steamBuild)}\n");
        foreach (var mod in applied.OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            var mark = mod.Counts ? "+" : "~";
            sb.Append($"{mark} {mod.Id} {mod.Version} [{mod.ContentId}]{(mod.SettingsText.Length > 0 ? " " + mod.SettingsText : "")}  ({mod.Name})\n");
            if (shown is not null && mod.Settings.Count > 0) sb.Append($"    set to: {shown(mod)}\n");
            foreach (var detail in Details(mod)) sb.Append($"    {detail}\n");
        }
        if (applied.Count == 0) sb.Append("(no mods)\n");
        if (applied.Any(a => !a.Counts)) sb.Append("~ = not needed by everyone; counted only in \"all mods\"\n");
        if (loose is not null) sb.Append($"Not in the codes: {loose.Text}\n");
        return sb.ToString();
    }

    /// <param name="All">the code over all their mods; null in a text from a manager before 0.4, which had only the one</param>
    public sealed record Reported(string Fingerprint, string? All, IReadOnlyList<AppliedMod> Mods)
    {
        public string? SteamBuild { get; init; }
    }

    public static Reported? ParseReport(string text)
    {
        // NORMAL is what earlier builds called a game with no mods in it; a friend may still paste it
        var head = Regex.Match(text, @"fingerprint\s+([0-9A-F]{4}-[0-9A-F]{4}|VANILLA|NORMAL)");
        if (!head.Success) return null;
        var mods = new List<AppliedMod>();
        // found anywhere in the text, not line by line: chat programs quote, indent and sometimes join lines
        var found = Regex.Matches(text, @"([+~])\s+([a-z0-9][a-z0-9._-]+)\s+(\d[0-9A-Za-z.\-]*)\s+\[([0-9a-f]{8})\](?:[ ]([A-Za-z0-9_]+=\S*))?(?:\s+\(((?:[^()]|\([^()]*\))*)\))?");
        for (var i = 0; i < found.Count; i++)
        {
            var m = found[i];
            // what is said about the mod stands between its line and the next mod's
            var about = text[(m.Index + m.Length)..(i + 1 < found.Count ? found[i + 1].Index : text.Length)];
            var settings = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in m.Groups[5].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) settings[pair[..eq]] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
            mods.Add(new AppliedMod(m.Groups[2].Value, m.Groups[6].Success ? m.Groups[6].Value : m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value,
                m.Groups[1].Value == "+" ? Multiplayer.Everyone : Multiplayer.Local, settings)
            {
                Personal = Regex.Match(about, @"personal,\s+doesn't\s+have\s+to\s+be\s+the\s+same:\s+([A-Za-z0-9_,]+)") is { Success: true } own ? own.Groups[1].Value.Split(',') : [],
                Plugins = [.. Regex.Matches(about, @"made\s+by\s+the\s+plugin\s+([a-z0-9][a-z0-9._-]+)\s+(\S+)\s+\[([^\]\s]+)\](?:\s+\(((?:[^()]|\([^()]*\))*)\))?")
                    .Select(p => new UsedPlugin(p.Groups[1].Value, p.Groups[4].Success ? p.Groups[4].Value : p.Groups[1].Value, p.Groups[2].Value, p.Groups[3].Value))],
                LeftOut = [.. Regex.Matches(about, @"file\s+is\s+another\s+version:\s+(\S+)").Select(p => Uri.UnescapeDataString(p.Groups[1].Value))],
                ChangesFilesOf = Regex.Match(about, @"changes\s+files\s+of:\s+([a-z0-9._,-]+)") is { Success: true } whose ? whose.Groups[1].Value.Split(',') : [],
                WinsOver = Regex.Match(about, @"used\s+over\s+those\s+of:\s+([a-z0-9._,-]+)") is { Success: true } losers ? losers.Groups[1].Value.Split(',') : [],
                WonThrough = Regex.Matches(about, @"over\s+([a-z0-9._-]+)\s+only\s+because\s+([a-z0-9._-]+)\s+brings\s+the\s+same").DistinctBy(w => w.Groups[1].Value).ToDictionary(w => w.Groups[1].Value, w => w.Groups[2].Value),
                ListOrder = [.. Regex.Matches(about, @"the\s+list\s+(\S+)\s+was\s+put\s+into\s+another\s+order;\s+its\s+lines:\s+(\d{1,6}@\d{1,6}(?:,\d{1,6}@\d{1,6})*)").SelectMany(p => p.Groups[2].Value.Split(',')
                    .Select(at => at.Split('@')).Select(at => new ListPlace(Uri.UnescapeDataString(p.Groups[1].Value), int.Parse(at[0]), int.Parse(at[1])))),
                    .. Regex.Matches(about, @"its\s+place\s+in\s+the\s+order\s+(\S+)\s+is\s+another\s+one\s+than\s+by\s+itself:\s+(\d{1,6})@(\d{1,6})")
                        .Select(p => new ListPlace(ListPlace.OfNames + Uri.UnescapeDataString(p.Groups[1].Value), int.Parse(p.Groups[2].Value), int.Parse(p.Groups[3].Value)))],
            });
        }
        var all = Regex.Match(text, @"all\s+mods\s+([0-9A-F]{4}-[0-9A-F]{4}|VANILLA)");
        return new Reported(head.Groups[1].Value == "NORMAL" ? Vanilla : head.Groups[1].Value, all.Success ? all.Groups[1].Value : null, mods)
        {
            SteamBuild = Regex.Match(text, @"Steam\s+build\s+(\d+)") is { Success: true } build ? build.Groups[1].Value : null,
        };
    }

    /// <summary>What differs between my game and a friend's pasted report, in plain sentences. Empty when you can play together.</summary>
    /// <param name="held">the mods that are on here and kept out of the game (Plan.Held): "you don't have it" would be hard to understand then</param>
    /// <param name="shown">as for Report</param>
    public static IReadOnlyList<string> Compare(IReadOnlyList<AppliedMod> mine, Reported theirs, IReadOnlyList<HeldMod>? held = null, Func<AppliedMod, string>? shown = null)
    {
        string Settings(AppliedMod mod) => mod.Settings.Count == 0 ? "defaults" : shown?.Invoke(mod) ?? mod.SettingsText;
        var differences = new List<string>();
        // the first line of a list and no more: it has the code, and what is behind it isn't known
        if (theirs.Mods.Count == 0 && theirs.Fingerprint != Vanilla) return theirs.Fingerprint == Of(mine) ? differences : [OnlyACode];
        var my = mine.Where(a => a.Counts).Select(a => a.Shared).ToDictionary(a => a.Id);
        var their = theirs.Mods.Where(a => a.Counts).Select(a => a.Shared).ToDictionary(a => a.Id);
        // a mod that not everyone needs, and that counts because it changes files of one that everyone needs
        static string Whose(AppliedMod mod, IReadOnlyList<AppliedMod> all) =>
            "changes files of " + string.Join(" and ", mod.ChangesFilesOf.Select(id => all.FirstOrDefault(a => a.Id == id)?.Name ?? id));
        static string Which(AppliedMod mod, IReadOnlyList<AppliedMod> all) => mod.ChangesFilesOf.Count == 0 ? "" : $", which {Whose(mod, all)}";
        foreach (var id in my.Keys.Union(their.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            my.TryGetValue(id, out var a);
            their.TryGetValue(id, out var b);
            if (b is null && theirs.Mods.Any(m => m.Id == id))
                differences.Add($"{a!.Name}: in your game it {(a.ChangesFilesOf.Count > 0 ? Whose(a, mine) : "is one that everyone needs")}, so it counts; in theirs it doesn't count.");
            else if (a is null && mine.Any(m => m.Id == id))
                differences.Add($"{b!.Name}: in their game it {(b.ChangesFilesOf.Count > 0 ? Whose(b, theirs.Mods) : "is one that everyone needs")}, so it counts; in yours it doesn't count.");
            else if (b is null) differences.Add($"You have {a!.Name} {a.Version}{Which(a, mine)}; they don't.");
            else if (a is null && held?.FirstOrDefault(h => h.Id == id) is { } kept)
                differences.Add($"They have {b.Name} {b.Version}{Which(b, theirs.Mods)}. Yours is on, but held since the game was updated, so it isn't in your game.");
            else if (a is null) differences.Add($"They have {b.Name} {b.Version}{Which(b, theirs.Mods)}; you don't.");
            else if (a.Version != b.Version && a.ContentId != b.ContentId) differences.Add($"{a.Name}: you have {a.Version}, they have {b.Version}.");
            else if (a.ContentId != b.ContentId)
                differences.Add($"{a.Name} {a.Version}: same version number, but different files (yours is build {a.ContentId}, theirs {b.ContentId}). {(id.StartsWith(Import.IdPrefix, StringComparison.Ordinal)
                    ? "One of you imported another zip, or imported it differently (into another folder, with another loader mod, or with other answers). Import the same zip in the same way, or send your friend the .gdimod file that importing made" : "One of you has an older download; get the same file")}.");
            else if (a.SettingsText != b.SettingsText)
                differences.Add($"{a.Name}: different settings (yours: {Settings(a)}; theirs: {Settings(b)}).");
        }
        ComparePlugins([.. my.Keys.Intersect(their.Keys).Order(StringComparer.Ordinal).Select(id => (my[id], their[id]))], differences);
        CompareWins(mine, theirs.Mods, differences);
        // with other mods the lists differ anyway, and that is said
        if (differences.Count == 0) differences.AddRange(CompareOrders(mine, theirs.Mods, counting: true));
        if (differences.Count == 0 && theirs.Fingerprint != Of(mine))
            differences.Add($"The codes differ (yours {Of(mine)}, theirs {theirs.Fingerprint}), but the lists don't show why. Press Apply on both sides, with the same version of GDIMM, and compare new lists.");
        return differences;
    }

    /// <summary>The personal settings that differ in mods everyone needs, in sentences. They are no reason not to play together.</summary>
    /// <param name="shown">as for Report</param>
    public static IReadOnlyList<string> ComparePersonal(IReadOnlyList<AppliedMod> mine, Reported theirs, Func<AppliedMod, string>? shown = null)
    {
        static AppliedMod Own(AppliedMod mod) => mod with { Settings = mod.Settings.Where(s => mod.Personal.Contains(s.Key)).ToDictionary() };
        string Said(AppliedMod mod) => mod.Settings.Count == 0 ? "defaults" : shown?.Invoke(mod) ?? mod.SettingsText;
        return [.. mine.Where(m => m.Counts).OrderBy(m => m.Id, StringComparer.Ordinal)
            .Select(m => (Mine: Own(m), Theirs: theirs.Mods.FirstOrDefault(t => t.Id == m.Id && t.Counts && t.ContentId == m.ContentId) is { } t ? Own(t) : null))
            .Where(p => p.Theirs is not null && p.Mine.SettingsText != p.Theirs.SettingsText)
            .Select(p => $"{p.Mine.Name}: a personal setting differs, but doesn't have to be the same (yours: {Said(p.Mine)}; theirs: {Said(p.Theirs!)}).")];
    }

    /// <summary>Two mods that bring the same thing differently, and another one's is used here than there. Only what counts in the multiplayer code.</summary>
    static void CompareWins(IReadOnlyList<AppliedMod> mine, IReadOnlyList<AppliedMod> theirs, List<string> differences)
    {
        static HashSet<(string Winner, string Loser)> Wins(IReadOnlyList<AppliedMod> mods) =>
            [.. Among([.. mods.Where(m => m.Counts)]).SelectMany(m => m.WinsOver.Select(loser => (m.Id, loser)))];
        static bool Won(IReadOnlyList<AppliedMod> mods, string winner, string loser) => mods.Any(m => m.Id == winner && m.WinsOver.Contains(loser));
        var (here, there) = (Wins(mine), Wins(theirs));
        var said = new HashSet<(string, string)>();
        bool Said(string a, string b) => said.Contains(string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a));
        static string? Through(IReadOnlyList<AppliedMod> mods, string winner, string loser) => mods.FirstOrDefault(m => m.Id == winner)?.WonThrough.GetValueOrDefault(loser);
        // "A wins over B", or whose place in the priority it is that A's is used
        static string How(IReadOnlyList<AppliedMod> mods, AppliedMod winner, AppliedMod loser) => Through(mods, winner.Id, loser.Id) is not { } by ? $"{winner.Name} wins over {loser.Name}"
            : $"what {winner.Name} brings is used because {mods.FirstOrDefault(m => m.Id == by)?.Name ?? by} brings the same and wins over {loser.Name}";
        // what a mod's own place decides first: one whose files are only the same as the winner's is no other difference
        string? Carrier((string Winner, string Loser) pair) => Through(here.Contains(pair) ? mine : theirs, pair.Winner, pair.Loser);
        foreach (var (winner, loser) in here.Except(there).Concat(there.Except(here)).OrderBy(p => Carrier(p) is null ? 0 : 1).ToList())
        {
            if (Carrier((winner, loser)) is { } carrier && Said(carrier, loser)) continue;
            if (!said.Add(string.CompareOrdinal(winner, loser) < 0 ? (winner, loser) : (loser, winner))) continue;
            // a mod that one side doesn't have, or has in another build, is named already, and is the reason
            if (mine.FirstOrDefault(m => m.Id == winner) is not { } a || mine.FirstOrDefault(m => m.Id == loser) is not { } b) continue;
            bool Same(AppliedMod mod) => theirs.Any(t => t.Id == mod.Id && t.ContentId == mod.ContentId && t.Shared.SettingsText == mod.Shared.SettingsText);
            if (!Same(a) || !Same(b)) continue;
            var iWon = Won(mine, winner, loser);
            if (iWon ? Won(theirs, loser, winner) : Won(mine, loser, winner))
            {
                var (mineWins, theirsWins) = iWon ? (a, b) : (b, a);
                differences.Add($"{mineWins.Name} and {theirsWins.Name} bring the same things differently: here {How(mine, mineWins, theirsWins)}, there {How(theirs, theirsWins, mineWins)}. Set the same mod priority on both sides, then Apply.");
            }
            else
                differences.Add($"{a.Name}'s files are used over {b.Name}'s {(iWon ? "here and not there" : "there and not here")}. Set the same mod priority on both sides, press Apply on both, and compare again.");
        }
    }

    /// <summary>For mods that both have: what differs in the plugins that made their files, and in the parts that were left out.</summary>
    static void ComparePlugins(IReadOnlyList<(AppliedMod Mine, AppliedMod Theirs)> both, List<string> differences)
    {
        // one plugin makes the files of many mods: it is named once
        var pairs = both.SelectMany(m => m.Mine.Plugins.Join(m.Theirs.Plugins, p => p.Id, p => p.Id, (a, b) => (Mod: m.Mine.Name, A: a, B: b)));
        foreach (var group in pairs.Where(p => p.A.Build != p.B.Build).GroupBy(p => (p.A.Id, A: p.A.Build, B: p.B.Build)))
        {
            var (_, a, b) = group.First();
            var makes = $"It makes files of {string.Join(", ", group.Select(p => p.Mod))}.";
            differences.Add(a.Version != b.Version
                ? $"Different version of the plugin {a.Name}: {a.Version} here, {b.Version} there. {makes}"
                : $"The plugin {a.Name} {a.Version}: same version number, but different files (yours is build {a.Build}, theirs {b.Build}). {makes}");
        }
        foreach (var (a, b) in both.Where(m => m.Mine.ContentId == m.Theirs.ContentId))
        {
            void Unsaid(IEnumerable<UsedPlugin> plugins, IReadOnlyList<UsedPlugin> others, string whose, string who)
            {
                foreach (var plugin in plugins.Where(p => others.All(o => o.Id != p.Id)))
                    differences.Add($"{a.Name}: {whose} list doesn't say which build of the plugin {plugin.Name} made its files. An older GDIMM didn't write that down: {who} should update GDIMM, press Apply, and compare again.");
            }
            Unsaid(a.Plugins, b.Plugins, "their", "they");
            Unsaid(b.Plugins, a.Plugins, "your", "you");
            void Left(List<string> parts, string where, string other)
            {
                if (parts.Count == 0) return;
                differences.Add($"{a.Name}: {parts.Count} part{(parts.Count == 1 ? " is" : "s are")} left out in {where} game and not in {other} ({string.Join(", ", parts.Take(3).Select(p => p.Replace("{game}/", "")))}{(parts.Count > 3 ? ", …" : "")}). " +
                                "The game's own files are different versions: update or repair the game on both sides, then Apply.");
            }
            Left([.. a.LeftOut.Except(b.LeftOut)], "your", "theirs");
            Left([.. b.LeftOut.Except(a.LeftOut)], "their", "yours");
        }
    }
}

/// <summary>A mod in the library, and how it stands with the game.</summary>
public sealed record ModInfo(Package Package, bool Enabled, AppliedMod? Applied, IReadOnlyDictionary<string, string> Settings)
{
    public Manifest Manifest => Package.Manifest;
    public string Id => Package.Manifest.Id;
    /// <summary>It is on, and kept out of the game since an update; null for every other mod.</summary>
    public HeldMod? Held { get; init; }

    public string Status => Held is not null
        ? Applied is null ? "held since a game update" : "held since a game update, will be taken out"
        : Applied is null
        ? Enabled ? "will be put in" : "off"
        : !Enabled ? "will be taken out"
        : Applied.ContentId != Package.ContentId ? (Applied.Version == Manifest.Version.ToString() ? "other build (Apply updates it)" : $"{Applied.Version} in the game (Apply updates it)")
        : Applied.SettingsText != EnabledMod.Of(Package, Settings).ToApplied().SettingsText ? "settings changed (Apply)"
        : "on";
}

public sealed record GameInfo(GameRef Game, GameContext? Context, string WhyNot, int ModCount);

/// <summary>What adding a file did. ModId is null for a plugin.</summary>
public sealed record AddResult(string Message, string GameKey, string? ModId, PluginInfo? Plugin = null)
{
    /// <summary>False when this very file was there already: nothing was put in.</summary>
    public bool New { get; init; } = true;
}

/// <summary>A folder among the manager's plugins that nobody added there through the manager, or that isn't what was added any more. It is shown, and not loaded.</summary>
/// <param name="Changed">a plugin of this id was added, and these aren't its files</param>
public sealed record StrayPlugin(string Folder, PluginInfo Plugin, bool Changed)
{
    public string Message => Changed ? "changed since you added it: not loaded" : "not added by you: not loaded";
    public string Explained => (Changed
        ? "Changed since you added it: not loaded. Its files are not the ones that you agreed to."
        : "Not added by you: not loaded. Something else than this manager put it among your plugins.") + " Add it only if you know what it is.";
    /// <summary>For its details. A folder has no signature, and the one remembered for its id belongs to the files that were added, which these are not.</summary>
    public string Signature => Changed ? "None for these files: they were changed since you added the plugin" : "Not known: it wasn't added from a file";
}

/// <summary>Everything the window and the command line do goes through here.</summary>
public sealed class Manager
{
    public string Home { get; }
    public string ModsDir => Path.Combine(Home, "mods");
    public string PluginsDir => Path.Combine(Home, "plugins");
    public string DownloadsDir => Path.Combine(Home, "downloads");
    /// <summary>Saved originals that nothing put back into a game, by game: they are the player's, and nothing in here is ever deleted.</summary>
    public string SetAsideDir => Path.Combine(Home, "set-aside");
    public HashCache Hashes { get; } = new();
    readonly string _configFile;
    JsonObject _config;
    /// <summary>config.json as it was when this manager last read or wrote it: what differs from it in _config is this manager's own doing.</summary>
    JsonObject _known = [];
    string? _knownText;
    bool _unreadable;
    List<Package>? _library;
    public List<string> LibraryProblems { get; } = [];

    public Manager(string? home = null)
    {
        Home = Path.GetFullPath(home ?? DefaultHome());
        Directory.CreateDirectory(ModsDir);
        _configFile = Path.Combine(Home, "config.json");
        _config = new JsonObject();
        using (LockConfig()) TakeIn();
        // one that starts at the same moment waits until the first has put the mark into the records
        using (SafeFile.Look(KeyFile) == Thing.File && _config.ContainsKey(RecordsMarked) ? null : LockOn(KeyFile + ".lock", 500))
        {
            LookAgain();
            var (first, old) = (MakeKeyOnce(out var before), _config["record_mark"]?.ToString());
            if (first) AdoptThere(before, old);
            RecordPluginsOnce();
            if (first) AdoptThere(before, old);      // a game that only a plugin names is known from here on
        }
        _news = false;
    }

    /// <summary>GDIMM_HOME, else a "gdimm-data" folder next to the program (a portable copy), else the user's own data folder.</summary>
    public static string DefaultHome()
    {
        if (Environment.GetEnvironmentVariable("GDIMM_HOME") is { Length: > 0 } fromEnvironment) return fromEnvironment;
        var portable = Path.Combine(AppContext.BaseDirectory, "gdimm-data");
        if (Directory.Exists(portable)) return portable;
        if (OperatingSystem.IsWindows()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GDIMM");
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data)) data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "gdimm");
    }

    // ---- the library: every mod file the player has added

    /// <summary>Every mod file that was added: every version of every mod.</summary>
    IReadOnlyList<Package> AllVersions()
    {
        if (_all is not null) return _all;
        LibraryProblems.Clear();
        var all = new List<Package>();
        foreach (var file in Directory.EnumerateFiles(ModsDir, "*" + ManagerInfo.PackageExtension, SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                all.Add(Package.Open(file));
            }
            catch (GdimmException e)
            {
                LibraryProblems.Add(e.Message);
            }
        }
        return _all = all;
    }

    List<Package>? _all;

    /// <summary>
    /// The mods, each in the version that is in use: the one the player chose (adding a file chooses it), else the newest.
    /// Older and newer versions stay in the list (as long as there is room: OlderVersions), so going back after a bad update is a choice, not a hunt for the old file.
    /// </summary>
    public IReadOnlyList<Package> Library()
    {
        if (_library is not null) return _library;
        var inUse = new List<Package>();
        foreach (var group in AllVersions().GroupBy(p => Canon(p.Manifest.Game.Key) + "/" + p.Manifest.Id))
        {
            var wanted = (GameConfig(group.First().Manifest.Game.Key)["use"] as JsonObject)?[group.First().Manifest.Id]?.GetValue<string>();
            inUse.Add(group.FirstOrDefault(p => p.Manifest.Version.ToString() == wanted) ?? OlderVersions.NewestFirst(group).First());
        }
        return _library = [.. inUse.OrderBy(p => p.Manifest.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>All the versions of a mod that are in the list, newest first.</summary>
    public IReadOnlyList<Package> VersionsOf(string gameKey, string modId) =>
        [.. OlderVersions.NewestFirst(AllVersions().Where(p => Canon(p.Manifest.Game.Key) == Canon(gameKey) && p.Manifest.Id == modId))];

    /// <summary>Each mod in its newest version, whatever is in use: what an update is compared with.</summary>
    public IReadOnlyList<Package> NewestOfEach() =>
        [.. AllVersions().GroupBy(p => Canon(p.Manifest.Game.Key) + "/" + p.Manifest.Id).Select(g => OlderVersions.NewestFirst(g).First())];

    /// <summary>Chooses the version of a mod to use. It goes into the game with the next Apply, like any other change.</summary>
    public void UseVersion(string gameKey, string modId, string version)
    {
        if (VersionsOf(gameKey, modId).All(p => p.Manifest.Version.ToString() != version))
            throw new GdimmException($"There is no version {version} of '{modId}' in the list. It has: {string.Join(", ", VersionsOf(gameKey, modId).Select(p => p.Manifest.Version))}.");
        var game = GameConfig(gameKey);
        if (game["use"] is not JsonObject use) game["use"] = use = new JsonObject();
        use[modId] = version;
        SaveConfig();
        _library = null;
    }

    /// <summary>What puts the choice of a mod's version back to how it is now.</summary>
    public Action VersionAsNow(string gameKey, string modId)
    {
        var version = (GameConfig(gameKey)["use"] as JsonObject)?[modId]?.GetValue<string>();
        return () =>
        {
            if (version is not null) UseVersion(gameKey, modId, version);
            else if (GameConfig(gameKey)["use"] is JsonObject use && use.Remove(modId))
            {
                SaveConfig();
                _library = null;
            }
        };
    }

    // ---- older versions: how many of them stay (the rule is in OlderVersions)

    /// <summary>How much room each mod's older versions may take.</summary>
    public OlderVersions.Limit VersionLimit => OlderVersions.Limits.FirstOrDefault(l => l.Id == Option("older_versions", "")) ?? OlderVersions.Default;

    public void SetVersionLimit(OlderVersions.Limit limit) => SetOption("older_versions", limit.Id);

    /// <summary>For the tests: a limit in bytes, so a test needs no big files.</summary>
    internal long? TestLimit { get; set; }
    long? LimitBytes => TestLimit ?? VersionLimit.Bytes;

    /// <summary>The versions of a mod that the player pinned: no limit lets them go.</summary>
    public IReadOnlyList<ModVersion> Pinned(string gameKey, string modId) =>
        [.. ((GameConfig(gameKey)["keep"] as JsonObject)?[modId] as JsonArray ?? []).Select(n => ModVersion.Parse(n!.GetValue<string>()))];

    public void SetPinned(string gameKey, string modId, string version, bool on)
    {
        var versions = VersionsOf(gameKey, modId);
        if (versions.Count == 0) throw new GdimmException($"There is no mod '{modId}' in the list.");
        if (versions.All(p => p.Manifest.Version.ToString() != version))
            throw new GdimmException($"There is no version {version} of {versions[0].Manifest.Name} in the list. It has: {string.Join(", ", versions.Select(p => p.Manifest.Version))}.");
        var pins = Pinned(gameKey, modId).Where(v => !v.Equals(ModVersion.Parse(version))).ToList();
        if (on) pins.Add(ModVersion.Parse(version));
        var game = GameConfig(gameKey);
        if (game["keep"] is not JsonObject keep) game["keep"] = keep = new JsonObject();
        if (pins.Count == 0) keep.Remove(modId);
        else keep[modId] = new JsonArray([.. pins.Select(v => (JsonNode)v.ToString())]);
        SaveConfig();
    }

    /// <summary>What is in the game; null when that can't be known now (the game isn't found, or its records can't be read).</summary>
    IReadOnlyList<AppliedMod>? AppliedIfKnown(GameInfo game)
    {
        if (game.Context is null) return null;
        try { return State(game.Context).Applied; }
        catch (GdimmException) { return null; }
    }

    /// <summary>Every version of a mod, newest first, with why it stays, or that there is no room for it.</summary>
    public IReadOnlyList<KeptVersion> JudgeVersions(GameInfo game, string modId) => Judge(game.Game.Key, modId, AppliedIfKnown(game));

    /// <param name="applied">null: not known, and then nothing goes, because it could be the one in the game</param>
    IReadOnlyList<KeptVersion> Judge(string gameKey, string modId, IReadOnlyList<AppliedMod>? applied) =>
        OlderVersions.Judge(VersionsOf(gameKey, modId), ModsFor(gameKey).FirstOrDefault(p => p.Manifest.Id == modId)?.Manifest.Version,
            applied?.FirstOrDefault(a => a.Id == modId)?.ContentId, Pinned(gameKey, modId), applied is null ? null : LimitBytes);

    /// <summary>The older versions there are of all mods, or of one game's, and which of them a clean-up would let go. Changes nothing.</summary>
    public CleanUpScan LookForOlder(string? gameKey = null)
    {
        var older = new List<KeptVersion>();
        var leftAlone = new List<string>();
        foreach (var game in Games().Where(g => gameKey is null || g.Game.Key == Canon(gameKey)))
        {
            var several = ModsFor(game.Game.Key).Where(p => VersionsOf(game.Game.Key, p.Manifest.Id).Count > 2).ToList();
            if (several.Count == 0) continue;
            var applied = AppliedIfKnown(game);
            var found = several.SelectMany(p => Judge(game.Game.Key, p.Manifest.Id, applied)).Where(v => v.Older).ToList();
            if (applied is null && found.Count > 0) leftAlone.Add(game.Game.Name);
            older.AddRange(found);
        }
        return new CleanUpScan(older, leftAlone);
    }

    /// <summary>Lets go of what the scan said would go, except what has come into use since.</summary>
    public LetGo CleanUp(CleanUpScan scan)
    {
        if (_applying) throw new GdimmException("Mods are being applied. Clean up when that is done.");
        var still = LookForOlder().Going.Select(v => v.Package.Location).ToHashSet();
        return Delete(scan.Going.Where(v => still.Contains(v.Package.Location)));
    }

    /// <summary>After a version of a mod was added. Whatever goes wrong here, the version is added.</summary>
    LetGo MakeRoom(string gameKey, string modId)
    {
        if (_applying) return new LetGo([], []);
        try
        {
            // the game is only looked for when there may be something to let go
            if (!Judge(gameKey, modId, []).Any(v => v.Goes)) return new LetGo([], []);
            return Delete(JudgeVersions(Game(gameKey), modId).Where(v => v.Goes));
        }
        catch (Exception e) when (e is GdimmException or IOException or UnauthorizedAccessException)
        {
            return new LetGo([], []);
        }
    }

    LetGo Delete(IEnumerable<KeptVersion> going)
    {
        var (gone, failed) = (new List<KeptVersion>(), new List<KeptVersion>());
        foreach (var version in going.Reverse())      // oldest first
        {
            try
            {
                File.Delete(version.Package.Location);
                gone.Add(version);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add(version);
            }
        }
        if (gone.Count > 0) Refresh();
        return new LetGo(gone, failed);
    }

    /// <summary>Mods are going into a game right now: no version's file is taken away under it.</summary>
    volatile bool _applying;
    public bool Applying => _applying;

    public void Refresh()
    {
        LookAgain();
        Forget();
    }

    void Forget()
    {
        _all = null;
        _library = null;
        _plugins = null;
        _hinted.Clear();
    }

    // ---- plugins: pages of tools for one game, added like mods but made of code

    List<PluginInfo>? _plugins;
    readonly List<StrayPlugin> _stray = [];

    /// <summary>What config.json has for each plugin that was added with a yes: its id, and the hash of every file it had then.</summary>
    const string AddedPlugins = "added_plugins";

    void RecordPlugin(PluginInfo installed)
    {
        if (_config[AddedPlugins] is not JsonObject all) _config[AddedPlugins] = all = new JsonObject();
        all[installed.Id] = Hashing.Sha256Text(installed.About);
        SaveConfig();
    }

    bool WasAdded(PluginInfo plugin) =>
        Path.GetFileName(plugin.Location) == plugin.Id && _config[AddedPlugins] is JsonObject all && all[plugin.Id] is JsonValue known && known.TryGetValue<string>(out var hash) && hash == Hashing.Sha256Text(plugin.About);

    /// <summary>What config.json has for each plugin that is switched off: its id. A plugin that isn't in it is on.</summary>
    const string PluginsOff = "plugins_off";

    /// <summary>The player switched it off: it is there, with its data and its updates, and none of its code is run.</summary>
    public bool PluginOff(string id) => (_config[PluginsOff] as JsonObject)?.ContainsKey(id) == true;

    /// <summary>Whoever runs the plugin has to stop or start it after this.</summary>
    public void SwitchPlugin(string id, bool on)
    {
        if (Plugins().All(p => p.Id != id)) throw new GdimmException($"There is no plugin '{id}'.");
        if (PluginOff(id) != on) return;
        if (on) ((JsonObject)_config[PluginsOff]!).Remove(id);
        else
        {
            if (_config[PluginsOff] is not JsonObject all) _config[PluginsOff] = all = new JsonObject();
            all[id] = true;
        }
        SaveConfig();
    }

    /// <summary>
    /// Managers before 0.9.1 kept no record of the plugins that were added, so the first start of a newer one writes down those that
    /// are there. It is done once: from then on config.json has the list, if only an empty one. A config.json that can't be read is
    /// no reason to do it again, and a mod can't get at that file (OffLimits).
    /// </summary>
    void RecordPluginsOnce()
    {
        if (_config.ContainsKey(AddedPlugins) || _unreadable) return;
        _config[AddedPlugins] = new JsonObject();
        try
        {
            RecordPluginsThere(PlantedByMods());
            SaveConfig();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // a home that can't be written to: it is so for this run
    }

    /// <summary>The secret that this home marks the records of its games with (RecordKey). Without it the records are as good as somebody else's: the player is asked.</summary>
    string KeyFile => Path.Combine(Home, "record.key");
    /// <summary>In config.json: the records that were there before they had a mark have been looked at. It is done once.</summary>
    const string RecordsMarked = "records_marked";

    RecordKey? _key;
    /// <summary>The secret isn't on the disk: the records it would mark were nobody's at the next start.</summary>
    bool _keyIsLost;
    /// <summary>There is a file with one, and it can't be read now: it isn't written over.</summary>
    bool _keyIsShut;
    RecordKey Key => _key ??= ReadKey();

    RecordKey ReadKey()
    {
        string? secret = null;
        _keyIsShut = false;
        try
        {
            using var reader = new StreamReader(SafeFile.OpenRead(KeyFile, FileShare.ReadWrite | FileShare.Delete));
            if (reader.ReadToEnd().Trim() is var text && RecordKey.IsSecret(text)) secret = text;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _keyIsShut = SafeFile.Look(KeyFile) == Thing.File; }
        _keyIsLost = secret is null;
        return new RecordKey(secret ?? RecordKey.NewSecret(), Canon);
    }

    /// <param name="before">the games this home had choices for already: one of their records can be its own and have no mark</param>
    /// <returns>whether this is the first start of a manager that marks records. Only then are old ones looked at, and only those that are there</returns>
    bool MakeKeyOnce(out IReadOnlySet<string> before)
    {
        before = (_config["games"] as JsonObject ?? []).Select(g => Canon(g.Key)).ToHashSet();
        var first = !_unreadable && !_config.ContainsKey(RecordsMarked) && SafeFile.Look(KeyFile) == Thing.Nothing;
        try
        {
            if (Key is not null && _keyIsLost && !_keyIsShut)
            {
                // it isn't there, or is no such key: a new one
                using (var file = SafeFile.Create(KeyFile))
                {
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    file.Write(System.Text.Encoding.ASCII.GetBytes(RecordKey.NewSecret() + "\n"));
                    file.Flush(true);
                }
                _key = null;
                _ = Key;
            }
            if (_unreadable || _config.ContainsKey(RecordsMarked)) return false;
            SaveConfig(() => _config[RecordsMarked] = true);
            return first && !_keyIsLost;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }      // a home that can't be written to: Apply says so (KeepsKey)
    }

    /// <summary>
    /// At the first start: every game that can be found now and that this home had choices for. Its record gets the mark when it has none, or the one
    /// that the test builds of 0.9.5 gave it. A game that isn't there now has to be decided on when it is back: who knows from where its folder comes then.
    /// </summary>
    void AdoptThere(IReadOnlySet<string> before, string? old)
    {
        try
        {
            foreach (var game in Games())
            {
                if (game.Context is not { } ctx || !before.Any(b => Canon(b) == game.Game.Key)) continue;
                var found = Records.Look(ctx, Key);
                if (found.Problem is not { CanUse: true } || found.Busy) continue;
                // a test build has marked what was this home's already. What has no mark now isn't
                static string? By(JsonObject? o) => (o?["written_by"] as JsonValue)?.ToString();
                if (found.Root is not null && By(found.Root) != old || found.Lines.Any(l => l.ContainsKey("mark") || By(l) is { } by && by != old)) continue;
                if (old is not null && found.Lines.Count > 0 && found.Lines.All(l => By(l) != old)) continue;
                var stamp = GameState.StampOf(ctx);
                try { Records.Mark(ctx, Key, found, takenOver: false); }
                catch (GdimmException) { continue; }      // it can't be written now: the player is asked, and says "use it"
                // what is remembered of these records is remembered by what they are known by
                if (GameConfig(game.Game.Key)["seen_build"] is JsonObject seen && seen["records"]?.ToString() == stamp) seen["records"] = GameState.StampOf(ctx);
            }
            SaveConfig(() =>
            {
                foreach (var name in new[] { "record_mark", "unmarked_records" }) _config.Remove(name);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException or JsonException or InvalidOperationException) { }      // each is asked about then
    }

    // ---- a record that isn't this home's (Records)

    /// <summary>
    /// What has to be decided before anything is done with a game: its folder has a record that isn't this home's, or that isn't as it should be.
    /// Null when there is nothing to decide. Only reads.
    /// </summary>
    public RecordClaims? RecordToDecide(GameInfo game)
    {
        if (game.Context is not { } ctx) return null;
        var found = Records.Look(ctx, Key);
        return found.Problem is null ? null : Records.Claims(ctx, found);
    }

    /// <summary>"Use it": the record is this home's from here on, with all it says, and what it says is done by the same rules as ever.</summary>
    /// <param name="shown">what the player was shown (RecordToDecide): when it isn't that any more, nothing is used</param>
    public void UseRecord(GameInfo game, RecordClaims shown)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        KeepsKey();
        var found = Records.Look(ctx, Key);
        if (found.Problem is not { } problem) throw new GdimmException($"The record in {game.Game.Name}'s folder is this manager's own: there is nothing to decide.");
        if (!problem.CanUse) throw problem;
        if (found.Busy) throw new GdimmException($"Another GDIMM is applying mods to {game.Game.Name} right now. Wait until it is done, then try again.");
        if (found.Stamp != shown.Stamp) throw new GdimmException($"The record in {game.Game.Name}'s folder has changed since it was shown. It wasn't used: look at it again.");
        Records.Mark(ctx, Key, found, takenOver: true);
    }

    /// <summary>For the tests: a record that a test has written or changed by hand counts as this home's own.</summary>
    internal void MarkRecord(GameContext ctx) => Records.Mark(ctx, Key, Records.Look(ctx, Key), takenOver: false);

    /// <summary>What happens to the mods' files when the record is put away, as the player is told before and after.</summary>
    public const string AwayMeans = "Files that the other manager's mods put in stay where they are, as part of the game as it is now.";
    public static string AwayMeansFor(GameInfo game) => AwayMeans + (RunBySteam(game) ? " Steam's \"Verify integrity of game files\" gives back Steam's own." : " Repairing or reinstalling the game gives back its own.");

    /// <summary>A record that has to be decided on, and one that the player took over: who said "use it" by mistake can still say the other.</summary>
    public bool CanPutRecordAway(GameInfo game) => game.Context is { } ctx && Records.Look(ctx, Key) is var found && (found.Problem is not null || found.State is { TakenOver: true });

    /// <summary>"Put it away": the whole .gdimm goes into the set-aside folder, and the game is taken as it is now.</summary>
    /// <returns>the folder it is in now</returns>
    public string PutRecordAway(GameInfo game)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        if (!CanPutRecordAway(game)) throw new GdimmException($"The record in {game.Game.Name}'s folder is this manager's own. To take its mods out, switch them off and apply.");
        var place = Records.PutAway(ctx, SetAsideOf(game.Game.Key));
        try { if (ctx.PrefixDir is { } prefix) OverrideBook.Forget(prefix, ctx); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // the prefix's list still names the game: then All off sets those back
        return place;
    }

    /// <summary>Before a record is written: the secret it is marked with has to last, or the next start finds it somebody else's.</summary>
    void KeepsKey()
    {
        _ = Key;
        if (!_keyIsLost) return;
        _key = null;
        MakeKeyOnce(out _);
        if (_keyIsLost) throw new GdimmException($"GDIMM can't write to its own folder, {Home}, or can't read what it keeps there, so it couldn't tell later that this game's mods are its own. Nothing was changed.");
    }

    /// <summary>Takes every plugin folder there is for one that was added. Only for the above, and for tests that put a plugin there by hand.</summary>
    internal void RecordPluginsThere((HashSet<string> Folders, bool Sure)? planted = null)
    {
        Plugins();
        foreach (var stray in _stray.ToList())
            if (Path.GetFileName(stray.Folder) == stray.Plugin.Id && (planted is not { } p || Vouched(stray.Plugin.Id) || p.Sure && !p.Folders.Contains(stray.Plugin.Id))) RecordPlugin(stray.Plugin);
        Refresh();
    }

    /// <summary>A plugin that the choices know from a real adding: its keys, or where it came from. Most have neither.</summary>
    bool Vouched(string id) => (_config["signed_plugins"] as JsonObject)?.ContainsKey(id) == true || (_config["sources"] as JsonObject)?.ContainsKey("plugin:" + id) == true;

    /// <summary>
    /// Until 0.9.1 a mod's step could put files among the plugins. Such a folder must not be taken over with the real ones at the
    /// first start, and it gives itself away: a game's record has its files as a mod's. When a game's record can't be read, nothing
    /// is sure, and only plugins that the choices know otherwise are taken over; the rest wait under Settings for a yes.
    /// </summary>
    (HashSet<string> Folders, bool Sure) PlantedByMods()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sure = true;
        var plugins = Path.TrimEndingDirectorySeparator(Path.GetFullPath(PluginsDir)) + Path.DirectorySeparatorChar;
        try
        {
            foreach (var game in Games())
            {
                if (game.Context is not { } ctx) continue;
                var state = State(ctx);
                foreach (var entry in state.Files.Values)
                {
                    if (entry.Root == "game" || ctx.RootDir(entry.Root, out _) is not { } root) continue;
                    var abs = Path.GetFullPath(Path.Combine(root, entry.Rel));
                    if (abs.StartsWith(plugins, StringComparison.OrdinalIgnoreCase)) found.Add(abs[plugins.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException or JsonException or InvalidOperationException) { sure = false; }
        return (found, sure);
    }

    /// <summary>Folders among the plugins that the player didn't add, or that were changed since: none of them is loaded.</summary>
    public IReadOnlyList<StrayPlugin> StrayPlugins()
    {
        Plugins();
        return [.. _stray];
    }

    /// <summary>Deletes such a folder, with all that is in it.</summary>
    public void RemoveStray(string folder)
    {
        var stray = StrayPlugins().FirstOrDefault(s => s.Folder == folder) ?? throw new GdimmException($"{folder} is not a plugin's folder that nobody added.");
        try
        {
            // a link goes, and not what it leads to
            if (new DirectoryInfo(stray.Folder).LinkTarget is not null) Directory.Delete(stray.Folder);
            else AtomicFile.DeleteFolder(stray.Folder);
            // it was added once, and now it is gone: added again, it is on like any other
            if (stray.Changed && PluginOff(stray.Plugin.Id))
            {
                ((JsonObject)_config[PluginsOff]!).Remove(stray.Plugin.Id);
                SaveConfig();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new GdimmException($"{stray.Folder} couldn't be deleted: {e.Message}"); }
        finally { Refresh(); }
    }

    /// <summary>The plugins that were added with a yes, and are still as they were then. Nothing else is ever loaded.</summary>
    public IReadOnlyList<PluginInfo> Plugins()
    {
        if (_plugins is not null) return _plugins;
        var found = new List<PluginInfo>();
        _stray.Clear();
        void Take(string dir)
        {
            var plugin = PluginInfo.Open(dir);
            if (WasAdded(plugin)) found.Add(plugin);
            else _stray.Add(new StrayPlugin(dir, plugin, Changed: (_config[AddedPlugins] as JsonObject)?.ContainsKey(plugin.Id) == true && Path.GetFileName(dir) == plugin.Id));
        }
        if (Directory.Exists(PluginsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(PluginsDir).OrderBy(d => d, StringComparer.Ordinal))
            {
                if (dir.EndsWith(".gdimm-old", StringComparison.Ordinal) && !Directory.Exists(dir[..^".gdimm-old".Length]))
                {
                    // an update moved the plugin aside and neither finished nor put it back: it is the plugin still
                    try { Directory.Move(dir, dir[..^".gdimm-old".Length]); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                    try { Take(dir[..^".gdimm-old".Length]); } catch (GdimmException) { }
                    continue;
                }
                if (dir.EndsWith(".gdimm-new", StringComparison.Ordinal) || dir.EndsWith(".gdimm-old", StringComparison.Ordinal)) continue;
                try
                {
                    Take(dir);
                }
                catch (GdimmException e)
                {
                    LibraryProblems.Add(e.Message);
                }
            }
        }
        return _plugins = found;
    }

    public IReadOnlyList<PluginInfo> PluginsFor(string gameKey) => [.. Plugins().Where(p => Canon(p.Game.Key) == Canon(gameKey))];

    AddResult? AddPlugin(string path, Func<OtherSigner, bool?>? takes)
    {
        var plugin = PluginInfo.Open(path);
        plugin.Signatures.Check(plugin.Label);
        if (plugin.MinManager is { } min && min > ModVersion.Parse(ManagerInfo.Version))
            throw new GdimmException($"{plugin.Name} needs GDIMM {min} or newer; this is {ManagerInfo.Version}.");
        var existing = Plugins().FirstOrDefault(p => p.Id == plugin.Id);
        if (existing is null) (_config[PluginsOff] as JsonObject)?.Remove(plugin.Id);      // a choice about one whose folder was deleted by hand isn't about this one
        string StillOff() => PluginOff(plugin.Id) ? " It is still switched off." : "";
        var known = KnownKeys("plugin", plugin.Id, "");
        if (OtherSignerOf(plugin) is { } other && !Takes(other, takes)) return null;
        string message;
        if (existing is null) message = $"Added the plugin {plugin.Label} for {plugin.Game.Name}. A plugin is a program: it runs inside the manager, with your rights.";
        else if (existing.ContentId == plugin.ContentId && existing.Version.Equals(plugin.Version)) return new AddResult($"{plugin.Label} is already there." + StillOff(), plugin.Game.Key, null, existing) { New = false };
        else if (OlderVersions.TestsOfOne(plugin.Version, existing.Version)) message = $"Replaced the test build of the plugin {existing.Label} with {plugin.Version}.";
        else if (plugin.Version > existing.Version) message = $"Updated the plugin {plugin.Name}: {existing.Version} → {plugin.Version}.";
        else if (plugin.Version.Equals(existing.Version)) message = $"Replaced the plugin {plugin.Label} with another build of the same version number ({existing.ContentId} → {plugin.ContentId}).";
        else message = $"Went back from the plugin {plugin.Name} {existing.Version} to {plugin.Version}.";
        Directory.CreateDirectory(PluginsDir);
        var installed = plugin.InstallInto(PluginsDir);
        RecordPlugin(installed);
        Remember("plugin", plugin.Id, "", known, plugin.Signatures, plugin.Version);
        SignedPlugin(plugin.Id, plugin.Signatures);
        Refresh();
        return new AddResult(message + StillOff() + SignedNote(known, plugin.Signatures, plugin.Version), Canon(plugin.Game.Key), null, installed);
    }

    public void RemovePlugin(string id)
    {
        var plugin = Plugins().FirstOrDefault(p => p.Id == id) ?? throw new GdimmException($"There is no plugin '{id}'.");
        try
        {
            AtomicFile.DeleteFolder(plugin.Location);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // on Windows a loaded library can't be deleted: it goes when the manager is closed
            SafeFile.WriteText(Path.Combine(plugin.Location, "plugin.json"), "");
            (_config[AddedPlugins] as JsonObject)?.Remove(id);
            (_config[PluginsOff] as JsonObject)?.Remove(id);
            ForgetKeys("plugin", id, "");
            throw new GdimmException($"{plugin.Name} is in use. Close the manager and start it again: it will be gone then.");
        }
        (_config[AddedPlugins] as JsonObject)?.Remove(id);
        (_config[PluginsOff] as JsonObject)?.Remove(id);
        SetSource("plugin", id, "", null);
        ForgetKeys("plugin", id, "");
        Refresh();
    }

    // ---- where a mod or plugin that names no feed of its own was installed from: asked for newer versions in the feed's place

    /// <param name="kind">"mod" or "plugin"</param>
    /// <param name="gameKey">the mod's game: two games can each have a mod of one id, from different makers. A plugin's id is its own</param>
    public string? SourceOf(string kind, string id, string gameKey) => (_config["sources"] as JsonObject)?[SourceKey(kind, id, gameKey)]?.GetValue<string>();

    string SourceKey(string kind, string id, string gameKey) => kind == "plugin" ? "plugin:" + id : "mod:" + Canon(gameKey) + "/" + id;

    void SetSource(string kind, string id, string gameKey, string? address)
    {
        if (SourceOf(kind, id, gameKey) == address) return;
        if (_config["sources"] is not JsonObject sources) _config["sources"] = sources = new JsonObject();
        if (address is null) sources.Remove(SourceKey(kind, id, gameKey));
        else sources[SourceKey(kind, id, gameKey)] = address;
        SaveConfig();
    }

    static string HostOf(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : address;

    /// <summary>After something was added from an address. Returns what the player should know about newer versions of it, if anything.</summary>
    /// <param name="again">the address, when it can be asked again; null for a link to one file</param>
    public string? RememberSource(AddResult added, string? again)
    {
        var (kind, id) = added.Plugin is { } plugin ? ("plugin", plugin.Id) : ("mod", added.ModId!);
        var feed = kind == "plugin" ? added.Plugin!.Updates : ModsFor(added.GameKey).FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Updates;
        if (feed is not null) return null;
        var before = SourceOf(kind, id, added.GameKey);
        // the address something came from first stays the one that is asked: another address that brings the same thing, or
        // a later version of it, doesn't take its place without the player having been told
        if (again is not null && before is not null && before != again)
            return $"Newer versions of it are still looked for where it came from first ({HostOf(before)}), not at this address.";
        if (again is not null && added.New) SetSource(kind, id, added.GameKey, again);
        return SourceOf(kind, id, added.GameKey) is null && added.New ? "Newer versions won't be looked for automatically: it names no address for them, and it came from a link to one file." : null;
    }

    // ---- who signed what: the keys of the newest version of a mod or plugin that was added. A file is compared with them

    /// <summary>What is remembered of a mod's or plugin's signatures.</summary>
    /// <param name="Each">fingerprint → the version it was first seen with. More than one set when two games that both have a mod of
    /// this id were joined since: they may be from different people, so a file has to fit each of them</param>
    /// <param name="From">the version that this was taken from; null when there was none yet</param>
    sealed record Known(IReadOnlyList<IReadOnlyDictionary<string, string>> Each, ModVersion? From)
    {
        public bool Any => Each.Count > 0;
        public bool Fits(IReadOnlyList<string> keys) => Any && Each.All(set => keys.Any(set.ContainsKey));
        /// <summary>Only a newer version than the one the keys are from changes what is remembered. With an older file a key that was given up would come back.</summary>
        public bool Newer(ModVersion version) => From is null || version > From;
        public string? Since(string key) => Each.Select(set => set.GetValueOrDefault(key)).FirstOrDefault(v => v is not null);
        public string Shown => string.Join(" and ", Each.SelectMany(set => set.Keys).Distinct().Order(StringComparer.Ordinal).Select(Signatures.Short));
    }

    /// <summary>The places in config.json's "keys" that are about this one. A mod's game can have been joined with another since.</summary>
    List<string> KeyPlaces(string kind, string id, string gameKey) =>
        [.. (_config["keys"] as JsonObject ?? []).Select(p => p.Key).Where(k => kind == "plugin" ? k == "plugin:" + id
            : k.StartsWith("mod:", StringComparison.Ordinal) && k.LastIndexOf('/') is > 3 and var at && k[(at + 1)..] == id && Canon(k[4..at]) == Canon(gameKey))];

    /// <summary>The places about a mod of this id under any other game.</summary>
    List<string> KeyPlacesElsewhere(string id, string gameKey) =>
        [.. (_config["keys"] as JsonObject ?? []).Select(p => p.Key).Where(k => k.StartsWith("mod:", StringComparison.Ordinal) && k.LastIndexOf('/') is > 3 and var at && k[(at + 1)..] == id && Canon(k[4..at]) != Canon(gameKey))];

    /// <param name="elsewhere">what is remembered of a mod of this id under other games, and not of this game's</param>
    Known KnownKeys(string kind, string id, string gameKey, bool elsewhere = false)
    {
        var sets = new List<IReadOnlyDictionary<string, string>>();
        var from = new List<ModVersion>();
        var places = elsewhere ? KeyPlacesElsewhere(id, gameKey) : KeyPlaces(kind, id, gameKey);
        var unsaid = places.Count == 0;
        foreach (var place in places)
        {
            if (_config["keys"]![place] is not JsonObject entry) continue;
            if (ModVersion.TryParse(entry["version"]?.ToString(), out var version)) from.Add(version);
            else unsaid = true;
            var set = entry.Where(k => k.Key != "version").ToDictionary(k => k.Key, k => k.Value?.ToString() ?? "", StringComparer.Ordinal);
            if (set.Count > 0) sets.Add(set);
        }
        // nothing says it: what is there now was taken for what it is without a key
        if (elsewhere && from.Count == 0) from.Add(ModVersion.Parse("0"));
        if (unsaid && !elsewhere) from.AddRange(kind == "plugin" ? Plugins().Where(p => p.Id == id).Select(p => p.Version) : VersionsOf(gameKey, id).Select(p => p.Manifest.Version));
        return new Known(sets, from.Max());
    }

    /// <summary>After a file was added. For one that never was signed nothing is written down.</summary>
    /// <param name="known">how it was before the file was added</param>
    void Remember(string kind, string id, string gameKey, Known known, Signatures signed, ModVersion version)
    {
        var places = KeyPlaces(kind, id, gameKey);
        if (!known.Newer(version) || !signed.Signed && places.Count == 0) return;
        if (_config["keys"] is not JsonObject all) _config["keys"] = all = new JsonObject();
        foreach (var place in places) all.Remove(place);
        var entry = new JsonObject { ["version"] = version.ToString() };
        foreach (var key in signed.Keys) entry[key] = known.Since(key) ?? version.ToString();
        all[kind == "plugin" ? "plugin:" + id : $"mod:{gameKey}/{id}"] = entry;
        SaveConfig();
    }

    void ForgetKeys(string kind, string id, string gameKey)
    {
        foreach (var place in KeyPlaces(kind, id, gameKey)) ((JsonObject)_config["keys"]!).Remove(place);
        if (kind == "plugin") (_config["signed_plugins"] as JsonObject)?.Remove(id);
        SaveConfig();
    }

    /// <summary>An added plugin is a folder, without the file's signatures: which keys that file had is only for showing.</summary>
    void SignedPlugin(string id, Signatures signed)
    {
        if (_config["signed_plugins"] is not JsonObject all)
        {
            if (!signed.Signed) return;
            _config["signed_plugins"] = all = new JsonObject();
        }
        if (signed.Signed) all[id] = string.Join(' ', signed.Keys);
        else all.Remove(id);
        SaveConfig();
    }

    OtherSigner? OtherSignerOf(PluginInfo plugin) =>
        Plugins().Any(p => p.Id == plugin.Id && p.ContentId == plugin.ContentId && p.Version.Equals(plugin.Version)) ? null      // it is there already: nothing would be put in
        : OtherSignerOf("plugin", plugin.Id, "", plugin.Label, plugin.Version, plugin.Signatures, plugin.About, OtherMakerOf(plugin)) ?? OtherMakerOf(plugin);

    OtherSigner? OtherSignerOf(Package package)
    {
        var m = package.Manifest;
        return VersionsOf(m.Game.Key, m.Id).Any(p => p.Manifest.Version.Equals(m.Version) && p.ContentId == package.ContentId) ? null
            : OtherSignerOf("mod", m.Id, m.Game.Key, package.Label, m.Version, package.Signatures, package.About, OtherMakerOf(package, nameIsEnough: true)) ?? OtherMakerOf(package);
    }

    static bool SameText(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
    static bool Shared(IReadOnlyList<string> a, IReadOnlyList<string> b) => a.Any(x => b.Any(y => SameText(x, y)));
    static string By(IReadOnlyList<string> authors) => authors.Count == 0 ? "" : $", by “{Manifest.Clean(string.Join(", ", authors))}”";

    /// <summary>
    /// Nobody hands out ids, so two makers can have taken the same one, and the file of the one would take the other's place. Where
    /// a key says that it is the same maker nothing is asked. A plugin is a program and its id counts for every game: another
    /// name or other people are enough for a question.
    /// </summary>
    OtherSigner? OtherMakerOf(PluginInfo plugin)
    {
        if (KnownKeys("plugin", plugin.Id, "").Fits(plugin.Signatures.Keys) || Plugins().FirstOrDefault(p => p.Id == plugin.Id) is not { } existing) return null;
        var (name, people) = (!SameText(plugin.Name, existing.Name), plugin.Authors.Count > 0 && existing.Authors.Count > 0 && !Shared(plugin.Authors, existing.Authors));
        return !name && !people ? null : OtherMaker("plugin", plugin.Id, plugin.Label, plugin.Authors, plugin.Signatures.Contents(plugin.About), name, people, existing.Label, existing.Authors,
            "If you add it, it takes the place of the one you have.");
    }

    /// <summary>
    /// For a mod it takes other people, from files that say who made them, and one version in the list that shares somebody
    /// is enough. Another name alone is no question: makers rename their mods, and the version before is kept.
    /// </summary>
    /// <param name="nameIsEnough">for a file whose key is another one too: then the name is worth a word</param>
    OtherSigner? OtherMakerOf(Package package, bool nameIsEnough = false)
    {
        var m = package.Manifest;
        var versions = VersionsOf(m.Game.Key, m.Id);
        if (versions.Count == 0 || KnownKeys("mod", m.Id, m.Game.Key).Fits(package.Signatures.Keys)) return null;
        var name = !versions.Any(v => SameText(v.Manifest.Name, m.Name));
        var people = m.Authors.Count > 0 && versions.Any(v => v.Manifest.Authors.Count > 0) && !versions.Any(v => Shared(v.Manifest.Authors, m.Authors));
        if (!people && !(name && nameIsEnough)) return null;
        var existing = ModsFor(m.Game.Key).First(p => p.Manifest.Id == m.Id);
        // the one in use may say nothing about its makers: then one that does is named
        if (!name && existing.Manifest.Authors.Count == 0) existing = versions.First(v => v.Manifest.Authors.Count > 0);
        return OtherMaker("mod", m.Id, package.Label, m.Authors, package.Signatures.Contents(package.About), name, people, existing.Label, existing.Manifest.Authors,
            "If you add it, it counts as another version of the one you have and is the one in use.");
    }

    static OtherSigner OtherMaker(string kind, string id, string label, IReadOnlyList<string> authors, string contents, bool name, bool people, string existing, IReadOnlyList<string> existingAuthors, string then) =>
        new(kind, id, label, contents,
            $"“{label}”{By(authors)}\n\n" +
            $"A {kind} with this id ('{id}'){(name ? "" : " from somebody else")} is {(kind == "plugin" ? "installed" : "in your list")}{(name ? " under another name" : "")}: “{existing}”{By(existingAuthors)}.\n\n" +
            $"Nobody hands out these ids, so two makers can have taken the same one. It also happens when a maker renames a {kind} or hands it on to somebody else. {then} Add it only if you know that it is the same {kind}.")
        {
            Title = name ? "Another name than before" : "Somebody else's than before",
            Also = $"It also {(name && people ? "has another name and names other makers" : name ? "has another name" : "names other makers")}{(people ? $" ({Manifest.Clean(string.Join(", ", authors))})" : "")}: what you have is “{existing}”{By(existingAuthors)}.\n\n",
        };

    /// <param name="maker">what else is different about it, besides the key</param>
    OtherSigner? OtherSignerOf(string kind, string id, string gameKey, string label, ModVersion version, Signatures signed, string about, OtherSigner? maker = null)
    {
        var known = KnownKeys(kind, id, gameKey);
        // A game can be named in more than one way, and the manager takes two names for one game when they lead to the same
        // folder. So a file for "another game" with the id of a signed mod may be that mod under another name: the same
        // question, or it would step into the signed one's place without one
        if (kind == "mod" && KeyPlaces(kind, id, gameKey).Count == 0 && KnownKeys(kind, id, gameKey, elsewhere: true) is { Any: true } other && !other.Fits(signed.Keys))
            return new OtherSigner(kind, id, label, signed.Contents(about),
                $"“{label}”\n\n" +
                $"This file is {(signed.Signed ? $"signed with another key ({signed.Shown})" : "not signed")}, and it has the id of a mod you have for another game ('{id}'), which is signed with the key {other.Shown}.\n\n" +
                "Two mods can have one id when they are for different games. It is also what a file looks like that is made to take the other one's place: the manager takes two names for one game when they lead to the same folder. Add it only if you know that it is a mod of its own.");
        if (!known.Any || known.Fits(signed.Keys)) return null;
        // the label is whatever the file's maker wrote: it stands alone, so that it can't read as part of what the manager says
        return new OtherSigner(kind, id, label, signed.Contents(about),
            $"“{label}”\n\n" +
            $"This file is {(signed.Signed ? $"signed with another key ({signed.Shown})" : "not signed")}. What you have is signed with the key {known.Shown}.\n\n" +
            (maker?.Also ?? "") +
            "That happens when a maker lost their key or stopped signing. It is also what a file from somebody else looks like. Add it only if you know why it is so.\n\n" +
            (!known.Newer(version) ? $"It is not newer than what you have had ({known.From}). If you add it, newer versions are still expected to have the key you have."
            : signed.Signed ? "If you add it, its key is the one that counts from then on: later versions are expected to have it."
            : "If you add it, no key counts from then on: later versions are added without this question, whoever they are from."));
    }

    static bool Takes(OtherSigner other, Func<OtherSigner, bool?>? takes) => takes?.Invoke(other) ?? throw new GdimmException($"{other.Question}\n\nIt was not added.");

    /// <summary>What adding says about a signature, after what it did.</summary>
    static string SignedNote(Known known, Signatures signed, ModVersion version)
    {
        var newer = known.Newer(version);
        if (!known.Any) return !signed.Signed ? "" : $" It is signed (key {signed.Shown})." + (newer ? " Later versions are compared with that key." : " It is not newer than what you have had, so later versions are not compared with that key.");
        if (known.Fits(signed.Keys)) return " It is signed with the same key as before." + (newer && signed.Keys.Any(k => known.Since(k) is null) ? " It has a new key as well, which is known from now on." : "");
        return !newer ? $" Newer versions are still expected to have the key {known.Shown}."
            : signed.Signed ? $" Later versions are compared with its key ({signed.Shown}) from now on." : " It is not signed, so later versions are not compared with a key any more.";
    }

    /// <summary>One line about the signature of a file that isn't added yet, for a question.</summary>
    public string SignedLine(string kind, string id, string gameKey, IReadOnlyList<string> keys)
    {
        var known = KnownKeys(kind, id, gameKey);
        var shown = new Signatures(keys, false).Shown;
        return keys.Count == 0 ? known.Any ? "Not signed, and the one you have is." : "Not signed."
            : !known.Any ? $"Signed (key {shown}). That doesn't say who made it, but a later version from somebody else would be noticed."
            : known.Fits(keys) ? $"Signed with the same key as the one you have ({shown})."
            : $"Signed with another key than the one you have ({shown}).";
    }

    /// <summary>For the details of a mod in the list.</summary>
    public string SignatureOf(Package mod) =>
        mod.Signatures.Wrong ? "Its signature doesn't fit: the file was changed after it was signed"
        : SignatureOf(mod.Signatures.Keys, KnownKeys("mod", mod.Manifest.Id, mod.Manifest.Game.Key), mod.Manifest.Version.ToString());

    /// <summary>For the details of an added plugin.</summary>
    public string SignatureOf(PluginInfo plugin) =>
        SignatureOf((_config["signed_plugins"] as JsonObject)?[plugin.Id]?.ToString().Split(' ') ?? [], KnownKeys("plugin", plugin.Id, ""), plugin.Version.ToString());

    static string SignatureOf(IReadOnlyList<string> keys, Known known, string version)
    {
        if (keys.Count == 0) return "Not signed";
        var since = keys.Select(known.Since).OfType<string>().ToList();
        return $"Signed, key {new Signatures(keys, false).Shown}" + (!known.Any ? "" : since.Count == 0 ? ": not the key that newer versions are expected to have"
            : since.FirstOrDefault(v => v != version) is { } other ? $": the same key as version {other}" : ": first seen with this version");
    }

    // ---- what the player chose for the manager itself

    public string Option(string key, string fallback) => (_config["options"] as JsonObject)?[key]?.GetValue<string>() ?? fallback;

    /// <summary>Whether pages on thunderstore.io are looked up, when one is pasted and for newer versions of what came from one. Off unless it was switched on.</summary>
    public bool AsksThunderstore => Option("thunderstore", "false") == "true";

    public void SetOption(string key, string value)
    {
        if (_config["options"] is not JsonObject options) _config["options"] = options = new JsonObject();
        options[key] = value;
        SaveConfig();
    }

    public IReadOnlyList<Package> ModsFor(string gameKey) => [.. Library().Where(p => Canon(p.Manifest.Game.Key) == Canon(gameKey))];

    static string SafeName(string text) => Regex.Replace(text, @"[^A-Za-z0-9._ -]", "_").Trim();

    static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    /// <summary>What a hostile or damaged file makes the reading of it throw is a sentence for the player, whatever it was.</summary>
    internal static T Reading<T>(string path, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"{Path.GetFileName(path)}: {e.Message}");
        }
        catch (Exception e) when (e is not (GdimmException or OutOfMemoryException))
        {
            throw new GdimmException($"{Path.GetFileName(path)} is damaged, or is not a file for GDIMM. Download it again.");
        }
    }

    /// <summary>The mods and plugins inside a zip, unpacked into the folder.</summary>
    static List<string> Unpack(string path, string folder)
    {
        if (ZipList.TooLong(path) is { } tooLong) throw new GdimmException($"{Path.GetFileName(path)} can't be added: {tooLong}.");
        using var zip = ZipFile.OpenRead(path);
        var files = new List<string>();
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase)))
        {
            files.Add(Path.Combine(folder, Guid.NewGuid().ToString("N") + Path.GetExtension(entry.Name).ToLowerInvariant()));
            entry.ExtractToFile(files[^1]);
        }
        return files.Count > 0 ? files : throw new GdimmException($"{Path.GetFileName(path)} has no {ManagerInfo.PackageExtension} file in it. If it is a mod made for something else, import it: gdimm-cli import FILE --game GAME, or drop it on the window.");
    }

    static string TemporaryFolder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "gdimm-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>
    /// Adds a file, or what is inside a zip, one after the other: each is asked about, if it has to be, as things stand when
    /// its turn comes, because the one before it can have changed what is known. What is said no to stays out.
    /// </summary>
    /// <param name="plugin">a plugin is a program: whether to add it. null: it was agreed to already</param>
    /// <param name="signer">whether to add a file that isn't signed as what is there. For a plugin this takes the other question's place</param>
    /// <param name="declined">what was said no to; the same set for all the files that are added in one go</param>
    public async IAsyncEnumerable<AddResult> AddAsking(string path, Func<PluginInfo, Task<bool>>? plugin, Func<OtherSigner, Task<bool>> signer, ISet<string> declined)
    {
        var folder = IsZip(path) ? TemporaryFolder() : null;
        try
        {
            foreach (var file in folder is null ? [path] : Reading(path, () => Unpack(path, folder)))
            {
                OtherSigner? agreed = null;
                while (true)
                {
                    var (contents, program, other) = Reading(file, () => LookAt(file));
                    if (declined.Contains(contents)) break;
                    if (other is null || other == agreed)
                    {
                        if (program is not null && agreed is null && plugin is not null && !await plugin(program)) declined.Add(contents);
                        else foreach (var result in Add(file, o => o == agreed ? true : null)) yield return result;
                        break;
                    }
                    if (!await signer(other))
                    {
                        declined.Add(contents);
                        break;
                    }
                    agreed = other;      // and looked at once more: another GDIMM may have added something while the question stood there
                }
            }
        }
        finally
        {
            if (folder is not null) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>What there is to ask about a file. One whose signature doesn't fit can't be added, so nobody is asked about it.</summary>
    (string Contents, PluginInfo? Plugin, OtherSigner? Other) LookAt(string file)
    {
        LookAgain();
        if (PluginInfo.IsPluginFile(file))
        {
            var plugin = PluginInfo.Open(file);
            plugin.Signatures.Check(plugin.Label);
            return (plugin.Signatures.Contents(plugin.About), plugin, OtherSignerOf(plugin));
        }
        var package = Package.Open(file);
        package.Signatures.Check(package.Label);
        Import.CheckAdded(package);
        return (package.Signatures.Contents(package.About), null, OtherSignerOf(package));
    }

    /// <summary>
    /// Adds a .gdimod or .gdiplugin, or every one of them inside a zip, to the library. A newer version replaces the one
    /// that is there. It asks nobody whether a plugin is wanted: <see cref="AddAsking"/> does.
    /// </summary>
    /// <param name="takes">what a person says to a file that isn't signed as what is there: true adds it, false leaves it out.
    /// Without an answer (null, or nobody to ask) nothing is added and that is an error, so whoever adds by itself never takes one</param>
    public IReadOnlyList<AddResult> Add(string path, Func<OtherSigner, bool?>? takes = null) => Reading(path, () =>
    {
        LookAgain();
        if (PluginInfo.IsPluginFile(path)) return AddPlugin(path, takes) is { } plugin ? [plugin] : [];
        if (!IsZip(path)) return AddMod(path, takes) is { } mod ? [mod] : (IReadOnlyList<AddResult>)[];
        var folder = TemporaryFolder();
        try { return [.. Unpack(path, folder).SelectMany(file => Add(file, takes))]; }
        finally { Directory.Delete(folder, recursive: true); }
    });

    AddResult? AddMod(string path, Func<OtherSigner, bool?>? takes)
    {
        var package = Package.Open(path);
        if (package.IsFolder) throw new GdimmException($"{path} is a folder: build it into a mod file first (gdimm-cli pack \"{path}\").");
        package.Signatures.Check(package.Label);
        Import.CheckAdded(package);
        var m = package.Manifest;
        var key = Canon(m.Game.Key);
        var known = KnownKeys("mod", m.Id, key);
        var inUse = ModsFor(key).FirstOrDefault(p => p.Manifest.Id == m.Id);
        var sameNumber = VersionsOf(key, m.Id).FirstOrDefault(p => p.Manifest.Version.Equals(m.Version));
        var newer = inUse is not null && OlderVersions.IsNewer(package, inUse);
        string message, kept = "";
        if (sameNumber is not null && sameNumber.ContentId == package.ContentId)
        {
            package.VerifyAll();
            // this very file is here already; adding it again says "this is the one I want"
            if (inUse == sameNumber) message = $"{package.Label} is already in the list.";
            else
            {
                UseVersion(key, m.Id, m.Version.ToString());
                message = $"{package.Label} was already in the list, and is the version in use again. {inUse!.Manifest.Version} is kept.";
            }
            return new AddResult(message, key, m.Id) { New = false };
        }
        if (OtherSignerOf(package) is { } other && !Takes(other, takes)) return null;
        if (inUse is null) message = $"Added {package.Label} for {m.Game.Name}.";
        else if (sameNumber is not null)
            message = $"Replaced {package.Label} with another build of the same version number ({sameNumber.ContentId} → {package.ContentId}). Whoever made it forgot to raise the version: check that your friends have this same file.";
        else if (OlderVersions.TestsOfOne(m.Version, inUse.Manifest.Version)) message = $"Replaced the test build {inUse.Label} with {m.Version}, which was made {(newer ? "later" : "earlier")}.";
        else if (newer) message = $"Updated {m.Name}: {inUse.Manifest.Version} → {m.Version}.";
        else message = $"Went back from {m.Name} {inUse.Manifest.Version} to {m.Version}.";
        if (inUse is not null && sameNumber is null) kept = newer ? $" {inUse.Manifest.Version} is kept, in case you want to go back." : $" {inUse.Manifest.Version} is kept.";

        var dir = Path.Combine(ModsDir, SafeName(m.Game.Key.Replace(':', '-') + " " + m.Game.Name));
        Directory.CreateDirectory(dir);
        var destination = Path.Combine(dir, SafeName($"{m.Id} {m.Version}") + ManagerInfo.PackageExtension);
        var copy = destination + ".gdimm-new";
        try
        {
            // checked is what was copied: the file it came from could be another one by now
            SafeFile.Copy(path, copy);
            var copied = Package.Open(copy);
            copied.VerifyAll();
            if (copied.Signatures.Contents(copied.About) != package.Signatures.Contents(package.About)) throw new GdimmException($"{package.Label} was changed while it was being added. Try again.");
            if (sameNumber is not null && File.Exists(sameNumber.Location)) File.Delete(sameNumber.Location);
            File.Move(copy, destination, overwrite: true);
        }
        finally
        {
            AtomicFile.Delete(copy);
        }
        Remember("mod", m.Id, m.Game.Key, known, package.Signatures, m.Version);
        Refresh();
        // the file someone adds is the one they mean to use, whether it is newer or older than what was there
        UseVersion(key, m.Id, m.Version.ToString());
        var letGo = MakeRoom(key, m.Id);
        if (letGo.Gone.All(v => !v.Package.Manifest.Version.Equals(inUse?.Manifest.Version))) message += kept;
        if (letGo.Message() is { Length: > 0 } said) message += $" {said} Settings has the limit for older versions.";
        return new AddResult(message + SignedNote(known, package.Signatures, m.Version), Canon(key), m.Id);      // looking for the game can find that it is another one's twin
    }

    /// <summary>
    /// Takes a mod out of the list: every version of it, or one. What is in the game has to come out first
    /// (switch it off, or choose another version, and Apply).
    /// </summary>
    public void Remove(string gameKey, string modId, string? version = null)
    {
        var versions = VersionsOf(gameKey, modId);
        if (versions.Count == 0) throw new GdimmException($"There is no mod '{modId}' in the list.");
        var going = version is null ? versions : [.. versions.Where(p => p.Manifest.Version.ToString() == version)];
        if (going.Count == 0) throw new GdimmException($"There is no version {version} of {versions[0].Manifest.Name} in the list. It has: {string.Join(", ", versions.Select(p => p.Manifest.Version))}.");
        var ctx = Locate(Game(gameKey).Game, out _);
        // a record that has to be decided on has no mods of this manager's in the game
        var applied = ctx is null || RecordToDecide(Game(gameKey)) is { CanUse: true } ? null : State(ctx).Applied.FirstOrDefault(a => a.Id == modId);
        if (applied is not null && going.Any(p => p.ContentId == applied.ContentId))
            throw new GdimmException(version is null || versions.Count == 1
                ? $"{versions[0].Manifest.Name} is still in the game. Switch it off and press Apply first."
                : $"{versions[0].Manifest.Name} {version} is the one in the game. Choose another version (or switch the mod off) and press Apply first.");
        foreach (var package in going)
        {
            SetPinned(gameKey, modId, package.Manifest.Version.ToString(), false);      // first: it looks for the version in the list
            File.Delete(package.Location);
        }
        if (going.Count == versions.Count)
        {
            SetEnabled(gameKey, modId, false);
            SetRanking(gameKey, Ranking(gameKey).Where(id => id != modId));
            // a mod that is added again later is a new choice
            foreach (var name in new[] { "held", "anyway" })
            {
                if (GameConfig(gameKey)[name] is not JsonObject kept) continue;
                kept.Remove(modId);
                if (kept.Count == 0) GameConfig(gameKey).Remove(name);
            }
            SetSource("mod", modId, gameKey, null);
            ForgetKeys("mod", modId, gameKey);
        }
        // the keys were taken from a version that is gone now: they count from the newest that is left, or a number that was
        // only ever a wrong file's would stand in the way of every real version after it
        if (going.Count != versions.Count)
            foreach (var place in KeyPlaces("mod", modId, gameKey))
            {
                if (_config["keys"]![place] is not JsonObject entry || !ModVersion.TryParse(entry["version"]?.ToString(), out var from)) continue;
                var left = versions.Except(going).Select(p => p.Manifest.Version).Max();
                if (left is not null && from > left) entry["version"] = left.ToString();
            }
        // the chosen version is gone: back to the newest of what is left. Any other one leaves the choice as it is
        if (GameConfig(gameKey)["use"] is JsonObject use && (going.Count == versions.Count || going.Any(p => p.Manifest.Version.ToString() == use[modId]?.GetValue<string>()))) use.Remove(modId);
        SaveConfig();
        Refresh();
    }

    // ---- the player's choices (config.json): which mods are on, their settings, a game folder chosen by hand

    JsonObject GameConfig(string gameKey)
    {
        gameKey = Canon(gameKey);
        if (_config["games"] is not JsonObject games) _config["games"] = games = new JsonObject();
        if (games[gameKey] is not JsonObject game) games[gameKey] = game = new JsonObject();
        return game;
    }

    /// <summary>
    /// Writes the choices down, together with what another GDIMM (the command line beside the window) changed in the file since
    /// this one last looked. When there was something, _config is another object afterwards: ask GameConfig again.
    /// </summary>
    /// <param name="last">a change that depends on what the file has by now</param>
    void SaveConfig(Action? last = null)
    {
        using var alone = LockConfig();
        TakeIn();
        last?.Invoke();
        var text = _config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        AtomicFile.WriteAllText(_configFile, text);
        (_known, _knownText) = ((JsonObject)_config.DeepClone(), text);
    }

    /// <summary>
    /// Whether another GDIMM changed the choices since this was last asked. They are taken in, and the lists are read again when
    /// they are next asked for. What a save in between has taken in already counts too: whoever shows the choices hasn't shown it yet.
    /// </summary>
    public bool CatchUp()
    {
        using var alone = LockConfig();
        TakeIn();
        var news = _news;
        _news = false;
        return news;
    }

    /// <summary>Another GDIMM's changes were taken in, and CatchUp hasn't said so yet.</summary>
    bool _news;

    /// <summary>The same for the manager's own use, which leaves it to CatchUp to say that there was something.</summary>
    void LookAgain()
    {
        using var alone = LockConfig();
        TakeIn();
    }

    bool TakeIn()
    {
        if (!File.Exists(_configFile)) return false;
        var text = File.ReadAllText(_configFile);
        if (text == _knownText) return false;
        JsonObject theirs, known;
        try
        {
            theirs = JsonNode.Parse(text) as JsonObject ?? [];
            known = (JsonObject)theirs.DeepClone();
        }
        catch (JsonException)
        {
            SafeFile.Copy(_configFile, _configFile + ".unreadable");
            _knownText = text;
            _unreadable = true;
            return false;
        }
        ConfigMerge.Into(theirs, _known, _config);
        (_config, _known, _knownText) = (theirs, known, text);
        _news = true;
        Forget();
        return true;
    }

    /// <summary>One GDIMM at a time reads and writes config.json. It is held for moments; one that can't be had is done without.</summary>
    FileStream? LockConfig() => LockOn(_configFile + ".lock", 50);

    static FileStream? LockOn(string file, int attempts)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (SafeFile.Look(file) is Thing.Link or Thing.Other) SafeFile.Clear(file);
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when (Records.IsInUse(e)) { Thread.Sleep(20); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { break; }
        }
        return null;
    }

    public IReadOnlyList<string> EnabledIds(string gameKey) =>
        [.. (GameConfig(gameKey)["enabled"] as JsonArray ?? []).Select(n => n!.GetValue<string>())];

    public void SetEnabled(string gameKey, string modId, bool on)
    {
        var ids = EnabledIds(gameKey).Where(i => i != modId).ToList();
        if (on) ids.Add(modId);
        SetEnabledIds(gameKey, ids);
    }

    /// <summary>Switches a mod on, and with it the mods it needs that are in the list. Returns those others that were off.</summary>
    public IReadOnlyList<string> EnableWithRequirements(string gameKey, string modId)
    {
        var packages = ModsFor(gameKey).ToDictionary(p => p.Manifest.Id);
        var before = EnabledIds(gameKey);
        var wanted = new List<string>();
        void Visit(string id)
        {
            if (wanted.Contains(id)) return;
            wanted.Add(id);
            if (!packages.TryGetValue(id, out var package)) return;
            foreach (var requirement in package.Manifest.Requires)
                if (packages.ContainsKey(requirement.Id)) Visit(requirement.Id);
        }
        Visit(modId);
        var also = wanted.Where(id => id != modId && !before.Contains(id)).ToList();
        SetForOthers(gameKey, ForOthers(gameKey).Where(id => id != modId).Union(also));
        SetEnabledIds(gameKey, before.Concat(wanted));
        return also;
    }

    /// <summary>The mods that are on only because another one needed them: nobody switched them on, so they go off with the last mod that needs them. Some of these can be off; that means nothing.</summary>
    IReadOnlyList<string> ForOthers(string gameKey) => [.. (GameConfig(gameKey)["for_others"] as JsonArray ?? []).Select(n => n!.GetValue<string>())];

    void SetForOthers(string gameKey, IEnumerable<string> ids)
    {
        var all = new JsonArray([.. ids.Select(i => (JsonNode)i)]);
        if (all.Count == 0) GameConfig(gameKey).Remove("for_others");
        else GameConfig(gameKey)["for_others"] = all;
    }

    /// <summary>Exactly these mods on, because the player says so.</summary>
    public void Choose(string gameKey, IReadOnlyList<string> ids)
    {
        SetForOthers(gameKey, ForOthers(gameKey).Except(ids));
        SetEnabledIds(gameKey, ids);
    }

    /// <summary>Switches mods off, and with them those that were only switched on because one of them needed it. Returns those others.</summary>
    public IReadOnlyList<string> Disable(string gameKey, params string[] modIds)
    {
        var on = EnabledIds(gameKey).Except(modIds).ToList();
        var forOthers = ForOthers(gameKey);      // it stays as it is: when the switches are put back, this is still true of them
        var also = new List<string>();
        while (on.Find(id => forOthers.Contains(id) && !ModsFor(gameKey).Any(p => on.Contains(p.Manifest.Id) && p.Manifest.Requires.Any(q => q.Id == id))) is { } idle)
        {
            on.Remove(idle);
            also.Add(idle);
        }
        SetEnabledIds(gameKey, on);
        return also;
    }

    /// <summary>The mods that are on and need one of these, directly or through others.</summary>
    public IReadOnlyList<string> NeededBy(string gameKey, IReadOnlyList<string> modIds)
    {
        var on = EnabledIds(gameKey);
        var found = new List<string>();
        while (ModsFor(gameKey).FirstOrDefault(p => on.Contains(p.Manifest.Id) && !modIds.Contains(p.Manifest.Id) && !found.Contains(p.Manifest.Id) &&
                   p.Manifest.Requires.Any(q => modIds.Contains(q.Id) || found.Contains(q.Id))) is { } next) found.Add(next.Manifest.Id);
        return found;
    }

    /// <summary>
    /// Forgets what the player changed since the last Apply: the mods that are in the game are on, in the version and
    /// with the settings they have there, and every other mod is off. Settings of mods that aren't in the game stay.
    /// </summary>
    public void BackToApplied(GameInfo game)
    {
        if (game.Context is null) return;
        var key = game.Game.Key;
        var applied = State(game.Context).Applied;      // and not Applied: what isn't known isn't "nothing"
        foreach (var mod in applied)
        {
            // the file that is in the game may have left the list since: then there is nothing to go back to
            if (VersionsOf(key, mod.Id).FirstOrDefault(p => p.ContentId == mod.ContentId) is not { } inGame) continue;
            if (ModsFor(key).FirstOrDefault(p => p.Manifest.Id == mod.Id)?.ContentId != inGame.ContentId) UseVersion(key, mod.Id, inGame.Manifest.Version.ToString());
            foreach (var def in inGame.Manifest.Settings)
                SetSetting(key, mod.Id, def.Id, mod.Settings.TryGetValue(def.Id, out var value) ? value : null);
        }
        // a mod that is held isn't in the game, but that is not the player's switch
        foreach (var (id, build) in (GameConfig(key)["held"] as JsonObject ?? []).Select(h => (h.Key, h.Value?["mod_build"]?.GetValue<string>())).ToList())
            if (VersionsOf(key, id).FirstOrDefault(p => p.ContentId == build) is { } kept && ModsFor(key).FirstOrDefault(p => p.Manifest.Id == id)?.ContentId != build)
                UseVersion(key, id, kept.Manifest.Version.ToString());
        SetEnabledIds(key, applied.Select(a => a.Id).Concat(Held(game).Select(h => h.Id)));
    }

    public void SetEnabledIds(string gameKey, IEnumerable<string> ids)
    {
        var on = ids.ToHashSet();
        GameConfig(gameKey)["enabled"] = new JsonArray([.. on.OrderBy(i => i, StringComparer.Ordinal).Select(i => (JsonNode)i)]);
        // a held mod that is switched off stays held: off and on again is what one tries when a mod "isn't in the game",
        // and it mustn't put the old file over the update without a word. "Apply anyway" is what lifts a hold
        SaveConfig();
    }

    /// <summary>What puts the switches back to how they are now, with the mods that are held: for a change that turns out not to be possible, or that is only tried.</summary>
    public Action SwitchesAsNow(string gameKey)
    {
        var (ids, held, forOthers) = (EnabledIds(gameKey), GameConfig(gameKey)["held"]?.DeepClone() as JsonObject, ForOthers(gameKey));
        return () =>
        {
            var choices = GameConfig(gameKey);
            if (held is not null && choices["held"] is not JsonObject) choices["held"] = new JsonObject();
            foreach (var mod in held ?? []) choices["held"]![mod.Key] ??= mod.Value?.DeepClone();
            SetForOthers(gameKey, forOthers);
            SetEnabledIds(gameKey, ids);
        };
    }

    // ---- mods that are held since a game update changed files they replace (Holds)

    /// <summary>The mods that are held now, in the order they were found: those whose own files were changed first, then those that need one of them.</summary>
    public IReadOnlyList<HeldMod> Held(GameInfo game)
    {
        if (game.Context is null) return [];
        try { return FindHeld(game.Context, State(game.Context), out _); }
        catch (GdimmException) { return []; }
    }

    IReadOnlyList<HeldMod> FindHeld(GameContext ctx, GameState state, out bool leftAlone) => FindHeld(ctx, state, EnabledMods(ctx.Game.Key), out leftAlone);

    /// <summary>The mods that are switched off and held all the same: in the game still and hit by the update, or held from before.</summary>
    IReadOnlyList<HeldMod> FindHeldOff(GameContext ctx, GameState state)
    {
        var key = ctx.Game.Key;
        var on = EnabledIds(key).ToHashSet();
        var kept = GameConfig(key)["held"] as JsonObject;
        var off = ModsFor(key).Where(p => !on.Contains(p.Manifest.Id) && (kept?.ContainsKey(p.Manifest.Id) == true || state.Applied.Any(a => a.Id == p.Manifest.Id)))
            .Select(p => EnabledMod.Of(p, SettingsOf(key, p.Manifest.Id))).ToList();
        return off.Count == 0 ? [] : [.. FindHeld(ctx, state, off, out _).Where(h => h.Needs is null)];
    }

    /// <summary>The game's build when its files were last seen to be as the manager left them; null when nobody knows.</summary>
    string? KnownBuild(GameContext ctx, GameState state)
    {
        // an update that was seen to leave the mods' files alone counts as on record, for as long as the records are the same
        var seen = GameConfig(ctx.Game.Key)["seen_build"] as JsonObject;
        return seen?["records"]?.GetValue<string>() == state.Stamp ? seen["build"]?.GetValue<string>() : state.BuildId;
    }

    IReadOnlyList<HeldMod> FindHeld(GameContext ctx, GameState state, List<EnabledMod> mods, out bool leftAlone)
    {
        var choices = GameConfig(ctx.Game.Key);
        return Holds.Find(ctx, state, KnownBuild(ctx, state), mods, Hashes, choices["held"] as JsonObject, choices["anyway"] as JsonObject, out leftAlone);
    }

    /// <summary>
    /// The player wants a held mod in the game all the same: it is planned like any other again, until another update changes
    /// its files. The held mods that it needs come with it. Returns the mods that this was said for.
    /// </summary>
    public IReadOnlyList<HeldMod> ApplyAnyway(GameInfo game, string modId)
    {
        var key = game.Game.Key;
        if (ModsFor(key).All(p => p.Manifest.Id != modId)) throw new GdimmException($"There is no mod '{modId}' in the list.");
        var held = Held(game);
        var lifted = new List<HeldMod>();
        void Lift(string id)
        {
            if (lifted.Any(l => l.Id == id) || held.FirstOrDefault(h => h.Id == id) is not { } mod) return;
            lifted.Add(mod);
            foreach (var requirement in ModsFor(key).First(p => p.Manifest.Id == id).Manifest.Requires) Lift(requirement.Id);
        }
        Lift(modId);
        if (lifted.Count == 0) throw new GdimmException($"{ModsFor(key).First(p => p.Manifest.Id == modId).Manifest.Name} isn't held.");
        var choices = GameConfig(key);
        if (choices["anyway"] is not JsonObject anyway) choices["anyway"] = anyway = new JsonObject();
        foreach (var mod in lifted)
        {
            (choices["held"] as JsonObject)?.Remove(mod.Id);
            if (game.Context!.BuildId is { Length: > 0 } build) anyway[mod.Id] = build;
        }
        if (choices["held"] is JsonObject { Count: 0 }) choices.Remove("held");
        SaveConfig();
        return lifted;
    }

    /// <summary>What Apply does by itself without holdsLater: after it is done, or (failed) after it stopped.</summary>
    public void RememberHolds(Plan plan, bool failed = false)
    {
        if (!failed) { if (!plan.NothingToDo) KeepHeld(plan, whole: true); }
        else if (plan.Held.Count + plan.HeldOff.Count > 0 && RecordsChanged(plan)) KeepHeld(plan, whole: false);
    }

    /// <summary>After an Apply: the mods it left out stay held, though nothing of them is on record in the game any more.</summary>
    /// <param name="whole">false when it stopped halfway: then the game's records still have the build from before</param>
    void KeepHeld(Plan plan, bool whole)
    {
        var key = plan.Context.Game.Key;
        if (whole) KeepLeft(plan);
        var choices = GameConfig(key);
        var before = choices["held"]?.DeepClone();
        var on = EnabledIds(key);
        var held = whole ? [] : before?.DeepClone() as JsonObject ?? [];
        foreach (var mod in plan.Held.Where(h => h.Needs is null && on.Contains(h.Id)).Concat(plan.HeldOff.Where(h => !on.Contains(h.Id)))) held[mod.Id] = mod.ToJson();
        if (JsonNode.DeepEquals(before ?? new JsonObject(), held) && !(whole && (choices.ContainsKey("anyway") || choices.ContainsKey("seen_build")))) return;
        if (held.Count == 0) choices.Remove("held");
        else choices["held"] = held;
        if (whole)
        {
            // the game's records have its build now, so neither says anything more
            choices.Remove("anyway");
            choices.Remove("seen_build");
        }
        SaveConfig();
    }

    // ---- what stays of the mods when they go, and what they have to say once

    /// <summary>After an Apply: what it left of the mods in the game is remembered here, because the game's records forget it.</summary>
    void KeepLeft(Plan plan)
    {
        var (ctx, key) = (plan.Context, plan.Context.Game.Key);
        var left = (GameConfig(key)["left"] as JsonArray ?? []).OfType<JsonObject>().Where(o => StillLeft(ctx, o)).Select(o => (JsonObject)o.DeepClone()).ToList();
        foreach (var (path, sha, folder, why) in plan.Stays.Select(s => (s.File.ToString(), s.Sha, false, s.Why)).Concat(plan.StaysFolders.Select(d => ("{" + d.Replace(":", "}/"), (string?)null, true, (string?)null))))
        {
            left.RemoveAll(o => o["mod"] is null && o["path"]?.ToString() == path);
            left.Add(new JsonObject { ["path"] = path, ["sha256"] = sha, ["folder"] = folder, ["why"] = why });
        }
        foreach (var (path, why) in plan.StaysElsewhere)
        {
            left.RemoveAll(o => o["mod"] is null && o["path"]?.ToString() == path);
            left.Add(new JsonObject { ["path"] = path, ["elsewhere"] = true, ["folder"] = Directory.Exists(path), ["why"] = why });
        }
        // the folders the game loads everything from, for when the mod that names them is off the list
        left.RemoveAll(o => plan.NewApplied.Any(a => a.Id == o["mod"]?.ToString()));
        foreach (var mod in ModsFor(key).Where(m => plan.NewApplied.Any(a => a.Id == m.Manifest.Id)))
            foreach (var where in mod.Manifest.LoadsFrom)
                left.Add(new JsonObject { ["path"] = where.In.ToString(), ["folder"] = true, ["mod"] = mod.Manifest.Id, ["only"] = new JsonArray([.. where.Only.Select(o => (JsonNode)o)]) });
        if (left.Count == 0 && !GameConfig(key).ContainsKey("left")) return;
        if (left.Count == 0) GameConfig(key).Remove("left");
        else GameConfig(key)["left"] = new JsonArray([.. left]);
        SaveConfig();
    }

    bool StillLeft(GameContext ctx, JsonObject left)
    {
        try
        {
            var path = left["elsewhere"] is not null ? left["path"]!.ToString() : ctx.Resolve(TargetPath.Parse(left["path"]!.ToString()));
            if (left["mod"] is not null) return Directory.Exists(path);
            if (left["elsewhere"] is not null) return SafeFile.Look(path) != Thing.Nothing;
            return left["folder"]?.GetValue<bool>() == true ? Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
                : Hashes.Of(path) is { } now && (left["sha256"]?.ToString() ?? now.Sha) == now.Sha;
        }
        catch (UnauthorizedAccessException) { return left["mod"] is null; }      // it stayed, and nothing says that it is gone
        catch (Exception e) when (e is GdimmException or IOException or InvalidOperationException or NullReferenceException) { return false; }
    }

    /// <summary>What mods that are out of the game have left in it: files that something else wrote to, and folders with other files in them (with a / at the end).</summary>
    public IReadOnlyList<string> LeftIn(GameInfo game) => [.. LeftIn(game, LooseIn(game)).Select(l => l.Name)];

    /// <summary>The same, each with its own reason where it has one, and for the others in a sentence why such things stay ("" when there are none).</summary>
    public (IReadOnlyList<string> Named, string Why) LeftWords(GameInfo game) => LeftWords(LeftIn(game, LooseIn(game)));

    static (IReadOnlyList<string> Named, string Why) LeftWords(IReadOnlyList<Leftover> left)
    {
        var (file, folder) = (left.Any(l => l is { Why: null, Folder: false }), left.Any(l => l is { Why: null, Folder: true }));
        return ([.. left.Select(l => l.Why is { Length: > 0 } why ? $"{l.Name} ({why})" : l.Name)],
            file ? "A file stays when it was changed after a mod had put it there" + (folder ? ", and a folder when there are other files in it." : ".") : folder ? "A folder stays when there are other files in it." : "");
    }

    /// <param name="Why">null: a file was changed since, or a folder has other files in it. "": an older manager didn't write it down</param>
    sealed record Leftover(string Name, bool Folder, string? Why);

    IReadOnlyList<Leftover> LeftIn(GameInfo game, LooseFiles? loose)
    {
        if (game.Context is not { } ctx) return [];
        var all = (GameConfig(game.Game.Key)["left"] as JsonArray ?? []).OfType<JsonObject>().Where(o => o["mod"] is null && StillLeft(ctx, o)).Select(o =>
        {
            var (folder, elsewhere, why) = (o["folder"]?.GetValue<bool>() == true, o["elsewhere"] is not null, o["why"]?.ToString());
            return new Leftover(o["path"]!.ToString() + (!folder ? "" : elsewhere ? Path.DirectorySeparatorChar : "/"), folder, why == Moved.ChangedSince ? null : why ?? (elsewhere ? "" : null));
        }).OrderBy(l => l.Name, StringComparer.Ordinal).ToList();
        var (files, dirs) = (all.Where(l => !l.Folder).ToList(), all.Where(l => l.Folder).ToList());
        // a folder is named when it says something that isn't said yet
        dirs.RemoveAll(d => dirs.Any(o => o != d && d.Name.StartsWith(o.Name, StringComparison.OrdinalIgnoreCase)) || files.Any(f => f.Name.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase)) ||
            loose?.Files.Any(f => f.Folder.Combine(f.Name).ToString().StartsWith(d.Name, StringComparison.OrdinalIgnoreCase)) == true);
        return [.. files.Concat(dirs).Select(l => l with { Name = l.Name.Replace("{game}/", "", StringComparison.Ordinal) })];
    }

    /// <summary>For when no mod is in the game: whether it is the normal game, and if not, what stays of the mods.</summary>
    public string WithoutMods(GameInfo game, bool held)
    {
        var loose = LooseIn(game);
        var left = LeftIn(game, loose);
        if (left.Count == 0 && loose is not null) return $"No mods are in {game.Game.Name} now, but it isn't quite the normal game: {loose.Text}";
        if (left.Count == 0) return held ? $"No mods are in {game.Game.Name} now." : $"{game.Game.Name} is the normal game again.";
        const int named = 4;
        var (names, why) = LeftWords(left);
        return $"No mods are in {game.Game.Name} now, but {(left.Count == 1 ? "1 thing" : $"{left.Count} things")} of theirs {(left.Count == 1 ? "stays" : "stay")}: {string.Join(", ", names.Take(named))}{(left.Count > named ? $" and {left.Count - named} more" : "")}." +
               (why.Length > 0 ? " " + why : "") + (loose is null ? "" : " " + loose.Text);
    }

    /// <summary>Files in the folders the game loads everything from that no mod here brought; null when there are none, or no mod names such a folder.</summary>
    public LooseFiles? LooseIn(GameInfo game)
    {
        if (game.Context is not { } ctx) return null;
        try { return State(ctx) is var state && Planner.InOtherPrefix(ctx, state) is null ? FindLoose(ctx, state.Applied, state.Files.ContainsKey) : null; }
        catch (GdimmException) { return null; }
    }

    LooseFiles? FindLoose(GameContext ctx, IReadOnlyList<AppliedMod> inGame, Func<string, bool> ours)
    {
        var mods = ModsFor(ctx.Game.Key);
        var places = mods.SelectMany(m => m.Manifest.LoadsFrom.Select(where => (where, inGame.Any(a => a.Id == m.Manifest.Id)))).ToList();
        // a mod that is off the list can't say it any more: it was remembered when it was last applied
        foreach (var kept in (GameConfig(ctx.Game.Key)["left"] as JsonArray ?? []).OfType<JsonObject>().Where(o => o["mod"] is not null && mods.All(m => m.Manifest.Id != o["mod"]!.ToString()) && StillLeft(ctx, o)))
            places.Add((new LoadsFrom(TargetPath.Parse(kept["path"]!.ToString()), [.. (kept["only"] as JsonArray ?? []).Select(n => n!.ToString())]), inGame.Any(a => a.Id == kept["mod"]!.ToString())));
        if (places.Count == 0) return null;
        SteamFiles? steam = null;
        var asked = false;
        return LooseFiles.Find(ctx, places, ours, file =>
        {
            if (!asked) steam = SteamsList(ctx);
            asked = true;
            return steam?.Files.ContainsKey(file) == true;
        });
    }

    readonly Dictionary<string, (string Build, SteamFiles Files)> _steamsLists = [];

    /// <summary>Steam's list of the game's own files, read once for each build of the game; null when there is none to read.</summary>
    SteamFiles? SteamsList(GameContext ctx)
    {
        if (ctx is not { Game.SteamAppId: { } app, BuildId: { } build }) return null;
        if (_steamsLists.TryGetValue(ctx.GameDir, out var known) && known.Build == build) return known.Files;
        try { return (_steamsLists[ctx.GameDir] = (build, SteamFiles.Of(app, ctx.GameDir))).Files; }
        catch (Exception e) when (e is GdimmException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>After an Apply: what the mods in the game have to say that they haven't said yet. Each version says it once in a game on this PC.</summary>
    /// <param name="before">the mods that were in the game before</param>
    public IReadOnlyList<string> FirstWords(GameInfo game, IReadOnlyList<AppliedMod> before)
    {
        var key = game.Game.Key;
        var words = new List<string>();
        var news = false;
        foreach (var mod in Mods(game).Where(m => m.Applied is not null && m.Applied.ContentId == m.Package.ContentId && m.Manifest.AfterInstall is { Length: > 0 }))
        {
            var version = mod.Applied!.Version;
            if (GameConfig(key)["told"] is not JsonObject told) GameConfig(key)["told"] = told = new JsonObject();
            if (told[mod.Id] is not JsonArray versions) told[mod.Id] = versions = new JsonArray();
            if (versions.Any(v => v?.ToString() == version)) continue;
            versions.Add((JsonNode)version);
            news = true;
            // one that was in the game already has said it to an older manager
            if (!before.Any(a => a.Id == mod.Id && a.Version == version)) words.Add($"{mod.Manifest.Name}: {mod.Manifest.AfterInstall}");
        }
        if (news) SaveConfig();
        return words;
    }

    /// <summary>A mod's settings that differ from its defaults, as its settings page shows them: "Power: G".</summary>
    public string SettingsShown(string gameKey, AppliedMod mod)
    {
        var versions = VersionsOf(gameKey, mod.Id);
        var defs = (versions.FirstOrDefault(p => p.ContentId == mod.ContentId) ?? versions.FirstOrDefault())?.Manifest.Settings ?? [];
        return string.Join("; ", mod.Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => defs.FirstOrDefault(d => d.Id == s.Key) is { } def ? $"{def.Label}: {def.Shown(s.Value)}" : $"{s.Key}={s.Value}"));
    }

    /// <summary>
    /// For a plan that was just made and isn't a dry run: when the game was updated and the update left the files alone that mods replace, that is
    /// remembered, so that a later change of such a file isn't taken for that update's. The game's own records only say
    /// it after an Apply, and here there is nothing to apply; they stay as they are, and so do the plans made from them.
    /// </summary>
    public void NoteUpdate(Plan plan)
    {
        if (!plan.LeftAlone) return;
        GameConfig(plan.Context.Game.Key)["seen_build"] = new JsonObject { ["build"] = plan.Context.BuildId, ["records"] = plan.StateStamp };
        SaveConfig();
    }

    // ---- the mod priority: whose is used when mods bring the same thing differently

    /// <summary>The mods the player has ranked, highest first. Two mods of which one isn't in it stay a conflict.</summary>
    public IReadOnlyList<string> Ranking(string gameKey) =>
        [.. (GameConfig(gameKey)["ranking"] as JsonArray ?? []).Select(n => n!.GetValue<string>())];

    void SetRanking(string gameKey, IEnumerable<string> ids)
    {
        var ranking = new JsonArray([.. ids.Select(i => (JsonNode)i)]);
        if (ranking.Count == 0) GameConfig(gameKey).Remove("ranking");
        else GameConfig(gameKey)["ranking"] = ranking;
        SaveConfig();
    }

    /// <summary>Says that one mod wins over another. Both are in the ranking from then on, and as little as possible of its order changes.</summary>
    public void RankOver(string gameKey, string winner, string loser)
    {
        foreach (var id in new[] { winner, loser })
            if (ModsFor(gameKey).All(p => p.Manifest.Id != id)) throw new GdimmException($"There is no mod '{id}' in the list.");
        if (winner == loser) throw new GdimmException("A mod can't win over itself: name two mods.");
        var ids = Ranking(gameKey).ToList();
        var (above, below) = (ids.IndexOf(winner), ids.IndexOf(loser));
        if (above < 0 && below < 0) ids.AddRange([winner, loser]);
        else if (below < 0) ids.Insert(above + 1, loser);
        else if (above < 0) ids.Insert(below, winner);
        else if (above < below) return;
        else
        {
            ids.RemoveAt(above);
            ids.Insert(below, winner);
        }
        SetRanking(gameKey, ids);
    }

    /// <summary>
    /// Says that one mod's own is used for a thing that several bring differently: it comes above all the others named, which are
    /// every mod that is on and brings another value for it (UseChoice.Over). The others' order among themselves stays.
    /// </summary>
    public void RankOver(string gameKey, string winner, IReadOnlyList<string> losers)
    {
        foreach (var id in losers.Prepend(winner))
            if (ModsFor(gameKey).All(p => p.Manifest.Id != id)) throw new GdimmException($"There is no mod '{id}' in the list.");
        if (losers.Count == 0 || losers.Contains(winner)) throw new GdimmException("A mod can't win over itself: name two mods.");
        var before = Ranking(gameKey);
        var after = Core.Ranking.Raise(before, winner, losers);
        if (!after.SequenceEqual(before)) SetRanking(gameKey, after);
    }

    /// <summary>The mods that RankOver would put this one above besides those named, with their names: see Ranking.Passed.</summary>
    public IReadOnlyList<string> AlsoAbove(string gameKey, string winner, IReadOnlyList<string> losers) =>
        [.. Core.Ranking.Passed(Ranking(gameKey), winner, losers).Select(id => ModsFor(gameKey).FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Name ?? id)];

    /// <summary>The mods that are on, aren't ranked, and that the game loads in an order: they can be ranked though they never bring the same thing as another.</summary>
    public IReadOnlyList<ModInfo> Rankable(GameInfo game)
    {
        if (game.Context is not { } ctx) return [];
        var ranked = Ranking(game.Game.Key);
        return [.. Mods(game).Where(m => m.Enabled && m.Held is null && !ranked.Contains(m.Id) &&
            m.Manifest.Install.Any(op => op is LinesOp or CopyOp { Order: not null } && Planner.Holds(op.When, ctx, EnabledMod.Of(m.Package, m.Settings))))
            .OrderBy(m => m.Manifest.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Puts a mod into the ranking where it stands now in the order of the mods that are on, so that this alone changes nothing.</summary>
    public void Rank(GameInfo game, string modId)
    {
        var key = game.Game.Key;
        if (ModsFor(key).All(p => p.Manifest.Id != modId)) throw new GdimmException($"There is no mod '{modId}' in the list.");
        var ids = Ranking(key).ToList();
        if (ids.Contains(modId)) return;
        var on = new LoadOrder(EnabledMods(key), ids).Show([]).Mods.Select(m => m.ModId).ToList();      // the last one is the strongest
        var at = ids.FindIndex(id => on.IndexOf(id) is >= 0 and var its && its < on.IndexOf(modId));
        ids.Insert(at < 0 ? ids.Count : at, modId);
        SetRanking(key, ids);
    }

    /// <summary>Moves a ranked mod one place up or down. At the end of the list it stays where it is.</summary>
    public void MoveRanked(string gameKey, string modId, bool up)
    {
        var ids = Ranking(gameKey).ToList();
        var at = Ranked(ids, modId);
        var to = up ? at - 1 : at + 1;
        if (to < 0 || to >= ids.Count) return;
        (ids[at], ids[to]) = (ids[to], ids[at]);
        SetRanking(gameKey, ids);
    }

    /// <summary>Takes a mod out of the ranking: with a mod that brings the same thing differently it is a conflict again.</summary>
    public void Unrank(string gameKey, string modId)
    {
        var ids = Ranking(gameKey).ToList();
        ids.RemoveAt(Ranked(ids, modId));
        SetRanking(gameKey, ids);
    }

    /// <summary>What is said when a mod leaves the list that had a place in the priority.</summary>
    public const string RankForgotten = "Its place in the mod priority is forgotten, too: when you add it again, you are asked again whose is used.";

    static int Ranked(List<string> ids, string modId) =>
        ids.IndexOf(modId) is >= 0 and var at ? at : throw new GdimmException($"'{modId}' has no place in the mod priority.");

    public IReadOnlyDictionary<string, string> SettingsOf(string gameKey, string modId)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (GameConfig(gameKey)["settings"] is JsonObject all && all[modId] is JsonObject mine)
            foreach (var pair in mine) result[pair.Key] = pair.Value!.GetValue<string>();
        return result;
    }

    public void SetSetting(string gameKey, string modId, string settingId, string? value)
    {
        var package = ModsFor(gameKey).FirstOrDefault(p => p.Manifest.Id == modId) ?? throw new GdimmException($"There is no mod '{modId}' in the list.");
        var def = package.Manifest.Settings.FirstOrDefault(s => s.Id == settingId)
            ?? throw new GdimmException($"{package.Manifest.Name} has no setting '{settingId}' (it has: {string.Join(", ", package.Manifest.Settings.Select(s => s.Id))}).");
        if (value is not null && def.Check(value) is { } problem) throw new GdimmException(problem);
        if (value is not null) value = def.Normalize(value);
        var game = GameConfig(gameKey);
        if (game["settings"] is not JsonObject all) game["settings"] = all = new JsonObject();
        if (all[modId] is not JsonObject mine) all[modId] = mine = new JsonObject();
        if (value is null || value == def.Default) mine.Remove(settingId);
        else mine[settingId] = value;
        SaveConfig();
    }

    public string? ChosenDir(string gameKey) => GameConfig(gameKey)["dir"]?.GetValue<string>();

    public void SetChosenDir(GameRef game, string? dir)
    {
        if (dir is not null && GameContext.MatchProbe(game, dir) is null)
            throw new GdimmException($"{dir} doesn't look like {game.Name}: there is no {string.Join(" or ", game.Probe)} in it.");
        if (dir is null) GameConfig(game.Key).Remove("dir");
        else GameConfig(game.Key)["dir"] = Path.GetFullPath(dir);
        SaveConfig();
    }

    public string? ChosenPrefix(string gameKey) => GameConfig(gameKey)["prefix"]?.GetValue<string>();

    /// <summary>For a Windows game on Linux that isn't run by Steam: the Wine or Proton prefix it runs in.</summary>
    public void SetChosenPrefix(GameRef game, string? dir)
    {
        if (dir is not null)
        {
            // Proton's "compatdata" folder has the prefix in pfx
            if (!File.Exists(Path.Combine(dir, "user.reg")) && File.Exists(Path.Combine(dir, "pfx", "user.reg"))) dir = Path.Combine(dir, "pfx");
            if (!File.Exists(Path.Combine(dir, "user.reg")))
                throw new GdimmException($"{dir} is not a Wine or Proton prefix that can be used: there is no user.reg in it. A prefix is a folder that Wine or Proton has started something in once: it has drive_c and user.reg in it. (For a pretend one, to try things out, an empty file named user.reg is enough.)");
        }
        if (dir is null) GameConfig(game.Key).Remove("prefix");
        else GameConfig(game.Key)["prefix"] = Path.GetFullPath(dir);
        _hinted.Remove(game.Key);      // the places a mod names are looked for inside the prefix
        SaveConfig();
    }

    // ---- a game's icon and banner: mods and plugins bring them, the player chooses among them

    /// <summary>
    /// The pictures there are for a game: what its mods (in the version in use) and plugins bring, each picture once.
    /// The one most of them bring comes first; it is used until the player chooses.
    /// </summary>
    public IReadOnlyList<GameArt> ArtFor(string gameKey, ArtKind kind)
    {
        var brought = ModsFor(gameKey).Where(p => p.Art.ContainsKey(kind))
            .Select(p => (File: p.Art[kind], p.Manifest.Id, p.Manifest.Name, Read: (Func<string, byte[]>)p.ReadFile))
            .Concat(PluginsFor(gameKey).Where(p => p.Art(kind) is not null).Select(p => (File: p.Art(kind)!, p.Id, p.Name, Read: (Func<string, byte[]>)p.ReadFile)));
        return [.. brought.GroupBy(b => b.File.Sha256).Select(g => g.OrderBy(b => b.Id, StringComparer.Ordinal).ToList())
            .OrderByDescending(g => g.Count).ThenBy(g => g[0].Id, StringComparer.Ordinal)
            .Select(g => new GameArt(kind, g[0].File.Sha256, [.. g.Select(b => b.Name)], [.. g.Select(b => b.Id)], () => g[0].Read(g[0].File.Path)))];
    }

    /// <summary>Whether the player chose this game's picture themselves (one of them, or none), or leaves it to the manager.</summary>
    public bool ArtIsChosen(string gameKey, ArtKind kind) => GameConfig(gameKey)[ArtRules.Word(kind)] is JsonObject;

    /// <summary>The picture to show for a game; null when there is none, or the player wants none.</summary>
    public GameArt? ArtInUse(string gameKey, ArtKind kind)
    {
        var all = ArtFor(gameKey, kind);
        if (GameConfig(gameKey)[ArtRules.Word(kind)] is not JsonObject chosen) return all.FirstOrDefault();
        var sha = chosen["sha256"]?.GetValue<string>();
        if (string.IsNullOrEmpty(sha)) return null;
        // a mod can come with a new picture in its next version: then the choice means that mod's
        var from = chosen["from"]?.GetValue<string>();
        return all.FirstOrDefault(a => a.Sha256 == sha) ?? all.FirstOrDefault(a => from is not null && a.Ids.Contains(from)) ?? all.FirstOrDefault();
    }

    /// <summary>The player's choice of a picture; null means none (the game's colour).</summary>
    public void ChooseArt(string gameKey, ArtKind kind, GameArt? art)
    {
        GameConfig(gameKey)[ArtRules.Word(kind)] = new JsonObject { ["sha256"] = art?.Sha256 ?? "", ["from"] = art?.Ids[0] };
        SaveConfig();
    }

    /// <summary>Leaves the picture to the manager again.</summary>
    public void ResetArt(string gameKey, ArtKind kind)
    {
        GameConfig(gameKey).Remove(ArtRules.Word(kind));
        SaveConfig();
    }

    // ---- games

    /// <summary>
    /// Finds the game: the folder the player chose, else Steam, else the places its mods and plugins name (game.look_in).
    /// Those are for the games Steam knows nothing about. They are only looked into, never searched below.
    /// </summary>
    public GameContext? Locate(GameRef game, out string whyNot)
    {
        var (chosen, prefix) = (ChosenDir(game.Key), ChosenPrefix(game.Key));
        var found = GameContext.Locate(game, chosen, prefix, out whyNot);
        if (found is not null || chosen is not null || game.LookIn.Count == 0) return found;
        if (Pretend.Steam is not null && !GameHints.EvenPretend)
        {
            whyNot += " (The places its mods name aren't looked in either: a pretend Steam library is in use, and a game that is found there is a real one.)";
            return null;
        }
        if (!_hinted.TryGetValue(game.Key, out var dir))
        {
            dir = game.LookIn.SelectMany(place => GameHints.Folders(place, prefix)).FirstOrDefault(folder => Directory.Exists(folder) && GameContext.MatchProbe(game, folder) is not null);
            _hinted[game.Key] = dir;
        }
        if (dir is not null) return GameContext.Locate(game, dir, prefix, out whyNot);
        whyNot = whyNot.TrimEnd('.').Replace(": select the folder it is installed in", "", StringComparison.Ordinal) +
                 $". It isn't in the place{(game.LookIn.Count == 1 ? "" : "s")} its mods name either ({string.Join(", ", game.LookIn.Select(GameHints.Shown))}): select the folder it is installed in.";
        return null;
    }

    /// <summary>What looking in the places a game's mods name came to, until the list of mods or the player's choices change.</summary>
    readonly Dictionary<string, string?> _hinted = new(StringComparer.Ordinal);

    // ---- one game under two ids
    //
    // A mod names its game. Two mods can name the same game differently (two people, no agreed id yet), and would then
    // show as two games. The manager can know better in three ways: the list of known games says so ("also"); both ids
    // turn out to be the same folder on this PC; or the player says so. The second id is then just another name for the
    // first: every lookup goes through Canon(). What is in a game is recorded in the game's folder, not under its id,
    // so nothing about the game itself has to be moved.

    /// <summary>The key a game is kept under: itself, unless it is known to be another name for a game.</summary>
    public string Canon(string key)
    {
        for (var hop = 0; hop < 8; hop++)
        {
            var next = (_config["same_games"] as JsonObject)?[key]?.GetValue<string>() ?? KnownGames.CanonicalOf(key);
            if (next is null || next == key) break;
            key = next;
        }
        return key;
    }

    /// <summary>The other ids whose mods are shown under this game. Only those the player or the manager joined; "also" in the list of known games is not undone here.</summary>
    public IReadOnlyList<string> JoinedTo(string gameKey)
    {
        gameKey = Canon(gameKey);
        return [.. (_config["same_games"] as JsonObject ?? []).Where(p => Canon(p.Key) == gameKey).Select(p => p.Key)];
    }

    /// <summary>Says that two ids are the same game. Returns the key both are kept under from now on.</summary>
    public string MarkSame(string a, string b)
    {
        a = Canon(a);
        b = Canon(b);
        if (a == b) return a;
        // which one stays: Steam's number, else the one in the list of known games, else the first in the alphabet
        int Rank(string key) => key.StartsWith("steam:", StringComparison.Ordinal) ? 0 : KnownGames.All.Any(g => g.Key == key) ? 1 : 2;
        var (keep, gone) = Rank(a) < Rank(b) || (Rank(a) == Rank(b) && string.CompareOrdinal(a, b) <= 0) ? (a, b) : (b, a);

        // what the player chose for the one becomes what they chose for both
        if (_config["games"] is JsonObject games && games[gone] is JsonObject from)
        {
            if (games[keep] is not JsonObject to) games[keep] = to = new JsonObject();
            var enabled = (to["enabled"] as JsonArray ?? []).Concat(from["enabled"] as JsonArray ?? []).Select(n => n!.GetValue<string>()).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToList();
            if (enabled.Count > 0) to["enabled"] = new JsonArray([.. enabled.Select(i => (JsonNode)i)]);
            if (from["settings"] is JsonObject settings)
            {
                if (to["settings"] is not JsonObject merged) to["settings"] = merged = new JsonObject();
                foreach (var pair in settings.ToList())
                    if (merged[pair.Key] is null) merged[pair.Key] = pair.Value?.DeepClone();
            }
            // the versions in use and the pinned ones: an older version that is neither can be let go
            if (from["use"] is JsonObject use)
            {
                if (to["use"] is not JsonObject merged) to["use"] = merged = new JsonObject();
                foreach (var pair in use.ToList())
                    if (merged[pair.Key] is null) merged[pair.Key] = pair.Value?.DeepClone();
            }
            if (from["keep"] is JsonObject keepFrom)
            {
                if (to["keep"] is not JsonObject merged) to["keep"] = merged = new JsonObject();
                foreach (var pair in keepFrom.ToList())
                    merged[pair.Key] = new JsonArray([.. (merged[pair.Key] as JsonArray ?? []).Concat(pair.Value as JsonArray ?? []).Select(n => n!.GetValue<string>()).Distinct().Select(v => (JsonNode)v)]);
            }
            foreach (var name in new[] { "held", "anyway", "told" })
            {
                if (from[name] is not JsonObject said) continue;
                if (to[name] is not JsonObject merged) to[name] = merged = new JsonObject();
                foreach (var pair in said.ToList())
                    if (merged[pair.Key] is null) merged[pair.Key] = pair.Value?.DeepClone();
            }
            // one list after the other: what the mods of each were ranked as among themselves stays
            if (from["ranking"] is JsonArray)
                to["ranking"] = new JsonArray([.. (to["ranking"] as JsonArray ?? []).Concat((JsonArray)from["ranking"]!).Select(n => n!.GetValue<string>()).Distinct().Select(i => (JsonNode)i)]);
            if (from["for_others"] is JsonArray)
                to["for_others"] = new JsonArray([.. (to["for_others"] as JsonArray ?? []).Concat((JsonArray)from["for_others"]!).Select(n => n!.GetValue<string>()).Distinct().Select(i => (JsonNode)i)]);
            foreach (var key in new[] { "dir", "prefix", "icon", "banner", "left" })
                if (to[key] is null && from[key] is not null) to[key] = from[key]!.DeepClone();
            games.Remove(gone);
        }
        if (_config["same_games"] is not JsonObject same) _config["same_games"] = same = new JsonObject();
        same[gone] = keep;
        SaveConfig();
        Refresh();
        return keep;
    }

    /// <summary>Takes back that an id is another name for a game: its mods are a game of their own again.</summary>
    public void Separate(string joinedKey)
    {
        if (_config["same_games"] is JsonObject all && !all.ContainsKey(joinedKey) && all.ContainsKey("game:" + joinedKey)) joinedKey = "game:" + joinedKey;
        if (_config["same_games"] is not JsonObject same || !same.Remove(joinedKey))
            throw new GdimmException($"'{joinedKey}' isn't joined to another game here.");
        SaveConfig();
        Refresh();
    }

    /// <summary>The game a set of mods and plugins is for, when they name it in more than one way.</summary>
    GameRef Joined(string key, IReadOnlyList<GameRef> named)
    {
        // the name and number of the one the key belongs to; the files to look for, from all of them
        var own = named.FirstOrDefault(g => g.Key == key) ?? named[0];
        int? appId = key.StartsWith("steam:", StringComparison.Ordinal) && int.TryParse(key[6..], out var n) ? n : null;
        return new GameRef(key, appId, own.Name, [.. named.SelectMany(g => g.Probe).Distinct(StringComparer.OrdinalIgnoreCase)], [.. named.SelectMany(g => g.TestedBuilds).Distinct()])
        {
            // where the game usually is: every mod and plugin for it may know another place
            LookIn = [.. named.SelectMany(g => g.LookIn).Distinct(StringComparer.OrdinalIgnoreCase)],
        };
    }

    /// <summary>Games that were found to be one and joined since this was last asked, for the window to say so once.</summary>
    public List<string> JoinNotes { get; } = [];

    /// <summary>The games there are mods for in the library.</summary>
    public IReadOnlyList<GameInfo> Games()
    {
        for (var round = 0; ; round++)
        {
            var games = new List<GameInfo>();
            // newest first, so the newest mod's idea of the game (its name) is the one used
            var named = Library().OrderByDescending(p => p.Manifest.Version).Select(p => (p.Manifest.Game, Mod: true))
                .Concat(Plugins().Select(p => (p.Game, Mod: false)));
            foreach (var group in named.GroupBy(g => Canon(g.Game.Key)))
            {
                var game = Joined(group.Key, [.. group.Select(g => g.Game)]);
                var ctx = Locate(game, out var whyNot);
                games.Add(new GameInfo(game, ctx, whyNot, group.Count(g => g.Mod)));
            }
            // two that turn out to be the same folder are one game, whatever their mods call it
            var twins = games.Where(g => g.Context is not null).GroupBy(g => g.Context!.GameDir, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() > 1);
            if (twins is null || round >= 8) return [.. games.OrderBy(g => g.Game.Name, StringComparer.OrdinalIgnoreCase)];
            var pair = twins.Take(2).ToList();
            var kept = MarkSame(pair[0].Game.Key, pair[1].Game.Key);
            var (stays, joins) = pair[0].Game.Key == kept ? (pair[0], pair[1]) : (pair[1], pair[0]);
            JoinNotes.Add($"“{joins.Game.Name}” and “{stays.Game.Name}” are the same folder on this PC, so they are one game: the mods of both are shown under {stays.Game.Name}.");
        }
    }

    /// <summary>
    /// A game that wasn't found, whose own file is in the folder of one that was: very likely the same game under another id.
    /// Only offered, not done: a file name alone (Game.exe) is not proof.
    /// </summary>
    public IReadOnlyList<(GameInfo Missing, GameInfo Found, string File)> SameGameHints()
    {
        var games = Games();
        var hints = new List<(GameInfo, GameInfo, string)>();
        foreach (var missing in games.Where(g => g.Context is null))
        {
            foreach (var found in games.Where(g => g.Context is not null))
            {
                if (GameContext.MatchProbe(missing.Game, found.Context!.GameDir) is not { } file) continue;
                hints.Add((missing, found, file));
                break;
            }
        }
        return hints;
    }

    public GameInfo Game(string gameKey) => Games().FirstOrDefault(g => g.Game.Key == Canon(gameKey)) ?? throw new GdimmException($"There are no mods for '{gameKey}' in the list.");

    /// <summary>Whether it is a game that Steam has on this PC. It can be a pretend Steam.</summary>
    public static bool RunBySteam(GameInfo game) => game is { Game.SteamAppId: not null, Context.BuildId: not null };

    /// <summary>
    /// What starts the game, for the system to open: Steam's own address for it. null for a game Steam doesn't run, and with a
    /// pretend Steam library: the real Steam would start the real game.
    /// </summary>
    public static string? PlayAddress(GameInfo game) => Pretend.Steam is null && RunBySteam(game) ? "steam://rungameid/" + game.Game.SteamAppId : null;

    /// <summary>
    /// How the mods in the game want it started from here. Those count that are switched on and in the game, in the build and with the
    /// settings they have there: what isn't applied yet changes nothing about Play.
    /// </summary>
    public Launch LaunchOf(GameInfo game)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        var on = EnabledIds(game.Game.Key);
        var (mods, unknown) = (new List<EnabledMod>(), new List<string>());
        foreach (var applied in Applied(game).Where(a => on.Contains(a.Id)))
        {
            var versions = VersionsOf(game.Game.Key, applied.Id);
            if (versions.FirstOrDefault(p => p.ContentId == applied.ContentId) is { } package) mods.Add(EnabledMod.Of(package, applied.Settings));
            else if (versions.Any(p => p.Manifest.Install.Any(op => op is LaunchOp))) unknown.Add(applied.Name);
        }
        if (!mods.Any(m => m.Manifest.Install.Any(op => op is LaunchOp))) mods = [];
        Launch launch;
        try { launch = Launch.Of(ctx, Planner.Order(mods), mods.Count == 0 ? null! : new OffLimits(ctx, Home), (_, path) => File.Exists(path)); }
        catch (GdimmException e) { launch = Launch.Broken(ctx, mods, e.Message); }
        launch.Unknown = unknown;
        return launch;
    }

    /// <summary>
    /// What lets Steam check a game's files and repair them ("Verify integrity of game files"), for the system to open.
    /// null for a game Steam doesn't run, and with a pretend Steam library: the real Steam would take it for the real game.
    /// </summary>
    public static string? VerifyAddress(GameInfo game) =>
        Pretend.Steam is null && RunBySteam(game) ? "steam://validate/" + game.Game.SteamAppId : null;

    // ---- back to the game as Steam installed it

    /// <summary>Whether there is a list of the game's original files to go back to: only Steam has one.</summary>
    public static bool CanRevert(GameInfo game) => RunBySteam(game);

    /// <summary>What reverting would do. Changes nothing. It also works when GDIMM's own records of the game can't be used any more.</summary>
    public RevertScan LookForRevert(GameInfo game) => LookForRevert(game, out _);

    RevertScan LookForRevert(GameInfo game, out Plan? allOff)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        GameState? state = null;
        allOff = null;
        try
        {
            state = State(ctx);
            allOff = Plan(game, allOff: true);
        }
        catch (RecordUndecided e) when (!e.Unreadable) { throw; }      // whose it is, and what it is, comes first
        catch (GdimmException) { }
        // the records are good, and what they say about the other prefix is nowhere else: they can't go out with the rest
        if (state is not null && Planner.InOtherPrefix(ctx, state) is { } elsewhere) throw new GdimmException(elsewhere);
        // another GDIMM is in the middle of an Apply: its journal, the records and the originals are in use, not broken
        if (state is { Busy: true }) throw new GdimmException($"Another GDIMM (a window, or the command line) is applying mods to {ctx.Game.Name} right now. Wait until it is done, then look again.");
        var usable = allOff is { CanApply: true };
        if (!usable) allOff = null;
        return Core.Revert.Look(ctx, usable ? state : null);
    }

    /// <summary>
    /// The first step of going back: takes this manager's mods out, then moves out whatever Steam didn't install.
    /// The game's own files are left as they are, and the switches too, so the mods can be applied again right away.
    /// Whether Steam then checks the game's own files is a second step (KeepChangedFiles, then VerifyAddress): it reads
    /// the whole game, and most of the time there is nothing for it to find.
    /// </summary>
    public RevertResult Revert(GameInfo game, Action<string>? progress = null)
    {
        LookForRevert(game, out var allOff);      // a missing list from Steam stops it here, before anything is changed
        var ctx = game.Context!;
        CheckNotRunning(ctx);
        if (allOff is not null) Apply(allOff, progress);
        return Core.Revert.MoveOut(LookForRevert(game), progress);
    }

    /// <summary>
    /// Before Steam checks the game (VerifyAddress, which is the caller's to start): keeps a copy of the game's files that
    /// have another size than Steam's, because Steam is about to replace them. "Put back" returns them.
    /// </summary>
    /// <param name="into">The folder that Revert moved files to just now, so both lie together; null for a folder of their own.</param>
    /// <returns>The folder the copies are in; <paramref name="into"/> as it was given when no file is changed.</returns>
    public string? KeepChangedFiles(GameInfo game, string? into = null, Action<string>? progress = null)
    {
        var scan = LookForRevert(game);
        CheckNotRunning(game.Context!);
        return Core.Revert.KeepChanged(scan, into, progress);
    }

    /// <summary>Puts back what an earlier Revert moved out (one of Revert.Earlier's folders).</summary>
    public (int Back, int Stayed) PutBack(GameInfo game, string folder)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        CheckNotRunning(ctx);
        if (State(ctx).Applied.Count > 0) throw new GdimmException("Mods are in the game. Take them out with \"All off\" first, then put the old files back.");
        return Core.Revert.PutBack(ctx, folder);
    }

    static void CheckNotRunning(GameContext ctx)
    {
        var running = ctx.RunningProcesses();
        if (running.Count > 0) throw new GdimmException($"Close {ctx.Game.Name} first ({string.Join(", ", running)} is running). Its files can't be changed while it runs.");
    }

    /// <summary>Everything about the game and what stands in the way, as a text to send to someone who helps.</summary>
    public string Describe(GameInfo game, Plan? plan, string? failure = null)
    {
        try
        {
            if (game.Context is not null) State(game.Context);
        }
        catch (GdimmException e)
        {
            failure ??= e.Message;
        }
        return PlanReport.Full(game, Mods(game), Applied(game), plan, failure);
    }

    /// <summary>A game by its key, its id, its Steam number, or a part of its name.</summary>
    public GameInfo FindGame(string text)
    {
        var games = Games();
        // a game that isn't on Steam goes by its id, with or without the "game:" the manager puts before it, also by one that was joined to another
        var (key, bare) = (Canon(text), Canon("game:" + text));
        var hits = games.Where(g => g.Game.Key == key || g.Game.Key == bare || g.Game.SteamAppId?.ToString() == text).ToList();
        if (hits.Count == 0) hits = [.. games.Where(g => g.Game.Name.Contains(text, StringComparison.OrdinalIgnoreCase))];
        // "gome": the first part of its mods' ids, or the name's initials
        if (hits.Count == 0)
            hits = [.. games.Where(g => ModsFor(g.Game.Key).Any(p => p.Manifest.Id.StartsWith(text + ".", StringComparison.OrdinalIgnoreCase)) ||
                PluginsFor(g.Game.Key).Any(p => p.Id.StartsWith(text + ".", StringComparison.OrdinalIgnoreCase)) ||
                string.Concat(g.Game.Name.Split([' ', '-', ':'], StringSplitOptions.RemoveEmptyEntries).Select(w => w[0])).Equals(text, StringComparison.OrdinalIgnoreCase))];
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new GdimmException($"No game in the list matches '{text}'. Games with mods: {(games.Count == 0 ? "none yet (add a mod first)" : string.Join(", ", games.Select(g => g.Game.Name)))}."),
            _ => throw new GdimmException($"'{text}' matches several games: {string.Join(", ", hits.Select(g => g.Game.Name))}."),
        };
    }

    /// <summary>What is in a game. Throws RecordUndecided when that isn't this home's to say before the player has decided (RecordToDecide).</summary>
    public GameState State(GameContext ctx) => GameState.Load(ctx, Hashes, Key);

    /// <summary>The mods in the game, to show. None when the game's records can't be read; Plan says so then.</summary>
    public IReadOnlyList<AppliedMod> Applied(GameInfo game)
    {
        if (game.Context is null) return [];
        try { return State(game.Context).Applied; }
        catch (GdimmException) { return []; }
    }

    public IReadOnlyList<ModInfo> Mods(GameInfo game)
    {
        var applied = Applied(game);
        var enabled = EnabledIds(game.Game.Key);
        var held = Held(game);
        return [.. ModsFor(game.Game.Key).Select(p => new ModInfo(p, enabled.Contains(p.Manifest.Id), applied.FirstOrDefault(a => a.Id == p.Manifest.Id), SettingsOf(game.Game.Key, p.Manifest.Id))
        {
            Held = held.FirstOrDefault(h => h.Id == p.Manifest.Id),
        })];
    }

    /// <summary>The mods that are switched on, with their settings.</summary>
    List<EnabledMod> EnabledMods(string gameKey)
    {
        var enabled = new List<EnabledMod>();
        var packages = ModsFor(gameKey).ToDictionary(p => p.Manifest.Id);
        foreach (var id in EnabledIds(gameKey))
            if (packages.TryGetValue(id, out var package)) enabled.Add(EnabledMod.Of(package, SettingsOf(gameKey, id)));
        return enabled;
    }

    /// <summary>For the tests: stands in for a plugin that makes files, so a test needs no compiled plugin.</summary>
    internal Func<string, string, FileMaker?>? TestMakers { get; set; }
    /// <summary>The same for a plugin that builds files from what mods give it.</summary>
    internal Func<string, string, (Gdimm.Plugins.IFileBuilder Builder, string Build)?>? TestBuilders { get; set; }

    /// <summary>What Apply would do now. With allOff, what going back to the normal game would do.</summary>
    public Plan Plan(GameInfo game, bool allOff = false)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        LookAgain();      // a plugin that the command line has switched off meanwhile must not be asked for anything
        GameState state;
        try { state = State(ctx); }
        catch (RecordUndecided e) when (!e.Unreadable)
        {
            var undecided = new Plan { Context = ctx, SetAsideDir = SetAsideOf(game.Game.Key) };
            undecided.Problems.Add(new Problem(Severity.Blocking, e.Message, [], ProblemKind.Record));
            return undecided;
        }
        // a held mod counts as not in the game. With allOff that is worked out too: the switches stay on, and Apply takes the records away that show it
        var held = FindHeld(ctx, state, out var leftAlone);
        List<EnabledMod> enabled = allOff ? [] : [.. EnabledMods(game.Game.Key).Where(m => held.All(h => h.Id != m.Id))];
        var plan = Planner.Build(ctx, state, enabled, Hashes, SetAsideOf(game.Game.Key), KnownBuild(ctx, state), ModsFor(game.Game.Key).ToDictionary(p => p.Manifest.Id, p => p.Manifest.Name), Canon,
            (pluginId, name) => TestMakers?.Invoke(pluginId, name) ?? (PluginsFor(game.Game.Key).FirstOrDefault(p => p.Id == pluginId) is { } plugin ? PluginCode.Maker(plugin, name) : null),
            (pluginId, name) => TestBuilders?.Invoke(pluginId, name) ?? (PluginsFor(game.Game.Key).FirstOrDefault(p => p.Id == pluginId) is { } builder ? PluginCode.Builder(builder, name) : null),
            pluginId => PluginsFor(game.Game.Key).FirstOrDefault(p => p.Id == pluginId), Ranking(game.Game.Key), Home, PluginOff);
        (plan.Held, plan.LeftAlone) = (held, leftAlone);
        plan.HeldOff = FindHeldOff(ctx, state);
        foreach (var off in plan.HeldOff.Where(h => state.Applied.Any(a => a.Id == h.Id)))
            plan.Notes.Add($"{off.Name} is switched off and goes out of the game. The game was updated (build {off.From} to {off.To}) and a file it replaces is no longer what was there, so it is held: switched on again, it stays out until you apply it anyway.");
        if (!allOff && Planner.InOtherPrefix(ctx, state) is null)      // in another prefix only one thing is true, and it is said already
            plan.Problems.AddRange(held.Select(h => new Problem(Severity.Warning, h.Message, [h.Id], ProblemKind.GameFiles)));
        if (Planner.InOtherPrefix(ctx, state) is null)
        {
            var coming = plan.Actions.Select(a => (a.Key, Entry: a.NewEntry)).Concat(plan.EntryUpdates.Select(u => (u.Key, Entry: u.Value))).Where(f => f.Entry is not null).Select(f => f.Key).ToHashSet();
            plan.Loose = FindLoose(ctx, plan.NewApplied, key => state.Files.ContainsKey(key) || coming.Contains(key));
            if (plan.Loose is not null) plan.Notes.Add(plan.Loose.Text);
        }
        // a mod that is in the game but no longer in the list can still be taken out: its files and originals are on record
        return plan;
    }

    /// <param name="holdsLater">the caller writes the holds down itself, with <see cref="RememberHolds"/>: for a window that applies on
    /// another thread than the one its settings are changed on</param>
    public void Apply(Plan plan, Action<string>? progress = null, bool holdsLater = false)
    {
        KeepsKey();
        var state = State(plan.Context);
        // made from other records than the game has now: another GDIMM has applied in between, and what this plan takes
        // for the game's own files and for its saved originals isn't true any more
        if (state.Stamp != plan.StateStamp && !plan.NothingToDo)
            throw new GdimmException($"Something else has changed {plan.Context.Game.Name}'s mods since this was worked out (another GDIMM window, or the command line). Nothing was changed now. Look again, then apply.");
        _applying = true;
        try
        {
            Applier.Execute(plan, state, Hashes, progress);
            if (!plan.NothingToDo && !holdsLater) KeepHeld(plan, whole: true);
        }
        catch (GdimmException) when (!holdsLater && plan.Held.Count + plan.HeldOff.Count > 0)
        {
            // it stopped halfway, and what showed that the update changed a file can be off the record already.
            // (Asked in here and not in the "when": that is worked out while the Apply still has its journal open)
            if (RecordsChanged(plan)) KeepHeld(plan, whole: false);
            throw;
        }
        finally { _applying = false; }
    }

    bool RecordsChanged(Plan plan)
    {
        try { return State(plan.Context).Stamp != plan.StateStamp; }
        catch (GdimmException) { return true; }
    }

    string SetAsideOf(string gameKey) => Path.Combine(SetAsideDir, SafeName(gameKey.Replace(':', '-')));

    /// <summary>What all that is set aside takes on the disk.</summary>
    public long SetAsideSize => SetAside.SizeOf(SetAsideDir);

    /// <summary>In a pretend setup: what is pretend and what isn't, in one line (Pretend.Line). Else null.</summary>
    public string? PretendLine() => Pretend.Steam is null ? null : Pretend.Line([.. Games().Where(g => ChosenDir(g.Game.Key) is not null).Select(g => (g.Game.Name, ChosenDir(g.Game.Key)!))]);

    /// <summary>The files of a game that were kept for the player (originals that nothing put back, and files of mods that were changed), and the folders they are in.</summary>
    public (IReadOnlyList<string> Files, IReadOnlyList<string> Folders) KeptFor(string gameKey)
    {
        // a game that was joined with another has what was kept under its old id, too
        var found = JoinedTo(gameKey).Prepend(Canon(gameKey)).Select(SetAsideOf).Distinct().Select(folder => (Folder: folder, Files: SetAside.In(folder))).Where(f => f.Files.Count > 0).ToList();
        return ([.. found.SelectMany(f => f.Files)], [.. found.Select(f => f.Folder)]);
    }

    /// <summary>What is kept for the player, how much of it and where: a sentence for each of the two kinds, without its full stop.</summary>
    public IEnumerable<string> KeptWords(string gameKey)
    {
        var all = KeptFor(gameKey).Folders.SelectMany(folder => SetAside.In(folder).Select(file => (Folder: folder, Changed: SetAside.IsChanged(folder, file)))).ToList();
        string In(bool changed) => string.Join(" and ", all.Where(f => f.Changed == changed).Select(f => f.Folder).Distinct());
        if (all.Count(f => !f.Changed) is > 0 and var before)
            yield return $"{(before == 1 ? "1 file that was" : $"{before} files that were")} in the game before the mods, and that nothing put back, {(before == 1 ? "is" : "are")} kept for you in {In(false)}";
        if (all.Count(f => f.Changed) is > 0 and var changed)
            yield return $"{(changed == 1 ? "1 file of a mod that was changed after it went in is" : $"{changed} files of mods that were changed after they went in are")} kept for you in {In(true)}";
    }

    public string Report(GameInfo game)
    {
        var ctx = game.Context ?? throw new GdimmException(game.WhyNot);
        return Fingerprint.Report(game.Game.Name, State(ctx).Applied, ctx.BuildId, mod => SettingsShown(game.Game.Key, mod), LooseIn(game));
    }
}
