# Plugins

A mod is a list of file changes. A **plugin** is for the tools that aren't: reading a game's saves,
trading codes between players, starting the game in a special way. It adds pages to one game in the
manager, comes as one `.gdiplugin` file, and is added like a mod.

A plugin is a program. The manager loads it and it can do whatever the player can do on that PC.
That is the difference from mods, on purpose, and the manager says so once when a plugin is added.
There is no sandbox and no signing: this is for tools we make for each other.

`plugins/ats-convoy/` is a complete one (the ATS convoy launcher), and the example to copy from.

## What a plugin is made of

```
myplugin/
  plugin.json            what it is, and which class to load
  MyPlugin.csproj        a .NET class library
  Plugin.cs
```

```jsonc
{
  "format": "gdimm-plugin-1",
  "id": "ats.convoy",                  // like a mod's id; can never change once friends have it
  "name": "ATS Convoy",
  "version": "0.1.0",                  // the same rules as for mods
  "authors": ["NorthernCalamari"],
  "description": "One or two sentences for the Settings page.",
  "game": { "steam_appid": 270880, "name": "American Truck Simulator",
            "probe": ["bin/linux_x64/amtrucks", "bin/win_x64/amtrucks.exe"],
            "icon": "art/icon.png", "banner": "art/banner.jpg" },     // optional, as for mods; so is "look_in", for a game that isn't on Steam
  "assembly": "AtsConvoyPlugin.dll",   // the library to load
  "type": "AtsConvoyPlugin.Plugin",    // the class in it that is the plugin
  "min_manager": "0.2",
  "updates": "https://…/feed.json"     // optional, as for mods
}
```

The project needs one reference, to the plugin API, which the manager brings itself. The API is built
for .NET 8, so a plugin can be built with the .NET 8, 9 or 10 SDK (`net8.0`, `net9.0` or `net10.0`
as its `TargetFramework`); it runs in the manager all the same:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="…/GDIMM/src/Gdimm.Plugin.Api/Gdimm.Plugin.Api.csproj" Private="false" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

A plugin may use anything in .NET. Other libraries it needs go into the package next to its own
`.dll`. It doesn't reference the manager, or the window toolkit the manager is made with.

## Writing one

The plugin describes what is on its page; the manager draws it. So every plugin looks like the rest
of the manager, in light and dark, and none of them has to know how the window is made.

```csharp
using Gdimm.Plugins;

public sealed class Plugin : IPlugin
{
    public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new CounterPage(host)];
}

sealed class CounterPage(IPluginHost host) : IPluginPage
{
    int _count;
    string _name = "";

    public string Title => "Counter";          // its name under the game, in the list on the left

    public View Build() => new View().Add(
        new Section("A counter", "The caption under the heading.").Add(
            new Text($"Hello {_name}, you pressed {_count} times.", _count > 5 ? Tone.Warn : Tone.Normal),
            new TextInput("name", _name, text => { _name = text; host.Refresh(); }) { Label = "Your name", Width = 200 },
            new Row(
                new Button("Press", () => { _count++; host.Refresh(); }) { Accent = true },
                new Button("Where is the game?", () => host.Say(host.Game.GameDir)))));
}
```

- **Keep the state in the plugin and describe it in `Build()`.** After a change, call
  `host.Refresh()`: the manager calls `Build()` again and brings the page up to date where it stands.
  The box the player is typing in stays the same box, with its cursor.
- **Give every input an id that stays the same** between builds (`"name"` above).
- **What it can show**: `Text` (with a tone: normal, caption, good, warn, problem), `TextInput` (one
  line or several), `NumberInput`, `Toggle`, `Choice` (a drop-down, or a list with `AsList`),
  `Button`, `Row` (things side by side), `Table`. Sections give the page its headings.
- **What the manager does for it** (`IPluginHost`): the game's folder, system and Wine prefix
  (`Game`); a folder for its own settings (`DataDir`); a line to the player (`Say`, with
  `problem: true` for what went wrong); the clipboard; a folder picker; a yes/no question
  (`Confirm`); a small window over the manager (`ShowDialog`, which is drawn and refreshed like a
  page).
- **Work that takes a while** goes into a button with an `async` handler: the button is greyed until
  it is done, and what it throws is shown to the player. From a background task or a timer, use
  `host.Post(…)` to get back to the window.
- An exception in a handler or in `Build()` is shown on the page. It doesn't take the manager down.
  The player reads its message; the whole of it, with the stack, is in `errors.log` in the manager's
  folder under the plugin's id and version (the same error once per start). That goes for everything a
  plugin throws, in `Make`, `Plan` and `Build` too, also from `gdimm-cli`. Ask a player for that file.

`src/Gdimm.Plugin.Api/Api.cs` is the whole API, with a comment on everything.

## Starting the game

Since 0.6.8. A page that has a Play button starts the game with the host, not with .NET's own
`Process.Start`:

```csharp
new Button("Play", () =>
{
    try
    {
        host.Start("Play Game.exe", ["-windowed"]);      // a path from the game's folder; arguments one by one
        host.Say("Started.");
    }
    catch (Exception e) { host.Say(e.Message, problem: true); }
})
```

On Windows that starts the program. On Linux a Windows program can't simply be started: it runs
inside Wine, or inside Proton, in the prefix this game uses, and the manager knows which that is. So
a plugin that was written and tried on Windows starts the game on Linux too. `Process.Start` with
`UseShellExecute = true` doesn't: there it asks the desktop to open the .exe, and the player reads
“For security reasons, launching executables is not allowed in this context”.

- The program is an .exe or a .bat. Its folder is the working directory.
- A third argument takes environment variables for it (`new Dictionary<string, string> { ["GAME_ROOM"] = "7" }`).
- It returns the `Process`, for a page that wants to say when the game has ended.
- It throws with a sentence for the player when it can't be done: the file isn't there, Wine isn't
  installed, or the player hasn't chosen the game's Wine prefix yet. Show the message as it is.
- A plugin that uses it says `"min_manager": "0.6.8"` in its plugin.json.
- On Windows, a program that is set to run as administrator is started through Windows itself, which
  asks the player. It can't be given environment variables then: with a third argument the call
  throws and says what to switch off.

Read `host.Game` when it is needed and don't keep its values from the constructor: the player can
choose another game folder or Wine prefix while the page is open, and from 0.6.9 on `host.Game` and
`host.Start` are about the game as it is known now.

A plugin that needs more than this on Linux (its own choice of Proton, its own Wine settings) reads
`host.Game.Platform` (`"proton"` for a Windows game on Linux) and `host.Game.PrefixDir`, and builds
its own command.

## What the host knows about the game

Since 0.8.0 (`Held` since 0.8.5): a plugin that uses any of these says `"min_manager": "0.8.0"` in its plugin.json. Don't
read the manager's own files (`.gdimm/state.json`) for this; they change without notice.

**The mods.** `host.Mods` is every mod of the game with its `Id`, `Name`, `Version` (the one in use in
the list), `On` (switched on), `InGame` and `VersionInGame`. `host.HasUnappliedChanges` says that the
game isn't what the list says: Apply has something to do, or can't be done as things are.

```csharp
public View Build()
{
    var ready = !host.HasUnappliedChanges;
    var maps = host.Mods.FirstOrDefault(m => m.Id == "mygame.maps");
    return new View().Add(new Section("Play").Add(
        new Text(!ready ? "Apply your mods first." : maps is { InGame: true } ? $"With the maps {maps.VersionInGame}." : "Without the maps.", ready ? Tone.Normal : Tone.Warn),
        new Button("Play", Play) { Accent = true, Enabled = ready }));
}
```

**A mod that is held** (since 0.8.5: `"min_manager": "0.8.5"`). After a game update changed a file that a mod
replaces, the mod is switched on and kept out of the game until the player says “apply anyway”. `Held` says
that, and `HeldBecause` is the text the manager shows for it, with the mod's name.

```csharp
foreach (var mod in host.Mods.Where(m => m.Held))
    section.Add(new Text(mod.HeldBecause!, Tone.Warn));
```

A held mod is no reason for `HasUnappliedChanges`: nothing waits for Apply just because a mod is held. It is `true`
only while files of the held mod are still in the game, because Apply takes those out (`InGame` says so, too).
So a page that needs a certain mod asks for `InGame`, not for `On`.

`HasUnappliedChanges` compares the game's files with the list. Ask it in `Build()` or in a button, and not
from a timer that ticks many times a second. It is `true` while mods are being applied.

**The fingerprints.** `host.Fingerprint` (all mods) and `host.MultiplayerFingerprint`, as the window
shows them: of what is in the game now, `VANILLA` with no mods.

```csharp
host.SetClipboard($"Join me, my mods are {host.MultiplayerFingerprint}");
```

**Paths.** `host.PathOf` gives the whole path of something in the game's folder. On Linux that is in the
spelling it has on disk, which may have other capitals than the one a Windows program uses.
`host.FolderOf` gives the player's folders as the game sees them: `"documents"`, `"appdata"`,
`"localappdata"`, `"locallow"`. For a Windows game on Linux they are inside its Wine prefix, and `null`
when it has none yet.

```csharp
var options = host.PathOf("data/options.ini");         // …/My Game/Data/Options.INI
if (host.FolderOf("documents") is { } documents) saves = Path.Combine(documents, "My Games", "Saves");
else host.Say("Start the game once first, so that it has its folders.", problem: true);
```

**Steam's number** of the game is `host.SteamAppId`, `null` for a game that has none.

**Another game's folder** (since 0.8.9, `"min_manager": "0.8.9"`). A plugin for an expansion that also changes
the main game's files has to know whether mods are in that folder too, and `host.Mods` is only about the
page's own game:

```csharp
if (host.HasModsIn(mainGameFolder) != false)        // true: mods are in it. null: its records can't be read, which is best taken for yes
    return "Switch the main game's mods off first.";
```

Don't read the manager's `.gdimm` folder yourself: what is in it changes without notice.

**A line in the log.** `host.Log` writes into the manager's `errors.log`, with the time and the plugin's
name and version: for what the player needn't read, and you may have to.

```csharp
catch (HttpRequestException e) { host.Say("The lobby can't be reached.", problem: true); host.Log(e.ToString()); }
```

Like `host.Game`, all of these are about the game as it is when they are asked: don't keep the answers.

## Building and handing it out

```
dotnet build MyPlugin.csproj -c Release -o out
mkdir dist && cp out/MyPlugin.dll plugin.json dist/
gdimm-cli pack dist                    # a test build:  "My Plugin 0.1.0-dev.1a2b3c4d.gdiplugin"
gdimm-cli pack dist --release          # the file for friends
gdimm-cli inspect "My Plugin 0.1.0.gdiplugin"
```

`pack` refuses a plugin.json with a key it doesn't know, a `type` that isn't a plugin in the `assembly`,
and a `min_manager` that is older than what the plugin uses (`host.Start`, `IFileBuilder`, what came
with 0.8.0, `Held` from 0.8.5). It reads the library for that and doesn't run it.

`plugins/ats-convoy/build.sh` does exactly this. The version rules are the same as for mods: a test
build is labelled, and a released version number can't be used again for other contents.

**Sign your plugin** (`gdimm-cli keygen` once, then `pack dist --release --sign`). A plugin is a program that runs on
every player's PC, and without a signature whoever takes over the place you publish it at can run theirs there
as your next version. PACKAGING.md, "Signing your releases", has the rest.

A friend adds the file like a mod (drops it on the window, or `gdimm-cli add`). The plugin's game then
has its pages under it in the list on the left. A new plugin works at once. So does a newer version
of one that is running: the manager starts it afresh in the old one's place, without being started
again itself. Its pages are made again, so what was typed into them is gone. Plugins are listed, and
removed, under Settings.

When the old one is in the middle of something at that moment (a button of its is still working, a
window of its is open), it is left alone: its page then has a yellow note with a "Reload plugin"
button, its entry in the list a yellow sign, and the line at the bottom says so, until the player
reloads it. The same shows when the plugin's files were changed behind the manager's back, which is
what a plugin's maker does all day: build into the plugins folder, "Refresh games", "Reload plugin".

**If your plugin keeps something going** (a timer, a thread, a file it holds open), let its class or
a page implement `IDisposable`. `Dispose` is called on the old one when a newer one takes its place.
Without it the old one's timer just keeps firing into nothing until the manager is closed.

## Making a file for the manager

Some games keep a second file next to one of their own that has to match it: Supreme Commander 2
checks `lua.scd` against `lua.scd.enc` and says "mod detected" when they don't fit. A mod can replace
entries in the archive with a step, but how the stamp is made is that game's own, so a plugin does it.

The plugin's class implements `IFileMaker` next to `IPlugin`:

```csharp
public sealed class Plugin : IPlugin, IFileMaker
{
    public IReadOnlyList<string> Makes { get; } = ["enc"];
    public byte[] Make(string name, byte[]? original, byte[] source) => EncStamp.Make(original, source);
    public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [];      // pages are optional
}
```

and a mod asks for it:

```json
{ "op": "derive", "file": "{game}/gamedata/lua.scd.enc", "from": "{game}/gamedata/lua.scd", "with": "supcom2.support/enc" }
```

- `original` is the file as the game itself has it (null when it has none), `source` is the other
  file with every mod's changes in it. The result is what the manager writes; the manager keeps the
  original and puts it back, as for any file.
- `Make` runs whenever the manager works out what Apply would do, in the window and in `gdimm-cli`
  where there is no window. It must only compute: the same input gives the same output, and it reads,
  writes and shows nothing.
- A mod that needs a plugin that isn't added can't be applied, and the message names the plugin's id.
  Give friends the plugin with the mods.

[`plugins/supcom2-support`](../plugins/supcom2-support) is the whole of one: the stamp, and a page
that checks the game.

## Putting mods' files into the game's own data files

Since 0.6.7. Some games keep everything inside big data files, found through an index. A mod for such
a game is a set of files that has to be written into those, and a new index made to match. That is
more than `derive` can do: it is several files made from many, and they are too big to hold in memory.
A plugin does it by implementing `IFileBuilder`, and mods hand it their files with a `build` step
(`{ "op": "build", "with": "mygame.support/pack", "from": "files", "as": "chara" }`).

```csharp
public sealed class Plugin : IPlugin, IFileBuilder
{
    public IReadOnlyList<string> Builds => ["pack"];

    // which of the game's files will be written, and which are read. Asked often: be quick, open no given file
    public BuildPlan Plan(string name, BuildJob job)
    {
        using var index = job.OpenOriginal("data/game.index") ?? throw new InvalidOperationException("The game has no data/game.index.");
        var spare = FirstFreeDataFile(index);      // the answer may depend on what the game has
        return new BuildPlan(Writes: [$"data/game.dat{spare}", "data/game.index"], Reads: ["data/game.index"]);
    }

    // writes them, all of them. Asked by Apply only, and only when something it is built from has changed
    public void Build(string name, BuildJob job, IBuildOutput output)
    {
        using var data = output.Create(...);
        foreach (var file in job.Files) { using var from = file.Open(); /* file.Name is what the mod called it */ }
        using var index = output.Create("data/game.index");
        using var original = job.OpenOriginal("data/game.index")!;
        ...
    }
}
```

- **`job.Files`** are the files of every mod that is switched on, in the order of their names, each
  name once. They are streams: copy them through, don't read them whole.
- **`job.OpenOriginal(path)`** is the game's own version of one of its files, whatever stands in its
  place right now, so the index a plugin reads is never one it wrote itself. Every file that `Build`
  opens this way has to be in `Reads`: when the game changes it (an update), the manager builds again.
  This is enforced: while `Plan` runs any file can be opened, but in `Build`, `OpenOriginal` throws for a
  file that `Plan` didn't name in `Reads`, and the mods aren't applied.
- **`job.Game`** has the game's folder, for the things a plugin has to look at (another tool's files).
- **Throw from `Plan`** when it can't be done on this game as it is, with a sentence for the player
  ("TexTools' mods are in the game: use its Start Over first"). The mods then can't be applied, and
  the player reads that sentence. Nothing has been touched.
- **The same job has to give the same files**, byte for byte: no dates, no random numbers, no order
  that depends on a dictionary. The manager doesn't build to find out whether it has to; it remembers
  what the files in the game were built from (the given files, the files read, the plugin's build).
  `gdimm-cli try` with the mod and the plugin builds twice and says which file came out different.
- The manager does the rest: the game's own files are kept before they are written over and come
  back with all mods off, a file the game didn't have is removed then, and what `Build` wrote goes
  into the game only once all of it is written. A `Build` that throws has changed nothing.

When a plugin breaks one of these rules (it writes a file it didn't name in `Writes`, leaves one out,
opens one that isn't in `Reads`), the mods aren't applied and the player reads the plugin's name and
which rule it was, to pass on to you.

`tests/Gdimm.Tests/BuildTests.cs` has a small one, twenty lines, and what is promised about it.

## What a plugin should not be

Anything a mod can do. A mod can be shown before it is applied, undone exactly, combined with other
mods and counted in the fingerprint; a plugin's doings can't. If a tool needs to put files into the
game, the clean split is a mod for the files and a plugin for the rest.
