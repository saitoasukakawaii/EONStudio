#!/bin/bash
# Build the same solver revisions and source overlays as Studio for Windows.
# Extract committed sources into a private staging directory. Never patch a user's checkout.
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
workspace=$(cd "$here/.." && pwd)
out="${EON_CARDIO_BUILD:-$workspace/build/mac-port}"
mkdir -p "$out"
cd "$out"
out=$PWD
py="${EON_PYTHON:-$workspace/.venv/bin/python}"
if [[ ! -x "$py" ]]; then py=python3; fi
"$py" -B "$here/macOS/prepare-cardio.py" "$workspace" "$here"
configure() {
    cmake -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=OFF -DCMAKE_POLICY_VERSION_MINIMUM=3.5 "$@"
}
compile() {
    cmake --build "$1" --parallel "${EON_JOBS:-6}" --target "${@:2}"
}
brew_prefix="${HOMEBREW_PREFIX:-/opt/homebrew}"
configure -S "$here/packaging/workbench" -B mixed \
    -DCMAKE_CXX_STANDARD=17 -DCMAKE_CXX_STANDARD_REQUIRED=ON \
    -DEON_COUPLING_SOURCE_DIR="$out/coupling" \
    -DEON_CARDIO1D_SOURCE_DIR="$out/upstream-cardio1d" \
    -DEON_CARDIO0D_SOURCE_DIR="$out/upstream-cardio0d" \
    -DEON_FETCH_DEPS=OFF -DEON_WINDOWS_APP=OFF \
    -DCMAKE_CXX_FLAGS="-include cstdint" -DHREATS_NATIVE=OFF -DHREATS_STRICT_FP=ON \
    -DUSE_OpenMP=OFF -DEONCARDIO1D_ALLOW_FETCH_DEPS=OFF
compile mixed eon-multiscale eon-transient eon-cardio0d HREATS-TFBLAB eon-micro eon-outlets
configure -S wave -B wave-build
compile wave-build all
configure -S opt -B opt-build -DCMAKE_CXX_STANDARD=17
compile opt-build eonopt_cli eonopt_windkessel
c++ -std=c++17 -O2 -Iopt/include "$here/packaging/fit.cpp" opt-build/libeonopt.a -o opt-build/eon-rc-fit
configure -S "$here" -B core -DJSON_INCLUDE_DIR="$brew_prefix/include"
compile core eon_studio
mixed/eon-multiscale --coupling-options-version
mixed/eon-multiscale --studio-variable-version
mixed/eon-multiscale --studio-regulation-version
