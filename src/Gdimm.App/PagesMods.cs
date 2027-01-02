using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>
/// A game's page: its head (picture, name, state, Play), its mods as a list with switches, the selected mod beside it,
/// and the bar under the page that says what waits to be applied. It follows the drawing in draft/.
/// </summary>
public partial class MainWindow
{
    // the parts of the page that change while the player works in it, so the rest (the search box, the box for a friend's code) stays as it is
    ContentControl _heroTitle = new(), _heroMeta = new(), _heroActions = new(), _heroCodes = new(), _fpResult = new(),
        _filterHost = new(), _headHost = new(), _rowsHost = new(), _paneHost = new(), _pluginsHost = new(), _underHost = new(), _recordHost = new();
    Border _fpHint = new();
    Border? _pane;
    Grid? _split;
    ScrollViewer? _paneScroll;
    TextBlock? _barStep;
    string? _shownGame;            // the game whose page stands in the window, when it is this page
    string? _paneMod;
    bool _listNarrow, _paneBeside;
    string _tab = "about";         // about, settings, files

    const string Columns = "52,*,100,74,172";
    const string ColumnsAdvanced = "52,*,100,74,172,62,42";      // size and files; the mod's id goes under its name
    const string ColumnsNarrow = "52,*,74,172";
    string ColumnsNow => _listNarrow ? ColumnsNarrow : _adv ? ColumnsAdvanced : Columns;

    /// <summary>Mods: one game, its mods and what the selected one is.</summary>
    Control PageMods()
    {
        // a page that is drawn again gets holders of its own: the old page still has the old ones
        (_heroTitle, _heroMeta, _heroActions, _heroCodes, _fpResult) = (new(), new(), new(), new(), new());
        (_filterHost, _headHost, _rowsHost, _paneHost, _pluginsHost, _underHost, _recordHost) = (new(), new(), new(), new(), new(), new(), new());
        (_pane, _split, _paneScroll, _paneMod) = (null, null, null, null);
        if (_game is null)
        {
            var empty = new StackPanel();
            empty.Children.Add(Ui.Text("Mods", "h1"));
            empty.Children.Add(Ui.Text("You have no mods yet. A mod is one .gdimod file; the manager finds the game it is for by itself.", "t2").Margin(0, 4, 0, 14));
            empty.Children.Add(Ui.Btn("Add mod", "add", "accent", async () => await PickFiles()).With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
            return empty;
        }
        var game = _game;
        _shownGame = game.Game.Key;

        var back = Ui.Btn("Library", "back", "ghost sm", () => Go("library")).Margin(-8, -6, 0, 8);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        var hero = Hero(game, out var picture);

        // the list, with what chooses and finds in it above it
        var tools = new DockPanel { Margin = new Thickness(10, 8) };
        var right = Ui.Row(8,
            Ui.Search("Search mods", _query, q =>
            {
                _query = q;
                _rowsHost.Content = ModRows();
            }, 190, small: true),
            Ui.Btn("Add mod", "add", "sm", async () => await PickFiles(), "A .gdimod file. Dropping it on the window works too."));
        DockPanel.SetDock(right, Dock.Right);
        tools.Children.Add(right);
        _filterHost.HorizontalAlignment = HorizontalAlignment.Left;
        tools.Children.Add(_filterHost);
        var list = Ui.Card(Ui.Column(0, tools, _headHost, _rowsHost), round: true);
        list.ClipToBounds = true;
        var left = Ui.Column(0, list, _pluginsHost, _underHost);

        // the selected mod. It stays in view while the list is scrolled, and scrolls by itself when it is longer than the window
        _paneHost.Margin = new Thickness(0, 14, 0, 16);
        _paneHost.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _paneScroll = new ScrollViewer { Content = _paneHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var pane = Ui.Card(_paneScroll, round: true);
        pane.VerticalAlignment = VerticalAlignment.Top;
        pane.ClipToBounds = true;
        pane.RenderTransform = new TranslateTransform();
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        split.Children.Add(left);
        split.Children.Add(pane);
        (_pane, _split) = (pane, split);

        // what a pasted code means lies over the page, under the box it was pasted into: nothing below it moves
        _fpHint = new Border { Width = 340, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 16, 0), ZIndex = 5, IsVisible = false, BoxShadow = BoxShadows.Parse("0 10 30 0 #59000000") };
        _fpHint.Classes.Add("popover");

        var page = Ui.Column(0, back, hero, _recordHost, new Panel { Children = { split, _fpHint } });

        // the details stand beside the list and get wider with the window; when there is no room for both, they go below it
        _fit = width =>
        {
            var beside = width >= 812;
            var paneWidth = Math.Clamp(Math.Round(width * 0.33), 310, 430);
            split.ColumnDefinitions = beside ? [new ColumnDefinition(1, GridUnitType.Star), new ColumnDefinition(paneWidth, GridUnitType.Pixel)] : [new ColumnDefinition(1, GridUnitType.Star)];
            Grid.SetColumn(pane, beside ? 1 : 0);
            Grid.SetRow(pane, beside ? 0 : 1);
            left.Margin = beside ? new Thickness(0, 0, 12, 0) : default;
            pane.Margin = beside ? default : new Thickness(0, 12, 0, 0);
            picture.Width = beside ? 200 : 148;
            _paneBeside = beside;
            // a narrow list leaves out who needs a mod, and its size
            var narrow = (beside ? width - paneWidth - 12 : width) <= 600;
            if (narrow != _listNarrow)
            {
                _listNarrow = narrow;
                _headHost.Content = ListHead();
                _rowsHost.Content = ModRows();
                _pluginsHost.Content = PluginRows(game);
            }
            Stick();
        };
        FillMods();
        return page;
    }

    /// <summary>Draws again what changes while the player works in the page.</summary>
    void FillMods()
    {
        if (_game is not { } game) return;
        if (_sel is null || _mods.All(m => m.Id != _sel)) _sel = _mods.FirstOrDefault()?.Id;
        if (_selPlugin is not null && PluginsHere(game).All(p => p.Plugin.Location != _selPlugin)) _selPlugin = null;
        _heroTitle.Content = HeroTitle(game);
        _heroMeta.Content = HeroMeta(game);
        _heroActions.Content = HeroActions(game);
        _heroCodes.Content = HeroCodes(game);
        (_recordHost.Content, _recordHost.IsVisible) = (RecordNote(game), _record is not null);
        ShowCompare();
        _filterHost.Content = FilterBox();
        _headHost.Content = ListHead();
        _rowsHost.Content = ModRows();
        _pluginsHost.Content = PluginRows(game);      // before the details: a plugin that was just switched on makes its pages here
        ShowPane();
        _underHost.Content = UnderList(game);
    }

    /// <summary>After a change to the game or to the player's choices: the page that shows follows, and so do the bar, the list on the left and the line at the bottom.</summary>
    void RefreshMods()
    {
        if (_page != "mods" || _game is null || _shownGame != _game.Game.Key)
        {
            Render();
            return;
        }
        FillMods();
        RenderBar();
        RenderNav();
        RenderStatus();
    }

    /// <summary>
    /// The selected mod stays in view: while the page is scrolled it moves down with it, as far as the list goes.
    /// It is never higher than the window, and scrolls by itself when it has more to say than that.
    /// </summary>
    void Stick()
    {
        if (_pane is not { } pane || _split is not { } split || pane.RenderTransform is not TranslateTransform move) return;
        if (!_paneBeside)
        {
            (move.Y, pane.MaxHeight) = (0, double.PositiveInfinity);
            return;
        }
        var room = MainScroll.Viewport.Height > 0 ? MainScroll.Viewport.Height : MainScroll.Bounds.Height;
        if (room <= 0) return;
        pane.MaxHeight = Math.Max(160, room - 24);
        var top = split.TranslatePoint(default, MainHost) is { } at ? at.Y + MainHost.Margin.Top : 0;
        move.Y = Math.Round(Math.Clamp(MainScroll.Offset.Y + 12 - top, 0, Math.Max(0, split.Bounds.Height - pane.Bounds.Height)));
    }

    // ---- a record of mods that isn't this manager's

    /// <summary>Above the list: what was found in the game's folder, and the two answers. Nothing is done with the game before one is given.</summary>
    Control? RecordNote(GameInfo game)
    {
        if (_record is not { } record) return null;
        var away = Ui.Btn("Put it away…", classes: record.CanUse ? null : "accent", click: () => DecideRecord(game, use: false), tip: "Moves the record out of the game's folder. The game is taken as it is now");
        var note = Ui.Info(record.CanUse ? null : "warn", "info", Ui.Column(2,
                Ui.Text(record.Changed ? "The record of mods in this game's folder was changed" : record.CanUse ? "This game's folder has a record from another GDIMM" : "The record of mods in this game's folder can't be used", "b"),
                Ui.Text(record.Changed ? "It isn't as GDIMM left it, or a folder of the game is a link to another place now. If you did that, use it. If the folder was with somebody else meanwhile, put the record away. Until then your mods wait, and Play starts the game as it is."
                    : record.CanUse ? "It is from another PC, another account, or a manager whose folder was deleted. If it is yours, use it. If the folder came from somebody else, put the record away. Until then your mods wait, and Play starts the game as it is."
                    : record.Message, "cap")),
            record.CanUse ? [away, Ui.Btn("Use it…", click: () => DecideRecord(game, use: true), tip: "Shows first what the record says")] : [away]);
        note.Margin = new Thickness(0, 12, 0, 0);
        return note;
    }

    void DecideRecord(GameInfo game, bool use)
    {
        if (_record is not { } record) return;
        var words = Ui.Text(!use ? $"The record is moved out of the game's folder, and the game is taken as it is now. {Manager.AwayMeansFor(game)} You can look at the record afterwards: nothing of it is deleted."
            : record.NamesOutside ? "With this record your GDIMM knows what was there before the mods, and “All off” puts it back. That also goes for what it names outside the game's folder, listed below: using the record lets GDIMM write or delete those. If you don't know them, cancel and put the record away."
            : "With this record your GDIMM knows what was there before the mods, and “All off” puts it back. It names nothing outside the game's folder.", "t2");
        var text = RawText(PlanReport.Tidy(record.Text()).TrimEnd());
        var cancel = Ui.Btn("Cancel");
        // where it lets GDIMM write outside the game's folder, that isn't the button that is offered first
        var go = Ui.Btn(use ? "Use the record" : "Put it away", classes: use && record.NamesOutside ? null : "accent");
        var window = TextWindow(use ? $"Use the record: {game.Game.Name}" : $"Put the record away: {game.Game.Name}", words, text, [CopyAll(() => text.Text ?? "")], cancel, go);
        (window.Width, window.Height) = (680, 460);
        cancel.Click += (_, _) => window.Close();
        go.Click += (_, _) =>
        {
            window.Close();
            try
            {
                if (use)
                {
                    _manager.UseRecord(game, record);
                    _notice = new("The record is this manager's own now.", false, "Done");
                }
                else _notice = new($"The record is in {_manager.PutRecordAway(game)}. {Manager.AwayMeansFor(game)}", false, "Put away");
            }
            catch (GdimmException e) { _notice = new(e.Message, true); }
            LoadGame();
            RefreshMods();
        };
        window.ShowDialog(this);
    }

    // ---- the game's head

    /// <summary>The picture of the game, soft, behind its own head; then the picture itself, the name, and what can be done.</summary>
    Control Hero(GameInfo game, out Border picture)
    {
        var (key, name) = (game.Game.Key, game.Game.Name);
        var art = _manager.ArtInUse(key, ArtKind.Banner);
        var behind = new Panel();
        if (Backdrop(art) is { } soft)
        {
            // the blur is as wide as the drawing's (a web page's blur(30px)): this number is not the same measure
            var blurred = new Border { Background = Fill(soft), Margin = new Thickness(-48), Effect = new BlurEffect { Radius = 51 } };
            blurred.Bind(OpacityProperty, blurred.GetResourceObservable("ArtVeil"));
            behind.Children.Add(blurred);
        }
        else behind.Children.Add(new Border { Background = Ui.Cover(name), Opacity = 0.3 });
        behind.Children.Add(new Border().With(b => b.Classes.Add("veil")));
        // the soft picture is wider than the card, so that its blur has no edge. It must end where the card's frame begins:
        // the frame is a see-through line, and with the picture under it and no veil there, it showed as a bright rim
        var within = new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Child = behind };
        Grid.SetRowSpan(within, 2);

        picture = new Border { Width = 200, VerticalAlignment = VerticalAlignment.Center, Child = BannerOf(name, Picture(art, (int)Math.Ceiling(200 * RenderScaling)), new CornerRadius(6)) };
        picture.Classes.Add("art");
        var words = Ui.Column(3, _heroTitle, _heroMeta);
        words.VerticalAlignment = VerticalAlignment.Center;
        _heroActions.VerticalAlignment = VerticalAlignment.Center;
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 16, Margin = new Thickness(16, 14) };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_heroActions, 2);
        top.Children.Add(picture);
        top.Children.Add(words);
        top.Children.Add(_heroActions);

        // the fingerprints, and the box for a friend's
        var paste = new TextBox { Watermark = "Paste a friend’s code", Text = _fpCompare, Width = 178, FontSize = 11, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, IsEnabled = game.Context is not null };
        paste.Classes.Add("sm");
        ToolTip.SetTip(paste, "Either of their two fingerprints. Or the text from their “Copy mod list” (in the ⋯ menu here): then you also see what differs");
        paste.TextChanged += (_, _) =>
        {
            _fpCompare = paste.Text ?? "";
            ShowCompare();
        };
        _fpResult.VerticalAlignment = VerticalAlignment.Center;
        var compare = Ui.Row(8, _fpResult, paste);      // the result comes and goes on the left: the box stays where it is
        compare.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(compare, Dock.Right);
        _heroCodes.VerticalAlignment = VerticalAlignment.Center;
        var strip = new Border { Child = new DockPanel { Children = { compare, _heroCodes } } };
        strip.Classes.Add("strip");
        Grid.SetRow(strip, 1);

        var whole = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        whole.Children.Add(within);
        whole.Children.Add(top);
        whole.Children.Add(strip);
        var card = Ui.Card(whole, round: true);
        card.ClipToBounds = true;
        return card;
    }

    /// <summary>applied, waiting to be applied, can't be applied, not found: the one word about the game as a whole.</summary>
    string GameState()
    {
        if (_game?.Context is null) return "notfound";
        if (_applying) return "applying";
        if (_record is not null) return "record";
        if (_plan is not { CanApply: true }) return "blocked";
        return Pending ? "pending" : "applied";
    }

    /// <summary>For a game without mods in it that isn't quite the normal game: what mods that are out have left, and files that the game loads and no mod brought.</summary>
    Border? LeftPill(GameInfo game)
    {
        var ((left, why), loose) = (_manager.LeftWords(game), _manager.LooseIn(game));
        if (left.Count == 0 && loose is null) return null;
        var still = left.Count == 0 ? "" : "of mods that are out there is still\n" + string.Join("\n", left.Take(10)) + (left.Count > 10 ? $"\nand {left.Count - 10} more" : "");
        return Ui.Pill("No mods in the game", null, "info", "Not quite the normal game: " + string.Join("\n", new[] { still, why, loose?.Text ?? "" }.Where(t => t.Length > 0)));
    }

    Control HeroTitle(GameInfo game)
    {
        var name = Ui.Text(game.Game.Name, "h1", wrap: false);
        var pill = GameState() switch
        {
            "notfound" => Ui.Pill("Not found on this PC", "crit", "warn", game.WhyNot),
            "applying" => Ui.Pill("Applying…"),
            "record" => Ui.Pill("Needs a decision", "warn", "info", _record!.Message),
            "blocked" => Ui.Pill("Needs attention", "warn", "warn", _plan is null ? null : PlanReport.Brief(_plan)),
            "pending" => Ui.Pill("Changes not applied", "warn", tip: "The game still has your previous setup"),
            _ => AppliedNow.Count > 0 ? Ui.Pill("Applied", "ok", "check", "The game matches your choices")
                : LeftPill(game) ?? Ui.Pill("Normal game", null, "check", "No mods are in the game"),
        };
        pill.VerticalAlignment = VerticalAlignment.Center;
        pill.Margin = new Thickness(10, 1, 0, 0);
        // the name gives way before the label does
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(pill, 1);
        line.Children.Add(name);
        line.Children.Add(pill);
        return line;
    }

    string GameCounts(GameInfo game, IReadOnlyList<ModInfo> mods)
    {
        var plugins = _manager.PluginsFor(game.Game.Key).Count;
        var counts = mods.Count == 0 ? "No mods yet" : $"{mods.Count(m => m.Enabled)} of {mods.Count} mod{(mods.Count == 1 ? "" : "s")} on";
        return plugins > 0 ? counts + $" · {plugins} plugin{(plugins == 1 ? "" : "s")}" : counts;
    }

    /// <summary>A game that Steam knows can be here without Steam, in a folder that was chosen by hand.</summary>
    string FromWhere(GameInfo game) => game.Game.SteamAppId is null ? "Not on Steam"
        : game.Context is { BuildId: null } || game.Context is null && _manager.ChosenDir(game.Game.Key) is not null ? "Not from Steam" : "Steam";

    static string PlatformOf(GameContext context) => context.Platform switch { "proton" => "Windows game on Linux", "linux" => "Linux version", _ => "Windows" };

    Control HeroMeta(GameInfo game)
    {
        var parts = new List<string> { GameCounts(game, _mods), FromWhere(game) };
        if (game.Context is { } found)
        {
            parts.Add(PlatformOf(found));
            if (_adv && found.BuildId is { Length: > 0 } build) parts.Add("build " + build);
        }
        var meta = Ui.Column(3, Ui.Text(string.Join(" · ", parts), "cap", wrap: false));
        if (game.Context is null) meta.Children.Add(Ui.Text(game.WhyNot, "small t3"));
        else if (_adv)
        {
            meta.Children.Add(PathLine(game.Context.GameDir, "The game's folder"));
            if (game.Context.Platform == "proton")
                meta.Children.Add(game.Context.PrefixDir is { } prefix
                    ? PathLine(prefix, "The Wine prefix the game runs in")
                    : Ui.Fact("folder", Ui.Text("Wine prefix: not known", "small t3", wrap: false)));
        }
        if (game.Context is not null && StartLine(game) is { } start) meta.Children.Add(start);
        return meta;
    }

    /// <summary>What Play does differently while mods in the game ask for it, and the way to have the same from Steam's own button. null when none does.</summary>
    Control? StartLine(GameInfo game)
    {
        var launch = _manager.LaunchOf(game);
        if (launch.Unknown.Count > 0)
            return Ui.Fact("info", Ui.Text($"{launch.Unknown[0]} is in the game in a build that isn’t in your list any more: apply again, or Play doesn’t know what it needs.", "small t3", wrap: false));
        if (!launch.Any) return null;
        var (words, all) = launch.Problems.Count > 0 ? (launch.Problems[0].Message, launch.Problems[0].Message) : (launch.Short, launch.Words);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), HorizontalAlignment = HorizontalAlignment.Left };
        line.Children.Add(Ui.Fact("info", Ui.Text(words, "small t3", wrap: false).With(t => ToolTip.SetTip(t, all))));
        if (launch.SteamOption is not { } option) return line;
        var copy = Ui.Btn(null, "copy", "ghost mini", async () =>
        {
            if (Clipboard is null) return;
            await Clipboard.SetTextAsync(option);
            Say("Copied. In Steam: the game’s Properties, General, Launch options. Take it out again there when the mods go.");
        }, $"Copy this for the game’s launch options in Steam, if you want Steam’s own Play button to do the same. GDIMM never changes those itself.\n{option}");
        copy.Content = Ui.Icon("copy", 13);
        copy.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(copy, 1);
        line.Children.Add(copy);
        return line;
    }

    Control HeroActions(GameInfo game)
    {
        var actions = Ui.Row(6);
        if (game.Context is null) actions.Children.Add(Ui.Btn("Select folder", "folder", "accent big", async () => await ChooseGameFolder(game), game.WhyNot));
        else if (CanPlay(game))
            actions.Children.Add(Ui.Btn("Play", "play", "accent big", () => Play(game), Pending ? "Starts the game as it is now: your changes are not applied yet" : _manager.LaunchOf(game) is { Any: true } launch ? launch.Words : "Starts the game through Steam", fill: true));
        else if (_pretendSteam is not null && Manager.RunBySteam(game)) actions.Children.Add(NoPlay("big"));
        actions.Children.Add(MoreButton(game, onPage: true));
        return actions;
    }

    Control HeroCodes(GameInfo game)
    {
        var applied = AppliedNow;
        var label = Ui.Row(6, Ui.Icon("hash", 14, "dimc"), Ui.Text("Fingerprint", "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var counted = applied.Count(a => a.Counts);
        ToolTip.SetTip(label, $"A code for the mods in the game: SHA-256 over each mod's id, build and changed settings, the builds of the plugins that make its files, and the parts that were left out. All: {applied.Count} mod{(applied.Count == 1 ? "" : "s")}. Multiplayer: the {counted} that everyone needs, or that change{(counted == 1 ? "s" : "")} files of those.");
        if (game.Context is null) return Ui.Row(18, label, Ui.Text("Known once the game is found.", "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        if (_record is not null) return Ui.Row(18, label, Ui.Text("Known once you have decided about the record.", "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        Control One(string shown, string name, string code, string tip)
        {
            var row = Ui.Row(7, Ui.Text(shown, "cap", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center), FingerprintLabel(name, code));
            ToolTip.SetTip(row, tip);
            return row;
        }
        return Ui.Row(18, label,
            One("All mods", Fingerprint.AllLabel, Fingerprint.OfAll(applied), "Every mod in the game. The same code: exactly the same mods and settings."),
            One("Multiplayer", Fingerprint.MultiplayerLabel, Fingerprint.Of(applied), "Only the mods that everyone needs. The same code: you can play together."));
    }

    /// <summary>A folder on one line that never wraps (see PathText); a click opens it.</summary>
    /// <param name="what">which folder it is, for the tip: two of them can stand under each other</param>
    Button PathLine(string folder, string? what = null)
    {
        var line = new Button { Content = Ui.Fact("folder", new PathText(folder)), HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        line.Classes.Add("bare");
        line.Classes.Add("quiet");
        ToolTip.SetTip(line, (what is null ? "" : what + "\n") + folder + "\nClick to open the folder");
        line.Click += (_, _) => OpenFolder(folder);
        return line;
    }

    // ---- the fingerprint

    /// <summary>
    /// A fingerprint as a label with a small copy button in it. The text itself can be selected and copied like any other;
    /// a double click takes all of it (the hyphen would end a word).
    /// </summary>
    Border FingerprintLabel(string name, string code, bool usable = true)
    {
        var text = new SelectableTextBlock { Text = code, VerticalAlignment = VerticalAlignment.Center };
        text.Classes.Add("fpc");
        text.DoubleTapped += (_, _) => text.SelectAll();
        var copy = Ui.Btn(null, "copy", "ghost mini", tip: "Copy");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is null) return;
            await Clipboard.SetTextAsync(code);
            Say($"Copied {code}, the {name}.");
            copy.Content = Ui.Icon("check", 13, "okc");
            await Task.Delay(1500);
            copy.Content = Ui.Icon("copy", 13);
        };
        copy.Content = Ui.Icon("copy", 13);
        copy.IsEnabled = usable;
        var label = new Border { Child = Ui.Row(2, text, copy), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        label.Classes.Add("chip");
        label.Classes.Add("copyable");
        return label;
    }

    /// <summary>The two fingerprints, one above the other: on a game's tile in the Library.</summary>
    Grid Fingerprints(IReadOnlyList<AppliedMod> applied, string? classes = null, bool usable = true)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4, ColumnSpacing = 10 };
        void Line(int row, string name, string code, string tip)
        {
            var label = Ui.Text(name, classes, wrap: false);
            label.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(label, tip);
            var value = FingerprintLabel(name, code, usable);
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }
        Line(0, Fingerprint.AllLabel, Fingerprint.OfAll(applied), "Every mod in the game. The same code: exactly the same mods and settings.");
        Line(1, Fingerprint.MultiplayerLabel, Fingerprint.Of(applied), "Only the mods that everyone needs. The same code: you can play together.");
        return grid;
    }

    void ShowCompare()
    {
        _fpResult.Content = CompareResult(out var details);
        _fpHint.Child = details;
        _fpHint.IsVisible = details is not null;
    }

    /// <summary>What a pasted fingerprint, or a pasted list of mods, says about the two games.</summary>
    Control? CompareResult(out Control? details)
    {
        details = null;
        var text = _fpCompare.Trim();
        if (text.Length == 0) return null;
        var mine = AppliedNow;
        if (Fingerprint.ParseReport(text) is { } theirs)
        {
            var differences = Fingerprint.Compare(mine, theirs, _plan?.Held, mod => _manager.SettingsShown(_game!.Game.Key, mod));
            var personal = Fingerprint.ComparePersonal(mine, theirs, mod => _manager.SettingsShown(_game!.Game.Key, mod));
            if (differences.Count == 0 && personal.Count > 0) details = Ui.Bullets(personal.Select(d => (d, false)), small: true);
            if (differences.Count == 0) return theirs.All == Fingerprint.OfAll(mine) ? Ui.Pill("All mods the same", "ok", "check") : Ui.Pill("Same multiplayer mods", "ok", "check");
            details = Ui.Column(6, Ui.Rich(true, $"Theirs is {theirs.Fingerprint}.", " What differs:").With(t => t.Classes.Add("small")),
                Ui.Bullets(differences.Concat(personal).Select(d => (d, false)), small: true));
            return Ui.Pill("Not the same", "warn", "warn");
        }
        if (Fingerprint.ParseCode(text) is not { } their) return Ui.Text("A code looks like 4F62-58BE.", "small t3", wrap: false);
        // a code of theirs that is my multiplayer one means the same mods that everyone needs, whichever of the two they sent
        if (their == Fingerprint.Of(mine)) return Ui.Pill("Same multiplayer mods", "ok", "check");
        if (their == Fingerprint.OfAll(mine)) return Ui.Pill("All mods the same", "ok", "check");
        details = Ui.Text($"{Fingerprint.OnlyACode} They get it with “Copy mod list”, in their game's ⋯ menu. " +
                          $"To play together, compare the {Fingerprint.MultiplayerLabel}: mods that only change someone's own game don't count in it.", "cap");
        return Ui.Pill("Not the same", "warn", "warn");
    }

    // ---- the bar under the page: the only place that speaks about the game's state

    /// <summary>What Apply would change, mod by mod.</summary>
    List<(ModInfo Mod, string Kind)> Waiting()
    {
        var waiting = new List<(ModInfo, string)>();
        foreach (var mod in _mods)
        {
            if (mod.Held is not null)
            {
                if (mod.Applied is not null) waiting.Add((mod, "held"));
            }
            else if (mod.Applied is not { } inGame)
            {
                if (mod.Enabled) waiting.Add((mod, "on"));
            }
            else if (!mod.Enabled) waiting.Add((mod, "off"));
            else if (inGame.ContentId != mod.Package.ContentId) waiting.Add((mod, "another version"));
            else if (inGame.SettingsText != EnabledMod.Of(mod.Package, mod.Settings).ToApplied().SettingsText) waiting.Add((mod, "settings"));
        }
        return waiting;
    }

    /// <summary>A text longer than this may not fit on the bar's line: then "Show details" has all of it.</summary>
    const int BarHolds = 120;

    string WaitingWords(List<(ModInfo Mod, string Kind)> waiting)
    {
        if (waiting.Count == 0) return _plan?.Summary() ?? "";
        if (_mods.All(m => !m.Enabled) && waiting.All(w => w.Kind == "off")) return _plan?.StaysWords is { } stays
            ? "Every mod comes out. " + stays : _plan is { Loose: not null } ? "Every mod comes out. Files that no mod brought stay." : "Every mod comes out: Apply makes it the normal game again.";
        if (waiting.Count <= 3) return string.Join(" · ", waiting.Select(w => $"{w.Mod.Manifest.Name} {w.Kind}"));
        var (on, off) = (waiting.Count(w => w.Kind == "on"), waiting.Count(w => w.Kind == "off"));
        var held = waiting.Count(w => w.Kind == "held");
        var changed = waiting.Count - on - off - held;
        return string.Join(" · ", new[] { (on, "on"), (off, "off"), (changed, "changed"), (held, "held") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
    }

    /// <summary>The mod that a mod which is switched on needs, and that is in the list but switched off: what one click can put right.</summary>
    ModInfo? MissingButHere() =>
        _mods.Where(m => m.Enabled).SelectMany(m => m.Manifest.Requires).Select(r => _mods.FirstOrDefault(x => x.Id == r.Id)).FirstOrDefault(x => x is { Enabled: false });

    /// <summary>
    /// Slides in under the page when there is something to say. On a game's page: changes that wait, what stands in
    /// their way, what just went wrong, or what was just done. On every other page: what was just done there or went
    /// wrong there, like a file that couldn't be added. It can always be closed, and it stays on the page it belongs to.
    /// With nothing to say it is away, and takes no room.
    /// </summary>
    void RenderBar()
    {
        Control? content = null;
        string? tone = null;
        _barStep = null;
        Button Closes() => Ui.Btn(null, "x", "ghost", () =>
        {
            _notice = null;
            RenderBar();
        }, "Close");
        if (_page == "mods" && _game is { } game)
        {
            Button ShowsDetails() => Ui.Btn("Show details", click: ShowDetails);
            var waiting = Waiting();
            Control[] Cancels() => waiting.Any(w => w.Kind != "held") && game.Context is not null
                ? [Ui.Btn("Cancel", classes: "ghost", click: CancelChanges, tip: "Puts your switches and settings back to what is in the game")]
                : [];
            // a button for each mod that is held. When they are many, or there is no room, the details name them all and say where the button is
            var held = _mods.Where(m => m.Held is { Needs: null }).ToList();
            Control[] Anyway(bool detailsToo = false) => held.Count <= 2 && (_barRoomy || !detailsToo) ? [.. held.Select(AnywayButton)] : detailsToo ? [] : [ShowsDetails()];
            var remarks = _plan is null ? 0 : _plan.Warnings.Count() + _plan.Notes.Count;

            if (_applying)
            {
                var spin = new Arc { Width = 14, Height = 14, StartAngle = 0, SweepAngle = 100, StrokeThickness = 2, RenderTransform = new RotateTransform(), RenderTransformOrigin = RelativePoint.Center };
                spin.Classes.Add("spin");
                var ring = new Ellipse { Width = 14, Height = 14, StrokeThickness = 2 };
                ring.Classes.Add("spinring");
                var line = BarLine(new Panel { Children = { ring, spin } }, "Applying…", "", out _barStep);
                content = new Panel { Children = { line, new ProgressBar { IsIndeterminate = true, Height = 2, MinHeight = 2, VerticalAlignment = VerticalAlignment.Top } } };
            }
            else if (_notice is { Bad: true } failed)
            {
                content = BarLine(Ui.Icon("warn", 16, "critc"), "That didn't work", failed.Text.ReplaceLineEndings(" "), out _, ShowsDetails(), Closes());
                tone = "crit";
            }
            else if (game.Context is null)
            {
                // the head says that the game wasn't found, and has the button to find it
            }
            else if (_record is not null)
            {
                // the page asks, above the list (RecordNote)
            }
            else if (_plan is { CanApply: false } blocked)
            {
                var kinds = blocked.Blocking.Select(p => p.Kind).ToHashSet();
                Problem? asked = null;
                Control[] fix = MissingButHere() is { } needed
                    ? [Ui.Btn($"Switch on {needed.Manifest.Name}", classes: "accent", click: () => ToggleMod(needed.Id, true, at: null))]
                    : (kinds.Contains(ProblemKind.UnexpectedFiles) || kinds.Contains(ProblemKind.GameFiles)) && Manager.CanRevert(game)
                        ? [Ui.Btn("Revert to the original game…", "undo", "accent", () => ShowRevert(game))]
                        : blocked.Blocking.FirstOrDefault(p => p.Choices.Count > 0) is { } contested ? UseOneOf(asked = contested, game) : Anyway(detailsToo: true);
                var others = blocked.Blocking.Count() - 1;
                content = asked is null ? BarLine(Ui.Icon("warn", 16, "warnc"), "Can't be applied yet", PlanReport.Brief(blocked), out _, [.. Cancels(), ShowsDetails(), .. fix])
                    : BarLine(Ui.Icon("warn", 16, "warnc"), asked.Choices.Count > 1 ? "Whose is used?" : "Can't be applied yet", PlanReport.Question(asked) + (others > 0 ? $" (and {others} more)" : ""), out _, [.. Cancels(), ShowsDetails(), .. fix]);
                tone = "warn";
            }
            else if (Pending)
            {
                var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(4, 0) };
                dot.Classes.Add("warndot");
                var title = waiting.Count == 0 ? "Changes not applied" : $"{waiting.Count} change{(waiting.Count == 1 ? "" : "s")} not applied";
                var buttons = new List<Control>(Cancels());
                if (remarks > 0) buttons.Add(ShowsDetails());
                buttons.AddRange(Anyway(detailsToo: true));
                if (CanPlay(game, _plan?.Launch)) buttons.Add(Ui.Btn("Apply and play", click: async () => await Apply(thenPlay: true), tip: "Applies, then starts the game"));
                buttons.Add(Ui.Btn("Apply", classes: "accent", click: async () => await Apply(), tip: "Makes the game match your choices").With(b =>
                {
                    b.MinWidth = 88;
                    b.HorizontalContentAlignment = HorizontalAlignment.Center;
                }));
                content = BarLine(dot, title, WaitingWords(waiting) + (remarks > 0 ? $" ({remarks} note{(remarks == 1 ? "" : "s")})" : ""), out _, [.. buttons]);
            }
            else if (_notice is { Bad: false } done)
            {
                content = BarLine(Ui.Icon("check", 16, "okc"), done.Title.Length > 0 ? done.Title : "Done", done.Text.ReplaceLineEndings("  ·  "), out _,
                    [.. Anyway(), .. done.Text.Length > BarHolds || done.Text.Contains('\n') ? [Ui.Btn("Show details", click: () => ShowText(done.Title, done.Text))] : Array.Empty<Control>(), Closes()]);
            }
            else if (held.Count > 0)
            {
                content = BarLine(Ui.Icon("warn", 16, "warnc"), held.Count == 1 ? $"{held[0].Manifest.Name} is held" : $"{held.Count} mods are held",
                    $"The game was updated, and that changed files {(held.Count == 1 ? "it replaces" : "they replace")}.", out _, Anyway());
            }
        }
        else if (_notice is { Bad: true } wrong)
        {
            // no game to speak of here: the whole of what went wrong is one click away, as a text to read and copy
            content = BarLine(Ui.Icon("warn", 16, "critc"), wrong.Title.Length > 0 ? wrong.Title : "That didn't work", wrong.Text.ReplaceLineEndings("  ·  "), out _,
                Ui.Btn("Show details", click: () => ShowText("What went wrong", wrong.Text)), Closes());
            tone = "crit";
        }
        else if (_notice is { Bad: false } said)
        {
            content = BarLine(Ui.Icon("check", 16, "okc"), said.Title.Length > 0 ? said.Title : "Done", said.Text.ReplaceLineEndings("  ·  "), out _,
                // a plugin can have more to say than fits on the line
                _page == "plugin" && (said.Text.Length > BarHolds || said.Text.Contains('\n')) ? [Ui.Btn("Show details", click: () => ShowText(said.Title, said.Text)), Closes()] : [Closes()]);
        }
        if (content is not null) ApplyBarHost.Content = content;      // while it slides away it keeps what it said
        ApplyBar.Classes.Set("warn", tone == "warn");
        ApplyBar.Classes.Set("crit", tone == "crit");
        ApplyBar.Height = content is null ? 0 : 53;      // the bar and the line above it
    }

    /// <summary>
    /// Several mods bring the same thing differently: a button for each that can be let win. The choice goes into the mod
    /// priority. When they are many, or there is no room for more than two, the window with the priority asks instead.
    /// </summary>
    Control[] UseOneOf(Problem contested, GameInfo game)
    {
        if (contested.Choices.Count > (_barRoomy ? 4 : 2)) return [Ui.Btn("Choose…", classes: "accent", click: () => ShowPriority(game))];
        return [.. contested.Choices.Select(choice =>
        {
            var button = Ui.Btn(null, tip: UseTip(contested, choice, game.Game.Key), click: () =>
            {
                _manager.RankOver(game.Game.Key, choice.ModId, choice.Over);
                _notice = null;
                LoadGame();
                Render();
            });
            button.Content = Ui.Text($"Use {choice.Name}'s", wrap: false).With(t => t.MaxWidth = contested.Choices.Count > 2 ? 110 : 170);
            return button;
        })];
    }

    /// <summary>What a choice does, and what is known of the mod's own copy.</summary>
    string UseTip(Problem contested, UseChoice choice, string gameKey)
    {
        var also = _manager.AlsoAbove(gameKey, choice.ModId, choice.Over);
        string NameOf(string id) => _mods.FirstOrDefault(m => m.Id == id)?.Manifest.Name ?? id;
        var copies = contested.Copies.Where(c => c.ModId == choice.ModId).Take(3).Select(c => $"{c.File.Replace("{game}/", "")}: {c.Facts.Value}{PlanReport.SameCopy(contested, c.ModId)}").ToList();
        return $"{choice.Name}'s is used and {(choice.Over.Count == 1 ? NameOf(choice.Over[0]) + "'s is" : $"those of {PlanReport.Names([.. choice.Over.Select(NameOf)])} are")} left out, where they bring the same thing. “Mod priority…” in the game's ⋯ menu changes it again." +
               (also.Count == 0 ? "" : $"\n\nThis also puts {choice.Name} above {PlanReport.Names(also)}, which stood above it: where those differ, {choice.Name}'s is used from then on.") +
               (copies.Count == 0 ? "" : "\n\n" + string.Join('\n', copies));
    }

    /// <summary>For a mod that is held since a game update: puts it in all the same, with the next Apply.</summary>
    Button AnywayButton(ModInfo mod)
    {
        var button = Ui.Btn(null, tip: $"Puts {mod.Manifest.Name} into the updated game, over the files the update brought. If the game doesn't work with it, switch it off and apply.", click: () => LiftHold(mod));
        button.Content = Ui.Row(4, Ui.Text("Apply", wrap: false), Ui.Text(mod.Manifest.Name, wrap: false).With(t => t.MaxWidth = 110), Ui.Text("anyway", wrap: false));
        return button;
    }

    void LiftHold(ModInfo mod)
    {
        if (_game is null) return;
        try
        {
            _manager.ApplyAnyway(_game, mod.Id);
            _notice = null;
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        LoadGame();
        Render();
    }

    static Control BarLine(Control mark, string title, string text, out TextBlock words, params Control[] buttons)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(20, 0, 24, 0) };
        mark.VerticalAlignment = VerticalAlignment.Center;
        mark.Margin = new Thickness(mark.Margin.Left, 0, mark.Margin.Right + 10, 0);
        var name = Ui.Text(title, "b", wrap: false);
        name.VerticalAlignment = VerticalAlignment.Center;
        words = Ui.Text(text, "t2", wrap: false);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(10, 0, 0, 0);
        ToolTip.SetTip(words, text.Length > 0 ? text : null);
        var end = Ui.Row(8, buttons).Margin(10, 0, 0, 0);
        end.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        Grid.SetColumn(words, 2);
        Grid.SetColumn(end, 3);
        grid.Children.Add(mark);
        grid.Children.Add(name);
        grid.Children.Add(words);
        grid.Children.Add(end);
        return grid;
    }

    /// <summary>Under the list, where it moves nothing: what the manager suspects about the game, and in the advanced details how much of it is changed.</summary>
    Control UnderList(GameInfo game)
    {
        var all = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (game.Context is null)
        {
            foreach (var banner in SameGameBanners()) all.Children.Add(banner);
            return all;
        }
        if (_plan?.Loose is { } loose) all.Children.Add(Ui.Fact("info", Ui.Text(loose.Text, "cap")).Margin(2, 0, 0, _adv ? 8 : 0));
        if (!_adv) return all;
        if (_plan is not null && _record is null && _manager.State(game.Context) is var state)
        {
            var kept = state.Files.Values.Count(f => f.Original is not null);
            all.Children.Add(Ui.Fact("info", Ui.Text($"In the game: {state.Files.Count} file{(state.Files.Count == 1 ? "" : "s")} changed, {kept} original{(kept == 1 ? "" : "s")} kept in .gdimm", "cap", wrap: false)).Margin(2, 0, 0, 0));
        }
        // other ids whose mods are shown here, because they turned out to be this game
        foreach (var joined in _manager.JoinedTo(game.Game.Key))
        {
            all.Children.Add(Ui.Row(8,
                Ui.Text($"Also shows the mods made for “{joined}”, which is this game under another id.", "cap").With(t => t.VerticalAlignment = VerticalAlignment.Center),
                Ui.Btn("Separate", classes: "sm", click: () =>
                {
                    _manager.Separate(joined);
                    LoadGame();
                    Render();
                    Say($"{joined} is a game of its own again.");
                }, tip: "Shows those mods as a game of their own again")).Margin(2, 8, 0, 0));
        }
        return all;
    }

    // ---- the list

    (string Text, string? Tone, string? Icon, bool Dot, bool Quiet)? StatusOf(ModInfo mod)
    {
        if (ProblemOf(mod.Id) is { } problem)
            return (problem.Kind switch
            {
                ProblemKind.UnexpectedFiles => "Files in the way",
                ProblemKind.GameFiles => "Other game version",
                ProblemKind.Missing => "Missing requirement",
                ProblemKind.Conflict => "Conflict",
                _ => "Can't be applied",
            }, "warn", "warn", false, false);
        if (mod.Held is not null) return ("Held after update", "warn", "warn", false, false);
        // what the switch already says isn't said again: only what waits for Apply, and what is really in the game
        if (!mod.Enabled) return mod.Applied is null ? null : ("Off after Apply", null, null, true, false);
        if (mod.Applied is null) return ("On after Apply", null, null, true, false);
        if (mod.Applied.ContentId != mod.Package.ContentId) return ($"Now {mod.Applied.Version} in the game", null, null, true, false);
        if (mod.Applied.SettingsText != EnabledMod.Of(mod.Package, mod.Settings).ToApplied().SettingsText) return ("Settings changed", null, null, true, false);
        if (UpdateFor(mod.Id) is { } update) return ($"Update {update.Version}", "accent", "down", false, false);
        return ("In the game", null, null, false, true);
    }

    static (string Short, string Long, string Icon) WhoNeeds(Multiplayer who) => who switch
    {
        Multiplayer.Everyone => ("Everyone", "Everyone who plays together", "people"),
        Multiplayer.Host => ("The host", "Only the host", "person"),
        _ => ("Just you", "Just you", "person"),
    };

    /// <summary>The mods the list shows: what the box above it chooses, and what was typed into the search box.</summary>
    List<ModInfo> ShownMods()
    {
        var query = _query.Trim();
        return [.. _mods.Where(mod =>
        {
            if (query.Length > 0 && !$"{mod.Manifest.Name} {string.Join(' ', mod.Manifest.Authors)} {mod.Id}".Contains(query, StringComparison.OrdinalIgnoreCase)) return false;
            return _filter switch
            {
                "on" => mod.Enabled,
                "prob" => ProblemOf(mod.Id) is not null || mod.Held is not null,
                "up" => UpdateFor(mod.Id) is not null,
                _ => true,
            };
        })];
    }

    Control FilterBox()
    {
        var values = new[] { "all", "on", "prob", "up" };
        var box = new ComboBox
        {
            ItemsSource = new[]
            {
                $"All mods ({_mods.Count})", $"Switched on ({_mods.Count(m => m.Enabled)})",
                $"With problems ({_mods.Count(m => ProblemOf(m.Id) is not null || m.Held is not null)})", $"With updates ({_mods.Count(m => UpdateFor(m.Id) is not null)})",
            },
            SelectedIndex = Math.Max(0, Array.IndexOf(values, _filter)), VerticalAlignment = VerticalAlignment.Center, MinWidth = 136,
        };
        box.Classes.Add("sm");
        ToolTip.SetTip(box, "Which mods the list shows");
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0 || values[box.SelectedIndex] == _filter) return;
            _filter = values[box.SelectedIndex];
            _rowsHost.Content = ModRows();
        };
        return box;
    }

    Control ListHead()
    {
        var titles = new List<string> { "", "Mod" };
        if (!_listNarrow) titles.Add("Who needs it");
        titles.AddRange(["Version", "Status"]);
        if (_adv && !_listNarrow) titles.AddRange(["Size", "Files"]);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(ColumnsNow) };
        for (var i = 0; i < titles.Count; i++)
        {
            var cell = new TextBlock { Text = titles[i], VerticalAlignment = VerticalAlignment.Center };
            if (titles[i] is "Size" or "Files") cell.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(cell, i);
            header.Children.Add(cell);
        }
        var head = new Border { Child = header };
        head.Classes.Add("rowhead");
        return head;
    }

    Control ModRows()
    {
        var rows = ShownMods();
        if (rows.Count == 0)
        {
            Control what = _mods.Count == 0
                ? AddTile("No mods for this game yet", "Drop a .gdimod file here, or click to choose one.").With(t =>
                {
                    (t.Width, t.Height) = (420, 120);
                    t.HorizontalAlignment = HorizontalAlignment.Center;
                })
                : Ui.Text("No mods match. Clear the search or choose “All mods”.", "t2").With(t => t.TextAlignment = TextAlignment.Center);
            return new Border { Child = what, Padding = new Thickness(20, 30) }.With(b => b.Classes.Add("line"));
        }
        var list = new StackPanel();
        foreach (var mod in rows)
        {
            var id = mod.Id;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(ColumnsNow) };
            var column = 0;
            void Cell(Control control, bool right = false)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                if (right) control.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(control, column++);
                grid.Children.Add(control);
            }
            ToggleButton? toggle = null;
            toggle = Ui.Switch(mod.Enabled, on => ToggleMod(id, on, toggle), mod.Enabled ? "Switch off" : "Switch on");
            toggle.HorizontalAlignment = HorizontalAlignment.Center;
            Cell(toggle);
            // under the name: what the mod is, in a line; in the advanced details the name the manager knows it by
            var under = _adv ? Ui.Text(mod.Id, "mono t3", wrap: false) : Ui.Text(mod.Manifest.Description.ReplaceLineEndings(" "), "small t3", wrap: false);
            Cell(Ui.Column(0, Ui.Text(mod.Manifest.Name, "dimoff", wrap: false), under).Margin(0, 6, 12, 6));
            if (!_listNarrow)
            {
                var who = WhoNeeds(mod.Manifest.Multiplayer);
                var local = mod.Manifest.Multiplayer == Multiplayer.Local;
                Cell(Ui.Row(6, Ui.Icon(who.Icon, 13, local ? "dimc" : "softc"), Ui.Text(who.Short, local ? "small t3" : "cap", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center)));
            }
            Cell(Ui.Text(mod.Manifest.Version.ToString(), "cap", wrap: false).With(t => ToolTip.SetTip(t, mod.Manifest.Version.ToString())));
            Control status = StatusOf(mod) switch
            {
                null => new Panel(),
                { Quiet: true } quiet => Ui.Row(5, Ui.Icon("check", 12, "okc"), Ui.Text(quiet.Text, "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center)),
                { } said => Ui.Pill(said.Text, said.Tone, said.Icon, ProblemOf(id)?.Message ?? mod.Held?.Message, said.Dot),
            };
            Cell(status);
            if (_adv && !_listNarrow)
            {
                Cell(Ui.Text(Ui.Size(mod.Package.InstalledSize), "cap", wrap: false), right: true);
                Cell(Ui.Text(mod.Package.InstalledFiles.ToString(), "cap", wrap: false), right: true);
            }
            var selected = _sel == id && _selPlugin is null;
            var mark = new Border { IsVisible = selected };
            mark.Classes.Add("mark");
            mark.Classes.Add("tall");
            var row = new Border { Child = new Panel { Children = { grid, mark } }, Tag = id };
            row.Classes.Add("row");
            if (selected) row.Classes.Add("selected");
            if (!mod.Enabled) row.Classes.Add("off");
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) Select(id);
            };
            list.Children.Add(row);
        }
        return list;
    }

    /// <summary>The plugins for this game as they are listed under its mods: those that were added, then those that weren't or were changed since.</summary>
    List<(PluginInfo Plugin, StrayPlugin? Stray)> PluginsHere(GameInfo game) =>
        [.. _manager.PluginsFor(game.Game.Key).Select(p => (p, (StrayPlugin?)null)), .. _manager.StrayPlugins().Where(s => _manager.Canon(s.Plugin.Game.Key) == game.Game.Key).Select(s => (s.Plugin, (StrayPlugin?)s))];

    /// <summary>
    /// Under the mods: the plugins for this game, in rows with the columns of the list above. They run without being asked, so they
    /// are seen and switched here too, and not only under Settings. Null for a game with none.
    /// </summary>
    Control? PluginRows(GameInfo game)
    {
        var here = PluginsHere(game);
        if (here.Count == 0) return null;
        var pages = _plugins.PagesFor(game).ToLookup(p => p.Plugin.Id);
        var list = new StackPanel();
        void Row(PluginInfo plugin, Control? toggle, Control under, string? state, string? tip, bool warn = false)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(ColumnsNow) };
            void Cell(int column, Control control)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, column);
                grid.Children.Add(control);
            }
            if (toggle is not null) Cell(0, toggle.With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
            var name = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Background = Brushes.Transparent };
            name.Children.Add(Ui.Icon("plug", 14, "softc").With(i => i.HorizontalAlignment = HorizontalAlignment.Left));
            var title = Ui.Text(plugin.Name, "dimoff", wrap: false);
            Grid.SetColumn(title, 1);
            Grid.SetColumn(under, 1);
            Grid.SetRow(under, 1);
            name.Children.Add(title);
            name.Children.Add(under);
            if (plugin.Description.Length > 0) ToolTip.SetTip(title, plugin.Description);
            Cell(1, name.Margin(0, 6, 12, 6));
            var version = _listNarrow ? 2 : 3;
            Cell(version, Ui.Text(plugin.Version.ToString(), "cap", wrap: false).With(t => ToolTip.SetTip(t, plugin.Version.ToString())));
            if (state is not null) Cell(version + 1, Ui.Text(state, warn ? "small warn" : "small t3").With(t =>
            {
                ToolTip.SetTip(t, tip);
                if (tip is null) Follows(t, plugin.Id);      // it changes by itself
            }));
            var selected = _selPlugin == plugin.Location;
            var mark = new Border { IsVisible = selected };
            mark.Classes.Add("mark");
            mark.Classes.Add("tall");
            var row = new Border { Child = new Panel { Children = { grid, mark } }, Tag = plugin.Location };
            row.Classes.Add("row");
            if (selected) row.Classes.Add("selected");
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) SelectPlugin(plugin.Location);
            };
            if (_manager.PluginOff(plugin.Id) || toggle is null) row.Classes.Add("off");
            if (list.Children.Count == 0) row.BorderThickness = default;      // the card's own frame is the line above it
            list.Children.Add(row);
        }
        static Button Link(string text, string tip, Action click)
        {
            var link = new Button { Content = Ui.Text(text, "small accent", wrap: false), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-3, 0, 9, 0) };      // the word itself stands under the name
            link.Classes.Add("bare");
            link.Classes.Add("link");
            ToolTip.SetTip(link, tip);
            link.Click += (_, _) => click();
            return link;
        }
        foreach (var (plugin, _) in here.Where(p => p.Stray is null))
        {
            var id = plugin.Id;
            var (off, running) = (_manager.PluginOff(id), _plugins.Get(id));
            var its = pages[id].ToList();
            Control under;
            if (its.Count > 0)
            {
                var links = new WrapPanel();
                foreach (var (_, index, page) in its) links.Children.Add(Link(page.Title, "Opens this page of the plugin", () => OpenPluginPage(id, index)));
                under = links;
            }
            else under = Ui.Text(off || running?.Error is not null ? plugin.Description.ReplaceLineEndings(" ")
                : running?.Instance is Gdimm.Plugins.IFileMaker or Gdimm.Plugins.IFileBuilder ? "Makes files for mods"
                : game.Context is null ? "Its pages are here when the game is found" : "Has no pages", "small t3", wrap: false);
            var waits = running is null ? null : WaitingWords(running);
            var (state, tip) = waits is not null ? (off ? "Stops when its pages are closed, or at the next start" : its.Count > 0 ? "A newer build waits: reload it on its page" : "A newer build waits: reload it under Settings", waits)
                : !off && running?.Error is { } error ? ("Couldn't be started", error) : (_plugins.Status(id).Words, default(string?));
            Row(plugin, PluginSwitch(plugin), under, state, tip, warn: tip is not null);
        }
        foreach (var stray in here.Select(p => p.Stray).OfType<StrayPlugin>())
            Row(stray.Plugin, null, Link("Add or remove it under Settings", "Opens the Settings, where the plugins are listed", () => Go("options")),
                stray.Changed ? "Changed since you added it: not loaded" : "Not added by you: not loaded", stray.Folder);
        var card = Ui.Card(list, round: true);
        card.ClipToBounds = true;
        return Ui.Column(0, Ui.Text("Plugins", "small t3").Margin(12, 14, 12, 4), card);
    }

    void Select(string id)
    {
        if (_sel == id && _selPlugin is null) return;
        var fromPlugin = _selPlugin is not null;
        (_sel, _selPlugin) = (id, null);
        _rowsHost.Content = ModRows();
        if (fromPlugin && _game is not null) _pluginsHost.Content = PluginRows(_game);
        ShowPane();
    }

    /// <summary>A plugin takes the selection from the mods. Which mod had it is remembered: it has it again when the plugin goes.</summary>
    void SelectPlugin(string folder)
    {
        if (_selPlugin == folder || _game is null) return;
        var fromMod = _selPlugin is null;
        _selPlugin = folder;
        if (fromMod) _rowsHost.Content = ModRows();
        _pluginsHost.Content = PluginRows(_game);
        ShowPane();
    }

    string OffWords(string pluginId) => _plugins.Status(pluginId).Tip;

    /// <summary>Above the details of a plugin in the list: why it doesn't run, or not as it is installed, and what can be done about it.</summary>
    Control? PluginNote(PluginInfo plugin, StrayPlugin? stray)
    {
        static Button Small(string label, Action click) => Ui.Btn(label, classes: "sm", click: click).With(b => b.HorizontalAlignment = HorizontalAlignment.Left);
        var running = _plugins.Get(plugin.Id);
        if (stray is not null) return Ui.Note("warn", Ui.Text(stray.Explained, "small"), Small("Open Settings", () => Go("options")));
        if (running is not null && WaitingWords(running) is { } waits)
            return Ui.Note("warn", Ui.Text(waits, "small"), Small(_manager.PluginOff(plugin.Id) ? "Close its pages" : "Reload plugin", () => ReloadPlugin(plugin.Id)));
        if (_manager.PluginOff(plugin.Id)) return Ui.Note(null, Ui.Text($"{_plugins.Status(plugin.Id).Words}. {OffWords(plugin.Id).TrimEnd('.')}. The switch in its row turns it on.", "small"));
        return running?.Error is { } error ? Ui.Note("crit", Ui.Text($"It couldn't be started: {error}", "small")) : null;
    }

    /// <summary>Up and Down walk the list and the plugins under it, Space switches what is selected: when no box or button has the keyboard.</summary>
    void OnListKey(object? sender, KeyEventArgs e)
    {
        if (_page != "mods" || _game is null || _shownGame != _game.Game.Key || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key is not (Key.Up or Key.Down or Key.Space)) return;
        var focus = FocusManager?.GetFocusedElement();
        if (focus is TextBox or ComboBox or ComboBoxItem or NumericUpDown or MenuItem or KeyPicker) return;
        if (e.Key == Key.Space && focus is Button) return;
        var rows = ShownMods();
        var plugins = PluginsHere(_game);
        var at = _selPlugin is null ? rows.FindIndex(m => m.Id == _sel) : plugins.FindIndex(p => p.Plugin.Location == _selPlugin) is >= 0 and var p ? rows.Count + p : -1;
        if (e.Key == Key.Space)
        {
            if (at < 0) return;
            e.Handled = true;
            if (at >= rows.Count)
            {
                // one that isn't loaded because nobody added it has no switch
                var tag = SwitchTag(plugins[at - rows.Count].Plugin.Id);
                if (plugins[at - rows.Count].Stray is null && _pluginsHost.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(t => Equals(t.Tag, tag)) is { } its) its.IsChecked = its.IsChecked != true;
                return;
            }
            ToggleMod(rows[at].Id, !rows[at].Enabled, at: null);
            return;
        }
        if (rows.Count + plugins.Count == 0) return;
        e.Handled = true;
        var to = Math.Clamp(at + (e.Key == Key.Down ? 1 : -1), 0, rows.Count + plugins.Count - 1);
        if (to < rows.Count) Select(rows[to].Id);
        else SelectPlugin(plugins[to - rows.Count].Plugin.Location);
        Dispatcher.UIThread.Post(() => (_selPlugin is null ? _rowsHost : _pluginsHost).GetVisualDescendants().OfType<Border>().FirstOrDefault(c => Equals(c.Tag, _selPlugin ?? _sel))?.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <param name="at">the switch that was clicked: it moves first, and the page follows when it has arrived</param>
    void ToggleMod(string id, bool on, Control? at)
    {
        if (_game is null) return;
        var key = _game.Game.Key;
        (_sel, _selPlugin) = (id, null);
        _notice = null;
        if (on)
        {
            // what the mod needs is switched on with it
            var also = _manager.EnableWithRequirements(key, id);
            if (also.Count > 0)
                Say($"{_mods.First(m => m.Id == id).Manifest.Name} needs {string.Join(" and ", _mods.Where(m => also.Contains(m.Id)).Select(m => m.Manifest.Name))}, so that is switched on too.");
        }
        else if (_manager.Disable(key, id) is { Count: > 0 } idle)
            Say($"{string.Join(" and ", _mods.Where(m => idle.Contains(m.Id)).Select(m => m.Manifest.Name))} {(idle.Count == 1 ? "was" : "were")} only on because another mod needed {(idle.Count == 1 ? "it" : "them")}, so {(idle.Count == 1 ? "that is" : "those are")} switched off too.");
        LoadGame();
        if (at is null) RefreshMods();
        else DispatcherTimer.RunOnce(RefreshMods, TimeSpan.FromMilliseconds(150));
    }

    /// <summary>Every switch off. The game follows with Apply, like any other change.</summary>
    void AllOff(GameInfo game)
    {
        _manager.SetEnabledIds(game.Game.Key, []);
        _notice = null;
        PickGame(game.Game.Key);
        LoadGame();
        RefreshMods();
        if (game.Context is not null && AppliedNow.Count > 0) Say($"Every mod is switched off. Apply {(_plan is { StaysWords: not null } or { Loose: not null } ? "takes them out" : "makes it the normal game again")}; Cancel puts the switches back.");
        else Say("Every mod is switched off.");
    }

    /// <summary>The player's choices go back to what is in the game.</summary>
    void CancelChanges()
    {
        if (_game is null) return;
        try
        {
            _manager.BackToApplied(_game);
            _notice = null;
            Say("Your switches and settings are back to what is in the game.");
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        LoadGame();
        RefreshMods();
    }

    // ---- the selected mod, or plugin

    void ShowPane()
    {
        var plugin = _selPlugin is null || _game is null ? default : PluginsHere(_game).FirstOrDefault(p => p.Plugin.Location == _selPlugin);
        _paneHost.Content = plugin.Plugin is null ? ModPane() : PluginPane(plugin.Plugin, plugin.Stray is null ? _plugins.Get(plugin.Plugin.Id) : null, plugin.Stray, PluginNote(plugin.Plugin, plugin.Stray));
        // another mod starts at its top; the same one stays where the player was reading
        var shown = _selPlugin ?? _sel;
        if (_paneMod != shown && _paneScroll is not null) _paneScroll.Offset = default;
        _paneMod = shown;
        Dispatcher.UIThread.Post(Stick, DispatcherPriority.Loaded);
    }

    Control ModPane()
    {
        var mod = _mods.FirstOrDefault(m => m.Id == _sel);
        if (mod is null || _game is null) return Ui.Text("Select a mod to see what it does.", "t3").Margin(16, 0, 16, 0);
        var m = mod.Manifest;
        if (_tab == "settings" && m.Settings.Count == 0) _tab = "about";
        var pane = new StackPanel();

        var head = new DockPanel();
        var buttons = Ui.Row(8,
            Ui.Btn(null, "folder", "ghost sm", () => OpenFolder(System.IO.Path.GetDirectoryName(mod.Package.Location)!), "Show the mod's file in its folder"),
            Ui.Btn(null, "trash", "ghost sm", () => RemoveMod(mod), _manager.VersionsOf(_game.Game.Key, mod.Id).Count > 1 ? $"Remove version {m.Version} from your list" : "Remove from your list"));
        buttons.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(Ui.Column(1, Ui.Text(m.Name, "h3"), Ui.Text(m.Authors.Count > 0 ? "by " + string.Join(", ", m.Authors) : mod.Id, "cap")));
        head.Margin = new Thickness(16, 0);
        pane.Children.Add(head);

        // About, Settings, Files: a word each, with a line under the one that shows
        var changed = EnabledMod.Of(mod.Package, mod.Settings).NonDefaultSettings().Count;
        Button Tab(string value, string label, int count = 0, bool dot = false)
        {
            var on = _tab == value;
            var words = Ui.Row(6, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            if (count > 0) words.Children.Add(Ui.Text(count.ToString(), "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (dot) words.Children.Add(new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center }.With(e => e.Classes.Add("accentdot")).With(e => ToolTip.SetTip(e, $"{changed} setting{(changed == 1 ? "" : "s")} changed")));
            var line = new Border { Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -1), IsVisible = on };
            line.Classes.Add("mark");
            line.Width = double.NaN;
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
            var tab = new Button { Content = new Panel { Children = { words, line } }, VerticalContentAlignment = VerticalAlignment.Stretch };
            tab.Classes.Add("bare");
            tab.Classes.Add("tab");
            if (on) tab.Classes.Add("on");
            tab.Click += (_, _) =>
            {
                if (_tab == value) return;
                _tab = value;
                if (_paneScroll is not null) _paneScroll.Offset = default;
                ShowPane();
            };
            return tab;
        }
        var tabs = Ui.Row(0, Tab("about", "About"));
        if (m.Settings.Count > 0) tabs.Children.Add(Tab("settings", "Settings", m.Settings.Count, changed > 0));
        tabs.Children.Add(Tab("files", "Files"));
        // the line under the tabs goes from edge to edge of the card, so the sides get their room part by part
        var under = new Border { Child = tabs, BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(16, 0) };
        under.Classes.Add("line");
        pane.Children.Add(under);

        Control body = _tab switch
        {
            "settings" => PaneSettings(mod),
            "files" => PaneFiles(mod),
            _ => PaneAbout(mod),
        };
        pane.Children.Add(body.Margin(16, 0, 16, 0));
        return pane;
    }

    Control PaneAbout(ModInfo mod)
    {
        var m = mod.Manifest;
        var key = _game!.Game.Key;
        var about = new StackPanel();
        if (m.Description.Length > 0) about.Children.Add(Ui.Text(m.Description, "t2"));
        if (m.Changes.Count > 0) about.Children.Add(Ui.Bullets(m.Changes.Select(c => (c, false))).Margin(0, 8, 0, 0));

        if (_downloads.FirstOrDefault(d => d.Item is { Kind: "mod" } a && a.Id == mod.Id && a.GameKey == key) is { Item: { } newer })
        {
            var line = new DockPanel();
            var get = Ui.Btn("Get it", "down", "accent sm", () => Go("downloads"));
            DockPanel.SetDock(get, Dock.Right);
            line.Children.Add(get);
            line.Children.Add(Ui.Rich(false, "Version ", newer.Version.ToString(), " is out.").With(t =>
            {
                t.Classes.Add("small");
                t.VerticalAlignment = VerticalAlignment.Center;
            }));
            about.Children.Add(Ui.Note(null, line));
        }
        if (m.Version.Label is { } label && label.StartsWith("dev", StringComparison.Ordinal))
            about.Children.Add(Ui.Note("warn", Ui.Rich(true, "A test build, not a release. ", "Friends need this exact file to get the same fingerprint.").With(t => t.Classes.Add("small"))));
        if (mod.Held is { } held)
            about.Children.Add(Ui.Note("warn", Ui.Text(held.Message, "small"),
                Ui.Btn("Apply anyway", classes: "sm", click: () => LiftHold(mod), tip: held.Needs is null ? "Puts it into the updated game, over the files the update brought" : $"Puts it into the updated game, and {held.Needs} with it")
                    .With(b => b.HorizontalAlignment = HorizontalAlignment.Left)));
        if (mod.Applied is { } inGame && inGame.ContentId != mod.Package.ContentId && mod.Enabled)
            about.Children.Add(Ui.Note("warn", Ui.Text($"The game still has {inGame.Version}. Apply puts this one in.", "small")));

        // the versions that were added are kept: going back after a bad update is choosing it here
        var versions = _manager.VersionsOf(key, mod.Id);
        Control version = new SelectableTextBlock { Text = m.Version.ToString(), TextWrapping = TextWrapping.Wrap };
        if (versions.Count > 1)
        {
            var labels = versions.Select((v, i) => v.Manifest.Version + (mod.Applied is { } a && a.ContentId == v.ContentId ? " · in the game" : i == 0 ? " · newest" : "")).ToList();
            var choose = Ui.Combo(labels, versions.ToList().IndexOf(mod.Package), i =>
            {
                _manager.UseVersion(key, mod.Id, versions[i].Manifest.Version.ToString());
                LoadGame();
                Dispatcher.UIThread.Post(RefreshMods);
                Say($"{m.Name} {versions[i].Manifest.Version} is the version in use." + (mod.Enabled ? " Apply puts it in the game." : ""));
            });
            choose.Classes.Add("sm");
            ToolTip.SetTip(choose, $"{versions.Count} versions are on this PC. Which of them stay is under “Versions” below.");
            version = choose;
        }
        Control needs;
        if (m.Requires.Count + m.RequiresPlugins.Count == 0) needs = Ui.Text("Nothing else", "t3");
        else
        {
            var wrap = new WrapPanel();
            foreach (var requirement in m.Requires)
            {
                var other = _mods.FirstOrDefault(x => x.Id == requirement.Id);
                var button = Ui.Btn((other?.Manifest.Name ?? requirement.Id + " (not in your list)") + (requirement.Range is null ? "" : " " + requirement.Range.ToString()!.Replace(">=", "≥ ")), classes: "req",
                    tip: other is null ? "Ask whoever gave you the mod for it" : "Show this mod");
                if (mod.Enabled && other is not { Enabled: true }) button.Classes.Add("missing");
                if (other is not null) button.Click += (_, _) => Select(other.Id);
                wrap.Children.Add(button.Margin(0, 0, 5, 0));
            }
            foreach (var requirement in m.RequiresPlugins)
            {
                var plugin = _manager.PluginsFor(key).FirstOrDefault(p => p.Id == requirement.Id);
                wrap.Children.Add(Ui.Text($"the plugin {plugin?.Name ?? requirement.Id}{(requirement.Range is null ? "" : " " + requirement.Range.ToString().Replace(">=", "≥ "))}{(plugin is not null && _manager.PluginOff(plugin.Id) ? " (switched off)" : "")}", "t3").Margin(0, 0, 5, 0));
            }
            needs = wrap;
        }
        about.Children.Add(Ui.Kv([
            ("Version", version),
            .. m.MadeFor is not { } madeFor ? [] : ((string, Control)[])[("Made for", new SelectableTextBlock { Text = madeFor, TextWrapping = TextWrapping.Wrap })],
            ("Who needs it", new SelectableTextBlock { Text = WhoNeeds(m.Multiplayer).Long, TextWrapping = TextWrapping.Wrap }),
            ("Size", new SelectableTextBlock { Text = Ui.Size(mod.Package.InstalledSize) }),
            ("Needs", needs),
            ("Signature", new SelectableTextBlock { Text = _manager.SignatureOf(mod.Package), TextWrapping = TextWrapping.Wrap }),
            .. HomepageRow(m.Homepage)]).Margin(0, 14, 0, 0));

        if (m.AfterInstall is { Length: > 0 } after)
        {
            about.Children.Add(Ui.Sec("After applying"));
            about.Children.Add(Ui.Text(after, "t2"));
        }
        if (m.Docs.Count > 0)
        {
            about.Children.Add(Ui.Sec("Documents"));
            for (var i = 0; i < m.Docs.Count; i++)
            {
                var index = i;
                var doc = m.Docs[i];
                about.Children.Add(DocButton(doc.Title, doc.File + " · " + Ui.Size(mod.Package.Files[doc.File].Size), () =>
                {
                    _docMod = mod.Id;
                    _docIndex = index;
                    _docQuery = "";
                    _docSource = false;
                    Go("reader");
                }).Margin(0, i == 0 ? 0 : 5, 0, 0));
            }
        }
        if (versions.Count > 1) AddVersions(about, mod);
        return about;
    }

    /// <summary>The address a maker gave as the home of a mod or plugin. Only a web address is something to click: the text is a stranger's, and the system would open anything.</summary>
    (string Key, Control Value)[] HomepageRow(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return [];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return [("Homepage", new SelectableTextBlock { Text = Manifest.Clean(address), TextWrapping = TextWrapping.Wrap })];
        return [("Homepage", Ui.Btn(uri.Host + (uri.AbsolutePath == "/" ? "" : uri.AbsolutePath), classes: "req", click: () => OpenAddress(uri.AbsoluteUri), tip: "Opens " + uri.AbsoluteUri).With(b => b.HorizontalAlignment = HorizontalAlignment.Left))];
    }

    /// <summary>The mod's versions on this PC: what each takes, why it stays, and a pin for those that are to stay whatever the limit says.</summary>
    void AddVersions(StackPanel about, ModInfo mod)
    {
        var game = _game!;
        about.Children.Add(Ui.Sec("Versions"));
        var limit = _manager.VersionLimit;
        about.Children.Add(Ui.Text("The one in use, the newest, the one before it and pinned ones are always kept. " +
            (limit.Bytes is null ? "Older ones are kept too, as Settings says." : limit.Bytes == 0 ? "Older ones go when a new one is added, as Settings says." : $"Older ones may take {limit.Label} together; Settings has that limit."), "small t3").Margin(0, 0, 0, 6));
        foreach (var version in _manager.JudgeVersions(game, mod.Id))
        {
            var pinned = version.Why.Contains("pinned");
            var pin = Ui.Btn(pinned ? "Unpin" : "Pin", classes: "sm", click: () =>
            {
                try
                {
                    _manager.SetPinned(game.Game.Key, mod.Id, version.Version, !pinned);
                    Say(pinned ? $"{mod.Manifest.Name} {version.Version} is not pinned any more." : $"{mod.Manifest.Name} {version.Version} is kept until you remove it.");
                }
                catch (GdimmException e)
                {
                    _notice = new(e.Message, true);
                }
                Dispatcher.UIThread.Post(RefreshMods);
            }, tip: pinned ? "Let the limit for older versions decide about it again" : "Keep this version, whatever the limit for older versions is");
            pin.VerticalAlignment = VerticalAlignment.Center;
            var why = version.Older ? version.Goes ? "older, over the limit" : "older" : string.Join(", ", version.Why);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            line.Children.Add(Ui.Column(0, Ui.Text(version.Version, wrap: false), Ui.Text($"{Ui.Size(version.Size)} · {why}", pinned ? "small accent" : "small t3", wrap: false)).With(c => c.VerticalAlignment = VerticalAlignment.Center));
            Grid.SetColumn(pin, 1);
            line.Children.Add(pin);
            about.Children.Add(new Border { Child = line }.With(b => b.Classes.Add("setting")));
        }
    }

    /// <summary>The mod's options, saved as they are changed; the game gets them with the next Apply.</summary>
    Control PaneSettings(ModInfo mod)
    {
        var m = mod.Manifest;
        var key = _game!.Game.Key;
        var enabled = EnabledMod.Of(mod.Package, _manager.SettingsOf(key, m.Id));
        var values = enabled.Settings;
        var changed = enabled.NonDefaultSettings().Count;
        var written = WrittenBy(m);
        var keys = m.Settings.Where(d => d.Type == SettingType.Key).ToList();
        var settings = new StackPanel();

        string? section = null;
        var sections = m.Settings.Any(d => d.Section.Length > 0);
        var first = false;
        foreach (var def in m.Settings)
        {
            var title = def.Section.Length > 0 ? def.Section : "General";
            if (sections && title != section)
            {
                settings.Children.Add(Ui.Sec(title).With(t => t.Margin = new Thickness(0, settings.Children.Count == 0 ? 4 : 16, 0, 6)));
                first = true;
            }
            section = title;
            var value = values[def.Id];
            // in a mod that only changes one's own game every setting is one's own, and there is nothing to tell apart
            var personal = def.Personal && m.Multiplayer == Multiplayer.Everyone;
            Control label = Ui.Text(def.Label);
            if (personal)
            {
                var only = Ui.Row(5, Ui.Icon("person", 12, "dimc"), Ui.Text("only you", "small t3", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
                ToolTip.SetTip(only, "Friends can have another value: it doesn't count in the multiplayer fingerprint");
                label = new WrapPanel { Children = { label.Margin(0, 0, 9, 0), only } };
            }
            var words = Ui.Column(0, label);
            if (!string.IsNullOrEmpty(def.Note)) words.Children.Add(Ui.Text(def.Note, "small t3"));
            if (def.Type == SettingType.Key && keys.FirstOrDefault(o => o.Id != def.Id && values[o.Id] == value) is { } same) words.Children.Add(Ui.Text($"Same key as “{same.Label}”", "small warn"));
            if (value != def.Default) words.Children.Add(Ui.Text($"Changed. Default: {(def.Default.Length == 0 ? "empty" : def.Shown(def.Default))}", "small accent"));
            if (_adv)
                foreach (var w in written.Where(w => w.Value.Contains("{setting." + def.Id + "}")))
                    words.Children.Add(Ui.Text($"{w.File.Rel.Split('/')[^1]} [{w.Section}] {w.Key}={Rendered(m, values, w.Value)}", "mono t3"));
            words.VerticalAlignment = VerticalAlignment.Center;
            var control = Editor(key, m.Id, def, value);
            // a text, or a choice between long sentences, gets the whole width under its name
            var wide = def.Type == SettingType.Text || (def.Type == SettingType.Choice && def.Choices.Any(c => c.Label.Length > 22));
            var grid = wide ? new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4 } : new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            if (wide)
            {
                control.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetRow(control, 1);
            }
            else
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, 1);
            }
            grid.Children.Add(words);
            grid.Children.Add(control);
            var row = new Border { Child = grid };
            row.Classes.Add("setting");
            if (first) row.Classes.Add("first");                                         // right under the name of its part: no line between
            else if (settings.Children.Count == 0) row.BorderThickness = default;        // the first of all: the tabs' line is above it already
            first = false;
            settings.Children.Add(row);
        }

        var reset = Ui.Btn("Reset to defaults", "refresh", "sm", () =>
        {
            foreach (var def in m.Settings) _manager.SetSetting(key, m.Id, def.Id, null);
            LoadGame();
            RefreshMods();
            Say($"{m.Name}: every setting is back at its default.");
        });
        reset.IsEnabled = changed > 0;
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        var foot = new Border
        {
            Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(0, 10, 0, 0),
            Child = Ui.Column(8, Ui.Text("Saved as you go; Apply puts them in the game." + (m.Multiplayer == Multiplayer.Everyone ? " Everyone who plays together needs the same values" + (m.Settings.Any(d => d.Personal) ? ", but for those marked “only you”." : ".") : ""), "small t3"), reset),
        };
        foot.Classes.Add("line");
        settings.Children.Add(foot);
        return settings;
    }

    /// <summary>Where each setting ends up, from the mod's ini steps.</summary>
    static List<(TargetPath File, string Section, string Key, string Value)> WrittenBy(Manifest m) =>
        [.. m.Install.OfType<IniOp>().SelectMany(op => op.Set.Select(s => (op.File, s.Section, s.Key, s.Value)))];

    static string Rendered(Manifest m, IReadOnlyDictionary<string, string> values, string template) => Regex.Replace(template, @"\{setting\.([A-Za-z0-9_]+)\}", x =>
        m.Settings.FirstOrDefault(d => d.Id == x.Groups[1].Value) is { } d ? d.Render(values[d.Id]) : x.Value);

    Control Editor(string gameKey, string modId, SettingDef def, string value)
    {
        void Save(string? newValue)
        {
            try
            {
                _manager.SetSetting(gameKey, modId, def.Id, newValue);
                _notice = null;
            }
            catch (GdimmException e)
            {
                _notice = new(e.Message, true);
            }
            LoadGame();
            // draw again once the click or key press that caused this is over
            Dispatcher.UIThread.Post(RefreshMods);
        }
        switch (def.Type)
        {
            case SettingType.Boolean:
                return Ui.Switch(value == "true", on => Save(on ? "true" : "false"));
            case SettingType.Choice:
                return Ui.Combo([.. def.Choices.Select(c => c.Label)], def.Choices.ToList().FindIndex(c => c.Value == value), i => Save(def.Choices[i].Value));
            case SettingType.Integer:
                var number = new NumericUpDown { Value = decimal.Parse(value), Minimum = def.Min ?? long.MinValue, Maximum = def.Max ?? long.MaxValue, Increment = 1, FormatString = "0", Width = 112 };
                number.ValueChanged += (_, _) =>
                {
                    if (number.Value is { } v && ((long)v).ToString() != value) Save(((long)v).ToString());
                };
                return number;
            case SettingType.Key:
                return new KeyPicker(int.Parse(value), code => Save(code.ToString()));
            default:
                var box = new TextBox { Text = value };
                void Commit()
                {
                    if ((box.Text ?? "") != value) Save(box.Text ?? "");
                }
                box.LostFocus += (_, _) => Commit();
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter) Commit();
                };
                return box;
        }
    }

    /// <summary>What the mod does to the game's files, what its settings write, and what the manager knows it by.</summary>
    Control PaneFiles(ModInfo mod)
    {
        var m = mod.Manifest;
        var files = new StackPanel();
        files.Children.Add(Ui.Sec("What it changes").With(t => t.Margin = new Thickness(0, 2, 0, 6)));
        files.Children.Add(m.Install.Count > 0 ? Ui.Bullets(WhatChanges(mod), small: true)
            : Ui.Text(m.Requires.Count > 0 ? "Nothing by itself: it switches on the mods it needs." : "Nothing.", "small t3"));

        var written = WrittenBy(m);
        if (written.Count > 0)
        {
            var values = EnabledMod.Of(mod.Package, mod.Settings).Settings;
            var text = new System.Text.StringBuilder();
            foreach (var file in written.GroupBy(w => w.File.ToString()))
            {
                text.Append("; ").Append(file.Key.Replace("{game}/", "", StringComparison.Ordinal)).Append('\n');
                foreach (var part in file.GroupBy(w => w.Section))
                {
                    if (part.Key.Length > 0) text.Append('[').Append(part.Key).Append("]\n");
                    foreach (var line in part) text.Append(line.Key).Append('=').Append(Rendered(m, values, line.Value)).Append('\n');
                }
                text.Append('\n');
            }
            files.Children.Add(Ui.Sec("What its settings write"));
            var block = new Border { Child = new SelectableTextBlock { Text = text.ToString().TrimEnd(), TextWrapping = TextWrapping.Wrap }.With(t => t.Classes.Add("mono")) };
            block.Classes.Add("codeblock");
            block.Padding = new Thickness(10, 8);
            files.Children.Add(block);
        }

        files.Children.Add(Ui.Sec("Technical details"));
        files.Children.Add(Ui.Kv(true,
            ("Mod ID", m.Id),
            ("Build", mod.Package.ContentId),
            ("Files", mod.Package.InstalledFiles.ToString()),
            ("File", System.IO.Path.GetFileName(mod.Package.Location)),
            ("Commit", m.SourceCommit ?? "not recorded"),
            ("In the game", mod.Applied is null ? "no" : $"{mod.Applied.Version} (build {mod.Applied.ContentId})"),
            ("Updates", m.Updates ?? _manager.SourceOf("mod", m.Id, m.Game.Key) ?? "no address given")));
        return files;
    }

    /// <summary>
    /// The bin. A mod that is in the game can't leave the list yet: then the bin says so, and offers the step that is missing,
    /// instead of standing there greyed out.
    /// </summary>
    void RemoveMod(ModInfo mod)
    {
        if (_game is not { } game) return;
        var m = mod.Manifest;
        var key = game.Game.Key;
        var several = _manager.VersionsOf(key, mod.Id).Count > 1;
        if (mod.Applied is { } inGame && (!several || inGame.ContentId == mod.Package.ContentId))
        {
            var close = Ui.Btn("Close");
            var next = mod.Enabled ? Ui.Btn("Switch it off", classes: "accent") : Pending ? Ui.Btn("Apply now", classes: "accent") : null;
            var how = mod.Enabled
                ? several ? "Switch it off, or choose another version, then apply. After that the bin removes it." : "Switch it off, then apply. After that the bin removes it."
                : Pending ? "It is switched off already. Apply, and after that the bin removes it."
                : "It is switched off already, but that can't be applied yet: the bar at the bottom says what is in the way.";
            var window = Dialog($"{m.Name} can't be removed yet", Ui.Column(10,
                Ui.Rich(true, several ? $"Version {m.Version} is in the game right now. " : "It is in the game right now. ", "A mod has to come out of the game before it leaves your list, so that nothing of it is left behind in the game's folder.").With(t => t.Classes.Add("t2")),
                Ui.Text(how, "t2")), [close, .. next is null ? Array.Empty<Button>() : [next]]);
            close.Click += (_, _) => window.Close();
            if (next is not null)
                next.Click += async (_, _) =>
                {
                    window.Close();
                    if (mod.Enabled) ToggleMod(mod.Id, false, at: null);
                    else await Apply();
                };
            window.ShowDialog(this);
            return;
        }
        try
        {
            // with several versions kept, the bin takes away the one that shows; the last one takes the mod with it
            var ranked = _manager.Ranking(key).Contains(mod.Id);
            _manager.Remove(key, mod.Id, several ? m.Version.ToString() : null);
            Say(several ? $"{m.Name} {m.Version} was removed from your list. The other versions are still there." : $"{m.Name} was removed from your list.{(ranked ? " " + Manager.RankForgotten : "")}");
            if (!several) _sel = null;
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        LoadGame();
        RefreshMods();
    }

    static Button DocButton(string title, string caption, Action click)
    {
        var line = new DockPanel();
        var arrow = Ui.Icon("next", 12, "dimc");
        DockPanel.SetDock(arrow, Dock.Right);
        line.Children.Add(arrow);
        line.Children.Add(Ui.Row(10, Ui.Icon("doc"), Ui.Column(0, Ui.Text(title, wrap: false), Ui.Text(caption, "small t3", wrap: false))));
        var button = new Button { Content = line };
        button.Classes.Add("docb");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The mod's steps in plain words. Steps for another system are kept, marked, so one list describes the mod on every PC.</summary>
    IEnumerable<(string Text, bool Elsewhere)> WhatChanges(ModInfo mod)
    {
        var platform = _game?.Context?.Platform;
        foreach (var op in mod.Manifest.Install)
        {
            var elsewhere = (op.When?.Platforms is { Count: > 0 } only && platform is not null && !only.Contains(platform)) ||
                            (op is DllOverrideOp && platform is not null and not "proton");
            var where = op.When?.Platforms is { Count: > 0 } platforms
                ? " (" + string.Join(" and ", platforms.Select(p => p switch { "windows" => "on Windows", "proton" => "for the Windows game on Linux", _ => "for the Linux version" })) + ")"
                : "";
            var when = op.When?.Settings is { Count: > 0 } settings
                ? " (when " + string.Join(", ", settings.Select(s => $"{mod.Manifest.Settings.FirstOrDefault(d => d.Id == s.Key)?.Label ?? s.Key} is {s.Value}")) + ")"
                : "";
            const string onlyIfKnown = " (only in a version of the game that it knows)";
            var text = op switch
            {
                CopyOp c when mod.Package.Expand(c.From).Count() == 1 =>
                    $"Adds or replaces {(mod.Package.Expand(c.From).First().Relative is { Length: > 0 } rel ? c.To.Combine(rel) : c.To)}" + (c.Mode == CopyMode.Config ? " (yours to edit)" : "") + (c.Expect.Count > 0 ? onlyIfKnown : ""),
                CopyOp c => $"Adds or replaces {mod.Package.Expand(c.From).Count()} files in {(c.To.Rel.Length > 0 ? c.To : "{" + c.To.Root + "}")}" + (c.Mode == CopyMode.Config ? " (yours to edit)" : ""),
                RemoveOp r => $"Removes {r.File}" + (r.Expect.Count > 0 ? onlyIfKnown : ""),
                PatchOp p => $"Patches {p.File} in {p.Bytes.Count + p.Find.Count} place{(p.Bytes.Count + p.Find.Count == 1 ? "" : "s")}",
                DeltaOp d => $"Rewrites {d.File}" + (d.Patches.Count > 1 ? $" (it knows {d.Patches.Count} versions of it)" : ""),
                IniOp i => $"Writes its settings into {i.File}",
                LinesOp { Add.Count: 1 } l => $"Makes sure the line \"{l.Add[0]}\" is in {l.File}",
                LinesOp l => $"Makes sure {l.Add.Count} lines are in {l.File}",
                LaunchOp l => $"Needs the game started {l.Words}. GDIMM’s Play does that",
                DllOverrideOp d => $"On Linux, tells Wine to use the game folder's {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))}",
                ArchiveOp { Create: true } a => $"Writes {a.File}",
                ArchiveOp a => $"Changes {a.Replace.Count + a.Add.Count} file{(a.Replace.Count + a.Add.Count == 1 ? "" : "s")} inside {a.File}",
                DeriveOp d => $"Makes {d.File} fit the changed {d.From.Rel.Split('/')[^1]} (the plugin {d.PluginId} does that)",
                BuildOp b => $"Gives {mod.Package.Expand(b.From).Count()} file{(mod.Package.Expand(b.From).Count() == 1 ? "" : "s")} to the plugin {b.PluginId}, which puts them into the game's own data files",
                _ => "",
            };
            // files are named as they lie in the game's folder
            text = text.Replace("{game}/", "", StringComparison.Ordinal).Replace(" in {game}", " in the game's folder", StringComparison.Ordinal);
            yield return (text + where + when, elsewhere);
        }
    }
}
