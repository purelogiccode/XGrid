#!/usr/bin/env bash
# Run the XGrid native unit and Xbox tests against an existing build tree.
#
# The build itself is scripts/build-native-xemu.sh. This script is shared by
# the Linux CI job and local development so the test list is defined once.
#
# Usage:
#   bash scripts/native-test.sh
#   XGRID_NATIVE_BUILD=/path/to/core/build bash scripts/native-test.sh

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
build=${XGRID_NATIVE_BUILD:-$root/core/build}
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
    test-xgrid-control-parse
    test-xgrid-context
    test-xgrid-diagnostics
    test-xgrid-events
    test-xgrid-graphs
    test-xgrid-stats-overlay
    test-xgrid-renderdoc
    test-xgrid-speed
    test-xgrid-snapshot
    test-xgrid-mailbox
    test-xgrid-frame
    test-xgrid-host-input
    test-xgrid-xid
    test-xgrid-lightgun
    test-xgrid-lifecycle
    test-xgrid-settings
    test-xgrid-media
    test-xgrid-folder
    test-xgrid-media-cache
    test-xgrid-decode-cache
    test-xgrid-dvd-auth
    test-xgrid-eeprom
    test-xgrid-video-timing
    test-xgrid-pvideo
    test-xgrid-p3-approx
    test-xgrid-pgraph
    test-xgrid-vk-overrides
    test-xgrid-xblc
    test-xgrid-voice-list
    test-xgrid-dsp-run
    test-xgrid-mixeng
    test-xgrid-subframe
    test-xgrid-cheats
    test-xgrid-mods
    test-xgrid-shader-cache
    test-xgrid-media-worker
    test-xgrid-fuzz
    test-xgrid-fuzz-block
    test-xgrid-shaders
    test-xgrid-record-avi
    test-xgrid-record-mp4
    test-xgrid-record-queue
)

timeout_multiplier=${XGRID_TEST_TIMEOUT_MULTIPLIER:-1}

# Optional tests, such as the MP4 recorder when x264 is absent, are not in the
# build. Select only the names Meson knows about instead of failing the gate.
# Linux Meson prints "project:suite / test-name"; Windows prints
# "suite - project:test-name". Keep only the test name in both cases.
available=$(meson test -C "$build" --list | sed -e 's/^.* \/ //' -e 's/^.*://')
selected=()
for test_name in "${tests[@]}"; do
    if printf '%s\n' "$available" | grep -qx "$test_name"; then
        selected+=("$test_name")
    fi
done
if [ ${#selected[@]} -eq 0 ]; then
    echo "none of the XGrid native tests were configured" >&2
    exit 1
fi

meson test -C "$build" --print-errorlogs --timeout-multiplier "$timeout_multiplier" "${selected[@]}"
meson test -C "$build" --print-errorlogs --timeout-multiplier "$timeout_multiplier" --suite xbox
