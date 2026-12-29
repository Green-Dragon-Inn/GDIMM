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

    /// <summary>What stands in the way of the current game's mods, or what just went wrong, as one text for whoever helps.</summary>
    void ShowDetails()
    {
        if (_game is not { } game) return;
        var text = RawText(_manager.Describe(game, _plan, _notice is { Bad: true } notice ? notice.Text : null));
        var close = Ui.Btn("Close", classes: "accent");
        var revert = Ui.Btn("Revert to the original game…", "undo");
        var changedByOthers = _plan is null || _plan.Blocking.Any(p => p.Kind is ProblemKind.UnexpectedFiles or ProblemKind.GameFiles);
        var copy = CopyAll(() => text.Text ?? "");
        var window = TextWindow($"Details: {game.Game.Name}", null, text, changedByOthers && Manager.CanRevert(game) ? [revert] : [], copy, close);
        close.Click += (_, _) => window.Close();
        revert.Click += (_, _) =>
        {
            window.Close();
            ShowRevert(game);
        };
        window.ShowDialog(this);
    }

    /// <summary>Back to the game as Steam installed it: shows what would go, does it when asked to, and says where everything went.</summary>
    void ShowRevert(GameInfo game)
    {
        const string bySelf = "In Steam: right-click the game, Properties, Installed Files, “Verify integrity of game files”.";
        var words = Ui.Text("", "t2");
        var text = RawText("");
        var go = Ui.Btn("Revert", classes: "accent");
        var close = Ui.Btn("Cancel");
        var back = Ui.Btn("Put back", tip: "Puts back the files that were moved out the last time");
        back.IsVisible = false;
        var copy = CopyAll(() => text.Text ?? "");
        var window = TextWindow($"Revert to the original game: {game.Game.Name}", words, text, [copy, back], close, go);
        var busy = false;

        async Task Work(string saying, Func<string> work, Action<string> done)
        {
            busy = true;
            go.IsEnabled = back.IsEnabled = close.IsEnabled = copy.IsEnabled = false;
            words.Text = saying;
            try
            {
                done(await Task.Run(work));
            }
            catch (GdimmException e)
            {
                words.Text = "That didn't work.";
                text.Text = PlanReport.Tidy(e.Message);
                go.IsVisible = false;
                close.Content = "Close";
            }
            finally
            {
                busy = false;
                close.IsEnabled = copy.IsEnabled = true;
                back.IsVisible = back.IsEnabled = game.Context is not null && Revert.Earlier(game.Context).Count > 0;
            }
        }

        /// The game changed: the page behind this window shows it, and nothing can be applied meanwhile.
        async Task Change(string saying, Func<string> work, Action<string> done)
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

        void Finished(string what)
        {
            words.Text = "Done.";
            text.Text = what;
            go.IsVisible = false;
            close.Content = "Close";
        }

        void Progress(string step) => Dispatcher.UIThread.Post(() =>
        {
            if (busy) words.Text = step;      // the last ones can come in after the end
        });

        go.Click += async (_, _) => await Change("Moving files…", () =>
        {
            var result = _manager.Revert(game, Progress);
            return result.Folder is null ? "" : $"{result.Moved} file{(result.Moved == 1 ? "" : "s")} moved to:\n{result.Folder}\n\nIf the game works and you miss nothing, you can delete that folder.\n\n";
        }, moved => Finished(moved + (Manager.VerifyAddress(game) is { } address && OpenAddress(address)
            ? "Steam is checking the game's own files now; its Downloads page shows how far it is.\nWait until it has finished, then apply your mods."
            : "Now let Steam check the game's own files, then apply your mods.\n" + bySelf)));
        back.Click += async (_, _) => await Change("Moving files…", () =>
        {
            var folder = Revert.Earlier(game.Context!)[0];
            var (returned, stayed) = _manager.PutBack(game, folder);
            return $"{returned} file{(returned == 1 ? "" : "s")} put back." +
                   (stayed > 0 ? $"\n{stayed} stayed in the folder, because the game has files in those places again or is another version now:\n{folder}" : "");
        }, Finished);
        close.Click += (_, _) => window.Close();
        window.Closing += (_, e) => e.Cancel = busy;      // it is moving files: that ends first
        window.Opened += async (_, _) => await Work("Looking through the game's folder…", () =>
        {
            var scan = _manager.LookForRevert(game);
            Dispatcher.UIThread.Post(() => go.Content = scan.IsClean ? "Let Steam check the files" : "Revert");
            return scan.Text();
        }, found =>
        {
            words.Text = "Nothing is deleted: what isn't Steam's is moved into a folder next to the game's. After that, Steam checks the game's own files and repairs them.";
            text.Text = found;
            go.IsEnabled = true;
        });
        window.ShowDialog(this);
    }

    /// <summary>Hands an address to the system (Steam's, here). False, with the reason in the status line, when nothing took it.</summary>
    bool OpenAddress(string address)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say("Couldn't reach Steam: " + e.Message);
            return false;
        }
    }
}
