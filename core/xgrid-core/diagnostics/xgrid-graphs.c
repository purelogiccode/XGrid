/*
 * XGrid fixed-size sample history for the core-drawn overlay graphs.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See diagnostics/xgrid-graphs.h.
 */

#include "qemu/osdep.h"

#include "xgrid-graphs.h"

static uint32_t xgrid_graph_start(const XGridGraph *graph)
{
    if (graph->count < XGRID_GRAPH_CAPACITY) {
        return 0;
    }

    return graph->next;
}

void xgrid_graph_reset(XGridGraph *graph)
{
    if (graph == NULL) {
        return;
    }

    memset(graph->samples, 0, sizeof(graph->samples));
    graph->next = 0;
    graph->count = 0;
}

void xgrid_graph_push(XGridGraph *graph, uint16_t value)
{
    if (graph == NULL) {
        return;
    }

    graph->samples[graph->next] = value;
    graph->next = (graph->next + 1) % XGRID_GRAPH_CAPACITY;
    if (graph->count < XGRID_GRAPH_CAPACITY) {
        graph->count++;
    }
}

uint32_t xgrid_graph_count(const XGridGraph *graph)
{
    return graph != NULL ? graph->count : 0;
}

uint16_t xgrid_graph_at(const XGridGraph *graph, uint32_t offset)
{
    if (graph == NULL || offset >= graph->count) {
        return 0;
    }

    return graph
        ->samples[(xgrid_graph_start(graph) + offset) % XGRID_GRAPH_CAPACITY];
}

uint16_t xgrid_graph_latest(const XGridGraph *graph)
{
    if (graph == NULL || graph->count == 0) {
        return 0;
    }

    return xgrid_graph_at(graph, graph->count - 1);
}

uint16_t xgrid_graph_max(const XGridGraph *graph)
{
    uint16_t maximum = 0;

    for (uint32_t i = 0; i < xgrid_graph_count(graph); i++) {
        uint16_t value = xgrid_graph_at(graph, i);

        if (value > maximum) {
            maximum = value;
        }
    }

    return maximum;
}
