/*
 * XGrid guest memory access.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Tools such as trainers, achievement watchers and save editors need to read
 * and write the Xbox's physical RAM. Requests run on the core's main loop so
 * they never race the main-loop lifetime, and they are restricted to guest RAM:
 * MMIO and device windows are deliberately out of reach.
 *
 * The hash call is a polling watch. It does not install a CPU watchpoint; a
 * caller compares successive hashes to decide whether a range changed.
 */

#ifndef XGRID_MEMORY_H
#define XGRID_MEMORY_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** A read or write is limited to this many bytes per request. */
#define XGRID_MEMORY_MAX_TRANSFER (1024 * 1024)

/* Status values returned by the calls below. */
#define XGRID_MEMORY_OK 0
#define XGRID_MEMORY_NOT_READY (-1)
#define XGRID_MEMORY_BAD_RANGE (-2)
#define XGRID_MEMORY_BAD_ARGUMENT (-3)
#define XGRID_MEMORY_FAULT (-4)
#define XGRID_MEMORY_TIMEOUT (-5)

/** Returns the guest RAM size in bytes, or 0 before the machine exists. */
uint32_t xgrid_memory_size(void);

/**
 * Reads guest physical RAM.
 *
 * @param address Guest physical address below xgrid_memory_size().
 * @param buffer Destination buffer owned by the caller.
 * @param size Number of bytes, at most XGRID_MEMORY_MAX_TRANSFER.
 * @return One of the XGRID_MEMORY_* values.
 */
int xgrid_memory_read(uint32_t address, void *buffer, uint32_t size);

/**
 * Writes guest physical RAM.
 *
 * @param address Guest physical address below xgrid_memory_size().
 * @param buffer Source bytes owned by the caller.
 * @param size Number of bytes, at most XGRID_MEMORY_MAX_TRANSFER.
 * @return One of the XGRID_MEMORY_* values.
 */
int xgrid_memory_write(uint32_t address, const void *buffer, uint32_t size);

/**
 * Computes a 32-bit FNV-1a hash of guest physical RAM. An empty range hashes
 * to the FNV offset basis.
 *
 * @param address Guest physical address below xgrid_memory_size().
 * @param size Number of bytes (chunked internally; no transfer limit).
 * @param hash Receives the hash on success.
 * @return One of the XGRID_MEMORY_* values.
 */
int xgrid_memory_hash(uint32_t address, uint32_t size, uint32_t *hash);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MEMORY_H */
