#!/usr/bin/env bash
# Build the native Apple Silicon XGrid core on macOS.
#
# Prerequisites: Xcode command-line tools, Homebrew, and the packages named in
# docs/development/building.md. The script writes core/dist/XGridCore, its
# capability manifest and LICENSE.txt; use scripts/stage-release-bundle.sh
# (portable bundle) or scripts/build-macos-dmg.sh (DMG) to bundle the Homebrew
# runtime dylibs.
#
# Usage: bash scripts/build-native-xemu-macos.sh [-j N] [--vulkan]
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
tree=$root/core
jobs=$(sysctl -n hw.ncpu 2>/dev/null || echo 4)
vulkan=0

while [ $# -gt 0 ]; do
    case "$1" in
        -j) jobs=$2; shift 2 ;;
        -j*) jobs=${1#-j}; shift ;;
        --vulkan) vulkan=1; shift ;;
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

vulkan_option="-Dxgrid_vulkan=false"
if [ "$vulkan" -eq 1 ]; then
    if ! pkg-config --exists vulkan; then
        echo "missing pkg-config dependency: vulkan" >&2
        echo "install MoltenVK and the Vulkan loader: brew install molten-vk vulkan-loader" >&2
        exit 1
    fi
    vulkan_option="-Dxgrid_vulkan=true"
fi

# GitHub's macOS image aborts inside QEMU's entitlement custom step (Rez,
# SetFile and codesign), so build the unsigned executable and ad-hoc sign it.
# The Finder icon and the HVF entitlement are not used by the Xbox core; the
# DMG script signs the assembled application again.
target=qemu-system-i386
if [ "${CI:-}" = "true" ]; then
    target=qemu-system-i386-unsigned
fi

# The app's Info.plist and documented requirements target macOS 12. Building
# on a newer hosted image otherwise records that image's SDK as the minimum OS
# and makes the core fail to load its C++ runtime on older macOS releases.
deployment_target="${MACOSX_DEPLOYMENT_TARGET:-12.0}"
export MACOSX_DEPLOYMENT_TARGET="$deployment_target"
export CFLAGS="-DXBOX=1 -I$brew_prefix/include -mmacosx-version-min=$deployment_target"
export CXXFLAGS="-DXBOX=1 -I$brew_prefix/include -mmacosx-version-min=$deployment_target"
export LDFLAGS="-L$brew_prefix/lib -Wl,-rpath,$brew_prefix/lib -mmacosx-version-min=$deployment_target"

cd "$tree"
./configure --target-list=i386-softmmu \
    --disable-werror --disable-docs --disable-guest-agent \
    --disable-vnc --disable-spice --disable-gtk --disable-sdl-image \
    --disable-libssh --disable-curses --disable-brlapi --disable-rust \
    --disable-curl --disable-cocoa \
    -Dzstd=enabled --enable-tools -Drenderdoc=enabled -Drdma=disabled \
    -Dqom_cast_debug=false $vulkan_option

# configure recreates the Meson venv; its build helpers import PyYAML.
if [ -x build/pyvenv/bin/python ]; then
    build/pyvenv/bin/python -m pip install pyyaml >/dev/null 2>&1
fi

ninja -C build -j "$jobs" "$target"

mkdir -p dist
if [ "$target" = qemu-system-i386-unsigned ]; then
    cp -f build/qemu-system-i386-unsigned dist/XGridCore
else
    cp -f build/qemu-system-i386 dist/XGridCore
fi

# The subproject libslirp sits beside the core in dist and in the packaged core
# folder; the Homebrew rpath does not cover it. install_name_tool invalidates
# the linker's ad-hoc signature, so sign again.
install_name_tool -add_rpath @loader_path dist/XGridCore 2>/dev/null || true
echo "xgrid: ad-hoc signing dist/XGridCore"
if codesign --force --sign - dist/XGridCore; then
    echo "xgrid: core signed"
else
    echo "xgrid: codesign failed; the linker signature is kept"
fi
cp -f build/subprojects/slirp/libslirp.0.dylib dist/
if [ -d xgrid-core/presets ]; then
    rm -rf dist/presets
    cp -R xgrid-core/presets dist/presets
fi
rm -f dist/xemu
chmod 0755 dist/XGridCore

if [ -f "$root/COPYING" ]; then
    cp -f "$root/COPYING" dist/LICENSE.txt
    printf '\nXGrid core: xemu 0.8.139 lineage. See THIRD_PARTY_NOTICES.md.\n' >> dist/LICENSE.txt
else
    : > dist/LICENSE.txt
fi

if ! renderer_lines=$(./dist/XGridCore -renderers 2>/dev/null) ||
   [ -z "$renderer_lines" ]; then
    echo "xgrid: the core did not report any renderers" >&2
    exit 1
fi
renderers="[$(printf '%s\n' "$renderer_lines" | sed 's/.*/"&"/' | paste -sd, -)]"
audio_probe=$(mktemp "${TMPDIR:-/tmp}/xgrid-audio.XXXXXX")
audio_probe_err=$(mktemp "${TMPDIR:-/tmp}/xgrid-audio-err.XXXXXX")
if ./dist/XGridCore -audio-drivers > "$audio_probe" 2> "$audio_probe_err"; then
    audio_drivers=$(awk 'found && NF { print } /^Available audio drivers:/ { found = 1 }' "$audio_probe")
else
    probe_status=$?
    echo "xgrid: audio-drivers probe failed with $probe_status" >&2
    cat "$audio_probe_err" >&2
    rm -f "$audio_probe" "$audio_probe_err"
    exit "$probe_status"
fi
rm -f "$audio_probe" "$audio_probe_err"
if [ -z "$audio_drivers" ]; then
    audio_drivers=$'none\nwav'
fi
audio_json=$(printf '%s\n' "$audio_drivers" | sed 's/.*/"&"/' | paste -sd, -)
version=$(head -n 1 XEMU_VERSION | tr -d '\r')
build=$(git -C "$root" rev-parse HEAD 2>/dev/null || echo unknown)
printf '{\n  "core": "xgrid",\n  "version": "%s",\n  "build": "%s",\n  "renderers": %s,\n  "audioDrivers": [%s]\n}\n' \
    "$version" "$build" "$renderers" "$audio_json" > dist/xgrid-core.json

size=$(stat -f%z dist/XGridCore)
printf 'core: %s (%.1f MB, renderers %s, audio %s)\n' \
    "$tree/dist/XGridCore" "$(awk "BEGIN { print $size / 1048576 }")" "$renderers" \
    "$(printf '%s' "$audio_drivers" | tr '\n' ' ')"
