#!/bin/bash
# Writes the notes of a release: what is new in it, and then what is the same for every release.
# Usage: write.sh 0.2.1 with-apple-chip, or without-apple-chip while the release doesn't have that installer yet.
set -euo pipefail
version=$1
case "$2" in
    with-apple-chip) other=without-apple-chip ;;
    without-apple-chip) other=with-apple-chip ;;
    *) echo 'Say with-apple-chip or without-apple-chip.' >&2; exit 1 ;;
esac
cd "$(dirname "$0")"
cat "$version.md"
echo
sed "/^<!-- $other -->/d; s/^<!-- $2 -->//; s/VERSION/$version/g" every-release.md
