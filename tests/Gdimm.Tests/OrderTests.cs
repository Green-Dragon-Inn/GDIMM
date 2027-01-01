using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Several mods and one file: what goes together, what doesn't, and that the spelling of their ids has no say in it.</summary>
public class OrderTests
{
    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string RemoveIni = """[ { "op": "remove", "file": "{game}/mod.ini" } ]""";
    const string DeltaExe = """[ { "op": "delta", "file": "{game}/game.exe", "patch": "exe.gdelta" } ]""";

    static string Ini(string key, string value, string section = "S") =>
        $$"""[ { "op": "ini", "file": "{game}/mod.ini", "set": { "{{section}}": { "{{key}}": "{{value}}" } } } ]""";

    static string Patch(int offset, string oldHex, string newHex, string expect = "") =>
        $$"""[ { "op": "patch", "file": "{game}/game.exe", "expect": [{{(expect.Length > 0 ? $"\"{expect}\"" : "")}}], "bytes": [ { "offset": {{offset}}, "old": "{{oldHex}}", "new": "{{newHex}}" } ] } ]""";

    static Problem Refused(Sandbox sb, params string[] ids)
    {
        var plan = sb.PlanFor(ids);
        Assert.False(plan.CanApply);
        return Assert.Single(plan.Blocking);
    }

    // ---- 1: one ini key, two values

    [Fact]
    public void Two_values_for_one_ini_key_are_a_conflict_that_names_both_mods_and_the_key()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\nOther=1\n");
        sb.AddMod("a.fov", "1.0.0", Ini("Fov", "90"));
        sb.AddMod("b.fov", "1.0.0", Ini("fov", "120", "s"));      // capitals don't matter in an ini file
        sb.AddMod("c.same", "1.0.0", Ini("Fov", "90"));
        sb.AddMod("d.other", "1.0.0", Ini("Other", "2"));

        var problem = Refused(sb, "a.fov", "b.fov");
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Contains("different values", problem.Message);
        Assert.Equal(["a.fov", "b.fov"], problem.ModIds.Order());
        Assert.Contains("mod.ini: [s] fov", Assert.Single(problem.Files!));

        sb.Apply("a.fov", "c.same", "d.other");
        Assert.Equal("[S]\nFov=90\nOther=2\n", sb.Read("mod.ini"));
    }

    [Fact]
    public void The_ini_value_of_a_mod_that_needs_the_other_one_is_used_and_a_note_says_so()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.AddMod("z.base", "1.0.0", Ini("Fov", "90"));
        sb.AddMod("m.between", "1.0.0", CopyAll, Sandbox.Files(("files/m.dll", "m")), """ "requires": [ "z.base" ] """);
        sb.AddMod("a.tweak", "1.0.0", Ini("Fov", "120"), extra: """ "requires": [ "m.between" ] """);
        sb.AddMod("b.stranger", "1.0.0", Ini("Fov", "120"));

        var plan = sb.Apply("a.tweak", "m.between", "z.base");
        Assert.Contains("Fov=120", sb.Read("mod.ini"));
        var note = Assert.Single(plan.Notes);
        Assert.Contains("a.tweak needs z.base", note);
        Assert.Contains("[S] Fov = 120", note);

        // a mod that has nothing to do with z.base still conflicts with it, also when a.tweak agrees with that mod. All that set the key are named
        Assert.Equal(["a.tweak", "b.stranger", "z.base"], Refused(sb, "a.tweak", "b.stranger", "m.between", "z.base").ModIds.Order());
    }

    [Fact]
    public void One_mod_may_set_a_key_twice_and_only_its_last_value_counts()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.AddMod("a.mod", "1.0.0", Ini("Fov", "90")[..^1] + "," + Ini("Fov", "120")[1..]);
        sb.AddMod("b.mod", "1.0.0", Ini("Fov", "120"));
        sb.Apply("a.mod", "b.mod");
        Assert.Contains("Fov=120", sb.Read("mod.ini"));
    }

    // ---- 2: copy against remove

    [Theory]
    [InlineData("a.put", "b.rem")]
    [InlineData("z.put", "b.rem")]
    public void Putting_a_file_and_removing_it_is_a_conflict_in_both_orders(string put, string remove)
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "stock");
        sb.AddMod(put, "1.0.0", CopyAll, Sandbox.Files(("files/mod.ini", "modded")));
        sb.AddMod(remove, "1.0.0", RemoveIni);
        var problem = Refused(sb, put, remove);
        Assert.Equal($"{remove} removes files that {put} installs", problem.Message);
        Assert.Equal(new[] { put, remove }.Order(), problem.ModIds.Order());
    }

    [Fact]
    public void One_mod_may_remove_a_file_and_put_its_own_there()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "stock");
        sb.AddMod("a.mod", "1.0.0", RemoveIni[..^1] + "," + CopyAll[1..], Sandbox.Files(("files/mod.ini", "modded")));
        sb.AddMod("b.rem", "1.0.0", RemoveIni.Replace("mod.ini", "other.ini"));
        sb.Apply("a.mod", "b.rem");
        Assert.Equal("modded", sb.Read("mod.ini"));
    }

    // ---- 3: by kind, not by name

    [Theory]
    [InlineData("z.tweak")]
    [InlineData("a.tweak")]
    public void A_mod_can_change_the_file_another_one_brings_whatever_they_are_called(string tweak)
    {
        using var sb = new Sandbox();
        var before = sb.Snapshot();
        sb.AddMod("m.base", "1.0.0", CopyAll, Sandbox.Files(("files/mod.ini", "[S]\nFov=60\nKeep=1\n")));
        sb.AddMod(tweak, "1.0.0", Ini("Fov", "90"));
        sb.Apply("m.base", tweak);
        Assert.Equal("[S]\nFov=90\nKeep=1\n", sb.Read("mod.ini"));
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Theory]
    [InlineData("a.patch", false)]
    [InlineData("z.patch", false)]
    [InlineData("a.patch", true)]
    [InlineData("z.patch", true)]
    public void A_delta_and_a_patch_go_together_whatever_they_are_called(string patch, bool deltaIsMadeFromThePatchedFile)
    {
        using var sb = new Sandbox();
        var stock = new byte[4096];
        new Random(3).NextBytes(stock);
        var patched = (byte[])stock.Clone();
        (patched[10], patched[11]) = (0x90, 0x90);
        var from = deltaIsMadeFromThePatchedFile ? patched : stock;
        var to = (byte[])from.Clone();
        to[2000] ^= 0xff;
        sb.WriteBytes("game.exe", stock);
        sb.AddMod("m.delta", "1.0.0", DeltaExe, new() { ["exe.gdelta"] = Delta.Create(from, to) });
        sb.AddMod(patch, "1.0.0", Patch(10, Hex.Of(stock.AsSpan(10, 2)), "9090", Hashing.Sha256(stock)));
        sb.Apply("m.delta", patch);
        patched[2000] ^= 0xff;
        Assert.Equal(patched, File.ReadAllBytes(sb.PathOf("game.exe")));
    }

    [Fact]
    public void Steps_of_one_mod_stay_in_the_order_it_has_them()
    {
        using var sb = new Sandbox();
        var stock = new byte[4096];
        new Random(4).NextBytes(stock);
        var patched = (byte[])stock.Clone();
        (patched[10], patched[11]) = (0x90, 0x90);
        var final = (byte[])patched.Clone();
        final[2000] ^= 0xff;
        sb.WriteBytes("game.exe", stock);
        // first the patch, then a delta that was made from the patched file
        sb.AddMod("a.mod", "1.0.0", Patch(10, Hex.Of(stock.AsSpan(10, 2)), "9090")[..^1] + "," + DeltaExe[1..], new() { ["exe.gdelta"] = Delta.Create(patched, final) });
        sb.AddMod("b.mod", "1.0.0", Patch(20, Hex.Of(stock.AsSpan(20, 2)), "cccc"));
        sb.Apply("a.mod", "b.mod");
        (final[20], final[21]) = (0xcc, 0xcc);
        Assert.Equal(final, File.ReadAllBytes(sb.PathOf("game.exe")));
    }

    // ---- 4: expect

    [Theory]
    [InlineData("a.wrong")]
    [InlineData("z.wrong")]
    public void Expect_is_checked_also_when_another_mod_patched_the_file_first(string wrong)
    {
        using var sb = new Sandbox();
        sb.WriteBytes("game.exe", new byte[1000]);
        sb.AddMod("m.patch", "1.0.0", Patch(100, "0000", "9090", Hashing.Sha256(new byte[1000])));
        sb.AddMod(wrong, "1.0.0", Patch(200, "0000", "9090", new string('a', 64)));
        var problem = Refused(sb, "m.patch", wrong);
        Assert.Contains("different version", problem.Message);
        Assert.Equal([wrong], problem.ModIds);
    }

    // ---- 5: files that can't be read

    [Fact]
    public void A_file_too_big_to_change_in_place_is_a_problem_of_the_plan()
    {
        using var sb = new Sandbox();
        try
        {
            using var file = File.Create(sb.PathOf("big.pak"));
            if (OperatingSystem.IsWindows()) return;      // it would take the 2 GB for real
            file.SetLength(1L << 31);
        }
        catch (IOException)
        {
            return;      // no room, or no files this big here
        }
        sb.AddMod("a.mod", "1.0.0", Patch(10, "0000", "9090").Replace("game.exe", "big.pak"));
        var problem = Refused(sb, "a.mod");
        Assert.Contains("too big to be changed in place (2.00 GB)", problem.Message);
        Assert.Equal(["a.mod"], problem.ModIds);
        Assert.Contains("big.pak", Assert.Single(problem.Files!));
    }

    [Fact]
    public void A_file_that_cant_be_read_is_a_problem_of_the_plan()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.AddMod("a.mod", "1.0.0", Ini("Fov", "90"));
        sb.Apply("a.mod");
        // .NET's own lock: on Linux too, another open in this process is refused
        using (new FileStream(sb.PathOf("mod.ini"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            sb.Restart();      // a manager that hasn't read the file before
            Assert.Contains("The game may be running", Refused(sb, "a.mod").Message);
            Assert.Contains("The game may be running", Refused(sb).Message);
        }
        sb.Apply();
        Assert.Equal("[S]\nFov=60\n", sb.Read("mod.ini"));
    }

    // ---- 6 and 7: files that a plugin makes from others

    static string Derive(string file, string from) =>
        $$"""{ "op": "derive", "file": "{game}/{{file}}", "from": "{game}/{{from}}", "with": "testgame.support/sum" }""";

    [Fact]
    public void A_plugin_that_writes_into_what_it_is_given_changes_nothing_but_its_own_copy()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.Write("mod.sum", "stock");
        var buffer = new byte[4];
        sb.Manager.TestMakers = (_, _) => (original, source) =>
        {
            Array.Clear(original!);
            Array.Clear(source);
            buffer[0]++;
            return buffer;      // the same array every time
        };
        sb.AddMod("a.mod", "1.0.0", Ini("Fov", "90")[..^1] + "," + Derive("mod.sum", "mod.ini") + "," + Derive("mod.sum2", "mod.ini") + "]");
        sb.Write("mod.sum2", "stock");
        sb.Manager.SetEnabledIds(Sandbox.Key, ["a.mod"]);
        sb.Manager.Apply(sb.Manager.Plan(sb.Game));
        Assert.Equal("[S]\nFov=90\n", sb.Read("mod.ini"));
        Assert.Equal(Hashing.Sha256(Encoding.UTF8.GetBytes("[S]\nFov=90\n")), sb.State.Files["game:mod.ini"].DeployedSha);
        Assert.Equal(1, File.ReadAllBytes(sb.PathOf("mod.sum"))[0]);
        Assert.Equal(2, File.ReadAllBytes(sb.PathOf("mod.sum2"))[0]);
    }

    [Fact]
    public void A_plugin_that_makes_nothing_is_named()
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.Manager.TestMakers = (_, _) => (_, _) => null!;
        sb.AddMod("a.mod", "1.0.0", Ini("Fov", "90")[..^1] + "," + Derive("mod.sum", "mod.ini") + "]");
        Assert.Contains("the plugin 'testgame.support' was asked to make {game}/mod.sum and gave nothing back", Refused(sb, "a.mod").Message);
    }

    [Theory]
    [InlineData("b.sum", "z.sum")]
    [InlineData("z.sum", "b.sum")]
    public void A_file_can_be_made_from_one_that_is_itself_made(string first, string second)
    {
        using var sb = new Sandbox();
        sb.Write("mod.ini", "[S]\nFov=60\n");
        sb.Manager.TestMakers = (_, _) => (_, source) => Encoding.UTF8.GetBytes(Hashing.Sha256(source));
        sb.AddMod("a.mod", "1.0.0", Ini("Fov", "90")[..^1] + "," + Derive(second, first) + "," + Derive(first, "mod.ini") + "]");
        sb.Apply("a.mod");
        Assert.Equal(Hashing.Sha256(File.ReadAllBytes(sb.PathOf("mod.ini"))), sb.Read(first));
        Assert.Equal(Hashing.Sha256(File.ReadAllBytes(sb.PathOf(first))), sb.Read(second));
    }

    [Fact]
    public void Files_made_from_each_other_are_refused()
    {
        using var sb = new Sandbox();
        sb.Manager.TestMakers = (_, _) => (_, source) => source;
        sb.AddMod("a.mod", "1.0.0", "[" + Derive("a.sum", "b.sum") + "," + Derive("b.sum", "a.sum") + "]");
        Assert.Contains("itself made from them", Refused(sb, "a.mod").Message);
    }
    // ---- what a refused order leaves behind, and what is said when none works

    [Fact]
    public void Two_mods_that_cant_be_on_together_are_named_as_that_whatever_another_order_says()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("game.exe", [1, 2, 3, 4]);
        var stock = Hashing.Sha256([1, 2, 3, 4]);
        sb.AddMod("a.patch", "1.0.0", Patch(0, "01", "09", stock));
        sb.AddMod("b.whole", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/game.exe", "another program")));
        var problem = Refused(sb, "a.patch", "b.whole");
        Assert.Equal(ProblemKind.Conflict, problem.Kind);
        Assert.Contains("a.patch", problem.ModIds);
        Assert.Contains("b.whole", problem.ModIds);
    }

    [Fact]
    public void A_part_left_out_in_an_order_that_was_refused_is_not_on_record()
    {
        using var sb = new Sandbox();
        static byte[] Zip(params (string Name, string Text)[] entries)
        {
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, text) in entries)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
            return stream.ToArray();
        }
        var theirs = Zip(("a.txt", "the other mod's a"));
        var crc = ZipEdit.Index(theirs).Single().Crc.ToString("x8");
        sb.WriteBytes("data.zip", Zip(("a.txt", "the game's a")));
        // t.arch comes first by its id and finds the game's archive, which isn't the one it is for: its part is left out.
        // Then t.put brings the whole archive, which is refused after a change; by kind, t.put comes first and the part goes in
        sb.AddMod("t.arch", "1.0.0", $$"""[ { "op": "archive", "file": "{game}/data.zip", "replace": [ { "entry": "a.txt", "from": "a.txt", "only_if_crc": "{{crc}}" } ] } ]""",
            Sandbox.Files(("a.txt", "changed a")));
        sb.AddMod("t.put", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", new Dictionary<string, byte[]> { ["files/data.zip"] = theirs });
        var plan = sb.PlanFor("t.arch", "t.put");
        Assert.True(plan.CanApply);
        sb.Manager.Apply(plan);
        Assert.All(sb.State.Applied, mod => Assert.Empty(mod.LeftOut));
    }
}
