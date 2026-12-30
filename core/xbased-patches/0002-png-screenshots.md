# 0002 - PNG screenshots in the HLE presenter

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`
- Reason: XGrid screenshots are PNG files in the shell's `screenshots/` folder.
  The XGrid host asks the presenter for a `.png` path, so the presenter needs
  to write PNG as well as the existing JPEG and BMP outputs.

## Change

- `shot_write()` now treats `.jpg` and `.png` paths through the same RGB
  conversion path and calls `stbi_write_png()` for `.png` (`stb_image_write`
  was already compiled into this translation unit for JPEG screenshots).
- No new dependencies or license changes: `stb_image_write` 1.16 is already
  vendored under `core/xbased/native/third_party/stb/` (public domain or MIT).
