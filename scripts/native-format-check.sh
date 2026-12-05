#!/usr/bin/env bash
# Check that new native files are clang-formatted.
#
# The baseline lists the files that predate the gate. They are accepted as-is;
# new files under xemu/xgrid-core (excluding thirdparty) and new ui/xemu* files
# must be clang-format clean. Reformat a baseline file and remove it from the
# list to tighten the gate.
#
# Usage:
#   bash scripts/native-format-check.sh
#   XGRID_CLANG_FORMAT=/path/to/clang-format bash scripts/native-format-check.sh
#   bash scripts/native-format-check.sh --write   # accept the current file set

set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
baseline=${XGRID_CLANG_FORMAT_BASELINE:-$root/.github/scripts/clang-format-baseline.txt}
write=0
for arg in "$@"; do
    case "$arg" in
        --write) write=1 ;;
        *)
            echo "unknown option: $arg" >&2
            exit 2
            ;;
    esac
done

files=()
while IFS= read -r -d '' path; do
    relative=${path#"$root/"}
    case "$relative" in
        xemu/xgrid-core/thirdparty/*) continue ;;
    esac
    files+=("$relative")
done < <(find "$root/xemu/xgrid-core" -type f \( -name '*.c' -o -name '*.h' \) -print0)
while IFS= read -r -d '' path; do
    files+=("${path#"$root/"}")
done < <(find "$root/xemu/ui" -maxdepth 1 -type f \
    \( -name 'xemu*.c' -o -name 'xemu*.h' -o -name 'xemu*.cc' -o -name 'xemu*.hh' \) -print0)

if [ ${#files[@]} -eq 0 ]; then
    echo "no native files found" >&2
    exit 1
fi

if [ "$write" -eq 1 ]; then
    {
        echo "# Files accepted before the clang-format gate. Format a file and remove it"
        echo "# from this list to tighten the gate. New files are checked automatically."
        echo "# Regenerate with scripts/native-format-check.sh --write after a reviewed change."
        echo
        printf '%s\n' "${files[@]}" | LC_ALL=C sort
    } > "$baseline"
    echo "clang-format baseline written to $baseline (${#files[@]} files)"
    exit 0
fi

clang_format=${XGRID_CLANG_FORMAT:-}
if [ -z "$clang_format" ]; then
    if command -v clang-format >/dev/null 2>&1; then
        clang_format=clang-format
    elif [ -x "$root/wt-data/clang-format/clang_format/data/bin/clang-format" ]; then
        clang_format="$root/wt-data/clang-format/clang_format/data/bin/clang-format"
    else
        echo "missing clang-format; install it with:" >&2
        echo "  python3 -m pip install --target wt-data/clang-format clang-format==23.1.5" >&2
        exit 1
    fi
fi

declare -A accepted=()
if [ -f "$baseline" ]; then
    while IFS= read -r line; do
        [[ -z "$line" || "$line" == \#* ]] && continue
        accepted["$line"]=1
    done < "$baseline"
fi

failed=()
for relative in "${files[@]}"; do
    if [[ -n "${accepted[$relative]:-}" ]]; then
        continue
    fi
    if ! "$clang_format" --dry-run --Werror "$root/$relative" >/dev/null 2>&1; then
        failed+=("$relative")
    fi
done

if [ ${#failed[@]} -gt 0 ]; then
    echo "new files are not clang-formatted:" >&2
    printf '  %s\n' "${failed[@]}" >&2
    echo >&2
    echo "Format them with clang-format, or accept them in the baseline with" >&2
    echo "scripts/native-format-check.sh --write in a reviewed change." >&2
    exit 1
fi

checked=$(( ${#files[@]} - ${#accepted[@]} ))
echo "clang-format OK: ${#files[@]} files, ${#accepted[@]} accepted, ${checked} checked"
