# 0016 - Voice-processor worker count option

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/apu.c`,
  `core/xbased/native/core/options.c`
- Reason: Core2 maps the shell's **Voice workers** setting (0-16, 0 = auto) to
  xbased's voice-processor worker count. xbased only exposed this through the
  `NC_APU_WORKERS` environment variable, which is read with `nc_devenv()` and
  therefore compiled out in release builds, so a release Core2 could not apply
  the setting.

## Change

- Added `nc_apu_set_workers(int n)` in `apu.c`, clamping to 0-64 and updating
  `g_apu_config.num_workers`; 0 keeps the automatic CPU-count choice.
- Added the `workers=N` core option in `options.c`, calling
  `nc_apu_set_workers()`. Release builds' `config_init()` keeps the value when
  the debug environment override is absent.
- Core2's `--voice-workers N` option passes `workers=N` through the normal
  option application path before the APU starts; the shell advertises
  `audio-voice-workers` and maps the setting to the launch argument.
- No new dependencies or license changes.
