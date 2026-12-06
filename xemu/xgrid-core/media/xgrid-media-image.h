/*
 * XGrid direct media readers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A media probe or browse does not need the guest's block graph. ISO/XISO and
 * loose XBE files are plain reads; CHD, CCI and ZArchive expose the same
 * decoders their block drivers use. Every image owns its file handle and
 * cursor, so the whole parser can run on the media worker without touching the
 * main loop.
 */

#ifndef XGRID_MEDIA_IMAGE_H
#define XGRID_MEDIA_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "xgrid-media.h"

/** Returns true when @p path can be read without the block layer. */
bool xgrid_media_image_supported(const char *path);

/** Probes a supported image directly on the calling thread. */
bool xgrid_media_image_probe(const char *path, XGridMediaInfo *info,
                             char *error, size_t error_size);

/** Browses a supported image directly on the calling thread. */
bool xgrid_media_image_browse(const char *path, const int32_t *indices,
                              uint32_t depth, XGridMediaEntryFn visit,
                              void *visitor_opaque, XGridMediaListing *listing,
                              char *error, size_t error_size);

/** Probes a loose executable without opening a container. */
bool xgrid_media_probe_xbe_path(const char *path, XGridMediaInfo *info,
                                char *error, size_t error_size);

#endif /* XGRID_MEDIA_IMAGE_H */
