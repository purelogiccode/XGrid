/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - media probe and
 * browse over one path.
 *
 * Format handling mirrors core/xgrid-core/media/xgrid-media-path.c and
 * xgrid-media-image.c (GPL-2.0-or-later, same project): raw ISO/XISO images
 * stay raw so the retail XGD lead-in is reported, while CHD, CCI, ZArchive
 * and folder readers map the game partition to LBA 0.
 */
#include "xgrid2_media_path.h"
#include "xgrid2_media.h"
#include "native/core/cci_image.h"
#include "native/core/chd_image.h"
#include "native/core/fold_image.h"
#include "native/core/zar_image.h"

#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#ifdef _WIN32
#include <io.h>
#define MEDIA_CLOSE _close
#else
#include <unistd.h>
#define MEDIA_CLOSE close
#endif
#ifndef O_BINARY
#define O_BINARY 0
#endif

#define MEDIA_SECTOR 2048u
#define MEDIA_DESCRIPTOR_SECTOR 32u
#define MEDIA_MAGIC "MICROSOFT*XBOX*MEDIA"
#define MEDIA_MAGIC_LENGTH 20u
#define MEDIA_TRAILING_MAGIC_OFFSET 0x7ECu

static const uint64_t k_media_offsets[] = {
    0x00000000ull,
    0x0FD90000ull,
    0x02080000ull,
    0x89D80000ull,
    0x18300000ull,
};

typedef enum MediaSourceKind {
    MEDIA_SOURCE_NONE = 0,
    MEDIA_SOURCE_FILE,
    MEDIA_SOURCE_CHD,
    MEDIA_SOURCE_CCI,
    MEDIA_SOURCE_ZAR,
    MEDIA_SOURCE_FOLDER,
} MediaSourceKind;

typedef struct MediaSource {
    MediaSourceKind kind;
    const char *format;
    int fd;
    uint64_t raw_size;
    uint64_t base;
    uint64_t size;
} MediaSource;

static bool media_extension_is(const char *path, const char *extension)
{
    const size_t path_length = strlen(path);
    const size_t extension_length = strlen(extension);
    if (path_length <= extension_length) {
        return false;
    }
    const char *suffix = path + path_length - extension_length;
    for (size_t i = 0; i < extension_length; i++) {
        unsigned char a = (unsigned char)suffix[i];
        unsigned char b = (unsigned char)extension[i];
        if (a >= 'A' && a <= 'Z') {
            a = (unsigned char)(a - 'A' + 'a');
        }
        if (a != b) {
            return false;
        }
    }
    return true;
}

static bool media_raw_read(MediaSource *source, uint64_t offset, void *buffer,
                           size_t size)
{
    if (offset > source->raw_size || size > source->raw_size - offset) {
        return false;
    }
    uint8_t *out = buffer;
    switch (source->kind) {
    case MEDIA_SOURCE_FILE:
        while (size > 0) {
            const ssize_t got = pread(source->fd, out, size, (off_t)offset);
            if (got <= 0) {
                return false;
            }
            out += (size_t)got;
            size -= (size_t)got;
            offset += (uint64_t)got;
        }
        return true;
    case MEDIA_SOURCE_CHD:
        return nc_chd_read(source->fd, buffer, size, offset);
    case MEDIA_SOURCE_CCI:
        return nc_cci_read(source->fd, buffer, size, offset);
    case MEDIA_SOURCE_ZAR:
        return nc_zar_read(source->fd, buffer, size, offset);
    case MEDIA_SOURCE_FOLDER:
        return nc_fold_read(source->fd, buffer, size, offset);
    default:
        return false;
    }
}

static bool media_source_read(void *opaque, uint64_t offset, void *buffer,
                              size_t size)
{
    MediaSource *source = opaque;
    if (source == NULL || offset > source->size ||
        size > source->size - offset) {
        return false;
    }
    return media_raw_read(source, offset + source->base, buffer, size);
}

/* Finds the XDVDFS game-partition offset in a raw container image. */
static uint64_t media_find_game_offset(MediaSource *source)
{
    uint8_t descriptor[MEDIA_SECTOR];
    for (size_t i = 0;
         i < sizeof(k_media_offsets) / sizeof(k_media_offsets[0]); i++) {
        const uint64_t base = k_media_offsets[i];
        const uint64_t descriptor_offset =
            base + (uint64_t)MEDIA_DESCRIPTOR_SECTOR * MEDIA_SECTOR;
        if (base > source->raw_size ||
            descriptor_offset > source->raw_size ||
            source->raw_size - descriptor_offset < MEDIA_SECTOR) {
            continue;
        }
        if (!media_raw_read(source, descriptor_offset, descriptor,
                            sizeof(descriptor))) {
            continue;
        }
        if (memcmp(descriptor, MEDIA_MAGIC, MEDIA_MAGIC_LENGTH) == 0 &&
            memcmp(descriptor + MEDIA_TRAILING_MAGIC_OFFSET, MEDIA_MAGIC,
                   MEDIA_MAGIC_LENGTH) == 0) {
            return base;
        }
    }
    return UINT64_MAX;
}

static void media_source_close(MediaSource *source)
{
    if (source->fd >= 0) {
        switch (source->kind) {
        case MEDIA_SOURCE_CHD:
            nc_chd_detach(source->fd);
            break;
        case MEDIA_SOURCE_CCI:
            nc_cci_detach(source->fd);
            break;
        case MEDIA_SOURCE_ZAR:
            nc_zar_detach(source->fd);
            break;
        case MEDIA_SOURCE_FOLDER:
            nc_fold_detach(source->fd);
            break;
        default:
            break;
        }
        MEDIA_CLOSE(source->fd);
    }
    memset(source, 0, sizeof(*source));
    source->fd = -1;
}

static void media_source_error(char *error, size_t error_size,
                               const char *text)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", text);
    }
}

static bool media_source_open(const char *path, MediaSource *source,
                              char *error, size_t error_size)
{
    memset(source, 0, sizeof(*source));
    source->fd = -1;
    source->format = "raw";

    char xbe[1024];
    const bool is_folder = nc_fold_xbe_path(path, xbe, sizeof(xbe));
    const char *open_path = is_folder ? xbe : path;

    if (!is_folder) {
        if (media_extension_is(path, ".xiso")) {
            source->format = "xiso";
        } else if (media_extension_is(path, ".iso")) {
            source->format = "iso";
        } else if (media_extension_is(path, ".chd")) {
            source->format = "chd";
        } else if (media_extension_is(path, ".cci")) {
            source->format = "cci";
        } else if (media_extension_is(path, ".zar")) {
            source->format = "zar";
        } else if (media_extension_is(path, ".xbe")) {
            source->format = "xbe";
        }
    } else {
        source->format = "folder";
    }

    source->fd = open(open_path, O_RDONLY | O_BINARY);
    if (source->fd < 0) {
        char message[512];
        snprintf(message, sizeof(message), "cannot open '%s'", path);
        media_source_error(error, error_size, message);
        return false;
    }

    if (is_folder) {
        if (!nc_fold_attach(source->fd)) {
            media_source_error(error, error_size,
                               "cannot open the game folder");
            media_source_close(source);
            return false;
        }
        source->kind = MEDIA_SOURCE_FOLDER;
        source->raw_size = nc_fold_size(source->fd);
        source->size = source->raw_size;
        if (source->size == 0) {
            media_source_error(error, error_size,
                               "the game folder has no readable disc image");
            media_source_close(source);
            return false;
        }
        return true;
    }

    if (strcmp(source->format, "chd") == 0) {
        if (!nc_chd_attach(source->fd)) {
            media_source_error(error, error_size, "cannot open the CHD");
            media_source_close(source);
            return false;
        }
        source->kind = MEDIA_SOURCE_CHD;
        source->raw_size = nc_chd_size(source->fd);
        if (source->raw_size == 0) {
            media_source_error(error, error_size,
                               "the CHD contains no readable image");
            media_source_close(source);
            return false;
        }
    } else if (strcmp(source->format, "cci") == 0) {
        if (!nc_cci_attach(source->fd)) {
            media_source_error(error, error_size, "cannot open the CCI");
            media_source_close(source);
            return false;
        }
        source->kind = MEDIA_SOURCE_CCI;
        source->raw_size = nc_cci_size(source->fd);
        if (source->raw_size == 0) {
            media_source_error(error, error_size,
                               "the CCI contains no readable image");
            media_source_close(source);
            return false;
        }
    } else if (strcmp(source->format, "zar") == 0) {
        if (!nc_zar_attach(source->fd)) {
            media_source_error(error, error_size,
                               "cannot open the ZArchive");
            media_source_close(source);
            return false;
        }
        source->kind = MEDIA_SOURCE_ZAR;
        source->raw_size = nc_zar_size(source->fd);
        if (source->raw_size == 0) {
            media_source_error(error, error_size,
                               "the ZArchive contains no readable image");
            media_source_close(source);
            return false;
        }
    } else {
        struct stat st;
        if (fstat(source->fd, &st) != 0 || st.st_size < 0) {
            media_source_error(error, error_size, "cannot size the image");
            media_source_close(source);
            return false;
        }
        source->kind = MEDIA_SOURCE_FILE;
        source->raw_size = (uint64_t)st.st_size;
    }

    source->base = 0;
    source->size = source->raw_size;
    if (source->kind == MEDIA_SOURCE_CHD ||
        source->kind == MEDIA_SOURCE_CCI) {
        const uint64_t base = media_find_game_offset(source);
        if (base != UINT64_MAX && base <= source->raw_size) {
            source->base = base;
            source->size = source->raw_size - base;
        }
    }
    return true;
}

char *xgrid2_media_probe_path_json(const char *path, size_t *length)
{
    if (path == NULL || path[0] == '\0') {
        return xgrid2_media_error_json("no media path was given", length);
    }
    MediaSource source;
    char error[512] = "";
    if (!media_source_open(path, &source, error, sizeof(error))) {
        return xgrid2_media_error_json(error, length);
    }
    char *json = xgrid2_media_probe_json(media_source_read, &source,
                                         source.size, source.format, length);
    media_source_close(&source);
    return json;
}

char *xgrid2_media_browse_path_json(const char *path, const int32_t *indices,
                                    uint32_t depth, size_t *length)
{
    if (path == NULL || path[0] == '\0') {
        return xgrid2_media_error_json("no media path was given", length);
    }
    char xbe[1024];
    if (!nc_fold_xbe_path(path, xbe, sizeof(xbe)) &&
        media_extension_is(path, ".xbe")) {
        return xgrid2_media_error_json(
            "an executable has no directory to browse", length);
    }
    MediaSource source;
    char error[512] = "";
    if (!media_source_open(path, &source, error, sizeof(error))) {
        return xgrid2_media_error_json(error, length);
    }
    char *json = xgrid2_media_browse_json(media_source_read, &source,
                                          source.size, source.format, indices,
                                          depth, length);
    media_source_close(&source);
    return json;
}
