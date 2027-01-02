using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Two mods that each add a container of their own, with files of one name inside.</summary>
public class InnerTests
{
    static byte[] Zip(params (string Name, string Text)[] files) => Zip(null, files);
    static byte[] Zip(string? comment, params (string Name, string Text)[] files)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (comment is not null) zip.Comment = comment;
            foreach (var (name, text) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return memory.ToArray();
    }

    static byte[] Big(params (string Name, string Text)[] files) => Big("BIGF", files);
    static byte[] Big(string magic, params (string Name, string Text)[] files)
    {
        var at = 16 + files.Sum(f => 9 + f.Name.Length);
        var (list, data) = (new MemoryStream(), new MemoryStream());
        void Number(uint value)
        {
            var four = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(four, value);
            list.Write(four);
        }
        list.Write(Encoding.ASCII.GetBytes(magic));
        list.Write(BitConverter.GetBytes(at + files.Sum(f => f.Text.Length)));
        Number((uint)files.Length);
        Number((uint)at);
        foreach (var (name, text) in files)
        {
            Number((uint)(at + data.Length));
            Number((uint)text.Length);
            list.Write(Encoding.Latin1.GetBytes(name));
            list.WriteByte(0);
            data.Write(Encoding.Latin1.GetBytes(text));
        }
        return [.. list.ToArray(), .. data.ToArray()];
    }

    static void Add(Sandbox box, string id, string to, byte[] data) =>
        box.AddMod(id, "1.0.0", $$"""[ { "op": "copy", "from": "files/it", "to": "{game}/{{to}}" } ]""", new() { ["files/it"] = data });

    static List<string> Notes(Plan plan) => [.. plan.Notes.Where(n => n.Contains("inside a container"))];

    static List<string> Two(string nameA, byte[] a, string nameB, byte[] b)
    {
        using var box = new Sandbox();
        Add(box, "a.mod", nameA, a);
        Add(box, "b.mod", nameB, b);
        var plan = box.PlanFor("a.mod", "b.mod");
        Assert.True(plan.CanApply);
        return Notes(plan);
    }

    [Theory]
    [InlineData("scd")]
    [InlineData("pak")]
    [InlineData("PK3")]
    public void Zips_with_different_files_of_one_name_get_one_note(string ending)
    {
        var note = Assert.Single(Two($"gamedata/z_a.{ending}", Zip("made by me", ("lua/Sim.lua", "one"), ("lua/same.lua", "same"), ("only_a", "1"), ("lua/", "")),
            $"gamedata/z_b.{ending}", Zip(("LUA\\sim.lua", "two"), ("lua/same.lua", "same"), ("only_b", "1"), ("lua/", ""))));
        Assert.Contains("a.mod and b.mod each have a file of the same name inside a container (lua/Sim.lua)", note);
        Assert.Contains($"gamedata/z_a.{ending}", note);
        Assert.Contains($"gamedata/z_b.{ending}", note);
        Assert.DoesNotContain("same.lua", note);
        Assert.Contains("for the game to decide", note);
    }

    [Fact]
    public void The_note_stays_after_Apply_and_goes_with_the_mod()
    {
        using var box = new Sandbox();
        Add(box, "a.mod", "gamedata/z_a.scd", Zip(("lua/x.lua", "one")));
        Add(box, "b.mod", "gamedata/z_b.scd", Zip(("lua/x.lua", "two")));
        Assert.Single(Notes(box.Apply("a.mod", "b.mod")));
        var plan = box.Manager.Plan(box.Game);
        Assert.True(plan.NothingToDo);
        Assert.Single(Notes(plan));
        Assert.Contains("inside a container", PlanReport.Problems(plan));      // what "status" prints
        Assert.Empty(Notes(box.PlanFor("a.mod")));
    }

    [Fact]
    public void Same_contents_other_names_and_what_a_container_says_of_itself_are_no_overlap()
    {
        Assert.Empty(Two("d/a.zip", Zip(("x", "same")), "d/b.zip", Zip("another file", ("x", "same"))));
        Assert.Empty(Two("d/a.zip", Zip(("x", "1")), "d/b.zip", Zip(("y", "2"))));
        Assert.Empty(Two("d/a.zip", Zip(("README.txt", "1"), ("modinfo.json", "1"), ("META-INF/MANIFEST.MF", "1")), "d/b.zip", Zip(("readme.txt", "2"), ("modinfo.json", "2"), ("META-INF/MANIFEST.MF", "2"))));
        Assert.Empty(Two("maps/a.zip", Zip(("x", "1")), "sounds/b.zip", Zip(("x", "2"))));      // folders that have nothing to do with each other
        Assert.Empty(Two("d/a.txt", Zip(("x", "1")), "d/b.txt", Zip(("x", "2"))));               // not opened at all
        Assert.Empty(Two("d/a.big", Big(("x", "1")), "d/b.zip", Zip(("x", "2"))));
        Assert.Single(Two("d/a.big", Zip(("x", "1")), "d/b.zip", Zip(("x", "2"))));              // the contents say what it is
    }

    [Fact]
    public void A_big_says_which_container_is_used()
    {
        var note = Assert.Single(Two("!z.big", Big(("data\\ini\\a.ini", "one"), ("data\\same", "same"), ("empty", "")), "a.big", Big("BIG4", ("Data/INI/a.ini", "two"), ("data\\same", "same"), ("empty", ""))));
        Assert.Contains("(data\\ini\\a.ini)", note);
        Assert.Contains("whose file name comes first: !z.big, from a.mod", note);
        note = Assert.Single(Two("lang/a.big", Big(("x", "one")), "b.big", Big(("x", "three"))));
        Assert.Contains("for the game to decide", note);      // the rule is about one folder
    }

    [Fact]
    public void One_note_for_each_pair_with_the_first_names_only()
    {
        using var box = new Sandbox();
        foreach (var id in new[] { "a.mod", "b.mod", "c.mod" }) Add(box, id, $"d/{id}.scd", Zip([.. Enumerable.Range(0, 9).Select(n => ($"lua/{n}.lua", id + n))]));
        var notes = Notes(box.PlanFor("a.mod", "b.mod", "c.mod"));
        Assert.Equal(3, notes.Count);
        Assert.All(notes, n => Assert.Contains("9 files of the same name inside a container (lua/0.lua, lua/1.lua, lua/2.lua, …)", n));
    }

    [Fact]
    public void A_container_is_compared_with_what_a_step_puts_into_the_games_own()
    {
        using var box = new Sandbox();
        box.WriteBytes("gamedata/lua.scd", ZipEdit.Build(null, new Dictionary<string, ZipEdit.NewEntry>(), [ZipEdit.FromPlain("lua/x.lua", [1]), ZipEdit.FromPlain("lua/y.lua", [1])]));
        Add(box, "a.mod", "gamedata/z_a.scd", Zip(("lua/x.lua", "one"), ("lua/y.lua", "same")));
        box.AddMod("b.mod", "1.0.0", """[ { "op": "archive", "file": "{game}/gamedata/lua.scd", "replace": [ { "entry": "lua/x.lua", "from": "x" }, { "entry": "lua/y.lua", "from": "y" } ] } ]""", Sandbox.Files(("x", "two"), ("y", "same")));
        var note = Assert.Single(Notes(box.PlanFor("a.mod", "b.mod")));
        Assert.Contains("(lua/x.lua)", note);
        Assert.Contains("gamedata/lua.scd", note);
    }

    [Fact]
    public void Names_are_shown_without_what_a_console_would_obey()
    {
        var note = Assert.Single(Two("a.big", Big(("da\u001b[31mta\nx", "one")), "b.big", Big(("da\u001b[31mta\nx", "two"))));
        Assert.DoesNotContain(note, char.IsControl);
        Assert.Contains("(da[31mtax)", note);
    }

    [Fact]
    public void Damaged_and_hostile_containers_are_left_alone()
    {
        var goodBig = Big(("x", "good"));
        var goodZip = Zip(("x", "good"));
        byte[] Changed(byte[] data, int at, uint value)
        {
            var copy = (byte[])data.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(at), value);
            return copy;
        }
        var bad = Big(("x", "other"), ("y", "more"));
        foreach (var big in new[]
                 {
                     bad[..20], bad[..27], "BIGF"u8.ToArray(), [.. "BIGF"u8, .. new byte[40]], Changed(bad, 8, 1_000_000), Changed(bad, 8, uint.MaxValue), Changed(bad, 8, 3),
                     Changed(bad, 16, uint.MaxValue), Changed(bad, 20, uint.MaxValue), Big((new string('n', 5000), "1"), ("x", "other")),
                 })
            Assert.Empty(Two("a.big", big, "b.big", goodBig));
        // a million entries in a file that is long enough for them
        var many = Changed([.. bad, .. new byte[9_100_000]], 8, 1_000_000);
        Assert.Empty(Two("a.big", many, "b.big", goodBig));

        var zip = Zip(("x", "other"), ("y", "more"));
        var end = zip.Length - 22;
        byte[] With(int at, params byte[] bytes)
        {
            var copy = (byte[])zip.Clone();
            bytes.CopyTo(copy, at);
            return copy;
        }
        foreach (var damaged in new[]
                 {
                     zip[..^10], zip[..40], [.. "PK\u0003\u0004"u8, .. new byte[60]],
                     With(end + 16, 0xF0, 0xFF, 0xFF, 0x7F), With(end + 16, 0xFF, 0xFF, 0xFF, 0xFF),      // its list past the end; the mark of a zip64 that isn't one
                     With(end + 8, 0xFE, 0xFF, 0xFE, 0xFF), With(end + 8, 0xFF, 0xFF, 0xFF, 0xFF),        // more entries than there are
                 })
            Assert.Empty(Two("a.zip", damaged, "b.zip", goodZip));
    }

    [Fact]
    public void Of_two_entries_with_one_name_the_first_counts()
    {
        Assert.Empty(Two("a.zip", Zip(("x", "good"), ("X", "other")), "b.zip", Zip(("x", "good"))));
        Assert.Single(Two("a.big", Big(("x", "other"), ("x", "good!")), "b.big", Big(("x", "good!"))));
    }

    [Fact]
    public void A_long_container_is_read_from_its_end()
    {
        // longer than what is kept of it while it is unpacked from the mod's file
        var noise = new byte[20 * 1024 * 1024];
        new Random(1).NextBytes(noise);
        byte[] Long(string text)
        {
            var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var stream = zip.CreateEntry("noise", CompressionLevel.NoCompression).Open()) stream.Write(noise);
                using (var stream = zip.CreateEntry("x").Open()) stream.Write(Encoding.UTF8.GetBytes(text));
            }
            return memory.ToArray();
        }
        var note = Assert.Single(Two("a.zip", Long("1"), "b.zip", Long("2")));
        Assert.Contains("(x)", note);
    }

    [Fact]
    public void What_is_too_much_to_compare_may_differ()
    {
        var text = new string('x', 65 * 1024 * 1024);
        Assert.Contains("They may differ.", Assert.Single(Two("a.big", Big(("x", text + "1")), "b.big", Big(("x", text + "2")))));
    }

    [Fact]
    public void As_much_is_compared_as_may_be_and_always_of_both()
    {
        // together more than one plan reads: some are known to differ, the rest may
        (string, string)[] Files(char with) => [.. Enumerable.Range(0, 5).Select(n => ("f" + n, new string(with, 10 * 1024 * 1024)))];
        Assert.Contains("They are not the same (2 of them only may differ).", Assert.Single(Two("a.big", Big(Files('a')), "b.big", Big(Files('b')))));
    }
}
