/*
 * XGrid active community-mod runtime state.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The block drivers build the mod overlay for the disc they open. This module
 * owns the small per-disc state that lives outside an overlay: the mod.txt
 * refresh: vblank hint.
 */

#ifndef XGRID_MODS_RUNTIME_H
#define XGRID_MODS_RUNTIME_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Rebuilds the runtime state for the disc at @p dvd_path from XGRID_MODS_DIR.
 * A NULL or empty path, a missing mods folder, a disc without a readable XBE
 * identity or a failed probe clears the hint instead. Safe on the main loop.
 */
void xgrid_mods_runtime_refresh(const char *dvd_path);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MODS_RUNTIME_H */
