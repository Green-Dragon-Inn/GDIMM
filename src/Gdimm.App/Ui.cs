using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>Small building blocks the window and the modules share, so everything looks like one program.</summary>
public static class Ui
{
    public static TextBlock Text(string text, string? classes = null, double top = 0)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        foreach (var c in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(c);
        return block;
    }

    public static Border Card(Control content, Thickness? padding = null)
    {
        var card = new Border { Child = content, Padding = padding ?? new Thickness(18, 14) };
        card.Classes.Add("card");
        return card;
    }

    /// <summary>A card with a heading, for a page that is a column of sections.</summary>
    public static Border Section(string heading, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Text(heading.ToUpperInvariant(), "heading"));
        foreach (var c in content) panel.Children.Add(c);
        return Card(panel);
    }

    /// <summary>A row of rounded choices, one of which is selected.</summary>
    public static ListBox Pills(IReadOnlyList<string> labels, int selected, Action<int> chosen)
    {
        var list = new ListBox { ItemsSource = labels, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Left };
        list.Classes.Add("pills");
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0) chosen(list.SelectedIndex);
        };
        return list;
    }

    public static StackPanel Row(double spacing, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var c in controls) row.Children.Add(c);
        return row;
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
        MinWidth = 150;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        Show();
        Click += (_, _) =>
        {
            _listening = true;
            Content = "Press a key…  (Esc cancels)";
            Focus();
        };
        LostFocus += (_, _) =>
        {
            _listening = false;
            Show();
        };
        // before the button itself takes Space and Enter for a click
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    void Show() => Content = KeyNames.Name(_code);

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (!_listening) return;
        e.Handled = true;
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        _listening = false;
        if (e.Key != Key.Escape && WindowsCode(e.Key) is { } code && code != _code)
        {
            _code = code;
            _chosen(code);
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

/// <summary>
/// A page of the manager for one game, for what a mod package can't do: a package is a list of file changes, and some
/// tools need to read the game's saves, talk to the player, or start the game in a special way.
/// </summary>
public interface IGameModule
{
    GameRef Game { get; }
    /// <summary>The name of its tab next to "Mods".</summary>
    string Title { get; }
    /// <summary>say(text, isProblem) shows a line at the bottom of the window.</summary>
    Control CreatePage(GameContext game, Window owner, Action<string, bool> say);
}

public static class Modules
{
    public static readonly IReadOnlyList<IGameModule> All =
    [
#if ATS_MODULE
        new AtsConvoyModule(),
#endif
    ];
}
