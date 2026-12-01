# XGrid implementation plan

XGrid is the **Avalonia shell + native xemu 0.8.139 core**. This file is the
current product roadmap; user documentation lives in `docs/`.

## 1. Shipped

### Application

- [x] Avalonia desktop shell: Home, Library, Settings, Activity, About.
- [x] Dark theme with accent palettes.
- [x] Menu, toolbar, log dock, status bar and toast messages.
- [x] Library scan of ISO/CHD/ZAR/XBE with title parsing and launch.
- [x] Settings tabs: System, Graphics, Audio, Input, Titles, Library, Appearance.
- [x] Keyboard and XInput bindings with capture, dead zones and trigger threshold.
- [x] Per-title overrides (memory, renderer, texture filtering, presentation filter) keyed by title ID or path.
- [x] Pause, resume and single-frame stepping.
- [x] 4x fast-forward toggled with Space.
- [x] Fullscreen Esc pauses a running game, then closes the shell on the next press.
- [x] Command-line launch switches: `--autostart`, `-fullscreen`/`--fullscreen`/`-f`.
- [x] Disc swap and eject through the in-process ABI.
- [x] Screenshot strip in the Library.
- [x] Local cover art from the user covers folder, keyed by title ID or title.
- [x] First-run wizard with a shortcut sheet.
- [x] Controller assignment for players 1–4, with all four pad records published to the core.
- [x] Canvas-only screenshots (F8/Shot); whole-window fallback only when no console is running.
- [x] Power, stop, fullscreen, disc-open and settings shortcuts.
- [x] Command-line settings overrides and headless runs with console and JSON
      reports for automation and benchmarks.
- [x] Multiple library roots, a recently played list and `--benchmark` runs.
- [x] Frame-rate overlay with present rate and average frame time.
- [x] In-process core window embedding, so native presentation never opens a second top-level window.
- [x] Tooltips on every interactive control in every window and page.
- [x] Serilog rolling logs, warning/error bug reports with environment and
      exception details, startup usage statistics and a GitHub update check.
- [x] Donationware banner with email-based donation verification; it hides only
      after the service confirms a donation.
- [x] Multi-page documentation for donations, accessibility, privacy, service
      endpoints, testing and code inspection, mirrored in `wiki/`.
- [x] XML documentation required for every public type and member.
- [x] `Async` suffix on asynchronous methods.

### Core integration

- [x] Core built from the tracked `xemu/` tree.
- [x] In-process hosting by default; separate-process fallback.
- [x] Shell frame sink and shell pad input sink.
- [x] Generated `xemu.toml` per launch.
- [x] Firmware, storage, RAM, AV pack, renderer, scale, filtering, aspect, audio
      and DSP settings.
- [x] Four save-state slots through the in-process ABI.
- [x] Renderer capability manifest (`xgrid-core.json`).
- [x] Implement Direct-X rendering (Direct3D 11 preview; parity and
      performance tracked in `ImplementDirectX.md`).
- [x] Review and test all graphic filters.


### Media and packaging

- [x] ISO/XISO, compressed CHD and entry-form ZAR discs.
- [x] XDVDFS synthesis for file-tree ZArchive discs.
- [x] Entry-form ZArchive creation documented and covered by directory tests.
- [x] `win-x64` frontend archive carries the core under `core/xemu/`.
- [x] Package gate: licenses, archive contents, checksums, manifest, CLI smoke,
      verified for all four release RIDs.
- [x] Unsigned archives with documented SmartScreen/Gatekeeper behavior.
- [x] Dependency license texts in `licenses/`, required by the package gate.
- [x] ABI, version and upstream-commit baseline check for each core rebase.
- [x] GPL-2.0-or-later license set, third-party notices, source availability.

## 2. Next

### Release engineering

0.3.0 shipped the single frontend + CLI + core bundle on five RIDs, the
per-user Windows installers and the Apple Silicon DMG. The release workflow now
consumes native media artifacts instead of publishing shell-only archives. The
remaining release work is:

- [x] Align `release.yml` with `scripts/package.ps1`: package the real bundles,
      run `package-verify.ps1`, and smoke-test the x64/ARM64 installers, both
      AppImages and the DMG on native runners.
- [ ] Add the native media producer: a workflow (or per-host artifact-upload
      jobs) that builds and uploads `xgrid-cores`, `xgrid-appimages` and
      `xgrid-dmg` for the run IDs the release workflow consumes.
- [ ] Dry-run the release workflow with `publish=false` against 0.3.1 media and
      confirm every smoke job before enabling a published release.
- [ ] Ship 0.3.1 with the false bug-report fix (`630ab1c9`), the compatibility
      matrix, the release-workflow fixes and any installer/DMG follow-ups.
- [ ] Automate the ARM64 installer smoke in the release workflow (hosted
      `windows-11-arm` or a self-hosted ARM runner) and keep the x64 smoke.

### Validation and compatibility

- [x] Record the 0.3.0 boot matrix: ten titles on Windows x64 and Linux x64,
      three titles on Windows ARM64, Linux ARM64 and macOS; input on Windows
      and save states on both Windows architectures.
- [ ] Validate on real Windows ARM64 hardware with a vendor OpenGL 4.x driver.
      The Azure Cobalt test VM required Mesa llvmpipe, so it cannot prove the
      hardware GPU path.
- [ ] Extend the ARM64 and macOS columns to all ten titles.
- [ ] Add in-game scene checks, not only publisher/title frames, for the matrix.
- [ ] Reproduce the Linux x64 matrix on the LAN host when a faster GPU/CPU is
      available; WSL2 with llvmpipe was used for the 0.3.0 pass.

### 0.4.0: single-window platforms

The next product milestone is native presentation embedding on the
separate-process hosts. See `docs/development/platform-embedding.md`.

- [ ] macOS: attach the core's `NSView` under the Avalonia host.
- [ ] Linux X11: reparent the core window with `XReparentWindow`.
- [ ] Keep Wayland on the separate-window path until a subsurface bridge exists.
- [ ] Verify resize, fullscreen, filters, the FPS overlay, screenshots and input
      on the embedded surface.

### Graphics

The core has OpenGL, Vulkan, Direct3D 11 and NULL render backends plus DXGI
presentation. The native Direct3D 11 NV2A backend is implemented and remains a
preview while parity, performance and packaging work continues; see
`ImplementDirectX.md`.

- [x] Choose Direct3D 11 or 12 and document the choice.
- [x] Share NV2A command decoding between the OpenGL backend and the DirectX backend.
- [x] Translate Xbox vertex and pixel shaders for the chosen DirectX API.
- [x] Add a DirectX texture cache with Xbox tiling and swizzle handling.
- [x] Implement surface/render-target caching and presentation.
- [x] Add the renderer to the capability manifest and Settings choices.
- [ ] Test a retail-title sample against OpenGL for visual and performance parity.
      The boot sequence and Halo main menu have been compared; gameplay and a
      benchmark run are still pending.

### Library

- [x] Optional online cover-art catalog for titles without local covers.
      Local and R2 covers share annotation stripping and Jaro-Winkler
      matching; the catalog is content-addressed and cached under
      `<data>/covers-cache/`.

### Platform

- [x] Standalone core build on Linux from the tracked tree.
- [x] Package a core build in the Linux frontend archive.
- [ ] Native display embedding on Linux/macOS (the 0.4.0 milestone above).
- [ ] Verify save states on non-Windows hosts once the in-process ABI is
      available there.

### Core input and audio

#### Rumble return path for shell pads

The shell publishes pads as `INPUT_DEVICE_XGRID`; `xemu_input_update_rumble()`
only drives an SDL gamepad, so shell-mapped players 1-4 never vibrate. The core
already receives rumble output from XID in `rumble_l`/`rumble_r`; it needs a
return path to the shell.

- [x] Extend `XGDI` to version 3: keep the 32-byte input record and add a
      16-byte output tail per pad (rumble left/right, core sequence, reserved),
      for a 48-byte stride.
- [x] Open the input section read-write in `xgrid-input.c` and add
      `xgrid_input_write_rumble()`; call it from `xemu_input_update_rumble()`
      for `INPUT_DEVICE_XGRID`.
- [x] Have `XemuInputSink` read the output words and apply XInput vibration,
      with a neutral write on pause, stop, rebind and shell exit.
- [x] Bump the layout version and keep a clear failure when a shell and core
      version do not match.
- [x] Add a round-trip test for the layout.
- [ ] Manual test with a title that uses continuous and impulse rumble.

Acceptance: a shell-mapped pad vibrates exactly as an SDL pad does, stops when
the machine pauses or the binding is released, and no SDL-only path regresses.
Likely files: `xemu/xgrid-core/input/xgrid-input.c`,
`xemu/ui/xemu-input.c`, `src/XGrid.Core.Xemu/XemuInputSink.cs`,
`src/XGrid.Input/XInputGamepadReader.cs`, `XemuCoreSession.cs` and the shell
game view loop.

#### WASAPI audio backend

The Windows core currently exposes DirectSound; add WASAPI for lower latency,
shared/exclusive mode and endpoint selection. Keep QEMU's mixer and the null and
WAV sinks unchanged.

- [ ] Add a `wasapi` audio driver under `xemu/audio/` using `IAudioClient` and
      `IAudioRenderClient`, with event-driven shared mode and an optional
      exclusive mode.
- [ ] Register it in `audio/meson.build`, `audio/audio.c`, `qapi/audio.json`,
      the audio driver list, the `-audio-drivers` probe and the shell backend
      list.
- [ ] Support endpoint selection and fall back to the system default when the
      device disappears.
- [ ] Verify headless null, WAV capture and DirectSound remain selectable.
- [ ] Add a latency/underrun check and document the backend.

Acceptance: WASAPI plays the core's mix without underruns on Windows x64 and
ARM64, a selected endpoint survives a normal launch, a missing endpoint falls
back cleanly, and no other backend changes behavior.
Likely files: `xemu/audio/`, `xemu/audio/audio.c`, `xemu/qapi/audio.json`,
`xemu/audio/meson.build`, `src/XGrid.Core.Xemu/AudioBackends.cs`,
`XemuCoreProcess.cs`, the shell audio settings and docs.

## 3. Core enhancement backlog

These are candidate additions to the custom core, ordered by leverage rather
than by release. The two immediate tasks are tracked under
[Core input and audio](#core-input-and-audio); the rest can land independently
of the 0.4.0 platform milestone. Every item keeps the existing rules: emulation
and the picture stay in the core, the shell selects behavior through the ABI,
and upstream edits are recorded in `xemu/xemu-patches/`. Effort is S (days),
M (weeks) or L (months).

### 3.1 Quick wins

- [x] **EEPROM profiles (S-M)** - `sys.eeprom` carries region, language and
      video standard. The core patches the configured EEPROM in place, detects
      the existing key version, re-encrypts the protected block and preserves
      the serial/MAC/keys. The shell resolves **Auto** region from the disc's
      XBE certificate and **Auto** language from the UI locale. The AV pack
      remains `sys.avpack`.
- [x] **Colour and geometry controls (S)** - brightness, contrast, saturation,
      gamma, integer scaling and overscan cropping in the final blit. The core
      applies them after the DAC palette; the shell selects them through the ABI
      or `display.color`/`display.geometry` and never touches a frame.
- [x] **Vulkan cache on disk (S-M)** - serialise `VkPipelineCache` and generated
      shader modules under `xemu/vulkan-cache/`; corrupt files are ignored and
      rebuilt. GL and D3D11 already have on-disk caches.
- [x] **Core statistics ABI (S-M)** — frame count, present time, draw calls,
      VRAM and title ID exposed to the shell; the Activity page shows the live
      counters.

### 3.2 Foundation

- [x] **Guest memory access (M)** - RAM-only physical read/write and a polling
      FNV hash through the in-process ABI; requests run on the core main loop,
      with a 1 MiB transfer limit and range validation. The shell exposes it as
      `ICoreMemory`; a separate-process control channel is still open.
- [x] **Per-title patch engine (M)** - user-supplied JSON patch files matched
      by XBE title ID and optional certificate version; applied once through the
      guest memory ABI after the title starts. In-process hosting is required.
- [x] **Cross-platform control channel (M)** — a token-authenticated loopback
      TCP channel that gives the separate-process core the ABI operations
      (pause/step, speed, snapshots and disc swap) on Windows, Linux and macOS.
      The core writes its bound port to the working directory; the shell's
      `XemuCoreProcess` maps the channel onto `ICorePlayback`,
      `ISaveStateService` and `ICoreDiscs`, closing the documented parity gap.
- [x] **XMU save manager (M)** - attach/detach/list through a queued core ABI,
      live in both hosting modes and persisted through the generated
      `[input.peripherals.*]` configuration. The **Memory cards** page creates
      blank 8 MB FATX cards, lists them per controller slot, and browses,
      imports, exports, organizes, renames and deletes saves with a FATX
      browser. Every edit requires the card to be ejected while the image is
      rewritten. XBLC is the Live Communicator headset, not storage, so it is
      not part of the save manager.

### 3.3 Flagship differentiators

- [x] **Core-side recording and instant replay (M-L)** - the core samples its
      final composed texture and encodes H.264 through x264 into MP4, with an
      MJPEG AVI 1.0 fallback when x264 is unavailable. A memory ring keeps the
      last 30 seconds (up to 120 s or 7,200 frames) of encoded samples for
      `Ctrl+F9`. The shell only chooses paths and options; it never receives
      pixels. Video-only for now; audio muxing remains open.
- [ ] **Texture pack injection (L)** — hash uploaded textures after unswizzle
      and substitute per-title DDS/PNG packs across GL, Vulkan and D3D11.
- [x] **Direct Chihiro GD-ROM launch (M)** — **File → Open Chihiro GD-ROM...**
      accepts a cue/bin set, CHD, ZIP, XBOXOG ISO and FATX `.bin`, converts on
      first launch with the saved MAME key and caches the FATX image.
- [ ] **Core-native Chihiro GD-ROM mount (L)** — boot and decrypt the disc in
      the core instead of preparing a cached netboot image first.
- [x] **Input recording and replay (M)** — the core records the four-pad `XGDI`
      stream with virtual-time offsets and guest frame numbers in `.xgin` files,
      replays those samples through the input path, and exposes start/stop,
      state and error through the in-process ABI. The shell adds Emulation menu
      controls; replay uses the save state taken before the recording. Pairs
      with frame step and is the low-risk alternative to rewind.

### 3.4 Deep work

- [ ] **D3D11 zero-copy presentation (L)** — remove the D3D11-to-GL readback,
      move the presentation filters/HUD to HLSL and make D3D11 release-worthy.
- [ ] **Disc and video accuracy (M-L)** — XDVD security responses, PAL50/video
      timing and the open NV2A edge cases in the upstream watchlist.
- [ ] **APU and Chihiro audio (M-L)** — fix the cyclic voice-list lockup,
      surround hangs and missing Chihiro effects.
- [x] **256 MB guest RAM (S)** - optional experimental `sys.mem_limit` value,
      exposed as **256 MB (experimental)** in the global and per-title settings.
      The core now maps the enum explicitly to 64/128/256 MB (the old
      index-based formula passed 192 MB) and the shell writes, validates and
      tests the extra value. Not part of the default compatibility matrix.
- [ ] **CPU clock control (M)** - optional experimental CPU frequency selection;
      needs a tested timing model before it is offered.
- [ ] **Rewind (L, research)** — frame-accurate rewind over the snapshot store.
      Block-device state is part of the snapshot, so input replay is the first
      step; treat this as a research project, not a quick addition.

### 3.5 Recommended order

1. Finish the shell-pad rumble manual test, then WASAPI (section 2).
2. Build the next flagship feature: texture packs (core video recording with
   MP4 replay, input recording and the control channel are now implemented).
3. Treat D3D11 zero-copy, core-native Chihiro GD-ROM mount and rewind as
   longer projects.

The control channel and memory-unit manager close the separate-process parity
gap; texture packs are the next high-leverage differentiator.

## 5. Non-goals

- Treating the managed validation oracle as the product path.
- Shipping firmware, BIOS images, EEPROMs, HDD images or game data.
- Replacing xemu's device emulation with a new implementation.

## 6. Definition of done

A change is done when:

- it builds with warnings as errors;
- tests cover the new behavior;
- `dotnet format --verify-no-changes` is clean;
- the native core still builds when touched;
- documentation and `wiki/` are updated;
- license/provenance records are updated for ported code;
- the package gate passes for release-affecting changes.

## 7. Documentation

- `docs/index.md` — user documentation home.
- `docs/reference/architecture.md` — architecture.
- `docs/development/building.md` — toolchain.
- `docs/development/quality-gates.md` — checks.
- `docs/legal/` — licensing and provenance.
- `wiki/` — wiki-ready pages.

Historical session logs and wave notes are intentionally not part of the product
documentation.
