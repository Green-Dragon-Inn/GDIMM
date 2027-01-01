#!/usr/bin/env bash
# A pretend Steam library with pretend games, to try the manager without touching a real one.
#   scripts/sandbox.sh          (re)creates work/sandbox and prints the two variables to export
# The games are a few small files; "Proton" games get a prefix with a user.reg like Wine writes it.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SB="$ROOT/work/sandbox"
rm -rf "$SB"; mkdir -p "$SB/steam/steamapps/common" "$SB/home"
APPS="$SB/steam/steamapps"

cat > "$APPS/libraryfolders.vdf" <<VDF
"libraryfolders"
{
	"0"
	{
		"path"		"$SB/steam"
		"apps" { "111900" "1" "694500" "1" "1063420" "1" "12810" "1" }
	}
}
VDF

game() {  # appid, name, installdir, buildid, files...
  local id="$1" name="$2" dir="$3" build="$4"; shift 4
  printf '"AppState"\n{\n\t"appid"\t\t"%s"\n\t"name"\t\t"%s"\n\t"installdir"\t\t"%s"\n\t"buildid"\t\t"%s"\n}\n' "$id" "$name" "$dir" "$build" > "$APPS/appmanifest_$id.acf"
  for f in "$@"; do mkdir -p "$(dirname "$APPS/common/$dir/$f")"; printf 'the game'"'"'s own %s\n' "$f" > "$APPS/common/$dir/$f"; done
  mkdir -p "$APPS/compatdata/$id/pfx/drive_c/users/steamuser/Documents"
  cat > "$APPS/compatdata/$id/pfx/user.reg" <<REG
WINE REGISTRY Version 2
;; All keys relative to \\\\User\\\\S-1-5-21-0-0-0-1000

#arch=win64

[Software\\\\Wine\\\\DllOverrides] 1775583830
#time=1dcc6b6180a0f46
"atl100"="native,builtin"
"vcruntime140"="native,builtin"

[Software\\\\Wine\\\\Fonts] 1775583830
#time=1dcc6b6180a0f46
"Codepages"="1252,437"
REG
}
game 111900  "Guardians of Middle-earth" "Guardians of Middle-earth" 2345 x86/GOME.exe x86/Game.pak
game 694500  "Army Men RTS"              "Army Men RTS"              771  amrts.exe steam_api.dll
game 1063420 "Void Crew"                 "Void Crew"                 27291793 "Void Crew.exe" UnityPlayer.dll
game 12810   "Overlord II"               "Overlord II"               9001 Overlord2.exe

mkdir -p "$SB/mine"
echo "export GDIMM_STEAM_ROOTS='$SB/steam' GDIMM_HOME='$SB/home' GDIMM_PRETEND_FOLDERS='$SB/mine'"
