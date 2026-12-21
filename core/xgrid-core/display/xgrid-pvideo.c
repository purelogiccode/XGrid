/*
 * XGrid PVIDEO overlay register decoding.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-pvideo.h"

#include <math.h>
#include <string.h>

#include "hw/xbox/nv2a/nv2a_regs.h"

#define PVIDEO_REG(base, index) ((base) + (index) * 4)

static float pvideo_calculate_scale(unsigned int din_dout,
                                    unsigned int output_size)
{
    double calculated_in =
        (double)din_dout * (double)(output_size - 1) / (double)(1u << 20);
    calculated_in = floor(calculated_in + 0.5);
    return (float)((calculated_in + 1.0) / (double)output_size);
}

void xgrid_pvideo_reset(uint32_t *regs)
{
    memset(regs, 0, XGRID_PVIDEO_REG_COUNT * sizeof(*regs));
}

void xgrid_pvideo_parse_overlay(const uint32_t *regs, unsigned int index,
                                XGridPvideoOverlayState *state)
{
    memset(state, 0, sizeof(*state));
    if (index >= XGRID_PVIDEO_OVERLAY_COUNT) {
        return;
    }

    uint32_t size_in = regs[PVIDEO_REG(NV_PVIDEO_SIZE_IN, index)];
    uint32_t point_in = regs[PVIDEO_REG(NV_PVIDEO_POINT_IN, index)];
    uint32_t size_out = regs[PVIDEO_REG(NV_PVIDEO_SIZE_OUT, index)];
    uint32_t point_out = regs[PVIDEO_REG(NV_PVIDEO_POINT_OUT, index)];
    uint32_t format = regs[PVIDEO_REG(NV_PVIDEO_FORMAT, index)];
    uint32_t use_bit =
        index == 0 ? NV_PVIDEO_BUFFER_0_USE : NV_PVIDEO_BUFFER_1_USE;

    state->enabled = (regs[NV_PVIDEO_BUFFER] & use_bit) != 0;
    state->base = regs[PVIDEO_REG(NV_PVIDEO_BASE, index)];
    state->limit = regs[PVIDEO_REG(NV_PVIDEO_LIMIT, index)];
    state->offset = regs[PVIDEO_REG(NV_PVIDEO_OFFSET, index)];
    state->pitch = format & NV_PVIDEO_FORMAT_PITCH;
    state->format = (format & NV_PVIDEO_FORMAT_COLOR) >> 16;
    state->in_width = size_in & NV_PVIDEO_SIZE_IN_WIDTH;
    state->in_height = (size_in & NV_PVIDEO_SIZE_IN_HEIGHT) >> 16;
    state->in_s = point_in & NV_PVIDEO_POINT_IN_S;
    state->in_t = (point_in & NV_PVIDEO_POINT_IN_T) >> 17;
    state->out_x = point_out & NV_PVIDEO_POINT_OUT_X;
    state->out_y = (point_out & NV_PVIDEO_POINT_OUT_Y) >> 16;
    state->out_width = size_out & NV_PVIDEO_SIZE_OUT_WIDTH;
    state->out_height = (size_out & NV_PVIDEO_SIZE_OUT_HEIGHT) >> 16;
    state->color_key_enabled = (format & NV_PVIDEO_FORMAT_DISPLAY) != 0;
    state->color_key = regs[NV_PVIDEO_COLOR_KEY] & 0xFFFFFF;

    if (!state->enabled || state->in_width <= 0 || state->in_height <= 0 ||
        state->out_width <= 0 || state->out_height <= 0) {
        state->enabled = false;
        return;
    }

    unsigned int ds_dx = regs[PVIDEO_REG(NV_PVIDEO_DS_DX, index)];
    unsigned int dt_dy = regs[PVIDEO_REG(NV_PVIDEO_DT_DY, index)];
    state->scale_x = ds_dx == NV_PVIDEO_DIN_DOUT_UNITY ?
                         1.0f :
                         pvideo_calculate_scale(ds_dx, state->out_width);
    state->scale_y = dt_dy == NV_PVIDEO_DIN_DOUT_UNITY ?
                         1.0f :
                         pvideo_calculate_scale(dt_dy, state->out_height);

    /*
     * On HW, SIZE_IN larger than SIZE_OUT is capped to the input size
     * derived from the output size and DS_DX/DT_DY. This also gives
     * SIZE_IN == 0xFFFFFFFF its hardware meaning: derive the input size
     * from the output size and scale rather than treating it as a stop.
     */
    if (state->in_width > state->out_width) {
        state->in_width =
            floorf((float)state->out_width * state->scale_x + 0.5f);
    }
    if (state->in_height > state->out_height) {
        state->in_height =
            floorf((float)state->out_height * state->scale_y + 0.5f);
    }
}
