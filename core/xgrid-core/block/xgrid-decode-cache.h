/*
 * Small decoded-block cache for compressed XGrid disc drivers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * CHD, CCI and ZArchive decode blocks on demand. Keeping recent decoded
 * blocks turns sector walks and overlapping reads into copies; sequential
 * access optionally decodes later blocks on a worker thread so an FMV stream
 * does not pay every decode on the guest read path. Random seeks cancel the
 * queued sequence and guest reads take priority over starting new prefetch
 * work, so prefetching never changes the logical byte stream and guest misses
 * wait behind at most one in-flight decode.
 */
#ifndef XGRID_DECODE_CACHE_H
#define XGRID_DECODE_CACHE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/** Upper bound passed by the compressed-image drivers. */
#define XGRID_DECODE_CACHE_MAX_BLOCKS 256u

typedef struct XGridDecodeCache XGridDecodeCache;

/** Decodes one block into @out. Returns 0 or a negative errno. */
typedef int (*XGridDecodeBlockFn)(void *opaque, uint64_t block, uint8_t *out);

/** Cache counters, used by tests and diagnostics. */
typedef struct XGridDecodeCacheStats {
    uint64_t hits;
    uint64_t misses;
    uint64_t evictions;
    uint64_t readahead;
} XGridDecodeCacheStats;

/**
 * Creates a cache for fixed-size blocks. The capacity is bounded by a bounded
 * byte budget and @p max_blocks; read-ahead defaults to 2 blocks when the
 * capacity allows and can be overridden by XGRID_MEDIA_READAHEAD (0 disables).
 * Decode callbacks may be invoked from the cache's worker thread and are
 * serialised with guest reads of the same cache.
 */
XGridDecodeCache *xgrid_decode_cache_new(size_t block_size,
                                         unsigned int max_blocks);

/** Releases a cache and stops its worker. Safe on NULL. */
void xgrid_decode_cache_free(XGridDecodeCache *cache);

/** Sets the number of blocks prefetched on a sequential access. */
void xgrid_decode_cache_set_readahead(XGridDecodeCache *cache,
                                      unsigned int blocks);

/** Returns the configured sequential read-ahead block count. */
unsigned int xgrid_decode_cache_readahead(const XGridDecodeCache *cache);

/**
 * Returns the decoded bytes for @p block through @p data. A miss decodes the
 * block; a sequential hit or miss may also queue later blocks for the worker.
 * Returns 0 or a negative errno; failure leaves the stream unchanged.
 */
int xgrid_decode_cache_get(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                           void *opaque, uint64_t block, const uint8_t **data);

/**
 * Waits until the worker has no queued or in-flight prefetch. The cache stays
 * usable afterwards; this is intended for tests and orderly reset.
 */
void xgrid_decode_cache_wait_idle(XGridDecodeCache *cache);

/** Copies the cache counters. */
void xgrid_decode_cache_stats(const XGridDecodeCache *cache,
                              XGridDecodeCacheStats *stats);

/** Drops cached blocks, cancels prefetch and resets counters. */
void xgrid_decode_cache_reset(XGridDecodeCache *cache);

#endif /* XGRID_DECODE_CACHE_H */
