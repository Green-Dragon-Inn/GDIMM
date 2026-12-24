using System.Diagnostics;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>
/// The manager's own program file. A program that is one file keeps reading parts of itself from that file for as long
/// as it runs: the part that shows documents the first time one is opened, the part that downloads the first time
/// something is downloaded. When the file is swapped for another version underneath a manager that is open (a new build
/// put over the old one), those parts are no longer where the open manager looks, and whatever needs one fails.
/// So an open manager notices the swap and asks to be started again.
/// </summary>
static class ProgramFile
{
    public static readonly string? Location = Environment.ProcessPath;
    static readonly (long Size, DateTime Written)? AtStart = Stamp();

    static (long, DateTime)? Stamp()
    {
        try
        {
            var file = new FileInfo(Location!);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The file this manager was started from is gone, or is no longer the same file.</summary>
    public static bool Replaced
    {
        get
        {
            if (AtStart is null) return false;
            if (Stamp() != AtStart) return true;
            try
            {
                // Linux says so itself, also when the new file happens to have the same size and time
                return OperatingSystem.IsLinux() && File.ResolveLinkTarget("/proc/self/exe", false)?.Name.EndsWith(" (deleted)") == true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static bool CanRestart => Location is not null && File.Exists(Location);

    public static bool Restart()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Location!) { UseShellExecute = false });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// What happens when something in the window fails that nothing was prepared for. Before, the window closed without a
/// word. Now it is written down, the window stays, and it says what went wrong.
/// </summary>
static class Trouble
{
    public static string LogFile { get; set; } = Path.Combine(Path.GetTempPath(), "gdimm-errors.log");
    public static MainWindow? Window { get; set; }
    static readonly Queue<DateTime> Recent = new();

    public static void Hook()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception, "and the manager closed");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log(e.Exception, "in the background");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log(e.Exception, "in the window");
            // an error that keeps coming back (one per redraw) would leave a window that only looks alive: let that one close
            var now = DateTime.UtcNow;
            Recent.Enqueue(now);
            while (Recent.Count > 0 && now - Recent.Peek() > TimeSpan.FromSeconds(10)) Recent.Dequeue();
            if (Window is null || Recent.Count > 20) return;
            e.Handled = true;
            Window.ShowTrouble(e.Exception);
        };
    }

    /// <summary>The message a person can do something with: the innermost one, not "the type initializer threw".</summary>
    public static string Cause(Exception e)
    {
        while (e is TypeInitializationException or System.Reflection.TargetInvocationException or AggregateException && e.InnerException is not null) e = e.InnerException!;
        return e.Message.ReplaceLineEndings(" ").Trim();
    }

    public static string Describe(Exception? e, string where) =>
        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  GDIMM {ManagerInfo.Version} on {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}, {where}" +
        (ProgramFile.Replaced ? "  (the program file was replaced while the manager was open)" : "") + Environment.NewLine + e + Environment.NewLine;

    public static void Log(Exception? e, string where)
    {
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 1_000_000) File.Delete(LogFile);
            File.AppendAllText(LogFile, Describe(e, where) + Environment.NewLine);
        }
        catch (Exception)
        {
            // nowhere to write it down: the window still says it
        }
    }
}
