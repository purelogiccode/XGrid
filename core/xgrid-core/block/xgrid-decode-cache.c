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
    uint8_t *data;
    XGridDecodeEntryState state;
    int hash_next;
    int lru_prev;
    int lru_next;
    int free_next;
} XGridDecodeCacheEntry;

struct XGridDecodeCache {
    size_t block_size;
    unsigned int capacity;
    unsigned int readahead;
    uint64_t last_block;
    bool has_last;
    XGridDecodeCacheEntry *entries;
    uint8_t *storage;

    /*
     * Invalid entries sit on a singly-linked free list. Valid entries are
     * indexed by a chained hash table for O(1) lookup and linked in LRU order
     * for O(1) eviction. Pending entries are in the hash table but not the
     * LRU list so they cannot be evicted while a decoder writes into them.
     */
    int *buckets;
    unsigned int bucket_count;
    int free_head;
    unsigned int free_count;
    int lru_head;
    int lru_tail;
    XGridDecodeCacheStats stats;

    XGridDecodeBlockFn prefetch_decode;
    void *prefetch_opaque;

    QemuMutex lock;
    QemuCond cond;
    QemuMutex decode_lock;
    QemuThread thread;
    bool worker_busy;
    bool stop;
    unsigned int guest_depth;
    unsigned int cancel_generation;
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

static inline unsigned int block_bucket(const XGridDecodeCache *cache,
                                        uint64_t block)
{
    uint64_t hash = block * UINT64_C(0x9E3779B97F4A7C15);
    hash ^= hash >> 32;
    return (unsigned int)hash & (cache->bucket_count - 1);
}

static int find_entry_index(const XGridDecodeCache *cache, uint64_t block)
{
    unsigned int bucket = block_bucket(cache, block);

    for (int index = cache->buckets[bucket]; index >= 0;
         index = cache->entries[index].hash_next) {
        if (cache->entries[index].state != XGRID_DECODE_ENTRY_INVALID &&
            cache->entries[index].block == block) {
            return index;
        }
    }

    return -1;
}

static void hash_insert_entry(XGridDecodeCache *cache, int index,
                              uint64_t block)
{
    XGridDecodeCacheEntry *entry = &cache->entries[index];
    unsigned int bucket = block_bucket(cache, block);

    entry->block = block;
    entry->hash_next = cache->buckets[bucket];
    cache->buckets[bucket] = index;
}

static void hash_remove_entry(XGridDecodeCache *cache, int index)
{
    XGridDecodeCacheEntry *entry = &cache->entries[index];
    unsigned int bucket = block_bucket(cache, entry->block);
    int *link = &cache->buckets[bucket];

    while (*link >= 0) {
        if (*link == index) {
            *link = entry->hash_next;
            entry->hash_next = -1;
            return;
        }
        link = &cache->entries[*link].hash_next;
    }

    g_assert_not_reached();
}

static void lru_remove_entry(XGridDecodeCache *cache, int index)
{
    XGridDecodeCacheEntry *entry = &cache->entries[index];

    if (entry->lru_prev >= 0) {
        cache->entries[entry->lru_prev].lru_next = entry->lru_next;
    } else {
        cache->lru_head = entry->lru_next;
    }
    if (entry->lru_next >= 0) {
        cache->entries[entry->lru_next].lru_prev = entry->lru_prev;
    } else {
        cache->lru_tail = entry->lru_prev;
    }
    entry->lru_prev = -1;
    entry->lru_next = -1;
}

static void lru_append_entry(XGridDecodeCache *cache, int index)
{
    XGridDecodeCacheEntry *entry = &cache->entries[index];

    entry->lru_prev = cache->lru_tail;
    entry->lru_next = -1;
    if (cache->lru_tail >= 0) {
        cache->entries[cache->lru_tail].lru_next = index;
    } else {
        cache->lru_head = index;
    }
    cache->lru_tail = index;
}

static void lru_touch_entry(XGridDecodeCache *cache, int index)
{
    if (cache->lru_tail == index) {
        return;
    }
    lru_remove_entry(cache, index);
    lru_append_entry(cache, index);
}

static int alloc_free_entry(XGridDecodeCache *cache)
{
    if (cache->free_head < 0) {
        return -1;
    }

    int index = cache->free_head;
    XGridDecodeCacheEntry *entry = &cache->entries[index];
    cache->free_head = entry->free_next;
    entry->free_next = -1;
    cache->free_count--;
    return index;
}

static void push_free_entry(XGridDecodeCache *cache, int index)
{
    XGridDecodeCacheEntry *entry = &cache->entries[index];
    entry->free_next = cache->free_head;
    cache->free_head = index;
    cache->free_count++;
}

static int evict_lru_entry(XGridDecodeCache *cache)
{
    if (cache->lru_head < 0) {
        return -1;
    }

    int index = cache->lru_head;
    XGridDecodeCacheEntry *entry = &cache->entries[index];
    hash_remove_entry(cache, index);
    lru_remove_entry(cache, index);
    entry->state = XGRID_DECODE_ENTRY_INVALID;
    entry->block = 0;
    push_free_entry(cache, index);
    cache->stats.evictions++;
    return index;
}

static void init_entries(XGridDecodeCache *cache)
{
    for (unsigned int index = 0; index < cache->capacity; index++) {
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        entry->state = XGRID_DECODE_ENTRY_INVALID;
        entry->block = 0;
        entry->hash_next = -1;
        entry->lru_prev = -1;
        entry->lru_next = -1;
        entry->free_next = index + 1 < cache->capacity ? (int)(index + 1) : -1;
    }
    for (unsigned int bucket = 0; bucket < cache->bucket_count; bucket++) {
        cache->buckets[bucket] = -1;
    }
    cache->free_head = cache->capacity > 0 ? 0 : -1;
    cache->free_count = cache->capacity;
    cache->lru_head = -1;
    cache->lru_tail = -1;
    cache->last_block = 0;
    cache->has_last = false;
    cache->prefetch_next = 0;
    cache->prefetch_remaining = 0;
    cache->prefetch_decode = NULL;
    cache->prefetch_opaque = NULL;
    memset(&cache->stats, 0, sizeof(cache->stats));
}

static void cancel_prefetch_locked(XGridDecodeCache *cache)
{
    bool had_work = cache->prefetch_remaining > 0 || cache->worker_busy;
    cache->prefetch_remaining = 0;
    if (had_work) {
        cache->cancel_generation++;
        qemu_cond_broadcast(&cache->cond);
    }
}

static void finish_guest_locked(XGridDecodeCache *cache)
{
    assert(cache->guest_depth > 0);
    cache->guest_depth--;
    if (cache->guest_depth == 0 && cache->prefetch_remaining > 0) {
        qemu_cond_broadcast(&cache->cond);
    }
}

static void schedule_prefetch(XGridDecodeCache *cache, uint64_t block,
                              XGridDecodeBlockFn decode, void *opaque)
{
    unsigned int ahead;
    unsigned int missing = 0;

    if (cache->readahead == 0 || block == UINT64_MAX) {
        cache->prefetch_remaining = 0;
        return;
    }

    ahead = MIN((uint64_t)cache->readahead, UINT64_MAX - block);
    for (unsigned int offset = 1; offset <= ahead; offset++) {
        if (find_entry_index(cache, block + offset) < 0) {
            missing++;
        }
    }

    while (cache->free_count < missing) {
        if (evict_lru_entry(cache) < 0) {
            break;
        }
    }

    cache->prefetch_decode = decode;
    cache->prefetch_opaque = opaque;
    cache->prefetch_next = block + 1;
    cache->prefetch_remaining = ahead;
    qemu_cond_signal(&cache->cond);
}

static void *decode_worker(void *opaque)
{
    XGridDecodeCache *cache = opaque;

    qemu_mutex_lock(&cache->lock);
    for (;;) {
        while (!cache->stop &&
               (cache->prefetch_remaining == 0 || cache->guest_depth > 0)) {
            qemu_cond_wait(&cache->cond, &cache->lock);
        }
        if (cache->stop) {
            break;
        }

        uint64_t block = cache->prefetch_next++;
        cache->prefetch_remaining--;

        if (find_entry_index(cache, block) >= 0) {
            qemu_cond_broadcast(&cache->cond);
            continue;
        }

        int index = alloc_free_entry(cache);
        if (index < 0) {
            cache->prefetch_remaining = 0;
            qemu_cond_broadcast(&cache->cond);
            continue;
        }

        XGridDecodeCacheEntry *entry = &cache->entries[index];
        entry->state = XGRID_DECODE_ENTRY_PENDING;
        hash_insert_entry(cache, index, block);
        XGridDecodeBlockFn decode = cache->prefetch_decode;
        void *decode_opaque = cache->prefetch_opaque;
        unsigned int generation = cache->cancel_generation;
        cache->worker_busy = true;
        qemu_mutex_unlock(&cache->lock);

        qemu_mutex_lock(&cache->decode_lock);
        qemu_mutex_lock(&cache->lock);
        if (cache->stop || cache->cancel_generation != generation ||
            decode == NULL) {
            hash_remove_entry(cache, index);
            entry->state = XGRID_DECODE_ENTRY_INVALID;
            entry->block = 0;
            push_free_entry(cache, index);
            cache->worker_busy = false;
            qemu_cond_broadcast(&cache->cond);
            qemu_mutex_unlock(&cache->lock);
            qemu_mutex_unlock(&cache->decode_lock);
            continue;
        }
        qemu_mutex_unlock(&cache->lock);

        int ret = decode(decode_opaque, block, entry->data);
        qemu_mutex_unlock(&cache->decode_lock);

        qemu_mutex_lock(&cache->lock);
        if (ret == 0) {
            entry->state = XGRID_DECODE_ENTRY_VALID;
            lru_append_entry(cache, index);
            if (cache->cancel_generation == generation) {
                cache->stats.readahead++;
            }
        } else {
            hash_remove_entry(cache, index);
            entry->state = XGRID_DECODE_ENTRY_INVALID;
            entry->block = 0;
            push_free_entry(cache, index);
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
    unsigned int bucket_count;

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

    bucket_count = 1;
    while (bucket_count < capacity * 2) {
        bucket_count <<= 1;
    }

    cache = g_new0(XGridDecodeCache, 1);
    cache->block_size = block_size;
    cache->capacity = capacity;
    cache->bucket_count = bucket_count;
    cache->buckets = g_new0(int, bucket_count);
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
    cache->cancel_generation = 0;

    qemu_mutex_init(&cache->lock);
    qemu_mutex_init(&cache->decode_lock);
    qemu_cond_init(&cache->cond);
    init_entries(cache);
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
    g_free(cache->buckets);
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
        cancel_prefetch_locked(cache);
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
    int index;

    if (cache == NULL || decode == NULL || data == NULL) {
        return -EINVAL;
    }

    qemu_mutex_lock(&cache->lock);
    cache->guest_depth++;

    bool sequential = cache->has_last && cache->last_block != UINT64_MAX &&
                      block == cache->last_block + 1;
    if (!sequential) {
        cancel_prefetch_locked(cache);
    }

    for (;;) {
        index = find_entry_index(cache, block);
        if (index >= 0) {
            XGridDecodeCacheEntry *entry = &cache->entries[index];
            if (entry->state == XGRID_DECODE_ENTRY_PENDING) {
                qemu_cond_wait(&cache->cond, &cache->lock);
                continue;
            }
            cache->stats.hits++;
            lru_touch_entry(cache, index);
            break;
        }

        index = alloc_free_entry(cache);
        if (index < 0) {
            if (evict_lru_entry(cache) < 0) {
                qemu_cond_wait(&cache->cond, &cache->lock);
                continue;
            }
            index = alloc_free_entry(cache);
            assert(index >= 0);
        }

        cache->stats.misses++;
        XGridDecodeCacheEntry *entry = &cache->entries[index];
        entry->state = XGRID_DECODE_ENTRY_PENDING;
        hash_insert_entry(cache, index, block);
        qemu_mutex_unlock(&cache->lock);

        qemu_mutex_lock(&cache->decode_lock);
        int ret = decode(opaque, block, entry->data);
        qemu_mutex_unlock(&cache->decode_lock);

        qemu_mutex_lock(&cache->lock);
        if (ret < 0) {
            hash_remove_entry(cache, index);
            entry->state = XGRID_DECODE_ENTRY_INVALID;
            entry->block = 0;
            push_free_entry(cache, index);
            cache->has_last = false;
            cancel_prefetch_locked(cache);
            qemu_cond_broadcast(&cache->cond);
            finish_guest_locked(cache);
            qemu_mutex_unlock(&cache->lock);
            return ret;
        }

        entry->state = XGRID_DECODE_ENTRY_VALID;
        lru_append_entry(cache, index);
        qemu_cond_broadcast(&cache->cond);
        break;
    }

    *data = cache->entries[index].data;
    cache->last_block = block;
    cache->has_last = true;

    if (sequential) {
        schedule_prefetch(cache, block, decode, opaque);
    }

    finish_guest_locked(cache);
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
    cache->cancel_generation++;
    while (cache->worker_busy) {
        qemu_cond_wait(&cache->cond, &cache->lock);
    }
    init_entries(cache);
    qemu_mutex_unlock(&cache->lock);
}
