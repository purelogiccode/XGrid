# XGrid core additions

These are the files we own inside the emulation core. They are **tracked in this
repository** and wired into the xemu build by `meson.build` and the patch record
in `core/xemu-patches/`. The build adds one `subdir('xgrid-core')` call after the
block subsystem is initialised.

`References2/xemu-0.8.139` is the pristine upstream baseline. `core/` is the
tracked tree: 0.8.139 + this folder + `core/xemu-patches/`. A new xemu release
is a patch rebase, not a re-port.

## Layout

| Path | What it is |
|---|---|
| `block/xgrid-iso.c` | Shared XDVDFS game-partition detection (optimized XISO and the XGD retail offsets) used by the disc drivers. |
| `block/xgridiso.c` | QEMU block driver for ISO/XISO images: maps the detected game partition to LBA 0, so a full Redump image boots without conversion. |
| `block/xgridcci.c` | QEMU block driver for CCI images: LZ4 sectors through vendored libCCI, split-part discovery and game-partition mapping. |
| `block/xgridchd.c` | QEMU block driver that decodes CHD hunks on demand and maps the detected game partition. |
| `block/xgridzar.c` | QEMU block driver for ZArchive discs: serves an entry-form archive's `.iso` entry directly and synthesizes an XDVDFS volume for a file-tree archive. |
| `block/xgrid-zar-image.c` | ZArchive decoder shared by the block driver and the media worker: zstd blocks, entry-form `.iso` and file-tree XDVDFS synthesis. |
| `block/xgrid-xdvdfs-image.c`, `.h` | Shared synthesized XDVDFS volume builder used by file-tree ZArchives and extracted game folders. |
| `block/xgrid-folder-image.c`, `.h` | Extracted game folder reader: scans a folder with `default.xbe` into the shared synthesizer and reads host files on demand. |
| `block/xgridfolder.c` | QEMU block driver for extracted game folders (`xgridfolder`). |
| `media/xgrid-media.c`, `media/xgrid-media-path.c`, `media/xgrid-media-image.c`, `media/xgrid-media-worker.c`, `media/xgrid-media-fatx.c` | Media probe and browser: direct ISO/XISO/XBE/CHD/CCI/ZArchive/folder readers, XDVDFS root/XBE identity, FATX directory listings and a one-thread worker. |
| `media/xgrid-dvd-auth.c`, `media/xgrid-dvd-auth-core.c`, `media/xgrid-dvd-auth.h` | Xbox DVD authentication: MODE SENSE(10)/MODE SELECT(10) page `0x3e` challenge state, the synthetic Sphinx challenge table and signed READ DVD STRUCTURE security sector, and the guest kernel public-key replacement. |
| `trainers/xgrid-trainers.c`, `.h`, `trainers/xgrid-trainer-helpers.h` | Xbox scene `.etm`/`.xbtf` trainer parsing, `.xbtf` unscrambling, option states and start-stub injection into the in-memory XBE overlay; guest helper bytes from XBMC4Xbox. |
| `textures/xgrid-texture-packs.c`, `.h`, `textures/stb_image_impl.c` | Shared PNG/DDS replacement texture pack loader, canonical Xbox RGB/RGBA/DXT/P8 decoder, FNV-1a 64 texture identity, generated mip chains and canonical PNG dumps; compiled into both cores. |
| `display/xgrid-video-timing.c`, `.h` | Guest VGA vertical-total and vblank refresh interval helpers (50 Hz for 625-line PAL50 modes, 60 Hz otherwise). |
| `display/xgrid-pvideo.c`, `.h` | PVIDEO overlay register decoding and reset for both overlay buffers (geometry, scale, format and the shared color key) shared by the GL and Vulkan display paths. |
| `display/xgrid-subframe.c`, `.h` | CRT beam simulator subframe scheduler: detects the bundled beam preset, derives 2-8 refreshes per console frame from the display refresh and guest vblank interval, and chooses new-frame, next-subframe, rescan and hold actions; covered by `test-xgrid-subframe`. |
| `display/xgrid-display.c` | Presentation filter/overlay selection, preset path/parameter settings, SIMD pixel-row conversion and the headless display sink. The core always owns the picture; the shell never presents frames. |
| `presets/` | Bundled libretro slang shader presets: CRT (`crt/crt-guest-advanced.slangp`, `crt/crt-lottes.slangp`, `crt/crt-geom.slangp`), beam simulator (`subframe-bfi/crt-beam-simulator.slangp`) and video signal (`signal/ntsc-composite.slangp`, `signal/ntsc-svideo.slangp`, `signal/ntsc-rf.slangp`, `signal/pal-composite.slangp`) with their upstream notices and provenance in `presets/README.md`. |
| `diagnostics/xgrid-stats-overlay.c`, `.h` | Rolling presented-frame cadence window, nearest-rank percentile snapshot and 5DO-style stats overlay text format. |
| `settings/xgrid-settings.c` | Runtime settings resolver: launch argument > command > environment > TOML > default, with a lock-free seqcount snapshot refreshed on changes, the effective JSON and `config` events. |
| `cpu/xgrid-p3-approx.h`, `cpu/xgrid-p3-tables.h` | Pentium III SSE `RCPSS/RCPPS/RSQRTSS/RSQRTPS` table approximation used by the QEMU TCG i386 helpers (`target/i386/ops_sse.h`, patch `0233`). The Bochs-derived lookup tables carry their LGPL-2.1-or-later notice in `xgrid-p3-tables.h`; `test-xgrid-p3-approx` pins known results, special values and every table index. |
| `gl/xgrid-shader-cache.c`, `.h` | Bounded, validated serializer/parser for OpenGL shader cache records, shared with the background preload and cache writer; covered by `test-xgrid-shader-cache`. |
| `input/xgrid-input.c` | Host input source: each Xbox port reads its pad record from the shell's section, publishes core-window mouse motion and buttons back through the same section when capture is requested, and feeds the input recorder/replayer. |
| `input/xgrid-input-record.c` | `.xgin` input recorder and frame-aligned replayer for the four-pad stream. |
| `audio/xgrid-xblc.c`, `.h` | Xbox Live Communicator packet and gain helpers (1 ms frame sample counts, sample-rate index lookup, gain clamping), covered by `test-xgrid-xblc`. |
| `xmu/xgrid-xmu.c` | Memory-unit attach/detach on controller expansion slots and the thread-safe attachment table read by the shell. |
| `control/xgrid-control.c` | Token-authenticated loopback control channel for the separate-process host. |
| `record/xgrid-record-mp4.c`, `record/xgrid-mp4.c` | H.264 MP4 writer with a PCM audio track; samples the core's composed picture and encodes through x264. |
| `record/xgrid-record-avi.c` | MJPEG AVI 1.0 fallback writer with a PCM audio stream, used when x264 is not available. |
| `abi/xgrid-core.c` | Core operations behind the command handlers: playback, save states, disc changes, memory units, host audio, guest-memory access and statistics. |
| `abi-baseline.json` | Version and upstream commit checked by `scripts/core-baseline.ps1`. |
| `thirdparty/libchdr/` | libchdr 0.3.0 (BSD-3-Clause, Copyright Romain Tisserand) and its small LZMA decoder, vendored so the build never fetches the network. |
| `thirdparty/libcci/` | libCCI 0.1 (GPL-2.0-or-later, Copyright Team-Resurgent), vendored and built against the host LZ4. |
| `thirdparty/librashader/` | librashader 0.12.0 C headers (`librashader.h`, `librashader_ld.h`, MIT) used to load and drive the optional runtime; the runtime itself (MPL-2.0) is never linked or committed. |
| `thirdparty/stb_image_write/` | stb_image_write 1.16 (public domain or MIT, Copyright Sean Barrett), used by the AVI fallback encoder and canonical texture dumps. |
| `thirdparty/stb_image/` | stb_image 2.30 (public domain or MIT, Copyright Sean Barrett), PNG-only PNG decoder for replacement texture packs. |

## Host command contract

The product shell launches the standalone `XGridCore.exe` and talks to it over
the loopback control channel. The core is a service process: it exports no C
entry points and has no library build. The command dispatcher is the one host
contract; the line channel and the optional HTTP listener decode into the same
commands, and the core's own window paints with its own swapchain. Playback,
presentation, screenshots, recording/replay, input recording, save states, disc
changes, memory units and statistics all travel through the dispatcher with the
payloads in `protocol/xgrid-protocol.h`.

### Presentation filter, overlay and pacing

The shell selects one of nearest, bilinear, scanline, CRT, sharp-bilinear,
crt-curved, bicubic, Lanczos, Scale2x, crt-slot, crt-shadow, CAS or FSR 1.0.
The final blit shader in `ui/xemu-present.cc` applies it at source resolution;
FSR runs EASU into a full-size GPU texture and RCAS in a second pass. The shell
never processes pixels.

On the Vulkan path `present.preset` (`XGRID_PRESET`, TOML
`display.quality.shader_preset`) selects a libretro `.slangp` shader preset
instead of the built-in filter. The presenter loads the optional MPL-2.0
librashader runtime from `XGRID_LIBRASHADER`, from beside the core
(`librashader.dll`, `librashader.so` or `librashader.dylib`), or through the
platform library search. Official Windows packages ship `librashader.dll`; the
Windows build script `scripts/fetch-librashader.ps1` fetches the pinned x64 or
ARM64 release. A prepass maps the display image through the DAC
palette, active crop and signed overscan into a console-resolution RGBA8 target,
librashader runs the preset chain into a target sized to the picture rectangle,
and the final pass applies the user colour adjustments, HDR output and core
overlays. The built-in presentation filter, FXAA, downsampling and FSR are
bypassed while a preset chain is active. A missing runtime, missing preset or
failed chain logs a warning and falls back to the selected built-in filter
without retrying the failed path until it changes. Relative preset names resolve
beside the core, in its `presets/` folder and in `shaders/` under the core
settings base path. `present.preset-params` (`XGRID_PRESET_PARAMS`) carries
semicolon-separated `name=value` tuning pairs; an empty value restores the
preset defaults on the command layer and `CONFIG RESET present.preset-params`
clears that layer back to the environment, TOML or default. Screenshots and
recordings read the core display image, so they do not include the preset
chain. For the bundled CRT beam simulator, the present loop schedules
librashader subframes when the display refresh is a whole multiple (2 to 8
times, within 1%) of the guest 50/60 Hz vblank interval at normal speed: it
feeds `total_subframes`/`current_subframe` one refresh at a time, keeps the
preset input for cached rescans and follows the display refresh while the
beam runs. Other displays feed one subframe and the shader falls back to
passthrough.

The frame-rate, diagnostics, input-display and 5DO-style stats overlays are core
features drawn by `ui/xemu-overlay.cc`; the stats overlay toggle is
`present.stats-overlay` (`XGRID_STATS_OVERLAY`) or the
`DISPLAY STATS-OVERLAY 0|1` control line, and defaults to the top-left corner.

The render loop in `ui/xemu.c` owns presentation pacing. `xgrid_present_frame_limit`
returns 0 for the historical unlimited pace or a 1..1000 fps cap;
`xgrid_present_frame_skip` chooses whether a late render drops its missed
deadlines or catches up with a burst. Auto resolves from the active display
refresh and falls back to 60 fps when it is unknown. In normal window and pixel
sink runs an unchanged picture is not re-presented: the loop waits on the NV2A
display-update generation for a new guest flip, VGA/2D dirty update, renderer
flush or forced request (screenshot, capture, frame hash, overlay refresh or
live setting change). The renderer publishes a mailbox frame per guest flip and
the VGA fallback keeps a reusable GL texture keyed by the surface update
generation, so neither path re-converts or re-uploads an unchanged frame. The
counters-only headless benchmark sink keeps the historical continuous
presentation pace so presented-frame throughput benchmarks remain available. The
guest clock is untouched. Fast-forward multiplies the limit by the speed
multiplier. The separate-process path passes the initial values through
`XGRID_PRESENT_FILTER`, `XGRID_FPS_OVERLAY`, `XGRID_DIAGNOSTIC_OVERLAY`,
`XGRID_STATS_OVERLAY`, `XGRID_FPS_LIMIT` and `XGRID_FRAME_SKIP`.

A headless benchmark that only reads the frame counter sets
`present.sink-mode=1`; `xgrid_display_publish_counters()` then writes only the
32-byte header, with no readback, format conversion or pixel copy. The
full-pixel sink reuses one grow-only CPU readback buffer for both renderers
instead of allocating per frame, copies Vulkan readback rows straight into
top-down destination order, and uses SSE2 RGBA/BGRA/RGB565 row conversions.
Screenshots and recordings keep the full-pixel path. The Vulkan presenter
reuses a three-slot host-visible readback ring with one fence per slot,
allocated from coherent host-cached memory when the driver offers it; the GL
presenter reuses one capture framebuffer, a PBO ring and a persistent CPU
capture ring. The Vulkan display sync only publishes frames rendered from a 3D
surface, skips publication while a VGA upload owns the shared display image,
and drops the presenter's cached image view before the image is recreated.
Screenshots wait for a slot synchronously; recording submits a
slot lease and lets its worker wait, convert and encode.

### Runtime settings

`settings/xgrid-settings.c` is the one resolver for the integer settings shared
by the display and the command channel.
Precedence is fixed:
`-xgrid-config key=value`, then `CONFIG SET`/the `DISPLAY` commands, then the
`XGRID_*` environment variables, then the TOML feed from `xemu-settings`, then
the built-in default. Each layer keeps its own value, so clearing a command
override falls back to the environment or TOML instead of a stale copy.
The resolver publishes a seqcount-protected snapshot of all values and winning
sources that is refreshed under the resolver lock only after a control change,
so getters and batched presentation reads are lock-free in steady state.
`CONFIG` returns the effective JSON with the winning source and every key emits
one `config` event. String settings (`present.preset` and
`present.preset-params`, capacities `XGRID_PRESET_PATH_MAX` = 512 and
`XGRID_PRESET_PARAMS_MAX` = 4096 bytes including the terminator) use the same
five layers and precedence, appear in the `strings` array of the effective JSON,
and accept `CONFIG SET` / `CONFIG RESET` as well as the `DISPLAY PRESET` and
`DISPLAY PRESET-PARAMS` control lines (base64-encoded values; empty disables at
the command layer). `STATS` (extended layout version 10, 240 bytes) also
publishes the presented-frame count and the rolling presented-frame cadence
p50/p95/p99/max/mean from the overlay window, including the preset chain
because it runs before presentation. `DIAGNOSTICS` returns build identity,
OS/CPU, renderer and
graphics device strings, the recent structured events and the newest crash
report path. It is the snapshot the shell attaches to a native-fault bug report;
the core never sends the report itself. `tests/unit/test-xgrid-settings.c` pins
the order and the range checks; `tests/unit/test-xgrid-diagnostics.c` pins the
snapshot shape.

The Vulkan presenter also reads the launch-only `present.mode`,
`present.hdr-mode`, `present.paper-white`, `present.peak-white` and
`present.tone-map` keys from the same resolver. `present.hdr-mode` selects HDR10
(`1`, 10-bit BT.2020 PQ) or scRGB (`2`, 16-bit linear with an 80-nit reference);
`present.tone-map` selects `clip` or `soft` highlight mapping; the older
`present.hdr` boolean is an alias for HDR10. A surface without a matching format
falls back to the other HDR format or SDR and logs the reason. On Windows the
requested mode must also be enabled in the desktop's advanced-colour state for
the monitor that owns the game window. In VRR mode the presenter enables
`VK_KHR_present_id` and `VK_KHR_present_wait` when available and keeps at most
two frames in flight; a 100 ms wait timeout falls back to the driver's own
pacing.

### Recording

`xgrid_record_start(path, fps, quality)` starts a live recording. The render
hook hands an asynchronous `XGridFrameCapture` lease to
`xgrid_record_add_capture()`; `xgrid_record_add_frame()` remains the copied-frame
entry point for callers that already hold RGB pixels. When a sample is due but
the sink cannot start a capture (for example every readback slot is still in
use), the loop calls `xgrid_record_skip_frame()` to advance the sample schedule
instead of spinning on duplicate presentations. The recorder rate-limits
samples. A build with x264 converts the frame to I420 and appends H.264 samples
to an MP4; a build without x264 encodes JPEG through stb_image_write and appends
`00dc` chunks and an `idx1` index to an AVI 1.0 file. `xgrid_record_stop`
finalizes the file.
`xgrid_record_file_extension()` tells the shell which container this build
writes. MP4 uses 64-bit chunk offsets; the AVI fallback stops cleanly before its
4 GiB limit.

The APU's mixed frame buffer (`hw/xbox/mcpx/apu/monitor.c`) feeds
`xgrid_record_audio_write()` with 48 kHz stereo S16LE samples. Live audio is
buffered next to the output file. At finalization the recorder resamples the
captured audio to the video duration in bounded blocks and writes a PCM track:
QuickTime `sowt` in MP4 and an `auds` PCM stream in AVI. The monitor hook is
patch-recorded in `xemu-patches/0041-core-recording-audio.patch`.

The render hook is in `ui/xemu.c`: after presentation, when
`xgrid_record_wants_frame()` is due, the render loop starts an asynchronous
frame-sink capture (`xgrid_frame_sink_capture`) and hands the returned
`XGridFrameCapture` lease to `xgrid_record_add_capture()`. The render thread
neither allocates a CPU frame nor waits for the GPU copy: Vulkan submits the
display-image copy into a fenced readback slot and hands the slot to the
worker; GL renders into the capture framebuffer, reads into a fenced PBO slot
and maps the finished slot on a later render-thread poll, without blocking for
it. The recorder worker calls the lease's `acquire()` to obtain top-down RGB8
pixels from the persistent slot, encodes the frame and calls `release()`. Both
backends sample the same composed picture as a screenshot, and the shell never
receives a pixel. The synchronous `xgrid_frame_sink_read_rgb` path remains for
screenshots and tooling.

### EEPROM profile

The `sys.eeprom` section (`region`, `language`, `video_standard`,
`video_aspect`, `video_480p`, `video_720p`, `video_1080i`, `video_pal60`,
`audio_mode`, `audio_ac3`, `audio_dts` and `dvd_region`) is read by
`system/vl.c`. `xbox_eeprom_generate_profile()` writes those fields into a new
EEPROM; `xbox_eeprom_apply_profile()` patches an existing 256-byte file. The
apply path detects the key version already used by the file, decrypts the
security block, updates the profile, recomputes checksum 2/3 when the covered
fields change and re-encrypts the block, so serial, MAC, HDD key and online key
survive. Zero fields leave the existing value alone; video and audio flags also
carry bit masks so auto preserves unselected flags. The shell resolves auto
region/language/video before launch and merges per-title video flags into the
effective profile.

### Playback control

`PAUSE 1` / `PAUSE 0` pauses or resumes the machine; `STEP` runs one frame
while paused. The requests are queued and applied as a bottom half on the
core's main loop, where the run-state transition is allowed. A pause stops the
machine on the next frame the display path publishes, and a step resumes from
that boundary and stops after the next frame. A 50 ms timer does the same when
the sink is off, because then no frame is published.

`SPEED_SET 1..8` applies its virtual-clock scale through the same bottom-half
path; `SPEED_GET` returns the current multiplier. `system/cpus.c` stores the
scale, anchor and base in a seqlock, so timer and vCPU readers always see one
consistent snapshot while the shell changes the pace.
`xemu_set_speed_multiplier` also scales the vblank interval, so the guest
timers, the Xbox TSC and the presented frame rate move together. The APU frame
loop paces itself from the same scale, mutes host audio while scaled and
releases `d->lock` across voice-worker dispatch so the guest keeps running.
Space in the core window cycles the shared `xgrid_speed_next_cycle` sequence
1 → 4 → 8 → 1.

A separate core process reaches the same controls through the loopback control
channel. The registered `XGrid.SetSpeed` window message in `ui/xemu.c` remains
as a fallback for a direct window message. `WINDOW FULLSCREEN <0|1|2>` (toggle,
enter, leave) is a caller-thread command that sets an atomic request; the core's
window loop applies it on the window thread, so a headless run drops it instead
of touching SDL off-thread.

### Disc change

`DISC_LOAD <path>` and `DISC_EJECT` queue a block-layer medium change;
`DISC_STATUS` and `DISC_ERROR` report it. The load picks the driver from the
extension (`xgridiso` for `.iso`/`.xiso`, `xgridcci` for `.cci`, `xgridchd`
for `.chd`, `xgridzar` for `.zar`); an extracted game folder or its
`default.xbe` selects `xgridfolder` and opens the executable as the block
provider. The tray cycles so the guest notices. No power cycle is involved.
The ISO/XISO, CCI, CHD and entry-form ZArchive drivers detect the XDVDFS
game-partition offset, so optimized and full Redump images both appear at LBA
0.

### Media probe

`MEDIA PROBE <path>` identifies an image without starting it. ISO/XISO stay raw
so the parser can report the retail XGD game-partition offset; CHD, CCI and
ZArchive readers map the game partition to LBA 0, and an extracted game folder
uses the shared XDVDFS synthesizer (format `folder`). The probe reads the XDVDFS
root table, finds `default.xbe` and parses the certificate. It runs on one media
worker thread with private file handles, so a cold image does not stall the
guest or the core main loop. The result is one JSON object:

```json
{"version":1,"ok":true,"format":"iso","streamSize":123456789,
 "partitionOffset":0,"leadingPartition":false,"titleId":1263882244,
 "titleName":"Halo","gameRegion":1,"certificateVersion":1,"discNumber":0,
 "multiDisc":false,"allowedMedia":2,"imageTimestamp":287454020,
 "imageSize":65536}
```

`leadingPartition` is true when a retail XGD video/update area precedes the game
partition; ISO/XISO report the real offset, while CHD/CCI/ZArchive and folder
games report 0 because their driver already maps the game partition to LBA 0.
`discNumber`/`multiDisc` are the certificate's multi-disc hint. A loose `.xbe`
reports `format` `xbe`; a failed probe still returns JSON with
`"ok":false` and an `error` string. The control channel spells it
`MEDIA PROBE <base64 path>`. `tests/unit/test-xgrid-media.c` covers the parser,
the XGD offset, AVL and sector-sentinel root tables, truncation and a synthetic
ISO through the direct reader; `test-xgrid-folder.c` covers folder probe,
browse, reads, the `xgridfolder` block driver and rejection paths;
`test-xgrid-media-worker.c` adds the worker's ISO/XBE/ZArchive probes,
browsing, progress stages and timeout path.

### Media browser

`MEDIA BROWSE <path> [index...]` lists one directory of a disc image or a FATX
memory-unit image. It uses the same private readers and media worker as a probe
and never starts or changes the machine. The reader detects FATX by the
superblock magic; otherwise it looks for an XDVDFS volume at the known retail
game-partition offsets. Each optional index selects a directory entry from the
previous listing, so the host walks the tree one UI step at a time; zero indices
list the root. The result is one JSON object:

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
`truncated` reports a longer directory. A failed browse still returns one JSON
object with `"ok":false` and an `error` string. The control channel spells it
`MEDIA BROWSE <base64 path> [index...]`.

### Input

`xgrid_input_read(port, ...)` serves one 32-byte input record per Xbox port from
the shell's section: buttons, four stick axes, two triggers and a sequence word.
Each record also has a 16-byte rumble tail that the core writes back for the
shell to apply to the matching XInput slot. The header carries the core's current
speed multiplier, which the shell mirrors for its fast-forward status; the core
writes it when the pace changes. When the input sink is enabled,
`ui/xemu-input.c` binds a synthetic controller to every port the keyboard did not
take (recorded in `xemu-patches/0008-ui-shell-pads.patch`), so players 2-4 can be
driven from the shell. Rumble output is returned through
`xemu-patches/0034-ui-shell-rumble.patch`. The bindings are not saved to the core
configuration.

The Chihiro JVS input in the same file also reads per-device gun pointers from
the host: Raw Input on Windows, evdev on Linux and IOHID on macOS. The first two
absolute devices aim players 1 and 2, and relative mice start at the centre of
the picture. `chihiro.settings.pointer_p1` and `pointer_p2` can pin a device by
name; the shell fills those names from the pointer lines in `xgrid.log`. This is
recorded with the Chihiro patch.

### Input recording and replay

`input/xgrid-input-record.c` writes the four-pad stream the core reads to a
small `.xgin` container. It stores a sample only when a pad changes, with the
guest frame number and a `QEMU_CLOCK_VIRTUAL` offset for timeline display.
Version 2 uses a 128-byte header carrying the start frame, XBE title ID, guest
RAM hash at start, core version/commit and end frame/offset; legacy version 1
headers (64 bytes) remain readable. Playback refuses a version 2 file from
another core build, another title or a machine whose guest RAM hash differs from
the recorded start state. `xgrid_input_play_read()` sits in front of the live
`XGDI` read and applies the latest recorded sample for the elapsed guest frame,
so pause, frame step and fast-forward stay aligned. Bounded replay pauses when
the target guest frame is reached, and rerecord replay switches to live tail
recording at the cut frame. Playback holds the last sample until the shell stops
it. A save state supplies the machine state; input recording is independent of
video recording. `xgrid_input_display_pad()` publishes the last pad states for
the core-drawn input display overlay, and `FRAME HASH` hashes the presented core
picture internally without sending pixels.

### Memory units (XMU)

`XMU_ATTACH <player> <slot> <path>` and `XMU_DETACH <player> <slot>` queue a
USB storage change on one of the two expansion slots of a bound controller.
`XMU_STATUS`/`XMU_ERROR` report the request, and `XMU_ATTACHED`/`XMU_PATH` list
the slots. The work runs as a bottom half on the core's main loop, where `qdev`
and the block layer expect it. An attach requires a writable image and a bound
controller; a card already in the same slot is a no-op, and replacing it
requires an explicit eject first so the old file is released before a new
device is created.

`ui/xemu-input.c` calls `xgrid_xmu_note_attached`/`note_detached` whenever a
card is bound or unbound, including cards restored from the generated
`[input.peripherals.*]` configuration. That keeps the shell's list accurate
without reading input state from its own thread. The shell-side FATX reader
(`src/XGrid.XboxFs/MemoryCardImage.cs`) creates blank 8 MiB cards and lists or
exports saves; `MemoryCardWriter` imports, creates folders, renames and deletes
entries on a detached card. The core owns the live device.

### Xbox Live Communicator (XBLC)

The same two controller expansion slots accept the Xbox Live Communicator as
peripheral type `2` in the generated `[input.peripherals.*]` sections.
`ui/xemu-input.c` creates the `usb-xblc` device on the controller hub and
unbinds it with the controller; a slot holds either a memory card or the
headset. `hw/xbox/xblc.c` uses `xgrid-host-audio` streams, opening them only
when the title selects a voice sample rate or sends audio. Each 1 ms frame
carries the title's mono 16-bit sample share with silence padding, bounded
capture and playback queues, and `[audio.xblc]` enable/gain settings. The frame
timing and gain helpers live in `audio/xgrid-xblc.c` with the native unit test.

### Separate-process control channel

When `XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN` are set, `xemu_run()` calls
`xgrid_internal_machine_started()` and `xgrid_control_start()`. The channel binds
`127.0.0.1` on a random port, writes the port to the named file and accepts one
token-authenticated client. It dispatches the shared command set for pause/step,
speed, fullscreen, snapshots, disc changes, memory units, recording, instant
replay, input recording and guest memory. The shell deletes stale port files at
launch and the core removes the file when it stops. The channel carries no
picture: recording and screenshots sample the core's own frame, and guest-memory
transfers are chunked and range-checked by the core.

### Save states

`SNAPSHOT_SAVE`, `SNAPSHOT_LOAD`, `SNAPSHOT_DELETE` and `SNAPSHOT_REFRESH`
queue one request at a time; `SNAPSHOT_STATUS` (idle, pending, completed,
failed), `SNAPSHOT_ERROR`, `SNAPSHOT_COUNT`, `SNAPSHOT_NAME` and
`SNAPSHOT_SIZE` report it. A save state is xemu's own internal snapshot of the
hard disk image (QEMU `savevm`), so it includes the VM state and survives the
process. `SNAPSHOT SIZE <index>` returns the stored VM-state size for the shell's
save-state manager; the snapshot itself no longer embeds a thumbnail.

The work runs as a bottom half on the core's main loop, because the block layer
asserts it is on the main thread and the thumbnail reads the renderer's GL
context, which lives on that same loop. The shell therefore never blocks on a
snapshot and polls the status; a request made before the main loop exists (the
first moments after launch) is refused with `-1` so the caller can retry.

The shell owns the process streams. The core does not redirect `stdout` or
`stderr`; it writes `xgrid.log` from its own `main` and leaves the handles
alone for a headless or diagnostic launch.

## Dependency inventory

`core/dependencies.json` records the version, upstream and license of every
native component, including the vendored libchdr/libCCI, stb_image and
stb_image_write trees and their nested codecs. `core/msys2-packages.lock` records the Windows build-host package set.
`scripts/package.ps1` copies each shipped DLL's name, version and SHA-256 into
`package-manifest.json`. Verify the records with:

```powershell
python .github/scripts/xemu_upstream_report.py --check
pwsh -File scripts/msys2-lock.ps1
```

See [Native dependencies](../../docs/development/dependencies.md) for the policy.

## Build

```powershell
pwsh -File scripts/build-native-xemu.ps1     # MSYS2 MINGW64 build, produces core/dist/XGridCore.exe
```

The solution also carries `core/XGrid.Xemu.Tree.csproj`; the native build is
opt-in with `dotnet build -p:BuildXemuCore=true`.

## Licensing

The XGrid additions under `core/xgrid-core/` are GPL-2.0-or-later except
where a file carries its own compatible notice; `cpu/xgrid-p3-tables.h` keeps
the Bochs LGPL-2.1-or-later notice for its lookup tables. The table values are
used by the Pentium III SSE reciprocal/reciprocal-square-root approximation
(`cpu/xgrid-p3-approx.h`, patch `0233`) and `test-xgrid-p3-approx` pins their
results and every table index. libchdr is BSD-3-Clause and is recorded in
`THIRD_PARTY_NOTICES.md`; its licence text ships
in `thirdparty/libchdr/LICENSE.txt`. stb_image_write is public domain or MIT;
`THIRD_PARTY_NOTICES.md` and `licenses/MIT.txt` record the MIT option. stb_image
is public domain or MIT under the same terms; its header is in
`thirdparty/stb_image/` and is used only for PNG replacement texture decoding.
The release ships the core source, our additions and `core/xemu-patches/`.
