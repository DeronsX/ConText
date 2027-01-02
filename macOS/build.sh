#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
step=${1:-all}
if [[ "$step" == all ]]; then
    out=$(mktemp -d)
    trap 'rm -rf "$out"' EXIT
else
    out="$RUNNER_TEMP/context-build"
fi
root="$out/stage"
app="$root/ConText.app"
resources="$app/Contents/Resources"
bin="$app/Contents/MacOS/ConText"
disk="$PWD/out/ConText-1.0.0-macOS.dmg"
check_app() {
    python3 - "$1" <<'CHECK'
import subprocess,sys
import os
subprocess.run([sys.argv[1], "--self-test"], check=True, timeout=50,
               env={**os.environ, "NSUnbufferedIO": "YES"})
CHECK
}
if [[ "$step" == app || "$step" == all ]]; then
mkdir -p "$resources" "$(dirname "$bin")" "$out/ConText.iconset" out
cp macOS/Info.plist "$app/Contents/"
plutil -lint "$app/Contents/Info.plist"
for cpu in arm64 x86_64; do
    echo "Building $cpu"
    xcrun swiftc -swift-version 5 -O -whole-module-optimization -target "$cpu-apple-macos13.0" macOS/*.swift -o "$out/$cpu"
done
lipo -create "$out/arm64" "$out/x86_64" -output "$bin"
lipo "$bin" -verify_arch arm64 x86_64
lipo -archs "$bin"
uname -m
for dim in 16 32 128 256 512; do
    for scale in 1 2; do
        suffix=""
        if [[ "$scale" == 2 ]]; then suffix=@2x; fi
        sips -z $((dim*scale)) $((dim*scale)) App/Assets/Brand.png --out "$out/ConText.iconset/icon_${dim}x${dim}${suffix}.png" >/dev/null
    done
done
iconutil -c icns -o "$resources/ConText.icns" "$out/ConText.iconset"
cp -R Licenses "$resources/"
fi
if [[ "$step" == exchange || "$step" == all ]]; then
for cpu in arm64 x64; do
    dir="$resources/Exchange-$cpu"
    dotnet publish macOS/Exchange/Converter.csproj -r "osx-$cpu" -c Release --self-contained true -o "$dir" \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None
    codesign --verify "$dir/ConTextExchange" || codesign --force -s - "$dir/ConTextExchange"
done
codesign --force --sign - "$app"
codesign --verify --strict --deep "$app"
fi
if [[ "$step" == test || "$step" == all ]]; then
check_app "$bin"
fi
if [[ "$step" == image || "$step" == all ]]; then
ln -s /Applications "$root/Applications"
hdiutil create -quiet -volname "ConText 1.0" -srcfolder "$root" -format UDZO -ov "$disk"
hdiutil verify "$disk"
mount="$out/mounted"
hdiutil attach -readonly -noautoopen -nobrowse -mountpoint "$mount" "$disk"
trap 'hdiutil detach "$mount" || true; rm -rf "$out"' EXIT
test "$(readlink "$mount/Applications")" = /Applications
ditto "$mount/ConText.app" "$out/ConText.app"
codesign --verify --strict --deep "$out/ConText.app"
check_app "$out/ConText.app/Contents/MacOS/ConText"
cd out
shasum -a 256 ConText-1.0.0-macOS.dmg > SHA256SUMS-macOS.txt
cat SHA256SUMS-macOS.txt
fi
