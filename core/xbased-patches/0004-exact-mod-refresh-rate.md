# 0004 - exact mod refresh rate

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/dev.h`, `core/xbased/native/dev/nv2a.c`,
  `core/xbased/native/core/mods.c`,
  `core/xbased/tests/native/core/mods_test.c`
- Reason: XGrid community mods accept a `refresh: <Hz>` hint from 20 to 480 Hz
  for a 60 Hz video mode, scaled proportionally for 50 Hz modes. xbased's
  original boot manifest rounded the rate to an integer 60 Hz multiple (1-4),
  so hints such as 30, 90 or 75 Hz were rounded or ignored.

## Change

- Added `nc_dev_nv2a_vblank_rate(unsigned hz)`, which stores the requested
  60 Hz-mode rate (clamped to 20-480 Hz, default 60) and computes the frame
  interval as `base * 60 / hz`. `nc_dev_nv2a_vblank_multiply()` keeps its
  multiplier behavior by translating it to the equivalent rate.
- `nc_dev_nv2a_refresh()` logs the scaled rate and resets the stored rate to
  60 Hz with the rest of the run state.
- The mods manifest parser calls `nc_dev_nv2a_vblank_rate(hz)` and logs the
  requested value; the native mods test stubs the new function.
- No new dependencies or license changes.
