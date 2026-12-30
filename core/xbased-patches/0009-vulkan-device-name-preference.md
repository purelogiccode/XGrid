# 0009 - Vulkan physical device selection by exact name

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/hw/xbox/hle/vk/vkdev.c`
- Reason: Core2 now maps the shell's **Preferred Vulkan GPU** setting to its
  host process before Vulkan starts. xbased's `XBASED_GPU` selection only
  understood a decimal device index, so a physical-device name selected in the
  shell could not choose the matching GPU. An out-of-range index also left the
  chosen device at `-1`.

## Change

- `hle_vk_init()` still treats a decimal `XBASED_GPU` (or debug `gpu` value) as
  a zero-based physical-device index, preserving existing behavior.
- A non-decimal value now matches the exact `VkPhysicalDeviceProperties`
  `deviceName` reported in xbased's GPU list.
- If the requested index or name is not present, the normal discrete/integrated
  preference order chooses a device and a log line reports the fallback instead
  of indexing the device array with `-1`.
- No new dependencies or license changes.
