/*
 * XGrid synthesized XDVDFS volume builder.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The layout follows the XISO convention used by the file-tree ZArchive
 * synthesizer: the descriptor sits at sector 32, the root table at sector 264,
 * entries are DWORD aligned and never cross a sector, padding is 0xFF, the
 * left/right links form a balanced search tree and directory sizes are sector
 * rounded.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/bswap.h"
#include "xgrid-xdvdfs-image.h"

#define XGRID_XDVDFS_SECTOR 2048u
#define XGRID_XDVDFS_ROOT_SECTOR 264u
#define XGRID_XDVDFS_DESCRIPTOR_SECTOR 32u
#define XGRID_XDVDFS_MAX_TABLE 0x3FFFCu /* u16 child offsets in DWORDs */
#define XGRID_XDVDFS_MAX_NAME 42u
#define XGRID_XDVDFS_MAX_DEPTH 64u
#define XGRID_XDVDFS_MAGIC "MICROSOFT*XBOX*MEDIA"

typedef struct XGridXdvdfsExtent {
    uint64_t offset;
    uint64_t length;
    const uint8_t *memory;
    XGridXdvdfsNode *file;
} XGridXdvdfsExtent;

struct XGridXdvdfsNode {
    char *name;
    bool is_dir;
    uint32_t file_size;
    void *source;
    uint32_t entry_offset;
    uint32_t data_sector;
    uint32_t table_bytes;
    uint32_t table_sectors;
    uint8_t *table;
    XGridXdvdfsNode **children;
    uint32_t child_count;
    uint32_t child_capacity;
    XGridXdvdfsNode *bst_left;
    XGridXdvdfsNode *bst_right;
};

struct XGridXdvdfsTree {
    const char *prefix;
    XGridXdvdfsNode root;
    uint8_t *descriptor;
    XGridXdvdfsExtent *extents;
    uint32_t extent_count;
    uint64_t size;
    bool built;
};

static const char *xdvdfs_prefix(const XGridXdvdfsTree *tree)
{
    return tree->prefix != NULL ? tree->prefix : "xdvdfs";
}

static uint32_t xdvdfs_sectors(uint64_t bytes)
{
    return (uint32_t)((bytes + XGRID_XDVDFS_SECTOR - 1) / XGRID_XDVDFS_SECTOR);
}

static uint32_t xdvdfs_align4(uint32_t value)
{
    return (value + 3u) & ~3u;
}

static int xdvdfs_name_compare(const void *left, const void *right)
{
    const XGridXdvdfsNode *a = *(XGridXdvdfsNode *const *)left;
    const XGridXdvdfsNode *b = *(XGridXdvdfsNode *const *)right;
    const unsigned char *pa = (const unsigned char *)a->name;
    const unsigned char *pb = (const unsigned char *)b->name;

    while (*pa != '\0' && *pb != '\0') {
        int ca = g_ascii_tolower(*pa);
        int cb = g_ascii_tolower(*pb);
        if (ca != cb) {
            return ca - cb;
        }
        pa++;
        pb++;
    }

    return (int)*pa - (int)*pb;
}

static bool xdvdfs_name_valid(const char *name)
{
    size_t length = strlen(name);

    if (length == 0 || length > XGRID_XDVDFS_MAX_NAME) {
        return false;
    }

    for (size_t i = 0; i < length; i++) {
        unsigned char c = (unsigned char)name[i];
        if (c < 0x20 || c == '/' || c == '\\' || c == ':') {
            return false;
        }
    }

    return true;
}

XGridXdvdfsTree *xgrid_xdvdfs_tree_new(const char *prefix)
{
    XGridXdvdfsTree *tree = g_new0(XGridXdvdfsTree, 1);

    tree->prefix = prefix;
    tree->root.is_dir = true;
    return tree;
}

static void xdvdfs_node_free(XGridXdvdfsNode *node)
{
    for (uint32_t i = 0; i < node->child_count; i++) {
        xdvdfs_node_free(node->children[i]);
    }
    g_free(node->children);
    g_free(node->table);
    g_free(node->name);
}

void xgrid_xdvdfs_tree_free(XGridXdvdfsTree *tree)
{
    if (tree == NULL) {
        return;
    }

    g_free(tree->extents);
    g_free(tree->descriptor);
    xdvdfs_node_free(&tree->root);
    g_free(tree);
}

XGridXdvdfsNode *xgrid_xdvdfs_tree_root(XGridXdvdfsTree *tree)
{
    return tree != NULL ? &tree->root : NULL;
}

XGridXdvdfsNode *xgrid_xdvdfs_tree_add(XGridXdvdfsTree *tree,
                                       XGridXdvdfsNode *parent,
                                       const char *name, bool is_dir,
                                       uint32_t file_size, void *source,
                                       Error **errp)
{
    XGridXdvdfsNode *node;

    if (tree == NULL || parent == NULL || name == NULL || !parent->is_dir ||
        tree->built) {
        error_setg(errp, "%s: invalid directory entry", xdvdfs_prefix(tree));
        return NULL;
    }

    if (!xdvdfs_name_valid(name)) {
        if (strlen(name) > XGRID_XDVDFS_MAX_NAME) {
            error_setg(errp,
                       "%s: '%s' exceeds the 42-character XDVDFS name limit",
                       xdvdfs_prefix(tree), name);
        } else {
            error_setg(errp, "%s: '%s' is not a valid XDVDFS name",
                       xdvdfs_prefix(tree), name);
        }
        return NULL;
    }

    if (parent->child_count == parent->child_capacity) {
        uint32_t capacity =
            parent->child_capacity == 0 ? 8 : parent->child_capacity * 2;
        XGridXdvdfsNode **children =
            g_try_renew(XGridXdvdfsNode *, parent->children, capacity);
        if (children == NULL) {
            error_setg(errp, "%s: the file tree is too large",
                       xdvdfs_prefix(tree));
            return NULL;
        }
        parent->children = children;
        parent->child_capacity = capacity;
    }

    node = g_try_new0(XGridXdvdfsNode, 1);
    if (node == NULL) {
        error_setg(errp, "%s: the file tree is too large", xdvdfs_prefix(tree));
        return NULL;
    }
    size_t name_length = strlen(name) + 1;
    node->name = g_try_malloc(name_length);
    if (node->name == NULL) {
        g_free(node);
        error_setg(errp, "%s: the file tree is too large", xdvdfs_prefix(tree));
        return NULL;
    }
    memcpy(node->name, name, name_length);
    node->is_dir = is_dir;
    node->file_size = is_dir ? 0 : file_size;
    node->source = source;
    parent->children[parent->child_count++] = node;
    return node;
}

static XGridXdvdfsNode *xdvdfs_build_bst(XGridXdvdfsNode **children, int low,
                                         int high)
{
    if (low >= high) {
        return NULL;
    }

    int middle = low + ((high - low) / 2);
    XGridXdvdfsNode *root = children[middle];
    root->bst_left = xdvdfs_build_bst(children, low, middle);
    root->bst_right = xdvdfs_build_bst(children, middle + 1, high);
    return root;
}

/*
 * Assigns entry offsets in tree order so the root entry is at offset 0 and
 * every child link is a nonzero dword offset. An entry never crosses a sector
 * boundary: the next entry starts at the next sector instead.
 */
static bool xdvdfs_assign_offsets(XGridXdvdfsTree *tree,
                                  XGridXdvdfsNode **children, int low, int high,
                                  uint32_t *offset, Error **errp)
{
    if (low >= high) {
        return true;
    }

    int middle = low + ((high - low) / 2);
    XGridXdvdfsNode *child = children[middle];
    uint32_t entry_size = xdvdfs_align4(14u + (uint32_t)strlen(child->name));

    if ((*offset % XGRID_XDVDFS_SECTOR) + entry_size > XGRID_XDVDFS_SECTOR) {
        *offset = (*offset + XGRID_XDVDFS_SECTOR - 1) / XGRID_XDVDFS_SECTOR *
                  XGRID_XDVDFS_SECTOR;
    }
    child->entry_offset = *offset;
    *offset += entry_size;
    if (*offset > XGRID_XDVDFS_MAX_TABLE) {
        error_setg(errp,
                   "%s: directory table exceeds the XDVDFS offset "
                   "limit",
                   xdvdfs_prefix(tree));
        return false;
    }

    return xdvdfs_assign_offsets(tree, children, low, middle, offset, errp) &&
           xdvdfs_assign_offsets(tree, children, middle + 1, high, offset,
                                 errp);
}

static bool xdvdfs_layout(XGridXdvdfsTree *tree, XGridXdvdfsNode *dir,
                          unsigned depth, Error **errp)
{
    uint32_t offset = 0;

    if (depth > XGRID_XDVDFS_MAX_DEPTH) {
        error_setg(errp, "%s: directory tree is too deep", xdvdfs_prefix(tree));
        return false;
    }

    if (dir->child_count == 0) {
        dir->table_bytes = 0;
        dir->table_sectors = 1;
        dir->table = g_try_malloc0(XGRID_XDVDFS_SECTOR);
        if (dir->table == NULL) {
            error_setg(errp, "%s: the file tree is too large",
                       xdvdfs_prefix(tree));
            return false;
        }
        return true;
    }

    qsort(dir->children, dir->child_count, sizeof(XGridXdvdfsNode *),
          xdvdfs_name_compare);
    for (uint32_t i = 1; i < dir->child_count; i++) {
        if (g_ascii_strcasecmp(dir->children[i - 1]->name,
                               dir->children[i]->name) == 0) {
            error_setg(errp, "%s: duplicate name '%s' in one directory",
                       xdvdfs_prefix(tree), dir->children[i]->name);
            return false;
        }
    }

    if (!xdvdfs_assign_offsets(tree, dir->children, 0, (int)dir->child_count,
                               &offset, errp)) {
        return false;
    }

    dir->table_bytes = offset;
    dir->table_sectors = MAX(1u, xdvdfs_sectors(offset));
    dir->table = g_try_malloc((size_t)dir->table_sectors * XGRID_XDVDFS_SECTOR);
    if (dir->table == NULL) {
        error_setg(errp, "%s: the file tree is too large", xdvdfs_prefix(tree));
        return false;
    }
    memset(dir->table, 0xFF, (size_t)dir->table_sectors * XGRID_XDVDFS_SECTOR);

    for (uint32_t i = 0; i < dir->child_count; i++) {
        if (dir->children[i]->is_dir &&
            !xdvdfs_layout(tree, dir->children[i], depth + 1, errp)) {
            return false;
        }
    }

    (void)xdvdfs_build_bst(dir->children, 0, (int)dir->child_count);

    for (uint32_t i = 0; i < dir->child_count; i++) {
        XGridXdvdfsNode *child = dir->children[i];
        uint8_t *entry = dir->table + child->entry_offset;
        uint16_t left = child->bst_left != NULL ?
                            (uint16_t)(child->bst_left->entry_offset / 4) :
                            0;
        uint16_t right = child->bst_right != NULL ?
                             (uint16_t)(child->bst_right->entry_offset / 4) :
                             0;
        uint32_t size = child->is_dir ?
                            child->table_sectors * XGRID_XDVDFS_SECTOR :
                            child->file_size;
        size_t name_length = strlen(child->name);

        stw_le_p(entry, left);
        stw_le_p(entry + 2, right);
        stl_le_p(entry + 4, 0); /* start sector, assigned after placement */
        stl_le_p(entry + 8, size);
        entry[12] = child->is_dir ? 0x10 : 0x20;
        entry[13] = (uint8_t)name_length;
        memcpy(entry + 14, child->name, name_length);
    }

    return true;
}

static bool xdvdfs_assign(XGridXdvdfsTree *tree, XGridXdvdfsNode *dir,
                          uint64_t *next, Error **errp)
{
    for (uint32_t i = 0; i < dir->child_count; i++) {
        XGridXdvdfsNode *child = dir->children[i];
        uint64_t sectors;

        if (child->is_dir) {
            child->data_sector = (uint32_t)*next;
            sectors = child->table_sectors;
            if (*next > UINT32_MAX || sectors > UINT32_MAX - *next) {
                error_setg(errp,
                           "%s: synthesized image exceeds the XDVDFS "
                           "sector range",
                           xdvdfs_prefix(tree));
                return false;
            }
            *next += sectors;
            if (!xdvdfs_assign(tree, child, next, errp)) {
                return false;
            }
        } else if (child->file_size > 0) {
            child->data_sector = (uint32_t)*next;
            sectors = xdvdfs_sectors(child->file_size);
            if (*next > UINT32_MAX || sectors > UINT32_MAX - *next) {
                error_setg(errp,
                           "%s: synthesized image exceeds the XDVDFS "
                           "sector range",
                           xdvdfs_prefix(tree));
                return false;
            }
            *next += sectors;
        } else {
            child->data_sector = 0;
        }
    }

    return true;
}

static void xdvdfs_fill_sectors(XGridXdvdfsNode *dir)
{
    for (uint32_t i = 0; i < dir->child_count; i++) {
        XGridXdvdfsNode *child = dir->children[i];
        stl_le_p(dir->table + child->entry_offset + 4, child->data_sector);
        if (child->is_dir) {
            xdvdfs_fill_sectors(child);
        }
    }
}

static uint32_t xdvdfs_count_extents(const XGridXdvdfsNode *node)
{
    uint32_t count = 1; /* the directory table */

    for (uint32_t i = 0; i < node->child_count; i++) {
        const XGridXdvdfsNode *child = node->children[i];
        if (child->is_dir) {
            count += xdvdfs_count_extents(child);
        } else if (child->file_size > 0) {
            count++;
        }
    }
    return count;
}

static bool xdvdfs_collect_extents(XGridXdvdfsNode *node,
                                   XGridXdvdfsExtent **cursor,
                                   XGridXdvdfsExtent *end)
{
    XGridXdvdfsExtent *extent;

    if (*cursor >= end) {
        return false;
    }

    extent = (*cursor)++;
    extent->offset = (uint64_t)node->data_sector * XGRID_XDVDFS_SECTOR;
    extent->length = (uint64_t)node->table_sectors * XGRID_XDVDFS_SECTOR;
    extent->memory = node->table;
    extent->file = NULL;

    for (uint32_t i = 0; i < node->child_count; i++) {
        XGridXdvdfsNode *child = node->children[i];
        if (child->is_dir) {
            if (!xdvdfs_collect_extents(child, cursor, end)) {
                return false;
            }
        } else if (child->file_size > 0) {
            if (*cursor >= end) {
                return false;
            }
            extent = (*cursor)++;
            extent->offset = (uint64_t)child->data_sector * XGRID_XDVDFS_SECTOR;
            extent->length = (uint64_t)xdvdfs_sectors(child->file_size) *
                             XGRID_XDVDFS_SECTOR;
            extent->memory = NULL;
            extent->file = child;
        }
    }

    return true;
}

static int xdvdfs_extent_compare(const void *left, const void *right)
{
    const XGridXdvdfsExtent *a = left;
    const XGridXdvdfsExtent *b = right;

    if (a->offset < b->offset) {
        return -1;
    }
    if (a->offset > b->offset) {
        return 1;
    }
    return 0;
}

bool xgrid_xdvdfs_tree_build(XGridXdvdfsTree *tree, Error **errp)
{
    XGridXdvdfsNode *root;
    uint64_t next;
    XGridXdvdfsExtent *cursor;
    uint32_t dir_extents;

    if (tree == NULL || tree->built) {
        error_setg(errp, "%s: invalid volume state", xdvdfs_prefix(tree));
        return false;
    }

    root = &tree->root;
    if (!xdvdfs_layout(tree, root, 0, errp)) {
        return false;
    }

    root->data_sector = XGRID_XDVDFS_ROOT_SECTOR;
    next = (uint64_t)XGRID_XDVDFS_ROOT_SECTOR + root->table_sectors;
    if (!xdvdfs_assign(tree, root, &next, errp)) {
        return false;
    }

    xdvdfs_fill_sectors(root);

    tree->descriptor = g_try_malloc0(XGRID_XDVDFS_SECTOR);
    if (tree->descriptor == NULL) {
        error_setg(errp, "%s: the file tree is too large", xdvdfs_prefix(tree));
        return false;
    }
    memcpy(tree->descriptor, XGRID_XDVDFS_MAGIC, strlen(XGRID_XDVDFS_MAGIC));
    stl_le_p(tree->descriptor + 0x14, XGRID_XDVDFS_ROOT_SECTOR);
    stl_le_p(tree->descriptor + 0x18, root->table_bytes);
    stq_le_p(tree->descriptor + 0x1C, 0); /* deterministic 1601 FILETIME */
    memcpy(tree->descriptor + 0x7EC, XGRID_XDVDFS_MAGIC,
           strlen(XGRID_XDVDFS_MAGIC));

    /* The descriptor plus every directory table plus every non-empty file. */
    dir_extents = xdvdfs_count_extents(root);
    tree->extent_count = 1 + dir_extents;
    tree->extents = g_try_new0(XGridXdvdfsExtent, tree->extent_count);
    if (tree->extents == NULL) {
        error_setg(errp, "%s: the file tree is too large", xdvdfs_prefix(tree));
        return false;
    }

    tree->extents[0].offset =
        (uint64_t)XGRID_XDVDFS_DESCRIPTOR_SECTOR * XGRID_XDVDFS_SECTOR;
    tree->extents[0].length = XGRID_XDVDFS_SECTOR;
    tree->extents[0].memory = tree->descriptor;

    cursor = &tree->extents[1];
    if (!xdvdfs_collect_extents(root, &cursor,
                                &tree->extents[tree->extent_count])) {
        error_setg(errp,
                   "%s: the file tree changed while laying out the "
                   "synthesized image",
                   xdvdfs_prefix(tree));
        return false;
    }
    qsort(tree->extents, tree->extent_count, sizeof(XGridXdvdfsExtent),
          xdvdfs_extent_compare);

    for (uint32_t i = 1; i < tree->extent_count; i++) {
        const XGridXdvdfsExtent *previous = &tree->extents[i - 1];
        if (tree->extents[i].offset < previous->offset + previous->length) {
            error_setg(errp, "%s: synthesized extents overlap",
                       xdvdfs_prefix(tree));
            return false;
        }
    }

    tree->size = next * XGRID_XDVDFS_SECTOR;
    tree->built = true;
    return true;
}

uint64_t xgrid_xdvdfs_tree_size(const XGridXdvdfsTree *tree)
{
    return tree != NULL && tree->built ? tree->size : 0;
}

int xgrid_xdvdfs_tree_read(XGridXdvdfsTree *tree, uint64_t offset, void *buffer,
                           size_t bytes, XGridXdvdfsReadFileFn read_file,
                           void *opaque)
{
    uint8_t *out = buffer;
    uint64_t done = 0;

    if (tree == NULL || !tree->built || (buffer == NULL && bytes != 0) ||
        read_file == NULL) {
        return -EINVAL;
    }
    if (offset > tree->size || bytes > tree->size - offset) {
        return -EINVAL;
    }

    while (done < bytes) {
        uint64_t position = offset + done;
        uint32_t low = 0;
        uint32_t high = tree->extent_count;
        const XGridXdvdfsExtent *extent;

        while (low < high) {
            uint32_t middle = low + ((high - low) / 2);
            if (tree->extents[middle].offset <= position) {
                low = middle + 1;
            } else {
                high = middle;
            }
        }

        if (low == 0 || position >= tree->extents[low - 1].offset +
                                        tree->extents[low - 1].length) {
            uint64_t end = low < tree->extent_count ?
                               tree->extents[low].offset :
                               tree->size;
            uint64_t length = MIN(bytes - done, end - position);
            if (length == 0) {
                return -EIO;
            }
            memset(out + done, 0, length);
            done += length;
            continue;
        }

        extent = &tree->extents[low - 1];
        uint64_t within = position - extent->offset;
        uint64_t length = MIN(bytes - done, extent->length - within);
        if (extent->memory != NULL) {
            memcpy(out + done, extent->memory + within, length);
        } else {
            XGridXdvdfsNode *file = extent->file;
            uint64_t available =
                within < file->file_size ? file->file_size - within : 0;
            uint64_t copy = MIN(length, available);
            uint64_t copied = 0;

            while (copied < copy) {
                uint64_t chunk = MIN(copy - copied, 1024u * 1024u);
                int ret = read_file(opaque, file->source, within + copied,
                                    out + done + copied, (uint32_t)chunk);
                if (ret < 0) {
                    return ret;
                }
                copied += chunk;
            }
            if (copy < length) {
                memset(out + done + copy, 0, length - copy);
            }
        }
        done += length;
    }

    return 0;
}
