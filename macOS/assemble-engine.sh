#!/bin/bash
# Build a self-contained native Apple Silicon runtime, isolated from the GUI and source checkouts.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
workspace=$(cd "$here/../.." && pwd)
out="${EON_CARDIO_BUILD:-$workspace/build/mac-port}"
mkdir -p "$out"
cd "$out"
out=$PWD
export EON_CARDIO_BUILD="$out"
export DOTNET_ROOT="${EON_DOTNET_ROOT:-$workspace/build/dotnet}"
export DOTNET_CLI_HOME="$workspace/build/dotnet-home" NUGET_PACKAGES="$workspace/build/nuget"
export DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
py="${EON_PYTHON:-$workspace/.venv/bin/python}"
if [[ ! -x "$DOTNET_ROOT/dotnet" || ! -x "$py" ]]; then
    echo "Install the local .NET 10 SDK and Python environment described in macOS/README.md" >&2
    exit 1
fi
if [[ ${EON_REUSE_NATIVE:-0} != 1 || ! -x mixed/eon-multiscale ]]; then
    bash "$here/build-cardio.sh"
    bash "$here/build-suite.sh"
fi
"$py" -B "$here/stage-cardio.py"
"$py" -B "$here/stage-suite.py"
"$py" -B "$here/stage-solver.py"
"$DOTNET_ROOT/dotnet" publish "$here/../engine/Cardio/Cardio.csproj" -c Release -o "$out/runtime" \
    -p:UseSharedCompilation=false -p:DebugType=None
runtime=$("$DOTNET_ROOT/dotnet" --list-runtimes | awk '$1=="Microsoft.NETCore.App" && $2 ~ /^10[.][0-9]+[.][0-9]+$/ {print $2}' | sort -V | tail -1)
test -n "$runtime"
# Install the runtime and license files, never the developer SDK, caches or NuGet packages.
tmp=$(mktemp -d "$out/host-XXXXXXXX")
for file in dotnet LICENSE.txt ThirdPartyNotices.txt "host/fxr/$runtime" "shared/Microsoft.NETCore.App/$runtime"; do
    mkdir -p "$tmp/dotnet/$(dirname "$file")"
    ditto "$DOTNET_ROOT/$file" "$tmp/dotnet/$file"
done
if [[ -d runtime/dotnet ]]; then mv runtime/dotnet "$tmp/old"; fi
mv "$tmp/dotnet" runtime/dotnet
if [[ -f runtime/Cardio.pdb ]]; then mv runtime/Cardio.pdb "$tmp/"; fi
webp="${HOMEBREW_PREFIX:-/opt/homebrew}/opt/webp"
clang -arch arm64 -dynamiclib -Wl,-install_name,@rpath/libEONWebP.dylib \
    "-Wl,-force_load,$webp/lib/libwebp.a" "$webp/lib/libsharpyuv.a" -o libEONWebP.dylib
cp "$webp/COPYING" runtime/libwebp-LICENSE.txt
codesign --force --sign - libEONWebP.dylib
echo '{"action":"catalog"}' | runtime/dotnet/dotnet runtime/Cardio.dll | "$py" -B -c \
    'import json,sys
d=json.load(sys.stdin)["result"]
keys={item["key"] for item in d["examples"]}
required={"default","fork","pulse","RegulatedOutlets","heartRegulated","heartControl","heartSlow","heartEvery","Willis33/complete","JCJ58-DC","Matthys37-12"}
if not required<=keys or len(keys)!=len(d["examples"]) or len(keys)<69 or len(d["experiments"])<23:
    sys.exit(f"Incomplete catalog ({len(keys)} unique examples). Missing: {sorted(required-keys)}")
print(len(keys),"examples,",len(d["experiments"]),"experiments")'
echo "Local runtime assembled with .NET $runtime"
