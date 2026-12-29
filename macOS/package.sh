#!/usr/bin/env bash
# Package a versioned set without replacing a previous verified release.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=$(cd "$1" && pwd)
app="$base/EONStudio.app"
version=$(/usr/bin/plutil -extract CFBundleShortVersionString raw -o - "$app/Contents/Info.plist")
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 1
name="EONStudio-$version-macOS-arm64"
for item in "$base/$name.zip" "$base/$name.zip.sha256"; do
    if [[ -e "$item" ]]; then
        echo "已有归档，请使用新的构建目录。$item" >&2
        exit 1
    fi
done
job=$(mktemp -d "$base/portable-XXXXXXXX")
folder="$job/$name"
mkdir "$folder"
echo "Candidate $job"
for area in EONStudio EONCardio EONMedImage EONMesh EONSim; do
    source_app="$base/$area.app"
    codesign --verify --deep --strict "$source_app"
    ditto --norsrc "$source_app" "$folder/$area.app"
done
cmp "$here/PORTING.md" "$app/Contents/Resources/PORTING.md"
cp "$here/PORTING.md" "$here/USABILITY.md" "$folder/"
archive="$job/$name.zip"
ditto -c -k --norsrc --keepParent "$folder" "$archive"
testdir="$job/独立验证 Mac"
mkdir "$testdir"
ditto -x -k "$archive" "$testdir"
copy="$testdir/$name"
candidate="$copy/EONStudio.app"
echo "Recovered $candidate"
diff -qr "$folder" "$copy"
bash "$here/verify-port.sh" "$candidate" | tee "$job/verification.log"
for area in EONStudio EONCardio EONMedImage EONMesh EONSim; do
    codesign --verify --deep --strict "$copy/$area.app"
    diff -qr "$base/$area.app" "$copy/$area.app"
done
diff -qr "$folder" "$copy"
mv -n "$archive" "$base/$name.zip"
test ! -e "$archive"
cd "$base"
shasum -a 256 "$name.zip" | tee "$name.zip.sha256"
echo "Verified $base/$name.zip"
