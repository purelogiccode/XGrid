/*
 * XGrid CHD block driver for the xemu core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The guest reads a disc; this driver decodes CHD hunks on demand, so a
 * compressed image boots and plays without an extraction step. All format work
 * is libchdr 0.3.0 (BSD-3-Clause, Copyright Romain Tisserand); see
 * thirdparty/libchdr/LICENSE.txt and THIRD_PARTY_NOTICES.md.
 *
 * Design notes:
 *  - Disc I/O is cold (a 12x DVD is ~16 MB/s), so a synchronous hunk decode in
 *    the read coroutine costs nothing measurable against emulation. A small
 *    decoded hunk cache with optional sequential read-ahead keeps repeated
 *    sector walks and overlapping reads as copies while preserving seeks.
 *  - Only reads are supported; a CHD is an archive, never a writable disk.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/block_int.h"
#include "qemu/module.h"
#include "qemu/iov.h"
#include "libchdr/chd.h"
#include "xgrid-decode-cache.h"
#include "xgrid-iso.h"
#include "xgrid-mod-image.h"

#define XGRIDCHD_PROBE_SCORE 100
#define XGRIDCHD_MAGIC "MComprHD"
/* A corrupted header must not turn into a multi-gigabyte allocation. */
#define XGRIDCHD_MAX_HUNK (16u * 1024u * 1024u)

typedef struct BDRVXgridChdState {
    chd_file *chd;
    const chd_header *header;
    XGridDecodeCache *cache;
    uint64_t offset;
    uint64_t game_size;
    XGridModImage *mods;
} BDRVXgridChdState;

static bool xgridchd_game_read(void *opaque, uint64_t offset, void *buffer,
                               size_t size);

static int xgridchd_probe(const uint8_t *buf, int buf_size, const char *filename)
{
    if (buf_size < 8 || memcmp(buf, XGRIDCHD_MAGIC, 8) != 0) {
        return 0;
    }

    return XGRIDCHD_PROBE_SCORE;
}

static int xgridchd_decode_hunk(void *opaque, uint64_t block, uint8_t *out)
{
    BDRVXgridChdState *s = opaque;
    chd_error err;

    if (block > UINT32_MAX || block >= s->header->totalhunks) {
        return -EIO;
    }

    err = chd_read(s->chd, (uint32_t)block, out);
    return err == CHDERR_NONE ? 0 : -EIO;
}

/* Reads logical image bytes through the hunk cache, for partition probing. */
static bool xgridchd_read_at(void *opaque, uint64_t offset, void *buffer,
                             size_t size)
{
    BDRVXgridChdState *s = opaque;
    uint8_t *out = buffer;

    while (size > 0) {
        uint64_t hunk = offset / s->header->hunkbytes;
        uint32_t within = offset % s->header->hunkbytes;
        uint32_t length = MIN((uint64_t)size,
                              (uint64_t)(s->header->hunkbytes - within));
        const uint8_t *hunk_data;

        if (xgrid_decode_cache_get(s->cache, xgridchd_decode_hunk, s, hunk,
                                   &hunk_data) < 0) {
            return false;
        }

        memcpy(out, hunk_data + within, length);
        out += length;
        offset += length;
        size -= length;
    }

    return true;
}

static int xgridchd_open(BlockDriverState *bs, QDict *options, int flags,
                         Error **errp)
{
    BDRVXgridChdState *s = bs->opaque;
    const char *filename;
    chd_error err;
    int ret;

    ret = bdrv_open_file_child(NULL, options, "file", bs, errp);
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();

    filename = bs->file->bs->filename;
    err = chd_open(filename, CHD_OPEN_READ, NULL, &s->chd);
    if (err != CHDERR_NONE) {
        error_setg(errp, "xgridchd: cannot open '%s': %s",
                   filename, chd_error_string(err));
        return -EINVAL;
    }

    s->header = chd_get_header(s->chd);
    if (s->header == NULL || s->header->hunkbytes == 0 ||
        s->header->hunkbytes > XGRIDCHD_MAX_HUNK ||
        s->header->logicalbytes == 0) {
        error_setg(errp, "xgridchd: '%s' has no readable CHD header", filename);
        chd_close(s->chd);
        s->chd = NULL;
        return -EINVAL;
    }

    s->cache = xgrid_decode_cache_new(s->header->hunkbytes,
                                      XGRID_DECODE_CACHE_MAX_BLOCKS);
    if (s->cache == NULL) {
        error_setg(errp, "xgridchd: cannot allocate the hunk cache");
        chd_close(s->chd);
        s->chd = NULL;
        return -ENOMEM;
    }

    s->offset = xgrid_iso_find_game_offset(xgridchd_read_at, s,
                                           s->header->logicalbytes);
    if (s->offset == UINT64_MAX) {
        s->offset = 0;
    }
    s->game_size = s->header->logicalbytes - s->offset;
    Error *mod_err = NULL;
    if (!xgrid_mod_image_open(xgridchd_game_read, s, s->game_size, NULL,
                              &s->mods, &mod_err)) {
        fprintf(stderr, "xgrid-mods: CHD overlay disabled: %s\n",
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

static void xgridchd_close(BlockDriverState *bs)
{
    BDRVXgridChdState *s = bs->opaque;

    xgrid_mod_image_close(s->mods);
    s->mods = NULL;
    xgrid_decode_cache_free(s->cache);
    s->cache = NULL;

    if (s->chd != NULL) {
        chd_close(s->chd);
        s->chd = NULL;
    }
}

static bool xgridchd_game_read(void *opaque, uint64_t offset, void *buffer,
                               size_t size)
{
    BDRVXgridChdState *s = opaque;

    if (offset > s->game_size || size > s->game_size - offset) {
        return false;
    }
    return xgridchd_read_at(s, s->offset + offset, buffer, size);
}

static int coroutine_fn GRAPH_RDLOCK
xgridchd_co_preadv(BlockDriverState *bs, int64_t offset, int64_t bytes,
                   QEMUIOVector *qiov, BdrvRequestFlags flags)
{
    BDRVXgridChdState *s = bs->opaque;
    int64_t done = 0;

    if (s->mods != NULL) {
        uint8_t buffer[4096];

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

    while (done < bytes) {
        uint64_t position = s->offset + (uint64_t)offset + (uint64_t)done;
        uint64_t hunk = position / s->header->hunkbytes;
        uint32_t within = position % s->header->hunkbytes;
        uint32_t length = MIN((uint64_t)(bytes - done),
                              (uint64_t)(s->header->hunkbytes - within));
        const uint8_t *hunk_data;

        if (xgrid_decode_cache_get(s->cache, xgridchd_decode_hunk, s, hunk,
                                   &hunk_data) < 0) {
            return -EIO;
        }

        qemu_iovec_from_buf(qiov, done, hunk_data + within, length);
        done += length;
    }

    return 0;
}

static BlockDriver bdrv_xgridchd = {
    .format_name     = "xgridchd",
    .instance_size   = sizeof(BDRVXgridChdState),
    .bdrv_probe      = xgridchd_probe,
    .bdrv_open       = xgridchd_open,
    .bdrv_child_perm = bdrv_default_perms,
    .bdrv_close      = xgridchd_close,
    .bdrv_co_preadv  = xgridchd_co_preadv,
    .is_format       = true,
};

static void bdrv_xgridchd_init(void)
{
    bdrv_register(&bdrv_xgridchd);
}

block_init(bdrv_xgridchd_init);
