/*
 * XGrid Vulkan presentation stubs.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Built when the core has no Vulkan backend. The display sink and the frame
 * publication paths stay compiled; only the Vulkan surface, swapchain and
 * readback are unavailable.
 */

#include "qemu/osdep.h"

#include "ui/xemu-vk-present.h"
#include "xgrid-core/display/xgrid-frame.h"

bool xemu_vk_present_requested(void)
{
    return false;
}

bool xemu_vk_present_create_surface(void *instance)
{
    (void)instance;
    return false;
}

bool xemu_vk_present_supports_family(void *physical_device, uint32_t family)
{
    (void)physical_device;
    (void)family;
    return true;
}

bool xemu_vk_present_frame(const XGridFrameSurface *frame, int width, int height,
                           bool flip, int total_subframes, int current_subframe)
{
    (void)frame;
    (void)width;
    (void)height;
    (void)flip;
    (void)total_subframes;
    (void)current_subframe;
    return false;
}

bool xemu_vk_present_beam_active(void)
{
    return false;
}

bool xemu_vk_present_preset_subframe(int total_subframes, int current_subframe)
{
    (void)total_subframes;
    (void)current_subframe;
    return false;
}

bool xemu_vk_present_take_present_done(uint64_t *semaphore)
{
    (void)semaphore;
    return false;
}

bool xemu_vk_present_screenshot(const XGridFrameSurface *frame, bool flip)
{
    (void)frame;
    (void)flip;
    return false;
}

uint8_t *xemu_vk_present_read_pixels(const XGridFrameSurface *frame,
                                     bool flip, uint32_t *width,
                                     uint32_t *height)
{
    (void)frame;
    (void)flip;
    (void)width;
    (void)height;
    return NULL;
}

bool xemu_vk_present_read_pixels_into(const XGridFrameSurface *frame,
                                      bool flip, uint8_t *dst,
                                      size_t dst_size, uint32_t *width,
                                      uint32_t *height)
{
    (void)frame;
    (void)flip;
    (void)dst;
    (void)dst_size;
    if (width != NULL) {
        *width = 0;
    }
    if (height != NULL) {
        *height = 0;
    }
    return false;
}

uint8_t *xemu_vk_present_read_rgb(const XGridFrameSurface *frame,
                                  bool flip, int *width, int *height)
{
    (void)frame;
    (void)flip;
    (void)width;
    (void)height;
    return NULL;
}

bool xemu_vk_present_capture(const XGridFrameSurface *frame, bool flip,
                             struct XGridFrameCapture *capture, int *width,
                             int *height)
{
    (void)frame;
    (void)flip;
    (void)capture;
    (void)width;
    (void)height;
    return false;
}

bool xemu_vk_present_get_modes(uint32_t *present_mode, uint32_t *hdr_mode)
{
    (void)present_mode;
    (void)hdr_mode;
    return false;
}

void xemu_vk_present_cleanup(void)
{
}

void xemu_vk_present_release_display_image(void)
{
}

void xemu_vk_queue_lock(void)
{
}

void xemu_vk_queue_unlock(void)
{
}
