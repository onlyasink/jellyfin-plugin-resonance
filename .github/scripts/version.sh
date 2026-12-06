#!/usr/bin/env bash
# Turns a tag or typed version (v1.2, 1.2.3, 1.2.3.4) into Jellyfin's four-part version.
# Writes version and tag to $GITHUB_OUTPUT, and the changelog to changelog.txt.
set -euo pipefail

if [ "$EVENT" = release ]; then
  tag="$RELEASE_TAG"
  printf '%s\n' "$RELEASE_BODY" > changelog.txt
elif [ "$EVENT" = push ]; then
  tag="$REF_NAME"
  # actions/checkout can leave a lightweight copy of the tag, so fetch the real one for its message.
  git fetch --force origin "refs/tags/$tag:refs/tags/$tag" >/dev/null 2>&1 || true
  if [ "$(git cat-file -t "refs/tags/$tag" 2>/dev/null)" = tag ]; then
    git for-each-ref "refs/tags/$tag" --format='%(contents)' > changelog.txt
  else
    : > changelog.txt
  fi
else
  tag="v${INPUT_VERSION#v}"
  printf '%s\n' "$INPUT_CHANGELOG" > changelog.txt
fi

raw="${tag#v}"
if ! [[ "$raw" =~ ^[0-9]+(\.[0-9]+){0,3}$ ]]; then
  echo "::error::The version must look like 1.2.3, not '$raw'"
  exit 1
fi

IFS=. read -r a b c d <<< "$raw"
version="$a.${b:-0}.${c:-0}.${d:-0}"

if ! grep -q '[^[:space:]]' changelog.txt; then
  echo "Release $version" > changelog.txt
fi

echo "version=$version" >> "$GITHUB_OUTPUT"
echo "tag=$tag" >> "$GITHUB_OUTPUT"
echo "Version $version from tag $tag"
