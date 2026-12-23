# Green Dragon Inn Mod Manager (GDIMM)

One mod manager for all the games we mod, instead of a new Python window, shell script or PowerShell
script per mod. A mod is one `.gdimod` file. A friend drops it on the window, ticks it and presses
Apply. "All off" puts the game back exactly as it was.

**This is a prototype** (0.1.0) to try the idea out. What works and what doesn't is listed under
[Status](#status). Why it is built this way, and the decisions still open: [docs/DESIGN.md](docs/DESIGN.md).

![The window: one game's mods as cards, one of them open on its settings, and the changes Apply would make](docs/screenshot.png)

## What it does

- **Finds the game through Steam**, on Windows and on Linux (Proton or the game's own Linux version).
  A game that isn't on Steam works too: the player names its folder once. On Linux the Wine or Proton
  prefix around it is found by itself.
- **Keeps the originals.** The first time a game file is replaced or patched, the original goes into
  `.gdimm/originals` in the game folder. Every Apply builds the files from the originals, so mods can
  be switched on and off in any order.
- **Checks before it changes anything**: two mods that want the same file, a mod that needs another,
  a patch made for another version of the game, a damaged download, the game still running. Apply
  stays grey until it would work, and says why.
- **Notices what happened behind its back**: Steam's "Verify integrity", a game update, an antivirus
  that deleted a mod's file. Apply puts things right.
- **Mod settings** in the window (numbers, tick boxes, drop-downs, text, hotkeys), written into the
  mod's ini. A hotkey is chosen by pressing the key; nobody has to know that F8 is 119.
- **Fingerprint**: eight characters that name the set of mods in a game. They are the same exactly
  when two players have the same builds of the mods everyone needs, with the same settings. *Copy*
  puts it and the mod list on the clipboard; *Compare…* takes a friend's pasted text and says what
  differs.
- **On Linux, sets the Proton DLL override itself**, so there is no "now paste this into the launch
  options" step for mods that come in as `winhttp.dll`, `version.dll` and the like.
- **Versions that mean something**: a required version number, plus a build id made from the mod's
  contents. A test build can't pass for a release, and a version number can't be released twice with
  different contents.

A mod package is data only. It can't run a program or a script: it lists steps (copy, remove, patch,
delta, ini, dll-override) that the manager carries out and can undo.

What a package can't do, a **module** does: a page of the manager for one game. The first one is the
ATS convoy launcher (convoy saves, perk codes, crew codes, starting the game with only the DLC the
whole crew has). It runs the launcher's own code unchanged, and replaces only its two windows (one
for Windows, one for Linux) with one. See [the design notes](docs/DESIGN.md#modules).

## For players

Unzip the folder for your system and start **GDIMM** (`GDIMM.exe` on Windows). Drop a `.gdimod` on
the window, or press *Add mod…*. Tick the mods, press *Apply*, start the game from Steam as usual.

## For mod makers

```
gdimm init MyMod                  # writes MyMod/mod.json, an example to edit
#   put the mod's files into MyMod/files
gdimm pack MyMod                  # a test build:  "My Mod 0.1.0-dev.784138dc.gdimod"
gdimm pack MyMod --release        # the file for friends:  "My Mod 0.1.0.gdimod"
gdimm pack MyMod --release --bump patch     # the next one: 0.1.1
gdimm inspect "My Mod 0.1.0.gdimod"         # what it is and what it would do
```

`mod.json` is described in [docs/PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md); `examples/` has seven
real ones. `gdimm help` lists every command (the manager's own are there too: `add`, `on`, `off`,
`alloff`, `status`, `compare`, `option`).

## Building

Needs the .NET SDK 10.

```
dotnet test tests/Gdimm.Tests     # 59 tests, about a second
scripts/publish.sh                # dist/GDIMM-<version>-windows and -linux: one file each, nothing to install
examples/build.sh                 # the example mods as packages, in work/packages
```

To try it without touching a real game:

```
eval "$(scripts/sandbox.sh)"      # a pretend Steam library with four pretend games, in work/sandbox
dotnet run --project src/Gdimm.Cli -- add work/packages/*.gdimod
dotnet run --project src/Gdimm.App
```

| | |
|---|---|
| `src/Gdimm.Core` | the package format, Steam, the planner and the applier, the fingerprint |
| `src/Gdimm.Cli` | `gdimm`, the command line |
| `src/Gdimm.App` | `GDIMM`, the window (Avalonia) |
| `src/Gdimm.Modules.Ats` | the ATS convoy launcher's logic, compiled in from `../American Truck Sim` when that project is there |
| `tests/Gdimm.Tests` | each test builds a pretend game in a temporary folder |
| `examples/` | manifests for mods we already have; their files come from `../Third-Party` |

## Status

Tested, in the sandbox and by the tests, on Linux:

- Install, update and removal; shared files; conflicts; requirements; settings; byte patches, pattern
  patches and deltas; files the player may edit; steps that depend on the platform or a setting.
- What happens after Steam's Verify, a game update, and a deleted mod file.
- An Apply that is cut short and picked up from its journal (one case), and a damaged package found
  in the middle of an Apply.
- The Proton DLL override, against a prefix made by the real Wine: Wine reads the value, and after
  "All off" it is gone.
- The window: adding, ticking, the settings editor with the key picker, Apply, Compare. Driven with
  real clicks and key presses on a hidden screen.
- A game that isn't on Steam: the BFME2 example against the real install, **as a dry run** (the game
  and its prefix were found and the change was planned; nothing was written).
- The ATS Convoy page, reading only, against the real install: it found the game, read a real convoy
  save's perks, listed the owned DLC, and read a crew code made by the Python launcher.
- The Windows builds, **under Wine only**: `gdimm.exe` through an install and removal (same
  fingerprint as the Linux build for the same mods), and `GDIMM.exe` opens and shows its lists.

Not tested:

- **On real Windows.** Nothing has run there yet.
- **With a real game.** No real install was changed. The example packages are built from our real
  mods, but they were only installed into pretend game folders, and no game was started.
- **The ATS page's buttons that write or start**: "New from a singleplayer save", "Save perks" and
  "Start the game". They call the launcher's own tested functions, but were not pressed here.

Not built yet (see the design notes for each): archive handlers (SupCom's `.scd` entries, SCS
files), signed packages, an update feed, asking for administrator rights on Windows, opening a
`.gdimod` by double-click, a free-space check, a progress bar for big files.
