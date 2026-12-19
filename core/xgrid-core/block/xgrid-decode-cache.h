/*
 * Small decoded-block cache for compressed XGrid disc drivers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * CHD, CCI and ZArchive decode blocks on demand. Keeping a few recent decoded
 * blocks turns sector walks and overlapping reads into copies; sequential
 * access optionally decodes the next blocks ahead so an FMV stream does not
 * pay one decode per read. Random seeks clear the sequential path, so cache
 * hits never change the logical byte stream.
 */
#ifndef XGRID_DECODE_CACHE_H
#define XGRID_DECODE_CACHE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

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
 * Creates a cache for fixed-size blocks. The capacity is bounded by a small
 * byte budget and @p max_blocks; read-ahead defaults to 2 blocks when the
 * capacity allows and can be overridden by XGRID_MEDIA_READAHEAD (0 disables).
 */
XGridDecodeCache *xgrid_decode_cache_new(size_t block_size,
                                         unsigned int max_blocks);

/** Releases a cache. Safe on NULL. */
void xgrid_decode_cache_free(XGridDecodeCache *cache);

/** Sets the number of blocks prefetched on a sequential access. */
void xgrid_decode_cache_set_readahead(XGridDecodeCache *cache,
                                      unsigned int blocks);

/** Returns the configured sequential read-ahead block count. */
unsigned int xgrid_decode_cache_readahead(const XGridDecodeCache *cache);

/**
 * Returns the decoded bytes for @p block through @p data. A miss decodes the
 * block; a sequential hit or miss may also decode later blocks ahead into the
 * cache. Returns 0 or a negative errno; failure leaves the stream unchanged.
 */
int xgrid_decode_cache_get(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                           void *opaque, uint64_t block, const uint8_t **data);

/** Copies the cache counters. */
void xgrid_decode_cache_stats(const XGridDecodeCache *cache,
                              XGridDecodeCacheStats *stats);

/** Drops cached blocks and resets counters. */
void xgrid_decode_cache_reset(XGridDecodeCache *cache);

#endif /* XGRID_DECODE_CACHE_H */
