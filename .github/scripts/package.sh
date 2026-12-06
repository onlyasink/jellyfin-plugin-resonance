#!/usr/bin/env bash
# Zips the plugin DLL with a meta.json, the layout Jellyfin installs from a plugin repository.
set -euo pipefail

out=Jellyfin.Plugin.Resonance/bin/Release/net10.0
abi=$(sed -n 's/^targetAbi: *"\(.*\)"/\1/p' build.yaml)
timestamp=$(date -u +%Y-%m-%dT%H:%M:%SZ)
zip="resonance_${VERSION}.zip"

rm -rf package && mkdir package
cp "$out/Jellyfin.Plugin.Resonance.dll" package/

jq -n \
  --arg version "$VERSION" \
  --arg abi "$abi" \
  --arg timestamp "$timestamp" \
  --arg owner "${GITHUB_REPOSITORY_OWNER:-local}" \
  --rawfile changelog changelog.txt \
  '{
    category: "Music",
    changelog: ($changelog | rtrimstr("\n")),
    description: "Discover and stream music from YouTube Music, save it to your library without downloading, radio and personalised mixes, shared playlists, playlist blends, downloads into the music library, and playlist import from Spotify, Apple Music, YouTube Music and text files.",
    guid: "65373438-9a04-41f9-9ee3-7289005afc01",
    name: "Resonance",
    overview: "A Spotify-style music app for Jellyfin",
    owner: $owner,
    targetAbi: $abi,
    timestamp: $timestamp,
    version: $version,
    status: "Active",
    autoUpdate: true,
    assemblies: ["Jellyfin.Plugin.Resonance.dll"]
  }' > package/meta.json

rm -f "$zip"
(cd package && zip -q -X "../$zip" Jellyfin.Plugin.Resonance.dll meta.json)
checksum=$(md5sum "$zip" | cut -d' ' -f1)
cp package/meta.json meta.json

{
  echo "zip=$zip"
  echo "checksum=$checksum"
  echo "timestamp=$timestamp"
} >> "${GITHUB_OUTPUT:-/dev/stdout}"
echo "Packaged $zip (md5 $checksum)"
