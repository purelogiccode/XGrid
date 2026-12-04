/*
 * XGrid media probe cache.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qapi/error.h"

#include <glib/gstdio.h>

#include "xgrid-media-cache.h"

#define XGRID_MEDIA_CACHE_HEADER_BYTES (64u * 1024u)
#define XGRID_MEDIA_CACHE_MAX_RESULT (1024u * 1024u)

static char *media_header_hash(const char *path)
{
    Error *error = NULL;
    int fd = qemu_open(path, O_RDONLY | O_BINARY, &error);
    GChecksum *checksum;
    unsigned char buffer[8192];
    size_t total = 0;
    char *result;

    if (fd < 0) {
        error_free(error);
        return NULL;
    }

    checksum = g_checksum_new(G_CHECKSUM_SHA256);
    while (total < XGRID_MEDIA_CACHE_HEADER_BYTES) {
        size_t want = MIN(sizeof(buffer),
                          XGRID_MEDIA_CACHE_HEADER_BYTES - total);
        ssize_t received = read(fd, buffer, want);

        if (received < 0) {
            g_checksum_free(checksum);
            qemu_close(fd);
            return NULL;
        }
        if (received == 0) {
            break;
        }

        g_checksum_update(checksum, buffer, (gsize)received);
        total += (size_t)received;
    }

    result = g_strdup(g_checksum_get_string(checksum));
    g_checksum_free(checksum);
    qemu_close(fd);
    return result;
}

static char *media_cache_key(const char *path)
{
    GStatBuf statbuf;
    char *header;
    char *material;
    char *key;

    if (path == NULL || path[0] == '\0' ||
        g_stat(path, &statbuf) != 0) {
        return NULL;
    }

    header = media_header_hash(path);
    if (header == NULL) {
        return NULL;
    }

    material = g_strdup_printf(
        "xgrid-media-cache-v1\n%" G_GINT64_FORMAT "\n%" G_GINT64_FORMAT
        "\n%s\n",
        (gint64)statbuf.st_size, (gint64)statbuf.st_mtime, header);
    g_free(header);

    key = g_compute_checksum_for_string(G_CHECKSUM_SHA256, material, -1);
    g_free(material);
    return key;
}

static char *media_cache_path(const char *directory, const char *key)
{
    char *name = g_strconcat(key, ".json", NULL);
    char *path = g_build_filename(directory, name, NULL);

    g_free(name);
    return path;
}

char *xgrid_media_cache_default_directory(void)
{
    const char *base = g_get_user_cache_dir();

    if (base == NULL || base[0] == '\0') {
        base = g_get_tmp_dir();
    }
    return g_build_filename(base, "xgrid", "media", NULL);
}

char *xgrid_media_cache_lookup(const char *directory, const char *path)
{
    GStatBuf statbuf;
    char *key;
    char *cache_path;
    char *contents = NULL;
    gsize length = 0;

    if (directory == NULL || directory[0] == '\0') {
        return NULL;
    }

    key = media_cache_key(path);
    if (key == NULL) {
        return NULL;
    }

    cache_path = media_cache_path(directory, key);
    g_free(key);

    if (g_stat(cache_path, &statbuf) != 0 || statbuf.st_size <= 1 ||
        statbuf.st_size > XGRID_MEDIA_CACHE_MAX_RESULT) {
        g_free(cache_path);
        return NULL;
    }

    if (!g_file_get_contents(cache_path, &contents, &length, NULL) ||
        length < 2 || contents[0] != '{') {
        g_free(contents);
        g_free(cache_path);
        return NULL;
    }

    g_free(cache_path);
    return contents;
}

bool xgrid_media_cache_store(const char *directory, const char *path,
                             const char *json)
{
    char *key;
    char *cache_path;
    bool stored;

    if (directory == NULL || directory[0] == '\0' || json == NULL ||
        json[0] != '{' || strlen(json) > XGRID_MEDIA_CACHE_MAX_RESULT) {
        return false;
    }

    key = media_cache_key(path);
    if (key == NULL) {
        return false;
    }

    if (g_mkdir_with_parents(directory, 0700) != 0) {
        g_free(key);
        return false;
    }

    cache_path = media_cache_path(directory, key);
    g_free(key);

    stored = g_file_set_contents(cache_path, json, -1, NULL);
    g_free(cache_path);
    return stored;
}
