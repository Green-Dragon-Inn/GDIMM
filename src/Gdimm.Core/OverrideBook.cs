using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>
/// Which games want which DLL override in one Wine prefix, kept in the prefix itself: a game and its expansion often
/// share one, and an override one of them lets go of can still be needed by the other. What was set before any game
/// wanted it is kept here too, for when the last one lets go.
/// </summary>
sealed class OverrideBook
{
    public sealed record Holder(string Name, string Dir);
    public sealed record Entry(string Value, string? Previous, IReadOnlyList<Holder> Games);

    public Dictionary<string, Entry> Dlls { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FileIn(string prefix) => Path.Combine(prefix, ".gdimm-overrides.json");

    /// <summary>Empty when there is no such file (an older GDIMM set the overrides) or it can't be read: each game's own record then counts.</summary>
    public static OverrideBook Load(string prefix)
    {
        var book = new OverrideBook();
        if (!File.Exists(FileIn(prefix))) return book;
        try
        {
            foreach (var (dll, node) in JsonNode.Parse(File.ReadAllText(FileIn(prefix)))!["dlls"]!.AsObject())
                book.Dlls[dll] = new Entry(node!["value"]!.GetValue<string>(), node["previous"]?.GetValue<string>(),
                    [.. node["games"]!.AsArray().Select(g => new Holder(g!["name"]!.GetValue<string>(), g["dir"]!.GetValue<string>()))]);
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            book.Dlls.Clear();
        }
        return book;
    }

    void Save(string prefix)
    {
        if (Dlls.Count == 0)
        {
            File.Delete(FileIn(prefix));
            return;
        }
        var dlls = new JsonObject(Dlls.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Select(d => new KeyValuePair<string, JsonNode?>(d.Key, new JsonObject
        {
            ["value"] = d.Value.Value, ["previous"] = d.Value.Previous,
            ["games"] = new JsonArray([.. d.Value.Games.Select(g => (JsonNode)new JsonObject { ["name"] = g.Name, ["dir"] = g.Dir })]),
        })));
        AtomicFile.WriteAllText(FileIn(prefix), new JsonObject { ["format"] = 1, ["dlls"] = dlls }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool Lists(string dll, GameContext ctx) => Dlls.TryGetValue(dll, out var entry) && entry.Games.Any(g => Folders.Same(g.Dir, ctx.GameDir));

    /// <summary>The other games that need it. One whose folder is gone, or has no mods in it any more (no .gdimm), needs nothing.</summary>
    public IReadOnlyList<Holder> Others(string dll, GameContext ctx) =>
        Dlls.TryGetValue(dll, out var entry) ? [.. entry.Games.Where(g => !Folders.Same(g.Dir, ctx.GameDir) && Directory.Exists(Path.Combine(g.Dir, ".gdimm")))] : [];

    /// <summary>Writes down that this game wants exactly these overrides from now on.</summary>
    public void Settle(string prefix, GameContext ctx, IReadOnlyDictionary<string, OverrideEntry> wanted, IReadOnlyDictionary<string, OverrideEntry> before)
    {
        var changed = false;
        foreach (var dll in Dlls.Keys.Where(d => !wanted.ContainsKey(d) && (before.ContainsKey(d) || Lists(d, ctx))).ToList())
        {
            var others = Others(dll, ctx);
            if (others.Count == 0) Dlls.Remove(dll);
            else Dlls[dll] = Dlls[dll] with { Games = others };
            changed = true;
        }
        foreach (var (dll, want) in wanted)
        {
            if (Lists(dll, ctx) && Dlls[dll].Value == want.Value && Dlls[dll].Previous == want.Previous) continue;
            Dlls[dll] = new Entry(want.Value, want.Previous, [.. Others(dll, ctx), new Holder(ctx.Game.Name, ctx.GameDir)]);
            changed = true;
        }
        if (changed) Save(prefix);
    }
}

static class Folders
{
    /// <summary>Whether two paths lead to one folder, also through links (Steam's ~/.steam/steam is one).</summary>
    public static bool Same(string? a, string? b) => a is null || b is null ? a == b : Real(a) == Real(b);

    /// <summary>The path without any link in it.</summary>
    public static string Real(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            var real = Path.GetPathRoot(path)!;
            foreach (var part in path[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                real = Path.Combine(real, part);
                if (new DirectoryInfo(real).ResolveLinkTarget(true) is { } target) real = Real(target.FullName);
            }
            return real;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}
