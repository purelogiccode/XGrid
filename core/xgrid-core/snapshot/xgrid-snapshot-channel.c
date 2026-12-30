/*
 * XGrid snapshot QIOChannel output filter.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */
#include "qemu/osdep.h"
#include "qemu/module.h"
#include "qapi/error.h"
#include "qom/object.h"
#include "xgrid-snapshot-format.h"
#include "xgrid-snapshot-channel.h"

#include <zlib.h>

#define TYPE_XGRID_SNAPSHOT_CHANNEL "xgrid-snapshot-channel"
OBJECT_DECLARE_SIMPLE_TYPE(XGridSnapshotChannel, XGRID_SNAPSHOT_CHANNEL)

struct XGridSnapshotChannel {
    QIOChannel parent;
    QIOChannel *inner;
    z_stream z;
    bool z_ready;
    bool failed;
    bool closed;
    XGridSha256 sha;
    uint64_t original_size;
    uint64_t stored_size;
    uint8_t out[64u << 10];
};

static void snapshot_channel_fail(XGridSnapshotChannel *c, Error **errp,
                                  const char *message)
{
    c->failed = true;
    if (errp != NULL) {
        error_setg(errp, "%s", message);
    }
}

static bool snapshot_channel_emit(XGridSnapshotChannel *c, const uint8_t *buf,
                                  size_t len, Error **errp)
{
    if (len == 0) {
        return true;
    }
    if (c->stored_size + len > XGRID_SNAPSHOT_MAX_STORED) {
        snapshot_channel_fail(c, errp, "snapshot payload is too large");
        return false;
    }
    Error *err = NULL;
    if (qio_channel_write_all(c->inner, buf, len, &err) < 0) {
        c->failed = true;
        if (errp != NULL) {
            error_propagate(errp, err);
        } else {
            error_free(err);
        }
        return false;
    }
    c->stored_size += len;
    return true;
}

static ssize_t snapshot_channel_writev(QIOChannel *ioc, const struct iovec *iov,
                                       size_t niov, int *fds, size_t nfds,
                                       int flags, Error **errp)
{
    XGridSnapshotChannel *c = XGRID_SNAPSHOT_CHANNEL(ioc);
    (void)fds;
    (void)nfds;
    (void)flags;
    if (c->failed || c->closed || !c->z_ready) {
        snapshot_channel_fail(c, errp, "snapshot output is closed");
        return -1;
    }
    ssize_t total = 0;
    for (size_t i = 0; i < niov; i++) {
        const uint8_t *p = iov[i].iov_base;
        size_t left = iov[i].iov_len;
        if (left != 0) {
            xgrid_sha256_update(&c->sha, p, left);
            c->original_size += left;
            if (c->original_size > XGRID_SNAPSHOT_MAX_ORIGINAL) {
                snapshot_channel_fail(c, errp, "snapshot payload is too large");
                return -1;
            }
        }
        while (left > 0) {
            const size_t take = left > (1u << 30) ? (1u << 30) : left;
            c->z.next_in = (Bytef *)(uintptr_t)p;
            c->z.avail_in = (uInt)take;
            while (c->z.avail_in > 0) {
                c->z.next_out = c->out;
                c->z.avail_out = sizeof(c->out);
                const int rc = deflate(&c->z, Z_NO_FLUSH);
                if (rc != Z_OK && rc != Z_BUF_ERROR) {
                    snapshot_channel_fail(c, errp,
                                          "snapshot compression failed");
                    return -1;
                }
                const size_t produced = sizeof(c->out) - c->z.avail_out;
                if (produced != 0 &&
                    !snapshot_channel_emit(c, c->out, produced, errp)) {
                    return -1;
                }
                if (rc == Z_BUF_ERROR && produced == 0) {
                    snapshot_channel_fail(c, errp,
                                          "snapshot compression stalled");
                    return -1;
                }
            }
            p += take;
            left -= take;
        }
        total += (ssize_t)iov[i].iov_len;
    }
    return total;
}

static ssize_t snapshot_channel_readv(QIOChannel *ioc, const struct iovec *iov,
                                      size_t niov, int **fds, size_t *nfds,
                                      int flags, Error **errp)
{
    (void)iov;
    (void)niov;
    (void)fds;
    (void)nfds;
    (void)flags;
    error_setg(errp, "snapshot output does not support reads");
    return -1;
}

static int snapshot_channel_set_blocking(QIOChannel *ioc, bool enabled,
                                         Error **errp)
{
    XGridSnapshotChannel *c = XGRID_SNAPSHOT_CHANNEL(ioc);
    return c->inner ? qio_channel_set_blocking(c->inner, enabled, errp) : 0;
}

static int snapshot_channel_close(QIOChannel *ioc, Error **errp)
{
    XGridSnapshotChannel *c = XGRID_SNAPSHOT_CHANNEL(ioc);
    if (c->closed) {
        return 0;
    }
    if (!c->failed && c->z_ready) {
        for (;;) {
            c->z.next_out = c->out;
            c->z.avail_out = sizeof(c->out);
            const int rc = deflate(&c->z, Z_FINISH);
            const size_t produced = sizeof(c->out) - c->z.avail_out;
            if (produced != 0 &&
                !snapshot_channel_emit(c, c->out, produced, errp)) {
                break;
            }
            if (rc == Z_STREAM_END) {
                break;
            }
            if (rc != Z_OK && rc != Z_BUF_ERROR) {
                snapshot_channel_fail(c, errp, "snapshot compression failed");
                break;
            }
            if (rc == Z_BUF_ERROR && produced == 0) {
                snapshot_channel_fail(c, errp, "snapshot compression stalled");
                break;
            }
        }
    }
    if (!c->failed && c->z_ready) {
        uint8_t digest[32];
        uint8_t header[XGRID_SNAPSHOT_HEADER_SIZE];
        XGridSnapshotHeader h;
        xgrid_sha256_final(&c->sha, digest);
        h.version = XGRID_SNAPSHOT_VERSION;
        h.flags = XGRID_SNAPSHOT_FLAG_ZLIB;
        h.original_size = c->original_size;
        h.stored_size = c->stored_size;
        memcpy(h.sha256, digest, sizeof(digest));
        if (!xgrid_snapshot_header_pack(&h, header)) {
            snapshot_channel_fail(c, errp, "snapshot header is invalid");
        } else {
            Error *err = NULL;
            const ssize_t wrote =
                qio_channel_pwrite(c->inner, header, sizeof(header), 0, &err);
            if (wrote != (ssize_t)sizeof(header)) {
                c->failed = true;
                if (errp != NULL) {
                    if (err != NULL) {
                        error_propagate(errp, err);
                    } else {
                        error_setg(errp, "could not write snapshot header");
                    }
                } else {
                    error_free(err);
                }
            }
        }
    }
    if (c->z_ready) {
        deflateEnd(&c->z);
        c->z_ready = false;
    }
    if (c->inner != NULL) {
        Error *err = NULL;
        if (qio_channel_close(c->inner, &err) < 0) {
            c->failed = true;
            if (errp != NULL && !*errp) {
                error_propagate(errp, err);
            } else {
                error_free(err);
            }
        }
        object_unref(OBJECT(c->inner));
        c->inner = NULL;
    }
    c->closed = true;
    return c->failed ? -1 : 0;
}

static void snapshot_channel_finalize(Object *obj)
{
    XGridSnapshotChannel *c = XGRID_SNAPSHOT_CHANNEL(obj);
    if (c->z_ready) {
        deflateEnd(&c->z);
        c->z_ready = false;
    }
    if (c->inner != NULL) {
        object_unref(OBJECT(c->inner));
        c->inner = NULL;
    }
}

static void snapshot_channel_class_init(ObjectClass *klass,
                                        const void *class_data G_GNUC_UNUSED)
{
    QIOChannelClass *ioc_klass = QIO_CHANNEL_CLASS(klass);
    ioc_klass->io_writev = snapshot_channel_writev;
    ioc_klass->io_readv = snapshot_channel_readv;
    ioc_klass->io_set_blocking = snapshot_channel_set_blocking;
    ioc_klass->io_close = snapshot_channel_close;
}

static const TypeInfo snapshot_channel_info = {
    .parent = TYPE_QIO_CHANNEL,
    .name = TYPE_XGRID_SNAPSHOT_CHANNEL,
    .instance_size = sizeof(XGridSnapshotChannel),
    .instance_finalize = snapshot_channel_finalize,
    .class_init = snapshot_channel_class_init,
};

static void snapshot_channel_register_types(void)
{
    type_register_static(&snapshot_channel_info);
}

type_init(snapshot_channel_register_types);

QIOChannel *xgrid_snapshot_output_channel_new(QIOChannel *inner, Error **errp)
{
    if (inner == NULL) {
        error_setg(errp, "missing snapshot output channel");
        return NULL;
    }
    XGridSnapshotChannel *c =
        XGRID_SNAPSHOT_CHANNEL(object_new(TYPE_XGRID_SNAPSHOT_CHANNEL));
    c->inner = QIO_CHANNEL(object_ref(inner));
    xgrid_sha256_init(&c->sha);
    memset(&c->z, 0, sizeof(c->z));
    if (deflateInit(&c->z, 3) != Z_OK) {
        error_setg(errp, "snapshot compression initialisation failed");
        object_unref(OBJECT(c));
        return NULL;
    }
    c->z_ready = true;
    uint8_t placeholder[XGRID_SNAPSHOT_HEADER_SIZE] = { 0 };
    Error *err = NULL;
    if (qio_channel_write_all(c->inner, placeholder, sizeof(placeholder),
                              &err) < 0) {
        error_propagate(errp, err);
        object_unref(OBJECT(c));
        return NULL;
    }
    qio_channel_set_name(QIO_CHANNEL(c), "xgrid-snapshot-output");
    return QIO_CHANNEL(c);
}

uint64_t xgrid_snapshot_channel_stored_size(QIOChannel *ioc)
{
    if (ioc == NULL ||
        !object_dynamic_cast(OBJECT(ioc), TYPE_XGRID_SNAPSHOT_CHANNEL)) {
        return 0;
    }
    const XGridSnapshotChannel *c = XGRID_SNAPSHOT_CHANNEL(ioc);
    if (!c->closed || c->failed) {
        return 0;
    }
    return XGRID_SNAPSHOT_HEADER_SIZE + c->stored_size;
}
