#!/usr/bin/env bash
# The kit for mod makers, one for each system: gdimm-cli as it is handed out, and with it what is needed to make mods:
# the guides, the examples' manifests, the games' pictures, the agreed ids, the plugin API. The manager's window is not
# in it: that is the players' download, and a mod maker gets it there.
#   scripts/modkit.sh     -> dist/GDIMM-<version>-windows-modkit.zip  and  dist/GDIMM-<version>-linux-modkit.tar.gz
#                            (and the folders of those names they are made from)
#
# The program is taken from dist/GDIMM-<version>-<system>, so run scripts/publish.sh first: the kit is then the same
# build that is handed out, and says the same commit. docs/MODKIT.md becomes the kit's README.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
for SYSTEM in windows linux; do
BIN="$ROOT/dist/GDIMM-$VERSION-$SYSTEM"
NAME="GDIMM-$VERSION-$SYSTEM-modkit"
OUT="$ROOT/dist/$NAME"
CLI="gdimm-cli"; [ "$SYSTEM" = windows ] && CLI="gdimm-cli.exe"
[ -f "$BIN/$CLI" ] || { echo "error: $BIN has no $CLI. Run scripts/publish.sh first." >&2; exit 1; }

rm -rf "$OUT" "$OUT.zip" "$OUT.tar.gz"
mkdir -p "$OUT/docs" "$OUT/plugin-api"
cp "$BIN/$CLI" "$OUT/"
cp "$ROOT/docs/MODKIT.md" "$OUT/README.md"
cp "$ROOT/docs/PACKAGING.md" "$ROOT/docs/PACKAGE_FORMAT.md" "$ROOT/docs/PLUGINS.md" "$ROOT/docs/DESIGN.md" "$OUT/docs/"
cp "$ROOT/games.json" "$OUT/"
cp "$ROOT/LICENSE" "$OUT/LICENSE.txt"
# the examples are their manifests (and what was released of them); the script that fetches their files is ours alone
cp -r "$ROOT/examples" "$OUT/examples" && rm -f "$OUT/examples/build.sh"
cp -r "$ROOT/art" "$OUT/art"
# what a plugin is built against: the library itself, and its source to read. It is the same on every system
dotnet build "$ROOT/src/Gdimm.Plugin.Api" -c Release -v q -o "$OUT/plugin-api/build" | grep -E " error " || true
mv "$OUT/plugin-api/build/Gdimm.Plugin.Api.dll" "$OUT/plugin-api/" && rm -rf "$OUT/plugin-api/build"
cp "$ROOT/src/Gdimm.Plugin.Api/Api.cs" "$OUT/plugin-api/"

# every name the kit's README promises is there
for f in "$CLI" README.md docs/PACKAGING.md docs/PACKAGE_FORMAT.md docs/PLUGINS.md docs/DESIGN.md games.json plugin-api/Gdimm.Plugin.Api.dll plugin-api/Api.cs; do
  [ -s "$OUT/$f" ] || { echo "error: $f is missing from the kit" >&2; exit 1; }
done
ls "$OUT/examples"/*/mod.json > /dev/null

# a zip Windows opens by itself; a tar for Linux, which keeps the permission to run. The folder is the one entry at the top
if [ "$SYSTEM" = windows ]; then
python3 - "$ROOT/dist" "$NAME" <<'PY'
import os, sys, zipfile
dist, name = sys.argv[1:3]
with zipfile.ZipFile(os.path.join(dist, name + ".zip"), "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for folder, _, files in sorted(os.walk(os.path.join(dist, name))):
        for f in sorted(files):
            path = os.path.join(folder, f)
            z.write(path, os.path.relpath(path, dist))
PY
ls -la "$OUT.zip"
else
chmod +x "$OUT/$CLI"
tar -C "$ROOT/dist" --owner=0 --group=0 --numeric-owner -czf "$OUT.tar.gz" "$NAME"
ls -la "$OUT.tar.gz"
fi
done
echo "GDIMM $VERSION: the programs are those of scripts/publish.sh (gdimm-cli version says which commit they are from)"
