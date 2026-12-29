/*
 * XGrid active community-mod runtime state: the per-disc mod.txt refresh:
 * vblank hint and the resolved [$u\...] title-update read patches.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "xgrid-mods-runtime.h"
#include "xgrid-mods.h"
#include "xgrid-hdd-mods.h"
#include "xgrid-hdd-patches.h"
#include "xgrid-title-update.h"
#include "../media/xgrid-media-image.h"
#include "../display/xgrid-video-timing.h"

/* Retail Xbox E: partition on the hard disk (partition 1). */
#define XGRID_HDD_SECTOR_BYTES 512u
#define XGRID_HDD_E_START_LBA 0x0055F400u
#define XGRID_HDD_E_SECTORS 0x009896B0u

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

typedef struct HddModsReader {
    uint64_t base;
} HddModsReader;

static bool title_update_read(void *opaque, uint64_t offset, void *buffer,
                              size_t size)
{
    HddModsReader *reader = opaque;

    if (offset > UINT64_MAX - reader->base) {
        return false;
    }
    return xgrid_hdd_mods_read_raw(reader->base + offset, buffer, size);
}

static bool plan_has_update_patch(const XGridModsPlan *plan)
{
    for (size_t i = 0; i < xgrid_mods_plan_patch_count(plan); i++) {
        const XGridModPatchOp *op = xgrid_mods_plan_patch(plan, i);

        if (op != NULL && op->kind == XGRID_MOD_PATCH_UPDATE_LINE) {
            return true;
        }
    }
    return false;
}

void xgrid_mods_runtime_refresh(const char *dvd_path)
{
    uint32_t refresh_hz = 0;
    XGridHddPatch *patches = NULL;
    size_t patch_count = 0;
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
                if (plan_has_update_patch(plan)) {
                    if (!xgrid_hdd_mods_present()) {
                        fprintf(stderr,
                                "xgrid-mods: title-update sections need the "
                                "hard disk; skipped\n");
                    } else {
                        HddModsReader reader = {
                            .base = (uint64_t)XGRID_HDD_E_START_LBA *
                                    XGRID_HDD_SECTOR_BYTES,
                        };
                        uint64_t e_size = (uint64_t)XGRID_HDD_E_SECTORS *
                                          XGRID_HDD_SECTOR_BYTES;
                        if (!xgrid_title_update_resolve(
                                info.title_id, plan, title_update_read, &reader,
                                reader.base, e_size, &patches,
                                &patch_count)) {
                            fprintf(stderr,
                                    "xgrid-mods: title-update patch "
                                    "resolution ran out of memory\n");
                        }
                    }
                }
                xgrid_mods_plan_free(plan);
            }
        } else {
            fprintf(stderr,
                    "xgrid-mods: cannot probe the disc for mod settings: %s\n",
                    error);
        }
    }

    xgrid_hdd_patches_replace(patches, patch_count);
    xgrid_video_timing_set_refresh_hint_hz(refresh_hz);
    if (refresh_hz != 0) {
        fprintf(stderr, "xgrid-mods: vblank refresh hint %u Hz\n",
                refresh_hz);
    }
}
