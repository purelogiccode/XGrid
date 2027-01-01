/*
 * XGrid media probe tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/main-loop.h"
#include "block/block.h"
#include "system/block-backend.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/media/xgrid-media.h"

#define TEST_SECTOR 2048u
#define TEST_DESCRIPTOR_SECTOR 32u
#define TEST_ROOT_SECTOR 33u
#define TEST_XBE_SECTOR 40u
#define TEST_VOLUME_SECTORS 64u
#define TEST_VOLUME_SIZE (TEST_VOLUME_SECTORS * TEST_SECTOR)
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

typedef struct TestStream {
    uint64_t size;
    uint64_t base;
    uint8_t *data;
    size_t data_size;
} TestStream;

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

static void build_xbe(uint8_t *xbe, uint32_t title_id, const uint16_t *name,
                      size_t name_units, uint32_t region, uint32_t version,
                      uint32_t disc_number)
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
    for (size_t i = 0; i < name_units && i < 40; i++) {
        put_u16le(cert + TEST_XBE_CERT_OFFSET_TITLE_NAME + i * 2, name[i]);
    }
    put_u32le(cert + TEST_XBE_CERT_OFFSET_ALLOWED_MEDIA, 0x00000002u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_GAME_REGION, region);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_DISC_NUMBER, disc_number);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_VERSION, version);
}

static void build_ascii_name(uint16_t *units, const char *name)
{
    size_t length = strlen(name);

    for (size_t i = 0; i < length; i++) {
        units[i] = (uint8_t)name[i];
    }
    units[length] = 0;
}

static uint8_t *build_volume(const char *name, uint32_t title_id,
                             size_t *size)
{
    uint16_t units[64];
    uint8_t *volume = g_malloc0(TEST_VOLUME_SIZE);
    uint8_t *descriptor = volume + TEST_DESCRIPTOR_SECTOR * TEST_SECTOR;
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    uint8_t *entry = root;

    memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
    memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
    put_u32le(descriptor + 20, TEST_ROOT_SECTOR);
    put_u32le(descriptor + 24, TEST_SECTOR);

    build_ascii_name(units, name);
    put_u16le(entry, 0);
    put_u16le(entry + 2, 0);
    put_u32le(entry + 4, TEST_XBE_SECTOR);
    put_u32le(entry + 8, TEST_XBE_HEADERS_SIZE);
    entry[12] = 0;
    entry[13] = (uint8_t)strlen(name);
    memcpy(entry + 14, name, strlen(name));

    build_xbe(volume + TEST_XBE_SECTOR * TEST_SECTOR, title_id, units,
              strlen(name), 0x00000001u, 1, 0);

    *size = TEST_VOLUME_SIZE;
    return volume;
}

static bool test_stream_read(void *opaque, uint64_t offset, void *buffer,
                             size_t size)
{
    TestStream *stream = opaque;
    uint8_t *out = buffer;

    if (offset > stream->size || size > stream->size - offset) {
        return false;
    }

    for (size_t i = 0; i < size; i++) {
        uint64_t position = offset + i;

        if (position >= stream->base &&
            position - stream->base < stream->data_size) {
            out[i] = stream->data[position - stream->base];
        } else {
            out[i] = 0;
        }
    }

    return true;
}

#define TEST_BROWSE_DIR_SECTOR 44u
#define TEST_BROWSE_FILE_SECTOR 45u
#define TEST_BROWSE_TRACK_SECTOR 46u

static void put_directory_entry(uint8_t *entry, const char *name,
                                uint32_t start, uint32_t size,
                                uint8_t attributes, uint16_t left,
                                uint16_t right)
{
    put_u16le(entry, left);
    put_u16le(entry + 2, right);
    put_u32le(entry + 4, start);
    put_u32le(entry + 8, size);
    entry[12] = attributes;
    entry[13] = (uint8_t)strlen(name);
    memcpy(entry + 14, name, strlen(name));
}

static uint8_t *build_browse_volume(size_t *size)
{
    uint16_t units[64];
    uint8_t *volume = g_malloc0(TEST_VOLUME_SIZE);
    uint8_t *descriptor = volume + TEST_DESCRIPTOR_SECTOR * TEST_SECTOR;
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    uint8_t *directory = volume + TEST_BROWSE_DIR_SECTOR * TEST_SECTOR;

    memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
    memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
    put_u32le(descriptor + 20, TEST_ROOT_SECTOR);
    put_u32le(descriptor + 24, TEST_SECTOR);

    /*
     * In-order traversal is Media, Readme.txt, default.xbe. The left and right
     * fields are dword offsets, so the node at byte 48 is 12. Each entry starts
     * after the previous name, not just after its 14-byte header.
     */
    put_directory_entry(root, "Media", TEST_BROWSE_DIR_SECTOR, TEST_SECTOR,
                        0x10, 0, 5);
    put_directory_entry(root + 20, "default.xbe", TEST_XBE_SECTOR,
                        TEST_XBE_HEADERS_SIZE, 0, 12, 0);
    put_directory_entry(root + 48, "Readme.txt", TEST_BROWSE_FILE_SECTOR,
                        123, 0x20, 0, 0);

    put_directory_entry(directory, "track1.wma", TEST_BROWSE_TRACK_SECTOR,
                        456, 0x20, 0, 0);

    build_ascii_name(units, "default.xbe");
    build_xbe(volume + TEST_XBE_SECTOR * TEST_SECTOR, 0x4D530004u, units,
              strlen("default.xbe"), 0x00000001u, 1, 0);

    *size = TEST_VOLUME_SIZE;
    return volume;
}

typedef struct TestEntries {
    XGridMediaEntry items[16];
    size_t count;
} TestEntries;

static bool test_collect_entry(void *opaque, const XGridMediaEntry *entry)
{
    TestEntries *entries = opaque;

    if (entries->count < G_N_ELEMENTS(entries->items)) {
        entries->items[entries->count] = *entry;
    }
    entries->count++;
    return true;
}

static bool test_stop_after_one(void *opaque, const XGridMediaEntry *entry)
{
    size_t *count = opaque;

    (void)entry;
    (*count)++;
    return false;
}

static bool browse_volume(uint8_t *volume, size_t volume_size, uint64_t base,
                          const int32_t *indices, uint32_t depth,
                          XGridMediaListing *listing, TestEntries *entries,
                          char *error, size_t error_size)
{
    TestStream stream = {
        .size = base + volume_size,
        .base = base,
        .data = volume,
        .data_size = volume_size,
    };

    memset(entries, 0, sizeof(*entries));
    return xgrid_media_browse_stream(test_stream_read, &stream, stream.size,
                                     XGRID_MEDIA_FORMAT_ISO, indices, depth,
                                     test_collect_entry, entries, listing,
                                     error, error_size);
}

#define TEST_FATX_SECTORS 128u
#define TEST_FATX_VOLUME_SIZE (TEST_FATX_SECTORS * XGRID_MEDIA_FATX_SECTOR)
#define TEST_FATX_CLUSTER_SECTORS 4u
#define TEST_FATX_CLUSTER_BYTES \
    (TEST_FATX_CLUSTER_SECTORS * XGRID_MEDIA_FATX_SECTOR)
#define TEST_FATX_DATA_START 16u
#define TEST_FATX_ROOT_CLUSTER 1u
#define TEST_FATX_SAVE_DIR_CLUSTER 2u
#define TEST_FATX_SAVE_FILE_CLUSTER 3u
#define TEST_FATX_TRACK_FILE_CLUSTER 4u

static void put_fatx_entry(uint8_t *entry, const char *name, uint8_t attributes,
                           uint32_t start, uint32_t size)
{
    size_t length = strlen(name);

    entry[0] = (uint8_t)length;
    entry[1] = attributes;
    memcpy(entry + 2, name, length);
    put_u32le(entry + 44, start);
    put_u32le(entry + 48, size);
}

static void put_fatx_fat(uint8_t *fat, uint32_t cluster, uint16_t value)
{
    put_u16le(fat + cluster * 2, value);
}

static uint8_t *build_fatx_volume(size_t *size)
{
    uint8_t *volume = g_malloc0(TEST_FATX_VOLUME_SIZE);
    uint8_t *superblock = volume;
    uint8_t *fat = volume + XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS *
                                XGRID_MEDIA_FATX_SECTOR;
    uint8_t *root = volume + TEST_FATX_DATA_START * XGRID_MEDIA_FATX_SECTOR;
    uint8_t *save_directory = root + TEST_FATX_CLUSTER_BYTES;

    put_u32le(superblock, XGRID_MEDIA_FATX_MAGIC);
    put_u32le(superblock + 8, TEST_FATX_CLUSTER_SECTORS);

    put_fatx_fat(fat, 0, 0xFFF8u);
    put_fatx_fat(fat, TEST_FATX_ROOT_CLUSTER, 0xFFFFu);
    put_fatx_fat(fat, TEST_FATX_SAVE_DIR_CLUSTER, 0xFFFFu);
    put_fatx_fat(fat, TEST_FATX_SAVE_FILE_CLUSTER, 0xFFFFu);
    put_fatx_fat(fat, TEST_FATX_TRACK_FILE_CLUSTER, 0xFFFFu);

    put_fatx_entry(root, "UDATA", 0x10, TEST_FATX_SAVE_DIR_CLUSTER, 0);
    put_fatx_entry(root + 64, "Save.bin", 0x20, TEST_FATX_SAVE_FILE_CLUSTER,
                   100);
    root[128] = 0xFF;

    put_fatx_entry(save_directory, "00000001.sav", 0x20,
                   TEST_FATX_TRACK_FILE_CLUSTER, 64);
    save_directory[64] = 0xFF;

    *size = TEST_FATX_VOLUME_SIZE;
    return volume;
}

static bool probe_volume(uint8_t *volume, size_t volume_size, uint64_t base,
                         XGridMediaInfo *info, char *error, size_t error_size)
{
    TestStream stream = {
        .size = base + volume_size,
        .base = base,
        .data = volume,
        .data_size = volume_size,
    };

    return xgrid_media_probe_stream(test_stream_read, &stream, stream.size,
                                    XGRID_MEDIA_FORMAT_ISO, info, error,
                                    error_size);
}

static void test_probe_xiso(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    XGridMediaInfo info;
    char error[256] = "";

    g_assert_true(probe_volume(volume, size, 0, &info, error,
                               sizeof(error)));
    g_assert_cmpuint(info.format, ==, XGRID_MEDIA_FORMAT_ISO);
    g_assert_cmpuint(info.partition_offset, ==, 0);
    g_assert_cmpuint(info.flags & XGRID_MEDIA_FLAG_LEADING_PARTITION, ==, 0);
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);
    g_assert_cmpstr(info.title_name, ==, "default.xbe");
    g_assert_cmpuint(info.title_name_length, ==, strlen("default.xbe"));
    g_assert_cmpuint(info.game_region, ==, 1);
    g_assert_cmpuint(info.certificate_version, ==, 1);
    g_assert_cmpuint(info.disc_number, ==, 0);
    g_assert_cmpuint(info.image_size, ==, TEST_XBE_HEADERS_SIZE);
    g_assert_cmpuint(info.image_timestamp, ==, 0x11223344u);
    g_assert_cmpuint(info.source_size, ==, size);

    g_free(volume);
}

static void test_probe_xgd_offset(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    XGridMediaInfo info;
    char error[256] = "";

    g_assert_true(probe_volume(volume, size, 0x0FD90000ull, &info, error,
                               sizeof(error)));
    g_assert_cmpuint(info.partition_offset, ==, 0x0FD90000u);
    g_assert_cmpuint(info.flags & XGRID_MEDIA_FLAG_LEADING_PARTITION, !=, 0);
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);

    g_free(volume);
}

static void test_probe_avl_table(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    uint8_t *second = root + 20;

    memmove(second, root, 14 + strlen("default.xbe"));
    memset(root, 0, 20);
    put_u16le(root, 0);
    put_u16le(root + 2, 5);
    root[13] = 1;
    root[14] = 'z';

    {
        XGridMediaInfo info;
        char error[256] = "";

        g_assert_true(probe_volume(volume, size, 0, &info, error,
                                   sizeof(error)));
        g_assert_cmpuint(info.title_id, ==, 0x4D530004u);
    }

    g_free(volume);
}

static void test_probe_sector_sentinel(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    uint8_t *descriptor = volume + TEST_DESCRIPTOR_SECTOR * TEST_SECTOR;
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    uint8_t *entry = root + TEST_SECTOR;

    memmove(entry, root, 14 + strlen("default.xbe"));
    memset(root, 0, 20);
    put_u16le(root, 0xFFFFu);
    put_u32le(descriptor + 24, TEST_SECTOR * 2);

    {
        XGridMediaInfo info;
        char error[256] = "";

        g_assert_true(probe_volume(volume, size, 0, &info, error,
                                   sizeof(error)));
        g_assert_cmpuint(info.title_id, ==, 0x4D530004u);
    }

    g_free(volume);
}

static void test_rejects_invalid_volume(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    XGridMediaInfo info;
    char error[256] = "";

    volume[TEST_DESCRIPTOR_SECTOR * TEST_SECTOR] = 'X';
    g_assert_false(probe_volume(volume, size, 0, &info, error,
                                sizeof(error)));
    g_assert_cmpstr(error, ==, "no Xbox media volume was found");

    g_free(volume);
}

static void test_rejects_missing_executable(void)
{
    size_t size;
    uint8_t *volume = build_volume("other.xbe", 0x4D530004u, &size);
    XGridMediaInfo info;
    char error[256] = "";

    g_assert_false(probe_volume(volume, size, 0, &info, error,
                                sizeof(error)));
    g_assert_cmpstr(error, ==,
                    "default.xbe is missing from the root directory");

    g_free(volume);
}

static void test_rejects_bad_executable(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    XGridMediaInfo info;
    char error[256] = "";

    put_u32le(volume + TEST_XBE_SECTOR * TEST_SECTOR, 0);
    g_assert_false(probe_volume(volume, size, 0, &info, error,
                                sizeof(error)));
    g_assert_cmpstr(error, ==, "default.xbe is not an XBE image");

    g_free(volume);
}

static void test_rejects_oversized_root_table(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    uint8_t *descriptor = volume + TEST_DESCRIPTOR_SECTOR * TEST_SECTOR;
    XGridMediaInfo info;
    char error[256] = "";

    put_u32le(descriptor + 24, (1u << 20) + 1u);
    g_assert_false(probe_volume(volume, size, 0, &info, error,
                                sizeof(error)));
    g_assert_cmpstr(error, ==, "the XDVDFS volume descriptor is invalid");

    g_free(volume);
}

static void test_accepts_large_executable(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    XGridMediaInfo info;
    char error[256] = "";

    /* Only the declared header block is read, not the whole executable. */
    put_u32le(root + 8, 4u << 20);
    g_assert_true(probe_volume(volume, size, 0, &info, error,
                               sizeof(error)));
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);

    g_free(volume);
}

static void test_rejects_truncated_headers(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    uint8_t *xbe = volume + TEST_XBE_SECTOR * TEST_SECTOR;
    XGridMediaInfo info;
    char error[256] = "";

    put_u32le(xbe + TEST_XBE_OFFSET_HEADERS_SIZE, TEST_XBE_HEADERS_SIZE + 1);
    g_assert_false(probe_volume(volume, size, 0, &info, error,
                                sizeof(error)));
    g_assert_cmpstr(error, ==, "default.xbe has invalid headers");

    g_free(volume);
}

static void test_rejects_certificate_outside_headers(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[8];
    XGridMediaInfo info;
    char error[256] = "";

    build_ascii_name(units, "test");
    build_xbe(xbe, 0x4D530004u, units, 4, 1, 1, 0);
    put_u32le(xbe + TEST_XBE_OFFSET_CERTIFICATE,
              0x10000u + TEST_XBE_HEADERS_SIZE - 0x20);

    xgrid_media_info_init(&info);
    g_assert_false(xgrid_media_parse_xbe_headers(xbe, sizeof(xbe), &info,
                                                 error, sizeof(error)));
    g_assert_cmpstr(error, ==,
                    "the XBE certificate extends past the headers");
}

static void test_utf16_title_name(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[] = { 'A', 0x65E5u, ' ', ' ', 0 };
    XGridMediaInfo info;
    char error[256] = "";

    build_xbe(xbe, 0x4D530004u, units, G_N_ELEMENTS(units), 1, 1, 0);
    xgrid_media_info_init(&info);
    g_assert_true(xgrid_media_parse_xbe_headers(xbe, sizeof(xbe), &info,
                                                error, sizeof(error)));
    g_assert_cmpstr(info.title_name, ==, "A\xe6\x97\xa5");
    g_assert_cmpuint(info.title_name_length, ==, 4);
}

static void test_json_escapes_and_multi_disc(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[64];
    XGridMediaInfo info;
    char error[256] = "";
    char *json;

    build_ascii_name(units, "He said \"hi\" \\ there");
    build_xbe(xbe, 0x4D530004u, units, 21, 0x80000001u, 2, 1);
    xgrid_media_info_init(&info);
    g_assert_true(xgrid_media_parse_xbe_headers(xbe, sizeof(xbe), &info,
                                                error, sizeof(error)));

    json = xgrid_media_info_to_json(&info, NULL);
    g_assert_nonnull(strstr(json, "\"ok\":true"));
    g_assert_nonnull(strstr(json, "\"format\":\"unknown\""));
    g_assert_nonnull(strstr(json, "He said \\\"hi\\\" \\\\ there"));
    g_assert_nonnull(strstr(json, "\"gameRegion\":2147483649"));
    g_assert_nonnull(strstr(json, "\"certificateVersion\":2"));
    g_assert_nonnull(strstr(json, "\"discNumber\":1"));
    g_assert_nonnull(strstr(json, "\"multiDisc\":true"));
    g_free(json);
}

static void test_error_json(void)
{
    char *json = xgrid_media_error_to_json("bad \"path\"", NULL);

    g_assert_nonnull(strstr(json, "\"ok\":false"));
    g_assert_nonnull(strstr(json, "bad \\\"path\\\""));
    g_free(json);
}

static char *write_temp_file(const char *suffix, const uint8_t *data,
                             size_t size, char **directory)
{
    GError *error = NULL;
    char *path;

    *directory = g_dir_make_tmp("xgrid-media-XXXXXX", &error);
    g_assert_no_error(error);
    path = g_strdup_printf("%s/probe%s", *directory, suffix);
    g_assert_true(g_file_set_contents(path, (const char *)data, (gssize)size,
                                      &error));
    g_assert_no_error(error);
    return path;
}

static void test_probe_iso_path(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    char *directory;
    char *path = write_temp_file(".iso", volume, size, &directory);
    XGridMediaInfo info;
    char error[256] = "";

    g_assert_true(xgrid_media_probe_path(path, &info, error, sizeof(error)));
    g_assert_cmpuint(info.format, ==, XGRID_MEDIA_FORMAT_ISO);
    g_assert_cmpuint(info.title_id, ==, 0x4D530004u);
    g_assert_cmpuint(info.partition_offset, ==, 0);

    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
    g_free(volume);
}

static void test_probe_xbe_path(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[8];
    char *directory;
    char *path;
    XGridMediaInfo info;
    char error[256] = "";

    build_ascii_name(units, "loose");
    build_xbe(xbe, 0x4D530005u, units, 5, 1, 3, 0);
    path = write_temp_file(".xbe", xbe, sizeof(xbe), &directory);

    g_assert_true(xgrid_media_probe_path(path, &info, error, sizeof(error)));
    g_assert_cmpuint(info.format, ==, XGRID_MEDIA_FORMAT_XBE);
    g_assert_cmpuint(info.title_id, ==, 0x4D530005u);
    g_assert_cmpstr(info.title_name, ==, "loose");

    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_probe_missing_path(void)
{
    XGridMediaInfo info;
    char error[256] = "";

    g_assert_false(xgrid_media_probe_path("/does/not/exist.iso", &info, error,
                                          sizeof(error)));
    g_assert_cmpuint(error[0], !=, 0);
}

static void test_browse_xdvdfs_root(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    char *json;

    g_assert_true(browse_volume(volume, volume_size, 0, NULL, 0, &listing,
                                &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.version, ==, XGRID_MEDIA_INFO_VERSION);
    g_assert_cmpuint(listing.format, ==, XGRID_MEDIA_FORMAT_ISO);
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_XDVDFS);
    g_assert_cmpuint(listing.partition_offset, ==, 0);
    g_assert_cmpuint(listing.flags, ==, 0);
    g_assert_cmpuint(listing.source_size, ==, volume_size);
    g_assert_cmpuint(listing.count, ==, 3);
    g_assert_false(listing.truncated);

    g_assert_cmpstr(entries.items[0].name, ==, "Media");
    g_assert_true(entries.items[0].is_directory);
    g_assert_cmpuint(entries.items[0].attributes, ==, 0x10);
    g_assert_cmpuint(entries.items[0].start, ==, TEST_BROWSE_DIR_SECTOR);
    g_assert_cmpuint(entries.items[0].size, ==, TEST_SECTOR);

    g_assert_cmpstr(entries.items[1].name, ==, "Readme.txt");
    g_assert_false(entries.items[1].is_directory);
    g_assert_cmpuint(entries.items[1].size, ==, 123);

    g_assert_cmpstr(entries.items[2].name, ==, "default.xbe");
    g_assert_cmpuint(entries.items[2].size, ==, TEST_XBE_HEADERS_SIZE);

    json = xgrid_media_listing_to_json(&listing, entries.items, NULL);
    g_assert_nonnull(strstr(json, "\"fileSystem\":\"xdvdfs\""));
    g_assert_nonnull(strstr(json, "\"count\":3"));
    g_assert_nonnull(strstr(json, "\"truncated\":false"));
    g_assert_nonnull(strstr(json, "\"name\":\"default.xbe\""));
    g_assert_nonnull(strstr(json, "\"directory\":true"));
    g_assert_nonnull(strstr(json, "\"start\":44"));
    g_free(json);
    g_free(volume);
}

static void test_browse_xdvdfs_sector_sentinel(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    uint8_t *descriptor = volume + TEST_DESCRIPTOR_SECTOR * TEST_SECTOR;
    uint8_t *root = volume + TEST_ROOT_SECTOR * TEST_SECTOR;
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";

    memcpy(root + TEST_SECTOR, root, TEST_SECTOR);
    memset(root, 0, TEST_SECTOR);
    put_u16le(root, 0xFFFFu);
    /* Child offsets are relative to the table start, now one sector later. */
    put_u16le(root + TEST_SECTOR + 2, 512u + 5u);
    put_u16le(root + TEST_SECTOR + 20, 512u + 12u);
    put_u32le(descriptor + 24, TEST_SECTOR * 2);

    g_assert_true(browse_volume(volume, volume_size, 0, NULL, 0, &listing,
                                &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.count, ==, 3);
    g_assert_cmpstr(entries.items[0].name, ==, "Media");
    g_assert_cmpstr(entries.items[1].name, ==, "Readme.txt");
    g_assert_cmpstr(entries.items[2].name, ==, "default.xbe");

    g_free(volume);
}

static void test_browse_xdvdfs_subdirectory(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t indices[] = { 0 };

    g_assert_true(browse_volume(volume, volume_size, 0, indices, 1, &listing,
                                &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.count, ==, 1);
    g_assert_cmpstr(entries.items[0].name, ==, "track1.wma");
    g_assert_false(entries.items[0].is_directory);
    g_assert_cmpuint(entries.items[0].start, ==, TEST_BROWSE_TRACK_SECTOR);
    g_assert_cmpuint(entries.items[0].size, ==, 456);

    g_free(volume);
}

static void test_browse_xdvdfs_xgd_offset(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t indices[] = { 0 };
    uint64_t base = 0x0FD90000ull;

    g_assert_true(browse_volume(volume, volume_size, base, indices, 1,
                                &listing, &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_XDVDFS);
    g_assert_cmpuint(listing.partition_offset, ==, base);
    g_assert_cmpuint(listing.flags & XGRID_MEDIA_FLAG_LEADING_PARTITION, !=, 0);
    g_assert_cmpuint(listing.count, ==, 1);
    g_assert_cmpstr(entries.items[0].name, ==, "track1.wma");

    g_free(volume);
}

static void test_browse_xdvdfs_rejections(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t file_index[] = { 2 };
    int32_t too_far[] = { 9 };
    int32_t negative[] = { -1 };
    int32_t too_deep[] = { 0, 0, 0, 0, 0 };

    g_assert_false(browse_volume(volume, volume_size, 0, file_index, 1,
                                 &listing, &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the media entry is not a directory");

    g_assert_false(browse_volume(volume, volume_size, 0, too_far, 1, &listing,
                                 &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the media directory index is out of range");

    g_assert_false(browse_volume(volume, volume_size, 0, negative, 1, &listing,
                                 &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the media directory index is invalid");

    g_assert_false(browse_volume(volume, volume_size, 0, too_deep, 5, &listing,
                                 &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the media directory path is too deep");

    g_free(volume);
}

static void test_browse_truncates(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    TestStream stream;
    XGridMediaListing listing;
    size_t count = 0;
    char error[256] = "";

    stream.size = volume_size;
    stream.base = 0;
    stream.data = volume;
    stream.data_size = volume_size;

    g_assert_true(xgrid_media_browse_stream(
        test_stream_read, &stream, volume_size, XGRID_MEDIA_FORMAT_ISO, NULL,
        0, test_stop_after_one, &count, &listing, error, sizeof(error)));
    g_assert_cmpuint(count, ==, 1);
    g_assert_cmpuint(listing.count, ==, 1);
    g_assert_true(listing.truncated);

    g_free(volume);
}

static bool browse_fatx_volume(uint8_t *volume, size_t volume_size,
                               const int32_t *indices, uint32_t depth,
                               XGridMediaListing *listing, TestEntries *entries,
                               char *error, size_t error_size)
{
    TestStream stream = {
        .size = volume_size,
        .base = 0,
        .data = volume,
        .data_size = volume_size,
    };

    memset(entries, 0, sizeof(*entries));
    return xgrid_media_browse_stream(test_stream_read, &stream, volume_size,
                                     XGRID_MEDIA_FORMAT_RAW, indices, depth,
                                     test_collect_entry, entries, listing,
                                     error, error_size);
}

static void test_browse_fatx_root(void)
{
    size_t volume_size;
    uint8_t *volume = build_fatx_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    char *json;

    g_assert_true(browse_fatx_volume(volume, volume_size, NULL, 0, &listing,
                                     &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.format, ==, XGRID_MEDIA_FORMAT_RAW);
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_FATX);
    g_assert_cmpuint(listing.count, ==, 2);
    g_assert_false(listing.truncated);

    g_assert_cmpstr(entries.items[0].name, ==, "UDATA");
    g_assert_true(entries.items[0].is_directory);
    g_assert_cmpuint(entries.items[0].start, ==, TEST_FATX_SAVE_DIR_CLUSTER);
    g_assert_cmpstr(entries.items[1].name, ==, "Save.bin");
    g_assert_false(entries.items[1].is_directory);
    g_assert_cmpuint(entries.items[1].start, ==, TEST_FATX_SAVE_FILE_CLUSTER);
    g_assert_cmpuint(entries.items[1].size, ==, 100);

    json = xgrid_media_listing_to_json(&listing, entries.items, NULL);
    g_assert_nonnull(strstr(json, "\"fileSystem\":\"fatx\""));
    g_assert_nonnull(strstr(json, "\"name\":\"UDATA\""));
    g_free(json);
    g_free(volume);
}

static void test_browse_fatx_subdirectory(void)
{
    size_t volume_size;
    uint8_t *volume = build_fatx_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t indices[] = { 0 };

    g_assert_true(browse_fatx_volume(volume, volume_size, indices, 1, &listing,
                                     &entries, error, sizeof(error)));
    g_assert_cmpuint(listing.count, ==, 1);
    g_assert_cmpstr(entries.items[0].name, ==, "00000001.sav");
    g_assert_cmpuint(entries.items[0].start, ==, TEST_FATX_TRACK_FILE_CLUSTER);
    g_assert_cmpuint(entries.items[0].size, ==, 64);

    g_free(volume);
}

static void test_browse_fatx_rejects_corrupt_chain(void)
{
    size_t volume_size;
    uint8_t *volume = build_fatx_volume(&volume_size);
    uint8_t *fat = volume + XGRID_MEDIA_FATX_SUPERBLOCK_SECTORS *
                                XGRID_MEDIA_FATX_SECTOR;
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t file_index[] = { 1 };
    uint8_t *root = volume + TEST_FATX_DATA_START * XGRID_MEDIA_FATX_SECTOR;

    /* Drop the end marker so the reader follows the corrupted chain. */
    root[128] = 0;
    put_fatx_fat(fat, TEST_FATX_ROOT_CLUSTER, TEST_FATX_ROOT_CLUSTER);
    g_assert_false(browse_fatx_volume(volume, volume_size, NULL, 0, &listing,
                                      &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the FATX allocation chain loops");

    g_assert_false(browse_fatx_volume(volume, volume_size, file_index, 1,
                                      &listing, &entries, error,
                                      sizeof(error)));
    g_assert_cmpstr(error, ==, "the media entry is not a directory");

    g_free(volume);
}

static void test_browse_fatx_rejects_bad_superblock(void)
{
    size_t volume_size;
    uint8_t *volume = build_fatx_volume(&volume_size);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";

    put_u32le(volume + 8, 0);
    g_assert_false(browse_fatx_volume(volume, volume_size, NULL, 0, &listing,
                                      &entries, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "the FATX cluster size is invalid");

    g_free(volume);
}

static void test_browse_paths(void)
{
    size_t volume_size;
    uint8_t *volume = build_browse_volume(&volume_size);
    char *directory;
    char *path = write_temp_file(".iso", volume, volume_size, &directory);
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";
    int32_t indices[] = { 0 };

    g_assert_true(xgrid_media_browse_path(path, NULL, 0, test_collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_XDVDFS);
    g_assert_cmpuint(listing.count, ==, 3);

    memset(&entries, 0, sizeof(entries));
    g_assert_true(xgrid_media_browse_path(path, indices, 1,
                                          test_collect_entry, &entries,
                                          &listing, error, sizeof(error)));
    g_assert_cmpuint(listing.count, ==, 1);
    g_assert_cmpstr(entries.items[0].name, ==, "track1.wma");

    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
    g_free(volume);

    volume = build_fatx_volume(&volume_size);
    path = write_temp_file(".bin", volume, volume_size, &directory);
    g_assert_true(xgrid_media_browse_path(path, NULL, 0, test_collect_entry,
                                          &entries, &listing, error,
                                          sizeof(error)));
    g_assert_cmpuint(listing.filesystem, ==, XGRID_MEDIA_FS_FATX);
    g_assert_cmpuint(listing.format, ==, XGRID_MEDIA_FORMAT_RAW);
    g_assert_cmpuint(listing.count, ==, 2);

    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
    g_free(volume);
}

static void test_browse_rejects_executable(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[8];
    char *directory;
    char *path;
    XGridMediaListing listing;
    TestEntries entries;
    char error[256] = "";

    build_ascii_name(units, "loose");
    build_xbe(xbe, 0x4D530005u, units, 5, 1, 3, 0);
    path = write_temp_file(".xbe", xbe, sizeof(xbe), &directory);

    g_assert_false(xgrid_media_browse_path(path, NULL, 0, test_collect_entry,
                                           &entries, &listing, error,
                                           sizeof(error)));
    g_assert_cmpstr(error, ==, "an executable has no directory to browse");

    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/media/xiso", test_probe_xiso);
    g_test_add_func("/xgrid/media/xgd-offset", test_probe_xgd_offset);
    g_test_add_func("/xgrid/media/avl-table", test_probe_avl_table);
    g_test_add_func("/xgrid/media/sector-sentinel",
                    test_probe_sector_sentinel);
    g_test_add_func("/xgrid/media/invalid-volume",
                    test_rejects_invalid_volume);
    g_test_add_func("/xgrid/media/missing-executable",
                    test_rejects_missing_executable);
    g_test_add_func("/xgrid/media/bad-executable",
                    test_rejects_bad_executable);
    g_test_add_func("/xgrid/media/oversized-root",
                    test_rejects_oversized_root_table);
    g_test_add_func("/xgrid/media/large-executable",
                    test_accepts_large_executable);
    g_test_add_func("/xgrid/media/truncated-headers",
                    test_rejects_truncated_headers);
    g_test_add_func("/xgrid/media/certificate-bounds",
                    test_rejects_certificate_outside_headers);
    g_test_add_func("/xgrid/media/utf16-title", test_utf16_title_name);
    g_test_add_func("/xgrid/media/json", test_json_escapes_and_multi_disc);
    g_test_add_func("/xgrid/media/error-json", test_error_json);
    g_test_add_func("/xgrid/media/iso-path", test_probe_iso_path);
    g_test_add_func("/xgrid/media/xbe-path", test_probe_xbe_path);
    g_test_add_func("/xgrid/media/missing-path", test_probe_missing_path);
    g_test_add_func("/xgrid/media/browse-xdvdfs-root",
                    test_browse_xdvdfs_root);
    g_test_add_func("/xgrid/media/browse-xdvdfs-sector-sentinel",
                    test_browse_xdvdfs_sector_sentinel);
    g_test_add_func("/xgrid/media/browse-xdvdfs-subdirectory",
                    test_browse_xdvdfs_subdirectory);
    g_test_add_func("/xgrid/media/browse-xdvdfs-xgd-offset",
                    test_browse_xdvdfs_xgd_offset);
    g_test_add_func("/xgrid/media/browse-xdvdfs-rejections",
                    test_browse_xdvdfs_rejections);
    g_test_add_func("/xgrid/media/browse-truncates", test_browse_truncates);
    g_test_add_func("/xgrid/media/browse-fatx-root", test_browse_fatx_root);
    g_test_add_func("/xgrid/media/browse-fatx-subdirectory",
                    test_browse_fatx_subdirectory);
    g_test_add_func("/xgrid/media/browse-fatx-chain",
                    test_browse_fatx_rejects_corrupt_chain);
    g_test_add_func("/xgrid/media/browse-fatx-superblock",
                    test_browse_fatx_rejects_bad_superblock);
    g_test_add_func("/xgrid/media/browse-paths", test_browse_paths);
    g_test_add_func("/xgrid/media/browse-executable",
                    test_browse_rejects_executable);

    return g_test_run();
}
