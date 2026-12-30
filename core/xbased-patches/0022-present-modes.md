# 0022 - Explicit Vulkan presentation modes

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/swapchain.c`,
  `core/xbased/hw/xbox/hle/vk/swapchain.h`
- Reason: xbased's presenter only exposed V-Sync on/off/adaptive through
  `hle_present_set_vsync()`. Core2 could therefore offer only Auto and VSync and
  rejected the shell's Mailbox, Immediate and VRR presentation modes.

## Change

- Added `hle_present_set_present_mode(mode)` (0 auto, 1 VSync/FIFO, 2 mailbox,
  3 immediate, 4 VRR) and `hle_present_get_present_mode()` for the active mode
  reported in `STATS`. Auto keeps the existing V-Sync toggle semantics; VRR
  uses immediate presentation and the driver's variable-refresh control.
- Swapchain creation now chooses the requested mode with the primary core's
  fallback order: mailbox falls back to immediate then FIFO; immediate/VRR fall
  back to mailbox then FIFO; adaptive keeps FIFO relaxed and falls back to FIFO.
  Unsupported requests are logged once and reported as the active mode.
- Beam-simulator subframes still force FIFO presentation, and the existing
  V-Sync pacing/present-wait helpers treat only FIFO/adaptive as vsynced.
- No new dependencies or license changes.
