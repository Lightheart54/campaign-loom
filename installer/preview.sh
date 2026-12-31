#!/bin/bash
# Plans the next preview of main, for .github/workflows/preview.yml: prints its commit, version and notes, or nothing if there is
# nothing new. Give it the commit that was tested, or nothing to make one in any case. Run it in a clone with all tags.
#
# A preview comes before the version it leads to: 0.2.3-preview.4 is older than 0.2.3, and newer than 0.2.2.
set -euo pipefail
cd "$(dirname "$0")/.."
tested=${1:-}
commit=$(git rev-parse HEAD)
if [ -n "$tested" ]; then
    if [ "$tested" != "$commit" ]; then echo 'Something newer was merged since. That gets its own preview.' >&2; exit 0; fi
    # The newest release or preview that this code comes after.
    last=$(git describe --tags --match 'v*' --abbrev=0)
    # Release notes alone don't make one: a preview has notes of its own. The next change of the app takes them along. This script isn't in the app either.
    if git diff --quiet "$last" HEAD -- app defaults installer dotnet-tools.json ':(exclude)installer/notes/*.md' ':(exclude)installer/preview.sh'; then echo "The app hasn't changed since $last." >&2; exit 0; fi
fi
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' app/CampaignLoom.csproj)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "The version in app/CampaignLoom.csproj is $version, not three numbers." >&2; exit 1; }
# Once a version is released, its previews are for the one after it.
if git rev-parse -q --verify "refs/tags/v$version" > /dev/null; then version=${version%.*}.$((${version##*.} + 1)); fi
number=$(git tag --list "v$version-preview.*" | sed 's/.*\.//' | sort -n | tail -1)
release=$(git tag --list 'v*' --merged HEAD | grep -E '^v[0-9.]+$' | sort -V | tail -1)
echo "commit=$commit"
echo "version=$version-preview.$((${number:-0} + 1))"
echo 'notes<<END-OF-NOTES'
echo "What was merged since ${release#v}, newest first:"
echo
git log --first-parent --format='- %s' "$release..HEAD" | sed -E 's|\(#([0-9]+)\)$|([#\1](https://github.com/Lightheart54/campaign-loom/pull/\1))|'
echo 'END-OF-NOTES'
