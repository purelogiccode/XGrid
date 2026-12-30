/*
 * xbased - the picture's calibration (#692): RGB range, brightness,
 * contrast, saturation and gamma, as a display's own settings would make
 * them, after the game's gamma ramp. Brightness, contrast and saturation
 * are -100 to +100 (0 neutral) and gamma is 50 to 300 percent (100
 * neutral), matching the XGrid shell's final-blit adjustments: gamma applies
 * level^(100/gamma), contrast 1 + contrast/100 around middle grey,
 * brightness adds up to the full level, and saturation goes from 0 (grey) to
 * twice as vivid. A zeroed HleCalib (gamma 0) stays neutral for callers that
 * predate the gamma range. The presenter's ramp takes the curve
 * (hle_calib_curve: gamma, contrast, brightness, range, a channel at a
 * time) and its shaders the saturation (hle_calib_sat: each colour away
 * from or towards its own grey); the calibration screen's patterns go
 * through the same two (hle_calib_pixel).
 */
#ifndef XBASED_HLE_CALIB_H
#define XBASED_HLE_CALIB_H

#include <math.h>
#include <stdbool.h>
#include <stdint.h>

typedef struct HleCalib {
    int limited;        /* 1: limited RGB (16-235), for displays that want it */
    int bright, contrast, sat, gamma;
} HleCalib;

static inline int hle_calib_clamp(int v, int lo, int hi)
{
    return v < lo ? lo : v > hi ? hi : v;
}

static inline int hle_calib_gamma(const HleCalib *c)
{
    return c->gamma == 0 ? 100 : hle_calib_clamp(c->gamma, 50, 300);
}

static inline bool hle_calib_original(const HleCalib *c)
{
    return !c->limited && !hle_calib_clamp(c->bright, -100, 100) &&
           !hle_calib_clamp(c->contrast, -100, 100) &&
           !hle_calib_clamp(c->sat, -100, 100) && hle_calib_gamma(c) == 100;
}

/* A channel's level through the curve: gamma (level^e, e from 2 at 50 to
 * 1/3 at 300, black and white kept), contrast (round the middle grey,
 * x0 to x2), brightness (up or down by up to 1.0), then into 16-235 when
 * limited. */
static inline void hle_calib_curve(const HleCalib *c, uint8_t out[256])
{
    const int gamma = hle_calib_gamma(c);
    const double e = 100.0 / (double)gamma;
    const double k = 1.0 + (double)hle_calib_clamp(c->contrast, -100, 100) / 100.0;
    const double b = (double)hle_calib_clamp(c->bright, -100, 100) / 100.0;
    for (unsigned i = 0; i < 256; i++) {
        double x = (double)i / 255.0;
        x = gamma != 100 ? pow(x, e) : x;
        x = 0.5 + (x - 0.5) * k + b;
        x = x < 0.0 ? 0.0 : x > 1.0 ? 1.0 : x;
        x = c->limited ? (16.0 + x * 219.0) / 255.0 : x;
        out[i] = (uint8_t)(x * 255.0 + 0.5);
    }
}

/* The saturation: 0 grey (-100) to twice as vivid (+100), 1 none. */
static inline float hle_calib_sat(const HleCalib *c)
{
    return 1.0f + (float)hle_calib_clamp(c->sat, -100, 100) / 100.0f;
}

/* A pixel through both, as the presenter makes it (its shaders' ramp()) */
static inline void hle_calib_pixel(const uint8_t curve[256], float sat, uint8_t rgb[3])
{
    float r = curve[rgb[0]], g = curve[rgb[1]], b = curve[rgb[2]];
    if (sat != 1.0f) {
        const float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        r = l + (r - l) * sat, g = l + (g - l) * sat, b = l + (b - l) * sat;
    }
    rgb[0] = (uint8_t)(r < 0 ? 0 : r > 255 ? 255 : r + 0.5f);
    rgb[1] = (uint8_t)(g < 0 ? 0 : g > 255 ? 255 : g + 0.5f);
    rgb[2] = (uint8_t)(b < 0 ? 0 : b > 255 ? 255 : b + 0.5f);
}

#endif
