/*
 * XGrid memory-unit (XMU) attachment tracking.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The Xbox memory unit is a FATX-formatted USB storage device. xemu already
 * knows how to bind one to an expansion slot on a bound controller; this module
 * adds the manager-facing operations and keeps a thread-safe copy of the
 * attachment table for the shell.
 */

#ifndef XGRID_XMU_H
#define XGRID_XMU_H

#include <stdbool.h>
#include <stddef.h>

#define XGRID_XMU_PLAYERS 4
#define XGRID_XMU_SLOTS 2
#define XGRID_XMU_SLOT_A 0
#define XGRID_XMU_SLOT_B 1
#define XGRID_XMU_PATH_MAX 4096

/*
 * Attach or detach a memory unit. These run on the core's main loop, where
 * qdev and the block layer expect to be called. They return true on success
 * and write a human-readable reason on failure.
 */
bool xgrid_xmu_attach(int player, int slot, const char *path, char *error,
                      size_t error_size);
bool xgrid_xmu_detach(int player, int slot, char *error, size_t error_size);

/*
 * Called by the input layer whenever a card is bound or unbound, including
 * cards restored from the generated configuration at startup. The hooks copy
 * the path into the manager table and may be called from the main loop.
 */
void xgrid_xmu_note_attached(int player, int slot, const char *path);
void xgrid_xmu_note_detached(int player, int slot);

/* Thread-safe queries. Invalid coordinates return false / -1. */
bool xgrid_xmu_query_attached(int player, int slot);
int xgrid_xmu_query_path(int player, int slot, char *buffer, size_t size);

/* Clears pending state; used when a machine starts or stops. */
void xgrid_xmu_reset(void);

#endif /* XGRID_XMU_H */
