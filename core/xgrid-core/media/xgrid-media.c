/*
 * XGrid media probe parser.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The layout facts are the ones already pinned by the block drivers and the
 * managed oracle: a 2048-byte sector stream, a volume descriptor in sector 32
 * of the game partition, and an AVL directory table whose entries point at
 * contiguous sectors. Only the root executable is resolved, and every read is
 * bounded by the caller's stream length so a corrupt table cannot escape it.
 */

#include "qemu/osdep.h"

#include "xgrid-media.h"
#include "xgrid-media-internal.h"

#define XGRID_MEDIA_SECTOR 2048u
#define XGRID_MEDIA_DESCRIPTOR_SECTOR 32u
#define XGRID_MEDIA_MAGIC "MICROSOFT*XBOX*MEDIA"
#define XGRID_MEDIA_MAGIC_LENGTH 20u
#define XGRID_MEDIA_TRAILING_MAGIC_OFFSET 0x7ECu
#define XGRID_MEDIA_DIRECTORY_HEADER 14u
#define XGRID_MEDIA_NO_CHILD 0xFFFFu
#define XGRID_MEDIA_ATTRIBUTE_DIRECTORY 0x10u
#define XGRID_MEDIA_MAX_DEPTH 32
#define XGRID_MEDIA_MAX_ENTRIES 8192
#define XGRID_MEDIA_MAX_ROOT_TABLE (1u << 20)
#define XGRID_MEDIA_MAX_DIRECTORY_TABLE XGRID_MEDIA_MAX_ROOT_TABLE
#define XGRID_MEDIA_MAX_TREE_DEPTH 64u

#define XGRID_XBE_MAGIC XGRID_MEDIA_XBE_MAGIC
#define XGRID_XBE_MIN_HEADERS XGRID_MEDIA_XBE_MIN_HEADERS
#define XGRID_XBE_MAX_HEADERS XGRID_MEDIA_XBE_MAX_HEADERS

#define XGRID_XBE_OFFSET_BASE 0x104u
#define XGRID_XBE_OFFSET_HEADERS_SIZE 0x108u
#define XGRID_XBE_OFFSET_IMAGE_SIZE 0x10Cu
#define XGRID_XBE_OFFSET_TIMESTAMP 0x114u
#define XGRID_XBE_OFFSET_CERTIFICATE 0x118u

#define XGRID_XBE_CERT_OFFSET_TITLE_ID 0x08u
#define XGRID_XBE_CERT_OFFSET_TITLE_NAME 0x0Cu
#define XGRID_XBE_CERT_OFFSET_ALLOWED_MEDIA 0x9Cu
#define XGRID_XBE_CERT_OFFSET_GAME_REGION 0xA0u
#define XGRID_XBE_CERT_OFFSET_DISC_NUMBER 0xA8u
#define XGRID_XBE_CERT_OFFSET_VERSION 0xACu
#define XGRID_XBE_CERT_MIN_SIZE 0xB0u
#define XGRID_XBE_TITLE_NAME_UNITS 40u

/*
 * Game-partition offsets, in probe order: optimized XISO first, then the
 * retail XGD layouts (XGD2, XGD3, XGD2 hybrid, XGD1). These match
 * block/xgrid-iso.c.
 */
static const uint64_t xgrid_media_offsets[] = {
    0x00000000ull,
    0x0FD90000ull,
    0x02080000ull,
    0x89D80000ull,
    0x18300000ull,
};

static bool xgrid_media_read_sectors(XGridMediaReadFn read, void *opaque,
                                     uint64_t limit, uint32_t sector,
                                     uint32_t count, void *buffer)
{
    uint64_t offset = (uint64_t)sector * XGRID_MEDIA_SECTOR;

    /* Every caller reads at most one padded directory table. */
    if (count == 0 ||
        count > XGRID_MEDIA_MAX_ROOT_TABLE / XGRID_MEDIA_SECTOR + 1u) {
        return false;
    }

    return xgrid_media_read_at(read, opaque, limit, offset, buffer,
                               (size_t)count * XGRID_MEDIA_SECTOR);
}

static void xgrid_media_store_utf8(char *output, size_t capacity,
                                   size_t *used, uint32_t codepoint)
{
    uint8_t bytes[4];
    size_t length;
    size_t i;

    if (codepoint <= 0x7Fu) {
        bytes[0] = (uint8_t)codepoint;
        length = 1;
    } else if (codepoint <= 0x7FFu) {
        bytes[0] = (uint8_t)(0xC0u | (codepoint >> 6));
        bytes[1] = (uint8_t)(0x80u | (codepoint & 0x3Fu));
        length = 2;
    } else if (codepoint <= 0xFFFFu) {
        bytes[0] = (uint8_t)(0xE0u | (codepoint >> 12));
        bytes[1] = (uint8_t)(0x80u | ((codepoint >> 6) & 0x3Fu));
        bytes[2] = (uint8_t)(0x80u | (codepoint & 0x3Fu));
        length = 3;
    } else {
        bytes[0] = (uint8_t)(0xF0u | (codepoint >> 18));
        bytes[1] = (uint8_t)(0x80u | ((codepoint >> 12) & 0x3Fu));
        bytes[2] = (uint8_t)(0x80u | ((codepoint >> 6) & 0x3Fu));
        bytes[3] = (uint8_t)(0x80u | (codepoint & 0x3Fu));
        length = 4;
    }

    if (length > capacity - 1 - *used) {
        return;
    }

    for (i = 0; i < length; i++) {
        output[(*used)++] = (char)bytes[i];
    }
}

/*
 * Decodes the certificate's fixed 40-unit UTF-16LE name. A lone surrogate is
 * skipped; trailing spaces are trimmed, matching the managed oracle.
 */
static void xgrid_media_decode_title_name(const uint8_t *source, char *output,
                                          size_t capacity, uint32_t *length)
{
    size_t used = 0;
    size_t index = 0;

    capacity = MIN(capacity, XGRID_MEDIA_TITLE_NAME_MAX);
    while (index < XGRID_XBE_TITLE_NAME_UNITS) {
        uint32_t code = xgrid_media_read_u16(source + index * 2);

        index++;
        if (code == 0) {
            break;
        }

        if (code >= 0xD800u && code <= 0xDBFFu &&
            index < XGRID_XBE_TITLE_NAME_UNITS) {
            uint32_t low = xgrid_media_read_u16(source + index * 2);

            if (low >= 0xDC00u && low <= 0xDFFFu) {
                code = 0x10000u + ((code - 0xD800u) << 10) +
                       (low - 0xDC00u);
                index++;
            } else {
                continue;
            }
        } else if (code >= 0xDC00u && code <= 0xDFFFu) {
            continue;
        }

        xgrid_media_store_utf8(output, capacity, &used, code);
    }

    while (used > 0 && output[used - 1] == ' ') {
        used--;
    }

    output[used] = '\0';
    if (length != NULL) {
        *length = (uint32_t)used;
    }
}

void xgrid_media_info_init(XGridMediaInfo *info)
{
    if (info == NULL) {
        return;
    }

    memset(info, 0, sizeof(*info));
    info->version = XGRID_MEDIA_INFO_VERSION;
    info->format = XGRID_MEDIA_FORMAT_UNKNOWN;
}

const char *xgrid_media_format_name(uint32_t format)
{
    switch (format) {
    case XGRID_MEDIA_FORMAT_XBE:
        return "xbe";
    case XGRID_MEDIA_FORMAT_ISO:
        return "iso";
    case XGRID_MEDIA_FORMAT_XISO:
        return "xiso";
    case XGRID_MEDIA_FORMAT_CHD:
        return "chd";
    case XGRID_MEDIA_FORMAT_CCI:
        return "cci";
    case XGRID_MEDIA_FORMAT_ZAR:
        return "zar";
    case XGRID_MEDIA_FORMAT_RAW:
        return "raw";
    case XGRID_MEDIA_FORMAT_FOLDER:
        return "folder";
    case XGRID_MEDIA_FORMAT_UNKNOWN:
    default:
        return "unknown";
    }
}

void xgrid_media_listing_init(XGridMediaListing *listing, uint32_t format)
{
    if (listing == NULL) {
        return;
    }

    memset(listing, 0, sizeof(*listing));
    listing->version = XGRID_MEDIA_INFO_VERSION;
    listing->format = format;
    listing->filesystem = XGRID_MEDIA_FS_UNKNOWN;
}

const char *xgrid_media_filesystem_name(uint32_t filesystem)
{
    switch (filesystem) {
    case XGRID_MEDIA_FS_XDVDFS:
        return "xdvdfs";
    case XGRID_MEDIA_FS_FATX:
        return "fatx";
    case XGRID_MEDIA_FS_UNKNOWN:
    default:
        return "unknown";
    }
}

bool xgrid_media_parse_xbe_headers(const uint8_t *headers, size_t size,
                                   XGridMediaInfo *info, char *error,
                                   size_t error_size)
{
    uint32_t base;
    uint32_t headers_size;
    uint32_t certificate;
    uint32_t certificate_offset;
    const uint8_t *cert;

    if (headers == NULL || info == NULL || size < XGRID_XBE_MIN_HEADERS) {
        xgrid_media_set_error(error, error_size,
                              "the executable is shorter than an XBE header");
        return false;
    }

    if (xgrid_media_read_u32(headers) != XGRID_XBE_MAGIC) {
        xgrid_media_set_error(error, error_size,
                              "the executable is not an XBE image");
        return false;
    }

    base = xgrid_media_read_u32(headers + XGRID_XBE_OFFSET_BASE);
    headers_size = xgrid_media_read_u32(headers +
                                        XGRID_XBE_OFFSET_HEADERS_SIZE);
    if (headers_size < XGRID_XBE_MIN_HEADERS || headers_size > size ||
        headers_size > XGRID_XBE_MAX_HEADERS) {
        xgrid_media_set_error(error, error_size,
                              "the XBE headers extend past the file");
        return false;
    }

    certificate = xgrid_media_read_u32(headers + XGRID_XBE_OFFSET_CERTIFICATE);
    if (certificate < base) {
        xgrid_media_set_error(error, error_size,
                              "the XBE certificate address is invalid");
        return false;
    }

    certificate_offset = certificate - base;
    if (certificate_offset > headers_size ||
        headers_size - certificate_offset < XGRID_XBE_CERT_MIN_SIZE) {
        xgrid_media_set_error(error, error_size,
                              "the XBE certificate extends past the headers");
        return false;
    }

    cert = headers + certificate_offset;
    info->title_id = xgrid_media_read_u32(cert +
                                          XGRID_XBE_CERT_OFFSET_TITLE_ID);
    xgrid_media_decode_title_name(
        cert + XGRID_XBE_CERT_OFFSET_TITLE_NAME, info->title_name,
        sizeof(info->title_name), &info->title_name_length);
    info->allowed_media =
        xgrid_media_read_u32(cert + XGRID_XBE_CERT_OFFSET_ALLOWED_MEDIA);
    info->game_region =
        xgrid_media_read_u32(cert + XGRID_XBE_CERT_OFFSET_GAME_REGION);
    info->disc_number =
        xgrid_media_read_u32(cert + XGRID_XBE_CERT_OFFSET_DISC_NUMBER);
    info->certificate_version =
        xgrid_media_read_u32(cert + XGRID_XBE_CERT_OFFSET_VERSION);
    info->image_size =
        xgrid_media_read_u32(headers + XGRID_XBE_OFFSET_IMAGE_SIZE);
    info->image_timestamp =
        xgrid_media_read_u32(headers + XGRID_XBE_OFFSET_TIMESTAMP);

    if (info->disc_number != 0 && info->disc_number != UINT32_MAX) {
        info->flags |= XGRID_MEDIA_FLAG_MULTI_DISC;
    }

    return true;
}

static bool xgrid_media_read_volume(const uint8_t *table, size_t table_size,
                                    uint32_t offset, const char *name,
                                    int depth, int *budget,
                                    uint32_t *start_sector,
                                    uint32_t *file_size)
{
    uint16_t left;
    uint16_t right;
    uint32_t start;
    uint32_t size;
    uint8_t attributes;
    uint8_t name_length;

    if (depth > XGRID_MEDIA_MAX_DEPTH || *budget <= 0 ||
        offset > table_size ||
        table_size - offset < XGRID_MEDIA_DIRECTORY_HEADER) {
        return false;
    }

    (*budget)--;
    left = xgrid_media_read_u16(table + offset);
    if (left == XGRID_MEDIA_NO_CHILD) {
        uint32_t padded = offset +
                          (XGRID_MEDIA_SECTOR - offset % XGRID_MEDIA_SECTOR);

        if (padded <= offset) {
            return false;
        }
        return xgrid_media_read_volume(table, table_size, padded, name,
                                       depth + 1, budget, start_sector,
                                       file_size);
    }

    right = xgrid_media_read_u16(table + offset + 2);
    start = xgrid_media_read_u32(table + offset + 4);
    size = xgrid_media_read_u32(table + offset + 8);
    attributes = table[offset + 12];
    name_length = table[offset + 13];

    /* The all-zero header is the empty-directory sentinel. */
    if (left == 0 && right == 0 && start == 0 && size == 0 &&
        attributes == 0 && name_length == 0) {
        return false;
    }

    if (name_length > table_size - offset - XGRID_MEDIA_DIRECTORY_HEADER) {
        return false;
    }

    if (left != 0 &&
        xgrid_media_read_volume(table, table_size, (uint32_t)left * 4u,
                                name, depth + 1, budget, start_sector,
                                file_size)) {
        return true;
    }

    if (name_length == strlen(name) &&
        g_ascii_strncasecmp((const char *)table + offset +
                                XGRID_MEDIA_DIRECTORY_HEADER,
                            name, name_length) == 0 &&
        (attributes & XGRID_MEDIA_ATTRIBUTE_DIRECTORY) == 0) {
        *start_sector = start;
        *file_size = size;
        return true;
    }

    return right != 0 &&
           xgrid_media_read_volume(table, table_size, (uint32_t)right * 4u,
                                   name, depth + 1, budget, start_sector,
                                   file_size);
}

/*
 * Reads the XDVDFS volume descriptor at @p base. A missing magic is not an
 * error and leaves @p error empty; a present but invalid descriptor sets it.
 */
static bool xgrid_media_find_root(XGridMediaReadFn read, void *opaque,
                                  uint64_t size, uint64_t base,
                                  uint32_t *root_sector, uint32_t *root_size,
                                  char *error, size_t error_size)
{
    uint8_t descriptor[XGRID_MEDIA_SECTOR];

    if (!xgrid_media_read_sectors(
            read, opaque, size,
            (uint32_t)(base / XGRID_MEDIA_SECTOR) +
                XGRID_MEDIA_DESCRIPTOR_SECTOR,
            1, descriptor) ||
        memcmp(descriptor, XGRID_MEDIA_MAGIC, XGRID_MEDIA_MAGIC_LENGTH) != 0 ||
        memcmp(descriptor + XGRID_MEDIA_TRAILING_MAGIC_OFFSET,
               XGRID_MEDIA_MAGIC, XGRID_MEDIA_MAGIC_LENGTH) != 0) {
        return false;
    }

    *root_sector = xgrid_media_read_u32(descriptor + 20);
    *root_size = xgrid_media_read_u32(descriptor + 24);
    if (*root_sector == 0 || *root_size == 0 ||
        *root_size > XGRID_MEDIA_MAX_DIRECTORY_TABLE) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS volume descriptor is invalid");
        return false;
    }

    return true;
}

static bool xgrid_media_probe_offset(XGridMediaReadFn read, void *opaque,
                                     uint64_t size, uint64_t base,
                                     XGridMediaInfo *info, char *error,
                                     size_t error_size)
{
    uint8_t *table = NULL;
    uint8_t header[XGRID_XBE_MIN_HEADERS];
    uint8_t *headers = NULL;
    uint32_t root_sector;
    uint32_t root_size;
    uint32_t table_sectors;
    uint32_t start_sector;
    uint32_t file_size;
    uint32_t headers_size;
    uint64_t file_offset;
    int budget = XGRID_MEDIA_MAX_ENTRIES;
    bool ok = false;

    if (!xgrid_media_find_root(read, opaque, size, base, &root_sector,
                               &root_size, error, error_size)) {
        return false;
    }

    table_sectors = (root_size + XGRID_MEDIA_SECTOR - 1) / XGRID_MEDIA_SECTOR;
    table = g_malloc((size_t)table_sectors * XGRID_MEDIA_SECTOR);
    if (!xgrid_media_read_sectors(read, opaque, size,
                                  (uint32_t)(base / XGRID_MEDIA_SECTOR) +
                                      root_sector,
                                  table_sectors, table)) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS root table is outside the image");
        goto out;
    }

    if (!xgrid_media_read_volume(table, (size_t)table_sectors *
                                             XGRID_MEDIA_SECTOR,
                                 0, "default.xbe", 0, &budget, &start_sector,
                                 &file_size)) {
        xgrid_media_set_error(error, error_size,
                              "default.xbe is missing from the root directory");
        goto out;
    }

    /*
     * The directory entry describes the whole executable, which is routinely
     * several megabytes; only the declared header block is read into memory.
     */
    if (file_size < XGRID_XBE_MIN_HEADERS) {
        xgrid_media_set_error(error, error_size,
                              "default.xbe has an invalid size");
        goto out;
    }

    file_offset = base + (uint64_t)start_sector * XGRID_MEDIA_SECTOR;
    if (!xgrid_media_read_at(read, opaque, size, file_offset, header,
                             sizeof(header))) {
        xgrid_media_set_error(error, error_size,
                              "default.xbe is outside the image");
        goto out;
    }

    if (xgrid_media_read_u32(header) != XGRID_XBE_MAGIC) {
        xgrid_media_set_error(error, error_size,
                              "default.xbe is not an XBE image");
        goto out;
    }

    headers_size = xgrid_media_read_u32(header + XGRID_XBE_OFFSET_HEADERS_SIZE);
    if (headers_size < XGRID_XBE_MIN_HEADERS ||
        headers_size > file_size || headers_size > XGRID_XBE_MAX_HEADERS) {
        xgrid_media_set_error(error, error_size,
                              "default.xbe has invalid headers");
        goto out;
    }

    headers = g_malloc(headers_size);
    if (!xgrid_media_read_at(read, opaque, size, file_offset, headers,
                             headers_size) ||
        !xgrid_media_parse_xbe_headers(headers, headers_size, info, error,
                                       error_size)) {
        goto out;
    }

    ok = true;

out:
    g_free(headers);
    g_free(table);
    return ok;
}

bool xgrid_media_probe_stream(XGridMediaReadFn read, void *opaque,
                              uint64_t size, uint32_t format,
                              XGridMediaInfo *info, char *error,
                              size_t error_size)
{
    char last_error[256] = "";
    bool saw_volume = false;

    if (read == NULL || info == NULL) {
        xgrid_media_set_error(error, error_size, "invalid probe arguments");
        return false;
    }

    xgrid_media_info_init(info);
    info->format = format;
    info->source_size = size;

    for (size_t i = 0; i < G_N_ELEMENTS(xgrid_media_offsets); i++) {
        uint64_t base = xgrid_media_offsets[i];
        char offset_error[256] = "";

        if (base > size) {
            continue;
        }

        if (xgrid_media_probe_offset(read, opaque, size, base, info,
                                     offset_error, sizeof(offset_error))) {
            info->partition_offset = (uint32_t)base;
            if (base != 0) {
                info->flags |= XGRID_MEDIA_FLAG_LEADING_PARTITION;
            }
            return true;
        }

        if (offset_error[0] != '\0') {
            saw_volume = true;
            snprintf(last_error, sizeof(last_error), "%s", offset_error);
            xgrid_media_info_init(info);
            info->format = format;
            info->source_size = size;
        }
    }

    if (saw_volume) {
        xgrid_media_set_error(error, error_size, last_error);
    } else {
        xgrid_media_set_error(error, error_size,
                              "no Xbox media volume was found");
    }

    return false;
}

typedef struct XGridMediaTable {
    const uint8_t *data;
    size_t size;
} XGridMediaTable;

static void xgrid_media_latin1_to_utf8(const uint8_t *source, size_t length,
                                       char *output, size_t capacity)
{
    size_t used = 0;

    if (capacity == 0) {
        return;
    }

    for (size_t i = 0; i < length; i++) {
        uint32_t code = source[i];

        if (code < 0x80u) {
            if (used + 1 >= capacity) {
                break;
            }
            output[used++] = (char)code;
        } else {
            if (used + 2 >= capacity) {
                break;
            }
            output[used++] = (char)(0xC0u | (code >> 6));
            output[used++] = (char)(0x80u | (code & 0x3Fu));
        }
    }

    output[used] = '\0';
}

static bool xgrid_media_xdvdfs_walk_node(const XGridMediaTable *table,
                                         uint32_t offset, bool root,
                                         unsigned depth,
                                         XGridMediaEntryFn visit,
                                         void *opaque, int *budget,
                                         bool *stopped, char *error,
                                         size_t error_size)
{
    XGridMediaEntry entry;
    uint16_t left;
    uint16_t right;
    uint8_t name_length;

    if (!root && offset == 0) {
        return true;
    }

    if (depth > XGRID_MEDIA_MAX_TREE_DEPTH) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory tree is too deep");
        return false;
    }

    if (*budget <= 0 || offset > table->size ||
        table->size - offset < XGRID_MEDIA_DIRECTORY_HEADER) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory table is invalid");
        return false;
    }

    (*budget)--;
    left = xgrid_media_read_u16(table->data + offset);
    if (left == XGRID_MEDIA_NO_CHILD) {
        uint32_t padded = offset +
                          (XGRID_MEDIA_SECTOR - offset % XGRID_MEDIA_SECTOR);
        if (padded <= offset) {
            xgrid_media_set_error(error, error_size,
                                  "the XDVDFS directory table is invalid");
            return false;
        }
        return xgrid_media_xdvdfs_walk_node(table, padded, false, depth + 1,
                                            visit, opaque, budget, stopped,
                                            error, error_size);
    }

    right = xgrid_media_read_u16(table->data + offset + 2);
    name_length = table->data[offset + 13];

    if (name_length > table->size - offset - XGRID_MEDIA_DIRECTORY_HEADER) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory entry is invalid");
        return false;
    }

    if (!xgrid_media_xdvdfs_walk_node(table, (uint32_t)left * 4u, false,
                                      depth + 1, visit, opaque, budget,
                                      stopped, error, error_size)) {
        return false;
    }

    if (*stopped) {
        return true;
    }

    /* The all-zero header is the empty-directory sentinel. */
    if (name_length > 0) {
        memset(&entry, 0, sizeof(entry));
        entry.attributes = table->data[offset + 12];
        entry.start = xgrid_media_read_u32(table->data + offset + 4);
        entry.size = xgrid_media_read_u32(table->data + offset + 8);
        entry.is_directory =
            (entry.attributes & XGRID_MEDIA_ATTRIBUTE_DIRECTORY) != 0;
        xgrid_media_latin1_to_utf8(
            table->data + offset + XGRID_MEDIA_DIRECTORY_HEADER, name_length,
            entry.name, sizeof(entry.name));

        if (!visit(opaque, &entry)) {
            *stopped = true;
            return true;
        }
    }

    if (*stopped) {
        return true;
    }

    return xgrid_media_xdvdfs_walk_node(table, (uint32_t)right * 4u, false,
                                        depth + 1, visit, opaque, budget,
                                        stopped, error, error_size);
}

static bool xgrid_media_xdvdfs_walk(XGridMediaReadFn read, void *opaque,
                                    uint64_t size, uint64_t base,
                                    uint32_t sector, uint32_t table_size,
                                    XGridMediaEntryFn visit,
                                    void *visitor_opaque, char *error,
                                    size_t error_size)
{
    XGridMediaTable table;
    uint8_t *data;
    uint32_t table_sectors;
    uint64_t absolute;
    int budget = XGRID_MEDIA_MAX_ENTRIES;
    bool stopped = false;
    bool ok;

    if (table_size == 0 ||
        table_size > XGRID_MEDIA_MAX_DIRECTORY_TABLE) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory size is invalid");
        return false;
    }

    absolute = base / XGRID_MEDIA_SECTOR + sector;
    table_sectors = (table_size + XGRID_MEDIA_SECTOR - 1) / XGRID_MEDIA_SECTOR;
    if (absolute > UINT32_MAX ||
        (absolute + table_sectors) * XGRID_MEDIA_SECTOR > size) {
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory table is outside the image");
        return false;
    }

    data = g_malloc((size_t)table_sectors * XGRID_MEDIA_SECTOR);
    if (!xgrid_media_read_sectors(read, opaque, size, (uint32_t)absolute,
                                  table_sectors, data)) {
        g_free(data);
        xgrid_media_set_error(error, error_size,
                              "the XDVDFS directory table is outside the image");
        return false;
    }

    table.data = data;
    table.size = (size_t)table_sectors * XGRID_MEDIA_SECTOR;
    ok = xgrid_media_xdvdfs_walk_node(&table, 0, true, 0, visit,
                                      visitor_opaque, &budget, &stopped,
                                      error, error_size);
    g_free(data);
    return ok;
}

static bool xgrid_media_xdvdfs_pick(XGridMediaReadFn read, void *opaque,
                                    uint64_t size, uint64_t base,
                                    uint32_t sector, uint32_t table_size,
                                    int32_t index, XGridMediaEntry *entry,
                                    char *error, size_t error_size)
{
    XGridMediaPicker picker = {
        .index = index,
    };

    if (!xgrid_media_xdvdfs_walk(read, opaque, size, base, sector, table_size,
                                 xgrid_media_pick_visit, &picker, error,
                                 error_size)) {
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

static bool xgrid_media_browse_xdvdfs(XGridMediaReadFn read, void *opaque,
                                      uint64_t size, uint64_t base,
                                      uint32_t root_sector,
                                      uint32_t root_size,
                                      const int32_t *indices, uint32_t depth,
                                      XGridMediaEntryFn visit,
                                      void *visitor_opaque,
                                      XGridMediaListing *listing, char *error,
                                      size_t error_size)
{
    XGridMediaVisitor listing_visitor = {
        .listing = listing,
        .visit = visit,
        .opaque = visitor_opaque,
    };
    uint32_t sector = root_sector;
    uint32_t table_size = root_size;

    for (uint32_t i = 0; i < depth; i++) {
        XGridMediaEntry entry;

        if (!xgrid_media_xdvdfs_pick(read, opaque, size, base, sector,
                                     table_size, indices[i], &entry, error,
                                     error_size)) {
            return false;
        }

        if (!entry.is_directory) {
            xgrid_media_set_error(error, error_size,
                                  "the media entry is not a directory");
            return false;
        }

        if (entry.size == 0 ||
            entry.size > XGRID_MEDIA_MAX_DIRECTORY_TABLE) {
            xgrid_media_set_error(error, error_size,
                                  "the XDVDFS directory size is invalid");
            return false;
        }

        sector = entry.start;
        table_size = (uint32_t)entry.size;
    }

    return xgrid_media_xdvdfs_walk(read, opaque, size, base, sector, table_size,
                                   xgrid_media_listing_visit, &listing_visitor,
                                   error, error_size);
}

bool xgrid_media_browse_stream(XGridMediaReadFn read, void *opaque,
                               uint64_t size, uint32_t format,
                               const int32_t *indices, uint32_t depth,
                               XGridMediaEntryFn visit, void *visitor_opaque,
                               XGridMediaListing *listing, char *error,
                               size_t error_size)
{
    char last_error[256] = "";
    uint8_t magic[4];
    bool saw_volume = false;

    if (read == NULL || visit == NULL || listing == NULL ||
        (depth > 0 && indices == NULL)) {
        xgrid_media_set_error(error, error_size, "invalid browse arguments");
        return false;
    }

    if (depth > XGRID_MEDIA_MAX_BROWSE_DEPTH) {
        xgrid_media_set_error(error, error_size,
                              "the media directory path is too deep");
        return false;
    }

    for (uint32_t i = 0; i < depth; i++) {
        if (indices[i] < 0) {
            xgrid_media_set_error(error, error_size,
                                  "the media directory index is invalid");
            return false;
        }
    }

    xgrid_media_listing_init(listing, format);
    listing->source_size = size;

    if (size >= XGRID_MEDIA_FATX_SECTOR &&
        xgrid_media_read_at(read, opaque, size, 0, magic, sizeof(magic)) &&
        xgrid_media_read_u32(magic) == XGRID_MEDIA_FATX_MAGIC) {
        listing->filesystem = XGRID_MEDIA_FS_FATX;
        listing->partition_offset = 0;
        return xgrid_media_browse_fatx(read, opaque, size, indices, depth,
                                       visit, visitor_opaque, listing, error,
                                       error_size);
    }

    for (size_t i = 0; i < G_N_ELEMENTS(xgrid_media_offsets); i++) {
        uint64_t base = xgrid_media_offsets[i];
        char offset_error[256] = "";
        uint32_t root_sector;
        uint32_t root_size;

        if (base > size) {
            continue;
        }

        if (xgrid_media_find_root(read, opaque, size, base, &root_sector,
                                  &root_size, offset_error,
                                  sizeof(offset_error))) {
            listing->filesystem = XGRID_MEDIA_FS_XDVDFS;
            listing->partition_offset = (uint32_t)base;
            if (base != 0) {
                listing->flags |= XGRID_MEDIA_FLAG_LEADING_PARTITION;
            }
            return xgrid_media_browse_xdvdfs(
                read, opaque, size, base, root_sector, root_size, indices,
                depth, visit, visitor_opaque, listing, error, error_size);
        }

        if (offset_error[0] != '\0') {
            saw_volume = true;
            snprintf(last_error, sizeof(last_error), "%s", offset_error);
        }
    }

    if (saw_volume) {
        xgrid_media_set_error(error, error_size, last_error);
    } else {
        xgrid_media_set_error(error, error_size,
                              "no Xbox media filesystem was found");
    }

    return false;
}

static void xgrid_media_json_escape(GString *out, const char *text)
{
    const unsigned char *p = (const unsigned char *)text;

    while (*p != '\0') {
        switch (*p) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (*p < 0x20u) {
                g_string_append_printf(out, "\\u%04x", *p);
            } else {
                g_string_append_c(out, (char)*p);
            }
            break;
        }
        p++;
    }
}

char *xgrid_media_info_to_json(const XGridMediaInfo *info, size_t *length)
{
    GString *out;

    if (info == NULL) {
        return NULL;
    }

    out = g_string_new("{\"version\":");
    g_string_append_printf(
        out,
        "%u,\"ok\":true,\"format\":\"%s\",\"streamSize\":%" G_GUINT64_FORMAT
        ",\"partitionOffset\":%u,\"leadingPartition\":%s,"
        "\"titleId\":%u,\"titleName\":\"",
        info->version, xgrid_media_format_name(info->format),
        info->source_size, info->partition_offset,
        (info->flags & XGRID_MEDIA_FLAG_LEADING_PARTITION) != 0 ? "true"
                                                                : "false",
        info->title_id);
    xgrid_media_json_escape(out, info->title_name);
    g_string_append_printf(
        out,
        "\",\"gameRegion\":%u,\"certificateVersion\":%u,\"discNumber\":%u,"
        "\"multiDisc\":%s,\"allowedMedia\":%u,\"imageTimestamp\":%u,"
        "\"imageSize\":%u}",
        info->game_region, info->certificate_version, info->disc_number,
        (info->flags & XGRID_MEDIA_FLAG_MULTI_DISC) != 0 ? "true" : "false",
        info->allowed_media, info->image_timestamp, info->image_size);

    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}

char *xgrid_media_error_to_json(const char *error, size_t *length)
{
    GString *out = g_string_new(NULL);

    g_string_append_printf(out, "{\"version\":%u,\"ok\":false,\"error\":\"",
                           XGRID_MEDIA_INFO_VERSION);

    xgrid_media_json_escape(out, error != NULL ? error : "media probe failed");
    g_string_append(out, "\"}");

    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}

char *xgrid_media_listing_to_json(const XGridMediaListing *listing,
                                  const XGridMediaEntry *entries,
                                  size_t *length)
{
    GString *out;

    if (listing == NULL || (listing->count > 0 && entries == NULL)) {
        return NULL;
    }

    out = g_string_new("{\"version\":");
    g_string_append_printf(
        out,
        "%u,\"ok\":true,\"format\":\"%s\",\"fileSystem\":\"%s\","
        "\"streamSize\":%" G_GUINT64_FORMAT ",\"partitionOffset\":%u,"
        "\"leadingPartition\":%s,\"count\":%u,\"truncated\":%s,"
        "\"entries\":[",
        listing->version, xgrid_media_format_name(listing->format),
        xgrid_media_filesystem_name(listing->filesystem),
        listing->source_size, listing->partition_offset,
        (listing->flags & XGRID_MEDIA_FLAG_LEADING_PARTITION) != 0 ? "true"
                                                                   : "false",
        listing->count, listing->truncated ? "true" : "false");

    for (uint32_t i = 0; i < listing->count; i++) {
        const XGridMediaEntry *entry = &entries[i];

        if (i > 0) {
            g_string_append_c(out, ',');
        }

        g_string_append(out, "{\"name\":\"");
        xgrid_media_json_escape(out, entry->name);
        g_string_append_printf(out,
                               "\",\"attributes\":%u,\"size\":%"
                               G_GUINT64_FORMAT ",\"start\":%u,"
                               "\"directory\":%s}",
                               entry->attributes, entry->size, entry->start,
                               entry->is_directory ? "true" : "false");
    }

    g_string_append(out, "]}");

    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}
