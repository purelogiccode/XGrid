/*
 * XGrid modded disc image view.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Rebuilds the XDVDFS directory tree and file extents in memory with the
 * user's IPS/JMP patches and mod.txt/files replacements applied. Base files
 * stay on their original sectors and are read through the caller's stream;
 * only replaced or patched files use host or memory sources.
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "xgrid-mod-image.h"
#include "xgrid-mods.h"
#include "xgrid-xdvdfs-image.h"
#include "../trainers/xgrid-trainers.h"

#define XGRID_MOD_SECTOR 2048u
#define XGRID_MOD_DESCRIPTOR_SECTOR 32u
#define XGRID_MOD_DIRECTORY_HEADER 14u
#define XGRID_MOD_MAX_TABLE (1u << 20)
#define XGRID_MOD_MAX_DEPTH 64u
#define XGRID_MOD_MAX_NODE_DEPTH 256u
#define XGRID_MOD_MAX_ENTRIES 32768
#define XGRID_MOD_MAX_XBE (64u * 1024u * 1024u)

typedef enum XGridModSourceKind {
    XGRID_MOD_SOURCE_BASE = 0,
    XGRID_MOD_SOURCE_HOST = 1,
    XGRID_MOD_SOURCE_MEMORY = 2,
} XGridModSourceKind;

typedef struct XGridModSource {
    XGridModSourceKind kind;
    uint32_t start_sector;
    char *path;
    FILE *file;
    uint8_t *data;
    size_t length;
} XGridModSource;

typedef struct XGridModEntry {
    char *path;
    bool is_dir;
    uint32_t size;
    XGridModSource *source;
    uint8_t *pristine;
    size_t pristine_size;
} XGridModEntry;

struct XGridModImage {
    XGridModBaseReadFn base_read;
    void *base_opaque;
    uint64_t base_size;
    XGridXdvdfsTree *tree;
    uint64_t size;
    GPtrArray *entries;
    GPtrArray *sources;
    GHashTable *map;
    GMutex lock;
};

static void mod_image_error(Error **errp, const char *format, ...)
    G_GNUC_PRINTF(2, 3);

static void mod_image_error(Error **errp, const char *format, ...)
{
    if (errp == NULL) {
        return;
    }
    va_list args;
    va_start(args, format);
    char *message = g_strdup_vprintf(format, args);
    va_end(args);
    error_setg(errp, "%s", message);
    g_free(message);
}

static void mod_source_free(gpointer data)
{
    XGridModSource *source = data;

    if (source == NULL) {
        return;
    }
    if (source->file != NULL) {
        fclose(source->file);
    }
    g_free(source->path);
    g_free(source->data);
    g_free(source);
}

static void mod_entry_free(gpointer data)
{
    XGridModEntry *entry = data;

    if (entry == NULL) {
        return;
    }
    g_free(entry->path);
    g_free(entry->pristine);
    g_free(entry);
}

static void mod_image_free(XGridModImage *image)
{
    if (image == NULL) {
        return;
    }
    if (image->tree != NULL) {
        xgrid_xdvdfs_tree_free(image->tree);
    }
    if (image->map != NULL) {
        g_hash_table_destroy(image->map);
    }
    if (image->entries != NULL) {
        g_ptr_array_free(image->entries, TRUE);
    }
    if (image->sources != NULL) {
        g_ptr_array_free(image->sources, TRUE);
    }
    g_mutex_clear(&image->lock);
    g_free(image);
}

static bool mod_base_read(XGridModImage *image, uint64_t offset, void *buffer,
                          size_t size)
{
    if (size == 0) {
        return true;
    }
    if (offset > image->base_size || size > image->base_size - offset) {
        return false;
    }
    return image->base_read(image->base_opaque, offset, buffer, size);
}

static uint32_t mod_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint16_t mod_rd16(const uint8_t *p)
{
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}

static bool mod_read_descriptor(XGridModImage *image, uint32_t *root_sector,
                                uint32_t *root_size, Error **errp)
{
    uint8_t descriptor[XGRID_MOD_SECTOR];

    if (!mod_base_read(image,
                       (uint64_t)XGRID_MOD_DESCRIPTOR_SECTOR * XGRID_MOD_SECTOR,
                       descriptor, sizeof(descriptor))) {
        mod_image_error(errp, "xgridmods: cannot read the XDVDFS descriptor");
        return false;
    }
    if (memcmp(descriptor, "MICROSOFT*XBOX*MEDIA", 20) != 0 ||
        memcmp(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20) != 0) {
        mod_image_error(errp, "xgridmods: no XDVDFS volume was found");
        return false;
    }

    *root_sector = mod_rd32(descriptor + 0x14);
    *root_size = mod_rd32(descriptor + 0x18);
    if (*root_sector == 0 || *root_size == 0 ||
        *root_size > XGRID_MOD_MAX_TABLE) {
        mod_image_error(errp, "xgridmods: the XDVDFS root table is invalid");
        return false;
    }
    return true;
}

static bool mod_read_table(XGridModImage *image, uint32_t sector,
                           uint32_t declared_size, uint8_t **out,
                           size_t *out_size, Error **errp)
{
    uint32_t sectors;
    uint64_t offset;
    size_t bytes;
    uint8_t *table;

    if (declared_size == 0 || declared_size > XGRID_MOD_MAX_TABLE) {
        mod_image_error(errp, "xgridmods: a directory table is invalid");
        return false;
    }
    sectors = (declared_size + XGRID_MOD_SECTOR - 1) / XGRID_MOD_SECTOR;
    bytes = (size_t)sectors * XGRID_MOD_SECTOR;
    offset = (uint64_t)sector * XGRID_MOD_SECTOR;
    if (offset > image->base_size ||
        (uint64_t)bytes > image->base_size - offset) {
        mod_image_error(errp,
                        "xgridmods: a directory table is outside the image");
        return false;
    }

    table = g_try_malloc(bytes);
    if (table == NULL) {
        mod_image_error(errp, "xgridmods: out of memory");
        return false;
    }
    if (!mod_base_read(image, offset, table, bytes)) {
        g_free(table);
        mod_image_error(errp, "xgridmods: cannot read a directory table");
        return false;
    }
    *out = table;
    *out_size = bytes;
    return true;
}

static bool mod_table_find_entry(const uint8_t *table, size_t table_size,
                                 uint32_t offset, unsigned depth, int *budget,
                                 const char *target, uint32_t *start_sector,
                                 uint32_t *file_size)
{
    if (depth > XGRID_MOD_MAX_NODE_DEPTH || *budget <= 0 ||
        offset > table_size ||
        table_size - offset < XGRID_MOD_DIRECTORY_HEADER) {
        return false;
    }
    (*budget)--;

    uint16_t left = mod_rd16(table + offset);
    uint16_t right = mod_rd16(table + offset + 2);
    if (left == 0xFFFF) {
        uint32_t padded = (offset / XGRID_MOD_SECTOR + 1u) * XGRID_MOD_SECTOR;
        if (padded >= table_size) {
            return false;
        }
        return mod_table_find_entry(table, table_size, padded, depth + 1,
                                    budget, target, start_sector, file_size);
    }
    if (left != 0 &&
        mod_table_find_entry(table, table_size, (uint32_t)left * 4u, depth + 1,
                             budget, target, start_sector, file_size)) {
        return true;
    }

    uint8_t name_length = table[offset + 13];
    if (name_length > 0 &&
        name_length <= table_size - offset - XGRID_MOD_DIRECTORY_HEADER) {
        const char *name =
            (const char *)table + offset + XGRID_MOD_DIRECTORY_HEADER;
        uint8_t attributes = table[offset + 12];
        if ((attributes & 0x10u) == 0 && strlen(target) == name_length &&
            g_ascii_strncasecmp(name, target, name_length) == 0) {
            *start_sector = mod_rd32(table + offset + 4);
            *file_size = mod_rd32(table + offset + 8);
            return true;
        }
    }

    return right != 0 && right != 0xFFFF &&
           mod_table_find_entry(table, table_size, (uint32_t)right * 4u,
                                depth + 1, budget, target, start_sector,
                                file_size);
}

static bool mod_probe_default_xbe(XGridModImage *image, uint32_t *title_id,
                                  uint32_t *version, uint32_t *game_region,
                                  Error **errp)
{
    uint32_t root_sector;
    uint32_t root_size;
    uint8_t *table = NULL;
    size_t table_size = 0;
    uint32_t start_sector;
    uint32_t file_size;
    int budget = 8192;
    uint8_t probe[0x110];
    uint8_t *headers = NULL;
    uint32_t headers_size;
    uint64_t file_offset;

    if (!mod_read_descriptor(image, &root_sector, &root_size, errp) ||
        !mod_read_table(image, root_sector, root_size, &table, &table_size,
                        errp)) {
        g_free(table);
        return false;
    }

    bool found = mod_table_find_entry(table, table_size, 0, 0, &budget,
                                      "default.xbe", &start_sector, &file_size);
    g_free(table);
    if (!found || file_size < 0x178) {
        mod_image_error(errp,
                        "xgridmods: default.xbe is missing from the root");
        return false;
    }

    file_offset = (uint64_t)start_sector * XGRID_MOD_SECTOR;
    if (file_offset > image->base_size ||
        file_size > image->base_size - file_offset ||
        !mod_base_read(image, file_offset, probe, sizeof(probe)) ||
        memcmp(probe, "XBEH", 4) != 0) {
        mod_image_error(errp, "xgridmods: default.xbe is not readable");
        return false;
    }

    headers_size = mod_rd32(probe + 0x108);
    if (headers_size < 0x178 || headers_size > file_size ||
        headers_size > XGRID_MOD_MAX_TABLE) {
        mod_image_error(errp, "xgridmods: default.xbe headers are invalid");
        return false;
    }
    headers = g_try_malloc(headers_size);
    if (headers == NULL ||
        !mod_base_read(image, file_offset, headers, headers_size) ||
        !xgrid_mods_xbe_identity(headers, headers_size, title_id, version,
                                 game_region)) {
        g_free(headers);
        mod_image_error(errp, "xgridmods: default.xbe identity is invalid");
        return false;
    }
    g_free(headers);
    return true;
}

static bool mod_decode_name(const uint8_t *source, size_t length, char *out,
                            size_t out_size)
{
    size_t used = 0;

    for (size_t i = 0; i < length; i++) {
        uint8_t c = source[i];
        if (c < 0x80) {
            if (c < 0x20 || c == '/' || c == '\\' || c == ':') {
                return false;
            }
            if (used + 1 >= out_size) {
                return false;
            }
            out[used++] = (char)c;
        } else {
            if (used + 2 >= out_size) {
                return false;
            }
            out[used++] = (char)(0xC0u | (c >> 6));
            out[used++] = (char)(0x80u | (c & 0x3Fu));
        }
    }
    if (used == 0 || used > 42) {
        return false;
    }
    out[used] = '\0';
    return true;
}

static char *mod_key(const char *path)
{
    return g_ascii_strdown(path, -1);
}

static XGridModSource *mod_source_new(XGridModImage *image,
                                      XGridModSourceKind kind)
{
    XGridModSource *source = g_new0(XGridModSource, 1);
    source->kind = kind;
    g_ptr_array_add(image->sources, source);
    return source;
}

static bool mod_insert_entry(XGridModImage *image, const char *path,
                             bool is_dir, uint32_t size, XGridModSource *source,
                             Error **errp)
{
    char *key = mod_key(path);
    if (g_hash_table_contains(image->map, key)) {
        g_free(key);
        mod_image_error(errp, "xgridmods: duplicate disc path '%s'", path);
        return false;
    }

    XGridModEntry *entry = g_new0(XGridModEntry, 1);
    entry->path = g_strdup(path);
    entry->is_dir = is_dir;
    entry->size = size;
    entry->source = source;
    g_hash_table_insert(image->map, key, entry);
    g_ptr_array_add(image->entries, entry);
    return true;
}

static XGridModEntry *mod_find_entry(XGridModImage *image, const char *path)
{
    char *key = mod_key(path);
    XGridModEntry *entry = g_hash_table_lookup(image->map, key);
    g_free(key);
    return entry;
}

static XGridModEntry *mod_ensure_dir(XGridModImage *image, const char *path,
                                     bool *created, Error **errp);

static XGridModEntry *mod_ensure_dir_prefix(XGridModImage *image,
                                            const char *path, bool *created,
                                            Error **errp)
{
    if (path == NULL || path[0] == '\0') {
        return NULL;
    }

    GString *prefix = g_string_new(NULL);
    const char *p = path;
    while (*p != '\0') {
        const char *separator = strchr(p, '/');
        size_t segment_length =
            separator != NULL ? (size_t)(separator - p) : strlen(p);
        char *candidate =
            prefix->len == 0 ?
                g_strndup(p, segment_length) :
                g_strdup_printf("%s/%.*s", prefix->str, (int)segment_length, p);
        char *key = mod_key(candidate);
        XGridModEntry *entry = g_hash_table_lookup(image->map, key);
        g_free(key);

        if (entry != NULL) {
            g_free(candidate);
            if (!entry->is_dir) {
                g_string_free(prefix, TRUE);
                mod_image_error(errp, "xgridmods: '%s' is a file, not a folder",
                                path);
                return NULL;
            }
            g_string_assign(prefix, entry->path);
            if (separator == NULL) {
                g_string_free(prefix, TRUE);
                return entry;
            }
            g_string_append_c(prefix, '/');
        } else {
            XGridModEntry *added = g_new0(XGridModEntry, 1);
            added->path = g_strdup(candidate);
            added->is_dir = true;
            char *new_key = mod_key(candidate);
            g_hash_table_insert(image->map, new_key, added);
            g_ptr_array_add(image->entries, added);
            *created = true;
            g_free(candidate);
            g_string_assign(prefix, added->path);
            if (separator == NULL) {
                g_string_free(prefix, TRUE);
                return added;
            }
            g_string_append_c(prefix, '/');
        }
        p = separator + 1;
    }

    g_string_free(prefix, TRUE);
    return NULL;
}

static XGridModEntry *mod_ensure_dir(XGridModImage *image, const char *path,
                                     bool *created, Error **errp)
{
    return mod_ensure_dir_prefix(image, path, created, errp);
}

typedef struct ModWalk {
    XGridModImage *image;
    const uint8_t *table;
    size_t table_size;
    const char *parent_path;
    unsigned depth;
    int *budget;
    GHashTable *visited;
    Error **errp;
} ModWalk;

static bool mod_parse_directory(XGridModImage *image, uint32_t sector,
                                uint32_t size, const char *parent_path,
                                unsigned depth, int *budget,
                                GHashTable *visited, Error **errp);

static bool mod_walk_nodes(ModWalk *walk, uint32_t offset, unsigned node_depth)
{
    if (node_depth > XGRID_MOD_MAX_NODE_DEPTH || *walk->budget <= 0 ||
        offset > walk->table_size ||
        walk->table_size - offset < XGRID_MOD_DIRECTORY_HEADER) {
        mod_image_error(walk->errp, "xgridmods: the directory tree is invalid");
        return false;
    }
    (*walk->budget)--;

    const uint8_t *table = walk->table;
    uint16_t left = mod_rd16(table + offset);
    uint16_t right = mod_rd16(table + offset + 2);
    if (left == 0xFFFF) {
        uint32_t padded = (offset / XGRID_MOD_SECTOR + 1u) * XGRID_MOD_SECTOR;
        if (padded >= walk->table_size) {
            return true;
        }
        return mod_walk_nodes(walk, padded, node_depth + 1);
    }
    if (left != 0 &&
        !mod_walk_nodes(walk, (uint32_t)left * 4u, node_depth + 1)) {
        return false;
    }

    uint8_t name_length = table[offset + 13];
    if (name_length > 0) {
        if (name_length >
            walk->table_size - offset - XGRID_MOD_DIRECTORY_HEADER) {
            mod_image_error(walk->errp,
                            "xgridmods: a directory name is invalid");
            return false;
        }
        char name[512];
        if (!mod_decode_name(table + offset + XGRID_MOD_DIRECTORY_HEADER,
                             name_length, name, sizeof(name))) {
            mod_image_error(walk->errp,
                            "xgridmods: a directory name is invalid");
            return false;
        }

        char *path = walk->parent_path[0] == '\0' ?
                         g_strdup(name) :
                         g_strdup_printf("%s/%s", walk->parent_path, name);
        if (strlen(path) >= 4096) {
            g_free(path);
            mod_image_error(walk->errp,
                            "xgridmods: a directory path is too long");
            return false;
        }

        uint32_t start = mod_rd32(table + offset + 4);
        uint32_t size = mod_rd32(table + offset + 8);
        uint8_t attributes = table[offset + 12];
        if ((attributes & 0x10u) != 0) {
            if (!mod_insert_entry(walk->image, path, true, 0, NULL,
                                  walk->errp)) {
                g_free(path);
                return false;
            }
            if (!mod_parse_directory(walk->image, start, size, path,
                                     walk->depth + 1, walk->budget,
                                     walk->visited, walk->errp)) {
                g_free(path);
                return false;
            }
        } else {
            uint64_t offset_bytes = (uint64_t)start * XGRID_MOD_SECTOR;
            if (size > 0 && (offset_bytes > walk->image->base_size ||
                             size > walk->image->base_size - offset_bytes)) {
                mod_image_error(walk->errp,
                                "xgridmods: file '%s' is outside the image",
                                path);
                g_free(path);
                return false;
            }
            XGridModSource *source =
                mod_source_new(walk->image, XGRID_MOD_SOURCE_BASE);
            source->start_sector = start;
            if (!mod_insert_entry(walk->image, path, false, size, source,
                                  walk->errp)) {
                g_free(path);
                return false;
            }
        }
        g_free(path);
    }

    if (right != 0 && right != 0xFFFF &&
        !mod_walk_nodes(walk, (uint32_t)right * 4u, node_depth + 1)) {
        return false;
    }
    return true;
}

static bool mod_parse_directory(XGridModImage *image, uint32_t sector,
                                uint32_t size, const char *parent_path,
                                unsigned depth, int *budget,
                                GHashTable *visited, Error **errp)
{
    uint8_t *table = NULL;
    size_t table_size = 0;

    if (depth > XGRID_MOD_MAX_DEPTH || sector == 0) {
        mod_image_error(errp, "xgridmods: the directory tree is too deep");
        return false;
    }
    if (g_hash_table_contains(visited, GUINT_TO_POINTER(sector))) {
        mod_image_error(errp, "xgridmods: the directory tree has a loop");
        return false;
    }
    g_hash_table_add(visited, GUINT_TO_POINTER(sector));
    if (!mod_read_table(image, sector, size, &table, &table_size, errp)) {
        g_free(table);
        return false;
    }

    ModWalk walk = {
        .image = image,
        .table = table,
        .table_size = table_size,
        .parent_path = parent_path,
        .depth = depth,
        .budget = budget,
        .visited = visited,
        .errp = errp,
    };
    bool ok = mod_walk_nodes(&walk, 0, 0);
    g_free(table);
    return ok;
}

static bool mod_load_base_tree(XGridModImage *image, Error **errp)
{
    uint32_t root_sector;
    uint32_t root_size;
    int budget = XGRID_MOD_MAX_ENTRIES;
    GHashTable *visited = g_hash_table_new(g_direct_hash, g_direct_equal);

    bool ok = mod_read_descriptor(image, &root_sector, &root_size, errp) &&
              mod_parse_directory(image, root_sector, root_size, "", 0, &budget,
                                  visited, errp);
    g_hash_table_destroy(visited);
    return ok;
}

static bool mod_apply_file_op(XGridModImage *image, const XGridModFileOp *op,
                              bool *changed, Error **errp)
{
    if (op->kind == XGRID_MOD_DIR_ADD) {
        XGridModEntry *existing = mod_find_entry(image, op->disc_path);
        if (existing != NULL) {
            if (!existing->is_dir) {
                fprintf(stderr,
                        "xgrid-mods: folder '%s' conflicts with a disc file, "
                        "skipped\n",
                        op->disc_path);
            }
            return true;
        }
        XGridModEntry *dir =
            mod_ensure_dir(image, op->disc_path, changed, errp);
        if (dir == NULL) {
            if (errp != NULL && *errp != NULL) {
                error_free(*errp);
                *errp = NULL;
            }
            fprintf(stderr,
                    "xgrid-mods: folder '%s' conflicts with a disc entry, "
                    "skipped\n",
                    op->disc_path);
            return true;
        }
        return true;
    }

    GStatBuf st;
    if (op->host_path == NULL ||
        g_file_test(op->host_path, G_FILE_TEST_IS_SYMLINK) ||
        g_stat(op->host_path, &st) != 0 || !S_ISREG(st.st_mode) ||
        st.st_size < 0 || (uint64_t)st.st_size > UINT32_MAX) {
        fprintf(stderr, "xgrid-mods: cannot use overlay file '%s'\n",
                op->disc_path);
        return true;
    }

    XGridModSource *source = mod_source_new(image, XGRID_MOD_SOURCE_HOST);
    source->path = g_strdup(op->host_path);
    source->length = (size_t)st.st_size;

    XGridModEntry *existing = mod_find_entry(image, op->disc_path);
    if (existing != NULL) {
        if (existing->is_dir) {
            fprintf(
                stderr,
                "xgrid-mods: file '%s' conflicts with a disc folder, skipped\n",
                op->disc_path);
            return true;
        }
        existing->source = source;
        existing->size = (uint32_t)st.st_size;
        *changed = true;
        return true;
    }

    const char *slash = strrchr(op->disc_path, '/');
    char *parent_path =
        slash != NULL ?
            g_strndup(op->disc_path, (size_t)(slash - op->disc_path)) :
            g_strdup("");
    const char *name = slash != NULL ? slash + 1 : op->disc_path;
    XGridModEntry *parent = NULL;
    if (parent_path[0] != '\0') {
        parent = mod_ensure_dir(image, parent_path, changed, errp);
        if (parent == NULL) {
            if (errp != NULL && *errp != NULL) {
                error_free(*errp);
                *errp = NULL;
            }
            fprintf(stderr,
                    "xgrid-mods: file '%s' conflicts with a disc entry, "
                    "skipped\n",
                    op->disc_path);
            g_free(parent_path);
            return true;
        }
    }

    char *path = parent != NULL ? g_strdup_printf("%s/%s", parent->path, name) :
                                  g_strdup(name);
    bool inserted = mod_insert_entry(image, path, false, (uint32_t)st.st_size,
                                     source, errp);
    g_free(path);
    g_free(parent_path);
    if (inserted) {
        *changed = true;
    }
    return inserted;
}

static int mod_source_read(XGridModImage *image, XGridModSource *source,
                           uint64_t offset, uint8_t *out, uint32_t length)
{
    switch (source->kind) {
    case XGRID_MOD_SOURCE_BASE: {
        uint64_t base_offset =
            (uint64_t)source->start_sector * XGRID_MOD_SECTOR + offset;
        if (base_offset < offset || base_offset > image->base_size ||
            length > image->base_size - base_offset ||
            !image->base_read(image->base_opaque, base_offset, out, length)) {
            return -EIO;
        }
        return 0;
    }
    case XGRID_MOD_SOURCE_HOST:
        g_mutex_lock(&image->lock);
        if (source->file == NULL) {
            source->file = g_fopen(source->path, "rb");
        }
        bool ok = false;
        if (source->file != NULL &&
            fseeko(source->file, (off_t)offset, SEEK_SET) == 0) {
            ok = fread(out, 1, length, source->file) == length;
        }
        g_mutex_unlock(&image->lock);
        return ok ? 0 : -EIO;
    case XGRID_MOD_SOURCE_MEMORY:
        if (offset > source->length || length > source->length - offset) {
            return -EIO;
        }
        memcpy(out, source->data + (size_t)offset, length);
        return 0;
    default:
        return -EIO;
    }
}

static int mod_image_read_file(void *opaque, void *source, uint64_t offset,
                               uint8_t *out, uint32_t length)
{
    return mod_source_read(opaque, source, offset, out, length);
}

static bool mod_entry_ensure_memory(XGridModImage *image, XGridModEntry *entry)
{
    if (entry->source != NULL &&
        entry->source->kind == XGRID_MOD_SOURCE_MEMORY) {
        return true;
    }
    if (entry->size > XGRID_MOD_MAX_XBE) {
        fprintf(stderr,
                "xgrid-mods: '%s' is larger than the 64 MiB executable limit\n",
                entry->path);
        return false;
    }

    size_t size = entry->size;
    uint8_t *data = g_try_malloc(size > 0 ? size : 1);
    if (data == NULL) {
        return false;
    }
    if (size > 0) {
        if (mod_source_read(image, entry->source, 0, data, (uint32_t)size) !=
            0) {
            g_free(data);
            fprintf(stderr, "xgrid-mods: cannot read '%s' for patching\n",
                    entry->path);
            return false;
        }
    }

    if (entry->pristine == NULL) {
        entry->pristine = g_try_malloc(size > 0 ? size : 1);
        if (entry->pristine == NULL) {
            g_free(data);
            return false;
        }
        if (size > 0) {
            memcpy(entry->pristine, data, size);
        }
        entry->pristine_size = size;
    }

    XGridModSource *memory = mod_source_new(image, XGRID_MOD_SOURCE_MEMORY);
    memory->data = data;
    memory->length = size;
    entry->source = memory;
    return true;
}

static bool mod_apply_patch_op(XGridModImage *image, const XGridModPatchOp *op,
                               uint32_t title_id, uint32_t game_region,
                               bool *changed)
{
    if (op->kind == XGRID_MOD_PATCH_UPDATE_LINE) {
        /* [$u\...] sections patch the hard-disk title update instead. */
        return true;
    }

    XGridModEntry *entry = mod_find_entry(image, op->disc_path);
    if (entry == NULL || entry->is_dir) {
        fprintf(stderr, "xgrid-mods: %s: '%s' is not a file on the disc\n",
                op->label, op->disc_path);
        return true;
    }
    if (!mod_entry_ensure_memory(image, entry)) {
        return true;
    }

    XGridModSource *memory = entry->source;
    char why[256] = "";
    bool ok = false;
    const char *kind = "";
    switch (op->kind) {
    case XGRID_MOD_PATCH_IPS:
        kind = "IPS";
        ok = xgrid_mods_apply_ips(op->ips, op->ips_len, memory->data,
                                  entry->size, why, sizeof(why));
        break;
    case XGRID_MOD_PATCH_JMP: {
        kind = "JMP";
        uint8_t *patched = NULL;
        size_t patched_len = 0;
        ok = xgrid_mods_apply_jmp(op->jmp_path, memory->data, entry->size,
                                  entry->pristine, entry->pristine_size,
                                  title_id, game_region, &patched, &patched_len,
                                  why, sizeof(why));
        if (ok) {
            if (patched_len > UINT32_MAX) {
                ok = false;
                snprintf(why, sizeof(why), "patched executable is too large");
                g_free(patched);
            } else {
                g_free(memory->data);
                memory->data = patched;
                memory->length = patched_len;
                entry->size = (uint32_t)patched_len;
            }
        }
        break;
    }
    case XGRID_MOD_PATCH_LINE:
        kind = "line";
        ok = xgrid_mods_apply_line(op, memory->data, entry->size, why,
                                   sizeof(why));
        break;
    default:
        return true;
    }

    if (!ok) {
        fprintf(stderr, "xgrid-mods: %s: %s patch on '%s' skipped: %s\n",
                op->label, kind, op->disc_path, why);
        return true;
    }
    *changed = true;
    return true;
}

static bool mod_tree_ensure_dir(XGridXdvdfsTree *tree, GHashTable *nodes,
                                const char *path, XGridXdvdfsNode **out,
                                Error **errp)
{
    if (path[0] == '\0') {
        *out = xgrid_xdvdfs_tree_root(tree);
        return true;
    }

    char *key = mod_key(path);
    XGridXdvdfsNode *node = g_hash_table_lookup(nodes, key);
    g_free(key);
    if (node != NULL) {
        *out = node;
        return true;
    }

    const char *slash = strrchr(path, '/');
    char *parent_path =
        slash != NULL ? g_strndup(path, (size_t)(slash - path)) : g_strdup("");
    const char *name = slash != NULL ? slash + 1 : path;
    XGridXdvdfsNode *parent = NULL;

    if (!mod_tree_ensure_dir(tree, nodes, parent_path, &parent, errp)) {
        g_free(parent_path);
        return false;
    }
    g_free(parent_path);

    node = xgrid_xdvdfs_tree_add(tree, parent, name, true, 0, NULL, errp);
    if (node == NULL) {
        return false;
    }
    g_hash_table_insert(nodes, mod_key(path), node);
    *out = node;
    return true;
}

static bool mod_build_tree(XGridModImage *image, Error **errp)
{
    XGridXdvdfsTree *tree = xgrid_xdvdfs_tree_new("xgridmods");
    GHashTable *nodes =
        g_hash_table_new_full(g_str_hash, g_str_equal, g_free, NULL);

    for (guint i = 0; i < image->entries->len; i++) {
        XGridModEntry *entry = g_ptr_array_index(image->entries, i);
        if (!entry->is_dir) {
            continue;
        }
        XGridXdvdfsNode *node;
        if (!mod_tree_ensure_dir(tree, nodes, entry->path, &node, errp)) {
            g_hash_table_destroy(nodes);
            xgrid_xdvdfs_tree_free(tree);
            return false;
        }
    }

    for (guint i = 0; i < image->entries->len; i++) {
        XGridModEntry *entry = g_ptr_array_index(image->entries, i);
        if (entry->is_dir) {
            continue;
        }
        const char *slash = strrchr(entry->path, '/');
        char *parent_path =
            slash != NULL ?
                g_strndup(entry->path, (size_t)(slash - entry->path)) :
                g_strdup("");
        const char *name = slash != NULL ? slash + 1 : entry->path;
        XGridXdvdfsNode *parent = NULL;
        bool ok = mod_tree_ensure_dir(tree, nodes, parent_path, &parent, errp);
        g_free(parent_path);
        if (!ok) {
            g_hash_table_destroy(nodes);
            xgrid_xdvdfs_tree_free(tree);
            return false;
        }
        if (xgrid_xdvdfs_tree_add(tree, parent, name, false, entry->size,
                                  entry->source, errp) == NULL) {
            g_hash_table_destroy(nodes);
            xgrid_xdvdfs_tree_free(tree);
            return false;
        }
    }

    g_hash_table_destroy(nodes);
    if (!xgrid_xdvdfs_tree_build(tree, errp)) {
        xgrid_xdvdfs_tree_free(tree);
        return false;
    }
    image->tree = tree;
    image->size = xgrid_xdvdfs_tree_size(tree);
    return true;
}

bool xgrid_mod_image_open(XGridModBaseReadFn base_read, void *base_opaque,
                          uint64_t base_size, const char *mods_root,
                          XGridModImage **out, Error **errp)
{
    XGridModImage *image;
    XGridModsPlan *plan = NULL;
    XGridTrainerSelection *trainers = NULL;
    size_t trainer_count = 0;
    uint32_t title_id;
    uint32_t version;
    uint32_t game_region;
    bool changed = false;
    const char *root = mods_root;

    if (out == NULL) {
        return false;
    }
    *out = NULL;
    if (root == NULL) {
        root = getenv("XGRID_MODS_DIR");
    }
    bool root_has_entries = false;
    if (base_read != NULL && root != NULL && root[0] != '\0' &&
        !g_file_test(root, G_FILE_TEST_IS_SYMLINK)) {
        GStatBuf root_st;
        if (g_stat(root, &root_st) == 0 && S_ISDIR(root_st.st_mode)) {
            GDir *root_dir = g_dir_open(root, 0, NULL);
            if (root_dir != NULL) {
                const char *root_entry;
                while ((root_entry = g_dir_read_name(root_dir)) != NULL) {
                    if (strcmp(root_entry, ".") != 0 &&
                        strcmp(root_entry, "..") != 0) {
                        root_has_entries = true;
                        break;
                    }
                }
                g_dir_close(root_dir);
            }
        }
    }
    trainers = xgrid_trainer_selections_load(getenv("XGRID_TRAINERS_FILE"),
                                             &trainer_count);
    if (base_read == NULL || (!root_has_entries && trainer_count == 0)) {
        xgrid_trainer_selections_free(trainers, trainer_count);
        return true;
    }

    image = g_new0(XGridModImage, 1);
    image->base_read = base_read;
    image->base_opaque = base_opaque;
    image->base_size = base_size;
    image->entries = g_ptr_array_new_with_free_func(mod_entry_free);
    image->sources = g_ptr_array_new_with_free_func(mod_source_free);
    image->map = g_hash_table_new_full(g_str_hash, g_str_equal, g_free, NULL);
    g_mutex_init(&image->lock);

    if (!mod_probe_default_xbe(image, &title_id, &version, &game_region,
                               errp) ||
        !xgrid_mods_plan_build(root_has_entries ? root : NULL, title_id,
                               version, game_region, &plan)) {
        xgrid_mods_plan_free(plan);
        xgrid_trainer_selections_free(trainers, trainer_count);
        mod_image_free(image);
        return false;
    }

    bool have_disc_patch = false;
    for (size_t i = 0; i < xgrid_mods_plan_patch_count(plan); i++) {
        const XGridModPatchOp *op = xgrid_mods_plan_patch(plan, i);
        if (op != NULL && op->kind != XGRID_MOD_PATCH_UPDATE_LINE) {
            have_disc_patch = true;
            break;
        }
    }
    if (xgrid_mods_plan_file_count(plan) == 0 && !have_disc_patch &&
        trainer_count == 0) {
        xgrid_mods_plan_free(plan);
        xgrid_trainer_selections_free(trainers, trainer_count);
        mod_image_free(image);
        return true;
    }

    if (!mod_load_base_tree(image, errp)) {
        xgrid_mods_plan_free(plan);
        xgrid_trainer_selections_free(trainers, trainer_count);
        mod_image_free(image);
        return false;
    }

    for (size_t i = 0; i < xgrid_mods_plan_file_count(plan); i++) {
        const XGridModFileOp *op = xgrid_mods_plan_file(plan, i);
        if (!mod_apply_file_op(image, op, &changed, errp)) {
            xgrid_mods_plan_free(plan);
            xgrid_trainer_selections_free(trainers, trainer_count);
            mod_image_free(image);
            return false;
        }
    }

    for (size_t i = 0; i < xgrid_mods_plan_patch_count(plan); i++) {
        const XGridModPatchOp *op = xgrid_mods_plan_patch(plan, i);
        if (!mod_apply_patch_op(image, op, title_id, game_region, &changed)) {
            xgrid_mods_plan_free(plan);
            xgrid_trainer_selections_free(trainers, trainer_count);
            mod_image_free(image);
            return false;
        }
    }
    xgrid_mods_plan_free(plan);

    if (trainer_count > 0) {
        XGridModEntry *entry = mod_find_entry(image, "default.xbe");
        if (entry == NULL || entry->is_dir) {
            fprintf(stderr,
                    "xgrid-trainers: default.xbe is missing on the disc; "
                    "trainers skipped\n");
        } else if (!mod_entry_ensure_memory(image, entry)) {
            fprintf(stderr, "xgrid-trainers: cannot read default.xbe; trainers "
                            "skipped\n");
        } else {
            uint8_t *xbe = entry->source->data;
            size_t xbe_len = entry->source->length;
            size_t injected = 0;
            char why[256] = "";
            if (!xgrid_trainers_inject_xbe(&xbe, &xbe_len, title_id, trainers,
                                           trainer_count, &injected, why,
                                           sizeof(why))) {
                fprintf(stderr, "xgrid-trainers: %s\n",
                        why[0] != '\0' ? why : "trainer injection failed");
            } else if (injected > 0) {
                entry->source->data = xbe;
                entry->source->length = xbe_len;
                entry->size = (uint32_t)xbe_len;
                changed = true;
            }
        }
    }
    xgrid_trainer_selections_free(trainers, trainer_count);

    if (!changed) {
        mod_image_free(image);
        return true;
    }

    if (!mod_build_tree(image, errp)) {
        mod_image_free(image);
        return false;
    }
    fprintf(stderr,
            "xgrid-mods: applied mods for title 0x%08X (%" PRIu64
            " bytes volume)\n",
            title_id, image->size);
    *out = image;
    return true;
}

void xgrid_mod_image_close(XGridModImage *image)
{
    mod_image_free(image);
}

int xgrid_mod_image_read(XGridModImage *image, uint64_t offset, void *buffer,
                         size_t bytes)
{
    if (image == NULL || image->tree == NULL ||
        (buffer == NULL && bytes != 0)) {
        return -EINVAL;
    }
    if (offset > image->size || bytes > image->size - offset) {
        return -EINVAL;
    }
    return xgrid_xdvdfs_tree_read(image->tree, offset, buffer, bytes,
                                  mod_image_read_file, image);
}

uint64_t xgrid_mod_image_size(const XGridModImage *image)
{
    return image != NULL ? image->size : 0;
}
