/*
 * XGrid extracted game folder reader.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Scans the folder into the shared XDVDFS synthesizer and serves file sectors
 * from the host files. A small descriptor cache keeps open file handles
 * bounded, matching the block layer's read-mostly use.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include <glib/gstdio.h>
#include "xgrid-folder-image.h"
#include "xgrid-xdvdfs-image.h"

#define XGRID_FOLDER_MAX_DEPTH 64u
#define XGRID_FOLDER_CACHE 8u

struct XGridFolderImage {
    XGridXdvdfsTree *tree;
    GPtrArray *paths;
    GMutex lock;
    FILE *cache_file[XGRID_FOLDER_CACHE];
    const char *cache_path[XGRID_FOLDER_CACHE];
    unsigned next_slot;
};

static const char *folder_basename(const char *path)
{
    const char *slash = strrchr(path, '/');
    const char *backslash = strrchr(path, '\\');
    const char *separator = slash > backslash ? slash : backslash;

    return separator != NULL ? separator + 1 : path;
}

static bool copy_path(const char *source, char *out, size_t out_size)
{
    if (out == NULL) {
        return true;
    }
    if (out_size == 0 || strlen(source) >= out_size) {
        return false;
    }
    memcpy(out, source, strlen(source) + 1);
    return true;
}

bool xgrid_folder_resolve_default_xbe(const char *path, char *out,
                                      size_t out_size)
{
    GStatBuf st;

    if (path == NULL || path[0] == '\0' || g_stat(path, &st) != 0) {
        return false;
    }

    if (S_ISDIR(st.st_mode)) {
        GError *error = NULL;
        GDir *directory = g_dir_open(path, 0, &error);
        const char *name;
        bool found = false;

        if (directory == NULL) {
            g_clear_error(&error);
            return false;
        }

        while (!found && (name = g_dir_read_name(directory)) != NULL) {
            if (g_ascii_strcasecmp(name, "default.xbe") != 0) {
                continue;
            }

            char *candidate = g_build_filename(path, name, NULL);
            GStatBuf child;

            if (!g_file_test(candidate, G_FILE_TEST_IS_SYMLINK) &&
                g_stat(candidate, &child) == 0 && S_ISREG(child.st_mode) &&
                copy_path(candidate, out, out_size)) {
                found = true;
            }
            g_free(candidate);
        }

        g_dir_close(directory);
        return found;
    }

    if (!S_ISREG(st.st_mode) ||
        g_ascii_strcasecmp(folder_basename(path), "default.xbe") != 0 ||
        g_file_test(path, G_FILE_TEST_IS_SYMLINK)) {
        return false;
    }

    return copy_path(path, out, out_size);
}

static bool folder_scan(XGridFolderImage *image, XGridXdvdfsNode *parent,
                        const char *host_dir, unsigned depth, Error **errp)
{
    GError *error = NULL;
    GDir *directory;
    const char *name;
    bool ok = true;

    if (depth > XGRID_FOLDER_MAX_DEPTH) {
        error_setg(errp, "xgridfolder: directory tree is too deep");
        return false;
    }

    directory = g_dir_open(host_dir, 0, &error);
    if (directory == NULL) {
        error_setg(errp, "xgridfolder: cannot read folder '%s': %s", host_dir,
                   error != NULL ? error->message : "open failed");
        g_clear_error(&error);
        return false;
    }

    while (ok && (name = g_dir_read_name(directory)) != NULL) {
        if (strcmp(name, ".") == 0 || strcmp(name, "..") == 0) {
            continue;
        }

        char *host_path = g_build_filename(host_dir, name, NULL);
        GStatBuf st;

        if (g_file_test(host_path, G_FILE_TEST_IS_SYMLINK) ||
            g_stat(host_path, &st) != 0) {
            g_free(host_path);
            continue;
        }

        if (S_ISDIR(st.st_mode)) {
            XGridXdvdfsNode *child = xgrid_xdvdfs_tree_add(
                image->tree, parent, name, true, 0, NULL, errp);
            if (child == NULL ||
                !folder_scan(image, child, host_path, depth + 1, errp)) {
                ok = false;
            }
        } else if (S_ISREG(st.st_mode)) {
            if (st.st_size < 0 || (uint64_t)st.st_size > UINT32_MAX) {
                error_setg(errp,
                           "xgridfolder: '%s' exceeds the 4 GiB XDVDFS file "
                           "limit",
                           name);
                ok = false;
            } else {
                char *stored = g_strdup(host_path);
                XGridXdvdfsNode *child;

                g_ptr_array_add(image->paths, stored);
                child =
                    xgrid_xdvdfs_tree_add(image->tree, parent, name, false,
                                          (uint32_t)st.st_size, stored, errp);
                if (child == NULL) {
                    ok = false;
                }
            }
        }

        g_free(host_path);
    }

    g_dir_close(directory);
    return ok;
}

XGridFolderImage *xgrid_folder_image_open(const char *path, Error **errp)
{
    XGridFolderImage *image;
    char *xbe_path = NULL;
    char executable[4096];
    char *folder = NULL;

    if (!xgrid_folder_resolve_default_xbe(path, executable,
                                          sizeof(executable))) {
        error_setg(errp,
                   "xgridfolder: '%s' is not a game folder with default.xbe",
                   path != NULL ? path : "");
        return NULL;
    }
    xbe_path = g_strdup(executable);
    folder = g_path_get_dirname(xbe_path);
    if (folder == NULL || folder[0] == '\0') {
        error_setg(errp, "xgridfolder: cannot find the folder of '%s'",
                   xbe_path);
        g_free(folder);
        g_free(xbe_path);
        return NULL;
    }

    image = g_new0(XGridFolderImage, 1);
    image->paths = g_ptr_array_new_with_free_func(g_free);
    g_mutex_init(&image->lock);
    image->tree = xgrid_xdvdfs_tree_new("xgridfolder");

    bool ok = folder_scan(image, xgrid_xdvdfs_tree_root(image->tree), folder, 0,
                          errp) &&
              xgrid_xdvdfs_tree_build(image->tree, errp);
    g_free(folder);
    g_free(xbe_path);
    if (!ok) {
        xgrid_folder_image_close(image);
        return NULL;
    }

    return image;
}

static int folder_read_file(void *opaque, void *source, uint64_t offset,
                            uint8_t *out, uint32_t length)
{
    XGridFolderImage *image = opaque;
    const char *path = source;
    FILE *file = NULL;

    g_mutex_lock(&image->lock);
    for (unsigned i = 0; i < XGRID_FOLDER_CACHE; i++) {
        if (image->cache_file[i] != NULL && image->cache_path[i] == path) {
            file = image->cache_file[i];
            break;
        }
    }

    if (file == NULL) {
        unsigned slot = image->next_slot++ % XGRID_FOLDER_CACHE;
        if (image->cache_file[slot] != NULL) {
            fclose(image->cache_file[slot]);
        }
        file = qemu_fopen(path, "rb");
        image->cache_file[slot] = file;
        image->cache_path[slot] = file != NULL ? path : NULL;
        if (file == NULL) {
            g_mutex_unlock(&image->lock);
            return -EIO;
        }
    }

    if (fseeko(file, (off_t)offset, SEEK_SET) != 0 ||
        fread(out, 1, length, file) != length) {
        g_mutex_unlock(&image->lock);
        return -EIO;
    }

    g_mutex_unlock(&image->lock);
    return 0;
}

int xgrid_folder_image_read(XGridFolderImage *image, uint64_t offset,
                            void *buffer, size_t bytes)
{
    uint64_t size;

    if (image == NULL || (buffer == NULL && bytes != 0)) {
        return -EINVAL;
    }

    size = xgrid_folder_image_size(image);
    if (offset > size || bytes > size - offset) {
        return -EINVAL;
    }

    return xgrid_xdvdfs_tree_read(image->tree, offset, buffer, bytes,
                                  folder_read_file, image);
}

uint64_t xgrid_folder_image_size(const XGridFolderImage *image)
{
    return image != NULL ? xgrid_xdvdfs_tree_size(image->tree) : 0;
}

void xgrid_folder_image_close(XGridFolderImage *image)
{
    if (image == NULL) {
        return;
    }

    for (unsigned i = 0; i < XGRID_FOLDER_CACHE; i++) {
        if (image->cache_file[i] != NULL) {
            fclose(image->cache_file[i]);
        }
    }
    xgrid_xdvdfs_tree_free(image->tree);
    g_ptr_array_free(image->paths, TRUE);
    g_mutex_clear(&image->lock);
    g_free(image);
}
