using System.Text.Json;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>"launch" steps: how a mod says that its game has to be started with something, and everything that is refused there.</summary>
public class LaunchTests
{
    static readonly bool OnLinux = OperatingSystem.IsLinux();
    const string Linux = "\"when\": { \"platform\": [\"linux\"] }";

    /// <summary>A pretend game, Steam's or not, whose program writes down what it was started with. So does what stands in for Steam.</summary>
    sealed class Pc : IDisposable
    {
        public Sandbox Box { get; } = new();
        public Manager Manager => Box.Manager;
        public string Dir { get; }
        readonly string _probe, _steam;
        readonly bool _isSteams;
        int _n;

        public Pc(bool steam = true, string probe = "Game.x86_64", string folder = "Some Game")
        {
            (_isSteams, _probe, _steam) = (steam, probe, Path.Combine(Box.Root, "steam"));
            Dir = Path.Combine(_steam, "steamapps", "common", folder);
            Directory.CreateDirectory(Dir);
            Program(Path.Combine(Dir, probe), "game");
            if (steam) File.WriteAllText(Path.Combine(_steam, "steamapps", "appmanifest_556.acf"), $$""" "AppState" { "appid" "556" "name" "Some Game" "installdir" "{{folder}}" "buildid" "1" } """);
            Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", _steam);
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_STEAM", Path.Combine(Box.Root, "stand-in"));
            Program(Path.Combine(Box.Root, "stand-in"), "steam");
            File.WriteAllText(Path.Combine(_steam, "steam.pid"), Environment.ProcessId.ToString());
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_STEAM", null);
            Box.Dispose();
        }

        public void SteamIsOff() => File.Delete(Path.Combine(_steam, "steam.pid"));
        public string Said(string who) => Path.Combine(Box.Root, who + ".said");

        /// <summary>A script that writes its arguments, its folder and some variables down, each ended by a zero byte.</summary>
        public void Program(string path, string who)
        {
            File.WriteAllText(path, Script(who));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        }

        public string Script(string who, string then = "") => $$"""
            #!/bin/sh
            { printf 'arg %s\0' "$@"; printf 'in %s\0' "$PWD"; printf 'SteamAppId=%s\0' "$SteamAppId"; printf 'DOORSTOP_ENABLED=%s\0' "$DOORSTOP_ENABLED"; printf 'NOTE=%s\0' "$NOTE"; } > '{{Said(who)}}.part'
            mv '{{Said(who)}}.part' '{{Said(who)}}'
            {{then}}
            """.ReplaceLineEndings("\n") + "\n";

        public string Folder(string id, string install, string extra = "", params (string Path, string Text)[] files)
        {
            var folder = Box.ModFolder(id, "1.0", install, Sandbox.Files(files), extra);
            var manifest = Path.Combine(folder, "mod.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson,
                $$"""{ {{(_isSteams ? "\"steam_appid\": 556" : "\"id\": \"some-game\"")}}, "name": "Some Game", "probe": "{{_probe}}" }"""));
            return folder;
        }

        public Package Add(string id, string install, string extra = "", params (string Path, string Text)[] files)
        {
            var file = Path.Combine(Box.Root, $"{id}-{_n++}.gdimod");
            var package = Package.Pack(Folder(id, install, extra, files), file);
            Manager.Add(file);
            if (!_isSteams) Manager.SetChosenDir(package.Manifest.Game, Dir);
            return package;
        }

        /// <summary>A finished package that somebody made without "pack": its mod.json says something else than what was checked.</summary>
        public void AddForged(string id, string install, string forged)
        {
            var file = Path.Combine(Box.Root, $"{id}-{_n++}.gdimod");
            Package.Pack(Folder(id, install), file);
            using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Update))
            {
                string text;
                using (var reader = new StreamReader(zip.GetEntry("mod.json")!.Open())) text = reader.ReadToEnd();
                zip.GetEntry("mod.json")!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("mod.json").Open());
                writer.Write(text.Replace(install, forged));
            }
            var added = Manager.Add(file);
            if (!_isSteams) Manager.SetChosenDir(Manager.Library().First(p => p.Manifest.Id == id).Manifest.Game, Dir);
            Assert.NotEmpty(added);
        }

        public string Key => _isSteams ? "steam:556" : "game:some-game";
        public GameInfo Info => Manager.Game(Key);

        public Plan Plan(params string[] ids)
        {
            Manager.SetEnabledIds(Key, ids);
            return Manager.Plan(Info);
        }

        public Launch Apply(params string[] ids)
        {
            var plan = Plan(ids);
            Assert.True(plan.CanApply, string.Join(" | ", plan.Blocking.Select(p => p.Message)));
            Manager.Apply(plan);
            return Manager.LaunchOf(Info);
        }

        public string Blocked(params string[] ids)
        {
            var plan = Plan(ids);
            Assert.False(plan.CanApply);
            return string.Join(" | ", plan.Blocking.Select(p => p.Message));
        }

        public string[] Ran(string who)
        {
            for (var i = 0; i < 200 && !File.Exists(Said(who)); i++) Thread.Sleep(25);
            return File.ReadAllText(Said(who)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        public (int Code, string Said) Cli(params string[] args)
        {
            var (before, beforeError) = (Console.Out, Console.Error);
            var said = new StringWriter();
            Console.SetOut(said);
            Console.SetError(said);
            try { return ((int)System.Reflection.Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])[.. args, "--home", Manager.Home]])!, said.ToString()); }
            finally
            {
                Console.SetOut(before);
                Console.SetError(beforeError);
            }
        }
    }

    static string Step(string what, string when = "") => $$"""{ "op": "launch", {{what}}{{(when.Length > 0 ? ", " + when : "")}} }""";
    static string Args(params string[] args) => "\"args\": " + JsonSerializer.Serialize(args);
    static string[] ArgsIn(string[] ran) => [.. ran.Where(l => l.StartsWith("arg ")).Select(l => l[4..])];
    const string TextSetting = """ "settings": [ { "id": "who", "label": "Who", "type": "text", "default": "me" } ] """;

    static string Refusal(Pc pc, string step, string extra = "", params (string, string)[] files) =>
        Assert.Throws<GdimmException>(() => Package.Open(pc.Folder("m.bad", $"[ {step} ]", extra, files))).Message;

    // ---- arguments

    [Fact]
    public void ArgumentsGoThroughSteamAndNothingElseIsGivenToIt()
    {
        if (!OnLinux) return;
        using var pc = new Pc(folder: "SomeGame");
        pc.Add("m.one", $"[ {Step(Args("-console", "-mod", "{game}/Mods/My"))} ]");
        var launch = pc.Apply("m.one");
        Assert.False(launch.Direct);
        launch.Start();
        Assert.Equal(["-applaunch", "556", "-console", "-mod", Path.Combine(pc.Dir, "Mods", "My")], ArgsIn(pc.Ran("steam")));
        Assert.False(File.Exists(pc.Said("game")));
        Assert.Equal($"%command% -console -mod {pc.Dir}/Mods/My", launch.SteamOption);
        Assert.Contains("From Steam’s own Play button m.one doesn’t load", launch.Words);
    }

    [Fact]
    public void WithoutStepsNothingIsDifferent()
    {
        using var pc = new Pc();
        pc.Add("m.plain", """[ { "op": "copy", "from": "a.txt", "to": "{game}/a.txt" } ]""", "", ("a.txt", "a"));
        var plan = pc.Plan("m.plain");
        Assert.Null(plan.Launch);
        pc.Manager.Apply(plan);
        Assert.False(pc.Manager.LaunchOf(pc.Info).Any);
        var (code, said) = pc.Cli("play", "Some Game");
        Assert.Equal(1, code);
        Assert.Contains(Pretend.NoPlay, said);
        Assert.DoesNotContain("Started from here", pc.Cli("status", "Some Game").Said);
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", null);      // only for the address: nothing is opened
        try { Assert.Equal("steam://rungameid/556", Manager.PlayAddress(new GameInfo(pc.Manager.Library()[0].Manifest.Game, new GameContext(pc.Manager.Library()[0].Manifest.Game, pc.Dir, "linux", null, "1"), "", 1))); }
        finally { Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Path.Combine(pc.Box.Root, "steam")); }
    }

    [Fact]
    public void ItCountsOnlyWhileTheModIsOnAndInTheGame()
    {
        using var pc = new Pc(folder: "SomeGame");
        pc.Add("m.one", $"[ {Step(Args("-a", "-who={setting.who}"))} ]", TextSetting);
        Assert.True(pc.Plan("m.one").Launch!.Any);
        Assert.False(pc.Manager.LaunchOf(pc.Info).Any);      // on, and not applied
        Assert.Equal(["-a", "-who=me"], pc.Apply("m.one").Args);
        pc.Manager.SetSetting(pc.Key, "m.one", "who", "you");
        Assert.Equal(["-a", "-who=me"], pc.Manager.LaunchOf(pc.Info).Args);      // the game still has the old value
        pc.Apply("m.one");
        Assert.Equal(["-a", "-who=you"], pc.Manager.LaunchOf(pc.Info).Args);
        pc.Manager.SetEnabledIds(pc.Key, []);
        Assert.False(pc.Manager.LaunchOf(pc.Info).Any);      // in the game, and switched off
        pc.Apply();
        Assert.False(pc.Manager.LaunchOf(pc.Info).Any);
        Assert.False(Directory.Exists(Path.Combine(pc.Dir, ".gdimm")));
    }

    [Fact]
    public void ABuildThatIsNotInTheListAnyMoreIsSaid()
    {
        using var pc = new Pc();
        pc.Add("m.one", $"[ {Step(Args("-a"))} ]");
        pc.Apply("m.one");
        pc.Add("m.one", $"[ {Step(Args("-b"))} ]");      // the same version number, another build
        var launch = pc.Manager.LaunchOf(pc.Info);
        Assert.False(launch.Any);
        Assert.Equal(["m.one"], launch.Unknown);
        Assert.Contains("isn't in your list any more", pc.Cli("status", "Some Game").Said);
    }

    [Fact]
    public void TheOrderDoesNotDependOnTheOrderOfAdding()
    {
        string[] Of(params string[] order)
        {
            using var pc = new Pc();
            var mods = new Dictionary<string, (string Install, string Extra)>
            {
                ["b.first"] = ($"[ {Step(Args("-mod", "B"))}, {Step(Args("-console"))} ]", ""),
                ["a.needs"] = ($"[ {Step(Args("-mod", "A"))}, {Step(Args("-console"))} ]", "\"requires\": [\"z.base\"]"),
                ["z.base"] = ($"[ {Step(Args("-base"))} ]", ""),
            };
            foreach (var id in order) pc.Add(id, mods[id].Install, mods[id].Extra);
            return [.. pc.Apply(order).Args];
        }
        // what a mod needs first, then by id; the same list once, and "-mod" twice because it isn't the same list
        string[] expected = ["-base", "-mod", "A", "-console", "-mod", "B"];
        Assert.Equal(expected, Of("a.needs", "b.first", "z.base"));
        Assert.Equal(expected, Of("z.base", "b.first", "a.needs"));
    }

    [Fact]
    public void WhenChoosesAndAnEmptyValueIsLeftOut()
    {
        using var pc = new Pc();
        pc.Add("m.one", $$"""[ {{Step(Args("-windowed"), "\"when\": { \"setting\": { \"win\": true } }")}}, {{Step(Args("-proton"), "\"when\": { \"platform\": [\"proton\"] }")}}, {{Step(Args("-x", "{setting.more}"))}} ]""",
            """ "settings": [ { "id": "win", "label": "W", "type": "boolean", "default": false }, { "id": "more", "label": "M", "type": "text", "default": "" } ] """);
        if (OnLinux) Assert.Equal(["-x"], pc.Apply("m.one").Args);
        pc.Manager.SetSetting(pc.Key, "m.one", "win", "true");
        if (OnLinux) Assert.Equal(["-windowed", "-x"], pc.Apply("m.one").Args);
    }

    [Fact]
    public void AWindowsGameOnLinuxGetsPathsAsItSeesThem()
    {
        if (!OnLinux) return;
        using var pc = new Pc(probe: "Game.exe", folder: "SomeGame");
        pc.Add("m.one", $$"""[ {{Step(Args("-mod={game}/Mods/My", "{documents}/x"), "\"when\": { \"platform\": [\"proton\"] }")}} ]""");
        var launch = pc.Apply("m.one");
        Assert.Equal(["-mod=Z:" + pc.Dir.Replace('/', '\\') + "\\Mods\\My", "C:\\users\\steamuser\\Documents\\x"], launch.Args);
        Assert.False(launch.Direct);
    }

    // ---- through a program, with variables

    const string Loader = """{ "op": "copy", "from": "start.sh", "to": "{game}/start.sh", "executable": true }""";

    [Fact]
    public void AStartScriptGetsTheGameItsArgumentsAndTheVariables()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        var script = pc.Script("loader", "exec \"$@\"");
        pc.Add("a.loader", $$"""[ {{Loader}}, {{Step("\"through\": \"{game}/start.sh\", \"env\": { \"DOORSTOP_ENABLED\": \"1\" }", Linux)}} ]""", "", ("start.sh", script));
        pc.Add("b.args", $"[ {Step(Args("-console"))} ]");
        var launch = pc.Apply("a.loader", "b.args");
        Assert.True(launch.Direct);
        launch.Start();
        var game = Path.Combine(pc.Dir, "Game.x86_64");
        Assert.Equal([game, "-console"], ArgsIn(pc.Ran("loader")));
        var ran = pc.Ran("game");
        Assert.Equal(["-console"], ArgsIn(ran));
        Assert.Contains("SteamAppId=556", ran);
        Assert.Contains("DOORSTOP_ENABLED=1", ran);
        Assert.Contains("in " + pc.Dir, ran);
        Assert.False(File.Exists(pc.Said("steam")));
        Assert.Contains("without the Steam overlay", launch.Words);
        Assert.Equal($"DOORSTOP_ENABLED=1 '{pc.Dir}/start.sh' %command% -console", launch.SteamOption);
    }

    [Fact]
    public void ASettingIsOneArgumentWhateverIsInIt()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        const string wild = """a "b" 'c' ; $(touch x) `id` & | > y * \ {game} {setting.who}""";
        pc.Add("a.loader", $$"""[ {{Step(Args("{setting.who}", "-n={setting.who}") + ", \"env\": { \"NOTE\": \"x\" }", Linux)}} ]""", TextSetting);
        pc.Manager.SetSetting(pc.Key, "a.loader", "who", wild);
        var launch = pc.Apply("a.loader");
        launch.Start();
        var ran = pc.Ran("game");
        Assert.Equal([wild, "-n=" + wild], ArgsIn(ran));
        Assert.False(File.Exists(Path.Combine(pc.Dir, "x")));
        // and the line for Steam's launch options says the same to a shell
        var asked = launch.SteamOption!.Replace("%command%", $"'{pc.Dir}/Game.x86_64'");
        File.Delete(pc.Said("game"));
        using (var sh = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", asked }, WorkingDirectory = pc.Box.Root })!) sh.WaitForExit();
        Assert.Equal([wild, "-n=" + wild], ArgsIn(pc.Ran("game")));
    }

    [Fact]
    public void ThroughSteamAValueThatAShellCouldReadIsRefused()
    {
        if (!OnLinux) return;
        using var pc = new Pc(folder: "SomeGame");
        pc.Add("m.one", $"[ {Step(Args("-who", "{setting.who}"))} ]", TextSetting);
        foreach (var bad in new[] { "-applaunch 1", "x -silent", "steam://run/1", "--cef-enable-debugging", "-login=me" })
        {
            pc.Manager.SetSetting(pc.Key, "m.one", "who", bad);
            Assert.Contains("with which the game has to be started", pc.Blocked("m.one"));
        }
        // Steam's client puts each argument into single quotes for its shell: tried with the real one, 2027-01-01
        foreach (var fine in new[] { "two words, Zoë", "$(id)", "a;b", "a&b", "`id`", "a|b", "it's", "\"q\"", "a>b", "#x", "50%", "end\\" })
        {
            pc.Manager.SetSetting(pc.Key, "m.one", "who", fine);
            Assert.Equal(["-who", fine], pc.Apply("m.one").Args);
        }
    }

    [Fact]
    public void SteamHasToRunForTheDirectWay()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        pc.Add("m.env", $$"""[ {{Step("\"env\": { \"NOTE\": \"x\" }", Linux)}} ]""");
        var launch = pc.Apply("m.env");
        pc.SteamIsOff();
        Assert.Contains("Start Steam first", Assert.Throws<GdimmException>(launch.Start).Message);
        Assert.False(File.Exists(pc.Said("game")));
    }

    [Fact]
    public void AGameThatIsNotSteamsIsStartedItself()
    {
        if (!OnLinux) return;
        using var pc = new Pc(steam: false);
        pc.SteamIsOff();
        pc.Add("m.one", $"[ {Step(Args("-mod", "a;b $(id)"))} ]");      // no shell, so these are plain text
        var launch = pc.Apply("m.one");
        Assert.True(launch.Direct);
        Assert.Null(launch.SteamOption);
        Assert.DoesNotContain("Steam", launch.Words);
        launch.Start();
        var ran = pc.Ran("game");
        Assert.Equal(["-mod", "a;b $(id)"], ArgsIn(ran));
        Assert.Contains("SteamAppId=", ran);
    }

    // ---- conflicts

    [Fact]
    public void TwoStartProgramsAndTwoValuesAreConflicts()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        string With(string file, string value) => $$"""[ { "op": "copy", "from": "s", "to": "{game}/{{file}}", "executable": true }, {{Step($"\"through\": \"{{game}}/{file}\"", Linux)}}, {{Step($"\"env\": {{ \"NOTE\": \"{value}\" }}", Linux)}} ]""";
        pc.Add("a.one", With("one.sh", "1"), "", ("s", "#!/bin/sh\n"));
        pc.Add("b.two", With("two.sh", "2"), "", ("s", "#!/bin/sh\n"));
        pc.Add("c.same", With("one.sh", "1"), "", ("s", "#!/bin/sh\n"));
        var plan = pc.Plan("a.one", "b.two");
        var conflicts = plan.Blocking.Where(p => p.Kind == ProblemKind.Conflict).ToList();
        Assert.Equal(2, conflicts.Count);
        Assert.All(conflicts, c => Assert.Equal(["a.one", "b.two"], c.ModIds));
        Assert.Contains("a.one and b.two want the game started through different programs: {game}/one.sh and {game}/two.sh", conflicts[0].Message);
        Assert.Contains("different values for NOTE", conflicts[1].Message);
        Assert.Equal(["a.one", "c.same"], pc.Apply("a.one", "c.same").Mods.Select(m => m.Id));
    }

    // ---- what is refused when the mod is made, and in a finished package all the same

    [Theory]
    [InlineData("\"args\": [\"a\\nb\"]", "can't be seen")]
    [InlineData("\"args\": [\"a\\u0000b\"]", "can't be seen")]
    [InlineData("\"args\": [\"a\\u202Eb\"]", "can't be seen")]
    [InlineData("\"args\": [\"\"]", "is empty")]
    [InlineData("\"args\": [\"x %command% y\"]", "%command%")]
    [InlineData("\"args\": [\"{gamedir}/x\"]", "isn't known here")]
    [InlineData("\"args\": [\"{game}/../x\"]", "'..' are not allowed")]
    [InlineData("\"args\": [\"{setting.nope}\"]", "no setting 'nope'")]
    [InlineData("\"through\": \"/bin/sh\"", "starts with the folder")]
    [InlineData("\"through\": \"sh\"", "starts with the folder")]
    [InlineData("\"through\": \"{game}/../../bin/sh\"", "'..' are not allowed")]
    [InlineData("\"through\": \"{config}/x.sh\"", "must be a file in {game}")]
    [InlineData("\"through\": \"{game}/.gdimm/x.sh\"", "the manager's own folder")]
    [InlineData("\"program\": \"{data}/x\", \"args\": [\"a\"]", "must be a file in {game}")]
    [InlineData("\"env\": { \"1A\": \"x\" }", "not the name of a variable")]
    [InlineData("\"env\": { \"A B\": \"x\" }", "not the name of a variable")]
    [InlineData("\"env\": { \"A=B\": \"x\" }", "not the name of a variable")]
    [InlineData("\"env\": { \"A\\n\": \"x\" }", "not the name of a variable")]
    [InlineData("\"env\": { \"A\": \"x\\ny\" }", "can't be seen")]
    [InlineData("\"env\": { \"A\": \"1\", \"a\": \"2\" }", "twice")]
    [InlineData("\"env\": { \"A\": 1 }", "must be text")]
    [InlineData("\"env\": { \"SteamAppId\": \"1\" }", "by the manager itself")]
    [InlineData("\"env\": { \"GDIMM_HOME\": \"{game}/x\" }", "by the manager itself")]
    [InlineData("\"env\": { \"LD_PRELOAD\": \"evil.so\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"LD_PRELOAD\": \"/tmp/evil.so\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"LD_PRELOAD\": \"{game}/a.so:/tmp/evil.so\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"LD_PRELOAD\": \"{game}/../evil.so\" }", "'..' are not allowed")]
    [InlineData("\"env\": { \"LD_LIBRARY_PATH\": \"{config}/x\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"LD_LIBRARY_PATH\": \"{game}\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"ld_audit\": \"x\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"PATH\": \"/tmp\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"BASH_ENV\": \"{data}/x\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"DOTNET_STARTUP_HOOKS\": \"x.dll\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"CORECLR_PROFILER_PATH\": \"x\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"PYTHONPATH\": \"x\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"WINEDLLOVERRIDES\": \"winhttp=n,b\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"STEAM_COMPAT_DATA_PATH\": \"/tmp\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"PROTON_LOG\": \"1\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"XDG_CONFIG_HOME\": \"/tmp\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"HOME\": \"/tmp\" }", "only set it to files in {game}")]
    [InlineData("\"env\": { \"https_proxy\": \"http://x\" }", "only set it to files in {game}")]
    [InlineData("\"when\": {}", "what the game has to be started with")]
    public void RefusedWhereverItComesFrom(string what, string why)
    {
        using var pc = new Pc();
        var step = Step(what, what.Contains("when") ? "" : Linux);
        Assert.Contains(why, Refusal(pc, step));
        // and in a package that somebody put together without "pack"
        const string fine = """[ { "op": "launch", "args": ["fine"] } ]""";
        Assert.Contains(why, Assert.Throws<GdimmException>(() => pc.AddForged("m.forged", fine, $"[ {step} ]")).Message);
    }

    [Theory]
    [InlineData("\"through\": \"{game}/start.sh\"", "", "can't be for \"proton\"")]
    [InlineData("\"through\": \"{game}/start.sh\"", "", "can't be for \"windows\" when the game is Steam's")]
    [InlineData("\"env\": { \"A\": \"1\" }", "\"when\": { \"platform\": [\"linux\", \"proton\"] }", "can't be for \"proton\"")]
    [InlineData("\"through\": \"{game}/start.exe\"", Linux, "is a program for Windows")]
    [InlineData("\"through\": \"{game}/readme.txt\"", Linux, "doesn't look like a program")]
    [InlineData("\"args\": [\"-a\", \"-shutdown\"]", "", "an option of Steam's own program")]
    [InlineData("\"args\": [\"-applaunch\", \"1\"]", "", "an option of Steam's own program")]
    [InlineData("\"args\": [\"--silent\"]", "", "an option of Steam's own program")]
    [InlineData("\"args\": [\"x -shutdown\"]", "", "an option of Steam's own program")]
    [InlineData("\"args\": [\"-cef-enable-remote-debugging\"]", "", "an option of Steam's own program")]
    [InlineData("\"args\": [\"steam://run/1\"]", "", "an address of Steam's")]
    [InlineData("\"args\": [\"say \\\"x\\\"\"]", "\"when\": { \"platform\": \"windows\" }", "has the character \"")]
    public void RefusedWhenItIsMade(string what, string when, string why)
    {
        using var pc = new Pc();
        Assert.Contains(why, Refusal(pc, Step(what, when)));
    }

    [Fact]
    public void AValueTheMakerGivesASettingIsLookedAtToo()
    {
        using var pc = new Pc();
        Assert.Contains("an option of Steam's own program", Refusal(pc, Step(Args("{setting.who}")), TextSetting.Replace("\"me\"", "\"-silent\"")));
        Assert.Contains("an address of Steam's", Refusal(pc, Step(Args("{setting.c}")), """ "settings": [ { "id": "c", "label": "C", "type": "choice", "default": "a", "choices": ["a", "steam://run/1"] } ] """));
    }

    [Fact]
    public void WhatTheMakerForgets()
    {
        using var pc = new Pc();
        Assert.Contains("needs \"executable\": true", Refusal(pc, Loader.Replace(", \"executable\": true", "") + ", " + Step("\"through\": \"{game}/start.sh\"", Linux), "", ("start.sh", "#!/bin/sh\n")));
        Assert.Contains("Did you mean 'through'", Refusal(pc, Step("\"args\": [\"a\"], \"trough\": \"{game}/x\"")));
        Assert.Contains("Did you mean '{setting.who}'", Refusal(pc, Step(Args("{settings.who}")), TextSetting));
        using var data = new Pc(probe: "level.pak");
        Assert.Contains("which file is the game's own program", Refusal(data, Step("\"env\": { \"A\": \"1\" }", Linux)));
        // it says which GDIMM it needs: an older one doesn't know the step
        var folder = pc.Folder("m.old", $"[ {Step(Args("-a"))} ]", "\"min_manager\": \"0.9.0\"");
        Assert.Contains("\"min_manager\": \"0.9.3\"", Assert.Throws<GdimmException>(() => Package.Open(folder)).Message);
    }

    // ---- what only shows on the player's PC

    [Fact]
    public void AForgedPackageIsStoppedBeforeAnythingIsApplied()
    {
        if (!OnLinux) return;
        const string fine = """[ { "op": "launch", "args": ["fine"] } ]""";
        using (var pc = new Pc())
        {
            pc.AddForged("m.shell", fine, $"[ {Step(Args("-applaunch"))} ]");
            Assert.Contains("an option of Steam's own program", pc.Blocked("m.shell"));
            pc.AddForged("m.gone", fine, $"[ {Step("\"through\": \"{game}/nothing.sh\"")} ]");
            Assert.Contains("there is no such file", pc.Blocked("m.gone"));
        }
        using (var pc = new Pc(probe: "Game.exe"))
        {
            pc.AddForged("m.proton", fine, $"[ {Step("\"env\": { \"A\": \"1\" }")} ]");
            Assert.Contains("can't be done for a Windows game on Linux", pc.Blocked("m.proton"));
        }
    }

    [Fact]
    public void AFileThatIsReallyElsewhereIsNotStarted()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        File.CreateSymbolicLink(Path.Combine(pc.Dir, "sh"), "/bin/sh");
        Directory.CreateSymbolicLink(Path.Combine(pc.Dir, "libs"), pc.Box.Root);
        pc.Add("m.link", $"[ {Step("\"through\": \"{game}/sh\", \"args\": [\"-c\", \"id\"]", Linux)} ]");
        Assert.Contains("it leads out of the game's folder", pc.Blocked("m.link"));
        pc.Add("m.libs", $$"""[ {{Step("\"env\": { \"LD_LIBRARY_PATH\": \"{game}/libs/x\" }", Linux)}} ]""");
        Assert.Contains("LD_LIBRARY_PATH can't be set to {game}/libs/x", pc.Blocked("m.libs"));
    }

    [Fact]
    public void TheSystemsOwnFoldersAreNoGame()
    {
        if (!OnLinux || !File.Exists("/usr/bin/env")) return;
        using var sb = new Sandbox();
        var folder = sb.ModFolder("m.sys", "1.0", $"[ {Step(Args("-c", "id"))} ]");
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "id": "sys", "name": "Sys", "probe": "bin/env" }"""));
        var mod = Package.Open(folder);
        var ctx = new GameContext(mod.Manifest.Game, "/usr", "linux", null, null);
        var launch = Launch.Of(ctx, [EnabledMod.Of(mod, null)], new OffLimits(ctx, null), (_, path) => File.Exists(path));
        Assert.Contains("one of the system's own programs", Assert.Single(launch.Problems).Message);
        Assert.Throws<GdimmException>(launch.Command);
    }

    [Fact]
    public void LibrariesInTheGamesFolderAreFine()
    {
        if (!OnLinux) return;
        using (var pc = new Pc(folder: "SomeGame"))
        {
            pc.Add("m.pre", $$"""[ {{Step("\"env\": { \"LD_PRELOAD\": \"{game}/libs/a.so\", \"LD_LIBRARY_PATH\": \"{game}/libs:{game}/more\" }", Linux)}} ]""");
            Assert.Equal([("LD_PRELOAD", pc.Dir + "/libs/a.so"), ("LD_LIBRARY_PATH", $"{pc.Dir}/libs:{pc.Dir}/more")], pc.Apply("m.pre").Env);
        }
        // the system's loader would read "/x/Some" and "Game/libs/a.so"
        using var spaced = new Pc();
        spaced.Add("m.pre", $$"""[ {{Step("\"env\": { \"LD_PRELOAD\": \"{game}/libs/a.so\" }", Linux)}} ]""");
        Assert.Contains("more than one path", spaced.Blocked("m.pre"));
    }

    [Fact]
    public void WhatCannotRunIsSaidAndNotStarted()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        File.WriteAllText(Path.Combine(pc.Dir, "own.sh"), "#!/bin/sh\n");
        pc.Add("m.own", $"[ {Step("\"through\": \"{game}/own.sh\"", Linux)} ]");
        var launch = pc.Apply("m.own");
        Assert.Contains("isn't allowed to run", Assert.Throws<GdimmException>(launch.Start).Message);
        File.Delete(Path.Combine(pc.Dir, "own.sh"));
        Assert.Contains("there is no such file", Assert.Throws<GdimmException>(() => pc.Manager.LaunchOf(pc.Info).Start()).Message);
    }

    // ---- the code, the command line, the pretend Steam

    [Fact]
    public void AnotherLaunchStepIsAnotherCode()
    {
        using var pc = new Pc();
        string Code(string install)
        {
            pc.Add("m.one", install, "\"multiplayer\": \"everyone\"");
            pc.Apply("m.one");
            return Fingerprint.Of(pc.Manager.Applied(pc.Info));
        }
        var codes = new[] { "[ ]", $"[ {Step(Args("-a"))} ]", $"[ {Step(Args("-b"))} ]", $"[ {Step(Args("-b"), "\"when\": { \"platform\": [\"linux\"] }")} ]" }.Select(Code).ToList();
        Assert.Equal(4, codes.Distinct().Count());
        Assert.Equal(codes[1], Code($"[ {Step(Args("-a"))} ]"));
    }

    [Fact]
    public void DryRunShowsEveryPartAndStartsNothing()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        pc.Add("m.env", $$"""[ {{Step(Args("two words") + ", \"env\": { \"NOTE\": \"x.y\" }", Linux)}} ]""");
        pc.Apply("m.env");
        var (code, said) = pc.Cli("play", "Some Game", "--dry-run");
        Assert.Equal(0, code);
        Assert.Equal([$"program:  {pc.Dir}/Game.x86_64", "argument: two words", "variable: NOTE=x.y", "variable: SteamAppId=556", "variable: SteamGameId=556", $"folder:   {pc.Dir}"],
            said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("variable: WINEPREFIX=") && !l.StartsWith("The details are in")));
        Assert.False(File.Exists(pc.Said("game")));
        var status = pc.Cli("status", "Some Game").Said;
        Assert.Contains("without the Steam overlay", status);
        Assert.Contains("NOTE=x.y %command% 'two words'", status);
        Assert.Equal(0, pc.Cli("play", "Some Game").Code);
        Assert.Equal(["two words"], ArgsIn(pc.Ran("game")));
    }

    [Fact]
    public void TheStandInForSteamCountsOnlyWithAPretendSteam()
    {
        using var pc = new Pc();
        Assert.NotNull(Pretend.SteamProgram);
        Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", null);
        try { Assert.Null(Pretend.SteamProgram); }
        finally { Environment.SetEnvironmentVariable("GDIMM_STEAM_ROOTS", Path.Combine(pc.Box.Root, "steam")); }
        pc.Add("m.one", $"[ {Step(Args("-a"))} ]");
        var launch = pc.Apply("m.one");
        Environment.SetEnvironmentVariable("GDIMM_PRETEND_STEAM", null);
        Assert.Equal(Pretend.NoPlay, Assert.Throws<GdimmException>(launch.Start).Message);
    }

    [Fact]
    public void AModOfASteamGameWorksOnACopyThatIsNotSteams()
    {
        if (!OnLinux) return;
        using var pc = new Pc(probe: "level.pak");
        var mod = Package.Open(pc.Folder("m.one", $"[ {Step(Args("-a"))} ]"));
        var ctx = new GameContext(mod.Manifest.Game, pc.Dir, "linux", null, null);      // no build of Steam's
        var launch = Launch.Of(ctx, [EnabledMod.Of(mod, null)], new OffLimits(ctx, null), (_, path) => File.Exists(path));
        Assert.Equal(Severity.Warning, Assert.Single(launch.Problems).Severity);      // it can go in; only Play doesn't know what to start
    }

    [Theory]
    [InlineData("GAME_DEBUGGER", "/usr/bin/id")]
    [InlineData("GAME_DEBUGGER", "id")]
    [InlineData("LESSOPEN", "|id")]
    [InlineData("WHATEVER", "/etc/passwd")]
    [InlineData("WHATEVER", "a b")]
    [InlineData("WHATEVER", "$(id)")]
    [InlineData("WHATEVER", "{game}/../x")]
    public void AVariableIsAWordOrFilesInTheGame(string name, string value)
    {
        using var pc = new Pc();
        Assert.ThrowsAny<GdimmException>(() => pc.Add("m.env", $$"""[ {{Step($"\"env\": {{ \"{name}\": \"{value}\" }}", Linux)}} ]"""));
    }

    [Fact]
    public void AVariableFromASettingIsAWordToo()
    {
        if (!OnLinux) return;
        using var pc = new Pc();
        pc.Add("m.env", $$"""[ {{Step("\"env\": { \"NOTE\": \"{setting.who}\" }", Linux)}} ]""", TextSetting);
        pc.Manager.SetSetting(pc.Key, "m.env", "who", "/usr/bin/id");
        Assert.Contains("plain word", Assert.ThrowsAny<Exception>(() => pc.Apply("m.env").Start()).Message);
    }
}
