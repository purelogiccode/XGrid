/*
 * XGrid media probe.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Reads the identity of a disc image or a loose executable through a small
 * sector reader. The parser is independent of the container: a driver stream
 * may already start at the game partition, while a raw image is probed at the
 * known retail offsets. The probe never mounts a filesystem and never verifies
 * a signature; it reports only fields that are present and in bounds.
 */

#ifndef XGRID_MEDIA_H
#define XGRID_MEDIA_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Report layout version. Bump only for a breaking change. */
#define XGRID_MEDIA_INFO_VERSION 1u

/** Maximum UTF-8 title name, including the terminator. */
#define XGRID_MEDIA_TITLE_NAME_MAX 128u

/** XBE magic ("XBEH" in little-endian byte order). */
#define XGRID_MEDIA_XBE_MAGIC 0x48454258u

/** Smallest and largest XBE header block the probe will accept. */
#define XGRID_MEDIA_XBE_MIN_HEADERS 0x178u
#define XGRID_MEDIA_XBE_MAX_HEADERS (1u << 20)

/** Offset of the XBE header size field. */
#define XGRID_MEDIA_XBE_HEADERS_SIZE_OFFSET 0x108u

/** Media containers the probe understands. */
typedef enum XGridMediaFormat {
    XGRID_MEDIA_FORMAT_UNKNOWN = 0,
    /** A loose .xbe executable. */
    XGRID_MEDIA_FORMAT_XBE = 1,
    /** A raw ISO image; the game partition may sit at a retail XGD offset. */
    XGRID_MEDIA_FORMAT_ISO = 2,
    /** An optimized XISO image. */
    XGRID_MEDIA_FORMAT_XISO = 3,
    /** A CHD image served by xgridchd. */
    XGRID_MEDIA_FORMAT_CHD = 4,
    /** A CCI image served by xgridcci. */
    XGRID_MEDIA_FORMAT_CCI = 5,
    /** A ZArchive image served by xgridzar. */
    XGRID_MEDIA_FORMAT_ZAR = 6,
    /** An unrecognized container, probed as a raw stream. */
    XGRID_MEDIA_FORMAT_RAW = 7,
} XGridMediaFormat;

/** The game partition starts after a leading retail XGD video/update area. */
#define XGRID_MEDIA_FLAG_LEADING_PARTITION 0x1u

/** The certificate carries a disc number other than the first/unspecified. */
#define XGRID_MEDIA_FLAG_MULTI_DISC 0x2u

/** One probe result. All strings are UTF-8 and NUL terminated. */
typedef struct XGridMediaInfo {
    uint32_t version;
    /** An XGridMediaFormat value. */
    uint32_t format;
    /** An XGRID_MEDIA_FLAG_* mask. */
    uint32_t flags;
    /** Byte offset of the game partition in the container stream. */
    uint32_t partition_offset;
    /** XBE certificate title id, or 0 when absent. */
    uint32_t title_id;
    /** Length of @c title_name in bytes, excluding the terminator. */
    uint32_t title_name_length;
    /** XBE certificate game-region mask. */
    uint32_t game_region;
    /** XBE certificate version. */
    uint32_t certificate_version;
    /** XBE certificate disc number. */
    uint32_t disc_number;
    /** XBE certificate allowed-media mask. */
    uint32_t allowed_media;
    /** XBE header timestamp. */
    uint32_t image_timestamp;
    /** XBE header image size in bytes. */
    uint32_t image_size;
    /** Size of the probed stream in bytes (the mapped game partition). */
    uint64_t source_size;
    /** XBE certificate title name. */
    char title_name[XGRID_MEDIA_TITLE_NAME_MAX];
} XGridMediaInfo;

/** Reads exactly @p size bytes at @p offset; false on a short read. */
typedef bool (*XGridMediaReadFn)(void *opaque, uint64_t offset, void *buffer,
                                 size_t size);

/** Initializes a result to "unknown, no media". */
void xgrid_media_info_init(XGridMediaInfo *info);

/** Returns the stable name of a format value, for JSON and logs. */
const char *xgrid_media_format_name(uint32_t format);

/**
 * Parses the XBE header block at the start of an executable.
 *
 * @p headers must contain at least the first 0x178 bytes and the declared
 * header size. The certificate is expected inside the headers, as it is in a
 * retail image. The format field is left alone.
 */
bool xgrid_media_parse_xbe_headers(const uint8_t *headers, size_t size,
                                   XGridMediaInfo *info, char *error,
                                   size_t error_size);

/**
 * Probes an XDVDFS volume and its root executable over a sector reader.
 *
 * The known retail XGD game-partition offsets are tried in order, so the same
 * function serves a raw image and a driver stream that already starts at the
 * game partition. @p size is the stream length. @p format is stored in the
 * result.
 */
bool xgrid_media_probe_stream(XGridMediaReadFn read, void *opaque,
                              uint64_t size, uint32_t format,
                              XGridMediaInfo *info, char *error,
                              size_t error_size);

/**
 * Probes a disc image or a loose executable by path.
 *
 * Disc images open through the block layer: ISO/XISO as a raw stream so the
 * retail lead-in stays visible, and CHD/CCI/ZArchive through their drivers.
 * The core main loop and the block layer must already exist for a disc image.
 * @p error receives a human-readable reason.
 */
bool xgrid_media_probe_path(const char *path, XGridMediaInfo *info, char *error,
                            size_t error_size);

/** Serializes a result as one JSON object. The caller owns the string. */
char *xgrid_media_info_to_json(const XGridMediaInfo *info, size_t *length);

/** Serializes a failed probe as `{"version":1,"ok":false,"error":...}`. */
char *xgrid_media_error_to_json(const char *error, size_t *length);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MEDIA_H */
