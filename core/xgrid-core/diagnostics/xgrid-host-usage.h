/*
 * XGrid host load sampling for the core-drawn diagnostics overlay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The overlay draws one compact host line. The core measures its own process,
 * so the numbers describe the process that owns the picture without a shell
 * round trip or a picture readback. Sampling is throttled by the caller; the
 * first call only establishes a baseline.
 */

#ifndef XGRID_HOST_USAGE_H
#define XGRID_HOST_USAGE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** One host-load sample. */
typedef struct XGridHostUsage {
    /** Process CPU share of the whole host, 0..100. */
    uint32_t cpu_percent;
    /** Number of threads in this process, or 0 when the host cannot report it.
     */
    uint32_t thread_count;
    /** False on the first call, while only a baseline exists. */
    bool valid;
} XGridHostUsage;

/**
 * Samples the current process CPU share and thread count.
 *
 * The first call establishes a baseline and returns true with
 * `usage->valid == false`. Returns false only for a NULL output pointer.
 */
bool xgrid_host_usage_sample(XGridHostUsage *usage);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_HOST_USAGE_H */
