#!/usr/bin/env python3
"""Fail on a first-party warning in the native build log.

Vendored code and downloaded Meson subprojects keep their upstream warnings.
Warnings in the XGrid-owned core and in the modified host UI are regressions,
so this check scans the compiler log and reports only those paths.

The Windows and Linux native jobs write the log next to the build and run this
script after the build.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_LOG = ROOT / "wt-data" / "xemu-build.log"

# A warning line looks like:
#   ../xgrid-core/command/xgrid-command.c:123:9: warning: ...
#   D:/repo/core/ui/xemu.c:456:5: warning: ...
WARNING_RE = re.compile(
    r"^(?P<path>.+?):(?P<line>\d+):(?:\d+:)?\s+warning:\s+(?P<message>.*)$"
)
FIRST_PARTY_PREFIXES = (
    "xgrid-core/",
    "ui/xemu",
)
EXCLUDED_PARTS = (
    "thirdparty/",
    "subprojects/",
)


def normalize(path: str) -> str:
    """Return a tree-relative path with forward slashes."""
    value = path.strip().replace("\\", "/")
    # MSYS2 and Meson emit paths relative to the build directory.
    while value.startswith("../"):
        value = value[3:]
    if ":" in value[:3]:
        value = value.split(":", 1)[1].lstrip("/")
    # Strip only a real core/ path component; xgrid-core/ is first-party code
    # itself and must keep its prefix.
    if value.startswith("core/"):
        value = value[len("core/"):]
    elif "/core/" in value:
        value = value.split("/core/", 1)[1]
    return value


def first_party(path: str) -> bool:
    value = normalize(path)
    if any(part in value for part in EXCLUDED_PARTS):
        return False
    return any(value.startswith(prefix) for prefix in FIRST_PARTY_PREFIXES)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--log",
        type=Path,
        default=DEFAULT_LOG,
        help="compiler log (default: wt-data/xemu-build.log)",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        help="print a machine-readable report",
    )
    parser.add_argument(
        "--allow-missing",
        action="store_true",
        help="skip instead of failing when the compiler log is absent",
    )
    args = parser.parse_args()

    if not args.log.is_file():
        if args.allow_missing:
            print(f"WARNING CHECK SKIPPED: no compiler log at {args.log}")
            return 0
        print(f"WARNING CHECK FAILED: no compiler log at {args.log}")
        return 2

    findings = []
    for raw in args.log.read_text(encoding="utf-8", errors="replace").splitlines():
        match = WARNING_RE.match(raw.strip())
        if not match or not first_party(match.group("path")):
            continue
        findings.append(
            {
                "path": normalize(match.group("path")),
                "line": int(match.group("line")),
                "message": match.group("message"),
            }
        )

    if args.json:
        import json

        print(json.dumps({"log": str(args.log), "warnings": findings}, indent=2))
    else:
        print("Native first-party warning check")
        print(f"  log: {args.log}")
        if findings:
            print(f"FAIL: {len(findings)} first-party warning(s)")
            for item in findings:
                print(f"  {item['path']}:{item['line']}: {item['message']}")
        else:
            print("OK: no first-party warnings")

    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
