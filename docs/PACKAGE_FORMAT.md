# The mod package: `.gdimod`, format `gdimm-1`

A `.gdimod` is a zip with three kinds of things in it:

| | |
|---|---|
| `mod.json` | what the mod is, and the steps that put it into the game |
| `index.json` | the size and SHA-256 of every other file (`files`; the game's pictures under `art`); `gdimm-cli pack` writes it |
| everything else | the mod's files, in any folders you like (`files/…`, `patches/…`) |

While you work on a mod, it is a folder with `mod.json` and the files. `gdimm-cli pack FOLDER` makes the
`.gdimod`. Files and folders whose name starts with a dot are left out, and `pack` names them.

Nothing in a package runs when it is added, inspected or applied. The manager carries out the steps,
records what it did, and undoes it. A DLL or program that a mod puts into the game runs with the game,
like any mod's. Programs and scripts go only into `{game}`, and some places are off limits for every
step (Startup, autostart, shell profiles, the manager's own folders and others): `pack` and `try` say so.

## mod.json

```jsonc
{
  "format": "gdimm-1",
  "id": "gome.randomai",        // 2-64 of a-z 0-9 . _ - ; the same id is the same mod. game.mod: see PACKAGING.md
  "name": "RandomAI",
  "version": "1.5.0",           // required. See "Versions" below
  "authors": ["SpookyJello"],
  "description": "One paragraph for players.",
  "changes": ["one line per thing it changes"],
  "made_for": "0.219.14 (Ashlands)",   // optional, since 0.9.3: the game's version in words. Only shown
  "loads_from": [ { "in": "{game}/BepInEx/plugins", "only": ["*.dll"] }, "{game}/BepInEx/patchers" ],   // since 0.9.3. See below
  "after_install": "Shown once for each version in a game, and always in the mod's details, e.g. which key opens it.",

  "game": {
    "steam_appid": 111900,      // the number in the game's Steam store address
    "name": "Guardians of Middle-earth",
    "probe": "x86/GOME.exe",    // a file that is always in the game folder; one, or a list (any of them)
    "tested_builds": ["2345"],  // optional: Steam build ids it was tested with; another build only warns.
                                // A player whose mod is held after a game update is told these, too
    "icon": "art/icon.png",     // optional: pictures of the game for the manager's window. See below
    "banner": "art/banner.jpg"
  },                            // a game that isn't on Steam: "id": "my-game" instead of steam_appid

  "multiplayer": "everyone",    // "everyone": all players need it (counts in the multiplayer fingerprint)
                                // "host": only the host    "local" (default): only your own game.
                                // A local mod that changes a file of an "everyone" mod counts, too
  "requires": [ { "id": "gome.loader", "version": ">=1.0" } ],   // or just "gome.loader"
  "requires_plugins": [ { "id": "ffxiv.support", "version": ">=1.2" } ],   // since 0.7.0; or just "ffxiv.support". See below
  "conflicts": ["some.other.mod"],
  "overrides": ["other.mod"],   // since 0.8.0: this mod's own is used over theirs. See below
  "min_manager": "0.1",

  "settings": [ … ],
  "install": [ … ],

  "docs": [ { "title": "README", "file": "docs/README.md" }, "docs/CHANGES.md" ],
  "updates": "https://example.org/mods/feed.json"
}
```

Required are `format`, `id`, `name`, `version`, and in `game` a `steam_appid` or an `id`, `name` and
`probe`. Two more keys are allowed: `homepage`, a web address (http or https) that the window shows in the mod's details as a link,
and `build`, which `pack` writes (the git commit). How to choose the id:
[PACKAGING.md](PACKAGING.md#choosing-the-mods-id).

Comments and trailing commas are allowed. Every problem in a `mod.json` is reported at once, with
where it is (`install[2].to: …`).

A key that isn't in this document is a mistake when you make the mod: `gdimm-cli pack`, and `try` and
`inspect` on a folder, refuse it and suggest the nearest one
(`'wen' is not something a copy step can have. Did you mean 'when'?`). So notes of your own go into
comments, not into keys. A finished package isn't checked for this: one made for a newer manager can
still be read, and `min_manager` is what keeps an older manager from using a mod that needs something
new. (`pack` refuses a `min_manager` that is newer than your kit.)

The probe also tells the manager what kind of game it is on Linux: an `.exe` means the Windows game
under Wine or Proton, anything else the game's own Linux version.

### Needing a plugin

A `derive` or `build` step names its plugin in `with`, and that is enough when any version of the plugin
will do. When the mod needs a certain version (the plugin learned something new, or an older one made
wrong files), say so in `requires_plugins`, written like `requires`: a plugin's id, or
`{ "id": …, "version": … }` with a range like `">=1.2"`. While the plugin is missing or another
version, the mod can't be applied, and the message names the plugin and the version it needs. A
manager from before 0.7.0 doesn't know the field and ignores it, so add `"min_manager": "0.7.0"`.

### Winning over another mod: `overrides`

Two mods that bring the same thing differently can't be on together, unless somebody says whose is
used. The player can, by ranking the two (the window asks; `gdimm-cli rank GAME ID over ID...`, with every mod it has to go over). A mod that is made to go
over others, like a patch that makes two mods fit together, says so itself:

```json
"overrides": ["other.mod", "third.mod"], "min_manager": "0.8.0"
```

While both are on, this mod's own is used and theirs is left out, for each thing that both bring:

- a file that both `copy` to the same place,
- an entry that both `replace` in, or both `add` to, an archive,
- a key that both set in an `ini` file,
- a file that both give to a plugin (`build`) under the same name.

Everything else of the other mod stays in, and a note tells the player what was left out. Nothing else
can be won: patches that overlap and differ, two deltas for one file, or a `copy` against a `remove`
stay a conflict. So does a file that the other mod copies *and* then changes in further steps of its own
(`patch`, `ini`, …): those were made for its own copy.

It doesn't switch the other mod on (that is `requires`), and it names only the mods in the list, not the
ones those override. If the player has ranked both mods, the player's order counts instead. An archive
entry with its own `overrides` ("mine contains theirs") comes before both. Two mods that override each
other are a conflict like any other. A manager from before 0.8.0 doesn't know the key and refuses the
two mods, so add `"min_manager": "0.8.0"`.

### Loaded after another mod: `load_after`, `load_before`

```json
"load_after": ["big.overhaul"], "load_before": ["some.patch"], "min_manager": "0.9.5"
```

If both are on, this mod is loaded after (or before) that one. It switches nothing on, and a mod that
isn't there is no problem. It matters where the game goes by an order: the lines of a `lines` step, and
files with a number in their name (`order` in a copy step). Loaded later means: has the last word. What
a mod `requires` is always loaded before it. Mods that each want to be after the other can't be on
together. The player's ranking decides only what the mods leave open. Both keys, and `orders`, count in
the build id: for a mod that has one of them it is the first 8 digits of the SHA-256 of this text, each
line ended by a line feed, with only the keys that aren't empty: `gdimm-order-1`,
`content=<content hash>`, `load_after=<JSON>`, `load_before=<JSON>`, `orders=<JSON>`.

### What holds for an order: `orders`

```json
"orders": { "~mods": { "wins": "last", "width": 3 } }, "min_manager": "0.9.5"
```

`wins` is `"last"` (the default) when the game uses the file whose name comes later, and `"first"` when
it uses the first it finds. `width` is how many digits a number has, 1 to 6, normally 3. Best only one
mod says it, the loader that the others `require`. Two mods that say different things can't be on
together.

### Naming the game the way we agreed

Every mod for a game must name it the same way, or the manager shows two games. For a Steam game
that is its number, which can't differ. For any other game it is the id in `games.json`;
`gdimm-cli known` prints the list, and `gdimm-cli pack` refuses a mod that names a listed game
differently. For a game that isn't listed yet, `pack` prints the line for it: send it in before the first
release ([Naming the game](PACKAGING.md#naming-the-game)).

### A game that isn't on Steam

```json
"game": { "id": "bfme2", "name": "The Battle for Middle-earth II", "probe": "lotrbfme2.exe" }
```

The game shows in the manager as soon as a mod for it is added, as "not found". The player chooses
its folder once ("Select folder" on the game, or `gdimm-cli folder GAME DIR`); the probe makes sure it
is the right one. A Steam game in an unusual place is pointed to the same way.

**Say where it usually is, and the player doesn't have to** (since 0.6.6). Steam tells the manager
where a Steam game is. A game from a disc or another shop is wherever its installer put it, and a
player often doesn't know where that was. You do:

```json
"game": { "id": "bfme2", "name": "The Battle for Middle-earth II", "probe": "lotrbfme2.exe",
          "look_in": [ "HKLM/SOFTWARE/Electronic Arts/Electronic Arts/The Battle for Middle-earth II/InstallPath",
                       "{programfiles}/Electronic Arts/The Battle for Middle-earth (tm) II",
                       "?:/BFME2" ] }
```

When the game has no folder yet, the manager looks in these places, in this order, and takes the
first that has the probe in it. It only looks in the places named: it doesn't search below them, or
anywhere else. A folder the player chose always counts first. Every mod and plugin for the game may
name places; all of them are looked in. When the game is in none, the game's page says which places
were tried, and the player selects the folder as before.

| A place | Is |
|---|---|
| `C:/BFME2` | that folder on that drive |
| `?:/BFME2` | the same folder on every drive the PC has |
| `{programfiles}/Maker/Game` | in `Program Files (x86)` and in `Program Files` |
| `{home}/Games/game`, `~/Games/game` | below the player's own folder |
| `/opt/game` | a folder on Linux |
| `HKLM/SOFTWARE/Maker/Game/InstallPath` | on Windows, the registry value that holds the folder: the key, then the value's name. `HKLM` or `HKCU`. Write the key without `WOW6432Node`: both halves of the registry are asked |

Slashes may be written either way. On Linux the Windows places (a drive letter, `{programfiles}`) are
looked for inside the Wine prefixes the manager can think of: the one chosen for the game, `~/.wine`,
and those under `~/Games` (Lutris) and of Bottles; capitals don't matter there. Registry values are
only read on Windows. An older manager ignores `look_in`.

The registry value is the best place to name, when the game's installer writes one: it is right
wherever the player installed to. Folders are for the installers and repacks that write none.

On Linux, `{documents}`, `{appdata}` and `dll-override` need the game's Wine or Proton prefix. For a
game installed inside its prefix (`…/pfx/drive_c/BFME2`) the manager finds it by itself. Otherwise
the player chooses it the same way (`gdimm-cli prefix GAME DIR`): the folder that has `drive_c` and the
file `user.reg` in it. Wine makes both. A folder without `user.reg` is refused.

### The game's icon and banner

`"icon"` and `"banner"` in `"game"` name two pictures in the package. The manager shows the icon in
the list on the left and the banner on the game's tile in the Library; they are never put into the
game. Both are optional, and a plugin can bring them the same way.

| | Shape | Good size | Limits |
|---|---|---|---|
| `icon` | square | 128×128 (32×32 at least) | PNG or JPEG, 512 KB |
| `banner` | 231×87, Steam's small capsule | 924×348 | PNG or JPEG, 2 MB |

Another shape works: the middle is shown and the rest cut off, and `gdimm-cli pack` says so. (Steam's
460×215 header loses a fifth of its height.) Neither may be more than 4096 pixels wide or high.

The manager uses the picture that most of the game's mods bring until the player picks one, under
"⋯" and "Icon and banner…" on the game's tile. So mods for one game that agree on their pictures
should carry the *same files*, and a mod that wants to offer another one just brings another one.

The pictures are not part of the build id: a mod packed again with other pictures has the same
fingerprint, in managers from before 0.4 too, which ignore them. It still needs a higher version number,
or players who have the mod keep the old pictures. When nothing else changed, a fourth number does:
`1.5.0.1` is newer than `1.5.0` and older than `1.5.1`.

## Paths

A path in the game starts with the folder it is in:

| | on Windows | Windows game on Linux (Proton) | Linux version |
|---|---|---|---|
| `{game}` | the game folder | the game folder | the game folder |
| `{documents}` | Documents | the prefix's Documents | – |
| `{appdata}` | AppData\Roaming | the prefix's | – |
| `{localappdata}` | AppData\Local | the prefix's | – |
| `{locallow}` | AppData\LocalLow | the prefix's | – |
| `{config}` | – | – | `~/.config`, or what `XDG_CONFIG_HOME` names |
| `{data}` | – | – | `~/.local/share`, or what `XDG_DATA_HOME` names |

A step for a folder that doesn't exist on a system needs a `when` that leaves it out there.

Paths use `/`. `..`, drive letters, names Windows reserves and the manager's own `.gdimm` folder are
refused. On Linux a path is matched to the spelling the game has (`Data/Language/ENGLISH`), so a mod
never makes a second folder that differs only in capitals. A folder that doesn't exist yet gets one
spelling, also when several steps or mods write it differently (since 0.8.0).

## Steps (`install`)

A mod's steps run in order. Every step can have a `when`.

When several mods work on one file, what a mod `requires` comes before it. If the mods don't fit
together in that order, their steps are tried by kind: first what puts, removes or makes the whole file
(`copy`, `remove`, `derive`), then `delta`, then what changes something in it (`patch`, `ini`, `archive`).
So one mod can change a file that another one brings, whatever their ids are. What `lines` steps add
always goes in last.

### copy

```json
{ "op": "copy", "from": "files/x86", "to": "{game}/x86" }
{ "op": "copy", "from": "files/mod.ini", "to": "{game}/mod.ini", "mode": "config" }
```

`from` is a file or a folder in the package; a folder is copied with everything below it. `mode`:

| | |
|---|---|
| `replace` (default) | The mod's file wins. A file that was there is kept as the original and comes back with "All off". |
| `config` | A file the player may edit. It is installed if missing. Once the player has changed it, an update of the mod doesn't overwrite it and removing the mod leaves it there. A file that was there before the mod is never touched: the mod's isn't put in then, and a note names it. |
| `new` | There must not be a file there already, not even the same one: then the mod can't be applied. |

A `config` file that was there before the mod stays the player's at every Apply, and other steps (`ini`,
`lines`, `patch`, also other mods') work on it as if the config copy weren't there. What they set is undone
when they go; what the player wrote stays.

`"order": "~mods"` (since 0.9.5; add `"min_manager": "0.9.5"`) puts the mod's place in the order of that
name where `{order}` stands in `to`:

```json
{ "op": "copy", "from": "files/MyMod_P.pak", "to": "{game}/Game/Content/Paks/~mods/{order}_MyMod_P.pak", "order": "~mods" }
```

The mods that are on and use the same name are counted 001, 002, … The file gets another name when the
order changes. All files of a mod in one order have the same number. Nothing that is there under such a
name is replaced: the mod is refused then. It doesn't go with `expect`, nor with `"mode": "config"`,
which it doesn't need: what the player or the mod changes in such a file stays, also when the mod is
updated, and goes along to its next number, as do files that no mod brought. When the mod is switched
off, a changed file is moved to the manager's `set-aside` folder.

What each does when the game, the player or a cloud writes to the same folder, and which to choose then:
[Files in folders that aren't only yours](PACKAGING.md#files-in-folders-that-arent-only-yours).

`"executable": true` is for a program or script that has to be run on Linux: everything the step copies
gets the permission to run. On Windows it does nothing. A file that replaces one of the game's keeps
the permissions that one had, so this is only needed for files the game doesn't have. A manager from
before 0.7.0 ignores it: a mod that needs it says `"min_manager": "0.7.0"`. On a drive that can't store
permissions (a Windows one, as Linux often mounts it) it is tried once and then left alone.

`"expect": ["<sha256>", …]` (since 0.8.0) names the versions of the game's own file that this one may
replace (`gdimm-cli sha256 FILE`). After a game update the mod is then refused as "made for a different
version", instead of putting its old file over the new one. `"absent"` in the list stands for a game
that doesn't have the file; without it, a missing file is refused, too. It is always the game's own file
that is compared, whatever other mods do to it. The step has to copy a single file, and it doesn't go
with `"mode": "config"`. An older manager ignores `expect` here, so add `"min_manager": "0.8.0"`.

Without `expect`, the mod is *held* after a Steam update that changed a file it replaces (or removes):
all of it is kept out of the game, and the player is told and can apply it anyway, or add a newer
version of the mod. That goes by Steam's build number and the time of its update, so for a game that
isn't Steam's, or that patches itself, only `expect` keeps an old file from going over a new one.

The same file from two mods (same path, same contents) is shared: it stays while either mod is on.
Different contents for one path is a conflict, and Apply refuses, until `overrides` or the player's
ranking says whose is used.

Two steps of one mod can name the same path when they are never both done (`when`), or when the later one is
done in fewer cases than the earlier: "this file, but another one with that setting". Otherwise the later
file would always take the earlier one's place, and `pack` refuses the mod.

### remove

```json
{ "op": "remove", "file": "{game}/movies/intro.bik" }
```

Takes a game file away. It is kept as the original and comes back with "All off". A mod that removes a
file and another one that copies that file can't be on together. It can have an `expect`, like `copy`
(since 0.8.0; add `"min_manager": "0.8.0"`).

### patch

```json
{ "op": "patch", "file": "{game}/bin/Game.exe",
  "expect": ["<sha256 of the original file>"],
  "bytes": [ { "offset": 8988047, "old": "0f84c0020000", "new": "eb5690909090", "name": "extra armies" } ],
  "find":  [ { "pattern": "0f 84 ?? ?? 00 00 8b c1", "replace": "90 e9 ?? ?? 00 00 ?? ??", "occurrences": 1 } ] }
```

- `bytes`: at this position in the file, these bytes become those. `old` and `new` have the same
  length. If the file has neither there, the mod is refused.
- `find`: the same, but found by pattern, so it can survive a game update. `??` in the pattern is any
  byte; `??` in the replacement keeps the byte. The pattern must be found exactly `occurrences` times
  (default 1) and needs at least 4 fixed bytes. If the pattern isn't there, the step is refused: it
  counts as done only when another mod in the same Apply made the same change. On a program that
  Steam's own protection has encrypted no pattern is found, and the message says that: such a game is
  patched in memory, through a loader.
- `name` (optional, in both) is for whoever reads the `mod.json`.
- `expect` (optional): hashes of the versions of the original the patch was made for
  (`gdimm-cli sha256 FILE`). Another version is refused with "made for a different version". It is
  always the game's own file that is compared, also when another mod patches it too; it isn't
  compared when a `copy` or `delta` step made the file before.

Two mods may patch the same file. The same patch from both is applied once; patches that overlap
and differ are a conflict.

### delta

```json
{ "op": "delta", "file": "{game}/TheDefenders.exe", "patch": "patches/TheDefenders.exe.gdelta" }
```

For a mod that changes the game's exe so much that byte patches won't do. Instead of shipping the
modified exe, ship the difference: `gdimm-cli delta ORIGINAL MODIFIED -o patches/NAME.gdelta`. The delta
is small, holds none of the game's own code, and only applies to exactly the file it was made from.

A mod for several versions of the game brings a delta for each (since 0.8.0): `"patch":
["patches/1.0.gdelta", "patches/1.1.gdelta"]`. The one that was made from the player's file is used;
when none was, the mod is refused as "made for a different version". `pack` checks every one of them.
An older manager can't read a mod with a list here.

### ini

```json
{ "op": "ini", "file": "{game}/x86/mods/RandomAI.ini",
  "set": { "RandomAI": { "KeepClasses": "{setting.class_fill}", "Log": "1" } } }
```

Sets values in an ini-style file: `"Section": { "Key": "value" }`, with `""` as the section for keys
before the first `[section]`. Comments, spacing, line ends and encoding stay as they are. The file
can be one a `copy` step of the same mod brought, one the game has, or none (it is made).
`{setting.ID}` stands for the player's value.

A key that is there is changed where it stands, with its spacing. A comment behind the value stays
only where it surely is one: after `;` in a file that has whole lines beginning with `;`, or behind a
value in quotes. Anything else behind the `=` is the value and is replaced (`#1 fan`, `-a //b`). `""`
also means the section under an empty header `[]`. A value the program writes in its own way
(`110.000000`, `True`, quotes) is still the same value: a file the program only saved again is nothing
to do. Numbers count as equal only when they are exactly (`76561198000000001` isn't its neighbour), and
`007` or `1e3` are text.

Two mods that set the same key to different values can't be on together, unless `overrides` or the
player's ranking says whose is used. When one of them needs the other (`requires`, directly or through
others) and neither of those says otherwise, its value is used, and a note says so.

`patch`, `delta`, `ini`, `lines`, `archive` and `derive` read the whole file into memory: they can't work on a
file of 2 GB or more. `copy` and `remove` can.

### lines

Since 0.8.0 (add `"min_manager": "0.8.0"`). Makes sure that lines are in a text file: a list of plugins
or mods, a launcher's arguments, or an ini file that has one key several times.

```json
{ "op": "lines", "file": "{game}/plugins.txt", "add": ["MyMod.esm", "MyMod.esp"] }
{ "op": "lines", "file": "{game}/Engine.ini", "section": "Core.System", "add": ["Paths=../../../MyMod/Content"] }
```

- A line that is there already isn't added again. Blanks around it and capitals don't count.
- Without `section`, a line can be anywhere in the file, and a new one goes to the end. With it, both
  are about that section (`""` is what comes before the first `[section]`, and an empty header `[]` counts as that too), which is made if it is
  missing. In a file with sections, always name one.
- `"create": false` refuses the mod when the game has no such file; otherwise the file is made.
- `{setting.ID}` stands for the player's value. A line that is nothing but an empty setting is left out.
- Line ends, encoding and a missing line end after the last line stay as they are. A file with only
  plain letters, or a new one, gets UTF-8 when a line has others.

Any number of mods can add to one file, and never conflict by it. The order is the same on every PC with
the same mods and ranking: a mod's own lines stay together in the order it lists them; those of a mod it
`requires` come before; then `load_after` and `load_before` count, then the player's ranking, the
highest last (since 0.9.5). Where none of them says anything, mods with `"multiplayer": "everyone"` come
first, and then the alphabet decides, by the lines themselves. They go in after everything else that is done to the file.

"All off" takes out the lines that weren't there before, and a file that has nothing else in it. When
only `lines` and `ini` steps change a file, the game and the player may change it, too: lines they
added, took out or moved stay that way, also those of the mods that they moved. A mod's line that was
taken out is put back at the next Apply while the mod is on. Write the lines the way the game writes
them: one it rewrites differently isn't recognized any more.

### archive

Changes files *inside* one of the game's archives, when the archive is a zip under another name
(Supreme Commander's `.scd`, and many others: try `unzip -l`).

```jsonc
{ "op": "archive", "file": "{game}/gamedata/lua.scd",
  "expect": ["<sha256 of the original archive>"],            // optional, as for patch
  "replace": [
    { "entry": "lua\\common\\GameColors.lua", "from": "entries/GameColors.lua" },
    { "entry": "lua\\system\\Blueprints.lua", "from": "entries/Blueprints.lua.deflate", "packed": "deflate",
      "only_if_crc": "f9f4d216", "overrides": ["supcom2.faction_colours"] }
  ],
  "add": [ { "entry": "lua/new/Extra.lua", "from": "entries/Extra.lua" } ] }
```

- The archive is put together from the game's own one at every Apply: every entry that isn't
  replaced is copied byte for byte, in the original order. Several mods can change one archive, and
  "All off" brings the original back.
- `replace` names entries the archive has (either slash, any capitals). `add` puts new ones at the
  end. Replacing one that isn't there, or adding one that is, refuses the mod.
- `from` is a file of the package. With `"packed": "deflate"` it is already compressed the way a zip
  stores it (a raw deflate stream) and goes in as it is; use that when the result has to be the same
  bytes as another tool's. Otherwise the file goes in uncompressed. The manager never compresses,
  so the same mods give the same archive on every PC.
- `only_if_crc`: the CRC-32 of the original entry the new one was made from. When the player's
  differs (another edition of the game), that entry is left out with a note and the rest still applies.
  Which entries were left out is part of the fingerprint.
- **Two mods, one entry**: the same contents is shared; different contents means they can't be on
  together, unless one lists the other's id in `overrides`. That says "my version of this entry
  already contains theirs", and it is used whenever both are on. (The mod's own `overrides` and the
  player's ranking decide what this doesn't.)

An archive the mod makes itself, typically to hand its settings to the game:

```jsonc
{ "op": "archive", "file": "{game}/gamedata/zz_settings_mymod.scd", "create": true,
  "add": [ { "entry": "lua/settings/mymod.lua", "text": "unit_cap = {setting.unit_cap}\nmode = '{setting.mode}'\n" } ] }
```

`create` makes the archive when the game has none. An added entry can be a `text` with `{setting.ID}`
in it instead of a file.

Not handled: zip64 archives (over 4 GB or 65534 entries) and archives written with sizes after the
data. The manager says so instead of guessing. Formats that aren't zips (Unity bundles, Unreal
`.pak`) need a step of their own.

### derive

A file that has to fit another file: a checksum or signature the game checks.

```json
{ "op": "derive", "file": "{game}/gamedata/lua.scd.enc", "from": "{game}/gamedata/lua.scd", "with": "supcom2.support/enc" }
```

How such a file is made is one game's own business, so a plugin does it: `with` names the plugin's
id and one of the things it makes ([PLUGINS.md](PLUGINS.md)). The file is made after every mod has
changed `from`, which may itself be a file from a `derive` step. While no mod changes `from`, it stays the game's own; "All off" brings the original
back. Every mod that changes the archive lists the step, and it is done once. Without the plugin the
mod can't be applied, and the message names the plugin.

### build

Since 0.6.7. For a game that keeps its files inside its own data files, where a mod's file can't be
copied in but has to be written into those. The step hands files to a plugin, and the plugin puts
them into the game:

```json
{ "op": "build", "with": "ffxiv.support/sqpack", "from": "files/chara", "as": "chara" }
```

Every file below `from` is given to the plugin under the name `as` + its path below `from`
(`files/chara/human/face.tex` as `chara/human/face.tex`); without `as`, under its path below `from`.
`pack` refuses a `from` that isn't in the package, and two different files given under one name.
What the names mean is the plugin's business; usually they are the paths the game knows the files by.
`with` is the plugin's id and one of the things it builds. `when` works as for every step, so an
option of the mod can choose between two folders.

The files of every mod that is switched on are built together, once, when the mods are applied. Two
mods that give the same name are fine when it is the same file, and can't be on together when it
isn't, unless `overrides` or the player's ranking says whose is used. Which of the game's files get written is for the plugin to say; the manager keeps the game's
own version of each and puts it back with all mods off, like for any other step. No other step can
work on a file that a plugin builds.

The mod needs the plugin to be added (`gdimm-cli try mymod Support-1.0.0.gdiplugin --from GAME`
tries both together). How a plugin builds: [PLUGINS.md](PLUGINS.md).

### dll-override

```json
{ "op": "dll-override", "dlls": { "winhttp": "native,builtin" } }
```

Only does something for a Windows game on Linux. Wine prefers its own `winhttp.dll`, `version.dll`,
`dinput8.dll`, … over the one a mod put in the game folder, unless told otherwise. This sets that in
the game's Proton prefix, and "All off" puts back what was there. When two games share a prefix (a game
and its expansion), it stays until neither needs it. Write the name without `.dll`.

### launch

Since 0.9.3 (add `"min_manager": "0.9.3"`). For a mod that only works when the game is started with something.

```json
{ "op": "launch", "args": ["-mod", "Mods/My"] }
{ "op": "launch", "through": "{game}/start_game_bepinex.sh", "env": { "DOORSTOP_ENABLED": "1" }, "when": { "platform": ["linux"] } }
```

It counts when the game is started from GDIMM (Play, or `gdimm-cli play GAME`), while the mod is on and
applied. Steam's own launch options are never changed; the game's page has a text to copy for players who
want Steam's button to do the same.

- `args`: each text is one argument; nothing is split and no shell reads it. `{setting.ID}` is the
  player's value, and `{game}` and the other folders become whole paths, as the game sees them (`Z:\…`
  for a Windows game on Linux). An argument that comes out empty is left out.
- `through`: a program or script in `{game}` that is started instead of the game. It is given the
  game's program and then the arguments, as in Steam's `./script %command%`. When the mod brings it, its
  copy step needs `"executable": true`.
- `env`: variables. A value is a plain word (letters, digits and `._+=,@-`, also from a setting) or
  files in `{game}` (`"{game}/libs/a.so"`, several with `:` between them): a variable is not a way to
  point a program at something outside the game. Those that make programs load or run other things
  (`LD_PRELOAD`, `LD_LIBRARY_PATH`, `PATH`, `DOTNET_…`, `HOME`, a `…DEBUGGER` and the like) can only be
  files in `{game}`. A variable takes the place of what was there.
- `program`: which file in `{game}` is the game's own program. Needed when the game isn't started by
  Steam's program and the `probe` isn't a program.

| | Steam's game | not Steam's |
|---|---|---|
| `args` | through Steam (`-applaunch`), after the player's own options | yes |
| `through`, `env` | the Linux version only: started directly, without the Steam overlay; Steam has to be running | Linux version and Windows |

`through` and `env` don't work for a Windows game on Linux; for a loader's DLL there is `dll-override`.
On Windows `through` has to be an `.exe`.

Arguments that go through Steam can't be an option of Steam's own (`-applaunch`, `-silent`, …) or an
address of its (`steam:`), and on Windows can't have `"` or `%` in them. This goes for the player's
values, too. On Linux any other text arrives as it is (since 0.9.4; 0.9.3 allowed letters, digits,
spaces and `-_+=.,:/@\` only).

Several mods' arguments stand one after the other: those of a mod that is required first, then by mod
id. The same list of `args` from two mods is given once. Two mods with different `through` or `program`
files, or different values for one variable, can't be on together.

### when

```json
"when": { "platform": ["windows"], "setting": { "mode": "windowed" } }
```

The step is only done when all of it holds. `platform` is any of `windows`, `proton`, `linux`.
`proton` is a Windows game on Linux, whatever runs it there (Proton or plain Wine): the game's `probe`
is an .exe or a .dll, or its folder has .exe files and no program for Linux beside them.
`setting` compares settings with values. One package can serve Windows and Linux this way.

## Settings

```json
"settings": [
  { "id": "unit_cap", "label": "Unit cap", "type": "integer", "default": 10000, "min": 250, "max": 100000,
    "note": "Shown under the setting." },
  { "id": "fog", "label": "Fog of war", "type": "boolean", "default": true, "true": "on", "false": "off" },
  { "id": "mode", "label": "How the game is shown", "type": "choice", "default": "fullscreen",
    "choices": [ { "value": "fullscreen", "label": "Fullscreen" }, { "value": "windowed", "label": "A window" } ] },
  { "id": "exclude", "label": "Guardians bots never get", "type": "text", "default": "" },
  { "id": "menu_key", "label": "Key that opens the menu", "type": "key", "default": "F8" }
]
```

The manager shows them in the window. They reach the game through `ini` steps and `when`. A boolean
is written as `1`/`0` unless `true`/`false` say otherwise.

`"section": "Hotkeys"` on a setting puts it under that heading on the mod's settings page; settings
with the same section stand together.

A `key` is a keyboard key. The player picks it by pressing it and only ever sees its name. Shift, Ctrl and
Alt can be picked by themselves (since 0.9.5: codes 16, 17 and 18, `"default": "Alt"`), for a mod that
wants "hold this and click"; a combination of keys is not one setting. It is
written as the Windows key code (`119` for F8), which is what most mods for Windows games read;
`"write": "name"` writes `F8` instead. The default can be given either way. For a mod with `"multiplayer":
"everyone"`, values that differ from the defaults count in the multiplayer fingerprint.
In the one for all mods they count for every mod.

`"personal": true` (since 0.9.3; add `"min_manager": "0.9.3"`) is for a setting that may differ between
friends, like a hotkey or the size of a window. It doesn't count in the multiplayer fingerprint; in the
one for all mods it does. Of the steps, only an `ini` step can have it in its `when`: a setting that
decides which files go in isn't personal, and for the same reason its value can only be written by an
`ini` step, not into a `lines` step, an archive's text or what the game is started with.

## Folders the game loads everything from: `loads_from`

For a mod loader (since 0.9.3). Names folders whose files the game loads, whoever put them there. Files
in them that no mod here brought, and that aren't the game's own by Steam's list, are named on the
game's page, in `status`, in the copied mod list and after "All off", which then doesn't call it the
normal game. They are never moved or deleted, and don't count in a fingerprint. An entry is a folder, or
`{ "in": folder, "only": ["*.dll"] }` to count only files with such names: leave out what the loader
writes itself (settings, logs, caches). It isn't part of the build id. An older manager ignores it.

## What ordinary zips for this game look like: `imports`

Optional, for a loader mod, since 0.9.5; older managers ignore it. A list of
`{ kind, community?, when_has?, stands_for?, rules, ignore? }`. `kind`: up to 32 of `a-z 0-9 _ -`, not
`mirror` or `into`. A rule: `{ from, to, mode? }`; `from` is a pattern or a list of them, `to` a folder
that may contain `{name}`, `mode` as for `copy`. Patterns count from the zip's top: `*` is any text in a
name, `**` only as the first or last part; what a last `**` stands for is kept below `to`, folders before
the last part are not. An entry with a mistake is ignored in a finished package and refused by `pack`.
The guide has an example: [PACKAGING.md](PACKAGING.md#letting-players-import-ordinary-zips-for-your-game).

`imported` is written by the manager into packages it made from a zip: `file`, `from_sha256`, `rule`. It
isn't part of the build id. Ids that begin with `imported.` are the manager's to give.

## Documents

```json
"docs": [ { "title": "Cheat menu reference", "file": "docs/cheats.md" }, "docs/README.md" ]
```

Markdown files in the package that the player reads in the manager: a readme, a list of what each
entry of a cheat menu does, a changelog. They aren't put into the game. Headings, paragraphs, lists,
tables and code are drawn; the reader can filter a long document down to the rows that have a word.
Rewording a document doesn't make the mod another build.

## Updates

```json
"updates": "https://github.com/OWNER/REPO/releases/latest/download/feed.json"
```

The address of a feed file. The manager reads it (on start, when that is switched on, and on "Check
for updates") and offers what is newer than what the player has, under Downloads. Nothing about the
player is sent: the manager fetches a file.

The feed is made by `gdimm-cli feed FOLDER` from a folder of released `.gdimod` and `.gdiplugin` files.
It lists the newest release of each (test builds are left out), with its hash:

```json
{ "format": "gdimm-feed-1",
  "packages": [ { "kind": "mod", "id": "gome.randomai", "name": "RandomAI", "version": "1.5.1", "game": "…",
                  "url": "RandomAI-1.5.1.gdimod", "sha256": "…", "size": 82514, "keys": [ "…" ] } ] }
```

`keys` are the fingerprints of the keys the file is signed with (see "Signatures"), an empty list when it isn't signed.
It is only shown, before a download; what counts is the file. Managers before signing ignore it.

Put `feed.json` and the files anywhere that serves plain files: a GitHub release, a web folder, a
folder on a network share (then the address is the path to `feed.json`). A `url` without an address
of its own is looked for next to the feed; `gdimm-cli feed FOLDER --base-url URL` writes full addresses
for files that are kept somewhere else. One feed can serve all of someone's mods.

A download is checked against the feed's hash, and again against the mod's own index when it is
installed. Installing puts the new version in the list; Apply puts it in the game.

`game` is the game's name, shown to a player who pastes the feed's address under Downloads. A feed
without it works too: the game is then shown after the download, before anything is added.

`pack` writes names that every server leaves as they are. If you name files yourself: GitHub puts dots
for the spaces in the names of uploaded files. The manager looks for them there under that name, so a
feed can stay as it was written. It changes other unusual characters too: keep to letters, digits, dots,
dashes and underscores.

## Signatures

A `.gdimod` or `.gdiplugin` can be signed by its maker ([Signing your
releases](PACKAGING.md#signing-your-releases)). The signatures are in the **zip file's comment**, the
text at the very end of a zip (at most 65535 bytes). It is no part of the contents, so the build id is
the same with and without it, and managers that don't know signatures ignore it. The comment is this
JSON text, in UTF-8:

```json
{ "format": "gdimm-signatures-1",
  "signatures": [ { "algorithm": "rsa-pss-sha256",
                    "key": "-----BEGIN PUBLIC KEY-----\n…\n-----END PUBLIC KEY-----",
                    "signature": "base64" } ] }
```

There are one to eight signatures, each with another key. `rsa-pss-sha256` is RSA with at least 3072 bits, PSS padding,
SHA-256 (also for MGF1) and a salt of 32 bytes. Each signs the same text, in UTF-8, every line ended by one line feed:

```
gdimm-signed-1
kind=mod
content=<the build id's whole hash, 64 hex digits>
manifest=<SHA-256 of mod.json or plugin.json, as it is in the zip>
files=<SHA-256 of the list of files>
key=<fingerprint of a key>
```

- `kind` is `mod` or `plugin`. All hashes are in lower-case hex.
- `content` is the SHA-256 whose first eight digits are the build id; see "The content hash" below.
- The list of files has a line `path|size|sha256` and a line feed for every file, sorted by the characters' code units: for a
  mod every file that `index.json` lists under `files`, and the game's pictures that `mod.json` names; for a plugin
  every file in the zip but `plugin.json` and `index.json`.
- There is one `key=` line for **each** key in the comment, sorted. A fingerprint is the SHA-256 of the public key's
  DER form, the bytes inside its PEM text. So every signer agrees to every key, and none can be added or taken away.

A signature with an algorithm the manager doesn't know, or with a smaller key, counts as none; its key still has its
line in the text. If one that counts doesn't fit, or the comment says `gdimm-signatures` and can't be read, the file is refused.
Any other comment, and a `format` with a later number, is a file that isn't signed.

**The content hash** is the SHA-256 of a text in UTF-8, every line ended by one line feed. For a plugin:

```
gdimm-plugin-content-1
<id>
<path>|<size>|<sha256>      a line for each file, as in the list of files, without the game's pictures
```

For a mod:

```
gdimm-content-1
id=<id>
game=<steam:NUMBER, or game:ID for a game that isn't named by its Steam number>
multiplayer=<JSON>
requires=<JSON>
conflicts=<JSON>
settings=<JSON>
install=<JSON>
<path>|<size>|<sha256>      a line for each file that counts, sorted like the list of files
```

- `<JSON>` is what `mod.json` has under that key, or `null` when the key isn't there, written in one way: no white space,
  the keys of every object sorted by their code units, lists in their order, numbers as they stand in `mod.json`. In
  strings, `"`, `&`, `'`, `+`, `<`, `>`, `` ` `` and everything outside printable ASCII are written as `\uXXXX` with upper-case hex
  digits (a character beyond U+FFFF as two), except `\\`, `\b`, `\t`, `\n`, `\f` and `\r`.
- The files that count are those under `files` in `index.json`, except the documents that `docs` names and the game's
  icon and banner. A document counts all the same when a `copy`, `delta` or `archive` step names it (a `copy` of a
  folder names everything in it), and a picture when a `copy`, `delta`, `archive` or `build` step does.

**The names in the zip.** In a `.gdiplugin` every name is in normal form: parts divided by single `/`, none at the start, no `.`
or `..`, no backslash, none of `: * ? " < > |` or control characters, no part that begins with a space or ends with a space or dot, and
no name that Windows keeps for itself (`CON`, `NUL`, …). No name is there twice, also not in other capitals, and that
goes for `plugin.json` and `index.json` too. A plugin that breaks this is refused, and so is one with files or folders that
begin with a dot, which `pack` leaves out. In a `.gdimod` the names in `index.json` are in the same form; the manager
only ever reads the files that are listed there, and ignores others in the zip.

**What the manager remembers**, for each mod (by game and id) and plugin (by id), in `config.json` under `keys`: the keys of the
newest version that was added, and which version that was.

- A file with one of those keys is added without a question. One without is a question for a person, also when it isn't signed at all.
- Only a file with a **newer** version changes what is remembered: its keys are the ones that count from then on, or none
  after a yes to a file that isn't signed. An older file, or another one of the same version, never does, so a key that
  was given up doesn't come back with an old release.
- While nothing is remembered, the first signed file that is newer than what is there sets the keys.

On the command line `--trust-key-change` says the yes, and without it a file that nobody can be asked about is left out and
the command ends with 1.

## Versions

- `version` is one to four numbers, with an optional label: `1.5`, `1.5.0`, `2.0.0-beta2`. They are
  compared number by number, so `1.10` is newer than `1.9`. A version with a label is older than the
  same one without. `v1.0`, `1.0 final` or `latest` are refused.
- The **build id** (like `78ca75f1`) is made by the manager from what the mod does: its steps,
  settings and every file's contents. The name, the description, the game's pictures and the version
  number are not part of it. Two files that both say 1.5.0 but differ have different build ids, and the manager says so.
  Both fingerprints are made from build ids, not version numbers. For a mod with `derive` or `build`
  steps the build id of the plugin counts too: another build of it can make other files.
- `gdimm-cli pack FOLDER` makes a **test build**. Its version gets a label with the build id,
  `1.5.0-dev.78ca75f1`, and the window says "a test build, not a release".
- `gdimm-cli pack FOLDER --release` makes the file for friends, and writes the version and its build id
  into `.gdimm-releases.json` in the mod's folder (for a plugin that is packed from a folder of built
  files: `.gdimm-releases.<its id>.json` beside that folder). Commit that file. Releasing the same
  version number again with other contents is refused; so is a version lower than one already released.
  `--bump patch|minor|major` raises the version in `mod.json` first.
- So the version in `mod.json` is always the *next* release. After releasing 1.5.0, raise it to 1.5.1
  before you go on, and test builds are `1.5.1-dev.…`, newer than what friends have.
- When the mod's folder is in a git repository, the commit goes into the package's `mod.json` as
  `"build": { "commit": "…", "dirty": false }`; `gdimm-cli inspect` shows it.
- The same folder always packs to the same file, byte for byte. (Signed, all but the signature is the same: that is another one each time.)

What a player's manager does with versions: it keeps the versions of a mod that were added. The one in
use, the newest, the one before it and the ones the player pinned always stay; older ones stay while
together they are within the limit in the manager's Settings (500 MB for each mod at first). The file
added last is the version in use, whether it is newer or older than what was there, and any kept
version can be chosen again under "Version" in the mod's details (`gdimm-cli versions`, `gdimm-cli use`). The
game gets the chosen version with the next Apply. One version number is one file: a second build with
the same number replaces the first, and the manager says that someone forgot to raise the version.

## What the manager keeps, and where

| | |
|---|---|
| `<game>/.gdimm/state.json` | every file it changed: what was there before, what it put there, which mods own it |
| `<game>/.gdimm/originals/` | the game's own files that were replaced, named by their SHA-256 |
| `<game>/.gdimm/journal.jsonl` | only during an Apply: what each file is about to become |
| the user's data folder (`%APPDATA%\GDIMM`, `~/.local/share/gdimm`) | `mods/`: the added `.gdimod` files. `plugins/`: the added plugins, unpacked. `plugin-data/`: a folder for each plugin's own files. `downloads/`: newer versions not yet installed. `set-aside/`: files that were in a game before the mods and that nothing could put back, by game, day and time; the manager never deletes them. `errors.log`: what went wrong, in full. `config.json`: which mods are on, their settings, a game folder chosen by hand, the manager's own settings |

The record is in the game folder so it stays with the game when the manager is moved or replaced. When
every mod is off, `.gdimm` is deleted. A folder named `gdimm-data` next to the program is used instead
of the user's data folder (a portable copy); so is the folder `GDIMM_HOME` names. That moves only what
the manager keeps for itself: the games are still the real ones. To try something without them: [Trying
it without touching your games](MODKIT.md#trying-it-without-touching-your-games).
