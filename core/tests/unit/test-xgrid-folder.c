/*
 * XGrid extracted game folder tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Pins the folder-backed XDVDFS image: the synthesized descriptor and tables,
 * media probe and browse, content reads, the xgridfolder block driver and the
 * rejection paths.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qobject/qdict.h"
#include "qemu/main-loop.h"
#include "block/block.h"
#include "system/block-backend.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/block/xgrid-folder-image.h"

#include "../../xgrid-core/block/xgrid-xdvdfs-image.h"
#include "../../xgrid-core/media/xgrid-media.h"

#define TEST_SECTOR 2048u
#define TEST_XBE_HEADERS_SIZE 0x300u
#define TEST_XBE_CERT_OFFSET 0x180u
#define TEST_XBE_OFFSET_BASE 0x104u
#define TEST_XBE_OFFSET_HEADERS_SIZE 0x108u
#define TEST_XBE_OFFSET_IMAGE_SIZE 0x10Cu
#define TEST_XBE_OFFSET_TIMESTAMP 0x114u
#define TEST_XBE_OFFSET_CERTIFICATE 0x118u
#define TEST_XBE_CERT_OFFSET_TITLE_ID 0x08u
#define TEST_XBE_CERT_OFFSET_TITLE_NAME 0x0Cu
#define TEST_XBE_CERT_OFFSET_ALLOWED_MEDIA 0x9Cu
#define TEST_XBE_CERT_OFFSET_GAME_REGION 0xA0u
#define TEST_XBE_CERT_OFFSET_DISC_NUMBER 0xA8u
#define TEST_XBE_CERT_OFFSET_VERSION 0xACu
#define TEST_LEVEL_SIZE 5000u

typedef struct TestEntries {
    XGridMediaEntry items[32];
    char *names[32];
    size_t count;
} TestEntries;

static void put_u16le(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static void build_xbe(uint8_t *xbe, uint32_t title_id, const char *name)
{
    uint8_t *cert;

    memset(xbe, 0, TEST_XBE_HEADERS_SIZE);
    put_u32le(xbe, XGRID_MEDIA_XBE_MAGIC);
    put_u32le(xbe + TEST_XBE_OFFSET_BASE, 0x10000u);
    put_u32le(xbe + TEST_XBE_OFFSET_HEADERS_SIZE, TEST_XBE_HEADERS_SIZE);
    put_u32le(xbe + TEST_XBE_OFFSET_IMAGE_SIZE, TEST_XBE_HEADERS_SIZE);
    put_u32le(xbe + TEST_XBE_OFFSET_TIMESTAMP, 0x11223344u);
    put_u32le(xbe + TEST_XBE_OFFSET_CERTIFICATE,
              0x10000u + TEST_XBE_CERT_OFFSET);

    cert = xbe + TEST_XBE_CERT_OFFSET;
    put_u32le(cert, 0x1D0u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_TITLE_ID, title_id);
    for (size_t i = 0; i < strlen(name) && i < 39; i++) {
        put_u16le(cert + TEST_XBE_CERT_OFFSET_TITLE_NAME + i * 2,
                  (uint8_t)name[i]);
    }
    put_u32le(cert + TEST_XBE_CERT_OFFSET_ALLOWED_MEDIA, 2u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_GAME_REGION, 1u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_DISC_NUMBER, 0u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_VERSION, 1u);
}

static void remove_tree(const char *path)
{
    GStatBuf st;

    if (g_stat(path, &st) != 0) {
        return;
    }
    if (S_ISDIR(st.st_mode)) {
        GDir *dir = g_dir_open(path, 0, NULL);
        const char *name;

        if (dir != NULL) {
            while ((name = g_dir_read_name(dir)) != NULL) {
                char *child = g_build_filename(path, name, NULL);
                remove_tree(child);
                g_free(child);
            }
            g_dir_close(dir);
        }
        g_rmdir(path);
    } else {
        g_remove(path);
    }
}

static void write_file(const char *directory, const char *name,
                       const uint8_t *data, size_t size)
{
    char *path = g_build_filename(directory, name, NULL);

    g_assert_true(
        g_file_set_contents(path, (const char *)data, (gssize)size, NULL));
    g_free(path);
}

static void make_folder_game(const char *root, uint32_t title_id,
                             const char *title, char **folder_out,
                             char **xbe_out)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint8_t level[TEST_LEVEL_SIZE];
    char *data_dir;

    *folder_out = g_build_filename(root, "My Game", NULL);
    g_assert_cmpint(g_mkdir_with_parents(*folder_out, 0755), ==, 0);
    build_xbe(xbe, title_id, title);
    write_file(*folder_out, "default.xbe", xbe, sizeof(xbe));
    write_file(*folder_out, "empty.txt", (const uint8_t *)"", 0);

    data_dir = g_build_filename(*folder_out, "DATA", NULL);
    g_assert_cmpint(g_mkdir_with_parents(data_dir, 0755), ==, 0);
    for (size_t i = 0; i < sizeof(level); i++) {
        level[i] = (uint8_t)((i * 7u + 3u) & 0xFFu);
    }
    write_file(data_dir, "level.bin", level, sizeof(level));
    g_free(data_dir);
    *xbe_out = g_build_filename(*folder_out, "default.xbe", NULL);
}

static bool collect_entry(void *opaque, const XGridMediaEntry *entry)
{
    TestEntries *entries = opaque;

    if (entries->count < G_N_ELEMENTS(entries->items)) {
        entries->items[entries->count] = *entry;
        entries->names[entries->count] = g_strdup(entry->name);
    }
    entries->count++;
    return true;
}

static void entries_clear(TestEntries *entries)
{
    for (size_t i = 0; i < entries->count && i < G_N_ELEMENTS(entries->names);
         i++) {
        g_free(entries->names[i]);
    }
    memset(entries, 0, sizeof(*entries));
}

static int find_entry(const TestEntries *entries, const char *name)
{
    for (size_t i = 0; i < entries->count && i < G_N_ELEMENTS(entries->items);
         i++) {
        if (g_ascii_strcasecmp(entries->items[i].name, name) == 0) {
            return (int)i;
        }
    }
    return -1;
}

static BlockBackend *open_folder_block(const char *default_xbe)
{
    QDict *options = qdict_new();
    Error *error = NULL;
    BlockBackend *blk;

    qdict_put_str(options, "driver", "xgridfolder");
    qdict_put_str(options, "file.driver", "file");
    qdict_put_str(options, "file.filename", default_xbe);
    blk = blk_new_open(NULL, NULL, options, 0, &error);
    if (error != NULL) {
        g_test_message("open folder block failed: %s", error_get_pretty(error));
        error_free(error);
    }
    return blk;
}

static void test_folder_image_probe_and_browse(void)
{
    char *root = g_dir_make_tmp("xgrid-folder-XXXXXX", NULL);
    char *folder;
    char *xbe;
    char *resolved = NULL;
    uint8_t descriptor[TEST_SECTOR];
    XGridFolderImage *image;
    XGridMediaInfo info;
    XGridMediaListing listing;
    TestEntries entries = { 0 };
    char error[256] = "";
    int data_index;
    int level_index;
    uint8_t *contents;
    uint8_t expected[TEST_SECTOR * 3];

    g_assert_nonnull(root);
    make_folder_game(root, 0x4D530004u, "Folder Game", &folder, &xbe);

    g_assert_true(xgrid_folder_resolve_default_xbe(folder, NULL, 0));
    resolved = g_malloc(4096);
    g_assert_true(xgrid_folder_resolve_default_xbe(xbe, resolved, 4096));
    g_assert_cmpstr(resolved, ==, xbe);
    g_free(resolved);

    image = xgrid_folder_image_open(folder, NULL);
    g_assert_nonnull(image);
    g_assert_true(xgrid_folder_image_size(image) > 0);
    g_assert_cmpint(xgrid_folder_image_read(image, 32u * TEST_SECTOR,
                                            descriptor, sizeof(descriptor)),
                    ==, 0);
    g_assert_cmpmem(descriptor, 20, "MICROSOFT*XBOX*MEDIA", 20);
    g_assert_cmpmem(descriptor + 0x7EC, 20, "MICROSOFT*XBOX*MEDIA", 20);
    g_assert_cmpuint(descriptor[0x14], ==, 264u & 0xFFu);
    g_assert_cmpuint(descriptor[0x15], ==, (264u >> 8) & 0xFFu);
    g_assert_cmpuint(descriptor[0x16], ==, 0u);
    g_assert_cmpuint(descriptor[0x17], ==, 0u);

    g_assert_true(xgrid_media_probe_path(folder, &info, error, sizeof(error)));
    g_assert_cmpuint(info.format, ==, XGRID_MEDIA_FORMAT_FOLDER);
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);
    g_assert_cmpstr(info.title_name, ==, "Folder Game");
    g_assert_cmpuint(info.partition_offset, ==, 0u);
    g_assert_true(info.source_size == xgrid_folder_image_size(image));

    memset(&info, 0, sizeof(info));
    g_assert_true(xgrid_media_probe_path(xbe, &info, error, sizeof(error)));
    g_assert_cmpuint(info.format, ==, XGRID_MEDIA_FORMAT_FOLDER);
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);

    g_assert_true(xgrid_media_browse_path(folder, NULL, 0, collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    g_assert_cmpuint(listing.format, ==, XGRID_MEDIA_FORMAT_FOLDER);
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_XDVDFS);
    g_assert_cmpuint(listing.count, ==, 3u);
    g_assert_cmpint(find_entry(&entries, "default.xbe"), >=, 0);
    g_assert_cmpint(find_entry(&entries, "DATA"), >=, 0);
    g_assert_cmpint(find_entry(&entries, "empty.txt"), >=, 0);

    int empty_index = find_entry(&entries, "empty.txt");
    g_assert_true(empty_index >= 0);
    g_assert_cmpuint(entries.items[empty_index].size, ==, 0u);
    g_assert_cmpuint(entries.items[empty_index].start, ==, 0u);

    data_index = find_entry(&entries, "DATA");
    g_assert_true(data_index >= 0);
    g_assert_true(entries.items[data_index].is_directory);

    int32_t indices[1] = { data_index };
    entries_clear(&entries);
    g_assert_true(xgrid_media_browse_path(folder, indices, 1, collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    g_assert_cmpuint(listing.count, ==, 1u);
    level_index = find_entry(&entries, "level.bin");
    g_assert_true(level_index >= 0);
    g_assert_cmpuint(entries.items[level_index].size, ==, TEST_LEVEL_SIZE);

    contents = g_malloc(TEST_SECTOR * 3);
    memset(contents, 0xAA, TEST_SECTOR * 3);
    g_assert_cmpint(
        xgrid_folder_image_read(
            image, (uint64_t)entries.items[level_index].start * TEST_SECTOR,
            contents, TEST_SECTOR * 3),
        ==, 0);
    for (size_t i = 0; i < sizeof(expected); i++) {
        expected[i] =
            i < TEST_LEVEL_SIZE ? (uint8_t)((i * 7u + 3u) & 0xFFu) : 0u;
    }
    g_assert_cmpmem(contents, TEST_SECTOR * 3, expected, sizeof(expected));
    g_free(contents);

    entries_clear(&entries);
    xgrid_folder_image_close(image);
    g_free(folder);
    g_free(xbe);
    remove_tree(root);
    g_free(root);
}

static void test_folder_block_driver(void)
{
    char *root = g_dir_make_tmp("xgrid-folder-block-XXXXXX", NULL);
    char *folder;
    char *xbe;
    char *other_xbe;
    uint8_t xbe_bytes[TEST_XBE_HEADERS_SIZE];
    uint8_t sector[TEST_SECTOR];
    uint8_t expected[TEST_SECTOR];
    BlockBackend *blk;
    int64_t length;

    g_assert_nonnull(root);
    make_folder_game(root, 0x4D530005u, "Block Game", &folder, &xbe);
    build_xbe(xbe_bytes, 0x4D530006u, "Loose");
    other_xbe = g_build_filename(folder, "other.xbe", NULL);
    write_file(folder, "other.xbe", xbe_bytes, sizeof(xbe_bytes));

    blk = open_folder_block(xbe);
    g_assert_nonnull(blk);
    length = blk_getlength(blk);
    g_assert_true(length > 0);
    g_assert_cmpint(blk_pread(blk, 32 * TEST_SECTOR, TEST_SECTOR, sector, 0),
                    ==, 0);
    g_assert_cmpmem(sector, 20, "MICROSOFT*XBOX*MEDIA", 20);

    /* The synthesized DATA/level.bin content is readable through the driver. */
    XGridMediaListing listing;
    TestEntries entries = { 0 };
    char error[256] = "";
    g_assert_true(xgrid_media_browse_path(folder, NULL, 0, collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    int data_index = find_entry(&entries, "DATA");
    g_assert_true(data_index >= 0);
    entries_clear(&entries);
    int32_t indices[1] = { data_index };
    g_assert_true(xgrid_media_browse_path(folder, indices, 1, collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    int level_index = find_entry(&entries, "level.bin");
    g_assert_true(level_index >= 0);
    uint32_t sector_index = entries.items[level_index].start;
    g_assert_cmpint(blk_pread(blk, (int64_t)sector_index * TEST_SECTOR,
                              TEST_SECTOR, sector, 0),
                    ==, 0);
    for (size_t i = 0; i < TEST_SECTOR; i++) {
        expected[i] =
            i < TEST_LEVEL_SIZE ? (uint8_t)((i * 7u + 3u) & 0xFFu) : 0u;
    }
    g_assert_cmpmem(sector, TEST_SECTOR, expected, TEST_SECTOR);
    entries_clear(&entries);
    blk_unref(blk);

    /* A loose executable is not a folder game. */
    blk = open_folder_block(other_xbe);
    g_assert_null(blk);

    g_free(other_xbe);
    g_free(folder);
    g_free(xbe);
    remove_tree(root);
    g_free(root);
}

static void test_folder_rejections(void)
{
    char *root = g_dir_make_tmp("xgrid-folder-bad-XXXXXX", NULL);
    char *plain = g_build_filename(root, "plain", NULL);
    char *nested = g_build_filename(root, "nested", NULL);
    char *nested_sub = g_build_filename(nested, "sub", NULL);
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    char *folder = NULL;
    char *xbe_path = NULL;
    char bad_name[64];
    XGridFolderImage *image;
    Error *error = NULL;
    char errbuf[256] = "";
    XGridMediaInfo info;
    XGridXdvdfsTree *tree;

    g_assert_nonnull(root);
    g_assert_cmpint(g_mkdir_with_parents(plain, 0755), ==, 0);
    g_assert_cmpint(g_mkdir_with_parents(nested_sub, 0755), ==, 0);
    build_xbe(xbe, 0x4D530007u, "Nested");
    write_file(nested_sub, "default.xbe", xbe, sizeof(xbe));

    g_assert_false(xgrid_folder_resolve_default_xbe(plain, NULL, 0));
    g_assert_false(xgrid_folder_resolve_default_xbe(nested, NULL, 0));
    g_assert_null(xgrid_folder_image_open(nested, &error));
    g_assert_nonnull(error);
    g_assert_nonnull(strstr(error_get_pretty(error), "default.xbe"));
    error_free(error);
    error = NULL;
    g_assert_false(
        xgrid_media_probe_path(nested, &info, errbuf, sizeof(errbuf)));
    g_assert_cmpuint(errbuf[0], !=, 0);

    /* A name longer than the XDVDFS 42-character limit is refused. */
    make_folder_game(root, 0x4D530008u, "Long", &folder, &xbe_path);
    memset(bad_name, 'a', 43);
    bad_name[43] = '.';
    bad_name[44] = 't';
    bad_name[45] = 'x';
    bad_name[46] = 't';
    bad_name[47] = '\0';
    write_file(folder, bad_name, (const uint8_t *)"x", 1);
    error = NULL;
    image = xgrid_folder_image_open(folder, &error);
    g_assert_null(image);
    g_assert_nonnull(error);
    g_assert_nonnull(
        strstr(error_get_pretty(error), "42-character XDVDFS name limit"));
    error_free(error);
    error = NULL;
    g_assert_false(
        xgrid_media_probe_path(folder, &info, errbuf, sizeof(errbuf)));
    g_assert_nonnull(strstr(errbuf, "xgridfolder"));

    /* Duplicate case-insensitive names in one directory are refused. */
    tree = xgrid_xdvdfs_tree_new("xgridtest");
    g_assert_nonnull(tree);
    g_assert_nonnull(xgrid_xdvdfs_tree_add(tree, xgrid_xdvdfs_tree_root(tree),
                                           "Readme.txt", false, 1, NULL,
                                           &error));
    g_assert_nonnull(xgrid_xdvdfs_tree_add(tree, xgrid_xdvdfs_tree_root(tree),
                                           "README.TXT", false, 1, NULL,
                                           &error));
    g_assert_false(xgrid_xdvdfs_tree_build(tree, &error));
    g_assert_nonnull(error);
    g_assert_nonnull(strstr(error_get_pretty(error), "duplicate name"));
    error_free(error);
    xgrid_xdvdfs_tree_free(tree);

    g_free(folder);
    g_free(xbe_path);
    g_free(plain);
    g_free(nested_sub);
    g_free(nested);
    remove_tree(root);
    g_free(root);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/folder/probe-browse",
                    test_folder_image_probe_and_browse);
    g_test_add_func("/xgrid/folder/block-driver", test_folder_block_driver);
    g_test_add_func("/xgrid/folder/rejections", test_folder_rejections);

    return g_test_run();
}
