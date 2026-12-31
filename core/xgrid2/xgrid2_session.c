/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - session run-end
 * decisions.
 */
#include "xgrid2_session.h"

Xgrid2RunEnd xgrid2_run_end_action(bool host_quit, bool fatal, bool relaunch,
                                   bool returned_to_dashboard)
{
    if (host_quit || fatal) {
        return XGRID2_RUN_END_QUIT;
    }
    if (relaunch) {
        return XGRID2_RUN_END_RELAUNCH;
    }
    if (returned_to_dashboard) {
        return XGRID2_RUN_END_DASHBOARD;
    }
    return XGRID2_RUN_END_QUIT;
}
