#!/usr/bin/env bash
# Builds the plugin and packs it:  plugins/ats-convoy/build.sh [--release]   ->  work/packages/ATS Convoy <version>.gdiplugin
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
rm -rf "$HERE/dist"; mkdir -p "$HERE/dist" "$ROOT/work/packages"
dotnet build "$HERE/AtsConvoyPlugin.csproj" -c Release -v q -o "$HERE/obj/out" | grep -E " error |rror CS" || true
cp "$HERE/obj/out/AtsConvoyPlugin.dll" "$HERE/plugin.json" "$HERE/dist/"
[ -f "$HERE/.gdimm-releases.json" ] && cp "$HERE/.gdimm-releases.json" "$HERE/dist/"
dotnet run --project "$ROOT/src/Gdimm.Cli" -v q -- pack "$HERE/dist" -o "$ROOT/work/packages/" "$@"
[ -f "$HERE/dist/.gdimm-releases.json" ] && cp "$HERE/dist/.gdimm-releases.json" "$HERE/"
true
