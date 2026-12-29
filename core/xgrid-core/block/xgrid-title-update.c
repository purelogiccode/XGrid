/*
 * XGrid title-update mod resolution.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-title-update.h"

#define XGRID_TITLE_UPDATE_MAX_RANGES 4096u
#define XGRID_TITLE_UPDATE_MAX_BYTES (16u * 1024u * 1024u)

typedef struct TitleUpdateGroup {
    char *path;
    GPtrArray *ops;    /* const XGridModPatchOp *, borrowed from the plan */
    const char *label; /* first operation's label, borrowed */
} TitleUpdateGroup;

static void title_update_group_free(gpointer data)
{
    TitleUpdateGroup *group = data;

    if (group == NULL) {
        return;
    }
    g_free(group->path);
    g_ptr_array_free(group->ops, TRUE);
    g_free(group);
}

static bool title_update_append_range(GArray *ranges, size_t *total_bytes,
                                      uint64_t offset, const uint8_t *bytes,
                                      size_t length, char *why,
                                      size_t why_size)
{
    if (length == 0 || length > UINT32_MAX ||
        ranges->len + 1 > XGRID_TITLE_UPDATE_MAX_RANGES ||
        *total_bytes + length > XGRID_TITLE_UPDATE_MAX_BYTES) {
        snprintf(why, why_size,
                 "the changed bytes exceed the %u range / %u MiB limit",
                 XGRID_TITLE_UPDATE_MAX_RANGES,
                 XGRID_TITLE_UPDATE_MAX_BYTES >> 20);
        return false;
    }

    uint8_t *copy = g_try_malloc(length);
    if (copy == NULL) {
        snprintf(why, why_size, "out of memory");
        return false;
    }
    memcpy(copy, bytes, length);

    XGridHddPatch patch = {
        .offset = offset,
        .bytes = copy,
        .length = (uint32_t)length,
    };
    g_array_append_val(ranges, patch);
    *total_bytes += length;
    return true;
}

/* Returns false only for an allocation failure; missing updates and skipped
 * lines are logged and otherwise ignored. */
static bool title_update_file(uint32_t title_id, const TitleUpdateGroup *group,
                              XGridMediaReadFn read, void *opaque,
                              uint64_t volume_offset, uint64_t volume_size,
                              GArray *ranges, size_t *total_bytes)
{
    const char *label = group->label != NULL ? group->label : "mod";
    char title_hex[9];
    char error[256] = "";
    uint8_t *data = NULL;
    size_t data_len = 0;
    XGridMediaExtent *extents = NULL;
    size_t extent_count = 0;

    snprintf(title_hex, sizeof(title_hex), "%08x", title_id);

    char **path_parts = g_strsplit(group->path, "/", -1);
    guint part_count = g_strv_length(path_parts);
    const char **segments = g_new0(const char *, part_count + 4);
    segments[0] = "TDATA";
    segments[1] = title_hex;
    segments[2] = "$u";
    for (guint i = 0; i < part_count; i++) {
        segments[3 + i] = path_parts[i];
    }
    uint32_t segment_count = (uint32_t)part_count + 3;

    bool found = xgrid_media_fatx_read_file(
        read, opaque, volume_size, segments, segment_count, &data, &data_len,
        &extents, &extent_count, error, sizeof(error));
    g_free(segments);
    g_strfreev(path_parts);
    if (!found) {
        fprintf(stderr,
                "xgrid-mods: %s: title-update E:\\TDATA\\%s\\$u\\%s skipped: "
                "%s\n",
                label, title_hex, group->path, error);
        return true;
    }

    uint8_t *original = g_try_malloc(data_len > 0 ? data_len : 1);
    if (original == NULL) {
        g_free(extents);
        g_free(data);
        return false;
    }
    if (data_len > 0) {
        memcpy(original, data, data_len);
    }

    size_t applied = 0;
    for (guint i = 0; i < group->ops->len; i++) {
        const XGridModPatchOp *op = g_ptr_array_index(group->ops, i);
        char why[256] = "";

        if (xgrid_mods_apply_line_offset(op, data, data_len, NULL, why,
                                         sizeof(why))) {
            applied++;
        } else {
            fprintf(stderr,
                    "xgrid-mods: %s: title-update line patch on '%s' skipped: "
                    "%s\n",
                    op->label != NULL ? op->label : "mod", group->path, why);
        }
    }
    if (applied == 0) {
        g_free(original);
        g_free(extents);
        g_free(data);
        return true;
    }

    uint64_t *extent_file_start = g_new0(uint64_t, extent_count);
    uint64_t cumulative = 0;
    for (size_t e = 0; e < extent_count; e++) {
        extent_file_start[e] = cumulative;
        cumulative += extents[e].length;
    }

    guint base_ranges = ranges->len;
    size_t base_bytes = *total_bytes;
    char fail_why[160] = "";
    bool failed = false;
    size_t run_start = 0;

    while (!failed && run_start < data_len) {
        while (run_start < data_len && data[run_start] == original[run_start]) {
            run_start++;
        }
        if (run_start >= data_len) {
            break;
        }
        size_t run_end = run_start;
        while (run_end < data_len && data[run_end] != original[run_end]) {
            run_end++;
        }

        size_t cursor = run_start;
        for (size_t e = 0; e < extent_count && cursor < run_end; e++) {
            uint64_t extent_start = extent_file_start[e];
            uint64_t extent_end = extent_start + extents[e].length;

            if (extent_end <= cursor) {
                continue;
            }
            if (extent_start >= run_end) {
                break;
            }

            uint64_t piece_start = MAX((uint64_t)cursor, extent_start);
            uint64_t piece_end = MIN((uint64_t)run_end, extent_end);
            if (piece_end <= piece_start) {
                continue;
            }

            uint64_t hdd_offset = volume_offset + extents[e].offset +
                                  (piece_start - extent_start);
            if (!title_update_append_range(
                    ranges, total_bytes, hdd_offset,
                    data + (size_t)piece_start, (size_t)(piece_end - piece_start),
                    fail_why, sizeof(fail_why))) {
                failed = true;
                break;
            }
            cursor = (size_t)piece_end;
        }
        if (!failed && cursor < run_end) {
            snprintf(fail_why, sizeof(fail_why),
                     "the changed bytes are outside the file's clusters");
            failed = true;
        }
        run_start = run_end;
    }
    g_free(extent_file_start);

    if (failed) {
        for (guint i = base_ranges; i < ranges->len; i++) {
            g_free(g_array_index(ranges, XGridHddPatch, i).bytes);
        }
        g_array_set_size(ranges, base_ranges);
        *total_bytes = base_bytes;
        fprintf(stderr, "xgrid-mods: %s: title-update %s skipped: %s\n", label,
                group->path, fail_why);
    } else {
        fprintf(stderr,
                "xgrid-mods: %s: applied %zu title-update patch(es) to "
                "E:\\TDATA\\%s\\$u\\%s\n",
                label, applied, title_hex, group->path);
    }

    g_free(original);
    g_free(extents);
    g_free(data);
    return true;
}

bool xgrid_title_update_resolve(uint32_t title_id, const XGridModsPlan *plan,
                                XGridMediaReadFn read, void *opaque,
                                uint64_t volume_offset, uint64_t volume_size,
                                XGridHddPatch **out_patches,
                                size_t *out_count)
{
    if (out_patches == NULL || out_count == NULL) {
        return false;
    }
    *out_patches = NULL;
    *out_count = 0;
    if (plan == NULL || read == NULL) {
        return true;
    }

    GPtrArray *groups = g_ptr_array_new_with_free_func(title_update_group_free);
    GHashTable *by_path =
        g_hash_table_new_full(g_str_hash, g_str_equal, g_free, NULL);

    for (size_t i = 0; i < xgrid_mods_plan_patch_count(plan); i++) {
        const XGridModPatchOp *op = xgrid_mods_plan_patch(plan, i);

        if (op == NULL || op->kind != XGRID_MOD_PATCH_UPDATE_LINE ||
            op->disc_path == NULL) {
            continue;
        }
        char *key = g_ascii_strdown(op->disc_path, -1);
        TitleUpdateGroup *group = g_hash_table_lookup(by_path, key);
        if (group == NULL) {
            group = g_new0(TitleUpdateGroup, 1);
            group->path = g_strdup(op->disc_path);
            group->ops = g_ptr_array_new();
            group->label = op->label;
            g_hash_table_insert(by_path, key, group);
            g_ptr_array_add(groups, group);
            key = NULL;
        }
        g_ptr_array_add(group->ops, (gpointer)op);
        g_free(key);
    }
    g_hash_table_destroy(by_path);

    GArray *ranges = g_array_new(FALSE, TRUE, sizeof(XGridHddPatch));
    size_t total_bytes = 0;
    bool ok = true;

    for (guint i = 0; i < groups->len; i++) {
        TitleUpdateGroup *group = g_ptr_array_index(groups, i);
        if (!title_update_file(title_id, group, read, opaque, volume_offset,
                               volume_size, ranges, &total_bytes)) {
            ok = false;
            break;
        }
    }
    g_ptr_array_free(groups, TRUE);

    if (!ok) {
        for (guint i = 0; i < ranges->len; i++) {
            g_free(g_array_index(ranges, XGridHddPatch, i).bytes);
        }
        g_array_free(ranges, TRUE);
        return false;
    }

    size_t count = ranges->len;
    if (count == 0) {
        g_array_free(ranges, TRUE);
        return true;
    }

    XGridHddPatch *patches = g_new0(XGridHddPatch, count);
    memcpy(patches, ranges->data, count * sizeof(XGridHddPatch));
    g_array_free(ranges, TRUE);
    *out_patches = patches;
    *out_count = count;
    return true;
}
