using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

public partial class MainWindow
{
    /// <summary>Library: every game there is a mod or a plugin for, as a tile.</summary>
    Control PageLibrary()
    {
        var page = new StackPanel();
        page.Children.Add(Ui.Text("Library", "h1"));
        page.Children.Add(Ui.Text("The games you have mods for. Pick one to manage its mods.", "t2").Margin(0, 2, 0, 0));
        page.Children.Add(Ui.Bar(
            [
                Ui.Btn("Add mod", "add", click: async () => await PickFiles(), tip: "A .gdimod or .gdiplugin file, or a zip of them. Dropping it on the window works too."),
                Ui.Btn("Look again", "refresh", click: () =>
                {
                    _manager.Refresh();
                    LoadGame();
                    Render();
                    Say("Looked through your mods and Steam's games again.");
                }, tip: "Reads your list of mods and Steam's libraries again"),
            ],
            [Ui.LabeledSwitch("Advanced details", _adv, SetAdvanced)]));

        if (_pretendSteam is not null)
            page.Children.Add(Ui.Info(null, "info", Ui.Column(0,
                Ui.Text("A pretend Steam library is in use, so your real games aren't looked for.", "b"),
                Ui.Text($"The manager was started with GDIMM_STEAM_ROOTS set (to {_pretendSteam}), as scripts/sandbox.sh does for trying things out. Start it without that to use Steam's own libraries.", "cap"))));
        foreach (var problem in _manager.LibraryProblems) page.Children.Add(Ui.Info("crit", "warn", Ui.Text(problem)));
        foreach (var banner in SameGameBanners()) page.Children.Add(banner);

        var tiles = new WrapPanel();
        foreach (var game in _manager.Games()) tiles.Children.Add(GameTile(game));
        tiles.Children.Add(AddTile());
        page.Children.Add(tiles);
        return page;
    }

    void SetAdvanced(bool on)
    {
        _adv = on;
        _manager.SetOption("advanced", on ? "true" : "false");
        Render();
    }

    /// <summary>
    /// What the manager found out, or suspects, about two entries being one game: mods name their game, and two mod
    /// makers can name the same game differently.
    /// </summary>
    IEnumerable<Control> SameGameBanners()
    {
        foreach (var note in _manager.JoinNotes.ToList())
        {
            yield return Ui.Info("ok", "check", Ui.Text(note), Ui.Btn(null, "x", "ghost", () =>
            {
                _manager.JoinNotes.Remove(note);
                Render();
            }, "Close"));
        }
        foreach (var (missing, found, file) in _manager.SameGameHints())
        {
            var (from, to) = (missing.Game.Key, found.Game.Key);
            yield return Ui.Info(null, "info", Ui.Column(0,
                    Ui.Text($"Is “{missing.Game.Name}” the same game as “{found.Game.Name}”?", "b"),
                    Ui.Text($"It wasn't found, but its {file} is in the folder of {found.Game.Name}. Mods name their game, and two mod makers can name one game differently. As one game, the mods of both are listed together.", "cap")),
                Ui.Btn("They are the same game", classes: "accent", click: () =>
                {
                    var kept = _manager.MarkSame(from, to);
                    _gameKey = kept;
                    LoadGame();
                    Render();
                    Say($"{missing.Game.Name} and {found.Game.Name} are shown as one game now.");
                }));
        }
    }

    double TileHeight => _adv ? 322 : 262;

    Control GameTile(GameInfo game)
    {
        var key = game.Game.Key;
        var mods = _manager.Mods(game);
        var plugins = _manager.PluginsFor(key);
        Plan? plan = null;
        IReadOnlyList<AppliedMod> applied = [];
        if (game.Context is not null)
        {
            try
            {
                plan = key == _gameKey ? _plan : _manager.Plan(game);
                applied = _manager.State(game.Context).Applied;
            }
            catch (GdimmException) { }
        }

        var cover = new Border { Height = 92, Background = Ui.Cover(game.Game.Name), Padding = new Thickness(12, 10) };
        var coverGrid = new Grid();
        coverGrid.Children.Add(new TextBlock { Text = Ui.Initials(game.Game.Name), FontSize = 22, FontWeight = SystemText.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom });
        coverGrid.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = game.Game.SteamAppId is null ? "Not on Steam" : "Steam", FontSize = 11, Foreground = Brushes.White },
        });
        cover.Child = coverGrid;

        var body = new StackPanel { Spacing = 8 };
        var on = mods.Count(m => m.Enabled);
        var counts = mods.Count == 0 ? "No mods yet" : $"{on} of {mods.Count} mod{(mods.Count == 1 ? "" : "s")} on";
        if (plugins.Count > 0) counts += $" · {plugins.Count} plugin{(plugins.Count == 1 ? "" : "s")}";
        body.Children.Add(Ui.Column(0, Ui.Text(game.Game.Name, "b"), Ui.Text(counts, "cap")));

        var pills = new WrapPanel();
        void Pill(Border pill) => pills.Children.Add(pill.Margin(0, 0, 6, 4));
        var updates = _downloads.Count(d => d.Item is { } a && a.GameKey == key && d.State != "failed");
        if (game.Context is null) Pill(Ui.Pill("Not found on this PC", "crit", "warn"));
        else if (plan is { CanApply: false }) Pill(Ui.Pill("Needs attention", "warn", "warn", plan.Blocking.First().Message));
        else if (plan is { NothingToDo: false }) Pill(Ui.Pill("Changes not applied", "warn", "info"));
        if (updates > 0) Pill(Ui.Pill($"{updates} update{(updates == 1 ? "" : "s")}", icon: "down"));
        if (pills.Children.Count == 0) Pill(Ui.Pill("All good", "ok", "check"));
        body.Children.Add(pills);

        if (game.Context is not null)
        {
            var code = new Border { Child = new SelectableTextBlock { Text = Fingerprint.Of(applied) }.With(t => t.Classes.Add("fpc")), VerticalAlignment = VerticalAlignment.Center };
            code.Classes.Add("chip");
            body.Children.Add(Ui.Row(8, Ui.Text("Fingerprint", "cap").With(t => t.VerticalAlignment = VerticalAlignment.Center), code));
        }
        if (_adv)
        {
            var where = game.Context is { } c
                ? c.GameDir + "\n" + (c.Platform == "proton" ? "Windows game on Linux" : c.Platform == "linux" ? "Linux version" : "Windows") + (c.BuildId is { Length: > 0 } b ? " · build " + b : "")
                : game.WhyNot;
            // two lines at most, so every tile stays the same height; the whole of it is in the tip
            body.Children.Add(new TextBlock { Text = where, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.75 }.With(t =>
            {
                t.Classes.Add("mono");
                ToolTip.SetTip(t, where);
            }));
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        if (game.Context is null) actions.Children.Add(Ui.Btn("Select folder", "folder", "accent", async () => await ChooseGameFolder(game), game.WhyNot));
        else if (Manager.PlayAddress(game) is not null) actions.Children.Add(Ui.Btn("Play", "play", "accent", () => Play(game), "Starts the game through Steam, as it is now"));
        actions.Children.Add(Ui.Btn("Manage mods", click: () => PickGame(key)));
        // every tile is the same height, with its buttons at the bottom, whatever it has to say in between
        var lower = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(actions, Dock.Bottom);
        lower.Children.Add(actions);
        lower.Children.Add(body);
        var whole = new DockPanel();
        DockPanel.SetDock(cover, Dock.Top);
        whole.Children.Add(cover);
        whole.Children.Add(lower);

        var tile = Ui.Card(whole, round: true);
        tile.ClipToBounds = true;
        tile.Width = 290;
        tile.Height = TileHeight;
        tile.Margin = new Thickness(0, 0, 12, 12);
        tile.VerticalAlignment = VerticalAlignment.Top;
        return tile;
    }

    /// <summary>Games come with their mods, so the empty tile adds a mod rather than a game.</summary>
    Control AddTile()
    {
        var content = Ui.Column(6,
            Ui.Icon("add").With(i => i.HorizontalAlignment = HorizontalAlignment.Center),
            Ui.Text("Add a mod").With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
            Ui.Text("Drop a .gdimod file here, or click to choose one. Its game appears by itself.", "cap").With(t =>
            {
                t.TextAlignment = TextAlignment.Center;
                t.MaxWidth = 220;
            }));
        content.VerticalAlignment = VerticalAlignment.Center;
        var outline = new Rectangle();
        outline.Classes.Add("dash");
        var button = new Button
        {
            Content = new Panel { Children = { outline, content } }, Width = 290, Height = TileHeight, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 12),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(8),
        };
        button.Classes.Add("ghost");
        button.Click += async (_, _) => await PickFiles();
        return button;
    }
}
