/*
 * QEMU Geforce NV2A texture bounds
 *
 * Copyright (c) 2026 XGrid contributors
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#ifndef HW_XBOX_NV2A_PGRAPH_TEXTURE_BOUNDS_H
#define HW_XBOX_NV2A_PGRAPH_TEXTURE_BOUNDS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/*
 * A texture (or palette) range is valid when it starts inside VRAM and ends
 * at or before the top of VRAM. Titles can program a descriptor that runs
 * past the top of memory; the hardware silently returns data beyond ToM, but
 * the emulator must not read past its VRAM allocation.
 */
static inline bool pgraph_texture_range_fits(uint64_t vram_size,
                                             uint64_t offset, size_t length)
{
    return offset < vram_size && length <= vram_size - offset;
}

/*
 * A linear texture row must be pixel-aligned, and its pitch must hold at
 * least the width pixels the uploader copies for each row.
 */
static inline bool pgraph_texture_linear_pitch_valid(uint64_t pitch,
                                                     uint64_t width,
                                                     uint64_t bytes_per_pixel)
{
    if (bytes_per_pixel == 0 || pitch % bytes_per_pixel != 0) {
        return false;
    }
    if (width > (uint64_t)SIZE_MAX / bytes_per_pixel) {
        return false;
    }
    return pitch >= width * bytes_per_pixel;
}

/*
 * Returns the byte extent a linear 2D texture uploader reads: each row starts
 * at y * pitch, and the final row exposes width * bytes_per_pixel bytes.
 * SIZE_MAX means the descriptor is invalid or its extent overflows.
 */
static inline size_t pgraph_texture_linear_length(uint64_t width,
                                                  uint64_t height,
                                                  uint64_t pitch,
                                                  uint64_t bytes_per_pixel)
{
    uint64_t row_bytes;
    uint64_t max_bytes = (uint64_t)SIZE_MAX;

    if (width == 0 || height == 0) {
        return 0;
    }
    if (!pgraph_texture_linear_pitch_valid(pitch, width, bytes_per_pixel)) {
        return SIZE_MAX;
    }

    row_bytes = width * bytes_per_pixel;
    if (height - 1 > (max_bytes - row_bytes) / pitch) {
        return SIZE_MAX;
    }
    return (size_t)((height - 1) * pitch + row_bytes);
}

#endif
