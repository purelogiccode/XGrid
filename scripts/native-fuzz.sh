#!/usr/bin/env bash
# Run the long parser fuzz pass against an existing native build.
#
# The same tests run a short pass in scripts/native-test.*. This script is the
# nightly/manual long pass: 20,000 mutated media images and 2,000 mutated
# containers per target by default. A crash leaves the current input in the
# system temp folder; see docs/development/fuzzing.md.
#
# Usage:
#   bash scripts/native-fuzz.sh
#   XGRID_FUZZ_ITERATIONS=100000 XGRID_FUZZ_BLOCK_SEED=0x1234 \
#       bash scripts/native-fuzz.sh

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
build=${XGRID_NATIVE_BUILD:-$root/core/build}
media_iterations=${XGRID_FUZZ_ITERATIONS:-20000}
container_iterations=${XGRID_FUZZ_BLOCK_ITERATIONS:-2000}

if [ ! -f "$build/build.ninja" ]; then
    echo "missing native build at $build; run scripts/build-native-xemu.sh first" >&2
    exit 1
fi

media="$build/tests/unit/test-xgrid-fuzz"
containers="$build/tests/unit/test-xgrid-fuzz-block"
if [ ! -x "$media" ] || [ ! -x "$containers" ]; then
    echo "the fuzz tests are not built under $build; run scripts/build-native-xemu.sh first" >&2
    exit 1
fi

XGRID_FUZZ_ITERATIONS=$media_iterations "$media" --tap -k
XGRID_FUZZ_BLOCK_ITERATIONS=$container_iterations "$containers" --tap -k
