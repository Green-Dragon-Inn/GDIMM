using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>A download: announced, on its way, or here and waiting to be added.</summary>
public sealed class DownloadItem
{
    public Available? Item { get; init; }
    public string State { get; set; } = "available";      // available, running, ready, failed
    public long Done { get; set; }
    public long Total { get; set; }
    public string? File { get; set; }
    public string? Error { get; set; }
    public CancellationTokenSource? Cancel { get; set; }
    public string Name => Item is not null ? $"{Item.Name} {Item.Version}" : Path.GetFileNameWithoutExtension(File ?? "");
}

/// <summary>Something the page says about what just happened. Title is its first word in the bar under a game's page ("Applied", "Added").</summary>
public sealed record Notice(string Text, bool Bad, string Title = "");

/// <summary>
/// The window: a list of pages and games at the left, the page at the right, one status line at the bottom.
/// The pages themselves are in the Pages*.cs files; this file holds what they share.
/// </summary>
public partial class MainWindow : Window
{
    readonly Manager _manager = null!;
    readonly PluginRuntime _plugins = null!;

    // where the player is
    string _page = "library";            // library, mods, reader, downloads, options, plugin
    string? _gameKey;
    string? _sel;                        // the selected mod's id
    string? _selPlugin;                  // the folder of the plugin that is selected instead of it: the details are the plugin's then
    string _filter = "all";
    string _query = "";
    bool _adv;
    string _fpCompare = "";
    string? _docMod;
    int _docIndex;
    bool _docSource;
    string _docQuery = "";
    string? _pluginId;
    int _pluginPage;

    // the current game, worked out again after every change
    GameInfo? _game;
    IReadOnlyList<ModInfo> _mods = [];
    Plan? _plan;
    /// <summary>The game's folder has a record that the player has to decide on first: then there is no plan.</summary>
    RecordClaims? _record;
    bool _applying;
    Notice? _notice;
    readonly DispatcherTimer _noticeTimer = new();

    readonly List<DownloadItem> _downloads = [];
    string? _said;
    readonly DispatcherTimer _sayTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        ClickAway();
        FitScreen();
        // a pretend Steam library is in use (scripts/sandbox.sh): say so, or real games seem to have gone missing
        _pretendSteam = Pretend.Steam;
        StatusRight.Text = (_pretendSteam is null ? "" : "Pretend Steam library · ") + "GDIMM " + ManagerInfo.Shown;
        try
        {
            _manager = new Manager();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MainHost.Content = Ui.Info("crit", "warn", Ui.Text("The manager can't use its own folder: " + e.Message));
            return;
        }
        _plugins = new PluginRuntime(this, _manager);
        Trouble.LogFile = System.IO.Path.Combine(_manager.Home, "errors.log");
        Trouble.Window = this;
        Activated += (_, _) =>
        {
            CheckProgramFile();
            // the command line was used meanwhile: what this window shows is no longer what is chosen
            if (_applying) return;
            if (!_manager.CatchUp())
            {
                // what a plugin's page says can have changed while the player was in another program
                if (_page == "plugin") _plugins.Get(_pluginId)?.Host?.Refresh(asked: false);
                return;
            }
            // a plugin that was switched there follows here, unless it is in the middle of something
            foreach (var off in _plugins.AllWaiting.Where(l => _manager.PluginOff(l.Info.Id) && !_plugins.Busy(l.Info.Id))) ReloadPlugin(off.Info.Id, say: false);
            _plugins.Reload();
            LoadGame();
            Render();
        };
        // the system went from light to dark or back while the manager is open: the text weights go with it
        Application.Current!.ActualThemeVariantChanged += (_, _) =>
        {
            SystemText.ApplyWeights(_manager.Option("weight", "auto"));
            Render();
        };
        _adv = _manager.Option("advanced", "false") == "true";
        ApplyTheme();
        _sayTimer.Tick += (_, _) =>
        {
            _sayTimer.Stop();
            _said = null;
            RenderStatus();
        };
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 }) await AddFiles(paths);
        });

        _noticeTimer.Tick += (_, _) =>
        {
            // what was just done has been said for long enough; a failure stays until it is closed
            _noticeTimer.Stop();
            if (_notice is not { Bad: false }) return;
            _notice = null;
            RenderBar();
        };
        _stateTimer.Tick += (_, _) => LookAtPlugins();
        SizeChanged += (_, _) => Fit();
        MainScroll.SizeChanged += (_, _) => Fit();
        MainScroll.ScrollChanged += (_, _) => Stick();
        AddHandler(KeyDownEvent, OnListKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ScanDownloads();
        var games = _manager.Games();
        _gameKey = games.FirstOrDefault(g => g.Game.Name == Environment.GetEnvironmentVariable("GDIMM_SHOW_GAME"))?.Game.Key ?? games.FirstOrDefault()?.Game.Key;
        LoadGame();
        if (Environment.GetEnvironmentVariable("GDIMM_SHOW_PAGE") is { Length: > 0 } page) _page = page;
        if (_page == "plugin" && _game is not null) _pluginId = _plugins.PagesFor(_game).Select(p => p.Plugin.Id).FirstOrDefault();
        var files = args.Where(a => !a.StartsWith('-')).ToList();
        Render();
        if (files.Count > 0) Dispatcher.UIThread.Post(async () => await AddFiles(files));
        else if (_manager.Option("check_updates", "true") == "true")
        {
            Dispatcher.UIThread.Post(async () => await CheckUpdates(quiet: true));
            Dispatcher.UIThread.Post(async () => await LookForManager(byHand: false));
        }
        ClearAfterUpdate();
    }

    internal Manager Manager => _manager;

    readonly string? _pretendSteam;

    void ApplyTheme()
    {
        Application.Current!.RequestedThemeVariant = _manager.Option("theme", "system") switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        Tints.Apply(_manager.Option("tint", Tints.Default));
        SystemText.ApplyWeights(_manager.Option("weight", "auto"));
        Dress(this);
    }

    /// <summary>Gives a window the fonts and the text rendering the player chose; every window of the manager gets it.</summary>
    static WindowIcon? _windowIcon;

    /// <summary>
    /// The picture a window has in its title bar and on the taskbar. Windows gets the file with every size it asks for,
    /// so the small ones are sharp; elsewhere one picture is handed over and the desktop scales it.
    /// </summary>
    static WindowIcon? WindowIconOf()
    {
        if (_windowIcon is not null) return _windowIcon;
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://GDIMM/Assets/" + (OperatingSystem.IsWindows() ? "gdimm.ico" : "icon.png")));
            return _windowIcon = new WindowIcon(stream);
        }
        catch (Exception e)      // a window without its picture is still a window
        {
            Trouble.Log(e, "reading the manager's icon");
            return null;
        }
    }

    internal void Dress(Window window)
    {
        window.Icon ??= WindowIconOf();
        SystemText.ApplyTo(window, _manager.Option("text", "system"));
        if (window != this) window.Classes.Add("dialog");
    }

    // ---- the current game

    /// <summary>Reads the current game again: what is in the list, what is in the game, and what Apply would do.</summary>
    void LoadGame()
    {
        var before = _game;
        _game = null;
        _mods = [];
        _plan = null;
        _record = null;
        var games = _manager.Games();
        if (games.Count == 0)
        {
            _gameKey = null;
            return;
        }
        _game = games.FirstOrDefault(g => g.Game.Key == _gameKey) ?? games[0];
        _gameKey = _game.Game.Key;
        // what a plugin said went wrong ("no Wine prefix chosen") was about the game where it was then
        if (before?.Game.Key == _gameKey && (before.Context?.GameDir, before.Context?.PrefixDir) != (_game.Context?.GameDir, _game.Context?.PrefixDir))
        {
            // a plugin's messages are in the bar at the bottom now, with everybody else's
            if (_page == "plugin" && _notice is { Bad: true }) _notice = null;
        }
        try
        {
            _mods = _manager.Mods(_game);
            if (_game.Context is not null)
            {
                _record = _manager.RecordToDecide(_game);
                _plan = _record is null ? _manager.Plan(_game) : null;
                if (_plan is not null) _manager.NoteUpdate(_plan);
            }
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        if (_sel is null || _mods.All(m => m.Id != _sel)) _sel = _mods.FirstOrDefault()?.Id;
    }

    bool Pending => _plan is { CanApply: true, NothingToDo: false };
    Problem? ProblemOf(string modId) => _plan?.Blocking.Where(p => p.ModIds.Contains(modId)).MinBy(p => p.Kind);
    IReadOnlyList<AppliedMod> AppliedNow => _game is null ? [] : _manager.Applied(_game);
    Available? UpdateFor(string modId) => _downloads.FirstOrDefault(d => d.Item is { Kind: "mod" } a && a.Id == modId && a.GameKey == _gameKey && d.State != "failed")?.Item;

    void PickGame(string key, string page = "mods")
    {
        if (key != _gameKey)
        {
            _gameKey = key;
            _sel = _selPlugin = null;
            _query = "";
            _filter = "all";
            _fpCompare = "";
            _tab = "about";
            _notice = null;
            LoadGame();
        }
        Go(page);
    }

    // ---- going from page to page

    /// <param name="say">something to say on the page that is gone to, about what brought the player there</param>
    void Go(string page, Notice? say = null)
    {
        var changed = page != _page;
        _page = page;
        if (changed)
        {
            // what was said belongs to the page it was said on: it doesn't follow the player to another one, good or bad
            _notice = null;
            // a game whose records can't be read says so again where its mods are shown
            if (page == "mods") LoadGame();
        }
        if (say is not null) _notice = say;
        Render();
        // a new page starts at its top (Render puts the old position back, for when the same page is drawn again)
        if (changed) Dispatcher.UIThread.Post(() => MainScroll.Offset = default, DispatcherPriority.Loaded);
    }

    void Render()
    {
        if (_manager is null) return;
        CheckProgramFile();
        RenderNav();
        var offset = MainScroll.Offset;
        // the Library's tiles and the mod list use all the width there is; lines of text and settings get no longer than is easy to read
        MainHost.HorizontalAlignment = _page is "library" or "mods" ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        _fit = null;
        _shownGame = null;
        (_pane, _split) = (null, null);
        _stateTexts.Clear();
        MainHost.Content = _page switch
        {
            "mods" => PageMods(),
            "reader" => PageReader(),
            "downloads" => PageDownloads(),
            "options" => PageOptions(),
            "plugin" => PagePlugin(),
            _ => PageLibrary(),
        };
        Fit();
        Dispatcher.UIThread.Post(() =>
        {
            MainScroll.Offset = offset;
            Stick();
        }, DispatcherPriority.Loaded);
        RenderBar();
        RenderStatus();
    }

    // ---- the window's size

    /// <summary>
    /// Before the window shows: no bigger than the room its screen has beside the taskbar. The sizes are of what is inside
    /// the window; its frame isn't known yet, so room is left for a title bar and edges as Windows and most desktops draw them.
    /// </summary>
    void FitScreen()
    {
        const double edges = 16, titleBar = 40;
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        var room = screen.WorkingArea.Size.ToSize(screen.Scaling);      // in the units of the window's size, not in pixels
        if (room.Width <= 0 || room.Height <= 0) return;
        // a screen smaller than the window's smallest size: fit it all the same, or its title bar ends up above the screen
        MinWidth = Math.Min(MinWidth, Math.Max(320, room.Width - edges));
        MinHeight = Math.Min(MinHeight, Math.Max(240, room.Height - titleBar));
        Width = Math.Max(MinWidth, Math.Min(Width, room.Width - edges));
        Height = Math.Max(MinHeight, Math.Min(Height, room.Height - titleBar));
    }

    static bool _clickAway;

    /// <summary>
    /// A click on nothing in particular (the page's background, a heading, the space between two rows) takes the cursor out
    /// of the box it was in, as it does everywhere else. For every window of the program, the plugins' and the dialogs' too.
    /// </summary>
    static void ClickAway()
    {
        if (_clickAway) return;
        _clickAway = true;
        PointerPressedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (window.FocusManager?.GetFocusedElement() is not TextBox) return;
            // what takes the focus itself when it is clicked is left to it: a box, a button, text that can be selected
            for (var at = e.Source as Avalonia.Visual; at is not null && at != window; at = Avalonia.VisualTree.VisualExtensions.GetVisualParent(at))
                if (at is Avalonia.Input.InputElement { Focusable: true }) return;
            window.FocusManager?.Focus(null);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    const double ReadingWidth = 932;      // lines of text and settings get no longer than is easy to read
    const double NavWide = 240, NavNarrow = 48;
    bool _navNarrow;
    bool _barRoomy = true;      // whether the bar has room for more than what every change needs
    /// <summary>How the page that shows arranges itself in a given width; null for a page that needs nothing done.</summary>
    Action<double>? _fit;

    /// <summary>The window has another size: the list on the left folds to its icons when it gets narrow, and the page rearranges itself.</summary>
    void Fit()
    {
        var narrow = Bounds.Width is > 0 and < 1008;
        if (narrow != _navNarrow)
        {
            _navNarrow = narrow;
            Shell.ColumnDefinitions[0].Width = new GridLength(narrow ? NavNarrow : NavWide);
            RenderNav();
        }
        var roomy = (Bounds.Width > 0 ? Bounds.Width : Width) >= 1280;
        if (roomy != _barRoomy)
        {
            _barRoomy = roomy;
            RenderBar();
        }
        // before the window is on screen nothing has a size yet: go by the one it is going to have
        var room = MainScroll.Bounds.Width > 0 ? MainScroll.Bounds.Width : Width - NavWide;
        var inside = Math.Max(0, room - MainHost.Margin.Left - MainHost.Margin.Right);
        // the Library's tiles and the mod list use all the width there is; lines of text and settings get no longer than is easy to read
        // a plugin's page has the plugin's details beside it, and is that much wider
        MainHost.Width = _page is "library" or "mods" ? double.NaN : Math.Min(inside, _page == "plugin" ? ReadingWidth + 12 + PluginPaneWidest : ReadingWidth);
        _fit?.Invoke(inside);
    }

    static Avalonia.Media.Imaging.Bitmap? _mark;

    /// <summary>Whose window this is: the inn's sign and the manager's name, above the pages. Only the sign when the list is folded.</summary>
    Control Brand()
    {
        _mark ??= new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://GDIMM/Assets/icon.png")));
        var sign = new Image { Source = _mark, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapInterpolationMode(sign, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        // the sign stands in the column of the icons below it
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(_navNarrow ? "3,37" : "3,36,*"), Height = 40, Margin = new Thickness(0, 2, 0, 6) };
        Grid.SetColumn(sign, 1);
        row.Children.Add(sign);
        if (!_navNarrow)
        {
            var name = Ui.Column(0, Ui.Text("Green Dragon Inn", "b", wrap: false), Ui.Text("Mod Manager", "cap", wrap: false));
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Margin = new Thickness(4, 0, 8, 0);
            Grid.SetColumn(name, 2);
            row.Children.Add(name);
        }
        ToolTip.SetTip(row, "Green Dragon Inn Mod Manager " + ManagerInfo.Shown);
        row.Background = Brushes.Transparent;      // so the tip shows over all of it, not only over the letters
        return row;
    }

    void RenderNav()
    {
        NavTop.Children.Clear();
        NavBottom.Children.Clear();
        NavTop.Children.Add(Brand());
        Button Item(string label, Control icon, bool current, Action click, Control? extra = null, bool sub = false, bool here = false)
        {
            // the mark has its place always: nothing moves when it shows
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(_navNarrow ? "3,37" : sub ? "3,48,*,Auto" : "3,36,*,Auto") };
            var mark = new Border { IsVisible = current };
            mark.Classes.Add("mark");
            grid.Children.Add(mark);
            // line icons are 16 wide and the games' icons 20: both stand in the middle of the same place
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            var place = new Panel { Children = { icon }, Margin = new Thickness(sub && !_navNarrow ? 16 : 0, 0, 0, 0) };
            Grid.SetColumn(place, 1);
            grid.Children.Add(place);
            if (!_navNarrow)
            {
                var text = Ui.Text(label, here ? "b" : null, wrap: false);
                text.VerticalAlignment = VerticalAlignment.Center;
                text.Margin = new Thickness(0, 0, 8, 0);
                Grid.SetColumn(text, 2);
                grid.Children.Add(text);
                if (extra is not null)
                {
                    extra.Margin = new Thickness(0, 0, 10, 0);
                    extra.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(extra, 3);
                    grid.Children.Add(extra);
                }
            }
            var button = new Button { Content = grid };
            button.Classes.Add("nav");
            if (current || here) button.Classes.Add("current");
            if (sub) button.Classes.Add("sub");
            ToolTip.SetTip(button, label);
            button.Click += (_, _) => click();
            return button;
        }

        var waiting = _downloads.Count(d => d.State is "available" or "running" or "ready");
        Border? badge = null;
        if (waiting > 0)
        {
            badge = new Border { Child = new TextBlock { Text = waiting.ToString(), FontSize = 11, FontWeight = SystemText.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            badge.Classes.Add("badge");
        }
        NavTop.Children.Add(Item("Library", Ui.Icon("grid"), _page == "library", () => Go("library")));
        NavTop.Children.Add(Item("Mods", Ui.Icon("box"), _page is "mods" or "reader", () => Go("mods")));
        NavTop.Children.Add(Item("Downloads", Ui.Icon("down"), _page == "downloads", () => Go("downloads"), badge));

        var games = _manager.Games();
        if (games.Count > 0)
        {
            NavTop.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 3, 0, 3) }.With(b => b.Classes.Add("line")));
            if (!_navNarrow) NavTop.Children.Add(Ui.Text("Games", "small t3").Margin(12, 6, 12, 2));
        }
        foreach (var game in games)
        {
            var key = game.Game.Key;
            // the game whose page shows is marked here too: it is what a box on the page used to say
            var here = key == _gameKey && _page is "mods" or "reader" or "plugin";
            NavTop.Children.Add(Item(game.Game.Name, IconOf(game.Game.Name, _manager.ArtInUse(key, ArtKind.Icon), 20), false, () => PickGame(key), here: here && key == _gameKey));
            if (key != _gameKey) continue;
            // the pages its plugins bring, under the game they are for
            foreach (var (plugin, index, page) in _plugins.PagesFor(game))
            {
                var id = plugin.Id;
                // a plugin whose newer build waits to be started has a yellow sign here, too
                var waits = _plugins.Get(id) is { } running && WaitingWords(running) is { } words ? words + WaitingStep(running) : null;
                var sign = waits is null ? null : Ui.Icon("warn", 14, "warnc").With(i => ToolTip.SetTip(i, waits));
                var item = Item(page.Title, waits is not null && _navNarrow ? Ui.Icon("warn", 16, "warnc") : Ui.Icon("plug"), _page == "plugin" && _pluginId == id && _pluginPage == index, () => OpenPluginPage(id, index), sign, sub: true);
                if (waits is not null) ToolTip.SetTip(item, $"{page.Title}\n{waits}");
                NavTop.Children.Add(item);
            }
        }
        NavBottom.Children.Add(Item("Settings", Ui.Icon("gear"), _page == "options", () => Go("options")));
    }

    void OpenPluginPage(string id, int index)
    {
        if (_pluginId != id || _pluginPage != index) _notice = null;      // another page, though it is a plugin's too
        _pluginId = id;
        _pluginPage = index;
        Go("plugin");
    }

    void RenderStatus()
    {
        ShowPluginStates();
        // a plugin whose newer build waits to be started is named here on every page, for as long as it waits
        var waiting = _plugins.AllWaiting;
        StatusNote.Content = waiting.Count == 0 ? null : Ui.Row(5, Ui.Icon("warn", 12, "warnc"),
            Ui.Text(waiting.Count == 1 ? _manager.PluginOff(waiting[0].Info.Id) ? $"{waiting[0].Info.Name} is still running" : $"{waiting[0].Info.Name} needs a reload" : (waiting.Any(w => _manager.PluginOff(w.Info.Id)) ? $"{waiting.Count} plugins still run as they were" : $"{waiting.Count} plugins need a reload"), "small warn", wrap: false)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
        ToolTip.SetTip(StatusNote, waiting.Count == 0 ? null : string.Join("\n", waiting.Select(WaitingWords)));
        if (_said is not null) StatusLeft.Text = _said;
        else if (_game is null) StatusLeft.Text = "No mods yet";
        else
        {
            var on = _mods.Count(m => m.Enabled);
            var state = _game.Context is null ? "Game not found" : _applying ? "Applying…" : _record is not null ? "Waits for your decision about the record" : _plan is not { CanApply: true } ? "Can't be applied yet" : Pending ? "Changes not applied" : "Applied";
            StatusLeft.Text = $"{_game.Game.Name}: {on} of {_mods.Count} mods on · {state}" + (_record is not null ? "" : $" · {Fingerprint.MultiplayerLabel} {Fingerprint.Of(AppliedNow)}");
        }
    }

    /// <summary>One line at the bottom about what just happened. It goes away by itself.</summary>
    internal void Say(string text)
    {
        _said = text.ReplaceLineEndings(" ");
        _sayTimer.Stop();
        _sayTimer.Start();
        RenderStatus();
    }

    // ---- when the manager itself is in trouble

    /// <summary>A newer (or other) build was put where this manager was started from. It has to be started again: see ProgramFile.</summary>
    void CheckProgramFile()
    {
        if (_replacedShown || _updating || !ProgramFile.Replaced) return;
        _replacedShown = true;      // more urgent than a newer version, which may have been offered in the same place
        var text = Ui.Column(0,
            Ui.Text("The manager was replaced by another version while this window was open.", "b"),
            Ui.Text(ProgramFile.CanRestart ? "Start it again to use the new one. Until then, parts of this window can fail." : "Close this window and open the manager again. Until then, parts of this window can fail.", "cap"));
        TopNotice.Content = ProgramFile.CanRestart ? Ui.Info("warn", "warn", text, Ui.Btn("Start again", classes: "accent", click: Restart)) : Ui.Info("warn", "warn", text);
        TopNotice.IsVisible = true;
    }

    bool _replacedShown;

    void Restart()
    {
        if (ProgramFile.Restart()) Close();
        else Say("Couldn't start the manager again. Close this window and open it yourself.");
    }

    bool _troubleShown;

    /// <summary>Something failed that nothing was prepared for. The window stays and says so; the details are in errors.log.</summary>
    internal void ShowTrouble(Exception error)
    {
        if (_troubleShown) return;      // one at a time; the others are in the log
        _troubleShown = true;
        var replaced = ProgramFile.Replaced;
        CheckProgramFile();
        var details = Trouble.Describe(error, "in the window");
        var close = Ui.Btn("Close");
        var copy = Ui.Btn("Copy the details");
        var again = Ui.Btn("Start again", classes: "accent");
        var words = Ui.Column(8,
            Ui.Text("That didn't work.", "b"),
            Ui.Text(Trouble.Cause(error)),
            replaced
                ? Ui.Text("The manager was replaced by another version while this window was open. That is the likely reason: this window can no longer read parts of itself. " + (ProgramFile.CanRestart ? "Start it again." : "Close it and open the manager again."))
                : Ui.Text("The manager is still open. If it happens again, send whoever looks after the manager the details: " + Trouble.LogFile, "cap"));
        var window = new Window
        {
            Title = "Something went wrong", Width = 520, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = Ui.Column(18, words, Ui.Row(8, [.. replaced && ProgramFile.CanRestart ? new Control[] { again, copy, close } : [copy, close]]).With(r => r.HorizontalAlignment = HorizontalAlignment.Right)).Margin(20, 20, 20, 20),
        };
        Dress(window);
        close.Click += (_, _) => window.Close();
        again.Click += (_, _) =>
        {
            window.Close();
            Restart();
        };
        copy.Click += async (_, _) =>
        {
            if (window.Clipboard is not null) await window.Clipboard.SetTextAsync(details);
        };
        window.Closed += (_, _) => _troubleShown = false;
        window.ShowDialog(this);
    }

    /// <summary>A small window that tells one thing, with the buttons that answer it. Whoever asks shows it.</summary>
    internal Window Dialog(string title, Control body, params Button[] buttons)
    {
        var window = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = Ui.Column(18, body, Ui.Row(8, [.. buttons]).With(r => r.HorizontalAlignment = HorizontalAlignment.Right)).Margin(20, 18, 20, 18),
        };
        Dress(window);
        return window;
    }

    internal Task<bool> Confirm(string title, string text, string yes = "OK")
    {
        var result = new TaskCompletionSource<bool>();
        var ok = Ui.Btn(yes, classes: "accent");
        var cancel = Ui.Btn("Cancel");
        var window = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = Ui.Column(18, Ui.Text(text), Ui.Row(8, ok, cancel).With(r => r.HorizontalAlignment = HorizontalAlignment.Right)).Margin(20, 20, 20, 20),
        };
        Dress(window);
        ok.Click += (_, _) =>
        {
            result.TrySetResult(true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Closed += (_, _) => result.TrySetResult(false);
        window.ShowDialog(this);
        return result.Task;
    }

    // ---- adding mods and plugins

    /// <param name="from">where the files were downloaded from, when they came from an address</param>
    /// <param name="agreed">ids of plugins the player has already said yes to</param>
    /// <param name="items">the same files, as the address told of them</param>
    internal async Task AddFiles(IEnumerable<string> paths, Found? from = null, IReadOnlySet<string>? agreed = null, IReadOnlyList<Offered>? items = null)
    {
        var messages = new List<string>();
        var bad = false;
        string? key = null;
        string? modId = null;
        var pluginAdded = false;
        var plugins = new List<string>();
        var declined = new HashSet<string>();
        FromAddress.Landing? place = null;      // where a zip is made into a mod
        foreach (var given in paths)
        {
            var path = given;
            try
            {
                if (ForeignZip.Is(path))
                {
                    if (await ImportZip(path, items?.FirstOrDefault(i => i.File == given), place ??= new(_manager.DownloadsDir)) is not { } imported) continue;
                    path = imported;
                }
                // a plugin is a program: it is asked about, also when it comes in a zip between mods
                async Task<bool> AskPlugin(PluginInfo plugin)
                {
                    if (agreed?.Contains(plugin.Id) == true) return true;
                    var by = plugin.Authors.Count > 0 ? " by " + string.Join(", ", plugin.Authors) : "";
                    return await Confirm("Add a plugin?",
                        $"{plugin.Label}{by} is a plugin for {plugin.Game.Name}.\n\nA mod is only a list of file changes. A plugin is a program: it runs inside the manager and can do anything you can do on this PC. Add it only if you know who made it.\n\n{_manager.SignedLine("plugin", plugin.Id, "", plugin.Signatures.Keys)}",
                        "Add plugin");
                }
                await foreach (var result in _manager.AddAsking(path, AskPlugin, AskSigner, declined))
                {
                    messages.Add(result.Message);
                    key = result.GameKey;
                    modId = result.ModId ?? modId;
                    pluginAdded |= result.Plugin is not null;
                    if (from is not null && _manager.RememberSource(result, from.Again) is { } once) messages[^1] += " " + once;
                    if (result.Plugin is { } added)
                    {
                        if (_manager.PluginOff(added.Id)) continue;
                        // a newer build of a plugin that is running takes its place at once, unless the old one is in the middle of something
                        if (_plugins.Waiting(added.Id) is null) continue;
                        if (_plugins.Busy(added.Id)) messages[^1] += " The old one is in the middle of something: reload it on its page when it is done.";
                        else
                        {
                            plugins.Add(added.Id);
                            messages[^1] += " It is running now.";
                        }
                    }
                }
            }
            catch (GdimmException e)
            {
                messages.Add(e.Message);
                bad = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                messages.Add($"{Path.GetFileName(path)}: {e.Message}");
                bad = true;
            }
        }
        place?.Dispose();
        if (messages.Count == 0) return;
        _manager.Refresh();
        foreach (var id in plugins) ReloadPlugin(id, say: false);
        if (pluginAdded) _plugins.Reload();
        if (key is not null) _gameKey = key;
        if (modId is not null) (_sel, _selPlugin) = (modId, null);
        LoadGame();
        _downloads.RemoveAll(d => d.Item is { } a && a.Kind == "mod" && _manager.Library().Any(p => p.Manifest.Id == a.Id && p.Manifest.Version >= a.Version));
        // what was added, or why not, is said on the page the player ends up on: in the bar under it, which can be closed
        Go(modId is not null ? "mods" : _page, new(string.Join("\n", messages), bad, bad ? "Not added" : "Added"));
        Say(messages[^1]);
    }

    /// <summary>A file that isn't signed as the earlier versions were. The button that adds it is not the one that is offered first.</summary>
    async Task<bool> AskSigner(OtherSigner other)
    {
        var add = Ui.Btn("Add it anyway");
        var cancel = Ui.Btn("Don't add it", classes: "accent");
        var body = Ui.Column(12, Ui.Text(other.Question));
        if (other.Kind == "plugin") body.Children.Add(Ui.Note("warn", Ui.Text(FromAddress.Warning)));
        var window = Dialog(other.Title, body, add, cancel);
        var yes = false;
        add.Click += (_, _) =>
        {
            yes = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Opened += (_, _) => cancel.Focus();
        await window.ShowDialog(this);
        return yes;
    }

    internal async Task PickFiles()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add mods",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Mods and plugins (.gdimod, .gdiplugin, .zip)") { Patterns = ["*.gdimod", "*.gdiplugin", "*.zip"] }, FilePickerFileTypes.All],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await AddFiles(paths);
    }

    // ---- the game: applying, starting, saying where it is

    /// <summary>Makes the game match the player's choices. The bar under the page shows how far it is, and then what was done.</summary>
    async Task Apply(bool thenPlay = false)
    {
        if (_game?.Context is null || _applying) return;
        var game = _game;
        var key = game.Game.Key;
        _notice = null;
        Plan plan;
        try
        {
            _manager.CatchUp();      // what the command line changed meanwhile (a hold that was lifted, a ranking) counts
            plan = _manager.Plan(game);
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
            LoadGame();
            RefreshMods();
            return;
        }
        if (!plan.CanApply || plan.NothingToDo)
        {
            LoadGame();
            RefreshMods();
            return;
        }
        var before = _manager.State(plan.Context).Applied;
        var done = false;
        _applying = true;
        RefreshMods();
        try
        {
            try
            {
                await Task.Run(() => _manager.Apply(plan, step => Dispatcher.UIThread.Post(() =>
                {
                    if (_barStep is not null) _barStep.Text = step;
                    Say("Applying…  " + step);
                }), holdsLater: true));
            }
            catch (GdimmException)
            {
                _manager.RememberHolds(plan, failed: true);
                throw;
            }
            _manager.RememberHolds(plan);      // here and not in Apply: the settings are changed on this thread only
            var applied = _manager.State(plan.Context).Applied;
            var without = applied.Count > 0 ? "" : _manager.WithoutMods(game, held: plan.Held.Count > 0);
            var said = applied.Count == 0 ? without : $"Applied {applied.Count} mod{(applied.Count == 1 ? "" : "s")} to {game.Game.Name}.";
            // what a mod has to say once it is in the game stays longer than a plain "done"
            var hints = _manager.FirstWords(_manager.Game(key), before).ToList();
            if (plan.NotUpdated.Count > 0) hints.Add($"Not put in, because the one in the game was changed since: {string.Join(", ", plan.NotUpdated.Select(f => f.Replace("{game}/", "", StringComparison.Ordinal)))}. The newer version of a file like that stays out.");
            hints.AddRange(plan.NotTakenOut.Select(s => s + "."));
            _notice = new(hints.Count > 0 ? string.Join("\n", hints)
                : applied.Count == 0 ? without : $"{applied.Count} mod{(applied.Count == 1 ? " is" : "s are")} in the game. The game matches your choices.", false, "Applied");
            _noticeTimer.Stop();
            _noticeTimer.Interval = TimeSpan.FromSeconds(hints.Count > 0 || without.Length > BarHolds ? 15 : 4);
            _noticeTimer.Start();
            Say(said);
            done = true;
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        finally
        {
            _applying = false;
        }
        LoadGame();
        RefreshMods();
        if (done && thenPlay) Play(_manager.Game(key));
    }

    /// <summary>In place of Play for a game of a pretend Steam's: it says why it starts nothing.</summary>
    Button NoPlay(string classes) => Ui.Btn("Play", "play", classes, () => Say(Pretend.NoPlay), Pretend.NoPlay, fill: true).With(b => b.Opacity = 0.5);

    /// <param name="planned">how the mods want it started once they are applied</param>
    bool CanPlay(GameInfo game, Launch? planned = null) =>
        Manager.PlayAddress(game) is not null || (planned ?? _manager.LaunchOf(game)) is { Any: true } launch && (launch.Direct || Pretend.Steam is null || Pretend.SteamProgram is not null);

    void Play(GameInfo game)
    {
        if (_manager.LaunchOf(game) is { Any: true } launch)
        {
            try
            {
                launch.Start();
                Say(launch.Direct ? $"Started {game.Game.Name}." : $"Asked Steam to start {game.Game.Name}.");
            }
            catch (GdimmException e)
            {
                _notice = new(e.Message, true);
                RenderBar();
            }
            return;
        }
        if (Manager.PlayAddress(game) is not { } address) return;
        if (OpenAddress(address)) Say($"Asked Steam to start {game.Game.Name}.");
    }

    internal void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Say(e.Message);
        }
    }

    async Task ChooseGameFolder(GameInfo game)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The folder {game.Game.Name} is installed in ({string.Join(" or ", game.Game.Probe)} is in it)" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
        Change(() => _manager.SetChosenDir(game.Game, dir), game);
    }

    async Task ChoosePrefix(GameInfo game)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The Wine or Proton prefix {game.Game.Name} runs in (the folder with drive_c and user.reg in it)" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
        Change(() => _manager.SetChosenPrefix(game.Game, dir), game);
    }

    void Change(Action change, GameInfo game)
    {
        try
        {
            change();
            _notice = null;
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
            _gameKey = game.Game.Key;
            _page = "mods";
        }
        LoadGame();
        Render();
    }

    /// <summary>What can be done about where a game is.</summary>
    IEnumerable<(string Label, string? Icon, Action Do)> WhereActions(GameInfo game)
    {
        yield return (game.Context is null ? "Select folder" : "Change game folder", "folder", async () => await ChooseGameFolder(game));
        if (_manager.ChosenDir(game.Game.Key) is not null && game.Game.SteamAppId is not null)
            yield return ("Find it through Steam again", null, () => Change(() => _manager.SetChosenDir(game.Game, null), game));
        if (!OperatingSystem.IsWindows() && game.Context is { Platform: "proton" })
            yield return (game.Context.PrefixDir is null ? "Select Wine prefix" : "Change Wine prefix", null, async () => await ChoosePrefix(game));
    }

    /// <summary>The same as buttons: for the page of a game that wasn't found, and the advanced details.</summary>
    IEnumerable<Control> WhereButtons(GameInfo game) => WhereActions(game).Select(a => Ui.Btn(a.Label, a.Icon, click: a.Do));

    // ---- updates

    void ScanDownloads()
    {
        if (!Directory.Exists(_manager.DownloadsDir)) return;
        foreach (var file in Directory.EnumerateFiles(_manager.DownloadsDir))
        {
            if (!file.EndsWith(ManagerInfo.PackageExtension, StringComparison.OrdinalIgnoreCase) && !file.EndsWith(ManagerInfo.PluginExtension, StringComparison.OrdinalIgnoreCase)) continue;
            if (_downloads.All(d => d.File != file)) _downloads.Add(new DownloadItem { File = file, State = "ready", Total = new FileInfo(file).Length });
        }
    }

    internal async Task CheckUpdates(bool quiet = false)
    {
        if (!quiet) Say("Looking for newer versions…");
        var (found, problems) = await Updates.Check(_manager.NewestOfEach(), _manager.Plugins(), _manager.SourceOf, _manager.AsksThunderstore);
        _downloads.RemoveAll(d => d.State is "available" or "failed");
        foreach (var announced in found)
        {
            var item = announced with { GameKey = _manager.Canon(announced.GameKey) };
            if (_downloads.Any(d => d.Item is { } a && a.Kind == item.Kind && a.Id == item.Id && a.Version.Equals(item.Version))) continue;
            if (_downloads.Any(d => d.File is not null && Path.GetFileName(d.File) == item.FileName)) continue;      // already here, waiting to be installed
            _downloads.Add(new DownloadItem { Item = item, Total = item.Size });
        }
        if (!quiet || found.Count > 0)
            Say(found.Count == 0 ? (problems.Count > 0 ? problems[0] : "Nothing newer than what you have.") : $"{found.Count} newer version{(found.Count == 1 ? "" : "s")} found. See Downloads.");
        if (!quiet && problems.Count > 0 && _page == "downloads") _notice = new(string.Join("\n", problems), true);
        Render();
    }

    internal async Task Download(DownloadItem download)
    {
        if (download.Item is not { } item || download.State == "running") return;
        if (item.ImportFrom is { } address)
        {
            // it is no package yet: it is looked at again, as the first time
            if (_fromStop is not null) return;
            _fromText = address;
            await AddFromAddress();
            return;
        }
        download.State = "running";
        download.Error = null;
        download.Cancel = new CancellationTokenSource();
        Render();
        var last = DateTime.MinValue;
        try
        {
            download.File = await Task.Run(() => Updates.Download(item, _manager.DownloadsDir, (done, total) =>
            {
                download.Done = done;
                download.Total = total;
                if ((DateTime.UtcNow - last).TotalMilliseconds < 150 && done < total) return;
                last = DateTime.UtcNow;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_page == "downloads") Render();
                });
            }, download.Cancel.Token, _manager.Canon));
            download.State = "ready";
            Say($"{download.Name} is here. Install it from Downloads.");
        }
        catch (OperationCanceledException)
        {
            download.State = "available";
            download.Done = 0;
        }
        catch (GdimmException e)
        {
            download.State = "failed";
            download.Error = e.Message;
        }
        Render();
    }

    internal async Task Install(DownloadItem download)
    {
        if (download.File is null) return;
        var file = download.File;
        _downloads.Remove(download);
        await AddFiles([file]);
        if (_notice is { Bad: true })
        {
            _downloads.Add(download);      // it wasn't added: keep the file, the reason is on the page
        }
        else
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
        Render();
    }
}
