/*
 * Minimal QEMU byte-order helpers for the shared XGrid ZArchive reader.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#ifndef XGRID_QEMU_COMPAT_BSWAP_H
#define XGRID_QEMU_COMPAT_BSWAP_H

#include <stdint.h>

static inline uint16_t xgrid_ld_be16(const void *ptr)
{
    const uint8_t *p = ptr;
    return (uint16_t)(((uint16_t)p[0] << 8) | (uint16_t)p[1]);
}

static inline uint32_t xgrid_ld_be32(const void *ptr)
{
    const uint8_t *p = ptr;
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) |
           ((uint32_t)p[2] << 8) | (uint32_t)p[3];
}

static inline uint64_t xgrid_ld_be64(const void *ptr)
{
    const uint8_t *p = ptr;
    return ((uint64_t)xgrid_ld_be32(p) << 32) | xgrid_ld_be32(p + 4);
}

static inline int lduw_be_p(const void *ptr)
{
    return (int)xgrid_ld_be16(ptr);
}

static inline int ldl_be_p(const void *ptr)
{
    return (int)xgrid_ld_be32(ptr);
}

static inline uint64_t ldq_be_p(const void *ptr)
{
    return xgrid_ld_be64(ptr);
}

static inline void stw_le_p(void *ptr, uint16_t value)
{
    uint8_t *p = ptr;
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static inline void stl_le_p(void *ptr, uint32_t value)
{
    uint8_t *p = ptr;
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static inline void stq_le_p(void *ptr, uint64_t value)
{
    stl_le_p(ptr, (uint32_t)value);
    stl_le_p((uint8_t *)ptr + 4, (uint32_t)(value >> 32));
}

#endif /* XGRID_QEMU_COMPAT_BSWAP_H */
