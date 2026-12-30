# 0024 - HDR10 and scRGB output

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/hw/xbox/hle/vk/swapchain.h`,
  `core/xbased/hw/xbox/hle/vk/vkdev.c`
- Reason: xbased's presenter always selected an 8-bit SDR swapchain, so Core2
  could not offer the shell's HDR output settings. The shell rejected HDR
  launches for Core2.

## Change

- Enabled `VK_EXT_swapchain_colorspace` on the Vulkan instance when the loader
  exposes it, so surfaces can report HDR10 and scRGB formats.
- Added `hle_present_set_hdr(mode, paper_white_nits, peak_white_nits,
  tone_map)` and `hle_present_get_hdr_mode()` (mode 0 SDR, 1 HDR10 BT.2020 PQ,
  2 scRGB linear sRGB). The presenter checks the Windows advanced-colour state
  for the game window's monitor, selects an HDR10 or HDR10/16-bit-float scRGB
  swapchain with scRGB -> HDR10 -> SDR fallback, and logs the active `hdr`
  mode and swapchain format.
- While HDR is active, the existing window passes, shader presets, colour
  calibration, CRT filters, overlays and OSD draw into an SDR RGBA8 window
  image, and a new final presenter shader encodes it to the HDR swapchain
  (BT.2020 PQ for HDR10, linear sRGB at 80 nits for scRGB) with paper-white
  mapping, peak clipping or a soft-knee highlight roll-off. Screenshots,
  recording, frame hashes and headless captures copy the SDR image unchanged.
- Overlay composition and blur targets use the SDR window format, and
  pipeline/window format tracking keeps the SDR window pipelines separate from
  the HDR output pipeline.
- No new dependencies or license changes.
