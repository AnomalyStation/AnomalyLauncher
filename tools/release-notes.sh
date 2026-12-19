#!/bin/sh
# Prints a version's CHANGELOG.md section without its heading (used for release notes).
# Fails if the section is missing or empty.
#
#   tools/release-notes.sh 0.3.0
set -eu
version=${1:?usage: tools/release-notes.sh X.Y.Z}
notes=$(awk -v heading="## [$version]" 'index($0, heading) == 1 { on = 1; next } on && /^## \[/ { exit } on' "$(dirname "$0")/../CHANGELOG.md")
[ -n "$(printf '%s' "$notes" | tr -d '[:space:]')" ] || { echo "release-notes: CHANGELOG.md has no section [$version] (rename [Unreleased] to it)" >&2; exit 1; }
printf '%s\n' "$notes"
