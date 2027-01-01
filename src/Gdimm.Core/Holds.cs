using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>
/// A mod that is switched on and kept out of the game, all of it: the game was updated, and the update brought a new version
/// of a file that the mod replaces or removes. It stays out until the player says "apply anyway", or another build of the mod is used.
/// </summary>
/// <param name="ContentId">The build of the mod that is held. Another one isn't.</param>
/// <param name="From">The game's build before the update, <paramref name="To"/> the one after it.</param>
/// <param name="Count">How many of its files the update changed; Files has the first few.</param>
public sealed record HeldMod(string Id, string Name, string ContentId, string From, string To, int Count, IReadOnlyList<string> Files)
{
    /// <summary>For a mod that is only held because it needs one that is: that one's name.</summary>
    public string? Needs { get; init; }
    public IReadOnlyList<string> TestedBuilds { get; init; } = [];

    public string Message => Needs is not null ? $"{Name} is held: it needs {Needs}, which is held."
        : $"{Name} is held. The game was updated (build {From} to {To}), and since then {(Count == 1 ? "a file" : $"{Count} files")} that this mod replaces or removes {(Count == 1 ? "is" : "are")} no longer what was there " +
          $"({string.Join(", ", Files.Select(f => f.Replace("{game}/", "", StringComparison.Ordinal)))}{(Count > Files.Count ? ", …" : "")}). It was made for the game as it was before, so all of it is kept out of the game until you apply it anyway or add a newer version of it." +
          (TestedBuilds.Count > 0 ? $" It was tested with build {string.Join(", ", TestedBuilds)}." : "");

    internal JsonObject ToJson() => new()
    {
        ["mod_build"] = ContentId, ["from"] = From, ["to"] = To, ["count"] = Count, ["files"] = new JsonArray([.. Files.Select(f => (JsonNode)f)]),
    };

    internal static HeldMod FromJson(EnabledMod mod, JsonObject o)
    {
        // config.json can be edited by hand: what is missing or of another kind reads as nothing
        static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : "?";
        var files = (o["files"] as JsonArray ?? []).Select(Text).Where(f => f != "?").ToList();
        return new(mod.Id, mod.Manifest.Name, Text(o["mod_build"]), Text(o["from"]), Text(o["to"]), o["count"] is JsonValue c && c.TryGetValue<int>(out var count) ? count : files.Count, files)
            { TestedBuilds = mod.Manifest.Game.TestedBuilds };
    }
}

static class Holds
{
    const int Named = 3;      // files that a message names
    static readonly TimeSpan AfterUpdate = TimeSpan.FromMinutes(2);      // Steam writes down when it finished a little after the last file

    /// <summary>
    /// The mods that are held, worked out before anything is planned: the plan is then made without them. Changes nothing.
    /// </summary>
    /// <param name="known">The game's build when its files were last seen to be as the manager left them; null when nobody knows.</param>
    /// <param name="kept">What config.json has: the mods an earlier Apply took out for this.</param>
    /// <param name="anyway">The mods the player wants all the same, each with the build of the game that was said for.</param>
    /// <param name="leftAlone">The game was updated, and none of the files that could be a reason for a hold was touched by it.</param>
    public static IReadOnlyList<HeldMod> Find(GameContext ctx, GameState state, string? known, IReadOnlyList<EnabledMod> enabled, HashCache hashes,
        JsonObject? kept, JsonObject? anyway, out bool leftAlone)
    {
        leftAlone = false;
        var updated = Updated(ctx, known) && !state.Busy;
        var changed = updated ? Changed(ctx, state, hashes, out leftAlone) : [];
        var held = new List<HeldMod>();
        foreach (var mod in enabled)
        {
            if (kept?[mod.Id] is JsonObject before && before["mod_build"]?.GetValue<string>() == mod.Package.ContentId) held.Add(HeldMod.FromJson(mod, before));
            else if (changed.Count > 0 && anyway?[mod.Id]?.GetValue<string>() != ctx.BuildId &&
                     // only what was in the game was made for the game as it was: a mod, or another build of one, that was chosen since is the player's choice for this game
                     state.Applied.Any(a => a.Id == mod.Id && a.ContentId == mod.Package.ContentId) &&
                     Hit(mod, ctx, changed) is { Count: > 0 } files)
                held.Add(new HeldMod(mod.Id, mod.Manifest.Name, mod.Package.ContentId, known!, ctx.BuildId!, files.Count, [.. files.Take(Named)]) { TestedBuilds = mod.Manifest.Game.TestedBuilds });
        }
        // what needs a held mod can't be in without it
        for (var found = held.Count > 0; found;)
        {
            found = false;
            foreach (var mod in enabled.Where(m => held.All(h => h.Id != m.Id)))
            {
                if (held.FirstOrDefault(h => mod.Manifest.Requires.Any(r => r.Id == h.Id)) is not { } needed) continue;
                held.Add(new HeldMod(mod.Id, mod.Manifest.Name, mod.Package.ContentId, needed.From, needed.To, 0, []) { Needs = needed.Name });
                found = true;
            }
        }
        return held;
    }

    /// <summary>Another build number says that an update happened. The same one says nothing: a game can patch itself under it.</summary>
    /// <param name="known">as for Find</param>
    public static bool Updated(GameContext ctx, string? known) => !string.IsNullOrEmpty(ctx.BuildId) && !string.IsNullOrEmpty(known) && ctx.BuildId != known;

    /// <summary>
    /// Whether the update can have done what was done to a file. Not when Steam doesn't say when it was finished: then nothing
    /// speaks for it. And not when the file was written well after that: the game or the player did that.
    /// </summary>
    public static bool ByUpdate(GameContext ctx, string path) => ctx.UpdatedAt is { } done && (!File.Exists(path) || File.GetLastWriteTimeUtc(path) <= done + AfterUpdate);

    /// <summary>
    /// The files on record that the game has a file of its own for, and that are now neither what the manager put there nor that file: by key, with
    /// what is there now. Also those that a mod added and that the update brought a file of the same name for.
    /// </summary>
    static Dictionary<string, (string Shown, string Sha)> Changed(GameContext ctx, GameState state, HashCache hashes, out bool leftAlone)
    {
        var changed = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        // Steam's own list of the game's files, looked at only when it decides something; null when it can't be read
        SteamFiles? steams = null;
        var looked = false;
        bool IsSteams(FileEntry file)
        {
            if (!looked && ctx.Game.SteamAppId is { } appId)
            {
                looked = true;
                try { steams = SteamFiles.Of(appId, ctx.GameDir); }
                catch (Exception e) when (e is GdimmException or IOException or UnauthorizedAccessException) { }
            }
            return file.Root == "game" && steams?.Files.ContainsKey(file.Rel) == true;
        }
        // files the player may edit, and those that are sorted key by key and line by line, are written all the time
        var files = state.Files.Values.Where(f => f is { Config: false, IniKeys: null }).ToList();
        leftAlone = files.Count > 0;
        foreach (var file in files)
        {
            try
            {
                var path = ctx.Resolve(new TargetPath(file.Root, file.Rel));
                var now = hashes.Of(path)?.Sha ?? "";
                if (now == file.DeployedSha) continue;
                if (file.Original is null)
                {
                    // a file the mod added. Such files change for many reasons (a mod's plugin that updates itself), so it takes more to blame the
                    // update: that Steam has a file of this name now. Then it is the game's from here on
                    if (now.Length == 0 || !ByUpdate(ctx, path)) continue;
                    leftAlone = false;
                    if (IsSteams(file)) changed[file.Key] = (file.Shown, now);
                    continue;
                }
                leftAlone = false;
                if (now == file.Original.Sha256) continue;
                if (!ByUpdate(ctx, path)) continue;
                changed[file.Key] = (file.Shown, now);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
            {
                leftAlone = false;      // not known. The plan says what is wrong with it
            }
        }
        return changed;
    }

    /// <summary>Which of the changed files a mod would put its own over, or take away. None when it says itself which versions it is for ("expect") and this isn't one: then it is refused.</summary>
    static List<string> Hit(EnabledMod mod, GameContext ctx, Dictionary<string, (string Shown, string Sha)> changed)
    {
        var hit = new List<string>();
        foreach (var op in mod.Manifest.Install.Where(op => Planner.Holds(op.When, ctx, mod)))
        {
            IEnumerable<(string Key, string Sha)> places = op switch
            {
                CopyOp { Mode: not CopyMode.Config } copy => mod.Package.Expand(copy.From).Select(f => ((f.Relative.Length == 0 ? copy.To : copy.To.Combine(f.Relative)).Key, f.File.Sha256)),
                RemoveOp remove => [(remove.File.Key, "")],
                _ => [],
            };
            var expect = op switch { CopyOp copy => copy.Expect, RemoveOp remove => remove.Expect, _ => [] };
            foreach (var (key, sha) in places)
            {
                if (!changed.TryGetValue(key, out var file)) continue;
                if (expect.Count == 0)
                {
                    if (file.Sha != sha && !hit.Contains(file.Shown)) hit.Add(file.Shown);      // the update may have brought what the mod does
                }
                else if (!expect.Contains(file.Sha.Length == 0 ? "absent" : file.Sha) && (op is RemoveOp || file.Sha != sha)) return [];
            }
        }
        return hit;
    }
}
