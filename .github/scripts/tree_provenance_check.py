#!/usr/bin/env python3
"""Check that every upstream edit is recorded in the XGrid patch record.

``core/xemu-patches`` is the provenance record for edits to files that exist in
the pristine 0.8.139 baseline. A file can drift silently when an edit is made
without a patch record, so this check compares the tracked tree with the
read-only baseline and requires every changed upstream file to be either:

* named in a ``core/xemu-patches/*.patch`` record, or
* under a path declared in ``scripts/xemu-owned-paths.txt``.

New XGrid-native files and download/build directories are ignored. Only files
that exist in both trees are compared, so a new file is not a violation.

The check is read-only. It never edits ``core/`` or ``References2/``.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
BASELINE = ROOT / "References2" / "xemu-0.8.139"
TRACKED = ROOT / "core"
PATCHES = TRACKED / "xemu-patches"
OWNED = ROOT / "scripts" / "xemu-owned-paths.txt"

# Build products, the upstream archive and downloaded Meson subprojects are not
# part of the source comparison.
IGNORED_DIRS = {
    ".git",
    "build",
    "dist",
    "obj",
    "subprojects",
    "ubuntu-win64-cross",
    "wt-data",
}
IGNORED_FILES = {"xemu-0.8.139.zip"}
# Text files are compared with normalized line endings; binary files by hash.
TEXT_SUFFIXES = {
    ".c",
    ".cc",
    ".cpp",
    ".cxx",
    ".h",
    ".hh",
    ".hpp",
    ".inc",
    ".py",
    ".sh",
    ".ps1",
    ".build",
    ".json",
    ".yml",
    ".yaml",
    ".toml",
    ".md",
    ".txt",
    ".rc",
    ".xml",
    ".plist",
    ".gitignore",
    ".gitattributes",
    ".gitmodules",
    ".wrap",
    ".meson",
    ".in",
    ".def",
    ".map",
    ".ld",
    ".s",
    ".S",
}
PATCH_PATH_RE = re.compile(r"^diff --git a/(?:xemu/|core/)?(.+?) b/", re.MULTILINE)


def ignored(relative: Path) -> bool:
    parts = relative.parts
    if any(part in IGNORED_DIRS for part in parts):
        return True
    return relative.name in IGNORED_FILES


def files(directory: Path):
    for path in directory.rglob("*"):
        if not path.is_file():
            continue
        relative = path.relative_to(directory)
        if ignored(relative):
            continue
        yield relative


def textual(path: Path) -> bool:
    if path.suffix in TEXT_SUFFIXES or path.name in {
        "Makefile",
        "configure",
        "Kconfig",
        "meson.build",
        "meson_options.txt",
        "GNUmakefile",
        "LICENSE",
        "COPYING",
        "README",
    }:
        return True
    if path.suffix:
        return False
    # Extensionless files are text unless they fail to decode as UTF-8.
    try:
        path.read_text(encoding="utf-8", errors="strict")
        return True
    except (OSError, UnicodeDecodeError):
        return False


def same_content(left: Path, right: Path) -> bool:
    if textual(left) and textual(right):
        try:
            a = left.read_text(encoding="utf-8", errors="surrogateescape")
            b = right.read_text(encoding="utf-8", errors="surrogateescape")
        except OSError:
            return False
        return a.replace("\r\n", "\n") == b.replace("\r\n", "\n")
    return left.read_bytes() == right.read_bytes()


def patched_paths() -> dict[str, str]:
    result: dict[str, str] = {}
    if not PATCHES.is_dir():
        return result
    for patch in sorted(PATCHES.glob("*.patch")):
        text = patch.read_text(encoding="utf-8", errors="replace")
        for match in PATCH_PATH_RE.finditer(text):
            # Later records win for display, but any record is enough to pass.
            result[match.group(1).replace("/", "\\")] = patch.name
    return result


def owned_paths() -> list[str]:
    if not OWNED.is_file():
        return []
    lines = []
    for line in OWNED.read_text(encoding="utf-8").splitlines():
        line = line.strip().replace("/", "\\")
        if line and not line.startswith("#"):
            lines.append(line)
    return lines


def is_owned(relative: str, owned: list[str]) -> bool:
    for entry in owned:
        if entry.endswith("\\"):
            if relative.startswith(entry):
                return True
        elif relative == entry:
            return True
    return False


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--baseline",
        type=Path,
        default=BASELINE,
        help="pristine upstream tree (default: References2/xemu-0.8.139)",
    )
    parser.add_argument(
        "--tracked",
        type=Path,
        default=TRACKED,
        help="tracked XGrid tree (default: core)",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        help="print a machine-readable report",
    )
    args = parser.parse_args()

    if not args.baseline.is_dir() or not args.tracked.is_dir():
        print(f"missing baseline or tracked tree: {args.baseline}, {args.tracked}")
        return 2

    patched = patched_paths()
    owned = owned_paths()
    missing: list[dict[str, str]] = []
    changed = 0

    for relative in files(args.baseline):
        tracked = args.tracked / relative
        if not tracked.is_file():
            # A deleted upstream file is a change too, but the patch record
            # lists deletions under the same path. Report it when unrecorded.
            if str(relative) not in patched and not is_owned(str(relative), owned):
                missing.append({"path": str(relative), "reason": "deleted"})
            continue
        if same_content(args.baseline / relative, tracked):
            continue
        changed += 1
        key = str(relative)
        if key in patched or is_owned(key, owned):
            continue
        missing.append({"path": key, "reason": "modified"})

    report = {
        "baseline": str(args.baseline),
        "tracked": str(args.tracked),
        "changed": changed,
        "patched": len(patched),
        "owned": len(owned),
        "unrecorded": sorted(missing, key=lambda item: item["path"]),
    }

    if args.json:
        print(json.dumps(report, indent=2))
    else:
        print("XGrid tree provenance check")
        print(f"  baseline: {args.baseline}")
        print(f"  tracked:  {args.tracked}")
        print(f"  changed upstream files: {changed}")
        print(f"  patch records: {len(patched)}, owned paths: {len(owned)}")
        if missing:
            print(f"FAIL: {len(missing)} changed upstream file(s) have no record")
            for item in report["unrecorded"]:
                print(f"  [{item['reason']}] {item['path']}")
        else:
            print("OK: every changed upstream file is recorded")

    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
