using System.IO.Enumeration;

namespace Gdimm.Core;

/// <summary>
/// Files in the folders that the game loads everything from (a mod's "loads_from") that no mod here brought: a plugin that was put in by
/// hand or by another tool. They are in the game whatever is switched on or off, so they are named. Nothing is ever done to them.
/// </summary>
/// <param name="More">the folders hold so much that the search was cut short: there can be more than these</param>
/// <param name="Loaded">a mod that names one of the folders is in the game. Without it nobody knows whether anything still loads them</param>
public sealed record LooseFiles(IReadOnlyList<(TargetPath Folder, string Name)> Files, bool More, bool Loaded)
{
    /// <summary>No more files and folders than this are looked at in one folder: it is done for every plan.</summary>
    internal const int Most = 20000;

    /// <summary>"3 files in BepInEx/plugins aren't from any mod here: A.dll, B.dll and 1 more. The game loads them too."</summary>
    public string Text
    {
        get
        {
            const int named = 2;
            var one = Files.Count == 1;
            var folders = Files.Select(f => f.Folder).DistinctBy(f => f.Key).Select(f => f.ToString().Replace("{game}/", "", StringComparison.Ordinal)).ToList();
            return $"{(More ? "At least " : "")}{Files.Count} file{(one ? "" : "s")} in {PlanReport.Names(folders)} {(one ? "isn't" : "aren't")} from any mod here: " +
                   $"{string.Join(", ", Files.Take(named).Select(f => Manifest.Clean(f.Name)))}{(Files.Count > named ? $" and {Files.Count - named} more" : "")}. The game {(Loaded ? "loads" : "may load")} {(one ? "it" : "them")} too.";
        }
    }

    /// <param name="places">the folders, each with whether the mod that names it is in the game</param>
    /// <param name="ours">whether a file (by key) is a mod's</param>
    /// <param name="steams">whether a file below {game} is the game's own. It is only asked when there is something to ask about</param>
    internal static LooseFiles? Find(GameContext ctx, IReadOnlyList<(LoadsFrom Where, bool On)> places, Func<string, bool> ours, Func<string, bool> steams)
    {
        var found = new List<(TargetPath Folder, string Name)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);      // a folder can be named twice, or inside another one
        var (more, loaded) = (false, false);
        foreach (var (where, on) in places)
        {
            try
            {
                var dir = ctx.Resolve(where.In);
                if (!Directory.Exists(dir)) continue;
                var all = new FileSystemEnumerable<(string Path, bool IsFolder)>(dir, (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory),
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                {
                    ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,      // a link can lead round in a circle
                };
                var looked = 0;
                foreach (var (path, isFolder) in all)
                {
                    if (looked++ >= Most)
                    {
                        more = true;
                        break;
                    }
                    if (isFolder || where.Only.Count > 0 && !where.Only.Any(o => FileSystemName.MatchesSimpleExpression(o, Path.GetFileName(path)))) continue;
                    var name = Path.GetRelativePath(dir, path).Replace('\\', '/');
                    var file = where.In.Combine(name);
                    if (ours(file.Key) || where.In.Root == "game" && steams(file.Rel) || !seen.Add(file.Key)) continue;
                    found.Add((where.In, name));
                    loaded |= on;
                }
            }
            catch (Exception e) when (e is GdimmException or IOException or UnauthorizedAccessException) { }      // a folder that isn't here, or can't be read: there is nothing to say about it
        }
        return found.Count == 0 ? null : new LooseFiles([.. found.OrderBy(f => f.Folder.Key, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)], more, loaded);
    }
}
