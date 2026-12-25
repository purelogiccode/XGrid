/*
 * XGrid decoded-block cache tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "../../xgrid-core/block/xgrid-decode-cache.h"

#define TEST_BLOCK_SIZE 64u

typedef struct TestDecoder {
    unsigned int calls;
    uint64_t fail_block;
    bool fail_enabled;
} TestDecoder;

static uint8_t expected_byte(uint64_t block, size_t index)
{
    return (uint8_t)((block * 31u) + index);
}

static int test_decode(void *opaque, uint64_t block, uint8_t *out)
{
    TestDecoder *decoder = opaque;

    decoder->calls++;
    if (decoder->fail_enabled && block == decoder->fail_block) {
        return -EIO;
    }

    for (size_t index = 0; index < TEST_BLOCK_SIZE; index++) {
        out[index] = expected_byte(block, index);
    }

    return 0;
}

static void assert_block(const uint8_t *data, uint64_t block)
{
    for (size_t index = 0; index < TEST_BLOCK_SIZE; index++) {
        g_assert_cmpuint(data[index], ==, expected_byte(block, index));
    }
}

static void test_cache_hits_and_sequential_readahead(void)
{
    TestDecoder decoder = { 0 };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 3);
    const uint8_t *data;

    g_assert_nonnull(cache);
    g_assert_cmpuint(xgrid_decode_cache_readahead(cache), ==, 2);

    /* First access misses and does not guess a sequential stream yet. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 0, &data), ==, 0);
    assert_block(data, 0);
    g_assert_cmpuint(decoder.calls, ==, 1);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.hits, ==, 0);
    g_assert_cmpuint(stats.misses, ==, 1);
    g_assert_cmpuint(stats.readahead, ==, 0);

    /* A repeated block is a copy-only hit. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 0, &data), ==, 0);
    assert_block(data, 0);
    g_assert_cmpuint(decoder.calls, ==, 1);

    /* Moving forward one block prefetches the next two (one eviction). */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 1, &data), ==, 0);
    xgrid_decode_cache_wait_idle(cache);
    assert_block(data, 1);
    g_assert_cmpuint(decoder.calls, ==, 4);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.hits, ==, 1);
    g_assert_cmpuint(stats.misses, ==, 2);
    g_assert_cmpuint(stats.evictions, ==, 1);
    g_assert_cmpuint(stats.readahead, ==, 2);

    xgrid_decode_cache_set_readahead(cache, 0);
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 2, &data), ==, 0);
    assert_block(data, 2);
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 3, &data), ==, 0);
    assert_block(data, 3);
    g_assert_cmpuint(decoder.calls, ==, 4);

    /* A forward jump breaks the sequential path and does not prefetch. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 100, &data), ==,
        0);
    assert_block(data, 100);
    g_assert_cmpuint(decoder.calls, ==, 5);

    /* Seeking backwards still returns the block for that address. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 1, &data), ==, 0);
    assert_block(data, 1);
    g_assert_cmpuint(decoder.calls, ==, 6);

    xgrid_decode_cache_reset(cache);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.hits, ==, 0);
    g_assert_cmpuint(stats.misses, ==, 0);
    g_assert_cmpuint(stats.evictions, ==, 0);
    g_assert_cmpuint(stats.readahead, ==, 0);

    xgrid_decode_cache_free(cache);
}

static void test_readahead_can_be_disabled(void)
{
    TestDecoder decoder = { 0 };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 4);
    const uint8_t *data;

    g_assert_nonnull(cache);
    xgrid_decode_cache_set_readahead(cache, 0);
    g_assert_cmpuint(xgrid_decode_cache_readahead(cache), ==, 0);

    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 10, &data), ==, 0);
    assert_block(data, 10);
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 11, &data), ==, 0);
    assert_block(data, 11);
    g_assert_cmpuint(decoder.calls, ==, 2);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.readahead, ==, 0);

    xgrid_decode_cache_free(cache);
}

static void test_failed_decode_does_not_poison_the_stream(void)
{
    TestDecoder decoder = {
        .fail_block = 5,
        .fail_enabled = true,
    };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 4);
    const uint8_t *data;

    xgrid_decode_cache_set_readahead(cache, 0);
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 5, &data), <, 0);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.misses, ==, 1);
    g_assert_cmpuint(stats.hits, ==, 0);

    decoder.fail_enabled = false;
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 5, &data), ==, 0);
    assert_block(data, 5);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.misses, ==, 2);
    g_assert_cmpuint(stats.hits, ==, 0);

    /* The failed block was not retained, so the retry decoded it again. */
    g_assert_cmpuint(decoder.calls, ==, 2);
    xgrid_decode_cache_free(cache);
}

typedef struct BlockingDecoder {
    TestDecoder base;
    GMutex lock;
    GCond cond;
    uint64_t gate_block;
    bool entered;
    bool released;
} BlockingDecoder;

static int blocking_decode(void *opaque, uint64_t block, uint8_t *out)
{
    BlockingDecoder *decoder = opaque;

    if (block == decoder->gate_block) {
        g_mutex_lock(&decoder->lock);
        decoder->entered = true;
        g_cond_broadcast(&decoder->cond);
        while (!decoder->released) {
            g_cond_wait(&decoder->cond, &decoder->lock);
        }
        g_mutex_unlock(&decoder->lock);
    }

    return test_decode(&decoder->base, block, out);
}

static void test_prefetch_runs_on_worker(void)
{
    BlockingDecoder decoder = {
        .gate_block = 12,
    };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 4);
    const uint8_t *data;

    g_mutex_init(&decoder.lock);
    g_cond_init(&decoder.cond);
    g_assert_nonnull(cache);

    /* The first access establishes the stream but does not prefetch. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, blocking_decode, &decoder, 10, &data),
        ==, 0);
    assert_block(data, 10);
    g_assert_cmpuint(decoder.base.calls, ==, 1);

    /* Moving to 11 decodes it inline and queues 12 and 13 on the worker. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, blocking_decode, &decoder, 11, &data),
        ==, 0);
    assert_block(data, 11);

    g_mutex_lock(&decoder.lock);
    gint64 deadline = g_get_monotonic_time() + 5 * G_TIME_SPAN_SECOND;
    while (!decoder.entered && g_cond_wait_until(&decoder.cond, &decoder.lock,
                                                 deadline)) {
    }
    bool entered = decoder.entered;
    decoder.released = true;
    g_cond_broadcast(&decoder.cond);
    g_mutex_unlock(&decoder.lock);
    g_assert_true(entered);

    xgrid_decode_cache_wait_idle(cache);
    assert_block(data, 11);
    g_assert_cmpuint(decoder.base.calls, ==, 4);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.readahead, ==, 2);

    xgrid_decode_cache_free(cache);
    g_cond_clear(&decoder.cond);
    g_mutex_clear(&decoder.lock);
}

typedef struct GuestReadContext {
    XGridDecodeCache *cache;
    BlockingDecoder *decoder;
    uint64_t block;
    const uint8_t *data;
    int ret;
} GuestReadContext;

static gpointer guest_read_thread(gpointer opaque)
{
    GuestReadContext *ctx = opaque;

    ctx->ret = xgrid_decode_cache_get(ctx->cache, blocking_decode,
                                      ctx->decoder, ctx->block, &ctx->data);
    return NULL;
}

static bool wait_for_blocked_decode(BlockingDecoder *decoder)
{
    g_mutex_lock(&decoder->lock);
    gint64 deadline = g_get_monotonic_time() + 5 * G_TIME_SPAN_SECOND;
    while (!decoder->entered &&
           g_cond_wait_until(&decoder->cond, &decoder->lock, deadline)) {
    }
    bool entered = decoder->entered;
    g_mutex_unlock(&decoder->lock);
    return entered;
}

static void release_blocked_decode(BlockingDecoder *decoder)
{
    g_mutex_lock(&decoder->lock);
    decoder->released = true;
    g_cond_broadcast(&decoder->cond);
    g_mutex_unlock(&decoder->lock);
}

static void test_lru_eviction_order(void)
{
    TestDecoder decoder = { 0 };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 3);
    const uint8_t *data;

    xgrid_decode_cache_set_readahead(cache, 0);

    for (uint64_t block = 0; block < 3; block++) {
        g_assert_cmpint(xgrid_decode_cache_get(cache, test_decode, &decoder,
                                               block, &data),
                        ==, 0);
    }
    g_assert_cmpuint(decoder.calls, ==, 3);

    /* Touching block 0 makes block 1 the oldest entry. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 0, &data), ==, 0);
    g_assert_cmpuint(decoder.calls, ==, 3);

    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 3, &data), ==, 0);
    g_assert_cmpuint(decoder.calls, ==, 4);

    /* Block 0 survived the eviction, so reading block 1 must miss and evict. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, test_decode, &decoder, 1, &data), ==, 0);
    g_assert_cmpuint(decoder.calls, ==, 5);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.hits, ==, 1);
    g_assert_cmpuint(stats.misses, ==, 5);
    g_assert_cmpuint(stats.evictions, ==, 2);

    xgrid_decode_cache_free(cache);
}

static void test_random_seek_cancels_prefetch(void)
{
    BlockingDecoder decoder = {
        .gate_block = 12,
    };
    XGridDecodeCacheStats stats;
    XGridDecodeCache *cache = xgrid_decode_cache_new(TEST_BLOCK_SIZE, 4);
    const uint8_t *data;

    g_mutex_init(&decoder.lock);
    g_cond_init(&decoder.cond);
    g_assert_nonnull(cache);

    g_assert_cmpint(
        xgrid_decode_cache_get(cache, blocking_decode, &decoder, 10, &data),
        ==, 0);
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, blocking_decode, &decoder, 11, &data),
        ==, 0);
    g_assert_true(wait_for_blocked_decode(&decoder));

    GuestReadContext guest = {
        .cache = cache,
        .decoder = &decoder,
        .block = 100,
    };
    GThread *thread = g_thread_new("decode-cache-guest", guest_read_thread,
                                   &guest);

    /* The guest miss cancels the queued prefetch before waiting on decode. */
    gint64 deadline = g_get_monotonic_time() + 5 * G_TIME_SPAN_SECOND;
    for (;;) {
        xgrid_decode_cache_stats(cache, &stats);
        if (stats.misses >= 3 || g_get_monotonic_time() >= deadline) {
            break;
        }
        g_usleep(1000);
    }
    g_assert_cmpuint(stats.misses, >=, 3);

    release_blocked_decode(&decoder);
    g_thread_join(thread);
    xgrid_decode_cache_wait_idle(cache);

    g_assert_cmpint(guest.ret, ==, 0);
    assert_block(guest.data, 100);
    g_assert_cmpuint(decoder.base.calls, ==, 4);
    xgrid_decode_cache_stats(cache, &stats);
    g_assert_cmpuint(stats.readahead, ==, 0);

    /* The in-flight prefetch was retained; the queued next block was not. */
    g_assert_cmpint(
        xgrid_decode_cache_get(cache, blocking_decode, &decoder, 12, &data),
        ==, 0);
    assert_block(data, 12);
    g_assert_cmpuint(decoder.base.calls, ==, 4);

    xgrid_decode_cache_free(cache);
    g_cond_clear(&decoder.cond);
    g_mutex_clear(&decoder.lock);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/decode-cache/hits-and-readahead",
                    test_cache_hits_and_sequential_readahead);
    g_test_add_func("/xgrid/decode-cache/readahead-disabled",
                    test_readahead_can_be_disabled);
    g_test_add_func("/xgrid/decode-cache/failure",
                    test_failed_decode_does_not_poison_the_stream);
    g_test_add_func("/xgrid/decode-cache/worker-prefetch",
                    test_prefetch_runs_on_worker);
    g_test_add_func("/xgrid/decode-cache/random-seek-cancels-prefetch",
                    test_random_seek_cancels_prefetch);
    g_test_add_func("/xgrid/decode-cache/lru-eviction-order",
                    test_lru_eviction_order);
    return g_test_run();
}
