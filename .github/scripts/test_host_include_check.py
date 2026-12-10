#!/usr/bin/env python3
"""Tests for the host include boundary gate."""
from __future__ import annotations

import contextlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))

import host_include_check  # noqa: E402


class HostIncludeCheckTests(unittest.TestCase):
    """Exercise the scanner, the baseline ratchet and the exit codes."""

    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        (self.root / "core" / "hw").mkdir(parents=True)
        (self.root / "core" / "system").mkdir(parents=True)
        self.baseline = self.root / "baseline.json"

    def tearDown(self) -> None:
        self.temporary.cleanup()

    def write(self, relative: str, content: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")

    def write_baseline(self, entries: list[dict]) -> None:
        self.baseline.write_text(
            json.dumps({"version": 1, "entries": entries}), encoding="utf-8"
        )

    def run_gate(self) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(io.StringIO()):
            code = host_include_check.main(
                [
                    "--root",
                    str(self.root),
                    "--baseline",
                    str(self.baseline),
                ]
            )
        return code, output.getvalue()

    def test_portable_include_passes(self) -> None:
        self.write("core/hw/device.c", '#include <stdint.h>\n#include "local.h"\n')

        code, output = self.run_gate()

        self.assertEqual(code, 0)
        self.assertIn("OK: no new platform includes", output)

    def test_new_platform_include_fails_with_line(self) -> None:
        self.write("core/hw/device.c", "/* SPDX-License-Identifier: GPL-2.0 */\n\n#include <windows.h>\n")

        code, output = self.run_gate()

        self.assertEqual(code, 1)
        self.assertIn("core/hw/device.c:3 <windows.h>", output)
        self.assertIn("FAILED: 1 new include, 0 stale baseline entries", output)

    def test_commented_includes_are_ignored(self) -> None:
        self.write(
            "core/system/entry.c",
            "// #include <windows.h>\n/* #include <X11/Xlib.h> */\nint main(void);\n",
        )

        code, output = self.run_gate()

        self.assertEqual(code, 0)
        self.assertIn("OK: no new platform includes", output)

    def test_known_exception_passes(self) -> None:
        self.write("core/hw/audio.c", "#include <SDL3/SDL.h>\n")
        self.write_baseline(
            [{"path": "core/hw/audio.c", "include": "SDL3/SDL.h"}]
        )

        code, output = self.run_gate()

        self.assertEqual(code, 0)
        self.assertIn("1 recorded exception(s) remain", output)

    def test_stale_baseline_entry_fails(self) -> None:
        self.write("core/hw/device.c", '#include <stdint.h>\n')
        self.write_baseline(
            [{"path": "core/hw/removed.c", "include": "windows.h"}]
        )

        code, output = self.run_gate()

        self.assertEqual(code, 1)
        self.assertIn("stale baseline entry: core/hw/removed.c <windows.h>", output)

    def test_malformed_baseline_is_a_configuration_error(self) -> None:
        self.write("core/hw/device.c", '#include <stdint.h>\n')
        self.baseline.write_text("[]", encoding="utf-8")

        code, _ = self.run_gate()

        self.assertEqual(code, 2)

    def test_every_platform_sdk_is_matched(self) -> None:
        includes = [
            "windows.h",
            "X11/Xlib.h",
            "Cocoa/Cocoa.h",
            "SDL3/SDL.h",
            "SDL/SDL.h",
            "SDL.h",
        ]
        for index, include in enumerate(includes):
            self.write(f"core/hw/device{index}.c", f"#include <{include}>\n")

        code, output = self.run_gate()

        self.assertEqual(code, 1)
        for include in includes:
            self.assertIn(f"<{include}>", output)


if __name__ == "__main__":
    unittest.main()
