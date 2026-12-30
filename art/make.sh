#!/usr/bin/env bash
# Makes the pictures in this folder from the games' store art:  art/make.sh EMPTY-DOWNLOAD-FOLDER
# README.md beside this says in words what each one is, and how to find the addresses for a new game.
# Icons are 128×128 at most (never enlarged), banners 924×348 (four times Steam's small capsule, 231×87).
# The addresses below are the record of where each picture comes from. Needs curl and ImageMagick.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; DL="$(cd "${1:?a folder for the downloads}" && pwd)"
STORE=https://shared.akamai.steamstatic.com/store_item_assets/steam/apps
ICONS=https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps
LAUNCHBOX=https://images.launchbox-app.com

get() { [ -s "$DL/$1" ] || curl -fsSL --retry 2 -A "Mozilla/5.0" -o "$DL/$1" "$2"; }
# icon GAME FILE: the largest picture in the file, made smaller when it is more than 128 wide
icon() { local n; n=$(magick identify -format '%w %s\n' "$DL/$2" | sort -rn | head -1 | cut -d' ' -f2); mkdir -p "$HERE/$1"; magick "$DL/$2[$n]" -resize '128x128>' -strip -define png:compression-level=9 "$HERE/$1/icon.png"; }
JPEG=(-strip -interlace none -sampling-factor 4:2:0 -quality 86)
# crop GAME NAME FILE [GRAVITY]
crop() { mkdir -p "$HERE/$1"; magick "$DL/$3" -resize '924x348^' -gravity "${4:-center}" -extent 924x348 "${JPEG[@]}" "$HERE/$1/$2.jpg"; }
# title GAME NAME BACKGROUND LOGO LOGO-SIZE: the logo in the middle of the background
title() { mkdir -p "$HERE/$1"; magick "$DL/$3" -resize '924x348^' -gravity center -extent 924x348 \( "$DL/$4" -trim +repage -resize "$5" \) -composite "${JPEG[@]}" "$HERE/$1/$2.jpg"; }

get am-hero.jpg   $STORE/694500/library_hero_2x.jpg &
get am-logo.png   $STORE/694500/logo_2x.png &
get am.ico        $ICONS/694500/791d763a7ea93a00520e8bde7f33c150111fd23c.ico &
get ats-head.jpg  $STORE/270880/library_header_2x.jpg &
get ats.ico       $ICONS/270880/bb3d5e390828e6acd0424566d77446b592d066b1.ico &
get csc-head.jpg  $STORE/1040200/a305a7831bee10a091625950d6cd3cdb97f72a22/library_header_2x.jpg &
get csc.ico       $ICONS/1040200/463ab23875f273be10c7ff9ee6e603b883d71991.ico &
get gome-cap.jpg  $STORE/111900/capsule_616x353.jpg &
get gome.ico      $ICONS/111900/ac9655e56c2d4e21d7086a43545abda8967574d0.ico &
wait
get ol2-cap.jpg   $STORE/12810/capsule_616x353.jpg &
get ol2-head.jpg  $STORE/12810/header.jpg &
get ol2.ico       $ICONS/12810/7fffed781102cfcecb8e20feb35bebd879d2a284.ico &
get sc2-hero.jpg  $STORE/40100/library_hero_2x.jpg &
get sc2-cap.jpg   $STORE/40100/capsule_616x353.jpg &
get sc2-head.jpg  $STORE/40100/header.jpg &
get sc2.ico       $ICONS/40100/6ea8ac2efc0ecf090612dfb689be11c74f7a8a5a.ico &
get vc-head.jpg   $STORE/1063420/643a0768af817ed3c184e14f065f20356ea02bba/library_header_2x.jpg &
get vc-cap.jpg    $STORE/1063420/capsule_616x353.jpg &
get bf-ring.jpg   $LAUNCHBOX/016d8271-2ef7-4300-af53-931741aac8d8.jpg &
get bf-logo.png   $LAUNCHBOX/r2_b013da60-cc9a-4a67-963e-8575b746331b.png &
wait

title army-men-rts banner am-hero.jpg am-logo.png 620x310;  icon army-men-rts am.ico
crop  american-truck-simulator banner ats-head.jpg;         icon american-truck-simulator ats.ico
crop  crime-scene-cleaner banner csc-head.jpg;              icon crime-scene-cleaner csc.ico
crop  guardians-of-middle-earth banner gome-cap.jpg;        icon guardians-of-middle-earth gome.ico
crop  overlord-2 banner ol2-cap.jpg;                        icon overlord-2 ol2.ico
crop  overlord-2 banner-minions ol2-head.jpg
crop  supreme-commander-2 banner sc2-hero.jpg east;         icon supreme-commander-2 sc2.ico
crop  supreme-commander-2 banner-robot sc2-cap.jpg
crop  supreme-commander-2 banner-title sc2-head.jpg
magick "$DL/sc2-hero.jpg" -crop 780x780+900+30 +repage -resize 128x128 -strip "$HERE/supreme-commander-2/icon-robot.png"
crop  void-crew banner vc-head.jpg
magick "$DL/vc-cap.jpg" -crop 170x170+357+0 +repage -resize 128x128 -strip "$HERE/void-crew/icon.png"      # its own icon is this helmet, but only 32 wide
title battle-for-middle-earth-2 banner bf-ring.jpg bf-logo.png 600x300
# battle-for-middle-earth-2/icon.png is the ring from the game's own program (lotricon.exe, 48×48): it is not online
