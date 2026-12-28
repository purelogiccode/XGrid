#!/usr/bin/env bash
# Build the XGrid core from the vendored, tracked tree (core/) on Linux.
# The tree at core/ is the source of truth: xemu 0.8.139 plus the XGrid
# additions in core/xgrid-core and the patch record in core/xemu-patches.
#
# Output: core/dist/XGridCore and core/dist/xgrid-core.json. The shell looks in
# core/dist/ automatically, so a source checkout is ready to run the shell
# without setting XGRID_CORE.
#
# Usage: bash scripts/build-native-xemu.sh [-j N] [--clean] [--no-vulkan]
#        [--sanitize] [--tsan] [--coverage] [--lto|--no-lto]
#        [--qom-cast-debug]
#
# --sanitize builds the native suite with AddressSanitizer and
# UndefinedBehaviorSanitizer and disables Vulkan. --tsan builds it with
# ThreadSanitizer and disables Vulkan. --coverage adds gcov instrumentation.
# Release builds default to link-time optimization and the release QOM cast
# fast path; --no-lto and --qom-cast-debug restore the conservative profile.
# Instrumented builds keep LTO off and runtime QOM cast debugging on unless
# --lto is passed explicitly. Use a separate checkout or worktree for
# instrumentation; those flags and a normal build directory do not mix.
#
# Prerequisites are listed in docs/development/building.md. In short: a C/C++
# toolchain, make, ninja, pkg-config, meson >= 1.5, Python 3 with PyYAML, and
# the development headers for GLib, zlib, zstd, lz4, libepoxy, libusb, libpcap,
# libsamplerate, GMP, SDL3 (3.4.x), Vulkan (loader plus wayland-client for a
# Wayland-capable presenter) and x264.
set -euo pipefail

jobs=$(nproc 2>/dev/null || echo 12)
clean=0
vulkan=1
sanitize=0
tsan=0
coverage=0
lto=1
lto_explicit=0
qom_cast_debug=0

usage() {
    awk 'NR == 1 { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"
}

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
        --no-vulkan)
            vulkan=0
            shift
            ;;
        --sanitize)
            sanitize=1
            vulkan=0
            shift
            ;;
        --tsan)
            tsan=1
            vulkan=0
            shift
            ;;
        --coverage)
            coverage=1
            shift
            ;;
        --lto)
            lto=1
            lto_explicit=1
            shift
            ;;
        --no-lto)
            lto=0
            lto_explicit=1
            shift
            ;;
        --qom-cast-debug)
            qom_cast_debug=1
            shift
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
tree=$root/core
if [ ! -d "$tree" ]; then
    echo "missing $tree; the vendored tree is part of this repository" >&2
    exit 1
fi

for tool in cc c++ make ninja pkg-config python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done

if ! command -v meson >/dev/null 2>&1; then
    echo "missing meson >= 1.5; install it with 'pip install meson>=1.5'" >&2
    exit 1
fi

meson_version=$(meson --version)
if ! python3 - "$meson_version" <<'PY'
import sys

parts = sys.argv[1].split(".")
sys.exit(0 if (int(parts[0]), int(parts[1])) >= (1, 5) else 1)
PY
then
    echo "meson >= 1.5 is required (found $meson_version)" >&2
    exit 1
fi

for module in yaml tomli; do
    if ! python3 -c "import $module" >/dev/null 2>&1; then
        if [ "$module" = tomli ] && python3 -c 'import tomllib' >/dev/null 2>&1; then
            continue
        fi
        echo "missing Python module $module; install it with 'pip install $module'" >&2
        exit 1
    fi
done

for package in sdl3 glib-2.0 zlib libzstd liblz4 epoxy libusb-1.0 libpcap samplerate gmp; do
    if ! pkg-config --exists "$package"; then
        echo "missing pkg-config dependency: $package" >&2
        exit 1
    fi
done

if [ "$vulkan" -eq 1 ] && ! pkg-config --exists vulkan; then
    echo "missing pkg-config dependency: vulkan (use --no-vulkan for an OpenGL-only build)" >&2
    exit 1
fi

if [ "$vulkan" -eq 1 ] && ! pkg-config --exists wayland-client; then
    echo "warning: wayland-client was not found; the Vulkan presenter is X11-only" >&2
fi

# x264 is optional: without it the core records MJPEG AVI instead of H.264 MP4.
if ! pkg-config --exists x264; then
    echo "warning: x264 was not found; recording falls back to MJPEG AVI" >&2
fi

cd "$tree"
if [ "$clean" -eq 1 ]; then
    rm -rf build dist
fi

# QEMU's optional Rust components are not part of XGrid. Keep them explicitly
# disabled so the build does not require rustc; the generated build options are
# re-read during `make` and would otherwise fail on a Rust-less host.
vulkan_option=""
if [ "$vulkan" -eq 1 ]; then
    vulkan_option="-Dxgrid_vulkan=true"
fi

sanitize_option=""
if [ "$sanitize" -eq 1 ]; then
    if [ "$tsan" -eq 1 ]; then
        echo "--sanitize and --tsan cannot be combined" >&2
        exit 2
    fi
    # The sanitizer needs a clean build directory; callers that reuse a normal
    # tree should pass --clean or build in a separate checkout.
    sanitize_option="-Dasan=true -Dubsan=true"
fi

tsan_option=""
if [ "$tsan" -eq 1 ]; then
    tsan_option="-Dtsan=true"
fi

coverage_option=""
if [ "$coverage" -eq 1 ]; then
    coverage_option="-Db_coverage=true"
fi

lto_option=""
if [ "$lto" -eq 1 ]; then
    lto_option="-Db_lto=true"
else
    lto_option="-Db_lto=false"
fi

# Instrumented builds keep runtime QOM cast validation and avoid LTO by
# default; explicit --lto still turns optimization on when requested.
if [ "$sanitize" -eq 1 ] || [ "$tsan" -eq 1 ] || [ "$coverage" -eq 1 ]; then
    if [ "$lto_explicit" -eq 0 ]; then
        lto_option="-Db_lto=false"
    fi
    qom_cast_debug=1
fi
if [ "$qom_cast_debug" -eq 1 ]; then
    qom_option="-Dqom_cast_debug=true"
else
    qom_option="-Dqom_cast_debug=false"
fi

# RDMA migration is not part of an Xbox console core. Disable it explicitly so
# the release binary never picks up libibverbs/librdmacm from the build host.
./build.sh -j"$jobs" \
    --disable-werror --disable-docs --disable-guest-agent \
    --disable-vnc --disable-spice --disable-gtk --disable-sdl-image \
    --disable-libssh --disable-curses --disable-brlapi --disable-rust \
    -Dzstd=enabled --enable-tools --disable-curl -Drenderdoc=enabled -Drdma=disabled $vulkan_option $sanitize_option $tsan_option $coverage_option $lto_option $qom_option

# xemu's build.sh still writes dist/xemu for upstream compatibility; the shell
# launches the product-named core only.
mv -f dist/xemu dist/XGridCore
if [ -d xgrid-core/presets ]; then
    rm -rf dist/presets
    cp -R xgrid-core/presets dist/presets
fi

# The media checks use the QEMU tools from the object tree; they are not part
# of the packaged core.
ninja -C build qemu-img qemu-io

# Tell the shell which renderers and audio backends this build can start. The
# Windows build script writes the same manifest; `-audio-drivers` exits before
# SDL/GL, so it is safe on a headless build host.
probe_core() {
    # TSan needs address-space randomization disabled on recent kernels, just
    # like scripts/native-tsan-test.sh does for the test binaries.
    if [ "$tsan" -eq 1 ] && command -v setarch >/dev/null 2>&1; then
        setarch "$(uname -m)" -R "$@"
    else
        "$@"
    fi
}
version=$(head -n 1 XEMU_VERSION | tr -d '\r')
build=$(git -C "$root" rev-parse HEAD 2>/dev/null || echo unknown)
renderer_lines=$(probe_core ./dist/XGridCore -renderers 2>/dev/null)
if [ -z "$renderer_lines" ]; then
    echo "The core did not report any renderers." >&2
    exit 1
fi
renderers="[$(printf '%s\n' "$renderer_lines" | sed 's/.*/"&"/' | paste -sd, -)]"
audio_drivers=$(probe_core ./dist/XGridCore -audio-drivers 2>/dev/null |
    awk 'found && NF { print } /^Available audio drivers:/ { found = 1 }')
if [ -z "$audio_drivers" ]; then
    audio_drivers=$'none\nwav'
fi
audio_json=$(printf '%s\n' "$audio_drivers" | sed 's/.*/"&"/' | paste -sd, -)
printf '{\n  "core": "xgrid",\n  "version": "%s",\n  "build": "%s",\n  "renderers": %s,\n  "audioDrivers": [%s]\n}\n' \
    "$version" "$build" "$renderers" "$audio_json" > dist/xgrid-core.json

size=$(wc -c < dist/XGridCore)
printf 'core: %s (%.1f MB, renderers %s, audio %s)\n' \
    "$tree/dist/XGridCore" "$(awk "BEGIN { print $size / 1048576 }")" "$renderers" \
    "$(printf '%s' "$audio_drivers" | tr '\n' ' ')"
printf 'run: %s --version\n' "$tree/dist/XGridCore"
