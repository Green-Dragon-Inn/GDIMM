using System.Text;

namespace Gdimm.Core;

/// <summary>
/// The manager in the application menu of a Linux desktop. The manager is a folder with a program in it, and nothing puts
/// that into the menu: a small text file among the player's own does (freedesktop.org's Desktop Entry), with the picture beside.
/// </summary>
public static class DesktopEntry
{
    /// <summary>What the window calls itself (its WM_CLASS): with it the running window counts as this entry's.</summary>
    const string WindowClass = "GDIMM";

    /// <summary>Where the player's own menu entries and pictures are: XDG_DATA_HOME, else ~/.local/share.</summary>
    public static string DataHome() => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } set && Path.IsPathRooted(set)
        ? set
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    public static string EntryFile(string dataHome) => Path.Combine(dataHome, "applications", "gdimm.desktop");
    public static string IconFile(string dataHome) => Path.Combine(dataHome, "icons", "hicolor", "128x128", "apps", "gdimm.png");

    /// <summary>A program's path as Exec wants it: in quotes, with what has a meaning there marked, and then once more what has one in any value.</summary>
    static string Quoted(string path)
    {
        var inQuotes = new StringBuilder();
        foreach (var c in path)
        {
            if (c is '"' or '`' or '$' or '\\') inQuotes.Append('\\');
            inQuotes.Append(c);
        }
        return "\"" + inQuotes.Replace("\\", "\\\\").Replace("%", "%%") + "\"";
    }

    public static string Text(string program, string icon)
    {
        if ((program + icon).Any(char.IsControl)) throw new GdimmException($"The folder of {program} has a character in its name that a menu entry can't have.");
        return $"""
            [Desktop Entry]
            Type=Application
            Name=Green Dragon Inn Mod Manager
            GenericName=Mod Manager
            Comment=Add mods to your games and take them out again
            Exec={Quoted(program)}
            Icon={icon.Replace("\\", "\\\\")}
            Terminal=false
            Categories=Game;
            StartupWMClass={WindowClass}

            """.ReplaceLineEndings("\n");
    }

    /// <summary>Writes the entry and its picture for the GDIMM program in this folder. Returns the files that were written.</summary>
    public static IReadOnlyList<string> Write(string programDir, string dataHome)
    {
        var program = Path.Combine(Path.GetFullPath(programDir), "GDIMM");
        if (!File.Exists(program)) throw new GdimmException($"There is no GDIMM program in {programDir} to make a menu entry for. Run this gdimm-cli from the folder that has both in it.");
        var (entry, icon) = (EntryFile(dataHome), IconFile(dataHome));
        var text = Text(program, icon);
        using var picture = typeof(DesktopEntry).Assembly.GetManifestResourceStream("icon.png")!;
        using var bytes = new MemoryStream();
        picture.CopyTo(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
        AtomicFile.WriteAllBytes(icon, bytes.ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
        AtomicFile.WriteAllText(entry, text);
        return [entry, icon];
    }

    /// <summary>Takes both away again. Returns what was there.</summary>
    public static IReadOnlyList<string> Remove(string dataHome)
    {
        var there = new[] { EntryFile(dataHome), IconFile(dataHome) }.Where(File.Exists).ToList();
        foreach (var file in there) AtomicFile.Delete(file);
        return there;
    }
}
