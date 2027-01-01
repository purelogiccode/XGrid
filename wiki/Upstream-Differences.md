# xemu baseline differences

XGrid's core began as **xemu 0.8.139** and is now a custom enhanced and patched
core that evolves separately. The pristine baseline is
`References2/xemu-0.8.139`; the product source is `core/`. `References2/` is
read-only. This page is the historical baseline, not a commitment to track
upstream.

Full page: [XGrid core vs upstream xemu](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/upstream-differences.md)

## At a glance

| Area | Upstream | XGrid |
| --- | --- | --- |
| Process | Standalone `xemu` | Standalone `XGridCore.exe` / `xemu`, one process per session |
| Shell integration | None | Separate game-window focus, 4-pad input sink, filter/overlay, screenshots, recording/replay, playback, snapshots, disc and memory-unit requests; token-authenticated control channel |
| Media | ISO/XISO | ISO/XISO, CHD, CCI, ZArchive and extracted game folders with XGD offset detection |
| Renderers | OpenGL, Vulkan, NULL | OpenGL, Vulkan, NULL; Vulkan keeps disk-backed SPIR-V and pipeline caches |
| Picture controls | DAC palette and gamma only | Final-blit brightness, contrast, saturation, gamma, FXAA, downsampling, integer scaling, signed overscan, per-edge cropping, host anisotropic filtering and optional Vulkan librashader shader presets |
| Input | SDL | Plus shell pads and their XID rumble return path, per-port XID controller types (Steering wheel, Light gun, Steel Battalion controller, Controller S), light-gun/SBC pointer aim, `.xgin` input recording/replay, Chihiro JVS, guns and cards |
| Memory cards | No host API | XMU attach/detach/list over the control channel, plus shell-side FATX create, browse, import/export, folders, rename and delete |
| Tooling | None | RAM-only guest memory read/write and polling hash over the control channel, plus core-side input recording and replay |
| Speed | Upstream run loop | Pause/step and 1–8× fast-forward clock with a core speed badge |
| Save states | Core snapshot UI | Shell slots + session state over the control channel |
| Machines | Xbox | Plus Sega Chihiro |
| EEPROM | Fixed North America/NTSC-M generation | Region, language, video standard, video/audio flags and DVD region applied in place; auto region from the disc certificate; per-title video flags in the shell |
| Audio | QEMU backends | Plus WASAPI (including shared-mode latency), DirectSound GUIDs, optional 5.1 surround output and `-audio-drivers` probe |
| Xbox Live Communicator | USB device source present but not attached | Peripheral type `2` on a controller expansion slot, `[audio.xblc]` microphone/earpiece enable and gain, lazy host streams and 1 ms frame sample pacing |
| Build | Upstream Meson tree | `xgrid_vulkan` option and Windows ARM64 fixes |

## Native additions

- `core/xgrid-core/abi/` - core operations behind the command handlers: playback,
  save states, discs, memory units, host audio, guest memory and statistics;
  there is no exported C entry point.
- `core/xgrid-core/block/` - `xgridiso`, `xgridchd`, `xgridcci`, `xgridzar`,
  `xgridfolder`, the shared ZArchive and folder readers, the shared XDVDFS
  synthesizer, shared XDVDFS/XGD detection and community mod overlays.
- `core/xgrid-core/cheats/` - per-title scripted cheat parsing, conditions,
  pointer chains and core-side runtime execution.
- `core/xgrid-core/trainers/` - per-title `.etm`/`.xbtf` console trainer
  parsing, `.xbtf` unscrambling and XBE section injection before the title's
  entry point.
- `core/xgrid-core/textures/` - shared PNG/DDS replacement texture pack loader,
  canonical Xbox format decode, FNV-1a texture identity, mip generation and
  canonical PNG dumps used by both cores, backed by vendored stb_image 2.30 and
  stb_image_write 1.16.
- `core/xgrid-core/media/` - direct media readers, XDVDFS/XBE/FATX identity
  parsing, the one-thread media worker, the probe cache and Xbox DVD
  authentication.
- `core/xgrid-core/display/` - core-side presentation filters, colour and geometry adjustments, CRT beam subframe scheduling, the headless `XGDS` frame sink, the asynchronous capture-lease contract, guest VGA/vblank timing helpers and PVIDEO overlay decoding and reset.
- `core/xgrid-core/input/` - four-port `XGDI` input sink (version 5 records with the shell publish timestamp and a rolling shell-to-controller delivery latency window) with a core-to-shell mouse motion/button record and capture request flag, `.xgin` input recorder and frame-aligned replayer, XID gamepad/light-gun/Steel Battalion report builders and light-gun aim/reload state.
- `core/xgrid-core/control/` - token-authenticated loopback control channel for the separate-process host.
- `core/xgrid-core/memory/` - RAM-only guest physical memory read/write and polling hash.
- `core/xgrid-core/record/` - H.264 MP4 writer with x264, MJPEG AVI fallback, PCM audio,
  asynchronous capture leases, the recording encoder and one bounded encode worker.
- `core/xgrid-core/thirdparty/` - libchdr 0.3.0, libCCI 0.1,
  stb_image 2.30, stb_image_write 1.16, librashader 0.12.0 C headers (MIT; optional runtime
  MPL-2.0 loaded dynamically, not linked) and the bundled libretro CRT shader
  presets under `core/xgrid-core/presets/`.
- host `x264` - optional H.264 encoder for MP4 recording; without it the core
  writes MJPEG AVI.
- `core/hw/xbox/chihiro/` — 34-file Chihiro port: machine, media board, DIMM,
  JVS, card readers, drive boards, netboard, 8051/MIPS/V850/PIC/AN2131/DES.
- `core/hw/xbox/nv2a/pgraph/vk/cache.c` - verified on-disk Vulkan pipeline and SPIR-V cache.
- `block/blkmemory.c` — Chihiro DIMM memory-backed block driver.

## Upstream files changed

The patch record is `core/xemu-patches/0007`-`0272`:

| Patch | Area |
| --- | --- |
| 0007 | Historical in-process host, thread stack, `sigsetjmp` shim, library mode, DLL (shims reverted by 0116) |
| 0008 | Shell pads on every port the keyboard did not take |
| 0009 | Vblank fast-forward |
| 0010 | Core-side presentation filter and FPS overlay |
| 0011 | DXGI exit cleanup |
| 0012 | Guest virtual-clock scale |
| 0013 | Direct3D 11 renderer and shader cache |
| 0014 | Core-side screenshot request |
| 0015 | WGL/DXGI interop presentation |
| 0016 | Disc driver selection |
| 0017 | DirectSound device GUID and audio probe |
| 0018 | Sega Chihiro machine and cabinet devices |
| 0019 | Snapshot path skips non-snapshot devices |
| 0020 | Frame pacing, full-target clear and presentation edge clamp |
| 0021 | Meson option introspection from the build directory |
| 0022 | Keep the patch record tracked and ignore wrap-hash sidecars |
| 0023 | Verify the `dsp56300` release archive SHA-256 |
| 0024 | Dedicated Xbox/Chihiro snapshot store |
| 0025 | Chihiro gamepad map and dead zones |
| 0026 | Sharp-bilinear, curved-CRT, bicubic and Lanczos filters |
| 0027 | Scale2x, CRT masks, CAS and FSR 1.0 |
| 0028 | Windows ARM64 link line and AArch64 context path |
| 0029 | Windows ARM64 CRT `setjmp`/`longjmp` |
| 0030 | Omit the compatibility reporter on Windows ARM64 |
| 0031 | Core picture sampling for H.264 MP4 / MJPEG AVI recording and  |
| 0032 | Configurable EEPROM region, language and video-standard profile |
| 0033 | Keep fast-forward working through the Chihiro input hook |
| 0034 | Return XID rumble from shell-bound pads through the input sink |
| 0035 | Persist the Vulkan pipeline cache and generated SPIR-V modules |
| 0036 | Final-blit colour adjustments, integer scaling and overscan cropping |
| 0037 | D3D11 sampler anisotropy from `TEXCTL0` |
| 0038 | Start and stop the separate-process control channel |
| 0039 | Allow the experimental 256 MB `sys.mem_limit` value |
| 0040 | Report memory-unit bind/unbind and restore cards on shell-bound pads |
| 0041 | Feed the APU's mixed audio to the video recorder |
| 0042 | POSIX shell for the xemu version header |
| 0043 | WASAPI audio backend and priority |
| 0044 | Capture the XBE title before a snapshot and refresh GL surfaces after a load |
| 0045 | Yield the APU lock between DSP frames on a slow host |
| 0046 | Mute the APU monitor stream for the null and WAV sinks |
| 0047 | Feed the APU mix to the selected QEMU audio backend |
| 0048 | Rename the standalone core branding to XGridCore |
| 0049 | Write GL shader caches atomically |
| 0050 | Put OpenGL and Vulkan caches under the per-title directory |
| 0051 | Ignore point-size writes inside a `BEGIN/END` block |
| 0052 | Reorder inline UB_D3D vertex colours from BGRA to RGBA |
| 0053 | Read GL texture uploads at byte alignment for narrow formats |
| 0054 | Scale programmable point sprites at the shared `gl_PointSize` assignment |
| 0055 | Flip point-sprite texture coordinates to match the guest orientation |
| 0116 | Remove the library-mode run parameter and the dormant thread-stack and `sigsetjmp` shims |
| 0117 | Size the Chihiro `/dev/input` path buffer for a full dirent name (sanitizer warning) |
| 0118 | Measure GL shader and Vulkan pipeline compile time for `STATS` |
| 0119 | Add the encode queue to the recording test targets |
| 0120 | Add the WASAPI shared-mode latency option and the `IAudioClient3` low-latency path |
| 0121 | Reuse a Vulkan readback ring and a GL capture framebuffer with a PBO ring |
| 0122 | Gate WASAPI refills on the low-latency engine event |
| 0123 | Add the Vulkan presentation-mode choice with per-surface fallback |
| 0124 | Enable the swapchain-colorspace extension and add HDR10 output |
| 0125 | Add scRGB 16-bit linear HDR output with HDR10 fallback |
| 0126 | Cache the SDL display refresh rate for the statistics snapshot |
| 0127 | Show the monitor refresh rate in the diagnostics overlay |
| 0128 | Skip zero-extent swapchains and initialize the overlay placeholder layout |
| 0129 | Expose the resolved presentation and HDR modes to `STATS` |
| 0130 | Enable present-id/wait VRR pacing with two frames in flight |
| 0131 | Show the presentation and HDR modes in the diagnostics overlay |
| 0132 | Clip the Vulkan blit to the letterboxed picture rectangle |
| 0133 | Compact the diagnostics overlay to eight short lines |
| 0134 | Choose the Vulkan fan topology from the current primitive mode |
| 0135 | Bound OpenGL snapshot-load memory by invalidating the VRAM caches |
| 0136 | Keep the core overlay inside the pillarboxed picture |
| 0137 | Add a clip/soft HDR tone-map with a soft highlight roll-off |
| 0138 | Add a machine-less media service mode |
| 0139 | Skip unchanged OpenGL uniform uploads |
| 0140 | Retire OpenGL ZPASS reports when their query results are ready |
| 0141 | Bind only texture stages the pixel shader samples |
| 0142 | Publish the ZPASS report block atomically and set done |
| 0148 | Fall back to nearest when the FSR intermediate target cannot be created |
| 0149 | Use thread-safe `localtime` for screenshot timestamps and the Chihiro RTC |
| 0150 | Remove the redundant Chihiro filesystem access check |
| 0151 | Port the xemu 0.8.140 swizzle test hardening |
| 0152 | Accept gzip-encoded macOS library indexes |
| 0153 | Move the SDL3 fallback wrap to 3.4.22 |
| 0154 | Turn a lost Vulkan device into a renderer event and clean exit so the shell restarts with OpenGL |
| 0155 | Record the active renderer and graphics device for the core diagnostics snapshot |
| 0170 | Move recording to asynchronous capture-ring leases so the render thread neither allocates nor waits per sample |
| 0174 | Repair fast-forward virtual-clock continuity and host timer pacing, pace the APU at virtual speed with host audio muted and the APU lock released across voice workers, cycle Space through 4× → 8× → 1×, coalesce speed requests, and add the core-drawn speed badge |
| 0175 | Port the xemu 0.8.141 NV2A updates: GL/Vulkan logic ops, YB16YA16 textures, degenerate primitive suppression, vertex-shader context constants, Vulkan occlusion queries, compute workgroup sizing, uniform copy and glslang 16.7.0 |
| 0180 | Add Auto frame-limit resolution from the active display refresh with display/fullscreen refresh re-reads, shader/pipeline cache hit, miss, compile and eviction counters, and atomic WASAPI underrun accounting |
| 0182 | Answer Xbox DVD authentication: MODE SENSE(10) page `0x3e` and READ DVD STRUCTURE security sector, plus the native unit test |
| 0183 | Fill cold guest RAM with a non-zero pattern (`0xcd`) instead of zero |
| 0184 | Complete the Xbox DVD security challenge/response flow: per-drive MODE SELECT(10)/MODE SENSE(10) page `0x3e` state, the encrypted synthetic Sphinx challenge table and DMA/PIO data-out handling |
| 0185 | Derive the guest vblank interval from the VGA CRTC vertical total (50 Hz for 625-line PAL50 modes, 60 Hz otherwise) |
| 0186 | Port NV2A watchlist edge fixes: late `NO_OPERATION` trap synchronization, draw-array provoking element, combiner destination clamping and PVIDEO input-edge clamping |
| 0187 | Implement PVIDEO overlay 1 from the second overlay register set in the OpenGL and Vulkan display paths, sharing the color key and invalidating both overlay scanline ranges |
| 0188 | Implement hardware exceptional-value rules in programmable vertex shaders: vectorized MAC arithmetic, sign-magnitude comparisons, ARL bounds, RCP/RCC/RSQ special values and conditional EXPP/LOGP/LIT approximation tables |
| 0189 | Remove the PVIDEO `SIZE_IN` `0xFFFFFFFF` implicit stop so the input size derives from `SIZE_OUT` and `DS_DX`/`DT_DY`, store `NV_PMC_ENABLE`, and reset PVIDEO when its enable bit is cleared |
| 0190 | Implement class `0x19` image-blit clip rectangles, fixed-function depth clipping against `SET_CLIP_MIN`/`MAX`, and legacy `CLAMP_OGL` border-color edge blending |
| 0192 | Pool OpenGL Z-pass query objects and grow the active-query array geometrically instead of allocating and reallocating per draw |
| 0193 | Replace OpenGL flip-time and display-publication `glFinish` waits with shared-context fences consumed before sampling and readback |
| 0195 | Add the core-drawn 5DO-style stats overlay: rolling presented-frame cadence window, nearest-rank percentiles, dropped-frame count, stage/audio/host lines and a frame-time graph with target and late-frame markers |
| 0234 | Add signed overscan, per-edge cropping, FXAA, GPU box downsampling and host-forced anisotropic filtering in the core OpenGL and Vulkan presentation paths |
| 0235 | Add optional librashader Vulkan shader presets with preset path/parameters, DAC/crop/overscan prepass and fallback to the built-in filter |
| 0236 | Publish the rolling presented-frame cadence through the core overlay atomics for `STATS` version 10 |
| 0237 | Define Vulkan graphics-pipeline-library types when building against older headers |
| 0238 | Cast the `g_build_filename` varargs sentinel when opening librashader |
| 0239 | Allocate the pgraph LRU test fixture on the heap for Windows ARM64 stack limits |
| 0240 | Cache the Windows QPC nanoseconds-per-tick multiplier and split fallback |
| 0241 | Replace the Windows short-poll spin with a hybrid waitable-timer sleep and final spin |
| 0242 | Size per-CPU TLB arrays for the i386 target's eight MMU modes |
| 0243 | Add single-page dirty-bitmap fast paths in `system/physmem.c` |
| 0244 | Give each APU voice worker its own condition and wake only queued workers |
| 0245 | Optimize the DSP 56-bit multiply and cache resolved handlers per PRAM address |
| 0246 | Fix multi-pass Vulkan presentation flip flags and positive-overscan preset footprint |
| 0247 | Publish presented-frame cadence through a seqlock for coherent `STATS` reads |
| 0248 | Use `NtDelayExecution` for the Windows poll wait instead of a per-thread timer handle |
| 0249 | Masked EEPROM video/audio flags and DVD-region profile fields |
| 0250 | Route extracted game folders to the `xgridfolder` block driver and register the folder test |
| 0251 | Attach the Xbox Live Communicator as peripheral type `2` on controller expansion slots, add `[audio.xblc]` microphone/earpiece enable and gain settings, lazy host audio opens, 1 ms frame sample pacing with silence fill, bounded queues and AGC acceptance |
| 0252 | Add steering-wheel, light-gun and Steel Battalion XID devices with their report sizes, exact pointer aim and calibration acceptance, new port driver names, and XID/light-gun tests |
| 0253 | Schedule librashader subframes for the CRT beam simulator and register the subframe unit test |
| 0254 | Add six-channel `[audio] surround` output through the APU monitor ring, mixer and audio backends with stereo fallback, and register the mixeng test |
| 0255 | Title the separate core window `Console` |
| 0256 | Keep capture readbacks from overwriting the pointer viewport, publish the Vulkan viewport, bound XBLC capture packets and queue, fix mono volume scaling, and complete the SBC fallback mapping |
| 0257 | Add click-to-capture relative mouse mode for the core game window when the shell's mouse bindings ask for it |
| 0258 | Canonicalize the explicit `XGRID_LIBRASHADER` runtime path and require an existing regular file before loading it |
| 0259 | Add the optional CPU clock cap (`[perf] cpu_clock = 'off'|'stock'|'boost'`) and its TCG instruction-budget pacing path |
| 0260 | Wrap the snapshot VM-state stream in XGrid's versioned compressed container with a SHA-256 header; older raw snapshots still load, and snapshot listing reads the backing qcow2 file |
| 0261 | Add NV2A texture-pack identity and OpenGL/Vulkan replacement RGBA8 texture and mip-chain substitution |
| 0262 | Mount direct Chihiro cue/bin, CHD, ZIP and XBOXOG ISO sources in the core with no converted cache, and register the source-mount test |
| 0263 | Bound APU voice-list walks, run GP/EP through a shared per-frame DSP budget, and feed and pace the selected QEMU audio backend for headless WAV/Null capture |
| 0264 | Apply the console EEPROM profile, including surround/AC-3 flags, to an existing Chihiro `chihiro_eeprom.bin` |
| 0265 | Run GP/EP under a dedicated DSP lock, release the BQL while APU MMIO waits, and inline the DSP interpreter's hot arithmetic/addressing/data-space helpers so surround microcode stays real time |
| 0272 | Allow paused/restore run-state transitions so loading a snapshot while paused notifies devices and keeps the guest paused |

167 existing source/build files are changed; `ui/xemu-input.c` carries
the largest share because of Chihiro JVS, gun, card and force-feedback input.

## What did not change

- The Xbox machine, QEMU TCG, MCPX/APU/ACI, IDE, USB, SMBus and retail boot chain
  remain upstream except for the Chihiro hooks, the XID controller types
  (`0252`), the cold-RAM pattern (`0183`), the optional CPU clock instruction
  budget (`0259`), the versioned snapshot wrapper (`0260`), the APU voice/DSP
  pacing and locking fixes (`0244`, `0245`, `0263`, `0265`), the EEPROM profile
  fields and Chihiro profile application (`0249`, `0264`),
  the IDE/ATAPI DVD authentication and challenge commands (`0182`, `0184`),
  the NV2A vblank/trap/timing fixes (`0185`, `0186`), PVIDEO overlay 1
  (`0187`), the PVIDEO `SIZE_IN` derivation and overlay reset (`0189`), the
  programmable vertex-shader exceptional-value rules (`0188`), and the NV2A
  clip, depth-clipping and `CLAMP_OGL` updates (`0190`).
- OpenGL and Vulkan keep their upstream paths; the Windows-only Direct3D 11 backend has been removed.
- XBE, XDVDFS, FATX and the upstream snapshot format are unchanged.
- The standalone core binary still exists and has no in-window UI.

## Baseline and verification

- `pwsh -File scripts/core-baseline.ps1` checks the version/commit baseline.
- `pwsh -File scripts/build-native-xemu.ps1` builds the Windows core.
- `bash scripts/build-native-xemu.sh` builds the Linux core.
- See [Core lineage and upstream](https://github.com/purelogiccode/XGrid/blob/master/docs/development/xemu-upstream.md).

Compare a file without touching either tree:

```powershell
git diff --no-index -- References2/xemu-0.8.139/hw/xbox/xbox.c core/hw/xbox/xbox.c
```
