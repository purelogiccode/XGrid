# Performance and frame pacing

XGrid's performance is mostly the core's performance. The Avalonia shell does
not receive, copy, filter or redraw the console picture, so shell tuning cannot
recover a slow emulator frame. The useful controls are renderer choice, internal
resolution, presentation pacing and host storage. On Linux, **Settings >
Integrations > Enable GameMode** requests Feral GameMode for the running
session when the library and daemon are installed.

## Start with the Activity page

Open **Activity** while the console runs. The header carries live lines:

- **Core statistics** from the core's `STATS` command: present rate, average
  frame time, guest flip rate, guest frame-time p95/p99 and 1% low, present
  lateness, the monitor refresh rate, the active Vulkan presentation and HDR
  modes, draw calls, cache counters, VRAM, the renderer and audio counters.
  The cache line shows shader and pipeline hits, misses, last compile time and
  LRU evictions; the audio line shows the backend mode (WASAPI on the primary
  core, SDL on Core2), frequency, buffer length, engine or callback period,
  queued frames and underruns; the input line shows the rolling
  shell-to-controller input delivery latency p50/p95/p99/max and sample count
  once any pad update has been polled; the primary line also shows the
  configured frame-rate limit and its resolved value when Auto is active.
- **Host load** sampled by the shell once a second: whole-host CPU, the shell
  process CPU share, its thread count and working set.

The same counters are in the core-drawn diagnostics and 5DO-style stats overlays;
the stats overlay adds rolling presented-frame p50/p95/p99/max, dropped frames
and a frame-time graph. The overlays are core features; they add no frame copy.
See [Display and filters](display.md).

The **Input** Activity line and the headless summary report the core's input
delivery latency: the delay between the shell publishing a changed pad record
and the core polling it into the emulated controller. It includes the shared
input write, the seqlock read and the core's polling cadence, and ignores
samples over one second as pauses. For a fixed-scene measurement that also
records startup, steady frame time, 1% low and peak core memory, run
`scripts/core-performance.ps1` (default baselines live under
`benchmarks/core-performance/`; see the development quality gates).

- A steady guest rate with low frame time means the host is keeping up.
- A guest rate below the title's target with high frame time means the renderer
  or host is the bottleneck.
- The presented rate follows new guest frames or surface updates; an unchanged
  picture is not re-presented, so a low presented rate alone does not mean
  dropped frames or a slow emulator.
- A high guest rate with stutter can be a pacing or storage problem rather than
  a rendering problem.

The overlay is a core feature. It is not a shell overlay and adds no frame copy.

## Maximum performance preset

**Settings → Graphics → Maximum performance** applies the highest-throughput
configuration in one step:

- 1x internal resolution and nearest texture filtering;
- host anisotropic filtering, FXAA, downsampling and the shader preset off;
- unlimited presented frame rate, frame skip on and vertical sync off;
- Immediate Vulkan presentation when the core offers Vulkan;
- SDR output and all core overlays off;
- CPU clock off (uncapped) and the core process at high priority.

Choose **Apply**, then **Save settings**. The preset only creates a draft; you
can change any field afterwards. **High-priority core** is also a separate
toggle, so you can keep the normal priority when XGrid shares the machine with
other heavy applications.

## Renderer

| Renderer | When to use it |
| --- | --- |
| **OpenGL** | Default and most compatible. Start here. |
| **Vulkan** | Only when the core reports it and the title is stable. |
| **NULL** | Headless or diagnostic runs with no picture. |

If a renderer is missing from the list, the core build was compiled without it.
XGrid records the effective choice in Activity. See
[Display and filters](display.md).

## Shader caches

Each title gets its own folder under `xemu/shader-cache/`, named by title id
plus the XBE timestamp and image size (`title-4D530004-11223344-00200000`) or,
when the certificate has no id, by the disc name and a stable hash that also
covers the XBE stamp. An updated executable therefore starts with a fresh
cache. OpenGL and Vulkan write their shaders and pipelines there.
The first session for a title compiles; later sessions reuse the files and only
build pipelines that are new. On OpenGL, cached programs are parsed, validated
and prewarmed in the background on a shared context, while one bounded worker
writes newly compiled binaries, so a warm launch avoids shader file I/O and
program loading on the render thread. Cache files carry a digest or are
validated and replaced atomically and are discarded when unreadable, so a
truncated or outdated file costs a rebuild rather than a failed launch. Deleting
a folder is safe; the next session recreates it.

Core2 caches its per-title SPIR-V packs, pipeline blobs and prebuild records
under `xemu/hle/hle_spirv/`, `hle_spirv-vk11/`, `hle_pipeline_cache/` and
`hle_pipelines/` (plus the legacy `hle_pipeline_cache.bin`). Those cache files
share the same 2 GiB budget, **Settings → Graphics** size and **Clear cache**
action, and **Game info** / Library per-title statistics and clear; other
scratch files under `hle/` are left alone.

The shell keeps the combined `shader-cache/` and Core2 HLE cache files under
2 GiB. When it grows past that budget, the oldest files are removed until the
cache reaches 80%, so a large library cannot fill the data folder.
**Settings → Graphics** shows the current combined size and a **Clear cache**
button. **Game info** shows the selected title's file count, size and last use,
a **This session** line with live shader and pipeline cache hits, misses,
compile times and evictions while that title runs, and **Clear this title**
removes only that title from both cores' caches; the global budget and trim
are unchanged. Expanding the cache panel reads the folders only, never the
game image. Activity shows the live cache line for any running title. There is
no separate pre-warm step: the first session writes the files and later
sessions reuse them, and the live counters show whether a title still pays for
misses.

## Internal resolution

**Internal resolution scale** multiplies the guest resolution before the final
blit. It is the first setting to lower when frames are slow.

- **1x** is the safe troubleshooting value.
- **2x** is a good quality/performance balance on a mid-range GPU.
- **4x and above** need a fast GPU and more VRAM, especially with CRT filters.
- A Vulkan shader preset runs a console-resolution prepass and every pass in
  the preset; prefer a simpler preset or the built-in filters if frame time
  rises.

The shell only passes the choice to the core. The core owns the render target.

## CPU clock cap

**Settings → System → CPU clock** optionally caps how fast guest instructions
execute, independent of the display and host speed. **Off** is the default and
leaves the emulated CPU uncapped. **Stock Xbox (733 MHz)** and **1.4 GHz
(modded)** cap instruction issue to the modelled console clock; this is useful
when a title's timing runs away on a fast host or when matching a modded-console
test. The timing model charges each guest instruction 1.45 Pentium III clock
cycles (1977 ps at 733 MHz, 1035 ps at 1.4 GHz), refilling a 4096-instruction
budget when the wall-clock deadline arrives. It does not change guest timers,
the Xbox TSC, the reported CPU frequency or the vblank clock, and when the host
cannot keep up the guest simply stays behind. The setting applies on the next
launch and has a per-title override; both cores implement it (Core2 requires
the manifest's `cpu-clock` feature). With the cap off there is no extra work in
the translated-block hot path.

## Presentation pacing

**Frame-rate limit** caps presented frames without changing the emulated
machine's clock. **Auto** is the default for new settings; it follows the
active display refresh and re-resolves when the display or fullscreen mode
changes, falling back to 60 fps while the refresh is unknown. **60 fps** is a
fixed real-time target on a 60 Hz display; **Unlimited** presents new guest
frames as fast as the host allows. The core does not re-present an unchanged
picture, so an idle or paused screen waits for the next guest frame, surface
update or capture/overlay refresh instead of spinning on duplicates. The
counters-only headless benchmark sink keeps the historical continuous
presentation pace so throughput comparisons remain available.
The Activity header and diagnostics overlay show the configured limit and the
resolved cap when Auto is active.

**Skip missed frames** is on by default and drops late presentation deadlines
instead of showing a burst of catch-up frames. It helps when a title cannot
quite hold the chosen limit and the burst makes stutter worse. It has no effect
while the limit is Unlimited.

**Vertical sync** is off by default for latency. Turn it on only if you see
tearing and prefer a stable scanout to the lowest input latency.

The game view badge and Activity page show the active limit and skip state.
Changes apply live through the control channel.

## Fast-forward

`Space` cycles fast-forward **4x → 8x → normal** while a game runs in the core
process. The core scales the guest virtual clock, the APU frame pace and the
vblank pace, so guest timers, the Xbox TSC and the picture run faster; the
presentation limit follows the multiplier and host audio is muted during
fast-forward. Returning to 1x keeps the virtual clock continuous, so timers and
audio resume at normal speed. A core-drawn speed badge shows **Fast-forward
x4**/`x8` and briefly **Normal speed (1x)** on return.

Fast-forward is limited by host CPU throughput as well as rendering. If it
feels slow, lower the internal resolution first when graphics-bound; a title
that already saturates single-core CPU emulation (CPU-bound gameplay) can only
run as fast as the host emulates it.

## Recording

The render thread submits frames to a persistent GPU capture ring without
waiting for the readback; H.264/AV1 encoding and container writes run on a core
worker. The core's runtime probe prefers NVENC, AMF, QSV or VideoToolbox
hardware encoding and falls back to x264, so recording costs much less CPU when
a supported encoder is available; the worker still converts the RGB frame to
NV12/I420 and writes the file. `STATS` reports the recording queue depth and
dropped frames. Lower the frame rate or video quality before lowering the
internal resolution when recording itself is the bottleneck. `F9` live
recording writes to disk; keep the recordings folder on local storage.

Video encoding never moves the picture into the shell, so it cannot improve or
bypass the core's rendering cost. See
[Video recording](recording.md).

## Storage

- Keep the HDD image, game images and screenshot folder on local storage.
- A network share or a sleeping USB drive can stall a save, a dashboard load or
  a snapshot write.
- A compressed image (CHD, CCI, ZAR) costs CPU during reads. The drivers keep a
  bounded decoded-block cache (up to 16 MiB, at most 256 blocks) and prefetch
  sequential blocks on a worker thread (two by default). Choose
  **Settings → System → Disc read-ahead** from 0 (off) to 4 blocks, or set
  `XGRID_MEDIA_READAHEAD` for a directly launched core. Random seeks cancel the
  queued prefetch and decode the requested block, so seeking stays exact. On
  Core2 the same setting maps 0 to read-ahead off and 1-4 to an 8/16/24/32 MiB
  xbased read-ahead window (default 2 = 16 MiB). Keep an ISO copy for
  performance comparisons.
- Save states write to the HDD image when it is writable, or to
  `xbox_snapshots.qcow2` otherwise. Keep free space available. A write briefly
  stops the guest while the core flushes the snapshot; the status bar and Save
  states page show an indeterminate pending state with elapsed seconds. Steady
  writes are usually a fraction of a second, while the first cold write or a
  slow disk can take longer.

## Network play

Network play adds lobby and bridge work but does not change the core's rendering
cost. If only the network session stutters:

- prefer **Direct** when both peers allow it;
- use **Relay only** when a direct path is unstable;
- check the Activity log for packet loss, DHCP or peer-frame errors.

See [Network play](network-play.md).

## Symptom guide

| Symptom | First action |
| --- | --- |
| Low frame rate everywhere | Lower internal resolution to 1x; try OpenGL. |
| Frame rate is fine but the picture stutters | Set 60 fps and enable **Skip missed frames**. |
| Tearing | Enable vertical sync, or accept the latency trade-off. |
| Long dashboard or save-state loads | Move the HDD image to an SSD. |
| Fast-forward is slower than expected | The host is already GPU-bound; lower the resolution. |
| Only compressed images are slow | Compare with an ISO to isolate the decoder. |
| Only network play stutters | Try Direct or Relay only and inspect Activity. |

## Related pages

- [Display and filters](display.md)
- [Audio](audio.md)
- [Save states](save-states.md)
- [Troubleshooting](../reference/troubleshooting.md)
