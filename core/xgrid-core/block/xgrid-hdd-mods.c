/*
 * XGrid hard-disk title-update patch filter.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "qapi/error.h"
#include "block/block-io.h"
#include "block/block_int.h"
#include "qemu/module.h"

#include "xgrid-hdd-mods.h"
#include "xgrid-hdd-patches.h"

typedef struct BDRVXgridHddModsState {
    int reserved;
} BDRVXgridHddModsState;

static int hddmods_open(BlockDriverState *bs, QDict *options, int flags,
                        Error **errp)
{
    int ret = bdrv_open_file_child(NULL, options, "file", bs, errp);

    (void)flags;
    if (ret < 0) {
        return ret;
    }

    GRAPH_RDLOCK_GUARD_MAINLOOP();
    bs->supported_write_flags =
        BDRV_REQ_WRITE_UNCHANGED |
        (BDRV_REQ_FUA & bs->file->bs->supported_write_flags);
    bs->supported_zero_flags =
        BDRV_REQ_WRITE_UNCHANGED |
        ((BDRV_REQ_FUA | BDRV_REQ_MAY_UNMAP | BDRV_REQ_NO_FALLBACK) &
         bs->file->bs->supported_zero_flags);
    return 0;
}

static int64_t coroutine_fn GRAPH_RDLOCK
hddmods_co_getlength(BlockDriverState *bs)
{
    return bdrv_co_getlength(bs->file->bs);
}

typedef struct HddModsOverlayVisit {
    QEMUIOVector *qiov;
    size_t qiov_offset;
    uint64_t read_offset;
    uint64_t read_length;
} HddModsOverlayVisit;

static void hddmods_overlay_visit(void *opaque, uint64_t patch_offset,
                                  const uint8_t *bytes, uint32_t length)
{
    HddModsOverlayVisit *visit = opaque;
    uint64_t start = MAX(patch_offset, visit->read_offset);
    uint64_t end =
        MIN(patch_offset + length, visit->read_offset + visit->read_length);

    if (start >= end) {
        return;
    }

    size_t within = (size_t)(start - patch_offset);
    size_t qiov_at = visit->qiov_offset + (size_t)(start - visit->read_offset);
    qemu_iovec_from_buf(visit->qiov, qiov_at, bytes + within,
                        (size_t)(end - start));
}

static int coroutine_fn GRAPH_RDLOCK hddmods_co_preadv_part(
    BlockDriverState *bs, int64_t offset, int64_t bytes, QEMUIOVector *qiov,
    size_t qiov_offset, BdrvRequestFlags flags)
{
    int ret =
        bdrv_co_preadv_part(bs->file, offset, bytes, qiov, qiov_offset, flags);

    if (ret < 0 || (flags & BDRV_REQ_PREFETCH) || bytes <= 0 || offset < 0) {
        return ret;
    }

    HddModsOverlayVisit visit = {
        .qiov = qiov,
        .qiov_offset = qiov_offset,
        .read_offset = (uint64_t)offset,
        .read_length = (uint64_t)bytes,
    };
    xgrid_hdd_patches_visit((uint64_t)offset, (uint64_t)bytes,
                            hddmods_overlay_visit, &visit);
    return 0;
}

static int coroutine_fn GRAPH_RDLOCK hddmods_co_pwritev_part(
    BlockDriverState *bs, int64_t offset, int64_t bytes, QEMUIOVector *qiov,
    size_t qiov_offset, BdrvRequestFlags flags)
{
    int ret =
        bdrv_co_pwritev_part(bs->file, offset, bytes, qiov, qiov_offset, flags);

    if (ret == 0 && offset >= 0 && bytes > 0) {
        xgrid_hdd_patches_trim((uint64_t)offset, (uint64_t)bytes);
    }
    return ret;
}

static int coroutine_fn GRAPH_RDLOCK hddmods_co_pwrite_zeroes(
    BlockDriverState *bs, int64_t offset, int64_t bytes, BdrvRequestFlags flags)
{
    int ret = bdrv_co_pwrite_zeroes(bs->file, offset, bytes, flags);

    if (ret == 0 && offset >= 0 && bytes > 0) {
        xgrid_hdd_patches_trim((uint64_t)offset, (uint64_t)bytes);
    }
    return ret;
}

static int coroutine_fn GRAPH_RDLOCK hddmods_co_pdiscard(BlockDriverState *bs,
                                                         int64_t offset,
                                                         int64_t bytes)
{
    int ret = bdrv_co_pdiscard(bs->file, offset, bytes);

    if (ret == 0 && offset >= 0 && bytes > 0) {
        xgrid_hdd_patches_trim((uint64_t)offset, (uint64_t)bytes);
    }
    return ret;
}

static void coroutine_fn GRAPH_RDLOCK hddmods_co_eject(BlockDriverState *bs,
                                                       bool eject_flag)
{
    bdrv_co_eject(bs->file->bs, eject_flag);
}

static void coroutine_fn GRAPH_RDLOCK
hddmods_co_lock_medium(BlockDriverState *bs, bool locked)
{
    bdrv_co_lock_medium(bs->file->bs, locked);
}

static BlockDriver bdrv_xgrid_hdd_mods = {
    .format_name = "xgridhddmods",
    .instance_size = sizeof(BDRVXgridHddModsState),

    .bdrv_open = hddmods_open,
    .bdrv_child_perm = bdrv_default_perms,

    .bdrv_co_getlength = hddmods_co_getlength,
    .bdrv_co_preadv_part = hddmods_co_preadv_part,
    .bdrv_co_pwritev_part = hddmods_co_pwritev_part,
    .bdrv_co_pwrite_zeroes = hddmods_co_pwrite_zeroes,
    .bdrv_co_pdiscard = hddmods_co_pdiscard,
    .bdrv_co_eject = hddmods_co_eject,
    .bdrv_co_lock_medium = hddmods_co_lock_medium,

    .is_filter = true,
};

static void bdrv_xgrid_hdd_mods_init(void)
{
    bdrv_register(&bdrv_xgrid_hdd_mods);
}

block_init(bdrv_xgrid_hdd_mods_init);

static BlockDriverState *hddmods_find(void)
{
    BlockDriverState *bs = bdrv_find_node(XGRID_HDD_MODS_NODE_NAME);

    if (bs == NULL || bs->drv != &bdrv_xgrid_hdd_mods) {
        return NULL;
    }
    return bs;
}

bool xgrid_hdd_mods_present(void)
{
    return hddmods_find() != NULL;
}

bool xgrid_hdd_mods_read_raw(uint64_t offset, void *buffer, size_t size)
{
    BlockDriverState *bs = hddmods_find();

    if (bs == NULL || bs->file == NULL || (buffer == NULL && size != 0) ||
        offset > INT64_MAX || size > INT64_MAX) {
        return false;
    }
    return bdrv_pread(bs->file, (int64_t)offset, (int64_t)size, buffer, 0) == 0;
}

static void hddmods_json_string(GString *out, const char *text)
{
    for (const unsigned char *p = (const unsigned char *)text; *p != '\0';
         p++) {
        switch (*p) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (*p < 0x20) {
                g_string_append_printf(out, "\\u%04x", *p);
            } else {
                g_string_append_c(out, (char)*p);
            }
            break;
        }
    }
}

static bool hddmods_file_is_qcow2(const char *path)
{
    static const uint8_t magic[4] = { 'Q', 'F', 'I', 0xFB };
    uint8_t head[4];
    FILE *file = g_fopen(path, "rb");

    if (file == NULL) {
        return false;
    }
    size_t got = fread(head, 1, sizeof(head), file);
    fclose(file);
    return got == sizeof(head) && memcmp(head, magic, sizeof(magic)) == 0;
}

char *xgrid_hdd_mods_drive_option(const char *path, const char *format)
{
    bool qcow2;

    if (path == NULL) {
        return NULL;
    }
    if (format != NULL && g_ascii_strcasecmp(format, "qcow2") == 0) {
        qcow2 = true;
    } else if (format != NULL && g_ascii_strcasecmp(format, "raw") == 0) {
        qcow2 = false;
    } else {
        qcow2 = hddmods_file_is_qcow2(path);
    }

    GString *json = g_string_new("json:{\"driver\":\"xgridhddmods\","
                                 "\"node-name\":\"" XGRID_HDD_MODS_NODE_NAME
                                 "\",\"file\":{\"driver\":\"");
    g_string_append(json, qcow2 ? "qcow2" : "raw");
    g_string_append(json, "\",\"file\":{\"driver\":\"file\",\"filename\":\"");
    hddmods_json_string(json, path);
    g_string_append(json, "\"}}}");
    return g_string_free(json, FALSE);
}
