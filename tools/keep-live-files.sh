#!/bin/bash
# keep-live-files.sh <address> <folder>: adds the files that the version at the address loads to a new version in the folder.
# For ten minutes after an update, browsers and GitHub's servers may still give out the old start script. Without its files, the app would never start.
set -u
live="${1%/}/_framework" site="$2/_framework" kept=0 missed=0
for f in $(curl -sfL --max-time 30 "$live/dotnet.js" | grep -oE '[A-Za-z0-9_.-]+\.(wasm|js|dat)' | sort -u); do
  [ -e "$site/$f" ] && continue
  if curl -sfL --max-time 60 -o "$site/$f" "$live/$f"; then kept=$((kept + 1)); else rm -f "$site/$f"; missed=$((missed + 1)); echo "not there: $f"; fi
done
echo "$kept files of the version at $1 stay, $missed were not found"
