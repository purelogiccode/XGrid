/*
 * XGrid snapshot QIOChannel output filter.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */
#ifndef XGRID_SNAPSHOT_CHANNEL_H
#define XGRID_SNAPSHOT_CHANNEL_H

#include "io/channel.h"
#include "qapi/error.h"

/*
 * Wraps @inner and writes a versioned XGrid snapshot container: a 64-byte
 * header (filled in when the channel closes) followed by a zlib compressed
 * stream with the SHA-256 of the uncompressed bytes. Takes a reference to
 * @inner and releases it on close.
 */
QIOChannel *xgrid_snapshot_output_channel_new(QIOChannel *inner, Error **errp);

/*
 * Bytes stored in the container (header plus compressed payload) once @ioc
 * has been closed successfully; 0 for another channel type, before close or
 * after a failed write.
 */
uint64_t xgrid_snapshot_channel_stored_size(QIOChannel *ioc);

#endif /* XGRID_SNAPSHOT_CHANNEL_H */
