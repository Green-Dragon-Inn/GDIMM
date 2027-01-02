# Design notes

Why GDIMM is shaped the way it is, what was decided along the way, and what is still open. Written
with the prototype (0.1.0), 2026-12-22, and added to since.

These are the developers' own notes. Nobody needs them to make a mod or a plugin: [PACKAGING.md](PACKAGING.md)
and [PLUGINS.md](PLUGINS.md) are for that. The source files, scripts, tests and plugins they name are in
the manager's repository, not in the mod kit.

## What our installers do today

Before designing anything I read every installer the two of us have shipped: 27 mods for 11 games,
installed in seven different ways, two of which were written more than once to cover Windows and
Linux.

| Mod | How it is installed today | What the installer really does |
|---|---|---|
| GOME mods (RandomAI, MouseFix, GoldMenu, UnlockDLC) | copy a folder by hand | adds files; all four bring the same `xinput1_3.dll` loader |
| Void Crew Cosmetic Unlocker | copy by hand | adds BepInEx + `winhttp.dll` |
| Army Men RTS SteamNet | by hand, or `install_linux.sh`; **two zips**, one per system | adds files, replaces `steam_api.dll`, keeps an existing ini; on Linux a launch option |
| The Defenders online co-op | `install.bat` / `uninstall.bat` | replaces the game's exe with a modified copy, keeps a backup |
| Two Worlds co-op | its own `.exe` manager | install, uninstall, fingerprint |
| SupCom 2 mods (13 of them) | its own manager, written three times (.NET, PowerShell, Python) | replaces entries inside the game's archives, byte-patches the exe, settings, conflicts, fingerprint |
| Overlord II Battle Rock | `battlerock.py` with a menu | adds ~370 MB, replaces 8 files with backups, copies saves |
| Overlord II cheat menu | copy one file | adds a file; an ini with two options |
| Wobbly Life MorePlayers | `install-steam.sh` | adds files; on Linux a launch option |
| Meat Grinder co-op, Crime Scene Cleaner co-op | zip + README | adds a loader and plugin files |
| ATS convoy launcher | its own launcher, written twice (C# in a `.ps1`, Python) | not an installer: profiles, perk codes, a trimmed copy of the game |

Underneath, almost all of it is the same six things: **add files, replace files and keep the
original, patch bytes in a file, write settings into an ini, set a Proton DLL override, compare
fingerprints.** Every project solved finding the Steam library again, and most solved backups again.
Those six things are what GDIMM does once, for every game.

What the survey also showed:

- The best prior art is ours already: the SupCom 2 manager. Its rules (build everything from the
  originals on each Apply, share identical changes, refuse conflicts, fingerprint) are the ones
  GDIMM uses, taken out of the one game they were written for.
- "Paste this into the launch options" is a step of its own on Linux for Army Men and Wobbly Life,
  and every mod that loads through `winhttp.dll` needs the same. It is the step a friend gets wrong.
- Two zips per mod for Windows and Linux is avoidable.
- Nobody versions consistently. Two Worlds puts a fingerprint in the zip's file name, which is the
  right instinct: say what the contents are, not what the author remembered to type.

## The model

The comparison with `.deb` holds up well, and the differences are instructive.

| A package manager has | GDIMM has |
|---|---|
| a package: metadata + files + checksums | `.gdimod`: `mod.json` + files + `index.json` |
| depends / conflicts | `requires` / `conflicts` |
| a database of who installed which file | `.gdimm/state.json` in the game folder |
| diversions: keep the file another package replaced | `.gdimm/originals` |
| conffiles: don't overwrite what the admin edited | `"mode": "config"` |
| maintainer scripts (preinst, postinst…) | **nothing, on purpose** |

**No scripts.** A package is a list of steps from a fixed set. The manager can show what a mod will
do before it does it, undo it exactly, combine it with other mods, and refuse a path that leaves the
game folder. A package with a script could do none of that, and a `.gdimod` from a stranger would be
as dangerous as an `.exe`. The cost is that a mod can only do what the manager has a step for. For
game-specific file formats, see [handlers](#game-specific-file-formats-handlers); for tools that
aren't file changes at all, [plugins](#plugins).

**Desired state, not install/uninstall.** The player ticks mods; Apply makes the game match. For
every file any mod touches, the manager starts from the original and applies each ticked mod's steps
in order. It never patches a patched file. That is why mods can be switched in any order, why two
mods can patch one exe, and why "All off" is byte-exact. It's also why a mod update needs no
uninstall logic: files the new version doesn't have simply aren't wanted any more.

**What changed behind the manager's back is sorted by what it can be** (0.7.0). If a managed file is
no longer what the manager put there, the first of these that fits decides. Is it the saved original
(Steam verified the files)? Then the mod is simply put back. Do only `ini` steps change it? Then the
game has saved its settings, and it is sorted key by key: the record knows which keys the mods set,
to what, and what was there before. A key that still has the mods' value is the mods', and goes back
to what was there before them. A key with another value, or one that is gone, was changed by the
player, the game or an update, and is theirs from here on. The original becomes the file worked out
like that, so the player's changes stay after "All off"; while the mods are on, Apply sets the mods'
values again. A value the game only wrote in its own way (110 as 110.000000) still counts as the
mods'. Is it gone, and the game never had it? Then something deleted it, and the manager says that
antivirus programs do that. Is it gone, and there is a saved original? Then the original stays the
original: Apply puts the mod's file back, and "All off" restores what was there. Anything else is
something new: *that* is the original now. The one before it can be the player's own file (a map they
made), so it isn't thrown away (0.9.0): it is kept in `set-aside/<game>/<date and time>/` in the
manager's folder, and the note, Apply and `status` say so. The exception is a file that a Steam update
replaced, by the same evidence that holds a mod (another build number, and written no later than Steam's
"last updated") and only if Steam's list of the game's files can be read and has it; without the list it is kept: then the
one before it is the game's old version, which nobody needs, and it isn't kept. Originals from a Wine
prefix that is gone are kept as well. Nothing in there is ever deleted by the manager. An original is moved there, or copied when something else still needs it or the folder is on another drive. It is never a second name of a file the manager relies on, so the player can do with it what they like. Its room is counted beforehand on its own drive, and the message says that the folder is theirs to empty. Settings files that
are sorted key by key are not kept there: what was in them lives on in the file.

**A mod is held after a game update changed a file it replaces** (0.8.1; since 0.9.1 also when the
update brings a file of the same name as one the mod added, if Steam's list has it: that file is the
original from then on). The game owns its files, so a
file the update brought is the game's. What was wrong was the next step: the mod's old copy went
straight back over it. A byte patch, a delta, an ini or a lines step carries what it expects; a whole
file doesn't. So when Steam's build number is another one than on record, and a file that a mod replaced
or removed is neither what the manager put there nor the saved original, every mod that was in the game
and replaces or removes it is held, and so is what requires it. It counts as not in the game, all of it,
because half a mod in an updated game is worse than none; its switch stays on. This is worked out before
anything is planned, from the mods' steps and not from who owned the file, so a mod that had lost by
ranking doesn't step in with its own old file. A changed build number is evidence that an update
happened; an unchanged one says nothing, because a game can patch itself under it (a rule built on that
was taken out of 0.7.0 before it shipped). And the update is only blamed for a file that was written
while Steam was at it: one written well after Steam's own "last updated" is the game's or the player's
doing, and is taken for the game's own as before. Without a "last updated" time in Steam's record
nothing says that the update wrote the file, and nothing is held. After the Apply that takes the mod out
nothing in the game tells of it, so the hold is kept in config.json (`held`, for that build of the mod),
also for a mod that was switched off when it went out. It ends when the player says "apply anyway" (good
for that build of the game), removes the mod, or uses another build of it; switching it off and on again
doesn't end it, because that is what one tries first. A mod that wasn't in the game is the player's
choice for the game as it is, and isn't held. `expect` is stricter and comes first: such a mod is
refused. An update that touched none of these files leaves nothing to apply, so state.json keeps the old
build; the manager notes in config.json that the build was seen with the files untouched (`seen_build`,
tied to the hash of the records). Games that aren't Steam's are never held: there is no build number,
and a plugin may switch between the game's patches on purpose.

**The record lives in the game folder**, so it survives the manager being moved, updated, or run
from a second copy on the Desktop. The mod files and the ticks live with the user.

**One process does the work.** The window and the command line are both thin: everything is in
`Gdimm.Core`, and the tests drive the same code the window does.

## Decisions, and why

**C# and Avalonia.** The requirement that decides it: friends on Windows install nothing, and we
both work on Linux. Python needs Python (or PyInstaller, whose output antivirus dislikes more than
almost anything). PowerShell is Windows only, which is why the SupCom manager exists three times. A
self-contained .NET program is one file per system with nothing to install; the same source builds
both; and C# is what both of us already write mods in. The cost is size: about 38 MB for the window.

**A zip with a manifest, not a new binary format.** Anyone can open a `.gdimod` and read it. The
packer is deterministic, so the same folder gives the same file.

**SHA-256 everywhere, checked three times**: when a mod is added (every file against the index),
when a file is written into the game (hashed on its way), and before a patch (the original against
`expect`).

**Crash safety is by construction.** A file is written next to its target and renamed over it, so it
is the old one or the new one, never half of each. Before each file the journal gets a line saying
what it is about to become; after a crash the file itself tells which happened. Originals are copied
to the backup before the first byte of the game changes.

**Identical is shared, different is a conflict.** Four GOME mods bring the same loader DLL: it is
installed once and stays while any of them is on. Two mods with different contents for one path
can't both be on, and the manager names both, unless the player's ranking or a mod's `overrides`
says whose is used (since 0.8.0; see [Mod order](#mod-order)).

**The fingerprint is made from contents.** It hashes the build ids and non-default settings of the
mods marked `"multiplayer": "everyone"`. Version numbers, names and local-only mods are not in it.
So it can't be fooled by two different files that both say 1.5.0, and a UI mod doesn't make it
differ. The Windows and Linux builds give the same fingerprint for the same mods (checked).

**Equal codes mean equal files** (0.7.0). The mods and their settings alone don't decide what ends up
in the game, so three more things count. For a mod with `derive` or `build` steps, the build id of
each plugin it uses. For an archive entry with `only_if_crc`, whether it was left out. And a "local"
mod counts in the multiplayer code when it changes a file that an "everyone" mod puts or changes, or
that such a mod's file is made from; bringing the identical file or value doesn't count. A mod with
none of these gives the same code as before. The facts are written into state.json at Apply
(`plugins`, `left_out`, `changes_files_of`); a record from before keeps its old code until the next
Apply, which then only refreshes the record. The report lists them under each mod, so comparing two
lists can name the reason ("different version of the plugin X"). An order of the mods' lines in a
list that the player or the game changed counts as well (0.9.1, `list_order`): in such lists the order
often is the load order. It is in the record only when the lines stand otherwise than the manager
would put them, so a code changes for nobody else, and the Apply after such a change only brings the
record up to date. One thing it doesn't even out: a
local mod with a step for one system only counts on that system, because there the files do differ.
One exception is the maker's to make (0.9.3): a setting marked `personal` is left out of the
multiplayer code, so there equal codes mean equal files but for the values of personal settings. `pack`
refuses one that decides whether a step other than `ini` is done. The code for all mods has no
exception. And the codes are about GDIMM's mods only: what else lies in a loader's folders
(`loads_from`) is named beside them, not counted, because a file that isn't ours has no build and no
maker to ask.

**There are two fingerprints** (2026-12-29, the answer to an open question here). *Fingerprint
(Multiplayer)* is the one above: a mismatch means "you can't play together". *Fingerprint (All Mods)*
is the same calculation over every mod in the game: a match means "exactly the same list". They are
the same code when everyone needs every mod, so a friend can send either, and a code that fits says
what fits. The multiplayer one gives the same code as the single fingerprint of 0.3 did.

**A mod brings pictures of its game, and they are not part of the mod.** An icon and a banner in
`"game"`. They are left out of the build id, so repacking a mod with pictures doesn't split friends
into two fingerprints, and in `index.json` they have a list of their own: 0.3 reads only the list of
files, finds what it always found, and computes the same id. (Checked: every mod we have, repacked,
kept its build id, and 0.3.1 computes the same ids and fingerprint from the new packages. A plugin has no such
list: 0.3.1 shows another build id for one with pictures, which counts nowhere.) Mods can disagree
about the pictures. That isn't a conflict: the one most mods bring is used until the player picks. The
choice is kept as the picture's hash and the mod it came from, so it survives that mod's next version
bringing a new picture. The banner has the shape of Steam's small capsule (231×87), because every
Steam game has art made for it.

**Games that aren't on Steam are the same thing with a folder chosen by hand.** A mod names the game
by an id of our own instead of a Steam number, and the player points at the folder once. Nothing else
in the engine cares where a game came from. On Linux the one extra thing is the Wine prefix, which
Steam would have told us; a game installed inside its prefix (as BFME2 is) gives it away by its path.
A game's own launcher stays out of this: the manager changes files, the launcher starts the game.

**Versioning is enforced where the file is made.** We both forget to bump. So: `version` is
required and must be comparable; a plain `gdimm-cli pack` labels the build `-dev.<build id>` so it can't
be mistaken for a release; `--release` refuses a version number that was already released with other
contents, and records each release in a file that goes into git. On the receiving side, a file with
a known version number but other contents is accepted with a warning that names the problem, because
the friend receiving it can't fix it.

**The Wine DLL override is set in the prefix's registry**, not in Steam's launch options. Launch
options live in a file Steam rewrites while it runs, per account. The registry of the game's prefix
is only in use while the game runs, and is the same place `winecfg` writes to.

## Windows flagging and deleting mods

What gets flagged, in our experience and in general:

1. **A program nobody has seen before.** SmartScreen ("Windows protected your PC") judges unsigned
   programs by how many people have run that exact file. A fresh build has no reputation. PyInstaller
   bundles get the worst of it.
2. **A DLL named like a system DLL**, sitting next to an exe: `version.dll`, `winhttp.dll`,
   `dinput8.dll`, `xinput1_3.dll`. That is how most mod loaders work, and it is also a known malware
   technique, so heuristics dislike it.
3. **A modified copy of a game's exe.**
4. **Scripts in a zip from the internet** (`.bat`, `.ps1`): the zip carries a "from the internet"
   mark that Windows hands on to what is unpacked.

What GDIMM changes about that:

- **One program to trust instead of one per mod.** Friends click through SmartScreen once, for the
  manager. A mod is a data file: there is nothing to run, so there is nothing for SmartScreen to ask
  about. This removes kinds 1 and 4 for everything but the manager itself.
- **No modified exes are sent around.** A `delta` step ships the difference, which is small, isn't
  the game's code, and isn't an executable. That removes kind 3.
- **When antivirus deletes a mod's DLL, the manager notices** and says so, instead of the mod
  silently not loading.

What it does not change:

- Kind 2. When the manager writes `winhttp.dll` into the game folder, the antivirus sees it exactly
  as before. It may also look inside the `.gdimod` on download, since it is a zip.

What I'd do about the rest, in this order:

1. **Sign the manager.** A code-signing certificate no longer gives an instant pass, but it carries
   reputation from one release to the next, satisfies Smart App Control, and gives the
   program an identity that reputation can attach to. There are cheap routes for individuals and for
   open-source projects; which one is available depends on where the certificate holder lives, so
   this needs one of you to look into it. It is the single most effective thing.
2. **Use the well-known loaders unchanged** where possible (BepInEx, UnityDoorstop, Ultimate ASI
   Loader). Their files are known to antivirus vendors; a custom proxy DLL is not.
3. **Report false positives** for our own DLLs to Microsoft. It is free and usually takes days.
4. **Let the player exclude the game folder**, as their own decision. The manager could open the
   right Windows Security page, or ask for it with a clear prompt.

What I did not build, and recommend against: hiding a package's contents from scanners (encrypting
or scrambling them), and adding antivirus exclusions without asking. Both are what malware does. A
scanner that can't see inside a file treats the program that unpacks it as the suspect, so the
manager itself would be flagged, and with good reason. And friends should be able to see what they
are being asked to trust.

## Game-specific file formats (handlers)

Built for the first case, Supreme Commander 2, which was the test of whether the design is as
universal as it claims: its 13 mods had their own manager, written three times.

A mod that replaces entries *inside* one of the game's archives can't be a `copy`: two such mods
must be merged into one archive. The planner was ready for this, since every step that changes a
file is a function from the file's bytes to new bytes, applied in a chain from the original.

- **`archive` is a step of the manager**, not of one game: SupCom's `.scd` is a zip, and so are many
  games' archives. Every enabled mod's entries for an archive are collected and the archive is put
  together once, so conflicts are per entry, not per archive.
- **Nothing is compressed by the manager.** An entry comes compressed from the package, or goes in
  as deflate's uncompressed "stored" blocks. Compressing here would make the result depend on the
  compression library of the day; this way the same mods give the same bytes everywhere.
- **Untouched entries are copied whole**, data and directory line. Converted from the old format,
  the ten mods in a live game came out with every entry identical to what the SupCom manager had
  built; the directory differs only in an informational "made by" number, where this keeps the
  game's own value.
- **What is one game's own is a plugin.** SupCom checks `lua.scd` against a stamp encrypted with
  the game's key. That is a `derive` step ("this file is made from that one") and a plugin that
  knows how. The same shape serves any game with a checksum or signature file. Plugins are therefore
  loaded by the engine now, also on the command line, and neither program is trimmed any more.
- **`overrides`** is the old format's answer to "one mod's file contains another's", carried over
  per entry. It covers the one real case (Sixteen players and Faction colour variants) without a
  list for the player to sort.

`plugins/supcom2-support/convert-sc2mod.py` turns the old packages into mod folders. Other archive
formats (Unity bundles, Unreal `.pak`, SCS) would each be another step of the manager.

Two managers must not look after one game: each takes the other's leftovers for the game's own
files. A converted mod is refused while the old manager's files are in the game (its archives are
copied with `"mode": "new"`, and the changed `lua.scd` and exe fail their `expect`), and the
plugin's page says what the old manager still has there.

## Plugins

A package is a list of file changes. The ATS convoy launcher is not that: it reads encrypted saves,
edits perks in them, trades codes between players, and starts the game from a trimmed copy. No list
of steps expresses it.

The first attempt built such tools into the manager ("modules"). That was wrong for us: a tool for
one game would ship to everyone, and changing it would mean a new manager. So a tool like that is
now a **plugin**: its own package (`.gdiplugin`), added like a mod, that puts pages under its game.
[PLUGINS.md](PLUGINS.md) is how to write one.

The decisions in it:

- **A plugin is code, and is trusted.** A .NET library, loaded into the manager, with no sandbox. Since
  0.8.8 it can be signed, which says that it is from whoever made the version before, not that it is
  safe. We already run each other's scripts; pretending otherwise would buy nothing. The line
  that is kept is between the two kinds of package, and it has three parts. Nothing in a mod runs when
  it is added, inspected or applied. A mod that brings program code runs with the game, as the player
  and with all their rights, which is ordinary modding and also how every documented case of malware
  in mods worked: add mods only from people you trust. And a mod can't arrange to run without the game
  or inside the manager (0.9.1, OffLimits.cs): until then a plain `copy` could reach the system's
  autostart and the manager's own plugins folder. The places for that are refused on the real path, for
  every kind of step, at plan and again at Apply; outside `{game}` a mod can't put programs or scripts
  at all; and only plugins that the player added are loaded (`added_plugins` in config.json, id and a
  hash of the files), whatever lies in the folder. The manager says once, when a plugin is added, that
  this one is a program. Plugins from before are taken over at the first start of 0.9.1, except a folder
  that a game's record has as a mod's files, which is how one that was planted gives itself away (the
  review replayed it with the released 0.9.0: the planted one waits under Settings for a yes, the real
  one beside it is loaded). What is put back obeys the
  same rules (0.9.5): a saved original is not written to a place that is off limits, and no program is put
  back outside `{game}`, at plan and again at Apply. It goes to `set-aside` with a note. What a mod put in
  such a place is taken out only while it is still the file on record. Outside `{game}` nothing gets the
  permission to run. The list of places can't be complete: a program whose own settings name a
  command to run is reachable where it isn't on it.
- **A plugin can be switched off** (0.9.2, `plugins_off` in config.json, by id). Its code runs without
  being asked: when its game is opened, and whenever a plan is worked out for a mod that uses it. So the
  player has to be able to stop it without losing its data, keys and update source, and from where the
  game's mods are: a game's plugins are listed under them. The plugin stays in `Manager.Plugins()`; what
  runs code asks `PluginOff` first. A mod that needs it is blocked with a message of its own, not as if
  the plugin were missing.
- **Whether a plugin has stopped is known, not guessed** (0.9.3). A plugin is loaded into a context
  that can be unloaded. When it is switched off, removed or replaced, the manager lets go of everything
  of it and keeps a weak reference; when that is dead, no thread, timer or handler of the plugin can be
  left, and the row says "stopped". While it lives, something holds on to the plugin, which is not the
  same as running: so the words are "may still run". A false "may still run" is possible (the window
  or .NET holding a class of the plugin's: .NET's JSON cache did, and is cleared by its own hot-reload
  hook), a false "stopped" is not. Native threads of a plugin's own library are outside of this.
- **A plugin describes its page; the manager draws it.** The API is sections of texts, inputs,
  buttons and tables, not the window toolkit. Every plugin looks like the manager in both themes, a
  plugin doesn't break when the manager's window is rebuilt (this one has been, twice), and the API
  is small enough to keep stable: one file, no dependencies.
- **The page is updated in place.** A plugin says "draw me again" after each change, and the manager
  changes the controls that are there instead of making new ones. The first version made new ones,
  and fast typing lost the keyboard partway through a pasted code.
- **The window is no longer trimmed.** A plugin may use any part of .NET, so the manager has to carry
  all of it: 48 MB instead of 38. The command line isn't either, since it has plugins make files for mods.
- **Nothing is unloaded, and nothing needs a restart** (since 0.6.4; before, a newer version of a running plugin
  was used from the next start, and the line that said so was easy to miss). A plugin's library is read into memory
  into a room of its own (an `AssemblyLoadContext`), so its file can be replaced while the manager runs, and a newer
  build can be read into a second room beside it. So a newer version takes the running one's place at once
  (`PluginRuntime.Restart`): the old one is told (`Dispose`, where it has one), is asked for nothing any more, and
  stays in memory until the manager ends. When the old one is in the middle of something it isn't replaced unasked:
  its page then says so in yellow for as long as it is true, with "Reload plugin".

The ATS plugin is the test of all this. The launcher's logic (`launcher/windows/Core.cs` in the
American Truck Sim project, about 1,600 lines) is compiled into the plugin **unchanged**; the page
around it is 300 lines. Today that logic exists twice, in C# and in Python, because no single program
ran on both systems without installing something. The manager is such a program, so the plugin can
replace both of the launcher's windows. It uses the same convoy saves and the same codes: a crew code
made by the Python launcher was read by the plugin.

Still open: the plugin's source is in this repository and takes `Core.cs` from the project next
door. It belongs with the launcher. And compiled this way the launcher's version label says
`v0.0.0-dev`, which other players' lists show as a different build.

### Games that keep their files inside data files (0.6.7)

Final Fantasy XIV has no loose files to replace: everything is in data files, found through two index files, and a
tool that mods it appends to a spare data file and writes new indexes. A friend's proposal (`~/Modding/Final
Fantasy/docs`) showed what that needs that `derive` doesn't give: several files made from many, without holding a
gigabyte in memory, and without doing it again every time the manager works out a plan.

So there is a second thing a plugin can do for mods, `IFileBuilder`, and a step that feeds it, `build`. Mods give
files under names; the plugin says which of the game's files it will write from all of them (`Plan`, quick, asked
at every plan) and writes them when the mods are applied (`Build`, streams). What had to be new in the engine is one
kind of content: a file that isn't made to plan. Every other file is built in memory while planning and known by
its hash; a built file is known by what it is made from (the given files' hashes, the hashes of the game's own files
the plugin reads, the plugin's build), kept as `recipe` in the file's record. The same recipe and an untouched file
mean nothing to do, without building. Everything else is the engine as it was: the original is kept first, each file
goes into place in one step, a game update or Steam's check is noticed, all off is exact.

The plugin builds beside the game (`.gdimm/building`, the same drive) and Apply moves the files in, after the
originals are saved. A plugin that throws while building has changed nothing.

### Starting a game that Steam doesn't start (0.6.8)

A plugin for a game from a disc has a Play button. Written on Windows, it starts the .exe; on Linux that ends in the
desktop's refusal to open an executable. Two things were wrong, and both were the manager's to mend. It took such a
game for a Linux game, because its mods know it by a data file (AVP2.REZ) and only a probe ending in .exe counted as
Windows: so no prefix was looked for, and none could be chosen. Now the folder says it too: .exe files in it and no
program for Linux beside them. And there was nothing a plugin could call, so each one would have had to learn about
Wine, Proton and prefixes: `IPluginHost.Start` does it (`GameStart` in the engine). A prefix that Proton made is run
by that Proton, any other by wine; without a prefix it doesn't guess (wine's own default would be somebody else's
prefix), it says where to choose one.

### Ordinary zips (0.9.5, Import.cs)

Importing converts: the result is a `.gdimod` with copy steps, and everything after that is what it
was, so a zip can do nothing a package couldn't. Where files go is the whole question, and it is never
guessed in silence: the loader mod's rules, a zip that mirrors the game's folder, or the player, and
always shown first, with the programs, the scripts and the archives in it that the manager recognises.
It never says that a zip is harmless: a game or its loader can treat any file as code. The rules are data in the loader mod,
because that is who knows, and the manager needs no list of games to keep up. What a zip needs is taken
from the zip alone, never from what this PC has, or friends would get different builds of one file. Ids
begin with `imported.`. `pack` refuses them, and adding takes one only from a file that importing could
have made: the `imported` note, plain copy steps, no signature, and no key that importing doesn't write
(`updates`, `imports`, `orders`, `settings`, `overrides` and so on). So friends can send each other
imports. It doesn't prove who made the file: somebody can still build a plain copy-only mod with such an
id. Pages on thunderstore.io are only looked up, also for updates, after `gdimm-cli thunderstore on`; it
is off by default, until Thunderstore has been asked. Imports count as needed by everyone unless the player
says otherwise: a needless difference costs a question, a missed one costs a game. A zip with a
dangerous or ambiguous name in it is refused whole, not cleaned. Zip only: a reader for 7z or rar would
be a large new thing that takes files from strangers. A newer version of an import is announced but
never fetched and added by itself, because what is in it has to be looked at again.

### Starting a game the way its mods need it (0.9.3)

Only the manager's own Play uses what mods declare, and Steam's launch options are never read or
written: they are the player's, Steam keeps them in memory while it runs, and a leftover line would
break the game once the mod is gone. So "All off" has nothing to clean up. Arguments go through
`steam -applaunch`, which leaves the overlay and the runtime as they are (tried on 2027-01-01: the
argument arrived after the player's own options, with no question from Steam). Variables and a start
script can't go that way, so the game is started directly, without the overlay; that is offered for
native Linux games and for games that aren't Steam's. Under Proton it isn't: `dll-override` covers the
loader there.

It is an install step and not a key of its own, because the build id is made from the steps: another
argument is another code. A mod stays data. Only a file in the game's folder is started, looked at where
it really is, by its whole path, with a list of arguments and no shell. Steam is the one part that isn't
ours: on Linux it starts games with a shell's command line. 0.9.3 passed it letters and little else,
because nothing promised that it quotes what it is given. Then it was tried with the real client
(2027-01-01, Valheim, two starts): a space, `;`, `$`, `&`, both quotes, `*`, `|`, `>`, `#`, `!`, `%`,
a last `\`, `$(…)` and backticks each came to the game as one argument, unchanged; Steam writes every
argument in single quotes. So since 0.9.4 only Steam's own options and addresses are kept from it.
Windows' client wasn't tried, and keeps its two refused characters. What a mod's script
does when the player presses Play is what a mod's DLL could do as well.

### What an Apply leaves when it goes wrong, and which prefix it was in (0.7.0)

A file that replaces another keeps its permissions on Linux, and an original's own are recorded with
it; a `copy` step can say `"executable": true`. Before the first write, Apply goes through its files
in order and works out the most room each drive needs (a new file is whole beside the old one before
the old one goes), so a full drive is a sentence beforehand, and never a reason that mods can't be
taken out. After a cut, recovery also removes what was half done: temporary files, the `building`
folder, and folders with nothing in them yet; while an Apply holds the journal open, nobody else
recovers from it. What is in memory is hashed while it is written, and a difference from the plan
stops before the game's file is touched. An original is saved by giving the game's file a second name in
`.gdimm/originals`, and put back by moving it (0.9.0): no copy, no room, and the same file with its time
and its other names. Across drives, for links, and for an original that two files share, it is copied.

The state and the journal name the Wine prefix they are about, because `{documents}` is another
folder in another prefix. With a different prefix, planning stops until the mods are out of the old
one. If the old one isn't there any more, the new one is looked at: when it holds what is on record
(a file the manager put there, one of its Wine settings), it is the same prefix in another place, a
library that was renamed or mounted elsewhere, and nothing changes; when it doesn't, the old one was
wiped and what was recorded of it is dropped, with a note. DLL overrides belong to the prefix, not to
a game: `.gdimm-overrides.json` in the prefix lists which games want each one and what was there
before the first did, so a game and its expansion can share a prefix, and the setting goes back when
the last one lets go. A game without its `.gdimm` folder wants nothing.

### Strict with the maker, lenient with the package (0.7.0)

Whoever makes a mod or plugin is told about every key the format doesn't know, and about steps that
could never do anything: `pack` refuses them, and so do `try` and `inspect` on a folder. A finished
package is read as before, unknown keys ignored, because a newer manager may have made it;
`min_manager` guards new features. What can be said comes from one table (KnownKeys.cs): a new key
is one word in it. For building plugins the same idea holds at run time: `Plan` is a promise, `Build`
can only write what is in `Writes` and open what is in `Reads`, and a broken promise is reported with
the plugin's name and the rule, before anything in the game is changed.

## Updates

The Downloads page needed something real behind it or it had to go. What is behind it is the
smallest thing that works without a server of ours: a mod names the address of a **feed**, a small
JSON file listing the newest release of each of its maker's mods with their hashes, and the manager
reads it. `gdimm-cli feed FOLDER` writes one.

- Anything that serves files can host it: a GitHub release, a web folder, a folder on a network
  share. No API of any one site is used for a feed (GitHub's is asked only for a repository the player pasted that has no feed; see below).
- The manager only ever fetches files. It sends nothing about the player or their games.
- A download is announced, fetched and installed in three steps the player sees, and the new version
  goes into the game only with Apply. No mod updates itself.
- There is no catalogue and no searching for mods. Finding a mod is still someone sending a file or, since 0.8.5, an address;
  the feed is for the second version of it.

**From an address** (0.8.5, FromAddress.cs). The player can paste an address under Downloads: a file, a
feed, or a GitHub repository, which stands for its latest release (its feed.json, or else its .gdimod
and .gdiplugin files). There is still no catalogue: somebody has to give the player the address. What
is there is shown with its game, size and host before anything is added. Where the address can't say
what a file is, the file is downloaded first and asked about then, and a file that isn't what was
announced is asked about again. A plugin always needs a yes of its own, and that is never the
highlighted button; on the command line `--yes` alone never adds one. The server is not trusted:
https at every redirect, limits on size, number and time, files under names of ours, and a file opens
only as the kind it came as. Nothing says who made a file, though: a mod or plugin is only as good as
the address, which is why the manager's own updates are signed and these are asked about. A package
that names no feed is looked for at the address it came from, from then on (config.json, "sources",
by game and id: two games can each have a mod of one id from different makers); a link to one file
can't be asked again, and the player is told so. The first address stays the one that is asked:
another address that brings the same file, or a later version, doesn't take its place, and says so.
What comes back from a remembered address has to be for the same game. On the command line a
plugin's update needs `--trust-plugins` like its first install. Names from a package are cleaned of
control and direction characters where they are read, because they are now shown from anywhere.

**Who made it** (0.8.8, Signing.cs). A new version used to be believed because of the address it came
from. Makers can now sign their packages (RSA-3072, PSS, SHA-256, the routine that checks the
manager's own releases). It is recommended and never required: a maker who loses a key, or doesn't
care about it, must not lock anybody out, and that would be worse than no key at all. There is no
list of makers, and the manager never says whose a key is, only whether it is the same as before.
The first key seen for a mod (by game and id) or plugin is remembered, and a file with another key,
or with none, is a question that only a person answers; the update check, `updates --install` and
`add --yes` never do. Only a file that was changed after signing is refused. What is remembered are
the keys of the newest version that was added, with that version's number, and only a newer file
changes it: otherwise an old release, genuine and signed with a key given up since, would bring that
key back (the review found exactly that). Files that come together are asked about and added one
after the other, because each can change what the next is compared with, and a no holds for that
file until all of them are done. The signatures are in the zip's comment, because every entry of a
plugin's zip counts in its build id: so the build id and the fingerprints are the same with and
without them, in older managers too. What is signed names the kind, the whole content hash, the
manifest and every file, because the build id leaves out the version and the documents, and an old
version could otherwise come back under a new number. It also names every key in the file, so nobody
can put theirs beside the ones that are there; a key is replaced by signing with the old and the new
one. A plugin is unpacked beside the old one, and takes its place only when what was unpacked is what
was checked. An update must also be the mod, version and game it was announced as. A game can have
more than one name, and the manager takes two names for one game when they lead to the same folder:
so a file that has a signed mod's id under another game's name is asked about like one with another
key (the second review got an unsigned file into a signed mod's place that way). When the version
the keys came from is removed, the newest that is left stands for it. Nobody hands out ids (0.9.0): an
unsigned plugin under an installed one's id, with another name or other authors, is a question like the
one about keys; for a mod, other authors alone are a question (0.9.1) and another name alone isn't. Where the key is another one too, the question says both. A known key answers it. "Signed" says
that a file comes from whoever signed the version before, never who that is or that it is safe. What
stays possible for somebody who takes over a feed is hiding a release, offering a genuine signed one
that isn't the newest, and everything against a player who has no signed version yet.

**The manager itself** (0.8.4) is updated from its releases on GitHub. At start, at most once an hour (0.8.6; once a day before, which missed a release that came out later the same day),
and when the player asks, it sends one plain request with nothing in it but the program's name and
version. A newer release is a notice; nothing is downloaded or replaced without a click. The place
the files come from is not trusted: an updater that believes its server installs whatever somebody
who took the server over puts there. So SHA256SUMS.txt has to be signed (RSA-3072, PSS, SHA-256) with
a key whose public half is built in (ReleaseKeys.cs) and whose private half is on the release makers'
own PCs and never on GitHub; `scripts/release.sh` signs, and refuses to publish without the key. The
version and the archive's hash are taken from that signed list, and a version that isn't newer than
the running one is never installed. It talks only to GitHub's own hosts, over https, and follows no
redirect elsewhere. The new program is started once, only to say its version, before it takes the old
one's place. On Linux it is renamed over the old one; on Windows the running one is renamed aside
first and removed at the next start. If anything fails, the old one is put back. It waits for an
Apply to end. What stays possible for someone who takes over the repository is hiding a release, or
offering an older signed one that is still newer than the player's; a stolen key defeats all of it,
and a key is replaced by a release that knows both the old and the new one. The command line in the
mod kit doesn't update itself: `gdimm-cli update-check` says whether a newer kit is out.

## The window

The window follows the "Loadout" mockup (2026-12-23): a Windows 11 style shell at ordinary desktop
sizes, a list of pages and games at the left, the page at the right, one status line. Light and dark,
with the system's choice by default. Its colours, sizes and spacing are the mockup's.

What was changed to fit what the manager really does:

| In the mockup | Here | Why |
|---|---|---|
| Deploy | **Apply** | the word the rest of the manager uses |
| Enabled / Disabled | **On / Off** | |
| Mod fingerprint | **Fingerprint (All Mods)**, **Fingerprint (Multiplayer)** | two questions, two codes |
| Load order: a number column, move up/down, "the lower one wins" | gone | two mods that change the same file differently are refused, not ordered. Since 0.8.0 the player can rank them |
| Category column | **Who needs it** (everyone, the host, just you) | a mod has no category; it does have this, and it is what the multiplayer fingerprint goes by |
| Status: up to date / update / conflict | On, Off, **On after Apply**, Off after Apply, Settings changed, Missing requirement, Conflict, Update | what the engine knows |
| Profile selector | gone | not built |
| Add a game, Scan for games | **Add a mod**, Refresh games | a game appears with its first mod |
| Last played | gone | not known |
| Play | kept, for Steam games | asks Steam to start the game |
| Deployment method, "Back up original files", staging folder | gone | there is one way, and originals are always kept |
| Open in editor | gone | a document is inside the mod's file; a settings file is written by Apply |
| Hotkeys with Ctrl/Alt/Shift | one key | the mods take one key code |
| Its own title bar | the system's | it can't be drawn on Linux, and one look for both is worth more |
| Downloads: pause and resume | cancel only | |

What was added: **All off** (since 0.6.0 "Switch all mods off", see below); "What it changes" for the selected mod; the notes about what happened
behind the manager's back (Steam's Verify, a game update, a deleted file); the pasted fingerprint
also taking a friend's whole mod list and then saying which mod differs ("Copy mod list", in the
advanced details); plugins and their pages; the games' own icons and banners.

**The window's size** (2026-12-29). The page used to stop at 1280 and stay at the left. Now the Library
and the mod list use all the width: tiles share a row evenly, at least 272 wide and all of one height,
and the mod's details get wider with the window (a third of the page, from 310 to 430). Below 812 of
room the details stand under the list, and below 1008 the list at the left folds to its icons. Pages of
text and settings stop at 932, where lines get too long to read.

### A game's page, drawn again (0.6.0, 2026-12-29)

The Mods page worked and felt clunky: a box to choose the game in, three buttons above everything
(Add mod, All off, Apply) that belonged to nothing near them, no way to start the game, five bands of
different boxes before the first mod, and text a size too big. It was drawn again as a web page first,
`draft/index.html`, which can be clicked through with sample data. That drawing was agreed on and is
what the window follows now; its sizes, spacing and colours are in `App.axaml`, and where the two
differ the drawing is right. What changed:

- **A game has a head** in place of the box that chose it: its picture, soft behind and sharp in
  front, its name, one word about its state, **Play**, and "⋯" with everything else that can be done
  with the game (folders, pictures, the mod list to copy, the advanced details, all mods off, revert).
  The way to another game is the list at the left, where the game that shows is marked, or back to
  the Library.
- **One bar under the page speaks about the game's state**, and only when there is something to say:
  what waits for Apply (counted, and named while it is three or fewer), what stands in its way (with
  the button that puts it right: switch on the mod that is needed, or revert), what failed, what was
  just done. It slides in under the page, so nothing on the page moves, which was the rule the old
  line of fixed height was there to keep. **Cancel** in it puts switches, settings and versions back to
  what is in the game (`Manager.BackToApplied`).
- **"All off" no longer applies by itself.** It is "Switch all mods off" under "⋯": it flips the
  switches, and the game follows with Apply like any other change, or not at all with Cancel. One way
  for every change to reach the game was worth the second click.
- **The fingerprints are a strip in the head**, with the box for a friend's code. What a pasted code
  means lies over the page, under that box.
- **The list** says under each name what the mod is, not who made it (that was the same name on every
  line). Its Status column says only what the switch doesn't: waiting for Apply, a problem, an update,
  or, quietly, that the mod really is in the game. What the list shows is chosen in a box, not with a
  row of buttons.
- **The selected mod has three tabs**: About, Settings, Files. Settings are changed there, beside the
  list, and the page that held them is gone; what they write into the mod's file is under Files with
  the technical details. The pane stays in view while a long list is scrolled.
- **The bin always answers.** A mod that is in the game can't leave the list; the bin was grey then,
  with the reason in a tip nobody saw. Now it opens a small window that says why, with the step that
  is missing as a button.
- **Text is 12, and 11 beside it**, on Linux and Windows (9 point, what Windows' own windows use);
  controls are 30 high. 14 was the mockup's size and read as large in Noto Sans.
- **The advanced details are one line each.** A folder never wraps: its middle gives way and the
  game's own folder name stays whole (`PathText`); a click opens it. In the game's head they are its
  folder and, for a Windows game on Linux, the Wine prefix under it. Under the list only how many
  files are changed is left: the list of what Apply would do and the mods' folder went, the first as
  noise at every switch, the second because the selected mod's folder button opens it.
- A plugin's page has the way back to its game and no Play of the manager's: a plugin that starts the
  game its own way brings its own button. Beside the page (under it in a narrow window) stands what the
  plugin is, in the same form as a mod's details: what it is for, version, game, pages, what it makes for
  mods, and the technical details, with a button to its folder and one to reload it (since 0.6.5; it used
  to be one line under the title).

How it was checked against the drawing is in `~/Modding/.Data/avalonia-from-an-html-drawing.md`.

What came out of using it (2026-12-23, and the errors 2026-12-29):

- **Nothing above the mod list changes height.** The first version showed "Changes not applied" as a
  bar that appeared above the list, so the list jumped under the pointer at every switch. Then one
  line was always there and always as high; since 0.6.0 it is the bar that slides in under the page.
- **Errors have one place.** The bar under the page names what stands in the way; "Show details" opens a window with one plain
  text to read, select and copy. Problems are sorted by kind (unexpected files, other game version, something missing,
  conflict), and one problem names all the files it is about: five leftover files are one problem, not five boxes. The
  text starts with the manager's version, the game, its build and the mods, because it is made to be sent to someone who
  helps; the player's home folder is written as `~` in it. A state in which nothing was changed is amber. Red is for
  something that was tried and failed.
- **Text is drawn the way the desktop draws it.** The toolkit draws its own text, and left alone it
  was soft grey smoothing in a font of its own choosing, like no other program on the PC. On Linux the
  manager now reads what the desktop is set to (the `Xft` settings, else fontconfig: how strongly
  letters are fitted to the pixel grid, and whether the screen's colour stripes are used) and its
  fonts, and does the same. This needed the toolkit's next major version (Avalonia 12), which has a
  switch for hinting that 11 lacked; the upgrade touched a dozen lines of the window and none of any
  plugin, which is what the plugin API not exposing the toolkit was for. Settings has "Sharper" and
  "Softer" for when the system's own isn't wanted. On Windows the toolkit's own choice is kept.
- **Text weight.** With the right font and hinting, text still looked heavier than in the mockup.
  Measured against Qt (what the rest of a KDE desktop draws with), same font, size and colour: the
  toolkit's renderer lays down about 30% more light for light text on a dark background, and about
  25% less ink for dark text on a light one, in every hinting and smoothing mode. It blends letters
  differently and has no setting for it. What can be chosen is the face: in the dark theme its Light
  face comes out at 94% of Qt's Regular. So in the dark theme on Linux, ordinary text is set in Light
  and emphasised text in Medium, to look the weights they are meant to be. "Text weight" in Settings
  overrides it. The light theme is left alone: a little thin reads as crisp, a little heavy as wrong.
- **Colour.** Seven tints in Settings: the accent, and a faint tint of it in the surfaces. Purple is
  the default. "Grey" is the mockup's own look, untinted grey surfaces with a blue accent. Each is
  defined for the light and the dark theme.

The name is still Green Dragon Inn; "Loadout" was the mockup's.

## Where a game is, when Steam doesn't know

A friend had The Battle for Middle-earth II in `C:\BFME2`, where a repack's installer had put it, and needed help to
find that folder for the manager. The manager knew nothing about where such a game might be: it asked for the folder.

Two ways to do better. The manager could search: drives, Program Files, the registry's list of installed programs.
That is slow on a hard disk, finds the wrong copy as readily as the right one, and still knows nothing about any one
game. Or whoever made the mod says where the game tends to be, because they know. That is what was built (0.6.6):
`"look_in"` in the game block of a mod or a plugin, a list of places: a folder, a folder on any drive, a folder in
Program Files, a registry value the installer writes (`Hints.cs`, `Manager.Locate`). The manager looks in exactly
those, takes the first that has the game's own file in it, and searches nothing. What the player chose comes first;
when no place fits, the game's page says which were tried.

The list is in the mod and not in the manager, so a new game, or a new repack with a new default folder, needs a new
version of a mod and not of the manager. Every mod and plugin for a game adds its places to the same list.

## Where mods go: into the game folder, on purpose

Apply changes the game's own folder and keeps what it replaces. The alternative that mod managers
for big modding scenes use is to leave the game untouched and start it some other way, so it sees the
mods without them being in its folder. That was considered and not chosen as the base, for these
reasons:

| Way | What it takes | Why not as the base |
|---|---|---|
| A virtual file system: hook the game's file calls so it "sees" mod files (Mod Organizer) | injecting code into the game on start (Mod Organizer does run inside Proton by now, and Linux managers use overlay file systems without injecting) | it is what antivirus flags hardest; it breaks with each game's launcher and anti-tamper; and the game folder no longer says what the game will load |
| A second game folder made of links to the real files, with the mods over them, started in place of the game | hard links (no space, same drive), and a way to start that copy | Steam starts the game from its own folder. Starting a copy means going around Steam: some games refuse, and on Linux the Proton setup has to be reproduced. Per game, it works or it doesn't |
| Loader-level: the loader reads mods from the manager's folder | a loader that can (BepInEx, some engines) | only for mods of that loader; the loader itself still goes into the game folder |

Writing into the game folder works with every engine, every store's launcher and Proton, needs no
code running inside the game, and is already exact to undo. Its costs are real but small for us: the
game folder is changed while mods are on, and Steam's Verify or an update undoes it until the next
Apply (which the manager notices).

The second way is worth having as an **option per game**, not as a replacement: it is what the ATS
launcher does, it is what makes several setups of one game possible side by side, and for a game
where it is known to work it is the nicer experience. The engine is ready for it: the planner already
works out every file from the originals, so the only new part is writing the result into a linked
copy instead of the game folder, and a "Play" that starts the copy. It needs a per-game note of
whether the game can be started that way, which is knowledge a mod (or plugin) for that game can
carry.

## One game, two ids

A mod says which game it is for. Two people who each start modding a game could name it differently,
and the manager would show two games.

- **A Steam game can't collide.** Its key is the Steam number, not a name. Two mods that spell the
  name differently are the same game; the newest mod's spelling is shown.
- **A game that isn't on Steam** has only the id its first mod maker made up (`bfme2`), and that is
  where it can go wrong. Two things stand against it.

**Prevention: a list of the ids we use.** `games.json` in this repository lists every game by its
Steam number or its agreed id, with its name and the file it is found by. `gdimm-cli` carries the list,
and `gdimm-cli pack` checks every mod and plugin against it:

- a mod for a listed game, named the listed way: packed;
- a mod whose game has a listed game's file or name but another id (a made-up id for a Steam game,
  or `lotr-bfme2` when `bfme2` is listed): **refused**, with the line to write instead.
  `--new-game` is for when it really is another game that happens to share a file name;
- a mod for a game on Steam that isn't listed: packed, nothing to do;
- a mod for a game that isn't on Steam and isn't listed: packed, with the exact line to add to
  `games.json`. Add it before the mod is released, and tell the other one.

`gdimm-cli known` prints the list. It only works as far as it is shared: it is in the repository so that
both of us build `gdimm-cli` with the same one.

**Repair: one game under two ids, on a player's PC.** For when it happened anyway and both mods are
out. The second id becomes another name for the first, and the mods of both are listed under one
game. The manager gets there in three ways:

1. *The list says so.* A game's entry can name other ids it was released under (`"also":
   ["lotr-bfme2"]`). That fixes it for everyone, in the next build of the manager.
2. *The folder proves it.* Two entries that turn out to be the same folder on this PC are joined
   without asking, and the Library page says so once.
3. *The player says so.* An entry that wasn't found, whose game file is in the folder of one that
   was, is offered: "Is A the same game as B?" It is only offered, because a file name alone
   (`Game.exe`) proves nothing. `gdimm-cli same A B` does the same.

Of two joined ids the Steam number is kept, else the one in the list, else the first in the alphabet.
What the player switched on under either id stays on. Joining by 2 or 3 can be taken back
("Separate" in the advanced details, `gdimm-cli separate ID`). Nothing in the game moves in any of this:
what is in a game is recorded in the game's folder, not under its id. A mod's own id is not touched
either, so the fingerprint doesn't change.

## Versions on the player's PC

At first the list held one version of each mod: a newer file replaced the old one, and an older file
was refused. That made the two things that actually happen awkward. A release with a regression
meant finding the old file again and removing the new one first; and several builds of a mod under
test (Crime Scene Cleaner's co-op, say) couldn't stand side by side.

So the versions that are added are kept, and one of them is the version in use.

- **What is added is what is used.** Dropping a file means "this one", so it becomes the version in
  use whether it is newer or older. The message says which way it went and that the other is kept.
- **Going back is a choice.** The mod's details have a "Version" list when there is more than one.
  Choosing is like any other change: it shows as not applied, and Apply swaps the files, from the
  originals as always.
- **Test builds don't collide.** `gdimm-cli pack` gives each a label made from its contents, so they are
  different versions to the manager and all stay.
- **Which of two test builds is newer** their labels can't say: they are hashes. Between two of one number
  the message says "replaced", and which was made later by the files' dates (0.9.0).
- **One number, one file.** A second build under a released number replaces the first and is called
  out, as before.
- Settings belong to the mod, not the version, so they survive a switch; a value the other version
  doesn't accept falls back to its default.
- Updates are offered against the newest version a player has, not the one in use: someone who went
  back to 0.5.0 on purpose isn't told about 0.5.1 again.
- Plugins have one version at a time: the one added last.

**Older versions have a limit** (0.7.0). Keeping every version for ever is too much when one is
310 MB. The version in use, the one in the game, the newest, the one before it (one step back is
always possible) and every pinned one always stay. The others are "older versions": for each mod
they stay while together they are within the limit in Settings (500 MB at first; from "None" to
"Keep everything"), and the oldest go first. This runs only when a version of that mod is added, or
with "Clean up now", which asks; never at start-up and never during Apply, so a new limit deletes
nothing by itself. When what is in the game can't be known (the game isn't found, its records can't
be read), nothing is let go. Test builds of one number are ordered by their file's date, because
their label is a hash. Pinning a version is the way around the limit for testing
(`gdimm-cli keep`). A version that is let go is deleted, as one that is removed by hand always was.

## When the manager itself fails

The window used to close without a word when something failed that nothing was prepared for. The
first time it happened for real, the cause was not the mod being looked at: the manager had been
rebuilt while a window from the old build was still open.

A program that is one file goes on reading parts of itself from that file while it runs (the part
that draws documents, the first time one is opened). Put another build at the same place and the open
window looks for those parts in a file that is laid out differently, and whatever needed one fails.
On Windows the file of a running program can't be replaced; on Linux it can.

- **The open window notices.** When it is brought forward or draws a page, it compares its file with
  what it was started from. If it was replaced, a bar on every page says so and offers "Start again".
- **An error no longer closes the window.** It is written to `errors.log` in the manager's folder,
  and a box says what went wrong in the error's own words, with "Copy the details". If the manager
  was replaced, the box says that this is the likely reason. An error that keeps coming back many
  times a second still closes the window, so it can't sit there only looking alive.
- `scripts/publish.sh` says when a manager from the folder it is about to replace is open.

## The manager's own version

The manager sat at 0.2.0 through a dozen changes, so "which build do you have?" had no answer. Now:

- `<Version>` in `Directory.Build.props` is raised with **every change**, in the commit that makes it (since 0.6.1). It
  used to say "every change that is handed out", and then six changes in one afternoon all went into `dist/` as 0.6.0,
  told apart only by the commit in brackets. A spare number costs nothing; two builds under one number cost a question.
- Every build carries the commit it was made from and shows it everywhere the version is shown:
  `0.3.0 (1a2b3c4)` in the status bar, under Settings, in `gdimm-cli version`, in `errors.log`. A
  build made from uncommitted changes says `-dirty`.
- `scripts/publish.sh --tag` marks the commit as `v<version>` in git, and `publish.sh` says so when
  a version number was already given out from another commit.
- Plugins are built without the manager's commit in them: the same plugin source gives the same
  file, so a released plugin version can be built again.

## Mod order

Two mods that change the same thing differently can't both be on, unless something says whose is
used: the player's ranking (below), a mod's `overrides`, or an archive entry's.

**The mods' ids don't decide whether two mods work together** (0.7.0; before, they did in a few
cases, silently). A file's steps are tried in the order of the mods first (what a mod needs comes
before it, then by id). When that is refused they are tried by kind: what puts, removes or makes the
whole file, then deltas, then patches, ini values and archive entries; and last with the mods that
bring a delta after the others, for a delta that was made from another mod's patched file. A mod's
own steps never change places around its own whole-file step. The first order that works is used;
what a refused order had noted is forgotten with it. When none works, the player is told that two
mods can't be on together if the mods' own order showed that, and otherwise what is wrong with the
order by kind. Whatever would be settled by the order alone is a conflict: two contents for one
file, a copy against a remove, two values for one ini key. The one exception is an ini value of a
mod that `requires` the other: its author declared the order, so its value is used and the plan has
a note. `expect` is always about the game's own file, so it is checked for every patch until a step
has replaced the whole file.

**The player's order is a ranking, not pairs** (0.8.0). One list per game, highest first, of the mods
the player has ranked. For anything contested, the highest one that is on and brings it wins; when it
goes the next one does, without asking. Mods that aren't in the list stay refused on conflict, so the
default stays safe. (Pairs, "let A win over B", don't hold up with three mods: they can go in a
circle, and when the winner goes the two that are left were never decided.) What can be contested is
one value against another: a copied file, an archive entry, an ini key, a file given to a plugin.
Overlapping patches, two deltas, and a copy against a remove stay refused, and so does a file that
the losing mod changes in further steps of its own: those were made for its own copy. The author can
say it too, with `overrides` in mod.json; a ranking of both mods is stronger, an archive entry's own
`overrides` ("mine contains theirs") stronger still. The loser's steps are taken out before the file
is worked out, so the rules about the order of steps see only what is left. Who won over whom is on
record (`wins_over`) and in the code, only when something was contested; every mod that brings the
winning contents has won, wherever it stands, because the files are the same. In the multiplayer code
a win counts only between mods that count there: a friend without the losing local mod has the same
files. What a ranking can't say is "A wins this file and B that one": that is a small mod of its own
that declares `overrides`.

**Two mods that each add a container never meet as files** (0.9.5, Containers.cs), and the game still
uses only one version of each file inside. The plan compares the lists inside (a zip's checksums; for
`.big` the sizes, then up to 64 MB of contents) and says so in one note per pair of mods. Which one
wins is said only for `.big` in one folder, where the first name wins (Generals from its source, Battle
for Middle-earth from what its modders write); for zips we don't know it well enough. It is a note and
never a refusal: overriding by name is often meant. Formats the manager can't read (Unreal's own
`.pak`) would need a plugin that lists what is inside; that is designed and not built. One plan unpacks at
most 512 MB to get at such lists. A container beyond that is looked into once it is in the game, and a
note says so.

**A choice is about the thing, not about two mods** (0.9.1). "Use C's" puts C above every mod that is on
and brings another value for what was asked about. It used to go above the one mod named in the message
only, and then a third one's could be used. Which answers are offered is tried out with the ranking as it
would be, so none is offered that doesn't work. What is used is a value. A mod that brings the same one
needs no place of its own, and when only another mod's place carried it, the record says so
(`won_through`) and nobody is told that it won. That is only for words: the code has `wins_over`, as
before. Choosing C over A and B also puts A before B, or B before A: one list can't do otherwise, and a
note says so when that settles something else. And when C stood below a mod that wasn't asked about, it
goes past that one too, which can turn round what was chosen between those two before: the button's
tip and `gdimm-cli rank` say which mods those are, before and as it happens.

Two versions of one .NET library in two mods' folders are two files and no conflict, but many loaders
use only one of them. The plan has a note and blocks nothing. It is given for libraries with the same
file name and the same internal name, in different folders that share at least their first folder.
Native ones are left out: they are loaded by their place.

### One order that reaches the game (0.9.5, LoadOrder.cs)

The ranking settled who wins a file that two mods bring. Many games decide something else from an order
they read themselves: the alphabet of a folder, the lines of a list. There is one order for each game
now, and its first mod is the weakest: loaded first, and overridden by every later one. The ranking has
the highest first, so it is read from its end. Where a game uses the first file it finds, the writer
turns the order round and nobody else thinks of it. `requires` counts most, then `load_after` and
`load_before`, then the ranking, pair by pair, leaving out a pair the mods have the other way round.
What is left is a tie, and each place breaks ties its own way: lists as they always did, so no existing
list changed, unless the player had already ranked two mods that add to one list: those lines follow the
ranking from the next Apply. Numbers in names are dense and depend on nothing but the mods that are on
and the ranking. Stepped ones would save renames only by remembering what was there before, and then the
same choices give two players different names. The order is in the code by its effect, in `list_order`,
and only where it isn't the one the mods have by themselves. A local mod can shift the numbers of the
others, not who comes before whom, so the multiplayer code leaves numbers out. The new keys are in the
build id but not in the hash that signatures name: an older manager would call the file forged instead
of asking for an update. Not built: writers for counted or marked lists, XML and JSON lists, numbered
keys and file times, and handing the order to a plugin's builder; `LoadOrder.Sort` is made for them.

A file with a number in its name is the manager's own making. When the player or the mod changed it, it stays
changed as long as the mod is on, and goes along to the mod's next number. It never becomes the game's
own: when the mod goes, or it can't go along, Apply moves it to `set-aside` (the first version adopted
it, and the game then loaded it beside the others, after all off too; the second set it aside at every
Apply, and a player's settings with it). Files that only get another number are renamed, and what no mod
brought in a numbered folder goes along, where the name is free or becomes free in the same Apply;
state.json has whose each numbered folder was (`numbered_dirs`), so a cut Apply can be finished. A list that is written anew because of the ranking says so in a note.

### Lists that several mods write to, and mods for several versions of a game (0.8.0)

A list the game reads (plugins, paths) used to be a file two mods both had to `copy`, and so a
conflict. A `lines` step only says which lines have to be there. All mods' lines go in together,
after every other step, in an order that comes from what is in the build ids: what a mod needs
first, then mods that everyone needs, then the lines' own text. Not the mods' names, which can change
without another build id: equal codes have to mean equal files. A file that only `ini` and `lines`
steps change is the game's and the player's to change as well. The record has each key and each line
that came with the mods, so the file can be told apart into theirs and ours; a line is on record
once, however many steps asked for it. Lines they moved stay where they are (`arranged` in the
record), because the place in such a list often is the load order. `copy` and `remove` can have an
`expect`, compared with the game's own file; `absent` stands for no file, and a file that already is
the mod's own passes. A `delta` can name one patch for each version of the game, and the one made
from the player's file is used; which one is not in the code, as the game's version never was. On
Linux a folder that a plan makes has one spelling, the first one met. On a drive that can't store
permissions, a program is tried once, and the record says so (`cant_run`). `pack` asks for
`min_manager` where an older manager would pass a new key over in silence. A `json` step was looked
at and left: the record would carry over from ini, but changing one value without rewriting the
whole file needs an editor of its own; it waits for a mod that needs it.

### What a plugin is told, and two managers at once (0.8.0)

The first launcher plugin read `.gdimm/state.json` to find out whether mods were in the game, and
worked out the prefix's folders itself. Both are the manager's own business and change without
notice, so the host answers now: the mods and whether Apply has something to do, the fingerprints,
paths in the spelling on disk, the folders behind `{documents}` and the others, Steam's number, and a
line in errors.log. Each is worked out when asked. What a plugin throws goes into errors.log whole,
once per start; a sentence it throws from `Make` or `Plan` for the player is not an error and isn't
logged. The window and the command line can be open together. Each knows config.json as it last saw
it, so on saving, under a short lock, what it changed itself is put into the file as it is now, and
both sides' changes stay; for the very same value, the last one counts. Applying is for one at a
time: the journal is in use until the state is saved, a second Apply is refused, and a plan is only
carried out against the records it was made from (it carries their hash), so one that was worked out
before or while somebody else applied is refused and has to be made again. Before that, the second
one took the first one's files for the game's own, and the saved originals were lost.

**What a held mod looks like from outside, and what a maker is told** (0.8.5). A held mod is on and
not in the game, which a plugin couldn't tell from one that waits for Apply. `GameMod` has `Held` and
the manager's own sentence, as properties beside the record's constructor and not in it, because a
compiled plugin asks for the constructor by its exact form. A hold is no unapplied change; its files
still being in the game is. `pack` also refuses what would silently end up wrong in the game: a
`{setting.x}` that is misspelt or stands where nothing is put in, and two copy steps of one mod that
put different files in one place (a later step that is done in fewer cases than the earlier is
allowed: that is how a setting swaps a file). What may be meant, a setting or a file that nothing
uses, is only noted. And "Revert to the original game" refuses while the mods are in another Wine
prefix, and while another manager is applying: the records are good then, but Revert took "can't be
planned" for "can't be read" and moved them out with the saved originals.

state.json also says where `{documents}` and the other folders outside the game were at the last Apply
(Moved.cs). A game's folder can come from somebody else, and its `.gdimm` with it, so a record is used
only when it is this home's (0.9.5, Records.cs). The home has a secret (`record.key`); a record carries
an HMAC made with it for this one game, over everything in it that leads outside the game's folder:
files, folders, old places, Wine settings, the prefix, and what looks as if it were in `{game}` and is
behind a link. Changes to entries inside `{game}` don't break it: whoever can make them can change those
files too. Each line of a journal has a code that includes the line before it. A record without the
right mark is not read into anything, and nothing is written, not even by looking, until the player has
answered: use it, after seeing which places outside the game's folder it names, or put it away, which
moves the whole `.gdimm` to `set-aside`. Before this, such a record was believed, at first wholly and
then about `{game}` only, and four reviews in a row found a way from a handed-over folder to a file in
the system's autostart. A record made of anything but ordinary files and folders, or naming a path no
manager writes, can only be put away. What a used record puts back obeys the rules for mods, and behind
a link it counts as outside the game. Records from before 0.9.5 get the mark at the first start, if the
game is there then and this home had choices for it. An older manager that applies in between leaves no
mark, so the player is asked. An old place is followed only in the player's own home folder or the
game's Wine prefix; what the mods had put there is taken out if it is unchanged, and what can't be taken
out stays, is named with the reason, and stops nothing. Another Wine prefix is not this case: the rule
above decides it.

Nothing is written, given permissions or deleted through a link (SafeFile.cs): a temporary name is
cleared by its name and made anew with CreateNew, and a saved original is compared by its hash before it
is used. The reviews' way in was not the place a file was going to but the name beside it
(`file.gdimm-new`), which the manager opened and a planted link answered. A folder in the game's folder that is a link leading out of it
has no say in what may be written: behind it data goes in and comes out again, but no program and no
permission to run (the fourth review had an honest mod's library land, able to run, in a folder beside
the game through a link that came with the game's folder; a player whose own link it is has to put a
real folder there for mods that bring programs). What stays open is a program
that runs at the same moment and swaps a folder between the look and the opening. The journal's lines
are on the disk before what they describe is done, up to 256 actions at a time.

### Sixty mods made to collide, and a real pack (0.9.1)

A second round with only the kit: one agent ported a Valheim pack of a dozen BepInEx mods, another made
about sixty small mods to meet each other in every way. Refusals held, and so did "the order of adding
doesn't matter", except where a `config` copy met another step on the same file: the second Apply took
the player's file for the mod's own and wrote over it. A file that was there first is the player's at
every plan now, and other steps work on it as if the config copy weren't there. A file that the game
saved with every value and line of the mods still in it is nothing to do, and its record stays as it
was (`Spawn=Disabled` and `Spawn = Disabled` had been a change at every start). All off calls it the
normal game only when nothing of the mods stays; what does is remembered in config.json (`left`),
because `.gdimm` is gone then. A bare code says only whether it is the same: the manager doesn't guess
why it isn't.

### Three makers who had only the kit (0.9.0, 2027-01-01)

Everything above was made by people who know the manager. So three agents were given the mod kit and
nothing else, and asked to make and install mods and a plugin for real games. They got there, and each
of them first had to find out something that the kit should have said.

- **The kit pointed at things it didn't contain**: a plugin to copy from, a test, a script for a pretend
  Steam library. It has two plugins with their source now, `gdimm-cli init DIR --plugin` writes a third,
  and `scripts/modkit.sh` builds the examples from the kit alone and follows every link in the guides.
- **There was no safe way to see one's work.** The guide said "drop it on the window", and that window had
  the real games in it. `try --keep` now says how to open the window on the pretend game. `try` itself
  passed mods that had changed nothing, never looked at a plugin's page, and on some systems used real
  folders outside the game; it says the first, asks for the second, and has pretend ones for the third.
- **A player's own file was lost** in a folder that isn't only the mod's. Custom maps lie beside the
  player's; a mod's map had taken the place of one of the same name, the game rewrote the mod's, and
  the saved one was dropped as out of date. That is what `set-aside` is for. Which copy mode suits such a
  folder is in PACKAGING.md, with what the manager can't see: Workshop items, and what Steam's cloud does.
- **A plugin's messages** were in a banner at the top of its page: it moved the page, and nobody at the
  bottom of a long one saw it. They are in the bar under the page, where the rest of the manager speaks.
  A plugin can open a folder, lead the player to the mods, and ask which files a mod has; when a page is
  asked for what is on it is written down as a promise.
- **A running game** was looked for by the name of its `probe`, which for some games is a data file. It is
  known by its program now, under Wine too. A start script alone isn't seen.

## Back to the original game

Friends come from other mod managers and from installs by hand. "All off" can't undo those: it only knows what GDIMM did.

**What is original is Steam's to say.** `depotcache/<depot>_<manifest>.manifest` in Steam's folder is the list of every file
of a depot with its size; the game's `appmanifest` names the ones that are installed. `Depots.cs` reads them. On the PC this
was written on, all 243 installed depots had their list. When one is missing, cut short or encrypted, or Steam is in the
middle of an update, the revert refuses: half a list would call the game's own files foreign.

It is two steps, and each is the player's to start (since 0.6.0; before, one button did both):

**Step 1, clean up.** Quick, and most of the time all that is needed.

1. GDIMM's own mods go out the ordinary way. The switches stay, so Apply puts them back afterwards.
2. Everything that isn't on Steam's list is **moved, not deleted**, into `<game> (removed by GDIMM <date>)` next to the game's
   folder: the same drive, so it takes no time and no space. "Put back" returns it, without writing over anything.

The game's own files are not touched by it. What the lists do tell is said before and after: which of the game's files have
another size than Steam's, and which are missing.

**Step 2, Steam's check.** Offered, never started by itself.

3. Changed game files (another size than Steam's) are copied into that folder too. They stay in the game until Steam
   replaces them.
4. `steam://validate/<appid>` has Steam compare every file's contents and download what is wrong. That also finds a changed
   file that kept its size, which GDIMM doesn't look for: reading 56 GB to find it would do Steam's work twice.

Why two: Steam's check reads the whole game. That is minutes for a big game and much longer from a hard disk, and one of us
still has one. What friends bring from other mod managers is nearly always files beside the game's (a loader, a `mods`
folder), and those are gone after step 1. Step 2 is for a game whose own files were patched, like Supreme Commander 2's
archives. When the sizes say so, the window makes Steam's check the coloured button; when nothing looks changed, Close is,
and the check is still there for whoever wants to be sure. On the command line step 2 is `revert GAME --verify`.

**Saves stay.** Some games keep saves, settings, logs and caches in their own folder, and none of those are on Steam's list.
They are recognized by name (`Revert.cs`: folders like `Saves`, `SavedGames`, `steam_cloud`; files like `*.sav`, `*.es3`) and
by `steam_autocloud.vdf`, which Steam Cloud puts into the folders it keeps in step. Moving a save would be worse than leaving
a leftover, because the cloud could take it for a deletion. In a mod loader's folder (`BepInEx`, `MelonLoader`, `Mods`)
nothing counts as the game's own. The window lists both, what goes and what stays, before anything is done.

It is also the way out when GDIMM's own records of a game are damaged: then `.gdimm` goes out with the rest.

Not covered: what other mods put outside the game's folder (Documents, AppData, launch options, Wine settings), and games
that aren't from Steam.

## Not built, with what I'd do

| | |
|---|---|
| Profiles | Several sets of switches and settings per game ("Main playthrough", "Testing"), as in the mockup. The switches are already kept apart from what is in the game, so a profile is a named copy of them. |
| A set of mods as one thing | Export the ticks and settings as a short text ("play with exactly this"), import it on the other side. The fingerprint report is already most of this. |
| Administrator rights | Steam's own library folders are writable; a game elsewhere under Program Files needs the manager restarted as administrator, as the SupCom manager does. Today the error says so. |
| Double-click a `.gdimod` | The window already takes files as arguments; registering the file type is left. |
| Saves | Battle Rock copies save games. A `copy` into `{documents}` with `"mode": "new"` covers handing out saves; migrating a player's own saves is a step that doesn't exist. |

## Open questions for the two of you

1. *(Answered in 0.8.0: yes. Different contents is still a conflict, until the player's ranking or a
   mod's `overrides` settles it. See Mod order.)*
2. **Who holds a signing certificate**, and is it worth the yearly cost?
3. **Where do friends keep the manager?** Today the list of mods is in the user's data folder, so a
   new copy of the program finds everything. The SupCom manager keeps a `mods` folder next to
   itself, which friends can see and understand. `gdimm-data` next to the program gives that.
4. *(Answered: `game.mod`, like `gome.randomai`. PACKAGING.md says how to choose both parts.)*
5. **Mods already installed by hand.** The manager treats what it finds as the game's own. A
   hand-installed mod that is identical to the package is left alone and not tracked; one that
   differs becomes "the original" and is restored on All off. *(Answered: "Revert to the original
   game" is the clean start. See Back to the original game.)* Still open: should the manager notice
   by itself that a game has foreign files, before the first Apply?
6. **Is `.gdimod` the name?**
7. *(Answered: there are two fingerprints, one for each. See Decisions.)*
8. **Should the ATS plugin's source move to the launcher's project?** See Plugins.
9. **Where do our releases go?** The feed works from anything that serves files. Choosing one place
   (one GitHub repository with a release per mod, say) decides the address every mod names.
