/*
 * XGrid community patch/mod formats: IPS, Jay's Magic Patcher (.JMP) and
 * mod.txt/files overlays.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Formats are implemented from their documented behavior. xbased 1.4.7 was
 * consulted as an architectural reference only; its GPL-3.0 source is not
 * copied here.
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "xgrid-mods.h"

#define XGRID_MODS_MAX_DOCUMENT (4u * 1024u * 1024u)
#define XGRID_MODS_MAX_LINE 8192u
#define XGRID_MODS_MAX_PATCH_BYTES 512u
#define XGRID_JMP_MAX_RECORDS 8192
#define XGRID_MODS_MAX_EXECUTABLE (64u * 1024u * 1024u)

#define XGRID_XBE_OFFSET_BASE 0x104u
#define XGRID_XBE_OFFSET_HEADERS_SIZE 0x108u
#define XGRID_XBE_OFFSET_SECTIONS 0x11Cu
#define XGRID_XBE_OFFSET_SECTION_TABLE 0x120u
#define XGRID_XBE_OFFSET_CERTIFICATE 0x118u
#define XGRID_XBE_CERT_OFFSET_TITLE_ID 0x08u
#define XGRID_XBE_CERT_OFFSET_GAME_REGION 0xA0u
#define XGRID_XBE_CERT_OFFSET_VERSION 0xACu

typedef struct XGridModCandidate {
    char *id;
    char *path;
    bool folder;
    bool jmp;
} XGridModCandidate;

struct XGridModsPlan {
    GPtrArray *files;
    GPtrArray *patches;
    uint32_t refresh_hz;
};

typedef struct XGridJmpRecord {
    int kind; /* 0 find/replace, 1 offset, 2 append */
    uint32_t offset;
    uint8_t *find;
    uint8_t *repl;
    uint32_t length;
} XGridJmpRecord;

typedef struct XGridJmpPatch {
    uint32_t title_id;
    uint32_t regions;
    uint32_t crcs[16];
    int crc_count;
    GArray *records;
    bool bad;
} XGridJmpPatch;

static uint32_t mods_read_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static bool mods_ends_with_ci(const char *text, const char *suffix)
{
    size_t length = strlen(text);
    size_t tail = strlen(suffix);

    return length > tail &&
           g_ascii_strcasecmp(text + length - tail, suffix) == 0;
}

static const char *mods_basename(const char *path)
{
    const char *base = path;

    for (const char *p = path; *p != '\0'; p++) {
        if (*p == '/' || *p == '\\') {
            base = p + 1;
        }
    }
    return base;
}

static char *mods_trim(char *text)
{
    while (*text == ' ' || *text == '\t') {
        text++;
    }

    size_t length = strlen(text);
    while (length > 0 &&
           (text[length - 1] == ' ' || text[length - 1] == '\t' ||
            text[length - 1] == '\r' || text[length - 1] == '\n')) {
        text[--length] = '\0';
    }
    return text;
}

static bool mods_read_file(const char *path, uint8_t **data, size_t *length)
{
    GStatBuf st;
    FILE *file;
    uint8_t *buffer;

    *data = NULL;
    *length = 0;
    if (path == NULL || g_stat(path, &st) != 0 || !S_ISREG(st.st_mode) ||
        st.st_size < 0 || (uint64_t)st.st_size > XGRID_MODS_MAX_DOCUMENT) {
        return false;
    }

    file = g_fopen(path, "rb");
    if (file == NULL) {
        return false;
    }

    size_t size = (size_t)st.st_size;
    buffer = g_try_malloc(size > 0 ? size : 1);
    if (buffer == NULL) {
        fclose(file);
        return false;
    }
    if (size > 0 && fread(buffer, 1, size, file) != size) {
        g_free(buffer);
        fclose(file);
        return false;
    }
    fclose(file);

    *data = buffer;
    *length = size;
    return true;
}

static bool mods_read_text(const char *path, char **text, size_t *length)
{
    uint8_t *data;
    size_t size;

    if (!mods_read_file(path, &data, &size)) {
        return false;
    }

    char *copy = g_try_malloc(size + 1);
    if (copy == NULL) {
        g_free(data);
        return false;
    }
    if (size > 0) {
        memcpy(copy, data, size);
    }
    copy[size] = '\0';
    g_free(data);

    *text = copy;
    if (length != NULL) {
        *length = size;
    }
    return true;
}

static bool mods_is_hex_digit(char c)
{
    return g_ascii_isxdigit((unsigned char)c) != 0;
}

static int mods_hex_value(char c)
{
    if (c >= '0' && c <= '9') {
        return c - '0';
    }
    if (c >= 'a' && c <= 'f') {
        return c - 'a' + 10;
    }
    return c - 'A' + 10;
}

bool xgrid_mods_normalize_disc_path(const char *source, char *out,
                                    size_t out_size)
{
    size_t used = 0;
    const char *p = source;
    bool have_segment = false;

    if (source == NULL || out == NULL || out_size < 2) {
        return false;
    }
    if (*p == '/' || *p == '\\') {
        return false;
    }

    while (*p != '\0') {
        while (*p == '/' || *p == '\\') {
            p++;
        }
        if (*p == '\0') {
            break;
        }

        const char *start = p;
        while (*p != '\0' && *p != '/' && *p != '\\') {
            unsigned char c = (unsigned char)*p;
            if (c < 0x20 || c == ':') {
                return false;
            }
            p++;
        }
        size_t segment_length = (size_t)(p - start);
        if (segment_length == 0 || segment_length > 42) {
            return false;
        }
        if ((segment_length == 1 && start[0] == '.') ||
            (segment_length == 2 && start[0] == '.' && start[1] == '.')) {
            return false;
        }

        size_t needed = segment_length + (have_segment ? 1u : 0u);
        if (used + needed >= out_size) {
            return false;
        }
        if (have_segment) {
            out[used++] = '/';
        }
        memcpy(out + used, start, segment_length);
        used += segment_length;
        have_segment = true;
    }

    if (!have_segment) {
        return false;
    }
    out[used] = '\0';
    return true;
}

bool xgrid_mods_xbe_identity(const uint8_t *xbe, size_t length,
                             uint32_t *title_id, uint32_t *version,
                             uint32_t *game_region)
{
    if (xbe == NULL || length < 0x11C) {
        return false;
    }
    if (mods_read_u32(xbe) != 0x48454258u) {
        return false;
    }

    uint32_t base = mods_read_u32(xbe + XGRID_XBE_OFFSET_BASE);
    uint32_t certificate = mods_read_u32(xbe + XGRID_XBE_OFFSET_CERTIFICATE);
    if (certificate < base) {
        return false;
    }
    uint64_t offset = (uint64_t)certificate - base;
    if (offset + 0xB0u > length) {
        return false;
    }

    if (title_id != NULL) {
        *title_id = mods_read_u32(xbe + (size_t)offset +
                                  XGRID_XBE_CERT_OFFSET_TITLE_ID);
    }
    if (game_region != NULL) {
        *game_region = mods_read_u32(xbe + (size_t)offset +
                                     XGRID_XBE_CERT_OFFSET_GAME_REGION);
    }
    if (version != NULL) {
        *version =
            mods_read_u32(xbe + (size_t)offset + XGRID_XBE_CERT_OFFSET_VERSION);
    }
    return true;
}

/* Returns how many bytes from a virtual address are in the same mapped file
 * range and loads the corresponding XBE file offset. */
static uint32_t mods_xbe_va_range(const uint8_t *xbe, size_t length,
                                  uint32_t va, uint32_t *offset)
{
    uint32_t base;
    uint32_t headers_size;
    uint32_t count;
    uint32_t table_addr;
    uint32_t header_end = 0x1000;

    if (xbe == NULL || length < 0x124 || mods_read_u32(xbe) != 0x48454258u) {
        return 0;
    }

    base = mods_read_u32(xbe + XGRID_XBE_OFFSET_BASE);
    headers_size = mods_read_u32(xbe + XGRID_XBE_OFFSET_HEADERS_SIZE);
    count = mods_read_u32(xbe + XGRID_XBE_OFFSET_SECTIONS);
    table_addr = mods_read_u32(xbe + XGRID_XBE_OFFSET_SECTION_TABLE);
    if (table_addr < base || count > 256) {
        return 0;
    }
    uint64_t table_offset = (uint64_t)table_addr - base;
    if (table_offset + (uint64_t)count * 0x38u > length) {
        return 0;
    }

    for (uint32_t i = 0; i < count; i++) {
        const uint8_t *section = xbe + (size_t)table_offset + i * 0x38u;
        uint32_t raw = mods_read_u32(section + 0x0C);
        if (raw < header_end) {
            header_end = raw;
        }
    }
    if (headers_size > header_end) {
        header_end = headers_size;
    }

    if (va >= base && va - base < header_end && (uint64_t)va - base <= length) {
        *offset = va - base;
        return (uint32_t)MIN((uint64_t)header_end - (va - base),
                             (uint64_t)length - *offset);
    }

    for (uint32_t i = 0; i < count; i++) {
        const uint8_t *section = xbe + (size_t)table_offset + i * 0x38u;
        uint32_t section_va = mods_read_u32(section + 0x04);
        uint32_t raw = mods_read_u32(section + 0x0C);
        uint32_t raw_size = mods_read_u32(section + 0x10);

        if (va < section_va || va - section_va >= raw_size) {
            continue;
        }
        uint64_t raw_offset = (uint64_t)raw + (va - section_va);
        if (raw_offset >= length) {
            return 0;
        }
        *offset = (uint32_t)raw_offset;
        return (uint32_t)MIN((uint64_t)raw_size - (va - section_va),
                             (uint64_t)length - raw_offset);
    }
    return 0;
}

/* ---- IPS ---- */

static bool ips_apply_to_buffer(const uint8_t *ips, size_t ips_len,
                                uint8_t *xbe, size_t xbe_len, char *why,
                                size_t why_size)
{
    uint8_t *copy;

    if (ips == NULL || ips_len < 8 || memcmp(ips, "PATCH", 5) != 0) {
        snprintf(why, why_size, "not an IPS patch");
        return false;
    }

    copy = g_try_malloc(xbe_len > 0 ? xbe_len : 1);
    if (copy == NULL) {
        snprintf(why, why_size, "out of memory");
        return false;
    }
    if (xbe_len > 0) {
        memcpy(copy, xbe, xbe_len);
    }

    size_t at = 5;
    bool ended = false;
    uint32_t records = 0;

    while (at + 3 <= ips_len) {
        if (memcmp(ips + at, "EOF", 3) == 0) {
            at += 3;
            ended = true;
            break;
        }
        if (at + 5 > ips_len) {
            break;
        }

        uint32_t offset = ((uint32_t)ips[at] << 16) |
                          ((uint32_t)ips[at + 1] << 8) | ips[at + 2];
        uint32_t length = ((uint32_t)ips[at + 3] << 8) | ips[at + 4];
        at += 5;

        const uint8_t *bytes;
        uint8_t rle_value = 0;
        if (length == 0) {
            if (at + 3 > ips_len) {
                goto bad;
            }
            length = ((uint32_t)ips[at] << 8) | ips[at + 1];
            rle_value = ips[at + 2];
            at += 3;
            bytes = NULL;
            if (length == 0) {
                goto bad;
            }
        } else {
            if (at + length > ips_len) {
                goto bad;
            }
            bytes = ips + at;
            at += length;
        }

        if ((uint64_t)offset + length > xbe_len) {
            snprintf(why, why_size,
                     "record at 0x%06X is past the end of the executable",
                     offset);
            g_free(copy);
            return false;
        }
        if (bytes != NULL) {
            memcpy(copy + offset, bytes, length);
        } else {
            memset(copy + offset, rle_value, length);
        }
        records++;
    }

    if (!ended || records == 0) {
        goto bad;
    }

    memcpy(xbe, copy, xbe_len);
    g_free(copy);
    return true;

bad:
    snprintf(why, why_size, "malformed IPS patch");
    g_free(copy);
    return false;
}

bool xgrid_mods_apply_ips(const uint8_t *ips, size_t ips_len, uint8_t *xbe,
                          size_t xbe_len, char *why, size_t why_size)
{
    return ips_apply_to_buffer(ips, ips_len, xbe, xbe_len, why, why_size);
}

/* ---- JMP ---- */

static void jmp_record_clear(XGridJmpRecord *record)
{
    g_free(record->find);
    g_free(record->repl);
    record->find = NULL;
    record->repl = NULL;
}

static void jmp_record_array_clear(GArray *array)
{
    if (array == NULL) {
        return;
    }
    for (guint i = 0; i < array->len; i++) {
        jmp_record_clear(&g_array_index(array, XGridJmpRecord, i));
    }
    g_array_free(array, TRUE);
}

static bool jmp_hex_line(const char *text, uint8_t **out, uint32_t *length)
{
    uint32_t digits = 0;
    int high = -1;

    for (const char *p = text; *p != '\0'; p++) {
        if (*p == ' ' || *p == '\t') {
            continue;
        }
        if (!mods_is_hex_digit(*p)) {
            return false;
        }
        int value = mods_hex_value(*p);
        if (high < 0) {
            high = value;
        } else {
            digits++;
            high = -1;
        }
    }
    if (high >= 0 || digits == 0) {
        return false;
    }

    uint8_t *bytes = g_try_new(uint8_t, digits);
    if (bytes == NULL) {
        return false;
    }
    uint32_t index = 0;
    high = -1;
    for (const char *p = text; *p != '\0'; p++) {
        if (*p == ' ' || *p == '\t') {
            continue;
        }
        int value = mods_hex_value(*p);
        if (high < 0) {
            high = value;
        } else {
            bytes[index++] = (uint8_t)((high << 4) | value);
            high = -1;
        }
    }

    *out = bytes;
    *length = digits;
    return true;
}

static uint32_t jmp_region_mask(const char *value)
{
    char upper[128];
    size_t n = 0;

    for (; value[n] != '\0' && n + 1 < sizeof(upper); n++) {
        upper[n] = (char)g_ascii_toupper((unsigned char)value[n]);
    }
    upper[n] = '\0';

    if (strstr(upper, "GLOBAL") != NULL || strstr(upper, "ALL") != NULL ||
        strstr(upper, "MULTI") != NULL || strstr(upper, "WORLD") != NULL ||
        strstr(upper, "ANY") != NULL) {
        return 7u;
    }

    uint32_t mask = 0;
    for (const char *p = strstr(upper, "NTSC"); p != NULL;
         p = strstr(p + 4, "NTSC")) {
        mask |= (p[4] == 'J' || (p[4] == '-' && p[5] == 'J')) ? 2u : 1u;
    }
    if (strstr(upper, "USA") != NULL || strstr(upper, "US_") != NULL ||
        strstr(upper, "CANADA") != NULL || strstr(upper, "NORTH") != NULL) {
        mask |= 1u;
    }
    if (strstr(upper, "JPN") != NULL || strstr(upper, "JAP") != NULL ||
        strstr(upper, "ASIA") != NULL) {
        mask |= 2u;
    }
    if (strstr(upper, "PAL") != NULL || strstr(upper, "EUR") != NULL ||
        strstr(upper, "ELSEWHERE") != NULL || strstr(upper, "AUS") != NULL) {
        mask |= 4u;
    }
    return mask;
}

static void jmp_parse_version(const char *value, XGridJmpPatch *patch)
{
    size_t digits = 0;
    while (mods_is_hex_digit(value[digits])) {
        digits++;
    }
    if (digits == 8 && (value[8] == '\0' || value[8] == ' ' ||
                        value[8] == '\t' || value[8] == '(')) {
        char title[9];
        memcpy(title, value, 8);
        title[8] = '\0';
        patch->title_id = (uint32_t)g_ascii_strtoull(title, NULL, 16);
    }

    for (const char *p = strchr(value, '{'); p != NULL && patch->crc_count < 16;
         p = strchr(p + 1, '{')) {
        size_t count = 0;
        while (mods_is_hex_digit(p[1 + count])) {
            count++;
        }
        if (count == 8 && p[9] == '}') {
            char crc[9];
            memcpy(crc, p + 1, 8);
            crc[8] = '\0';
            patch->crcs[patch->crc_count++] =
                (uint32_t)g_ascii_strtoull(crc, NULL, 16);
        }
    }
}

static void jmp_strip_note_tags(char *text)
{
    char *p = text;
    while ((p = strchr(p, '<')) != NULL) {
        const char *q = p + 1 + (p[1] == '/');
        size_t n = 0;
        while (n < 3 && g_ascii_isalpha((unsigned char)q[n])) {
            n++;
        }
        if (n == 0 || q[n] != '>') {
            p++;
            continue;
        }
        bool gap = n == 2 && (g_ascii_strncasecmp(q, "br", 2) == 0 ||
                              g_ascii_strncasecmp(q, "hr", 2) == 0);
        size_t tag = (size_t)(q + n + 1 - p);
        if (gap) {
            *p++ = ' ';
            memmove(p, p + tag - 1, strlen(p + tag - 1) + 1);
        } else {
            memmove(p, p + tag, strlen(p + tag) + 1);
        }
    }
}

static bool jmp_parse_text(char *text, XGridJmpPatch *patch)
{
    bool head = true;
    bool off = false;
    char *pending_find = NULL;
    int line_number = 0;
    GString *line_buffer = g_string_new(NULL);

    patch->title_id = 0;
    patch->regions = 0;
    patch->crc_count = 0;
    patch->records = g_array_new(FALSE, TRUE, sizeof(XGridJmpRecord));
    patch->bad = false;

    const char *cursor = text;
    while (true) {
        const char *newline = strchr(cursor, '\n');
        size_t length =
            newline != NULL ? (size_t)(newline - cursor) : strlen(cursor);
        g_string_truncate(line_buffer, 0);
        g_string_append_len(line_buffer, cursor, length);
        line_number++;
        bool done = newline == NULL;
        if (!done) {
            cursor = newline + 1;
        }

        char *line = mods_trim(line_buffer->str);
        if (*line == '\0') {
            if (done) {
                break;
            }
            continue;
        }

        if (*line == '#') {
            if (pending_find != NULL) {
                patch->bad = true;
            }
            pending_find = NULL;
            if (line_number > 1) {
                head = false;
                off = strstr(line, "[-]") != NULL;
            }
            if (done) {
                break;
            }
            continue;
        }

        char *equal = head ? strchr(line, '=') : NULL;
        if (equal != NULL) {
            *equal = '\0';
            char *key = mods_trim(line);
            char *value = mods_trim(equal + 1);
            if (g_ascii_strcasecmp(key, "version") == 0) {
                jmp_parse_version(value, patch);
            } else if (g_ascii_strcasecmp(key, "region") == 0) {
                patch->regions = jmp_region_mask(value);
            } else if (g_ascii_strcasecmp(key, "notes") == 0) {
                jmp_strip_note_tags(value);
            }
            if (done) {
                break;
            }
            continue;
        }
        head = false;

        char *colon = strchr(line, ':');
        XGridJmpRecord record;
        memset(&record, 0, sizeof(record));
        bool valid = false;

        if (colon != NULL) {
            *colon = '\0';
            const char *left = mods_trim(line);
            if (g_ascii_strcasecmp(left, "APPEND") == 0) {
                record.kind = 2;
                valid = jmp_hex_line(colon + 1, &record.repl, &record.length);
            } else {
                char *end = NULL;
                unsigned long offset = strtoul(left, &end, 16);
                record.kind = 1;
                record.offset = (uint32_t)offset;
                valid = offset <= UINT32_MAX && left[0] != '\0' &&
                        end != NULL && *end == '\0' &&
                        jmp_hex_line(colon + 1, &record.repl, &record.length);
            }
        } else if (pending_find == NULL) {
            pending_find = g_strdup(line);
            if (done) {
                break;
            }
            continue;
        } else {
            uint32_t find_length = 0;
            record.kind = 0;
            valid = jmp_hex_line(pending_find, &record.find, &find_length) &&
                    jmp_hex_line(line, &record.repl, &record.length) &&
                    find_length == record.length && find_length > 0;
            g_free(pending_find);
            pending_find = NULL;
        }

        if (!valid) {
            patch->bad = true;
            jmp_record_clear(&record);
        } else if (!off) {
            if (patch->records->len >= XGRID_JMP_MAX_RECORDS) {
                patch->bad = true;
                jmp_record_clear(&record);
            } else {
                g_array_append_val(patch->records, record);
            }
        } else {
            jmp_record_clear(&record);
        }

        if (done) {
            break;
        }
    }

    if (pending_find != NULL) {
        patch->bad = true;
        g_free(pending_find);
    }
    if (patch->records->len == 0) {
        patch->bad = true;
    }
    g_string_free(line_buffer, TRUE);
    return !patch->bad;
}

static void jmp_patch_clear(XGridJmpPatch *patch)
{
    jmp_record_array_clear(patch->records);
    memset(patch, 0, sizeof(*patch));
}

static bool jmp_load(const char *path, XGridJmpPatch *patch)
{
    char *text = NULL;
    size_t length = 0;

    memset(patch, 0, sizeof(*patch));
    if (!mods_read_text(path, &text, &length)) {
        return false;
    }
    bool ok = jmp_parse_text(text, patch);
    g_free(text);
    if (!ok) {
        jmp_patch_clear(patch);
    }
    return ok;
}

uint32_t xgrid_mods_jmp_title(const char *path)
{
    XGridJmpPatch patch;
    if (!jmp_load(path, &patch)) {
        return 0;
    }
    uint32_t title_id = patch.title_id;
    jmp_patch_clear(&patch);
    return title_id;
}

static uint32_t jmp_crc32(const uint8_t *data, size_t length)
{
    uint32_t crc = 0xFFFFFFFFu;

    for (size_t i = 0; i < length; i++) {
        crc ^= data[i];
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 1u) ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
    }
    return crc ^ 0xFFFFFFFFu;
}

static int64_t jmp_find_bytes(const uint8_t *data, size_t length,
                              const uint8_t *find, uint32_t find_len)
{
    if (find_len == 0 || find_len > length) {
        return -1;
    }
    for (size_t offset = 0; offset + find_len <= length; offset++) {
        if (memcmp(data + offset, find, find_len) == 0) {
            return (int64_t)offset;
        }
    }
    return -1;
}

static bool jmp_grow(uint8_t **data, size_t *capacity, size_t needed, char *why,
                     size_t why_size)
{
    if (needed > XGRID_MODS_MAX_EXECUTABLE) {
        snprintf(why, why_size, "the appended executable would exceed 64 MiB");
        return false;
    }
    if (needed <= *capacity) {
        return true;
    }

    size_t grown_capacity = *capacity > 0 ? *capacity : 1;
    while (grown_capacity < needed) {
        if (grown_capacity > XGRID_MODS_MAX_EXECUTABLE / 2) {
            grown_capacity = XGRID_MODS_MAX_EXECUTABLE;
        } else {
            grown_capacity *= 2;
        }
    }

    uint8_t *grown = g_try_realloc(*data, grown_capacity);
    if (grown == NULL) {
        snprintf(why, why_size, "out of memory");
        return false;
    }
    *data = grown;
    *capacity = grown_capacity;
    return true;
}

bool xgrid_mods_apply_jmp(const char *path, const uint8_t *xbe, size_t xbe_len,
                          const uint8_t *original_xbe, size_t original_len,
                          uint32_t title_id, uint32_t game_region,
                          uint8_t **out_xbe, size_t *out_len, char *why,
                          size_t why_size)
{
    const uint8_t *original = original_xbe != NULL ? original_xbe : xbe;
    size_t original_size = original_xbe != NULL ? original_len : xbe_len;
    XGridJmpPatch patch;
    uint8_t *work = NULL;
    size_t length = xbe_len;
    size_t capacity = 0;
    bool blind = false;
    uint32_t regions;

    if (out_xbe == NULL || out_len == NULL) {
        snprintf(why, why_size, "invalid JMP result");
        return false;
    }
    *out_xbe = NULL;
    *out_len = 0;

    if (!jmp_load(path, &patch)) {
        snprintf(why, why_size, "not a valid JMP patch");
        return false;
    }

    if (patch.title_id != 0 && patch.title_id != title_id) {
        snprintf(why, why_size, "made for another game (0x%08X)",
                 patch.title_id);
        goto fail;
    }

    if (patch.crc_count > 0) {
        uint32_t crc = jmp_crc32(original, original_size);
        bool matches = false;
        for (int i = 0; i < patch.crc_count; i++) {
            if (patch.crcs[i] == crc) {
                matches = true;
                break;
            }
        }
        if (!matches) {
            snprintf(why, why_size, "made for another build (CRC-32 %08X)",
                     crc);
            goto fail;
        }
    }

    for (guint i = 0; i < patch.records->len; i++) {
        int kind = g_array_index(patch.records, XGridJmpRecord, i).kind;
        if (kind == 1 || kind == 2) {
            blind = true;
            break;
        }
    }

    regions = patch.regions;
    const char *base = mods_basename(path);
    const char *group = strchr(base, '}');
    group = strchr(group != NULL ? group : base, '(');
    const char *group_end = group != NULL ? strchr(group, ')') : NULL;
    if (group_end != NULL && group_end - group < 120) {
        char region_text[128];
        size_t count = (size_t)(group_end - group - 1);
        memcpy(region_text, group + 1, count);
        region_text[count] = '\0';
        regions |= jmp_region_mask(region_text);
    }

    uint32_t sold = game_region & 7u;
    if (blind && patch.crc_count == 0 && regions != 0 && sold != 0 &&
        (regions & sold) == 0) {
        snprintf(why, why_size,
                 "offset or APPEND records target another region's executable");
        goto fail;
    }

    /*
     * The CRC checks the executable before patches (after any files/
     * replacement), but records apply to the current executable so a later
     * mod can override or revert bytes an earlier patch wrote. All records of
     * one JMP also see the bytes changed by its earlier records; APPEND adds
     * its bytes at the current end of the executable.
     */
    work = g_try_malloc(xbe_len > 0 ? xbe_len : 1);
    if (work == NULL) {
        snprintf(why, why_size, "out of memory");
        goto fail;
    }
    capacity = xbe_len;
    if (xbe_len > 0) {
        memcpy(work, xbe, xbe_len);
    }

    for (guint i = 0; i < patch.records->len; i++) {
        const XGridJmpRecord *record =
            &g_array_index(patch.records, XGridJmpRecord, i);
        if (record->kind == 2) {
            if (!jmp_grow(&work, &capacity, length + record->length, why,
                          why_size)) {
                g_free(work);
                goto fail;
            }
            memcpy(work + length, record->repl, record->length);
            length += record->length;
            continue;
        }

        int64_t offset =
            record->kind == 1 ?
                (int64_t)record->offset :
                jmp_find_bytes(work, length, record->find, record->length);
        if (offset < 0) {
            snprintf(why, why_size, "record %u bytes are not in the executable",
                     i + 1);
            g_free(work);
            goto fail;
        }
        if ((uint64_t)offset + record->length > length) {
            snprintf(why, why_size,
                     "record %u is past the end of the executable", i + 1);
            g_free(work);
            goto fail;
        }
        memcpy(work + offset, record->repl, record->length);
    }

    jmp_patch_clear(&patch);
    *out_xbe = work;
    *out_len = length;
    return true;

fail:
    jmp_patch_clear(&patch);
    return false;
}

/* ---- mod.txt and files/ ---- */

static void mod_file_op_free(gpointer data)
{
    XGridModFileOp *op = data;
    if (op == NULL) {
        return;
    }
    g_free(op->disc_path);
    g_free(op->host_path);
    g_free(op);
}

static void mod_patch_op_free(gpointer data)
{
    XGridModPatchOp *op = data;
    if (op == NULL) {
        return;
    }
    g_free(op->disc_path);
    g_free(op->label);
    g_free(op->ips);
    g_free(op->jmp_path);
    g_free(op->old_bytes);
    g_free(op->new_bytes);
    g_free(op);
}

static XGridModsPlan *mods_plan_new(void)
{
    XGridModsPlan *plan = g_new0(XGridModsPlan, 1);
    plan->files = g_ptr_array_new_with_free_func(mod_file_op_free);
    plan->patches = g_ptr_array_new_with_free_func(mod_patch_op_free);
    return plan;
}

void xgrid_mods_plan_free(XGridModsPlan *plan)
{
    if (plan == NULL) {
        return;
    }
    g_ptr_array_free(plan->files, TRUE);
    g_ptr_array_free(plan->patches, TRUE);
    g_free(plan);
}

size_t xgrid_mods_plan_file_count(const XGridModsPlan *plan)
{
    return plan != NULL ? plan->files->len : 0;
}

const XGridModFileOp *xgrid_mods_plan_file(const XGridModsPlan *plan,
                                           size_t index)
{
    if (plan == NULL || index >= plan->files->len) {
        return NULL;
    }
    return g_ptr_array_index(plan->files, index);
}

size_t xgrid_mods_plan_patch_count(const XGridModsPlan *plan)
{
    return plan != NULL ? plan->patches->len : 0;
}

const XGridModPatchOp *xgrid_mods_plan_patch(const XGridModsPlan *plan,
                                             size_t index)
{
    if (plan == NULL || index >= plan->patches->len) {
        return NULL;
    }
    return g_ptr_array_index(plan->patches, index);
}

uint32_t xgrid_mods_plan_refresh_hz(const XGridModsPlan *plan)
{
    return plan != NULL ? plan->refresh_hz : 0;
}

static void plan_add_file(XGridModsPlan *plan, XGridModFileKind kind,
                          const char *disc_path, const char *host_path)
{
    XGridModFileOp *op = g_new0(XGridModFileOp, 1);
    op->kind = kind;
    op->disc_path = g_strdup(disc_path);
    op->host_path = host_path != NULL ? g_strdup(host_path) : NULL;
    g_ptr_array_add(plan->files, op);
}

static void plan_add_patch(XGridModsPlan *plan, XGridModPatchOp *op)
{
    g_ptr_array_add(plan->patches, op);
}

static bool mods_header_value(char *line, char *key, size_t key_size,
                              const char **value)
{
    char *colon = strchr(line, ':');
    if (colon == NULL || colon == line || (size_t)(colon - line) >= key_size) {
        return false;
    }
    for (char *p = line; p < colon; p++) {
        if (!g_ascii_isalpha((unsigned char)*p)) {
            return false;
        }
        key[p - line] = (char)g_ascii_tolower((unsigned char)*p);
    }
    key[colon - line] = '\0';
    *value = mods_trim(colon + 1);
    return true;
}

static uint8_t *mods_parse_hex_bytes(const char *text, size_t *length,
                                     const char **end)
{
    GByteArray *bytes = g_byte_array_new();

    while (*text == ' ' || *text == '\t') {
        text++;
    }
    for (;;) {
        while (*text == ' ' || *text == '\t') {
            text++;
        }
        if (!mods_is_hex_digit(text[0]) || !mods_is_hex_digit(text[1])) {
            break;
        }
        int value = (mods_hex_value(text[0]) << 4) | mods_hex_value(text[1]);
        uint8_t byte = (uint8_t)value;
        g_byte_array_append(bytes, &byte, 1);
        text += 2;
    }
    if (end != NULL) {
        *end = text;
    }
    if (bytes->len == 0) {
        g_byte_array_free(bytes, TRUE);
        return NULL;
    }
    *length = bytes->len;
    return g_byte_array_free(bytes, FALSE);
}

static bool mod_txt_parse_line(XGridModsPlan *plan, const char *disc_path,
                               const char *label, XGridModPatchKind kind,
                               const char *line)
{
    while (*line == ' ' || *line == '\t') {
        line++;
    }
    if (*line == '\0' || *line == '#') {
        return true;
    }

    char *end = NULL;
    unsigned long va = strtoul(line, &end, 0);
    if (end == line || va > UINT32_MAX) {
        return false;
    }
    line = end;
    while (*line == ' ' || *line == '\t') {
        line++;
    }
    if (*line != ':') {
        return false;
    }
    line++;

    size_t first_len = 0;
    const char *after = NULL;
    uint8_t *first = mods_parse_hex_bytes(line, &first_len, &after);
    if (first == NULL) {
        return false;
    }
    while (*after == ' ' || *after == '\t') {
        after++;
    }

    uint8_t *old_bytes = NULL;
    uint8_t *new_bytes = first;
    size_t old_len = 0;
    size_t new_len = first_len;

    if (after[0] == '-' && after[1] == '>') {
        after += 2;
        while (*after == ' ' || *after == '\t') {
            after++;
        }
        size_t replacement_len = 0;
        const char *tail = NULL;
        uint8_t *replacement =
            mods_parse_hex_bytes(after, &replacement_len, &tail);
        if (replacement == NULL || replacement_len != first_len) {
            g_free(first);
            g_free(replacement);
            return false;
        }
        while (*tail == ' ' || *tail == '\t') {
            tail++;
        }
        if (*tail != '\0' && *tail != '#') {
            g_free(first);
            g_free(replacement);
            return false;
        }
        old_bytes = first;
        old_len = first_len;
        new_bytes = replacement;
        new_len = replacement_len;
    } else if (*after != '\0' && *after != '#') {
        g_free(first);
        return false;
    }

    if (new_len == 0 || new_len > XGRID_MODS_MAX_PATCH_BYTES ||
        old_len > XGRID_MODS_MAX_PATCH_BYTES) {
        g_free(old_bytes);
        g_free(new_bytes);
        return false;
    }

    XGridModPatchOp *op = g_new0(XGridModPatchOp, 1);
    op->kind = kind;
    op->disc_path = g_strdup(disc_path);
    op->label = g_strdup(label);
    op->va = (uint32_t)va;
    op->old_bytes = old_bytes;
    op->old_len = old_len;
    op->new_bytes = new_bytes;
    op->new_len = new_len;
    plan_add_patch(plan, op);
    return true;
}

static void mod_txt_parse_refresh(XGridModsPlan *plan, const char *value,
                                  const char *label)
{
    char *end = NULL;
    errno = 0;
    unsigned long hz = strtoul(value, &end, 10);

    while (end != NULL && (*end == ' ' || *end == '\t')) {
        end++;
    }
    if (end == value || errno != 0 || hz < XGRID_MODS_REFRESH_MIN_HZ ||
        hz > XGRID_MODS_REFRESH_MAX_HZ || (end != NULL && *end != '\0')) {
        fprintf(stderr,
                "xgrid-mods: %s: invalid refresh '%s' (expected %u..%u Hz)\n",
                label, value, XGRID_MODS_REFRESH_MIN_HZ,
                XGRID_MODS_REFRESH_MAX_HZ);
        return;
    }

    if (hz > plan->refresh_hz) {
        plan->refresh_hz = (uint32_t)hz;
    }
}

typedef enum XGridModTxtSection {
    XGRID_MOD_TXT_HEADERS = 0,
    XGRID_MOD_TXT_XBE,
    XGRID_MOD_TXT_UPDATE,
    XGRID_MOD_TXT_INVALID,
} XGridModTxtSection;

static void mod_txt_parse(XGridModsPlan *plan, const char *path,
                          const char *folder_label)
{
    char *text = NULL;
    size_t length = 0;
    XGridModTxtSection section_state = XGRID_MOD_TXT_HEADERS;
    char current_xbe[256] = "";

    if (!mods_read_text(path, &text, &length)) {
        return;
    }

    const char *cursor = text;
    while (true) {
        const char *newline = strchr(cursor, '\n');
        size_t line_length =
            newline != NULL ? (size_t)(newline - cursor) : strlen(cursor);
        char *line = g_try_malloc(line_length + 1);
        if (line == NULL) {
            break;
        }
        memcpy(line, cursor, line_length);
        line[line_length] = '\0';
        bool done = newline == NULL;
        if (!done) {
            cursor = newline + 1;
        }

        char *trimmed = mods_trim(line);
        if (*trimmed != '\0' && *trimmed != '#') {
            size_t trimmed_len = strlen(trimmed);
            if (trimmed[0] == '[' && trimmed_len > 2 &&
                trimmed[trimmed_len - 1] == ']') {
                trimmed[trimmed_len - 1] = '\0';
                char *section = mods_trim(trimmed + 1);
                current_xbe[0] = '\0';
                section_state = XGRID_MOD_TXT_INVALID;
                if (section[0] == '$' &&
                    (section[1] == 'u' || section[1] == 'U') &&
                    (section[2] == '\\' || section[2] == '/') &&
                    xgrid_mods_normalize_disc_path(section + 3, current_xbe,
                                                   sizeof(current_xbe))) {
                    section_state = XGRID_MOD_TXT_UPDATE;
                } else if (xgrid_mods_normalize_disc_path(
                               section, current_xbe, sizeof(current_xbe))) {
                    section_state = XGRID_MOD_TXT_XBE;
                } else {
                    current_xbe[0] = '\0';
                    fprintf(stderr,
                            "xgrid-mods: %s: invalid patch section [%s]\n",
                            folder_label, section);
                }
            } else if (section_state == XGRID_MOD_TXT_XBE ||
                       section_state == XGRID_MOD_TXT_UPDATE) {
                XGridModPatchKind kind = section_state == XGRID_MOD_TXT_UPDATE ?
                                             XGRID_MOD_PATCH_UPDATE_LINE :
                                             XGRID_MOD_PATCH_LINE;
                if (!mod_txt_parse_line(plan, current_xbe, folder_label, kind,
                                        trimmed)) {
                    fprintf(stderr,
                            "xgrid-mods: %s: [%s] \"%s\": not a patch line\n",
                            folder_label, current_xbe, trimmed);
                }
            } else if (section_state == XGRID_MOD_TXT_HEADERS) {
                char key[32];
                const char *value = NULL;
                if (mods_header_value(trimmed, key, sizeof(key), &value) &&
                    strcmp(key, "refresh") == 0 && value[0] != '\0') {
                    mod_txt_parse_refresh(plan, value, folder_label);
                }
            }
        }

        g_free(line);
        if (done) {
            break;
        }
    }

    g_free(text);
}

/* GLib's g_ptr_array_sort passes pointers to elements; this helper orders the
 * strings they point to. */
static gint mods_ptr_array_collate(gconstpointer left, gconstpointer right)
{
    const char *const *a = left;
    const char *const *b = right;
    return g_ascii_strcasecmp(*a, *b);
}

static void mod_files_scan(XGridModsPlan *plan, const char *host_root,
                           const char *relative, unsigned depth)
{
    if (depth > 64) {
        return;
    }
    char *host_dir = relative[0] == '\0' ?
                         g_strdup(host_root) :
                         g_build_filename(host_root, relative, NULL);
    GDir *directory = g_dir_open(host_dir, 0, NULL);
    if (directory == NULL) {
        g_free(host_dir);
        return;
    }

    GPtrArray *names = g_ptr_array_new_with_free_func(g_free);
    const char *name;
    while ((name = g_dir_read_name(directory)) != NULL) {
        if (strcmp(name, ".") == 0 || strcmp(name, "..") == 0) {
            continue;
        }
        g_ptr_array_add(names, g_strdup(name));
    }
    g_dir_close(directory);
    g_ptr_array_sort(names, mods_ptr_array_collate);

    for (guint i = 0; i < names->len; i++) {
        const char *entry = g_ptr_array_index(names, i);
        char *host_path = g_build_filename(host_dir, entry, NULL);
        GStatBuf st;
        if (g_file_test(host_path, G_FILE_TEST_IS_SYMLINK) ||
            g_stat(host_path, &st) != 0) {
            g_free(host_path);
            continue;
        }

        char *disc_path = relative[0] == '\0' ?
                              g_strdup(entry) :
                              g_strdup_printf("%s/%s", relative, entry);
        char normalized[4096];
        if (!xgrid_mods_normalize_disc_path(disc_path, normalized,
                                            sizeof(normalized))) {
            fprintf(stderr, "xgrid-mods: ignoring invalid overlay path '%s'\n",
                    disc_path);
            g_free(disc_path);
            g_free(host_path);
            continue;
        }

        if (S_ISDIR(st.st_mode)) {
            plan_add_file(plan, XGRID_MOD_DIR_ADD, normalized, NULL);
            mod_files_scan(plan, host_root, disc_path, depth + 1);
        } else if (S_ISREG(st.st_mode)) {
            plan_add_file(plan, XGRID_MOD_FILE_REPLACE, normalized, host_path);
        }

        g_free(disc_path);
        g_free(host_path);
    }

    g_ptr_array_free(names, TRUE);
    g_free(host_dir);
}

static gint mod_candidate_compare(gconstpointer left, gconstpointer right)
{
    const XGridModCandidate *const *a = left;
    const XGridModCandidate *const *b = right;
    int result = g_ascii_strcasecmp((*a)->id, (*b)->id);
    if (result != 0) {
        return result;
    }
    return g_ascii_strcasecmp((*a)->path, (*b)->path);
}

static void mod_candidate_free(gpointer data)
{
    XGridModCandidate *candidate = data;
    if (candidate == NULL) {
        return;
    }
    g_free(candidate->id);
    g_free(candidate->path);
    g_free(candidate);
}

static GPtrArray *list_directory_sorted(const char *directory)
{
    GDir *dir = g_dir_open(directory, 0, NULL);
    if (dir == NULL) {
        return NULL;
    }

    GPtrArray *names = g_ptr_array_new_with_free_func(g_free);
    const char *name;
    while ((name = g_dir_read_name(dir)) != NULL) {
        if (strcmp(name, ".") == 0 || strcmp(name, "..") == 0) {
            continue;
        }
        g_ptr_array_add(names, g_strdup(name));
    }
    g_dir_close(dir);
    g_ptr_array_sort(names, mods_ptr_array_collate);
    return names;
}

static void scan_mod_folder(const char *directory, GPtrArray *candidates,
                            GHashTable *seen)
{
    GPtrArray *names = list_directory_sorted(directory);
    if (names == NULL) {
        return;
    }

    for (guint index = 0; index < names->len; index++) {
        const char *name = g_ptr_array_index(names, index);
        char *path = g_build_filename(directory, name, NULL);
        GStatBuf st;
        if (g_file_test(path, G_FILE_TEST_IS_SYMLINK) ||
            g_stat(path, &st) != 0) {
            g_free(path);
            continue;
        }

        bool folder = false;
        bool jmp = false;
        char *id = NULL;
        if (S_ISDIR(st.st_mode)) {
            char *mod_txt = g_build_filename(path, "mod.txt", NULL);
            GStatBuf mod_st;
            if (!g_file_test(mod_txt, G_FILE_TEST_IS_SYMLINK) &&
                g_stat(mod_txt, &mod_st) == 0 && S_ISREG(mod_st.st_mode)) {
                folder = true;
                id = g_strdup(name);
            }
            g_free(mod_txt);
        } else if (S_ISREG(st.st_mode)) {
            if (mods_ends_with_ci(name, ".ips")) {
                id = g_strndup(name, strlen(name) - 4);
            } else if (mods_ends_with_ci(name, ".jmp")) {
                jmp = true;
                id = g_strndup(name, strlen(name) - 4);
            }
        }

        if (id != NULL) {
            char *key = g_ascii_strdown(id, -1);
            if (!g_hash_table_contains(seen, key)) {
                g_hash_table_add(seen, key);
                key = NULL;
                XGridModCandidate *candidate = g_new0(XGridModCandidate, 1);
                candidate->id = id;
                candidate->path = path;
                candidate->folder = folder;
                candidate->jmp = jmp;
                g_ptr_array_add(candidates, candidate);
                path = NULL;
                id = NULL;
            }
            g_free(key);
        }

        g_free(id);
        g_free(path);
    }
    g_ptr_array_free(names, TRUE);
}

static void scan_root_jmp(const char *directory, uint32_t title_id,
                          GPtrArray *candidates, GHashTable *seen)
{
    GPtrArray *names = list_directory_sorted(directory);
    if (names == NULL) {
        return;
    }

    for (guint index = 0; index < names->len; index++) {
        const char *name = g_ptr_array_index(names, index);
        if (!mods_ends_with_ci(name, ".jmp")) {
            continue;
        }
        char *path = g_build_filename(directory, name, NULL);
        GStatBuf st;
        if (g_file_test(path, G_FILE_TEST_IS_SYMLINK) ||
            g_stat(path, &st) != 0 || !S_ISREG(st.st_mode)) {
            g_free(path);
            continue;
        }

        uint32_t named_title = xgrid_mods_jmp_title(path);
        char *id = g_strndup(name, strlen(name) - 4);
        if (named_title == title_id) {
            char *key = g_ascii_strdown(id, -1);
            if (!g_hash_table_contains(seen, key)) {
                g_hash_table_add(seen, key);
                key = NULL;
                XGridModCandidate *candidate = g_new0(XGridModCandidate, 1);
                candidate->id = id;
                candidate->path = path;
                candidate->jmp = true;
                g_ptr_array_add(candidates, candidate);
                id = NULL;
                path = NULL;
            }
            g_free(key);
        }
        g_free(id);
        g_free(path);
    }
    g_ptr_array_free(names, TRUE);
}

static void plan_add_folder_mod(XGridModsPlan *plan, const char *folder_path,
                                const char *label)
{
    char *mod_txt = g_build_filename(folder_path, "mod.txt", NULL);
    char *files = g_build_filename(folder_path, "files", NULL);
    GStatBuf st;

    mod_txt_parse(plan, mod_txt, label);
    if (!g_file_test(files, G_FILE_TEST_IS_SYMLINK) &&
        g_stat(files, &st) == 0 && S_ISDIR(st.st_mode)) {
        mod_files_scan(plan, files, "", 0);
    }
    g_free(files);
    g_free(mod_txt);
}

bool xgrid_mods_plan_build(const char *mods_root, uint32_t title_id,
                           uint32_t version, uint32_t game_region,
                           XGridModsPlan **out_plan)
{
    XGridModsPlan *plan;

    (void)game_region;
    if (out_plan == NULL) {
        return false;
    }
    *out_plan = NULL;
    plan = mods_plan_new();
    if (mods_root == NULL || mods_root[0] == '\0') {
        *out_plan = plan;
        return true;
    }

    if (g_file_test(mods_root, G_FILE_TEST_IS_SYMLINK)) {
        *out_plan = plan;
        return true;
    }
    GStatBuf root_st;
    if (g_stat(mods_root, &root_st) != 0 || !S_ISDIR(root_st.st_mode)) {
        *out_plan = plan;
        return true;
    }

    GPtrArray *candidates = g_ptr_array_new_with_free_func(mod_candidate_free);
    GHashTable *seen =
        g_hash_table_new_full(g_str_hash, g_str_equal, g_free, NULL);

    char *title_key = g_strdup_printf("%08X", title_id);
    char *version_key = g_strdup_printf("%s.%u", title_key, version);
    char *version_dir = g_build_filename(mods_root, version_key, NULL);
    char *title_dir = g_build_filename(mods_root, title_key, NULL);

    scan_mod_folder(version_dir, candidates, seen);
    scan_mod_folder(title_dir, candidates, seen);
    scan_root_jmp(mods_root, title_id, candidates, seen);

    g_ptr_array_sort(candidates, mod_candidate_compare);

    for (guint i = 0; i < candidates->len; i++) {
        const XGridModCandidate *candidate = g_ptr_array_index(candidates, i);
        if (candidate->folder) {
            plan_add_folder_mod(plan, candidate->path, candidate->id);
        } else if (candidate->jmp) {
            uint32_t named_title = xgrid_mods_jmp_title(candidate->path);
            if (named_title != 0 && named_title != title_id) {
                fprintf(stderr,
                        "xgrid-mods: %s: made for title 0x%08X, skipped\n",
                        candidate->id, named_title);
                continue;
            }
            XGridModPatchOp *op = g_new0(XGridModPatchOp, 1);
            op->kind = XGRID_MOD_PATCH_JMP;
            op->disc_path = g_strdup("default.xbe");
            op->label = g_strdup(candidate->id);
            op->jmp_path = g_strdup(candidate->path);
            plan_add_patch(plan, op);
        } else {
            uint8_t *ips = NULL;
            size_t ips_len = 0;
            if (!mods_read_file(candidate->path, &ips, &ips_len) ||
                ips_len < 8 || memcmp(ips, "PATCH", 5) != 0) {
                fprintf(stderr, "xgrid-mods: %s: not a readable IPS patch\n",
                        candidate->id);
                g_free(ips);
                continue;
            }
            XGridModPatchOp *op = g_new0(XGridModPatchOp, 1);
            op->kind = XGRID_MOD_PATCH_IPS;
            op->disc_path = g_strdup("default.xbe");
            op->label = g_strdup(candidate->id);
            op->ips = ips;
            op->ips_len = ips_len;
            plan_add_patch(plan, op);
        }
    }

    g_ptr_array_free(candidates, TRUE);
    g_hash_table_destroy(seen);
    g_free(title_dir);
    g_free(version_dir);
    g_free(version_key);
    g_free(title_key);

    *out_plan = plan;
    return true;
}

bool xgrid_mods_apply_line_offset(const XGridModPatchOp *op, uint8_t *xbe,
                                  size_t xbe_len, uint32_t *offset_out,
                                  char *why, size_t why_size)
{
    uint32_t offset = 0;
    uint32_t available;

    if (op == NULL ||
        (op->kind != XGRID_MOD_PATCH_LINE &&
         op->kind != XGRID_MOD_PATCH_UPDATE_LINE) ||
        xbe == NULL) {
        snprintf(why, why_size, "invalid line patch");
        return false;
    }

    available = mods_xbe_va_range(xbe, xbe_len, op->va, &offset);
    if (available < op->new_len || offset + op->new_len > xbe_len) {
        snprintf(why, why_size, "0x%08X is not in the executable's loaded data",
                 op->va);
        return false;
    }

    if (op->old_len > 0) {
        if (op->old_len != op->new_len) {
            snprintf(why, why_size, "old/new byte count differs");
            return false;
        }
        if (memcmp(xbe + offset, op->old_bytes, op->old_len) != 0) {
            snprintf(why, why_size,
                     "0x%08X does not hold the expected old bytes", op->va);
            return false;
        }
    }

    memcpy(xbe + offset, op->new_bytes, op->new_len);
    if (offset_out != NULL) {
        *offset_out = offset;
    }
    return true;
}

bool xgrid_mods_apply_line(const XGridModPatchOp *op, uint8_t *xbe,
                           size_t xbe_len, char *why, size_t why_size)
{
    return xgrid_mods_apply_line_offset(op, xbe, xbe_len, NULL, why, why_size);
}
