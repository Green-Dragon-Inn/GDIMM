namespace Gdimm.Plugins;

/// <summary>
/// A plugin adds pages of tools to one game in the manager. The class named in plugin.json implements this
/// and has a constructor without parameters.
/// </summary>
public interface IPlugin
{
    /// <summary>Called once, the first time the player opens the plugin's game (which has been found on this PC).</summary>
    IReadOnlyList<IPluginPage> CreatePages(IPluginHost host);
}

/// <summary>
/// A plugin can also make files for the manager. Some games keep a second file next to one of their own that has to
/// match it: a checksum, a signature. When mods change the first file, the second has to be made again, and how is that
/// game's own business. A mod asks for it with a "derive" step that names the plugin and one of <see cref="Makes"/>:
/// <c>{ "op": "derive", "file": "{game}/data/a.pak.sig", "from": "{game}/data/a.pak", "with": "mygame.support/sig" }</c>.
/// The plugin's class implements this next to <see cref="IPlugin"/>.
///
/// Make is called whenever the manager works out what Apply would do, also from the command line where there is no
/// window. It must only compute: the same input always gives the same output, nothing is read or written or shown.
/// </summary>
public interface IFileMaker
{
    /// <summary>The names of what the plugin can make, as a "derive" step says them after the plugin's id.</summary>
    IReadOnlyList<string> Makes { get; }

    /// <param name="name">One of <see cref="Makes"/>.</param>
    /// <param name="original">The file as the game itself has it, or null when the game has none.</param>
    /// <param name="source">The file it is made from, with every mod's changes in it.</param>
    byte[] Make(string name, byte[]? original, byte[] source);
}

/// <summary>
/// One page. The plugin describes what is on it (sections of texts, inputs, buttons, tables) and the manager draws it,
/// so every plugin looks like the rest of the manager and none of them has to know how the window is made.
/// </summary>
public interface IPluginPage
{
    /// <summary>Its name in the list on the left, under the game.</summary>
    string Title { get; }

    /// <summary>
    /// What the page shows right now. Called when the page is opened and after every <see cref="IPluginHost.Refresh"/>:
    /// keep the state in the plugin and describe it here, rather than changing a page that was built before.
    /// </summary>
    View Build();
}

/// <summary>What the manager knows about the plugin's game on this PC.</summary>
public sealed record GameFacts(string Name, string GameDir, string Platform, string? PrefixDir, string? BuildId);

/// <summary>What the manager does for a plugin. All of it is called from the window's own thread, as the callbacks are.</summary>
public interface IPluginHost
{
    GameFacts Game { get; }
    /// <summary>A folder of the plugin's own, for its settings. It exists.</summary>
    string DataDir { get; }
    string PluginVersion { get; }
    string ManagerVersion { get; }

    /// <summary>Shows a line to the player: what just happened, or what went wrong.</summary>
    void Say(string text, bool problem = false);
    /// <summary>Draws the page again from <see cref="IPluginPage.Build"/>. The input the player is typing in keeps its cursor.</summary>
    void Refresh();
    /// <summary>Runs something on the window's thread, from a background task or a timer.</summary>
    void Post(Action action);

    Task SetClipboard(string text);
    Task<string?> GetClipboard();
    Task<string?> PickFolder(string title);
    Task<bool> Confirm(string title, string text, string yes = "OK");

    /// <summary>Opens a small window over the manager with its own content; Refresh draws it again too.</summary>
    void ShowDialog(string title, Func<View> build);
    void CloseDialog();
}

public sealed class View
{
    public List<Section> Sections { get; } = [];
    public View Add(Section section)
    {
        Sections.Add(section);
        return this;
    }
}

/// <summary>A titled block of the page.</summary>
public sealed class Section(string title, string? caption = null)
{
    public string Title { get; } = title;
    public string? Caption { get; } = caption;
    public List<Item> Items { get; } = [];
    public Section Add(params Item[] items)
    {
        Items.AddRange(items);
        return this;
    }
}

public abstract class Item;

public enum Tone { Normal, Caption, Good, Warn, Problem }

public sealed class Text(string value, Tone tone = Tone.Normal) : Item
{
    public string Value { get; } = value;
    public Tone Tone { get; } = tone;
    public bool Mono { get; init; }
    public bool Bold { get; init; }
}

/// <summary>An input for text. Give it an Id that stays the same between builds, so the cursor survives a Refresh.</summary>
public sealed class TextInput(string id, string value, Action<string> changed) : Item
{
    public string Id { get; } = id;
    public string Value { get; } = value;
    public Action<string> Changed { get; } = changed;
    public string? Label { get; init; }
    public string? Placeholder { get; init; }
    /// <summary>More than 1 makes a box of that many lines.</summary>
    public int Lines { get; init; } = 1;
    public bool Mono { get; init; }
    public int Width { get; init; }
    public int MaxLength { get; init; }
}

public sealed class NumberInput(string id, string label, int value, int min, int max, Action<int> changed) : Item
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public int Value { get; } = value;
    public int Min { get; } = min;
    public int Max { get; } = max;
    public Action<int> Changed { get; } = changed;
}

public sealed class Toggle(string id, string label, bool value, Action<bool> changed) : Item
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public bool Value { get; } = value;
    public Action<bool> Changed { get; } = changed;
}

/// <summary>One of several: a drop-down, or with AsList a list that shows them all.</summary>
public sealed class Choice(string id, IReadOnlyList<string> options, int selected, Action<int> changed) : Item
{
    public string Id { get; } = id;
    public IReadOnlyList<string> Options { get; } = options;
    public int Selected { get; } = selected;
    public Action<int> Changed { get; } = changed;
    public string? Label { get; init; }
    public string? Placeholder { get; init; }
    public bool AsList { get; init; }
}

public sealed class Button : Item
{
    public string Label { get; }
    public Func<Task> Clicked { get; }
    /// <summary>The one button of the page that does the main thing.</summary>
    public bool Accent { get; init; }
    public bool Enabled { get; init; } = true;

    public Button(string label, Action clicked)
    {
        Label = label;
        Clicked = () =>
        {
            clicked();
            return Task.CompletedTask;
        };
    }

    /// <summary>For work that takes a while: the button is greyed until the task is done, and what it throws is shown to the player.</summary>
    public Button(string label, Func<Task> clicked)
    {
        Label = label;
        Clicked = clicked;
    }
}

/// <summary>Items next to each other; they wrap when the window is narrow.</summary>
public sealed class Row(params Item[] items) : Item
{
    public IReadOnlyList<Item> Items { get; } = items;
}

public readonly record struct Cell(string Text, Tone Tone = Tone.Normal, bool Mono = false);

public sealed class Table(params string[] headers) : Item
{
    public IReadOnlyList<string> Headers { get; } = headers;
    public List<Cell[]> Rows { get; } = [];
    public Table Add(params Cell[] cells)
    {
        Rows.Add(cells);
        return this;
    }
}
