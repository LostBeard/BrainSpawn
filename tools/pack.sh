#!/usr/bin/env bash
# Makes the Windows installer and update packages from artifacts/desktop (tools/build-desktop.sh with the same version).
# Packages of earlier versions in the output folder give a delta: an update then downloads only what changed.
#   tools/pack.sh <version> [output folder, default artifacts/releases]
set -euo pipefail
cd "$(dirname "$0")/.."
out="${2:-artifacts/releases}"
dotnet tool restore > /dev/null
dotnet vpk pack --packId BrainSpawn --packVersion "$1" --packDir artifacts/desktop --mainExe BrainSpawn.exe --runtime win-x64 --framework webview2 \
  --packTitle BrainSpawn --packAuthors LostBeard --icon src/BrainSpawn.Desktop/app.ico --releaseNotes RELEASE-NOTES.md --outputDir "$out"
ls -l "$out" | awk 'NR>1{print $5, $9}'
