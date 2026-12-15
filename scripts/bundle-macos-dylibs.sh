#!/usr/bin/env bash
# Bundle the non-system (Homebrew) runtime dylibs for a macOS core binary.
#
# dylibbundler copies every non-system dependency into the destination libs
# directory, rewrites the core and library install names to
# @executable_path/libs/, and the script deduplicates LC_RPATH entries and
# re-signs the modified Mach-O files ad hoc. It requires macOS tools
# (dylibbundler, otool, install_name_tool, codesign) and Homebrew.
#
# Usage:
#   bash scripts/bundle-macos-dylibs.sh \
#       --binary stage/osx-arm64/core/xgrid/XGridCore \
#       --libs-dir stage/osx-arm64/core/xgrid/libs \
#       --search cores/osx-arm64
set -euo pipefail

binary=''
libs_dir=''
search_dirs=()

usage() {
    awk 'NR == 1 { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"
}

while [ $# -gt 0 ]; do
    case "$1" in
        --binary) binary=${2:-}; shift 2 ;;
        --libs-dir) libs_dir=${2:-}; shift 2 ;;
        --search) search_dirs+=("${2:-}"); shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
done

if [ -z "$binary" ] || [ -z "$libs_dir" ]; then
    echo "--binary and --libs-dir are required" >&2
    usage >&2
    exit 2
fi
if [ ! -f "$binary" ]; then
    echo "missing Mach-O binary: $binary" >&2
    exit 1
fi
if [ "$(uname -s)" != "Darwin" ]; then
    echo "macOS runtime dylib bundling must run on macOS" >&2
    exit 1
fi
for tool in brew dylibbundler otool install_name_tool codesign; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done

mkdir -p "$libs_dir"
libs_dir=$(cd "$libs_dir" && pwd)
binary_dir=$(cd "$(dirname -- "$binary")" && pwd)
binary="$binary_dir/$(basename -- "$binary")"

# The keg-only formulae are not linked into the Homebrew prefix, and
# dylibbundler prompts for a missing library when it has nowhere left to
# search; the explicit search list and closed stdin keep a CI run from waiting
# forever.
brew_prefix=$(brew --prefix)
search_args=(-s "$binary_dir")
for dir in "${search_dirs[@]}"; do
    if [ -n "$dir" ] && [ -d "$dir" ]; then
        search_args+=(-s "$dir")
    fi
done
search_args+=(-s "$brew_prefix/lib")
for keg in gettext libpcap libusb sdl3 x264; do
    if keg_prefix=$(brew --prefix "$keg" 2>/dev/null); then
        if [ -d "$keg_prefix/lib" ]; then
            search_args+=(-s "$keg_prefix/lib")
        fi
    fi
done

dylibbundler -of -b -x "$binary" -d "$libs_dir" \
    -p "@executable_path/libs/" "${search_args[@]}" >/dev/null < /dev/null

# dylibbundler can emit the same LC_RPATH several times; dyld rejects a
# duplicate rpath. Keep exactly one on the core and every bundled library, and
# re-sign after install_name_tool invalidates the ad-hoc signature.
rpath='@executable_path/libs/'
dedupe_rpath() {
    local file="$1"
    local attempt=0
    while otool -l "$file" | grep -q "path $rpath"; do
        attempt=$((attempt + 1))
        if [ "$attempt" -gt 16 ]; then
            echo "could not remove duplicate rpaths from $file" >&2
            exit 1
        fi
        install_name_tool -delete_rpath "$rpath" "$file" >/dev/null 2>&1 || break
    done
    install_name_tool -add_rpath "$rpath" "$file" >/dev/null 2>&1 || true
    codesign --force --sign - "$file" >/dev/null
}

dedupe_rpath "$binary"
bundled_files=("$binary")
shopt -s nullglob
for lib in "$libs_dir"/*.dylib; do
    if [ ! -f "$lib" ]; then
        continue
    fi
    dedupe_rpath "$lib"
    bundled_files+=("$lib")
done

bundled_count=$((${#bundled_files[@]} - 1))
if [ "$bundled_count" -lt 1 ]; then
    echo "dylibbundler did not bundle any runtime libraries for $binary" >&2
    exit 1
fi

# A self-contained core must not refer back to the build host's Homebrew
# prefix; catch a missed dependency instead of shipping a build that only runs
# on a machine with the same Homebrew installation.
for file in "${bundled_files[@]}"; do
    if otool -L "$file" | grep -Eq '^[[:space:]]*/(opt/homebrew|usr/local|opt/local)/'; then
        echo "unbundled Homebrew dependency remains in $file:" >&2
        otool -L "$file" | grep -E '^[[:space:]]*/(opt/homebrew|usr/local|opt/local)/' >&2
        exit 1
    fi
done

printf 'bundled %d runtime dylibs into %s\n' "$bundled_count" "$libs_dir"
