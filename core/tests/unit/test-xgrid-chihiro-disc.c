/*
 * XGrid Chihiro source mount tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Builds synthetic Redump cue/bin, MAME CHD and XBOXOG ISO sources and checks
 * that the core module probes, decrypts and mounts them directly into a DIMM
 * buffer, including key ZIP .data/.pic entries and ZIP-wrapped sources.
 */

#include "qemu/osdep.h"

#include <glib/gstdio.h>

#ifndef MINIZ_NO_ZLIB_COMPATIBLE_NAMES
#define MINIZ_NO_ZLIB_COMPATIBLE_NAMES
#endif
#include "miniz.h"

#include "../../xgrid-core/chihiro/xgrid-chihiro-disc.h"

#define TEST_ISO_SECTOR 2048u
#define TEST_RAW_SECTOR 2352u
#define TEST_GD_OFFSET 45000u
#define TEST_FATX_SIZE 64u
#define TEST_MIB (1024u * 1024u)

static const uint8_t test_key[8] = {
    0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0,
};

static const char test_cipher_hex[] =
    "180FA0DC7BEA343EB5A29173DD9ED471"
    "A6C8CEC8A988CECF930099B59C428C15"
    "14FEA74D9524A58326F87FD3F21170E1"
    "85C45AB45DD058253AA96AAC8E101CFB";

static void put16le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static uint32_t get16le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8);
}

static uint32_t get32le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void put32be(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)(value >> 24);
    p[1] = (uint8_t)(value >> 16);
    p[2] = (uint8_t)(value >> 8);
    p[3] = (uint8_t)value;
}

static void put64be(uint8_t *p, uint64_t value)
{
    for (unsigned i = 0; i < 8; i++) {
        p[i] = (uint8_t)(value >> ((7 - i) * 8));
    }
}

static void remove_directory_files(const char *directory)
{
    GDir *dir = g_dir_open(directory, 0, NULL);
    const char *name;

    if (dir != NULL) {
        while ((name = g_dir_read_name(dir)) != NULL) {
            g_autofree char *path = g_build_filename(directory, name, NULL);
            g_remove(path);
        }
        g_dir_close(dir);
    }
    g_rmdir(directory);
}

static void build_plaintext(uint8_t *plain, size_t size)
{
    g_assert_cmpuint(size, ==, TEST_FATX_SIZE);
    memset(plain, 0, size);
    memcpy(plain, "FATX", 4);
    for (size_t i = 4; i < size; i++) {
        plain[i] = (uint8_t)(i * 7);
    }
}

static void decode_cipher(uint8_t *cipher, size_t size)
{
    static const char digits[] = "0123456789ABCDEF";
    size_t length = strlen(test_cipher_hex);

    g_assert_cmpuint(length, ==, size * 2);
    for (size_t i = 0; i < size; i++) {
        const char *hi = strchr(digits, test_cipher_hex[i * 2]);
        const char *lo = strchr(digits, test_cipher_hex[i * 2 + 1]);
        g_assert_nonnull(hi);
        g_assert_nonnull(lo);
        cipher[i] = (uint8_t)(((hi - digits) << 4) | (lo - digits));
    }
}

static bool write_zip_member(const char *path, const char *name,
                             const uint8_t *data, size_t size)
{
    mz_zip_archive zip;
    bool ok;

    memset(&zip, 0, sizeof(zip));
    if (!mz_zip_writer_init_file(&zip, path, 0)) {
        return false;
    }
    ok = mz_zip_writer_add_mem(&zip, name, data, size, MZ_DEFAULT_LEVEL) &&
         mz_zip_writer_finalize_archive(&zip);
    if (!mz_zip_writer_end(&zip)) {
        ok = false;
    }
    return ok;
}

static bool write_zip_two(const char *path, const char *name_a,
                          const uint8_t *data_a, size_t size_a,
                          const char *name_b, const uint8_t *data_b,
                          size_t size_b)
{
    mz_zip_archive zip;
    bool ok;

    memset(&zip, 0, sizeof(zip));
    if (!mz_zip_writer_init_file(&zip, path, 0)) {
        return false;
    }
    ok = mz_zip_writer_add_mem(&zip, name_a, data_a, size_a,
                               MZ_DEFAULT_LEVEL) &&
         mz_zip_writer_add_mem(&zip, name_b, data_b, size_b,
                               MZ_DEFAULT_LEVEL) &&
         mz_zip_writer_finalize_archive(&zip);
    if (!mz_zip_writer_end(&zip)) {
        ok = false;
    }
    return ok;
}

static void build_data_key_response(uint8_t response[80], const char *loader,
                                    const uint8_t key[8])
{
    memset(response, 0, 80);
    strncpy((char *)response + 33, loader, 7);
    memcpy(response + 49, key, 7);
    response[41] = key[7];
}

static void write_key_zip(const char *path, const char *loader,
                          const uint8_t key[8])
{
    uint8_t response[80];
    build_data_key_response(response, loader, key);
    g_assert_true(write_zip_member(path, "test.data", response,
                                   sizeof(response)));
}

static void write_pic_key_zip(const char *path, const char *loader,
                              const uint8_t key[8])
{
    static const size_t offsets[10] = {
        0x6E0, 0x6BC, 0x6AA, 0x7DE, 0x7BE,
        0x79E, 0x77E, 0x698, 0x686, 0x674,
    };
    uint8_t response[80];
    uint8_t data[0x4000 + 16];

    build_data_key_response(response, loader, key);
    memset(data, 0, sizeof(data));
    for (size_t i = 0; i < 10; i++) {
        for (size_t j = 0; j < 8; j++) {
            data[offsets[i] + j * 2] = response[i * 8 + j];
        }
    }
    data[sizeof(data) - 1] = 0xFF;
    g_assert_true(write_zip_member(path, "317-0398-com.pic", data,
                                   sizeof(data)));
}

static size_t write_dir_record(uint8_t *sector, size_t offset, uint32_t lba,
                               uint32_t size, uint8_t flags,
                               const uint8_t *name, size_t name_length)
{
    size_t length = 33 + name_length;
    if ((length & 1) != 0) {
        length++;
    }
    sector[offset] = (uint8_t)length;
    put32le(sector + offset + 2, lba);
    put32le(sector + offset + 10, size);
    sector[offset + 25] = flags;
    sector[offset + 32] = (uint8_t)name_length;
    memcpy(sector + offset + 33, name, name_length);
    return length;
}

static void write_raw_iso_sector(uint8_t *track, uint32_t index,
                                 const uint8_t *sector)
{
    memcpy(track + (size_t)index * TEST_RAW_SECTOR + 16, sector,
           TEST_ISO_SECTOR);
}

static void build_gd_track(uint8_t **track_out, size_t *size_out,
                           uint32_t base_lba, bool with_loader)
{
    uint8_t *track = g_malloc0(32 * TEST_RAW_SECTOR);
    uint8_t sector[TEST_ISO_SECTOR];
    uint8_t loader[0xE0];
    uint8_t cipher[TEST_FATX_SIZE];
    size_t offset;

    memset(sector, 0, sizeof(sector));
    sector[0] = 0x01;
    memcpy(sector + 1, "CD001", 5);
    sector[6] = 0x01;
    (void)write_dir_record(sector, 156, base_lba + 17, TEST_ISO_SECTOR, 0x02,
                           (const uint8_t[]){ 0 }, 1);
    write_raw_iso_sector(track, 16, sector);

    memset(sector, 0, sizeof(sector));
    offset = 0;
    offset += write_dir_record(sector, offset, base_lba + 17,
                               TEST_ISO_SECTOR, 0x02,
                               (const uint8_t[]){ 0 }, 1);
    offset += write_dir_record(sector, offset, base_lba + 17,
                               TEST_ISO_SECTOR, 0x02,
                               (const uint8_t[]){ 1 }, 1);
    if (with_loader) {
        offset += write_dir_record(sector, offset, base_lba + 18, 0xE0, 0,
                                   (const uint8_t *)"L.BIN", 5);
    }
    offset += write_dir_record(sector, offset, base_lba + 19, TEST_FATX_SIZE,
                               0, (const uint8_t *)"GAME.BIN", 8);
    write_raw_iso_sector(track, 17, sector);

    memset(loader, 0, sizeof(loader));
    memcpy(loader + 0xC0, "GAME.BIN", 8);
    memset(sector, 0, sizeof(sector));
    memcpy(sector, loader, sizeof(loader));
    write_raw_iso_sector(track, 18, sector);

    decode_cipher(cipher, sizeof(cipher));
    memset(sector, 0, sizeof(sector));
    memcpy(sector, cipher, sizeof(cipher));
    write_raw_iso_sector(track, 19, sector);

    *track_out = track;
    *size_out = 32 * TEST_RAW_SECTOR;
}

static void build_plaintext_cue_fixture(const char *directory,
                                        const char *track_name,
                                        const char *cue_name,
                                        uint8_t **track_out,
                                        size_t *track_size)
{
    uint8_t *track;
    size_t track_length;
    g_autofree char *track_path = g_build_filename(directory, track_name, NULL);
    g_autofree char *cue_path = g_build_filename(directory, cue_name, NULL);
    g_autofree char *cue = g_strdup_printf(
        "FILE \"%s\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n",
        track_name);

    build_gd_track(&track, &track_length, TEST_GD_OFFSET, true);
    g_assert_true(g_file_set_contents(track_path, (const char *)track,
                                      track_length, NULL));
    g_assert_true(g_file_set_contents(cue_path, cue, -1, NULL));
    *track_out = track;
    *track_size = track_length;
}

static void test_source_detection(void)
{
    g_assert_true(xgrid_chihiro_disc_is_source("game.cue"));
    g_assert_true(xgrid_chihiro_disc_is_source("game.CHD"));
    g_assert_true(xgrid_chihiro_disc_is_source("game.zip"));
    g_assert_true(xgrid_chihiro_disc_is_source("game.iso"));
    g_assert_true(xgrid_chihiro_disc_is_source("game.xiso"));
    g_assert_false(xgrid_chihiro_disc_is_source("game.bin"));
    g_assert_false(xgrid_chihiro_disc_is_source("dir/game.rar"));
    g_assert_false(xgrid_chihiro_disc_is_source(NULL));
}

static void test_cue_redump_mount(void)
{
    g_autofree char *directory = g_dir_make_tmp("xgrid-chihiro-cue-XXXXXX", NULL);
    g_autofree char *key_zip = g_build_filename(directory, "key.zip", NULL);
    g_autofree char *zip_path = g_build_filename(directory, "source.zip", NULL);
    g_autofree char *cue_zip_path =
        g_build_filename(directory, "nested.zip", NULL);
    g_autofree char *track_path =
        g_build_filename(directory, "track03.bin", NULL);
    g_autofree char *cue_path = g_build_filename(directory, "game.cue", NULL);
    g_autofree char *cue_zip_text = g_strdup(
        "FILE \"track03.bin\" BINARY\n  TRACK 01 MODE1/2352\n"
        "    INDEX 01 00:00:00\n");
    g_autofree char *nested_cue_text = g_strdup(
        "FILE \"track03.bin\" BINARY\n  TRACK 01 MODE1/2352\n"
        "    INDEX 01 00:00:00\n");
    uint8_t *track = NULL;
    size_t track_size = 0;
    uint8_t plain[TEST_FATX_SIZE];
    uint8_t destination[TEST_FATX_SIZE];
    XGridChihiroDiscInfo info;
    char error[256];
    g_autofree char *bad_key_zip = g_build_filename(directory, "bad.zip", NULL);
    uint8_t bad_key[8];

    g_assert_nonnull(directory);
    write_key_zip(key_zip, "L.BIN", test_key);
    build_plaintext_cue_fixture(directory, "track03.bin", "game.cue", &track,
                                &track_size);
    (void)track_path;
    (void)cue_path;

    if (!xgrid_chihiro_disc_probe(cue_path, key_zip, &info, error,
                                  sizeof(error))) {
        g_error("cue probe failed: %s", error);
    }
    g_assert_cmpuint(info.image_bytes, ==, TEST_FATX_SIZE);
    g_assert_cmpuint(info.dimm_bytes, ==, 128 * TEST_MIB);
    g_assert_cmpstr(info.loader, ==, "L.BIN");
    g_assert_cmpstr(info.fatx_name, ==, "GAME.BIN");
    g_assert_true(g_strstr_len(info.key_source, -1, "key.zip") != NULL);

    build_plaintext(plain, sizeof(plain));
    memset(destination, 0xAA, sizeof(destination));
    g_assert_true(xgrid_chihiro_disc_mount(cue_path, key_zip, destination,
                                           sizeof(destination), &info, error,
                                           sizeof(error)));
    g_assert_cmpmem(destination, sizeof(destination), plain, sizeof(plain));

    /* Wrong key: decrypts to non-FATX and must be refused. */
    memcpy(bad_key, test_key, sizeof(bad_key));
    bad_key[0] ^= 0xFF;
    write_key_zip(bad_key_zip, "L.BIN", bad_key);
    g_assert_false(xgrid_chihiro_disc_mount(cue_path, bad_key_zip, destination,
                                            sizeof(destination), &info, error,
                                            sizeof(error)));
    g_assert_true(g_strstr_len(error, -1, "FATX") != NULL);

    /* A missing key is refused before decrypting. */
    g_assert_false(xgrid_chihiro_disc_probe(cue_path, NULL, &info, error,
                                            sizeof(error)));
    g_assert_true(g_strstr_len(error, -1, "key") != NULL);

    /* ZIP wrapping cue + track, including a nested cue folder. */
    g_assert_true(write_zip_two(zip_path, "game.cue",
                                (const uint8_t *)cue_zip_text,
                                strlen(cue_zip_text), "track03.bin", track,
                                track_size));
    g_assert_true(xgrid_chihiro_disc_mount(zip_path, key_zip, destination,
                                           sizeof(destination), &info, error,
                                           sizeof(error)));
    g_assert_cmpmem(destination, sizeof(destination), plain, sizeof(plain));

    g_assert_true(write_zip_two(cue_zip_path, "folder/game.cue",
                                (const uint8_t *)nested_cue_text,
                                strlen(nested_cue_text),
                                "folder/track03.bin", track, track_size));
    g_assert_true(xgrid_chihiro_disc_mount(cue_zip_path, key_zip, destination,
                                           sizeof(destination), &info, error,
                                           sizeof(error)));
    g_assert_cmpmem(destination, sizeof(destination), plain, sizeof(plain));

    g_free(track);
    remove_directory_files(directory);
}

static void test_pic_key_mount(void)
{
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-chihiro-pic-XXXXXX", NULL);
    g_autofree char *key_zip = g_build_filename(directory, "pic.zip", NULL);
    g_autofree char *cue_path = g_build_filename(directory, "game.cue", NULL);
    uint8_t *track = NULL;
    size_t track_size = 0;
    uint8_t plain[TEST_FATX_SIZE];
    uint8_t destination[TEST_FATX_SIZE];
    XGridChihiroDiscInfo info;
    char error[256];

    g_assert_nonnull(directory);
    write_pic_key_zip(key_zip, "L.BIN", test_key);
    build_plaintext_cue_fixture(directory, "track03.bin", "game.cue", &track,
                                &track_size);
    build_plaintext(plain, sizeof(plain));
    g_assert_true(xgrid_chihiro_disc_mount(cue_path, key_zip, destination,
                                           sizeof(destination), &info, error,
                                           sizeof(error)));
    g_assert_cmpmem(destination, sizeof(destination), plain, sizeof(plain));
    g_assert_true(g_strstr_len(info.key_source, -1, ".pic") != NULL);

    g_free(track);
    remove_directory_files(directory);
}

static void write_chd_fixture(const char *path)
{
    const uint32_t frames1 = 10;
    const uint32_t frames2 = 32;
    const uint32_t start2 = 12;
    const uint32_t total_frames = 44;
    const uint32_t unit_bytes = 2448;
    const uint32_t frames_per_hunk = 8;
    const uint32_t hunk_bytes = unit_bytes * frames_per_hunk;
    const uint32_t hunk_count =
        (total_frames + frames_per_hunk - 1) / frames_per_hunk;
    const uint32_t data_start_hunk = 4;
    const uint32_t meta_offset = 256;
    uint8_t *image = g_malloc0((data_start_hunk + hunk_count) * hunk_bytes);
    uint8_t *track = NULL;
    size_t track_size = 0;
    char metadata1[128];
    char metadata2[128];
    int len1;
    int len2;
    uint32_t offset = meta_offset;

    build_gd_track(&track, &track_size, start2, true);
    memcpy(image, "MComprHD", 8);
    put32be(image + 8, 124);
    put32be(image + 12, 5);
    /* compressors[0..3] are zero: uncompressed v5 map */
    put64be(image + 32, (uint64_t)total_frames * unit_bytes);
    put64be(image + 40, 124);
    put64be(image + 48, meta_offset);
    put32be(image + 56, hunk_bytes);
    put32be(image + 60, unit_bytes);
    for (uint32_t i = 0; i < hunk_count; i++) {
        put32be(image + 124 + i * 4, data_start_hunk + i);
    }

    len1 = g_snprintf(metadata1, sizeof(metadata1),
                      "TRACK:1 TYPE:AUDIO SUBTYPE:NONE FRAMES:%u PREGAP:0 "
                      "PGTYPE:MODE1 PGSUB:NONE POSTGAP:0",
                      frames1) +
           1;
    len2 = g_snprintf(metadata2, sizeof(metadata2),
                      "TRACK:2 TYPE:MODE1_RAW SUBTYPE:NONE FRAMES:%u PREGAP:0 "
                      "PGTYPE:MODE1 PGSUB:NONE POSTGAP:0",
                      frames2) +
           1;
    memcpy(image + offset, "CHT2", 4);
    put32be(image + offset + 4, (uint32_t)len1);
    put64be(image + offset + 8, offset + 16 + len1);
    memcpy(image + offset + 16, metadata1, len1);
    offset += 16 + len1;
    memcpy(image + offset, "CHT2", 4);
    put32be(image + offset + 4, (uint32_t)len2);
    put64be(image + offset + 8, 0);
    memcpy(image + offset + 16, metadata2, len2);

    for (uint32_t i = 0; i < 32; i++) {
        uint32_t frame = start2 + i;
        uint32_t hunk = frame / frames_per_hunk;
        uint32_t within = frame % frames_per_hunk;
        uint8_t *destination = image +
                               (size_t)(data_start_hunk + hunk) * hunk_bytes +
                               (size_t)within * unit_bytes + 16;
        memcpy(destination, track + (size_t)i * TEST_RAW_SECTOR + 16,
               TEST_ISO_SECTOR);
    }
    g_assert_true(g_file_set_contents(path, (const char *)image,
                                      (gssize)(data_start_hunk + hunk_count) *
                                          hunk_bytes,
                                      NULL));
    g_free(image);
    g_free(track);
}

static void test_chd_mount(void)
{
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-chihiro-chd-XXXXXX", NULL);
    g_autofree char *key_zip = g_build_filename(directory, "key.zip", NULL);
    g_autofree char *chd_path = g_build_filename(directory, "game.chd", NULL);
    uint8_t plain[TEST_FATX_SIZE];
    uint8_t destination[TEST_FATX_SIZE];
    XGridChihiroDiscInfo info;
    char error[256];

    g_assert_nonnull(directory);
    write_key_zip(key_zip, "L.BIN", test_key);
    write_chd_fixture(chd_path);
    build_plaintext(plain, sizeof(plain));

    if (!xgrid_chihiro_disc_probe(chd_path, key_zip, &info, error,
                                  sizeof(error))) {
        g_error("chd probe failed: %s", error);
    }
    g_assert_cmpuint(info.image_bytes, ==, TEST_FATX_SIZE);
    if (!xgrid_chihiro_disc_mount(chd_path, key_zip, destination,
                                  sizeof(destination), &info, error,
                                  sizeof(error))) {
        g_error("chd mount failed: %s", error);
    }
    g_assert_cmpmem(destination, sizeof(destination), plain, sizeof(plain));

    remove_directory_files(directory);
}

static void add_xiso_entry(uint8_t *table, size_t *count, const char *name,
                           uint8_t attributes, uint32_t sector, uint32_t size)
{
    size_t offset = *count;
    size_t name_length = strlen(name);
    size_t entry_length = (14 + name_length + 3) & ~3u;

    memset(table + offset, 0, entry_length);
    put32le(table + offset + 4, sector);
    put32le(table + offset + 8, size);
    table[offset + 12] = attributes;
    table[offset + 13] = (uint8_t)name_length;
    memcpy(table + offset + 14, name, name_length);
    *count += entry_length;
}

static void link_xiso_chain(uint8_t *table, const size_t *offsets,
                            size_t count)
{
    for (size_t i = 0; i < count; i++) {
        uint16_t right = i + 1 < count
                             ? (uint16_t)(offsets[i + 1] / 4)
                             : 0xFFFF;
        put16le(table + offsets[i] + 2, right);
    }
}

static uint8_t *build_xiso(bool with_bootid)
{
    uint8_t *image = g_malloc0(40 * TEST_ISO_SECTOR);
    uint8_t *descriptor = image + 32 * TEST_ISO_SECTOR;
    uint8_t *root = image + 33 * TEST_ISO_SECTOR;
    uint8_t *media = image + 34 * TEST_ISO_SECTOR;
    uint8_t *boot = image + 35 * TEST_ISO_SECTOR;
    uint8_t *xbe = image + 36 * TEST_ISO_SECTOR;
    uint8_t *media_file = image + 37 * TEST_ISO_SECTOR;
    size_t offsets[4];
    size_t count = 0;
    size_t root_count = 0;
    size_t media_count = 0;

    memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
    memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
    put32le(descriptor + 0x14, 33);
    put32le(descriptor + 0x18, TEST_ISO_SECTOR);

    if (with_bootid) {
        offsets[count++] = root_count;
        add_xiso_entry(root, &root_count, "boot.id", 0x20, 35, 0xC0);
    }
    offsets[count++] = root_count;
    add_xiso_entry(root, &root_count, "game.xbe.bak", 0x20, 36, 0x100);
    offsets[count++] = root_count;
    add_xiso_entry(root, &root_count, "media", 0x10, 34, TEST_ISO_SECTOR);
    link_xiso_chain(root, offsets, count);

    offsets[media_count] = 0;
    add_xiso_entry(media, &media_count, "data.bin", 0x20, 37, 5);
    link_xiso_chain(media, offsets, 1);

    if (with_bootid) {
        memcpy(boot, "BTID", 4);
        memcpy(boot + 0x20, "XBAM", 4);
        memcpy(boot + 0x30, "TEST", 4);
        memcpy(boot + 0x80, "TEST GAME", 9);
        memcpy(boot + 0xA0, "\\game.xbe", 9);
    }
    memcpy(xbe, "XBEH", 4);
    memcpy(media_file, "HELLO", 5);
    return image;
}

struct fatx_volume {
    const uint8_t *image;
    uint64_t data_start;
    uint64_t entry_bytes;
};

static bool fatx_init_volume(const uint8_t *image, size_t image_size,
                             struct fatx_volume *volume)
{
    uint32_t cluster_sectors;
    uint64_t entries;

    if (image_size < 4096 || memcmp(image, "FATX", 4) != 0) {
        return false;
    }
    cluster_sectors = get32le(image + 8);
    if (cluster_sectors != 32 || get32le(image + 12) != 1) {
        return false;
    }
    entries = (image_size / 512 - 8) / cluster_sectors + 1;
    volume->image = image;
    volume->entry_bytes = entries < 0xFFF0 ? 2 : 4;
    volume->data_start = 4096 +
                         (((entries * volume->entry_bytes + 4095) / 4096) *
                          4096);
    return true;
}

static bool fatx_next_cluster(const struct fatx_volume *volume,
                              uint32_t cluster, uint32_t *next_out)
{
    uint32_t next;

    if (volume->entry_bytes == 2) {
        next = get16le(volume->image + 4096 + (uint64_t)cluster * 2);
        if (next == 0xFFFF || next == 0) {
            return false;
        }
    } else {
        next = get32le(volume->image + 4096 + (uint64_t)cluster * 4);
        if (next == 0xFFFFFFFFu || next == 0) {
            return false;
        }
    }
    *next_out = next;
    return true;
}

static const uint8_t *fatx_cluster_bytes(const struct fatx_volume *volume,
                                         uint32_t cluster)
{
    return volume->image + volume->data_start +
           ((uint64_t)cluster - 1) * 16384;
}

static const uint8_t *fatx_lookup(const struct fatx_volume *volume,
                                  uint32_t directory_cluster,
                                  const char *name)
{
    uint32_t cluster = directory_cluster;
    size_t name_length = strlen(name);

    for (;;) {
        const uint8_t *bytes = fatx_cluster_bytes(volume, cluster);
        for (size_t index = 0; index + 64 <= 16384; index += 64) {
            const uint8_t *candidate = bytes + index;
            if (candidate[0] == 0 || candidate[0] == 0xFF) {
                goto next_cluster;
            }
            if (candidate[0] == name_length &&
                g_ascii_strncasecmp((const char *)candidate + 2, name,
                                    name_length) == 0) {
                return candidate;
            }
        }
next_cluster:
        if (!fatx_next_cluster(volume, cluster, &cluster)) {
            return NULL;
        }
    }
}

static bool fatx_read_file(const uint8_t *image, size_t image_size,
                           const char *path, uint8_t *out, size_t out_size)
{
    struct fatx_volume volume;
    const uint8_t *entry;
    uint32_t directory;
    uint32_t first_cluster;
    uint32_t file_size;
    uint64_t copied = 0;
    g_auto(GStrv) parts = g_strsplit(path, "/", -1);

    if (!fatx_init_volume(image, image_size, &volume) ||
        parts[0] == NULL) {
        return false;
    }
    directory = 1;
    for (size_t i = 0; parts[i + 1] != NULL; i++) {
        entry = fatx_lookup(&volume, directory, parts[i]);
        if (entry == NULL || (entry[1] & 0x10) == 0) {
            return false;
        }
        directory = get32le(entry + 44);
    }
    entry = fatx_lookup(&volume, directory, parts[g_strv_length(parts) - 1]);
    if (entry == NULL || (entry[1] & 0x10) != 0) {
        return false;
    }
    first_cluster = get32le(entry + 44);
    file_size = get32le(entry + 48);
    if (file_size > out_size || first_cluster == 0) {
        return false;
    }
    while (copied < file_size) {
        size_t chunk = file_size - copied;
        if (chunk > 16384) {
            chunk = 16384;
        }
        memcpy(out + copied, fatx_cluster_bytes(&volume, first_cluster),
               chunk);
        copied += chunk;
        if (copied >= file_size) {
            break;
        }
        if (!fatx_next_cluster(&volume, first_cluster, &first_cluster)) {
            return false;
        }
    }
    return true;
}

static void test_xboxog_iso_mount(void)
{
    g_autofree char *directory =
        g_dir_make_tmp("xgrid-chihiro-xiso-XXXXXX", NULL);
    g_autofree char *iso_path = g_build_filename(directory, "game.iso", NULL);
    g_autofree char *bad_iso_path = g_build_filename(directory, "bad.iso", NULL);
    g_autofree char *zip_path = g_build_filename(directory, "game.zip", NULL);
    uint8_t *iso = build_xiso(true);
    uint8_t *bad_iso = build_xiso(false);
    uint8_t *destination = g_malloc0(112 * TEST_MIB);
    uint8_t file[256];
    XGridChihiroDiscInfo info;
    char error[256];

    g_assert_nonnull(directory);
    g_assert_true(g_file_set_contents(iso_path, (const char *)iso,
                                      40 * TEST_ISO_SECTOR, NULL));
    g_assert_true(g_file_set_contents(bad_iso_path, (const char *)bad_iso,
                                      40 * TEST_ISO_SECTOR, NULL));

    g_assert_true(xgrid_chihiro_disc_probe(iso_path, NULL, &info, error,
                                           sizeof(error)));
    g_assert_cmpuint(info.image_bytes, ==, 112 * TEST_MIB);
    g_assert_cmpuint(info.dimm_bytes, ==, 128 * TEST_MIB);
    g_assert_cmpstr(info.loader, ==, "game.xbe");
    g_assert_cmpstr(info.fatx_name, ==, "TEST");

    g_assert_true(xgrid_chihiro_disc_mount(iso_path, NULL, destination,
                                           112 * TEST_MIB, &info, error,
                                           sizeof(error)));
    g_assert_cmpstr(info.loader, ==, "game.xbe");
    g_assert_true(fatx_read_file(destination, 112 * TEST_MIB, "boot.id", file,
                                 sizeof(file)));
    g_assert_cmpmem(file, 4, "BTID", 4);
    g_assert_true(fatx_read_file(destination, 112 * TEST_MIB, "game.xbe", file,
                                 sizeof(file)));
    g_assert_cmpmem(file, 4, "XBEH", 4);
    g_assert_true(fatx_read_file(destination, 112 * TEST_MIB, "game.xbe.bak",
                                 file, sizeof(file)));
    g_assert_cmpmem(file, 4, "XBEH", 4);
    g_assert_true(fatx_read_file(destination, 112 * TEST_MIB,
                                 "media/data.bin", file, sizeof(file)));
    g_assert_cmpmem(file, 5, "HELLO", 5);

    /* The same XISO inside a ZIP, and the missing-boot.id refusal. */
    g_assert_true(write_zip_member(zip_path, "nested/game.iso", iso,
                                   40 * TEST_ISO_SECTOR));
    g_assert_true(xgrid_chihiro_disc_mount(zip_path, NULL, destination,
                                           112 * TEST_MIB, &info, error,
                                           sizeof(error)));
    g_assert_true(fatx_read_file(destination, 112 * TEST_MIB,
                                 "media/data.bin", file, sizeof(file)));
    g_assert_cmpmem(file, 5, "HELLO", 5);

    g_assert_false(xgrid_chihiro_disc_probe(bad_iso_path, NULL, &info, error,
                                            sizeof(error)));
    g_assert_true(g_strstr_len(error, -1, "boot.id") != NULL);

    g_free(destination);
    g_free(iso);
    g_free(bad_iso);
    remove_directory_files(directory);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/chihiro-disc/source-detection", test_source_detection);
    g_test_add_func("/xgrid/chihiro-disc/cue-redump", test_cue_redump_mount);
    g_test_add_func("/xgrid/chihiro-disc/pic-key", test_pic_key_mount);
    g_test_add_func("/xgrid/chihiro-disc/chd", test_chd_mount);
    g_test_add_func("/xgrid/chihiro-disc/xboxog-iso", test_xboxog_iso_mount);
    return g_test_run();
}
