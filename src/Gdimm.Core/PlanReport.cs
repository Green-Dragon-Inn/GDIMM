using System.Text;

namespace Gdimm.Core;

/// <summary>
/// What stands in the way of an Apply, in words: one line for the window, and a plain text by sort of problem,
/// to read and to paste into a chat for someone who helps.
/// </summary>
public static class PlanReport
{
    static (string Title, string What, string Fix) About(ProblemKind kind, bool steam) => kind switch
    {
        ProblemKind.Record => ("A record of mods that you have to decide on", "", ""),
        ProblemKind.UnexpectedFiles => ("Unexpected files in the game folder",
            "These files weren't put there by GDIMM. Another mod manager or an earlier install by hand may have done it. GDIMM doesn't write over them, so nothing was changed.",
            "Take that mod out the way it was put in" + (steam ? ", or use \"Revert to the original game\" in GDIMM." : ".")),
        ProblemKind.GameFiles => ("Game files that aren't what the mod expects",
            "The game is another version than the one the mod was made for, or something else has changed its files.",
            steam ? "Use Steam's \"Verify integrity of game files\". If this stays, the mod doesn't support your version of the game." : "Repair or update the game. If this stays, the mod doesn't support your version of the game."),
        ProblemKind.Missing => ("Something a mod needs isn't there", "", "Switch on what is off. For what isn't in your list, ask whoever gave you the mod."),
        ProblemKind.Conflict => ("Mods that can't be on together", "", "Switch one of them off."),
        ProblemKind.NotReady => ("The game isn't ready", "", ""),
        _ => ("Other problems", "", ""),
    };

    static bool IsSteam(Plan plan) => plan.Context is { BuildId: not null, Game.SteamAppId: not null };
    static int Count(IEnumerable<Problem> problems) => problems.Sum(p => p.Files?.Count ?? 1);
    static string Files(int n) => n == 1 ? "1 file" : n + " files";

    /// <summary>Files are named as they lie in the game folder; the ones elsewhere keep the name of their folder.</summary>
    static string Shown(string file) => file.Replace("{game}/", "", StringComparison.Ordinal);

    /// <summary>One line: what stands in the way, without the details.</summary>
    public static string Brief(Plan plan)
    {
        var kinds = plan.Blocking.GroupBy(p => p.Kind).OrderBy(g => g.Key).ToList();
        if (kinds.Count == 0) return "";
        if (kinds.Count > 1) return string.Join(" · ", kinds.Select(k => $"{About(k.Key, false).Title} ({Count(k)})"));
        var problems = kinds[0].ToList();
        if (kinds[0].Key == ProblemKind.UnexpectedFiles)
            return $"Unexpected files in the game folder ({Count(problems)}). Another mod manager or an earlier install may have put them there.";
        var text = OneLine(problems[0]);
        return problems.Count == 1 ? text : $"{text.TrimEnd('.')} (and {problems.Count - 1} more)";
    }

    static string OneLine(Problem problem) => problem.Files switch
    {
        null => problem.Message,
        [var only] => $"{problem.Message}: {Shown(only)}",
        var many => $"{problem.Message} ({Files(many.Count)})",
    };

    /// <summary>"A, B and C", and no more than four of them.</summary>
    public static string Names(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : names.Count <= 4 ? $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}" : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} others";

    /// <summary>", the same as Lib A's" for a choice that comes to the same copy as another one; otherwise empty.</summary>
    public static string SameCopy(Problem problem, string modId) =>
        problem.Choices.FirstOrDefault(c => c.ModId == modId) is { } choice && problem.Choices.Where(c => c.ModId != modId && !choice.Over.Contains(c.ModId)).Select(c => c.Name).ToList() is { Count: > 0 } same
            ? $", the same as {Names(same)}'s" : "";

    /// <summary>A conflict that the player can settle, on one line: what it is about, and whose has to be used when there is only one answer.</summary>
    public static string Question(Problem problem) =>
        OneLine(problem) + (problem.Choices is [var only] ? $". They can be on together if {only.Name}'s is used" : "");

    /// <summary>Everything that stands in the way by sort, then warnings and notes. Empty when there is nothing to say.</summary>
    public static string Problems(Plan plan)
    {
        var text = new StringBuilder();
        void Section(string title, params string[] sentences)
        {
            if (text.Length > 0) text.AppendLine();
            text.AppendLine(title.ToUpperInvariant());
            foreach (var sentence in sentences) if (sentence.Length > 0) text.AppendLine(sentence);
        }
        foreach (var kind in plan.Blocking.GroupBy(p => p.Kind).OrderBy(g => g.Key))
        {
            var (title, what, fix) = About(kind.Key, IsSteam(plan));
            if (kind.Any(p => p.Choices.Count > 0))
                fix = kind.All(p => p.Choices.Count > 0) ? "Choose whose is used, as it says below. Or switch one of them off." : "Where it says so below, choose whose is used. Otherwise switch one of them off.";
            // some have their own way out, and the general advice is only for the others
            if (kind.Any(p => p.Fix is not null)) fix = string.Join(" ", kind.Select(p => p.Fix ?? fix).Distinct());
            Section($"{title} ({Count(kind)})", what, fix.Length > 0 ? "What helps: " + fix : "");
            foreach (var problem in kind)
            {
                text.AppendLine();
                text.AppendLine("  " + problem.Message + (problem.Files is null ? "" : ":"));
                var copies = problem.Choices.Count == 0 ? [] : problem.Copies.GroupBy(c => c.File).Take(3).ToDictionary(g => g.Key, g => g.ToList());
                foreach (var file in problem.Files ?? [])
                {
                    text.AppendLine("    " + Shown(file));
                    if (copies.Remove(file, out var all)) foreach (var copy in all) text.AppendLine($"      {copy.Name}'s: {copy.Facts.Value}{SameCopy(problem, copy.ModId)}");
                }
                if (problem.Choices is [var only]) text.AppendLine($"  They can be on together if {only.Name}'s is used (the mod priority).");
                else if (problem.Choices.Count > 0)
                    text.AppendLine($"  {(problem.ModIds.Count == 2 ? "These two" : "They")} can be on together when you choose whose is used (the mod priority){(problem.Choices.Count < problem.ModIds.Count ? ": " + string.Join(" or ", problem.Choices.Select(c => c.Name + "'s")) : "")}.");
            }
        }
        var warnings = plan.Warnings.Select(w => w.Message).ToList();
        if (warnings.Count > 0) Section($"Warnings ({warnings.Count})", [.. warnings.Select(w => "  " + w)]);
        if (plan.Notes.Count > 0) Section($"Notes ({plan.Notes.Count})", [.. plan.Notes.Select(n => "  " + Shown(n))]);
        return text.ToString();
    }

    /// <summary>A path without the player's name in it: this text is meant to be sent to others.</summary>
    public static string Tidy(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 3 ? text.Replace(home, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) : text;
    }

    /// <summary>The whole text for a person who helps: which manager, game and mods, then everything there is to say.</summary>
    /// <param name="failure">What went wrong when something was tried, when that is what the text is for.</param>
    public static string Full(GameInfo game, IReadOnlyList<ModInfo> mods, IReadOnlyList<AppliedMod> applied, Plan? plan, string? failure = null)
    {
        var text = new StringBuilder();
        text.AppendLine($"GDIMM {ManagerInfo.Shown} on {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}");
        text.AppendLine($"Game: {game.Game.Name}" + (game.Context is not { } ctx ? "" :
            (ctx.BuildId is { Length: > 0 } build ? $", Steam build {build}" : "") + (ctx.Platform switch { "proton" => ", Windows game on Linux", "linux" => ", Linux version", _ => "" })));
        if (game.Context is { } found)
        {
            text.AppendLine("Folder: " + found.GameDir);
            if (found.Platform == "proton") text.AppendLine("Wine prefix: " + (found.PrefixDir ?? "not known"));
        }
        else text.AppendLine(game.WhyNot);
        void List(string title, IEnumerable<string> lines)
        {
            var all = lines.ToList();
            text.AppendLine(title + (all.Count == 0 ? " none" : ""));
            foreach (var line in all) text.AppendLine("  " + line);
        }
        List("Switched on:", mods.Where(m => m.Enabled).Select(m => $"{m.Manifest.Name} {m.Manifest.Version} (build {m.Package.ContentId})"));
        List("In the game now:", applied.SelectMany(a => (string[])[$"{a.Name} {a.Version} (build {a.ContentId})", .. Fingerprint.Details(a).Select(d => "  " + d)]));
        if (failure is not null)
        {
            text.AppendLine();
            text.AppendLine("WHAT WENT WRONG");
            text.AppendLine(failure);
        }
        var problems = plan is null ? "" : Problems(plan);
        if (problems.Length > 0) text.AppendLine().Append(problems);
        return Tidy(text.ToString().TrimEnd() + Environment.NewLine);
    }
}
