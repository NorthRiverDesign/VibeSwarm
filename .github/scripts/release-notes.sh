#!/usr/bin/env bash
# Prints the notes for a release: its section of CHANGELOG.md, or the commits since the release
# before it when it has none.
#
#   .github/scripts/release-notes.sh TAG [PREVIOUS_TAG]      (from the repository root)

set -euo pipefail

tag="${1:?usage: release-notes.sh TAG [PREVIOUS_TAG]}"
previous="${2:-}"

# "## 0.1.0" or "## 0.1.0 - 2026-12-26", up to the next "## " heading, without blank lines around it.
notes="$(awk -v version="${tag#v}" '
	{ sub(/\r$/, "") }
	/^## / { if (found) exit; found = ($2 == version); next }
	found' CHANGELOG.md 2>/dev/null | sed '/[^[:space:]]/,$!d' || true)"

if [ -z "$notes" ] && [ -n "$previous" ]; then
	notes="$(git log --no-merges --format='- %s' "$previous..HEAD")"
fi

printf '%s\n' "${notes:-Release $tag.}"
if [ -n "$previous" ]; then
	printf '\n**All changes:** https://github.com/%s/compare/%s...%s\n' "${GITHUB_REPOSITORY:-NorthRiverDesign/VibeSwarm}" "$previous" "$tag"
fi
