#!/usr/bin/env bash
# Builds the example packages into work/packages. The manifests are here, the games' pictures in ../art; the mods' own
# files come from the zips in ../Third-Party (they are other people's work and not kept in this repository).
# A fourth number in a version is ours: the same mod as its author's version, packed again.
# overlord2-cheatmenu is only here to be read: that mod is packed by its own project, ../Overlord 2 Cheats.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TP="$ROOT/../Third-Party"
STAGE="$ROOT/work/examples"
OUT="$ROOT/work/packages"
GDIMM=(dotnet "$ROOT/src/Gdimm.Cli/bin/Debug/net10.0/gdimm-cli.dll")
rm -rf "$STAGE"; mkdir -p "$STAGE" "$OUT"

# stage MOD GAME: the manifest, what is known of earlier releases, and the game's pictures
stage() {
  mkdir -p "$STAGE/$1/files" "$STAGE/$1/art"; cp "$ROOT/examples/$1/mod.json" "$STAGE/$1/"
  cp "$ROOT/art/$2/icon.png" "$ROOT/art/$2/banner.jpg" "$STAGE/$1/art/"
  [ ! -f "$ROOT/examples/$1/.gdimm-releases.json" ] || cp "$ROOT/examples/$1/.gdimm-releases.json" "$STAGE/$1/"
}
# unzip one entry (zips made on Windows spell paths with backslashes) to a file
pull() { local zip="$1" entry="$2" to="$3"; mkdir -p "$(dirname "$to")"; unzip -p "$zip" "$entry" > "$to" 2>/dev/null || unzip -p "$zip" "${entry//\//\\\\}" > "$to"; [ -s "$to" ]; }

stage gome-loader guardians-of-middle-earth
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/xinput1_3.dll' "$STAGE/gome-loader/files/xinput1_3.dll"
stage gome-randomai guardians-of-middle-earth
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/mods/RandomAI.dll' "$STAGE/gome-randomai/files/RandomAI.dll"
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/mods/RandomAI.ini' "$STAGE/gome-randomai/files/RandomAI.ini"
stage gome-mousefix guardians-of-middle-earth
pull "$TP/GOME-MouseFix-1.2.zip" 'x86/mods/MouseFix.dll' "$STAGE/gome-mousefix/files/MouseFix.dll"
pull "$TP/GOME-MouseFix-1.2.zip" 'x86/mods/MouseFix.ini' "$STAGE/gome-mousefix/files/MouseFix.ini"
stage gome-goldmenu guardians-of-middle-earth
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/xinput1_3.dll' "$STAGE/gome-goldmenu/files/x86/xinput1_3.dll"
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/mods/GoldMenu.dll' "$STAGE/gome-goldmenu/files/x86/mods/GoldMenu.dll"
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/mods/GoldMenu.ini' "$STAGE/gome-goldmenu/files/x86/mods/GoldMenu.ini"

stage voidcrew-cosmetic-unlocker void-crew
( cd "$STAGE/voidcrew-cosmetic-unlocker/files" && unzip -oq "$TP/VoidCrew-CosmeticUnlocker.zip" 2>/dev/null || true
  # a zip made on Windows unpacks here as files with backslashes in their names: turn them into folders
  for f in *\\*; do [ -e "$f" ] || continue; to="${f//\\//}"; mkdir -p "$(dirname "$to")"; mv "$f" "$to"; done
  rm -f README* )

stage amrts-steamnet army-men-rts
A="$TP/Army Men RTS SteamNet 1.2.1 (Windows).zip"
for f in version.dll steam_api.dll steam_appid.txt amrts_steamnet.ini 'dgVoodoo/D3DImm.dll' 'dgVoodoo/DDraw.dll' 'dgVoodoo/dgVoodoo - credits.txt'; do
  pull "$A" "$f" "$STAGE/amrts-steamnet/files/$f"
done
pull "$A" dinput.dll "$STAGE/amrts-steamnet/windows/dinput.dll"

# no files of its own: one Wine setting
stage bfme2-linux-sync-fix battle-for-middle-earth-2; rmdir "$STAGE/bfme2-linux-sync-fix/files"

for mod in "$STAGE"/*/; do
  "${GDIMM[@]}" pack "$mod" -o "$OUT/" --release
  cp "$mod/.gdimm-releases.json" "$ROOT/examples/$(basename "$mod")/"
done
