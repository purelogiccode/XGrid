/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - media probe and
 * browse.
 *
 * Format handling follows core/xgrid-core/media/xgrid-media.c and
 * xgrid-media-fatx.c (GPL-2.0-or-later, same project), adapted to the
 * dependency-free host.
 */
#include "xgrid2_media.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define MEDIA_VERSION 1u
#define MEDIA_XBE_MAGIC 0x48454258u
#define MEDIA_XBE_MIN_HEADERS 0x178u
#define MEDIA_XBE_MAX_HEADERS (1u << 20)
#define MEDIA_XBE_OFFSET_BASE 0x104u
#define MEDIA_XBE_OFFSET_HEADERS_SIZE 0x108u
#define MEDIA_XBE_OFFSET_IMAGE_SIZE 0x10Cu
#define MEDIA_XBE_OFFSET_TIMESTAMP 0x114u
#define MEDIA_XBE_OFFSET_CERTIFICATE 0x118u
#define MEDIA_XBE_CERT_OFFSET_TITLE_ID 0x08u
#define MEDIA_XBE_CERT_OFFSET_TITLE_NAME 0x0Cu
#define MEDIA_XBE_CERT_OFFSET_ALLOWED_MEDIA 0x9Cu
#define MEDIA_XBE_CERT_OFFSET_GAME_REGION 0xA0u
#define MEDIA_XBE_CERT_OFFSET_DISC_NUMBER 0xA8u
#define MEDIA_XBE_CERT_OFFSET_VERSION 0xACu
#define MEDIA_XBE_CERT_MIN_SIZE 0xB0u
#define MEDIA_XBE_TITLE_NAME_UNITS 40u

#define MEDIA_SECTOR 2048u
#define MEDIA_DESCRIPTOR_SECTOR 32u
#define MEDIA_MAGIC "MICROSOFT*XBOX*MEDIA"
#define MEDIA_MAGIC_LENGTH 20u
#define MEDIA_TRAILING_MAGIC_OFFSET 0x7ECu
#define MEDIA_DIRECTORY_HEADER 14u
#define MEDIA_NO_CHILD 0xFFFFu
#define MEDIA_ATTRIBUTE_DIRECTORY 0x10u
#define MEDIA_MAX_DEPTH 32
#define MEDIA_MAX_TREE_DEPTH 64u
#define MEDIA_MAX_ENTRIES 8192
#define MEDIA_MAX_TABLE (1u << 20)
#define MEDIA_MAX_LIST_ENTRIES 4096u

#define MEDIA_FATX_MAGIC 0x58544146u
#define MEDIA_FATX_SECTOR 512u
#define MEDIA_FATX_SUPERBLOCK_SECTORS 8u
#define MEDIA_FATX_SUPERBLOCK_BYTES \
    (MEDIA_FATX_SUPERBLOCK_SECTORS * MEDIA_FATX_SECTOR)
#define MEDIA_FATX_ENTRY_SIZE 64u
#define MEDIA_FATX_MAX_NAME 42u
#define MEDIA_FATX_ATTRIBUTE_MASK 0x37u
#define MEDIA_FATX_DIRECTORY_END 0xFFu
#define MEDIA_FATX_NAME_FIRST 2u
#define MEDIA_FATX_START_OFFSET 44u
#define MEDIA_FATX_SIZE_OFFSET 48u
#define MEDIA_FATX_MAX_FILE_SIZE 2000000000u
#define MEDIA_FATX_MAX_CLUSTER_SECTORS 256u
#define MEDIA_FATX_FAT_ALIGNMENT_BYTES 4096u
#define MEDIA_FATX_WIDE_THRESHOLD 0xFFF0u

#define MEDIA_FLAG_LEADING_PARTITION 0x1u
#define MEDIA_FLAG_MULTI_DISC 0x2u

static const uint64_t k_media_offsets[] = {
    0x00000000ull,
    0x0FD90000ull,
    0x02080000ull,
    0x89D80000ull,
    0x18300000ull,
};

static void media_set_error(char *error, size_t error_size, const char *text)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", text != NULL ? text : "");
    }
}

static uint16_t media_rd16(const uint8_t *p)
{
    return (uint16_t)(p[0] | ((uint16_t)p[1] << 8));
}

static uint32_t media_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static bool media_read_at(Xgrid2MediaReadFn read, void *opaque, uint64_t limit,
                          uint64_t offset, void *buffer, size_t size)
{
    if (offset > limit || size > limit - offset) {
        return false;
    }
    return read != NULL && read(opaque, offset, buffer, size);
}

static bool media_read_sectors(Xgrid2MediaReadFn read, void *opaque,
                               uint64_t limit, uint32_t sector, uint32_t count,
                               void *buffer)
{
    if (count == 0 || count > MEDIA_MAX_TABLE / MEDIA_SECTOR + 1u) {
        return false;
    }
    return media_read_at(read, opaque, limit,
                         (uint64_t)sector * MEDIA_SECTOR, buffer,
                         (size_t)count * MEDIA_SECTOR);
}

/* --------------------------------------------------------------- strings */

typedef struct MediaBuf {
    char *data;
    size_t length;
    size_t capacity;
    bool failed;
} MediaBuf;

static bool mb_reserve(MediaBuf *buf, size_t extra)
{
    if (buf->failed) {
        return false;
    }
    if (extra > SIZE_MAX - buf->length - 1u) {
        buf->failed = true;
        return false;
    }
    size_t needed = buf->length + extra + 1u;
    if (needed <= buf->capacity) {
        return true;
    }
    size_t capacity = buf->capacity ? buf->capacity : 256u;
    while (capacity < needed) {
        if (capacity > SIZE_MAX / 2u) {
            capacity = needed;
            break;
        }
        capacity *= 2u;
    }
    char *grown = realloc(buf->data, capacity);
    if (grown == NULL) {
        buf->failed = true;
        return false;
    }
    buf->data = grown;
    buf->capacity = capacity;
    return true;
}

static void mb_append(MediaBuf *buf, const char *text, size_t length)
{
    if (!mb_reserve(buf, length)) {
        return;
    }
    memcpy(buf->data + buf->length, text, length);
    buf->length += length;
    buf->data[buf->length] = '\0';
}

static void mb_puts(MediaBuf *buf, const char *text)
{
    mb_append(buf, text, strlen(text));
}

static void mb_printf(MediaBuf *buf, const char *format, ...)
{
    if (buf->failed) {
        return;
    }
    va_list args;
    va_start(args, format);
    va_list copy;
    va_copy(copy, args);
    int n = vsnprintf(NULL, 0, format, copy);
    va_end(copy);
    if (n < 0) {
        buf->failed = true;
        va_end(args);
        return;
    }
    if (!mb_reserve(buf, (size_t)n)) {
        va_end(args);
        return;
    }
    vsnprintf(buf->data + buf->length, buf->capacity - buf->length, format,
              args);
    va_end(args);
    buf->length += (size_t)n;
}

static char *mb_finish(MediaBuf *buf, size_t *length, bool failed)
{
    if (length != NULL) {
        *length = buf->length;
    }
    if (buf->failed || failed) {
        free(buf->data);
        return NULL;
    }
    if (buf->data == NULL) {
        buf->data = malloc(1);
        if (buf->data == NULL) {
            return NULL;
        }
        buf->data[0] = '\0';
    }
    return buf->data;
}

static void media_json_escape(MediaBuf *buf, const char *text)
{
    const unsigned char *p = (const unsigned char *)(text != NULL ? text : "");
    while (*p != '\0') {
        switch (*p) {
        case '"':
            mb_puts(buf, "\\\"");
            break;
        case '\\':
            mb_puts(buf, "\\\\");
            break;
        case '\b':
            mb_puts(buf, "\\b");
            break;
        case '\f':
            mb_puts(buf, "\\f");
            break;
        case '\n':
            mb_puts(buf, "\\n");
            break;
        case '\r':
            mb_puts(buf, "\\r");
            break;
        case '\t':
            mb_puts(buf, "\\t");
            break;
        default:
            if (*p < 0x20u) {
                mb_printf(buf, "\\u%04x", (unsigned)*p);
            } else {
                mb_append(buf, (const char *)p, 1);
            }
            break;
        }
        p++;
    }
}

static bool media_ci_equal(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0') {
        unsigned char ca = (unsigned char)*a;
        unsigned char cb = (unsigned char)*b;
        if (ca >= 'A' && ca <= 'Z') {
            ca = (unsigned char)(ca - 'A' + 'a');
        }
        if (cb >= 'A' && cb <= 'Z') {
            cb = (unsigned char)(cb - 'A' + 'a');
        }
        if (ca != cb) {
            return false;
        }
        a++;
        b++;
    }
    return *a == *b;
}

static bool media_ci_prefix(const char *text, const char *name)
{
    for (; *name != '\0'; text++, name++) {
        unsigned char ca = (unsigned char)*text;
        unsigned char cb = (unsigned char)*name;
        if (ca >= 'A' && ca <= 'Z') {
            ca = (unsigned char)(ca - 'A' + 'a');
        }
        if (cb >= 'A' && cb <= 'Z') {
            cb = (unsigned char)(cb - 'A' + 'a');
        }
        if (ca != cb) {
            return false;
        }
    }
    return true;
}

/* ----------------------------------------------------------------- XBE */

typedef struct MediaInfo {
    const char *format;
    uint32_t flags;
    uint32_t partition_offset;
    uint32_t title_id;
    uint32_t game_region;
    uint32_t certificate_version;
    uint32_t disc_number;
    uint32_t allowed_media;
    uint32_t image_timestamp;
    uint32_t image_size;
    uint64_t source_size;
    char title_name[128];
} MediaInfo;

static void media_store_utf8(char *output, size_t capacity, size_t *used,
                             uint32_t codepoint)
{
    uint8_t bytes[4];
    size_t length;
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
    if (length > capacity - 1u - *used) {
        return;
    }
    for (size_t i = 0; i < length; i++) {
        output[(*used)++] = (char)bytes[i];
    }
}

static void media_decode_title_name(const uint8_t *source, char *output,
                                    size_t capacity)
{
    size_t used = 0;
    size_t index = 0;
    while (index < MEDIA_XBE_TITLE_NAME_UNITS) {
        uint32_t code = media_rd16(source + index * 2u);
        index++;
        if (code == 0) {
            break;
        }
        if (code >= 0xD800u && code <= 0xDBFFu &&
            index < MEDIA_XBE_TITLE_NAME_UNITS) {
            uint32_t low = media_rd16(source + index * 2u);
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
        media_store_utf8(output, capacity, &used, code);
    }
    while (used > 0 && output[used - 1] == ' ') {
        used--;
    }
    output[used] = '\0';
}

static bool media_parse_xbe_headers(const uint8_t *headers, size_t size,
                                    MediaInfo *info, char *error,
                                    size_t error_size)
{
    if (headers == NULL || size < MEDIA_XBE_MIN_HEADERS) {
        media_set_error(error, error_size,
                        "the executable is shorter than an XBE header");
        return false;
    }
    if (media_rd32(headers) != MEDIA_XBE_MAGIC) {
        media_set_error(error, error_size,
                        "the executable is not an XBE image");
        return false;
    }
    uint32_t base = media_rd32(headers + MEDIA_XBE_OFFSET_BASE);
    uint32_t headers_size =
        media_rd32(headers + MEDIA_XBE_OFFSET_HEADERS_SIZE);
    if (headers_size < MEDIA_XBE_MIN_HEADERS || headers_size > size ||
        headers_size > MEDIA_XBE_MAX_HEADERS) {
        media_set_error(error, error_size,
                        "the XBE headers extend past the file");
        return false;
    }
    uint32_t certificate = media_rd32(headers + MEDIA_XBE_OFFSET_CERTIFICATE);
    if (certificate < base) {
        media_set_error(error, error_size,
                        "the XBE certificate address is invalid");
        return false;
    }
    uint32_t certificate_offset = certificate - base;
    if (certificate_offset > headers_size ||
        headers_size - certificate_offset < MEDIA_XBE_CERT_MIN_SIZE) {
        media_set_error(error, error_size,
                        "the XBE certificate extends past the headers");
        return false;
    }
    const uint8_t *cert = headers + certificate_offset;
    info->title_id =
        media_rd32(cert + MEDIA_XBE_CERT_OFFSET_TITLE_ID);
    media_decode_title_name(cert + MEDIA_XBE_CERT_OFFSET_TITLE_NAME,
                            info->title_name, sizeof(info->title_name));
    info->allowed_media =
        media_rd32(cert + MEDIA_XBE_CERT_OFFSET_ALLOWED_MEDIA);
    info->game_region =
        media_rd32(cert + MEDIA_XBE_CERT_OFFSET_GAME_REGION);
    info->disc_number =
        media_rd32(cert + MEDIA_XBE_CERT_OFFSET_DISC_NUMBER);
    info->certificate_version =
        media_rd32(cert + MEDIA_XBE_CERT_OFFSET_VERSION);
    info->image_size = media_rd32(headers + MEDIA_XBE_OFFSET_IMAGE_SIZE);
    info->image_timestamp =
        media_rd32(headers + MEDIA_XBE_OFFSET_TIMESTAMP);
    if (info->disc_number != 0 && info->disc_number != UINT32_MAX) {
        info->flags |= MEDIA_FLAG_MULTI_DISC;
    }
    return true;
}

static bool media_probe_xbe(Xgrid2MediaReadFn read, void *opaque,
                            uint64_t size, MediaInfo *info, char *error,
                            size_t error_size)
{
    uint8_t probe[MEDIA_XBE_MIN_HEADERS];
    if (size < sizeof(probe) ||
        !media_read_at(read, opaque, size, 0, probe, sizeof(probe))) {
        media_set_error(error, error_size,
                        "the executable is shorter than an XBE header");
        return false;
    }
    if (media_rd32(probe) != MEDIA_XBE_MAGIC) {
        media_set_error(error, error_size,
                        "the executable is not an XBE image");
        return false;
    }
    uint32_t headers_size =
        media_rd32(probe + MEDIA_XBE_OFFSET_HEADERS_SIZE);
    if (headers_size < MEDIA_XBE_MIN_HEADERS ||
        headers_size > MEDIA_XBE_MAX_HEADERS || headers_size > size) {
        media_set_error(error, error_size,
                        "the XBE headers extend past the file");
        return false;
    }
    uint8_t *headers = malloc(headers_size);
    if (headers == NULL) {
        media_set_error(error, error_size, "out of memory");
        return false;
    }
    bool ok = media_read_at(read, opaque, size, 0, headers, headers_size) &&
              media_parse_xbe_headers(headers, headers_size, info, error,
                                      error_size);
    free(headers);
    return ok;
}

/* --------------------------------------------------------------- XDVDFS */

static bool media_find_root(Xgrid2MediaReadFn read, void *opaque, uint64_t size,
                            uint64_t base, uint32_t *root_sector,
                            uint32_t *root_size, char *error,
                            size_t error_size)
{
    uint8_t descriptor[MEDIA_SECTOR];
    if (!media_read_sectors(read, opaque, size,
                            (uint32_t)(base / MEDIA_SECTOR) +
                                MEDIA_DESCRIPTOR_SECTOR,
                            1, descriptor) ||
        memcmp(descriptor, MEDIA_MAGIC, MEDIA_MAGIC_LENGTH) != 0 ||
        memcmp(descriptor + MEDIA_TRAILING_MAGIC_OFFSET, MEDIA_MAGIC,
               MEDIA_MAGIC_LENGTH) != 0) {
        return false;
    }
    *root_sector = media_rd32(descriptor + 20);
    *root_size = media_rd32(descriptor + 24);
    if (*root_sector == 0 || *root_size == 0 ||
        *root_size > MEDIA_MAX_TABLE) {
        media_set_error(error, error_size,
                        "the XDVDFS volume descriptor is invalid");
        return false;
    }
    return true;
}

static bool media_read_volume(const uint8_t *table, size_t table_size,
                              uint32_t offset, const char *name, int depth,
                              int *budget, uint32_t *start_sector,
                              uint32_t *file_size)
{
    if (depth > MEDIA_MAX_DEPTH || *budget <= 0 || offset > table_size ||
        table_size - offset < MEDIA_DIRECTORY_HEADER) {
        return false;
    }
    (*budget)--;
    uint16_t left = media_rd16(table + offset);
    if (left == 0xFFFFu) {
        uint32_t padded = offset +
                          (MEDIA_SECTOR - offset % MEDIA_SECTOR);
        if (padded <= offset) {
            return false;
        }
        return media_read_volume(table, table_size, padded, name, depth + 1,
                                 budget, start_sector, file_size);
    }
    uint16_t right = media_rd16(table + offset + 2);
    uint32_t start = media_rd32(table + offset + 4);
    uint32_t size = media_rd32(table + offset + 8);
    uint8_t attributes = table[offset + 12];
    uint8_t name_length = table[offset + 13];
    if (left == 0 && right == 0 && start == 0 && size == 0 &&
        attributes == 0 && name_length == 0) {
        return false;
    }
    if (name_length > table_size - offset - MEDIA_DIRECTORY_HEADER) {
        return false;
    }
    if (left != 0 &&
        media_read_volume(table, table_size, (uint32_t)left * 4u, name,
                          depth + 1, budget, start_sector, file_size)) {
        return true;
    }
    if (name_length == strlen(name) &&
        media_ci_prefix((const char *)table + offset + MEDIA_DIRECTORY_HEADER,
                        name) &&
        (attributes & MEDIA_ATTRIBUTE_DIRECTORY) == 0) {
        *start_sector = start;
        *file_size = size;
        return true;
    }
    return right != 0 &&
           media_read_volume(table, table_size, (uint32_t)right * 4u, name,
                             depth + 1, budget, start_sector, file_size);
}

static bool media_probe_offset(Xgrid2MediaReadFn read, void *opaque,
                               uint64_t size, uint64_t base, MediaInfo *info,
                               char *error, size_t error_size)
{
    uint32_t root_sector = 0;
    uint32_t root_size = 0;
    if (!media_find_root(read, opaque, size, base, &root_sector, &root_size,
                         error, error_size)) {
        return false;
    }
    uint32_t table_sectors =
        (root_size + MEDIA_SECTOR - 1u) / MEDIA_SECTOR;
    uint8_t *table = malloc((size_t)table_sectors * MEDIA_SECTOR);
    if (table == NULL) {
        media_set_error(error, error_size, "out of memory");
        return false;
    }
    bool ok = false;
    if (!media_read_sectors(read, opaque, size,
                            (uint32_t)(base / MEDIA_SECTOR) + root_sector,
                            table_sectors, table)) {
        media_set_error(error, error_size,
                        "the XDVDFS root table is outside the image");
        goto out;
    }
    uint32_t start_sector = 0;
    uint32_t file_size = 0;
    int budget = MEDIA_MAX_ENTRIES;
    if (!media_read_volume(table, (size_t)table_sectors * MEDIA_SECTOR, 0,
                           "default.xbe", 0, &budget, &start_sector,
                           &file_size)) {
        media_set_error(error, error_size,
                        "default.xbe is missing from the root directory");
        goto out;
    }
    if (file_size < MEDIA_XBE_MIN_HEADERS) {
        media_set_error(error, error_size,
                        "default.xbe has an invalid size");
        goto out;
    }
    uint64_t file_offset = base + (uint64_t)start_sector * MEDIA_SECTOR;
    uint8_t header[MEDIA_XBE_MIN_HEADERS];
    if (!media_read_at(read, opaque, size, file_offset, header,
                       sizeof(header))) {
        media_set_error(error, error_size,
                        "default.xbe is outside the image");
        goto out;
    }
    if (media_rd32(header) != MEDIA_XBE_MAGIC) {
        media_set_error(error, error_size,
                        "default.xbe is not an XBE image");
        goto out;
    }
    uint32_t headers_size =
        media_rd32(header + MEDIA_XBE_OFFSET_HEADERS_SIZE);
    if (headers_size < MEDIA_XBE_MIN_HEADERS ||
        headers_size > file_size || headers_size > MEDIA_XBE_MAX_HEADERS) {
        media_set_error(error, error_size,
                        "default.xbe has invalid headers");
        goto out;
    }
    uint8_t *headers = malloc(headers_size);
    if (headers == NULL) {
        media_set_error(error, error_size, "out of memory");
        goto out;
    }
    ok = media_read_at(read, opaque, size, file_offset, headers,
                       headers_size) &&
         media_parse_xbe_headers(headers, headers_size, info, error,
                                 error_size);
    free(headers);

out:
    free(table);
    return ok;
}

static bool media_probe_stream(Xgrid2MediaReadFn read, void *opaque,
                               uint64_t size, const char *format,
                               MediaInfo *info, char *error,
                               size_t error_size)
{
    char last_error[256] = "";
    bool saw_volume = false;
    memset(info, 0, sizeof(*info));
    info->format = format != NULL ? format : "raw";
    info->source_size = size;
    if (format != NULL && media_ci_equal(format, "xbe")) {
        return media_probe_xbe(read, opaque, size, info, error, error_size);
    }
    for (size_t i = 0; i < sizeof(k_media_offsets) / sizeof(k_media_offsets[0]);
         i++) {
        uint64_t base = k_media_offsets[i];
        char offset_error[256] = "";
        if (base > size) {
            continue;
        }
        MediaInfo candidate = *info;
        if (media_probe_offset(read, opaque, size, base, &candidate,
                               offset_error, sizeof(offset_error))) {
            *info = candidate;
            info->format = format != NULL ? format : "raw";
            info->source_size = size;
            info->partition_offset = (uint32_t)base;
            if (base != 0) {
                info->flags |= MEDIA_FLAG_LEADING_PARTITION;
            }
            return true;
        }
        if (offset_error[0] != '\0') {
            saw_volume = true;
            snprintf(last_error, sizeof(last_error), "%s", offset_error);
        }
    }
    if (saw_volume) {
        media_set_error(error, error_size, last_error);
    } else {
        media_set_error(error, error_size,
                        "no Xbox media volume was found");
    }
    return false;
}

/* ----------------------------------------------------------- directory */

typedef struct MediaEntry {
    char name[256];
    uint32_t attributes;
    uint32_t start;
    uint64_t size;
    bool is_directory;
} MediaEntry;

typedef struct MediaListing {
    const char *format;
    const char *filesystem;
    uint32_t partition_offset;
    uint32_t flags;
    uint64_t source_size;
    uint32_t count;
    bool truncated;
    MediaEntry *entries;
} MediaListing;

typedef bool (*MediaEntryFn)(void *opaque, const MediaEntry *entry);

typedef struct MediaPicker {
    int32_t index;
    int32_t current;
    bool found;
    MediaEntry entry;
} MediaPicker;

static bool media_pick_visit(void *opaque, const MediaEntry *entry)
{
    MediaPicker *picker = opaque;
    if (picker->current++ == picker->index) {
        picker->entry = *entry;
        picker->found = true;
        return false;
    }
    return true;
}

typedef struct MediaCollector {
    MediaListing *listing;
    MediaEntryFn visit;
    void *opaque;
} MediaCollector;

static bool media_listing_visit(void *opaque, const MediaEntry *entry)
{
    MediaCollector *collector = opaque;
    MediaListing *listing = collector->listing;
    if (listing->count >= MEDIA_MAX_LIST_ENTRIES) {
        listing->truncated = true;
        return false;
    }
    if (collector->visit == NULL ||
        !collector->visit(collector->opaque, entry)) {
        listing->truncated = true;
        return false;
    }
    listing->count++;
    return true;
}

typedef struct MediaEntryArray {
    MediaEntry *items;
    size_t count;
    size_t capacity;
    bool failed;
} MediaEntryArray;

static bool media_collect_visit(void *opaque, const MediaEntry *entry)
{
    MediaEntryArray *array = opaque;
    if (array->count == array->capacity) {
        size_t capacity = array->capacity ? array->capacity * 2u : 32u;
        MediaEntry *grown = realloc(array->items, capacity * sizeof(*grown));
        if (grown == NULL) {
            array->failed = true;
            return false;
        }
        array->items = grown;
        array->capacity = capacity;
    }
    array->items[array->count++] = *entry;
    return true;
}

static void media_latin1_to_utf8(const uint8_t *source, size_t length,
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

typedef struct MediaTable {
    const uint8_t *data;
    size_t size;
} MediaTable;

static bool media_xdvdfs_walk_node(const MediaTable *table, uint32_t offset,
                                   bool root, unsigned depth,
                                   MediaEntryFn visit, void *opaque,
                                   int *budget, bool *stopped, char *error,
                                   size_t error_size)
{
    if (!root && offset == 0) {
        return true;
    }
    if (depth > MEDIA_MAX_TREE_DEPTH) {
        media_set_error(error, error_size,
                        "the XDVDFS directory tree is too deep");
        return false;
    }
    if (*budget <= 0 || offset > table->size ||
        table->size - offset < MEDIA_DIRECTORY_HEADER) {
        media_set_error(error, error_size,
                        "the XDVDFS directory table is invalid");
        return false;
    }
    (*budget)--;
    uint16_t left = media_rd16(table->data + offset);
    if (left == MEDIA_NO_CHILD) {
        uint32_t padded = offset + (MEDIA_SECTOR - offset % MEDIA_SECTOR);
        if (padded <= offset) {
            media_set_error(error, error_size,
                            "the XDVDFS directory table is invalid");
            return false;
        }
        return media_xdvdfs_walk_node(table, padded, false, depth + 1, visit,
                                      opaque, budget, stopped, error,
                                      error_size);
    }

    uint16_t right = media_rd16(table->data + offset + 2);
    uint8_t name_length = table->data[offset + 13];
    if (name_length > table->size - offset - MEDIA_DIRECTORY_HEADER) {
        media_set_error(error, error_size,
                        "the XDVDFS directory entry is invalid");
        return false;
    }
    if (!media_xdvdfs_walk_node(table, (uint32_t)left * 4u, false, depth + 1,
                                visit, opaque, budget, stopped, error,
                                error_size)) {
        return false;
    }
    if (*stopped) {
        return true;
    }
    if (name_length > 0) {
        MediaEntry entry;
        memset(&entry, 0, sizeof(entry));
        entry.attributes = table->data[offset + 12];
        entry.start = media_rd32(table->data + offset + 4);
        entry.size = media_rd32(table->data + offset + 8);
        entry.is_directory =
            (entry.attributes & MEDIA_ATTRIBUTE_DIRECTORY) != 0;
        media_latin1_to_utf8(table->data + offset + MEDIA_DIRECTORY_HEADER,
                             name_length, entry.name, sizeof(entry.name));
        if (!visit(opaque, &entry)) {
            *stopped = true;
            return true;
        }
    }
    if (*stopped) {
        return true;
    }
    return media_xdvdfs_walk_node(table, (uint32_t)right * 4u, false,
                                  depth + 1, visit, opaque, budget, stopped,
                                  error, error_size);
}

static bool media_xdvdfs_walk(Xgrid2MediaReadFn read, void *opaque,
                              uint64_t size, uint64_t base, uint32_t sector,
                              uint32_t table_size, MediaEntryFn visit,
                              void *visitor_opaque, char *error,
                              size_t error_size)
{
    if (table_size == 0 || table_size > MEDIA_MAX_TABLE) {
        media_set_error(error, error_size,
                        "the XDVDFS directory size is invalid");
        return false;
    }
    uint64_t absolute = base / MEDIA_SECTOR + sector;
    uint32_t table_sectors =
        (table_size + MEDIA_SECTOR - 1u) / MEDIA_SECTOR;
    if (absolute > UINT32_MAX ||
        (absolute + table_sectors) * MEDIA_SECTOR > size) {
        media_set_error(error, error_size,
                        "the XDVDFS directory table is outside the image");
        return false;
    }
    uint8_t *data = malloc((size_t)table_sectors * MEDIA_SECTOR);
    if (data == NULL) {
        media_set_error(error, error_size, "out of memory");
        return false;
    }
    if (!media_read_sectors(read, opaque, size, (uint32_t)absolute,
                            table_sectors, data)) {
        free(data);
        media_set_error(error, error_size,
                        "the XDVDFS directory table is outside the image");
        return false;
    }
    MediaTable table = {
        .data = data,
        .size = (size_t)table_sectors * MEDIA_SECTOR,
    };
    int budget = MEDIA_MAX_ENTRIES;
    bool stopped = false;
    bool ok = media_xdvdfs_walk_node(&table, 0, true, 0, visit,
                                     visitor_opaque, &budget, &stopped,
                                     error, error_size);
    free(data);
    return ok;
}

static bool media_xdvdfs_pick(Xgrid2MediaReadFn read, void *opaque,
                              uint64_t size, uint64_t base, uint32_t sector,
                              uint32_t table_size, int32_t index,
                              MediaEntry *entry, char *error,
                              size_t error_size)
{
    MediaPicker picker = { .index = index };
    if (!media_xdvdfs_walk(read, opaque, size, base, sector, table_size,
                           media_pick_visit, &picker, error, error_size)) {
        return false;
    }
    if (!picker.found) {
        media_set_error(error, error_size,
                        "the media directory index is out of range");
        return false;
    }
    *entry = picker.entry;
    return true;
}

/* ----------------------------------------------------------------- FATX */

typedef struct MediaFatx {
    Xgrid2MediaReadFn read;
    void *opaque;
    uint64_t size;
    uint32_t sectors;
    uint32_t cluster_sectors;
    uint32_t cluster_bytes;
    uint32_t max_cluster;
    uint32_t data_start;
    uint32_t end_marker;
    bool wide;
} MediaFatx;

static bool media_fatx_open(MediaFatx *fatx, Xgrid2MediaReadFn read,
                            void *opaque, uint64_t size, char *error,
                            size_t error_size)
{
    uint8_t superblock[MEDIA_FATX_SECTOR];
    if (size < MEDIA_FATX_SUPERBLOCK_BYTES) {
        media_set_error(error, error_size,
                        "the FATX superblock is truncated");
        return false;
    }
    if (!media_read_at(read, opaque, size, 0, superblock,
                       sizeof(superblock))) {
        media_set_error(error, error_size,
                        "the FATX superblock is outside the image");
        return false;
    }
    if (media_rd32(superblock) != MEDIA_FATX_MAGIC) {
        media_set_error(error, error_size, "the FATX superblock is invalid");
        return false;
    }
    uint32_t cluster_sectors = media_rd32(superblock + 8);
    if (cluster_sectors == 0 ||
        cluster_sectors > MEDIA_FATX_MAX_CLUSTER_SECTORS) {
        media_set_error(error, error_size,
                        "the FATX cluster size is invalid");
        return false;
    }
    uint64_t sector_count = size / MEDIA_FATX_SECTOR;
    uint32_t sectors = (uint32_t)(sector_count > UINT32_MAX ? UINT32_MAX
                                                             : sector_count);
    if (sectors <= MEDIA_FATX_SUPERBLOCK_SECTORS) {
        media_set_error(error, error_size, "the FATX volume is too small");
        return false;
    }
    uint64_t partition_bytes = (uint64_t)sectors * MEDIA_FATX_SECTOR;
    uint64_t bytes_per_cluster =
        (uint64_t)cluster_sectors * MEDIA_FATX_SECTOR;
    uint64_t fat_entries = partition_bytes / bytes_per_cluster + 1u;
    bool wide = fat_entries >= MEDIA_FATX_WIDE_THRESHOLD;
    uint64_t fat_bytes = fat_entries * (wide ? 4u : 2u);
    if (fat_bytes % MEDIA_FATX_FAT_ALIGNMENT_BYTES != 0) {
        fat_bytes += MEDIA_FATX_FAT_ALIGNMENT_BYTES -
                     (fat_bytes % MEDIA_FATX_FAT_ALIGNMENT_BYTES);
    }
    uint64_t fat_sectors = fat_bytes / MEDIA_FATX_SECTOR;
    if (fat_sectors == 0 ||
        partition_bytes < fat_bytes + MEDIA_FATX_FAT_ALIGNMENT_BYTES) {
        media_set_error(error, error_size, "the FATX FAT leaves the image");
        return false;
    }
    uint64_t data_start = MEDIA_FATX_SUPERBLOCK_SECTORS + fat_sectors;
    if (data_start + cluster_sectors > sectors) {
        media_set_error(error, error_size,
                        "the FATX data area is outside the image");
        return false;
    }
    uint64_t max_cluster = (partition_bytes - fat_bytes -
                            MEDIA_FATX_FAT_ALIGNMENT_BYTES) /
                           bytes_per_cluster;
    if (max_cluster == 0 || max_cluster > 0x0FFFFFFFul) {
        media_set_error(error, error_size,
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

static bool media_fatx_cluster_offset(const MediaFatx *fatx, uint32_t cluster,
                                      uint64_t *offset, char *error,
                                      size_t error_size)
{
    if (cluster == 0 || cluster > fatx->max_cluster) {
        media_set_error(error, error_size, "the FATX cluster is out of range");
        return false;
    }
    uint64_t lba = (uint64_t)fatx->data_start +
                   (uint64_t)(cluster - 1u) * fatx->cluster_sectors;
    if ((lba + fatx->cluster_sectors) * MEDIA_FATX_SECTOR > fatx->size) {
        media_set_error(error, error_size,
                        "the FATX cluster leaves the image");
        return false;
    }
    *offset = lba * MEDIA_FATX_SECTOR;
    return true;
}

static bool media_fatx_next_cluster(const MediaFatx *fatx, uint32_t cluster,
                                    uint32_t *next, char *error,
                                    size_t error_size)
{
    uint64_t offset = (uint64_t)MEDIA_FATX_SUPERBLOCK_SECTORS *
                          MEDIA_FATX_SECTOR +
                      (uint64_t)cluster * (fatx->wide ? 4u : 2u);
    uint8_t raw[4];
    size_t length = fatx->wide ? 4u : 2u;
    if (!media_read_at(fatx->read, fatx->opaque, fatx->size, offset, raw,
                       length)) {
        media_set_error(error, error_size,
                        "the FATX allocation table is outside the image");
        return false;
    }
    uint32_t value = fatx->wide ? media_rd32(raw) : media_rd16(raw);
    if (value == 0 || value >= fatx->end_marker) {
        *next = 0;
        return true;
    }
    if (value > fatx->max_cluster) {
        media_set_error(error, error_size,
                        "the FATX allocation chain is invalid");
        return false;
    }
    *next = value;
    return true;
}

static bool media_fatx_parse_entry(const uint8_t *raw,
                                   const MediaFatx *fatx, MediaEntry *entry)
{
    uint8_t name_length = raw[0];
    uint8_t attributes = raw[1];
    if (name_length == 0 || name_length == MEDIA_FATX_DIRECTORY_END ||
        name_length > MEDIA_FATX_MAX_NAME) {
        return false;
    }
    if ((attributes & ~MEDIA_FATX_ATTRIBUTE_MASK) != 0) {
        return false;
    }
    for (uint32_t i = 0; i < name_length; i++) {
        uint8_t character = raw[MEDIA_FATX_NAME_FIRST + i];
        if (character < 32 || character > 126) {
            return false;
        }
    }
    uint32_t start = media_rd32(raw + MEDIA_FATX_START_OFFSET);
    uint32_t size = media_rd32(raw + MEDIA_FATX_SIZE_OFFSET);
    if (start > fatx->max_cluster || size > MEDIA_FATX_MAX_FILE_SIZE) {
        return false;
    }
    memset(entry, 0, sizeof(*entry));
    memcpy(entry->name, raw + MEDIA_FATX_NAME_FIRST, name_length);
    entry->name[name_length] = '\0';
    entry->attributes = attributes;
    entry->start = start;
    entry->size = size;
    entry->is_directory =
        (attributes & MEDIA_ATTRIBUTE_DIRECTORY) != 0;
    return true;
}

static bool media_fatx_walk_directory(const MediaFatx *fatx, uint32_t start,
                                      MediaEntryFn visit, void *opaque,
                                      char *error, size_t error_size)
{
    if (start == 0 || start > fatx->max_cluster) {
        media_set_error(error, error_size,
                        "the FATX directory cluster is invalid");
        return false;
    }
    uint8_t *data = malloc(fatx->cluster_bytes);
    if (data == NULL) {
        media_set_error(error, error_size, "out of memory");
        return false;
    }
    uint32_t cluster = start;
    uint32_t guard = fatx->max_cluster + 1u;
    bool ok = false;
    while (cluster != 0 && cluster < fatx->end_marker) {
        if (guard-- == 0) {
            media_set_error(error, error_size,
                            "the FATX allocation chain loops");
            goto out;
        }
        uint64_t offset = 0;
        if (!media_fatx_cluster_offset(fatx, cluster, &offset, error,
                                       error_size)) {
            goto out;
        }
        if (!media_read_at(fatx->read, fatx->opaque, fatx->size, offset,
                           data, fatx->cluster_bytes)) {
            media_set_error(error, error_size,
                            "the FATX directory cluster is outside the image");
            goto out;
        }
        for (uint32_t position = 0;
             position + MEDIA_FATX_ENTRY_SIZE <= fatx->cluster_bytes;
             position += MEDIA_FATX_ENTRY_SIZE) {
            const uint8_t *raw = data + position;
            if (raw[0] == MEDIA_FATX_DIRECTORY_END) {
                ok = true;
                goto out;
            }
            if (raw[0] == 0) {
                continue;
            }
            MediaEntry entry;
            if (!media_fatx_parse_entry(raw, fatx, &entry)) {
                continue;
            }
            if (!visit(opaque, &entry)) {
                ok = true;
                goto out;
            }
        }
        if (!media_fatx_next_cluster(fatx, cluster, &cluster, error,
                                     error_size)) {
            goto out;
        }
    }
    ok = true;
out:
    free(data);
    return ok;
}

static bool media_fatx_pick(const MediaFatx *fatx, uint32_t start,
                            int32_t index, MediaEntry *entry, char *error,
                            size_t error_size)
{
    MediaPicker picker = { .index = index };
    if (!media_fatx_walk_directory(fatx, start, media_pick_visit, &picker,
                                   error, error_size)) {
        return false;
    }
    if (!picker.found) {
        media_set_error(error, error_size,
                        "the media directory index is out of range");
        return false;
    }
    *entry = picker.entry;
    return true;
}

static bool media_browse_fatx(Xgrid2MediaReadFn read, void *opaque,
                              uint64_t size, const int32_t *indices,
                              uint32_t depth, MediaListing *listing,
                              MediaEntryArray *entries, char *error,
                              size_t error_size)
{
    MediaFatx fatx;
    if (!media_fatx_open(&fatx, read, opaque, size, error, error_size)) {
        return false;
    }
    uint32_t cluster = 1;
    for (uint32_t i = 0; i < depth; i++) {
        MediaEntry entry;
        if (!media_fatx_pick(&fatx, cluster, indices[i], &entry, error,
                             error_size)) {
            return false;
        }
        if (!entry.is_directory) {
            media_set_error(error, error_size,
                            "the media entry is not a directory");
            return false;
        }
        if (entry.start == 0 || entry.start > fatx.max_cluster) {
            media_set_error(error, error_size,
                            "the FATX directory cluster is invalid");
            return false;
        }
        cluster = entry.start;
    }
    MediaCollector collector = {
        .listing = listing,
        .visit = media_collect_visit,
        .opaque = entries,
    };
    return media_fatx_walk_directory(&fatx, cluster, media_listing_visit,
                                     &collector, error, error_size);
}

/* ------------------------------------------------------------- browse */

static bool media_browse_xdvdfs(Xgrid2MediaReadFn read, void *opaque,
                                uint64_t size, uint64_t base,
                                uint32_t root_sector, uint32_t root_size,
                                const int32_t *indices, uint32_t depth,
                                MediaListing *listing, MediaEntryArray *entries,
                                char *error, size_t error_size)
{
    uint32_t sector = root_sector;
    uint32_t table_size = root_size;
    for (uint32_t i = 0; i < depth; i++) {
        MediaEntry entry;
        if (!media_xdvdfs_pick(read, opaque, size, base, sector, table_size,
                               indices[i], &entry, error, error_size)) {
            return false;
        }
        if (!entry.is_directory) {
            media_set_error(error, error_size,
                            "the media entry is not a directory");
            return false;
        }
        if (entry.size == 0 || entry.size > MEDIA_MAX_TABLE) {
            media_set_error(error, error_size,
                            "the XDVDFS directory size is invalid");
            return false;
        }
        sector = entry.start;
        table_size = (uint32_t)entry.size;
    }
    MediaCollector collector = {
        .listing = listing,
        .visit = media_collect_visit,
        .opaque = entries,
    };
    return media_xdvdfs_walk(read, opaque, size, base, sector, table_size,
                             media_listing_visit, &collector, error,
                             error_size);
}

/* --------------------------------------------------------------- JSON */

static char *media_info_json(const MediaInfo *info, size_t *length)
{
    MediaBuf buf = {0};
    mb_printf(&buf,
              "{\"version\":%u,\"ok\":true,\"format\":\"", MEDIA_VERSION);
    media_json_escape(&buf, info->format != NULL ? info->format : "unknown");
    mb_puts(&buf, "\",\"streamSize\":");
    mb_printf(&buf, "%llu", (unsigned long long)info->source_size);
    mb_printf(&buf,
              ",\"partitionOffset\":%u,\"leadingPartition\":%s,"
              "\"titleId\":%u,\"titleName\":\"",
              info->partition_offset,
              (info->flags & MEDIA_FLAG_LEADING_PARTITION) ? "true" : "false",
              info->title_id);
    media_json_escape(&buf, info->title_name);
    mb_printf(&buf,
              "\",\"gameRegion\":%u,\"certificateVersion\":%u,"
              "\"discNumber\":%u,\"multiDisc\":%s,\"allowedMedia\":%u,"
              "\"imageTimestamp\":%u,\"imageSize\":%u}",
              info->game_region, info->certificate_version, info->disc_number,
              (info->flags & MEDIA_FLAG_MULTI_DISC) ? "true" : "false",
              info->allowed_media, info->image_timestamp, info->image_size);
    return mb_finish(&buf, length, false);
}

static char *media_listing_json(const MediaListing *listing,
                                const MediaEntryArray *entries, size_t *length)
{
    MediaBuf buf = {0};
    mb_printf(&buf,
              "{\"version\":%u,\"ok\":true,\"format\":\"", MEDIA_VERSION);
    media_json_escape(&buf,
                      listing->format != NULL ? listing->format : "unknown");
    mb_puts(&buf, "\",\"fileSystem\":\"");
    media_json_escape(&buf, listing->filesystem != NULL
                                ? listing->filesystem
                                : "unknown");
    mb_puts(&buf, "\",\"streamSize\":");
    mb_printf(&buf, "%llu", (unsigned long long)listing->source_size);
    mb_printf(&buf,
              ",\"partitionOffset\":%u,\"leadingPartition\":%s,"
              "\"count\":%u,\"truncated\":%s,\"entries\":[",
              listing->partition_offset,
              (listing->flags & MEDIA_FLAG_LEADING_PARTITION) ? "true"
                                                               : "false",
              listing->count, listing->truncated ? "true" : "false");
    for (uint32_t i = 0; i < listing->count; i++) {
        const MediaEntry *entry = &entries->items[i];
        if (i > 0) {
            mb_puts(&buf, ",");
        }
        mb_puts(&buf, "{\"name\":\"");
        media_json_escape(&buf, entry->name);
        mb_printf(&buf,
                  "\",\"attributes\":%u,\"size\":%llu,\"start\":%u,"
                  "\"directory\":%s}",
                  entry->attributes, (unsigned long long)entry->size,
                  entry->start, entry->is_directory ? "true" : "false");
    }
    mb_puts(&buf, "]}");
    return mb_finish(&buf, length, false);
}

char *xgrid2_media_error_json(const char *error, size_t *length)
{
    MediaBuf buf = {0};
    mb_printf(&buf, "{\"version\":%u,\"ok\":false,\"error\":\"", MEDIA_VERSION);
    media_json_escape(&buf,
                      error != NULL ? error : "media request failed");
    mb_puts(&buf, "\"}");
    return mb_finish(&buf, length, false);
}

char *xgrid2_media_probe_json(Xgrid2MediaReadFn read, void *opaque,
                              uint64_t size, const char *format,
                              size_t *length)
{
    MediaInfo info;
    char error[512] = "";
    if (read == NULL) {
        return xgrid2_media_error_json("invalid probe arguments", length);
    }
    if (!media_probe_stream(read, opaque, size, format, &info, error,
                            sizeof(error))) {
        return xgrid2_media_error_json(
            error[0] != '\0' ? error : "media probe failed", length);
    }
    return media_info_json(&info, length);
}

char *xgrid2_media_browse_json(Xgrid2MediaReadFn read, void *opaque,
                               uint64_t size, const char *format,
                               const int32_t *indices, uint32_t depth,
                               size_t *length)
{
    char error[512] = "";
    MediaListing listing;
    memset(&listing, 0, sizeof(listing));
    listing.format = format != NULL ? format : "raw";
    listing.filesystem = "unknown";
    listing.source_size = size;
    if (read == NULL) {
        return xgrid2_media_error_json("invalid browse arguments", length);
    }
    if (format != NULL && media_ci_equal(format, "xbe")) {
        return xgrid2_media_error_json(
            "an executable has no directory to browse", length);
    }
    if (depth > XGRID2_MEDIA_MAX_BROWSE_DEPTH) {
        return xgrid2_media_error_json("the media directory path is too deep",
                                       length);
    }
    if (depth > 0 && indices == NULL) {
        return xgrid2_media_error_json("invalid browse arguments", length);
    }
    for (uint32_t i = 0; i < depth; i++) {
        if (indices[i] < 0) {
            return xgrid2_media_error_json(
                "the media directory index is invalid", length);
        }
    }
    MediaEntryArray entries = {0};
    uint8_t magic[4];
    bool ok = false;
    if (size >= MEDIA_FATX_SECTOR &&
        media_read_at(read, opaque, size, 0, magic, sizeof(magic)) &&
        media_rd32(magic) == MEDIA_FATX_MAGIC) {
        listing.filesystem = "fatx";
        listing.partition_offset = 0;
        ok = media_browse_fatx(read, opaque, size, indices, depth, &listing,
                               &entries, error, sizeof(error));
    } else {
        char last_error[256] = "";
        bool saw_volume = false;
        for (size_t i = 0;
             i < sizeof(k_media_offsets) / sizeof(k_media_offsets[0]); i++) {
            uint64_t base = k_media_offsets[i];
            char offset_error[256] = "";
            uint32_t root_sector = 0;
            uint32_t root_size = 0;
            if (base > size) {
                continue;
            }
            if (media_find_root(read, opaque, size, base, &root_sector,
                                &root_size, offset_error,
                                sizeof(offset_error))) {
                listing.filesystem = "xdvdfs";
                listing.partition_offset = (uint32_t)base;
                if (base != 0) {
                    listing.flags |= MEDIA_FLAG_LEADING_PARTITION;
                }
                ok = media_browse_xdvdfs(read, opaque, size, base,
                                         root_sector, root_size, indices,
                                         depth, &listing, &entries, error,
                                         sizeof(error));
                goto browsed;
            }
            if (offset_error[0] != '\0') {
                saw_volume = true;
                snprintf(last_error, sizeof(last_error), "%s", offset_error);
            }
        }
        if (saw_volume) {
            snprintf(error, sizeof(error), "%s", last_error);
        } else {
            snprintf(error, sizeof(error),
                     "no Xbox media filesystem was found");
        }
        ok = false;
    }
browsed:
    if (!ok) {
        free(entries.items);
        return xgrid2_media_error_json(
            error[0] != '\0' ? error : "media browse failed", length);
    }
    if (entries.failed) {
        free(entries.items);
        return xgrid2_media_error_json("out of memory", length);
    }
    char *json = media_listing_json(&listing, &entries, length);
    free(entries.items);
    return json;
}
