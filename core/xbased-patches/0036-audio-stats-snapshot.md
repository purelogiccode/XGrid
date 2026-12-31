# 0036 - Snapshot the APU output ring for `STATS`

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/out.c`,
  `core/xbased/native/dev/apu/apu_int.h`, new
  `core/xbased/native/dev/apu/out_stats.h`
- Host integration: `core/xgrid2/xgrid_main.c`
- Reason: Core2's `STATS` snapshot reported SDL output as mode 1 ("WASAPI
  shared") and left the audio buffer, queued, period and underrun fields zero,
  even though xbased already maintains the output ring and counts short
  callbacks. The XGrid Activity page and Core2 overlays therefore showed
  misleading WASAPI labels and zeroed audio diagnostics for Core2.

## Change

- Add `nc_audio_get_stats()` and the small `NcAudioStats` snapshot struct in
  `out_stats.h`: whether the run's output ring is live, channel count, ring
  capacity in sample frames, queued frames, callback period frames and
  cumulative short callbacks (underruns).
- Keep cumulative callback/underrun totals in `out.c` alongside the existing
  per-interval debug counters; reset them when a run opens and at the run's
  end. Underrun counting is armed by the first full callback so the initial
  stream fill is not reported as starvation. The existing `apu_out_stats()`
  debug exchange behavior is unchanged.
- Declare the snapshot header from `apu_int.h`; no guest-visible behavior
  changes.

`STATS` now reports mode 4 (SDL output) with 48 kHz buffer/queue/period and
underrun counters when xbased's output ring is live, and the shell formats that
mode as SDL rather than WASAPI.
