/*
 * XGrid fixed-size sample history for the core-drawn overlay graphs.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The overlay draws frame-time and frame-rate traces. Both need the same
 * bounded history: a fixed-size ring that keeps the newest samples and can be
 * read oldest-first while a panel is rasterised. The ring never allocates, so
 * the presenter can push a sample on every presented frame.
 */

#ifndef XGRID_GRAPHS_H
#define XGRID_GRAPHS_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Number of samples retained by one graph. */
#define XGRID_GRAPH_CAPACITY 120u

/** One bounded sample history. Zero-initialise it before use. */
typedef struct XGridGraph {
    uint16_t samples[XGRID_GRAPH_CAPACITY];
    uint32_t next;
    uint32_t count;
} XGridGraph;

/** Clears a graph and its history. */
void xgrid_graph_reset(XGridGraph *graph);

/** Appends one sample, dropping the oldest when the ring is full. */
void xgrid_graph_push(XGridGraph *graph, uint16_t value);

/** Returns the number of samples currently retained. */
uint32_t xgrid_graph_count(const XGridGraph *graph);

/**
 * Returns the sample at @p offset, where 0 is the oldest retained sample.
 *
 * An offset outside the retained range returns zero so a caller can iterate
 * without a second bounds check.
 */
uint16_t xgrid_graph_at(const XGridGraph *graph, uint32_t offset);

/** Returns the newest sample, or zero when the graph is empty. */
uint16_t xgrid_graph_latest(const XGridGraph *graph);

/** Returns the largest retained sample, or zero when the graph is empty. */
uint16_t xgrid_graph_max(const XGridGraph *graph);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_GRAPHS_H */
