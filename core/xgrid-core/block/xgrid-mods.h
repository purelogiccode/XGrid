/*
 * XGrid community patch/mod format support.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Parses user-supplied IPS and JMP patches and mod.txt/files folders, and
 * applies XBE patches without modifying the game image. The formats are
 * documented community formats; xbased's format notes and behavior informed
 * the implementation, without porting its GPL-3.0 source.
 */

#ifndef XGRID_MODS_H
#define XGRID_MODS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef enum XGridModFileKind {
    XGRID_MOD_FILE_REPLACE = 0,
    XGRID_MOD_DIR_ADD = 1,
} XGridModFileKind;

typedef struct XGridModFileOp {
    XGridModFileKind kind;
    char *disc_path;
    char *host_path;
} XGridModFileOp;

typedef enum XGridModPatchKind {
    XGRID_MOD_PATCH_IPS = 0,
    XGRID_MOD_PATCH_JMP = 1,
    XGRID_MOD_PATCH_LINE = 2,
    /* A mod.txt line in a [$u\...] section: @disc_path is the path under
     * E:\TDATA\<title id>\$u\ (for example default.xbe). */
    XGRID_MOD_PATCH_UPDATE_LINE = 3,
} XGridModPatchKind;

typedef struct XGridModPatchOp {
    XGridModPatchKind kind;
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
} XGridModPatchOp;

/* Smallest and largest vblank rate a mod.txt refresh: header can request. */
#define XGRID_MODS_REFRESH_MIN_HZ 20u
#define XGRID_MODS_REFRESH_MAX_HZ 480u

typedef struct XGridModsPlan XGridModsPlan;

/* Builds the ordered overlay plan for one XBE identity. Missing roots or no
 * matching mods return an empty plan (not NULL). */
bool xgrid_mods_plan_build(const char *mods_root, uint32_t title_id,
                           uint32_t version, uint32_t game_region,
                           XGridModsPlan **out_plan);
void xgrid_mods_plan_free(XGridModsPlan *plan);
size_t xgrid_mods_plan_file_count(const XGridModsPlan *plan);
const XGridModFileOp *xgrid_mods_plan_file(const XGridModsPlan *plan,
                                           size_t index);
size_t xgrid_mods_plan_patch_count(const XGridModsPlan *plan);
const XGridModPatchOp *xgrid_mods_plan_patch(const XGridModsPlan *plan,
                                             size_t index);

/* Highest refresh: rate requested by a matching mod.txt, or 0 for none. */
uint32_t xgrid_mods_plan_refresh_hz(const XGridModsPlan *plan);

/* Normalizes a disc-relative path to slash-separated form. Rejects empty,
 * absolute, drive-qualified, parent-relative and overlong paths. */
bool xgrid_mods_normalize_disc_path(const char *source, char *out,
                                    size_t out_size);

/* Reads title id, certificate version and game region from an XBE buffer. */
bool xgrid_mods_xbe_identity(const uint8_t *xbe, size_t length,
                             uint32_t *title_id, uint32_t *version,
                             uint32_t *game_region);

/* Applies one patch form to an in-memory XBE. On failure the XBE is unchanged
 * (except individual line records, which skip on mismatch as the format
 * documents). */
bool xgrid_mods_apply_ips(const uint8_t *ips, size_t ips_len, uint8_t *xbe,
                          size_t xbe_len, char *why, size_t why_size);
/* Applies a JMP patch. @xbe may grow through APPEND records; on success
 * *out_xbe (a new buffer owned by the caller) and *out_len hold the patched
 * executable. On failure *out_xbe is NULL and the input is unchanged. */
bool xgrid_mods_apply_jmp(const char *path, const uint8_t *xbe, size_t xbe_len,
                          const uint8_t *original_xbe, size_t original_len,
                          uint32_t title_id, uint32_t game_region,
                          uint8_t **out_xbe, size_t *out_len, char *why,
                          size_t why_size);
bool xgrid_mods_apply_line(const XGridModPatchOp *op, uint8_t *xbe,
                           size_t xbe_len, char *why, size_t why_size);
/* Same, and reports the executable file offset written through @offset_out
 * when it is not NULL. */
bool xgrid_mods_apply_line_offset(const XGridModPatchOp *op, uint8_t *xbe,
                                  size_t xbe_len, uint32_t *offset_out,
                                  char *why, size_t why_size);

/* Returns the title id named by a JMP header's version= line, or 0. */
uint32_t xgrid_mods_jmp_title(const char *path);

#endif /* XGRID_MODS_H */
