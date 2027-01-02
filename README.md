# Green Dragon Inn Mod Manager (GDIMM)

One mod manager for all the games we mod, instead of a new Python window, shell script or PowerShell
script per mod. A mod is one `.gdimod` file. A friend drops it on the window, switches it on and
presses Apply. With every mod switched off, Apply puts the game back exactly as it was.

**This is a prototype** to try the idea out. What works and what doesn't is listed under
[Status](#status). Why it is built this way, and the decisions still open: [docs/DESIGN.md](docs/DESIGN.md).

![A game's page: its head with Play and both fingerprints, its mods with their switches, the selected mod's settings, and the bar that says what waits to be applied](docs/screenshot.png)

![The Library: a tile for each game with its banner, whether all is well, both fingerprints, and buttons](docs/library.png)

## What it does

- **Finds the game through Steam**, on Windows and on Linux (Proton or the game's own Linux version).
  A game that isn't on Steam works too: its mods can say where it usually is, and otherwise the player
  names its folder once. On Linux the Wine or Proton
  prefix around it is found by itself.
- **Keeps the originals.** The first time a game file is replaced or patched, the original goes into
  `.gdimm/originals` in the game folder. Every Apply builds the files from the originals, so mods can
  be switched on and off in any order.
- **Checks before it changes anything**: two mods that want the same file, a mod that needs another,
  a patch made for another version of the game, a damaged download, the game still running. The bar
  under the game's page says in one line why it can't be applied yet, with the button that puts it
  right where there is one; *Show details* opens everything as one plain text, sorted by kind of
  problem, to copy and send to a friend who helps.
- **Reverts a Steam game to the original**, whoever changed it: another mod manager, an install by
  hand, this one ("⋯" beside the game's Play button). Steam keeps a list of the files it installed.
  Step one moves what isn't on it into a folder next to the game's, from where it can be put back; the
  game's own saves, settings and logs stay. That is quick, and usually all that is needed. Step two,
  only if you ask for it, has Steam check and repair the game's own files: it reads the whole game, and
  the window says whether those look changed at all.
- **Notices what happened behind its back**: Steam's "Verify integrity", a game update, an antivirus
  that deleted a mod's file. Apply puts things right.
- **Mod settings** beside the mod list (numbers, switches, drop-downs, text, hotkeys), written into
  the mod's ini. A hotkey is chosen by pressing the key; nobody has to know that F8 is 119.
- **Nothing reaches the game before Apply.** Switches, settings and versions are choices; a bar under
  the page counts what waits, and *Cancel* puts the choices back to what is in the game.
- **Two fingerprints**, eight characters each: *Fingerprint (Multiplayer)* is the same for two players
  exactly when they have the same builds of the mods everyone needs, with the same settings;
  *Fingerprint (All Mods)* counts every mod in the game. Either can be pasted into a friend's
  manager, which says whether it fits; with the pasted mod list it also says what differs.
- **The game's icon and banner** come with the mods. When mods bring different ones, the player picks
  under "⋯" beside the game's Play button.
- **Changes files inside the game's archives** when they are zips under another name (Supreme
  Commander 2's `.scd`): several mods share one archive, entry by entry, and a plugin can make the
  stamp file a game checks its archive against. All 13 Supreme Commander 2 mods run on this.
- **On Linux, sets the Proton DLL override itself**, so there is no "now paste this into the launch
  options" step for mods that come in as `winhttp.dll`, `version.dll` and the like.
- **Every version is kept.** Dropping in an update, or an older file, makes that the version in use and
  keeps the other; any kept version can be chosen again. A bad update is undone by choosing the one
  before it.
- **Versions that mean something**: a required version number, plus a build id made from the mod's
  contents. A test build can't pass for a release, and a version number can't be released twice with
  different contents.

A mod package is data only. It can't run a program or a script: it lists steps (copy, remove, patch,
delta, ini, lines, archive, dll-override) that the manager carries out and can undo.

Around that, the window has:

- **Your desktop's look**: light or dark, seven colour tints, and on Linux the system's own font and
  text rendering.

- **Documents**: a mod can bring its readme and reference texts; the manager shows them, with a
  filter that works inside tables.
- **Downloads**: a mod can name the address of a small feed file where its maker publishes new
  versions (a GitHub release, a web folder, a shared network folder). The manager offers what is
  newer than what you have.
- **Plugins**: what a mod can't do (read saves, trade codes between players, start the game its own
  way) is a plugin: a separate `.gdiplugin` file, added like a mod, that puts its own pages under
  its game. The ATS convoy launcher is the first one. See [docs/PLUGINS.md](docs/PLUGINS.md).

## For players

Unzip the folder for your system and start **GDIMM** (`GDIMM.exe` on Windows). Drop a `.gdimod` on
the window, or press *Add mod*. Switch the mods on, press *Apply* (or *Apply and play*), and play.

**"This game's folder has a record from another GDIMM."** GDIMM keeps its notes about a game in the
game's folder. You see this after setting up the PC or GDIMM anew, or when the game's folder came from
somewhere else. Nothing is done with the game until you choose; Play works as always. **Use it** if it
is your own: GDIMM then knows what was there before the mods, and "All off" puts it back. It first shows
which files outside the game's folder that includes; if you don't know them, don't. **Put it away** if
the folder came from somebody else: the notes move to GDIMM's "set aside" folder and the game counts as
it is now. Files that the other mods put in stay; for a Steam game, "Verify integrity of game files"
gives back Steam's own. On the command line: `gdimm-cli record GAME`, then `use` or `put-away`.

**A mod that is only a .zip.** Drop it on the window, or paste a link to the .zip under Downloads.
GDIMM shows where its files would go, which programs and scripts it found in it and what it would
replace, and adds it when you say so. If nothing says where the files go, you choose
the folder. From then on it is a mod like any other: off means gone. To have the same code as your
friends, import the same zip with the same answers, or send them the .gdimod. For .7z and .rar: unpack,
and pack again as .zip.

## For mod makers

```
gdimm-cli init MyMod                  # writes MyMod/mod.json, an example to edit
#   put the mod's files into MyMod/files
gdimm-cli pack MyMod                  # a test build:  "My Mod 0.1.0-dev.784138dc.gdimod"
gdimm-cli pack MyMod --release        # the file for friends:  "My Mod 0.1.0.gdimod"
gdimm-cli pack MyMod --release --bump patch     # the next one: 0.1.1
gdimm-cli inspect "My Mod 0.1.0.gdimod"         # what it is and what it would do

gdimm-cli feed releases/              # writes feed.json for a folder of released files: what "updates" points at

gdimm-cli try MyMod                   # installs it into a pretend game, removes it again, checks nothing is left
```

**[docs/PACKAGING.md](docs/PACKAGING.md) is the guide to packaging a mod**: what the manager does for
a mod, which step is for what, naming the game, versions, and checking a package before it goes out.
Every field of `mod.json` is in [docs/PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md); `examples/` has eight
real ones. `gdimm-cli help` lists every command (the manager's own are there too: `add`, `on`, `off`,
`alloff`, `revert`, `status`, `compare`, `option`, `rank`, `anyway`, `versions`, `use`, `keep`, `limit`, `cleanup`,
`desktop-entry`).

## Getting it

The releases are at <https://github.com/Green-Dragon-Inn/GDIMM/releases>. Players take
`GDIMM-<version>-windows.zip` or `GDIMM-<version>-linux.tar.gz`: one program, nothing to install. Mod makers
take the `modkit` for their system as well: the command line, the guides, the examples and the plugin API.

Paste the address of a mod or plugin under **Downloads** (a GitHub repository, a feed.json or the file itself)
and GDIMM shows what is there, downloads what you choose and adds it. On the command line:
`gdimm-cli add https://github.com/OWNER/REPO`.

To start a mod or a plugin: `gdimm-cli init MyMod`, or `gdimm-cli init MyPlugin --plugin` for a plugin project that builds as it is.
`gdimm-cli try MyMod --keep` leaves a pretend game behind and says how to open the manager's window on it, so nothing real is
touched while you look.

Makers can sign their mods and plugins (`gdimm-cli keygen`, then `pack --sign`), and GDIMM then asks you before it adds
a "new version" that doesn't come from the same maker. Signing is recommended, not required, and a lost key never
locks anyone out.

The manager tells you when there is a newer version and, if you click *Update now*, replaces itself and starts
again; it accepts only releases signed with our key. *Check for updates on start* in Settings turns the looking off,
and `gdimm-cli update-check` looks from the command line (the mod kit doesn't update itself).

## Licence

MIT: see [LICENSE](LICENSE). Mods and plugins are their authors' own.

## Building

Needs the .NET SDK 10.

```
dotnet test tests/Gdimm.Tests     # 613 tests, about forty seconds
scripts/publish.sh                # dist/GDIMM-<version>-windows and -linux: one file each, nothing to install
scripts/modkit.sh                 # after publish: the kit for mod makers, for Windows and for Linux: gdimm-cli with the
                                  # guides, the examples, the games' pictures and the plugin API (docs/MODKIT.md is its README)
scripts/release.sh                # tests, publish, modkit, and the files of a release in dist/release-<version>;
                                  # with --publish also the tag and the release on GitHub
examples/build.sh                 # the example mods as packages, in work/packages
plugins/ats-convoy/build.sh       # the ATS plugin as a package (needs ../American Truck Sim)
plugins/supcom2-support/build.sh  # the Supreme Commander 2 plugin; its README says how the 13 mods are converted
scripts/publish.sh --tag          # publish, and mark the commit as this version in git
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
| `src/Gdimm.Cli` | `gdimm-cli`, the command line |
| `src/Gdimm.App` | `GDIMM`, the window (Avalonia) |
| `src/Gdimm.Plugin.Api` | what a plugin is written against |
| `plugins/ats-convoy` | the ATS convoy launcher as a plugin: its page, around the launcher's own logic from `../American Truck Sim` |
| `plugins/supcom2-support` | Supreme Commander 2: the plugin that makes the game's `.enc` stamp, and the converter for mods made for the old SupCom 2 Mod Manager |
| `tests/Gdimm.Tests` | each test builds a pretend game in a temporary folder |
| `examples/` | manifests for mods we already have; their files come from `../Third-Party` |
| `art/` | the games' icons and banners that go into our packages; `art/make.sh` makes them, and [`art/README.md`](art/README.md) says where each comes from and how to find them for a new game |
| `games.json` | the ids we use for games; `gdimm-cli pack` checks mods against it |

## Status

Tested, in the sandbox and by the tests, on Linux:

- Install, update and removal; shared files; conflicts; requirements; settings; byte patches, pattern
  patches and deltas; files the player may edit; steps that depend on the platform or a setting.
- What happens after Steam's Verify, a game update, and a deleted mod file.
- An Apply that is cut short and picked up from its journal (one case), and a damaged package found
  in the middle of an Apply.
- The Proton DLL override, against a prefix made by the real Wine: Wine reads the value, and after
  "All off" it is gone.
- The window, driven with real clicks and key presses on a hidden screen: every page in light and
  dark, switching mods, the key picker, Apply, the document reader's filter; both fingerprints copied by
  button, by double click and by dragging with Ctrl+C, and pasted back; choosing an icon and a banner,
  and finding them again after a restart; the pages from 820 to 1920 wide.
  Text rendering was measured there, on a hidden screen given this desktop's settings; how it looks
  on a real monitor is for eyes to judge.
- A game that isn't on Steam: the BFME2 example against the real install, **as a dry run** (the game
  and its prefix were found and the change was planned; nothing was written).
- Updates: a feed on a local web server, checked, downloaded and installed from the window and from
  the command line.
- Plugins: the ATS plugin packed, added and loaded by the published single-file build. Its page,
  reading only, against the real install: it found the game, read a real convoy save's perks, listed
  the owned DLC, and read a crew code made by the Python launcher.
- The Windows builds, **on Windows 11 in a virtual machine** (0.7.0 and 0.8.0, 2026-12-30): a mod with
  every kind of step gives the same fingerprint and the same files as on Linux, and the same build id
  when packed there; all off is exact; a game found by a `look_in` folder and by a registry key in the
  32-bit view; Apply without administrator rights into Program Files is refused with a sentence and
  changes nothing; a locked file is named. `GDIMM.exe` shows its pages in the light theme, and a
  plugin's buttons started an .exe, a .bat and a program set to run as administrator (Windows asked
  first). No real game was run there.
- Supreme Commander 2: the 13 mods converted from the old manager's packages, and the ten that were
  in a live game applied to a copy of the game's original files. The exe and the six added archives
  came out identical to the live game; in `lua.scd` and `ui.scd` every entry is identical, and the
  `.enc` stamp is accepted by the old manager's own check. All off gives the originals back byte for
  byte. Done with the published single-file command line and the plugin loaded into it; the Windows
  build did three of the mods and the plugin under Wine.

Not tested:

- **On real Windows**, by this project's own checks. (Version 0.2.0 was used there by us and worked;
  0.3.0 and the Supreme Commander 2 mods have not been.)
- **With a real game.** No real install was changed by these checks, and no game was started with
  files this manager built. For Supreme Commander 2 the files are the same as ones the game has been
  run with, which is strong but is not the same as starting it.
- **The ATS plugin's buttons that write or start**: "New from a singleplayer save", "Save perks" and
  "Start the game". They call the launcher's own tested functions, but were not pressed here.
- **A feed on GitHub.** Only a local web server and a folder were used.
- **A plugin on real Windows.** The Windows build loads and uses one under Wine.

Not built yet (see the design notes for each): archive formats that aren't zips (Unity bundles,
Unreal `.pak`, SCS files), profiles (several sets of switches per game), signed packages, asking for administrator
rights on Windows, opening a `.gdimod` by double-click, a free-space check.
