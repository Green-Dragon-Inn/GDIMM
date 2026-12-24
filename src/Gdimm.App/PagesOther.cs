using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

public partial class MainWindow
{
    Control Crumb(string where) => Ui.Row(8,
        Ui.Btn("Mods", "back", "ghost", () => Go("mods")),
        Ui.Text(where, "cap").With(t => t.VerticalAlignment = VerticalAlignment.Center)).Margin(-8, -6, 0, 8);

    // ---- Documents: what a mod brings for the player to read

    Control PageReader()
    {
        var page = new StackPanel();
        var mod = _mods.FirstOrDefault(m => m.Id == _docMod && m.Manifest.Docs.Count > 0) ?? _mods.FirstOrDefault(m => m.Manifest.Docs.Count > 0);
        if (mod is null || _game is null)
        {
            page.Children.Add(Ui.Text("Documents", "h1"));
            page.Children.Add(Ui.Text("No mod for this game has documents.", "t2").Margin(0, 2, 0, 0));
            page.Children.Add(Ui.Bar([Ui.Btn("Back to Mods", "back", click: () => Go("mods"))]));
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
        page.Children.Add(Crumb($"{_game.Game.Name} › {mod.Manifest.Name}"));
        page.Children.Add(Ui.Text(doc.Title, "h1"));
        page.Children.Add(Ui.Text($"Comes with {mod.Manifest.Name} · {lineCount} lines · {Ui.Size(mod.Package.Files[doc.File].Size)}", "t2").Margin(0, 2, 0, 0));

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

    // ---- Mod settings: one mod's options as a page

    Control PageModSettings()
    {
        var page = new StackPanel();
        var withSettings = _mods.Where(m => m.Manifest.Settings.Count > 0).ToList();
        var mod = withSettings.FirstOrDefault(m => m.Id == _cfgMod) ?? withSettings.FirstOrDefault();
        if (mod is null || _game is null)
        {
            page.Children.Add(Ui.Text("Mod settings", "h1"));
            page.Children.Add(Ui.Text("No mod for this game has settings to change.", "t2").Margin(0, 2, 0, 0));
            page.Children.Add(Ui.Bar([Ui.Btn("Back to Mods", "back", click: () => Go("mods"))]));
            return page;
        }
        _cfgMod = mod.Id;
        var m = mod.Manifest;
        var key = _game.Game.Key;
        var enabled = EnabledMod.Of(mod.Package, _manager.SettingsOf(key, m.Id));
        var values = enabled.Settings;
        var changed = enabled.NonDefaultSettings().Count;

        page.Children.Add(Crumb($"{_game.Game.Name} › {m.Name}"));
        page.Children.Add(Ui.Text("Mod settings", "h1"));
        page.Children.Add(Ui.Text($"Options for {m.Name}. They are saved straight away and go into the game with the next Apply." +
                                  (m.Multiplayer == Multiplayer.Everyone ? " Everyone who plays together needs the same values." : ""), "t2").Margin(0, 2, 0, 0));

        var reset = Ui.Btn("Reset to defaults", "refresh", click: () =>
        {
            foreach (var def in m.Settings) _manager.SetSetting(key, m.Id, def.Id, null);
            LoadGame();
            Render();
            Say($"{m.Name}: every setting is back at its default.");
        });
        reset.IsEnabled = changed > 0;
        page.Children.Add(Ui.Bar(
            [Ui.Combo([.. withSettings.Select(x => x.Manifest.Name)], withSettings.IndexOf(mod), i =>
            {
                _cfgMod = withSettings[i].Id;
                MainScroll.Offset = default;
                Render();
            }, 220)],
            [
                Ui.Seg(["Options", "File"], _cfgFile ? 1 : 0, i =>
                {
                    _cfgFile = i == 1;
                    Render();
                }),
                reset,
            ]));
        if (Pending && mod.Enabled)
            page.Children.Add(Ui.Info("warn", "info", Ui.Rich(true, "Not in the game yet. ", "Apply puts your settings in."), Ui.Btn("Apply now", classes: "accent", click: async () => await Apply(allOff: false))));
        if (_notice is { Bad: true } notice) page.Children.Add(Ui.Info("crit", "warn", Ui.Text(notice.Text)));

        // where each setting ends up, from the mod's ini steps
        var written = m.Install.OfType<IniOp>().SelectMany(op => op.Set.Select(s => (op.File, s.Section, s.Key, s.Value))).ToList();
        string Rendered(string template) => System.Text.RegularExpressions.Regex.Replace(template, @"\{setting\.([A-Za-z0-9_]+)\}", x =>
            m.Settings.FirstOrDefault(d => d.Id == x.Groups[1].Value) is { } d ? d.Render(values[d.Id]) : x.Value);

        if (_cfgFile)
        {
            var text = new System.Text.StringBuilder();
            foreach (var file in written.GroupBy(w => w.File.ToString()))
            {
                text.Append("; ").Append(file.Key).Append('\n');
                foreach (var part in file.GroupBy(w => w.Section))
                {
                    if (part.Key.Length > 0) text.Append('[').Append(part.Key).Append("]\n");
                    foreach (var line in part) text.Append(line.Key).Append('=').Append(Rendered(line.Value)).Append('\n');
                }
                text.Append('\n');
            }
            if (written.Count == 0) text.Append("; This mod's settings don't go into a file: they decide which of its files are put in.\n");
            page.Children.Add(Ui.Text("What Apply writes. The rest of each file stays as the mod or the game has it.", "cap").Margin(2, 0, 0, 8));
            page.Children.Add(Ui.Card(new SelectableTextBlock { Text = text.ToString().TrimEnd() }.With(t => t.Classes.Add("mono")), round: true, padding: new Thickness(20, 14)));
            return page;
        }

        var keys = m.Settings.Where(d => d.Type == SettingType.Key).ToList();
        string? section = null;
        var anySections = m.Settings.Any(d => d.Section.Length > 0);
        foreach (var def in m.Settings)
        {
            var title = def.Section.Length > 0 ? def.Section : "General";
            if (anySections && title != section) page.Children.Add(Ui.Text(title, "h2"));
            section = title;
            var value = values[def.Id];
            var caption = string.Join(" ", new[] { def.Note, value != def.Default ? $"Changed. Default: {def.Shown(def.Default)}" : null }.Where(x => !string.IsNullOrEmpty(x)));
            var mono = _adv ? string.Join("   ", written.Where(w => w.Value.Contains("{setting." + def.Id + "}")).Select(w => $"{w.File.Rel.Split('/')[^1]} [{w.Section}] {w.Key}={Rendered(w.Value)}")) : null;
            Control control = Editor(key, m.Id, def, value);
            if (def.Type == SettingType.Key && keys.FirstOrDefault(o => o.Id != def.Id && values[o.Id] == value) is { } same)
                control = Ui.Row(8, Ui.Pill($"Same key as “{same.Label}”", "warn", "warn"), control);
            page.Children.Add(Ui.SetRow(def.Label, caption, control, mono));
        }
        return page;
    }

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
                _notice = (e.Message, true);
            }
            LoadGame();
            // draw the page again once the click or key press that caused this is over
            Avalonia.Threading.Dispatcher.UIThread.Post(Render);
        }
        switch (def.Type)
        {
            case SettingType.Boolean:
                return Ui.Switch(value == "true", on => Save(on ? "true" : "false"));
            case SettingType.Choice:
                return Ui.Combo([.. def.Choices.Select(c => c.Label)], def.Choices.ToList().FindIndex(c => c.Value == value), i => Save(def.Choices[i].Value), 200);
            case SettingType.Integer:
                var number = new NumericUpDown { Value = decimal.Parse(value), Minimum = def.Min ?? long.MinValue, Maximum = def.Max ?? long.MaxValue, Increment = 1, FormatString = "0", Width = 150 };
                number.ValueChanged += (_, _) =>
                {
                    if (number.Value is { } v && ((long)v).ToString() != value) Save(((long)v).ToString());
                };
                return number;
            case SettingType.Key:
                return new KeyPicker(int.Parse(value), code => Save(code.ToString()));
            default:
                var box = new TextBox { Text = value, Width = 240 };
                box.Classes.Add("mono");
                void Commit()
                {
                    if ((box.Text ?? "") != value) Save(box.Text ?? "");
                }
                box.LostFocus += (_, _) => Commit();
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Avalonia.Input.Key.Enter) Commit();
                };
                return box;
        }
    }

    // ---- Downloads: newer versions, from where their makers publish them

    Control PageDownloads()
    {
        var page = new StackPanel();
        page.Children.Add(Ui.Text("Downloads", "h1"));
        page.Children.Add(Ui.Text("Newer versions of your mods and plugins, from where their makers publish them. Installing puts the new version in your list; Apply puts it in the game.", "t2").Margin(0, 2, 0, 0));
        page.Children.Add(Ui.Bar(
        [
            Ui.Btn("Check for updates", "refresh", click: async () => await CheckUpdates()),
            Ui.Btn("Add from file", "add", click: async () => await PickFiles()),
            Ui.Btn("Open downloads folder", "folder", click: () => OpenFolder(_manager.DownloadsDir)),
        ]));
        if (_notice is { } notice && _page == "downloads")
            page.Children.Add(Ui.Info(notice.Bad ? "crit" : "ok", notice.Bad ? "warn" : "check", Ui.Text(notice.Text)));

        var feeds = _manager.Library().Count(p => p.Manifest.Updates is not null) + _manager.Plugins().Count(p => p.Updates is not null);
        var all = _manager.Library().Count + _manager.Plugins().Count;

        Control Section(string title, IEnumerable<DownloadItem> items, string empty)
        {
            var list = new StackPanel();
            foreach (var d in items)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(16, 12) };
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
            if (list.Children.Count == 0) list.Children.Add(Ui.Text(empty, "t2").With(t => t.TextAlignment = TextAlignment.Center).Margin(28, 28, 28, 28));
            return Ui.Column(0, Ui.Text(title, "h2"), Ui.Card(list, round: true));
        }

        var nothingNew = feeds == 0
            ? all == 0 ? "You have no mods yet." : "None of your mods says where its updates are published, so there is nothing to look for. New versions come as files, as before."
            : $"Nothing newer than what you have. ({feeds} of your {all} mods and plugins say where their updates are.)";
        page.Children.Add(Section("Newer versions", _downloads.Where(d => d.State is "available" or "failed"), nothingNew));
        if (_downloads.Any(d => d.State == "running")) page.Children.Add(Section("In progress", _downloads.Where(d => d.State == "running"), ""));
        page.Children.Add(Section("Ready to install", _downloads.Where(d => d.State == "ready"), "Nothing waiting. Installed mods are on the Mods page."));
        return page;
    }

    // ---- Settings: the manager's own

    Control PageOptions()
    {
        var page = new StackPanel();
        page.Children.Add(Ui.Text("Settings", "h1"));

        page.Children.Add(Ui.Text("General", "h2"));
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
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var tint in Tints.All)
        {
            var id = tint.Id;
            var dot = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Tints.Shown(tint)),
                BorderThickness = new Thickness(tint == current ? 2 : 0), Margin = new Thickness(tint == current ? 0 : 2),
            };
            dot.Classes.Add("dot");
            var pick = new Button { Content = dot, Width = 34, Height = 34, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(17) };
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
        page.Children.Add(Ui.SetRow("Advanced details", "Show file paths, build IDs, sizes and what Apply will change, across the app. Leave off for a simpler view.", Ui.Switch(_adv, SetAdvanced)));
        page.Children.Add(Ui.SetRow("Check for updates on start", "Looks for newer versions of your mods each time the manager opens. Only mods that name an address for their updates are asked about.",
            Ui.Switch(_manager.Option("check_updates", "true") == "true", on => _manager.SetOption("check_updates", on ? "true" : "false"))));

        page.Children.Add(Ui.Text("Plugins", "h2"));
        page.Children.Add(Ui.Text("A plugin adds pages of tools to one game: what a mod can't do, because a mod is only a list of file changes. A plugin is a program and can do anything you can, so add only those whose maker you know.", "cap").Margin(2, 0, 0, 8));
        var plugins = _manager.Plugins();
        foreach (var plugin in plugins)
        {
            var id = plugin.Id;
            var state = _plugins.ErrorOf(id) is { } error ? "Couldn't be started: " + error : null;
            var by = plugin.Authors.Count > 0 ? " · by " + string.Join(", ", plugin.Authors) : "";
            var row = Ui.SetRow($"{plugin.Name} {plugin.Version}", state ?? $"For {plugin.Game.Name}{by}. {plugin.Description}",
                Ui.Btn("Remove", "trash", click: async () =>
                {
                    if (!await Confirm("Remove the plugin?", $"{plugin.Name} is taken out of the manager. What it made (its saves, its settings) stays where it is.", "Remove")) return;
                    try
                    {
                        _manager.RemovePlugin(id);
                        Say($"{plugin.Name} was removed. Its pages are gone after the manager is started again.");
                    }
                    catch (GdimmException e)
                    {
                        Say(e.Message);
                    }
                    Render();
                }),
                _adv ? $"{plugin.Id} · build {plugin.ContentId} · {plugin.Location}" : null);
            page.Children.Add(row);
        }
        if (plugins.Count == 0) page.Children.Add(Ui.Card(Ui.Text("No plugins. A plugin is a .gdiplugin file; add it like a mod.", "t2"), padding: new Thickness(16, 14)));

        page.Children.Add(Ui.Text("Folders", "h2"));
        page.Children.Add(Ui.SetRow("Your mods", "The mod files you have added are kept here. The games themselves are changed only by Apply.",
            Ui.Btn("Open", "folder", click: () => OpenFolder(_manager.ModsDir)), _manager.ModsDir));
        page.Children.Add(Ui.SetRow("Downloads", "Newer versions are saved here until you install them.",
            Ui.Btn("Open", "folder", click: () => OpenFolder(_manager.DownloadsDir)), _manager.DownloadsDir));

        page.Children.Add(Ui.Text("About", "h2"));
        var system = OperatingSystem.IsWindows() ? "Windows" : "Linux";
        page.Children.Add(Ui.SetRow("Green Dragon Inn Mod Manager " + ManagerInfo.Version, $"Reads mod format {ManagerInfo.Format} and plugin format {ManagerInfo.PluginFormat} · {system} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}",
            Ui.Btn("Open the manager's folder", "folder", click: () => OpenFolder(_manager.Home))));
        return page;
    }
}
