/*
 * XGrid extracted game folder block driver for the xemu core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Presents a folder holding default.xbe and its files as the XDVDFS disc they
 * would form. The shared synthesizer builds the descriptor and directory
 * tables in memory; file sectors are read from the host files on demand. The
 * folder path is resolved by the core before opening, so the file child is the
 * folder's default.xbe.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/block_int.h"
#include "qemu/module.h"
#include "qemu/iov.h"
#include "xgrid-folder-image.h"
#include "xgrid-mod-image.h"

typedef struct BDRVXgridFolderState {
    XGridFolderImage *image;
    XGridModImage *mods;
} BDRVXgridFolderState;

static int xgridfolder_probe(const uint8_t *buf, int buf_size,
                             const char *filename)
{
    (void)buf;
    (void)buf_size;
    (void)filename;
    return 0;
}

static bool xgridfolder_game_read(void *opaque, uint64_t offset,
                                  void *buffer, size_t size)
{
    BDRVXgridFolderState *s = opaque;

    return xgrid_folder_image_read(s->image, offset, buffer, size) == 0;
}

static int xgridfolder_open(BlockDriverState *bs, QDict *options, int flags,
                            Error **errp)
{
    BDRVXgridFolderState *s = bs->opaque;
    const char *filename;
    int ret;

    ret = bdrv_open_file_child(NULL, options, "file", bs, errp);
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();

    filename = bs->file->bs->filename;
    s->image = xgrid_folder_image_open(filename, errp);
    if (s->image == NULL) {
        return -EINVAL;
    }

    uint64_t size = xgrid_folder_image_size(s->image);
    Error *mod_err = NULL;
    if (!xgrid_mod_image_open(xgridfolder_game_read, s, size, NULL,
                              &s->mods, &mod_err)) {
        fprintf(stderr, "xgrid-mods: folder overlay disabled: %s\n",
                mod_err != NULL ? error_get_pretty(mod_err) :
                                  "overlay failed");
        error_free(mod_err);
        s->mods = NULL;
    }
    if (s->mods != NULL) {
        size = xgrid_mod_image_size(s->mods);
    }
    bs->total_sectors = size / BDRV_SECTOR_SIZE;
    bs->bl.request_alignment = 1;
    return 0;
}

static void xgridfolder_close(BlockDriverState *bs)
{
    BDRVXgridFolderState *s = bs->opaque;

    xgrid_mod_image_close(s->mods);
    s->mods = NULL;
    xgrid_folder_image_close(s->image);
    s->image = NULL;
}

static int coroutine_fn GRAPH_RDLOCK
xgridfolder_co_preadv(BlockDriverState *bs, int64_t offset, int64_t bytes,
                      QEMUIOVector *qiov, BdrvRequestFlags flags)
{
    BDRVXgridFolderState *s = bs->opaque;
    uint8_t buffer[4096];
    int64_t done = 0;

    (void)flags;

    if (offset < 0 || bytes < 0) {
        return -EINVAL;
    }

    while (done < bytes) {
        int64_t chunk = MIN(bytes - done, (int64_t)sizeof(buffer));
        bool has_mods = s->mods != NULL;
        int ret = has_mods
                      ? xgrid_mod_image_read(
                            s->mods, (uint64_t)offset + (uint64_t)done,
                            buffer, (size_t)chunk)
                      : xgrid_folder_image_read(
                            s->image, (uint64_t)offset + (uint64_t)done,
                            buffer, (size_t)chunk);
        if (ret < 0) {
            return ret;
        }
        qemu_iovec_from_buf(qiov, done, buffer, (size_t)chunk);
        done += chunk;
    }

    return 0;
}

static BlockDriver bdrv_xgridfolder = {
    .format_name = "xgridfolder",
    .instance_size = sizeof(BDRVXgridFolderState),
    .bdrv_probe = xgridfolder_probe,
    .bdrv_open = xgridfolder_open,
    .bdrv_child_perm = bdrv_default_perms,
    .bdrv_close = xgridfolder_close,
    .bdrv_co_preadv = xgridfolder_co_preadv,
    .is_format = true,
};

static void bdrv_xgridfolder_init(void)
{
    bdrv_register(&bdrv_xgridfolder);
}

block_init(bdrv_xgridfolder_init);
