/*
 * XGrid ZArchive reader shared by the block driver and the media worker.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Exposes the disc image stored in a ZArchive, decoding 64 KiB zstd blocks on
 * demand: nothing is extracted. An entry-form archive exposes its largest .iso
 * entry; a file-tree archive is synthesized into an XDVDFS volume (see the
 * synthesizer below). The format facts are pinned by
 * tests/XGrid.Core.Tests/ZarArchiveTests.cs and the media guide.
 *
 * The reader owns its file handle, so a media probe can parse a ZArchive on
 * the worker without the block layer or the main loop.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/bswap.h"
#include <zstd.h>
#include "xgrid-decode-cache.h"
#include "xgrid-iso.h"
#include "xgrid-xdvdfs-image.h"
#include "xgrid-zar-image.h"

#define XGRIDZAR_MAGIC 0x169F52D6u
#define XGRIDZAR_VERSION 0x61BF3A01u
#define XGRIDZAR_FOOTER_SIZE 144u
#define XGRIDZAR_BLOCK_SIZE 65536u
#define XGRIDZAR_ENTRIES_PER_RECORD 16u
#define XGRIDZAR_RECORD_SIZE 40u
#define XGRIDZAR_TREE_ENTRY_SIZE 16u
/* Metadata tables are read whole; a malformed footer must not allocate more. */
#define XGRIDZAR_MAX_SECTION (64u * 1024u * 1024u)

typedef struct XGridZarFileSource {
    uint64_t archive_offset;
} XGridZarFileSource;

struct XGridZarImage {
    FILE *file;
    uint64_t archive_size;
    uint8_t *offset_records;
    uint64_t records_size;
    uint8_t *names;
    uint32_t name_size;
    uint8_t *file_tree;
    uint32_t tree_size;
    uint64_t compressed_offset;
    uint64_t compressed_size;
    uint64_t file_offset;
    uint64_t file_size;
    uint64_t game_offset;
    uint8_t *compressed;
    XGridDecodeCache *cache;
    bool synthesized;
    XGridXdvdfsTree *iso_tree;
    XGridZarFileSource *iso_files;
    uint32_t iso_file_count;
    uint64_t iso_size;
};

static bool zar_iso_build(XGridZarImage *s, Error **errp);
static void zar_iso_free(XGridZarImage *s);
static bool xgridzar_disc_probe_read(void *opaque, uint64_t offset,
                                     void *buffer, size_t size);

static uint32_t zar_be32(const uint8_t *p)
{
    return ldl_be_p(p);
}

static uint64_t zar_be64(const uint8_t *p)
{
    return ldq_be_p(p);
}

static bool zar_read_at(XGridZarImage *s, uint64_t offset, uint64_t size,
                        void *buffer)
{
    if (fseeko(s->file, (off_t)offset, SEEK_SET) != 0) {
        return false;
    }

    return fread(buffer, 1, size, s->file) == size;
}

static bool zar_read_section(XGridZarImage *s, uint64_t offset, uint64_t size,
                             uint8_t **out, Error **errp)
{
    if (size == 0 || size > XGRIDZAR_MAX_SECTION) {
        error_setg(errp, "xgridzar: unsupported section size %" PRIu64, size);
        return false;
    }

    if (offset > s->archive_size || size > s->archive_size - offset) {
        error_setg(errp, "xgridzar: section is outside the archive");
        return false;
    }

    *out = g_malloc(size);
    if (!zar_read_at(s, offset, size, *out)) {
        error_setg(errp, "xgridzar: could not read a %" PRIu64 " byte section",
                   size);
        g_free(*out);
        *out = NULL;
        return false;
    }

    return true;
}

static void zar_entry_name(const XGridZarImage *s, uint32_t name_offset,
                           char *out, size_t out_size)
{
    if (name_offset >= s->name_size || out_size == 0) {
        out[0] = '\0';
        return;
    }

    /* One header byte carries a 7-bit length; the high bit selects the
     * two-byte form (with the upstream quirk that the second byte is read
     * from the header byte again). */
    uint8_t header = s->names[name_offset];
    uint32_t length = header & 0x7Fu;
    uint32_t start;
    if ((header & 0x80u) != 0) {
        if (name_offset + 1 >= s->name_size) {
            out[0] = '\0';
            return;
        }
        length |= (uint32_t)header << 7;
        start = name_offset + 2;
    } else {
        start = name_offset + 1;
    }

    uint32_t available = s->name_size - start;
    if (length > available) {
        length = available;
    }

    if (length >= out_size) {
        length = out_size - 1;
    }

    for (uint32_t i = 0; i < length; i++) {
        out[i] = (char)s->names[start + i];
    }

    out[length] = '\0';
}

static bool zar_name_is_disc(const char *name)
{
    size_t length = strlen(name);
    if (length < 4) {
        return false;
    }

    return strcasecmp(name + length - 4, ".iso") == 0;
}

XGridZarImage *xgrid_zar_image_open(const char *path, Error **errp)
{
    XGridZarImage *s = g_new0(XGridZarImage, 1);
    uint8_t footer[XGRIDZAR_FOOTER_SIZE];
    uint64_t file_length;
    uint64_t total_size;
    uint32_t version;
    uint32_t magic;

    s->file = fopen(path, "rb");
    if (s->file == NULL) {
        error_setg_errno(errp, errno, "xgridzar: cannot open '%s'", path);
        g_free(s);
        return NULL;
    }

    off_t length;

    if (fseeko(s->file, 0, SEEK_END) != 0) {
        error_setg(errp, "xgridzar: cannot size the archive");
        goto fail;
    }

    length = ftello(s->file);
    if (length < 0) {
        error_setg(errp, "xgridzar: cannot size the archive");
        goto fail;
    }
    file_length = (uint64_t)length;
    if (file_length < XGRIDZAR_FOOTER_SIZE) {
        error_setg(errp, "xgridzar: file is too small to be an archive");
        goto fail;
    }

    s->archive_size = file_length;

    if (!zar_read_at(s, file_length - XGRIDZAR_FOOTER_SIZE,
                     XGRIDZAR_FOOTER_SIZE, footer)) {
        error_setg(errp, "xgridzar: could not read the archive footer");
        goto fail;
    }

    magic = zar_be32(footer + 140);
    version = zar_be32(footer + 136);
    total_size = zar_be64(footer + 128);
    if (magic != XGRIDZAR_MAGIC || version != XGRIDZAR_VERSION) {
        error_setg(errp, "xgridzar: not a ZArchive 0.1.2 file");
        goto fail;
    }

    if (total_size != file_length) {
        error_setg(errp,
                   "xgridzar: truncated archive (%" PRIu64 " of %" PRIu64
                   " bytes)",
                   file_length, total_size);
        goto fail;
    }

    s->compressed_offset = zar_be64(footer + 0);
    s->compressed_size = zar_be64(footer + 8);
    uint64_t records_offset = zar_be64(footer + 16);
    s->records_size = zar_be64(footer + 24);
    uint64_t names_offset = zar_be64(footer + 32);
    uint64_t name_size = zar_be64(footer + 40);
    uint64_t tree_offset = zar_be64(footer + 48);
    uint64_t tree_size = zar_be64(footer + 56);

    if (name_size > UINT32_MAX || tree_size > UINT32_MAX) {
        error_setg(errp, "xgridzar: archive section is too large");
        goto fail;
    }

    s->name_size = (uint32_t)name_size;
    s->tree_size = (uint32_t)tree_size;

    if (s->records_size == 0 || s->records_size % XGRIDZAR_RECORD_SIZE != 0 ||
        s->name_size == 0 || s->tree_size < XGRIDZAR_TREE_ENTRY_SIZE ||
        s->tree_size % XGRIDZAR_TREE_ENTRY_SIZE != 0) {
        error_setg(errp, "xgridzar: archive sections are malformed");
        goto fail;
    }

    if (s->compressed_offset > s->archive_size ||
        s->compressed_size > s->archive_size - s->compressed_offset) {
        error_setg(errp, "xgridzar: compressed payload is outside the archive");
        goto fail;
    }

    if (!zar_read_section(s, records_offset, s->records_size,
                          &s->offset_records, errp) ||
        !zar_read_section(s, names_offset, s->name_size, &s->names, errp) ||
        !zar_read_section(s, tree_offset, s->tree_size, &s->file_tree, errp)) {
        goto fail;
    }

    /* Largest .iso entry wins; an archive of loose files has none. */
    bool found = false;
    for (uint32_t i = 0; i < s->tree_size / XGRIDZAR_TREE_ENTRY_SIZE; i++) {
        const uint8_t *entry = s->file_tree + (i * XGRIDZAR_TREE_ENTRY_SIZE);
        uint32_t name_and_type = zar_be32(entry);
        char name[260];
        uint64_t offset;
        uint64_t size;

        if ((name_and_type & 0x80000000u) == 0) {
            continue;
        }

        zar_entry_name(s, name_and_type & 0x7FFFFFFFu, name, sizeof(name));
        offset = zar_be32(entry + 4) |
                 ((uint64_t)(zar_be32(entry + 12) & 0xFFFFu) << 32);
        size = zar_be32(entry + 8) |
               ((uint64_t)(zar_be32(entry + 12) >> 16) << 32);
        if (!zar_name_is_disc(name) || size == 0) {
            continue;
        }

        if (!found || size > s->file_size) {
            s->file_offset = offset;
            s->file_size = size;
            found = true;
        }
    }

    s->cache = xgrid_decode_cache_new(XGRIDZAR_BLOCK_SIZE,
                                      XGRID_DECODE_CACHE_MAX_BLOCKS);
    s->compressed = g_malloc(XGRIDZAR_BLOCK_SIZE + 1);
    if (s->cache == NULL) {
        error_setg(errp, "xgridzar: cannot allocate the block cache");
        goto fail;
    }

    if (!found) {
        if (!zar_iso_build(s, errp)) {
            goto fail;
        }
    } else {
        s->game_offset = xgrid_iso_find_game_offset(xgridzar_disc_probe_read, s,
                                                    s->file_size);
        if (s->game_offset == UINT64_MAX) {
            s->game_offset = 0;
        }
    }

    return s;

fail:
    xgrid_zar_image_close(s);
    return NULL;
}

void xgrid_zar_image_close(XGridZarImage *s)
{
    if (s == NULL) {
        return;
    }

    /*
     * Stop and join the read-ahead worker before releasing its file handle
     * and compressed-block scratch buffer: an in-flight prefetch still uses
     * both through the decode callback.
     */
    xgrid_decode_cache_free(s->cache);
    s->cache = NULL;

    if (s->file != NULL) {
        fclose(s->file);
        s->file = NULL;
    }

    g_free(s->offset_records);
    s->offset_records = NULL;
    g_free(s->names);
    s->names = NULL;
    g_free(s->file_tree);
    s->file_tree = NULL;
    g_free(s->compressed);
    s->compressed = NULL;
    zar_iso_free(s);
    g_free(s);
}

uint64_t xgrid_zar_image_size(const XGridZarImage *s)
{
    if (s == NULL) {
        return 0;
    }

    return s->synthesized ? s->iso_size : s->file_size - s->game_offset;
}

static int xgridzar_read_block(XGridZarImage *s, uint64_t archive_block,
                               uint8_t *out)
{
    uint64_t record_index = archive_block / XGRIDZAR_ENTRIES_PER_RECORD;
    uint32_t sub_index = archive_block % XGRIDZAR_ENTRIES_PER_RECORD;
    const uint8_t *record;
    uint64_t offset;
    uint32_t compressed_size;

    if (record_index >= s->records_size / XGRIDZAR_RECORD_SIZE) {
        return -EIO;
    }

    record = s->offset_records + (record_index * XGRIDZAR_RECORD_SIZE);
    offset = zar_be64(record);
    for (uint32_t i = 0; i < sub_index; i++) {
        uint64_t step = (uint64_t)lduw_be_p(record + 8 + (i * 2)) + 1;

        if (offset > s->compressed_size || step > s->compressed_size - offset) {
            return -EIO;
        }
        offset += step;
    }

    compressed_size = (uint32_t)lduw_be_p(record + 8 + (sub_index * 2)) + 1;
    if (offset > s->compressed_size ||
        compressed_size > s->compressed_size - offset) {
        return -EIO;
    }

    if (!zar_read_at(s, s->compressed_offset + offset, compressed_size,
                     s->compressed)) {
        return -EIO;
    }

    if (compressed_size == XGRIDZAR_BLOCK_SIZE) {
        memcpy(out, s->compressed, XGRIDZAR_BLOCK_SIZE);
        return 0;
    }

    size_t decoded = ZSTD_decompress(out, XGRIDZAR_BLOCK_SIZE, s->compressed,
                                     compressed_size);
    if (ZSTD_isError(decoded) || decoded == 0) {
        return -EIO;
    }

    if (decoded < XGRIDZAR_BLOCK_SIZE) {
        memset(out + decoded, 0, XGRIDZAR_BLOCK_SIZE - decoded);
    }

    return 0;
}

static int xgridzar_decode_block(void *opaque, uint64_t block, uint8_t *out)
{
    return xgridzar_read_block(opaque, block, out);
}

/* Reads logical bytes at an absolute position in the uncompressed stream. */
static int zar_read_bytes(XGridZarImage *s, uint64_t absolute, uint8_t *out,
                          uint32_t length)
{
    while (length > 0) {
        uint64_t block = absolute / XGRIDZAR_BLOCK_SIZE;
        uint32_t within = absolute % XGRIDZAR_BLOCK_SIZE;
        uint32_t chunk = MIN(length, XGRIDZAR_BLOCK_SIZE - within);
        const uint8_t *block_data;
        int ret = xgrid_decode_cache_get(s->cache, xgridzar_decode_block, s,
                                         block, &block_data);
        if (ret < 0) {
            return ret;
        }

        memcpy(out, block_data + within, chunk);
        out += chunk;
        absolute += chunk;
        length -= chunk;
    }

    return 0;
}

/* Probes the entry-form .iso for its XDVDFS game-partition offset. */
static bool xgridzar_disc_probe_read(void *opaque, uint64_t offset,
                                     void *buffer, size_t size)
{
    XGridZarImage *s = opaque;

    if (size > UINT32_MAX) {
        return false;
    }

    return zar_read_bytes(s, s->file_offset + offset, buffer, (uint32_t)size) ==
           0;
}

/*
 * XDVDFS synthesis for file-tree archives.
 *
 * `ZArchiveSharp --iso` stores the game as its files, not as one .iso entry.
 * The guest expects an XDVDFS volume, so the shared synthesizer builds the
 * volume descriptor and directory tables in memory, places each file at a
 * sector boundary and maps guest reads onto the archive's uncompressed
 * extents: nothing is extracted.
 */
#define XGRIDZAR_ISO_MAX_NAME 42u
#define XGRIDZAR_ISO_MAX_DEPTH 64u

typedef struct XGridZarParsedEntry {
    char name[256];
    bool is_dir;
    bool linked;
    uint64_t archive_offset;
    uint32_t file_size;
    uint32_t first_child;
    uint32_t child_count;
} XGridZarParsedEntry;

static uint32_t zar_iso_name_length(const XGridZarImage *s,
                                    uint32_t name_offset)
{
    uint8_t header;
    uint32_t length;

    if (name_offset >= s->name_size) {
        return 0;
    }

    header = s->names[name_offset];
    length = header & 0x7Fu;
    if ((header & 0x80u) != 0) {
        length |= (uint32_t)header << 7;
    }

    return length;
}

static bool zar_iso_parse(XGridZarImage *s, XGridZarParsedEntry **out,
                          uint32_t *out_count, Error **errp)
{
    uint32_t count = s->tree_size / XGRIDZAR_TREE_ENTRY_SIZE;
    XGridZarParsedEntry *entries;

    if (count == 0) {
        error_setg(errp, "xgridzar: the file tree is empty");
        return false;
    }

    entries = g_try_new0(XGridZarParsedEntry, count);
    if (entries == NULL) {
        error_setg(errp, "xgridzar: the file tree is too large");
        return false;
    }

    for (uint32_t i = 0; i < count; i++) {
        const uint8_t *raw = s->file_tree + (i * XGRIDZAR_TREE_ENTRY_SIZE);
        uint32_t name_and_type = zar_be32(raw);
        uint32_t field1 = zar_be32(raw + 4);
        uint32_t field2 = zar_be32(raw + 8);
        uint32_t field3 = zar_be32(raw + 12);
        XGridZarParsedEntry *entry = &entries[i];
        bool is_file = (name_and_type & 0x80000000u) != 0;

        if (i == 0) {
            if (is_file || name_and_type != 0x7FFFFFFFu) {
                error_setg(errp, "xgridzar: unsupported file-tree root");
                g_free(entries);
                return false;
            }
            entry->is_dir = true;
            entry->linked = true;
            entry->first_child = field1;
            entry->child_count = field2;
            continue;
        }

        zar_entry_name(s, name_and_type & 0x7FFFFFFFu, entry->name,
                       sizeof(entry->name));
        uint32_t declared = zar_iso_name_length(s, name_and_type & 0x7FFFFFFFu);
        if (declared == 0 || declared > XGRIDZAR_ISO_MAX_NAME) {
            error_setg(errp,
                       "xgridzar: '%s' exceeds the 42-character XDVDFS "
                       "name limit",
                       entry->name);
            g_free(entries);
            return false;
        }

        if (is_file) {
            uint64_t offset = field1 | ((uint64_t)(field3 & 0xFFFFu) << 32);
            uint64_t size = field2 | ((uint64_t)(field3 >> 16) << 32);
            if (size > UINT32_MAX) {
                error_setg(errp,
                           "xgridzar: '%s' exceeds the 4 GiB XDVDFS "
                           "file limit",
                           entry->name);
                g_free(entries);
                return false;
            }
            entry->archive_offset = offset;
            entry->file_size = (uint32_t)size;
        } else {
            entry->is_dir = true;
            entry->first_child = field1;
            entry->child_count = field2;
            if (entry->first_child > count ||
                entry->child_count > count - entry->first_child) {
                error_setg(errp, "xgridzar: '%s' has an invalid child range",
                           entry->name);
                g_free(entries);
                return false;
            }
        }
    }

    *out = entries;
    *out_count = count;
    return true;
}

static bool zar_iso_add_children(XGridZarImage *s, XGridZarParsedEntry *entries,
                                 uint32_t count, uint32_t first,
                                 uint32_t children, XGridXdvdfsNode *parent,
                                 unsigned depth, Error **errp)
{
    if (depth > XGRIDZAR_ISO_MAX_DEPTH) {
        error_setg(errp, "xgridzar: directory tree is too deep");
        return false;
    }
    if (first > count || children > count - first) {
        error_setg(errp, "xgridzar: directory child range is out of bounds");
        return false;
    }

    for (uint32_t i = 0; i < children; i++) {
        XGridZarParsedEntry *entry = &entries[first + i];

        if (entry->linked) {
            error_setg(errp,
                       "xgridzar: file tree has more than one parent "
                       "for '%s'",
                       entry->name);
            return false;
        }
        entry->linked = true;

        if (entry->is_dir) {
            XGridXdvdfsNode *node = xgrid_xdvdfs_tree_add(
                s->iso_tree, parent, entry->name, true, 0, NULL, errp);
            if (node == NULL ||
                !zar_iso_add_children(s, entries, count, entry->first_child,
                                      entry->child_count, node, depth + 1,
                                      errp)) {
                return false;
            }
        } else {
            XGridZarFileSource *source = &s->iso_files[s->iso_file_count++];
            source->archive_offset = entry->archive_offset;
            if (xgrid_xdvdfs_tree_add(s->iso_tree, parent, entry->name, false,
                                      entry->file_size, source, errp) == NULL) {
                return false;
            }
        }
    }

    return true;
}

static bool zar_iso_build(XGridZarImage *s, Error **errp)
{
    XGridZarParsedEntry *entries = NULL;
    uint32_t count = 0;

    if (!zar_iso_parse(s, &entries, &count, errp)) {
        return false;
    }

    s->iso_tree = xgrid_xdvdfs_tree_new("xgridzar");
    s->iso_files = g_try_new0(XGridZarFileSource, count);
    if (s->iso_files == NULL) {
        error_setg(errp, "xgridzar: the file tree is too large");
        g_free(entries);
        return false;
    }

    bool ok =
        zar_iso_add_children(s, entries, count, entries[0].first_child,
                             entries[0].child_count,
                             xgrid_xdvdfs_tree_root(s->iso_tree), 0, errp) &&
        xgrid_xdvdfs_tree_build(s->iso_tree, errp);
    g_free(entries);
    if (!ok) {
        return false;
    }

    s->iso_size = xgrid_xdvdfs_tree_size(s->iso_tree);
    s->synthesized = true;
    return true;
}

static void zar_iso_free(XGridZarImage *s)
{
    xgrid_xdvdfs_tree_free(s->iso_tree);
    s->iso_tree = NULL;
    s->iso_file_count = 0;
    g_free(s->iso_files);
    s->iso_files = NULL;
}

static int zar_iso_read_file(void *opaque, void *source, uint64_t offset,
                             uint8_t *out, uint32_t length)
{
    XGridZarImage *s = opaque;
    XGridZarFileSource *file = source;

    return zar_read_bytes(s, file->archive_offset + offset, out, length);
}

static int zar_iso_read(XGridZarImage *s, uint64_t offset, uint8_t *out,
                        size_t bytes)
{
    return xgrid_xdvdfs_tree_read(s->iso_tree, offset, out, bytes,
                                  zar_iso_read_file, s);
}

static int zar_entry_read(XGridZarImage *s, uint64_t offset, uint8_t *out,
                          size_t bytes)
{
    uint64_t done = 0;

    while (done < bytes) {
        uint64_t position = s->file_offset + s->game_offset + offset + done;
        uint64_t archive_block = position / XGRIDZAR_BLOCK_SIZE;
        uint32_t within = position % XGRIDZAR_BLOCK_SIZE;
        uint32_t length =
            MIN(bytes - done, (uint64_t)(XGRIDZAR_BLOCK_SIZE - within));
        const uint8_t *block_data;
        int ret = xgrid_decode_cache_get(s->cache, xgridzar_decode_block, s,
                                         archive_block, &block_data);
        if (ret < 0) {
            return ret;
        }

        memcpy(out + done, block_data + within, length);
        done += length;
    }

    return 0;
}

int xgrid_zar_image_read(XGridZarImage *s, uint64_t offset, void *buffer,
                         size_t bytes)
{
    uint64_t size;

    if (s == NULL || (buffer == NULL && bytes != 0)) {
        return -EINVAL;
    }

    size = xgrid_zar_image_size(s);
    if (offset > size || bytes > size - offset) {
        return -EINVAL;
    }

    return s->synthesized ? zar_iso_read(s, offset, buffer, bytes) :
                            zar_entry_read(s, offset, buffer, bytes);
}
