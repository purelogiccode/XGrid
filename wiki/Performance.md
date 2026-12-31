# Performance and frame pacing

The core owns the picture; the shell does not add per-frame work. Tune the core,
not the Avalonia layout. On Linux, **Settings > Integrations > Enable GameMode**
requests Feral GameMode while a console session runs when it is installed.

## Measure first

Enable **Settings → Graphics → Frame-rate overlay** (or **View → FPS Overlay**).
For a deeper look, enable **Diagnostics Overlay** to compare the guest flip rate
with the output presentation rate and display refresh, guest frame-time
p95/p99 and 1% low, present lateness, draw calls, cache counters, VRAM, audio
counters and the core process's host CPU. **Stats Overlay** adds the 5DO-style
panel at the top left with rolling presented-frame p50/p95/p99/max, dropped
frames, cadence and a frame-time graph. **Overlay detail** adds a frame-time
graph (Standard) or both a frame-time and frame-rate graph (Full) to
diagnostics; **Overlay corner**, **scale**, **opacity**, **update interval**
and **margin** place the panel. The same counters and host load appear in the
Activity header, including shader and pipeline cache hits, misses, compile time
and evictions, audio buffer/period/queued/underrun counters (WASAPI on the
primary core, SDL on Core2), the rolling
shell-to-controller input delivery latency line and the resolved frame-rate
limit. Input delivery latency measures the time from the shell publishing a
changed pad record to the core polling it into the emulated controller,
ignoring samples over one second as pauses. A low guest rate with high frame
time means the renderer or host is the bottleneck. A good guest rate with
stutter suggests pacing or storage.

The headless summary JSON also reports `inputLatencySamples` and
`inputLatencyP50Ms`/`P95Ms`/`P99Ms`/`MaxMs` when pad updates were sampled. For
a fixed-scene run that also records startup, steady frame time, 1% low and peak
core memory, use `scripts/core-performance.ps1`; its reference baselines live
under `benchmarks/core-performance/` in the repository.

## Maximum performance preset

**Settings → Graphics → Maximum performance** applies 1x resolution, nearest
filtering, no anisotropic filtering, FXAA, downsampling or shader preset,
unlimited frames, no vertical sync, HDR, overlays or CPU clock cap, Immediate
Vulkan presentation and a high-priority core. Choose **Apply**, then **Save settings**.
**High-priority core** is also a separate toggle.

## Renderer

Use **OpenGL** first. **Vulkan** is offered only when the
core reports them. **NULL** is headless. Missing entries mean the build was
compiled without that backend.

Each title has its own `xemu/shader-cache/<title>/` folder for OpenGL and Vulkan
shaders and pipeline caches. The folder key includes the XBE
timestamp and image size, so an updated executable starts with a fresh cache.
The first session compiles; later sessions reuse the files. A damaged or
outdated cache file is ignored and rebuilt, and deleting the folder is safe.
Core2 keeps its per-title SPIR-V packs, pipeline blobs and prebuild records
under `xemu/hle/hle_spirv/`, `hle_spirv-vk11/`, `hle_pipeline_cache/` and
`hle_pipelines/` plus the legacy `hle_pipeline_cache.bin`. Those files share the
same budget, **Settings → Graphics** size and **Clear cache** action, and the
**Game info** / Library per-title statistics and clear; other scratch files
under `hle/` are untouched. The shell trims the oldest files when the combined
cache exceeds 2 GiB, stopping at 80% of the budget. **Game info** adds a
**This session** line with live shader and pipeline cache hits, misses, compile
times and evictions while that title runs; Activity shows the same cache line
for any running title. On
OpenGL, cached programs are prewarmed in the background on a shared context and
one bounded worker writes updated binaries, so warm sessions do not load shader
files on the render thread. The OpenGL core also remembers each program's
texture sampler setup and a bounded set of recent uniform uploads, so switching
between recently used shaders avoids repeated driver lookups and re-uploads of
unchanged vertex-shader values.

## Internal resolution

Lower **Internal resolution scale** first when frames are slow:

- 1x for troubleshooting;
- 2x for a quality/performance balance;
- 4x and above need a fast GPU and more VRAM;
- Vulkan shader presets add a prepass plus the preset's own passes, so try a
  simpler preset or the built-in filters if frame time rises.

## CPU clock cap

**Settings → System → CPU clock** caps guest instruction issue to **Stock Xbox
(733 MHz)** or a **1.4 GHz (modded)** console clock, or leaves it **Off** (the
default, uncapped). The timing model charges 1.45 Pentium III cycles per guest
instruction (1977 ps at 733 MHz, 1035 ps at 1.4 GHz) and refills a
4096-instruction budget when the wall-clock deadline arrives. Guest timers, the
TSC, the reported CPU frequency and the vblank clock are unchanged; a slower host
simply falls behind. Applies on the next launch and is available per title.
Both cores implement it, with Core2 gating it on the manifest's `cpu-clock`
feature; the cap off adds no work to translated blocks.

## Pacing

- **Frame-rate limit**: **Auto** is the default for new settings; it follows
  the active display refresh and re-resolves on display or fullscreen changes
  (unknown refresh falls back to 60 fps). **60 fps** is a fixed real-time
  target; **Unlimited** presents new guest frames as fast as the host allows
  and waits instead of re-presenting an unchanged screen. The guest clock is
  unchanged. The counters-only headless benchmark keeps the continuous
  presentation path.
- **Skip missed frames**: on by default; drops late deadlines instead of
  showing a catch-up burst when an effective limit is set. Use it when a title
  cannot quite hold the limit.
- **Vertical sync**: off by default for latency; enable only to stop tearing.

**Hard FPU emulation** and **Cache shaders to disk** are on by default under
**Settings → System → Emulator**; turn them off only when troubleshooting an
emulation or cache problem. **Preferred Vulkan GPU** under
**Settings → Graphics** selects a physical device by exact name on multi-GPU
systems; empty picks the first compatible GPU. **CPU clock** starts at Off
(uncapped); choose Stock Xbox (733 MHz) or 1.4 GHz (modded) to cap guest
instruction issue.

The core applies pacing live through the control channel. Activity and the
diagnostics overlay show the configured limit and any resolved Auto cap.
Short device-timer deadlines sleep on a waitable timer and spin only the final
fraction of a millisecond on Windows, so timer accuracy and frame pacing stay
the same without busy-spinning a CPU core between deadlines.

## Recording

The render thread submits frames to a persistent GPU capture ring without
waiting for the readback; H.264/AV1 encoding and container writes run on a core
worker. The core prefers NVENC, AMF, QSV or VideoToolbox hardware encoding via
a runtime probe and falls back to x264, reducing CPU cost when a supported GPU
encoder is available. `STATS` reports the recording queue depth and dropped
frames. Lower the recording frame rate or video quality when encoding itself is
the bottleneck. See [Video recording](Recording).

## Storage and network

Keep the HDD image and game images on local storage. Compressed images cost CPU
during reads through a bounded decoded-block cache (up to 16 MiB, at most 256
blocks) with a background sequential read-ahead worker (two blocks by default).
Choose **Settings → System → Disc read-ahead** from 0 (off) to 4 blocks, or set
`XGRID_MEDIA_READAHEAD` for a directly launched core; random seeks cancel the
queued prefetch and always decode the requested block. On Core2 the same setting
maps 0 to read-ahead off and 1-4 to an 8/16/24/32 MiB xbased read-ahead window
(default 2 = 16 MiB). Snapshot writes briefly stop the guest while the
core flushes the store; the status bar and Save states page show an
indeterminate pending state with elapsed seconds. Compare with an ISO when
isolating a slowdown. Network play adds
bridge and lobby work but not rendering cost; try **Direct** or **Relay only**
when only a session stutters.

## Symptom guide

| Symptom | First action |
| --- | --- |
| Low frame rate everywhere | 1x scale; try OpenGL. |
| Good rate, stuttery picture | 60 fps + **Skip missed frames**. |
| Tearing | Enable vertical sync. |
| Slow dashboard/save loads | Move the HDD image to an SSD. |
| Fast-forward slow | Host is GPU-bound; lower resolution. |
| Frame rate drops after enabling replay | Lower the replay frame rate, video quality or length, or turn  off. |

## More

- [Display and filters](Display-and-Filters)
- [Performance guide](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/performance.md)
- [Troubleshooting](Troubleshooting)
