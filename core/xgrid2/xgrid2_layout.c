/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - data folder layout.
 */
#include "xgrid2_layout.h"

#include <errno.h>
#include <stdio.h>
#include <string.h>

#ifdef _WIN32
#include <direct.h>
#include <sys/stat.h>
#else
#include <sys/stat.h>
#include <sys/types.h>
#endif

static void layout_error(char *error, size_t error_size, const char *message)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", message);
    }
}

static bool join_path(char *out, size_t n, const char *base, const char *leaf,
                      char *error, size_t error_size)
{
    const size_t len = strlen(base);
    const bool sep = len > 0 && (base[len - 1] == '/' || base[len - 1] == '\\');
    const int written = snprintf(out, n, "%s%s%s", base, sep ? "" : "/", leaf);
    if (written < 0 || (size_t)written >= n) {
        layout_error(error, error_size, "the Core2 data folder path is too long");
        return false;
    }
    return true;
}

static bool copy_path(char *out, size_t n, const char *path,
                      char *error, size_t error_size)
{
    const int written = snprintf(out, n, "%s", path);
    if (written < 0 || (size_t)written >= n) {
        layout_error(error, error_size, "the Core2 data folder path is too long");
        return false;
    }
    return true;
}

static bool ensure_dir(const char *path, char *error, size_t error_size)
{
#ifdef _WIN32
    if (_mkdir(path) == 0) {
        return true;
    }
#else
    if (mkdir(path, 0775) == 0) {
        return true;
    }
#endif
    struct stat st;
    if (stat(path, &st) == 0 && S_ISDIR(st.st_mode)) {
        return true;
    }
    const int saved = errno;
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "could not create folder %s: %s", path,
                 strerror(saved));
    }
    return false;
}

bool xgrid2_layout_mkdir_p(const char *path, char *error, size_t error_size)
{
    if (path == NULL || path[0] == '\0') {
        layout_error(error, error_size, "empty folder path");
        return false;
    }
    char tmp[XGRID2_LAYOUT_PATH + 256];
    if (!copy_path(tmp, sizeof(tmp), path, error, error_size)) {
        return false;
    }
    size_t len = strlen(tmp);
    while (len > 1 && (tmp[len - 1] == '/' || tmp[len - 1] == '\\')) {
        tmp[--len] = '\0';
    }
    char *p = tmp + 1;
#ifdef _WIN32
    if ((tmp[0] == '\\' || tmp[0] == '/') &&
        (tmp[1] == '\\' || tmp[1] == '/')) {
        /* UNC path: skip the \\server\share root before creating folders. */
        char *root_end = tmp + 2;
        while (*root_end != '\0' && *root_end != '/' && *root_end != '\\') {
            root_end++;
        }
        if (*root_end != '\0') {
            root_end++;
        }
        while (*root_end != '\0' && *root_end != '/' && *root_end != '\\') {
            root_end++;
        }
        if (*root_end != '\0') {
            root_end++;
        }
        p = root_end;
    } else if (tmp[1] == ':') {
        p = tmp + 2;
    }
#endif
    for (; *p != '\0'; p++) {
        if (*p != '/' && *p != '\\') {
            continue;
        }
        const char saved = *p;
        *p = '\0';
        const bool drive_only = tmp[1] == ':' && tmp[2] == '\0';
        if (tmp[0] != '\0' && !drive_only) {
            if (!ensure_dir(tmp, error, error_size)) {
                return false;
            }
        }
        *p = saved;
    }
    if (!(tmp[1] == ':' && tmp[2] == '\0')) {
        if (!ensure_dir(tmp, error, error_size)) {
            return false;
        }
    }
    return true;
}

int xgrid2_layout_prepare(const char *data_dir, const char *screenshot_dir,
                          const char *state_dir, Xgrid2Layout *out,
                          char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (out == NULL) {
        layout_error(error, error_size, "no Core2 data layout output");
        return -1;
    }
    memset(out, 0, sizeof(*out));
    if (data_dir == NULL || data_dir[0] == '\0') {
        layout_error(error, error_size, "no Core2 data folder was given");
        return -1;
    }

    if (!copy_path(out->data_dir, sizeof(out->data_dir), data_dir,
                   error, error_size)) {
        return -1;
    }
    size_t data_len = strlen(out->data_dir);
    if (data_len > 0 && out->data_dir[data_len - 1] != '/' &&
        out->data_dir[data_len - 1] != '\\') {
        if (data_len + 1 >= sizeof(out->data_dir)) {
            layout_error(error, error_size, "the Core2 data folder path is too long");
            return -1;
        }
        out->data_dir[data_len] = '/';
        out->data_dir[data_len + 1] = '\0';
    }

    if (screenshot_dir != NULL && screenshot_dir[0] != '\0') {
        if (!copy_path(out->screenshot_dir, sizeof(out->screenshot_dir),
                       screenshot_dir, error, error_size)) {
            return -1;
        }
    } else if (!join_path(out->screenshot_dir, sizeof(out->screenshot_dir),
                          out->data_dir, "screenshots", error, error_size)) {
        return -1;
    }
    if (state_dir != NULL && state_dir[0] != '\0') {
        if (!copy_path(out->state_dir, sizeof(out->state_dir), state_dir,
                       error, error_size)) {
            return -1;
        }
    } else if (!join_path(out->state_dir, sizeof(out->state_dir),
                          out->data_dir, "savestates", error, error_size)) {
        return -1;
    }
    if (!join_path(out->mu_dir, sizeof(out->mu_dir), out->data_dir, "mu",
                   error, error_size) ||
        !join_path(out->hdd_dir, sizeof(out->hdd_dir), out->data_dir, "hdd",
                   error, error_size) ||
        !join_path(out->hle_dir, sizeof(out->hle_dir), out->data_dir, "hle",
                   error, error_size) ||
        !join_path(out->shaders_dir, sizeof(out->shaders_dir), out->data_dir,
                   "shaders", error, error_size)) {
        return -1;
    }

    if (!xgrid2_layout_mkdir_p(out->data_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->screenshot_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->state_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->mu_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->hdd_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->hle_dir, error, error_size) ||
        !xgrid2_layout_mkdir_p(out->shaders_dir, error, error_size)) {
        return -1;
    }
    for (int i = 0; i <= 2; i++) {
        char partition[XGRID2_LAYOUT_PATH];
        char leaf[32];
        snprintf(leaf, sizeof(leaf), "Partition%d", i);
        if (!join_path(partition, sizeof(partition), out->hdd_dir, leaf,
                       error, error_size) ||
            !xgrid2_layout_mkdir_p(partition, error, error_size)) {
            return -1;
        }
    }
    return 0;
}
