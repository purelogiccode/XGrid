/*
 * XGrid NV2A image blit clip tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/lru.h"

#include "../../hw/xbox/nv2a/pgraph/blit-clip.h"

typedef struct TestLruNode {
    LruNode node;
    int key;
} TestLruNode;

static TestLruNode *test_lru_chunks[4];
static size_t test_lru_chunk_count;
static size_t test_lru_grow_calls;
static size_t test_lru_evictions;

static void test_lru_node_init(Lru *lru, LruNode *node, const void *key)
{
    (void)lru;
    ((TestLruNode *)node)->key = *(const int *)key;
}

static bool test_lru_node_compare(Lru *lru, LruNode *node, const void *key)
{
    (void)lru;
    return ((TestLruNode *)node)->key != *(const int *)key;
}

static void test_lru_node_post_evict(Lru *lru, LruNode *node)
{
    (void)lru;
    (void)node;
    test_lru_evictions++;
}

static bool test_lru_grow(Lru *lru)
{
    size_t total = lru->num_used + lru->num_free;
    if (total >= 4) {
        return false;
    }

    size_t add = MIN(total ? total : 2, (size_t)4 - total);
    TestLruNode *chunk = g_new0(TestLruNode, add);
    test_lru_chunks[test_lru_chunk_count++] = chunk;
    for (size_t i = 0; i < add; i++) {
        lru_add_free(lru, &chunk[i].node);
    }
    test_lru_grow_calls++;
    return true;
}

static void test_lru_grows_and_evicts(void)
{
    /* Lru is about 1 MiB because of its bin array; Windows ARM64 has a 1 MiB
     * stack reserve, so keep the fixture on the heap. */
    Lru *lru = g_new0(Lru, 1);

    lru_init(lru);
    lru->init_node = test_lru_node_init;
    lru->compare_nodes = test_lru_node_compare;
    lru->post_node_evict = test_lru_node_post_evict;
    lru->grow = test_lru_grow;

    test_lru_chunk_count = 0;
    test_lru_grow_calls = 0;
    test_lru_evictions = 0;

    g_assert_true(test_lru_grow(lru));
    g_assert_cmpuint(test_lru_grow_calls, ==, 1);
    g_assert_cmpuint(lru->num_free, ==, 2);

    for (int key = 0; key < 4; key++) {
        LruNode *node = lru_lookup(lru, (uint64_t)key + 1, &key);
        g_assert_cmpint(((TestLruNode *)node)->key, ==, key);
    }

    g_assert_cmpuint(test_lru_grow_calls, ==, 2);
    g_assert_cmpuint(lru->num_used, ==, 4);
    g_assert_cmpuint(lru->num_free, ==, 0);
    g_assert_cmpuint(test_lru_evictions, ==, 0);

    int key = 4;
    LruNode *node = lru_lookup(lru, 5, &key);
    g_assert_cmpint(((TestLruNode *)node)->key, ==, 4);
    g_assert_cmpuint(test_lru_grow_calls, ==, 2);
    g_assert_cmpuint(lru->num_used, ==, 4);
    g_assert_cmpuint(test_lru_evictions, ==, 1);

    node = lru_lookup(lru, 5, &key);
    g_assert_cmpint(((TestLruNode *)node)->key, ==, 4);
    g_assert_cmpuint(test_lru_evictions, ==, 1);

    lru_flush(lru);
    for (size_t i = 0; i < test_lru_chunk_count; i++) {
        g_free(test_lru_chunks[i]);
        test_lru_chunks[i] = NULL;
    }
    g_free(lru);
}

static void test_inside_no_clip(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 20, .out_y = 25,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 20, 25, 640, 480));
    g_assert_cmpuint(rect.in_x, ==, 8);
    g_assert_cmpuint(rect.in_y, ==, 8);
    g_assert_cmpuint(rect.out_x, ==, 20);
    g_assert_cmpuint(rect.out_y, ==, 25);
    g_assert_cmpuint(rect.width, ==, 128);
    g_assert_cmpuint(rect.height, ==, 128);
}

static void test_partial_clip_advances_source(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    /* Clip (44,24 16x24) relative to the destination. */
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 144, 224, 16, 24));
    g_assert_cmpuint(rect.in_x, ==, 8 + 44);
    g_assert_cmpuint(rect.in_y, ==, 8 + 24);
    g_assert_cmpuint(rect.out_x, ==, 144);
    g_assert_cmpuint(rect.out_y, ==, 224);
    g_assert_cmpuint(rect.width, ==, 16);
    g_assert_cmpuint(rect.height, ==, 24);
}

static void test_clip_extends_past_destination(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 164, 264, 640, 480));
    g_assert_cmpuint(rect.in_x, ==, 8 + 64);
    g_assert_cmpuint(rect.in_y, ==, 8 + 64);
    g_assert_cmpuint(rect.out_x, ==, 164);
    g_assert_cmpuint(rect.out_y, ==, 264);
    g_assert_cmpuint(rect.width, ==, 64);
    g_assert_cmpuint(rect.height, ==, 64);
}

static void test_empty_clip_writes_nothing(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 164, 264, 0, 0));
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 164, 264, 0, 10));
    g_assert_false(pgraph_blit_clip_rectangle(&rect, 10000, 10000, 64, 64));
}

static void test_single_pixel_clip(void)
{
    BlitRectangle rect = { .in_x = 8, .in_y = 8, .out_x = 100, .out_y = 200,
                           .width = 128, .height = 128 };
    g_assert_true(pgraph_blit_clip_rectangle(&rect, 164, 264, 1, 1));
    g_assert_cmpuint(rect.in_x, ==, 8 + 64);
    g_assert_cmpuint(rect.in_y, ==, 8 + 64);
    g_assert_cmpuint(rect.out_x, ==, 164);
    g_assert_cmpuint(rect.out_y, ==, 264);
    g_assert_cmpuint(rect.width, ==, 1);
    g_assert_cmpuint(rect.height, ==, 1);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/lru/grow-and-evict",
                    test_lru_grows_and_evicts);
    g_test_add_func("/xgrid/pgraph/blit-clip/inside",
                    test_inside_no_clip);
    g_test_add_func("/xgrid/pgraph/blit-clip/partial",
                    test_partial_clip_advances_source);
    g_test_add_func("/xgrid/pgraph/blit-clip/extends",
                    test_clip_extends_past_destination);
    g_test_add_func("/xgrid/pgraph/blit-clip/empty",
                    test_empty_clip_writes_nothing);
    g_test_add_func("/xgrid/pgraph/blit-clip/single-pixel",
                    test_single_pixel_clip);
    return g_test_run();
}
