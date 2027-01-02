using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Whether a plugin that was switched off has stopped is known and not guessed: its code is gone from memory, or something still holds on to it.</summary>
public class PluginStatusTests
{
    const string Calls = "GDIMM_TEST_STATUS_CALLS";

    /// <summary>Another one for each test: what one leaves behind is there until the tests are over.</summary>
    readonly string Id = "test.status-" + Guid.NewGuid().ToString("N")[..8];

    static void Note(string what) => File.AppendAllText(Environment.GetEnvironmentVariable(Calls)!, what + "\n");
    static bool Going(string until) => !File.Exists(until) && Directory.Exists(Path.GetDirectoryName(until));

    // ---- the plugins, each loaded from a copy of this very library

    /// <summary>A plugin that does nothing. Those below each do one thing more.</summary>
    public abstract class Plain : IPlugin
    {
        protected Plain() => Note("loaded");
        public virtual IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [];
    }

    /// <summary>A page with buttons and boxes and a timer, as a game's launcher has one, and it stops the timer.</summary>
    public sealed class Tidy : Plain
    {
        public sealed class Page(IPluginHost host) : IPluginPage, IDisposable
        {
            static readonly List<object> Kept = [];
            readonly Timer _timer = new(_ => host.Refresh(), null, 0, 20);
            string _text = "";
            public string Title => "Tidy";
            public View Build()
            {
                Kept.Add(this);
                return new View().Add(new Section("A").Add(new Text(_text), new TextInput("t", _text, t => _text = t), new Toggle("x", "X", true, _ => _text = "x"),
                    new Button("Go", async () =>
                    {
                        await Task.Delay(1);
                        _text = "gone";
                    })));
            }
            public void Dispose() => _timer.Dispose();
        }
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new Page(host)];
    }

    public sealed class WritesJson : Plain
    {
        public sealed record Settings(string Name, List<Settings> More);
        public enum Kind { One, Two }
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            var read = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new Settings("a", [new("b", [])])))!;
            Note("read " + read.More[0].Name + JsonSerializer.Serialize(new Dictionary<Kind, Settings> { [Kind.Two] = read }, new JsonSerializerOptions { WriteIndented = true }).Length);
            return [];
        }
    }

    public sealed class Throws : Plain
    {
        public sealed class Oops(string text) : Exception(text);
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => throw new Oops("no luck");
    }

    public sealed class CantStart : Plain
    {
        public CantStart() => throw new Throws.Oops("no luck");
    }

    public sealed class CallsNative : Plain
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Compare(nint a, nint b);
        [DllImport("libc", EntryPoint = "qsort")] static extern void SortLinux(int[] what, nint count, nint size, Compare compare);
        [DllImport("msvcrt", EntryPoint = "qsort", CallingConvention = CallingConvention.Cdecl)] static extern void SortWindows(int[] what, nint count, nint size, Compare compare);
        [ThreadStatic] static object? _mine;
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            _mine = this;
            int[] some = [3, 1, 2];
            Compare compare = (a, b) => Marshal.ReadInt32(a) - Marshal.ReadInt32(b);
            if (OperatingSystem.IsWindows()) SortWindows(some, 3, 4, compare);
            else SortLinux(some, 3, 4, compare);
            Note(string.Join("", some));
            return [];
        }
    }

    public sealed class LeavesTimer : Plain
    {
        static Timer? _timer;
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            _timer = new(_ => { }, null, 0, 20);
            return [];
        }
    }

    public sealed class LeavesThread : Plain
    {
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            var until = Environment.GetEnvironmentVariable(Calls) + ".stop";
            new Thread(() =>
            {
                while (Going(until)) Thread.Sleep(20);
            }) { IsBackground = true }.Start();
            return [];
        }
    }

    public sealed class LeavesLoop : Plain
    {
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            var until = Environment.GetEnvironmentVariable(Calls) + ".stop";
            _ = Loop();
            return [];
            async Task Loop()
            {
                while (Going(until)) await Task.Delay(20);
            }
        }
    }

    /// <summary>Left a handler with an event that belongs to the program and not to the plugin.</summary>
    public sealed class LeavesHandler : Plain
    {
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            AppDomain.CurrentDomain.ProcessExit += Exit;
            return [];
        }
        void Exit(object? sender, EventArgs e) => GC.KeepAlive(this);
    }

    /// <summary>A thread that, after the plugin was told to stop, needs a library of the plugin's, one of .NET's and a native one for the first time.</summary>
    public sealed class EndsLate : Plain, IDisposable
    {
        volatile bool _stop;
        public override IReadOnlyList<IPluginPage> CreatePages(IPluginHost host)
        {
            new Thread(() =>
            {
                while (!_stop) Thread.Sleep(20);
                Thread.Sleep(1500);
                try { Late(); }
                catch (Exception e) { Note(e.ToString()); }
            }) { IsBackground = true }.Start();
            return [];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Late()
        {
            var own = typeof(SupCom2Support.Plugin).Assembly;
            new CallsNative().CreatePages(null!);
            Note($"{System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(own)!.Name} {new System.Net.Http.Headers.EntityTagHeaderValue("\"x\"").Tag}");
        }
        public void Dispose() => _stop = true;
    }

    /// <summary>Makes and builds for mods, and says whether the manager knows that it is at it.</summary>
    public sealed class Makes : Plain, IFileMaker, IFileBuilder
    {
        IReadOnlyList<string> IFileMaker.Makes => ["sum"];
        public IReadOnlyList<string> Builds => ["join"];
        // the manager's own PluginCode, and not one of a copy: what isn't in the plugin's folder comes from the manager
        static void NoteWork(string what) => Note($"{what} {PluginCode.AtWork(Environment.GetEnvironmentVariable(Calls + "_ID")!)}");
        public byte[] Make(string name, byte[]? original, byte[] source)
        {
            NoteWork("make");
            return [(byte)source.Length];
        }
        public BuildPlan Plan(string name, BuildJob job)
        {
            NoteWork("plan");
            return new(["all.pak"], []);
        }
        public void Build(string name, BuildJob job, IBuildOutput output)
        {
            NoteWork("build");
            using var all = output.Create("all.pak");
            all.WriteByte(1);
        }
    }

    // ---- what is found out about them

    sealed class Box : IDisposable
    {
        public readonly Sandbox Sb = new();
        readonly string _calls, _id;
        public Box(string id, Type plugin)
        {
            _id = id;
            Environment.SetEnvironmentVariable(Calls, _calls = Path.Combine(Sb.Root, "calls.txt"));
            Add(plugin, "1.0.0");
        }

        public void Add(Type plugin, string version)
        {
            var dir = Path.Combine(Sb.Root, "plugin-" + version);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
                { "format": "gdimm-plugin-1", "id": "{{_id}}", "name": "The Status", "version": "{{version}}", "game": {{Sandbox.GameJson}}, "assembly": "P.dll", "type": "{{plugin.FullName}}" }
                """);
            File.Copy(plugin.Assembly.Location, Path.Combine(dir, "P.dll"), overwrite: true);
            var extra = typeof(SupCom2Support.Plugin).Assembly.Location;
            File.Copy(extra, Path.Combine(dir, Path.GetFileName(extra)), overwrite: true);
            Assert.Single(Sb.Manager.Add(dir));
            Sb.Manager.SetChosenDir(Info.Game, Sb.GameDir);
        }

        public PluginInfo Info => Assert.Single(Sb.Manager.Plugins());
        public string Said => File.Exists(_calls) ? File.ReadAllText(_calls) : "";
        public void LetEnd() => File.WriteAllText(_calls + ".stop", "");

        /// <summary>Loads it, has its pages made, described and used, stops it as the window does, and lets go of it. In a method of its own: a variable would keep it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Run()
        {
            // the plugin is another copy of this library, so only the manager's own types fit
            var (pages, problem) = Trial.Pages(Sb.Manager, Info, Sb.Manager.Game(Sandbox.Key).Context!, _ => { });
            Note(problem ?? $"{pages.Count} pages");
        }

        public void Dispose()
        {
            LetEnd();
            PluginCode.Forget(_id);
            Environment.SetEnvironmentVariable(Calls, null);
            Environment.SetEnvironmentVariable(Calls + "_ID", null);
            Sb.Dispose();
        }
    }

    /// <summary>Looks as the window does, until it is known.</summary>
    PluginCode.Ended Settle(double seconds = 30)
    {
        for (var clock = Stopwatch.StartNew(); PluginCode.End(Id) == PluginCode.Ended.Looking && clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(50)) PluginCode.Look();
        return PluginCode.End(Id);
    }

    [Theory]
    [InlineData(typeof(Tidy), "1 pages")]
    [InlineData(typeof(WritesJson), "read b")]
    [InlineData(typeof(CallsNative), "123")]
    [InlineData(typeof(Throws), "no luck")]
    [InlineData(typeof(CantStart), "no luck")]
    public void One_that_stops_what_it_started_is_known_to_be_gone(Type plugin, string said)
    {
        using var box = new Box(Id, plugin);
        box.Run();
        Assert.Contains("loaded", box.Said);
        Assert.Contains(said, box.Said);
        PluginCode.Forget(Id);
        Assert.Equal(PluginCode.Ended.Gone, Settle());
        Assert.DoesNotContain(PluginCode.NotGone, p => p.Id == Id);
    }

    [Theory]
    [InlineData(typeof(LeavesTimer))]
    [InlineData(typeof(LeavesThread))]
    [InlineData(typeof(LeavesLoop))]
    [InlineData(typeof(LeavesHandler))]
    public void One_that_leaves_something_behind_is_not_taken_for_stopped(Type plugin)
    {
        using var box = new Box(Id, plugin);
        box.Run();
        Assert.Contains(" pages", box.Said);
        PluginCode.Forget(Id);
        Assert.Equal(PluginCode.Ended.Looking, PluginCode.End(Id));
        Assert.Equal(PluginCode.Ended.Left, Settle());
        PluginCode.Look();
        Assert.Equal(PluginCode.Ended.Left, PluginCode.End(Id));
    }

    [Theory]
    [InlineData(typeof(LeavesThread))]
    [InlineData(typeof(LeavesLoop))]
    public void What_ends_later_by_itself_is_gone_then(Type plugin)
    {
        using var box = new Box(Id, plugin);
        box.Run();
        Assert.Contains(" pages", box.Said);
        PluginCode.Forget(Id);
        Assert.Equal(PluginCode.Ended.Left, Settle());
        box.LetEnd();
        for (var clock = Stopwatch.StartNew(); PluginCode.End(Id) != PluginCode.Ended.Gone && clock.Elapsed.TotalSeconds < 30; Thread.Sleep(50)) PluginCode.Look();
        Assert.Equal(PluginCode.Ended.Gone, PluginCode.End(Id));
    }

    [Fact]
    public void Work_that_ends_after_the_switch_still_finds_its_libraries()
    {
        using var box = new Box(Id, typeof(EndsLate));
        box.Run();
        Assert.Contains(" pages", box.Said);
        PluginCode.Forget(Id);
        for (var clock = Stopwatch.StartNew(); PluginCode.End(Id) != PluginCode.Ended.Gone && clock.Elapsed.TotalSeconds < 30; Thread.Sleep(50)) PluginCode.Look();
        Assert.Contains($"{Id} \"x\"", box.Said);
        Assert.Contains("123", box.Said);
        Assert.Equal(PluginCode.Ended.Gone, PluginCode.End(Id));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Apply(Sandbox sb)
    {
        sb.Apply("a.mod");
        Assert.True(sb.Exists("a.sum") && sb.Exists("all.pak"));
    }

    [Fact]
    public void One_that_made_files_for_mods_is_at_work_meanwhile_and_gone_afterwards()
    {
        using var box = new Box(Id, typeof(Makes));
        Environment.SetEnvironmentVariable(Calls + "_ID", Id);
        box.Sb.AddMod("a.mod", "1.0.0", $$"""
            [ { "op": "copy", "from": "files", "to": "{game}" }, { "op": "derive", "file": "{game}/a.sum", "from": "{game}/a.txt", "with": "{{Id}}/sum" }, { "op": "build", "with": "{{Id}}/join", "from": "files" } ]
            """, Sandbox.Files(("files/a.txt", "a")));
        Apply(box.Sb);
        foreach (var work in new[] { "make", "plan", "build" })
        {
            Assert.Contains(work + " True", box.Said);
            Assert.DoesNotContain(work + " False", box.Said);
        }
        Assert.False(PluginCode.AtWork(Id));
        box.Sb.Manager.SwitchPlugin(Id, false);
        PluginCode.Forget(Id);
        Assert.Equal(PluginCode.Ended.Gone, Settle());
    }

    [Fact]
    public void A_newer_build_runs_while_the_old_one_is_still_there()
    {
        using var box = new Box(Id, typeof(LeavesThread));
        box.Run();
        box.Add(typeof(CallsNative), "1.1.0");
        PluginCode.Forget(Id);
        box.Run();
        Assert.Contains("123", box.Said);      // the new one's
        Assert.Equal(PluginCode.Ended.Left, Settle());
        // the newer one goes, and the old one is still known to be there
        PluginCode.Forget(Id);
        Assert.Equal(PluginCode.Ended.Left, Settle());
        box.LetEnd();
        for (var clock = Stopwatch.StartNew(); PluginCode.End(Id) != PluginCode.Ended.Gone && clock.Elapsed.TotalSeconds < 30; Thread.Sleep(50)) PluginCode.Look();
        Assert.Equal(PluginCode.Ended.Gone, PluginCode.End(Id));
    }

    [Fact]
    public void Looking_loads_nothing()
    {
        using var box = new Box(Id, typeof(Tidy));
        box.Sb.Manager.SwitchPlugin(Id, false);
        PluginCode.Forget(Id);
        PluginCode.Look();
        Assert.Equal(PluginCode.Ended.NeverRan, PluginCode.End(Id));
        // put there by hand, and not added
        box.Sb.Manager.RemovePlugin(Id);
        PluginCode.Forget(Id);
        var dir = Path.Combine(box.Sb.Manager.PluginsDir, Id);
        Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(box.Sb.Root, "plugin-1.0.0"))) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), overwrite: true);
        box.Sb.Manager.Refresh();
        Assert.Single(box.Sb.Manager.StrayPlugins());
        PluginCode.Look();
        Assert.Equal(PluginCode.Ended.NeverRan, PluginCode.End(Id));
        Assert.Equal("", box.Said);
    }
}
