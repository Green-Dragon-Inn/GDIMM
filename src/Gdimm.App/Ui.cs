using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>
/// The building blocks every page is made of. They only set classes; what a class looks like is in App.axaml,
/// so a page built here follows the light and dark themes by itself.
/// </summary>
public static class Ui
{
    static string Circle(double cx, double cy, double r) => FormattableString.Invariant($"M{cx - r} {cy}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0");

    /// <summary>Line icons on a 16×16 grid, drawn in the colour of the text around them.</summary>
    static readonly Dictionary<string, string> Icons = new()
    {
        ["grid"] = "M2.5 2.5H7V7H2.5zM9 2.5h4.5V7H9zM2.5 9H7v4.5H2.5zM9 9h4.5v4.5H9z",
        ["box"] = "M8 1.8l5.5 3v6.4l-5.5 3-5.5-3V4.8zM2.5 4.8L8 7.8l5.5-3M8 7.8v6.4",
        ["down"] = "M8 2v8.5M4.5 7.5L8 11l3.5-3.5M3 13.5h10",
        ["gear"] = Circle(8, 8, 2) + Circle(8, 8, 4.4) + "M8 1.5v2.1M8 12.4v2.1M1.5 8h2.1M12.4 8h2.1M3.4 3.4l1.5 1.5M11.1 11.1l1.5 1.5M3.4 12.6l1.5-1.5M11.1 4.9l1.5-1.5",
        ["search"] = Circle(7, 7, 4.2) + "M10.2 10.2L14 14",
        ["add"] = "M8 3v10M3 8h10",
        ["play"] = "M5 3.2l7.5 4.8L5 12.8z",
        ["refresh"] = "M13 8a5 5 0 1 1-1.5-3.5M13 2.5V5h-2.5",
        ["folder"] = "M2 4h4l1.5 1.5H14V12.5H2z",
        ["warn"] = "M8 2.2l6.3 11H1.7zM8 6.5v3.2M8 11.6v.1",
        ["check"] = "M3 8.5l3.2 3.2L13 4.8",
        ["info"] = Circle(8, 8, 6) + "M8 7.2v4M8 4.9v.1",
        ["x"] = "M4 4l8 8M12 4l-8 8",
        ["back"] = "M10 3L5 8l5 5",
        ["doc"] = "M4 1.8h5.5L12 4.3v9.9H4zM9.5 1.8v2.5H12M6 7.5h4M6 10h4",
        ["hash"] = "M6 2.5L4.5 13.5M11.5 2.5L10 13.5M2.5 6h11M2 10h11",
        ["trash"] = "M3 4.5h10M6 4.5V3h4v1.5M4.5 4.5l.6 8.5h5.8l.6-8.5",
        ["plug"] = "M6 2v3.5M10 2v3.5M4 5.5h8v2.5a4 4 0 0 1-8 0zM8 12v2.5",
        ["copy"] = "M5.8 5.8h7.7v7.7H5.8zM10.2 5.8V2.5H2.5v7.7h3.3",
        ["undo"] = "M5.5 3L2.5 6l3 3M2.5 6h7.2a3.5 3.5 0 0 1 0 7H6",
        ["image"] = "M2 3h12v10H2zM2 11.2l3.4-3.4 2.8 2.8L10.8 8l3.2 3.2" + Circle(5.4, 5.8, 0.8),
        ["more"] = Circle(3.4, 8, 0.6) + Circle(8, 8, 0.6) + Circle(12.6, 8, 0.6),
        ["off"] = "M8 2v5.5M4.6 4.4a5 5 0 1 0 6.8 0",
        ["next"] = "M6 3l5 5-5 5",
        ["raise"] = "M3 10.5l5-5 5 5",
        ["lower"] = "M3 5.5l5 5 5-5",
        ["person"] = Circle(8, 5.3, 2.3) + "M3.4 13.5a4.6 4.6 0 0 1 9.2 0",
        ["people"] = Circle(6, 5.6, 2.1) + "M2 13.2a4 4 0 0 1 8 0" + Circle(11.4, 6.2, 1.6) + "M11.6 9.4a3.2 3.2 0 0 1 2.9 3.4",
        ["list"] = "M5.5 4h8M5.5 8h8M5.5 12h8M2.5 4h.1M2.5 8h.1M2.5 12h.1",
    };

    /// <param name="fill">filled in, like the triangle of Play, and not only its outline</param>
    public static Control Icon(string name, double size = 16, string? colourClass = null, bool fill = false)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(Icons[name]), Width = 16, Height = 16, Stretch = Stretch.None,
            StrokeThickness = 1.25, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (colourClass is not null) path.Classes.Add(colourClass);
        else path.Bind(Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty));
        if (fill) path.Bind(Shape.FillProperty, path.GetObservable(Shape.StrokeProperty));
        if (size == 16) return path;
        return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
    }

    public static TextBlock Text(string text, string? classes = null, bool wrap = true)
    {
        var block = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (!wrap) block.TextTrimming = TextTrimming.CharacterEllipsis;
        foreach (var c in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(c);
        return block;
    }

    /// <summary>Text with parts in bold: every second piece, starting with the first when <paramref name="startBold"/>.</summary>
    public static TextBlock Rich(bool startBold, params string[] parts)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var bold = startBold;
        foreach (var part in parts)
        {
            block.Inlines!.Add(new Run(part) { FontWeight = bold ? SystemText.Bold : SystemText.Body });
            bold = !bold;
        }
        return block;
    }

    public static T With<T>(this T control, Action<T> set) where T : Control
    {
        set(control);
        return control;
    }

    public static T Margin<T>(this T control, double left, double top, double right, double bottom) where T : Control
    {
        control.Margin = new Thickness(left, top, right, bottom);
        return control;
    }

    /// <param name="classes">accent, ghost, sm (26 high), big (34 high), quiet: see App.axaml</param>
    public static Button Btn(string? text, string? icon = null, string? classes = null, Action? click = null, string? tip = null, bool fill = false)
    {
        var button = new Button();
        foreach (var c in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) button.Classes.Add(c);
        // an icon beside a word is a little smaller than one that stands alone
        var small = button.Classes.Contains("sm");
        if (icon is not null && text is not null) button.Content = Row(small ? 5 : 7, Icon(icon, small ? 13 : button.Classes.Contains("big") ? 15 : 14, fill: fill), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        else if (icon is not null) button.Content = Icon(icon, small ? 15 : 16, fill: fill);
        else button.Content = text;
        if (icon is not null && text is null) button.Classes.Add("icon");
        if (click is not null) button.Click += (_, _) => click();
        if (tip is not null) ToolTip.SetTip(button, tip);
        return button;
    }

    /// <param name="dot">a small yellow dot before the words: something waits for Apply</param>
    public static Border Pill(string text, string? tone = null, string? icon = null, string? tip = null, bool dot = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (dot) content.Children.Add(new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center }.With(e => e.Classes.Add("warndot")));
        if (icon is not null) content.Children.Add(Icon(icon, 12));
        content.Children.Add(new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var pill = new Border { Child = content };
        pill.Classes.Add("pill");
        if (tone is not null) pill.Classes.Add(tone);
        if (tip is not null) ToolTip.SetTip(pill, tip);
        return pill;
    }

    /// <summary>The name of a part of a pane, in small capitals.</summary>
    public static TextBlock Sec(string title) => Text(title.ToUpperInvariant(), "sec", wrap: false);

    /// <summary>A list of points, each with a small dot before it.</summary>
    public static StackPanel Bullets(IEnumerable<(string Text, bool Dim)> points, bool small = false)
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var (text, dim) in points)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("14,*") };
            row.Children.Add(new Ellipse { Width = 4, Height = 4, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(3, small ? 6 : 7, 0, 0) }.With(e => e.Classes.Add("bullet")));
            var words = Text(text, (small ? "small " : "") + (dim ? "t3" : "t2"));
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            list.Children.Add(row);
        }
        return list;
    }

    /// <summary>One line that never wraps, with a small icon before it: a fact about a game.</summary>
    public static Grid Fact(string icon, Control words)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(Icon(icon, 13, "dimc").Margin(0, 0, 7, 0));
        words.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        return row;
    }

    /// <summary>A bar across the page: an icon, a text, and what can be done about it.</summary>
    public static Border Info(string? tone, string icon, Control text, params Control[] actions)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var mark = Icon(icon, 16, tone is null ? null : tone + "c").Margin(0, 2, 12, 0);
        mark.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(mark);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var buttons = Row(8, actions).Margin(12, 0, 0, 0);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        var bar = new Border { Child = grid };
        bar.Classes.Add("info");
        if (tone is not null) bar.Classes.Add(tone);
        return bar;
    }

    public static Border Note(string? tone, params Control[] content)
    {
        var note = new Border { Child = Column(6, content) };
        note.Classes.Add("note");
        if (tone is not null) note.Classes.Add(tone);
        return note;
    }

    public static Border Card(Control child, bool round = false, Thickness? padding = null)
    {
        var card = new Border { Child = child };
        if (padding is { } p) card.Padding = p;
        card.Classes.Add("card");
        if (round) card.Classes.Add("r8");
        return card;
    }

    public static StackPanel Row(double spacing, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var c in controls) row.Children.Add(c);
        return row;
    }

    public static StackPanel Column(double spacing, params Control[] controls)
    {
        var column = new StackPanel { Spacing = spacing };
        foreach (var c in controls) column.Children.Add(c);
        return column;
    }

    /// <summary>A line of controls: some at the left (they wrap), some at the right.</summary>
    public static Control Bar(IEnumerable<Control> left, IEnumerable<Control>? right = null, double top = 16, double bottom = 12)
    {
        var dock = new DockPanel { Margin = new Thickness(0, top, 0, bottom) };
        if (right is not null)
        {
            var end = Row(8, [.. right]);
            end.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(end, Dock.Right);
            dock.Children.Add(end);
        }
        var start = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in left)
        {
            c.Margin = new Thickness(0, 0, 8, 4);
            c.VerticalAlignment = VerticalAlignment.Center;
            start.Children.Add(c);
        }
        dock.Children.Add(start);
        return dock;
    }

    /// <summary>A switch. It is a toggle button with a look of its own (SwitchTheme in App.axaml).</summary>
    public static ToggleButton Switch(bool on, Action<bool> changed, string? tip = null)
    {
        var toggle = new ToggleButton { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Theme = Application.Current!.FindResource("SwitchTheme") as ControlTheme };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        if (tip is not null)
        {
            ToolTip.SetTip(toggle, tip);
            // beside it: under it the tip lay on the next row's switch and took the click that was meant for that
            ToolTip.SetPlacement(toggle, PlacementMode.Right);
            ToolTip.SetHorizontalOffset(toggle, 8);
        }
        return toggle;
    }

    public static Control LabeledSwitch(string label, bool on, Action<bool> changed) =>
        Row(9, Text(label, "cap", wrap: false).With(t => t.VerticalAlignment = VerticalAlignment.Center), Switch(on, changed));

    /// <summary>Two or three choices side by side, one of them pressed.</summary>
    public static Control Seg(IReadOnlyList<string> labels, int selected, Action<int> chosen)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var button = Btn(labels[i], classes: i == selected ? "segb on" : "segb", click: () => chosen(index));
            row.Children.Add(button);
        }
        var box = new Border { Child = row, VerticalAlignment = VerticalAlignment.Center };
        box.Classes.Add("seg");
        return box;
    }

    /// <summary>Names and values in two columns.</summary>
    public static Grid Kv(bool mono, params (string Key, string Value)[] rows) =>
        Kv([.. rows.Select(r => (r.Key, (Control)new SelectableTextBlock { Text = r.Value, TextWrapping = TextWrapping.Wrap }.With(v => v.Classes.Add(mono ? "mono" : "plain")).With(v => { if (mono) v.Classes.Add("t2"); })))]);

    /// <summary>The same with anything as a value: a box to choose in, buttons.</summary>
    public static Grid Kv(params (string Key, Control Value)[] rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("92,*"), RowSpacing = 7, ColumnSpacing = 10 };
        foreach (var (key, value) in rows)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = Text(key, "small t3", wrap: false);
            k.VerticalAlignment = value is SelectableTextBlock or TextBlock ? VerticalAlignment.Top : VerticalAlignment.Center;
            value.HorizontalAlignment = value is ComboBox ? HorizontalAlignment.Left : value.HorizontalAlignment;
            Grid.SetRow(k, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(k);
            grid.Children.Add(value);
        }
        return grid;
    }

    /// <param name="small">26 high, for the bar above a list</param>
    public static TextBox Search(string placeholder, string value, Action<string> changed, double width = 220, bool small = false)
    {
        var box = new TextBox { Watermark = placeholder, Text = value, Width = width, InnerLeftContent = Icon("search", 14, "dimc").Margin(9, 0, -3, 0) };
        if (small) box.Classes.Add("sm");
        box.TextChanged += (_, _) => changed(box.Text ?? "");
        return box;
    }

    public static ComboBox Combo(IReadOnlyList<string> options, int selected, Action<int> chosen, double minWidth = 0)
    {
        var combo = new ComboBox { ItemsSource = options, SelectedIndex = selected, MinWidth = minWidth, VerticalAlignment = VerticalAlignment.Center };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0 && combo.SelectedIndex != selected) chosen(combo.SelectedIndex);
        };
        return combo;
    }

    /// <summary>A settings line: what it is and a caption at the left, its control at the right.</summary>
    public static Border SetRow(string title, string? caption, Control control, string? monoLine = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(title));
        if (!string.IsNullOrEmpty(caption)) text.Children.Add(Text(caption, "cap"));
        if (!string.IsNullOrEmpty(monoLine)) text.Children.Add(Text(monoLine, "cap mono"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        var row = Card(grid);
        row.Classes.Add("setrow");
        return row;
    }

    /// <summary>A heading that opens and closes what is under it.</summary>
    public static Control Details(string title, Control content, bool open)
    {
        var arrow = new TextBlock { Text = open ? "▾" : "▸", Width = 14 };
        var head = new Button { Content = Row(4, arrow, Text(title, "b")), Padding = new Thickness(4, 0), Margin = new Thickness(-4, 0, 0, 0) };
        head.Classes.Add("ghost");
        content.IsVisible = open;
        content.Margin = new Thickness(0, 6, 0, 0);
        head.Click += (_, _) =>
        {
            content.IsVisible = !content.IsVisible;
            arrow.Text = content.IsVisible ? "▾" : "▸";
        };
        return Column(0, head, content);
    }

    public static string Size(long bytes) => ByteSize.Of(bytes);

    /// <summary>"Overlord II" → OII, "The Battle for Middle-earth II" → BME: the letters on a game's tile.</summary>
    public static string Initials(string name)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "the", "of", "for", "and", "a", "an" };
        var letters = "";
        foreach (var word in name.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (skip.Contains(word)) continue;
            // a number stays whole (II, 2, 2077 → the first two characters)
            letters += word.All(c => c is 'I' or 'V' or 'X') || char.IsDigit(word[0]) ? word[..Math.Min(2, word.Length)] : char.ToUpperInvariant(word[0]).ToString();
        }
        return letters.Length > 4 ? letters[..4] : letters.Length == 0 ? "?" : letters;
    }

    /// <summary>A colour of the game's own, from its name: the same on every PC.</summary>
    public static IBrush Cover(string name, bool flat = false)
    {
        var hue = (double)(Hashing.Sha256Text(name)[..4].Aggregate(0, (n, c) => n * 16 + Convert.ToInt32(c.ToString(), 16)) % 360);
        if (flat) return new SolidColorBrush(HslColor.ToRgb(hue, 0.42, 0.42));
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(HslColor.ToRgb(hue, 0.40, 0.42), 0), new GradientStop(HslColor.ToRgb(hue, 0.45, 0.17), 1) },
        };
    }
}

/// <summary>
/// Chooses a keyboard key by pressing it. Mods keep a hotkey as a number (119) or a name (F8);
/// the player sees the key's name and presses the one they want.
/// </summary>
public sealed class KeyPicker : Button
{
    int _code;
    bool _listening;
    readonly Action<int> _chosen;

    protected override Type StyleKeyOverride => typeof(Button);

    public KeyPicker(int code, Action<int> chosen)
    {
        _code = code;
        _chosen = chosen;
        Classes.Add("key");
        ToolTip.SetTip(this, "Click, then press the new key. Shift, Ctrl and Alt are keys too. Esc keeps the old one.");
        Show();
        Click += (_, _) =>
        {
            _listening = !_listening;
            Show();
            if (_listening) Focus();
        };
        LostFocus += (_, _) =>
        {
            _listening = false;
            Show();
        };
        // before the button itself takes Space and Enter for a click
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    void Show()
    {
        Content = _listening ? "Press a key…" : KeyNames.Name(_code);
        Classes.Set("listening", _listening);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (!_listening) return;
        e.Handled = true;
        _listening = false;
        if (e.Key != Key.Escape && WindowsCode(e.Key) is { } code && code != _code)
        {
            _code = code;
            Show();
            _chosen(code);
            return;
        }
        Show();
    }

    /// <summary>The Windows key code of a key, which is what Windows games and their mods count in.</summary>
    static int? WindowsCode(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 65 + (key - Key.A),
        >= Key.D0 and <= Key.D9 => 48 + (key - Key.D0),
        >= Key.NumPad0 and <= Key.NumPad9 => 96 + (key - Key.NumPad0),
        >= Key.F1 and <= Key.F24 => 112 + (key - Key.F1),
        // Shift, Ctrl and Alt by themselves: mods use them for "hold this and click". Either side's gives the one code games ask for
        Key.LeftShift or Key.RightShift => 16, Key.LeftCtrl or Key.RightCtrl => 17, Key.LeftAlt or Key.RightAlt => 18,
        Key.Back => 8, Key.Tab => 9, Key.Enter => 13, Key.Pause => 19, Key.CapsLock => 20, Key.Space => 32,
        Key.PageUp => 33, Key.PageDown => 34, Key.End => 35, Key.Home => 36, Key.Left => 37, Key.Up => 38, Key.Right => 39, Key.Down => 40,
        Key.PrintScreen => 44, Key.Insert => 45, Key.Delete => 46,
        Key.Multiply => 106, Key.Add => 107, Key.Subtract => 109, Key.Decimal => 110, Key.Divide => 111,
        Key.NumLock => 144, Key.Scroll => 145,
        Key.OemSemicolon => 186, Key.OemPlus => 187, Key.OemComma => 188, Key.OemMinus => 189, Key.OemPeriod => 190, Key.OemQuestion => 191,
        Key.OemTilde => 192, Key.OemOpenBrackets => 219, Key.OemPipe => 220, Key.OemCloseBrackets => 221, Key.OemQuotes => 222,
        _ => null,
    };
}
