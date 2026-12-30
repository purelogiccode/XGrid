# 0008 - Communicator microphone and earpiece enable/gain options

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/options.c`, `core/xbased/native/core/options.h`,
  `core/xbased/native/dev/communicator.c`
- Reason: Core2 launches the xbased Communicator for player 1 slot A, but
  xbased always opened both the system microphone and earpiece at full gain.
  The shell exposes microphone and earpiece enable switches and 0-200% gains
  for the headset; without a core side mapping those settings were ignored or
  their host devices were opened even when the user turned them off.

## Change

- Added xbased options `voicemic=0|1`, `voicemicgain=G`, `voiceear=0|1` and
  `voiceeargain=G`. They set the run-scoped `NC_VOICE_MIC`,
  `NC_VOICE_MIC_GAIN`, `NC_VOICE_EAR` and `NC_VOICE_EAR_GAIN` environment
  variables, which `nc_options_init` restores between runs.
- `communicator.c` reads the options when it opens its streams. A disabled
  microphone returns silence without opening the host recording device; a
  disabled earpiece drops outgoing packets without opening the playback device.
  Gains scale 16-bit mono samples with clamping. Both default to enabled at
  100% so existing runs are unchanged.
- No new dependencies or license changes.
