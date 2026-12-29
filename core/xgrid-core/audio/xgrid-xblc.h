/*
 * Xbox Live Communicator (XBLC) packet and audio helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_XBLC_H
#define XGRID_XBLC_H

#include <stdbool.h>
#include <stdint.h>

/**
 * Returns the title's mono 16-bit sample count for one 1 ms USB frame.
 *
 * The console's voice driver consumes one isochronous packet per SOF frame.
 * Rates that do not divide 1000 (for example 11025 Hz) alternate between
 * consecutive sample counts so the average matches the requested rate.
 */
uint32_t xgrid_xblc_frame_samples(uint32_t sample_rate_hz,
                                  uint64_t frame_index);

/**
 * Maps the vendor request's rate index to a sample rate in Hz, or 0 when the
 * index is outside the five rates the headset supports.
 */
int xgrid_xblc_sample_rate_for_index(unsigned int index);

/**
 * Clamps a configured microphone or earpiece gain to 0..2 and returns zero
 * when the channel is disabled.
 */
float xgrid_xblc_effective_gain(bool enabled, double configured_gain);

#endif /* XGRID_XBLC_H */
