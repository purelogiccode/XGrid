/*
 * XGrid direct media readers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-media-image.h. CHD and CCI reuse the same libraries as their block
 * drivers, and folder games reuse the shared XDVDFS synthesizer; the
 * game-partition mapping is applied here so a probe reports the same stream as
 * the driver-backed reader.
 */

#include "qemu/osdep.h"

#include "libchdr/chd.h"
#include "cci/cci.h"

#include "../block/xgrid-folder-image.h"
#include "../block/xgrid-iso.h"
#include "../block/xgrid-zar-image.h"
#include "xgrid-media-path.h"
#include "xgrid-media-image.h"

typedef struct XGridMediaImage {
    uint32_t format;
    uint64_t size;
    uint64_t base;
    FILE *file;
    chd_file *chd;
    const chd_header *header;
    uint8_t *hunk;
    uint32_t cached_hunk;
    cci_volume *cci;
    XGridZarImage *zar;
    XGridFolderImage *folder;
} XGridMediaImage;

#define XGRID_MEDIA_CHD_MAX_HUNK (16u * 1024u * 1024u)

static bool xgrid_media_file_read(FILE *file, uint64_t offset, void *buffer,
                                  size_t size)
{
    if (fseeko(file, (off_t)offset, SEEK_SET) != 0) {
        return false;
    }

    return fread(buffer, 1, size, file) == size;
}

static bool xgrid_media_chd_read_at(XGridMediaImage *image, uint64_t offset,
                                    void *buffer, size_t size)
{
    uint8_t *out = buffer;

    while (size > 0) {
        uint32_t hunk = offset / image->header->hunkbytes;
        uint32_t within = offset % image->header->hunkbytes;
        uint32_t length =
            MIN((uint64_t)size, (uint64_t)(image->header->hunkbytes - within));

        if (image->cached_hunk != hunk) {
            if (chd_read(image->chd, hunk, image->hunk) != CHDERR_NONE) {
                return false;
            }
            image->cached_hunk = hunk;
        }

        memcpy(out, image->hunk + within, length);
        out += length;
        offset += length;
        size -= length;
    }

    return true;
}

static bool xgrid_media_image_read(void *opaque, uint64_t offset, void *buffer,
                                   size_t size)
{
    XGridMediaImage *image = opaque;

    if (offset > UINT64_MAX - image->base || size > image->size ||
        offset > image->size - size) {
        return false;
    }

    offset += image->base;

    switch (image->format) {
    case XGRID_MEDIA_FORMAT_CHD:
        return xgrid_media_chd_read_at(image, offset, buffer, size);
    case XGRID_MEDIA_FORMAT_CCI:
        return size <= UINT32_MAX && cci_volume_read(image->cci, offset, buffer,
                                                     (size_t)size) == CCI_OK;
    case XGRID_MEDIA_FORMAT_ZAR:
        return size <= SIZE_MAX &&
               xgrid_zar_image_read(image->zar, offset, buffer, size) == 0;
    case XGRID_MEDIA_FORMAT_FOLDER:
        return size <= SIZE_MAX &&
               xgrid_folder_image_read(image->folder, offset, buffer, size) ==
                   0;
    case XGRID_MEDIA_FORMAT_ISO:
    case XGRID_MEDIA_FORMAT_XISO:
    case XGRID_MEDIA_FORMAT_RAW:
    default:
        return xgrid_media_file_read(image->file, offset, buffer, size);
    }
}

static uint64_t xgrid_media_file_size(FILE *file)
{
    off_t size;

    if (fseeko(file, 0, SEEK_END) != 0) {
        return UINT64_MAX;
    }

    size = ftello(file);
    if (size < 0) {
        return UINT64_MAX;
    }

    return (uint64_t)size;
}

static void xgrid_media_image_close(XGridMediaImage *image)
{
    if (image == NULL) {
        return;
    }

    if (image->file != NULL) {
        fclose(image->file);
    }
    g_free(image->hunk);
    if (image->chd != NULL) {
        chd_close(image->chd);
    }
    if (image->cci != NULL) {
        cci_volume_free(image->cci);
    }
    xgrid_zar_image_close(image->zar);
    xgrid_folder_image_close(image->folder);
    g_free(image);
}

static XGridMediaImage *xgrid_media_image_open(const char *path, char *error,
                                               size_t error_size)
{
    XGridMediaImage *image;
    uint32_t format;
    uint64_t size;
    const char *failure = NULL;

    format = xgrid_media_format_from_path(path);

    image = g_new0(XGridMediaImage, 1);
    image->format = format;
    image->cached_hunk = UINT32_MAX;

    switch (format) {
    case XGRID_MEDIA_FORMAT_ZAR: {
        Error *err = NULL;

        image->zar = xgrid_zar_image_open(path, &err);
        if (image->zar == NULL) {
            snprintf(error, error_size, "%s",
                     err != NULL ? error_get_pretty(err) :
                                   "cannot open the ZArchive");
            error_free(err);
            xgrid_media_image_close(image);
            return NULL;
        }

        image->size = xgrid_zar_image_size(image->zar);
        return image;
    }

    case XGRID_MEDIA_FORMAT_FOLDER: {
        Error *err = NULL;

        image->folder = xgrid_folder_image_open(path, &err);
        if (image->folder == NULL) {
            snprintf(error, error_size, "%s",
                     err != NULL ? error_get_pretty(err) :
                                   "cannot open the game folder");
            error_free(err);
            xgrid_media_image_close(image);
            return NULL;
        }

        image->size = xgrid_folder_image_size(image->folder);
        return image;
    }

    case XGRID_MEDIA_FORMAT_CHD: {
        chd_error err = chd_open(path, CHD_OPEN_READ, NULL, &image->chd);

        if (err != CHDERR_NONE) {
            snprintf(error, error_size, "cannot open the CHD: %s",
                     chd_error_string(err));
            xgrid_media_image_close(image);
            return NULL;
        }

        image->header = chd_get_header(image->chd);
        if (image->header == NULL || image->header->hunkbytes == 0 ||
            image->header->hunkbytes > XGRID_MEDIA_CHD_MAX_HUNK ||
            image->header->logicalbytes == 0) {
            failure = "the CHD has no readable header";
            goto fail;
        }

        image->hunk = g_malloc(image->header->hunkbytes);
        size = image->header->logicalbytes;
        image->size = size;
        image->base =
            xgrid_iso_find_game_offset(xgrid_media_image_read, image, size);
        if (image->base == UINT64_MAX) {
            image->base = 0;
        }
        image->size = size - image->base;
        return image;
    }

    case XGRID_MEDIA_FORMAT_CCI: {
        int err = cci_open_file(&image->cci, path);

        if (err != CCI_OK) {
            snprintf(error, error_size, "cannot open the CCI: %s",
                     cci_strerror(err));
            xgrid_media_image_close(image);
            return NULL;
        }

        size = cci_volume_size(image->cci);
        if (size == 0) {
            failure = "the CCI contains no sectors";
            goto fail;
        }

        image->size = size;
        image->base =
            xgrid_iso_find_game_offset(xgrid_media_image_read, image, size);
        if (image->base == UINT64_MAX) {
            image->base = 0;
        }
        image->size = size - image->base;
        return image;
    }

    case XGRID_MEDIA_FORMAT_ISO:
    case XGRID_MEDIA_FORMAT_XISO:
    case XGRID_MEDIA_FORMAT_RAW:
    default:
        image->file = fopen(path, "rb");
        if (image->file == NULL) {
            snprintf(error, error_size, "cannot open '%s'", path);
            xgrid_media_image_close(image);
            return NULL;
        }

        image->size = xgrid_media_file_size(image->file);
        if (image->size == UINT64_MAX) {
            failure = "cannot size the image";
            goto fail;
        }
        return image;
    }

fail:
    snprintf(error, error_size, "%s", failure);
    xgrid_media_image_close(image);
    return NULL;
}

bool xgrid_media_image_supported(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return false;
    }

    switch (xgrid_media_format_from_path(path)) {
    case XGRID_MEDIA_FORMAT_XBE:
    case XGRID_MEDIA_FORMAT_ISO:
    case XGRID_MEDIA_FORMAT_XISO:
    case XGRID_MEDIA_FORMAT_RAW:
    case XGRID_MEDIA_FORMAT_CHD:
    case XGRID_MEDIA_FORMAT_CCI:
    case XGRID_MEDIA_FORMAT_ZAR:
    case XGRID_MEDIA_FORMAT_FOLDER:
        return true;
    default:
        return false;
    }
}

bool xgrid_media_image_probe(const char *path, XGridMediaInfo *info,
                             char *error, size_t error_size)
{
    XGridMediaImage *image;
    bool ok;

    if (path == NULL || path[0] == '\0' || info == NULL) {
        snprintf(error, error_size, "no media path was given");
        return false;
    }

    if (xgrid_media_format_from_path(path) == XGRID_MEDIA_FORMAT_XBE) {
        return xgrid_media_probe_xbe_path(path, info, error, error_size);
    }

    image = xgrid_media_image_open(path, error, error_size);
    if (image == NULL) {
        return false;
    }

    ok = xgrid_media_probe_stream(xgrid_media_image_read, image, image->size,
                                  image->format, info, error, error_size);
    xgrid_media_image_close(image);
    return ok;
}

bool xgrid_media_image_browse(const char *path, const int32_t *indices,
                              uint32_t depth, XGridMediaEntryFn visit,
                              void *visitor_opaque, XGridMediaListing *listing,
                              char *error, size_t error_size)
{
    XGridMediaImage *image;
    bool ok;

    if (path == NULL || path[0] == '\0' || listing == NULL) {
        snprintf(error, error_size, "no media path was given");
        return false;
    }

    if (xgrid_media_format_from_path(path) == XGRID_MEDIA_FORMAT_XBE) {
        snprintf(error, error_size, "an executable has no directory to browse");
        return false;
    }

    image = xgrid_media_image_open(path, error, error_size);
    if (image == NULL) {
        return false;
    }

    ok = xgrid_media_browse_stream(xgrid_media_image_read, image, image->size,
                                   image->format, indices, depth, visit,
                                   visitor_opaque, listing, error, error_size);
    xgrid_media_image_close(image);
    return ok;
}
