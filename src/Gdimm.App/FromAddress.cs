using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>Adding a mod or plugin from an address that is pasted on the Downloads page. The work is in Gdimm.Core's FromAddress.</summary>
public partial class MainWindow
{
    string _fromText = "";
    CancellationTokenSource? _fromStop;      // set while an address is looked up or fetched from
    string _fromSaid = "";
    (long Done, long Total) _fromSize;
    TextBox? _fromBox;
    TextBlock? _fromStep;
    ProgressBar? _fromBar;

    Control AddressBox()
    {
        var busy = _fromStop is not null;
        // the page is drawn again while something else downloads: whoever is typing here keeps their place
        var caret = _fromBox is { IsFocused: true } before ? before.CaretIndex : -1;
        var box = new TextBox { Watermark = "https://github.com/OWNER/REPO", Text = _fromText, IsReadOnly = busy };
        box.TextChanged += (_, _) => _fromText = box.Text ?? "";
        // a box of one line ends what is pasted at its first line break, and an address is often copied with one before it
        box.PastingFromClipboard += async (_, e) =>
        {
            e.Handled = true;
            if (Clipboard is { } clipboard && await clipboard.TryGetTextAsync() is { } pasted) box.SelectedText = pasted.Trim().ReplaceLineEndings("");
        };
        box.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await AddFromAddress();
        };
        if (caret >= 0) box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.CaretIndex = caret;
        });
        _fromBox = box;
        var button = busy ? Ui.Btn("Stop", "x", click: () => _fromStop?.Cancel()) : Ui.Btn("Find", "search", "accent", async () => await AddFromAddress());
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(button, 1);
        line.Children.Add(box);
        line.Children.Add(button);
        _fromStep = Ui.Text(busy ? _fromSaid : $"Paste the address of a mod or plugin: a file, a feed.json{(_manager.AsksThunderstore ? ", a GitHub repository, or a page on thunderstore.io" : ", or a GitHub repository")}. You see what it is before anything is added.", "cap");
        _fromBar = new ProgressBar { Minimum = 0, Height = 3, MinHeight = 3, IsVisible = busy };
        ShowFromSize();
        return Ui.Column(0, Ui.Text("Add from an address", "h2").Margin(0, 0, 0, 8), Ui.Card(Ui.Column(8, line, _fromStep, _fromBar), round: true, padding: new Thickness(14, 12)));
    }

    void ShowFromSize()
    {
        if (_fromBar is null || _fromStep is null) return;
        var (done, total) = _fromSize;
        (_fromBar.IsIndeterminate, _fromBar.Maximum, _fromBar.Value) = (total <= 0, Math.Max(1, total), done);
        if (_fromStop is not null) _fromStep.Text = _fromSaid;
    }

    async Task AddFromAddress()
    {
        if (_fromStop is not null) return;
        var address = _fromText.Trim();
        using var stop = _fromStop = new CancellationTokenSource();
        void Busy(string says)
        {
            (_fromSaid, _fromSize) = (says, default);
            Render();
        }
        _notice = null;
        Busy("Looking at what is there…");
        Notice? said = null;
        try
        {
            var found = await Task.Run(() => FromAddress.Look(address, stop.Token, _manager.AsksThunderstore));
            // where the address tells all there is to know, the question comes before the download; else the file is asked first what it is
            var chosen = found.Files.Count > 1 || found.Files[0].Described ? await Choose(found.Files, "") : found.Files;
            stop.Token.ThrowIfCancellationRequested();
            if (chosen.Count == 0) return;
            Busy("Downloading…");
            using var place = new FromAddress.Landing(_manager.DownloadsDir);
            var last = DateTime.MinValue;
            var (here, problems) = await Task.Run(() => FromAddress.Get(chosen, place, (item, done, total) =>
            {
                if ((DateTime.UtcNow - last).TotalMilliseconds < 150 && done != total) return;
                last = DateTime.UtcNow;
                Dispatcher.UIThread.Post(() =>
                {
                    _fromSize = (done, total);
                    _fromSaid = $"Downloading {item.Label} · {Ui.Size(done)}{(total > 0 ? $" of {Ui.Size(total)}" : "")}";
                    ShowFromSize();
                });
            }, stop.Token, imports: true));
            var sure = here.Where(h => h.AsSaid).ToList();
            if (here.Count > sure.Count)
            {
                Busy("Downloaded. Nothing is added yet.");
                sure.AddRange(await Choose([.. here.Where(h => !h.AsSaid)], chosen.Any(c => c.Described) ? "This is not what the address said it would be. What the files themselves say:" : ""));
            }
            stop.Token.ThrowIfCancellationRequested();
            if (sure.Count > 0) await AddFiles(sure.Select(s => s.File!), found, sure.Where(s => s.Kind == "plugin").Select(s => s.Id!).ToHashSet(), sure);
            if (sure.Count > 0 && _notice is { Bad: false }) _fromText = "";
            if (problems.Count > 0) said = new(string.Join("\n", problems.Concat(sure.Count > 0 && _notice is { } added ? [added.Text] : [])), true, sure.Count > 0 ? "Not all of it was added" : "Not added");
        }
        catch (OperationCanceledException) { }
        catch (GdimmException e)
        {
            said = new(e.Message, true, "Not added");
        }
        finally
        {
            _fromStop = null;
            if (said is not null) _notice = said;
            Render();
        }
    }

    /// <summary>
    /// Shows what there is and returns what the player wants of it: one thing to say yes to, or several to tick. What they
    /// have already isn't ticked, and neither is a plugin. With a plugin chosen, the button that adds is not the one that is offered first.
    /// </summary>
    async Task<IReadOnlyList<Offered>> Choose(IReadOnlyList<Offered> items, string above)
    {
        var chosen = items.Where(i => items.Count == 1 || i.Kind != "plugin" && i.Have(_manager).Needed).ToHashSet();
        var add = Ui.Btn("Add");
        var cancel = Ui.Btn("Cancel");
        var warning = Ui.Note("warn", Ui.Text(FromAddress.Warning));
        var rows = new StackPanel();

        void Buttons()
        {
            var plugin = chosen.Any(c => c.Kind == "plugin");
            add.Content = !chosen.All(c => c.Described) ? "Download" : items.Count == 1 ? plugin ? "Add plugin" : "Add" : $"Add {chosen.Count}";
            add.IsEnabled = chosen.Count > 0;
            add.Classes.Set("accent", !plugin);
            cancel.Classes.Set("accent", plugin);
            warning.IsVisible = plugin;
        }

        foreach (var item in items)
        {
            var words = Ui.Column(0, Ui.Text(item.Label, "b"), Ui.Text(item.Facts, "cap"));
            if (item.Have(_manager).Words is { } have) words.Children.Add(Ui.Text(have, "cap"));
            if (item.Signed(_manager) is { } signed) words.Children.Add(Ui.Text(signed, "cap"));
            Control line = words;
            if (items.Count > 1)
            {
                var check = new CheckBox { Content = words, IsChecked = chosen.Contains(item), Padding = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) chosen.Add(item);
                    else chosen.Remove(item);
                    Buttons();
                };
                line = check;
            }
            var row = new Border { Child = line, Padding = new Thickness(12, 8) };
            row.Classes.Add("row");
            if (rows.Children.Count == 0) row.BorderThickness = default;
            rows.Children.Add(row);
        }
        Buttons();
        var body = Ui.Column(12, Ui.Text(above.Length > 0 ? above : items.Count == 1 ? "This is what is there:" : "This is what is there. Choose what you want:", "t2"),
            Ui.Card(new ScrollViewer { Content = rows, MaxHeight = 360 }, padding: default(Thickness)), warning);
        var window = Dialog(items.Count > 1 ? "Add from an address" : items[0].Kind == "plugin" ? "Add a plugin?" : "Add a mod?", body, add, cancel);
        var yes = false;
        add.Click += (_, _) =>
        {
            yes = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Opened += (_, _) => (chosen.Any(c => c.Kind == "plugin") ? cancel : add).Focus();
        await window.ShowDialog(this);
        return yes ? [.. items.Where(chosen.Contains)] : [];
    }
}
