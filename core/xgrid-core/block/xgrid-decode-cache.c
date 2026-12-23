/*
 * Small decoded-block cache for compressed XGrid disc drivers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "xgrid-decode-cache.h"

/*
 * Larger images need enough decoded history to cover a DVD stream plus the
 * sectors around it, while staying small next to guest RAM.
 */
#define XGRID_DECODE_CACHE_BUDGET (16u * 1024u * 1024u)
#define XGRID_DECODE_CACHE_DEFAULT_READAHEAD 2u
#define XGRID_DECODE_CACHE_MAX_READAHEAD 4u

typedef enum XGridDecodeEntryState {
    XGRID_DECODE_ENTRY_INVALID,
    XGRID_DECODE_ENTRY_PENDING,
    XGRID_DECODE_ENTRY_VALID,
} XGridDecodeEntryState;

typedef struct XGridDecodeCacheEntry {
    uint64_t block;
    uint64_t stamp;
    uint8_t *data;
    XGridDecodeEntryState state;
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

    XGridDecodeBlockFn decode;
    void *opaque;

    QemuMutex lock;
    QemuCond cond;
    QemuMutex decode_lock;
    QemuThread thread;
    bool worker_busy;
    bool stop;
    uint64_t prefetch_next;
    unsigned int prefetch_remaining;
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

static XGridDecodeCacheEntry *find_entry(XGridDecodeCache *cache,
                                         uint64_t block)
{
    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        if (entry->state != XGRID_DECODE_ENTRY_INVALID &&
            entry->block == block) {
            return entry;
        }
    }

    return NULL;
}

static XGridDecodeCacheEntry *find_invalid(XGridDecodeCache *cache)
{
    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        if (entry->state == XGRID_DECODE_ENTRY_INVALID) {
            return entry;
        }
    }

    return NULL;
}

static XGridDecodeCacheEntry *evict_oldest(XGridDecodeCache *cache)
{
    XGridDecodeCacheEntry *oldest = NULL;

    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        if (entry->state != XGRID_DECODE_ENTRY_VALID) {
            continue;
        }
        if (oldest == NULL || entry->stamp < oldest->stamp) {
            oldest = entry;
        }
    }

    if (oldest != NULL) {
        oldest->state = XGRID_DECODE_ENTRY_INVALID;
        cache->stats.evictions++;
    }

    return oldest;
}

static unsigned int invalid_entries(XGridDecodeCache *cache)
{
    unsigned int count = 0;

    for (unsigned int index = 0; index < cache->capacity; index++) {
        if (cache->entries[index].state == XGRID_DECODE_ENTRY_INVALID) {
            count++;
        }
    }

    return count;
}

static void schedule_prefetch(XGridDecodeCache *cache, uint64_t block)
{
    unsigned int ahead;
    unsigned int missing = 0;

    if (cache->readahead == 0 || block == UINT64_MAX) {
        cache->prefetch_remaining = 0;
        return;
    }

    ahead = MIN((uint64_t)cache->readahead, UINT64_MAX - block);
    for (unsigned int offset = 1; offset <= ahead; offset++) {
        if (find_entry(cache, block + offset) == NULL) {
            missing++;
        }
    }

    while (invalid_entries(cache) < missing) {
        if (evict_oldest(cache) == NULL) {
            break;
        }
    }

    cache->prefetch_next = block + 1;
    cache->prefetch_remaining = ahead;
    qemu_cond_signal(&cache->cond);
}

static void *decode_worker(void *opaque)
{
    XGridDecodeCache *cache = opaque;

    qemu_mutex_lock(&cache->lock);
    for (;;) {
        while (!cache->stop && cache->prefetch_remaining == 0) {
            qemu_cond_wait(&cache->cond, &cache->lock);
        }
        if (cache->stop) {
            break;
        }

        uint64_t block = cache->prefetch_next++;
        cache->prefetch_remaining--;

        if (find_entry(cache, block) != NULL) {
            qemu_cond_broadcast(&cache->cond);
            continue;
        }

        XGridDecodeCacheEntry *entry = find_invalid(cache);
        if (entry == NULL) {
            cache->prefetch_remaining = 0;
            qemu_cond_broadcast(&cache->cond);
            continue;
        }

        entry->state = XGRID_DECODE_ENTRY_PENDING;
        entry->block = block;
        cache->worker_busy = true;
        qemu_mutex_unlock(&cache->lock);

        qemu_mutex_lock(&cache->decode_lock);
        int ret = cache->decode(cache->opaque, block, entry->data);
        qemu_mutex_unlock(&cache->decode_lock);

        qemu_mutex_lock(&cache->lock);
        if (ret == 0) {
            entry->state = XGRID_DECODE_ENTRY_VALID;
            entry->stamp = ++cache->stamp;
            cache->stats.readahead++;
        } else {
            entry->state = XGRID_DECODE_ENTRY_INVALID;
        }
        cache->worker_busy = false;
        qemu_cond_broadcast(&cache->cond);
    }
    qemu_mutex_unlock(&cache->lock);

    return NULL;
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

    qemu_mutex_init(&cache->lock);
    qemu_mutex_init(&cache->decode_lock);
    qemu_cond_init(&cache->cond);
    qemu_thread_create(&cache->thread, "xgrid-decode", decode_worker, cache,
                       QEMU_THREAD_JOINABLE);
    return cache;
}

void xgrid_decode_cache_free(XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return;
    }

    qemu_mutex_lock(&cache->lock);
    cache->stop = true;
    cache->prefetch_remaining = 0;
    qemu_cond_broadcast(&cache->cond);
    qemu_mutex_unlock(&cache->lock);

    qemu_thread_join(&cache->thread);
    qemu_cond_destroy(&cache->cond);
    qemu_mutex_destroy(&cache->lock);
    qemu_mutex_destroy(&cache->decode_lock);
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
    qemu_mutex_lock(&cache->lock);
    cache->readahead = MIN(blocks, maximum);
    if (cache->readahead == 0) {
        cache->prefetch_remaining = 0;
    }
    qemu_mutex_unlock(&cache->lock);
}

unsigned int xgrid_decode_cache_readahead(const XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return 0;
    }

    XGridDecodeCache *mutable_cache = (XGridDecodeCache *)cache;
    qemu_mutex_lock(&mutable_cache->lock);
    unsigned int readahead = cache->readahead;
    qemu_mutex_unlock(&mutable_cache->lock);
    return readahead;
}

int xgrid_decode_cache_get(XGridDecodeCache *cache, XGridDecodeBlockFn decode,
                           void *opaque, uint64_t block, const uint8_t **data)
{
    XGridDecodeCacheEntry *entry;

    if (cache == NULL || decode == NULL || data == NULL) {
        return -EINVAL;
    }

    qemu_mutex_lock(&cache->lock);
    cache->decode = decode;
    cache->opaque = opaque;

    bool sequential = cache->has_last && cache->last_block != UINT64_MAX &&
                      block == cache->last_block + 1;

    for (;;) {
        entry = find_entry(cache, block);
        if (entry != NULL && entry->state == XGRID_DECODE_ENTRY_PENDING) {
            qemu_cond_wait(&cache->cond, &cache->lock);
            continue;
        }
        if (entry != NULL) {
            cache->stats.hits++;
            entry->stamp = ++cache->stamp;
            break;
        }

        entry = find_invalid(cache);
        if (entry == NULL) {
            entry = evict_oldest(cache);
        }
        if (entry == NULL) {
            qemu_cond_wait(&cache->cond, &cache->lock);
            continue;
        }

        cache->stats.misses++;
        entry->state = XGRID_DECODE_ENTRY_PENDING;
        entry->block = block;
        qemu_mutex_unlock(&cache->lock);

        qemu_mutex_lock(&cache->decode_lock);
        int ret = decode(opaque, block, entry->data);
        qemu_mutex_unlock(&cache->decode_lock);

        qemu_mutex_lock(&cache->lock);
        if (ret < 0) {
            entry->state = XGRID_DECODE_ENTRY_INVALID;
            cache->has_last = false;
            qemu_cond_broadcast(&cache->cond);
            qemu_mutex_unlock(&cache->lock);
            return ret;
        }

        entry->state = XGRID_DECODE_ENTRY_VALID;
        entry->stamp = ++cache->stamp;
        qemu_cond_broadcast(&cache->cond);
        break;
    }

    *data = entry->data;
    cache->last_block = block;
    cache->has_last = true;

    if (sequential) {
        schedule_prefetch(cache, block);
    }

    qemu_mutex_unlock(&cache->lock);
    return 0;
}

void xgrid_decode_cache_wait_idle(XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return;
    }

    qemu_mutex_lock(&cache->lock);
    while (cache->prefetch_remaining > 0 || cache->worker_busy) {
        qemu_cond_wait(&cache->cond, &cache->lock);
    }
    qemu_mutex_unlock(&cache->lock);
}

void xgrid_decode_cache_stats(const XGridDecodeCache *cache,
                              XGridDecodeCacheStats *stats)
{
    if (cache == NULL || stats == NULL) {
        return;
    }

    XGridDecodeCache *mutable_cache = (XGridDecodeCache *)cache;
    qemu_mutex_lock(&mutable_cache->lock);
    *stats = cache->stats;
    qemu_mutex_unlock(&mutable_cache->lock);
}

void xgrid_decode_cache_reset(XGridDecodeCache *cache)
{
    if (cache == NULL) {
        return;
    }

    qemu_mutex_lock(&cache->lock);
    cache->prefetch_remaining = 0;
    while (cache->worker_busy) {
        qemu_cond_wait(&cache->cond, &cache->lock);
    }

    for (unsigned int index = 0; index < cache->capacity; index++) {
        cache->entries[index].state = XGRID_DECODE_ENTRY_INVALID;
        cache->entries[index].block = 0;
        cache->entries[index].stamp = 0;
    }

    cache->stamp = 0;
    cache->last_block = 0;
    cache->has_last = false;
    memset(&cache->stats, 0, sizeof(cache->stats));
    qemu_mutex_unlock(&cache->lock);
}
