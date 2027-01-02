namespace Gdimm.Core;

/// <summary>
/// Keyboard keys by name. Mods store a hotkey as a Windows key code (119) or as a name (F8); players only ever see the name.
/// </summary>
public static class KeyNames
{
    static readonly Dictionary<int, string> Names = Build();

    static Dictionary<int, string> Build()
    {
        var names = new Dictionary<int, string>
        {
            // a modifier can be a key of its own: "hold Alt and click". 16 to 18 are either side's, which is what games ask for
            [16] = "Shift", [17] = "Ctrl", [18] = "Alt", [91] = "Win",
            [160] = "LeftShift", [161] = "RightShift", [162] = "LeftCtrl", [163] = "RightCtrl", [164] = "LeftAlt", [165] = "RightAlt",
            [8] = "Backspace", [9] = "Tab", [13] = "Enter", [19] = "Pause", [20] = "CapsLock", [27] = "Escape", [32] = "Space",
            [33] = "PageUp", [34] = "PageDown", [35] = "End", [36] = "Home", [37] = "Left", [38] = "Up", [39] = "Right", [40] = "Down",
            [44] = "PrintScreen", [45] = "Insert", [46] = "Delete",
            [106] = "Numpad*", [107] = "Numpad+", [109] = "Numpad-", [110] = "Numpad.", [111] = "Numpad/",
            [144] = "NumLock", [145] = "ScrollLock",
            [186] = ";", [187] = "=", [188] = ",", [189] = "-", [190] = ".", [191] = "/", [192] = "`", [219] = "[", [220] = "\\", [221] = "]", [222] = "'",
        };
        for (var i = 0; i < 10; i++) names[48 + i] = i.ToString();
        for (var i = 0; i < 26; i++) names[65 + i] = ((char)('A' + i)).ToString();
        for (var i = 0; i < 10; i++) names[96 + i] = "Numpad" + i;
        for (var i = 1; i <= 24; i++) names[111 + i] = "F" + i;
        return names;
    }

    public static IEnumerable<(int Code, string Name)> All => Names.OrderBy(n => n.Key).Select(n => (n.Key, n.Value));

    public static string Name(int code) => Names.TryGetValue(code, out var name) ? name : "key " + code;

    /// <summary>"F8", "f8" or "119".</summary>
    public static bool TryParse(string? text, out int code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        foreach (var (key, name) in Names)
        {
            if (!name.Equals(text, StringComparison.OrdinalIgnoreCase)) continue;
            code = key;
            return true;
        }
        // a single digit is the key with that digit on it (found above); a longer number is a key code
        return text.Length > 1 && int.TryParse(text, out code) && code is >= 1 and <= 254;
    }
}
