#!/usr/bin/env bash
# Makes a release: the files people download, and (with --publish) the release on GitHub that has them.
#   scripts/release.sh             builds and packs into dist/release-<version>/, and shows what would be published
#   scripts/release.sh --publish   the same, then tags the commit v<version>, pushes the tag and makes the GitHub release
#   scripts/release.sh --publish --draft   as a draft: only people who can write to the repository see it
#
# What is in a release:
#   GDIMM-<version>-windows.zip          GDIMM.exe: the manager, for players. One file, nothing to install
#   GDIMM-<version>-linux.tar.gz         GDIMM: the same for Linux (a tar keeps its permission to run)
#   GDIMM-<version>-windows-modkit.zip   for mod makers: gdimm-cli, the guides, the examples, the plugin API
#   GDIMM-<version>-linux-modkit.tar.gz
#   SHA256SUMS.txt                       to check a download with: sha256sum -c SHA256SUMS.txt
#   SHA256SUMS.txt.sig                   that list, signed. The manager installs an update only if this is right
#
# The signature is made with the release key (RSA-3072; PSS, SHA-256), which is not in the repository and not on GitHub:
# ~/.config/gdimm-release/release-key.pem, or the file GDIMM_RELEASE_KEY names. Its public half is built into the manager
# (src/Gdimm.Core/ReleaseKeys.cs). Without the key nothing is published: a release without a signature is one that no
# manager would update to.
# The names are a promise: the manager looks for "GDIMM-<version>-<system>.<zip|tar.gz>" to update itself, and the kits
# are that name with "-modkit" at the end. Every archive has LICENSE.txt in it.
#
# It refuses to publish what can't be matched to its source: uncommitted changes, a commit that isn't on GitHub yet, a
# version that was released before from another commit, failing tests.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
PUBLISH=""; DRAFT=""
for arg in "$@"; do
  case "$arg" in
    --publish) PUBLISH=1;;
    --draft) DRAFT=1;;
    *) echo "error: unknown option $arg" >&2; exit 2;;
  esac
done
KEY="${GDIMM_RELEASE_KEY:-$HOME/.config/gdimm-release/release-key.pem}"
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/Directory.Build.props")"
TAG="v$VERSION"
OUT="$ROOT/dist/release-$VERSION"
cd "$ROOT"

if [ -n "$PUBLISH" ]; then
  [ -z "$(git status --porcelain --untracked-files=no)" ] || { echo "error: there are changes that are not committed" >&2; exit 1; }
  # a file that git doesn't know is built all the same when it lies among the sources, and would be signed with the rest
  STRAY="$(git status --porcelain --untracked-files=all -- src scripts Directory.Build.props Directory.Build.targets games.json | grep '^??' || true)"
  [ -z "$STRAY" ] || { echo "error: files that are not in git lie among the sources, and would be built into the release:" >&2; echo "$STRAY" >&2; exit 1; }
  git fetch -q origin
  [ "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" ] || { echo "error: this commit is not what origin/main has. Push first (or pull)." >&2; exit 1; }
  TAGGED="$(git rev-list -n 1 "$TAG" 2>/dev/null || true)"
  [ -z "$TAGGED" ] || [ "$TAGGED" = "$(git rev-parse HEAD)" ] || { echo "error: $TAG is another commit (${TAGGED:0:7}). Raise <Version> in Directory.Build.props." >&2; exit 1; }
  [ -r "$KEY" ] || { echo "error: the release key isn't there ($KEY). Only who has it can make a release." >&2; exit 1; }
  if gh release view "$TAG" > /dev/null 2>&1; then echo "error: there is a release $TAG on GitHub already" >&2; exit 1; fi
fi

echo "== tests"
dotnet test "$ROOT/tests/Gdimm.Tests" -v q 2>&1 | grep -E "Passed!|Failed!|error" || true
dotnet test "$ROOT/tests/Gdimm.Tests" -v q --no-build > /dev/null 2>&1 || { echo "error: the tests fail" >&2; exit 1; }

echo "== programs"
"$ROOT/scripts/publish.sh" | grep -E "^GDIMM|note|error" || true
"$ROOT/scripts/modkit.sh" | grep -E "error" || true

echo "== files"
rm -rf "$OUT" && mkdir -p "$OUT"
# for players: the one program, at the top of the archive, so that the next version can take its place
python3 - "$ROOT/dist/GDIMM-$VERSION-windows/GDIMM.exe" "$OUT/GDIMM-$VERSION-windows.zip" "$ROOT/LICENSE" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[2], "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    z.write(sys.argv[1], "GDIMM.exe")
    z.write(sys.argv[3], "LICENSE.txt")
PY
chmod +x "$ROOT/dist/GDIMM-$VERSION-linux/GDIMM"
cp "$ROOT/LICENSE" "$ROOT/dist/GDIMM-$VERSION-linux/LICENSE.txt"
tar -C "$ROOT/dist/GDIMM-$VERSION-linux" --owner=0 --group=0 --numeric-owner -czf "$OUT/GDIMM-$VERSION-linux.tar.gz" GDIMM LICENSE.txt
cp "$ROOT/dist/GDIMM-$VERSION-windows-modkit.zip" "$ROOT/dist/GDIMM-$VERSION-linux-modkit.tar.gz" "$OUT/"
( cd "$OUT" && sha256sum GDIMM-* > SHA256SUMS.txt )
if [ -r "$KEY" ]; then
  openssl dgst -sha256 -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:-1 -sign "$KEY" -out "$OUT/SHA256SUMS.txt.sig" "$OUT/SHA256SUMS.txt"
  # the key that signed has to be the one the manager has: checked against the public half as the source has it
  awk '/BEGIN PUBLIC KEY/,/END PUBLIC KEY/ { sub(/^ +/, ""); print }' "$ROOT/src/Gdimm.Core/ReleaseKeys.cs" > "$OUT/.builtin.pem"
  openssl dgst -sha256 -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:-1 -verify "$OUT/.builtin.pem" -signature "$OUT/SHA256SUMS.txt.sig" "$OUT/SHA256SUMS.txt" > /dev/null \
    || { rm -f "$OUT/.builtin.pem"; echo "error: the signature doesn't match the key that is built into the manager (ReleaseKeys.cs). Nobody could update to this." >&2; exit 1; }
  rm -f "$OUT/.builtin.pem"
else
  echo "note: no release key ($KEY), so SHA256SUMS.txt is not signed. This can't be published."
  [ -z "$PUBLISH" ] || exit 1
fi
ls -la "$OUT" | tail -n +2 | awk '{printf "  %10d  %s\n", $5, $9}' | grep -v ' \.\.\?$'

# what changed: the commits since the release before this one, one line each
PREVIOUS="$(git describe --tags --abbrev=0 --match 'v*' "HEAD^" 2>/dev/null || true)"
NOTES="$OUT/notes.md"
{
  echo "**For players:** \`GDIMM-$VERSION-windows.zip\` or \`GDIMM-$VERSION-linux.tar.gz\`. One program, nothing to install: unpack it anywhere and start it."
  echo "On Linux, Settings has a button that puts it into your desktop's menu."
  echo
  echo "**For mod makers:** the \`modkit\` for your system: the command line that builds and checks mods, the guides, examples and the plugin API."
  echo
  echo "\`SHA256SUMS.txt\` is for checking a download, and \`SHA256SUMS.txt.sig\` is our signature on it. This is build \`$(git rev-parse --short=7 HEAD)\`."
  echo
  echo "## What changed${PREVIOUS:+ since ${PREVIOUS#v}}"
  echo
  git log --reverse --format='- %s' ${PREVIOUS:+"$PREVIOUS..HEAD"} | sed 's/^- \([0-9][0-9.]*\): /- **\1** /'
} > "$NOTES"
echo "== notes ($(wc -l < "$NOTES") lines): $NOTES"

if [ -z "$PUBLISH" ]; then
  echo "Not published. scripts/release.sh --publish does that, for $TAG at $(git rev-parse --short=7 HEAD)."
  exit 0
fi
git rev-parse -q --verify "refs/tags/$TAG" > /dev/null || git tag -a "$TAG" -m "GDIMM $VERSION"
git push -q origin "$TAG"
gh release create "$TAG" --verify-tag --title "GDIMM $VERSION" --notes-file "$NOTES" ${DRAFT:+--draft} \
  "$OUT/GDIMM-$VERSION-windows.zip" "$OUT/GDIMM-$VERSION-linux.tar.gz" "$OUT/GDIMM-$VERSION-windows-modkit.zip" "$OUT/GDIMM-$VERSION-linux-modkit.tar.gz" "$OUT/SHA256SUMS.txt" "$OUT/SHA256SUMS.txt.sig"
gh release view "$TAG" --json url,isDraft,assets --jq '"\(.url)\(if .isDraft then "  (a draft)" else "" end)\n" + (.assets | map("  \(.size)  \(.name)") | join("\n"))'
