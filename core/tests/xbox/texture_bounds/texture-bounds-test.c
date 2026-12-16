/*
 * Unit tests for the NV2A texture VRAM bounds helper.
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

#include <assert.h>
#include <stdint.h>
#include <stdio.h>

#include "../../../hw/xbox/nv2a/pgraph/texture-bounds.h"

int main(void)
{
    const uint64_t vram = 64ull * 1024 * 1024;

    assert(pgraph_texture_range_fits(vram, 0, 0));
    assert(pgraph_texture_range_fits(vram, 0, vram));
    assert(pgraph_texture_range_fits(vram, 1, vram - 1));
    assert(pgraph_texture_range_fits(vram, vram - 1, 1));
    assert(pgraph_texture_range_fits(vram, vram - 4, 4));

    assert(!pgraph_texture_range_fits(vram, vram - 4, 5));
    assert(!pgraph_texture_range_fits(vram, vram, 0));
    assert(!pgraph_texture_range_fits(vram, vram, 1));
    assert(!pgraph_texture_range_fits(vram, vram + 1, 0));
    assert(!pgraph_texture_range_fits(vram, UINT64_MAX, 1));
    assert(!pgraph_texture_range_fits(vram, 1, SIZE_MAX));

    assert(pgraph_texture_linear_pitch_valid(8, 2, 4));
    assert(!pgraph_texture_linear_pitch_valid(4, 2, 4));
    assert(!pgraph_texture_linear_pitch_valid(6, 2, 4));
    assert(!pgraph_texture_linear_pitch_valid(0, 1, 4));
    assert(!pgraph_texture_linear_pitch_valid(0, UINT64_MAX, 4));

    /* The last row ends at (height - 1) * pitch + width * bpp. */
    assert(pgraph_texture_linear_length(2, 3, 8, 4) == 24);
    assert(pgraph_texture_linear_length(2, 3, 16, 4) == 40);
    assert(pgraph_texture_linear_length(0, 3, 16, 4) == 0);
    assert(pgraph_texture_linear_length(2, 0, 16, 4) == 0);
    assert(pgraph_texture_linear_length(2, 3, 4, 4) == SIZE_MAX);
    assert(pgraph_texture_linear_length(UINT64_MAX, 2, 16, 4) == SIZE_MAX);

    puts("texture bounds ok");
    return 0;
}
