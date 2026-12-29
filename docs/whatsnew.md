# What's new

## XGrid 0.10.1

XGrid 0.10.1 replaces the signed-manifest update pipeline with a simple verified
GitHub Releases updater and fixes issues found during the post-0.10.0 review.

### Simple automatic updates

- **No signing key or manifest:** XGrid now checks the latest GitHub release
  directly, selects the package for the running platform, verifies the
  published SHA-256 checksum and asset size, and stages the update for
  **Install now** or **Install on restart**. The update manifest, signing-key
  secret and key-rotation steps were removed from the app, scripts, release
  workflow and documentation.
- **Working auto-update:** automatic checks now use the same GitHub release
  path as **Check now**, a failed or missing-release check retries on the next
  launch, and enabling **Install updates automatically** queues a verified
  staged package (including portable archives) for the next normal exit without
  prompting again.
- **Windows-safe auto-apply:** Windows automatic updates use the verified
  portable archive and replace the install folder after the shell exits, so an
  unsigned installer never runs automatically.

### Review fixes

- Removed the stale signing-key and signed-manifest UI text and updated the
  update-state migration for older `no-manifest`/`untrusted` results.
- Hardened update path handling: version folders and rollback folders reject
  `.`/`..` and trailing-dot names, and download directories use the bare
  version consistently.
- Invalid staged package state (missing hash, size, path or kind) is cleared as
  one record instead of leaving a half-valid staged entry.
- A cancelled GitHub check is no longer recorded as a failed check, and manual
  downloads honor **Install updates automatically** when it is enabled.

See the [0.10.1 release notes](release-notes/v0.10.1.md).

## XGrid 0.10.0

XGrid 0.10.0 expands what the core can play and expose: community disc mods,
scripted cheats, extracted game folders, save/download import and custom
soundtracks, 5.1 surround audio, the Xbox Live Communicator headset, new XID
controller types, the full console profile and per-title video flags, and CRT
beam simulator subframes.

### Community mods and scripted cheats

- **Community mods:** user-supplied `.ips` and Jay's Magic Patcher `.JMP`
  patches for `default.xbe`, plus `mod.txt` with a `files/` disc overlay, apply
  in the core at boot across ISO/XISO, CHD, CCI, ZArchive and extracted game
  folders. The XDVDFS directory tree is rebuilt in memory and the disc image is
  never modified. Mods live under `<data>/mods/` and are selected by title ID
  and optional certificate version.
- **Scripted cheats:** a core-side VM runs the community `cheats.txt` line
  syntax with conditions, nested blocks, pointer chains up to four levels,
  once-on-enable or per-frame execution, and little-endian writes. Scripts live
  in the per-title cheat JSON (`scripts`), upload and toggle from the Memory
  and cheats workbench with confirmation and compile/runtime error reporting,
  and appear in game-info cheat discovery. Watch and script state persist.

### Media and hard drive

- **Extracted game folders:** a folder containing a game's root `default.xbe`
  boots directly without repacking. The shared XDVDFS synthesizer also builds
  file-tree ZArchive volumes; the Library, Open Disc, headless runs, media
  browsing and title identity recognise folders.
- **Save and download import:** the Hard drive page imports xemu saves
  (`xemu.toml`), saves folders and downloaded content/title updates, re-signing
  saves and `ContentMeta.xbx` for the configured EEPROM and BIOS. Every edit
  uses the verified temporary-copy and `.bak` transaction, and keys stay in
  memory.
- **Custom soundtracks:** **Hard drive > Import music...** builds
  `E:\TDATA\FFFE0000\MUSIC\ST.DB` and WMA songs from a host music folder,
  converting common formats with ffmpeg or copying readable WMA files. Re-import
  reuses unchanged songs and preserves an existing console `MUSIC` folder as
  `MUSIC.console`.

### Controllers, audio and console profile

- **XID controller types:** each port and per-title input profile can select
  Xbox Controller, Controller S, steering wheel, light gun or Steel Battalion
  controller, with their core XID devices, report sizes and lights output.
  Light-gun and Steel Battalion pointer aiming publishes the on-screen viewport
  on OpenGL and Vulkan; screenshots and recordings no longer overwrite it.
- **5.1 surround output:** **Settings > Audio > 5.1 surround (Dolby Digital)**
  routes the APU's six speaker channels through the monitor ring and mixer to
  six-channel WASAPI, DirectSound, WAV or SDL outputs, with stereo fallback and
  stereo video recordings.
- **Xbox Live Communicator headset:** the emulated USB headset attaches to a
  controller expansion slot with independent 0-200% microphone and earpiece
  gain, lazy host streams, 1 ms pacing and bounded capture/playback queues.
- **Full console profile and per-title video flags:** the EEPROM profile adds
  video aspect, 480p/720p/1080i/PAL-60, audio mode, Dolby Digital, DTS and DVD
  region with masked updates that preserve untouched bits, checksums and
  identity. Per-title video flags override only the selected fields.

### Presentation and settings

- **CRT beam simulator subframes:** the bundled beam preset can spread a console
  frame over 2-8 display refreshes fitted within 1% of the 50/60 Hz vblank
  interval, with cached subframe rescans and display-refresh presentation;
  other displays, fast-forward and non-Vulkan paths stay single-subframe.
- **Remaining emulator controls:** Settings exposes skip boot animation, hard
  FPU emulation, shader caching to disk, disc read-ahead, preferred Vulkan GPU,
  librashader runtime path and video encoder preference (Auto, Hardware, x264,
  NVENC, AMF, QSV, VideoToolbox or AV1) with the active encoder in Activity.
  Network settings add the LAN adapter (pcap) profile and NAT port forwarding.
- **Console window:** the core game window is titled **Console** and stays above
  the frontend as an owned window on Windows or transient window on X11.

### Fixes

- Preserved the pointer aiming viewport during screenshots and recordings on
  OpenGL and published it on Vulkan; fixed Steel Battalion fallback pad mapping
  (centre aim, ignition, edge-triggered gear) and shared-vs-fallback source
  detection.
- Fixed Xbox Live Communicator capture packet lengths and added a timer that
  bounds the unread microphone queue to 100 ms; fixed mono mix volume to scale
  both channels.
- Hardened scripted cheats: retried uploads after the control channel becomes
  ready, merged pre-title watches into existing cheat files, skipped blank
  upload lines while keeping line numbers, allowed persisted disables while the
  core is unavailable, separated compile/runtime problems for retries, enforced
  the 2 MiB cheat-file limit, checked `CHEAT SET` results and serialized script
  execution on the CPU thread under the BQL.
- Froze session controller types while running so saving settings cannot change
  a port's wire protocol mid-session; showed the LAN profile in the game view
  and Insignia diagnostics.
- Fixed JMP patches applying over an already-modified XBE (later mods can
  override or revert earlier bytes; CRC still checks the pristine executable),
  skipped conflicting overlay entries individually, accepted sector-padded
  directory sentinels and bounded deeply skewed directory trees.

See the [0.10.0 release notes](release-notes/v0.10.0.md).

## XGrid 0.9.0

XGrid 0.9.0 is a feature and performance release centered on core-owned
presentation, faster shell and media behavior, and per-title polish.

### Display and presentation

- **Vulkan shader presets:** optional `.slangp` presets run inside the core
  through the dynamically loaded librashader 0.12.0 runtime. Four presets are
  bundled (CRT Lottes, CRT Geom, CRT Guest Advanced and beam simulator),
  parameters can be tuned with semicolon-separated overrides, and the choice
  applies live or from `xemu.toml` and `XGRID_PRESET` /
  `XGRID_PRESET_PARAMS`. Windows packages ship `librashader.dll`; Linux and
  macOS load a separately built runtime. Missing runtimes or bad presets fall
  back to the built-in filter with a warning. Presets are presentation-only and
  excluded from screenshots and recordings.
- **Presentation extras:** signed overscan (-20% to 20%), per-edge crop
  (96 px horizontal / 72 px vertical), presentation FXAA, GPU downsampling (off,
  1x, 2x or 4x) and host-forced anisotropic filtering (0-16x) on OpenGL and
  Vulkan, with live control-channel updates.
- **Stats overlay and cadence:** a core-drawn 5DO-style stats overlay with
  presented/target and guest rates, display refresh, presentation/HDR mode,
  late presents, rolling p50/p95/p99/max presented-frame intervals, dropped
  frames, stage/audio/host lines and a frame-time graph. `STATS` layout version
  10 (240 bytes) also publishes the 300-frame cadence for the Activity page.
- **Auto pacing and presentation gating:** new configurations default the
  frame-rate limit to **Auto** (active display refresh, 60 fps fallback).
  Unchanged pictures are no longer re-presented, except on the counters-only
  headless benchmark path.
- **Maximum performance preset** now also disables host anisotropic filtering,
  FXAA, downsampling and the shader preset.

### Per-title overrides

- The graphics delta covers the full graphics surface: renderer, presentation
  mode, HDR, scale, colour, crop, overscan, anisotropy, FXAA, downsampling,
  shader preset/parameters, filtering, startup size, VSync, frame-rate limit,
  frame skip, fullscreen, aspect, fit and AV pack.
- A title can explicitly set a shader preset to **Off** or preset parameters to
  **Defaults** while an empty field inherits the global value. The quick rows in
  **Settings -> Titles** expose the shader preset and parameter selectors too.

### Updates, input and media

- **Update prompt install actions:** a verified staged package can be installed
  with **Install now** (apply after the shell and core exit, then restart) or
  **Install on restart** (next exit), in addition to opening it manually.
- **SDL3 controllers on Windows:** SDL3 is preferred for Xbox/XInput and
  DirectInput/HID PlayStation controllers (DualShock/DualSense), with native
  XInput fallback when SDL3 cannot load.
- **Media cache and prefetch:** compressed media uses a 256-block / 16 MiB
  decoded-block cache with background read-ahead and random-seek cancellation.
- **Shell performance:** coalesced core statistics polling, hidden Activity page
  formatting skips, lock-free core runtime setting snapshots and cheaper
  command/statistics polling.

### Core performance and fixes

- **Rendering:** Vulkan dynamic state, dynamic vertex input and GPL pipelines,
  hybrid interpreter with asynchronous pipeline fallback, cached uniforms and
  descriptor pools, framebuffer reuse, deferred report drains, asynchronous
  SPIR-V/pipeline cache workers, pooled Z-pass queries and a shared-context
  OpenGL display/preload path.
- **CPU, media and platform:** Pentium III SSE reciprocal/rsqrt approximations,
  faster DSP interpreter and APU voice wake path, batched surface downloads,
  SIMD scaling rows, faster near-millisecond poll waits and Windows QPC clock
  fast path, plus LTO and release QOM casts on x64 release cores.
- **Fixes:** hard-disk lock detection before and after launch with a clear
  message instead of a crash report; hover-preview startup crash; library scan
  cancellation lifetime; recording capture-schedule skip; Vulkan VGA upload
  ordering, auxiliary-slot `VK_NOT_READY` handling, display sync/view reuse and
  fallback fence ownership; multi-pass Vulkan flip and positive-overscan preset
  footprint; mixed cadence snapshots and zero-timestamp baseline; Windows poll
  timer handle leak; older 208-byte `STATS` layout compatibility; Linux native
  test list and release/script hardening.

See the [0.9.0 release notes](release-notes/v0.9.0.md).

## XGrid 0.8.1

XGrid 0.8.1 is a maintenance release for the 0.8 line. It completes the
first-run firmware setup, validates required files before a launch and updates
the shipped defaults.

### Setup, launch and defaults

- **First-run MCPX setup:** the wizard now asks for the 512-byte MCPX boot ROM
  (`mcpx_1.0.bin`) alongside the BIOS, EEPROM and hard-disk images, with path
  validation and localized placeholders.
- **Launch preflight:** missing required firmware or storage files refuse the
  launch before the core starts, name the missing file in a toast, the status
  bar and the Activity log, and open Settings.
- **Default resolution:** fresh configurations use **640x480** for the core
  window startup size across shell, headless and render-test settings.
- **Default frame skip:** **Skip missed frames** is on by default when an
  effective frame-rate limit is set, in shell and core defaults.
- **Donation banner:** the **X** button closes the banner for the current run;
  it returns on the next start unless a donation is confirmed.
- **Packaging:** fixed the stale-output filter in `scripts/package.ps1` so
  local release packaging runs under Windows PowerShell.

See the [0.8.1 release notes](release-notes/v0.8.1.md).

## XGrid 0.8.0

XGrid 0.8.0 is the eighth alpha release. It brings NV2A accuracy and
fast-forward pacing up to date, adds the TAS studio, memory and cheat
workbench, offline hard-drive manager, four-console System Link rooms,
hardware video recording, signed recommended-settings patch catalog and staged
update apply with rollback, and hardens the media, updater and shell paths.

### Core and display

- Ported the xemu 0.8.141 NV2A updates: OpenGL/Vulkan logic ops, YB16YA16
  texture formats, degenerate primitive suppression, PGRAPH vertex-shader
  constant save/restore, Vulkan occlusion queries and compute fixes.
- Added NV2A clip rectangles, depth clipping, `CLAMP_OGL` blending, border
  texture adjustment and exceptional vertex-shader value handling.
- Completed PVIDEO overlay 1 and `SIZE_IN` derivation, fixed DVD
  authentication and cold-RAM dashboard title resolution, and added speed
  cycling (1x/4x/8x) with clock continuity and APU pacing.
- Added decoded-block media caching with sequential read-ahead, auto frame
  limiting, incremental library scans, optional RenderDoc capture and extended
  core diagnostics.

### TAS, recording, memory and storage

- **TAS studio:** edit `.xgin` timelines with markers, frame scrubbing,
  rerecording from a bound save state, segment export and deterministic replay
  verification against guest RAM and core frame hashes. The core draws the
  input display overlay.
- **Video recording:** hardware H.264/AV1 encode backends alongside the MJPEG
  AVI fallback, with mixed stereo audio.
- **Memory and cheats:** guest-RAM hex viewer, exact/changed value scans,
  UTF-8/UTF-16LE text scans, watch list, confirmed freezes and per-title cheat
  files with patch-format import/export.
- **Hard drive manager:** browse and edit raw/qcow2 Xbox HDD images offline
  across C/E/F/G/X/Y/Z FATX partitions with verified transactional edits,
  backups, restore, folder install and cache clearing.
- **Signed patch catalog:** optional verified catalog supplies recommended
  per-title settings and checked patches with one-click undo.

### Network play, comfort and updates

- **System Link netplay:** two- to four-console lobby rooms with slots, ready
  state, local-player counts, DHCP/ARP bridging, direct NAT punching and
  host-star UDP relay fallback, plus the two-cabinet Chihiro TCP link. Auto
  fallback keeps single delivery and the transport state is thread-safe.
- **Comfort:** couch controller navigation with a big-picture layout and a
  handheld preset.
- **Updates:** staged apply through a detached helper, startup handshake and
  automatic rollback, user-data preservation inside the install tree, bounded
  downloads and scoped GitHub tokens.
- **Localization:** shared localization catalog audit and updated strings.

### Reliability

- FATX media geometry now matches libfatx and the managed writers; ZArchive
  compressed-offset overflows are checked; Chihiro CUE paths are confined to
  the cue folder and archive extraction is bounded.
- Update apply rolls back on state-save failure and restores isolated user data
  reliably; input recordings save atomically; netplay signaling and UDP state
  are bounded and synchronized; headless presses run concurrently without
  blocking the run loop.
- XBE/GDB script generation rejects control characters, disc title-id reads are
  bounded, qcow2 backing/layout validation is stricter, and update/service
  request bounds are enforced.

See the [0.8.0 release notes](release-notes/v0.8.0.md).

## XGrid 0.7.0

XGrid 0.7.0 is the seventh alpha release. It turns the library into a curated
collection, gives each title its own controls, save-state slots, input profiles
and patches, and ships Insignia mode, comfort features, signed update manifests,
headless scripted input and the first full render-gallery regression gate with
the core fixes that gate found.

### Library management

The library now keeps collections, notes and flags, custom titles and covers, and
a game information panel. The context menu adds batch play-time reset, collection
removal and title reset, and the curated state is versioned and persisted. See
[Game library](guides/library.md).

### Play history

A dedicated Play history page records what was played, when and for how long,
separately from the per-game play-time counters. See
[Play history](guides/play-history.md).

### Per-title control

- **Overrides and input:** per-title video, audio and input settings are applied
  when that title launches. See [Settings: Titles](guides/settings.md#titles) and
  [Per-title overrides](guides/library.md#per-title-overrides).
- **Save states:** per-title slots with custom names, previews and a boot-with
  policy, stored in `xemu/xgrid-slots.json`. See
  [Save states: Per-title slots](guides/save-states.md#per-title-slots).
- **Patches:** a patch manager for user-supplied per-title JSON files matched by
  title ID and certificate version, with conflict reporting, per-patch toggles
  and apply order. See [Per-title patches](guides/patches.md).

### Headless scripted input and captures

- **Guest-frame captures:** `--screenshot-frame 27000,28000` writes PNGs at
  guest flip counts alongside `--screenshot-at` elapsed seconds.
- **Scripted presses:** `--press` and `--press-frame` send buttons at elapsed
  seconds or guest flip counts with per-press holds; `--press-hold-ms` and
  `--press-pad` set the defaults. This drives dashboard launches and
  deterministic frame-parity scenes. See
  [Command line and headless](guides/headless.md).

### Signed updates

- **Manifest verification:** releases can publish `update-manifest.json` and
  its ECDSA P-256 detached signature with per-package signatures over RID, URL,
  size, SHA-256 and package kind. The shell and `XGrid.Cli` refuse a bad
  signature, wrong channel, downgrade or version below `minimumVersion`, and
  record the rejected manifest hash. See
  [Updating XGrid](getting-started/updating.md).
- **Verified download and state:** **Settings → Updates**, the About page and
  `XGrid.Cli update check|download|verify|status|skip|channel` share the update
  state, skipped version and verified download folder. Opening a verified
  package is still an explicit action; staged install and rollback remain in
  progress. When no signed manifest is published, the read-only GitHub release
  check is the fallback.

### Comfort and integrations

- **Auto-pause:** pause a running console when a window is minimized or when
  neither the shell nor the game window has focus.
- **Shortcuts:** configurable shell shortcut map with **Settings → Shortcuts**
  capture, conflict detection, per-row and full reset, and core-window
  forwarding for F6, F7, F9, P and F10.
- **Tray:** optional tray icon with Show, Pause/Resume, Power off and Quit,
  including minimize-to-tray and close-to-tray.
- **Discord Rich Presence:** opt-in local presence with title, title ID,
  elapsed time and pause state, using the numeric `XGRID_DISCORD_CLIENT_ID`
  application id; no paths and no native dependency.
- **Steam shortcuts:** context-menu writer with a `shortcuts.vdf` backup,
  Steam-running refusal and a manual launch-command fallback.
- **Appearance:** Dark, Light and System themes, a 75%-150% UI scale and visible
  accent focus rings. See [Settings](guides/settings.md).

### Insignia mode (Xbox Live)

- **Network profile:** **Settings → Network** selects **Default** or **Xbox Live
  (Insignia)** for a normal launch. Insignia uses the core NAT with a guest DNS
  override (`[net.nat] dns`, default Insignia resolver `46.101.64.175`), so the
  dashboard needs no hand-edited DNS values.
- **Connectivity test and account link:** reports the guest DHCP profile, a real
  DNS lookup for `as.xboxlive.com` and TCP reachability on ports 80, 443 and
  3074, with an **Open Insignia account page** button.
- **Live badge and System Link warning:** 216 supported titles carry a **Live**
  badge; System Link and Insignia stay mutually exclusive per launch, with
  warnings in the Network Play dialog and game view. See
  [Insignia mode](guides/insignia.md).

### Diagnostics

Core-fault reports now attach the native core's diagnostics, so a crash report
includes the core log and state instead of only the shell trace. See
[Logs and diagnostics: Crash reports](guides/diagnostics.md#crash-reports).

The core-drawn diagnostics overlay adds **frame-time and presented-frame-rate
graphs**, corner/margin/scale/opacity/detail/update-interval style controls and
a live host CPU/thread line. **Activity** gains severity and category filters,
copy/export actions and a host-load header, and **Game info** shows a per-title
shader-cache panel with refresh and clear actions. See
[Display and filters](guides/display.md) and
[Logs and diagnostics](guides/diagnostics.md).

### Reliability and data safety

- A transient failure to read `library-state.json`, `play-history.json` or a
  save-state sidecar no longer lets the next save replace the intact file with
  an empty one.
- Title-id migrations merge collections, notes, flags, custom covers, favorites
  and accumulated play time, and the title map is updated from cover and
  per-title settings actions.
- Save-state metadata follows the launched guest rather than a disc swapped
  into it, validates the XBE version, ignores null sidecar entries and refuses
  to overwrite a newer sidecar.
- Placeholder titles receive distinct custom-cover files; notes and collection
  changes refresh search and sort results immediately.
- Title identity resolution now runs through every library action, play time
  follows a title whose key is resolved mid-session, and a replaced custom cover
  refreshes without restarting. A failed play-history reload keeps the visible
  list, and shutdown records the active library session.
- Native memory dumps, WAV captures and qtest logs are created owner-only, and
  keymap parsing checks the line buffer before reading it. Texture bounds now
  include border, 3D and cubemap reads and validate linear pitch and last-row
  extent; DSP Y-space peripheral writes and the reference cycle counts are
  applied; maximum-length JVS frames fit their buffers.
- Review fixes cover metered update checks, skipped-update state, verified
  package manifests, read-only sidecars, title-id-less shader-cache cleanup,
  save-state preview cleanup, numeric Discord application ids and recording
  resolution changes. Chihiro save states created before 0.7.0 are rejected
  because the JVS buffers in the snapshot layout changed.

### Compatibility and core

- The first full render-gallery regression gate covers **1,057 CHDs**: 1,031
  render, 26 not render, 0 pending, 6,303 proof images. The 954-title baseline is
  952 unchanged, 2 fixes and **0 code regressions**; the one apparent change was
  a BIOS-dependent title. See [Compatibility](compatibility.html).
- Texture-bounds handling for Hitman 2, DSP interpreter fixes for Pro Fishing and
  Gladius, a headless DXGI fallback, and refreshed dsp56300 1.0.0 and libchdr
  dependencies.
- macOS MoltenVK renders the still xgu 3D sample and Smashing Drive (USA) on
  macOS 26, closing the old sampler-cap limitation; OpenGL remains the macOS
  default and the fallback.
- CI now covers Linux ARM64 with managed and native jobs on the hosted ARM64
  runner, and the Windows/Linux GPU jobs run on runners with the `gpu` label.
- The Windows ARM64 core builds cleanly under CLANGARM64 and the native tests
  link and run; the GL presentation helper includes `<cmath>` and the
  first-party warning gate is clean.
- Vulkan swapchain recreation waits for the device before replacing an
  out-of-date swapchain; the still-scene GL/Vulkan parity gate is
  byte-identical again. Vulkan screenshots, recordings and display-sink
  readbacks apply the DAC palette and user colour curve so they match the
  presented picture.
- Recording leases capture-ring slots asynchronously: the render thread hands a
  fenceable capture lease to the encode worker instead of copying a frame
  synchronously.
- The shell remains usable when the SDL3 runtime is missing.
- The macOS portable archive now bundles the core's Homebrew runtime dylibs
  under `core/xgrid/libs`, matching the DMG and needing no Homebrew install.

### Upgrade notes

- Library state is versioned and migrates on first open; existing favorites,
  play time and settings are preserved.
- Per-title overrides, save-state slots, input profiles and patches are optional;
  titles without them keep the global settings.
- Update preferences, verified packages and the skipped version live in the
  platform local application-data folder under `XGrid/updates`.
- The render gallery is a render smoke test, not a playability rating.

## XGrid 0.6.0

XGrid 0.6.0 is the sixth alpha release. It adds developer mode with the QEMU
gdbstub, a much larger compatibility gallery and timed headless captures, and
fixes Vulkan device loss, control-channel timeouts and recording file
permissions.

### Highlights

#### Developer mode and the QEMU gdbstub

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

#### XBE symbol mapping

The Developer page also maps an XBE to a symbol file from the same build. XGrid
reads the XBE's absolute section addresses and generates a gdb script that
attaches to the stub and loads the `.text` symbols at the correct runtime
address. The script is generated locally; it does not modify the core or the
image.

A raw PDB is not a gdb symbol file. Use the linked ELF or COFF, or convert the
build's symbols to a format gdb can load.

#### Compatibility gallery

The documentation site carries a larger render gallery with captures at 20, 30,
45 and 60 seconds. The scan is resumable, supports a second pass and opens
screenshots in a lightbox. Captures that only reach the dashboard are rejected
instead of being shown as gameplay. Catalog matching accepts Windows and Unix
path separators, so the same catalog resolves titles on any host.

The gallery is a render record, not a compatibility rating. It shows that a
title produced a picture at a point in time; it does not prove that every scene,
control or save path works. See [Compatibility](compatibility.html).

#### Timed headless captures

`--screenshot-at 20,30` keeps one core run and writes `<base>-20s.png` and
`<base>-30s.png`. `--press-at 22` presses A once at 22 elapsed seconds, which is
useful for the dashboard's disc launch. The run stops after the last scheduled
screenshot; `--seconds` remains the upper bound if a capture is missed.

#### Reliability and core fixes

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

#### Fullscreen, focus and dependencies

The launched game window opens fullscreen and receives the foreground when
`--fullscreen` is used. The shell no longer stays above the core's separate game
window, and a bounded retry handles a window that is still being created.

Managed dependencies were refreshed to Meziantou.Analyzer 3.0.346 and
Microsoft.NET.Test.Sdk 18.13.0, with the matching `Microsoft.NET.ILLink.Tasks`
pin.

### Upgrade notes

- The developer tab is new. Existing settings files load with developer mode
  disabled and port `1234`.
- `--screenshot-at` requires `--screenshot` as the base path and stops after the
  last scheduled capture.
- A title that lost its Vulkan device is retried once with OpenGL. Select Vulkan
  explicitly if you want to test that device again.

### Downloads

The Windows portable bundle and installer include `XGrid.Cli.exe` beside
`XGrid.exe`. The CLI uses the same core and version and is the supported surface
for headless runs, media browsing, benchmarks and scripts.

Windows installers are per-user and unsigned unless signing secrets are
configured; the macOS application is ad-hoc signed and not notarized.

See the [0.6.0 release notes](release-notes/v0.6.0.md) for the complete package
list and known limitations.
