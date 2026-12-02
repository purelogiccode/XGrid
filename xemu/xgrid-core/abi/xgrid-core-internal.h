/*
 * XGrid core internal operations.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Implementations live in abi/xgrid-core.c. The public ABI exports are shims
 * over the dispatcher; command handlers call these directly so the command
 * path never re-enters the dispatcher.
 */

#ifndef XGRID_CORE_INTERNAL_H
#define XGRID_CORE_INTERNAL_H

int xgrid_internal_set_paused(int paused);
int xgrid_internal_frame_step(void);
int xgrid_internal_set_speed(int multiplier);
int xgrid_internal_get_speed(void);
int xgrid_internal_request_screenshot(void);
void xgrid_internal_request_stop(void);

#endif /* XGRID_CORE_INTERNAL_H */
