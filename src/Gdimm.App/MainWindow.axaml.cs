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

/// <summary>
/// The window: a list of pages and games at the left, the page at the right, one status line at the bottom.
/// The pages themselves are in the Pages*.cs files; this file holds what they share.
/// </summary>
public partial class MainWindow : Window
{
    readonly Manager _manager = null!;
    readonly PluginRuntime _plugins = null!;

    // where the player is
    string _page = "library";            // library, mods, reader, config, downloads, options, plugin
    string? _gameKey;
    string? _sel;                        // the selected mod's id
    string _filter = "all";
    string _query = "";
    bool _adv;
    string _fpCompare = "";
    string? _docMod;
    int _docIndex;
    bool _docSource;
    string _docQuery = "";
    string? _cfgMod;
    bool _cfgFile;
    string? _pluginId;
    int _pluginPage;

    // the current game, worked out again after every change
    GameInfo? _game;
    IReadOnlyList<ModInfo> _mods = [];
    Plan? _plan;
    bool _applying;
    (string Text, bool Bad)? _notice;

    readonly List<DownloadItem> _downloads = [];
    string? _said;
    readonly DispatcherTimer _sayTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        // a pretend Steam library is in use (scripts/sandbox.sh): say so, or real games seem to have gone missing
        _pretendSteam = Environment.GetEnvironmentVariable("GDIMM_STEAM_ROOTS") is { Length: > 0 } roots ? roots : null;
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
        Activated += (_, _) => CheckProgramFile();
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

        SizeChanged += (_, _) => Fit();
        MainScroll.SizeChanged += (_, _) => Fit();
        ScanDownloads();
        var games = _manager.Games();
        _gameKey = games.FirstOrDefault(g => g.Game.Name == Environment.GetEnvironmentVariable("GDIMM_SHOW_GAME"))?.Game.Key ?? games.FirstOrDefault()?.Game.Key;
        LoadGame();
        if (Environment.GetEnvironmentVariable("GDIMM_SHOW_PAGE") is { Length: > 0 } page) _page = page;
        if (_page == "plugin" && _game is not null) _pluginId = _plugins.PagesFor(_game).Select(p => p.Plugin.Id).FirstOrDefault();
        var files = args.Where(a => !a.StartsWith('-')).ToList();
        Render();
        if (files.Count > 0) Dispatcher.UIThread.Post(async () => await AddFiles(files));
        else if (_manager.Option("check_updates", "true") == "true") Dispatcher.UIThread.Post(async () => await CheckUpdates(quiet: true));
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
    internal void Dress(Window window) => SystemText.ApplyTo(window, _manager.Option("text", "system"));

    // ---- the current game

    /// <summary>Reads the current game again: what is in the list, what is in the game, and what Apply would do.</summary>
    void LoadGame()
    {
        _game = null;
        _mods = [];
        _plan = null;
        var games = _manager.Games();
        if (games.Count == 0)
        {
            _gameKey = null;
            return;
        }
        _game = games.FirstOrDefault(g => g.Game.Key == _gameKey) ?? games[0];
        _gameKey = _game.Game.Key;
        try
        {
            _mods = _manager.Mods(_game);
            if (_game.Context is not null) _plan = _manager.Plan(_game);
        }
        catch (GdimmException e)
        {
            _notice = (e.Message, true);
        }
        if (_sel is null || _mods.All(m => m.Id != _sel)) _sel = _mods.FirstOrDefault()?.Id;
    }

    bool Pending => _plan is { CanApply: true, NothingToDo: false };
    string? ProblemOf(string modId) => _plan?.Blocking.FirstOrDefault(p => p.ModIds.Contains(modId))?.Message;
    IReadOnlyList<AppliedMod> AppliedNow => _game?.Context is { } ctx ? _manager.State(ctx).Applied : [];
    Available? UpdateFor(string modId) => _downloads.FirstOrDefault(d => d.Item is { Kind: "mod" } a && a.Id == modId && a.GameKey == _gameKey && d.State != "failed")?.Item;

    void PickGame(string key, string page = "mods")
    {
        if (key != _gameKey)
        {
            _gameKey = key;
            _sel = null;
            _query = "";
            _filter = "all";
            _fpCompare = "";
            _notice = null;
            LoadGame();
        }
        Go(page);
    }

    // ---- going from page to page

    void Go(string page)
    {
        var changed = page != _page;
        _page = page;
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
        MainHost.MaxWidth = _page is "library" or "mods" ? double.PositiveInfinity : ReadingWidth;
        _fit = null;
        MainHost.Content = _page switch
        {
            "mods" => PageMods(),
            "reader" => PageReader(),
            "config" => PageModSettings(),
            "downloads" => PageDownloads(),
            "options" => PageOptions(),
            "plugin" => PagePlugin(),
            _ => PageLibrary(),
        };
        Fit();
        Dispatcher.UIThread.Post(() => MainScroll.Offset = offset, DispatcherPriority.Loaded);
        RenderStatus();
    }

    // ---- the window's size

    const double ReadingWidth = 1200;
    const double NavWide = 240, NavNarrow = 52;
    bool _navNarrow;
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
        // before the window is on screen nothing has a size yet: go by the one it is going to have
        var room = MainScroll.Bounds.Width > 0 ? MainScroll.Bounds.Width : Width - NavWide;
        _fit?.Invoke(Math.Max(0, room - MainHost.Margin.Left - MainHost.Margin.Right));
    }

    void RenderNav()
    {
        NavTop.Children.Clear();
        NavBottom.Children.Clear();
        Button Item(string label, Control icon, bool current, Action click, Control? extra = null, double indent = 0)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3,Auto,*,Auto") };      // the mark has its place always: nothing moves when it shows
            var mark = new Border { IsVisible = current };
            mark.Classes.Add("mark");
            grid.Children.Add(mark);
            // line icons are 16 wide and the games' icons 20: both stand in the middle of the same place
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var place = new Panel { Width = 20, Children = { icon }, Margin = new Thickness(_navNarrow ? 8 : 4 + indent, 0, 12, 0) };
            Grid.SetColumn(place, 1);
            grid.Children.Add(place);
            var text = Ui.Text(label, wrap: false);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.IsVisible = !_navNarrow;
            Grid.SetColumn(text, 2);
            grid.Children.Add(text);
            if (extra is not null && !_navNarrow)
            {
                extra.Margin = new Thickness(6, 0, 10, 0);
                extra.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(extra, 3);
                grid.Children.Add(extra);
            }
            var button = new Button { Content = grid };
            button.Classes.Add("nav");
            if (current) button.Classes.Add("current");
            ToolTip.SetTip(button, label);
            button.Click += (_, _) => click();
            return button;
        }

        var waiting = _downloads.Count(d => d.State is "available" or "running" or "ready");
        Border? badge = null;
        if (waiting > 0)
        {
            badge = new Border { Child = new TextBlock { Text = waiting.ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            badge.Classes.Add("badge");
        }
        NavTop.Children.Add(Item("Library", Ui.Icon("grid"), _page == "library", () => Go("library")));
        NavTop.Children.Add(Item("Mods", Ui.Icon("box"), _page is "mods" or "reader" or "config", () => Go("mods")));
        NavTop.Children.Add(Item("Downloads", Ui.Icon("down"), _page == "downloads", () => Go("downloads"), badge));

        var games = _manager.Games();
        if (games.Count > 0)
        {
            NavTop.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4) }.With(b => b.Classes.Add("line")));
            if (!_navNarrow) NavTop.Children.Add(Ui.Text("Games", "cap").Margin(12, 10, 12, 4));
        }
        foreach (var game in games)
        {
            var key = game.Game.Key;
            NavTop.Children.Add(Item(game.Game.Name, IconOf(game.Game.Name, _manager.ArtInUse(key, ArtKind.Icon), 20), false, () => PickGame(key)));
            if (key != _gameKey) continue;
            // the pages its plugins bring, under the game they are for
            foreach (var (plugin, index, page) in _plugins.PagesFor(game))
            {
                var id = plugin.Id;
                NavTop.Children.Add(Item(page.Title, Ui.Icon("plug"), _page == "plugin" && _pluginId == id && _pluginPage == index, () =>
                {
                    _pluginId = id;
                    _pluginPage = index;
                    Go("plugin");
                }, indent: 18));
            }
        }
        NavBottom.Children.Add(Item("Settings", Ui.Icon("gear"), _page == "options", () => Go("options")));
    }

    void RenderStatus()
    {
        if (_said is not null) StatusLeft.Text = _said;
        else if (_game is null) StatusLeft.Text = "No mods yet";
        else
        {
            var on = _mods.Count(m => m.Enabled);
            var state = _game.Context is null ? "Game not found" : _applying ? "Applying…" : _plan is { CanApply: false } ? "Can't apply as it is" : Pending ? "Changes not applied" : "Applied";
            StatusLeft.Text = $"{_game.Game.Name}: {on} of {_mods.Count} mods on · {state} · {Fingerprint.MultiplayerLabel} {Fingerprint.Of(AppliedNow)}";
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
        if (TopNotice.IsVisible || !ProgramFile.Replaced) return;
        var text = Ui.Column(0,
            Ui.Text("The manager was replaced by another version while this window was open.", "b"),
            Ui.Text(ProgramFile.CanRestart ? "Start it again to use the new one. Until then, parts of this window can fail." : "Close this window and open the manager again. Until then, parts of this window can fail.", "cap"));
        TopNotice.Content = ProgramFile.CanRestart ? Ui.Info("warn", "warn", text, Ui.Btn("Start again", classes: "accent", click: Restart)) : Ui.Info("warn", "warn", text);
        TopNotice.IsVisible = true;
    }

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

    internal async Task AddFiles(IEnumerable<string> paths)
    {
        var messages = new List<string>();
        var bad = false;
        string? key = null;
        string? modId = null;
        var pluginAdded = false;
        foreach (var path in paths)
        {
            try
            {
                // a plugin is a program: it is asked about, also when it comes in a zip between mods
                var declined = new HashSet<string>();
                foreach (var plugin in _manager.PluginsIn(path))
                {
                    var by = plugin.Authors.Count > 0 ? " by " + string.Join(", ", plugin.Authors) : "";
                    if (!await Confirm("Add a plugin?",
                            $"{plugin.Label}{by} is a plugin for {plugin.Game.Name}.\n\nA mod is only a list of file changes. A plugin is a program: it runs inside the manager and can do anything you can do on this PC. Add it only if you know who made it.",
                            "Add plugin")) declined.Add(plugin.Id);
                }
                foreach (var result in _manager.Add(path, declined))
                {
                    messages.Add(result.Message);
                    key = result.GameKey;
                    modId = result.ModId ?? modId;
                    pluginAdded |= result.Plugin is not null;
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
        if (messages.Count == 0) return;
        _manager.Refresh();
        if (pluginAdded) _plugins.Reload();
        if (key is not null) _gameKey = key;
        if (modId is not null) _sel = modId;
        _notice = (string.Join("\n", messages), bad);
        LoadGame();
        _downloads.RemoveAll(d => d.Item is { } a && a.Kind == "mod" && _manager.Library().Any(p => p.Manifest.Id == a.Id && p.Manifest.Version >= a.Version));
        Go(modId is not null ? "mods" : _page);
        Say(messages[^1]);
    }

    internal async Task PickFiles()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add mods",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Mods and plugins (.gdimod, .gdiplugin, or a zip of them)") { Patterns = ["*.gdimod", "*.gdiplugin", "*.zip"] }, FilePickerFileTypes.All],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await AddFiles(paths);
    }

    // ---- the game: applying, starting, saying where it is

    async Task Apply(bool allOff)
    {
        if (_game?.Context is null || _applying) return;
        var key = _game.Game.Key;
        _notice = null;
        Plan plan;
        try
        {
            if (allOff) _manager.SetEnabledIds(key, []);
            plan = _manager.Plan(_game);
        }
        catch (GdimmException e)
        {
            _notice = (e.Message, true);
            LoadGame();
            Render();
            return;
        }
        if (!plan.CanApply || plan.NothingToDo)
        {
            LoadGame();
            Render();
            return;
        }
        var before = _manager.State(plan.Context).Applied.Select(a => a.Id).ToHashSet();
        _applying = true;
        Render();
        try
        {
            await Task.Run(() => _manager.Apply(plan, step => Dispatcher.UIThread.Post(() => Say("Applying…  " + step))));
            var applied = _manager.State(plan.Context).Applied;
            var done = applied.Count == 0 ? $"{_game.Game.Name} is the normal game again." : $"Applied {applied.Count} mod{(applied.Count == 1 ? "" : "s")} to {_game.Game.Name}.";
            var hints = _manager.Mods(_manager.Game(key)).Where(m => m.Applied is not null && !before.Contains(m.Id) && m.Manifest.AfterInstall is not null)
                .Select(m => $"{m.Manifest.Name}: {m.Manifest.AfterInstall}").ToList();
            if (hints.Count > 0) _notice = (string.Join("\n", hints), false);
            Say(done);
        }
        catch (GdimmException e)
        {
            _notice = (e.Message, true);
        }
        finally
        {
            _applying = false;
        }
        LoadGame();
        Render();
    }

    void Play(GameInfo game)
    {
        if (Manager.PlayAddress(game) is not { } address) return;
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            Say($"Asked Steam to start {game.Game.Name}.");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say("Couldn't reach Steam: " + e.Message);
        }
    }

    void OpenFolder(string path)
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
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The Wine or Proton prefix {game.Game.Name} runs in (the folder with drive_c in it)" });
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
            _notice = (e.Message, true);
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
        var (found, problems) = await Updates.Check(_manager.NewestOfEach(), _manager.Plugins());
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
        if (!quiet && problems.Count > 0 && _page == "downloads") _notice = (string.Join("\n", problems), true);
        Render();
    }

    internal async Task Download(DownloadItem download)
    {
        if (download.Item is not { } item || download.State == "running") return;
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
            }, download.Cancel.Token));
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
