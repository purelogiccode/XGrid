# Architecture

XGrid is two cooperating parts: a **native emulator core** and a **managed
desktop shell**. The core began as xemu 0.8.139 and now evolves as part of XGrid;
the shell owns everything the user touches.

```text
┌──────────────────────────────────────────────────────────────┐
│ XGrid.Frontend.Avalonia                                      │
│ Library · Game view · Settings · Activity · About            │
│                                                              │
│ settings.json → launch plan → generated xemu.toml            │
│ shell pad → shared input     save-state requests → core ABI  │
│ native window host ← core    status/errors ← core            │
└───────────────────────────┬──────────────────────────────────┘
                            │ in-process DLL or separate process
┌───────────────────────────▼──────────────────────────────────┐
│ XGrid core (xemu 0.8.139 lineage + XGrid changes)            │
│ QEMU TCG i386 · NV2A · MCPX · APU/ACI · IDE · USB · SMBus    │
│ xgridiso · xgridcci · xgridchd · xgridzar · display/input    │
│ record (H.264 MP4 / MJPEG AVI + audio + replay) · ABI        │
└──────────────────────────────────────────────────────────────┘
```

## The core

The emulator is the **XGrid core** in `xemu/`. It began from **xemu 0.8.139**
and its QEMU 10.2 base, but it is now a custom enhanced and patched core that
evolves separately from the original xemu codebase. It is the native emulator,
not a managed port. It provides:

- the QEMU TCG i386 CPU core;
- the NV2A GPU and its OpenGL/Vulkan/NULL renderers;
- MCPX, APU/ACI, IDE/ATAPI, USB/OHCI, SMBus/SMC, PCI and the rest of the Xbox;
- the retail boot chain (MCPX ROM → 1BL → 2BL → kernel → dashboard);
- xemu's own configuration, snapshot and input infrastructure.

XGrid's additions live in `xemu/xgrid-core/`:

| Path | Purpose |
| --- | --- |
| `block/xgrid-iso.c` | Shared XDVDFS game-partition detection for the disc drivers. |
| `block/xgridiso.c` | ISO/XISO block driver; maps optimized and full Redump game partitions to LBA 0. |
| `block/xgridcci.c` | CCI block driver; LZ4 sectors through vendored libCCI, split sets and partition-offset detection. |
| `block/xgridchd.c` | Real-time CHD block driver (vendored libchdr) with partition-offset detection. |
| `block/xgridzar.c` | Real-time ZArchive block driver (zstd); entry form and synthesized file tree. |
| `display/xgrid-display.c` | Presentation filter selection and the headless frame sink. |
| `display/xgrid-frame.h` | Renderer-neutral frame surface; version 2 carries the Vulkan image description. |
| `display/xgrid-frame-sink.c` | The one sink the render loop presents through. |
| `input/xgrid-input.c` | Reads pad records from a named shared section. |
| `abi/xgrid-core.c` | In-process start/stop/join/version, playback and save-state bridge; request state is attached to the core context. |
| `hw/xbox/chihiro/` | Sega Chihiro machine, media/base boards and cabinet devices. |
| `block/blkmemory.c` | Memory-backed block driver used by the Chihiro DIMM. |
| `record/` | Core-side H.264 MP4 writer with x264, MJPEG AVI fallback, PCM audio tracks and the instant-replay ring. |
| `thirdparty/libchdr/` | Vendored libchdr 0.3.0 (BSD-3-Clause). |
| `thirdparty/libcci/` | Vendored libCCI (GPL-2.0-or-later), built against the host LZ4. |
| `thirdparty/stb_image_write/` | Vendored stb_image_write 1.16 JPEG encoder (public domain or MIT), used by the AVI fallback. |
| host `x264` | Optional GPL-2.0-or-later H.264 encoder; the MP4 recorder is built when pkg-config finds it. |

Original edit provenance is recorded in `xemu/xemu-patches/`; XGrid-native
additions live in `xemu/xgrid-core/`. The original xemu tree is a reference
point, not a required merge target. See
[Core lineage and upstream](../development/xemu-upstream.md).

## Why the core is native

The native XGrid core, built on the xemu/QEMU lineage, is the product path
because it provides mature device emulation and the performance a playable
emulator needs. XGrid invests in the shell, the media drivers and the core
enhancements rather than replacing the emulator.

The managed validation projects and their test suite remain in the repository as
a **reference oracle** for validation. They are not the product path.

## Hosting modes

### In-process (Windows default)

- The shell loads `xgrid_core.dll` with `NativeLibrary.Load`.
- The machine runs on its own thread inside the shell process.
- The core opens its own top-level game window and paints with its own
  swapchain, like RPCS3. The shell manages the launch and copies no frames.
- The shell keeps the page that launched the game (normally the library)
  visible; it never switches to an empty picture page. **Return to game**
  brings the core's own window forward.
- The shell publishes pad records to a named shared section.
- Presentation filters, the presented frame-rate limit, frame skipping, colour
  adjustments and integer scaling/overscan are core features selected through
  the ABI (`xgrid_core_set_present_filter`, `xgrid_core_set_fps_limit`,
  `xgrid_core_set_frame_skip`, `xgrid_core_set_color_adjust`,
  `xgrid_core_set_geometry`); the shell never touches a pixel. The core has no
  user interface, so it draws no overlay; the statistics ABI feeds the shell's
  Activity page.
- Save states, pause/resume, frame step, fast-forward, disc swap, screenshots,
  H.264 MP4 recording with PCM audio (MJPEG AVI fallback) and instant replay,
  core-side `.xgin` input recording/replay, and RAM-only guest memory
  read/write/hash for tools work through the in-process ABI or the control
  channel.
- QEMU's global state is single-use: the in-process core hosts one machine per
  shell. A later power-on falls back to the separate process with a log message
  and a toast; restart XGrid to host in-process again. The separate process now
  carries the same playback, snapshot, disc, memory-unit, recording, input and
  guest-memory operations over the control channel.
- A missing or unusable library falls back to the separate process with a log
  message.

### Separate process

- The shell starts `XGridCore.exe` (or `xemu` on Linux) with
  `-config_path <generated xemu.toml>`.
- The process gets the input sink name (Windows) or shared-memory file path
  (Linux/macOS) through `XGRID_INPUT_SHM`.
- The core creates a visible, resizable top-level game window titled
  `XGridCore`; the shell focuses it and keeps the library visible. The shell
  never reparents or embeds the picture.
- `XGRID_PRESENT_FILTER`, `XGRID_FPS_LIMIT` and `XGRID_FRAME_SKIP` carry the
  initial presentation selection. `XGRID_FPS_OVERLAY` and
  `XGRID_DIAGNOSTIC_OVERLAY` are accepted for compatibility but draw nothing.
  Colour and geometry adjustments come from the generated `display.color` and
  `display.geometry` sections; both can also be changed live through the ABI or
  the control channel.
- `XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN` enable a loopback control
  channel. The core binds a random port on `127.0.0.1`, writes the port to the
  named file and accepts one authenticated shell connection. The shell maps the
  channel onto the same playback, save-state, disc and memory-unit services it
  uses in-process. An optional HTTP listener writes its port to
  `<port_file>.http` and exposes the same commands and events with the same
  Bearer token; the shell keeps using the line channel.
- The shell assigns the core process to a Windows job that kills it when the
  shell exits, so closing or crashing XGrid also closes the game window.
- The core writes `xgrid.log` in its working directory.
- Video/input recording, instant replay and guest memory also work over the
  control channel: the core captures its own picture and pad stream, and memory
  reads/writes are chunked and validated by the core. The channel carries no
  picture. The window command only queues a request; the core's window loop
  applies it on the window thread.

### Linux

The packaged `linux-x64` and `linux-arm64` archives, the Linux AppImages and the
macOS app bundle carry the shell, the validation CLI and the standalone core.
The shell starts it as a separate process. The core opens its own SDL game
window on X11 and Wayland; presentation and filters stay inside the core. The
shell publishes pads through the portable input sink, and the game window
handles keyboard input. A Chihiro launch reads its cabinet controls in the
core. The shell keeps the library, settings, logs, screenshots and recordings.

Separate-window presentation covers Windows, Linux X11, Wayland and macOS. The
Vulkan sink creates its surface from the SDL window for each host: Win32, X11,
Wayland or a MoltenVK Metal layer. Pause/step, save states, speed, fullscreen,
disc changes, recording, instant replay, input recording and guest memory work
through the control channel on Linux and macOS too. The macOS app uses the same
separate-process path.

On Unix, `RequestStop` sends `SIGTERM` when the control channel is unavailable,
which QEMU handles as a shutdown request, so the core flushes storage instead of
being killed.

## Picture ownership

The core owns every emulated pixel. It renders, filters, paces and presents
with its own window and swapchain. The Avalonia shell owns chrome,
layout and controls only. It must not receive frames, keep a frame bitmap, apply
a filter or draw an overlay over the picture; doing so reintroduces a
per-frame copy and a shell redraw into the hot path.

Presentation pacing is a core decision. The guest's vblank thread decides when
new guest frames exist; the render loop decides how often the latest one is
presented. A frame-rate limit and frame skipping therefore live in the core next
to the filter, and the shell only selects them. The guest clock is
not touched, so a 60 fps limit changes the presentation rate, not the game
speed. Fast-forward scales the limit with the speed multiplier.

The presentation target is fully cleared and initialized before every blit. A
clear only covers the scissor rectangle and writes enabled color channels, so
the core resets scissor/color-mask state, clamps edge sampling and blacks out
rows below a guest surface that is shorter than the video mode. This keeps a
stale, uninitialized or stretched band from appearing at the bottom of a
resized game window.

The shell performs no picture work during presentation. Screenshots are written
by the core on request in both hosting modes; the shell never reads the frame.
The shell-only fallback is used when no console is running or the core does not
answer the request.

## Input sink

The shell publishes a 208-byte shared section (a Windows named section, or a
shared-memory file on Linux and macOS) with one 48-byte record per Xbox pad:

```text
uint32 magic   'XGDI'
uint32 version 3
uint32 pads    4
uint32 speed   current core fast-forward multiplier (written by the core)
per pad:
  uint32 buttons  xemu XID mask
  int32  lx, ly, rx, ry
  int32  lt, rt
  uint32 sequence shell update counter
  uint16 rumble_l
  uint16 rumble_r
  uint32 rumble_sequence core update counter
  uint32 reserved
  uint32 reserved
```

Player 1 merges the keyboard with its assigned gamepad; players 2-4 carry their
gamepad only. The shell publishes neutral records immediately at start, so the
core never reads uninitialized state. The core writes the speed multiplier in
the header so the shell can mirror a pace changed by the core's own `Space`
handling, not only one requested by the shell. The core also writes each XID
output report's left and right actuator strengths into the pad's output tail;
the shell applies them to the matching host pad (XInput or SDL) and stops
vibration when the machine pauses, the binding changes or the window loses
focus.

The core reads the section only when the input sink is configured. It binds a
controller to every port the keyboard did not take, so all four records reach the
guest; the bindings are not persisted. The sink is used in both presentation
modes on Windows and on Linux X11 while the shell hosts the window. Wayland and
macOS keep the core's own SDL input because the shell does not host that window.
A Chihiro launch leaves the sink empty because the cabinet reads its controls
through the core's SDL path.

The core and the shell share one pad record. `xgrid-core/input/xgrid-host-input.*`
reads the XGD sink when it is active and otherwise dispatches to a registered
SDL source, so controller updates and rumble do not branch on XInput/SDL in the
sink. The shell's `IHostPadReader` is the matching host-side interface for
XInput and SDL.

When input recording is enabled, the core samples the four records it reads and
writes a changed sample with a QEMU virtual-time offset and guest frame number.
Replay sits in front of the live section and returns recorded samples at the
same virtual times, so the guest sees the same pad history after a save-state
load. The ABI selects start/stop and reports state/error; the shell never
receives or rewrites the input stream. See
[Input recording and replay](../guides/input-recording.md).

## Core statistics

`xgrid_core_get_stats()` returns the original 56-byte snapshot of the running
machine:

```text
uint64 frame_count    guest flips since start
uint32 frame_rate     guest flips per second
uint32 frame_time_us  last guest frame duration
uint32 draw_calls     draw calls in the last guest frame
uint32 vram_bytes     emulated VRAM size
uint32 title_id       running XBE title ID, zero before it is known
uint32 reserved       zero
uint32 audio_mode     WASAPI mode: 0 none, 1 shared, 2 exclusive, 3 silent
uint32 audio_buffer_frames
uint32 audio_frequency
uint32 audio_padding_frames
uint64 audio_underruns
```

`xgrid_core_get_stats_ex()` adds a size-negotiated snapshot with p50/p95/p99
and maximum guest frame times, a p99-derived 1% low, present-late count and
worst lateness, and the last completed frame's texture-upload, surface
download/upload, surface-to-texture fallback, shader-generation, pipeline-bind
and inline-draw counters.

The counters come from the core's frame and NV2A profiling state. The shell
reads them for the Activity page and headless reports; it
never samples the picture. A separate process reaches the same snapshots over
the control channel's `STATS` command. `STATS_SUBSCRIBE` selects a core-side
tick interval; the shell refreshes on the resulting `stats tick` event instead
of polling on a fixed UI timer. An older core returns only the original
snapshot.

## Save states

A save state is xemu's own QEMU snapshot of the machine: RAM, devices and the
block state. It is stored in the qcow2 HDD image, in a dedicated qcow2 store
when the HDD is raw or read-only, or in the Chihiro snapshot store. The shell
queues a request through the in-process ABI or the separate-process control
channel:

```text
xgrid_core_snapshot_save/load/delete/refresh
xgrid_core_snapshot_status/error/count/name
```

The request slot accepts one operation at a time. A request made before the main
loop exists is refused so the shell can retry.

The request runs as a bottom half on the core's main loop because the block layer
requires the main thread and the thumbnail reads the renderer's GL context. The
shell polls the status and reports completion.

## Playback control

Pause, resume, frame step and speed use the in-process ABI. A separate process
receives the same operations over the loopback control channel, with the
registered `XGrid.SetSpeed` window message kept as a fallback:

```text
xgrid_core_set_paused(bool)   xgrid_core_is_paused()   xgrid_core_frame_step()
xgrid_core_set_speed(int)     xgrid_core_get_speed()
```

A request is queued and applied as a bottom half on the core's main loop. A pause
stops the machine on the next published frame; a frame step resumes from that
frame boundary and stops the same way after the next one. When no frame is
published (the display sink is off), a short timer stops the machine instead. The
shell keeps the paused state it asked for and reports it in the status bar, the
toolbar and a badge over the picture.

Fast-forward scales the guest's `QEMU_CLOCK_VIRTUAL` and the vblank interval
together, so the vCPU timers, the Xbox TSC and the presented frame rate all run
at 4×. The shell toggles it with Space or **Emulation → Fast-Forward** and restores
1× on the next press, pause or session end. In-process hosting sends the change
through the ABI; a separate process receives it over the control channel, with
the registered `XGrid.SetSpeed` window message as a fallback, so the shortcut
works in both modes.

## Control channel

A separate core process enables a loopback control channel when the shell sets
`XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN`. The core binds `127.0.0.1` on a
random port, writes the port to the file and accepts one token-authenticated
connection. Commands are LF-terminated lines; snapshot names, disc paths and
error text use base64 so any path can be carried without escaping. The channel
covers pause/resume, frame step, speed, snapshot save/load/delete/refresh/list,
disc load/eject/status, media probe/browse, memory-unit attach/detach/status/path,
recording, instant replay, input recording and guest memory, and screenshot
requests. It never carries the picture; recording and screenshots ask the core
to sample its own frame, and memory transfers are chunked and range-checked by
the core. The
port file is removed when the core stops; the token stays in the process
environment and is not written to disk.

## Disc change

The running console can change its disc without a power cycle:

```text
xgrid_core_disc_load(path)   xgrid_core_disc_eject()
xgrid_core_disc_status()     xgrid_core_disc_error()
```

The request runs as a bottom half on the core's main loop, where the block layer
expects it. The medium format follows the file extension (`.iso`/`.xiso` through
`xgridiso`, `.cci` through `xgridcci`, `.chd` through `xgridchd`, `.zar` through
`xgridzar`), and the tray is cycled so the guest notices. The shell polls the
status, then updates the current title. This works in-process or through the
separate-process control channel.

## Media probe and browse

The core can identify and browse media without starting it. `MEDIA PROBE <path>`
opens the file through the core's block layer, reads the XDVDFS root table and
the root `default.xbe`, and returns one JSON object with the container format,
game-partition offset, title id, title name, region, certificate version and
disc number. ISO/XISO open as raw streams so the retail XGD lead-in is visible;
CHD, CCI and ZArchive open through their drivers and already start at the game
partition. A loose `.xbe` is read directly. The probe is a MAIN command: it runs
on the core main loop because it opens a block backend, and it never changes the
inserted disc or the machine. Successful results are cached under the per-user
cache directory by file size, modification time and a 64 KiB header hash, so a
repeated probe skips the block open; failed probes are not cached.

`MEDIA BROWSE <path> [index...]` lists one directory of the same media. It
detects the FATX superblock used by memory-unit images and otherwise searches
the XDVDFS game-partition offsets. Each optional index selects a directory entry
from the previous listing, so the shell navigates the tree without re-encoding a
path and the core caps one response at 4096 entries. The JSON carries the
filesystem, container, partition offset and entries with a name, raw attribute
byte, first sector or cluster, size and directory flag. Both commands share the
block-layer open path and the one command dispatcher; neither touches the
picture or the running machine.

## Memory units

A memory unit (XMU) is an 8 MiB FATX image in one of two expansion slots on a
bound controller. The shell writes the chosen images into the generated
`[input.peripherals.*]` sections, so the core restores them at controller bind
time. A running console changes cards through the ABI:

```text
xgrid_core_xmu_attach(player, slot, path)   xgrid_core_xmu_detach(player, slot)
xgrid_core_xmu_status()                     xgrid_core_xmu_error()
xgrid_core_xmu_attached(player, slot)       xgrid_core_xmu_path(...)
```

The USB device must be created or removed on the core's main loop, so the
request is queued and polled like a disc change. `ui/xemu-input.c` reports every
bind and unbind to `xgrid-core/xmu/` so the shell's slot list stays accurate
without reading input state from its own thread.

The live device belongs to the core. The shell's `MemoryCardImage` opens the
same file for shared reading to list and export saves. Import, new folder,
rename and delete write a temporary copy of a detached card, verify the result,
and only then replace the image; a card mounted on a running core cannot be
edited. Creating a blank card is likewise a host-side image write before
attachment.

## Audio path

The MCPX APU mixes the guest voices and DSP output. The monitor stores each
5.3 ms frame in a small ring buffer; the host output device
(`xgrid-core/audio/xgrid-host-audio-device.c`) drains it through the selected
QEMU backend (WASAPI, DirectSound, PulseAudio and so on). The monitor's host
audio stream (`xgrid-core/audio/xgrid-host-audio.c`) stays open as a pacing
clock and is muted while the QEMU voice is active, so the selected backend is
the only host output. If the QEMU voice cannot open, the host stream is the
fallback. Null and WAV never open a speaker path; WAV receives the same mix.

## Headless display sink

Headless runs and benchmarks request the core's display sink, which writes a
top-down BGRA image into a named shared section:

```text
uint32 magic   'XGDS'
uint32 width
uint32 height
uint32 stride  bytes per row
uint64 frame   increments once per published frame
pixel data     width × height BGRA, top row first
```

Windows uses a named file mapping; Linux and macOS use a POSIX shared-memory
object with the same layout. The core renders off-screen when the sink is active.
No shell window presents these frames; the runner reads the header to count
throughput.

Headless runs use the same sink on every host, but only read the 32-byte header:
they count the frame counter without copying pixels, so a benchmark does not pay
for presentation it never shows.

## Core capabilities

The core build scripts (`scripts/build-native-xemu.ps1` on Windows and
`scripts/build-native-xemu.sh` on Linux) write `xgrid-core.json` beside the core:

```json
{
  "core": "xgrid",
  "version": "0.8.139",
  "renderers": ["OPENGL", "VULKAN", "NULL"],
  "audioDrivers": ["wasapi", "dsound", "none"]
}
```

The shell reads it to decide which renderers and audio backends to offer. A build
without Vulkan does not show Vulkan, and a saved Vulkan choice is coerced to
OpenGL with a warning.

## Network play

Network play is a shell service, not a core change. For a room launch the shell
writes xemu's `[net] backend = 'udp'` block, which makes the core send raw
Ethernet frames to a loopback UDP port. The shell's bridge:

- answers DHCP and ARP for the virtual LAN (`10.77.0.0/24`);
- adds a small `XGNP` header to each Ethernet frame;
- sends frames through the lobby's direct or relayed UDP path;
- strips the header and injects peer frames back into the core.

A Chihiro cabinet link uses the same room but the lobby's TCP control relay: the
shell gives the core a loopback TCP endpoint and pipes the stream through the
paired relay, so the core still sees its normal point-to-point cabinet link.

The lobby only stores the room, exchanges public endpoints and relays opaque
bytes. It has no game images, BIOS files or frame parser. The shell remains the
owner of the room lifecycle; stopping the core disposes the bridge or link and
closes a hosted room.

More: [Network play](../guides/network-play.md).

## Diagnostics and services

The shell routes logs through Serilog and keeps rolling files beside its data.
Reportable warnings and errors go to a bounded background queue that forwards
environment and exception details to the bug-report service; handled input
failures stay in the local log. The same diagnostics project owns the startup
statistics hit, the GitHub release check and the donation verification client.
None of these calls run on the emulation thread, and every one is best-effort: a
network failure is logged and ignored.

The donation banner is presentation state: `HasDonated` lives in `settings.json`,
and only a successful verification response hides the banner.

## Related pages

- [xemu baseline differences](upstream-differences.md) — the historical delta
  from pristine xemu 0.8.139.
- [Configuration](configuration.md) — files, paths and environment variables.
- [Service endpoints](service-endpoints.md) — every outbound call and opt-out.
- [The native core](../development/core.md) — building and extending the core.
- [Save states](../guides/save-states.md) — user-facing behavior.
