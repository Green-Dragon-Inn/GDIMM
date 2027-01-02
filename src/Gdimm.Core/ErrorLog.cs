namespace Gdimm.Core;

/// <summary>
/// errors.log: what a player reads is one sentence, and whoever has to put the mistake right needs the rest. The window and
/// the command line write into the same file, the one in the manager's own folder.
/// </summary>
public static class ErrorLog
{
    /// <summary>Until the program has said where its folder is: a file among the temporary ones.</summary>
    public static string LogFile { get; set; } = Path.Combine(Path.GetTempPath(), "gdimm-errors.log");
    /// <summary>What is said to the player beside a message that has more to it.</summary>
    public static string Where => "The details are in " + LogFile;
    /// <summary>Something was written since the program started.</summary>
    public static bool Written { get; private set; }

    static readonly Lock Writing = new();
    static readonly HashSet<string> Said = [];

    /// <param name="where">What was being done, as the line after the time and the version says it.</param>
    public static void Write(string where, string text, string note = "")
    {
        try
        {
            lock (Writing)
            {
                // without a home yet it is in the temporary folder, where others can have put a link under its name
                if (SafeFile.Look(LogFile) is Thing.Link or Thing.Other || File.Exists(LogFile) && new FileInfo(LogFile).Length > 1_000_000) SafeFile.Clear(LogFile);
                File.AppendAllText(LogFile, Entry(where, text, note) + Environment.NewLine);
                Written = true;
            }
        }
        catch (Exception)
        {
            // nowhere to write it down: the program still says it
        }
    }

    public static string Entry(string where, string text, string note = "") =>
        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  GDIMM {ManagerInfo.Shown} on {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}, {where}{note}{Environment.NewLine}{text}{Environment.NewLine}";

    /// <summary>
    /// What a plugin's code threw, whole. A page is drawn and a plan is made again and again: the same error from the same
    /// place is written once, until the program is started again.
    /// </summary>
    public static void Plugin(PluginInfo plugin, string doing, Exception e)
    {
        var text = e.ToString();
        lock (Said)
        {
            if (Said.Count > 500) Said.Clear();
            if (!Said.Add($"{plugin.Id} {plugin.ContentId} {doing}\n{text}")) return;
        }
        Write($"the plugin {plugin.Id} {plugin.Version} ({plugin.Name}), {doing}", text);
    }

    /// <summary>A handler longer than this has held the window up for long enough to be noticed.</summary>
    public static readonly TimeSpan TooLong = TimeSpan.FromSeconds(1);

    /// <summary>A plugin's handler that held the window up: once for each control, until the program is started again.</summary>
    public static void Slow(PluginInfo plugin, string control, TimeSpan took)
    {
        if (took <= TooLong) return;
        lock (Said)
            if (!Said.Add($"{plugin.Id} slow {control}")) return;
        Write($"the plugin {plugin.Id} {plugin.Version} ({plugin.Name})", FormattableString.Invariant($"{control} held the window up for {took.TotalSeconds:0.0} s. Slow work belongs in a Task, with host.Post to come back to the window."));
    }

    /// <summary>A line that a plugin wants written down.</summary>
    public static void FromPlugin(PluginInfo plugin, string text) => Write($"the plugin {plugin.Id} {plugin.Version} ({plugin.Name}) says", text);
}
