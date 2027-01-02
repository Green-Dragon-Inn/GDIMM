namespace Gdimm.Core;

/// <summary>
/// Saved originals that nothing puts back into the game: what was there before the mods, when the game or somebody else has
/// written over the mod's file since. It can be the player's own (a map they made), and then it is nowhere else. They are kept
/// in a folder of the player's, below the manager's own. The manager never deletes anything in there.
/// </summary>
static class SetAside
{
    /// <summary>At the end of the name of the folder for files of mods that were changed after they went in: they weren't in the game before the mods.</summary>
    const string ChangedSuffix = " (changed)";

    /// <summary>Whether a file that is kept in a game's folder for these is a mod's that was changed, and not what was there before the mods.</summary>
    public static bool IsChanged(string folder, string file) => Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar)[0].EndsWith(ChangedSuffix, StringComparison.Ordinal);

    /// <param name="folder">the game's folder for these</param>
    /// <param name="moment">the name of the folder for this Apply</param>
    /// <param name="needed">another file still needs this original, or will after this Apply: then it is copied. Else it is moved: a second
    /// name for it would let the player's changes to what is theirs now into what the manager puts back</param>
    /// <param name="from">the file itself, when it isn't a saved original: a mod's, which was changed outside</param>
    /// <returns>Where the file is now. One that is there from before (an Apply that was cut short) isn't kept twice.</returns>
    public static string Keep(GameContext ctx, FileEntry file, string folder, string moment, bool needed, HashCache hashes, string? from = null)
    {
        var original = file.Original!;
        string rel;
        try { rel = PathRules.Normalize(file.Rel, file.Rel).Replace('/', Path.DirectorySeparatorChar); }
        catch (GdimmException) { rel = original.Sha256; }      // a name that only somebody else's record can have
        if (from is not null && hashes.Of(from)?.Sha != original.Sha256) throw new GdimmException($"{file.Shown} changed while GDIMM was working. Nothing was lost; try again.");
        if (Directory.Exists(folder))
            foreach (var earlier in Directory.EnumerateDirectories(folder).Where(d => !d.EndsWith(Records.AwaySuffix, StringComparison.Ordinal)))
                if (new FileInfo(Path.Combine(earlier, rel)) is { Exists: true } there && there.Length == original.Size && hashes.Of(there.FullName)?.Sha == original.Sha256) return there.FullName;
        // one that is damaged is kept too, and not under the name of what it isn't
        var saved = from ?? GameState.BackupFile(ctx, original.Sha256);
        if (from is null)
        {
            if (SafeFile.Look(saved) != Thing.File) throw new GdimmException($"The saved original of {file.Shown} is not there any more, or is a link. Nothing was changed; look again.");
            hashes.Forget(saved);
            if (hashes.Of(saved)?.Sha != original.Sha256) rel += ".damaged";
        }
        var kind = from is not null || file.WrittenOver ? ChangedSuffix : "";
        var place = Path.Combine(folder, moment + kind, rel);
        for (var n = 2; Path.Exists(place); n++) place = Path.Combine(folder, $"{moment} ({n}){kind}", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(place)!);
        if (!needed && OneDrive.Move(saved, place)) return place;      // not to another drive
        // whole under another name first: half a file mustn't look like the player's
        var half = place + ".gdimm-new";
        try
        {
            SafeFile.Copy(saved, half);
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
        try { return Directory.Exists(folder) ? SafeFile.FilesIn(folder).Sum(f => new FileInfo(f).Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The files that are kept in a game's folder for these. A record that was put away there is none of them.</summary>
    public static IReadOnlyList<string> In(string folder)
    {
        try { return Directory.Exists(folder) ? [.. SafeFile.FilesIn(folder).Where(f => !f.Contains(Records.AwaySuffix + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Order(StringComparer.Ordinal)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
