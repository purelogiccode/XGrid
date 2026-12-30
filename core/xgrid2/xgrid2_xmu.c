/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - memory units.
 *
 * xbased's kernel exposes memory units as host folders (native/kernel/io.c),
 * so Core2 keeps each attached card as an 8 MiB FATX image and mirrors it
 * into a slot folder for the guest. Attaching extracts the image; detaching
 * and stopping the core rebuild the image from the folder. The FATX layout
 * matches src/XGrid.XboxFs/FatxFileSystem.cs and MemoryCardWriter.cs.
 */
#include "xgrid2_xmu.h"
#include "xgrid2_layout.h"
#include "xgrid-core/abi/xgrid-core.h"

#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <time.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <direct.h>
#include <windows.h>
#define XMU_MKDIR(path) _mkdir(path)
#define XMU_RMDIR(path) _rmdir(path)
#else
#include <unistd.h>
#define XMU_MKDIR(path) mkdir(path, 0755)
#define XMU_RMDIR(path) rmdir(path)
#endif

#define XMU_FATX_SUPERBLOCK 4096u
#define XMU_FATX_ENTRY 64u
#define XMU_FATX_MAX_NAME 42u
#define XMU_FATX_ATTRIBUTE_DIRECTORY 0x10u
#define XMU_FATX_DIRECTORY_END 0xFFu
#define XMU_FATX_DELETED 0xE5u
#define XMU_FATX_FAT_ALIGNMENT 4096u
#define XMU_FATX_WIDE_THRESHOLD 0xFFF0u
#define XMU_FATX_MAX_CLUSTER_SECTORS 256u
#define XMU_FATX_MAX_FILE_SIZE 2000000000u
#define XMU_MAX_DEPTH 32

static void xmu_error_set(char *error, size_t error_size, const char *format, ...)
{
    if (error == NULL || error_size == 0) {
        return;
    }
    va_list ap;
    va_start(ap, format);
    vsnprintf(error, error_size, format, ap);
    va_end(ap);
}

/* ------------------------------------------------------------------ names */

static unsigned char xmu_upper(unsigned char c)
{
    if (c >= 'a' && c <= 'z') {
        return (unsigned char)(c - 32);
    }
    if (c >= 0xE0 && c <= 0xFE && c != 0xF7) {
        return (unsigned char)(c - 32);
    }
    return c;
}

/* Matches xbased's native/kernel/host_name.h: names the console's FATX takes
 * that a host can't hold are written as =XX, so both sides find them. */
static bool xmu_dos_device(const char *name)
{
    static const char *const devices[] = {"CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"};
    const size_t len = strcspn(name, ".");
    for (size_t i = 0; i < sizeof(devices) / sizeof(devices[0]); i++) {
        if (len == strlen(devices[i]) && strncasecmp(name, devices[i], len) == 0) {
            return true;
        }
    }
    if (len == 4 && (strncasecmp(name, "COM", 3) == 0 || strncasecmp(name, "LPT", 3) == 0) &&
        name[3] >= '0' && name[3] <= '9') {
        return true;
    }
    return false;
}

static void xmu_name_to_host(const char *guest, char *host, size_t cap)
{
    const size_t n = strlen(guest);
    if (strcmp(guest, ".") == 0 || strcmp(guest, "..") == 0) {
        snprintf(host, cap, "%s", guest);
        return;
    }
    size_t keep = n;
    while (keep > 0 && (guest[keep - 1] == ' ' || guest[keep - 1] == '.')) {
        keep--;
    }
    const bool device = xmu_dos_device(guest);
    size_t out = 0;
    for (size_t i = 0; i < n && out + 4 < cap; i++) {
        const unsigned char c = (unsigned char)guest[i];
        if (c == '=' || c >= 0x80 || i >= keep || (i == 0 && device)) {
            out += (size_t)snprintf(host + out, cap - out, "=%02X", c);
        } else {
            host[out++] = (char)c;
        }
    }
    host[out] = '\0';
}

static int xmu_hex_digit(char c)
{
    if (c >= '0' && c <= '9') {
        return c - '0';
    }
    if (c >= 'A' && c <= 'F') {
        return c - 'A' + 10;
    }
    if (c >= 'a' && c <= 'f') {
        return c - 'a' + 10;
    }
    return -1;
}

static void xmu_name_from_host(const char *host, char *guest, size_t cap)
{
    size_t out = 0;
    for (size_t i = 0; host[i] != '\0' && out + 1 < cap; i++) {
        const int hi = host[i] == '=' ? xmu_hex_digit(host[i + 1]) : -1;
        const int lo = hi >= 0 ? xmu_hex_digit(host[i + 2]) : -1;
        if (hi >= 0 && lo >= 0) {
            guest[out++] = (char)((hi << 4) | lo);
            i += 2;
        } else {
            guest[out++] = host[i];
        }
    }
    guest[out] = '\0';
}

static bool xmu_name_same(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0') {
        if (xmu_upper((unsigned char)*a) != xmu_upper((unsigned char)*b)) {
            return false;
        }
        a++;
        b++;
    }
    return *a == '\0' && *b == '\0';
}

/* -------------------------------------------------------------- FATX image */

typedef struct XmuFatxGeometry {
    uint64_t size;
    uint32_t sectors;
    uint32_t cluster_sectors;
    uint32_t cluster_bytes;
    uint32_t fat_entries;
    uint32_t fat_bytes;
    bool wide;
    uint32_t data_start_sector;
    uint32_t max_cluster;
    uint32_t root_cluster;
} XmuFatxGeometry;

static uint16_t xmu_le16(const uint8_t *p)
{
    return (uint16_t)((uint16_t)p[0] | (uint16_t)p[1] << 8);
}

static uint32_t xmu_le32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 | (uint32_t)p[2] << 16 |
           (uint32_t)p[3] << 24;
}

static void xmu_put_le16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)(value & 0xFFu);
    p[1] = (uint8_t)(value >> 8);
}

static void xmu_put_le32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)(value & 0xFFu);
    p[1] = (uint8_t)((value >> 8) & 0xFFu);
    p[2] = (uint8_t)((value >> 16) & 0xFFu);
    p[3] = (uint8_t)((value >> 24) & 0xFFu);
}

static uint32_t xmu_fatx_end_marker(const XmuFatxGeometry *g)
{
    return g->wide ? 0xFFFFFFFFu : 0xFFFFu;
}

static bool xmu_fatx_end_value(const XmuFatxGeometry *g, uint32_t value)
{
    if (value == 0) {
        return true;
    }
    return g->wide ? value >= 0xFFFFFFF8u : value >= 0xFFF8u;
}

static bool xmu_fatx_parse(const uint8_t *image, uint64_t size,
                           XmuFatxGeometry *g, char *error, size_t error_size)
{
    memset(g, 0, sizeof(*g));
    if (size != XGRID2_XMU_IMAGE_BYTES) {
        xmu_error_set(error, error_size, "The memory-card image must be 8 MiB.");
        return false;
    }
    if (memcmp(image, "FATX", 4) != 0) {
        xmu_error_set(error, error_size, "That file is not a FATX memory unit.");
        return false;
    }
    const uint32_t cluster_sectors = xmu_le32(image + 8);
    const uint32_t root = xmu_le32(image + 12);
    if (cluster_sectors == 0 || cluster_sectors > XMU_FATX_MAX_CLUSTER_SECTORS) {
        xmu_error_set(error, error_size, "The FATX cluster size is invalid.");
        return false;
    }
    const uint64_t sectors64 = size / 512u;
    if (sectors64 <= 8u) {
        xmu_error_set(error, error_size, "The FATX volume is too small.");
        return false;
    }
    const uint32_t sectors = (uint32_t)sectors64;
    const uint64_t partition_bytes = (uint64_t)sectors * 512u;
    const uint64_t cluster_bytes = (uint64_t)cluster_sectors * 512u;
    const uint64_t fat_entries = partition_bytes / cluster_bytes + 1u;
    const bool wide = fat_entries >= XMU_FATX_WIDE_THRESHOLD;
    uint64_t fat_bytes = fat_entries * (wide ? 4u : 2u);
    if (fat_bytes % XMU_FATX_FAT_ALIGNMENT != 0) {
        fat_bytes += XMU_FATX_FAT_ALIGNMENT - (fat_bytes % XMU_FATX_FAT_ALIGNMENT);
    }
    const uint64_t fat_sectors = fat_bytes / 512u;
    if (fat_sectors == 0 || partition_bytes < fat_bytes + XMU_FATX_FAT_ALIGNMENT) {
        xmu_error_set(error, error_size, "The FATX file allocation table leaves the image.");
        return false;
    }
    const uint64_t data_start = 8u + fat_sectors;
    if (data_start >= sectors || data_start + cluster_sectors > sectors) {
        xmu_error_set(error, error_size, "The FATX data area is outside the image.");
        return false;
    }
    const uint64_t max_cluster = (partition_bytes - fat_bytes - XMU_FATX_FAT_ALIGNMENT) / cluster_bytes;
    if (max_cluster == 0 || max_cluster > 0x0FFFFFFFu) {
        xmu_error_set(error, error_size, "The FATX volume has an unsupported cluster count.");
        return false;
    }
    if (root != 1u) {
        xmu_error_set(error, error_size, "The FATX root cluster is invalid.");
        return false;
    }
    g->size = size;
    g->sectors = sectors;
    g->cluster_sectors = cluster_sectors;
    g->cluster_bytes = (uint32_t)cluster_bytes;
    g->fat_entries = (uint32_t)fat_entries;
    g->fat_bytes = (uint32_t)fat_bytes;
    g->wide = wide;
    g->data_start_sector = (uint32_t)data_start;
    g->max_cluster = (uint32_t)max_cluster;
    g->root_cluster = root;
    return true;
}

static bool xmu_fatx_cluster_offset(const XmuFatxGeometry *g, uint32_t cluster,
                                    uint64_t *offset)
{
    if (cluster == 0 || cluster > g->max_cluster) {
        return false;
    }
    const uint64_t value = (uint64_t)g->data_start_sector * 512u +
                           (uint64_t)(cluster - 1u) * g->cluster_bytes;
    if (value + g->cluster_bytes > g->size) {
        return false;
    }
    *offset = value;
    return true;
}

static bool xmu_fatx_fat_get(const uint8_t *image, const XmuFatxGeometry *g,
                             uint32_t cluster, uint32_t *value)
{
    const uint32_t entry_size = g->wide ? 4u : 2u;
    if (cluster >= g->fat_entries) {
        return false;
    }
    const uint64_t at = XMU_FATX_SUPERBLOCK + (uint64_t)cluster * entry_size;
    if (at + entry_size > XMU_FATX_SUPERBLOCK + g->fat_bytes ||
        at + entry_size > g->size) {
        return false;
    }
    *value = g->wide ? xmu_le32(image + at) : xmu_le16(image + at);
    return true;
}

static bool xmu_fatx_fat_set(uint8_t *image, const XmuFatxGeometry *g,
                             uint32_t cluster, uint32_t value)
{
    const uint32_t entry_size = g->wide ? 4u : 2u;
    if (cluster >= g->fat_entries) {
        return false;
    }
    const uint64_t at = XMU_FATX_SUPERBLOCK + (uint64_t)cluster * entry_size;
    if (at + entry_size > XMU_FATX_SUPERBLOCK + g->fat_bytes ||
        at + entry_size > g->size) {
        return false;
    }
    if (g->wide) {
        xmu_put_le32(image + at, value);
    } else {
        xmu_put_le16(image + at, (uint16_t)value);
    }
    return true;
}

static bool xmu_fatx_next(const uint8_t *image, const XmuFatxGeometry *g,
                          uint32_t cluster, uint32_t *next)
{
    uint32_t value = 0;
    if (!xmu_fatx_fat_get(image, g, cluster, &value)) {
        return false;
    }
    if (xmu_fatx_end_value(g, value)) {
        *next = 0;
        return true;
    }
    if (value > g->max_cluster) {
        return false;
    }
    *next = value;
    return true;
}

typedef bool (*XmuFatxEntryFn)(const char *name, uint8_t attributes,
                               uint32_t start, uint32_t size, void *opaque,
                               char *error, size_t error_size);

static bool xmu_fatx_for_each(const uint8_t *image, const XmuFatxGeometry *g,
                              uint32_t directory_cluster, XmuFatxEntryFn visit,
                              void *opaque, char *error, size_t error_size)
{
    uint32_t cluster = directory_cluster;
    uint32_t steps = 0;
    while (cluster != 0) {
        if (++steps > g->max_cluster) {
            xmu_error_set(error, error_size, "The FATX directory chain loops.");
            return false;
        }
        uint64_t offset = 0;
        if (!xmu_fatx_cluster_offset(g, cluster, &offset)) {
            xmu_error_set(error, error_size, "The FATX directory cluster is invalid.");
            return false;
        }
        for (uint32_t at = 0; at + XMU_FATX_ENTRY <= g->cluster_bytes; at += XMU_FATX_ENTRY) {
            const uint8_t *entry = image + offset + at;
            const uint8_t marker = entry[0];
            if (marker == XMU_FATX_DIRECTORY_END) {
                return true;
            }
            if (marker == 0 || marker == XMU_FATX_DELETED) {
                continue;
            }
            if (marker > XMU_FATX_MAX_NAME) {
                xmu_error_set(error, error_size, "A FATX directory entry is invalid.");
                return false;
            }
            char name[XMU_FATX_MAX_NAME + 1];
            for (uint32_t i = 0; i < marker; i++) {
                const uint8_t c = entry[2 + i];
                if (c == 0 || c == '/' || c == '\\') {
                    xmu_error_set(error, error_size, "A FATX entry name is invalid.");
                    return false;
                }
                name[i] = (char)c;
            }
            name[marker] = '\0';
            const uint8_t attributes = entry[1];
            const bool directory = (attributes & XMU_FATX_ATTRIBUTE_DIRECTORY) != 0;
            const uint32_t start = xmu_le32(entry + 44);
            const uint32_t size = xmu_le32(entry + 48);
            if (directory) {
                if (start == 0 || start > g->max_cluster) {
                    xmu_error_set(error, error_size, "A FATX folder has an invalid cluster.");
                    return false;
                }
            } else if (start > g->max_cluster || (size > 0 && start == 0)) {
                xmu_error_set(error, error_size, "A FATX file has an invalid cluster.");
                return false;
            }
            if (!visit(name, attributes, start, size, opaque, error, error_size)) {
                return false;
            }
        }
        if (!xmu_fatx_next(image, g, cluster, &cluster)) {
            xmu_error_set(error, error_size, "The FATX directory chain is invalid.");
            return false;
        }
    }
    return true;
}

static bool xmu_mkdir_single(const char *path, char *error, size_t error_size)
{
    if (XMU_MKDIR(path) == 0) {
        return true;
    }
    struct stat st;
    if (errno == EEXIST && stat(path, &st) == 0 && S_ISDIR(st.st_mode)) {
        return true;
    }
    xmu_error_set(error, error_size, "Could not create folder %s: %s", path, strerror(errno));
    return false;
}

static bool xmu_remove_tree(const char *path)
{
    struct stat st;
    if (stat(path, &st) != 0) {
        return errno == ENOENT;
    }
    if (!S_ISDIR(st.st_mode)) {
        return remove(path) == 0 || errno == ENOENT;
    }
    DIR *dir = opendir(path);
    if (dir == NULL) {
        return false;
    }
    bool ok = true;
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0) {
            continue;
        }
        char child[XGRID2_XMU_PATH_MAX * 2];
        const int written = snprintf(child, sizeof(child), "%s/%s", path, entry->d_name);
        if (written > 0 && (size_t)written < sizeof(child)) {
            ok = xmu_remove_tree(child) && ok;
        } else {
            ok = false;
        }
    }
    closedir(dir);
    if (XMU_RMDIR(path) != 0 && errno != ENOENT) {
        ok = false;
    }
    return ok;
}

/* Reads an 8 MiB image into a malloc'd buffer. */
static bool xmu_read_image(const char *path, uint8_t **image_out,
                           XmuFatxGeometry *g, char *error, size_t error_size)
{
    *image_out = NULL;
    struct stat st;
    if (stat(path, &st) != 0 || !S_ISREG(st.st_mode)) {
        xmu_error_set(error, error_size, "The memory-card image was not found: %s", path);
        return false;
    }
    if ((uint64_t)st.st_size != XGRID2_XMU_IMAGE_BYTES) {
        xmu_error_set(error, error_size, "The memory-card image must be 8 MiB: %s", path);
        return false;
    }
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        xmu_error_set(error, error_size, "The memory-card image cannot be read: %s", path);
        return false;
    }
    uint8_t *image = malloc(XGRID2_XMU_IMAGE_BYTES);
    if (image == NULL) {
        fclose(file);
        xmu_error_set(error, error_size, "Not enough memory to open the memory-card image.");
        return false;
    }
    const size_t got = fread(image, 1, XGRID2_XMU_IMAGE_BYTES, file);
    fclose(file);
    if (got != XGRID2_XMU_IMAGE_BYTES) {
        free(image);
        xmu_error_set(error, error_size, "The memory-card image is truncated: %s", path);
        return false;
    }
    if (!xmu_fatx_parse(image, XGRID2_XMU_IMAGE_BYTES, g, error, error_size)) {
        free(image);
        return false;
    }
    *image_out = image;
    return true;
}

static bool xmu_fatx_copy_file(const uint8_t *image, const XmuFatxGeometry *g,
                               uint32_t start, uint32_t size, FILE *out,
                               char *error, size_t error_size)
{
    if (size == 0) {
        return true;
    }
    const uint64_t capacity = (uint64_t)g->max_cluster * g->cluster_bytes;
    if (size > capacity) {
        xmu_error_set(error, error_size, "A FATX file is larger than its volume.");
        return false;
    }
    uint32_t cluster = start;
    uint32_t remaining = size;
    uint32_t steps = 0;
    while (remaining > 0) {
        if (cluster == 0 || cluster > g->max_cluster || ++steps > g->max_cluster) {
            xmu_error_set(error, error_size, "A FATX file's cluster chain is invalid.");
            return false;
        }
        uint64_t offset = 0;
        if (!xmu_fatx_cluster_offset(g, cluster, &offset)) {
            xmu_error_set(error, error_size, "A FATX file leaves the image.");
            return false;
        }
        const uint32_t take = remaining < g->cluster_bytes ? remaining : g->cluster_bytes;
        if (fwrite(image + offset, 1, take, out) != take) {
            xmu_error_set(error, error_size, "Could not write the memory-card file.");
            return false;
        }
        remaining -= take;
        if (remaining > 0 && !xmu_fatx_next(image, g, cluster, &cluster)) {
            xmu_error_set(error, error_size, "A FATX file's cluster chain is invalid.");
            return false;
        }
    }
    return true;
}

typedef struct XmuExtractVisit {
    const uint8_t *image;
    const XmuFatxGeometry *geometry;
    const char *host_dir;
    int depth;
    uint8_t *seen;
} XmuExtractVisit;

static bool xmu_extract_dir(const uint8_t *image, const XmuFatxGeometry *g,
                            uint32_t cluster, const char *host_dir, int depth,
                            uint8_t *seen, char *error, size_t error_size);

static bool xmu_extract_visit(const char *name, uint8_t attributes,
                              uint32_t start, uint32_t size, void *opaque,
                              char *error, size_t error_size)
{
    XmuExtractVisit *visit = opaque;
    char host_name[256];
    xmu_name_to_host(name, host_name, sizeof(host_name));
    if (host_name[0] == '\0' || strcmp(host_name, ".") == 0 ||
        strcmp(host_name, "..") == 0 || strchr(host_name, '/') != NULL ||
        strchr(host_name, '\\') != NULL) {
        xmu_error_set(error, error_size, "A FATX entry name cannot be used on the host.");
        return false;
    }
    char path[XGRID2_XMU_PATH_MAX];
    const int written = snprintf(path, sizeof(path), "%s/%s", visit->host_dir, host_name);
    if (written <= 0 || (size_t)written >= sizeof(path)) {
        xmu_error_set(error, error_size, "The memory-card folder path is too long.");
        return false;
    }
    if ((attributes & XMU_FATX_ATTRIBUTE_DIRECTORY) != 0) {
        if (visit->depth >= XMU_MAX_DEPTH) {
            xmu_error_set(error, error_size, "The FATX folder tree is too deep.");
            return false;
        }
        if (!xmu_mkdir_single(path, error, error_size)) {
            return false;
        }
        return xmu_extract_dir(visit->image, visit->geometry, start, path,
                               visit->depth + 1, visit->seen, error, error_size);
    }
    FILE *file = fopen(path, "wb");
    if (file == NULL) {
        xmu_error_set(error, error_size, "Could not create %s: %s", path, strerror(errno));
        return false;
    }
    const bool ok = xmu_fatx_copy_file(visit->image, visit->geometry, start, size,
                                       file, error, error_size);
    if (fclose(file) != 0 && ok) {
        xmu_error_set(error, error_size, "Could not write %s: %s", path, strerror(errno));
        return false;
    }
    if (!ok) {
        remove(path);
    }
    return ok;
}

static bool xmu_extract_dir(const uint8_t *image, const XmuFatxGeometry *g,
                            uint32_t cluster, const char *host_dir, int depth,
                            uint8_t *seen, char *error, size_t error_size)
{
    if (depth > XMU_MAX_DEPTH) {
        xmu_error_set(error, error_size, "The FATX folder tree is too deep.");
        return false;
    }
    if (cluster == 0 || cluster > g->max_cluster || seen[cluster]) {
        xmu_error_set(error, error_size, "The FATX folder chain loops or is invalid.");
        return false;
    }
    seen[cluster] = 1;
    XmuExtractVisit visit = {
        .image = image,
        .geometry = g,
        .host_dir = host_dir,
        .depth = depth,
        .seen = seen,
    };
    return xmu_fatx_for_each(image, g, cluster, xmu_extract_visit, &visit,
                             error, error_size);
}

/* ---------------------------------------------------------- write back tree */

typedef struct XmuNode {
    char name[XMU_FATX_MAX_NAME + 1];
    bool directory;
    uint32_t size;
    char *host_path;
    uint32_t start_cluster;
    struct XmuNode *kids;
    size_t count;
} XmuNode;

static void xmu_node_free(XmuNode *node)
{
    for (size_t i = 0; i < node->count; i++) {
        xmu_node_free(&node->kids[i]);
    }
    free(node->kids);
    free(node->host_path);
    node->kids = NULL;
    node->count = 0;
    node->host_path = NULL;
}

static int xmu_node_compare(const void *a, const void *b)
{
    const unsigned char *pa = (const unsigned char *)((const XmuNode *)a)->name;
    const unsigned char *pb = (const unsigned char *)((const XmuNode *)b)->name;
    for (;; pa++, pb++) {
        const unsigned char ua = xmu_upper(*pa);
        const unsigned char ub = xmu_upper(*pb);
        if (ua != ub) {
            return (int)ua - (int)ub;
        }
        if (*pa == '\0') {
            return 0;
        }
    }
}

static bool xmu_scan_dir(const char *host_dir, XmuNode *node, int depth,
                         char *error, size_t error_size)
{
    if (depth > XMU_MAX_DEPTH) {
        xmu_error_set(error, error_size, "The memory-card folder tree is too deep.");
        return false;
    }
    node->host_path = strdup(host_dir);
    if (node->host_path == NULL) {
        xmu_error_set(error, error_size, "Not enough memory to write the memory card.");
        return false;
    }
    DIR *dir = opendir(host_dir);
    if (dir == NULL) {
        xmu_error_set(error, error_size, "Could not read %s: %s", host_dir, strerror(errno));
        return false;
    }
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0) {
            continue;
        }
        char guest[XMU_FATX_MAX_NAME + 1];
        xmu_name_from_host(entry->d_name, guest, sizeof(guest));
        const size_t name_len = strlen(guest);
        if (name_len == 0 || name_len > XMU_FATX_MAX_NAME) {
            closedir(dir);
            xmu_error_set(error, error_size, "The memory card has a file name FATX cannot store.");
            return false;
        }
        bool valid = true;
        for (size_t i = 0; i < name_len; i++) {
            const unsigned char c = (unsigned char)guest[i];
            if (c < 0x20 || c == '/' || c == '\\') {
                valid = false;
                break;
            }
        }
        if (!valid || strcmp(guest, ".") == 0 || strcmp(guest, "..") == 0) {
            closedir(dir);
            xmu_error_set(error, error_size, "The memory card has a file name FATX cannot store.");
            return false;
        }
        for (size_t i = 0; i < node->count; i++) {
            if (xmu_name_same(node->kids[i].name, guest)) {
                closedir(dir);
                xmu_error_set(error, error_size,
                              "The memory card has two entries named %s.", guest);
                return false;
            }
        }
        char child[XGRID2_XMU_PATH_MAX];
        const int written = snprintf(child, sizeof(child), "%s/%s", host_dir, entry->d_name);
        if (written <= 0 || (size_t)written >= sizeof(child)) {
            closedir(dir);
            xmu_error_set(error, error_size, "The memory-card folder path is too long.");
            return false;
        }
        struct stat st;
        if (stat(child, &st) != 0) {
            closedir(dir);
            xmu_error_set(error, error_size, "Could not inspect %s: %s", child, strerror(errno));
            return false;
        }
        if (!S_ISDIR(st.st_mode) && !S_ISREG(st.st_mode)) {
            closedir(dir);
            xmu_error_set(error, error_size, "The memory card contains an unsupported file type.");
            return false;
        }
        if (S_ISREG(st.st_mode) &&
            (st.st_size < 0 || (uint64_t)st.st_size > XMU_FATX_MAX_FILE_SIZE)) {
            closedir(dir);
            xmu_error_set(error, error_size, "A file on the memory card is too large for FATX.");
            return false;
        }
        XmuNode *kids = realloc(node->kids, (node->count + 1) * sizeof(*kids));
        if (kids == NULL) {
            closedir(dir);
            xmu_error_set(error, error_size, "Not enough memory to write the memory card.");
            return false;
        }
        node->kids = kids;
        XmuNode *kid = &node->kids[node->count];
        memset(kid, 0, sizeof(*kid));
        memcpy(kid->name, guest, name_len + 1);
        kid->directory = S_ISDIR(st.st_mode);
        if (!kid->directory) {
            kid->size = (uint32_t)st.st_size;
            kid->host_path = strdup(child);
            if (kid->host_path == NULL) {
                closedir(dir);
                xmu_error_set(error, error_size, "Not enough memory to write the memory card.");
                return false;
            }
        }
        node->count++;
        if (kid->directory && !xmu_scan_dir(child, kid, depth + 1, error, error_size)) {
            closedir(dir);
            return false;
        }
    }
    closedir(dir);
    if (node->count > 1) {
        qsort(node->kids, node->count, sizeof(*node->kids), xmu_node_compare);
    }
    return true;
}

typedef struct XmuBuilder {
    uint8_t *image;
    const XmuFatxGeometry *geometry;
    uint32_t next_cluster;
    char *error;
    size_t error_size;
} XmuBuilder;

static bool xmu_builder_fail(XmuBuilder *b, const char *message)
{
    xmu_error_set(b->error, b->error_size, "%s", message);
    return false;
}

static uint32_t xmu_builder_alloc_cluster(XmuBuilder *b)
{
    for (uint32_t cluster = b->next_cluster; cluster <= b->geometry->max_cluster; cluster++) {
        uint32_t value = 0;
        if (!xmu_fatx_fat_get(b->image, b->geometry, cluster, &value)) {
            break;
        }
        if (value != 0) {
            continue;
        }
        uint64_t offset = 0;
        if (!xmu_fatx_cluster_offset(b->geometry, cluster, &offset)) {
            break;
        }
        b->next_cluster = cluster + 1u;
        if (!xmu_fatx_fat_set(b->image, b->geometry, cluster,
                              xmu_fatx_end_marker(b->geometry))) {
            break;
        }
        memset(b->image + offset, 0, b->geometry->cluster_bytes);
        return cluster;
    }
    xmu_builder_fail(b, "The memory card does not have enough free space.");
    return 0;
}

static bool xmu_builder_chain(XmuBuilder *b, uint32_t count, uint32_t first,
                              uint32_t *start_out)
{
    if (count == 0) {
        *start_out = 0;
        return true;
    }
    uint32_t previous = 0;
    uint32_t start = 0;
    for (uint32_t i = 0; i < count; i++) {
        uint32_t cluster;
        if (i == 0 && first != 0) {
            if (first == 0 || first > b->geometry->max_cluster) {
                return xmu_builder_fail(b, "The FATX root cluster is invalid.");
            }
            cluster = first;
            uint64_t offset = 0;
            if (!xmu_fatx_cluster_offset(b->geometry, cluster, &offset)) {
                return xmu_builder_fail(b, "The FATX root cluster is invalid.");
            }
            memset(b->image + offset, 0, b->geometry->cluster_bytes);
        } else {
            cluster = xmu_builder_alloc_cluster(b);
            if (cluster == 0) {
                return false;
            }
        }
        if (previous != 0 &&
            !xmu_fatx_fat_set(b->image, b->geometry, previous, cluster)) {
            return xmu_builder_fail(b, "The FATX file allocation table is invalid.");
        }
        if (!xmu_fatx_fat_set(b->image, b->geometry, cluster,
                              xmu_fatx_end_marker(b->geometry))) {
            return xmu_builder_fail(b, "The FATX file allocation table is invalid.");
        }
        if (i == 0) {
            start = cluster;
        }
        previous = cluster;
    }
    *start_out = start;
    return true;
}

static bool xmu_builder_nth_cluster(const XmuBuilder *b, uint32_t start, uint32_t index,
                                    uint32_t *cluster_out)
{
    uint32_t cluster = start;
    for (uint32_t i = 0; i < index; i++) {
        if (!xmu_fatx_next(b->image, b->geometry, cluster, &cluster) || cluster == 0) {
            return false;
        }
    }
    if (cluster == 0 || cluster > b->geometry->max_cluster) {
        return false;
    }
    *cluster_out = cluster;
    return true;
}

static uint8_t *xmu_builder_entry(XmuBuilder *b, uint32_t dir_start, size_t slot)
{
    const uint64_t linear = (uint64_t)slot * XMU_FATX_ENTRY;
    const uint32_t cluster_index = (uint32_t)(linear / b->geometry->cluster_bytes);
    const uint32_t within = (uint32_t)(linear % b->geometry->cluster_bytes);
    uint32_t cluster = 0;
    if (!xmu_builder_nth_cluster(b, dir_start, cluster_index, &cluster)) {
        return NULL;
    }
    uint64_t offset = 0;
    if (!xmu_fatx_cluster_offset(b->geometry, cluster, &offset) ||
        within + XMU_FATX_ENTRY > b->geometry->cluster_bytes) {
        return NULL;
    }
    return b->image + offset + within;
}

static void xmu_builder_entry_fields(uint8_t *entry, const XmuNode *node,
                                     uint32_t start, uint32_t size)
{
    memset(entry, 0, XMU_FATX_ENTRY);
    const size_t name_len = strlen(node->name);
    entry[0] = (uint8_t)name_len;
    entry[1] = (uint8_t)(node->directory ? XMU_FATX_ATTRIBUTE_DIRECTORY : 0u);
    memcpy(entry + 2, node->name, name_len);
    xmu_put_le32(entry + 44, start);
    xmu_put_le32(entry + 48, size);

    const time_t now = time(NULL);
    const struct tm *tm_now = localtime(&now);
    int year = 1980;
    int month = 1;
    int day = 1;
    int hour = 0;
    int minute = 0;
    int second = 0;
    if (tm_now != NULL) {
        year = tm_now->tm_year + 1900;
        if (year < 1980) {
            year = 1980;
        } else if (year > 2107) {
            year = 2107;
        }
        month = tm_now->tm_mon + 1;
        day = tm_now->tm_mday;
        hour = tm_now->tm_hour;
        minute = tm_now->tm_min;
        second = tm_now->tm_sec;
    }
    const uint16_t date = (uint16_t)(((year - 1980) << 9) | (month << 5) | day);
    const uint16_t time_value = (uint16_t)((hour << 11) | (minute << 5) | (second / 2));
    xmu_put_le16(entry + 52, time_value);
    xmu_put_le16(entry + 54, date);
    xmu_put_le16(entry + 56, date);
    xmu_put_le16(entry + 58, time_value);
    xmu_put_le16(entry + 60, date);
}

static bool xmu_builder_write_file(XmuBuilder *b, const XmuNode *node)
{
    FILE *file = fopen(node->host_path, "rb");
    if (file == NULL) {
        xmu_error_set(b->error, b->error_size, "Could not read %s: %s",
                      node->host_path, strerror(errno));
        return false;
    }
    uint32_t cluster = node->start_cluster;
    uint32_t remaining = node->size;
    uint32_t steps = 0;
    bool ok = true;
    while (remaining > 0) {
        if (cluster == 0 || cluster > b->geometry->max_cluster ||
            ++steps > b->geometry->max_cluster) {
            xmu_error_set(b->error, b->error_size, "The FATX file chain is invalid.");
            ok = false;
            break;
        }
        uint64_t offset = 0;
        if (!xmu_fatx_cluster_offset(b->geometry, cluster, &offset)) {
            xmu_error_set(b->error, b->error_size, "The FATX file leaves the image.");
            ok = false;
            break;
        }
        const uint32_t wanted = remaining < b->geometry->cluster_bytes
                                    ? remaining
                                    : b->geometry->cluster_bytes;
        if (fread(b->image + offset, 1, wanted, file) != wanted) {
            xmu_error_set(b->error, b->error_size,
                          "The file %s changed while the memory card was written.",
                          node->host_path);
            ok = false;
            break;
        }
        if (wanted < b->geometry->cluster_bytes) {
            memset(b->image + offset + wanted, 0, b->geometry->cluster_bytes - wanted);
        }
        remaining -= wanted;
        if (remaining > 0 && !xmu_fatx_next(b->image, b->geometry, cluster, &cluster)) {
            xmu_error_set(b->error, b->error_size, "The FATX file chain is invalid.");
            ok = false;
            break;
        }
    }
    fclose(file);
    return ok;
}

static uint32_t xmu_dir_clusters_for_count(const XmuFatxGeometry *g, size_t count)
{
    const uint64_t bytes = ((uint64_t)count + 1u) * XMU_FATX_ENTRY;
    uint64_t clusters = (bytes + g->cluster_bytes - 1u) / g->cluster_bytes;
    if (clusters == 0) {
        clusters = 1;
    }
    return clusters > UINT32_MAX ? 0 : (uint32_t)clusters;
}

static bool xmu_builder_write_dir(XmuBuilder *b, XmuNode *node)
{
    for (size_t i = 0; i < node->count; i++) {
        XmuNode *kid = &node->kids[i];
        if (kid->directory) {
            const uint32_t clusters = xmu_dir_clusters_for_count(b->geometry, kid->count);
            if (clusters == 0 || !xmu_builder_chain(b, clusters, 0, &kid->start_cluster)) {
                return false;
            }
            if (!xmu_builder_write_dir(b, kid)) {
                return false;
            }
        } else {
            const uint64_t needed = kid->size == 0
                                        ? 0
                                        : (kid->size + b->geometry->cluster_bytes - 1u) /
                                              b->geometry->cluster_bytes;
            if (needed > b->geometry->max_cluster ||
                !xmu_builder_chain(b, (uint32_t)needed, 0, &kid->start_cluster)) {
                if (needed > b->geometry->max_cluster) {
                    xmu_builder_fail(b, "The memory card does not have enough free space.");
                }
                return false;
            }
            if (kid->size > 0 && !xmu_builder_write_file(b, kid)) {
                return false;
            }
        }
    }
    for (size_t i = 0; i < node->count; i++) {
        const XmuNode *kid = &node->kids[i];
        uint8_t *entry = xmu_builder_entry(b, node->start_cluster, i);
        if (entry == NULL) {
            return xmu_builder_fail(b, "The FATX folder table is invalid.");
        }
        xmu_builder_entry_fields(entry, kid, kid->start_cluster,
                                 kid->directory ? 0u : kid->size);
    }
    uint8_t *end = xmu_builder_entry(b, node->start_cluster, node->count);
    if (end == NULL) {
        return xmu_builder_fail(b, "The FATX folder table is invalid.");
    }
    end[0] = XMU_FATX_DIRECTORY_END;
    return true;
}

/* Builds a fresh 8 MiB image from the folder. The superblock template's
 * fixed fields (magic, id, cluster size, root) are kept; bytes 16..4095
 * come from the original image or the slot's raw metadata when valid. */
static bool xmu_build_image(const char *folder, const uint8_t *superblock,
                            const XmuFatxGeometry *geometry, uint8_t **image_out,
                            char *error, size_t error_size)
{
    *image_out = NULL;
    XmuNode root;
    memset(&root, 0, sizeof(root));
    root.directory = true;
    if (!xmu_scan_dir(folder, &root, 0, error, error_size)) {
        xmu_node_free(&root);
        return false;
    }
    uint8_t *image = calloc(1, XGRID2_XMU_IMAGE_BYTES);
    if (image == NULL) {
        xmu_node_free(&root);
        xmu_error_set(error, error_size, "Not enough memory to write the memory card.");
        return false;
    }
    memcpy(image, superblock, XMU_FATX_SUPERBLOCK);
    XmuBuilder builder = {
        .image = image,
        .geometry = geometry,
        .next_cluster = 2,
        .error = error,
        .error_size = error_size,
    };
    if (!xmu_fatx_fat_set(image, geometry, 0, geometry->wide ? 0xFFFFFFF8u : 0xFFF8u) ||
        !xmu_fatx_fat_set(image, geometry, 1, xmu_fatx_end_marker(geometry))) {
        xmu_node_free(&root);
        free(image);
        xmu_error_set(error, error_size, "The FATX file allocation table is invalid.");
        return false;
    }
    const uint32_t root_clusters = xmu_dir_clusters_for_count(geometry, root.count);
    if (root_clusters == 0 ||
        !xmu_builder_chain(&builder, root_clusters, geometry->root_cluster,
                           &root.start_cluster)) {
        xmu_node_free(&root);
        free(image);
        if (root_clusters == 0) {
            xmu_error_set(error, error_size, "The memory card has too many entries.");
        }
        return false;
    }
    if (!xmu_builder_write_dir(&builder, &root)) {
        xmu_node_free(&root);
        free(image);
        return false;
    }
    xmu_node_free(&root);
    *image_out = image;
    return true;
}

static bool xmu_replace_file(const char *temporary, const char *destination,
                             char *error, size_t error_size)
{
#ifdef _WIN32
    if (!MoveFileExA(temporary, destination,
                     MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        remove(temporary);
        xmu_error_set(error, error_size,
                      "Could not replace %s: Windows error %lu.", destination,
                      (unsigned long)GetLastError());
        return false;
#else
    if (rename(temporary, destination) != 0) {
        remove(temporary);
        xmu_error_set(error, error_size, "Could not replace %s: %s.", destination,
                      strerror(errno));
        return false;
#endif
    }
    return true;
}

static bool xmu_write_image_file(const char *image_path, const uint8_t *image,
                                 char *error, size_t error_size)
{
    char temporary[XGRID2_XMU_PATH_MAX + 64];
    const int written = snprintf(temporary, sizeof(temporary), "%s.xgrid-mu.tmp", image_path);
    if (written <= 0 || (size_t)written >= sizeof(temporary)) {
        xmu_error_set(error, error_size, "The memory-card image path is too long.");
        return false;
    }
    FILE *file = fopen(temporary, "wb");
    if (file == NULL) {
        xmu_error_set(error, error_size, "Could not write %s: %s", temporary, strerror(errno));
        return false;
    }
    bool ok = fwrite(image, 1, XGRID2_XMU_IMAGE_BYTES, file) == XGRID2_XMU_IMAGE_BYTES;
    if (ok && fflush(file) != 0) {
        ok = false;
    }
    if (fclose(file) != 0) {
        ok = false;
    }
    if (!ok) {
        remove(temporary);
        xmu_error_set(error, error_size, "Could not write the memory-card image %s.", image_path);
        return false;
    }
    return xmu_replace_file(temporary, image_path, error, error_size);
}

/* Writes folder back to image_path, preserving the image's geometry and
 * superblock metadata (or the slot's raw metadata if it changed). */
static bool xmu_writeback(const char *image_path, const char *folder,
                          const char *raw_path, char *error, size_t error_size)
{
    uint8_t *original = NULL;
    XmuFatxGeometry geometry;
    if (!xmu_read_image(image_path, &original, &geometry, error, error_size)) {
        return false;
    }
    uint8_t superblock[XMU_FATX_SUPERBLOCK];
    memcpy(superblock, original, sizeof(superblock));
    free(original);

    FILE *raw = fopen(raw_path, "rb");
    if (raw != NULL) {
        uint8_t raw_superblock[XMU_FATX_SUPERBLOCK];
        const size_t got = fread(raw_superblock, 1, sizeof(raw_superblock), raw);
        fclose(raw);
        if (got == sizeof(raw_superblock) &&
            memcmp(raw_superblock, "FATX", 4) == 0 &&
            xmu_le32(raw_superblock + 8) == geometry.cluster_sectors &&
            xmu_le32(raw_superblock + 12) == geometry.root_cluster) {
            memcpy(superblock + 16, raw_superblock + 16, sizeof(superblock) - 16);
        }
    }

    uint8_t *image = NULL;
    if (!xmu_build_image(folder, superblock, &geometry, &image, error, error_size)) {
        return false;
    }
    /* Validate the image before replacing the original. */
    XmuFatxGeometry check;
    if (!xmu_fatx_parse(image, XGRID2_XMU_IMAGE_BYTES, &check, error, error_size)) {
        free(image);
        return false;
    }
    const bool ok = xmu_write_image_file(image_path, image, error, error_size);
    free(image);
    return ok;
}

/* --------------------------------------------------------------- slot mgmt */

typedef struct XmuSlot {
    bool attached;
    char image_path[XGRID2_XMU_PATH_MAX];
    char folder[XGRID2_XMU_PATH_MAX];
    char raw_path[XGRID2_XMU_PATH_MAX];
} XmuSlot;

typedef struct XmuState {
    pthread_mutex_t lock;
    pthread_cond_t cv;
    bool initialized;
    bool shutting_down;
    char root[XGRID2_XMU_PATH_MAX];
    XmuSlot slots[XGRID2_XMU_SLOT_COUNT];
    int status;
    char error[1024];
    int request_kind;               /* 0 none, 1 attach, 2 detach */
    int request_slot;
    char request_path[XGRID2_XMU_PATH_MAX];
    bool worker_busy;
    Xgrid2XmuHooks hooks;
} XmuState;

static XmuState g_xmu = {
    .lock = PTHREAD_MUTEX_INITIALIZER,
    .cv = PTHREAD_COND_INITIALIZER,
    .status = XGRID_XMU_IDLE,
};

static bool xmu_slot_valid(int player, int slot)
{
    return player >= 0 && player < XGRID2_XMU_PLAYERS &&
           slot >= 0 && slot < XGRID2_XMU_SLOTS;
}

static int xmu_slot_index(int player, int slot)
{
    return player * XGRID2_XMU_SLOTS + slot;
}

static void xmu_slot_paths(const char *root, int index, char *folder, size_t folder_size,
                           char *raw, size_t raw_size, char *error, size_t error_size)
{
    int written = snprintf(folder, folder_size, "%s/slot%d", root, index);
    if (written <= 0 || (size_t)written >= folder_size) {
        xmu_error_set(error, error_size, "The memory-card working folder path is too long.");
        return;
    }
    written = snprintf(raw, raw_size, "%s/slot%d.raw", root, index);
    if (written <= 0 || (size_t)written >= raw_size) {
        xmu_error_set(error, error_size, "The memory-card working folder path is too long.");
    }
}

static bool xmu_paths_same(const char *a, const char *b)
{
    return xmu_name_same(a, b);
}

static void xmu_set_error_locked(const char *message)
{
    snprintf(g_xmu.error, sizeof(g_xmu.error), "%s", message != NULL ? message : "");
}

static Xgrid2XmuHooks xmu_hooks_snapshot(void)
{
    pthread_mutex_lock(&g_xmu.lock);
    const Xgrid2XmuHooks hooks = g_xmu.hooks;
    pthread_mutex_unlock(&g_xmu.lock);
    return hooks;
}

static int xmu_attach_operation(int index, const char *image_path,
                                char *error, size_t error_size)
{
    char root[XGRID2_XMU_PATH_MAX];
    pthread_mutex_lock(&g_xmu.lock);
    if (!g_xmu.initialized) {
        pthread_mutex_unlock(&g_xmu.lock);
        xmu_error_set(error, error_size, "Memory units are not initialized.");
        return -1;
    }
    XmuSlot *slot = &g_xmu.slots[index];
    if (slot->attached) {
        if (strcmp(slot->image_path, image_path) == 0) {
            pthread_mutex_unlock(&g_xmu.lock);
            return 0;
        }
        pthread_mutex_unlock(&g_xmu.lock);
        xmu_error_set(error, error_size,
                      "Eject the current memory card before attaching another one.");
        return -1;
    }
    for (int i = 0; i < XGRID2_XMU_SLOT_COUNT; i++) {
        if (i != index && g_xmu.slots[i].attached &&
            xmu_paths_same(g_xmu.slots[i].image_path, image_path)) {
            const int player = i / XGRID2_XMU_SLOTS;
            const int sub_slot = i % XGRID2_XMU_SLOTS;
            pthread_mutex_unlock(&g_xmu.lock);
            xmu_error_set(error, error_size,
                          "That memory card is already attached to Player %d slot %c.",
                          player + 1, 'A' + sub_slot);
            return -1;
        }
    }
    snprintf(root, sizeof(root), "%s", g_xmu.root);
    pthread_mutex_unlock(&g_xmu.lock);

    if (strlen(image_path) >= XGRID2_XMU_PATH_MAX - 64) {
        xmu_error_set(error, error_size, "The memory-card image path is too long.");
        return -1;
    }
    FILE *writable = fopen(image_path, "r+b");
    if (writable == NULL) {
        xmu_error_set(error, error_size,
                      "The memory-card image is missing or not writable.");
        return -1;
    }
    fclose(writable);

    uint8_t *image = NULL;
    XmuFatxGeometry geometry;
    if (!xmu_read_image(image_path, &image, &geometry, error, error_size)) {
        return -1;
    }
    char folder[XGRID2_XMU_PATH_MAX];
    char raw_path[XGRID2_XMU_PATH_MAX];
    folder[0] = '\0';
    raw_path[0] = '\0';
    xmu_slot_paths(root, index, folder, sizeof(folder), raw_path, sizeof(raw_path),
                   error, error_size);
    if (folder[0] == '\0') {
        free(image);
        return -1;
    }
    if (!xmu_remove_tree(folder) || !xmu_mkdir_single(folder, error, error_size)) {
        free(image);
        xmu_error_set(error, error_size, "Could not clear the memory-card working folder.");
        return -1;
    }
    uint8_t *seen = calloc(geometry.max_cluster + 1u, 1);
    if (seen == NULL) {
        free(image);
        xmu_remove_tree(folder);
        xmu_error_set(error, error_size, "Not enough memory to open the memory card.");
        return -1;
    }
    const bool extracted = xmu_extract_dir(image, &geometry, geometry.root_cluster,
                                           folder, 0, seen, error, error_size);
    free(seen);
    if (!extracted) {
        free(image);
        xmu_remove_tree(folder);
        return -1;
    }
    FILE *raw = fopen(raw_path, "wb");
    bool raw_ok = raw != NULL;
    if (raw_ok && fwrite(image, 1, XMU_FATX_SUPERBLOCK, raw) != XMU_FATX_SUPERBLOCK) {
        raw_ok = false;
    }
    if (raw != NULL && fclose(raw) != 0) {
        raw_ok = false;
    }
    free(image);
    if (!raw_ok) {
        remove(raw_path);
        xmu_remove_tree(folder);
        xmu_error_set(error, error_size, "Could not prepare the memory-card metadata.");
        return -1;
    }
    const Xgrid2XmuHooks hooks = xmu_hooks_snapshot();
    if (hooks.attach != NULL) {
        hooks.attach(index, folder, image_path);
    }
    pthread_mutex_lock(&g_xmu.lock);
    slot = &g_xmu.slots[index];
    slot->attached = true;
    snprintf(slot->image_path, sizeof(slot->image_path), "%s", image_path);
    snprintf(slot->folder, sizeof(slot->folder), "%s", folder);
    snprintf(slot->raw_path, sizeof(slot->raw_path), "%s", raw_path);
    pthread_mutex_unlock(&g_xmu.lock);
    return 0;
}

static int xmu_detach_operation(int index, char *error, size_t error_size)
{
    char image_path[XGRID2_XMU_PATH_MAX];
    char folder[XGRID2_XMU_PATH_MAX];
    char raw_path[XGRID2_XMU_PATH_MAX];
    bool attached = false;
    pthread_mutex_lock(&g_xmu.lock);
    if (!g_xmu.initialized) {
        pthread_mutex_unlock(&g_xmu.lock);
        xmu_error_set(error, error_size, "Memory units are not initialized.");
        return -1;
    }
    XmuSlot *slot = &g_xmu.slots[index];
    attached = slot->attached;
    if (attached) {
        snprintf(image_path, sizeof(image_path), "%s", slot->image_path);
        snprintf(folder, sizeof(folder), "%s", slot->folder);
        snprintf(raw_path, sizeof(raw_path), "%s", slot->raw_path);
    }
    pthread_mutex_unlock(&g_xmu.lock);
    if (!attached) {
        const Xgrid2XmuHooks hooks = xmu_hooks_snapshot();
        if (hooks.detach != NULL) {
            hooks.detach(index);
        }
        return 0;
    }
    if (!xmu_writeback(image_path, folder, raw_path, error, error_size)) {
        return -1;
    }
    const Xgrid2XmuHooks hooks = xmu_hooks_snapshot();
    if (hooks.detach != NULL) {
        hooks.detach(index);
    }
    remove(raw_path);
    xmu_remove_tree(folder);
    pthread_mutex_lock(&g_xmu.lock);
    slot = &g_xmu.slots[index];
    slot->attached = false;
    slot->image_path[0] = '\0';
    slot->folder[0] = '\0';
    slot->raw_path[0] = '\0';
    pthread_mutex_unlock(&g_xmu.lock);
    return 0;
}

int xgrid2_xmu_init(const char *mu_dir, char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (mu_dir == NULL || mu_dir[0] == '\0') {
        xmu_error_set(error, error_size, "No Core2 memory-unit folder was given.");
        return -1;
    }
    if (strlen(mu_dir) >= 240u) {
        xmu_error_set(error, error_size, "The Core2 memory-unit folder path is too long.");
        return -1;
    }
    if (!xgrid2_layout_mkdir_p(mu_dir, error, error_size)) {
        return -1;
    }
    char root[XGRID2_XMU_PATH_MAX];
    snprintf(root, sizeof(root), "%s", mu_dir);
    size_t len = strlen(root);
    while (len > 1 && (root[len - 1] == '/' || root[len - 1] == '\\')) {
        root[--len] = '\0';
    }

    pthread_mutex_lock(&g_xmu.lock);
    if (g_xmu.initialized) {
        pthread_mutex_unlock(&g_xmu.lock);
        xgrid2_xmu_shutdown();
        pthread_mutex_lock(&g_xmu.lock);
    }
    memset(g_xmu.slots, 0, sizeof(g_xmu.slots));
    snprintf(g_xmu.root, sizeof(g_xmu.root), "%s", root);
    g_xmu.status = XGRID_XMU_IDLE;
    g_xmu.error[0] = '\0';
    g_xmu.request_kind = 0;
    g_xmu.worker_busy = false;
    g_xmu.shutting_down = false;
    memset(&g_xmu.hooks, 0, sizeof(g_xmu.hooks));
    g_xmu.initialized = true;
    pthread_mutex_unlock(&g_xmu.lock);

    for (int i = 0; i < XGRID2_XMU_SLOT_COUNT; i++) {
        char folder[XGRID2_XMU_PATH_MAX];
        char raw[XGRID2_XMU_PATH_MAX];
        folder[0] = '\0';
        raw[0] = '\0';
        xmu_slot_paths(root, i, folder, sizeof(folder), raw, sizeof(raw),
                       error, error_size);
        if (folder[0] == '\0') {
            pthread_mutex_lock(&g_xmu.lock);
            g_xmu.initialized = false;
            pthread_mutex_unlock(&g_xmu.lock);
            return -1;
        }
        const bool removed = xmu_remove_tree(folder);
        remove(raw);
        if (!removed) {
            xmu_error_set(error, error_size,
                          "Could not clear the memory-card working folder %s.", folder);
            pthread_mutex_lock(&g_xmu.lock);
            g_xmu.initialized = false;
            pthread_mutex_unlock(&g_xmu.lock);
            return -1;
        }
    }
    return 0;
}

void xgrid2_xmu_set_hooks(const Xgrid2XmuHooks *hooks)
{
    pthread_mutex_lock(&g_xmu.lock);
    if (hooks != NULL) {
        g_xmu.hooks = *hooks;
    } else {
        memset(&g_xmu.hooks, 0, sizeof(g_xmu.hooks));
    }
    pthread_mutex_unlock(&g_xmu.lock);
}

int xgrid2_xmu_attach(int player, int slot, const char *image_path,
                      char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (!xmu_slot_valid(player, slot)) {
        xmu_error_set(error, error_size, "Invalid memory-card slot.");
        return -1;
    }
    if (image_path == NULL || image_path[0] == '\0') {
        xmu_error_set(error, error_size, "No memory-card image was chosen.");
        return -1;
    }
    const int index = xmu_slot_index(player, slot);
    const int result = xmu_attach_operation(index, image_path, error, error_size);
    pthread_mutex_lock(&g_xmu.lock);
    g_xmu.status = result == 0 ? XGRID_XMU_COMPLETED : XGRID_XMU_FAILED;
    xmu_set_error_locked(result == 0 ? "" : error != NULL && error[0] != '\0'
                                                   ? error
                                                   : "Memory-card attach failed.");
    pthread_mutex_unlock(&g_xmu.lock);
    return result;
}

int xgrid2_xmu_detach(int player, int slot, char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (!xmu_slot_valid(player, slot)) {
        xmu_error_set(error, error_size, "Invalid memory-card slot.");
        return -1;
    }
    const int index = xmu_slot_index(player, slot);
    const int result = xmu_detach_operation(index, error, error_size);
    pthread_mutex_lock(&g_xmu.lock);
    g_xmu.status = result == 0 ? XGRID_XMU_COMPLETED : XGRID_XMU_FAILED;
    xmu_set_error_locked(result == 0 ? "" : error != NULL && error[0] != '\0'
                                                   ? error
                                                   : "Memory-card detach failed.");
    pthread_mutex_unlock(&g_xmu.lock);
    return result;
}

/* ---------------------------------------------------------- worker requests */

static void *xmu_worker(void *opaque)
{
    (void)opaque;
    pthread_mutex_lock(&g_xmu.lock);
    const int kind = g_xmu.request_kind;
    const int index = g_xmu.request_slot;
    char path[XGRID2_XMU_PATH_MAX];
    snprintf(path, sizeof(path), "%s", g_xmu.request_path);
    pthread_mutex_unlock(&g_xmu.lock);

    char error[1024] = "";
    int result = -1;
    if (kind == 1) {
        result = xmu_attach_operation(index, path, error, sizeof(error));
    } else if (kind == 2) {
        result = xmu_detach_operation(index, error, sizeof(error));
    }
    pthread_mutex_lock(&g_xmu.lock);
    g_xmu.request_kind = 0;
    g_xmu.request_path[0] = '\0';
    g_xmu.status = result == 0 ? XGRID_XMU_COMPLETED : XGRID_XMU_FAILED;
    if (result == 0) {
        xmu_set_error_locked("");
    } else {
        xmu_set_error_locked(error[0] != '\0' ? error : "Memory-card request failed.");
    }
    g_xmu.worker_busy = false;
    pthread_cond_broadcast(&g_xmu.cv);
    pthread_mutex_unlock(&g_xmu.lock);
    return NULL;
}

static int xmu_request_start(int kind, int player, int slot, const char *image_path)
{
    if (!xmu_slot_valid(player, slot)) {
        pthread_mutex_lock(&g_xmu.lock);
        xmu_set_error_locked("Invalid memory-card slot.");
        pthread_mutex_unlock(&g_xmu.lock);
        return -2;
    }
    const int index = xmu_slot_index(player, slot);
    if (kind == 1) {
        if (image_path == NULL || image_path[0] == '\0' ||
            strlen(image_path) >= XGRID2_XMU_PATH_MAX - 64) {
            pthread_mutex_lock(&g_xmu.lock);
            xmu_set_error_locked("No usable memory-card image was chosen.");
            pthread_mutex_unlock(&g_xmu.lock);
            return -2;
        }
        FILE *writable = fopen(image_path, "r+b");
        if (writable == NULL) {
            pthread_mutex_lock(&g_xmu.lock);
            xmu_set_error_locked("The memory-card image is missing or not writable.");
            pthread_mutex_unlock(&g_xmu.lock);
            return -2;
        }
        fclose(writable);
    }
    pthread_mutex_lock(&g_xmu.lock);
    if (!g_xmu.initialized || g_xmu.shutting_down) {
        pthread_mutex_unlock(&g_xmu.lock);
        return -1;
    }
    if (g_xmu.worker_busy || g_xmu.request_kind != 0) {
        xmu_set_error_locked("A memory-card change is still in progress.");
        pthread_mutex_unlock(&g_xmu.lock);
        return -3;
    }
    g_xmu.request_kind = kind;
    g_xmu.request_slot = index;
    if (image_path != NULL) {
        snprintf(g_xmu.request_path, sizeof(g_xmu.request_path), "%s", image_path);
    } else {
        g_xmu.request_path[0] = '\0';
    }
    g_xmu.worker_busy = true;
    g_xmu.status = XGRID_XMU_PENDING;
    xmu_set_error_locked("");
    pthread_t thread;
    const int created = pthread_create(&thread, NULL, xmu_worker, NULL);
    if (created != 0) {
        g_xmu.worker_busy = false;
        g_xmu.request_kind = 0;
        g_xmu.status = XGRID_XMU_FAILED;
        xmu_set_error_locked("The memory-card worker could not start.");
        pthread_mutex_unlock(&g_xmu.lock);
        return -1;
    }
    pthread_detach(thread);
    pthread_mutex_unlock(&g_xmu.lock);
    return 0;
}

int xgrid2_xmu_request_attach(int player, int slot, const char *image_path)
{
    return xmu_request_start(1, player, slot, image_path);
}

int xgrid2_xmu_request_detach(int player, int slot)
{
    return xmu_request_start(2, player, slot, NULL);
}

int xgrid2_xmu_status(void)
{
    pthread_mutex_lock(&g_xmu.lock);
    const int status = g_xmu.status;
    pthread_mutex_unlock(&g_xmu.lock);
    return status;
}

int xgrid2_xmu_error(char *out, size_t out_size)
{
    if (out == NULL || out_size == 0) {
        return -1;
    }
    pthread_mutex_lock(&g_xmu.lock);
    snprintf(out, out_size, "%s", g_xmu.error);
    pthread_mutex_unlock(&g_xmu.lock);
    return 0;
}

int xgrid2_xmu_attached(int player, int slot)
{
    if (!xmu_slot_valid(player, slot)) {
        return -1;
    }
    pthread_mutex_lock(&g_xmu.lock);
    const int attached = g_xmu.slots[xmu_slot_index(player, slot)].attached ? 1 : 0;
    pthread_mutex_unlock(&g_xmu.lock);
    return attached;
}

int xgrid2_xmu_path(int player, int slot, char *out, size_t out_size)
{
    if (!xmu_slot_valid(player, slot) || out == NULL || out_size == 0) {
        return -1;
    }
    pthread_mutex_lock(&g_xmu.lock);
    const XmuSlot *entry = &g_xmu.slots[xmu_slot_index(player, slot)];
    snprintf(out, out_size, "%s", entry->attached ? entry->image_path : "");
    pthread_mutex_unlock(&g_xmu.lock);
    return 0;
}

void xgrid2_xmu_wait(void)
{
    pthread_mutex_lock(&g_xmu.lock);
    while (g_xmu.worker_busy) {
        pthread_cond_wait(&g_xmu.cv, &g_xmu.lock);
    }
    pthread_mutex_unlock(&g_xmu.lock);
}

int xgrid2_xmu_sync_all(void)
{
    xgrid2_xmu_wait();
    int written = 0;
    for (int i = 0; i < XGRID2_XMU_SLOT_COUNT; i++) {
        char image_path[XGRID2_XMU_PATH_MAX];
        char folder[XGRID2_XMU_PATH_MAX];
        char raw_path[XGRID2_XMU_PATH_MAX];
        bool attached = false;
        pthread_mutex_lock(&g_xmu.lock);
        const XmuSlot *slot = &g_xmu.slots[i];
        attached = slot->attached;
        if (attached) {
            snprintf(image_path, sizeof(image_path), "%s", slot->image_path);
            snprintf(folder, sizeof(folder), "%s", slot->folder);
            snprintf(raw_path, sizeof(raw_path), "%s", slot->raw_path);
        }
        pthread_mutex_unlock(&g_xmu.lock);
        if (!attached) {
            continue;
        }
        char error[1024] = "";
        if (xmu_writeback(image_path, folder, raw_path, error, sizeof(error))) {
            written++;
        } else {
            fprintf(stderr, "xgrid: memory unit %d: %s\n", i,
                    error[0] != '\0' ? error : "could not save the memory-card image");
        }
    }
    return written;
}

void xgrid2_xmu_shutdown(void)
{
    xgrid2_xmu_wait();
    pthread_mutex_lock(&g_xmu.lock);
    g_xmu.shutting_down = true;
    pthread_mutex_unlock(&g_xmu.lock);
    (void)xgrid2_xmu_sync_all();

    const Xgrid2XmuHooks hooks = xmu_hooks_snapshot();
    for (int i = 0; i < XGRID2_XMU_SLOT_COUNT; i++) {
        char folder[XGRID2_XMU_PATH_MAX];
        char raw_path[XGRID2_XMU_PATH_MAX];
        bool attached = false;
        pthread_mutex_lock(&g_xmu.lock);
        const XmuSlot *slot = &g_xmu.slots[i];
        attached = slot->attached;
        if (attached) {
            snprintf(folder, sizeof(folder), "%s", slot->folder);
            snprintf(raw_path, sizeof(raw_path), "%s", slot->raw_path);
        }
        pthread_mutex_unlock(&g_xmu.lock);
        if (!attached) {
            continue;
        }
        if (hooks.detach != NULL) {
            hooks.detach(i);
        }
        remove(raw_path);
        xmu_remove_tree(folder);
    }
    pthread_mutex_lock(&g_xmu.lock);
    memset(g_xmu.slots, 0, sizeof(g_xmu.slots));
    g_xmu.initialized = false;
    g_xmu.shutting_down = false;
    g_xmu.status = XGRID_XMU_IDLE;
    g_xmu.error[0] = '\0';
    pthread_mutex_unlock(&g_xmu.lock);
}

typedef struct XmuValidateVisit {
    const uint8_t *image;
    const XmuFatxGeometry *geometry;
    uint8_t *seen;
    int depth;
} XmuValidateVisit;

static bool xmu_validate_dir(const uint8_t *image, const XmuFatxGeometry *g,
                             uint32_t cluster, int depth, uint8_t *seen,
                             char *error, size_t error_size);

static bool xmu_validate_file(const uint8_t *image, const XmuFatxGeometry *g,
                              uint32_t start, uint32_t size,
                              char *error, size_t error_size)
{
    if (size == 0) {
        return true;
    }
    if ((uint64_t)size > (uint64_t)g->max_cluster * g->cluster_bytes) {
        xmu_error_set(error, error_size, "A FATX file is larger than its volume.");
        return false;
    }
    uint32_t cluster = start;
    uint32_t remaining = size;
    uint32_t steps = 0;
    while (remaining > 0) {
        if (cluster == 0 || cluster > g->max_cluster || ++steps > g->max_cluster) {
            xmu_error_set(error, error_size, "A FATX file's cluster chain is invalid.");
            return false;
        }
        uint64_t offset = 0;
        if (!xmu_fatx_cluster_offset(g, cluster, &offset)) {
            xmu_error_set(error, error_size, "A FATX file leaves the image.");
            return false;
        }
        const uint32_t take = remaining < g->cluster_bytes ? remaining : g->cluster_bytes;
        remaining -= take;
        if (remaining > 0 && !xmu_fatx_next(image, g, cluster, &cluster)) {
            xmu_error_set(error, error_size, "A FATX file's cluster chain is invalid.");
            return false;
        }
    }
    return true;
}

static bool xmu_validate_visit(const char *name, uint8_t attributes,
                               uint32_t start, uint32_t size, void *opaque,
                               char *error, size_t error_size)
{
    (void)name;
    XmuValidateVisit *visit = opaque;
    if ((attributes & XMU_FATX_ATTRIBUTE_DIRECTORY) != 0) {
        if (visit->depth >= XMU_MAX_DEPTH) {
            xmu_error_set(error, error_size, "The FATX folder tree is too deep.");
            return false;
        }
        return xmu_validate_dir(visit->image, visit->geometry, start,
                                visit->depth + 1, visit->seen, error, error_size);
    }
    return xmu_validate_file(visit->image, visit->geometry, start, size,
                             error, error_size);
}

static bool xmu_validate_dir(const uint8_t *image, const XmuFatxGeometry *g,
                             uint32_t cluster, int depth, uint8_t *seen,
                             char *error, size_t error_size)
{
    if (cluster == 0 || cluster > g->max_cluster || seen[cluster]) {
        xmu_error_set(error, error_size, "The FATX folder chain loops or is invalid.");
        return false;
    }
    seen[cluster] = 1;
    XmuValidateVisit visit = {
        .image = image,
        .geometry = g,
        .seen = seen,
        .depth = depth,
    };
    return xmu_fatx_for_each(image, g, cluster, xmu_validate_visit, &visit,
                             error, error_size);
}

int xgrid2_xmu_image_validate(const char *image_path, char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (image_path == NULL || image_path[0] == '\0') {
        xmu_error_set(error, error_size, "No memory-card image was chosen.");
        return -1;
    }
    uint8_t *image = NULL;
    XmuFatxGeometry geometry;
    if (!xmu_read_image(image_path, &image, &geometry, error, error_size)) {
        return -1;
    }
    uint8_t *seen = calloc(geometry.max_cluster + 1u, 1);
    if (seen == NULL) {
        free(image);
        xmu_error_set(error, error_size, "Not enough memory to read the memory card.");
        return -1;
    }
    const bool ok = xmu_validate_dir(image, &geometry, geometry.root_cluster, 0,
                                     seen, error, error_size);
    free(seen);
    free(image);
    return ok ? 0 : -1;
}
