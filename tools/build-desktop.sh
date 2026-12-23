#!/usr/bin/env bash
# Publishes the web app and the desktop app that carries it, into artifacts/web and artifacts/desktop.
#   tools/build-desktop.sh [version]      Needs Node on PATH (for the web app's worker bundle).
set -euo pipefail
cd "$(dirname "$0")/.."
version="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)}"
# From empty folders: a publish keeps older fingerprinted files, and they would end up in the installer.
rm -rf artifacts/web artifacts/desktop
dotnet publish src/BrainSpawn.Web -c Release --nologo -v quiet -p:Version="$version" -o artifacts/web
dotnet publish src/BrainSpawn.Desktop -c Release --nologo -v quiet -p:Version="$version" -r win-x64 --self-contained -p:DebugType=none -o artifacts/desktop
du -sh artifacts/web/wwwroot artifacts/desktop
