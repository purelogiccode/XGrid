/*
 * XGrid extracted game folder as an XDVDFS disc.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * An extracted Xbox game is a folder holding default.xbe and the files beside
 * it. The folder is exposed as the XDVDFS volume those files would make: the
 * directory tables are synthesized in memory and each file's sectors are read
 * from the host file on demand. Nothing is copied or converted.
 */

#ifndef XGRID_FOLDER_IMAGE_H
#define XGRID_FOLDER_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "qapi/error.h"

typedef struct XGridFolderImage XGridFolderImage;

/**
 * Resolves @p path to a game folder's default.xbe.
 *
 * Accepts either a directory containing default.xbe (case-insensitively) or a
 * default.xbe file. When @p out is not NULL the matching executable path is
 * copied into it.
 */
bool xgrid_folder_resolve_default_xbe(const char *path, char *out,
                                      size_t out_size);

/** Opens a folder game image. @p path may be the folder or default.xbe. */
XGridFolderImage *xgrid_folder_image_open(const char *path, Error **errp);

/** Reads logical image bytes; returns 0 or a negative errno. */
int xgrid_folder_image_read(XGridFolderImage *image, uint64_t offset,
                            void *buffer, size_t bytes);

/** Returns the synthesized guest image length in bytes. */
uint64_t xgrid_folder_image_size(const XGridFolderImage *image);

/** Releases an image. Safe on NULL. */
void xgrid_folder_image_close(XGridFolderImage *image);

#endif /* XGRID_FOLDER_IMAGE_H */
