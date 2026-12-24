#!/usr/bin/env bash
# Builds the example packages into work/packages. The manifests are here; the mods' own files come from the zips in
# ../Third-Party and from ../Overlord 2 Cheats/dist (they are other people's work and not kept in this repository).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TP="$ROOT/../Third-Party"
STAGE="$ROOT/work/examples"
OUT="$ROOT/work/packages"
GDIMM=(dotnet "$ROOT/src/Gdimm.Cli/bin/Debug/net10.0/gdimm-cli.dll")
rm -rf "$STAGE" "$OUT"; mkdir -p "$STAGE" "$OUT"

stage() { mkdir -p "$STAGE/$1/files"; cp "$ROOT/examples/$1/mod.json" "$STAGE/$1/"; }
# unzip one entry (zips made on Windows spell paths with backslashes) to a file
pull() { local zip="$1" entry="$2" to="$3"; mkdir -p "$(dirname "$to")"; unzip -p "$zip" "$entry" > "$to" 2>/dev/null || unzip -p "$zip" "${entry//\//\\\\}" > "$to"; [ -s "$to" ]; }

stage gome-loader
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/xinput1_3.dll' "$STAGE/gome-loader/files/xinput1_3.dll"
stage gome-randomai
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/mods/RandomAI.dll' "$STAGE/gome-randomai/files/RandomAI.dll"
pull "$TP/GOME-RandomAI-1.5.zip" 'x86/mods/RandomAI.ini' "$STAGE/gome-randomai/files/RandomAI.ini"
stage gome-mousefix
pull "$TP/GOME-MouseFix-1.2.zip" 'x86/mods/MouseFix.dll' "$STAGE/gome-mousefix/files/MouseFix.dll"
pull "$TP/GOME-MouseFix-1.2.zip" 'x86/mods/MouseFix.ini' "$STAGE/gome-mousefix/files/MouseFix.ini"
stage gome-goldmenu
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/xinput1_3.dll' "$STAGE/gome-goldmenu/files/x86/xinput1_3.dll"
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/mods/GoldMenu.dll' "$STAGE/gome-goldmenu/files/x86/mods/GoldMenu.dll"
pull "$TP/GOME-GoldMenu-1.0.zip" 'x86/mods/GoldMenu.ini' "$STAGE/gome-goldmenu/files/x86/mods/GoldMenu.ini"

stage voidcrew-cosmetic-unlocker
( cd "$STAGE/voidcrew-cosmetic-unlocker/files" && unzip -oq "$TP/VoidCrew-CosmeticUnlocker.zip" 2>/dev/null || true
  # a zip made on Windows unpacks here as files with backslashes in their names: turn them into folders
  for f in *\\*; do [ -e "$f" ] || continue; to="${f//\\//}"; mkdir -p "$(dirname "$to")"; mv "$f" "$to"; done
  rm -f README* )

stage amrts-steamnet
A="$TP/Army Men RTS SteamNet 1.2.1 (Windows).zip"
for f in version.dll steam_api.dll steam_appid.txt amrts_steamnet.ini 'dgVoodoo/D3DImm.dll' 'dgVoodoo/DDraw.dll' 'dgVoodoo/dgVoodoo - credits.txt'; do
  pull "$A" "$f" "$STAGE/amrts-steamnet/files/$f"
done
pull "$A" dinput.dll "$STAGE/amrts-steamnet/windows/dinput.dll"

stage overlord2-cheatmenu
cp "$ROOT/../Overlord 2 Cheats/dist/cheatmenu.asi" "$STAGE/overlord2-cheatmenu/files/"
mkdir -p "$STAGE/overlord2-cheatmenu/docs"
cp "$ROOT/examples/overlord2-cheatmenu/README.md" "$ROOT/../Overlord 2 Cheats/docs/cheats.md" "$STAGE/overlord2-cheatmenu/docs/"

# no files of its own: one Wine setting
mkdir -p "$STAGE/bfme2-linux-sync-fix"; cp "$ROOT/examples/bfme2-linux-sync-fix/mod.json" "$STAGE/bfme2-linux-sync-fix/"

for mod in "$STAGE"/*/; do "${GDIMM[@]}" pack "$mod" -o "$OUT/" --release | head -2; done
