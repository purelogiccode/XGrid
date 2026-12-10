#!/usr/bin/env python3
"""Check that the portable core does not include a host platform SDK.

``core/hw`` and ``core/system`` are compiled on every host. A direct
``<windows.h>``, X11, Cocoa or SDL include in one of those trees makes the
source depend on one host SDK and bypasses the host boundary the roadmap calls
for. Platform code belongs behind a host interface instead.

Existing leaks are listed in ``host-include-baseline.json``. The check fails on
a new include and on a baseline entry that no longer exists, so the list can
only shrink. No third-party Python packages are required.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCAN_DIRS = ("core/hw", "core/system")
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".inc"}
BASELINE_VERSION = 1

# A host SDK include is matched by the path inside the angle brackets or
# quotes. SDL.h and the SDL/SDL2/SDL3 directories cover both the current SDL3
# tree and older includes that may still appear in vendored code.
PLATFORM_INCLUDES = (
    ("windows.h", re.compile(r"^windows\.h$", re.IGNORECASE)),
    ("X11", re.compile(r"^X11/", re.IGNORECASE)),
    ("Cocoa", re.compile(r"^Cocoa/", re.IGNORECASE)),
    ("SDL", re.compile(r"^SDL(?:2|3)?/", re.IGNORECASE)),
    ("SDL.h", re.compile(r"^SDL\.h$", re.IGNORECASE)),
)

INCLUDE_RE = re.compile(
    r'^[ \t]*#[ \t]*include[ \t]*[<"]([^>"]+)[>"]', re.MULTILINE
)
BLOCK_COMMENT_RE = re.compile(r"/\*.*?\*/", re.DOTALL)
LINE_COMMENT_RE = re.compile(r"//[^\n]*")


class Finding:
    """One platform include found in a scanned source file."""

    def __init__(self, path: str, include: str, line: int) -> None:
        self.path = path
        self.include = include
        self.line = line

    def key(self) -> tuple[str, str]:
        return (self.path.lower(), self.include.lower())

    def __str__(self) -> str:
        return f"{self.path}:{self.line} <{self.include}>"


def blank_comment(match: re.Match[str]) -> str:
    """Blank a comment without moving the lines or offsets around it."""
    return "".join(
        "\n" if character == "\n" else " " for character in match.group(0)
    )


def strip_comments(text: str) -> str:
    """Blank C comments while preserving line breaks and include offsets."""
    text = BLOCK_COMMENT_RE.sub(blank_comment, text)
    return LINE_COMMENT_RE.sub(blank_comment, text)


def platform_include(include: str) -> bool:
    """Return whether an include path names a host platform SDK."""
    return any(pattern.search(include) for _, pattern in PLATFORM_INCLUDES)


def iter_includes(text: str):
    """Yield (line, include path) for every include directive in source text."""
    clean = strip_comments(text)
    for match in INCLUDE_RE.finditer(clean):
        line = clean.count("\n", 0, match.start()) + 1
        yield line, match.group(1)


def scan(root: Path) -> tuple[list[Finding], int]:
    """Scan the portable core trees and return findings and the file count."""
    findings: list[Finding] = []
    files = 0
    for relative in SCAN_DIRS:
        base = root / relative
        if not base.is_dir():
            raise FileNotFoundError(f"missing scan directory: {base}")
        for path in sorted(base.rglob("*")):
            if not path.is_file() or path.suffix.lower() not in SOURCE_SUFFIXES:
                continue
            files += 1
            text = path.read_text(encoding="utf-8-sig", errors="replace")
            for line, include in iter_includes(text):
                if platform_include(include):
                    findings.append(
                        Finding(path.relative_to(root).as_posix(), include, line)
                    )
    return findings, files


def load_baseline(path: Path) -> dict[tuple[str, str], dict]:
    """Load the recorded exceptions keyed by path and include name."""
    if not path.is_file():
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError) as error:
        raise ValueError(f"cannot read {path}: {error}") from error

    if not isinstance(data, dict):
        raise ValueError(f"{path}: the baseline must be a JSON object")
    if data.get("version") != BASELINE_VERSION:
        raise ValueError(f"{path}: version must be {BASELINE_VERSION}")
    entries = data.get("entries")
    if not isinstance(entries, list):
        raise ValueError(f"{path}: entries must be a list")

    result: dict[tuple[str, str], dict] = {}
    for entry in entries:
        if (
            not isinstance(entry, dict)
            or not isinstance(entry.get("path"), str)
            or not isinstance(entry.get("include"), str)
        ):
            raise ValueError(f"{path}: every entry needs a path and an include")
        key = (entry["path"].lower(), entry["include"].lower())
        if key in result:
            raise ValueError(
                f"{path}: duplicate entry for "
                f"{entry['path']} <{entry['include']}>"
            )
        result[key] = entry
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--root",
        type=Path,
        default=ROOT,
        help="repository root to scan (defaults to the checkout)",
    )
    parser.add_argument(
        "--baseline",
        type=Path,
        default=None,
        help="baseline JSON file (defaults to the checkout's gate baseline)",
    )
    args = parser.parse_args(argv)

    root = args.root.resolve()
    baseline_path = (
        args.baseline.resolve()
        if args.baseline is not None
        else root / ".github" / "scripts" / "host-include-baseline.json"
    )

    try:
        findings, files = scan(root)
        baseline = load_baseline(baseline_path)
    except (OSError, ValueError) as error:
        print(f"host include check: {error}", file=sys.stderr)
        return 2

    new_findings = [finding for finding in findings if finding.key() not in baseline]
    current_keys = {finding.key() for finding in findings}
    stale = [entry for key, entry in baseline.items() if key not in current_keys]

    print("Host include boundary check")
    print(f"  scan: {', '.join(SCAN_DIRS)}")
    print(f"  files: {files}")
    print(f"  baseline: {len(baseline)} recorded exception(s)")
    print(f"  allowed includes: {', '.join(name for name, _ in PLATFORM_INCLUDES)}")

    for finding in new_findings:
        print(f"  new platform include: {finding}")
    for entry in stale:
        print(
            "  stale baseline entry: "
            f"{entry['path']} <{entry['include']}> (remove it from {baseline_path.name})"
        )

    if new_findings or stale:
        new_label = "include" if len(new_findings) == 1 else "includes"
        stale_label = "entry" if len(stale) == 1 else "entries"
        print(
            f"FAILED: {len(new_findings)} new {new_label}, "
            f"{len(stale)} stale baseline {stale_label}"
        )
        return 1

    print(
        f"OK: no new platform includes; "
        f"{len(baseline)} recorded exception(s) remain"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
