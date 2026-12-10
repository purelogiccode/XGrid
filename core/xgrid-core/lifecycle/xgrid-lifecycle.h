/*
 * XGrid core lifecycle.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One machine runs through five ordered phases:
 *
 *   parse -> configure -> create -> run -> stop
 *
 * A phase returns false with an error; the runner emits one structured event
 * and still calls stop so a partially created machine is torn down.
 */

#ifndef XGRID_LIFECYCLE_H
#define XGRID_LIFECYCLE_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum XGridLifecyclePhase {
    XGRID_LIFECYCLE_PARSE = 0,
    XGRID_LIFECYCLE_CONFIGURE,
    XGRID_LIFECYCLE_CREATE,
    XGRID_LIFECYCLE_RUN,
    XGRID_LIFECYCLE_STOP,
    XGRID_LIFECYCLE__COUNT,
} XGridLifecyclePhase;

/** Runs one phase. Returns false with @p error filled on failure. */
typedef bool (*XGridLifecycleStep)(void *opaque, char *error, size_t size);

typedef struct XGridLifecycleOps {
    XGridLifecycleStep parse;
    XGridLifecycleStep configure;
    XGridLifecycleStep create;
    XGridLifecycleStep run;
    XGridLifecycleStep stop;
    void *opaque;
} XGridLifecycleOps;

/**
 * Runs the five phases in order. All five steps are required.
 *
 * On failure the runner records the phase and message, emits one `state` event
 * with code 10, calls stop for cleanup and returns false.
 */
bool xgrid_lifecycle_run(const XGridLifecycleOps *ops, char *error,
                         size_t size);

/** Returns the stable phase name ("parse", "configure", ...). */
const char *xgrid_lifecycle_phase_name(XGridLifecyclePhase phase);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_LIFECYCLE_H */
