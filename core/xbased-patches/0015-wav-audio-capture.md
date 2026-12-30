# 0015 - WAV audio capture in the APU output

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/out.c`,
  `core/xbased/native/dev/apu/apu_int.h`
- Reason: Core2 maps the shell's **WAV capture** audio backend onto its APU.
  xbased's APU output only drained its 48 kHz 16-bit ring to an SDL stream (or
  a silent drain thread when no device opened), so it had no way to write the
  mixed output to a file.

## Change

- Added `nc_audio_set_wav(path)` and `nc_audio_close_wav()` to the APU output
  (`out.c`, declared in `apu_int.h`). The first run's `apu_out_open()` creates
  the WAV file and writes a 48 kHz 16-bit stereo RIFF header, or a 68-byte
  WAVE_FORMAT_EXTENSIBLE header with the 5.1 channel mask (FL FR C LFE BL BR)
  when the run has six channels. `fill()` appends each drained (or padded
  silent) block under a capture mutex, and `nc_audio_close_wav()` writes the
  final RIFF and data sizes and closes the file.
- `apu_out_fit_channels()` leaves the six-channel mix intact while WAV
  capture is active, so 5.1 runs produce a six-channel capture even when the
  output is discarded through the dummy SDL driver (matching the primary
  core's WAV backend).
- Core2's host adds `--audio-wav PATH`, selects a dummy SDL audio driver when
  no driver is set explicitly, and closes the capture at exit. The shell offers
  **WAV capture** on Core2 from the `audio-wav` manifest feature and maps the
  selected backend to `--audio-wav <working directory>/audio.wav`.
- No new dependencies or license changes.
