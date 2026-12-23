using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

public sealed class GameItem(GameInfo info)
{
    public GameInfo Info { get; } = info;
    public string Name => Info.Game.Name;
    public string Sub => Info.Context is null ? "not found on this PC" : $"{Info.ModCount} mod{(Info.ModCount == 1 ? "" : "s")}";
}

public sealed class Line(string text, bool bad = false)
{
    public string Text { get; } = text;
    public bool Bad { get; } = bad;
}

public sealed class ModItem(ModInfo info, Action<ModItem> toggled) : INotifyPropertyChanged
{
    bool _enabled = info.Enabled;
    string? _problem;
    public ModInfo Info { get; private set; } = info;

    /// <summary>The same mod after something about it changed (its settings).</summary>
    public void Refresh(ModInfo fresh)
    {
        Info = fresh;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
    }
    public string Name => Info.Manifest.Name;
    public string Version => Info.Manifest.Version.ToString();
    public string Status => _problem ?? (Info with { Enabled = _enabled }).Status;
    public bool HasProblem => _problem is not null;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            if (!_quiet) toggled(this);
        }
    }

    bool _quiet;

    /// <summary>Ticks the box without it counting as the player's click.</summary>
    public void SetEnabledQuietly(bool on)
    {
        _quiet = true;
        Enabled = on;
        _quiet = false;
    }

    public void SetProblem(string? problem)
    {
        _problem = problem;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasProblem)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window
{
    readonly Manager _manager = null!;
    GameInfo? _game;
    Plan? _plan;
    bool _busy;
    string? _notice;
    bool _noticeBad;
    List<ModItem> _mods = [];

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        VersionText.Text = "version " + ManagerInfo.Version;
        try
        {
            _manager = new Manager();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            EmptyMessage.Text = "GDIMM can't use its own folder: " + e.Message;
            AddButton.IsEnabled = false;
            return;
        }

        GamesList.SelectionChanged += (_, _) =>
        {
            if (GamesList.SelectedItem is GameItem item && item.Info.Game.Key != _game?.Game.Key) ShowGame(item.Info.Game.Key);
        };
        ModsList.SelectionChanged += (_, _) => ShowDetails();
        AddButton.Click += async (_, _) => await PickMods();
        FolderButton.Click += async (_, _) => await PickFolder();
        ApplyButton.Click += async (_, _) => await Apply(allOff: false);
        AllOffButton.Click += async (_, _) => await Apply(allOff: true);
        CopyButton.Click += async (_, _) => await CopyReport();
        CompareButton.Click += (_, _) => ShowCompare();
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 }) AddMods(paths);
        });

        var files = args.Where(a => !a.StartsWith('-')).ToList();
        if (files.Count > 0) AddMods(files);
        else Reload(null);
    }

    // ---- the list of games

    void Reload(string? selectKey)
    {
        _manager.Refresh();
        var games = _manager.Games().Select(g => new GameItem(g)).ToList();
        GamesList.ItemsSource = games;
        EmptyState.IsVisible = games.Count == 0;
        GameView.IsVisible = games.Count > 0;
        if (_manager.LibraryProblems.Count > 0) Notice(string.Join("\n", _manager.LibraryProblems), bad: true);
        if (games.Count == 0)
        {
            _game = null;
            EmptyMessage.Text = _notice ?? "";
            return;
        }
        var wanted = games.FirstOrDefault(g => g.Info.Game.Key == selectKey) ?? games.FirstOrDefault(g => g.Info.Game.Key == _game?.Game.Key) ?? games[0];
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

    void ShowGame(string key, string? selectMod = null)
    {
        try
        {
            _game = _manager.Game(key);
            selectMod ??= (ModsList.SelectedItem as ModItem)?.Info.Id;
            GameName.Text = _game.Game.Name;
            GamePath.Text = _game.Context is { } ctx
                ? ctx.GameDir + (ctx.Platform == "proton" ? "   ·   Windows game on Linux (Proton)" : ctx.Platform == "linux" ? "   ·   Linux version" : "") +
                  (ctx.BuildId is { Length: > 0 } build ? "   ·   build " + build : "")
                : _game.WhyNot;
            _mods = [.. _manager.Mods(_game).Select(m => new ModItem(m, Toggled))];
            ModsList.ItemsSource = _mods;
            ModsList.SelectedItem = _mods.FirstOrDefault(m => m.Info.Id == selectMod) ?? _mods.FirstOrDefault();
            RefreshPlan();
        }
        catch (GdimmException e)
        {
            Notice(e.Message, bad: true);
            ShowPlan();
        }
    }

    void Toggled(ModItem item)
    {
        if (_game is null) return;
        _notice = null;
        if (item.Enabled)
        {
            // what the mod needs is switched on with it
            var also = _manager.EnableWithRequirements(_game.Game.Key, item.Info.Id);
            foreach (var other in _mods.Where(m => also.Contains(m.Info.Id))) other.SetEnabledQuietly(true);
            if (also.Count > 0) Notice($"{item.Name} needs {string.Join(" and ", _mods.Where(m => also.Contains(m.Info.Id)).Select(m => m.Name))}, so that is switched on too.");
        }
        else _manager.SetEnabled(_game.Game.Key, item.Info.Id, false);
        RefreshPlan();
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
        foreach (var mod in _mods) mod.SetProblem(null);
        if (_game is not null && _game.Context is null) lines.Add(new Line(_game.WhyNot, true));
        if (_plan is not null)
        {
            foreach (var problem in _plan.Blocking)
            {
                lines.Add(new Line(problem.Message, true));
                foreach (var mod in _mods.Where(m => problem.ModIds.Contains(m.Info.Id))) mod.SetProblem("can't be used like this (see below)");
            }
            foreach (var warning in _plan.Warnings) lines.Add(new Line(warning.Message));
            foreach (var note in _plan.Notes) lines.Add(new Line(note));
        }
        ProblemList.ItemsSource = lines;
        var pending = _plan is { CanApply: true, NothingToDo: false };
        SummaryText.Text = _plan is null || !_plan.CanApply ? "" : _plan.Summary();
        SummaryText.IsVisible = SummaryText.Text.Length > 0;
        ChangeList.ItemsSource = pending ? _plan!.Changes.Select(c => new Line(c.ToString())).ToList() : null;
        ChangesScroll.IsVisible = pending && _plan!.Changes.Count > 0;
        ApplyButton.IsEnabled = pending && !_busy;

        var applied = _game?.Context is { } ctx ? _manager.State(ctx).Applied : [];
        FingerprintText.Text = Fingerprint.Of(applied);
        AllOffButton.IsEnabled = !_busy && _game?.Context is not null && (applied.Count > 0 || _mods.Any(m => m.Enabled));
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
            var done = applied.Count == 0 ? $"{_game.Game.Name} is the normal game again." : "Done. Start the game from Steam as usual.";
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

    // ---- the mod that is selected

    static TextBlock Text(string text, string? classes = null, double top = 0)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        foreach (var c in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(c);
        return block;
    }

    void ShowDetails()
    {
        Details.Children.Clear();
        if (ModsList.SelectedItem is not ModItem item || _game is null)
        {
            Details.Children.Add(Text("Select a mod to see what it does.", "dim"));
            return;
        }
        var info = item.Info;
        var m = info.Manifest;
        var key = _game.Game.Key;
        Details.Children.Add(new TextBlock { Text = m.Name, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        Details.Children.Add(Text($"Version {m.Version}   ·   build {info.Package.ContentId}" + (m.Authors.Count > 0 ? "   ·   by " + string.Join(", ", m.Authors) : ""), "dim small"));
        if (m.Version.Label is { } label && label.StartsWith("dev", StringComparison.Ordinal))
            Details.Children.Add(Text("A test build, not a release. Friends need this exact file to play together.", "small problem"));
        if (m.Description.Length > 0) Details.Children.Add(Text(m.Description, top: 6));
        foreach (var change in m.Changes) Details.Children.Add(Text("•  " + change, "small"));

        Details.Children.Add(Text("MULTIPLAYER", "heading", top: 10));
        Details.Children.Add(Text(m.Multiplayer switch
        {
            Multiplayer.Everyone => "Every player in a game needs this mod, the same version and settings. It counts in the fingerprint.",
            Multiplayer.Host => "Only the host needs it.",
            _ => "Only changes your own game. Friends don't need it.",
        }, "small"));

        if (m.Requires.Count > 0)
        {
            Details.Children.Add(Text("NEEDS", "heading", top: 10));
            foreach (var requirement in m.Requires)
            {
                var have = _mods.FirstOrDefault(x => x.Info.Id == requirement.Id);
                Details.Children.Add(Text("•  " + (have?.Name ?? requirement.Id) + (requirement.Range is null ? "" : " " + requirement.Range) + (have is null ? "  (not in your list)" : ""), "small"));
            }
        }

        if (m.Settings.Count > 0)
        {
            Details.Children.Add(Text("SETTINGS", "heading", top: 10));
            var values = EnabledMod.Of(info.Package, _manager.SettingsOf(key, m.Id)).Settings;
            foreach (var def in m.Settings) Details.Children.Add(SettingEditor(key, m.Id, def, values[def.Id]));
            if (m.Multiplayer == Multiplayer.Everyone) Details.Children.Add(Text("Every player needs the same values.", "dim small"));
        }

        Details.Children.Add(Text("WHAT IT CHANGES", "heading", top: 10));
        foreach (var op in m.Install)
        {
            var only = op.When?.Platforms is { Count: > 0 } platforms ? $"  ({string.Join("/", platforms)} only)" : "";
            Details.Children.Add(Text("•  " + op switch
            {
                CopyOp c => $"{info.Package.Expand(c.From).Count()} file(s) into {c.To}" + (c.Mode == CopyMode.Config ? "  (yours to edit)" : ""),
                RemoveOp r => $"removes {r.File}",
                PatchOp p => $"patches {p.File} ({p.Bytes.Count + p.Find.Count} place(s))",
                DeltaOp d => $"rewrites {d.File}",
                IniOp i => $"settings in {i.File}",
                DllOverrideOp d => $"on Linux: a Proton setting so {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))} loads",
                _ => "",
            } + only, "small"));
        }

        var remove = new Button { Content = "Remove from list", Margin = new Thickness(0, 14, 0, 0) };
        remove.Click += (_, _) =>
        {
            try
            {
                _manager.Remove(key, m.Id);
                Notice($"{m.Name} was removed from the list.");
                Reload(key);
            }
            catch (GdimmException e)
            {
                Notice(e.Message, bad: true);
                ShowPlan();
            }
        };
        Details.Children.Add(remove);
    }

    Control SettingEditor(string gameKey, string modId, SettingDef def, string value)
    {
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(0, 4, 0, 4) };
        void Save(string? newValue)
        {
            try
            {
                _manager.SetSetting(gameKey, modId, def.Id, newValue);
                _notice = null;
            }
            catch (GdimmException e)
            {
                Notice(e.Message, bad: true);
            }
            // the status in the list ("settings changed") and the plan follow; the editor itself stays as it is
            var fresh = _manager.Mods(_game!).First(x => x.Id == modId);
            foreach (var mod in _mods.Where(x => x.Info.Id == modId)) mod.Refresh(fresh);
            RefreshPlan();
        }
        switch (def.Type)
        {
            case SettingType.Boolean:
                var check = new CheckBox { Content = def.Label, IsChecked = value == "true" };
                check.IsCheckedChanged += (_, _) => Save(check.IsChecked == true ? "true" : "false");
                panel.Children.Add(check);
                break;
            case SettingType.Choice:
                panel.Children.Add(Text(def.Label, "small"));
                var combo = new ComboBox { ItemsSource = def.Choices.Select(c => c.Label).ToList(), SelectedIndex = def.Choices.ToList().FindIndex(c => c.Value == value), HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex >= 0) Save(def.Choices[combo.SelectedIndex].Value);
                };
                panel.Children.Add(combo);
                break;
            case SettingType.Integer:
                panel.Children.Add(Text(def.Label, "small"));
                var number = new NumericUpDown
                {
                    Value = decimal.Parse(value), Minimum = def.Min ?? long.MinValue, Maximum = def.Max ?? long.MaxValue, Increment = 1, FormatString = "0",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                number.ValueChanged += (_, _) =>
                {
                    if (number.Value is { } v) Save(((long)v).ToString());
                };
                panel.Children.Add(number);
                break;
            default:
                panel.Children.Add(Text(def.Label, "small"));
                var box = new TextBox { Text = value };
                box.LostFocus += (_, _) =>
                {
                    if ((box.Text ?? "") != value) Save(value = box.Text ?? "");
                };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter && (box.Text ?? "") != value) Save(value = box.Text ?? "");
                };
                panel.Children.Add(box);
                break;
        }
        if (def.Note is not null) panel.Children.Add(Text(def.Note, "dim small"));
        return panel;
    }

    // ---- adding mods, choosing the folder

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
        Reload(key);
        if (key is not null && modId is not null) ModsList.SelectedItem = _mods.FirstOrDefault(m => m.Info.Id == modId);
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

    async Task PickFolder()
    {
        if (_game is null) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"The folder {_game.Game.Name} is installed in ({string.Join(" or ", _game.Game.Probe)} is in it)" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
        try
        {
            _manager.SetChosenDir(_game.Game, dir);
            _notice = null;
        }
        catch (GdimmException e)
        {
            Notice(e.Message, bad: true);
        }
        Reload(_game.Game.Key);
    }

    // ---- playing together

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
            Title = "Compare with a friend", Width = 620, Height = 430, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 10,
                Children =
                {
                    Text($"Your fingerprint for {_game.Game.Name}:  {Fingerprint.Of(mine)}"),
                    input,
                    new ScrollViewer { Content = result, MaxHeight = 190 },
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
                result.Children.Add(Text("That isn't what “Copy” gives. Ask your friend to press Copy in their manager and paste all of it.", "problem"));
                return;
            }
            var differences = Fingerprint.Compare(mine, theirs);
            if (differences.Count == 0)
            {
                result.Children.Add(new TextBlock { Text = $"The same ({theirs.Fingerprint}). You can play together.", FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#2F7D4F")) });
                return;
            }
            result.Children.Add(new TextBlock { Text = $"Different: theirs is {theirs.Fingerprint}. The game would go out of sync.", FontWeight = FontWeight.SemiBold });
            foreach (var difference in differences) result.Children.Add(Text("•  " + difference));
        };
        window.ShowDialog(this);
    }
}
