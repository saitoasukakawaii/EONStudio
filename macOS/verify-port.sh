#!/usr/bin/env bash
# Verify a signed Studio on this Mac. All output stays in a new directory.
# Includes offscreen graphics and localhost-only MPI. No GUI or external AI calls.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
cache="$root/build/mac/cache"
mkdir -p "$root/build/mac-port" "$cache"
app=$(cd "$1" && pwd)
out=$(mktemp -d "$root/build/mac-port/acceptance-XXXXXXXX")
echo "Evidence $out"
contents="$app/Contents"
assets="$contents/Resources"
runtime="$assets/Cardio"
python="$runtime/engine/python/bin/python3"
host="$runtime/dotnet/dotnet"
test -x "$python" && test -x "$host" && test -x "$runtime/solver/bin/eonsim"
codesign --verify --deep --strict "$app"
test -s "$assets/Demo/result.eonview"
test -s "$assets/TwoLumens/result.eonview"
test -s "$assets/Case/anatomy.eoncase"
mkdir -p "$out/bin"
cd "$here"
swift=(swiftc -parse-as-library -swift-version 6 -module-cache-path "$cache" -target arm64-apple-macos14.0 -whole-module-optimization -Onone -num-threads 5)
sources=()
for f in Sources/*.swift; do
    if [[ "$f" != Sources/Studio.swift ]]; then sources+=("$f"); fi
done

# Building and running are separate. The process used to run each check does not
# inherit PATH, SDK/library overrides, Python settings, credentials or API keys.
clean=(/usr/bin/env -i HOME="$HOME" USER="$USER" LOGNAME="$USER" TMPDIR="$TMPDIR"
       PATH=/usr/bin:/bin:/usr/sbin:/sbin LANG=en_US.UTF-8
       OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1 VECLIB_MAXIMUM_THREADS=1
       DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_EnableDiagnostics=0 EON_STUDIO_TEST_APP="$app")
py=("${clean[@]}" "$python" -I -B -X utf8)
check() {
    local label="$1"
    shift
    echo "Checking $label"
    if ! "$@" >"$out/$label.log" 2>&1;then
        tail -40 "$out/$label.log" >&2
        exit 1
    fi
    grep '^PASS' "$out/$label.log" | tail -4 || true
}
check bundle "${py[@]}" Tests/check_bundle.py "$app"
check cancellation "${py[@]}" Tests/check_cancel.py "$runtime"
check cardio "${py[@]}" Tests/check_cardio.py "$runtime" --solve-all
check compatibility "${py[@]}" Tests/check_compatibility.py "$runtime" "$out/convergence"
check assistant "${py[@]}" Tests/check_assistant.py "$runtime" "$host" "$out/assistant"
check studies "${py[@]}" Tests/check_studies.py "$runtime" "$host" "$out/studies"
check experiments "${py[@]}" Tests/check_research.py "$runtime" "$host" "$out/experiments"
check segmentation "${py[@]}" Tests/check_suite_native.py "$runtime" "$out/imaging"
check bifurcation "${py[@]}" ../tests/check_cta.py "$out/branch"
check double-lumen "${py[@]}" ../tests/check_dissection.py "$out/dual"
check series "${py[@]}" Tests/check_series.py "$runtime" "$out/branch" "$out/dual" "$out/selection"
check vascular "${py[@]}" Tests/check_vascular.py "$runtime" "$out/branch" "$out/dual"
check fem "${py[@]}" Tests/check_solver.py "$runtime" "$out/flow" 1 2
base=(Sources/{Dataset,Worker,StudioJSON,StudioControls,StudioSearch,CardioStore,CardioService,CardioRecovery}.swift)
check compile-editor "${swift[@]}" "${base[@]}" Sources/ArteryGraph.swift Tests/Editor.swift -o "$out/bin/editor"
check editor "${clean[@]}" "$out/bin/editor" "$out" "$runtime"
check compile-graphics "${swift[@]}" "${base[@]}" Sources/{PlotModel,StudioMath,PlotRenderer,PlotExport}.swift Tests/Figures.swift -o "$out/bin/figures"
check graphics "${clean[@]}" "$out/bin/figures" "$out/graphics" "$contents/Frameworks/libEONWebP.dylib"
check compile-viewer "${swift[@]}" Sources/{Comparison,Dataset,DissectionReview,Renderer,Worker,Viewer,Workspace}.swift Tests/Smoke.swift -o "$out/bin/viewer"
check viewer "${clean[@]}" "$out/bin/viewer" "$out" --metal --rank1 --rank2
check compile-suite "${swift[@]}" "${sources[@]}" -D SUITE_VALIDATION Tests/{Smoke,Suite}.swift -o "$out/bin/suite"
check suite "${clean[@]}" "$out/bin/suite" "$out" "$assets" "$runtime" --metal --solve
check compile-layout "${swift[@]}" "${sources[@]}" Tests/CardioLayout.swift -o "$out/bin/layout"
check layout "${clean[@]}" "$out/bin/layout" "$out" "$runtime"
codesign --verify --deep --strict "$app"
shasum -a 256 "$contents/MacOS/EONStudio" "$runtime/Cardio.dll" "$runtime/SuiteWorker.py" >"$out/verified.sha256"
echo "PASS verified EONStudio $app"
echo "Logs and offscreen captures are in $out"
