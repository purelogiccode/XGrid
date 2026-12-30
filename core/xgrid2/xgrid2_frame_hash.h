/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - frame hash support.
 *
 * The shell's TAS determinism check asks for a 32-bit FNV-1a hash of the
 * presented core picture. Core2 obtains the picture through xbased's own
 * screenshot path (32-bit top-down BMP, game picture only), hashes the RGB
 * bytes inside the core process and returns only the hash and geometry.
 */
#ifndef XGRID2_FRAME_HASH_H
#define XGRID2_FRAME_HASH_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Hashes the 32-bit BMP at path into FNV-1a over top-down RGB pixels. */
bool xgrid2_frame_hash_bmp_file(const char *path, uint32_t *hash,
                                uint32_t *width, uint32_t *height, char *error,
                                size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_FRAME_HASH_H */
