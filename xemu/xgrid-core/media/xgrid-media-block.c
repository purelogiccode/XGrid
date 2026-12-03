/*
 * XGrid media probe over the block layer.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A disc image opens through the same QEMU block driver the tray uses. ISO and
 * XISO images open as raw streams so the parser can report the retail XGD
 * game-partition offset; CHD, CCI and ZArchive open through their drivers,
 * which already map the game partition to LBA 0.
 */

#include "qemu/osdep.h"
#include "qemu/main-loop.h"
#include "qapi/error.h"
#include "qobject/qdict.h"
#include "system/block-backend.h"

#include "xgrid-media.h"

typedef struct XGridMediaBlock {
    BlockBackend *backend;
} XGridMediaBlock;

static uint32_t xgrid_media_block_read_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static bool xgrid_media_extension_is(const char *path, const char *extension)
{
    size_t path_length = strlen(path);
    size_t extension_length = strlen(extension);

    return path_length > extension_length &&
           g_ascii_strcasecmp(path + path_length - extension_length,
                              extension) == 0;
}

static uint32_t xgrid_media_format_from_path(const char *path)
{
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

static const char *xgrid_media_driver_from_format(uint32_t format)
{
    switch (format) {
    case XGRID_MEDIA_FORMAT_CHD:
        return "xgridchd";
    case XGRID_MEDIA_FORMAT_CCI:
        return "xgridcci";
    case XGRID_MEDIA_FORMAT_ZAR:
        return "xgridzar";
    case XGRID_MEDIA_FORMAT_ISO:
    case XGRID_MEDIA_FORMAT_XISO:
    case XGRID_MEDIA_FORMAT_RAW:
    default:
        return "raw";
    }
}

static bool xgrid_media_block_read(void *opaque, uint64_t offset,
                                   void *buffer, size_t size)
{
    XGridMediaBlock *stream = opaque;

    if (offset > INT64_MAX || size > INT64_MAX) {
        return false;
    }

    return blk_pread(stream->backend, (int64_t)offset, (int64_t)size, buffer,
                     0) == 0;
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
                 local_error != NULL ? error_get_pretty(local_error)
                                     : "cannot open the executable");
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

    if (xgrid_media_block_read_u32(header) != XGRID_MEDIA_XBE_MAGIC) {
        snprintf(error, error_size, "'%s' is not an XBE image", path);
        goto out;
    }

    headers_size = xgrid_media_block_read_u32(
        header + XGRID_MEDIA_XBE_HEADERS_SIZE_OFFSET);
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

static bool xgrid_media_open_backend(const char *path, uint32_t format,
                                     BlockBackend **backend_out,
                                     int64_t *length_out, char *error,
                                     size_t error_size)
{
    const char *driver;
    QDict *options;
    Error *local_error = NULL;
    BlockBackend *backend;
    int64_t length;

    if (qemu_get_aio_context() == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size,
                     "the core main loop is not available for a media request");
        }
        return false;
    }

    driver = xgrid_media_driver_from_format(format);
    options = qdict_new();
    qdict_put_str(options, "driver", driver);
    backend = blk_new_open(path, NULL, options, 0, &local_error);
    if (backend == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "%s",
                     local_error != NULL ? error_get_pretty(local_error)
                                         : "cannot open the image");
        }
        error_free(local_error);
        return false;
    }

    length = blk_getlength(backend);
    if (length < 0) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "cannot size '%s'", path);
        }
        blk_unref(backend);
        return false;
    }

    *backend_out = backend;
    *length_out = length;
    return true;
}

bool xgrid_media_probe_path(const char *path, XGridMediaInfo *info, char *error,
                            size_t error_size)
{
    uint32_t format;
    BlockBackend *backend;
    XGridMediaBlock stream;
    int64_t length;
    bool ok;

    if (path == NULL || path[0] == '\0' || info == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "no media path was given");
        }
        return false;
    }

    format = xgrid_media_format_from_path(path);
    if (format == XGRID_MEDIA_FORMAT_XBE) {
        return xgrid_media_probe_xbe_file(path, info, error, error_size);
    }

    if (!xgrid_media_open_backend(path, format, &backend, &length, error,
                                  error_size)) {
        return false;
    }

    stream.backend = backend;
    ok = xgrid_media_probe_stream(xgrid_media_block_read, &stream,
                                  (uint64_t)length, format, info, error,
                                  error_size);
    blk_unref(backend);
    return ok;
}

bool xgrid_media_browse_path(const char *path, const int32_t *indices,
                             uint32_t depth, XGridMediaEntryFn visit,
                             void *visitor_opaque, XGridMediaListing *listing,
                             char *error, size_t error_size)
{
    uint32_t format;
    BlockBackend *backend;
    XGridMediaBlock stream;
    int64_t length;
    bool ok;

    if (path == NULL || path[0] == '\0' || listing == NULL) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "no media path was given");
        }
        return false;
    }

    format = xgrid_media_format_from_path(path);
    if (format == XGRID_MEDIA_FORMAT_XBE) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size,
                     "an executable has no directory to browse");
        }
        return false;
    }

    if (!xgrid_media_open_backend(path, format, &backend, &length, error,
                                  error_size)) {
        return false;
    }

    stream.backend = backend;
    ok = xgrid_media_browse_stream(xgrid_media_block_read, &stream,
                                   (uint64_t)length, format, indices, depth,
                                   visit, visitor_opaque, listing, error,
                                   error_size);
    blk_unref(backend);
    return ok;
}
