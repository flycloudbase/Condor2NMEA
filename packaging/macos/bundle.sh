#!/bin/bash
# Builds Xplane2nmea.app for one processor type and packs it. Runs on macOS.
# usage: packaging/macos/bundle.sh arm64|x64 <output directory> [further arguments for dotnet publish]
set -euo pipefail
arch=$1; out=$2; shift 2
root=$(cd "$(dirname "$0")/../.." && pwd)
app="$out/$arch/Xplane2nmea.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
# one program file plus the native libraries: codesign accepts nothing but programs in Contents/MacOS
dotnet publish "$root/src/Xplane2Nmea.App" -c Release -r "osx-$arch" --self-contained true \
    -p:PublishSingleFile=true -p:DebugType=none "$@" -o "$app/Contents/MacOS"
find "$app/Contents/MacOS" -name '*.pdb' -delete

version=$(dotnet msbuild "$root/src/Xplane2Nmea.App" -getProperty:Version "$@")
sed "s/@VERSION@/$version/g" "$root/packaging/macos/Info.plist" > "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"
cp "$root/assets/xplane2nmea/Xplane2nmea.icns" "$app/Contents/Resources/"

# "-" = signed without an Apple certificate: runs, but macOS asks for confirmation on the first start (see README)
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"
ditto -c -k --keepParent "$app" "$out/Xplane2nmea-mac-$arch.zip"
