# 0011 - Presenter CRT mask kinds and per-filter look

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/hw/xbox/hle/vk/swapchain.h`
- Reason: xbased's built-in CRT shader always drew an aperture-grille mask.
  Core2 maps the shell's distinct CRT, CRT curved, CRT slot and CRT shadow
  filters to xbased's CRT look parameters, so the slot and shadow filters
  needed mask patterns of their own while the default look had to stay
  unchanged for existing callers.

## Change

- Added `hle_present_set_crt_mask(int mode)`: 0 keeps the aperture-grille
  stripes, 1 draws a staggered slot mask, 2 draws a shadow-mask dot triad.
  Out-of-range values clamp to 0..2, and mode 0 is the default, so xbased's
  existing output is unchanged when no mask kind is selected.
- `k_fs_crt` reads the mask kind from the push constant's previously unused
  `extra.x` slot (`pc.extra.x`); `hle_present_end()` fills it with
  `g_crt_mask` for the CRT pass instead of the CRT kind. The shader also gets a
  paired `K_FRAG_Y` for the Android rotated-window orientation. The aperture
  grille keeps xbased's original `int(fx) % 3` column rule; the slot mask
  shifts two columns every two rows and the shadow mask shifts two columns per
  row with alternating-row dots.
- The overlay scene cache key includes the mask kind, so a cover/blur refresh
  cannot keep a stale mask when only the mask kind changes.
- No new dependencies or license changes.
