# What's new in XGrid 0.6.0

XGrid 0.6.0 is the sixth alpha release. It adds developer mode with the QEMU
gdbstub, a larger compatibility gallery and timed headless captures, and fixes
Vulkan device loss, control-channel timeouts and recording file permissions.

## Highlights

- **Developer mode and gdbstub** - **Settings → Developer** starts the core with
  QEMU's gdbstub, off by default and bound to `127.0.0.1`. Choose the port, start
  paused or allow remote debuggers. The page shows whether the stub is listening
  or attached. Headless runs use `--gdb`, `--gdb-port`, `--gdb-wait` and
  `--gdb-remote`. See [Developer mode](Developer-Mode).
- **XBE symbols** - choose an XBE and a symbol file from the same build. XGrid
  maps the XBE's absolute section addresses and generates the gdb
  `add-symbol-file` script for `.text`. A raw PDB is not a gdb symbol file; use
  the linked ELF or COFF, or a converted symbol file.
- **Compatibility gallery** - more titles, captures at 20, 30, 45 and 60
  seconds, resumable second-pass scans, a lightbox, and dashboard-only captures
  rejected instead of shown as gameplay. The gallery is a render record, not a
  compatibility rating.
- **Timed headless captures** - `--screenshot-at 20,30` writes
  `<base>-20s.png` and `<base>-30s.png` in one run and stops after the last
  scheduled capture. `--press-at 22` presses A once for the dashboard's disc
  launch.
- **Reliability** - a lost Vulkan device exits cleanly so the shell can restart
  the title with OpenGL; the control-channel connect timeout is observed; the
  Chihiro RTC and screenshot timestamps use thread-safe `localtime`; SDL3 is
  3.4.22; input recordings and MP4 files are owner-only on POSIX.
- **Fullscreen and focus** - `--fullscreen` now follows the core's separate game
  window instead of keeping the shell above it. Managed dependencies were
  refreshed to Meziantou.Analyzer 3.0.346 and Microsoft.NET.Test.Sdk 18.13.0.

## Upgrade notes

- Existing settings load with developer mode disabled and port `1234`.
- `--screenshot-at` requires `--screenshot` as the base path and stops after the
  last scheduled capture.
- A title that lost its Vulkan device is retried once with OpenGL. Select Vulkan
  explicitly to test that device again.

## Downloads

The Windows portable bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. Windows installers are per-user and unsigned unless signing secrets
are configured; the macOS application is ad-hoc signed and not notarized.

See the [0.6.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.6.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).
