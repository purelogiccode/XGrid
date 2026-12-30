/*
 * xbased HLE GPU - the picture's calibration (hw/xbox/hle/calib.h).
 *
 * The curve and saturation match the XGrid shell's final-blit formulas:
 * gamma level^(100/gamma), contrast 1 + contrast/100 around middle grey,
 * brightness +/-100%, saturation 0..2.
 */
#include "hle_test.h"

#include "hw/xbox/hle/calib.h"

#include <math.h>

static void test_neutral(void)
{
    HleCalib c = {0};
    uint8_t curve[256];
    hle_calib_curve(&c, curve);
    for (int i = 0; i < 256; i++) {
        HT_EQ_INT(curve[i], i);
    }
    HT_CHECK(hle_calib_original(&c));
    HT_CHECK(fabsf(hle_calib_sat(&c) - 1.0f) < 1e-6f);

    c.gamma = 100;
    hle_calib_curve(&c, curve);
    for (int i = 0; i < 256; i++) {
        HT_EQ_INT(curve[i], i);
    }
    HT_CHECK(hle_calib_original(&c));
}

static void test_brightness(void)
{
    HleCalib c = {.gamma = 100, .bright = 50};
    uint8_t curve[256];
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 128);
    HT_EQ_INT(curve[64], 192);
    HT_EQ_INT(curve[128], 255);
    HT_EQ_INT(curve[255], 255);

    c.bright = -50;
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 0);
    HT_EQ_INT(curve[128], 0);
    HT_EQ_INT(curve[191], 64);
    HT_EQ_INT(curve[255], 128);

    c.bright = 100;
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 255);
    c.bright = 500; /* clamped to 100 */
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 255);
    c.bright = -100;
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[255], 0);
    c.bright = -500; /* clamped to -100 */
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[255], 0);
}

static void test_contrast(void)
{
    HleCalib c = {.gamma = 100, .contrast = 100};
    uint8_t curve[256];
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 0);
    HT_EQ_INT(curve[64], 0);
    HT_EQ_INT(curve[128], 129);
    HT_EQ_INT(curve[191], 255);
    HT_EQ_INT(curve[255], 255);

    c.contrast = -100;
    hle_calib_curve(&c, curve);
    for (int i = 0; i < 256; i++) {
        HT_EQ_INT(curve[i], 128);
    }

    c.contrast = 500; /* clamped to 100 */
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[64], 0);
    HT_EQ_INT(curve[191], 255);
}

static void test_gamma(void)
{
    HleCalib c = {.gamma = 50};
    uint8_t curve[256];
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 0);
    HT_EQ_INT(curve[64], 16);
    HT_EQ_INT(curve[128], 64);
    HT_EQ_INT(curve[191], 143);
    HT_EQ_INT(curve[255], 255);

    c.gamma = 200;
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[64], 128);
    HT_EQ_INT(curve[128], 181);
    HT_EQ_INT(curve[191], 221);

    c.gamma = 300;
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[64], 161);
    HT_EQ_INT(curve[128], 203);
    HT_EQ_INT(curve[191], 232);

    c.gamma = 10; /* clamped to 50 */
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[128], 64);
    c.gamma = 1000; /* clamped to 300 */
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[128], 203);
}

static void test_saturation(void)
{
    HleCalib c = {.gamma = 100};
    HT_CHECK(fabsf(hle_calib_sat(&c) - 1.0f) < 1e-6f);
    c.sat = -100;
    HT_CHECK(fabsf(hle_calib_sat(&c) - 0.0f) < 1e-6f);
    c.sat = 50;
    HT_CHECK(fabsf(hle_calib_sat(&c) - 1.5f) < 1e-6f);
    c.sat = 100;
    HT_CHECK(fabsf(hle_calib_sat(&c) - 2.0f) < 1e-6f);
    c.sat = 500; /* clamped to 100 */
    HT_CHECK(fabsf(hle_calib_sat(&c) - 2.0f) < 1e-6f);
    c.sat = -500; /* clamped to -100 */
    HT_CHECK(fabsf(hle_calib_sat(&c) - 0.0f) < 1e-6f);
}

static void test_limited(void)
{
    HleCalib c = {.gamma = 100, .limited = 1};
    uint8_t curve[256];
    hle_calib_curve(&c, curve);
    HT_EQ_INT(curve[0], 16);
    HT_EQ_INT(curve[128], 126);
    HT_EQ_INT(curve[255], 235);
    HT_CHECK(!hle_calib_original(&c));
}

static void test_pixel(void)
{
    HleCalib c = {.gamma = 100};
    uint8_t curve[256], rgb[3];
    hle_calib_curve(&c, curve);

    c.sat = -100;
    rgb[0] = 100;
    rgb[1] = 150;
    rgb[2] = 200;
    hle_calib_pixel(curve, hle_calib_sat(&c), rgb);
    HT_EQ_INT(rgb[0], 143);
    HT_EQ_INT(rgb[1], 143);
    HT_EQ_INT(rgb[2], 143);

    c.sat = 100;
    rgb[0] = 100;
    rgb[1] = 150;
    rgb[2] = 200;
    hle_calib_pixel(curve, hle_calib_sat(&c), rgb);
    HT_EQ_INT(rgb[0], 57);
    HT_EQ_INT(rgb[1], 157);
    HT_EQ_INT(rgb[2], 255);
}

int main(void)
{
    HT_RUN(test_neutral);
    HT_RUN(test_brightness);
    HT_RUN(test_contrast);
    HT_RUN(test_gamma);
    HT_RUN(test_saturation);
    HT_RUN(test_limited);
    HT_RUN(test_pixel);
    HT_DONE();
}
