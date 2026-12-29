#!/usr/bin/env bash
# Publishes the web app and the desktop app that carries it, into artifacts/web and artifacts/desktop.
#   tools/build-desktop.sh [version]      Needs Node on PATH (for the web app's worker bundle).
#   ONLY=web tools/build-desktop.sh       The web app alone.
set -euo pipefail
cd "$(dirname "$0")/.."
version="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)}"
# From empty folders: a publish keeps older fingerprinted files, and they would end up in the installer.
rm -rf artifacts/web
# The .wasm files of the libraries are only made again when a package's file is newer than they are. After a change to an older version
# (another branch) the page would keep the wrong one, and nothing would say so.
rm -rf src/BrainSpawn.Web/obj/Release
dotnet publish src/BrainSpawn.Web -c Release --nologo -v quiet -p:Version="$version" -o artifacts/web
if [ "${ONLY:-}" != web ]; then
rm -rf artifacts/desktop
dotnet publish src/BrainSpawn.Desktop -c Release --nologo -v quiet -p:Version="$version" -r win-x64 --self-contained -p:DebugType=none -o artifacts/desktop
fi
# The website has the film, the desktop app does not: so it comes after that was made. The tests look for it.
mkdir -p artifacts/web/wwwroot/film && cp docs/media/five-computers-one-chat.webm artifacts/web/wwwroot/film/
# What was asked for is what is in it.
for p in SpawnDev.AI.Server SpawnDev.ILGPU.ML; do
  wanted=$(sed -n "s:.*Include=\"$p\" Version=\"\([^\"]*\)\".*:\1:p" src/BrainSpawn.Brain/BrainSpawn.Brain.csproj)
  grep -qaF "$wanted+" artifacts/web/wwwroot/_framework/$p.*.wasm || { echo "The page does not contain $p $wanted" >&2; exit 1; }
done
du -sh artifacts/web/wwwroot
