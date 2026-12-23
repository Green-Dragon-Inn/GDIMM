#!/usr/bin/env bash
# Builds what gets handed out: one self-contained program per system, nothing to install.
#   scripts/publish.sh            -> dist/GDIMM-<version>-windows/  and  dist/GDIMM-<version>-linux/
# Each folder has GDIMM (the window) and gdimm (the command line, for mod makers).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
OPTS=(-c Release --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=true -p:DebugType=none -v q)
for target in windows:win-x64 linux:linux-x64; do
  name="${target%%:*}"; rid="${target##*:}"; out="$ROOT/dist/GDIMM-$VERSION-$name"
  rm -rf "$out"
  dotnet publish "$ROOT/src/Gdimm.App" -r "$rid" "${OPTS[@]}" -o "$out" | grep -E "error|warning IL" || true
  dotnet publish "$ROOT/src/Gdimm.Cli" -r "$rid" "${OPTS[@]}" -o "$out" | grep -E "error|warning IL" || true
  ls -la "$out"
done
