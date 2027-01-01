#!/usr/bin/env bash
# Builds the plugin and packs it:  plugins/ats-convoy/build.sh [--release]   ->  work/packages/ATS-Convoy-<version>.gdiplugin
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
rm -rf "$HERE/dist"; mkdir -p "$HERE/dist" "$ROOT/work/packages"
dotnet build "$HERE/AtsConvoyPlugin.csproj" -c Release -v q -o "$HERE/obj/out" | grep -E " error |rror CS" || true
cp "$HERE/obj/out/AtsConvoyPlugin.dll" "$HERE/plugin.json" "$HERE/dist/"
mkdir "$HERE/dist/art"; cp "$ROOT/art/american-truck-simulator/icon.png" "$ROOT/art/american-truck-simulator/banner.jpg" "$HERE/dist/art/"
# the record of the releases lies here, beside dist, where pack finds it. One under the name from before 0.9.0 is taken over
if [ -f "$HERE/.gdimm-releases.json" ] && [ ! -f "$HERE/.gdimm-releases.ats.convoy.json" ]; then mv "$HERE/.gdimm-releases.json" "$HERE/.gdimm-releases.ats.convoy.json"; fi
dotnet run --project "$ROOT/src/Gdimm.Cli" -v q -- pack "$HERE/dist" -o "$ROOT/work/packages/" "$@"
