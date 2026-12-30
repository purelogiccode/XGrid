/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - save-state file
 * naming and listing helpers for the host's SNAPSHOT commands.
 */
#ifndef XGRID2_STATE_H
#define XGRID2_STATE_H

#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/** One state file found in the state directory. */
typedef struct Xgrid2Snapshot {
    char *name;
    long long size;
} Xgrid2Snapshot;

/** Returns 1 when a snapshot name is a safe single file name. */
int xgrid2_snapshot_name_valid(const char *name);

/** Builds `<dir>/<name>.hxs`; returns 0 on success, -1 on invalid/truncated. */
int xgrid2_snapshot_build_path(const char *dir, const char *name,
                               char *out, size_t out_size);

/** Lists state files in `dir` sorted lexicographically by name. The caller
 *  frees the result with xgrid2_snapshot_list_free. A missing directory is an
 *  empty list. Returns 0 on success, -1 on allocation failure. */
int xgrid2_snapshot_list(const char *dir, Xgrid2Snapshot **items_out,
                         size_t *count_out);

/** Frees a list returned by xgrid2_snapshot_list. */
void xgrid2_snapshot_list_free(Xgrid2Snapshot *items, size_t count);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_STATE_H */
