/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - community mods.
 *
 * The shell hands Core2 a mods folder through XGRID_MODS_DIR. The host reads
 * the disc's default.xbe identity, builds the matching overlay in memory, and
 * writes an xbased mods manifest (plus staged patched files) for the core to
 * consume when the disc opens.
 */
#ifndef XGRID2_MODS_H
#define XGRID2_MODS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_MODS_MAX_FILE (64u * 1024u * 1024u)

typedef bool (*Xgrid2ModsReadFileFn)(void *opaque, const char *disc_path,
                                     uint8_t **data_out,
                                     size_t *length_out);

typedef struct Xgrid2ModsDisc {
    void *opaque;
    Xgrid2ModsReadFileFn read_file;
} Xgrid2ModsDisc;

typedef struct Xgrid2ModsResult {
    char *manifest_path;
    char *staging_dir;
    uint32_t title_id;
    uint32_t version;
    uint32_t refresh_hz;
    size_t file_count;
    size_t update_patch_count;
} Xgrid2ModsResult;

/**
 * Builds the xbased mods manifest for one disc.
 *
 * @param mods_root       The shell's mods folder (XGRID_MODS_DIR).
 * @param staging_parent  Directory that receives the staging folder, usually
 *                        the host data directory.
 * @param default_xbe     The disc's original default.xbe bytes.
 * @param default_xbe_len Length of default_xbe.
 * @param disc            Callback reading other files from the disc; may be
 *                        NULL when no mod patches a non-default file.
 * @param result          Receives the manifest path and staging directory.
 * @param error           Optional buffer for a hard failure message.
 * @param error_size      Size of error.
 * @return True when mods were applied, none matched, or mods were skipped.
 *         False only for a hard failure such as a staging write error.
 */
bool xgrid2_mods_prepare(const char *mods_root, const char *staging_parent,
                         const uint8_t *default_xbe, size_t default_xbe_len,
                         const Xgrid2ModsDisc *disc, Xgrid2ModsResult *result,
                         char *error, size_t error_size);

/** Frees result fields and removes the staging directory. */
void xgrid2_mods_free(Xgrid2ModsResult *result);

/** Returns true when the mods folder exists and contains at least one entry. */
bool xgrid2_mods_root_ready(const char *mods_root);

/** Normalizes a disc-relative path to slash-separated form. */
bool xgrid2_mods_normalize_disc_path(const char *source, char *out,
                                     size_t out_size);

/** Reads title id, certificate version and game region from an XBE buffer. */
bool xgrid2_mods_xbe_identity(const uint8_t *xbe, size_t length,
                              uint32_t *title_id, uint32_t *version,
                              uint32_t *game_region);

/** Applies an IPS patch to an in-memory executable. */
bool xgrid2_mods_apply_ips(const uint8_t *ips, size_t ips_len, uint8_t *xbe,
                           size_t xbe_len, char *why, size_t why_size);

/** Applies a Jay's Magic Patcher file to an in-memory executable. */
bool xgrid2_mods_apply_jmp(const char *path, const uint8_t *xbe, size_t xbe_len,
                           const uint8_t *original_xbe, size_t original_len,
                           uint32_t title_id, uint32_t game_region,
                           uint8_t **out_xbe, size_t *out_len, char *why,
                           size_t why_size);

/** Returns the title id named by a JMP file's version= line, or 0. */
uint32_t xgrid2_mods_jmp_title(const char *path);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_MODS_H */
