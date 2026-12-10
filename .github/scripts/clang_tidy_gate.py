#!/usr/bin/env python3
"""Run the scoped clang-tidy gate over the first-party native files.

The gate uses the clang static analyzer checks on core/xgrid-core and the
ui/xemu* files. Existing findings are recorded in
.github/scripts/clang-tidy-baseline.json as "<path>|<check>": count; a file may
keep its accepted findings but the count may not grow. Run with --write to
accept the current report in a reviewed change.

Usage:
  python3 .github/scripts/clang_tidy_gate.py --build core/build \
      --clang-tidy <path-to-clang-tidy>
  python3 .github/scripts/clang_tidy_gate.py --build core/build \
      --clang-tidy <path-to-clang-tidy> --write
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
BASELINE = ROOT / ".github" / "scripts" / "clang-tidy-baseline.json"
CHECKS = (
    "-*,clang-analyzer-*,-clang-analyzer-security.insecureAPI.DeprecatedOrUnsafeBufferHandling"
)
HEADER_FILTER = ".*(xgrid-core|ui/xemu).*"
DIAGNOSTIC = re.compile(
    r"^(?P<path>.+\.(?:c|h|cc|hh|cpp|hpp)):\d+:\d+: warning: "
    r"(?P<message>.*) \[(?P<check>[^\]]+)\]$"
)


def target_files() -> list[Path]:
    files: list[Path] = []
    core = ROOT / "core" / "xgrid-core"
    for path in core.rglob("*"):
        if not path.is_file() or path.suffix not in {".c", ".h"}:
            continue
        relative = path.relative_to(core)
        if "thirdparty" in relative.parts:
            continue
        files.append(path)
    ui = ROOT / "core" / "ui"
    for path in ui.iterdir():
        if path.is_file() and path.name.startswith("xemu") and path.suffix in {
            ".c",
            ".h",
            ".cc",
            ".hh",
        }:
            files.append(path)
    return sorted(files)


def compile_database(build: Path) -> set[str]:
    path = build / "compile_commands.json"
    if not path.is_file():
        return set()
    entries = json.loads(path.read_text(encoding="utf-8"))
    result = set()
    for entry in entries:
        file_path = Path(entry.get("file", ""))
        if not file_path.is_absolute():
            file_path = (Path(entry.get("directory", build)) / file_path).resolve()
        result.add(str(file_path))
    return result


def diagnostic_key(path: str) -> str:
    normalized = path.replace("\\", "/")
    marker = "/xgrid-core/"
    if marker in normalized:
        return "core/xgrid-core/" + normalized.split(marker, 1)[1]
    marker = "/ui/"
    if marker in normalized:
        return "core/ui/" + normalized.split(marker, 1)[1]
    return normalized


def first_party(path: str) -> bool:
    return path.startswith("core/xgrid-core/") or path.startswith("core/ui/xemu")


def run_tidy(clang_tidy: Path, build: Path, path: Path) -> Counter[tuple[str, str]]:
    command = [
        str(clang_tidy),
        "-p",
        str(build),
        str(path),
        "--quiet",
        f"--checks={CHECKS}",
        f"--header-filter={HEADER_FILTER}",
    ]
    result = subprocess.run(
        command,
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=180,
        check=False,
    )
    findings: Counter[tuple[str, str]] = Counter()
    for line in result.stdout.splitlines():
        match = DIAGNOSTIC.match(line)
        if not match:
            continue
        key = diagnostic_key(match.group("path"))
        if not first_party(key):
            continue
        findings[(key, match.group("check"))] += 1
    if result.returncode != 0 and not findings:
        raise RuntimeError(f"clang-tidy failed for {path}:\n{result.stdout[-2000:]}")
    return findings


def load(path: Path) -> Counter[tuple[str, str]]:
    if not path.is_file():
        return Counter()
    document = json.loads(path.read_text(encoding="utf-8"))
    result: Counter[tuple[str, str]] = Counter()
    for key, count in document.items():
        file_part, _, check = key.partition("|")
        result[(file_part, check)] = int(count)
    return result


def to_json(findings: Counter[tuple[str, str]]) -> dict[str, int]:
    return {f"{path}|{check}": count for (path, check), count in sorted(findings.items())}


def describe(findings: Counter[tuple[str, str]]) -> list[str]:
    lines = ["| File | Check | Count |", "|---|---|---|"]
    for (path, check), count in sorted(findings.items()):
        lines.append(f"| {path} | {check} | {count} |")
    return lines


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--build", type=Path, default=ROOT / "core" / "build")
    parser.add_argument("--clang-tidy", required=True, type=Path)
    parser.add_argument("--baseline", type=Path, default=BASELINE)
    parser.add_argument("--write", action="store_true")
    parser.add_argument("--report", action="store_true")
    args = parser.parse_args()

    if not args.clang_tidy.is_file():
        print(f"missing clang-tidy: {args.clang_tidy}", file=sys.stderr)
        return 2

    database = compile_database(args.build)
    current: Counter[tuple[str, str]] = Counter()
    checked = 0
    skipped = 0
    for path in target_files():
        if database and str(path.resolve()) not in database:
            skipped += 1
            continue
        current.update(run_tidy(args.clang_tidy, args.build, path))
        checked += 1

    if args.report:
        print("\n".join(describe(current)))

    if args.write:
        args.baseline.write_text(
            json.dumps(to_json(current), indent=2) + "\n", encoding="utf-8", newline="\n"
        )
        print(
            f"clang-tidy baseline written to {args.baseline} "
            f"({sum(current.values())} findings, {checked} files)"
        )
        return 0

    baseline = load(args.baseline)
    new: Counter[tuple[str, str]] = Counter()
    for key, count in current.items():
        accepted = baseline.get(key, 0)
        if count > accepted:
            new[key] = count - accepted
    stale: Counter[tuple[str, str]] = Counter()
    for key, count in baseline.items():
        remaining = current.get(key, 0)
        if remaining < count:
            stale[key] = count - remaining

    if new:
        print(
            f"clang-tidy reported {sum(new.values())} new finding(s); "
            f"the baseline accepts {sum(baseline.values())}."
        )
        print()
        print("\n".join(describe(new)))
        print()
        print("Fix them, or accept them with --write in a reviewed change.")
        return 1

    print(
        f"clang-tidy: no new findings "
        f"({sum(current.values())} known, {sum(baseline.values())} accepted, "
        f"{checked} files checked, {skipped} without a compile command)."
    )
    if stale:
        print("These accepted findings no longer reproduce; tighten the baseline.")
        print("\n".join(describe(stale)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
