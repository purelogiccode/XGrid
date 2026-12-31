#!/usr/bin/env bash
# Assemble the Apple Silicon XGrid.app and its DMG.
#
# Run this on macOS. The source directory is either a staged osx-arm64 bundle
# from scripts/stage-release-bundle.sh (which already contains the bundled
# runtime dylibs), or a published frontend directory plus --core with the flat
# core build. The script bundles the core's Homebrew dylibs when needed, signs
# the app ad-hoc and writes a compressed DMG.
#
# Usage:
#   bash scripts/build-macos-dmg.sh --source stage/osx-arm64 \
#       --output dist/XGrid-osx-arm64.dmg --version 0.6.0
#   bash scripts/build-macos-dmg.sh --source publish/frontend/osx-arm64 \
#       --core cores/osx-arm64 --output dist/XGrid-osx-arm64.dmg --version 0.6.0
set -euo pipefail

source_dir=''
core_dir=''
output=''
version='0.0.0'
icon=''
repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

usage() {
    awk 'NR == 1 { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"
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

if [ -z "$source_dir" ] || [ -z "$output" ]; then
    echo "--source and --output are required" >&2
    usage >&2
    exit 2
fi
if [ ! -x "$source_dir/XGrid" ]; then
    echo "missing frontend executable: $source_dir/XGrid" >&2
    exit 1
fi
if [ -n "$core_dir" ] && [ ! -x "$core_dir/XGridCore" ]; then
    echo "missing core executable: $core_dir/XGridCore" >&2
    exit 1
fi
if [ ! -x "$source_dir/core/xgrid/XGridCore" ] && [ -z "$core_dir" ]; then
    echo "--core is required when the source has no core/xgrid/XGridCore" >&2
    usage >&2
    exit 2
fi
if [ -z "$icon" ]; then icon="$repo_root/src/XGrid.Frontend.Avalonia/Assets/xgrid-icon.png"; fi
for tool in codesign hdiutil sips iconutil; do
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
core_in_app="$app/Contents/MacOS/core/xgrid"
if [ ! -f "$core_in_app/XGridCore" ]; then
    mkdir -p "$core_in_app"
    cp "$core_dir/XGridCore" "$core_in_app/XGridCore"
    cp "$core_dir/xgrid-core.json" "$core_in_app/xgrid-core.json"
    if [ -f "$core_dir/LICENSE.txt" ]; then
        cp "$core_dir/LICENSE.txt" "$core_in_app/LICENSE.txt"
    fi
    if [ -d "$core_dir/presets" ]; then
        rm -rf "$core_in_app/presets"
        cp -R "$core_dir/presets" "$core_in_app/presets"
    fi
    for library in "$core_dir"/librashader.*; do
        if [ -f "$library" ]; then
            cp "$library" "$core_in_app/$(basename "$library")"
        fi
    done
elif [ ! -f "$core_in_app/xgrid-core.json" ] && [ -n "$core_dir" ]; then
    cp "$core_dir/xgrid-core.json" "$core_in_app/xgrid-core.json"
fi
if [ -d "$core_dir/xgrid2" ] && [ ! -d "$source_dir/core/xgrid2" ]; then
    core2_in_app="$app/Contents/MacOS/core/xgrid2"
    mkdir -p "$core2_in_app"
    cp -R "$core_dir/xgrid2/." "$core2_in_app/"
    chmod 0755 "$core2_in_app/XGridCore2"
fi
if [ ! -f "$core_in_app/xgrid-core.json" ]; then
    echo "missing core metadata: $core_in_app/xgrid-core.json" >&2
    exit 1
fi
chmod 0755 "$app/Contents/MacOS/XGrid" "$app/Contents/MacOS/XGrid.Cli" \
    "$core_in_app/XGridCore"

# Keep source and third-party notices in Resources as well as beside the app.
for name in COPYING LICENSE README.md THIRD_PARTY_NOTICES.md RELEASE-NOTES.md VERSION; do
    if [ -f "$app/Contents/MacOS/$name" ]; then
        mv "$app/Contents/MacOS/$name" "$app/Contents/Resources/$name"
    fi
done
if [ -d "$app/Contents/MacOS/licenses" ]; then
    mv "$app/Contents/MacOS/licenses" "$app/Contents/Resources/licenses"
fi

# A staged portable bundle already carries core/xgrid/libs, core/xgrid2 when
# Core2 was staged, and rewritten install names. Bundle only when the app lacks
# them, so the DMG and portable archive share one self-contained core layout.
libs="$core_in_app/libs"
has_bundled_libs=0
if [ -d "$libs" ] && find "$libs" -maxdepth 1 -type f -name '*.dylib' -print -quit | grep -q .; then
    has_bundled_libs=1
fi
if [ "$has_bundled_libs" -eq 0 ]; then
    bundle_args=(--binary "$core_in_app/XGridCore" --libs-dir "$libs" \
        --search "$core_in_app")
    if [ -n "$core_dir" ]; then
        bundle_args+=(--search "$core_dir")
    fi
    bash "$repo_root/scripts/bundle-macos-dylibs.sh" "${bundle_args[@]}"
fi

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
