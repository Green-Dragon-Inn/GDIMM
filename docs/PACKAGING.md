# Packaging a mod for GDIMM

For whoever turns a finished mod into something friends can install, a person or an agent. It says what the
manager does for a mod, how to make the package, and how to check it before it is handed out.

The reference for every field is [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md). The `mod.json` of eight mods
that are in use are in [`../examples/`](../examples).

## What the manager is, in one paragraph

GDIMM (Green Dragon Inn Mod Manager) is the one program our friends use to install our mods, on
Windows and on Linux. A mod is **one `.gdimod` file**. A friend drops it on the window, switches it
on and presses Apply. The manager finds the game, puts the mod's files in, keeps what it replaces,
and "All off" puts the game back exactly as it was. A project that would otherwise ship an install
script, a `.bat`, or a small Python window should ship a `.gdimod` instead.

## What the manager already does, so the mod doesn't have to

Don't build any of this into a mod or its installer. Declare it in `mod.json` and the manager does it.

| The manager does | You declare |
|---|---|
| Finds the game through Steam on Windows and Linux; asks for the folder once if it isn't a Steam game | `game` |
| Tells the Windows game on Linux (Proton) from the game's own Linux version, and uses the right folders for each | a probe file; `when` on steps |
| Copies files in; keeps every game file it replaces and puts it back when the mod goes | `copy`, `remove` |
| Adds a mod's lines to a list the game reads (plugins, paths, arguments), beside those of other mods and the player's own | `lines` |
| Patches the game's exe from the original each time, so mods combine and come out cleanly | `patch`, `delta` |
| Replaces files inside the game's zip-style archives (`.scd` and the like); several mods share one archive | `archive` |
| Has a plugin make the checksum or signature file a game checks its archive against | `derive` |
| Leaves a config file the player edited alone, through updates and removal | `copy` with `"mode": "config"` |
| Shows the mod's settings in its window and writes them into the mod's ini, or into an archive the game loads | `settings` + `ini` or `archive` |
| Lets the player pick a hotkey by pressing it; writes the key code or name the mod expects | a setting of type `key` |
| Makes Proton load a `winhttp.dll`/`version.dll`/`dinput8.dll` mod, so there is no launch option to paste | `dll-override` |
| Refuses to change a running game; notices Steam's Verify, a game update, an antivirus deletion, and repairs with Apply | nothing |
| Checks requirements and conflicts between mods; switches on what a mod needs | `requires`, `conflicts` |
| Gives players a fingerprint to compare, so they know they have the same mods before they play together | `multiplayer` |
| Shows the game with its own icon and banner | `game.icon`, `game.banner` |
| Keeps the versions a player was given (the older ones up to a limit); going back to an older one is a choice in the window | a proper `version` |
| Shows the mod's readme and reference texts in its window | `docs` |
| Offers newer versions from where you publish them | `updates` |

One package serves Windows and Linux. Don't make two.

## Is it a mod, a plugin, or neither?

| The thing | Make |
|---|---|
| Puts files into the game, replaces or patches the game's files, writes settings | a **mod** (`.gdimod`). This guide |
| Needs to read or edit saves, exchange codes between players, start the game in a special way, show its own page of controls | a **plugin** (`.gdiplugin`): [PLUGINS.md](PLUGINS.md). Often a mod for the files plus a plugin for the rest |
| Changes entries *inside* one of the game's archives | a mod, when the archive is a zip under another name (SupCom `.scd`): the `archive` step. For other formats (Unity bundles, Unreal `.pak`): not possible yet. Say so; it needs a step added to the manager, not a script next to the package |
| Has to rewrite a checksum or signature the game checks | a mod with a `derive` step, plus a small plugin that knows how the game makes it ([`examples/supcom2-support`](../examples/supcom2-support) is one) |
| A development tool, a crash logger, a test harness | nothing. It isn't something friends install |

A package can't run code, on purpose. If the mod seems to need an install-time script, look again
at the steps below: copying, patching, writing ini values and platform conditions cover every
installer we have written so far.

## The short way

```
mymod/
  mod.json            what the mod is, and the steps that put it into the game
  files/...           the mod's files, in any layout you like
  docs/README.md      optional: what the player reads in the manager
```

```
gdimm-cli init mymod                        # writes an example mod.json and files/
gdimm-cli try mymod                         # installs it into a pretend game, shows what happened, removes it, checks nothing is left
gdimm-cli pack mymod -o dist/               # a test build:  My-Mod-1.2.0-dev.1a2b3c4d.gdimod
gdimm-cli pack mymod -o dist/ --release     # the file for friends:  My-Mod-1.2.0.gdimod
gdimm-cli inspect dist/My-Mod-1.2.0.gdimod
```

`gdimm-cli` here is the program in the mod kit: `./gdimm-cli` on Linux, `.\gdimm-cli.exe` on Windows,
from the kit's folder. `gdimm-cli version` says which build it is ("0.8.9 (1a2b3c4)": the version and
the commit it was made from). `gdimm-cli help` lists everything, and a command with `--help` explains
that one.

A minimal `mod.json`:

```jsonc
{
  "format": "gdimm-1",
  "id": "overlord2.cheatmenu",           // game.mod, see "Choosing the mod's id". It can never change once friends have the mod
  "name": "Developer Cheat Menu",
  "version": "1.0.0",
  "authors": ["NorthernCalamari"],
  "description": "One paragraph for players: what the mod does.",
  "game": { "steam_appid": 12810, "name": "Overlord II", "probe": "Overlord2.exe" },
  "multiplayer": "local",                // everyone | host | local
  "install": [
    { "op": "copy", "from": "files", "to": "{game}" }
  ]
}
```

This one is real: [`examples/overlord2-cheatmenu`](../examples/overlord2-cheatmenu) has its whole
`mod.json`, with settings and documents.

## Choosing the mod's id

The id is how every manager knows the mod: a file with the same id, for the same game, is another
version of it. Players never have to see it, and it can never change: a mod with a new id is a new mod,
and the old one stays beside it.

Write it **`game.mod`**: a short name for the game, a dot, and a name for the mod, in `a-z 0-9 . _ -`.
For example `gome.randomai`, `overlord2.cheatmenu`, `voidcrew.cosmetic-unlocker`,
`bfme2.linux-sync-fix`.

- **The game's part.** If a mod for the game exists, here or anywhere, take what it uses. For a game
  that isn't on Steam, take its id from `games.json` (`bfme2`). For any other nobody hands it out, and
  `games.json` doesn't list it: take what players call the game for short (`gome` for Guardians of
  Middle-earth), or its name without the spaces (`voidcrew`).
- **If nobody has named the game yet**, you are the first, and the next maker will follow you. Nothing
  breaks when two makers choose differently: which game a mod is for is said by `game` alone, and both
  mods stand under the one game. It only looks untidy. (`gdimm-cli` also takes that part as the game's
  name: `gdimm-cli list gome`.)
- **The mod's part** has to be one that no other mod for the game has. If somebody else could call
  theirs the same (`fov`, `textures`), put your name into it: `voidcrew.calamari-fov`.

`gdimm-cli init` can't know any of this: it writes `thegame.mymod`. Put both parts right before you hand
anything out. Since nobody hands out ids, two makers can still meet. A player who adds a file with the
id of a mod they have, but under another name and from other authors, is asked whether it is the same
mod.

## Naming the game

This is the part that is easy to get wrong and expensive later: every mod for a game must name it the
same way, or players see two games.

- **A Steam game**: `"steam_appid"` is the number in its store address. **Look it up, don't
  remember it**: `gdimm-cli steam` lists the games installed here with their numbers; otherwise the store
  page. Two of the numbers first written from memory in this project were wrong.
- **A game that isn't on Steam**: `"id"`, taken from `games.json` in the kit (`gdimm-cli known` prints
  it). If the game is listed, use that id. If it isn't, choose one, and **send us the line that
  `gdimm-cli pack` prints before the mod is released** (an issue at
  <https://github.com/Green-Dragon-Inn/GDIMM/issues>), so that it is in the next kit and nobody else
  names the game differently. `pack` refuses a mod that names a listed game some other way. (If it is
  right, and really another game that has a file or a name in common: `pack --new-game`.)
- **Where it usually is** (`"look_in"`, for a game that isn't on Steam): the places its installer puts
  it, so the player doesn't have to find the folder: a registry value the installer writes, the folder
  in Program Files, the folder a well-known repack uses. The manager looks in exactly those and nowhere
  else. Forms and an example: [A game that isn't on Steam](PACKAGE_FORMAT.md#a-game-that-isnt-on-steam).
- **`probe`**: a file that is always in the game's folder and in no other game's, normally its exe,
  as a path from the game folder (`x86/GOME.exe`). It is how a wrong folder is noticed. Ending in
  `.exe` is also how the manager knows, on Linux, that the game runs under Proton. A game with a
  Windows and a Linux version lists both: `["bin/linux_x64/amtrucks", "bin/win_x64/amtrucks.exe"]`.
- `"tested_builds": ["26010708"]` (Steam build ids, from `gdimm-cli steam`) makes the manager warn on
  another build. It doesn't refuse. When the mod is held after a game update, the player is told them, too.

**The game's pictures.** Add `"icon": "art/icon.png", "banner": "art/banner.jpg"` to `"game"`. Ours are
in [`../art/`](../art), a folder per game, 128×128 and 924×348: use those, so that every mod for a game
brings the same ones. For a game that isn't there, [`art/README.md`](../art/README.md#a-new-game) says
how to find some. Without any, the game's tile has a colour and its initials. Sizes and limits:
[PACKAGE_FORMAT.md](PACKAGE_FORMAT.md#the-games-icon-and-banner).

## The steps, by what you are trying to do

Steps run in order. Paths start with a folder: `{game}`, and for Windows games `{documents}`,
`{appdata}`, `{localappdata}`, `{locallow}` (on Linux these are inside the game's Proton prefix); for
a game's Linux version `{config}` and `{data}`. Use `/`.

**Add or replace files.** The whole of a package folder, or one file:

```json
{ "op": "copy", "from": "files", "to": "{game}" }
{ "op": "copy", "from": "files/cheatmenu.asi", "to": "{game}/cheatmenu.asi" }
```

A game file that is replaced is kept and comes back when the mod is switched off. You don't write
any backup logic. When your file only fits one version of the game's, give the step
`"expect": ["<sha256 of the original>"]` and the mod `"min_manager": "0.8.0"`: after a game update the
mod is refused, instead of putting the old file over the new one. That works for a step that copies a
single file, and for `remove`. Without it, a mod that replaces or removes a file which a Steam update
changed is held: it is kept out of the game until the player applies it anyway or adds a newer version.
So after a game update, release a new version, with `tested_builds` or `expect` for the new game.

**A loader mod (BepInEx, UnityDoorstop, an ASI loader, a proxy DLL).** Copy the loader and the
plugin, and tell Proton to load the proxy:

```json
{ "op": "copy", "from": "files/BepInEx", "to": "{game}/BepInEx" },
{ "op": "copy", "from": "files/winhttp.dll", "to": "{game}/winhttp.dll" },
{ "op": "copy", "from": "files/doorstop_config.ini", "to": "{game}/doorstop_config.ini" },
{ "op": "dll-override", "dlls": { "winhttp": "native,builtin" } }
```

`dll-override` does nothing on Windows and is what replaces "paste `WINEDLLOVERRIDES=...` into the
launch options" on Linux. Name the DLL without `.dll`. Use the loader's own released files unchanged
where you can: antivirus programs know them, and they don't know a proxy DLL we built.

When several mods for a game bring the same loader, either make the loader a mod of its own that the
others `require`, or let each bring the identical file: the same file from two mods is shared.
Different contents for one path is a conflict and the two can't be on together,
unless the player ranks them or one names the other in `overrides`.

**A config file the player may edit**, when the mod has no settings in the manager. The same mode is for
anything else in a folder where the player has files, too: [Files in folders that aren't only
yours](#files-in-folders-that-arent-only-yours).

```json
{ "op": "copy", "from": "files/MouseFix.ini", "to": "{game}/x86/mods/MouseFix.ini", "mode": "config" }
```

**Settings in the manager.** Declare them, and write them into the mod's ini:

```jsonc
"settings": [
  { "id": "menu_key", "label": "Open or close the menu", "type": "key", "default": "F8", "section": "Hotkeys" },
  { "id": "unit_cap", "label": "Unit cap", "type": "integer", "default": 500, "min": 100, "max": 9000 },
  { "id": "fog",      "label": "Fog of war", "type": "boolean", "default": true },
  { "id": "mode",     "label": "How the game is shown", "type": "choice", "default": "fullscreen",
    "choices": [ { "value": "fullscreen", "label": "Fullscreen" }, { "value": "windowed", "label": "A window" } ] },
  { "id": "exclude",  "label": "Guardians bots never get", "type": "text", "default": "", "note": "Comma separated." }
],
"install": [
  { "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini" },
  { "op": "ini", "file": "{game}/mod.ini", "set": { "Rules": { "UnitCap": "{setting.unit_cap}", "Fog": "{setting.fog}" },
                                                    "Keys":  { "Menu": "{setting.menu_key}" } } }
]
```

Write labels for a player, not for the ini (`"Open or close the menu"`, not `OpenMenuKey`). A
boolean is written `1`/`0` unless the setting says `"true": "on", "false": "off"`. A `key` is
written as the Windows key code (`119`), or with `"write": "name"` as `F8`. Settings a mod reads from
a file that only the mod writes need no `copy`: an `ini` step makes the file.

**A line in a list** the game or its launcher reads: active plugins, load paths, arguments. Don't
`copy` the whole list, or no two mods for the game can be on together:

```json
{ "op": "lines", "file": "{game}/plugins.txt", "add": ["MyMod.esp"] }
{ "op": "lines", "file": "{game}/Engine.ini", "section": "Core.System", "add": ["Paths=../../../MyMod/Content"] }
```

`ini` sets one value for a key; `lines` is for a key that stands there several times. It needs
`"min_manager": "0.8.0"`, like `expect` on a `copy` and `overrides`. (`pack` says so when it is missing.)

**Change a few bytes of the game's exe.** By position, or by pattern so it survives a game update:

```json
{ "op": "patch", "file": "{game}/bin/Game.exe", "expect": ["<sha256 of the original: gdimm-cli sha256 FILE>"],
  "bytes": [ { "offset": 8988047, "old": "0f84c0020000", "new": "eb5690909090", "name": "extra armies" } ],
  "find":  [ { "pattern": "0f 84 ?? ?? 00 00 8b c1", "replace": "90 e9 ?? ?? 00 00 ?? ??" } ] }
```

**A heavily modified exe.** Never ship the exe. Ship the difference:

```
gdimm-cli delta original/Game.exe modified/Game.exe -o mymod/patches/Game.exe.gdelta
```
```json
{ "op": "delta", "file": "{game}/Game.exe", "patch": "patches/Game.exe.gdelta" }
```

It only applies to exactly the original it was made from, and the manager says "made for a
different version" otherwise. For a mod that supports several versions of the game, make a delta from
each and list them (since 0.8.0): `"patch": ["patches/1.0.gdelta", "patches/1.1.gdelta"]`.

**Change files inside one of the game's archives** (when `unzip -l` can list it):

```json
{ "op": "archive", "file": "{game}/gamedata/lua.scd", "expect": ["<sha256 of the original archive>"],
  "replace": [ { "entry": "lua\\common\\GameColors.lua", "from": "entries/GameColors.lua" } ] }
```

Ship only the entries you change, never the archive. Two mods can change different entries of one
archive. If the game checks the archive against a stamp file, add a `derive` step and the plugin
that makes the stamp; for Supreme Commander 2 see [`examples/supcom2-support`](../examples/supcom2-support).

**Hand settings to a game that only reads its archives:**

```json
{ "op": "archive", "file": "{game}/gamedata/zz_settings_mymod.scd", "create": true,
  "add": [ { "entry": "lua/settings/mymod.lua", "text": "unit_cap = {setting.unit_cap}\n" } ] }
```

**Take a game file away** (an intro video, a file that gets in the way): `{ "op": "remove", "file":
"{game}/movies/intro.bik" }`. It comes back with All off.

**Only on one system, or only with a setting:**

```json
{ "op": "copy", "from": "windows/dinput.dll", "to": "{game}/dinput.dll", "when": { "platform": ["windows"] } },
{ "op": "dll-override", "dlls": { "ddraw": "native,builtin" }, "when": { "setting": { "mode": "windowed" } } }
```

`platform` is `windows`, `proton` (the Windows game on Linux) or `linux` (the game's own Linux
version).

## Who needs it: `multiplayer`

| | Means | Fingerprint (Multiplayer) |
|---|---|---|
| `"everyone"` | every player in a game needs the same build with the same settings, or it goes out of sync or refuses to connect | counted |
| `"host"` | only the host needs it: friends without it can join, and nothing is wrong | not counted |
| `"local"` (default) | changes only one's own game or screen | not counted, unless it changes a file that an `"everyone"` mod also puts or changes |

Fingerprint (All Mods) counts all three kinds.

Get this right. `everyone` on a cosmetic mod makes friends' fingerprints differ for no reason;
`local` on a mod that changes the simulation lets them start a game that will break.

**`host` leaves the multiplayer code as it is.** A host with the mod and a friend without it see the
same Fingerprint (Multiplayer), and when they compare, the manager says "You can play together". That is
right when all that the mod changes is decided on the host's PC: what the bots do, the rules of a lobby,
a server's settings. It is wrong when the friend's game has to have something too: a map, a unit, a file
that the game compares. Then it is `everyone`, also when the host is the one who chooses the map. If you
don't know, join a friend's game with the mod on one side only, and then the other way round. A `host`
mod isn't counted even when it changes a file of an `"everyone"` mod; a `local` one is.

A hotkey or a UI scale in an `"everyone"` mod would make friends' codes differ as soon as one of them
changes it. Mark it `"personal": true`. Only do that when the game plays the same with any value: the
manager then tells friends that they can play together.

Neither code says anything about Steam Workshop items or the player's own files: see below.

## Files in folders that aren't only yours

Some folders are also written to by others: the player's own maps or saves, files that the game makes or
rewrites, a folder that Steam's cloud keeps the same on several PCs, one that the game fills from the
Workshop. A mod can put files there. What happens when somebody else's file has the name of one of
yours, or something else changes yours, is decided by the step's `mode`:

| | `"replace"` (without a `mode`) | `"config"` | `"new"` |
|---|---|---|---|
| A file of that name is there already | It is put aside, and the mod's takes its place. It comes back when the mod goes | It stays. The mod's file isn't put in, and switching the mod off leaves it alone | The mod can't be applied, and the player reads which files are in the way |
| …and it is the same, byte for byte | Nothing to do. It stays when the mod goes | the same | The mod can't be applied |
| The mod's file is as it was when the mod goes | It is taken out | It is taken out | It is taken out |
| The game or the player **changed** the mod's file | The next Apply puts the mod's back in. The changed one is kept, and is there again when the mod goes | It is the player's from then on: no Apply, no update and no switching off touches it | as `replace` |
| …and there had been a file before the mod | That first one doesn't come back into the folder. It is moved out of it and kept: see below | can't be: the mod's was never put in | can't be |
| The mod's file was **deleted** | The next Apply puts it in again. A file from before the mod still comes back when the mod goes | The next Apply puts it in again | The next Apply puts it in again |

A file that was there before the mod is never thrown away. One that can't go back, because something has
written over the mod's file since, is put into the `set-aside` folder in the manager's own folder, by
game, day and time; Apply and `gdimm-cli status` say where, and Settings has a button that opens it. But
the player has to fetch it from there by hand, so don't choose a mode that counts on it. (The one thing
that isn't kept is the game's own old version of a file that a Steam update has replaced.)

**For maps, blueprints, saves and the like that stand beside the player's own, and for a folder that
Steam's cloud syncs, use `"config"`**:

```json
{ "op": "copy", "from": "files/maps", "to": "{documents}/My Games/The Game/Maps", "mode": "config" }
```

It is the only one of the three that never moves a file of the player's. `replace` is for files that are
the game's or your mod's alone. `new` is for when your mod is no use unless the file is exactly yours,
and it is better that the player is told than that somebody's file moves.

What to know with `config`:

- **Choose names that nobody else has**: `calamari_harbour.map`, not `map1.map`. Since a file that is
  there stays, a player who has another `map1.map` gets a mod that is on and whose map is missing. The
  manager names the file in its notes ("Show details" in the window, `gdimm-cli status`), which not
  everybody reads.
- **A file the player changed isn't updated.** When a new version of the map has to arrive, give it a
  new name (`calamari_harbour_2.map`).
- **Files that belong together are looked at one by one.** When a map is two files (`harbour.map` and
  its `harbour.txt`) and the player changed one, an update brings the new one of the other, and
  switching the mod off takes only the other away. The same goes for a pair of which one name was taken.
  That is true of every mode. Keep to one file if the game lets you, or name them so that neither can be
  anybody's.

**Steam's cloud** copies such a folder to the player's other PCs, and the manager knows nothing about
that. Its record of what it put where is in the game's folder on this PC. So on the other PC your files
are there without the mod, and they are the player's own as far as that PC's manager can tell. Switching
all mods off takes them out of this PC's folder. What the cloud makes of that is its own business: it
may delete them on the other PC too, or bring them back here, and a file that comes back stays, since it
isn't on record any more. Say in your readme which files the mod brings, so that a player can delete
them by hand.

**A program that rewrites its settings file** (BepInEx does at every start) counts as having changed
it: a newer version's `config` file is then not put in, and the plan names it. Set the values you need
with an `ini` step.

**A file can't have the name of another mod's folder**, or the other way round: that is refused.

### The Steam Workshop

The manager doesn't see Workshop items. It doesn't list them, switch them, compare them or look for
conflicts with them, and a mod can't put anything into the Workshop's folder
(`steamapps/workshop/content/…`): every path begins with one of the folders above and can't leave it.
Workshop items and mods can be in one game together, as far as the game itself goes along with that.
Before you package something for such a game, find out which of two things it does:

- **It reads the items where Steam puts them.** Then your files and theirs are in different folders, and
  can only meet by what the game calls them.
- **It copies them into a folder of its own**, often the same one that the player's own maps are in.
  Then treat that folder as a shared one, as above: `config`, and names that no item has.

To find out, subscribe to an item, start the game, and look whether its files turn up in the game's
folder or in Documents.

If the game knows its content by an id or a name inside the file (a map's id, a mod's GUID), that must
not be one that a Workshop item has either, and not that of your own upload of the same thing: with both
there, which one the game takes is up to the game. So tell players to have one or the other.

**Equal fingerprints say nothing about either.** They are made from the manager's mods: which builds are
in, with which settings. Two friends with the same code can have different Workshop items and different
files of their own, and a file that stayed because of `config` isn't in the code. If the game needs the
same items on both sides, say so in the readme.

**If your mod adds a container of its own** (`.scd`, `.pk3`, a `.pak` that is a zip, or EA's `.big`),
GDIMM looks at the list of what is inside (since 0.9.5). When another mod's container has a file of the
same name with other contents, the player gets a note that names both mods. Nothing is refused, because
overriding by name is often meant. A readme or a `modinfo.json` at the top of a container doesn't count.
Containers with other endings are not looked into.

**If your mod is a loader**, name the folders it loads from in `loads_from`. A plugin that somebody put
there by hand keeps loading when every mod is off, and two friends with the same code can differ by it.
The manager then says which files those are.

## Versions

- `version` is required: one to four numbers and an optional label, `1.2.0`, `0.5.1`,
  `2.0.0-beta1`. No `v`, no words.
- The version in `mod.json` is the **next release**. After releasing 0.5.1, raise it to 0.5.2 before
  going on.
- `gdimm-cli pack DIR` makes a **test build** and labels it: `0.5.2-dev.1a2b3c4d`. The last part is
  made from the mod's contents, so every different test build has its own name.
- `gdimm-cli pack DIR --release` makes the file for friends and records it in
  `.gdimm-releases.json` in the mod's folder. **Commit that file.** Releasing a version number again
  with other contents is refused. `--bump patch|minor|major` raises the version in `mod.json` first.
- When the mod's folder is in a git repository, the commit is stamped into the package.
- Packing the same mod again with other pictures or texts needs a new number, too. Somebody else's mod, or one whose
  own program shows its version, gets a fourth number: `1.5.0.1`.

On the player's side, **the versions they were given are kept** (older ones up to a limit that the
player sets, 500 MB for each mod at first; the one in use, the newest and the one before it always).
Dropping a file on the window makes that the version in use, whether it is newer or older than what was
there, and Apply puts it in the game. Under "Version" in the mod's details any kept version can be
chosen. So:

- An update is: send the new file.
- A regression is: tell them to choose the previous version (or send the old file again).
- Several builds to test are: several test builds, dropped in one after the other. They stand side by
  side and can be switched between. For two of one number the manager says which was made later, by the
  files' dates.

The fingerprint follows the build that is in the game, so two friends on different versions see
different fingerprints.

`"made_for"` is the game's version as the game itself shows it, in its menu or its patch notes:
`"0.219.14 (Ashlands)"`. It is for people to read and decides nothing; `tested_builds` and `expect` are
what the manager goes by.

## Documents and updates

```jsonc
"docs": [ { "title": "README", "file": "docs/README.md" }, { "title": "What each cheat does", "file": "docs/cheats.md" } ],
"updates": "https://github.com/OWNER/REPO/releases/latest/download/feed.json",
"after_install": "F8 in a level opens the menu."
```

- `docs` are Markdown files in the package. The player reads them in the manager, with a filter
  that works on long tables. Write the readme for the player: what the mod does, how to use it, what
  to know. Not how it was built. They are not copied into the game.
- `after_install` is one line shown the first time the mod is applied: the key to press, the menu
  to look in.
- `updates` names a feed. `gdimm-cli feed FOLDER` writes `feed.json` for a folder of released files;
  upload it next to them. Leave `updates` out if there is nowhere to publish yet.
- Players get it by address: tell them "In GDIMM, paste `https://github.com/OWNER/REPO` under
  Downloads". That takes the latest release: what its `feed.json` lists, or without one its `.gdimod`
  and `.gdiplugin` files (keep the names `pack` gives them: newer versions are recognised by them). The
  address of a `feed.json` or of one file, on any https server, works too.

## Check it before handing it out

```
gdimm-cli try mymod                                    # a folder, or one or more .gdimod files
gdimm-cli try a.gdimod loader.gdimod                   # a mod with the mod it requires
gdimm-cli try mymod --from "/path/to/the real game"    # for mods that patch or replace the game's own files
```

`try` builds a pretend game in a temporary folder with a pretend Proton prefix and no Steam. It adds
the mods, switches them on, shows every change Apply makes and the fingerprint, switches everything
off, and compares the folder with how it was. It ends with `All off: ... exactly as they were. OK.`
or says what is wrong. **It reads the folder named by `--from` and writes nothing there**: it copies
only the files the mods work on.

`try` runs as the system it is run on. On Linux a Windows game is tried as "the Windows game on
Linux", and steps for `"platform": ["windows"]` are reported as not tried.

Settings are tried at their defaults. A mod whose steps all wait for a switch that is off changes
nothing then, and `try` says so and doesn't end in OK. Try the other values, too:

```
gdimm-cli try mymod --set big_maps=on                  # a switch takes on and off; --set can be there several times
gdimm-cli try a.gdimod b.gdimod --set some.mod.big_maps=on     # with several mods: the mod's id, a dot, the setting
```

It doesn't end in OK either when the game has the mod's files already, exactly as they are: then nothing
was put in, and nothing could be taken out. The folders outside the game (`{documents}`, `{config}`, …)
are pretend ones in a `try`, and are compared like the game's.

Do not test by installing into a real game folder unless the person you work for asked for that.
`gdimm-cli try mymod --keep` leaves the pretend game there and says how to open the manager's window on
it: [Trying it without touching your games](MODKIT.md#trying-it-without-touching-your-games) has the
rest.

`pack` refuses a mod with a mistake in it, and so do `try` and `inspect` on a folder. Besides the form of the
`mod.json` it looks for:

- a key the format doesn't know, and a file that a step or `docs` names and that isn't in the package;
- a step that could never do anything: a `when` that waits for a value the setting never has, a delta or a
  packed entry that can't be read;
- `{setting.x}` for a setting the mod doesn't have, written another way (`{settings.x}`, `{setting x}`,
  `{setting:x}`), or in a place where nothing is put in for it. It works in the values of an `ini` step, the
  lines of a `lines` step and the `text` of an entry that is added to an archive, and nowhere else: not in a
  path, a section's or a key's name. There, write one step for each value, with `when`;
- a path in a folder that doesn't exist: `{gamedir}` for `{game}`, `{docs}` for `{documents}`;
- two `copy` steps that put different files in one place, when both are done. A step that is done in fewer
  cases than the one before it is fine: that is how a setting swaps a file.

Two things it only notes, because they may be meant: a setting that no step and no `when` uses, and
files that no step, document, icon or banner uses. What begins with a dot isn't packed at all. A
finished `.gdimod` isn't checked for any of the mistakes that leave it usable.

**Licences.** When you hand on somebody else's loader or library, its licence usually has to go with it.
Put its text into the package, under a name that begins with `LICENSE`, `LICENCE`, `COPYING`, `NOTICE`
or `THIRD-PARTY-NOTICES`: `licences/LICENSE-BepInEx.txt`, `licences/LICENSE-dgVoodoo.txt`. Nothing has
to use such a file and `pack` says nothing about it. A name that begins another way
(`BepInEx-LICENSE.txt`, `OFL.txt`) gets the note, which ends in "or leave it out". Don't leave it out:
rename it, or name it in `docs`, where the player can read it in the manager. A licence is only put into
the game's folder when a step copies it; do that when it asks to stay beside the files.

What `try` can't tell you is whether the game runs with the mod. That is still tested the way the
project tests its mod.

## What the player sees when your mod meets another

Most mods never meet. When yours and another bring the same file, setting, archive entry or file for a
plugin with different contents, nothing is changed in the game, and the player is asked: *Whose is used?
Lib A, Lib B and Lib C install the same files, with different contents: lib.dll*, with a button for each.
They see each mod's version, the file's size and, for a DLL or EXE, its file version. So give your DLLs
a file version that goes up.

- **The same contents** are no conflict. Ship the library's released file unchanged.
- **After the choice**, yours is used or left out for that thing only. The rest of your mod goes in
  either way, so it should still work with the other mod's copy.
- **If your mod also patches or edits the file it copies**, its copy can't be left out. The player is
  only offered yours, and two such mods can't be on together. Ship the finished file instead.
- **If yours is made to go over another mod**, name that mod in `overrides`: then nobody is asked, unless
  the player has ranked both.
- **If the two really can't work together**, use `conflicts`. One side is enough, and the player is then
  offered no choice.
- **Never asked about:** two patches of the same bytes, two deltas, a copy against a remove. One of the
  mods has to be switched off.
- **The same DLL in two mods' own folders** (`plugins/A/JsonLib.dll`, `plugins/B/JsonLib.dll`) goes in
  twice, with a note that many loaders use only one. Better: depend on a mod that brings the library
  (`requires`).
- **Friends** whose priority differs get another fingerprint, and comparing the two lists says which mod
  wins where.
- **Keep `authors` the same from version to version.** A file with your mod's id that names none of the
  earlier authors is asked about before it is added.

`gdimm-cli on` switches on what a mod needs, as the window does; it goes off again with the last mod
that needed it.

## When the game goes by an order

Many games load every file in a folder by the alphabet, and of two that change the same thing one wins.
Don't name your file `zzz_MyMod`: let GDIMM number it (since 0.9.5). For an Unreal game:

```json
"load_after": ["big.overhaul"], "min_manager": "0.9.5",
"install": [
  { "op": "copy", "from": "files/MyMod_P.pak", "to": "{game}/Game/Content/Paks/~mods/{order}_MyMod_P.pak", "order": "~mods" }
]
```

For a mod with .utoc and .ucas, write one step for each, with the same `order`. Name the order after the
folder, and use the name that the game's other mods use: two names are two orders that know nothing of
each other. A mod without a number stands where its own name puts it. If the game uses the *first* file,
the loader says `"orders": { "NAME": { "wins": "first" } }` and the others `require` the loader. Test
which one wins in your game. `gdimm-cli order GAME` shows the order and why;
`gdimm-cli rank GAME ID over ID` changes what the mods leave open.

## The mod needs the game started in a certain way

Don't tell players to paste launch options. Say it in the mod, and GDIMM's Play does it.

**An argument**, as many strategy games want it:

```json
"min_manager": "0.9.3",
"install": [ { "op": "copy", "from": "files", "to": "{game}/Mods/My" },
             { "op": "launch", "args": ["-mod", "Mods/My"] } ]
```

If the game takes a path from its own folder, write it like that and not with `{game}`: it is shorter
and the same on every PC.

**BepInEx in a game's Linux version.** Its start script has to run before the game:

```json
"min_manager": "0.9.3",
"install": [ { "op": "copy", "from": "BepInEx", "to": "{game}/BepInEx" },
             { "op": "copy", "from": "doorstop_libs", "to": "{game}/doorstop_libs" },
             { "op": "copy", "from": "start_game_bepinex.sh", "to": "{game}/start_game_bepinex.sh", "executable": true },
             { "op": "launch", "through": "{game}/start_game_bepinex.sh", "when": { "platform": ["linux"] } } ]
```

The script must begin with `#!` and start what it is given (`exec "$@"`), as the ones for Steam's
`%command%` do. For the Windows version under Proton use `dll-override` instead. Try it with
`gdimm-cli play GAME --dry-run`, which shows what would be started. Say in the description that the mod
loads only when the game is started from GDIMM.

## Letting players import ordinary zips for your game

Most mods in the world are plain zips. If your mod is a loader, you can say how zips made for it are
laid out, and players can then drop them on the window (since 0.9.5). Add an `imports` block. It changes
nothing about your own mod and needs no `min_manager`: managers before 0.9.5 pass it over.

```json
"imports": [ {
  "kind": "bepinex",
  "community": "valheim",
  "when_has": ["**/*.dll"],
  "stands_for": ["denikson-BepInExPack_Valheim", "BepInEx-BepInExPack*"],
  "rules": [
    { "from": ["BepInEx/plugins/**", "plugins/**"],   "to": "{game}/BepInEx/plugins/{name}" },
    { "from": ["BepInEx/patchers/**", "patchers/**"], "to": "{game}/BepInEx/patchers/{name}" },
    { "from": ["BepInEx/core/**", "core/**"],         "to": "{game}/BepInEx/core/{name}" },
    { "from": ["BepInEx/monomod/**", "monomod/**", "**/*.mm.dll"], "to": "{game}/BepInEx/monomod/{name}" },
    { "from": ["BepInEx/config/**", "config/**"],     "to": "{game}/BepInEx/config", "mode": "config" },
    { "from": "**/*", "to": "{game}/BepInEx/plugins/{name}" }
  ],
  "ignore": ["manifest.json", "icon.png", "README.md", "CHANGELOG.md", "LICENSE*"]
} ]
```

The first rule that fits a file decides. `to` is a folder, and `{name}` in it is the imported mod's own
name, so that two mods never meet. Put `"mode": "config"` on settings. A pattern counts from the zip's
top: `*.dll` is the top only, `**/*.dll` any folder. In `stands_for`, name the Thunderstore packages your
mod is there instead of: a zip that needs one of them then needs yours. `community` is the game's name in
Thunderstore's addresses. Try it with `gdimm-cli import SOME.zip --game GAME --dry-run`. Ids that begin
with `imported.` are for imports; `pack` refuses them, and so does adding, unless the file is what
importing makes. A mod can have up to 16 blocks, 64 rules in a block, 64 patterns in a list and 256
patterns in all.

## A pack: one mod that switches on a set

A pack is a mod with `requires` and no steps:

```json
{ "format": "gdimm-1", "id": "valheim.friday-pack", "name": "Friday Pack", "version": "1.0.0",
  "game": { "steam_appid": 892970, "name": "Valheim", "probe": "valheim.exe" },
  "requires": [ "valheim.bepinex", { "id": "valheim.craft", "version": ">=2.1 <3" }, { "id": "valheim.map", "version": "1.0.0" } ],
  "docs": [ "README.md" ], "install": [] }
```

Switching it on switches on the mods it names. Switching it off switches those off again, except any
that the player had switched on themselves or that another mod needs. `"install": []` has to be there. A
plain version (`"1.0.0"`) pins exactly that one; a range leaves room for updates. Leave `multiplayer`
out: the mods in it count for themselves.

The pack doesn't contain the mods, and nothing fetches a missing one yet: hand their files out with it
(one zip of all the `.gdimod` files can be dropped on the window), or say in the readme where to get
them. A missing one is named, and nothing is applied until it is there. Try them together:
`gdimm-cli try pack bepinex craft map`.

## Before a release

- [ ] `gdimm-cli try` ends in OK, with `--from` if the mod touches the game's own files.
- [ ] The game is named by the right Steam number, or by the id in `games.json`.
- [ ] `id` is `game.mod` with your game and your mod in it, and will never need to change.
- [ ] Files that go where the player, the game or the cloud writes too are copied with
  `"mode": "config"`, under names nobody else has.
- [ ] The licences of what you hand on are in it.
- [ ] `multiplayer` says who really needs it.
- [ ] `description` and `changes` are written for a player. So is the readme in `docs`.
- [ ] Settings have labels a player understands, and hotkeys are of type `key`.
- [ ] One package covers Windows and Linux (`when`), and a proxy DLL has its `dll-override`.
- [ ] No modified copy of the game's exe is in the package; a `delta` is.
- [ ] The game has its icon and banner.
- [ ] It is signed (`--sign`), if you sign: see "Signing your releases" below.
- [ ] `gdimm-cli pack --release`, and `.gdimm-releases.json` is committed.

## Signing your releases

Without a signature, a player's manager believes a new version because of the address it came from.
Whoever takes over that address, or your GitHub account, can hand out anything as your next version. If you
sign, the manager knows your key from the first version it saw, and a file without that key is not
taken as yours. It is strongly recommended, for a plugin above all, and it is never required.

```
gdimm-cli keygen                       # once: makes your key, and says where it is
gdimm-cli pack mymod --release --sign  # signs what it packs
gdimm-cli sign My-Mod-1.2.0.gdimod   # or: signs a finished file
```

- **The key** is a file, `~/.config/gdimm/maker-key.pem` (Windows: `%APPDATA%\GDIMM\maker-key.pem`), or the one you
  name: `keygen FILE`, `--sign FILE`, `sign --key FILE`. A build script can name it in `GDIMM_MAKER_KEY` instead and
  say only `--sign`. One key does for all your mods and plugins.
- **Keep it secret, and keep a copy** somewhere else. It never belongs in a mod's folder or a repository. `pack` refuses a
  folder with a private key among the files it would pack, and `sign` a package with one in it. That is a guard
  against an accident, not a guarantee. What it finds: a key as PEM text (`-----BEGIN … PRIVATE KEY-----` on a line of its own with
  the key under it) in the first 16 MB of any file, in ASCII, UTF-8 or UTF-16; a file that is a key in DER form; and PKCS#12
  files (`.pfx`, `.p12`, or by what is in them). It doesn't look into archives, and doesn't find a key that is written
  any other way, like inside a string in JSON or in PuTTY's `.ppk`. A package that really has to bring such a file (a test
  server's own key, say) is packed with `--with-private-keys`, which switches the check off for that run.
- **Once you sign, sign every version**, test builds too: a player who has a signed version is asked about an unsigned one.
- **Signing comes last.** Whatever changes in the package afterwards, even a word of a document, breaks the
  signature, and no manager adds a file with a broken one. The build id and the fingerprints stay as they are, and
  managers from before signing add a signed file like any other.
- `gdimm-cli inspect FILE` says whether a file is signed, with which key, and whether the signature is valid.
- Write `feed.json` after signing: signing changes the file, and with it the hash that the feed has.

**Replacing the key**, while you still have the old one: make another (`gdimm-cli keygen FILE`), and sign each release with
both for a while: `gdimm-cli sign FILE --key OLD --key NEW`. It takes the old key too, because otherwise anybody
could put their own key beside yours. Players who add such a version know the new key from then on. When most have one,
sign with the new key alone.

**If the key is lost**, make a new one and go on. Nobody is locked out.

What players see: "Signed" with the first digits of the key in the mod's details, and that a new version has
the same key as before. When a version has another key, or none although the earlier ones had one, they are asked,
in plain words, whether to add it; "no" is the button that is offered first. Nothing adds such a version
without that yes. So tell your players, somewhere they know you from, when you changed your key.

## In a project's build script

```bash
# at the end of the mod's build script: put its files next to its mod.json, then pack
KIT=~/GDIMM-modkit                                        # where you unpacked the kit
rm -rf package/files package/docs && mkdir -p package/files/BepInEx/plugins package/docs package/art
cp "$KIT"/art/crime-scene-cleaner/{icon.png,banner.jpg} package/art/
cp build/CSCoop.dll package/files/BepInEx/plugins/
cp docs/PLAYING.md package/docs/README.md
"$KIT/gdimm-cli" try package && "$KIT/gdimm-cli" pack package -o dist/ "$@"       # pass --release (and --bump) through
```

Keep `mod.json` (and `.gdimm-releases.json`) in git; the staged `files/`, `docs/` and `art/` are build output.

## What goes wrong

- **A made-up Steam number or game id.** Look it up. `pack` catches a known game named another
  way, not a wrong number for a game it has never heard of.
- **The same value both as a setting in the manager and in a `"mode": "config"` file.** The
  manager writes its setting into the file at every Apply, so a player's hand edit of that value
  doesn't last. Offer a value one way: in the manager, or in a file that is the player's.
- **Two steps that install the same path with different contents** (from two mods): a conflict.
  Share identical files, or split the common part into a mod the others require. For a list that every
  mod has a line in, use `lines`.
- **A `patch` without `expect`, tested against one version of the game.** It will "apply" to any
  file whose bytes at that place happen to match. Give the original's hash.
- **Two steps of one mod that install the same path.** The later one's file would be there and the other
  never, so `pack` refuses it, unless `when` tells them apart.
- **Folder capitals.** Write paths as the game has them. On Linux the manager matches a path to the
  spelling that exists, but a folder the mod newly creates is created as written (the first spelling
  counts, when steps or mods differ).
- **Two files that differ only in capitals** (`Data/Readme.txt` and `data/readme.txt`). Windows has
  one name for both. `pack` refuses the mod and names the two.
- **Changing what a released version contains.** Raise the version instead. The manager tells a
  player who has both that someone forgot.
- **`"replace"` in a folder where the player has files.** A map of theirs with the same name is gone from
  the folder while the mod is on, and can end up in the manager's `set-aside` folder. See
  [Files in folders that aren't only yours](#files-in-folders-that-arent-only-yours).
- **Shipping an installer "as well".** Friends who have the manager don't need it, and it is the
  kind of file that gets flagged and deleted.

## Where to look

| | |
|---|---|
| [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md) | every field and step, exactly |
| [`../examples/`](../examples) | the `mod.json` of a loader and mods that need it, a BepInEx mod, a mod for both systems with settings, a non-Steam game, one with documents; and two plugins with their source |
| [PLUGINS.md](PLUGINS.md) | when a mod isn't enough |
| [DESIGN.md](DESIGN.md) | the developers' own notes: why, and what isn't built. Not needed to make a mod |
| `gdimm-cli help` | the commands |
