/*
 * XGrid FATX directory reader.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * FATX is the memory-unit filesystem: a 4096-byte superblock with the ASCII
 * magic "FATX", the cluster size in 512-byte sectors, a little-endian FAT and
 * 64-byte directory entries. The layout facts match the managed oracle in
 * src/XGrid.XboxFs/FatxFileSystem.cs: entries carry a one-byte name length, an
 * attribute byte, a 42-byte ASCII name at offset 2, the first cluster at 44 and
 * the file size at 48; 0xFF ends a directory and 0x00 marks a free slot.
 *
 * The reader is read-only and every chain and cluster is bounded by the stream
 * length, so a corrupt image cannot escape the file or loop forever.
 */

#include "qemu/osdep.h"

#include "xgrid-media.h"
#include "xgrid-media-internal.h"

#define XGRID_FATX_ENTRY_SIZE 64u
#define XGRID_FATX_MAX_NAME 42u
#define XGRID_FATX_ATTRIBUTE_MASK 0x37u
#define XGRID_FATX_ATTRIBUTE_DIRECTORY 0x10u
#define XGRID_FATX_DIRECTORY_END 0xFFu
#define XGRID_FATX_NAME_FIRST 2u
#define XGRID_FATX_START_OFFSET 44u
#define XGRID_FATX_SIZE_OFFSET 48u
#define XGRID_FATX_MAX_FILE_SIZE 2000000000u
#define XGRID_FATX_MAX_CLUSTER_SECTORS 256u
#define XGRID_FATX_FAT_ALIGNMENT_BYTES 4096u
#define XGRID_FATX_SUPERBLOCK_BYTES \
    (XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS * XGRID_MEDIA_FATX_SECTOR)
#define XGRID_FATX_WIDE_THRESHOLD 0xFFF0u

typedef struct XGridFatx {
    XGridMediaReadFn read;
    void *opaque;
    uint64_t size;
    uint32_t sectors;
    uint32_t cluster_sectors;
    uint32_t cluster_bytes;
    uint32_t max_cluster;
    uint32_t data_start;
    uint32_t end_marker;
    bool wide;
} XGridFatx;

static bool xgrid_fatx_open(XGridFatx *fatx, XGridMediaReadFn read,
                            void *opaque, uint64_t size, char *error,
                            size_t error_size)
{
    uint8_t superblock[XGRID_MEDIA_FATX_SECTOR];
    uint32_t cluster_sectors;
    uint64_t bytes_per_cluster;
    uint64_t partition_bytes;
    uint64_t fat_entries;
    uint64_t fat_bytes;
    uint64_t fat_sectors;
    uint64_t max_cluster;
    uint64_t data_start;
    uint32_t sectors;

    if (size < XGRID_FATX_SUPERBLOCK_BYTES) {
        xgrid_media_set_error(error, error_size,
                              "the FATX superblock is truncated");
        return false;
    }

    if (!xgrid_media_read_at(read, opaque, size, 0, superblock,
                             sizeof(superblock))) {
        xgrid_media_set_error(error, error_size,
                              "the FATX superblock is outside the image");
        return false;
    }

    if (xgrid_media_read_u32(superblock) != XGRID_MEDIA_FATX_MAGIC) {
        xgrid_media_set_error(error, error_size,
                              "the FATX superblock is invalid");
        return false;
    }

    cluster_sectors = xgrid_media_read_u32(superblock + 8);
    if (cluster_sectors == 0 ||
        cluster_sectors > XGRID_FATX_MAX_CLUSTER_SECTORS) {
        xgrid_media_set_error(error, error_size,
                              "the FATX cluster size is invalid");
        return false;
    }

    sectors = (uint32_t)MIN(size / XGRID_MEDIA_FATX_SECTOR, UINT32_MAX);
    if (sectors <= XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS) {
        xgrid_media_set_error(error, error_size,
                              "the FATX volume is too small");
        return false;
    }

    /*
     * Match libfatx and the managed geometry reader: the FAT has one entry
     * per cluster the volume would hold plus one reserved entry, its size is
     * rounded up to a 4096-byte boundary, and the final 4096 bytes are kept
     * for the FATX metadata area rather than counted as data clusters.
     */
    partition_bytes = (uint64_t)sectors * XGRID_MEDIA_FATX_SECTOR;
    bytes_per_cluster = (uint64_t)cluster_sectors * XGRID_MEDIA_FATX_SECTOR;
    fat_entries = partition_bytes / bytes_per_cluster + 1;
    bool wide = fat_entries >= XGRID_FATX_WIDE_THRESHOLD;
    fat_bytes = fat_entries * (wide ? 4u : 2u);
    if (fat_bytes % XGRID_FATX_FAT_ALIGNMENT_BYTES != 0) {
        fat_bytes += XGRID_FATX_FAT_ALIGNMENT_BYTES -
                     (fat_bytes % XGRID_FATX_FAT_ALIGNMENT_BYTES);
    }
    fat_sectors = fat_bytes / XGRID_MEDIA_FATX_SECTOR;
    if (fat_sectors == 0 ||
        partition_bytes < fat_bytes + XGRID_FATX_FAT_ALIGNMENT_BYTES) {
        xgrid_media_set_error(error, error_size,
                              "the FATX FAT leaves the image");
        return false;
    }

    data_start = XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS + fat_sectors;
    if (data_start + cluster_sectors > sectors) {
        xgrid_media_set_error(error, error_size,
                              "the FATX data area is outside the image");
        return false;
    }

    max_cluster = (partition_bytes - fat_bytes -
                   XGRID_FATX_FAT_ALIGNMENT_BYTES) /
                  bytes_per_cluster;
    if (max_cluster == 0 || max_cluster > 0x0FFFFFFFul) {
        xgrid_media_set_error(error, error_size,
                              "the FATX volume has an unsupported cluster count");
        return false;
    }

    memset(fatx, 0, sizeof(*fatx));
    fatx->read = read;
    fatx->opaque = opaque;
    fatx->size = size;
    fatx->sectors = sectors;
    fatx->cluster_sectors = cluster_sectors;
    fatx->cluster_bytes = (uint32_t)bytes_per_cluster;
    fatx->max_cluster = (uint32_t)max_cluster;
    fatx->wide = wide;
    fatx->end_marker = wide ? 0xFFFFFFF8u : 0xFFF8u;
    fatx->data_start = (uint32_t)data_start;
    return true;
}

static bool xgrid_fatx_cluster_offset(const XGridFatx *fatx, uint32_t cluster,
                                      uint64_t *offset, char *error,
                                      size_t error_size)
{
    uint64_t lba;

    if (cluster == 0 || cluster > fatx->max_cluster) {
        xgrid_media_set_error(error, error_size,
                              "the FATX cluster is out of range");
        return false;
    }

    lba = (uint64_t)fatx->data_start +
          (uint64_t)(cluster - 1) * fatx->cluster_sectors;
    if ((lba + fatx->cluster_sectors) * XGRID_MEDIA_FATX_SECTOR > fatx->size) {
        xgrid_media_set_error(error, error_size,
                              "the FATX cluster leaves the image");
        return false;
    }

    *offset = lba * XGRID_MEDIA_FATX_SECTOR;
    return true;
}

static bool xgrid_fatx_next_cluster(const XGridFatx *fatx, uint32_t cluster,
                                    uint32_t *next, char *error,
                                    size_t error_size)
{
    uint64_t offset = (uint64_t)XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS *
                          XGRID_MEDIA_FATX_SECTOR +
                      (uint64_t)cluster * (fatx->wide ? 4u : 2u);
    uint8_t raw[4];
    size_t length = fatx->wide ? 4u : 2u;
    uint32_t value;

    if (!xgrid_media_read_at(fatx->read, fatx->opaque, fatx->size, offset, raw,
                             length)) {
        xgrid_media_set_error(error, error_size,
                              "the FATX allocation table is outside the image");
        return false;
    }

    value = fatx->wide ? xgrid_media_read_u32(raw) : xgrid_media_read_u16(raw);
    if (value == 0 || value >= fatx->end_marker) {
        *next = 0;
        return true;
    }

    if (value > fatx->max_cluster) {
        xgrid_media_set_error(error, error_size,
                              "the FATX allocation chain is invalid");
        return false;
    }

    *next = value;
    return true;
}

static bool xgrid_fatx_parse_entry(const uint8_t *raw, const XGridFatx *fatx,
                                   XGridMediaEntry *entry)
{
    uint8_t name_length = raw[0];
    uint8_t attributes = raw[1];
    uint32_t start;
    uint32_t size;

    if (name_length == 0 || name_length == XGRID_FATX_DIRECTORY_END ||
        name_length > XGRID_FATX_MAX_NAME) {
        return false;
    }

    if ((attributes & ~XGRID_FATX_ATTRIBUTE_MASK) != 0) {
        return false;
    }

    for (uint32_t i = 0; i < name_length; i++) {
        uint8_t character = raw[XGRID_FATX_NAME_FIRST + i];

        if (character < 32 || character > 126) {
            return false;
        }
    }

    start = xgrid_media_read_u32(raw + XGRID_FATX_START_OFFSET);
    size = xgrid_media_read_u32(raw + XGRID_FATX_SIZE_OFFSET);
    if (start > fatx->max_cluster || size > XGRID_FATX_MAX_FILE_SIZE) {
        return false;
    }

    memset(entry, 0, sizeof(*entry));
    memcpy(entry->name, raw + XGRID_FATX_NAME_FIRST, name_length);
    entry->name[name_length] = '\0';
    entry->attributes = attributes;
    entry->start = start;
    entry->size = size;
    entry->is_directory = (attributes & XGRID_FATX_ATTRIBUTE_DIRECTORY) != 0;
    return true;
}

static bool xgrid_fatx_walk_directory(const XGridFatx *fatx, uint32_t start,
                                      XGridMediaEntryFn visit, void *opaque,
                                      char *error, size_t error_size)
{
    uint8_t *data = NULL;
    uint32_t cluster = start;
    uint32_t guard = fatx->max_cluster + 1;
    bool ok = false;

    if (start == 0 || start > fatx->max_cluster) {
        xgrid_media_set_error(error, error_size,
                              "the FATX directory cluster is invalid");
        return false;
    }

    data = g_malloc(fatx->cluster_bytes);
    while (cluster != 0 && cluster < fatx->end_marker) {
        uint64_t offset;

        if (guard-- == 0) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX allocation chain loops");
            goto out;
        }

        if (!xgrid_fatx_cluster_offset(fatx, cluster, &offset, error,
                                       error_size)) {
            goto out;
        }

        if (!xgrid_media_read_at(fatx->read, fatx->opaque, fatx->size, offset,
                                 data, fatx->cluster_bytes)) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX directory cluster is outside the "
                                  "image");
            goto out;
        }

        for (uint32_t position = 0;
             position + XGRID_FATX_ENTRY_SIZE <= fatx->cluster_bytes;
             position += XGRID_FATX_ENTRY_SIZE) {
            const uint8_t *raw = data + position;
            XGridMediaEntry entry;

            if (raw[0] == XGRID_FATX_DIRECTORY_END) {
                ok = true;
                goto out;
            }

            if (raw[0] == 0) {
                continue;
            }

            if (!xgrid_fatx_parse_entry(raw, fatx, &entry)) {
                continue;
            }

            if (!visit(opaque, &entry)) {
                ok = true;
                goto out;
            }
        }

        if (!xgrid_fatx_next_cluster(fatx, cluster, &cluster, error,
                                     error_size)) {
            goto out;
        }
    }

    ok = true;

out:
    g_free(data);
    return ok;
}

static bool xgrid_fatx_pick(const XGridFatx *fatx, uint32_t start,
                            int32_t index, XGridMediaEntry *entry, char *error,
                            size_t error_size)
{
    XGridMediaPicker picker = {
        .index = index,
    };

    if (!xgrid_fatx_walk_directory(fatx, start, xgrid_media_pick_visit, &picker,
                                   error, error_size)) {
        return false;
    }

    if (!picker.found) {
        xgrid_media_set_error(error, error_size,
                              "the media directory index is out of range");
        return false;
    }

    *entry = picker.entry;
    return true;
}

bool xgrid_media_browse_fatx(XGridMediaReadFn read, void *opaque, uint64_t size,
                             const int32_t *indices, uint32_t depth,
                             XGridMediaEntryFn visit, void *visitor_opaque,
                             XGridMediaListing *listing, char *error,
                             size_t error_size)
{
    XGridMediaVisitor listing_visitor = {
        .listing = listing,
        .visit = visit,
        .opaque = visitor_opaque,
    };
    XGridFatx fatx;
    uint32_t cluster = 1;

    if (!xgrid_fatx_open(&fatx, read, opaque, size, error, error_size)) {
        return false;
    }

    for (uint32_t i = 0; i < depth; i++) {
        XGridMediaEntry entry;

        if (!xgrid_fatx_pick(&fatx, cluster, indices[i], &entry, error,
                             error_size)) {
            return false;
        }

        if (!entry.is_directory) {
            xgrid_media_set_error(error, error_size,
                                  "the media entry is not a directory");
            return false;
        }

        if (entry.start == 0 || entry.start > fatx.max_cluster) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX directory cluster is invalid");
            return false;
        }

        cluster = entry.start;
    }

    return xgrid_fatx_walk_directory(&fatx, cluster, xgrid_media_listing_visit,
                                     &listing_visitor, error, error_size);
}

typedef struct XGridFatxFinder {
    const char *name;
    XGridMediaEntry entry;
    bool found;
} XGridFatxFinder;

static bool xgrid_fatx_find_visit(void *opaque, const XGridMediaEntry *entry)
{
    XGridFatxFinder *finder = opaque;

    if (!finder->found &&
        g_ascii_strcasecmp(entry->name, finder->name) == 0) {
        finder->entry = *entry;
        finder->found = true;
        return false;
    }
    return true;
}

static bool xgrid_fatx_find(const XGridFatx *fatx, uint32_t start,
                            const char *name, XGridMediaEntry *entry,
                            char *error, size_t error_size)
{
    XGridFatxFinder finder = {
        .name = name,
    };

    if (!xgrid_fatx_walk_directory(fatx, start, xgrid_fatx_find_visit, &finder,
                                   error, error_size)) {
        return false;
    }
    if (!finder.found) {
        xgrid_media_set_error(error, error_size,
                              "the FATX path entry was not found");
        return false;
    }
    *entry = finder.entry;
    return true;
}

bool xgrid_media_fatx_read_file(XGridMediaReadFn read, void *opaque,
                                uint64_t size, const char *const *segments,
                                uint32_t segment_count, uint8_t **out_data,
                                size_t *out_length,
                                XGridMediaExtent **out_extents,
                                size_t *out_extent_count, char *error,
                                size_t error_size)
{
    XGridFatx fatx;
    uint32_t cluster = 1;
    XGridMediaEntry entry;
    uint8_t *data = NULL;
    XGridMediaExtent *extents = NULL;
    size_t extent_count = 0;
    uint64_t max_extents;
    uint64_t copied = 0;

    if (out_data != NULL) {
        *out_data = NULL;
    }
    if (out_length != NULL) {
        *out_length = 0;
    }
    if (out_extents != NULL) {
        *out_extents = NULL;
    }
    if (out_extent_count != NULL) {
        *out_extent_count = 0;
    }
    if (out_data == NULL || out_length == NULL || segments == NULL ||
        segment_count == 0) {
        xgrid_media_set_error(error, error_size, "invalid FATX file request");
        return false;
    }
    if (!xgrid_fatx_open(&fatx, read, opaque, size, error, error_size)) {
        return false;
    }

    for (uint32_t i = 0; i < segment_count; i++) {
        if (!xgrid_fatx_find(&fatx, cluster, segments[i], &entry, error,
                             error_size)) {
            return false;
        }
        if (i + 1 < segment_count) {
            if (!entry.is_directory) {
                xgrid_media_set_error(
                    error, error_size,
                    "a FATX path segment is not a directory");
                return false;
            }
            if (entry.start == 0 || entry.start > fatx.max_cluster) {
                xgrid_media_set_error(error, error_size,
                                      "the FATX directory cluster is invalid");
                return false;
            }
            cluster = entry.start;
        } else if (entry.is_directory) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX entry is a directory");
            return false;
        }
    }

    if (entry.size > XGRID_MEDIA_FATX_MAX_READ) {
        xgrid_media_set_error(error, error_size,
                              "the FATX file is larger than the 64 MiB read "
                              "limit");
        return false;
    }

    size_t length = entry.size;
    data = g_try_malloc(length > 0 ? length : 1);
    if (data == NULL) {
        xgrid_media_set_error(error, error_size, "out of memory");
        return false;
    }
    max_extents = length / fatx.cluster_bytes +
                  (length % fatx.cluster_bytes != 0 ? 1u : 0u);
    extents = g_new0(XGridMediaExtent, max_extents > 0 ? max_extents : 1);

    uint32_t current = entry.start;
    uint32_t guard = fatx.max_cluster + 1;
    while (copied < length) {
        uint64_t offset;

        if (current == 0 || guard-- == 0) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX allocation chain ends before the "
                                  "file does");
            goto fail;
        }
        if (!xgrid_fatx_cluster_offset(&fatx, current, &offset, error,
                                       error_size)) {
            goto fail;
        }
        uint32_t take =
            (uint32_t)MIN((uint64_t)fatx.cluster_bytes,
                          (uint64_t)length - copied);
        if (!xgrid_media_read_at(fatx.read, fatx.opaque, fatx.size, offset,
                                 data + copied, take)) {
            xgrid_media_set_error(error, error_size,
                                  "the FATX file data is outside the image");
            goto fail;
        }
        if (extent_count > 0 &&
            extents[extent_count - 1].offset +
                    extents[extent_count - 1].length ==
                offset) {
            extents[extent_count - 1].length += take;
        } else {
            extents[extent_count].offset = offset;
            extents[extent_count].length = take;
            extent_count++;
        }
        copied += take;
        if (copied < length) {
            if (!xgrid_fatx_next_cluster(&fatx, current, &current, error,
                                         error_size)) {
                goto fail;
            }
        }
    }

    *out_data = data;
    *out_length = length;
    if (out_extents != NULL) {
        *out_extents = extents;
    } else {
        g_free(extents);
    }
    if (out_extent_count != NULL) {
        *out_extent_count = extent_count;
    }
    return true;

fail:
    g_free(data);
    g_free(extents);
    return false;
}
