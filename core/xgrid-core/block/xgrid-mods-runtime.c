/*
 * XGrid active community-mod runtime state: the per-disc mod.txt refresh:
 * vblank hint from the direct media probe and the mods plan.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "xgrid-mods-runtime.h"
#include "xgrid-mods.h"
#include "../media/xgrid-media-image.h"
#include "../display/xgrid-video-timing.h"

static bool mods_root_has_entries(const char *root)
{
    if (root == NULL || root[0] == '\0') {
        return false;
    }
    if (g_file_test(root, G_FILE_TEST_IS_SYMLINK)) {
        return false;
    }
    GStatBuf st;
    if (g_stat(root, &st) != 0 || !S_ISDIR(st.st_mode)) {
        return false;
    }

    GDir *directory = g_dir_open(root, 0, NULL);
    if (directory == NULL) {
        return false;
    }
    bool found = false;
    const char *name;
    while ((name = g_dir_read_name(directory)) != NULL) {
        if (strcmp(name, ".") != 0 && strcmp(name, "..") != 0) {
            found = true;
            break;
        }
    }
    g_dir_close(directory);
    return found;
}

void xgrid_mods_runtime_refresh(const char *dvd_path)
{
    uint32_t refresh_hz = 0;
    const char *root = g_getenv("XGRID_MODS_DIR");

    if (dvd_path != NULL && dvd_path[0] != '\0' &&
        mods_root_has_entries(root)) {
        XGridMediaInfo info;
        char error[256] = "";

        if (xgrid_media_image_probe(dvd_path, &info, error, sizeof(error))) {
            XGridModsPlan *plan = NULL;
            if (xgrid_mods_plan_build(root, info.title_id,
                                      info.certificate_version,
                                      info.game_region, &plan)) {
                refresh_hz = xgrid_mods_plan_refresh_hz(plan);
                xgrid_mods_plan_free(plan);
            }
        } else {
            fprintf(stderr,
                    "xgrid-mods: cannot probe the disc for mod settings: %s\n",
                    error);
        }
    }

    xgrid_video_timing_set_refresh_hint_hz(refresh_hz);
    if (refresh_hz != 0) {
        fprintf(stderr, "xgrid-mods: vblank refresh hint %u Hz\n",
                refresh_hz);
    }
}
