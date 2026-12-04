/*
 * XGrid core lifecycle.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../events/xgrid-events.h"
#include "xgrid-lifecycle.h"

#include <string.h>

static const char *const g_phase_names[XGRID_LIFECYCLE__COUNT] = {
    "parse",
    "configure",
    "create",
    "run",
    "stop",
};

const char *xgrid_lifecycle_phase_name(XGridLifecyclePhase phase)
{
    if (phase >= XGRID_LIFECYCLE__COUNT) {
        return "unknown";
    }

    return g_phase_names[phase];
}

static void lifecycle_set_error(char *error, size_t size, const char *message)
{
    if (error != NULL && size > 0) {
        snprintf(error, size, "%s", message != NULL ? message : "");
    }
}

bool xgrid_lifecycle_run(const XGridLifecycleOps *ops, char *error,
                         size_t size)
{
    XGridLifecycleStep steps[XGRID_LIFECYCLE__COUNT];
    char failure[320];

    if (ops == NULL || ops->parse == NULL || ops->configure == NULL ||
        ops->create == NULL || ops->run == NULL || ops->stop == NULL) {
        lifecycle_set_error(error, size,
                            "lifecycle requires parse, configure, create, run "
                            "and stop steps");
        return false;
    }

    steps[XGRID_LIFECYCLE_PARSE] = ops->parse;
    steps[XGRID_LIFECYCLE_CONFIGURE] = ops->configure;
    steps[XGRID_LIFECYCLE_CREATE] = ops->create;
    steps[XGRID_LIFECYCLE_RUN] = ops->run;
    steps[XGRID_LIFECYCLE_STOP] = ops->stop;

    for (int phase = 0; phase < XGRID_LIFECYCLE__COUNT; phase++) {
        char phase_error[256];
        char stop_error[256];

        if (steps[phase](ops->opaque, phase_error, sizeof(phase_error))) {
            continue;
        }

        snprintf(failure, sizeof(failure), "%s: %s",
                 xgrid_lifecycle_phase_name((XGridLifecyclePhase)phase),
                 phase_error[0] != '\0' ? phase_error : "phase failed");
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_ERROR,
                              XGRID_EVENT_CODE_LIFECYCLE_FAILED, "core", phase,
                              failure);

        /* Stop also runs after a failed create so partial state is released. */
        (void)ops->stop(ops->opaque, stop_error, sizeof(stop_error));
        lifecycle_set_error(error, size, failure);
        return false;
    }

    lifecycle_set_error(error, size, "");
    return true;
}
