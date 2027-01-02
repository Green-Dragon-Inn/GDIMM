using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

/// <summary>Personal settings, files that no mod owns in a loader's folders, a game version in words, and a mod that only requires others.</summary>
public class FieldsTests
{
    const string Hotkeys = """ "multiplayer": "everyone", "settings": [ { "id": "cap", "label": "Unit cap", "type": "integer", "default": 500 }, { "id": "key", "label": "Menu key", "type": "key", "default": "F8", "personal": true } ] """;
    const string WritesBoth = """[ { "op": "ini", "file": "{game}/a.ini", "set": { "S": { "cap": "{setting.cap}", "key": "{setting.key}" } } } ]""";
    const string Loader = """ "loads_from": [ { "in": "{game}/BepInEx/plugins", "only": ["*.dll"] }, "{game}/BepInEx/patchers" ] """;
    const string LoaderFile = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";

    /// <summary>Adds a finished package that was made without "pack", which refuses min_manager 0.9.3 in a kit that is older by its number.</summary>
    static void AddFinished(Sandbox sb, string folder)
    {
        var file = Path.Combine(sb.Root, Path.GetFileName(folder) + ".gdimod");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            void Put(string name, string text)
            {
                using var data = zip.CreateEntry(name).Open();
                data.Write(Encoding.UTF8.GetBytes(text));
            }
            Put("mod.json", File.ReadAllText(Path.Combine(folder, "mod.json")));
            Put("index.json", """{ "files": {} }""");
        }
        sb.Manager.Add(file);
    }

    static Fingerprint.Reported Theirs(IReadOnlyList<AppliedMod> applied) => Fingerprint.ParseReport(Fingerprint.Report("Game", applied).Replace("\n", " "))!;

    [Fact]
    public void A_personal_setting_counts_in_the_code_of_all_mods_only()
    {
        using var sb = new Sandbox();
        AddFinished(sb, sb.ModFolder("a.mod", "1.0.0", WritesBoth, extra: Hotkeys));
        sb.Apply("a.mod");
        var before = sb.State.Applied;
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "key", "F9");
        sb.Apply("a.mod");
        var mine = sb.State.Applied;
        Assert.Contains("120", sb.Read("a.ini"));
        Assert.Equal(["key"], Assert.Single(mine).Personal);
        Assert.Equal(Fingerprint.Of(before), Fingerprint.Of(mine));
        Assert.NotEqual(Fingerprint.OfAll(before), Fingerprint.OfAll(mine));

        // as it comes out of a chat
        Assert.Equal(["key"], Assert.Single(Theirs(mine).Mods).Personal);
        Assert.Empty(Fingerprint.Compare(before, Theirs(mine)));
        Assert.Equal("a.mod: a personal setting differs, but doesn't have to be the same (yours: defaults; theirs: key=120).", Assert.Single(Fingerprint.ComparePersonal(before, Theirs(mine))));
        Assert.Empty(Fingerprint.ComparePersonal(mine, Theirs(mine)));

        // another setting still counts, and only that one is named as the reason
        sb.Manager.SetSetting(Sandbox.Key, "a.mod", "cap", "900");
        sb.Apply("a.mod");
        var other = sb.State.Applied;
        Assert.NotEqual(Fingerprint.Of(mine), Fingerprint.Of(other));
        Assert.Equal("a.mod: different settings (yours: defaults; theirs: cap=900).", Assert.Single(Fingerprint.Compare(before, Theirs(other))));
        Assert.Equal("Menu key: F9; Unit cap: 900", string.Join("; ", sb.Manager.SettingsShown(Sandbox.Key, other[0]).Split("; ").Order()));
    }

    [Fact]
    public void Pack_wants_a_manager_that_knows_personal_settings_and_none_that_decide_about_files()
    {
        using var sb = new Sandbox();
        string Refused(string install, string extra) => Assert.Throws<GdimmException>(() => Package.Open(sb.ModFolder("a.mod", "1.0.0", install, Sandbox.Files(("files/a.dll", "a")), extra))).Message;
        Assert.Contains("\"personal\" in a setting, which GDIMM has since 0.9.3. Say so: \"min_manager\": \"0.9.3\"", Refused(WritesBoth, Hotkeys + """, "min_manager": "0.9.2" """));
        Assert.Contains("must be true or false", Refused(WritesBoth, Hotkeys.Replace("\"personal\": true", "\"personal\": \"yes\"")));
        if (ModVersion.Parse(ManagerInfo.Version) < ModVersion.Parse("0.9.3")) return;      // such a mod can't be made with this kit at all

        const string when = """, "when": { "setting": { "key": "119" } } } ]""";
        Assert.Contains("the setting 'key' is \"personal\"", Refused("""[ { "op": "copy", "from": "files", "to": "{game}" """ + when, Hotkeys));
        Package.Open(sb.ModFolder("a.mod", "1.0.0", """[ { "op": "ini", "file": "{game}/a.ini", "set": { "S": { "a": "1" } } """ + when, extra: Hotkeys));
    }

    [Fact]
    public void Files_that_no_mod_brought_are_named_and_keep_the_game_from_being_called_normal()
    {
        using var sb = new Sandbox();
        sb.AddMod("loader", "1.0.0", LoaderFile, Sandbox.Files(("files/BepInEx/plugins/Mine.dll", "mine"), ("files/winhttp.dll", "loader")), Loader);
        sb.AddMod("plain", "1.0.0", LoaderFile, Sandbox.Files(("files/plain.txt", "plain")));
        Assert.Null(sb.PlanFor("loader").Loose);      // what this plan puts there isn't a stranger's
        sb.Apply("loader");
        sb.Write("BepInEx/plugins/mine.cfg", "a setting");
        Assert.Null(sb.Manager.LooseIn(sb.Game));

        sb.Write("BepInEx/plugins/sub/B.dll", "b");
        const string one = "1 file in BepInEx/plugins isn't from any mod here: sub/B.dll. The game loads it too.";
        Assert.Equal(one, sb.PlanFor("loader").Loose!.Text);
        sb.Write("BepInEx/plugins/A.dll", "a");
        sb.Write("BepInEx/patchers/p.txt", "p");
        const string three = "3 files in BepInEx/patchers and BepInEx/plugins aren't from any mod here: p.txt, A.dll and 1 more. The game loads them too.";
        var plan = sb.PlanFor("loader");
        Assert.Equal(three, Assert.Single(plan.Notes));
        Assert.True(plan.NothingToDo);
        Assert.Contains("Not in the codes: " + three, sb.Manager.Report(sb.Game));
        Assert.Equal(Fingerprint.Of(sb.State.Applied), Fingerprint.ParseReport(sb.Manager.Report(sb.Game))!.Fingerprint);

        sb.Apply();
        var said = sb.Manager.WithoutMods(sb.Game, held: false);
        Assert.Contains("isn't quite the normal game: 3 files in", said);
        Assert.Contains("The game may load them too.", said);
        Assert.Empty(sb.Manager.LeftIn(sb.Game));      // the folder they are in says nothing more
        Assert.True(sb.Exists("BepInEx/plugins/A.dll"));

        // the mod that named the folders is off the list: they are remembered
        sb.Manager.Remove(Sandbox.Key, "loader");
        sb.Restart();
        Assert.Contains("isn't quite the normal game: 3 files in", sb.Manager.WithoutMods(sb.Game, held: false));
        File.Delete(sb.PathOf("BepInEx/plugins/A.dll"));
        File.Delete(sb.PathOf("BepInEx/plugins/sub/B.dll"));
        File.Delete(sb.PathOf("BepInEx/patchers/p.txt"));
        Assert.Null(sb.Manager.LooseIn(sb.Game));
    }

    [Fact]
    public void A_file_the_player_had_there_first_is_named_again_when_the_mod_goes()
    {
        using var sb = new Sandbox();
        sb.Write("BepInEx/plugins/Same.dll", "the player's");
        sb.AddMod("loader", "1.0.0", LoaderFile, Sandbox.Files(("files/BepInEx/plugins/Same.dll", "the mod's")), Loader);
        sb.Apply("loader");
        Assert.Null(sb.Manager.LooseIn(sb.Game));
        sb.Apply();
        Assert.Equal("the player's", sb.Read("BepInEx/plugins/Same.dll"));
        Assert.Contains("Same.dll. The game may load it too.", sb.Manager.WithoutMods(sb.Game, held: false));
    }

    [Fact]
    public void Steams_own_files_arent_strangers_and_a_huge_folder_is_cut_short()
    {
        using var steam = new RevertTests.SteamBox(modFile: null);
        var dir = Path.Combine(steam.Box.Root, "src-loader");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mod.json"), """
            { "format": "gdimm-1", "id": "loader", "name": "loader", "version": "1.0.0", "game": { "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" },
              "loads_from": ["{game}/data", "{game}/Data/config"], "install": [] }
            """);
        Package.Pack(dir, Path.Combine(steam.Box.Root, "loader.gdimod"));
        steam.Manager.Add(Path.Combine(steam.Box.Root, "loader.gdimod"));
        Assert.Null(steam.Manager.LooseIn(steam.Game));
        steam.Write("Data/config/new.pak", "x");
        Assert.Equal("config/new.pak", Assert.Single(steam.Manager.LooseIn(steam.Game)!.Files).Name);      // once, though both folders hold it

        for (var i = 0; i <= LooseFiles.Most; i++) File.WriteAllText(Path.Combine(steam.Dir, "Data", $"{i}.txt"), "");
        var many = steam.Manager.LooseIn(steam.Game)!;
        Assert.True(many.More);
        Assert.StartsWith("At least ", many.Text);
    }

    [Theory]
    [InlineData("\"{game}\"", "name a file or folder inside {game}")]
    [InlineData("\"BepInEx/plugins\"", "a path starts with the folder it is in")]
    [InlineData("\"{game}/../other\"", "'.' and '..' are not allowed")]
    [InlineData("{ \"in\": \"{game}/a\", \"only\": [\"x/*.dll\"] }", "must be the name of a file")]
    [InlineData("{ \"in\": \"{game}/a\", \"onyl\": [\"*.dll\"] }", "Did you mean 'only'?")]
    [InlineData("5", "must be a folder like")]
    public void A_wrong_folder_to_load_from_is_refused(string entry, string words)
    {
        using var sb = new Sandbox();
        Assert.Contains(words, Assert.Throws<GdimmException>(() => Package.Open(sb.ModFolder("a.mod", "1.0.0", "[]", extra: $"\"loads_from\": [ {entry} ]"))).Message);
    }

    [Fact]
    public void The_games_version_in_words_is_cleaned_and_decides_nothing()
    {
        using var sb = new Sandbox();
        var plain = Package.Open(sb.ModFolder("a.mod", "1.0.0", "[]"));
        var said = Package.Open(sb.ModFolder("a.mod", "1.0.0", "[]", extra: $$""" "made_for": " 0.219.14\u202e\n (Ashlands){{new string('x', 200)}}" """));
        Assert.StartsWith("0.219.14 (Ashlands)xx", said.Manifest.MadeFor);
        Assert.Equal(101, said.Manifest.MadeFor!.Length);
        Assert.Null(plain.Manifest.MadeFor);
        Assert.Equal(plain.ContentId, said.ContentId);
    }

    [Fact]
    public void A_pack_switches_its_mods_on_and_leaves_the_one_the_player_had_on()
    {
        using var sb = new Sandbox();
        foreach (var id in new[] { "one", "two", "three" }) sb.AddMod(id + ".mod", "1.0.0", LoaderFile, Sandbox.Files(($"files/{id}.txt", id)), """ "multiplayer": "everyone" """);
        sb.AddMod("the.pack", "1.0.0", "[]", Sandbox.Files(("README.md", "what it is")), """ "requires": [ "one.mod", { "id": "two.mod", "version": "1.0.0" }, { "id": "three.mod", "version": ">=1.0 <2" } ], "docs": ["README.md"] """);
        sb.Manager.EnableWithRequirements(Sandbox.Key, "two.mod");
        Assert.Equal(["one.mod", "three.mod"], sb.Manager.EnableWithRequirements(Sandbox.Key, "the.pack").Order());
        sb.Apply([.. sb.Manager.EnabledIds(Sandbox.Key)]);
        Assert.Equal(4, sb.State.Applied.Count);
        Assert.Equal(3, sb.State.Applied.Count(a => a.Counts));      // the pack itself counts for nobody

        Assert.Equal(["one.mod", "three.mod"], sb.Manager.Disable(Sandbox.Key, "the.pack").Order());
        sb.Apply([.. sb.Manager.EnabledIds(Sandbox.Key)]);
        Assert.Equal("two.mod", Assert.Single(sb.State.Applied).Id);
        Assert.False(sb.Exists("one.txt"));
    }

    [Fact]
    public void A_pack_without_install_is_told_what_to_write()
    {
        using var sb = new Sandbox();
        var dir = sb.ModFolder("the.pack", "1.0.0", "[]", extra: """ "requires": ["one.mod"] """);
        var json = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "mod.json")))!;
        json.Remove("install");
        File.WriteAllText(Path.Combine(dir, "mod.json"), json.ToJsonString());
        Assert.Contains("A mod that only switches on the ones it requires says \"install\": []", Assert.Throws<GdimmException>(() => Package.Open(dir)).Message);
    }
}
