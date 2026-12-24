/*
 * XGrid OpenGL shader binary cache file format.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_SHADER_CACHE_H
#define XGRID_SHADER_CACHE_H

#include <glib.h>
#include <stddef.h>
#include <stdint.h>

#define XGRID_SHADER_CACHE_MAX_METADATA_SIZE (64u * 1024u)
#define XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE (256u * 1024u * 1024u)

typedef enum XGridShaderCacheResult {
    XGRID_SHADER_CACHE_OK = 0,
    XGRID_SHADER_CACHE_INVALID,
    XGRID_SHADER_CACHE_TOO_LARGE,
} XGridShaderCacheResult;

/*
 * Serializes one cache record in the on-disk format shared with the upstream
 * shader cache: three byte-length metadata strings (with terminating NUL), the
 * GL program binary format, the state blob, the program length and the binary.
 */
GByteArray *
xgrid_shader_cache_serialize(const char *xemu_version, const char *gl_vendor,
                             const char *gl_version, uint32_t program_format,
                             const void *state, size_t state_size,
                             const void *program, size_t program_size);

/*
 * Parses and validates one cache record. The metadata strings must match the
 * expected values exactly. A program larger than max_program_size but within
 * the format's absolute limit returns XGRID_SHADER_CACHE_TOO_LARGE without
 * allocating program memory, so a bounded caller can skip the record without
 * treating it as corrupt.
 */
XGridShaderCacheResult
xgrid_shader_cache_parse(const guint8 *data, size_t size,
                         const char *xemu_version, const char *gl_vendor,
                         const char *gl_version, void *state, size_t state_size,
                         size_t max_program_size, uint32_t *program_format,
                         guint8 **program, size_t *program_size);

#endif /* XGRID_SHADER_CACHE_H */
