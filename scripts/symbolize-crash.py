#!/usr/bin/env python3
"""Symbolize an XGrid POSIX crash backtrace against its core binary.

The core writes a summary with ``backtrace_symbols_fd`` lines such as::

    ./XGridCore(+0x1a2b3) [0x55f0...]
    ./XGridCore(some_helper+0x42) [0x55f0...]
    /lib/x86_64-linux-gnu/libc.so.6(+0x2a1ca) [0x7f...]

The module-relative ``+0x...`` offset is enough for ``addr2line`` even when
ASLR changed the runtime address. This script extracts the XGridCore frames,
resolves them with ``addr2line -f -C`` and prints the annotated backtrace. It
is a host-side tool: the signal handler itself never spawns a symbolizer.

Usage:
    python scripts/symbolize-crash.py dumps/xgrid-crash-*.txt
    python scripts/symbolize-crash.py --core xemu/dist/XGridCore report.txt
    python scripts/symbolize-crash.py --tool llvm-symbolizer report.txt
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys

FRAME_RE = re.compile(
    r"^(?P<module>.*?)\((?P<symbol>.*?)\)\s+\[(?P<address>0x[0-9a-fA-F]+)\]\s*$"
)
OFFSET_RE = re.compile(r"\+0x(?P<offset>[0-9a-fA-F]+)\s*$")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Symbolize an XGrid POSIX crash report with addr2line."
    )
    parser.add_argument("report", help="crash summary text file")
    parser.add_argument(
        "--core",
        default="xemu/dist/XGridCore",
        help="core binary used to produce the report (default: %(default)s)",
    )
    parser.add_argument(
        "--tool",
        default="addr2line",
        help="symbolizer executable (default: %(default)s)",
    )
    parser.add_argument(
        "--output",
        help="write the annotated report here instead of stdout",
    )
    return parser.parse_args()


def selected_tool(name: str) -> str:
    found = shutil.which(name)
    if found:
        return found
    if os.path.isfile(name):
        return name
    raise SystemExit(f"symbolizer not found: {name}")


def core_matches(module: str, core_name: str) -> bool:
    base = os.path.basename(module.strip())
    return base == core_name or base == os.path.splitext(core_name)[0]


def main() -> int:
    args = parse_args()
    try:
        with open(args.report, "r", encoding="utf-8", errors="replace") as report:
            lines = report.read().splitlines()
    except OSError as error:
        raise SystemExit(f"cannot read report: {error}")

    core_path = os.path.abspath(args.core)
    if not os.path.isfile(core_path):
        raise SystemExit(f"core binary not found: {core_path}")
    tool = selected_tool(args.tool)
    core_name = os.path.basename(core_path)

    frames: list[tuple[int, int, str]] = []
    offsets: list[str] = []
    for index, line in enumerate(lines):
        match = FRAME_RE.match(line)
        if not match or not core_matches(match.group("module"), core_name):
            continue
        offset = OFFSET_RE.search(match.group("symbol"))
        if not offset:
            continue
        value = offset.group("offset")
        frames.append((index, len(offsets), line))
        offsets.append("0x" + value)

    if not frames:
        print(
            f"No {core_name} frames with a module offset were found in {args.report}.",
            file=sys.stderr,
        )
        return 1

    command = [tool, "-e", core_path, "-f", "-C", *offsets]
    try:
        result = subprocess.run(
            command,
            check=False,
            capture_output=True,
            text=True,
        )
    except OSError as error:
        raise SystemExit(f"cannot run {tool}: {error}")

    if result.returncode != 0:
        detail = result.stderr.strip() or result.stdout.strip()
        raise SystemExit(f"{tool} failed ({result.returncode}): {detail}")

    resolved = result.stdout.splitlines()
    if len(resolved) < len(offsets) * 2:
        raise SystemExit(
            f"{tool} returned {len(resolved)} lines for {len(offsets)} addresses"
        )

    annotations: dict[int, str] = {}
    for _, slot, _line in frames:
        function = resolved[slot * 2].strip()
        location = resolved[slot * 2 + 1].strip()
        annotations[frames[slot][0]] = (
            f"{function} at {location}" if location and location != "??:0" else function
        )

    output: list[str] = []
    for index, line in enumerate(lines):
        output.append(line)
        if index in annotations:
            output.append("    -> " + annotations[index])

    text = "\n".join(output) + "\n"
    if args.output:
        try:
            with open(args.output, "w", encoding="utf-8", newline="\n") as handle:
                handle.write(text)
        except OSError as error:
            raise SystemExit(f"cannot write {args.output}: {error}")
        print(f"wrote {args.output}")
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
