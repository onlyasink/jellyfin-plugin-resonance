#!/usr/bin/env bash
# Adds this build to a Jellyfin plugin repository manifest, newest version first.
# Usage: update-manifest.sh path/to/manifest.json   (reads meta.json and env from the release job)
set -euo pipefail

manifest="$1"
[ -s "$manifest" ] || echo '[]' > "$manifest"

url="${SOURCE_URL:-https://github.com/${GITHUB_REPOSITORY}/releases/download/${TAG}/${ZIP}}"
image="https://raw.githubusercontent.com/${GITHUB_REPOSITORY}/${DEFAULT_BRANCH}/Jellyfin.Plugin.Resonance/Web/icon.png"

jq --slurpfile meta meta.json \
   --arg url "$url" \
   --arg image "$image" \
   --arg checksum "$CHECKSUM" \
   --arg timestamp "$TIMESTAMP" \
  '$meta[0] as $m
   | {
       version: $m.version,
       changelog: $m.changelog,
       targetAbi: $m.targetAbi,
       sourceUrl: $url,
       checksum: $checksum,
       timestamp: $timestamp
     } as $entry
   | (if any(.[]; .guid == $m.guid) then . else . + [{guid: $m.guid, versions: []}] end)
   | map(if .guid == $m.guid then
         . + {
           name: $m.name,
           description: $m.description,
           overview: $m.overview,
           owner: $m.owner,
           category: $m.category,
           imageUrl: $image,
           versions: ([$entry] + [.versions[] | select(.version != $m.version)])
         }
       else . end)' "$manifest" > "$manifest.tmp"
mv "$manifest.tmp" "$manifest"
echo "manifest.json now lists: $(jq -r --slurpfile m meta.json '.[] | select(.guid == $m[0].guid) | [.versions[].version] | join(", ")' "$manifest")"
