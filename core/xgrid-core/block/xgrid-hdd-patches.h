/*
 * XGrid hard-disk read patch store for title-update mods.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Holds the byte ranges [$u\...] mod.txt sections change in a title-update
 * XBE on the hard-disk image. The block read filter overlays matching reads
 * from this store, and guest writes trim any bytes they replace. The store is
 * process-global because one console owns one hard disk, and every caller is
 * serialised by its own reader-writer lock.
 */

#ifndef XGRID_HDD_PATCHES_H
#define XGRID_HDD_PATCHES_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef struct XGridHddPatch {
    uint64_t offset;
    uint8_t *bytes;
    uint32_t length;
} XGridHddPatch;

/* Frees the byte buffers of an array of patches and the array itself. */
void xgrid_hdd_patches_free(XGridHddPatch *patches, size_t count);

/* Replaces the active read patches. Ownership of @patches and its byte buffers
 * moves to the store; NULL or zero entries clear the patches. */
void xgrid_hdd_patches_replace(XGridHddPatch *patches, size_t count);

/* Clears all active read patches. */
void xgrid_hdd_patches_clear(void);

/* Returns how many patch ranges are active. */
size_t xgrid_hdd_patches_count(void);

typedef void (*XGridHddPatchVisitFn)(void *opaque, uint64_t patch_offset,
                                     const uint8_t *bytes, uint32_t length);

/* Visits every patch range overlapping [offset, offset + length). The visitor
 * runs with the store read lock held and must not block or re-enter the store.
 */
void xgrid_hdd_patches_visit(uint64_t offset, uint64_t length,
                             XGridHddPatchVisitFn visit, void *opaque);

/* Drops the bytes replaced by a guest write of [offset, offset + length),
 * splitting or shortening ranges that stay partly intact. */
void xgrid_hdd_patches_trim(uint64_t offset, uint64_t length);

#endif /* XGRID_HDD_PATCHES_H */
