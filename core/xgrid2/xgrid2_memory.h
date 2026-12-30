/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - guest physical RAM
 * validation and hashing helpers for the host's MEMORY commands.
 */
#ifndef XGRID2_MEMORY_H
#define XGRID2_MEMORY_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Largest single read or write accepted by the control protocol. */
#define XGRID2_MEMORY_MAX_TRANSFER (1024u * 1024u)

/* Status values returned by the memory helpers and the host dispatch. They
 * match the XGRID_MEMORY_* statuses of the primary core. */
#define XGRID2_MEMORY_OK 0
#define XGRID2_MEMORY_NOT_READY (-1)
#define XGRID2_MEMORY_BAD_RANGE (-2)
#define XGRID2_MEMORY_BAD_ARGUMENT (-3)
#define XGRID2_MEMORY_FAULT (-4)
#define XGRID2_MEMORY_TIMEOUT (-5)

/**
 * Validates a guest physical RAM range against the core's RAM size and an
 * optional per-transfer cap (0: no cap). Returns XGRID2_MEMORY_OK,
 * XGRID2_MEMORY_NOT_READY when the RAM size is zero, or
 * XGRID2_MEMORY_BAD_RANGE when the range or transfer size is outside RAM.
 */
int xgrid2_memory_range_check(uint32_t ram_size, uint32_t address,
                              uint32_t size, uint32_t max_size);

/** FNV-1a 32-bit hash of a byte range; an empty range hashes to offset basis. */
uint32_t xgrid2_memory_hash(const void *data, size_t size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_MEMORY_H */
