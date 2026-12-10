/*
 * XGrid media worker tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "block/aio.h"
#include "block/block.h"
#include "qemu/main-loop.h"
#include "qemu/thread.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/events/xgrid-events.h"
#include "../../xgrid-core/media/xgrid-media-worker.h"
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

typedef struct TestProgress {
    gint events;
    gint finished;
    gint timeouts;
    gint last_percent;
} TestProgress;

typedef struct TestRequest {
    bool browse;
    char *path;
    int timeout_ms;
    char *json;
    bool media_ok;
    XGridMediaWorkerStatus status;
    gint done;
} TestRequest;

static XGridEventRing *test_ring;
static TestProgress test_progress;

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

static void put_u16be(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)(value >> 8);
    p[1] = (uint8_t)value;
}

static void put_u32be(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)(value >> 24);
    p[1] = (uint8_t)(value >> 16);
    p[2] = (uint8_t)(value >> 8);
    p[3] = (uint8_t)value;
}

static void put_u64be(uint8_t *p, uint64_t value)
{
    put_u32be(p, (uint32_t)(value >> 32));
    put_u32be(p + 4, (uint32_t)value);
}

static void build_xbe(uint8_t *xbe, uint32_t title_id, const uint16_t *name,
                      size_t name_units)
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
    put_u32le(cert + TEST_XBE_CERT_OFFSET_GAME_REGION, 0x00000001u);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_DISC_NUMBER, 0);
    put_u32le(cert + TEST_XBE_CERT_OFFSET_VERSION, 1);
}

static void build_ascii_name(uint16_t *units, const char *name)
{
    size_t length = strlen(name);

    for (size_t i = 0; i < length; i++) {
        units[i] = (uint8_t)name[i];
    }
    units[length] = 0;
}

static uint8_t *build_volume(const char *name, uint32_t title_id, size_t *size)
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
              strlen(name));

    *size = TEST_VOLUME_SIZE;
    return volume;
}

/*
 * Builds a minimal entry-form ZArchive around one uncompressed ISO. The two
 * 64 KiB blocks are stored raw (a full block is copied without zstd), which is
 * a valid archive shape and exercises the same decoder the guest uses.
 */
static uint8_t *build_zar(const uint8_t *volume, size_t volume_size,
                          size_t *size)
{
    const char *name = "hello.iso";
    size_t name_size = 1 + strlen(name);
    size_t tree_offset = volume_size + 40 + name_size;
    size_t total_size = tree_offset + 16 + 144;
    uint8_t *archive = g_malloc0(total_size);
    uint8_t *records = archive + volume_size;
    uint8_t *names = records + 40;
    uint8_t *tree = archive + tree_offset;
    uint8_t *footer = archive + total_size - 144;

    g_assert_cmpuint(volume_size, ==, 2 * 65536u);
    memcpy(archive, volume, volume_size);

    put_u64be(records, 0);
    put_u16be(records + 8, 65535);
    put_u16be(records + 10, 65535);

    names[0] = (uint8_t)strlen(name);
    memcpy(names + 1, name, strlen(name));

    put_u32be(tree, 0x80000000u);
    put_u32be(tree + 4, 0);
    put_u32be(tree + 8, (uint32_t)volume_size);
    put_u32be(tree + 12, 0);

    put_u64be(footer + 0, 0);
    put_u64be(footer + 8, volume_size);
    put_u64be(footer + 16, volume_size);
    put_u64be(footer + 24, 40);
    put_u64be(footer + 32, volume_size + 40);
    put_u64be(footer + 40, name_size);
    put_u64be(footer + 48, tree_offset);
    put_u64be(footer + 56, 16);
    put_u64be(footer + 128, total_size);
    put_u32be(footer + 136, 0x61BF3A01u);
    put_u32be(footer + 140, 0x169F52D6u);

    *size = total_size;
    return archive;
}

static char *write_temp_file(const char *suffix, const uint8_t *data,
                             size_t size, char **directory)
{
    GError *error = NULL;
    char *path;

    *directory = g_dir_make_tmp("xgrid-media-worker-XXXXXX", &error);
    g_assert_no_error(error);
    path = g_strdup_printf("%s/probe%s", *directory, suffix);
    g_assert_true(
        g_file_set_contents(path, (const char *)data, (gssize)size, &error));
    g_assert_no_error(error);
    return path;
}

static void progress_event(const XGridEvent *event, void *opaque)
{
    TestProgress *progress = opaque;

    if (event->code == XGRID_EVENT_CODE_MEDIA_PROGRESS) {
        g_atomic_int_inc(&progress->events);
        g_atomic_int_set(&progress->last_percent, event->value);
        if (event->value == 100) {
            g_atomic_int_inc(&progress->finished);
        }
    } else if (event->code == XGRID_EVENT_CODE_MEDIA_TIMEOUT) {
        g_atomic_int_inc(&progress->timeouts);
    }
}

static void request_done_bh(void *opaque)
{
    TestRequest *request = opaque;

    g_atomic_int_set(&request->done, 1);
}

static gpointer request_run(gpointer opaque)
{
    TestRequest *request = opaque;

    if (request->browse) {
        request->json = xgrid_media_worker_browse(
            request->path, NULL, 0, request->timeout_ms, &request->media_ok,
            &request->status);
    } else {
        request->json =
            xgrid_media_worker_probe(request->path, request->timeout_ms,
                                     &request->media_ok, &request->status);
    }

    aio_bh_schedule_oneshot(qemu_get_aio_context(), request_done_bh, request);
    return NULL;
}

static void request_pump(TestRequest *request)
{
    int64_t deadline = g_get_monotonic_time() + 15 * G_TIME_SPAN_SECOND;

    while (!g_atomic_int_get(&request->done)) {
        aio_poll(qemu_get_aio_context(), true);
        g_assert_cmpint(g_get_monotonic_time(), <, deadline);
    }
}

static TestRequest *request_start(bool browse, const char *path, int timeout_ms,
                                  GThread **thread)
{
    TestRequest *request = g_new0(TestRequest, 1);

    request->browse = browse;
    request->path = g_strdup(path);
    request->timeout_ms = timeout_ms;
    *thread = g_thread_new("xgrid-media-test", request_run, request);
    return request;
}

static void request_free(TestRequest *request)
{
    g_free(request->json);
    g_free(request->path);
    g_free(request);
}

static void test_probe_iso(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    char *directory;
    char *path = write_temp_file(".iso", volume, size, &directory);
    GThread *thread;
    TestRequest *request;
    int before;

    before = g_atomic_int_get(&test_progress.events);
    request = request_start(false, path, 10000, &thread);
    request_pump(request);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_OK);
    g_assert_true(request->media_ok);
    g_assert_nonnull(request->json);
    g_assert_nonnull(strstr(request->json, "\"ok\":true"));
    g_assert_nonnull(strstr(request->json, "\"titleName\":\"default.xbe\""));
    g_assert_cmpint(g_atomic_int_get(&test_progress.events), >, before);
    g_assert_cmpint(g_atomic_int_get(&test_progress.last_percent), ==, 100);

    request_free(request);
    g_free(volume);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_browse_iso(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    char *directory;
    char *path = write_temp_file(".iso", volume, size, &directory);
    GThread *thread;
    TestRequest *request;

    request = request_start(true, path, 10000, &thread);
    request_pump(request);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_OK);
    g_assert_true(request->media_ok);
    g_assert_nonnull(request->json);
    g_assert_nonnull(strstr(request->json, "\"fileSystem\":\"xdvdfs\""));
    g_assert_nonnull(strstr(request->json, "\"name\":\"default.xbe\""));

    request_free(request);
    g_free(volume);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_probe_xbe(void)
{
    uint8_t xbe[TEST_XBE_HEADERS_SIZE];
    uint16_t units[8];
    char *directory;
    char *path;
    GThread *thread;
    TestRequest *request;

    build_ascii_name(units, "loose");
    build_xbe(xbe, 0x4D530005u, units, 5);
    path = write_temp_file(".xbe", xbe, sizeof(xbe), &directory);

    request = request_start(false, path, 10000, &thread);
    request_pump(request);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_OK);
    g_assert_true(request->media_ok);
    g_assert_nonnull(strstr(request->json, "\"format\":\"xbe\""));

    request_free(request);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_probe_zar(void)
{
    size_t volume_size;
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &volume_size);
    uint8_t *archive = build_zar(volume, volume_size, &size);
    char *directory;
    char *path = write_temp_file(".zar", archive, size, &directory);
    GThread *thread;
    TestRequest *request;

    request = request_start(false, path, 10000, &thread);
    request_pump(request);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_OK);
    g_assert_true(request->media_ok);
    g_assert_nonnull(strstr(request->json, "\"format\":\"zar\""));
    g_assert_nonnull(strstr(request->json, "\"titleName\":\"default.xbe\""));

    request_free(request);
    g_free(archive);
    g_free(volume);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_browse_zar(void)
{
    size_t volume_size;
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &volume_size);
    uint8_t *archive = build_zar(volume, volume_size, &size);
    char *directory;
    char *path = write_temp_file(".zar", archive, size, &directory);
    GThread *thread;
    TestRequest *request;

    request = request_start(true, path, 10000, &thread);
    request_pump(request);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_OK);
    g_assert_true(request->media_ok);
    g_assert_nonnull(strstr(request->json, "\"fileSystem\":\"xdvdfs\""));
    g_assert_nonnull(strstr(request->json, "\"name\":\"default.xbe\""));

    request_free(request);
    g_free(archive);
    g_free(volume);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

static void test_timeout(void)
{
    size_t size;
    uint8_t *volume = build_volume("default.xbe", 0x4D530004u, &size);
    char *directory;
    char *path = write_temp_file(".iso", volume, size, &directory);
    GThread *thread;
    TestRequest *request;
    int finished;
    int64_t deadline;

    /*
     * Hold the worker so the zero timeout is deterministic on every host.
     * The delay hook is read only by the worker and is never set in product
     * runs.
     */
    finished = g_atomic_int_get(&test_progress.finished);
    g_setenv("XGRID_MEDIA_WORKER_TEST_DELAY_MS", "250", TRUE);

    request = request_start(false, path, 0, &thread);
    g_thread_join(thread);

    g_assert_cmpint(request->status, ==, XGRID_MEDIA_WORKER_TIMEOUT);
    g_assert_null(request->json);
    g_assert_cmpint(g_atomic_int_get(&test_progress.timeouts), >, 0);

    /*
     * The timed-out request still owns a queued reader. Let it finish so the
     * test leaves no request behind and the file can be removed.
     */
    deadline = g_get_monotonic_time() + 15 * G_TIME_SPAN_SECOND;
    while (g_atomic_int_get(&test_progress.finished) == finished) {
        aio_poll(qemu_get_aio_context(), false);
        g_usleep(1000);
        g_assert_cmpint(g_get_monotonic_time(), <, deadline);
    }

    g_unsetenv("XGRID_MEDIA_WORKER_TEST_DELAY_MS");

    request_free(request);
    g_free(volume);
    g_unlink(path);
    g_rmdir(directory);
    g_free(path);
    g_free(directory);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    test_ring = xgrid_event_ring_create();
    xgrid_event_select_ring(test_ring);
    xgrid_event_ring_set_callback(test_ring, progress_event, &test_progress);

    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/media/worker/probe-iso", test_probe_iso);
    g_test_add_func("/xgrid/media/worker/browse-iso", test_browse_iso);
    g_test_add_func("/xgrid/media/worker/probe-xbe", test_probe_xbe);
    g_test_add_func("/xgrid/media/worker/probe-zar", test_probe_zar);
    g_test_add_func("/xgrid/media/worker/browse-zar", test_browse_zar);
    g_test_add_func("/xgrid/media/worker/timeout", test_timeout);

    return g_test_run();
}
