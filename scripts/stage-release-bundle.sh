#!/usr/bin/env bash
# Stage one Linux or macOS release bundle for scripts/build-linux-appimage.sh
# and scripts/build-macos-dmg.sh.
#
# The layout is the one scripts/package.ps1 writes before it archives a bundle:
# the single-file frontend, XGrid.Cli, the license files, the release notes and
# the core under core/xgrid. When the staged core directory also carries an
# xgrid2/ folder, the optional Core2 executable, manifest, licenses, runtime
# library and shaders are copied under core/xgrid2. On macOS the core's Homebrew
# runtime libraries are bundled under core/xgrid/libs and its install names
# rewritten by scripts/bundle-macos-dylibs.sh. The native media workflow uses
# this on a Linux or macOS runner, where package.ps1 would also need PowerShell.
#
# Usage:
#   bash scripts/stage-release-bundle.sh \
#       --rid linux-x64 --core cores/linux-x64 --version 0.6.0 \
#       --output stage/linux-x64
set -euo pipefail

rid=''
core=''
version=''
output=''
repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

usage() {
    awk 'NR == 1 { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"
}

while [ $# -gt 0 ]; do
    case "$1" in
        --rid) rid=${2:-}; shift 2 ;;
        --core) core=${2:-}; shift 2 ;;
        --version) version=${2:-}; shift 2 ;;
        --output) output=${2:-}; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
done

if [ -z "$rid" ] || [ -z "$core" ] || [ -z "$version" ] || [ -z "$output" ]; then
    echo "--rid, --core, --version and --output are required" >&2
    usage >&2
    exit 2
fi
case "$rid" in
    linux-x64|linux-arm64|osx-arm64) ;;
    *) echo "unsupported RID for this script: $rid" >&2; exit 2 ;;
esac
if ! printf '%s' "$version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.-]+)?$'; then
    echo "version '$version' is not a bare semantic version (no leading 'v')" >&2
    exit 2
fi
if [ ! -f "$core/XGridCore" ] || [ ! -f "$core/xgrid-core.json" ]; then
    echo "the $rid core at $core is missing XGridCore or xgrid-core.json" >&2
    exit 1
fi
if ! command -v dotnet >/dev/null 2>&1; then
    echo "dotnet was not found" >&2
    exit 1
fi

abs() { case "$1" in /*|[A-Za-z]:*) printf '%s' "$1" ;; *) printf '%s/%s' "$repo_root" "$1" ;; esac; }
core=$(abs "$core")
output=$(abs "$output")

rm -rf "$output"
mkdir -p "$output"
cli_stage=$(mktemp -d "${TMPDIR:-/tmp}/xgrid-cli.XXXXXX")
trap 'rm -rf "$cli_stage"' EXIT

publish_args=(
    -c Release
    -r "$rid"
    --self-contained true
    -p:PublishSingleFile=true
    -p:IncludeNativeLibrariesForSelfExtract=true
    -p:DebugType=None
    -p:DebugSymbols=false
    -p:Version="$version"
    --nologo
)

echo "staging frontend $rid"
dotnet publish "$repo_root/src/XGrid.Frontend.Avalonia/XGrid.Frontend.Avalonia.csproj" \
    "${publish_args[@]}" -o "$output"
echo "staging CLI $rid"
dotnet publish "$repo_root/src/XGrid.Cli/XGrid.Cli.csproj" \
    "${publish_args[@]}" -o "$cli_stage"

find "$output" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
cp "$cli_stage/XGrid.Cli" "$output/XGrid.Cli"
cp "$repo_root/LICENSE" "$repo_root/COPYING" "$repo_root/THIRD_PARTY_NOTICES.md" \
    "$repo_root/README.md" "$output/"
cp -R "$repo_root/licenses" "$output/licenses"
notes="$repo_root/docs/release-notes/v$version.md"
if [ -f "$notes" ]; then
    cp "$notes" "$output/RELEASE-NOTES.md"
fi
printf '%s' "$version" > "$output/VERSION"

mkdir -p "$output/core/xgrid"
cp "$core/XGridCore" "$output/core/xgrid/XGridCore"
cp "$core/xgrid-core.json" "$output/core/xgrid/xgrid-core.json"
if [ -f "$core/LICENSE.txt" ]; then
    cp "$core/LICENSE.txt" "$output/core/xgrid/LICENSE.txt"
fi
if [ -d "$core/presets" ]; then
    rm -rf "$output/core/xgrid/presets"
    cp -R "$core/presets" "$output/core/xgrid/presets"
fi
for library in "$core"/librashader.*; do
    if [ -f "$library" ]; then
        cp "$library" "$output/core/xgrid/$(basename "$library")"
    fi
done
chmod 0755 "$output/XGrid" "$output/XGrid.Cli" "$output/core/xgrid/XGridCore"

if [ -d "$core/xgrid2" ]; then
    case "$rid" in
        linux-*) core2_library=librashader.so ;;
        *) core2_library=librashader.dylib ;;
    esac
    for required in XGridCore2 xgrid-core.json COPYING LICENSE \
        "$core2_library" shaders/stock.slang; do
        if [ ! -f "$core/xgrid2/$required" ]; then
            echo "the $rid Core2 directory at $core/xgrid2 is missing $required" >&2
            exit 1
        fi
    done
    mkdir -p "$output/core/xgrid2"
    cp -R "$core/xgrid2/." "$output/core/xgrid2/"
    chmod 0755 "$output/core/xgrid2/XGridCore2"
    echo "staged optional Core2 ($rid)"
fi

if [ "$rid" = "osx-arm64" ]; then
    echo "bundling macOS runtime dylibs"
    bash "$repo_root/scripts/bundle-macos-dylibs.sh" \
        --binary "$output/core/xgrid/XGridCore" \
        --libs-dir "$output/core/xgrid/libs" \
        --search "$core"
fi

printf 'staged: %s (%s core, %s)\n' "$output" "$rid" "$version"
