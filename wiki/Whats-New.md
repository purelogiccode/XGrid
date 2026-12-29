# What's new in XGrid 0.10.1

XGrid 0.10.1 replaces the signed-manifest update pipeline with a simple,
verified GitHub Releases updater and fixes issues found during the post-0.10.0
review.

## Highlights

- **Simple verified updates** - XGrid checks the latest GitHub release directly,
  selects the package for the running platform, verifies the published
  `SHA256SUMS*.txt` checksum and asset size, and stages the package for
  **Install now** or **Install on restart**. No update signing key or signed
  manifest is required.
- **Automatic updates work end to end** - automatic startup checks and
  **Check now** use the same GitHub release path; failed checks retry on the
  next launch; the beta channel follows the latest GitHub pre-release; and
  **Install updates automatically** queues a verified staged package (including
  portable archives) for the next exit without showing the prompt again.
- **Windows-safe auto-apply** - Windows automatic updates use the verified
  portable archive and replace the install folder after the shell exits, so an
  unsigned installer is never launched automatically.
- **Review fixes** - hardened update download and rollback path handling,
  cleared incomplete staged package records, stopped recording cancelled checks
  as failures, honored automatic install after manual downloads, and separated
  the optional patch-catalog signing key from the removed update key.
- **CI reliability** - Linux x64 gates run on GitHub-hosted runners so an
  offline LAN runner cannot hold up pushes.

See the [0.10.1 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.10.1.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

## Upgrade notes

- Existing settings, firmware, library, save-state, patch and update state
  files are preserved. Legacy `no-manifest` and `untrusted` update results
  trigger a fresh check on the next launch.
- Builds before 0.10.1 still carry the old signed-manifest fallback code. Use
  the GitHub release prompt or release page to install 0.10.1 once; future
  releases use the simple updater automatically.

## XGrid 0.10.0

XGrid 0.10.0 is a feature release built around community mods and scripted
cheats, extracted game folders, hard-drive save/download import and custom
soundtracks, 5.1 surround and headset audio, new controller types, the full
console profile, and CRT beam simulator subframes.

## Highlights

- **Community mods** - user-supplied `.ips` and Jay's Magic Patcher `.JMP`
  patches for `default.xbe`, plus `mod.txt` and `files/` disc overlays, apply in
  the core across ISO/XISO, CHD, CCI, ZArchive and extracted folders. The XDVDFS
  tree is rebuilt in memory and the game image is never modified. Mods are
  selected by title ID and optional version under `<data>/mods/`.
- **Scripted cheats** - a core-side VM runs the community `cheats.txt` line
  syntax with conditions, pointer chains, once/per-frame execution and
  little-endian writes. Scripts live in the per-title cheat JSON and upload,
  toggle, report compile/runtime errors and persist from the Memory and cheats
  workbench.
- **Extracted game folders** - a folder with a root `default.xbe` boots directly
  through the shared XDVDFS synthesizer, with no repacking; file-tree ZArchive
  uses the same builder.
- **Hard-drive save and download import** - import xemu saves (`xemu.toml`),
  saves folders and downloaded content/title updates, re-signing saves and
  `ContentMeta.xbx` for the configured console through the verified
  temporary-copy and `.bak` transaction; keys stay in memory.
- **Custom soundtracks** - **Import music...** builds `ST.DB` and WMA songs on
  `E:`, converting common formats with ffmpeg or copying readable WMA files,
  reusing unchanged songs and preserving a console `MUSIC` folder as
  `MUSIC.console`.
- **Controller types** - per-port and per-title selection of Xbox Controller,
  Controller S, steering wheel, light gun or Steel Battalion controller, with
  core XID devices, report sizes, pointer aim and lights output. Pointer
  viewport publication works on OpenGL and Vulkan and ignores capture readbacks.
- **5.1 surround and headset** - optional six-channel APU output through WASAPI,
  DirectSound, WAV or SDL with stereo fallback, and the Xbox Live Communicator
  on a controller expansion slot with microphone/earpiece enable and gain.
- **Console profile** - EEPROM video aspect, 480p/720p/1080i/PAL-60, audio mode,
  Dolby Digital, DTS and DVD region with masked updates, plus per-title video
  flags.
- **CRT beam simulator subframes** - the bundled beam preset can spread each
  console frame over 2-8 display refreshes fitted to the 50/60 Hz vblank.
- **Remaining emulator controls** - skip boot animation, hard FPU, disk shader
  cache, disc read-ahead, preferred Vulkan GPU, librashader runtime path,
  recording encoder preference, LAN adapter (pcap) profile and NAT port
  forwarding.
- **Console window** - the core game window is titled `Console` and is attached
  above the frontend as an owned or transient window.
- **Fixes** - pointer viewport preservation for captures and Vulkan, XBLC
  capture packet length and unread-queue bound, mono mix volume scaling, SBC
  fallback pad mapping, scripted cheat upload retry/merge/disable/error
  handling, 2 MiB file limit and CPU-thread serialized VM execution, frozen
  session controller types, LAN profile status, and JMP overlay
  override/revert/conflict handling.

See the [0.10.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.10.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

## Upgrade notes

- Existing `settings.json`, per-title overrides, input profiles and cheat files
  continue to load. New fields default to Xbox Controller, 5.1 surround and
  headset off/unattached, LAN profile off, and **Auto (keep EEPROM)** for the
  new EEPROM fields.
- Community mods are user-supplied files under `<data>/mods/`; nothing is
  downloaded or bundled. Hard-drive edits keep the previous image as
  `<image>.bak`. Non-WMA soundtrack conversion needs ffmpeg.
- Scripted cheats use console virtual addresses and are user code; only enable
  scripts from a source you trust.

## XGrid 0.9.0

XGrid 0.9.0 is a feature and performance release centered on core-owned
presentation, faster shell and media behavior, and per-title polish.

## Highlights

- **Vulkan shader presets** - optional `.slangp` presets run in the core through
  the dynamically loaded librashader 0.12.0 runtime, with four bundled presets,
  semicolon-separated parameter overrides, live control-channel updates, and
  fallback to the built-in filter when the runtime or preset is unavailable.
  Windows packages ship `librashader.dll`; Linux and macOS load a separately
  built runtime. Presets are presentation-only and excluded from screenshots
  and recordings.
- **Presentation extras** - signed overscan (-20% to 20%), per-edge crop
  (96 px horizontal / 72 px vertical), presentation FXAA, GPU downsampling
  (off, 1x, 2x, 4x) and host anisotropic filtering (0-16x) on OpenGL and
  Vulkan, with live updates.
- **Stats overlay and cadence** - core-drawn 5DO-style stats panel with rolling
  presented-frame p50/p95/p99/max, dropped frames, cadence, stage/audio/host
  lines and a frame-time graph; `STATS` version 10 (240 bytes) exposes the
  300-frame cadence to Activity.
- **Auto pacing and presentation gating** - new configurations default the
  frame-rate limit to **Auto** (display refresh, 60 fps fallback); unchanged
  pictures are not re-presented. **Maximum performance** also turns off
  anisotropic filtering, FXAA, downsampling and the shader preset.
- **Expanded per-title graphics** - the full graphics delta including crop,
  anisotropy, FXAA, downsampling and shader preset/parameters, with explicit
  **Off** and **Defaults** choices for shader presets.
- **Update prompt actions** - verified staged updates can **Install now**
  (restart after exit) or **Install on restart** (next exit), besides opening
  the package manually.
- **SDL3 on Windows** - Xbox/XInput and DirectInput/HID PlayStation pads
  (DualShock/DualSense) use SDL3 when available, with native XInput fallback.
- **Performance** - 256-block/16 MiB decoded media cache with background
  prefetch, coalesced shell statistics polling, lock-free runtime settings,
  Vulkan dynamic state/GPL/hybrid interpreter and async cache workers,
  shared-context OpenGL display/preload, faster CPU/APU/DSP hot paths, and LTO
  plus release QOM casts on x64 release cores.
- **Fixes** - storage-lock launch errors, hover-preview startup crash, library
  scan cancellation, recording capture-schedule skip, Vulkan VGA/display/fence
  fixes, multi-pass flip and positive-overscan preset footprint, cadence
  snapshot consistency, Windows poll timer handle leak and older 208-byte
  `STATS` compatibility.

See the [0.9.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.9.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

## Upgrade notes

- Existing `settings.json` values are preserved. New configurations default
  **Frame-rate limit** to **Auto**; explicitly saved limits keep their value.
- Per-title overrides remain compatible; missing graphics fields inherit
  globals and legacy `Renderer`/`Filtering` shortcuts migrate into `Graphics`.
- Windows packages include `librashader.dll` and the bundled presets. Shader
  presets still require Vulkan; Linux/macOS load a separately built runtime
  beside the core or from `XGRID_LIBRASHADER`.
- User firmware, libraries, save states, screenshots, recordings, covers and
  patches stay in their existing data folders.

## XGrid 0.8.1

XGrid 0.8.1 is a maintenance release for the 0.8 line. It completes the
first-run firmware setup, validates required files before a launch and updates
the shipped defaults.

## Highlights

- **First-run MCPX setup** - the wizard asks for the 512-byte MCPX boot ROM
  (`mcpx_1.0.bin`) alongside the BIOS, EEPROM and hard-disk images, with path
  validation and localized placeholders.
- **Launch preflight** - missing required firmware or storage files refuse the
  launch before the core starts, name the missing file in a toast, the status
  bar and the Activity log, and open Settings.
- **640x480 default resolution** - fresh configurations use the native window
  size across shell, headless and render-test settings.
- **Frame skip on by default** - missed presentation deadlines are dropped by
  default when an effective frame-rate limit is set.
- **Session-dismissible donation banner** - the **X** button closes it for the
  current run; it returns on the next start until a donation is confirmed.
- **Packaging fix** - `scripts/package.ps1` now parses its stale-output filter
  under Windows PowerShell.

See the [0.8.1 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.8.1.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

## Upgrade notes

- Existing `settings.json` files keep explicitly saved `StartupSize` and
  `FrameSkip` values; select **640x480** and enable **Skip missed frames** in
  Settings to adopt the new defaults, or use a fresh data folder.
- Existing firmware, library, save-state and patch paths are preserved.
- A dismissed donation banner is not saved and returns after restarting XGrid
  until a donation is confirmed.

## XGrid 0.8.0

XGrid 0.8.0 is the eighth alpha release. It brings NV2A accuracy and
fast-forward pacing up to date, adds the TAS studio, memory and cheat
workbench, offline hard-drive manager, four-console System Link rooms,
hardware video recording, signed recommended-settings patch catalog and staged
update apply with rollback, and hardens the media, updater and shell paths.

### Highlights

- **Core and display** - ported xemu 0.8.141 NV2A updates (OpenGL/Vulkan logic
  ops, YB16YA16 formats, degenerate primitives, PGRAPH vertex-shader constants,
  Vulkan occlusion queries); implemented clip rectangles, depth clipping,
  CLAMP_OGL, border-texture adjustment and PVIDEO overlay 1/SIZE_IN; fixed DVD
  authentication and cold-RAM dashboard title resolution; added 1x/4x/8x
  fast-forward with clock continuity and APU pacing, decoded-block media
  caching/read-ahead, auto frame limiting, incremental scans, extended
  diagnostics and opt-in RenderDoc capture.
- **TAS studio and recording** - edit `.xgin` timelines with markers, frame
  scrubbing, rerecord splicing, segment export, a core-drawn input display and
  deterministic RAM/frame-hash replay verification. Recording adds hardware
  H.264/AV1 backends alongside the MJPEG AVI fallback.
- **Memory and cheats** - guest-RAM hex viewer, exact/changed value scans,
  UTF-8/UTF-16LE text scans, watch list, confirmed freeze toggles and per-title
  cheat files with patch-format import/export. Guest memory never maps MMIO or
  device registers.
- **Hard drive manager** - offline raw/qcow2 Xbox HDD browsing and verified
  transactional FATX edits across C/E/F/G/X/Y/Z with `.bak` backups, restore,
  folder install, rename/delete and cache clearing.
- **Network play and comfort** - two- to four-console System Link rooms with
  room slots, readiness, local-player counts, direct NAT punching, host-star
  UDP relay fallback and two-cabinet Chihiro TCP links; couch controller
  navigation and a handheld preset.
- **Updates and patches** - staged update apply through a detached helper,
  startup handshake, automatic rollback and isolated user-data restoration;
  signed patch catalog with recommended per-title settings and one-click undo;
  bounded downloads, enforced stream timeouts and scoped GitHub tokens.
- **Reliability** - thread-safe netplay transport and bounded signaling,
  atomic input-recording saves, non-blocking headless press scheduling, FATX
  geometry alignment, ZArchive overflow checks, Chihiro CUE path confinement
  and archive quotas, sanitized XBE/GDB scripts, bounded disc title-id reads
  and stricter qcow2 backing/layout validation.

See the [0.8.0 release notes](https://github.com/purelogiccode/XGrid/blob/master/docs/release-notes/v0.8.0.md)
and the [documentation What's new](https://github.com/purelogiccode/XGrid/blob/master/docs/whatsnew.md).

### Upgrade notes

- Library, play-history, save-state, patch-catalog and update state files are
  versioned and migrate on first open; existing settings and play time are
  preserved.
- Signed patch-catalog entries, cheat files, input profiles and per-title
  overrides are optional; titles without them keep the global settings.
- Staged updates live under `%LOCALAPPDATA%\XGrid\updates` (the platform local
  application-data folder on Linux and macOS), with the helper started after
  the shell exits.
- Chihiro save states created before 0.7.0 remain rejected because the JVS
  buffer layout changed in 0.7.0.
- The render gallery is a render smoke test, not a playability rating.
