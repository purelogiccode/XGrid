/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - guest physical RAM
 * validation and hashing helpers for the host's MEMORY commands.
 */
#include "xgrid2_memory.h"

#define XGRID2_MEMORY_FNV_OFFSET 2166136261u
#define XGRID2_MEMORY_FNV_PRIME 16777619u

int xgrid2_memory_range_check(uint32_t ram_size, uint32_t address,
                              uint32_t size, uint32_t max_size)
{
    if (ram_size == 0) {
        return XGRID2_MEMORY_NOT_READY;
    }
    if (max_size != 0 && size > max_size) {
        return XGRID2_MEMORY_BAD_RANGE;
    }
    if ((uint64_t)address + (uint64_t)size > (uint64_t)ram_size) {
        return XGRID2_MEMORY_BAD_RANGE;
    }
    return XGRID2_MEMORY_OK;
}

uint32_t xgrid2_memory_hash(const void *data, size_t size)
{
    const uint8_t *bytes = data;
    uint32_t hash = XGRID2_MEMORY_FNV_OFFSET;
    for (size_t i = 0; i < size; i++) {
        hash ^= bytes[i];
        hash *= XGRID2_MEMORY_FNV_PRIME;
    }
    return hash;
}
