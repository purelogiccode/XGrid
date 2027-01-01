/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - save-state file
 * naming and listing helpers for the host's SNAPSHOT commands.
 */
#include "xgrid2_state.h"

#include <ctype.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <dirent.h>
#endif

#define XGRID2_SNAPSHOT_SUFFIX ".hxs"

int xgrid2_snapshot_name_valid(const char *name)
{
    if (name == NULL || name[0] == '\0') {
        return 0;
    }
    const size_t length = strlen(name);
    if (length > 255 || name[0] == '.' || name[0] == '-') {
        return 0;
    }
    if (strstr(name, "..") != NULL) {
        return 0;
    }
    for (size_t i = 0; i < length; i++) {
        const unsigned char c = (unsigned char)name[i];
        if (!(isalnum(c) || c == '.' || c == '_' || c == '-')) {
            return 0;
        }
    }
    return 1;
}

int xgrid2_snapshot_build_path(const char *dir, const char *name,
                               char *out, size_t out_size)
{
    if (dir == NULL || dir[0] == '\0' || out == NULL || out_size == 0 ||
        !xgrid2_snapshot_name_valid(name)) {
        return -1;
    }
    const size_t dlen = strlen(dir);
    const char last = dir[dlen - 1];
    const char *sep = (last == '/' || last == '\\') ? "" : "/";
    const int written = snprintf(out, out_size, "%s%s%s%s", dir, sep, name,
                                 XGRID2_SNAPSHOT_SUFFIX);
    return written > 0 && (size_t)written < out_size ? 0 : -1;
}

static int has_snapshot_suffix(const char *name)
{
    const size_t n = strlen(name);
    const size_t suffix = strlen(XGRID2_SNAPSHOT_SUFFIX);
    if (n <= suffix) {
        return 0;
    }
    const char *tail = name + n - suffix;
    for (size_t i = 0; i < suffix; i++) {
        if (tolower((unsigned char)tail[i]) !=
            tolower((unsigned char)XGRID2_SNAPSHOT_SUFFIX[i])) {
            return 0;
        }
    }
    return 1;
}

static int file_size(const char *path, long long *size_out)
{
    struct stat st;
    if (stat(path, &st) != 0) {
        return -1;
    }
#ifndef _WIN32
    if (!S_ISREG(st.st_mode)) {
        return -1;
    }
#endif
    *size_out = (long long)st.st_size;
    return 0;
}

static int add_entry(Xgrid2Snapshot **items, size_t *count, const char *dir,
                     const char *file_name)
{
    if (!has_snapshot_suffix(file_name)) {
        return 0;
    }
    const size_t n = strlen(file_name) - strlen(XGRID2_SNAPSHOT_SUFFIX);
    if (n == 0 || n > 255) {
        return 0;
    }
    char *name = malloc(n + 1u);
    if (name == NULL) {
        return -1;
    }
    memcpy(name, file_name, n);
    name[n] = '\0';
    if (!xgrid2_snapshot_name_valid(name)) {
        free(name);
        return 0;
    }

    char *path = malloc(strlen(dir) + n + 16u);
    if (path == NULL) {
        free(name);
        return -1;
    }
    if (xgrid2_snapshot_build_path(dir, name, path, strlen(dir) + n + 16u) != 0) {
        free(path);
        free(name);
        return 0;
    }
    long long size = 0;
    const int have_size = file_size(path, &size) == 0;
    free(path);
    if (!have_size) {
        free(name);
        return 0;
    }

    Xgrid2Snapshot *grown = realloc(*items, (*count + 1u) * sizeof(**items));
    if (grown == NULL) {
        free(name);
        return -1;
    }
    *items = grown;
    (*items)[*count].name = name;
    (*items)[*count].size = size;
    (*count)++;
    return 0;
}

static int compare_entries(const void *left, const void *right)
{
    const Xgrid2Snapshot *a = left;
    const Xgrid2Snapshot *b = right;
    return strcmp(a->name, b->name);
}

int xgrid2_snapshot_list(const char *dir, Xgrid2Snapshot **items_out,
                         size_t *count_out)
{
    if (items_out == NULL || count_out == NULL) {
        return -1;
    }
    *items_out = NULL;
    *count_out = 0;
    if (dir == NULL || dir[0] == '\0') {
        return 0;
    }

    Xgrid2Snapshot *items = NULL;
    size_t count = 0;

#ifdef _WIN32
    const size_t dlen = strlen(dir);
    const char last = dir[dlen - 1];
    const char *sep = (last == '/' || last == '\\') ? "" : "/";
    const size_t pattern_size = dlen + strlen(sep) + 16u;
    char *pattern = malloc(pattern_size);
    if (pattern == NULL) {
        return -1;
    }
    snprintf(pattern, pattern_size, "%s%s*.hxs", dir, sep);
    WIN32_FIND_DATAA data;
    HANDLE handle = FindFirstFileA(pattern, &data);
    free(pattern);
    if (handle == INVALID_HANDLE_VALUE) {
        return 0;
    }
    do {
        if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 &&
            add_entry(&items, &count, dir, data.cFileName) != 0) {
            FindClose(handle);
            xgrid2_snapshot_list_free(items, count);
            return -1;
        }
    } while (FindNextFileA(handle, &data));
    FindClose(handle);
#else
    DIR *handle = opendir(dir);
    if (handle == NULL) {
        return 0;
    }
    struct dirent *entry;
    while ((entry = readdir(handle)) != NULL) {
        if (add_entry(&items, &count, dir, entry->d_name) != 0) {
            closedir(handle);
            xgrid2_snapshot_list_free(items, count);
            return -1;
        }
    }
    closedir(handle);
#endif

    if (count > 1) {
        qsort(items, count, sizeof(*items), compare_entries);
    }
    *items_out = items;
    *count_out = count;
    return 0;
}

void xgrid2_snapshot_list_free(Xgrid2Snapshot *items, size_t count)
{
    if (items == NULL) {
        return;
    }
    for (size_t i = 0; i < count; i++) {
        free(items[i].name);
    }
    free(items);
}
