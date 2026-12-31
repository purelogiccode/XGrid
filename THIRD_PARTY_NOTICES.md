# Third-party notices and porting provenance

XGrid's own source is distributed under the GNU General Public License,
version 2 or later (`COPYING`, `LICENSE`).  The vendored xemu tree under
`core/` keeps its own per-file GPL-2.0, LGPL-2.0-or-later, LGPL-2.1-or-later
and MIT notices.  This file records the reference projects used for facts and
for ported source code, and the license of each.  A ported file carries its own
SPDX identifier and the original copyright notice at the top of the file.

`References2/` is a development-only reference tree.  It is not part of the
XGrid build and is not redistributed with XGrid.

The version and provenance inventory for the native tree is
`core/dependencies.json`; the Windows build-host package set is
`core/msys2-packages.lock`.  Keep this file and those records in sync when a
dependency or its license changes.

## Reference projects

| Project | Version / snapshot | Upstream | License | Use in XGrid |
|---|---|---|---|---|
| xemu | **0.8.139 (vendored at `core/`)** | https://github.com/xemu-project/xemu | GPL-2.0 overall; per-file LGPL-2+, MIT, GPL-2+ | The maintained emulation core, tracked in `core/`. XGrid additions are in `core/xgrid-core/`; upstream edits are recorded in `core/xemu-patches/`. The APU DSP port is derived from `hw/xbox/mcpx/apu/dsp/` (GPL-2+). |
| QEMU (xemu base) | 10.2.0 (via xemu 0.8.139) | https://www.qemu.org | GPL-2.0; some files GPL-2.0-or-later | The xemu codebase, including its QEMU 10.2.0 base, is the maintained emulation core and is built from `core/`. QEMU is not linked as a separate library. |
| xemu-Playtest-v2 | local snapshot, QEMU 10.2.0 base | no upstream URL recorded | GPL-2.0 overall; per-file LGPL-2+, MIT, GPL-2+ | The Sega Chihiro machine under `core/hw/xbox/chihiro/`, the memory-backed block driver (`core/block/blkmemory.c`) and their integration are ported from this snapshot. Original copyright and license notices are kept per file; the edits to upstream xemu files are recorded in `core/xemu-patches/0018-core-chihiro.patch`. |
| XPSemu-Chihiro | alpha 2 | https://github.com/ZiZc3/XPSemu (unofficial fork) | GPL-2.0 overall; per-file LGPL-2+, BSD-3-Clause (MAME DES routines) | Cross-check and later Chihiro fixes; the ported files carry the notices of their original authors, including Réda Chérif-Touil and the MAME `naomigd.cpp` DES routines. |
| Cxbx-Reloaded | master | https://github.com/Cxbx-Reloaded/Cxbx-Reloaded | GPL-2.0 (some files LGPL-2) | Facts and, where useful, ported source. |
| rpcs3 | 0.0.44 | https://github.com/RPCS3/rpcs3 | GPL-2.0 (mostly per-file GPL-2.0-only) | Host integration facts: the display-sleep prevention platform calls (`display_sleep_control.cpp`) and Linux GameMode request (`gamemode_control.cpp`) informed the shell services; no rpcs3 code is copied. |
| xqemu | master | https://github.com/xqemu/xqemu | GPL-2.0 (mixed per-file) | Facts and, where useful, ported source. |
| xbased | 1.4.10 (imported at `core/xbased/`) | https://github.com/crazyriddler/xbased | **GPL-3.0-or-later** (GPL-3.0 in the upstream badge; per-file LGPL-2.1+, GPL-2.0+, BSD-3-Clause, MIT and public-domain notices in `core/xbased/licenses/`) | The fallback emulation core for titles that do not run well on the xemu-lineage core. Imported at `core/xbased/` with xbased's dashboard and front-end UI removed (provenance in `core/xbased/XGRID-PROVENANCE.md`, edits in `core/xbased-patches/`) and built as its own `XGridCore2.exe` executable under `core/xgrid2/`, separate from the xemu/QEMU core. Earlier 1.2.3/1.4.7 snapshots also informed the community mod format behavior (IPS/JMP `APPEND:`, `mod.txt` `refresh:` and `[$u\...]` title-update sections, scripted cheats). |
| xemu-modern-gui | 2.6 (local snapshot in `References2/`) | https://github.com/Prodigy488/xemu-modern-gui | GPL-2.0 overall; per-file LGPL-2.1-or-later/GPL-2.0-or-later (compatible) | Reference for the optional CPU clock cap concept and its 1.45-cycles-per-instruction timing-model heuristic. The pacing implementations in `core/xgrid-core/cpu/xgrid-cpu-pace.*` and `core/xbased/native/cpu/cpu_pace.*` are independent implementations with tests; no source code was copied. |
| Bochs | `cpu/sse_rcp.cc` | https://github.com/bochs-emu/Bochs | LGPL-2.1-or-later (table values; Copyright (c) 2003-2018 Stanislav Shwartsman) | Pentium III `RCPSS/RCPPS/RSQRTSS/RSQRTPS` lookup tables in `core/xgrid-core/cpu/xgrid-p3-tables.h`, used by `core/xgrid-core/cpu/xgrid-p3-approx.h` and the TCG i386 SSE helpers (`core/xemu-patches/0233-tcg-i386-p3-recip-rsqrt.patch`). |
| envytools | master | https://github.com/envytools/envytools | MIT | Facts, register/method tables, GPU docs. |
| AMD FidelityFX Super Resolution 1.0 | v1.20210629 | https://github.com/GPUOpen-Effects/FidelityFX-FSR | MIT | EASU/RCAS shader algorithms adapted for the core's GPU final blit; the implementation is recorded in `core/xemu-patches/0027-ui-more-gpu-filters.patch`. |
| nv2a-trace | master | https://github.com/XboxDev/nv2a-trace | MIT | Facts, pushbuffer decoder, texture-format tables. |
| XboxDevWiki | offline dump 2026-10-12 | https://xboxdevwiki.net | No license declared | Facts only. |
| Copetti, "Xbox Architecture" | local snapshot | https://www.copetti.org/writings/consoles/xbox/ | CC BY 4.0 (attribution required) | Documentation orientation only. |
| 5DO | local snapshot (`D:\repos\CSharp_5DO`) | local sibling project | FreeDO modified GNU LGPL-2.1 | The UI locale set and exact shared UI translations used to seed the XGrid locale catalogs. No 5DO emulator code, firmware, BIOS or game data is included. |

### Community mods and scripted cheats

`core/xgrid-core/block/xgrid-mods.c`, `xgrid-mod-image.c`, `xgrid-mods-runtime.c`,
`xgrid-hdd-patches.c`, `xgrid-hdd-mods.c`, `xgrid-title-update.c` and
`core/xgrid-core/cheats/xgrid-cheats.c` are independent GPL-2.0-or-later
implementations of the documented IPS, Jay's Magic Patcher `.JMP` (including
`APPEND:`), `mod.txt`/`files/` overlay (including `refresh:` and `[$u\...]`
title-update sections) and `cheats.txt` script-line formats. The xbased 1.4.7
snapshot in `References2/` (GPL-3.0) was used as a reference for format facts
and architecture only (`mods/README.md`, `mod_jmp.c`, `mods.c`, `win_mods.c`);
no xbased source was copied. All tests use synthetic disc images, patches and
memory fixtures.

### Xbox console trainers

`core/xgrid-core/trainers/xgrid-trainers.c`, `xgrid-trainers.h` and
`xgrid-trainer-helpers.h` implement Xbox scene `.etm`/`.xbtf` trainer parsing
and injection into the primary core's in-memory XBE overlay. The file format
implementation is independent GPL-2.0-or-later XGrid code. The guest x86
helper routines in `xgrid-trainer-helpers.h` (SMBus write, code patch and hook,
in-game keys and LCD stubs) are the GPL-2.0-or-later guest bytes from
XBMC4Xbox's trainer support (Team XBMC, loader donated by Team Xored), copied
as-is with their provenance notice. Core2 uses xbased's own GPL-3.0-or-later
trainer loader (`core/xbased/native/core/xcheat.c`) and the same XBMC4Xbox
helper routines already present in `core/xbased/native/core/xcheat_toys.h`.
All tests use synthetic trainer files; no trainer or game data is bundled.

### Texture packs

`core/xgrid-core/textures/xgrid-texture-packs.c`, `xgrid-texture-packs.h` and
`stb_image_impl.c` implement the shared per-title PNG/DDS replacement texture
loader, canonical Xbox format decoder, FNV-1a texture identity and canonical
PNG dumps used by both cores' texture upload paths. The XGrid implementation is
GPL-2.0-or-later. PNG decoding uses the vendored **stb_image 2.30** single
header (`core/xgrid-core/thirdparty/stb_image/stb_image.h`, public domain or MIT,
Copyright Sean Barrett); PNG dumping uses the existing stb_image_write 1.16
header. DDS mask and DXT1/3/5 decoding is independent XGrid code. All tests use
synthetic images and pack fixtures; no texture pack or game data is bundled.

### Save and content import

The managed EEPROM and BIOS certificate-key readers, save signature
re-signer, MAC-bound save re-encryption and `ContentMeta.xbx` signer in
`src/XGrid.XboxFs/` are independent C# implementations of the documented Xbox
storage and signature formats. Format facts came from XboxDevWiki, xemu's
EEPROM generation (`core/hw/xbox/eeprom_generation.c`), Cxbx-Reloaded and the
behavior review of xbased's `xemu_import.c` (GPL-3.0, used as reference only; no
xbased source was copied). Blowfish, Mersenne Twister and SHA-1/HMAC/RC4 follow
their published specifications.

## Bundled media assets

| Asset | Source | Terms |
|---|---|---|
| `src/XGrid.Frontend.Avalonia/Assets/audio/shutter.wav` | `CSharp_SimpleLauncher/SimpleLauncher/audio/shutter.mp3`, provided by the project owner | Project-owned asset; trimmed and transcoded to a mono 48 kHz PCM WAV for the screenshot notification. |
| `core/xgrid-core/presets/` | [libretro/slang-shaders](https://github.com/libretro/slang-shaders) commit `16d0b66f03744185bdeb674e068f7702047942e6` | Per-file notices retained: GPL-2.0-or-later (`crt-guest-advanced`, `crt-geom`, and DariusG's `signal/shaders/ntsc-simple.slang`), public domain (`crt-lottes`), MIT (`crt-beam-simulator`); LUT data accompanies the guest preset. `crt/shaders/guest/advanced/stock.slang` is an original XGrid GPL-2.0-or-later passthrough. The four `signal/*.slangp` presets set `u_cable`/`u_pal`/`u_mode` on `ntsc-simple`; the decoupled-guest NTSC/PAL presets whose signal passes lack a license notice are not bundled. See `core/xgrid-core/presets/README.md`. |

## The emulation core (decision A, 2026-11-23)

XGrid runs the **xemu 0.8.139 codebase** (QEMU 10.2.0 base, GPL-2.0) as its
emulation core. The tree is committed under `core/`; XGrid's own core
additions live in `core/xgrid-core/` and the edits to upstream files are
recorded in `core/xemu-patches/`. `References2/xemu-0.8.139` remains the
pristine, read-only oracle and is never modified. The tree builds through
`core/build.sh` (MSYS2/meson), driven by `scripts/build-native-xemu.ps1`; the
solution carries `core/XGrid.Xemu.Tree.csproj` as the build anchor. The
release ships the core source and the patches.

### Sega Chihiro machine

The Sega Chihiro emulation in `core/hw/xbox/chihiro/` is ported from the
xemu-Playtest-v2 / XPSemu-Chihiro snapshots. It is GPL-2.0-compatible:
most files are LGPL-2.0-or-later, `chihiro-pic.*` is LGPL-2.1-or-later
(MAME's `naomi.cpp` tables), and `chihiro-des.*` is BSD-3-Clause
(Olivier Galibert's MAME `naomigd.cpp` DES routines, ported by Réda
Chérif-Touil). Each file keeps its original copyright and SPDX header. The
memory-backed block driver `core/block/blkmemory.c` is GPL-2.0-or-later and
comes from the same lineage (originally espes / IBM). `core/xemu-patches/0018-core-chihiro.patch`
records the changes to the vendored xemu tree.

The Chihiro netboot converters and direct source mount are part of XGrid. The
Redump GD-ROM converter (`src/XGrid.XboxFs/ChihiroRedumpConverter.cs`) and the
core-native mount (`core/xgrid-core/chihiro/xgrid-chihiro-disc.c`, `.h`) are
independent implementations of the format used by the MIT-licensed
`chihiro-netboot` tool (Tovarichtch/chihiro-netboot, based on JayFoxRox's
Chihiro-Tools); their format and DES byte-swap scheme follow that tool, and
its MIT notice is kept in the converter file. XGrid ships no game keys,
GD-ROM data or firmware.

Vendored inside the core additions:

| Package | Version | License | Use |
|---|---|---|---|
| libchdr | 0.3.0 | BSD-3-Clause (Copyright Romain Tisserand) | CHD hunk decoding behind `block/xgridchd.c` and the Chihiro direct source mount (`xgrid-core/chihiro/`); ships its LZMA decoder, zlib/zstd come from the host. |
| libCCI | 0.1.0 | GPL-2.0-or-later (Copyright Team-Resurgent) | CCI header/index and LZ4 sector decoding behind `block/xgridcci.c`; built against the host LZ4. |
| stb_image_write | 1.16 | Public domain OR MIT (Copyright Sean Barrett) | Baseline JPEG encoding for the MJPEG AVI fallback recorder and canonical PNG texture dumps (`xgrid-core/record/`, `xgrid-core/textures/`); vendored as a single header. |
| stb_image | 2.30 | Public domain OR MIT (Copyright Sean Barrett) | PNG decoding for replacement texture packs (`xgrid-core/thirdparty/stb_image/`, `xgrid-core/textures/`); vendored as a single header with PNG-only build flags. |
| x264 | 0.165.r3222.b35605a (host) | GPL-2.0-or-later | H.264 encoding for MP4 recording and instant replay (`xgrid-core/record/`); detected by pkg-config and linked from the host. |
| LZ4 | 1.10.0 (host) | BSD-2-Clause | CCI block decode/encode; linked from the host. |
| NVIDIA NVENC API header (`ffnvcodec`) | 13.0 (2024 header) | MIT (Copyright 2010-2024 NVIDIA Corporation) | Runtime-loaded NVENC interface definitions for the core hardware encoder (`xgrid-core/record/xgrid-record-nvenc.c`); `nvEncodeAPI.h` and its `LICENSE` are vendored under `core/xgrid-core/thirdparty/ffnvcodec/`. |
| AMD AMF headers | 1.5.3 | MIT (Copyright 2016 Advanced Micro Devices, Inc.; includes AMD's media-technology notice) | Runtime-loaded AMF interface definitions for the core H.264/AV1 encoder (`xgrid-core/record/xgrid-record-amf.c`); the selected headers and `LICENSE` are vendored under `core/xgrid-core/thirdparty/amf/`. |
| Intel oneVPL headers | 2.17 | MIT (Copyright 2020 Intel Corporation) | Runtime-loaded oneVPL interface definitions for the core QSV encoder (`xgrid-core/record/xgrid-record-qsv.c`); the selected headers and `LICENSE` are vendored under `core/xgrid-core/thirdparty/vpl/`. |
| RenderDoc in-application API header | 1.6.0 API (2024 header) | MIT (Copyright 2019-2024 Baldur Karlsson) | Opt-in frame-capture API declarations for the core's NV2A renderer hook (`hw/xbox/nv2a/pgraph/debug_renderdoc.c`); `thirdparty/renderdoc_app.h` is vendored with its notice and no RenderDoc runtime is linked or bundled. |
| librashader C headers | 0.12.0 (API 5, ABI 2) | MIT (Copyright 2022 chyyran) | Runtime-loaded Vulkan shader-preset interface (`ui/xemu-vk-present.cc`); `librashader.h`, `librashader_ld.h` with XGrid's guarded loader hook, and `LICENSE` are vendored under `core/xgrid-core/thirdparty/librashader/`. The librashader runtime is MPL-2.0, loaded dynamically, and is not linked or committed to the repository. |

libchdr's source tree also contains miniz 3.1.2 (MIT) and a single-file zstd
1.6.0 decoder (BSD-3-Clause). The XGrid build compiles the LZMA decoder, uses
host zlib/zstd and uses miniz for ZIP-wrapped Chihiro sources on non-Windows
hosts (Windows uses QEMU's bundled `util/miniz`); the zstd copy remains in the
source tree.

The hardware encoder backends load the vendor runtime at run time from the host
OS or driver (`nvEncodeAPI64.dll`/CUDA, `amfrt64.dll` or `libamfrt64.so.1`,
`libvpl-2.dll` or `libvpl.so.2`, and the macOS VideoToolbox frameworks). XGrid
does not link, bundle or redistribute those vendor runtime libraries.

The Vulkan shader-preset runtime is `librashader` (MPL-2.0,
<https://github.com/SnowflakePowered/librashader>, pinned release
`librashader-v0.12.0`). It is loaded dynamically with `dlopen`/`LoadLibraryW`
from `XGRID_LIBRASHADER`, beside the core (`librashader.dll`,
`librashader.so` or `librashader.dylib`), or through the platform library
search; it is not linked. The official Windows packages run
`scripts/fetch-librashader.ps1` to fetch the pinned `win-x64` or `win-arm64`
release archive (SHA-256 verified) into `core/dist/` and ship
`librashader.dll` beside `XGridCore.exe`. Linux and macOS packages keep the
runtime optional and load a librashader built from the pinned source when
present. The MPL-2.0 runtime remains a separate, replaceable library, its text
ships as `licenses/MPL-2.0.txt`, and the corresponding source is available from
the upstream project at that tag.

### Localization catalogs

The locale set (`de`, `en`, `es`, `fr`, `it`, `ja`, `ko`, `pt-br`, `zh`) and the
matching shared UI translations in `src/XGrid.Localization/Locales/` were seeded
from the sibling 5DO project. XGrid-specific strings were translated separately
and are maintained in this repository. The catalogs contain UI text only; no 5DO
source code, firmware or game data is included. 5DO's FreeDO modified GNU LGPL
notice remains available in that project's `LICENSE` file.

## Runtime libraries redistributed with the native core packages

The `win-x64` and `win-arm64` frontend archives carry the built core under
`core/xgrid/` (`XGridCore.exe`, `xgrid_core.dll`) together with the DLLs they
import, as produced by the MSYS2/MINGW64 build. The Linux AppImages and the
macOS DMG bundle the core's non-system dependencies as well, under
`usr/lib/xgrid/lib` and `XGrid.app/Contents/MacOS/core/xgrid/libs`
respectively, using the platform's library names (`libSDL3.so.0` or
`libSDL3.0.dylib`, and so on). Those binaries are redistributed, so their
licenses are recorded here. The core is GPL-2.0; these are its dependencies,
not separate programs invoked by it.

| Library | Files | License |
|---|---|---|
| SDL3 | `SDL3.dll` | Zlib |
| x264 | `libx264-165.dll` | GPL-2.0-or-later |
| GLib | `libglib-2.0-0.dll` | LGPL-2.1-or-later |
| gettext runtime | `libintl-8.dll` | LGPL-2.1-or-later |
| libiconv | `libiconv-2.dll` | LGPL-2.1-or-later |
| PCRE2 | `libpcre2-8-0.dll` | BSD-3-Clause |
| libepoxy | `libepoxy-0.dll` | MIT |
| libsamplerate | `libsamplerate-0.dll` | BSD-2-Clause |
| libusb | `libusb-1.0.dll` | LGPL-2.1-or-later |
| OpenSSL | `libcrypto-4-x64.dll`, `libssl-4-x64.dll` | Apache-2.0 |
| libcurl | `libcurl-4.dll` | curl license (MIT-like) |
| libssh2 | `libssh2-1.dll` | BSD-3-Clause |
| libslirp | `libslirp-0.dll` | BSD-3-Clause |
| libpcap | `libpcap.dll` | BSD-3-Clause |
| zlib | `libz-1.dll` | Zlib |
| Zstandard | `libzstd.dll` | BSD-3-Clause (dual-licensed with GPL-2.0) |
| LZ4 | `liblz4.dll` | BSD-2-Clause |
| xxHash | `libxxhash.dll` | BSD-2-Clause |
| nghttp2 / nghttp3 / ngtcp2 | `libnghttp2-14.dll`, `libnghttp3-9.dll`, `libngtcp2-16.dll`, `libngtcp2_crypto_ossl-0.dll` | MIT |
| libidn2 | `libidn2-0.dll` | LGPL-3.0-or-later |
| libunistring | `libunistring-5.dll` | LGPL-3.0-or-later |
| libpsl | `libpsl-5.dll` | MIT |
| Brotli | `libbrotlicommon.dll`, `libbrotlidec.dll` | MIT |
| GCC runtime | `libgcc_s_seh-1.dll`, `libstdc++-6.dll` | GPL-3.0-or-later WITH GCC-exception-3.1 |
| winpthreads (mingw-w64) | `libwinpthread-1.dll` | MIT / BSD-3-Clause |

`libidn2` and `libunistring` are LGPL-3.0-or-later. They are compatible because
XGrid's own code and the core additions are **GPL-2.0-or-later**: the combined
work is distributed under GPL-3.0-or-later where those libraries are included.
The core's GPL-2.0-only files (xemu/QEMU) are used under GPL-2.0, which the
GPL-3.0-or-later combination permits.

The xbased fallback core (`core/xbased/`, `XGridCore2.exe`) is
GPL-3.0-or-later and is a separate program, not linked with the xemu/QEMU core
or the shell. It is distributed under GPL-3.0-or-later; XGrid's own source
stays GPL-2.0-or-later, which can be used under GPL-3.0-or-later where the
fallback core is included. Its third-party components keep the notices in
`core/xbased/licenses/` and `core/xbased/LICENSE`.

The license texts for these libraries ship in `licenses/` in every release
archive; `licenses/README.md` maps each component to its text. The copyright
lines are the tables above.

## Shipped license texts

Every archive carries `licenses/` beside `COPYING` and `LICENSE`:

| Text | Covers |
| --- | --- |
| `GPL-2.0.txt` | XGrid, the XGrid core (xemu lineage) and its QEMU base, the ported DSP modules, libCCI |
| `LGPL-2.1.txt` | GLib, gettext, libiconv, libusb, LGPL files inside xemu/QEMU |
| `LGPL-3.0.txt` | libidn2, libunistring |
| `GPL-3.0.txt`, `GCC-exception-3.1.txt` | The GCC runtime DLLs |
| `Apache-2.0.txt` | OpenSSL |
| `MIT.txt` | NuGet runtime dependencies, libepoxy, nghttp2/nghttp3/ngtcp2, libpsl, Brotli, winpthreads, stb_image_write, NVIDIA NVENC API header, AMD AMF headers, Intel oneVPL headers, RenderDoc in-application API header |
| `BSD-2-Clause.txt` | libsamplerate, LZ4, xxHash |
| `BSD-3-Clause.txt` | libchdr, PCRE2, libssh2, libslirp, Zstandard, winpthreads |
| `Zlib.txt` | SDL3, zlib |
| `curl.txt` | libcurl |
| `OFL-1.1.txt` | Inter font |

`scripts/package-verify.ps1` requires every file in the folder in every
archive.

## Earlier native CPU extraction (retired 2026-11-23)

The TCG i386 core from the pinned xemu 0.8.139 tree (QEMU 10.2.0 base),
GPL-2.0, was first extracted behind `libxgridcpu` (XCN0-XCN3). Decision A made
the whole xemu codebase the core, so the shim, its patches and its probes were
removed. That component is no longer built or shipped; the current core source
offer is the one described in "The emulation core" above.

## Runtime and build dependencies

| Package | License | Use |
|---|---|---|
| XISOSharp | MIT | XDVDFS reader (`XGrid.XboxFs`). |
| CHDSharp | MIT | CHD image support (`XGrid.Storage`) and the Chihiro GD-ROM converter (`XGrid.XboxFs`). |
| Silk.NET.OpenGL | MIT | OpenGL backend (`XGrid.GpuGl`). |
| NAudio | MIT | Live WASAPI audio sink (`XGrid.Audio`, Windows). |
| Avalonia (Desktop/Fluent/Inter/Headless) | MIT | Desktop frontend and shell test harness. |
| CommunityToolkit.Mvvm | MIT | Desktop frontend MVVM. |
| Serilog | Apache-2.0 | Structured diagnostic logging (`XGrid.Diagnostics`). |
| Serilog.Sinks.Console / File / Debug | Apache-2.0 | Console, rolling-file and debugger sinks. |
| Iced | MIT | x86 encoder used by the raw JIT. |
| xunit / xunit.runner.visualstudio | Apache-2.0 | Test projects only; not part of the emulator runtime. |
| Meziantou.Analyzer | MIT | Build-time analyzer. |
| Roslynator.Analyzers | Apache-2.0 | Build-time analyzer. |
| BenchmarkDotNet | MIT | Benchmarks. |
| coverlet.collector | MIT | Coverage. |
| Microsoft.NET.Test.Sdk | MIT | Test projects only. |

The Apache-2.0 packages are build/test tooling and are not linked into the
distributed emulator binaries.  Their notices remain in the package sources.

## Network-play lobby compatibility

XGrid's network-play client implements the documented 5DO lobby wire contract:
the HTTP room API, the fixed 48-byte UDP rendezvous/relay datagrams, and the
optional TCP relay handshake. No 5DO source code is copied into XGrid. The
default public lobby is an external service operated separately from XGrid; the
service is emulator-agnostic and relays opaque bytes.

## Porting log

| XGrid module | Source | License | Status |
|---|---|---|---|
| `src/XGrid.Audio/Dsp/DspDma.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/dsp_dma.c` + `dsp_dma.h` + `dsp_dma_regs.h` | LGPL-2+ (xemu file header) | Ported. |
| `src/XGrid.Audio/Dsp/Dsp56300State.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.h` + `dsp_cpu_regs.h` + `dsp.h` + `dsp_internal.h` | GPL-2+ | Ported state/constants. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c` | GPL-2+ | Core state, reset, memory, bootstrap. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.Execution.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c` | GPL-2+ | Instruction fetch/decode, PC, DO/REP, stack, interrupts, effective addresses. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.Alu.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` | GPL-2+ | Accumulator ALU, MAC/MPY families, 24-bit read/limit. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.Instructions.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` | GPL-2+ | Non-parallel instruction handlers. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.ParallelMove.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` | GPL-2+ | Parallel-move handlers (`emu_pm_0`..`emu_pm_8`). |
| `src/XGrid.Audio/Dsp/Dsp56300Opcodes.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c` + `dsp_emu.c.inc` + `dsp_dis.c.inc` + `interp/debug.c` + `interp/debug.h` | GPL-2+ | Decode table (`nonparallel_opcodes`) and ALU dispatch table. |
| `src/XGrid.Audio/Dsp/DspExceptions.cs` | XGrid | GPL-2+ | Fault types for the interpreter (no reference counterpart). |
| `src/XGrid.Audio/Dsp/Dsp56300Arithmetic.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c` | GPL-2+ | Ported 56-bit arithmetic helpers. |
| `src/XGrid.Audio/Dsp/Dsp56300Core.Snapshot.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/dsp_c.c` + `interp/dsp_cpu.h` | GPL-2+ | Complete core state save/restore (the sync-to/from-VM field set). |
| `src/XGrid.Audio/Dsp/McpxApuDsp.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/gp_ep.c` + `gp_ep.h` (LGPL-2+), `dsp.c` + `dsp_c.c` (GPL-2+), `apu/fpconv.h` (LGPL-2+) | GPL-2+ (combined work) | GP/EP sub-windows, `proc_rst_write`, scatter/gather scratch, FIFO rings, peripheral halt/interrupt/DMA, the frame loop, `float_to_24b`. |
| `src/XGrid.Audio/McpxApuDevice.Vp.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/vp/vp.c` + `vp.h` | GPL-2+ (xemu file header) | The voice-processor mix path: the per-frame voice-list walk, both envelopes, PCM/ADPCM buffer and stream fetch through the SSL/SGE tables, resampling, the 8-tap volume/headroom mix into the 32 mix bins, multipass voices. |
| `src/XGrid.Audio/Vp/ApuVpAdpcm.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/vp/adpcm.h` (ADPCM-XQ, Copyright (c) David Bryant) | BSD-3-Clause | The 4-bit ADPCM block decoder (BSD-3-Clause, GPL-compatible; the notice is in the file header). |
| `src/XGrid.Audio/Vp/ApuVpFilters.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/vp/svf.h` (SWH LADSPA plugins, Steve Harris / andy@vellocet, GPLv2) + `hrtf.h` (c) 2025 Matt Borgerson) | GPL-2+ | The state-variable low-pass filter and the 31-tap HRTF filter with interaural delay. |
| `src/XGrid.Audio/Vp/ApuVpFrame.cs` | xemu 0.8.139 `hw/xbox/mcpx/apu/apu_regs.h`, `apu_int.h`, `vp/vp.c`, `apu/fpconv.h` | GPL-2+ | Frame geometry constants and the reference's sample conversions. |
| `src/XGrid.Nv2a/PshCombiner.cs` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/glsl/psh.c`, `pgraph/psh_regs.h` (GPL-2+; itself derived from Cxbx `PixelShader.cpp` and Xeon `XBD3DPixelShader.cpp`) | GPL-2+ | Register-combiner stage decode and evaluation. |
| `src/XGrid.Nv2a/VshProgram.cs` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/glsl/vsh-prog.c` + `vsh-prog.h` + `vsh_regs.h` (GPL-2+; itself derived from Cxbx `VertexShader.cpp` and Dxbx `uPushBuffer.pas`) | GPL-2+ | Transform-program decode and execution. |
| `src/XGrid.Nv2a/VshProgramPlan.cs` | XGrid `VshProgram.cs`, itself ported from xemu 0.8.139 `glsl/vsh-prog.c` | GPL-2+ | Predecoded, allocation-free form of the same program semantics. |
| `src/XGrid.Nv2a/FixedFunctionVertex.cs` | xemu 0.8.137 `hw/xbox/nv2a/pgraph/glsl/vsh-ff.c` + `vsh-ff.h` (LGPL-2+; no semantic delta in 0.8.139) | LGPL-2+ | Fixed-function transform, texgen, lighting and position epilogue. |
| `src/XGrid.Nv2a/FixedFunctionVertexState.cs` | xemu 0.8.137 `hw/xbox/nv2a/pgraph/pgraph.c` + `glsl/vsh.c` + `glsl/vsh.h` (LGPL-2+; no semantic delta in 0.8.139) | LGPL-2+ | Latched fixed-function register state. |
| `src/XGrid.Nv2a/SpecularPowerCurve.cs` | xemu 0.8.137 `hw/xbox/nv2a/pgraph/pgraph.c` `reconstruct_specular_power` (LGPL-2+; no semantic delta in 0.8.139) | LGPL-2+ | Fixed-function specular-exponent reconstruction and coefficient tables. |
| `src/XGrid.Nv2a/S3tcDecoder.cs` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/s3tc.c` + `s3tc.h` | MIT (xemu file header) | DXT1/DXT3/DXT5 block decompression. |
| `src/XGrid.Nv2a/Nv097MethodTable.cs` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/methods.h.inc` + `nv2a_regs.h` | GPL-2+ | Generated handled/declined offset table for the unknown-method counter. |
| `src/XGrid.Nv2a/TextureFormats.cs` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/texture.c`, `pgraph/gl/constants.h`, `pgraph/glsl/psh.c` (`shadow_comparison_map`), `pgraph/util.h` | LGPL-2+ (xemu file headers; included under GPL-2.0 via LGPL §3) | The color-format table, the Y8/AY8/A8/A8Y8/Y16/R6G5B5 word decoders, the YUV conversion, the palette entry, the mip-chain layout, and the depth-texture decode + shadow compare operators. |
| `src/XGrid.Nv2a/Nv2aMmio.cs` (shadow-map path) | xemu 0.8.139 `hw/xbox/nv2a/pgraph/glsl/psh.c` `psh_append_shadowmap` | LGPL-2+ | Sampling and comparison wiring for depth (shadow-map) texture stages. |
| `src/XGrid.Nv2a/Nv2aMmio.cs` (occlusion reports) | xemu 0.8.139 `hw/xbox/nv2a/pgraph/gl/reports.c` + `pgraph.c` `pgraph_write_zpass_pixel_cnt_report` | LGPL-2+ | ZPASS_PIXEL_CNT report semantics and the 16-byte report block layout. |
| `src/XGrid.Nv2a/Nv2aMmio.cs` (clear rules) | xemu 0.8.139 `hw/xbox/nv2a/pgraph/pgraph.c` `pgraph_get_clear_color`/`pgraph_get_clear_depth_stencil_value` + `pgraph/gl/draw.c` `pgraph_gl_clear_surface` | LGPL-2+ | Color clear normalization and the per-channel / per-field clear masks. |
| `src/XGrid.GpuGl/GlPgraphBackend.cs` (swizzled surface download) | xemu 0.8.139 `hw/xbox/nv2a/pgraph/gl/surface.c` `surface_download` + `pgraph/swizzle.c` `swizzle_rect` | LGPL-2+ | Render-target FBO to guest-RAM download in the surface Morton layout. |
| `src/XGrid.GpuGl/GlPgraphBackend.cs` (texture identity) | xemu 0.8.139 `hw/xbox/nv2a/pgraph/gl/texture.c` `pgraph_gl_bind_textures` + `qemu/fast-hash.c` (algorithm) | LGPL-2+ | Whole-range texture content hash gated by a guest write stamp, and the complete texture cache key. |
| `tools/texture-oracle/` | xemu 0.8.139 `hw/xbox/nv2a/pgraph/s3tc.c` (compiled at run time, never redistributed) | MIT | Development-only S3TC differential oracle; not part of the build or distribution. |
| `tools/dsp-oracle/` | xemu 0.8.139 `hw/xbox/mcpx/apu/dsp/interp/` (compiled at run time, never redistributed) | GPL-2+ | Development-only differential oracle; not part of the build or distribution. |

When a module is ported, add a row here and a matching entry in
`docs/legal/licensing.md`.
