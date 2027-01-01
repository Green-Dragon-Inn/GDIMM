namespace Gdimm.Core;

/// <summary>
/// Saved originals that nothing puts back into the game: what was there before the mods, when the game or somebody else has
/// written over the mod's file since. It can be the player's own (a map they made), and then it is nowhere else. They are kept
/// in a folder of the player's, below the manager's own. The manager never deletes anything in there.
/// </summary>
static class SetAside
{
    /// <param name="folder">the game's folder for these</param>
    /// <param name="moment">the name of the folder for this Apply</param>
    /// <param name="needed">another file still needs this original, or will after this Apply: then it is copied. Else it is moved: a second
    /// name for it would let the player's changes to what is theirs now into what the manager puts back</param>
    /// <returns>Where the file is now. One that is there from before (an Apply that was cut short) isn't kept twice.</returns>
    public static string Keep(GameContext ctx, FileEntry file, string folder, string moment, bool needed, HashCache hashes)
    {
        var original = file.Original!;
        var rel = PathRules.Normalize(file.Rel, file.Rel).Replace('/', Path.DirectorySeparatorChar);
        if (Directory.Exists(folder))
            foreach (var earlier in Directory.EnumerateDirectories(folder))
                if (new FileInfo(Path.Combine(earlier, rel)) is { Exists: true } there && there.Length == original.Size && hashes.Of(there.FullName)?.Sha == original.Sha256) return there.FullName;
        var place = Path.Combine(folder, moment, rel);
        for (var n = 2; Path.Exists(place); n++) place = Path.Combine(folder, $"{moment} ({n})", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(place)!);
        var saved = GameState.BackupFile(ctx, original.Sha256);
        if (!needed && OneDrive.Move(saved, place)) return place;      // not to another drive
        // whole under another name first: half a file mustn't look like the player's
        var half = place + ".gdimm-new";
        try
        {
            File.Copy(saved, half, overwrite: true);
            File.Move(half, place);
        }
        finally
        {
            GameState.Discard(half);
        }
        return place;
    }

    /// <summary>What the files below a folder take. What can't be looked at counts as nothing.</summary>
    public static long SizeOf(string folder)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The files that are kept in a game's folder for these.</summary>
    public static IReadOnlyList<string> In(string folder)
    {
        try { return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
