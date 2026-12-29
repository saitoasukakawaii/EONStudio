#!/usr/bin/env bash
# SwiftPM development entry. Leave the selected Apple toolchain unchanged.
set -euo pipefail
cd "$(dirname "$0")/.."
action=${1:-test}
case "$action" in
    build|test|run) ;;
    *) echo "Usage: bash macOS/swift-package.sh [build|test|run] [SwiftPM flags...]" >&2; exit 2 ;;
esac
if (( $# )); then shift; fi
work=${EON_SWIFT_BUILD:-"$PWD/.build"}
mkdir -p "$work"
work=$(cd "$work" && pwd)
export CLANG_MODULE_CACHE_PATH=${CLANG_MODULE_CACHE_PATH:-"$work/clang-cache"}

# Prefer a matching versioned installation when the default .app is from a
# previous release. Tests may also opt into the runtime explicitly.
version=$(/usr/bin/plutil -extract CFBundleShortVersionString raw -o - macOS/Info.plist)
if [[ "$action" == run && -z ${EON_STUDIO_DEV_APP:-} ]]; then
    current="$PWD/../build/mac/EONStudio.app/Contents/Info.plist"
    versioned="$PWD/../build/mac-${version%.*}/EONStudio.app"
    if [[ -f "$versioned/Contents/Info.plist" && "$(/usr/bin/plutil -extract CFBundleShortVersionString raw -o - "$current" 2>/dev/null || true)" != "$version" ]]; then
        EON_STUDIO_DEV_APP="$versioned"
    fi
fi
if [[ -n ${EON_STUDIO_DEV_APP:-} ]]; then
    EON_STUDIO_DEV_APP=$(cd "$EON_STUDIO_DEV_APP" && pwd -P)
    info="$EON_STUDIO_DEV_APP/Contents/Info.plist"
    if [[ "$(/usr/bin/plutil -extract CFBundleIdentifier raw -o - "$info")" != org.eonstudio.mac ||
          "$(/usr/bin/plutil -extract CFBundleShortVersionString raw -o - "$info")" != "$version" ]]; then
        echo "请指定与客户端版本 $version 一致的 EONStudio.app" >&2
        exit 1
    fi
    /usr/bin/codesign --verify --strict --deep "$EON_STUDIO_DEV_APP"
    export EON_STUDIO_DEV_APP
    echo "Using EON Studio $version resources from $EON_STUDIO_DEV_APP"
fi

# A Command Line Tools update can leave a 5.x private interface alongside
# the Swift 6.x manifest library. Import just the current public declaration.
swiftc=$(xcrun --find swiftc)
pm=$(cd "$(dirname "$swiftc")/../lib/swift/pm" && pwd)
arch=$(uname -m)
api=ManifestAPI/PackageDescription.swiftmodule
stem="$api/$arch-apple-macos"
public="$pm/$stem.swiftinterface"
private="$pm/$stem.private.swiftinterface"
if [[ -z ${SWIFTPM_CUSTOM_LIBS_DIR:-} && -f "$public" && -f "$private" ]] &&
   grep -q '^// swift-compiler-version: .*Swift version 6\.' "$public" &&
   grep -q '^// swift-compiler-version: .*Swift version 5\.' "$private"; then
    overlay="$work/manifest-$arch-$(cksum <"$public" | awk '{print $1}')"
    mkdir -p "$overlay/$api"
    for item in ManifestAPI/libPackageDescription.dylib ManifestAPI/CompilerPluginSupport.swiftmodule \
        PluginAPI "$stem.swiftinterface"; do
        if [[ ! -e "$overlay/$item" ]]; then ln -s "$pm/$item" "$overlay/$item"; fi
    done
    export SWIFTPM_CUSTOM_LIBS_DIR="$overlay"
    echo "Using the selected Swift 6 public PackageDescription interface in $work"
fi
# With Command Line Tools alone SwiftPM can miss the Testing framework
# search path. Xcode manages its own SDK and does not need these flags.
clt=$(cd "$(dirname "$swiftc")/../.." && pwd)
frameworks="$clt/Library/Developer/Frameworks"
if [[ "$action" == test && "$clt" == */CommandLineTools && -d "$frameworks/Testing.framework" ]]; then
    set -- --disable-xctest -Xswiftc "-F$frameworks" \
        -Xlinker -rpath -Xlinker "$frameworks" \
        -Xlinker -rpath -Xlinker "$clt/Library/Developer/usr/lib" "$@"
fi
exec swift "$action" --package-path "$PWD" --scratch-path "$work/swift-package" \
    --cache-path "$work/swift-cache" "$@"
