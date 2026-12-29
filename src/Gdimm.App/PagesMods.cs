using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

public partial class MainWindow
{
    // the parts of the Mods page that change while the player works in it, so the rest (the search box) stays as it is
    ContentControl _fpHost = new(), _stateHost = new(), _bannerHost = new(), _rowsHost = new(), _paneHost = new(), _fpResult = new(), _fpDetails = new();

    const string Columns = "52,*,118,96,176";
    const string ColumnsAdvanced = "52,*,104,88,160,64,48";      // size and files; the mod's id and build go under its name

    /// <summary>Mods: one game's mods as a list with switches, and what the selected one is.</summary>
    Control PageMods()
    {
        // a page that is drawn again gets holders of its own: the old page still has the old ones
        (_fpHost, _stateHost, _bannerHost, _rowsHost, _paneHost, _fpResult, _fpDetails) = (new(), new(), new(), new(), new(), new(), new());
        var page = new StackPanel();
        page.Children.Add(Ui.Text("Mods", "h1"));
        if (_game is null)
        {
            page.Children.Add(Ui.Text("You have no mods yet. A mod is one .gdimod file; the manager finds the game it is for by itself.", "t2").Margin(0, 2, 0, 0));
            page.Children.Add(Ui.Bar([Ui.Btn("Add mod", "add", "accent", async () => await PickFiles())]));
            if (_notice is { } first) page.Children.Add(Ui.Info(first.Bad ? "crit" : "ok", first.Bad ? "warn" : "check", Ui.Text(first.Text)));
            return page;
        }
        var game = _game;
        var games = _manager.Games();
        page.Children.Add(Ui.Text("Switch on the mods you want, then apply. “All off” puts the game back exactly as it was.", "t2").Margin(0, 2, 0, 0));

        var apply = Ui.Btn("Apply", "check", "accent", async () => await Apply(allOff: false), "Makes the game match your choices");
        apply.IsEnabled = Pending && !_applying;
        var allOff = Ui.Btn("All off", "off", click: async () => await Apply(allOff: true), tip: "Back to the normal game, exactly as it was");
        allOff.IsEnabled = !_applying && game.Context is not null && (AppliedNow.Count > 0 || _mods.Any(m => m.Enabled));
        var right = new List<Control> { Ui.Btn("Add mod", "add", click: async () => await PickFiles()) };
        if (_mods.Any(m => m.Manifest.Updates is not null)) right.Add(Ui.Btn("Check for updates", "refresh", click: async () => await CheckUpdates()));
        right.Add(allOff);
        right.Add(apply);
        page.Children.Add(Ui.Bar(
            [Ui.Combo([.. games.Select(g => g.Game.Name)], games.ToList().FindIndex(g => g.Game.Key == game.Game.Key), i => PickGame(games[i].Game.Key), 220)],
            right));

        // above the list only what keeps its height, so the list never moves under the pointer while mods are switched
        _fpHost.Content = FingerprintBox();
        _stateHost.Content = StateRow();
        _bannerHost.Content = Banners();
        page.Children.Add(_fpHost);
        page.Children.Add(_stateHost);

        Button Chip(string value, string label) => Ui.Btn(label, classes: _filter == value ? null : "ghost", click: () =>
        {
            _filter = value;
            Render();
        });
        var chips = new List<Control> { Chip("all", "All mods"), Chip("on", "On"), Chip("prob", "Problems") };
        if (_downloads.Any(d => d.Item is { Kind: "mod" } a && a.GameKey == game.Game.Key)) chips.Add(Chip("up", "Updates"));
        page.Children.Add(Ui.Bar(chips,
            [
                Ui.LabeledSwitch("Advanced details", _adv, SetAdvanced),
                Ui.Search("Search mods", _query, q =>
                {
                    _query = q;
                    _rowsHost.Content = ModRows();
                }),
            ], top: 8));

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(_adv ? ColumnsAdvanced : Columns) };
        var titles = new List<string> { "On", "Name", "Who needs it", "Version", "Status" };
        if (_adv) titles.AddRange(["Size", "Files"]);
        for (var i = 0; i < titles.Count; i++)
        {
            var cell = Ui.Text(titles[i], "cap", wrap: false);
            cell.VerticalAlignment = VerticalAlignment.Center;
            if (i >= 5) cell.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(cell, i);
            header.Children.Add(cell);
        }
        var head = new Border { Child = header };
        head.Classes.Add("rowhead");
        _rowsHost.Content = ModRows();
        var list = Ui.Card(Ui.Column(0, head, _rowsHost), round: true);
        list.ClipToBounds = true;
        var left = Ui.Column(0, list, _bannerHost.Margin(0, 12, 0, 0));
        if (_adv)
        {
            var facts = new List<string>();
            if (game.Context is { } ctx)
            {
                facts.Add("Game: " + ctx.GameDir + (ctx.BuildId is { Length: > 0 } b ? " · build " + b : "") +
                          (ctx.Platform == "proton" ? " · Windows game on Linux" : ctx.Platform == "linux" ? " · Linux version" : ""));
                if (ctx.Platform == "proton") facts.Add("Wine prefix: " + (ctx.PrefixDir ?? "not known"));
                if (_plan is not null && _manager.State(ctx) is var state)
                    facts.Add($"In the game: {state.Files.Count} file{(state.Files.Count == 1 ? "" : "s")} changed, {state.Files.Values.Count(f => f.Original is not null)} original{(state.Files.Values.Count(f => f.Original is not null) == 1 ? "" : "s")} kept in .gdimm");
            }
            facts.Add("Mod files: " + _manager.ModsDir);
            left.Children.Add(new SelectableTextBlock { Text = string.Join("\n", facts), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0), Opacity = 0.75 }.With(t => t.Classes.Add("mono")));
            var where = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var button in WhereButtons(game)) where.Children.Add(button.Margin(0, 0, 8, 4));
            if (game.Context is { } found)
            {
                where.Children.Add(Ui.Btn("Open game folder", "folder", click: () => OpenFolder(found.GameDir)).Margin(0, 0, 8, 4));
                if (Manager.CanRevert(game)) where.Children.Add(Ui.Btn("Revert to the original game", "undo", click: () => ShowRevert(game)).Margin(0, 0, 8, 4));
                where.Children.Add(Ui.Btn("Copy mod list", "copy", click: async () =>
                {
                    if (Clipboard is null) return;
                    await Clipboard.SetTextAsync(_manager.Report(game));
                    Say("Copied the list of mods in the game. A friend can paste it next to their fingerprint and sees what differs.");
                }, tip: "The mods in the game with their versions, builds and settings, to paste into a chat").Margin(0, 0, 8, 4));
            }
            left.Children.Add(where);
            // other ids whose mods are shown here, because they turned out to be this game
            foreach (var joined in _manager.JoinedTo(game.Game.Key))
            {
                left.Children.Add(Ui.Row(8,
                    Ui.Text($"Also shows the mods made for “{joined}”, which is this game under another id.", "cap").With(t => t.VerticalAlignment = VerticalAlignment.Center),
                    Ui.Btn("Separate", click: () =>
                    {
                        _manager.Separate(joined);
                        LoadGame();
                        Render();
                        Say($"{joined} is a game of its own again.");
                    }, tip: "Shows those mods as a game of their own again")).Margin(0, 8, 0, 0));
            }
        }

        _paneHost.Content = ModPane();
        var pane = Ui.Card(_paneHost, round: true, padding: new Thickness(16));
        pane.VerticalAlignment = VerticalAlignment.Top;
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        split.Children.Add(left);
        split.Children.Add(pane);
        // the details stand beside the list and get wider with the window; when there is no room for both, they go below it
        _fit = width =>
        {
            var beside = width >= (_adv ? 1000 : 920);
            split.ColumnDefinitions = beside ? [new ColumnDefinition(1, GridUnitType.Star), new ColumnDefinition(Math.Clamp(width * 0.32, 330, 560), GridUnitType.Pixel)] : [new ColumnDefinition(1, GridUnitType.Star)];
            Grid.SetColumn(pane, beside ? 1 : 0);
            Grid.SetRow(pane, beside ? 0 : 1);
            pane.Margin = beside ? new Thickness(12, 0, 0, 0) : new Thickness(0, 12, 0, 0);
        };
        page.Children.Add(split);
        return page;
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
            copy.Content = Ui.Icon("check", 14, "okc");
            await Task.Delay(1500);
            copy.Content = Ui.Icon("copy", 14);
        };
        copy.Content = Ui.Icon("copy", 14);
        copy.IsEnabled = usable;
        var label = new Border { Child = Ui.Row(4, text, copy), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        label.Classes.Add("chip");
        label.Classes.Add("copyable");
        return label;
    }

    /// <summary>The two fingerprints, one above the other.</summary>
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

    Control FingerprintBox()
    {
        var applied = AppliedNow;
        var counted = applied.Count(a => a.Multiplayer == Multiplayer.Everyone);
        var text = Ui.Column(6, Fingerprints(applied, usable: _game?.Context is not null));
        if (_adv)
            text.Children.Add(Ui.Text($"SHA-256 over each mod's id, build and changed settings · all: {applied.Count} mod{(applied.Count == 1 ? "" : "s")} · multiplayer: the {counted} that everyone needs", "cap mono"));

        var paste = new TextBox { Watermark = "Paste a friend's code", Text = _fpCompare, Width = 190, MaxHeight = 32, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap };
        paste.Classes.Add("mono");
        ToolTip.SetTip(paste, "Either of their two fingerprints. Or the text from their “Copy mod list” (in the advanced details): then you also see what differs");
        paste.TextChanged += (_, _) =>
        {
            _fpCompare = paste.Text ?? "";
            _fpResult.Content = CompareResult(out var details);
            _fpDetails.Content = details;
        };
        _fpResult.Content = CompareResult(out var first);
        _fpDetails.Content = first;
        _fpResult.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(Ui.Icon("hash").Margin(0, 0, 14, 0));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var controls = Ui.Row(8, _fpResult, paste)      // the result comes and goes on the left: the box stays where it is
            .Margin(12, 0, 0, 0);
        controls.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(controls, 2);
        grid.Children.Add(controls);
        return Ui.Column(0, Ui.Card(grid, padding: new Thickness(12, 10)), _fpDetails).Margin(0, 0, 0, 8);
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
            var differences = Fingerprint.Compare(mine, theirs);
            if (differences.Count == 0) return theirs.All == Fingerprint.OfAll(mine) ? Ui.Pill("All mods the same", "ok", "check") : Ui.Pill("Same multiplayer mods", "ok", "check");
            details = Ui.Note("warn", [Ui.Rich(true, $"Theirs is {theirs.Fingerprint}.", " What differs:"), .. differences.Select(d => Ui.Text("•  " + d))]).Margin(0, 0, 0, 0);
            return Ui.Pill("Different mods", "warn", "warn");
        }
        var code = Regex.Match(text.ToUpperInvariant(), @"^([0-9A-F]{4})-?([0-9A-F]{4})$|^VANILLA$|^NORMAL$");
        if (!code.Success) return Ui.Text("A code looks like 4F62-58BE.", "cap");
        var their = code.Groups[1].Success ? code.Groups[1].Value + "-" + code.Groups[2].Value : Fingerprint.Vanilla;
        // a code of theirs that is my multiplayer one means the same mods that everyone needs, whichever of the two they sent
        if (their == Fingerprint.Of(mine)) return Ui.Pill("Same multiplayer mods", "ok", "check");
        if (their == Fingerprint.OfAll(mine)) return Ui.Pill("All mods the same", "ok", "check");
        details = Ui.Note(null, Ui.Text($"To play together, compare the {Fingerprint.MultiplayerLabel}: mods that only change someone's own game don't count in it. " +
                                        "To see which mod differs, ask them for “Copy mod list” (on their Mods page, with “Advanced details” on) and paste that here.", "cap"));
        return Ui.Pill("Different mods", "warn", "warn");
    }

    // ---- what the page says about the game as a whole

    /// <summary>
    /// One line that is always there and always as high: applied, waiting to be applied, can't be applied, or something failed.
    /// It changes with every switch, so it must not push the list around. This is the only place that speaks of errors;
    /// everything about them is one click away, in a text of its own.
    /// </summary>
    Control StateRow()
    {
        (string? Tone, string Icon, string Title, string Text, Control[] Actions) state;
        if (_game is null) return new Border();
        Button Details() => Ui.Btn("Show details", click: ShowDetails);
        var remarks = _plan is null ? 0 : _plan.Warnings.Count() + _plan.Notes.Count;
        var noted = remarks == 0 ? "" : $" ({remarks} note{(remarks == 1 ? "" : "s")})";
        if (_notice is { Bad: true } failed)
            state = ("crit", "warn", "That didn't work", failed.Text.ReplaceLineEndings(" "), _plan is null ? [Details()] : [Details(), Ui.Btn(null, "x", "ghost", () =>
            {
                _notice = null;
                _stateHost.Content = StateRow();
            }, "Close")]);
        else if (_game.Context is null)
            state = ("crit", "warn", $"{_game.Game.Name} was not found on this PC", _game.WhyNot, [.. WhereButtons(_game).Take(1)]);
        else if (_applying)
            state = (null, "refresh", "Applying…", "Putting your choices into the game folder.", []);
        else if (_plan is { CanApply: false })
            state = ("warn", "warn", "Can't be applied yet", PlanReport.Brief(_plan), [Details()]);
        else if (Pending)
            state = ("warn", "info", "Changes not applied yet", "The game still has your previous setup. " + _plan!.Summary() + noted, [.. remarks > 0 ? new[] { Details() } : [], Ui.Btn("Apply now", classes: "accent", click: async () => await Apply(allOff: false))]);
        else
            state = ("ok", "check", "Applied", AppliedNow.Count == 0 ? "No mods are in the game: it is the vanilla game." : "The game matches your choices." + noted, remarks > 0 ? [Details()] : []);

        var title = Ui.Text(state.Title, "b", wrap: false);
        var text = Ui.Text(state.Text, "cap", wrap: false);
        ToolTip.SetTip(text, state.Text);
        var bar = Ui.Info(state.Tone, state.Icon, Ui.Column(0, title, text), state.Actions);
        bar.Height = 56;
        if (state.Tone == "ok") bar.Classes.Remove("ok");      // nothing to do is the quiet state: no colour
        return bar;
    }

    /// <summary>What a mod says after it was put in, and in the advanced details what Apply will do. It stands under the list, where it moves nothing.</summary>
    Control Banners()
    {
        var all = new StackPanel();
        if (_game is null) return all;
        if (_notice is { Bad: false } notice)
        {
            all.Children.Add(Ui.Info("ok", "check", Ui.Text(notice.Text), Ui.Btn(null, "x", "ghost", () =>
            {
                _notice = null;
                _bannerHost.Content = Banners();
            }, "Close")));
        }
        if (_game.Context is null)
        {
            all.Children.Add(Ui.Info(null, "info", Ui.Text(_game.WhyNot), [.. WhereButtons(_game)]));
            foreach (var banner in SameGameBanners()) all.Children.Add(banner);
            return all;
        }
        if (_plan is null) return all;
        if (Pending && !_applying && _adv)
        {
            var lines = _plan.Changes.Take(12).Select(c => c.ToString()).ToList();
            if (_plan.Changes.Count > 12) lines.Add($"and {_plan.Changes.Count - 12} more");
            all.Children.Add(Ui.Info(null, "info", Ui.Column(2, Ui.Text("What Apply will do"), Ui.Text(string.Join("\n", lines), "cap mono"))));
        }
        return all;
    }

    // ---- the list

    (string Text, string? Tone, string? Icon) StatusOf(ModInfo mod)
    {
        if (ProblemOf(mod.Id) is { } problem)
            return (problem.Kind switch
            {
                ProblemKind.UnexpectedFiles => "Files in the way",
                ProblemKind.GameFiles => "Other game version",
                ProblemKind.Missing => "Missing requirement",
                ProblemKind.Conflict => "Conflict",
                _ => "Can't be applied",
            }, "warn", "warn");
        if (!mod.Enabled) return mod.Applied is null ? ("Off", null, null) : ("Off after Apply", "warn", null);
        if (mod.Applied is null) return ("On after Apply", "warn", null);
        if (mod.Applied.ContentId != mod.Package.ContentId) return ($"Now {mod.Applied.Version} in the game", "warn", null);
        if (mod.Applied.SettingsText != EnabledMod.Of(mod.Package, mod.Settings).ToApplied().SettingsText) return ("Settings changed", "warn", null);
        if (UpdateFor(mod.Id) is { } update) return ($"Update {update.Version}", null, "down");
        return ("On", "ok", "check");
    }

    static string WhoNeeds(Multiplayer who) => who switch { Multiplayer.Everyone => "Everyone", Multiplayer.Host => "The host", _ => "Just you" };

    Control ModRows()
    {
        var query = _query.Trim();
        var rows = _mods.Where(mod =>
        {
            if (query.Length > 0 && !$"{mod.Manifest.Name} {string.Join(' ', mod.Manifest.Authors)} {mod.Id}".Contains(query, StringComparison.OrdinalIgnoreCase)) return false;
            return _filter switch
            {
                "on" => mod.Enabled,
                "prob" => ProblemOf(mod.Id) is not null,
                "up" => UpdateFor(mod.Id) is not null,
                _ => true,
            };
        }).ToList();
        if (rows.Count == 0)
        {
            var why = _mods.Count == 0
                ? "No mods for this game yet. Add one with “Add mod”, or drop a .gdimod file on the window."
                : "No mods match. Clear the search or choose “All mods”.";
            return new Border { Child = Ui.Text(why, "t2").With(t => t.TextAlignment = TextAlignment.Center), Padding = new Thickness(28) }.With(b => b.Classes.Add("line"));
        }
        var list = new StackPanel();
        foreach (var mod in rows)
        {
            var id = mod.Id;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(_adv ? ColumnsAdvanced : Columns) };
            void Cell(int column, Control control, bool right = false)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                if (right) control.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(control, column);
                grid.Children.Add(control);
            }
            Cell(0, Ui.Switch(mod.Enabled, on => ToggleMod(id, on), mod.Enabled ? "Switch off" : "Switch on"));
            var by = mod.Manifest.Authors.Count > 0 ? string.Join(", ", mod.Manifest.Authors) : mod.Id;
            if (mod.Manifest.Docs.Count > 0) by += $" · {mod.Manifest.Docs.Count} document{(mod.Manifest.Docs.Count == 1 ? "" : "s")}";
            if (_adv) by = $"{mod.Id} · build {mod.Package.ContentId}";
            Cell(1, Ui.Column(0, Ui.Text(mod.Manifest.Name, "dimoff", wrap: false), Ui.Text(by, "cap", wrap: false)).Margin(0, 5, 8, 5));
            Cell(2, Ui.Text(WhoNeeds(mod.Manifest.Multiplayer), "dimoff", wrap: false));
            Cell(3, Ui.Text(mod.Manifest.Version.ToString(), "dimoff", wrap: false).With(t => ToolTip.SetTip(t, mod.Manifest.Version.ToString())));
            var (text, tone, icon) = StatusOf(mod);
            Cell(4, Ui.Pill(text, tone, icon, ProblemOf(id)?.Message));
            if (_adv)
            {
                Cell(5, Ui.Text(Ui.Size(mod.Package.InstalledSize), "dimoff", wrap: false), right: true);
                Cell(6, Ui.Text(mod.Package.InstalledFiles.ToString(), "dimoff", wrap: false), right: true);
            }
            var mark = new Border { IsVisible = _sel == id, Margin = new Thickness(-12, 0, 0, 0) };
            mark.Classes.Add("mark");
            var row = new Border { Child = new Panel { Children = { grid, mark } } };
            row.Classes.Add("row");
            if (_sel == id) row.Classes.Add("selected");
            if (!mod.Enabled) row.Classes.Add("off");
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _sel == id) return;
                _sel = id;
                _rowsHost.Content = ModRows();
                _paneHost.Content = ModPane();
            };
            list.Children.Add(row);
        }
        return list;
    }

    void ToggleMod(string id, bool on)
    {
        if (_game is null) return;
        var key = _game.Game.Key;
        _sel = id;
        if (on)
        {
            // what the mod needs is switched on with it
            var also = _manager.EnableWithRequirements(key, id);
            if (also.Count > 0)
                Say($"{_mods.First(m => m.Id == id).Manifest.Name} needs {string.Join(" and ", _mods.Where(m => also.Contains(m.Id)).Select(m => m.Manifest.Name))}, so that is switched on too.");
        }
        else _manager.SetEnabled(key, id, false);
        LoadGame();
        // the switch that was clicked is in the list: draw it again after the click is over
        Avalonia.Threading.Dispatcher.UIThread.Post(Render);
    }

    // ---- the selected mod

    Control ModPane()
    {
        var mod = _mods.FirstOrDefault(m => m.Id == _sel);
        if (mod is null || _game is null) return Ui.Text("Select a mod to see what it does.", "cap");
        var m = mod.Manifest;
        var key = _game.Game.Key;
        var pane = new StackPanel();
        pane.Children.Add(Ui.Text(m.Name, "h3"));
        if (m.Authors.Count > 0) pane.Children.Add(Ui.Text("by " + string.Join(", ", m.Authors), "cap"));
        if (m.Description.Length > 0) pane.Children.Add(Ui.Text(m.Description, "t2").Margin(0, 8, 0, 0));
        foreach (var change in m.Changes) pane.Children.Add(Ui.Text("•  " + change, "t2").Margin(0, 4, 0, 0));

        if (m.Version.Label is { } label && label.StartsWith("dev", StringComparison.Ordinal))
            pane.Children.Add(Ui.Note("warn", Ui.Rich(true, "A test build, not a release. ", "Friends need this exact file to get the same fingerprint.")));
        if (mod.Applied is { } inGame && inGame.ContentId != mod.Package.ContentId && mod.Enabled)
            pane.Children.Add(Ui.Note("warn", Ui.Text($"The game still has {inGame.Version} (build {inGame.ContentId}). Apply puts this one in.")));

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 12) };
        if (_downloads.FirstOrDefault(d => d.Item is { Kind: "mod" } a && a.Id == mod.Id && a.GameKey == key) is { } download)
            actions.Children.Add(Ui.Btn($"Update to {download.Item!.Version}", "down", "accent", () => Go("downloads")).Margin(0, 0, 8, 4));
        actions.Children.Add(Ui.Btn("Show file", "folder", click: () => OpenFolder(Path.GetDirectoryName(mod.Package.Location)!), tip: "Opens the folder the mod's file is kept in").Margin(0, 0, 8, 4));
        actions.Children.Add(Ui.Btn(null, "trash", click: () =>
        {
            try
            {
                // with several versions kept, the bin takes away the one that shows; the last one takes the mod with it
                var several = _manager.VersionsOf(key, mod.Id).Count > 1;
                _manager.Remove(key, mod.Id, several ? m.Version.ToString() : null);
                Say(several ? $"{m.Name} {m.Version} was removed from your list. The other versions are still there." : $"{m.Name} was removed from your list.");
                if (!several) _sel = null;
            }
            catch (GdimmException e)
            {
                _notice = (e.Message, true);
            }
            LoadGame();
            Render();
        }, tip: _manager.VersionsOf(key, mod.Id).Count > 1 ? $"Remove version {m.Version} from your list" : "Remove from your list. Switch it off and apply first.").Margin(0, 0, 8, 4));
        pane.Children.Add(actions);

        // every version that was ever added is kept: going back after a bad update is choosing it here
        var versions = _manager.VersionsOf(key, mod.Id);
        if (versions.Count > 1)
        {
            var labels = versions.Select(v => v.Manifest.Version +
                (mod.Applied is { } a && a.ContentId == v.ContentId ? "   (in the game)" : "") +
                (v == versions[0] ? "   (newest)" : "")).ToList();
            pane.Children.Add(Ui.Row(12,
                Ui.Text("Version", "t2").With(t => t.VerticalAlignment = VerticalAlignment.Center),
                Ui.Combo(labels, versions.ToList().IndexOf(mod.Package), i =>
                {
                    _manager.UseVersion(key, mod.Id, versions[i].Manifest.Version.ToString());
                    LoadGame();
                    Avalonia.Threading.Dispatcher.UIThread.Post(Render);
                    Say($"{m.Name} {versions[i].Manifest.Version} is the version in use. Apply puts it in the game.");
                }, 190)).Margin(0, 0, 0, 10));
            pane.Children.Add(Ui.Text($"{versions.Count} versions are kept. Adding a file never throws another away.", "cap").Margin(0, -6, 0, 10));
        }
        var needs = m.Requires.Count == 0 ? "Nothing else" : string.Join(", ", m.Requires.Select(r =>
            (_mods.FirstOrDefault(x => x.Id == r.Id)?.Manifest.Name ?? r.Id + " (not in your list)") + (r.Range is null ? "" : " " + r.Range)));
        pane.Children.Add(Ui.Kv(false,
            ("Version", m.Version.ToString()),
            ("Who needs it", m.Multiplayer switch
            {
                Multiplayer.Everyone => "Everyone who plays together",
                Multiplayer.Host => "Only the host",
                _ => "Just you",
            }),
            ("Size", Ui.Size(mod.Package.InstalledSize)),
            ("Needs", needs)));

        if (m.Settings.Count > 0)
        {
            var values = EnabledMod.Of(mod.Package, mod.Settings);
            var changed = values.NonDefaultSettings().Count;
            pane.Children.Add(Ui.Text("Settings", "h4"));
            pane.Children.Add(DocButton("gear", "Mod settings", $"{m.Settings.Count} option{(m.Settings.Count == 1 ? "" : "s")}{(changed > 0 ? $" · {changed} changed" : "")}", () =>
            {
                _cfgMod = mod.Id;
                _cfgFile = false;
                Go("config");
            }));
        }
        if (m.Docs.Count > 0)
        {
            pane.Children.Add(Ui.Text("Documents", "h4"));
            for (var i = 0; i < m.Docs.Count; i++)
            {
                var index = i;
                var doc = m.Docs[i];
                pane.Children.Add(DocButton("doc", doc.Title, doc.File + " · " + Ui.Size(mod.Package.Files[doc.File].Size), () =>
                {
                    _docMod = mod.Id;
                    _docIndex = index;
                    _docQuery = "";
                    _docSource = false;
                    Go("reader");
                }).Margin(0, 0, 0, 6));
            }
        }

        pane.Children.Add(Ui.Text("What it changes", "h4"));
        foreach (var line in WhatChanges(mod)) pane.Children.Add(Ui.Text("•  " + line.Text, line.Elsewhere ? "cap t3" : "cap").Margin(0, 2, 0, 0));

        var technical = Ui.Kv(true,
            ("Mod ID", m.Id),
            ("Build", mod.Package.ContentId),
            ("Files", mod.Package.InstalledFiles.ToString()),
            ("File", Path.GetFileName(mod.Package.Location)),
            ("Commit", m.SourceCommit ?? "not recorded"),
            ("In the game", mod.Applied is null ? "no" : $"{mod.Applied.Version} (build {mod.Applied.ContentId})"),
            ("Updates", m.Updates ?? "no address given"));
        pane.Children.Add(new Border { Margin = new Thickness(0, 14, 0, 0) }.With(b => b.Classes.Add("line")));
        pane.Children.Add(Ui.Details("Technical details", technical, _adv).Margin(0, 6, 0, 0));
        return pane;
    }

    static Button DocButton(string icon, string title, string caption, Action click)
    {
        var button = new Button { Content = Ui.Row(10, Ui.Icon(icon), Ui.Column(0, Ui.Text(title), Ui.Text(caption, "cap"))) };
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
            var text = op switch
            {
                CopyOp c when mod.Package.Expand(c.From).Count() == 1 =>
                    $"Adds or replaces {(mod.Package.Expand(c.From).First().Relative is { Length: > 0 } rel ? c.To.Combine(rel) : c.To)}" + (c.Mode == CopyMode.Config ? " (yours to edit)" : ""),
                CopyOp c => $"Adds or replaces {mod.Package.Expand(c.From).Count()} files in {c.To}" + (c.Mode == CopyMode.Config ? " (yours to edit)" : ""),
                RemoveOp r => $"Removes {r.File}",
                PatchOp p => $"Patches {p.File} in {p.Bytes.Count + p.Find.Count} place{(p.Bytes.Count + p.Find.Count == 1 ? "" : "s")}",
                DeltaOp d => $"Rewrites {d.File}",
                IniOp i => $"Writes its settings into {i.File}",
                DllOverrideOp d => $"On Linux, tells Wine to use the game folder's {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))}",
                ArchiveOp { Create: true } a => $"Writes {a.File}",
                ArchiveOp a => $"Changes {a.Replace.Count + a.Add.Count} file{(a.Replace.Count + a.Add.Count == 1 ? "" : "s")} inside {a.File}",
                DeriveOp d => $"Makes {d.File} fit the changed {d.From.Rel.Split('/')[^1]} (the plugin {d.PluginId} does that)",
                _ => "",
            };
            yield return (text + where + when, elsewhere);
        }
    }
}
