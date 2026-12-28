#!/bin/bash
# Builds the Mac installer into installer/output. It only works on a Mac. Say which Macs it is for: arm64 for Apple's own
# chips, or x64 for Intel. Anything after that goes to Velopack's "vpk pack", such as --signAppIdentity once there is a certificate.
#
# The package name and the channels have to stay the same for ever: an installed copy finds its updates by them.
set -euo pipefail
case "${1:-}" in
    # Git from GitHub Desktop's makers, who build it to run from any folder. The checksums are from their package "dugite" on npm.
    arm64) git_sum=50d3cc0c2370304a137f52083912607b458fd05b2e1fed323379a8d264b5582a ;;
    x64) git_sum=4522e2bdcc52c8f205f5fe561d337a24fa0a16d190ac47eb85fcc09a5fdb9da4 ;;
    *) echo 'Say which Macs it is for: build-mac.sh arm64, or build-mac.sh x64.' >&2; exit 1 ;;
esac
chip=$1
shift
git_url="https://github.com/desktop/dugite-native/releases/download/v2.56.1-1/dugite-native-v2.56.1-43cd244-macOS-$chip.tar.gz"

cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' app/CampaignLoom.csproj)
built=installer/build
output=installer/output
next=installer/next
# Files of an earlier build would end up in the installer, and vpk refuses to make the same version twice.
rm -rf "$built" "$output" "$next"
dotnet publish app/CampaignLoom.csproj -c Release -r "osx-$chip" --self-contained -o "$built"
# Without this script every page is blank. .NET has left it out before, without a warning.
test -f "$built/wwwroot/_framework/blazor.web.js" || { echo 'blazor.web.js is missing from the build, so every page would be blank.' >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
curl -fsSL --retry 3 -o "$work/git.tar.gz" "$git_url"
echo "$git_sum  $work/git.tar.gz" | shasum -a 256 -c -
mkdir "$built/git"
tar -xzf "$work/git.tar.gz" -C "$built/git"
# The app passes its own sign-in to Git, so the credential manager isn't needed.
rm -rf "$built/git/libexec/git-core/git-credential-manager" "$built/git/libexec/git-core/"*.dylib
curl -fsSL --retry 3 -o "$built/git/LICENSE.txt" https://raw.githubusercontent.com/git/git/v2.56.1/COPYING

# The app shows these notes before it updates, and warns if the campaigns get a new format: see app/AppUpdates.cs.
format=$(sed -n 's/.*const int Format = \([0-9]*\);.*/\1/p' app/Campaigns/CampaignStore.cs)
[ -n "$format" ] || { echo 'The campaign format was not found in CampaignStore.cs.' >&2; exit 1; }
{ cat "installer/notes/$version.md" 2>/dev/null || true; printf '\n<!-- campaign-format: %s -->\n' "$format"; } > "$work/notes.md"

dotnet tool restore
# Usage: pack VERSION FOLDER, and then anything else for vpk.
pack() {
    local number=$1 folder=$2
    shift 2
    sed "s/VERSION/$number/" installer/Info.plist > "$work/Info.plist"
    dotnet vpk pack --packId CampaignLoom --packVersion "$number" --packDir "$built" --mainExe CampaignLoom \
        --packTitle 'Campaign Loom' --packAuthors 'Cullen Sarles' --icon installer/campaign-loom.icns --plist "$work/Info.plist" \
        --releaseNotes "$work/notes.md" --runtime "osx-$chip" --channel "osx-$chip" --noPortable --outputDir "$folder" "$@"
}
pack "$version" "$output" "$@"
# The same app once more under a higher number, only to try updating to it.
if [ -n "${TRY_UPDATE_TO:-}" ]; then pack "$TRY_UPDATE_TO" "$next" --noInst "$@"; fi
echo "Campaign Loom $version for $chip is in $output"
