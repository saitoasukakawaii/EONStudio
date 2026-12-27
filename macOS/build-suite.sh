#!/bin/bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
workspace=$(cd "$here/../.." && pwd)
out="${EON_CARDIO_BUILD:-$workspace/build/mac-port}"
mkdir -p "$out"
cd "$out"
py="${EON_PYTHON:-$workspace/.venv/bin/python}"
"$py" -B "$here/prepare-suite.py" "$workspace"
if ! [[ -f suite-packages/simpleitk-2.6.0.dist-info/METADATA && -f suite-packages/pydicom-3.0.2.dist-info/METADATA && -d suite-packages/pybind11-3.1.0.dist-info ]]; then
    uv pip install --python "$py" --no-deps --link-mode copy --target suite-packages --cache-dir "$workspace/build/uv-cache" \
        'SimpleITK==2.6.0' 'pydicom==3.0.2' 'pybind11==3.1.0'
fi
cmake -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=ON -S mesh-src/native/sdk -B mesh-sdk
cmake --build mesh-sdk --parallel "${EON_JOBS:-6}"
ctest --test-dir mesh-sdk --output-on-failure
cmake -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=ON -DEONMED_SDK=OFF -DEONMED_PYTHON=ON \
    -DPython_EXECUTABLE="$py" -Dpybind11_DIR="$PWD/suite-packages/pybind11/share/cmake/pybind11" \
    -S image-src/native -B imaging
cmake --build imaging --parallel "${EON_JOBS:-6}"
ctest --test-dir imaging --output-on-failure
