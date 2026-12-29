using System.IO.Compression;
using System.Text;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>The "archive" step (entries inside a zip of the game) and the "derive" step (a file made from another by a plugin).</summary>
public class ArchiveTests
{
    static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open());
                writer.Write(text);
            }
        return stream.ToArray();
    }

    static Dictionary<string, string> Unzip(byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data));
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    static byte[] Deflated(string text)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(Encoding.UTF8.GetBytes(text));
        return output.ToArray();
    }

    static string Replace(string entry, string from, string more = "") =>
        $$"""[ { "op": "archive", "file": "{game}/data/scripts.scd", "replace": [ { "entry": "{{entry.Replace("\\", "\\\\")}}", "from": "{{from}}"{{more}} } ] } ]""";

    [Fact]
    public void An_archive_is_rebuilt_with_the_new_entry_and_everything_else_byte_for_byte()
    {
        var stock = Zip(("lua/a.lua", "a = 1"), ("lua/b.lua", "b = 2"), ("lua/c.lua", "c = 3"));
        var built = ZipEdit.Build(stock, new Dictionary<string, ZipEdit.NewEntry> { ["lua/b.lua"] = ZipEdit.FromPlain("lua/b.lua", "b = 22"u8.ToArray()) }, [ZipEdit.FromPlain("lua/new.lua", "n = 4"u8.ToArray())]);
        Assert.Equal(new Dictionary<string, string> { ["lua/a.lua"] = "a = 1", ["lua/b.lua"] = "b = 22", ["lua/c.lua"] = "c = 3", ["lua/new.lua"] = "n = 4" }, Unzip(built));
        // nothing replaced: the very same file again
        Assert.Equal(stock, ZipEdit.Build(stock, new Dictionary<string, ZipEdit.NewEntry>(), []));
        // and the same input always gives the same archive
        Assert.Equal(built, ZipEdit.Build(stock, new Dictionary<string, ZipEdit.NewEntry> { ["lua/b.lua"] = ZipEdit.FromPlain("lua/b.lua", "b = 22"u8.ToArray()) }, [ZipEdit.FromPlain("lua/new.lua", "n = 4"u8.ToArray())]));
    }

    [Fact]
    public void A_large_file_goes_in_as_several_stored_blocks_and_comes_out_whole()
    {
        var big = new byte[200_000];
        new Random(7).NextBytes(big);
        var built = ZipEdit.Build(null, new Dictionary<string, ZipEdit.NewEntry>(), [ZipEdit.FromPlain("big.bin", big), ZipEdit.FromPlain("empty.txt", [])]);
        using var zip = new ZipArchive(new MemoryStream(built));
        using var read = new MemoryStream();
        zip.GetEntry("big.bin")!.Open().CopyTo(read);
        Assert.Equal(big, read.ToArray());
        Assert.Equal(0, zip.GetEntry("empty.txt")!.Length);
    }

    [Fact]
    public void Two_mods_change_different_entries_of_one_archive_and_all_off_brings_the_original_back()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("data/scripts.scd", Zip(("lua\\a.lua", "a = 1"), ("lua\\b.lua", "b = 2"), ("lua\\c.lua", "c = 3")));
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", Replace("lua\\a.lua", "new/a.lua"), Sandbox.Files(("new/a.lua", "a = 100")));
        // the other mod names the entry with the other slash and in capitals, and brings it already compressed
        sb.AddMod("b.mod", "1.0.0", Replace("LUA/B.lua", "new/b.deflate", ", \"packed\": \"deflate\""), new Dictionary<string, byte[]> { ["new/b.deflate"] = Deflated("b = 200") });

        sb.Apply("a.mod", "b.mod");
        Assert.Equal(new Dictionary<string, string> { ["lua\\a.lua"] = "a = 100", ["lua\\b.lua"] = "b = 200", ["lua\\c.lua"] = "c = 3" }, Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd"))));
        Assert.Equal(["a.mod", "b.mod"], sb.State.Files["game:data/scripts.scd"].Owners);

        sb.Apply("b.mod");
        Assert.Equal("a = 1", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua\\a.lua"]);
        Assert.Equal("b = 200", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua\\b.lua"]);

        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void The_same_entry_from_two_mods_is_a_conflict_unless_it_is_the_same_or_one_says_it_contains_the_other()
    {
        using var sb = new Sandbox();
        sb.WriteBytes("data/scripts.scd", Zip(("lua/a.lua", "a = 1")));
        sb.AddMod("a.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua"), Sandbox.Files(("new/a.lua", "from a")));
        sb.AddMod("b.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua"), Sandbox.Files(("new/a.lua", "from b")));
        sb.AddMod("same.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua"), Sandbox.Files(("new/a.lua", "from a")));
        // z.mod comes last in the order mods are put in, c.mod first: the one that says "overrides" wins either way
        sb.AddMod("z.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua", ", \"overrides\": [\"a.mod\"]"), Sandbox.Files(("new/a.lua", "from z, with a's changes")));
        sb.AddMod("0.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua", ", \"overrides\": [\"a.mod\"]"), Sandbox.Files(("new/a.lua", "from 0, with a's changes")));

        var plan = sb.PlanFor("a.mod", "b.mod");
        Assert.False(plan.CanApply);
        var problem = Assert.Single(plan.Blocking);
        Assert.Contains("both replace the same files", problem.Message);
        Assert.Contains("lua/a.lua", Assert.Single(problem.Files!));

        sb.Apply("a.mod", "same.mod");
        Assert.Equal("from a", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua/a.lua"]);
        sb.Apply("a.mod", "z.mod");
        Assert.Equal("from z, with a's changes", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua/a.lua"]);
        sb.Apply("0.mod", "a.mod");
        Assert.Equal("from 0, with a's changes", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua/a.lua"]);
        sb.Apply("a.mod");
        Assert.Equal("from a", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua/a.lua"]);
    }

    [Fact]
    public void An_entry_made_for_another_version_of_the_original_is_left_out_and_a_missing_one_refuses_the_mod()
    {
        using var sb = new Sandbox();
        var stock = Zip(("lua/a.lua", "a = 1"));
        sb.WriteBytes("data/scripts.scd", stock);
        var crc = ZipEdit.Index(stock)[0].Crc;
        sb.AddMod("fits.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua", $", \"only_if_crc\": \"{crc:x8}\""), Sandbox.Files(("new/a.lua", "changed")));
        sb.AddMod("other.mod", "1.0.0", Replace("lua/a.lua", "new/a.lua", ", \"only_if_crc\": \"0badf00d\""), Sandbox.Files(("new/a.lua", "for another version")));
        sb.AddMod("gone.mod", "1.0.0", Replace("lua/nothere.lua", "new/a.lua"), Sandbox.Files(("new/a.lua", "x")));

        var plan = sb.Apply("other.mod");
        Assert.Contains(plan.Notes, n => n.Contains("left out"));
        Assert.Equal(stock, File.ReadAllBytes(sb.PathOf("data/scripts.scd")));
        sb.Apply("fits.mod");
        Assert.Equal("changed", Unzip(File.ReadAllBytes(sb.PathOf("data/scripts.scd")))["lua/a.lua"]);
        Assert.Contains("has no such entry", Assert.Single(sb.PlanFor("gone.mod").Blocking).Message);
    }

    [Fact]
    public void An_archive_made_from_nothing_carries_the_mods_settings_and_follows_them()
    {
        using var sb = new Sandbox();
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", """
            [ { "op": "archive", "file": "{game}/data/zz_settings_a.scd", "create": true,
                "add": [ { "entry": "lua/settings/a.lua", "text": "unit_cap = {setting.unit_cap}\nmode = '{setting.mode}'\nfog = {setting.fog}\n" } ] } ]
            """, extra: """
            "settings": [ { "id": "unit_cap", "label": "Unit cap", "type": "integer", "default": 500, "min": 1, "max": 9000 },
                          { "id": "mode", "label": "Mode", "type": "choice", "default": "all", "choices": [ { "value": "all", "label": "All" }, { "value": "any", "label": "Any" } ] },
                          { "id": "fog", "label": "Fog", "type": "boolean", "default": true, "true": "true", "false": "false" } ]
            """);
        sb.Apply("a.mod");
        Assert.Equal("unit_cap = 500\nmode = 'all'\nfog = true\n", Unzip(File.ReadAllBytes(sb.PathOf("data/zz_settings_a.scd")))["lua/settings/a.lua"]);
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "unit_cap", "2500");
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "fog", "false");
        sb.Apply("a.mod");
        Assert.Equal("unit_cap = 2500\nmode = 'all'\nfog = false\n", Unzip(File.ReadAllBytes(sb.PathOf("data/zz_settings_a.scd")))["lua/settings/a.lua"]);
        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    const string Stamped = """
        [ { "op": "archive", "file": "{game}/data/scripts.scd", "replace": [ { "entry": "lua/a.lua", "from": "new/a.lua" } ] },
          { "op": "derive", "file": "{game}/data/scripts.scd.sum", "from": "{game}/data/scripts.scd", "with": "testgame.support/sum" } ]
        """;

    /// <summary>A stand-in for a plugin: the "stamp" is the original stamp's first word and the archive's hash.</summary>
    static FileMaker? Sum(string plugin, string name) =>
        plugin == "testgame.support" && name == "sum" ? (original, source) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original!).Split(' ')[0] + " " + Hashing.Sha256(source)) : null;

    [Fact]
    public void A_file_made_from_another_follows_it_and_goes_back_with_it()
    {
        using var sb = new Sandbox();
        sb.Manager.TestMakers = Sum;
        var stock = Zip(("lua/a.lua", "a = 1"), ("lua/b.lua", "b = 2"));
        sb.WriteBytes("data/scripts.scd", stock);
        sb.Write("data/scripts.scd.sum", "seed " + Hashing.Sha256(stock));
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", Stamped, Sandbox.Files(("new/a.lua", "from a")));
        sb.AddMod("b.mod", "1.0.0", Stamped.Replace("lua/a.lua", "lua/b.lua"), Sandbox.Files(("new/a.lua", "from b")));

        sb.Apply("a.mod");
        var one = sb.Read("data/scripts.scd.sum");
        Assert.Equal("seed " + Hashing.Sha256(File.ReadAllBytes(sb.PathOf("data/scripts.scd"))), one);

        // a second mod changes the archive too: the stamp is for both together, and is made once
        sb.Apply("a.mod", "b.mod");
        Assert.Equal("seed " + Hashing.Sha256(File.ReadAllBytes(sb.PathOf("data/scripts.scd"))), sb.Read("data/scripts.scd.sum"));
        Assert.NotEqual(one, sb.Read("data/scripts.scd.sum"));
        Assert.Equal(["a.mod", "b.mod"], sb.State.Files["game:data/scripts.scd.sum"].Owners);

        sb.Apply();
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void Without_the_plugin_a_mod_that_needs_it_is_refused_and_says_which()
    {
        using var sb = new Sandbox();
        var stock = Zip(("lua/a.lua", "a = 1"));
        sb.WriteBytes("data/scripts.scd", stock);
        sb.Write("data/scripts.scd.sum", "seed x");
        var before = sb.Snapshot();
        sb.AddMod("a.mod", "1.0.0", Stamped, Sandbox.Files(("new/a.lua", "from a")));
        var plan = sb.PlanFor("a.mod");
        Assert.False(plan.CanApply);
        Assert.Contains("needs the plugin 'testgame.support'", Assert.Single(plan.Blocking).Message);
        Assert.Equal(before, sb.Snapshot());
    }

    [Fact]
    public void The_steps_are_checked_when_the_mod_is_read()
    {
        string Problems(string install)
        {
            using var sb = new Sandbox();
            return Assert.Throws<GdimmException>(() => Package.Open(sb.ModFolder("a.mod", "1.0.0", install, Sandbox.Files(("new/a.lua", "x"))))).Message;
        }
        Assert.Contains("not in the package", Problems(Replace("lua/a.lua", "new/missing.lua")));
        Assert.Contains("needs \\\"replace\\\" or \\\"add\\\"".Replace("\\", ""), Problems("""[ { "op": "archive", "file": "{game}/a.scd" } ]"""));
        Assert.Contains("named twice", Problems("""[ { "op": "archive", "file": "{game}/a.scd", "replace": [ { "entry": "A/b", "from": "new/a.lua" }, { "entry": "a\\b", "from": "new/a.lua" } ] } ]"""));
        Assert.Contains("plugin.id/name", Problems("""[ { "op": "derive", "file": "{game}/a.sum", "from": "{game}/a.scd", "with": "sum" } ]"""));
        Assert.Contains("there is no setting 'nope'", Problems("""[ { "op": "archive", "file": "{game}/a.scd", "create": true, "add": [ { "entry": "a.lua", "text": "x = {setting.nope}" } ] } ]"""));
    }
}
