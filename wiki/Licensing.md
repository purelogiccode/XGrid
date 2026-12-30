# Licensing

XGrid is free software. Binding texts: `COPYING`, `LICENSE`,
`THIRD_PARTY_NOTICES.md`.

## XGrid

XGrid's own source is **GPL-2.0-or-later**.

## Core

The core began as **xemu 0.8.139** on a **QEMU 10.2** base and is now maintained
as part of XGrid. Files keep their original GPL-2.0, LGPL-2.0/2.1-or-later and
MIT notices. XGrid's additions in `core/xgrid-core/` are GPL-2.0-or-later;
original edit provenance is recorded in `core/xemu-patches/`.

## Fallback core

`core/xbased/` is a trimmed source import of xbased 1.4.10 with xbased's
dashboard and front-end UI removed, licensed **GPL-3.0-or-later** (per-file
third-party notices under `core/xbased/licenses/`). It builds as its own
`XGridCore2.exe` executable (under `core/xgrid2/`) and is not linked with the
xemu/QEMU core. Provenance is in `core/xbased/XGRID-PROVENANCE.md`; XGrid
edits are recorded in `core/xbased-patches/`.

## Third parties

| Component | License |
| --- | --- |
| xemu / QEMU | GPL-2.0 family, LGPL, MIT per file |
| libchdr | BSD-3-Clause |
| libCCI | GPL-2.0-or-later |
| xemu-Playtest-v2 / XPSemu-Chihiro | GPL-2.0 overall; LGPL/BSD per file |
| LZ4 | BSD-2-Clause |
| Avalonia | MIT |
| CommunityToolkit.Mvvm | MIT |
| Serilog | Apache-2.0 |
| Silk.NET.OpenGL / XISOSharp / CHDSharp | MIT |
| chihiro-netboot | MIT (format reference) |
| RenderDoc in-application API header | MIT (no RenderDoc runtime bundled) |
| librashader C headers | MIT |
| librashader runtime | MPL-2.0 (loaded dynamically, not linked; shipped in Windows packages) |
| libretro slang-shaders CRT presets | GPL-2.0-or-later, MIT and public domain per file |
| XBMC4Xbox trainer helpers (Team XBMC / Team Xored) | GPL-2.0-or-later (guest `.xbtf` helper routines in both cores) |
| stb_image 2.30 (Sean Barrett) | Public domain or MIT (PNG decode for replacement texture packs) |

The complete list is `THIRD_PARTY_NOTICES.md`.

## Combined Windows package

The Windows archive redistributes the core's runtime DLLs. Some are
LGPL-3.0-or-later, so the combined distribution is made under
GPL-3.0-or-later where those libraries are included. The GPL-2.0-only xemu/QEMU
files are used under GPL-2.0, which that combination permits.

## Linux package

The Linux archive redistributes the standalone core and its `LICENSE.txt`. The
core links the host's system libraries rather than bundling them.

## Firmware and games

XGrid ships none. The GPL does not grant rights to Microsoft's firmware or game
content.

## Redistribution

Include `COPYING`, `LICENSE`, `THIRD_PARTY_NOTICES.md` and `licenses/`; provide
the corresponding source including `core/` and `core/xemu-patches/`; do not add
firmware or game data.

Full page: [Licensing](https://github.com/purelogiccode/XGrid/blob/master/docs/legal/licensing.md)
and [Release licensing](https://github.com/purelogiccode/XGrid/blob/master/docs/legal/release-licensing.md).
