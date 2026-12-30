/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - librashader preset
 * helpers for the CRT beam simulator's subframe schedule.
 *
 * Dependency-free so XGridCore2HostTests covers the beam path match and
 * subframe count without librashader or a Vulkan device.
 */
#ifndef XGRID2_PRESET_H
#define XGRID2_PRESET_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Returns true when a preset path's file name is the CRT beam simulator. */
bool xgrid2_preset_is_beam(const char *path);

/* Maps a shell bundled signal preset name to xbased's relative shader path,
 * setting *signal (when non-null) on a match. Returns NULL for other paths. */
const char *xgrid2_preset_alias_path(const char *request, bool *signal);

/* Returns the subframe count (1..8) to request from the presenter. */
int xgrid2_preset_subframe_count(bool beam, int speed_multiplier,
                                 unsigned vblank_refreshes);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_PRESET_H */
