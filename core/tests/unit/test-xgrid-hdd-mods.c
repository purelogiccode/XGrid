/*
 * XGrid hard-disk title-update filter tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Pins the xgridhddmods block filter over a raw image: the JSON drive option,
 * node registration, read overlay, raw child reads, partial reads and write
 * trimming.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qobject/qdict.h"
#include "qemu/main-loop.h"
#include "block/block.h"
#include "system/block-backend.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/block/xgrid-hdd-mods.h"
#include "../../xgrid-core/block/xgrid-hdd-patches.h"

#define TEST_IMAGE_SIZE 4096u

static void remove_tree(const char *path)
{
    GStatBuf st;

    if (g_stat(path, &st) == 0 && !S_ISDIR(st.st_mode)) {
        g_remove(path);
    }
}

static void test_filter_overlay_and_write(void)
{
    char *root = g_dir_make_tmp("xgrid-hddmods-XXXXXX", NULL);
    char *path = g_build_filename(root, "hdd.img", NULL);
    uint8_t original[TEST_IMAGE_SIZE];
    uint8_t buf[TEST_IMAGE_SIZE];
    char *option;
    Error *error = NULL;
    BlockBackend *blk;

    g_assert_nonnull(root);
    for (size_t i = 0; i < sizeof(original); i++) {
        original[i] = (uint8_t)((i * 5u + 1u) & 0xFFu);
    }
    g_assert_true(g_file_set_contents(path, (const char *)original,
                                      sizeof(original), NULL));

    option = xgrid_hdd_mods_drive_option(path, "raw");
    g_assert_nonnull(option);
    g_assert_true(g_str_has_prefix(option, "json:"));
    blk = blk_new_open(option, NULL, qdict_new(), BDRV_O_RDWR, &error);
    if (blk == NULL && error != NULL) {
        g_test_message("open failed: %s", error_get_pretty(error));
    }
    g_assert_null(error);
    g_assert_nonnull(blk);
    g_free(option);
    g_assert_true(xgrid_hdd_mods_present());

    g_assert_cmpint(blk_pread(blk, 0, sizeof(buf), buf, 0), ==, 0);
    g_assert_cmpmem(buf, sizeof(buf), original, sizeof(original));

    uint8_t raw[2] = "";
    g_assert_true(xgrid_hdd_mods_read_raw(100, raw, sizeof(raw)));
    g_assert_cmpmem(raw, sizeof(raw), original + 100, sizeof(raw));

    XGridHddPatch *patch = g_new0(XGridHddPatch, 1);
    patch[0].offset = 100;
    patch[0].length = 2;
    patch[0].bytes = g_malloc(2);
    patch[0].bytes[0] = 0xAA;
    patch[0].bytes[1] = 0xBB;
    xgrid_hdd_patches_replace(patch, 1);

    g_assert_cmpint(blk_pread(blk, 0, sizeof(buf), buf, 0), ==, 0);
    g_assert_cmpmem(buf, 100, original, 100);
    g_assert_cmphex(buf[100], ==, 0xAA);
    g_assert_cmphex(buf[101], ==, 0xBB);
    g_assert_cmpmem(buf + 102, sizeof(buf) - 102, original + 102,
                    sizeof(original) - 102);

    /* A raw read still bypasses the overlay. */
    g_assert_true(xgrid_hdd_mods_read_raw(100, raw, sizeof(raw)));
    g_assert_cmpmem(raw, sizeof(raw), original + 100, sizeof(raw));

    /* A guest write replaces the patched byte at 101 and trims the overlay. */
    uint8_t written = 0x5A;
    g_assert_cmpint(blk_pwrite(blk, 101, 1, &written, 0), ==, 0);
    g_assert_cmpint(blk_pread(blk, 100, 2, raw, 0), ==, 0);
    g_assert_cmphex(raw[0], ==, 0xAA);
    g_assert_cmphex(raw[1], ==, 0x5A);

    /* Reads across a patch and write boundary combine both sources. */
    uint8_t partial[4] = "";
    g_assert_cmpint(blk_pread(blk, 98, sizeof(partial), partial, 0), ==, 0);
    g_assert_cmphex(partial[0], ==, original[98]);
    g_assert_cmphex(partial[1], ==, original[99]);
    g_assert_cmphex(partial[2], ==, 0xAA);
    g_assert_cmphex(partial[3], ==, 0x5A);

    g_assert_cmpint(blk_flush(blk), ==, 0);
    blk_unref(blk);
    xgrid_hdd_patches_clear();

    /* The write reached the underlying image; the patch did not. */
    gchar *contents = NULL;
    gsize length = 0;
    g_assert_true(g_file_get_contents(path, &contents, &length, NULL));
    g_assert_cmpuint(length, ==, sizeof(original));
    g_assert_cmpmem(contents, 101, original, 101);
    g_assert_cmphex((uint8_t)contents[101], ==, 0x5A);
    g_assert_cmpmem(contents + 102, sizeof(original) - 102, original + 102,
                    sizeof(original) - 102);
    g_free(contents);

    remove_tree(path);
    g_rmdir(root);
    g_free(path);
    g_free(root);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/hdd-mods/filter-overlay-and-write",
                    test_filter_overlay_and_write);
    return g_test_run();
}
