# XGrid implementation plan

XGrid is the **Avalonia shell + native xemu 0.8.139 core**. This file is the
single product and core roadmap; it merges the former product plan with the
core modernization checkpoints. User documentation lives in `docs/`.

Status legend: `[x]` done, `[~]` in progress, `[ ]` not started.
Effort: **S** (days), **M** (weeks), **L** (months).

> **Current focus:** both transports (line and HTTP), the context-owned ABI
> state, media probe caching, recording/container tests, the renderer accuracy
> ports and the native CI gates are in. The remaining high-leverage work is
> media ownership (E3/E5), Linux/macOS renderer anchors (B12), the MoltenVK
> sampler cap (B11) and Windows signing (H2).

## 0. How the product is put together

- **One native core, two hosts.** An in-process DLL with a flat C ABI and a
  command dispatcher, and a separate process with a token-authenticated
  loopback control channel. Both dispatch the same command registry and
  poll/callback the same event ring.
- **The core owns every emulated pixel.** It opens its own top-level game
  window, runs the presentation filter and presents with its own swapchain.
  The shell never receives, copies, filters, overlays, scales or draws a frame.
  Child-window embedding is not part of the product because child windows
  cannot host the Vulkan swapchain.
- **The core is a service, not an application.** One binary, one command
  contract, no user interface. New host operations enter through the command
  dispatcher, not through a new export, environment variable or ad hoc channel.
- **Renderer-neutral pictures.** GL and Vulkan publish frames through one
  surface contract; presentation, filters, screenshots and recording do not
  assume GL.
- **Settings resolve in one order:** launch argument > command/ABI >
  environment > TOML > default. The effective values are available as JSON and
  `config` events.
- **Portable by construction.** `hw/` and `system/` never include a platform
  SDK. Windows, macOS, X11 and Wayland code lives behind the `host/window`,
  `host/audio`, `host/input` and `host/gl` interfaces.
- **One machine per process.** The in-process host is single-use; after the
  first launch the shell uses the separate process.
- **Upstream edits are patches.** Every edit to an existing upstream file is
  recorded in `xemu/xemu-patches/`; `References2/xemu-0.8.139` is the
  read-only baseline. New XGrid-native files are ordinary tracked files.

### 0.1 Current state

| Area | State |
| --- | --- |
| Shell | Avalonia desktop shell with Library, Game, Screenshots, Memory cards, Settings, Activity and About. The shell manages launches and never reads a frame. |
| Core hosting | In-process DLL first, separate process after the in-process machine has run; the loopback channel carries playback, snapshots, disc and memory units. |
| Presentation | The core opens its own window and presents through GL/DXGI or a Vulkan swapchain. Vulkan is GL-free at startup and uploads VGA/2D frames. |
| Media | ISO/XISO, CHD, CCI and ZArchive drivers in the core; `MEDIA PROBE`/`MEDIA BROWSE` return JSON. The shell still uses the managed readers for product paths (E3). |
| Input and audio | Four-pad shell input sink with rumble return; XInput on Windows, SDL3 on Linux/macOS; WASAPI, DirectSound, WAV and null audio backends. |
| Reliability | Windows minidumps and POSIX backtraces; crash marker and safe mode; atomic settings/card writes. Parser fuzzing and the WASAPI soak are in place. |
| Release | Five RIDs packaged and verified, unsigned archives, SBOM and `osv-scanner`; Windows signing and CI parity remain. |

The core is **xemu 0.8.139** (`aa54c34c`, October 2026). There is no newer
upstream release, but upstream `master` has 32 commits since the baseline; the
selective port is tracked in section 3.5.

## 1. Shipped

### 1.1 Application

- [x] Avalonia desktop shell: Game, Library, Settings, Memory cards, Activity
      and About.
- [x] Dark theme with accent palettes; menu, toolbar, log dock, status bar and
      toast messages.
- [x] Library scan of ISO/CHD/ZAR/XBE with title parsing and launch; multiple
      roots, recently played, optional online cover catalog, local covers and
      multi-disc `.m3u` playlists.
- [x] Settings tabs: System, Graphics, Audio, Input, Titles, Library,
      Appearance.
- [x] Keyboard and host-pad bindings (XInput on Windows, SDL3 on Linux and
      macOS) with capture, dead zones and trigger threshold.
- [x] Per-title overrides (memory, renderer, texture filtering, presentation
      filter) keyed by title ID or path.
- [x] Pause, resume and single-frame stepping; 4x fast-forward on Space.
- [x] Fullscreen Esc sequence: pause and leave fullscreen, then stop the game
      and show the library, then close the shell. The game window forwards Esc
      so the same sequence runs from either window.
- [x] Command-line launch switches, settings overrides, `--autostart`,
      `-fullscreen`, `--benchmark` and headless runs with console/JSON reports.
- [x] Disc swap and eject in both hosting modes.
- [x] Dedicated Screenshots page; core-side screenshots in both hosting modes.
- [x] First-run wizard with a shortcut sheet.
- [x] Controller assignment for players 1-4, with all four pad records
      published to the core.
- [x] Live statistics on the Activity page and status bar: present rate,
      average frame time, draw calls, VRAM, renderer and audio statistics. The
      core also draws the frame-rate and diagnostics overlays when the shell
      selects them.
- [x] Diagnostics v2: p50/p95/p99/1% low guest frame times, present-late
      counters, NV2A cache/shader counters, a size-negotiated stats ABI, a
      `STATS` control-channel command and headless-report fields.
- [x] Core-driven statistics cadence: `STATS_SUBSCRIBE` selects the tick and
      the shell refreshes the status bar from the event stream.
- [x] Separate game window for native presentation (RPCS3-style); the shell
      focuses it, the core draws in it. The embedding path is removed.
- [x] Tooltips on every interactive control in every window and page.
- [x] Serilog rolling logs, warning/error bug reports with environment and
      exception details, startup usage statistics and a GitHub update check.
- [x] Donationware banner with email-based donation verification.
- [x] Memory cards page: FATX card creation, attach/eject, browsing,
      import/export, folders, rename and delete.
- [x] Multi-page documentation for donations, accessibility, privacy, service
      endpoints, testing and code inspection, mirrored in `wiki/`.
- [x] XML documentation required for every public type and member; `Async`
      suffix on asynchronous methods.

### 1.2 Core integration

- [x] Core built from the tracked `xemu/` tree.
- [x] In-process hosting by default; separate-process fallback.
- [x] Core-owned frame sink and shell pad input sink.
- [x] Generated `xemu.toml` per launch.
- [x] Firmware, storage, RAM, AV pack, renderer, scale, filtering, aspect,
      audio and DSP settings.
- [x] Four save-state slots through the in-process ABI and the
      separate-process control channel.
- [x] One command-only host surface: ABI 3 keeps the lifecycle, event
      transport, crash directory and guest-memory fast path as flat exports;
      every feature request runs through `xgrid_core_command`.
- [x] Renderer capability manifest (`xgrid-core.json`).
- [x] Core-side `MEDIA PROBE` and `MEDIA BROWSE` over every disc driver,
      including FATX memory-unit listings. The shell still parses media with
      `XGrid.Xbe`/`XGrid.XboxFs`; that migration is E3 in section 3.2.
- [x] Review and test all graphic filters.
- [x] EEPROM profiles: `sys.eeprom` carries region, language and video
      standard; the core patches the EEPROM in place and preserves serial, MAC
      and keys. Auto region comes from the XBE certificate, auto language from
      the UI locale.
- [x] Colour and geometry controls: brightness, contrast, saturation, gamma,
      integer scaling and overscan after the DAC palette.
- [x] Vulkan and GL caches on disk, per title, with atomic writes and a global
      budget.
- [x] Guest memory access: RAM-only physical read/write and a polling FNV hash
      through the in-process ABI or the control channel, a 1 MiB transfer limit
      and range validation.
- [x] Per-title patch engine: user JSON patch files keyed by XBE title ID and
      certificate version, applied once through the guest memory API in either
      hosting mode.
- [x] Core-side recording, recording audio muxing and instant replay are in
      the product path; the render loop samples the frame sink after present
      (2.1).
- [x] Input recording and replay: four-pad `XGDI` stream with virtual-time
      offsets and guest frames in `.xgin` files.
- [x] XMU manager: attach/detach/list through a queued ABI, persisted through
      `[input.peripherals.*]`; the shell creates and browses 8 MB FATX cards.

### 1.3 Media and packaging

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

## 2. Fix now - regressions and red gates

These are ordered by user impact. Each item is one logical change with a test,
docs and provenance in the same commit.

### 2.1 Restore video recording and instant replay (P0, M)

**Status:** done. The render loop samples the frame sink after present, GL and
Vulkan readbacks both work, and `scripts/recording-audio-check.ps1` passes for
a 5-second capture and a saved replay (one H.264 stream plus one PCM track).

**Symptom.** Recording starts successfully, the UI shows it as active, but no
file appears. Saving a replay fails with "the replay ring has no encoded
frames."

**Cause.** `xgrid_record_add_frame()` (`xemu/xgrid-core/record/xgrid-record-mp4.c`,
and the AVI twin) has no caller. The hook lived in `xemu_hud_render()` in
`ui/xui/main.cc`, which was deleted with the ImGui removal (`e2972b99`). The
MP4/AVI writer is opened lazily on the first frame, so a recording with no
frames leaves no file. The shell still advertises recording because the ABI
exports exist (`SupportsRecording`).

**Fix.**

1. Extend `xgrid_frame_sink` with a renderer-neutral read operation, for
   example `bool (*read_rgba)(void *opaque, const XGridFrameSurface *frame,
   bool flip, uint8_t **pixels, int *width, int *height, int *stride)`.
2. Refactor the existing screenshot readback so screenshots and recording share
   the same read: GL uses `RenderFramebufferToRgb` in `ui/xemu-present.cc`;
   Vulkan uses the presenter/readback path that already feeds
   `pgraph_vk_read_display_pixels()`.
3. In the render loop in `ui/xemu.c`, after present, if
   `xgrid_record_wants_frame()` is true, read one RGB frame through the sink and
   pass it to `xgrid_record_add_frame()` with a monotonic timestamp. Do not add
   a shell path.
4. Add `tests/unit/test-xgrid-record.c` that starts a recording, feeds synthetic
   frames through the public recorder API, stops, and validates the container
   (one video stream, one audio stream, expected duration). Run
   `scripts/recording-audio-check.ps1` on a firmware-capable host and make it a
   release-candidate gate.
5. Update `docs/development/core.md`, `docs/guides/recording.md` and
   `xemu/xgrid-core/README.md` with the real hook.

**Acceptance.** A five-second recording produces one playable video stream and
one 48 kHz stereo PCM track; `Ctrl+F9` saves a playable replay; a Vulkan launch
records without creating a GL context; the shell never receives a pixel.

### 2.2 Green the dependency-manifest gate (P0, S)

**Status:** done. The check exits 0.

**Symptom.** `python .github/scripts/xemu_upstream_report.py --check` exits 1
with:

```
ERROR: imgui: location does not exist: xemu/subprojects/imgui.wrap
ERROR: implot: location does not exist: xemu/subprojects/implot.wrap
```

**Cause.** The ImGui/ImPlot wraps were deleted with the UI removal, but the
entries remain in `xemu/dependencies.json` (lines 87 and 97). CI runs this check
in the native-core job (`.github/workflows/ci.yml:125`).

**Fix.** Remove the two entries and their notes. Remove the stale
`xemu/subprojects/imgui` and `xemu/subprojects/implot` directories (git-ignored)
from build hosts. Refresh `xemu/msys2-packages.lock` only after reviewing the
package diff; the current lock records older GCC, GLib, SDL3, LZ4 and zstd than
this host, and SDL3 3.4.20 matches the upstream bump.

**Acceptance.** The check exits 0; `--publish` reports no missing component.

### 2.3 Record the remaining upstream edits (P0, S)

**Status:** done. `0097`-`0100` record the four files above plus the warning
cleanup and the archive-source edit; the tree-level check reports zero
unrecorded changes.

Four files differed from the pristine baseline but were not named in any patch
record:

- `version.rc` and `data/xemu_64x64.png` - XGrid branding.
- `hw/xbox/nv2a/debug.h` and `hw/xbox/nv2a/pgraph/profile.c` - the
  `mspf_us`, `frame_us` and `last_stall_time` fields added for diagnostics v2.

**Fix.** Added `0097-core-extended-stats.patch` for the NV2A statistics fields,
`0098-app-branding.patch` for the icon and version resource,
`0099-nv2a-build-warnings.patch` for the warning cleanup and
`0100-build-remove-imgui.patch` for the source archive. Keep the six-digit
sequence and the original notices; do not renumber existing records.

**Acceptance.** The tree-level provenance check in 2.11 reports zero
unrecorded upstream edits.

### 2.4 Clean up the native build after the host GL loader (P0, S-M)

**Status:** done. The duplicate declaration, the unused window helpers, the
missing returns and the lifecycle buffer are fixed; the native build has no
first-party uninitialized or return-type warning.

The host GL loader is committed as `0096-host-gl-loader.patch`:
`ui/xemu-gl-context.c`, `xgrid-core/gl/xgrid-host-gl.h`, the `gl/debug.c` lookup
change and an empty `.github/scripts/host-include-baseline.json`. The include
gate passes.

Now remove the remaining build noise:

- `pgraph_renderers_print` is declared in both
  `hw/xbox/nv2a/pgraph/pgraph.h:290` and `hw/xbox/nv2a/nv2a.h:38`; this produces
  49 `-Wredundant-decls` warnings per build. Keep one declaration.
- `xemu_get_window()` (`ui/xemu.c:418`) and `xemu_is_fullscreen()`
  (`ui/xemu.c:614`) are unused after the embedder removal. Delete them.
- Add explicit returns after `assert(0)` in the Vulkan default branches
  (`hw/xbox/nv2a/pgraph/vk/glsl.c:395`, `vk/texture.c:85`) or replace them with
  `g_assert_not_reached()`. A default branch that only asserts is undefined
  behavior when assertions are compiled out.
- Widen the `failure[256]` buffer in `xgrid-core/lifecycle/xgrid-lifecycle.c:66`
  or build it with `g_strdup_printf`; the current `"phase: message"` can
  truncate.
- Remove the `imgui` reference from `scripts/archive-source.sh`.

Optionally enable `-Werror` for `xgrid-core/` and the modified `ui/` targets,
not for the vendored subprojects.

**Acceptance.** `host_include_check.py` passes with an empty baseline; the
native build log contains no first-party warning; `git-audit.ps1` prints
`CLEAN`.

### 2.5 Remove the shutdown hang in MAIN command dispatch (P1, S-M)

**Status:** done. The dispatcher uses a 5-second timed semaphore, copies the
command and result into a refcounted request, and the display loop clears
`machine_running` before the control thread is joined.

**Symptom.** The control thread can block forever during shutdown.

**Cause.** `xgrid_command_registry_dispatch()` queues a bottom half and calls
`qemu_event_wait()` with no timeout (`xgrid-command.c:161-188`).
`machine_running` stays `true` until after the QEMU thread is joined
(`ui/xemu.c:2412`), while `xgrid_control_stop()` joins the control thread first
(`ui/xemu.c:2395`). A `MEDIA PROBE` or `MEDIA BROWSE` in flight in that window
queues work that never runs.

**Fix.** Use a timed wait (a `QemuSemaphore`, as `xgrid-memory.c` already does)
and return `XGRID_STATUS_NOT_RUNNING` on timeout. Clear `machine_running` as
soon as the display loop exits, before stopping the control channel. Add a
cancellation check in `control_run()` so a stopping control thread refuses new
work. Add a unit test that dispatches a `MAIN` command with a stopped loop and
asserts the timeout path.

**Acceptance.** Stopping the core with a media command in flight never hangs
the control thread, and the shell reports a clean stop.

### 2.6 Order the shared-memory handshakes (P1, S-M)

**Status:** done. Display publication has a release fence, the input pad uses a
seqlock, rumble uses an odd/even sequence, and the shell reads with the matching
barriers. The core tests cover the odd-sequence rejection.

The display and input sections were lock-free but relied on x86 store ordering
and ignored the sequence words.

- **Display.** `xgrid_display_publish()` writes the pixels and then the frame
  counter as a plain 64-bit store (`xgrid-display.c:535-536`, and the RGBA twin
  at `:579-580`). Add a `memory_order_release` fence before the counter store
  and an acquire load on the reader. Otherwise a Windows ARM64 or macOS arm64
  reader can see the new counter with stale pixels.
- **Input.** The shell writes fields and then the per-pad sequence word
  (`XemuInputSink.Write`), but the core copies 32 bytes and ignores the
  sequence (`xgrid-input-state.c:224`). Implement a seqlock read: read the
  sequence, read the record, read the sequence again, retry if it changed or
  is odd. On the writer side, increment before writing and write the final
  sequence last.
- **Rumble.** The core writes the strengths and then release-stores the
  sequence (`xgrid-input-state.c:275`). The shell reads the values and then the
  sequence; read the sequence before and after and retry on change.

**Acceptance.** A stress test with a 1 kHz writer and a reader on ARM64 finds
no torn pad or frame; the existing display-sink and input tests still pass.

### 2.7 Make command handlers reentrant (P1, S-M)

**Status:** done. `XGridCommandResult` carries an owner release callback; every
handler that returns JSON, a stats snapshot, a memory range or a hash allocates
its own payload and sets the release. The loopback transport releases after
writing the line, and the in-process transport copies the payload into
thread-local storage before releasing, so the caller can read it after return.
The scratch globals are gone, and the live control check exercises `EVENTS`,
`STATS`, `CONFIG` and memory on the same dispatcher.

**Acceptance.** No handler writes process-global scratch; concurrent dispatch
returns independent results.

### 2.8 Bound the ZAR sections (P1, S)

**Status:** done. Sections are capped at 64 MiB, checked against the archive
length, and the 64-bit footer fields are range-checked before the 32-bit cast.

`zar_read_section()` accepted up to 2 GiB and allocated before checking that the
section fit the archive (`xgridzar.c:95-103`). The footer fields at
`:219-238` were read as 64-bit values and truncated into `uint32_t` without a
range check. A corrupt or hostile archive could force a multi-gigabyte
allocation.

**Fix.** Before allocating, require `offset <= file_length` and
`size <= file_length - offset`; cap `records_size`, `name_size` and `tree_size`
at 64 MiB; reject a 64-bit value that does not fit the 32-bit field. Add
regression tests for huge/truncated sections.

**Acceptance.** A malformed footer fails with a clean error and bounded memory
use; the G1 corpus covers the case.

### 2.9 Make the GL context helper embed-safe (P2, S)

**Status:** done. Creation returns `NULL` and emits a renderer error instead of
exiting; destruction releases the SDL context and window. The GL and NULL
renderers guard a failed context.

`ui/xemu-gl-context.c` called `exit(1)` when the offscreen SDL window or GL
context could not be created (`:65-77`), which killed the shell process inside
the in-process host. `glo_context_destroy()` freed only the struct (`:95-100`)
and leaked the SDL window and GL context on every renderer restart.

**Fix.** Return `NULL` and emit `XGRID_EVENT_RENDERER` / code 2 instead of
exiting. Destroy the SDL GL context and window in `glo_context_destroy()`. Have
the caller report a renderer failure and use the existing OpenGL fallback.

**Acceptance.** A forced context-creation failure leaves the process alive and
reports one event; repeated init/destroy does not leak windows or contexts.

### 2.10 Remove dead picture paths and restore the overlays (P2, S)

**Status:** done. The GL-only thumbnail path is removed; new snapshots write an
empty thumbnail field and old ones are skipped without a GL context. The unused
window helpers, duplicate declaration and stale archive-source entries are
gone. The test-only pixel reader is internal. The frame-rate and diagnostics
overlays are drawn by the core (`ui/xemu-overlay.cc`) after the picture and
every presentation filter, so the settings, menu items and ABI commands are
live and the overlay never reaches a screenshot, a recording or the display
sink.

- **Save-state thumbnails.** `ui/xemu-thumbnail.cc` is GL-only,
  `xemu_snapshots_load_data()` calls `glGenTextures()` during listing with no
  context on Vulkan, and the Avalonia shell never consumes `gl_thumbnail`.
  Delete the thumbnail path, or move it behind the frame sink read from 2.1.
  Do not port the current code to Vulkan as-is.
- **Overlay toggles.** `present.fps-overlay` and `present.diagnostic-overlay`
  were documented no-ops. They are now drawn in the core's own window
  (`ui/xemu-overlay.cc`) after the picture and every presentation filter, and
  they never reach a screenshot, a recording or the display sink.
- **Shell-side frame reader.** `XemuDisplaySink.TryRead()` and
  `XemuDisplayFrame` are now internal and remain test-only; the public counter
  reader still serves headless runs. The product assembly exposes no frame
  path.
- **Unused symbols.** `xemu_get_window`, `xemu_is_fullscreen`, the duplicate
  `pgraph_renderers_print` declaration and the `imgui` line in
  `scripts/archive-source.sh`.

**Acceptance.** No unused first-party symbol; no shell product type exposes
pixels; the UI exposes only behavior that exists.

### 2.11 Add a tree-level provenance gate (P2, S)

**Status:** done. `.github/scripts/tree_provenance_check.py` compares the
tracked tree with the baseline, fails on an unrecorded edit, and runs in the
native-core CI job.

The per-file patch record is historical by design, and it silently drifted:
four upstream files were changed without a record. Add a check that compares
the tracked `xemu/` tree with `References2/xemu-0.8.139` (ignoring line
endings, build outputs, `subprojects/` and the release zip). Every changed
upstream file must be named in a patch record or listed in
`scripts/xemu-owned-paths.txt`.

**Acceptance.** The check fails on the four files in 2.3 and passes after they
are recorded; CI runs it beside `xemu-upstream-audit.ps1`.

### 2.12 Fix docs that describe removed code (P2, S)

**Status:** done for the named pages. The recording hook, patch range, counts,
quality gate and in-process fallback text now match the tree.

- `docs/reference/upstream-differences.md` said 60 changed files, 97
  `xgrid-core` files and "patches 0007-0055". The counts, range and recording
  status now match the tree.
- `docs/development/core.md:422` claimed the render loop read the picture back
  for recording before the hook was restored.
- `xemu/xgrid-core/README.md:110` pointed at `ui/xui/main.cc` for
  `xgrid_record_wants_frame()`; it now points at the frame sink.
- `MainWindowViewModel.cs:3723-3728` told the user that save states and pause
  were unavailable in the separate process, but `RemoteSaveStateService` and
  `RemotePlayback` exist; the toast is corrected.
- Any link to the old separate core roadmap now points at this file; that
  document no longer exists.

**Acceptance.** No documentation references a deleted file or a removed hook;
the UI text matches the implementation.

## 3. Core architecture and modernization

### 3.1 Principles

1. The core is a **service**, not an application: one binary, one command
   contract, no UI.
2. **One protocol.** In-process, loopback and any future HTTP transport call
   the same command dispatcher. No feature gets its own export, environment
   variable or ad hoc channel.
3. **Renderer-neutral pictures.** NV2A backends publish frames through one
   surface contract; presentation and filters do not assume OpenGL.
4. **No hidden globals.** New code receives a context; existing singletons are
   retired incrementally.
5. **Portable by construction.** `hw/` and `system/` never include a platform
   SDK; platform code lives behind host interfaces.
6. Emulation stays in the core; the shell never parses media for product
   behavior and never touches a frame.

### 3.2 Checkpoints

#### A. One command and event protocol

**Goal:** every host operation has one request type and one event type; every
transport is a codec over the same dispatcher.

- [x] **A1. Schema.** `xgrid-core/protocol/xgrid-protocol.h`: protocol version,
      command IDs, request/response payloads and event payloads. Fixed-width
      integers, no pointers in wire structs, length-prefixed UTF-8. Additive
      fields only; incompatible changes bump the version.
- [x] **A2. Dispatcher.** `xgrid-core/command/xgrid-command.c`: a table of
      `{id, name, validate, execute, thread}` owned by the context. Commands
      declare CALLER, MAIN or CORE; the dispatcher performs the handoff and
      returns a structured status. Unknown or malformed requests return an
      error, never a crash.
      *Status:* CALLER and MAIN declarations exist. The queued MAIN path has a
      product caller (`MEDIA`), the 5-second timeout from 2.5 and the
      queued-path test in `test-xgrid-context.c`.
- [x] **A3. In-process transport.** `xgrid_core_command(request, response)` plus
      the small lifecycle set (`start`, `stop`, `join`, `version`,
      `abi_version`) and the event transport is the surface. Playback,
      presentation, screenshots, recording, replay, input recording, snapshots,
      disc, XMU and statistics are commands; the per-feature flat exports are
      deleted and `XGRID_CORE_ABI_VERSION` is 3. The remaining flat calls are
      the crash directory, the event callback/ring, the lifecycle calls, the
      in-process guest-memory fast path and the core-side statistics tick hook,
      none of which is a host feature request.
      *Status:* done. The managed loader has no flat fallbacks, and
      `scripts/core-baseline.ps1` pins the reduced export list.
- [x] **A4. Loopback transport.** `xgrid-control.c` decodes text lines into A2
      requests instead of its own `strcmp` ladder. Token handshake and port
      file preserved. Every command (`PING`, `PAUSE`, `STEP`, `SPEED`,
      `SCREENSHOT`, `STOP`, `SNAPSHOT`, `DISC`, `XMU`, `STATS`,
      `STATS_SUBSCRIBE`, `EVENTS`, `CONFIG`, `MEDIA`, `WINDOW`) executes through
      the dispatcher.
- [x] **A5. Event stream.** A bounded 256-entry ring (`log`, `state`,
      `renderer`, `crash`, `config`) with a drop policy, stable code and
      sequence number. TCP writes JSON lines; the in-process transport
      delivers through a callback. The crash handler writes one durable
      `type: 3` JSON event beside the dump.
- [x] **A6. HTTP/JSON transport (optional).** `control/xgrid-http.c` binds a
      second random loopback port and writes it to `<port_file>.http`. It
      requires the same Bearer token, maps `POST /command` and
      `GET /events?after=N` through `xgrid_control_execute_line()` onto A2/A5,
      and adds `GET /health`. Request/body sizes are capped and one request is
      handled per connection. The live control check exercises the token, a
      command, the event array and a rejected token.
- [x] **A7. Shell client.** One transport-agnostic client in
      `src/XGrid.Core.Xemu` used by both `XemuInProcessCore` and
      `XemuCoreProcess`; command payloads are defined once.
- [x] **A8. Settings precedence.** Launch > command/ABI > environment > TOML >
      default, exposed as effective JSON and one `config` event per key.
- [x] **A9. Protocol tests.** Table-driven decode/validate tests, managed tests
      over both transports, the live control check and the recorder tests from
      2.1.
- [x] **A10. ABI handshake (new).** `xgrid_core_abi_version()` is exported and
      recorded in `abi-baseline.json`; the in-process loader refuses a core
      whose layout is newer than the shell understands and treats a missing
      export as an older core. `xgrid_core_version()` remains the release
      string, not the ABI contract.
- [x] **A11. Remote recording, replay, input recording and guest memory (new).**
      Added `RECORD`, `REPLAY`, `INPUT` and `MEMORY` commands. The separate-
      process host now implements `ICoreRecorder`, `ICoreInputRecording` and
      `ICoreMemory`; memory transfers are chunked into 8 KiB requests so they
      fit the 16 KiB control line, and the core validates every range. The
      remote path is covered by `CoreControlClientTests` and
      `scripts/remote-control-check.ps1`, which exercises the live channel.
- [x] **A12. Remote presentation settings (new).** `DISPLAY` commands carry the
      filter, colour, geometry, frame limit, frame skip and overlay flags, and
      speed uses the `SPEED` command. The separate-process host applies them
      live instead of waiting for the next launch.

**Acceptance:** pause/step/speed, snapshots, disc change, memory units,
screenshots, stats, recording, instant replay, input recording and guest memory
work over the in-process and TCP transports with one implementation; no new
environment variable or transport is needed for a new feature.

#### B. Renderer-neutral frame sink

**Goal:** the core presents one frame contract regardless of the NV2A backend.

- [x] **B1. Frame surface type.** `xgrid-core/display/xgrid-frame.h`: kind,
      format, flags (including flip), size, stride, fence, a memory pointer and
      the Vulkan description.
- [x] **B2. Sink contract.** The current `xgrid_frame_sink` has `present` and
      `save_screenshot`; the target adds an explicit acquire/release/resize
      lifecycle. The display path calls only this interface. The GL sink lives
      in `ui/xemu.c`; the Vulkan sink lives in `ui/xemu-vk-present.cc`.
- [x] **B3. GL backend.** Publishes its display texture as a frame surface;
      `GLuint` is gone from the renderer ops.
- [~] **B4. Vulkan backend.** Publishes the `VkImage` directly and reads it
      back for screenshots and headless runs. The external-memory/GL bridge is
      deleted. Win32, X11, Wayland and MoltenVK Metal surfaces exist; X11 and
      Wayland pass explicit synchronization validation. macOS presents the
      VGA/2D frame, fan draws are converted to indexed triangle lists, and
      texture component swizzles fall back to the pixel shader; the 3D path is
      still limited by the 96-sampler cap.
- [~] **B5. Presentation filters.** One GLSL filter body is shared; the Vulkan
      sink compiles it with a Vulkan prologue, a uniform block for the DAC
      palette and its own render pass, including FSR. GL keeps the reference
      pass. Fixed-scene GL/Vulkan captures match on the Windows host; the
      nightly CI job enforces the recorded scene.
- [x] **B6. Frame mailbox.** A single-slot mailbox with a fence replaces the
      `framebuffer_in_use` handshake and the `pfifo_kick` round trip; a late
      frame is dropped, not waited on.
- [x] **B7. Screenshots.** They read the frame surface through the sink, not a
      GL texture name. Vulkan readback feeds `xemu_present_save_rgb()`.
      Save-state thumbnails are still GL-only and unused by the shell; see 2.10.
- [~] **B8. Platform presenters.** Windows presents GL through DXGI and Vulkan
      through its own Win32 swapchain. The Vulkan presenter creates X11,
      Wayland and MoltenVK Metal surfaces from the `host/window` handles; Linux
      and macOS keep the core's top-level SDL window. macOS product remains
      OpenGL.
- [x] **B9. Frame-sink readback for recording (new).** `xgrid_frame_sink_read_rgb`
      returns a top-down RGB copy; GL and Vulkan implement it, and the recorder
      samples it after present. Screenshots keep their existing path.
- [x] **B10. Remove the dead picture paths (new).** The GL-only thumbnail path
      is removed and the test-only pixel reader is internal. The frame-rate and
      diagnostics overlays are core-drawn and live again. See 2.10.
- [~] **B11. MoltenVK portability (new).** Fan and filled-polygon draws are
      converted to indexed triangle lists in the Vulkan backend, including the
      GPU winding probe, and the static `xgu-distance_fog_ffp` screenshot is
      byte-identical between GL and Vulkan. When the portability subset reports
      that image views cannot remap components, the pixel shader applies the
      Xbox texture component swizzle itself and the image views use the
      identity mapping; the depth-texture format markers are preserved on the
      same path. The descriptor sampler cap still blocks the macOS 3D path.
- [~] **B12. Deterministic parity scene and CI (new).** The anchor scene is
      **4x4 Evo 2 (USA)** at guest frame **600** (loading screen): the GL and
      Vulkan captures are byte-identical. `scripts/frame-parity-check.ps1
      -UpdateAnchors` records per-backend hashes in
      `scripts/frame-parity-anchors.json`, and a later run fails if either
      renderer's picture changed. The dashboard is not deterministic (host
      clock). The Vulkan readback now follows the surface flip flag, so VGA/2D
      frames are no longer upside down in screenshots, the display sink and
      recordings; animated boot frames remain timing-dependent and are not an
      anchor. The nightly `native-frame-parity` job is defined for the
      self-hosted Windows GPU host and runs once that runner is registered and
      the three asset variables are set; Linux/macOS anchors remain.

**Acceptance:** Vulkan presents without initializing a GL display path; the
same frame hash and filter output as OpenGL for a fixed scene; screenshots
match across backends.

#### C. Context and lifecycle

- [x] **C1. Context.** `xgrid-core/context/xgrid-context.h` owns settings,
      machine, display, input, command dispatcher, event queue and effective
      configuration. The host audio backend is context-owned; QEMU audio
      drivers stay behind `audio/`.
- [x] **C2. Lifecycle split.** `parse -> configure -> create -> run -> stop` in
      `xgrid-core/lifecycle/`; `xemu_run()` is a thin adapter.
- [x] **C3. Explicit renderer registry.** One static `renderers[]` table in
      `pgraph.c`; `nv2a_context_init()` initializes only the selected backend;
      `XGridCore -renderers` generates `xgrid-core.json`.
- [x] **C4. Thread contract.** `docs/development/threading.md` owns the table;
      snapshot and disc bottom halves assert `bql_locked()`.
- [x] **C5. One machine per process.** `xgrid_context_claim_machine()` claims
      once; a second start returns -1 and emits code 9. The shell falls back to
      the separate process.
- [x] **C6. Move the remaining ABI globals into the context (new).** The
      snapshot, disc, XMU, pause, statistics, lifecycle and start-argument state
      now lives in one `XGridCoreAbiState` attached to `XGridContext` as private
      state. The ABI file keeps one fast pointer for render-thread callbacks;
      the context destructor frees pending names and paths, releases the lazy
      mutexes and drops the state. A context test pins the destructor, and the
      live in-process probe still passes every snapshot/disc/XMU/recording
      operation.

**Acceptance:** the core can be constructed twice in a test process (the second
returns a clean policy error); no new file reads a global directly.

#### D. Errors, logs and telemetry

- [x] **D1. Event schema.** Level, subsystem, code, message and typed data;
      stable codes for device lost, missing firmware, bad disc and snapshot
      mismatch.
- [x] **D2. Core log bridge.** `xgrid_event_log()` replaces `fprintf(stderr)`
      in core modules; stderr remains the fallback sink when no in-process
      subscriber exists.
- [x] **D3. Shell mirror.** Serilog, Activity and toasts consume the event
      stream; notifications are no longer a separate path.
- [x] **D4. Crash events.** One `crash` event with the dump path is written as
      a durable JSON sidecar beside the dump.
- [x] **D5. Stats cadence.** `STATS_SUBSCRIBE` selects the core tick; the shell
      refreshes from the event instead of polling on the UI timer.

**Acceptance:** one test can assert events for a failed launch, a renderer
fallback and a crash, without scraping stderr.

#### E. Media ownership

**Goal:** the core is the only product parser of Xbox media.

- [x] **E1. Probe command.** `MEDIA PROBE <path>` returns one JSON object with
      container format, game-partition offset, XBE title ID, name, region,
      certificate version and disc number. It reads ISO/XISO through the raw
      stream and CHD/CCI/ZArchive through their block drivers.
- [x] **E2. Browser command.** `MEDIA BROWSE <path> [index...]` lists XDVDFS
      and FATX directories, including memory-unit images, with a 4096-entry cap
      and a `truncated` flag.
- [ ] **E3. Shell migration.** Move `GameEntry`, `GameLibraryService`,
      `MemoryCardsViewModel`, `HeadlessRunner`, `SettingsViewModel` and the CLI
      onto E1/E2. The managed `XGrid.Xbe`/`XGrid.XboxFs` readers remain the test
      oracle.
- [x] **E4. Cache.** `media/xgrid-media-cache.c` stores successful probe JSON
      under `<user cache>/xgrid/media`, keyed by file size, modification time
      and a SHA-256 of the first 64 KiB. A hit returns before the block backend
      opens; size, timestamp or header changes invalidate the entry, and failed
      probes are not cached. A native test covers hits, both invalidation paths
      and bad payloads.
- [ ] **E5. Move media probing off the main loop (new).** `MEDIA PROBE` and
      `MEDIA BROWSE` are MAIN commands, so a first probe of a large CHD/ZAR
      stalls the guest. The E4 cache makes repeats cheap, but a miss still
      needs a worker with its own block graph, a timeout and a progress event.
      At minimum, document the first-probe stall.

**Acceptance:** no shell code path parses an ISO/XBE for product behavior; the
oracle tests still compare both implementations.

#### F. Host isolation

**Goal:** portability is a property of the tree, not a build flag.

- [x] **F1. `host/window`.** Native handle, size, fullscreen, focus and
      presentation. The core always opens its own top-level game window.
- [x] **F2. `host/audio`.** WASAPI, DirectSound, SDL and WAV behind one device
      interface; the QEMU mixer stays. The default backend handle is
      context-owned.
- [x] **F3. `host/input`.** One shared-memory transport on all platforms and
      one pad interface; XInput/SDL are implementations, not branches in the
      sink.
- [x] **F4. Include check.** `.github/scripts/host_include_check.py` scans
      `hw/` and `system/`, ignores comments, and fails on a new platform
      include or a stale baseline entry. The baseline is empty. The native-core
      CI job runs it.
- [x] **F5. Host GL loader.** The SDL offscreen context lives in
      `ui/xemu-gl-context.c` behind `gloffscreen.h`; the macOS debug entry-point
      lookup goes through `xgrid-core/gl/xgrid-host-gl.h`. Recorded and
      committed as `0096-host-gl-loader.patch`; the remaining build cleanup is
      section 2.4.

**Acceptance:** a Linux build compiles with no Windows SDK include path and
vice versa; the check fails on a violation.

#### G. Reliability and safety

- [x] **G1. Parser fuzzing.** XBE certificate/sections, FATX directories and
      XDVDFS tables are covered by the deterministic `test-xgrid-fuzz` pass;
      ZAR/CHD/CCI are covered by `test-xgrid-fuzz-block` through the block
      graph; the split control-line parser is covered by
      `test-xgrid-control-parse`. The short pass runs in the unit suite and
      `scripts/native-fuzz.*` runs a longer pass nightly, with saved crashes
      replayed from `tests/unit/fuzz-corpus`.
- [x] **G2. Golden render tests.** The headless `--guest-frames` limit plus
      `--screenshot` feeds `scripts/frame-parity-check.ps1`, which compares the
      GL and Vulkan capture by SHA-256 and picture diff. The recorded 4x4 Evo 2
      scene, per-backend anchors and the nightly `native-frame-parity` CI job
      enforce it on the Windows reference GPU once the runner and asset
      variables are configured; other platforms record their anchors with
      `-UpdateAnchors` (B12).
- [~] **G3. Crash dumps everywhere.** Windows writes a minidump, summary and
      JSON event; POSIX writes a backtrace summary and JSON event. Symbolization
      and host-side attach remain.
- [~] **G4. Soak.** `scripts/core-soak.ps1` cycles snapshot save/load, disc
      eject/load, presentation filters and renderer relaunches on a private HDD
      copy, sampling private memory. A three-minute Vulkan run (20 cycles across
      two segments) grew 3.3 MB and the NULL renderer is flat, so both are
      bounded. The same loop on OpenGL grows by about 147 MB per snapshot load
      and fails the bound after a few cycles; the OpenGL growth is the remaining
      blocker.
- [~] **G5. Recording/replay integration test (new).** Native tests now feed
      live and replay frames plus audio through both the MP4 muxer and the AVI
      fallback and validate the container tracks and duration. The render hook
      and the end-to-end PCM timing still come from
      `scripts/recording-audio-check.ps1`, which remains a release-host gate.
- [x] **G6. Shared-memory stress test (new).** The context test runs concurrent
      pad seqlock and rumble-sequence writers/readers, plus a display writer and
      counter reader against a real named section/shared-memory object. It
      checks for torn fields, odd sequences and counter regressions. The hosted
      Apple Silicon managed job runs the same test on ARM64.

#### H. Packaging and release

- [x] **H1. Dependency audit.** `d3dcompiler` and the D3D11 renderer are gone
      from the build and notices; `package-verify.ps1` rejects a stale line or
      a shipped D3D binary.
- [~] **H2. Signing.** `scripts/sign-windows.ps1` and the optional
      `package.ps1` hook sign the first-party Windows binaries and installer
      with a PFX, base64 PFX or certificate thumbprint, verify the chain and
      record `signed` in the manifest. The release workflow reads
      `XGRID_SIGN_*` secrets. The macOS DMG remains ad-hoc signed. A production
      certificate and a real signed release still need to be configured and
      checked.
- [x] **H3. SBOM.** CycloneDX per RID and the `osv-scanner` pass are green.
- [~] **H4. CI parity.** The Linux native job runs the full XGrid unit and Xbox
      suite through `scripts/native-test.*`. A hosted Apple Silicon job builds
      the native core and runs the managed suite on manual and nightly dispatch,
      and uploads the core. The Windows native, null-run and frame-parity jobs
      need a registered Windows x64 GPU runner; none is currently listed, so
      they remain manual/release-host checks until one is online. The macOS
      native job remains manual/nightly; Linux ARM64 still has no native CI
      runner.
- [x] **H5. Tree-level provenance gate (new).**
      `.github/scripts/tree_provenance_check.py` fails on an unrecorded edit and
      runs in the native-core CI job.
- [x] **H6. Native warning gate (new).**
      `.github/scripts/native_warning_check.py` fails on a warning in
      `xgrid-core/` (excluding vendored code) or `ui/xemu*`; both native CI
      jobs run it after the build. Vendored and subproject warnings stay out of
      scope.

### 3.3 Checkpoint status

| Area | Done | In progress | Not started |
| --- | --- | --- | --- |
| A. Protocol | A1-A12 | - | - |
| B. Frame sink | B1-B3, B6, B7, B9, B10 | B4, B5, B8, B11, B12 | - |
| C. Context/lifecycle | C1-C6 | - | - |
| D. Events/logs | D1-D5 | - | - |
| E. Media | E1, E2, E4 | - | E3, E5 |
| F. Host isolation | F1-F5 | - | - |
| G. Safety | G1, G2, G6 | G3, G5 | G4 |
| H. Release | H1, H3, H5, H6 | H2, H4 | - |

Verified against the tree: A2/A3/A4 dispatch through the context registry
(`command/`, `control/xgrid-control.c`) and `scripts/core-baseline.ps1` pins
the ABI 3 export list; A5 events and A9 tests exist under
`xemu/tests/unit/`; C2 phases live in `lifecycle/xgrid-lifecycle.c`; C5 is
covered by `test-xgrid-context`; D4/G3 live in `diagnostics/xgrid-crash.c`;
E1/E2 live in `media/xgrid-media*.c` and are covered by `test-xgrid-media`; F4
is enforced by `host_include_check.py`; H1/H3 are enforced by
`package-verify.ps1` and `release.yml`.

B4/B5/B8 stay in progress until the macOS MoltenVK sampler cap and the
deterministic parity run land. The Win32 and Linux X11/Wayland swapchains, the
macOS Metal surface and VGA frame, the shader-side texture component swizzle
for portability devices, GL-free startup, VGA upload, the synchronization-valid
3D present path, both present fences, the non-draining PRESENTING submit, the
shell's OpenGL fallback and the Windows fixed-scene screenshot comparison are
already in the product path.

### 3.4 Current core state

- One native core, two hosts: in-process DLL and separate process, one command
  registry and one event ring. The in-process shell has no per-feature flat
  exports: ABI 3 keeps the lifecycle, event transport, crash directory and
  guest-memory fast path, and every feature call is a command. Both hosts
  expose playback, snapshots, disc, memory units, recording, replay, input
  recording, guest memory and live presentation settings; the separate process
  chunks memory transfers into 8 KiB requests.
- `xemu_run()` is a thin adapter over parse/configure/create/run/stop; the host
  callbacks still live in `ui/xemu.c`.
- Presentation is renderer-neutral and windowed. A Vulkan launch initializes no
  GL context, and VGA/2D frames upload into the Vulkan display image.
- Settings resolve launch > command/ABI > environment > TOML > default.
- `MEDIA PROBE`/`MEDIA BROWSE` read through the core block layer; the shell
  migration is E3.
- Events carry stable codes; the shell mirrors them into Serilog, Activity and
  toasts; crash reports add a durable JSON sidecar.
- The in-process ABI state is context-owned (C6); the remaining process-global
  state is a few startup-only selection pointers, and the host audio backend is
  context-owned.

### 3.5 Upstream sync

The baseline is 0.8.139; upstream `master` has 32 commits since `aa54c34c`.

**Status:** ported `25e1ee2fd5`, `03b988c9d7`, `bf45c033b0`, `6f797b9c88`,
`49bfab07a5`, `97ef814361`, `04ff7fb4a7` and `8593a61ae7` as
`0101-nv2a-upstream-fixes.patch`, `0104-nv2a-two-sided-lighting.patch`,
`0106-nv2a-rcp-rounding.patch` and `0110-nv2a-renderer-switch-reclaim.patch`;
`b2aeafac4b` was already present. Corrupt or legacy GL shader-cache entries are
now rejected instead of feeding an unchecked length to `g_malloc` (`0105`). The
dependency pins and the dsp56300 project URLs are current (`0108`). The
renderer-switch reclaim is adapted to the XGrid frame mailbox: the switch waits
for the frontend's frame claim and the mailbox before parking the CPU, and drops
the old backend's published frame. The remaining work is the point-size
consolidation.

- [x] `04ff7fb4a7` - round RCP/RCC towards zero in generated vertex programs to
  match hardware. Ported in `0106`.
- [x] `25e1ee2fd5` - set `DIRTY_MEMORY_NV2A` on blit and surface downloads.
- [x] `03b988c9d7` - fix the erroneous signed conversion for `SZ_R6G5B5`
  textures.
- [x] `49bfab07a5` - use `rgba` swizzles for color values in generated GLSL.
  Rebased against the XGrid colour/geometry patches in `0104`.
- [x] `b2aeafac4b` - clear `sync_pending` on the GL early return. Already
  present in the display path.
- [x] `bf45c033b0` - download dirty surfaces before vertex fetch.
- [x] `8593a61ae7` - reclaim the framebuffer before parking the CPU for a
  renderer switch. Ported in `0110`; the switch request waits until the display
  loop releases its frame claim and the mailbox, then finalizes the old backend
  and discards any frame it published. A frame requested during a switch waits
  for the switch to finish instead of being handed out.
- [x] `97ef814361` - two-sided lighting, including the back material, ambient,
  diffuse and specular sources and the pixel-shader `gl_FrontFacing` select.
  Ported in `0104`.
- [x] `6f797b9c88` - remove the point-sprite linear-texture assert.
- [x] `e0f44c1cb9` - ignore `SET_POINT_SIZE` inside `BEGIN/END`. Already
  implemented by `0051-point-size-begin-end.patch`, including the unit test;
  no separate port is needed.
- [x] `4bdad19910` - select the Vulkan device from the GL context. **Skipped:**
  XGrid deleted the GL bridge, so the change is not applicable.
- [x] Adopt `tests/xbox/point_size` and `tests/xbox/swizzle`, and run the whole
  `xbox` suite from both native CI jobs. A native shader-generation test also
  covers the two-sided back-light terms and the `rgb`/material-alpha swizzles.
- [x] SDL3 3.4.20, toml++ 3.5.1, VMA 3.5.0 and the dsp56300 project URLs are
  in; `dependencies.json`, `msys2-packages.lock` and the wrap pins were
  refreshed together (`0108`). The core was rebuilt and the native suite passed
  against the new headers and libraries.
- `0053-gl-unpack-alignment`, `0054-glsl-point-size-scale` and
  `0055-glsl-point-sprite-orientation` need a careful rebase against
  `49bfab07a5` and `6f797b9c88`; verify the point-size and colour paths before
  dropping anything.

Update `XEMU_REVIEWED_COMMIT`, `docs/reference/upstream-differences.md` and the
patch record when the port lands. Do not replay the historical patch files;
they are records, not a script.

## 4. Product roadmap - next

### 4.1 Release engineering

0.4.0 shipped the single frontend + CLI + core bundle on five RIDs, the
per-user Windows installers and the Apple Silicon DMG. The release workflow
consumes native media artifacts instead of publishing shell-only archives.

- [x] Align `release.yml` with `scripts/package.ps1`: package the real bundles,
      run `package-verify.ps1`, and smoke-test the x64/ARM64 installers, both
      AppImages and the DMG on native runners.
- [x] Add the native media producer and the artifact-upload jobs.
- [x] Add native-core CI jobs for Windows x64 and ARM64.
- [x] Complete the update flow: `GitHubUpdateChecker` reports a new version and
      offers an explicit Download action that verifies the published SHA-256
      and opens the installer or archive. Never install silently.
- [x] Dry-run the release workflow with `publish=false` against 0.4.0 media.
- [x] Ship 0.4.0 with the false bug-report fix (`630ab1c9`), the compatibility
      matrix, the release-workflow fixes and the installer/DMG follow-ups.
- [x] Automate the ARM64 installer smoke (`smoke-win-arm64` on
      `windows-11-arm`).

### 4.2 Validation and compatibility

- [~] **Vulkan validation.** The Khronos layer loads on the Windows test host
      with explicit synchronization validation; the swapchain path, GL-free VGA
      upload and a windowed 3D run report no errors. Linux X11/Wayland present
      the same windowed 3D frame with no errors; that pass fixed a missing
      `TRANSFER_SRC` usage and unsynchronized queue calls on single-queue
      devices. The nightly Windows GPU job enforces the fixed scene and its
      anchors; Linux/macOS anchors remain (B12).
- [x] Record the 0.3.0 boot matrix: ten titles on Windows x64 and Linux x64,
      three titles on Windows ARM64, Linux ARM64 and macOS; input on Windows and
      save states on both Windows architectures.
- [ ] Validate on real Windows ARM64 hardware with a vendor OpenGL 4.x driver
      and a working audio endpoint. The Azure Cobalt VM used Mesa llvmpipe, so
      it cannot prove the hardware GPU path or WASAPI playback.
- [ ] Extend the ARM64 and macOS columns to all ten titles.
- [ ] Add in-game scene checks, not only publisher/title frames.
- [ ] Reproduce the Linux x64 matrix on the LAN host with a faster GPU/CPU;
      the 0.3.0 pass used WSL2 with llvmpipe.
- [ ] Add a netplay end-to-end check: two shell instances over loopback, the
      lobby protocol, host/join, System Link Ethernet and the Chihiro relay. The
      current tests cover framing, the datagram codec and the bridge, not a real
      room. The room's emulator tag and protocol version are checked; the
      end-to-end check and lobby health in diagnostics remain.
- [ ] Add a performance budget: per-runner benchmark baselines (median frame
      time, 1% low, startup) and a fail only on large regressions. Use the
      stable self-hosted LAN runner.

### 4.3 Separate game window (0.5.0)

The product follows the RPCS3 model: the Avalonia shell manages the launch,
and the core opens its own top-level game window with its own swapchain. The
shell does not reparent or embed the picture. See
[Display and filters](docs/guides/display.md).

- [x] Windows: the game runs in its own window for OpenGL and Vulkan. Vulkan
      presents through a real Vulkan swapchain; the picture is upright and the
      shell focuses the window on launch.
- [x] Vulkan is a true backend: a Vulkan launch creates no GL context or GL
      filter, and VGA/2D frames upload into the Vulkan display image.
- [x] Xbox pads stay on the portable shell input sink for both backends; the
      game window handles the keyboard and core shortcuts.
- [x] Linux X11 and Wayland: the core opens the separate window, presents
      Vulkan through its own swapchain and reaches a 3D frame.
- [~] macOS uses the same separate window. The MoltenVK Metal surface presents
      the VGA/2D boot frame, fan draws are converted to triangle lists and
      texture component swizzles use the pixel-shader fallback; the 3D path is
      still limited by the 96-sampler cap, so the macOS product stays on
      OpenGL. B11 closes this.
- [x] Fullscreen and focus shortcuts target the game window. The shell sends
      `WINDOW_FULLSCREEN` through the dispatcher (or the control channel); the
      core changes its own window and swapchain, and the game window handles F11,
      Alt+Enter and F8 (core-side screenshot) when focused. Esc is forwarded to
      the shell, which runs the pause / stop-and-show-library / close sequence
      from either window. The toolbar's fullscreen button focuses the game window
      and leaves the shell open behind it.
- [x] Audio selection reaches the running core through `AUDIO`: the backend and
      device are stored for the next launch and WASAPI reopens its endpoint on
      request.
- [x] Shell pad input and rumble with the separate window; the physical rumble
      check remains in 4.7.

The former single-window embedding (X11 reparent, macOS `NSView`, Wayland
subsurface, Windows child/overlay) was removed: child windows cannot host a
Vulkan swapchain reliably, and the D3D11/overlay alternatives were withdrawn.

### 4.4 Graphics

The core has OpenGL, Vulkan and NULL render backends plus DXGI presentation on
Windows. Direct3D 11 was a Windows-only development backend and has been
removed: Vulkan covers Windows, and a third GPU path split the renderer work for
no product gain.

Vulkan presents through its own swapchain in the separate game window: the
display image is published as a `VK_IMAGE`, the filter pass runs in Vulkan and
the picture never touches the CPU. With vsync off the swapchain uses `IMMEDIATE`
(`MAILBOX` fallback), so it is not capped at the display refresh. The core reads
frames back only for screenshots, recording/instant replay and headless output.
OpenGL presents through the GL/DXGI swapchain in the same kind of window. A
Vulkan launch creates no GL context; VGA/2D frames are converted and uploaded
into the Vulkan display image, while the 3D path stays zero-copy.

Remaining Vulkan work:

- [~] **Validation and parity** (B4/B5/B12).
- [x] **Present handoff.** The Vulkan display pass is fenced, the presenter
      returns the display image through a semaphore ring, and the GL path
      releases one pass later on a GL fence instead of `glFinish()`. A
      PRESENTING submit stays in flight; the display pass queues behind it and
      the next command-buffer use reaps the fence.
- [~] **Platform surfaces** (B8/B11).
- [x] **Device-failure fallback.** A Vulkan launch has no GL context, so the
      shell detects a device-initialization failure and relaunches the title
      with OpenGL instead of switching in-process.

Do not advertise Vulkan as a fully independent backend until the macOS
portability gaps and the deterministic parity scene pass.

### 4.5 Library

- [x] Optional online cover-art catalog for titles without local covers. Local
      and R2 covers share annotation stripping and Jaro-Winkler matching; the
      catalog is content-addressed under `<data>/covers-cache/`.
- [x] Multi-disc playlists (`.m3u`/`.m3u8`): one library entry, relative or
      absolute discs, first disc on launch and referenced discs hidden.
- [x] **Next disc** command and a **Disc N of M** indicator for the running
      playlist.
- [ ] Automatic "insert disc" prompt for the next playlist disc. The manual
      swap through the ABI remains the fallback. The guest shows its own swap
      screen and usually leaves the virtual tray closed, so there is no reliable
      host signal; revisit with a title-tested tray or read probe.

### 4.6 Platform

- [x] Standalone core build on Linux from the tracked tree.
- [x] Package a core build in the Linux frontend archive.
- [~] Separate game window on macOS: the Metal surface presents the VGA/2D
      frame, but the 3D path waits on the sampler cap (B11). Linux X11 and
      Wayland are verified.
- [x] Verify Linux save states through the control channel (save, load, save
      again on linuxgpu, with the audio DSP on and off).
- [ ] Verify save states on macOS through the control channel.
- [x] Quiesce the APU promptly with the DSP enabled: the audio thread yields
      its lock between frames.
- [ ] Optional: validate a handheld/Steam Deck profile on the Linux AppImage
      (gamescope, suspend/resume, shell pads and audio device changes).

### 4.7 Core input and audio

#### Rumble return path for shell pads

The shell publishes pads as `INPUT_DEVICE_XGRID`; `xemu_input_update_rumble()`
only drives an SDL gamepad, so shell-mapped players 1-4 never vibrate.

- [x] Extend `XGDI` to version 3: 32-byte input plus a 16-byte output tail per
      pad (rumble left/right, core sequence, reserved), 48-byte stride.
- [x] Open the input section read-write in `xgrid-input.c` and add
      `xgrid_input_write_rumble()`; call it from `xemu_input_update_rumble()`
      for `INPUT_DEVICE_XGRID`.
- [x] Have `XemuInputSink` read the output words and apply XInput vibration,
      with a neutral write on pause, stop, rebind and shell exit.
- [x] Bump the layout version and keep a clear failure when shell and core
      versions do not match.
- [x] Add a round-trip test for the layout.
- [ ] Manual test with a title that uses continuous and impulse rumble.

**Acceptance:** a shell-mapped pad vibrates exactly as an SDL pad does, stops
when the machine pauses or the binding is released, and no SDL-only path
regresses.

#### WASAPI audio backend

Windows exposes DirectSound, which the OS implements over WASAPI with less
control over latency and endpoints. The native WASAPI driver keeps QEMU's
mixer and the null and WAV sinks unchanged.

- [x] Add a `wasapi` driver under `xemu/audio/` on `IMMDeviceEnumerator`,
      `IAudioClient` and `IAudioRenderClient`, with event-driven shared mode and
      opt-in exclusive mode.
- [x] Shared mode accepts the core's 48 kHz S16 stereo mix; exclusive mode
      requests the same format and falls back to shared on unsupported format,
      disallowed exclusive mode or a period mismatch.
- [x] Register it end to end: feature and dependency in `xemu/meson.build`,
      `audio/meson.build`, `audio/audio.c`, `qapi/audio.json`, the
      `-audio-drivers` probe and the QAPI/ABI baseline check.
- [x] Put `wasapi` before `dsound` in the priority list and add it to the
      `audio_drv_list` choices, so `auto` selects it.
- [x] Select endpoints by WASAPI endpoint ID, not the DirectSound GUID;
      enumerate friendly names with `IPropertyStore`, add Refresh, and use
      `GetDefaultAudioEndpoint` when unset or stale.
- [x] Keep the core running when no render endpoint exists: log one warning and
      discard host audio instead of failing the launch.
- [x] Handle device loss while running: `IMMNotificationClient`, reopen the
      default endpoint on invalidation/removal/default change.
- [ ] Validate a physical endpoint unplug, replug and default-device change on
      Windows hardware. `core-smoke.ps1` covers the registration and the silent
      no-endpoint fallback; `AUDIO REOPEN` covers an explicit reopen.
- [x] Track buffer duration, padding and underruns through the statistics ABI
      and the Activity page; write the endpoint to the core log.
- [x] Feed the APU monitor mix to the selected QEMU backend through a ring and
      callback; keep the SDL stream as a muted pacing clock and fallback.
- [x] Hold the shared endpoint with a 50 ms buffer and fill quiet passages with
      silence. The old 20 ms buffer drained when a TCG guest held the main loop,
      and an empty APU ring left the voice dry between frames.
- [ ] Verify the routed APU mix against the AC'97 path on a host with audio.
- [x] Add the instrumented soak: `scripts/wasapi-soak.ps1` samples the voice for
      the requested duration, fails on a lost voice or a new underrun, and
      `-StallSeconds` checks that the underrun counter moves after a forced
      drain. Ten minutes with 4x4 Evo 2 on Windows x64: shared 44.1 kHz,
      2205-frame buffer, zero underruns; a forced 4 s stall adds exactly one.
      A two-minute OpenGL run is also clean. ARM64 hardware remains under the
      validation item.
- [x] Verify null, WAV capture and DirectSound remain selectable; update
      `docs/guides/audio.md`, `docs/reference/configuration.md`,
      `docs/reference/architecture.md`, `docs/reference/compatibility.md`,
      `XemuCoreProcess.cs`, the Audio settings page and the
      `SettingsAndInputTests` expectation.

**Acceptance:** shared mode plays the core's mix for 10 minutes without
underruns on Windows x64 and ARM64 hardware; exclusive mode either plays the
exact format or falls back once with a warning; `auto` picks WASAPI and
DirectSound remains selectable; a selected endpoint survives a normal launch; a
missing or removed endpoint falls back cleanly; null and WAV capture are
unchanged.

#### Cross-platform shell pad input

The shell has one host-pad interface with an XInput backend on Windows and an
SDL3 backend on Linux and macOS. Both publish the same `HostPad` records,
player slots and rumble output. The input sink is a named section on Windows
and a shared-memory file on Linux/macOS.

- [x] Put XInput behind a small host-pad interface and add an SDL3 backend.
- [x] Enumerate pads with stable IDs, friendly names and hot-plug handling;
      keep the keyboard overlay and the per-port rumble refresh.
- [x] Select exactly one input path per launch: shell pads when the input sink
      is active, and the core's SDL pads for a launch that bypasses the sink
      (Chihiro and hosts where the sink is unavailable).
- [ ] Test players 1-4, keyboard merge, rumble, disconnect/reconnect and a
      controller added while the game runs on Windows, Linux and macOS. Linux
      X11 SDL enumeration, keyboard merge, focus and hot-plug are covered;
      Windows rumble needs a physical pad and macOS needs a Mac host with
      in-process hosting.

**Acceptance:** the same pad mapping, player assignment and rumble work wherever
the shell hosts the picture, and no host feeds one physical pad to two paths.

## 5. Core enhancement backlog

These are candidate additions to the custom core, ordered by leverage rather
than by release. Effort is S (days), M (weeks) or L (months).

### 5.1 Quick wins

- [x] **EEPROM profiles (S-M)** - region, language and video standard; patch
      the EEPROM in place, detect the key version, re-encrypt and preserve
      serial/MAC/keys. Auto region from the XBE certificate, auto language from
      the UI locale.
- [x] **Colour and geometry controls (S)** - brightness, contrast, saturation,
      gamma, integer scaling and overscan in the final blit, after the DAC
      palette.
- [x] **Vulkan cache on disk (S-M)** - serialise `VkPipelineCache` and generated
      shader modules under `xemu/vulkan-cache/`; corrupt files are ignored and
      rebuilt. GL has a per-title on-disk cache as well.
- [x] **Core statistics ABI (S-M)** - frame count, present time, draw calls,
      VRAM and title ID exposed to the shell.

### 5.2 Foundation

- [x] **Guest memory access (M)** - RAM-only physical read/write and a polling
      FNV hash; 1 MiB transfer limit and range validation. The shell exposes
      `ICoreMemory` in both hosting modes; the control channel chunks transfers
      into 8 KiB requests.
- [x] **Per-title patch engine (M)** - user JSON patch files keyed by XBE title
      ID and optional certificate version, applied once through the memory API
      in either hosting mode.
- [x] **Cross-platform control channel (M)** - token-authenticated loopback TCP
      for pause/step, speed, snapshots, disc swap, memory units, recording,
      instant replay, input recording, guest memory and live presentation
      settings on Windows, Linux and macOS. The core writes its bound port; the
      shell maps the channel onto `ICorePlayback`, `ISaveStateService`,
      `ICoreDiscs`, `ICoreMemoryCards`, `ICoreRecorder`, `ICoreInputRecording`
      and `ICoreMemory`.
- [x] **XMU save manager (M)** - attach/detach/list through a queued ABI, live
      in both hosting modes and persisted through `[input.peripherals.*]`. The
      Memory cards page creates blank 8 MB FATX cards, lists them per slot, and
      browses, imports, exports, organizes, renames and deletes saves. Every
      edit requires the card to be ejected while the image is rewritten. XBLC
      is the Live Communicator headset, not storage.

### 5.3 Flagship differentiators

- [x] **Core-side recording and instant replay (M-L)** - the render loop
      samples the frame sink after present; the encoder, MP4 writer, AVI
      fallback and replay ring are in the product path. A 5-second OpenGL and
      Vulkan capture and a saved replay pass `recording-audio-check.ps1`.
- [x] **Recording audio muxing (M)** - the APU's mixed buffer feeds the
      recorder; live recordings and the replay ring carry 48 kHz stereo S16LE
      audio. MP4 writes a QuickTime `sowt` PCM track and AVI an `auds` PCM
      stream. The acceptance capture has one video stream and one matching PCM
      track.
- [ ] **Texture pack injection (L)** - hash uploaded textures after unswizzle
      and substitute per-title DDS/PNG packs across GL and Vulkan. Deferred
      until test texture packs are available.
- [x] **Direct Chihiro GD-ROM launch (M)** - **File -> Open Chihiro GD-ROM...**
      accepts a cue/bin set, CHD, ZIP, XBOXOG ISO and FATX `.bin`, converts on
      first launch with the saved MAME key and caches the FATX image.
- [ ] **Core-native Chihiro GD-ROM mount (L)** - boot and decrypt the disc in
      the core instead of preparing a cached netboot image first.
- [x] **Input recording and replay (M)** - the core records the four-pad `XGDI`
      stream with virtual-time offsets and guest frame numbers in `.xgin`
      files, replays those samples through the input path, and exposes
      start/stop, state and error through the in-process ABI. The shell adds
      Emulation menu controls; replay uses the save state taken before the
      recording. Pairs with frame step and is the low-risk alternative to
      rewind.

### 5.4 Deep work

- [ ] **Disc and video accuracy (M-L)** - XDVD security responses, PAL50/video
      timing and the open NV2A edge cases in the upstream watchlist.
- [ ] **APU and Chihiro audio (M-L)** - fix the cyclic voice-list lockup,
      surround hangs and missing Chihiro effects.
- [x] **256 MB guest RAM (S)** - optional experimental `sys.mem_limit`, exposed
      as **256 MB (experimental)** in the global and per-title settings. The
      core maps the enum explicitly to 64/128/256 MB; not part of the default
      compatibility matrix.
- [ ] **CPU clock control (M)** - optional experimental CPU frequency
      selection; needs a tested timing model before it is offered.
- [ ] **Rewind (L, research)** - frame-accurate rewind over the snapshot store.
      Block-device state is part of the snapshot, so input replay is the first
      step; treat this as research, not a quick addition.

### 5.5 RPCS3 0.0.44 review

A read-only comparison against the RPCS3 0.0.44 snapshot in `References2/`
found useful renderer, synchronization and instrumentation engineering. This
is an idea source, not a porting commitment: that snapshot is old, its
Cell/RSX-specific code does not map to Xbox, and any re-implemented algorithm
must follow `docs/legal/porting-policy.md` (RPCS3 is GPL-2.0; XGrid is
GPL-2.0-or-later). Prefer re-implementation over copying C++ utility code into
the QEMU-style C core.

Candidates, ordered by leverage:

- [x] **Diagnostics v2 (S-M)** - p50/p95/p99/1% low frame times,
      present late-count/late-max and the `NV2A_PROF_*` cache/shader counters.
      A size-negotiated ABI and a `STATS` command expose the same fields.
- [x] **Present handoff (M)** - the Vulkan display pass is fenced; the presenter
      and headless readback wait on it; the VGA staging buffer persists until
      the fence; GL releases one pass later on a GL fence. A PRESENTING submit
      stays in flight and the next command-buffer use reaps the fence.
- [ ] **Surface-to-texture without a CPU round-trip (M)** - replace the
      `glReadPixels` + `glTexImage2D` slow path in `pgraph/gl/surface.c` with
      region-aware sampling of compatible render targets. Start with base-level,
      same-format, whole-surface cases, then add offsets and sub-rects.
      Highest real-title win after the present handoff.
- [ ] **Deferred ZPASS report retirement (M)** - stop blocking on
      `glGetQueryObjectuiv(GL_QUERY_RESULT)` in `pgraph/gl/reports.c`; queue
      reports, retire them on a result-available tick, write the report block
      with one atomic 16-byte store and set `done` correctly. Needs a synchronous
      fallback outside TCG and a drain in the save-state path.
- [ ] **State-signal dirty mask and texture-stage pruning (S-M)** - map NV2A
      register groups to dirty bits, skip unchanged uniform/state uploads, and
      bind only texture stages the current pixel shader samples. XGrid already
      has per-register dirty bits; extend them.
- [ ] **Cache namespacing and hygiene (S)** - per-title shader/pipeline cache
      directories keyed by title ID + XBE timestamp/size, one global budget
      with 80% LRU trimming, atomic list writes and boot preload. Per-title
      directories, the disc-name fallback, atomic GL lists and the 2 GiB budget
      are in place; cross-backend boot preload remains.
- [ ] **Async pipeline compilation (M, conditional)** - placeholder binding, a
      small compiler worker pool and a completion callback. Measure Vulkan and
      GL compile time first because NV2A shaders are small.
- [ ] **Texture cache predictor (M, research)** - confidence-based write/flush
      history for texture ranges. Only pursue if `SURF_DOWNLOAD`/`SURF_UPLOAD`
      profiling shows repeated churn.
- [ ] **Region-based surface store (L-XL, research)** - split/invalidate/reuse
      overlapping render targets and preserve contents across pitch/format
      changes. High accuracy value, high risk; requires a title-driven corpus
      and per-backend traits.

Do not port: PPU/SPU LLVM/ASMJIT recompilers, PPU function analysis, persistent
TCG code caches, RSX FIFO flattening, generic RSX DMA offload, or the shader
interpreter. They are Cell/RSX-specific or would move GL work off the render
thread without a matching win.

### 5.6 Backlog order

Before new features, close the remaining Vulkan gaps (a dedicated deterministic
parity scene and the macOS portability work). When the goal is frame time rather than a new feature, diagnostics v2 is
shipped; run the rest of 5.5 next: surface-to-texture, deferred ZPASS and state
pruning. Cache hygiene can land in parallel; async pipeline compilation and the
two research items wait for measurements.

1. Texture packs when test packs exist; no core hash/substitution hook exists
   yet.
2. Core-native Chihiro GD-ROM mount.
3. Disc/video accuracy and APU/Chihiro audio.
4. CPU clock control; rewind stays a research project.

## 6. Reliability, data safety and engineering hygiene

Sections 2 and 3 cover features. This section covers failures that are cheap to
prevent now and expensive to debug after release. Two controls already exist
and should not be rebuilt: `SettingsStore` writes through a temp file and backs
up corrupt JSON, and releases carry SPDX plus native CycloneDX SBOMs with an
`osv-scanner` pass.

### 6.1 Quick Resume and snapshot compatibility

The shell has four manual save slots and an opt-in session snapshot that is
restored on the next launch. It is written on exit, on pause and at a
configurable interval.

- [x] Autosave the session snapshot when the console pauses and every 1 to 120
      minutes while it runs. Autosaves stay separate from slots 1-4, rotate
      between `xgrid-session` and `xgrid-session-backup`, update the resume
      sidecar, and wait for an in-flight request before the shell reports a
      failed stop save.
- [x] Keep the resume snapshot crash-safe: each save writes the inactive
      generation, and the sidecar (temp file plus rename) is the commit point.
- [x] Restore the opt-in resume snapshot on the next launch. A successful
      resume deletes both generations and the sidecar; turning the setting off
      leaves the snapshots untouched.
- [x] Record the core build, title ID and timestamp beside the snapshot. A
      build, title or HDD mismatch skips automatic resume with an Activity
      warning and leaves the snapshot for a later matching launch.
- [ ] Test a crash, a forced power loss and a core rebase.

**Acceptance:** a crashed or cleanly stopped session offers the last stable
snapshot on the next launch, a successful resume removes it, and no snapshot
from another build is loaded without a warning. Effort M.

### 6.2 Crash safety and safe mode

Managed exceptions are logged, but an unexpected native core exit must leave a
dump and a way back in.

- [x] Write a crash marker with the launch plan before the core starts and
      clear it on a clean stop. `xemu/xgrid-crash.json` keeps the count and the
      last launch summary.
- [x] Capture a Windows minidump (`MiniDumpWriteDump`) and a backtrace or core
      dump on Linux and macOS when the core dies unexpectedly. Reports land in
      `$XGRID_CRASH_DIR` (the shell uses `xemu/dumps`) and the shell logs the
      newest one. Linux and macOS re-raise the signal so the host core-dump
      policy still applies.
- [x] After two consecutive crashes, offer safe mode: null audio and the
      OpenGL renderer. A one-click "start normally" clears the marker.
- [x] Add `XGRID_CRASH_TEST=1`, which faults before the machine starts, so
      `scripts/crash-report-check.ps1` proves the report path without firmware,
      a GPU or an audio endpoint.

**Acceptance:** a crash produces a reportable dump, the next launch offers safe
mode, and normal mode remains one click away. Effort S-M.

### 6.3 Settings and memory-card data safety

- [x] Add an explicit settings schema version and a migration chain. Refuse a
      file from a newer schema with a readable message.
- [x] Back up a memory-card image before a rewrite and offer Restore in the card
      page. Card edits use temp + verify + rename and keep the previous image as
      `<image>.bak`.
- [x] Use the same temp + rename discipline for cache writes. The managed
      library and cover caches already did; the GL shader binary and LRU list
      now use GLib's atomic file replacement.
- [x] Test corrupt JSON, a read-only folder, a full disk and an interrupted
      write. `SettingsStoreTests`/`SettingsStoreEdgeTests` cover corrupt and
      newer-schema files, a locked file, a blocked temporary path (the stand-in
      for a full disk), a stale temporary file, a read-only target and a failed
      replace; every failure leaves the previous file intact.

**Acceptance:** no edit can leave a card half-written, and an interrupted save
leaves the previous file intact. Effort S-M.

### 6.4 Parser fuzzing

Upstream xemu has OSS-Fuzz targets; XGrid's XBE, FATX, XDVDFS and ZAR readers
do not.

- [x] Bound every directory allocation by the container before reading it: ZAR
      name/tree tables by the file length and a 64 MiB limit, FATX entries by
      the partition data area, XDVDFS entries by the image length, and XBE
      section totals by the image size. Regression tests cover oversized tables
      and entries plus truncated ZAR and XDVDFS images.
- [x] Add the deterministic `test-xgrid-fuzz` pass for the XBE certificate and
      sections, XDVDFS tables and FATX directories. It runs 2000 mutated inputs
      in the unit suite; `XGRID_FUZZ_ITERATIONS` selects a longer pass,
      `XGRID_FUZZ_SEED` another sequence and `XGRID_FUZZ_REPLAY` one saved
      input. A crash leaves the input in the temp folder and saved inputs live
      under `tests/unit/fuzz-corpus` for replay.
- [x] Add block-backed ZAR, CHD and CCI fuzz targets. `test-xgrid-fuzz-block`
      generates its seeds at run time, opens each mutated image through the
      block graph, reads it and browses it through the media layer. The first
      run found a ZAR error-path file-handle leak, now fixed; the CHD adapter
      also rejects an unbounded hunk size. Replay uses
      `XGRID_FUZZ_BLOCK_REPLAY` and `XGRID_FUZZ_BLOCK_TARGET`.
- [x] Split the control-line parser out of `xgrid-control.c` into
      `xgrid-control-parse.c` and fuzz it. `test-xgrid-control-parse` checks the
      accepted grammar and 50,000 mutated lines per run, with no socket or
      command registry.
- [x] Run a short corpus in CI and a longer pass nightly; keep new crashes as
      regression inputs under `tests/`. The short pass is part of both native
      CI jobs; `scripts/native-fuzz.*` runs the long pass on the nightly and
      manual schedules.

**Acceptance:** the parsers survive malformed and truncated inputs without
exceptions, hangs or out-of-memory reads. Effort S-M.

### 6.5 Build and provenance gates

- [x] Tree-level provenance: every changed upstream file is recorded in a patch
      record or an owned path (2.11).
- [x] Native first-party warnings are clean; vendored subprojects may keep
      their warnings (2.4, H6).
- [ ] `xemu_upstream_report.py --check`, `host_include_check.py`,
      `core-baseline.ps1`, `package-verify.ps1` and `git-audit.ps1` are green
      in the same run.

## 7. Implementation order

Order by dependency and risk, not by the order of the sections. Each step is
one logical change with tests, docs and provenance.

**Landed:** the gates and build cleanup (step 1), the recording/replay hook
(step 2), the upstream nv2a port including the renderer-switch reclaim
(step 3), the dispatcher, shared-memory and ZAR safety fixes (step 4), protocol
closure (step 5), and the Vulkan image-view swizzle portability fallback.
**Next:** the MoltenVK sampler cap and Linux/macOS parity anchors
(step 6).

1. **Regressions and gates.** Fix the dependency manifest, record the four
   unprovenanced files, remove the duplicate declaration and dead statics, and
   get `git-audit`, the native include check and the native build warnings
   clean (the host GL loader itself is committed).
2. **Recording and replay.** Restore the render hook through the frame sink,
   add the recorder integration test and make the recording acceptance check a
   release gate.
3. **Upstream nv2a port.** Port the eight nv2a fixes, adopt the upstream
   point-size and swizzle tests, drop `0051`, and bump SDL3/toml++/VMA/dsp56300.
4. **Core reliability.** Fix the MAIN dispatch timeout, the display/input
   memory ordering, the ZAR bounds and the embed-safe GL context. The command
   payloads are caller-owned and released by each transport.
5. **Protocol closure.** Finished A3: the ABI handshake (A10) and the remote
   recording/memory/input commands (A11) were already in, and the remaining
   flat feature exports are deleted. ABI 3 keeps the lifecycle, event transport,
   crash directory and guest-memory fast path; play, presentation, recording,
   replay, input, snapshots, disc, XMU and statistics use the dispatcher.
6. **Vulkan closure.** The image-view swizzle portability fallback is in; the
   macOS sampler cap (B11) and Linux/macOS parity anchors (B12) remain.
   Re-run explicit synchronization validation on Windows, Linux X11/Wayland and
   macOS.
7. **Product validation.** The ARM64 hardware pass, the remaining matrix
   columns, the netplay end-to-end check and the performance budget.
8. **Input and audio closure.** Shell-pad rumble manual test, WASAPI soak and
   physical hot-plug/default-change validation.
9. **Hardening.** Quick Resume crash test, symbolized POSIX crash reports,
   corrupt-settings/card-write fault tests and the long soak.
10. **Backlog.** Texture packs, core-native Chihiro mount, disc/video accuracy,
    APU/Chihiro audio, CPU clock and rewind research.

Release engineering runs alongside the list: the native media producer and the
release work are independent of the renderer and audio milestones.

## 8. Definition of done

A change is done when:

- it builds with warnings as errors;
- tests cover the new behavior, not only the happy path;
- `dotnet format --verify-no-changes` is clean;
- the native core still builds when touched, on Windows and Linux, without a
  new first-party warning;
- the ABI, manifest or schema baselines are updated in the same change;
- `docs/` and `wiki/` describe the behavior;
- upstream edits have a patch record in `xemu/xemu-patches/`;
- data-format changes include backup and recovery coverage;
- the package gate passes for release-affecting changes;
- `scripts/git-audit.ps1` prints `CLEAN` and the change is pushed to `origin`.

## 9. Non-goals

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

## 10. References

- `docs/index.md` - user documentation home.
- `docs/reference/architecture.md` - shell/core split.
- `docs/development/building.md` - toolchain.
- `docs/development/quality-gates.md` - checks.
- `docs/development/xemu-upgrade.md` - selective upstream port.
- `docs/development/threading.md` - thread contract.
- `docs/legal/` - licensing and provenance.
- `wiki/` - wiki-ready pages.
- `References2/xemu-0.8.139` - read-only pristine baseline.
- `xemu/xemu-patches/` - upstream edit record.
- `scripts/xemu-owned-paths.txt` - XGrid-owned native paths.

Historical session logs and wave notes are intentionally not part of the
product documentation.
