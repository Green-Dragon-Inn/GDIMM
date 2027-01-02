using System.IO.Compression;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What a run on a real Windows found to be said wrongly: why something stays, what is kept for the player, and the names in a zip.</summary>
public class WordsTests
{
    static (int Code, string Said) Cli(Sandbox sb, params string[] args)
    {
        var (output, error, text) = (Console.Out, Console.Error, new StringWriter());
        Console.SetOut(text);
        Console.SetError(text);
        try { return ((int)System.Reflection.Assembly.Load("gdimm-cli").EntryPoint!.Invoke(null, [(string[])[.. args, "--home", Path.Combine(sb.Root, "home")]])!, text.ToString()); }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            sb.Manager.CatchUp();
        }
    }

    // ---- why something stays

    const string Changed = "A file stays when it was changed";

    static bool CantShut => OperatingSystem.IsWindows() || Environment.UserName == "root";

    /// <summary>A game made for Linux with a mod that replaces a file in {data} and adds one. {data} is in "old" first.</summary>
    sealed class Player : IDisposable
    {
        const UnixFileMode Open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        readonly List<string> _shut = [];
        public Sandbox Box { get; } = new();
        public string At(string rel) => Path.Combine(Box.Root, rel);
        public string Own => At("old/data/Game/own.txt");
        public string Map => At("old/data/Game/maps/a.map");

        public Player()
        {
            Box.Write("bin/game", "the Linux game");
            File.Delete(Box.PathOf("game.exe"));
            Live("old");
            Directory.CreateDirectory(At("old/data/Game"));
            File.WriteAllText(Own, "the player's");
            var folder = Box.ModFolder("a.maps", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{data}/Game" } ]""", Sandbox.Files(("files/maps/a.map", "a map"), ("files/own.txt", "the mod's")));
            File.WriteAllText(Path.Combine(folder, "mod.json"), File.ReadAllText(Path.Combine(folder, "mod.json")).Replace("\"game.exe\"", "\"bin/game\""));
            Package.Pack(folder, At("a.maps.gdimod"));
            Box.Manager.Add(At("a.maps.gdimod"));
            Box.Apply("a.maps");
        }

        public void Live(string where)
        {
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", At(where));
            Directory.CreateDirectory(At(where + "/data"));
        }

        public void Shut(string rel, UnixFileMode mode)
        {
            _shut.Add(At(rel));
            File.SetUnixFileMode(At(rel), mode);
        }

        public void Dispose()
        {
            foreach (var path in Enumerable.Reverse(_shut).Where(Directory.Exists)) File.SetUnixFileMode(path, Open);
            Environment.SetEnvironmentVariable("GDIMM_PRETEND_FOLDERS", null);
            Box.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]      // an Apply first, and all off later
    [InlineData(false)]
    public void What_could_not_be_taken_out_keeps_its_own_reason(bool applyFirst)
    {
        if (CantShut) return;
        using var it = new Player();
        it.Live("new");
        foreach (var dir in new[] { "old/data/Game/maps", "old/data/Game" }) it.Shut(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        if (applyFirst) it.Box.Apply("a.maps");
        const string why = " (GDIMM isn't allowed to change it)";
        var expected = $"2 things of theirs stay: {it.Map}{why}, {it.Own}{why}.";
        foreach (var command in new[] { "alloff", "status" })
        {
            var (code, said) = Cli(it.Box, command, "Test Game");
            Assert.Equal(0, code);
            Assert.Contains(expected, said);
            Assert.DoesNotContain(Changed, said);
        }
        it.Box.Restart();      // it is in the settings, not only in memory
        var (named, general) = it.Box.Manager.LeftWords(it.Box.Game);
        Assert.Equal([it.Map + why, it.Own + why], named);
        Assert.Equal("", general);
        Assert.Equal([it.Map, it.Own], it.Box.Manager.LeftIn(it.Box.Game));
    }

    [Fact]
    public void The_sentence_about_changed_files_is_said_when_one_was_changed()
    {
        if (CantShut) return;
        using var it = new Player();
        File.WriteAllText(it.Own, "changed since");
        it.Live("new");
        it.Shut("old/data/Game/maps", UnixFileMode.UserRead | UnixFileMode.UserExecute);
        it.Box.Apply("a.maps");
        it.Box.Apply();
        Assert.Contains($"stay: {it.Map} (GDIMM isn't allowed to change it), {it.Own}. A file stays when it was changed after a mod had put it there.", it.Box.Manager.WithoutMods(it.Box.Game, held: false));
    }

    [Theory]
    [InlineData("old/data/Game", true)]
    [InlineData("old/data/Game", false)]
    [InlineData("old/data", false)]
    [InlineData("old", false)]
    public void Files_that_cant_be_read_are_not_the_normal_game(string shut, bool applyFirst)
    {
        if (CantShut) return;
        using var it = new Player();
        it.Live("new");
        it.Shut(shut, UnixFileMode.None);
        if (applyFirst) it.Box.Apply("a.maps");
        else Assert.Equal("2 files of theirs stay.", it.Box.PlanFor().StaysWords);
        foreach (var command in new[] { "alloff", "status" })
        {
            var (_, said) = Cli(it.Box, command, "Test Game");
            Assert.DoesNotContain("is the normal game again", said);
            Assert.DoesNotContain(Changed, said);
            Assert.Contains("No mods are in Test Game now, but 2 things of theirs stay: ", said);
            Assert.Contains(it.Map + " (it can't be read)", said);
            Assert.Contains(it.Own + " (it can't be read)", said);
        }
        // and once they are gone, it is
        it.Shut(shut, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(it.At("old"), recursive: true);
        Assert.Contains("is the normal game again", it.Box.Manager.WithoutMods(it.Box.Game, held: false));
    }

    // ---- what is kept for the player

    static void AddFolder(Sandbox sb, string id) =>
        sb.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files", "to": "{game}/Mods/{order}_{{id}}", "order": "x" } ]""", Sandbox.Files(("files/mod.cfg", "cfg of " + id), ("files/data/more.txt", id)));

    [Fact]
    public void A_changed_file_of_a_mod_is_not_called_the_games()
    {
        using var sb = new Sandbox();
        AddFolder(sb, "aa");
        AddFolder(sb, "bb");
        sb.Apply("aa", "bb");
        sb.Write("Mods/002_bb/mod.cfg", "edited");
        var (_, off) = Cli(sb, "off", "Test Game", "bb");
        Assert.Contains($"Kept for you: {Path.Combine(sb.Manager.SetAsideDir, "game-testgame")}", off);
        Assert.Contains("mod.cfg  (a mod's file, as it was changed)", off);
        var (_, status) = Cli(sb, "status", "Test Game");
        Assert.Contains($"1 file of a mod that was changed after it went in is kept for you in {Path.Combine(sb.Manager.SetAsideDir, "game-testgame")}", status);
        Assert.DoesNotContain("in the game before the mods", status);
    }

    [Fact]
    public void Originals_and_changed_files_are_counted_apart()
    {
        using var sb = new Sandbox();
        sb.Write("a.txt", "the game's");
        sb.AddMod("m.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.txt", "the mod's")));
        foreach (var id in new[] { "aa", "bb" }) AddFolder(sb, id);
        sb.Apply("m.mod", "aa", "bb");
        foreach (var file in new[] { "a.txt", "Mods/001_aa/mod.cfg", "Mods/002_bb/mod.cfg" }) sb.Write(file, "written over " + file);
        var words = sb.Apply().KeptWords.ToList();
        Assert.Equal(3, words.Count);
        Assert.EndsWith("a.txt  (what was there before the mods)", Assert.Single(words, w => !w.Contains("mod.cfg")));
        var kept = sb.Manager.KeptWords(Sandbox.Key).ToList();
        Assert.Equal(2, kept.Count);
        Assert.StartsWith("1 file that was in the game before the mods, and that nothing put back, is kept for you in ", kept[0]);
        Assert.StartsWith("2 files of mods that were changed after they went in are kept for you in ", kept[1]);
        Assert.Equal(3, sb.Manager.KeptFor(Sandbox.Key).Files.Count);
    }

    // ---- what the player has in a mod's folder

    [Fact]
    public void Switching_a_mod_off_names_the_players_files_in_its_folder()
    {
        using var sb = new Sandbox();
        AddFolder(sb, "aa");
        AddFolder(sb, "bb");
        sb.Apply("aa", "bb");
        sb.Write("Mods/002_bb/saves/save.dat", "my save");
        sb.Write("Mods/001_aa/save.dat", "another");
        var plan = sb.Apply("aa");
        Assert.Equal("bb goes out. What no mod brought and is in {game}/Mods/002_bb (saves/save.dat) is yours, and stays there.", Assert.Single(plan.Notes));
        Assert.Equal("my save", sb.Read("Mods/002_bb/saves/save.dat"));
        Assert.Empty(sb.Manager.Plan(sb.Game).Notes);      // once
        Assert.True(sb.Manager.Plan(sb.Game).NothingToDo);
    }

    [Fact]
    public void Nothing_is_said_of_a_folder_that_goes()
    {
        using var sb = new Sandbox();
        AddFolder(sb, "aa");
        sb.Apply("aa");
        Assert.Empty(sb.Apply().Notes);
    }

    // ---- names in a zip

    [Theory]
    [InlineData("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645.txt")]                                       // Persian, "I want"
    [InlineData("\u2764\uFE0F.png")]                                                                           // a red heart
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467.png")]                                             // a family
    [InlineData("\U0001F3F4\U000E0067\U000E0062\U000E0073\U000E0063\U000E0074\U000E007F.png")]                 // Scotland
    public void The_summary_shows_a_name_as_it_is(string name)
    {
        using var sb = new Sandbox();
        AddFolder(sb, "aa");
        var file = Path.Combine(sb.Root, "names.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            foreach (var entry in new[] { "x/" + name, "x/readme.txt" })
                using (var to = new StreamWriter(zip.CreateEntry(entry).Open())) to.Write("x");
        Assert.Contains(name, new Import(sb.Manager, sb.Game, ForeignZip.Open(file), new ImportChoices { Way = "{game}/Mods" }).Text(), StringComparison.Ordinal);
        Assert.Contains(name, Cli(sb, "import", file, "--game", "Test Game", "--into", "{game}/Mods", "--version", "1.0", "--dry-run").Said, StringComparison.Ordinal);
        Assert.Contains(new Import(sb.Manager, sb.Game, ForeignZip.Open(file), new ImportChoices()).ToChoose().InZip, l => l.EndsWith(name, StringComparison.Ordinal));
    }

    [Fact]
    public void A_shown_name_has_nothing_that_the_import_refuses()
    {
        Assert.Equal("modgpj.exe", ForeignZip.Shown("mod\u202Egpj.exe"));
        Assert.Equal("mod.dll", ForeignZip.Shown("mo\u200Dd.dll"));
        Assert.Equal("ab", ForeignZip.Shown("a\nb"));
        Assert.Equal(Manifest.Clean(new string('a', 200)), ForeignZip.Shown(new string('a', 200)));
        // cut in the middle of a flag: half of one isn't shown
        var cut = ForeignZip.Shown("abcd\U0001F3F4\U000E0067\U000E0062\U000E0073\U000E0063\U000E0074\U000E007F.png", 10);
        Assert.Equal("abcd\U0001F3F4…", cut);
    }
}
