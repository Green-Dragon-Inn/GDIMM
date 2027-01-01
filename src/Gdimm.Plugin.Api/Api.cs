namespace Gdimm.Plugins;

/// <summary>
/// A plugin adds pages of tools to one game in the manager. The class named in plugin.json implements this
/// and has a constructor without parameters.
///
/// Its life: the manager makes one of it and asks it for its pages once. Both are kept until a newer build takes the
/// plugin's place, the player reloads it or removes it: then <see cref="IDisposable.Dispose"/> is called on every page and on the
/// plugin, where they have it. It is not called when the manager is closed.
///
/// When the game isn't found any more (its folder was moved, a drive is away), the pages go out of the list, and nothing is
/// called: no Dispose, and no Build while it is away. When the game is found again the same pages are back, with the state they had.
/// Until then <see cref="IPluginHost.Game"/> says what it said last; afterwards it may be another folder. The manager doesn't
/// notice at once that a folder went away, so Build, a handler and a timer that read the game's files have to be ready for that.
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
/// A plugin can also put mods' files into the game in the game's own way. Some games keep their files inside big data
/// files with an index beside them; a mod for such a game can't be copied in, it has to be written into those. A mod
/// hands its files over with a "build" step that names the plugin and one of <see cref="Builds"/>:
/// <c>{ "op": "build", "with": "mygame.support/pack", "from": "files/chara", "as": "chara" }</c>.
/// Every file below "from" is given under the name "as/…". The files of all mods that are switched on come together
/// in one <see cref="BuildJob"/>, and from them the plugin writes as many of the game's files as it needs to.
/// The plugin's class implements this next to <see cref="IPlugin"/>.
///
/// The manager does the rest as for any other file: it keeps the originals of what is written over, takes everything
/// out again with all mods off, notices a game update, and refuses two mods that give the same name with different
/// contents. Building has to give the same files for the same job, every time.
/// </summary>
public interface IFileBuilder
{
    /// <summary>The names of what the plugin can build, as a "build" step says them after the plugin's id.</summary>
    IReadOnlyList<string> Builds { get; }

    /// <summary>
    /// Which of the game's files will be written for this job, and which are read. Called whenever the manager works
    /// out what Apply would do, so it has to be quick: look at names and sizes, read a header through
    /// <see cref="BuildJob.OpenOriginal"/> if the answer depends on it, and don't open the given files.
    /// Throw (any exception, with a sentence for the player) when it can't be done on this game as it is.
    /// </summary>
    /// <param name="name">One of <see cref="Builds"/>.</param>
    BuildPlan Plan(string name, BuildJob job);

    /// <summary>
    /// Writes the files that <see cref="Plan"/> named, all of them, through <paramref name="output"/>. Called by Apply
    /// only, and only when the job differs from the one the files in the game were built from.
    /// Read and write as streams: a game's data file doesn't fit into memory twice.
    /// </summary>
    void Build(string name, BuildJob job, IBuildOutput output);
}

/// <summary>A file that a mod gives to the plugin, under the name the mod gave it.</summary>
public sealed class GivenFile(string name, long size, string sha256, Func<Stream> open)
{
    /// <summary>"as" of the step, then the file's path below "from", with forward slashes.</summary>
    public string Name { get; } = name;
    public long Size { get; } = size;
    /// <summary>Of its contents: the same file has the same one, whichever mod it comes from.</summary>
    public string Sha256 { get; } = sha256;
    /// <summary>Its contents. Close the stream when done.</summary>
    public Stream Open() => open();
}

/// <summary>What a plugin builds from: the files of every mod that is switched on, and the game as it is without them.</summary>
public sealed class BuildJob(GameFacts game, IReadOnlyList<GivenFile> files, Func<string, Stream?> openOriginal)
{
    public GameFacts Game { get; } = game;
    /// <summary>In the order of their names. No two have the same name.</summary>
    public IReadOnlyList<GivenFile> Files { get; } = files;

    /// <summary>
    /// One of the game's own files as the game itself has it, whatever is in its place right now: the path from the
    /// game's folder, with forward slashes. null when the game has no such file. Name every file that is opened here
    /// in <see cref="BuildPlan.Reads"/>, so the manager builds again when the game changes it.
    /// </summary>
    public Stream? OpenOriginal(string gameFile) => openOriginal(gameFile);
}

/// <param name="Writes">The game's files that Build writes: paths from the game's folder. A file the game has is kept and comes back with all mods off; one it doesn't have is removed then.</param>
/// <param name="Reads">The game's files whose own contents the result depends on.</param>
public sealed record BuildPlan(IReadOnlyList<string> Writes, IReadOnlyList<string> Reads);

/// <summary>Where Build writes to.</summary>
public interface IBuildOutput
{
    /// <summary>A new, empty file for one of <see cref="BuildPlan.Writes"/>. It can be read back and written anywhere in (it can seek). The manager puts it into the game once all are written.</summary>
    Stream Create(string gameFile);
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
    /// What the page shows right now: keep the state in the plugin and describe it here, rather than changing a page that
    /// was built before. While the page shows, it is called
    /// - when the page is opened, and again each time the player comes back to it;
    /// - after a handler of one of the page's own controls (a button, an input) has returned; for a button with a Task, when
    ///   the Task is done;
    /// - after <see cref="IPluginHost.Refresh"/> and <see cref="IPluginHost.Say"/>;
    /// - after the manager has noticed that the game's folder, its prefix or its mods changed, and when the player comes back to the
    ///   manager's window from another program.
    /// Several of these at once make one call, and there can be more calls than these: it only describes, and it is quick.
    /// So a handler needs no Refresh of its own at its end. It is for what changes at another time (a timer, a step of a
    /// longer work), with one difference: after a handler alone, the box the player is typing in keeps what was typed,
    /// even if Value says something else; after a Refresh it shows Value. (Before 0.9.0 only opening the page,
    /// Refresh and Say were sure to call it: a plugin for older managers, too, calls Refresh.)
    /// </summary>
    View Build();
}

/// <summary>What the manager knows about the plugin's game on this PC.</summary>
public sealed record GameFacts(string Name, string GameDir, string Platform, string? PrefixDir, string? BuildId);

/// <summary>A mod of the plugin's game, as the manager knows it.</summary>
/// <param name="Id">The mod's id, which never changes: what to look for a certain mod by.</param>
/// <param name="Version">The version that is in use in the manager's list.</param>
/// <param name="On">It is switched on: with the next Apply it is in the game, unless it is <see cref="Held"/>.</param>
/// <param name="VersionInGame">The version that is in the game now, or null when the mod isn't in it.</param>
public sealed record GameMod(string Id, string Name, string Version, bool On, string? VersionInGame)
{
    /// <summary>Its files are in the game now, whether it is switched on or not.</summary>
    public bool InGame => VersionInGame is not null;

    // ---- since 0.8.5: a plugin that uses one of these says "min_manager": "0.8.5" in its plugin.json.
    // They are not in the list above on purpose: plugins that were built before call the constructor as it is.

    /// <summary>
    /// It is switched on and kept out of the game all the same, because a game update changed a file it replaces (or it needs
    /// a mod that is held). That lasts until the player says "apply anyway" or uses another build of it. Until the next Apply
    /// it can still be in the game: <see cref="InGame"/> says whether it is.
    /// </summary>
    public bool Held => HeldBecause is not null;
    /// <summary>For a mod that is held, what the manager tells the player about it: whole sentences, with the mod's name. Otherwise null.</summary>
    public string? HeldBecause { get; init; }

    // ---- since 0.9.0: "min_manager": "0.9.0"

    /// <summary>
    /// The files this mod has in the game now, put there or changed by it, as the manager shows them: "{game}/maps/a.map",
    /// "{documents}/My Game/a.ini", in the spelling they have on disk. Empty when it isn't in the game. What is in a folder of the game
    /// and in no mod's Files is the game's own or the player's. For a whole path, give <see cref="IPluginHost.PathOf"/> what comes after "{game}/".
    /// </summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>As before there was <see cref="Files"/>, which doesn't count here: a plugin can go on comparing what it is told now with what it was told before.</summary>
    public bool Equals(GameMod? other) => other is not null && (Id, Name, Version, On, VersionInGame, HeldBecause) == (other.Id, other.Name, other.Version, other.On, other.VersionInGame, other.HeldBecause);
    public override int GetHashCode() => HashCode.Combine(Id, Version, On, VersionInGame);
}

/// <summary>
/// What the manager does for a plugin. All of it is called from the window's own thread, as the callbacks are: while a
/// handler or Build is at work, the whole window stands still. What takes longer than a moment belongs in a Task (a button
/// takes an async handler), and <see cref="Post"/> brings what it found back to the window. A handler that holds the window
/// up for more than a second is written down in the manager's errors.log, by the plugin's name and the control's.
/// </summary>
public interface IPluginHost
{
    /// <summary>
    /// The game as it is known now; its GameDir is the game's folder itself (for a file in it there is <see cref="PathOf"/>). The player
    /// can choose another folder or prefix at any time: ask when it is needed, and don't keep the answer.
    /// </summary>
    GameFacts Game { get; }
    /// <summary>
    /// A folder of the plugin's own, for its settings. It exists. It is "plugin-data/(the plugin's id)" in the manager's folder, apart from
    /// the plugin's own files: it stays as it is when the plugin is updated, and when it is removed, too, so a plugin that is
    /// added again finds its settings. Nothing but the plugin ever clears it.
    /// </summary>
    string DataDir { get; }
    string PluginVersion { get; }
    string ManagerVersion { get; }

    /// <summary>
    /// Shows a line to the player: what just happened, or what went wrong. It is in the bar under the page, where it moves nothing, until the
    /// player closes it or goes to another page, or the next one takes its place. While another page than one of the
    /// plugin's shows, it is only in the line at the window's bottom, for a few seconds.
    /// </summary>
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

    /// <summary>
    /// Starts one of the game's programs the way this PC needs it: a Windows program, and the native program or script of a
    /// game's Linux version just as well. Use this and not Process.Start: on Linux a Windows
    /// program runs inside Wine or Proton, in the game's own prefix, and the manager knows which. A plugin that was
    /// written on Windows then starts the game on Linux too, without knowing anything about either.
    /// Throws with a sentence for the player when the program can't be started here (the file isn't there, the game's
    /// Wine prefix isn't chosen yet, Wine isn't installed).
    /// </summary>
    /// <param name="program">The program: a path from the game's folder ("bin/game.exe"), or a whole path. An .exe or a .bat; for a Linux game also its own program ("bin/linux_x64/game") or a .sh, which needs its permission to run.</param>
    /// <param name="arguments">What comes after the program's name, one entry each: no quoting needed.</param>
    /// <param name="environment">Environment variables for the program, on top of the manager's own.</param>
    /// <returns>The running program, to wait for or to forget.</returns>
    System.Diagnostics.Process Start(string program, IEnumerable<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null) =>
        throw new NotSupportedException("This host can't start programs.");

    // ---- since 0.8.0: a plugin that uses any of these says "min_manager": "0.8.0" in its plugin.json.
    // Each is worked out when it is asked for, so ask when it is needed and don't keep the answer.

    /// <summary>The mods of this game: those in the manager's list, and any that is in the game though it left the list.</summary>
    IReadOnlyList<GameMod> Mods => throw new NotSupportedException("This host doesn't know the game's mods.");

    /// <summary>
    /// Pressing Apply would change something, or can't be done as things are: the game isn't what the manager's list says. Also
    /// true while mods are being applied, and when the manager's records of the game can't be read. A mod that is held
    /// (<see cref="GameMod.Held"/>) counts as one that has to be out: this is true while files of it are still in the
    /// game, and false once they are out, though the mod is switched on. It compares the
    /// game's files with the list, so ask it when a page is built or a button is pressed, not many times a second.
    /// </summary>
    bool HasUnappliedChanges => throw new NotSupportedException("This host doesn't know the game's mods.");

    /// <summary>"Fingerprint (All Mods)" as the window shows it: of every mod that is in the game now. "VANILLA" with none.</summary>
    string Fingerprint => throw new NotSupportedException("This host doesn't know the game's mods.");

    /// <summary>"Fingerprint (Multiplayer)" as the window shows it: of the mods in the game that every player needs. The same code: they can play together.</summary>
    string MultiplayerFingerprint => throw new NotSupportedException("This host doesn't know the game's mods.");

    /// <summary>
    /// The whole path of something below the game's folder: "data/options.ini". (The folder itself is Game.GameDir.) On Linux it is given in the spelling it has on
    /// disk (Data/Options.INI), which a Windows game doesn't care about and Linux does. It doesn't have to exist.
    /// Throws when the path leads out of the game's folder.
    /// </summary>
    string PathOf(string gameFile) => throw new NotSupportedException("This host doesn't resolve paths.");

    /// <summary>
    /// One of the player's folders as this game sees it: "documents", "appdata", "localappdata" or "locallow", the names a mod
    /// writes as {documents}. For a Windows game on Linux it is the one inside the game's Wine prefix. null when there is no
    /// prefix yet, and for a game made for Linux, which has none of these. The folder itself may not exist yet.
    /// </summary>
    string? FolderOf(string name) => throw new NotSupportedException("This host doesn't know the player's folders.");

    /// <summary>
    /// Whether the manager has put anything into another folder: for a plugin whose game reads a second game's files (an
    /// expansion that loads the main game's), and that has to know whether mods are in there before it changes them. True
    /// when mods are in it, or an Apply there is under way or was cut short; false when nothing of the manager's is in it;
    /// null when there are records that can't be read, which is best taken for "yes". Ask when needed, not once.
    /// For the page's own game, <see cref="Mods"/> says more.
    /// </summary>
    /// <param name="gameFolder">the other game's folder, as the player's PC has it</param>
    bool? HasModsIn(string gameFolder) => throw new NotSupportedException("This host can't look into another game's folder.");

    /// <summary>The number Steam knows the game by, or null for a game that has none.</summary>
    int? SteamAppId => throw new NotSupportedException("This host doesn't know the game's Steam number.");

    /// <summary>
    /// Writes a line into the manager's errors.log, with the time and the plugin's name and version: for what doesn't concern the
    /// player, and helps when something goes wrong. Ask a player for that file. What a plugin throws is written there anyway.
    /// </summary>
    void Log(string text) => throw new NotSupportedException("This host has no log.");

    // ---- since 0.9.0: a plugin that uses any of these says "min_manager": "0.9.0" in its plugin.json.

    /// <summary>
    /// Shows a folder in the system's file manager: a whole path, or one from the game's folder ("maps"). Only a folder that is there: for
    /// anything else, a program or a document too, it throws with a sentence for the player and opens nothing.
    /// </summary>
    void OpenFolder(string path) => throw new NotSupportedException("This host can't open folders.");

    /// <summary>
    /// Takes the player from the plugin's page to this game's page of mods, where the switches and Apply are: for a page that says "apply your mods
    /// first". It only leads there; what is switched on and applied is the player's to decide, and a plugin can't do it.
    /// It happens after the handler has returned, and does nothing when none of the plugin's pages shows. What was said with Say stays behind with the page.
    /// </summary>
    void ShowMods() => throw new NotSupportedException("This host can't show the game's mods.");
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
    /// <summary>In the fixed-width face, for codes and paths.</summary>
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

    /// <summary>
    /// For work that takes a while: the button is greyed until the task is done, and what it throws is shown to the player. What comes before the
    /// first await that really waits still holds the window up: put heavy work into Task.Run.
    /// </summary>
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
