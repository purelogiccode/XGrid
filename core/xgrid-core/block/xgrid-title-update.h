/*
 * XGrid title-update mod resolution.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Resolves mod.txt [$u\...] sections against the game's title-update XBE in
 * the hard disk's E: partition and returns the hard-disk byte ranges that need
 * to read back patched. The FATX and line-patch helpers are shared with the
 * disc mod overlay.
 */

#ifndef XGRID_TITLE_UPDATE_H
#define XGRID_TITLE_UPDATE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "xgrid-hdd-patches.h"
#include "xgrid-mods.h"
#include "../media/xgrid-media.h"

/*
 * Applies the plan's XGRID_MOD_PATCH_UPDATE_LINE operations to the title-update
 * files of @p title_id found on the FATX volume read through @p read (the E:
 * partition stream, @p volume_size bytes). @p volume_offset is the volume's
 * absolute byte offset in the hard-disk image and is added to every returned
 * patch offset.
 *
 * On success *out_patches holds the changed ranges (caller frees them with
 * xgrid_hdd_patches_free) and *out_count their count; both are zero when no
 * title update is installed or no line changes a byte. Missing files and
 * rejected patch lines are logged and skipped; false is returned only for an
 * allocation failure.
 */
bool xgrid_title_update_resolve(uint32_t title_id, const XGridModsPlan *plan,
                                XGridMediaReadFn read, void *opaque,
                                uint64_t volume_offset, uint64_t volume_size,
                                XGridHddPatch **out_patches,
                                size_t *out_count);

#endif /* XGRID_TITLE_UPDATE_H */
