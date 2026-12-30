# 0019 - Raw APU capture for video recording

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/out.c`,
  `core/xbased/native/dev/apu/apu_int.h`
- Reason: Core2 video recording needs the console's mixed audio alongside the
  MJPEG picture. xbased's only capture path was the startup-configured WAV
  backend, which cannot be started and stopped while a title is running and
  cannot run alongside live SDL playback.

## Change

- Added `nc_audio_record_start(path)` and `nc_audio_record_stop()` to the APU
  output. The capture writes raw 48 kHz 16-bit stereo PCM to a spool file while
  active; six-channel output is folded to stereo (front pair plus the centre and
  back pair at -3 dB, clamped). The existing WAV capture is unchanged and both
  may be active at once.
- `fill()` writes each drained block to the recording spool when active,
  including paused silence, under its own mutex so the audio callback never
  blocks on file layout changes.
- Core2 starts the spool with the first recorded frame and stops it when the
  recording finalizes, then resamples and muxes the captured PCM into the AVI.
- No new dependencies or license changes.
