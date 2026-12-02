/*
 * XGrid renderer-neutral frame surface.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A renderer publishes one surface per presented frame. The display path reads
 * only this struct, so presentation and screenshots no longer depend on a GL
 * texture name. Vulkan currently still shares its image into GL and publishes
 * the GL name; moving it to XGRID_FRAME_KIND_VULKAN_IMAGE is the next step.
 */

#ifndef XGRID_FRAME_H
#define XGRID_FRAME_H

#include <stdint.h>

/** Frame surface layout version. */
#define XGRID_FRAME_SURFACE_VERSION 1u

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
} XGridFrameSurface;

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
}

#endif /* XGRID_FRAME_H */
