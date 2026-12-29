/*
 * XGrid Vulkan presentation.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The Vulkan renderer publishes its display image as an XGridFrameSurface. This
 * module owns the window surface, the swapchain, the filter pass and the
 * readback paths for that image. It never touches the shell and never copies a
 * frame out of the core for presentation.
 */

#ifndef XEMU_VK_PRESENT_H
#define XEMU_VK_PRESENT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

struct XGridFrameSurface;
struct XGridFrameCapture;

/** Maximum presenter-to-renderer handoff semaphores kept in flight. */
#define XEMU_VK_PRESENT_DONE_MAX 8u

/**
 * Returns true when the Vulkan renderer should create a window surface and a
 * swapchain. False for headless runs and when the shell presents through the
 * shared-section sink.
 */
bool xemu_vk_present_requested(void);

/**
 * Creates the window surface on @p instance. Called by the Vulkan instance
 * setup before device selection. Supports Win32, X11, Wayland and MoltenVK
 * Metal windows; returns false when the window has no supported surface or no
 * surface could be created.
 */
bool xemu_vk_present_create_surface(void *instance);

/**
 * Returns true when the physical device queue family can present to the
 * surface. Returns true when no surface exists, so headless runs are not
 * filtered out.
 */
bool xemu_vk_present_supports_family(void *physical_device, uint32_t family);

/**
 * Presents one Vulkan frame into a window of @p width by @p height pixels.
 * @p total_subframes and @p current_subframe describe the frame's place in a
 * subframe schedule (1 of 1 for ordinary frames). Returns false when the frame
 * is not a Vulkan surface or presentation failed.
 */
bool xemu_vk_present_frame(const struct XGridFrameSurface *frame, int width,
                           int height, bool flip, int total_subframes,
                           int current_subframe);

/**
 * Returns true when the active Vulkan shader preset is the CRT beam
 * simulator and can receive subframes.
 */
bool xemu_vk_present_beam_active(void);

/**
 * Presents a subframe (including a rescan of subframe 1) of the cached
 * shader-preset input. Used for display refreshes that fall between guest
 * frames; the renderer's display image is not sampled again. Returns false
 * when the cached input is not available or the present failed.
 */
bool xemu_vk_present_preset_subframe(int total_subframes,
                                     int current_subframe);

/**
 * Consumes the presenter-to-renderer handoff semaphore, if one is pending.
 * The renderer must wait on it before it reuses the display image. The handle
 * is returned as an integer so this header does not need the Vulkan types.
 */
bool xemu_vk_present_take_present_done(uint64_t *semaphore);

/** Writes one Vulkan frame as a screenshot. */
bool xemu_vk_present_screenshot(const struct XGridFrameSurface *frame,
                                bool flip);

/**
 * Copies one Vulkan frame into a freshly allocated RGBA8 buffer. The caller
 * owns the buffer with g_free(). Returns NULL on failure.
 */
uint8_t *xemu_vk_present_read_pixels(const struct XGridFrameSurface *frame,
                                     bool flip, uint32_t *width,
                                     uint32_t *height);

/**
 * Copies one Vulkan frame into a caller-provided top-down RGBA8 buffer.
 * @p dst_size must hold at least the frame's width * height * 4 bytes.
 * Returns false when the frame, device, destination or buffer size is invalid.
 */
bool xemu_vk_present_read_pixels_into(const struct XGridFrameSurface *frame,
                                      bool flip, uint8_t *dst,
                                      size_t dst_size, uint32_t *width,
                                      uint32_t *height);

/**
 * Copies one Vulkan frame into a newly allocated top-down RGB8 buffer.
 * The caller owns the buffer with g_free(). Returns NULL on failure.
 */
uint8_t *xemu_vk_present_read_rgb(const struct XGridFrameSurface *frame,
                                  bool flip, int *width, int *height);

/**
 * Starts an asynchronous capture of one Vulkan frame into the readback ring.
 * The render thread only submits the copy; the recording worker waits for the
 * slot fence and reads it. Returns false when no ring slot is available.
 */
bool xemu_vk_present_capture(const struct XGridFrameSurface *frame, bool flip,
                             struct XGridFrameCapture *capture, int *width,
                             int *height);

/** Releases the swapchain, surface and presenter device objects. */
void xemu_vk_present_cleanup(void);

/**
 * Drops the cached image view of the current display image. The renderer
 * calls this before destroying that image so a recycled handle can never be
 * mistaken for the previous image and sampled with a stale view. The caller
 * must have excluded presentation and drained the device, as display-image
 * recreation and renderer finalization do.
 */
void xemu_vk_present_release_display_image(void);

/**
 * Returns the effective Vulkan presentation mode and HDR mode.
 *
 * @param present_mode Receives 1 vsync, 2 mailbox, 3 immediate or 4 VRR.
 * @param hdr_mode Receives 0 SDR, 1 HDR10 or 2 scRGB.
 * @return False before the presenter has created a swapchain.
 */
bool xemu_vk_present_get_modes(uint32_t *present_mode, uint32_t *hdr_mode);

/*
 * Serializes host queue submissions. The presenter and the renderer share one
 * queue when the device exposes a single present-capable queue family queue;
 * Vulkan requires external synchronization for every queue call.
 */
void xemu_vk_queue_lock(void);
void xemu_vk_queue_unlock(void);

#ifdef __cplusplus
}
#endif

#endif /* XEMU_VK_PRESENT_H */
