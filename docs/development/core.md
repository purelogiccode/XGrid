# The native core

The XGrid core began from xemu 0.8.139 and is now maintained directly in
`core/`. It is a custom enhanced and patched core that **evolves separately from
the original xemu codebase**. For the historical comparison with pristine xemu,
see [xemu baseline differences](../reference/upstream-differences.md).

## Tree structure

```text
core/
  <xemu 0.8.139 lineage and its QEMU base, maintained as XGrid's core>
  xgrid-core/          XGrid-owned native code
  hw/xbox/chihiro/     ported Sega Chihiro machine and cabinet devices
  block/blkmemory.c    memory-backed block driver for the Chihiro DIMM
  xemu-patches/        patch record for upstream edits
  XGrid.Xemu.Tree.csproj
  dist/                build output (git-ignored)
```

### `xgrid-core/`

| File | Role |
| --- | --- |
| `block/xgrid-iso.c` | Shared XDVDFS game-partition detection for the XISO, CHD and ZArchive drivers. |
| `block/xgridiso.c` | ISO/XISO block driver; maps the detected game partition (optimized XISO or full Redump) to LBA 0. |
| `block/xgridcci.c` | CCI block driver; LZ4 sectors through vendored libCCI, with split-part discovery and game-partition mapping. |
| `block/xgridchd.c` | CHD block driver; decodes hunks on demand through libchdr and maps the detected game partition. |
| `block/xgrid-decode-cache.c`, `.h` | Bounded multi-block decoded cache with hash-indexed lookup, free-list allocation, O(1) LRU eviction and a guest-priority sequential read-ahead worker whose queued prefetch is cancelled on random seeks; shared by CHD, CCI and ZArchive. |
| `block/xgridzar.c` | ZArchive block driver; maps the entry-form `.iso` or the synthesized XDVDFS volume through the shared reader. |
| `block/xgrid-zar-image.c` | ZArchive decoder shared by the block driver and the media worker: zstd blocks, entry-form `.iso` and file-tree XDVDFS synthesis. |
| `block/xgrid-xdvdfs-image.c`, `.h` | Shared synthesized XDVDFS volume builder used by file-tree ZArchives and extracted game folders. |
| `block/xgrid-folder-image.c`, `.h` | Extracted game folder reader: scans a folder with `default.xbe` into the shared synthesizer and reads host files on demand. |
| `block/xgridfolder.c` | Folder block driver (`xgridfolder`) exposing the synthesized XDVDFS volume to the guest DVD drive. |
| `media/xgrid-media.c`, `media/xgrid-media-path.c`, `media/xgrid-media-image.c`, `media/xgrid-media-worker.c`, `media/xgrid-media-cache.c`, `media/xgrid-media-fatx.c` | Media probe and browser: direct ISO/XISO/XBE/CHD/CCI/ZArchive/folder readers, the XDVDFS root/XBE certificate identity parser, FATX directory listings and a one-thread worker. Successful probes are cached by size, timestamp and a 64 KiB header hash. |
| `media/xgrid-dvd-auth.c`, `media/xgrid-dvd-auth-core.c`, `media/xgrid-dvd-auth.h` | Xbox DVD authentication: MODE SENSE(10)/MODE SELECT(10) page `0x3e` challenge state, the synthetic encrypted Sphinx challenge table and signed READ DVD STRUCTURE security sector, and the guest kernel public-key replacement. |
| `chihiro/xgrid-chihiro-disc.c`, `.h` | Core-native Chihiro source mount: reads cue/bin, MAME CHD, ZIP and XBOXOG ISO sources into the DIMM, parses ISO 9660 and MAME key archives (`.data`/`.pic`), verifies the key against the FATX superblock, decrypts the FATX image and synthesizes the FATX tree for an XBOXOG ISO. |
| `display/xgrid-display.c` | Presentation filter/overlay and shader-preset selection plus the headless frame sink (Windows named section or POSIX shared memory). |
| `display/xgrid-frame.c`, `.h` | Renderer-neutral frame surface helpers, reusable-destination RGBA8 conversion and SIMD-accelerated row swizzles shared with the headless sink. |
| `display/xgrid-video-timing.c`, `.h` | Guest VGA vertical-total and vblank refresh interval helpers; 625-line PAL50 modes use a 20 ms interval, all other modes 60 Hz. |
| `display/xgrid-pvideo.c`, `.h` | PVIDEO overlay register decoding for both overlay buffers, shared by the GL and Vulkan display compositors. |
| `display/xgrid-subframe.c`, `.h` | CRT beam simulator subframe scheduling: beam-preset detection, display-refresh fit (2-8 refreshes per console frame), and new-frame/next-subframe/rescan/hold decisions; covered by `test-xgrid-subframe`. |
| `display/xgrid-frame-capture.h`, `display/xgrid-frame-sink.c`, `.h` | Renderer-neutral frame surface and async capture-lease contract; sink dispatch for present, screenshot, synchronous read, capture and poll. |
| `ui/xemu-overlay.cc` | Core-side frame-rate and diagnostics overlay: present counters, bounded graph history, the text, graphs and rasterised RGBA panel both presenters composite. Not part of the emulated picture. |
| `diagnostics/xgrid-renderdoc.c`, `.h` | Off-by-default RenderDoc capture policy (`XGRID_RENDERDOC_FRAMES`/`XGRID_RENDERDOC_DELAY_FRAMES`) and one finite frame-boundary schedule shared by the GL and Vulkan renderers. |
| `audio/xgrid-host-audio.c` | Host audio stream interface for the APU monitor pacing clock and the Xbox Live Communicator headset; SDL stays out of `hw/`. |
| `audio/xgrid-host-audio-device.c` | Host output-device interface over the selected QEMU audio backend; the APU monitor uses it instead of QEMU audio types. |
| `audio/xgrid-xblc.c`, `.h` | Xbox Live Communicator helpers: frame sample counts for 8-24 kHz, vendor sample-rate lookup and gain clamping; covered by `test-xgrid-xblc`. |
| `cpu/xgrid-p3-approx.h`, `cpu/xgrid-p3-tables.h` | Pentium III SSE reciprocal/reciprocal-square-root table approximation for the TCG i386 helpers (`target/i386/ops_sse.h`, patch `0233`), with Bochs LGPL-2.1-or-later tables and the `test-xgrid-p3-approx` unit test. |
| `cpu/xgrid-cpu-pace.c`, `cpu/xgrid-cpu-pace.h` | Optional CPU clock cap shared by the TCG instruction-budget refill and its unit test: 1.45-cycle average per guest instruction (1977 ps at 733 MHz, 1035 ps at 1.4 GHz), a 4096-instruction budget and a 2 ms maximum debt lag; `test-xgrid-cpu-pace` covers the schedule, lag and configuration state. |
| `snapshot/xgrid-snapshot-format.c`, `.h` | Versioned snapshot container shared by both cores (64-byte `XGSNAP01` header with sizes and SHA-256, zlib payload); compact self-contained SHA-256; `test-xgrid-snapshot` covers vectors, round trips and damage rejection. |
| `snapshot/xgrid-snapshot-channel.c`, `.h` | QIOChannel output filter for the primary core's qcow2 VM-state stream: compresses chunks, finalizes zlib, writes the header with stored digest/size on close. |
| `window/xgrid-host-window.h` | Host window contract: native handles, size, visibility, fullscreen and focus; `ui/xemu.c` implements it for SDL, the presenters consume it, and the shell only locates/focuses the separate game window. |
| `gl/xgrid-host-gl.h` | Host GL entry-point contract used by the macOS debug loader; `ui/xemu-gl-context.c` implements it and owns the SDL offscreen context behind `gloffscreen.h`. |
| `gl/xgrid-shader-cache.c`, `.h` | Bounded serializer/parser for the OpenGL shader cache file format. Rejects corrupt, oversized or mismatched records before allocation; covered by `test-xgrid-shader-cache`. |
| `input/xgrid-host-input.c` | One pad record and source interface: the XGD shared sink is built in, SDL registers as a fallback, and controller/rumble dispatch no longer branches in the sink. |
| `input/xgrid-input.c` | Input sink; reads one 56-byte pad record per Xbox port (including the shell publish timestamp), measures shell-to-controller delivery latency, writes the rumble tail and mouse motion/button record for the shell, reads its mouse capture-request flag, and feeds the input recorder/replayer. |
| `input/xgrid-input-latency.c`, `.h` | Shared rolling 300-sample input delivery latency window and host monotonic clock used by the primary core and Core2. |
| `input/xgrid-input-record.c`, `.h` | Core-side `.xgin` input recorder and frame-aligned replayer. |
| `control/xgrid-control.c`, `.h` | Token-authenticated loopback control channel for the separate-process host. |
| `control/xgrid-http.c`, `.h` | Optional HTTP listener beside the line channel: `POST /command`, `GET /events` and `GET /health`, sharing the same token and command decoder. |
| `record/xgrid-record-mp4.c`, `record/xgrid-record-x264.c` | Core-side recorder and x264 software backend: H.264 or AV1 MP4, PCM audio and one bounded encode worker. |
| `record/xgrid-mp4.c`, `.h` | MP4 writer for `avc1`/`avcC` H.264 or `av01`/`av1C` AV1 video and `sowt` PCM audio. |
| `record/xgrid-record-encoder.c`, `.h`, `record/xgrid-record-encoder-names.c` | Encoder preference parser, runtime probe order and shared RGB-to-NV12/I420 and H.264 AVCC/AV1 `av1C` helpers. |
| `record/xgrid-record-nvenc.c`, `record/xgrid-record-amf.c`, `record/xgrid-record-qsv.c`, `record/xgrid-record-videotoolbox.c`, `record/xgrid-dynlib.c`, `.h` | Hardware encoder backends behind the runtime probe: NVENC, AMF, oneVPL/QSV and macOS VideoToolbox, with H.264 or AV1 as available. Vendor runtimes are loaded from the host and never bundled. |
| `record/xgrid-record-avi.c` | MJPEG AVI 1.0 fallback writer with PCM audio, used when x264 is not available. |
| `record/xgrid-record-queue.c`, `.h` | Bounded encode queue and one worker; recording hands it capture-ring leases instead of copying frames. |
| `abi/xgrid-core.c` | Core operations behind the command handlers: playback, save states, disc changes, memory units, host audio, guest-memory access and statistics. The loopback and HTTP transports share the command dispatcher. |
| `presets/` | Bundled libretro slang CRT presets with per-file notices and `README.md` provenance; consumed when the optional librashader runtime is present. |
| `thirdparty/libchdr/` | Vendored libchdr 0.3.0 (BSD-3-Clause). |
| `thirdparty/libcci/` | Vendored libCCI (GPL-2.0-or-later), built against the host LZ4. |
| `thirdparty/stb_image_write/` | Vendored stb_image_write 1.16 (public domain or MIT) for the AVI fallback encoder. |
| `thirdparty/ffnvcodec/` | Vendored NVIDIA NVENC API 13.0 header (MIT) for the runtime-loaded NVENC backend. |
| `thirdparty/amf/` | Vendored AMD AMF 1.5.3 core/component headers (MIT, including AMD's media-technology notice) for the runtime-loaded AMF backend. |
| `thirdparty/vpl/` | Vendored Intel oneVPL 2.17 encoder/dispatcher headers (MIT) for the runtime-loaded QSV backend. |
| `thirdparty/librashader/` | Vendored librashader 0.12.0 C headers (API 5, ABI 2, MIT) for the optional dynamically loaded MPL-2.0 Vulkan shader-preset runtime. |
| host `x264` | Optional software H.264 encoder detected by pkg-config; it is the hardware-encode and MP4 fallback and the MP4 recorder is built when it is available. |
| `meson.build` | Wires the additions into the xemu build. |

### `xemu-patches/`

`core/xemu-patches/` is the provenance record for upstream edits. It includes
the shell-pad binding in `ui/xemu-input.c` that gives players 1–4 a controller
to feed, the core-side presentation filter/overlay, the exit-time GL guard in
the Windows DXGI presenter, the WGL interop attachment fix, the guest-clock part
of fast-forward, the disc-driver selection in `system/vl.c`, the DirectSound
device option plus the `-audio-drivers` probe, and the Sega Chihiro machine and
its Xbox integration. The historical in-process DLL record is retained, but the
tree it described has been reverted: the Windows `sigsetjmp` shim, the
configurable QEMU thread stack and the library-mode run entry point are gone.

XGrid-native additions live in `core/xgrid-core/`; new changes are ordinary
commits in this repository. Upstream xemu is a reference and a source of
selective fixes, not a release-for-release merge obligation. See
[Core lineage and upstream](xemu-upstream.md) for the upstream revision markers
and the weekly report, and [Native dependencies](dependencies.md) for the
dependency manifest, the Windows host lock and the update policy.

Two recent native fixes are worth knowing when reading the tree:

- The NV2A texture path skips a texture whose descriptor runs past the top of
  VRAM instead of asserting, in both the OpenGL and Vulkan renderers (0156);
  `hw/xbox/nv2a/pgraph/texture-bounds.h` holds the shared range check.
- The DSP interpreter implements the DSP56300 `EXTRACT`, `EXTRACTU`, `INSERT`,
  `CLB` and `BSCC` instructions and treats unmapped X/Y accesses as unmapped
  instead of aborting (0157).

### Host boundary

`hw/` and `system/` are compiled on Windows, Linux and macOS. Their code must
not include `<windows.h>`, `<X11/...>`, `<Cocoa/...>` or SDL directly; platform
calls belong behind a host interface. The gate scans both trees:

```powershell
python .github/scripts/host_include_check.py
```

It fails on a new include and on a baseline entry that no longer exists; its
unit test is `.github/scripts/test_host_include_check.py`. The recorded
exception list is empty: the SDL GL context lives in `ui/xemu-gl-context.c`
behind `gloffscreen.h`, the macOS GL entry-point lookup goes through
`xgrid-core/gl/xgrid-host-gl.h`, and the APU monitor, USB headset and process
entry point no longer include SDL. The native-core CI job runs the same check.

## Renderers

The NV2A has three renderer backends:

| Backend | Path | Host |
| --- | --- | --- |
| OpenGL | `hw/xbox/nv2a/pgraph/gl/`, shaders in `pgraph/glsl/` | All |
| Vulkan | `hw/xbox/nv2a/pgraph/vk/`, shaders in `pgraph/glsl/` | Builds with Vulkan |
| NULL | `hw/xbox/nv2a/pgraph/null/` | All |

Each backend is one entry in PGRAPH's static `PGRAPHRenderer` table; PGRAPH owns
state extraction and calls the selected backend's operations. The build runs
`XGridCore -renderers`, which prints the table ids, and writes that list into
`xgrid-core.json`. A build therefore lists exactly the backends it compiled.
Direct3D 11 was a Windows-only development backend and has been removed; Vulkan
covers Windows on the same source as the other platforms.

Every presented frame is published as an `XGridFrameSurface`
(`xgrid-core/display/xgrid-frame.h`): a versioned, pointer-free description
with a kind (GL texture, Vulkan image or CPU memory), format, size, native
handle, memory pointer and a fence slot. `nv2a_get_framebuffer_surface()` fills
it and the display path reads only that contract. OpenGL publishes its display
texture; Vulkan publishes the `VkImage` directly and presents it through the
Vulkan sink, so the display path never receives a copied frame.

Vulkan applies the Xbox texture component swizzle with
`VkImageViewCreateInfo::components` where the device supports it. When
`VK_KHR_portability_subset` reports `imageViewFormatSwizzle` as unavailable
(MoltenVK), the image view keeps the identity mapping and the generated pixel
shader remaps the fetched texel; the depth-texture format markers are preserved
on the same path.

A renderer switch is a four-phase handoff in PGRAPH. The request waits until
the display loop has released its framebuffer claim and the frame mailbox is
clear, then parks the guest CPU, finalizes the old backend, discards any frame
that backend published, and initializes the new one. The display loop claims
the framebuffer before checking the phase, so it either gets a live surface or
waits for `renderer_switch_complete`; the switch never finalizes a backend under
a surface the display loop is still using.

The guest vblank interval follows the programmed VGA CRTC vertical total:
625-line PAL50 modes run at 50 Hz (20 ms), while NTSC, PAL-60, 480p, 720p and
1080i modes stay at 60 Hz. Fast-forward still divides this interval by the speed
multiplier. The NV2A watchlist fixes in the same area include holding guest
`DMA_GET`/`DMA_PUT` reads while a non-zero `NO_OPERATION` trap interrupt is in
flight, selecting the last referenced vertex as the provoking element for
out-of-order `DRAW_ARRAYS`, clamping general-combiner outputs to `[0,1]` for
vertex/texture destinations (R0/R1 stay signed), and clamp-to-edge sampling of
PVIDEO input edges.

PVIDEO decodes both overlay register sets (the second set is four bytes after
the first for each register) and composites overlay 0 followed by overlay 1;
the color key register is shared, and `NV_PVIDEO_STOP` bit 0 disables both.
`NV_PVIDEO_SIZE_IN` `0xFFFFFFFF` is not an implicit stop: the effective input
size follows the hardware cap derived from `NV_PVIDEO_SIZE_OUT` and
`NV_PVIDEO_DS_DX`/`NV_PVIDEO_DT_DY`. `NV_PMC_ENABLE` is stored and read back,
and clearing its PVIDEO enable bit resets the PVIDEO register file and
invalidates both overlay scanline ranges.

The OpenGL renderer sets a program's texture sampler uniforms on creation and
first bind rather than on every switch, and keeps recently uploaded VSH/PSH uniform values in a bounded
32-slot table keyed by `ShaderBinding` (with the surface shape, binding
dimensions, scale and primitive mode they were uploaded for). Programs compare
against their own last upload instead of a single cache invalidated on every
switch; PSH uniforms are re-evaluated when the bound program changes because
their register dirty flags are shared, while unchanged values are not
re-uploaded and a compare-only pass does not poll `glGetError`. Snapshot load
clears the table, and shader-cache initialization or eviction forgets any slot
that referenced the binding. Release builds drain the OpenGL error queue at
frame boundaries (`pgraph_gl_flip_stall()` after `glFlush()` and renderer
finalization) instead of polling `glGetError()` after each changed uniform
batch; `XEMU_DEBUG_BUILD` keeps the immediate per-batch check.

Programmable vertex shaders implement the hardware exceptional-value rules in
the generated GLSL: flush-to-zero arithmetic, saturating finite overflow,
canonical NaN results, sign-magnitude `SLT`/`SGE`/`MIN`/`MAX`, bounded `ARL`
constant reads, `RCP`/`RCC`/`RSQ` special values, and the 33-entry EXPP/LOGP/LIT
approximation tables. The helper code is emitted conditionally and vectorized
so shaders that do not use the ILU tables stay small.

### Accelerators and non-TCG fallbacks

Every product session runs on TCG. The Windows release core builds only
`CONFIG_TCG`; the Linux and macOS build scripts enable TCG and the launch plan
never passes `-accel` or a machine `accel=` option, and the shipping executable
name (`qemu-system-i386w`/`XGridCore`) does not select the `*kvm` default. QEMU
therefore initializes the TCG accelerator first (and only TCG can initialize on
Windows), setting `tcg_allowed` before machine creation and `nv2a_init`.
There is no shell or configuration-file setting that can change the
accelerator.

The `!tcg_enabled()` branches in the NV2A renderers are developer-only
fallbacks for manually launching the standalone core with an unsupported
non-TCG accelerator. Because TCG's memory access callbacks and dirty tracking
are absent there, OpenGL and Vulkan force the displayed surface upload and
eagerly download dirty surfaces instead of relying on `upload_pending` and
callback-tracked writes. Those refreshes are intentional correctness fallbacks
outside the product path; product TCG sessions keep the dirty-tracked skip
paths.

## Shell cover art

The shell resolves cover art without touching the emulated picture:

| File | Role |
| --- | --- |
| `Services/Covers/CoverMatcher.cs` | Annotation stripping, normalization, Jaro-Winkler scoring, alias and sequel-number rules. |
| `Services/Covers/LocalCoverIndex.cs` | Read-only index of a local cover folder; exact, token, no-space and fuzzy lookups. |
| `Services/Covers/CoverCatalog.cs` | `catalog.json` validation, title/game-id indexes and image URI resolution. |
| `Services/Covers/CoverStore.cs` | Content-addressed image cache and catalog sidecar. |
| `Services/Covers/CoverDownloader.cs` | Conditional catalog GETs, retries and image downloads. |
| `Services/Covers/CoverService.cs` | Local/catalog resolution order, metadata and automatic downloads. |

The matching behavior follows Simple Launcher and 5DO (annotation groups,
token/no-space forms, subtitle aliases, Jaro-Winkler and sequel-number
protection) but is a separate XGrid implementation, not a copy of those
projects. The catalog uses SHA-256-named WebP images and a sidecar ETag, and
every downloaded image is verified before it enters the cache. The default
catalog is `https://assets.purelogiccode.com/xgrid/v1/catalog.json`; it is
configurable and may be a `file://` catalog for offline use.

`scripts/package-covers.ps1` builds the local pack with ffmpeg and
`scripts/publish-covers.ps1` mirrors it to R2 with rclone. See
[Cover catalog packaging](covers.md).

## Host command contract

The command dispatcher is the only host contract. The core is a standalone
process and exports no C entry points; the loopback channel and the optional
HTTP listener decode their own framing and call the same registry. The
validation scripts drive the core through that channel.

The dispatcher (`xgrid-core/command/xgrid-command.h`) validates and runs one
request:

```c
int xgrid_command_registry_dispatch(XGridCommandRegistry *registry,
                                    void *opaque,
                                    const XGridCommand *request,
                                    XGridCommandResult *result);
```

A command carries a protocol version, an id, up to four integer arguments and
an optional text argument. The result carries a dispatcher status, an integer
value and owned data/text. The handler keeps ownership until the transport
calls `xgrid_command_result_release()`; the loopback transport releases it
after writing the line. A command declares CALLER or MAIN; a MAIN command is
scheduled on the core main loop when the caller is another thread. A MAIN
command called after the machine has stopped returns `not running` instead of
queueing work with no loop to run it. The channel covers playback, snapshot,
disc, memory-card, media, statistics, recording, input-recording and
presentation operations. Fullscreen is a command-only operation: it sets an
atomic request that the window loop applies on the window thread, so SDL is
never called off-thread.

The process context (`xgrid-core/context/xgrid-context.h`) owns the command
registry, the event ring, the settings resolver, the display and input sinks,
the active machine, the default host audio backend and the
one-machine-per-process claim. The loopback channel and the HTTP listener
dispatch through the context's registry; event producers and settings use its
ring and resolver. The core operations in `abi/xgrid-core.c` attach their
snapshot, disc, XMU, pause, statistics and audio state to the context as
private state; the context destructor releases it.

`xemu_run()` is a thin adapter over `xgrid-core/lifecycle/`: `parse`,
`configure`, `create`, `run` and `stop`. The runner enforces the order, emits
one `state` event with code 10 when a phase fails, and still calls `stop` so a
partially created machine is released. The host callbacks stay in `ui/xemu.c`
because they own the SDL window and the display loop.

Runtime settings resolve through five layers, highest first:

1. launch arguments (`-xgrid-config key=value`);
2. the command layer (`CONFIG SET` or the `DISPLAY` commands);
3. the environment (`XGRID_PRESENT_FILTER`, `XGRID_FPS_LIMIT`, ...);
4. the TOML feed from `xemu-settings` (filtering, colour, geometry);
5. built-in defaults.

`CONFIG` returns the effective configuration as JSON with the winning source
for every key, and each key emits one `config` event. The resolver lives in
`xgrid-core/settings/xgrid-settings.c`; display code reads it instead of
keeping parallel atomics. The resolver publishes a consistent lock-free
snapshot of all values and sources under a sequence lock, refreshed under the
settings lock only when a control change bumps the settings revision. Steady
state getters and batched presentation reads (colour, geometry, overlay style)
therefore take no settings mutex. The core-drawn overlay style is resolved the same way:
`present.overlay-position`, `-scale`, `-opacity`, `-detail`, `-interval` and
`-margin` are command-layer settings, mirrored by `XGRID_OVERLAY_*` at launch
and the `DISPLAY OVERLAY-*` control lines. They have no TOML key; the shell
writes them into the launch environment.

The event ring is the other half of the contract. Producers call
`xgrid_event_emit()` or `xgrid_event_log()`; `xgrid-core/events/xgrid-events.h`
exposes the sequence, a copy by sequence and an optional in-process callback.

Events are fixed width (`XGridEvent`) and carry a type, level, stable code,
sequence, timestamp, integer value, subsystem and message. The callback runs on
the emitting thread; the ring keeps the last 256 events for polling. Start/stop,
notification/error and one `config` event per effective setting emit today.
The channel exposes the ring as `EVENTS <after-sequence>`, which returns a
base64 JSON array so a host can poll without a second protocol. The shell polls
that command and mirrors events into Serilog and Activity. Warning and error
events also become shell toasts; the event level and code decide both. A crash
event is written beside the dump because the ring dies with the process.

`DIAGNOSTICS` returns one JSON snapshot for host bug reports: core version,
commit and date; OS and CPU; the active renderer and graphics backend/device
strings; the recent structured events; and the newest crash-report path. The
core does not open a network connection or submit reports itself. The shell
adds its .NET environment details and sends the single report through the
existing Serilog bug-report sink.

`code` is a stable wire value; `value` carries the code-specific integer:

| Code | Meaning |
| --- | --- |
| 0 | none |
| 1 | renderer device lost (the core exits for an OpenGL restart) |
| 2 | renderer fallback |
| 3 | firmware missing |
| 4 | disc invalid |
| 5 | snapshot mismatch |
| 6 | control authentication rejected |
| 7 | configuration value invalid |
| 8 | crash report |
| 9 | machine already claimed |
| 10 | lifecycle phase failed |
| 11 | statistics subscription tick |
| 12 | host Esc pressed in the core window |
| 13 | media worker progress (0, 50 or 100) |
| 14 | media worker request timeout |
| 7 | invalid configuration |
| 8 | crash |
| 9 | machine already claimed in this process |
| 10 | lifecycle phase failed |

New codes are appended, never renumbered.

`xgrid_event_log(level, subsystem, format, ...)` is the core's log entry
point. It emits a `log` event with that level and writes the same line to
stderr when no in-process subscriber is registered, so the standalone core
leaves a log file.

The run entry point is `xemu_run(int argc, char **argv)` in `ui/xemu-run.h`.
The standalone binary calls it once; there is no exported start, stop, join or
version surface. The process exit status is the run status, and QEMU's global
state is single-use.

Save states use the `SNAPSHOT` command family. `SNAPSHOT_SAVE`,
`SNAPSHOT_LOAD` and `SNAPSHOT_DELETE` carry the snapshot name in the text
argument, `SNAPSHOT_REFRESH` rescans the list, and `SNAPSHOT_STATUS`,
`SNAPSHOT_ERROR`, `SNAPSHOT_COUNT`, `SNAPSHOT_NAME` and `SNAPSHOT_SIZE` return
the request state, the last error, the count, one name and one VM-state size.
Status values are idle (0), pending (1), completed (2) and failed (3). The
control channel spells them
`SNAPSHOT SAVE|LOAD|DELETE|REFRESH|STATUS|ERROR|COUNT|NAME|SIZE`.

Guest memory uses the `MEMORY` command family: `MEMORY_SIZE`, `MEMORY_READ`,
`MEMORY_WRITE` and `MEMORY_HASH`. The address is a guest physical address
below the reported size. Reads and writes are limited to 1 MiB per request and
reject any range outside RAM, so MMIO and device windows are never reachable.
Requests run on the core's main loop. `MEMORY_HASH` computes a 32-bit FNV-1a
hash; poll it and compare successive values to detect changes. It is a polling
watch, not a CPU watchpoint. Status values are `0` success, `-1` machine not
ready, `-2` bad range, `-3` bad argument, `-4` transaction fault and `-5`
timeout.

`scripts/memory-abi-check.ps1` round-trips a pattern through high RAM over the
control channel, verifies the hash changes, restores the original bytes and
confirms an out-of-range request fails.

Playback uses `PAUSE` (one argument, non-zero pauses), `STEP`, `SPEED_GET` and
`SPEED_SET` (multiplier 1..8). A request is queued and applied as a bottom half
on the core's main loop. A pause stops the machine on the next published frame;
a frame step resumes from that frame boundary and stops the same way after the
next one. When no frame is published (the display sink is off), a short timer
stops the machine instead. The shell keeps the paused state it asked for and
reports it in the status bar, the toolbar and a badge over the picture.

Disc change uses `DISC_LOAD` (path in the text argument), `DISC_EJECT`,
`DISC_STATUS` and `DISC_ERROR`. A disc load opens the medium through the block
layer with the format the file extension names: `.chd` uses `xgridchd`, `.cci`
uses `xgridcci`, `.zar` uses `xgridzar`, and `.iso`/`.xiso` use `xgridiso`; an
extracted game folder or its `default.xbe` uses `xgridfolder` with the
executable as the block provider. The tray is cycled so Xbox software notices
the change; no power cycle is involved.

### Media probe

`MEDIA PROBE <path>` reads a disc, extracted game folder or loose executable
without starting or changing the machine. It opens ISO/XISO as a raw stream so
the parser can report the retail XGD game-partition offset, and maps
CHD/CCI/ZArchive and folder games to the game partition the same way their
block drivers do. It then reads the XDVDFS root table, finds the root
`default.xbe` and parses the certificate. A failed probe still returns one JSON
object and does not raise a warning event:

```json
{"version":1,"ok":true,"format":"iso","streamSize":123456789,
 "partitionOffset":0,"leadingPartition":false,"titleId":1263882244,
 "titleName":"Halo","gameRegion":1,"certificateVersion":1,"discNumber":0,
 "multiDisc":false,"allowedMedia":2,"imageTimestamp":287454020,
 "imageSize":65536}
```

`streamSize` is the probed stream length. `partitionOffset` is the byte offset
of the game partition in that stream; `leadingPartition` is true when a retail
XGD video/update area precedes it. ISO/XISO report the real offset;
CHD/CCI/ZArchive and folder games report 0 because their readers already map
the game partition to LBA 0. A folder game reports `format` `folder`.
`discNumber` and `multiDisc` are the certificate's multi-disc hint. A loose
`.xbe` reports `format` `xbe`, and an unreadable image reports
`{"version":1,"ok":false,"error":"..."}`.

A probe or browse runs on one media worker thread. It opens a private file
handle and never uses the guest's block graph, so a cold 6 GB CHD or ZArchive
does not stall the emulated machine. The control channel spells it
`MEDIA PROBE <base64 path>`. A request emits `MEDIA_PROGRESS` state events with
value 0, 50 and 100; if it does not finish in 30 seconds the command returns a
timeout JSON object and emits `MEDIA_TIMEOUT`. A dropped result never fails the
screenshot path or the machine. The shell uses this probe when a disc is
inserted during a session; the pre-launch library scan still reads locally
until the remaining E3 migration.

A successful result is cached in the per-user cache directory under
`xgrid/media`, keyed by the file size, modification time and a SHA-256 of the
first 64 KiB. A repeated probe returns the stored JSON without reopening the
image; a size, timestamp or header change invalidates the entry. Failed probes
are not cached.

### Media browse

`MEDIA BROWSE <path> [index...]` lists one directory of a disc image or a FATX
memory-unit image. It uses the same direct readers and media worker as a probe
and never changes the inserted disc or the machine. The reader checks for the
FATX superblock first and otherwise searches the XDVDFS game-partition offsets,
so a memory-unit `.bin` and an ISO/XISO/CHD/CCI/ZArchive/folder disc use one
command.

Each optional index selects a directory entry from the previous listing; zero
indices list the volume root. The indices let the shell walk a tree one UI click
at a time without re-encoding paths, and at most four levels fit one request.
The result is one JSON object:

```json
{"version":1,"ok":true,"format":"iso","fileSystem":"xdvdfs",
 "streamSize":123456789,"partitionOffset":0,"leadingPartition":false,
 "count":2,"truncated":false,
 "entries":[{"name":"Media","attributes":16,"size":2048,"start":44,
             "directory":true},
            {"name":"default.xbe","attributes":0,"size":4096,"start":40,
             "directory":false}]}
```

`start` is the first data sector for XDVDFS and the first data cluster for FATX;
a directory's `size` is its table size. At most 4096 entries are returned and
`truncated` reports a longer directory. Invalid indices, a selected file and a
corrupt table still return JSON with `"ok":false` and an `error` string. The
control channel spells it `MEDIA BROWSE <base64 path> [index...]`.

### Machine-less media service

A host that needs media identity before a machine exists can run the same
binary in media-service mode:

```text
XGRID_CONTROL_FILE=<port file> XGRID_CONTROL_TOKEN=<token> XGridCore.exe -media-service
```

The process creates the core context and the loopback control channel,
registers only `MEDIA PROBE` and `MEDIA BROWSE`, and waits until the host
terminates it. It creates no QEMU machine, display, audio backend or window, so
a library scan or a pre-launch identity costs one small process instead of a
boot. A machine command such as `PAUSE` is rejected by the reduced command
table. The shell starts one host lazily for library, pre-launch and
memory-card browsing and falls back to the managed reader when the core lacks
the mode or cannot start; the CLI's `disc title` and `disc browse` start one
for their single operation.

The fallback core (`XGridCore2.exe -media-service`) implements the same
machine-local protocol and machine-less lifecycle with its own dependency-free
media parser (`core/xgrid2/xgrid2_media.c`, `xgrid2_media_path.c`) over
xbased's ISO/XISO, CHD, CCI, folder and FATX readers. It supports ISO/XISO, CHD,
CCI, extracted game folders, loose `.xbe` probes and XDVDFS/FATX browse. For
ZArchive, Core2 compiles the shared `core/xgrid-core/block/xgrid-zar-image.c`,
`xgrid-xdvdfs-image.c`, `xgrid-iso.c` and `xgrid-decode-cache.c` sources into
`xbased_native` against the small QEMU/GLib compatibility headers under
`core/xgrid2/xgrid-core-compat/` (zstd comes from libchdr's fetched decoder);
`core/xbased/native/core/zar_image.c` registers an open descriptor and plugs
into `xdvdfs.c`, so launch, mods, save-state identity and `xgrid2_media_path.c`
all read entry-form and synthesized file-tree archives through the same shared
reader as the primary core. Its manifest advertises `media`. The host unit test
(`XGridCore2HostTests`) covers the parser and command surface, `zartest` (and
xbased's `tests/native/core/zar_test.c` in `host-tests.sh`) covers the ZArchive
reader/wrapper and damage refusal, and
`scripts/media-service-check.ps1 -Core core/dist/xgrid2/XGridCore2.exe` is the
same machine-less service gate used for the primary core.

Core2's `DISPLAY` commands cover the same overlay toggles and style options:
`DISPLAY OVERLAY` (FPS), `DISPLAY DIAGNOSTIC`, `DISPLAY STATS-OVERLAY`,
`DISPLAY INPUT-OVERLAY`, and `DISPLAY OVERLAY-POSITION`/`-SCALE`/`-OPACITY`/
`-DETAIL`/`-INTERVAL`/`-MARGIN`. `core/xgrid2/xgrid2_overlay.c` formats and
rasterises the panel on the CPU, and the host uploads it through xbased's
`hle_ov_tex_*`/`hle_present_set_overlay` API on the window thread. The launch
environment variables `XGRID_FPS_OVERLAY`, `XGRID_DIAGNOSTIC_OVERLAY`,
`XGRID_STATS_OVERLAY`, `XGRID_INPUT_OVERLAY` and `XGRID_OVERLAY_*` seed the
initial state. `XGridCore2HostTests` covers the option ranges, text formatting,
rasterisation, placement and command parsing.

Core2 builds from `core/xgrid2` with `scripts/build-native-xbased.ps1` on
Windows (CLANG64) and `scripts/build-native-xbased.sh` on Linux/macOS; both
fetch the pinned dependency checkout, build `XGridCore2` plus the host tests,
and write the same grouped manifest and preset layout under
`core/dist/xgrid2`.

Core2 boots the Xbox dashboard from its folder-backed HDD with `--dashboard
none` (xbased's `dash` option, empty tray) and follows guest relaunches in the
same process. `core/xgrid2/xgrid2_session.c/.h` chooses the action after a run
ends; a relaunch keeps xbased's launch-page handoff through
`nc_core_end(&g_core, true)`, leaves the cache drives and memory-unit working
folder in place, and sets `nc_core_set_relaunch(true)` before the next boot. A
`HalReturnToFirmware` without a relaunch target is distinguished from shutdown
by xbased patch 0038 (`nc_ex_returned_to_dashboard`) and boots the dashboard
again, attaching any live-inserted disc. `XGridCore2HostTests` covers the CLI
and run-end decision module. After a run after the first starts, the host emits
`TitleChanged` (value = XBE title id) for a game or `DashboardShown` for the
dashboard; the shell follows those events to update its session, play history
and status, reapply the matching title's input profile and live picture/pacing
overrides, and restore the global values on dashboard return without stopping
the core. The live smoke boots a dashboard HDD,
inserts a disc live, captures a screenshot and quits cleanly.

Core2's XGDI input host lives in `core/xgrid2/xgrid2_xgdi.c` and `.h`: it opens
the shell's 272-byte version 5 section (a Windows named mapping or the POSIX
shared-memory file path), validates the header, reads the four pad records with
the odd/even sequence check, records publish-to-poll latency in the rolling
window reported through `STATS` version 11 and `fill_stats()`, writes the speed
multiplier and updates each pad's rumble tail with an odd/even sequence.
`core/xgrid2/xgrid2_mouse.c` implements the core-to-shell mouse record and
capture flag: when the shell sets the capture request, a click in the
`Console2` window takes relative mouse mode and is consumed, relative motion
and the five buttons are written with the primary core's seqlock layout at
offset 240, and Esc, focus loss or clearing the request releases the mouse.
`XGridCore2HostTests` creates real Windows named mappings or POSIX
shared-memory files and covers header validation, pad seqlock reads, startup
skip, mid-write retry, latency updates, speed clamping, rumble writes, mouse
fractional motion accumulation, button mapping and invalid-section handling on
both host families.

Core2's `Console2` window provides the same host hotkeys and window events as
the primary core's game window. F6/F7/F9/P/F10 and Esc emit the coded
`HostShortcut`/`HostEscape` events the shell handles; F8 requests a
core-written screenshot, F11 and Alt+Enter toggle fullscreen, Space cycles
1x/4x/8x fast-forward, and focus/minimize/restore changes emit `HostFocus` and
`HostMinimize` events for auto-pause. The modifier/repeat rules live in the
SDL-free `core/xgrid2/xgrid2_hotkeys.c`; `XGridCore2HostTests` covers every
shortcut, modifier and repeat case, and a window smoke verifies F8/F11/Space and
the event ring against the live `Console2` window.

Core2's controller-kind mapping lives in `core/xgrid2/xgrid2_pad.c`. Standard
gamepads and steering wheels decode the seven XGDI words into `NcPadState`
(analog face and shoulder bytes, trigger scaling, thumb clicks and clamped
sticks). Light-gun ports use the primary core's pointer aim/reload state
machine and report the on-screen bit and aim through the left stick; Steel
Battalion ports decode the packed `SbcPadState` words into `NcSbcState`, apply
pointer aim and buttons unless the pad-aim flag is set, and feed `nc_sbc_set()`.
xbased patch 0007 adds an SBC report hook and `nc_sbc_get()` so SBC guest polls
are recorded and replayed like standard pads. `XGridCore2HostTests` covers the
decode/encode round trip, analogue mapping and pointer/reload rules.

Without an XGDI input section, Core2 runs the standalone fallback in
`core/xgrid2/xgrid2_standalone.c` and the host: xbased's default keyboard layout
drives player 1, SDL gamepads hot-plug into the first free non-Steel-Battalion
ports (up to four), shoulder buttons map to White/Black, triggers to the
analogue triggers, and the guest's rumble strengths drive `SDL_RumbleGamepad`.
Player 1's keyboard and gamepad records merge (buttons OR, each stick keeps the
stronger deflection, triggers the stronger pull); other ports carry their
gamepad only. `XGridCore2HostTests` covers the gamepad word mapping and merge.

Core2's loopback line control transport lives in `core/xgrid2/xgrid2_server.c`
and `.h`, and its optional HTTP transport lives in `core/xgrid2/xgrid2_http.c`
and `.h`, mirroring `core/xgrid-core/control/xgrid-control.c` and
`xgrid-http.c` without GLib so the dependency-free host tests can link them.
Both build and run on Windows, Linux and macOS. When `XGRID_CONTROL_FILE` and
`XGRID_CONTROL_TOKEN` are set, the line listener binds loopback, writes the
port file before returning and accepts one authenticated connection at a time;
the HTTP listener binds beside it, writes `<control-file>.http` and serves one
request per connection with the same token and limits (`GET /health`,
`GET /events?after=N`, `GET /stats`, `GET /config`, `POST /command`).
Requests call the serialized line dispatcher in `core/xgrid2/xgrid_main.c`, so
both transports share media-service gating and command handling. Core2's
binary `STATS` payload is base64-encoded in the envelope's `data` field.
`XGridCore2HostTests` covers the envelope and raw JSON conversions plus live
line and HTTP listeners (all routes, HELLO/token auth, rejection, invalid
requests, body/header limits and restart); `scripts/media-service-check.ps1`
verifies line and HTTP in media-service mode and `scripts/core2-smoke.ps1`
checks the live session endpoints, including `CONFIG GET/SET/RESET` through
`/config` and `/command`. The POSIX build was verified with a Linux
`XGridCore2 -media-service` run over both transports.

Core2 also compiles the shared runtime settings resolver
(`core/xgrid-core/settings/xgrid-settings.c`) into its host through the small
`core/xgrid2/xgrid-core-compat` GLib/QEMU shim (the same shim the shared
ZArchive reader uses); a compatibility bridge emits `XGRID_EVENT_CONFIG`
through Core2's own event ring. Core2 seeds the base configuration layer
(reported with source `toml`, matching the primary core's configuration-file
layer) from its launch flags and defaults, lets environment variables override
that layer, and lets `CONFIG SET` and the `DISPLAY` commands update the command
layer. `CONFIG GET`, `CONFIG SET key=value`, `CONFIG RESET [key]`, and the JSON
`settings`/`strings` arrays with effective values and winning sources therefore
match the primary core. Changes apply live for filter, frame-rate limit, frame
skip, overlays and style, integer scale, overscan, colour, crop, aspect ratio,
fit, anisotropy, FXAA, downsampling, preset/parameters, presentation mode and
HDR output; `present.sink-mode` is fixed at launch. The shell applies live
aspect-ratio and fit changes (including per-title overrides) through `DISPLAY
ASPECT` on both cores (Core2 gates it on `present-aspect-fit`; the primary
core reads the atomically updated config in its presenter, xemu patch 0268).
Live presentation mode changes use `CONFIG SET present.mode` on both cores
(Core2 gates advanced explicit modes on `present-mode-advanced`; the primary
core's Vulkan presenter detects a requested-mode change and rebuilds its
swapchain, xemu patch 0270). The shell passes the primary core's initial
presentation mode through `XGRID_PRESENT_MODE` rather than `-xgrid-config` so
the command layer can override the environment value live.
`XemuCoreHostingTests` and `test-xgrid-settings` pin that launch mapping and
environment/command precedence. Live HDR changes use `CONFIG SET present.hdr*`
on Core2 when `hdr` is listed; the primary core keeps HDR launch-only.
`XGridCore2HostTests` covers the
command parser and the shared resolver compatibility path (JSON, layers,
strings, config events); `scripts/core2-smoke.ps1` exercises `CONFIG` over both
transports.

Core2's control channel implements live `DISC STATUS`, `DISC ERROR`, `DISC LOAD`
and `DISC EJECT`. `core/xgrid2/xgrid2_disc_swap.c/.h` holds the single
outstanding request (status `Idle`/`Pending`/`Completed`/`Failed`, error text,
path up to 2047 bytes, busy `-3` while pending) and rejects an empty/oversized
path with `-2`; the main loop takes it when the core is running, opens the new
image (including an extracted folder's `default.xbe`), regenerates the new
disc's mods manifest, and calls xbased's live swap at the guest CPU's pause
point, serialized against snapshot saves. xbased patch 0037 adds that path:
`nc_pause_run_work` runs a host callback on the guest CPU's pause point with
device threads held; `nc_core_disc_swap` validates the new image before closing
the old disc, drains in-flight disc reads and holds off the reader threads'
folder walks, replaces the disc in place, re-binds open guest disc files by
path or ends them, updates the running XBE entry, `disc_as_own` markers and
mods file overlays, restarts the disc cache, and advances the
`HalReadSMCTrayState` change count so multi-disc titles see the tray cycle.
Guest SMC tray-eject writes (command `0x0c`) report `DiscSwapRequest` value 1.
A failed load leaves the old disc in place, completes `DISC STATUS` as `Failed`
and emits a `DISC_INVALID` error event. The manifest advertises `disc-swap`, so
the shell uses live insertion/ejection and playlist **Next disc** on Core2; a
manifest without the feature keeps the restart fallback.
`XGridCore2HostTests` covers the request slot and parser, `Core2PlaylistShellTests`
covers both the live fake-core swap and the restart fallback, and
`scripts/core2-smoke.ps1` reloads its disc live before the screenshot.

Core2's disc-change probe lives in `core/xgrid2/xgrid2_disc_probe.c` and `.h`:
xbased patch 0035 adds a process-wide host hook for a missing disc file open
and for the two virtual-tray-state read paths, and patch 0037 adds the SMC
tray-eject register write (command `0x0c`), which emits `DiscSwapRequest` value
1 immediately (rate-limited to one per second) like the primary core's ATAPI
eject command and SMC write (xemu patch 0266). The callback runs on the guest
CPU thread; the probe state machine ignores the first 10 seconds after launch,
requires three repeated misses of the same path or five tray-state reads within
an 8-second window, and suppresses repeats for 60 seconds before emitting
`DiscSwapRequest` with value 0. The shell shows one non-modal **Next disc**
toast per playlist disc when the next playlist image exists;
`XGridCore2HostTests` covers the probe state machine and
`Core2PlaylistShellTests` covers the prompt through the fake core event stream.

Core2's memory units live in `core/xgrid2/xgrid2_xmu.c` and implement the
primary core's `XMU STATUS/ERROR/ATTACH/DETACH/ATTACHED/PATH` contract across
the eight player-major expansion slots. An attached card is an 8 MiB FATX image
(2 KiB or 16 KiB clusters): Core2 validates the superblock and tree, extracts
its files into `<data>/xemu/mu/slotN` (using xbased's host-name escaping), seeds
`slotN.raw` with the volume metadata, and writes the folder back into the FATX
image through a temporary file and replace when ejected or when the core stops
cleanly (`xgrid2_xmu_sync_all` on state restarts and final shutdown). Launch
cards arrive as repeatable `--mu PLAYER:SLOT:PATH` options (parsed by
`xgrid2_cli.c`, validated in `XGridCore2HostTests`); runtime requests are
serialized on a worker thread. xbased patch 0025 adds eight memory-unit
partitions (`PART_MU`..`PART_MU+7`) with configured folders and per-slot raw
heads to `native/kernel/io.c`, `nc_io_mu_attach`/`nc_io_mu_detach`, image-backed
`nc_xmu_new()`/`nc_xmu_put()`, and runtime controller-hub plug/eject through
`nc_dev_ohci_set_mu()` and `nc_usb_hub_set()`. The legacy `mu=1` folder unit
still works. The manifest advertises `memory-units`; `BuildCore2Arguments`
emits `--mu` only when the manifest lists it, and `XemuLaunchSettings.Validate`
checks card paths and duplicates for supported Core2 builds. The shell's
`Memory cards` page stays gated by `SupportsMemoryUnits` for older manifests;
edits remain blocked while a card is attached. `XGridCore2HostTests` covers
FATX validation, extraction/writeback round trips (both cluster sizes), slot
conflicts, async requests and errors; xbased's `io_test` covers per-slot
`\Device\MU_n` folders and the legacy single-unit fallback; a live smoke covers
launch attach, runtime detach/reattach and clean shutdown. `SupportsMemoryUnits`
still resolves the selected or running core for the shell.

The optional CPU clock cap caps guest instruction issue at the stock 733 MHz
or 1.4 GHz modded Xbox clock using the same 1.45-cycles-per-instruction timing
model in both cores. On the primary core, patch `0259` gives TCG blocks an
`icount_decr` instruction budget and refills it from the wall-clock deadline in
`cpu_exec_loop`; on Core2, xbased patch `0026` adds
`native/cpu/cpu_pace.c/.h` and makes the x86-64 JIT subtract each block's
instruction count from a frame budget, branching to a save-wait-restore stub
when spent. Guest timers, TSC and the reported CPU frequency are unchanged;
with the cap off neither path adds per-block work. `config_spec.yml` adds
`[perf] cpu_clock = 'off'|'stock'|'boost'`, Core2 takes `--cpu-clock`, and the
shell gates Core2 on the manifest's `cpu-clock` feature. `test-xgrid-cpu-pace`
and `XGridCore2HostTests` pin the schedule and lag behavior; Settings,
per-title tuning and launch-plan tests pin the shell gating.

Disc read-ahead maps the shell's **Disc read-ahead** level (0-4, default 2) to
both cores. The primary core's decoded-block cache keeps its CHD/CCI/ZArchive
prefetch through `XGRID_MEDIA_READAHEAD`; Core2 takes `--media-readahead 0..4`
and xbased patch `0027` adds `nc_disc_cache_set_readahead()` to
`native/core/disc_cache.c`: 0 disables the background read-ahead worker, and
levels 1-4 set the read-ahead window to 8, 16, 24 or 32 MiB (default 2 keeps
the previous 16 MiB cap; still bounded to a quarter of the cache budget). The
manifest advertises `media-readahead`, Settings shows the slider for Core2 when
listed, and the launch plan forces the default 2 for a manifest without it.
xbased's `disc_cache_test` pins the levels, clamping and the no-read-ahead path;
Core2's ZArchive reader also uses the shared decoded-block cache and reads
`XGRID_MEDIA_READAHEAD`. `XGridCore2HostTests`, launch-plan and shell tests pin
CLI parsing and gating.

Save-state payloads on both cores use the shared versioned container in
`xgrid-core/snapshot/xgrid-snapshot-format.c/.h`: a 64-byte header (`XGSNAP01`,
version 1, zlib flag, original/stored sizes, SHA-256 of the uncompressed
payload) followed by a zlib stream. The primary core wraps its QEMU VM-state
stream for qcow2 snapshots through `xemu_snapshots_vmstate_output/input`
(`xgrid-core/snapshot/xgrid-snapshot-channel.c` writes compressed chunks and
rewrites the header on close; `ui/xemu-snapshots.c` decodes and integrity-checks
the state into memory before `qemu_loadvm_state`); old raw snapshots fall back
to a direct block channel. The qcow2 snapshot record stores the compressed byte
count (`xemu_snapshots_vmstate_close` queries the channel after close), and
snapshot listing reopens the backing qcow2 file (not the `xgridhddmods` filter)
and decodes only the metadata prefix instead of inflating the whole state.
Core2's `native/state/state.c` encodes the head and section bodies
into the same container before its atomic write, and `map_file` verifies and
decodes containers before parsing while legacy raw `.hxs` files still map
directly. Corrupt states fail with the shared format's detail (for example
"the state is damaged: integrity check failed (SHA-256 mismatch)") and are not
restored. `test-xgrid-snapshot` covers SHA-256 vectors, round trips, compression
and damage rejection; xbased's `cache_test` covers the Core2 file round trip,
legacy raw readability and corruption. Costs are linear in the state size; zlib
level 3 keeps save latency within the existing pending-state window.

Xbox console trainer files (`.etm` and `.xbtf`) are handled separately from
`mods/`. The shell scans `<data>/trainers/<TITLEID>/`, saves option states in
`selected.json`, and arms at most eight files with at least one enabled option.
`XemuLaunchPlan` puts those selections in `XemuLaunchSettings.TrainerSelections`;
for the primary core `WriteConfiguration` writes `xgrid-trainers.txt` and
`XGRID_TRAINERS_FILE` points the disc overlay at it. The new
`core/xgrid-core/trainers/xgrid-trainers.c/.h` parses the header, unscrambles
`.xbtf` files, applies option states, copies the `.xbtf` helper routines from
`xgrid-trainer-helpers.h`, and injects each title-matching trainer into a new
preloaded section of the in-memory `default.xbe` overlay with a chained start
stub before the original entry point. Core2 passes armed trainers as
`xcheat=<path>|<states>` core options to xbased's native loader and advertises
`trainers` in its manifest (a manifest without it launches without trainer
options). `test-xgrid-trainers` covers ETM/XBTF parsing, option application,
helper-table patching and section/entry injection; xbased's `xcheattest`
covers the Core2 loader's parsing and unscrambling; `XGridCore2HostTests`
covers the CLI option pass-through; shell tests cover discovery, persistence,
launch-plan gating and workbench toggles. Live headless smoke runs on both
cores log the applied trainer and render frames normally.

Texture packs use the shared `core/xgrid-core/textures/xgrid-texture-packs.c/.h`
module on both cores. It decodes eligible Xbox color texture formats to
canonical RGBA8, hashes level 0 with FNV-1a 64 (`XGTEX1`, size, pixels), loads
PNG via the vendored stb_image and DDS (32-bit masks or DXT1/3/5), generates a
box-filtered mip chain, and lazily caches replacements from the enabled pack
folders (`XGRID_TEXTURE_PACKS_FILE`); `XGRID_TEXTURE_DUMP_DIR` writes canonical
`<hash>.png` dumps once per session. The shell writes `xgrid-texture-packs.txt`
in the launch working directory and gates packs with the `texture-packs`
manifest feature on Core2. The primary hook lives in
`hw/xbox/nv2a/pgraph/texture-packs.c` and `pgraph/gl/texture.c` /
`pgraph/vk/texture.c` (+ `vk/renderer.h`, `vk/shaders.c`): it overrides texture
bindings with an RGBA8 image, replacement dimensions and mip chain, includes the
pack hash in the Vulkan texture key, and resets the shader/view component
swizzle for overridden stages. Core2 uses the same module from
`hw/xbox/hle/pb/pbres.c` (xbased patch 0031), replacing the front-end arena
texture with an `A8B8G8R8` replacement and mip chain. `test-xgrid-texture-packs`
covers format decode, hashing, PNG/DDS loading, mip generation, pack priority,
lazy warnings and dumping; xbased's `texpacktest`, `TexturePackTests`,
`TexturePackShellTests`, `XemuCoreHostingTests` and launch-plan tests cover the
Core2 build path, shell catalog/gating, environment mapping and the
Game-information toggles. Live headless runs on Dead or Alive 3 (Taikenban)
dumped canonical PNGs and loaded a replacement on primary OpenGL, primary
Vulkan and Core2 while rendering frames normally.

Core2's launch plan sanitizes primary-only saved settings for a secondary-core
launch while leaving the saved configuration intact for the primary core:
memory cards are dropped when the manifest lacks `memory-units`, a Communicator
outside Player 1 Slot A is dropped, HDR (unless the manifest lists `hdr`) and
the gdbstub are disabled, the CPU clock cap is forced off when the manifest
lacks `cpu-clock`, disc read-ahead is forced to its default 2 when the manifest
lacks `media-readahead`, 256 MB RAM is clamped to 128 MB, unsupported audio
backends become Auto, and manifest-gated options (`hdr`, `memory-units`,
`cpu-clock`, `media-readahead`, `audio-wav`, `audio-voice-workers`,
`vulkan-device`, `controller-kinds`) are omitted when the selected manifest
does not advertise them. The Settings draft
filters the
Communicator slots to Detached and Player 1 Slot A and disables the hidden
gdbstub switches; direct `XemuLaunchSettings.Validate()` still rejects invalid
combinations.

For the Communicator, `BuildCore2Arguments` emits `voice=1` plus
`voicemic=0|1`, `voicemicgain=G`, `voiceear=0|1` and `voiceeargain=G` when
player 1 slot A is selected. xbased patch 0008 reads those options when the
communicator opens its streams, skipping disabled devices and applying gain with
clamping to the 16-bit mono samples.

Core2's WAV audio capture maps the shell's **WAV capture** backend through
`--audio-wav PATH` (patch 0015). `core/xbased/native/dev/apu/out.c` opens a
48 kHz 16-bit PCM WAV at the APU start, appends drained blocks during the run
(including padded silence), keeps the six-channel mix intact for 5.1 captures
using a WAVE_FORMAT_EXTENSIBLE header, and finalizes the RIFF/data sizes at
exit. Core2 selects SDL's dummy driver for capture-only launches when no driver
is set, and the manifest advertises `audio-wav`; the shell offers **WAV
capture** for Core2 and `BuildCore2Arguments` emits `--audio-wav
<working>/audio.wav`. `XGridCore2HostTests` covers the CLI option and a live
smoke checks stereo and 5.1 WAV output. `--voice-workers N` passes xbased's
`workers=N` option (patch 0016 adds the option and `nc_apu_set_workers()`; the
existing `NC_APU_WORKERS` environment is compiled out in release builds), and
the manifest advertises `audio-voice-workers` so the shell's **Voice workers**
setting maps 0-16 workers to the APU's voice-processor worker count.
`--audio-device NAME` passes xbased's `audio-device=` option (patch 0017):
`out.c` resolves the name case-insensitively against SDL's playback devices,
falls back to the system default when absent or unopened, and uses the selected
device's format for 5.1 channel fitting. The manifest advertises `audio-device`;
Settings shows the free-form device field for Core2's Auto/SDL backends, and
the launch plan clears a device that the manifest does not advertise or that
does not apply to Null/WAV capture.

Core2 rebuilds its running SDL output stream for a device change through
`AUDIO DEVICE` and `AUDIO REOPEN` (xbased patch 0039). `core/xgrid2/xgrid2_audio.c/.h`
owns the validated SDL device name: `AUDIO DEVICE NAME` stores it and updates
xbased's `audio-device=` selection for later opens, while `AUDIO DEVICE` with
no name clears the selection back to the system default (the shell sends it
when **Output device** is cleared so the running stream can return to the
default live). `AUDIO REOPEN` calls `nc_audio_reopen()`, which opens a new
stream paused on the selected device (or the default) before destroying the
old one and preserves the stream shape,
gain, speed ratio and pause state. A failed open keeps the existing stream.
A live run that had no stream and was draining silently switches to a stream
when reopen succeeds, joining its drain thread first (xbased patch 0040); the
open, stop and reopen paths share the output lock so a device event cannot race
a run transition. `AUDIO VOLUME 0..1` applies output gain to the running stream
through xbased's `nc_audio_set_volume()` (preserving the value across reopens
and relaunches), updates the stored launch value, and the manifest advertises
`audio-volume`; the shell applies **Volume limit** changes live when listed.
On the primary core, `AUDIO VOLUME 0..1` updates the atomic
`g_config.audio.volume_limit` read by the APU monitor (xemu patch 0267), so
both cores apply the setting live; the shell requests it for either core when
`audio-volume` is available. SDL audio device add/remove events also reopen the
selected device while a core run is live; a backend change still applies on the
next launch. The
manifest advertises `audio-reopen`, the shell switches **Output device** live
when a Core2 manifest lists both `audio-device` and `audio-reopen`, and
`XGridCore2HostTests` covers device validation, state changes, volume and
reopen callbacks.

Core2's video recording lives in `core/xgrid2/xgrid2_record.c` and implements
the primary core's `RECORD START/STOP/STATUS/ERROR/EXTENSION/ENCODER` contract
as MJPEG AVI 1.0 with 48 kHz stereo PCM audio. The host requests game-only
JPEG frames through xbased's quality-parameterized shot path (patch 0018),
serializes them against screenshots and frame hashes, and starts and stops the
APU's raw PCM spool (patch 0019) with the first captured frame. On stop/failure
it resamples the captured PCM to the video duration, writes the `auds` stream
and `idx1` index, and finalizes the 32-bit AVI sizes. The manifest advertises
`recording`; the shell enables Record/F9 and shows its Core2 MJPEG encoder
option. `XGridCore2HostTests` covers command parsing, rate/quality validation,
frame capture, AVI structure, audio muxing and capture-failure handling, and a
live smoke validates the AVI with `ffprobe`.

The preferred Vulkan GPU maps to Core2's `--vulkan-device NAME` launch option.
The host sets `XBASED_GPU` before `nc_hle_gpu_init()` so device enumeration uses
it from the start. xbased patch 0009 makes `hle_vk_init()` keep the decimal
`XBASED_GPU` index form and also match an exact physical-device name, falling
back to the normal discrete/integrated order and logging it when the requested
device is absent. The manifest advertises `vulkan-device`.

Core2 maps the shell's console profile with `BuildCore2Arguments`: `region`,
`videostd`, `videoaspect`, `p480`/`p720`/`i1080`, `pal60`, `consoleaudio`,
`ac3`, `dts` and `dvdregion` follow the disc and resolved profile values.
`EepromRegionChoice` and `EepromVideoStandardChoice` preserve the raw `auto`
setting so xbased can keep its multi-region language behavior. xbased patch
0010 adds `native/core/console_profile.c/.h`, parsed by `options.c`: masked
video/audio flags only replace the requested bits, auto options preserve the
stored EEPROM values, explicit region/video-standard/DVD values override the
run view, and a new EEPROM is seeded with the explicit profile. Legacy `audio=`
and `video=` options keep their whole-field behavior for existing callers.
`XGridCore2HostTests` covers option parsing, flag masking, DVD/audio resolution
and invalid values, and the manifest advertises `console-profile`.

Core2 maps every shell built-in presentation filter id (`XGRID_FILTER_*`) to
xbased's presenter in `core/xgrid2/xgrid2_filter.c`: nearest, bilinear, FSR
1.0, soft scanlines, CRT, CRT curved and slot/shadow masks, sharp bilinear,
bicubic, Lanczos, Scale2x and CAS. Out-of-range ids return `ERR -2`. xbased
patch 0011 adds `hle_present_set_crt_mask()` and reads the mask kind from the
CRT push constant's `pc.extra.x`: aperture-grille stripes for CRT and CRT
curved, staggered slots for CRT slot and diagonal shadow-mask dots for CRT
shadow. Core2 applies xbased's scanline, mask, curvature and corner strengths
per profile (`hle_present_set_crt_look`) and routes runtime `PRESENT_FILTER`
changes through the same mapping, so CRT and CRT curved differ in
curvature/vignette and the slot and shadow filters have distinct masks.
xbased patch 0014 adds the sharp-bilinear, bicubic, Lanczos-2, Scale2x and CAS
final-blit shaders and pipelines to the presenter, matching the primary core's
filter formulas; `XGridCore2HostTests` covers the mapping table and rejects
out-of-range ids, and a live smoke exercises every filter.

Core2 maps HDR output to `--hdr-mode off|hdr10|scrg`, `--paper-white N`,
`--peak-white N` and `--tone-map clip|soft`. `core/xgrid2/xgrid2_cli.c` parses
the options and `core/xgrid2/xgrid_main.c` calls xbased's
`hle_present_set_hdr()` before the presenter starts. Patch 0024 adds the
presenter side: `VK_EXT_swapchain_colorspace` is enabled when available, the
Windows advanced-colour state of the game window's monitor is checked, and the
swapchain chooses scRGB (`R16G16B16A16_SFLOAT`) or HDR10 (`A2B10G10R10`/
`A2R10G10B10`) with scRGB -> HDR10 -> SDR fallback. While HDR is active the
existing window passes, presets, OSD and core overlays draw into an SDR RGBA8
image and a final presenter shader encodes it to BT.2020 PQ or linear
sRGB/80-nit scRGB with paper-white mapping and clip or soft-knee tone mapping.
Screenshots, recording, frame hashes and headless captures copy the SDR image
unchanged. `STATS` reports the active `hdr_mode`; the manifest advertises `hdr`;
the launch plan keeps HDR and emits the flags only when the manifest lists the
feature. `XGridCore2HostTests`, launch-plan and shell tests cover parsing,
gating and argument mapping; `scripts/core2-hdr-check.ps1 -AllowSdrFallback`
verifies the fallback and byte-identical SDR captures on the non-HDR test
display, while active-display HDR validation remains pending on an HDR-enabled
display.

Core2 maps the shell's VSync toggle and its Auto/VSync presentation mode to
`--vsync 0|1`, calling xbased's `hle_present_set_vsync()` before the presenter
starts: Auto follows the VSync toggle and an explicit `vsync` mode forces FIFO
even when the toggle is off. `--present-mode auto|vsync|mailbox|immediate|vrr`
calls `hle_present_set_present_mode()` (patch 0022), selecting the requested
Vulkan present mode with mailbox -> immediate -> FIFO and immediate/VRR ->
mailbox -> FIFO fallbacks (beam subframes still force FIFO); `STATS` reports the
active mode from `hle_present_get_present_mode()`. The manifest advertises
`present-mode-advanced`, Settings offers the full mode list for Core2 when
listed, and `XGridCore2HostTests`, launch-plan and shell tests pin the parsing
and mapping. The launch plan forces Auto for a Core2 manifest without the
feature and `--present-mode` is omitted for Auto, so older Core2 builds do not
receive an option they do not know.

Core2 maps **Exclusive fullscreen** through `--fullscreen-exclusive`
(`Xgrid2CliOptions.fullscreen_exclusive`, manifest feature
`exclusive-fullscreen`). When the `Console2` window enters fullscreen at
startup, on F11/Alt+Enter or through `WINDOW FULLSCREEN`, `apply_fullscreen()`
publishes a log line and selects the current display's largest mode through
`SDL_SetWindowFullscreenMode()` before `SDL_SetWindowFullscreen()`, falling
back to borderless desktop fullscreen if the mode or switch fails. The display
refresh readout uses `SDL_GetWindowFullscreenMode()` while fullscreen so frame
pacing follows the switched mode. `WINDOW EXCLUSIVE 0|1` updates that
preference live for the next fullscreen entry through an atomic read by the
main loop; the manifest advertises `exclusive-fullscreen-live`, and the shell
applies settings and per-title changes live when listed. The primary core also
implements `WINDOW EXCLUSIVE` by atomically updating
`g_config.display.window.fullscreen_exclusive`, read atomically in
`set_full_screen()` (xemu patch 0269). `XGridCore2HostTests`
covers the CLI flag and parser, the launch plan clears the option when a Core2
manifest omits the feature, and Settings/per-title tuning keep the control only
when the manifest lists it; a live smoke verifies startup and runtime fullscreen
toggling and preference updates.

Core2 maps the shell's aspect ratio and fit mode to
`--aspect auto|native|4:3|16:9` and `--fit scale|center|stretch`. `native` uses
the frame's own pixel ratio rather than the TV shape; `center` keeps the picture at
one frame line per window pixel instead of scaling to the window, and `stretch`
fills the window as before. xbased patch 0012 adds the centered fit to
`HleFitIn`/`hle_fit` with crop, overscan, window clipping and integer-scale
precedence; `test_fit` covers those cases, and `XGridCore2HostTests` plus the
shell launch-argument tests cover the CLI and argument mapping. Live changes
use `DISPLAY ASPECT <auto|native|4x3|16x9> <scale|center|stretch>`, applied on
the main loop with the other display pending settings; the manifest advertises
`present-aspect-fit`, and the shell applies aspect/fit changes and per-title
overrides live when listed.

Core2 schedules librashader subframes for the CRT beam simulator preset.
`core/xgrid2/xgrid2_preset.c` recognizes the beam preset file name and counts
the vblank's 2-8 display refreshes per console frame; while active, Core2 sets
xbased's subframe count and lock maximum, paces presentation at the display
refresh instead of a lower frame-rate limit, and drops to single-subframe
during fast-forward or on a display that does not fit (with a warning
event/log). Runtime `PRESENT PRESET` changes are resolved on the control
thread and applied on the main loop, and preset build failures emit an error
event. `XGridCore2HostTests` covers the beam path match and subframe count.

Core2 also maps the shell's four bundled signal preset names
(`signal/ntsc-composite.slangp`, `signal/ntsc-svideo.slangp`,
`signal/ntsc-rf.slangp` and `signal/pal-composite.slangp`) to xbased's shipped
NTSC/PAL decoupled-guest presets and routes them to xbased's signal slot;
CRT and beam presets continue to load in the tube slot.
`XGridCore2HostTests` covers every alias.

Core2 loads the optional librashader runtime from `XGRID_LIBRASHADER` through
xbased patch 0020: the override must name an existing regular file (UTF-8 to
UTF-16 path conversion and `GetFileAttributesW` on Windows, `g_file_test` on
POSIX), otherwise it falls through to the program folder and platform search.
The manifest advertises `shader-runtime`; Settings keeps **Shader runtime**
available for Core2, and the launch plan clears the path when a secondary
manifest omits the feature. Shell and launch-plan tests cover the gating and
environment mapping.

Core2 maps the shell's final-blit colour adjustments onto xbased's display
calibration (patch 0013): brightness, contrast and saturation in -100..100 and
gamma in 50..300 use the primary core's formulas (`level^(100/gamma)`,
`1 + contrast/100` around middle grey, additive `brightness/100` and
saturation `1 + sat/100`) through the calibration curve and saturation
uniform. Both `--color` launch flags and live `DISPLAY COLOR` commands pass the
shell values directly; xbased's calibration tests cover the curves and limits.

Core2 maps the shell's LAN network profile to xbased's UDP LAN backend
(`net=lan`), advertised by its manifest as `network-lan-udp`. Settings offers
**LAN (UDP broadcast)** for Core2 without the primary pcap adapter field, and a
saved pcap adapter name is dropped for Core2 launches. For the Default and
Insignia network profiles, `BuildCore2Arguments` emits one
`hostfwd=HOST:GUEST:PROTO` core option per NAT port-forward rule (up to 32);
xbased patch 0021 parses them into `NcNetConfig` and calls
`slirp_add_hostfwd()` for each rule at NAT startup, logging bind failures. The
manifest advertises `network-port-forward`, Settings shows the NAT port-forward
card when the feature is listed, and the launch plan clears rules for a
manifest without it. System Link rooms map to xbased patch 0023's `net=udp`
backend: `BuildCore2Arguments` emits `net=udp`,
`udpbind=127.0.0.1:<NetplayBindPort>` and
`udpremote=127.0.0.1:<NetplayBridgePort>`; the backend exchanges raw Ethernet
datagrams with the shell's loopback bridge and drops datagrams from other
sources or with invalid lengths. The manifest advertises
`network-system-link`, the shell gates the tunnel by the resolved title core's
manifest before opening Network Play and skips the primary BIOS requirement for
Core2, and launch validation checks the feature. `XGridCore2HostTests`, the
launch-plan and shell tests, the xbased `udptest` and a live smoke cover the
mapping.

Core2's data folder layout lives in `core/xgrid2/xgrid2_layout.c`. Before the
core starts, `xgrid2_layout_prepare()` resolves and creates the data folder,
`hdd/Partition0..2`, `hle/`, `mu/` (memory-unit working folders),
`savestates/`, `shaders/` and the `screenshots/` folder (with
`--screenshot-dir` and `--state-dir` overriding their defaults). `XGridCore2HostTests` checks the created tree, custom folders
and failure when a path is blocked by a regular file. The shell's
`ShaderCacheMaintenance` includes xbased's `hle/hle_spirv`,
`hle/hle_spirv-vk11`, `hle/hle_pipeline_cache`, `hle/hle_pipelines` and legacy
`hle/hle_pipeline_cache.bin` files in its stats, 2 GiB trim, clear and per-title
cache panels without touching other `hle/` scratch files; the `Cache shaders to
disk` setting maps to xbased's `prebuild=` option.

Core2's host command line is parsed by `core/xgrid2/xgrid2_cli.c` without SDL
or xbased dependencies: its own window/presentation options, `--mu
PLAYER:SLOT:PATH` memory-unit cards, help and media service flags, the
positional disc, and the following xbased core options are collected in a plain
structure for `main`. `XGridCore2HostTests` covers the default launch, every
option, `--mu` parsing, `--` handling, help, media service and rejected command
lines.

Presentation uses the `DISPLAY` commands: `PRESENT_FILTER`, `PRESENT_FPS_LIMIT`,
`PRESENT_FPS_OVERLAY`, `PRESENT_DIAGNOSTIC_OVERLAY`, `PRESENT_FRAME_SKIP`,
`PRESENT_COLOR` and `PRESENT_GEOMETRY`. Host audio uses `AUDIO`: no argument
returns the active backend name, `AUDIO BACKEND <name>` and
`AUDIO DEVICE <name>` record a choice for the next launch, and `AUDIO REOPEN`
re-resolves the running WASAPI endpoint. `PRESENT_FPS_LIMIT` accepts `-1` for
Auto (follow the active display refresh and re-resolve on display or fullscreen
changes; unknown refresh falls back to 60 fps), `0` for the historical
unlimited pace, or a `1..1000` frames-per-second cap. Frame skipping
drops missed presentation deadlines instead of presenting a catch-up burst and
only applies with an effective limit. The core draws the frame-rate and diagnostics
overlays itself when the shell selects them; they are presentation features and
never reach the recorded or captured picture. The shell reads the guest flip
rate, the presentation-loop rate, frame times, draw calls, VRAM, the renderer,
the configured and resolved frame-rate limits, cache counters and the audio
pipeline counters from the `STATS` command and shows them in its own Activity
page.
Colour values are percentages: brightness/contrast/saturation in -100..100 and
gamma in 50..300. Geometry selects whole-multiple scaling and an overscan crop
of 0..20% per edge. All of these live in the core's final blit; the guest clock
and the emulated picture are unchanged.

A headless benchmark sets `present.sink-mode=1` (the launch argument
`-xgrid-config present.sink-mode=1`). The display sink then publishes only the
32-byte header and frame counter, so the core skips the GPU readback, the
RGBA-to-BGRA conversion and the shared-memory pixel copy. The full-pixel sink
remains the default for tests and tools that actually read a frame. It reuses
one grow-only CPU readback buffer per process on both renderers; the Vulkan
readback copies mapped rows straight into destination order, and the
RGBA-to-BGRA, BGRA/RGBA-to-RGBA and RGB565 row conversions use SSE2 fast paths
with scalar tails. The counters-only sink keeps its header-only path untouched.
Core2's headless sink is `core/xgrid2/xgrid2_display.c`: when
`XGRID_DISPLAY_SHM` is set it creates the same 32-byte `XGDS` header (magic,
width, height, stride and frame counter) in a Windows named mapping or POSIX
shared-memory object, keeps the `Console2` window hidden, and publishes each
new `hle_disp_stats().presented` frame from the main loop. It is counters-only:
headless screenshots and recordings use Core2's own capture path.
`XGridCore2HostTests` verifies the shared header, and a shell headless smoke
runs Core2 through `XGrid.exe --headless`. `XGrid.Cli test` derives the launch
flavor from the core manifest, so `--core core/xgrid2/XGridCore2.exe
--renderer VULKAN` uses the Core2 argument path for scripted render batches.

On the Vulkan path, a display sync aborts mailbox publication when no 3D
surface rendered or while an asynchronous VGA upload owns the shared display
image, and the presenter drops its cached display image view before the core
destroys that image. Screenshots and recording use a three-slot host-visible
readback ring with one fence per slot, preferring coherent host-cached memory
so CPU conversion reads stay cached; on the GL path they reuse one capture
framebuffer with a two-buffer synchronous PBO ring and a three-slot
asynchronous recording ring. Neither path allocates a target per capture.
Recording takes a persistent slot lease instead of a synchronous copy: the
render thread submits the GPU copy and returns, while the encode worker waits
for the slot, receives the top-down RGB pixels and returns the slot to the ring.

`SCREENSHOT` queues a capture on the core's render loop. The core writes the
PNG into `general.screenshot_dir`; the shell never receives the pixels.

Crash reports are written by the core itself, because only the crashing process
can describe its own exit. The standalone core reads `XGRID_CRASH_DIR` (falling
back to `dumps` in its working directory); there is no C setter. Windows writes
a minidump through `MiniDumpWriteDump` and a `.txt` summary; Linux and macOS
write a backtrace summary and re-raise the signal so the OS core-dump policy
still applies. The shell only names the folder and logs the newest file. Setting
`XGRID_CRASH_TEST=1` faults before the machine starts, which is what
`scripts/crash-report-check.ps1` uses.

A POSIX summary can be symbolized on the host without touching the crashing
process:

```powershell
python scripts/symbolize-crash.py dumps/xgrid-crash-*.txt
python scripts/symbolize-crash.py --core core/dist/XGridCore --tool llvm-symbolizer report.txt
```

It extracts the module-relative `+0x...` offsets from the `XGridCore` frames,
resolves them with `addr2line -f -C` and prints the annotated backtrace. The
handler itself never spawns a symbolizer, so it stays async-signal-safe.

A live core can be attached without killing it:

```bash
bash scripts/attach-core.sh                 # newest XGridCore process
bash scripts/attach-core.sh --pid 1234
bash scripts/attach-core.sh --tool lldb --full
```

It prints every thread backtrace and detaches. Linux `ptrace_scope` must allow
the attach; Windows uses the minidump path instead.

`STATS` returns the running machine's counters without touching the picture or
the renderer. `STATS_SUBSCRIBE` selects the tick interval in milliseconds;
`xgrid_internal_stats_tick()` is the core-side display hook that emits the tick.
The shell monitor keeps only the newest `StatsTick` in each 250 ms poll batch
and the UI keeps at most one queued statistics poll, so the session sends one
`STATS` request per monitor batch. Activity statistics and host-load text are
formatted only while the Activity page is visible; opening the page refreshes
them immediately, and diagnostics export formats the stored snapshot on demand.
Stats ticks are flow control and are not written to the rolling log.

The original 56-byte snapshot carries guest flips, flip rate, last frame time,
draw calls, VRAM size, the running XBE title ID and the audio mode, buffer
size, frequency, queued frames and underrun count. Mode 4 is Core2's SDL output
ring (xbased patch 0036 adds `nc_audio_get_stats()`); the primary core keeps
WASAPI modes 1-3. The extended snapshot keeps
those fields and adds p50/p95/p99/max guest frame times, a p99-derived 1% low,
present-late count and worst lateness, the last capture path's total, readback
and encode time, the last GL shader/program and Vulkan shader/pipeline compile
times, shader and pipeline cache hits, misses and evictions, the recording queue
depth and dropped frames, the negotiated audio engine/callback period, the
monitor refresh rate, the resolved Vulkan presentation mode after fallback and
the active HDR mode, the configured frame-rate limit (`-1` Auto, `0` unlimited,
`1..1000`) and its resolved effective limit, texture uploads,
surface downloads/uploads, surface-to-texture fallbacks, shader generations,
pipeline binds and inline draws, plus the presented-frame count and rolling
presented-frame interval p50/p95/p99/max/mean from the core overlay cadence
window, plus the shell-to-controller input delivery latency window (sample
count and p50/p95/p99/max/last, recorded when a changed XGDI pad sequence is
polled). Layout version 11 is 264 bytes; 64-bit cache, compile and underrun
counts saturate at the 32-bit wire maximum. The caller
passes its buffer size; the core writes the filled size and layout version. The
endpoint is written to the core log. The Activity page and the headless reports
read the same snapshot. Compiles over 16 ms also emit a core warning.

Recording uses the core-owned picture. After presentation, when
`xgrid_record_wants_frame()` is due, the render loop asks the frame sink for an
asynchronous capture lease (`xgrid_frame_sink_capture`) and passes it to
`xgrid_record_add_capture()`. If the sink cannot start a capture, the loop calls
`xgrid_record_skip_frame()` to advance the sample schedule instead of forcing
duplicate presentations. No CPU buffer is allocated per frame and no GPU fence
is waited on the render thread. Vulkan submits the display-image copy into
a host-visible ring slot with a fence and hands the slot to the queue; a
present-done semaphore keeps the display image alive until the copy completes.
GL renders the capture target and reads it into a fenced PBO slot; a poll on
the render thread maps finished slots into persistent CPU slots without
blocking. The single encode worker calls the lease's `acquire()`
to get top-down RGB8 pixels, encodes the frame, and calls `release()` to return
the slot to the ring, so x264/JPEG work, the fence wait and disk writes never
block presentation. The shell never receives a pixel. A build with x264
selects an encoder once per recording: `auto`/`hardware` probes NVENC, AMF,
oneVPL/QSV and VideoToolbox (loading vendor entry points from the host at run
time) before falling back to x264; explicit preferences try their backend and
then x264, and `av1` prefers hardware AV1 before x264 H.264. The worker converts
the frame to NV12/I420, encodes H.264 or AV1 and appends samples to an MP4
(`avc1`/`avcC` or `av01`/`av1C`); a build without x264 encodes JPEG with
stb_image_write and appends it to an MJPEG AVI. Hardware backends supply
extradata lazily after the first encoded frame when required. Stop flushes and
drains the queue before finalizing; a full queue drops the newest frame and
increments the dropped counter in `STATS`.

| Command | Arguments / text | Result |
| --- | --- | --- |
| `RECORD_START` | text path, fps, quality, optional encoder | 0 started |
| `RECORD_STOP` | - | finalizes the file |
| `RECORD_STATUS` | - | 1 while recording |
| `RECORD_ERROR` | - | last error text |
| `RECORD_EXTENSION` | - | `mp4` or `avi` |
| `RECORD_ENCODER` | - | active encoder name (`h264_nvenc`, `av1_nvenc`, `h264_amf`, `h264_qsv`, `h264_videotoolbox`, `x264`, `mjpeg`) or `none` |

The optional `RECORD_START` encoder token accepts `auto`, `hardware`,
`software`/`x264`, `nvenc`, `amf`, `qsv`, `videotoolbox` or `av1`
(case-insensitive). MP4 stores 64-bit chunk offsets, so the container is not
limited by the AVI 1.0 4 GiB boundary. The AVI fallback keeps its 32-bit size
limit and stops a file cleanly. The shell only supplies paths and options.

The APU's mixed frame buffer feeds the recorder as 48 kHz stereo S16LE. Live
audio is spooled beside the video and resampled while it is muxed, so long
recordings do not need a full copy in memory. MP4 writes a QuickTime `sowt` PCM
track; AVI writes an `auds` PCM stream. `scripts/recording-audio-check.ps1`
verifies the codec, decodes the file, checks the track and A/V duration against
a booted core, and can require a hardware encoder and compare hardware/software
parity with `-Encoder`, `-RequireHardware` and `-CompareSoftware`.

Input recording and replay are separate from the picture and use the `INPUT`
command family: `INPUT_RECORD_START` (text path), `INPUT_RECORD_STOP`,
`INPUT_RECORD_STATE`, `INPUT_PLAY_START` (text path), `INPUT_PLAY_STOP`,
`INPUT_PLAY_STATE` (0 idle, 1 applying, 2 finished), `INPUT_INFO` (status
payload), `INPUT_PLAY_UNTIL` (text path and 64-bit split relative frame; replay
to that guest frame and pause), `INPUT_RERECORD_START` (combined old/new paths
and relative frame; replay a prefix then record live tail input) and
`INPUT_ERROR`. `FRAME HASH`
hashes the next presented core frame and returns a `XGridCoreFrameHash` payload;
the core reads its own picture and sends only the hash and geometry.
`DISPLAY INPUT-OVERLAY <0|1>` selects the core-drawn input display overlay
alongside the FPS and diagnostics overlays.

`xgrid-input-record.c` samples the four `XGDI` pad records the core actually
reads. It writes a sample only when a pad changes, with a guest frame number and
a QEMU virtual-time offset for the timeline readout. Version 2 files store the
128-byte header with the core version/commit, title ID, guest RAM hash at start
and end frame/offset; playback refuses another core build, another title or a
mismatched RAM hash. Version 1 files remain readable. Replay applies samples at
the same relative guest frames, so pause, frame step and fast-forward stay
aligned; bounded replay pauses the machine at the requested guest frame for
scrubbing and determinism checks. The `.xgin` header and sample layout are documented in
[Input recording and replay](../guides/input-recording.md). A matching save
state supplies the machine state; the input file does not contain RAM or
devices.

### RenderDoc frame capture

The build scripts enable the core's `renderdoc` Meson option
(`CONFIG_RENDERDOC`), which compiles the in-application API helper
(`hw/xbox/nv2a/pgraph/debug_renderdoc.c`) and the shared policy module
(`xgrid-core/diagnostics/xgrid-renderdoc.c`). Nothing is linked against
RenderDoc; the library is looked up at run time only when
`XGRID_RENDERDOC_FRAMES` (1..300) is set. `XGRID_RENDERDOC_DELAY_FRAMES`
(0..1000000) skips guest-frame boundaries after target control connects. The
GL and Vulkan renderers call the same hook at their NV2A flip boundary, so one
policy schedules finite capture requests and never ends a capture RenderDoc
started itself. With the variable unset (default) the library is not loaded and
the hook performs no work. Captures are local debugging artifacts; the shell
never loads RenderDoc, receives a frame or writes capture files. The native
`test-xgrid-renderdoc` test covers parsing and the schedule without RenderDoc
installed.

### Separate-process control channel

`control/xgrid-control.c` is started from `xemu_run()` when the shell sets
`XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN`. It binds a random port on
`127.0.0.1`, writes the port to the file and accepts one authenticated client.
Commands are LF-terminated text lines; string arguments and error text use
base64 so paths and names need no escaping. The channel decodes each line into
the shared command dispatcher for pause/resume, frame step, speed, snapshot
save/load/delete/refresh/status/list, disc load/eject/status, `MEDIA PROBE`/
`MEDIA BROWSE`, `RECORD`, `REPLAY`, `INPUT`, `MEMORY`, `DISPLAY`, `CONFIG`,
`DIAGNOSTICS` and `EVENTS`. It is not a second emulation path and never carries
the picture;
recording and screenshots sample the core's own frame, and guest-memory reads
and writes are chunked into 8 KiB requests. `CONFIG` returns the effective
settings JSON; `CONFIG SET key=value` selects the command layer and
`CONFIG RESET [key]` clears it, falling back to the environment, TOML or
default.

The standalone run calls `xgrid_internal_machine_started()` once the machine is
ready and `xgrid_internal_machine_stopped()` at shutdown. That state gates the
core operations and installs the display frame hook. The shell's
`XemuCoreProcess` maps the channel onto `ICorePlayback`, `ISaveStateService`,
`ICoreDiscs`, `ICoreMemoryCards`, `ICoreRecorder`, `ICoreInputRecording`,
`ICoreFrameHash` and `ICoreMemory`, so `MainWindowViewModel` uses one
implementation. `FRAME HASH` asks the render loop to hash the next presented
frame and returns only the hash and geometry; `MEMORY HASH` stays the guest-RAM
hash.

An optional HTTP listener starts beside the line channel and writes its port to
`<port_file>.http`. It binds only `127.0.0.1` and requires
`Authorization: Bearer <token>`. `POST /command` takes one text command as the
body and returns a JSON envelope (`ok`, `value`, `json`, `text` or `data`);
`GET /events?after=N` returns the event array, `GET /stats` and `GET /config`
return their normal JSON, and `GET /health` is a liveness check. One request is
handled per connection, the request and body are
capped at 16 KiB and 8 KiB, and both transports call
`xgrid_control_execute_line()` so they cannot drift. The shell keeps using the
line channel; the HTTP listener is for external tools and diagnostics.

`system/vl.c` builds an `XboxEEPROMProfile` from `sys.eeprom.region`,
`sys.eeprom.language`, `sys.eeprom.video_standard` and the console profile
fields (`video_aspect`, `video_480p`, `video_720p`, `video_1080i`,
`video_pal60`, `audio_mode`, `audio_ac3`, `audio_dts` and `dvd_region`). A new
EEPROM is generated with those fields; an existing file is patched in place by
`xbox_eeprom_apply_profile()` in `hw/xbox/eeprom_generation.c`. That function
detects the key version already used by the file, decrypts the security block,
updates the profile fields, recomputes the covered checksums and re-encrypts the
block. The serial, MAC, HDD key and online key are preserved. This includes a
Chihiro's generated `chihiro_eeprom.bin`: it is created with the debug key and
later launches patch it in place with that same key.

Zero-valued profile fields mean "keep the existing value". Video and audio flags
use bit masks so `auto` leaves individual bits alone while `on`/`off` set or
clear only the selected flags; changing any user-section field recomputes the
user checksum. The shell resolves `auto` for region, language and video standard
before launch: region from the game's XBE certificate, language from the UI
locale and video standard from the region. The AV pack remains the existing
`sys.avpack` SMC setting.

Pause and frame step are queued like the save-state requests and applied on the
core's main loop. A pause stops the machine on the next published frame, and a
step resumes from that boundary and stops after the next frame. A 50 ms timer is
the fallback when the display sink is off, because then no frame is published.

The speed multiplier scales the guest's `QEMU_CLOCK_VIRTUAL` and the vblank pace
together, so the vCPU timers, the Xbox TSC and the presented frame rate all run
at the same faster pace. The affine virtual-clock mapping stays continuous at
every scale change, including back to 1x, so timers do not jump into the future;
`util/qemu-timer.c` converts virtual-clock deadlines into host poll timeouts by
the active scale, keeping timers (including the QEMU audio timer) on time while
fast-forward runs. A request publishes its multiplier atomically for vblank
pacing, overlay and readback, then coalesces the scale update onto the core's
main loop; `system/cpus.c` publishes the scale/base/anchor triple through a
seqlock so timer and vCPU readers never see a torn value. The shell returns to
1x on the next toggle, pause or session end.

On the non-`ppoll` poll path, a short deadline that `qemu_timeout_ns_to_ms()`
would round up by more than 250 microseconds would normally spin on Xbox. On
Windows it now sleeps on a waitable timer until 250 microseconds before the
deadline and spins only that final slice; the poll path requests 0.5 ms timer
resolution, while `os_setup_early_signal_handling()` keeps the 1 ms system
timer period.
Deadlines whose millisecond rounding overshoots by at most 250 microseconds
still sleep in `g_poll`, and non-Windows keeps the existing spin path, so device
and PIT timer delivery retain their timing while the main loop stops burning a
core between sub-millisecond deadlines.

The core also keeps the hot emulation paths compact without changing guest
timing: Windows QPC conversions multiply by a cached nanoseconds-per-tick
factor when the frequency divides one second; the i386-only build sizes its
per-CPU TLB arrays for the target's eight MMU modes; `system/physmem.c` tests
and sets single-page dirty bits directly under one RCU read guard and skips
already-set bits; each APU voice worker waits on its own condition and is woken
only when it has queued voices; and the DSP interpreter folds the current
instruction fetch into the dispatch loop, caches resolved emulator handlers per
PRAM address and computes the 56-bit multiply directly in 64-bit arithmetic.
The hot interpreter arithmetic, effective-address and data-space helpers are
inlined with fast XRAM/YRAM paths, which keeps the full 88,875-cycle GP/EP
frame real time with the default interpreter. The DSP phase runs under its own
mutex rather than the VP frame lock, and guest APU MMIO drops the BQL while
waiting for an APU mutex, so heavy Dolby Digital/surround microcode cannot
stall guest voice commands or the main loop.

The core draws a speed badge in `ui/xemu-overlay.cc`: **Fast-forward xN** while
the multiplier is above 1 (including x4 and x8) and a short **Normal speed (1x)**
notice after returning to real time. It follows the core overlay style and is
never recorded or written into a screenshot. `xgrid-core/display/xgrid-speed.h`
holds the shared clamp, clock-map, timeout and label helpers covered by
`test-xgrid-speed`.

A separate core process receives pause/step, speed, snapshots and disc changes
over the loopback control channel. The registered `XGrid.SetSpeed` window message
remains as a fallback for a direct window message.

The standalone process hosts one machine. QEMU's global state is single-use, so
`xemu_run()` is called once and there is no exported start, join or version
surface.

## Build and validation

Windows:

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

Output: `core/dist/XGridCore.exe`, `core/dist/xgrid-core.json` and the runtime
DLLs. The core's `-renderers` probe supplies the renderer list and
`-audio-drivers` the audio list; the shell offers only those backends.

Linux:

```bash
bash scripts/build-native-xemu.sh
```

Output: `core/dist/XGridCore`, `core/dist/xgrid-core.json` and
`core/dist/LICENSE.txt`. This is the standalone core; there is no separate
validation library.

For the sanitizer gate, build in a separate checkout or worktree:

```bash
bash scripts/build-native-xemu.sh --sanitize
ASAN_OPTIONS=detect_leaks=0:abort_on_error=1 \
UBSAN_OPTIONS=halt_on_error=1:print_stacktrace=1 \
XGRID_TEST_TIMEOUT_MULTIPLIER=5 \
  bash scripts/native-test.sh
```

`--sanitize` adds `-Dasan=true -Dubsan=true` and disables Vulkan; the test
timeout multiplier covers the slower fuzz pass. The CI `native-sanitize` job
runs the same sequence.

A release build defaults to link-time optimization and the release QOM cast
fast path (`-Db_lto=true -Dqom_cast_debug=false`):

```bash
bash scripts/build-native-xemu.sh -j4
```

Pass `--lto`, `--no-lto` or `--qom-cast-debug` to select a profile explicitly;
the nightly `native-lto` job builds and tests the LTO configuration.

### Upstream baseline

Each deliberate upstream re-base is checked against a tracked baseline:

```powershell
pwsh -File scripts/core-baseline.ps1
```

It compares `core/XEMU_VERSION` and `core/XEMU_COMMIT` with
`core/xgrid-core/abi-baseline.json` and checks the staged manifest version.
There is no export list: the core has no native host ABI. A deliberate upstream
re-base updates the baseline with `-Refresh`, then re-runs the media boot checks
and the test suite.

### Media boot checks

The disc drivers are checked end to end by booting a disc with the standalone
core:

```powershell
pwsh -File scripts/chd-boot-check.ps1 -Disc path\to\optimized.iso -Shot wt-data\xiso-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc path\to\redump.iso -Shot wt-data\redump-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc path\to\game.chd -Shot wt-data\chd-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc path\to\game.cci -Shot wt-data\cci-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc path\to\game.1.cci -Shot wt-data\cci-split-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc data\test-samples\zar\007-entry.zar -Shot wt-data\zar-boot.png
pwsh -File scripts/chd-boot-check.ps1 -Disc data\test-samples\zar\hello.zar -Shot wt-data\zar-tree-boot.png
```

`RESULT: PASS` means the core stayed alive and presented a non-blank frame. A
full Redump ISO must show the game, not the dashboard's video tray; the
`xgridiso` driver maps the XGD game partition to LBA 0. The file-tree check
exercises the XDVDFS synthesizer. For CCI, check both a single file and the first
part of a split set; `qemu-img compare` can validate the decoded stream against
the source ISO. An extracted game folder can be passed as `-Disc` too: the core
resolves its `default.xbe` and opens it with `xgridfolder`.

## Adding an enhancement

1. Prefer `core/xgrid-core/` for new files.
2. If an upstream file must change, keep the change minimal and record it in
   `core/xemu-patches/`.
3. Keep the original copyright/license notice on derived files; add SPDX and a
   `Ported from` line when porting.
4. Update `THIRD_PARTY_NOTICES.md` and `docs/legal/licensing.md`.
5. Build the core and run the shell tests.
6. Update the relevant documentation page in the same change.

## Licensing

XGrid's additions are GPL-2.0-or-later. libchdr is BSD-3-Clause; libCCI is
GPL-2.0-or-later; the vendored NVENC, AMF, oneVPL and librashader interface
headers are MIT, and their vendor runtimes (including the optional MPL-2.0
librashader runtime) are loaded dynamically and not linked or committed. The
bundled libretro CRT presets keep their per-file GPL-2.0-or-later, MIT or
public-domain notices in `core/xgrid-core/presets/`. The vendored xemu/QEMU
files keep their original notices. See
[Licensing](../legal/licensing.md) and
[Porting and provenance](../legal/porting-policy.md).
