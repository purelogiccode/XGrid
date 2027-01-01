#!/usr/bin/env bash
# Build the XGrid fallback core (xbased 1.4.10) from the tracked tree in
# core/xbased on Linux and macOS.
#
# The tree at core/xbased is a pinned import of xbased 1.4.10
# (GPL-3.0-or-later) with xbased's dashboard and front-end UI removed. The
# XGrid host around it is core/xgrid2. The output is core/dist/xgrid2/XGridCore2,
# a separate program from XGridCore.
#
# Usage: bash scripts/build-native-xbased.sh [-j N] [--clean] [--no-lto]
#        [--no-librashader] [--host-tests] [--deps DIR] [--build-dir DIR]
#        [--output-dir DIR]
#
# --host-tests also builds and runs XGridCore2HostTests, udptest, zartest,
# xcheattest and texpacktest. --no-librashader skips the optional Cargo build
# of the shader-preset runtime. The third-party sources are cloned at their
# pinned commits into wt-data/xbased-deps unless --deps names another folder.
set -euo pipefail

jobs=$(nproc 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || echo 8)
clean=0
lto=1
host_tests=0
skip_librashader=0

usage() {
    awk 'NR == 1 { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"
}

deps=""
build_dir=""
output_dir=""
while [ $# -gt 0 ]; do
    case "$1" in
        -j)
            [ $# -ge 2 ] || { echo "-j needs a job count" >&2; exit 2; }
            jobs=$2
            shift 2
            ;;
        -j*)
            jobs=${1#-j}
            shift
            ;;
        --clean)
            clean=1
            shift
            ;;
        --no-lto)
            lto=0
            shift
            ;;
        --host-tests)
            host_tests=1
            shift
            ;;
        --no-librashader)
            skip_librashader=1
            shift
            ;;
        --deps)
            [ $# -ge 2 ] || { echo "--deps needs a directory" >&2; exit 2; }
            deps=$2
            shift 2
            ;;
        --build-dir)
            [ $# -ge 2 ] || { echo "--build-dir needs a directory" >&2; exit 2; }
            build_dir=$2
            shift 2
            ;;
        --output-dir)
            [ $# -ge 2 ] || { echo "--output-dir needs a directory" >&2; exit 2; }
            output_dir=$2
            shift 2
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "unknown option: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

case "$jobs" in
    ''|*[!0-9]*) echo "invalid job count: $jobs" >&2; exit 2 ;;
esac

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
host_source=$root/core/xgrid2
xbased_source=$root/core/xbased
if [ ! -f "$xbased_source/native/CMakeLists.txt" ]; then
    echo "missing $xbased_source; the xbased source import is part of this repository" >&2
    exit 1
fi
if [ -z "$deps" ]; then deps=$root/wt-data/xbased-deps; fi
if [ -z "$build_dir" ]; then build_dir=$root/wt-data/xgrid-xbased-build; fi
if [ -z "$output_dir" ]; then output_dir=$root/core/dist/xgrid2; fi

for tool in cmake ninja git; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done
cc=${CC:-clang}
cxx=${CXX:-clang++}
if ! command -v "$cc" >/dev/null 2>&1; then
    echo "missing C compiler: $cc (install clang or set CC)" >&2
    exit 1
fi
if ! command -v "$cxx" >/dev/null 2>&1; then
    echo "missing C++ compiler: $cxx (install clang++ or set CXX)" >&2
    exit 1
fi

mkdir -p "$deps"
deps=$(cd "$deps" && pwd)
echo "Fetching xbased third-party sources into $deps ..."
if [ "$skip_librashader" -eq 1 ]; then
    XBASED_SKIP_LIBRASHADER=1 bash "$xbased_source/tools/fetch_deps.sh" "$deps"
else
    bash "$xbased_source/tools/fetch_deps.sh" "$deps"
fi

if [ "$clean" -eq 1 ]; then rm -rf "$build_dir"; fi
if [ -f "$build_dir/CMakeCache.txt" ]; then
    cached_source=$(sed -n 's/^CMAKE_HOME_DIRECTORY:INTERNAL=//p' "$build_dir/CMakeCache.txt" | head -1)
    expected_source=$(cd "$host_source" && pwd)
    if [ -n "$cached_source" ] && [ "$cached_source" != "$expected_source" ]; then
        rm -rf "$build_dir"
    fi
fi
mkdir -p "$build_dir"

cmake_args=(
    -S "$host_source"
    -B "$build_dir"
    -G Ninja
    -DCMAKE_BUILD_TYPE=Release
    "-DCMAKE_C_COMPILER=$cc"
    "-DCMAKE_CXX_COMPILER=$cxx"
    "-DNC_DEPS=$deps"
)
if [ "$lto" -eq 0 ]; then cmake_args+=(-DXBASED_LTO=OFF); fi
echo "Configuring XGridCore2..."
cmake "${cmake_args[@]}"

targets=(XGridCore2)
if [ "$host_tests" -eq 1 ]; then
    targets+=(XGridCore2HostTests udptest xbdmtest zartest xcheattest texpacktest)
fi
echo "Building XGridCore2..."
cmake --build "$build_dir" --target "${targets[@]}" -j "$jobs"

exe=$build_dir/XGridCore2
if [ ! -x "$exe" ]; then
    echo "the build did not produce $exe" >&2
    exit 1
fi

if [ "$host_tests" -eq 1 ]; then
    run_test() {
        local name=$1 path=$2
        if [ ! -x "$path" ]; then
            echo "the build did not produce $name at $path" >&2
            exit 1
        fi
        echo "Running $name..."
        "$path"
    }
    run_test XGridCore2HostTests "$build_dir/XGridCore2HostTests"
    run_test udptest "$build_dir/xbased/udptest"
    run_test xbdmtest "$build_dir/xbased/xbdmtest"
    run_test zartest "$build_dir/xbased/zartest"
    run_test xcheattest "$build_dir/xbased/xcheattest"
    run_test texpacktest "$build_dir/xbased/texpacktest"
fi

mkdir -p "$output_dir"
cp "$exe" "$output_dir/XGridCore2"
cp "$xbased_source/COPYING" "$output_dir/COPYING"
cp "$xbased_source/LICENSE" "$output_dir/LICENSE"
if [ -d "$xbased_source/shaders" ]; then
    rm -rf "$output_dir/shaders"
    cp -R "$xbased_source/shaders" "$output_dir/shaders"
fi
case "$(uname -s)" in
    Darwin) librashader=librashader.dylib ;;
    *) librashader=librashader.so ;;
esac
if [ -f "$deps/librashader/$librashader" ]; then
    cp "$deps/librashader/$librashader" "$output_dir/$librashader"
fi

commit=$(git -C "$root" rev-parse --short HEAD 2>/dev/null || true)
cat > "$output_dir/xgrid-core.json" <<EOF
{
  "core": "xbased",
  "version": "1.4.10",
  "build": "$commit",
  "renderers": ["VULKAN"],
  "audioDrivers": ["sdl"],
  "features": [
    "playback", "present", "input", "stats", "stats-basic",
    "events", "diagnostics", "screenshots", "controller-kinds",
    "network-nat", "network-lan-udp", "network-port-forward",
    "network-system-link", "headless",
    "save-states", "guest-memory", "cheats", "mods", "trainers",
    "texture-packs",
    "input-recording", "tas", "frame-hash", "audio-wav",
    "audio-voice-workers", "audio-device", "audio-reopen", "audio-volume", "recording",
    "frame-rate-limit", "frame-skip", "media", "vulkan-device",
    "shader-runtime", "present-mode-advanced", "present-aspect-fit", "exclusive-fullscreen", "exclusive-fullscreen-live",
    "overlay-diagnostics", "overlay-stats", "overlay-input", "overlay-style",
    "console-profile", "hdr", "memory-units", "cpu-clock",
    "media-readahead", "disc-swap", "dashboard"
  ]
}
EOF

echo "Fallback core ready: $output_dir/XGridCore2"
