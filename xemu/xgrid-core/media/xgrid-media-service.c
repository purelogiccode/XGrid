/*
 * XGrid machine-less media service.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-media-service.h. This is a lifecycle mode of the same binary, not
 * a second command contract: it opens the one control listener and registers
 * only MEDIA PROBE and MEDIA BROWSE, so a host that connects cannot reach a
 * machine that does not exist.
 */

#include "qemu/osdep.h"

#include "../command/xgrid-commands.h"
#include "../context/xgrid-context.h"
#include "../control/xgrid-control.h"
#include "../events/xgrid-events.h"
#include "xgrid-media-service.h"

#include <signal.h>

static volatile sig_atomic_t g_media_service_stop;

static void media_service_signal(int signal_number)
{
    (void)signal_number;
    g_media_service_stop = 1;
}

int xgrid_media_service_run(void)
{
    const char *port_file = getenv("XGRID_CONTROL_FILE");
    const char *token = getenv("XGRID_CONTROL_TOKEN");
    char error[256];
    XGridContext *context;

    if (port_file == NULL || port_file[0] == '\0' || token == NULL ||
        token[0] == '\0') {
        fprintf(stderr, "xgrid: the media service needs XGRID_CONTROL_FILE and "
                        "XGRID_CONTROL_TOKEN\n");
        return 1;
    }

    xgrid_event_init();
    context = xgrid_context_ensure(error, sizeof(error));
    if (context == NULL) {
        fprintf(stderr, "xgrid: %s\n", error);
        return 1;
    }

    if (!xgrid_control_start_ex(port_file, token, true)) {
        fprintf(stderr, "xgrid: the media service control channel could not "
                        "start\n");
        return 1;
    }

    signal(SIGINT, media_service_signal);
    signal(SIGTERM, media_service_signal);
    fprintf(stderr, "xgrid-core: media service ready\n");

    while (!g_media_service_stop) {
        g_usleep(200000);
    }

    xgrid_control_stop();
    return 0;
}
