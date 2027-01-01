#!/usr/bin/env bash
# Builds the plugin and packs it:  plugins/supcom2-support/build.sh [--release]   ->  work/packages/SupCom-2-support-<version>.gdiplugin
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
rm -rf "$HERE/dist"; mkdir -p "$HERE/dist" "$ROOT/work/packages"
dotnet build "$HERE/SupCom2Support.csproj" -c Release -v q -o "$HERE/obj/out" | grep -E " error |rror CS" || true
cp "$HERE/obj/out/SupCom2Support.dll" "$HERE/plugin.json" "$HERE/dist/"
mkdir "$HERE/dist/art"; cp "$ROOT/art/supreme-commander-2/icon.png" "$ROOT/art/supreme-commander-2/banner.jpg" "$HERE/dist/art/"
# the record of the releases lies here, beside dist, where pack finds it. One under the name from before 0.9.0 is taken over
if [ -f "$HERE/.gdimm-releases.json" ] && [ ! -f "$HERE/.gdimm-releases.supcom2.support.json" ]; then mv "$HERE/.gdimm-releases.json" "$HERE/.gdimm-releases.supcom2.support.json"; fi
dotnet run --project "$ROOT/src/Gdimm.Cli" -v q -- pack "$HERE/dist" -o "$ROOT/work/packages/" "$@"
