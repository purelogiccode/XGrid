#!/usr/bin/env bash
# Native-core compatibility check for macOS Apple Silicon.
#
# Launches the packaged shell and the standalone core, boots a disc, captures
# the core window with screencapture, and optionally probes input and save
# states.
#
# Usage:
#   bash scripts/compat-core-check-macos.sh \
#     --bundle /path/to/bundle --firmware /path/to/firmware \
#     --hdd /path/to/hdd.qcow2 --disc /path/to/game.chd \
#     --name "Game Name" --out /path/to/results --seconds 25 \
#     [--input-keys START,A] [--save-state]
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
        -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
        *) echo "unknown option: $1" >&2; exit 2 ;;
    esac
done

if [ -z "$bundle" ] || [ -z "$firmware" ] || [ -z "$hdd" ] || [ -z "$disc" ] || [ -z "$name" ] || [ -z "$out" ]; then
    echo "--bundle, --firmware, --hdd, --disc, --name and --out are required" >&2
    exit 2
fi
for tool in screencapture osascript python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "missing required tool: $tool" >&2
        exit 1
    fi
done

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
        if grep -qs "$pattern" "$work/stderr.txt" "$work/data/xemu/xgrid.log" "$work"/logs/xgrid-*.log 2>/dev/null; then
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
    kill "$shell_pid" 2>/dev/null || true
    wait "$shell_pid" 2>/dev/null || true
    pkill -x XGridCore 2>/dev/null || true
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

sleep "$seconds"

region=$(osascript <<'APPLESCRIPT' 2>/dev/null || true
tell application "System Events"
    tell process "XGridCore"
        set p to position of window 1
        set s to size of window 1
        return (item 1 of p as text) & "," & (item 2 of p as text) & "," & (item 1 of s as text) & "," & (item 2 of s as text)
    end tell
end tell
APPLESCRIPT
)
if [ -n "$region" ]; then
    screencapture -x -R"$region" "$work/boot.png"
else
    screencapture -x "$work/boot.png"
fi

stats=$(python3 "$(dirname "$0")/frame-diff.py" "$work/boot.png" 2>/dev/null || true)
colours=$(printf '%s' "$stats" | sed -n 's/.*colours=\([0-9]*\).*/\1/p')
black=$(printf '%s' "$stats" | sed -n 's/.*blackPct=\([0-9.]*\).*/\1/p')
[ -n "$colours" ] || colours=0
[ -n "$black" ] || black=100

input=not-run
if [ -n "$input_keys" ]; then
    cp "$work/boot.png" "$work/input-before.png"
    osascript -e 'tell application "System Events" to key code 36' >/dev/null 2>&1 || true
    sleep 0.3
    osascript -e 'tell application "System Events" to keystroke "a"' >/dev/null 2>&1 || true
    sleep 3
    if [ -n "$region" ]; then
        screencapture -x -R"$region" "$work/input-after.png"
    else
        screencapture -x "$work/input-after.png"
    fi
    if cmp -s "$work/input-before.png" "$work/input-after.png"; then
        input=unchanged
    else
        input=changed
    fi
fi

save_result=not-run
if [ -n "$save_state" ]; then
    save_result=fail
    osascript -e 'tell application "System Events" to tell process "XGrid" to set frontmost to true' >/dev/null 2>&1 || true
    sleep 0.5
    osascript -e 'tell application "System Events" to key code 97' >/dev/null 2>&1 || true
    if wait_log 'save state Save slot 1: ok' 180; then
        # The core finishes writing the snapshot just after the log line; a
        # load sent too early is refused as "still working". Retry until the
        # shell accepts it instead of assuming a fixed delay.
        accepted=0
        for _ in $(seq 1 15); do
            osascript -e 'tell application "System Events" to key code 98' >/dev/null 2>&1 || true
            if wait_log 'save state Load slot 1: ok' 3; then
                accepted=1
                break
            fi
            sleep 0.5
        done
        if [ "$accepted" -eq 1 ]; then
            save_result=pass
        fi
    fi
fi

result=pass
if [ "$colours" -lt 200 ] || [ "$save_result" = fail ]; then
    result=fail
fi

python3 - "$work/result.json" "$name" "$disc" "$colours" "$black" "$input" "$save_result" "$result" <<'PY'
import json
import sys
path, name, disc, colours, black, input_state, save_state_result, result = sys.argv[1:]
with open(path, "w", encoding="utf-8") as handle:
    json.dump({
        "title": name,
        "disc": disc,
        "platform": "macos",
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
