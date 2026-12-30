#!/usr/bin/env bash
# The kit for mod makers on Windows: the manager and gdimm-cli as they are handed out, and with them what is needed
# to make mods: the guides, the examples' manifests, the games' pictures, the agreed ids, the plugin API.
#   scripts/modkit.sh     -> dist/GDIMM-<version>-windows-modkit.zip  (and the folder of that name it is made from)
#
# The two programs are taken from dist/GDIMM-<version>-windows, so run scripts/publish.sh first: the kit is then the
# same build friends get, and says the same commit. docs/MODKIT.md becomes the kit's README: it says what is where,
# and how to read the guides on a PC that has only this folder.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
BIN="$ROOT/dist/GDIMM-$VERSION-windows"
NAME="GDIMM-$VERSION-windows-modkit"
OUT="$ROOT/dist/$NAME"
[ -f "$BIN/GDIMM.exe" ] && [ -f "$BIN/gdimm-cli.exe" ] || { echo "error: $BIN has no GDIMM.exe and gdimm-cli.exe. Run scripts/publish.sh first." >&2; exit 1; }

rm -rf "$OUT" "$OUT.zip"
mkdir -p "$OUT/docs" "$OUT/plugin-api"
cp "$BIN/GDIMM.exe" "$BIN/gdimm-cli.exe" "$OUT/"
cp "$ROOT/docs/MODKIT.md" "$OUT/README.md"
cp "$ROOT/docs/PACKAGING.md" "$ROOT/docs/PACKAGE_FORMAT.md" "$ROOT/docs/PLUGINS.md" "$ROOT/docs/DESIGN.md" "$OUT/docs/"
cp "$ROOT/games.json" "$OUT/"
# the examples are their manifests (and what was released of them); the script that fetches their files is ours alone
cp -r "$ROOT/examples" "$OUT/examples" && rm -f "$OUT/examples/build.sh"
cp -r "$ROOT/art" "$OUT/art"
# what a plugin is built against: the library itself, and its source to read. It is the same on every system
dotnet build "$ROOT/src/Gdimm.Plugin.Api" -c Release -v q -o "$OUT/plugin-api/build" | grep -E " error " || true
mv "$OUT/plugin-api/build/Gdimm.Plugin.Api.dll" "$OUT/plugin-api/" && rm -rf "$OUT/plugin-api/build"
cp "$ROOT/src/Gdimm.Plugin.Api/Api.cs" "$OUT/plugin-api/"

# every name the kit's README promises is there
for f in GDIMM.exe gdimm-cli.exe README.md docs/PACKAGING.md docs/PACKAGE_FORMAT.md docs/PLUGINS.md docs/DESIGN.md games.json plugin-api/Gdimm.Plugin.Api.dll plugin-api/Api.cs; do
  [ -s "$OUT/$f" ] || { echo "error: $f is missing from the kit" >&2; exit 1; }
done
ls "$OUT/examples"/*/mod.json > /dev/null

# a zip Windows opens by itself, with the folder as its one entry at the top
python3 - "$ROOT/dist" "$NAME" <<'PY'
import os, sys, zipfile
dist, name = sys.argv[1:3]
with zipfile.ZipFile(os.path.join(dist, name + ".zip"), "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for folder, _, files in sorted(os.walk(os.path.join(dist, name))):
        for f in sorted(files):
            path = os.path.join(folder, f)
            z.write(path, os.path.relpath(path, dist))
PY
echo "GDIMM $VERSION: the programs are those in $BIN (gdimm-cli.exe version says which commit they are from)"
( cd "$ROOT/dist" && find "$NAME" -maxdepth 2 | sort | sed 's/^/  /' | head -60 )
ls -la "$OUT.zip"
