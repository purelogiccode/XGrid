/*
 * XGrid overlay graph history tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/diagnostics/xgrid-graphs.h"

static void test_empty(void)
{
    XGridGraph graph = { 0 };

    g_assert_cmpuint(xgrid_graph_count(&graph), ==, 0);
    g_assert_cmpuint(xgrid_graph_at(&graph, 0), ==, 0);
    g_assert_cmpuint(xgrid_graph_at(&graph, 1000), ==, 0);
    g_assert_cmpuint(xgrid_graph_latest(&graph), ==, 0);
    g_assert_cmpuint(xgrid_graph_max(&graph), ==, 0);
}

static void test_append_and_order(void)
{
    XGridGraph graph = { 0 };

    xgrid_graph_push(&graph, 10);
    xgrid_graph_push(&graph, 30);
    xgrid_graph_push(&graph, 20);

    g_assert_cmpuint(xgrid_graph_count(&graph), ==, 3);
    g_assert_cmpuint(xgrid_graph_at(&graph, 0), ==, 10);
    g_assert_cmpuint(xgrid_graph_at(&graph, 1), ==, 30);
    g_assert_cmpuint(xgrid_graph_at(&graph, 2), ==, 20);
    g_assert_cmpuint(xgrid_graph_at(&graph, 3), ==, 0);
    g_assert_cmpuint(xgrid_graph_latest(&graph), ==, 20);
    g_assert_cmpuint(xgrid_graph_max(&graph), ==, 30);
}

static void test_full_ring_keeps_newest(void)
{
    XGridGraph graph = { 0 };
    const uint32_t overflow = 7;

    for (uint32_t i = 1; i <= XGRID_GRAPH_CAPACITY + overflow; i++) {
        xgrid_graph_push(&graph, (uint16_t)i);
    }

    g_assert_cmpuint(xgrid_graph_count(&graph), ==, XGRID_GRAPH_CAPACITY);
    g_assert_cmpuint(xgrid_graph_at(&graph, 0), ==, overflow + 1);
    g_assert_cmpuint(xgrid_graph_at(&graph, XGRID_GRAPH_CAPACITY - 1), ==,
                     XGRID_GRAPH_CAPACITY + overflow);
    g_assert_cmpuint(xgrid_graph_latest(&graph), ==,
                     XGRID_GRAPH_CAPACITY + overflow);
    g_assert_cmpuint(xgrid_graph_max(&graph), ==,
                     XGRID_GRAPH_CAPACITY + overflow);
}

static void test_reset(void)
{
    XGridGraph graph = { 0 };

    xgrid_graph_push(&graph, 99);
    xgrid_graph_reset(&graph);

    g_assert_cmpuint(xgrid_graph_count(&graph), ==, 0);
    g_assert_cmpuint(xgrid_graph_latest(&graph), ==, 0);
}

static void test_null_is_safe(void)
{
    g_assert_cmpuint(xgrid_graph_count(NULL), ==, 0);
    g_assert_cmpuint(xgrid_graph_at(NULL, 0), ==, 0);
    g_assert_cmpuint(xgrid_graph_latest(NULL), ==, 0);
    g_assert_cmpuint(xgrid_graph_max(NULL), ==, 0);
    xgrid_graph_push(NULL, 1);
    xgrid_graph_reset(NULL);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/graphs/empty", test_empty);
    g_test_add_func("/xgrid/graphs/append", test_append_and_order);
    g_test_add_func("/xgrid/graphs/full", test_full_ring_keeps_newest);
    g_test_add_func("/xgrid/graphs/reset", test_reset);
    g_test_add_func("/xgrid/graphs/null", test_null_is_safe);

    return g_test_run();
}
