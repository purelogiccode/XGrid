/*
 * XGrid PVIDEO overlay register decoding.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_PVIDEO_H
#define XGRID_PVIDEO_H

#include <stdbool.h>
#include <stdint.h>

#define XGRID_PVIDEO_REG_COUNT 0x1000
#define XGRID_PVIDEO_OVERLAY_COUNT 2

typedef struct XGridPvideoOverlayState {
    bool enabled;
    uint64_t base;
    uint64_t limit;
    uint64_t offset;
    uint32_t pitch;
    uint32_t format;
    int in_width;
    int in_height;
    int in_s;
    int in_t;
    int out_x;
    int out_y;
    int out_width;
    int out_height;
    float scale_x;
    float scale_y;
    bool color_key_enabled;
    uint32_t color_key;
} XGridPvideoOverlayState;

typedef struct XGridPvideoUploadCache {
    bool valid;
    uint64_t base;
    uint64_t limit;
    uint64_t offset;
    uint32_t pitch;
    uint32_t format;
    int width;
    int height;
    bool color_key_enabled;
    uint32_t color_key;
} XGridPvideoUploadCache;

static inline bool
xgrid_pvideo_upload_cache_matches(const XGridPvideoUploadCache *cache,
                                  const XGridPvideoOverlayState *state)
{
    return cache->valid && cache->base == state->base &&
           cache->limit == state->limit && cache->offset == state->offset &&
           cache->pitch == state->pitch && cache->format == state->format &&
           cache->width == state->in_width &&
           cache->height == state->in_height &&
           cache->color_key_enabled == state->color_key_enabled &&
           cache->color_key == state->color_key;
}

static inline void
xgrid_pvideo_upload_cache_update(XGridPvideoUploadCache *cache,
                                 const XGridPvideoOverlayState *state)
{
    cache->valid = true;
    cache->base = state->base;
    cache->limit = state->limit;
    cache->offset = state->offset;
    cache->pitch = state->pitch;
    cache->format = state->format;
    cache->width = state->in_width;
    cache->height = state->in_height;
    cache->color_key_enabled = state->color_key_enabled;
    cache->color_key = state->color_key;
}

/*
 * Decodes one of the two PVIDEO overlay register sets from the NV2A PVIDEO
 * register file. The overlay registers use a four-byte stride per overlay
 * while the color key register is shared.
 */
void xgrid_pvideo_parse_overlay(const uint32_t *regs, unsigned int index,
                                XGridPvideoOverlayState *state);

/*
 * Resets the PVIDEO register file to its power-on state.
 */
void xgrid_pvideo_reset(uint32_t *regs);

#endif
