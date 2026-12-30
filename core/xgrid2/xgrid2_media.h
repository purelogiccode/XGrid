/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - media probe and
 * browse JSON builders.
 *
 * The parser works over a small sector reader callback, independent of the
 * guest block graph, so the host can run it in the machine-less media service
 * mode without creating a display or a machine.
 */
#ifndef XGRID2_MEDIA_H
#define XGRID2_MEDIA_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_MEDIA_MAX_BROWSE_DEPTH 4u

typedef bool (*Xgrid2MediaReadFn)(void *opaque, uint64_t offset, void *buffer,
                                  size_t size);

/** Returns a JSON probe result (success or error object); caller frees. */
char *xgrid2_media_probe_json(Xgrid2MediaReadFn read, void *opaque,
                              uint64_t size, const char *format,
                              size_t *length);

/** Returns a JSON browse result (success or error object); caller frees. */
char *xgrid2_media_browse_json(Xgrid2MediaReadFn read, void *opaque,
                               uint64_t size, const char *format,
                               const int32_t *indices, uint32_t depth,
                               size_t *length);

/** Returns `{"version":1,"ok":false,"error":...}`; caller frees. */
char *xgrid2_media_error_json(const char *error, size_t *length);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_MEDIA_H */
