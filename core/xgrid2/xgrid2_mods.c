/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - community mods.
 *
 * Parses the XGrid community mod formats (IPS, Jay's Magic Patcher .JMP and
 * mod.txt plus files/ overlays) and translates the resolved plan into the
 * manifest xbased consumes when the disc opens. Format handling follows
 * core/xgrid-core/block/xgrid-mods.c (GPL-2.0-or-later, same project), adapted
 * to the dependency-free host.
 */
#include "xgrid2_mods.h"

#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#ifdef _WIN32
#include <direct.h>
#include <process.h>
#define MOD_PID() ((unsigned)_getpid())
#define MOD_MKDIR(path) _mkdir(path)
#define MOD_RMDIR(path) _rmdir(path)
#else
#include <unistd.h>
#define MOD_PID() ((unsigned)getpid())
#define MOD_MKDIR(path) mkdir((path), 0775)
#define MOD_RMDIR(path) rmdir(path)
#endif

#define MODS_MAX_DOCUMENT (4u * 1024u * 1024u)
#define MODS_MAX_LINE 8192u
#define MODS_MAX_PATCH_BYTES 512u
#define MODS_JMP_MAX_RECORDS 8192
#define MODS_MAX_EXECUTABLE (64u * 1024u * 1024u)

#define XBE_OFFSET_BASE 0x104u
#define XBE_OFFSET_HEADERS_SIZE 0x108u
#define XBE_OFFSET_CERTIFICATE 0x118u
#define XBE_OFFSET_SECTIONS 0x11Cu
#define XBE_OFFSET_SECTION_TABLE 0x120u
#define XBE_CERT_OFFSET_TITLE_ID 0x08u
#define XBE_CERT_OFFSET_GAME_REGION 0xA0u
#define XBE_CERT_OFFSET_VERSION 0xACu

#define MODS_REFRESH_MIN_HZ 20u
#define MODS_REFRESH_MAX_HZ 480u

/* --------------------------------------------------------------- helpers */

static void mods_set_error(char *error, size_t error_size, const char *text)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", text != NULL ? text : "");
    }
}

static uint32_t mods_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static char mods_lower(char c)
{
    return (c >= 'A' && c <= 'Z') ? (char)(c - 'A' + 'a') : c;
}

static char mods_upper(char c)
{
    return (c >= 'a' && c <= 'z') ? (char)(c - 'a' + 'A') : c;
}

static int mods_aci_cmp(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0') {
        unsigned char ca = (unsigned char)mods_lower(*a);
        unsigned char cb = (unsigned char)mods_lower(*b);
        if (ca != cb) {
            return ca < cb ? -1 : 1;
        }
        a++;
        b++;
    }
    unsigned char ca = (unsigned char)mods_lower(*a);
    unsigned char cb = (unsigned char)mods_lower(*b);
    return ca == cb ? 0 : ca < cb ? -1 : 1;
}

static char *mods_strdup(const char *source)
{
    if (source == NULL) {
        return NULL;
    }
    size_t length = strlen(source);
    char *out = malloc(length + 1u);
    if (out != NULL) {
        memcpy(out, source, length + 1u);
    }
    return out;
}

static char *mods_strndup(const char *source, size_t length)
{
    if (source == NULL) {
        return NULL;
    }
    char *out = malloc(length + 1u);
    if (out != NULL) {
        memcpy(out, source, length);
        out[length] = '\0';
    }
    return out;
}

static char *mods_lower_dup(const char *source)
{
    char *out = mods_strdup(source);
    if (out != NULL) {
        for (char *p = out; *p != '\0'; p++) {
            *p = mods_lower(*p);
        }
    }
    return out;
}

static char *mods_trim(char *text)
{
    while (*text == ' ' || *text == '\t') {
        text++;
    }
    size_t length = strlen(text);
    while (length > 0 && (text[length - 1] == ' ' || text[length - 1] == '\t' ||
                          text[length - 1] == '\r' || text[length - 1] == '\n')) {
        text[--length] = '\0';
    }
    return text;
}

static bool mods_ends_with_ci(const char *text, const char *suffix)
{
    size_t length = strlen(text);
    size_t tail = strlen(suffix);
    if (length <= tail) {
        return false;
    }
    for (size_t i = 0; i < tail; i++) {
        if (mods_lower(text[length - tail + i]) != mods_lower(suffix[i])) {
            return false;
        }
    }
    return true;
}

static bool mods_is_hex_digit(char c)
{
    return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') ||
           (c >= 'A' && c <= 'F');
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

static char *mods_path_join(const char *left, const char *right)
{
    size_t a = strlen(left);
    size_t b = strlen(right);
    bool sep = a > 0 && left[a - 1] != '/' && left[a - 1] != '\\' &&
               b > 0 && right[0] != '/' && right[0] != '\\';
    char *out = malloc(a + b + (sep ? 2u : 1u));
    if (out == NULL) {
        return NULL;
    }
    memcpy(out, left, a);
    size_t at = a;
    if (sep) {
        out[at++] = '/';
    }
    memcpy(out + at, right, b);
    out[at + b] = '\0';
    return out;
}

static bool mods_is_symlink(const char *path)
{
#ifdef _WIN32
    (void)path;
    return false;
#else
    struct stat st;
    return path != NULL && lstat(path, &st) == 0 && S_ISLNK(st.st_mode);
#endif
}

static bool mods_path_info(const char *path, bool *is_dir, long long *size)
{
    struct stat st;
    if (path == NULL || mods_is_symlink(path) || stat(path, &st) != 0) {
        return false;
    }
    if (is_dir != NULL) {
        *is_dir = S_ISDIR(st.st_mode);
    }
    if (size != NULL) {
        *size = (long long)st.st_size;
    }
    return true;
}

static bool mods_is_regular(const char *path, long long *size)
{
    bool is_dir = false;
    if (!mods_path_info(path, &is_dir, size) || is_dir) {
        return false;
    }
    return true;
}

static bool mods_read_limited(const char *path, size_t max, uint8_t **data_out,
                              size_t *length_out)
{
    if (path == NULL || data_out == NULL || length_out == NULL) {
        return false;
    }
    *data_out = NULL;
    *length_out = 0;
    if (mods_is_symlink(path)) {
        return false;
    }
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        return false;
    }
    if (fseek(file, 0, SEEK_END) != 0) {
        fclose(file);
        return false;
    }
    long end = ftell(file);
    if (end < 0 || (unsigned long long)end > max) {
        fclose(file);
        return false;
    }
    if (fseek(file, 0, SEEK_SET) != 0) {
        fclose(file);
        return false;
    }
    size_t length = (size_t)end;
    uint8_t *buffer = malloc(length > 0 ? length : 1u);
    if (buffer == NULL) {
        fclose(file);
        return false;
    }
    if (length > 0 && fread(buffer, 1, length, file) != length) {
        free(buffer);
        fclose(file);
        return false;
    }
    fclose(file);
    *data_out = buffer;
    *length_out = length;
    return true;
}

static bool mods_read_text(const char *path, char **text_out, size_t *length_out)
{
    uint8_t *data = NULL;
    size_t length = 0;
    if (!mods_read_limited(path, MODS_MAX_DOCUMENT, &data, &length)) {
        return false;
    }
    char *copy = malloc(length + 1u);
    if (copy == NULL) {
        free(data);
        return false;
    }
    if (length > 0) {
        memcpy(copy, data, length);
    }
    copy[length] = '\0';
    free(data);
    *text_out = copy;
    if (length_out != NULL) {
        *length_out = length;
    }
    return true;
}

static bool mods_write_all(const char *path, const uint8_t *data, size_t length)
{
    FILE *file = fopen(path, "wb");
    if (file == NULL) {
        return false;
    }
    bool ok = length == 0 || fwrite(data, 1, length, file) == length;
    if (fclose(file) != 0) {
        ok = false;
    }
    return ok;
}

/* ----------------------------------------------------------- string lists */

typedef struct ModStringList {
    char **items;
    size_t count;
    size_t capacity;
} ModStringList;

static void mods_string_list_free(ModStringList *list)
{
    for (size_t i = 0; i < list->count; i++) {
        free(list->items[i]);
    }
    free(list->items);
    memset(list, 0, sizeof(*list));
}

static bool mods_string_list_push_owned(ModStringList *list, char *item)
{
    if (list->count == list->capacity) {
        size_t capacity = list->capacity ? list->capacity * 2u : 16u;
        char **grown = realloc(list->items, capacity * sizeof(*grown));
        if (grown == NULL) {
            free(item);
            return false;
        }
        list->items = grown;
        list->capacity = capacity;
    }
    list->items[list->count++] = item;
    return true;
}

static bool mods_string_list_push_copy(ModStringList *list, const char *item)
{
    char *copy = mods_strdup(item);
    if (copy == NULL) {
        return false;
    }
    return mods_string_list_push_owned(list, copy);
}

static bool mods_string_list_contains(const ModStringList *list,
                                      const char *item)
{
    char *key = mods_lower_dup(item);
    if (key == NULL) {
        return false;
    }
    bool found = false;
    for (size_t i = 0; i < list->count && !found; i++) {
        found = mods_aci_cmp(list->items[i], key) == 0;
    }
    free(key);
    return found;
}

static int mods_string_cmp_ci(const void *left, const void *right)
{
    const char *a = *(const char *const *)left;
    const char *b = *(const char *const *)right;
    int cmp = mods_aci_cmp(a, b);
    return cmp != 0 ? cmp : strcmp(a, b);
}

static bool mods_list_directory(const char *directory, ModStringList *out)
{
    memset(out, 0, sizeof(*out));
    DIR *dir = opendir(directory);
    if (dir == NULL) {
        return false;
    }
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0) {
            continue;
        }
        if (!mods_string_list_push_copy(out, entry->d_name)) {
            closedir(dir);
            mods_string_list_free(out);
            return false;
        }
    }
    closedir(dir);
    if (out->count > 1) {
        qsort(out->items, out->count, sizeof(*out->items), mods_string_cmp_ci);
    }
    return true;
}

/* ------------------------------------------------------------- XBE helpers */

bool xgrid2_mods_normalize_disc_path(const char *source, char *out,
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

bool xgrid2_mods_xbe_identity(const uint8_t *xbe, size_t length,
                              uint32_t *title_id, uint32_t *version,
                              uint32_t *game_region)
{
    if (xbe == NULL || length < 0x11Cu) {
        return false;
    }
    if (mods_rd32(xbe) != 0x48454258u) {
        return false;
    }
    uint32_t base = mods_rd32(xbe + XBE_OFFSET_BASE);
    uint32_t certificate = mods_rd32(xbe + XBE_OFFSET_CERTIFICATE);
    if (certificate < base) {
        return false;
    }
    uint64_t offset = (uint64_t)certificate - base;
    if (offset + 0xB0u > length) {
        return false;
    }
    if (title_id != NULL) {
        *title_id = mods_rd32(xbe + (size_t)offset + XBE_CERT_OFFSET_TITLE_ID);
    }
    if (game_region != NULL) {
        *game_region =
            mods_rd32(xbe + (size_t)offset + XBE_CERT_OFFSET_GAME_REGION);
    }
    if (version != NULL) {
        *version = mods_rd32(xbe + (size_t)offset + XBE_CERT_OFFSET_VERSION);
    }
    return true;
}

static uint32_t mods_xbe_va_range(const uint8_t *xbe, size_t length,
                                  uint32_t va, uint32_t *offset)
{
    uint32_t base;
    uint32_t headers_size;
    uint32_t count;
    uint32_t table_addr;
    uint32_t header_end = 0x1000;

    if (xbe == NULL || length < 0x124 || mods_rd32(xbe) != 0x48454258u) {
        return 0;
    }
    base = mods_rd32(xbe + XBE_OFFSET_BASE);
    headers_size = mods_rd32(xbe + XBE_OFFSET_HEADERS_SIZE);
    count = mods_rd32(xbe + XBE_OFFSET_SECTIONS);
    table_addr = mods_rd32(xbe + XBE_OFFSET_SECTION_TABLE);
    if (table_addr < base || count > 256) {
        return 0;
    }
    uint64_t table_offset = (uint64_t)table_addr - base;
    if (table_offset + (uint64_t)count * 0x38u > length) {
        return 0;
    }

    for (uint32_t i = 0; i < count; i++) {
        const uint8_t *section =
            xbe + (size_t)table_offset + (size_t)i * 0x38u;
        uint32_t raw = mods_rd32(section + 0x0C);
        if (raw < header_end) {
            header_end = raw;
        }
    }
    if (headers_size > header_end) {
        header_end = headers_size;
    }
    if (va >= base && va - base < header_end && (uint64_t)va - base <= length) {
        *offset = va - base;
        uint64_t left = (uint64_t)header_end - (va - base);
        uint64_t rest = (uint64_t)length - *offset;
        return (uint32_t)(left < rest ? left : rest);
    }

    for (uint32_t i = 0; i < count; i++) {
        const uint8_t *section =
            xbe + (size_t)table_offset + (size_t)i * 0x38u;
        uint32_t section_va = mods_rd32(section + 0x04);
        uint32_t raw = mods_rd32(section + 0x0C);
        uint32_t raw_size = mods_rd32(section + 0x10);
        if (va < section_va || va - section_va >= raw_size) {
            continue;
        }
        uint64_t raw_offset = (uint64_t)raw + (va - section_va);
        if (raw_offset >= length) {
            return 0;
        }
        *offset = (uint32_t)raw_offset;
        uint64_t left = (uint64_t)raw_size - (va - section_va);
        uint64_t rest = (uint64_t)length - raw_offset;
        return (uint32_t)(left < rest ? left : rest);
    }
    return 0;
}

static bool mods_apply_line(uint32_t va, const uint8_t *old_bytes,
                            size_t old_len, const uint8_t *new_bytes,
                            size_t new_len, uint8_t *xbe, size_t xbe_len,
                            char *why, size_t why_size)
{
    uint32_t offset = 0;
    if (xbe == NULL || new_bytes == NULL || new_len == 0 ||
        new_len > MODS_MAX_PATCH_BYTES) {
        snprintf(why, why_size, "invalid line patch");
        return false;
    }
    uint32_t available = mods_xbe_va_range(xbe, xbe_len, va, &offset);
    if (available < new_len || (size_t)offset + new_len > xbe_len) {
        snprintf(why, why_size,
                 "0x%08X is not in the executable's loaded data", va);
        return false;
    }
    if (old_len > 0) {
        if (old_len != new_len) {
            snprintf(why, why_size, "old/new byte count differs");
            return false;
        }
        if (old_bytes == NULL || memcmp(xbe + offset, old_bytes, old_len) != 0) {
            snprintf(why, why_size,
                     "0x%08X does not hold the expected old bytes", va);
            return false;
        }
    }
    memcpy(xbe + offset, new_bytes, new_len);
    return true;
}

/* ------------------------------------------------------------------ IPS */

bool xgrid2_mods_apply_ips(const uint8_t *ips, size_t ips_len, uint8_t *xbe,
                           size_t xbe_len, char *why, size_t why_size)
{
    if (ips == NULL || ips_len < 8 || memcmp(ips, "PATCH", 5) != 0) {
        snprintf(why, why_size, "not an IPS patch");
        return false;
    }
    uint8_t *copy = malloc(xbe_len > 0 ? xbe_len : 1u);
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

        const uint8_t *bytes = NULL;
        uint8_t rle_value = 0;
        if (length == 0) {
            if (at + 3 > ips_len) {
                goto bad;
            }
            length = ((uint32_t)ips[at] << 8) | ips[at + 1];
            rle_value = ips[at + 2];
            at += 3;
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
            free(copy);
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
    free(copy);
    return true;

bad:
    snprintf(why, why_size, "malformed IPS patch");
    free(copy);
    return false;
}

/* ------------------------------------------------------------------ JMP */

typedef struct ModJmpRecord {
    int kind; /* 0 find/replace, 1 offset, 2 append */
    uint32_t offset;
    uint8_t *find;
    uint8_t *repl;
    uint32_t length;
} ModJmpRecord;

typedef struct ModJmpPatch {
    uint32_t title_id;
    uint32_t regions;
    uint32_t crcs[16];
    int crc_count;
    ModJmpRecord *records;
    size_t count;
    size_t capacity;
    bool bad;
} ModJmpPatch;

static void mods_jmp_record_clear(ModJmpRecord *record)
{
    free(record->find);
    free(record->repl);
    record->find = NULL;
    record->repl = NULL;
}

static void mods_jmp_clear(ModJmpPatch *patch)
{
    for (size_t i = 0; i < patch->count; i++) {
        mods_jmp_record_clear(&patch->records[i]);
    }
    free(patch->records);
    memset(patch, 0, sizeof(*patch));
}

static bool mods_jmp_add_record(ModJmpPatch *patch, ModJmpRecord record)
{
    if (patch->count >= MODS_JMP_MAX_RECORDS) {
        mods_jmp_record_clear(&record);
        patch->bad = true;
        return false;
    }
    if (patch->count == patch->capacity) {
        size_t capacity = patch->capacity ? patch->capacity * 2u : 32u;
        ModJmpRecord *grown =
            realloc(patch->records, capacity * sizeof(*grown));
        if (grown == NULL) {
            mods_jmp_record_clear(&record);
            patch->bad = true;
            return false;
        }
        patch->records = grown;
        patch->capacity = capacity;
    }
    patch->records[patch->count++] = record;
    return true;
}

static bool mods_jmp_hex_line(const char *text, uint8_t **out,
                              uint32_t *length)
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
    uint8_t *bytes = malloc(digits);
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

static uint32_t mods_jmp_region_mask(const char *value)
{
    char upper[128];
    size_t n = 0;
    for (; value[n] != '\0' && n + 1 < sizeof(upper); n++) {
        upper[n] = mods_upper(value[n]);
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

static void mods_jmp_parse_version(const char *value, ModJmpPatch *patch)
{
    size_t digits = 0;
    while (mods_is_hex_digit(value[digits])) {
        digits++;
    }
    if (digits == 8 &&
        (value[8] == '\0' || value[8] == ' ' || value[8] == '\t' ||
         value[8] == '(')) {
        char title[9];
        memcpy(title, value, 8);
        title[8] = '\0';
        patch->title_id = (uint32_t)strtoul(title, NULL, 16);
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
                (uint32_t)strtoul(crc, NULL, 16);
        }
    }
}

static void mods_jmp_strip_note_tags(char *text)
{
    char *p = text;
    while ((p = strchr(p, '<')) != NULL) {
        const char *q = p + 1 + (p[1] == '/');
        size_t n = 0;
        while (n < 3 && ((q[n] >= 'a' && q[n] <= 'z') ||
                         (q[n] >= 'A' && q[n] <= 'Z'))) {
            n++;
        }
        if (n == 0 || q[n] != '>') {
            p++;
            continue;
        }
        bool gap = n == 2 &&
                   (((q[0] == 'b' || q[0] == 'B') &&
                     (q[1] == 'r' || q[1] == 'R')) ||
                    ((q[0] == 'h' || q[0] == 'H') &&
                     (q[1] == 'r' || q[1] == 'R')));
        size_t tag = (size_t)(q + n + 1 - p);
        if (gap) {
            *p++ = ' ';
            memmove(p, p + tag - 1, strlen(p + tag - 1) + 1);
        } else {
            memmove(p, p + tag, strlen(p + tag) + 1);
        }
    }
}

static bool mods_jmp_parse_text(char *text, ModJmpPatch *patch)
{
    bool head = true;
    bool off = false;
    char *pending_find = NULL;
    int line_number = 0;

    memset(patch, 0, sizeof(*patch));
    char *cursor = text;
    while (true) {
        char *newline = strchr(cursor, '\n');
        bool done = newline == NULL;
        char *line_start = cursor;
        if (newline != NULL) {
            *newline = '\0';
            cursor = newline + 1;
        } else {
            cursor += strlen(cursor);
        }
        line_number++;
        char *line = mods_trim(line_start);
        if (*line == '\0') {
            if (done) {
                break;
            }
            continue;
        }
        if (*line == '#') {
            if (pending_find != NULL) {
                patch->bad = true;
                free(pending_find);
                pending_find = NULL;
            }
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
            if (mods_aci_cmp(key, "version") == 0) {
                mods_jmp_parse_version(value, patch);
            } else if (mods_aci_cmp(key, "region") == 0) {
                patch->regions = mods_jmp_region_mask(value);
            } else if (mods_aci_cmp(key, "notes") == 0) {
                mods_jmp_strip_note_tags(value);
            }
            if (done) {
                break;
            }
            continue;
        }
        head = false;

        char *colon = strchr(line, ':');
        ModJmpRecord record;
        memset(&record, 0, sizeof(record));
        bool valid = false;
        if (colon != NULL) {
            *colon = '\0';
            const char *left = mods_trim(line);
            if (mods_aci_cmp(left, "APPEND") == 0) {
                record.kind = 2;
                valid = mods_jmp_hex_line(colon + 1, &record.repl,
                                          &record.length);
            } else {
                char *end = NULL;
                unsigned long offset = strtoul(left, &end, 16);
                record.kind = 1;
                record.offset = (uint32_t)offset;
                valid = offset <= UINT32_MAX && left[0] != '\0' &&
                        end != NULL && *end == '\0' &&
                        mods_jmp_hex_line(colon + 1, &record.repl,
                                          &record.length);
            }
        } else if (pending_find == NULL) {
            pending_find = mods_strdup(line);
            if (done) {
                break;
            }
            continue;
        } else {
            uint32_t find_length = 0;
            record.kind = 0;
            valid = mods_jmp_hex_line(pending_find, &record.find,
                                      &find_length) &&
                    mods_jmp_hex_line(line, &record.repl, &record.length) &&
                    find_length == record.length && find_length > 0;
            free(pending_find);
            pending_find = NULL;
        }
        if (!valid) {
            patch->bad = true;
            mods_jmp_record_clear(&record);
        } else if (!off) {
            mods_jmp_add_record(patch, record);
        } else {
            mods_jmp_record_clear(&record);
        }
        if (done) {
            break;
        }
    }
    if (pending_find != NULL) {
        patch->bad = true;
        free(pending_find);
    }
    if (patch->count == 0) {
        patch->bad = true;
    }
    return !patch->bad;
}

static bool mods_jmp_load(const char *path, ModJmpPatch *patch)
{
    char *text = NULL;
    size_t length = 0;
    memset(patch, 0, sizeof(*patch));
    if (!mods_read_text(path, &text, &length)) {
        return false;
    }
    bool ok = mods_jmp_parse_text(text, patch);
    free(text);
    if (!ok) {
        mods_jmp_clear(patch);
    }
    return ok;
}

uint32_t xgrid2_mods_jmp_title(const char *path)
{
    ModJmpPatch patch;
    if (!mods_jmp_load(path, &patch)) {
        return 0;
    }
    uint32_t title_id = patch.title_id;
    mods_jmp_clear(&patch);
    return title_id;
}

static uint32_t mods_jmp_crc32(const uint8_t *data, size_t length)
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

static int64_t mods_jmp_find_bytes(const uint8_t *data, size_t length,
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

static bool mods_jmp_grow(uint8_t **data, size_t *capacity, size_t needed,
                          char *why, size_t why_size)
{
    if (needed > MODS_MAX_EXECUTABLE) {
        snprintf(why, why_size, "the appended executable would exceed 64 MiB");
        return false;
    }
    if (needed <= *capacity) {
        return true;
    }
    size_t grown_capacity = *capacity > 0 ? *capacity : 1;
    while (grown_capacity < needed) {
        if (grown_capacity > MODS_MAX_EXECUTABLE / 2) {
            grown_capacity = MODS_MAX_EXECUTABLE;
        } else {
            grown_capacity *= 2;
        }
    }
    uint8_t *grown = realloc(*data, grown_capacity);
    if (grown == NULL) {
        snprintf(why, why_size, "out of memory");
        return false;
    }
    *data = grown;
    *capacity = grown_capacity;
    return true;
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

bool xgrid2_mods_apply_jmp(const char *path, const uint8_t *xbe, size_t xbe_len,
                           const uint8_t *original_xbe, size_t original_len,
                           uint32_t title_id, uint32_t game_region,
                           uint8_t **out_xbe, size_t *out_len, char *why,
                           size_t why_size)
{
    const uint8_t *original = original_xbe != NULL ? original_xbe : xbe;
    size_t original_size = original_xbe != NULL ? original_len : xbe_len;
    ModJmpPatch patch;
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

    if (!mods_jmp_load(path, &patch)) {
        snprintf(why, why_size, "not a valid JMP patch");
        return false;
    }
    if (patch.title_id != 0 && patch.title_id != title_id) {
        snprintf(why, why_size, "made for another game (0x%08X)",
                 patch.title_id);
        goto fail;
    }
    if (patch.crc_count > 0) {
        uint32_t crc = mods_jmp_crc32(original, original_size);
        bool matches = false;
        for (int i = 0; i < patch.crc_count; i++) {
            if (patch.crcs[i] == crc) {
                matches = true;
                break;
            }
        }
        if (!matches) {
            snprintf(why, why_size, "made for another build (CRC-32 %08X)", crc);
            goto fail;
        }
    }
    for (size_t i = 0; i < patch.count; i++) {
        if (patch.records[i].kind == 1 || patch.records[i].kind == 2) {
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
        regions |= mods_jmp_region_mask(region_text);
    }
    uint32_t sold = game_region & 7u;
    if (blind && patch.crc_count == 0 && regions != 0 && sold != 0 &&
        (regions & sold) == 0) {
        snprintf(why, why_size,
                 "offset or APPEND records target another region's executable");
        goto fail;
    }

    work = malloc(xbe_len > 0 ? xbe_len : 1u);
    if (work == NULL) {
        snprintf(why, why_size, "out of memory");
        goto fail;
    }
    capacity = xbe_len;
    if (xbe_len > 0) {
        memcpy(work, xbe, xbe_len);
    }

    for (size_t i = 0; i < patch.count; i++) {
        const ModJmpRecord *record = &patch.records[i];
        if (record->kind == 2) {
            if (!mods_jmp_grow(&work, &capacity, length + record->length, why,
                               why_size)) {
                free(work);
                goto fail;
            }
            memcpy(work + length, record->repl, record->length);
            length += record->length;
            continue;
        }
        int64_t offset =
            record->kind == 1
                ? (int64_t)record->offset
                : mods_jmp_find_bytes(work, length, record->find,
                                      record->length);
        if (offset < 0) {
            snprintf(why, why_size, "record %u bytes are not in the executable",
                     (unsigned)(i + 1));
            free(work);
            goto fail;
        }
        if ((uint64_t)offset + record->length > length) {
            snprintf(why, why_size,
                     "record %u is past the end of the executable",
                     (unsigned)(i + 1));
            free(work);
            goto fail;
        }
        memcpy(work + offset, record->repl, record->length);
    }
    mods_jmp_clear(&patch);
    *out_xbe = work;
    *out_len = length;
    return true;

fail:
    mods_jmp_clear(&patch);
    return false;
}

/* ----------------------------------------------------- mod plan structures */

typedef enum ModFileKind {
    MOD_FILE_REPLACE = 0,
    MOD_FILE_DIR_ADD = 1,
} ModFileKind;

typedef struct ModFileOp {
    ModFileKind kind;
    char *disc_path;
    char *host_path;
} ModFileOp;

typedef enum ModPatchKind {
    MOD_PATCH_IPS = 0,
    MOD_PATCH_JMP = 1,
    MOD_PATCH_LINE = 2,
    MOD_PATCH_UPDATE_LINE = 3,
} ModPatchKind;

typedef struct ModPatchOp {
    ModPatchKind kind;
    char *disc_path;
    char *label;
    uint8_t *ips;
    size_t ips_len;
    char *jmp_path;
    uint32_t va;
    uint8_t *old_bytes;
    uint8_t *new_bytes;
    size_t old_len;
    size_t new_len;
    char *line_text;
} ModPatchOp;

typedef struct ModPlan {
    ModFileOp *files;
    size_t file_count;
    size_t file_capacity;
    ModPatchOp *patches;
    size_t patch_count;
    size_t patch_capacity;
    uint32_t refresh_hz;
    bool oom;
} ModPlan;

static void mods_plan_free(ModPlan *plan)
{
    for (size_t i = 0; i < plan->file_count; i++) {
        free(plan->files[i].disc_path);
        free(plan->files[i].host_path);
    }
    free(plan->files);
    for (size_t i = 0; i < plan->patch_count; i++) {
        ModPatchOp *op = &plan->patches[i];
        free(op->disc_path);
        free(op->label);
        free(op->ips);
        free(op->jmp_path);
        free(op->old_bytes);
        free(op->new_bytes);
        free(op->line_text);
    }
    free(plan->patches);
    memset(plan, 0, sizeof(*plan));
}

static bool mods_plan_add_file(ModPlan *plan, ModFileKind kind,
                               const char *disc_path, const char *host_path)
{
    if (plan->file_count == plan->file_capacity) {
        size_t capacity = plan->file_capacity ? plan->file_capacity * 2u : 16u;
        ModFileOp *grown = realloc(plan->files, capacity * sizeof(*grown));
        if (grown == NULL) {
            plan->oom = true;
            return false;
        }
        plan->files = grown;
        plan->file_capacity = capacity;
    }
    ModFileOp *op = &plan->files[plan->file_count];
    memset(op, 0, sizeof(*op));
    op->kind = kind;
    op->disc_path = mods_strdup(disc_path);
    op->host_path = host_path != NULL ? mods_strdup(host_path) : NULL;
    if (op->disc_path == NULL || (host_path != NULL && op->host_path == NULL)) {
        free(op->disc_path);
        free(op->host_path);
        op->disc_path = NULL;
        op->host_path = NULL;
        plan->oom = true;
        return false;
    }
    plan->file_count++;
    return true;
}

static bool mods_plan_add_patch(ModPlan *plan, ModPatchOp *op)
{
    if (plan->patch_count == plan->patch_capacity) {
        size_t capacity = plan->patch_capacity ? plan->patch_capacity * 2u : 16u;
        ModPatchOp *grown = realloc(plan->patches, capacity * sizeof(*grown));
        if (grown == NULL) {
            free(op->disc_path);
            free(op->label);
            free(op->ips);
            free(op->jmp_path);
            free(op->old_bytes);
            free(op->new_bytes);
            free(op->line_text);
            plan->oom = true;
            return false;
        }
        plan->patches = grown;
        plan->patch_capacity = capacity;
    }
    plan->patches[plan->patch_count++] = *op;
    memset(op, 0, sizeof(*op));
    return true;
}

/* --------------------------------------------------------------- mod.txt */

static bool mods_header_value(char *line, char *key, size_t key_size,
                              const char **value)
{
    char *colon = strchr(line, ':');
    if (colon == NULL || colon == line || (size_t)(colon - line) >= key_size) {
        return false;
    }
    for (char *p = line; p < colon; p++) {
        unsigned char c = (unsigned char)*p;
        if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) {
            return false;
        }
        key[p - line] = mods_lower((char)c);
    }
    key[colon - line] = '\0';
    *value = mods_trim(colon + 1);
    return true;
}

static uint8_t *mods_parse_hex_bytes(const char *text, size_t *length,
                                     const char **end)
{
    uint8_t *bytes = NULL;
    size_t count = 0;
    size_t capacity = 0;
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
        if (count == capacity) {
            size_t grown_capacity = capacity ? capacity * 2u : 16u;
            uint8_t *grown = realloc(bytes, grown_capacity);
            if (grown == NULL) {
                free(bytes);
                return NULL;
            }
            bytes = grown;
            capacity = grown_capacity;
        }
        bytes[count++] =
            (uint8_t)((mods_hex_value(text[0]) << 4) | mods_hex_value(text[1]));
        text += 2;
    }
    if (end != NULL) {
        *end = text;
    }
    if (count == 0) {
        free(bytes);
        return NULL;
    }
    *length = count;
    return bytes;
}

static char *mods_normalize_patch_text(const char *line)
{
    char *copy = mods_strdup(line);
    if (copy == NULL) {
        return NULL;
    }
    for (char *p = copy; *p != '\0'; p++) {
        if (*p == '\t' || *p == '\r' || *p == '\n') {
            *p = ' ';
        }
    }
    char *trimmed = mods_trim(copy);
    if (trimmed != copy) {
        memmove(copy, trimmed, strlen(trimmed) + 1u);
    }
    return copy;
}

static bool mods_parse_patch_line_text(ModPlan *plan, const char *disc_path,
                                       const char *label, ModPatchKind kind,
                                       const char *line)
{
    while (*line == ' ' || *line == '\t') {
        line++;
    }
    if (*line == '\0' || *line == '#') {
        return true;
    }
    const char *copy_start = line;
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
            free(first);
            free(replacement);
            return false;
        }
        while (*tail == ' ' || *tail == '\t') {
            tail++;
        }
        if (*tail != '\0' && *tail != '#') {
            free(first);
            free(replacement);
            return false;
        }
        old_bytes = first;
        old_len = first_len;
        new_bytes = replacement;
        new_len = replacement_len;
    } else if (*after != '\0' && *after != '#') {
        free(first);
        return false;
    }
    if (new_len == 0 || new_len > MODS_MAX_PATCH_BYTES ||
        old_len > MODS_MAX_PATCH_BYTES) {
        free(old_bytes);
        free(new_bytes);
        return false;
    }

    ModPatchOp op;
    memset(&op, 0, sizeof(op));
    op.kind = kind;
    op.disc_path = mods_strdup(disc_path);
    op.label = mods_strdup(label);
    op.va = (uint32_t)va;
    op.old_bytes = old_bytes;
    op.old_len = old_len;
    op.new_bytes = new_bytes;
    op.new_len = new_len;
    if (kind == MOD_PATCH_UPDATE_LINE) {
        op.line_text = mods_normalize_patch_text(copy_start);
    }
    if (op.disc_path == NULL || op.label == NULL ||
        (kind == MOD_PATCH_UPDATE_LINE && op.line_text == NULL)) {
        free(op.disc_path);
        free(op.label);
        free(op.old_bytes);
        free(op.new_bytes);
        free(op.line_text);
        plan->oom = true;
        return false;
    }
    return mods_plan_add_patch(plan, &op);
}

static void mods_parse_refresh(ModPlan *plan, const char *value,
                               const char *label)
{
    char *end = NULL;
    errno = 0;
    unsigned long hz = strtoul(value, &end, 10);
    while (end != NULL && (*end == ' ' || *end == '\t')) {
        end++;
    }
    if (end == value || errno != 0 || hz < MODS_REFRESH_MIN_HZ ||
        hz > MODS_REFRESH_MAX_HZ || (end != NULL && *end != '\0')) {
        fprintf(stderr,
                "xgrid-mods: %s: invalid refresh '%s' (expected %u..%u Hz)\n",
                label, value, MODS_REFRESH_MIN_HZ, MODS_REFRESH_MAX_HZ);
        return;
    }
    if (hz > plan->refresh_hz) {
        plan->refresh_hz = (uint32_t)hz;
    }
}

typedef enum ModTxtSection {
    MOD_TXT_HEADERS = 0,
    MOD_TXT_XBE,
    MOD_TXT_UPDATE,
    MOD_TXT_INVALID,
} ModTxtSection;

static void mods_parse_mod_txt(ModPlan *plan, const char *path,
                               const char *folder_label)
{
    char *text = NULL;
    if (!mods_read_text(path, &text, NULL)) {
        return;
    }
    ModTxtSection section_state = MOD_TXT_HEADERS;
    char current_xbe[256] = "";
    char *cursor = text;
    while (true) {
        char *newline = strchr(cursor, '\n');
        bool done = newline == NULL;
        char *line_start = cursor;
        if (newline != NULL) {
            *newline = '\0';
            cursor = newline + 1;
        } else {
            cursor += strlen(cursor);
        }
        char *trimmed = mods_trim(line_start);
        if (*trimmed != '\0' && *trimmed != '#') {
            size_t trimmed_len = strlen(trimmed);
            if (trimmed[0] == '[' && trimmed_len > 2 &&
                trimmed[trimmed_len - 1] == ']') {
                trimmed[trimmed_len - 1] = '\0';
                char *section = mods_trim(trimmed + 1);
                current_xbe[0] = '\0';
                section_state = MOD_TXT_INVALID;
                const char *update_prefix = NULL;
                if (section[0] == '$' &&
                    (section[1] == 'u' || section[1] == 'U') &&
                    (section[2] == '\\' || section[2] == '/')) {
                    update_prefix = section + 3;
                }
                if (update_prefix != NULL &&
                    xgrid2_mods_normalize_disc_path(
                        update_prefix, current_xbe, sizeof(current_xbe))) {
                    section_state = MOD_TXT_UPDATE;
                } else if (update_prefix == NULL &&
                           xgrid2_mods_normalize_disc_path(
                               section, current_xbe, sizeof(current_xbe))) {
                    section_state = MOD_TXT_XBE;
                } else {
                    current_xbe[0] = '\0';
                    fprintf(stderr,
                            "xgrid-mods: %s: invalid patch section [%s]\n",
                            folder_label, section);
                }
            } else if (section_state == MOD_TXT_XBE ||
                       section_state == MOD_TXT_UPDATE) {
                ModPatchKind kind = section_state == MOD_TXT_UPDATE
                                        ? MOD_PATCH_UPDATE_LINE
                                        : MOD_PATCH_LINE;
                if (!mods_parse_patch_line_text(plan, current_xbe, folder_label,
                                                kind, trimmed)) {
                    fprintf(stderr,
                            "xgrid-mods: %s: [%s] \"%s\": not a patch line\n",
                            folder_label, current_xbe, trimmed);
                }
            } else if (section_state == MOD_TXT_HEADERS) {
                char key[32];
                const char *value = NULL;
                if (mods_header_value(trimmed, key, sizeof(key), &value) &&
                    strcmp(key, "refresh") == 0 && value[0] != '\0') {
                    mods_parse_refresh(plan, value, folder_label);
                }
            }
        }
        if (done) {
            break;
        }
    }
    free(text);
}

/* ------------------------------------------------------- candidate scan */

typedef struct ModCandidate {
    char *id;
    char *path;
    bool folder;
    bool jmp;
} ModCandidate;

typedef struct ModCandidates {
    ModCandidate *items;
    size_t count;
    size_t capacity;
} ModCandidates;

static void mods_candidates_free(ModCandidates *list)
{
    for (size_t i = 0; i < list->count; i++) {
        free(list->items[i].id);
        free(list->items[i].path);
    }
    free(list->items);
    memset(list, 0, sizeof(*list));
}

static bool mods_candidates_add(ModCandidates *list, char *id, char *path,
                                bool folder, bool jmp)
{
    if (list->count == list->capacity) {
        size_t capacity = list->capacity ? list->capacity * 2u : 16u;
        ModCandidate *grown = realloc(list->items, capacity * sizeof(*grown));
        if (grown == NULL) {
            return false;
        }
        list->items = grown;
        list->capacity = capacity;
    }
    ModCandidate *candidate = &list->items[list->count++];
    candidate->id = id;
    candidate->path = path;
    candidate->folder = folder;
    candidate->jmp = jmp;
    return true;
}

static int mods_candidate_cmp(const void *left, const void *right)
{
    const ModCandidate *a = left;
    const ModCandidate *b = right;
    int cmp = mods_aci_cmp(a->id, b->id);
    return cmp != 0 ? cmp : mods_aci_cmp(a->path, b->path);
}

static void mods_scan_mod_folder(const char *directory, ModCandidates *candidates,
                                 ModStringList *seen)
{
    ModStringList names;
    if (!mods_list_directory(directory, &names)) {
        return;
    }
    for (size_t i = 0; i < names.count; i++) {
        const char *name = names.items[i];
        char *path = mods_path_join(directory, name);
        if (path == NULL) {
            continue;
        }
        bool is_dir = false;
        if (!mods_path_info(path, &is_dir, NULL)) {
            free(path);
            continue;
        }
        bool folder = false;
        bool jmp = false;
        size_t name_len = strlen(name);
        char *id = NULL;
        if (is_dir) {
            char *mod_txt = mods_path_join(path, "mod.txt");
            long long size = 0;
            if (mod_txt != NULL && mods_is_regular(mod_txt, &size)) {
                folder = true;
                id = mods_strdup(name);
            }
            free(mod_txt);
        } else if (mods_ends_with_ci(name, ".ips")) {
            id = mods_strndup(name, name_len - 4u);
        } else if (mods_ends_with_ci(name, ".jmp")) {
            jmp = true;
            id = mods_strndup(name, name_len - 4u);
        }
        if (id != NULL) {
            if (!mods_string_list_contains(seen, id)) {
                if (mods_string_list_push_copy(seen, id) &&
                    mods_candidates_add(candidates, id, path, folder, jmp)) {
                    id = NULL;
                    path = NULL;
                }
            }
        }
        free(id);
        free(path);
    }
    mods_string_list_free(&names);
}

static void mods_scan_root_jmp(const char *directory, uint32_t title_id,
                               ModCandidates *candidates, ModStringList *seen)
{
    ModStringList names;
    if (!mods_list_directory(directory, &names)) {
        return;
    }
    for (size_t i = 0; i < names.count; i++) {
        const char *name = names.items[i];
        if (!mods_ends_with_ci(name, ".jmp")) {
            continue;
        }
        char *path = mods_path_join(directory, name);
        if (path == NULL) {
            continue;
        }
        long long size = 0;
        if (!mods_is_regular(path, &size) ||
            xgrid2_mods_jmp_title(path) != title_id) {
            free(path);
            continue;
        }
        char *id = mods_strndup(name, strlen(name) - 4u);
        if (id != NULL && !mods_string_list_contains(seen, id)) {
            if (mods_string_list_push_copy(seen, id) &&
                mods_candidates_add(candidates, id, path, false, true)) {
                id = NULL;
                path = NULL;
            }
        }
        free(id);
        free(path);
    }
    mods_string_list_free(&names);
}

static void mods_scan_files(ModPlan *plan, const char *host_root,
                            const char *relative, unsigned depth)
{
    if (depth > 64) {
        return;
    }
    char *host_dir = relative[0] == '\0' ? mods_strdup(host_root)
                                         : mods_path_join(host_root, relative);
    if (host_dir == NULL) {
        plan->oom = true;
        return;
    }
    ModStringList names;
    if (!mods_list_directory(host_dir, &names)) {
        free(host_dir);
        return;
    }
    for (size_t i = 0; i < names.count; i++) {
        const char *entry = names.items[i];
        char *host_path = mods_path_join(host_dir, entry);
        if (host_path == NULL) {
            plan->oom = true;
            continue;
        }
        bool is_dir = false;
        long long size = 0;
        if (!mods_path_info(host_path, &is_dir, &size)) {
            free(host_path);
            continue;
        }
        char *disc_path = relative[0] == '\0'
                              ? mods_strdup(entry)
                              : mods_path_join(relative, entry);
        if (disc_path == NULL) {
            free(host_path);
            plan->oom = true;
            continue;
        }
        char normalized[4096];
        if (!xgrid2_mods_normalize_disc_path(disc_path, normalized,
                                             sizeof(normalized))) {
            fprintf(stderr, "xgrid-mods: ignoring invalid overlay path '%s'\n",
                    disc_path);
            free(disc_path);
            free(host_path);
            continue;
        }
        if (is_dir) {
            mods_plan_add_file(plan, MOD_FILE_DIR_ADD, normalized, NULL);
            mods_scan_files(plan, host_root, disc_path, depth + 1);
        } else {
            (void)size;
            mods_plan_add_file(plan, MOD_FILE_REPLACE, normalized, host_path);
        }
        free(disc_path);
        free(host_path);
    }
    mods_string_list_free(&names);
    free(host_dir);
}

static bool mods_plan_build(const char *mods_root, uint32_t title_id,
                            uint32_t version, ModPlan *plan)
{
    memset(plan, 0, sizeof(*plan));
    if (mods_root == NULL || mods_root[0] == '\0' || mods_is_symlink(mods_root)) {
        return true;
    }
    bool is_dir = false;
    if (!mods_path_info(mods_root, &is_dir, NULL) || !is_dir) {
        return true;
    }

    ModCandidates candidates;
    memset(&candidates, 0, sizeof(candidates));
    ModStringList seen;
    memset(&seen, 0, sizeof(seen));

    char title_key[16];
    char version_key[32];
    snprintf(title_key, sizeof(title_key), "%08X", title_id);
    snprintf(version_key, sizeof(version_key), "%08X.%u", title_id, version);
    char *version_dir = mods_path_join(mods_root, version_key);
    char *title_dir = mods_path_join(mods_root, title_key);
    if (version_dir != NULL) {
        mods_scan_mod_folder(version_dir, &candidates, &seen);
    }
    if (title_dir != NULL) {
        mods_scan_mod_folder(title_dir, &candidates, &seen);
    }
    mods_scan_root_jmp(mods_root, title_id, &candidates, &seen);

    if (candidates.count > 1) {
        qsort(candidates.items, candidates.count, sizeof(*candidates.items),
              mods_candidate_cmp);
    }
    for (size_t i = 0; i < candidates.count; i++) {
        const ModCandidate *candidate = &candidates.items[i];
        if (candidate->folder) {
            char *mod_txt = mods_path_join(candidate->path, "mod.txt");
            char *files = mods_path_join(candidate->path, "files");
            if (mod_txt != NULL) {
                mods_parse_mod_txt(plan, mod_txt, candidate->id);
            }
            bool files_dir = false;
            if (files != NULL &&
                mods_path_info(files, &files_dir, NULL) && files_dir) {
                mods_scan_files(plan, files, "", 0);
            }
            free(mod_txt);
            free(files);
        } else if (candidate->jmp) {
            uint32_t named_title = xgrid2_mods_jmp_title(candidate->path);
            if (named_title != 0 && named_title != title_id) {
                fprintf(stderr, "xgrid-mods: %s: made for title 0x%08X, skipped\n",
                        candidate->id, named_title);
                continue;
            }
            ModPatchOp op;
            memset(&op, 0, sizeof(op));
            op.kind = MOD_PATCH_JMP;
            op.disc_path = mods_strdup("default.xbe");
            op.label = mods_strdup(candidate->id);
            op.jmp_path = mods_strdup(candidate->path);
            if (op.disc_path == NULL || op.label == NULL ||
                op.jmp_path == NULL) {
                free(op.disc_path);
                free(op.label);
                free(op.jmp_path);
                plan->oom = true;
            } else {
                mods_plan_add_patch(plan, &op);
            }
        } else {
            uint8_t *ips = NULL;
            size_t ips_len = 0;
            if (!mods_read_limited(candidate->path, MODS_MAX_DOCUMENT, &ips,
                                   &ips_len) ||
                ips_len < 8 || memcmp(ips, "PATCH", 5) != 0) {
                fprintf(stderr, "xgrid-mods: %s: not a readable IPS patch\n",
                        candidate->id);
                free(ips);
                continue;
            }
            ModPatchOp op;
            memset(&op, 0, sizeof(op));
            op.kind = MOD_PATCH_IPS;
            op.disc_path = mods_strdup("default.xbe");
            op.label = mods_strdup(candidate->id);
            op.ips = ips;
            op.ips_len = ips_len;
            if (op.disc_path == NULL || op.label == NULL) {
                free(op.disc_path);
                free(op.label);
                free(op.ips);
                plan->oom = true;
            } else {
                mods_plan_add_patch(plan, &op);
            }
        }
    }

    mods_candidates_free(&candidates);
    mods_string_list_free(&seen);
    free(version_dir);
    free(title_dir);
    return !plan->oom;
}

/* ------------------------------------------------------- materialization */

typedef struct ModEntry {
    char *disc_path;
    char *host_path;
    bool has_file_op;
    bool loaded;
    bool changed;
    uint8_t *data;
    size_t length;
    uint8_t *pristine;
    size_t pristine_len;
} ModEntry;

typedef struct ModEntries {
    ModEntry *items;
    size_t count;
    size_t capacity;
} ModEntries;

static void mods_entries_free(ModEntries *entries)
{
    for (size_t i = 0; i < entries->count; i++) {
        free(entries->items[i].disc_path);
        free(entries->items[i].host_path);
        free(entries->items[i].data);
        free(entries->items[i].pristine);
    }
    free(entries->items);
    memset(entries, 0, sizeof(*entries));
}

static ModEntry *mods_entries_find(ModEntries *entries, const char *disc_path)
{
    for (size_t i = 0; i < entries->count; i++) {
        if (mods_aci_cmp(entries->items[i].disc_path, disc_path) == 0) {
            return &entries->items[i];
        }
    }
    return NULL;
}

static ModEntry *mods_entries_add(ModEntries *entries, const char *disc_path)
{
    if (entries->count == entries->capacity) {
        size_t capacity = entries->capacity ? entries->capacity * 2u : 16u;
        ModEntry *grown = realloc(entries->items, capacity * sizeof(*grown));
        if (grown == NULL) {
            return NULL;
        }
        entries->items = grown;
        entries->capacity = capacity;
    }
    ModEntry *entry = &entries->items[entries->count++];
    memset(entry, 0, sizeof(*entry));
    entry->disc_path = mods_strdup(disc_path);
    if (entry->disc_path == NULL) {
        entries->count--;
        return NULL;
    }
    return entry;
}

static bool mods_entry_set_bytes(ModEntry *entry, uint8_t *data, size_t length)
{
    uint8_t *pristine = malloc(length > 0 ? length : 1u);
    if (pristine == NULL) {
        return false;
    }
    if (length > 0) {
        memcpy(pristine, data, length);
    }
    free(entry->data);
    free(entry->pristine);
    entry->data = data;
    entry->length = length;
    entry->pristine = pristine;
    entry->pristine_len = length;
    entry->loaded = true;
    return true;
}

static bool mods_entry_load_host(ModEntry *entry)
{
    uint8_t *data = NULL;
    size_t length = 0;
    if (!mods_read_limited(entry->host_path, MODS_MAX_EXECUTABLE, &data,
                           &length)) {
        return false;
    }
    if (!mods_entry_set_bytes(entry, data, length)) {
        free(data);
        return false;
    }
    return true;
}

static char *mods_manifest_disc_path(const char *path)
{
    char *copy = mods_strdup(path);
    if (copy == NULL) {
        return NULL;
    }
    for (char *p = copy; *p != '\0'; p++) {
        if (*p == '\\') {
            *p = '/';
        }
    }
    return copy;
}

static char *mods_manifest_update_path(const char *path)
{
    char *copy = mods_strdup(path);
    if (copy == NULL) {
        return NULL;
    }
    for (char *p = copy; *p != '\0'; p++) {
        if (*p == '/') {
            *p = '\\';
        }
    }
    return copy;
}

static char *mods_sanitize_label(const char *label)
{
    char *copy = mods_strdup(label != NULL ? label : "mod");
    if (copy == NULL) {
        return NULL;
    }
    for (char *p = copy; *p != '\0'; p++) {
        if (*p == '\t' || *p == '\r' || *p == '\n') {
            *p = ' ';
        }
    }
    if (strlen(copy) > 100u) {
        copy[100] = '\0';
    }
    return copy;
}

static bool mods_mkdir_p(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return false;
    }
    char buffer[2400];
    if (strlen(path) >= sizeof(buffer)) {
        return false;
    }
    snprintf(buffer, sizeof(buffer), "%s", path);
    for (char *p = buffer + 1; *p != '\0'; p++) {
        if (*p == '/' || *p == '\\') {
            char saved = *p;
            *p = '\0';
            MOD_MKDIR(buffer);
            *p = saved;
        }
    }
    MOD_MKDIR(buffer);
    bool is_dir = false;
    return mods_path_info(buffer, &is_dir, NULL) && is_dir;
}

static void mods_remove_tree(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return;
    }
    ModStringList names;
    if (!mods_list_directory(path, &names)) {
        remove(path);
        return;
    }
    for (size_t i = 0; i < names.count; i++) {
        char *child = mods_path_join(path, names.items[i]);
        if (child == NULL) {
            continue;
        }
        bool is_dir = false;
        if (mods_path_info(child, &is_dir, NULL)) {
            if (is_dir) {
                mods_remove_tree(child);
            } else {
                remove(child);
            }
        } else {
            remove(child);
        }
        free(child);
    }
    mods_string_list_free(&names);
    MOD_RMDIR(path);
}

static bool mods_create_staging_dir(const char *parent, char *out,
                                    size_t out_size)
{
    if (parent == NULL || parent[0] == '\0' || out == NULL ||
        out_size == 0 || !mods_mkdir_p(parent)) {
        return false;
    }
    char name[64];
    for (unsigned attempt = 0; attempt < 100u; attempt++) {
        if (attempt == 0) {
            snprintf(name, sizeof(name), ".xgrid2-mods-%u", MOD_PID());
        } else {
            snprintf(name, sizeof(name), ".xgrid2-mods-%u-%u", MOD_PID(),
                     attempt);
        }
        char *path = mods_path_join(parent, name);
        if (path == NULL) {
            return false;
        }
        if (strlen(path) >= out_size) {
            free(path);
            return false;
        }
        if (MOD_MKDIR(path) == 0) {
            snprintf(out, out_size, "%s", path);
            free(path);
            return true;
        }
        free(path);
    }
    return false;
}

static bool mods_apply_patch_to_entry(ModEntry *entry, const ModPatchOp *op,
                                      uint32_t title_id, uint32_t game_region)
{
    char why[256] = "";
    const char *kind = "";
    bool ok = false;
    switch (op->kind) {
    case MOD_PATCH_IPS:
        kind = "IPS";
        ok = xgrid2_mods_apply_ips(op->ips, op->ips_len, entry->data,
                                   entry->length, why, sizeof(why));
        break;
    case MOD_PATCH_JMP: {
        kind = "JMP";
        uint8_t *patched = NULL;
        size_t patched_len = 0;
        ok = xgrid2_mods_apply_jmp(op->jmp_path, entry->data, entry->length,
                                   entry->pristine, entry->pristine_len,
                                   title_id, game_region, &patched,
                                   &patched_len, why, sizeof(why));
        if (ok) {
            free(entry->data);
            entry->data = patched;
            entry->length = patched_len;
        }
        break;
    }
    case MOD_PATCH_LINE:
        kind = "line";
        ok = mods_apply_line(op->va, op->old_bytes, op->old_len,
                             op->new_bytes, op->new_len, entry->data,
                             entry->length, why, sizeof(why));
        break;
    default:
        return false;
    }
    if (!ok) {
        fprintf(stderr, "xgrid-mods: %s: %s patch on '%s' skipped: %s\n",
                op->label != NULL ? op->label : "mod", kind,
                entry->disc_path, why);
        return false;
    }
    entry->changed = true;
    return true;
}

bool xgrid2_mods_root_ready(const char *mods_root)
{
    if (mods_root == NULL || mods_root[0] == '\0' || mods_is_symlink(mods_root)) {
        return false;
    }
    bool is_dir = false;
    if (!mods_path_info(mods_root, &is_dir, NULL) || !is_dir) {
        return false;
    }
    DIR *dir = opendir(mods_root);
    if (dir == NULL) {
        return false;
    }
    bool found = false;
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (strcmp(entry->d_name, ".") != 0 && strcmp(entry->d_name, "..") != 0) {
            found = true;
            break;
        }
    }
    closedir(dir);
    return found;
}

bool xgrid2_mods_prepare(const char *mods_root, const char *staging_parent,
                         const uint8_t *default_xbe, size_t default_xbe_len,
                         const Xgrid2ModsDisc *disc,
                         Xgrid2ModsResult *result, char *error,
                         size_t error_size)
{
    if (result == NULL) {
        mods_set_error(error, error_size, "invalid mods result");
        return false;
    }
    memset(result, 0, sizeof(*result));
    mods_set_error(error, error_size, "");
    if (!xgrid2_mods_root_ready(mods_root)) {
        return true;
    }

    uint32_t title_id = 0;
    uint32_t version = 0;
    uint32_t game_region = 0;
    if (!xgrid2_mods_xbe_identity(default_xbe, default_xbe_len, &title_id,
                                  &version, &game_region)) {
        fprintf(stderr, "xgrid-mods: cannot read default.xbe identity; mods skipped\n");
        return true;
    }
    result->title_id = title_id;
    result->version = version;

    ModPlan plan;
    if (!mods_plan_build(mods_root, title_id, version, &plan)) {
        mods_plan_free(&plan);
        mods_set_error(error, error_size, "out of memory while reading mods");
        return false;
    }

    ModEntries entries;
    memset(&entries, 0, sizeof(entries));
    bool ok = true;

    for (size_t i = 0; i < plan.file_count && ok; i++) {
        const ModFileOp *op = &plan.files[i];
        if (op->kind == MOD_FILE_DIR_ADD) {
            continue;
        }
        long long size = 0;
        if (op->host_path == NULL || !mods_is_regular(op->host_path, &size) ||
            size < 0 || (uint64_t)size > UINT32_MAX) {
            fprintf(stderr, "xgrid-mods: cannot use overlay file '%s'\n",
                    op->disc_path);
            continue;
        }
        ModEntry *entry = mods_entries_find(&entries, op->disc_path);
        if (entry == NULL) {
            entry = mods_entries_add(&entries, op->disc_path);
            if (entry == NULL) {
                ok = false;
                break;
            }
        }
        free(entry->host_path);
        entry->host_path = mods_strdup(op->host_path);
        if (entry->host_path == NULL) {
            ok = false;
            break;
        }
        entry->has_file_op = true;
        entry->loaded = false;
        entry->changed = false;
        free(entry->data);
        free(entry->pristine);
        entry->data = NULL;
        entry->pristine = NULL;
        entry->length = 0;
        entry->pristine_len = 0;
    }

    for (size_t i = 0; i < plan.patch_count && ok; i++) {
        const ModPatchOp *op = &plan.patches[i];
        if (op->kind == MOD_PATCH_UPDATE_LINE) {
            continue;
        }
        ModEntry *entry = mods_entries_find(&entries, op->disc_path);
        if (entry == NULL) {
            uint8_t *data = NULL;
            size_t length = 0;
            if (mods_aci_cmp(op->disc_path, "default.xbe") == 0 &&
                default_xbe != NULL && default_xbe_len <= MODS_MAX_EXECUTABLE) {
                length = default_xbe_len;
                data = malloc(length > 0 ? length : 1u);
                if (data != NULL && length > 0) {
                    memcpy(data, default_xbe, length);
                }
            } else if (disc != NULL && disc->read_file != NULL &&
                       disc->read_file(disc->opaque, op->disc_path, &data,
                                       &length) &&
                       length <= MODS_MAX_EXECUTABLE) {
                /* data is owned here */
            } else {
                free(data);
                data = NULL;
            }
            if (data == NULL) {
                fprintf(stderr, "xgrid-mods: %s: '%s' is not a file on the disc\n",
                        op->label != NULL ? op->label : "mod", op->disc_path);
                continue;
            }
            entry = mods_entries_add(&entries, op->disc_path);
            if (entry == NULL) {
                free(data);
                ok = false;
                break;
            }
            if (!mods_entry_set_bytes(entry, data, length)) {
                free(data);
                ok = false;
                break;
            }
        } else if (!entry->loaded) {
            if (entry->has_file_op) {
                if (!mods_entry_load_host(entry)) {
                    fprintf(stderr,
                            "xgrid-mods: %s: cannot read '%s' for patching\n",
                            op->label != NULL ? op->label : "mod",
                            entry->disc_path);
                    continue;
                }
            } else if (disc != NULL && disc->read_file != NULL) {
                uint8_t *data = NULL;
                size_t length = 0;
                if (!disc->read_file(disc->opaque, op->disc_path, &data,
                                     &length) ||
                    length > MODS_MAX_EXECUTABLE) {
                    free(data);
                    continue;
                }
                if (!mods_entry_set_bytes(entry, data, length)) {
                    free(data);
                    ok = false;
                    break;
                }
            } else {
                continue;
            }
        }
        if (!entry->loaded) {
            continue;
        }
        (void)mods_apply_patch_to_entry(entry, op, title_id, game_region);
    }

    size_t file_lines = 0;
    size_t update_lines = 0;
    if (ok) {
        for (size_t i = 0; i < entries.count; i++) {
            const ModEntry *entry = &entries.items[i];
            if (entry->changed || entry->has_file_op) {
                file_lines++;
            }
        }
        for (size_t i = 0; i < plan.patch_count; i++) {
            if (plan.patches[i].kind == MOD_PATCH_UPDATE_LINE) {
                update_lines++;
            }
        }
    }
    bool need_manifest = file_lines > 0 || update_lines > 0 || plan.refresh_hz > 0;
    if (ok && need_manifest) {
        char staging_dir[2400];
        if (!mods_create_staging_dir(staging_parent, staging_dir,
                                     sizeof(staging_dir))) {
            mods_set_error(error, error_size,
                           "could not create the mods staging directory");
            ok = false;
        } else {
            char manifest_path[2400];
            char *joined = mods_path_join(staging_dir, "mods.txt");
            if (joined == NULL || strlen(joined) >= sizeof(manifest_path)) {
                free(joined);
                mods_set_error(error, error_size, "mods manifest path is too long");
                ok = false;
            } else {
                snprintf(manifest_path, sizeof(manifest_path), "%s", joined);
                free(joined);
                FILE *manifest = fopen(manifest_path, "wb");
                if (manifest == NULL) {
                    mods_set_error(error, error_size,
                                   "could not write the mods manifest");
                    ok = false;
                } else {
                    unsigned staged_index = 0;
                    for (size_t i = 0; i < entries.count && ok; i++) {
                        ModEntry *entry = &entries.items[i];
                        if (!entry->changed && !entry->has_file_op) {
                            continue;
                        }
                        char *disc_path = mods_manifest_disc_path(entry->disc_path);
                        if (disc_path == NULL) {
                            ok = false;
                            break;
                        }
                        if (entry->changed) {
                            char filename[64];
                            snprintf(filename, sizeof(filename),
                                     "file-%u.bin", staged_index++);
                            char *stage_file = mods_path_join(staging_dir, filename);
                            if (stage_file == NULL ||
                                !mods_write_all(stage_file, entry->data,
                                                entry->length) ||
                                fprintf(manifest, "file\t%s\t%s\n", disc_path,
                                        stage_file) < 0) {
                                free(stage_file);
                                free(disc_path);
                                mods_set_error(error, error_size,
                                               "could not stage a patched mod file");
                                ok = false;
                                break;
                            }
                            free(stage_file);
                        } else if (fprintf(manifest, "file\t%s\t%s\n", disc_path,
                                           entry->host_path) < 0) {
                            free(disc_path);
                            mods_set_error(error, error_size,
                                           "could not write the mods manifest");
                            ok = false;
                            break;
                        }
                        free(disc_path);
                    }
                    if (ok && plan.refresh_hz > 0 &&
                        fprintf(manifest, "refresh\t%u\n", plan.refresh_hz) < 0) {
                        mods_set_error(error, error_size,
                                       "could not write the mods manifest");
                        ok = false;
                    }
                    for (size_t i = 0; i < plan.patch_count && ok; i++) {
                        const ModPatchOp *op = &plan.patches[i];
                        if (op->kind != MOD_PATCH_UPDATE_LINE) {
                            continue;
                        }
                        char *update_path = mods_manifest_update_path(op->disc_path);
                        char *label = mods_sanitize_label(op->label);
                        if (update_path == NULL || label == NULL ||
                            op->line_text == NULL ||
                            fprintf(manifest, "patch\t$u\\%s\t%s\t%s\n",
                                    update_path, label, op->line_text) < 0) {
                            free(update_path);
                            free(label);
                            mods_set_error(error, error_size,
                                           "could not write the mods manifest");
                            ok = false;
                            break;
                        }
                        free(update_path);
                        free(label);
                    }
                    if (fclose(manifest) != 0) {
                        mods_set_error(error, error_size,
                                       "could not finish the mods manifest");
                        ok = false;
                    }
                    if (ok) {
                        result->manifest_path = mods_strdup(manifest_path);
                        result->staging_dir = mods_strdup(staging_dir);
                        if (result->manifest_path == NULL ||
                            result->staging_dir == NULL) {
                            free(result->manifest_path);
                            free(result->staging_dir);
                            result->manifest_path = NULL;
                            result->staging_dir = NULL;
                            mods_set_error(error, error_size, "out of memory");
                            ok = false;
                        } else {
                            result->file_count = file_lines;
                            result->update_patch_count = update_lines;
                            result->refresh_hz = plan.refresh_hz;
                        }
                    }
                }
            }
            if (!ok) {
                mods_remove_tree(staging_dir);
            }
        }
    }

    const uint32_t applied_refresh_hz = plan.refresh_hz;
    mods_entries_free(&entries);
    mods_plan_free(&plan);
    if (ok && result->manifest_path != NULL) {
        fprintf(stderr,
                "xgrid-mods: applied mods for title 0x%08X: %zu file overlay(s), "
                "%zu update patch(es)%s%u Hz\n",
                title_id, file_lines, update_lines,
                applied_refresh_hz ? ", refresh " : "", applied_refresh_hz);
    }
    return ok;
}

void xgrid2_mods_free(Xgrid2ModsResult *result)
{
    if (result == NULL) {
        return;
    }
    if (result->staging_dir != NULL) {
        mods_remove_tree(result->staging_dir);
    }
    free(result->manifest_path);
    free(result->staging_dir);
    memset(result, 0, sizeof(*result));
}
