/*
 * XGrid media parser internals.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Small helpers shared by the XDVDFS and FATX readers. They are inline so the
 * two filesystem parsers keep one copy of the bounds checks without exporting
 * another symbol from the core.
 */

#ifndef XGRID_MEDIA_INTERNAL_H
#define XGRID_MEDIA_INTERNAL_H

#include "xgrid-media.h"

static inline uint16_t xgrid_media_read_u16(const uint8_t *p)
{
    return (uint16_t)(p[0] | ((uint16_t)p[1] << 8));
}

static inline uint32_t xgrid_media_read_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static inline void xgrid_media_set_error(char *error, size_t size,
                                         const char *text)
{
    if (error != NULL && size > 0) {
        snprintf(error, size, "%s", text);
    }
}

static inline bool xgrid_media_read_at(XGridMediaReadFn read, void *opaque,
                                       uint64_t limit, uint64_t offset,
                                       void *buffer, size_t size)
{
    if (offset > limit || size > limit - offset) {
        return false;
    }

    return read(opaque, offset, buffer, size);
}

/*
 * Hands one entry to the visitor under the response cap. Returns false when the
 * walk should stop; a visitor stop or the cap sets the truncated flag.
 */
static inline bool xgrid_media_emit(XGridMediaListing *listing,
                                    XGridMediaEntryFn visit, void *opaque,
                                    const XGridMediaEntry *entry)
{
    if (listing->count >= XGRID_MEDIA_MAX_LIST_ENTRIES) {
        listing->truncated = true;
        return false;
    }

    listing->count++;
    if (!visit(opaque, entry)) {
        listing->truncated = true;
        return false;
    }

    return true;
}

/** Collects the directory entry at one index while a reader walks a table. */
typedef struct XGridMediaPicker {
    int32_t index;
    int32_t current;
    bool found;
    XGridMediaEntry entry;
} XGridMediaPicker;

static inline bool xgrid_media_pick_visit(void *opaque,
                                          const XGridMediaEntry *entry)
{
    XGridMediaPicker *picker = opaque;

    if (picker->current++ == picker->index) {
        picker->entry = *entry;
        picker->found = true;
        return false;
    }

    return true;
}

/** Routes a filesystem walk through the response cap. */
typedef struct XGridMediaVisitor {
    XGridMediaListing *listing;
    XGridMediaEntryFn visit;
    void *opaque;
} XGridMediaVisitor;

static inline bool xgrid_media_listing_visit(void *opaque,
                                             const XGridMediaEntry *entry)
{
    XGridMediaVisitor *visitor = opaque;

    return xgrid_media_emit(visitor->listing, visitor->visit, visitor->opaque,
                            entry);
}

#endif /* XGRID_MEDIA_INTERNAL_H */
