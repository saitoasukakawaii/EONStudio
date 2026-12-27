#!/usr/bin/env bash
# Native Apple Silicon build. Run once with all toolchains present to provision the engines.
set -euo pipefail
cd "$(dirname "$0")"
dest="$1"
workspace=$(cd ../.. && pwd)
port="${EON_CARDIO_BUILD:-$workspace/build/mac-port}"
if [[ "$(uname -m)" != arm64 ]]; then echo "This package requires an arm64 toolchain." >&2;exit 1;fi
if [[ ${EON_USE_STAGED_RUNTIME:-0} != 1 ]]; then bash assemble-engine.sh;fi
for part in dotnet/dotnet engine/python/bin/python3 engine/files.json Cardio.dll SuiteWorker.py modules/files.json solver/bin/eonsim; do
    test -s "$port/runtime/$part" || { echo "Missing staged runtime $part" >&2; exit 1; }
done
mkdir -p "$dest"
dest=$(cd "$dest" && pwd)
bundle="$dest/EONStudio.app"
work=$(mktemp -d "$dest/native-XXXXXXXX")
contents="$work/EONStudio.app/Contents"
resources="$contents/Resources"
mkdir -p "$contents/MacOS" "$resources"
arch=$(uname -m)
swiftc -parse-as-library -swift-version 6 -module-cache-path "$dest/cache" -target "$arch-apple-macos14.0" \
    -O -whole-module-optimization -num-threads "${EON_JOBS:-6}" Sources/*.swift -o "$contents/MacOS/EONStudio"
cp Info.plist "$contents"
mkdir -p "$contents/Frameworks"
cp "$port/libEONWebP.dylib" "$contents/Frameworks/"
ditto "$port/runtime" "$resources/Cardio"
cp PORTING.md "$resources/"
cp ../engine/SuiteWorker.py launch.py "$resources/"
if [[ -f Icon.swift ]]; then
    mkdir "$work/AppIcon.iconset"
    swiftc -module-cache-path "$dest/cache" Icon.swift -o "$work/icon"
    "$work/icon" "$work/AppIcon.iconset"
    iconutil --convert icns "$work/AppIcon.iconset" --output "$resources/AppIcon.icns"
fi
if [[ -n "${2:-}" ]]; then
    test -s "$2/result.eonview"
    ditto "$2" "$resources/Demo"
fi
if [[ -n "${3:-}" ]]; then
    test -s "$3/anatomy.eoncase"
    ditto "$3" "$resources/Case"
fi
if [[ -n "${4:-}" ]]; then
    cp "$4" "$resources/comparisons.json"
fi
if [[ -n "${5:-}" ]]; then
    test -s "$5/result.eonview"
    test -s "$5/dissection.json"
    ditto "$5" "$resources/TwoLumens"
fi
if [[ -n "${6:-}" ]]; then
    test -s "$6"
    cp "$6" "$resources/dissection-study.json"
fi
plutil -lint "$contents/Info.plist"
codesign --force --sign - "$work/EONStudio.app"
codesign --verify --deep --strict "$work/EONStudio.app"
# Each workspace has its own app identity, icon and first scene. Keep one copy
# of the shared engines, libraries and examples inside the main bundle.
apps=(EONStudio)
for item in EONCardio:cardio EONMedImage:image EONMesh:mesh EONSim:sim; do
    name=${item%:*}
    id=${item#*:}
    mini="$work/$name.app/Contents"
    plist="$mini/Info.plist"
    mkdir -p "$mini/MacOS" "$mini/Resources" "$mini/Frameworks" "$work/$name.iconset"
    cp "$contents/MacOS/EONStudio" "$mini/MacOS/$name"
    cp "$contents/Frameworks/libEONWebP.dylib" "$mini/Frameworks/"
    cp "$contents/Info.plist" "$plist"
    plutil -remove CFBundleDocumentTypes "$plist"
    plutil -remove UTExportedTypeDeclarations "$plist"
    plutil -replace CFBundleIdentifier -string "org.eonstudio.mac.$id" "$plist"
    for key in CFBundleExecutable CFBundleName CFBundleDisplayName; do
        plutil -replace "$key" -string "$name" "$plist"
    done
    plutil -insert EONPrimaryWorkspace -string "$id" "$plist"
    plutil -lint "$plist"
    "$work/icon" "$work/$name.iconset" "$id"
    iconutil --convert icns "$work/$name.iconset" --output "$mini/Resources/AppIcon.icns"
    codesign --force --sign - "$work/$name.app"
    codesign --verify --deep --strict "$work/$name.app"
    apps+=("$name")
done
mkdir "$work/previous"
for name in "${apps[@]}"; do
    if [[ -d "$dest/$name.app" ]]; then mv "$dest/$name.app" "$work/previous/";fi
    mv "$work/$name.app" "$dest/"
done
echo "$bundle"
