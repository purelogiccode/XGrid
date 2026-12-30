/*
 * Host test of the ZArchive reader compiled into Core2 (native/core/zar_image.c
 * over the shared core/xgrid-core/block reader): synthetic entry-form and
 * file-tree archives are written here with raw 64 KiB blocks, attached by an
 * open descriptor, read back through the wrapper and checked byte for byte;
 * damaged or non-archive files are refused.
 *
 *   clang -O1 -g -D_GNU_SOURCE -DNC_HAVE_ZAR -I. -I../xgrid-core/block \
 *       -I../xgrid2/xgrid-core-compat -I<deps>/libchdr/deps/zstd-1.5.7 \
 *       tests/native/core/zar_test.c native/core/zar_image.c \
 *       ../xgrid-core/block/xgrid-zar-image.c \
 *       ../xgrid-core/block/xgrid-xdvdfs-image.c ../xgrid-core/block/xgrid-iso.c \
 *       ../xgrid-core/block/xgrid-decode-cache.c \
 *       ../xgrid2/xgrid-core-compat/xgrid_qemu_compat.c \
 *       <deps>/libchdr/deps/zstd-1.5.7/zstddeclib.c -lpthread -o zar_test
 */
#include "native/core/zar_image.h"
#include "xgrid-zar-image.h"

#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int g_fail;

#define CHECK(condition)                                                                           \
    do {                                                                                           \
        if (!(condition)) {                                                                        \
            printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #condition);                             \
            g_fail++;                                                                              \
        }                                                                                          \
    } while (0)

/* what native/core/zar_image.c links to */
static char g_fd_path[900];

void nc_log(const char *tag, const char *fmt, ...)
{
    (void)tag;
    (void)fmt;
}

bool nc_fold_fd_path(int fd, char *out, size_t cap)
{
    (void)fd;
    if (g_fd_path[0] == '\0' || cap == 0) {
        return false;
    }
    snprintf(out, cap, "%s", g_fd_path);
    return true;
}

static void put_be16(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)(v >> 8);
    p[1] = (uint8_t)v;
}

static void put_be32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v >> 24);
    p[1] = (uint8_t)(v >> 16);
    p[2] = (uint8_t)(v >> 8);
    p[3] = (uint8_t)v;
}

static void put_be64(uint8_t *p, uint64_t v)
{
    put_be32(p, (uint32_t)(v >> 32));
    put_be32(p + 4, (uint32_t)v);
}

static uint32_t get_le32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void put_name(uint8_t *names, size_t *length, const char *name)
{
    const size_t n = strlen(name);
    names[(*length)++] = (uint8_t)n;
    memcpy(names + *length, name, n);
    *length += n;
}

/*
 * Writes a ZArchive whose blocks are stored uncompressed (64 KiB each: the
 * reader copies a block of that size without calling zstd). @payload is
 * padded to a whole block; entry-form has one `hello.iso` entry and file-tree
 * has root -> `default.xbe`.
 */
static bool write_archive(const char *path, const uint8_t *payload,
                          uint32_t payload_size, bool file_tree,
                          const uint8_t *zstd_block, size_t zstd_length)
{
    const uint32_t block_size = 65536u;
    const uint32_t blocks = (payload_size + block_size - 1) / block_size;
    const uint32_t records = (blocks + 15u) / 16u;
    const uint32_t records_size = records * 40u;
    if (zstd_block != NULL &&
        (blocks != 1 || zstd_length == 0 || zstd_length > block_size)) {
        return false;
    }
    uint8_t names[64];
    size_t name_size = 0;
    uint8_t tree[32];
    size_t tree_size = 0;

    if (!file_tree) {
        put_name(names, &name_size, "hello.iso");
        put_be32(tree, 0x80000000u);
        put_be32(tree + 4, 0);
        put_be32(tree + 8, payload_size);
        put_be32(tree + 12, 0);
        tree_size = 16;
    } else {
        put_name(names, &name_size, "default.xbe");
        put_be32(tree, 0x7FFFFFFFu);
        put_be32(tree + 4, 1);
        put_be32(tree + 8, 1);
        put_be32(tree + 12, 0);
        put_be32(tree + 16, 0x80000000u);
        put_be32(tree + 20, 0);
        put_be32(tree + 24, payload_size);
        put_be32(tree + 28, 0);
        tree_size = 32;
    }

    const uint64_t compressed_size = zstd_block != NULL ?
                                         (uint64_t)zstd_length :
                                         (uint64_t)blocks * block_size;
    const uint64_t records_offset = compressed_size;
    const uint64_t names_offset = records_offset + records_size;
    const uint64_t tree_offset = names_offset + name_size;
    const uint64_t footer_offset = tree_offset + tree_size;
    const uint64_t total = footer_offset + 144u;

    uint8_t *file = calloc(1, (size_t)total);
    if (file == NULL) {
        return false;
    }
    if (zstd_block != NULL) {
        memcpy(file, zstd_block, zstd_length);
    } else {
        for (uint32_t b = 0; b < blocks; b++) {
            const uint32_t left = payload_size - b * block_size;
            const uint32_t copy = left < block_size ? left : block_size;
            memcpy(file + (uint64_t)b * block_size,
                   payload + (uint64_t)b * block_size, copy);
        }
    }
    for (uint32_t r = 0; r < records; r++) {
        uint8_t *record = file + records_offset + (uint64_t)r * 40u;
        put_be64(record, (uint64_t)r * 16u * block_size);
        for (uint32_t i = 0; i < 16u; i++) {
            const uint32_t block = r * 16u + i;
            if (block < blocks) {
                const uint32_t stored = zstd_block != NULL ? (uint32_t)zstd_length :
                                                             block_size;
                put_be16(record + 8u + i * 2u, (uint16_t)(stored - 1u));
            }
        }
    }
    memcpy(file + names_offset, names, name_size);
    memcpy(file + tree_offset, tree, tree_size);

    uint8_t *footer = file + footer_offset;
    put_be64(footer + 0, 0);
    put_be64(footer + 8, compressed_size);
    put_be64(footer + 16, records_offset);
    put_be64(footer + 24, records_size);
    put_be64(footer + 32, names_offset);
    put_be64(footer + 40, name_size);
    put_be64(footer + 48, tree_offset);
    put_be64(footer + 56, tree_size);
    put_be64(footer + 128, total);
    put_be32(footer + 136, 0x61BF3A01u);
    put_be32(footer + 140, 0x169F52D6u);

    FILE *out = fopen(path, "wb");
    bool ok = out != NULL && fwrite(file, 1, (size_t)total, out) == (size_t)total;
    if (out != NULL) {
        ok = fclose(out) == 0 && ok;
    }
    free(file);
    return ok;
}

static bool write_bytes(const char *path, const uint8_t *data, size_t length)
{
    FILE *out = fopen(path, "wb");
    bool ok = out != NULL && fwrite(data, 1, length, out) == length;
    if (out != NULL) {
        ok = fclose(out) == 0 && ok;
    }
    return ok;
}

static void put_le32(uint8_t *p, uint32_t v);

/* A minimal XDVDFS image: descriptor at sector 32, root and one file at 33/34. */
static void build_iso(uint8_t *payload, uint32_t size)
{
    memset(payload, 0, size);
    uint8_t *descriptor = payload + 32u * 2048u;
    memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
    put_le32(descriptor + 20, 33);
    put_le32(descriptor + 24, 2048);
    memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
    uint8_t *root = payload + 33u * 2048u;
    put_le32(root + 4, 34);
    put_le32(root + 8, 2048);
    root[12] = 0x20;
    root[13] = 11;
    memcpy(root + 14, "default.xbe", 11);
    for (uint32_t i = 0; i < 2048; i++) {
        payload[34u * 2048u + i] = (uint8_t)(i * 7u + 3u);
    }
}

static void put_le32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
    p[2] = (uint8_t)(v >> 16);
    p[3] = (uint8_t)(v >> 24);
}

static void make_path(char *out, size_t cap, const char *name)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    snprintf(out, cap, "%s/xgrid-zar-test-%s", tmp, name);
}

static void test_entry_archive(const uint8_t *payload, uint32_t size)
{
    char path[900];
    make_path(path, sizeof(path), "entry.zar");
    CHECK(write_archive(path, payload, size, false, NULL, 0));

    snprintf(g_fd_path, sizeof(g_fd_path), "%s", path);
    CHECK(!nc_zar_is(7));
    CHECK(nc_zar_attach(7));
    CHECK(nc_zar_is(7));
    CHECK(nc_zar_size(7) == size);

    uint8_t head[2048];
    CHECK(nc_zar_read(7, head, sizeof(head), 32u * 2048u));
    CHECK(memcmp(head, "MICROSOFT*XBOX*MEDIA", 20) == 0);
    CHECK(memcmp(head + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20) == 0);
    uint8_t tail[2048];
    CHECK(nc_zar_read(7, tail, sizeof(tail), 34u * 2048u));
    for (uint32_t i = 0; i < 2048; i++) {
        if (tail[i] != (uint8_t)(i * 7u + 3u)) {
            CHECK(tail[i] == (uint8_t)(i * 7u + 3u));
            break;
        }
    }
    CHECK(!nc_zar_read(7, tail, sizeof(tail), size));

    nc_zar_detach(7);
    CHECK(!nc_zar_is(7));
    remove(path);
}

static void test_file_tree_archive(const uint8_t *payload, uint32_t file_size,
                                   const uint8_t *zstd_block,
                                   size_t zstd_length)
{
    char path[900];
    make_path(path, sizeof(path), "tree.zar");
    CHECK(write_archive(path, payload, file_size, true, zstd_block,
                        zstd_length));

    snprintf(g_fd_path, sizeof(g_fd_path), "%s", path);
    CHECK(nc_zar_attach(9));
    CHECK(nc_zar_is(9));
    const uint64_t image_size = nc_zar_size(9);
    CHECK(image_size > 32u * 2048u);

    uint8_t descriptor[2048];
    CHECK(nc_zar_read(9, descriptor, sizeof(descriptor), 32u * 2048u));
    CHECK(memcmp(descriptor, "MICROSOFT*XBOX*MEDIA", 20) == 0);
    const uint32_t root_sector = get_le32(descriptor + 20);
    const uint32_t root_size = get_le32(descriptor + 24);
    CHECK(root_size > 0 && root_size <= 2048u * 8u);
    uint8_t table[2048 * 8];
    CHECK(nc_zar_read(9, table, root_size, (uint64_t)root_sector * 2048u));
    CHECK(memcmp(table + 14, "default.xbe", 11) == 0);
    const uint32_t file_sector = get_le32(table + 4);
    CHECK(get_le32(table + 8) == file_size);
    uint8_t file[4096];
    CHECK(file_size <= sizeof(file));
    CHECK(nc_zar_read(9, file, file_size, (uint64_t)file_sector * 2048u));
    CHECK(memcmp(file, payload, file_size) == 0);

    nc_zar_detach(9);
    CHECK(!nc_zar_is(9));
    remove(path);
}

/* zstd frame for the file-tree block below (64 KiB, zstd level 3) */
static const uint8_t k_tree_zstd[] = {
    0x28, 0xb5, 0x2f, 0xfd, 0x60, 0x00, 0xff, 0x9d, 0x08, 0x00, 0x54, 0x10,
    0x58, 0x42, 0x45, 0x48, 0x39, 0x46, 0x53, 0x60, 0x6d, 0x7a, 0x87, 0x94,
    0xa1, 0xae, 0xbb, 0xc8, 0xd5, 0xe2, 0xef, 0xfc, 0x09, 0x16, 0x23, 0x30,
    0x3d, 0x4a, 0x57, 0x64, 0x71, 0x7e, 0x8b, 0x98, 0xa5, 0xb2, 0xbf, 0xcc,
    0xd9, 0xe6, 0xf3, 0x00, 0x0d, 0x1a, 0x27, 0x34, 0x41, 0x4e, 0x5b, 0x68,
    0x75, 0x82, 0x8f, 0x9c, 0xa9, 0xb6, 0xc3, 0xd0, 0xdd, 0xea, 0xf7, 0x04,
    0x11, 0x1e, 0x2b, 0x38, 0x45, 0x52, 0x5f, 0x6c, 0x79, 0x86, 0x93, 0xa0,
    0xad, 0xba, 0xc7, 0xd4, 0xe1, 0xee, 0xfb, 0x08, 0x15, 0x22, 0x2f, 0x3c,
    0x49, 0x56, 0x63, 0x70, 0x7d, 0x8a, 0x97, 0xa4, 0xb1, 0xbe, 0xcb, 0xd8,
    0xe5, 0xf2, 0xff, 0x0c, 0x19, 0x26, 0x33, 0x40, 0x4d, 0x5a, 0x67, 0x74,
    0x81, 0x8e, 0x9b, 0xa8, 0xb5, 0xc2, 0xcf, 0xdc, 0xe9, 0xf6, 0x03, 0x10,
    0x1d, 0x2a, 0x37, 0x44, 0x51, 0x5e, 0x6b, 0x78, 0x85, 0x92, 0x9f, 0xac,
    0xb9, 0xc6, 0xd3, 0xe0, 0xed, 0xfa, 0x07, 0x14, 0x21, 0x2e, 0x3b, 0x48,
    0x55, 0x62, 0x6f, 0x7c, 0x89, 0x96, 0xa3, 0xb0, 0xbd, 0xca, 0xd7, 0xe4,
    0xf1, 0xfe, 0x0b, 0x18, 0x25, 0x32, 0x3f, 0x4c, 0x59, 0x66, 0x73, 0x80,
    0x8d, 0x9a, 0xa7, 0xb4, 0xc1, 0xce, 0xdb, 0xe8, 0xf5, 0x02, 0x0f, 0x1c,
    0x29, 0x36, 0x43, 0x50, 0x5d, 0x6a, 0x77, 0x84, 0x91, 0x9e, 0xab, 0xb8,
    0xc5, 0xd2, 0xdf, 0xec, 0xf9, 0x06, 0x13, 0x20, 0x2d, 0x3a, 0x47, 0x54,
    0x61, 0x6e, 0x7b, 0x88, 0x95, 0xa2, 0xaf, 0xbc, 0xc9, 0xd6, 0xe3, 0xf0,
    0xfd, 0x0a, 0x17, 0x24, 0x31, 0x3e, 0x4b, 0x58, 0x65, 0x72, 0x7f, 0x8c,
    0x99, 0xa6, 0xb3, 0xc0, 0xcd, 0xda, 0xe7, 0xf4, 0x01, 0x0e, 0x1b, 0x28,
    0x35, 0x42, 0x4f, 0x5c, 0x69, 0x76, 0x83, 0x90, 0x9d, 0xaa, 0xb7, 0xc4,
    0xd1, 0xde, 0xeb, 0xf8, 0x05, 0x12, 0x1f, 0x2c, 0x00, 0x02, 0x00, 0xfc,
    0x6f, 0x5c, 0x17, 0x08, 0xf2, 0x3d, 0xe0, 0xaf, 0x29,
};

static void test_rejects_bad_files(void)
{
    char path[900];
    uint8_t junk[512];
    memset(junk, 0x5A, sizeof(junk));
    make_path(path, sizeof(path), "junk.zar");
    CHECK(write_bytes(path, junk, sizeof(junk)));
    snprintf(g_fd_path, sizeof(g_fd_path), "%s", path);
    CHECK(!nc_zar_attach(11));
    CHECK(!nc_zar_is(11));
    remove(path);

    make_path(path, sizeof(path), "missing.zar");
    snprintf(g_fd_path, sizeof(g_fd_path), "%s", path);
    CHECK(!nc_zar_attach(11));
}

int main(void)
{
    static uint8_t iso[2u * 65536u];
    build_iso(iso, sizeof(iso));

    test_entry_archive(iso, sizeof(iso));

    uint8_t tree_block[65536];
    memset(tree_block, 0, sizeof(tree_block));
    memcpy(tree_block, "XBEH", 4);
    for (uint32_t i = 4; i < 4096; i++) {
        tree_block[i] = (uint8_t)(i * 13u + 5u);
    }
    test_file_tree_archive(tree_block, 4096, k_tree_zstd, sizeof(k_tree_zstd));

    test_rejects_bad_files();

    printf("%s ZArchive reader (entry and file-tree) and damage rejection\n",
           g_fail == 0 ? "PASS" : "FAIL");
    return g_fail == 0 ? 0 : 1;
}
