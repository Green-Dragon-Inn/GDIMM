using Gdimm.Plugins;

namespace Gdimm.Core;

/// <summary>
/// What a plugin is told about its game: the answers behind IPluginHost, so that no plugin has to read the manager's own
/// files to find out whether mods are in the game. Nothing is kept: each answer is about the game as it is now.
/// </summary>
public sealed class PluginView(Manager manager, GameContext ctx)
{
    readonly GameInfo _game = new(ctx.Game, ctx, "", 0);

    public IReadOnlyList<GameMod> Mods
    {
        get
        {
            var listed = manager.Mods(_game);
            var files = FilesByMod();
            return
            [
                .. listed.Select(m => new GameMod(m.Id, m.Manifest.Name, m.Manifest.Version.ToString(), m.Enabled, m.Applied?.Version) { HeldBecause = m.Held?.Message, Files = m.Applied is null ? [] : [.. files[m.Id]] }),
                .. manager.Applied(_game).Where(a => listed.All(m => m.Id != a.Id)).Select(a => new GameMod(a.Id, a.Name, a.Version, false, a.Version) { Files = [.. files[a.Id]] }),
            ];
        }
    }

    /// <summary>What the game's records say each mod has put or changed. A file that a mod took away isn't one it has there.</summary>
    ILookup<string, string> FilesByMod()
    {
        IEnumerable<FileEntry> entries = [];
        try { entries = manager.State(ctx).Files.Values; }
        catch (GdimmException) { }      // the records can't be read: then no mod counts as being in the game either
        return entries.Where(f => f.DeployedSha.Length > 0).OrderBy(f => f.Shown, StringComparer.Ordinal).SelectMany(f => f.Owners.Distinct().Select(id => (id, f.Shown))).ToLookup(f => f.id, f => f.Shown);
    }

    /// <summary>A folder that a plugin wants shown. Anything that isn't one is refused: what would be opened then is a program that runs.</summary>
    public string FolderToOpen(string path)
    {
        var folder = Path.IsPathFullyQualified(path) ? path : PathOf(path);
        if (!Directory.Exists(folder)) throw new InvalidOperationException(File.Exists(folder) ? $"{folder} is not a folder." : $"There is no folder {folder}.");
        // with the \ at its end Windows can't take "Game" for the "Game.exe" beside it
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
    }

    public bool HasUnappliedChanges
    {
        get
        {
            if (manager.Applying) return true;
            try
            {
                return manager.Plan(_game) is not { CanApply: true, NothingToDo: true };
            }
            catch (GdimmException)
            {
                return true;      // the records can't be read: nobody can say that all is in order
            }
        }
    }

    public string Fingerprint => Core.Fingerprint.OfAll(manager.Applied(_game));
    public string MultiplayerFingerprint => Core.Fingerprint.Of(manager.Applied(_game));

    public string PathOf(string gameFile)
    {
        try
        {
            return PathRules.Normalize(gameFile, gameFile) is { Length: > 0 } rel ? ctx.Resolve(new TargetPath("game", rel)) : ctx.GameDir;
        }
        catch (GdimmException e)
        {
            throw new InvalidOperationException(e.Message);      // as with Start: a sentence, in an exception the plugin knows
        }
    }

    public string? FolderOf(string name) => name is "documents" or "appdata" or "localappdata" or "locallow"
        ? ctx.RootDir(name, out _)
        : throw new ArgumentException($"There is no folder '{name}': it is documents, appdata, localappdata or locallow.");
}
