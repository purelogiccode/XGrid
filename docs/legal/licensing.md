# Licensing

XGrid is free software. This page is a summary; the binding texts are `COPYING`,
`LICENSE` and `THIRD_PARTY_NOTICES.md`.

## XGrid

XGrid's own source is licensed under the **GNU General Public License, version 2
or later** (GPL-2.0-or-later).

## The emulation core

The core began from the **xemu 0.8.139** codebase and its **QEMU 10.2** base and
is now maintained as part of XGrid. Those files keep their original per-file
notices:

- GPL-2.0 / GPL-2.0-or-later;
- LGPL-2.0-or-later;
- LGPL-2.1-or-later;
- MIT.

XGrid's additions in `core/xgrid-core/` are GPL-2.0-or-later. Edits to upstream
files are recorded in `core/xemu-patches/`.

## The fallback core

`core/xbased/` is a trimmed source import of **xbased 1.4.10** with xbased's
dashboard and front-end UI removed (provenance in
`core/xbased/XGRID-PROVENANCE.md`; changes in `core/xbased-patches/`). It and
the XGrid host around it are **GPL-3.0-or-later**; the third-party parts keep
the notices under `core/xbased/licenses/`. The fallback core is built as its
own executable (`XGridCore2.exe`) and is not linked with the xemu/QEMU core or
the shell. XGrid's own code remains GPL-2.0-or-later, which can be used under
GPL-3.0-or-later where the fallback core is distributed with it. Changes to
files under `core/xbased/` are recorded in `core/xbased-patches/`.

## Third-party components

| Component | License | Role |
| --- | --- | --- |
| xemu / QEMU | GPL-2.0 family, LGPL, MIT per file | Emulation core. |
| xbased 1.4.10 | GPL-3.0-or-later; LGPL-2.1+/GPL-2.0+/BSD-3-Clause/MIT per file | Fallback emulation core under `core/xbased/` (trimmed to the core; dashboard/UI removed), built as a separate executable. |
| xemu-modern-gui 2.6 | GPL-2.0 overall; per-file LGPL-2.1+/GPL-2.0+ (compatible) | Reference only for the optional CPU clock cap concept and its 1.45-cycles-per-instruction timing heuristic; XGrid's pacing implementations in `core/xgrid-core/cpu/` and `core/xbased/native/cpu/` are independent. |
| libchdr | BSD-3-Clause | CHD decoding (`block/xgridchd.c`) and the Chihiro direct source mount (`chihiro/xgrid-chihiro-disc.c`). |
| libCCI | GPL-2.0-or-later | CCI header/index and LZ4 sector decoding (`block/xgridcci.c`). |
| NVIDIA NVENC API header (`ffnvcodec` 13.0) | MIT | Runtime-loaded NVENC interface definitions for hardware H.264/AV1 recording (`record/xgrid-record-nvenc.c`); no NVIDIA runtime is redistributed. |
| AMD AMF headers (1.5.3) | MIT | Runtime-loaded AMF interface definitions for hardware H.264/AV1 recording (`record/xgrid-record-amf.c`); no AMD runtime is redistributed. |
| Intel oneVPL headers (2.17) | MIT | Runtime-loaded oneVPL interface definitions for hardware H.264/AV1 recording (`record/xgrid-record-qsv.c`); no Intel runtime is redistributed. |
| RenderDoc in-application API header (1.6.0) | MIT | Opt-in RenderDoc frame-capture API declarations for the core renderer hook (`hw/xbox/nv2a/pgraph/debug_renderdoc.c`); no RenderDoc runtime is linked or redistributed. |
| librashader C headers (0.12.0) | MIT | Runtime-loaded Vulkan shader-preset interface definitions under `core/xgrid-core/thirdparty/librashader/`; no librashader runtime is committed or linked. |
| librashader runtime | MPL-2.0 | Dynamically loaded Vulkan shader-preset runtime (`.dll`/`.so`/`.dylib`); shipped in official Windows packages, optional elsewhere, and always a separate replaceable library. |
| stb_image | 2.30 (public domain or MIT; Copyright Sean Barrett) | PNG decoding for PNG/DDS replacement texture packs in `core/xgrid-core/textures/xgrid-texture-packs.c`; vendored under `core/xgrid-core/thirdparty/stb_image/`. |
| libretro slang-shaders presets | GPL-2.0-or-later, public domain and MIT per file | Bundled CRT and video-signal presets under `core/xgrid-core/presets/`; notices and provenance in `core/xgrid-core/presets/README.md`. |
| AMD FidelityFX Super Resolution 1.0 | MIT | EASU/RCAS shader algorithms adapted for the GPU final blit. |
| XBMC4Xbox trainer helpers (Team XBMC / Team Xored) | GPL-2.0-or-later | Guest x86 `.xbtf` helper routines in `core/xgrid-core/trainers/xgrid-trainer-helpers.h` (and xbased's existing `core/xbased/native/core/xcheat_toys.h`); copied as-is with provenance, GPL-2.0-or-later compatible with both cores. |
| Bochs SSE reciprocal tables | LGPL-2.1-or-later | Pentium III `RCPSS/RCPPS/RSQRTSS/RSQRTPS` approximation tables in `core/xgrid-core/cpu/xgrid-p3-tables.h`; the XGrid model in `xgrid-p3-approx.h` is GPL-2.0-or-later. |
| xemu-Playtest-v2 / XPSemu-Chihiro | GPL-2.0 overall; LGPL-2.0/2.1-or-later and BSD-3-Clause per file | Sega Chihiro machine under `hw/xbox/chihiro/`, the memory-backed block driver, their integration and the core-native direct source mount. |
| LZ4 | BSD-2-Clause | CCI block compression (host library). |
| xxHash | BSD-2-Clause | Hash tables in the QEMU utility library; `libxxhash.dll` on Windows. |
| Avalonia | MIT | Desktop UI framework. |
| CommunityToolkit.Mvvm | MIT | MVVM helpers. |
| Serilog and its console/file/debug sinks | Apache-2.0 | Structured diagnostic logging. |
| Silk.NET.OpenGL | MIT | Managed OpenGL bindings in the oracle. |
| XISOSharp | MIT | XDVDFS reader adapter. |
| CHDSharp | MIT | Managed CHD reader in the oracle and the Chihiro GD-ROM converter. |
| chihiro-netboot | MIT | Format reference for the in-tree Chihiro Redump GD-ROM converter and the core-native direct source mount. |
| 5DO | FreeDO modified LGPL-2.1 | Locale set and shared UI translations used to seed the XGrid locale catalogs. No 5DO emulator code is included. |
| SDL3, GLib, OpenSSL, libcurl, libusb, zstd and other core DLLs | see notices | Redistributed with the Windows core and Linux AppImage packages, and inside the macOS app; the Linux archive links the host copies. |

The complete list, including every runtime DLL and ported file, is
`THIRD_PARTY_NOTICES.md`. The hardware encoder runtimes (NVENC/CUDA, AMF,
oneVPL and VideoToolbox) are loaded at run time from the host OS and driver;
XGrid does not link, bundle or redistribute vendor runtime libraries.

## Combined Windows package

The Windows bundle redistributes the validation CLI and the core's runtime DLLs. Some of them
are LGPL-3.0-or-later (`libidn2`, `libunistring`). Because XGrid's own code is
GPL-2.0-or-later, the combined distribution is made under GPL-3.0-or-later where
those libraries are included; the GPL-2.0-only xemu/QEMU files are used under
GPL-2.0, which that combination permits. Serilog and its sinks are Apache-2.0,
which is compatible with the same GPL-3.0-or-later combination.

When the bundle includes the xbased fallback core, that core is a separate
`XGridCore2.exe` program under GPL-3.0-or-later. It is not linked with the
GPL-2.0-only xemu/QEMU files; the package as a whole includes GPL-3.0-or-later
components and ships their source and notices (`core/xbased/`, its `COPYING`
and `licenses/`).

## Linux core package

The Linux AppImage and the macOS application bundle redistribute the validation
CLI, the standalone `xemu` core and its non-system libraries. Those libraries keep their own
licenses; the combined distribution remains GPL-2.0-or-later.

## Linux archive

The Linux archive redistributes the standalone `XGrid.Cli` validation CLI, the
`xemu` core and its generated `LICENSE.txt`. The core links the host's system libraries rather than
bundling them, so those libraries are not part of the archive. The core source is
the tracked `core/` tree; the GPL-2.0-or-later terms cover XGrid's additions and
the xemu/QEMU files keep their per-file notices.

If you redistribute XGrid binaries:

- include `COPYING`, `LICENSE`, `THIRD_PARTY_NOTICES.md` and the `licenses/`
  texts;
- provide the corresponding source, including `core/` and
  `core/xemu-patches/` (see [Source availability](source-availability.md));
- do not add firmware, BIOS images, EEPROMs or game data.

## Firmware and game data

XGrid ships none. Users are responsible for the firmware and disc images they
use. The GPL does not grant rights to Microsoft's firmware or game content.

## No warranty

XGrid is distributed in the hope that it will be useful, but **without any
warranty**, without even the implied warranty of merchantability or fitness for a
particular purpose. See `COPYING`.

## Porting and provenance

Ported code keeps its original copyright and license notice and is recorded in
`THIRD_PARTY_NOTICES.md`. The workflow is
[Porting and provenance](porting-policy.md).

## Not legal advice

This page summarizes the project's licensing posture. If you intend to
redistribute XGrid commercially or under a different license, review the actual
license texts and, where appropriate, obtain legal advice.

## Related pages

- [Release licensing](release-licensing.md)
- [Source availability](source-availability.md)
- [Privacy and data](privacy.md)
