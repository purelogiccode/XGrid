# XGrid implementation plan

XGrid is the **Avalonia shell + native xemu and xbased cores**. This file is the
single product and core roadmap; it merges the product plan with the core
modernization program and the Core2 secondary-core program. User documentation
lives in `docs/`.

Status legend: `[x]` done, `[~]` in progress, `[ ]` not started.
Effort: **S** (days), **M** (weeks), **L** (months).

> **Current focus: CI parity and Vulkan confidence.** 0.6.0 shipped the
> separate-process core on every host, HDR10/scRGB/VRR presentation, the
> capture path and the renderer work. The render gallery now covers 1,350
> CHDs: **1,329 render, 21 not render**, 0 pending, including 293 newer CHDs
> scanned with follow-up captures through 180s. The original 1,057-title set
> is unchanged: **1,041 render, 16 not render**, 6,273 proof images including
> the second pass. The 13 dashboard results are resolved: 10 titles
> now render, one is black after the boot logo and two are malformed disc
> images. The first sharded release gate ran across three
> hosts: the 954-title baseline is **952 unchanged, 2 fixes and no code
> regressions**; the extra 103 discs are 10 previously pending and 93 newer
> titles. The gate also drove two DSP fixes and a headless DXGI fallback.
> The curated playability matrix and the release-to-release gallery diff are
> deferred by product decision; the render gallery remains the compatibility
> gate. On 2026-12-31 all 21 failed gallery titles were retested on both cores:
> the primary OpenGL core renders only Pro Fishing Challenge at 45s/60s (and its
> frames are visually corrupt stripes), while Core2 Vulkan renders 9 of the 21
> with real title or game frames. The 12 Core2 failures are six malformed or
> damaged disc/XBE images, five guest exceptions or relaunch failures, and
> Metal Gear Solid 2 beta staying black. A 2027-01-01 follow-up fixed three of
> the five (NBA Inside Drive 2004 beta's xbdm import stubs, NFL Fever 2004's
> SyncSets volume-info quirk and Magic's 480p compatibility defaults), bringing
> Core2 to **12 of 21** rendering titles; the remaining nine are seven
> malformed/damaged disc or XBE images (including Monster Garage), Star Wars's
> missing dashboard/font HDD prerequisite, and the Metal Gear Solid 2 two-disc
> beta's Disc 1 image lacking the companion `DISC2_*` data set its startup
> loader opens. Scripted Core2
> runs now use the Core2 launch path in `XGrid.Cli test` (fixed in
> `c8dffa50`). CI now covers Linux x64,
> Windows x64 with a GPU runner and Linux
> ARM64. The macOS Vulkan 3D path renders the still sample and Smashing Drive,
> so B11 is closed; B12's macOS anchor remains, while the Linux anchor is
> recorded. The Windows 4x4
> frame parity gate is enabled again with a cropped still title anchor.
> Installer signing/notarization is
> deferred. Rewind remains deferred by product decision. Cloud save sync
> (8.8) and core-side remote play research (8.10) are deferred by product
> decision. Texture packs and core-native Chihiro GD-ROM are delivered (see
> §5.3 and §5.6); the remaining core-accuracy work is §5.4.

## 0. How the product is put together

- **Selectable native cores, one host at a time.** The shell launches one
  separate core process per session - the primary xemu-lineage core or the
  secondary xbased Core2 - and talks to it over the token-authenticated loopback
  control channel. The in-process DLL, its flat exports and the Windows shims
  are removed; neither core has a native host ABI (section 3.1, section 9).
  Every capability the shell offers for Core2 is gated by its manifest.
- **One machine per core process.** Each session starts a fresh core process;
  stopping the session stops the process. This is what removes the single-use
  QEMU global-state limitation instead of trying to reset QEMU in place.
- **The core owns every emulated pixel.** It opens its own top-level game
  window, runs the presentation filter and presents with its own swapchain. The
  shell never receives, copies, filters, overlays, scales or draws a frame.
  Child-window embedding is not part of the product because child windows
  cannot host the Vulkan swapchain.
- **The core is a service, not an application.** One binary, one command
  contract, no user interface. New host operations enter through the command
  dispatcher, not through a new export, environment variable or ad hoc channel.
- **The control channel is the only host contract.** The line protocol and the
  optional HTTP listener share one decoder and one dispatcher. There is no
  per-feature flat export in the product path.
- **Renderer-neutral pictures.** GL and Vulkan publish frames through one
  surface contract; presentation, filters, screenshots and recording do not
  assume GL.
- **Settings resolve in one order:** launch argument > command/ABI >
  environment > TOML > default. The effective values are available as JSON and
  `config` events.
- **Portable by construction.** `hw/` and `system/` never include a platform
  SDK. Windows, macOS, X11 and Wayland code lives behind the `host/window`,
  `host/audio`, `host/input` and `host/gl` interfaces.
- **Upstream edits are patches.** Every edit to an existing upstream file is
  recorded in `core/xemu-patches/` for the xemu-lineage core and
  `core/xbased-patches/` for Core2; `References2/` is the read-only baseline.
  New XGrid-native files are ordinary tracked files.

### 0.1 Current state

| Area | State |
| --- | --- |
| Shell | Avalonia desktop shell with Library, Game, Screenshots, Memory cards, Settings, Activity and About. The Library adds collections, notes and flags, custom titles and covers, a game info panel, render-test badges, keyboard navigation and batch actions. The shell manages launches and never reads a frame. |
| Core hosting | Separate process is the only product host. The shell no longer loads a native DLL, the DLL build/packaging and the flat exports are gone, and the core has no native host ABI. |
| Secondary core (Core2) | xbased 1.4.10 under `core/xbased/` hosted by `core/xgrid2/` as `XGridCore2.exe`; the shell selects it through Settings or a per-title override and gates every feature by its manifest. The detailed Core2 program is in section 9. |
| Presentation | The core opens its own window and presents through GL/DXGI or a Vulkan swapchain. Vulkan is GL-free at startup and uploads VGA/2D frames; macOS MoltenVK renders the still 3D sample and Smashing Drive. OpenGL is still the configured default. |
| Capture | Headless runs select the counters-only sink, so benchmarks publish only the header. The multi-slot Vulkan readback ring, the GL capture framebuffer/PBO ring, the capture timings, the benchmark script and the win-x64 reference baseline are in; screenshots and recordings use the rings. |
| Media | ISO/XISO, CHD, CCI and ZArchive drivers in the core; `MEDIA PROBE`/`MEDIA BROWSE` return JSON. A machine-less media service supplies library and pre-launch identity, a running session probes swapped discs, the CLI's `disc title`/`disc browse` and memory-card browsing use the service; the managed readers remain the fallback, the test oracle and the memory-card write/export implementation. |
| Input and audio | Four-pad shell input sink with rumble return; SDL3 on every host (including DirectInput/HID PlayStation pads) with native XInput fallback on Windows; WASAPI, DirectSound, WAV and null audio backends. WASAPI shared mode uses a 50 ms safety buffer; low latency is §3.6. |
| Recording | Core-side H.264/AV1 MP4 with PCM audio and MJPEG AVI fallback, plus headless `XGrid.Cli record` gameplay proof recordings (3-minute proof videos at 30 fps by default, one title at a time; `proofs.md` table with per-recording core/encoder/YouTube columns, `youtube.json` link mapping and `youtube-metadata.json`/`youtube-descriptions/` with core, measured FPS, XGrid version, renderer and resolution for optional publishing; primary-core scripted runs skip the startup animation and Core2 AVI timing follows the measured duration). A runtime probe prefers NVENC, AMF, QSV and VideoToolbox hardware encoders and falls back to x264; encoding runs on one bounded worker queue over a reused capture ring (§3.7). |
| Reliability | Windows minidumps and POSIX backtraces; crash marker and safe mode; atomic settings/card writes. Parser fuzzing, the WASAPI soak, ASan/UBSan, scoped TSan, C/C++ CodeQL, coverage, LTO and the format/tidy gates are in place. CodeQL has **0 open alerts**; the 130 non-actionable/upstream findings are dismissed with recorded reasons. |
| Compatibility | 1350-title primary-core render gallery: **1329 render / 21 not render** (18 black, 2 dashboard, 1 no capture), 0 pending; 293 newer CHDs added 288 renders and five black results, with follow-up captures through 180s resolving 12 titles, and F1 2002 captured with Audio DSP JIT. The 954-title baseline is 952 unchanged, 2 fixes and no code regressions. The ten-title boot matrix is 10/10 on all five targets (x64 at 0.3.0; ARM64/macOS at 0.6.0). A 2026-12-31 revisit of the 21 failed titles on Core2 rendered 9 with real title/game frames (the old core renders only Pro Fishing Challenge as corrupt stripes); a 2027-01-01 follow-up fixed three more (xbdm stubs, NFL Fever's volume-info quirk and Magic's 480p defaults), making **12 of 21**, and classified the remaining nine in §4.2 and the compatibility matrix. Render smoke test only; the 13 dashboard results are resolved and the curated playability matrix is **deferred** by product decision (§4.2). |
| Release | Five RIDs packaged and verified, unsigned archives, SBOM and `osv-scanner`; 0.5.0 shipped. CI parity is complete (Windows/Linux GPU runners and hosted Linux ARM64); Windows signing/notarization is **deferred**. |

The core is **xemu 0.8.139** (`aa54c34c`, October 2026). The xemu 0.8.140 and
0.8.141 reviews are complete; the tracked tree has selectively assimilated the
useful upstream changes through 0.8.141 (`9896f073e739`) in patch `0175`,
SDL3 is on 3.4.22, `glslang` is on 16.7.0, dsp56300 is on 1.0.0 and libchdr
carries miniz 3.1.2/zstd 1.6.0. The render gallery is the regression suite for
those reviews.

## 1. Shipped

### 1.1 Application

- [x] Avalonia desktop shell: Game, Library, Settings, Memory cards, Activity
      and About; dark theme with accent palettes, menu, toolbar, log dock,
      status bar and toasts; controller focus navigation, a couch big-picture
      Library with a short action menu and a handheld preset.
- [x] Library scan of ISO/XISO, CHD, CCI, ZAR and XBE with title parsing,
      multiple roots, recently played, optional online cover catalog, local
      covers and multi-disc `.m3u` playlists.
- [x] Library curation: collections, hidden/completed/broken flags, per-game
      notes and custom titles, custom covers, game info, render-test badges,
      batch actions and keyboard navigation, persisted in `library-state.json`.
- [x] Keyboard and host-pad bindings (SDL3 on Windows, Linux and macOS with
      native XInput fallback on Windows) with capture, dead zones and trigger
      thresholds; controller assignment for players 1-4.
- [x] Per-title overrides (memory, renderer, texture filtering, presentation
      filter) keyed by title ID or path.
- [x] Pause, resume, single-frame stepping and 4x fast-forward.
- [x] Fullscreen Esc sequence from either window; the game window forwards Esc
      and F8 saves a core-side screenshot.
- [x] Command-line launch switches, settings overrides, `--autostart`,
      `-fullscreen`, `--benchmark` and headless runs with console/JSON reports.
- [x] Disc swap and eject through the control channel; core-side screenshots;
      dedicated Screenshots page.
- [x] First-run wizard, shortcut sheet and tooltips on every interactive
      control.
- [x] Serilog rolling logs, warning/error bug reports with environment and
      exception details, startup usage statistics and a GitHub update check.
- [x] Donationware banner with email-based donation verification.
- [x] Memory cards page: FATX card creation, attach/eject, browsing,
      import/export, folders, rename and delete.
- [x] Multi-page documentation mirrored in `wiki/`; XML documentation required
      for every public type and member.

### 1.2 Core integration

- [x] Core built from the tracked `core/` tree.
- [x] Core-owned frame sink and shell pad input sink; generated `xemu.toml` per
      launch.
- [x] Firmware, storage, RAM, AV pack, renderer, scale, filtering, aspect,
      audio and DSP settings.
- [x] Four save-state slots through the command dispatcher and the
      separate-process control channel.
- [x] A command-only host surface: lifecycle, event transport and guest-memory
      access run through the command dispatcher and the separate-process control
      channel; no native exports remain.
- [x] Renderer capability manifest (`xgrid-core.json`).
- [x] Core-side `MEDIA PROBE` and `MEDIA BROWSE` over every disc driver,
      including FATX memory-unit listings. The shell and CLI read media through
      the core; the managed readers remain the test oracle and the fallback.
- [x] EEPROM profiles: `sys.eeprom` carries region, language and video
      standard; the core patches the EEPROM in place and preserves serial, MAC
      and keys.
- [x] Colour and geometry controls: brightness, contrast, saturation, gamma,
      integer scaling and overscan after the DAC palette.
- [x] Vulkan and GL caches on disk, per title, with atomic writes and a global
      budget.
- [x] Guest memory access: RAM-only physical read/write and a polling FNV hash
      through the command dispatcher or the control channel, a 1 MiB transfer
      limit and range validation.
- [x] Per-title patch engine: user JSON patch files keyed by XBE title ID and
      certificate version, applied once through the guest memory API over the
      separate-process control channel.
- [x] Core-side recording and recording audio muxing.
- [x] Headless gameplay proof recordings: `XGrid.Cli record` uses the core's
      own recorder in hidden scripted sessions, one title at a time, drives pad
      input, captures core screenshots, verifies the 3-minute video at 30 fps by
      default, records the core flavor/name/path, version, measured guest FPS
      and frame count per recording, and writes `proofs.md`, `report.json`,
      `report.html`, `youtube.json`, `youtube-metadata.json` and
      `youtube-descriptions/` for optional publishing. Primary-core scripted
      runs skip the startup animation; Core2's AVI header rate follows the
      measured capture duration so slow captures stay real-time.
- [x] Input recording and replay: four-pad `XGDI` stream with virtual-time
      offsets and guest frames in `.xgin` files.
- [x] XMU manager: attach/detach/list through a queued command, persisted
      through `[input.peripherals.*]`; the shell creates and browses 8 MB FATX
      cards.

### 1.3 Media and packaging

- [x] ISO/XISO, compressed CHD, CCI and entry-form ZAR discs; XDVDFS synthesis
      for file-tree ZArchive discs.
- [x] `win-x64` frontend archive carries the core under `core/xgrid/`.
- [x] Package gate: licenses, archive contents, checksums and manifest verified
      for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64` and `osx-arm64`;
      the Windows and macOS CLI smoke and the Linux AppImage smoke pass.
- [x] Unsigned archives with documented SmartScreen/Gatekeeper behavior.
- [x] Dependency license texts in `licenses/`; ABI, version and upstream-commit
      baseline check; GPL-2.0-or-later license set and third-party notices.

### 1.4 Landed fixes

These were the red gates and regressions from the previous plan. They are
recorded here so the remaining work is not confused with them.

- [x] Recording restored through the frame sink (2.1).
- [x] Dependency-manifest gate green (2.2).
- [x] Four unprovenanced upstream files recorded in patches `0097`-`0100`
      (2.3).
- [x] Native build cleanup: duplicate declaration, dead helpers, missing
      returns and lifecycle buffer (2.4).
- [x] MAIN command dispatch has a 5-second timeout and a clean shutdown (2.5).
- [x] Display publication and input/rumble handshakes use release/acquire
      ordering and seqlocks (2.6).
- [x] Command handlers are reentrant; results are caller-owned (2.7).
- [x] ZAR sections are bounded at 64 MiB and range-checked (2.8).
- [x] GL context helper is embed-safe and does not exit the host (2.9).
- [x] Dead picture paths removed; core-drawn overlays restored (2.10).
- [x] Tree-level provenance gate added (2.11).
- [x] Docs that described removed code corrected. `docs/index.md`, the
      configuration/reference guides, the wiki FAQ/display/diagnostics pages and
      the troubleshooting/help text now describe the single separate-process
      host. The dead in-process Settings/patch localization strings were removed
      from all nine catalogs, and the input/compatibility docs now describe the
      shell's cross-platform XInput/SDL3 input sink (with Chihiro as the only
      core-SDL launch).
- [x] Vulkan letterbox bars no longer show a clamped edge or the blit
      triangle's hypotenuse; the overlay stays inside the picture.
- [x] macOS shell startup without SDL3 no longer throws: the gamepad probe runs
      after the activity log exists, so a missing SDL3 stays a warning instead of
      a `NullReferenceException` (found by the 0.6.0 matrix).
- [x] Hitman 2 - Silent Assassin (Rev 2) no longer asserts when a guest texture
      descriptor runs past top of VRAM; the texture is skipped in GL and Vulkan
      and the draw continues (0156).
- [x] Pro Fishing Challenge no longer asserts on valid DSP bit-field and branch
      instructions: the interpreter now implements `EXTRACT`, `EXTRACTU`,
      `INSERT`, `CLB` and `BSCC`, and unmapped X/Y accesses are ignored instead
      of aborting (0157).
- [x] Windows ARM64 CLANGARM64 core build: include `<cmath>` for
      `std::lround` (0165), mark the internal presentation helpers static and
      keep the FPS metric used (0166), use the C clock for the swizzle test
      (0167), and disable address-space randomization for the TSan manifest
      probe so the nightly sanitizer job can write `xgrid-core.json`.

## 2. Architecture checkpoints

### 2.1 Principles

1. The core is a **service**, not an application: one binary, one command
   contract, no UI.
2. **One protocol.** The line channel and the HTTP listener call the same
   command dispatcher. No feature gets its own export, environment variable or
   ad hoc channel.
3. **Renderer-neutral pictures.** NV2A backends publish frames through one
   surface contract; presentation and filters do not assume OpenGL.
4. **No hidden globals.** New code receives a context; existing singletons are
   retired incrementally.
5. **Portable by construction.** `hw/` and `system/` never include a platform
   SDK; platform code lives behind host interfaces.
6. Emulation stays in the core; the shell never parses media for product
   behavior and never touches a frame.
7. **One hosting model.** The product path is a separate core process per
   session. The in-process DLL is removed, not a fallback.

### 2.2 Checkpoint status

| Area | Done | In progress | Not started |
| --- | --- | --- | --- |
| A. Protocol | A1-A12 | - | - |
| B. Frame sink | B1-B3, B6, B7, B9-B11 | B4, B5, B8, B12 | - |
| C. Context/lifecycle | C1-C6 (C5 superseded by §3.1) | - | - |
| D. Events/logs | D1-D5 | - | - |
| E. Media | E1-E5 | - | - |
| F. Host isolation | F1-F5 | - | - |
| G. Safety | G1, G2, G3, G4, G6 | G5 | - |
| H. Release | H1, H3-H6 | H2 | - |

Open checkpoints:

- **B4/B5/B8/B12.** Vulkan is the product path on Windows, Linux X11 and
  Wayland. macOS presents VGA/2D through MoltenVK and now renders the still
  3D sample and Smashing Drive (USA) on macOS 26.6.2 with MoltenVK 1.4.2, so
  **B11 is closed**. The fixed GL/Vulkan scene matches on the reference Windows
  host: OpenGL is byte-identical to the anchor and Vulkan differs by a peak-3,
  10-pixel rounding region within the still-sample tolerance; the Linux anchor
  is recorded and the macOS anchor remains (B12). The 4x4 Evo 2
  title is still except for its blinking "Press START" prompt: the recorded @600
  anchor is a transition frame, and the Vulkan capture at the stable title point
  reproduces the recorded `34DB7C52...` picture exactly while the OpenGL title
  continues to move. The frame gate now records the title at guest frame 28000
  and compares the `0,0,1,0.72` crop above the prompt. The reference host's
  OpenGL crop matches the anchored `04382C26...` pixel hash; its Vulkan crop
  differs by a peak of 2 levels and passes the cross-renderer tolerance.
  Without a crop the
  gate still rejects a scene whose guest counters differ and whose pictures
  differ. The xgu 2D/3D sample stays within its tight still-sample tolerance.
  With a visible Vulkan
  swapchain, the same host can return
  `VK_ERROR_DEVICE_LOST` when the xgu sample reconfigures its display; the HDR
  presentation check captures before that point. The CI still-sample job hit
  the same device loss on the current core; the presenter now waits for the
  device before destroying an out-of-date swapchain and the still gate is
  stable again. The Windows 4x4 title is now a still, cropped anchor;
  B4/B5 stay open for the macOS anchor and Vulkan default remains blocked
  by B12.
- **E3.** Done. `GameEntry`, `GameLibraryService`, `MemoryCardsViewModel`,
  `HeadlessRunner`, `SettingsViewModel` and the CLI read media through the core.
  A machine-less media service (`-media-service`, the same binary and control
  contract with only the two media commands) supplies library, pre-launch,
  `HeadlessRunner` and settings-override identity, and a disc inserted during a
  session uses the running core's probe. The CLI's `disc title`/`disc browse`
  and the Memory cards browser use the service; card creation, writes and
  export keep the managed FATX writer/reader, as do the low-level `fatx`/`xdvdfs`
  inspection commands. The managed readers remain the fallback and the test
  oracle.
- **E5.** Done. One media worker thread opens private ISO/XISO/XBE/CHD/CCI/
  ZArchive readers, so a cold probe or browse never opens the guest block graph
  or blocks the core main loop. Requests emit `MEDIA_PROGRESS` at 0, 50 and 100
  and fail with `MEDIA_TIMEOUT` after 30 seconds. The ZArchive decoder moved
  into `block/xgrid-zar-image.c` and is shared with its block driver.
- **G3.** Done. Host-side symbolization is in (`scripts/symbolize-crash.py`)
  and a live gdb/lldb attach workflow is in (`scripts/attach-core.sh`); the
  POSIX handler still writes the raw async-signal-safe backtrace.
- **G4.** Done. The stateful soak is bounded for OpenGL, Vulkan and NULL. A
  snapshot load marks the GL vertex-buffer range dirty and invalidates the
  cached surfaces from the previous frame timeline instead of copying the whole
  64 MiB VRAM image and retaining a driver buffer store per load.
- **G5.** The renderer hook and PCM timing come from
  `scripts/recording-audio-check.ps1`; container tests cover the muxers, and the
  end-to-end check now fails on an A/V start offset over 50 ms or end drift over
  200 ms.
- **H2.** Windows signing is wired but needs a production certificate and a
  signed release check; the macOS DMG is ad-hoc signed.
- **H4.** Done. The Windows x64 GPU runner (`PETERSONPC`, labels
  `self-hosted, Windows, X64, repofleet-ci, gpu`) is online and runs the null,
  frame-parity and benchmark jobs; the LAN Linux x64 GPU runner is online with
  the same `gpu` label. Managed and native Linux ARM64 jobs run on the hosted
  `ubuntu-24.04-arm` runner on manual and nightly dispatch. The Windows GPU
  jobs are enabled by the `XGRID_FRAME_PARITY_*`, `XGRID_RENDER_PARITY_DISC`
  and `XGRID_BENCHMARK_*` repository variables; the benchmark is additionally
  opt-in with `XGRID_BENCHMARK_ENABLED=true` so a busy shared desktop is not
  treated as a regression host.

## 3. Core modernization program

The program has seven tracks plus one architectural decision. Each track is
one or more logical changes with tests, docs and provenance. The tracks are
ordered by dependency and risk in §7, not by this numbering.

### 3.1 Retire in-process hosting (architecture decision)

**Decision:** the separate process is the only product host. The in-process
DLL and its flat exports and Windows shims are removed. The shell never loads a
core library.

**Why.**

- QEMU is single-use in practice. Resetting every global in place is a large,
  fragile project; a fresh process is the reliable isolation boundary.
- A core crash cannot take down the Avalonia shell.
- Starting, stopping and starting another game needs no shell restart and no
  "one machine per process" error path.
- One hosting model removes the dual implementation of playback, snapshots,
  recording, memory cards, guest memory and presentation.
- The DLL currently needs a fixed image base, a larger image stack, a CRT loader
  workaround and a Windows `sigsetjmp`/`siglongjmp` mapping. Those are
  maintenance and security costs with no product benefit once the process path
  has feature parity.
- Linux and macOS already use the separate process; Windows should match.

**Status:** `[x]` the separate process is the only product host, the managed
in-process code is gone, and `xgrid_core.dll` is no longer built or packaged.
The validation checks use the control channel. The flat exports, the ABI
baseline export list and the Windows `sigsetjmp`/thread-stack shims are removed;
the core has no native host ABI.

**Work.**

1. [x] **Default switch.** Launch `XGridCore.exe` / `xemu` for every product
   session. Remove the shell's in-process host, the hosting setting, the UI
   choice and the DLL build/package. Record the chosen host in the launch plan
   and logs.
2. [x] **Feature parity.** Exercise every command over the control channel:
   snapshots, disc load/eject, XMU, recording, input recording/replay, guest
   memory, presentation, fullscreen, screenshots, statistics, events and CONFIG.
   `scripts/remote-control-check.ps1 -Relaunch` is green with a session-local
   input section, live XMU attach/detach/path, input replay, a core-side
   screenshot and the repeated start/stop/start pass; the stale video `REPLAY`
   checks are gone. The crash path stays in `crash-report-check.ps1`.
3. [x] **Supervisor.** One `XemuCoreProcess` owns the child: job-object kill on
   shell exit (`CoreProcessJob`), startup control-channel handshake with connect
   and receive timeouts, port/token cleanup, log capture, graceful `STOP`, crash
   detection and the safe-mode offer (`CrashGuard` and `SafeModePolicy`). The
   Windows job object prevents an orphaned core after a shell crash; the POSIX
   path relies on the normal stop path.
4. **Guest memory.** Keep the chunked `MEMORY` command as the contract. If the
   per-title patch engine or tools need lower latency, add a validated
   shared-memory window with the same range checks, not a DLL.
5. [x] **Removal.** The managed in-process host, the DLL build/packaging, the
   direct-load checks, the flat `xgrid_core_*` exports, the ABI baseline export
   list and the dormant thread-stack and `sigsetjmp` shims are gone. The core is
   a standalone service with no native host ABI.

**Acceptance.** No product path loads a core DLL. The live check's `-Relaunch`
verifies a second session; a ten-cycle launch/stop/relaunch run remains a
release-host check. Every command in
step 2 passes over the channel. A forced core crash leaves the shell alive and
offers safe mode. `docs/reference/architecture.md`, `docs/development/core.md`
and `docs/development/threading.md` describe one host. Effort **L**; risk
**medium-high** because the retirement touches packaging, tests and the ABI.

### 3.2 Capture and benchmark path

**Goal:** no pixel readback, conversion or shared-memory copy when the host only
counts frames; no per-capture allocation or full fence wait when a capture is
needed.

**Status:** `[x]` counters-only sink, `present.sink-mode`, the multi-slot
Vulkan readback ring, the GL capture framebuffer and PBO ring, the capture
timings, the benchmark script and the win-x64 reference baseline are in.

**Current state.**

- `HeadlessRunner` sets a display sink name and selects the counters-only sink,
  so `ui/xemu.c` publishes only the 32-byte header. The runner reads that header
  with `TryReadCounter()`; full pixels are published only on the pixel path.
- `xgrid_display_publish_rgba()` converts RGBA to BGRA pixel by pixel.
- Vulkan `read_display_pixels()` uses a three-slot ring of host-visible
  buffers, command buffers and fences; GL `RenderFramebufferToRgb()` reuses one
  capture framebuffer and a two-buffer PBO ring.
- Recording uses an asynchronous capture lease from the ring: the render
  thread submits the GPU readback and returns; the encode worker waits for the
  slot, converts it to RGB and returns it to the ring. Screenshots and the
  headless pixel path still use the synchronous read API.

**Work.**

1. [x] Add the counters-only switch and
   `xgrid_display_publish_counters(width, height, stride)` to
   `display/xgrid-display.h`; it maps only the 32-byte header, writes the
   geometry and increments the frame counter.
2. [x] Add the `present.sink-mode` setting (0 pixels, 1 counters) and let
   `HeadlessRunner` select counters through the launch argument. Keep the sink
   enabled so the core still renders off-screen and hides the window.
3. [x] Add a persistent capture ring: three Vulkan staging buffers with fences,
   and a GL capture framebuffer with a PBO ring. Reuse it for screenshots,
   recording and the headless pixel path. A capture uses a slot whose fence is
   already signaled; the synchronous read API still waits for screenshots and
   headless pixels, while recording leases a slot asynchronously to its worker.
4. [x] Add `capture_us`, `readback_us` and `encode_us` to the extended `STATS` tail
   and bump the layout version.
5. [x] Add a fixed-scene benchmark script that runs counters-only, records
   median frame time and 1% low, and compares against the previous release.
   The win-x64 reference baseline is recorded in
   `benchmarks/core-benchmark/win-x64.json`; the script can gate guest frame
   times as well as presented frames.

**Acceptance.** A counters-only headless run performs no `glReadPixels`, no
Vulkan readback and no pixel copy; the published frame count matches the guest
frame count. Screenshots and recordings are unchanged. The capture path uses a
reused ring and reports its cost. Effort **M**; risk **low**.

### 3.3 Vulkan-first renderer

**Goal:** Vulkan is the default renderer wherever the core and driver support
it; OpenGL is the compatibility fallback.

**Current state.** `config_spec.yml` defaults to `OPENGL` and
`GraphicsSettings.Renderer` defaults to `OpenGL`. `AUTO` resolves to Vulkan when
the core manifest lists it and the last Vulkan launch for the host did not fail;
the failure marker and reason are persisted in `renderer-state.json`, and AUTO
recomputes the choice from them. The shell logs the reason when AUTO stays on
OpenGL. A failed device still restarts with OpenGL. B11 (MoltenVK sampler cap)
is **closed**: the macOS 26.6.2/MoltenVK 1.4.2 build rendered the xgu still 3D
sample and Smashing Drive (USA). B12's macOS anchor remains open,
and the Windows 4x4 title gate now compares a cropped still region around the
blinking prompt rather than waiting for a fully static 4x4 state.

**Status:** `[~]` auto selection and persistence are in; B11 is closed, the
B12 macOS anchor and the default switch remain.

**Work.**

1. Close B12 (B11 is closed).
2. [x] Add `renderer = auto`: select Vulkan when the manifest lists it and the
   last Vulkan launch for that host succeeded; otherwise OpenGL. Persist the
   Vulkan failure marker and the reason; AUTO recomputes the choice.
3. Record a ten-title matrix on Windows x64, Linux x64 and macOS arm64:
   boot/2D, 3D, screenshots, save state, recording, disc swap and exit.
4. Change the defaults in the core config, the shell settings and the settings
   UI. Keep OpenGL as an explicit choice and as the fallback.
5. [x] Emit one `renderer` event and one toast when the fallback happens; the
   shell records the core's fallback message for the next AUTO decision.

**Acceptance.** A fresh install uses Vulkan on a capable host; an unsupported
device falls back once with a clear event; the matrix passes; GL/Vulkan parity
anchors pass; the docs say which renderer is default and why. Effort **M**;
risk **medium** because driver coverage is the real constraint.

### 3.4 Async shader and pipeline compilation

**Goal:** a first-use pipeline or program does not stall the render thread.

**Current state.** Vulkan creates pipelines synchronously from the draw path;
GL compiles programs on demand. Both have disk caches, so repeats are cheap,
but a new effect or a new title still pays the first compile. `STATS` now
reports the last GL shader/program compile and Vulkan pipeline creation time,
and logs a warning above 16 ms.

Reference measurements on the win-x64 host with a cold shader cache:
**0.35 ms** for the last GL program compile and **0.016 ms** for the last
Vulkan pipeline creation. No compile reached the 16 ms warning. The async queue
is therefore deferred: the disk caches and the synchronous path stay until a
title or driver reports a material compile.

**Status:** `[~]` measured; the queue and GL fallback are deferred by the
measurement.

**Work.**

1. [x] Measure first. Add `shader_compile_us` and `pipeline_compile_us` to
   `STATS` and log a warning when a single compile exceeds a frame budget.
2. Vulkan: add a compile queue and worker pool. Look up the disk pipeline cache
   first; on a miss, enqueue a compile and draw with a fallback pipeline (or
   skip that draw) until the completion callback installs the real pipeline.
   Synchronize `VkPipelineCache` and cancel queued work on renderer switch and
   shutdown. **Deferred by measurement:** the reference pipeline compile is
   0.016 ms; revisit when a title or driver exceeds the 16 ms budget.
3. GL: load program binaries from the disk cache, add a fallback program, and
   only add a shared-context worker if the measurements show GL compile time is
   material.
4. Drain or cancel the queue in the save-state and renderer-switch paths.
5. Add tests for cache hit/miss, fallback draw, renderer switch and shutdown.

**Acceptance.** First-use compilation does not block the render thread beyond
the agreed budget; the fallback picture is valid; the cache survives restart;
renderer switch and shutdown do not deadlock. Effort **L**; risk
**medium-high**.

### 3.5 HDR and VRR presentation

**Goal:** modern display output, still owned entirely by the core.

**Current state.** The Vulkan swapchain offers FIFO, mailbox, immediate and a
driver-paced VRR choice through `present.mode`; Auto follows the existing vsync
toggle. HDR output is selectable as 10-bit HDR10 (BT.2020 PQ) or 16-bit scRGB
(linear, 80-nit reference) with paper/peak nits. The presenter requires the
display's advanced-colour state on Windows and falls back to the other HDR
format or to SDR. The monitor refresh rate comes from SDL's current display mode
and is reported in `STATS` together with the active presentation and HDR modes.
VRR uses `VK_KHR_present_wait`/`present_id` when available to keep two frames in
flight, with a bounded timeout and driver-paced fallback. HDR10 and scRGB
swapchains reached the display and passed recording checks on ten titles each;
Vulkan validation is clean. The automated HDR presentation check now requires
the requested HDR10/scRGB swapchain and byte-identical SDR captures on the HDR
host; final visual colour accuracy remains a display review.

**Status:** `[~]` explicit presentation modes, HDR10/scRGB output with a safe SDR
fallback, the refresh-rate readout, present-wait VRR pacing, clip/soft
tone-mapping, the ten-title format matrix and automated mode/SDR-capture parity
are in; visual colour calibration remains.

**Work.**

1. [x] Add display settings: HDR mode (off, HDR10, scRGB), paper-white nits, peak
   nits, tone-map and present mode (vsync, mailbox, immediate, VRR). HDR10,
   scRGB, paper/peak, clip/soft tone-mapping and the present mode are in.
   Paper white defaults to automatic and follows the Windows SDR white level.
2. [x] Vulkan: query `VK_EXT_swapchain_colorspace`, select HDR10 ST2084 or extended
   sRGB linear, create a 10-bit or 16-bit swapchain and tone-map in the final
   blit. Fall back to SDR when the surface/format is unavailable.
3. [x] VRR: use `VK_KHR_present_wait`/`present_id` where available, expose the
   display refresh rate, and define how VRR interacts with the presentation
   frame limit. The explicit VRR mode, driver-paced immediate presentation,
   SDL refresh-rate readout and present-wait two-frame gate are in. `STATS`
   reports the presentation mode actually selected after fallback;
   `scripts/present-mode-check.ps1` checks the requested/resolved table.
4. [x] Captures: tone-map to SDR for screenshots and recording by default; HDR
   capture is a later option. Captures read the SDR display image before the
   swapchain encode.
5. [x] Shell: capability probe, settings UI, safe-mode fallback and docs. The
   Settings page reports the primary display's HDR support, Windows HDR state
   and, when Windows exposes it, the desktop SDR white level so paper white can
   match the desktop; the core still probes the surface at launch.
6. [x] Automated HDR presentation check: require the requested HDR10/scRGB
   swapchain and byte-identical SDR captures on the HDR host. Visual colour
   accuracy with a colorimeter remains the manual step.

**Acceptance.** HDR10 output is correct on a capable display; SDR captures are
unchanged; VRR presents without tearing or judder; an unsupported device falls
back cleanly; validation and the matrix pass. Effort **L**; risk
**medium-high**.

### 3.6 Low-latency WASAPI

**Goal:** an optional low-latency shared-mode path without losing the stable
50 ms default.

**Current state.** `audio/wasapiaudio.c` defaults to a 50 ms shared buffer and
polls `GetCurrentPadding`; exclusive mode exists. The WASAPI `latency` audiodev
option now asks `IAudioClient3` for a 10 or 20 ms period with the event callback
and falls back to the 50 ms `IAudioClient` path. The negotiated period is in
`STATS` and the Activity page; the soak takes `-LatencyMs` and
`-RequireLowLatency`.

**Status:** `[x]` the setting, low-latency path, event-gated refill, fallback,
statistics and soak are in; the ten-minute 10 ms soak remains a release-host
check because it needs an active render endpoint.

**Work.**

1. [x] Add the shared-mode latency choice (10, 20, 50 ms) to Settings and the
   WASAPI `latency` audiodev option; `audio.exclusive` is unchanged.
2. [x] Use `IAudioClient3::InitializeSharedAudioStream` with
   `AUDCLNT_STREAMFLAGS_EVENTCALLBACK` and `SetEventHandle` when the endpoint
   supports it; fall back to the current `IAudioClient` path on any failure.
3. [x] Add an event-driven refill path while keeping the APU monitor ring and the
   silence fill. The endpoint event gates a refill while the buffer is more than
   half full; the APU audio timer remains the safety net.
4. [x] Report the negotiated period, padding and underruns in `STATS` and the
   Activity page.
5. [x] Extend the soak with `-LatencyMs` and a forced-stall case at the lowest
   supported period.

**Acceptance.** 10 ms shared mode is stable for ten minutes on Windows x64 and
ARM64 hardware; unsupported endpoints fall back once; exclusive, null, WAV and
DirectSound are unchanged; the soak passes. Effort **M**; risk **medium**.

### 3.7 Encode offload and hardware encode

**Goal:** recording does not steal render or TCG time.

**Current state.** Recording submits a persistent capture-ring slot lease into
a bounded queue; one worker waits for the slot, obtains top-down RGB8 pixels,
encodes with the selected backend and writes the container. The render thread
allocates no CPU frame and waits for no GPU copy per sample. The queue depth and
dropped frames are in `STATS`. The capture ring from §3.2 feeds both backends (a
three-slot Vulkan readback ring and a three-slot GL PBO/CPU ring). The MP4
writer stores H.264 (`avc1`/`avcC`) and AV1 (`av01`/`av1C`) video with PCM
audio. A runtime probe loads vendor interfaces from the host: NVENC and CUDA,
AMF, oneVPL/QSV and macOS VideoToolbox are tried in order for `auto`/`hardware`,
explicit vendor preferences try their backend, and `av1` prefers hardware AV1;
every fallback lands on the linked x264 software H.264 backend, and builds
without x264 keep the MJPEG AVI path. The shell never receives pixels and the
existing SDR capture/tone-map path feeds both hardware and software encoders.

**Work.**

1. [x] Add a bounded encode queue and one worker thread. Move H.264/JPEG
   encoding and container writes off the render thread, preserve timestamps and
   order, drain on stop and expose queue depth/dropped frames in `STATS`.
2. [x] Use the capture ring from §3.2 so a recording does not allocate or wait
   per frame. The render thread submits an asynchronous capture lease into a
   persistent ring slot; the encode worker waits for the slot and returns it
   after encoding. The synchronous read API remains for screenshots and the
   headless pixel path.
3. [x] Phase 2: hardware H.264/AV1 through NVENC, AMF, QSV or VideoToolbox
   behind a runtime probe, with x264/AVI fallback and SDR tone-mapping for
   captures. The control channel accepts an optional encoder token on
   `RECORD START` and reports the active backend through `RECORD ENCODER`.
4. [x] Tests: container tests cover the muxers; `recording-audio-check.ps1`
   covers duration, A/V start offset and end drift, and capture readback on GL
   and Vulkan. It now also verifies the selected codec and `RECORD ENCODER`,
   decodes the file, supports `-Encoder`, `-RequireHardware` and
   `-CompareSoftware`, and checks hardware/software dimensions, frame counts and
   durations. Native tests cover encoder selection/fallback, direct NVENC/AMF/
   QSV/VideoToolbox probes when present, the AV1 `av1C` builder and
   hardware-sized H.264/AV1 recording.

**Acceptance.** 1080p60 recording stays within an agreed frame-time budget; the
hardware path works on supported GPUs; the fallback is identical; the shell
still never receives a pixel. The RTX 4070 reference host validates NVENC H.264
and AV1 plus AMF H.264 recording and decoding, with x264 fallback and parity
checks on the same host. Effort **L**; risk **medium-high** because of driver
and licensing work.

### 3.8 Native hardening and performance gates

**Goal:** catch memory and race bugs, scan the native code, and prevent
performance regressions.

**Current state.** The native CI has warnings, unit/Xbox tests, fuzzing, a
Linux ASan/UBSan job, a scoped nightly TSan job, C/C++ CodeQL, a nightly
coverage report, a nightly LTO build, the win-x64 benchmark gate, a
clang-format ratchet, a nightly clang-tidy gate and provenance gates. CodeQL
has **0 open alerts**; the 130 non-actionable/upstream findings are dismissed
with recorded reasons. PGO remains an optional release experiment.

**Status:** `[x]` the native hardening gate set is in place.

**Work.**

1. [x] Add a Linux `native-sanitize` job with
   `-Dasan=true -Dubsan=true` that runs the native suite and the short fuzz
   pass. Run a longer fuzz pass nightly.
2. [x] Add a scoped TSan job for the shared-memory, input seqlock, rumble and
   event-ring stress tests.
3. [x] Add C/C++ CodeQL with a manual or build-mode-none extraction and path
   filters to first-party code; run it weekly and on native changes.
4. [x] Add `clang-format` and `clang-tidy` gates for `xgrid-core/` and the
   touched `ui/xemu*` files, with an accepted-findings baseline.
5. [x] Add native coverage (`llvm-cov`/gcov) for the native unit tests; the
   nightly report is gated at 47% lines.
6. [x] Add LTO release builds and the fixed-scene benchmark gate from §3.2.
   LTO is built and tested nightly, and the `native-benchmark` job applies the
   win-x64 baseline. PGO remains an optional experiment; no profile pipeline is
   implemented.

**Acceptance.** The sanitizer jobs are green on the native suite; CodeQL is
clean for first-party paths; format/tidy have a recorded baseline; LTO builds
pass; the benchmark baseline is recorded and a large regression fails the
gate. Effort **M**; risk **low-medium**.

### 3.9 Upstream sync

The lineage baseline is xemu 0.8.139 (`aa54c34c`); upstream has released
**v0.8.140** (`04ff7fb4a750`) and the dependency report (issue #24) listed
dsp56300 1.0.0, SDL3 3.4.22 and libchdr miniz/zstd updates. The tree has been
selectively ported through `04ff7fb4a7`, and the dependency refresh is adopted:
dsp56300 1.0.0, libchdr miniz 3.1.2/zstd 1.6.0 and SDL3 3.4.22. The 0.8.140
source review is complete; the remaining step is the diff-driven assimilation of
useful upstream changes, not another one-off port. XGrid never replaces its tree
with an upstream release: each release is diffed and only the useful changes are
assimilated as patches.

Ported: `25e1ee2fd5`, `03b988c9d7`, `bf45c033b0`, `6f797b9c88`, `49bfab07a5`,
`97ef814361`, `04ff7fb4a7` and `8593a61ae7`, recorded in
`0101-nv2a-upstream-fixes.patch`, `0104-nv2a-two-sided-lighting.patch`,
`0106-nv2a-rcp-rounding.patch` and `0110-nv2a-renderer-switch-reclaim.patch`.
`b2aeafac4b` was already present. `0105` rejects corrupt GL shader-cache entries;
`0108` refreshes the SDL3, toml++ and VMA pins; `0111` adds the Vulkan texture
swizzle fallback.

The point-size and colour ports (`0051`, `0053`, `0054`, `0055`) were checked
against `49bfab07a5` and `6f797b9c88`: the generated GLSL already uses the
`rgba` aliases, the point-sprite helper has no linear-texture assert, and the
Xbox point-size, point-sprite and swizzle tests pass. `XEMU_REVIEWED_COMMIT` is
now `04ff7fb4a750496e311498550bfb8ce5f54b7534` (the newest ported upstream
commit), and `docs/reference/upstream-differences.md` records it.

The 0.8.140 review found that the nv2a source changes were already present. The
review added the swizzle test hardening (`0151`) and the macOS library-index
gzip fix (`0152`). The Vulkan display-UUID device selection and the GL
surface-texture release change are intentionally not ported: XGrid's Vulkan
path is GL-free and its framebuffer mailbox claims the surface before
acquisition. `docs/reference/upstream-differences.md` records both decisions.

The 0.8.141 review (`9896f073e739`) is ported as patch `0175`: OpenGL and
Vulkan logic operations, YB16YA16 textures (format tables, border colors and
pixel-shader decoding), degenerate triangle/line suppression, PGRAPH context
vertex-shader constant save/restore, Vulkan occlusion queries kept inside the
render pass, the compute workgroup-size infinite-loop fix, the uniform-copy
fast path and the `glslang` 16.7.0 fallback pin. The Vulkan `logicOp` device
feature is optional so MoltenVK without logic operations still initializes; it
keeps the previous blend path there. The upstream FreeBSD build support, CI
workflow updates, cross-toolchain Dockerfile changes and FreeBSD-only
`dsp56300` source-build fallback are intentionally skipped because XGrid
targets Windows, Linux and macOS and pins verified 1.0.0 release archives.
SDL3 was already on the 0.8.141 3.4.22 pin. Tests cover the new YB16YA16 shader
decoding and degenerate-primitive geometry shader output.

The 0.8.141 gate is complete. The native suite passes (21 unit and 8 Xbox tests),
Linux ASan+UBSan and scoped TSan pass, the provenance and dependency reports are
green, and the managed build, tests and format verification pass. The gate also
fixed an uninitialized frame-mailbox `bool` read (`e958c965`) and a Linux
headless X11 focus crash (`2a9b8f02`). The recorded win-x64 OpenGL benchmark
stayed within its limits: 1% low 16 -> 14 fps (-12.5%, limit -15%), p50 31.26 ->
24.46 ms and p99 61.12 -> 69.86 ms (+14.29%, limit +15%).

The full 1057-title render gallery was rerun across linuxgpu and PAOLA-NOTEBOOK
with the 0.8.141 core and compared with the published 1031 render / 26 not render
baseline. Raw host runs differed on 12 titles; reference-Windows rechecks with
`XGrid.Cli test` resolved all 12 as host or environment timing differences. The
seven apparent Linux fixes were slow-boot captures of the green boot logo, and
were dashboard or black on the reference host. Playboy - The Mansion, Brute
Force and Top Gear - RPM Tuning rendered on the reference host, and Midway
Arcade Treasures 3 rendered on Windows. Star Wars - The Clone Wars + Tetris
Worlds matched the baseline with the recorded Complex_4627Debug.bin BIOS. Final
diff: **1057 unchanged, 0 fixes, 0 code regressions**.

Do not replay the historical patch files; they are records, not a script.

**Next step.** The lineage markers stay at 0.8.139 and XGrid does not rebase
onto an upstream release: the reviewed commit is 0.8.141, and useful changes
arrive as patches. dsp56300 1.0.0 and libchdr miniz 3.1.2/zstd 1.6.0 remain
adopted from the earlier dependency pass; evaluate any future dsp56300 or
libchdr update the same way.

**Acceptance.** The upstream report is green, the provenance check reports no
unrecorded edit, the native suite passes against the new headers, the reviewed
commit is current, and the 1057-title gallery has no code regression (1057
unchanged, 0 fixes, 0 code regressions against the 1031 render / 26 not render
baseline, after reference-host rechecks of the host-only timing differences and
the BIOS-dependent Star Wars - The Clone Wars + Tetris Worlds).

## 4. Product roadmap

### 4.1 Release engineering

0.4.0 shipped the single frontend + CLI + core bundle on five RIDs, the
per-user Windows installers and the Apple Silicon DMG.

- [x] Align `release.yml` with `scripts/package.ps1`: package the real bundles,
      run `package-verify.ps1`, and smoke-test the x64/ARM64 installers, both
      AppImages and the DMG on native runners.
- [x] Add the native media producer and artifact-upload jobs.
- [x] Add native-core CI jobs for Windows x64 and ARM64.
- [x] Complete the update flow: `GitHubUpdateChecker` reports a new version and
      offers an explicit Download action that verifies the published SHA-256
      and opens the installer or archive. Never install silently.
- [x] Dry-run the release workflow with `publish=false` against 0.4.0 media.
- [x] Ship 0.4.0 with the false bug-report fix, the compatibility matrix, the
      release-workflow fixes and the installer/DMG follow-ups.
- [x] Automate the ARM64 installer smoke.
- [x] Ship 0.5.0: separate-process-only core on five RIDs, HDR10/scRGB/VRR,
      the capture path, the renderer work and the render gallery.
- [ ] Sign the Windows installers with a production certificate and notarize
      the macOS DMG for 0.6.0 (H2). **Deferred by product decision**; releases
      remain unsigned/ad-hoc signed with the documented SmartScreen/Gatekeeper
      behavior.
- [x] Complete CI parity: Windows GPU/null runners and a Linux ARM64 runner
      (H4). The Windows x64 GPU runner and the LAN Linux x64 GPU runner are
      online with the `gpu` label; managed and native Linux ARM64 jobs run on
      the hosted `ubuntu-24.04-arm` runner.
- [x] Bundle the Homebrew runtime dylibs in the macOS portable archive.
      `stage-release-bundle.sh` now runs `scripts/bundle-macos-dylibs.sh`
      (dylibbundler, rewritten `@executable_path/libs` install names, deduped
      rpaths and ad-hoc signing) into `core/xgrid/libs`; the DMG builder reuses
      the same staged core, `native-media.yml` uploads the staged bundle,
      `package.ps1 -MacBundleRoot` consumes it, `package-verify.ps1` requires
      the bundled dylibs and the macOS smoke job runs the extracted portable
      archive.
- [x] Add the signed automatic-update pipeline: manifest, verification,
      staged install, rollback and the shell/CLI settings (§4.9). The signed
      manifest, verification, state, download, staged apply, rollback/startup
      handshake, shell/CLI actions and release update gate are in; Windows
      production signing and macOS notarization remain external prerequisites
      that the updater enforces by refusing unsigned/ad-hoc packages.

### 4.2 Validation and compatibility

- [x] **Publish the 1057-title render gallery.** `docs/compatibility.html` shows
      the 20s/30s frames, the 45s/60s retry and the second pass at 25s, 40s,
      50s and 55s, plus a 60s frame when all four are invalid. The current
      result is **1041 render / 16 not render**, 0 pending, across 6,273 proof
      images (4,083 second-pass frames). The 954-title baseline diff is **952
      unchanged, 2 fixes and 0 code regressions**. The page has root navigation
      and an in-page lightbox; `scripts/compat-scan.ps1` is resumable, shards
      across hosts and carries the exact scan settings.
- [x] **Make the gallery a release regression gate.** The first sharded gate ran
      on PETERSONPC, PAOLAPC and linuxgpu with deterministic shards and one
      shared HDD base. It diffed 1057 discs against the 954-title baseline: 952
      unchanged, 2 fixes (Hitman 2 - Silent Assassin Rev 2 and Sneak King) and
      0 code regressions. At the time of that gate, the 26 not-render results
      were the 19 baseline outliers (12 dashboard, 7 black) plus 7 newer titles
      (1 dashboard, 5 black, 1 no capture). The dashboard results were resolved
      on 2026-12-20: the gallery is now 1041 render / 16 not render (13 black,
      2 dashboard, 1 no capture), and the two remaining dashboard images are
      malformed.
      Star Wars - The Clone Wars + Tetris Worlds is BIOS-dependent: the merged
      result uses the 4627 debug BIOS, where it shows the boot logo (average 7,
      maximum 204 at 20s); the retail 4627 BIOS is black after the boot logo.
      This is an environment difference, not a code regression.
- [x] **Resolve the 13 dashboard results.** Two core changes remove the
      dashboard fallback for bootable discs: Xbox DVD authentication (`0182`)
      and a non-zero cold-boot RAM pattern (`0183`). Ten titles now render;
      Star Wars - The Clone Wars & Tetris Worlds launches past the dashboard
      and hangs black after the boot logo (the pre-patched `+` variant does the
      same); Harry Potter and the Prisoner of Azkaban (nested ISO) and Metal
      Arms (Beta) (no root `default.xbe`) are malformed disc images. No
      dashboard result remains for a bootable disc; see
      **Dashboard launch investigation** below and
      [Compatibility matrix](docs/reference/compatibility-matrix.md#dashboard-title-resolution-2026-12-20).
- [x] **Revisit the 21 failed gallery titles on both cores.** On 2026-12-31 all
      21 published not-render titles were retested with the 0.10.1 bundle
      (primary OpenGL and Core2 Vulkan) using 20s/30s captures, 45s/60s retries
      and the 25s/40s/50s/55s/60s extra pass over isolated HDD overlays. The
      primary core now renders only Pro Fishing Challenge at 45s/60s, but its
      frames are vertical gradient stripes with DSP warnings and are not a
      usable picture. Core2 renders **9 of the 21** with real logos, title
      screens or game frames: GTA San Andreas (Europe), GTA San Andreas
      (Germany Rev 1), Gravity Games Bike, Lara Croft Tomb Raider - Legend,
      Mace Griffin, Marvel vs. Capcom 2, Prince of Persia - The Sands of Time,
      Pro Fishing Challenge and Test Equipment Boot Loader Utility. The
      remaining 12 Core2 failures are six disc/XBE defects, five guest
      exceptions or relaunch failures (Magic demo, Monster Garage, NBA Inside
      Drive 2004 beta, NFL Fever 2004 and Star Wars - The Clone Wars & Tetris
      Worlds) and Metal Gear Solid 2 beta staying black. The published gallery
      remains the primary-core record; the per-title table is in
      [Compatibility matrix](docs/reference/compatibility-matrix.md#failed-title-core2-revisit-2026-12-31)
      and evidence stays under the ignored `wt-data/compat-revisit/` tree.
- [x] **Follow up the five Core2 guest-crash/relaunch titles (2027-01-01).**
      Patch 0041 adds xbdm pool and performance-counter import stubs (NBA
      Inside Drive 2004 beta renders its intro before its 64 MiB XBE limit);
      patch 0042 reports 512-byte sectors for NFL Fever 2004's disc volume so
      it materializes its SyncSets `.dvd.ff` cache and renders the intro at
      ~56 fps. Patch 0043 and the shell launch planner report 480p on for
      Magic's title-side progressive-mode bug (`or eax,8; je`) when the AV pack
      is HDTV, so both Core2 and the primary core render the legal, publisher
      and intro frames by default; Monster Garage has malformed XDVDFS metadata
      (payload start one sector after its directory entries) and Star Wars needs
      HDD dashboard/font data. All five CHDs pass `chdman verify`. The
      failed-title Core2 pass now has 12 of 21 rendering, and the shell default
      also makes Magic render on the primary core through XGrid. See
      [Compatibility matrix](docs/reference/compatibility-matrix.md#core2-crash-follow-up-2027-01-01).
- [x] **Classify the last Core2 black title: Metal Gear Solid 2 beta
      (2027-01-01).** The Disc 1 CHD passes `chdman verify`; its valid XBE
      scans both `disc1_*.dat` and `disc2_*.dat` groups at startup, but the
      Disc 1 image has only `disc1_0.dat`..`disc1_8.dat`. After
      `disc2_0.dat`'s open fails the beta reads from the uninitialized
      second-group handle slot (handle 0), gets `STATUS_INVALID_HANDLE` and
      loops on `Read ErrorD`; this is a two-disc beta missing its companion
      Disc 2 data, not xbased or CHD damage. The retail single-disc
      `Metal Gear Solid 2 - Substance (USA)` image carries both sets and
      renders its Konami logo on Core2 at ~52 fps. See
      [Compatibility matrix](docs/reference/compatibility-matrix.md#core2-crash-follow-up-2027-01-01).
- [x] **Fix Core2 scripted render-test launches.** `TestLaunchPlanner` now sets
      `CoreFlavor` from the selected core manifest, so `XGrid.Cli test --core
      core/xgrid2/XGridCore2.exe --renderer VULKAN` uses the Core2 argument
      path (`--data-dir`) instead of the primary `-config_path` path. The
      `LaunchPlanner_UsesTheXBasedFlavorForCore2ScriptedRuns` regression test
      covers the mapping, and a live Gravity Games Bike batch passed with two
      captures. The headless guide and wiki document the Vulkan requirement.
- [x] **Add the verified Core2 titles to the recommended-core catalog.** The
      nine titles from the failed-title revisit plus NBA Inside Drive 2004 beta
      and NFL Fever 2004 from the follow-up are in `CoreRecommendationCatalog`
      with title IDs, Core2 suggestions and reasons; `CoreSelectionTests` pins
      all eleven lookups, and the suggestions remain non-binding. The per-title
      tuning recommendation card has a **Use recommended core** button that
      fills the draft's Core row only when clicked, and Game info's suggestion
      card has the same action that saves the per-title Core override directly,
      and its header opens the per-title tuning dialog. Shell launch checks are
      covered by the existing per-title override/tuning tests.
- [ ] **Publish Core2 gallery data.** Decide whether to publish a separate
      Core2 render column; keep the primary-core gallery counts unchanged unless
      the primary core is rescanned.
- [x] **Fix the two core crashes.** Hitman 2 - Silent Assassin (Rev 2) is
      fixed: a texture descriptor that ran past top of VRAM asserted in the GL
      renderer; out-of-range textures are now skipped in GL and Vulkan (0156),
      with a native bounds test. Pro Fishing Challenge is fixed at the decoder:
      the interpreter now implements `EXTRACT`/`EXTRACTU`/`INSERT`, `CLB` and
      `BSCC`, and unmapped X/Y accesses are treated as unmapped instead of
      asserting (0157). The gate added the long Y-indexed move (0160, Gladius)
      and stopped the X-read diagnostic from flooding 200 MB logs (0161). Pro
      Fishing survives the previous crash point but remains a black/no-capture
      outlier.
- [x] **Classify the 7 black titles** by running the same images in upstream
      xemu: XGrid regression, upstream limitation or bad dump. All seven are
      also black in upstream xemu 0.8.140 (45s and 75s), with valid CHD SHA-1
      and a parsed XBE, so they are **upstream limitations, not XGrid
      regressions**. Pro Fishing Challenge crashes in upstream at the same DSP
      instruction that XGrid now survives (0157), but still renders black. The
      full 1057 gallery has 13 black results; the five newer titles among them
      are demos/betas and remain to be classified, and Star Wars - The Clone
      Wars & Tetris Worlds is black after the boot logo (the pre-patched `+`
      variant does the same). See
      [Compatibility matrix](docs/reference/compatibility-matrix.md#black-title-classification-2026-12-11).
- [~] **Add a curated playability matrix** for 50-100 titles: title screen,
      gameplay, input and audio. The render gallery explicitly is not a
      playability rating; this is the next user-facing compatibility level.
      `XGrid.Cli record` now provides the headless proof workflow (core-side
      videos, scripted input, `proofs.md` title table with result, video link,
      duration, encoder, core and YouTube columns, and `youtube.json`); the
      curated title result set remains to be recorded.
- [~] **Vulkan validation.** The Khronos layer loads on the Windows test host
      with explicit synchronization validation. Zero-extent swapchain creation
      on a minimized window and the uninitialized overlay placeholder layout
      are fixed; a windowed 3D run reports no validation messages. Linux
      X11/Wayland present the same frame; the Linux anchor is recorded and the
      macOS anchor remains (B12).
      On macOS 26.6.2/MoltenVK 1.4.2, the still xgu sample and Smashing Drive
      (USA) render through the Vulkan 3D path; B11 is closed. The still-scene
      anchor file now carries the `win-x64` entry, and `native-render-parity`
      is the active Windows GPU gate. The 4x4 title scene at guest frame 28000
      is enabled with the `0,0,1,0.72` crop anchor; the blinking prompt is
      outside the compared region. The Linux still-scene anchor is recorded;
      the macOS anchor remains the B12 gate.
- [x] Record the 0.3.0 boot matrix: ten titles on Windows x64 and Linux x64,
      three titles on Windows ARM64, Linux ARM64 and macOS; input on Windows and
      save states on both Windows architectures.
- [x] Record the 0.6.0 ARM64/macOS matrix: ten titles on Windows ARM64, Linux
      ARM64 and macOS arm64, input on each host and save-state slot 1 save/load
      through the control channel. All three columns are **10/10**.
- [ ] Validate on real Windows ARM64 hardware with a vendor OpenGL 4.x driver
      and a working audio endpoint.
- [x] Extend the ARM64 and macOS columns to all ten titles (0.6.0).
- [~] Add in-game scene checks, not only publisher/title frames. The
      `render-parity-check.ps1` still 3D sample is in; more title scenes remain.
- [ ] Reproduce the Linux x64 matrix on a faster GPU/CPU host.
- [x] Add a netplay end-to-end check: two sessions over loopback cover the
      lobby protocol, host/join, System Link Ethernet, DHCP and the Chihiro TCP
      relay. The shell launch path is covered by the launch-plan tests.
- [~] Add the performance budget: per-runner benchmark baselines (median frame
      time, 1% low, startup) and fail only on large regressions. The win-x64
      guest-frame baseline and CI gate are in; the other runners remain.
- [~] Add the Vulkan-default matrix from §3.3 and the HDR/VRR checks from §3.5.
      HDR10 and scRGB swapchains reached the display on ten titles each; VRR and
      Vulkan validation are clean. Visual HDR colour calibration remains.

- [x] **Codebase audit fixes (2027-01-01).** Fixed control-channel cheat/audio
      contracts, proof-batch resume validation and YouTube mapping handling,
      dashboard cache keys and scratch-folder collisions, ATA LBA28 high bits
      and partial DMA commit, UDP socket cleanup and ICMP checksum bounds,
      APU ADPCM block bounds, qcow2 idempotent dispose, SDL3 bool marshaling,
      cyclic playlist scanning, EEPROM snapshot validation and guest write-stamp
      clamping; fixed native XDVDFS sector-pad walks on both cores, display
      overlay seqlock ordering, input rerecord allocation handling, Core2
      recording path/audio-spool cleanup, AVI short-read/UNC/snapshot-list
      edge cases and paused snapshot-restore runstate transitions, and frame
      surface stride/size validation; fixed shell settings
      cloning, catalog core overrides, library Folder filtering, audio-device
      reset, cached title-id refresh, headless frame screenshot reporting,
      patch conflict attribution, queued-update cancellation errors and cover
      catalog refresh status. Native and managed regression tests cover the
      new paths.

#### Dashboard launch investigation (13 titles)

The 13 dashboard results were not CHD corruption and were not caused by the
EvolutionX launch input. The failing titles request the Xbox DVD
authentication commands during the disc boot flow: `MODE SENSE(10)` page
`0x3e` and `READ DVD STRUCTURE` at address `0xff02fdff` (layer `0xfe`). The
emulated drive rejected both, so the kernel or the title's own disc check
failed and the console fell back to the dashboard. Earlier checks had ruled out
the container and dashboard input:

| Test | Result |
| --- | --- |
| CHD hunk verification (CHDSharp) | **0 bad hunks** for Arx Fatalis and 007 |
| XDVDFS / `default.xbe` | **11 of 13** read a valid `default.xbe`; Harry Potter and the Prisoner of Azkaban is a nested ISO and Metal Arms (Beta) has no root `default.xbe` |
| Dashboard state | **"Tray: Game"**, **"Disk: N/A"**, "Launch DVD" |
| Headless A press, all four pads, 15s and 22s | No launch; Arx returns to the dashboard |
| 5838 kernel / 5713 / 5530 / 5101 images | 256 KB kernels, not the 1 MiB 1.4 BIOS; inconclusive |
| User's second HDD (`D:\Emulators\XemuOld\files\xbox_hdd.qcow2`) | No change |

**Resolution (2026-12-20).** Two core changes remove the dashboard fallback for
bootable discs:

- **Xbox DVD authentication (`0182`).** The IDE/ATAPI device answers MODE
  SENSE(10) page `0x3e` with the authenticated Xbox partition and READ DVD
  STRUCTURE at address `0xff02fdff` (layer `0xfe`) with a security sector
  carrying the mounted title's XBE certificate timestamp, SHA-1 digest and a
  PKCS #1 v1.5 signature under a core compatibility RSA-2048 key. The guest
  kernel's Microsoft public-key blob is replaced with the matching
  compatibility key before the sector is returned. Nine titles render.
- **Non-zero cold RAM (`0183`).** Console RAM is not zeroed at power-on, but
  the emulated RAM started zeroed. Ed, Edd n Eddy calls `XGetLaunchInfo` with a
  NULL `LaunchDataPage`, gets `ERROR_NOT_FOUND` and reads an uninitialized
  stack local; on a zeroed stack it derives an empty base path, fails to open
  `engine.ini` and exits to the dashboard. Filling guest RAM with `0xcd` gives
  the same non-zero stack behaviour as the debug BIOS's `Stak` stack fill.

**Outcome.** Ten titles now render (the nine DVD-authentication titles plus
Ed, Edd n Eddy). Star Wars - The Clone Wars & Tetris Worlds launches past the
dashboard and hangs black after the boot logo; the pre-patched `+` variant is
also black after the boot logo, so it is a separate CDX launcher issue and is
classified black. Harry Potter and the Prisoner of Azkaban (nested ISO) and
Metal Arms - Glitch in the System (Beta) (no root `default.xbe`) are malformed
disc images; the kernel falls back to the dashboard for both. No dashboard
result remains for a bootable disc. See
[Compatibility matrix](docs/reference/compatibility-matrix.md#dashboard-title-resolution-2026-12-20)
for the per-title table and gallery counts.

The diagnostic input is `--press-at <seconds>` on the headless runner and
`-PressAtSeconds` on `scripts/compat-scan.ps1`; the option is committed in
`601f2ce4`.

### 4.3 Separate game window

The product follows the RPCS3 model: the Avalonia shell manages the launch,
and the core opens its own top-level game window with its own swapchain.

- [x] Windows: the game runs in its own window for OpenGL and Vulkan.
- [x] Vulkan is a true backend: a Vulkan launch creates no GL context or GL
      filter, and VGA/2D frames upload into the Vulkan display image.
- [x] Xbox pads stay on the portable shell input sink for both backends.
- [x] Linux X11 and Wayland: the core opens the separate window, presents
      Vulkan through its own swapchain and reaches a 3D frame.
- [x] macOS uses the same separate window. MoltenVK presents VGA/2D, fan draws
      are triangle lists and texture swizzles use the pixel-shader fallback;
      the still xgu sample and Smashing Drive (USA) render through the 3D path
      on macOS 26.6.2/MoltenVK 1.4.2. B11 is closed.
- [x] Fullscreen and focus shortcuts target the game window; F11, F8 and Esc
      work from either window, while Alt+Enter is handled by the game window.
- [x] Audio selection reaches the running core through `AUDIO`.
- [x] Shell pad input and rumble with the separate window; the physical rumble
      check remains in §4.7.
- [x] Remove the in-process window/host choice; the game window is always the
      child process's window.

The former single-window embedding (X11 reparent, macOS `NSView`, Wayland
subsurface, Windows child/overlay) was removed: child windows cannot host a
Vulkan swapchain reliably, and the D3D11/overlay alternatives were withdrawn.

### 4.4 Graphics

The core has OpenGL, Vulkan and NULL render backends plus DXGI presentation on
Windows. Direct3D 11 was removed; Vulkan covers Windows, and a third GPU path
split the renderer work for no product gain.

Vulkan presents through its own swapchain in the separate game window: the
display image is published as a `VK_IMAGE`, the filter pass runs in Vulkan and
the picture never touches the CPU. With vsync off the swapchain uses `IMMEDIATE`
(`MAILBOX` fallback). The core reads frames back only for screenshots,
recording and headless output.

Remaining work:

- [~] **Validation and parity** (B4/B5/B12).
- [x] **Present handoff.** The Vulkan display pass is fenced, the presenter
      returns the display image through a semaphore ring, and the GL path
      releases one pass later on a GL fence instead of `glFinish()`. A
      PRESENTING submit stays in flight; the display pass queues behind it and
      the next command-buffer use reaps the fence.
- [~] **Platform surfaces** (B8; B11 closed).
- [x] **Device-failure fallback.** A Vulkan launch has no GL context, so the
      shell detects a device-initialization failure and relaunches the title
      with OpenGL instead of switching in-process.
- [ ] **Vulkan default** (§3.3).
- [ ] **Async pipeline compilation** (§3.4).
- [~] **HDR and VRR** (§3.5): explicit presentation modes, HDR10/scRGB output
  with paper/peak controls and clip/soft tone-mapping, the refresh-rate readout,
  present-wait VRR pacing and the ten-title format matrix are in; visual colour
  calibration remains.

Do not advertise Vulkan as a fully independent backend until the macOS
portability gaps and the deterministic parity scene pass.

### 4.5 Library

- [x] Optional online cover-art catalog; local and R2 covers share annotation
      stripping and Jaro-Winkler matching; content-addressed cache.
- [x] Multi-disc playlists (`.m3u`/`.m3u8`): one library entry, relative or
      absolute discs, first disc on launch and referenced discs hidden.
- [x] **Next disc** command and a **Disc N of M** indicator.
- [x] Automatic "insert disc" prompt for the next playlist disc. The core
      reports guest disc requests (`DiscSwapRequest`: explicit ATAPI/SMC eject
      on the primary core; rate-limited missing-file and tray-state probes on
      Core2) and the shell shows one **Next disc** toast per playlist disc
      naming the next image. The manual swap remains the fallback.

### 4.6 Platform

- [x] Standalone core build on Linux from the tracked tree.
- [x] Package a core build in the Linux frontend archive.
- [x] Separate game window on macOS: the Metal surface presents VGA/2D and
      renders the still 3D sample and Smashing Drive (USA) through Vulkan
      (B11 closed).
- [x] Verify Linux save states through the control channel.
- [x] Verify save states on macOS through the control channel (Smashing Drive,
      0.6.0).
- [x] Quiesce the APU promptly with the DSP enabled.
- [ ] Validate a handheld/Steam Deck profile on the Linux AppImage (gamescope,
      suspend/resume, shell pads and audio device changes).
- [ ] Make Windows ARM64 a first-class release host: Vulkan on a vendor driver,
      WASAPI playback, the ten-title matrix and the low-latency soak.

### 4.7 Core input and audio

#### Rumble return path

- [x] `XGDI` version 3: 32-byte input plus a 16-byte output tail per pad
      (rumble left/right, core sequence, reserved).
- [x] The core writes rumble for `INPUT_DEVICE_XGRID`; the shell applies host
      pad vibration (SDL3 or the Windows XInput fallback) and writes neutral on
      pause, stop, rebind and exit.
- [x] Layout version bump and round-trip test.
- [ ] Manual test with a title that uses continuous and impulse rumble.

#### WASAPI

- [x] `wasapi` driver on `IMMDeviceEnumerator`, `IAudioClient` and
      `IAudioRenderClient`, with shared and opt-in exclusive mode.
- [x] Shared mode accepts the core's 48 kHz S16 stereo mix; exclusive falls
      back on unsupported format, disallowed mode or a rejected buffer period
      (`AUDCLNT_E_BUFDURATION_PERIOD_NOT_EQUAL`,
      `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED`, `AUDCLNT_E_INVALID_DEVICE_PERIOD`).
- [x] Register the driver, add it to the `-audio-drivers` probe, and put it
      before DirectSound in the priority list.
- [x] Select endpoints by endpoint ID; enumerate friendly names; refresh and
      fall back to the default endpoint.
- [x] Handle device loss with `IMMNotificationClient`.
- [ ] Validate a physical endpoint unplug, replug and default-device change on
      Windows hardware.
- [x] Track buffer duration, padding and underruns in `STATS`.
- [x] Feed the APU monitor mix to the selected QEMU backend through a ring and
      callback; keep the SDL stream as a muted pacing clock.
- [x] Hold the shared endpoint with a 50 ms buffer and fill quiet passages with
      silence.
- [ ] Verify the routed APU mix against the AC'97 path on a host with audio.
- [x] Add the instrumented soak; a ten-minute Windows x64 run is clean and a
      forced 4 s stall adds exactly one underrun.
- [x] Low-latency shared mode (§3.6) and its soak; the ten-minute 10 ms
      run remains a release-host check.
- [x] Verify null, WAV and DirectSound remain selectable; update the audio
      guide, configuration, architecture, compatibility and settings tests.

#### Cross-platform shell pad input

- [x] SDL3 on Windows, Linux and macOS, with native XInput fallback on
      Windows, behind one shell host-pad
      interface; stable IDs, friendly names and hot-plug.
- [x] Select exactly one input path per launch: shell pads when the input sink
      is active, SDL pads for Chihiro and hosts without the sink.
- [ ] Test players 1-4, keyboard merge, rumble, disconnect/reconnect and a
      controller added while the game runs on Windows, Linux and macOS.

### 4.8 Recording and capture

- [x] Core-side H.264 MP4 with PCM audio and MJPEG AVI fallback; F9 video
      recording remains, while instant replay was removed in 0.5.0. The render
      loop samples the frame sink after present.
- [x] Recording audio muxing; MP4 `sowt` and AVI `auds` tracks; long captures
      spool audio beside the file. `recording-audio-check.ps1` checks the A/V
      start offset and end drift from packet timestamps in addition to duration.
- [x] Capture ring and counter-only sink (§3.2).
- [x] Encode worker (software H.264/JPEG) (§3.7) and runtime-probed hardware
      H.264/AV1 (NVENC, AMF, QSV, VideoToolbox) with x264/AVI fallback.
- [x] HDR-to-SDR captures: the capture path reads the SDR display image
      before the HDR encode; an HDR-tagged capture remains a later option.

### 4.9 Automatic updates

The current `GitHubUpdateChecker` checks the latest release, reports a new
version and offers an explicit Download action that verifies the published
SHA-256. It never installs silently. Automatic updates extend that flow without
weakening it: the check and download can run in the background, but the install
is staged, verified and applied with a clear restart/rollback path.

**Status:** `[x]` complete. The updater uses the GitHub Releases API directly
with a shared update state, periodic/channel/skip flow, SHA-256 verified
downloads, staged apply and rollback/startup handshake, Settings → Updates and
About install actions, CLI apply/rollback commands and the release N-1 to N
update gate. There is no update signing key or manifest. Windows automatic
updates use the portable archive; macOS automatic install still requires
Developer ID signing and notarization.

**Design.**

1. [x] Check the latest GitHub release (or latest pre-release for beta) and
       select the package for the running RID. Verify the downloaded package
       against its published `SHA256SUMS*.txt` file and the asset size before
       staging it. `GitHubUpdateChecker` and `GitHubUpdateDownloader` implement
       the check and verified download without a release signing key.
2. [x] Extend the updater service: periodic check (default once per day, not on
       every launch), manual **Check now**, channel selection, skip-this-version,
       release-notes link and a persisted last-check/result state. Respect
       metered/offline networks and retry transient failures on the next
       launch. `UpdateService` and `UpdateStateStore` implement this; the shell
       and CLI share `update-state.json`.
3. [x] Download to a temporary file with bounded retry and progress, verify
       size, SHA-256 and signature before use, and delete a failed download.
       Never execute a downloaded installer or archive from the download folder.
       `GitHubUpdateDownloader.DownloadVerifiedAsync` verifies the signed size
       and hash, retries three times and deletes every failed partial file.
4. [x] Stage the update and apply it atomically:
       - **Windows per-user installer:** download, verify, then launch the
         installer with the documented silent/close-app flags after the shell
         and core have exited; keep the previous version for rollback. The
         detached helper runs `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART
         /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS` and requires an
         Authenticode-signed installer; a failed installer restores the backup.
       - **macOS DMG:** verify the app's code signature and the manifest, mount
         read-only, replace the `.app` atomically in the user's Applications
         folder, and preserve `~/Library` data. Ad-hoc or unnotarized builds are
         refused; Developer ID signing and notarization remain H2 prerequisites.
       - **Linux AppImage:** replace the AppImage file atomically while
         preserving the previous one; `tar.gz`/portable builds update only with
         explicit consent and only when the install directory is writable.
       - **Development/portable run:** never self-update a git checkout or a
         read-only directory; direct the user to the release page.
5. [x] Preserve user data outside the install tree: settings, library state,
       save states, memory cards, caches, logs and crash reports. A data folder
       inside a replacement tree is moved aside and restored, failed applies
       restore the backup and the updater never writes inside data folders.
6. [x] Add rollback and safe mode: keep one previous version, record the update
       result, and revert automatically when the new version fails its startup
       handshake twice before the first successful launch. The update actions
       refuse while a game, recording or save-state write is in flight and the
       detached helper waits for the shell process to exit.
7. [x] Surface it in Settings → Updates and the About page: current version,
       channel, last check, available version, download progress, **Install now**
       / **Install on restart**, **Cancel queued install**, **Skip this
       version**, release notes and a clear failure reason. The default is
       automatic check and download; installation asks for consent unless
       **Install updates automatically** queues a staged update for the next
       exit. The shell never updates the core separately from the bundle.
8. [x] Add the CLI surface: `XGrid.Cli update check`, `download`, `verify`,
       `apply --restart` and `rollback` with the same manifest/signature rules,
       for headless and scripted installs, including the helper environment and
       wait/restart options.
9. [x] Publish the manifest and signatures from `release.yml` after all package
       artifacts pass verification; attest the manifest as a build artifact and
       run the N-1 to N update gate on Windows, Linux and macOS. The release
       gate installs/extracts the previous release, applies the new signed
       package and verifies the version, settings and a save-state file.
10. [x] Test: bad/missing signature, wrong SHA-256, downgrade/rollback guard,
        interrupted download, full disk/backup failure, read-only install,
        running game, update during recording/save, two consecutive failed
        starts, offline and metered networks, and channel switching. Document
        the trust model, key rotation and recovery in
        `docs/getting-started/updating.md`, `docs/development/releasing.md` and
        `SECURITY.md`.

**Acceptance.** A fresh install on each supported RID can move from N-1 to N
with one check, one verified download and one explicit or configured restart;
an invalid signature/hash or downgrade is refused; a failed update leaves the
previous version and all user data intact; the same manifest drives the shell
and CLI; and the release workflow publishes the manifest and signatures
atomically with the packages.

## 5. Core enhancement backlog

These are candidate additions to the custom core, ordered by leverage rather
than by release. Effort is S (days), M (weeks) or L (months).

### 5.1 Quick wins

- [x] **EEPROM profiles (S-M)** - region, language and video standard; patch
      in place, preserve serial/MAC/keys; auto region from the XBE certificate,
      auto language from the UI locale.
- [x] **Colour and geometry controls (S)** - brightness, contrast, saturation,
      gamma, integer scaling and overscan in the final blit.
- [x] **Vulkan cache on disk (S-M)** - `VkPipelineCache` and generated shader
      modules under the per-title cache; corrupt files are ignored.
- [x] **Core statistics ABI (S-M)** - frame count, present time, draw calls,
      VRAM and title ID.

### 5.2 Foundation

- [x] **Guest memory access (M)** - RAM-only physical read/write and a polling
      FNV hash; 1 MiB transfer limit and range validation.
- [x] **Per-title patch engine (M)** - user JSON patch files keyed by title ID
      and optional certificate version.
- [x] **Xbox console trainers (M)** - `.etm`/`.xbtf` trainer files under
      `trainers/<TITLEID>/` with per-option toggles in the Memory and cheats
      workbench and Game info summary. Both cores run armed trainers before the
      title's entry point: the primary core injects them into a new preloaded
      section of the in-memory XBE overlay through the mod block overlay, and
      Core2 passes `xcheat=<path>|<states>` to xbased's native loader (manifest
      feature `trainers`). Focused native/shell tests and live headless runs on
      both cores cover parsing, option states, gating and execution.
- [x] **Cross-platform control channel (M)** - token-authenticated loopback TCP
      for playback, snapshots, disc, memory units, recording, replay, input,
      guest memory and live presentation settings.
- [x] **XMU save manager (M)** - attach/detach/list, persisted through
      `[input.peripherals.*]`; the Memory cards page creates, browses, imports,
      exports, organizes, renames and deletes saves.
- [x] **Media worker (E5, M)** - cold `MEDIA PROBE`/`BROWSE` requests run on one
      worker with private image readers, a 30-second timeout and progress
      events.

### 5.3 Flagship differentiators

- [x] **Core-side recording (M-L)** - frame-sink sampling, MP4/AVI writers,
      PCM audio and the encode worker.
- [x] **Texture pack injection (L)** - canonical RGBA8 hashing after unswizzle
      and per-title PNG/DDS replacement packs across the primary core's OpenGL
      and Vulkan renderers and Core2's xbased HLE path, sharing
      `core/xgrid-core/textures/`. The Game info **Texture packs** card manages
      pack folders (`texture-packs/<TITLEID>/`), `pack.json` metadata,
      `selected.json` toggles and guest texture dumps; up to 32 packs apply on
      the next launch with replacement-resolution mip chains. Focused native
      tests (`test-xgrid-texture-packs`, Core2 `texpacktest`), shell/launch-plan
      tests and live headless dump/replacement runs on primary OpenGL, primary
      Vulkan and Core2 cover the feature.
- [x] **Direct Chihiro GD-ROM launch (M)** - cue/bin, CHD, ZIP, XBOXOG ISO and
      FATX `.bin`; the shell resolves the source, asks for the MAME key once and
      launches the Chihiro machine without a preparation step.
- [x] **Core-native Chihiro GD-ROM mount (L)** - boot and decrypt the disc in
      the core instead of preparing a cached netboot image. Cue/bin, CHD, ZIP
      and XBOXOG ISO sources mount directly into the DIMM with no converted
      cache; the key archive comes from `chihiro.roms.disc_key_path`, the
      source is re-read for snapshot deltas, and `test-xgrid-chihiro-disc`
      covers detection, decryption, CHD/ZIP sources and ISO-to-FATX synthesis.
- [x] **Input recording and replay (M)** - four-pad `XGDI` stream with
      virtual-time offsets and guest frames in `.xgin` files.
- [x] **Hardware encode (L)** - see §3.7.

### 5.4 Deep work

- [~] **Disc and video accuracy (M-L)** - XDVD security responses, PAL50/video
      timing and the open NV2A edge cases in the upstream watchlist.
      - [x] Full Xbox DVD security challenge/response: MODE SELECT(10) page
        `0x3e` state, the synthetic Sphinx challenge table in the security
        sector, and MODE SENSE(10) responses (`0184`).
      - [x] PAL50 video timing: 625-line VGA modes pace the guest vblank at
        50 Hz instead of 60 Hz (`0185`).
      - [x] Open NV2A edge cases: late `NO_OPERATION` trap synchronization
        (`#3170`), out-of-order `DRAW_ARRAYS` attribute carryover (`#3118`),
        combiner output clamping for non-R0/R1 destinations (`#3091`) and
        PVIDEO input-edge clamping (`#2434`) (`0186`).
      - [x] PVIDEO overlay 1 (`#2429`): per-overlay register decoding for both
        PVIDEO buffers, the shared color key, OpenGL/Vulkan display compositing
        for both overlays and native state tests (`0187`).
      - [x] Exceptional vertex-shader values (`#3184`): vectorized hardware
        MAC semantics, sign-magnitude comparisons, MIN/MAX, ARL bounds,
        RCP/RCC/RSQ special values and the EXPP/LOGP/LIT approximation tables
        and edge cases (`0188`).
      - [x] PVIDEO `SIZE_IN` `0xFFFFFFFF` teardown semantics (`#1196`):
        remove the implicit-stop hack, derive the input size from `SIZE_OUT`
        and `DS_DX`/`DT_DY` when `SIZE_IN` exceeds the output size, store
        `NV_PMC_ENABLE`, and reset PVIDEO when its engine enable bit is
        cleared so Ultimate Beach Soccer still tears down the overlay (`0189`).
      - [x] Remaining NV2A watchlist edge cases: border-texture coordinate
        adjustment (`#1004`), legacy `CLAMP_OGL` border-color blending
        (`#1005`), class `0x19` image-blit clip rectangles (`#2408`) and
        fixed-function depth clipping against `SET_CLIP_MIN`/`MAX` (`#843`)
        (`0190`).
- [~] **APU and Chihiro audio (M-L)** - cyclic voice-list lockup, surround hangs
      and missing Chihiro effects.
      - [x] Voice lists: a bounded walk in `xgrid-core/audio/xgrid-voice-list`
        stops at invalid handles, cycles and the 256-voice ceiling, deduplicates
        the VP frame and multipass look-ahead walks, and caps the voice work
        queue instead of asserting on malformed guest lists
        (`test-xgrid-voice-list`).
      - [x] DSP frame pacing: GP and EP run through a shared per-frame cycle
        budget (88,875 cycles per 32-sample frame), EP work resumes across SE
        frames instead of one unbounded realtime loop, and a no-progress guard
        keeps one malformed core from holding the APU lock (`test-xgrid-dsp-run`).
      - [x] Headless capture: the APU monitor keeps the selected QEMU backend
        (Null or WAV) feeding even when no SDL playback endpoint opens, folding
        to stereo only when a stereo host stream actually opens.
      - [x] Surround profile and DSP lock: the console EEPROM profile (including
        Dolby Surround/AC-3) applies to an existing Chihiro EEPROM; GP/EP run
        under a dedicated DSP lock, APU MMIO releases the BQL while waiting, and
        the interpreter's hot arithmetic/addressing/data-space helpers are
        inline, so heavy surround microcode keeps real time without stalling
        presentation.
      - [ ] Remaining Chihiro audio effect accuracy against hardware audio
        (surround-special effect coverage and per-title Chihiro audio checks).
- [x] **256 MB guest RAM (S)** - optional experimental `sys.mem_limit`.
- [x] **CPU clock control (M)** - optional experimental instruction-issue cap
      (Off/uncapped, Stock Xbox 733 MHz or 1.4 GHz modded) available in Settings
      and per-title tuning on both cores. The tested timing model charges 1.45
      Pentium III cycles per guest instruction (1977 ps at 733 MHz, 1035 ps at
      1.4 GHz), refills a 4096-instruction budget and drops debt beyond a 2 ms
      lag; guest timers, the TSC and the reported CPU frequency stay unchanged.
      The primary core implements it in `xgrid-core/cpu/xgrid-cpu-pace.c` with
      a TCG `icount_decr` budget (patch `0259`, `[perf] cpu_clock`); Core2 uses
      the x86-64 JIT block budget and save-wait-restore stub in xbased patch
      `0026` (`--cpu-clock`, manifest feature `cpu-clock`). Shell launch,
      validation, capability gating, per-title overrides and native/host tests
      cover the setting; with the cap off no per-block work is emitted.
- [~] **Rewind (L, research)** - Deferred by product decision; frame-accurate
      rewind is not planned.
      Input replay is the first step.

**Disc and video accuracy status (2026-12-20).** The ATAPI drive now keeps the
per-disc MODE SENSE/SELECT page `0x3e` challenge state, answers MODE SELECT(10)
in DMA and PIO paths, embeds a valid encrypted Sphinx challenge table in the
READ DVD STRUCTURE security sector and returns matching responses. NV2A vblank
pacing reads the guest VGA CRTC vertical total and uses a 20 ms interval for
625-line PAL50 modes while keeping 60 Hz for NTSC, PAL-60, 480p, 720p and
1080i. The selected NV2A edge fixes are the late trap interrupt guard in PFIFO,
the provoking-vertex selection for out-of-order `DRAW_ARRAYS`, combiner output
clamping to `[0,1]` for vertex/texture destinations, and clamp-to-edge sampling
for PVIDEO input edges. PVIDEO overlay 1 now has its own register set and
compositing pass in both OpenGL and Vulkan, sharing the hardware color key.
PVIDEO `SIZE_IN` `0xFFFFFFFF` is no longer treated as an implicit stop: the
effective input size follows the hardware cap from `SIZE_OUT` and
`DS_DX`/`DT_DY`, while clearing the PVIDEO enable bit in `NV_PMC_ENABLE`
resets the overlay register file and invalidates its scanlines.
Programmable vertex shaders now implement the hardware MAC arithmetic and
comparison rules, ARL constant bounds, RCP/RCC/RSQ special values, and the
EXPP/LOGP/LIT hardware approximation tables; the generated helpers are
vectorized to keep shader link time bounded. Border-texture coordinate
adjustment and legacy `CLAMP_OGL` edge blending are generated in the pixel
shader; both 2D image-blit backends intersect class `0x19` clip rectangles; and
fixed-function depth clipping is evaluated from the raw depth varying with the
host depth clip bypassed. Hardware-image runs match the class `0x19` `Clip`
test exactly and the border and depth/clamp scenes within 1-level sampling
rounding. Native tests cover the clip intersection (`test-xgrid-pgraph`), the
combiners and programmable shaders, and the depth-clip, border-adjustment and
`CLAMP_OGL` shader paths (`test-xgrid-shaders`).

### 5.5 Renderer engineering review

A read-only comparison against RPCS3 0.0.44 found useful renderer,
synchronization and instrumentation engineering. This is an idea source, not a
porting commitment; any re-implemented algorithm follows
`docs/legal/porting-policy.md`.

- [x] **Diagnostics v2 (S-M)** - p50/p95/p99/1% low frame times,
      present late-count/late-max and the `NV2A_PROF_*` cache/shader counters.
- [x] **Present handoff (M)** - fenced display pass, semaphore handoff and GL
      release on a fence instead of `glFinish()`.
- [x] **Surface-to-texture without a CPU round-trip (M)** - compatible color
      surfaces render directly into the texture object on OpenGL. The copy uses
      base level, whole-surface and sub-rectangle regions, 1:1 top-left
      sampling, and safe same-family format pairs (X1R5G5B5/A1R5G5B5,
      R5G6B5, X8R8G8B8/A8R8G8B8). Vulkan copies the covered sub-rectangle of the
      surface image. The still parity hash is unchanged; the 4x4 title is still
      outside the blinking prompt and its cropped anchor is recorded.
- [x] **Deferred ZPASS report retirement (M)** - OpenGL retires a report only
      when its query result is available, the FIFO polls while one is pending,
      a save drains the queue and a load discards stale reports. The report
      block is published with one aligned 16-byte store when possible and sets
      `done`; the still scene and the Vulkan title frame are unchanged. A title
      that polls the done flag remains a validation note, not an implementation
      gap.
- [x] **State-signal dirty mask and texture-stage pruning (S-M)** - the OpenGL
      uniform value cache skips unchanged `glUniform*` calls per item; the draw
      path applies only the fixed-function register groups that changed and
      invalidates the shadow when a clear or surface copy touches GL state; and
      both renderers bind/upload only texture stages whose shader mode samples a
      texture.
- [x] **Cache namespacing and hygiene (S)** - per-title shader/pipeline cache
      directories keyed by title ID + XBE timestamp/size, one global budget with
      80% LRU trimming, atomic list writes and the LRU list reload at boot.
- [ ] **Async pipeline compilation (M, conditional)** - see §3.4. Measure Vulkan
      and GL compile time first because NV2A shaders are small.
- [ ] **Texture cache predictor (M, research)** - confidence-based write/flush
      history for texture ranges. Only pursue if `SURF_DOWNLOAD`/`SURF_UPLOAD`
      profiling shows repeated churn.
- [ ] **Region-based surface store (L-XL, research)** - split/invalidate/reuse
      overlapping render targets and preserve contents across pitch/format
      changes. High accuracy value, high risk; requires a title-driven corpus
      and per-backend traits.

Do not port: PPU/SPU LLVM/ASMJIT recompilers, PPU function analysis, persistent
TCG code caches, RSX FIFO flattening, generic RSX DMA offload, or the shader
interpreter. They are Cell/RSX-specific or move GL work off the render thread
without a matching win.

### 5.6 Backlog order

Before new features, close the remaining Vulkan gaps (B12) and decide the
Vulkan-default switch (§3.3). The separate-process retirement, capture/benchmark
path, hardening gates, low-latency audio, encode worker and HDR/VRR presentation
are in; async pipeline compilation is deferred by the sub-millisecond
measurements and the two research items wait for title-driven evidence. For
frame time, diagnostics v2 and the surface-to-texture/state-pruning work are in.
The next validation target is visual HDR colour calibration on the enabled HDR
display.

1. Core-native Chihiro GD-ROM mount.
2. Disc/video accuracy and APU/Chihiro audio.
3. Rewind is deferred by product decision.

## 6. Reliability, data safety and engineering hygiene

Sections 2-5 cover features. This section covers failures that are cheap to
prevent now and expensive to debug after release. Two controls already exist and
should not be rebuilt: `SettingsStore` writes through a temp file and backs up
corrupt JSON, and releases carry SPDX plus native CycloneDX SBOMs with an
`osv-scanner` pass.

### 6.1 Quick Resume and snapshot compatibility

- [x] Autosave the session snapshot on pause and at a configurable interval;
      rotate between `xgrid-session` and `xgrid-session-backup`; update the
      resume sidecar and wait for an in-flight request before a failed-stop
      report.
- [x] Crash-safe resume: each save writes the inactive generation, and the
      sidecar (temp file plus rename) is the commit point.
- [x] Restore on the next launch; a successful resume deletes both generations
      and the sidecar.
- [x] Record the core build, source commit, title ID and timestamp; skip a
      mismatched resume with an Activity warning.
- [x] Test a crash, a forced power loss and a core rebase at the sidecar
      commit point: a blocked temporary path, a leftover partial `.tmp`, a
      truncated sidecar, a newer schema and a changed core version all fail
      closed and keep the previous generation selectable.
- [x] Compress the state payload and add an integrity hash once the container
      format is versioned; the qcow2 store has no explicit XGrid compression
      layer today. Both cores now wrap their machine-state payload in the
      shared versioned container v1 (`xgrid-core/snapshot/xgrid-snapshot-format.*`:
      zlib stream + 64-byte header carrying sizes and SHA-256). The primary
      wraps its qcow2 VM-state stream via `xemu_snapshots_vmstate_output/input`
      (patch `0260`); Core2 wraps `.hxs` head and sections (xbased patch `0028`).
      Loads verify sizes and SHA-256 before restoring; raw states from older
      builds remain readable. `test-xgrid-snapshot`, xbased `cache_test`, and
      the save/load path cover damage rejection and the compressed round trip.

### 6.2 Crash safety and safe mode

- [x] Crash marker with the launch plan; `xemu/xgrid-crash.json` keeps the
      count and the last launch summary.
- [x] Windows minidump and POSIX backtrace/core dump; reports land in
      `XGRID_CRASH_DIR`; the shell logs the newest one.
- [x] After two consecutive crashes, offer safe mode: null audio and OpenGL.
- [x] `XGRID_CRASH_TEST=1` and `scripts/crash-report-check.ps1`.
- [x] Symbolize POSIX crash reports with `scripts/symbolize-crash.py`.
- [x] Add a live host-side attach workflow (G3).
- [x] Exercise the safe-mode offer from the separate-process crash path after
      §3.1.
      `CrashGuard` counts two consecutive crashes, `SafeModePolicy`
      decides the offer and applies OpenGL plus null audio; the modal window
      remains the UI presentation.

### 6.3 Settings and memory-card data safety

- [x] Settings schema version and newer-schema refusal with a readable message;
      older files are normalized and stamped with the current schema.
- [x] Back up a memory-card image before a rewrite and offer Restore; edits use
      temp + verify + rename.
- [x] The same temp + rename discipline for cache writes, including GL shader
      binaries and the LRU list.
- [x] Test corrupt JSON, a read-only folder, a full disk and an interrupted
      write.

### 6.4 Parser fuzzing

- [x] Bound every directory allocation by the container before reading it:
      ZAR name/tree tables, FATX entries, XDVDFS entries and XBE section totals.
- [x] Deterministic `test-xgrid-fuzz` for XBE certificate/sections, XDVDFS
      tables and FATX directories; 2000 mutated inputs in the unit suite.
- [x] Block-backed ZAR/CHD/CCI fuzz targets through the block graph and media
      layer.
- [x] Split the control-line parser and fuzz 50,000 mutated lines per run.
- [x] Short corpus in CI and a longer nightly pass; crashes become regression
      inputs under `tests/`.
- [x] Run the short corpus under ASan/UBSan in the native-sanitize job; the
      sanitized native suite includes `test-xgrid-fuzz` and
      `test-xgrid-fuzz-block`.

### 6.5 Build and provenance gates

- [x] Tree-level provenance: every changed upstream file is recorded in a
      patch record or an owned path.
- [x] Native first-party warnings are clean; vendored subprojects may keep
      their warnings.
- [x] `xemu_upstream_report.py --check`, `host_include_check.py`,
      `core-baseline.ps1`, `package-verify.ps1` and `git-audit.ps1` are green in
      the same run. `scripts/release-gates.ps1` runs the set in order and
      reports every failing gate; the win-x64 tree passes.

### 6.6 Native hardening and performance gates

See §3.8. The gate set is:

| Gate | Scope | Cadence |
| --- | --- | --- |
| ASan + UBSan | Linux native unit/Xbox suite and short fuzz | Every native change |
| TSan | Shared-memory, input seqlock, rumble and event ring | Nightly |
| CodeQL C/C++ | First-party native paths | Weekly and native changes |
| clang-format / clang-tidy | `xgrid-core/` and touched `ui/xemu*` | Every native change |
| Native coverage | `xgrid-core` unit tests | Nightly, 47% line floor |
| LTO | Release core builds | Release |
| PGO | Optional release profile | Release experiment |
| Benchmark budget | Fixed headless scene (median/1% low/startup) | Nightly on the stable runner |

## 7. Implementation order

Order by dependency and risk, not by the order of the sections. Each step is
one logical change with tests, docs and provenance.

### Phase 0 - Baseline and measurement

1. [x] Add capture/readback/encode timings to `STATS` (§3.2, step 4).
2. [x] Add the fixed-scene benchmark harness and record the current baseline
   (§3.2, step 5). The harness is in and the win-x64 reference baseline is
   recorded; other runners still need their own.
3. Re-run the Vulkan validation check and the frame-parity anchors.

### Phase 1 - One hosting model

4. [x] Make the separate process the only product host and remove the managed
   in-process path (§3.1, steps 1-2).
5. [x] Extend the live control check to every command and add the repeated
   start/stop/relaunch test (§3.1, step 2). `-Relaunch` verifies a second
   session.
6. [x] Consolidate the process supervisor and crash handling (§3.1, step 3).
   `XemuCoreProcess` owns the child, `CoreProcessJob` ties it to the shell on
   Windows, the control channel bounds its handshake, and `CrashGuard` /
   `SafeModePolicy` cover crash counting and the safe-mode offer.
7. [x] Remove the in-process DLL, exports, shims and baseline entries (§3.1,
   step 5). The DLL build and packaging are gone, and the flat symbols and the
   Windows shims are removed.

### Phase 2 - Honest capture

8. [x] Add the counter-only sink and `present.sink-mode` (§3.2, steps 1-2).
9. [x] Add the Vulkan/GL capture ring (§3.2, step 3).
10. [x] Switch headless benchmarks to counters-only and verify the frame count
    (§3.2, acceptance).

### Phase 3 - Hardening

11. [x] Add ASan/UBSan and the short fuzz pass to CI (§3.8, step 1).
12. [x] Add the scoped TSan job (§3.8, step 2).
13. [x] Add C/C++ CodeQL (§3.8, step 3).
14. [x] Add the format/tidy gate and the native coverage report (§3.8,
   steps 4-5).
15. [x] Add LTO and the benchmark budget (§3.8, step 6). LTO is built and
   tested nightly, and the benchmark gate applies the win-x64 baseline; PGO
   remains optional.

### Phase 4 - Vulkan-first and smooth compilation

16. Close B12 (B11 is closed) and switch the default to Vulkan with auto-fallback (§3.3).
17. [~] Add the compile timings, then the Vulkan pipeline queue and GL program
    binary fallback (§3.4). The timings are in and show sub-millisecond
    compiles; the queue and fallback are deferred until a title exceeds the
    budget.
18. Re-run the ten-title matrix and the parity/validation checks.

### Phase 5 - Audio and recording

19. [x] Add low-latency WASAPI and extend the soak (§3.6). The ten-minute 10 ms
    soak remains a release-host check.
20. [x] Add the encode worker and use the capture ring (§3.7, steps 1-2).
21. [x] Add hardware H.264/AV1 behind a runtime probe (§3.7, step 3).

### Phase 6 - Modern display

22. [x] Add HDR10/scRGB swapchain and tone mapping (§3.5, steps 1-2).
23. [x] Add VRR/present-mode controls and the capture tone-map (§3.5, steps 3-4).
24. [x] Add the shell capability/settings UI and the safe fallback (§3.5, step 5).

### Phase 7 - Product closure

25. [~] Run the full boot matrix, the netplay check and the performance budget
    (§4.2). Netplay and the win-x64 budget are in; the ARM64/macOS columns and
    the other runner budgets remain.
26. [x] Package the separate-process-only release and verify the installers,
    AppImages and DMG (§4.1). 0.5.0 shipped.
27. [~] Update `docs/`, `wiki/`, the architecture diagrams and the
    `ImplementationPlan.md` status table.

### Phase 8 - Compatibility and confidence (0.6.0)

28. [x] Re-test the 12 dashboard results with the dashboard launch input
    (§4.2). The A press was exercised; the dashboard still did not launch the
    discs, and the remaining options are recorded in §4.2.
29. [x] Fix the two core crashes (Hitman 2 texture bounds, 0156; Pro Fishing
    DSP instructions, 0157) and classify the 7 black titles: all are also black
    in upstream xemu 0.8.140, so they are upstream limitations (§4.2).
30. [x] Review the xemu 0.8.140/0.8.141 diffs, assimilate the useful changes
    and refresh dsp56300 and libchdr; SDL3 is on 3.4.22, dsp56300 1.0.0 and
    libchdr miniz 3.1.2/zstd 1.6.0 are adopted, and the 0.8.141 source review
    and full gallery gate are complete (1057 unchanged, 0 code regressions,
    §3.9).
31. [ ] Publish the release-to-release gallery diff and the curated playability
    matrix (§4.2). **Deferred by product decision** (2026-12-12).
32. [x] Extend the ARM64 and macOS columns to all ten titles and verify the
    save-state control channel on macOS (§4.2, §4.6). The 0.6.0 matrix is 10/10
    on Windows ARM64, Linux ARM64 and macOS arm64.
33. [ ] Sign the Windows installers and notarize the macOS DMG (§4.1).
    **Deferred by product decision** (2026-12-12).
34. [x] Resolve the 13 dashboard results: Xbox DVD authentication (`0182`),
    non-zero cold RAM (`0183`), and the classification of the two malformed
    disc images and the Star Wars black-after-logo result (§4.2).
35. [x] Retest the 21 failed gallery titles on the primary and Core2 cores:
    Core2 renders 9 with real title/game frames, the primary core renders only
    Pro Fishing Challenge as corrupt stripes, and the 12 remaining Core2
    failures are classified (§4.2).
36. [x] Fix the Core2 scripted render-test launch path so `XGrid.Cli test
    --core XGridCore2.exe --renderer VULKAN` uses Core2 arguments (§4.2).

## 8. New feature candidates

These candidates sit outside the shipped plan, the §5 core backlog and the §7
order. They are recorded here so the next planning pass can rank them against
the existing work; none is a commitment. They follow the product rules: the
core owns every emulated pixel, host operations go through the command
contract, the shell never parses a frame and upstream edits need a patch
record. Effort is S (days), M (weeks) or L (months).

Texture packs and core-native Chihiro GD-ROM mounting stay in §3.7/§5.3-§5.4,
and accuracy work stays in §5.4. Those are not duplicated below.

| Candidate | Owner | Effort | Status |
| --- | --- | --- | --- |
| Insignia mode | Shell + network config | M | `[x]` |
| HDD manager | Shell + offline FATX writer | L | `[x]` |
| Four-console System Link rooms | Shell/lobby | M | `[x]` |
| Patch and recommended-settings catalog | Shell + service | M | `[x]` |
| Developer mode with gdbstub | Shell + core launch | S-M | `[x]` |
| Memory/cheat workbench | Shell (+ optional core freeze) | M | `[x]` |
| TAS studio | Shell | M-L | `[x]` |
| Cloud save sync | Shell service | M | `[ ]` |
| Couch/controller navigation | Shell | M | `[~]` Steam Deck validation pending |
| Core-side remote play | Core + shell | L-XL | `[ ]` research |

### 8.1 Insignia mode

**Goal:** Xbox Live through the community Insignia service without hand-editing
the dashboard's DNS settings.

**Why.** xemu is Insignia-compatible, but the documented setup is manual: set
the console's primary DNS to the Insignia resolver and keep a public secondary.
The shell already owns launch networking (System Link lobby versus direct), so
it can offer a per-launch **Network: System Link / Xbox Live (Insignia)**
choice, set the DNS the guest receives, open the Insignia account page and run
a connectivity check. This is the largest untapped online feature and needs no
emulation change. The guest still signs in on the dashboard; XGrid cannot create
or store the Xbox Live account.

**Work.**

1. [x] Add a network profile to the launch plan and settings. System Link keeps
   the current lobby bridge; Insignia uses the core's NAT backend and a DNS
   override. `NetworkSettings.Profile`, `XemuLaunchSettings.NetworkProfile` and
   `NetworkDns` record `default`, `systemLink` or `insignia`; System Link
   overrides Insignia per launch.
2. [x] Expose a DNS override to the core's NAT networking (for example
   `net.nat.dns`) or configure the same resolver through the generated
   configuration; record the patch if an upstream file changes. `config_spec.yml`
   adds `net.nat.dns`; `xemu-net.c` passes it to the slirp user netdev and
   `net/slirp.c` disables host-resolver interception when it is set; patch `0172`
   records the upstream edits.
3. [x] Add a Settings/Network panel with the Insignia status, account link,
   primary/secondary resolver and a test action that reports guest DHCP, DNS
   and TCP reachability.
4. [x] Show a **Live** badge for titles with a known Xbox Live mode and a clear
   warning when the selected profile is System Link. The embedded 216-title
   Insignia snapshot drives Library and Game info badges; the Network Play
   dialog and game view warn when a Live title runs through System Link.
5. [x] Document the account flow, supported titles and troubleshooting; keep
   System Link and Insignia mutually exclusive per launch.

**Acceptance.** A Live-enabled title reaches the Insignia sign-in path after
selecting the profile; System Link and Chihiro links are unchanged; no account
credentials are stored by XGrid; the network profile is recorded in the launch
plan and logs. Effort **M**; risk **medium** because the service is external.

### 8.2 HDD manager

**Goal:** browse and edit the Xbox hard-disk image from the shell instead of
requiring FATXplorer or xboxhdm.

**Why.** The console's C/E/F/X/Y/Z partitions hold the dashboard, saves,
title updates and DLC. `FatxFileSystem` already reads FATX partitions at a
given LBA and sector count, `MemoryCardWriter` already implements the
import/folder/rename/delete path with a verified temporary copy, and
`Qcow2DiskImage` already writes sectors. Productizing that path removes the
biggest everyday friction in Xbox emulation.

**Work.**

1. [x] Add an offline HDD service that opens raw and qcow2 images when no core
   is running, parses the Xbox partition table and exposes C/E/F/X/Y/Z through
   the same browse model as the memory-card page.
2. [x] Add import, export, new folder, rename, delete, install homebrew and
   dashboard files, and clear cache partitions. Extend the existing FATX writer
   with the HDD partition layout rather than adding a second implementation.
3. [x] Require a backup before the first write, write to a temporary copy,
   validate the FATX tree and rename into place; refuse to edit an image held
   by a running core.
4. [x] Add a per-file and per-folder size guard, a free-space display and a
   restore action.
5. [x] Cover a qcow2 and a raw image, an interrupted write, a full disk, a
   read-only folder and a corrupt partition table.
6. [x] Document that title updates and DLC are user-supplied files and that
   XGrid ships no game or dashboard content.

**Acceptance.** A file round-trips through a raw and a qcow2 HDD image; the
console boots after an edit; an interrupted write leaves the previous image
selectable; a mounted image cannot be edited. Effort **L**; risk
**medium-high** because a bad write costs the user's console setup.

### 8.3 Four-console System Link rooms

**Goal:** raise the lobby from two consoles to four, matching Xbox System Link.

**Why.** The current room has two slots and the bridge assigns `10.77.0.100`
and `.101`. System Link supports four consoles, and many titles expect it. The
change stays in the shell/lobby service and the bridge; the core keeps sending
raw Ethernet frames.

**Work.**

1. [x] Extend the lobby room schema and UI to four slots, with host, joined
   peers, ready state and per-console player counts. The GameLobby schema and
   admin dashboard carry `localPlayers`; the XGrid dialog selects 2-4 consoles
   and 1-4 local players and shows live slots through WebSocket signaling.
2. [x] Extend the bridge's DHCP/ARP table to `10.77.0.100`-`.103`, fan out
   relayed frames to every peer and keep direct punch-through per pair. The
   bridge frames each Ethernet frame with its origin slot, the host fans frames
   out to every other console, and relayed echoes are dropped.
3. [x] Add a room browser or friend-code path alongside the room code, if the
   lobby contract supports it. **No-go:** the lobby contract exposes
   six-character join codes only, with no public room listing or friend-code
   registry; the limitation is documented in the network-play guide.
4. [x] Cover four peers over loopback, one peer leaving and rejoining, and a
   relay-only run. The deterministic suite also covers mixed direct/relay
   pairs, Auto fallback delivering each frame once after switching to the
   relay, authenticated v2 control datagrams and the v2 TCP relay handshake.
5. [x] Keep three- and four-cabinet Chihiro links on LAN/direct until the
   cabinet relay is extended; document the difference. The direct cabinet-link
   settings support 2-4 cabinets, and the network-play guide records the limit.
6. [x] Verify a live four-console title through production GameLobby. Halo:
   Combat Evolved on four consoles joined one Battle Creek Slayer session over
   the relay path, each console showed the other three in the Enlisted Players
   lobby, and every scoreboard listed all four profiles.

**Acceptance.** Four XGrid consoles join one System Link session and a
four-console title sees all of them; a two-console room still works; the relay
path carries all peers. Effort **M**; risk **medium** because the lobby
protocol and NAT behavior change.

### 8.4 Patch and recommended-settings catalog

**Goal:** make the existing per-title patch engine discoverable and
reproducible.

**Why.** Patches are user-supplied JSON today. A signed index keyed by title ID
and certificate version can carry recommended renderer, resolution scale,
region, widescreen/60 fps patches and known issues. Users get fixes without
hunting through forums, and the Activity page can show exactly what was applied.

**Work.**

1. [x] Define a versioned manifest format with title ID, certificate version,
   patch files, recommended settings, compatibility notes, author and license.
2. [x] Verify a detached signature and SHA-256 for the manifest and every
   patch; reject unsigned or mismatched content and never apply silently.
3. [x] Add a title-page section that lists available patches and recommended
   settings, lets the user enable them per title, and records the result.
4. [x] Keep offline and user-supplied patches first-class; the catalog is an
   optional source, not a replacement.
5. [x] Add tests for a bad signature, a mismatched hash, an unknown title, a
   patch conflict and an offline start.

**Acceptance.** A catalog entry applies through the existing patch engine; a
tampered file is refused; the user can see and undo every applied change.
Effort **M**; risk **medium** because patches write guest memory.

### 8.5 Developer mode with the QEMU gdbstub

**Goal:** debug a running title or homebrew XBE from gdb, Ghidra or IDA.

**Why.** QEMU's gdbstub is already compiled into the core and `-gdb`/`-s`
reach `qemu_init`; the missing part is a supported launch option and a short
workflow. This is a cheap, high-leverage addition for homebrew developers.

**Work.**

1. [x] Add a Developer page and launch options: enable the stub, choose the
   port, start paused and wait for a debugger, and keep the control channel
   usable while the guest is stopped. A **Settings → Developer** tab and the
   headless `--gdb`, `--gdb-port`, `--gdb-wait` and `--gdb-remote` options are
   in; the shell control channel is independent of the guest CPU.
2. [x] Add an XBE symbol loader for homebrew builds and document the gdb,
   Ghidra and IDA commands, including the address layout. The Developer page
   picks an XBE and a symbol file and generates `add-symbol-file` at the
   executable section's absolute runtime address; the docs cover gdb, Ghidra
   and IDA.
3. [x] Show the stub address, connection state and a copyable command in the
   shell; never expose the stub on a non-loopback interface by default. The
   address, listening/attached probe and copy command are in.
4. [x] Cover start-paused, attach, detach, resume, save state while stopped and
   shutdown with a debugger attached. Headless attach, reset-vector breakpoint,
   SIGTRAP, detach and resume are validated; a save state requested with the
   guest stopped by `-S` completed, and the core stopped while gdb was attached.
5. [x] Document that the stub is a development tool and is off by default.
   `docs/guides/developer-mode.md` and the wiki page are in.

**Validated (2026-12-08).** A headless 007 run opened
`tcp:127.0.0.1:12345`; gdb read `eip=0xfff0`/`cs=0xf000`, detached, and the
guest resumed to the 20 s capture. A second run set a breakpoint at
`*0xfffffff0`, received SIGTRAP, detached, and completed the 15 s capture. A
third run requested a snapshot while `-S` held the guest stopped; the control
channel accepted it and the core completed it. Powering off returned while gdb
was attached to `tcp:127.0.0.1:12348`; the debugger itself may keep waiting on
the closed remote and can be quit.

**Acceptance.** gdb attaches to a running title, sets a breakpoint, resumes and
detaches without corrupting the session; the shell remains responsive; the stub
is loopback-only unless explicitly overridden. Effort **S-M**; risk **low**.

### 8.6 Memory and cheat workbench

**Goal:** turn the existing RAM access commands into a usable tool.

**Why.** `MEMORY_READ`, `MEMORY_WRITE`, `MEMORY_SIZE` and `MEMORY_HASH` exist,
but there is no viewer or scanner. Users currently need an external trainer.

**Work.**

1. [x] Add a hex viewer with an address jump, range validation and a live
   refresh that respects the 1 MiB transfer limit. The **Memory and cheats**
   page shows 256-byte pages, validates addresses against the core-reported RAM
   size, and clips every read/write chunk to 1 MiB.
2. [x] Add first/next value scans (exact and changed) over RAM using chunked
   reads and the polling hash; show candidate addresses and let the user keep a
   watch list. Scans cover 1/2/4-byte values, hash candidate chunks before next
   scans, cap candidates at 4,096 and watch entries at 64.
3. [x] Add freeze toggles and per-title cheat files. Polling writes are the
   first version and remain the implementation because the channel cost is
   bounded by the 64-entry watch limit; no core-side freeze list is needed.
   Cheat files live under `cheats/<TITLEID>.json`.
4. [x] Reuse the patch catalog UI for discovery and the patch engine format for
   import/export where possible. The game information panel lists saved cheats
   with **Open workbench**, and cheat files reuse the patch JSON shape for
   import/export and one-shot patch use.
5. [x] Warn before writes, never target MMIO, and cover a bad address, a large
   scan, a freeze across a save-state load and shutdown. Writes confirm first;
   core range checks exclude MMIO; tests cover bad addresses and core refusals,
   a capped multi-MiB scan, freeze reapply after save-state load, and stop/shutdown.

**Validated (2026-12-19).** `scripts/memory-abi-check.ps1` booted the core,
read/wrote/restored high RAM, observed the polling hash change and refused an
out-of-range request (`out_of_range_ok=False`). The frontend memory tests cover
the hex viewer jump and range checks, 1 MiB chunking, exact/changed scans over
multi-chunk RAM with hash skipping and the 4,096 cap, watch/freeze toggles,
confirmation and core refusal, patch-format import/export and compatibility,
save-state reapply and power-off/shutdown polling stops.

**Acceptance.** A user finds a value, freezes it and unfreezes it without an
external tool; a save-state load clears or reapplies freezes predictably; an
invalid address is refused by the core. Effort **M**; risk **medium** because
guest memory writes can crash a title.

### 8.7 TAS studio

**Goal:** make input recording and replay a complete authoring workflow.

**Why.** `.xgin` recording/replay, virtual-time alignment, pause and frame step
already exist. The missing piece is a timeline and rerecording loop.

**Work.**

1. [x] Add a timeline with markers, frame counts and input lanes for the four
   pads; allow scrub, pause and frame advance from the shell.
2. [x] Add rerecord from a save state, insert/delete input and export a segment.
3. [x] Add an input display. If it is drawn over the picture it must be a
   core-drawn overlay, not a shell layer.
4. [x] Verify determinism by replaying a `.xgin` against the matching state and
   comparing a memory hash and a core frame hash.
5. [x] Cover a rerecord cycle, a mismatched state, a truncated movie and a
   movie recorded on another core build.

**Acceptance.** A user records, rerecords a segment and replays it
deterministically; the matching state is enforced; the shell never receives a
frame. Effort **M-L**; risk **medium**.

### 8.8 Cloud save sync

**Deferred by product decision** (2026-12-19).

**Goal:** keep memory cards, save states and settings in sync across hosts.

**Why.** The separate-process model already has clean file boundaries for
cards, states and settings; syncing them is a shell service.

**Work.**

1. [ ] Add an opt-in WebDAV/S3 target with credential storage in the OS secret
   store, not `settings.json`.
2. [ ] Sync memory-card images, save-state files and settings with a versioned
   manifest, checksums and an explicit conflict policy (newest, ask, or keep
   both).
3. [ ] Encrypt state and card payloads before upload and never sync firmware,
   BIOS, EEPROM or game images.
4. [ ] Add a dry-run, a restore point and a clear status/error surface.
5. [ ] Cover a conflict, a partial upload, a revoked credential and an offline
   start.

**Acceptance.** Two hosts share a card and a save state without silent
overwrites; a failed sync leaves the local file untouched; credentials never
appear in logs or settings. Effort **M**; risk **medium** because of privacy
and conflict handling.

### 8.9 Couch and controller navigation

**Goal:** make the shell usable from a pad, not only a keyboard and mouse.

**Why.** The game runs in its own window, so a player on a couch or handheld
still needs to browse the library. There is no gamepad navigation today.

**Status:** shell focus navigation, the couch big-picture layout, the handheld
preset, tests and documentation are in. Item 4 remains open until the AppImage
is exercised on Steam Deck hardware under gamescope (the preset and manual
checklist are ready).

**Work.**

1. [x] Add focus navigation and activation for the Library, Settings and
   dialogs, with a visible focus ring and a back action. `ShellPadNavigation`
   maps player 1's D-pad/left stick, A, B/Back, Y, LB/RB, Start and the
   Back+Start shell chord; `ShellPadFocus` drives Avalonia focus, list/card
   selection, sliders, drop-downs, switches and dialog cancel buttons while
   consuming shell controls only while the shell window owns the pad.
2. [x] Add a big-picture layout with large cards, cover art and a short action
   menu. `CouchLayout` keeps the Library in large cover cards, hides the dense
   filter/curation chrome and shows the short **Actions** menu (launch/resume,
   pause/resume, stop, return to game, game info, settings and standard layout).
3. [x] Add a handheld preset that selects fullscreen, a sane resolution scale,
   controller mapping and the couch layout. `HandheldPreset.Apply` and
   **Settings › Appearance › Apply handheld preset** select fullscreen game
   starts (exclusive off), 2x internal resolution, a 1280x800 startup window,
   the standard Xbox controller map with default stick options and the couch
   layout while preserving keyboard bindings and unrelated settings.
4. [ ] Validate on the Steam Deck AppImage with gamescope, suspend/resume, an
   audio-device change and a gamepad reconnect.
5. [x] Document the shortcuts and the handheld preset in
   `docs/reference/shortcuts.md`, `docs/guides/input.md`,
   `docs/guides/library.md`, `docs/guides/settings.md`,
   `docs/guides/playing-games.md`, `docs/guides/accessibility.md` and the
   matching wiki pages.

**Acceptance.** A pad alone can launch, pause, stop and navigate back to the
library; keyboard and mouse behavior is unchanged. Effort **M**; risk **low**.

### 8.10 Core-side remote play (research)

**Deferred by product decision** (2026-12-19).

**Goal:** play the emulated console from another device without routing a
frame through the shell.

**Why.** The core already owns, composes and encodes its picture for recording.
A network sink can reuse that path and keep the pixel rule intact.

**Work.**

1. [ ] Define a transport (local HTTP/WebRTC first) and an authenticated input
   backchannel; reuse the H.264 encoder and capture ring.
2. [ ] Encode from the core's composed picture, tone-map HDR to SDR and keep
   audio in sync.
3. [ ] Add a minimal browser/client view, a latency/bitrate control and a
   visible session indicator.
4. [ ] Make it opt-in, loopback-only by default, with a token and a clear
   privacy note.
5. [ ] Measure end-to-end latency, encode cost and behavior on a lost client.
6. [ ] Do not route frames through Avalonia, and do not add a second emulator
   host.

**Acceptance.** A remote client sees and controls a running title at an agreed
latency without a shell frame path; closing the client does not disturb the
local session. Effort **L-XL**; risk **high** because of media, transport and
security work.

### 8.11 Deliberately not added

- **RetroAchievements** - RA does not support original Xbox today; its only
  Xbox core is listed as unsupported/alpha, so there are no sets to integrate.
  Revisit if RA adds Xbox support. A local watch/achievement engine is possible
  but is a content project, not an emulator feature.
- **Texture packs, core-native Chihiro GD-ROM** - already
  tracked in §3.7 and §5.3-§5.4.
- **A new core-accuracy feature** - §5.4 remains first: the remaining Chihiro
  audio effect coverage is the core-accuracy work.

### 8.12 RPCS3 0.0.44 product and UX backlog

Sections 2-7 cover the core and hosting. This section records the product and
UX comparison against RPCS3 0.0.44. The renderer-side comparison is already in
§5.5; do not duplicate it. Inside this subsection, `[x]` means the item is
already tracked or shipped elsewhere in this plan; it does not mean the work is
complete. The owning section has the real status. The unchecked items are the
new work.

**Already covered, do not rebuild**

- [x] Renderer engineering review and the PS3-specific do-not-port list - §5.5.
- [x] Texture packs - §5.3 and §5.6.
- [x] HDD manager - §8.2.
- [x] Signed patch and recommended-settings catalog - §8.4.
- [x] Memory/cheat workbench (hex viewer, value scans, freezes, watch list) -
      §8.6.
- [x] Couch and controller navigation (big-picture layout, focus navigation,
      handheld preset) - §8.9.
- [x] Developer mode and the QEMU gdbstub - §8.5.
- [x] Session snapshot safety and resume sidecar - §6.1.

**Order.** 8.12.1-8.12.3 are shipped. The compatibility work in §4.2 and §7
Phase 8 remains first; 8.12.4-8.12.7 follow as capacity allows. The existing
8.1-8.9 candidates keep their own priority.

#### 8.12.1 Library management pack (first)

- [x] Add a versioned library-state schema for collections, notes,
      hidden/completed/broken flags, custom titles and custom cover mappings;
      decide `settings.json` versus `library-state.json`, add migration and a
      corrupt-file fallback.
- [x] Add a context menu to the grid and list rows: Launch/Resume, Set cover,
      Rename, Notes, Hide, Open folder, Copy title ID, Copy path, Reset play
      time, Per-title settings, Save states, Manage patches and Clear shader
      cache.
- [x] Add the menu-opening handler that selects the clicked card and keeps
      keyboard invocation (`Shift+F10` or the Menu key).
- [x] Add a game info panel/dialog with title, path, format, size, disc count,
      title ID, XBE version, region, publisher, developer, genre, year, players,
      play time, last played, notes, cover provenance and render-test state.
- [x] Add custom cover import/remove; copy into the covers folder as
      `<titleId>.png` or a documented namespace; never modify the game image.
- [x] Add user collections: create, rename, delete, reorder, add/remove game,
      collection filter and an uncategorized view.
- [x] Add hidden/completed/broken flags with filters and a **Show hidden**
      option.
- [x] Add per-game notes and a custom display title with reset actions.
- [x] Add multi-select and batch actions: add to collection, hide, reset play
      time, clear shader cache, copy title IDs.
- [x] Expand filters/sorts: format, region, collection, hidden/completed, last
      played, date added and size.
- [x] Add **Create desktop shortcut** and **Create Start-menu shortcut** using
      the existing CLI launch arguments; quote paths and verify spaces,
      non-ASCII and `--fullscreen`.
- [x] Add a render-test badge from `docs/compatibility.json` or a hosted
      equivalent, with a hover screenshot and an explicit "render smoke test,
      not playability" label.
- [x] Add keyboard focus/navigation polish: `Enter` launches, arrows move,
      `Home`/`End`, visible focus rings and accessible names for icon buttons.
- [x] Add optional lazy hover previews (render-test screenshot or a custom
      image) with a disable switch.
- [x] Add tests for state migration, missing games, custom covers, collection
      rename/delete, filters, shortcut quoting, render-data matching and
      keyboard navigation.
- [x] Update `docs/guides/library.md`, `docs/reference/shortcuts.md`,
      `docs/reference/data-folders.md`, `docs/guides/accessibility.md` and the
      matching wiki pages.

**Files.** `Views/LibraryView.axaml`, `Views/LibraryView.axaml.cs`,
`ViewModels/LibraryViewModel.cs`, `ViewModels/GameListItem.cs`,
`ViewModels/LibraryQuery.cs`, `ViewModels/LibraryKeyboard.cs`,
`Models/LibraryState.cs`, `Models/RenderTestResult.cs`,
`Models/EmulatorSettings.cs`, `Services/GameLibraryService.cs`,
`Services/LibraryStateStore.cs`, `Services/CustomCoverStore.cs`,
`Services/RenderTestCatalog.cs`, `Services/ShortcutService.cs`,
`Services/LibraryCache.cs`, `Services/CoverArtCache.cs`,
`Services/FolderLauncher.cs`, `Views/GameInfoWindow.axaml`,
`Views/TextPromptWindow.axaml`, `Views/ConfirmWindow.axaml`

**Done when.** A user can curate and inspect the library without launching a game
or touching the image, and all state survives a restart.

#### 8.12.2 State and patch management

- [x] Decide the slot model: keep `xgrid-slot-1..4` as the global default and add
      per-title slots, or migrate; document backward compatibility. Per-title
      slots are `xgrid-slot-<TITLEID>-1..4`; the legacy global names remain
      loadable.
- [x] Add a versioned `xemu/xgrid-slots.json` sidecar: snapshot name, title ID,
      title, store fingerprint, core version/build, saved time, preview path and
      user label.
- [x] Validate a load against the sidecar and explain a title/store/core mismatch
      instead of silently loading.
- [x] Capture a small preview through the core screenshot path on save; store it
      under a documented folder with bounded size and cleanup.
- [x] Add a Save-state manager page/dialog: game list, state list, date, size,
      preview, load/delete/save/open folder/rename label. The Save states page
      reads the VM-state size through a new `SNAPSHOT SIZE` command.
- [x] Show the automatic session state separately and read-only.
- [x] Add **Boot with last save state** and **Choose save state** to the library
      context menu.
- [x] Add a snapshot metadata command only if the sidecar cannot answer; keep the
      existing refresh/count/name commands working. `SNAPSHOT SIZE <index>`
      reports the VM-state size; names, status, count and error are unchanged.
- [x] Add tests for save/load/delete, corruption, mismatch, preview cleanup and
      boot-with-state.
- [x] Update `docs/guides/save-states.md`, `docs/reference/configuration.md` and
      the wiki.
- [x] Extend the local patch JSON with optional `enabled`, `author`,
      `description`, `notes` and `order`, keeping existing files compatible.
- [x] Add a local patch manager page/dialog: list the user's patches for the
      selected title, show file/version/author/description/write count, toggle
      each one, apply now and show the last result in Activity.
- [x] Detect duplicate names, identical write sets and overlapping address
      ranges with different bytes; explain the conflict instead of choosing a
      winner.
- [x] Keep the global **Apply patches** switch and explain how it relates to
      per-patch toggles. The switch gates automatic launch application; Apply
      now is explicit and still works when it is off.
- [x] Add tests for toggle persistence, apply order, conflicts, malformed files
      and a patch edited after it was disabled.
- [x] Update `docs/guides/patches.md` and Settings > Titles.

**Files.** `Services/SaveStateRunner.cs`, new
`Services/SaveStateMetadataStore.cs`, `Services/SessionStateMetadata.cs`,
`Services/SessionStateStore.cs`, `Views/GameView.axaml`, a new manager
view/view model, `Services/Patches/TitlePatch.cs`,
`Services/Patches/TitlePatchStore.cs`, `ViewModels/MainWindowViewModel.cs`, a
new patch manager view/view model, and
`core/xgrid-core/protocol/xgrid-protocol.h` only if needed.

**Done when.** States are discoverable, previewed and matched to a title, and a
single local patch can be toggled without editing or renaming files.

#### 8.12.3 Per-game tuning

- [x] Expand `TitleOverride` from the four current fields to a nullable delta
      over global settings; keep the old fields as shortcuts and migrate.
- [x] Add per-field inherit/override/reset, validation against the selected core
      and an effective-settings summary.
- [x] Add **Compare with global**, **Reset all overrides** and **Copy effective
      settings**.
- [x] Add per-title input profiles: bindings, dead zones, trigger threshold,
      inversion, swap and player-to-port assignment.
- [x] Add an input test/visualizer panel: buttons, sticks, triggers, rumble,
      active slot and backend.
- [x] Add tests for migration, inheritance, invalid values, profile switch and
      input display.
- [x] Update Settings > Titles/Input docs and the wiki.

**Files.** `Models/TitleOverride.cs`, new `Models/TitleGraphicsOverride.cs`,
`Models/TitleOverrideDescription.cs`, `Models/InputPreview.cs`,
`Models/InputTestSnapshot.cs`, `Models/InputSettings.cs`,
`ViewModels/SettingsViewModel.cs`, new `ViewModels/TitleFieldRow.cs`,
`ViewModels/TitleInputEditorViewModel.cs`, `ViewModels/TitleTuningViewModel.cs`,
`ViewModels/InputTestViewModel.cs`, `Views/SettingsView.axaml`,
new `Views/TitleTuningWindow.axaml`, `Services/InputMapping.cs`,
`ViewModels/MainWindowViewModel.cs`

**Done when.** A title can carry its own renderer/AV/input profile without
changing global settings, and the effective config is explainable.

#### 8.12.4 Comfort and integrations

- [x] Add **Pause when minimized** and **Pause when neither the shell nor the
      game window is focused**; add a core focus event or a Windows
      foreground-window probe for the second option. Core events 15-17 report
      game-window focus/minimize and forwarded shell shortcuts; the shell
      applies a one-shot 750 ms grace latch and pauses automatically with a
      manual resume.
- [x] Add a configurable shortcut map, Settings > Shortcuts with capture,
      conflict detection and reset, and core-window forwarding for
      `F6`/`F7`/`F9`/`P`/`F10`.
- [x] Add an optional tray icon with Show/Pause/Power off/Quit and
      close/minimize-to-tray.
- [x] Add opt-in Discord Rich Presence showing title, title ID, elapsed time and
      pause state; never show paths and do not add a native dependency.
- [x] Add an optional Steam shortcut writer with a `shortcuts.vdf` backup,
      Steam-running refusal and a manual copy-launch-command fallback.
- [x] Add a light/system theme and a UI scale option; audit contrast and focus
      rings.
- [x] Add tests for focus transitions, shortcut conflicts, tray lifecycle,
      Discord payloads and theme resource switching.
- [x] Update Settings, shortcuts, privacy, troubleshooting and accessibility
      docs.

**Files.** `Views/MainWindow.axaml`, `Views/MainWindow.axaml.cs`,
`ViewModels/MainWindowViewModel.cs`, `Models/EmulatorSettings.cs`,
`Styles/Theme.axaml`, new `Services/DiscordPresence.cs`, and `core/ui/xemu.c`
plus the protocol only for focus/key forwarding.

**Done when.** The shell behaves well on a couch, a second monitor and a
desktop, and every integration is optional.

#### 8.12.5 Diagnostics refinements

- [x] Add frametime and FPS graphs to the core-drawn overlay; keep it in
      `core/ui/xemu-overlay.cc`, never in Avalonia. The panel keeps 120-sample
      histories: guest frame time with a 16.7 ms guide and presented frame rate.
- [x] Add overlay position (corner/margins), scale, opacity, detail level and
      update interval; add core settings and live commands. Settings are
      `present.overlay-*`, environment keys `XGRID_OVERLAY_*`, and the
      `DISPLAY OVERLAY-POSITION|SCALE|OPACITY|DETAIL|INTERVAL|MARGIN` command.
- [x] Add host CPU/thread load to Activity and one compact line to the overlay.
      The shell samples whole-host and shell-process CPU, threads and working
      set once a second; the core samples its own process for the panel.
- [x] Add a per-title shader cache panel: size, file count, last used and clear
      this title; keep the global budget/trim. It lives in Game info.
- [x] Add Activity severity/category filters, open log folder, copy selected and
      export diagnostics.
- [x] Add string/UTF-16LE search to the §8.6 workbench. Value scans and
      watch-list persistence shipped with §8.6; string search adds UTF-8 and
      UTF-16LE modes, chunk-overlap-safe matching, next exact/changed filters,
      quoted string candidates and non-watchable string rows.
- [x] Add tests for graph buffers, settings ranges, cache enumeration/deletion,
      filters and host-load formatting. Memory-search tests ship with §8.6 and
      string/UTF-16LE codec, scanner and workbench tests ship with this item.
- [x] Update display/performance/diagnostics/developer docs.

**Files.** `core/ui/xemu-overlay.cc`,
`core/xgrid-core/diagnostics/xgrid-graphs.c`,
`core/xgrid-core/diagnostics/xgrid-host-usage.c`,
`core/xgrid-core/settings/xgrid-settings.c`,
`core/xgrid-core/protocol/xgrid-protocol.h`,
`src/XGrid.Core.Xemu/ExtendedCoreStatistics.cs`,
`ViewModels/SettingsViewModel.cs`, `Views/LogsView.axaml`,
`Services/ShaderCacheMaintenance.cs`

**Done when.** A performance problem and a bad cache are visible without
external tools. The overlay, Activity and memory workbench paths are complete,
including value and string/UTF-16LE searches, watch lists and freeze cheats.

#### 8.12.6 Performance candidates (measure first)

- [x] Add an **Auto** frame limit that resolves to the active display refresh and
      re-resolves on display/fullscreen changes. `-1`/`auto` resolves to the
      nearest whole Hz (1..1000), stays unlimited while refresh is unknown,
      works through `DISPLAY FPS`, `present.fps-limit` and `XGRID_FPS_LIMIT`,
      and reports the configured and effective limits in `STATS` layout 9.
- [x] Measure compressed-media FMV/streaming and add a small multi-hunk decoded
      cache plus optional sequential read-ahead for CHD/CCI/ZAR; keep seeks
      correct. `block/xgrid-decode-cache` keeps up to eight decoded blocks inside
      a 2 MiB budget with LRU eviction and sequential prefetch (default 2,
      `XGRID_MEDIA_READAHEAD=0..4`); CHD, CCI and ZAR decode through it while
      random seeks always decode the requested block. Core2 maps the same
      shell level to xbased's disc cache through `--media-readahead 0..4`
      (0 off, 1-4 an 8/16/24/32 MiB ahead window, default 2 = 16 MiB, manifest
      `media-readahead`, patch 0027). On Windows x64 with
      `Smashing Drive (USA).chd`, 600 guest frames and the same host/renderer:
      p99 guest frame time 54.07 -> 48.47 ms (-10.4%), 1% low 18 -> 21 fps
      (+16.7%), p50 16.64 -> 16.67 ms, first frame 0.90 -> 0.76 s.
- [x] Expose shader/pipeline cache hits, misses, compile ms and evictions in
      Activity and the per-title panel; add warm-up only if the data justifies
      it. GL/Vulkan shader-binding and Vulkan pipeline counters saturate at the
      32-bit wire limit; Activity and Game info's **This session** line show
      hits, misses, last compile time and LRU evictions. Later sessions reuse
      the disk cache, so no warm-up step is added.
- [x] Measure slot/session save latency and add a progress/pending state;
      consider async snapshot writing only if the pause is material. Measured
      on Windows x64 with the 64 MB test ISO and a local qcow2 HDD: steady slot
      and session saves 0.17-0.64 s, first cold slot save 2.34 s. The shell now
      shows an indeterminate pending state with elapsed seconds in the status
      bar and Save states page and disables Save buttons while an operation is
      in flight. Async snapshot writing is not adopted because a consistent
      snapshot requires stopping the VM and running on the core main loop; the
      pending state covers the pause.
- [x] Make the library scan publish results incrementally and support
      cancel/progress. `GameLibraryService.Scan` accepts progress and
      cancellation, publishes sorted partial snapshots, and the Library shows
      file/folder progress with **Cancel scan** while keeping matches found so
      far; a cached page stays visible until completion.
- [x] Surface audio buffer/underrun diagnostics in Activity; add a buffer
      preference only if the backend supports it. Activity shows WASAPI mode,
      frequency, buffer frames/duration, engine period, queued frames and
      atomic underrun counts; the existing 10/20/50 ms shared-mode latency
      preference already covers the backend choice.
- [x] Add tests for frame-limit resolution, media cache behavior, counter
      overflow, scan cancellation and audio counters. Frame-limit resolution,
      counter overflow/saturation, incremental scan progress/cancellation,
      audio/per-title counter tests, string codec/scanner tests, native
      decode-cache tests and pending save-state progress tests ship.
- [x] Update performance, media, audio and save-state docs. Display, performance,
      media, audio, library, settings, diagnostics, save-state, configuration,
      architecture, core and upstream-difference docs/wiki are updated.

**Files.** `Models/GraphicsSettings.cs`/`EmulatorSettings.cs`,
`core/xgrid-core/block/xgrid-decode-cache.c`, `xgridchd.c`, `xgridcci.c`,
`xgridzar.c`, `xgrid-zar-image.c`,
`core/hw/xbox/nv2a/pgraph/gl/shaders.c`,
`core/xgrid-core/display/xgrid-display.c`,
`Services/ShaderCacheMaintenance.cs`, `Services/GameLibraryService.cs`,
`Services/SaveStateRunner.cs`, `ViewModels/SaveStatesViewModel.cs`

**Done when.** Each change has before/after numbers on the same host, title and
renderer.

#### 8.12.7 Research and later

- [x] Local Xbox achievement viewer: research the E:\UDATA/TDATA format, keep it
      read-only, no Xbox Live/account integration, and use synthetic tests.
      **No-go for a viewer:** the original Xbox has no platform achievement
      store or manager (achievements began with Xbox 360). `E:\UDATA`/`TDATA`
      hold per-title save/content folders, `TitleMeta.xbx`/`SaveMeta.xbx`
      metadata, `TitleImage.xbx`/`SaveImage.xbx` icons and opaque
      title-specific saves (sometimes under TDATA). There is no standard
      achievement list/progress record to display, title-specific save parsing
      is out of scope, and account/Live integration is excluded. The memory
      read/hash workbench stays the tooling path for external achievement
      watchers. Revisit only if a documented stable format and synthetic format
      fixtures exist. Data policy: no real `UDATA`/`TDATA`, saves, memory
      cards, HDD/EEPROM images or account data in git or tests; any future
      prototype is read-only and fixture-tested with synthetic bytes in temp
      folders, with no network or account calls.
- [x] Frame capture / RenderDoc integration at the renderer boundary, off by
      default. **Go (opt-in only):** `CONFIG_RENDERDOC` is enabled in the
      native build scripts; `xgrid-renderdoc.c` owns the off-by-default
      `XGRID_RENDERDOC_FRAMES` (0 default, 1..300) and
      `XGRID_RENDERDOC_DELAY_FRAMES` (0..1000000) schedule, and GL/Vulkan call
      one shared hook at the NV2A flip boundary. Without the variable the core
      does not load RenderDoc and the hook is inert; with it, RenderDoc target
      control gets a finite one-shot capture and an external capture is never
      ended by XGrid. The shell never loads RenderDoc or receives pixels.
      Tests/data policy: native `test-xgrid-renderdoc` covers parsing, delay,
      finite capture and external-capture safety without RenderDoc installed;
      `.rdc` captures are local debug artifacts, never committed or uploaded.
- [x] Localization audit for the new library/couch/settings strings; add locales
      only with a maintenance plan. **No-go for new locales now:** the nine
      existing catalogs stay maintained while post-0.7.0 keys are translated in
      batches; a new language requires a named owner/reviewer, full reviewed
      catalog, placeholder parity and an empty/technical-only fallback baseline.
      Data policy: `scripts/localization-audit.py` plus `LocalizationTests`
      enforce key parity, format placeholders, static/literal source coverage,
      no orphan keys and an exact reviewed English-fallback baseline
      (`src/XGrid.Localization/localization-fallback-baseline.json`); 37 stale
      keys were removed and the current 496-519 fallback keys per locale are
      frozen until translations prune them.
- [x] Revisit a signed patch/recommended-settings catalog (§8.4) after the local
      patch manager lands. Shipped as the signed offline catalog with title-page
      enable/undo.
- [x] Revisit library hover previews/video only if navigation stays smooth.
      **Go for static lazy previews, no-go for video:** keep the existing
      render-test screenshot or imported custom-cover preview static; visible
      cards no longer start a preview decode when bindings are evaluated, only
      pointer hover or opening Game info does, and the shared loader decodes
      off the UI thread at a bounded width with one decode per path. Hover
      video/playback would need a new asset source and per-frame shell decode
      work, risks navigation smoothness and conflicts with core picture
      ownership, so none is added. Tests/data policy:
      `LibraryHoverPreviewTests` pin no decode on binding read, one request per
      hover/result and invalidation on cover replacement; preview data stays
      published render-test stills or local user covers, never live core frames
      or bundled game data.

**Done when.** Each research item has a go/no-go note and a test or data policy.

#### 8.12.8 Order summary

1. [x] 8.12.1 library management pack.
2. [x] 8.12.2 state and patch management.
3. [x] 8.12.3 per-game tuning.
4. [x] 8.12.4 comfort and integrations.
5. [x] 8.12.5 diagnostics refinements (overlay, cache panel, Activity filters and
   the §8.6 value plus string/UTF-16LE scan/watch/freeze workbench shipped).
6. [x] 8.12.6 measured performance work (Auto frame limit, incremental library
   scan, cache/audio diagnostics, decoded-media cache/read-ahead, save-state
   pending progress and tests shipped).
7. [x] 8.12.7 research items (localization audit and maintenance policy,
   achievement viewer no-go with data policy, opt-in RenderDoc renderer-boundary
   capture and static-only lazy hover previews shipped).

The library pack is first because it is shell-only, touches no core ABI and is
used every session. State and patch management is second because per-title
states and per-patch toggles are the largest remaining RPCS3 parity gap. The
core program in §3, §5 and §7 keeps its own priority.

### 8.13 Suggested order

The compatibility and confidence work in §4.2 and §7 Phase 8 comes before
these candidates. Developer mode (8.5) is shipped. The cheapest visible
sequence is:

1. [x] Library management pack (8.12.1) - shipped.
2. [x] State and patch management (8.12.2) - per-title states, previews, the
   save-state manager and per-patch toggles.
3. [x] Per-game tuning (8.12.3) - builds on the existing override model.
4. [x] Insignia mode (8.1) - shell/network profile, core NAT DNS override,
   Settings → Network test and Live badge.
5. [x] Patch catalog (8.4) - signed manifest, verified patches and
   recommended settings on the title page with undo.
6. [x] Memory/cheat workbench (8.6) - shipped; shares UI with the catalog.
7. [x] Four-console rooms (8.3) - lobby schema, dialog slots/readiness and
   host-star bridge shipped.
8. HDD manager (8.2) - the largest safety-sensitive shell feature.
9. TAS studio, cloud sync, couch navigation and remote play after those.

## 9. Core2 secondary-core program

Core2 is the **secondary emulation core** in XGrid: the xbased 1.4.10 core under
`core/xbased/` hosted by `core/xgrid2/` as `XGridCore2.exe`. The primary core
remains the xemu-lineage `XGridCore.exe` under `core/xgrid/`; the Avalonia shell
owns the interface and every emulated pixel stays in the core process.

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

### 9.1 Core tree and fallback foundation

- [x] Import xbased 1.4.10 sources at `core/xbased/` with provenance.
- [x] Remove xbased's dashboard, menus, launcher and front-end UI from the
  tracked core tree; keep only the emulation core libraries, core tests, shaders
  and dependency fetcher.
- [x] Move the presentation, vsync and ASLR host pieces Core2 needs into
  `core/xgrid2/` and build `XGridCore2.exe` as a separate program.
- [x] Record the UI-removal edits in `core/xbased-patches/0001-remove-xbased-ui.md`.
- [x] Keep the retained `core/xbased/` sources identical to the
  `References2/xbased-1.4.10` snapshot except for the recorded edits.

### 9.2 Core identity, paths and selection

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
  game-info panel. Entries are added only after verified title checks and never
  override an explicit user or per-title choice. The 2026-12-31 failed-title
  revisit added nine verified Core2-rendering titles to the catalog, and the
  2027-01-01 follow-up added NBA Inside Drive 2004 beta and NFL Fever 2004
  (eleven entries).
- [x] Gate Settings and title-override controls by the selected core's features
  (renderer, audio backend, save states, recording, cheats/mods, network,
  HDR/pacing/overlays and other primary-only controls) instead of showing
  xemu-only options for Core2, and repair unsupported draft values.
- [x] Make renderer choices understand the Core2 manifest (Vulkan-only
  secondary core).
- [x] Make diagnostics, session metadata and logs name the active core and its
  manifest version/build; reject cross-core save-state/session sidecars by core
  id.

### 9.3 Launch contract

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

### 9.4 Control channel and host services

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

### 9.5 Input, presentation and pacing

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

### 9.6 Media, saves and compatibility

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

### 9.7 Shell integration and UX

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

### 9.8 Packaging, licensing and CI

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
- [x] Verify release archives carry corresponding source for Core2 and that no
  firmware/game data is added. `scripts/package-verify.ps1` checks that the
  release commit tracks `core/xbased/` source files, notices and
  `core/xbased-patches/`, and rejects archives with firmware or disc-image
  extensions (including `.bin`, `.chd`, `.iso`, `.xiso`, `.cci`, `.zar` and
  `.qcow2`).

### 9.9 Testing and performance gates

- [x] Failed-title render-gallery revisit: all 21 titles that failed the
  published 1,350-CHD primary-core gallery were retested on the primary
  OpenGL core and Core2 Vulkan with 20s/30s captures, 45s/60s retries and the
  25s/40s/50s/55s/60s extra pass. The primary core renders only Pro Fishing
  Challenge at 45s/60s, as visually corrupt vertical stripes with DSP warnings;
  Core2 renders 9 of the 21 with real title/game frames: GTA San Andreas
  (Europe), GTA San Andreas (Germany Rev 1), Gravity Games Bike, Lara Croft
  Tomb Raider - Legend, Mace Griffin, Marvel vs. Capcom 2, Prince of Persia -
  The Sands of Time, Pro Fishing Challenge and Test Equipment Boot Loader
  Utility. The 12 remaining Core2 failures at that pass were six disc/XBE
  defects (missing or unparsable `default.xbe`), five guest exceptions or
  relaunch failures (Magic demo, Monster Garage, NBA Inside Drive 2004 beta,
  NFL Fever 2004 and Star Wars - The Clone Wars & Tetris Worlds) and Metal Gear
  Solid 2 beta staying black. The 2027-01-01 follow-up in §4.2 fixed NBA, NFL
  and Magic, reclassified Monster and Star Wars, and classified the MGS2 beta's
  Disc 1 image as missing the companion `DISC2_*` data set (retail Substance
  with both sets renders), bringing the pass to 12 of 21 rendering. The shell
  Magic 480p default also makes Magic render on the primary core through XGrid.
  Results and per-title table are in
  `docs/reference/compatibility-matrix.md`; evidence stays in the ignored
  `wt-data/compat-revisit/` tree.
- [x] Add the verified Core2-rendering titles to the recommended-core catalog:
  GTA San Andreas (Europe), GTA San Andreas (Germany Rev 1), Gravity Games Bike,
  Lara Croft Tomb Raider - Legend, Mace Griffin (Europe), Marvel vs. Capcom 2,
  Prince of Persia - The Sands of Time (Europe), Pro Fishing Challenge, Test
  Equipment Boot Loader Utility, NBA Inside Drive 2004 (Beta) and NFL Fever
  2004. `CoreSelectionTests` pins all eleven title IDs and their Core2
  recommendations.
- [ ] Publish a separate Core2 render gallery column; keep the published
  primary-core gallery counts unchanged unless the primary core is rescanned.
- [x] Core2 host unit tests: `XGridCore2HostTests` covers the control
  parser/dispatcher, data-folder layout and paths, snapshot path/list handling,
  XGDI input/mouse/pad mapping, standalone input, media probe/browse, mods,
  cheats, texture-pack gating, console profile/options, presentation filters,
  recording, frame hash and the live disc request slot; `xbdmtest` covers the
  xbdm.dll pool and performance-counter import stubs for development builds;
  `zartest` covers the shared ZArchive reader/wrapper,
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

### 9.10 Milestones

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

## 10. Definition of done

A change is done when:

- it builds with warnings as errors;
- tests cover the new behavior, not only the happy path;
- `dotnet format --verify-no-changes` is clean;
- the native core still builds on Windows and Linux without a new first-party
  warning;
- native changes pass the ASan/UBSan gate and the scoped TSan gate where the
  change touches shared state;
- C/C++ CodeQL is clean for the first-party paths the change touches;
- performance is measured before and after, and the change does not materially
  regress frame time, 1% low, first-frame time, capture or input latency; a
  baseline refresh has a reviewed measurement;
- a rendering-affecting core change is checked against the 19 known baseline
  render outliers (26 in the full gallery), the 21-title failed-title revisit
  set on both cores, and, for release changes, the full 1057-title gallery diff;
- the ABI, manifest or schema baselines are updated in the same change;
- the separate-process control channel covers any new host operation;
- `docs/` and `wiki/` describe the behavior;
- upstream edits have a patch record in `core/xemu-patches/`;
- data-format changes include backup and recovery coverage;
- the package gate passes for release-affecting changes;
- `scripts/git-audit.ps1` prints `CLEAN` and the change is pushed to `origin`.

## 11. Non-goals

- Re-implementing the emulator in the shell.
- A user interface in the core.
- A Direct3D backend (removed; Vulkan covers Windows).
- A second command implementation per transport.
- A per-frame picture path through the shell, a `WriteableBitmap`/`Image` frame
  canvas or a shell frame sink.
- Child-window embedding or the D3D11 bridge.
- Treating the managed validation oracle as the product path.
- Shipping firmware, BIOS images, EEPROMs, HDD images or game data.
- Silent or unsigned update installation; the update action downloads, verifies
  and opens the installer.
- In-process DLL hosting as a product path (retired in §3.1).
- Frame generation or AI upscaling that changes guest timing or invents frames.
- A second modern GPU backend (D3D12) alongside Vulkan.

## 12. References

- `docs/index.md` - user documentation home.
- `docs/compatibility.html` - published render gallery and its
  `compatibility.json` data; `scripts/compat-scan.ps1` is the resumable scan
  and page writer.
- `docs/reference/architecture.md` - shell/core split.
- `docs/development/building.md` - toolchain.
- `docs/development/quality-gates.md` - checks.
- `docs/development/core.md` - native core map and ABI.
- `docs/development/threading.md` - thread contract.
- `docs/development/xemu-upgrade.md` - selective upstream port.
- `docs/guides/recording.md` - recording behavior.
- `docs/legal/` - licensing and provenance.
- `wiki/` - wiki-ready pages.
- `References2/xemu-0.8.139` - read-only pristine baseline.
- `core/xemu-patches/` - upstream edit record for the primary core.
- `core/xbased-patches/` - upstream edit record for Core2.
- `scripts/xemu-owned-paths.txt` - XGrid-owned native paths.

Historical session logs and wave notes are intentionally not part of the
product documentation.
