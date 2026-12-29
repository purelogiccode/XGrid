/*
 * XGrid raw ISO block driver for the xemu core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Presents the XDVDFS game partition of an ISO/XISO at LBA 0. An optimized
 * XISO already starts there; a full Redump image keeps its video partition in
 * front, so this driver detects the XGD partition offset and maps guest reads
 * past it. Nothing is extracted and the image is never modified.
 *
 * When XGRID_MODS_DIR names a user-supplied mods folder, the modded view is
 * built over the game partition before the guest reads it.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/block-io.h"
#include "block/block_int.h"
#include "qemu/module.h"
#include "qemu/iov.h"
#include "xgrid-iso.h"
#include "xgrid-mod-image.h"

typedef struct BDRVXgridIsoState {
    uint64_t offset;
    uint64_t game_size;
    FILE *stream;
    GMutex lock;
    bool lock_ready;
    XGridModImage *mods;
} BDRVXgridIsoState;

static bool xgridiso_probe_read(void *opaque, uint64_t offset, void *buffer,
                                size_t size)
{
    FILE *file = opaque;

    if (fseeko(file, (off_t)offset, SEEK_SET) != 0) {
        return false;
    }

    return fread(buffer, 1, size, file) == size;
}

static bool xgridiso_game_read(void *opaque, uint64_t offset, void *buffer,
                               size_t size)
{
    BDRVXgridIsoState *s = opaque;
    bool ok;

    if (offset > s->game_size || size > s->game_size - offset) {
        return false;
    }

    g_mutex_lock(&s->lock);
    ok = fseeko(s->stream, (off_t)(s->offset + offset), SEEK_SET) == 0 &&
         fread(buffer, 1, size, s->stream) == size;
    g_mutex_unlock(&s->lock);
    return ok;
}

static void xgridiso_cleanup(BDRVXgridIsoState *s)
{
    xgrid_mod_image_close(s->mods);
    s->mods = NULL;
    if (s->stream != NULL) {
        fclose(s->stream);
        s->stream = NULL;
    }
    if (s->lock_ready) {
        g_mutex_clear(&s->lock);
        s->lock_ready = false;
    }
}

static int xgridiso_open(BlockDriverState *bs, QDict *options, int flags,
                         Error **errp)
{
    BDRVXgridIsoState *s = bs->opaque;
    const char *filename;
    int64_t length;
    int ret;

    ret = bdrv_open_file_child(NULL, options, "file", bs, errp);
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();

    length = bdrv_getlength(bs->file->bs);
    if (length < 0) {
        error_setg_errno(errp, -length, "xgridiso: cannot size the image");
        return length;
    }

    filename = bs->file->bs->filename;
    s->stream = fopen(filename, "rb");
    if (s->stream == NULL) {
        error_setg_errno(errp, errno, "xgridiso: cannot open '%s'", filename);
        return -errno;
    }
    g_mutex_init(&s->lock);
    s->lock_ready = true;

    s->offset = xgrid_iso_find_game_offset(xgridiso_probe_read, s->stream,
                                           (uint64_t)length);

    /* An unrecognized layout keeps the historical raw behavior. */
    if (s->offset == UINT64_MAX) {
        s->offset = 0;
    }
    s->game_size = (uint64_t)length - s->offset;

    Error *mod_err = NULL;
    if (!xgrid_mod_image_open(xgridiso_game_read, s, s->game_size, NULL,
                              &s->mods, &mod_err)) {
        fprintf(stderr, "xgrid-mods: ISO overlay disabled: %s\n",
                mod_err != NULL ? error_get_pretty(mod_err) :
                                  "overlay failed");
        error_free(mod_err);
        s->mods = NULL;
    }

    uint64_t size = s->mods != NULL ? xgrid_mod_image_size(s->mods) :
                                      s->game_size;
    bs->total_sectors = size / BDRV_SECTOR_SIZE;
    bs->bl.request_alignment = 1;

    return 0;
}

static void xgridiso_close(BlockDriverState *bs)
{
    BDRVXgridIsoState *s = bs->opaque;

    xgridiso_cleanup(s);
}

static int coroutine_fn GRAPH_RDLOCK
xgridiso_co_preadv(BlockDriverState *bs, int64_t offset, int64_t bytes,
                   QEMUIOVector *qiov, BdrvRequestFlags flags)
{
    BDRVXgridIsoState *s = bs->opaque;

    if (offset < 0 || bytes < 0 || offset > INT64_MAX - (int64_t)s->offset) {
        return -EINVAL;
    }

    if (s->mods != NULL) {
        uint8_t buffer[4096];
        int64_t done = 0;

        (void)flags;
        while (done < bytes) {
            int64_t chunk = MIN(bytes - done, (int64_t)sizeof(buffer));
            int ret = xgrid_mod_image_read(s->mods,
                                           (uint64_t)offset + (uint64_t)done,
                                           buffer, (size_t)chunk);
            if (ret < 0) {
                return ret;
            }
            qemu_iovec_from_buf(qiov, done, buffer, (size_t)chunk);
            done += chunk;
        }
        return 0;
    }

    return bdrv_co_preadv(bs->file, offset + (int64_t)s->offset, bytes, qiov,
                          flags);
}

static BlockDriver bdrv_xgridiso = {
    .format_name     = "xgridiso",
    .instance_size   = sizeof(BDRVXgridIsoState),
    .bdrv_open       = xgridiso_open,
    .bdrv_child_perm = bdrv_default_perms,
    .bdrv_close      = xgridiso_close,
    .bdrv_co_preadv  = xgridiso_co_preadv,
    .is_format       = true,
};

static void bdrv_xgridiso_init(void)
{
    bdrv_register(&bdrv_xgridiso);
}

block_init(bdrv_xgridiso_init);
