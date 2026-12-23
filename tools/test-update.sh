#!/usr/bin/env bash
# Installs an older build for this user, lets it update itself to the packages in artifacts/releases, and uninstalls it. It refuses to run
# where BrainSpawn is already installed.
#   tools/test-update.sh <old version> <new version>
# Before it: build-desktop.sh and pack.sh for the old version into artifacts/update-test, then for the new one into artifacts/releases.
set -euo pipefail
cd "$(dirname "$0")/.."
here="$(pwd -W 2>/dev/null || pwd)"
export BRAINSPAWN_OLD_SETUP="$here/artifacts/update-test/BrainSpawn-win-Setup.exe" BRAINSPAWN_UPDATES="$here/artifacts/releases"
export BRAINSPAWN_OLD_VERSION="$1" BRAINSPAWN_NEW_VERSION="$2"
dotnet test tests/BrainSpawn.Desktop.Tests -c Release --nologo --filter "FullyQualifiedName~UpdateTests" --logger "console;verbosity=normal"
