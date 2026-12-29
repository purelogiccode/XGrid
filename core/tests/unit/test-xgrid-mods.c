/*
 * XGrid community mod format tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Pins IPS and JMP application, mod.txt/files planning and the modded XDVDFS
 * image view over a synthetic game volume.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/block/xgrid-mod-image.h"
#include "../../xgrid-core/block/xgrid-mods.h"
#include "../../xgrid-core/block/xgrid-xdvdfs-image.h"
#include "../../xgrid-core/media/xgrid-media.h"

#define TEST_XBE_SIZE 0x1200u
#define TEST_TITLE_ID 0x4D530004u
#define TEST_XBE_VERSION 1u

typedef struct TestBlob {
    const uint8_t *data;
    size_t size;
} TestBlob;

typedef struct TestStream {
    const uint8_t *data;
    uint64_t size;
} TestStream;

typedef struct TestEntries {
    XGridMediaEntry items[32];
    size_t count;
} TestEntries;

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static void build_xbe(uint8_t *xbe, size_t size, uint32_t title_id,
                      uint32_t version, uint32_t region, uint32_t time)
{
    const uint32_t base = 0x10000u;
    const uint32_t headers = 0x400u;
    const uint32_t cert_offset = 0x180u;
    const uint32_t section_table = 0x360u;
    const uint32_t section_raw = 0x400u;
    const uint32_t section_size = 0x800u;

    memset(xbe, 0, size);
    memcpy(xbe, "XBEH", 4);
    put_u32le(xbe + 0x104, base);
    put_u32le(xbe + 0x108, headers);
    put_u32le(xbe + 0x10C, (uint32_t)size);
    put_u32le(xbe + 0x114, time);
    put_u32le(xbe + 0x118, base + cert_offset);
    put_u32le(xbe + 0x11C, 1);
    put_u32le(xbe + 0x120, base + section_table);

    uint8_t *cert = xbe + cert_offset;
    put_u32le(cert, 0x1D0u);
    put_u32le(cert + 0x08, title_id);
    put_u32le(cert + 0x9C, 2u);
    put_u32le(cert + 0xA0, region);
    put_u32le(cert + 0xAC, version);

    uint8_t *section = xbe + section_table;
    put_u32le(section, 7u);
    put_u32le(section + 0x04, base + section_raw);
    put_u32le(section + 0x08, section_size);
    put_u32le(section + 0x0C, section_raw);
    put_u32le(section + 0x10, section_size);

    for (uint32_t i = section_raw; i < section_raw + section_size; i++) {
        xbe[i] = (uint8_t)((i * 7u + 3u) & 0xFFu);
    }
    xbe[0x410] = 0xAA;
    xbe[0x411] = 0xBB;
    xbe[0x420] = 0x01;
    xbe[0x421] = 0x02;
}

static int blob_read(void *opaque, void *source, uint64_t offset, uint8_t *out,
                     uint32_t length)
{
    TestBlob *blob = source;

    (void)opaque;
    if (offset > blob->size || length > blob->size - offset) {
        return -EIO;
    }
    memcpy(out, blob->data + offset, length);
    return 0;
}

static uint8_t *build_base_volume(const uint8_t *xbe, size_t xbe_size,
                                  const uint8_t *keep, size_t keep_size,
                                  size_t *out_size)
{
    XGridXdvdfsTree *tree = xgrid_xdvdfs_tree_new("testbase");
    Error *err = NULL;
    TestBlob xbe_blob = { .data = xbe, .size = xbe_size };
    TestBlob keep_blob = { .data = keep, .size = keep_size };

    g_assert_nonnull(tree);
    g_assert_nonnull(
        xgrid_xdvdfs_tree_add(tree, xgrid_xdvdfs_tree_root(tree), "default.xbe",
                              false, (uint32_t)xbe_size, &xbe_blob, &err));
    XGridXdvdfsNode *data = xgrid_xdvdfs_tree_add(
        tree, xgrid_xdvdfs_tree_root(tree), "DATA", true, 0, NULL, &err);
    g_assert_nonnull(data);
    g_assert_nonnull(xgrid_xdvdfs_tree_add(
        tree, data, "keep.bin", false, (uint32_t)keep_size, &keep_blob, &err));
    g_assert_true(xgrid_xdvdfs_tree_build(tree, &err));

    size_t size = (size_t)xgrid_xdvdfs_tree_size(tree);
    uint8_t *volume = g_malloc(size);
    g_assert_cmpint(
        xgrid_xdvdfs_tree_read(tree, 0, volume, size, blob_read, NULL), ==, 0);
    xgrid_xdvdfs_tree_free(tree);
    *out_size = size;
    return volume;
}

static bool test_stream_read(void *opaque, uint64_t offset, void *buffer,
                             size_t size)
{
    TestStream *stream = opaque;

    if (offset > stream->size || size > stream->size - offset) {
        return false;
    }
    memcpy(buffer, stream->data + offset, size);
    return true;
}

static bool mod_stream_read(void *opaque, uint64_t offset, void *buffer,
                            size_t size)
{
    XGridModImage *image = opaque;

    return xgrid_mod_image_read(image, offset, buffer, size) == 0;
}

static bool collect_entry(void *opaque, const XGridMediaEntry *entry)
{
    TestEntries *entries = opaque;

    if (entries->count < G_N_ELEMENTS(entries->items)) {
        entries->items[entries->count] = *entry;
    }
    entries->count++;
    return true;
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

static bool browse_overlay(XGridModImage *image, const int32_t *indices,
                           uint32_t depth, TestEntries *entries)
{
    XGridMediaListing listing;
    char error[256] = "";
    memset(entries, 0, sizeof(*entries));
    return xgrid_media_browse_stream(
        mod_stream_read, image, xgrid_mod_image_size(image),
        XGRID_MEDIA_FORMAT_XISO, indices, depth, collect_entry, entries,
        &listing, error, sizeof(error));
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

static void write_bytes(const char *path, const void *data, size_t size)
{
    char *directory = g_path_get_dirname(path);
    g_assert_cmpint(g_mkdir_with_parents(directory, 0755), ==, 0);
    g_free(directory);
    g_assert_true(g_file_set_contents(path, data, (gssize)size, NULL));
}

static void write_text(const char *path, const char *text)
{
    write_bytes(path, text, strlen(text));
}

static void test_xbe_identity_and_line_patch(void)
{
    uint8_t xbe[TEST_XBE_SIZE];
    uint32_t title = 0;
    uint32_t version = 0;
    uint32_t region = 0;

    build_xbe(xbe, sizeof(xbe), TEST_TITLE_ID, TEST_XBE_VERSION, 1u,
              0x11223344u);
    g_assert_true(
        xgrid_mods_xbe_identity(xbe, sizeof(xbe), &title, &version, &region));
    g_assert_cmphex(title, ==, TEST_TITLE_ID);
    g_assert_cmpuint(version, ==, TEST_XBE_VERSION);
    g_assert_cmpuint(region, ==, 1u);

    XGridModPatchOp op;
    memset(&op, 0, sizeof(op));
    uint8_t old_bytes[] = { 0xAA, 0xBB };
    uint8_t new_bytes[] = { 0xCC, 0xDD };
    op.kind = XGRID_MOD_PATCH_LINE;
    op.va = 0x00010410u;
    op.old_bytes = old_bytes;
    op.old_len = sizeof(old_bytes);
    op.new_bytes = new_bytes;
    op.new_len = sizeof(new_bytes);
    char why[128] = "";
    g_assert_true(
        xgrid_mods_apply_line(&op, xbe, sizeof(xbe), why, sizeof(why)));
    g_assert_cmphex(xbe[0x410], ==, 0xCC);
    g_assert_cmphex(xbe[0x411], ==, 0xDD);

    old_bytes[0] = 0x00;
    g_assert_false(
        xgrid_mods_apply_line(&op, xbe, sizeof(xbe), why, sizeof(why)));
    g_assert_cmphex(xbe[0x410], ==, 0xCC);

    op.va = 0x00010FFEu;
    g_assert_false(
        xgrid_mods_apply_line(&op, xbe, sizeof(xbe), why, sizeof(why)));
    g_assert_cmphex(xbe[0x410], ==, 0xCC);
}

static void test_ips_patch(void)
{
    uint8_t xbe[TEST_XBE_SIZE];
    uint8_t original[TEST_XBE_SIZE];
    char why[128] = "";

    build_xbe(xbe, sizeof(xbe), TEST_TITLE_ID, TEST_XBE_VERSION, 1u, 0);
    memcpy(original, xbe, sizeof(xbe));

    uint8_t ips[32];
    size_t at = 0;
    memcpy(ips + at, "PATCH", 5);
    at += 5;
    ips[at++] = 0x00;
    ips[at++] = 0x04;
    ips[at++] = 0x10;
    ips[at++] = 0x00;
    ips[at++] = 0x02;
    ips[at++] = 0x11;
    ips[at++] = 0x22;
    ips[at++] = 0x00;
    ips[at++] = 0x04;
    ips[at++] = 0x20;
    ips[at++] = 0x00;
    ips[at++] = 0x00;
    ips[at++] = 0x00;
    ips[at++] = 0x04;
    ips[at++] = 0x77;
    memcpy(ips + at, "EOF", 3);
    at += 3;

    g_assert_true(
        xgrid_mods_apply_ips(ips, at, xbe, sizeof(xbe), why, sizeof(why)));
    g_assert_cmphex(xbe[0x410], ==, 0x11);
    g_assert_cmphex(xbe[0x411], ==, 0x22);
    g_assert_cmphex(xbe[0x420], ==, 0x77);
    g_assert_cmphex(xbe[0x421], ==, 0x77);
    g_assert_cmphex(xbe[0x422], ==, 0x77);
    g_assert_cmphex(xbe[0x423], ==, 0x77);
    g_assert_cmphex(xbe[0x424], ==, original[0x424]);

    memcpy(xbe, original, sizeof(xbe));
    uint8_t bad[32];
    size_t bad_len = 0;
    memcpy(bad + bad_len, "PATCH", 5);
    bad_len += 5;
    bad[bad_len++] = 0x00;
    bad[bad_len++] = 0x1F;
    bad[bad_len++] = 0xFF;
    bad[bad_len++] = 0x00;
    bad[bad_len++] = 0x02;
    bad[bad_len++] = 0x01;
    bad[bad_len++] = 0x02;
    memcpy(bad + bad_len, "EOF", 3);
    bad_len += 3;
    g_assert_false(
        xgrid_mods_apply_ips(bad, bad_len, xbe, sizeof(xbe), why, sizeof(why)));
    g_assert_cmpmem(xbe, sizeof(xbe), original, sizeof(original));
}

static uint32_t test_crc32(const uint8_t *data, size_t size)
{
    uint32_t crc = 0xFFFFFFFFu;

    for (size_t i = 0; i < size; i++) {
        crc ^= data[i];
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 1u) ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
    }
    return crc ^ 0xFFFFFFFFu;
}

static bool apply_jmp_in_place(const char *path, uint8_t *xbe, size_t xbe_len,
                               const uint8_t *original, size_t original_len,
                               uint32_t title_id, uint32_t game_region,
                               char *why, size_t why_size)
{
    uint8_t *out = NULL;
    size_t out_len = 0;
    bool ok = xgrid_mods_apply_jmp(path, xbe, xbe_len, original, original_len,
                                   title_id, game_region, &out, &out_len, why,
                                   why_size);

    if (ok) {
        g_assert_cmpuint(out_len, ==, xbe_len);
        memcpy(xbe, out, xbe_len);
    }
    g_free(out);
    return ok;
}

static void test_jmp_patch(void)
{
    char *root = g_dir_make_tmp("xgrid-jmp-XXXXXX", NULL);
    char *path = g_build_filename(root, "test.jmp", NULL);
    uint8_t xbe[TEST_XBE_SIZE];
    uint8_t original[TEST_XBE_SIZE];
    char why[256] = "";

    g_assert_nonnull(root);
    build_xbe(xbe, sizeof(xbe), TEST_TITLE_ID, TEST_XBE_VERSION, 1u, 0);
    memcpy(original, xbe, sizeof(xbe));

    char text[1024];
    snprintf(text, sizeof(text),
             "# test patch\n"
             "version=4D530004 (Test) {%08X}\n"
             "region=NTSC\n"
             "# find record\n"
             "AA BB\n"
             "CC DD\n"
             "# offset record\n"
             "00000420: 98 76\n"
             "# disabled record\n"
             "# [-]\n"
             "00000430: FF\n",
             test_crc32(xbe, sizeof(xbe)));
    write_text(path, text);

    g_assert_cmphex(xgrid_mods_jmp_title(path), ==, TEST_TITLE_ID);
    g_assert_true(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u, why,
                                       sizeof(why)));
    g_assert_cmphex(xbe[0x410], ==, 0xCC);
    g_assert_cmphex(xbe[0x411], ==, 0xDD);
    g_assert_cmphex(xbe[0x420], ==, 0x98);
    g_assert_cmphex(xbe[0x421], ==, 0x76);
    g_assert_cmphex(xbe[0x430], ==, original[0x430]);

    memcpy(xbe, original, sizeof(xbe));
    g_assert_false(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                        sizeof(original), 0x4D530005u, 1u, why,
                                        sizeof(why)));
    g_assert_cmpmem(xbe, sizeof(xbe), original, sizeof(original));

    write_text(path, "version=4D530004\n# [-]\nAPPEND: 00 01\n");
    memcpy(xbe, original, sizeof(xbe));
    g_assert_false(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                        sizeof(original), TEST_TITLE_ID, 1u,
                                        why, sizeof(why)));

    uint8_t *appended = NULL;
    size_t appended_len = 0;
    write_text(path, "version=4D530004\nAPPEND: 00 01\n");
    g_assert_true(xgrid_mods_apply_jmp(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u,
                                       &appended, &appended_len, why,
                                       sizeof(why)));
    g_assert_cmpuint(appended_len, ==, sizeof(xbe) + 2);
    g_assert_cmpmem(appended, sizeof(xbe), original, sizeof(xbe));
    g_assert_cmphex(appended[sizeof(xbe)], ==, 0x00);
    g_assert_cmphex(appended[sizeof(xbe) + 1], ==, 0x01);
    g_free(appended);
    appended = NULL;

    /*
     * APPEND grows the executable at its current end; later records see the
     * appended bytes, including find records and offset records.
     */
    write_text(path,
               "version=4D530004\n"
               "APPEND: 11 22 33 44\n"
               "00001200: AA BB\n"
               "33 44\n"
               "55 66\n");
    g_assert_true(xgrid_mods_apply_jmp(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u,
                                       &appended, &appended_len, why,
                                       sizeof(why)));
    g_assert_cmpuint(appended_len, ==, sizeof(xbe) + 4);
    g_assert_cmpmem(appended, sizeof(xbe), original, sizeof(xbe));
    g_assert_cmphex(appended[0x1200], ==, 0xAA);
    g_assert_cmphex(appended[0x1201], ==, 0xBB);
    g_assert_cmphex(appended[0x1202], ==, 0x55);
    g_assert_cmphex(appended[0x1203], ==, 0x66);
    g_free(appended);

    /* A second APPEND adds after the first one, keeping both. */
    write_text(path,
               "version=4D530004\n"
               "APPEND: 01\n"
               "APPEND: 02 03\n");
    g_assert_true(xgrid_mods_apply_jmp(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u,
                                       &appended, &appended_len, why,
                                       sizeof(why)));
    g_assert_cmpuint(appended_len, ==, sizeof(xbe) + 3);
    g_assert_cmphex(appended[sizeof(xbe)], ==, 0x01);
    g_assert_cmphex(appended[sizeof(xbe) + 1], ==, 0x02);
    g_assert_cmphex(appended[sizeof(xbe) + 2], ==, 0x03);
    g_free(appended);

    /*
     * A later patch writes the current executable, so it can override or
     * revert bytes an earlier patch changed, and find records see the current
     * bytes.
     */
    memcpy(xbe, original, sizeof(xbe));
    write_text(path, "version=4D530004\n00000420: 98 76\n");
    g_assert_true(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u, why,
                                       sizeof(why)));
    g_assert_cmphex(xbe[0x420], ==, 0x98);
    g_assert_cmphex(xbe[0x421], ==, 0x76);
    write_text(path,
               "version=4D530004\n"
               "98 76\n"
               "11 22\n"
               "00000420: 03 04\n");
    g_assert_true(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u, why,
                                       sizeof(why)));
    g_assert_cmphex(xbe[0x420], ==, 0x03);
    g_assert_cmphex(xbe[0x421], ==, 0x04);
    snprintf(text, sizeof(text), "version=4D530004\n00000420: %02X %02X\n",
             original[0x420], original[0x421]);
    write_text(path, text);
    g_assert_true(apply_jmp_in_place(path, xbe, sizeof(xbe), original,
                                       sizeof(original), TEST_TITLE_ID, 1u, why,
                                       sizeof(why)));
    g_assert_cmphex(xbe[0x420], ==, original[0x420]);
    g_assert_cmphex(xbe[0x421], ==, original[0x421]);

    g_free(path);
    remove_tree(root);
    g_free(root);
}

static void test_jmp_append_overlay(void)
{
    char *root = g_dir_make_tmp("xgrid-jmp-append-XXXXXX", NULL);
    char *mods = g_build_filename(root, "mods", NULL);
    char *title_dir = g_build_filename(mods, "4D530004.1", NULL);
    char *jmp_path = g_build_filename(title_dir, "append.jmp", NULL);

    g_assert_nonnull(root);
    g_assert_cmpint(g_mkdir_with_parents(title_dir, 0755), ==, 0);

    uint8_t xbe[TEST_XBE_SIZE];
    build_xbe(xbe, sizeof(xbe), TEST_TITLE_ID, TEST_XBE_VERSION, 1u, 0);

    char text[256];
    snprintf(text, sizeof(text),
             "version=4D530004 {%08X}\n"
             "APPEND: AA BB CC DD\n",
             test_crc32(xbe, sizeof(xbe)));
    write_text(jmp_path, text);

    const uint8_t base_keep[] = "OLD";
    size_t base_size = 0;
    uint8_t *volume = build_base_volume(xbe, sizeof(xbe), base_keep,
                                        sizeof(base_keep), &base_size);
    TestStream stream = {
        .data = volume,
        .size = base_size,
    };
    XGridModImage *image = NULL;
    Error *err = NULL;
    g_assert_true(xgrid_mod_image_open(test_stream_read, &stream, base_size,
                                       mods, &image, &err));
    g_assert_null(err);
    g_assert_nonnull(image);

    TestEntries root_entries;
    g_assert_true(browse_overlay(image, NULL, 0, &root_entries));
    int default_index = find_entry(&root_entries, "default.xbe");
    g_assert_true(default_index >= 0);
    g_assert_cmpuint(root_entries.items[default_index].size, ==,
                     TEST_XBE_SIZE + 4);

    uint8_t *out = g_malloc(TEST_XBE_SIZE + 4);
    g_assert_true(mod_stream_read(
        image, (uint64_t)root_entries.items[default_index].start * 2048, out,
        TEST_XBE_SIZE + 4));
    g_assert_cmpmem(out, TEST_XBE_SIZE, xbe, TEST_XBE_SIZE);
    g_assert_cmphex(out[TEST_XBE_SIZE], ==, 0xAA);
    g_assert_cmphex(out[TEST_XBE_SIZE + 1], ==, 0xBB);
    g_assert_cmphex(out[TEST_XBE_SIZE + 2], ==, 0xCC);
    g_assert_cmphex(out[TEST_XBE_SIZE + 3], ==, 0xDD);
    g_free(out);

    xgrid_mod_image_close(image);
    g_free(volume);
    g_free(jmp_path);
    g_free(title_dir);
    g_free(mods);
    remove_tree(root);
    g_free(root);
}

static void test_root_jmp_filter(void)
{
    char *root = g_dir_make_tmp("xgrid-jmp-filter-XXXXXX", NULL);
    char *mods = g_build_filename(root, "mods", NULL);
    char *this_jmp = g_build_filename(mods, "for-this.jmp", NULL);
    char *other_jmp = g_build_filename(mods, "for-other.jmp", NULL);
    char *unnamed_jmp = g_build_filename(mods, "unnamed.jmp", NULL);

    g_assert_nonnull(root);
    g_assert_cmpint(g_mkdir_with_parents(mods, 0755), ==, 0);
    write_text(this_jmp, "version=4D530004\n00000420: 01\n");
    write_text(other_jmp, "version=4D530005\n00000420: 01\n");
    write_text(unnamed_jmp, "00000420: 01\n");

    XGridModsPlan *plan = NULL;
    g_assert_true(xgrid_mods_plan_build(mods, TEST_TITLE_ID, TEST_XBE_VERSION,
                                        1u, &plan));
    g_assert_cmpuint(xgrid_mods_plan_patch_count(plan), ==, 1u);
    const XGridModPatchOp *op = xgrid_mods_plan_patch(plan, 0);
    g_assert_nonnull(op);
    g_assert_cmpstr(op->label, ==, "for-this");
    g_assert_cmpstr(op->disc_path, ==, "default.xbe");
    xgrid_mods_plan_free(plan);

    g_free(unnamed_jmp);
    g_free(other_jmp);
    g_free(this_jmp);
    g_free(mods);
    remove_tree(root);
    g_free(root);
}

static void test_mod_txt_refresh(void)
{
    char *root = g_dir_make_tmp("xgrid-refresh-XXXXXX", NULL);
    char *mods = g_build_filename(root, "mods", NULL);
    char *title_dir = g_build_filename(mods, "4D530004.1", NULL);
    char *mod_a = g_build_filename(title_dir, "a120", NULL);
    char *mod_b = g_build_filename(title_dir, "b180", NULL);
    char *mod_c = g_build_filename(title_dir, "cbad", NULL);

    g_assert_nonnull(root);
    g_assert_cmpint(g_mkdir_with_parents(mod_a, 0755), ==, 0);
    g_assert_cmpint(g_mkdir_with_parents(mod_b, 0755), ==, 0);
    g_assert_cmpint(g_mkdir_with_parents(mod_c, 0755), ==, 0);

    char *path = g_build_filename(mod_a, "mod.txt", NULL);
    write_text(path, "name: A\nrefresh: 120\n");
    g_free(path);
    path = g_build_filename(mod_b, "mod.txt", NULL);
    write_text(path, "refresh: 180\nrefresh: 100\n");
    g_free(path);
    path = g_build_filename(mod_c, "mod.txt", NULL);
    write_text(path,
               "refresh: 5\n"
               "refresh: 999\n"
               "refresh: 30x\n"
               "\n"
               "[default.xbe]\n"
               "refresh: 240\n");
    g_free(path);

    XGridModsPlan *plan = NULL;
    g_assert_true(xgrid_mods_plan_build(mods, TEST_TITLE_ID, TEST_XBE_VERSION,
                                        1u, &plan));
    /* The highest valid header wins; invalid values and section lines are
     * ignored. */
    g_assert_cmpuint(xgrid_mods_plan_refresh_hz(plan), ==, 180);
    xgrid_mods_plan_free(plan);

    g_free(mod_c);
    g_free(mod_b);
    g_free(mod_a);
    g_free(title_dir);
    g_free(mods);
    remove_tree(root);
    g_free(root);
}

static void test_plan_and_overlay(void)
{
    char *root = g_dir_make_tmp("xgrid-mods-XXXXXX", NULL);
    char *mods = g_build_filename(root, "mods", NULL);
    char *title_dir = g_build_filename(mods, "4D530004.1", NULL);
    char *ips_path = g_build_filename(title_dir, "ipsfix.ips", NULL);
    char *mod_dir = g_build_filename(title_dir, "mymod", NULL);
    char *mod_txt = g_build_filename(mod_dir, "mod.txt", NULL);
    char *files_dir = g_build_filename(mod_dir, "files", NULL);
    char *new_file = g_build_filename(files_dir, "NEW", "info.txt", NULL);
    char *keep_file = g_build_filename(files_dir, "DATA", "keep.bin", NULL);
    char *conflict_dir = g_build_filename(files_dir, "default.xbe", NULL);
    char *conflict_file =
        g_build_filename(conflict_dir, "inner.txt", NULL);

    g_assert_nonnull(root);
    uint8_t xbe[TEST_XBE_SIZE];
    build_xbe(xbe, sizeof(xbe), TEST_TITLE_ID, TEST_XBE_VERSION, 1u, 0);

    uint8_t ips[24];
    size_t at = 0;
    memcpy(ips + at, "PATCH", 5);
    at += 5;
    ips[at++] = 0x00;
    ips[at++] = 0x04;
    ips[at++] = 0x30;
    ips[at++] = 0x00;
    ips[at++] = 0x02;
    ips[at++] = 0x55;
    ips[at++] = 0x66;
    memcpy(ips + at, "EOF", 3);
    at += 3;
    write_bytes(ips_path, ips, at);

    write_text(mod_txt, "name: Test overlay\n"
                        "description: test\n"
                        "author: XGrid\n"
                        "\n"
                        "[default.xbe]\n"
                        "0x00010410: AA BB -> CC DD\n"
                        "0x00010420: 03 04\n"
                        "\n"
                        "[$u\\default.xbe]\n"
                        "0x00010000: 00\n"
                        "\n"
                        "[bin\\other.xbe]\n"
                        "0x00010000: 11\n");
    write_text(new_file, "hello overlay");
    write_text(keep_file, "NEW-CONTENT-LONGER");
    g_assert_cmpint(g_mkdir_with_parents(conflict_dir, 0755), ==, 0);
    write_text(conflict_file, "conflicts with the root default.xbe file");

    XGridModsPlan *plan = NULL;
    g_assert_true(xgrid_mods_plan_build(mods, TEST_TITLE_ID, TEST_XBE_VERSION,
                                        1u, &plan));
    g_assert_nonnull(plan);
    g_assert_cmpuint(xgrid_mods_plan_file_count(plan), ==, 6u);
    g_assert_cmpuint(xgrid_mods_plan_patch_count(plan), ==, 4u);

    bool saw_new = false;
    bool saw_keep = false;
    for (size_t i = 0; i < xgrid_mods_plan_file_count(plan); i++) {
        const XGridModFileOp *op = xgrid_mods_plan_file(plan, i);
        if (op->kind == XGRID_MOD_FILE_REPLACE &&
            g_strcmp0(op->disc_path, "NEW/info.txt") == 0) {
            saw_new = true;
        }
        if (op->kind == XGRID_MOD_FILE_REPLACE &&
            g_strcmp0(op->disc_path, "DATA/keep.bin") == 0) {
            saw_keep = true;
        }
    }
    g_assert_true(saw_new);
    g_assert_true(saw_keep);

    const uint8_t base_keep[] = "OLD";
    size_t base_size = 0;
    uint8_t *volume = build_base_volume(xbe, sizeof(xbe), base_keep,
                                        sizeof(base_keep), &base_size);
    TestStream stream = {
        .data = volume,
        .size = base_size,
    };

    XGridModImage *image = NULL;
    Error *err = NULL;
    g_assert_true(xgrid_mod_image_open(test_stream_read, &stream, base_size,
                                       mods, &image, &err));
    g_assert_null(err);
    g_assert_nonnull(image);
    uint64_t overlay_size = xgrid_mod_image_size(image);
    g_assert_true(overlay_size > 0);

    TestEntries root_entries;
    g_assert_true(browse_overlay(image, NULL, 0, &root_entries));
    int default_index = find_entry(&root_entries, "default.xbe");
    int data_index = find_entry(&root_entries, "DATA");
    int new_index = find_entry(&root_entries, "NEW");
    g_assert_true(default_index >= 0);
    g_assert_true(data_index >= 0);
    g_assert_true(new_index >= 0);
    g_assert_true(root_entries.items[new_index].is_directory);

    TestEntries data_entries;
    int32_t data_path[1] = { data_index };
    g_assert_true(browse_overlay(image, data_path, 1, &data_entries));
    int keep_index = find_entry(&data_entries, "keep.bin");
    g_assert_true(keep_index >= 0);
    g_assert_cmpuint(data_entries.items[keep_index].size, ==,
                     strlen("NEW-CONTENT-LONGER"));

    uint8_t keep_data[64] = "";
    g_assert_true(mod_stream_read(
        image, (uint64_t)data_entries.items[keep_index].start * 2048, keep_data,
        strlen("NEW-CONTENT-LONGER")));
    g_assert_cmpmem(keep_data, strlen("NEW-CONTENT-LONGER"),
                    "NEW-CONTENT-LONGER", strlen("NEW-CONTENT-LONGER"));

    TestEntries new_entries;
    int32_t new_path[1] = { new_index };
    g_assert_true(browse_overlay(image, new_path, 1, &new_entries));
    int info_index = find_entry(&new_entries, "info.txt");
    g_assert_true(info_index >= 0);
    g_assert_cmpuint(new_entries.items[info_index].size, ==,
                     strlen("hello overlay"));

    uint8_t *xbe_out = g_malloc(TEST_XBE_SIZE);
    g_assert_true(mod_stream_read(
        image, (uint64_t)root_entries.items[default_index].start * 2048,
        xbe_out, TEST_XBE_SIZE));
    g_assert_cmphex(xbe_out[0x430], ==, 0x55);
    g_assert_cmphex(xbe_out[0x431], ==, 0x66);
    g_assert_cmphex(xbe_out[0x410], ==, 0xCC);
    g_assert_cmphex(xbe_out[0x411], ==, 0xDD);
    g_assert_cmphex(xbe_out[0x420], ==, 0x03);
    g_assert_cmphex(xbe_out[0x421], ==, 0x04);
    g_free(xbe_out);

    /* No matching mods leaves the image untouched. */
    XGridModImage *none = NULL;
    char *other = g_build_filename(root, "no-mods", NULL);
    g_assert_cmpint(g_mkdir_with_parents(other, 0755), ==, 0);
    g_assert_true(xgrid_mod_image_open(test_stream_read, &stream, base_size,
                                       other, &none, &err));
    g_assert_null(err);
    g_assert_null(none);

    XGridModImage *missing = NULL;
    char *missing_dir = g_build_filename(root, "does-not-exist", NULL);
    g_assert_true(xgrid_mod_image_open(test_stream_read, &stream, base_size,
                                       missing_dir, &missing, &err));
    g_assert_null(err);
    g_assert_null(missing);
    g_free(missing_dir);

    g_free(other);
    xgrid_mod_image_close(image);
    g_free(volume);
    xgrid_mods_plan_free(plan);
    g_free(keep_file);
    g_free(new_file);
    g_free(conflict_file);
    g_free(conflict_dir);
    g_free(files_dir);
    g_free(mod_txt);
    g_free(mod_dir);
    g_free(ips_path);
    g_free(title_dir);
    g_free(mods);
    remove_tree(root);
    g_free(root);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/mods/xbe-identity-line",
                    test_xbe_identity_and_line_patch);
    g_test_add_func("/xgrid/mods/ips", test_ips_patch);
    g_test_add_func("/xgrid/mods/jmp", test_jmp_patch);
    g_test_add_func("/xgrid/mods/jmp-append-overlay", test_jmp_append_overlay);
    g_test_add_func("/xgrid/mods/root-jmp-filter", test_root_jmp_filter);
    g_test_add_func("/xgrid/mods/mod-txt-refresh", test_mod_txt_refresh);
    g_test_add_func("/xgrid/mods/plan-overlay", test_plan_and_overlay);
    return g_test_run();
}
