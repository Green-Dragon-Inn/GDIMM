# GDIMM mod kit: what you need to make mods

This folder is for making mods and plugins: the command line that builds a `.gdimod`, the guides,
real examples to copy from, and the games' pictures. Nothing has to be installed. The manager itself,
the window that players use, is a download of its own on the same page this kit came from
(<https://github.com/Green-Dragon-Inn/GDIMM/releases>): get that one too, to see your mod as a
player does.

The kit is the same for Windows and Linux apart from the program in it. This page writes commands
the Windows way, `.\gdimm-cli.exe` and `out\`; on Linux that is `./gdimm-cli` and `out/`.

| | |
|---|---|
| `gdimm-cli.exe` (Linux: `gdimm-cli`) | the command line: builds, checks and inspects mods |
| [`docs\PACKAGING.md`](PACKAGING.md) | **for a mod, start here.** What the manager does for a mod, which step is for what, naming the game, versions, checking a package |
| [`docs\PACKAGE_FORMAT.md`](PACKAGE_FORMAT.md) | the reference: every field of `mod.json` |
| [`docs\PLUGINS.md`](PLUGINS.md) | **for a plugin, start here.** A plugin is a small program with pages of its own, for what a mod can't do |
| [`docs\DESIGN.md`](DESIGN.md) | the manager's developers' own notes on why things are the way they are. You don't need them to make a mod or a plugin |
| `examples\` | the `mod.json` of eight mods that are in use (without the mods' own files, so they are for reading), and two plugins with all their source: `plugin-with-a-page`, the one to read first, and `supcom2-support`, which makes a file for mods |
| `art\` | the icon and banner of eight games, to put into your package so every mod for a game brings the same ones |
| `games.json` | the ids we have agreed on for games |
| `plugin-api\` | what a plugin is built against, and its source to read |

The first time, Windows may say it protected your PC, because it hasn't seen the program before:
"More info", then "Run anyway". On Linux, if the program won't start, it lost its permission to run
on the way: `chmod +x gdimm-cli`.

## Your first mod

Open a terminal in this folder (on Windows: Shift + right-click in the folder, "Open in Terminal").

```
.\gdimm-cli.exe init MyMod                     # writes MyMod\mod.json, an example to edit
#   put the mod's files into MyMod\files, and edit mod.json
.\gdimm-cli.exe try MyMod                      # puts it into a pretend game, takes it out again, checks nothing is left
.\gdimm-cli.exe pack MyMod -o out\             # a test build:  "My-Mod-0.1.0-dev.784138dc.gdimod"
.\gdimm-cli.exe pack MyMod -o out\ --release   # the file for friends:  "My-Mod-0.1.0.gdimod"
.\gdimm-cli.exe inspect out\My-Mod-0.1.0.gdimod
```

`init` writes a `mod.json` with placeholders: `try` and `pack` say what is still to fill in (the game
first of all). The `id` is one of them: it is `game.mod`, and can never change once somebody has the mod
([how to choose it](PACKAGING.md#choosing-the-mods-id)). The `\` after `out` makes it a folder; without
it, `out` is the name of the file. `.\gdimm-cli.exe help` lists every command, and
a command with `--help` explains that one.

To see the mod as a player does, drop the `.gdimod` on the manager's window. The manager finds your
**real** games, and Apply changes them. [Trying it without touching your
games](#trying-it-without-touching-your-games) says how to open it on a pretend one instead.

For a mod that patches or replaces the game's own files, give `try` the game to copy those from:
`.\gdimm-cli.exe try MyMod --from "C:\...\steamapps\common\The Game"`. It only reads there.

## Trying it without touching your games

There are two ways: `try`, which does it all in a moment without a window, and the manager's own window
on a pretend game, which `try --keep` makes for you.

### `try`

`.\gdimm-cli.exe try MyMod` makes a pretend game in a temporary folder, puts the mod in, shows what
changed, takes it out and compares the folder with how it was.

What it proves: every step can be done, and is undone exactly. What it doesn't:

- Whether the game runs with the mod. Nothing is started.
- Other values of the settings. They are tried at their defaults, so a mod whose steps all wait for a
  switch that is off changes nothing: `try` says so, names the setting, and doesn't end in OK.
  `--set unit_cap=500` tries another value, as often as you need it (`--set some.mod.unit_cap=500` when
  several mods are tried).
- Steps for another system than the one you are on. It says how many it left out.
- What a plugin's buttons and inputs do, and how its pages look. The plugin is loaded and asked for its
  pages and for what is on them, and what it throws there is reported. Nothing is pressed.

Nothing of yours is touched, outside the game's folder either: the Wine prefix, `{documents}`, `{appdata}`,
`{config}` and the others are pretend folders in a `try`, and the files in them are compared at the end, too.
(A plugin is a program, and can reach everything all the same.)

### The manager's window, on a pretend game

```
.\gdimm-cli.exe try MyMod --keep
```

leaves the pretend game there and prints what to type to open the manager's window on it, and how to
delete it afterwards. The mod is in the manager's list, switched off; for a plugin
(`try MyPlugin\dist --keep`), its page is under the game. The window is the players' program, which
isn't in this kit: put in where yours is.

**With a game folder of your own making**, for a mod that needs some of the game's files there, or for a
list that you keep while you work, set it up by hand. Three variables keep the manager away from what is
yours. Set **all three**, in the terminal that you then start it from; `gdimm-cli` in the same terminal goes
by them too, so the two work on the same list.

| | |
|---|---|
| `GDIMM_HOME` | the folder that has everything the manager keeps for itself: its list of mods and plugins, which are on, the folders chosen for games, the plugins' own folders, `errors.log` |
| `GDIMM_STEAM_ROOTS` | where Steam is looked for, in place of the real one. Name a folder with nothing in it (it needn't exist) and no Steam game is found. While it is set, the real Steam is never asked to start or check anything, and the places in a mod's `"look_in"` aren't looked in: a game is where `folder` says |
| `GDIMM_PRETEND_FOLDERS` | a folder that stands for your own ones: `{documents}` is `documents` in it, and so are `appdata`, `localappdata` and `locallow`, and `config` and `data` for a game's Linux version. (A Windows game on Linux has the first four in its prefix.) It counts only together with `GDIMM_STEAM_ROOTS`; by itself it is ignored, and the manager says so. |
| `GDIMM_PRETEND_STEAM` | a program that is started in place of Steam's own and is given what Steam would be (`-applaunch` …). It counts only together with `GDIMM_STEAM_ROOTS`. For a mod with `through` or `env`, Steam counts as running while the process runs whose number is in `steam.pid` in the pretend Steam folder |

Each leaves something real when it is missing. Without the first you have your real list, with the real
folders that were chosen in it. Without the second the manager finds your real games. Without the third a
mod that writes to `{documents}` writes into your own.

Then make a folder with the file in it that `probe` names, and say that this is the game. On Windows:

```
$env:GDIMM_HOME = "C:\GdimmTest\home"
$env:GDIMM_STEAM_ROOTS = "C:\GdimmTest\no-steam"
$env:GDIMM_PRETEND_FOLDERS = "C:\GdimmTest\mine"
mkdir C:\GdimmTest\game
Set-Content C:\GdimmTest\game\TheGame.exe "not a program"

.\gdimm-cli.exe add out\My-Mod-0.1.0-dev.784138dc.gdimod
.\gdimm-cli.exe folder "The Game" C:\GdimmTest\game
.\gdimm-cli.exe games                                  # the folder it says is the one Apply changes
& "C:\where you have it\GDIMM.exe"
```

On Linux:

```
export GDIMM_HOME=~/gdimm-test/home GDIMM_STEAM_ROOTS=~/gdimm-test/no-steam GDIMM_PRETEND_FOLDERS=~/gdimm-test/mine
mkdir -p ~/gdimm-test/game ~/gdimm-test/prefix/drive_c
echo "not a program" > ~/gdimm-test/game/TheGame.exe
touch ~/gdimm-test/prefix/user.reg

./gdimm-cli add out/My-Mod-0.1.0-dev.784138dc.gdimod
./gdimm-cli folder "The Game" ~/gdimm-test/game
./gdimm-cli prefix "The Game" ~/gdimm-test/prefix       # only for a Windows game
./gdimm-cli games                                       # the folder it says is the one Apply changes
/where/you/have/it/GDIMM
```

`gdimm-cli games` and the Library page say what is pretend. With your real `GDIMM_HOME`, games whose folder you chose by
hand are still the real ones, so set `GDIMM_HOME` too.

- "Pretend Steam library" at the bottom right of the window says that the second variable is set. To be
  back with your real games, open another terminal.
- `folder` and `prefix` know the game by its name or a part of it, by its Steam number, or by its `id`
  when it isn't on Steam, once a mod or plugin for it is added.
- A mod that changes the game's own files needs them in the pretend folder: copy those few there.
- A **prefix** (Linux) is the folder where Wine keeps a Windows game's drive C and its registry. It
  has `drive_c` and `user.reg` in it once Wine or Proton has started something there, and the manager
  refuses a folder without `user.reg`. For a pretend prefix an empty file of that name is enough. Give a
  mod with `{documents}` or `dll-override` steps one.
- The pretend game has no Steam build. So the window has no Play button, `tested_builds` isn't compared,
  and no mod is ever held.
- Done? Switch the mods off and apply, or just delete the folder.

### A plugin's Start button

`try --keep` shows the page, but its pretend game has nothing that could be started. So give the
plugin's game a folder of your own making, as above. `examples\plugin-with-a-page` brings such a folder,
and its README has the commands.

For the program that the button starts, put something harmless of the same name there:

- **A `.bat` or a Linux script:** one that writes its arguments into a file, like the two in
  `examples\plugin-with-a-page\pretend-game`.
- **An `.exe`, on Windows:** you have the .NET SDK for the plugin, so `dotnet new console -n TheGame`, one
  line in it that writes `args` into a file, `dotnet build`, and copy everything from its output folder.
- **An `.exe`, on Linux:** it is started in Wine, so it needs a prefix that Wine made, not the empty
  one. `WINEPREFIX=~/gdimm-test/wine wineboot` makes it, and
  `./gdimm-cli prefix "The Game" ~/gdimm-test/wine` chooses it. Then copy
  `~/gdimm-test/wine/drive_c/windows/system32/winver.exe` over `TheGame.exe`: a small window opens when
  it is started. Don't name the prefix `pfx`: that is what Steam's are called, and it would be run with
  Proton.

## What you can't do alone

Two things are for all of us, because the programs and every mod for a game have to agree on them:

- **A game that isn't on Steam and isn't in `games.json`.** Choose an id; `pack` prints the line for
  it. Send that line in before the mod is released (an issue at
  <https://github.com/Green-Dragon-Inn/GDIMM/issues> will do), so it goes into the next build and
  nobody else names the game differently. A Steam game needs nothing: its number is
  its name (`.\gdimm-cli.exe steam` lists the games on this PC with their numbers).
  Until then a file of your own can stand in for it: `{ "games": [ THE LINE ] }`, named in the
  variable `GDIMM_GAMES`. `pack` and the manager read it after the list they carry.
- **A game without pictures in `art\`.** Use the publisher's store art at the sizes
  [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md#the-games-icon-and-banner) gives (icon 128×128, banner 924×348),
  and send them along too. [`art\README.md`](../art/README.md) says how to find them. Without any, the
  game's tile has a colour and its initials.

## A plugin

Most mods don't need one. [`docs\PLUGINS.md`](PLUGINS.md) says when, and how. It is a .NET class
library, so it needs the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or newer.

```
.\gdimm-cli.exe init MyPlugin --plugin          # writes a small plugin to start from, and says how to build it
```

It builds as it is, when its folder lies in this one, beside `plugin-api`. Which game it is for you say
in its `plugin.json`. `examples\plugin-with-a-page` is a finished one to read, and its README has the
commands for that.

`plugin-api\Api.cs` is the whole API, with a comment on everything.

## Signing

Sign what you hand out, so that players' managers notice a "new version" that isn't from you:
`.\gdimm-cli.exe keygen` once, then `pack` with `--sign`. The key is a file that stays with you: keep it
secret, keep a copy, and never put it into this folder or a mod's. It isn't required, and a lost key
locks nobody out. [Signing your releases](PACKAGING.md#signing-your-releases) says how to replace one
and what players see.

## Keeping the kit current

`gdimm-cli` doesn't update itself. Before starting on a mod, and always when an agent does the work
for you, run `.\gdimm-cli.exe update-check`: it says which version this is and whether a newer one is
out. An older kit packs mods without the newer checks and steps, and a mod made with a newer kit may
need `"min_manager"` for players who haven't updated (`pack` says when).

## Which build this is

`.\gdimm-cli.exe version` says it, with the commit it was made from. The same is at the right of the
line at the bottom of the manager's window. Say it when you report a problem.
