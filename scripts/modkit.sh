#!/usr/bin/env bash
# The kit for mod makers, one for each system: gdimm-cli as it is handed out, and with it what is needed to make mods:
# the guides, the examples (mods' manifests, and plugins with their source), the games' pictures, the agreed ids, the
# plugin API. The manager's window is not in it: that is the players' download, and a mod maker gets it there.
#   scripts/modkit.sh     -> dist/GDIMM-<version>-windows-modkit.zip  and  dist/GDIMM-<version>-linux-modkit.tar.gz
#                            (and the folders of those names they are made from)
#
# The program is taken from dist/GDIMM-<version>-<system>, so run scripts/publish.sh first: the kit is then the same
# build that is handed out, and says the same commit. docs/MODKIT.md becomes the kit's README, and the links between it
# and the other guides are turned to where they are in the kit.
#
# The kit has to stand alone. So the plugin examples are built and packed once from the kit's own files, in a folder outside
# the repository, and every link in the guides is followed: an example that doesn't build, or a guide that points at
# something the kit doesn't have, stops this script.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
PLUGINS=(plugin-with-a-page supcom2-support)      # the examples that are plugins
WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT

# what a plugin is built against. It is the same on every system
dotnet build "$ROOT/src/Gdimm.Plugin.Api" -c Release -v q -o "$WORK/api" | grep -E " error " || true
[ -s "$WORK/api/Gdimm.Plugin.Api.dll" ] || { echo "error: the plugin API didn't build" >&2; exit 1; }

for SYSTEM in windows linux; do
BIN="$ROOT/dist/GDIMM-$VERSION-$SYSTEM"
NAME="GDIMM-$VERSION-$SYSTEM-modkit"
OUT="$ROOT/dist/$NAME"
CLI="gdimm-cli"; [ "$SYSTEM" = windows ] && CLI="gdimm-cli.exe"
[ -f "$BIN/$CLI" ] || { echo "error: $BIN has no $CLI. Run scripts/publish.sh first." >&2; exit 1; }

rm -rf "$OUT" "$OUT.zip" "$OUT.tar.gz"
mkdir -p "$OUT/docs" "$OUT/plugin-api"
cp "$BIN/$CLI" "$OUT/"
GUIDES=(PACKAGING.md PACKAGE_FORMAT.md PLUGINS.md DESIGN.md)
# the README lies beside docs/ in the kit, not in it
sed -E 's#\]\((PACKAGING|PACKAGE_FORMAT|PLUGINS|DESIGN)\.md#](docs/\1.md#g; s#\]\(\.\./#](#g' "$ROOT/docs/MODKIT.md" > "$OUT/README.md"
for g in "${GUIDES[@]}"; do sed 's#](MODKIT\.md#](../README.md#g' "$ROOT/docs/$g" > "$OUT/docs/$g"; done
cp "$ROOT/games.json" "$OUT/"
cp "$ROOT/LICENSE" "$OUT/LICENSE.txt"
# a mod's example is its manifest (and what was released of it); the script that fetches their files is ours alone
cp -r "$ROOT/examples" "$OUT/examples" && rm -f "$OUT/examples/build.sh"
# this plugin is one of ours: its source is in plugins/, its example has the project file that fits the kit and a README
cp "$ROOT/plugins/supcom2-support/"{Plugin.cs,Des.cs,plugin.json} "$OUT/examples/supcom2-support/"
for p in "${PLUGINS[@]}"; do rm -rf "$OUT/examples/$p"/{bin,obj,out,dist}; done
cp -r "$ROOT/art" "$OUT/art"
# the library itself, and its source to read
cp "$WORK/api/Gdimm.Plugin.Api.dll" "$ROOT/src/Gdimm.Plugin.Api/Api.cs" "$OUT/plugin-api/"

# every name the kit's README promises is there
for f in "$CLI" README.md docs/PACKAGING.md docs/PACKAGE_FORMAT.md docs/PLUGINS.md docs/DESIGN.md games.json LICENSE.txt plugin-api/Gdimm.Plugin.Api.dll plugin-api/Api.cs art/README.md \
  examples/plugin-with-a-page/{README.md,ExamplePlugin.csproj,Plugin.cs,plugin.json,pretend-game/ExampleGame.bat,pretend-game/ExampleGame.sh} \
  examples/supcom2-support/{README.md,SupCom2Support.csproj,Plugin.cs,Des.cs,plugin.json}; do
  [ -s "$OUT/$f" ] || { echo "error: $f is missing from the kit" >&2; exit 1; }
done
ls "$OUT/examples"/*/mod.json > /dev/null

# every link in the guides leads to something in the kit, and one with a # to a heading that is there
python3 - "$OUT" <<'PY'
import os, re, sys
kit = os.path.realpath(sys.argv[1])
def text(path):      # without code, where brackets mean something else
    with open(path, encoding="utf-8") as f:
        return re.sub(r"^```.*?^```", "", f.read(), flags=re.M | re.S)
def anchors(path):      # as GitHub makes them from the headings
    found = []
    for title in re.findall(r"^#+ +(.+?) *$", text(path), re.M):
        slug = re.sub(r"[^\w\- ]", "", title.lower()).replace(" ", "-")
        found.append(slug if slug not in found else f"{slug}-{found.count(slug)}")
    return found
wrong = []
for folder, _, files in os.walk(kit):
    for name in (f for f in files if f.endswith(".md")):
        here = os.path.join(folder, name)
        for link in re.findall(r"\]\(([^)\s]+)\)", re.sub(r"`[^`\n]*`", "", text(here))):
            if re.match(r"[a-z]+:", link): continue
            path, _, anchor = link.partition("#")
            to = os.path.realpath(os.path.join(folder, path)) if path else here
            if not (to + os.sep).startswith(kit + os.sep) or not os.path.exists(to) or anchor and anchor not in anchors(to):
                wrong.append(f"{os.path.relpath(here, kit)}: {link}")
if wrong: sys.exit("error: links that lead nowhere in the kit:\n  " + "\n  ".join(wrong))
PY

# the plugin examples, as somebody with only the kit builds them. Outside the repository, whose own build settings would
# otherwise help them. Once is enough: what they are built from is the same in both kits
if [ ! -d "$WORK/kit" ]; then
  mkdir -p "$WORK/kit"; cp -r "$OUT/examples" "$OUT/plugin-api" "$OUT/art" "$WORK/kit/"
  for p in "${PLUGINS[@]}"; do
    HERE="$WORK/kit/examples/$p"
    dotnet build "$HERE" -c Release -v q -o "$HERE/out" > "$WORK/build.log" || { cat "$WORK/build.log" >&2; echo "error: the example $p doesn't build from the kit" >&2; exit 1; }
    mkdir "$HERE/dist"; cp "$HERE"/out/*.dll "$HERE/plugin.json" "$HERE/dist/"
    [ "$p" != supcom2-support ] || { mkdir "$HERE/dist/art"; cp "$WORK/kit/art/supreme-commander-2/"{icon.png,banner.jpg} "$HERE/dist/art/"; }
    "$ROOT/dist/GDIMM-$VERSION-linux/gdimm-cli" pack "$HERE/dist" -o "$WORK/" > "$WORK/pack.log" || { cat "$WORK/pack.log" >&2; echo "error: the example $p can't be packed" >&2; exit 1; }
    echo "the example $p builds and packs"
  done
fi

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
