#!/usr/bin/env bash
# Run the scoped ThreadSanitizer gate against an existing --tsan build.
#
# The tests cover the shared input section, the input seqlock and rumble
# publication, the frame mailbox and the event ring. TSan needs the process
# address space randomization disabled on recent kernels; setarch -R does that
# for the test process without changing the host.
#
# Usage:
#   bash scripts/native-tsan-test.sh
#   XGRID_NATIVE_BUILD=/path/to/core/build bash scripts/native-tsan-test.sh

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
build=${XGRID_NATIVE_BUILD:-$root/core/build}
tests=(
    test-xgrid-context
    test-xgrid-events
    test-xgrid-host-input
    test-xgrid-mailbox
)

if [ ! -f "$build/build.ninja" ]; then
    echo "missing native build at $build; run scripts/build-native-xemu.sh --tsan first" >&2
    exit 1
fi
if ! command -v ninja >/dev/null 2>&1; then
    echo "missing ninja" >&2
    exit 1
fi

targets=()
for name in "${tests[@]}"; do
    targets+=("tests/unit/$name")
done
ninja -C "$build" "${targets[@]}"

runner=()
if command -v setarch >/dev/null 2>&1; then
    runner=(setarch "$(uname -m)" -R)
fi

export TSAN_OPTIONS=${TSAN_OPTIONS:-halt_on_error=1:print_stacktrace=1:second_deadlock_stack=1}

for name in "${tests[@]}"; do
    echo "== $name"
    "${runner[@]}" "$build/tests/unit/$name" --tap
done
