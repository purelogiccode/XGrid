# 0014 - Presenter sharp-bilinear, bicubic, Lanczos, Scale2x and CAS filters

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/hw/xbox/hle/vk/swapchain.h`
- Reason: Core2 maps the shell's built-in presentation filter ids onto xbased's
  presenter. xbased's final blit only implemented bilinear, FSR 1.0, nearest,
  integer, CRT and the area-averaging path, so the shell's sharp-bilinear,
  bicubic, Lanczos, Scale2x and CAS filters were gated out for Core2.

## Change

- Extended the `HLE_UPSCALE_*` modes with `HLE_UPSCALE_SHARP_BILINEAR`,
  `HLE_UPSCALE_BICUBIC`, `HLE_UPSCALE_LANCZOS`, `HLE_UPSCALE_SCALE2X` and
  `HLE_UPSCALE_CAS`, and added matching window pipelines and warmed fragment
  shaders. The filters mirror the primary core's final-blit shaders over
  xbased's frame image: sharp-bilinear single fetch, four-tap separable
  Catmull-Rom bicubic and Lanczos-2, five-tap Scale2x/EPX and five-tap
  contrast-adaptive sharpening. Interpolating filters apply xbased's display
  ramp after the weighted sum; CAS applies the ramp to its taps before
  sharpening.
- `hle_present_end()` selects the matching pipeline for those modes when not
  averaged down, FSR, CRT or a shader preset, falling back to the bilinear
  pipeline if a pipeline failed to build. Bicubic, Lanczos, Scale2x and CAS use
  the nearest sampler (like the primary core's corresponding filters), while
  sharp-bilinear uses the linear sampler. Smooth 2D guest draws are enabled for
  the smooth filters and CAS but not for Scale2x.
- The path log names the active filter, and the new shaders are included in
  `hle_present_warm()` so the first use does not hitch.
- No new dependencies or license changes.
