using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gdimm.Core;
using Gdimm.Plugins;

namespace Gdimm.App;

/// <summary>
/// Loads the plugins that were added and keeps them running. A plugin is a .NET library in its own folder; it is read
/// into memory, so its file is free to be replaced by a newer version while the manager runs. The newer version is
/// then started in the old one's place (Restart): at once when the old one is idle, else when the player says so.
/// </summary>
public sealed class PluginRuntime(MainWindow window, Manager manager)
{
    public sealed class Loaded
    {
        public required PluginInfo Info { get; init; }
        public IPlugin? Instance { get; set; }
        public string? Error { get; set; }
        public PluginHost? Host { get; set; }
        public IReadOnlyList<IPluginPage>? Pages { get; set; }
    }

    readonly Dictionary<string, Loaded> _loaded = [];

    /// <summary>
    /// What a plugin is doing, for its row under the mods and under Settings, and a sentence more about it. Not for one that
    /// couldn't be started or that waits for a reload: those say so themselves.
    /// </summary>
    public (string Words, string Tip) Status(string id)
    {
        var end = PluginCode.End(id);
        if (manager.PluginOff(id)) return end switch
        {
            PluginCode.Ended.NeverRan => ("Switched off", "It wasn't loaded since the manager was started: none of its code runs."),
            PluginCode.Ended.Looking => ("Switched off, stopping", "It isn't called any more. In a few seconds it is known whether all of it has stopped."),
            PluginCode.Ended.Gone => ("Switched off: stopped", "None of its code is in memory any more, so no timer or thread of it can be running."),
            _ => ("Switched off, but something of it may still run", "It isn't called any more, but it left something behind, such as a timer or a thread. That ends at the latest when the manager is closed."),
        };
        var (words, tip) = PluginCode.AtWork(id) ? ("Working", "It is making files for a mod right now.")
            : Busy(id) ? ("Working", "A button of its is still at work, or a window of its is open.")
            : _loaded.GetValueOrDefault(id)?.Pages is null ? ("Not started", "It makes its pages when its game is opened.")
            : ("Idle", "The manager isn't waiting for anything it does. A plugin can keep a timer of its own going, which isn't seen here.");
        return end == PluginCode.Ended.Left ? (words + ". An old copy of it may still run", tip + " The copy that ran before left something behind, such as a timer or a thread. That ends at the latest when the manager is closed.") : (words, tip);
    }

    /// <summary>A plugin is at work now, so what its row says changes before long.</summary>
    public bool AnyWorking => _loaded.Keys.Any(id => Busy(id) || PluginCode.AtWork(id));

    /// <summary>Takes in plugins that were added since. One that is already running keeps running as it is: see Restart.</summary>
    public void Reload()
    {
        foreach (var info in manager.Plugins())
        {
            if (_loaded.ContainsKey(info.Id) || manager.PluginOff(info.Id)) continue;
            var loaded = new Loaded { Info = info };
            _loaded[info.Id] = loaded;
            try
            {
                loaded.Instance = PluginCode.Load(info);
            }
            catch (Exception e)
            {
                loaded.Error = (e as TargetInvocationException)?.InnerException?.Message ?? e.Message;
            }
        }
    }

    public string? ErrorOf(string id) => _loaded.GetValueOrDefault(id)?.Error;

    /// <summary>
    /// What differs between a plugin that is running and what is installed: another build of it was added since
    /// (Newer), or it was removed or switched off (Gone). null when what runs is what is installed. The player sees it
    /// as a yellow sign until the plugin is started afresh.
    /// </summary>
    public (PluginInfo? Newer, bool Gone)? Waiting(string id)
    {
        if (!_loaded.TryGetValue(id, out var running)) return null;
        if (manager.Plugins().FirstOrDefault(p => p.Id == id) is not { } installed || manager.PluginOff(id)) return (null, true);
        // the version counts too: two releases can have the same library and differ in what they say about themselves
        return installed.ContentId != running.Info.ContentId || !installed.Version.Equals(running.Info.Version) ? (installed, false) : null;
    }

    /// <summary>The plugins that run in another build than the one installed, or run though they were removed or switched off.</summary>
    public IReadOnlyList<Loaded> AllWaiting => [.. _loaded.Values.Where(l => Waiting(l.Info.Id) is not null)];

    /// <summary>The plugin is in the middle of something: a button of its is still working, or a window of its is open.</summary>
    public bool Busy(string id) => _loaded.GetValueOrDefault(id)?.Host?.Busy == true;

    /// <summary>
    /// Starts a plugin afresh from the files that are installed now: its pages are made again the next time its game
    /// shows. The one that ran is told (Dispose, where it has one) and then no longer asked for anything; what it was
    /// in the middle of ends by itself, and what the player had typed into its pages is gone. A plugin that was
    /// removed or switched off is simply gone after this.
    /// </summary>
    public void Restart(string id)
    {
        if (_loaded.Remove(id, out var old))
        {
            try
            {
                old.Host?.CloseDialog();
                foreach (var part in (old.Pages ?? []).Cast<object?>().Append(old.Instance).OfType<IDisposable>()) part.Dispose();
            }
            catch (Exception e)      // it is on its way out: what it throws now changes nothing
            {
                ErrorLog.Plugin(old.Info, "being stopped", e);
            }
            // whoever still has the old one's host (a page that was drawn, a task of the plugin's) doesn't keep the plugin with it
            old.Host?.LetGo();
            (old.Instance, old.Pages, old.Host) = (null, null, null);
        }
        PluginCode.Forget(id);
        Reload();
    }

    public Loaded? Get(string? id) => id is null ? null : _loaded.GetValueOrDefault(id);

    /// <summary>The pages the game's plugins bring. A plugin makes its pages the first time its game is shown and found.</summary>
    public IEnumerable<(PluginInfo Plugin, int Index, IPluginPage Page)> PagesFor(GameInfo game)
    {
        if (_loaded.Count == 0) Reload();
        if (game.Context is null) yield break;
        foreach (var loaded in _loaded.Values.Where(l => manager.Canon(l.Info.Game.Key) == game.Game.Key && l.Instance is not null).ToList())
        {
            // the game as it is known now: its folder or its Wine prefix may have been chosen since the plugin made its pages
            loaded.Host?.Follow(game.Context);
            if (loaded.Pages is null)
            {
                try
                {
                    var data = Path.Combine(manager.Home, "plugin-data", loaded.Info.Id);
                    Directory.CreateDirectory(data);
                    loaded.Host = new PluginHost(window, manager, loaded, game.Context, data);
                    loaded.Pages = loaded.Instance!.CreatePages(loaded.Host);
                }
                catch (Exception e)
                {
                    ErrorLog.Plugin(loaded.Info, "making its pages", e);
                    loaded.Error = e.Message;
                    loaded.Pages = [];
                }
            }
            for (var i = 0; i < loaded.Pages.Count; i++) yield return (loaded.Info, i, loaded.Pages[i]);
        }
    }
}

/// <summary>What the manager does for one plugin.</summary>
public sealed class PluginHost(MainWindow window, Manager manager, PluginRuntime.Loaded plugin, GameContext game, string dataDir) : IPluginHost
{
    Window? _dialog;
    Func<View>? _dialogBuild;
    bool _refreshQueued, _asked;

    int _working;
    /// <summary>How many of the plugin's buttons are still doing their work.</summary>
    internal int Working
    {
        get => _working;
        set
        {
            _working = value;
            window.ShowPluginStates();
        }
    }
    /// <summary>In the middle of something: not the moment to put a newer build in its place unasked.</summary>
    public bool Busy => Working > 0 || _dialog is not null;

    GameContext _game = game;
    GameFacts? _facts;
    PluginView? _view;
    PluginView View => _view ??= new(manager, _game);

    /// <summary>The game was found somewhere else, or its prefix was chosen: what the plugin asks from here on is about that.</summary>
    internal void Follow(GameContext now)
    {
        if (ReferenceEquals(now, _game)) return;
        _game = now;
        _facts = null;
        _view = null;
    }

    public GameFacts Game => _facts ??= new(_game.Game.Name, _game.GameDir, _game.Platform, _game.PrefixDir, _game.BuildId);

    public System.Diagnostics.Process Start(string program, IEnumerable<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        try
        {
            return GameStart.Run(_game, program, arguments, environment);
        }
        catch (GdimmException e)
        {
            // a plugin shows what it catches: the sentence is for the player as it is
            throw new InvalidOperationException(e.Message);
        }
    }

    public IReadOnlyList<GameMod> Mods => View.Mods;
    public bool HasUnappliedChanges => View.HasUnappliedChanges;
    public string Fingerprint => View.Fingerprint;
    public string MultiplayerFingerprint => View.MultiplayerFingerprint;
    public string PathOf(string gameFile) => View.PathOf(gameFile);
    public string? FolderOf(string name) => View.FolderOf(name);
    public int? SteamAppId => _game.Game.SteamAppId;
    public bool? HasModsIn(string gameFolder) => GameState.HasFilesIn(gameFolder);
    public void Log(string text) => ErrorLog.FromPlugin(plugin.Info, text);

    public string DataDir => dataDir;
    public string PluginVersion => plugin.Info.Version.ToString();
    public string ManagerVersion => ManagerInfo.Version;

    public void Say(string text, bool problem = false) => Say(text, problem, logged: false);

    /// <param name="logged">it is what the plugin threw, and the rest of it is in errors.log</param>
    void Say(string text, bool problem, bool logged) => Post(() =>
    {
        window.PluginSays(this, plugin.Info.Name, text, problem, logged);
        Refresh();
    });

    /// <summary>The plugin threw this: the player reads the message, and errors.log has all of it.</summary>
    internal void Caught(string doing, Exception e)
    {
        ErrorLog.Plugin(plugin.Info, doing, e);
        Say(e.Message, problem: true, logged: true);
    }

    /// <summary>A handler was at work for this long, and the window stood still.</summary>
    internal void Took(string control, TimeSpan time) => ErrorLog.Slow(plugin.Info, control, time);

    public void Refresh() => Refresh(asked: true);

    /// <param name="asked">the plugin wants it. Without that, after a handler, the box that is being typed in is left as it is:
    /// plugins from before 0.9.0 count on it that only Refresh puts their value into it</param>
    internal void Refresh(bool asked)
    {
        _asked |= asked;
        // several changes in one go draw the page once, after the click or key press that caused them is over
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            (LeaveTyping, _asked) = (!_asked, false);
            if (_dialog is not null && _dialogBuild is not null && _dialogSurface is not null) Try(() => _dialogSurface.Update(_dialogBuild()));
            window.RedrawPlugin(this);
            LeaveTyping = false;
        });
    }

    internal bool LeaveTyping { get; private set; }

    public void OpenFolder(string path) => window.OpenFolder(View.FolderToOpen(path));

    public void ShowMods() => Dispatcher.UIThread.Post(() => window.ShowModsFor(this, _game.Game.Key));

    public void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)      // nobody is left to catch it but the window, which doesn't know whose it is
            {
                ErrorLog.Plugin(plugin.Info, "in something it posted to the window", e);
                throw;
            }
        });
    }

    public async Task SetClipboard(string text)
    {
        if (window.Clipboard is not null) await window.Clipboard.SetTextAsync(text);
    }

    public async Task<string?> GetClipboard() => window.Clipboard is null ? null : await window.Clipboard.TryGetTextAsync();

    public async Task<string?> PickFolder(string title)
    {
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public Task<bool> Confirm(string title, string text, string yes = "OK") => window.Confirm(title, text, yes);

    PluginSurface? _dialogSurface;

    void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            ErrorLog.Plugin(plugin.Info, "drawing its window", e);
            window.PluginSays(this, plugin.Info.Name, e.Message, problem: true, logged: true);
        }
    }

    public void ShowDialog(string title, Func<View> build)
    {
        CloseDialog();
        _dialogBuild = build;
        _dialogSurface = new PluginSurface(this, inDialog: true);
        _dialogSurface.Update(build());
        _dialog = new Window
        {
            Title = title, Width = 540, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = _dialogSurface.Root.Margin(20, 12, 20, 20) },
        };
        window.Dress(_dialog);
        var opened = _dialog;
        opened.Closed += (_, _) =>
        {
            if (_dialog == opened) _dialog = null;
            window.ShowPluginStates();
        };
        opened.ShowDialog(window);
        window.ShowPluginStates();
    }

    /// <summary>The plugin was stopped: nothing of its is kept here.</summary>
    internal void LetGo()
    {
        CloseDialog();
        _dialogSurface = null;
        window.LetGoOf(this);
    }

    public void CloseDialog()
    {
        var open = _dialog;
        _dialog = null;
        _dialogBuild = null;
        open?.Close();
    }
}

/// <summary>
/// Draws what a plugin describes with the manager's own controls, and keeps it up to date. When the plugin describes
/// its page again, the controls that are there are changed in place: the box the player is typing in stays the same
/// box, with its cursor, and nothing flickers. Only a part whose shape changed is made anew.
/// </summary>
public sealed class PluginSurface(PluginHost host, bool inDialog = false)
{
    sealed class Node
    {
        public Item Model = null!;
        public Control Control = null!;
        public List<Node> Children = [];
        public Panel? ChildPanel;
        /// <summary>True while the manager itself sets a value, so that isn't taken for the player's doing.</summary>
        public bool Quiet;
        public string LastText = "";
        public bool Busy;
    }

    sealed class SectionNode
    {
        public TextBlock? Title, Caption;
        public StackPanel Items = null!;
        public List<Node> Nodes = [];
        public Control Control = null!;
    }

    public StackPanel Root { get; } = new();
    readonly List<SectionNode> _sections = [];

    public void Update(View view)
    {
        // the same sections as before: change them in place; otherwise start over
        var same = view.Sections.Count == _sections.Count &&
                   view.Sections.Select(s => (s.Title.Length > 0, s.Caption is not null)).SequenceEqual(_sections.Select(s => (s.Title is not null, s.Caption is not null)));
        if (!same)
        {
            Root.Children.Clear();
            _sections.Clear();
            foreach (var section in view.Sections)
            {
                var node = new SectionNode { Items = new StackPanel { Spacing = 10 } };
                if (section.Title.Length > 0)
                {
                    node.Title = Ui.Text(section.Title, "h2");
                    if (inDialog) node.Title.Margin = new Thickness(0, 12, 0, 8);
                    Root.Children.Add(node.Title);
                }
                if (section.Caption is not null) Root.Children.Add(node.Caption = Ui.Text(section.Caption, "cap").Margin(2, 0, 0, 8));
                node.Control = inDialog ? node.Items : Ui.Card(node.Items, round: true, padding: new Thickness(16, 14));
                Root.Children.Add(node.Control);
                _sections.Add(node);
            }
        }
        for (var i = 0; i < view.Sections.Count; i++)
        {
            var section = view.Sections[i];
            var node = _sections[i];
            if (node.Title is not null) node.Title.Text = section.Title;
            if (node.Caption is not null) node.Caption.Text = section.Caption;
            Sync(node.Items, node.Nodes, section.Items, inRow: false);
        }
    }

    /// <summary>Makes the panel show the items: each is updated where it is if it can be, else replaced.</summary>
    void Sync(Panel panel, List<Node> nodes, IReadOnlyList<Item> items, bool inRow)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i < nodes.Count && Apply(nodes[i], items[i])) continue;
            var fresh = Create(items[i]);
            if (inRow)
            {
                fresh.Control.Margin = new Thickness(0, 0, items[i] is Toggle ? 18 : 8, 4);
                fresh.Control.VerticalAlignment = VerticalAlignment.Center;
            }
            if (i < nodes.Count)
            {
                panel.Children[i] = fresh.Control;
                nodes[i] = fresh;
            }
            else
            {
                panel.Children.Add(fresh.Control);
                nodes.Add(fresh);
            }
        }
        while (nodes.Count > items.Count)
        {
            panel.Children.RemoveAt(nodes.Count - 1);
            nodes.RemoveAt(nodes.Count - 1);
        }
    }

    static string? ToneClass(Tone tone) => tone switch { Tone.Caption => "cap", Tone.Good => "ok", Tone.Warn => "warn", Tone.Problem => "crit", _ => null };

    static void SetClasses(Control control, params string?[] classes)
    {
        control.Classes.Clear();
        foreach (var c in classes)
            if (c is not null) control.Classes.Add(c);
    }

    /// <summary>What a plugin throws while the player works in its page is shown, not allowed to take the manager down.</summary>
    void Guard(string input, Action action)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            action();
        }
        catch (Exception e)
        {
            host.Caught($"after '{input}' was changed", e);
        }
        host.Took($"the input '{input}'", clock.Elapsed);
        host.Refresh(asked: false);
    }

    static Control Labelled(string label, Control control, bool beside)
    {
        var text = Ui.Text(label);
        if (!beside) return Ui.Column(4, text, control);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.MinWidth = 190;
        return Ui.Row(8, text, control);
    }

    Node Create(Item item)
    {
        var node = new Node { Model = item };
        switch (item)
        {
            case Text:
                node.Control = new TextBlock { TextWrapping = TextWrapping.Wrap };
                break;
            case TextInput input:
            {
                var box = new TextBox { Text = input.Value, Tag = input.Id, Watermark = input.Placeholder };
                node.LastText = input.Value;
                if (input.Lines > 1)
                {
                    box.AcceptsReturn = true;
                    box.TextWrapping = TextWrapping.Wrap;
                    box.Height = input.Lines * 20 + 14;
                    box.VerticalContentAlignment = VerticalAlignment.Top;
                }
                if (input.Width > 0)
                {
                    box.Width = input.Width;
                    box.HorizontalAlignment = HorizontalAlignment.Left;
                }
                if (input.MaxLength > 0) box.MaxLength = input.MaxLength;
                if (input.Mono) box.Bind(Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty, box.GetResourceObservable("Mono"));
                box.TextChanged += (_, _) =>
                {
                    // only what the player changed is reported: a box also "changes" to the text it is given
                    var now = box.Text ?? "";
                    if (node.Quiet || now == node.LastText) return;
                    node.LastText = now;
                    Guard(((TextInput)node.Model).Id, () => ((TextInput)node.Model).Changed(now));
                };
                node.Control = input.Label is null ? box : Labelled(input.Label, box, input.Width > 0);
                if (node.Control != box) node.Control.Tag = box;      // the box inside its label, for Apply
                break;
            }
            case NumberInput number:
            {
                var box = new NumericUpDown { Value = number.Value, Minimum = number.Min, Maximum = number.Max, Increment = 1, FormatString = "0", Width = 130 };
                box.ValueChanged += (_, _) =>
                {
                    var model = (NumberInput)node.Model;
                    if (!node.Quiet && box.Value is { } v && (int)v != model.Value) Guard(model.Id, () => model.Changed((int)v));
                };
                node.Control = Labelled(number.Label, box, beside: true);
                node.Control.Tag = box;
                break;
            }
            case Toggle toggle:
            {
                var check = new CheckBox { Content = toggle.Label, IsChecked = toggle.Value, MinHeight = 28, Padding = new Thickness(8, 0, 0, 0) };
                check.IsCheckedChanged += (_, _) =>
                {
                    var model = (Toggle)node.Model;
                    if (!node.Quiet && (check.IsChecked == true) != model.Value) Guard(model.Id, () => model.Changed(check.IsChecked == true));
                };
                node.Control = check;
                break;
            }
            case Choice choice:
            {
                Avalonia.Controls.Primitives.SelectingItemsControl picker = choice.AsList
                    ? new ListBox { Height = 170 }
                    : new ComboBox { PlaceholderText = choice.Placeholder, MinWidth = 280 };
                picker.ItemsSource = choice.Options.ToList();
                picker.SelectedIndex = choice.Selected;
                picker.SelectionChanged += (_, _) =>
                {
                    var model = (Choice)node.Model;
                    if (!node.Quiet && picker.SelectedIndex >= 0 && picker.SelectedIndex != model.Selected) Guard(model.Id, () => model.Changed(picker.SelectedIndex));
                };
                Control shown = picker;
                if (choice.AsList)
                {
                    var frame = new Border { Child = picker, ClipToBounds = true };
                    frame.Classes.Add("card");
                    shown = frame;
                }
                node.Control = choice.Label is null ? shown : Labelled(choice.Label, shown, beside: false);
                node.Control.Tag = picker;
                break;
            }
            case Gdimm.Plugins.Button:
            {
                var control = new Avalonia.Controls.Button();
                control.Click += async (_, _) =>
                {
                    if (node.Busy) return;
                    node.Busy = true;
                    host.Working++;
                    control.IsEnabled = false;
                    var label = ((Gdimm.Plugins.Button)node.Model).Label;
                    try
                    {
                        Task work;
                        var clock = Stopwatch.StartNew();
                        try { work = ((Gdimm.Plugins.Button)node.Model).Clicked(); }
                        finally { host.Took($"the button '{label}'", clock.Elapsed); }      // what it does from its first await on doesn't hold anything up
                        await work;
                    }
                    catch (Exception e)
                    {
                        host.Caught($"the button '{label}'", e);
                    }
                    host.Working--;
                    node.Busy = false;
                    control.IsEnabled = ((Gdimm.Plugins.Button)node.Model).Enabled;
                    host.Refresh(asked: false);
                };
                node.Control = control;
                break;
            }
            case Row:
                node.ChildPanel = new WrapPanel();
                node.Control = node.ChildPanel;
                break;
            case Table:
                node.Control = new ContentControl();
                break;
            default:
                node.Control = Ui.Text($"(this manager can't show a {item.GetType().Name}: the plugin needs a newer GDIMM)", "cap");
                break;
        }
        Apply(node, item);
        return node;
    }

    /// <summary>Makes a control that is there show the item. False when it is another kind of item: then it is replaced.</summary>
    bool Apply(Node node, Item item)
    {
        if (node.Model.GetType() != item.GetType()) return false;
        var before = node.Model;
        node.Model = item;
        node.Quiet = true;
        try
        {
            switch (item)
            {
                case Text text:
                    var block = (TextBlock)node.Control;
                    block.Text = text.Value;
                    SetClasses(block, ToneClass(text.Tone), text.Mono ? "mono" : null, text.Bold ? "b" : null);
                    return true;
                case TextInput input:
                {
                    var was = (TextInput)before;
                    if (was.Id != input.Id || was.Label != input.Label || was.Lines != input.Lines || was.Width != input.Width || was.Mono != input.Mono) return false;
                    var box = node.Control as TextBox ?? (TextBox)node.Control.Tag!;
                    // the plugin's value differs from what the box last told it: the plugin changed it (a code was normalised, a form was cleared)
                    if (input.Value != node.LastText && !(host.LeaveTyping && box.IsKeyboardFocusWithin))
                    {
                        node.LastText = input.Value;
                        box.Text = input.Value;
                    }
                    return true;
                }
                case NumberInput number:
                {
                    if (((NumberInput)before).Label != number.Label) return false;
                    var box = (NumericUpDown)node.Control.Tag!;
                    box.Minimum = number.Min;
                    box.Maximum = number.Max;
                    if (box.Value != number.Value) box.Value = number.Value;
                    return true;
                }
                case Toggle toggle:
                {
                    var check = (CheckBox)node.Control;
                    check.Content = toggle.Label;
                    if ((check.IsChecked == true) != toggle.Value) check.IsChecked = toggle.Value;
                    return true;
                }
                case Choice choice:
                {
                    var was = (Choice)before;
                    if (was.AsList != choice.AsList || was.Label != choice.Label) return false;
                    var picker = (Avalonia.Controls.Primitives.SelectingItemsControl)node.Control.Tag!;
                    if (!was.Options.SequenceEqual(choice.Options)) picker.ItemsSource = choice.Options.ToList();
                    if (picker.SelectedIndex != choice.Selected) picker.SelectedIndex = choice.Selected;
                    return true;
                }
                case Gdimm.Plugins.Button button:
                {
                    var control = (Avalonia.Controls.Button)node.Control;
                    control.Content = button.Label;
                    control.Classes.Set("accent", button.Accent);
                    if (!node.Busy) control.IsEnabled = button.Enabled;
                    return true;
                }
                case Row row:
                    Sync(node.ChildPanel!, node.Children, row.Items, inRow: true);
                    return true;
                case Table table:
                    ((ContentControl)node.Control).Content = TableGrid(table);
                    return true;
                default:
                    return true;
            }
        }
        finally
        {
            node.Quiet = false;
        }
    }

    static Grid TableGrid(Table table)
    {
        var grid = new Grid();
        // a column with no header and nothing in it takes no room, and neither does a line of headers that are all empty
        var empty = Enumerable.Range(0, table.Headers.Count).Where(c => table.Headers[c].Length == 0 && table.Rows.All(r => c >= r.Length || r[c].Text.Length == 0)).ToHashSet();
        for (var c = 0; c < table.Headers.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(c == table.Headers.Count - 1 ? GridLength.Star : GridLength.Auto));
        void Cell(int r, int c, string text, string? classes)
        {
            var cell = Ui.Text(text, classes, wrap: c == table.Headers.Count - 1);
            cell.Margin = new Thickness(0, 3, empty.Contains(c) ? 0 : 24, 3);
            Grid.SetRow(cell, r);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }
        if (table.Headers.Any(h => h.Length > 0))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < table.Headers.Count; c++) Cell(0, c, table.Headers[c], "cap");
        }
        foreach (var cells in table.Rows)
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < cells.Length && c < table.Headers.Count; c++)
                Cell(r, c, cells[c].Text, string.Join(' ', new[] { ToneClass(cells[c].Tone), cells[c].Mono ? "mono" : null }.Where(x => x is not null)));
        }
        return grid;
    }
}

public partial class MainWindow
{
    PluginSurface? _surface;
    PluginHost? _surfaceHost;
    Notice? _drawingFailed;
    int _surfacePage;

    /// <summary>The old plugin's page was drawn last: the window keeps it for the next time it is brought up to date.</summary>
    internal void LetGoOf(PluginHost host)
    {
        if (_surfaceHost == host) (_surface, _surfaceHost) = (null, null);
    }

    /// <summary>The texts on the page that shows which say what a plugin is doing, and what stands after the words there.</summary>
    readonly Dictionary<string, (TextBlock Text, string After)> _stateTexts = [];
    readonly DispatcherTimer _stateTimer = new();
    int _statesSince;
    /// <summary>Plugins that were removed, by id, until it is known whether they have stopped.</summary>
    readonly Dictionary<string, string> _removed = [];

    /// <summary>From here on the text follows what the plugin is doing.</summary>
    void Follows(TextBlock text, string id, string after = "")
    {
        _stateTexts[id] = (text, after);
        ToolTip.SetTip(text, _plugins.Status(id).Tip);
    }

    /// <summary>
    /// Brings the plugins' states up to date where they show. While one is at work or may still be stopping, that is done
    /// again every second, and now and then for as long as something of a stopped one is there; else there is no timer.
    /// </summary>
    internal void ShowPluginStates()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ShowPluginStates);
            return;
        }
        var shown = false;      // the details beside the list say the same words, as they were when they were drawn
        foreach (var (id, (text, after)) in _stateTexts)
        {
            var (words, tip) = _plugins.Status(id);
            shown |= text.Text != words + after && _page == "mods" && _selPlugin is not null && Path.GetFileName(_selPlugin) == id;
            text.Text = words + after;
            ToolTip.SetTip(text, tip);
        }
        if (shown) ShowPane();
        var left = PluginCode.NotGone;
        foreach (var (id, name) in _removed.ToList())
        {
            var end = PluginCode.End(id);
            if (end == PluginCode.Ended.Looking) continue;
            _removed.Remove(id);
            if (end == PluginCode.Ended.Left) Say($"{name} was removed, but something of it may still run. That ends at the latest when the manager is closed.");
        }
        var soon = _applying || _plugins.AnyWorking || left.Any(p => p.End == PluginCode.Ended.Looking);
        if (!soon && left.Count == 0)
        {
            _stateTimer.Stop();
            return;
        }
        var every = TimeSpan.FromSeconds(soon ? 1 : 15);
        if (_stateTimer.IsEnabled && _stateTimer.Interval == every) return;
        _stateTimer.Stop();
        _stateTimer.Interval = every;
        _stateTimer.Start();
    }

    async void LookAtPlugins()
    {
        // what is only left over is looked for every 15 seconds, however often the rest is
        var left = PluginCode.NotGone;
        if (left.Any(p => p.End == PluginCode.Ended.Looking) || left.Count > 0 && (_statesSince += (int)_stateTimer.Interval.TotalSeconds) >= 15)
        {
            _statesSince = 0;
            await Task.Run(PluginCode.Look);      // it takes some hundredths of a second, and a plugin's finalizer as long as it likes
        }
        ShowPluginStates();
    }

    /// <summary>In words, what differs between a plugin that runs and what is installed: for its page, the Settings, and the line at the bottom.</summary>
    string? WaitingWords(PluginRuntime.Loaded loaded) => _plugins.Waiting(loaded.Info.Id) switch
    {
        null => null,
        { Gone: true } when _manager.StrayPlugins().Any(s => s.Plugin.Id == loaded.Info.Id) => $"The files of {loaded.Info.Name} were changed since you added it, so they aren't loaded (Settings has more). What is running is the build from before.",
        { Gone: true } when _manager.PluginOff(loaded.Info.Id) => $"{loaded.Info.Name} is switched off, but it is still running.",
        { Gone: true } => $"{loaded.Info.Name} was removed, but it is still running.",
        { Newer: { } newer } when newer.Version.Equals(loaded.Info.Version) => $"Another build of {loaded.Info.Name} {newer.Version} is installed, but the old one is still running.",
        { Newer: { } newer } => $"{loaded.Info.Name} {newer.Version} is installed, but {loaded.Info.Version} is still running.",
        _ => null,
    };

    /// <summary>What the player can do about that, said where the plugin's page isn't the one that shows.</summary>
    string WaitingStep(PluginRuntime.Loaded loaded) => _plugins.Waiting(loaded.Info.Id) is { Gone: true } ? " Close its pages on its page, or under Settings." : " Reload it on its page.";

    /// <summary>
    /// Switches a plugin on or off, from the list under a game's mods or from Settings. One that is off is stopped at once, as one
    /// that is removed is, unless it is in the middle of something: then it runs on until its pages are closed or the manager is.
    /// </summary>
    void SwitchPlugin(PluginInfo plugin, bool on, ToggleButton at)
    {
        var id = plugin.Id;
        if (_applying)
        {
            Say("Mods are being applied. Switch plugins when that is done.");      // it may be building their files right now
            Render();
            return;
        }
        _manager.SwitchPlugin(id, on);
        _notice = null;
        if (on) _plugins.Reload();
        else if (!_plugins.Busy(id))
        {
            _plugins.Restart(id);
            if (_pluginId == id) _pluginPage = 0;
        }
        LoadGame();
        // the switch moves first, and the page follows when it has arrived. Whoever works with the keyboard stays on the switch
        var (focus, ring) = (at.IsFocused, at.Classes.Contains(":focus-visible"));
        DispatcherTimer.RunOnce(() =>
        {
            RefreshMods();
            Say(_plugins.Get(id) is not { } running ? $"{plugin.Name} is switched off." : WaitingWords(running)
                ?? (running.Error is { } error ? $"{plugin.Name} couldn't be started: {error}" : $"{plugin.Name} is switched on."));
            if (focus) Dispatcher.UIThread.Post(() => MainHost.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(t => Equals(t.Tag, SwitchTag(id)))
                ?.Focus(ring ? NavigationMethod.Tab : NavigationMethod.Unspecified), DispatcherPriority.Loaded);
        }, TimeSpan.FromMilliseconds(150));
    }

    static string SwitchTag(string pluginId) => "plugin:" + pluginId;

    ToggleButton PluginSwitch(PluginInfo plugin)
    {
        var on = !_manager.PluginOff(plugin.Id);
        ToggleButton? toggle = null;
        toggle = Ui.Switch(on, now => SwitchPlugin(plugin, now, toggle!), on ? "Switch off. Its pages go, and mods that need it can't be applied until it is on again" : "Switch on");
        toggle.Tag = SwitchTag(plugin.Id);
        return toggle;
    }

    /// <summary>
    /// Puts the installed build of a plugin in the running one's place, without the manager being started again.
    /// What the plugin makes for mods (a "derive" step) can come out differently then, so the game is looked at again.
    /// </summary>
    internal void ReloadPlugin(string id, bool say = true)
    {
        var name = _plugins.Get(id)?.Info.Name ?? id;
        _plugins.Restart(id);
        if (_page == "plugin" && _pluginId == id) _notice = null;      // the old one said it
        var now = _plugins.Get(id);
        if (now is null && !_manager.PluginOff(id)) _removed[id] = name;
        if (_pluginId == id)
        {
            _pluginPage = 0;
            if (now is null && _page == "plugin") _page = "mods";      // it was removed or switched off: its pages are gone, its game is still there
        }
        LoadGame();
        Render();
        if (!say) return;
        Say(now is null ? _manager.PluginOff(id) ? $"{name} is switched off." : $"{name} is gone." : now.Error is { } error ? $"{name} couldn't be started: {error}" : $"{name} {now.Info.Version} is running now.");
    }

    /// <summary>
    /// A newer build of a plugin is installed and the old one still runs. Normally that never shows: the new one is
    /// started as soon as it is added. It shows when the old one was in the middle of something then, or when the files
    /// were changed behind the manager's back. The line that says so when a file is added is gone in a moment, so the
    /// plugin's page says it for as long as it is true, in yellow, with the button that puts it right. It can't be
    /// closed: closing it wouldn't make it less true.
    /// </summary>
    Control? ReloadNote(PluginRuntime.Loaded loaded)
    {
        if (WaitingWords(loaded) is not { } words) return null;
        var id = loaded.Info.Id;
        var removed = _plugins.Waiting(id) is { Gone: true };
        var text = Ui.Column(0, Ui.Text(words, "b"),
            Ui.Text(removed ? "Until its pages are closed, they are still here." : "Until it is reloaded, this page is the old one's. Reloading starts the plugin afresh: what was typed into its pages is lost.", "cap"));
        return Ui.Info("warn", "warn", text, Ui.Btn(removed ? "Close its pages" : "Reload plugin", removed ? "x" : "refresh", "accent", () => ReloadPlugin(id)));
    }

    bool Shows(PluginHost host) => _page == "plugin" && _game?.Context is not null && _plugins.Get(_pluginId)?.Host == host;

    /// <summary>What a plugin has to say goes into the bar under its page, as on every other page. Without its page there, only into the line at the bottom.</summary>
    internal void PluginSays(PluginHost host, string name, string text, bool problem, bool logged)
    {
        if (Shows(host))
        {
            _notice = new(logged ? text + "\n" + ErrorLog.Where : text, problem, name);
            _noticeTimer.Stop();
            RenderBar();
        }
        Say(text);
    }

    /// <summary>A plugin's page leads the player to the game's mods. Only from that page: a plugin in the background doesn't take anybody anywhere.</summary>
    internal void ShowModsFor(PluginHost host, string key)
    {
        if (!Shows(host)) return;
        host.CloseDialog();
        PickGame(_manager.Canon(key));
    }

    /// <summary>The page is to be drawn again: what is on screen is brought up to date where it stands.</summary>
    internal void RedrawPlugin(PluginHost host)
    {
        var loaded = _plugins.Get(_pluginId);
        if (_page != "plugin" || loaded?.Host != host || loaded.Pages is null) return;
        if (_surface is null || _surfaceHost != host || _surfacePage != _pluginPage)
        {
            Render();
            return;
        }
        try
        {
            _surface.Update(loaded.Pages[_pluginPage].Build());
            if (_drawingFailed is not null && ReferenceEquals(_notice, _drawingFailed))
            {
                _notice = _drawingFailed = null;      // it can be drawn again
                RenderBar();
            }
        }
        catch (Exception e)
        {
            // the page stays as it was drawn last, and the bar says why
            ErrorLog.Plugin(loaded.Info, "drawing its page", e);
            _notice = _drawingFailed = new($"It ran into a problem drawing this page: {e.Message}\n{ErrorLog.Where}", true, loaded.Info.Name);
            RenderBar();
        }
        RenderStatus();
    }

    static Control DrawingFailed(PluginInfo plugin, Exception e)
    {
        ErrorLog.Plugin(plugin, "drawing its page", e);
        return Ui.Info("crit", "warn", Ui.Column(0, Ui.Text($"{plugin.Name} ran into a problem drawing this page: {e.Message}"), Ui.Text(ErrorLog.Where, "cap")));
    }

    /// <summary>A plugin's page: its title, where it comes from, and what the plugin describes.</summary>
    Control PagePlugin()
    {
        var page = new StackPanel();
        _surface = null;
        var loaded = _plugins.Get(_pluginId);
        if (loaded?.Pages is null || _pluginPage >= loaded.Pages.Count || _game is null)
        {
            page.Children.Add(PageHead("Plugin"));
            page.Children.Add(Ui.Info("crit", "warn", Ui.Text(loaded?.Error is { } error ? $"{loaded.Info.Name} couldn't be started: {error}" : "This plugin's page isn't there any more.")));
            return page;
        }
        if (_game.Context is null)
        {
            // the plugin is kept as it is and not asked for anything: its pages are back when the game is
            _notice = null;
            page.Children.Add(Crumb(_game.Game.Name));
            page.Children.Add(Ui.Info("warn", "warn", Ui.Column(0, Ui.Text(_game.WhyNot), Ui.Text($"The pages of {loaded.Info.Name} are back when the game is found.", "cap"))));
            return page;
        }
        var info = loaded.Info;
        var pluginPage = loaded.Pages[_pluginPage];
        // the way back to the game. Starting the game is the plugin's own business: it may have a way of its own to do that
        page.Children.Add(Crumb(_game.Game.Name));
        page.Children.Add(Ui.Text(pluginPage.Title, "h1").Margin(0, 0, 0, 12));
        if (ReloadNote(loaded) is { } reload) page.Children.Add(reload);

        // what the plugin draws, and beside it what the plugin is: the same place a mod's details have on its game's page
        var left = new StackPanel();
        try
        {
            var surface = new PluginSurface(loaded.Host!);
            surface.Update(pluginPage.Build());
            left.Children.Add(surface.Root);
            (_surface, _surfaceHost, _surfacePage) = (surface, loaded.Host, _pluginPage);
        }
        catch (Exception e)
        {
            left.Children.Add(DrawingFailed(info, e));
        }
        var pane = Ui.Card(PluginPane(info, loaded).Margin(0, 14, 0, 16), round: true);
        pane.VerticalAlignment = VerticalAlignment.Top;
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        split.Children.Add(left);
        split.Children.Add(pane);
        page.Children.Add(split);
        // beside the page while that leaves the page the room it was made for; under it in a narrower window
        _fit = width =>
        {
            var paneWidth = Math.Clamp(Math.Round(width * 0.30), 290, PluginPaneWidest);
            var beside = width - paneWidth - 12 >= 700;
            split.ColumnDefinitions = beside ? [new ColumnDefinition(1, GridUnitType.Star), new ColumnDefinition(paneWidth, GridUnitType.Pixel)] : [new ColumnDefinition(1, GridUnitType.Star)];
            Grid.SetColumn(pane, beside ? 1 : 0);
            Grid.SetRow(pane, beside ? 0 : 1);
            left.Margin = beside ? new Thickness(0, 0, 12, 0) : default;
            pane.Margin = beside ? default : new Thickness(0, 16, 0, 0);
        };
        return page;
    }

    internal const double PluginPaneWidest = 340;

    /// <summary>
    /// What a plugin is, in parts with names, like the details of a mod: what it is for, its version and who made it,
    /// and under "Technical details" what the manager knows it by. It used to be one line under the page's title.
    /// It stands beside the plugin's own page, and beside the game's mods while the plugin is selected there.
    /// </summary>
    /// <param name="running">null for one that isn't loaded: then only what its plugin.json says is shown, and nothing is loaded to know more</param>
    /// <param name="stray">when it isn't the plugin that was added: what is known of that one is not said of this one</param>
    /// <param name="note">something to say before the rest</param>
    Control PluginPane(PluginInfo info, PluginRuntime.Loaded? running, StrayPlugin? stray = null, Control? note = null)
    {
        var folder = Directory.Exists(info.Location) ? info.Location : System.IO.Path.GetDirectoryName(info.Location)!;
        var pane = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(16, 0) };
        var buttons = Ui.Row(8,
            Ui.Btn(null, "folder", "ghost sm", () => OpenFolder(folder), "Show the plugin's files in their folder"),
            Ui.Btn(null, "refresh", "ghost sm", () => ReloadPlugin(info.Id), "Reload the plugin: reads its files again and starts it afresh. What was typed into its pages is lost.").With(b => b.IsVisible = running is not null));
        buttons.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(Ui.Column(1, Ui.Text(info.Name, "h3"), Ui.Text(info.Authors.Count > 0 ? "by " + string.Join(", ", info.Authors) : info.Id, "cap")));
        pane.Children.Add(head);
        var under = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 12, 0, 12) };
        under.Classes.Add("line");
        pane.Children.Add(under);

        var about = new StackPanel { Margin = new Thickness(16, 0) };
        if (info.Description.Length > 0) about.Children.Add(Ui.Text(info.Description, "t2"));
        if (note is not null) about.Children.Add(note);
        var size = info.Files.Values.Sum(f => f.Size);
        about.Children.Add(Ui.Kv(false, [
            ("Version", info.Version.ToString()),
            ("For", info.Game.Name),
            // which pages it has is only known once it made them
            .. running?.Pages is { } pages ? [("Pages", pages.Count == 0 ? "none" : string.Join(", ", pages.Select(p => p.Title)))] : Array.Empty<(string, string)>(),
            ("Needs", info.MinManager is { } min ? $"GDIMM {min} or newer" : "Any version of GDIMM"),
            ("Size", Ui.Size(size))]).Margin(0, 14, 0, 0));
        if (HomepageRow(info.Homepage) is { Length: > 0 } home) about.Children.Add(Ui.Kv(home).Margin(0, 7, 0, 0));
        if (running?.Instance is Gdimm.Plugins.IFileMaker maker && maker.Makes.Count > 0)
        {
            about.Children.Add(Ui.Sec("Makes for mods"));
            about.Children.Add(Ui.Text("Files that have to fit one of the game's own, made again whenever a mod changes that one.", "small t3"));
            about.Children.Add(Ui.Bullets(maker.Makes.Select(m => (m, false)), small: true).Margin(0, 6, 0, 0));
        }
        if (running?.Instance is Gdimm.Plugins.IFileBuilder builder && builder.Builds.Count > 0)
        {
            about.Children.Add(Ui.Sec("Builds for mods"));
            about.Children.Add(Ui.Text("Takes the files that mods give it and puts them into the game's own data files.", "small t3"));
            about.Children.Add(Ui.Bullets(builder.Builds.Select(b => (b, false)), small: true).Margin(0, 6, 0, 0));
        }
        about.Children.Add(Ui.Sec("Technical details"));
        about.Children.Add(Ui.Kv(true,
            ("Plugin ID", info.Id),
            ("Build", info.ContentId),
            ("Library", info.AssemblyFile),
            ("Class", info.TypeName),
            ("Files", info.Files.Count.ToString()),
            ("Signature", stray is null ? _manager.SignatureOf(info) : stray.Signature),
            ("Updates", info.Updates ?? (stray is null ? _manager.SourceOf("plugin", info.Id, info.Game.Key) : null) ?? "no address given")));
        about.Children.Add(PathLine(folder, "Where the plugin's files are").Margin(0, 10, 0, 0));
        pane.Children.Add(about);
        return pane;
    }
}
