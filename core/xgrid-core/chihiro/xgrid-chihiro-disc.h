/*
 * XGrid Sega Chihiro source mount for the core.
 *
 * The shell passes the original GD-ROM/ISO source and MAME key archive to the
 * core. This module reads the source directly: it decrypts a Redump cue/bin,
 * MAME CHD or ZIP source into the FATX netboot image or synthesizes the FATX
 * volume from an XBOXOG ISO in the destination DIMM buffer. No prepared netboot
 * cache file is involved.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_CHIHIRO_DISC_H
#define XGRID_CHIHIRO_DISC_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XGridChihiroDiscInfo {
    /* Size of the FATX game volume written to the DIMM buffer. */
    uint64_t image_bytes;
    /* Smallest Chihiro DIMM size (128..1024 MiB) the image fits in. */
    uint64_t dimm_bytes;
    /* Key entry that unlocked a GD-ROM, when one was used. */
    char key_source[160];
    /* Loader file named by the key, or "(largest file on disc)". */
    char loader[64];
    /* FATX file selected from the GD-ROM, when known. */
    char fatx_name[64];
} XGridChihiroDiscInfo;

/* True for a direct Chihiro source this module mounts: cue, chd, zip, iso or
 * xiso. A FATX .bin netboot image is copied by the core as before. */
bool xgrid_chihiro_disc_is_source(const char *path);

/* Reads only the source metadata needed to choose the DIMM size and validate
 * the source/key pair. */
bool xgrid_chihiro_disc_probe(const char *source_path, const char *key_path,
                              XGridChihiroDiscInfo *info, char *error,
                              size_t error_size);

/* Mounts the source into @p destination (the DIMM filesystem RAM). The buffer
 * is zeroed first and must hold the whole image reported by probe. */
bool xgrid_chihiro_disc_mount(const char *source_path, const char *key_path,
                              uint8_t *destination, size_t destination_size,
                              XGridChihiroDiscInfo *info, char *error,
                              size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CHIHIRO_DISC_H */
