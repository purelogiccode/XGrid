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

    return g_test_run();
}
