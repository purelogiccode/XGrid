<p align="center">
  <img src="assets/NewBanner.jpg" width="100%" alt="XGrid — Original Xbox and Chihiro emulator">
</p>

<h1 align="center">XGrid</h1>

<p align="center">
  <strong>Original Xbox emulation, with a desktop shell that feels at home.</strong><br>
  A custom enhanced and patched emulator core, originally derived from
  <a href="https://xemu.app">xemu</a>, with a modern Avalonia application.
</p>

<p align="center">
  <a href="https://github.com/purelogiccode/XGrid/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/purelogiccode/XGrid/actions/workflows/ci.yml/badge.svg?branch=master"></a>
  <a href="docs/release-notes/v0.9.0.md"><img alt="Version: 0.9.0 alpha" src="https://img.shields.io/badge/version-0.9.0-blue"></a>
  <a href="COPYING"><img alt="License: GPL-2.0-or-later" src="https://img.shields.io/badge/license-GPL--2.0--or--later-blue.svg"></a>
  <a href="https://purelogiccode.github.io/XGrid/compatibility.html"><img alt="Render gallery" src="https://img.shields.io/badge/gallery-render%20proofs-2E7D32"></a>
  <img alt="Status: alpha" src="https://img.shields.io/badge/status-alpha-orange">
</p>

<p align="center">
  <img alt=".NET 11" src="https://img.shields.io/badge/.NET-11-512BD4">
  <img alt="Avalonia 12.2" src="https://img.shields.io/badge/Avalonia-12.2-8B44AC">
  <a href="core/XEMU_VERSION"><img alt="Core: XGrid custom / xemu 0.8.139 lineage" src="https://img.shields.io/badge/core-XGrid%20custom%20%2F%20xemu%200.8.139%20lineage-2E7D32"></a>
  <img alt="Platforms: Windows, Linux" src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux-lightgrey">
</p>

<p align="center">
  <a href="https://github.com/purelogiccode/XGrid/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/purelogiccode/XGrid?style=flat"></a>
  <a href="https://github.com/purelogiccode/XGrid/network/members"><img alt="GitHub forks" src="https://img.shields.io/github/forks/purelogiccode/XGrid?style=flat"></a>
  <a href="https://github.com/purelogiccode/XGrid/issues"><img alt="Open issues" src="https://img.shields.io/github/issues/purelogiccode/XGrid"></a>
  <a href="docs/index.md"><img alt="Documentation" src="https://img.shields.io/badge/docs-read%20the%20manual-3DAEE9"></a>
</p>

---

XGrid is a desktop Xbox emulator built around a **custom, enhanced, and patched
core**. The core began as **xemu 0.8.139**, but it now lives in this repository
as part of XGrid and **will evolve separately from the original xemu codebase**.
It is not a stock xemu build, and future XGrid core changes are not tied to
upstream xemu releases.

Up to four XGrid instances can play **Xbox System Link** titles over the
internet through a lobby room, with room slots, ready state, per-console local
player counts, local DHCP/ARP bridging and per-pair direct-or-host-star-relay
UDP transport. A two-cabinet **Chihiro link** uses the same lobby room flow over
the TCP relay. See [Network play](docs/guides/network-play.md).

The emulator itself — QEMU TCG, the NV2A and its renderers, MCPX, the APU/ACI,
IDE, USB and the rest of the Xbox — started from xemu and QEMU. XGrid adds the
library, settings, save states, real-time compressed media, per-title
configuration, diagnostics and packaging that turn a core into a comfortable
application.

> **XGrid is not affiliated with Microsoft or the xemu project.** It ships no
> BIOS, EEPROM, hard-disk image or game data. You must supply your own legally
> obtained files.

**Contents:** [Why XGrid?](#why-xgrid) · [At a glance](#at-a-glance) ·
[The XGrid core](#the-xgrid-core) · [Requirements](#requirements) ·
[Quick start](#quick-start) ·
[Keyboard](#keyboard-essentials) · [Media](#supported-media) ·
[Platforms](#platform-support) · [Documentation](#documentation) ·
[Build](#build-from-source) · [Credits](#credits) · [License](#license)

## Why XGrid?

- **A custom core, not a wrapper.** XGrid owns a patched and enhanced core that
  began from xemu 0.8.139. It is maintained here and will diverge as the project
  grows.
- **A real desktop application.** Library-first layout with an automatic game
  view, plus Settings, Activity and About pages, folder scanning, an
  Xbox/Chihiro platform filter, search, favorites, play time, cover art,
  collections, notes/flags, custom covers, a game info panel and keyboard
  navigation, localized in nine languages.
- **Play compressed media directly.** ISO/XISO, CHD, CCI and ZArchive discs are
  read on demand. There is no extraction or conversion step.
- **Retail images just work.** Optimized XISOs and full Redump images both boot;
  the game partition is detected and mapped to LBA 0 automatically.
- **Save states that belong to the machine.** Four QEMU/xemu slots plus an
  optional automatic session snapshot that resumes when Power On / Off starts
  the dashboard.
- **Memory cards and save data.** Attach or create 8 MB FATX memory units in
  controller expansion slots, then browse, import/export, organize and delete
  saves from the shell.
- **Arcade support.** Sega Chihiro netboot images and direct GD-ROM sources with
  cabinet settings, linked cabinets, card readers, light guns and force feedback.
- **A picture the core owns.** The emulator renders, filters and overlays every
  frame. The shell never copies, filters or redraws the console picture.
- **Per-title settings.** Every graphics option - memory, renderer, filters,
  shader preset and parameters, FXAA, downsampling, crop, anisotropy, pacing,
  HDR and input profile - can be inherited, overridden or reset per game.
- **Built for tinkering.** Command-line overrides, headless runs, JSON reports,
  rolling logs and a searchable Activity page. The portable bundle and installer
  include `XGrid.Cli.exe` beside the shell.

## What's new in 0.9.0

- **Vulkan shader presets:** optional `.slangp` presets run in the core through
  the dynamically loaded librashader 0.12.0 runtime, with four bundled CRT/beam
  presets, parameter tuning and live control-channel updates. Windows packages
  ship `librashader.dll` and the presets; Linux/macOS can load a separately built
  runtime. Presets are presentation-only and excluded from screenshots and
  recordings.
- **Presentation extras:** signed overscan (-20% to 20%), per-edge crop, FXAA,
  GPU downsampling (off, 1x, 2x, 4x) and host anisotropic filtering (0-16x) on
  OpenGL and Vulkan, applied live.
- **Stats overlay and cadence:** a core-drawn 5DO-style statistics panel with
  rolling presented-frame p50/p95/p99/max, dropped frames, cadence and a
  frame-time graph; `STATS` version 10 (240 bytes) publishes the 300-frame window
  to Activity.
- **Auto pacing and gating:** new configurations default the frame-rate limit to
  **Auto** (display refresh, 60 fps fallback), and unchanged pictures are not
  re-presented. **Maximum performance** also turns off anisotropy, FXAA,
  downsampling and shader presets.
- **Expanded per-title graphics:** the full graphics delta including crop,
  anisotropy, FXAA, downsampling and shader preset/parameters with explicit
  **Off** and **Defaults** choices.
- **Update prompt actions:** verified staged updates can **Install now**
  (restart after exit) or **Install on restart** (next exit), besides opening
  the package manually.
- **SDL3 controllers on Windows:** Xbox/XInput and DirectInput/HID PlayStation
  controllers (DualShock/DualSense) use SDL3 when available, with native XInput
  fallback.
- **Faster media, shell and core:** 256-block/16 MiB decoded media cache with
  background prefetch; coalesced statistics polling and lock-free runtime
  settings; Vulkan dynamic state/GPL/hybrid interpreter and async cache workers;
  shared-context OpenGL display/preload; faster CPU/APU/DSP paths; LTO and
  release QOM casts on x64 release cores.
- **Fixes:** storage-lock launch messages, hover-preview startup crash, library
  scan cancellation, recording capture-schedule skip, Vulkan VGA/display/fence
  fixes, multi-pass flip and positive-overscan preset footprint, cadence
  snapshot consistency, Windows poll timer handle leak and older 208-byte
  `STATS` compatibility.

See the [0.9.0 release notes](docs/release-notes/v0.9.0.md) for the details.

## What's new in 0.8.1

- **Complete firmware setup:** the first-run wizard asks for the BIOS, MCPX boot
  ROM, EEPROM and hard-disk images with validation and a localized MCPX
  placeholder.
- **Required-file launch validation:** a missing required file refuses the
  launch before the core starts, names the file in a toast, the status bar and
  the Activity log, and opens Settings.
- **New defaults:** the window startup size is **640x480** and **Skip missed
  frames** is on by default.
- **Donation banner:** an **X** button hides it for the current run; it returns
  after restarting until a donation is confirmed.
- **Packaging:** fixed the stale-output filter in `scripts/package.ps1`.

See the [0.8.1 release notes](docs/release-notes/v0.8.1.md) for the details.

## What's new in 0.8.0

- **Core accuracy and speed:** xemu 0.8.141 NV2A updates (logic ops, YB16YA16
  formats, degenerate primitives, PGRAPH constants and Vulkan occlusion
  queries), clip rectangles, depth clipping, `CLAMP_OGL`, border textures,
  PVIDEO overlay 1/`SIZE_IN`, DVD authentication and cold-RAM dashboard title
  resolution. Fast-forward cycles 1x/4x/8x with clock continuity and APU
  pacing; media gains decoded-block caching/read-ahead, and the core adds auto
  frame limiting, incremental scans, extended diagnostics and opt-in RenderDoc
  capture.
- **TAS studio and recording:** edit `.xgin` timelines with markers, scrubbing,
  rerecording, segment export, input display and deterministic RAM/frame-hash
  verification; hardware H.264/AV1 recording backends with MJPEG AVI fallback.
- **Memory and cheats:** guest-RAM hex viewer, exact/changed and text scans,
  watch list, confirmed freezes and per-title cheat files with patch-format
  import/export.
- **Hard-drive manager:** offline raw/qcow2 HDD browsing and verified FATX
  edits across C/E/F/G/X/Y/Z with backups, restore, folder install and cache
  clearing.
- **Network play and comfort:** four-console System Link rooms with slot
  readiness, local-player counts, direct NAT punching, host-star relay fallback
  and Chihiro TCP links; couch controller navigation and handheld preset.
- **Updates and patches:** staged apply through a detached helper, startup
  handshake, automatic rollback and user-data preservation; signed patch
  catalog with recommended settings and one-click undo; bounded downloads,
  timeouts and scoped GitHub tokens.
- **Reliability and hardening:** synchronized netplay transport, bounded
  signaling, atomic input-recording saves, non-blocking headless presses,
  FATX geometry alignment, ZArchive bounds, Chihiro path/quota checks,
  sanitized GDB scripts, bounded XBE title reads and stricter qcow2 validation.

See [What's new](docs/whatsnew.md) and the
[0.8.0 release notes](docs/release-notes/v0.8.0.md) for the details.

## What's new in 0.7.0

- **Library management:** collections, notes and flags, custom titles and covers,
  a game information panel, render-test badges and hover previews, expanded
  filters/sorts, batch actions, desktop and Start-menu shortcuts and keyboard
  navigation. The curated state is versioned and persisted.
- **Play history:** a dedicated page records what was played, when and for how
  long, separately from the per-game play-time counters.
- **Per-title control:** nullable overrides with inherit/reset and effective
  settings comparison; per-title input profiles and an input test panel;
  per-title save-state slots with names, previews and a boot policy; and a patch
  manager with per-patch toggles, apply order and conflict explanations.
- **Insignia mode:** optional Xbox Live network profile using the core NAT with
  a guest DNS override, a DHCP/DNS/TCP connectivity test, an account link and a
  **Live** badge for 216 supported titles.
- **Comfort and integrations:** auto-pause when minimized or unfocused, a
  configurable shortcut map with core-window forwarding, tray icon, opt-in
  Discord Rich Presence, Steam shortcut writer, and Dark/Light/System themes with
  UI scaling.
- **Diagnostics and updates:** core-fault reports attach the native core's
  diagnostics; the core-drawn overlay adds frame-time/frame-rate graphs, style
  controls and host CPU/thread load; Activity gains filters/export/host load and
  Game info shows shader-cache state. Releases can publish ECDSA P-256 signed
  update manifests verified by the shell and CLI before a download.
- **Headless automation:** `--screenshot-frame` captures at guest flip counts,
  and `--press`, `--press-frame`, `--press-hold-ms` and `--press-pad` script
  timed or frame-based button presses.
- **Compatibility:** the first full render-gallery regression gate covers 1,057
  CHDs with 1,031 render, 26 not render and 0 pending. The 954-title baseline has
  2 fixes and **0 code regressions**.
- **Reliability and data safety:** transiently locked library, play-history and
  save-state files are preserved; title-id migrations merge curation, favorites
  and play time; save states follow the launched guest and validate the XBE
  version. Native dumps, WAV captures and qtest logs are owner-only and keymap
  parsing is bounds-checked.
- **Core:** texture-bounds, DSP interpreter, headless-DXGI and Vulkan readback
  colour fixes; asynchronous recording capture-ring leases; dsp56300 1.0.0 and
  libchdr refresh; macOS portable runtime dylibs. The shell remains usable when
  SDL3 is missing.

See [What's new](docs/whatsnew.md) and the
[0.7.0 release notes](docs/release-notes/v0.7.0.md) for the details.

## What's new in 0.6.0

- **Developer mode and the QEMU gdbstub** from **Settings → Developer**, with a
  loopback-only default, optional paused start and remote debuggers. The same
  controls are available to headless runs as `--gdb`, `--gdb-port`, `--gdb-wait`
  and `--gdb-remote`.
- **XBE symbol mapping** builds a gdb script from the XBE's absolute section
  addresses and a symbol file from the same build. The Developer page also shows
  whether the stub is listening or a debugger is attached.
- **A larger compatibility gallery** with timed 20/30/45/60-second captures,
  resumable second-pass scans, a lightbox and dashboard-only captures rejected
  instead of being presented as gameplay.
- **Timed headless capture** with `--screenshot-at` and `--press-at`, so one run
  can capture several frames and press A at the dashboard.
- **Reliability fixes**: a lost Vulkan device exits cleanly for the OpenGL
  restart, the control-channel connect timeout is observed, and recording files
  are owner-only on POSIX.
- **Fullscreen and focus** follow the core's game window, and managed
  dependencies were refreshed (SDL3 3.4.22, analyzers and test SDK).

See [What's new](docs/whatsnew.md) and the
[0.6.0 release notes](docs/release-notes/v0.6.0.md) for the previous release.

## At a glance

| Area | What you get |
| --- | --- |
| **Core** | XGrid custom core, originally xemu 0.8.139 / QEMU 10.2 TCG i386; NV2A OpenGL/Vulkan/NULL, MCPX, APU/DSP, ACI, IDE/ATAPI, USB/OHCI, SMBus |
| **Shell** | Avalonia 12.2 desktop app: Library, Play history, automatic game view, Settings, Activity, About |
| **Hosting** | Separate core process with its own game window on every host, driven by a local control channel for playback, save states, disc changes, memory units, recording and guest memory |
| **Media** | ISO/XISO, CHD, CCI, ZArchive (entry form or file tree), Chihiro netboot `.bin` and GD-ROM sources, raw/qcow2 HDD |
| **Arcade** | Sega Chihiro media board, DIMM, JVS, card readers, force feedback, two-to-four linked cabinets |
| **Display** | Core-owned top-level game window on every host, 13 GPU presentation filters (nearest through FSR 1.0), optional Vulkan librashader shader presets, FXAA, downsampling, host anisotropy, signed overscan and per-edge crop, colour adjustments, integer scaling, resolution scale, aspect/fit, fullscreen, core-drawn FPS/diagnostics/stats overlays and speed badge |
| **Recording** | Core-side H.264 MP4 recording (MJPEG AVI fallback), `.xgin` input recording/replay selected from the shell; recordings include the core's mixed stereo audio |
| **Audio** | Core audio backends, DSP, HRTF, WAV capture and the Xbox Live Communicator headset on a controller expansion slot with microphone/earpiece switches and 0-200% gain controls |
| **Input** | Keyboard and host-pad mapping for players 1-4 (SDL3 including DirectInput/HID PlayStation gamepads, with native XInput fallback on Windows), radial dead zones, trigger threshold, Y inversion, stick swap and shell-pad rumble |
| **Save data** | Xbox memory units (XMU) in controller expansion slots: attach, create, eject, browse, import/export, create folders, rename and delete saves; per-title save-state slots with previews and a boot-with policy |
| **Quality of life** | Four save-state slots, session resume, Xbox/Chihiro library filter, cached library startup, multiple library roots, favorites, play time, collections, notes and flags, custom titles and covers, game info, render-test badges, keyboard navigation, play history, per-title overrides (including console video flags) and input profiles, EEPROM region/language/video/audio/DVD profiles, screenshots, video recording, auto-pause, tray icon, Discord Rich Presence, Steam shortcuts, Dark/Light/System themes and UI scaling |
| **Patches** | User-supplied per-title JSON patch files matched by XBE title ID and optional certificate version, with per-patch toggles, apply order and conflict reporting |
| **Network play** | Two- to four-console Xbox System Link through the lobby with room slots, ready state, per-console local player counts, DHCP/ARP bridging, per-pair direct NAT punch-through and host-star UDP relay fallback; a two-cabinet Chihiro link over the lobby TCP relay; and the optional Xbox Live (Insignia) profile |
| **Diagnostics** | Serilog rolling logs, Activity page with filters/export and presented-frame cadence, warning/error bug reports with native core diagnostics, optional usage statistics, signed update manifest verification and verified download with staged **Install now** / **Install on restart** actions |
| **Automation** | Session overrides and headless runs with JSON reports for CI and benchmarks; `XGrid.Cli.exe` ships beside the shell in the same portable bundle, installer and version |
| **Platforms** | Windows 10/11 x64 and ARM64 (installer and portable), Linux x64 and ARM64 (archives and AppImages), macOS Apple Silicon (DMG). |

## The XGrid core

The core lives under [`core/`](core/), the XGrid-maintained core tree. It
is **not a pristine upstream checkout**: it is the XGrid-maintained core, and it
is free to evolve independently from xemu from this point forward.

Starting from the xemu 0.8.139 baseline, XGrid has changed the core in these
areas:

| Area | Stock xemu 0.8.139 | XGrid core |
| --- | --- | --- |
| **Hosting** | Standalone `xemu` with its own SDL window | The same standalone core, launched by the shell as a separate process with its own game window on every host; a token-authenticated loopback control channel carries playback, snapshots, disc changes, memory units, recording, input and diagnostics |
| **Disc images** | ISO/XISO and raw block images | ISO/XISO, CHD, CCI and ZArchive, with one XDVDFS detector that maps optimized XISO and retail XGD partitions to LBA 0 |
| **Playback** | No host-facing pause, step or speed API | Shell-driven pause/resume, single-frame step, and 1–8× fast-forward that scales the guest virtual clock and vblank pace together with a core-drawn speed badge |
| **Save states** | Core snapshot UI backed by the HDD image | The same QEMU snapshot machinery exposed through the control channel; raw-HDD and Chihiro launches use a dedicated qcow2 snapshot store |
| **Picture** | Renderer output with no host filter or overlay API | A core-owned chain of 13 presentation filters (nearest through FSR 1.0), optional Vulkan librashader shader presets, FXAA, downsampling, signed overscan and per-edge crop, host anisotropy, final-blit brightness/contrast/saturation/gamma, integer scaling, core-drawn FPS/diagnostics/stats overlays, speed badge, frame-rate cap and frame skip, core-side screenshots, core-side H.264 MP4 recording, and a headless frame sink |
| **Input** | SDL keyboard and gamepad | Plus a four-port shared-memory pad sink with a rumble return path for the shell; Chihiro JVS, light guns, card readers and force feedback |
| **Memory cards** | No host-facing memory-unit API | XMU attach/detach/list through the control channel; `[input.peripherals.*]` restores cards at launch |
| **Tooling** | No host memory API | RAM-only guest memory read/write and a polling change hash through the control channel |
| **Machines** | Xbox | Xbox plus the Sega Chihiro media board, DIMM, JVS, card readers, drive boards and netboard |
| **EEPROM profile** | Fixed North America / NTSC-M generation | Region, language, video standard, video/audio flags and DVD region applied to the existing EEPROM, preserving its keys; the shell resolves auto region from the disc's XBE certificate and supports per-title video flags |
| **Renderers** | OpenGL, Vulkan and NULL | Same three renderers; XGrid owns the presentation filters, the DAC palette and the frame pacer |
| **Audio** | QEMU audio backends | Plus a WASAPI backend, DirectSound device GUID selection, an `-audio-drivers` probe and the Xbox Live Communicator headset on a controller expansion slot with microphone/earpiece enable and gain settings |
| **Build** | Upstream Meson options | `xgrid_vulkan`, Windows ARM64 build support, vendored libchdr/libCCI and dependency locks |

The delta is recorded in
[`core/xemu-patches/`](core/xemu-patches/); XGrid-native modules live in
[`core/xgrid-core/`](core/xgrid-core/). The patch series also removes upstream
code XGrid does not use (the ImGui frontend, the Direct3D 11 backend) and adds
the Chihiro machine, the vendored libchdr/libCCI trees and the core-side
recording, stats, input and presentation modules.

The file-level comparison with pristine xemu 0.8.139 remains available in
[xemu baseline differences](docs/reference/upstream-differences.md). It records
where XGrid started; it is no longer a promise that XGrid will track upstream
release-for-release.

## Requirements

XGrid ships a per-user Windows installer, portable archives for Windows and
Linux, Linux AppImages and a macOS Apple Silicon DMG. The 0.9.0 release bundles
a native core on every supported platform.

### Host

| Host | Requirement |
| --- | --- |
| **OS** | Windows 10/11 x64 or ARM64; Linux x64 or ARM64; macOS 12+ on Apple Silicon. macOS Intel is not supported. |
| **CPU** | A modern x64 or ARM64 processor; QEMU TCG is CPU-intensive |
| **GPU** | OpenGL-capable GPU with current drivers; Vulkan only when the core was built with it |
| **RAM** | 4 GB or more recommended (the guest uses 64 MB, 128 MB or experimental 256 MB) |
| **Storage** | Space for the app, firmware, HDD image and your disc images |

### Original Xbox: required files

XGrid ships no Microsoft firmware, EEPROM, HDD image or game data. A normal Xbox
launch needs all four console files below. The disc is optional only when you
want to boot the dashboard; playing a game also needs a disc image.

| File | Typical name | Size | Required | Purpose |
| --- | --- | --- | --- | --- |
| **BIOS / flash ROM** | `Complex_4627.bin` | 256 KB, 512 KB or 1 MB | **Yes** | Retail Xbox BIOS |
| **MCPX boot ROM** | `mcpx_1.0.bin` | 512 bytes | **Yes** | First-stage boot ROM |
| **EEPROM** | `eeprom.bin` | 256 bytes | **Yes** | Console settings and EEPROM state |
| **Hard-disk image** | `xbox_hdd.qcow2` or `.raw` | varies | **Yes** | Dashboard, saves and save-state storage |
| **Disc image** | `.iso`, `.xiso`, `.chd`, `.cci`, `.zar` | varies | For games | The Xbox game disc |

Configure the four console files in **Settings → System** (the first-run wizard
also asks for them). If a path is empty, XGrid looks for the file beside the
emulator. Use a matched BIOS, EEPROM and HDD set from the same console; a
mismatched set can fail to boot or mount saves. Keep **AV pack** at **HDTV**:
some titles, including Metal Slug 5, do not produce a picture with VGA selected.

### Sega Chihiro: required files

A Chihiro launch uses the Chihiro firmware and a game image instead of the Xbox
HDD, EEPROM and MCPX boot ROM. Put all required firmware files in one folder and
select it in **Settings → System → Sega Chihiro**.

| File | Typical name | Size | Required | Purpose |
| --- | --- | --- | --- | --- |
| **Chihiro Xbox BIOS** | `chihiro_xbox_bios.bin` | 512 KB | **Yes** | Chihiro Xbox BIOS |
| **Media-board flash** | `fpr21042_m29w160et.bin` | 2 MB | **Yes** | SEGABOOT media board |
| **QC board EEPROM** | `ic10_g24lc64.bin` | 8 KB | **Yes** | QC board settings |
| **Baseboard EEPROM** | `ic11_24lc024.bin` | 128 bytes | **Yes** | Cabinet settings and saves |
| **SC board EEPROM** | `pc20_g24lc64.bin` | 8 KB | **Yes** | SC board settings |
| **Network firmware** | `ver1305.bin` | 1 MiB | Optional | Network titles and linked cabinets |
| **Game image** | a `.bin`, `.cue`, `.chd` or `.zip` | varies | **Yes** | Chihiro netboot or GD-ROM source |

XGrid boots Chihiro **FATX `.bin` netboot images** and **direct GD-ROM
sources**. Choose **File → Open Chihiro GD-ROM...** for a cue/bin set, CHD, ZIP
or XBOXOG ISO; the first launch prepares and caches the FATX image, and later
launches reuse it. A GD-ROM needs its matching MAME key ZIP, asked for once and
then remembered. The Settings converter remains available for standalone output.
Without `ver1305.bin`, network titles report the older board version; MJ2/MJ3,
OutRun 2 SP and Gundam need it. See the
[Sega Chihiro guide](docs/guides/chihiro.md) for setup, cabinet, light-gun and
linked-cabinet details.

### Linux

The Linux archive bundles the standalone core. Its runtime packages are listed
in the release notes and
[Installation](docs/getting-started/installation.md#linux-runtime-packages).

## Quick start

1. **Download** the [latest release](https://github.com/purelogiccode/XGrid/releases).
   Windows users can run `XGrid-Setup-<arch>.exe` or extract the portable zip.
   Linux users can use the tar.gz or AppImage; macOS users open the DMG.
2. **Install or extract.** The Windows installer is per-user. The archives are
   portable and need no .NET runtime.
3. **Run** `XGrid` (`XGrid.exe` on Windows, or the app in Applications on macOS).
4. **Finish the first-run wizard** with your BIOS, MCPX boot ROM, EEPROM and HDD
   image, then add a folder of games.
5. **Pick a game** in **Library**, or use **Emulation → Power On / Off** (`F5`)
   to boot the dashboard.

For a Chihiro game, first set the firmware folder in **Settings → System → Sega
Chihiro**. Add a netboot `.bin` to the Library, or use **File → Open Chihiro
GD-ROM...** for a cue/bin set, CHD, ZIP or XBOXOG ISO. A Chihiro launch does not
use the Xbox HDD, EEPROM or MCPX files.

If the releases page does not have a packaged build yet, use
[Build from source](#build-from-source).

Full walkthrough: [Quick start](docs/getting-started/quick-start.md) ·
[Installation](docs/getting-started/installation.md) ·
[First boot](docs/getting-started/first-boot.md).


> Verify the published checksum and only run archives
> from the official release page. See
> [Installation](docs/getting-started/installation.md#first-launch-warnings).

## Keyboard essentials

| Key | Action |
| --- | --- |
| `F5` | Power on / off |
| `P` | Pause / resume |
| `F10` | Step one frame while paused |
| `F6` / `F7` | Quick save / quick load |
| `F8` | Screenshot |
| `F9` | Start / stop video recording |
| `F11` | Toggle fullscreen |
| `Space` | Cycle fast-forward 4× → 8× → normal |
| `Ctrl+O` | Open or swap a disc |
| `Ctrl+E` | Eject the disc |
| `Ctrl+S` | Save settings (Settings page) |
| `Esc` | Fullscreen: pause, then close on the next press |

Default player-1 controls: `A`/`S`/`D`/`F` = A/B/X/Y, arrows = D-pad,
`Enter` = Start, `Backspace` = Back, `Q`/`E` = White/Black, `Z`/`C` = triggers.
**Space is reserved for fast-forward.** Everything else is remappable in
**Settings → Input**.

## Supported media

| Format | Support | Notes |
| --- | --- | --- |
| **ISO / XISO** | Yes | Optimized XISO or full Redump; game partition found automatically |
| **CHD** | Yes | Compressed MAME CHD, decoded on demand |
| **CCI** | Yes | Single or split `.1.cci` / `.2.cci` sets |
| **ZArchive (`.zar`)** | Yes | Entry-form archives and synthesized file-tree archives |
| **Chihiro netboot (`.bin`)** | Yes | Sega Chihiro FATX netboot images |
| **Chihiro GD-ROM (`.cue`/`.chd`/`.zip`)** | Yes | Prepared and cached on first launch; the matching MAME key ZIP is asked for once |
| **XBE** | Inspect only | A loose executable must be wrapped in a disc image |
| **HDD** | Yes | Raw or qcow2; dashboard and snapshot storage |

See [Media formats](docs/guides/media.md) for the full matrix and conversion
notes.

## Platform support

| Platform | Status |
| --- | --- |
| **Windows 10/11 x64 and ARM64** | Full shell integration: separate core process with its own game window, save states, pause/step, fast-forward, live disc swap through the local control channel and shell-mapped pads |
| **Linux x64 and ARM64** | Portable bundle and AppImage carry the standalone core. The core opens its own game window on X11 and Wayland; save states, pause/step and disc swap use the control channel |
| **macOS Apple Silicon** | DMG with a native shell and core; the core runs in its own SDL window. macOS Intel is not produced |

XGrid is **alpha software**. The core is mature; the shell, media drivers and
compatibility work are still evolving. Read
[Compatibility](docs/reference/compatibility.md) for the supported surface.

XGrid is **donationware**: every feature works without donating. The optional
banner can be closed for the current run and returns on the next start; a
confirmed donation hides it permanently. See
[Supporting XGrid](docs/guides/donations.md).

## Documentation

The full manual is a multi-page Docsify site in [`docs/`](docs/index.md). Open
[`docs/index.html`](docs/index.html) or serve the folder with a static server.

The live render gallery is at
[purelogiccode.github.io/XGrid/compatibility.html](https://purelogiccode.github.io/XGrid/compatibility.html).

| Section | Start here |
| --- | --- |
| **Getting started** | [Quick start](docs/getting-started/quick-start.md) · [Requirements](docs/getting-started/requirements.md) · [Installation](docs/getting-started/installation.md) · [First boot](docs/getting-started/first-boot.md) |
| **Using XGrid** | [Library](docs/guides/library.md) · [Playing games](docs/guides/playing-games.md) · [Network play](docs/guides/network-play.md) · [Settings](docs/guides/settings.md) · [Display](docs/guides/display.md) · [Input](docs/guides/input.md) · [Audio](docs/guides/audio.md) · [Save states](docs/guides/save-states.md) · [Media](docs/guides/media.md) |
| **Advanced** | [Sega Chihiro](docs/guides/chihiro.md) · [Chihiro controls](docs/guides/chihiro-controls.md) · [Command line and headless](docs/guides/headless.md) · [Logs and diagnostics](docs/guides/diagnostics.md) · [Accessibility](docs/guides/accessibility.md) · [Supporting XGrid](docs/guides/donations.md) |
| **Reference** | [Architecture](docs/reference/architecture.md) · [xemu baseline differences](docs/reference/upstream-differences.md) · [Configuration](docs/reference/configuration.md) · [Shortcuts](docs/reference/shortcuts.md) · [Compatibility](docs/reference/compatibility.md) · [Render gallery](docs/compatibility.html) · [Troubleshooting](docs/reference/troubleshooting.md) · [FAQ](docs/reference/faq.md) |
| **Development** | [Building](docs/development/building.md) · [Repository layout](docs/development/repository-layout.md) · [Native core](docs/development/core.md) · [Core lineage and upstream](docs/development/xemu-upstream.md) · [Updating from upstream](docs/development/xemu-upgrade.md) · [Native dependencies](docs/development/dependencies.md) · [Quality gates](docs/development/quality-gates.md) · [Contributing](docs/development/contributing.md) |
| **Legal** | [Licensing](docs/legal/licensing.md) · [Privacy](docs/legal/privacy.md) · [Porting](docs/legal/porting-policy.md) |
| **Project** | [What's new](docs/whatsnew.md) · [Release notes](docs/release-notes/index.md) · [Security policy](SECURITY.md) · [Issues](https://github.com/purelogiccode/XGrid/issues) |

Preview the documentation locally with any static server:

```bash
python -m http.server 8000 -d docs
# open http://localhost:8000
```

A shorter, GitHub-wiki-ready set of pages lives in [`wiki/`](wiki/Home.md).

## Build from source

```powershell
# Shell and tests
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --nologo --no-build

# Native core (Windows + MSYS2 MINGW64)
pwsh -File scripts/build-native-xemu.ps1
pwsh -File scripts/fetch-librashader.ps1   # optional Vulkan shader presets

# Native core (Linux)
bash scripts/build-native-xemu.sh

# Run
dotnet run --project src/XGrid.Frontend.Avalonia
```

The Windows core build produces `core/dist/XGridCore.exe` and the runtime DLLs.
Linux produces `core/dist/XGridCore` and `xgrid-core.json`. The `core/`
directory is the XGrid-maintained core. See
[Building from source](docs/development/building.md) for the toolchain and
[Quality gates](docs/development/quality-gates.md) for the checks.

To build release archives:

```powershell
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

## Contributing and security

- Read [Contributing](docs/development/contributing.md) and
  [`CONTRIBUTING.md`](CONTRIBUTING.md).
- Report emulation and UI bugs in the
  [issue tracker](https://github.com/purelogiccode/XGrid/issues).
- Report vulnerabilities privately through
  [GitHub Security Advisories](https://github.com/purelogiccode/XGrid/security/advisories)
  or [`SECURITY.md`](SECURITY.md).

Please do not commit firmware, BIOS images, EEPROMs, HDD images or game data.

## Credits

XGrid's core began as **xemu 0.8.139**. We thank every developer who built the
xemu tree that made XGrid possible, and the QEMU project beneath it.

The following people contributed code to xemu's Xbox hardware, xemu-specific
host/UI paths or its XBE support through the 0.8.139 release. Names are shown
with GitHub handles where one is known; “Fabxx” also appears in the history as
“Revix”:

> 7oxicshadow · Alexandre Bouvier ([@abouvier](https://github.com/abouvier)) ·
> Antonio Abbatangelo ([@antangelo](https://github.com/antangelo)) ·
> CakeLancelot · Camden Smallwood ([@camden-smallwood](https://github.com/camden-smallwood)) ·
> coldhex · Dalai ([@Dalai-](https://github.com/Dalai-)) ·
> Daniel Cook ([@DCFUKSURMOM](https://github.com/DCFUKSURMOM)) ·
> Darren ([@DiscoStarslayer](https://github.com/DiscoStarslayer)) ·
> DaveX ([@0DaveX](https://github.com/0DaveX)) ·
> Dustin Holden ([@LoveMHz](https://github.com/LoveMHz)) ·
> Erik Abair ([@abaire](https://github.com/abaire)) · espes ·
> Fabxx ([@Fabxx](https://github.com/Fabxx)) ·
> Fred Hallock ([@faha223](https://github.com/faha223)) · haxar ·
> Igor Leonovich ([@igorleonovich](https://github.com/igorleonovich)) ·
> Jannik Vogel ([@JayFoxRox](https://github.com/JayFoxRox)) ·
> Jason ([@theboy181](https://github.com/theboy181)) · jessedye ·
> Josef Šimánek ([@simi](https://github.com/simi)) · jyetcv ·
> Logan Stromberg ([@lostromb](https://github.com/lostromb)) ·
> Lucas Eriksson ([@dracc](https://github.com/dracc)) ·
> Luke Usher ([@LukeUsher](https://github.com/LukeUsher)) ·
> Lynne ([@cyanreg](https://github.com/cyanreg)) ·
> Mason Thompson ([@MasonT8198](https://github.com/MasonT8198)) ·
> Matt Borgerson ([@mborgerson](https://github.com/mborgerson)) ·
> Mike Davis ([@Ernegien](https://github.com/Ernegien)) · NZJenkins ·
> octopoulos · oltolm · RageXbox · Reedzit ·
> Ryan Wendland ([@Ryzee119](https://github.com/Ryzee119)) ·
> Shiralyn ([@ShiralynDev](https://github.com/ShiralynDev)) ·
> Silent ([@CookiePLMonster](https://github.com/CookiePLMonster)) ·
> smx ([@smx-smx](https://github.com/smx-smx)) ·
> Stanislav Motylkov ([@binarymaster](https://github.com/binarymaster)) ·
> Stefan Schmidt ([@thrimbor](https://github.com/thrimbor)) ·
> Stian Eklund ([@stianeklund](https://github.com/stianeklund)) ·
> Trent Seed ([@TrentSeed](https://github.com/TrentSeed)) · Voxel9 ·
> Wilhelm Kovatch ([@wilkovatch](https://github.com/wilkovatch)) ·
> wutno ([@GXTX](https://github.com/GXTX)) ·
> Yuvi ([@Yuvi-App](https://github.com/Yuvi-App)).

We also thank the wider xemu community: the testers, compatibility reporters,
documentation contributors and everyone who kept the project moving before the
XGrid fork.

### Sega Chihiro lineage

The direct source of XGrid's Chihiro machine is the **xemu Chihiro fork
(Playtest-v2)** snapshot in `References2/xemu-Playtest-v2`. The
**XPSemu Chihiro alpha 2** fork was used as a cross-check and for later fixes.
We thank:

- **[Tovarichtch](https://github.com/Tovarichtch)** for the xemu Chihiro fork
  (Playtest-v2) that supplied the machine.
- **Réda Chérif-Touil**, whose copyright is carried by the Chihiro source files.
- **espes** and **Matt Borgerson**, whose earlier QEMU Chihiro, USB and Xbox
  code is carried in the same source files.
- **[tattoohanz](https://github.com/tattoohanz)** for maintaining the XPSemu
  Chihiro fork used as a cross-check.
- **[ZiZc3](https://github.com/ZiZc3)** for [XPSemu](https://github.com/ZiZc3/XPSemu),
  the PS5 port on which that fork is built, and everyone in XPSemu's credits.
- **The MAME contributors** whose tables and routines are used by the Chihiro
  devices: Samuele Zannoli, R. Belmont, ElSemi, David Haywood, Angelo Salese,
  Olivier Galibert and MetalliC. The DES routines come from Olivier Galibert's
  MAME `naomigd.cpp` (BSD-3-Clause), and the PIC tables come from `naomi.cpp`.

Xemu itself is built on QEMU. We thank **Fabrice Bellard and the entire QEMU
team**, past and present. The full QEMU contributor history is maintained at
[github.com/qemu/qemu](https://github.com/qemu/qemu/graphs/contributors).

## License

XGrid's own source is **GPL-2.0-or-later**. The XGrid core began from the
xemu/QEMU tree and keeps those original GPL, LGPL and MIT notices. Third-party
components and ported modules are recorded in
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). See
[Licensing](docs/legal/licensing.md).

<p align="center">
  <sub>XGrid is an independent project. Xbox and Microsoft are trademarks of Microsoft Corporation.</sub>
</p>
