#if ATS_MODULE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AtsConvoy;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>
/// The ATS convoy launcher as a page of the manager. All of its logic is the launcher's own (AtsConvoy.Launcher, from the
/// American Truck Sim project): the same codes, the same convoy saves, the same settings folder, so this page and the
/// stand-alone launcher can be used side by side. Only the window around it is new, and it is the same on Windows and Linux.
/// </summary>
public sealed class AtsConvoyModule : IGameModule
{
    public GameRef Game { get; } = new("steam:270880", 270880, "American Truck Simulator", ["bin/linux_x64/amtrucks", "bin/win_x64/amtrucks.exe"], []);
    public string Title => "Convoy";
    public Control CreatePage(GameContext game, Window owner, Action<string, bool> say) => new AtsConvoyPage(game, owner, say).Root;
}

sealed class AtsConvoyPage
{
    readonly Launcher _l = new();
    readonly Window _owner;
    readonly Action<string, bool> _say;
    public StackPanel Root { get; } = new() { Spacing = 10 };

    Profile? _profile;
    Perks _perks = new();
    readonly HashSet<string> _shared = [];
    bool _loading;

    readonly ComboBox _saves = new() { MinWidth = 300 };
    readonly TextBox _code = new() { Width = 110, MaxLength = 7, FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace") };
    readonly CheckBox[] _hazmat = new CheckBox[6];
    readonly NumericUpDown[] _skills = new NumericUpDown[5];
    readonly TextBox _crewText = new() { AcceptsReturn = true, Height = 84, TextWrapping = TextWrapping.Wrap, Watermark = "Paste your friends' crew codes here. Whole chat messages are fine." };
    readonly StackPanel _crew = new() { Spacing = 4 };
    readonly StackPanel _plan = new() { Spacing = 4 };
    readonly Button _start = new() { Content = "Start the game for this convoy", HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button _savePerks = new() { Content = "Save perks" };

    public AtsConvoyPage(GameContext game, Window owner, Action<string, bool> say)
    {
        _owner = owner;
        _say = say;
        if (_l.GameDir is null || !string.Equals(Path.GetFullPath(_l.GameDir), game.GameDir, StringComparison.OrdinalIgnoreCase))
            Guard(() => _l.SetGameDir(game.GameDir));

        // 1. the convoy save
        var create = new Button { Content = "New from a singleplayer save…" };
        create.Click += (_, _) => NewSave();
        _saves.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _profile = _saves.SelectedIndex >= 0 ? _l.ConvoyProfiles()[_saves.SelectedIndex] : null;
            LoadPerks();
            ShowCrew();
        };
        Root.Children.Add(Ui.Section("Your convoy save",
            Ui.Text("Convoy is played in a save of its own, with perks you set here. Your normal profiles are only read, never written.", "dim small"),
            Ui.Row(8, _saves, create)));

        // 2. perks
        var hazmat = new WrapPanel();
        for (var i = 0; i < 6; i++)
        {
            _hazmat[i] = new CheckBox { Content = "Class " + Perks.Classes[i], Margin = new Thickness(0, 0, 18, 0) };
            _hazmat[i].IsCheckedChanged += (_, _) => PerksEdited();
            hazmat.Children.Add(_hazmat[i]);
        }
        var skills = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), HorizontalAlignment = HorizontalAlignment.Left };
        for (var i = 0; i < 5; i++)
        {
            skills.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Ui.Text(Perks.Labels[i]);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 18, 0);
            _skills[i] = new NumericUpDown { Minimum = 0, Maximum = 6, Increment = 1, FormatString = "0", Width = 130, Margin = new Thickness(0, 3) };
            _skills[i].ValueChanged += (_, _) => PerksEdited();
            Grid.SetRow(label, i);
            Grid.SetRow(_skills[i], i);
            Grid.SetColumn(_skills[i], 1);
            skills.Children.Add(label);
            skills.Children.Add(_skills[i]);
        }
        var useCode = new Button { Content = "Use this code" };
        useCode.Click += (_, _) => Guard(() =>
        {
            _perks = Codes.ParsePerk(_code.Text);
            ShowPerks();
            ShowCrew();
        });
        _savePerks.Click += (_, _) => SavePerks();
        Root.Children.Add(Ui.Section("Perks",
            Ui.Text("One person posts their perk code, everyone types it in, and everyone has the same perks. A lower Long distance gives shorter jobs.", "dim small"),
            Ui.Row(8, Centered(Ui.Text("Perk code")), _code, useCode),
            Ui.Text("Hazardous cargo", "small", top: 4), hazmat,
            skills,
            Ui.Row(8, _savePerks)));

        // 3. the crew
        var copy = new Button { Content = "Copy my code" };
        copy.Click += async (_, _) =>
        {
            string? code = null;
            Guard(() => code = _l.MyCode(Codes.Perk(_perks)));
            if (code is null || _owner.Clipboard is null) return;
            await _owner.Clipboard.SetTextAsync(code);
            _say("Copied your crew code: your name, your perks and the states and cargo packs you have. Paste it into your chat.", false);
        };
        _crewText.Text = _l.S["crew_text"];
        _crewText.TextChanged += (_, _) =>
        {
            _l.S["crew_text"] = _crewText.Text ?? "";
            Guard(_l.S.Save);
            ShowCrew();
        };
        Root.Children.Add(Ui.Section("Your crew", Ui.Row(8, copy), _crewText, _crew));

        // 4. start
        _start.Classes.Add("accent");
        _start.Click += async (_, _) => await Start();
        Root.Children.Add(Ui.Section("This convoy", _plan, _start));

        LoadSaves(_l.S["last_profile"]);
    }

    static Control Centered(Control c)
    {
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    bool Guard(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (ConvoyException e)
        {
            _say(e.Message, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _say(e.Message, true);
        }
        return false;
    }

    void LoadSaves(string? selectHex)
    {
        _loading = true;
        var profiles = new List<Profile>();
        Guard(() => profiles = _l.ConvoyProfiles());
        _saves.ItemsSource = profiles.Select(p => p.Name).ToList();
        _saves.PlaceholderText = profiles.Count == 0 ? "No convoy save yet" : "Choose a convoy save";
        var index = profiles.FindIndex(p => p.Hex == selectHex);
        if (index < 0 && profiles.Count > 0) index = 0;
        _saves.SelectedIndex = index;
        _profile = index >= 0 ? profiles[index] : null;
        _loading = false;
        LoadPerks();
        ShowCrew();
    }

    void LoadPerks()
    {
        if (_profile is not null) Guard(() => _perks = Convoy.ReadPerks(_profile, out _, out _));
        ShowPerks();
    }

    void ShowPerks()
    {
        _loading = true;
        for (var i = 0; i < 6; i++) _hazmat[i].IsChecked = (_perks.Adr >> i & 1) != 0;
        for (var i = 0; i < 5; i++) _skills[i].Value = _perks[i];
        _code.Text = Codes.Perk(_perks);
        _loading = false;
        _savePerks.IsEnabled = _profile is not null;
    }

    void PerksEdited()
    {
        if (_loading) return;
        var perks = new Perks();
        for (var i = 0; i < 6; i++)
            if (_hazmat[i].IsChecked == true) perks.Adr |= 1 << i;
        for (var i = 0; i < 5; i++) perks[i] = (int)(_skills[i].Value ?? 0);
        _perks = perks;
        _code.Text = Codes.Perk(_perks);
        ShowCrew();
    }

    void SavePerks()
    {
        if (_profile is null) return;
        if (Game.GameRunning())
        {
            _say("Close the game first; it would overwrite the perks.", true);
            return;
        }
        Save? saved = null;
        if (Guard(() => saved = Convoy.WritePerks(_profile, _perks, Path.Combine(_l.Data, "backups"))))
            _say($"Perks saved into “{saved!.Label}”, which is what Continue Career loads.", false);
    }

    void ShowCrew()
    {
        _crew.Children.Clear();
        _plan.Children.Clear();
        var errors = new List<string>();
        var members = new List<Member>();
        var mine = Codes.Perk(_perks);
        if (!Guard(() => members = _l.Crew(mine, _shared, errors))) return;
        foreach (var error in errors) _crew.Children.Add(Ui.Text(error, "problem small"));

        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), Margin = new Thickness(0, 4, 0, 0) };
        void Cell(int row, int column, string text, string? classes)
        {
            var cell = Ui.Text(text, classes);
            cell.Margin = new Thickness(0, 2, 22, 2);
            cell.TextWrapping = TextWrapping.NoWrap;
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            table.Children.Add(cell);
        }
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(0, 0, "PLAYER", "heading");
        Cell(0, 1, "PERK CODE", "heading");
        Cell(0, 2, "PERKS", "heading");
        Cell(0, 3, "LAUNCHER", "heading");
        foreach (var member in members)
        {
            var row = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var differs = !member.Me && member.Perk != mine;
            var perks = member.Perks;
            Cell(row, 0, member.Name + (member.Me ? "  (you)" : ""), null);
            Cell(row, 1, string.IsNullOrEmpty(member.Perk) ? "–" : member.Perk, differs ? "problem" : null);
            Cell(row, 2, perks is null ? "" : $"hazmat {perks.HazmatShort()}  ·  {string.Join(" ", Enumerable.Range(0, 5).Select(i => perks[i]))}", differs ? "problem small" : "dim small");
            Cell(row, 3, member.Build ?? "", !member.Me && member.Build != Info.Label ? "warn small" : "dim small");
        }
        _crew.Children.Add(table);
        if (members.Any(m => !m.Me && m.Perk != mine))
            _crew.Children.Add(Ui.Text("Perk codes in red differ from yours: jobs that need those perks can't be shared. Agree on one code.", "problem small"));

        // what this convoy is played with
        AtsConvoy.Plan? plan = null;
        if (!Guard(() => plan = _l.MakePlan(_profile, _shared))) return;
        string Names(IEnumerable<Dlc> list, string kind) => string.Join(", ", list.Where(d => d.Kind == kind).Select(d => d.Name));
        var states = Names(plan!.Keep, "map");
        var packs = Names(plan.Keep, "cargo");
        _plan.Children.Add(Ui.Text(members.Count == 1
            ? "Nobody else yet: paste your friends' codes above. Alone, the convoy uses everything you have."
            : $"Shared by all {members.Count} players, and used for this convoy:"));
        _plan.Children.Add(Ui.Text("States:  " + (states.Length > 0 ? states : "only the base game's"), "small"));
        _plan.Children.Add(Ui.Text("Cargo packs:  " + (packs.Length > 0 ? packs : "none"), "small"));
        var owned = new HashSet<string>();
        Guard(() => owned = _l.Owned(false));
        var left = plan.Drop.Where(d => owned.Contains(d.Pkg)).ToList();
        if (left.Count > 0)
        {
            _plan.Children.Add(Ui.Text("Left out, because not everyone has them:", "small", top: 4));
            foreach (var dlc in left)
            {
                var without = members.Where(m => !m.Ids.Contains(dlc.Id)).Select(m => m.Name);
                _plan.Children.Add(Ui.Text($"•  {dlc.Name}   ({string.Join(", ", without)})", "dim small"));
            }
        }
        if (plan.SaveLoses.Count > 0)
            _plan.Children.Add(Ui.Text($"Your convoy save was last played with {string.Join(", ", plan.SaveLoses.Select(d => d.Name))}. Without it the game cancels unfinished deliveries and asks where to put your truck. Garages there are lost in this save.", "warn small", top: 4));
        _start.IsEnabled = _profile is not null;
        if (_profile is null) _plan.Children.Add(Ui.Text("Make a convoy save first.", "dim small", top: 4));
    }

    async Task Start()
    {
        if (_profile is null) return;
        var profile = _profile;
        var shared = new HashSet<string>(_shared);
        var perks = _perks;
        _start.IsEnabled = false;
        _say("Building the convoy copy of the game…", false);
        List<string>? notes = null;
        string? problem = null;
        await Task.Run(() =>
        {
            try
            {
                Convoy.WritePerks(profile, perks, Path.Combine(_l.Data, "backups"));
                notes = _l.Launch(profile, shared, true);
            }
            catch (Exception e) when (e is ConvoyException or IOException or UnauthorizedAccessException)
            {
                problem = e.Message;
            }
        });
        _start.IsEnabled = true;
        if (problem is not null)
        {
            _say(problem, true);
            return;
        }
        _say(string.Join("\n", new[] { "The game is starting. In the game: Continue Career, then Convoys." }
            .Concat(notes ?? [])
            .Concat(_l.ParkMode ? ["Keep this window open until you quit the game: it then puts the left-out DLC files back."] : Array.Empty<string>())), false);
        if (_l.ParkMode) WatchGame();
    }

    /// <summary>On a drive without hard links the left-out DLC files are moved aside while the game runs; this puts them back.</summary>
    void WatchGame()
    {
        var seen = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            var running = Game.GameRunning();
            seen |= running;
            if (running || !seen) return;
            timer.Stop();
            var count = 0;
            if (Guard(() => count = _l.Unpark())) _say($"Put {count} DLC files back into the game folder.", false);
        };
        timer.Start();
    }

    void NewSave()
    {
        var profiles = new List<Profile>();
        if (!Guard(() => profiles = _l.SingleplayerProfiles())) return;
        if (profiles.Count == 0)
        {
            _say("No profile with a save was found. Play the game once and save.", true);
            return;
        }
        var from = new ComboBox { ItemsSource = profiles.Select(p => $"{p.Name}   ({p.Where})").ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var saves = new ListBox { Height = 170 };
        var name = new TextBox { Watermark = "A name for the convoy save, for example: Convoy" };
        var problem = Ui.Text("", "problem small");
        var create = new Button { Content = "Create", HorizontalAlignment = HorizontalAlignment.Right };
        create.Classes.Add("accent");
        var list = new List<Save>();
        void ShowSaves()
        {
            list = profiles[from.SelectedIndex].Saves(false);
            saves.ItemsSource = list.Select(s => s.Label).ToList();
            saves.SelectedIndex = list.Count > 0 ? 0 : -1;
        }
        from.SelectionChanged += (_, _) => ShowSaves();
        ShowSaves();
        var window = new Window
        {
            Title = "New convoy save", Width = 520, Height = 470, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    Ui.Text("Copies one of your saves (truck, trailers, garages, money, level) and your settings into a new local profile. The original isn't changed, and the copy doesn't get your World of Trucks login."),
                    Ui.Text("FROM THE PROFILE", "heading", top: 4), from,
                    Ui.Text("THE SAVE", "heading", top: 4), saves,
                    name, problem, create,
                },
            },
        };
        create.Click += (_, _) =>
        {
            if (saves.SelectedIndex < 0) return;
            try
            {
                var made = Convoy.Create(_l.HomeDir, profiles[from.SelectedIndex], list[saves.SelectedIndex], name.Text);
                window.Close();
                LoadSaves(made.Hex);
                _say($"Made the convoy save “{made.Name}”. The game lists it with your other profiles.", false);
            }
            catch (Exception e) when (e is ConvoyException or IOException or UnauthorizedAccessException)
            {
                problem.Text = e.Message;
            }
        };
        window.ShowDialog(_owner);
    }
}
#endif
