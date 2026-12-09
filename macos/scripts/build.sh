#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
export MACOSX_DEPLOYMENT_TARGET=13.0
mkdir -p dist
for arch in arm64 x86_64; do
  swift build -c release --arch "$arch" --scratch-path ".build-$arch"
  binary_dir=$(swift build -c release --arch "$arch" --scratch-path ".build-$arch" --show-bin-path)
  cp "$binary_dir/CPAplusQuota" "dist/CPAplusQuota-$arch"
done
app="dist/CPAplusQuota.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
lipo -create dist/CPAplusQuota-arm64 dist/CPAplusQuota-x86_64 -output "$app/Contents/MacOS/CPAplusQuota"
cp Resources/Info.plist "$app/Contents/Info.plist"
cp README.md "$app/Contents/Resources/Mac-Beta-README.md"
cp ../LICENSE.txt "$app/Contents/Resources/LICENSE.txt"
iconset=$(mktemp -d)/AppIcon.iconset
mkdir -p "$iconset"
for spec in \
  "16 icon_16x16.png" "32 icon_16x16@2x.png" \
  "32 icon_32x32.png" "64 icon_32x32@2x.png" \
  "128 icon_128x128.png" "256 icon_128x128@2x.png" \
  "256 icon_256x256.png" "512 icon_256x256@2x.png" \
  "512 icon_512x512.png" "1024 icon_512x512@2x.png"; do
  set -- $spec
  sips -z "$1" "$1" Resources/AppIcon-1024.png --out "$iconset/$2" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/AppIcon.icns"
rm -rf "$(dirname "$iconset")"
test -s "$app/Contents/Resources/AppIcon.icns"
# Local ad-hoc signature is required for arm64 execution. No Developer ID, no notarization.
codesign --force --sign - --identifier io.github.WanDa249.CPAplusQuota "$app"
codesign --verify --strict --verbose=2 "$app"
lipo -archs "$app/Contents/MacOS/CPAplusQuota"
file "$app/Contents/MacOS/CPAplusQuota"
plutil -lint "$app/Contents/Info.plist"
ditto -c -k --sequesterRsrc --keepParent "$app" dist/CPAplusQuota-0.1.10-beta-macos-universal-UNSIGNED.zip
(cd dist && shasum -a 256 CPAplusQuota-0.1.10-beta-macos-universal-UNSIGNED.zip > SHA256SUMS.txt)
