# Compatibility matrix

This page records the release-gate boot matrix. The Windows x64 and Linux x64
rows are the **0.3.0** pass; the ARM64 and macOS columns were re-run on **0.6.0**
(2026-12-11). It is evidence for the packaged core, not a claim that every scene
in every title works.

## Scope

Ten retail titles make up the matrix; each target was run for the rows shown
below. The packaged bundles and the same boot chain are used everywhere:

| Target | Host | Renderer |
| --- | --- | --- |
| Windows x64 | Windows 11, Ryzen 9 7900, RTX 4070 | OpenGL (hardware) |
| Windows ARM64 | Windows 11 ARM64, Azure Cobalt 100 | OpenGL 4.6 via Mesa llvmpipe 26.3.1 (test only) |
| Linux x64 | Ubuntu 24.04 under WSL2, Ryzen 9 7900 | OpenGL via Xvfb + llvmpipe |
| Linux ARM64 | Ubuntu 24.04, Azure Cobalt 100 | OpenGL via Xvfb + llvmpipe |
| macOS arm64 | macOS 26.6.2, Apple M5 Pro virtual | OpenGL 4.1 Apple Software Renderer |

The Azure Windows ARM64 VM has no hardware OpenGL 4.0 driver. Mesa llvmpipe is
placed beside the packaged app for this test only; the release core and its
renderer selection are unchanged. Real ARM64 hardware with a vendor OpenGL 4.x
driver was not available for this pass.

The 0.6.0 macOS run used the portable archive with the Homebrew runtime
libraries (`sdl3`, `glib`, `libepoxy`, `x264`, `zstd`, `libpcap`, `libusb`,
`lz4`, `libsamplerate`) installed on the host. Both the DMG and the portable
archive now bundle those libraries with `dylibbundler` into
`core/xgrid/libs`. The same run also used the shell startup fix that defers the
gamepad probe until the activity log exists, so a host without SDL3 stays up
instead of throwing a `NullReferenceException`.

Each run uses the same standard boot chain: `Complex_4627.bin`,
`mcpx_1.0.bin`, `eeprom.bin` and the dashboard HDD image. The title is
started from its CHD image. Evidence is a screenshot of the core's own picture
after 45–60 seconds, not a shell canvas or a window thumbnail.

## Results

| Title | Windows x64 | Windows ARM64 | Linux x64 | Linux ARM64 | macOS arm64 |
| --- | --- | --- | --- | --- | --- |
| Smashing Drive (USA) | Pass | Pass | Pass | Pass | Pass |
| Ultra Bust-A-Move (USA) | Pass | Pass | Pass | Pass | Pass |
| AMF Bowling 2004 (USA) | Pass | Pass | Pass | Pass | Pass |
| Grooverider - Slot Car Thunder (USA) | Pass | Pass | Pass | Pass | Pass |
| Mojo! (USA) | Pass | Pass | Pass | Pass | Pass |
| Xbox Live Arcade (USA) | Pass | Pass | Pass | Pass | Pass |
| Ford Racing 2 (USA) | Pass | Pass | Pass | Pass | Pass |
| BlowOut (USA) | Pass | Pass | Pass | Pass | Pass |
| Tom and Jerry in War of the Whiskers (USA) | Pass | Pass | Pass | Pass | Pass |
| Namco Museum 50th Anniversary (USA) | Pass | Pass | Pass | Pass | Pass |

`Pass` means the packaged core started the title and presented a non-blank
picture at the publisher logo, title screen or in-game frame. `Not run` is not a
failure; those rows were outside the smaller ARM and macOS pass.

Totals: Windows x64 **10/10**, Windows ARM64 **10/10**, Linux x64 **10/10**,
Linux ARM64 **10/10**, macOS arm64 **10/10**.

## Input and save states

- **Input:** the `START`/`A` probe changed the presented picture on all ten
  Windows x64 rows, on six of the ten Windows ARM64 rows (the static frames
  stayed unchanged), on the Linux ARM64 Smashing Drive row and on the macOS
  rows where the sampled frame was animated.
- **Save states:** slot 1 save and load passed on Windows x64 and Windows ARM64,
  on Linux ARM64 (Smashing Drive probe through the control channel) and on
  macOS arm64 (Smashing Drive probe through the control channel). The shell
  reported the core's `save state Save slot 1: ok` and `Load slot 1: ok`
  messages on every host. Snapshot writes can take tens of seconds on slow
  storage; the load probe retries while the core is still finishing the save.

## Reproduce

The harnesses are in `scripts/` and take the packaged bundle, firmware, HDD and
disc paths:

```powershell
pwsh -File scripts/compat-shell-check.ps1 -Disc <chd> -Hdd <qcow2> -FirmwareDir <dir> `
  -Frontend <bundle>\XGrid.exe -Core <bundle>\core\xgrid\XGridCore.exe `
  -SettleSeconds 45 -InputProbe -SaveState
```

```bash
bash scripts/compat-core-check.sh --bundle <bundle> --firmware <dir> \
  --hdd <qcow2> --disc <chd> --name "<title>" --out <dir> --seconds 45 \
  --input-keys START,A --save-state
```

```bash
bash scripts/compat-core-check-macos.sh --bundle <app>/Contents/MacOS \
  --firmware <dir> --hdd <qcow2> --disc <chd> --name "<title>" --out <dir> \
  --seconds 45 --input-keys START,A --save-state
```

The test images and firmware are local user data; they are not part of the
repository or the release.

## Black-title classification (2026-12-11)

The seven render-gallery titles that did not produce a frame were re-run through
**upstream xemu 0.8.140** (`data/xemu`, commit `04ff7fb4a750`) with the same
firmware, HDD, 64 MB RAM and OpenGL renderer. Each CHD passed `chdman verify`
(overall SHA-1), each XBE parsed, and the disc was converted with
`chdman extractdvd` because upstream xemu does not read CHD directly. Frames
were captured with xemu's F12 screenshot at 45 s and with a direct window
capture at 75 s.

| Title | XGrid (master) | Upstream xemu 0.8.140 | Classification |
| --- | --- | --- | --- |
| Gravity Games Bike – Street. Vert. Dirt. | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Lara Croft Tomb Raider – Legend | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Marvel vs. Capcom 2 | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Metal Gear Solid 2 – Subsistence beta | Black | Black at 45 s and 75 s | Upstream limitation; beta image, no retail baseline |
| Monster Garage | Xbox boot logo at 45 s, black at 60 s | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| NFL Fever 2004 | Xbox boot logo at 45 s, black at 60 s | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Sneak King | Black | Black at 45 s and 75 s | Upstream limitation, not an XGrid regression |
| Pro Fishing Challenge | Black after the DSP crash fix (0157) | Crashes at `dsp_emu.c.inc:35`, illegal DSP `0x0c1890` | Upstream limitation; XGrid now gets past the crash |

The CHD SHA-1 and XBE checks rule out simple container corruption; they do not
prove the payload matches a Redump set, so a bad dump remains possible for any
title with no second copy. The practical result is the same: none of the seven
is an XGrid render regression, and no XGrid fix is indicated by this pass.

## Release gate

Run the matrix on every core or packaging change that can affect boot,
presentation or input. A release must record the tested titles, the host and
renderer, and any `No frame` result in the release notes or the release
checklist. The package verifier (`scripts/package-verify.ps1`) remains the
gate for artifact integrity; this matrix is the gate for emulation evidence.
