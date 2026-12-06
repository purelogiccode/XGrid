/*
 * XGrid media path helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The public media API takes a read callback. This header is the internal
 * bridge from a path to the direct image readers and the loose-XBE parser.
 */

#ifndef XGRID_MEDIA_PATH_H
#define XGRID_MEDIA_PATH_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "xgrid-media.h"

/** Returns the container format named by @p path's extension. */
uint32_t xgrid_media_format_from_path(const char *path);

/** Probes a loose XBE file without a block graph. */
bool xgrid_media_probe_xbe_path(const char *path, XGridMediaInfo *info,
                                char *error, size_t error_size);

#endif /* XGRID_MEDIA_PATH_H */
