# Performance and frame pacing

The core owns the picture; the shell does not add per-frame work. Tune the core,
not the Avalonia layout.

## Measure first

Enable **Settings → Graphics → Frame-rate overlay** (or **View → FPS Overlay**).
A low frame rate with high frame time means the renderer or host is the
bottleneck. A good frame rate with stutter suggests pacing or storage.

## Renderer

Use **OpenGL** first. **Vulkan** and **Direct3D 11** are offered only when the
core reports them. **NULL** is headless. Missing entries mean the build was
compiled without that backend.

## Internal resolution

Lower **Internal resolution scale** first when frames are slow:

- 1x for troubleshooting;
- 2x for a quality/performance balance;
- 4x and above need a fast GPU and more VRAM.

## Pacing

- **Frame-rate limit**: 60 fps is a fixed real-time target; Unlimited presents as
  fast as the host allows. The guest clock is unchanged.
- **Skip missed frames**: drops late deadlines instead of showing a catch-up
  burst. Use it when a title cannot quite hold the limit.
- **Vertical sync**: off by default for latency; enable only to stop tearing.

An in-process core applies pacing live. A separate core process receives the
values at launch, so relaunch after changing them.

## Storage and network

Keep the HDD image and game images on local storage. Compressed images cost CPU
during reads; compare with an ISO when isolating a slowdown. Network play adds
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

## More

- [Display and filters](Display-and-Filters)
- [Performance guide](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/performance.md)
- [Troubleshooting](Troubleshooting)
