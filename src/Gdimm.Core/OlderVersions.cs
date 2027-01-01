namespace Gdimm.Core;

/// <summary>One version of a mod on this PC, and why it stays.</summary>
/// <param name="Size">what its file takes on the disk</param>
/// <param name="Why">"in use", "in the game", "newest", "previous", "pinned"; empty for an older version, which stays only while there is room</param>
/// <param name="Goes">it is an older version, and there is no room for it</param>
public sealed record KeptVersion(Package Package, long Size, IReadOnlyList<string> Why, bool Goes)
{
    public string Version => Package.Manifest.Version.ToString();
    public bool Older => Why.Count == 0;
}

/// <summary>The older versions of the mods in the list, and which of them a clean-up would let go.</summary>
/// <param name="LeftAlone">games whose mods nothing is let go of, because what is in the game can't be known now</param>
public sealed record CleanUpScan(IReadOnlyList<KeptVersion> Older, IReadOnlyList<string> LeftAlone)
{
    public IReadOnlyList<KeptVersion> Going => [.. Older.Where(v => v.Goes)];
    public long Room => Older.Sum(v => v.Size);

    /// <summary>"3 versions of 2 mods, 620 MB"</summary>
    public string Summary()
    {
        var mods = Going.Select(v => (v.Package.Manifest.Game.Key, v.Package.Manifest.Id)).Distinct().Count();
        return $"{Going.Count} version{(Going.Count == 1 ? "" : "s")} of {mods} mod{(mods == 1 ? "" : "s")}, {ByteSize.Of(Going.Sum(v => v.Size))}";
    }

    /// <summary>A line for each mod that versions would go of.</summary>
    public IReadOnlyList<string> Lines() =>
        [.. Going.GroupBy(v => (v.Package.Manifest.Game.Key, v.Package.Manifest.Id)).Select(g =>
            $"{g.First().Package.Manifest.Name}: {string.Join(", ", g.Select(v => v.Version))} ({ByteSize.Of(g.Sum(v => v.Size))})")];
}

/// <summary>What letting versions go came to. Failed: files that couldn't be deleted, which are still in the list.</summary>
public sealed record LetGo(IReadOnlyList<KeptVersion> Gone, IReadOnlyList<KeptVersion> Failed)
{
    public string Message()
    {
        var parts = new List<string>();
        if (Gone.Count > 0) parts.Add($"Let go of {Gone.Count} older version{(Gone.Count == 1 ? "" : "s")} ({Names(Gone)}), {ByteSize.Of(Gone.Sum(v => v.Size))}.");
        if (Failed.Count > 0) parts.Add($"Couldn't delete {Names(Failed)}: the file is in use or can't be changed, so it stays for now.");
        return string.Join(" ", parts);
    }

    /// <summary>The versions, with the mods' names when they are of more than one; oldest first.</summary>
    static string Names(IReadOnlyList<KeptVersion> versions)
    {
        var mods = versions.GroupBy(v => (v.Package.Manifest.Game.Key, v.Package.Manifest.Id)).ToList();
        return mods.Count == 1 ? string.Join(", ", versions.Select(v => v.Version))
            : string.Join("; ", mods.Select(g => g.First().Package.Manifest.Name + " " + string.Join(", ", g.Select(v => v.Version))));
    }
}

/// <summary>
/// Which versions of a mod stay. The one in use, the one in the game, the newest, the one before it and the pinned ones
/// always do. The others are "older versions": they stay while together they are no bigger than the limit.
/// </summary>
public static class OlderVersions
{
    /// <param name="Bytes">null: no limit</param>
    public sealed record Limit(string Id, string Label, long? Bytes);

    public static readonly IReadOnlyList<Limit> Limits =
    [
        new("none", "None", 0),
        new("250MB", "250 MB", 250L << 20),
        new("500MB", "500 MB", 500L << 20),
        new("1GB", "1 GB", 1L << 30),
        new("5GB", "5 GB", 5L << 30),
        new("all", "Keep everything", null),
    ];
    public static readonly Limit Default = Limits[2];

    /// <summary>
    /// Newest first. Test builds of one number have a label made from their contents, which says nothing about their age:
    /// between those, the file made last is the newer one.
    /// </summary>
    public static IOrderedEnumerable<Package> NewestFirst(IEnumerable<Package> versions) => versions.OrderByDescending(p => p, ByAge);

    static readonly Comparer<Package> ByAge = Comparer<Package>.Create((a, b) =>
    {
        var (x, y) = (a.Manifest.Version, b.Manifest.Version);
        var order = x.CompareTo(y);
        if (order == 0 || !IsTest(x) || !IsTest(y) || ModVersion.Parse(Numbers(x)).CompareTo(ModVersion.Parse(Numbers(y))) != 0) return order;
        var made = File.GetLastWriteTimeUtc(a.Location).CompareTo(File.GetLastWriteTimeUtc(b.Location));
        return made != 0 ? made : order;
    });

    /// <summary>Whether a package is newer than another version of the same mod, as NewestFirst has it.</summary>
    public static bool IsNewer(Package package, Package than) => ByAge.Compare(package, than) > 0;

    /// <summary>Two test builds of one number: their versions don't say which is the newer one.</summary>
    public static bool TestsOfOne(ModVersion a, ModVersion b) => IsTest(a) && IsTest(b) && !a.Equals(b) && ModVersion.Parse(Numbers(a)).CompareTo(ModVersion.Parse(Numbers(b))) == 0;

    static bool IsTest(ModVersion version) => version.Label?.StartsWith("dev", StringComparison.Ordinal) == true;
    static string Numbers(ModVersion version) => string.Join('.', version.Numbers);

    /// <param name="newestFirst">every version of one mod</param>
    /// <param name="inGame">the build that is in the game</param>
    /// <param name="limit">null: nothing goes</param>
    public static IReadOnlyList<KeptVersion> Judge(IReadOnlyList<Package> newestFirst, ModVersion? inUse, string? inGame, IReadOnlyList<ModVersion> pinned, long? limit)
    {
        var all = newestFirst.Select((package, i) =>
        {
            var why = new List<string>();
            if (package.Manifest.Version.Equals(inUse)) why.Add("in use");
            if (package.ContentId == inGame) why.Add("in the game");
            if (i == 0) why.Add("newest");
            if (i == 1) why.Add("previous");
            if (pinned.Contains(package.Manifest.Version)) why.Add("pinned");
            var file = new FileInfo(package.Location);
            return new KeptVersion(package, file.Exists ? file.Length : 0, why, false);
        }).ToList();
        var room = all.Where(v => v.Older).Sum(v => v.Size);
        for (var i = all.Count - 1; i >= 0 && room > limit; i--)
        {
            if (!all[i].Older) continue;
            room -= all[i].Size;
            all[i] = all[i] with { Goes = true };
        }
        return all;
    }
}
