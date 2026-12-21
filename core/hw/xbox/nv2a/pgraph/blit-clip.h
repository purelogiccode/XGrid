/*
 * QEMU Geforce NV2A clip-rectangle intersection for image blits
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#ifndef HW_XBOX_NV2A_PGRAPH_BLIT_CLIP_H
#define HW_XBOX_NV2A_PGRAPH_BLIT_CLIP_H

#include <stdbool.h>
#include <stdint.h>

typedef struct BlitRectangle {
    uint32_t in_x, in_y;
    uint32_t out_x, out_y;
    uint32_t width, height;
} BlitRectangle;

/* Intersects the blit rectangle with a class 0x19 clip rectangle given in
 * destination coordinates, advancing the source and destination origins.
 * Returns false when nothing remains to be copied. */
static inline bool pgraph_blit_clip_rectangle(BlitRectangle *rect,
                                              uint32_t clip_x,
                                              uint32_t clip_y,
                                              uint32_t clip_width,
                                              uint32_t clip_height)
{
    uint64_t dst_x0 = rect->out_x;
    uint64_t dst_y0 = rect->out_y;
    uint64_t dst_x1 = dst_x0 + rect->width;
    uint64_t dst_y1 = dst_y0 + rect->height;
    uint64_t clip_x0 = clip_x;
    uint64_t clip_y0 = clip_y;
    uint64_t clip_x1 = clip_x0 + clip_width;
    uint64_t clip_y1 = clip_y0 + clip_height;

    uint64_t x0 = dst_x0 > clip_x0 ? dst_x0 : clip_x0;
    uint64_t y0 = dst_y0 > clip_y0 ? dst_y0 : clip_y0;
    uint64_t x1 = dst_x1 < clip_x1 ? dst_x1 : clip_x1;
    uint64_t y1 = dst_y1 < clip_y1 ? dst_y1 : clip_y1;

    if (x0 >= x1 || y0 >= y1) {
        return false;
    }

    rect->in_x += (uint32_t)(x0 - dst_x0);
    rect->in_y += (uint32_t)(y0 - dst_y0);
    rect->out_x = (uint32_t)x0;
    rect->out_y = (uint32_t)y0;
    rect->width = (uint32_t)(x1 - x0);
    rect->height = (uint32_t)(y1 - y0);
    return true;
}

#endif
