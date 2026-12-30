/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - data folder layout.
 *
 * One place defines where Core2 keeps its emulated hard disk, memory-unit
 * files, save states, HLE caches, shader presets and screenshots under the
 * host data directory, creates the folders and reports the resolved paths.
 */
#ifndef XGRID2_LAYOUT_H
#define XGRID2_LAYOUT_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_LAYOUT_PATH 2048u

typedef struct Xgrid2Layout {
    char data_dir[XGRID2_LAYOUT_PATH];
    char screenshot_dir[XGRID2_LAYOUT_PATH];
    char state_dir[XGRID2_LAYOUT_PATH];
    char mu_dir[XGRID2_LAYOUT_PATH];
    char hdd_dir[XGRID2_LAYOUT_PATH];
    char hle_dir[XGRID2_LAYOUT_PATH];
    char shaders_dir[XGRID2_LAYOUT_PATH];
} Xgrid2Layout;

/* Recursively creates path (an existing directory counts as success). */
bool xgrid2_layout_mkdir_p(const char *path, char *error, size_t error_size);

/* Resolves the Core2 data layout and creates its folders. NULL or empty
 * screenshot_dir/state_dir use <data>/screenshots and <data>/savestates.
 * Returns 0 on success, -1 with an explanatory error on failure. */
int xgrid2_layout_prepare(const char *data_dir, const char *screenshot_dir,
                          const char *state_dir, Xgrid2Layout *out,
                          char *error, size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_LAYOUT_H */
