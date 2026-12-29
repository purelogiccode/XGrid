/*
 * XGrid hard-disk read patch store for title-update mods.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-hdd-patches.h"

static GRWLock hdd_patches_lock;
static XGridHddPatch *hdd_patches;
static size_t hdd_patch_count;

void xgrid_hdd_patches_free(XGridHddPatch *patches, size_t count)
{
    if (patches == NULL) {
        return;
    }
    for (size_t i = 0; i < count; i++) {
        g_free(patches[i].bytes);
    }
    g_free(patches);
}

void xgrid_hdd_patches_replace(XGridHddPatch *patches, size_t count)
{
    if (count == 0) {
        xgrid_hdd_patches_free(patches, 0);
        patches = NULL;
    }

    g_rw_lock_writer_lock(&hdd_patches_lock);
    xgrid_hdd_patches_free(hdd_patches, hdd_patch_count);
    hdd_patches = patches;
    hdd_patch_count = count;
    g_rw_lock_writer_unlock(&hdd_patches_lock);
}

void xgrid_hdd_patches_clear(void)
{
    xgrid_hdd_patches_replace(NULL, 0);
}

size_t xgrid_hdd_patches_count(void)
{
    g_rw_lock_reader_lock(&hdd_patches_lock);
    size_t count = hdd_patch_count;
    g_rw_lock_reader_unlock(&hdd_patches_lock);
    return count;
}

void xgrid_hdd_patches_visit(uint64_t offset, uint64_t length,
                             XGridHddPatchVisitFn visit, void *opaque)
{
    if (visit == NULL || length == 0 || offset > UINT64_MAX - length) {
        return;
    }

    g_rw_lock_reader_lock(&hdd_patches_lock);
    for (size_t i = 0; i < hdd_patch_count; i++) {
        const XGridHddPatch *patch = &hdd_patches[i];
        uint64_t patch_end = patch->offset + patch->length;
        uint64_t start = MAX(patch->offset, offset);
        uint64_t end = MIN(patch_end, offset + length);

        if (start >= end) {
            continue;
        }
        visit(opaque, start, patch->bytes + (start - patch->offset),
              (uint32_t)(end - start));
    }
    g_rw_lock_reader_unlock(&hdd_patches_lock);
}

void xgrid_hdd_patches_trim(uint64_t offset, uint64_t length)
{
    if (length == 0 || offset > UINT64_MAX - length) {
        return;
    }
    uint64_t write_end = offset + length;

    g_rw_lock_writer_lock(&hdd_patches_lock);
    if (hdd_patch_count == 0) {
        g_rw_lock_writer_unlock(&hdd_patches_lock);
        return;
    }

    XGridHddPatch *kept = g_new0(XGridHddPatch, hdd_patch_count * 2);
    size_t kept_count = 0;

    for (size_t i = 0; i < hdd_patch_count; i++) {
        const XGridHddPatch *patch = &hdd_patches[i];
        uint64_t patch_end = patch->offset + patch->length;

        if (patch_end <= offset || patch->offset >= write_end) {
            kept[kept_count++] = *patch;
            continue;
        }

        if (patch->offset < offset) {
            uint32_t left_len = (uint32_t)(offset - patch->offset);
            kept[kept_count].offset = patch->offset;
            kept[kept_count].length = left_len;
            kept[kept_count].bytes =
                g_memdup2(patch->bytes, left_len);
            kept_count++;
        }
        if (write_end < patch_end) {
            uint64_t right_start = MAX(write_end, patch->offset);
            uint32_t right_len = (uint32_t)(patch_end - right_start);
            kept[kept_count].offset = right_start;
            kept[kept_count].length = right_len;
            kept[kept_count].bytes =
                g_memdup2(patch->bytes + (right_start - patch->offset),
                          right_len);
            kept_count++;
        }
        g_free(patch->bytes);
    }

    g_free(hdd_patches);
    hdd_patches = kept;
    hdd_patch_count = kept_count;
    g_rw_lock_writer_unlock(&hdd_patches_lock);
}
