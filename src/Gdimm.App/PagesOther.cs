using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

public partial class MainWindow
{
    /// <summary>The way back to the game a page belongs to, with where in it the page is.</summary>
    Control Crumb(string game, string? where = null)
    {
        var row = Ui.Row(8, Ui.Btn(game, "back", "ghost sm", () => Go("mods")));
        if (where is not null) row.Children.Add(Ui.Text(where, "cap", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        return row.Margin(-8, -6, 0, 8);
    }

    // ---- Documents: what a mod brings for the player to read

    Control PageReader()
    {
        var page = new StackPanel();
        var mod = _mods.FirstOrDefault(m => m.Id == _docMod && m.Manifest.Docs.Count > 0) ?? _mods.FirstOrDefault(m => m.Manifest.Docs.Count > 0);
        if (mod is null || _game is null)
        {
            page.Children.Add(PageHead("Documents", [Ui.Btn("Back to Mods", "back", click: () => Go("mods"))]));
            page.Children.Add(Ui.Text("No mod for this game has documents.", "t2"));
            return page;
        }
        var docs = mod.Manifest.Docs;
        var doc = docs[Math.Clamp(_docIndex, 0, docs.Count - 1)];
        string source;
        try
        {
            source = mod.Package.ReadText(doc.File);
        }
        catch (GdimmException e)
        {
            source = "";
            page.Children.Add(Ui.Info("crit", "warn", Ui.Text(e.Message)));
        }
        var lineCount = source.Split('\n').Length;
        page.Children.Add(Crumb(_game.Game.Name, mod.Manifest.Name));
        page.Children.Add(Ui.Text(doc.Title, "h1"));
        page.Children.Add(Ui.Text($"Comes with {mod.Manifest.Name} · {lineCount} lines · {Ui.Size(mod.Package.Files[doc.File].Size)}", "cap").Margin(0, 2, 0, 0));

        var rendered = _docSource ? null : Markdown.Render(source);
        var sections = rendered?.Sections.ToList() ?? [];
        var count = Ui.Text("", "cap");
        count.VerticalAlignment = VerticalAlignment.Center;

        var left = new List<Control>();
        if (docs.Count > 1)
            left.Add(Ui.Combo([.. docs.Select(d => $"{d.Title} ({d.File})")], docs.ToList().IndexOf(doc), i =>
            {
                _docIndex = i;
                _docQuery = "";
                MainScroll.Offset = default;
                Render();
            }, 240));
        if (rendered is not null)
        {
            left.Add(Ui.Search("Filter this document", _docQuery, q =>
            {
                _docQuery = q;
                var n = rendered.Filter(q);
                count.Text = q.Trim().Length == 0 ? "" : n == 0 ? "No matches. Try a shorter word." : $"{n} match{(n == 1 ? "" : "es")}";
            }, 240));
            left.Add(count);
        }
        var right = new List<Control>();
        if (sections.Count > 0)
        {
            var jump = new ComboBox { PlaceholderText = "Jump to section", ItemsSource = sections.Select(s => (s.HeadingLevel == 3 ? "    " : "") + s.Text).ToList(), MinWidth = 200, MaxDropDownHeight = 420 };
            jump.SelectionChanged += (_, _) =>
            {
                if (jump.SelectedIndex < 0) return;
                sections[jump.SelectedIndex].Control.BringIntoView();
                jump.SelectedIndex = -1;
            };
            right.Add(jump);
        }
        right.Add(Ui.Seg(["Formatted", "Source"], _docSource ? 1 : 0, i =>
        {
            _docSource = i == 1;
            Render();
        }));
        page.Children.Add(Ui.Bar(left, right));
        if (_adv) page.Children.Add(Ui.Text($"{Path.GetFileName(mod.Package.Location)} › {doc.File} · Markdown · UTF-8", "cap mono").Margin(2, 0, 0, 10));

        Control body = rendered is not null
            ? rendered.Root
            : new SelectableTextBlock { Text = source, TextWrapping = TextWrapping.Wrap }.With(t => t.Classes.Add("mono")).Margin(0, 8, 0, 0);
        if (rendered is not null && _docQuery.Length > 0)
        {
            var n = rendered.Filter(_docQuery);
            count.Text = n == 0 ? "No matches. Try a shorter word." : $"{n} match{(n == 1 ? "" : "es")}";
        }
        page.Children.Add(Ui.Card(body, round: true, padding: new Thickness(24, 8, 24, 24)));
        return page;
    }

    // ---- Downloads: newer versions, from where their makers publish them

    Control PageDownloads()
    {
        var page = new StackPanel();
        page.Children.Add(PageHead("Downloads",
        [
            Ui.Btn("Check for updates", "refresh", click: async () => await CheckUpdates(), tip: "Asks where the makers of your mods and plugins publish newer versions"),
            Ui.Btn("Add from file", "add", click: async () => await PickFiles()),
            Ui.Btn("Open downloads folder", "folder", click: () => OpenFolder(_manager.DownloadsDir)),
        ]));

        page.Children.Add(AddressBox());

        var feeds = _manager.Library().Count(p => (p.Manifest.Updates ?? _manager.SourceOf("mod", p.Manifest.Id, p.Manifest.Game.Key)) is not null) + _manager.Plugins().Count(p => (p.Updates ?? _manager.SourceOf("plugin", p.Id, p.Game.Key)) is not null);
        var all = _manager.Library().Count + _manager.Plugins().Count;

        StackPanel Section(string title, IEnumerable<DownloadItem> items, string empty)
        {
            var list = new StackPanel();
            foreach (var d in items)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 12, Margin = new Thickness(14, 10) };
                var size = d.Total > 0 ? Ui.Size(d.Total) : "";
                var sub = d.State switch
                {
                    "ready" => $"{size} · Downloaded, ready to install",
                    "running" => d.Total > 0 ? $"{Ui.Size(d.Done)} of {size} · {d.Done * 100 / Math.Max(1, d.Total)}%" : Ui.Size(d.Done),
                    "failed" => d.Error ?? "It didn't arrive.",
                    _ => $"You have {d.Item!.Current}{(size.Length > 0 ? " · " + size : "")}",
                };
                var where = d.Item is { } a ? $"{a.GameName}{(a.Kind == "plugin" ? " · plugin" : "")} · " : "";
                var text = Ui.Column(0, Ui.Text(d.Name), Ui.Text(where + sub, d.State == "failed" ? "cap crit" : "cap"));
                if (_adv && d.Item is not null) text.Children.Add(Ui.Text(d.Item.Url, "cap mono"));
                row.Children.Add(text);
                Control actions = d.State switch
                {
                    "ready" => Ui.Row(4, Ui.Btn("Install", classes: "accent", click: async () => await Install(d)), Ui.Btn(null, "x", click: () =>
                    {
                        try
                        {
                            if (d.File is not null) File.Delete(d.File);
                        }
                        catch (IOException) { }
                        _downloads.Remove(d);
                        Render();
                    }, tip: "Throw this download away")),
                    "running" => Ui.Btn(null, "x", click: () => d.Cancel?.Cancel(), tip: "Cancel"),
                    _ => Ui.Btn(d.State == "failed" ? "Try again" : "Download", "down", click: async () => await Download(d)),
                };
                actions.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
                if (d.State == "running")
                {
                    var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, d.Total), Value = d.Done, Height = 3, MinHeight = 3, Margin = new Thickness(0, 8, 0, 0), IsIndeterminate = d.Total <= 0 };
                    Grid.SetRow(bar, 1);
                    Grid.SetColumnSpan(bar, 2);
                    row.Children.Add(bar);
                }
                var line = new Border { Child = row };
                if (list.Children.Count > 0) line.Classes.Add("line");
                list.Children.Add(line);
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text(empty, "t2").With(t => t.TextAlignment = TextAlignment.Center).Margin(20, 30, 20, 30));
            return Ui.Column(0, Ui.Text(title, "h2"), Ui.Card(list, round: true));
        }

        var nothingNew = feeds == 0
            ? all == 0 ? "You have no mods yet." : "None of your mods says where its updates are published, so there is nothing to look for. New versions come as files, as before."
            : $"Nothing newer than what you have. ({feeds} of your {all} mods and plugins say where their updates are.)";
        page.Children.Add(Section("Newer versions", _downloads.Where(d => d.State is "available" or "failed"), nothingNew));
        if (_downloads.Any(d => d.State == "running")) page.Children.Add(Section("In progress", _downloads.Where(d => d.State == "running"), ""));
        page.Children.Add(Section("Ready to install", _downloads.Where(d => d.State == "ready"), "Nothing waiting. Installed mods are on their game's page."));
        return page;
    }

    // ---- Settings: the manager's own

    /// <summary>Lets go of every mod's older versions that are over the limit, after asking.</summary>
    void MenuEntry(Func<IReadOnlyList<string>> change, string done)
    {
        try
        {
            change();
            Say(done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or GdimmException)
        {
            Say("That didn't work: " + e.Message);
        }
        Render();
    }

    async Task CleanUpVersions()
    {
        try
        {
            var scan = _manager.LookForOlder();
            if (scan.Going.Count == 0)
            {
                Say("Nothing to clean up: no older versions are over the limit.");
                return;
            }
            var lines = scan.Lines();
            var shown = string.Join("\n", lines.Take(10)) + (lines.Count > 10 ? $"\nand {lines.Count - 10} more mods" : "");
            if (!await Confirm("Clean up older versions?", $"{scan.Summary()}, will be deleted from this PC. Nothing in your games changes.\n\n{shown}", "Delete")) return;
            Say(_manager.CleanUp(scan).Message());
            LoadGame();
        }
        catch (GdimmException e)
        {
            _notice = new(e.Message, true);
        }
        Render();
    }

    Control PageOptions()
    {
        var page = new StackPanel();
        page.Children.Add(PageHead("Settings"));

        page.Children.Add(Ui.Text("General", "h2").Margin(0, 0, 0, 8));
        var themes = new[] { "system", "light", "dark" };
        page.Children.Add(Ui.SetRow("App theme", "Match your system or pick one.",
            Ui.Combo(["Use system setting", "Light", "Dark"], Math.Max(0, Array.IndexOf(themes, _manager.Option("theme", "system"))), i =>
            {
                _manager.SetOption("theme", themes[i]);
                ApplyTheme();
                Render();
            }, 200)));
        // the colour: a dot per tint, in the colour it has in the theme that shows now
        var current = Tints.Get(_manager.Option("tint", Tints.Default));
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var tint in Tints.All)
        {
            var id = tint.Id;
            var dot = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Tints.Shown(tint)),
            };
            // the chosen one has a ring around it, with a gap between
            Control shown = tint == current
                ? new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2), Child = dot }.With(b => b.Classes.Add("dot"))
                : dot;
            var pick = new Button { Content = shown, Width = 28, Height = 28, MinHeight = 28, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(14) };
            pick.Classes.Add("ghost");
            ToolTip.SetTip(pick, tint.Name);
            pick.Click += (_, _) =>
            {
                _manager.SetOption("tint", id);
                Tints.Apply(id);
                Render();
            };
            dots.Children.Add(pick);
        }
        page.Children.Add(Ui.SetRow("Colour", current.Id == "blue" ? "Grey: plain grey surfaces, with a blue accent." : $"{current.Name}: the accent, and a faint tint of it in the background.", dots));
        var sharpness = new[] { "system", "sharp", "soft" };
        var text = SystemText.Desktop();
        var found = OperatingSystem.IsLinux()
            ? $"Your system: {(text.Rendering == TextRenderingMode.SubpixelAntialias ? "subpixel smoothing" : text.Rendering == TextRenderingMode.Alias ? "no smoothing" : "greyscale smoothing")}, " +
              $"{text.Hinting.ToString().ToLowerInvariant()} hinting, {text.UiFont ?? "the default font"} (from {text.Source})."
            : "";
        page.Children.Add(Ui.SetRow("Text", ("How letters are drawn. “Like the system” follows your desktop's own font settings. " + found).Trim(),
            Ui.Combo(["Like the system", "Sharper", "Softer"], Math.Max(0, Array.IndexOf(sharpness, _manager.Option("text", "system"))), i =>
            {
                _manager.SetOption("text", sharpness[i]);
                Dress(this);
                Render();
            }, 200)));
        var weights = new[] { "auto", "normal", "light" };
        page.Children.Add(Ui.SetRow("Text weight", "How heavy letters are. This program draws light text on a dark background heavier than other programs do, so in the dark theme “Automatic” uses a lighter face to make up for it.",
            Ui.Combo(["Automatic", "As the font is", "Lighter"], Math.Max(0, Array.IndexOf(weights, _manager.Option("weight", "auto"))), i =>
            {
                _manager.SetOption("weight", weights[i]);
                SystemText.ApplyWeights(weights[i]);
                Render();
            }, 200)));
        page.Children.Add(Ui.SetRow("Advanced details", "Show file paths, build IDs and sizes, across the app. Leave off for a simpler view.", Ui.Switch(_adv, SetAdvanced)));
        page.Children.Add(Ui.SetRow("Check for updates on start", "Looks for newer versions of your mods each time the manager opens, and for a newer version of the manager itself (that at most once an hour). Only mods that name an address for their updates are asked about; the manager's own releases are on GitHub.",
            Ui.Switch(_manager.Option("check_updates", "true") == "true", on => _manager.SetOption("check_updates", on ? "true" : "false"))));

        page.Children.Add(Ui.SetRow("Older versions of mods", "How much room each mod's older versions may take. The version in use, the newest, the one before it and the ones you pinned are always kept.",
            Ui.Combo([.. OlderVersions.Limits.Select(l => l.Label)], OlderVersions.Limits.ToList().IndexOf(_manager.VersionLimit), i =>
            {
                _manager.SetVersionLimit(OlderVersions.Limits[i]);
                Render();
            }, 200)));
        var older = _manager.LookForOlder();
        var over = older.Going.Count > 0 ? $"{older.Summary()}, {(older.Going.Count == 1 ? "is" : "are")} over the limit." : older.Older.Count > 0 ? "All of it is within the limit." : "";
        if (older.LeftAlone.Count > 0) over = $"{over} What is in {string.Join(", ", older.LeftAlone)} can't be told right now, so those versions all stay.".Trim();
        page.Children.Add(Ui.SetRow("Room for older versions", $"Older versions take {(older.Older.Count == 0 ? "no room" : Ui.Size(older.Room))} now. {over}".Trim(),
            Ui.Btn("Clean up now", "trash", click: async () => await CleanUpVersions())));

        if (OperatingSystem.IsLinux() && Path.GetDirectoryName(Environment.ProcessPath) is { } here)
        {
            // the download is one file with no installer: this is how it gets into the desktop's list of programs
            var data = DesktopEntry.DataHome();
            var there = File.Exists(DesktopEntry.EntryFile(data));
            page.Children.Add(Ui.SetRow("Application menu", there
                    ? "GDIMM is in your desktop's menu. Add it again after moving this program to another folder."
                    : "Puts GDIMM into your desktop's menu of programs, with its icon. Nothing else is installed.",
                Ui.Row(8,
                    Ui.Btn(there ? "Add again" : "Add to menu", click: () => MenuEntry(() => DesktopEntry.Write(here, data), "GDIMM is in your desktop's menu now.")),
                    Ui.Btn("Remove", click: () => MenuEntry(() => DesktopEntry.Remove(data), "GDIMM is out of your desktop's menu.")).With(b => b.IsVisible = there))));
        }

        page.Children.Add(Ui.Text("Plugins", "h2"));
        page.Children.Add(Ui.Text("A plugin adds pages of tools to one game: what a mod can't do, because a mod is only a list of file changes. A plugin is a program and can do anything you can, so add only those whose maker you know.", "cap").Margin(0, 0, 0, 8));
        var plugins = _manager.Plugins();
        foreach (var plugin in plugins)
        {
            var id = plugin.Id;
            var state = _plugins.ErrorOf(id) is { } error ? "Couldn't be started: " + error : null;
            var by = plugin.Authors.Count > 0 ? " · by " + string.Join(", ", plugin.Authors) : "";
            // this build is installed and an older one is still running: the row says so until it is reloaded
            var waits = _plugins.Get(id) is { } running ? WaitingWords(running) : null;
            var off = _manager.PluginOff(id);
            if (waits is not null) state ??= waits + (off ? " It stops when its pages are closed, or at the next start." : " Reload it to use the new one.");
            var remove = Ui.Btn("Remove", "trash", click: async () =>
                {
                    if (!await Confirm("Remove the plugin?", $"{plugin.Name} is taken out of the manager. What it made (its saves, its settings) stays where it is.", "Remove")) return;
                    try
                    {
                        _manager.RemovePlugin(id);
                        ReloadPlugin(id, say: false);      // it is gone at once, pages and all
                        Say($"{plugin.Name} was removed.");
                    }
                    catch (GdimmException e)
                    {
                        Say(e.Message);
                    }
                    Render();
                });
            Control controls = waits is null ? Ui.Row(12, PluginSwitch(plugin), remove)
                : off ? Ui.Row(12, PluginSwitch(plugin), Ui.Btn("Close its pages", "x", "accent", () => ReloadPlugin(id)), remove)
                : Ui.Row(12, PluginSwitch(plugin), Ui.Pill("Needs a reload", "warn", "warn", waits), Ui.Btn("Reload", "refresh", "accent", () => ReloadPlugin(id)), remove);
            var row = Ui.SetRow($"{plugin.Name} {plugin.Version}", state ?? $"{(off ? _plugins.RanSinceStart(plugin.Id) ? "Switched off: it isn't called any more. To be sure that nothing of it still runs, start the manager again. " : "Switched off: it isn't loaded. " : "")}For {plugin.Game.Name}{by}. {plugin.Description}", controls,
                _adv ? $"{plugin.Id} · build {plugin.ContentId} · {plugin.Location}" : null);
            page.Children.Add(row);
        }
        foreach (var stray in _manager.StrayPlugins())
        {
            var plugin = stray.Plugin;
            page.Children.Add(Ui.SetRow($"{plugin.Name} {plugin.Version}", (stray.Changed
                    ? "Changed since you added it: not loaded. Its files are not the ones that you agreed to."
                    : "Not added by you: not loaded. Something else than this manager put it among your plugins.") + " Add it only if you know what it is.",
                Ui.Row(8,
                    Ui.Btn("Add", "add", click: async () => await AddFiles([stray.Folder])),
                    Ui.Btn("Remove", "trash", click: async () =>
                    {
                        if (!await Confirm("Delete this folder?", $"{stray.Folder} is deleted, with all that is in it.", "Delete")) return;
                        try { _manager.RemoveStray(stray.Folder); }
                        catch (GdimmException e) { Say(e.Message); }
                        Render();
                    })), stray.Folder));
        }
        if (plugins.Count == 0) page.Children.Add(Ui.Card(Ui.Text("No plugins. A plugin is a .gdiplugin file; add it like a mod.", "t2"), padding: new Thickness(14, 10)));

        page.Children.Add(Ui.Text("Folders", "h2"));
        page.Children.Add(Ui.SetRow("Your mods", "The mod files you have added are kept here. The games themselves are changed only by Apply.",
            Ui.Btn("Open", "folder", click: () => OpenFolder(_manager.ModsDir)), _manager.ModsDir));
        page.Children.Add(Ui.SetRow("Downloads", "Newer versions are saved here until you install them.",
            Ui.Btn("Open", "folder", click: () => OpenFolder(_manager.DownloadsDir)), _manager.DownloadsDir));
        if (Directory.Exists(_manager.SetAsideDir))
            page.Children.Add(Ui.SetRow("Set aside", "What was in a game before the mods and couldn't go back, because the game or something else has written over the mod's file since." +
                $" It takes {(_manager.SetAsideSize is > 0 and var size ? Ui.Size(size) : "no room")} now. It is yours: delete what you don't need, GDIMM never does.",
                Ui.Btn("Open", "folder", click: () => OpenFolder(_manager.SetAsideDir)), _manager.SetAsideDir));

        page.Children.Add(Ui.Text("About", "h2"));
        var system = OperatingSystem.IsWindows() ? "Windows" : "Linux";
        page.Children.Add(Ui.SetRow("Green Dragon Inn Mod Manager " + ManagerInfo.Shown, $"Reads mod format {ManagerInfo.Format} and plugin format {ManagerInfo.PluginFormat} · {system} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}",
            Ui.Row(8,
                Ui.Btn("Look for a newer version", "refresh", click: async () => await LookForManager(byHand: true)),
                Ui.Btn("Open the manager's folder", "folder", click: () => OpenFolder(_manager.Home)))));
        return page;
    }
}
