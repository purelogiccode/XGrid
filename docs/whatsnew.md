# What's new in XGrid 0.6.0

XGrid 0.6.0 is the sixth alpha release. It adds developer mode with the QEMU
gdbstub, a much larger compatibility gallery and timed headless captures, and
fixes Vulkan device loss, control-channel timeouts and recording file
permissions.

## Highlights

### Developer mode and the QEMU gdbstub

**Settings → Developer** can start the core with QEMU's gdbstub. The stub is off
by default, listens on `127.0.0.1` and uses port `1234` unless changed. Options
are available for a paused start and for remote debuggers; remote access binds
all interfaces and is off by default. The Developer page shows whether the port
is listening or a debugger is attached by reading the host TCP table; the shell
never connects to the stub.

The same controls are available to headless runs:

```powershell
XGrid.exe --headless --gdb --gdb-port 1234 --gdb-wait --seconds 60 `
  --screenshot shot.png --disc "D:\Games\Halo.iso"
```

The guest is a 32-bit x86 target. See
[Developer mode and the gdbstub](guides/developer-mode.md) for gdb, Ghidra and
IDA notes.

### XBE symbol mapping

The Developer page also maps an XBE to a symbol file from the same build. XGrid
reads the XBE's absolute section addresses and generates a gdb script that
attaches to the stub and loads the `.text` symbols at the correct runtime
address. The script is generated locally; it does not modify the core or the
image.

A raw PDB is not a gdb symbol file. Use the linked ELF or COFF, or convert the
build's symbols to a format gdb can load.

### Compatibility gallery

The documentation site carries a larger render gallery with captures at 20, 30,
45 and 60 seconds. The scan is resumable, supports a second pass and opens
screenshots in a lightbox. Captures that only reach the dashboard are rejected
instead of being shown as gameplay.

The gallery is a render record, not a compatibility rating. It shows that a
title produced a picture at a point in time; it does not prove that every scene,
control or save path works. See [Compatibility](compatibility.html).

### Timed headless captures

`--screenshot-at 20,30` keeps one core run and writes `<base>-20s.png` and
`<base>-30s.png`. `--press-at 22` presses A once at 22 elapsed seconds, which is
useful for the dashboard's disc launch. The run stops after the last scheduled
screenshot; `--seconds` remains the upper bound if a capture is missed.

### Reliability and core fixes

- A lost Vulkan device now emits a renderer event, flushes the core log and
  exits cleanly. The shell records the failure for AUTO and restarts the title
  with OpenGL instead of asserting in the Vulkan command path.
- The loopback control-channel connect timeout is observed through a
  cancellation token. An aborted socket operation no longer resurfaces as an
  unobserved `SocketException`.
- The Chihiro RTC and screenshot timestamps use thread-safe `localtime`
  variants; the macOS library downloader accepts gzip-encoded indexes; SDL3 is
  updated to 3.4.22; the swizzle tests and actionable CodeQL findings were
  hardened.
- Input recordings and MP4 files are created owner-only on POSIX systems.

### Fullscreen, focus and dependencies

The launched game window opens fullscreen and receives the foreground when
`--fullscreen` is used. The shell no longer stays above the core's separate game
window, and a bounded retry handles a window that is still being created.

Managed dependencies were refreshed to Meziantou.Analyzer 3.0.346 and
Microsoft.NET.Test.Sdk 18.13.0, with the matching `Microsoft.NET.ILLink.Tasks`
pin.

## Upgrade notes

- The developer tab is new. Existing settings files load with developer mode
  disabled and port `1234`.
- `--screenshot-at` requires `--screenshot` as the base path and stops after the
  last scheduled capture.
- A title that lost its Vulkan device is retried once with OpenGL. Select Vulkan
  explicitly if you want to test that device again.

## Downloads

The Windows portable bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. The CLI uses the same core and version and is the supported surface
for headless runs, media browsing, benchmarks and scripts.

Windows installers are per-user and unsigned unless signing secrets are
configured; the macOS application is ad-hoc signed and not notarized.

See the [0.6.0 release notes](release-notes/v0.6.0.md) for the complete package
list and known limitations.
