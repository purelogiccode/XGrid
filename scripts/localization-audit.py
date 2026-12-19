#!/usr/bin/env python3
"""Audit XGrid's embedded locale catalogs and fallback baseline.

Checks key parity, non-empty values, placeholder parity, English static view
coverage, literal C# resource keys and the reviewed English-fallback baseline.
Use --list-fallback to list untranslated keys and --update-baseline to record
reviewed fallback entries after translating the rest.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOCALE_DIR = ROOT / "src" / "XGrid.Localization" / "Locales"
BASELINE_PATH = ROOT / "src" / "XGrid.Localization" / "localization-fallback-baseline.json"
FRONTEND_DIR = ROOT / "src" / "XGrid.Frontend.Avalonia"
SOURCE_DIR = ROOT / "src"

KEY_PATTERN = re.compile(r"^ui\.[a-z0-9_]+$")
PLACEHOLDER_PATTERN = re.compile(r"\{(\d+)(?:[^}]*)\}")
LITERAL_KEY_PATTERN = re.compile(r'"(ui\.[a-z0-9_]+)"')
STRING_LITERAL_PATTERN = re.compile(r'\$?"((?:[^"\\]|\\.)*)"')
VIEW_TEXT_ATTRIBUTES = {
    "Content",
    "Header",
    "PlaceholderText",
    "Text",
    "Title",
    "Watermark",
}


def normalize(value: str) -> str:
    return " ".join(value.split())


def load_json_strict(path: Path) -> object:
    def reject_duplicates(pairs: list[tuple[str, object]]) -> dict[str, object]:
        result: dict[str, object] = {}
        for key, value in pairs:
            if key in result:
                raise ValueError(f"duplicate key '{key}'")
            result[key] = value
        return result

    return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=reject_duplicates)


def load_catalogs(errors: list[str]) -> dict[str, dict[str, str]]:
    catalogs: dict[str, dict[str, str]] = {}
    for path in sorted(LOCALE_DIR.glob("*.json")):
        try:
            document = load_json_strict(path)
        except (OSError, ValueError, json.JSONDecodeError) as exception:
            errors.append(f"{path.name}: {exception}")
            continue
        if not isinstance(document, dict):
            errors.append(f"{path.name}: root must be an object")
            continue
        locale = document.get("locale")
        strings = document.get("strings")
        if not isinstance(locale, str) or locale != path.stem:
            errors.append(f"{path.name}: locale '{locale}' does not match file name")
        if not isinstance(strings, dict) or not strings:
            errors.append(f"{path.name}: missing strings object")
            continue
        catalog: dict[str, str] = {}
        for key, value in strings.items():
            if not isinstance(key, str) or not KEY_PATTERN.match(key):
                errors.append(f"{path.name}: invalid key '{key}'")
                continue
            if not isinstance(value, str) or not value.strip():
                errors.append(f"{path.name}: '{key}' has an empty or non-string value")
                continue
            catalog[key] = value
        catalogs[path.stem] = catalog

    if "en" not in catalogs:
        errors.append("the English baseline catalog is missing")
        return catalogs

    english = catalogs["en"]
    for locale, catalog in catalogs.items():
        if locale == "en":
            continue
        missing = sorted(set(english) - set(catalog))
        extra = sorted(set(catalog) - set(english))
        for key in missing:
            errors.append(f"{locale}: missing key '{key}'")
        for key in extra:
            errors.append(f"{locale}: unexpected key '{key}'")
    return catalogs


def placeholder_issues(catalogs: dict[str, dict[str, str]]) -> list[str]:
    issues: list[str] = []
    english = catalogs.get("en")
    if english is None:
        return issues

    expected = {
        key: sorted(PLACEHOLDER_PATTERN.findall(value))
        for key, value in english.items()
    }
    for locale, catalog in sorted(catalogs.items()):
        if locale == "en":
            continue
        for key, actual in sorted(expected.items()):
            if key not in catalog:
                continue
            found = sorted(PLACEHOLDER_PATTERN.findall(catalog[key]))
            if found != actual:
                issues.append(
                    f"{locale}: '{key}' placeholders {found} do not match English {actual}"
                )
    return issues


def view_strings(errors: list[str]) -> set[str]:
    values: set[str] = set()
    for path in sorted(FRONTEND_DIR.rglob("*.axaml")):
        try:
            root = ET.parse(path).getroot()
        except (OSError, ET.ParseError) as exception:
            errors.append(f"{path.name}: {exception}")
            continue
        for element in root.iter():
            for attribute, value in element.attrib.items():
                name = attribute.split("}")[-1]
                if name not in VIEW_TEXT_ATTRIBUTES and attribute != "ToolTip.Tip":
                    continue
                text = normalize(value)
                if (
                    not text
                    or text.startswith("{")
                    or text == "XGrid"
                    or not any(char.isalpha() for char in text)
                ):
                    continue
                values.add(text)
    return values


CSPROJ_ESCAPES = {
    '"': '"',
    "\\": "\\",
    "/": "/",
    "b": "\b",
    "f": "\f",
    "n": "\n",
    "r": "\r",
    "t": "\t",
}
CSHARP_ESCAPE_PATTERN = re.compile(r'\\(["\\/bfnrt])')


def decode_csharp_literal(raw: str) -> str:
    return CSHARP_ESCAPE_PATTERN.sub(
        lambda match: CSPROJ_ESCAPES[match.group(1)],
        raw,
    )


def source_literals(errors: list[str]) -> tuple[set[str], set[str], set[str]]:
    keys: set[str] = set()
    values: set[str] = set()
    files: list[Path] = []
    for path in sorted(SOURCE_DIR.rglob("*.cs")):
        if any(part in {"bin", "obj"} for part in path.parts):
            continue
        files.append(path)
        try:
            text = path.read_text(encoding="utf-8")
        except OSError as exception:
            errors.append(f"{path}: {exception}")
            continue
        keys.update(LITERAL_KEY_PATTERN.findall(text))
        for match in STRING_LITERAL_PATTERN.finditer(text):
            raw = match.group(1)
            values.add(normalize(raw))
            values.add(normalize(decode_csharp_literal(raw)))
    return keys, values, {path.as_posix() for path in files}


def load_baseline(errors: list[str]) -> dict[str, set[str]] | None:
    if not BASELINE_PATH.exists():
        errors.append(f"missing localization fallback baseline: {BASELINE_PATH}")
        return None
    try:
        document = load_json_strict(BASELINE_PATH)
    except (OSError, ValueError, json.JSONDecodeError) as exception:
        errors.append(f"{BASELINE_PATH.name}: {exception}")
        return None
    if not isinstance(document, dict) or document.get("schemaVersion") != 1:
        errors.append(f"{BASELINE_PATH.name}: unsupported schemaVersion")
        return None
    shared = document.get("sharedFallback")
    extras = document.get("localeFallback")
    if not isinstance(shared, list) or not isinstance(extras, dict):
        errors.append(f"{BASELINE_PATH.name}: missing sharedFallback or localeFallback")
        return None
    shared_set = parse_key_list(shared, "sharedFallback", errors)
    baseline: dict[str, set[str]] = {}
    for locale, keys in extras.items():
        if not isinstance(locale, str) or not isinstance(keys, list):
            errors.append(f"{BASELINE_PATH.name}: malformed locale entry '{locale}'")
            continue
        baseline[locale] = shared_set | parse_key_list(keys, locale, errors)
    return baseline


def parse_key_list(keys: object, label: str, errors: list[str]) -> set[str]:
    result: set[str] = set()
    if not isinstance(keys, list):
        return result
    for key in keys:
        if not isinstance(key, str) or not KEY_PATTERN.match(key):
            errors.append(f"{BASELINE_PATH.name}: invalid key in '{label}'")
            continue
        if key in result:
            errors.append(f"{BASELINE_PATH.name}: duplicate '{key}' in '{label}'")
            continue
        result.add(key)
    return result


def current_fallback(
    catalogs: dict[str, dict[str, str]],
) -> dict[str, list[str]]:
    english = catalogs.get("en", {})
    fallback: dict[str, list[str]] = {}
    for locale, catalog in sorted(catalogs.items()):
        if locale == "en":
            continue
        fallback[locale] = sorted(
            key
            for key, value in catalog.items()
            if english.get(key) == value
        )
    return fallback


def write_baseline(fallback: dict[str, list[str]]) -> None:
    sets = {locale: set(keys) for locale, keys in fallback.items()}
    shared = set.intersection(*sets.values()) if sets else set()
    extras = {
        locale: sorted(keys - shared)
        for locale, keys in sets.items()
    }
    document = {
        "schemaVersion": 1,
        "sharedFallback": sorted(shared),
        "localeFallback": extras,
    }
    BASELINE_PATH.write_text(
        json.dumps(document, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
        newline="\n",
    )


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--list-fallback",
        action="store_true",
        help="list every key still equal to its English value per locale",
    )
    parser.add_argument(
        "--list-orphans",
        action="store_true",
        help="list English catalog keys with no static or literal source text",
    )
    parser.add_argument(
        "--update-baseline",
        action="store_true",
        help="rewrite the fallback baseline after reviewing current fallback keys",
    )
    args = parser.parse_args(argv)

    errors: list[str] = []
    catalogs = load_catalogs(errors)
    if "en" not in catalogs:
        print("\n".join(f"ERROR: {item}" for item in errors))
        return 1

    english = catalogs["en"]
    errors.extend(placeholder_issues(catalogs))

    static_values = view_strings(errors)
    english_values = {normalize(value) for value in english.values()}
    for value in sorted(static_values - english_values):
        errors.append(f"static view string missing from English catalog: {value}")

    literal_keys, source_values, _ = source_literals(errors)
    for key in sorted(literal_keys - set(english)):
        errors.append(f"literal resource key missing from English catalog: {key}")

    fallback = current_fallback(catalogs)
    baseline = load_baseline(errors) if not args.update_baseline else None
    if not args.update_baseline and baseline is not None:
        expected_locales = sorted(fallback)
        if sorted(baseline) != expected_locales:
            errors.append(
                "baseline locales "
                + ", ".join(sorted(baseline))
                + " do not match catalog locales "
                + ", ".join(expected_locales)
            )
        for locale in expected_locales:
            allowed = baseline.get(locale, set())
            current = set(fallback[locale])
            for key in sorted(current - allowed):
                errors.append(
                    f"{locale}: new English fallback '{key}'; translate it or review/update the baseline"
                )
            for key in sorted(allowed - current):
                errors.append(
                    f"{locale}: stale baseline fallback '{key}'; run --update-baseline"
                )

    referenced_values = set(static_values)
    referenced_values.update(source_values)
    referenced_values.update(normalize(english[key]) for key in literal_keys if key in english)
    orphans = sorted(
        key for key, value in english.items()
        if key not in literal_keys and normalize(value) not in referenced_values
    )

    if errors:
        print("XGrid localization audit: FAILED")
        for item in errors[:200]:
            print(f"  {item}")
        if len(errors) > 200:
            print(f"  ... and {len(errors) - 200} more")
        return 1

    if args.update_baseline:
        write_baseline(fallback)
        print(f"updated {BASELINE_PATH.relative_to(ROOT)}")

    print("XGrid localization audit")
    print(f"  catalogs: {len(catalogs)} ({', '.join(sorted(catalogs))})")
    print(f"  English keys: {len(english)}")
    print(f"  static view strings: {len(static_values)}")
    print(f"  literal C# resource keys: {len(literal_keys)}")
    print(f"  orphan English keys: {len(orphans)}")
    for locale in sorted(fallback):
        total = len(catalogs[locale])
        count = len(fallback[locale])
        percent = (100.0 * count / total) if total else 0.0
        print(f"  {locale:5} translated={total - count:4} fallback={count:4} ({percent:5.1f}%)")

    if args.list_fallback:
        for locale in sorted(fallback):
            print(f"[{locale}]")
            for key in fallback[locale]:
                print(f"  {key}")
    if args.list_orphans:
        print("[orphans]")
        for key in orphans:
            print(f"  {key}")

    print("OK: catalogs are structurally consistent with the reviewed fallback baseline")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
