/*
 * xemu User Interface
 *
 * Copyright (C) 2020-2025 Matt Borgerson
 *
 * This program is free software; you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation; either version 2 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */

#include "xemu-snapshots.h"
#include "xemu-settings.h"
#include "xemu-xbe.h"

#include "block/aio.h"
#include "block/block_int.h"
#include "block/block-global-state.h"
#include "block/qapi.h"
#include "block/qdict.h"
#include "block/block-io.h"
#include "hw/i386/pc.h"
#include "hw/xbox/xbox.h"
#include "hw/xbox/chihiro/chihiro.h"
#include "migration/qemu-file.h"
#include "migration/channel-block.h"
#include "migration/snapshot.h"
#include "io/channel-buffer.h"
#include "block/block-io.h"
#include "qapi/error.h"
#include "qapi/qapi-commands-block.h"
#include "system/runstate.h"
#include "xgrid-core/snapshot/xgrid-snapshot-channel.h"
#include "xgrid-core/snapshot/xgrid-snapshot-format.h"

#include "ui/console.h"
#include "ui/input.h"

static QEMUSnapshotInfo *xemu_snapshots_metadata = NULL;
static XemuSnapshotData *xemu_snapshots_extra_data = NULL;
static int xemu_snapshots_len = 0;
static bool xemu_snapshots_dirty = true;

/*
 * The XBE header lives in guest memory. Reading it needs a DMA access, which
 * can take the pgraph lock through the surface access callback. A snapshot
 * save already holds that lock, so the title is captured before the save
 * starts and reused by xemu_snapshots_save_extra_data().
 */
static char *xemu_snapshot_xbe_title;

static void xemu_snapshots_capture_xbe_title(void)
{
    g_free(xemu_snapshot_xbe_title);
    xemu_snapshot_xbe_title = NULL;

    struct xbe *xbe_data = xemu_get_xbe_info();
    if (xbe_data == NULL || xbe_data->cert == NULL) {
        return;
    }

    xemu_snapshot_xbe_title =
        g_utf16_to_utf8(xbe_data->cert->m_title_name, 40, NULL, NULL, NULL);
}

/*
 * A dedicated qcow2 store is opened only for a save-state request, so no
 * long-lived block node remains at shutdown. Without one, the HDD's internal
 * snapshots are used.
 */
static const char *xemu_snapshot_store_path(void)
{
    const char *path = xbox_snapshot_store_path();
    if (path != NULL) {
        return path;
    }

    return chihiro_snapshot_store_path();
}

static bool xemu_snapshot_store_configured(void)
{
    const char *xbox_path = g_config.sys.files.snapshot_store_path;
    const char *chihiro_path = g_config.chihiro.roms.snapshot_store_path;
    const char *hdd = g_config.sys.files.hdd_path;

    if (xbox_path != NULL && xbox_path[0] != '\0' &&
        (g_config.sys.files.hdd_format == CONFIG_SYS_FILES_HDD_FORMAT_RAW ||
         hdd == NULL || hdd[0] == '\0')) {
        return true;
    }

    return chihiro_path != NULL && chihiro_path[0] != '\0';
}

static BlockDriverState *xemu_snapshot_store_open(const char *path, Error **err)
{
    QDict *options = qdict_new();
    qdict_put_str(options, "driver", "qcow2");
    qdict_put_str(options, "node-name", "xgrid-snapshot-store");
    return bdrv_open(path, NULL, options, BDRV_O_RDWR, err);
}

static strList *xemu_snapshot_store_devices(const char *node)
{
    strList *devices = g_new0(strList, 1);
    devices->value = g_strdup(node);
    return devices;
}

#define XEMU_SNAPSHOT_METADATA_MAX (256u << 10)

static void xemu_snapshots_parse_data(const uint8_t *buf, size_t size,
                                      XemuSnapshotData *data)
{
    if (size < 4) {
        return;
    }
    const uint32_t disc_path_size = ldl_be_p(buf);
    size_t offset = 4;
    if (disc_path_size > size - offset) {
        return;
    }
    const char *disc_path = disc_path_size ?
                                (const char *)buf + offset :
                                NULL;
    offset += disc_path_size;
    if (size - offset < 1) {
        return;
    }
    const size_t xbe_title_name_size = buf[offset++];
    if (xbe_title_name_size > size - offset) {
        return;
    }
    const char *xbe_title_name = xbe_title_name_size ?
                                     (const char *)buf + offset :
                                     NULL;
    offset += xbe_title_name_size;
    /* Old snapshots carry a thumbnail PNG after the title. It is skipped; the
     * shell never displayed it and loading it required a GL context. */
    if (size - offset < 4) {
        return;
    }
    const uint32_t thumbnail_size = ldl_be_p(buf + offset);
    offset += 4;
    if (thumbnail_size > size - offset) {
        return;
    }

    if (disc_path != NULL) {
        data->disc_path = g_malloc(disc_path_size + 1);
        memcpy(data->disc_path, disc_path, disc_path_size);
        data->disc_path[disc_path_size] = '\0';
    }
    if (xbe_title_name != NULL) {
        data->xbe_title_name = g_malloc(xbe_title_name_size + 1);
        memcpy(data->xbe_title_name, xbe_title_name, xbe_title_name_size);
        data->xbe_title_name[xbe_title_name_size] = '\0';
    }
}

/*
 * Reads the metadata prefix at the start of a versioned container's
 * uncompressed payload without inflating the whole VM state. Returns the
 * metadata bytes that follow the 12-byte metadata header, or NULL when the
 * container is damaged or has no metadata.
 */
static uint8_t *xemu_snapshots_decode_container_metadata(BlockDriverState *bs,
                                                         size_t *size_out)
{
    uint8_t header_bytes[XGRID_SNAPSHOT_HEADER_SIZE];
    char detail[XGRID_SNAPSHOT_DETAIL_SIZE];
    XGridSnapshotHeader header;

    *size_out = 0;
    int got = bdrv_load_vmstate(bs, header_bytes, 0, sizeof(header_bytes));
    if (got != (int)sizeof(header_bytes) ||
        !xgrid_snapshot_header_unpack(header_bytes, sizeof(header_bytes),
                                      &header, detail, sizeof(detail)) ||
        header.original_size < 12) {
        return NULL;
    }

    z_stream z;
    memset(&z, 0, sizeof(z));
    if (inflateInit(&z) != Z_OK) {
        return NULL;
    }

    uint8_t *prefix = g_malloc(XEMU_SNAPSHOT_METADATA_MAX);
    uint8_t chunk[16u << 10];
    uint64_t read_pos = XGRID_SNAPSHOT_HEADER_SIZE;
    const uint64_t stored_end = XGRID_SNAPSHOT_HEADER_SIZE +
                                header.stored_size;
    size_t produced = 0;
    size_t wanted = 0;
    uint8_t *result = NULL;
    bool failed = false;

    while (result == NULL && !failed) {
        const uint64_t left = stored_end - read_pos;
        const size_t take = left < sizeof(chunk) ? (size_t)left : sizeof(chunk);
        if (take == 0) {
            failed = true;
            break;
        }
        got = bdrv_load_vmstate(bs, chunk, read_pos, (int)take);
        if (got != (int)take) {
            failed = true;
            break;
        }
        read_pos += take;
        z.next_in = chunk;
        z.avail_in = (uInt)take;
        while (!failed && result == NULL) {
            if (produced == XEMU_SNAPSHOT_METADATA_MAX) {
                failed = true;
                break;
            }
            z.next_out = prefix + produced;
            z.avail_out = (uInt)(XEMU_SNAPSHOT_METADATA_MAX - produced);
            const int rc = inflate(&z, Z_NO_FLUSH);
            produced = (size_t)(z.next_out - prefix);
            if (wanted == 0 && produced >= 12) {
                if (ldl_be_p(prefix) != XEMU_SNAPSHOT_DATA_MAGIC ||
                    ldl_be_p(prefix + 4) != XEMU_SNAPSHOT_DATA_VERSION) {
                    failed = true;
                    break;
                }
                const uint64_t total =
                    12ull + (uint32_t)ldl_be_p(prefix + 8);
                if (total > header.original_size ||
                    total > XEMU_SNAPSHOT_METADATA_MAX) {
                    failed = true;
                    break;
                }
                wanted = (size_t)total;
            }
            if (wanted != 0 && produced >= wanted) {
                *size_out = wanted - 12;
                result = g_malloc(*size_out ? *size_out : 1);
                if (*size_out != 0) {
                    memcpy(result, prefix + 12, *size_out);
                }
                break;
            }
            if (rc == Z_STREAM_END) {
                failed = true;
                break;
            }
            if (rc != Z_OK && rc != Z_BUF_ERROR) {
                failed = true;
                break;
            }
            if (z.avail_in == 0) {
                break;
            }
            if (rc == Z_BUF_ERROR && z.avail_out != 0) {
                failed = true;
                break;
            }
        }
    }

    inflateEnd(&z);
    g_free(prefix);
    return result;
}

static void xemu_snapshots_load_data(BlockDriverState *bs_ro,
                                     QEMUSnapshotInfo *info,
                                     XemuSnapshotData *data, Error **err)
{
    data->disc_path = NULL;
    data->xbe_title_name = NULL;

    int res = bdrv_snapshot_load_tmp(bs_ro, info->id_str, info->name, err);
    if (res < 0) {
        return;
    }

    uint8_t header_bytes[12];
    res = bdrv_load_vmstate(bs_ro, header_bytes, 0, sizeof(header_bytes));
    if (res != (int)sizeof(header_bytes)) {
        return;
    }

    uint8_t *buf = NULL;
    size_t size = 0;
    if (xgrid_snapshot_has_magic(header_bytes, sizeof(header_bytes))) {
        buf = xemu_snapshots_decode_container_metadata(bs_ro, &size);
    } else {
        if (ldl_be_p(header_bytes) != XEMU_SNAPSHOT_DATA_MAGIC ||
            ldl_be_p(header_bytes + 4) != XEMU_SNAPSHOT_DATA_VERSION) {
            return;
        }
        const uint32_t data_size = ldl_be_p(header_bytes + 8);
        if (data_size > INT_MAX) {
            return;
        }
        size = data_size;
        buf = g_malloc(size ? size : 1);
        res = bdrv_load_vmstate(bs_ro, buf, sizeof(header_bytes), (int)size);
        if (res != (int)size) {
            g_free(buf);
            return;
        }
    }

    if (buf != NULL) {
        xemu_snapshots_parse_data(buf, size, data);
        g_free(buf);
    }
}

/*
 * The running HDD can be wrapped in the xgridhddmods filter; reopen the
 * backing file node so the read-only copy is a qcow2 image that supports
 * loading internal snapshots.
 */
static const char *xemu_snapshots_store_file(BlockDriverState *bs)
{
    BlockDriverState *base = bs;

    while (base->file != NULL && base->file->bs != NULL) {
        base = base->file->bs;
    }
    if (base->filename[0] != '\0') {
        return base->filename;
    }
    return bs->filename;
}

static void xemu_snapshots_all_load_data(BlockDriverState *bs,
                                         QEMUSnapshotInfo **info,
                                         XemuSnapshotData **data,
                                         int snapshots_len, Error **err)
{
    BlockDriverState *bs_ro;
    QDict *opts = qdict_new();
    const char *filename = xemu_snapshots_store_file(bs);

    assert(info && data);

    if (filename == NULL || filename[0] == '\0') {
        error_setg(err, "The snapshot store has no backing file");
        return;
    }

    if (*data) {
        for (int i = 0; i < xemu_snapshots_len; ++i) {
            g_free((*data)[i].xbe_title_name);
        }
        g_free(*data);
    }

    *data =
        (XemuSnapshotData *)g_malloc(sizeof(XemuSnapshotData) * snapshots_len);
    memset(*data, 0, sizeof(XemuSnapshotData) * snapshots_len);

    qdict_put_bool(opts, BDRV_OPT_READ_ONLY, true);
    bs_ro = bdrv_open(filename, NULL, opts,
                      BDRV_O_RO_WRITE_SHARE | BDRV_O_AUTO_RDONLY, err);
    if (!bs_ro) {
        return;
    }

    for (int i = 0; i < snapshots_len; ++i) {
        xemu_snapshots_load_data(bs_ro, (*info) + i, (*data) + i, err);
        if (*err) {
            break;
        }
    }

    bdrv_flush(bs_ro);
    bdrv_drain(bs_ro);
    assert(bs_ro->refcnt == 1);
    bdrv_unref(bs_ro);
    if (!(*err))
        xemu_snapshots_dirty = false;
}

int xemu_snapshots_list(QEMUSnapshotInfo **info, XemuSnapshotData **extra_data,
                        Error **err)
{
    BlockDriverState *bs;
    int snapshots_len;
    assert(err);

    if (!xemu_snapshots_dirty && xemu_snapshots_extra_data &&
        xemu_snapshots_metadata) {
        goto done;
    }

    if (xemu_snapshots_metadata)
        g_free(xemu_snapshots_metadata);

    if (xemu_snapshot_store_path() == NULL &&
        xemu_snapshot_store_configured()) {
        /* The core is still bringing the store up; report an empty list. */
        xemu_snapshots_len = 0;
        if (info) {
            *info = NULL;
        }
        if (extra_data) {
            *extra_data = NULL;
        }
        return 0;
    }

    const char *store_path = xemu_snapshot_store_path();
    BlockDriverState *store = NULL;
    if (store_path != NULL) {
        store = xemu_snapshot_store_open(store_path, err);
        if (store == NULL) {
            return -1;
        }
        bs = store;
    } else {
        bs = bdrv_all_find_vmstate_bs(NULL, false, NULL, err);
        if (!bs) {
            return -1;
        }
    }

    snapshots_len = bdrv_snapshot_list(bs, &xemu_snapshots_metadata);
    xemu_snapshots_all_load_data(bs, &xemu_snapshots_metadata,
                                 &xemu_snapshots_extra_data, snapshots_len,
                                 err);
    if (store != NULL) {
        bdrv_unref(store);
    }
    if (*err) {
        return -1;
    }

    xemu_snapshots_len = snapshots_len;

done:
    if (info) {
        *info = xemu_snapshots_metadata;
    }

    if (extra_data) {
        *extra_data = xemu_snapshots_extra_data;
    }

    return xemu_snapshots_len;
}

char *xemu_get_currently_loaded_disc_path(void)
{
    char *file = NULL;
    BlockInfoList *block_list, *info;

    block_list = qmp_query_block(NULL);
    
    for (info = block_list; info; info = info->next) {
        if (strcmp("ide0-cd1", info->value->device)) {
            continue;
        }

        if (info->value->inserted && info->value->inserted->node_name) {
            file = g_strdup(info->value->inserted->file);
        }
    }

    qapi_free_BlockInfoList(block_list);
    return file;
}

void xemu_snapshots_load(const char *vm_name, Error **err)
{
    RunState saved_state = runstate_get();
    bool vm_running = runstate_is_running();
    const char *store_path = xemu_snapshot_store_path();
    bool loaded = false;

    if (runstate_is_live(saved_state)) {
        vm_stop(RUN_STATE_RESTORE_VM);
    } else {
        /*
         * A restore can start while the machine is already paused. Notify
         * devices of RESTORE_VM explicitly so post-load hooks run and the
         * restored state stays paused afterwards.
         */
        runstate_set(RUN_STATE_RESTORE_VM);
        vm_state_notify(0, RUN_STATE_RESTORE_VM);
    }
    if (store_path != NULL) {
        BlockDriverState *store = xemu_snapshot_store_open(store_path, err);
        if (store != NULL) {
            const char *node = bdrv_get_node_name(store);
            strList *devices = xemu_snapshot_store_devices(node);
            loaded = load_snapshot(vm_name, node, true, devices, err);
            qapi_free_strList(devices);
            bdrv_unref(store);
        }
    } else {
        loaded = load_snapshot(vm_name, NULL, false, NULL, err);
    }

    if (loaded && vm_running) {
        vm_start();
    } else if (!vm_running) {
        runstate_set(saved_state);
    }
}

void xemu_snapshots_save(const char *vm_name, Error **err)
{
    const char *store_path = xemu_snapshot_store_path();

    xemu_snapshots_capture_xbe_title();

    if (store_path != NULL) {
        BlockDriverState *store = xemu_snapshot_store_open(store_path, err);
        if (store != NULL) {
            const char *node = bdrv_get_node_name(store);
            strList *devices = xemu_snapshot_store_devices(node);
            save_snapshot(vm_name, true, node, true, devices, err);
            qapi_free_strList(devices);
            bdrv_flush(store);
            bdrv_unref(store);
        }
    } else {
        save_snapshot(vm_name, true, NULL, false, NULL, err);
    }
}

void xemu_snapshots_delete(const char *vm_name, Error **err)
{
    const char *store_path = xemu_snapshot_store_path();
    if (store_path != NULL) {
        BlockDriverState *store = xemu_snapshot_store_open(store_path, err);
        if (store != NULL) {
            const char *node = bdrv_get_node_name(store);
            strList *devices = xemu_snapshot_store_devices(node);
            delete_snapshot(vm_name, true, devices, err);
            qapi_free_strList(devices);
            bdrv_unref(store);
        }
    } else {
        delete_snapshot(vm_name, false, NULL, err);
    }
}

void xemu_snapshots_save_extra_data(QEMUFile *f)
{
    char *path = xemu_get_currently_loaded_disc_path();
    size_t path_size = path ? strlen(path) : 0;

    size_t xbe_title_name_size =
        xemu_snapshot_xbe_title ? strlen(xemu_snapshot_xbe_title) : 0;

    qemu_put_be32(f, XEMU_SNAPSHOT_DATA_MAGIC);
    qemu_put_be32(f, XEMU_SNAPSHOT_DATA_VERSION);
    qemu_put_be32(f, 4 + path_size + 1 + xbe_title_name_size + 4);

    qemu_put_be32(f, path_size);
    if (path_size) {
        qemu_put_buffer(f, (const uint8_t *)path, path_size);
        g_free(path);
    }

    qemu_put_byte(f, xbe_title_name_size);
    if (xbe_title_name_size) {
        qemu_put_buffer(f, (const uint8_t *)xemu_snapshot_xbe_title,
                        xbe_title_name_size);
    }

    /* The thumbnail field stays in the layout for older readers; new saves
     * write an empty one. */
    qemu_put_be32(f, 0);

    xemu_snapshots_dirty = true;
}

bool xemu_snapshots_offset_extra_data(QEMUFile *f)
{
    unsigned int v;
    uint32_t version;
    uint32_t size;

    v = qemu_get_be32(f);
    if (v != XEMU_SNAPSHOT_DATA_MAGIC) {
        qemu_file_skip(f, -4);
        return true;
    }

    version = qemu_get_be32(f);
    (void)version;

    /* qemu_file_skip only works if you aren't skipping past internal buffer limit.
     * Unfortunately, it's not usable here.
     */
    size = qemu_get_be32(f);
    void *buf = g_malloc(size);
    qemu_get_buffer(f, buf, size);
    g_free(buf);

    return true;
}

void xemu_snapshots_mark_dirty(void)
{
    xemu_snapshots_dirty = true;
}

QEMUFile *xemu_snapshots_vmstate_output(BlockDriverState *bs, Error **errp)
{
    QIOChannel *inner = QIO_CHANNEL(qio_channel_block_new(bs));
    QIOChannel *channel = xgrid_snapshot_output_channel_new(inner, errp);
    object_unref(OBJECT(inner));
    if (channel == NULL) {
        return NULL;
    }
    QEMUFile *f = qemu_file_new_output(channel);
    object_unref(OBJECT(channel));
    return f;
}

static bool xemu_snapshots_read_vmstate(BlockDriverState *bs, uint8_t *buf,
                                        int64_t offset, size_t len)
{
    size_t done = 0;
    while (done < len) {
        const size_t left = len - done;
        const int take = left > (64u << 20) ? (64u << 20) : (int)left;
        if (bdrv_load_vmstate(bs, buf + done, offset + (int64_t)done, take) !=
            take) {
            return false;
        }
        done += (size_t)take;
    }
    return true;
}

QEMUFile *xemu_snapshots_vmstate_input(BlockDriverState *bs, Error **errp)
{
    uint8_t header_bytes[XGRID_SNAPSHOT_HEADER_SIZE];
    int got = bdrv_load_vmstate(bs, header_bytes, 0, sizeof(header_bytes));
    if (got == (int)sizeof(header_bytes) &&
        xgrid_snapshot_has_magic(header_bytes, sizeof(header_bytes))) {
        char detail[XGRID_SNAPSHOT_DETAIL_SIZE];
        XGridSnapshotHeader header;
        if (!xgrid_snapshot_header_unpack(header_bytes, sizeof(header_bytes),
                                          &header, detail, sizeof(detail))) {
            error_setg(errp, "Snapshot state is damaged: %s", detail);
            return NULL;
        }
        uint8_t *stored = g_try_malloc(header.stored_size
                                           ? (size_t)header.stored_size
                                           : 1);
        if (stored == NULL) {
            error_setg(errp, "Snapshot state is too large to load");
            return NULL;
        }
        if (header.stored_size != 0 &&
            !xemu_snapshots_read_vmstate(bs, stored, sizeof(header_bytes),
                                         (size_t)header.stored_size)) {
            g_free(stored);
            error_setg(errp, "Snapshot state is cut short");
            return NULL;
        }
        uint8_t *plain = NULL;
        size_t plain_len = 0;
        if (!xgrid_snapshot_decode_payload(
                header_bytes, stored, (size_t)header.stored_size, &plain,
                &plain_len, detail, sizeof(detail))) {
            g_free(stored);
            error_setg(errp, "Snapshot state is damaged: %s", detail);
            return NULL;
        }
        g_free(stored);
        QIOChannelBuffer *buffer = qio_channel_buffer_new(plain_len);
        if (plain_len != 0) {
            memcpy(buffer->data, plain, plain_len);
        }
        free(plain);
        buffer->usage = plain_len;
        buffer->offset = 0;
        QIOChannel *channel = QIO_CHANNEL(buffer);
        qio_channel_set_name(channel, "xgrid-snapshot-input");
        QEMUFile *f = qemu_file_new_input(channel);
        object_unref(OBJECT(channel));
        return f;
    }

    /* Snapshots written before the versioned container are raw streams. */
    QIOChannel *channel = QIO_CHANNEL(qio_channel_block_new(bs));
    qio_channel_set_name(channel, "xemu-snapshot-vmstate");
    QEMUFile *f = qemu_file_new_input(channel);
    object_unref(OBJECT(channel));
    return f;
}

uint64_t xemu_snapshots_vmstate_close(QEMUFile *f, int *result)
{
    QIOChannel *ioc = qemu_file_get_ioc(f);
    uint64_t stored = 0;

    if (ioc != NULL) {
        object_ref(OBJECT(ioc));
    }
    int ret = qemu_fclose(f);
    if (ioc != NULL) {
        stored = xgrid_snapshot_channel_stored_size(ioc);
        object_unref(OBJECT(ioc));
    }
    if (result != NULL) {
        *result = ret;
    }
    return stored;
}
