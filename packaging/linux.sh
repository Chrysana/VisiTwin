#!/bin/bash
# Makes an AppImage and a .tar.gz from a published build: packaging/linux.sh <published folder> <version> <output folder>
set -euo pipefail
pub=$(realpath "$1"); version=$2; mkdir -p "$3"; out=$(realpath "$3"); here=$(dirname "$(realpath "$0")"); work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
app="$work/VisiTwin.AppDir"; mkdir -p "$app/usr/lib"
cp -r "$pub" "$app/usr/lib/visitwin"; find "$app" -name '*.pdb' -delete; chmod +x "$app/usr/lib/visitwin/VisiTwin"
cp "$here/visitwin.desktop" "$here/../LICENSE" "$here/../THIRD-PARTY-NOTICES.txt" "$app/"; cp "$here/../art/icon.png" "$app/visitwin.png"; ln -s visitwin.png "$app/.DirIcon"
ln -s usr/lib/visitwin/VisiTwin "$app/AppRun"
# Pinned, and checked before use
get() { curl -fsSL -o "$1" "$2"; echo "$3  $1" | sha256sum -c --quiet; }
get "$work/appimagetool" https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0
get "$work/runtime" https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64 2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d
chmod +x "$work/appimagetool"
ARCH=x86_64 VERSION=$version APPIMAGE_EXTRACT_AND_RUN=1 "$work/appimagetool" --no-appstream --runtime-file "$work/runtime" "$app" "$out/VisiTwin-$version-x86_64.AppImage"
mv "$app/usr/lib/visitwin" "$work/VisiTwin-$version"; cp "$app/LICENSE" "$app/THIRD-PARTY-NOTICES.txt" "$app/visitwin.png" "$work/VisiTwin-$version/"
tar czf "$out/VisiTwin-$version-linux-x64.tar.gz" -C "$work" "VisiTwin-$version"
