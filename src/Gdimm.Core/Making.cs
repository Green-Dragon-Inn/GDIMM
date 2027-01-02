using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gdimm.Plugins;

namespace Gdimm.Core;

/// <summary>What "pack" calls its files: "My-Mod-1.2.0.gdimod". Never with a space, because GitHub changes those in the files of a release.</summary>
public static class PackName
{
    public static string For(string name, string id, string version, string extension) => $"{Stem(name, id)}-{version}{extension}";

    /// <summary>The name as a part of a file's name: letters, digits, dots, _ and single hyphens. The id, when nothing of the name is left.</summary>
    public static string Stem(string name, string id)
    {
        var plain = Regex.Replace(Regex.Replace(name, "['’]", ""), "[^A-Za-z0-9._]+", "-");
        plain = Regex.Replace(plain, "[._-]*-[._-]*", "-").Trim('.', '-', '_');
        return plain.Length > 0 ? plain : id;
    }
}

/// <summary>
/// The record of what each released version number contained, for "pack --release". It lies in the folder that is packed, to be
/// committed with it. A plugin is packed from a folder of built files, which is deleted for every build: its record lies beside that
/// folder, under the plugin's id. One that is found in such a folder all the same is from before 0.9.0 and counts.
/// </summary>
public sealed class ReleaseRecord
{
    const string Name = ".gdimm-releases.json";

    public string File { get; }
    public JsonObject Versions { get; }

    public ReleaseRecord(string dir, string? pluginId = null)
    {
        var inside = Path.Combine(dir, Name);
        File = pluginId is not null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir)) is { } above && OnlyBuilt(dir)
            ? Path.Combine(above, $".gdimm-releases.{pluginId}.json") : inside;
        Versions = Read(inside);
        if (File != inside)
            foreach (var (version, what) in Read(File)) Versions[version] = what?.DeepClone();
    }

    static JsonObject Read(string file)
    {
        if (!System.IO.File.Exists(file)) return [];
        try { return JsonNode.Parse(System.IO.File.ReadAllText(file)) as JsonObject ?? []; }
        catch (JsonException e) { throw new GdimmException($"{file}, the record of your releases, can't be read: {e.Message}"); }
    }

    static readonly string[] Source = [".cs", ".fs", ".vb", ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx"];

    /// <summary>No source in it, and it isn't a repository of its own.</summary>
    static bool OnlyBuilt(string dir) => !Path.Exists(Path.Combine(dir, ".git"))
        && !Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(f => Source.Contains(Path.GetExtension(f).ToLowerInvariant()));

    public void Add(ModVersion version, string contentId, string? commit)
    {
        Versions[version.ToString()] = new JsonObject { ["content_id"] = contentId, ["commit"] = commit, ["date"] = DateTime.Now.ToString("yyyy-MM-dd") };
        try { System.IO.File.WriteAllText(File, Versions.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GdimmException($"It was packed, but {File} couldn't be written ({e.Message}), so nothing records this release. Put that right and pack it again.");
        }
    }
}

/// <summary>What "gdimm-cli try" says about mods that change nothing, and what it does with a plugin.</summary>
public static class Trial
{
    /// <summary>For each mod that changes nothing in the game as it is set: that it is so, and what it depends on.</summary>
    public static IEnumerable<string> NothingChanged(Plan plan, IReadOnlyList<EnabledMod> mods)
    {
        var idle = mods.Where(m => !m.Manifest.Install.Any(op => Planner.Holds(op.When, plan.Context, m))).ToList();
        foreach (var mod in idle)
        {
            var here = mod.Manifest.Install.Where(op => op.When?.Platforms is not { Count: > 0 } platforms || platforms.Contains(plan.Context.Platform)).ToList();
            var ids = here.SelectMany(op => op.When?.Settings?.Keys ?? []).Distinct().ToList();
            yield return mod.Manifest.Install.Count == 0 ? $"{mod.Manifest.Name} has no steps of its own{(mod.Manifest.Requires.Count == 0 ? ": it changes nothing in the game." : $": it only switches on {PlanReport.Names([.. mod.Manifest.Requires.Select(r => r.Id)])}.")}"
                : ids.Count == 0 ? $"{mod.Manifest.Name}: none of its steps is for this system, so it changes nothing in the game here."
                : $"{mod.Manifest.Name}: with the settings as they are, this changes nothing in the game. Its steps depend on {string.Join(", ", ids.Select(id => $"{id} (now {mod.Settings[id]})"))}: try another value with --set {ids[0]}=VALUE";
        }
        if (plan.Changes.Count > 0) yield break;
        // how the game is started is nothing that is changed in it
        var others = mods.Except(idle).Where(m => !m.Manifest.Install.Any(op => op is LaunchOp && Planner.Holds(op.When, plan.Context, m))).ToList();
        if (others.Count == 0) yield break;
        var names = string.Join(", ", others.Select(m => m.Manifest.Name));
        yield return others.All(m => m.Manifest.Install.Where(op => Planner.Holds(op.When, plan.Context, m)).All(op => op is CopyOp))
            ? $"{names}: the game already has these files, exactly as they are in the mod{(others.Count == 1 ? "" : "s")}, so nothing is changed."
            : $"{names}: the game is already as the mod{(others.Count == 1 ? " makes" : "s make")} it, so nothing is changed.";
    }

    /// <summary>Sets what "--set ID=VALUE" says, by the rules of "gdimm-cli option". With several mods the id can be "MODID.ID".</summary>
    /// <returns>the mod and the setting that were meant</returns>
    public static (string ModId, string Id) Set(Manager manager, string gameKey, IReadOnlyList<Package> mods, string text)
    {
        var at = text.IndexOf('=');
        if (at < 1) throw new GdimmException($"--set {text}: write it as ID=VALUE, or MODID.ID=VALUE when several mods are tried");
        var (name, value) = (text[..at], text[(at + 1)..]);
        // a setting's id has no dot in it, and a mod's id mostly has
        var dot = name.LastIndexOf('.');
        var id = name[(dot + 1)..];
        var meant = dot > 0 ? mods.Where(m => m.Manifest.Id == name[..dot]).ToList()
            : mods.Count == 1 ? mods : mods.Where(m => m.Manifest.Settings.Any(s => s.Id == id)).ToList();
        if (meant.Count != 1)
        {
            var all = mods.SelectMany(m => m.Manifest.Settings.Select(s => m.Manifest.Id + "." + s.Id)).ToList();
            throw new GdimmException(meant.Count > 1 ? $"--set {text}: several of these mods have a setting '{id}'. Say which: {string.Join(" or ", meant.Select(m => $"{m.Manifest.Id}.{id}"))}"
                : dot > 0 ? $"--set {text}: there is no mod '{name[..dot]}' among these. {(mods.Count == 0 ? "None was given." : "They are: " + string.Join(", ", mods.Select(m => m.Manifest.Id)) + ".")}"
                : $"--set {text}: none of these mods has a setting '{id}'.{(all.Count == 0 ? "" : " They have: " + string.Join(", ", all) + ".")}");
        }
        var def = meant[0].Manifest.Settings.FirstOrDefault(s => s.Id == id);
        manager.SetSetting(gameKey, meant[0].Manifest.Id, id, value == "default" ? null : def?.Typed(value) ?? value);
        return (meant[0].Manifest.Id, id);
    }

    /// <summary>
    /// Asks a plugin for its pages and for what is on them, as the window does when its game is opened, with no window there. Nothing on the pages is
    /// pressed. Problem is what it threw, with where.
    /// </summary>
    public static (IReadOnlyList<string> Pages, string? Problem) Pages(Manager manager, PluginInfo info, GameContext ctx, Action<string> says)
    {
        var titles = new List<string>();
        var (doing, parts) = ("being started", new List<object?>());
        try
        {
            var plugin = PluginCode.Load(info);
            parts.Add(plugin);
            doing = "making its pages (CreatePages)";
            var data = Path.Combine(manager.Home, "plugin-data", info.Id);
            Directory.CreateDirectory(data);
            var pages = plugin.CreatePages(new Host(manager, info, ctx, data, says)) ?? throw new InvalidOperationException("it returned null; a plugin without pages returns an empty list");
            parts.InsertRange(0, pages);
            foreach (var page in pages)
            {
                doing = "saying what its page is called (Title)";
                titles.Add(page.Title);
                doing = $"describing its page '{page.Title}' (Build)";
                if (page.Build() is null) throw new InvalidOperationException("it returned null");
            }
            doing = "being stopped (Dispose)";
            foreach (var part in parts.OfType<IDisposable>()) part.Dispose();
            return (titles, null);
        }
        catch (Exception e)
        {
            if (e is not GdimmException) ErrorLog.Plugin(info, doing, e);
            return (titles, $"the plugin {info.Name} failed while {doing}: {e.Message}");
        }
    }

    /// <summary>The host without a window: it answers about the pretend game, and what needs a player gets the answer of one who isn't there.</summary>
    sealed class Host(Manager manager, PluginInfo info, GameContext ctx, string dataDir, Action<string> says) : IPluginHost
    {
        readonly PluginView _view = new(manager, ctx);
        readonly Thread _own = Thread.CurrentThread;

        public GameFacts Game { get; } = new(ctx.Game.Name, ctx.GameDir, ctx.Platform, ctx.PrefixDir, ctx.BuildId);
        public string DataDir => dataDir;
        public string PluginVersion => info.Version.ToString();
        public string ManagerVersion => ManagerInfo.Version;
        public void Say(string text, bool problem = false) => says(text);
        public void Refresh() { }
        // there is no window whose thread a background task could come back to
        public void Post(Action action) { if (Thread.CurrentThread == _own) action(); }
        public Task SetClipboard(string text) => Task.CompletedTask;
        public Task<string?> GetClipboard() => Task.FromResult<string?>(null);
        public Task<string?> PickFolder(string title) => Task.FromResult<string?>(null);
        public Task<bool> Confirm(string title, string text, string yes = "OK") => Task.FromResult(false);
        public void ShowDialog(string title, Func<View> build) => build();
        public void CloseDialog() { }
        public System.Diagnostics.Process Start(string program, IEnumerable<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null) =>
            throw new InvalidOperationException("\"gdimm-cli try\" starts no programs.");
        public IReadOnlyList<GameMod> Mods => _view.Mods;
        public bool HasUnappliedChanges => _view.HasUnappliedChanges;
        public string Fingerprint => _view.Fingerprint;
        public string MultiplayerFingerprint => _view.MultiplayerFingerprint;
        public string PathOf(string gameFile) => _view.PathOf(gameFile);
        public string? FolderOf(string name) => _view.FolderOf(name);
        public bool? HasModsIn(string gameFolder) => GameState.HasFilesIn(gameFolder);
        public int? SteamAppId => ctx.Game.SteamAppId;
        public void Log(string text) => ErrorLog.FromPlugin(info, text);
        public void OpenFolder(string path) => _view.FolderToOpen(path);
        public void ShowMods() { }
    }
}
