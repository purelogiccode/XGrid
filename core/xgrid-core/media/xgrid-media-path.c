/*
 * XGrid media path entry points.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The probe and browser open a private reader for the container, so they can
 * run on the media worker without the guest block graph or the core main loop.
 * ISO/XISO images stay raw so the parser can report the retail XGD lead-in;
 * CHD, CCI, ZArchive and folder readers map the game partition to LBA 0.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"

#include "../block/xgrid-folder-image.h"
#include "xgrid-media-path.h"
#include "xgrid-media-image.h"

static uint32_t xgrid_media_read_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static bool xgrid_media_extension_is(const char *path, const char *extension)
{
    size_t path_length = strlen(path);
    size_t extension_length = strlen(extension);

    return path_length > extension_length &&
           g_ascii_strcasecmp(path + path_length - extension_length,
                              extension) == 0;
}

uint32_t xgrid_media_format_from_path(const char *path)
{
    if (path != NULL && xgrid_folder_resolve_default_xbe(path, NULL, 0)) {
        return XGRID_MEDIA_FORMAT_FOLDER;
    }
    if (path == NULL) {
        return XGRID_MEDIA_FORMAT_RAW;
    }
    if (xgrid_media_extension_is(path, ".xbe")) {
        return XGRID_MEDIA_FORMAT_XBE;
    }
    if (xgrid_media_extension_is(path, ".xiso")) {
        return XGRID_MEDIA_FORMAT_XISO;
    }
    if (xgrid_media_extension_is(path, ".iso")) {
        return XGRID_MEDIA_FORMAT_ISO;
    }
    if (xgrid_media_extension_is(path, ".chd")) {
        return XGRID_MEDIA_FORMAT_CHD;
    }
    if (xgrid_media_extension_is(path, ".cci")) {
        return XGRID_MEDIA_FORMAT_CCI;
    }
    if (xgrid_media_extension_is(path, ".zar")) {
        return XGRID_MEDIA_FORMAT_ZAR;
    }

    return XGRID_MEDIA_FORMAT_RAW;
}

static bool xgrid_media_probe_xbe_file(const char *path, XGridMediaInfo *info,
                                       char *error, size_t error_size)
{
    Error *local_error = NULL;
    uint8_t header[XGRID_MEDIA_XBE_MIN_HEADERS];
    uint8_t *headers = NULL;
    uint32_t headers_size;
    int64_t size;
    int fd;
    bool ok = false;
    char discard[1];

    if (error == NULL) {
        error = discard;
        error_size = 0;
    }

    fd = qemu_open(path, O_RDONLY | O_BINARY, &local_error);
    if (fd < 0) {
        snprintf(error, error_size, "%s",
                 local_error != NULL ? error_get_pretty(local_error) :
                                       "cannot open the executable");
        error_free(local_error);
        return false;
    }

    size = (int64_t)lseek(fd, 0, SEEK_END);
    if (size < 0 || lseek(fd, 0, SEEK_SET) != 0) {
        snprintf(error, error_size, "cannot size '%s'", path);
        goto out;
    }

    if (size < XGRID_MEDIA_XBE_MIN_HEADERS) {
        snprintf(error, error_size, "'%s' is shorter than an XBE header", path);
        goto out;
    }

    if (read(fd, header, sizeof(header)) != (ssize_t)sizeof(header)) {
        snprintf(error, error_size, "cannot read '%s'", path);
        goto out;
    }

    if (xgrid_media_read_u32(header) != XGRID_MEDIA_XBE_MAGIC) {
        snprintf(error, error_size, "'%s' is not an XBE image", path);
        goto out;
    }

    headers_size =
        xgrid_media_read_u32(header + XGRID_MEDIA_XBE_HEADERS_SIZE_OFFSET);
    if (headers_size < XGRID_MEDIA_XBE_MIN_HEADERS ||
        headers_size > XGRID_MEDIA_XBE_MAX_HEADERS ||
        headers_size > (uint64_t)size) {
        snprintf(error, error_size, "'%s' has invalid XBE headers", path);
        goto out;
    }

    headers = g_malloc(headers_size);
    if (lseek(fd, 0, SEEK_SET) != 0 ||
        read(fd, headers, headers_size) != (ssize_t)headers_size) {
        snprintf(error, error_size, "cannot read '%s'", path);
        goto out;
    }

    xgrid_media_info_init(info);
    info->format = XGRID_MEDIA_FORMAT_XBE;
    info->source_size = (uint64_t)size;
    ok = xgrid_media_parse_xbe_headers(headers, headers_size, info, error,
                                       error_size);

out:
    g_free(headers);
    close(fd);
    return ok;
}

bool xgrid_media_probe_xbe_path(const char *path, XGridMediaInfo *info,
                                char *error, size_t error_size)
{
    return xgrid_media_probe_xbe_file(path, info, error, error_size);
}

bool xgrid_media_probe_path(const char *path, XGridMediaInfo *info, char *error,
                            size_t error_size)
{
    if (path == NULL || path[0] == '\0' || info == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "no media path was given");
        }
        return false;
    }

    return xgrid_media_image_probe(path, info, error, error_size);
}

bool xgrid_media_browse_path(const char *path, const int32_t *indices,
                             uint32_t depth, XGridMediaEntryFn visit,
                             void *visitor_opaque, XGridMediaListing *listing,
                             char *error, size_t error_size)
{
    if (path == NULL || path[0] == '\0' || listing == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "no media path was given");
        }
        return false;
    }

    return xgrid_media_image_browse(path, indices, depth, visit, visitor_opaque,
                                    listing, error, error_size);
}
