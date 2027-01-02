using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>The two windows that are mostly one plain text to read, select and copy: what stands in the way, and going back to the original game.</summary>
public partial class MainWindow
{
    static TextBox RawText(string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        box.Classes.Add("raw");
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }

    /// <summary>Copies the whole text; the mark on the button says that it did.</summary>
    static Button CopyAll(Func<string> text)
    {
        var icon = new ContentControl { Content = Ui.Icon("copy") };
        var button = Ui.Btn(null);
        button.Content = Ui.Row(8, icon, new TextBlock { Text = "Copy", VerticalAlignment = VerticalAlignment.Center });
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(button)?.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(text());
            icon.Content = Ui.Icon("check", 16, "okc");
            await Task.Delay(1500);
            icon.Content = Ui.Icon("copy");
        };
        return button;
    }

    /// <summary>A window with something above the text (or nothing), the text, and buttons below it.</summary>
    Window TextWindow(string title, Control? above, TextBox text, IEnumerable<Control> left, params Control[] right)
    {
        var bottom = new DockPanel { Margin = new Thickness(20, 12, 20, 16) };
        var end = Ui.Row(8, right);
        DockPanel.SetDock(end, Dock.Right);
        bottom.Children.Add(end);
        bottom.Children.Add(Ui.Row(8, [.. left]).With(r => r.HorizontalAlignment = HorizontalAlignment.Left));
        var whole = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        whole.Children.Add(bottom);
        if (above is not null)
        {
            DockPanel.SetDock(above, Dock.Top);
            whole.Children.Add(above.Margin(20, 16, 20, 0));
        }
        whole.Children.Add(text.Margin(20, above is null ? 20 : 12, 20, 0));
        var window = new Window
        {
            Title = title, Width = 820, Height = 560, MinWidth = 480, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = whole,
        };
        Dress(window);
        return window;
    }

    /// <summary>A text that is too long for a line, or worth copying: what went wrong where there is no game to describe with it.</summary>
    void ShowText(string title, string words)
    {
        var text = RawText(PlanReport.Tidy($"GDIMM {ManagerInfo.Shown}\n\n{words}"));
        var close = Ui.Btn("Close", classes: "accent");
        var window = TextWindow(title, null, text, [], CopyAll(() => text.Text ?? ""), close);
        (window.Width, window.Height) = (640, 320);
        close.Click += (_, _) => window.Close();
        window.ShowDialog(this);
    }

    /// <summary>What stands in the way of the current game's mods, or what just went wrong, as one text for whoever helps.</summary>
    void ShowDetails()
    {
        if (_game is not { } game) return;
        var text = RawText(_manager.Describe(game, _plan, _notice is { Bad: true } notice ? notice.Text : null));
        var close = Ui.Btn("Close", classes: "accent");
        var revert = Ui.Btn("Revert to the original game…", "undo");
        var changedByOthers = _plan is null || _plan.Blocking.Any(p => p.Kind is ProblemKind.UnexpectedFiles or ProblemKind.GameFiles);
        var copy = CopyAll(() => text.Text ?? "");
        var held = _mods.Count(m => m.Held is not null);
        var lift = held == 0 ? null : Ui.Text($"{held} mod{(held == 1 ? " is" : "s are")} held since the game was updated. To have {(held == 1 ? "it" : "one")} in the game anyway, select it in the list of mods and click “Apply anyway” beside it.", "t2");
        var window = TextWindow($"Details: {game.Game.Name}", lift, text, changedByOthers && Manager.CanRevert(game) ? [revert] : [], copy, close);
        close.Click += (_, _) => window.Close();
        revert.Click += (_, _) =>
        {
            window.Close();
            ShowRevert(game);
        };
        window.ShowDialog(this);
    }

    /// <summary>The mods the player has ranked, highest first, to move and to take out.</summary>
    void ShowPriority(GameInfo game)
    {
        var key = game.Game.Key;
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var close = Ui.Btn("Close", classes: "accent");
        var window = Dialog($"Mod priority: {game.Game.Name}", host, close);

        void Change(Action choice)
        {
            choice();
            if (_gameKey == key) _notice = null;
            LoadGame();
            Render();
            Draw();      // last: it shows what the new plan says
        }

        void Draw()
        {
            var ranking = _manager.Ranking(key);
            var mods = _manager.Mods(game);
            var plan = _gameKey == key ? _plan : null;
            var all = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 12, 0) };      // beside it the scroll bar
            host.Content = new ScrollViewer { Content = all, MaxHeight = 520 };
            // what is asked now stands first: it is what the player came for
            foreach (var asked in plan?.Blocking.Where(p => p.Choices.Count > 0) ?? []) all.Children.Add(Question(asked));
            if (ranking.Count == 0)
            {
                all.Children.Add(Ui.Column(8, Ui.Text("No mod is in the list yet.", "b"),
                    Ui.Text("When mods that are on bring the same file or setting differently, the bar under the mods asks whose to use. The ones you choose between are put in here.", "t2")));
                AddOne();
                GivenOrder();
                return;
            }
            var rows = new StackPanel();
            for (var i = 0; i < ranking.Count; i++)
            {
                var id = ranking[i];
                var mod = mods.FirstOrDefault(m => m.Id == id);
                var name = Ui.Text(mod?.Manifest.Name ?? id, wrap: false);
                name.VerticalAlignment = VerticalAlignment.Center;
                ToolTip.SetTip(name, id);
                var place = Ui.Text($"{i + 1}", "t3", wrap: false);
                place.VerticalAlignment = VerticalAlignment.Center;
                var buttons = Ui.Row(2,
                    Ui.Btn(null, "raise", "ghost sm", () => Change(() => _manager.MoveRanked(key, id, up: true)), "Up").With(b => b.IsEnabled = ranking[0] != id),
                    Ui.Btn(null, "lower", "ghost sm", () => Change(() => _manager.MoveRanked(key, id, up: false)), "Down").With(b => b.IsEnabled = ranking[^1] != id),
                    Ui.Btn(null, "x", "ghost sm", () => Change(() => _manager.Unrank(key, id)), "Take it out of the list: you are asked again when it brings the same thing as another mod"));
                buttons.VerticalAlignment = VerticalAlignment.Center;
                var on = Ui.Text(mod is null ? "not in your list" : mod.Held is not null ? "on, held" : mod.Enabled ? "on" : "off", "cap", wrap: false).Margin(8, 0, 12, 0);
                on.VerticalAlignment = VerticalAlignment.Center;
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,Auto,Auto"), Margin = new Thickness(12, 0, 0, 0) };
                Grid.SetColumn(name, 1);
                Grid.SetColumn(on, 2);
                Grid.SetColumn(buttons, 3);
                line.Children.Add(on);
                line.Children.Add(place);
                line.Children.Add(name);
                line.Children.Add(buttons);
                var row = new Border { Child = line, MinHeight = 36 };
                row.Classes.Add("row");
                if (i == 0) row.BorderThickness = default;
                rows.Children.Add(row);
            }
            all.Children.Add(Ui.Text("Where mods in this list bring the same thing differently, the highest that is on is used.", "t2"));
            all.Children.Add(Ui.Card(rows, padding: default(Thickness)));
            AddOne();
            if (plan is null) return;
            all.Children.Add(Ui.Sec("What it decides now"));
            if (plan.Ranked.Count == 0) all.Children.Add(Ui.Text(plan.Blocking.Any(p => p.Choices.Count > 0) ? "Nothing yet: the question above is open." : "Nothing: no two of these that are on bring the same thing differently.", "t2"));
            else all.Children.Add(Ui.Bullets(plan.Ranked.Select(r => (Decided(r), false)), small: true));
            GivenOrder();

            // mods that only meet in an order never come up in a question: they are put in here by hand
            void AddOne()
            {
                var more = _manager.Rankable(game);
                if (more.Count == 0) return;
                var pick = new ComboBox { PlaceholderText = "Add a mod…", ItemsSource = more.Select(m => m.Manifest.Name).ToList(), MinWidth = 200, MaxDropDownHeight = 320 };
                Avalonia.Automation.AutomationProperties.SetName(pick, "Add a mod to the priority");
                ToolTip.SetTip(pick, "Mods that are on, that the game loads in an order, and that aren't in the priority yet");
                pick.SelectionChanged += (_, _) =>
                {
                    // after the list has closed: the drawing takes this control away
                    if (pick.SelectedIndex is >= 0 and var at) Dispatcher.UIThread.Post(() => Change(() => _manager.Rank(game, more[at].Id)));
                };
                all.Children.Add(pick);
            }

            void GivenOrder()
            {
                if (plan is null || plan.Order.Written.Count == 0) return;
                all.Children.Add(Ui.Sec("The order the game is given"));
                all.Children.Add(Ui.Text("First to last. A mod that is higher in the priority is loaded later and goes over the others, unless the mods themselves want it otherwise.", "t2"));
                all.Children.Add(Ui.Bullets(plan.Order.Written.Select(w => ($"{w.What.Replace("{game}/", "", StringComparison.Ordinal)}: {string.Join(", ", w.Mods.Select(m => (m.Number + " " + m.Name).Trim()))}" +
                    (w.Arranged ? ". You or the game have put this list into another order, and it stays like that." : w.LastWins == false ? " (here the first one wins)" : ""), false)), small: true));
            }
        }

        static string Decided(SettledThing r)
        {
            var things = string.Join(", ", r.Things.Take(3)) + (r.Things.Count > 3 ? $" and {r.Things.Count - 3} more" : "");
            return r.OwnStays ? $"{things}: your own file is there and stays as it is."
                : $"{things}: {r.Used[0]}'s is used{(r.Used.Count > 1 ? $" ({PlanReport.Names([.. r.Used.Skip(1)])} {(r.Used.Count == 2 ? "brings" : "bring")} the same)" : "")}. Left out: {string.Join(", ", r.LeftOut)}.";
        }

        // one thing that isn't decided yet: every mod that can be used for it, with what is known of its own
        Control Question(Problem asked)
        {
            var rows = new StackPanel();
            foreach (var choice in asked.Choices)
            {
                var copies = asked.Copies.Where(c => c.ModId == choice.ModId).ToList();
                var facts = copies.Count == 0 ? "" : copies.Count == 1 ? copies[0].Facts.Value + PlanReport.SameCopy(asked, choice.ModId) : $"{System.IO.Path.GetFileName(copies[0].File)}: {copies[0].Facts.Value} (and {copies.Count - 1} more file{(copies.Count == 2 ? "" : "s")})";
                var words = Ui.Column(0, [Ui.Text(choice.Name, wrap: false), .. facts.Length == 0 ? Array.Empty<Control>() : [Ui.Text(facts, "cap")]]);
                words.VerticalAlignment = VerticalAlignment.Center;
                var use = Ui.Btn("Use this", classes: "sm", click: () => Change(() => _manager.RankOver(key, choice.ModId, choice.Over)), tip: UseTip(asked, choice, key)).Margin(12, 0, 12, 0);
                use.VerticalAlignment = VerticalAlignment.Center;
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 6, 0, 6) };
                Grid.SetColumn(use, 1);
                line.Children.Add(words);
                line.Children.Add(use);
                var row = new Border { Child = line, MinHeight = 36 };
                row.Classes.Add("row");
                if (rows.Children.Count == 0) row.BorderThickness = default;
                rows.Children.Add(row);
            }
            return Ui.Column(8, Ui.Text(asked.Choices.Count > 1 ? "Whose is used?" : "Can't be applied yet", "b"), Ui.Text(PlanReport.Question(asked) + ".", "t2"), Ui.Card(rows, padding: default(Thickness)));
        }

        Draw();
        close.Click += (_, _) => window.Close();
        window.ShowDialog(this);
    }

    /// <summary>
    /// Back to the game as Steam installed it, in two steps that are each the player's to start. The first takes out what
    /// isn't Steam's: it is quick, and most of the time it is all that is needed. The second lets Steam check the game's
    /// own files, which reads the whole game. The window says what was found, so the player can tell whether to bother.
    /// </summary>
    void ShowRevert(GameInfo game)
    {
        const string bySelf = "In Steam: right-click the game, Properties, Installed Files, “Verify integrity of game files”.";
        var words = Ui.Text("", "t2");
        var text = RawText("");
        var clean = Ui.Btn("Clean up", classes: "accent", tip: "Takes GDIMM's mods out of the game, and moves out what Steam didn't install. The game's own files stay as they are.");
        var check = Ui.Btn("Let Steam check the files", tip: "Steam compares every file of the game with its own and repairs what differs. " + RevertScan.CheckTakesLong);
        var close = Ui.Btn("Cancel");
        var back = Ui.Btn("Put back", tip: "Puts back the files that were moved out the last time");
        (clean.IsVisible, check.IsVisible, back.IsVisible) = (false, false, false);
        var copy = CopyAll(() => text.Text ?? "");
        var window = TextWindow($"Revert to the original game: {game.Game.Name}", words, text, [copy, back], close, check, clean);
        var busy = false;
        string? folder = null;      // where this window moved files to: the copies for Steam's check go there too

        async Task Work<T>(string saying, Func<T> work, Action<T> done)
        {
            busy = true;
            clean.IsEnabled = check.IsEnabled = back.IsEnabled = close.IsEnabled = copy.IsEnabled = false;
            words.Text = saying;
            try
            {
                done(await Task.Run(work));
            }
            catch (GdimmException e)
            {
                words.Text = "That didn't work.";
                text.Text = PlanReport.Tidy(e.Message);
                Ends();
            }
            finally
            {
                busy = false;
                clean.IsEnabled = check.IsEnabled = close.IsEnabled = copy.IsEnabled = true;
                back.IsVisible = back.IsEnabled = game.Context is not null && Revert.Earlier(game.Context).Count > 0;
            }
        }

        /// The game changed: the page behind this window shows it, and nothing can be applied meanwhile.
        async Task Change<T>(string saying, Func<T> work, Action<T> done)
        {
            _applying = true;
            Render();
            try
            {
                await Work(saying, work, done);
            }
            finally
            {
                _applying = false;
                _notice = null;
                LoadGame();
                Render();
            }
        }

        /// Nothing more to do here but to close.
        void Ends()
        {
            (clean.IsVisible, check.IsVisible) = (false, false);
            close.Content = "Close";
            close.Classes.Set("accent", true);
        }

        /// What the folder looks like now, and with it which step is next: cleaning up while there is something to move out,
        /// then Steam's check, which is offered and never started by itself.
        void Show(RevertScan scan, string done = "")
        {
            if (!scan.NothingToMove)
            {
                words.Text = "Step 1 of 2: clean up. Nothing is deleted: GDIMM's mods are taken out, and what Steam didn't install is moved into a folder next to the game's, from where it can be put back. That is quick. Whether Steam then checks the game's own files is step 2, and yours to choose.";
                text.Text = scan.Text();
                (clean.IsVisible, check.IsVisible) = (true, false);
                close.Content = "Cancel";
                return;
            }
            words.Text = scan.GameFilesDiffer
                ? "Step 2 of 2, if you want it: some of the game's own files are changed or missing, and only Steam's check puts those right. " + RevertScan.CheckTakesLong
                : "Step 2 of 2, if you want it: Steam's check of the game's own files. Nothing here says it is needed.";
            text.Text = done.Length > 0 ? done + scan.GameFiles().TrimEnd() : scan.Text();
            (clean.IsVisible, check.IsVisible) = (false, true);
            // the button that is most likely the right one is the coloured one
            check.Classes.Set("accent", scan.GameFilesDiffer);
            close.Classes.Set("accent", !scan.GameFilesDiffer);
            close.Content = "Close";
        }

        void Progress(string step) => Dispatcher.UIThread.Post(() =>
        {
            if (busy) words.Text = step;      // the last ones can come in after the end
        });

        clean.Click += async (_, _) => await Change("Moving files…", () =>
        {
            var mods = _manager.Applied(game).Count;
            var result = _manager.Revert(game, Progress);
            return (Mods: mods, Result: result, Now: _manager.LookForRevert(game));
        }, cleaned =>
        {
            folder = cleaned.Result.Folder;
            var done = "";
            if (cleaned.Mods > 0) done += $"{cleaned.Mods} mod{(cleaned.Mods == 1 ? "" : "s")} of GDIMM's taken out. {(cleaned.Mods == 1 ? "It is" : "They are")} still switched on: Apply puts {(cleaned.Mods == 1 ? "it" : "them")} back in.\n\n";
            if (folder is not null) done += $"{cleaned.Result.Moved} file{(cleaned.Result.Moved == 1 ? "" : "s")} moved to:\n{folder}\nIf the game works and you miss nothing, you can delete that folder.\n\n";
            Show(cleaned.Now, done.Length > 0 ? done : "Nothing was left to move out.\n\n");
        });
        check.Click += async (_, _) => await Change("Copying the changed files…", () =>
        {
            var changed = _manager.LookForRevert(game).Changed.Count;
            return (Changed: changed, Folder: _manager.KeepChangedFiles(game, folder, Progress));
        }, kept =>
        {
            folder = kept.Folder ?? folder;
            words.Text = "Steam's check.";
            text.Text = (kept.Changed > 0 ? $"{kept.Changed} changed file{(kept.Changed == 1 ? "" : "s")} copied to:\n{kept.Folder}\n\n" : "") +
                        (Manager.VerifyAddress(game) is { } address && OpenAddress(address)
                            ? "Steam is checking the game's own files now; its Downloads page shows how far it is.\nWait until it has finished, then apply your mods."
                            : "Now let Steam check the game's own files, then apply your mods.\n" + bySelf);
            Ends();
        });
        back.Click += async (_, _) => await Change("Moving files…", () =>
        {
            var from = Revert.Earlier(game.Context!)[0];
            var (returned, stayed) = _manager.PutBack(game, from);
            return $"{returned} file{(returned == 1 ? "" : "s")} put back." +
                   (stayed > 0 ? $"\n{stayed} stayed in the folder, because the game has files in those places again or is another version now:\n{from}" : "");
        }, said =>
        {
            words.Text = "Done.";
            text.Text = said;
            Ends();
        });
        close.Click += (_, _) => window.Close();
        window.Closing += (_, e) => e.Cancel = busy;      // it is moving files: that ends first
        window.Opened += async (_, _) => await Work("Looking through the game's folder…", () => _manager.LookForRevert(game), found => Show(found));
        window.ShowDialog(this);
    }

    /// <summary>Hands an address to the system (Steam's, here). False, with the reason in the status line, when nothing took it.</summary>
    bool OpenAddress(string address)
    {
        var steams = address.StartsWith("steam:", StringComparison.OrdinalIgnoreCase);
        if (steams && Pretend.Steam is not null)
        {
            Say(Pretend.NoPlay);
            return false;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say((steams ? "Couldn't reach Steam: " : "Couldn't open it: ") + e.Message);
            return false;
        }
    }
}
