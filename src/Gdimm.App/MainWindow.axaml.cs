using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

public sealed class GameItem(GameInfo info)
{
    public GameInfo Info { get; } = info;
    public string Label => Info.Context is null ? Info.Game.Name + "  (not found)" : Info.Game.Name;
}

public sealed class Line(string text, bool bad = false)
{
    public string Text { get; } = text;
    public bool Bad { get; } = bad;
}

public partial class MainWindow : Window
{
    readonly Manager _manager = null!;
    GameInfo? _game;
    Plan? _plan;
    bool _busy;
    string? _notice;
    bool _noticeBad;
    readonly List<ModCard> _cards = [];
    string? _expanded;          // the id of the mod whose card is open
    IGameModule? _module;
    int _page;                  // 0 Mods, 1 the game's module

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        VersionText.Text = "Mod Manager " + ManagerInfo.Version;
        try
        {
            _manager = new Manager();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            EmptyMessage.Text = "GDIMM can't use its own folder: " + e.Message;
            AddButton.IsEnabled = false;
            BottomBar.IsVisible = false;
            return;
        }
        foreach (var module in Modules.All) _manager.RegisterGame(module.Game);

        GamesList.SelectionChanged += (_, _) =>
        {
            if (GamesList.SelectedItem is GameItem item && item.Info.Game.Key != _game?.Game.Key) ShowGame(item.Info.Game.Key);
        };
        PageTabs.SelectionChanged += (_, _) =>
        {
            if (PageTabs.SelectedIndex >= 0 && PageTabs.SelectedIndex != _page) ShowPage(PageTabs.SelectedIndex);
        };
        AddButton.Click += async (_, _) => await PickMods();
        ApplyButton.Click += async (_, _) => await Apply(allOff: false);
        AllOffButton.Click += async (_, _) => await Apply(allOff: true);
        CopyButton.Click += async (_, _) => await CopyReport();
        CompareButton.Click += (_, _) => ShowCompare();
        GameMenuButton.Click += (_, _) => ShowGameMenu();
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 }) AddMods(paths);
        });

        var files = args.Where(a => !a.StartsWith('-')).ToList();
        if (files.Count > 0) AddMods(files);
        else Reload(Environment.GetEnvironmentVariable("GDIMM_SHOW_GAME"));
    }

    internal Manager Manager => _manager;
    internal GameInfo? Game => _game;
    internal IReadOnlyList<ModCard> Cards => _cards;
    /// <summary>Which section of an open mod shows: 0 Information, 1 Settings, 2 What changes. Kept while going from mod to mod.</summary>
    internal int Section { get; set; }

    // ---- the games across the top

    void Reload(string? selectKey)
    {
        _manager.Refresh();
        var games = _manager.Games().Select(g => new GameItem(g)).ToList();
        GamesList.ItemsSource = games;
        EmptyState.IsVisible = games.Count == 0;
        GameView.IsVisible = BottomBar.IsVisible = games.Count > 0;
        if (_manager.LibraryProblems.Count > 0) Notice(string.Join("\n", _manager.LibraryProblems), bad: true);
        if (games.Count == 0)
        {
            _game = null;
            EmptyMessage.Text = _notice ?? "";
            return;
        }
        var wanted = games.FirstOrDefault(g => g.Info.Game.Key == selectKey || g.Info.Game.Name == selectKey)
                     ?? games.FirstOrDefault(g => g.Info.Game.Key == _game?.Game.Key) ?? games[0];
        _game = null;
        GamesList.SelectedItem = wanted;
        if (_game is null) ShowGame(wanted.Info.Game.Key);
    }

    void Notice(string text, bool bad = false)
    {
        _notice = text;
        _noticeBad = bad;
    }

    // ---- one game

    void ShowGame(string key)
    {
        var sameGame = _game?.Game.Key == key;
        try
        {
            _game = _manager.Game(key);
        }
        catch (GdimmException e)
        {
            Notice(e.Message, bad: true);
            ShowPlan();
            return;
        }
        GameName.Text = _game.Game.Name;
        GamePath.Text = _game.Context is { } ctx
            ? ctx.GameDir + (ctx.Platform == "proton" ? "   ·   Windows game on Linux" : ctx.Platform == "linux" ? "   ·   Linux version" : "") +
              (ctx.BuildId is { Length: > 0 } build ? "   ·   build " + build : "")
            : "Not found on this PC";

        _module = Modules.All.FirstOrDefault(m => m.Game.Key == key);
        var mods = _manager.Mods(_game);
        if (!sameGame)
        {
            _page = _module is not null && mods.Count == 0 ? 1 : 0;
            ModuleHost.Content = null;
        }
        PageTabs.IsVisible = _module is not null;
        if (_module is not null)
        {
            PageTabs.ItemsSource = new[] { "Mods", _module.Title };
            PageTabs.SelectedIndex = _page;
        }

        if (_expanded is null || mods.All(m => m.Id != _expanded)) _expanded = mods.Count == 1 ? mods[0].Id : null;
        _cards.Clear();
        ModsPanel.Children.Clear();
        foreach (var mod in mods)
        {
            var card = new ModCard(this, mod);
            _cards.Add(card);
            ModsPanel.Children.Add(card);
        }
        if (mods.Count == 0)
            ModsPanel.Children.Add(Ui.Card(Ui.Text(_module is null ? "No mods for this game in your list." : $"No mod files for this game yet. Its tools are under “{_module.Title}”.", "dim")));
        ShowPage(_page);
        RefreshPlan();
    }

    void ShowPage(int page)
    {
        _page = page;
        var module = page == 1 && _module is not null && _game?.Context is not null;
        ModsScroll.IsVisible = !module;
        ModuleScroll.IsVisible = module;
        ApplyButton.IsVisible = AllOffButton.IsVisible = !module;
        if (module && ModuleHost.Content is null)
        {
            try
            {
                ModuleHost.Content = _module!.CreatePage(_game!.Context!, this, (text, bad) =>
                {
                    Notice(text, bad);
                    ShowPlan();
                });
            }
            catch (Exception e)
            {
                ModuleHost.Content = Ui.Card(Ui.Text($"{_module!.Title} couldn't start: {e.Message}", "problem"));
            }
        }
        ShowPlan();
    }

    internal void Toggled(ModCard card, bool on)
    {
        if (_game is null) return;
        _notice = null;
        if (on)
        {
            // what the mod needs is switched on with it
            var also = _manager.EnableWithRequirements(_game.Game.Key, card.Info.Id);
            var others = _cards.Where(c => also.Contains(c.Info.Id)).ToList();
            foreach (var other in others) other.SetEnabledQuietly(true);
            if (others.Count > 0) Notice($"{card.Info.Manifest.Name} needs {string.Join(" and ", others.Select(c => c.Info.Manifest.Name))}, so that is switched on too.");
        }
        else _manager.SetEnabled(_game.Game.Key, card.Info.Id, false);
        RefreshPlan();
    }

    internal void Expand(ModCard card)
    {
        _expanded = _expanded == card.Info.Id ? null : card.Info.Id;
        foreach (var c in _cards) c.ShowBody();
    }

    internal bool IsExpanded(ModCard card) => _expanded == card.Info.Id;

    /// <summary>A setting of a mod was changed: its line and the plan follow; the editor the player is in stays as it is.</summary>
    internal void SettingChanged(string modId, string? problem)
    {
        if (problem is null) _notice = null;
        else Notice(problem, bad: true);
        if (_game is null) return;
        var fresh = _manager.Mods(_game).FirstOrDefault(m => m.Id == modId);
        if (fresh is not null) _cards.FirstOrDefault(c => c.Info.Id == modId)?.Refresh(fresh);
        RefreshPlan();
    }

    internal void RemoveMod(ModInfo mod)
    {
        if (_game is null) return;
        try
        {
            _manager.Remove(_game.Game.Key, mod.Id);
            Notice($"{mod.Manifest.Name} was removed from the list.");
            Reload(_game.Game.Key);
        }
        catch (GdimmException e)
        {
            Notice(e.Message, bad: true);
            ShowPlan();
        }
    }

    void RefreshPlan()
    {
        _plan = null;
        if (_game?.Context is not null)
        {
            try
            {
                _plan = _manager.Plan(_game);
            }
            catch (GdimmException e)
            {
                Notice(e.Message, bad: true);
            }
        }
        ShowPlan();
    }

    void ShowPlan()
    {
        var lines = new List<Line>();
        if (_notice is not null) lines.Add(new Line(_notice, _noticeBad));
        foreach (var card in _cards) card.SetProblem(null);
        if (_game is not null && _game.Context is null) lines.Add(new Line(_game.WhyNot + "  (“Change…” under the game's name)", true));
        var modsPage = _page == 0 || _module is null;
        if (_plan is not null && modsPage)
        {
            foreach (var problem in _plan.Blocking)
            {
                lines.Add(new Line(problem.Message, true));
                foreach (var card in _cards.Where(c => problem.ModIds.Contains(c.Info.Id))) card.SetProblem("can't be used like this (see below)");
            }
            foreach (var warning in _plan.Warnings) lines.Add(new Line(warning.Message));
            foreach (var note in _plan.Notes) lines.Add(new Line(note));
        }
        ProblemList.ItemsSource = lines;
        var pending = modsPage && _plan is { CanApply: true, NothingToDo: false };
        SummaryText.Text = !modsPage || _plan is null || !_plan.CanApply || _cards.Count == 0 ? "" : _plan.Summary();
        SummaryText.IsVisible = SummaryText.Text.Length > 0;
        ChangeList.ItemsSource = pending ? _plan!.Changes.Select(c => new Line(c.ToString())).ToList() : null;
        ChangesScroll.IsVisible = pending && _plan!.Changes.Count > 0;
        ApplyButton.IsEnabled = pending && !_busy;

        var applied = _game?.Context is { } ctx ? _manager.State(ctx).Applied : [];
        FingerprintText.Text = Fingerprint.Of(applied);
        AllOffButton.IsEnabled = !_busy && _game?.Context is not null && (applied.Count > 0 || _cards.Any(c => c.Enabled));
        CopyButton.IsEnabled = CompareButton.IsEnabled = _game?.Context is not null;
    }

    async Task Apply(bool allOff)
    {
        if (_game?.Context is null || _busy) return;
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
            Notice(e.Message, bad: true);
            ShowGame(key);
            return;
        }
        if (!plan.CanApply)
        {
            ShowGame(key);
            return;
        }
        var before = _manager.State(plan.Context).Applied.Select(a => a.Id).ToHashSet();
        _busy = true;
        ApplyButton.IsEnabled = AllOffButton.IsEnabled = false;
        SummaryText.IsVisible = true;
        SummaryText.Text = "Working…";
        try
        {
            await Task.Run(() => _manager.Apply(plan, step => Dispatcher.UIThread.Post(() => SummaryText.Text = "Working…  " + step)));
            var applied = _manager.State(plan.Context).Applied;
            var done = applied.Count == 0 ? $"{_game.Game.Name} is the normal game again." : "Done. Start the game as usual.";
            var hints = _manager.Mods(_manager.Game(key)).Where(m => m.Applied is not null && !before.Contains(m.Id) && m.Manifest.AfterInstall is not null)
                .Select(m => $"{m.Manifest.Name}: {m.Manifest.AfterInstall}");
            Notice(string.Join("\n", new[] { done }.Concat(hints)));
        }
        catch (GdimmException e)
        {
            Notice(e.Message, bad: true);
        }
        finally
        {
            _busy = false;
        }
        ShowGame(key);
    }

    // ---- adding mods, saying where a game is

    void AddMods(IEnumerable<string> paths)
    {
        var messages = new List<string>();
        var bad = false;
        string? key = null;
        string? modId = null;
        foreach (var path in paths)
        {
            try
            {
                foreach (var result in _manager.Add(path))
                {
                    messages.Add(result.Message);
                    key = result.Package.Manifest.Game.Key;
                    modId = result.Package.Manifest.Id;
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
        Notice(string.Join("\n", messages), bad);
        if (modId is not null) _expanded = modId;
        _page = 0;
        Reload(key);
        ShowPlan();
    }

    async Task PickMods()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add mods",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Mods (.gdimod, or a zip of them)") { Patterns = ["*.gdimod", "*.zip"] }, FilePickerFileTypes.All],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) AddMods(paths);
    }

    void ShowGameMenu()
    {
        if (_game is null) return;
        var game = _game;
        var items = new List<MenuItem>();
        MenuItem Item(string header, Func<Task> action)
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) => await action();
            return item;
        }
        items.Add(Item(game.Context is null ? "Choose the game's folder…" : "Change the game's folder…", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The folder {game.Game.Name} is installed in ({string.Join(" or ", game.Game.Probe)} is in it)" });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
            Try(() => _manager.SetChosenDir(game.Game, dir));
        }));
        if (_manager.ChosenDir(game.Game.Key) is not null && game.Game.SteamAppId is not null)
            items.Add(Item("Find it through Steam again", () =>
            {
                Try(() => _manager.SetChosenDir(game.Game, null));
                return Task.CompletedTask;
            }));
        if (!OperatingSystem.IsWindows() && game.Context is not { Platform: "linux" })
        {
            items.Add(Item(game.Context?.PrefixDir is null ? "Choose its Wine/Proton prefix…" : "Change its Wine/Proton prefix…", async () =>
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The Wine or Proton prefix {game.Game.Name} runs in (the folder with drive_c in it)" });
                if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
                Try(() => _manager.SetChosenPrefix(game.Game, dir));
            }));
        }
        if (game.Context is { } ctx)
        {
            items.Add(Item("Open the game's folder", () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(ctx.GameDir) { UseShellExecute = true });
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Notice(e.Message, bad: true);
                    ShowPlan();
                }
                return Task.CompletedTask;
            }));
            if (ctx.PrefixDir is not null) items.Add(new MenuItem { Header = "Prefix: " + ctx.PrefixDir, IsEnabled = false });
        }
        new MenuFlyout { ItemsSource = items }.ShowAt(GameMenuButton);

        void Try(Action change)
        {
            try
            {
                change();
                _notice = null;
            }
            catch (GdimmException e)
            {
                Notice(e.Message, bad: true);
            }
            Reload(game.Game.Key);
        }
    }

    // ---- the fingerprint

    async Task CopyReport()
    {
        if (_game?.Context is null || Clipboard is null) return;
        await Clipboard.SetTextAsync(_manager.Report(_game));
        Notice("Copied. Paste it into your chat; friends press Compare… and paste it there.");
        ShowPlan();
    }

    void ShowCompare()
    {
        if (_game?.Context is not { } ctx) return;
        var mine = _manager.State(ctx).Applied;
        var input = new TextBox { AcceptsReturn = true, Height = 150, Watermark = "Paste here what your friend got from “Copy”", TextWrapping = TextWrapping.NoWrap };
        var result = new StackPanel { Spacing = 4 };
        var window = new Window
        {
            Title = "Compare with a friend", Width = 640, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12,
                Children =
                {
                    Ui.Text($"Your fingerprint for {_game.Game.Name}:  {Fingerprint.Of(mine)}"),
                    input,
                    new ScrollViewer { Content = result, MaxHeight = 200 },
                },
            },
        };
        input.TextChanged += (_, _) =>
        {
            result.Children.Clear();
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            var theirs = Fingerprint.ParseReport(input.Text);
            if (theirs is null)
            {
                result.Children.Add(Ui.Text("That isn't what “Copy” gives. Ask your friend to press Copy in their manager and paste all of it.", "problem"));
                return;
            }
            var differences = Fingerprint.Compare(mine, theirs);
            if (differences.Count == 0)
            {
                var same = Ui.Text($"The same ({theirs.Fingerprint}). You have the same mods.", "good");
                same.FontWeight = FontWeight.SemiBold;
                result.Children.Add(same);
                return;
            }
            result.Children.Add(new TextBlock { Text = $"Different: theirs is {theirs.Fingerprint}.", FontWeight = FontWeight.SemiBold });
            foreach (var difference in differences) result.Children.Add(Ui.Text("•  " + difference));
        };
        window.ShowDialog(this);
    }
}
