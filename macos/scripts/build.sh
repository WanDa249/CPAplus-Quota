#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
brand="${1:-switchbox}"
case "$brand" in
  cpa) flag=CPA_BRAND; icon=../assets/cpa-icon.png ;;
  switchbox) flag=SWITCHBOX_BRAND; icon=Resources/AppIcon-1024.png ;;
  *) echo 'Expected cpa or switchbox' >&2; exit 2 ;;
esac
read -r name version < <(python3 -c 'import json,sys; p=json.load(open("../versions.json"))[sys.argv[1]]; print(p["name"],p["macos"])' "$brand")
export MACOSX_DEPLOYMENT_TARGET=13.0
out="dist/$brand"
mkdir -p "$out"
for arch in arm64 x86_64; do
  args=(-c release --arch "$arch" --scratch-path ".build-$brand-$arch" -Xswiftc -D -Xswiftc "$flag")
  swift build "${args[@]}"
  binary_dir=$(swift build "${args[@]}" --show-bin-path)
  cp "$binary_dir/CPAplusQuota" "$out/$name-$arch"
done
app="$out/$name.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
lipo -create "$out/$name-arm64" "$out/$name-x86_64" -output "$app/Contents/MacOS/$name"
python3 - "$brand" "$name" "$version" "$app/Contents/Info.plist" <<'PY'
import plistlib, sys
brand, name, version, output = sys.argv[1:]
with open("Resources/Info.plist", "rb") as source:
    value = plistlib.load(source)
bundle = "io.github.WanDa249." + name
major, minor, patch = (int(p) for p in version.split("-")[0].split(".")[:3])
value.update(CFBundleIdentifier=bundle, CFBundleName=name, CFBundleExecutable=name,
             CFBundleDisplayName=("CPAplus" if brand == "cpa" else "Switchbox") + " 额度助手",
             CFBundleShortVersionString=version.split("-")[0],
             CFBundleVersion=str(major * 10000 + minor * 100 + patch))
if brand == "cpa":
    value.pop("CFBundleURLTypes", None)
else:
    value["CFBundleURLTypes"][0]["CFBundleURLName"] = bundle + ".handoff"
with open(output, "wb") as destination:
    plistlib.dump(value, destination)
PY
cp README.md "$app/Contents/Resources/Mac-Beta-README.md"
cp ../LICENSE.txt "$app/Contents/Resources/LICENSE.txt"
temp=$(mktemp -d "$PWD/$out/icon.XXXXXXXX")
trap 'rm -rf "$temp"' EXIT
iconset="$temp/AppIcon.iconset"
mkdir -p "$iconset"
for spec in \
  "16 icon_16x16.png" "32 icon_16x16@2x.png" \
  "32 icon_32x32.png" "64 icon_32x32@2x.png" \
  "128 icon_128x128.png" "256 icon_128x128@2x.png" \
  "256 icon_256x256.png" "512 icon_256x256@2x.png" \
  "512 icon_512x512.png" "1024 icon_512x512@2x.png"; do
  set -- $spec
  sips -z "$1" "$1" "$icon" --out "$iconset/$2" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/AppIcon.icns"
test -s "$app/Contents/Resources/AppIcon.icns"
codesign --force --sign - --identifier "io.github.WanDa249.$name" "$app"
codesign --verify --strict --verbose=2 "$app"
lipo -archs "$app/Contents/MacOS/$name"
file "$app/Contents/MacOS/$name"
plutil -lint "$app/Contents/Info.plist"
archive="$name-$version-macos-universal-UNSIGNED.zip"
ditto -c -k --sequesterRsrc --keepParent "$app" "$out/$archive"
(cd "$out" && shasum -a 256 "$archive" > SHA256SUMS.txt)
commit=$(git rev-parse HEAD)
dirty=$(git status --porcelain --untracked-files=no)
read -r hash _ < "$out/SHA256SUMS.txt"
python3 - "$brand" "$version" "$commit" "$dirty" "$hash" > "$out/build-manifest.json" <<'PY'
import json, sys
brand, version, commit, dirty, sha256 = sys.argv[1:]
print(json.dumps(dict(brand=brand, platform="macos", architecture="arm64,x86_64", version=version,
                      commit=commit, dirty=bool(dirty), sha256=sha256), indent=2))
PY
