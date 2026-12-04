# XGrid core additions

These are the files we own inside the emulation core. They are **tracked in this
repository** and wired into the xemu build by `meson.build` and the patch record
in `xemu/xemu-patches/`. The build adds one `subdir('xgrid-core')` call after the
block subsystem is initialised.

`References2/xemu-0.8.139` is the pristine upstream baseline. `xemu/` is the
tracked tree: 0.8.139 + this folder + `xemu/xemu-patches/`. A new xemu release
is a patch rebase, not a re-port.

## Layout

| Path | What it is |
|---|---|
| `block/xgrid-iso.c` | Shared XDVDFS game-partition detection (optimized XISO and the XGD retail offsets) used by the disc drivers. |
| `block/xgridiso.c` | QEMU block driver for ISO/XISO images: maps the detected game partition to LBA 0, so a full Redump image boots without conversion. |
| `block/xgridcci.c` | QEMU block driver for CCI images: LZ4 sectors through vendored libCCI, split-part discovery and game-partition mapping. |
| `block/xgridchd.c` | QEMU block driver that decodes CHD hunks on demand and maps the detected game partition. |
| `block/xgridzar.c` | QEMU block driver for ZArchive discs: serves an entry-form archive's `.iso` entry directly and synthesizes an XDVDFS volume for a file-tree archive, decoding zstd blocks on demand. |
| `media/xgrid-media.c`, `media/xgrid-media-block.c`, `media/xgrid-media-fatx.c` | Media probe and browser: XDVDFS root/XBE identity over any disc driver plus FATX directory listings, returned as JSON. |
| `display/xgrid-display.c` | Presentation filter/overlay selection and the headless display sink. The core always owns the picture; the shell never presents frames. |
| `settings/xgrid-settings.c` | Runtime settings resolver: launch argument > command/ABI > environment > TOML > default, with the effective JSON and `config` events. |
| `input/xgrid-input.c` | Host input source: each Xbox port reads its pad record from the shell's section and feeds the input recorder/replayer. |
| `input/xgrid-input-record.c` | `.xgin` input recorder and virtual-time replayer for the four-pad stream. |
| `xmu/xgrid-xmu.c` | Memory-unit attach/detach on controller expansion slots and the thread-safe attachment table read by the shell. |
| `control/xgrid-control.c` | Token-authenticated loopback control channel for the separate-process host. |
| `record/xgrid-record-mp4.c`, `record/xgrid-mp4.c` | H.264 MP4 writer, PCM audio track and in-memory instant-replay ring; samples the core's composed picture and encodes through x264. |
| `record/xgrid-record-avi.c` | MJPEG AVI 1.0 fallback writer, PCM audio stream and replay ring, used when x264 is not available. |
| `abi/xgrid-core.c` | In-process lifecycle, event transport, crash directory and guest-memory fast path; every feature request goes through the shared command dispatcher. |
| `abi-baseline.json` | Version, upstream commit and ABI export list checked by `scripts/core-baseline.ps1`. |
| `thirdparty/libchdr/` | libchdr 0.3.0 (BSD-3-Clause, Copyright Romain Tisserand) and its small LZMA decoder, vendored so the build never fetches the network. |
| `thirdparty/libcci/` | libCCI 0.1 (GPL-2.0-or-later, Copyright Team-Resurgent), vendored and built against the host LZ4. |
| `thirdparty/stb_image_write/` | stb_image_write 1.16 (public domain or MIT, Copyright Sean Barrett), used by the AVI fallback encoder. |

## In-process core

`meson.build` builds `xgrid_core.dll` from the same objects as the emulator
executable (`xemu/meson.build`, the `xgrid_core` shared library). The shell
loads it with `NativeLibrary.Load` and calls `xgrid_core_start`; the core's own
window paints with its own swapchain, so the shell never receives a frame. The
flat ABI is `xgrid_core_start(config, display_sink, input_sink, argv, argc)`,
`xgrid_core_request_stop`, `xgrid_core_is_running`, `xgrid_core_exit_code`,
`xgrid_core_join`, `xgrid_core_version`, `xgrid_core_abi_version`,
`xgrid_core_command`, the event transport, `xgrid_core_set_crash_directory`,
the guest-memory fast path and the `xgrid_core_stats_tick` display hook. ABI 3
removed the per-feature exports: playback, presentation, screenshots,
recording/replay, input recording, save states, disc changes, memory units and
statistics all travel through `xgrid_core_command` with the payloads in
`protocol/xgrid-protocol.h`.

### Presentation filter, overlay and pacing

The shell selects one of nearest, bilinear, scanline, CRT, sharp-bilinear,
crt-curved, bicubic, Lanczos, Scale2x, crt-slot, crt-shadow, CAS or FSR 1.0.
The final blit shader in `ui/xemu-present.cc` applies it at source resolution;
FSR runs EASU into a full-size GPU texture and RCAS in a second pass. The shell
never processes pixels. The frame-rate and diagnostics overlays are accepted
for compatibility but no longer draw.

The render loop in `ui/xemu.c` owns presentation pacing. `xgrid_present_frame_limit`
returns 0 for the historical unlimited pace or a 1..1000 fps cap;
`xgrid_present_frame_skip` chooses whether a late render drops its missed
deadlines or catches up with a burst. The guest clock is untouched. Fast-forward
multiplies the limit by the speed multiplier. The separate-process path passes
the initial values through `XGRID_PRESENT_FILTER`, `XGRID_FPS_OVERLAY`,
`XGRID_FPS_LIMIT` and `XGRID_FRAME_SKIP`.

A headless benchmark that only reads the frame counter sets
`present.sink-mode=1`; `xgrid_display_publish_counters()` then writes only the
32-byte header, with no readback, format conversion or pixel copy. Screenshots
and recordings keep the full-pixel path, and the Vulkan readback reuses one
host-visible staging buffer across captures.

### Runtime settings

`settings/xgrid-settings.c` is the one resolver for the integer settings shared
by the display, the in-process command dispatcher and the command channel.
Precedence is fixed:
`-xgrid-config key=value`, then `CONFIG SET`/the `DISPLAY` commands, then the
`XGRID_*` environment variables, then the TOML feed from `xemu-settings`, then
the built-in default. Each layer keeps its own value, so clearing a command
override falls back to the environment or TOML instead of a stale copy.
`CONFIG` returns the effective JSON with the winning source and every key emits
one `config` event. `tests/unit/test-xgrid-settings.c` pins the order and the
range checks.

### Recording and instant replay

`xgrid_record_start(path, fps, quality)` starts a live recording;
`xgrid_record_add_frame` receives an RGB frame from `xemu_hud_render` on the
core's render loop. The recorder rate-limits samples. A build with x264 converts
the frame to I420 and appends H.264 samples to an MP4; a build without x264
encodes JPEG through stb_image_write and appends `00dc` chunks and an `idx1`
index to an AVI 1.0 file. `xgrid_record_stop` finalizes the file.
`xgrid_record_file_extension()` tells the shell which container this build
writes. MP4 uses 64-bit chunk offsets; the AVI fallback stops cleanly before its
4 GiB limit.

`xgrid_replay_start(seconds, fps, quality)` keeps encoded samples in a `GQueue`
ring capped at 7,200 frames; `xgrid_replay_save` writes the ring in the same
container without clearing it. Live recording and the ring share one encode when
both are due. For MP4, the ring is trimmed to its first keyframe when saved. The
shell never receives the pixels; it only chooses paths and options.

The APU's mixed frame buffer (`hw/xbox/mcpx/apu/monitor.c`) feeds
`xgrid_record_audio_write()` with 48 kHz stereo S16LE samples. Live audio is
buffered next to the output file; the replay ring keeps the same audio alongside
its encoded frames. At finalization the recorder resamples the captured audio
to the video duration in bounded blocks and writes a PCM track: QuickTime
`sowt` in MP4 and an `auds` PCM stream in AVI. The monitor hook is patch-recorded
in `xemu-patches/0041-core-recording-audio.patch`.

The render hook is in `ui/xemu.c`: after presentation, when
`xgrid_record_wants_frame()` is due, the render loop asks the frame sink for a
top-down RGB copy (`xgrid_frame_sink_read_rgb`) and passes it to
`xgrid_record_add_frame()`. GL reads through `xemu_present_read_rgb()`
(`RenderFramebufferToRgb`); Vulkan reads the display image through
`xemu_vk_present_read_rgb()`. Both sample the same composed picture as a
screenshot, and the shell never receives a pixel.

### EEPROM profile

The `sys.eeprom` section (`region`, `language`, `video_standard`) is read by
`system/vl.c`. `xbox_eeprom_generate_profile()` writes those fields into a new
EEPROM; `xbox_eeprom_apply_profile()` patches an existing 256-byte file. The
apply path detects the key version already used by the file, decrypts the
security block, updates the profile, recomputes checksum 2/3 and re-encrypts the
block, so serial, MAC, HDD key and online key survive. Zero fields leave the
existing value alone; the shell resolves auto region/language/video before
launch.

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
timers, the Xbox TSC and the presented frame rate move together.

A separate core process reaches the same controls through the loopback control
channel. The registered `XGrid.SetSpeed` window message in `ui/xemu.c` remains
as a fallback, so the shell's Space / Fast-Forward control works in both hosting
modes. `WINDOW FULLSCREEN <0|1|2>` (toggle, enter, leave) is a caller-thread
command that sets an atomic request; the core's window loop applies it on the
window thread, so a headless run drops it instead of touching SDL off-thread.

### Disc change

`DISC_LOAD <path>` and `DISC_EJECT` queue a block-layer medium change;
`DISC_STATUS` and `DISC_ERROR` report it. The load picks the driver from the
extension (`xgridiso` for `.iso`/`.xiso`, `xgridcci` for `.cci`, `xgridchd`
for `.chd`, `xgridzar` for `.zar`) and cycles the tray so the guest notices.
No power cycle is involved. The ISO/XISO, CCI, CHD and entry-form ZArchive
drivers detect the XDVDFS game-partition offset, so optimized and full Redump
images both appear at LBA 0.

### Media probe

`MEDIA PROBE <path>` is a MAIN command that identifies an image without starting
it. ISO/XISO open as a raw stream so the parser can report the retail XGD
game-partition offset; CHD, CCI and ZArchive open through their drivers and
already start at the game partition. The probe reads the XDVDFS root table, finds
`default.xbe` and parses the certificate. The result is one JSON object:

```json
{"version":1,"ok":true,"format":"iso","streamSize":123456789,
 "partitionOffset":0,"leadingPartition":false,"titleId":1263882244,
 "titleName":"Halo","gameRegion":1,"certificateVersion":1,"discNumber":0,
 "multiDisc":false,"allowedMedia":2,"imageTimestamp":287454020,
 "imageSize":65536}
```

`leadingPartition` is true when a retail XGD video/update area precedes the game
partition; ISO/XISO report the real offset, while CHD/CCI/ZArchive report 0
because their driver already maps the game partition to LBA 0.
`discNumber`/`multiDisc` are the certificate's multi-disc hint. A loose `.xbe`
reports `format` `xbe`; a failed probe still returns JSON with
`"ok":false` and an `error` string. The control channel spells it
`MEDIA PROBE <base64 path>`. `tests/unit/test-xgrid-media.c` covers the parser,
the XGD offset, AVL and sector-sentinel root tables, truncation and a synthetic
ISO through the block layer.

### Media browser

`MEDIA BROWSE <path> [index...]` is a MAIN command that lists one directory of a
disc image or a FATX memory-unit image. It reads through the same block layer as
a probe and never starts or changes the machine. The reader detects FATX by the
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
small `.xgin` container. It stores a sample only when a pad changes, with a
`QEMU_CLOCK_VIRTUAL` offset and the guest frame number; the 64-byte header
carries the start frame and XBE title ID. `xgrid_input_play_read()` sits in
front of the live `XGDI` read and applies the latest recorded sample for the
current virtual time, so pause, frame step and fast-forward stay aligned.
Playback holds the last sample until the shell stops it. A save state supplies
the machine state; input recording is independent of video recording.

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

### Separate-process control channel

When `XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN` are set, `xemu_run()` calls
`xgrid_core_standalone_started()` and `xgrid_control_start()`. The channel binds
`127.0.0.1` on a random port, writes the port to the named file and accepts one
token-authenticated client. It dispatches the same commands as the in-process
transport for pause/step, speed,
fullscreen, snapshots, disc changes, memory units, recording, instant replay,
input recording and guest memory, so both hosting modes share one
implementation. The shell deletes stale port files at launch and the core
removes the file when it stops. The channel carries no picture: recording and
screenshots sample the core's own frame, and guest-memory transfers are chunked
and range-checked by the core.

### Save states

`SNAPSHOT_SAVE`, `SNAPSHOT_LOAD`, `SNAPSHOT_DELETE` and `SNAPSHOT_REFRESH`
queue one request at a time; `SNAPSHOT_STATUS` (idle, pending, completed,
failed), `SNAPSHOT_ERROR`, `SNAPSHOT_COUNT` and `SNAPSHOT_NAME` report it. A
save state is xemu's own internal snapshot of the hard disk image (QEMU
`savevm`), so it includes the VM state and the frame thumbnail and survives the
process.

The work runs as a bottom half on the core's main loop, because the block layer
asserts it is on the main thread and the thumbnail reads the renderer's GL
context, which lives on that same loop. The shell therefore never blocks on a
snapshot and polls the status; a request made before the main loop exists (the
first moments after `start`) is refused with `-1` so the caller can retry.

A DLL, not the EXE: the Windows loader initialises a DLL's CRT, which an EXE
loaded with `LoadLibrary` does not do. The DLL is linked at a fixed image base
with a larger thread stack, because QEMU's TCG needs both inside a host
process.

### The setjmp/longjmp shim

QEMU's CPU loop leaves a translation block with `siglongjmp(cpu->jmp_env, 1)`.
Inside a managed host, msvcrt's `longjmp` rejects that buffer and raises
`STATUS_STACK_BUFFER_OVERRUN` (0xC0000409) even though the buffer and the target
stack are valid. `include/system/os-win32.h` therefore maps the pair to
`xgrid_sigsetjmp`/`xgrid_siglongjmp` (`util/oslib-win32.c`), which use
`RtlCaptureContext`/`RtlRestoreContext` directly:

* the capture happens in the shim, so the saved `Rip`/`Rsp`/`Rbp` are replaced
  with the **caller's** return address and stack pointer before returning —
  a setjmp-style call must resume in the frame that is still alive;
* the jump value travels in `Rax`, which is the caller's return value;
* no unwinding is needed: the CPU loop only ever jumps back to its own
  `cpu_exec` frame.

The shell owns the process streams. `xgrid_core_start` does not redirect
stdout/stderr: a loaded library shares them with the host, so a redirect would
capture the shell's own output too.

## Dependency inventory

`xemu/dependencies.json` records the version, upstream and license of every
native component, including the vendored libchdr/libCCI and stb_image_write
trees and their nested codecs. `xemu/msys2-packages.lock` records the Windows build-host package set.
`scripts/package.ps1` copies each shipped DLL's name, version and SHA-256 into
`package-manifest.json`. Verify the records with:

```powershell
python .github/scripts/xemu_upstream_report.py --check
pwsh -File scripts/msys2-lock.ps1
```

See [Native dependencies](../../docs/development/dependencies.md) for the policy.

## Build

```powershell
pwsh -File scripts/build-native-xemu.ps1     # MSYS2 MINGW64 build, produces xemu/dist/XGridCore.exe
```

The solution also carries `xemu/XGrid.Xemu.Tree.csproj`; the native build is
opt-in with `dotnet build -p:BuildXemuCore=true`.

## Licensing

The XGrid additions are GPL-2.0-or-later (this project). libchdr is
BSD-3-Clause and is recorded in `THIRD_PARTY_NOTICES.md`; its licence text ships
in `thirdparty/libchdr/LICENSE.txt`. stb_image_write is public domain or MIT;
`THIRD_PARTY_NOTICES.md` and `licenses/MIT.txt` record the MIT option. The
release ships the core source, our additions and `xemu/xemu-patches/`.
