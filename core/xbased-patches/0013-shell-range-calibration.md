# 0013 - Shell-range display calibration

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/calib.h`,
  `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/tests/hle/CMakeLists.txt`,
  `core/xbased/tests/hle/test_calib.c`
- Reason: Core2 maps the shell's final-blit colour adjustments (brightness,
  contrast and saturation -100..100, gamma 50..300) onto xbased's calibration.
  xbased's calibration used its own -50..+50 model with a fifth-range
  brightness and a base-2 gamma/contrast curve, so Core2 divided the shell
  values by two: brightness was five times weaker than the primary core,
  contrast bottomed out at 0.5 instead of 0, and gamma above 200% was
  unreachable.

## Change

- `HleCalib` now uses the shell's ranges and formulas matching the primary
  core's final-blit shader: gamma applies `level^(100/gamma)`, contrast is
  `1 + contrast/100` around middle grey, brightness adds `brightness/100`,
  and saturation is `1 + sat/100` (0 grey to 2). Out-of-range fields clamp to
  their limits. A zero-initialised `HleCalib` (gamma 0) still means neutral so
  existing callers keep identity output.
- `cal_pack`/`cal_unpack` in `swapchain.c` pack the wider ranges into the
  existing 64-bit calibration key (brightness/contrast/saturation +100 and
  gamma -50, one byte each) and unpack an uncalibrated key as neutral.
- Core2 passes the shell's brightness/contrast/saturation/gamma directly to
  `hle_present_set_calib()` for both launch flags and live `DISPLAY COLOR`
  commands instead of halving them.
- Added `test_calib`, covering neutral identity, brightness/contrast/gamma at
  their endpoints and the primary formulas, saturation, limited RGB and pixel
  saturation.
- No new dependencies or license changes.
