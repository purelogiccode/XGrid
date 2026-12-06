/*
 * XGrid ZArchive reader.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The block driver and the media worker share one decoder. The reader owns its
 * file handle and is not tied to an AioContext.
 */

#ifndef XGRID_ZAR_IMAGE_H
#define XGRID_ZAR_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "qapi/error.h"

typedef struct XGridZarImage XGridZarImage;

/** Opens @p path and maps its XDVDFS game partition. */
XGridZarImage *xgrid_zar_image_open(const char *path, Error **errp);

/** Reads logical image bytes; returns 0 or a negative errno. */
int xgrid_zar_image_read(XGridZarImage *image, uint64_t offset, void *buffer,
                         size_t bytes);

/** Returns the mapped guest image length in bytes. */
uint64_t xgrid_zar_image_size(const XGridZarImage *image);

/** Releases an image. Safe on NULL. */
void xgrid_zar_image_close(XGridZarImage *image);

#endif /* XGRID_ZAR_IMAGE_H */
