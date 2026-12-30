/*
 * XGrid texture pack support: canonical Xbox texture identity, PNG/DDS
 * replacement images and per-launch pack discovery shared by both cores.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_TEXTURE_PACKS_H
#define XGRID_TEXTURE_PACKS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* A replacement texture as RGBA8 rows, one allocation per mip level. */
typedef struct XGridTextureLevel {
    uint32_t width;
    uint32_t height;
    uint8_t *pixels;
} XGridTextureLevel;

typedef struct XGridTextureImage XGridTextureImage;

struct XGridTextureImage {
    uint32_t width;
    uint32_t height;
    uint32_t levels;
    XGridTextureLevel level[16];
};

/* One pack selection environment: the shell writes a text file listing the
 * enabled pack directories (one absolute path per line, highest priority
 * first); XGRID_TEXTURE_DUMP_DIR, when set, receives <hash>.png copies of
 * hashed guest textures. */
typedef struct XGridTexturePacks XGridTexturePacks;

/* True when the Xbox D3DFORMAT code or one of its linear variants can be
 * decoded to canonical RGBA8 for hashing and texture dumping. */
bool xgrid_texture_format_supported(uint32_t format);

/* Decodes one linear (already unswizzled) Xbox texture level to tightly packed
 * RGBA8 pixels. Compressed formats take their linear block stream in @p src.
 * @p palette is raw A8R8G8B8 palette bytes for the paletted format. */
bool xgrid_texture_decode_rgba(uint32_t format, const uint8_t *src,
                               size_t src_size, uint32_t width, uint32_t height,
                               uint32_t src_pitch, const uint8_t *palette,
                               uint32_t palette_entries, uint8_t *dst,
                               size_t dst_size);

/* Canonical 64-bit FNV-1a identity of an RGBA8 image: a magic tag, the
 * little-endian width and height, then the tightly packed pixels. */
uint64_t xgrid_texture_hash_rgba(const uint8_t *rgba, uint32_t width,
                                 uint32_t height);
void xgrid_texture_hash_hex(uint64_t hash, char out[17]);

/* Loads a PNG or DDS replacement image and builds its mip chain. */
XGridTextureImage *xgrid_texture_image_load(const char *path, char *error,
                                            size_t error_size);
void xgrid_texture_image_free(XGridTextureImage *image);

/* Creates a pack index from the selection file and optional dump directory. */
XGridTexturePacks *xgrid_texture_packs_new(const char *selection_file,
                                           const char *dump_dir);
void xgrid_texture_packs_free(XGridTexturePacks *packs);

/* The process-wide index built lazily from XGRID_TEXTURE_PACKS_FILE and
 * XGRID_TEXTURE_DUMP_DIR; NULL when neither is configured. */
XGridTexturePacks *xgrid_texture_packs_global(void);
void xgrid_texture_packs_global_reset(void);

bool xgrid_texture_packs_active(const XGridTexturePacks *packs);

/* Looks up and lazily loads the replacement for a canonical texture hash. */
const XGridTextureImage *xgrid_texture_packs_find(XGridTexturePacks *packs,
                                                  uint64_t hash);

/* Writes one dumped PNG when a dump directory is configured; each hash is
 * written once per process. */
void xgrid_texture_packs_dump(XGridTexturePacks *packs, uint64_t hash,
                              const uint8_t *rgba, uint32_t width,
                              uint32_t height);

/* Number of indexed replacement files and packs (diagnostics/tests). */
size_t xgrid_texture_packs_entry_count(const XGridTexturePacks *packs);
size_t xgrid_texture_packs_source_count(const XGridTexturePacks *packs);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_TEXTURE_PACKS_H */
