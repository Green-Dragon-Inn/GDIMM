# Plugins

A mod is a list of file changes. A **plugin** is for the tools that aren't: reading a game's saves,
trading codes between players, starting the game in a special way. It adds pages to one game in the
manager, comes as one `.gdiplugin` file, and is added like a mod.

A plugin is a program. The manager loads it and it can do whatever the player can do on that PC.
There is no sandbox. That is the difference from mods, on purpose, and the manager says so when a plugin is
added. You can sign what you hand out, and should: a signature doesn't say that a plugin is harmless, but
it lets players' managers notice a "new version" that isn't from you.

**This page is nearly all you need.** Of the other documents, a plugin needs only these parts:

| | |
|---|---|
| [Trying it without touching your games](MODKIT.md#trying-it-without-touching-your-games) | how to see your page on a pretend game |
| [Naming the game](PACKAGING.md#naming-the-game) | the Steam number or the agreed id, and the `probe` |
| [A game that isn't on Steam](PACKAGE_FORMAT.md#a-game-that-isnt-on-steam) | `look_in`: where the game usually is |
| [The game's icon and banner](PACKAGE_FORMAT.md#the-games-icon-and-banner) | sizes |
| [Versions](PACKAGING.md#versions), [Signing your releases](PACKAGING.md#signing-your-releases) | the same for plugins as for mods |
| [Updates](PACKAGE_FORMAT.md#updates) | the address in `"updates"` |

## What a plugin is made of

```
myplugin/
  plugin.json            what it is, and which class to load
  MyPlugin.csproj        a .NET class library
  Plugin.cs
```

`gdimm-cli init myplugin --plugin` writes a small one to start from, which builds as it is, and prints
the commands for it. A finished one to read is
[`examples/plugin-with-a-page`](../examples/plugin-with-a-page): a page with a button that starts the
game, text that is kept, and work that takes a while, with a pretend game to try it on.

## plugin.json

```jsonc
{
  "format": "gdimm-plugin-1",
  "id": "ats.convoy",
  "name": "ATS Convoy",
  "version": "0.1.0",
  "authors": ["NorthernCalamari"],
  "description": "One or two sentences: what it is for.",
  "game": { "steam_appid": 270880, "name": "American Truck Simulator",
            "probe": ["bin/linux_x64/amtrucks", "bin/win_x64/amtrucks.exe"],
            "icon": "art/icon.png", "banner": "art/banner.jpg" },
  "assembly": "AtsConvoyPlugin.dll",
  "type": "AtsConvoyPlugin.Plugin",
  "min_manager": "0.8.0"
}
```

| Field | | |
|---|---|---|
| `format` | required | `"gdimm-plugin-1"` |
| `id` | required | 2-64 of `a-z 0-9 . _ -`. Can never change once somebody has the plugin. See below |
| `name` | required | what players see, and the beginning of the file's name |
| `version` | required | one to four numbers, like `1.2.0`. The next release: `pack` labels test builds itself |
| `authors` | | a list of names. Shown when the player is asked whether to add the plugin |
| `description` | | shown beside the page and under Settings |
| `game` | required | which game it is for, as in a mod: `steam_appid` or `id`, `name`, `probe`; if you like, `look_in`, `icon` and `banner` (files in your package). `tested_builds` is allowed and does nothing for a plugin |
| `assembly` | required | the library to load: a file in your package |
| `type` | required | the class in it that is the plugin, with its namespace. It needs a public constructor that takes nothing |
| `min_manager` | | the oldest GDIMM it works with. An older one refuses to add it. `pack` says when it has to be there (see the table below), and refuses one that is newer than your kit |
| `homepage` | | a web address (http or https). Shown beside the page, as a link |
| `updates` | | the whole address of a feed file, as for mods |
| `build` | | don't write it: `pack` puts the git commit there |

`pack` refuses any other key. Comments and trailing commas are allowed.

| If the plugin uses | `min_manager` is at least |
|---|---|
| `IFileBuilder` | 0.6.7 |
| `host.Start` | 0.6.8 |
| `host.Mods`, `HasUnappliedChanges`, `Fingerprint`, `MultiplayerFingerprint`, `PathOf`, `FolderOf`, `SteamAppId`, `Log` | 0.8.0 |
| `GameMod.Held`, `HeldBecause` | 0.8.5 |
| `host.HasModsIn` | 0.8.9 |
| `host.OpenFolder`, `host.ShowMods`, `GameMod.Files` | 0.9.0 |

Also since 0.9.0: the page is asked again after every handler (see [What is called
when](#what-is-called-when)). `pack` can't see that a plugin counts on it.

### Choosing the id

Write it `game.what`: the short name that the game's mods begin their ids with
([how that is chosen](PACKAGING.md#choosing-the-mods-id)), a dot, and what the plugin does: `ats.convoy`,
`supcom2.support`.

A plugin's id counts for **all** games, unlike a mod's, and nobody hands them out. Two plugins with one
id are taken for two versions of the same plugin: the one added later takes the other's place, even if
it is for another game. (When the name or the authors differ, or the first one was signed, the player is
asked about it.) So if somebody else could think of the same name, put yours into it:
`ats.calamari-convoy`. And don't copy an example's `plugin.json` without changing its id.

## The project

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <DebugType>none</DebugType>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Gdimm.Plugin.Api" HintPath="../plugin-api/Gdimm.Plugin.Api.dll" Private="false" />
  </ItemGroup>
</Project>
```

The one reference is to the plugin API, in the kit's `plugin-api` folder: make the `HintPath` lead there
from where your project is. The manager brings that library itself, and `Private="false"` keeps it out
of your package. Build with the .NET SDK 8 or newer. `net9.0` and `net10.0` work too; `net8.0` is what
every SDK from 8 on can build.

`IncludeSourceRevisionInInformationalVersion` is there for your releases. Without it .NET writes the git
commit into the library, so each commit makes another file, also when nothing in the source has changed,
and `pack --release` refuses that under the same version.

A plugin may use anything in .NET. It doesn't reference the manager, or the window toolkit the manager
is made with. Two things about what else goes into the package:

- **Other libraries** go beside your own `.dll`, at the top of the package. For one from NuGet, add
  `<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>` to the project, or the build doesn't
  put it into the output folder.
- **Data of your own** (a table, a template) goes *into* the library, as an `EmbeddedResource`. The
  library is read into memory, so `Assembly.Location` is empty and doesn't tell you where your package's
  files are.

## Writing a page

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

- **Keep the state in the plugin and describe it in `Build()`.** After a change, the manager calls
  `Build()` again and brings the page up to date where it stands. The box the player is typing in stays
  the same box, with its cursor. From 0.9.0 on that happens by itself after every handler; for older
  managers, and for a change that comes at another time (a timer, a step of a longer work), call
  `host.Refresh()`.
- **Give every input an id that stays the same** between builds (`"name"` above).
- **What it can show**: `Text` (with a tone: normal, caption, good, warn, problem), `TextInput` (one
  line or several), `NumberInput`, `Toggle`, `Choice` (a drop-down, or a list with `AsList`),
  `Button`, `Row` (things side by side), `Table`. Sections give the page its headings.
- **What the manager does for it** (`IPluginHost`): the game's folder, system and Wine prefix (`Game`);
  a folder for its own settings (`DataDir`); a line to the player in the bar at the bottom of the window
  (`Say`, with `problem: true` for what went wrong); the clipboard; a folder picker; a yes/no question
  (`Confirm`); a small window over the manager (`ShowDialog`, which is drawn and refreshed like a page).

`plugin-api/Api.cs` is the whole API, with a comment on everything.

### What is called when

| | |
|---|---|
| the constructor of your class | when the manager starts, for every plugin that is added, also when its game isn't on this PC; and when `gdimm-cli` needs a file made. Leave it empty |
| `CreatePages` | once, when the player has chosen your game in the list on the left and the game is found. For the game that is chosen at the start, that is at the start, before anybody has opened your page |
| `Build()` | while the page shows: when it is opened, and each time the player comes back to it; after each handler (for an `async` button, when its task is done); after `Refresh()` and `Say()`; when the manager has noticed that the game's folder, prefix or mods changed; when the player comes back to the window from another program |
| `Dispose()`, if your class or a page has it | when the plugin is reloaded or removed, or a newer version takes its place. Not when the manager is closed |

Several reasons at once make one call of `Build()`, and there can be more calls than these. It has to be
quick, and it only describes: no writing, no network, no counting how often it ran. What takes time to
find out is found out in a button or a task, kept in a field, and shown from there. (Before 0.9.0 only
opening the page, `Refresh()` and `Say()` were sure to call it.)

**When the game isn't found**, your plugin has no page: `CreatePages` isn't called, and nothing stands
under the game in the list. The game's tile says that it wasn't found and lets the player choose the
folder; then your page appears. So `host.Game` is a game whose `probe` file was there. Any other
file of it can still be missing.

**When the game goes away later** (its folder was moved, a drive is off), the page goes too and is back
when the game is: the same page, with what it knew. Nothing is called in between, `Dispose` neither. The
manager doesn't notice at once, so a handler or a timer can meet a folder that isn't there.

### Work that takes a while

Everything the manager calls in a page runs on the window's own thread. While a handler runs, the whole
manager stands still: nothing is drawn, and no click arrives. So whatever can take longer than a moment
(reading many files, the network) goes into a button with an `async` handler, and the work itself into
`Task.Run`:

```csharp
new Button("Count", async () =>
{
    var folder = host.Game.GameDir;                            // ask the host here, not in the task
    var count = await Task.Run(() => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
    _text = $"{count} files.";                                 // back on the window's thread
    host.Refresh();                                            // not needed from 0.9.0 on
})
```

The button is grey until the task is done. `async` alone isn't enough: what stands before the first
`await` still runs on the window's thread. From a timer or a task of your own, use `host.Post(…)` to get
back to it. A handler that holds the window up for more than a second is written into `errors.log`, once
for each control: look there when your page feels slow.

### When something goes wrong

**Throw a sentence for the player.** What a button or an input throws is shown in the bar at the bottom
of the window, where `Say` puts its lines too: your plugin's name, the exception's message, and "The
details are in …errors.log". The manager goes on. So
`throw new InvalidOperationException("Start the game once first, so that it has a save.")` is the right
way to say why something can't be done. A bug of yours looks just the same to the player ("Object
reference not set…"), so catch what you can foresee and say it in words.

| It is thrown in | The player sees |
|---|---|
| a button or an input | the message, in the bar at the bottom |
| `Build()` | "… ran into a problem drawing this page: …". When the page is opened, that stands in its place; later it is in the bar, and the page stays as it was drawn last |
| the constructor or `CreatePages` | no page at all. Under Settings the plugin is listed with "Couldn't be started: …" |
| something you gave to `host.Post` from another thread | the manager's own error window. Catch it there yourself |
| a thread or timer of your own | the manager **closes**: .NET ends a program for that. Catch everything there |

What is in the bar stays until the player closes it or goes to another page, or the next message takes
its place. When none of your pages shows, `Say` is only a line at the very bottom, for a few seconds.

The whole of it, with the stack, is in `errors.log` in the manager's folder under the plugin's id and
version (the same error once per start). Ask a player for that file.

### What you keep, and where

`host.DataDir` is a folder of the plugin's own, and it exists. It is `plugin-data/<your id>` in the
manager's folder (`%APPDATA%\GDIMM` on Windows, `~/.local/share/gdimm` on Linux, or what `GDIMM_HOME`
names). It stays when the plugin is updated, and also when it is removed: added again, the plugin finds
its settings as they were. Write so that an older and a newer version can read each other's files,
because a player can go back.

Don't write into the folder the plugin itself is in (`plugins/<your id>`): an update replaces all of it.

The `.gdimm` folder in the game's own folder is the manager's: the game's original files and the record
of what was changed. Don't read or change it, and leave it out when your tool copies the game. A copy
that has it looks to the manager like a game with mods in it.

### Opening a folder

```csharp
host.OpenFolder("maps");                  // a path from the game's folder, or a whole one. Since 0.9.0
```

That shows the folder in the desktop's file manager, on Windows and on Linux. When it isn't there, or
isn't a folder, it throws with a sentence for the player. For the game's programs there is `host.Start`.

### Leading the player to the mods

A plugin can't switch mods on, set them or apply them: that is the player's. `host.ShowMods()` (since
0.9.0) leaves your page for the game's page of mods, where all of that is. It is for the button beside
"Apply your mods first".

### The game's pictures

If [`art/`](../art) has a folder for your game, put its two files into your package's `art/` and name
them in `"game"`, as above. If it doesn't, leave `icon` and `banner` out or [find
some](../art/README.md#a-new-game). Without any, from you or from one of the game's mods, the game has a
plain coloured square in the list, and a coloured tile with its initials in the Library.

## Starting the game

Since 0.6.8. A page that has a Play button starts the game with the host, not with .NET's own
`Process.Start`:

```csharp
new Button("Play", () =>
{
    host.Start("Play Game.exe", ["-windowed"]);      // a path from the game's folder; arguments one by one
    host.Say("Started.");
})
```

On Windows that starts the program. On Linux a Windows program can't simply be started: it runs
inside Wine, or inside Proton, in the prefix this game uses, and the manager knows which that is. So
a plugin that was written and tried on Windows starts the game on Linux too. `Process.Start` with
`UseShellExecute = true` doesn't: there it asks the desktop to open the .exe, and the player reads
“For security reasons, launching executables is not allowed in this context”.

- The program is an .exe or a .bat; for a game's Linux version also its own program
  (`bin/linux_x64/game`) or a `.sh`, which needs the permission to run. Its folder is the working
  directory.
- A third argument takes environment variables for it (`new Dictionary<string, string> { ["GAME_ROOM"] = "7" }`).
- It returns the `Process`, for a page that wants to say when the game has ended.
- It throws with a sentence for the player when it can't be done: the file isn't there, Wine isn't
  installed, or the player hasn't chosen the game's Wine prefix yet. Let it through: the page shows it
  as it is.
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

To try the button without the game, put a harmless stand-in into a pretend game folder:
[A plugin's Start button](MODKIT.md#a-plugins-start-button).

## What the host knows about the game

Since 0.8.0 (`Held` since 0.8.5, `HasModsIn` since 0.8.9, `Files` since 0.9.0). Don't read the manager's
own files (`.gdimm/state.json`) for this; they change without notice.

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

**A mod's files** (since 0.9.0: `"min_manager": "0.9.0"`). `Files` is what the mod has in the game now,
put there or changed by it, as the manager writes it: `{game}/maps/harbour.map`,
`{documents}/My Game/a.ini`. So a page that lists maps can tell which came with a mod; what is in no
mod's `Files` is the game's own or the player's.

```csharp
var fromMods = host.Mods.SelectMany(m => m.Files.Select(f => (File: f, m.Name))).ToList();
```

For the whole path, give `host.PathOf` what comes after `{game}/`.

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
gdimm-cli pack dist                    # a test build:  My-Plugin-0.1.0-dev.1a2b3c4d.gdiplugin
gdimm-cli pack dist --release          # the file for friends
gdimm-cli inspect My-Plugin-0.1.0.gdiplugin
```

(In PowerShell: `mkdir dist; copy out\MyPlugin.dll dist\; copy plugin.json dist\`.) Pack a folder like
`dist`, not the project's: everything in the folder goes into the package. Icon and banner go into
`dist/art/`.

`--release` writes down what each version number was, in `.gdimm-releases.<your id>.json` *beside*
`dist`: so you can delete `dist` for every build. Commit that file. To raise the version, change it in
your own `plugin.json` and build again; `--bump` would only change the copy in `dist`.

`pack` refuses a plugin.json with a key it doesn't know, a `type` that isn't a plugin in the `assembly`,
and a `min_manager` that is older than what the plugin uses. It reads the library for that and doesn't
run it. The version rules are the same as for mods: a test build is labelled, and a released version
number can't be used again for other contents.

**Try it on a pretend game first.** `gdimm-cli try dist` loads the plugin, asks it for its pages and for
what is on them, and reports what it throws. It presses nothing. With `--keep` it also says how to open
the manager's window on the pretend game and see the page: [Trying it without touching your
games](MODKIT.md#trying-it-without-touching-your-games).

**Sign your plugin** (`gdimm-cli keygen` once, then `pack dist --release --sign`). A plugin is a program that runs on
every player's PC, and without a signature whoever takes over the place you publish it at can run theirs there
as your next version. [Signing your releases](PACKAGING.md#signing-your-releases) has the rest.

A friend adds the file like a mod (drops it on the window, or `gdimm-cli add`). The plugin's game then
has its pages under it in the list on the left. A new plugin works at once. So does a newer version
of one that is running: the manager starts it afresh in the old one's place, without being started
again itself. Its pages are made again, so what was typed into them is gone.

A game's plugins are listed under its mods, with links to their pages and a switch, and all plugins are
under Settings, where they are removed. A plugin that is switched off isn't loaded: its pages are gone,
and mods that need it can't be applied until it is on again. What such a mod has in the game already
stays. The plugin keeps its data and is still offered newer versions, and an update doesn't switch it
on. On the command line: `gdimm-cli plugins off ID` and `on ID`.
Click a plugin under a game's mods to see its details beside the list: what it does, its version, who
made it and whether it is signed, also while it is switched off.

The Status column says what a plugin is doing. *Idle*: the manager isn't waiting for anything it does;
it can still keep a timer of its own. *Working*: a button of its is at work, a window of its is open,
or it is making files for a mod. *Switched off: stopped* means that none of its code is in memory any
more. If *something of it may still run*, it left a timer, a thread or a handler behind; that ends at
the latest when the manager is closed. Programs it started, such as the game, are not counted.

When the old one is in the middle of something at that moment (a button of its is still working, a
window of its is open), it is left alone: its page then has a yellow note with a "Reload plugin" button,
its entry in the list a yellow sign, and the line at the bottom says so, until the player reloads it.
**Only plugins that were added are loaded** (0.9.1). The manager remembers each plugin the player said
yes to, with a hash of its files. A folder in the plugins folder that it doesn't know, or whose files
were changed there, is listed under Settings and by `gdimm-cli plugins` as "not added by you" or
"changed since you added it", and isn't loaded. So a maker's loop is: build into a folder of your own,
`gdimm-cli add FOLDER`, then "Refresh games" and "Reload plugin" (the details beside the page have the
buttons). And a plugin must not write into its own folder: it wouldn't be loaded again. What it has to
keep goes into its data folder.

**If your plugin keeps something going** (a timer, a thread, a file it holds open), let its class or
a page implement `IDisposable`. `Dispose` is called on the old one when a newer one takes its place.
Without it the old one's timer just keeps firing into nothing until the manager is closed.

The same happens when the player switches your plugin off or removes it: `Dispose` is called on the
pages and the plugin where they have it, and after that nothing of yours is called, not `CreatePages`,
`Make`, `Plan` or `Build`. If it is in the middle of something when it is switched off, it runs on until
the player closes its pages or the manager. Switched on again, it is loaded afresh and its pages are
made anew. A thread or timer that you don't stop in `Dispose` runs on until the manager is closed,
although the player has switched you off, and since 0.9.3 the player is told.

**To count as stopped** (0.9.3): in `Dispose`, stop your timers and threads, cancel your loops, and take
your handlers off events that aren't yours (AppDomain, Console, TaskScheduler). Your own static fields
are no problem. Anything of .NET's or the manager's that still refers to your classes keeps your plugin
in memory, and the player reads that something of it may still run.

Your plugin is loaded so that it can be unloaded. C++/CLI libraries can't be loaded, and ReadyToRun
code is ignored. Take back every callback you gave to native code before `Dispose` returns: a native
call into a plugin that is gone crashes the manager. Load your libraries by reference, not with
`Assembly.LoadFrom` or `Assembly.Load(bytes)`.

## Making files for mods

Few plugins do this, and if yours has a page and nothing else, you are done. It is for a game whose
files a mod can't change with the manager's own steps: a mod then asks a plugin. There are two kinds,
one file that has to fit another, and mods' files that go into the game's big data files.

What such a plugin throws in `Make`, `Plan` and `Build` stops Apply, in the window and in `gdimm-cli`,
and the player reads the message. For a sentence that is meant for the player, throw an
`InvalidOperationException`: from `Make` and `Plan` that isn't taken for a fault, and isn't written into
`errors.log`.

### A file that has to fit another one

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

[`examples/supcom2-support`](../examples/supcom2-support) is the whole of one: the stamp, and a page
that checks the game.

### Putting mods' files into the game's own data files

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

## What a plugin should not be

Anything a mod can do. A mod can be shown before it is applied, undone exactly, combined with other
mods and counted in the fingerprint; a plugin's doings can't. If a tool needs to put files into the
game, the clean split is a mod for the files and a plugin for the rest.
