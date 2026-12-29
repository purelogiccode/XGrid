/*
 * XGrid synthesized XDVDFS volume builder.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Builds the volume descriptor, directory tables and sector layout for a game
 * supplied as a file tree. The ZArchive file-tree reader and the folder-backed
 * block driver both use this layout, and the media browser reads the same
 * synthesized stream. File contents stay in their source; reads are mapped onto
 * the source through the callback passed to xgrid_xdvdfs_tree_read().
 */

#ifndef XGRID_XDVDFS_IMAGE_H
#define XGRID_XDVDFS_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "qapi/error.h"

typedef struct XGridXdvdfsTree XGridXdvdfsTree;
typedef struct XGridXdvdfsNode XGridXdvdfsNode;

/**
 * Creates a tree whose root is an empty directory.
 *
 * @p prefix labels error messages (for example "xgridfolder").
 */
XGridXdvdfsTree *xgrid_xdvdfs_tree_new(const char *prefix);

/** Releases the tree and its directory tables. Safe on NULL. */
void xgrid_xdvdfs_tree_free(XGridXdvdfsTree *tree);

/** Returns the root directory node. */
XGridXdvdfsNode *xgrid_xdvdfs_tree_root(XGridXdvdfsTree *tree);

/**
 * Adds a directory or file under @p parent.
 *
 * @p name is copied and checked against the XDVDFS name rules. @p source is
 * caller data returned to the file-read callback; the tree never frees it.
 * @p file_size is ignored for directories.
 */
XGridXdvdfsNode *xgrid_xdvdfs_tree_add(XGridXdvdfsTree *tree,
                                       XGridXdvdfsNode *parent,
                                       const char *name, bool is_dir,
                                       uint32_t file_size, void *source,
                                       Error **errp);

/**
 * Sorts each directory, builds the balanced directory tables and assigns
 * sectors. Must be called after the last child is added and before reading.
 */
bool xgrid_xdvdfs_tree_build(XGridXdvdfsTree *tree, Error **errp);

/** Returns the synthesized volume length in bytes, or 0 before a build. */
uint64_t xgrid_xdvdfs_tree_size(const XGridXdvdfsTree *tree);

/**
 * Reads file contents for one synthesized file extent.
 *
 * @p source is the source pointer passed to xgrid_xdvdfs_tree_add().
 * @return 0 on success or a negative errno.
 */
typedef int (*XGridXdvdfsReadFileFn)(void *opaque, void *source,
                                     uint64_t offset, uint8_t *out,
                                     uint32_t length);

/** Reads synthesized volume bytes; returns 0 or a negative errno. */
int xgrid_xdvdfs_tree_read(XGridXdvdfsTree *tree, uint64_t offset, void *buffer,
                           size_t bytes, XGridXdvdfsReadFileFn read_file,
                           void *opaque);

#endif /* XGRID_XDVDFS_IMAGE_H */
