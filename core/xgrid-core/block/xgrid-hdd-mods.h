/*
 * XGrid hard-disk title-update patch filter.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A QEMU block filter named xgridhddmods wraps the Xbox hard disk and overlays
 * the read patches resolved from [$u\...] mod.txt sections. Guest writes pass
 * through to the real image and drop any patched bytes they replace.
 */

#ifndef XGRID_HDD_MODS_H
#define XGRID_HDD_MODS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* The node name the filter is opened with. */
#define XGRID_HDD_MODS_NODE_NAME "xgrid-hddmods"

/* Returns true when the hard-disk block graph carries the patch filter. */
bool xgrid_hdd_mods_present(void);

/*
 * Reads @p size raw bytes of the patched child at hard-disk byte @p offset,
 * without the title-update overlay. Runs on the main loop with the BQL held.
 */
bool xgrid_hdd_mods_read_raw(uint64_t offset, void *buffer, size_t size);

/*
 * Builds the JSON file= option (including the json: prefix) that opens the
 * filter over @p path. @p format is "raw", "qcow2" or NULL/anything else to
 * detect qcow2 by its magic. The caller owns the returned string.
 */
char *xgrid_hdd_mods_drive_option(const char *path, const char *format);

#endif /* XGRID_HDD_MODS_H */
