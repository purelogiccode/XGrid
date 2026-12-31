/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - session run-end
 * decisions. See xgrid2_session.h.
 */
#ifndef XGRID2_SESSION_H
#define XGRID2_SESSION_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

/** What the host does after the core thread for a run has ended. */
typedef enum Xgrid2RunEnd {
    /** The session is over or the host asked to stop. */
    XGRID2_RUN_END_QUIT = 0,
    /** Boot the next program from the guest's relaunch launch page. */
    XGRID2_RUN_END_RELAUNCH = 1,
    /** Boot the dashboard again in the same process. */
    XGRID2_RUN_END_DASHBOARD = 2,
} Xgrid2RunEnd;

/**
 * Chooses the next step after a core run ends. A host stop or a fatal error
 * ends the session; otherwise a guest relaunch handoff takes precedence over a
 * plain return to the firmware. A normal guest quit ends the session until the
 * host application decides otherwise.
 */
Xgrid2RunEnd xgrid2_run_end_action(bool host_quit, bool fatal, bool relaunch,
                                   bool returned_to_dashboard);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_SESSION_H */
