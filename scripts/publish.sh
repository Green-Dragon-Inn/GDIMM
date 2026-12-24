#!/usr/bin/env bash
# Builds what gets handed out: one self-contained program per system, nothing to install.
#   scripts/publish.sh            -> dist/GDIMM-<version>-windows/  and  dist/GDIMM-<version>-linux/
# Each folder has GDIMM (the window) and gdimm-cli (the command line, for mod makers).
#
# The window is published whole, not trimmed: plugins are loaded into it, and a plugin may use any part of .NET,
# not only the parts the manager itself happens to use. The command line loads nothing, so it is trimmed.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
COMMON=(-c Release --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -v q)
for target in windows:win-x64 linux:linux-x64; do
  name="${target%%:*}"; rid="${target##*:}"; out="$ROOT/dist/GDIMM-$VERSION-$name"
  # a manager that is open from this folder goes on reading its old file: it notices and asks to be started again
  if pgrep -f "^$out/GDIMM" > /dev/null 2>&1; then echo "note: a manager started from $out is open. It will ask to be started again."; fi
  rm -rf "$out"
  dotnet publish "$ROOT/src/Gdimm.App" -r "$rid" "${COMMON[@]}" -p:PublishTrimmed=false -p:EnableCompressionInSingleFile=true -o "$out" | grep -E " error " || true
  dotnet publish "$ROOT/src/Gdimm.Cli" -r "$rid" "${COMMON[@]}" -p:PublishTrimmed=true -o "$out" | grep -E " error " || true
  rm -f "$out"/*.pdb "$out"/*.xml
  # Windows has one name for GDIMM.exe and gdimm.exe: two files that differ only in capitals can't both be unpacked there
  clash="$(ls "$out" | tr '[:upper:]' '[:lower:]' | sort | uniq -d)"
  [ -z "$clash" ] || { echo "error: files in $out differ only in capitals: $clash" >&2; exit 1; }
  ls -la "$out"
done
