/*
 * XGrid ZArchive (.zar) block driver for the xemu core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Exposes the disc image stored in a ZArchive as the guest's DVD. The decoder
 * lives in xgrid-zar-image.c and is shared with the media worker, so a probe
 * and the guest read the same mapped stream.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/block_int.h"
#include "qemu/module.h"
#include "qemu/iov.h"
#include "xgrid-zar-image.h"
#include "xgrid-mod-image.h"

typedef struct BDRVXgridZarState {
    XGridZarImage *image;
    XGridModImage *mods;
} BDRVXgridZarState;

static int xgridzar_probe(const uint8_t *buf, int buf_size,
                          const char *filename)
{
    (void)buf;
    (void)buf_size;
    (void)filename;
    /* The magic is at the end of the file, out of reach of a header probe. */
    return 0;
}

static bool xgridzar_game_read(void *opaque, uint64_t offset, void *buffer,
                               size_t size)
{
    BDRVXgridZarState *s = opaque;

    return xgrid_zar_image_read(s->image, offset, buffer, size) == 0;
}

static int xgridzar_open(BlockDriverState *bs, QDict *options, int flags,
                         Error **errp)
{
    BDRVXgridZarState *s = bs->opaque;
    const char *filename;
    int ret;

    ret = bdrv_open_file_child(NULL, options, "file", bs, errp);
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();

    filename = bs->file->bs->filename;
    s->image = xgrid_zar_image_open(filename, errp);
    if (s->image == NULL) {
        return -EINVAL;
    }

    uint64_t size = xgrid_zar_image_size(s->image);
    Error *mod_err = NULL;
    if (!xgrid_mod_image_open(xgridzar_game_read, s, size, NULL, &s->mods,
                              &mod_err)) {
        fprintf(stderr, "xgrid-mods: ZArchive overlay disabled: %s\n",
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

static void xgridzar_close(BlockDriverState *bs)
{
    BDRVXgridZarState *s = bs->opaque;

    xgrid_mod_image_close(s->mods);
    s->mods = NULL;
    xgrid_zar_image_close(s->image);
    s->image = NULL;
}

static int coroutine_fn GRAPH_RDLOCK xgridzar_co_preadv(BlockDriverState *bs,
                                                        int64_t offset,
                                                        int64_t bytes,
                                                        QEMUIOVector *qiov,
                                                        BdrvRequestFlags flags)
{
    BDRVXgridZarState *s = bs->opaque;
    uint8_t *buffer;
    int ret;

    (void)flags;

    if (offset < 0 || bytes < 0 || (uint64_t)bytes > SIZE_MAX) {
        return -EINVAL;
    }

    if (bytes == 0) {
        return 0;
    }

    buffer = g_try_malloc((size_t)bytes);
    if (buffer == NULL) {
        return -ENOMEM;
    }

    ret = s->mods != NULL
              ? xgrid_mod_image_read(s->mods, (uint64_t)offset, buffer,
                                     (size_t)bytes)
              : xgrid_zar_image_read(s->image, (uint64_t)offset, buffer,
                                     (size_t)bytes);
    if (ret == 0) {
        qemu_iovec_from_buf(qiov, 0, buffer, bytes);
    }

    g_free(buffer);
    return ret;
}

static BlockDriver bdrv_xgridzar = {
    .format_name = "xgridzar",
    .instance_size = sizeof(BDRVXgridZarState),
    .bdrv_probe = xgridzar_probe,
    .bdrv_open = xgridzar_open,
    .bdrv_child_perm = bdrv_default_perms,
    .bdrv_close = xgridzar_close,
    .bdrv_co_preadv = xgridzar_co_preadv,
    .is_format = true,
};

static void bdrv_xgridzar_init(void)
{
    bdrv_register(&bdrv_xgridzar);
}

block_init(bdrv_xgridzar_init);
