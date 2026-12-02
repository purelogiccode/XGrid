# Modernize the core

The core is now headless: the Avalonia shell owns every window, menu and
overlay, and the core owns emulation, rendering, filtering and the picture.
This file is the architecture roadmap for the core after that split. It is
ordered by leverage, and each checkpoint is independently landable with tests,
docs and provenance in the same change.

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
  (line-based control channel). Settings arrive as TOML, CLI flags,
  environment and ABI calls.
- `xemu_run()` mixes argument parsing, settings, SDL/GL setup, machine
  construction and the main loop.
- Presentation is GL-shaped: `get_framebuffer_surface()` returns a `GLuint`,
  Vulkan shares its output into a GL texture, and the filters live in
  `ui/xemu-present.cc`.
- State is global and single-instance: `g_nv2a`, `g_config`, constructor-based
  renderer registration.
- Errors, logs and telemetry use four unrelated paths (`Error**`, stderr,
  Serilog, crash files).

---

## A. One command and event protocol

**Goal:** every host operation has one request type and one event type; every
transport is a codec over the same dispatcher.

- [x] **A1. Schema.** `xgrid-core/protocol/xgrid-protocol.h`: protocol
      version, command ids, request/response payloads, event payloads. Fixed
      width integers, no pointers in wire structs; strings are length-prefixed
      UTF-8. Document the compatibility rule: additive fields only, version
      bump for incompatible changes.
- [x] **A2. Dispatcher.** `xgrid-core/command/xgrid-command.c`: a static
      command table `{id, name, validate, execute, thread}`. Commands declare
      whether they run on the caller thread, the main loop or the core thread;
      the dispatcher performs the handoff and returns a status code. Unknown or
      malformed requests return a structured error, never a crash.
      *Status:* CALLER/MAIN declarations and the main-loop handoff exist;
      current handlers stay CALLER because their internals already queue their
      work on the main loop. The inline MAIN path is tested; the queued branch
      has no product caller yet.
- [x] **A3. In-process transport.** Replace the growing flat ABI surface with
      `xgrid_core_command(handle, request, response)` plus a small lifecycle
      set (`create`, `start`, `stop`, `destroy`). Keep the old exports as thin
      shims for one release; mark them deprecated in `abi-baseline.json`.
      *Status:* every host operation (playback, snapshot, disc, memory unit,
      screenshot and statistics) goes through `xgrid_core_command`. Only
      `xgrid_core_is_paused` remains a direct state query.
- [x] **A4. Loopback transport.** Rework `xgrid-control.c` to decode its text
      lines into A2 requests instead of its own `strcmp` ladder. Keep the
      token handshake and the port file.
      *Status:* every command (`PING`, `PAUSE`, `STEP`, `SPEED`, `SCREENSHOT`,
      `STOP`, `SNAPSHOT`, `DISC`, `XMU`, `STATS`) executes through the
      dispatcher; the line parser remains the transport's syntax decoder.
- [x] **A5. Event stream.** A bounded event queue (`log`, `stats`, `error`,
      `renderer`, `crash`, `state`) with a drop policy and a sequence number.
      The TCP transport writes JSON lines; the in-process transport delivers
      through a callback. One event schema for both.
      *Status:* the ring, in-process callback and three ABI calls exist;
      start/stop and notification/error events emit; the control channel
      returns the ring as a base64 JSON array through `EVENTS <sequence>`.
      The crash handler writes one durable `type: 3` JSON event beside the
      dump; the in-memory ring cannot survive the process. The shell client is
      complete (A7).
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
      bad version, argument bounds, handler execution, NULL input and duplicate
      registration; `scripts/event-check.ps1` covers the event stream end to
      end through the shell.

**Acceptance:** pause/step/speed, snapshots, disc change, memory units,
screenshots and stats work over the in-process and TCP transports with one
implementation; no new env var or export is needed for a new feature.

## B. Renderer-neutral frame sink

**Goal:** the core presents one frame contract regardless of the NV2A backend.

- [x] **B1. Frame surface type.** `xgrid-core/display/xgrid-frame.h`:
      native handle(s), kind (GL texture, Vulkan image, DXGI shared texture,
      memory), format, size, orientation, colour space, fence and owner.
- [x] **B2. Sink vtable.** `submit`, `acquire`, `release`, `resize`,
      `shutdown`. The display path calls only this interface.
      *Status:* `xgrid_frame_sink` receives the surface for presentation and
      screenshots; the GL sink lives in `ui/xemu.c`. A Vulkan sink registers
      the same contract.
- [x] **B3. GL backend.** Publish its display texture as a frame surface;
      remove `GLuint` from the renderer ops.
- [ ] **B4. Vulkan backend.** Publish the Vulkan image directly (Win32
      handle, X11 DRI3/DMABUF, macOS IOSurface later); delete the
      `glTexStorageMem2DEXT` bridge in `vk/display.c`.
- [~] **B5. Presentation filters.** Move the filter/colour/geometry pass
      behind the sink so each backend runs it in its own API; the GL
      implementation keeps `ui/xemu-present.cc` as the reference.
      *Status:* the GL filter/present pass runs behind the GL sink; a Vulkan
      sink has no filter pass yet.
- [x] **B6. Frame mailbox.** A single-slot mailbox with a fence replaces the
      `framebuffer_in_use` handshake and the `pfifo_kick` round trip in
      `pgraph.c`; a late frame is dropped, not waited on.
- [x] **B7. Screenshots and thumbnails.** They read the frame surface through
      the sink, not a GL texture name.
- [ ] **B8. Platform presenters.** `host/window` implementations for Windows
      (DXGI), X11, Wayland and macOS; embedding is a presenter feature.

**Acceptance:** Vulkan presents without initializing a GL display path; the
same frame hash and filter output as OpenGL for a fixed scene; screenshots
match across backends.

## C. Context and lifecycle

**Goal:** the core is created, configured, run and destroyed explicitly.

- [~] **C1. Context.** `xgrid-core/context/xgrid-context.h` with settings,
      machine, display, input, audio, command dispatcher and event queue.
      Replace `g_nv2a`/`g_config` reads module by module; a temporary global
      pointer keeps the transition buildable.
      *Status:* the context exists with slots for those subsystems and owns the
      command registry, event ring and settings resolver. Transports, events
      and settings use it; machine, display, input and audio still use their
      globals.
- [x] **C2. Lifecycle split.** Split `xemu_run()` into
      `parse → configure → create → run → stop` in `xgrid-core/lifecycle/`.
      `xemu_run()` becomes a thin adapter for the standalone binary and the
      in-process ABI.
      *Status:* `xgrid_lifecycle_run()` owns the order, failure event and
      stop-on-failure. `xemu_run()` supplies the five host callbacks and
      returns their exit status; the callbacks remain in `ui/xemu.c` because
      they touch the SDL window and static display helpers.
- [ ] **C3. Explicit renderer registry.** Register renderers by string id from
      the lifecycle code, not from constructors into a fixed enum; the
      manifest is generated from the same table.
- [x] **C4. Thread contract.** Document ownership (BQL, FIFO, render, present,
      audio) and add debug assertions at every boundary.
      *Status:* `docs/development/threading.md` owns the table and rules;
      snapshot and disc bottom halves assert `bql_locked()`.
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
      code-specific integer. Disc, snapshot, renderer fallback and crash
      failures emit codes. The event JSON and `CoreEvent` mirror them.
- [x] **D2. Core log bridge.** `fprintf(stderr)` in core modules becomes
      `xgrid_event_log()`; stderr remains a fallback sink.
      *Status:* `xgrid_event_log` formats, emits a log event and writes to
      stderr only when no in-process subscriber is registered. The control and
      input modules use it. The crash handler keeps direct writes because it
      runs after the process may already be corrupt.
- [x] **D3. Shell mirror.** Serilog and the Activity log consume the event
      stream; notifications stop being a separate path.
      *Status:* `XemuCoreSession.CoreEventReceived` carries the event object;
      the Activity log uses its level, and warning/error events become toasts.
      Core notifications already emit log events.
- [x] **D4. Crash events.** The crash handler emits one `crash` event with the
      dump path before terminating.
      *Status:* the event is written as a durable JSON sidecar beside the dump
      (`type: 3`, `level: 2`, `code: 8`); the in-memory ring cannot survive the
      crashing process.
- [ ] **D5. Stats cadence.** The shell subscribes at a chosen rate; no
      per-frame polling from the host.

**Acceptance:** a single test can assert on events for a failed launch,
a renderer fallback and a crash, without scraping stderr.

## E. Media ownership

**Goal:** the core is the only product parser of Xbox media.

- [ ] **E1. Probe command.** `media.probe` returns disc format, XBE metadata
      (title id, name, region, version), update partition and multi-disc
      hints.
- [ ] **E2. Browser command.** `media.browse` lists XDVDFS/FATX entries for
      the shell's library and memory-card pages.
- [ ] **E3. Shell migration.** The shell uses E1/E2 for product behavior; the
      managed `XGrid.Xbe`/`XGrid.XboxFs` readers remain the test oracle.
- [ ] **E4. Cache.** One content-addressed cache for probe results, keyed by
      file size, timestamp and a header hash.

**Acceptance:** no shell code path parses an ISO/XBE for product behavior;
the oracle tests still compare both implementations.

## F. Host isolation

**Goal:** portability is a property of the tree, not a build flag.

- [ ] **F1. `host/window`.** Embed, resize, fullscreen, focus, present. Move
      `win32-dxgi-present.cc`, the X11 reparent path and the future Wayland
      subsurface behind it.
- [ ] **F2. `host/audio`.** WASAPI, DirectSound, SDL and WAV behind one
      device interface; the QEMU mixer stays.
- [ ] **F3. `host/input`.** One shared-memory transport on all platforms and
      one pad interface; XInput/SDL are implementations, not branches in the
      sink.
- [ ] **F4. Include check.** A CI rule that `hw/` and `system/` do not include
      `<windows.h>`, `<X11/*>`, `<Cocoa/*>` or `<SDL3/*>` outside `host/`.

**Acceptance:** a Linux build compiles with no Windows SDK include path and
vice versa; the check fails on a violation.

## G. Reliability and safety

- [ ] **G1. Parser fuzzing.** XBE certificate/sections, FATX directories,
      XDVDFS, ZAR, CHD and CCI; short CI corpus and a nightly longer pass.
- [ ] **G2. Golden render tests.** Deterministic scene per backend with a
      frame hash; GL and Vulkan must match within a tolerance.
- [ ] **G3. Crash dumps everywhere.** Windows minidump (done), Linux/macOS
      core dump or backtrace, symbolized and attached to the event stream.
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
- [ ] **H3. SBOM.** Keep CycloneDX per RID and the `osv-scanner` pass green.
- [ ] **H4. CI parity.** Same gates for Windows x64/ARM64, Linux x64/ARM64
      and macOS arm64; native core build plus managed tests.

---

## Order of work

1. **A1–A4** (protocol, dispatcher, both transports) — the seam everything
   else plugs into.
2. **B1–B4** (frame surface, sink, GL/Vulkan backends) — removes the GL
   chokepoint.
3. **C1–C2** (context, lifecycle split) — makes the code testable.
4. **D1–D3** (events) and **A8** (settings precedence) — cheap, pervasive.
5. **E** (media), **F** (host isolation), **G** (safety), **H** (release).

## Definition of done

A checkpoint is done when:

- the code builds with warnings as errors;
- a test covers the new contract, not only the happy path;
- the ABI, manifest or schema baselines are updated in the same change;
- `docs/` and `wiki/` describe the behavior;
- upstream edits have a patch record in `xemu/xemu-patches/`;
- the package gate passes for release-affecting changes.

## Non-goals

- Re-implementing the emulator in the shell.
- A user interface in the core.
- A Direct3D backend (removed; Vulkan covers Windows).
- A second command implementation per transport.
- A per-frame picture path through the shell.
