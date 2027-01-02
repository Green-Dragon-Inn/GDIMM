using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input.Platform;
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
        page.Children.Add(PageHead("Library",
            [
                Ui.Btn("Add mod", "add", click: async () => await PickFiles(), tip: "A .gdimod or .gdiplugin file, or a .zip. Dropping it on the window works too."),
                Ui.Btn("Refresh games", "refresh", click: () =>
                {
                    _manager.Refresh();
                    LoadGame();
                    Render();
                    Say("Looked through your mods and Steam's games again.");
                }, tip: "Reads your list of mods and Steam's libraries again"),
            ],
            Ui.LabeledSwitch("Advanced details", _adv, SetAdvanced)));

        if (Pretend.Ignored is { } ignored) page.Children.Add(Ui.Info("warn", "warn", Ui.Text(ignored)));
        if (_manager.PretendLine() is { } pretend)
            page.Children.Add(Ui.Info(null, "info", Ui.Column(0,
                Ui.Text("This is a pretend setup, for trying things out.", "b"),
                Ui.Text(pretend + " Start it without these variables for your own setup.", "cap"))));
        foreach (var problem in _manager.LibraryProblems) page.Children.Add(Ui.Info("crit", "warn", Ui.Text(problem)));
        foreach (var banner in SameGameBanners()) page.Children.Add(banner);

        var tiles = new TileGrid();
        foreach (var game in _manager.Games()) tiles.Children.Add(GameTile(game));
        tiles.Children.Add(AddTile("Add a mod", "Drop a .gdimod file here, or click to choose one. Its game appears by itself."));
        page.Children.Add(tiles);
        return page;
    }

    /// <summary>A page's own head: its name, what can be done on it beside the name, and something at the far right.</summary>
    static Control PageHead(string title, IEnumerable<Control>? buttons = null, Control? end = null)
    {
        var head = new DockPanel { MinHeight = 34, Margin = new Thickness(0, 0, 0, 14) };
        if (end is not null)
        {
            end.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(end, Dock.Right);
            head.Children.Add(end);
        }
        var start = Ui.Row(8, Ui.Text(title, "h1", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center).Margin(0, 0, 8, 0));
        foreach (var button in buttons ?? [])
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            start.Children.Add(button);
        }
        head.Children.Add(start);
        return head;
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

    Control GameTile(GameInfo game)
    {
        var key = game.Game.Key;
        var mods = _manager.Mods(game);
        Plan? plan = null;
        RecordClaims? record = null;
        IReadOnlyList<AppliedMod> applied = [];
        if (game.Context is not null)
        {
            try
            {
                record = key == _gameKey ? _record : _manager.RecordToDecide(game);
                plan = record is not null ? null : key == _gameKey ? _plan : _manager.Plan(game);
                if (plan is not null) _manager.NoteUpdate(plan);
                applied = _manager.State(game.Context).Applied;
            }
            catch (GdimmException) { }
        }

        // the picture is the way in, too: a click on it opens the game's mods
        var picture = BannerOf(game.Game.Name, Picture(_manager.ArtInUse(key, ArtKind.Banner)), new CornerRadius(7, 7, 0, 0), new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = FromWhere(game), FontSize = 11, Foreground = Brushes.White },
        });
        var cover = new Button { Content = picture, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(7, 7, 0, 0) };
        cover.Classes.Add("bare");
        cover.Classes.Add("cover");
        ToolTip.SetTip(cover, "Manage mods");
        cover.Click += (_, _) => PickGame(key);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Column(0, Ui.Text(game.Game.Name, "b", wrap: false), Ui.Text(GameCounts(game, mods), "cap", wrap: false)));

        var pills = new WrapPanel();
        void Pill(Border pill) => pills.Children.Add(pill.Margin(0, 0, 5, 0));
        var updates = _downloads.Count(d => d.Item is { } a && a.GameKey == key && d.State != "failed");
        if (game.Context is null) Pill(Ui.Pill("Not found on this PC", "crit", "warn", game.WhyNot));
        else if (record is not null) Pill(Ui.Pill("Needs a decision", "warn", "info", record.Message));
        else if (plan is not { CanApply: true }) Pill(Ui.Pill("Needs attention", "warn", "warn", plan is null ? "“Manage mods” says what is wrong" : PlanReport.Brief(plan)));
        else if (plan is { NothingToDo: false }) Pill(Ui.Pill("Changes not applied", "warn", "info"));
        if (plan is { Held.Count: > 0 and var held }) Pill(Ui.Pill($"{held} mod{(held == 1 ? "" : "s")} held", "warn", "warn", "A game update changed files that mods replace. “Manage mods” says more"));
        if (updates > 0) Pill(Ui.Pill($"{updates} update{(updates == 1 ? "" : "s")}", icon: "down"));
        if (pills.Children.Count == 0 && applied.Count == 0 && LeftPill(game) is { } left) Pill(left);
        if (pills.Children.Count == 0) Pill(Ui.Pill("All good", "ok", "check"));
        body.Children.Add(pills);

        if (game.Context is not null && record is null) body.Children.Add(Fingerprints(applied, "cap"));
        else if (record is not null) body.Children.Add(Ui.Text(record.Changed ? "The record of mods in its folder was changed. “Manage mods” asks what to do with it." : record.CanUse ? "Its folder has a record of mods from another GDIMM. “Manage mods” asks what to do with it." : "The record of mods in its folder can't be used. “Manage mods” says more.", "cap"));
        if (_adv)
        {
            // where the game is and which build: a line each, that never wraps. The whole of it is in the tip
            var facts = Ui.Column(3);
            if (game.Context is { } found)
            {
                facts.Children.Add(PathLine(found.GameDir));
                facts.Children.Add(Ui.Fact("info", Ui.Text(PlatformOf(found) + (found.BuildId is { Length: > 0 } build ? " · build " + build : ""), "cap", wrap: false)));
            }
            else
            {
                facts.Children.Add(Ui.Fact("folder", Ui.Text("No folder selected yet", "small t3", wrap: false)));
                facts.Children.Add(Ui.Fact("info", Ui.Text(game.WhyNot, "cap", wrap: false).With(t => ToolTip.SetTip(t, game.WhyNot))));
            }
            body.Children.Add(facts);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (game.Context is null) actions.Children.Add(Ui.Btn("Select folder", "folder", "accent", async () => await ChooseGameFolder(game), game.WhyNot));
        else if (CanPlay(game)) actions.Children.Add(Ui.Btn("Play", "play", "accent", () => Play(game), _manager.LaunchOf(game) is { Any: true } launch ? launch.Words : "Starts the game through Steam, as it is now", fill: true));
        else if (_pretendSteam is not null && Manager.RunBySteam(game)) actions.Children.Add(NoPlay(""));
        actions.Children.Add(Ui.Btn("Manage mods", click: () => PickGame(key)));
        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var more = MoreButton(game);
        DockPanel.SetDock(more, Dock.Right);
        foot.Children.Add(more);
        foot.Children.Add(actions);
        // every tile is the same height, with its buttons at the bottom, whatever it has to say in between
        var lower = new DockPanel { Margin = new Thickness(12, 11, 12, 12) };
        DockPanel.SetDock(foot, Dock.Bottom);
        lower.Children.Add(foot);
        lower.Children.Add(body);
        var whole = new DockPanel();
        DockPanel.SetDock(cover, Dock.Top);
        whole.Children.Add(cover);
        whole.Children.Add(lower);

        var tile = Ui.Card(whole, round: true);
        tile.ClipToBounds = true;
        return tile;
    }

    /// <summary>
    /// The small button with three dots: what else can be done with a game. On the game's own page it also holds
    /// what stood there as buttons once: the list of mods to copy, the advanced details.
    /// </summary>
    Button MoreButton(GameInfo game, bool onPage = false)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Item(string label, string? icon, Action click, bool enabled = true, bool ticked = false)
        {
            // the tick of a choice that is on stands at the far right, where it doesn't push the words
            Control header = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            if (ticked)
            {
                var tick = Ui.Icon("check", 13).Margin(24, 0, 0, 0);
                DockPanel.SetDock(tick, Dock.Right);
                header = new DockPanel { Children = { tick, header } };
            }
            var item = new MenuItem { Header = header, Icon = icon is null ? null : Ui.Icon(icon, 15, "softc"), IsEnabled = enabled };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        if (game.Context is { } found) Item("Open game folder", "folder", () => OpenFolder(found.GameDir));
        Item("Icon and banner…", "image", () => ChoosePictures(game));
        foreach (var (label, _, act) in WhereActions(game)) Item(label + (label.StartsWith("Find", StringComparison.Ordinal) ? "" : "…"), null, act);
        if (game.Context is not null)
        {
            menu.Items.Add(new Separator());
            Item("Copy mod list", "copy", async () =>
            {
                if (Clipboard is null) return;
                try { await Clipboard.SetTextAsync(_manager.Report(game)); }
                catch (GdimmException e)
                {
                    Say(e.Message);
                    return;
                }
                Say("Copied the list of mods in the game. A friend can paste it next to their fingerprint and sees what differs.");
            });
            if (onPage)
            {
                if (_plan is { } plan && (plan.Problems.Count > 0 || plan.Notes.Count > 0)) Item("Details…", "info", ShowDetails);
                Item("Advanced details", "list", () => SetAdvanced(!_adv), ticked: _adv);
            }
            menu.Items.Add(new Separator());
            Item("Mod priority…", "box", () => ShowPriority(game));
            Item("Switch all mods off", "off", () => AllOff(game), enabled: _manager.EnabledIds(game.Game.Key).Count > 0);
            if (Manager.CanRevert(game)) Item("Revert to the original game…", "undo", () => ShowRevert(game));
        }
        var more = Ui.Btn(null, "more", onPage ? "big" : null, tip: $"More for {game.Game.Name}");
        more.Flyout = menu;
        return more;
    }

    /// <summary>Games come with their mods, so the empty tile adds a mod rather than a game. The same tile stands in a game's list while it has no mods.</summary>
    Button AddTile(string title, string caption)
    {
        var content = Ui.Column(5,
            Ui.Icon("add", 18).With(i => i.HorizontalAlignment = HorizontalAlignment.Center),
            Ui.Text(title).With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
            Ui.Text(caption, "cap").With(t =>
            {
                t.TextAlignment = TextAlignment.Center;
                t.MaxWidth = 210;
            }));
        content.VerticalAlignment = VerticalAlignment.Center;
        content.Margin = new Thickness(20);
        var outline = new Rectangle();
        outline.Classes.Add("dash");
        var button = new Button { Content = new Panel { Children = { outline, content } }, MinHeight = 110 };
        button.Classes.Add("ghost");
        button.Classes.Add("addtile");
        button.Click += async (_, _) => await PickFiles();
        return button;
    }
}
