/*
 * Xbox Live Communicator (XBLC) packet and audio helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-xblc.h"

static const uint32_t xblc_sample_rates[] = {
    8000, 11025, 16000, 22050, 24000,
};

int xgrid_xblc_sample_rate_for_index(unsigned int index)
{
    return index < G_N_ELEMENTS(xblc_sample_rates) ? xblc_sample_rates[index] :
                                                     0;
}

uint32_t xgrid_xblc_frame_samples(uint32_t sample_rate_hz, uint64_t frame_index)
{
    uint64_t rate = sample_rate_hz;

    return (uint32_t)(((frame_index + 1) * rate) / 1000u -
                      (frame_index * rate) / 1000u);
}

float xgrid_xblc_effective_gain(bool enabled, double configured_gain)
{
    if (!enabled || !(configured_gain > 0.0)) {
        return 0.0f;
    }
    if (configured_gain > 2.0) {
        configured_gain = 2.0;
    }
    return (float)configured_gain;
}
