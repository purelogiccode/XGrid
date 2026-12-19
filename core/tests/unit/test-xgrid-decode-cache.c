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

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/decode-cache/hits-and-readahead",
                    test_cache_hits_and_sequential_readahead);
    g_test_add_func("/xgrid/decode-cache/readahead-disabled",
                    test_readahead_can_be_disabled);
    g_test_add_func("/xgrid/decode-cache/failure",
                    test_failed_decode_does_not_poison_the_stream);
    return g_test_run();
}
