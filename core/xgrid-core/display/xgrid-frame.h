/*
 * XGrid renderer-neutral frame surface.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A renderer publishes one surface per presented frame. The display path reads
 * only this struct, so presentation and screenshots do not depend on a GL
 * texture name. The GL backend publishes XGRID_FRAME_KIND_GL_TEXTURE; the
 * Vulkan backend publishes XGRID_FRAME_KIND_VULKAN_IMAGE with the owning
 * instance, device and queue so a sink can present without a GL bridge.
 */

#ifndef XGRID_FRAME_H
#define XGRID_FRAME_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/** Frame surface layout version. Version 2 adds the Vulkan description. */
#define XGRID_FRAME_SURFACE_VERSION 2u

/** Vulkan frame description version. Version 3 adds timeline display readiness. */
#define XGRID_VULKAN_FRAME_INFO_VERSION 3u

/** Image layout of a published Vulkan frame. */
typedef enum XGridFrameLayout {
    XGRID_FRAME_LAYOUT_UNDEFINED = 0,
    XGRID_FRAME_LAYOUT_GENERAL = 1,
    XGRID_FRAME_LAYOUT_COLOR_ATTACHMENT = 2,
    XGRID_FRAME_LAYOUT_SHADER_READ_ONLY = 3,
    XGRID_FRAME_LAYOUT_TRANSFER_SRC = 4,
    XGRID_FRAME_LAYOUT_TRANSFER_DST = 5,
    XGRID_FRAME_LAYOUT_PRESENT = 6,
} XGridFrameLayout;

/**
 * Backend objects behind a Vulkan frame.
 *
 * The renderer fills this in once per published frame. A sink uses it to
 * create a swapchain, submit its own command buffers and read the image back.
 * All members are opaque to the render loop.
 */
typedef struct XGridVulkanFrameInfo {
    uint32_t version;
    /** Current image layout, an XGridFrameLayout value. */
    uint32_t layout;
    /** Queue family that owns the image and the renderer queue. */
    uint32_t queue_family;
    uint32_t reserved;
    void *instance;
    void *physical_device;
    void *device;
    /** Renderer queue; its work is complete when the frame is published. */
    void *queue;
    /** Optional second queue for presentation, or NULL to share @c queue. */
    void *present_queue;
    /** VK_KHR_present_id is enabled on the device. */
    uint32_t present_id_supported;
    /** VK_KHR_present_wait is enabled on the device. */
    uint32_t present_wait_supported;
    /** Timeline semaphore signaled with @c ready_value when the frame is ready, or 0. */
    uint64_t ready_semaphore;
    /** Counter value signaled on @c ready_semaphore when the frame is ready. */
    uint64_t ready_value;
} XGridVulkanFrameInfo;

/** The native object behind a frame surface. */
typedef enum XGridFrameKind {
    XGRID_FRAME_KIND_NONE = 0,
    /** handle is a GL texture name. */
    XGRID_FRAME_KIND_GL_TEXTURE = 1,
    /** handle is a VkImage (or a platform handle for it). */
    XGRID_FRAME_KIND_VULKAN_IMAGE = 2,
    /** memory points at CPU pixels. */
    XGRID_FRAME_KIND_MEMORY = 3,
} XGridFrameKind;

/** Pixel formats the display path understands. */
typedef enum XGridFrameFormat {
    XGRID_FRAME_FORMAT_UNKNOWN = 0,
    XGRID_FRAME_FORMAT_BGRA8 = 1,
    XGRID_FRAME_FORMAT_RGBA8 = 2,
    XGRID_FRAME_FORMAT_BGR5A1 = 3,
    XGRID_FRAME_FORMAT_BGR565 = 4,
    XGRID_FRAME_FORMAT_RG8 = 5,
    XGRID_FRAME_FORMAT_R8 = 6,
    XGRID_FRAME_FORMAT_DEPTH32F = 7,
    /** 16-bit little-endian R5G6B5, as used by the VGA/2D framebuffer. */
    XGRID_FRAME_FORMAT_RGB565 = 8,
} XGridFrameFormat;

/** The picture is stored bottom-up and must be flipped when sampled. */
#define XGRID_FRAME_FLIP_Y 0x1u

/** One presented frame. */
typedef struct XGridFrameSurface {
    uint32_t version;
    uint32_t kind;
    uint32_t format;
    uint32_t flags;
    uint32_t width;
    uint32_t height;
    uint32_t stride;
    uint32_t reserved;
    /** GL name, native image handle, or 0. */
    intptr_t handle;
    /** CPU pixels for XGRID_FRAME_KIND_MEMORY. */
    void *memory;
    size_t size;
    /** Fence or keyed-mutex handle once the renderer provides one. */
    uint64_t fence;
    /** Vulkan description for XGRID_FRAME_KIND_VULKAN_IMAGE, or NULL. */
    XGridVulkanFrameInfo *vulkan;
} XGridFrameSurface;

/**
 * Converts a memory-backed frame to tightly packed, top-down RGBA8.
 *
 * Supports BGRA8, RGBA8 and RGB565 sources. Returns a g_malloc() buffer the
 * caller owns with g_free(), or NULL for an unsupported format or surface.
 */
uint8_t *xgrid_frame_copy_rgba8(const XGridFrameSurface *source, size_t *size);

/**
 * Converts a memory-backed frame to tightly packed, top-down RGBA8 in a
 * caller-provided buffer (reusable across frames). The buffer must hold at
 * least width * height * 4 bytes. Returns false for an unsupported format,
 * invalid surface or a buffer that is too small.
 */
bool xgrid_frame_convert_rgba8_to(const XGridFrameSurface *source, uint8_t *dst,
                                  size_t dst_size, size_t *size);

/**
 * Converts one tightly packed RGBA8 pixel row to BGRA8, swapping red and blue
 * and preserving alpha. Both rows hold width * 4 bytes and may be unaligned.
 * Uses SIMD where available; does nothing for a NULL row or zero width.
 */
void xgrid_frame_row_rgba8_to_bgra8(uint8_t *dst, const uint8_t *src,
                                    uint32_t width);

/** Initializes a surface to "no frame". */
static inline void xgrid_frame_surface_init(XGridFrameSurface *surface)
{
    if (surface == NULL) {
        return;
    }

    surface->version = XGRID_FRAME_SURFACE_VERSION;
    surface->kind = XGRID_FRAME_KIND_NONE;
    surface->format = XGRID_FRAME_FORMAT_UNKNOWN;
    surface->flags = 0;
    surface->width = 0;
    surface->height = 0;
    surface->stride = 0;
    surface->reserved = 0;
    surface->handle = 0;
    surface->memory = NULL;
    surface->size = 0;
    surface->fence = 0;
    surface->vulkan = NULL;
}

#endif /* XGRID_FRAME_H */
