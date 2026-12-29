/*
 * XGrid six-channel mixing-engine tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "audio/audio_int.h"

static void test_six_channel_conversion_roundtrip(void)
{
    int16_t in[6] = { 1000, -2000, 3000, -4000, 5000, -6000 };
    int16_t out[6] = { 0 };
    struct st_sample sample;

    mixeng_conv[mixeng_channel_layout_index(6)][1][0][1](&sample, in, 1);
    mixeng_clip[mixeng_channel_layout_index(6)][1][0][1](out, &sample, 1);

    for (int c = 0; c < 6; c++) {
        g_assert_cmpint(out[c] >= in[c] - 1 && out[c] <= in[c] + 1, !=, 0);
    }
}

static void test_stereo_clears_unused_channels(void)
{
    int16_t in[2] = { 1234, -1234 };
    struct st_sample sample;

    memset(&sample, 0xff, sizeof(sample));
    mixeng_conv[mixeng_channel_layout_index(2)][1][0][1](&sample, in, 1);

    g_assert_true(sample.ch[2] == 0);
    g_assert_true(sample.ch[3] == 0);
    g_assert_true(sample.ch[4] == 0);
    g_assert_true(sample.ch[5] == 0);
    g_assert_true(sample.l > 0 && sample.r < 0);
}

static void test_six_channel_volume(void)
{
    struct st_sample sample;
    struct mixeng_volume vol = { 0 };

    for (int c = 0; c < 6; c++) {
#ifdef FLOAT_MIXENG
        sample.ch[c] = c + 1;
        vol.v[c] = 0.5f;
#else
        sample.ch[c] = (int64_t)(c + 1) << 28;
        vol.v[c] = (int64_t)1 << 31;
#endif
    }
    mixeng_volume(&sample, 1, &vol, 6);

    for (int c = 0; c < 6; c++) {
#ifdef FLOAT_MIXENG
        g_assert_cmpfloat(sample.ch[c], ==, (c + 1) * 0.5f);
#else
        g_assert_cmpint(sample.ch[c], ==, (int64_t)(c + 1) << 27);
#endif
    }
}

static void test_mono_volume_scales_both_halves(void)
{
    struct st_sample sample;
    struct mixeng_volume vol = { 0 };

#ifdef FLOAT_MIXENG
    sample.l = 1.0f;
    sample.r = 1.0f;
    vol.v[0] = 0.5f;
#else
    sample.l = (int64_t)1 << 31;
    sample.r = (int64_t)1 << 31;
    vol.v[0] = (int64_t)1 << 31;
#endif
    mixeng_volume(&sample, 1, &vol, 1);

#ifdef FLOAT_MIXENG
    g_assert_cmpfloat(sample.l, ==, 0.5f);
    g_assert_cmpfloat(sample.r, ==, 0.5f);
#else
    g_assert_cmpint(sample.l, ==, (int64_t)1 << 30);
    g_assert_cmpint(sample.r, ==, (int64_t)1 << 30);
#endif
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/mixeng/six-channel-roundtrip",
                    test_six_channel_conversion_roundtrip);
    g_test_add_func("/xgrid/mixeng/stereo-clears-unused",
                    test_stereo_clears_unused_channels);
    g_test_add_func("/xgrid/mixeng/six-channel-volume",
                    test_six_channel_volume);
    g_test_add_func("/xgrid/mixeng/mono-volume",
                    test_mono_volume_scales_both_halves);
    return g_test_run();
}
