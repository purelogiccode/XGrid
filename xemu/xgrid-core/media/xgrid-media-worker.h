/*
 * XGrid media worker.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A cold MEDIA PROBE or MEDIA BROWSE runs on one private worker thread. The
 * readers own their file handles and never touch the guest block graph, so a
 * large CHD, CCI or ZArchive does not stall the core main loop.
 */

#ifndef XGRID_MEDIA_WORKER_H
#define XGRID_MEDIA_WORKER_H

#include <stdbool.h>
#include <stdint.h>

/** Default upper bound for one worker request. */
#define XGRID_MEDIA_WORKER_TIMEOUT_MS 30000

/** Outcome of one worker request. */
typedef enum XGridMediaWorkerStatus {
    /** The request ran; the JSON result describes success or failure. */
    XGRID_MEDIA_WORKER_OK = 0,
    /** The request did not finish inside the timeout. */
    XGRID_MEDIA_WORKER_TIMEOUT = 1,
    /** The worker is not available; run the request synchronously. */
    XGRID_MEDIA_WORKER_UNAVAILABLE = 2,
} XGridMediaWorkerStatus;

/**
 * Probes one image on the media worker.
 *
 * @param path Media path.
 * @param timeout_ms Upper bound for the request.
 * @param media_ok Receives whether the probe itself succeeded.
 * @param status Receives the worker outcome.
 * @return An owned JSON object when @p status is XGRID_MEDIA_WORKER_OK,
 *         otherwise NULL.
 */
char *xgrid_media_worker_probe(const char *path, int timeout_ms, bool *media_ok,
                               XGridMediaWorkerStatus *status);

/**
 * Browses one directory on the media worker.
 *
 * @param path Media path.
 * @param indices Directory selection, or NULL for the root.
 * @param depth Number of values in @p indices.
 * @param timeout_ms Upper bound for the request.
 * @param media_ok Receives whether the browse itself succeeded.
 * @param status Receives the worker outcome.
 * @return An owned JSON object when @p status is XGRID_MEDIA_WORKER_OK,
 *         otherwise NULL.
 */
char *xgrid_media_worker_browse(const char *path, const int32_t *indices,
                                uint32_t depth, int timeout_ms, bool *media_ok,
                                XGridMediaWorkerStatus *status);

#endif /* XGRID_MEDIA_WORKER_H */
