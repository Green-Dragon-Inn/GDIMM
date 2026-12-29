# Supreme Commander 2 support

Two things for Supreme Commander 2 that the manager itself doesn't carry, because they are this game's own:

- **`SupCom 2 support` (the plugin).** The game checks `lua.scd`, `bp.scd` and `uncompiled_lua.scd` against the `.enc`
  file next to each when it starts, and says "mod detected" when one doesn't fit. Mods change `lua.scd` with an
  `archive` step; the plugin makes the stamp that fits the result (`"with": "supcom2.support/enc"` in a `derive` step).
  Its page, "Game check", says whether the old SupCom 2 Mod Manager still has mods in the game and whether the
  archives fit their stamps.
- **`convert-sc2mod.py`.** Turns mods made for the SupCom 2 Mod Manager (`.sc2mod`) into mod folders for GDIMM.

## Building

```
plugins/supcom2-support/build.sh --release          # work/packages/SupCom 2 support <version>.gdiplugin
```

## Converting the mods

```
python3 plugins/supcom2-support/convert-sc2mod.py --originals ORIGINALS --art art/supreme-commander-2 --revision 1 \
  work/supcom2 path/to/*.sc2mod
for d in work/supcom2/*/; do gdimm-cli pack "$d" -o work/packages/ --release; done
```

`ORIGINALS` is a folder with the game's own `lua.scd`, `ui.scd` and `SupremeCommander2.exe`, under any names: the old
manager's `SC2ModManager_backup` folder in the game will do. They are only read, to turn the MD5 an old package names
into the SHA-256 the manager checks. The conversion is the same every time, so a mod converted twice is the same build.

`--art` packs the game's icon and banner along; two of the mods bring other ones, so there is a choice in the Library.
`--revision 1` is for a mod that was already handed out and is packed again: 1.2.1 becomes 1.2.1.1.

A converted mod is `supcom2.<old id>`, keeps its version number, and needs manager 0.3 and the plugin. What changes:

| Old format | Becomes |
|---|---|
| `scd.<archive>.replace` | an `archive` step; each entry is its own file, still compressed as it was |
| `stock_md5` of `lua.scd` and the exe | `expect` |
| `base_crc`, `overrides` | `only_if_crc`, `overrides` |
| the `.enc` stamp | a `derive` step, done by the plugin |
| `archives` | `copy` with `"mode": "new"` |
| `exe.patches` | one `patch` step (groups are gone: a step is all or nothing anyway) |
| `settings` | the same settings, written into `zz_sc2mm_settings_<id>.scd` where the mods already look. Always, not only when a value differs from its default; the mod reads the same values either way |

New mods should be written as `mod.json` directly ([docs/PACKAGING.md](../../docs/PACKAGING.md)); the converter is
for what already exists.

## Moving a game over from the old manager

One manager per game. Each would take the other's files for the game's own.

1. In the **SupCom 2 Mod Manager**: switch every mod off and apply. The game is the original again.
2. In GDIMM: add `SupCom 2 support ….gdiplugin` and the `.gdimod` files, switch on what you play with, Apply.
   They can all be dropped on the window at once, or as one zip that holds them: the manager takes every mod and
   plugin out of a zip, and asks about the plugin as it does when one is added by itself.
3. Everyone in a game moves together: the two managers' fingerprints can't be compared with each other.

Until step 1 is done GDIMM refuses, and "Game check" says which mods the old manager still has in the game.

## How it was checked

A live game held ten mods put there by the old manager. The same ten, converted, were applied by GDIMM to a copy of the
game's original files:

- `SupremeCommander2.exe` and the six added archives: identical to the live game.
- `lua.scd` (1285 entries, 14 replaced) and `ui.scd` (119, 1 replaced): every entry's header and data identical. The
  directory at the end differs in one informational number per untouched entry ("made by": this keeps the game's 45,
  the old manager wrote 20), and the old manager's own note at the very end is not written.
- `lua.scd.enc`: accepted by the old manager's check, and the same text the old manager writes for that archive.
- All off: the originals, byte for byte.

- The stamp's cipher is the plugin's own code (`Des.cs`), not the system's: the first version asked the system for
  3DES and failed in the Windows build under Wine, which has none. It is tested against 24 stamps the old manager made.
- The Windows build, under Wine: three of the mods and the plugin, in and out.

Not checked: starting the game with files GDIMM built, and real Windows.
