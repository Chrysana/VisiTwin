#!/bin/bash
# Makes VisiTwin.app from a published build, zipped: packaging/macos.sh <published folder> <version> <arm64|x64> <output folder>
set -euo pipefail
pub=$1; version=$2; arch=$3; mkdir -p "$4"; out=$(cd "$4" && pwd); here=$(cd "$(dirname "$0")" && pwd); work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
app="$work/VisiTwin.app/Contents"; mkdir -p "$app/MacOS" "$app/Resources" "$work/icon.iconset"
cp -R "$pub/" "$app/MacOS/"; find "$app" -name '*.pdb' -delete; chmod +x "$app/MacOS/VisiTwin"; cp "$here/../LICENSE" "$here/../THIRD-PARTY-NOTICES.txt" "$app/Resources/"
sed "s/@VERSION@/$version/g" "$here/Info.plist" > "$app/Info.plist"
for s in 16 32 128 256 512; do sips -z $s $s "$here/../art/icon.png" --out "$work/icon.iconset/icon_${s}x$s.png" >/dev/null; sips -z $((s*2)) $((s*2)) "$here/../art/icon.png" --out "$work/icon.iconset/icon_${s}x$s@2x.png" >/dev/null; done
iconutil -c icns "$work/icon.iconset" -o "$app/Resources/icon.icns"
# Not signed by a registered developer: this only seals the bundle, which Apple Silicon requires
codesign --force --deep --sign - "$work/VisiTwin.app"; codesign --verify --deep --strict "$work/VisiTwin.app"
ditto -c -k --keepParent "$work/VisiTwin.app" "$out/VisiTwin-$version-macos-$arch.zip"
