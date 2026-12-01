#!/usr/bin/env bash
# Build the native Apple Silicon xemu core on macOS.
#
# Prerequisites: Xcode command-line tools, Homebrew, and the packages named in
# docs/development/building.md. The script writes xemu/dist/xemu, its capability
# manifest and LICENSE.txt; use scripts/build-macos-dmg.sh to make the .app and
# bundle the Homebrew dylibs.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
tree=$root/xemu
jobs=$(sysctl -n hw.ncpu 2>/dev/null || echo 4)

while [ $# -gt 0 ]; do
    case "$1" in
        -j) jobs=$2; shift 2 ;;
        -j*) jobs=${1#-j}; shift ;;
        -h|--help) sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "unknown option: $1" >&2; exit 2 ;;
    esac
done

if [ "$(uname -s)" != "Darwin" ] || [ "$(uname -m)" != "arm64" ]; then
    echo "this script builds the Apple Silicon core; run it on an arm64 Mac" >&2
    exit 1
fi
if [ ! -d "$tree" ]; then
    echo "missing $tree" >&2
    exit 1
fi
if ! command -v brew >/dev/null 2>&1; then
    echo "Homebrew is required" >&2
    exit 1
fi

brew_prefix=$(brew --prefix)
export PATH="$brew_prefix/bin:$PATH"
export PKG_CONFIG_PATH="$brew_prefix/lib/pkgconfig:$brew_prefix/opt/libpcap/lib/pkgconfig"

for package in sdl3 glib-2.0 zlib libzstd liblz4 epoxy libusb-1.0 libpcap samplerate gmp x264; do
    if ! pkg-config --exists "$package"; then
        echo "missing pkg-config dependency: $package" >&2
        echo "install it with: brew install meson ninja glib pixman zstd lz4 libusb libpcap libsamplerate sdl3 libepoxy x264" >&2
        exit 1
    fi
done

# GitHub's macOS image no longer carries working Carbon icon tools. QEMU's
# entitlement step appends a resource-fork icon with Rez and SetFile; the icon
# is cosmetic (the DMG supplies the application icon), and SetFile aborts the
# build there. Provide no-op shims on CI hosts so codesign still runs.
if [ "${CI:-}" = "true" ]; then
    shim_dir=$(mktemp -d "${TMPDIR:-/tmp}/xgrid-tools.XXXXXX")
    trap 'rm -rf "$shim_dir"' EXIT
    printf '#!/bin/sh\nexit 0\n' > "$shim_dir/Rez"
    printf '#!/bin/sh\nexit 0\n' > "$shim_dir/SetFile"
    chmod 0755 "$shim_dir/Rez" "$shim_dir/SetFile"
    export PATH="$shim_dir:$PATH"
fi

export CFLAGS="-DXBOX=1 -I$brew_prefix/include"
export CXXFLAGS="-DXBOX=1 -I$brew_prefix/include"
export LDFLAGS="-L$brew_prefix/lib -Wl,-rpath,$brew_prefix/lib"

cd "$tree"
./configure --target-list=i386-softmmu \
    --disable-werror --disable-docs --disable-guest-agent \
    --disable-vnc --disable-spice --disable-gtk --disable-sdl-image \
    --disable-libssh --disable-curses --disable-brlapi --disable-rust \
    --disable-curl --disable-cocoa \
    -Dzstd=enabled --enable-tools -Dxgrid_vulkan=false -Dxgrid_d3d11=false

# configure recreates the Meson venv; its build helpers import PyYAML.
if [ -x build/pyvenv/bin/python ]; then
    build/pyvenv/bin/python -m pip install pyyaml >/dev/null 2>&1
fi

ninja -C build -j "$jobs" qemu-system-i386

mkdir -p dist
cp -f build/qemu-system-i386 dist/xemu
cp -f build/subprojects/slirp/libslirp.0.dylib dist/
chmod 0755 dist/xemu

if [ -f "$root/COPYING" ]; then
    cp -f "$root/COPYING" dist/LICENSE.txt
    printf '\nXGrid core: xemu 0.8.139 lineage. See THIRD_PARTY_NOTICES.md.\n' >> dist/LICENSE.txt
else
    : > dist/LICENSE.txt
fi

renderers='["OPENGL", "NULL"]'
if grep -q '^#define CONFIG_VULKAN\b' build/config-host.h; then
    renderers='["OPENGL", "VULKAN", "NULL"]'
fi
audio_drivers=$(./dist/xemu -audio-drivers 2>/dev/null |
    awk 'found && NF { print } /^Available audio drivers:/ { found = 1 }')
if [ -z "$audio_drivers" ]; then
    audio_drivers=$'none\nwav'
fi
audio_json=$(printf '%s\n' "$audio_drivers" | sed 's/.*/"&"/' | paste -sd, -)
version=$(head -n 1 XEMU_VERSION | tr -d '\r')
printf '{\n  "core": "xemu",\n  "version": "%s",\n  "renderers": %s,\n  "audioDrivers": [%s]\n}\n' \
    "$version" "$renderers" "$audio_json" > dist/xgrid-core.json

size=$(stat -f%z dist/xemu)
printf 'core: %s (%.1f MB, renderers %s, audio %s)\n' \
    "$tree/dist/xemu" "$(awk "BEGIN { print $size / 1048576 }")" "$renderers" \
    "$(printf '%s' "$audio_drivers" | tr '\n' ' ')"
