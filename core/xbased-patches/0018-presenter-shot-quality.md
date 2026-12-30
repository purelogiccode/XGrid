# 0018 - Presenter capture quality

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/hw/xbox/hle/vk/swapchain.h`
- Reason: Core2 video recording captures its game picture through xbased's
  JPEG shot path, which always encoded at quality 90. The shell's **Video
  quality** setting had no effect on Core2 recordings.

## Change

- Added `hle_present_shot_game_quality(path, quality)`; it sets the
  game-only shot path and clamps the requested quality to 1-100. The existing
  `hle_present_shot` and `hle_present_shot_game` keep quality 90.
- The requested quality is copied into the shot worker state when the copy
  pass starts and is passed to `stbi_write_jpg` by the shot writer.
- No new dependencies or license changes.
