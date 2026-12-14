#!/usr/bin/env bash
# Generate a coverage report for the XGrid native unit tests.
#
# Build a coverage tree first:
#   bash scripts/build-native-xemu.sh --coverage
#
# Then run:
#   bash scripts/native-coverage.sh
#
# The report covers core/xgrid-core (excluding vendored third-party code) and
# is written to wt-data/native-coverage/coverage.txt. Line coverage is gated at
# 48% by default; override it with XGRID_NATIVE_COVERAGE_FLOOR.

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
build=${XGRID_NATIVE_BUILD:-$root/core/build}
out=${XGRID_COVERAGE_DIR:-$root/wt-data/native-coverage}
timeout_multiplier=${XGRID_TEST_TIMEOUT_MULTIPLIER:-3}
coverage_floor=${XGRID_NATIVE_COVERAGE_FLOOR:-48}

if [ ! -f "$build/build.ninja" ]; then
    echo "missing native build at $build; run scripts/build-native-xemu.sh --coverage first" >&2
    exit 1
fi
if ! command -v gcov >/dev/null 2>&1; then
    echo "missing gcov" >&2
    exit 1
fi
if [ -x "$build/pyvenv/bin/meson" ]; then
    meson="$build/pyvenv/bin/meson"
elif command -v meson >/dev/null 2>&1; then
    meson=meson
else
    echo "missing meson" >&2
    exit 1
fi

mkdir -p "$out"

# Drop stale counters so the report describes this run only.
find "$build" -name '*.gcda' -delete

available=$("$meson" test -C "$build" --list | sed -e 's/^.* \/ //' -e 's/^.*://')
selected=()
for name in $available; do
    case "$name" in
        test-xgrid-*) selected+=("$name") ;;
    esac
done
if [ ${#selected[@]} -eq 0 ]; then
    echo "no XGrid unit tests are configured in $build" >&2
    exit 1
fi

"$meson" test -C "$build" --print-errorlogs \
    --timeout-multiplier "$timeout_multiplier" "${selected[@]}"

if command -v gcovr >/dev/null 2>&1; then
    gcovr=(gcovr)
elif [ -d "$root/wt-data/gcovr" ]; then
    gcovr=(env "PYTHONPATH=$root/wt-data/gcovr${PYTHONPATH:+:$PYTHONPATH}" python3 -m gcovr)
else
    echo "missing gcovr; install it with:" >&2
    echo "  python3 -m pip install --target wt-data/gcovr gcovr" >&2
    exit 1
fi

"${gcovr[@]}" \
    --root "$root/core" \
    --gcov-object-directory "$build" \
    --filter "$root/core/xgrid-core/" \
    --exclude "$root/core/xgrid-core/thirdparty/" \
    --gcov-ignore-errors=source_not_found \
    --gcov-ignore-errors=no_working_dir_found \
    --fail-under-line "$coverage_floor" \
    --txt --output "$out/coverage.txt" \
    --print-summary

echo "coverage floor: $coverage_floor% lines"
echo "coverage report: $out/coverage.txt"
