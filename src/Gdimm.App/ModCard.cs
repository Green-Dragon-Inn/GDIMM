using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>
/// One mod in the list: a line with its tick, name, version and state, which opens to its three sections
/// (Information, Mod settings, What changes).
/// </summary>
public sealed class ModCard : Border
{
    readonly MainWindow _window;
    readonly CheckBox _check;
    readonly TextBlock _status;
    readonly TextBlock _chevron;
    readonly StackPanel _body;
    string? _problem;
    bool _quiet;

    public ModInfo Info { get; private set; }
    public bool Enabled => _check.IsChecked == true;

    // it is a Border to the styles ("Border.card"), whatever class it is in the code
    protected override Type StyleKeyOverride => typeof(Border);

    public ModCard(MainWindow window, ModInfo info)
    {
        _window = window;
        Info = info;
        Classes.Add("card");

        _check = new CheckBox { IsChecked = info.Enabled, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _check.IsCheckedChanged += (_, _) =>
        {
            ShowStatus();
            if (!_quiet) _window.Toggled(this, Enabled);
        };
        _status = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        _chevron = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 2, 0), FontSize = 12 };
        _chevron.Classes.Add("dim");

        var name = new TextBlock { Text = info.Manifest.Name, FontWeight = FontWeight.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { name, _status } };
        var version = Ui.Text(info.Manifest.Version.ToString(), "dim");
        version.VerticalAlignment = VerticalAlignment.Center;
        version.TextWrapping = TextWrapping.NoWrap;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        grid.Children.Add(_check);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        Grid.SetColumn(version, 2);
        grid.Children.Add(version);
        Grid.SetColumn(_chevron, 3);
        grid.Children.Add(_chevron);

        var head = new Border { Child = grid };
        head.Classes.Add("modhead");
        head.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(head).Properties.IsLeftButtonPressed) _window.Expand(this);
        };

        _body = new StackPanel { Margin = new Thickness(14, 2, 14, 14), Spacing = 10 };
        Child = new StackPanel { Children = { head, _body } };
        ShowStatus();
        ShowBody();
    }

    /// <summary>Ticks the box without it counting as the player's click.</summary>
    public void SetEnabledQuietly(bool on)
    {
        _quiet = true;
        _check.IsChecked = on;
        _quiet = false;
    }

    public void SetProblem(string? problem)
    {
        if (_problem == problem) return;
        _problem = problem;
        ShowStatus();
    }

    /// <summary>The same mod after its settings changed.</summary>
    public void Refresh(ModInfo fresh)
    {
        Info = fresh;
        ShowStatus();
    }

    void ShowStatus()
    {
        var status = (Info with { Enabled = Enabled }).Status;
        _status.Text = _problem ?? status;
        _status.Classes.Clear();
        _status.Classes.Add(_problem is not null ? "problem" : status == "on" ? "good" : status == "off" ? "dim" : "warn");
    }

    public void ShowBody()
    {
        var open = _window.IsExpanded(this);
        _chevron.Text = open ? "▲" : "▼";
        _body.IsVisible = open;
        _body.Children.Clear();
        if (!open) return;

        var sections = new List<(string Title, Func<Control> Build)> { ("Information", Information) };
        if (Info.Manifest.Settings.Count > 0) sections.Add(("Mod settings", Settings));
        sections.Add(("What changes", WhatChanges));
        // the section the player was on in the last mod, when this one has it
        var wanted = new[] { "Information", "Mod settings", "What changes" }[Math.Clamp(_window.Section, 0, 2)];
        var index = Math.Max(0, sections.FindIndex(s => s.Title == wanted));

        var content = new Border();
        content.Classes.Add("inset");
        content.Child = sections[index].Build();
        _body.Children.Add(Ui.Pills(sections.Select(s => s.Title).ToList(), index, chosen =>
        {
            _window.Section = Array.IndexOf(["Information", "Mod settings", "What changes"], sections[chosen].Title);
            content.Child = sections[chosen].Build();
        }));
        _body.Children.Add(content);
    }

    // ---- Information

    Control Information()
    {
        var m = Info.Manifest;
        var panel = new StackPanel { Spacing = 6 };
        if (m.Description.Length > 0) panel.Children.Add(Ui.Text(m.Description));
        foreach (var change in m.Changes) panel.Children.Add(Ui.Text("•  " + change));
        if (m.AfterInstall is not null) panel.Children.Add(Ui.Text(m.AfterInstall, "dim", top: 2));
        if (m.Version.Label is { } label && label.StartsWith("dev", StringComparison.Ordinal))
            panel.Children.Add(Ui.Text("This is a test build, not a release. Friends need this exact file to have the same fingerprint.", "warn", top: 2));

        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 8, 0, 0) };
        void Fact(string what, string value, string? valueClass = null)
        {
            var row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var key = Ui.Text(what, "dim small");
            key.Margin = new Thickness(0, 3, 18, 3);
            var text = Ui.Text(value, "small " + valueClass);
            text.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(key, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            facts.Children.Add(key);
            facts.Children.Add(text);
        }
        Fact("Version", $"{m.Version}   (build {Info.Package.ContentId})");
        if (m.Authors.Count > 0) Fact("By", string.Join(", ", m.Authors));
        Fact("Who needs it", m.Multiplayer switch
        {
            Multiplayer.Everyone => "Everyone who plays together: the same version and settings. It counts in the fingerprint.",
            Multiplayer.Host => "Only the host.",
            _ => "Only you. It changes your own game, and doesn't count in the fingerprint.",
        });
        foreach (var requirement in m.Requires)
        {
            var have = _window.Cards.FirstOrDefault(c => c.Info.Id == requirement.Id);
            Fact("Needs", (have?.Info.Manifest.Name ?? requirement.Id) + (requirement.Range is null ? "" : "  " + requirement.Range) + (have is null ? "   (not in your list)" : ""),
                have is null ? "problem" : null);
        }
        if (Info.Applied is { } applied && applied.ContentId != Info.Package.ContentId) Fact("In the game now", $"{applied.Version}   (build {applied.ContentId})", "warn");
        panel.Children.Add(facts);

        var remove = new Button { Content = "Remove from list", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        ToolTip.SetTip(remove, "Takes the mod's file out of your list. Switch it off and Apply first.");
        remove.Click += (_, _) => _window.RemoveMod(Info);
        panel.Children.Add(remove);
        return panel;
    }

    // ---- Mod settings

    Control Settings()
    {
        var m = Info.Manifest;
        var key = _window.Game!.Game.Key;
        var values = EnabledMod.Of(Info.Package, _window.Manager.SettingsOf(key, m.Id)).Settings;
        var panel = new StackPanel { Spacing = 14, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var def in m.Settings) panel.Children.Add(Editor(key, def, values[def.Id]));
        if (m.Multiplayer == Multiplayer.Everyone) panel.Children.Add(Ui.Text("Everyone who plays together needs the same values. They take effect with Apply.", "dim small"));
        else panel.Children.Add(Ui.Text("They take effect with Apply.", "dim small"));
        return panel;
    }

    Control Editor(string gameKey, SettingDef def, string value)
    {
        var modId = Info.Id;
        var panel = new StackPanel { Spacing = 4 };
        void Save(string? newValue)
        {
            string? problem = null;
            try
            {
                _window.Manager.SetSetting(gameKey, modId, def.Id, newValue);
            }
            catch (GdimmException e)
            {
                problem = e.Message;
            }
            _window.SettingChanged(modId, problem);
        }
        switch (def.Type)
        {
            case SettingType.Boolean:
                var check = new CheckBox { Content = def.Label, IsChecked = value == "true" };
                check.IsCheckedChanged += (_, _) => Save(check.IsChecked == true ? "true" : "false");
                panel.Children.Add(check);
                break;
            case SettingType.Choice:
                panel.Children.Add(Ui.Text(def.Label));
                var combo = new ComboBox { ItemsSource = def.Choices.Select(c => c.Label).ToList(), SelectedIndex = def.Choices.ToList().FindIndex(c => c.Value == value), MinWidth = 300 };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex >= 0) Save(def.Choices[combo.SelectedIndex].Value);
                };
                panel.Children.Add(combo);
                break;
            case SettingType.Integer:
                panel.Children.Add(Ui.Text(def.Label));
                var number = new NumericUpDown
                {
                    Value = decimal.Parse(value), Minimum = def.Min ?? long.MinValue, Maximum = def.Max ?? long.MaxValue, Increment = 1, FormatString = "0",
                    Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
                };
                number.ValueChanged += (_, _) =>
                {
                    if (number.Value is { } v) Save(((long)v).ToString());
                };
                panel.Children.Add(number);
                break;
            case SettingType.Key:
                var picker = new KeyPicker(int.Parse(value), code => Save(code.ToString())) { HorizontalAlignment = HorizontalAlignment.Left };
                ToolTip.SetTip(picker, "Click, then press the key you want");
                var reset = new Button { Content = "Default: " + def.Shown(def.Default) };
                reset.Classes.Add("quiet");
                reset.Click += (_, _) =>
                {
                    Save(null);
                    ShowBody();
                };
                panel.Children.Add(Ui.Text(def.Label));
                panel.Children.Add(Ui.Row(8, picker, reset));
                break;
            default:
                panel.Children.Add(Ui.Text(def.Label));
                var box = new TextBox { Text = value, MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
                box.LostFocus += (_, _) =>
                {
                    if ((box.Text ?? "") != value) Save(value = box.Text ?? "");
                };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter && (box.Text ?? "") != value) Save(value = box.Text ?? "");
                };
                panel.Children.Add(box);
                break;
        }
        if (def.Note is not null) panel.Children.Add(Ui.Text(def.Note, "dim small"));
        return panel;
    }

    // ---- What changes

    Control WhatChanges()
    {
        var panel = new StackPanel { Spacing = 5 };
        var platform = _window.Game?.Context?.Platform;
        foreach (var op in Info.Manifest.Install)
        {
            // steps for another system are shown, greyed, so one list describes the mod on every PC
            var elsewhere = op.When?.Platforms is { Count: > 0 } only && platform is not null && !only.Contains(platform);
            var where = op.When?.Platforms is { Count: > 0 } platforms
                ? "   (" + string.Join(" and ", platforms.Select(p => p switch { "windows" => "on Windows", "proton" => "for the Windows game on Linux", _ => "for the Linux version" })) + ")"
                : "";
            var when = op.When?.Settings is { Count: > 0 } settings
                ? "   (when " + string.Join(", ", settings.Select(s => $"{Info.Manifest.Settings.FirstOrDefault(d => d.Id == s.Key)?.Label ?? s.Key} is {s.Value}")) + ")"
                : "";
            var text = op switch
            {
                CopyOp c when Info.Package.Expand(c.From).Count() == 1 => $"Adds or replaces {Target(c.To, Info.Package.Expand(c.From).First().Relative)}" + (c.Mode == CopyMode.Config ? "   (yours to edit; your changes are kept)" : ""),
                CopyOp c => $"Adds or replaces {Info.Package.Expand(c.From).Count()} files in {c.To}" + (c.Mode == CopyMode.Config ? "   (yours to edit; your changes are kept)" : ""),
                RemoveOp r => $"Removes {r.File}",
                PatchOp p => $"Patches {p.File} in {p.Bytes.Count + p.Find.Count} place{(p.Bytes.Count + p.Find.Count == 1 ? "" : "s")}",
                DeltaOp d => $"Rewrites {d.File}",
                IniOp i => $"Writes your settings into {i.File}",
                DllOverrideOp d => $"On Linux, tells Wine to use the game folder's {string.Join(", ", d.Dlls.Keys.Select(k => k + ".dll"))}",
                _ => "",
            };
            panel.Children.Add(Ui.Text("•  " + text + where + when, elsewhere ? "dim" : null));
        }
        panel.Children.Add(Ui.Text("The game's own files that get replaced are kept, and “All off” puts every one of them back.", "dim small", top: 6));
        return panel;

        static string Target(TargetPath to, string relative) => relative.Length == 0 ? to.ToString() : to.Combine(relative).ToString();
    }
}
