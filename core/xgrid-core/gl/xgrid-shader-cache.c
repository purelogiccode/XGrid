/*
 * XGrid OpenGL shader binary cache file format.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-shader-cache.h"

#include <stdbool.h>
#include <string.h>

static bool xgrid_shader_cache_append(GByteArray *out, const void *data,
                                      size_t size)
{
    if (size == 0) {
        return true;
    }
    if (data == NULL || out->len > G_MAXUINT - size) {
        return false;
    }
    g_byte_array_append(out, data, (guint)size);
    return true;
}

static bool xgrid_shader_cache_append_string(GByteArray *out, const char *value,
                                             size_t *value_size)
{
    uint64_t length;

    if (value == NULL) {
        return false;
    }
    length = (uint64_t)strlen(value) + 1;
    if (length == 0 || length > XGRID_SHADER_CACHE_MAX_METADATA_SIZE) {
        return false;
    }
    if (!xgrid_shader_cache_append(out, &length, sizeof(length))) {
        return false;
    }
    if (!xgrid_shader_cache_append(out, value, (size_t)length)) {
        return false;
    }
    *value_size = (size_t)length;
    return true;
}

GByteArray *
xgrid_shader_cache_serialize(const char *xemu_version, const char *gl_vendor,
                             const char *gl_version, uint32_t program_format,
                             const void *state, size_t state_size,
                             const void *program, size_t program_size)
{
    size_t ignored;
    GByteArray *result;

    if (xemu_version == NULL || gl_vendor == NULL || gl_version == NULL ||
        state == NULL || state_size == 0 || program == NULL ||
        program_size == 0 ||
        program_size > XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE ||
        state_size > XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE) {
        return NULL;
    }

    result = g_byte_array_new();
    if (!xgrid_shader_cache_append_string(result, xemu_version, &ignored) ||
        !xgrid_shader_cache_append_string(result, gl_vendor, &ignored) ||
        !xgrid_shader_cache_append_string(result, gl_version, &ignored) ||
        !xgrid_shader_cache_append(result, &program_format,
                                   sizeof(program_format)) ||
        !xgrid_shader_cache_append(result, state, state_size) ||
        !xgrid_shader_cache_append(result, &program_size,
                                   sizeof(program_size)) ||
        !xgrid_shader_cache_append(result, program, program_size)) {
        g_byte_array_free(result, TRUE);
        return NULL;
    }
    return result;
}

static bool xgrid_shader_cache_read(const guint8 **cursor, size_t *remaining,
                                    void *out, size_t size)
{
    if (size > *remaining || out == NULL) {
        return false;
    }
    memcpy(out, *cursor, size);
    *cursor += size;
    *remaining -= size;
    return true;
}

static bool xgrid_shader_cache_read_string(const guint8 **cursor,
                                           size_t *remaining,
                                           const char *expected)
{
    uint64_t length;
    size_t expected_length;

    if (expected == NULL ||
        !xgrid_shader_cache_read(cursor, remaining, &length, sizeof(length))) {
        return false;
    }
    expected_length = strlen(expected) + 1;
    if (length == 0 || length > XGRID_SHADER_CACHE_MAX_METADATA_SIZE ||
        length > *remaining || length != expected_length) {
        return false;
    }
    if (memcmp(*cursor, expected, expected_length) != 0) {
        return false;
    }
    *cursor += expected_length;
    *remaining -= expected_length;
    return true;
}

XGridShaderCacheResult
xgrid_shader_cache_parse(const guint8 *data, size_t size,
                         const char *xemu_version, const char *gl_vendor,
                         const char *gl_version, void *state, size_t state_size,
                         size_t max_program_size, uint32_t *program_format,
                         guint8 **program, size_t *program_size)
{
    const guint8 *cursor = data;
    size_t remaining = size;
    uint32_t format;
    size_t stored_size;
    guint8 *program_data;

    if (data == NULL || xemu_version == NULL || gl_vendor == NULL ||
        gl_version == NULL || state == NULL || state_size == 0 ||
        program_format == NULL || program == NULL || program_size == NULL) {
        return XGRID_SHADER_CACHE_INVALID;
    }
    *program = NULL;
    *program_size = 0;

    if (!xgrid_shader_cache_read_string(&cursor, &remaining, xemu_version) ||
        !xgrid_shader_cache_read_string(&cursor, &remaining, gl_vendor) ||
        !xgrid_shader_cache_read_string(&cursor, &remaining, gl_version) ||
        !xgrid_shader_cache_read(&cursor, &remaining, &format,
                                 sizeof(format)) ||
        !xgrid_shader_cache_read(&cursor, &remaining, state, state_size) ||
        !xgrid_shader_cache_read(&cursor, &remaining, &stored_size,
                                 sizeof(stored_size))) {
        return XGRID_SHADER_CACHE_INVALID;
    }

    if (stored_size == 0 || stored_size > XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE ||
        stored_size > remaining) {
        return XGRID_SHADER_CACHE_INVALID;
    }
    if (remaining != stored_size) {
        return XGRID_SHADER_CACHE_INVALID;
    }
    if (stored_size > max_program_size) {
        return XGRID_SHADER_CACHE_TOO_LARGE;
    }

    program_data = g_malloc(stored_size);
    if (program_data == NULL) {
        return XGRID_SHADER_CACHE_INVALID;
    }
    memcpy(program_data, cursor, stored_size);
    *program_format = format;
    *program = program_data;
    *program_size = stored_size;
    return XGRID_SHADER_CACHE_OK;
}
