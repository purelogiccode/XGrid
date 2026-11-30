# Compatibility matrix

This page records the release-gate boot matrix for **0.3.0** (2026-11-30). It is
evidence for the packaged core, not a claim that every scene in every title
works.

## Scope

Ten retail titles make up the matrix; each target was run for the rows shown
below. The packaged bundles and the same boot chain are used everywhere:

| Target | Host | Renderer |
| --- | --- | --- |
| Windows x64 | Windows 11, Ryzen 9 7900, RTX 4070 | OpenGL (hardware) |
| Windows ARM64 | Windows 11 ARM64, Azure Cobalt 100 | OpenGL 4.6 via Mesa llvmpipe 26.3.1 (test only) |
| Linux x64 | Ubuntu 24.04 under WSL2, Ryzen 9 7900 | OpenGL via Xvfb + llvmpipe |
| Linux ARM64 | Ubuntu 24.04, Azure Cobalt 100 | OpenGL via Xvfb + llvmpipe |
| macOS arm64 | macOS 26.6.2, Apple M5 Pro virtual | OpenGL (Apple paravirtual GPU) |

The Azure Windows ARM64 VM has no hardware OpenGL 4.0 driver. Mesa
llvmpipe is placed beside the packaged app for this test only; the release core
and its renderer selection are unchanged. Real ARM64 hardware with a vendor
OpenGL 4.x driver was not available for this pass.

Each run uses the same 128 MB-capable boot chain: `Complex_4627.bin`,
`mcpx_1.0.bin`, `eeprom.bin` and the standard dashboard HDD image. The title is
started from its CHD image. Evidence is a screenshot of the core's own picture
after 45–60 seconds, not a shell canvas or a window thumbnail.

## Results

| Title | Windows x64 | Windows ARM64 | Linux x64 | Linux ARM64 | macOS arm64 |
| --- | --- | --- | --- | --- | --- |
| Smashing Drive (USA) | Pass | Pass | Pass | Pass | Pass |
| Ultra Bust-A-Move (USA) | Pass | Pass | Pass | Pass | Pass |
| AMF Bowling 2004 (USA) | Pass | Not run | Pass | Not run | Not run |
| Grooverider - Slot Car Thunder (USA) | Pass | Not run | Pass | Not run | Not run |
| Mojo! (USA) | Pass | Not run | Pass | Not run | Not run |
| Xbox Live Arcade (USA) | Pass | Not run | Pass | Not run | Not run |
| Ford Racing 2 (USA) | Pass | Pass | Pass | Pass | Pass |
| BlowOut (USA) | Pass | Not run | Pass | Not run | Not run |
| Tom and Jerry in War of the Whiskers (USA) | Pass | Not run | Pass | Not run | Not run |
| Namco Museum 50th Anniversary (USA) | Pass | Not run | Pass | Not run | Not run |

`Pass` means the packaged core started the title and presented a non-blank
picture at the publisher logo, title screen or in-game frame. `Not run` is not a
failure; those rows were outside the smaller ARM and macOS pass.

Totals: Windows x64 **10/10**, Windows ARM64 **3/3**, Linux x64 **10/10**,
Linux ARM64 **3/3**, macOS arm64 **3/3**.

## Input and save states

- **Input:** the `START`/`A` probe changed the presented picture on all ten
  Windows x64 rows. On the ARM and macOS subset it changed for Smashing Drive
  and Ford Racing 2; Ultra Bust-A-Move's publisher logo is static.
- **Save states:** slot 1 save and load passed on Windows x64 and Windows ARM64
  with Smashing Drive, Ultra Bust-A-Move and Ford Racing 2. The shell reported
  the core's `save state Save slot 1: ok` and `Load slot 1: ok` messages.
- Linux and macOS use the separate-process core; the snapshot ABI is
  Windows-only, so save states were not tested there. This is the documented
  [platform limitation](compatibility.md#known-limitations), not a regression.

## Reproduce

The harnesses are in `scripts/` and take the packaged bundle, firmware, HDD and
disc paths:

```powershell
pwsh -File scripts/compat-shell-check.ps1 -Disc <chd> -Hdd <qcow2> -InputProbe -SaveState
```

```bash
bash scripts/compat-core-check.sh --bundle <bundle> --firmware <dir> \
  --hdd <qcow2> --disc <chd> --name "<title>" --out <dir> --seconds 45
```

```bash
bash scripts/compat-core-check-macos.sh --bundle <app>/Contents/MacOS \
  --firmware <dir> --hdd <qcow2> --disc <chd> --name "<title>" --out <dir>
```

The test images and firmware are local user data; they are not part of the
repository or the release.

## Release gate

Run the matrix on every core or packaging change that can affect boot,
presentation or input. A release must record the tested titles, the host and
renderer, and any `No frame` result in the release notes or the release
checklist. The package verifier (`scripts/package-verify.ps1`) remains the
gate for artifact integrity; this matrix is the gate for emulation evidence.
