/*
 * XGrid modded disc image view.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Wraps an XDVDFS game-partition stream, applies user-supplied IPS/JMP patches
 * and mod.txt/files replacements, and presents the resulting volume without
 * writing to the image. Reads of untouched base files map directly to their
 * original sectors.
 */

#ifndef XGRID_MOD_IMAGE_H
#define XGRID_MOD_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "qapi/error.h"

typedef struct XGridModImage XGridModImage;

/** Reads exactly @p size bytes at game-partition offset @p offset. */
typedef bool (*XGridModBaseReadFn)(void *opaque, uint64_t offset, void *buffer,
                                   size_t size);

/**
 * Opens a modded view when the configured mods folder has data for this disc.
 *
 * Returns true with *out set to NULL when no mod applies. Returns false and
 * sets @p errp when an overlay was needed but could not be built. @p mods_root
 * may be NULL to read XGRID_MODS_DIR.
 */
bool xgrid_mod_image_open(XGridModBaseReadFn base_read, void *base_opaque,
                          uint64_t base_size, const char *mods_root,
                          XGridModImage **out, Error **errp);

void xgrid_mod_image_close(XGridModImage *image);

int xgrid_mod_image_read(XGridModImage *image, uint64_t offset, void *buffer,
                         size_t bytes);

uint64_t xgrid_mod_image_size(const XGridModImage *image);

#endif /* XGRID_MOD_IMAGE_H */
