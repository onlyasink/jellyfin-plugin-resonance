#!/usr/bin/env bash
# Builds a release without GitHub Actions: puts the plugin zip in releases/ and adds it to
# manifest.json, pointing at the zip's raw GitHub URL. Commit and push both afterwards.
#
# Usage: ./publish.sh 1.0.1 "What changed"
set -euo pipefail
cd "$(dirname "$0")"

repo="onlyasink/jellyfin-plugin-resonance"
branch="main"

raw="${1:?Usage: ./publish.sh VERSION [CHANGELOG]}"
raw="${raw#v}"
if ! [[ "$raw" =~ ^[0-9]+(\.[0-9]+){0,3}$ ]]; then
  echo "The version must look like 1.2.3, not '$raw'" >&2
  exit 1
fi
IFS=. read -r a b c d <<< "$raw"
version="$a.${b:-0}.${c:-0}.${d:-0}"
printf '%s\n' "${2:-Release $version}" > changelog.txt

dotnet test Jellyfin.Plugin.Resonance.sln -c Release
dotnet build Jellyfin.Plugin.Resonance/Jellyfin.Plugin.Resonance.csproj -c Release \
  -p:Version="$version" -p:AssemblyVersion="$version" -p:FileVersion="$version"

out=$(mktemp)
GITHUB_OUTPUT="$out" GITHUB_REPOSITORY_OWNER="${repo%%/*}" VERSION="$version" .github/scripts/package.sh
zip=$(sed -n 's/^zip=//p' "$out")
mkdir -p releases
mv "$zip" "releases/$zip"

GITHUB_REPOSITORY="$repo" DEFAULT_BRANCH="$branch" TAG="v$raw" ZIP="$zip" \
  CHECKSUM=$(sed -n 's/^checksum=//p' "$out") TIMESTAMP=$(sed -n 's/^timestamp=//p' "$out") \
  SOURCE_URL="https://raw.githubusercontent.com/$repo/$branch/releases/$zip" \
  .github/scripts/update-manifest.sh manifest.json

rm -rf package meta.json changelog.txt "$out"
echo "Done. Commit releases/$zip and manifest.json, then push."
