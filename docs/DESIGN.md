# Design notes

Why GDIMM is shaped the way it is, what was decided along the way, and what is still open. Written
with the prototype (0.1.0), 2026-12-22.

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
the game-specific things, see [handlers](#game-specific-file-formats-handlers).

**Desired state, not install/uninstall.** The player ticks mods; Apply makes the game match. For
every file any mod touches, the manager starts from the original and applies each ticked mod's steps
in order. It never patches a patched file. That is why mods can be switched in any order, why two
mods can patch one exe, and why "All off" is byte-exact. It's also why a mod update needs no
uninstall logic: files the new version doesn't have simply aren't wanted any more.

**What is on disk that the manager didn't put there is the game's.** If a managed file changes
behind the manager's back, it compares: is it the saved original (Steam verified the files)? Then the
mod is simply put back. Is it something new (a game update)? Then *that* is the original now, and
"All off" restores it, not the old one. Is it gone? Then something deleted it, and the manager says
that antivirus programs do that.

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
can't both be on, and the manager names both. There is no load order and no "last one wins" yet;
see open questions.

**The fingerprint is made from contents.** It hashes the build ids and non-default settings of the
mods marked `"multiplayer": "everyone"`. Version numbers, names and local-only mods are not in it.
So it can't be fooled by two different files that both say 1.5.0, and a UI mod doesn't make it
differ. The Windows and Linux builds give the same fingerprint for the same mods (checked). In the
window it is just "Fingerprint", in a box of its own: it is a check of the mod list, whatever the
reason for comparing.

**Games that aren't on Steam are the same thing with a folder chosen by hand.** A mod names the game
by an id of our own instead of a Steam number, and the player points at the folder once. Nothing else
in the engine cares where a game came from. On Linux the one extra thing is the Wine prefix, which
Steam would have told us; a game installed inside its prefix (as BFME2 is) gives it away by its path.
A game's own launcher stays out of this: the manager changes files, the launcher starts the game.

**Versioning is enforced where the file is made.** We both forget to bump. So: `version` is
required and must be comparable; a plain `gdimm pack` labels the build `-dev.<build id>` so it can't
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

1. **Sign the manager.** A code-signing certificate makes SmartScreen much calmer and gives the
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

Not built. This is where "universal" meets the SupCom 2 mods, and it is the biggest open piece.

A mod that replaces entries *inside* one of the game's archives (SupCom's `.scd`, a Unity asset
bundle, an Unreal `.pak`, an SCS archive) can't be a `copy`: two such mods must be merged into one
archive, and SupCom also needs a matching `.enc` stamp written. The planner is ready for this: every
step that changes a file is already a function from the file's bytes to new bytes, applied in a
chain from the original. An archive handler is one more such function.

Since packages can't carry code, handlers are part of the manager:

```jsonc
{ "op": "archive", "handler": "zip", "file": "{game}/gamedata/lua.scd",
  "replace": [ { "entry": "lua/common/GameColors.lua", "from": "files/GameColors.lua" } ] }
```

- A generic `zip` handler covers SupCom's `.scd` and many others.
- What is truly one game's own (the `.enc` stamp) is a small named handler in the manager.
- A handler declares what it merges (entries) so two mods conflict per entry, not per archive.

The SupCom manager's `sc2mod.json` maps almost one-to-one onto this, so its 13 mods could be
converted by a script rather than by hand. I'd do this next, because it is the proof that the design
is as universal as it claims.

## Modules

A package is a list of file changes. The ATS convoy launcher is not that: it reads encrypted saves,
edits perks in them, trades codes between players, and starts the game from a trimmed copy. No list
of steps expresses it, and letting packages carry code to do it would give up everything the package
format is for.

So the manager has a second kind of thing: a **module**, a page for one game that is part of the
manager itself (`IGameModule` in `src/Gdimm.App/Ui.cs`). A module gets a tab next to "Mods" on its
game, the game's folder from the manager, the shared look, and a line at the bottom of the window to
talk to the player.

The first module is the ATS convoy launcher, and it is the argument for the idea:

- The launcher's logic (`launcher/windows/Core.cs` in the American Truck Sim project, about 1,600
  lines) is compiled into the manager **unchanged**. It was written in C# already, to run inside
  PowerShell on Windows.
- Today that logic exists twice, in C# and in Python, with a test that keeps the two in step, because
  no single program ran on both systems without installing something. The manager is such a program.
  The page (`AtsConvoyModule.cs`, about 350 lines) replaces both of the launcher's windows.
- It uses the same convoy saves and the same codes, so players on the page and players on the old
  launcher can be in one crew. A crew code made by the Python launcher was read by the page.

What this costs:

- **A module ships with the manager.** A new or changed module means a new manager for everyone,
  where a mod is just a new file. That is right for the few tools that need it and wrong for
  anything a package could do.
- **The source is in the other project.** The manager's build takes `Core.cs` from
  `../American Truck Sim` when it is there, and builds without the ATS page when it isn't. If the page
  becomes the launcher, the file should move here and the PowerShell and Python editions retire.
- **The launcher's version label** is filled in by its own build script. Compiled in here it says
  `v0.0.0-dev`, which other players' lists show as a different build.

Tested only as far as reading goes; see the README's status.

## The window

Reworked after the first look at it (2026-12-22):

- **Dark, with rounded surfaces.** One charcoal background, cards a shade lighter, one green.
- **One column instead of three panels.** The games are a strip across the top (it wraps when there
  are many). A game's mods are cards; a card opens in place. Nothing is selected in one panel to be
  shown in another.
- **Three sections per mod**: Information, Mod settings, What changes. "Mod settings" is left out for
  a mod that has none. The section stays the same while going from mod to mod.
- **Apply and All off stay at the bottom**, with what Apply would do, because they act on the whole
  game and not on one mod.

## Not built, with what I'd do

| | |
|---|---|
| Signed packages | Each mod maker has a key; the manager keeps a short list of keys it knows ("from SpookyJello ✓" against "unknown maker"). Worth it once files travel beyond the group. |
| Updates | A mod names a URL with a small JSON of its releases; the manager says "1.5.1 is out". A GitHub releases page would do. |
| A set of mods as one thing | Export the ticks and settings as a short text ("play with exactly this"), import it on the other side. The fingerprint report is already most of this. |
| Administrator rights | Steam's own library folders are writable; a game elsewhere under Program Files needs the manager restarted as administrator, as the SupCom manager does. Today the error says so. |
| Double-click a `.gdimod` | The window already takes files as arguments; registering the file type is left. |
| Saves | Battle Rock copies save games. A `copy` into `{documents}` with `"mode": "new"` covers handing out saves; migrating a player's own saves is a step that doesn't exist. |
| Free space, progress | Needed before a 370 MB mod is pleasant. |

## Open questions for the two of you

1. **Does one mod ever replace another's file on purpose?** The SupCom format has `overrides` for
   it. If yes, the manager needs that, or a load order. If no, "different contents is a conflict"
   stays, which is simpler for friends.
2. **Who holds a signing certificate**, and is it worth the yearly cost?
3. **Where do friends keep the manager?** Today the list of mods is in the user's data folder, so a
   new copy of the program finds everything. The SupCom manager keeps a `mods` folder next to
   itself, which friends can see and understand. `gdimm-data` next to the program gives that.
4. **Ids.** I used `game.mod` (`gome.randomai`). An id can never change once friends have the mod,
   so agree on the scheme early.
5. **Mods already installed by hand.** The manager treats what it finds as the game's own. A
   hand-installed mod that is identical to the package is left alone and not tracked; one that
   differs becomes "the original" and is restored on All off. Putting the game back to stock first
   (Steam's Verify) is the clean start. Should the manager offer that check?
6. **Is `.gdimod` the name?**
7. **Should the fingerprint count every mod, or only the ones everyone needs?** Today a mod marked
   as changing only your own game is left out, so a personal UI mod doesn't make two friends' codes
   differ. If the fingerprint is to be a plain "do we have the same list", it should count them all.
   Both are one line of code; the choice is what a mismatch should mean.
8. **Should the ATS launcher move in?** See Modules.
