/*
 * XGrid CCI block driver for the xemu core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * CCI ("CCIM") is the compressed Xbox disc container used by Cerbios and
 * Repackinator: fixed 2048-byte sectors, each stored raw or as one LZ4 block,
 * with a random-access index. libCCI (vendored under thirdparty/libcci) parses
 * the header/index, decodes sectors and stitches split `name.N.cci` parts.
 *
 * This adapter adds the XGrid disc contract: the XDVDFS game partition is
 * mapped to LBA 0, so a CCI built from a full Redump image boots the game
 * rather than its video partition. Reads stay compressed; nothing is extracted.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/block_int.h"
#include "qemu/module.h"
#include "qemu/iov.h"
#include "cci/cci.h"
#include "xgrid-decode-cache.h"
#include "xgrid-iso.h"
#include "xgrid-mod-image.h"

typedef struct BDRVXgridCciState {
    cci_volume *volume;
    XGridDecodeCache *cache;
    uint64_t offset;
    uint64_t game_size;
    XGridModImage *mods;
} BDRVXgridCciState;

static int xgridcci_decode_sector(void *opaque, uint64_t block, uint8_t *out)
{
    BDRVXgridCciState *s = opaque;

    switch (cci_volume_read_sector(s->volume, block, out)) {
    case CCI_OK:
        return 0;
    case CCI_ERR_NOMEM:
        return -ENOMEM;
    case CCI_ERR_RANGE:
    case CCI_ERR_ARG:
        return -EINVAL;
    default:
        return -EIO;
    }
}

static int xgridcci_read_cached(BDRVXgridCciState *s, uint64_t offset,
                                uint8_t *out, size_t bytes)
{
    size_t done = 0;

    while (done < bytes) {
        uint64_t position = offset + done;
        uint64_t sector = position / CCI_SECTOR_SIZE;
        uint32_t within = position % CCI_SECTOR_SIZE;
        uint32_t length = MIN((uint64_t)(bytes - done),
                              (uint64_t)(CCI_SECTOR_SIZE - within));
        const uint8_t *sector_data;

        if (xgrid_decode_cache_get(s->cache, xgridcci_decode_sector, s,
                                   sector, &sector_data) < 0) {
            return -EIO;
        }

        memcpy(out + done, sector_data + within, length);
        done += length;
    }

    return 0;
}

static bool xgridcci_probe_read(void *opaque, uint64_t offset, void *buffer,
                                size_t size)
{
    BDRVXgridCciState *s = opaque;

    return xgridcci_read_cached(s, offset, buffer, size) == 0;
}

static bool xgridcci_game_read(void *opaque, uint64_t offset, void *buffer,
                               size_t size)
{
    BDRVXgridCciState *s = opaque;

    if (offset > s->game_size || size > s->game_size - offset) {
        return false;
    }
    return xgridcci_read_cached(s, s->offset + offset, buffer, size) == 0;
}

static int xgridcci_error(int error)
{
    switch (error) {
    case CCI_OK:
        return 0;
    case CCI_ERR_NOMEM:
        return -ENOMEM;
    case CCI_ERR_RANGE:
    case CCI_ERR_ARG:
        return -EINVAL;
    default:
        return -EIO;
    }
}

static int xgridcci_probe(const uint8_t *buf, int buf_size, const char *filename)
{
    if (buf_size >= 4 && memcmp(buf, "CCIM", 4) == 0) {
        return 200;
    }

    if (filename != NULL) {
        const char *extension = strrchr(filename, '.');
        if (extension != NULL &&
            g_ascii_strcasecmp(extension, ".cci") == 0) {
            return 100;
        }
    }

    return 0;
}

static int xgridcci_open(BlockDriverState *bs, QDict *options, int flags,
                         Error **errp)
{
    BDRVXgridCciState *s = bs->opaque;
    const char *filename;
    uint64_t size;
    int ret;

    ret = bdrv_open_file_child(NULL, options, "file", bs, errp);
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();

    filename = bs->file->bs->filename;
    ret = cci_open_file(&s->volume, filename);
    if (ret != CCI_OK) {
        error_setg(errp, "xgridcci: %s", cci_strerror(ret));
        return xgridcci_error(ret);
    }

    size = cci_volume_size(s->volume);
    if (size == 0) {
        error_setg(errp, "xgridcci: '%s' contains no sectors", filename);
        cci_volume_free(s->volume);
        s->volume = NULL;
        return -EINVAL;
    }

    s->cache = xgrid_decode_cache_new(CCI_SECTOR_SIZE,
                                      XGRID_DECODE_CACHE_MAX_BLOCKS);
    if (s->cache == NULL) {
        error_setg(errp, "xgridcci: cannot allocate the sector cache");
        cci_volume_free(s->volume);
        s->volume = NULL;
        return -ENOMEM;
    }

    s->offset = xgrid_iso_find_game_offset(xgridcci_probe_read, s, size);
    if (s->offset == UINT64_MAX) {
        s->offset = 0;
    }

    s->game_size = size - s->offset;

    Error *mod_err = NULL;
    if (!xgrid_mod_image_open(xgridcci_game_read, s, s->game_size, NULL,
                              &s->mods, &mod_err)) {
        fprintf(stderr, "xgrid-mods: CCI overlay disabled: %s\n",
                mod_err != NULL ? error_get_pretty(mod_err) :
                                  "overlay failed");
        error_free(mod_err);
        s->mods = NULL;
    }
    uint64_t volume_size = s->mods != NULL ? xgrid_mod_image_size(s->mods) :
                                             s->game_size;
    bs->total_sectors = volume_size / BDRV_SECTOR_SIZE;
    bs->bl.request_alignment = 1;
    bs->bl.has_variable_length = false;

    return 0;
}

static void xgridcci_close(BlockDriverState *bs)
{
    BDRVXgridCciState *s = bs->opaque;

    xgrid_mod_image_close(s->mods);
    s->mods = NULL;
    xgrid_decode_cache_free(s->cache);
    s->cache = NULL;

    if (s->volume != NULL) {
        cci_volume_free(s->volume);
        s->volume = NULL;
    }
}

static int coroutine_fn GRAPH_RDLOCK
xgridcci_co_preadv(BlockDriverState *bs, int64_t offset, int64_t bytes,
                   QEMUIOVector *qiov, BdrvRequestFlags flags)
{
    BDRVXgridCciState *s = bs->opaque;
    int64_t done = 0;

    if (offset < 0 || bytes < 0 ||
        offset > INT64_MAX - (int64_t)s->offset) {
        return -EINVAL;
    }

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
        uint64_t sector = position / CCI_SECTOR_SIZE;
        uint32_t within = position % CCI_SECTOR_SIZE;
        uint32_t length = MIN((uint64_t)(bytes - done),
                              (uint64_t)(CCI_SECTOR_SIZE - within));
        const uint8_t *sector_data;

        if (xgrid_decode_cache_get(s->cache, xgridcci_decode_sector, s,
                                   sector, &sector_data) < 0) {
            return -EIO;
        }

        qemu_iovec_from_buf(qiov, done, sector_data + within, length);
        done += length;
    }

    return 0;
}

static int coroutine_fn GRAPH_RDLOCK
xgridcci_co_pwritev(BlockDriverState *bs, int64_t offset, int64_t bytes,
                    QEMUIOVector *qiov, BdrvRequestFlags flags)
{
    return -EROFS;
}

static int coroutine_fn GRAPH_RDLOCK
xgridcci_co_block_status(BlockDriverState *bs, unsigned int mode,
                         int64_t offset, int64_t bytes, int64_t *pnum,
                         int64_t *map, BlockDriverState **file)
{
    *pnum = bytes;
    *map = -1;
    *file = NULL;
    return BDRV_BLOCK_DATA;
}

static void xgridcci_child_perm(BlockDriverState *bs, BdrvChild *child,
                                BdrvChildRole role,
                                BlockReopenQueue *reopen_queue,
                                uint64_t parent_perm, uint64_t parent_shared,
                                uint64_t *nperm, uint64_t *nshared)
{
    bdrv_default_perms(bs, child, role, reopen_queue, parent_perm,
                       parent_shared, nperm, nshared);
    *nperm &= ~(BLK_PERM_WRITE | BLK_PERM_RESIZE);
}

static BlockDriver bdrv_xgridcci = {
    .format_name          = "xgridcci",
    .instance_size        = sizeof(BDRVXgridCciState),
    .is_format            = true,
    .bdrv_probe           = xgridcci_probe,
    .bdrv_open            = xgridcci_open,
    .bdrv_close           = xgridcci_close,
    .bdrv_child_perm      = xgridcci_child_perm,
    .bdrv_co_preadv       = xgridcci_co_preadv,
    .bdrv_co_pwritev      = xgridcci_co_pwritev,
    .bdrv_co_block_status = xgridcci_co_block_status,
};

static void bdrv_xgridcci_init(void)
{
    bdrv_register(&bdrv_xgridcci);
}

block_init(bdrv_xgridcci_init);
