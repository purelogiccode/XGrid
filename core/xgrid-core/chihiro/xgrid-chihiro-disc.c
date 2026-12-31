/*
 * XGrid Sega Chihiro source mount for the core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The format work follows the in-tree managed Chihiro converters:
 *   - ChihiroRedumpConverter.cs, itself based on chihiro-netboot by
 *     Tovarichtch, based on JayFoxRox's Chihiro-Tools (MIT; notice there);
 *   - ChihiroNetbootBuilder.cs (XGrid's XBOXOG ISO -> FATX builder);
 *   - XdvdfsFileSystem.cs and the XDVDFS layout (Microsoft Xbox media format).
 * This is an independent C implementation for the core so the shell does not
 * prepare a cached netboot image.
 */

#include "xgrid-chihiro-disc.h"

#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define XP_FSEEK(fp, off, whence) _fseeki64((fp), (__int64)(off), (whence))
#define XP_FTELL(fp) _ftelli64(fp)
#else
#define XP_FSEEK(fp, off, whence) fseeko((fp), (off_t)(off), (whence))
#define XP_FTELL(fp) ftello(fp)
#endif

#ifndef MINIZ_NO_ZLIB_COMPATIBLE_NAMES
#define MINIZ_NO_ZLIB_COMPATIBLE_NAMES
#endif
#include "miniz.h"
#include "libchdr/chd.h"
#include "../../hw/xbox/chihiro/chihiro-des.h"
#include "../block/xgrid-iso.h"

#define XP_ISO_SECTOR 2048u
#define XP_RAW_SECTOR 2352u
#define XP_GD_LBA_OFFSET 45000u
#define XP_FATX_SECTOR 512u
#define XP_FATX_CLUSTER_SECTORS 32u
#define XP_FATX_CLUSTER_BYTES (XP_FATX_CLUSTER_SECTORS * XP_FATX_SECTOR)
#define XP_FATX_SUPERBLOCK 4096u
#define XP_FATX_ENTRY_BYTES 64u
#define XP_MIB (1024u * 1024u)
#define XP_CHIHIRO_SYSTEM_AREA (0x8000u * XP_FATX_SECTOR)
#define XP_MAX_FILE_BYTES (16u * 1024u * 1024u)
#define XP_MAX_ISO_TABLE (16u * 1024u * 1024u)
#define XP_MAX_ISO_FILES 100000u
#define XP_MAX_ISO_DEPTH 64u
#define XP_MAX_ZIP_ENTRIES 4096u
#define XP_MAX_XISO_ENTRIES 100000u
#define XP_MAX_KEY_BYTES (64u * 1024u)
#define XP_MAX_CHD_HUNK (16u * 1024u * 1024u)
#define XP_MAX_METADATA 512u

typedef struct XpIo {
    bool (*read_at)(void *opaque, uint64_t offset, void *buffer, size_t size);
    void *opaque;
    uint64_t size;
    void (*destroy)(void *opaque);
} XpIo;

/* ------------------------------------------------------------------ errors */

#if defined(__GNUC__)
#define XP_PRINTF_LIKE(format_index, args_index) \
    __attribute__((format(gnu_printf, format_index, args_index)))
#else
#define XP_PRINTF_LIKE(format_index, args_index)
#endif

static void xp_error(char *error, size_t error_size, const char *format, ...)
    XP_PRINTF_LIKE(3, 4);

static void xp_error(char *error, size_t error_size, const char *format, ...)
{
    if (error == NULL || error_size == 0) {
        return;
    }

    va_list args;
    va_start(args, format);
    vsnprintf(error, error_size, format, args);
    va_end(args);
    error[error_size - 1] = '\0';
}

static char *xp_strdup(const char *text)
{
    size_t length;
    char *copy;

    if (text == NULL) {
        return NULL;
    }
    length = strlen(text);
    copy = (char *)malloc(length + 1);
    if (copy != NULL) {
        memcpy(copy, text, length + 1);
    }
    return copy;
}

static void xp_copy_text(char *destination, size_t destination_size,
                         const char *source)
{
    if (destination == NULL || destination_size == 0) {
        return;
    }
    if (source == NULL) {
        destination[0] = '\0';
        return;
    }
    snprintf(destination, destination_size, "%s", source);
}

static uint16_t xp_rd16le(const uint8_t *p)
{
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}

static uint32_t xp_rd32le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void xp_wr16le(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void xp_wr32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static bool xp_ascii_ieq(const char *left, const char *right)
{
    if (left == NULL || right == NULL) {
        return false;
    }
    while (*left != '\0' && *right != '\0') {
        if (tolower((unsigned char)*left) != tolower((unsigned char)*right)) {
            return false;
        }
        left++;
        right++;
    }
    return *left == '\0' && *right == '\0';
}

static bool xp_ascii_iends(const char *text, const char *suffix)
{
    size_t text_len;
    size_t suffix_len;

    if (text == NULL || suffix == NULL) {
        return false;
    }
    text_len = strlen(text);
    suffix_len = strlen(suffix);
    if (suffix_len > text_len) {
        return false;
    }
    return xp_ascii_ieq(text + text_len - suffix_len, suffix);
}

static int xp_ascii_icmp(const char *left, const char *right)
{
    while (*left != '\0' && *right != '\0') {
        int a = tolower((unsigned char)*left);
        int b = tolower((unsigned char)*right);
        if (a != b) {
            return a - b;
        }
        left++;
        right++;
    }
    return tolower((unsigned char)*left) - tolower((unsigned char)*right);
}

static bool xp_ascii_starts_ci(const char *text, const char *prefix)
{
    while (*prefix != '\0') {
        if (*text == '\0' ||
            tolower((unsigned char)*text) != tolower((unsigned char)*prefix)) {
            return false;
        }
        text++;
        prefix++;
    }
    return true;
}

static const char *xp_basename(const char *path)
{
    const char *slash;
    const char *backslash;

    if (path == NULL) {
        return "";
    }
    slash = strrchr(path, '/');
    backslash = strrchr(path, '\\');
    if (backslash != NULL && (slash == NULL || backslash > slash)) {
        return backslash + 1;
    }
    return slash != NULL ? slash + 1 : path;
}

static bool xp_extension_is(const char *path, const char *extension)
{
    const char *base = xp_basename(path);
    const char *dot = strrchr(base, '.');
    return dot != NULL && xp_ascii_ieq(dot, extension);
}

static bool xp_parse_uint(const char *text, uint32_t *out)
{
    char *end = NULL;
    unsigned long value;

    if (text == NULL || *text == '\0') {
        return false;
    }
    errno = 0;
    value = strtoul(text, &end, 10);
    if (errno != 0 || end == text || value > UINT32_MAX) {
        return false;
    }
    *out = (uint32_t)value;
    return true;
}

/*
 * Normalizes a relative path from a cue sheet or archive entry. Rejects
 * absolute paths, drive separators and parent escapes. Output uses forward
 * slashes and never starts or ends with one.
 */
static bool xp_normalize_relative(const char *directory, const char *name,
                                  char *out, size_t out_size)
{
    char normalized[1024];
    size_t used = 0;
    const char *p = name;
    size_t directory_length;

    if (name == NULL || name[0] == '\0' || out == NULL || out_size == 0) {
        return false;
    }
    if (name[0] == '/' || name[0] == '\\') {
        return false;
    }

    while (*p != '\0') {
        const char *start = p;
        size_t length;

        while (*p != '\0' && *p != '/' && *p != '\\') {
            if (*p == ':') {
                return false;
            }
            p++;
        }
        length = (size_t)(p - start);
        if (length == 1 && start[0] == '.') {
            /* skip ./ */
        } else if (length == 2 && start[0] == '.' && start[1] == '.') {
            return false;
        } else if (length > 0) {
            if (used + (used != 0 ? 1 : 0) + length >= sizeof(normalized)) {
                return false;
            }
            if (used != 0) {
                normalized[used++] = '/';
            }
            memcpy(normalized + used, start, length);
            used += length;
        }
        if (*p == '/' || *p == '\\') {
            p++;
        }
    }
    if (used == 0) {
        return false;
    }
    normalized[used] = '\0';

    if (directory == NULL || directory[0] == '\0' ||
        strcmp(directory, ".") == 0) {
        if (used + 1 > out_size) {
            return false;
        }
        memcpy(out, normalized, used + 1);
        return true;
    }

    directory_length = strlen(directory);
    while (directory_length > 1 && (directory[directory_length - 1] == '/' ||
                                    directory[directory_length - 1] == '\\')) {
        directory_length--;
    }
    if (directory_length == 1 && directory[0] == '.') {
        return xp_normalize_relative(".", normalized, out, out_size);
    }
    if (directory_length + 1 + used + 1 > out_size) {
        return false;
    }
    memcpy(out, directory, directory_length);
    out[directory_length] = '/';
    memcpy(out + directory_length + 1, normalized, used + 1);
    return true;
}

static bool xp_path_dirname(const char *path, char *out, size_t out_size)
{
    const char *slash;
    const char *backslash;
    const char *end;

    if (path == NULL || out == NULL || out_size == 0) {
        return false;
    }
    slash = strrchr(path, '/');
    backslash = strrchr(path, '\\');
    end = slash;
    if (backslash != NULL && (end == NULL || backslash > end)) {
        end = backslash;
    }
    if (end == NULL) {
        if (out_size < 2) {
            return false;
        }
        strcpy(out, ".");
        return true;
    }
    if ((size_t)(end - path) + 1 > out_size) {
        return false;
    }
    memcpy(out, path, (size_t)(end - path));
    out[end - path] = '\0';
    return true;
}

/* Reads the next line from a mutable text buffer. */
static bool xp_next_line(char **cursor, char **line)
{
    char *start = *cursor;
    char *end;

    if (start == NULL || *start == '\0') {
        return false;
    }
    end = start;
    while (*end != '\0' && *end != '\n' && *end != '\r') {
        end++;
    }
    if (*end != '\0') {
        *end = '\0';
        end++;
        while (*end == '\n' || *end == '\r') {
            end++;
        }
    }
    *cursor = end;
    *line = start;
    return true;
}

static char *xp_skip_space(char *text)
{
    while (*text == ' ' || *text == '\t') {
        text++;
    }
    return text;
}

static bool xp_read_quoted_or_token(char **cursor, char *out, size_t out_size)
{
    char *p = xp_skip_space(*cursor);
    size_t length = 0;

    if (*p == '"') {
        p++;
        while (*p != '\0' && *p != '"') {
            if (length + 1 >= out_size) {
                return false;
            }
            out[length++] = *p++;
        }
        if (*p != '"') {
            return false;
        }
        p++;
    } else {
        while (*p != '\0' && *p != ' ' && *p != '\t') {
            if (length + 1 >= out_size) {
                return false;
            }
            out[length++] = *p++;
        }
    }
    out[length] = '\0';
    *cursor = p;
    return length > 0;
}

/* ------------------------------------------------------------------ file IO */

typedef struct XpFileIo {
    FILE *file;
    uint64_t size;
    uint64_t position;
} XpFileIo;

static bool xp_io_read_all(XpIo *io, uint64_t offset, void *buffer, size_t size)
{
    if (io == NULL || io->read_at == NULL) {
        return false;
    }
    if (offset > io->size || size > io->size - offset) {
        return false;
    }
    if (size == 0) {
        return true;
    }
    return io->read_at(io->opaque, offset, buffer, size);
}

static void xp_io_destroy(XpIo *io)
{
    if (io == NULL) {
        return;
    }
    if (io->destroy != NULL) {
        io->destroy(io->opaque);
    }
    memset(io, 0, sizeof(*io));
}

static bool xp_file_read_at(void *opaque, uint64_t offset, void *buffer,
                            size_t size)
{
    XpFileIo *io = (XpFileIo *)opaque;
    size_t got;

    if (offset > io->size || size > io->size - offset) {
        return false;
    }
    if (io->position != offset) {
        if (XP_FSEEK(io->file, offset, SEEK_SET) != 0) {
            return false;
        }
    }
    got = fread(buffer, 1, size, io->file);
    io->position = offset + (uint64_t)got;
    return got == size;
}

static void xp_file_io_destroy(void *opaque)
{
    XpFileIo *io = (XpFileIo *)opaque;
    if (io != NULL) {
        if (io->file != NULL) {
            fclose(io->file);
        }
        free(io);
    }
}

static bool xp_file_io_open(const char *path, XpIo *out, char *error,
                            size_t error_size)
{
    FILE *file = fopen(path, "rb");
    XpFileIo *state;
    long long size;

    if (file == NULL) {
        xp_error(error, error_size, "cannot open '%s': %s", path,
                 strerror(errno));
        return false;
    }
    if (XP_FSEEK(file, 0, SEEK_END) != 0 || (size = XP_FTELL(file)) < 0 ||
        XP_FSEEK(file, 0, SEEK_SET) != 0) {
        fclose(file);
        xp_error(error, error_size, "cannot measure '%s'", path);
        return false;
    }
    state = (XpFileIo *)calloc(1, sizeof(*state));
    if (state == NULL) {
        fclose(file);
        xp_error(error, error_size, "out of memory");
        return false;
    }
    state->file = file;
    state->size = (uint64_t)size;
    state->position = 0;
    out->read_at = xp_file_read_at;
    out->opaque = state;
    out->size = (uint64_t)size;
    out->destroy = xp_file_io_destroy;
    return true;
}

/* -------------------------------------------------------------------- ZIP */

static bool xp_zip_open(const char *path, mz_zip_archive *zip, char *error,
                        size_t error_size)
{
    memset(zip, 0, sizeof(*zip));
    if (!mz_zip_reader_init_file(zip, path, 0)) {
        xp_error(error, error_size, "cannot open ZIP archive '%s': %s", path,
                 mz_zip_get_error_string(mz_zip_get_last_error(zip)));
        return false;
    }
    if (mz_zip_reader_get_num_files(zip) > XP_MAX_ZIP_ENTRIES) {
        mz_zip_reader_end(zip);
        xp_error(error, error_size, "the archive contains more than %u entries",
                 XP_MAX_ZIP_ENTRIES);
        return false;
    }
    return true;
}

static char *xp_zip_entry_name(mz_zip_archive *zip, mz_uint index)
{
    char *name;
    mz_uint needed = mz_zip_reader_get_filename(zip, index, NULL, 0);
    if (needed == 0) {
        return NULL;
    }
    name = (char *)malloc(needed);
    if (name == NULL) {
        return NULL;
    }
    if (mz_zip_reader_get_filename(zip, index, name, needed) == 0) {
        free(name);
        return NULL;
    }
    return name;
}

static bool xp_zip_read_small(mz_zip_archive *zip, mz_uint index,
                              uint8_t **buffer, size_t *size, char *error,
                              size_t error_size)
{
    mz_zip_archive_file_stat stat;

    if (!mz_zip_reader_file_stat(zip, index, &stat) || stat.m_is_directory) {
        xp_error(error, error_size, "cannot read ZIP entry");
        return false;
    }
    if (stat.m_uncomp_size > XP_MAX_KEY_BYTES) {
        xp_error(error, error_size,
                 "the key entry '%s' is unexpectedly large (%llu bytes)",
                 stat.m_filename, (unsigned long long)stat.m_uncomp_size);
        return false;
    }
    *size = (size_t)stat.m_uncomp_size;
    *buffer = (uint8_t *)malloc(*size + 1);
    if (*buffer == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (*size != 0 &&
        !mz_zip_reader_extract_to_mem(zip, index, *buffer, *size, 0)) {
        free(*buffer);
        *buffer = NULL;
        *size = 0;
        xp_error(error, error_size, "cannot extract ZIP entry '%s': %s",
                 stat.m_filename,
                 mz_zip_get_error_string(mz_zip_get_last_error(zip)));
        return false;
    }
    (*buffer)[*size] = 0;
    return true;
}

static size_t xp_zip_write_stream(void *opaque, mz_uint64 file_ofs,
                                  const void *buffer, size_t size)
{
    FILE *file = (FILE *)opaque;
    (void)file_ofs;
    return fwrite(buffer, 1, size, file);
}

static bool xp_zip_extract_to_file(mz_zip_archive *zip, mz_uint index,
                                   FILE *destination, char *error,
                                   size_t error_size)
{
    if (!mz_zip_reader_extract_to_callback(zip, index, xp_zip_write_stream,
                                           destination, 0)) {
        xp_error(error, error_size, "cannot extract ZIP entry: %s",
                 mz_zip_get_error_string(mz_zip_get_last_error(zip)));
        return false;
    }
    if (fflush(destination) != 0) {
        xp_error(error, error_size, "cannot flush the extracted ZIP entry");
        return false;
    }
    return true;
}

typedef struct XpZipMemberIo {
    char *zip_path;
    mz_uint index;
    uint64_t size;
    mz_zip_archive zip;
    bool zip_open;
    mz_zip_reader_extract_iter_state *iter;
    uint64_t position;
} XpZipMemberIo;

static void xp_zip_member_release_iter(XpZipMemberIo *io)
{
    if (io->iter != NULL) {
        (void)mz_zip_reader_extract_iter_free(io->iter);
        io->iter = NULL;
    }
}

static bool xp_zip_member_start(XpZipMemberIo *io)
{
    if (!io->zip_open) {
        if (!mz_zip_reader_init_file(&io->zip, io->zip_path, 0)) {
            return false;
        }
        io->zip_open = true;
    }
    io->iter = mz_zip_reader_extract_iter_new(&io->zip, io->index, 0);
    io->position = 0;
    return io->iter != NULL;
}

static bool xp_zip_member_read_at(void *opaque, uint64_t offset, void *buffer,
                                  size_t size)
{
    XpZipMemberIo *io = (XpZipMemberIo *)opaque;
    uint8_t scratch[65536];
    size_t done = 0;

    if (offset > io->size || size > io->size - offset) {
        return false;
    }
    if (size == 0) {
        return true;
    }
    if (io->iter == NULL || offset < io->position) {
        xp_zip_member_release_iter(io);
        if (!xp_zip_member_start(io)) {
            return false;
        }
    }

    while (io->position < offset) {
        uint64_t remaining = offset - io->position;
        size_t want =
            remaining < sizeof(scratch) ? (size_t)remaining : sizeof(scratch);
        size_t got = mz_zip_reader_extract_iter_read(io->iter, scratch, want);
        if (got == 0) {
            return false;
        }
        io->position += got;
    }

    while (done < size) {
        size_t got = mz_zip_reader_extract_iter_read(
            io->iter, (uint8_t *)buffer + done, size - done);
        if (got == 0) {
            return false;
        }
        done += got;
        io->position += got;
    }
    return true;
}

static void xp_zip_member_io_destroy(void *opaque)
{
    XpZipMemberIo *io = (XpZipMemberIo *)opaque;
    if (io == NULL) {
        return;
    }
    xp_zip_member_release_iter(io);
    if (io->zip_open) {
        mz_zip_reader_end(&io->zip);
    }
    free(io->zip_path);
    free(io);
}

static bool xp_zip_member_io_open(const char *zip_path, mz_uint index,
                                  uint64_t size, XpIo *out, char *error,
                                  size_t error_size)
{
    XpZipMemberIo *state = (XpZipMemberIo *)calloc(1, sizeof(*state));
    if (state == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    state->zip_path = xp_strdup(zip_path);
    state->index = index;
    state->size = size;
    if (state->zip_path == NULL) {
        free(state);
        xp_error(error, error_size, "out of memory");
        return false;
    }
    out->read_at = xp_zip_member_read_at;
    out->opaque = state;
    out->size = size;
    out->destroy = xp_zip_member_io_destroy;
    return true;
}

static bool xp_zip_find_entry(mz_zip_archive *zip, const char *relative_name,
                              mz_uint *index, uint64_t *size)
{
    char normalized[1024];
    mz_uint count = mz_zip_reader_get_num_files(zip);

    if (!xp_normalize_relative(".", relative_name, normalized,
                               sizeof(normalized))) {
        return false;
    }
    for (mz_uint i = 0; i < count; i++) {
        char *name = xp_zip_entry_name(zip, i);
        mz_zip_archive_file_stat stat;
        char candidate[1024];

        if (name == NULL) {
            continue;
        }
        if (!mz_zip_reader_file_stat(zip, i, &stat) || stat.m_is_directory ||
            !xp_normalize_relative(".", name, candidate, sizeof(candidate))) {
            free(name);
            continue;
        }
        if (xp_ascii_ieq(candidate, normalized)) {
            *index = i;
            *size = stat.m_uncomp_size;
            free(name);
            return true;
        }
        free(name);
    }
    return false;
}

/* -------------------------------------------------------------------- CHD */

typedef struct XpChdTrack {
    chd_file *chd;
    const chd_header *header;
    FILE *file;
    uint8_t *hunk;
    uint32_t hunkbytes;
    uint32_t unitbytes;
    uint32_t cached_hunk;
    bool hunk_valid;
    uint32_t start_frame;
    uint32_t frames;
    uint32_t data_size;
    uint32_t data_offset;
    char type[24];
} XpChdTrack;

static bool xp_chd_find_field(const char *text, const char *field, char *value,
                              size_t value_size)
{
    const char *p = text;
    size_t field_len = strlen(field);

    while ((p = strstr(p, field)) != NULL) {
        if (p == text || p[-1] == ' ' || p[-1] == '\t' || p[-1] == '\0') {
            const char *start = p + field_len;
            const char *end = start;
            size_t length;
            while (*end != '\0' && *end != ' ' && *end != '\t' &&
                   *end != '\r' && *end != '\n') {
                end++;
            }
            length = (size_t)(end - start);
            if (length >= value_size) {
                length = value_size - 1;
            }
            memcpy(value, start, length);
            value[length] = '\0';
            return true;
        }
        p += field_len;
    }
    return false;
}

static uint32_t xp_chd_data_size_for_type(const char *type, bool *audio)
{
    *audio = false;
    if (xp_ascii_ieq(type, "AUDIO")) {
        *audio = true;
        return XP_RAW_SECTOR;
    }
    if (xp_ascii_ieq(type, "MODE1") || xp_ascii_ieq(type, "MODE2_FORM1")) {
        return XP_ISO_SECTOR;
    }
    if (xp_ascii_ieq(type, "MODE1_RAW") || xp_ascii_ieq(type, "MODE2_RAW")) {
        return XP_RAW_SECTOR;
    }
    if (xp_ascii_ieq(type, "MODE2") || xp_ascii_ieq(type, "MODE2_FORM_MIX")) {
        return 2336;
    }
    if (xp_ascii_ieq(type, "MODE2_FORM2")) {
        return 2324;
    }
    return 0;
}

static bool xp_chd_is_track_tag(uint32_t tag)
{
    return tag == GDROM_OLD_METADATA_TAG || tag == GDROM_TRACK_METADATA_TAG ||
           tag == CDROM_OLD_METADATA_TAG || tag == CDROM_TRACK_METADATA_TAG ||
           tag == CDROM_TRACK_METADATA2_TAG;
}

static bool xp_chd_open_track(FILE *file, const char *source, XpChdTrack *out,
                              char *error, size_t error_size)
{
    chd_error err;
    const chd_header *header;
    struct {
        uint32_t number;
        uint32_t frames;
        uint32_t data_size;
        uint32_t data_offset;
        uint32_t start;
        uint32_t pregap;
        bool audio;
        char type[24];
        char pgtype[24];
    } tracks[100];
    size_t track_count = 0;
    uint32_t start = 0;
    size_t best = SIZE_MAX;

    memset(out, 0, sizeof(*out));
    out->file = file;
    err = chd_open_file(file, CHD_OPEN_READ, NULL, &out->chd);
    if (err != CHDERR_NONE) {
        xp_error(error, error_size, "cannot open CHD '%s': %s", source,
                 chd_error_string(err));
        return false;
    }
    header = chd_get_header(out->chd);
    if (header == NULL || header->hunkbytes == 0 ||
        header->hunkbytes > XP_MAX_CHD_HUNK || header->unitbytes == 0 ||
        header->logicalbytes == 0) {
        xp_error(error, error_size, "the CHD '%s' has no readable header",
                 source);
        goto fail;
    }
    out->header = header;
    out->hunkbytes = header->hunkbytes;
    out->unitbytes = header->unitbytes;
    out->hunk = (uint8_t *)malloc(header->hunkbytes);
    if (out->hunk == NULL) {
        xp_error(error, error_size, "out of memory");
        goto fail;
    }
    out->cached_hunk = UINT32_MAX;

    for (uint32_t index = 0;; index++) {
        uint8_t metadata[XP_MAX_METADATA];
        uint32_t result_len = 0;
        uint32_t result_tag = 0;
        uint8_t result_flags = 0;
        char track_field[32];
        char type_field[32];
        char frames_field[32];
        char pregap_field[32];
        char pgtype_field[32];

        err = chd_get_metadata(out->chd, CHDMETATAG_WILDCARD, index, metadata,
                               sizeof(metadata) - 1, &result_len, &result_tag,
                               &result_flags);
        if (err == CHDERR_METADATA_NOT_FOUND) {
            break;
        }
        if (err != CHDERR_NONE) {
            xp_error(error, error_size, "cannot read CHD metadata: %s",
                     chd_error_string(err));
            goto fail;
        }
        if (!xp_chd_is_track_tag(result_tag)) {
            continue;
        }
        if (result_len >= sizeof(metadata)) {
            result_len = sizeof(metadata) - 1;
        }
        metadata[result_len] = '\0';
        if (track_count >= sizeof(tracks) / sizeof(tracks[0])) {
            xp_error(error, error_size, "the CHD has too many tracks");
            goto fail;
        }
        memset(&tracks[track_count], 0, sizeof(tracks[track_count]));
        if (!xp_chd_find_field((const char *)metadata, "TRACK:", track_field,
                               sizeof(track_field)) ||
            !xp_parse_uint(track_field, &tracks[track_count].number) ||
            !xp_chd_find_field((const char *)metadata, "TYPE:", type_field,
                               sizeof(type_field)) ||
            !xp_chd_find_field((const char *)metadata, "FRAMES:", frames_field,
                               sizeof(frames_field)) ||
            !xp_parse_uint(frames_field, &tracks[track_count].frames)) {
            xp_error(error, error_size, "the CHD has malformed track metadata");
            goto fail;
        }
        if (xp_chd_find_field((const char *)metadata, "PREGAP:", pregap_field,
                              sizeof(pregap_field))) {
            (void)xp_parse_uint(pregap_field, &tracks[track_count].pregap);
        }
        if (xp_chd_find_field((const char *)metadata, "PGTYPE:", pgtype_field,
                              sizeof(pgtype_field))) {
            xp_copy_text(tracks[track_count].pgtype,
                         sizeof(tracks[track_count].pgtype), pgtype_field);
        }
        xp_copy_text(tracks[track_count].type, sizeof(tracks[track_count].type),
                     type_field);
        tracks[track_count].data_size = xp_chd_data_size_for_type(
            tracks[track_count].type, &tracks[track_count].audio);
        if (xp_ascii_ieq(tracks[track_count].type, "MODE2_RAW")) {
            tracks[track_count].data_offset = 24;
        } else if (tracks[track_count].data_size == XP_RAW_SECTOR) {
            tracks[track_count].data_offset = 16;
        } else {
            tracks[track_count].data_offset = 0;
        }
        track_count++;
    }
    if (track_count == 0) {
        xp_error(error, error_size, "the CHD has no CD track metadata");
        goto fail;
    }
    for (size_t i = 0; i < track_count; i++) {
        uint64_t end;
        tracks[i].start = start;
        end = (uint64_t)start + tracks[i].frames;
        if (end > UINT32_MAX - 3u) {
            xp_error(error, error_size, "the CHD track timeline is too long");
            goto fail;
        }
        start = (uint32_t)((end + 3u) & ~3u);
        if (!tracks[i].audio && tracks[i].frames > 0 &&
            (best == SIZE_MAX || tracks[i].frames > tracks[best].frames)) {
            best = i;
        }
    }
    if (best == SIZE_MAX) {
        xp_error(error, error_size, "the CHD has no data track");
        goto fail;
    }
    if (tracks[best].data_size != XP_RAW_SECTOR &&
        tracks[best].data_size != XP_ISO_SECTOR) {
        xp_error(error, error_size,
                 "CHD track %u has an unsupported sector size (%u)",
                 tracks[best].number, tracks[best].data_size);
        goto fail;
    }
    out->start_frame = tracks[best].start;
    out->frames = tracks[best].frames;
    /* A data-type pregap stored at the start of the track in the CHD is not
     * part of the data track's own sectors. */
    if (tracks[best].pgtype[0] == 'V' && tracks[best].pregap > 0 &&
        tracks[best].pregap < tracks[best].frames) {
        out->start_frame += tracks[best].pregap;
        out->frames -= tracks[best].pregap;
    }
    out->data_size = tracks[best].data_size;
    out->data_offset = tracks[best].data_offset;
    xp_copy_text(out->type, sizeof(out->type), tracks[best].type);
    return true;

fail:
    if (out->chd != NULL) {
        chd_close(out->chd);
        out->chd = NULL;
    }
    free(out->hunk);
    out->hunk = NULL;
    return false;
}

static bool xp_chd_read_sector(void *opaque, uint32_t lba, uint8_t *destination)
{
    XpChdTrack *track = (XpChdTrack *)opaque;
    uint64_t byte_offset;
    uint64_t hunk;
    uint32_t within;

    if (lba < track->start_frame ||
        (uint64_t)(lba - track->start_frame) >= track->frames) {
        return false;
    }
    byte_offset = (uint64_t)lba * track->unitbytes;
    hunk = byte_offset / track->hunkbytes;
    within = (uint32_t)(byte_offset % track->hunkbytes);
    if (hunk >= track->header->totalhunks ||
        (uint64_t)within + track->data_offset + XP_ISO_SECTOR >
            track->hunkbytes ||
        (uint64_t)within + track->unitbytes > track->hunkbytes) {
        return false;
    }
    if (!track->hunk_valid || track->cached_hunk != (uint32_t)hunk) {
        if (chd_read(track->chd, (uint32_t)hunk, track->hunk) != CHDERR_NONE) {
            return false;
        }
        track->cached_hunk = (uint32_t)hunk;
        track->hunk_valid = true;
    }
    memcpy(destination, track->hunk + within + track->data_offset,
           XP_ISO_SECTOR);
    return true;
}

static void xp_chd_track_destroy(void *opaque)
{
    XpChdTrack *track = (XpChdTrack *)opaque;
    if (track == NULL) {
        return;
    }
    if (track->chd != NULL) {
        chd_close(track->chd);
    }
    if (track->file != NULL) {
        fclose(track->file);
    }
    free(track->hunk);
    free(track);
}

/* ------------------------------------------------------------- track reader */

typedef struct XpTrackOps {
    bool (*read_sector)(void *ctx, uint32_t lba, uint8_t *destination);
    bool (*read_iso)(void *ctx, uint32_t lba, uint8_t *destination,
                     size_t size);
    void (*destroy)(void *ctx);
} XpTrackOps;

typedef struct XpTrack {
    const XpTrackOps *ops;
    void *ctx;
    uint32_t base_lba;
} XpTrack;

typedef struct XpGdTrack {
    XpIo io;
    uint32_t sector_size;
    uint32_t base_lba;
    uint64_t sector_count;
} XpGdTrack;

static bool xp_gd_read_sector(void *opaque, uint32_t lba, uint8_t *destination)
{
    XpGdTrack *track = (XpGdTrack *)opaque;
    uint64_t index;
    uint64_t offset;

    if (lba < track->base_lba) {
        return false;
    }
    index = (uint64_t)lba - track->base_lba;
    if (index >= track->sector_count) {
        return false;
    }
    offset = index * track->sector_size;
    if (track->sector_size == XP_RAW_SECTOR) {
        offset += 16;
    }
    return xp_io_read_all(&track->io, offset, destination, XP_ISO_SECTOR);
}

static bool xp_gd_read_iso(void *opaque, uint32_t lba, uint8_t *destination,
                           size_t size)
{
    XpGdTrack *track = (XpGdTrack *)opaque;
    uint8_t scratch[8 * XP_RAW_SECTOR];

    while (size > 0) {
        uint64_t index;
        size_t sectors;
        size_t raw_bytes;
        size_t produced = 0;

        if (lba < track->base_lba) {
            return false;
        }
        index = (uint64_t)lba - track->base_lba;
        if (index >= track->sector_count) {
            return false;
        }
        sectors = (size + XP_ISO_SECTOR - 1) / XP_ISO_SECTOR;
        if (sectors > sizeof(scratch) / XP_RAW_SECTOR) {
            sectors = sizeof(scratch) / XP_RAW_SECTOR;
        }
        if (sectors > track->sector_count - index) {
            sectors = (size_t)(track->sector_count - index);
        }
        if (sectors == 0) {
            return false;
        }
        raw_bytes = sectors * track->sector_size;
        if (raw_bytes > sizeof(scratch) ||
            !xp_io_read_all(&track->io, index * track->sector_size, scratch,
                            raw_bytes)) {
            return false;
        }
        for (size_t i = 0; i < sectors && produced < size; i++) {
            size_t copy = size - produced;
            const uint8_t *sector =
                scratch + i * track->sector_size +
                (track->sector_size == XP_RAW_SECTOR ? 16 : 0);
            if (copy > XP_ISO_SECTOR) {
                copy = XP_ISO_SECTOR;
            }
            memcpy(destination + produced, sector, copy);
            produced += copy;
        }
        if (produced == 0) {
            return false;
        }
        destination += produced;
        size -= produced;
        lba += (uint32_t)sectors;
    }
    return true;
}

static void xp_gd_owned_destroy(void *opaque)
{
    XpGdTrack *track = (XpGdTrack *)opaque;
    if (track != NULL) {
        xp_io_destroy(&track->io);
        free(track);
    }
}

static const XpTrackOps xp_gd_track_ops = {
    .read_sector = xp_gd_read_sector,
    .read_iso = xp_gd_read_iso,
    .destroy = xp_gd_owned_destroy,
};

static bool xp_gd_track_make(XpGdTrack *track, XpTrack *out, char *error,
                             size_t error_size)
{
    if (track->sector_size != XP_RAW_SECTOR &&
        track->sector_size != XP_ISO_SECTOR) {
        xp_error(error, error_size, "unsupported cue track sector size %u",
                 track->sector_size);
        return false;
    }
    if (track->io.size == 0 || track->io.size < track->sector_size) {
        xp_error(error, error_size, "the cue track is empty");
        return false;
    }
    track->base_lba =
        track->sector_size == XP_RAW_SECTOR ? XP_GD_LBA_OFFSET : 0;
    track->sector_count = track->io.size / track->sector_size;
    if (track->sector_count == 0) {
        xp_error(error, error_size, "the cue track has no complete sectors");
        return false;
    }
    out->ops = &xp_gd_track_ops;
    out->ctx = track;
    out->base_lba = track->base_lba;
    return true;
}

static bool xp_chd_track_read_iso(void *opaque, uint32_t lba,
                                  uint8_t *destination, size_t size)
{
    while (size > 0) {
        uint8_t sector[XP_ISO_SECTOR];
        size_t copy = size < XP_ISO_SECTOR ? size : XP_ISO_SECTOR;
        if (!xp_chd_read_sector(opaque, lba, sector)) {
            return false;
        }
        memcpy(destination, sector, copy);
        destination += copy;
        size -= copy;
        lba++;
    }
    return true;
}

static const XpTrackOps xp_chd_track_ops = {
    .read_sector = xp_chd_read_sector,
    .read_iso = xp_chd_track_read_iso,
    .destroy = xp_chd_track_destroy,
};

static bool xp_track_read_sector(XpTrack *track, uint32_t lba,
                                 uint8_t *destination)
{
    return track->ops->read_sector(track->ctx, lba, destination);
}

static bool xp_track_read_iso(XpTrack *track, uint32_t lba,
                              uint8_t *destination, size_t size)
{
    if (track->ops->read_iso != NULL) {
        return track->ops->read_iso(track->ctx, lba, destination, size);
    }
    while (size > 0) {
        size_t chunk = size < XP_ISO_SECTOR ? size : XP_ISO_SECTOR;
        if (!track->ops->read_sector(track->ctx, lba, destination)) {
            return false;
        }
        destination += chunk;
        size -= chunk;
        lba++;
    }
    return true;
}

static void xp_track_destroy(XpTrack *track)
{
    if (track->ops != NULL && track->ops->destroy != NULL) {
        track->ops->destroy(track->ctx);
    }
    memset(track, 0, sizeof(*track));
}

/* ------------------------------------------------------------------- cue */

static char *xp_read_text_file(const char *path, size_t maximum,
                               size_t *length_out, char *error,
                               size_t error_size)
{
    FILE *file = fopen(path, "rb");
    long long size;
    char *text;

    if (file == NULL) {
        xp_error(error, error_size, "cannot open '%s': %s", path,
                 strerror(errno));
        return NULL;
    }
    if (XP_FSEEK(file, 0, SEEK_END) != 0 || (size = XP_FTELL(file)) < 0 ||
        (uint64_t)size > maximum || XP_FSEEK(file, 0, SEEK_SET) != 0) {
        fclose(file);
        xp_error(error, error_size, "cannot read '%s'", path);
        return NULL;
    }
    text = (char *)malloc((size_t)size + 1);
    if (text == NULL) {
        fclose(file);
        xp_error(error, error_size, "out of memory");
        return NULL;
    }
    if ((size_t)size != 0 &&
        fread(text, 1, (size_t)size, file) != (size_t)size) {
        free(text);
        fclose(file);
        xp_error(error, error_size, "cannot read '%s'", path);
        return NULL;
    }
    fclose(file);
    text[size] = '\0';
    if (length_out != NULL) {
        *length_out = (size_t)size;
    }
    return text;
}

typedef bool (*XpCueSizeFn)(void *opaque, const char *file_name,
                            uint64_t *size);

static bool xp_parse_cue_text(const char *cue_text, XpCueSizeFn size_fn,
                              void *size_opaque, char **track_name,
                              int *sector_size, char *error, size_t error_size)
{
    char *copy = xp_strdup(cue_text);
    char *cursor;
    char *line;
    char current_file[1024];
    char selected_file[1024];
    uint64_t best_size = 0;
    int selected_sector_size = 0;

    if (copy == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    current_file[0] = '\0';
    selected_file[0] = '\0';
    cursor = copy;
    while (xp_next_line(&cursor, &line)) {
        char *p = xp_skip_space(line);
        if (xp_ascii_starts_ci(p, "FILE ")) {
            char *arg = p + 5;
            char name[1024];
            if (!xp_read_quoted_or_token(&arg, name, sizeof(name))) {
                continue;
            }
            xp_copy_text(current_file, sizeof(current_file), name);
        } else if (xp_ascii_starts_ci(p, "TRACK ")) {
            char *arg = p + 6;
            char token[32];
            int candidate = 0;
            uint64_t file_size = 0;

            if (!xp_read_quoted_or_token(&arg, token, sizeof(token)) ||
                !xp_read_quoted_or_token(&arg, token, sizeof(token))) {
                continue;
            }
            if (xp_ascii_ieq(token, "MODE1/2352")) {
                candidate = XP_RAW_SECTOR;
            } else if (xp_ascii_ieq(token, "MODE1/2048")) {
                candidate = XP_ISO_SECTOR;
            }
            if (candidate == 0 || current_file[0] == '\0' ||
                !size_fn(size_opaque, current_file, &file_size)) {
                continue;
            }
            if (file_size > best_size) {
                xp_copy_text(selected_file, sizeof(selected_file),
                             current_file);
                selected_sector_size = candidate;
                best_size = file_size;
            }
        }
    }
    free(copy);
    if (selected_file[0] == '\0' || selected_sector_size == 0) {
        xp_error(error, error_size,
                 "No MODE1 data track with its .bin beside the CUE was found.");
        return false;
    }
    *track_name = xp_strdup(selected_file);
    if (*track_name == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    *sector_size = selected_sector_size;
    return true;
}

typedef struct XpCueDiskContext {
    const char *directory;
} XpCueDiskContext;

static bool xp_cue_disk_size(void *opaque, const char *file_name,
                             uint64_t *size)
{
    XpCueDiskContext *context = (XpCueDiskContext *)opaque;
    char resolved[2048];
    FILE *file;
    long long file_size;

    if (!xp_normalize_relative(context->directory, file_name, resolved,
                               sizeof(resolved))) {
        return false;
    }
    file = fopen(resolved, "rb");
    if (file == NULL) {
        return false;
    }
    if (XP_FSEEK(file, 0, SEEK_END) != 0 || (file_size = XP_FTELL(file)) <= 0) {
        fclose(file);
        return false;
    }
    fclose(file);
    *size = (uint64_t)file_size;
    return true;
}

/* ------------------------------------------------------------- ISO 9660 */

typedef struct XpIsoFile {
    char *name;
    uint32_t lba;
    uint32_t size;
} XpIsoFile;

typedef struct XpIsoFiles {
    XpIsoFile *items;
    size_t count;
    size_t capacity;
} XpIsoFiles;

static void xp_iso_files_free(XpIsoFiles *files)
{
    for (size_t i = 0; i < files->count; i++) {
        free(files->items[i].name);
    }
    free(files->items);
    memset(files, 0, sizeof(*files));
}

static bool xp_iso_files_add(XpIsoFiles *files, const char *name, uint32_t lba,
                             uint32_t size, char *error, size_t error_size)
{
    if (files->count >= XP_MAX_ISO_FILES) {
        xp_error(error, error_size, "The ISO contains too many files.");
        return false;
    }
    if (files->count == files->capacity) {
        size_t capacity = files->capacity == 0 ? 64 : files->capacity * 2;
        XpIsoFile *items =
            (XpIsoFile *)realloc(files->items, capacity * sizeof(*items));
        if (items == NULL) {
            xp_error(error, error_size, "out of memory");
            return false;
        }
        files->items = items;
        files->capacity = capacity;
    }
    files->items[files->count].name = xp_strdup(name);
    if (files->items[files->count].name == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    files->items[files->count].lba = lba;
    files->items[files->count].size = size;
    files->count++;
    return true;
}

typedef struct XpIsoVisited {
    uint32_t lba;
    uint32_t size;
    int depth;
} XpIsoVisited;

typedef struct XpIsoVisitedList {
    XpIsoVisited *items;
    size_t count;
    size_t capacity;
} XpIsoVisitedList;

static bool xp_iso_visited_add(XpIsoVisitedList *visited, uint32_t lba,
                               uint32_t size, int depth, char *error,
                               size_t error_size)
{
    for (size_t i = 0; i < visited->count; i++) {
        if (visited->items[i].lba == lba && visited->items[i].size == size &&
            visited->items[i].depth == depth) {
            xp_error(error, error_size, "The ISO directory tree loops.");
            return false;
        }
    }
    if (visited->count == visited->capacity) {
        size_t capacity = visited->capacity == 0 ? 32 : visited->capacity * 2;
        XpIsoVisited *items =
            (XpIsoVisited *)realloc(visited->items, capacity * sizeof(*items));
        if (items == NULL) {
            xp_error(error, error_size, "out of memory");
            return false;
        }
        visited->items = items;
        visited->capacity = capacity;
    }
    visited->items[visited->count++] = (XpIsoVisited){ lba, size, depth };
    return true;
}

static bool xp_iso_walk_dir(XpTrack *track, uint32_t directory_lba,
                            uint32_t directory_size, int depth,
                            XpIsoVisitedList *visited, XpIsoFiles *files,
                            char *error, size_t error_size)
{
    uint8_t sector[XP_ISO_SECTOR];
    uint64_t sector_index_loaded = UINT64_MAX;
    uint64_t offset = 0;

    if (depth > (int)XP_MAX_ISO_DEPTH) {
        xp_error(error, error_size, "The ISO directory tree is too deep.");
        return false;
    }
    if (directory_size != 0 &&
        !xp_iso_visited_add(visited, directory_lba, directory_size, depth,
                            error, error_size)) {
        return false;
    }
    if (directory_size > XP_MAX_ISO_TABLE) {
        xp_error(error, error_size, "The ISO directory is too large.");
        return false;
    }
    while (offset < directory_size) {
        uint64_t sector_index = offset / XP_ISO_SECTOR;
        uint32_t start = (uint32_t)(offset % XP_ISO_SECTOR);
        uint64_t sector_lba = (uint64_t)directory_lba + sector_index;
        uint32_t length;
        uint32_t file_lba;
        uint32_t file_size;
        uint8_t flags;
        uint32_t name_length;
        char name[256];
        bool special;

        if (sector_lba > UINT32_MAX) {
            xp_error(error, error_size,
                     "The ISO directory leaves the data track.");
            return false;
        }
        if (sector_index != sector_index_loaded) {
            if (!xp_track_read_sector(track, (uint32_t)sector_lba, sector)) {
                xp_error(error, error_size,
                         "The ISO directory leaves the data track.");
                return false;
            }
            sector_index_loaded = sector_index;
        }
        length = sector[start];
        if (length == 0) {
            offset = (sector_index + 1) * XP_ISO_SECTOR;
            continue;
        }
        if (start + length > XP_ISO_SECTOR || length < 34) {
            xp_error(error, error_size,
                     "A malformed ISO directory record was found.");
            return false;
        }
        file_lba = xp_rd32le(sector + start + 2);
        file_size = xp_rd32le(sector + start + 10);
        flags = sector[start + 25];
        name_length = sector[start + 32];
        if (name_length == 0 || start + 33 + name_length > XP_ISO_SECTOR ||
            name_length > sizeof(name) - 1) {
            xp_error(error, error_size, "A malformed ISO file name was found.");
            return false;
        }
        special = name_length == 1 &&
                  (sector[start + 33] == 0 || sector[start + 33] == 1);
        if (!special) {
            for (uint32_t i = 0; i < name_length; i++) {
                uint8_t c = sector[start + 33 + i];
                if (c == 0) {
                    xp_error(error, error_size,
                             "A malformed ISO file name was found.");
                    return false;
                }
                name[i] = (char)c;
            }
            name[name_length] = '\0';
        } else {
            name[0] = '\0';
        }
        offset += length;
        if (special) {
            continue;
        }
        {
            char *semicolon = strchr(name, ';');
            if (semicolon != NULL) {
                *semicolon = '\0';
            }
        }
        if ((flags & 0x02) != 0) {
            if (!xp_iso_walk_dir(track, file_lba, file_size, depth + 1, visited,
                                 files, error, error_size)) {
                return false;
            }
        } else if (!xp_iso_files_add(files, name, file_lba, file_size, error,
                                     error_size)) {
            return false;
        }
    }
    return true;
}

static XpIsoFile *xp_iso_find_file(XpIsoFiles *files, const char *name)
{
    for (size_t i = 0; i < files->count; i++) {
        if (xp_ascii_ieq(files->items[i].name, name)) {
            return &files->items[i];
        }
    }
    return NULL;
}

static XpIsoFile *xp_iso_find_largest_file(XpIsoFiles *files)
{
    XpIsoFile *best = NULL;
    for (size_t i = 0; i < files->count; i++) {
        if (best == NULL || files->items[i].size > best->size) {
            best = &files->items[i];
        }
    }
    return best;
}

static bool xp_iso_read_file_range(XpTrack *track, uint32_t file_lba,
                                   uint32_t file_size, uint64_t offset,
                                   uint8_t *destination, size_t size,
                                   char *error, size_t error_size)
{
    uint64_t cursor = offset;
    size_t done = 0;

    if (offset > file_size || size > file_size - offset) {
        xp_error(error, error_size, "The file range leaves the ISO file.");
        return false;
    }
    while (done < size) {
        uint32_t sector_index = (uint32_t)(cursor / XP_ISO_SECTOR);
        uint32_t in_sector = (uint32_t)(cursor % XP_ISO_SECTOR);
        uint8_t sector[XP_ISO_SECTOR];
        size_t chunk;

        if ((uint64_t)file_lba + sector_index > UINT32_MAX) {
            xp_error(error, error_size, "The ISO file leaves the data track.");
            return false;
        }
        if (in_sector == 0 && size - done >= XP_ISO_SECTOR) {
            size_t sectors = (size - done) / XP_ISO_SECTOR;
            if (!xp_track_read_iso(track, file_lba + sector_index,
                                   destination + done,
                                   sectors * XP_ISO_SECTOR)) {
                xp_error(error, error_size,
                         "The ISO file leaves the data track.");
                return false;
            }
            done += sectors * XP_ISO_SECTOR;
            cursor += sectors * XP_ISO_SECTOR;
            continue;
        }
        if (!xp_track_read_sector(track, file_lba + sector_index, sector)) {
            xp_error(error, error_size, "The ISO file leaves the data track.");
            return false;
        }
        chunk = XP_ISO_SECTOR - in_sector;
        if (chunk > size - done) {
            chunk = size - done;
        }
        memcpy(destination + done, sector + in_sector, chunk);
        done += chunk;
        cursor += chunk;
    }
    return true;
}

/* ------------------------------------------------------------ key archive */

typedef struct XpKeyCandidate {
    uint8_t key[8];
    char loader[16];
    char source[192];
} XpKeyCandidate;

typedef struct XpKeyList {
    XpKeyCandidate *items;
    size_t count;
    size_t capacity;
} XpKeyList;

static void xp_key_list_free(XpKeyList *list)
{
    free(list->items);
    memset(list, 0, sizeof(*list));
}

static bool xp_key_list_add(XpKeyList *list, const XpKeyCandidate *candidate,
                            char *error, size_t error_size)
{
    if (list->count == list->capacity) {
        size_t capacity = list->capacity == 0 ? 8 : list->capacity * 2;
        XpKeyCandidate *items =
            (XpKeyCandidate *)realloc(list->items, capacity * sizeof(*items));
        if (items == NULL) {
            xp_error(error, error_size, "out of memory");
            return false;
        }
        list->items = items;
        list->capacity = capacity;
    }
    list->items[list->count++] = *candidate;
    return true;
}

static void xp_read_fixed_ascii(const uint8_t *data, size_t length, char *out,
                                size_t out_size)
{
    size_t end = 0;
    size_t start = 0;
    size_t count;

    while (end < length && data[end] != 0) {
        end++;
    }
    while (end > 0 && (data[end - 1] == ' ' || data[end - 1] == '\t')) {
        end--;
    }
    while (start < end && (data[start] == ' ' || data[start] == '\t')) {
        start++;
    }
    count = end - start;
    if (count >= out_size) {
        count = out_size - 1;
    }
    memcpy(out, data + start, count);
    out[count] = '\0';
}

static bool xp_printable_ascii(const char *text)
{
    for (const char *p = text; *p != '\0'; p++) {
        if ((unsigned char)*p < ' ' || (unsigned char)*p > '~') {
            return false;
        }
    }
    return true;
}

static void xp_parse_data_key(const uint8_t *data, size_t length,
                              const char *source, XpKeyCandidate *candidate,
                              bool *valid)
{
    bool any = false;
    char loader[16];

    *valid = false;
    if (length != 80) {
        return;
    }
    candidate->key[0] = data[49];
    candidate->key[1] = data[50];
    candidate->key[2] = data[51];
    candidate->key[3] = data[52];
    candidate->key[4] = data[53];
    candidate->key[5] = data[54];
    candidate->key[6] = data[55];
    candidate->key[7] = data[41];
    for (size_t i = 0; i < sizeof(candidate->key); i++) {
        any |= candidate->key[i] != 0;
    }
    xp_read_fixed_ascii(data + 33, 7, loader, sizeof(loader));
    if (!any || loader[0] == '\0' || !xp_printable_ascii(loader)) {
        return;
    }
    xp_copy_text(candidate->loader, sizeof(candidate->loader), loader);
    xp_copy_text(candidate->source, sizeof(candidate->source), source);
    *valid = true;
}

static void xp_parse_pic_key(const uint8_t *data, size_t length,
                             const char *source, XpKeyCandidate *candidate,
                             bool *valid)
{
    static const size_t offsets[10] = {
        0x6E0, 0x6BC, 0x6AA, 0x7DE, 0x7BE, 0x79E, 0x77E, 0x698, 0x686, 0x674,
    };
    uint8_t response[80];

    *valid = false;
    if (length == 0x4000 + 16) {
        length = 0x4000;
    }
    if (length != 0x4000) {
        return;
    }
    for (size_t i = 0; i < 10; i++) {
        for (size_t j = 0; j < 8; j++) {
            response[i * 8 + j] = data[offsets[i] + (j * 2)];
        }
    }
    xp_parse_data_key(response, sizeof(response), source, candidate, valid);
}

static bool xp_pic_is_bios(const char *entry_name)
{
    const char *base = xp_basename(entry_name);
    return xp_ascii_ieq(base, "317-0352-exp.pic") ||
           xp_ascii_ieq(base, "317-0422-jpn.pic") ||
           xp_ascii_ieq(base, "317-unknown.pic");
}

static bool xp_load_keys(const char *key_zip, XpKeyList *keys, char *error,
                         size_t error_size)
{
    mz_zip_archive zip;
    XpKeyList candidates = { 0 };
    XpKeyList fallbacks = { 0 };
    mz_uint count;
    char *zip_base = xp_strdup(xp_basename(key_zip));

    memset(keys, 0, sizeof(*keys));
    if (!xp_zip_open(key_zip, &zip, error, error_size)) {
        free(zip_base);
        return false;
    }
    count = mz_zip_reader_get_num_files(&zip);
    for (mz_uint i = 0; i < count; i++) {
        char *name = xp_zip_entry_name(&zip, i);
        mz_zip_archive_file_stat stat;
        uint8_t *data = NULL;
        size_t data_size = 0;
        XpKeyCandidate candidate;
        bool valid = false;
        char source[192];

        if (name == NULL || !mz_zip_reader_file_stat(&zip, i, &stat) ||
            stat.m_is_directory) {
            free(name);
            continue;
        }
        if (!xp_ascii_iends(name, ".data") && !xp_ascii_iends(name, ".pic")) {
            free(name);
            continue;
        }
        snprintf(source, sizeof(source), "%s -> %s",
                 zip_base != NULL ? zip_base : "(key zip)", name);
        if (!xp_zip_read_small(&zip, i, &data, &data_size, error, error_size)) {
            free(name);
            goto fail;
        }
        if (xp_ascii_iends(name, ".data")) {
            xp_parse_data_key(data, data_size, source, &candidate, &valid);
            if (valid &&
                !xp_key_list_add(&candidates, &candidate, error, error_size)) {
                free(data);
                free(name);
                goto fail;
            }
        } else {
            xp_parse_pic_key(data, data_size, source, &candidate, &valid);
            if (valid) {
                XpKeyList *target =
                    xp_pic_is_bios(name) ? &fallbacks : &candidates;
                if (!xp_key_list_add(target, &candidate, error, error_size)) {
                    free(data);
                    free(name);
                    goto fail;
                }
            }
        }
        free(data);
        free(name);
    }
    mz_zip_reader_end(&zip);
    free(zip_base);

    for (size_t i = 0; i < fallbacks.count; i++) {
        if (!xp_key_list_add(&candidates, &fallbacks.items[i], error,
                             error_size)) {
            xp_key_list_free(&candidates);
            xp_key_list_free(&fallbacks);
            return false;
        }
    }
    xp_key_list_free(&fallbacks);
    if (candidates.count == 0) {
        xp_key_list_free(&candidates);
        xp_error(error, error_size, "No Chihiro key was found in %s.",
                 xp_basename(key_zip));
        return false;
    }
    *keys = candidates;
    return true;

fail:
    mz_zip_reader_end(&zip);
    free(zip_base);
    xp_key_list_free(&candidates);
    xp_key_list_free(&fallbacks);
    return false;
}

/* ------------------------------------------------------------- XISO reader */

typedef struct XpXisoNode {
    char *name;
    bool is_dir;
    uint32_t source_sector;
    uint32_t size;
    uint32_t cluster_start;
    uint32_t cluster_count;
    struct XpXisoNode **children;
    size_t child_count;
    size_t child_capacity;
} XpXisoNode;

typedef struct XpXisoTree {
    XpIo *io;
    uint64_t base;
    XpXisoNode root;
    size_t node_count;
} XpXisoTree;

static void xp_xiso_node_free(XpXisoNode *node)
{
    for (size_t i = 0; i < node->child_count; i++) {
        xp_xiso_node_free(node->children[i]);
    }
    free(node->children);
    free(node->name);
}

static void xp_xiso_tree_free(XpXisoTree *tree)
{
    if (tree != NULL) {
        xp_xiso_node_free(&tree->root);
        memset(tree, 0, sizeof(*tree));
    }
}

static bool xp_xiso_read_at(XpXisoTree *tree, uint64_t offset, void *buffer,
                            size_t size)
{
    if (tree->base > tree->io->size || offset > tree->io->size - tree->base ||
        size > tree->io->size - tree->base - offset) {
        return false;
    }
    return xp_io_read_all(tree->io, tree->base + offset, buffer, size);
}

static bool xp_xiso_name_valid(const char *name)
{
    size_t length = strlen(name);

    if (length == 0 || length > 42) {
        return false;
    }
    for (size_t i = 0; i < length; i++) {
        unsigned char c = (unsigned char)name[i];
        if (c < ' ' || c > '~' || c == '\\' || c == '/' || c == ':' ||
            c == '*' || c == '?' || c == '"' || c == '<' || c == '>' ||
            c == '|') {
            return false;
        }
    }
    return true;
}

static int xp_xiso_child_compare(const void *left, const void *right)
{
    const XpXisoNode *a = *(const XpXisoNode *const *)left;
    const XpXisoNode *b = *(const XpXisoNode *const *)right;
    return xp_ascii_icmp(a->name, b->name);
}

static XpXisoNode *xp_xiso_add_child(XpXisoTree *tree, XpXisoNode *parent,
                                     const char *name, bool is_dir,
                                     uint32_t source_sector, uint32_t size,
                                     char *error, size_t error_size)
{
    XpXisoNode *child;

    if (!xp_xiso_name_valid(name)) {
        xp_error(error, error_size, "The XISO name '%s' is not valid for FATX.",
                 name);
        return NULL;
    }
    if (tree->node_count >= XP_MAX_XISO_ENTRIES) {
        xp_error(error, error_size, "The XISO contains too many entries.");
        return NULL;
    }
    child = (XpXisoNode *)calloc(1, sizeof(*child));
    if (child == NULL) {
        xp_error(error, error_size, "out of memory");
        return NULL;
    }
    child->name = xp_strdup(name);
    if (child->name == NULL) {
        free(child);
        xp_error(error, error_size, "out of memory");
        return NULL;
    }
    child->is_dir = is_dir;
    child->source_sector = source_sector;
    child->size = size;
    tree->node_count++;
    if (parent->child_count == parent->child_capacity) {
        size_t capacity =
            parent->child_capacity == 0 ? 8 : parent->child_capacity * 2;
        XpXisoNode **children = (XpXisoNode **)realloc(
            parent->children, capacity * sizeof(*children));
        if (children == NULL) {
            free(child->name);
            free(child);
            xp_error(error, error_size, "out of memory");
            return NULL;
        }
        parent->children = children;
        parent->child_capacity = capacity;
    }
    parent->children[parent->child_count++] = child;
    return child;
}

static bool xp_xiso_parse_directory(XpXisoTree *tree, XpXisoNode *dir,
                                    uint32_t sector, uint32_t size, int depth,
                                    char *error, size_t error_size)
{
    uint8_t *table;
    uint8_t *visited;
    size_t visited_count;
    uint32_t *stack;
    size_t stack_count = 0;
    size_t stack_capacity;
    uint64_t sectors;
    size_t table_size;

    if (depth > (int)XP_MAX_ISO_DEPTH) {
        xp_error(error, error_size, "The XISO directory tree is too deep.");
        return false;
    }
    if (size == 0) {
        return true;
    }
    if (size > XP_MAX_ISO_TABLE) {
        xp_error(error, error_size, "The XISO directory table is too large.");
        return false;
    }
    sectors = ((uint64_t)size + XP_ISO_SECTOR - 1) / XP_ISO_SECTOR;
    table_size = (size_t)sectors * XP_ISO_SECTOR;
    if (tree->base > tree->io->size ||
        (uint64_t)sector * XP_ISO_SECTOR > tree->io->size - tree->base ||
        table_size >
            tree->io->size - tree->base - (uint64_t)sector * XP_ISO_SECTOR) {
        xp_error(error, error_size,
                 "The XISO directory table leaves its folder.");
        return false;
    }
    table = (uint8_t *)malloc(table_size);
    visited_count = (table_size / 4) + 1;
    visited = (uint8_t *)calloc(visited_count, 1);
    stack_capacity = 64;
    stack = (uint32_t *)malloc(stack_capacity * sizeof(*stack));
    if (table == NULL || visited == NULL || stack == NULL) {
        free(table);
        free(visited);
        free(stack);
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (!xp_xiso_read_at(tree, (uint64_t)sector * XP_ISO_SECTOR, table,
                         table_size)) {
        free(table);
        free(visited);
        free(stack);
        xp_error(error, error_size, "cannot read the XISO directory table");
        return false;
    }

    stack[stack_count++] = 0;
    while (stack_count > 0) {
        uint32_t offset = stack[--stack_count];
        uint16_t left;
        uint16_t right;
        uint32_t start_sector;
        uint32_t file_size;
        uint8_t attributes;
        uint8_t name_length;
        uint32_t entry_size;
        char name[256];
        bool is_dir;

        if ((uint64_t)offset + 14 > table_size || (offset % 4) != 0 ||
            (offset / 4) >= visited_count) {
            xp_error(error, error_size,
                     "A malformed XDVDFS directory entry was found.");
            goto fail;
        }
        if (visited[offset / 4]) {
            continue;
        }
        visited[offset / 4] = 1;
        left = xp_rd16le(table + offset);
        right = xp_rd16le(table + offset + 2);
        start_sector = xp_rd32le(table + offset + 4);
        file_size = xp_rd32le(table + offset + 8);
        attributes = table[offset + 12];
        name_length = table[offset + 13];
        if (name_length == 0 ||
            (uint64_t)offset + 14 + name_length > table_size) {
            xp_error(error, error_size,
                     "A malformed XDVDFS directory name was found.");
            goto fail;
        }
        entry_size = (14u + name_length + 3u) & ~3u;
        if ((uint64_t)offset + entry_size > table_size) {
            xp_error(error, error_size,
                     "A malformed XDVDFS directory entry was found.");
            goto fail;
        }
        memcpy(name, table + offset + 14, name_length);
        name[name_length] = '\0';
        is_dir = (attributes & 0x10) != 0;

        if (stack_count + 2 > stack_capacity) {
            size_t capacity = stack_capacity * 2;
            uint32_t *grown =
                (uint32_t *)realloc(stack, capacity * sizeof(*stack));
            if (grown == NULL) {
                xp_error(error, error_size, "out of memory");
                goto fail;
            }
            stack = grown;
            stack_capacity = capacity;
        }
        if (right != 0 && right != 0xFFFF) {
            uint64_t child = (uint64_t)right * 4;
            if (child + 14 > table_size) {
                xp_error(error, error_size,
                         "A malformed XDVDFS directory link was found.");
                goto fail;
            }
            stack[stack_count++] = (uint32_t)child;
        }
        if (left != 0 && left != 0xFFFF) {
            uint64_t child = (uint64_t)left * 4;
            if (child + 14 > table_size) {
                xp_error(error, error_size,
                         "A malformed XDVDFS directory link was found.");
                goto fail;
            }
            stack[stack_count++] = (uint32_t)child;
        }

        if (strcmp(name, ".") == 0 || strcmp(name, "..") == 0) {
            continue;
        }
        {
            XpXisoNode *child =
                xp_xiso_add_child(tree, dir, name, is_dir, start_sector,
                                  is_dir ? 0 : file_size, error, error_size);
            if (child == NULL) {
                goto fail;
            }
            if (is_dir &&
                !xp_xiso_parse_directory(tree, child, start_sector, file_size,
                                         depth + 1, error, error_size)) {
                goto fail;
            }
        }
    }

    qsort(dir->children, dir->child_count, sizeof(*dir->children),
          xp_xiso_child_compare);
    free(table);
    free(visited);
    free(stack);
    return true;

fail:
    free(table);
    free(visited);
    free(stack);
    return false;
}

static XpXisoNode *xp_xiso_find_child(XpXisoNode *dir, const char *name,
                                      bool directory_expected)
{
    for (size_t i = 0; i < dir->child_count; i++) {
        XpXisoNode *child = dir->children[i];
        if (child->is_dir == directory_expected &&
            xp_ascii_ieq(child->name, name)) {
            return child;
        }
    }
    return NULL;
}

static bool xp_xiso_next_component(const char **cursor, char *out,
                                   size_t out_size)
{
    const char *p = *cursor;
    size_t length = 0;

    while (*p == '\\' || *p == '/') {
        p++;
    }
    if (*p == '\0') {
        *cursor = p;
        return false;
    }
    while (*p != '\0' && *p != '\\' && *p != '/') {
        if (length + 1 >= out_size) {
            return false;
        }
        out[length++] = *p++;
    }
    out[length] = '\0';
    *cursor = p;
    return true;
}

static XpXisoNode *xp_xiso_find_node(XpXisoTree *tree, const char *path)
{
    XpXisoNode *current = &tree->root;
    const char *cursor = path;
    char part[128];

    while (xp_xiso_next_component(&cursor, part, sizeof(part))) {
        XpXisoNode *next = xp_xiso_find_child(current, part, true);
        if (next == NULL) {
            next = xp_xiso_find_child(current, part, false);
        }
        if (next == NULL) {
            return NULL;
        }
        current = next;
    }
    return current;
}

static bool xp_xiso_read_bootid(XpXisoTree *tree, XpXisoNode *bootid,
                                char *executable, size_t executable_size,
                                char *game_id, size_t game_id_size, char *title,
                                size_t title_size, char *error,
                                size_t error_size)
{
    uint8_t *data;
    uint64_t offset = (uint64_t)bootid->source_sector * XP_ISO_SECTOR;
    char name[64];
    const char *p;

    if (bootid->size < 0xC0 || bootid->size > XP_MAX_FILE_BYTES) {
        xp_error(error, error_size,
                 "boot.id is not a Chihiro netboot boot.id.");
        return false;
    }
    data = (uint8_t *)malloc(bootid->size);
    if (data == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (!xp_xiso_read_at(tree, offset, data, bootid->size)) {
        free(data);
        xp_error(error, error_size, "cannot read boot.id from the XISO");
        return false;
    }
    if (memcmp(data, "BTID", 4) != 0 || memcmp(data + 0x20, "XBAM", 4) != 0) {
        free(data);
        xp_error(error, error_size,
                 "boot.id is not a Chihiro netboot boot.id.");
        return false;
    }
    xp_read_fixed_ascii(data + 0xA0, 31, name, sizeof(name));
    p = name;
    while (*p == '\\' || *p == '/') {
        p++;
    }
    xp_copy_text(executable, executable_size, p);
    if (executable[0] == '\0') {
        free(data);
        xp_error(error, error_size, "boot.id names no game executable.");
        return false;
    }
    if (strchr(executable, ':') != NULL) {
        free(data);
        xp_error(error, error_size, "boot.id names an unsafe executable: '%s'.",
                 executable);
        return false;
    }
    {
        const char *cursor = executable;
        char part[128];
        while (xp_xiso_next_component(&cursor, part, sizeof(part))) {
            if (strcmp(part, "..") == 0) {
                free(data);
                xp_error(error, error_size,
                         "boot.id names an unsafe executable: '%s'.",
                         executable);
                return false;
            }
        }
    }
    xp_read_fixed_ascii(data + 0x30, 4, game_id, game_id_size);
    xp_read_fixed_ascii(data + 0x80, 32, title, title_size);
    free(data);
    return true;
}

static bool xp_xiso_add_alias(XpXisoNode *root, const char *path,
                              const XpXisoNode *target, char *error,
                              size_t error_size)
{
    const char *cursor = path;
    char parts[64][128];
    size_t part_count = 0;
    XpXisoNode *parent = root;

    while (xp_xiso_next_component(&cursor, parts[part_count],
                                  sizeof(parts[part_count]))) {
        part_count++;
        if (part_count >= sizeof(parts) / sizeof(parts[0])) {
            xp_error(error, error_size,
                     "boot.id names an executable path that is too deep.");
            return false;
        }
    }
    if (part_count == 0) {
        xp_error(error, error_size, "boot.id names an empty executable path.");
        return false;
    }
    for (size_t i = 0; i + 1 < part_count; i++) {
        XpXisoNode *next = xp_xiso_find_child(parent, parts[i], true);
        if (next == NULL) {
            xp_error(error, error_size,
                     "boot.id names '%s', but its directory does not exist in "
                     "the image.",
                     path);
            return false;
        }
        parent = next;
    }
    if (xp_xiso_find_child(parent, parts[part_count - 1], false) != NULL) {
        xp_error(error, error_size,
                 "boot.id names '%s', which already exists in the image.",
                 path);
        return false;
    }
    {
        XpXisoNode *alias = (XpXisoNode *)calloc(1, sizeof(*alias));
        if (alias == NULL) {
            xp_error(error, error_size, "out of memory");
            return false;
        }
        alias->name = xp_strdup(parts[part_count - 1]);
        if (alias->name == NULL) {
            free(alias);
            xp_error(error, error_size, "out of memory");
            return false;
        }
        alias->is_dir = false;
        alias->source_sector = target->source_sector;
        alias->size = target->size;
        if (parent->child_count == parent->child_capacity) {
            size_t capacity =
                parent->child_capacity == 0 ? 8 : parent->child_capacity * 2;
            XpXisoNode **children = (XpXisoNode **)realloc(
                parent->children, capacity * sizeof(*children));
            if (children == NULL) {
                free(alias->name);
                free(alias);
                xp_error(error, error_size, "out of memory");
                return false;
            }
            parent->children = children;
            parent->child_capacity = capacity;
        }
        parent->children[parent->child_count++] = alias;
        qsort(parent->children, parent->child_count, sizeof(*parent->children),
              xp_xiso_child_compare);
    }
    return true;
}

static bool xp_xiso_tree_open(XpIo *io, XpXisoTree *tree, char *executable,
                              size_t executable_size, char *game_id,
                              size_t game_id_size, char *title,
                              size_t title_size, char *error, size_t error_size)
{
    uint8_t descriptor[XP_ISO_SECTOR];
    uint64_t base;
    uint32_t root_sector;
    uint32_t root_size;
    XpXisoNode *bootid;
    XpXisoNode *executable_node;
    XpXisoNode *target;

    memset(tree, 0, sizeof(*tree));
    tree->io = io;
    base = xgrid_iso_find_game_offset(io->read_at, io->opaque, io->size);
    if (base == UINT64_MAX) {
        xp_error(error, error_size, "No XDVDFS volume was found in the image.");
        return false;
    }
    tree->base = base;
    if (base > io->size || (uint64_t)32 * XP_ISO_SECTOR > io->size - base ||
        !xp_xiso_read_at(tree, (uint64_t)32 * XP_ISO_SECTOR, descriptor,
                         sizeof(descriptor))) {
        xp_error(error, error_size, "cannot read the XDVDFS descriptor");
        return false;
    }
    if (memcmp(descriptor, "MICROSOFT*XBOX*MEDIA", 20) != 0 ||
        memcmp(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20) != 0) {
        xp_error(error, error_size, "No XDVDFS volume was found in the image.");
        return false;
    }
    root_sector = xp_rd32le(descriptor + 0x14);
    root_size = xp_rd32le(descriptor + 0x18);
    if (root_sector == 0 || root_size == 0 || root_size > XP_MAX_ISO_TABLE) {
        xp_error(error, error_size, "The XDVDFS root table is invalid.");
        return false;
    }
    tree->root.is_dir = true;
    if (!xp_xiso_parse_directory(tree, &tree->root, root_sector, root_size, 0,
                                 error, error_size)) {
        xp_xiso_node_free(&tree->root);
        memset(tree, 0, sizeof(*tree));
        return false;
    }
    bootid = xp_xiso_find_child(&tree->root, "boot.id", false);
    if (bootid == NULL) {
        xp_error(error, error_size,
                 "The image has no boot.id; it is not a Chihiro game image.");
        xp_xiso_tree_free(tree);
        return false;
    }
    if (!xp_xiso_read_bootid(tree, bootid, executable, executable_size, game_id,
                             game_id_size, title, title_size, error,
                             error_size)) {
        xp_xiso_tree_free(tree);
        return false;
    }
    executable_node = xp_xiso_find_node(tree, executable);
    if (executable_node == NULL || executable_node->is_dir) {
        char backup[96];
        snprintf(backup, sizeof(backup), "%s.bak", executable);
        target = xp_xiso_find_node(tree, backup);
        if (target == NULL || target->is_dir) {
            target = xp_xiso_find_node(tree, "default.xbe");
        }
        if (target == NULL || target->is_dir) {
            xp_error(error, error_size,
                     "boot.id names '%s', but the image has neither it, "
                     "'%s.bak' nor default.xbe.",
                     executable, executable);
            xp_xiso_tree_free(tree);
            return false;
        }
        if (!xp_xiso_add_alias(&tree->root, executable, target, error,
                               error_size)) {
            xp_xiso_tree_free(tree);
            return false;
        }
    }
    return true;
}

static uint64_t xp_file_clusters(uint32_t size)
{
    return size == 0 ? 0 :
                       ((uint64_t)size + XP_FATX_CLUSTER_BYTES - 1) /
                           XP_FATX_CLUSTER_BYTES;
}

static uint64_t xp_directory_clusters(size_t child_count)
{
    uint64_t bytes = ((uint64_t)child_count + 1) * XP_FATX_ENTRY_BYTES;
    uint64_t clusters =
        (bytes + XP_FATX_CLUSTER_BYTES - 1) / XP_FATX_CLUSTER_BYTES;
    return clusters == 0 ? 1 : clusters;
}

static uint64_t xp_xiso_count_clusters(XpXisoNode *node)
{
    uint64_t total = 0;
    if (node->is_dir) {
        total = xp_directory_clusters(node->child_count);
        for (size_t i = 0; i < node->child_count; i++) {
            total += xp_xiso_count_clusters(node->children[i]);
        }
    } else {
        total = xp_file_clusters(node->size);
    }
    return total;
}

static bool xp_xiso_choose_image_size(uint64_t payload_clusters,
                                      uint64_t *image_bytes,
                                      uint64_t *dimm_bytes, char *error,
                                      size_t error_size)
{
    for (uint64_t dimm = 128 * XP_MIB; dimm <= 1024 * XP_MIB; dimm *= 2) {
        uint64_t image = dimm - XP_CHIHIRO_SYSTEM_AREA;
        uint64_t sectors = image / XP_FATX_SECTOR;
        uint64_t max_cluster = (sectors - 8) / XP_FATX_CLUSTER_SECTORS;
        uint64_t entries = max_cluster + 1;
        uint64_t entry_bytes = entries < 0xFFF0 ? 2 : 4;
        uint64_t fat_bytes = entries * entry_bytes;
        uint64_t data_start_sectors =
            8 + ((fat_bytes + XP_FATX_SUPERBLOCK - 1) / XP_FATX_SUPERBLOCK) *
                    (XP_FATX_SUPERBLOCK / XP_FATX_SECTOR);
        uint64_t available_clusters =
            (sectors - data_start_sectors) / XP_FATX_CLUSTER_SECTORS;

        if (payload_clusters <= available_clusters) {
            *image_bytes = image;
            *dimm_bytes = dimm;
            return true;
        }
    }
    xp_error(error, error_size,
             "The game does not fit a 1024 MiB Chihiro DIMM.");
    return false;
}

static bool xp_xiso_assign_clusters(XpXisoNode *node, uint64_t *next_cluster,
                                    char *error, size_t error_size)
{
    if (node->is_dir) {
        if (*next_cluster > UINT32_MAX) {
            xp_error(error, error_size, "The FATX image is too large.");
            return false;
        }
        node->cluster_start = (uint32_t)*next_cluster;
        node->cluster_count =
            (uint32_t)xp_directory_clusters(node->child_count);
        *next_cluster += node->cluster_count;
        for (size_t i = 0; i < node->child_count; i++) {
            if (!xp_xiso_assign_clusters(node->children[i], next_cluster, error,
                                         error_size)) {
                return false;
            }
        }
        return true;
    }
    node->cluster_count = (uint32_t)xp_file_clusters(node->size);
    if (node->cluster_count == 0) {
        node->cluster_start = 0;
        return true;
    }
    if (*next_cluster > UINT32_MAX) {
        xp_error(error, error_size, "The FATX image is too large.");
        return false;
    }
    node->cluster_start = (uint32_t)*next_cluster;
    *next_cluster += node->cluster_count;
    return true;
}

static bool xp_xiso_mark_chains(XpXisoNode *node, uint32_t *fat,
                                uint64_t fat_entries, uint32_t end_marker,
                                char *error, size_t error_size)
{
    if (node->cluster_count > 0) {
        for (uint32_t i = 0; i < node->cluster_count; i++) {
            uint64_t cluster = (uint64_t)node->cluster_start + i;
            if (cluster >= fat_entries) {
                xp_error(error, error_size,
                         "FATX cluster allocation left the volume.");
                return false;
            }
            fat[cluster] = i == node->cluster_count - 1 ?
                               end_marker :
                               (uint32_t)(cluster + 1);
        }
    }
    if (node->is_dir) {
        for (size_t i = 0; i < node->child_count; i++) {
            if (!xp_xiso_mark_chains(node->children[i], fat, fat_entries,
                                     end_marker, error, error_size)) {
                return false;
            }
        }
    }
    return true;
}

static uint64_t xp_cluster_offset(uint64_t data_start_sectors, uint32_t cluster)
{
    return data_start_sectors * XP_FATX_SECTOR +
           ((uint64_t)cluster - 1) * XP_FATX_CLUSTER_BYTES;
}

static bool xp_xiso_copy_node(XpXisoTree *tree, XpXisoNode *node,
                              uint8_t *destination, uint64_t destination_size,
                              uint64_t data_start_sectors, char *error,
                              size_t error_size)
{
    if (node->is_dir) {
        uint64_t offset =
            xp_cluster_offset(data_start_sectors, node->cluster_start);
        uint64_t directory_bytes =
            (uint64_t)node->cluster_count * XP_FATX_CLUSTER_BYTES;
        if (offset > destination_size ||
            directory_bytes > destination_size - offset) {
            xp_error(error, error_size,
                     "The FATX directory leaves the volume.");
            return false;
        }
        for (size_t i = 0; i < node->child_count; i++) {
            XpXisoNode *child = node->children[i];
            uint8_t *entry = destination + offset + i * XP_FATX_ENTRY_BYTES;
            size_t name_length = strlen(child->name);
            entry[0] = (uint8_t)name_length;
            entry[1] = child->is_dir ? 0x10 : 0x20;
            memcpy(entry + 2, child->name, name_length);
            xp_wr32le(entry + 44, child->cluster_start);
            xp_wr32le(entry + 48, child->is_dir ? 0 : child->size);
        }
        destination[offset + node->child_count * XP_FATX_ENTRY_BYTES] = 0xFF;
        for (size_t i = 0; i < node->child_count; i++) {
            if (!xp_xiso_copy_node(tree, node->children[i], destination,
                                   destination_size, data_start_sectors, error,
                                   error_size)) {
                return false;
            }
        }
        return true;
    }
    if (node->cluster_count == 0) {
        return true;
    }
    {
        uint64_t offset =
            xp_cluster_offset(data_start_sectors, node->cluster_start);
        uint64_t source_offset = (uint64_t)node->source_sector * XP_ISO_SECTOR;
        uint64_t bytes = node->size;
        if (offset > destination_size || bytes > destination_size - offset) {
            xp_error(error, error_size, "The FATX file leaves the volume.");
            return false;
        }
        if (bytes > 0 &&
            !xp_xiso_read_at(tree, source_offset, destination + offset,
                             (size_t)bytes)) {
            xp_error(error, error_size, "cannot read XISO file '%s'",
                     node->name);
            return false;
        }
    }
    return true;
}

static bool xp_build_xiso(XpIo *io, uint8_t *destination,
                          size_t destination_size, XGridChihiroDiscInfo *info,
                          char *error, size_t error_size)
{
    XpXisoTree tree;
    char executable[64];
    char game_id[16];
    char title[64];
    uint64_t payload_clusters;
    uint64_t image_bytes;
    uint64_t dimm_bytes;
    uint64_t next_cluster;
    uint64_t fat_entries;
    uint64_t entry_bytes;
    uint64_t fat_bytes;
    uint64_t data_start_sectors;
    uint32_t end_marker;
    uint32_t *fat = NULL;

    memset(info, 0, sizeof(*info));
    if (!xp_xiso_tree_open(io, &tree, executable, sizeof(executable), game_id,
                           sizeof(game_id), title, sizeof(title), error,
                           error_size)) {
        return false;
    }
    payload_clusters = xp_xiso_count_clusters(&tree.root);
    if (!xp_xiso_choose_image_size(payload_clusters, &image_bytes, &dimm_bytes,
                                   error, error_size)) {
        xp_xiso_tree_free(&tree);
        return false;
    }
    if (destination == NULL) {
        info->image_bytes = image_bytes;
        info->dimm_bytes = dimm_bytes;
        xp_copy_text(info->loader, sizeof(info->loader), executable);
        xp_copy_text(info->fatx_name, sizeof(info->fatx_name), game_id);
        xp_xiso_tree_free(&tree);
        return true;
    }
    if (image_bytes > destination_size) {
        xp_error(error, error_size,
                 "The XISO needs %llu bytes but the DIMM buffer is %llu bytes.",
                 (unsigned long long)image_bytes,
                 (unsigned long long)destination_size);
        xp_xiso_tree_free(&tree);
        return false;
    }

    fat_entries =
        ((image_bytes / XP_FATX_SECTOR - 8) / XP_FATX_CLUSTER_SECTORS) + 1;
    entry_bytes = fat_entries < 0xFFF0 ? 2 : 4;
    fat_bytes = fat_entries * entry_bytes;
    data_start_sectors =
        8 + ((fat_bytes + XP_FATX_SUPERBLOCK - 1) / XP_FATX_SUPERBLOCK) *
                (XP_FATX_SUPERBLOCK / XP_FATX_SECTOR);
    end_marker = entry_bytes == 4 ? 0xFFFFFFFFu : 0xFFFFu;

    fat = (uint32_t *)calloc((size_t)fat_entries, sizeof(*fat));
    if (fat == NULL) {
        xp_error(error, error_size, "out of memory");
        xp_xiso_tree_free(&tree);
        return false;
    }
    next_cluster = 1;
    if (!xp_xiso_assign_clusters(&tree.root, &next_cluster, error,
                                 error_size) ||
        !xp_xiso_mark_chains(&tree.root, fat, fat_entries, end_marker, error,
                             error_size)) {
        free(fat);
        xp_xiso_tree_free(&tree);
        return false;
    }
    memset(destination, 0, destination_size);
    memcpy(destination, "FATX", 4);
    xp_wr32le(destination + 4, 0x58475244u);
    xp_wr32le(destination + 8, XP_FATX_CLUSTER_SECTORS);
    xp_wr32le(destination + 12, 1);
    for (uint64_t i = 0; i < fat_entries; i++) {
        uint32_t value = fat[i];
        if (entry_bytes == 2) {
            uint16_t small = value >= 0xFFFFu ? 0xFFFFu : (uint16_t)value;
            xp_wr16le(destination + XP_FATX_SUPERBLOCK + i * 2, small);
        } else {
            xp_wr32le(destination + XP_FATX_SUPERBLOCK + i * 4, value);
        }
    }
    if (!xp_xiso_copy_node(&tree, &tree.root, destination, destination_size,
                           data_start_sectors, error, error_size)) {
        free(fat);
        xp_xiso_tree_free(&tree);
        return false;
    }
    info->image_bytes = image_bytes;
    info->dimm_bytes = dimm_bytes;
    xp_copy_text(info->loader, sizeof(info->loader), executable);
    xp_copy_text(info->fatx_name, sizeof(info->fatx_name), game_id);
    free(fat);
    xp_xiso_tree_free(&tree);
    return true;
}

/* ------------------------------------------------------------- GD-ROM open */

typedef struct XpSelectedSource {
    XpIo io;
    bool io_open;
    XpTrack track;
    bool track_open;
    bool is_iso;
} XpSelectedSource;

static void xp_selected_free(XpSelectedSource *selected)
{
    if (selected->track_open) {
        xp_track_destroy(&selected->track);
        selected->track_open = false;
    }
    if (selected->io_open) {
        xp_io_destroy(&selected->io);
        selected->io_open = false;
    }
}

typedef struct XpCueZipContext {
    mz_zip_archive *zip;
    const char *cue_directory;
} XpCueZipContext;

static bool xp_cue_zip_size(void *opaque, const char *file_name, uint64_t *size)
{
    XpCueZipContext *context = (XpCueZipContext *)opaque;
    char relative[2048];
    mz_uint index = 0;

    if (!xp_normalize_relative(context->cue_directory, file_name, relative,
                               sizeof(relative))) {
        return false;
    }
    if (!xp_zip_find_entry(context->zip, relative, &index, size)) {
        return false;
    }
    return true;
}

static bool xp_open_cue_in_zip(const char *zip_path, const char *cue_text,
                               const char *cue_entry_name, XpTrack *track,
                               char *error, size_t error_size)
{
    char *track_name = NULL;
    int sector_size = 0;
    char directory[1024];
    char relative[2048];
    mz_zip_archive zip;
    XpCueZipContext context;
    mz_uint track_index = 0;
    uint64_t track_size = 0;
    XpGdTrack *gd;

    if (!xp_path_dirname(cue_entry_name, directory, sizeof(directory))) {
        xp_error(error, error_size, "the CUE entry path is too long");
        return false;
    }
    if (!xp_zip_open(zip_path, &zip, error, error_size)) {
        return false;
    }
    context.zip = &zip;
    context.cue_directory = directory;
    if (!xp_parse_cue_text(cue_text, xp_cue_zip_size, &context, &track_name,
                           &sector_size, error, error_size)) {
        mz_zip_reader_end(&zip);
        return false;
    }
    if (!xp_normalize_relative(directory, track_name, relative,
                               sizeof(relative))) {
        free(track_name);
        mz_zip_reader_end(&zip);
        xp_error(error, error_size,
                 "The CUE track file name is not a safe relative path.");
        return false;
    }
    if (!xp_zip_find_entry(&zip, relative, &track_index, &track_size)) {
        mz_zip_reader_end(&zip);
        free(track_name);
        xp_error(error, error_size,
                 "The CUE track '%s' is missing from the ZIP archive.",
                 relative);
        return false;
    }
    free(track_name);
    mz_zip_reader_end(&zip);
    gd = (XpGdTrack *)calloc(1, sizeof(*gd));
    if (gd == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (!xp_zip_member_io_open(zip_path, track_index, track_size, &gd->io,
                               error, error_size)) {
        free(gd);
        return false;
    }
    gd->sector_size = (uint32_t)sector_size;
    if (!xp_gd_track_make(gd, track, error, error_size)) {
        xp_io_destroy(&gd->io);
        free(gd);
        return false;
    }
    return true;
}

static bool xp_open_cue_file(const char *cue_path, XpTrack *track, char *error,
                             size_t error_size)
{
    char *cue_text;
    char *track_name = NULL;
    int sector_size = 0;
    char directory[1024];
    char resolved[2048];
    XpCueDiskContext context;
    XpGdTrack *gd;

    if (!xp_path_dirname(cue_path, directory, sizeof(directory))) {
        xp_error(error, error_size, "the CUE path is too long");
        return false;
    }
    cue_text =
        xp_read_text_file(cue_path, 1024u * 1024u, NULL, error, error_size);
    if (cue_text == NULL) {
        return false;
    }
    context.directory = directory;
    if (!xp_parse_cue_text(cue_text, xp_cue_disk_size, &context, &track_name,
                           &sector_size, error, error_size)) {
        free(cue_text);
        return false;
    }
    free(cue_text);
    if (!xp_normalize_relative(directory, track_name, resolved,
                               sizeof(resolved))) {
        free(track_name);
        xp_error(error, error_size,
                 "The CUE track file name is not a safe relative path.");
        return false;
    }
    free(track_name);
    gd = (XpGdTrack *)calloc(1, sizeof(*gd));
    if (gd == NULL) {
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (!xp_file_io_open(resolved, &gd->io, error, error_size)) {
        free(gd);
        return false;
    }
    gd->sector_size = (uint32_t)sector_size;
    if (!xp_gd_track_make(gd, track, error, error_size)) {
        xp_io_destroy(&gd->io);
        free(gd);
        return false;
    }
    return true;
}

static bool xp_open_chd_path(const char *path, XpTrack *track, char *error,
                             size_t error_size)
{
    FILE *file = fopen(path, "rb");
    XpChdTrack *chd;

    if (file == NULL) {
        xp_error(error, error_size, "cannot open CHD '%s': %s", path,
                 strerror(errno));
        return false;
    }
    chd = (XpChdTrack *)calloc(1, sizeof(*chd));
    if (chd == NULL) {
        fclose(file);
        xp_error(error, error_size, "out of memory");
        return false;
    }
    if (!xp_chd_open_track(file, path, chd, error, error_size)) {
        fclose(file);
        free(chd);
        return false;
    }
    track->ops = &xp_chd_track_ops;
    track->ctx = chd;
    track->base_lba = chd->start_frame;
    return true;
}

static bool xp_find_zip_kind(mz_zip_archive *zip, mz_uint *index, char **name,
                             const char **kind)
{
    mz_uint count = mz_zip_reader_get_num_files(zip);
    mz_uint cue_index = UINT32_MAX;
    mz_uint chd_index = UINT32_MAX;
    mz_uint iso_index = UINT32_MAX;
    char *cue_name = NULL;
    char *chd_name = NULL;
    char *iso_name = NULL;

    for (mz_uint i = 0; i < count; i++) {
        char *entry = xp_zip_entry_name(zip, i);
        mz_zip_archive_file_stat stat;

        if (entry == NULL) {
            continue;
        }
        if (mz_zip_reader_file_stat(zip, i, &stat) && stat.m_is_directory) {
            free(entry);
            continue;
        }
        if (xp_ascii_iends(entry, ".cue") && cue_index == UINT32_MAX) {
            cue_index = i;
            cue_name = entry;
            continue;
        }
        if (xp_ascii_iends(entry, ".chd") && chd_index == UINT32_MAX) {
            chd_index = i;
            chd_name = entry;
            continue;
        }
        if ((xp_ascii_iends(entry, ".iso") || xp_ascii_iends(entry, ".xiso")) &&
            iso_index == UINT32_MAX) {
            iso_index = i;
            iso_name = entry;
            continue;
        }
        free(entry);
    }
    if (cue_index != UINT32_MAX) {
        *index = cue_index;
        *name = cue_name;
        *kind = "cue";
        free(chd_name);
        free(iso_name);
        return true;
    }
    if (chd_index != UINT32_MAX) {
        free(cue_name);
        *index = chd_index;
        *name = chd_name;
        *kind = "chd";
        free(iso_name);
        return true;
    }
    if (iso_index != UINT32_MAX) {
        free(cue_name);
        free(chd_name);
        *index = iso_index;
        *name = iso_name;
        *kind = "iso";
        return true;
    }
    free(cue_name);
    free(chd_name);
    free(iso_name);
    return false;
}

static bool xp_open_selected(const char *source_path, const char *key_path,
                             XpSelectedSource *selected, char *error,
                             size_t error_size)
{
    const char *base = xp_basename(source_path);

    memset(selected, 0, sizeof(*selected));

    if (xp_extension_is(source_path, ".zip")) {
        mz_zip_archive zip;
        mz_uint index = 0;
        char *entry_name = NULL;
        const char *kind = NULL;

        if (!xp_zip_open(source_path, &zip, error, error_size)) {
            return false;
        }
        if (!xp_find_zip_kind(&zip, &index, &entry_name, &kind)) {
            mz_zip_reader_end(&zip);
            xp_error(
                error, error_size,
                "The archive contains no Chihiro cue, CHD or XBOXOG ISO: %s",
                base);
            return false;
        }
        if (strcmp(kind, "iso") == 0) {
            mz_zip_archive_file_stat stat;
            if (!mz_zip_reader_file_stat(&zip, index, &stat) ||
                !xp_zip_member_io_open(source_path, index, stat.m_uncomp_size,
                                       &selected->io, error, error_size)) {
                free(entry_name);
                mz_zip_reader_end(&zip);
                return false;
            }
            selected->io_open = true;
            selected->is_iso = true;
            free(entry_name);
            mz_zip_reader_end(&zip);
            return true;
        }
        if (strcmp(kind, "cue") == 0) {
            uint8_t *cue_bytes = NULL;
            size_t cue_size = 0;
            bool opened;

            if (key_path == NULL || key_path[0] == '\0') {
                free(entry_name);
                mz_zip_reader_end(&zip);
                xp_error(error, error_size,
                         "This Chihiro GD-ROM needs its MAME key archive.");
                return false;
            }
            if (!xp_zip_read_small(&zip, index, &cue_bytes, &cue_size, error,
                                   error_size)) {
                free(entry_name);
                mz_zip_reader_end(&zip);
                return false;
            }
            opened = xp_open_cue_in_zip(source_path, (const char *)cue_bytes,
                                        entry_name, &selected->track, error,
                                        error_size);
            free(cue_bytes);
            free(entry_name);
            mz_zip_reader_end(&zip);
            if (!opened) {
                return false;
            }
            selected->track_open = true;
            return true;
        }
        {
            FILE *temp = tmpfile();
            XpChdTrack *chd;

            if (key_path == NULL || key_path[0] == '\0') {
                if (temp != NULL) {
                    fclose(temp);
                }
                free(entry_name);
                mz_zip_reader_end(&zip);
                xp_error(error, error_size,
                         "This Chihiro GD-ROM needs its MAME key archive.");
                return false;
            }
            if (temp == NULL) {
                free(entry_name);
                mz_zip_reader_end(&zip);
                xp_error(error, error_size, "cannot create a temporary file");
                return false;
            }
            if (!xp_zip_extract_to_file(&zip, index, temp, error, error_size) ||
                fseek(temp, 0, SEEK_SET) != 0) {
                fclose(temp);
                free(entry_name);
                mz_zip_reader_end(&zip);
                return false;
            }
            mz_zip_reader_end(&zip);
            free(entry_name);
            chd = (XpChdTrack *)calloc(1, sizeof(*chd));
            if (chd == NULL) {
                fclose(temp);
                xp_error(error, error_size, "out of memory");
                return false;
            }
            if (!xp_chd_open_track(temp, source_path, chd, error, error_size)) {
                fclose(temp);
                free(chd);
                return false;
            }
            selected->track.ops = &xp_chd_track_ops;
            selected->track.ctx = chd;
            selected->track.base_lba = chd->start_frame;
            selected->track_open = true;
            return true;
        }
    }

    if (xp_extension_is(source_path, ".cue")) {
        if (key_path == NULL || key_path[0] == '\0') {
            xp_error(error, error_size,
                     "This Chihiro GD-ROM needs its MAME key archive.");
            return false;
        }
        if (!xp_open_cue_file(source_path, &selected->track, error,
                              error_size)) {
            return false;
        }
        selected->track_open = true;
        return true;
    }
    if (xp_extension_is(source_path, ".chd")) {
        if (key_path == NULL || key_path[0] == '\0') {
            xp_error(error, error_size,
                     "This Chihiro GD-ROM needs its MAME key archive.");
            return false;
        }
        if (!xp_open_chd_path(source_path, &selected->track, error,
                              error_size)) {
            return false;
        }
        selected->track_open = true;
        return true;
    }
    if (xp_extension_is(source_path, ".iso") ||
        xp_extension_is(source_path, ".xiso")) {
        if (!xp_file_io_open(source_path, &selected->io, error, error_size)) {
            return false;
        }
        selected->io_open = true;
        selected->is_iso = true;
        return true;
    }

    xp_error(error, error_size, "Unsupported Chihiro image source: %s", base);
    return false;
}

static bool xp_min_dimm(uint64_t image_bytes, uint64_t *dimm_bytes, char *error,
                        size_t error_size)
{
    for (uint64_t dimm = 128 * XP_MIB; dimm <= 1024 * XP_MIB; dimm *= 2) {
        if (image_bytes <= dimm) {
            *dimm_bytes = dimm;
            return true;
        }
    }
    xp_error(error, error_size,
             "The game image does not fit a 1024 MiB Chihiro DIMM.");
    return false;
}

static uint64_t xp_key_le_value(const uint8_t key[8])
{
    uint64_t value = 0;
    for (size_t i = 0; i < 8; i++) {
        value |= (uint64_t)key[i] << (i * 8);
    }
    return value;
}

/* The key is right when the first decrypted block is the FATX superblock. */
static bool xp_gd_key_matches(XpTrack *track, const XpIsoFile *fatx,
                              const XpKeyCandidate *key)
{
    uint8_t block[8];

    if ((fatx->size & 7u) != 0 || fatx->size < sizeof(block)) {
        return false;
    }
    if (!xp_iso_read_file_range(track, fatx->lba, fatx->size, 0, block,
                                sizeof(block), NULL, 0)) {
        return false;
    }
    chihiro_des_decrypt_buffer(block, sizeof(block), xp_key_le_value(key->key));
    return memcmp(block, "FATX", 4) == 0;
}

static bool xp_gd_mount(const char *key_path, XpTrack *track,
                        uint8_t *destination, size_t destination_size,
                        XGridChihiroDiscInfo *info, char *error,
                        size_t error_size)
{
    XpIsoFiles files = { 0 };
    XpIsoVisitedList visited = { 0 };
    XpKeyList keys = { 0 };
    uint8_t *loader_data = NULL;
    XpIsoFile *selected_fatx = NULL;
    XpKeyCandidate *selected_key = NULL;
    const char *selected_loader = NULL;
    bool result = false;

    {
        uint8_t pvd[XP_ISO_SECTOR];
        uint32_t root_lba;
        uint32_t root_size;
        uint64_t pvd_lba = (uint64_t)track->base_lba + 16;

        if (pvd_lba > UINT32_MAX ||
            !xp_track_read_sector(track, (uint32_t)pvd_lba, pvd) ||
            pvd[0] != 0x01 || memcmp(pvd + 1, "CD001", 5) != 0) {
            xp_error(error, error_size,
                     "No ISO 9660 primary volume descriptor was found.");
            goto out;
        }
        root_lba = xp_rd32le(pvd + 156 + 2);
        root_size = xp_rd32le(pvd + 156 + 10);
        if (!xp_iso_walk_dir(track, root_lba, root_size, 0, &visited, &files,
                             error, error_size)) {
            goto out;
        }
    }

    if (key_path == NULL || key_path[0] == '\0') {
        xp_error(error, error_size,
                 "This Chihiro GD-ROM needs its MAME key archive.");
        goto out;
    }
    if (!xp_load_keys(key_path, &keys, error, error_size)) {
        goto out;
    }
    for (size_t i = 0; i < keys.count; i++) {
        XpIsoFile *loader;
        XpIsoFile *fatx;

        loader = xp_iso_find_file(&files, keys.items[i].loader);
        if (loader == NULL || loader->size < 0xE0 ||
            loader->size > XP_MAX_FILE_BYTES) {
            continue;
        }
        free(loader_data);
        loader_data = (uint8_t *)malloc(loader->size);
        if (loader_data == NULL) {
            xp_error(error, error_size, "out of memory");
            goto out;
        }
        if (!xp_iso_read_file_range(track, loader->lba, loader->size, 0,
                                    loader_data, loader->size, error,
                                    error_size)) {
            continue;
        }
        {
            char fatx_name[64];
            xp_read_fixed_ascii(loader_data + 0xC0, 0x20, fatx_name,
                                sizeof(fatx_name));
            if (fatx_name[0] == '\0') {
                continue;
            }
            fatx = xp_iso_find_file(&files, fatx_name);
            if (fatx != NULL && fatx->size >= 8 &&
                xp_gd_key_matches(track, fatx, &keys.items[i])) {
                selected_key = &keys.items[i];
                selected_fatx = fatx;
                selected_loader = keys.items[i].loader;
                xp_copy_text(info->fatx_name, sizeof(info->fatx_name),
                             fatx_name);
                break;
            }
        }
    }
    if (selected_key == NULL) {
        selected_fatx = xp_iso_find_largest_file(&files);
        if (selected_fatx == NULL || selected_fatx->size < 8) {
            xp_error(error, error_size,
                     "The disc has no loader/FATX pair and no large file to "
                     "decrypt.");
            goto out;
        }
        if ((selected_fatx->size & 7u) != 0) {
            xp_error(
                error, error_size,
                "The encrypted FATX size (%u) is not a multiple of 8 bytes.",
                selected_fatx->size);
            goto out;
        }
        for (size_t i = 0; i < keys.count; i++) {
            if (xp_gd_key_matches(track, selected_fatx, &keys.items[i])) {
                selected_key = &keys.items[i];
                selected_loader = "(largest file on disc)";
                break;
            }
        }
        if (selected_key == NULL) {
            xp_error(
                error, error_size,
                "The selected key did not produce a FATX image (wrong key?).");
            goto out;
        }
    }
    if ((selected_fatx->size & 7u) != 0) {
        xp_error(error, error_size,
                 "The encrypted FATX size (%u) is not a multiple of 8 bytes.",
                 selected_fatx->size);
        goto out;
    }
    info->image_bytes = selected_fatx->size;
    if (!xp_min_dimm(info->image_bytes, &info->dimm_bytes, error, error_size)) {
        goto out;
    }
    xp_copy_text(info->key_source, sizeof(info->key_source),
                 selected_key->source);
    xp_copy_text(info->loader, sizeof(info->loader), selected_loader);

    if (destination == NULL) {
        if (error != NULL && error_size > 0) {
            error[0] = '\0';
        }
        result = true;
        goto out;
    }
    if (info->image_bytes > destination_size) {
        xp_error(error, error_size,
                 "The GD-ROM image needs %u bytes but the DIMM buffer is %llu "
                 "bytes.",
                 selected_fatx->size, (unsigned long long)destination_size);
        goto out;
    }
    memset(destination, 0, destination_size);
    if (!xp_iso_read_file_range(track, selected_fatx->lba, selected_fatx->size,
                                0, destination, selected_fatx->size, error,
                                error_size)) {
        goto out;
    }
    chihiro_des_decrypt_buffer(destination, selected_fatx->size,
                               xp_key_le_value(selected_key->key));
    if (memcmp(destination, "FATX", 4) != 0) {
        xp_error(error, error_size,
                 "The selected key did not produce a FATX image (wrong key?).");
        goto out;
    }
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    result = true;

out:
    free(loader_data);
    xp_key_list_free(&keys);
    xp_iso_files_free(&files);
    free(visited.items);
    return result;
}

/* --------------------------------------------------------------- public API */

bool xgrid_chihiro_disc_is_source(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return false;
    }
    return xp_extension_is(path, ".cue") || xp_extension_is(path, ".chd") ||
           xp_extension_is(path, ".zip") || xp_extension_is(path, ".iso") ||
           xp_extension_is(path, ".xiso");
}

static bool xp_run(const char *source_path, const char *key_path,
                   uint8_t *destination, size_t destination_size,
                   XGridChihiroDiscInfo *info, char *error, size_t error_size)
{
    XpSelectedSource selected;
    bool result = false;

    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (info == NULL) {
        xp_error(error, error_size, "missing image info");
        return false;
    }
    memset(info, 0, sizeof(*info));
    if (source_path == NULL || source_path[0] == '\0') {
        xp_error(error, error_size, "no Chihiro game image was set");
        return false;
    }
    if (!xgrid_chihiro_disc_is_source(source_path)) {
        xp_error(error, error_size, "unsupported Chihiro image source");
        return false;
    }
    if (!xp_open_selected(source_path, key_path, &selected, error,
                          error_size)) {
        return false;
    }
    if (selected.is_iso) {
        result = xp_build_xiso(&selected.io, destination, destination_size,
                               info, error, error_size);
    } else {
        result = xp_gd_mount(key_path, &selected.track, destination,
                             destination_size, info, error, error_size);
    }
    xp_selected_free(&selected);
    return result;
}

bool xgrid_chihiro_disc_probe(const char *source_path, const char *key_path,
                              XGridChihiroDiscInfo *info, char *error,
                              size_t error_size)
{
    return xp_run(source_path, key_path, NULL, 0, info, error, error_size);
}

bool xgrid_chihiro_disc_mount(const char *source_path, const char *key_path,
                              uint8_t *destination, size_t destination_size,
                              XGridChihiroDiscInfo *info, char *error,
                              size_t error_size)
{
    if (destination == NULL) {
        xp_error(error, error_size, "no DIMM destination buffer");
        return false;
    }
    return xp_run(source_path, key_path, destination, destination_size, info,
                  error, error_size);
}
