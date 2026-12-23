/*
 * Small decoded-block cache for compressed XGrid disc drivers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "xgrid-decode-cache.h"

/* Keep the cache small next to guest RAM and the emulator's own state. */
#define XGRID_DECODE_CACHE_BUDGET (2u * 1024u * 1024u)
#define XGRID_DECODE_CACHE_DEFAULT_READAHEAD 2u
#define XGRID_DECODE_CACHE_MAX_READAHEAD 4u

typedef struct XGridDecodeCacheEntry {
    uint64_t block;
    uint64_t stamp;
    uint8_t *data;
    bool valid;
} XGridDecodeCacheEntry;

struct XGridDecodeCache {
    size_t block_size;
    unsigned int capacity;
    unsigned int readahead;
    uint64_t stamp;
    uint64_t last_block;
    bool has_last;
    XGridDecodeCacheEntry *entries;
    uint8_t *storage;
    XGridDecodeCacheStats stats;
};

static unsigned int configured_readahead(unsigned int fallback,
                                         unsigned int maximum)
{
    const char *text = g_getenv("XGRID_MEDIA_READAHEAD");
    char *end = NULL;
    long value;

    if (text == NULL || text[0] == '\0') {
        return fallback > maximum ? maximum : fallback;
    }

    value = strtol(text, &end, 10);
    if (end == text || *end != '\0' || value < 0) {
        return fallback > maximum ? maximum : fallback;
    }

    if ((unsigned long)value > maximum) {
        return maximum;
    }

    return (unsigned int)value;
}

XGridDecodeCache *xgrid_decode_cache_new(size_t block_size,
                                         unsigned int max_blocks)
{
    XGridDecodeCache *cache;
    unsigned int capacity;
    unsigned int readahead;

    if (block_size == 0) {
        return NULL;
    }

    if (max_blocks == 0) {
        max_blocks = 1;
    }

    capacity = (unsigned int)(XGRID_DECODE_CACHE_BUDGET / block_size);
    if (capacity < 1) {
        capacity = 1;
    }
    if (capacity > max_blocks) {
        capacity = max_blocks;
    }

    cache = g_new0(XGridDecodeCache, 1);
    cache->block_size = block_size;
    cache->capacity = capacity;
    cache->entries = g_new0(XGridDecodeCacheEntry, capacity);
    cache->storage = g_malloc_n(capacity, block_size);
    for (unsigned int index = 0; index < capacity; index++) {
        cache->entries[index].data = cache->storage + (index * block_size);
    }

    readahead =
        capacity > 1 ? MIN(XGRID_DECODE_CACHE_MAX_READAHEAD, capacity - 1) : 0;
    if (readahead > XGRID_DECODE_CACHE_DEFAULT_READAHEAD) {
        readahead = XGRID_DECODE_CACHE_DEFAULT_READAHEAD;
    }
    cache->readahead =
        configured_readahead(readahead, capacity > 1 ? capacity - 1 : 0);
    return cache;
}

void xgrid_decode_cache_free(XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return;
    }

    g_free(cache->entries);
    g_free(cache->storage);
    g_free(cache);
}

void xgrid_decode_cache_set_readahead(XGridDecodeCache *cache,
                                      unsigned int blocks)
{
    if (cache == NULL) {
        return;
    }

    unsigned int maximum = cache->capacity > 1 ? cache->capacity - 1 : 0;
    cache->readahead = MIN(blocks, maximum);
}

unsigned int xgrid_decode_cache_readahead(const XGridDecodeCache *cache)
{
    return cache != NULL ? cache->readahead : 0;
}

static XGridDecodeCacheEntry *find_entry(XGridDecodeCache *cache,
                                         uint64_t block)
{
    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        if (entry->valid && entry->block == block) {
            return entry;
        }
    }

    return NULL;
}

static XGridDecodeCacheEntry *take_slot(XGridDecodeCache *cache)
{
    XGridDecodeCacheEntry *oldest;

    if (cache->capacity == 0) {
        return NULL;
    }

    oldest = &cache->entries[0];
    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        if (!entry->valid) {
            return entry;
        }
        if (entry->stamp < oldest->stamp) {
            oldest = entry;
        }
    }

    if (oldest->valid) {
        cache->stats.evictions++;
        oldest->valid = false;
    }

    return oldest;
}

static int load_entry(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                      void *opaque, uint64_t block, XGridDecodeCacheEntry **out)
{
    XGridDecodeCacheEntry *entry = take_slot(cache);
    int ret;

    if (entry == NULL) {
        return -EINVAL;
    }

    ret = decode(opaque, block, entry->data);
    if (ret < 0) {
        entry->valid = false;
        return ret;
    }

    entry->block = block;
    entry->stamp = ++cache->stamp;
    entry->valid = true;
    *out = entry;
    return 0;
}

static void prefetch_ahead(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                           void *opaque, uint64_t block)
{
    for (unsigned int ahead = 1; ahead <= cache->readahead; ahead++) {
        uint64_t next = block + ahead;
        XGridDecodeCacheEntry *entry;

        if (next < block || find_entry(cache, next) != NULL) {
            continue;
        }

        entry = take_slot(cache);
        if (entry == NULL) {
            break;
        }
        if (decode(opaque, next, entry->data) < 0) {
            entry->valid = false;
            break;
        }

        entry->block = next;
        entry->stamp = ++cache->stamp;
        entry->valid = true;
        cache->stats.readahead++;
    }
}

int xgrid_decode_cache_get(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                           void *opaque, uint64_t block, const uint8_t **data)
{
    XGridDecodeCacheEntry *entry;
    bool sequential;
    int ret;

    if (cache == NULL || decode == NULL || data == NULL) {
        return -EINVAL;
    }

    sequential = cache->has_last && block == cache->last_block + 1;
    entry = find_entry(cache, block);
    if (entry != NULL) {
        cache->stats.hits++;
        entry->stamp = ++cache->stamp;
    } else {
        cache->stats.misses++;
        ret = load_entry(cache, decode, opaque, block, &entry);
        if (ret < 0) {
            cache->has_last = false;
            return ret;
        }
    }

    *data = entry->data;
    cache->last_block = block;
    cache->has_last = true;

    if (sequential && cache->readahead > 0) {
        prefetch_ahead(cache, decode, opaque, block);
    }

    return 0;
}

void xgrid_decode_cache_stats(const XGridDecodeCache *cache,
                              XGridDecodeCacheStats *stats)
{
    if (cache == NULL || stats == NULL) {
        return;
    }

    *stats = cache->stats;
}

void xgrid_decode_cache_reset(XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return;
    }

    for (unsigned int index = 0; index < cache->capacity; index++) {
        cache->entries[index].valid = false;
        cache->entries[index].block = 0;
        cache->entries[index].stamp = 0;
    }

    cache->stamp = 0;
    cache->last_block = 0;
    cache->has_last = false;
    memset(&cache->stats, 0, sizeof(cache->stats));
}
