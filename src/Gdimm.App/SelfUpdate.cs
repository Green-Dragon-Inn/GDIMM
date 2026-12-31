using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>The manager's own updates, as the player sees them: one notice above the page. The work is in Gdimm.Core's SelfUpdate.</summary>
public partial class MainWindow
{
    bool _updating;

    /// <summary>What the last update left beside the program goes: at once, or as soon as the old manager has closed.</summary>
    static void ClearAfterUpdate()
    {
        if (!ProgramFile.CanUpdate) return;
        var program = ProgramFile.Location!;
        _ = Task.Run(async () =>
        {
            for (var round = 0; round < 15 && !SelfUpdate.CleanUp(program); round++) await Task.Delay(1000);
        });
    }

    async Task LookForManager(bool byHand)
    {
        if (_updating) return;
        if (byHand) Say("Looking for a newer version of the manager…");
        var (newer, problem) = await SelfUpdate.Ask(_manager, ManagerInfo.Version, byHand, DateTime.UtcNow);
        if (_updating) return;
        if (newer is not null)
        {
            Offer(newer);
            if (byHand) Say($"GDIMM {newer.Version} is out.");
        }
        else if (byHand) Say(problem ?? $"No newer version is known. This is {ManagerInfo.Version}.");
    }

    void ShowUpdate(Control? notice)
    {
        if (_replacedShown) return;
        TopNotice.Content = notice;
        TopNotice.IsVisible = notice is not null;
    }

    /// <param name="failed">why the update that was just tried didn't happen</param>
    void Offer(ManagerRelease release, string? failed = null)
    {
        var here = ProgramFile.CanUpdate && release.CanDownload;
        var text = Ui.Column(0,
            Ui.Text(failed is null ? $"GDIMM {release.Version} is out." : $"The update to GDIMM {release.Version} didn't work.", "b"),
            Ui.Text(failed ?? $"You have {ManagerInfo.Version}. " + (here ? "“Update now” downloads it and starts the manager again. Your mods and choices stay as they are."
                : ProgramFile.CanUpdate ? $"It has no download for this system that the manager can use: {release.Page}"
                : $"This one runs from a build folder and doesn't replace itself. The release is at {release.Page}"), "cap"));
        var actions = new List<Control> { Ui.Btn("What's new", "doc", click: () => ShowNotes(release)) };
        if (here && failed is not null) actions.Add(Ui.Btn("Open the release", click: () => OpenAddress(release.Page)));
        actions.Add(here ? Ui.Btn(failed is null ? "Update now" : "Try again", "down", "accent", async () => await UpdateManager(release))
            : Ui.Btn("Open the release", classes: "accent", click: () => OpenAddress(release.Page)));
        actions.Add(Ui.Btn(null, "x", "ghost", () =>
        {
            SelfUpdate.Leave(_manager, release);
            ShowUpdate(null);
        }, $"Not now. {release.Version} isn't offered again at start; Settings has a button that finds it."));
        ShowUpdate(Ui.Info(failed is null ? null : "warn", failed is null ? "info" : "warn", text, [.. actions]));
    }

    /// <summary>The release's notes, as they were written.</summary>
    void ShowNotes(ManagerRelease release)
    {
        const int most = 50_000;
        var notes = release.Notes.Length > most ? release.Notes[..most] + "\n…" : release.Notes;
        var text = RawText(notes.Trim().Length == 0 ? "The release has no notes." : notes.ReplaceLineEndings("\n"));
        var close = Ui.Btn("Close", classes: "accent");
        var window = TextWindow($"What's new in GDIMM {release.Version}", null, text, [Ui.Btn("Open the release", click: () => OpenAddress(release.Page))], CopyAll(() => text.Text ?? ""), close);
        close.Click += (_, _) => window.Close();
        window.ShowDialog(this);
    }

    /// <summary>Something would be cut short by starting again: an Apply, here or in another GDIMM, a download, a plugin's work.</summary>
    bool InTheMiddle()
    {
        if (_applying || _fromStop is not null || _downloads.Any(d => d.State == "running") || _manager.Plugins().Any(p => _plugins.Busy(p.Id))) return true;
        foreach (var game in _manager.Games())
        {
            try
            {
                if (game.Context is { } context && _manager.State(context).Busy) return true;
            }
            catch (GdimmException) { }      // records that can't be read: nobody is applying with those
        }
        return false;
    }

    async Task UpdateManager(ManagerRelease release)
    {
        if (_updating || SelfUpdate.ThisSystem is not { } system || !ProgramFile.CanUpdate) return;
        if (ProgramFile.Replaced)
        {
            CheckProgramFile();      // another window has updated already: this one only has to be started again
            return;
        }
        var program = ProgramFile.Location!;
        _updating = true;
        using var stop = new CancellationTokenSource();
        var step = Ui.Text("Downloading…", "cap");
        var bar = new ProgressBar { Minimum = 0, Height = 3, MinHeight = 3, Margin = new Thickness(0, 8, 0, 0), IsIndeterminate = true };
        var stopping = Ui.Btn("Stop", "x", click: stop.Cancel);
        ShowUpdate(Ui.Info(null, "down", Ui.Column(0, Ui.Text($"Updating to GDIMM {release.Version}", "b"), step, bar), stopping));
        var started = false;
        string? failed = null;
        try
        {
            using var place = await Task.Run(() => new SelfUpdate.Workplace(program));
            var last = DateTime.MinValue;
            var fresh = await Task.Run(async () =>
            {
                var file = await SelfUpdate.Fetch(release, ManagerInfo.Version, system, place, (done, total) =>
                {
                    if ((DateTime.UtcNow - last).TotalMilliseconds < 150 && done < total) return;
                    last = DateTime.UtcNow;
                    Dispatcher.UIThread.Post(() =>
                    {
                        step.Text = done < total ? $"{Ui.Size(done)} of {Ui.Size(total)} · {done * 100 / total}%" : "Checking it…";
                        (bar.IsIndeterminate, bar.Maximum, bar.Value) = (false, total, done);
                    });
                }, stop.Token);
                await SelfUpdate.TryOut(file, release.Version, TimeSpan.FromMinutes(1));
                return file;
            }, stop.Token);
            while (InTheMiddle())
            {
                step.Text = "It is ready. The manager starts again as soon as what is being done now is finished.";
                await Task.Delay(500, stop.Token);
            }
            stop.Token.ThrowIfCancellationRequested();
            // from here on nothing else gets a turn in this window until it closes
            FocusManager?.Focus(null);      // a setting that is being typed is kept when its box is left
            if (ProgramFile.Replaced) throw new GdimmException("The manager was replaced by another version meanwhile.");
            place.StillChecked(fresh);
            var putBack = SelfUpdate.Swap(program, fresh, moveAside: OperatingSystem.IsWindows());
            started = ProgramFile.Restart();
            if (!started)
            {
                putBack();
                throw new GdimmException("The new version couldn't be started, so the old one was put back.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            failed = Trouble.Cause(e);
            if (e is not GdimmException) Trouble.Log(e, "updating the manager");
        }
        finally
        {
            _updating = false;
        }
        if (started)
        {
            _replacedShown = true;      // it was, by this window, which is on its way out
            Close();
            return;
        }
        Offer(release, failed);
    }
}
