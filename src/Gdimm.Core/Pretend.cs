namespace Gdimm.Core;

/// <summary>
/// A setup for trying things out, in which nothing of the real PC is used: what "gdimm-cli try" makes, and what somebody sets
/// up by hand. It is said with variables of this manager's own, so that they mean the same on every system and for the window too.
/// </summary>
public static class Pretend
{
    static string? Named(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : null;

    /// <summary>Where Steam is looked for in place of the real one. With it the real Steam is never asked for anything, and no real game is looked for.</summary>
    public static string? Steam => Named("GDIMM_STEAM_ROOTS");

    /// <summary>The folder that stands for the player's own ones: {documents} is "documents" in it, and so on. The Windows ones of a game that runs in Wine are in its prefix.
    /// It counts only together with a pretend Steam: left set by itself, it would move the files of the player's real games.</summary>
    public const string FoldersVariable = "GDIMM_PRETEND_FOLDERS";

    static string? Folders => Steam is null ? null : Named(FoldersVariable);

    /// <summary>A program that stands in for Steam's own and is given what that would be ("-applaunch" …). It counts only together with a pretend Steam, as the folders do.</summary>
    public static string? SteamProgram => Steam is null ? null : Named("GDIMM_PRETEND_STEAM");

    /// <summary>What to say when the folders are named and don't count; null when there is nothing to say.</summary>
    public static string? Ignored => Steam is null && Named(FoldersVariable) is { } all
        ? $"{FoldersVariable} is set (to {all}) and is ignored: it counts only together with GDIMM_STEAM_ROOTS, so that it can't move the files of your real games." : null;

    /// <summary>What is pretend and what isn't, in one line; null when nothing is.</summary>
    /// <param name="chosen">the games whose folder was chosen by hand, with it: they are used as they are</param>
    public static string? Line(IReadOnlyList<(string Name, string Dir)> chosen) => Steam is null ? null
        : $"A pretend Steam library is in use: games are looked for in {Steam} only (GDIMM_STEAM_ROOTS), and the real Steam isn't asked to start or check anything. " +
          (Folders is { } all ? $"Your own folders ({{documents}}, {{config}} and the others) are the ones in {all} ({FoldersVariable})." : $"{{documents}}, {{config}} and your other own folders are the real ones ({FoldersVariable} isn't set).") +
          (chosen.Count == 0 ? "" : $" Folders that were chosen by hand are used as they are: {string.Join(", ", chosen.Select(c => $"{c.Name} ({c.Dir})"))}.");

    /// <summary>What {root} stands for then; null when the real folders are used.</summary>
    public static string? Folder(string root) => Folders is { } all ? Path.Combine(Path.GetFullPath(all), root) : null;

    /// <summary>The roots that are folders of the player's own, by the system a game is made for.</summary>
    public static IReadOnlyList<string> Roots(bool windows) => windows ? ["documents", "appdata", "localappdata", "locallow"] : ["config", "data"];

    public const string NoPlay = "A pretend Steam library is in use (GDIMM_STEAM_ROOTS is set), so the real Steam isn't asked to start anything.";
}
