/*
 * XGrid input delivery latency window.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-input-latency.h"

#include <stdbool.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <time.h>
#endif

uint64_t xgrid_input_host_ns(void)
{
#ifdef _WIN32
    LARGE_INTEGER counter;
    LARGE_INTEGER frequency;

    QueryPerformanceCounter(&counter);
    QueryPerformanceFrequency(&frequency);
    if (frequency.QuadPart <= 0 || counter.QuadPart < 0) {
        return 0;
    }

    uint64_t ticks = (uint64_t)counter.QuadPart;
    uint64_t ticks_per_second = (uint64_t)frequency.QuadPart;
    /* Split to avoid overflowing tick-count * 1e9 on long uptimes. */
    return (ticks / ticks_per_second) * 1000000000ull +
           ((ticks % ticks_per_second) * 1000000000ull) / ticks_per_second;
#else
    struct timespec ts;

    if (clock_gettime(CLOCK_MONOTONIC, &ts) != 0) {
        return 0;
    }
    return (uint64_t)ts.tv_sec * 1000000000ull + (uint64_t)ts.tv_nsec;
#endif
}

bool xgrid_input_latency_add(XGridInputLatencyWindow *window,
                             uint64_t publish_ns, uint64_t now_ns)
{
    if (window == NULL || publish_ns == 0 || now_ns < publish_ns) {
        return false;
    }

    uint64_t delta_ns = now_ns - publish_ns;
    if (delta_ns > (uint64_t)XGRID_INPUT_LATENCY_MAX_US * 1000ull) {
        return false;
    }

    uint32_t latency_us = (uint32_t)(delta_ns / 1000ull);

    window->samples[window->next] = latency_us;
    window->next = (window->next + 1u) % XGRID_INPUT_LATENCY_CAPACITY;
    if (window->count < XGRID_INPUT_LATENCY_CAPACITY) {
        window->count++;
    }
    window->last_us = latency_us;
    return true;
}

static int latency_compare_u32(const void *left, const void *right)
{
    uint32_t a = *(const uint32_t *)left;
    uint32_t b = *(const uint32_t *)right;

    return (a > b) - (a < b);
}

void xgrid_input_latency_snapshot(const XGridInputLatencyWindow *window,
                                  XGridInputLatencyStats *out)
{
    if (out == NULL) {
        return;
    }
    memset(out, 0, sizeof(*out));
    if (window == NULL || window->count == 0) {
        return;
    }

    uint32_t values[XGRID_INPUT_LATENCY_CAPACITY];
    uint32_t count = window->count;
    if (count > XGRID_INPUT_LATENCY_CAPACITY) {
        count = XGRID_INPUT_LATENCY_CAPACITY;
    }
    memcpy(values, window->samples, (size_t)count * sizeof(values[0]));
    qsort(values, count, sizeof(values[0]), latency_compare_u32);

    out->samples = count;
    out->p50_us = values[(count - 1u) * 50u / 100u];
    out->p95_us = values[(count - 1u) * 95u / 100u];
    out->p99_us = values[(count - 1u) * 99u / 100u];
    out->max_us = values[count - 1u];
    out->last_us = window->last_us;
}
