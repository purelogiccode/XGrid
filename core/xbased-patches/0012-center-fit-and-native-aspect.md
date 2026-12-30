# 0012 - Center fit mode and native aspect ratio

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/fit.c`,
  `core/xbased/hw/xbox/hle/vk/fit.h`, `core/xbased/tests/hle/test_fit.c`
- Reason: Core2 maps the shell's fit mode and aspect ratio settings onto
  xbased's presenter. xbased's fit path only scaled the picture to the window,
  so the shell's **Center** fit mode (one frame line per window pixel instead
  of window scaling) and **Native** aspect ratio (the frame's own pixel shape
  rather than the TV 4:3/16:9 shape) had no equivalent.

## Change

- Added `center` and `frame_h` fields to `HleFitIn`. When `center` is set and
  `shape > 0`, `hle_fit()` keeps the picture's cropped aspect at `frame_h` lines
  tall with one line per window pixel, centered and clipped by the window; crop
  zooms inside that footprint and overscan cuts its edges without growing it.
  `hle_fit_whole()` ignores center fit so integer scaling still overrides it.
- Center fit uses the frame's cropped shape (`frame * w / h`) and does not
  apply the 10x11 auto-fill line trim, since it is not filling the window.
  `hle_fit()` caps the vertical sight to the window when a centered picture is
  taller than the window.
- `test_fit` covers centered 4:3/16:9/native shapes, cropping, overscan, a
  picture larger than the window, and integer scaling taking precedence.
- No new dependencies or license changes.
