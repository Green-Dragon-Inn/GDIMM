using Gdimm.Plugins;

namespace ExamplePlugin;

/// <summary>The class that plugin.json names under "type". It needs a public constructor that takes nothing.</summary>
public sealed class Plugin : IPlugin
{
    public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new ToolsPage(host)];
}

/// <summary>
/// One page with what most plugins need: what the manager knows about the game, a button that starts it, something the
/// player types that is kept, and work that takes a while.
/// </summary>
sealed class ToolsPage : IPluginPage
{
    readonly IPluginHost _host;

    // The state of the page is kept here. Build() describes it, and never changes it. It is asked again after every handler
    int _room = 1;
    string _notes = "";
    string? _count;
    bool _counting;

    public ToolsPage(IPluginHost host)
    {
        _host = host;
        // DataDir is this plugin's own folder. It stays when the plugin is updated or removed
        if (File.Exists(NotesFile)) _notes = File.ReadAllText(NotesFile);
    }

    string NotesFile => Path.Combine(_host.DataDir, "notes.txt");

    public string Title => "Example tools";

    public View Build()
    {
        // asked every time, and not kept: the player can choose another folder while the page is open
        var waiting = _host.HasUnappliedChanges;
        var inGame = _host.Mods.Where(m => m.InGame).Select(m => $"{m.Name} {m.VersionInGame}").ToList();

        return new View()
            .Add(new Section("Play", "Starts the pretend game, which only writes down how it was started.").Add(
                new Text(inGame.Count == 0 ? "No mods are in the game." : "In the game: " + string.Join(", ", inGame)),
                new Text(waiting ? "Apply your mods first." : "The game is what your list of mods says.", waiting ? Tone.Warn : Tone.Caption),
                new NumberInput("room", "Room", _room, 1, 99, room => _room = room),
                new Row(
                    new Button("Start", Start) { Accent = true, Enabled = !waiting },
                    // a plugin can't apply anything itself: it leads the player to where that is done
                    new Button("To the mods", _host.ShowMods),
                    new Button("Open the game's folder", () => _host.OpenFolder(_host.Game.GameDir)))))
            .Add(new Section("Notes", "Kept in the plugin's own folder.").Add(
                new TextInput("notes", _notes, text => _notes = text) { Lines = 4, Placeholder = "What to remember for next time" },
                new Button("Save", SaveNotes)))
            .Add(new Section("Files").Add(
                new Text(_count ?? "Not counted yet.", Tone.Caption),
                new Button(_counting ? "Counting…" : "Count the game's files", CountFiles)));
    }

    void Start()
    {
        // For a real game this is its .exe, on Linux too: the manager runs it in Wine or Proton there. The pretend game
        // has a script for each system instead, so that it runs anywhere.
        var program = OperatingSystem.IsWindows() ? "ExampleGame.bat" : "ExampleGame.sh";
        // what Start throws is a sentence for the player, and so is what any handler throws: the manager shows it
        _host.Start(program, ["-room", _room.ToString()], new Dictionary<string, string> { ["EXAMPLE_ROOM"] = _room.ToString() });
        _host.Say($"Started with room {_room}.");
    }

    void SaveNotes()
    {
        File.WriteAllText(NotesFile, _notes);
        _host.Say("Saved.");
    }

    // Anything slow goes off the window's thread, or the window stands still until it is done
    async Task CountFiles()
    {
        var folder = _host.Game.GameDir;      // the host is asked here, on the window's thread, and not in the task
        _counting = true;
        _host.Refresh();      // the page is asked again when this is done. Before that, only when it says so
        try
        {
            // .gdimm is the manager's own folder in the game's: not one of the game's files
            var found = await Task.Run(() => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Count(file => !Path.GetRelativePath(folder, file).StartsWith(".gdimm")));
            _count = $"{found} files.";
        }
        finally
        {
            _counting = false;
        }
    }
}
