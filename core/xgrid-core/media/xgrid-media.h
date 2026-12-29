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
    /** An extracted game folder containing default.xbe. */
    XGRID_MEDIA_FORMAT_FOLDER = 8,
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
 * The probe opens its own reader: ISO/XISO stays raw so the retail lead-in is
 * visible, and CHD/CCI/ZArchive map the game partition to LBA 0. It does not
 * open the guest's block graph, so it can run on any thread.
 * @p error receives a human-readable reason.
 */
bool xgrid_media_probe_path(const char *path, XGridMediaInfo *info, char *error,
                            size_t error_size);

/** Serializes a result as one JSON object. The caller owns the string. */
char *xgrid_media_info_to_json(const XGridMediaInfo *info, size_t *length);

/** Serializes a failed probe as `{"version":1,"ok":false,"error":...}`. */
char *xgrid_media_error_to_json(const char *error, size_t *length);

/** Media filesystems the browser understands. */
typedef enum XGridMediaFileSystem {
    XGRID_MEDIA_FS_UNKNOWN = 0,
    /** An XDVDFS volume on a disc image. */
    XGRID_MEDIA_FS_XDVDFS = 1,
    /** A FATX volume, as used by memory-unit images. */
    XGRID_MEDIA_FS_FATX = 2,
} XGridMediaFileSystem;

/** Maximum UTF-8 directory-entry name, including the terminator. */
#define XGRID_MEDIA_ENTRY_NAME_MAX 256u

/** Maximum entries one browse response lists. */
#define XGRID_MEDIA_MAX_LIST_ENTRIES 4096u

/** Maximum directory indices one browse request accepts. */
#define XGRID_MEDIA_MAX_BROWSE_DEPTH 4u

/** FATX magic ("FATX" in little-endian byte order). */
#define XGRID_MEDIA_FATX_MAGIC 0x58544146u

/** FATX sector size and superblock length in sectors. */
#define XGRID_MEDIA_FATX_SECTOR 512u
#define XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS 8u

/** One directory entry returned by a browse. */
typedef struct XGridMediaEntry {
    /** UTF-8 name, NUL terminated. */
    char name[XGRID_MEDIA_ENTRY_NAME_MAX];
    /** Raw directory attribute byte. */
    uint32_t attributes;
    /** First data sector for XDVDFS, first data cluster for FATX. */
    uint32_t start;
    /** File size in bytes; for a directory, its table size. */
    uint64_t size;
    /** True when the entry is a directory. */
    bool is_directory;
} XGridMediaEntry;

/** One browse result's metadata. */
typedef struct XGridMediaListing {
    uint32_t version;
    /** An XGridMediaFormat value for the container. */
    uint32_t format;
    /** An XGridMediaFileSystem value. */
    uint32_t filesystem;
    /** Byte offset of the game partition in the container stream. */
    uint32_t partition_offset;
    /** An XGRID_MEDIA_FLAG_* mask. */
    uint32_t flags;
    /** Size of the probed stream in bytes. */
    uint64_t source_size;
    /** Number of entries the caller visited. */
    uint32_t count;
    /** True when the listing stopped at the visitor or entry cap. */
    bool truncated;
} XGridMediaListing;

/** Receives one directory entry; return false to stop the listing. */
typedef bool (*XGridMediaEntryFn)(void *opaque, const XGridMediaEntry *entry);

/** Initializes a listing for @p format and clears its counters. */
void xgrid_media_listing_init(XGridMediaListing *listing, uint32_t format);

/** Returns the stable name of a filesystem value, for JSON and logs. */
const char *xgrid_media_filesystem_name(uint32_t filesystem);

/**
 * Lists one directory of an XDVDFS or FATX volume over a sector reader.
 *
 * @p indices selects the directory: each non-negative value is the index of a
 * directory entry in the previous listing, so the host walks the tree one UI
 * step at a time without re-encoding paths. Zero indices list the volume root.
 * The FATX reader understands memory-unit images; an XDVDFS volume is looked up
 * at the known retail game-partition offsets.
 *
 * @p format is the container value stored in the listing. The visitor is
 * called for each entry and may stop the listing by returning false, which
 * sets @c truncated. A failed listing returns false and fills @p error.
 */
bool xgrid_media_browse_stream(XGridMediaReadFn read, void *opaque,
                               uint64_t size, uint32_t format,
                               const int32_t *indices, uint32_t depth,
                               XGridMediaEntryFn visit, void *visitor_opaque,
                               XGridMediaListing *listing, char *error,
                               size_t error_size);

/**
 * Lists one FATX directory over a sector reader.
 *
 * The stream is the whole FATX volume, as a memory-unit image is. Callers
 * normally use xgrid_media_browse_stream, which detects FATX first; this entry
 * point exists for the parser tests and the path reader.
 */
bool xgrid_media_browse_fatx(XGridMediaReadFn read, void *opaque, uint64_t size,
                             const int32_t *indices, uint32_t depth,
                             XGridMediaEntryFn visit, void *visitor_opaque,
                             XGridMediaListing *listing, char *error,
                             size_t error_size);

/** One contiguous cluster run of a FATX file in its volume stream. */
typedef struct XGridMediaExtent {
    uint64_t offset;
    uint64_t length;
} XGridMediaExtent;

/** Largest FATX file xgrid_media_fatx_read_file will read. */
#define XGRID_MEDIA_FATX_MAX_READ (64u * 1024u * 1024u)

/**
 * Finds a file by path segments in a FATX volume and reads it.
 *
 * @p segments are matched case-insensitively one directory at a time from the
 * volume root. On success @p out_data holds the exact file bytes, @p out_length
 * their length and @p out_extents the file's cluster runs in file order, in
 * bytes relative to the start of the volume stream. The caller frees the data
 * and extent array. Files larger than XGRID_MEDIA_FATX_MAX_READ are refused.
 */
bool xgrid_media_fatx_read_file(XGridMediaReadFn read, void *opaque,
                                uint64_t size, const char *const *segments,
                                uint32_t segment_count, uint8_t **out_data,
                                size_t *out_length,
                                XGridMediaExtent **out_extents,
                                size_t *out_extent_count, char *error,
                                size_t error_size);

/**
 * Browses a disc image or a FATX memory-unit image by path.
 *
 * The container is opened through the same private reader as a probe and does
 * not touch the guest's block graph. A loose `.xbe` has no directory to browse
 * and is refused.
 */
bool xgrid_media_browse_path(const char *path, const int32_t *indices,
                             uint32_t depth, XGridMediaEntryFn visit,
                             void *visitor_opaque, XGridMediaListing *listing,
                             char *error, size_t error_size);

/** Serializes a browse result as one JSON object. The caller owns the string. */
char *xgrid_media_listing_to_json(const XGridMediaListing *listing,
                                  const XGridMediaEntry *entries,
                                  size_t *length);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MEDIA_H */
