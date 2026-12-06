#!/usr/bin/env bash
# Assemble the Apple Silicon XGrid.app and its DMG.
#
# Run this on macOS. The source directory is the published osx-arm64 frontend
# (XGrid plus licenses), and the core directory is the flat xemu/dist tree from
# the native macOS core build. The script bundles the core's Homebrew dylibs,
# signs the app ad-hoc and writes a compressed DMG.
#
# Usage:
#   bash scripts/build-macos-dmg.sh --source publish/frontend/osx-arm64 \
#       --core cores/osx-arm64 --output dist/XGrid-osx-arm64.dmg --version 0.5.0
set -euo pipefail

source_dir=''
core_dir=''
output=''
version='0.0.0'
icon=''
repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

usage() {
    sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
    case "$1" in
        --source) source_dir=${2:-}; shift 2 ;;
        --core) core_dir=${2:-}; shift 2 ;;
        --output) output=${2:-}; shift 2 ;;
        --version) version=${2:-}; shift 2 ;;
        --icon) icon=${2:-}; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
done

if [ -z "$source_dir" ] || [ -z "$core_dir" ] || [ -z "$output" ]; then
    echo "--source, --core and --output are required" >&2
    usage >&2
    exit 2
fi
if [ ! -x "$source_dir/XGrid" ]; then
    echo "missing frontend executable: $source_dir/XGrid" >&2
    exit 1
fi
if [ ! -x "$core_dir/XGridCore" ]; then
    echo "missing core executable: $core_dir/XGridCore" >&2
    exit 1
fi
if [ -z "$icon" ]; then icon="$repo_root/src/XGrid.Frontend.Avalonia/Assets/xgrid-icon.png"; fi
for tool in dylibbundler codesign hdiutil sips iconutil; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done

work=$(mktemp -d "${TMPDIR:-/tmp}/xgrid-macos.XXXXXX")
trap 'rm -rf "$work"' EXIT
app="$work/XGrid.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# The shell finds core/xgrid beside its executable.
cp -a "$source_dir/." "$app/Contents/MacOS/"
mkdir -p "$app/Contents/MacOS/core/xgrid"
cp "$core_dir/XGridCore" "$app/Contents/MacOS/core/xgrid/XGridCore"
cp "$core_dir/xgrid-core.json" "$app/Contents/MacOS/core/xgrid/xgrid-core.json"
if [ -f "$core_dir/LICENSE.txt" ]; then
    cp "$core_dir/LICENSE.txt" "$app/Contents/MacOS/core/xgrid/LICENSE.txt"
fi
chmod 0755 "$app/Contents/MacOS/XGrid" "$app/Contents/MacOS/XGrid.Cli" \
    "$app/Contents/MacOS/core/xgrid/XGridCore"

# Keep source and third-party notices in Resources as well as beside the app.
for name in COPYING LICENSE README.md THIRD_PARTY_NOTICES.md RELEASE-NOTES.md VERSION; do
    if [ -f "$app/Contents/MacOS/$name" ]; then
        mv "$app/Contents/MacOS/$name" "$app/Contents/Resources/$name"
    fi
done
if [ -d "$app/Contents/MacOS/licenses" ]; then
    mv "$app/Contents/MacOS/licenses" "$app/Contents/Resources/licenses"
fi

# Bundle the core's Homebrew dependencies and rewrite its install names. The
# keg-only formulae are not linked into the Homebrew prefix, and dylibbundler
# prompts for a missing library when it has nowhere left to search; the
# explicit search list and closed stdin keep a CI run from waiting forever.
libs="$app/Contents/MacOS/core/xgrid/libs"
mkdir -p "$libs"
brew_prefix=$(brew --prefix)
search_args=(-s "$core_dir" -s "$brew_prefix/lib")
for keg in gettext libpcap libusb sdl3 x264; do
    if keg_prefix=$(brew --prefix "$keg" 2>/dev/null); then
        search_args+=(-s "$keg_prefix/lib")
    fi
done
dylibbundler -of -b -x "$app/Contents/MacOS/core/xgrid/XGridCore" -d "$libs" \
    -p "@executable_path/libs/" "${search_args[@]}" >/dev/null < /dev/null

# dylibbundler can emit the same LC_RPATH several times; dyld rejects a
# duplicate rpath. Keep exactly one on the core and every bundled library.
dedupe_rpath() {
    local file="$1"
    local rpath="@executable_path/libs/"
    local attempt=0
    while otool -l "$file" | grep -q "path $rpath"; do
        attempt=$((attempt + 1))
        if [ "$attempt" -gt 16 ]; then
            echo "dmg: could not remove duplicate rpaths from $file" >&2
            break
        fi
        install_name_tool -delete_rpath "$rpath" "$file" 2>/dev/null || break
    done
    install_name_tool -add_rpath "$rpath" "$file" 2>/dev/null || true
    codesign --force --sign - "$file" >/dev/null 2>&1 || true
}
dedupe_rpath "$app/Contents/MacOS/core/xgrid/XGridCore"
for lib in "$libs"/*.dylib; do
    [ -f "$lib" ] || continue
    dedupe_rpath "$lib"
done

sed "s/@VERSION@/$version/g" "$repo_root/packaging/macos/Info.plist" \
    > "$app/Contents/Info.plist"

iconset="$work/xgrid.iconset"
mkdir -p "$iconset"
for size in 16 32 64 128 256 512; do
    sips -z "$size" "$size" "$icon" --out "$iconset/icon_${size}x${size}.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/xgrid.icns"

codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

mkdir -p "$(dirname -- "$output")"
stage="$work/dmg"
mkdir -p "$stage"
if ! cp -cR "$app" "$stage/" 2>/dev/null; then
    cp -R "$app" "$stage/"
fi
ln -s /Applications "$stage/Applications"
hdiutil create -volname XGrid -srcfolder "$stage" -ov -format UDZO "$output" >/dev/null
chmod 0644 "$output"
printf 'macOS bundle: %s (%s bytes, version %s)\n' "$output" "$(stat -f%z "$output")" "$version"
