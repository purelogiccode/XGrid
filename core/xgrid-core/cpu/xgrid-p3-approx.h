/*
 * Pentium III SSE reciprocal and reciprocal-square-root approximation.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The console's Pentium III does not compute exact 1/x or 1/sqrt(x) for
 * RCPSS/RCPPS and RSQRTSS/RSQRTPS. It uses the same table-based
 * approximation as Bochs's cpu/sse_rcp.cc (tables in xgrid-p3-tables.h),
 * so host floating-point results are not bit-identical to the console and
 * can make physics or recorded-input replays drift.
 *
 * Unlike SQRTSS/SQRTPS, these instructions do not touch MXCSR exception
 * flags; the rounding mode, FTZ and DAZ do not affect the result either.
 * The operations are therefore pure bit transforms.
 */

#ifndef XGRID_P3_APPROX_H
#define XGRID_P3_APPROX_H

#include "xgrid-p3-tables.h"

/* IEEE-754 single-precision values, passed and returned as raw bits. */

static inline uint32_t xgrid_p3_rcp(uint32_t bits)
{
    const uint32_t sign = bits & 0x80000000u;
    const uint32_t abs = bits & 0x7fffffffu;

    /* Zero and denormals: signed infinity. */
    if (abs < 0x00800000u) {
        return sign | 0x7f800000u;
    }

    /* NaNs: quieted, keeping sign and payload. */
    if (abs > 0x7f800000u) {
        return bits | 0x00400000u;
    }

    /* Infinity, and exponents whose reciprocal is under the normal range. */
    if (abs >= 0x7e800000u) {
        return sign;
    }

    const uint32_t exp = abs >> 23;
    const uint32_t frac = (abs >> 12) & 0x7ffu;

    return sign | ((253u - exp) << 23) |
           ((uint32_t)xgrid_p3_rcp_table[frac] << 8);
}

static inline uint32_t xgrid_p3_rsqrt(uint32_t bits)
{
    const uint32_t sign = bits & 0x80000000u;
    const uint32_t abs = bits & 0x7fffffffu;

    /* Zero and denormals: signed infinity. */
    if (abs < 0x00800000u) {
        return sign | 0x7f800000u;
    }

    /* NaNs: quieted, keeping sign and payload. */
    if (abs > 0x7f800000u) {
        return bits | 0x00400000u;
    }

    /* Negative normals and -infinity: the x86 default quiet NaN. */
    if (sign != 0) {
        return 0xffc00000u;
    }

    /* +infinity: zero. */
    if (abs == 0x7f800000u) {
        return 0;
    }

    const int32_t exp = (int32_t)(abs >> 23);
    const int32_t delta = exp - 0x7f;
    const int32_t half = delta >= 0 ? delta / 2 : (delta - 1) / 2;
    const uint32_t out_exp = (uint32_t)(0x7e - half);
    const uint16_t *table =
        (exp & 1) ? xgrid_p3_rsqrt_table1 : xgrid_p3_rsqrt_table0;
    const uint32_t frac = (abs >> 13) & 0x3ffu;

    return (out_exp << 23) | ((uint32_t)table[frac] << 8);
}

#endif /* XGRID_P3_APPROX_H */
