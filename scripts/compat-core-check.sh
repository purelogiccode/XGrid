#!/usr/bin/env bash
# Native-core compatibility check for Linux X11/Xvfb.
#
# Launches the packaged shell and the standalone core, boots a disc, captures
# the core's own window with ImageMagick, and optionally probes input. The
# shell and the core are separate processes on Linux, so the capture targets
# the core window, not the shell.
#
# Usage:
#   bash scripts/compat-core-check.sh \
#     --bundle /path/to/xgrid-bundle --firmware /path/to/firmware \
#     --hdd /path/to/hdd.qcow2 --disc /path/to/game.chd \
#     --name "Game Name" --out /path/to/results --seconds 25
#
# Set DISPLAY to an existing X11 display, or leave it empty to run under Xvfb.
set -euo pipefail

bundle=''
firmware=''
hdd=''
disc=''
name=''
out=''
seconds=25
input_keys=''
save_state=''
display=${DISPLAY:-}

while [ $# -gt 0 ]; do
    case "$1" in
        --bundle) bundle=${2:-}; shift 2 ;;
        --firmware) firmware=${2:-}; shift 2 ;;
        --hdd) hdd=${2:-}; shift 2 ;;
        --disc) disc=${2:-}; shift 2 ;;
        --name) name=${2:-}; shift 2 ;;
        --out) out=${2:-}; shift 2 ;;
        --seconds) seconds=${2:-}; shift 2 ;;
        --input-keys) input_keys=${2:-}; shift 2 ;;
        --save-state) save_state=1; shift ;;
        --display) display=${2:-}; shift 2 ;;
        -h|--help) sed -n '2,18p' "$0"; exit 0 ;;
        *) echo "unknown option: $1" >&2; exit 2 ;;
    esac
done

if [ -z "$bundle" ] || [ -z "$firmware" ] || [ -z "$hdd" ] || [ -z "$disc" ] || [ -z "$name" ] || [ -z "$out" ]; then
    echo "--bundle, --firmware, --hdd, --disc, --name and --out are required" >&2
    exit 2
fi
if [ ! -x "$bundle/XGrid" ] || [ ! -x "$bundle/core/xgrid/XGridCore" ]; then
    echo "missing the shell or core under $bundle" >&2
    exit 2
fi
for tool in xdotool import python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done

if [ -z "$display" ]; then
    if ! command -v Xvfb >/dev/null 2>&1; then
        echo "DISPLAY is empty and Xvfb is not installed" >&2
        exit 1
    fi
    display=:99
    Xvfb "$display" -screen 0 1280x960x24 >/dev/null 2>&1 &
    xvfb_pid=$!
    trap 'kill "$xvfb_pid" 2>/dev/null || true' EXIT
    sleep 1
fi
export DISPLAY="$display"

slug=$(printf '%s' "$name" | tr -c 'A-Za-z0-9._-' '_' | sed 's/^_*//; s/_*$//')
[ -n "$slug" ] || slug=title
work="$out/$slug"
rm -rf "$work"
mkdir -p "$work/data" "$work/logs"

export XGRID_FRONTEND_DATA_DIR="$work/data"
export XGRID_LOG_DIRECTORY="$work/logs"
export XGRID_FRONTEND_TRACE=1
export XGRID_DISABLE_BUG_REPORTS=1
export XGRID_DISABLE_STATISTICS=1
export XGRID_DISABLE_UPDATE_CHECKS=1

wait_log() {
    local pattern=$1
    local deadline=$((SECONDS + ${2:-60}))
    while [ "$SECONDS" -lt "$deadline" ]; do
        if grep -qs "$pattern" "$work"/logs/xgrid-*.log 2>/dev/null; then
            return 0
        fi
        sleep 0.25
    done
    return 1
}

"$bundle/XGrid" --autostart \
    --data-dir "$work/data" \
    --core "$bundle/core/xgrid/XGridCore" \
    --bios "$firmware/Complex_4627.bin" \
    --mcpx "$firmware/mcpx_1.0.bin" \
    --eeprom "$firmware/eeprom.bin" \
    --hdd "$hdd" \
    --disc "$disc" \
    --renderer OPENGL \
    >"$work/stdout.txt" 2>"$work/stderr.txt" &
shell_pid=$!

cleanup() {
    kill -TERM "$shell_pid" 2>/dev/null || true
    wait "$shell_pid" 2>/dev/null || true
    pkill -TERM -x XGridCore 2>/dev/null || true
    sleep 2
    pkill -KILL -x XGridCore 2>/dev/null || true
}
trap cleanup EXIT

ready=0
for _ in $(seq 1 240); do
    if grep -q 'xgrid-core: machine ready' "$work/stderr.txt" "$work/data/xemu/xgrid.log" 2>/dev/null; then
        ready=1
        break
    fi
    sleep 0.25
done
if [ "$ready" -ne 1 ]; then
    echo "the core never reached machine ready" >&2
    exit 1
fi

window=''
for _ in $(seq 1 120); do
    window=$(xdotool search --name 'XGridCore' 2>/dev/null | tail -n 1 || true)
    [ -n "$window" ] && break
    sleep 0.25
done
if [ -z "$window" ]; then
    echo "the core window was not found" >&2
    exit 1
fi

sleep "$seconds"
import -window "$window" "$work/boot.png" 2>/dev/null
if [ ! -f "$work/boot.png" ]; then
    echo "the screen capture failed" >&2
    exit 1
fi

stats=$(python3 "$(dirname "$0")/frame-diff.py" "$work/boot.png" 2>/dev/null || true)
colours=$(printf '%s' "$stats" | sed -n 's/.*colours=\([0-9]*\).*/\1/p')
black=$(printf '%s' "$stats" | sed -n 's/.*blackPct=\([0-9.]*\).*/\1/p')
[ -n "$colours" ] || colours=0
[ -n "$black" ] || black=100

input=not-run
if [ -n "$input_keys" ]; then
    import -window "$window" "$work/input-before.png" 2>/dev/null
    IFS=',' read -ra keys <<< "$input_keys"
    for key in "${keys[@]}"; do
        xdotool key --window "$window" "$key" 2>/dev/null || true
        sleep 0.25
    done
    sleep 3
    import -window "$window" "$work/input-after.png" 2>/dev/null
    if cmp -s "$work/input-before.png" "$work/input-after.png"; then
        input=unchanged
    else
        input=changed
    fi
fi

save_state_result=not-run
if [ -n "$save_state" ]; then
    save_state_result=fail
    shell_window=$(xdotool search --pid "$shell_pid" 2>/dev/null | tail -n 1 || true)
    if [ -n "$shell_window" ]; then
        xdotool key --window "$shell_window" F6 2>/dev/null || true
        if wait_log 'Saved state to slot 1.' 180; then
            # The core finishes writing the snapshot just after the log line;
            # a load sent too early is refused as "still working". Retry until
            # the shell accepts it instead of assuming a fixed delay.
            accepted=0
            for _ in $(seq 1 15); do
                xdotool key --window "$shell_window" F7 2>/dev/null || true
                if wait_log 'Loaded state from slot 1.' 3; then
                    accepted=1
                    break
                fi
                sleep 0.5
            done
            if [ "$accepted" -eq 1 ]; then
                save_state_result=pass
            fi
        fi
    fi
fi

result=pass
if [ "$colours" -lt 200 ] || [ "$save_state_result" = fail ]; then
    result=fail
fi

python3 - "$work/result.json" "$name" "$disc" "$colours" "$black" "$input" "$save_state_result" "$result" <<'PY'
import json
import sys
path, name, disc, colours, black, input_state, save_state_result, result = sys.argv[1:]
with open(path, "w", encoding="utf-8") as handle:
    json.dump({
        "title": name,
        "disc": disc,
        "platform": "linux",
        "result": result,
        "boot": True,
        "rendered": int(colours) >= 200,
        "colours": int(colours),
        "blackPercent": float(black),
        "input": input_state,
        "saveState": save_state_result,
    }, handle, indent=2)
PY

cat "$work/result.json"
[ "$result" = pass ]
