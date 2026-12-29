using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Gdimm.App;

/// <summary>
/// How text is drawn. The toolkit draws its own text, so left alone it looks like no other program on the PC.
/// On Linux this reads what the desktop is set to (how strongly letters are fitted to the pixel grid, and whether
/// the screen's red, green and blue stripes are used for sharper edges) and the fonts it uses, and does the same.
/// </summary>
public static class SystemText
{
    public sealed record Settings(TextRenderingMode Rendering, TextHintingMode Hinting, string? UiFont, string? MonoFont, string Source);

    static Settings? _system;

    static string? Run(string program, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            return process.WaitForExit(3000) && process.ExitCode == 0 ? output : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>What the desktop is set to. On Windows the toolkit's own choice is right, so nothing is read.</summary>
    public static Settings Desktop()
    {
        if (_system is not null) return _system;
        if (!OperatingSystem.IsLinux()) return _system = new Settings(TextRenderingMode.Unspecified, TextHintingMode.Unspecified, null, null, "the toolkit's own");

        // the X settings every desktop publishes (Xft.*), else fontconfig's answer for the default font
        string? antialias = null, hinting = null, hintStyle = null, rgba = null;
        var source = "defaults";
        if (Run("xrdb", "-query") is { } xrdb && xrdb.Contains("Xft.", StringComparison.Ordinal))
        {
            string? Get(string key) => Regex.Match(xrdb, @"^Xft\." + key + @":\s*(\S+)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
            (antialias, hinting, hintStyle, rgba, source) = (Get("antialias"), Get("hinting"), Get("hintstyle"), Get("rgba"), "the desktop's Xft settings");
        }
        else if (Run("fc-match", "-v sans-serif") is { } fc)
        {
            string? Get(string key) => Regex.Match(fc, @"^\s*" + key + @":\s*(\S+?)\(", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
            antialias = Get("antialias") is "false" ? "0" : "1";
            hinting = Get("hinting") is "false" ? "0" : "1";
            hintStyle = Get("hintstyle") switch { "0" => "hintnone", "1" => "hintslight", "2" => "hintmedium", "3" => "hintfull", _ => null };
            rgba = Get("rgba") switch { "1" => "rgb", "2" => "bgr", "3" => "vrgb", "4" => "vbgr", "5" => "none", _ => null };
            source = "fontconfig";
        }
        var hint = hinting == "0" ? TextHintingMode.None : hintStyle switch
        {
            "hintnone" => TextHintingMode.None,
            "hintmedium" or "hintfull" => TextHintingMode.Strong,
            _ => TextHintingMode.Light,
        };
        var rendering = antialias == "0" ? TextRenderingMode.Alias : rgba is "rgb" or "bgr" or "vrgb" or "vbgr" ? TextRenderingMode.SubpixelAntialias : TextRenderingMode.Antialias;

        // the fonts: the desktop's own setting where it has one (KDE), else what fontconfig gives for "sans" and "monospace"
        string? ui = null, mono = null;
        var kde = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "kdeglobals");
        if (File.Exists(kde))
        {
            try
            {
                var text = File.ReadAllText(kde);
                var general = Regex.Match(text, @"^\[General\]\s*$(.*?)(?=^\[|\z)", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value;
                string? Font(string key) => Regex.Match(general, @"^" + key + @"=([^,\r\n]+)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
                (ui, mono) = (Font("font"), Font("fixed"));
            }
            catch (IOException) { }
        }
        ui ??= Run("fc-match", "-f %{family[0]} sans-serif")?.Trim();
        mono ??= Run("fc-match", "-f %{family[0]} monospace")?.Trim();
        return _system = new Settings(rendering, hint, string.IsNullOrEmpty(ui) ? null : ui, string.IsNullOrEmpty(mono) ? null : mono, source);
    }

    /// <summary>The player's choice: like the system, or sharper, or softer than it.</summary>
    public static (TextRenderingMode Rendering, TextHintingMode Hinting) Chosen(string option) => option switch
    {
        "sharp" => (TextRenderingMode.SubpixelAntialias, TextHintingMode.Strong),
        "soft" => (TextRenderingMode.Antialias, TextHintingMode.None),
        _ => (Desktop().Rendering, Desktop().Hinting),
    };

    /// <summary>The weights for ordinary and for emphasised text, as they are right now.</summary>
    public static FontWeight Body { get; private set; } = FontWeight.Normal;
    public static FontWeight Bold { get; private set; } = FontWeight.SemiBold;

    /// <summary>
    /// The toolkit's renderer doesn't blend letters the way the rest of a Linux desktop does. Measured against Qt with the
    /// same font, size and colour, it draws light text on a dark background about 30% heavier (and dark text on a light
    /// one about 25% lighter), whatever the hinting and smoothing; it has no setting for that. What can be chosen is the
    /// face: in the dark theme its Light face comes out at 94% of Qt's Regular. So there, text is set one weight lighter,
    /// to look the weight it is meant to have. A font without a Light face simply stays as it is.
    /// </summary>
    public static bool Lighter(string weightOption) => weightOption switch
    {
        "light" => true,
        "normal" => false,
        _ => OperatingSystem.IsLinux() && Application.Current!.ActualThemeVariant == ThemeVariant.Dark,
    };

    public static void ApplyWeights(string weightOption)
    {
        var lighter = Lighter(weightOption);
        Body = lighter ? FontWeight.Light : FontWeight.Normal;
        Bold = lighter ? FontWeight.Medium : FontWeight.SemiBold;
        Application.Current!.Resources["BodyWeight"] = Body;
        Application.Current.Resources["BoldWeight"] = Bold;
    }

    public static void ApplyTo(Window window, string option)
    {
        var (rendering, hinting) = Chosen(option);
        TextOptions.SetTextRenderingMode(window, rendering);
        TextOptions.SetTextHintingMode(window, hinting);
        // a line of text sits on whole pixels, so its horizontal strokes are one crisp row and not two grey ones
        TextOptions.SetBaselinePixelAlignment(window, BaselinePixelAlignment.Aligned);
        var system = Desktop();
        if (OperatingSystem.IsWindows()) window.FontFamily = new FontFamily("Segoe UI Variable Text,Segoe UI");
        else if (system.UiFont is { } ui) window.FontFamily = new FontFamily(ui);
        if (system.MonoFont is { } mono) Application.Current!.Resources["Mono"] = new FontFamily(mono + ",DejaVu Sans Mono,monospace");
    }
}

/// <summary>
/// The colour of the manager: its accent, and a faint tint of the same colour in its surfaces. "Grey" is the plain
/// look: untinted grey surfaces with a blue accent. Each is defined for the light and the dark theme.
/// </summary>
public static class Tints
{
    public sealed record Tint(string Id, string Name, string Light, string Dark, bool TintSurfaces);

    public static readonly IReadOnlyList<Tint> All =
    [
        new("blue", "Grey", "#005FB8", "#60CDFF", false),      // grey surfaces with a blue accent; the id is from when it was called Blue
        new("slate", "Slate", "#3A62B8", "#8EB4FF", true),
        new("green", "Green", "#1A7F45", "#63D08D", true),
        new("teal", "Teal", "#00727C", "#4FD3DA", true),
        new("purple", "Purple", "#6B4FBB", "#B9A5FF", true),
        new("rose", "Rose", "#B4265E", "#FF94BB", true),
        new("amber", "Amber", "#8F5600", "#FFC95C", true),
    ];

    /// <summary>What the manager has until the player picks another.</summary>
    public const string Default = "purple";

    public static Tint Get(string id) => All.FirstOrDefault(t => t.Id == id) ?? All.First(t => t.Id == Default);

    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static void Apply(string id)
    {
        var tint = Get(id);
        SetPalette(tint);
        if (Application.Current!.Resources is not ResourceDictionary resources) return;
        foreach (var (variant, dark) in new[] { (ThemeVariant.Light, false), (ThemeVariant.Dark, true) })
        {
            if (!resources.ThemeDictionaries.TryGetValue(variant, out var provider) || provider is not ResourceDictionary theme) continue;
            var accent = Color.Parse(dark ? tint.Dark : tint.Light);
            var onAccent = dark ? Colors.Black : Colors.White;
            // pointed at and pressed: a step towards the page, as the plain theme does it
            var hover = Mix(accent, dark ? Colors.Black : Colors.White, dark ? 0.07 : 0.10);
            var press = Mix(accent, dark ? Colors.Black : Colors.White, dark ? 0.14 : 0.20);

            var hue = accent.ToHsl().H;
            Color Surface(double lightness, double saturation) => tint.TintSurfaces ? new HslColor(1, hue, saturation, lightness).ToRgb() : new HslColor(1, 0, 0, lightness).ToRgb();
            var bg = dark ? Surface(0.125, 0.10) : Surface(0.953, 0.22);
            var layer = dark ? Surface(0.153, 0.09) : Surface(0.976, 0.22);
            var card = dark ? Surface(0.180, 0.08) : Colors.White;
            // menus and the windows on top are a step lighter than a card
            var raised = dark ? Surface(0.205, 0.08) : Colors.White;
            var buttonHover = Mix(card, dark ? Colors.White : Colors.Black, dark ? 0.06 : 0.045);
            var buttonPress = Mix(card, dark ? Colors.White : Colors.Black, dark ? 0.10 : 0.08);
            static Color Faint(Color c, double alpha) => Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B);

            void Brush(string key, Color color) => theme[key] = new SolidColorBrush(color);
            Brush("AccentBrush", accent);
            Brush("AccentHoverBrush", hover);
            Brush("AccentPressBrush", press);
            Brush("OnAccentBrush", onAccent);
            Brush("BgBrush", bg);
            Brush("LayerBrush", layer);
            Brush("CardBrush", card);
            Brush("RaisedBrush", raised);
            // a game's head: its blurred picture shows through more at the left, where the picture itself stands
            Brush("StripBrush", Faint(card, 0.55));
            theme["HeroVeilBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Faint(card, 0.30), 0), new GradientStop(Faint(card, 0.72), 0.7), new GradientStop(Faint(card, 0.72), 1) },
            };
            theme["ArtVeil"] = dark ? 0.55 : 0.42;
            // the bar under the page when something stands in the way: the warning's colour, thinned with the card's
            Brush("BarWarnBrush", Mix(card, Color.Parse(dark ? "#3F3418" : "#FFF4CE"), 0.7));
            Brush("BarCritBrush", Mix(card, Color.Parse(dark ? "#442726" : "#FDE7E9"), 0.7));
            Brush("AccentSoftBrush", Faint(accent, 0.18));
            Brush("BtnHoverBrush", buttonHover);
            Brush("BtnPressBrush", buttonPress);
            // the toolkit's own controls: buttons, switches, tick boxes, the selection in lists
            Brush("ButtonBackground", card);
            Brush("ButtonBackgroundDisabled", card);
            Brush("ButtonBackgroundPointerOver", buttonHover);
            Brush("ButtonBackgroundPressed", buttonPress);
            Brush("AccentButtonBackground", accent);
            Brush("AccentButtonBackgroundPointerOver", hover);
            Brush("AccentButtonBackgroundPressed", press);
            Brush("AccentButtonBorderBrush", accent);
            Brush("AccentButtonBorderBrushPointerOver", hover);
            Brush("AccentButtonBorderBrushPressed", press);
            foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed" }) Brush(key, onAccent);
            // boxes to type and to choose in: a card with a quiet frame and a firmer line under it
            foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "ComboBoxBackground", "NumericUpDownBackground" }) Brush(key, card);
            Brush("ComboBoxBackgroundPointerOver", buttonHover);
            Brush("ComboBoxBackgroundPressed", buttonPress);
            if (theme.TryGetValue("FieldBorderBrush", out var frame) && frame is not null)
                foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed" }) theme[key] = frame;
            Brush("ComboBoxDropDownBackground", raised);
            Brush("MenuFlyoutPresenterBackground", raised);
            Brush("ToggleSwitchFillOn", accent);
            Brush("ToggleSwitchFillOnPointerOver", hover);
            Brush("ToggleSwitchFillOnPressed", press);
            Brush("ToggleSwitchStrokeOn", accent);
            Brush("ToggleSwitchStrokeOnPointerOver", hover);
            Brush("ToggleSwitchStrokeOnPressed", press);
            foreach (var key in new[] { "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed" }) Brush(key, onAccent);
            theme["SystemAccentColor"] = accent;
            theme["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.15);
            theme["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.30);
            theme["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.45);
            theme["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.12);
            theme["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.24);
            theme["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.36);
        }
    }

    /// <summary>The toolkit's own palette, which its controls take their accent from where they don't ask the theme.</summary>
    static void SetPalette(Tint tint)
    {
        foreach (var theme in Application.Current!.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>())
        {
            foreach (var (variant, colour) in new[] { (ThemeVariant.Light, tint.Light), (ThemeVariant.Dark, tint.Dark) })
                if (theme.Palettes.TryGetValue(variant, out var palette)) palette.Accent = Color.Parse(colour);
        }
    }

    /// <summary>The tint's accent as it is in the theme that shows now, for its dot in the settings.</summary>
    public static Color Shown(Tint tint) => Color.Parse(Application.Current!.ActualThemeVariant == ThemeVariant.Dark ? tint.Dark : tint.Light);
}
