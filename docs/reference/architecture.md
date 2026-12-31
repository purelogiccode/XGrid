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
│ shell pad → shared input     save-state requests → command   │
│ native window host ← core    status/errors ← core            │
└───────────────────────────┬──────────────────────────────────┘
                            │ separate core process
┌───────────────────────────▼──────────────────────────────────┐
│ XGrid core (xemu 0.8.139 lineage + XGrid changes)            │
│ QEMU TCG i386 · NV2A · MCPX · APU/ACI · IDE · USB · SMBus    │
│ xgridiso · xgridcci · xgridchd · xgridzar · display/input    │
│ record (H.264 MP4 / MJPEG AVI + audio + replay) · command    │
└──────────────────────────────────────────────────────────────┘
```

## The core

The emulator is the **XGrid core** in `core/`. It began from **xemu 0.8.139**
and its QEMU 10.2 base, but it is now a custom enhanced and patched core that
evolves separately from the original xemu codebase. It is the native emulator,
not a managed port. It provides:

- the QEMU TCG i386 CPU core;
- the NV2A GPU and its OpenGL/Vulkan/NULL renderers;
- MCPX, APU/ACI, IDE/ATAPI, USB/OHCI, SMBus/SMC, PCI and the rest of the Xbox;
- the retail boot chain (MCPX ROM → 1BL → 2BL → kernel → dashboard);
- xemu's own configuration, snapshot and input infrastructure.

XGrid's additions live in `core/xgrid-core/`:

| Path | Purpose |
| --- | --- |
| `block/xgrid-iso.c` | Shared XDVDFS game-partition detection for the disc drivers. |
| `block/xgridiso.c` | ISO/XISO block driver; maps optimized and full Redump game partitions to LBA 0. |
| `block/xgridcci.c` | CCI block driver; LZ4 sectors through vendored libCCI, split sets and partition-offset detection. |
| `block/xgridchd.c` | Real-time CHD block driver (vendored libchdr) with partition-offset detection. |
| `block/xgridzar.c` | Real-time ZArchive block driver (zstd); entry form and synthesized file tree. |
| `block/xgrid-zar-image.c` | ZArchive decoder shared by the block driver and the media worker. |
| `block/xgrid-xdvdfs-image.c`, `.h` | Shared synthesized XDVDFS volume builder: descriptor, balanced directory tables, sector layout and extent reads. |
| `block/xgrid-folder-image.c`, `.h` | Extracted game folder reader: scans a folder with `default.xbe` into the shared synthesizer and reads host files on demand. |
| `block/xgridfolder.c` | Folder block driver (`xgridfolder`) presenting the synthesized XDVDFS volume to the guest DVD drive. |
| `media/` | Direct ISO/XISO/XBE/CHD/CCI/ZArchive/folder readers, XDVDFS/FATX identity parsing, the one-thread media worker and Xbox DVD authentication (MODE SENSE/SELECT page `0x3e` challenge responses, Sphinx table and signed security sector). |
| `display/xgrid-display.c` | Presentation filter selection, batched lock-free settings reads, SIMD pixel-row conversion and the headless frame sink. |
| `display/xgrid-video-timing.c`, `.h` | Guest VGA vertical-total and vblank interval helpers (50 Hz PAL50, 60 Hz otherwise). |
| `display/xgrid-pvideo.c`, `.h` | PVIDEO overlay register decoding and reset for both overlay buffers. |
| `display/xgrid-frame.h` | Renderer-neutral frame surface; version 2 carries the Vulkan image description and SIMD row swizzle helper. |
| `display/xgrid-frame-sink.c` | The one sink the render loop presents through. |
| `input/xgrid-input.c` | Reads pad records from a named shared section and records shell-to-controller input delivery latency. |
| `abi/xgrid-core.c` | Core operations behind the command handlers: playback, save states, disc changes, memory units, host audio, guest-memory access and statistics. |
| `hw/xbox/chihiro/` | Sega Chihiro machine, media/base boards and cabinet devices. |
| `xgrid-core/chihiro/xgrid-chihiro-disc.c`, `.h` | Core-native Chihiro source mount: cue/bin, CHD, ZIP and XBOXOG ISO into the DIMM, with key decryption and FATX synthesis. |
| `block/blkmemory.c` | Memory-backed block driver used by the Chihiro DIMM. |
| `record/` | Core-side H.264 MP4 writer with x264, MJPEG AVI fallback, PCM audio tracks and one bounded encode worker. |
| `thirdparty/libchdr/` | Vendored libchdr 0.3.0 (BSD-3-Clause). |
| `thirdparty/libcci/` | Vendored libCCI (GPL-2.0-or-later), built against the host LZ4. |
| `thirdparty/stb_image_write/` | Vendored stb_image_write 1.16 JPEG encoder (public domain or MIT), used by the AVI fallback. |
| host `x264` | Optional GPL-2.0-or-later H.264 encoder; the MP4 recorder is built when pkg-config finds it. |

Original edit provenance is recorded in `core/xemu-patches/`; XGrid-native
additions live in `core/xgrid-core/`. The original xemu tree is a reference
point, not a required merge target. See
[Core lineage and upstream](../development/xemu-upstream.md).

## Fallback core (xbased)

`core/xbased/` is a trimmed source import of xbased 1.4.10
(GPL-3.0-or-later; provenance in `core/xbased/XGRID-PROVENANCE.md`, edits in
`core/xbased-patches/`). It keeps the emulation core libraries only; xbased's
dashboard, menus, app front ends and UI assets are removed. `core/xgrid2/` is
the XGrid host and presentation layer, built as the separate program
`XGridCore2.exe` (packaged under `core/xgrid2/` beside `core/xgrid/`). It
exists for titles that do not run well on the xemu-lineage core. It is not
linked with `XGridCore.exe`: it maps the guest's low 4 GiB at host address 0
with its own fault handlers and owns its own `Console2` window, swapchain and
every emulated pixel, like the main core. It
reads the XGrid XGDI input section on Windows and POSIX hosts, including the
core-to-shell mouse record and click-to-capture flag, and exposes the
loopback control channel (`HELLO`, `PING`, `PAUSE`, `STEP`, `SPEED`,
`SPEED_GET`, `SPEED_SET`, `STOP`, `QUIT`, `WINDOW FULLSCREEN`, `STATS`,
`STATS_EXT`, `STATS_SUBSCRIBE`, `EVENTS`, `DIAGNOSTICS`, `SCREENSHOT`, `AUDIO`,
`INPUT RECORD/PLAY/RERECORD/INFO/ERROR`, `FRAME HASH`, `MEMORY`, `SNAPSHOT`,
`CHEAT`, `MEDIA PROBE/BROWSE` and the supported `DISPLAY` subset). Unsupported
commands return `ERR -2` so the shell degrades cleanly. Screenshots are written
as PNG by the core's own presenter. The Avalonia shell recognises Core2's
`core: "xbased"` manifest and
launches it through its own argument contract (`--data-dir`, window geometry,
disc, picture options, shader preset, controller kinds, `--cpu-clock`,
`--media-readahead 0..4`, `--mu PLAYER:SLOT:PATH` memory cards and xbased core
options,
parsed by `core/xgrid2/xgrid2_cli.c`) without writing a xemu-only `xemu.toml`
or requiring xemu firmware images; a
launch needs a disc image or game folder, or with the manifest's `dashboard`
feature boots the Xbox dashboard from the hard disk with an empty tray
(`--dashboard none` / xbased's `dash` option). Core2 rejects Chihiro until it
supports it. Guest relaunches (`XLaunchNewImage` and other quick-reboot launch
data pages) and returns to the dashboard are handled in-process: the main loop
keeps its window, presenter, cache drives and memory-unit working copies,
tears the run down with xbased's relaunch handoff when one is present, boots
the next program from the handoff, or boots the dashboard again after
`HalReturnToFirmware` (xbased patch 0038); a disc inserted through live disc
control supplies the next title's image. `core/xgrid2/xgrid2_session.c/.h`
holds the run-end decision used by the host. After an in-process relaunch or
dashboard return Core2 emits `TitleChanged` (value is the new XBE title id) or
`DashboardShown` state events; the shell uses them to follow the running title,
start or finish its play-history and play-time session, apply that title's
live-tunable input and picture/pacing overrides (restoring the global ones on
dashboard return), and return to the dashboard view while the console stays
powered on. Core2 opens the `XGRID_DISPLAY_SHM` section through `core/xgrid2/xgrid2_display.c`,
keeps its `Console2` window hidden and publishes the counters-only 32-byte
`XGDS` header and presented-frame counter for headless, benchmark and scripted
runs; its manifest advertises `headless`, and screenshots use its own capture
path. A Core2 manifest without `headless` is rejected before launch with a clear
unsupported-core message. The Avalonia shell owns the interface. Core2 keeps its memfs HDD,
memory-unit folder, shader/HLE caches and save-state folder under the shell
working directory (`hdd/` with `Partition0..2`, `mu/`, `hle/`, `savestates/`
and the preset lookup folder `shaders/`) and writes screenshots to the shared
`screenshots/` folder; its save files and save states are not interchangeable
with the xemu-lineage core's HDD image or snapshots. When Core2 is selected the
shell's Hard drive page shows that folder-backed HDD, browses and edits its
Partition1/Partition2 trees through staged verified operations, imports saves
and downloads with Core2 identity re-signing, and opens it in the host file
manager instead of editing a raw or qcow2 image. Core2 also
serves `MEDIA PROBE`/`MEDIA BROWSE` and the machine-less `-media-service` mode
through xbased's own ISO/XISO, CHD, CCI, ZArchive, folder and XBE readers; its
manifest advertises `media`. Core2 also draws the FPS, diagnostics,
statistics and input-display overlays itself through xbased's overlay
texture/triangle API and honours the six overlay style options; its manifest
advertises `overlay-diagnostics`, `overlay-stats`, `overlay-input` and
`overlay-style`. Core2's diagnostic text reports its tracked presentation,
limit, audio, RAM, title and frame counters rather than the primary core's
shader-cache and host-usage rows. Core2 maps the shell's controller kinds:
gamepads and steering wheels decode the seven XGDI words into `NcPadState`
(black/white, thumb clicks, triggers and clamped sticks), light guns use the
pointer aim/reload state machine and Steel Battalion ports decode the seven
packed words into `NcSbcState` with pointer aim and buttons. When no shell
XGDI input section is supplied, Core2 falls back to xbased's default keyboard
layout and opens SDL gamepads for the non-Steel-Battalion ports (hot-plugged up
to four, with SDL rumble output); the keyboard and gamepad records merge on
player 1. Core2 maps **Preferred Vulkan GPU** to `--vulkan-device NAME`, which
sets xbased's `XBASED_GPU` before device enumeration; patch 0009 matches the
exact physical-device name (or decimal index) and falls back to the normal GPU
order when absent. Its manifest advertises `vulkan-device`. Core2 maps the
shell's console profile to `region`, `videostd`, `videoaspect`, `p480`/`p720`/
`i1080`, `pal60`, `consoleaudio`, `ac3`/`dts` and `dvdregion` core options
(patch 0010): masked flags touch only their own bits, Auto keeps xbased's
automatic region/video behavior or the stored EEPROM values, and the manifest
advertises `console-profile`. Core2 maps every shell built-in presentation
filter to xbased's Vulkan presenter: nearest, bilinear, FSR 1.0, soft
scanlines, CRT, CRT curved, sharp bilinear, bicubic, Lanczos, Scale2x, CRT
slot/shadow masks and CAS. Patch 0011 adds the slot and shadow mask kinds to
xbased's CRT shader and Core2 sets the beam, mask, curvature and corner look
per filter, so the four CRT profiles render distinctly; patch 0014 adds the
additional upscale shaders and pipelines. Out-of-range filter ids return
`ERR -2`. Core2 maps the shell's VSync toggle and Auto/VSync presentation mode to
xbased's presenter (`--vsync 0|1`): Auto follows the toggle and an explicit
VSync mode forces FIFO. Core2 also maps `--present-mode
auto|vsync|mailbox|immediate|vrr` to xbased's swapchain selection (patch 0022,
manifest feature `present-mode-advanced`) with mailbox/immediate/FIFO fallback
(the launch plan forces Auto and omits `--present-mode` for a manifest without
the feature), and reports the active mode in `STATS`. Both cores apply live
presentation mode and Vertical sync changes through `CONFIG SET present.mode`;
the primary Vulkan presenter rebuilds its swapchain when the requested mode
changes (xemu patch 0270). Core2 also maps HDR output
through `--hdr-mode off|hdr10|scrg`, `--paper-white N`, `--peak-white N` and
`--tone-map clip|soft`: xbased patch 0024 checks Windows advanced colour for the
game window's display, selects an HDR10 or scRGB swapchain with scRGB -> HDR10
-> SDR fallback, encodes the SDR window image (including filters, presets and
core overlays) in a final presenter pass, keeps screenshots, recording, frame
hashes and headless captures on the unchanged SDR image, and reports the active
HDR mode in `STATS`. The manifest lists `hdr`, and the launch plan disables HDR
and omits the flags for a manifest without it. Core2 maps fullscreen entry to SDL:
`--fullscreen` enters borderless fullscreen and `--fullscreen-exclusive`
(manifest feature `exclusive-fullscreen`) selects the display's largest mode
through `SDL_SetWindowFullscreenMode()`, falling back to borderless fullscreen
when the mode or switch is unavailable; the same path serves startup, F11,
Alt+Enter and `WINDOW FULLSCREEN`. Both cores accept `WINDOW EXCLUSIVE 0|1`
for the next fullscreen entry (Core2 gates it on `exclusive-fullscreen-live`;
the primary core applies the preference atomically, xemu patch 0269). Core2's brightness, contrast, saturation and gamma use the same
formulas as the primary core's final-blit adjustment through xbased's
calibration curve (patch 0013). Core2 passes the shell's aspect ratio and fit
mode with `--aspect auto|native|4:3|16:9` and `--fit scale|center|stretch`;
patch 0012 adds xbased's centered one-line-per-pixel fit and native aspect
handling. Live changes use `DISPLAY ASPECT <aspect> <fit>` on both cores
(Core2 gates it on `present-aspect-fit`; the primary core applies the updated
config atomically in its presenter, xemu patch 0268).
Core2 also schedules the CRT beam simulator's 2-8 display-refresh subframes
through xbased's presenter when the emulated vblank fits the display, falling
back to single-subframe with a warning during fast-forward or on a display
that does not fit. Core2 maps the shell's bundled `signal/` preset names to
xbased's shipped NTSC/PAL presets in its video-signal slot, while CRT and beam
presets load in the tube slot. Core2 honors an explicit **Settings  Graphics 
Shader runtime** path (`XGRID_LIBRASHADER`) when it names an existing regular
file, otherwise it loads librashader beside `XGridCore2.exe` or from the
platform search (patch 0020); its manifest advertises `shader-runtime`. Core2
maps the shell's LAN network profile to
xbased's UDP LAN backend (`net=lan`, manifest feature `network-lan-udp`) and
omits the primary pcap adapter field; for the Default and Insignia profiles it
maps NAT port-forward rules to `hostfwd=HOST:GUEST:PROTO` core options
(manifest feature `network-port-forward`, patch 0021) which xbased applies with
libslirp's `slirp_add_hostfwd`; System Link rooms map to xbased's `net=udp`
backend (`udpbind=127.0.0.1:<core port>` and `udpremote=127.0.0.1:<bridge port>`,
manifest feature `network-system-link`, patch 0023), exchanging raw Ethernet
datagrams with the shell's loopback bridge. Core2's
WAV capture drains its APU ring to a 48 kHz
16-bit PCM file, using the six-channel extensible header for 5.1 captures
(manifest feature `audio-wav`, patch 0015). Core2's `Console2` window forwards the F6/F7/F9/P/F10 shortcuts and Esc as
coded host events, handles F8, F11, Alt+Enter and Space locally, and emits
focus/minimize events for auto-pause, matching the primary core's game window.
Core2 implements
the `.xgin` input recorder and replayer (`INPUT RECORD/PLAY/RERECORD`,
`INPUT INFO`, `INPUT ERROR`) with small xbased input-report hooks (patches 0006
and 0007) so samples are taken at the guest's controller poll with the guest
frame count and replay replaces the pad or Steel Battalion state at the same
poll. Core2's version 2 recordings carry its own manifest version and
build, so they are not interchangeable with primary-core recordings or
snapshots. Core2's `FRAME HASH` hashes its presented game picture inside the
core through the presenter's game-only capture and returns only the 32-bit
hash, geometry and frame count; its manifest advertises `input-recording`,
`tas` and `frame-hash`. Core2 also records MJPEG AVI 1.0 with 48 kHz stereo
PCM audio: `RECORD START/STOP/STATUS/ERROR/EXTENSION/ENCODER` use the primary
contract, `core/xgrid2/xgrid2_record.c` requests game-only JPEG frames through
xbased's quality-controlled shot path (patch 0018), the APU spools raw stereo
PCM (patch 0019), and the module resamples the audio to the video duration and
writes the two-stream AVI with an `idx1` index. Its manifest advertises
`recording`, so the shell enables Record/F9 and shows a Core2 MJPEG encoder
option. Core2 also swaps and ejects discs live (`DISC STATUS/ERROR/LOAD/EJECT`,
manifest feature `disc-swap`): `core/xgrid2/xgrid2_disc_swap.c/.h` queues the
single request, the main loop serializes it against snapshot saves, and xbased
patch 0037 runs the change at the guest CPU's pause point with disc reads
drained, open disc files re-bound by path or ended, mods file overlays
reapplied, the disc cache restarted and `HalReadSMCTrayState`'s change count
advanced. Failed loads keep the current disc and emit `DISC_INVALID`. A core
manifest without `disc-swap` keeps the restart fallback: choosing another disc,
another Library game or the next playlist entry stops the core and starts a
fresh process with the requested image. Core2 reports repeated guest tray-state
reads, missing-file disc probes or SMC tray-eject writes as `DiscSwapRequest`
events so a running playlist can show the next-disc prompt.
Settings selects the default core (primary `xgrid`, secondary `xbased`, or an
explicit binary) and reports missing paths and manifest details. A per-title
`Core` value overrides that selection for one game; the Library context menu's
**Core** submenu and **Game settings...** dialog save it immediately. The
curated best-core catalog is a suggestion-only lookup keyed by title id; it
never overrides an explicit per-title or global choice. Settings, per-title
tuning and option lists are gated by the selected core manifest's `features`
(primary xgrid builds without a feature list keep the full set), while About,
Activity, diagnostics exports, logs and save-state/session sidecars name the
configured or active core, manifest version/build and core id. Launch planning
sanitizes primary-only saved settings for Core2 while keeping them for the
primary core: a Communicator outside Player 1 Slot A is omitted and memory-card
paths are omitted for a Core2 manifest without `memory-units`, HDR (unless the
manifest lists `hdr`) and the gdbstub are disabled, 256 MB RAM is clamped to
128 MB, unsupported audio backends fall back to Auto, and manifest-gated
options (`hdr`, `memory-units`, `cpu-clock`, `media-readahead`, `audio-wav`,
`audio-voice-workers`, `vulkan-device`, `controller-kinds`) are omitted when
the manifest lacks them (disc read-ahead falls back to its default 2); direct
launch validation still reports invalid combinations.

## Why the core is native

The native XGrid core, built on the xemu/QEMU lineage, is the product path
because it provides mature device emulation and the performance a playable
emulator needs. XGrid invests in the shell, the media drivers and the core
enhancements rather than replacing the emulator.

The managed validation projects and their test suite remain in the repository as
a **reference oracle** for validation. They are not the product path.

## Hosting model

### Separate process

- The shell starts `XGridCore.exe` (or `xemu` on Linux) with
  `-config_path <generated xemu.toml>`.
- The process gets the input sink name (Windows) or shared-memory file path
  (Linux/macOS) through `XGRID_INPUT_SHM`.
- The core creates a visible, resizable top-level console window titled
  `Console`; the shell focuses it and keeps it above the frontend window
  (owned by the shell on Windows and transient for it on X11) while keeping
  the library visible. The shell never reparents or embeds the picture.
- `XGRID_PRESENT_FILTER`, `XGRID_FPS_LIMIT`, `XGRID_FRAME_SKIP`,
  `XGRID_FPS_OVERLAY`, `XGRID_DIAGNOSTIC_OVERLAY`, `XGRID_STATS_OVERLAY`,
  `XGRID_OVERLAY_POSITION`, `XGRID_OVERLAY_SCALE`, `XGRID_OVERLAY_OPACITY`,
  `XGRID_OVERLAY_DETAIL`, `XGRID_OVERLAY_INTERVAL`, `XGRID_OVERLAY_MARGIN`,
  `XGRID_PRESENT_MODE`, `XGRID_PRESENT_HDR_MODE`, `XGRID_PRESENT_PAPER_WHITE`,
  `XGRID_PRESENT_PEAK_WHITE`, `XGRID_PRESENT_TONE_MAP`, `XGRID_CROP_LEFT`,
  `XGRID_CROP_RIGHT`, `XGRID_CROP_TOP`, `XGRID_CROP_BOTTOM`,
  `XGRID_ANISOTROPY`, `XGRID_FXAA`, `XGRID_DOWNSAMPLE`, `XGRID_PRESET` and
  `XGRID_PRESET_PARAMS` carry the initial
  presentation selection. `XGRID_RENDERDOC_FRAMES` and
  `XGRID_RENDERDOC_DELAY_FRAMES` are the opt-in external RenderDoc capture
  request (off by default; see [Developer mode](../guides/developer-mode.md)).
  Colour, geometry, crop, FXAA, downsampling, host anisotropy and the optional
  Vulkan shader preset path/parameters come from the generated `display.color`,
  `display.geometry` and `display.quality` sections (or `XGRID_PRESET` /
  `XGRID_PRESET_PARAMS`); they can also be changed live through the control
  channel. `XGRID_MEDIA_READAHEAD` carries the Settings disc read-ahead block
  count. The optional librashader runtime is loaded dynamically from
  `XGRID_LIBRASHADER` (filled from **Settings → Graphics → Shader runtime** when
  configured), beside the core, or the platform library search and is never
  linked.
- `XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN` enable a loopback control
  channel. The core binds a random port on `127.0.0.1`, writes the port to the
  named file and accepts one authenticated shell connection. The shell maps the
  channel onto playback, save-state, disc, memory-unit, recording, input and
  guest-memory services. An optional HTTP listener writes its port to
  `<port_file>.http` and exposes the same commands and events with the same
  Bearer token; the shell keeps using the line channel.
- The shell assigns the core process to a Windows job that kills it when the
  shell exits, so closing or crashing XGrid also closes the game window.
- The core writes `xgrid.log` in its working directory.
- Video/input recording and guest memory also work over the
  control channel: the core captures its own picture and pad stream, and memory
  reads/writes are chunked and validated by the core. The shell's **Memory and
  cheats** workbench uses that service for its hex viewer, scans and polling
  freeze writes; the core needs no freeze list. The channel carries no
  picture. The window command only queues a request; the core's window loop
  applies it on the window thread.
- Every launch starts a fresh core process. A second game needs no shell
  restart, and a core crash cannot take down the shell.

### No second host

There is one product host: the separate core process. The former in-process
library, its loader workaround, fixed image base, thread-stack hook and
`sigsetjmp` shim have been removed, and the core exports no C entry points.
Validation scripts that need guest memory, recording or snapshots use the same
control channel as the shell.

### Linux

The packaged `linux-x64` and `linux-arm64` archives, the Linux AppImages and the
macOS app bundle carry the shell, the validation CLI and the standalone core.
The shell starts it as a separate process. The core opens its own SDL game
window on X11 and Wayland; presentation and filters stay inside the core. The
shell maps host pads with SDL3 and publishes them through the portable input
sink; the game window handles its own shortcuts and forwards F6, F7, F9, P and
F10 to the shell. A Chihiro launch reads its cabinet controls in the core. The
shell keeps the library, settings, logs, screenshots and recordings.

Separate-window presentation covers Windows, Linux X11, Wayland and macOS. The
Vulkan sink creates its surface from the SDL window for each host: Win32, X11,
Wayland or a MoltenVK Metal layer. Pause/step, save states, speed, fullscreen,
disc changes, recording, input recording and guest memory work
through the control channel on Linux and macOS too. The macOS app uses the same
core-process host.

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
new guest frames exist, paced from the guest VGA CRTC vertical total (50 Hz for
625-line PAL50 modes, 60 Hz otherwise); the render loop decides how often the
latest one is presented. A frame-rate limit, including **Auto** resolved from
the active display refresh and re-resolved on display or fullscreen changes
(falling back to 60 fps when the refresh is unknown), and frame skipping
therefore live in the core next to the filter, and the shell only selects
them. An unchanged picture is not re-presented; the render loop waits for a new
guest frame, surface update or capture/overlay refresh, while the counters-only
headless benchmark sink keeps the historical continuous presentation pace. At
normal speed the guest clock is untouched, so a 60 fps limit changes the
presentation rate, not the game speed; fast-forward scales both the guest
virtual clock and the limit with the speed multiplier.

The presentation target is fully cleared and initialized before every blit. A
clear only covers the scissor rectangle and writes enabled color channels, so
the core resets scissor/color-mask state, clamps edge sampling and blacks out
rows below a guest surface that is shorter than the video mode. This keeps a
stale, uninitialized or stretched band from appearing at the bottom of a
resized game window.

The shell performs no picture work during presentation. Screenshots are written
by the core on request through the control channel; the shell never reads the frame.
The shell-only fallback is used when no console is running or the core does not
answer the request. (The shell fallback captures its own window, never the
emulated picture.)

Library hover previews are static local images only (render-test screenshots
or imported custom covers) decoded off the UI thread and only when a card is
hovered or its Game info panel opens; there are no video or live-frame previews.
Optional RenderDoc capture is an opt-in external debug hook inside the core at
its renderer frame boundary; it is off by default and never sends pixels to the
shell.

## Input sink

The shell publishes a 272-byte shared section (a Windows named section, or a
shared-memory file on Linux and macOS) with one 56-byte record per Xbox pad:

```text
uint32 magic   'XGDI'
uint32 version 5
uint32 pads    4
uint32 speed   current core fast-forward multiplier (written by the core)
per pad:
  uint32 buttons    xemu XID mask
  int32  lx, ly, rx, ry
  int32  lt, rt
  uint32 sequence   shell update counter
  uint64 publish_ns shell host monotonic clock at this update
  uint16 rumble_l
  uint16 rumble_r
  uint32 rumble_sequence core update counter
  uint32 reserved
  uint32 reserved
mouse record at offset 240 (written by the core):
  int32  dx_total, dy_total  accumulated relative mouse motion
  uint32 buttons             left, middle, right, X1, X2 bits
  uint32 sequence            seqlock word
uint32 mouse_capture         offset 256: 1 requests click-to-capture (shell)
```

Each shell update carries the shell's host monotonic time (Windows
QueryPerformanceCounter, POSIX `CLOCK_MONOTONIC`) inside the same seqlock
window as the pad fields. When the core consumes a changed sequence it records
the delay from that publish time to the emulated controller poll in a rolling
300-sample window; samples older than a second are discarded as pauses. `STATS`
exposes the window's sample count and p50/p95/p99/max/last delivery latency for
Activity and headless reports.

Player 1 merges the keyboard, mouse stick/buttons and its assigned gamepad;
players 2-4 carry their gamepad only. The shell publishes neutral records
immediately at start, so the core never reads uninitialized state. The core
writes the speed multiplier in the header so the shell can mirror a pace
changed by the core's own `Space` handling, not only one requested by the
shell. The core also writes each XID output report's left and right actuator
strengths into the pad's output tail with an odd/even sequence; the shell
applies them to the matching host pad (SDL or XInput) and stops vibration when
the machine pauses, the binding changes or the window loses focus.

When the shell's mouse stick or mouse buttons are active it sets the capture
request flag. A click in the core game window then takes relative mouse mode;
the core forwards game-window motion and the five button states through the
mouse record until Esc, focus loss or the request clearing releases it. The
shell maps motion to the chosen stick (smoothing the speed over about 30 ms)
and buttons to their actions for player 1. The core owns the window and its
input events; the shell owns the pad report it publishes back.

The core reads the section only when the input sink is configured. It binds a
controller to every port the keyboard did not take, so all four records reach the
guest; the bindings are not persisted. Core2's implementation is
`core/xgrid2/xgrid2_xgdi.c`, which opens the named section on Windows or the
shared-memory file path on POSIX and uses the same seqlock and latency rules.
The sink is used on Windows, Linux and macOS for normal Xbox launches: the shell maps host gamepads (SDL3 on every
host, including DirectInput/HID PlayStation pads, with native XInput fallback
on Windows) and publishes all four ports. A Chihiro launch leaves the sink
empty because the cabinet reads its controls through the core's SDL path.

The core and the shell share one pad record. `xgrid-core/input/xgrid-host-input.*`
reads the XGD sink when it is active and otherwise dispatches to a registered
SDL source, so controller updates and rumble do not branch on XInput/SDL in the
sink. The shell's `IHostPadReader` is the matching host-side interface for
SDL3 and the Windows XInput fallback.

When input recording is enabled, the core samples the four records it reads and
writes a changed sample with a guest frame number and a QEMU virtual-time offset
for display. Version 2 recordings also store the core build, title ID, guest RAM
hash at record start, and the end frame/offset; the core refuses replay from
another core build, a different title or a machine state whose RAM hash does not
match. Replay sits in front of the live section and returns recorded samples at
the same guest frames, so the guest sees the same pad history after a save-state
load. `INPUT INFO`, `INPUT PLAY UNTIL` (replay to a guest frame and pause) and
`INPUT RERECORD START` (replay a prefix in guest frames then record live tail
input) support the shell's TAS studio timeline, rerecord loop and deterministic
scrub/verification.
The shell never receives or rewrites the input stream. See
[Input recording and replay](../guides/input-recording.md).

The TAS studio page edits the timeline in the shell: markers, frame counts and
four input lanes are drawn from recording metadata, never from a frame. The
shell-owned input display panel is page chrome; the optional overlay over the
picture is a core-drawn overlay selected with `DISPLAY INPUT-OVERLAY`.
Determinism checks compare the core's guest RAM hash (`MEMORY HASH`) with a
core-side frame hash (`FRAME HASH`): the core hashes its own rendered frame and
returns only a 32-bit hash and geometry. The matching save state for a TAS
recording is captured and loaded through the existing save-state commands and
stored by name in the recording sidecar.

## Core statistics

`STATS` returns a size-negotiated snapshot of the running machine. The leading
fields match the original 56-byte layout:

```text
uint64 frame_count    guest flips since start
uint32 frame_rate     guest flips per second
uint32 frame_time_us  last guest frame duration
uint32 draw_calls     draw calls in the last guest frame
uint32 vram_bytes     emulated VRAM size
uint32 title_id       running XBE title ID, zero before it is known
uint32 reserved       zero
uint32 audio_mode     0 none, 1 WASAPI shared, 2 WASAPI exclusive, 3 WASAPI silent, 4 SDL (Core2)
uint32 audio_buffer_frames
uint32 audio_frequency
uint32 audio_padding_frames
uint64 audio_underruns
```

The extended tail adds p50/p95/p99 and maximum guest frame times, a
p99-derived 1% low, present-late count and worst lateness, the last capture
path's total/readback/encode time, the last GL shader/program and Vulkan
shader/pipeline compile times, shader and pipeline cache hits, misses and LRU
evictions, the recording encode queue depth and dropped frames, the negotiated
WASAPI shared-mode engine period, the monitor refresh rate, the Vulkan
presentation and HDR modes, the configured frame-rate limit (`-1` Auto, `0`
unlimited, `1..1000`) with its resolved effective cap, and the last completed
frame's texture-upload, surface download/upload, surface-to-texture fallback,
shader-generation, pipeline-bind and inline-draw counters, the presented frame
count and rolling presented-frame interval p50/p95/p99/max/mean, and the rolling
input delivery latency window (sample count plus p50/p95/p99/max/last). The
extended layout is version 11 at 264 bytes; counters wider than the wire fields
saturate at their 32-bit maximum rather than wrapping.

The counters come from the core's frame, NV2A and audio profiling state. The
shell reads them for the Activity page and headless reports; it never samples
the picture. Both hosts use the same `STATS` command. Core2 fills its `STATS`
snapshot from xbased's APU output ring (mode 4, SDL, with buffer, queued,
period and underrun counters), its own presented-frame cadence window and input
latency window, and its presentation deadline lateness; its audio line is
labelled SDL rather than WASAPI.
`STATS_SUBSCRIBE` selects a core-side tick interval; the shell refreshes on the
resulting `stats tick` event instead of polling on a fixed UI timer, keeping
only the newest tick per monitor batch for one `STATS` read and formatting the
Activity header only while that page is visible (diagnostics export formats the
stored snapshot on demand).

## Save states

A save state is xemu's own QEMU snapshot of the machine: RAM, devices and the
block state. It is stored in the qcow2 HDD image, in a dedicated qcow2 store
when the HDD is raw or read-only, or in the Chihiro snapshot store. The VM-state
stream is wrapped in XGrid's versioned container (`XGSNAP01`, zlib compression
and a SHA-256 header); loading decodes and verifies it before restoring and
falls back to raw streams for older snapshots. Core2 wraps its `.hxs` payloads
in the same container. The shell queues a request through the separate-process
control channel:

```text
SNAPSHOT_SAVE / SNAPSHOT_LOAD / SNAPSHOT_DELETE / SNAPSHOT_REFRESH
SNAPSHOT_STATUS / SNAPSHOT_ERROR / SNAPSHOT_COUNT / SNAPSHOT_NAME / SNAPSHOT_SIZE
```

The request slot accepts one operation at a time. A request made before the main
loop exists is refused so the shell can retry.

The request runs as a bottom half on the core's main loop because the block layer
requires the main thread. The shell polls the status and reports completion; the
save-state preview is a separate screenshot captured by the core's render path,
not a thumbnail stored inside the snapshot.

## Playback control

Pause, resume, frame step and speed use the `PAUSE`, `STEP`, `SPEED_GET` and
`SPEED_SET` commands through the control channel. A separate process receives the
same operations over the loopback control channel, with the
registered `XGrid.SetSpeed` window message kept as a fallback:

```text
PAUSE <0|1>   STEP   SPEED_GET   SPEED_SET <multiplier>
```

A request is queued and applied as a bottom half on the core's main loop. A pause
stops the machine on the next published frame; a frame step resumes from that
frame boundary and stops the same way after the next one. When no frame is
published (the display sink is off), a short timer stops the machine instead. The
shell keeps the paused state it asked for and reports it in the status bar, the
toolbar and a badge over the picture.

Fast-forward scales the guest's `QEMU_CLOCK_VIRTUAL` and the vblank interval
together, so the vCPU timers, the Xbox TSC and the presented frame rate all run
at 1-8×. The mapping stays continuous across scale changes (including returning
to 1×) and virtual-clock timer deadlines are converted to host poll timeouts, so
guest timers and audio do not stall when fast-forward ends. The core draws a
speed badge over its own picture (`Fast-forward x4`, `x8` or another multiplier,
then a short `Normal speed (1x)` notice). The shell cycles 4× → 8× → 1× with
`Space` or **Emulation → Fast-Forward** and restores 1× on pause or session
end. The separate process receives the change over the control channel, with
the registered `XGrid.SetSpeed` window message as a fallback; the shared input
header carries the current speed for immediate shell readback. The core also
paces the APU frame loop with the virtual-clock scale and mutes host audio
while scaled, so titles driven by APU timing and notifiers run at the requested
pace and resume cleanly at 1×.

## Control channel

A separate core process enables a loopback control channel when the shell sets
`XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN`. The core binds `127.0.0.1` on a
random port, writes the port to the file and accepts one token-authenticated
connection. Commands are LF-terminated lines; snapshot names, disc paths and
error text use base64 so any path can be carried without escaping. The channel
covers pause/resume, frame step, speed, snapshot save/load/delete/refresh/list,
disc load/eject/status, media probe/browse, memory-unit attach/detach/status/path,
recording, input recording and guest memory, and screenshot
requests. It never carries the picture; recording and screenshots ask the core
to sample its own frame, and memory transfers are chunked and range-checked by
the core. The
port file is removed when the core stops; the token stays in the process
environment and is not written to disk.

Both the primary core and Core2 expose this line channel and an optional HTTP
listener on Windows, Linux and macOS; Core2's line server lives in
`core/xgrid2/xgrid2_server.c`. The HTTP listener writes its port to
`<port_file>.http`, requires the same token as `Authorization: Bearer <token>`
(or `X-XGrid-Token`), and runs every request through the same line-command
dispatcher; see [HTTP control transport](http-transport.md). Core2 compiles the
shared runtime settings resolver: its launch options populate the base
configuration layer, environment variables override them, and
`CONFIG GET/SET/RESET` plus the `DISPLAY` commands use the command layer in the
same JSON schema as the primary core. Core2's binary `STATS` result is carried
base64-encoded in the JSON envelope's `data`.

## Disc change

The running console can change its disc without a power cycle:

```text
DISC_LOAD <path>   DISC_EJECT   DISC_STATUS   DISC_ERROR
```

The request runs as a bottom half on the core's main loop, where the block layer
expects it. The medium format follows the file extension (`.iso`/`.xiso` through
`xgridiso`, `.cci` through `xgridcci`, `.chd` through `xgridchd`, `.zar` through
`xgridzar`); a folder with `default.xbe` (or its `default.xbe`) selects
`xgridfolder` and opens the executable as the block provider. The tray is cycled
so the guest notices. The shell polls the status, then updates the current
title. This goes through the separate-process control channel. Core2 performs
the change on its own main loop at the guest CPU's pause point: the new image is
validated before the old disc closes, disc reads and reader folder walks are
drained, open disc files are re-bound by path or ended, mods file overlays are
reapplied, the disc cache restarts, and the virtual tray change count advances.
A failed load keeps the current disc and reports `Failed` plus `DISC_INVALID`.
When the core manifest lacks `disc-swap`, the shell instead stops the core and
starts a new process with the chosen image; a playlist **Next disc** restart
keeps the playlist position and play session. When the guest requests a disc
change during a running playlist, the shell shows a **Next disc** prompt naming
the next image.

## Media probe and browse

The core can identify and browse media without starting it. `MEDIA PROBE <path>`
opens a private reader for the file, reads the XDVDFS root table and the root
`default.xbe`, and returns one JSON object with the container format,
game-partition offset, title id, title name, region, certificate version and
disc number. ISO/XISO stay raw so the retail XGD lead-in is visible; CHD, CCI,
ZArchive and extracted folder readers map the game partition to LBA 0 (the
folder format is `folder`). A loose `.xbe` is read directly. The work runs on
one media worker thread and never opens the guest's
block graph, so a cold multi-gigabyte image does not stall the machine. The
probe never changes the inserted disc or the machine. A request emits
`MEDIA_PROGRESS` state events at 0, 50 and 100 and fails with `MEDIA_TIMEOUT`
after 30 seconds instead of waiting forever. Successful results are cached under
the per-user cache directory by file size, modification time and a 64 KiB
header hash, so a repeated probe skips the open; failed probes are not cached.

`MEDIA BROWSE <path> [index...]` lists one directory of the same media. It
detects the FATX superblock used by memory-unit images and otherwise searches
the XDVDFS game-partition offsets. Each optional index selects a directory entry
from the previous listing, so the shell navigates the tree without re-encoding a
path and the core caps one response at 4096 entries. The JSON carries the
filesystem, container, partition offset and entries with a name, raw attribute
byte, first sector or cluster, size and directory flag. Both commands share the
direct readers, the media worker and the one command dispatcher; neither
touches the picture or the running machine. The shell runs one machine-less
media service process for library scans and pre-launch identity, and a disc
inserted during a session uses the running core's probe; both use the same
command contract. Core2 implements the same commands and `-media-service` mode
with xbased's readers plus the shared XGrid ZArchive decoder compiled against
the `core/xgrid2/xgrid-core-compat` shim: ISO/XISO, CHD, CCI, entry-form and
synthesized file-tree ZArchives, extracted game folders and loose `.xbe` files
return the same response shape and certificate identity (the folder and
file-tree ZArchive `streamSize` are the synthesized image lengths), and FATX
listings cover memory-unit images. Both cores' disc engines map those
containers to the same guest XDVDFS volume, and Core2's mods, disc identity and
save-state compatibility paths use the same reader. When the selected core's
manifest lists `media`, the shell resolves its media service against that core
instead of forcing the primary build.

## Console trainers

The shell's Memory and cheats workbench manages Xbox scene trainer files
(`.etm`/`.xbtf`) under `<data>/trainers/<TITLEID>/`, saving the enabled option
states in `selected.json`. Both cores execute armed trainers once before the
title's entry point without changing the disc image:

- The primary core reads `XGRID_TRAINERS_FILE` (written per launch as
  `xemu/xgrid-trainers.txt`) in the block overlay. `core/xgrid-core/trainers/`
  parses the trainer metadata and option states, extends the highest-VA XBE
  section with a new preloaded block per selected trainer, patches the `.xbtf`
  helper table and rewrites the encoded XBE entry to a start stub. The stubs
  chain the selected trainers in order, restore registers and jump to the
  original entry point. Messages use the `xgrid-trainers:` log prefix.
- Core2 receives each armed trainer as an `xcheat=<path>|<states>` core option
  and passes it to xbased's native trainer loader
  (`core/xbased/native/core/xcheat.c`), which places the block before entry and
  runs the same `.xbtf` helper routines. Its manifest advertises `trainers`; a
  manifest without the feature launches without trainer options. Messages log
  under `xbased-native: cheats:`.

Both cores skip files for another title id or with damaged headers; the launch
plan arms at most eight files and only those with at least one option enabled.
The helper routines copied into the primary core's trainer module are the
GPL-2.0-or-later XBMC4Xbox guest bytes recorded in `THIRD_PARTY_NOTICES.md`.

## Texture packs

The shell's **Game info > Texture packs** card manages opt-in PNG/DDS
replacement packs under `<data>/texture-packs/<TITLEID>/`. Each pack folder
contains `<16-hex-hash>.png` or `.dds` files and optional `pack.json` metadata;
`selected.json` stores the enabled folder names and the per-title dump switch.
The launch planner passes enabled folders in sorted-name order (up to 32) and
writes `xemu/xgrid-texture-packs.txt`; `XemuCoreProcess` sets
`XGRID_TEXTURE_PACKS_FILE` for both cores and sets `XGRID_TEXTURE_DUMP_DIR` to
`texture-dumps/<TITLEID>` when dumping is on. Core2 also accepts standalone
`--texture-packs FILE` and `--texture-dump-dir DIR` options.

`core/xgrid-core/textures/xgrid-texture-packs.c/.h` is shared by both cores. It
parses the folder list, lazily loads PNG/DDS replacements with generated mip
chains, and implements the canonical Xbox format decoder and FNV-1a 64 identity
over `XGTEX1`, width, height and unswizzled RGBA8 level-0 pixels. The same
decoded RGBA8 image is written as `<hash>.png` when dumping is enabled. The
module's stb_image PNG decoder is vendored under `thirdparty/stb_image/`; texture
dumps use the existing stb_image_write library.

- The primary core adds `hw/xbox/nv2a/pgraph/texture-packs.c/.h`.
  `pgraph_texture_pack_identity()` runs on a new texture binding or changed
  guest content and dumps/hashes eligible 2D swizzled textures. The OpenGL
  renderer creates an RGBA8 texture with identity swizzle and the replacement mip
  chain in `gl/texture.c`. The Vulkan renderer stores the replacement in the
  binding, includes its hash in the texture key so reused VRAM addresses cannot
  keep stale art, creates an RGBA8 image with identity view swizzle, uploads the
  replacement mip chain in `vk/texture.c`, and makes the generated pixel shader
  skip the original format's component mapping for overridden stages
  (`vk/shaders.c`).
- Core2's HLE front-end (`hw/xbox/hle/pb/pbres.c`, recorded as xbased patch 0031)
  hashes the decoded level-0 texture after upload decode, dumps it when
  requested, and if a replacement exists allocates the replacement RGBA8 mip
  chain in the draw arena and sends it as an `A8B8G8R8` texture with the new
  dimensions; the existing Vulkan texture upload/sampler path handles the rest.
  Its manifest advertises `texture-packs`.

With no pack selection and no dump folder configured, the core module is
inactive and the texture hot paths return before decoding or hashing. Wrong
replacements can corrupt a title's graphics; the disc image, firmware, HDD and
memory cards are never modified. The format and authoring rules are in
[Texture packs](../guides/texture-packs.md).

## Memory units

A memory unit (XMU) is an 8 MiB FATX image in one of two expansion slots on a
bound controller. The shell writes the chosen images into the generated
`[input.peripherals.*]` sections, so the core restores them at controller bind
time. A running console changes cards through the `XMU` commands:

```text
XMU_ATTACH <player> <slot> <path>   XMU_DETACH <player> <slot>
XMU_STATUS                          XMU_ERROR
XMU_ATTACHED <player> <slot>        XMU_PATH <player> <slot>
```

The USB device must be created or removed on the core's main loop, so the
request is queued and polled like a disc change. `ui/xemu-input.c` reports every
bind and unbind to `xgrid-core/xmu/` so the shell's slot list stays accurate
without reading input state from its own thread.

The live device belongs to the core. The shell lists a card through the core's
`MEDIA BROWSE` FATX reader; `MemoryCardImage` opens the same file only for
export and for the validated writes. Import, new folder, rename and delete
write a temporary copy of a detached card, verify the result, and only then
replace the image; a card mounted on a running core cannot be edited. Creating
a blank card is likewise a host-side image write before attachment.

Core2 implements the same eight memory-unit slots through
`core/xgrid2/xgrid2_xmu.c` and xbased patch 0025. Each attached card is an
8 MiB FATX image; Core2 validates it, extracts its files into
`xemu/mu/slotN` for xbased's kernel folder file layer, and writes the folder
back into the FATX image (temporary file, geometry validation, atomic replace)
when the card is ejected or the core stops cleanly. Patch 0025 adds eight
memory-unit partitions (`\Device\MU_0`..`MU_7`), per-slot raw volume metadata,
image-backed USB memory units and runtime plug/eject on each controller hub
port; the legacy xbased `mu=1` folder unit remains accepted. `BuildCore2Arguments`
passes saved cards as `--mu PLAYER:SLOT:PATH`; the control channel runs
`XMU ATTACH/DETACH` on a worker with the same `PENDING`/`COMPLETED`/`FAILED`
status and error text as the primary core. The Core2 manifest advertises
`memory-units`; a manifest without it still gets the stable unsupported
contract and the shell disables attach/create/edit while that core is selected
or running. The shell reads and edits the image file only while the card is
detached; edits stay blocked while a running core has it attached.

## Xbox Live Communicator

An Xbox Live Communicator (XBLC) is an emulated USB `045e:0283` device attached
to one of the same controller expansion ports as a memory unit. The generated
`[input.peripherals.*]` section uses peripheral type `2`; `ui/xemu-input.c`
creates the `usb-xblc` device on the controller's internal hub when it binds the
controller, and unbinds it when the controller is released. One slot cannot
hold both a memory card and the headset.

`hw/xbox/xblc.c` implements the two class-`0x78` interfaces with isochronous
endpoints 0x04 (earpiece OUT) and 0x85 (microphone IN). Its audio streams come
from `xgrid-core/audio/xgrid-host-audio.c`, never SDL directly. The streams open
on the first voice sample-rate request or data packet, so a title that never
uses voice does not hold the host microphone. Each 1 ms frame carries the
title's mono 16-bit sample share (8, 11.025, 16, 22.05 or 24 kHz, with
fractional frames alternating counts); short microphone reads are padded with
silence, the capture backlog is capped at 100 ms and the earpiece queue at
200 ms. `[audio.xblc]` selects microphone and earpiece enable and their 0-2
gains. `xgrid-core/audio/xgrid-xblc.c` holds the frame-sample, rate-index and
gain helpers and the `test-xgrid-xblc` unit test.

Core2 attaches the Communicator in player 1 slot A with `voice=1` and maps the
shell's microphone/earpiece switches and gains to xbased's `voicemic=0|1`,
`voicemicgain=G`, `voiceear=0|1` and `voiceeargain=G` options (patch 0008).
xbased opens the host recording/playback streams only when the corresponding
part is enabled, scales 16-bit mono samples for the configured gain and leaves
the defaults enabled at 100%. Other Communicator slots are rejected before
launch.

## Audio path

The MCPX APU mixes the guest voices and DSP output. When `[audio] surround` is
enabled the VP routes each voice's speaker mixbins to six channels and the GP
supplies its six speaker outputs (FL FR C LFE BL BR); otherwise the mix is
folded to stereo. The monitor stores each 5.3 ms frame in a small ring buffer;
the host output device (`xgrid-core/audio/xgrid-host-audio-device.c`) drains it
through the selected QEMU backend (WASAPI, DirectSound, PulseAudio and so on).
The QEMU audio mixer carries the six-channel voice for that output, and the
backends pass the six-channel layout through (WASAPI and DirectSound use the
WAVE_FORMAT_EXTENSIBLE 5.1 layout, WAV writes a six-channel extensible file,
and the SDL host stream accepts six channels). A backend or endpoint that
cannot take six channels makes the monitor fall back to the stereo fold. The
monitor's host audio stream
(`xgrid-core/audio/xgrid-host-audio.c`) stays open as a pacing clock and is
muted while the QEMU voice is active, so the selected backend is the only host
output. If the QEMU voice cannot open, the host stream is the fallback. Null and
WAV never open a speaker path; WAV receives the same mix.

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

A benchmark that only counts frames selects the sink's counters-only mode
(`present.sink-mode=1`). The section is then just the 32-byte header, and the
core skips the GPU readback, the RGBA-to-BGRA conversion and the pixel copy.
The full-pixel sink reuses a grow-only CPU readback buffer on both renderers,
copies Vulkan readback rows directly into destination order, and converts RGBA,
BGRA and RGB565 rows with SSE2 fast paths and scalar tails. Screenshots and
recordings keep the same core-owned picture and never route pixels through the
shell. That capture path reuses a three-slot Vulkan readback ring allocated
from coherent host-cached memory when available (falling back to write-combined
host memory) or a GL capture framebuffer with two synchronous pixel-pack buffers
and a three-slot asynchronous recording ring, so a capture does not allocate a
new target per frame. Recording leases a persistent ring slot asynchronously:
the render thread submits the GPU copy and returns, while the encode worker
waits for the slot, receives top-down RGB8 pixels and returns the slot to the
ring. When a recording sample is due but the sink cannot start a capture, the
render loop advances the recorder schedule with `xgrid_record_skip_frame()`
instead of forcing duplicate presentations until a slot returns.

## Core capabilities

The core build scripts (`scripts/build-native-xemu.ps1` on Windows and
`scripts/build-native-xemu.sh` on Linux) write `xgrid-core.json` beside the core:

```json
{
  "core": "xgrid",
  "version": "0.8.139",
  "build": "0123456789ab",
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
failures stay in the local log. A faulted native core adds a `DIAGNOSTICS`
snapshot and the newest crash report's summary and backtrace text; the binary
dump stays local. The same diagnostics project owns the startup statistics hit,
the GitHub release check and the donation verification client. None of these
calls run on the emulation thread, and every one is best-effort: a network
failure is logged and ignored.

The donation banner is presentation state. `HasDonated` lives in
`settings.json`, and only a successful verification response stores it. The
banner's close button is a per-run choice that is not saved, so it returns on
the next start until a donation is confirmed; fullscreen hides the shell chrome
temporarily.

## Related pages

- [xemu baseline differences](upstream-differences.md) — the historical delta
  from pristine xemu 0.8.139.
- [Configuration](configuration.md) — files, paths and environment variables.
- [Service endpoints](service-endpoints.md) — every outbound call and opt-out.
- [The native core](../development/core.md) — building and extending the core.
- [Save states](../guides/save-states.md) — user-facing behavior.
