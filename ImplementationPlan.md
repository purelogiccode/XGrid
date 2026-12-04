# XGrid implementation plan

XGrid is the **Avalonia shell + native xemu 0.8.139 core**. This file is the
current product roadmap; user documentation lives in `docs/`.

## 1. Shipped

### Application

- [x] Avalonia desktop shell: Game, Library, Settings, Memory cards, Activity
      and About.
- [x] Dark theme with accent palettes.
- [x] Menu, toolbar, log dock, status bar and toast messages.
- [x] Library scan of ISO/CHD/ZAR/XBE with title parsing and launch.
- [x] Settings tabs: System, Graphics, Audio, Input, Titles, Library, Appearance.
- [x] Keyboard and host-pad bindings (XInput on Windows, SDL3 on Linux and
      macOS) with capture, dead zones and trigger threshold.
- [x] Per-title overrides (memory, renderer, texture filtering, presentation filter) keyed by title ID or path.
- [x] Pause, resume and single-frame stepping.
- [x] 4x fast-forward toggled with Space.
- [x] Fullscreen Esc sequence: pause and leave fullscreen, then stop the game
      and show the library, then close the shell.
- [x] Command-line launch switches: `--autostart`, `-fullscreen`/`--fullscreen`/`-f`.
- [x] Disc swap and eject through the in-process ABI and the separate-process
      control channel.
- [x] Dedicated Screenshots page (the Library strip was removed).
- [x] Local cover art from the user covers folder, keyed by title ID or title.
- [x] First-run wizard with a shortcut sheet.
- [x] Controller assignment for players 1–4, with all four pad records published to the core.
- [x] Core-side screenshots (F8/Shot) in both hosting modes; whole-window fallback only when no console is running.
- [x] Power, stop, fullscreen, disc-open and settings shortcuts.
- [x] Command-line settings overrides and headless runs with console and JSON
      reports for automation and benchmarks.
- [x] Multiple library roots, a recently played list and `--benchmark` runs.
- [x] Live statistics on the Activity page and status bar: present rate,
      average frame time, draw calls, VRAM, renderer and audio statistics. The
      core draws no overlay.
- [x] Diagnostics v2: p50/p95/p99/1% low guest frame times, present-late
      counters, NV2A cache/shader counters, a size-negotiated stats ABI, a
      `STATS` control-channel command and headless-report fields.
- [x] Core-driven statistics cadence: `STATS_SUBSCRIBE` selects the tick and
      the shell refreshes the status bar from the event stream instead of a
      fixed UI poll.
- [x] Separate game window for native presentation (RPCS3-style), so the shell
      and the core each own their windows. The earlier embedding path is removed.
- [x] Tooltips on every interactive control in every window and page.
- [x] Serilog rolling logs, warning/error bug reports with environment and
      exception details, startup usage statistics and a GitHub update check.
- [x] Donationware banner with email-based donation verification; it hides only
      after the service confirms a donation.
- [x] Memory cards page for Xbox memory units, including FATX card creation,
      attach/eject, browsing, import/export, folders, rename and delete.
- [x] Multi-page documentation for donations, accessibility, privacy, service
      endpoints, testing and code inspection, mirrored in `wiki/`.
- [x] XML documentation required for every public type and member.
- [x] `Async` suffix on asynchronous methods.

### Core integration

- [x] Core built from the tracked `xemu/` tree.
- [x] In-process hosting by default; separate-process fallback.
- [x] Core-owned frame sink and shell pad input sink.
- [x] Generated `xemu.toml` per launch.
- [x] Firmware, storage, RAM, AV pack, renderer, scale, filtering, aspect, audio
      and DSP settings.
- [x] Four save-state slots through the in-process ABI and the
      separate-process control channel.
- [x] Renderer capability manifest (`xgrid-core.json`).
- [x] Core-side `MEDIA PROBE` and `MEDIA BROWSE` over every disc driver,
      including FATX memory-unit listings. The shell still parses media with
      `XGrid.Xbe`/`XGrid.XboxFs`; that migration is E3 in
      [ModernizeTheCore.md](ModernizeTheCore.md).
- [x] Review and test all graphic filters.


### Media and packaging

- [x] ISO/XISO, compressed CHD and entry-form ZAR discs.
- [x] XDVDFS synthesis for file-tree ZArchive discs.
- [x] Entry-form ZArchive creation documented and covered by directory tests.
- [x] `win-x64` frontend archive carries the core under `core/xgrid/`.
- [x] Package gate: licenses, archive contents, checksums, manifest and CLI
      smoke verified for all five release RIDs (`win-x64`, `win-arm64`,
      `linux-x64`, `linux-arm64`, `osx-arm64`).
- [x] Unsigned archives with documented SmartScreen/Gatekeeper behavior.
- [x] Dependency license texts in `licenses/`, required by the package gate.
- [x] ABI, version and upstream-commit baseline check for each core rebase.
- [x] GPL-2.0-or-later license set, third-party notices, source availability.

## 2. Next

### Release engineering

0.3.0 shipped the single frontend + CLI + core bundle on five RIDs, the
per-user Windows installers and the Apple Silicon DMG. The release workflow now
consumes native media artifacts instead of publishing shell-only archives. The
release work is:

- [x] Align `release.yml` with `scripts/package.ps1`: package the real bundles,
      run `package-verify.ps1`, and smoke-test the x64/ARM64 installers, both
      AppImages and the DMG on native runners.
- [x] Add the native media producer: a workflow (or per-host artifact-upload
      jobs) that builds and uploads `xgrid-cores`, `xgrid-appimages` and
      `xgrid-dmg` for the run IDs the release workflow consumes.
- [x] Add native-core CI jobs for Windows x64 and ARM64: build the tracked
      `xemu/` tree under MSYS2 and run the `-audio-drivers` probe on both. The
      x64 null run follows on the self-hosted GPU host on manual and nightly
      runs; the ARM64 null run stays a release-host check because hosted
      runners have no OpenGL 4.0 context.
- [x] Complete the update flow. `GitHubUpdateChecker` reports that a version
      exists but cannot fetch it; add an explicit Download action that retrieves
      the release asset, verifies the published SHA-256 and opens the installer
      or archive. Never install silently.
- [x] Dry-run the release workflow with `publish=false` against 0.4.0 media and
      confirm every smoke job before enabling a published release.
- [x] Ship 0.4.0 with the false bug-report fix (`630ab1c9`), the compatibility
      matrix, the release-workflow fixes and any installer/DMG follow-ups.
- [x] Automate the ARM64 installer smoke in the release workflow alongside the
      x64 smoke. The `smoke-win-arm64` job runs on `windows-11-arm`.

### Validation and compatibility

- [~] Run the Vulkan presenter under `VK_LAYER_KHRONOS_validation` with
      synchronization validation on a Windows GPU host, then repeat on Linux
      X11/Wayland. The layer is staged and registered on the Windows test host;
      the swapchain path, including the GL-free VGA upload and a windowed 3D
      run, loads it with explicit synchronization validation and reports no
      validation errors. The Linux X11 and Wayland runs now also present a
      windowed 3D frame with zero validation errors; that pass fixed a missing
      `TRANSFER_SRC` usage and unsynchronized queue calls on single-queue
      devices. A headless fixed-scene GL/Vulkan screenshot comparison also
      passes for a tested title on Windows. A CI job and a dedicated
      deterministic scene remain.
- [x] Record the 0.3.0 boot matrix: ten titles on Windows x64 and Linux x64,
      three titles on Windows ARM64, Linux ARM64 and macOS; input on Windows
      and save states on both Windows architectures.
- [ ] Validate on real Windows ARM64 hardware with a vendor OpenGL 4.x driver
      and a working audio endpoint. The Azure Cobalt test VM required Mesa
      llvmpipe, so it cannot prove the hardware GPU path or WASAPI playback.
- [ ] Extend the ARM64 and macOS columns to all ten titles.
- [ ] Add in-game scene checks, not only publisher/title frames, for the matrix.
- [ ] Reproduce the Linux x64 matrix on the LAN host when a faster GPU/CPU is
      available; WSL2 with llvmpipe was used for the 0.3.0 pass.
- [ ] Add a netplay end-to-end check: two shell instances over loopback, the
      lobby protocol, host/join, System Link Ethernet and the Chihiro relay. The
      current tests cover framing, the datagram codec and the bridge, not a real
      room. The room's emulator tag and a non-zero protocol version are now
      checked on create and join responses and on the public room status before
      a join consumes the host's second slot; a mismatch is refused with one
      clear message. Remaining: the end-to-end check and lobby health in
      diagnostics.
- [ ] Add a performance budget: store benchmark baselines per runner (median
      frame time, 1% low and startup) and fail only on large regressions. Use
      the stable self-hosted LAN runner; hosted runners are too noisy.

### 0.5.0: separate game window

The product follows the RPCS3 model: the Avalonia shell manages the launch, and
the core opens its own top-level **game window** with its own swapchain. The
shell does not reparent or embed the picture. See
[Display and filters](guides/display.md).

- [x] Windows: the game runs in its own window for OpenGL and Vulkan. Vulkan
      presents through a real Vulkan swapchain; the picture is upright and the
      shell focuses the window on launch.
- [x] Vulkan is a true backend: a Vulkan launch creates no GL context or GL
      filter, and VGA/2D frames upload into the Vulkan display image.
- [x] Xbox pads stay on the portable shell input sink for both backends; the
      game window handles the keyboard and core shortcuts.
- [x] Linux X11 and Wayland: the core opens the separate window, presents
      Vulkan through its own swapchain and reaches a 3D frame. The window,
      focus and pad path were verified on the LAN Linux host.
- [~] macOS uses the same separate window (no embedding work). The MoltenVK
      Metal surface is implemented and presents the VGA/2D boot frame; the 3D
      path is blocked by the MoltenVK portability subset (triangle fans,
      image-view swizzle and the 96-sampler cap), so the macOS product stays on
      OpenGL.
- [x] Fullscreen and focus shortcuts in the shell target the game window. The
      shell sends `WINDOW_FULLSCREEN` through the core dispatcher (or the
      control channel for a separate process); the core changes its own window
      and swapchain, and the game window handles F11 itself when focused.
- [ ] Shell pad input, rumble and audio device changes with the separate window.

The former single-window embedding (X11 reparent, macOS `NSView`, Wayland
subsurface, Windows child/overlay) was removed: child windows cannot host a
Vulkan swapchain reliably, and the D3D11/overlay alternatives were withdrawn.

### Graphics

The core has OpenGL, Vulkan and NULL render backends plus DXGI presentation on
Windows. Direct3D 11 was a Windows-only development backend and has been
removed: Vulkan already covers Windows, and keeping two Windows GPU paths split
the renderer work for no product gain.

On `master`, Vulkan presents through its own swapchain in the separate game
window: the display image is published as a `VK_IMAGE`, the filter pass runs in
Vulkan and the picture never touches the CPU. With vsync off the swapchain uses
`IMMEDIATE` (`MAILBOX` fallback), so it is not capped at the display refresh.
The core reads frames back only for screenshots and headless output. OpenGL
presents through the GL/DXGI swapchain in the same kind of window. A Vulkan
launch creates no GL context; VGA/2D frames are converted and uploaded into the
Vulkan display image, while the 3D path stays zero-copy.

Remaining Vulkan work:

- [~] **Validation and parity.** The Khronos layer loads on the Windows test
      host and on Linux X11/Wayland with explicit synchronization validation
      and reports no errors for a windowed 3D run. A fixed-scene headless
      comparison now captures the same guest frame on both backends and passes
      byte-for-byte for a tested title on Windows. Remaining: a dedicated
      deterministic scene and a CI job.
- [x] **Present handoff.** The Vulkan display pass is fenced, the presenter
      returns the display image through a semaphore ring, and the GL path
      releases one pass later on a GL fence instead of `glFinish()`. A
      PRESENTING submit stays in flight; the display pass queues behind it and
      the next command-buffer use reaps the fence, so `pgraph_vk_finish` no
      longer drains the Vulkan 3D work.
- [~] **Platform surfaces.** X11 and Wayland present through their own
      surfaces and were verified on the LAN Linux host. macOS creates the
      MoltenVK Metal surface and presents the VGA/2D frame, but its 3D path is
      blocked by the portability subset (triangle fans, image-view swizzle and
      the sampler cap), so macOS stays on OpenGL. The `host/window` contract
      exists and both presenters use it; the shell's legacy embedder and the
      Wayland subsurface path were removed.
- [x] **Device-failure fallback.** A Vulkan launch has no GL context, so the
      shell detects a Vulkan device-initialization failure and relaunches the
      title with OpenGL instead of switching in-process.

Do not advertise Vulkan as a fully independent backend until the macOS
portability gaps and the Linux parity scene pass. The Windows and Linux
X11/Wayland validation runs already match OpenGL for the tested frames.

### Library

- [x] Optional online cover-art catalog for titles without local covers.
      Local and R2 covers share annotation stripping and Jaro-Winkler
      matching; the catalog is content-addressed and cached under
      `<data>/covers-cache/`.
- [x] Add multi-disc playlists (`.m3u`/`.m3u8`): one library entry, relative or
      absolute discs, first disc on launch and referenced discs hidden.
- [x] Add the **Next disc** command and a **Disc N of M** indicator for the
      running playlist; the playlist entry stays selected across the swap.
- [ ] Add the automatic "insert disc" prompt for the next playlist disc. The
      manual swap through the ABI remains the fallback. Xbox software shows the
      swap screen itself and usually leaves the virtual tray closed, so the
      guest gives the host no reliable signal; revisit with a title-tested tray
      or read probe rather than guessing from idle time.

### Platform

- [x] Standalone core build on Linux from the tracked tree.
- [x] Package a core build in the Linux frontend archive.
- [ ] Separate game window on macOS and Wayland (Linux X11 uses the core's SDL
      window; the 0.5.0 milestone above).
- [x] Verify save states on Linux through the control channel (save, load and
      save again on linuxgpu, with the audio DSP enabled and disabled).
- [ ] Verify save states on macOS through the control channel.
- [x] Quiesce the APU promptly with the DSP enabled: the audio thread yields
      its lock between frames so the guest and a snapshot request can run on a
      slow host.
- [ ] Optional: validate a handheld/Steam Deck profile on the Linux AppImage
      (gamescope, suspend/resume, shell pads and audio device changes).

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

Windows currently exposes DirectSound, which the OS implements over WASAPI with
less control over latency and endpoints. Add a native WASAPI driver for lower
latency, shared/exclusive mode and endpoint selection. Keep QEMU's mixer and the
null and WAV sinks unchanged. On Windows `auto` prefers `wasapi` and falls back
to `dsound`; DirectSound stays selectable. That default change is intentional.

- [x] Add a `wasapi` audio driver under `xemu/audio/` on
      `IMMDeviceEnumerator`, `IAudioClient` and `IAudioRenderClient`, with
      event-driven shared mode and opt-in exclusive mode.
- [x] Make shared mode accept the core's mix (48 kHz S16 stereo) with
      `AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY`.
      In exclusive mode request the same format exactly and fall back to shared
      on `AUDCLNT_E_UNSUPPORTED_FORMAT`, `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED`
      or a period mismatch; log the chosen mode and never fail the launch when
      the fallback works.
- [x] Register it end to end: a `wasapi` feature and dependency in
      `xemu/meson.build` (headers plus `ole32`, `uuid`, `avrt`),
      `audio/meson.build`, `audio/audio.c` (`audio_prio_list` and
      `audio_create_pdos`), `qapi/audio.json` (`AudiodevDriver` and options), the
      `-audio-drivers` probe and the QAPI/ABI baseline check if it covers the
      audio schema.
- [x] Put `wasapi` before `dsound` in the audio priority list and add it to the
      `audio_drv_list` choices in `xemu/meson_options.txt`, so `auto` selects it.
      Verify `-audio wasapi`, `dsound`, `none` and `wav` on builds with and
      without the driver.
- [x] Select endpoints by WASAPI endpoint ID, not the DirectSound GUID.
      Enumerate with `IPropertyStore` for friendly names, add a Refresh path to
      Settings, store the endpoint ID, and use `GetDefaultAudioEndpoint` when it
      is unset or stale. Keep the shell model in step: `AudioBackends.Wasapi`,
      Windows-only availability, the same device option key and the
      `AudioChoices` label.
- [x] Keep the core running when no render endpoint exists: log one warning
      and discard host audio instead of failing the launch. `core-smoke.ps1`
      starts a WASAPI run on Windows.
- [x] Handle device loss while running: register `IMMNotificationClient`, reopen
      the default endpoint on `AUDCLNT_E_DEVICE_INVALIDATED`, removal or a
      default-device change, and keep the guest audio path alive. A launch with
      a missing endpoint falls back to the default with one warning.
- [ ] Validate a physical endpoint unplug, replug and default-device change on
      a Windows host with audio; the notification registration and the silent
      no-endpoint fallback are covered by `core-smoke.ps1`.
- [x] Track buffer duration, padding and underruns: mode, buffer frames,
      frequency, queued frames and underruns are exposed through the statistics
      ABI and the Activity page; the endpoint is written to the core log.
- [x] Feed the APU monitor mix to the selected QEMU audio backend through a
      ring buffer and callback; keep the SDL stream as a muted pacing clock and
      fallback. Null and WAV do not open a speaker path.
- [ ] Verify the routed APU mix against the AC'97 path on a host with audio, and
      confirm there is no duplication or level change.
- [ ] Add the instrumented soak: at least 10 minutes of a known 48 kHz stereo
      mix with zero underruns, plus a forced-stall run that proves the counter
      fires. Hosted Windows runners have no audio endpoint, so the soak runs on
      a self-hosted Windows machine with a real or virtual device; hosted jobs
      compile and run `-audio-drivers` only.
- [x] Verify null, WAV capture and DirectSound remain selectable, and update
      `docs/guides/audio.md`, `docs/reference/configuration.md`,
      `docs/reference/architecture.md` (the manifest example),
      `docs/reference/compatibility.md`, `XemuCoreProcess.cs`, the Audio settings
      page and the `"wasapi"` expectation in `SettingsAndInputTests`.

Acceptance: shared mode plays the core's mix for 10 minutes without underruns on
Windows x64 and ARM64 hardware; exclusive mode either plays the exact format or
falls back once with a warning; `auto` picks WASAPI and DirectSound remains
selectable; a selected endpoint survives a normal launch; a missing or removed
endpoint falls back cleanly; null and WAV capture are unchanged.

#### Cross-platform shell pad input

The shell now has one host-pad interface with an XInput backend on Windows and
an SDL3 backend on Linux and macOS. Both publish the same `HostPad` records,
player slots and rumble output, so remapping and player assignment stay in the
shell. The input sink is portable: a named section on Windows and a
shared-memory file on Linux/macOS. The separate-window Windows path uses it;
Linux and macOS shell-pad validation remains.

- [x] Put XInput behind a small host-pad interface and add an SDL3 backend
      that publishes the same `HostPad` records, player slots and rumble output.
      Mapping and assignment stay in the shell; P/Invoke is limited to the host
      API.
- [x] Enumerate pads with stable IDs, friendly names and hot-plug handling;
      keep the keyboard overlay and the per-port rumble refresh.
- [x] Select exactly one input path per launch: shell pads when the input sink
      is active, and the core's SDL pads for a launch that bypasses the sink
      (Chihiro and hosts where the sink is unavailable), so a physical pad never
      appears twice.
- [ ] Test players 1-4, keyboard merge, rumble, disconnect/reconnect and a
      controller added while the game runs on Windows, Linux and macOS. Linux
      X11 SDL enumeration, keyboard merge, focus and hot-plug are covered;
      Windows rumble needs a physical pad and macOS needs a Mac host with
      in-process hosting.

Acceptance: the same pad mapping, player assignment and rumble work wherever
the shell hosts the picture, and no host feeds one physical pad to two paths.
Likely files: `src/XGrid.Input/`,
`src/XGrid.Frontend.Avalonia/ViewModels/MainWindowViewModel.cs`,
`XemuInputSink.cs`, `xemu/ui/xemu-input.c`, the Input settings page and docs.

## 3. Core enhancement backlog

These are candidate additions to the custom core, ordered by leverage rather
than by release. The immediate input and audio tasks are tracked under
[Core input and audio](#core-input-and-audio); the rest can land independently
of the 0.4.0 platform milestone and the hardening work in section 4. Every item
keeps the existing rules: emulation and the picture stay in the core, the shell
selects behavior through the ABI, and upstream edits are recorded in
`xemu/xemu-patches/`. Effort is S (days), M (weeks) or L (months).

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
      rebuilt. GL has an on-disk cache as well.
- [x] **Core statistics ABI (S-M)** — frame count, present time, draw calls,
      VRAM and title ID exposed to the shell; the Activity page shows the live
      counters.

### 3.2 Foundation

- [x] **Guest memory access (M)** - RAM-only physical read/write and a polling
      FNV hash through the in-process ABI; requests run on the core main loop,
      with a 1 MiB transfer limit and range validation. The shell exposes it as
      `ICoreMemory`. Guest RAM is not carried by the control channel, so this
      remains an in-process feature.
- [x] **Per-title patch engine (M)** - user-supplied JSON patch files matched
      by XBE title ID and optional certificate version; applied once through the
      guest memory ABI after the title starts. In-process hosting is required.
- [x] **Cross-platform control channel (M)** - a token-authenticated loopback
      TCP channel that gives the separate-process core the ABI operations
      (pause/step, speed, snapshots, disc swap and memory units) on Windows,
      Linux and macOS. The core writes its bound port to the working directory;
      the shell's `XemuCoreProcess` maps the channel onto `ICorePlayback`,
      `ISaveStateService`, `ICoreDiscs` and `ICoreMemoryCards`, closing the
      documented parity gap.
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
      pixels.
- [x] **Recording audio muxing (M)** - the APU's mixed buffer feeds the
      recorder; live recordings and the replay ring carry 48 kHz stereo S16LE
      audio. MP4 writes a QuickTime `sowt` PCM track and AVI an `auds` PCM
      stream. Captured audio is resampled to the video duration for stable
      sync.
- [ ] **Texture pack injection (L)** - hash uploaded textures after unswizzle
      and substitute per-title DDS/PNG packs across GL and Vulkan.
      Deferred until test texture packs are available.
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

### 3.5 RPCS3 0.0.44 review

A read-only comparison against the RPCS3 0.0.44 snapshot in `References2/`
(oracle set under `References2/`) found useful renderer, synchronization
and instrumentation engineering. This is an idea source, not a porting
commitment: that snapshot is old, its Cell/RSX-specific code does not map to
Xbox, and any re-implemented algorithm must follow
`docs/legal/porting-policy.md` (RPCS3 is GPL-2.0; XGrid is GPL-2.0-or-later).
Prefer re-implementation over copying C++ utility code into the QEMU-style C
core.

Candidates, ordered by leverage:

- [x] **Diagnostics v2 (S-M)** - uses the existing `NV2AStats.frame_history`
      ring. Adds p50/p95/p99/1% low frame times, present late-count/late-max and
      the existing `NV2A_PROF_*` cache/shader counters. A size-negotiated stats
      ABI and a `STATS` control-channel command expose the same fields to the
      Activity page and headless reports. Per-thread CPU utilisation remains a
      follow-up. Source: `perf_meter`, `perf_monitor`, `overlay_perf_metrics`.
- [x] **Present handoff (M)** - the Vulkan display pass submits with a display
      fence; the presenter and headless readback wait on it, and the VGA staging
      buffer persists until the fence. The GL path releases its frame one pass
      later on a GL fence instead of calling `glFinish()`. The display image
      stays in the frame mailbox while the host reads it. A PRESENTING submit
      stays in flight; the display pass queues behind it and the next
      command-buffer use reaps the fence, so the 3D flip no longer drains the
      renderer. Source: `RSXThread.cpp` `request_emu_flip`/`handle_emu_flip`.
      This affects every game.
- [ ] **Surface-to-texture without a CPU round-trip (M)** - replace the
      `glReadPixels` + `glTexImage2D` slow path in `pgraph/gl/surface.c` with
      region-aware sampling of compatible render targets. Start with
      base-level, same-format, whole-surface cases, then add offsets and
      sub-rects. Source: `surface_store`, `texture_cache`. Highest real-title
      win after the present handoff.
- [ ] **Deferred ZPASS report retirement (M)** - stop blocking on
      `glGetQueryObjectuiv(GL_QUERY_RESULT)` in `pgraph/gl/reports.c`; queue
      reports, retire them on a result-available tick, write the report block
      with one atomic 16-byte store and set `done` correctly. Source:
      `RSXZCULL`. Needs a synchronous fallback outside TCG and a drain in the
      save-state path.
- [ ] **State-signal dirty mask and texture-stage pruning (S-M)** - map NV2A
      register groups to dirty bits, skip unchanged uniform/state uploads,
      and bind only texture stages the current pixel shader samples. XGrid
      already has per-register dirty bits; extend them. Source:
      `RSXDriverState`, `rsx_methods`, per-shader texture masks.
- [ ] **Cache namespacing and hygiene (S)** - per-title shader/pipeline cache
      directories keyed by title ID + XBE timestamp/size, one global cache
      budget with 80% LRU trimming, atomic list writes and boot preload.
      Per-title directories keyed by title ID + XBE timestamp/size, the
      disc-name fallback, atomic GL lists and the 2 GiB global budget with 80%
      trimming are in place; cross-backend boot preload remains. Source:
      `rsx_cache`, `cache_utils`. Low risk; improves warm starts.
- [ ] **Async pipeline compilation (M, conditional)** - placeholder binding,
      a small compiler worker pool and a completion callback. Measure Vulkan
      and GL compile time first because NV2A shaders are small. Source:
      `GLPipelineCompiler`, `VKPipelineCompiler`.
- [ ] **Texture cache predictor (M, research)** - confidence-based write/flush
      history for texture ranges. Only pursue if `SURF_DOWNLOAD`/`SURF_UPLOAD`
      profiling shows repeated churn. Source: `texture_cache_predictor`.
- [ ] **Region-based surface store (L-XL, research)** - split/invalidate/reuse
      overlapping render targets and preserve contents across pitch/format
      changes. High accuracy value, high risk; requires a title-driven corpus
      and per-backend traits. Source: `surface_store`.

Do not port: PPU/SPU LLVM/ASMJIT recompilers, PPU function analysis,
persistent TCG code caches, RSX FIFO flattening, generic RSX DMA offload, or
the shader interpreter. They are Cell/RSX-specific or would move GL work off
the render thread without a matching win.

### 3.6 Core architecture modernization

The headless-core work is tracked checkpoint-by-checkpoint in
[ModernizeTheCore.md](ModernizeTheCore.md). Current state:

- [x] One command dispatcher shared by the in-process ABI and the loopback
      channel; the context owns the command registry.
- [x] One context-owned event ring with a stable `code`, per-key `config`
      events, a `core` log bridge and a shell mirror into Serilog, Activity and
      toasts.
- [x] Settings precedence: launch > command/ABI > environment > TOML >
      default, with `CONFIG` returning the effective JSON and source.
- [x] Ordered lifecycle: parse → configure → create → run → stop, with
      stop-on-failure and a structured failure event.
- [x] One machine per process enforced in the context factory; the second start
      returns a policy error (code 9).
- [x] Thread contract documented, with BQL assertions at the snapshot and disc
      boundaries.
- [x] Context migration for core-owned state: display, input, the active
      machine and the effective configuration are context-backed. The APU
      monitor is machine state; the default host audio backend is context-owned
      and the QEMU drivers sit behind the host audio interface, tracked under
      F2.
- [x] Explicit renderer registry: one static table drives selection,
      initialization is selected-only, and the build probes the table to write
      `xgrid-core.json`.
- [~] **Direct Vulkan presentation** - the Win32 path is in the product: frame
      surface v2, `VK_IMAGE` publication, a Vulkan filter pass, a real Win32
      swapchain in the separate game window, GL-free startup, VGA/2D upload,
      verified readback and screenshots, and a clean windowed 3D run under
      `VK_LAYER_KHRONOS_validation` with explicit synchronization validation.
      The X11, Wayland and MoltenVK Metal surfaces are implemented; X11 and
      Wayland pass the same validation run on the LAN Linux host, including the
      fixes for single-queue submission and the compute-buffer transfer usage.
      The display pass is fenced with a persistent VGA staging buffer, the
      presenter returns the display image through a semaphore ring, and GL
      presents through its own deferred fence. The PRESENTING submit no longer
      drains the 3D work, and a Vulkan device-initialization failure restarts
      the launch with OpenGL. macOS creates the Metal surface and presents the
      VGA/2D frame; its 3D portability gaps and the fixed-scene parity scene
      remain.
- [x] `media.probe` and `media.browse` in the core, covered by
      `test-xgrid-media`; the shell still parses XBE, XDVDFS and FATX through
      `XGrid.Xbe`/`XGrid.XboxFs` until the E3 migration lands.

The remaining core modernization work is therefore: the macOS MoltenVK
portability gaps and a dedicated deterministic parity scene; the shell media
migration and the remaining host abstractions; then fuzzing, golden render
anchors, signing and CI parity.

### 3.7 Backlog order

Before new features, close the remaining Vulkan gaps (a dedicated deterministic
parity scene and the Linux validation run) and finish the F2 host audio
boundary. When the goal is
frame time rather than a new feature, diagnostics v2 is shipped; run the rest
of the section 3.5 track next: finish the present handoff, then
surface-to-texture, deferred ZPASS
and state pruning. Cache hygiene can land in parallel; async pipeline compilation
and the two research items wait for measurements.

1. Texture packs when test packs exist; no core hash/substitution hook exists
   yet.
2. Core-native Chihiro GD-ROM mount.
3. Disc/video accuracy and APU/Chihiro audio.
4. CPU clock control; rewind stays a research project.

## 4. Reliability, data safety and engineering hygiene

Sections 2 and 3 cover features. This section covers the failures that are
cheap to prevent now and expensive to debug after release. Two controls already
exist and should not be rebuilt: `SettingsStore` writes through a temp file and
backs up corrupt JSON, and releases carry SPDX plus native CycloneDX SBOMs with
an `osv-scanner` pass.

### 4.1 Quick Resume and snapshot compatibility

The shell has four manual save slots and an opt-in session snapshot that is
restored on the next launch. It is written on exit, on pause and at a
configurable interval; the crash and core-rebase paths still need tests.

- [x] Autosave the automatic session snapshot when the console pauses and every
      1 to 120 minutes while it runs. Autosaves stay separate from slots 1-4,
      rotate between `xgrid-session` and `xgrid-session-backup`, update the
      resume sidecar, and wait for an in-flight request before the shell reports
      a failed stop save.
- [x] Keep the resume snapshot crash-safe: each save writes the inactive
      `xgrid-session`/`xgrid-session-backup` generation, and the sidecar
      (temp file plus rename) is the commit point. An interrupted save never
      removes the last good session snapshot, and the four manual slots are
      never used for the session.
- [x] Restore the opt-in resume snapshot on the next launch. A successful
      resume deletes both session generations and the sidecar, so a stale state
      is never restored twice; turning the setting off leaves the snapshots
      untouched.
- [x] Record the core build, title ID and timestamp beside the snapshot. The
      shell writes `xemu/xgrid-session.json`; a build, title or HDD mismatch
      skips automatic resume with an Activity warning and leaves the snapshot
      in the store for a later matching launch.
- [ ] Test a crash, a forced power loss and a core rebase.

Acceptance: a crashed or cleanly stopped session offers the last stable snapshot
on the next launch, a successful resume removes it, and no snapshot from
another build is loaded without a warning.
Effort M.

### 4.2 Crash safety and safe mode

Managed exceptions are logged, but an unexpected native core exit leaves no
dump and no way back in. Add:

- [x] Write a crash marker with the launch plan before the core starts and clear
      it on a clean stop. `xemu/xgrid-crash.json` keeps the count and last
      launch summary.
- [x] Capture a Windows minidump (`MiniDumpWriteDump`) and a backtrace or core
      dump on Linux and macOS when the core dies unexpectedly. The handler runs
      in the core, because only the crashing process can describe its own exit;
      reports land in `$XGRID_CRASH_DIR` (the shell uses `xemu/dumps`) and the
      shell logs the newest one. Linux and macOS re-raise the signal so the
      host's core-dump policy still applies.
- [x] After two consecutive crashes, offer safe mode: null audio and the OpenGL
      renderer. A one-click "start normally" clears the marker. A clean safe-mode
      stop also resets the count.
- [x] Add a forced-crash check: `XGRID_CRASH_TEST=1` faults before the machine
      starts, so `scripts/crash-report-check.ps1` proves the report path on any
      build without firmware, a GPU or an audio endpoint.

Acceptance: a crash produces a reportable dump, the next launch offers safe
mode, and normal mode remains one click away.
Effort S-M.

### 4.3 Settings and memory-card data safety

`settings.json` is already safe on write. The cards and caches need the same
care.

- [x] Add an explicit settings schema version and a migration chain. Refuse a
      file from a newer schema with a readable message instead of silently
      normalizing unknown fields.
- [x] Back up a memory-card image before a rewrite and offer Restore in the
      card page. Card edits already use temp + verify + rename and now keep the
      previous image as `<image>.bak`.
- [x] Use the same temp + rename discipline for cache writes. The managed
      library and cover caches already did; the GL shader binary and LRU list
      now write through GLib's atomic file replacement.
- [ ] Test corrupt JSON, a read-only folder, a full disk and an interrupted
      write.

Acceptance: no edit can leave a card half-written, and an interrupted save
leaves the previous file intact.
Effort S-M.

### 4.4 Parser fuzzing

Upstream xemu has OSS-Fuzz targets; XGrid's XBE, FATX, XDVDFS and ZAR readers
do not.

- [x] Bound every directory allocation by the container before reading it:
      ZAR name/tree tables by the file length and a 64 MiB limit, FATX entries
      by the partition data area, XDVDFS entries by the image length, and XBE
      section totals by the image size. Regression tests cover oversized
      tables and entries plus truncated ZAR and XDVDFS images.
- [ ] Add fuzz targets for the certificate and section parser, FATX
      directories, XDVDFS and ZAR entry tables.
- [ ] Run a short corpus in CI and a longer pass nightly; keep new crashes as
      regression inputs under `tests/`.

Acceptance: the parsers survive malformed and truncated inputs without
exceptions, hangs or out-of-memory reads.
Effort S-M.

## 5. Implementation order

Order by dependency and risk, not by the order of the sections. Each step is one
logical change with tests, docs and provenance.

1. **Vulkan validation and parity** - explicit synchronization validation is
   clean on Windows and on Linux X11/Wayland; the headless fixed-scene GL/Vulkan
   capture passes for a tested title on Windows. Add the macOS MoltenVK
   portability gaps (triangle fans, image-view swizzle, sampler cap) and a
   dedicated deterministic scene. GL-free startup and VGA upload are done; the
   platform swapchains are in the product path.
2. **Present handoff and renderer performance** - the Vulkan 3D present handoff
   is complete: the PRESENTING submit stays in flight, the display pass queues
   behind it and the GL `glFinish` drain is gone. Then surface-to-texture,
   deferred ZPASS and state pruning.
3. **Host boundaries** - F1, F2 and F3 are complete: the window contract and
   presenters, host audio stream/device interfaces, and one pad record/source.
   Next is the F4 include gate: move the macOS GL debug loader and the vendored
   offscreen helper behind the GL loader.
4. **Separate window on the remaining hosts** - macOS presentation and
   verification; Linux X11 and Wayland are verified. Focus/fullscreen and shell
   pad/rumble/audio device changes remain.
5. **Input and audio closure** - shell-pad rumble manual test, WASAPI soak and
   physical hot-plug/default-change validation.
6. **Hardening** - Quick Resume autosave/resume, symbolized POSIX crash
   reports and corrupt-settings/card-write fault tests.
7. **Services and benchmarks** - netplay end-to-end/lobby version, benchmark
   baselines, update download and verification.
8. **Polish** - automatic multi-disc prompt, handheld/Steam Deck validation.
9. **Backlog** - texture packs, core-native Chihiro mount, disc/video accuracy,
   APU/Chihiro audio, CPU clock, rewind research.

Release engineering runs alongside the list: the native media producer and the
0.4.0 release work are independent of the renderer and audio milestones.

## 6. Non-goals

- Treating the managed validation oracle as the product path.
- Shipping firmware, BIOS images, EEPROMs, HDD images or game data.
- Replacing xemu's device emulation with a new implementation.
- Silent or unsigned update installation; the update action downloads, verifies
  and opens the installer.

## 7. Definition of done

A change is done when:

- it builds with warnings as errors;
- tests cover the new behavior;
- `dotnet format --verify-no-changes` is clean;
- the native core still builds when touched, on Windows and Linux;
- documentation and `wiki/` are updated;
- license/provenance records are updated for ported code;
- schema, ABI and manifest changes update their baselines and migration tests;
- data-format changes include backup and recovery coverage;
- the package gate passes for release-affecting changes.

## 8. Documentation

- `docs/index.md` — user documentation home.
- `docs/reference/architecture.md` — architecture.
- `docs/development/building.md` — toolchain.
- `docs/development/quality-gates.md` — checks.
- `docs/legal/` — licensing and provenance.
- `wiki/` — wiki-ready pages.

Historical session logs and wave notes are intentionally not part of the product
documentation.
