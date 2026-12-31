#!/usr/bin/env bash
# Build the Linux AppImage from a published linux-<arch> frontend directory.
#
# The source directory is the output of `dotnet publish` plus the packaged
# core and licenses, exactly what scripts/package.ps1 writes before it creates
# the tar.gz. The AppImage carries that tree under usr/lib/xgrid, a small set of
# core shared libraries under usr/lib/xgrid/lib, a desktop entry and the icon.
#
# Usage:
#   bash scripts/build-linux-appimage.sh --source publish/frontend/linux-x64 \
#       --output dist/XGrid-linux-x64.AppImage
#
# Set APPIMAGETOOL to the appimagetool binary when it is not in PATH. The
# release host must have appimagetool installed; this script does not download
# build tools.
set -euo pipefail

source_dir=''
output=''
desktop=''
icon=''
tool=''
repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

usage() {
    sed -n '2,18p' "$0" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
    case "$1" in
        --source) source_dir=${2:-}; shift 2 ;;
        --output) output=${2:-}; shift 2 ;;
        --desktop) desktop=${2:-}; shift 2 ;;
        --icon) icon=${2:-}; shift 2 ;;
        --tool) tool=${2:-}; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
done

if [ -z "$source_dir" ] || [ -z "$output" ]; then
    echo "both --source and --output are required" >&2
    usage >&2
    exit 2
fi
if [ ! -d "$source_dir" ]; then
    echo "source directory does not exist: $source_dir" >&2
    exit 1
fi
if [ ! -x "$source_dir/XGrid" ]; then
    echo "source directory has no executable XGrid: $source_dir" >&2
    echo "publish the renamed frontend first (the 0.1.0 archive used XGrid.Frontend.Avalonia)." >&2
    exit 1
fi
if [ ! -x "$source_dir/core/xgrid/XGridCore" ]; then
    echo "source directory has no core at core/xgrid/XGridCore: $source_dir" >&2
    exit 1
fi

if [ -z "$desktop" ]; then desktop="$repo_root/packaging/linux/xgrid.desktop"; fi
if [ -z "$icon" ]; then icon="$repo_root/src/XGrid.Frontend.Avalonia/Assets/xgrid-icon.png"; fi
if [ ! -f "$desktop" ]; then echo "missing desktop file: $desktop" >&2; exit 1; fi
if [ ! -f "$icon" ]; then echo "missing icon: $icon" >&2; exit 1; fi

if [ -z "$tool" ]; then
    if [ -n "${APPIMAGETOOL:-}" ]; then
        tool=$APPIMAGETOOL
    elif command -v appimagetool >/dev/null 2>&1; then
        tool=$(command -v appimagetool)
    else
        echo "appimagetool was not found. Install it or pass --tool / APPIMAGETOOL." >&2
        exit 1
    fi
fi
if [ ! -x "$tool" ]; then
    echo "appimagetool is not executable: $tool" >&2
    exit 1
fi

case "$(uname -m)" in
    x86_64|amd64) appimage_arch=x86_64 ;;
    aarch64|arm64) appimage_arch=aarch64 ;;
    *) echo "unsupported build architecture: $(uname -m)" >&2; exit 1 ;;
esac

work=$(mktemp -d "${TMPDIR:-/tmp}/xgrid-appimage.XXXXXX")
trap 'rm -rf "$work"' EXIT
appdir="$work/AppDir"
libdir="$appdir/usr/lib/xgrid/lib"
mkdir -p "$appdir/usr/lib/xgrid" "$appdir/usr/share/applications" \
    "$appdir/usr/share/icons/hicolor/256x256/apps" "$libdir"

# The frontend, core, licenses and release notes stay together. AppRun adds the
# bundled core libraries to the loader path before starting the shell.
cp -a "$source_dir/." "$appdir/usr/lib/xgrid/"
install -m 0644 "$desktop" "$appdir/usr/share/applications/xgrid.desktop"
install -m 0644 "$icon" "$appdir/usr/share/icons/hicolor/256x256/apps/xgrid.png"
ln -s usr/share/applications/xgrid.desktop "$appdir/xgrid.desktop"
ln -s usr/share/icons/hicolor/256x256/apps/xgrid.png "$appdir/xgrid.png"
ln -s xgrid.png "$appdir/.DirIcon"

cat > "$appdir/AppRun" <<'APPRUN'
#!/bin/sh
set -eu
APPDIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
export XGRID_CORE="$APPDIR/usr/lib/xgrid/core/xgrid/XGridCore"
if [ -x "$APPDIR/usr/lib/xgrid/core/xgrid2/XGridCore2" ]; then
    export XGRID_CORE2="$APPDIR/usr/lib/xgrid/core/xgrid2/XGridCore2"
fi
export LD_LIBRARY_PATH="$APPDIR/usr/lib/xgrid/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
exec "$APPDIR/usr/lib/xgrid/XGrid" "$@"
APPRUN
chmod 0755 "$appdir/AppRun"

# Bundle only the libraries that are not part of a normal desktop. Host GL,
# X11, Wayland, audio, udev and NSS libraries deliberately stay on the host so
# they keep matching the running driver and display server.
libraries=(
    libSDL3.so.0
    libepoxy.so.0
    libslirp.so.0
    libpcap.so.0.8
    libsamplerate.so.0
    libusb-1.0.so.0
    libzstd.so.1
    liblz4.so.1
    libglib-2.0.so.0
    libgobject-2.0.so.0
    libgio-2.0.so.0
    libgmodule-2.0.so.0
    libgmp.so.10
    libffi.so.8
    libpcre2-8.so.0
    libstdc++.so.6
    libgcc_s.so.1
)
copied=0
for name in "${libraries[@]}"; do
    path=$(ldconfig -p 2>/dev/null | awk -v n="$name" '$1 == n && !found { print $NF; found = 1 }')
    if [ -z "$path" ] || [ ! -f "$path" ]; then
        # SDL3 is often installed under /usr/local, outside ldconfig.
        for candidate in "/usr/local/lib/$name" "/usr/lib/$name" "/usr/lib/$(uname -m)-linux-gnu/$name"; do
            if [ -f "$candidate" ]; then path=$candidate; break; fi
        done
    fi
    if [ -n "$path" ] && [ -f "$path" ]; then
        cp -L "$path" "$libdir/$name"
        copied=$((copied + 1))
    fi
done

# The x264 SONAME follows the package's API version, so resolve it instead of
# hard-coding libx264.so.165.
x264_path=$(ldconfig -p 2>/dev/null | awk '$1 ~ /^libx264\.so/ { print $NF; exit }')
if [ -z "$x264_path" ]; then
    for candidate in /usr/local/lib/libx264.so.* /usr/lib/libx264.so.* \
        "/usr/lib/$(uname -m)-linux-gnu"/libx264.so.*; do
        if [ -f "$candidate" ]; then x264_path=$candidate; break; fi
    done
fi
if [ -n "$x264_path" ] && [ -f "$x264_path" ]; then
    cp -L "$x264_path" "$libdir/$(basename "$x264_path")"
    copied=$((copied + 1))
else
    echo "appimage: libx264 not found; this core will record MJPEG AVI" >&2
fi

echo "appimage: bundled $copied core libraries in usr/lib/xgrid/lib"

# appimagetool needs to run under the build host's architecture; setting
# APPIMAGE_EXTRACT_AND_RUN avoids a FUSE requirement on the build host.
mkdir -p "$(dirname -- "$output")"
APPIMAGE_EXTRACT_AND_RUN=1 ARCH="$appimage_arch" "$tool" --no-appstream "$appdir" "$output"
chmod 0755 "$output"
size=$(stat -c %s "$output")
printf 'appimage: %s (%s bytes, %s)\n' "$output" "$size" "$appimage_arch"
