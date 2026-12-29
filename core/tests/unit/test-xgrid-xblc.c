/*
 * XGrid Xbox Live Communicator helper tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/audio/xgrid-xblc.h"

static void test_sample_rate_table(void)
{
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(0), ==, 8000);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(1), ==, 11025);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(2), ==, 16000);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(3), ==, 22050);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(4), ==, 24000);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(5), ==, 0);
    g_assert_cmpint(xgrid_xblc_sample_rate_for_index(G_MAXUINT), ==, 0);
}

static void test_frame_samples(void)
{
    static const uint32_t rates[] = { 8000, 11025, 16000, 22050, 24000 };

    for (size_t r = 0; r < G_N_ELEMENTS(rates); r++) {
        uint64_t total = 0;
        for (uint64_t frame = 0; frame < 1000; frame++) {
            uint32_t samples = xgrid_xblc_frame_samples(rates[r], frame);
            g_assert_cmpuint(samples, >=, rates[r] / 1000);
            g_assert_cmpuint(samples, <=, (rates[r] + 999) / 1000);
            total += samples;
        }
        g_assert_cmpuint(total, ==, rates[r]);
    }

    g_assert_cmpuint(xgrid_xblc_frame_samples(16000, 0), ==, 16);
    g_assert_cmpuint(xgrid_xblc_frame_samples(11025, 0), ==, 11);
    g_assert_cmpuint(xgrid_xblc_frame_samples(0, 17), ==, 0);
}

static void test_effective_gain(void)
{
    g_assert_cmpfloat(xgrid_xblc_effective_gain(false, 1.0), ==, 0.0f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, 0.0), ==, 0.0f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, -1.0), ==, 0.0f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, 0.5), ==, 0.5f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, 1.0), ==, 1.0f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, 2.0), ==, 2.0f);
    g_assert_cmpfloat(xgrid_xblc_effective_gain(true, 9.0), ==, 2.0f);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/xblc/sample-rates", test_sample_rate_table);
    g_test_add_func("/xgrid/xblc/frame-samples", test_frame_samples);
    g_test_add_func("/xgrid/xblc/gain", test_effective_gain);
    return g_test_run();
}
