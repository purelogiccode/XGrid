# XGrid Core2 implementation plan

Core2 is the **secondary emulation core** in XGrid: the xbased 1.4.10 core under
`core/xbased/` hosted by `core/xgrid2/` as `XGridCore2.exe`. The primary core
remains the xemu-lineage `XGridCore.exe` under `core/xgrid/`; the Avalonia shell
owns the interface and every emulated pixel stays in the core process.

Status legend: `[ ]` not started, `[x]` done.

Rules for every step:

- The shell never receives, copies, filters or draws a frame. Core2 opens its
  own `Console2` window, presents through its Vulkan swapchain and draws its own
  overlays.
- Core2 is a service: one process per launch, loopback control channel with the
  XGrid protocol, XGDI shared-memory input and the same launch/data contracts
  where Core2 supports them.
- Core2 stays a separate GPL-3.0-or-later program. Upstream changes under
  `core/xbased/` are recorded in `core/xbased-patches/`.
- Every capability the shell offers is gated by the core manifest
  (`xgrid-core.json`, `core: "xbased"` and `features`), never by guessing from
  the executable name.
- Do not claim parity for a feature until it has a focused test and, where it
  affects play, a reference-title check or benchmark.

## 1. Core tree and fallback foundation

- [x] Import xbased 1.4.10 sources at `core/xbased/` with provenance.
- [x] Remove xbased's dashboard, menus, launcher and front-end UI from the
  tracked core tree; keep only the emulation core libraries, core tests, shaders
  and dependency fetcher.
- [x] Move the presentation, vsync and ASLR host pieces Core2 needs into
  `core/xgrid2/` and build `XGridCore2.exe` as a separate program.
- [x] Record the UI-removal edits in `core/xbased-patches/0001-remove-xbased-ui.md`.
- [x] Keep the retained `core/xbased/` sources identical to the
  `References2/xbased-1.4.10` snapshot except for the recorded edits.

## 2. Core identity, paths and selection

- [x] Parse the manifest `core` id (`xgrid` / `xbased`) and `features` list in
  `CoreCapabilities`; expose `IsXBased` and feature queries.
- [x] Resolve the secondary core through `XGRID_CORE2`, packaged
  `core/xgrid2/XGridCore2.exe` and built `core/dist/xgrid2/XGridCore2.exe`.
- [x] Add a Settings core selector (Primary / Secondary / explicit path) with
  availability diagnostics and a per-title core override.
- [x] Add a right-click game-library context menu for per-game settings with a
  direct **Game settings...** action and a **Core** submenu (inherit, primary,
  secondary) that saves the per-title override immediately.
- [x] Add a curated recommended-core catalog hook (title id -> primary/secondary
  with a short reason), shown as a suggestion in per-game settings and the
  game-info panel. The bundled list starts empty; entries are added
  progressively after verified title checks and never override an explicit user
  or per-title choice. The 2026-12-31 failed-title revisit identified nine
  Core2-rendering candidates for the catalog, pending shell-launch confirmation.
- [x] Gate Settings and title-override controls by the selected core's features
  (renderer, audio backend, save states, recording, cheats/mods, network,
  HDR/pacing/overlays and other primary-only controls) instead of showing
  xemu-only options for Core2, and repair unsupported draft values.
- [x] Make renderer choices understand the Core2 manifest (Vulkan-only
  secondary core).
- [x] Make diagnostics, session metadata and logs name the active core and its
  manifest version/build; reject cross-core save-state/session sidecars by core
  id.

## 3. Launch contract

- [x] Shell launch plan detects a Core2 manifest and skips xemu-only firmware,
  EEPROM and HDD-image requirements; Core2 needs a disc image or game folder,
  or boots the dashboard from its own HDD folder when the manifest lists
  `dashboard`, not a BIOS/MCPX/HDD image.
- [x] Build Core2 arguments and environment from `XemuLaunchSettings`:
  working/data directory, window size, fullscreen, disc, picture options,
  input sink, control file/token and basic Core2 core options.
- [x] Map shell settings to xbased core options: render scale, audio/HRTF,
  guest RAM, AV pack, language and PAL-60; validate RAM against Core2's
  64/128 MB support.
- [x] Map the remaining shell settings (video flags, shader preset/prebuild,
  audio mode, network mode, controller kinds) and validate/clamp them before
  launch.
- [x] Launch Core2 without writing or passing a xemu-only `xemu.toml`; keep the
  same process job, high-priority, log capture and graceful stop lifecycle.
- [x] Locate the Core2 `Console2` window for focus, keep-above and close.
- [x] Map the shell's LAN network profile to Core2: xbased's UDP LAN backend
  (`net=lan`) is advertised as manifest feature `network-lan-udp`; Settings
  offers **LAN (UDP broadcast)** for Core2 without the primary pcap adapter
  field, a saved pcap interface is dropped for Core2 launches, and launch
  templates/validation/tests cover the profile.
- [x] Map the shell's NAT port-forwarding rules to Core2: for the Default and
  Insignia NAT profile `BuildCore2Arguments` emits one
  `hostfwd=HOST:GUEST:PROTO` core option per rule (up to 32); xbased patch 0021
  parses them into `NcNetConfig` and calls `slirp_add_hostfwd()` for each at
  NAT startup, logging bind failures. The manifest advertises
  `network-port-forward`, Settings shows the NAT port-forward card for Core2, a
  manifest without the feature clears the rules at launch, and host, launch-plan
  and shell tests plus a live smoke cover the mapping.
- [x] Map the shell's System Link network-play bridge to Core2:
  `BuildCore2Arguments` emits xbased's new `net=udp` tunnel backend
  (`udpbind=127.0.0.1:<core port>`, `udpremote=127.0.0.1:<bridge port>`,
  patch 0023), which relays raw Ethernet datagrams with the bridge's loopback
  protocol and drops datagrams from other sources or of invalid length. The
  manifest advertises `network-system-link`; Network Play checks the selected
  title's core manifest before opening the lobby dialog and skips the primary
  core's BIOS requirement for Core2, and planning/validation gate the tunnel by
  the feature. Host/frontend tests and `udptest` cover argument mapping,
  validation, parsing and frame relay, and a live smoke verifies Core2 launching
  on the tunnel.
- [x] Pass the shell working directory to Core2 as its data directory and
  reject Sega Chihiro launches until Core2 supports them.
- [x] Define and test the full Core2 data folder layout under the shell working
  directory (HDD memory filesystem, HLE/shader caches, screenshots, save
  states, logs). `core/xgrid2/xgrid2_layout.c` resolves and creates
  `hdd/Partition0..2`, `hle/`, `mu/`, `savestates/`, `shaders/` and
  `screenshots/` (with `--screenshot-dir`/`--state-dir` overrides);
  `docs/reference/data-folders.md` is the map and `XGridCore2HostTests` covers
  the tree, overrides and blocked-path failure.
- [x] Explicitly report every unsupported launch combination (gdbstub, HDR
  without the `hdr` manifest feature, custom shader runtime without the
  `shader-runtime` manifest feature, unsupported audio backend or device,
  unsupported profiles, card images, non-player-1 Communicator, unsupported
  filters) instead of silently ignoring them.
- [x] Sanitize saved primary-only settings for Core2 launches while keeping
  them for the primary core: memory-card images and a Communicator outside
  Player 1 Slot A are dropped for the launch, HDR and the gdbstub are disabled
  unless the manifest lists `hdr`, 256 MB RAM is clamped to 128 MB, unsupported
  audio backends become Auto, the CPU clock cap is forced Off and
  manifest-gated launch options (`hdr`, `cpu-clock`, `media-readahead`,
  `audio-wav`, `audio-voice-workers`, `vulkan-device`, `controller-kinds`) are
  omitted when the manifest lacks them, and disc read-ahead is forced to its
  default 2 without `media-readahead`. The Settings draft filters the
  Communicator slots and disables the hidden gdbstub switches; direct
  `Validate()` still reports invalid combinations.
- [x] Map HDR output to Core2: `--hdr-mode off|hdr10|scrg`,
  `--paper-white N`, `--peak-white N` and `--tone-map clip|soft` feed xbased
  patch 0024, which checks Windows advanced colour for the game window's
  display, selects scRGB or HDR10 with scRGB -> HDR10 -> SDR fallback, and
  encodes an SDR window image (including filters, presets and core overlays)
  in a final presenter pass. Screenshots, recording, frame hashes and headless
  captures read the SDR image unchanged; `STATS` reports the active HDR mode.
  The manifest advertises `hdr`, the launch plan and Settings keep HDR only when
  the manifest lists it and `Validate()` rejects HDR for a manifest without it.
  `XGridCore2HostTests`, launch-plan and shell tests cover the options and
  gating; `scripts/core2-hdr-check.ps1` verifies the fallback and byte-identical
  SDR captures on the non-HDR test display.
- [x] Map the shell's CPU clock cap to Core2: `--cpu-clock off|stock|boost`
  selects an optional 733 MHz stock or 1.4 GHz modded guest instruction-issue
  cap (xbased patch 0026, `native/cpu/cpu_pace.c/.h` and the x86-64 JIT's
  block budget plus save/wait/restore stub). The same 1.45-cycles-per-
  instruction model as the primary core applies, guest timers/TSC/frequency
  are unchanged, and no pace instructions are emitted when the cap is off. The
  manifest advertises `cpu-clock`; Settings and per-title tuning offer the
  control only when listed, launch planning forces Off for a manifest without
  it, and `XGridCore2HostTests`/launch-plan/shell tests cover parsing, gating
  and the timing schedule.
- [x] Map the shell's disc read-ahead setting to Core2: `--media-readahead 0..4`
  maps 0 to read-ahead off and levels 1-4 to an 8, 16, 24 or 32 MiB xbased disc
  cache read-ahead window (default 2 keeps the existing 16 MiB behavior; patch
  0027 adds `nc_disc_cache_set_readahead()` in `native/core/disc_cache.c`).
  The manifest advertises `media-readahead`, Settings shows **Disc read-ahead**
  for Core2 only when listed, launch planning forces the default 2 for a
  manifest without it, and xbased's `disc_cache_test`, `XGridCore2HostTests`,
  launch-plan and shell tests cover the levels, parsing, argument mapping and
  gating.
- [x] Add shell tests for Core2 capability detection, launch planning, argument
  building, validation and window title selection.
- [x] Add Core2 host CLI tests and renderer-choice/UI gating tests beyond the
  launch foundation. `core/xgrid2/xgrid2_cli.c` parses the host arguments and
  `XGridCore2HostTests` covers every launch flag, positional disc/core options,
  help, media service and invalid command lines; `RendererChoicesTests`,
  `CoreFeatureSetTests` and `CoreSelectionShellTests` cover the renderer and
  capability-gated UI.

## 4. Control channel and host services

Core2 must implement the same line protocol and response shapes as the primary
core for every command the shell enables. Unknown or unsupported commands must
return `ERR` with a stable status so the shell can degrade cleanly.

- [x] Baseline playback: `PING`, `HELLO`, `PAUSE`, `STEP`, `SPEED`,
  `SPEED_GET`, `SPEED_SET`, `STOP`, `QUIT`, `WINDOW FULLSCREEN`.
- [x] Cross-platform line and HTTP control transports: the loopback line
  listener moved into `core/xgrid2/xgrid2_server.c` and the HTTP listener in
  `xgrid2_http.c` is no longer Windows-only. `XGRID_CONTROL_FILE` and
  `XGRID_CONTROL_TOKEN` expose the same authorized line protocol, command
  dispatcher, media-service gating and HTTP routes on Windows, Linux and macOS;
  `ignore SIGPIPE` and send flags keep a dropped client from ending the core.
  `XGridCore2HostTests` covers the live line and HTTP listeners (auth, commands,
  limits, restart and port-file cleanup), the host test target links libm on
  POSIX, and the Linux `XGridCore2` build passes `-media-service` probe/browse
  over both transports while rejecting machine commands. The Windows CLANG64
  manifest and the Linux CMake build include the same sources.
- [x] Statistics and events: `STATS`, `STATS_SUBSCRIBE`, `STATS_EXT`, `EVENTS`,
  `DIAGNOSTICS` with the shell's binary/text layouts. `STATS` reports Core2's
  SDL output ring as audio mode 4 (buffer, queued, callback period and
  underrun counters from xbased patch 0036) and counts late presentations from
  its own pacing deadlines, so Activity, overlays and headless reports show
  accurate Core2 audio and lateness diagnostics.
- [x] Runtime settings and `CONFIG`: Core2 compiles the shared
  `core/xgrid-core/settings/xgrid-settings.c` resolver through the
  `core/xgrid2/xgrid-core-compat` shim (with an `xgrid_event_emit` bridge into
  Core2's event ring). Launch flags populate the base configuration layer,
  environment variables override it, and `CONFIG GET`,
  `CONFIG SET key=value`, `CONFIG RESET [key]` plus the `DISPLAY` commands use
  the command layer with the primary core's JSON schema, values and sources.
  Effective changes apply live for filter, frame limit, frame skip, overlays
  and style, geometry, colour, crop, aspect/fit, anisotropy, FXAA, downsampling,
  preset path/parameters, present mode and HDR; `present.sink-mode` stays
  launch-only.
  The shell applies live aspect/fit changes (settings and per-title overrides)
  through `DISPLAY ASPECT` when the manifest lists `present-aspect-fit`, and
  live presentation mode and HDR changes through `CONFIG SET present.mode` and
  `CONFIG SET present.hdr*` when the manifest lists `present-mode-advanced` and
  `hdr`. The shell also maps the Vertical sync toggle in Auto mode to explicit
  `vsync`/`immediate` values and applies it live with the presentation mode on
  both cores; the primary Vulkan presenter rebuilds its swapchain when the
  requested present mode changes (xemu patch 0270).
  `XGridCore2HostTests` covers the parser, resolver layers, JSON, strings and
  config events; `scripts/core2-smoke.ps1` verifies `CONFIG` over HTTP.
- [x] Optional HTTP control transport: `core/xgrid2/xgrid2_http.c` starts
  beside the line channel from `XGRID_CONTROL_FILE`/`XGRID_CONTROL_TOKEN`,
  writes the port to `<control-file>.http`, requires the same Bearer token and
  serves `GET /health`, `GET /events?after=N`, `GET /stats`, `GET /config` and
  `POST /command` through the same serialized dispatcher (including
  `-media-service` gating). Both cores serve `/config` from `CONFIG`; `/stats`
  carries the binary `STATS` snapshot base64 in `data`. `XGridCore2HostTests`
  covers the envelope/raw-JSON conversions and a live listener (routes, auth,
  invalid requests, limits and restart), `scripts/media-service-check.ps1`
  verifies HTTP in machine-less mode, and `scripts/core2-smoke.ps1` checks the
  full-session endpoints.
- [x] Presentation (xbased-supported subset): `DISPLAY FILTER` (nearest,
  bilinear, scanlines, CRT, CRT curved, slot/shadow masks, FSR), core FPS
  overlay, color, geometry, crop, anisotropy, FXAA, downsample,
  preset/preset-params.
- [x] Presentation pacing commands: `DISPLAY FPS` frame-rate limit (Auto,
  unlimited or a 1-1000 fps cap, resolved from the display refresh and scaled
  with fast-forward) and `DISPLAY FRAMESKIP` missed-deadline dropping; the
  manifest advertises `frame-rate-limit` and `frame-skip`.
- [x] Presentation overlay commands: `DISPLAY DIAGNOSTIC`, `DISPLAY
  STATS-OVERLAY`, `DISPLAY INPUT-OVERLAY` and the six `DISPLAY OVERLAY-*` style
  options. Core2 draws FPS, diagnostics, statistics and input-display panels
  itself through xbased's overlay texture/triangle API; the manifest advertises
  `overlay-diagnostics`, `overlay-stats`, `overlay-input` and `overlay-style`.
  Core2's diagnostics panel reports the counters it tracks (presentation
  cadence, frame limits, audio, RAM, title and frame counters) rather than the
  primary core's shader-cache/host-usage rows.
- [x] Screenshots: `SCREENSHOT` writes a core-side PNG to the configured
  directory, emits `Screenshot Saved: <name>` and reports failures.
- [x] Save states: `SNAPSHOT REFRESH/STATUS/COUNT/NAME/SIZE/SAVE/LOAD/DELETE`
  over xbased's native state store, including automatic/session snapshots and
  state compatibility rules. Core2 stores `<name>.hxs` files in the shell
  `xemu/savestates/` folder (passed with `--state-dir`), performs saves on a
  worker thread while the window keeps presenting, and loads by checking
  compatibility and restarting the run with the state's XBE and `loadstate`;
  the manifest advertises `save-states`.
- [x] Disc operations: live `DISC LOAD`/`DISC EJECT` with `DISC STATUS` and
  `DISC ERROR`. `core/xgrid2/xgrid2_disc_swap.c/.h` holds the one queued
  request and its status/error contract; the main loop runs it serialized
  against snapshot saves. xbased patch 0037 adds the guest-pause work
  coordinator (`nc_pause_run_work`), `nc_core_disc_swap()` (validate the new
  image first, quiesce devices, drain disc I/O and reader folder walks,
  replace the disc in place, re-bind open disc files by path or end them,
  reapply mods' file overlays, restart the disc cache, and advance
  `HalReadSMCTrayState`'s change count) and reports SMC tray-eject writes as
  `DiscSwapRequest` value 1. Failed loads keep the current disc and emit
  `DISC_INVALID`. The manifest advertises `disc-swap`, so the shell's Open
  Disc, Eject, Library disc change and playlist **Next disc** use live swaps;
  a manifest without `disc-swap` still keeps the restart fallback
  (`Core2PlaylistShellTests`), and the fake-core shell test covers live
  `Next disc` insertion. `XGridCore2HostTests`, xbased host tests and the live
  `core2-smoke.ps1` disc reload cover the path.
- [x] Dashboard boot and in-process relaunch: Core2 accepts `--dashboard`
  (with the `none` disc positional, xbased's `dash` option) to boot
  `hdd/Partition2/xboxdash.xbe` with an empty tray, and the shell maps an empty
  disc path to `--dashboard none` when the manifest lists `dashboard` while
  still rejecting dashboard launches for a manifest without it. The host keeps
  its window, presenter, cache drives and memory-unit working folder across a
  guest relaunch: `core/xgrid2/xgrid2_session.c/.h` chooses the run-end action,
  the main loop tears down with `nc_core_end(&g_core, true)` for a relaunch
  handoff and reboots with `nc_core_set_relaunch(true)`, or boots the dashboard
  again after `HalReturnToFirmware` using xbased patch 0038's
  `nc_ex_returned_to_dashboard()` flag. Live disc inserts supply a disc launched
  from the dashboard. In-process program changes emit `TitleChanged` (value is
  the new XBE title id) or `DashboardShown` state events; the shell follows the
  matching library title, starts or completes play-history and play-time
  sessions, applies the matching title's live-tunable input profile and
  picture/pacing overrides (restoring the global values on dashboard return),
  loads its per-title patch files for automatic application, and restores the
  dashboard view without stopping the core.
  `XGridCore2HostTests`, the fake-core shell tests and the launch-plan tests
  cover the CLI, session decision, argument mapping, validation, feature gate
  and shell title/dashboard following; a live dashboard smoke boots from a
  local HDD folder, inserts a disc live, captures a screenshot and quits.
- [x] Guest memory: `MEMORY SIZE/READ/WRITE/HASH` restricted to guest physical
  RAM, including the shell's hex viewer, scans, freeze writes and per-title
  patch writes; writes mark the HLE dirty tracking and the manifest advertises
  `guest-memory`.
- [x] Frame hash: `FRAME HASH` for the next presented core frame and TAS
  determinism checks. Core2 captures its game picture through the presenter's
  game-only shot path, hashes the RGB pixels inside the core with FNV-1a and
  returns only hash, geometry and frame count; the manifest advertises
  `frame-hash`.
- [x] Audio commands: `AUDIO` reports the active SDL backend; `AUDIO
  BACKEND` stores a backend choice for the next launch, `AUDIO DEVICE` stores
  an SDL device name and updates the selected device (or clears it back to the
  system default when no name is given), and `AUDIO REOPEN`
  rebuilds the running SDL output stream on the selected device (or the system
  default) through xbased patch 0039's `nc_audio_reopen()`, reporting 0 on
  success or -1 on failure, and switches a silently draining live run to a
  stream once a device becomes available (patch 0040). A failed open keeps the
  current stream or drain pacing, and SDL device add/remove events reopen while
  a run is live; the manifest advertises
  `audio-reopen`, so changing **Output device** while a title runs switches the
  stream live in the shell, including clearing it back to the system default.
  `AUDIO VOLUME 0..1` changes the running gain through
  `nc_audio_set_volume()` and updates the launch value; the manifest advertises
  `audio-volume`, so **Volume limit** changes apply live in the shell; the
  primary core also implements `AUDIO VOLUME` through xemu patch 0267. Pause
  uses the playback `PAUSE` command.
- [x] WAV audio capture: `--audio-wav PATH` writes the mixed APU output as
  48 kHz 16-bit PCM WAV (stereo, or six-channel WAVE_FORMAT_EXTENSIBLE with
  5.1 surround) through xbased patch 0015; capture-only launches use SDL's
  dummy driver, the header sizes finalize at exit, and the manifest advertises
  `audio-wav` so Settings offers **WAV capture** for Core2. Launch validation,
  argument mapping, CLI parsing and a stereo/5.1 live smoke cover it.
- [x] Voice-processor workers: `--voice-workers N` passes xbased's `workers=`
  option (patch 0016; the existing `NC_APU_WORKERS` environment is compiled out
  in release builds); the manifest advertises `audio-voice-workers`, Settings
  offers **Voice workers** (0-16) for Core2, and the launch plan/argument tests
  cover the mapping.
- [x] SDL playback device selection: `--audio-device NAME` passes xbased's
  `audio-device=` option (patch 0017), resolving the name against SDL's playback
  list with default fallback and selected-device 5.1 fitting; the manifest
  advertises `audio-device`, Settings offers a free-form device field for
  Core2's Auto/SDL backends, and launch/validation tests cover gating and
  argument mapping.
- [x] Memory units: image-backed `XMU` attach/detach/status/path. Core2 owns
  eight slots (four players, expansion slots A and B): `core/xgrid2/xgrid2_xmu.c`
  validates an 8 MiB FATX image, extracts it into a per-slot working folder for
  xbased's kernel file layer while attached, and writes the folder back into the
  FATX image on eject or a clean core stop (temporary file plus atomic replace).
  `--mu PLAYER:SLOT:PATH` attaches launch-time cards; runtime `XMU ATTACH`,
  `XMU DETACH`, `XMU STATUS`, `XMU ERROR`, `XMU ATTACHED` and `XMU PATH` use a
  queued worker and follow the primary core's status/error contract. Patch 0025
  gives xbased eight per-slot memory-unit partitions and raw metadata heads,
  loads an existing image into the USB unit, and plugs or ejects each unit at
  its controller hub port (slot A port 2 unless the Communicator holds it, slot
  B port 3). The manifest advertises `memory-units`, the shell maps saved card
  paths through `--mu` when the manifest lists it (omitting them for an older
  manifest), and edits remain blocked while a card is attached.
- [x] Controller and Communicator mapping: controller kinds are mapped per port
  (Steel Battalion, light gun, wheel, gamepad); the Communicator attaches in
  player 1 slot A with `voice=1` and its microphone/earpiece enable switches and
  0-200% gains map to xbased's `voicemic`/`voicemicgain`/`voiceear`/`voiceeargain`
  options (patch 0008). Other Communicator slots remain rejected.
- [x] Scripted cheats: `CHEAT CLEAR/ADD/LINE/SET` over xbased's native cheat
  engine, with a recorded upstream patch making the engine safe for live host
  commands while the guest CPU thread runs its vblank cheat pass; the manifest
  advertises `cheats` and the shell's scripted-cheat workbench uploads and
  toggles scripts on Core2.
- [x] Mods: xbased mods manifest handoff, disc file overlays and XBE patches
  driven by the shell's community-mod manager. Core2 reads `XGRID_MODS_DIR`,
  resolves the disc's `default.xbe` identity, parses `.ips`, `.JMP` and
  `mod.txt`/`files/` (including `refresh:` and `[$u\...]`), stages patched
  files, and passes an xbased manifest; the manifest advertises `mods`. A
  recorded upstream patch makes the `refresh:` rate exact across 20-480 Hz.
- [x] Xbox console trainers: the shell's Memory and cheats workbench discovers
  `.etm`/`.xbtf` files under `<data>/trainers/<TITLEID>/`, parses their titles,
  option labels and build checks, and saves enabled option states in
  `selected.json`. `BuildCore2Arguments` passes each armed trainer as
  `xcheat=<path>|<states>` to xbased's native loader (the manifest advertises
  `trainers`), while the primary core injects the same selections into the
  in-memory XBE overlay before entry. Both cores skip damaged or other-title
  files; `xcheattest`, `test-xgrid-trainers`, launch-plan/shell tests and live
  headless smoke runs on both cores cover the path.
- [x] Texture packs: the shared `core/xgrid-core/textures/` module parses
  canonical Xbox texture formats, hashes unswizzled RGBA8 level 0, loads
  PNG/DDS replacements with generated mip chains and writes canonical PNG
  dumps. `xgrid2` passes `XGRID_TEXTURE_PACKS_FILE`/`XGRID_TEXTURE_DUMP_DIR`
  (and accepts standalone `--texture-packs FILE` / `--texture-dump-dir DIR`),
  `pbres.c` substitutes replacement RGBA8 texture data in the draw arena, and
  the manifest advertises `texture-packs`; the shell's **Game info > Texture
  packs** card manages pack folders, metadata, enable toggles and dumping.
  `texpacktest`, shell/launch-plan tests and live Core2 dump/replacement smoke
  runs cover the path.
- [x] Input recording/replay and TAS commands, plus frame-hash verification.
  Core2 implements `.xgin` v2 recording/replay (`INPUT RECORD/PLAY/UNTIL/
  RERECORD/INFO/ERROR/STATE`), applies samples at the guest's controller read
  through a recorded xbased input-report hook (patch 0006), and pauses bounded
  replays at the target frame. The manifest advertises `input-recording`, `tas`
  and `frame-hash`.
- [x] Video/audio recording: Core2 records its game picture as MJPEG AVI 1.0
  with 48 kHz stereo PCM audio. `core/xgrid2/xgrid2_record.c` requests
  game-only JPEG frames through xbased's quality-controlled shot path (patch
  0018), spools the mixed APU output as raw stereo PCM (patch 0019), resamples
  it to the video duration and writes the two-stream AVI with an `idx1` index.
  `RECORD START/STOP/STATUS/ERROR/EXTENSION/ENCODER` match the primary
  control contract, the manifest advertises `recording`, and the shell enables
  Record/F9 and the recording settings with a Core2 MJPEG encoder option.
  `XGridCore2HostTests` covers command parsing, AVI writing, audio muxing and
  capture failures; a live smoke validates codec, frame count, duration and
  audio with `ffprobe`. Input recording, TAS and frame hashing remain separate
  features.

## 5. Input, presentation and pacing

- [x] Read the XGDI shared-input section on Windows: four pads, speed, rumble
  return, the shell publish timestamp inside each pad seqlock and the rolling
  shell-to-controller input delivery latency window reported through `STATS`.
- [x] Read and verify the XGDI v5 shared-input section on POSIX hosts: the
  mapping, pad seqlock reader, latency window, speed write and rumble tail live
  in `core/xgrid2/xgrid2_xgdi.c`/`.h`; it opens a Windows named mapping or the
  POSIX shared-memory file path the shell publishes. `XGridCore2HostTests`
  creates each host's section and verifies header validation, startup skip,
  odd mid-write retry, changed-sequence latency, speed clamping and rumble
  writes on Windows and Linux. Rumble writes now complete an odd/even sequence
  (previously a single increment left the shell reading an odd sequence after
  the first change), so one-shot and continuous rumble changes become visible
  immediately. The Linux WSL build and host tests pass against the same code.
- [x] Mouse record and capture flag on the XGDI section: click-to-capture
  relative mouse mode in the `Console2` window, accumulated relative motion and
  five buttons in the record, consumed capture click, and release on Esc, focus
  loss or the shell clearing the request.
- [x] Map the shell pad record exactly to xbased's `NcPadState` and controller
  kinds: black/white, thumb clicks, trigger scaling and clamped sticks for
  gamepads and steering wheels; light-gun pointer aim/reload and on-screen report
  semantics; Steel Battalion seven-word state decoding, pointer aim/buttons,
  neutral defaults and restored switch/gear/tuner state. SBC guest polls are
  recorded/replayed through the SBC report hook (patch 0007).
- [x] Keep the standalone keyboard fallback and SDL controller path when no
  shell input section is supplied. `xgrid2_standalone.c` maps SDL gamepads to
  the standard XGDI words, merges player 1's keyboard and gamepad records, and
  the host hot-plugs up to four pads with SDL rumble feedback. Steel Battalion
  ports remain neutral without a shell because they need the seven-word SBC
  record.
- [x] Window management: `Console2` title, resize, fullscreen toggles and
  display-change vblank refresh; the game window forwards F6/F7/F9/P/F10 and
  Esc events, handles F8/F11/Alt+Enter/Space locally, and emits
  focus/minimize events for auto-pause (`xgrid2_hotkeys.c`, covered by
  `XGridCore2HostTests` and a live window smoke).
- [x] Presentation mapping for aspect/fit, integer scaling, overscan, crop,
  FXAA, downsample, color/gamma/calibration, FSR/nearest/bilinear upscaling,
  built-in filters and librashader preset paths/parameters. Brightness,
  contrast, saturation and gamma now use the shell's exact primary-core
  formulas through xbased's calibration curve (patch 0013).
- [x] Map the built-in presentation filter ids to xbased's presenter:
  nearest, bilinear, FSR 1.0, soft scanlines, CRT, CRT curved, sharp bilinear,
  bicubic, Lanczos, Scale2x, slot/shadow masks and CAS. `xgrid2_filter.c`
  selects xbased's CRT kind and look; patch 0011 adds the mask kinds (aperture
  grille, staggered slot, shadow-mask dots) and the orientation-consistent mask
  track, so the four CRT profiles render distinctly; patch 0014 adds the
  sharp-bilinear, bicubic, Lanczos-2, Scale2x and CAS shaders and pipelines.
  `XGridCore2HostTests` covers the mapping and out-of-range ids return
  `ERR -2`; a live smoke exercises every filter.
- [x] Map the shell's VSync setting and Auto/VSync presentation mode to
  Core2: `--vsync 0|1` calls xbased's `hle_present_set_vsync()` before the
  presenter starts (Auto follows the toggle, explicit VSync forces FIFO);
  `XGridCore2HostTests` and the shell launch-argument tests cover both.
- [x] Map advanced presentation modes to Core2: `--present-mode
  auto|vsync|mailbox|immediate|vrr` calls xbased's new
  `hle_present_set_present_mode()` (patch 0022), which chooses the requested
  Vulkan present mode with mailbox -> immediate -> FIFO and
  immediate/VRR -> mailbox -> FIFO fallbacks while beam subframes still force
  FIFO; `STATS` reports the active mode through `hle_present_get_present_mode()`.
  The manifest advertises `present-mode-advanced`, Settings offers Mailbox,
  Immediate and VRR for Core2 when listed, and host, launch-plan and shell tests
  cover the mapping; a manifest without the feature forces Auto and omits
  `--present-mode` so older builds launch cleanly, and a live smoke verifies
  the active `STATS` mode for V-Sync, Mailbox, Immediate and VRR.
- [x] Map exclusive fullscreen to Core2: `--fullscreen-exclusive` makes
  `XGridCore2` select the current display's largest mode through
  `SDL_SetWindowFullscreenMode()` when entering fullscreen (startup, F11,
  Alt+Enter or `WINDOW FULLSCREEN`), falling back to borderless fullscreen when
  the mode or switch is unavailable; the display-refresh readout prefers the
  active fullscreen mode. `WINDOW EXCLUSIVE 0|1` updates the preference live
  for the next fullscreen entry; the manifest advertises
  `exclusive-fullscreen` and `exclusive-fullscreen-live`, Settings and per-title
  tuning keep **Exclusive fullscreen** for Core2 only when listed, and host,
  launch-plan and shell tests cover parsing, argument mapping, live updates and
  manifest gating; the primary core also handles `WINDOW EXCLUSIVE` through
  xemu patch 0269. A live smoke verifies startup and runtime fullscreen
  toggling, attempting the exclusive mode switch and exercising the borderless
  fallback when the display rejects the driver's mode change.
- [x] Map aspect ratio and fit mode to Core2: `--aspect` accepts `native`
  (the frame's own pixel shape), and `--fit scale|center|stretch` carries the
  shell's fit mode. Patch 0012 adds xbased's centered 1:1-pixel fit with
  crop/overscan clipping and integer-scale precedence; `XGridCore2HostTests`,
  shell launch-argument tests and xbased's `test_fit` cover the mapping.
  `DISPLAY ASPECT <aspect> <fit>` applies the picture shape live through the
  main-loop display pending queue, the manifest advertises
  `present-aspect-fit`, and the shell applies settings and per-title aspect/fit
  changes live when listed; the primary core also handles `DISPLAY ASPECT`
  through xemu patch 0268.
- [x] Schedule librashader subframes for the CRT beam simulator on Core2:
  `xgrid2_preset.c` detects the beam preset path and counts the vblank's 2-8
  display refreshes per frame; while active Core2 sets xbased's subframe
  count and lock maximum, paces at the display refresh instead of a lower
  frame-rate limit, and drops to single-subframe during fast-forward or
  displays that do not fit (with a warning event/log). Runtime preset changes
  are resolved on the control thread and applied on the main loop; preset
  build failures emit an error event. `XGridCore2HostTests` covers the path
  match and subframe count, and a live smoke covers the beam fallback event
  and runtime preset switching.
- [x] Map the shell's bundled signal shader presets to Core2:
  `signal/ntsc-composite.slangp`, `signal/ntsc-svideo.slangp`,
  `signal/ntsc-rf.slangp` and `signal/pal-composite.slangp` resolve to
  xbased's shipped NTSC/PAL decoupled-guest presets and run in xbased's
  video-signal slot, while the CRT and beam presets stay in the tube slot.
  `XGridCore2HostTests` covers every alias and a live smoke loads and switches
  the signal presets through the host.
- [x] Core-drawn overlays (FPS, diagnostics, statistics, input display) and
  frame-rate limit/frame-skip pacing, with the manifest advertising the
  supported overlay features.
- [x] Core2 Vulkan device selection/preference and renderer capability manifest;
  no OpenGL/OpenGL-only features advertised by Core2. The manifest advertises
  `vulkan-device`; `--vulkan-device NAME` sets xbased's `XBASED_GPU` before
  Vulkan starts, and patch 0009 makes xbased match the exact physical-device
  name (keeping decimal index support for the debug `XBASED_GPU` variable) and
  fall back to the normal GPU order when the requested device is absent.
- [x] Custom librashader runtime path: xbased patch 0020 makes the HLE slang
  loader check `XGRID_LIBRASHADER` first, requiring an existing regular file
  and otherwise falling through to the program folder and platform search on
  Windows and POSIX. The manifest advertises `shader-runtime`; Settings keeps
  **Shader runtime** available for Core2, and the launch plan clears the path
  when a secondary manifest omits the feature. Shell and launch-plan tests cover
  the gating and environment mapping; a live smoke covers a valid Unicode
  override and missing/directory invalid paths falling back to the program
  search.
- [x] Per-frame path has no shell dependency: the core owns presentation,
  capture and overlays, and the shell reads only the shared display counters
  and input sink. `scripts/core-performance.ps1` measures first-frame time,
  steady frame time, 1% low, input delivery latency and peak core memory for
  the primary core and Core2 against recorded baselines in
  `benchmarks/core-performance/`; the hot input and presentation loops add no
  per-frame shell call or heap allocation.

## 6. Media, saves and compatibility

- [x] Confirm and expose Core2 media support for ISO/XISO, CHD, CCI, ZArchive
  and extracted game folders, including folder `default.xbe` discovery. Core2
  compiles the shared XGrid ZArchive reader and XDVDFS synthesizer
  (`core/xgrid-core/block/xgrid-zar-image.c`, `xgrid-xdvdfs-image.c`,
  `xgrid-iso.c`, `xgrid-decode-cache.c`) against the small
  `core/xgrid2/xgrid-core-compat` QEMU/GLib shim into `xbased_native` (xbased
  patch 0029), wired through `native/core/zar_image.c` into `xdvdfs.c` and the
  media service (`xgrid2_media_path.c`). Entry-form and file-tree archives
  both boot and are identified/browsed through `MEDIA PROBE`/`MEDIA BROWSE`;
  `zartest` covers the reader, wrapper and damage rejection, and live Core2
  media-service/boot checks cover both archive forms.
- [x] Implement `MEDIA PROBE` and `MEDIA BROWSE` in the Core2 control channel
  and a `-media-service` machine-less mode with the same JSON response shapes
  as the primary core; the manifest advertises `media` and the shell selects
  Core2's media service when it is active.
- [x] Save-data location and persistence for Core2: the folder-backed hard disk
  is documented under `<data>/xemu/hdd`; the shell's Hard drive page switches to
  that folder, imports xemu saves, saves folders and downloads/title updates into
  `Partition1` with signatures rewritten for Core2's `eeprom.bin` identity (or
  the legacy hard-disk key and a planned `eeprom.mac` before its first run,
  retail certificate key, installed ContentMeta.xbx metadata and `imported/`
  source-key notes). The page also has a built-in browser and editor for
  `Partition1` (E:) and `Partition2` (C:) with folder navigation, new folder,
  single-file import/export, rename and delete using FATX name validation,
  case-insensitive lookups, staged SHA-256-verified writes and rollback, while
  still offering **Open HDD folder**. `XboxHddFolderImporterTests`,
  `XboxHddFolderWriterTests` and `Core2HddImportShellTests` cover imports,
  browser operations, rollback and shell wiring.
  Memory-card images live wherever `MemoryCards` points; Core2 keeps attached
  cards' extracted files under `<data>/xemu/mu/slotN` and writes them back to
  their FATX images on eject and clean shutdown, with the Memory cards page
  available when the manifest lists `memory-units`.
- [x] Map the shell's console profile (EEPROM region, language, video/audio
  flags, DVD region) onto xbased core options without conflicting settings.
  Core2 passes `region`, `videostd`, `videoaspect`, `p480`/`p720`/`i1080`,
  `pal60`, `consoleaudio`, `ac3`/`dts` and `dvdregion`; patch 0010 resolves
  masked video/audio bits and keeps `auto` values from replacing the stored
  EEPROM or xbased's automatic multi-region behavior. The manifest advertises
  `console-profile`, and `XGridCore2HostTests` covers the parser/resolver.
- [x] Decided and documented Chihiro support for Core2: Core2 does not target
  the Sega Chihiro machine and launch validation rejects Chihiro before start
  with a clear message; the Chihiro guides state to select the primary core.
- [x] Version, compress and integrity-check Core2 save states: `.hxs` payloads
  (state header + section bodies) are written and read through the shared
  XGrid snapshot container v1 (`core/xgrid-core/snapshot/xgrid-snapshot-format.*`:
  zlib stream + SHA-256 header), shared with the primary core's qcow2 VM-state
  stream. Raw `.hxs` states from older Core2 builds remain readable; damaged
  payloads are refused with a readable reason (xbased patch 0028, host
  `cache_test` coverage).
- [x] Ensure save-state format/version checks and build identity are surfaced
  in the shell with a core id so xgrid and xbased states cannot be confused.

## 7. Shell integration and UX

- [x] Core selector in Settings (Primary / Secondary / explicit binary) with
  clear missing-file diagnostics.
- [x] Per-title core override in the game info/title tuning UI, with a
  recommended-core/catalog hook for titles that need Core2.
- [x] Capability gating across Library/Game/Settings: renderer choices, audio
  backends, save states, screenshots, recording, cheats, trainers, memory cards,
  mods, network profiles, guest memory, TAS/frame hash and headless options
  follow the selected/running core manifest; the Hard drive page switches to
  Core2's folder-backed view when `xemu-hdd` is absent.
- [x] Cache management integration: the shell's combined shader-cache size,
  2 GiB trim, Settings Clear cache, Library clear and Game info per-title cache
  stats/clear include Core2's `hle/hle_spirv`, `hle/hle_spirv-vk11`,
  `hle/hle_pipeline_cache`, `hle/hle_pipelines` and legacy
  `hle/hle_pipeline_cache.bin` files without touching unrelated `hle/` scratch
  data; `Cache shaders to disk` maps to xbased's `prebuild=` option.
- [x] Core2 status/error reporting in Activity, diagnostics, bug reports and
  logs; manifest version/build and features shown in About/session details.
- [x] CLI/headless flags work with Core2: `XGRID_DISPLAY_SHM` opens
  `core/xgrid2/xgrid2_display.c`'s counters-only `XGDS` shared section, hides
  the `Console2` window, and publishes presented frame counters; screenshots
  and recordings use Core2's own capture path. The manifest advertises
  `headless`, `XGridCore2HostTests` covers the shared header, and a shell
  headless smoke runs Core2 through `XGrid.exe --headless` with a JSON report.
  `XGrid.Cli test` builds the launch with `CoreFlavor = xbased` when the
  selected manifest says `xbased`, so `--core core/xgrid2/XGridCore2.exe
  --renderer VULKAN` uses the Core2 argument path instead of `-config_path`
  (fixed in c8dffa50; verified with a Gravity Games Bike render PASS and the
  `LaunchPlanner_UsesTheXBasedFlavorForCore2ScriptedRuns` test).
  A Core2 manifest without `headless` still fails early in `HeadlessRunner` (all
  `--headless`/`--benchmark` and implied-headless switches, including per-title
  overrides) and `XGrid.Cli test` with exit code 2; the shared capability check
  lives in `CoreCapabilities`, and windowed CLI overrides continue to work with
  Core2.
- [ ] Keep user documentation and wiki in sync for every user-visible Core2
  behavior.

## 8. Packaging, licensing and CI

- [x] Package `XGridCore2.exe`, `xgrid-core.json`, `librashader.dll`, `COPYING`
  and `LICENSE` under `core/xgrid2/` in every release that ships Core2; update
  package-verify checks. `scripts/package.ps1` detects an optional staged
  `xgrid2/` folder beside each RID's core (or the host's matching
  `core/dist/xgrid2`), copies the executable, manifest, licenses, platform
  librashader library and shader presets, strips when the matching toolchain is
  available, signs the Windows executable and records `core2` in
  `package-manifest.json`; `scripts/package-verify.ps1` checks the file set,
  presets, manifest identity/version/build and executable architecture and
  rejects unlisted Core2 files. `native-media.yml` builds and stages Core2 for
  `win-x64` (CLANG64, pinned librashader release) and `linux-x64` (Ubuntu 22.04
  via `scripts/build-native-xbased.sh` with `librashader.so` built from the
  pinned source), merges the `core/xgrid2/` folders into `xgrid-cores`, and
  `scripts/stage-release-bundle.sh` copies a staged `xgrid2/` folder into
  AppImage/macOS bundle stages; the AppImage `AppRun` also exports
  `XGRID_CORE2` when Core2 is bundled.
- [x] Build `XGridCore2.exe` from the tracked trimmed tree with the pinned
  CLANG64 toolchain and fetched dependencies; verify `--help`, manifest and
  the trimmed core host tests.
- [x] Keep `scripts/build-native-xbased.ps1` reproducible and pinned; document
  the CLANG64 toolchain and dependency fetch. `core/xbased-clang64-packages.lock`
  records the tested CLANG64 package closure (`scripts/msys2-lock.ps1 -Core2`),
  xbased dependencies remain commit-pinned in `core/xbased/tools/fetch_deps.sh`
  and the librashader release is SHA-256 checked; the build script gained
  `-HostTests`, and `docs/development/building.md` documents the toolchain,
  dependency fetch, `-NoLto`/`-Clean` and HLE tests.
- [x] Add a Core2 build/CI job (at least manifest inspection and a smoke launch
  where a GPU runner is available). `native-core2-windows` builds with CLANG64,
  runs `XGridCore2HostTests` and the xbased HLE tests, and checks the manifest,
  CLI help and staged files; `native-core2-linux` runs
  `scripts/build-native-xbased.sh --host-tests --no-librashader` (pinned
  dependency fetch, `XGridCore2`, protocol/input/control host tests), checks
  the Linux manifest and CLI, and runs the xbased HLE tests. The Linux build
  script uses the same CMake project and writes the same manifest/layout under
  `core/dist/xgrid2`; patches 0032 and 0033 make Release ThinLTO and the HLE
  tests link on POSIX, and patch 0034 lets the dependency fetch skip the
  optional Cargo librashader build for CI.
  `native-core2-windows-smoke` runs `scripts/core2-smoke.ps1` on the
  self-hosted GPU runner when `XGRID_RENDER_PARITY_DISC` is configured.
- [ ] Keep `THIRD_PARTY_NOTICES.md`, licensing/source-availability/release docs
  and `core/xbased-patches/` current with every upstream edit.
- [ ] Verify release archives carry corresponding source for Core2 and that no
  firmware/game data is added.

## 9. Testing and performance gates

- [x] Failed-title render-gallery revisit: all 21 titles that failed the
  published 1,350-CHD primary-core gallery were retested on the primary
  OpenGL core and Core2 Vulkan with 20s/30s captures, 45s/60s retries and the
  25s/40s/50s/55s/60s extra pass. The primary core renders only Pro Fishing
  Challenge at 45s/60s, as visually corrupt vertical stripes with DSP warnings;
  Core2 renders 9 of the 21 with real title/game frames: GTA San Andreas
  (Europe), GTA San Andreas (Germany Rev 1), Gravity Games Bike, Lara Croft
  Tomb Raider - Legend, Mace Griffin, Marvel vs. Capcom 2, Prince of Persia -
  The Sands of Time, Pro Fishing Challenge and Test Equipment Boot Loader
  Utility. The 12 remaining Core2 failures are six disc/XBE defects (missing or
  unparsable `default.xbe`), five guest exceptions or relaunch failures
  (Magic demo, Monster Garage, NBA Inside Drive 2004 beta, NFL Fever 2004 and
  Star Wars - The Clone Wars & Tetris Worlds) and Metal Gear Solid 2 beta
  staying black. Results and per-title table are in
  `docs/reference/compatibility-matrix.md`; evidence stays in the ignored
  `wt-data/compat-revisit/` tree.
- [ ] Publish a Core2 gallery column or add the nine verified Core2-rendering
  titles to the recommended-core catalog after checking them through a shell
  launch. Keep the published primary-core gallery counts unchanged unless the
  primary core is rescanned.
- [x] Core2 host unit tests: `XGridCore2HostTests` covers the control
  parser/dispatcher, data-folder layout and paths, snapshot path/list handling,
  XGDI input/mouse/pad mapping, standalone input, media probe/browse, mods,
  cheats, texture-pack gating, console profile/options, presentation filters,
  recording, frame hash and the live disc request slot; `zartest` covers the
  shared ZArchive reader/wrapper,
  both archive forms and damage refusal; `texpacktest` covers the shared texture
  format decoder, FNV-1a identity, PNG/DDS replacement loader and mip chain;
  managed tests cover manifest/capability parsing, launch planning and
  arguments, renderer/audio/network/cache/recording/shader-runtime/texture-pack
  gating.
- [x] Native `core/xbased` host tests (HLE, core, CPU, disc, USB, net, state)
  run locally against the trimmed tree.
- [x] Run the native `core/xbased` host tests in CI. `native-core2-windows`
  and `native-core2-linux` configure `core/xbased/tests/hle`, build all 27 HLE
  host tests and run them with `ctest`; `test_cheats` now links `pthread` like
  the cheat engine, and patch 0033 links libm for the math-using tests on
  POSIX.
- [x] Shell integration tests: selecting Core2, launching, pause/step/speed,
  input, screenshot, save state, stop and error paths. `XGrid.Core.Tests`
  (`Core2ShellIntegrationTests`) runs the shell's `XemuCoreSession` and
  `XemuCoreProcess` against `tests/XGrid.FakeCore`, a protocol-faithful Core2
  fake core: it checks the Core2 launch arguments and input-sink environment,
  pause/step/speed, pad writes, screenshot request, save-state save/load/delete,
  memory-card attach/detach/path, statistics, refused and missing save-state
  errors, graceful stop and restart; `CoreSelectionShellTests` covers selecting
  Core2 and capability gating.
- [ ] Reference-title smoke set on Windows x64: boot to first frame, gameplay
  sample, input/rumble, audio and exit; record pass/fail and logs.
  `scripts/core2-reference-smoke.ps1` runs five local titles (4x4 Evo 2, Dead
  or Alive 3, Halo, Panzer Dragoon Orta and JSRF) through the shell's headless
  Core2 path with scripted XGDI pad presses, a final core-side screenshot, WAV
  audio capture and clean-exit checks (non-black picture, frames, first-frame
  time, RIFF/WAVE), writing per-title stdout/stderr logs and
  `reference-smoke.json` (`5/5 titles passed` on the reference host). A
  physical-controller rumble feedback pass with a title driving continuous and
  impulse rumble remains a manual check alongside the other rumble item.
- [x] Fixed-scene benchmark baseline: `scripts/core-benchmark.ps1` detects the
  secondary xbased manifest and skips firmware/HDD inputs, Core2's `STATS`
  fills the guest frame-time percentiles from its rolling presented cadence,
  and `benchmarks/core-benchmark/win-x64-core2.json` records the win-x64
  `4x4 Evo 2 (USA)@900` run beside the primary baseline.
- [x] Focused performance runs (startup, first frame, steady frame time, 1%
  low, input latency, memory) with no material regression against the primary
  core where comparable. XGDI version 5 adds a shell host monotonic publish
  timestamp inside each pad seqlock; both cores record the publish-to-
  controller-poll delay in a rolling 300-sample window exposed as `STATS`
  version 11 (`input_latency_*`), the Activity Input line and the headless
  `inputLatency*` summary fields. `scripts/core-performance.ps1` runs the
  fixed `4x4 Evo 2 (USA).chd@900` scene with pad-3 scripted presses, samples core
  working set and private bytes, writes `performance.json`, gates p50/p99,
  1% low, first frame, input p99 and peak private memory against per-runner
  baselines in `benchmarks/core-performance/`, and records both
  `win-x64.json` and `win-x64-core2.json` on the reference host. Aggregated
  `STATS` input latency samples are filled by both cores; guest-reaction
  latency and physical controller rumble remain manual title checks.
- [ ] Validate Core2 HDR10 and scRGB presentation on an HDR-enabled display;
  the SDR fallback and byte-identical SDR capture path are covered on the
  current non-HDR test display.
- [x] Crash/restart and process-job cleanup tests for Core2, including graceful
  stop timeout and orphaned-window prevention. `Core2ShellIntegrationTests`
  covers a faulted fake core with its log tail and a clean restart, a core that
  ignores `STOP` being killed after the graceful-stop deadline, and (on Windows)
  closing the shell's `CoreProcessJob` handle killing the assigned child.

## Milestones

1. **M1 - Launchable secondary core**: identity/path detection, manifest,
   Core2-shaped launch plan/arguments, `Console2` window lookup, XGDI input
   validation and latency reporting; explicit Core2 path works from the shell.
   *(in progress)*
2. **M2 — Playable baseline**: control channel baseline/statistics/events,
   screenshots, data folder, settings-to-core-option mapping and core-drawn
   display options.
3. **M3 — Save-state and memory services**: snapshots, guest memory, memory
   units, disc operations and cheat/mod hooks.
4. **M4 — Full shell UX**: core selector, per-title override, capability
   gating, CLI/headless behavior and diagnostics.
5. **M5 — Media/records/network**: probe/browse integration, recording,
   input recording/TAS, network profiles and performance gates.
6. **M6 — Release packaging**: archive/package-verify, licensing, CI and
   reference-title acceptance.
