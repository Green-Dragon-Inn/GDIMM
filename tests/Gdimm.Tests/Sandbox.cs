using System.Text;
using Gdimm.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Gdimm.Tests;

/// <summary>A pretend game in a temporary folder, a manager with its own empty list of mods, and a way to make mods.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "gdimm-test-" + Guid.NewGuid().ToString("N"));
    public string GameDir => Path.Combine(Root, "game");
    public string Prefix => Path.Combine(Root, "pfx");
    public string UserReg => Path.Combine(Prefix, "user.reg");
    public Manager Manager { get; private set; }
    public const string GameJson = """{ "id": "testgame", "name": "Test Game", "probe": "game.exe" }""";
    public const string Key = "game:testgame";
    int _counter;

    public Sandbox()
    {
        Directory.CreateDirectory(GameDir);
        Directory.CreateDirectory(Path.Combine(Prefix, "drive_c", "users", "steamuser", "Documents"));
        File.WriteAllText(UserReg, "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\DllOverrides] 1\n#time=1\n\"atl100\"=\"native,builtin\"\n\n[Software\\\\Other] 1\n\"x\"=\"y\"\n");
        Write("game.exe", "the game");
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Path.Combine(Root, "no-steam"));
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", Prefix);
        Moved.Profile = () => Root;        // the player's own folders are in here, and not in the real home
        GameHints.EvenPretend = true;      // the Steam of the tests is always a pretend one
        Manager = new Manager(Path.Combine(Root, "home"));
    }

    public void Dispose()
    {
        GameHints.EvenPretend = false;
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", null);
        Directory.Delete(Root, recursive: true);
    }

    /// <summary>A second copy of the manager, as after closing and starting it again.</summary>
    public void Restart() => Manager = new Manager(Path.Combine(Root, "home"));

    /// <summary>For a plugin whose folder a test wrote by hand: it counts as one that the player added.</summary>
    public void RecordPlugins()
    {
        Manager.Refresh();
        Manager.RecordPluginsThere();
    }

    /// <summary>The record as a test has written or changed it counts as this manager's own.</summary>
    public void MarkRecord() => Manager.MarkRecord(Game.Context!);

    public string PathOf(string rel) => Path.Combine(GameDir, rel.Replace('/', Path.DirectorySeparatorChar));
    public void Write(string rel, string text) => WriteBytes(rel, Encoding.UTF8.GetBytes(text));
    public void WriteBytes(string rel, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(rel))!);
        File.WriteAllBytes(PathOf(rel), data);
    }
    public string Read(string rel) => File.ReadAllText(PathOf(rel));
    public bool Exists(string rel) => File.Exists(PathOf(rel));

    /// <summary>Every file below the game folder with its contents, without the manager's own folder.</summary>
    public Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFiles(GameDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(GameDir, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".gdimm/"))
            .ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(PathOf(f))));

    /// <summary>Writes a mod folder (mod.json + files) and returns its path.</summary>
    public string ModFolder(string id, string version, string install, Dictionary<string, byte[]>? files = null, string extra = "")
    {
        var dir = Path.Combine(Root, "src", id + "-" + _counter++);
        Directory.CreateDirectory(dir);
        // pack asks a mod to say which manager it needs when it uses something newer; the tests' mods are for this one
        if (!extra.Contains("min_manager")) extra += (extra.Length > 0 ? ", " : "") + $"\"min_manager\": \"{ManagerInfo.Version}\"";
        File.WriteAllText(Path.Combine(dir, "mod.json"), $$"""
            { "format": "gdimm-1", "id": "{{id}}", "name": "{{id}}", "version": "{{version}}",
              "game": {{GameJson}}, {{extra}}{{(extra.Length > 0 ? "," : "")}}
              "install": {{install}} }
            """);
        foreach (var (path, data) in files ?? [])
        {
            var full = Path.Combine(dir, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }
        return dir;
    }

    public static Dictionary<string, byte[]> Files(params (string Path, string Text)[] files) => files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Text));

    /// <summary>Builds a mod and adds it to the list.</summary>
    public Package AddMod(string id, string version, string install, Dictionary<string, byte[]>? files = null, string extra = "")
    {
        var dir = ModFolder(id, version, install, files, extra);
        var file = Path.Combine(Root, "out", $"{id}-{version}-{_counter++}.gdimod");
        Package.Pack(dir, file);
        Manager.Add(file);
        return Manager.ModsFor(Key).First(p => p.Manifest.Id == id);
    }

    public GameInfo Game
    {
        get
        {
            if (Manager.ChosenDir(Key) is null && Manager.Library().Count > 0) Manager.SetChosenDir(Manager.Library()[0].Manifest.Game, GameDir);
            return Manager.Game(Key);
        }
    }

    /// <summary>Exactly these mods on, then Apply. Returns the plan that was applied.</summary>
    public Plan Apply(params string[] ids)
    {
        Manager.SetEnabledIds(Key, ids);
        var plan = Manager.Plan(Game);
        Assert.True(plan.CanApply, string.Join(" | ", plan.Blocking.Select(p => p.Message)));
        Manager.Apply(plan);
        var after = Manager.Plan(Game);
        Assert.True(after.NothingToDo, "after Apply there is still something to do: " + string.Join(", ", after.Changes));
        return plan;
    }

    public Plan PlanFor(params string[] ids)
    {
        Manager.SetEnabledIds(Key, ids);
        return Manager.Plan(Game);
    }

    public GameState State => Manager.State(Game.Context!);
}
