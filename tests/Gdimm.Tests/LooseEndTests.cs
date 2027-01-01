using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using Gdimm.Core;
using Gdimm.Plugins;
using Xunit;

namespace Gdimm.Tests;

/// <summary>What a plugin is told about a held mod, more mistakes that "pack" finds, and "Revert to the original game" after a change of prefix.</summary>
public class LooseEndTests
{
    /// <summary>Adds a mod for the pretend Steam game.</summary>
    static void Add(RevertTests.SteamBox box, string id, string install, params (string Path, string Text)[] files)
    {
        var folder = box.Box.ModFolder(id, "1.0.0", install, Sandbox.Files(files));
        var manifest = Path.Combine(folder, "mod.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Sandbox.GameJson, """{ "steam_appid": 4242, "name": "Test Game", "probe": "game.exe" }"""));
        var file = Path.Combine(box.Box.Root, id + ".gdimod");
        Package.Pack(folder, file);
        box.Manager.Add(file);
    }

    static void Apply(RevertTests.SteamBox box, params string[] ids)
    {
        box.Manager.SetEnabledIds("steam:4242", ids);
        var plan = box.Manager.Plan(box.Game);
        Assert.True(plan.CanApply, string.Join(" | ", plan.Blocking.Select(p => p.Message)));
        box.Manager.Apply(plan);
    }

    // ---- "Revert to the original game" while the mods are in another prefix

    static string NewPrefix(RevertTests.SteamBox box, string name)
    {
        var prefix = Path.Combine(box.Box.Root, name);
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", "Documents"));
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return prefix;
    }

    [Fact]
    public void Reverting_waits_until_the_game_has_the_prefix_again_that_its_mods_are_in()
    {
        if (OperatingSystem.IsWindows()) return;
        using var box = new RevertTests.SteamBox(modFile: null);
        Environment.SetEnvironmentVariable("GDIMM_PREFIX", null);
        var (p1, p2) = (NewPrefix(box, "p1"), NewPrefix(box, "p2"));
        Add(box, "a.mod", """[ { "op": "copy", "from": "files/a.ini", "to": "{documents}/Game/a.ini" }, { "op": "copy", "from": "files/a.pak", "to": "{game}/Data/a.pak" }, { "op": "dll-override", "dlls": { "msvcr71": "native" } } ]""",
            ("files/a.ini", "x"), ("files/a.pak", "modded"));
        var game = box.Game.Game;
        box.Manager.SetChosenPrefix(game, p1);
        Apply(box, "a.mod");
        box.Write("winhttp.dll", "somebody else's");
        var ini = Path.Combine(p1, "drive_c", "users", "steamuser", "Documents", "Game", "a.ini");
        Assert.True(File.Exists(ini));

        box.Manager.SetChosenPrefix(game, p2);
        var said = Assert.Single(box.Manager.Plan(box.Game).Blocking).Message;
        Assert.Contains("are in another Wine prefix: " + p1, said);
        var before = box.Snapshot();
        Assert.Equal(said, Assert.Throws<GdimmException>(() => box.Manager.LookForRevert(box.Game)).Message);
        Assert.Equal(said, Assert.Throws<GdimmException>(() => box.Manager.Revert(box.Game)).Message);
        Assert.Equal(said, Assert.Throws<GdimmException>(() => box.Manager.KeepChangedFiles(box.Game)).Message);
        Assert.Equal(before, box.Snapshot());      // with .gdimm: the records and the saved originals
        Assert.Empty(Revert.Earlier(box.Context));

        // back in the old one it does what it says
        box.Manager.SetChosenPrefix(game, p1);
        box.Manager.Revert(box.Game);
        Assert.Equal("stock a", box.Read("Data/a.pak"));
        Assert.False(File.Exists(ini));
        Assert.False(box.Has("winhttp.dll"));
        Assert.DoesNotContain("msvcr71", File.ReadAllText(Path.Combine(p1, "user.reg")));
    }

    // ---- a held mod, as a plugin is told of it

    // asked for by name: AuthorTests takes this very library for a plugin's, one that uses nothing newer than 0.6.8
    static bool Held(GameMod mod) => (bool)typeof(GameMod).GetProperty("Held")!.GetValue(mod)!;
    static string? HeldBecause(GameMod mod) => (string?)typeof(GameMod).GetProperty("HeldBecause")!.GetValue(mod);

    [Fact]
    public void A_plugin_is_told_that_a_mod_is_held_and_why()
    {
        using var box = new RevertTests.SteamBox(modFile: null);
        Add(box, "a.mod", CopyAll, ("files/Data/a.pak", "modded"), ("files/extra.dll", "extra"));
        Add(box, "b.mod", CopyAll, ("files/b.dll", "b"));
        Apply(box, "a.mod", "b.mod");
        var view = new PluginView(box.Manager, box.Context);
        Assert.All(view.Mods, m => Assert.Equal((false, null), (Held(m), HeldBecause(m))));
        Assert.False(view.HasUnappliedChanges);

        box.Appmanifest(build: "78");
        box.Write("Data/a.pak", "from the update");
        view = new PluginView(box.Manager, box.Context);
        var held = view.Mods.Single(m => m.Id == "a.mod");
        Assert.Equal((true, true, true), (Held(held), held.On, held.InGame));
        Assert.Equal(box.Manager.Held(box.Game).Single().Message, HeldBecause(held));
        Assert.StartsWith("a.mod is held. The game was updated (build 77 to 78)", HeldBecause(held));
        Assert.False(Held(view.Mods.Single(m => m.Id == "b.mod")));
        Assert.True(view.HasUnappliedChanges);      // its extra.dll is still in the game

        box.Manager.Apply(box.Manager.Plan(box.Game));
        held = view.Mods.Single(m => m.Id == "a.mod");
        Assert.Equal((true, true, false), (Held(held), held.On, held.InGame));
        Assert.NotNull(HeldBecause(held));
        Assert.False(view.HasUnappliedChanges);      // it is out, and nothing waits

        box.Manager.ApplyAnyway(box.Game, "a.mod");
        Assert.False(Held(view.Mods.Single(m => m.Id == "a.mod")));
        Assert.True(view.HasUnappliedChanges);
    }

    [Fact]
    public void Plugins_from_before_find_the_mods_record_as_it_was()
    {
        // what a compiled plugin asks for by its exact form: a parameter more would be another constructor
        Type[] parts = [typeof(string), typeof(string), typeof(string), typeof(bool), typeof(string)];
        Assert.NotNull(typeof(GameMod).GetConstructor(parts));
        Assert.NotNull(typeof(GameMod).GetMethod("Deconstruct", [.. parts.Select(p => p.MakeByRefType())]));
        var (id, _, _, on, inGame) = new GameMod("a.mod", "A", "1.0.0", true, null);
        Assert.Equal(("a.mod", true, null), (id, on, inGame));
    }

    /// <summary>A plugin's library whose code reads one thing of a mod.</summary>
    static void Library(string file, string property)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("P"), typeof(object).Assembly);
        var type = assembly.DefineDynamicModule("P").DefineType("P.Plugin", TypeAttributes.Public | TypeAttributes.Class, typeof(object), [typeof(IPlugin)]);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        var pages = type.DefineMethod("CreatePages", MethodAttributes.Public | MethodAttributes.Virtual, typeof(IReadOnlyList<IPluginPage>), [typeof(IPluginHost)]).GetILGenerator();
        pages.Emit(OpCodes.Ldnull);
        pages.Emit(OpCodes.Callvirt, typeof(GameMod).GetProperty(property)!.GetMethod!);
        pages.Emit(OpCodes.Pop);
        pages.Emit(OpCodes.Ldnull);
        pages.Emit(OpCodes.Ret);
        type.CreateType();
        assembly.Save(file);
    }

    [Fact]
    public void A_plugin_that_asks_whether_a_mod_is_held_says_which_manager_it_needs()
    {
        using var sb = new Sandbox();
        string? Error(string property, string min)
        {
            var dir = Path.Combine(sb.Root, "plugin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
                { "format": "gdimm-plugin-1", "id": "test.held", "name": "Held", "version": "1.0.0", "game": {{Sandbox.GameJson}}, "min_manager": "{{min}}", "assembly": "P.dll", "type": "P.Plugin" }
                """);
            Library(Path.Combine(dir, "P.dll"), property);
            try { PluginCode.CheckLibrary(PluginInfo.Open(dir, making: true)); return null; }
            catch (GdimmException e) { return e.Message; }
        }
        foreach (var property in new[] { "Held", "HeldBecause" })
        {
            Assert.Contains($"it uses GameMod.{property}, which GDIMM has since 0.8.5. Say so in plugin.json: \"min_manager\": \"0.8.5\"", Error(property, "0.8.0"));
            Assert.Null(Error(property, "0.8.5"));
        }
        Assert.Null(Error("InGame", "0.8.0"));
    }

    // ---- what "pack" refuses, and a finished package gets away with

    const string CopyAll = """[ { "op": "copy", "from": "files", "to": "{game}" } ]""";
    const string Settings = """
        "settings": [ { "id": "unit_cap", "type": "integer", "default": 5 }, { "id": "fog", "type": "boolean", "default": true }, { "id": "mode", "type": "choice", "default": "a", "choices": [ "a", "b" ] } ]
        """;
    static Dictionary<string, byte[]> Two => Sandbox.Files(("one/a.dll", "1"), ("one/b.dll", "1b"), ("two/a.dll", "2"), ("two/b.dll", "2b"));

    static string PackError(Sandbox sb, string install, string extra = Settings) =>
        Assert.Throws<GdimmException>(() => Package.Pack(sb.ModFolder("a.mod", "1.0.0", install, Two, extra), Path.Combine(sb.Root, "a.gdimod"))).Message;

    static Package Pack(Sandbox sb, string install, string extra = Settings, Dictionary<string, byte[]>? files = null) =>
        Package.Pack(sb.ModFolder("a.mod", "1.0.0", install, files ?? Two, extra), Path.Combine(sb.Root, Guid.NewGuid().ToString("N") + ".gdimod"));

    /// <summary>A finished package with these steps, as a manager that didn't check would have made it.</summary>
    static string Finished(Sandbox sb, string install, string extra = Settings)
    {
        var good = Pack(sb, """[ { "op": "remove", "file": "{game}/x" } ]""", extra).Location;
        using var zip = ZipFile.Open(good, ZipArchiveMode.Update);
        var entry = zip.GetEntry("mod.json")!;
        JsonObject json;
        using (var stream = entry.Open()) json = (JsonObject)JsonNode.Parse(stream)!;
        json["install"] = JsonNode.Parse(install);
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry("mod.json").Open());
        writer.Write(json.ToJsonString());
        return good;
    }

    [Theory]
    // misspelt, where a value is put in
    [InlineData("""{ "op": "ini", "file": "{game}/a.ini", "set": { "Rules": { "Cap": "{settings.unit_cap}" } } }""", "install[0].set.Rules.Cap: '{settings.unit_cap}' would stay as it is written. Did you mean '{setting.unit_cap}'?")]
    [InlineData("""{ "op": "ini", "file": "{game}/a.ini", "set": { "Rules": { "Cap": "{setting unit_cap}" } } }""", "Did you mean '{setting.unit_cap}'?")]
    [InlineData("""{ "op": "lines", "file": "{game}/a.ini", "add": [ "x", "cap={setting:unit_cpa}" ] }""", "install[0].add[1]: '{setting:unit_cpa}' would stay as it is written. Did you mean '{setting.unit_cap}'?")]
    [InlineData("""{ "op": "lines", "file": "{game}/a.ini", "add": "cap={Setting.unit_kap}" }""", "Did you mean '{setting.unit_cap}'?")]
    [InlineData("""{ "op": "archive", "file": "{game}/a.zip", "create": true, "add": [ { "entry": "a", "text": "cap = {settings.unit_cap}" } ] }""", "install[0].add[0].text: '{settings.unit_cap}' would stay")]
    // in a place where none is
    [InlineData("""{ "op": "copy", "from": "one", "to": "{game}/{setting.mode}" }""", "install[0].to: '{setting.mode}' would stay as it is written: a setting's value is only put into the values of an \"ini\" step")]
    [InlineData("""{ "op": "copy", "from": "one", "to": "{setting.mode}/x" }""", "write one step for each value, with \"when\": { \"setting\": { \"mode\"")]
    [InlineData("""{ "op": "remove", "file": "{game}/{setting:mode}.dll" }""", "install[0].file: '{setting:mode}' would stay")]
    [InlineData("""{ "op": "ini", "file": "{game}/a.ini", "set": { "Rules": { "Cap{setting.mode}": "1" } } }""", "install[0].set.Rules.Cap{setting.mode}: '{setting.mode}' would stay")]
    [InlineData("""{ "op": "ini", "file": "{game}/a.ini", "set": { "{setting.mode}": { "Cap": "1" } } }""", "install[0].set.{setting.mode}: ")]
    [InlineData("""{ "op": "lines", "file": "{game}/a.ini", "section": "{setting.mode}", "add": "x" }""", "install[0].section: ")]
    [InlineData("""{ "op": "archive", "file": "{game}/a.zip", "create": true, "add": [ { "entry": "{setting.mode}.lua", "text": "x" } ] }""", "install[0].add[0].entry: ")]
    public void A_setting_that_would_stay_as_it_is_written_is_refused(string step, string says)
    {
        using var sb = new Sandbox();
        Assert.Contains(says, PackError(sb, $"[ {step} ]"));
        Assert.Equal(1, PackError(sb, $"[ {step} ]").Split("\n  ").Length - 1);      // one mistake is said once
        // in a finished package it is read as it always was. (Two of these were never a path.)
        if (!step.Contains("\"{setting.mode}/x\"") && !step.Contains("{setting:mode}")) sb.Manager.Add(Finished(sb, $"[ {step} ]"));
    }

    [Fact]
    public void A_setting_the_mod_does_not_have_is_named_with_the_nearest_one()
    {
        using var sb = new Sandbox();
        const string ini = """[ { "op": "ini", "file": "{game}/a.ini", "set": { "Rules": { "Cap": "{setting.unit_kap}" } } } ]""";
        Assert.Contains("install[0].set.Rules.Cap: there is no setting 'unit_kap'. Did you mean 'unit_cap'?", PackError(sb, ini));
        Assert.Contains("there is no setting 'unit_kap'. The mod has no \"settings\".", PackError(sb, ini, ""));
        Assert.Contains("install[0].when.setting: there is no setting 'Fog'. Did you mean 'fog'?", PackError(sb, """[ { "op": "copy", "from": "one", "to": "{game}", "when": { "setting": { "Fog": true } } } ]"""));
        Assert.Contains("after_install: '{setting.mode}' would stay", PackError(sb, """[ { "op": "copy", "from": "one", "to": "{game}" } ]""", Settings + """, "after_install": "Press {setting.mode}." """));
    }

    [Fact]
    public void Braces_that_are_something_else_are_left_alone()
    {
        using var sb = new Sandbox();
        var package = Pack(sb, """
            [ { "op": "ini", "file": "{game}/a.ini", "set": { "A": { "Path": "{0}/{name}/{settings}", "Cap": "{setting.unit_cap}" } } },
              { "op": "archive", "file": "{game}/a.zip", "create": true, "add": [ { "entry": "a.lua", "text": "local t = {settings.window} -- {setting.mode} {setting.fog}" } ] } ]
            """, Settings + """, "description": "Now with {setting.x} in lines." """);
        Assert.DoesNotContain(package.Unused(), n => n.Contains("setting"));
    }

    [Theory]
    [InlineData("{gamedir}/a.dll", "{game}")]
    [InlineData("{Game}/a.dll", "{game}")]
    [InlineData("{game_dir}/a.dll", "{game}")]
    [InlineData("{docs}/a.dll", "{documents}")]
    [InlineData("{MyDocuments}/a.dll", "{documents}")]
    [InlineData("{localapdata}/a.dll", "{localappdata}")]
    [InlineData("{steam}/a.dll", null)]
    public void A_folder_that_does_not_exist_is_refused_with_the_nearest_one(string to, string? nearest)
    {
        using var sb = new Sandbox();
        var said = PackError(sb, $$"""[ { "op": "copy", "from": "one/a.dll", "to": "{{to}}" } ]""");
        Assert.Contains($"install[0].to: '{to}': unknown folder {to[..to.IndexOf('/')]}{(nearest is null ? "" : $". Did you mean {nearest}?")} (known: {{game}}, {{documents}}", said);
    }

    static string CopyTwo(string first = "", string second = "") =>
        $$"""[ { "op": "copy", "from": "one", "to": "{game}"{{(first.Length > 0 ? ", \"when\": " + first : "")}} }, { "op": "copy", "from": "two", "to": "{game}"{{(second.Length > 0 ? ", \"when\": " + second : "")}} } ]""";

    [Theory]
    [InlineData("", "")]
    [InlineData("""{ "setting": { "fog": true } }""", "")]      // the first is never the one that is there
    [InlineData("""{ "setting": { "fog": true } }""", """{ "setting": { "fog": true } }""")]
    [InlineData("""{ "setting": { "fog": true } }""", """{ "setting": { "mode": "b" } }""")]      // with both, one is lost
    [InlineData("""{ "platform": ["windows", "proton"] }""", """{ "platform": ["proton", "linux"] }""")]
    public void Two_steps_of_one_mod_that_put_different_files_in_one_place_are_refused(string first, string second)
    {
        using var sb = new Sandbox();
        Assert.Contains("'one/a.dll' and 'two/a.dll' are different files, and both are copied to {game}/a.dll (and so it is with 1 more of these two steps' files). Only the later one would be there", PackError(sb, CopyTwo(first, second)));
        // finished, the later one is there, as before
        sb.Manager.Add(Finished(sb, CopyTwo(first, second)));
        if (first.Length > 0) return;
        sb.Apply("a.mod");
        Assert.Equal("2", sb.Read("a.dll"));
    }

    [Theory]
    [InlineData("""{ "platform": ["windows"] }""", """{ "platform": ["proton", "linux"] }""")]
    [InlineData("""{ "setting": { "mode": "a" } }""", """{ "setting": { "mode": "b" } }""")]
    [InlineData("", """{ "setting": { "mode": "b" } }""")]      // this file, but another one when …
    [InlineData("""{ "setting": { "fog": true } }""", """{ "platform": ["windows"], "setting": { "fog": true } }""")]
    public void Steps_that_are_told_apart_can_name_one_place(string first, string second)
    {
        using var sb = new Sandbox();
        Assert.Equal(2, Pack(sb, CopyTwo(first, second)).Manifest.Install.Count);
    }

    [Fact]
    public void The_same_file_twice_is_no_mistake()
    {
        using var sb = new Sandbox();
        Pack(sb, CopyTwo(), files: Sandbox.Files(("one/a.dll", "1"), ("two/a.dll", "1")));
    }

    // ---- what "pack" only notes

    [Fact]
    public void A_setting_and_files_that_nothing_uses_are_noted_and_the_mod_is_packed()
    {
        using var sb = new Sandbox();
        var package = Pack(sb, """[ { "op": "copy", "from": "one/a.dll", "to": "{game}/a.dll", "when": { "setting": { "fog": true } } } ]""", Settings + """, "docs": [ "README.md" ] """,
            Sandbox.Files(("one/a.dll", "1"), ("README.md", "# Hi"), ("LICENSE", "MIT"), ("files/THIRD-PARTY-NOTICES.txt", "x"), (".notes", "x"), ("z1", "1"), ("z2", "2"), ("z3", "3"), ("z4", "4")));
        Assert.Equal(
        [
            "no step uses the settings 'unit_cap', 'mode': the player can change them and nothing happens. Write {setting.unit_cap} into a step, ask for it in a \"when\", or take them out.",
            "no step uses 4 files of the package: z1, z2, z3, …. Name them in a step or in \"docs\", or leave them out.",
        ], package.Unused());
        Assert.StartsWith("no step uses a file of the package: x.txt. Name it", Assert.Single(Pack(sb, CopyAll, "", Sandbox.Files(("files/a.dll", "1"), ("x.txt", "x"))).Unused()));
        Assert.Empty(Pack(sb, CopyAll, "", Sandbox.Files(("files/a.dll", "1"))).Unused());
        sb.Manager.Add(package.Location);
        Assert.Empty(sb.Manager.LibraryProblems);
    }

    [Fact]
    public void Revert_waits_while_another_manager_is_applying()
    {
        using var sb = new Sandbox();
        sb.Write("a.txt", "the game's");
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.txt", "the mod's")));
        sb.Apply("a.mod");
        // an Apply holds its journal open for as long as it runs
        var journal = Path.Combine(sb.GameDir, ".gdimm", "journal.jsonl");
        using (new FileStream(journal, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.Contains("is applying mods", Assert.Throws<GdimmException>(() => sb.Manager.LookForRevert(sb.Game)).Message);
        File.Delete(journal);
        Assert.True(File.Exists(Path.Combine(sb.GameDir, ".gdimm", "state.json")));
    }

    [Fact]
    public void Braces_in_a_files_own_text_that_name_no_setting_of_the_mod_are_not_a_mistake()
    {
        using var sb = new Sandbox();
        // Lua's own table, an ini value in braces, and a file name the player is told about
        Pack(sb, """
            [ { "op": "lines", "file": "{game}/a.lua", "add": ["local t = { settings.width }", "x = {settings.width}"] },
              { "op": "ini", "file": "{game}/a.ini", "set": { "A": { "V": "{setting: 5}" } } } ]
            """, Settings + """, "after_install": "Your choices are in {settings.ini}." """);
    }

    [Fact]
    public void A_plugin_can_ask_whether_mods_are_in_another_games_folder()
    {
        using var sb = new Sandbox();
        Assert.False(GameState.HasFilesIn(sb.GameDir));
        Assert.False(GameState.HasFilesIn(Path.Combine(sb.Root, "no such folder")));
        sb.AddMod("a.mod", "1.0.0", """[ { "op": "copy", "from": "files", "to": "{game}" } ]""", Sandbox.Files(("files/a.txt", "a")));
        sb.Apply("a.mod");
        Assert.True(GameState.HasFilesIn(sb.GameDir));
        sb.Apply();
        Assert.False(GameState.HasFilesIn(sb.GameDir));
        // records that can't be read: not known, which a plugin takes for yes
        Directory.CreateDirectory(sb.PathOf(".gdimm"));
        File.WriteAllText(sb.PathOf(".gdimm/state.json"), "{ not json");
        Assert.Null(GameState.HasFilesIn(sb.GameDir));
    }
}
