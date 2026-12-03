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

#include <stddef.h>
#include <stdint.h>

#include "xgrid-core.h"

int xgrid_internal_set_paused(int paused);
int xgrid_internal_frame_step(void);
int xgrid_internal_set_speed(int multiplier);
int xgrid_internal_get_speed(void);
int xgrid_internal_set_fullscreen(int mode);
int xgrid_internal_request_screenshot(void);
void xgrid_internal_request_stop(void);

int xgrid_internal_snapshot_save(const char *name);
int xgrid_internal_snapshot_load(const char *name);
int xgrid_internal_snapshot_delete(const char *name);
int xgrid_internal_snapshot_refresh(void);
int xgrid_internal_snapshot_status(void);
const char *xgrid_internal_snapshot_error(void);
int xgrid_internal_snapshot_count(void);
const char *xgrid_internal_snapshot_name(int index);

int xgrid_internal_disc_load(const char *path);
int xgrid_internal_disc_eject(void);
int xgrid_internal_disc_status(void);
const char *xgrid_internal_disc_error(void);

int xgrid_internal_xmu_attach(int player, int slot, const char *path);
int xgrid_internal_xmu_detach(int player, int slot);
int xgrid_internal_xmu_status(void);
const char *xgrid_internal_xmu_error(void);
int xgrid_internal_xmu_attached(int player, int slot);
int xgrid_internal_xmu_path(int player, int slot, char *buffer, size_t size);

int xgrid_internal_get_stats(XGridCoreStats *stats);
int xgrid_internal_get_stats_ex(XGridCoreStatsEx *stats, uint32_t size);

#endif /* XGRID_CORE_INTERNAL_H */
