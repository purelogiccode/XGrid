# 0017 - SDL playback device option

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/out.c`,
  `core/xbased/native/dev/apu/apu_int.h`, `core/xbased/native/core/options.c`
- Reason: Core2 uses SDL for live host audio, and the shell's **Output device**
  setting had no equivalent: xbased always opened
  `SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK`, so Core2 launch validation rejected an
  audio device name.

## Change

- Added `nc_audio_set_device(name)` and the `audio-device=NAME` core option.
  `out.c` resolves the name case-insensitively against SDL's playback device
  list (`SDL_GetAudioPlaybackDevices`/`SDL_GetAudioDeviceName`); an unknown
  name logs a fallback, and an open failure on the chosen device retries the
  system default. An empty name keeps the system default.
- 5.1 channel fitting uses the selected device's format, so a chosen stereo
  device still folds the six channels to stereo while capture keeps the six
  channel WAV path.
- Core2's host adds `--audio-device NAME` and passes `audio-device=NAME` through
  the normal option path. The shell advertises `audio-device`, shows the
  free-form device name for Core2's SDL/Auto backends, gates it in the launch
  plan, maps it to `--audio-device`, and rejects a device with the Null or WAV
  capture backends.
- No new dependencies or license changes.
