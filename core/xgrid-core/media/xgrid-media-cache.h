/*
 * XGrid media probe cache.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * A probe result is content-addressed by the file size, modification time and
 * a hash of the first 64 KiB. Large CHD, CCI and ZArchive images are expensive
 * to reopen, so the command layer may reuse the serialized JSON when none of
 * those key components changed.
 */

#ifndef XGRID_MEDIA_CACHE_H
#define XGRID_MEDIA_CACHE_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Returns the per-user cache directory, or NULL on allocation failure. */
char *xgrid_media_cache_default_directory(void);

/**
 * Looks up the serialized probe result for @p path.
 *
 * @param directory Cache directory from xgrid_media_cache_default_directory()
 *                  or a test directory.
 * @param path Media file that was probed.
 * @return A newly allocated JSON string, or NULL on a miss or read failure.
 */
char *xgrid_media_cache_lookup(const char *directory, const char *path);

/**
 * Stores one serialized probe result. Failures are not fatal; the next probe
 * simply runs again.
 *
 * @param directory Cache directory.
 * @param path Media file that was probed.
 * @param json Result produced by xgrid_media_info_to_json().
 * @return True when the cache file was written.
 */
bool xgrid_media_cache_store(const char *directory, const char *path,
                             const char *json);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MEDIA_CACHE_H */
