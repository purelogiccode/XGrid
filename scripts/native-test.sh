#!/usr/bin/env bash
# Run the XGrid native unit and Xbox tests against an existing build tree.
#
# The build itself is scripts/build-native-xemu.sh. This script is shared by
# the Linux CI job and local development so the test list is defined once.
#
# Usage:
#   bash scripts/native-test.sh
#   XGRID_NATIVE_BUILD=/path/to/xemu/build bash scripts/native-test.sh

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
build=${XGRID_NATIVE_BUILD:-$root/xemu/build}
if [ ! -f "$build/build.ninja" ]; then
    echo "missing native build at $build; run scripts/build-native-xemu.sh first" >&2
    exit 1
fi
if ! command -v meson >/dev/null 2>&1; then
    echo "missing meson; install it with 'pip install meson>=1.5'" >&2
    exit 1
fi

tests=(
    test-xgrid-command
    test-xgrid-context
    test-xgrid-events
    test-xgrid-mailbox
    test-xgrid-frame
    test-xgrid-host-input
    test-xgrid-lifecycle
    test-xgrid-settings
    test-xgrid-media
    test-xgrid-shaders
)

meson test -C "$build" --print-errorlogs "${tests[@]}"
meson test -C "$build" --print-errorlogs --suite xbox
