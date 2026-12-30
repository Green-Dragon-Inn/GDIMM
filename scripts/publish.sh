#!/usr/bin/env bash
# Builds what gets handed out: one self-contained program per system, nothing to install.
#   scripts/publish.sh            -> dist/GDIMM-<version>-windows/  and  dist/GDIMM-<version>-linux/
#   scripts/publish.sh --tag      the same, and marks the commit as that version in git (tag v<version>)
#
# The version is <Version> in Directory.Build.props: raise it with every change, in the commit that makes it. Every build also
# carries the commit it was made from and shows it ("0.3.0 (1a2b3c4)"), so commit before publishing: a build made from
# changed files says "-dirty", and can't be matched to anything.
# Each folder has GDIMM (the window) and gdimm-cli (the command line, for mod makers).
#
# Both are published whole, not trimmed: plugins are loaded into them (the window for their pages, both for the files
# a plugin makes), and a plugin may use any part of .NET, not only the parts the manager itself happens to use.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
COMMON=(-c Release --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:PublishTrimmed=false -p:EnableCompressionInSingleFile=true -v q)
COMMIT="$(git -C "$ROOT" rev-parse --short=7 HEAD 2>/dev/null || true)"
DIRTY="$(git -C "$ROOT" status --porcelain --untracked-files=no 2>/dev/null || true)"
echo "GDIMM $VERSION (${COMMIT:-no commit}${DIRTY:+-dirty})"
[ -z "$DIRTY" ] || echo "note: there are changes that are not committed. This build will say -dirty; commit first for one that can be matched to its source."
TAGGED="$(git -C "$ROOT" rev-list -n 1 "v$VERSION" 2>/dev/null || true)"
if [ -n "$TAGGED" ] && [ "$TAGGED" != "$(git -C "$ROOT" rev-parse HEAD)" ]; then
  echo "note: version $VERSION was already given out from commit ${TAGGED:0:7}. Raise <Version> in Directory.Build.props, so two different builds don't carry one number."
fi
for target in windows:win-x64 linux:linux-x64; do
  name="${target%%:*}"; rid="${target##*:}"; out="$ROOT/dist/GDIMM-$VERSION-$name"
  # a manager that is open from this folder goes on reading its old file: it notices and asks to be started again
  if pgrep -f "^$out/GDIMM" > /dev/null 2>&1; then echo "note: a manager started from $out is open. It will ask to be started again."; fi
  rm -rf "$out"
  dotnet publish "$ROOT/src/Gdimm.App" -r "$rid" "${COMMON[@]}" -o "$out" | grep -E " error " || true
  dotnet publish "$ROOT/src/Gdimm.Cli" -r "$rid" "${COMMON[@]}" -o "$out" | grep -E " error " || true
  rm -f "$out"/*.pdb "$out"/*.xml
  # Windows has one name for GDIMM.exe and gdimm.exe: two files that differ only in capitals can't both be unpacked there
  clash="$(ls "$out" | tr '[:upper:]' '[:lower:]' | sort | uniq -d)"
  [ -z "$clash" ] || { echo "error: files in $out differ only in capitals: $clash" >&2; exit 1; }
  ls -la "$out"
done
if [ "${1:-}" = "--tag" ]; then
  [ -z "$DIRTY" ] || { echo "error: not tagging a build with uncommitted changes" >&2; exit 1; }
  if [ -n "$TAGGED" ]; then echo "v$VERSION is already a tag (${TAGGED:0:7})."
  else git -C "$ROOT" tag -a "v$VERSION" -m "GDIMM $VERSION" && echo "Tagged this commit as v$VERSION."; fi
fi
