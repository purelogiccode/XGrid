/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - media probe and
 * browse over one path.
 *
 * Opens the container through xbased's native readers (raw files, CHD, CCI,
 * extracted game folders) and hands a bounded sector reader to xgrid2_media.
 * No guest, display or machine is created, so the machine-less media service
 * can answer MEDIA PROBE and MEDIA BROWSE before a run starts.
 */
#ifndef XGRID2_MEDIA_PATH_H
#define XGRID2_MEDIA_PATH_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Returns a JSON probe result (success or error object); caller frees. */
char *xgrid2_media_probe_path_json(const char *path, size_t *length);

/** Returns a JSON browse result (success or error object); caller frees. */
char *xgrid2_media_browse_path_json(const char *path, const int32_t *indices,
                                    uint32_t depth, size_t *length);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_MEDIA_PATH_H */
