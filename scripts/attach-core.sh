#!/usr/bin/env bash
#
# Attach a debugger to a running XGrid core and print every thread's backtrace.
#
# XGrid runs the emulator in a separate process. When a POSIX core hangs or
# misbehaves, attach without killing it, collect the thread stacks, then detach
# so the process can continue.
#
# Usage:
#   bash scripts/attach-core.sh                  # newest process named XGridCore
#   bash scripts/attach-core.sh --pid 1234
#   bash scripts/attach-core.sh --tool lldb --full
#
# The core runs as the same user. Linux ptrace_scope may need to allow the
# attach; see docs/guides/diagnostics.md.

set -euo pipefail

pid=""
tool="${XGRID_DEBUGGER:-}"
full=0

usage() {
    cat <<'EOF'
Usage: bash scripts/attach-core.sh [--pid PID] [--tool gdb|lldb] [--full]

Attach to a running XGrid core, print all thread backtraces and detach.
Without --pid, the newest process named XGridCore is used.
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --pid)
            if [ "$#" -lt 2 ]; then
                echo "attach-core: --pid needs a value" >&2
                exit 2
            fi
            pid="$2"
            shift 2
            ;;
        --tool)
            if [ "$#" -lt 2 ]; then
                echo "attach-core: --tool needs a value" >&2
                exit 2
            fi
            tool="$2"
            shift 2
            ;;
        --full)
            full=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "attach-core: unknown option '$1'" >&2
            usage >&2
            exit 2
            ;;
    esac
done

if [ -z "$pid" ]; then
    if command -v pgrep >/dev/null 2>&1; then
        pid="$(pgrep -n -x XGridCore 2>/dev/null || true)"
    fi
    if [ -z "$pid" ]; then
        echo "attach-core: no running XGridCore found; pass --pid." >&2
        exit 1
    fi
fi

if ! kill -0 "$pid" 2>/dev/null; then
    echo "attach-core: PID $pid is not running." >&2
    exit 1
fi

if [ -z "$tool" ]; then
    if command -v gdb >/dev/null 2>&1; then
        tool="gdb"
    elif command -v lldb >/dev/null 2>&1; then
        tool="lldb"
    else
        echo "attach-core: install gdb or lldb, or pass --tool." >&2
        exit 1
    fi
fi

case "$(basename "$tool")" in
    gdb)
        backtrace="thread apply all bt"
        if [ "$full" -eq 1 ]; then
            backtrace="thread apply all bt full"
        fi
        exec "$tool" -q -batch \
            -ex "set pagination off" \
            -ex "$backtrace" \
            -ex "detach" \
            -ex "quit" \
            -p "$pid"
        ;;
    lldb)
        backtrace="thread backtrace all"
        if [ "$full" -eq 1 ]; then
            backtrace="thread backtrace all -e true"
        fi
        exec "$tool" -b \
            -o "$backtrace" \
            -o "process detach" \
            -o "quit" \
            -p "$pid"
        ;;
    *)
        echo "attach-core: unsupported debugger '$tool' (use gdb or lldb)." >&2
        exit 2
        ;;
esac
