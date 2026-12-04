# Modernize the core

The core has no application UI. The Avalonia shell owns the library, settings,
menus, overlays and launch control; the core owns emulation, rendering,
filtering and one top-level game window, and the shell never receives or draws
a frame. This file is the architecture roadmap for the core. It is ordered by
leverage, and each checkpoint is independently landable with tests, docs and
provenance in the same change.

Status legend: `[ ]` not started, `[~]` in progress, `[x]` done.

## Principles

1. The core is a **service**, not an application: one binary, one command
   contract, no UI.
2. **One protocol.** In-process, loopback and any future HTTP transport call
   the same command dispatcher. No feature gets its own export, env var or ad
   hoc channel.
3. **Renderer-neutral pictures.** NV2A backends publish frames through one
   surface contract; presentation and filters do not assume OpenGL.
4. **No hidden globals.** New code receives a context; existing singletons are
   retired incrementally.
5. **Portable by construction.** `hw/` and `system/` never include a platform
   SDK; Windows/macOS/X11 code lives behind host interfaces.
6. Emulation stays in the core; the shell never parses media for product
   behavior and never touches a frame.

## Where we are

- One native core, two hosts: in-process DLL (flat C ABI) and separate process
  (line-based control channel). Both dispatch the same command registry and
  poll/callback the same event ring.
- `xemu_run()` is a thin adapter over `xgrid-core/lifecycle`: parse, configure,
  create, run, stop. The host callbacks still live in `ui/xemu.c`.
- `XGridContext` owns the command registry, the event ring, the settings
  resolver, the display sink, the input sink, the active machine and the
  one-machine-per-process claim. The effective configuration is a process
  singleton registered with the context. The default host audio backend is
  context-owned; the QEMU audio driver registry remains in `audio/`.
- Settings resolve launch > command/ABI > environment > TOML > default, and
  the effective values are available as JSON and `config` events.
- `MEDIA PROBE` reads a disc image through the core's block layer and returns
  the container format, the XBE certificate identity and the retail XGD
  partition geometry as JSON. `MEDIA BROWSE` lists XDVDFS or FATX directories
  through the same block layer, so the shell can replace its managed media
  readers without touching a frame.
- Presentation is renderer-neutral and **windowed**, like RPCS3: the core opens
  its own game window and presents with its own swapchain. The Vulkan backend
  publishes its `VkImage`, runs the filter pass in Vulkan and presents through a
  real Vulkan swapchain on Win32, X11, Wayland and MoltenVK Metal; OpenGL
  presents through its GL/DXGI swapchain. A Vulkan launch initializes no GL
  context, and VGA/2D frames upload into the Vulkan display image. The shell
  manages the launch and never receives a frame. Reparented child-window
  embedding is parked because child windows cannot host the Vulkan swapchain.
- Events carry a stable code; the shell mirrors them into Serilog, Activity and
  toasts. Crash reports add a durable JSON event beside the dump.
- The remaining process-global state is the host audio module, tracked under
  F2. Renderers are selected from one explicit static table, and the build
  manifest is generated from it.

**Validation status:** the Khronos validation layer is staged in the untracked
`wt-data/vk-layer` directory and registered as an explicit layer on the Windows
test host. The current Vulkan swapchain path, including the VGA upload and a
windowed 3D run, loads the layer with explicit synchronization validation and
reports no validation errors. The SPIR-V 1.6 `discard` path enables the
demote-to-helper-invocation device feature, and the presenter hands the display
image back to the renderer through a semaphore ring. A headless fixed-scene
screenshot check compares GL and Vulkan captures and passes for a tested title
on the Windows host. The Linux X11 and Wayland runs now pass the same explicit
synchronization validation with a windowed 3D frame and no errors; a CI job and
the macOS run remain.

## Vulkan direct presentation

The target is one picture path for the Vulkan backend: the renderer publishes
its `VkImage` through the frame sink, a Vulkan sink runs the filter pass in its
own command buffers, presents through a swapchain, and reads frames back for
headless runs and screenshots. The GL bridge is deleted, not kept as a
fallback.

The Win32 path is working for windowed and headless runs. The rebuild steps and
the remaining gaps:

1. **Frame surface v2.** Done: `XGridVulkanFrameInfo` carries the instance,
   physical device, device, layout and queues.
2. **Publish.** Done: `pgraph_vk_get_display_frame()` fills the surface and
   `pgraph_vk_sync()` publishes it. The external-memory/GL-import block and the
   Vulkan renderer's GL offscreen context are deleted.
3. **Readback.** Done: `pgraph_vk_read_display_pixels()` feeds screenshots and
   `xgrid_display_publish_rgba()` for the shared-section sink.
4. **Surface and device.** Done for Win32, X11, Wayland and MoltenVK Metal:
   `VK_KHR_surface` plus the platform surface extension, `VK_KHR_swapchain` and
   a second queue from the present-capable family. Headless runs create no
   surface.
5. **Presenter.** Done: `ui/xemu-vk-present.cc` owns the swapchain, the filter
   pipeline and the presentation command buffers. The GLSL filter body is
   shared with `ui/xemu-present.cc`; the DAC palette lives in a uniform block.
6. **Synchronization.** Done: the renderer completes the display image before
   publishing; the presenter uses its own command pool and fence and waits for
   the fence before returning.
7. **Validation.** Done for Windows: the Khronos layer loads on the test host
   with explicit synchronization validation and the swapchain path, including a
   windowed 3D run, reports no validation errors. A Linux X11/Wayland run and a
   CI job remain.
8. **Separate game window.** Done: the core opens its own top-level window for
   both backends; the shell focuses it, manages the launch and keeps the
   controls. Child-window embedding, the DXGI bridge and the overlay window are
   parked.
9. **Parity.** Done for Windows: the headless `--guest-frames` limit and
   `--screenshot` capture feed `scripts/frame-parity-check.ps1`, which compares
   a fixed-scene GL/Vulkan capture by SHA-256 and picture diff. It passes for a
   tested title; a dedicated deterministic test scene and the Linux run
   remain.
10. **VGA upload.** Done: the 2D/VGA surface is converted to RGBA8 and uploaded
    into the Vulkan display image. Verified with the dashboard and a 3D title;
    the 3D path remains zero-copy.
11. **X11/Wayland/macOS surfaces.** Done: the presenter creates an Xlib
    surface from the SDL X11 window, a Wayland surface from the SDL Wayland
    window, and a MoltenVK Metal surface from SDL's Metal view. macOS enables
    portability enumeration and the portability-subset device extension. The
    `host/window` split from F1 remains parked.
12. **GL-free Vulkan startup.** Done: a Vulkan launch creates a Vulkan window,
    skips the GL context and GL filter, and initializes only the selected
    renderer. Verified by the absence of the GL driver log on a Vulkan run and
    by correct VGA and 3D screenshots.
13. **Present handoff.** Done: the Vulkan display pass submits with a display
    fence, the presenter and headless readback wait on it, and the VGA staging
    buffer is persistent and reused only after the fence. The presenter signals
    a semaphore ring that the renderer waits on before it overwrites the display
    image, and the SPIR-V 1.6 discard path enables
    `shaderDemoteToHelperInvocation`. `pgraph_vk_finish(PRESENTING)` now leaves
    the 3D submit in flight; the display pass queues behind it on the same queue
    and the next command-buffer use reaps the fence. The GL path releases its
    frame one pass later on a GL fence instead of calling `glFinish()`.

## What is missing

Ordered by product impact:

**Close the Vulkan backend (B4/B5/B8)**

- [~] Explicit synchronization validation is clean on the Windows and Linux
      X11/Wayland hosts. The fixed-scene GL/Vulkan screenshot comparison is
      available through `scripts/frame-parity-check.ps1` (headless guest-frame
      limit plus a core-side capture); it passes for a tested title on the
      Windows host. A CI job and a dedicated deterministic test scene remain.
- [x] Complete the present handoff: the Vulkan display pass and the GL present
      are fenced, and `pgraph_vk_finish(PRESENTING)` no longer drains the 3D
      submit. The display pass queues behind it and the next command-buffer use
      reaps the fence.
- [~] X11 and Wayland surfaces are verified with a windowed 3D frame under
      explicit synchronization validation. The macOS MoltenVK Metal path
      creates a surface and presents the VGA/2D frame; the 3D path is blocked
      by the portability subset (triangle fans, image-view swizzle and the
      sampler cap), so macOS remains OpenGL. The `host/window` split stays with
      F1.
- [x] Restart-based fallback when Vulkan device creation fails. The shell
      detects a Vulkan initialization failure and relaunches the title with
      OpenGL; a Vulkan launch has no GL context to switch in-process.


**Media and host isolation (E/F)**

- [~] `media.probe` and `media.browse`; move the shell off
      `XGrid.Xbe`/`XGrid.XboxFs` for product behavior.
      *Status:* `MEDIA PROBE <path>` returns one JSON object with the
      container format, the game-partition offset, the XBE title id, name,
      region, certificate version and disc number; it reads ISO/XISO through
      the raw stream and CHD/CCI/ZArchive through their block drivers.
      `MEDIA BROWSE <path> [index...]` lists XDVDFS and FATX directories,
      including memory-unit images, with a 4096-entry cap. The shell migration
      remains: `GameEntry`, `GameLibraryService`, `MemoryCardsViewModel`,
      `HeadlessRunner`, `SettingsViewModel` and the CLI still call the managed
      readers directly.
- [~] `host/window`, `host/audio`, `host/input` and the CI include check.
      The rule and its CI gate exist; the recorded SDL exceptions remain.

**Reliability and release (G/H)**

- [~] Parser fuzzing (G1), golden render tests (G2) and symbolized POSIX
      crash reports (G3).
- [ ] Long soak with snapshots, disc changes and renderer switches (G4).
- [ ] Windows code signing and full CI parity (macOS and ARM64).

**After the core is closed**

- [ ] Surface-to-texture without a CPU round-trip, deferred ZPASS reports,
      state pruning, cache preload and async pipeline compilation.
- [ ] Texture packs, core-native Chihiro GD-ROM mount, disc/video accuracy,
      APU/Chihiro audio, CPU clock control and rewind research.

---

## A. One command and event protocol

**Goal:** every host operation has one request type and one event type; every
transport is a codec over the same dispatcher.

- [x] **A1. Schema.** `xgrid-core/protocol/xgrid-protocol.h`: protocol
      version, command ids, request/response payloads, event payloads. Fixed
      width integers, no pointers in wire structs; strings are length-prefixed
      UTF-8. Document the compatibility rule: additive fields only, version
      bump for incompatible changes.
- [x] **A2. Dispatcher.** `xgrid-core/command/xgrid-command.c`: an
      `XGridCommandRegistry` table `{id, name, validate, execute, thread}`
      owned by the context. Commands declare whether they run on the caller
      thread, the main loop or the core thread; the dispatcher performs the
      handoff and returns a status code. Unknown or malformed requests return a
      structured error, never a crash.
      *Status:* CALLER/MAIN declarations and the main-loop handoff exist;
      current handlers stay CALLER because their internals already queue their
      work on the main loop. The inline MAIN path is tested; the queued branch
      has no product caller yet.
- [x] **A3. In-process transport.** Replace the growing flat ABI surface with
      `xgrid_core_command(request, response)` plus a small lifecycle
      set (`start`, `stop`, `join`). Keep the old exports as thin shims for one
      release; mark them deprecated in `abi-baseline.json`.
      *Status:* playback, snapshot, disc, memory unit, screenshot and
      statistics reads go through `xgrid_core_command`. Only
      `xgrid_core_is_paused` remains a direct state query. The stats tick
      interval has an ABI setter for the in-process host; the control channel
      uses `STATS_SUBSCRIBE`, and folding the setter into the dispatcher is the
      remaining A3 cleanup.
- [x] **A4. Loopback transport.** Rework `xgrid-control.c` to decode its text
      lines into A2 requests instead of its own `strcmp` ladder. Keep the
      token handshake and the port file.
      *Status:* every command (`PING`, `PAUSE`, `STEP`, `SPEED`, `SCREENSHOT`,
      `STOP`, `SNAPSHOT`, `DISC`, `XMU`, `STATS`, `STATS_SUBSCRIBE`, `EVENTS`,
      `CONFIG`) executes through the context dispatcher; the line parser
      remains the transport's syntax decoder.
- [x] **A5. Event stream.** A bounded event queue (`log`, `state`, `renderer`,
      `crash`, `config`) with a drop policy, a stable code and a sequence
      number. The TCP transport writes JSON lines; the in-process transport
      delivers through a callback. One event schema for both.
      *Status:* the ring is context-owned, the in-process callback and three
      ABI calls exist; start/stop, config, notification/error, stats ticks and
      renderer fallback events emit; the control channel returns the ring as a base64
      JSON array through `EVENTS <sequence>`. The crash handler writes one
      durable `type: 3` JSON event beside the dump; the in-memory ring cannot
      survive the process. The shell client is complete (A7).
- [ ] **A6. HTTP/JSON transport (optional).** A loopback HTTP listener that
      maps `POST /command` and `GET /events` onto A2/A5. Same token auth, same
      schema; no second implementation.
- [x] **A7. Shell client.** One transport-agnostic client in
      `src/XGrid.Core.Xemu` used by both `XemuInProcessCore` and
      `XemuCoreProcess`; command payloads are defined once.
      *Status:* the in-process transport subscribes to the event ring and the
      separate process polls `EVENTS <sequence>`; both mirror events into
      Serilog and Activity.
- [x] **A8. Settings precedence.** Define and test the order
      (launch args > ABI command > environment > TOML > defaults) and expose
      the effective configuration as a `config` event.
      *Status:* `settings/xgrid-settings.c` resolves the runtime settings in
      that order: `-xgrid-config key=value`, `CONFIG SET`/the ABI setters,
      `XGRID_*`, the TOML feed from `xemu-settings` and the built-in defaults.
      `CONFIG` returns the effective JSON; one `config` event per key reports
      its value and source.
- [x] **A9. Protocol tests.** A table-driven C test for decode/validate and a
      managed test that runs the same command sequence over both transports.
      *Status:* `tests/unit/test-xgrid-command.c` covers ping, unknown id,
      bad version, argument bounds, handler execution, NULL input, duplicate
      registration and independent registries; `tests/unit/test-xgrid-events.c`
      covers codes, JSON, the log helper and independent rings. Settings,
      context and lifecycle have their own native tests. `scripts/event-check.ps1`
      covers the event stream end to end through the shell.

**Acceptance:** pause/step/speed, snapshots, disc change, memory units,
screenshots and stats work over the in-process and TCP transports with one
implementation; no new env var or transport is needed for a new feature. The
stats tick setter is the temporary in-process ABI exception noted in A3.

## B. Renderer-neutral frame sink

**Goal:** the core presents one frame contract regardless of the NV2A backend.

- [x] **B1. Frame surface type.** `xgrid-core/display/xgrid-frame.h`:
      native handle(s), kind (GL texture, Vulkan image, DXGI shared texture,
      memory), format, size, orientation, colour space, fence and owner.
- [x] **B2. Sink vtable.** `submit`, `acquire`, `release`, `resize`,
      `shutdown`. The display path calls only this interface.
      *Status:* `xgrid_frame_sink` receives the surface for presentation and
      screenshots; the GL sink lives in `ui/xemu.c`. The Vulkan sink lives in
      `ui/xemu-vk-present.cc` over the same contract.
- [x] **B3. GL backend.** Publish its display texture as a frame surface;
      remove `GLuint` from the renderer ops.
- [~] **B4. Vulkan backend.** Publish the Vulkan image directly (Win32
      handle, X11 DRI3/DMABUF, macOS IOSurface later); delete the
      `glTexStorageMem2DEXT` bridge in `vk/display.c`.
      *Status:* the bridge is gone. The frame surface is version 2 with a
      Vulkan description; `pgraph_vk_get_display_frame()` publishes the
      `VkImage` and `pgraph_vk_read_display_pixels()` reads it back for
      screenshots and the headless sink. The Vulkan sink compiles the shared
      GLSL filter body and runs it in its own render pass (including FSR) with
      the DAC palette in a uniform block. The Win32 swapchain runs in the
      separate game window, the picture is upright, and a windowed 3D run
      loads the Khronos validation layer with explicit synchronization
      validation without validation errors. A Vulkan launch creates no GL
      context, initializes only the Vulkan renderer, and uploads VGA/2D frames
      into the Vulkan display image. Headless readback runs on the presenter
      queue, and VGA frames stay in the frame mailbox until the host releases
      them. The display pass is submitted with a display fence; the presenter
      and headless readback wait on it instead of the renderer draining the
      queue, and the VGA staging buffer is reused only after the fence. The
      presenter signals a semaphore ring that the renderer waits on before it
      overwrites the display image, and SPIR-V 1.6 discard shaders enable
      `shaderDemoteToHelperInvocation`; GL releases one pass later on its own
      fence instead of calling `glFinish()`. A fixed-scene GL/Vulkan screenshot
      comparison exists and passes for a tested title on the Windows host. The
      presenter now creates Win32, X11, Wayland and MoltenVK Metal surfaces from
      the SDL window; a Vulkan build no longer requires the unused external
      memory/semaphore device extensions. The Linux X11 and Wayland runs load
      the Khronos layer with explicit synchronization validation and present a
      windowed 3D frame with no validation errors; that pass found and fixed a
      missing `TRANSFER_SRC` usage and unsynchronized queue use when the device
      exposes only one queue. A PRESENTING submit now stays in flight: the
      display pass queues behind it on the same queue and the next
      command-buffer use reaps the fence, so the 3D flip no longer drains the
      renderer. A Vulkan device-creation failure restarts the launch with
      OpenGL from the shell. The macOS MoltenVK run creates the Metal surface
      and presents the VGA/2D boot frame, but MoltenVK's portability subset
      blocks the 3D path (triangle fans, image-view swizzle and a 96-sampler
      cap), so macOS stays on OpenGL. Remaining: long-run stability and those
      portability gaps. The D3D11 bridge and embedding experiments are
      withdrawn.
- [~] **B5. Presentation filters.** Move the filter/colour/geometry pass
      behind the sink so each backend runs it in its own API; the GL
      implementation keeps `ui/xemu-present.cc` as the reference.
      *Status:* one GLSL filter body is shared; the Vulkan sink compiles it
      with a Vulkan prologue and a uniform block (DAC palette included) and
      runs it in its own render pass, including the FSR intermediate target.
      The separate-window Vulkan path uses the Vulkan pass; GL keeps the
      reference GL pass. Filter-output parity is measured by the headless
      screenshot comparison in `scripts/frame-parity-check.ps1`; the Windows
      test host produces identical captures for a tested title.
- [x] **B6. Frame mailbox.** A single-slot mailbox with a fence replaces the
      `framebuffer_in_use` handshake and the `pfifo_kick` round trip in
      `pgraph.c`; a late frame is dropped, not waited on.
      *Status:* acquire consumes the published frame, so the host asks for a
      new render instead of re-presenting a stale one; `test-xgrid-mailbox`
      covers acquire/drop/abort and independent mailboxes.
- [x] **B7. Screenshots and thumbnails.** They read the frame surface through
      the sink, not a GL texture name.
      *Status:* GL frames use `xemu_present_save_screenshot`; Vulkan frames are
      read back and encoded through `xemu_present_save_rgb`. Save-state
      thumbnails still use the GL path.
- [~] **B8. Platform presenters.** `host/window` implementations for Windows
      (DXGI), X11, Wayland and macOS; embedding is a presenter feature.
      *Status:* the product uses separate game windows like RPCS3. Windows
      presents OpenGL through DXGI and Vulkan through its own Win32 swapchain;
      the Vulkan presenter creates X11, Wayland and MoltenVK Metal surfaces
      from the SDL window, and Linux and macOS keep the core's top-level SDL
      window. Linux X11 and Wayland are verified with a windowed Vulkan 3D
      frame and explicit synchronization validation. macOS creates the Metal
      surface and presents the VGA/2D frame; its 3D path is blocked by the
      MoltenVK portability subset, so the macOS product remains OpenGL. The
      `host/window` abstraction and child-window embedding are parked; the
      overlay and D3D11 bridge experiments were withdrawn.

**Acceptance:** Vulkan presents without initializing a GL display path; the
same frame hash and filter output as OpenGL for a fixed scene; screenshots
match across backends.

## C. Context and lifecycle

**Goal:** the core is created, configured, run and destroyed explicitly.

- [x] **C1. Context.** `xgrid-core/context/xgrid-context.h` with settings,
      machine, display, input, command dispatcher, event queue and effective
      configuration. Host audio drivers remain behind F2.
      *Status:* the context owns the command registry, event ring, settings
      resolver, display sink, input sink and active machine, and registers the
      process-wide effective configuration. Transports, events, settings, both
      sinks, PGRAPH and the settings readers use it. The APU monitor is machine
      state; the WASAPI/DirectSound backends are host state behind the host
      audio interface for F2.
- [x] **C2. Lifecycle split.** Split `xemu_run()` into
      `parse → configure → create → run → stop` in `xgrid-core/lifecycle/`.
      `xemu_run()` becomes a thin adapter for the standalone binary and the
      in-process ABI.
      *Status:* `xgrid_lifecycle_run()` owns the order, failure event and
      stop-on-failure. `xemu_run()` supplies the five host callbacks and
      returns their exit status; the callbacks remain in `ui/xemu.c` because
      they touch the SDL window and static display helpers.
- [x] **C3. Explicit renderer registry.** Register renderers by string id from
      the lifecycle code, not from constructors into a fixed enum; the
      manifest is generated from the same table.
      *Status:* the constructors are gone. `pgraph.c` owns one static
      `renderers[]` table, and `nv2a_context_init()` initializes only the
      selected backend, so a Vulkan launch no longer creates GL or NULL
      contexts. The build runs `XGridCore -renderers` and writes that list into
      `xgrid-core.json`, so the manifest is generated from the same table.
- [x] **C4. Thread contract.** Document ownership (BQL, FIFO, render, present,
      audio) and add debug assertions at every boundary.
      *Status:* `docs/development/threading.md` owns the table and rules;
      snapshot and disc bottom halves assert `bql_locked()` in
      `xgrid-core/abi/xgrid-core.c`.
- [x] **C5. One machine per process.** Keep the policy, but enforce it in the
      context factory with a clear error instead of relying on QEMU globals.
      *Status:* `xgrid_context_claim_machine()` claims once per process;
      `xgrid_core_start` returns -1 and emits `code: 9` on a second attempt.
      `tests/unit/test-xgrid-context.c` covers the policy across context
      lifetimes.

**Acceptance:** the core can be constructed twice in a test process (the
second returns a clean policy error); no new file reads a global directly.

## D. Errors, logs and telemetry

**Goal:** one structured stream, consumed by the shell and the logs.

- [x] **D1. Event schema.** Level, subsystem, code, message and typed data;
      stable codes for known failures (device lost, missing firmware, bad
      disc, snapshot mismatch).
      *Status:* `XGridEvent.code` is a stable wire value; `value` carries the
      code-specific integer. Disc, snapshot, renderer fallback, crash,
      machine-claim and lifecycle failures emit codes. The event JSON and
      `CoreEvent` mirror them.
- [x] **D2. Core log bridge.** `fprintf(stderr)` in core modules becomes
      `xgrid_event_log()`; stderr remains a fallback sink.
      *Status:* `xgrid_event_log` formats, emits a log event and writes to
      stderr only when no in-process subscriber is registered. The control and
      input modules use it. The crash handler keeps direct writes because it
      runs after the process may already be corrupt.
- [x] **D3. Shell mirror.** Serilog and the Activity log consume the event
      stream; notifications stop being a separate path.
      *Status:* `XemuCoreSession.CoreEventReceived` in
      `src/XGrid.Frontend.Avalonia` carries the event object; the Activity log
      uses its level, and warning/error events become toasts. Core
      notifications already emit log events.
- [x] **D4. Crash events.** The crash handler emits one `crash` event with the
      dump path before terminating.
      *Status:* the event is written as a durable JSON sidecar beside the dump
      (`type: 3`, `level: 2`, `code: 8`); the in-memory ring cannot survive the
      crashing process.
- [x] **D5. Stats cadence.** The shell subscribes at a chosen rate; no
      per-frame polling from the host.
      *Status:* `STATS_SUBSCRIBE` selects the core tick interval. The core
      emits one `stats tick` event when it elapses, and the shell refreshes the
      status bar from that event instead of polling `STATS` on the UI timer.

**Acceptance:** a single test can assert on events for a failed launch,
a renderer fallback and a crash, without scraping stderr.

## E. Media ownership

**Goal:** the core is the only product parser of Xbox media.

- [x] **E1. Probe command.** `media.probe` returns disc format, XBE metadata
      (title id, name, region, version), update partition and multi-disc
      hints.
      *Status:* `xgrid-core/media/` parses the XDVDFS root table and the XBE
      certificate over any disc driver; the `MEDIA` command (`MEDIA PROBE`
      over the control channel) returns one JSON object. `partitionOffset`
      and `leadingPartition` report the retail XGD lead-in area, and
      `discNumber`/`multiDisc` the certificate's disc hint.
      `test-xgrid-media` covers the parser, a synthetic ISO through the block
      layer, the XGD offset, AVL/sentinel tables, truncation and JSON
      escaping.
- [x] **E2. Browser command.** `media.browse` lists XDVDFS/FATX entries for
      the shell's library and memory-card pages.
      *Status:* `MEDIA BROWSE <path> [index...]` lists one directory over the
      same block-layer open as a probe. It detects FATX by the superblock and
      reads memory-unit images; otherwise it finds the XDVDFS
      volume at the retail offsets. Each index selects an entry from the
      previous listing (up to four levels), the response caps at 4096 entries
      with a `truncated` flag, and failures still return one JSON object. The
      reader rejects out-of-range indices, files selected as directories,
      corrupt XDVDFS tables and looping FATX chains.
- [ ] **E3. Shell migration.** The shell uses E1/E2 for product behavior; the
      managed `XGrid.Xbe`/`XGrid.XboxFs` readers remain the test oracle.
- [ ] **E4. Cache.** One content-addressed cache for probe results, keyed by
      file size, timestamp and a header hash.

**Acceptance:** no shell code path parses an ISO/XBE for product behavior;
the oracle tests still compare both implementations.

## F. Host isolation

**Goal:** portability is a property of the tree, not a build flag.

- [~] **F1. `host/window`.** Embed, resize, fullscreen, focus, present. Move
      `win32-dxgi-present.cc`, the X11 reparent path and the future Wayland
      subsurface behind it.
      *Status:* `xgrid-core/window/xgrid-host-window.h` is the host window
      contract and `ui/xemu.c` implements it. The Vulkan presenter asks for
      Win32/X11/Wayland/Metal handles, the video driver and the pixel size; the
      DXGI presenter uses the same handle and size path; fullscreen, focus,
      title and visibility helpers exist. The legacy shell embedder and the
      Wayland subsurface path are still outside the contract, and the platform
      presenter sources remain under `ui/`.
- [x] **F2. `host/audio`.** WASAPI, DirectSound, SDL and WAV behind one
      device interface; the QEMU mixer stays.
      *Status:* `xgrid-core/audio/xgrid-host-audio.*` is the host stream
      interface and `xgrid-host-audio-device.*` is the output-device interface
      over the selected QEMU backend. The APU monitor's pacing clock, its QEMU
      output voice and the Xbox Live Communicator headset use them, so `hw/`
      no longer includes SDL or QEMU audio types for audio. The default backend
      handle is owned by the core context. The QEMU mixer and the
      WASAPI/DirectSound/SDL/WAV drivers stay behind the host interface; their
      driver registry and priority lists are internal to `audio/` and are not
      visible to `hw/`.
- [x] **F3. `host/input`.** One shared-memory transport on all platforms and
      one pad interface; XInput/SDL are implementations, not branches in the
      sink.
      *Status:* the shell publishes `HostPad` records through `IHostPadReader`
      (XInput or SDL) and the portable XGD section. The core reads the same
      `XGridHostPad` record through `xgrid-host-input.*`: the shared sink is
      built in and the SDL backend registers as a fallback source. Controller
      updates and rumble dispatch no longer branch on XInput/SDL in the sink;
      the source choice lives in the host input module. `test-xgrid-host-input`
      covers the source dispatch.
- [~] **F4. Include check.** A CI rule that `hw/` and `system/` do not include
      `<windows.h>`, `<X11/*>`, `<Cocoa/*>` or `<SDL3/*>` outside `host/`.
      *Status:* `.github/scripts/host_include_check.py` scans `hw/` and
      `system/`, ignores comments, and fails on a new platform include or a
      stale baseline entry; the native-core CI job runs it. Three existing SDL
      includes are recorded in `.github/scripts/host-include-baseline.json`
      (the macOS GL debug loader, the vendored offscreen GL helper and
      `system/main.c`). The APU monitor and USB headset no longer include SDL;
      the remaining work is to move the GL debug/offscreen call sites behind the
      GL loader and the entry point behind `host/window`, then empty the
      baseline.

**Acceptance:** a Linux build compiles with no Windows SDK include path and
vice versa; the check fails on a violation.

## G. Reliability and safety

- [~] **G1. Parser fuzzing.** XBE certificate/sections, FATX directories,
      XDVDFS, ZAR, CHD and CCI; short CI corpus and a nightly longer pass.
      *Status:* the directory readers now reject a declared size that exceeds
      the file before allocating: ZAR directory tables are bounded by the file
      and a 64 MiB table limit, FATX entries by the partition data area, XDVDFS
      entries by the image length, and XBE section totals by the image size.
      Regression tests cover oversized tables/entries, truncation and the
      existing malformed cases. A corpus fuzz pass, CHD/CCI targets and the
      nightly run remain.
- [~] **G2. Golden render tests.** Deterministic scene per backend with a
      frame hash; GL and Vulkan must match within a tolerance.
      *Status:* the headless `--guest-frames` limit plus `--screenshot` captures
      the same guest frame on both backends, and
      `scripts/frame-parity-check.ps1` compares the PNG SHA-256 and picture
      diff. It passes byte-for-byte for a tested title on Windows. A
      dedicated deterministic scene, recorded per-backend anchors and a CI job
      remain.
- [~] **G3. Crash dumps everywhere.** Windows minidump (done), Linux/macOS
      core dump or backtrace, symbolized and attached to the event stream.
      *Status:* Windows writes a minidump, summary and JSON event; POSIX writes
      a backtrace summary and JSON event. Symbolization and host-side attach
      are still pending.
- [ ] **G4. Soak.** Snapshots, disc changes and renderer switches over a long
      run with bounded memory.

## H. Packaging and release

- [x] **H1. Dependency audit.** After the D3D11 removal, drop `d3dcompiler`
      from the Windows runtime notes and verify no package references it.
      *Status:* the native build script no longer probes `CONFIG_D3D11`, the
      notices no longer claim `d3dcompiler_47.dll`, and `package-verify.ps1`
      rejects a stale notices line or a shipped `d3dcompiler`/`d3d11.dll`.
- [ ] **H2. Signing.** Code-sign the Windows executables and installer;
      document the SmartScreen/Gatekeeper path.
      *Status:* not started for Windows. The macOS DMG build ad-hoc signs the
      app and dylibs (`codesign --sign -`) and the release verifies that
      signature; there is no Developer ID signature or notarization, and no
      Windows signing step.
- [x] **H3. SBOM.** Keep CycloneDX per RID and the `osv-scanner` pass green.
      *Status:* `release.yml` generates the native CycloneDX SBOM and runs
      `osv-scanner` on the source and native manifests.
- [ ] **H4. CI parity.** Same gates for Windows x64/ARM64, Linux x64/ARM64
      and macOS arm64; native core build plus managed tests.
      *Status:* `ci.yml` runs hosted `ubuntu-latest` and `windows-latest` plus
      self-hosted Linux/Windows jobs. There is no macOS job and no hosted
      ARM64 job in `ci.yml`.

---

## Checkpoint status

| Area | Done | In progress | Not started |
| --- | --- | --- | --- |
| A. Protocol | A1–A5, A7–A9 | — | A6 (optional HTTP) |
| B. Frame sink | B1–B3, B6, B7, Windows parity | B4, B5, B8 | — |
| C. Context/lifecycle | C1, C2, C3, C4, C5 | - | - |
| D. Events/logs | D1–D5 | — | — |
| E. Media | E1, E2 | — | E3–E4 |
| F. Host isolation | F2, F3 | F1, F4 (gate with three recorded SDL exceptions) | — |
| G. Safety | — | G1 (size bounds), G2 (Windows fixed-scene capture), G3 (Windows/POSIX reports exist) | G4 |
| H. Release | H1, H3 | — | H2, H4 |

Verified against the local tree: A2/A4 dispatch through the context registry
(`control/xgrid-control.c`), A5 events and A9 tests exist under
`xemu/tests/unit/`, C2 phases exist in `lifecycle/xgrid-lifecycle.c`, C5 is
covered by `test-xgrid-context`, D4/G3 live in `diagnostics/xgrid-crash.c`,
E1/E2 live in `media/xgrid-media*.c` and are covered by `test-xgrid-media`,
F4 is enforced by `.github/scripts/host_include_check.py`, and H1/H3 are
enforced by `scripts/package-verify.ps1` and `release.yml`.

B4/B5/B8 stay in progress until the macOS MoltenVK portability gaps and the
Linux/dedicated-scene parity run land. The Win32 and Linux X11/Wayland Vulkan
swapchains, the macOS Metal surface and VGA frame, GL-free startup, VGA upload,
the synchronization-valid 3D present path, both present fences, the
non-draining PRESENTING submit, the shell's OpenGL fallback and the Windows
fixed-scene screenshot comparison are already in the product path.

## Order of work

1. **Vulkan validation and parity** - explicit synchronization validation is
   clean on Windows and on Linux X11/Wayland; the fixed-scene GL/Vulkan
   screenshot check passes for a tested title. Add the macOS MoltenVK
   portability gaps, a CI job and a dedicated deterministic scene to finish the
   functional B4/B5 path.
2. **Present handoff and renderer performance** - the Vulkan display pass and
   the GL present are fenced, the presenter returns the display image through a
   semaphore ring, and the PRESENTING submit no longer drains the 3D work. Next:
   surface-to-texture, deferred ZPASS and state pruning. This affects every
   game.
3. **F1 host window** - the contract is in place and both presenters use it;
   move the legacy shell embedder and Wayland subsurface behind it and relocate
   the platform presenter sources. The include baseline has only the GL/entry
   exceptions.
4. **E, F1/F4, G, H** - the shell migration onto core media probing and
   browsing, the remaining host boundaries, safety and release work.

## Definition of done

A checkpoint is done when:

- the code builds with warnings as errors;
- a test covers the new contract, not only the happy path;
- the ABI, manifest or schema baselines are updated in the same change;
- `docs/` and `wiki/` describe the behavior;
- upstream edits have a patch record in `xemu/xemu-patches/`;
- the package gate passes for release-affecting changes;
- `scripts/git-audit.ps1` prints `CLEAN` and the change is pushed to `origin`.

## Non-goals

- Re-implementing the emulator in the shell.
- A user interface in the core.
- A Direct3D backend (removed; Vulkan covers Windows).
- A second command implementation per transport.
- A per-frame picture path through the shell.
