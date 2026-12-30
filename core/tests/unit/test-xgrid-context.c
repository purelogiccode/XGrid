/*
 * XGrid context tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#ifdef _WIN32
#include <windows.h>
#else
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#include "../../xgrid-core/command/xgrid-command.h"
#include "../../xgrid-core/context/xgrid-context.h"
#include "../../xgrid-core/display/xgrid-display.h"
#include "../../xgrid-core/input/xgrid-input-state.h"
#include "../../xgrid-core/protocol/xgrid-protocol.h"

static void test_one_context(void)
{
    char error[256];
    XGridContext *first = xgrid_context_create(error, sizeof(error));
    XGridContext *second;

    g_assert_nonnull(first);
    g_assert_cmpstr(error, ==, "");
    g_assert_true(xgrid_context_current() == first);

    second = xgrid_context_create(error, sizeof(error));
    g_assert_null(second);
    g_assert_nonnull(strstr(error, "already exists"));

    xgrid_context_destroy(first);
    g_assert_null(xgrid_context_current());
}

static void test_one_machine_per_process(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));

    g_assert_nonnull(context);
    g_assert_false(xgrid_context_machine_running(context));

    g_assert_true(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_false(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "already ran"));
    g_assert_nonnull(strstr(xgrid_context_error(context), "already ran"));

    xgrid_context_set_machine_running(context, true);
    g_assert_true(xgrid_context_machine_running(context));
    xgrid_context_set_machine_running(context, false);
    g_assert_false(xgrid_context_machine_running(context));

    xgrid_context_destroy(context);

    /*
     * A second context is allowed after teardown, but it cannot claim a
     * second machine in the same process.
     */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "already ran"));
    xgrid_context_destroy(context);
}

static int g_main_calls;

static int test_main_handler(void *opaque, const XGridCommand *command,
                             XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    g_main_calls++;
    result->value = 1;
    return XGRID_STATUS_OK;
}

static void test_main_command_requires_running_machine(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = XGRID_CMD_MEDIA_PROBE,
    };
    XGridCommandResult result;
    int before = g_main_calls;

    g_assert_nonnull(context);
    g_assert_true(xgrid_command_registry_register_on_thread(
        xgrid_context_commands(context), XGRID_CMD_MEDIA_PROBE, "TEST", 0, 0,
        XGRID_THREAD_MAIN, test_main_handler));

    /* A stopped core has no main loop to run queued work. */
    g_assert_cmpint(xgrid_command_registry_dispatch(
                        xgrid_context_commands(context), NULL, &command,
                        &result),
                    ==, XGRID_STATUS_NOT_RUNNING);
    g_assert_cmpint(g_main_calls, ==, before);

    xgrid_context_set_machine_running(context, true);
    g_assert_cmpint(xgrid_command_registry_dispatch(
                        xgrid_context_commands(context), NULL, &command,
                        &result),
                    ==, XGRID_STATUS_OK);
    g_assert_cmpint(result.value, ==, 1);
    g_assert_cmpint(g_main_calls, ==, before + 1);

    xgrid_context_destroy(context);
}

static void test_display_belongs_to_context(void)
{
    char error[256];
    XGridContext *context;

    g_unsetenv("XGRID_DISPLAY_SHM");

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_nonnull(xgrid_context_display(context));
    g_assert_false(xgrid_display_enabled());

    xgrid_display_set_sink("xgrid-context-test");
    g_assert_true(xgrid_display_enabled());

    xgrid_context_destroy(context);

    /* A fresh context does not inherit the previous display sink. */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_display_enabled());
    xgrid_context_destroy(context);
}

static void test_input_belongs_to_context(void)
{
    char error[256];
    XGridContext *context;

    g_unsetenv("XGRID_INPUT_SHM");

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_nonnull(xgrid_context_input(context));
    g_assert_false(xgrid_input_state_enabled());

    xgrid_input_state_set_sink("xgrid-context-test");
    g_assert_true(xgrid_input_state_enabled());

    xgrid_context_destroy(context);

    /* A fresh context does not inherit the previous input sink. */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_input_state_enabled());
    xgrid_context_destroy(context);
}

static void destroy_private_state(void *opaque)
{
    int *destroyed = opaque;
    (*destroyed)++;
}

static void test_private_state_belongs_to_context(void)
{
    char error[256];
    int destroyed = 0;
    XGridContext *context = xgrid_context_create(error, sizeof(error));

    g_assert_nonnull(context);
    g_assert_null(xgrid_context_private(context));

    xgrid_context_set_private(context, &destroyed, destroy_private_state);
    g_assert_true(xgrid_context_private(context) == &destroyed);
    g_assert_cmpint(destroyed, ==, 0);

    xgrid_context_destroy(context);
    g_assert_cmpint(destroyed, ==, 1);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_private(context));
    xgrid_context_destroy(context);
}

static void test_machine_belongs_to_context(void)
{
    char error[256];
    int marker = 1;
    XGridContext *context;

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_machine(context));

    xgrid_context_set_machine(context, &marker);
    g_assert_true(xgrid_context_machine(context) == &marker);
    g_assert_true(xgrid_context_machine_current() == &marker);

    xgrid_context_destroy(context);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_machine(context));
    xgrid_context_destroy(context);
}

static void test_config_belongs_to_context(void)
{
    char error[256];
    int marker = 1;
    XGridContext *context;

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_config(context));

    xgrid_context_set_config(context, &marker);
    g_assert_true(xgrid_context_config(context) == &marker);

    xgrid_context_destroy(context);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_config(context));
    xgrid_context_destroy(context);
}

static void test_host_audio_belongs_to_context(void)
{
    char error[256];
    int marker = 1;
    XGridContext *context;

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_host_audio(context));

    xgrid_context_set_host_audio(context, &marker);
    g_assert_true(xgrid_context_host_audio(context) == &marker);
    g_assert_true(xgrid_context_host_audio_current() == &marker);

    xgrid_context_set_host_audio(context, NULL);
    g_assert_null(xgrid_context_host_audio(context));

    xgrid_context_destroy(context);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_host_audio(context));
    xgrid_context_destroy(context);
}

#define TEST_INPUT_SIZE XGRID_INPUT_SIZE

typedef struct TestInputSection {
    void *view;
#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
#endif
} TestInputSection;

typedef struct TestPadWriter {
    uint8_t *view;
    gint stop;
} TestPadWriter;

typedef struct TestRumbleWriter {
    gint stop;
} TestRumbleWriter;

typedef struct TestDisplayView {
    void *view;
#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
#endif
} TestDisplayView;

typedef struct TestDisplayWriter {
    uint8_t *pixels;
    uint32_t width;
    uint32_t height;
    gint stop;
} TestDisplayWriter;

static char *test_input_name(void)
{
    guint random = g_random_int();
    gint64 now = g_get_monotonic_time();

#ifdef _WIN32
    return g_strdup_printf("Local\\XGridInputStress-%u-%" G_GINT64_FORMAT,
                           random, now);
#else
    char *file = g_strdup_printf("xgrid-input-stress-%u-%" G_GINT64_FORMAT,
                                 random, now);
    char *path = g_build_filename(g_get_tmp_dir(), file, NULL);

    g_free(file);
    return path;
#endif
}

static bool test_input_section_create(TestInputSection *section,
                                      const char *name)
{
    memset(section, 0, sizeof(*section));

#ifdef _WIN32
    section->mapping = CreateFileMappingA(
        INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, TEST_INPUT_SIZE, name);
    if (section->mapping == NULL) {
        return false;
    }
    section->view = MapViewOfFile(section->mapping, FILE_MAP_ALL_ACCESS, 0, 0,
                                  TEST_INPUT_SIZE);
    if (section->view == NULL) {
        CloseHandle(section->mapping);
        section->mapping = NULL;
        return false;
    }
#else
    section->fd = open(name, O_CREAT | O_RDWR | O_TRUNC, 0600);
    if (section->fd < 0) {
        return false;
    }
    if (ftruncate(section->fd, TEST_INPUT_SIZE) != 0) {
        close(section->fd);
        section->fd = -1;
        return false;
    }
    section->view = mmap(NULL, TEST_INPUT_SIZE, PROT_READ | PROT_WRITE,
                         MAP_SHARED, section->fd, 0);
    if (section->view == MAP_FAILED) {
        section->view = NULL;
        close(section->fd);
        section->fd = -1;
        return false;
    }
#endif

    return true;
}

static void test_input_section_destroy(TestInputSection *section,
                                       const char *name)
{
    if (section->view != NULL) {
#ifdef _WIN32
        UnmapViewOfFile(section->view);
#else
        munmap(section->view, TEST_INPUT_SIZE);
#endif
        section->view = NULL;
    }

#ifdef _WIN32
    if (section->mapping != NULL) {
        CloseHandle(section->mapping);
        section->mapping = NULL;
    }
#else
    if (section->fd >= 0) {
        close(section->fd);
        section->fd = -1;
    }
    g_remove(name);
#endif
}

static void test_input_section_init(TestInputSection *section)
{
    uint32_t header[4] = {
        0x49444758u, /* 'XGDI' */
        XGRID_INPUT_VERSION,
        XGRID_INPUT_PADS,
        1,
    };

    memcpy(section->view, header, sizeof(header));
}

static gpointer test_pad_writer(gpointer opaque)
{
    TestPadWriter *writer = opaque;
    uint32_t value = 0;
    uint8_t *record = (uint8_t *)writer->view + XGRID_INPUT_HEADER;

    while (!g_atomic_int_get(&writer->stop)) {
        uint32_t sequence = ++value * 2 - 1;
        uint32_t fields[7] = { value, value, value, value,
                               value, value, value };
        uint64_t publish = value;

        __atomic_store_n((uint32_t *)(record + XGRID_INPUT_SEQUENCE_OFFSET),
                         sequence, __ATOMIC_RELEASE);
        memcpy(record, fields, sizeof(fields));
        memcpy(record + XGRID_INPUT_PUBLISH_OFFSET, &publish,
               sizeof(publish));
        sequence++;
        __atomic_store_n((uint32_t *)(record + XGRID_INPUT_SEQUENCE_OFFSET),
                         sequence, __ATOMIC_RELEASE);
        g_usleep(100);
    }
    return NULL;
}

static gpointer test_rumble_writer(gpointer opaque)
{
    TestRumbleWriter *writer = opaque;
    uint16_t value = 0;

    while (!g_atomic_int_get(&writer->stop)) {
        value++;
        g_assert_true(xgrid_input_state_write_rumble(0, value, value));
        g_usleep(100);
    }
    return NULL;
}

static char *test_display_name(void)
{
#ifdef _WIN32
    return g_strdup_printf("Local\\XGridDisplayStress-%u",
                           g_random_int());
#else
    return g_strdup_printf("/xgdisp%u", g_random_int());
#endif
}

static bool test_display_open(TestDisplayView *view, const char *name,
                              size_t size)
{
    memset(view, 0, sizeof(*view));

#ifdef _WIN32
    view->mapping = OpenFileMappingA(FILE_MAP_READ, FALSE, name);
    if (view->mapping == NULL) {
        return false;
    }
    view->view = MapViewOfFile(view->mapping, FILE_MAP_READ, 0, 0, size);
    if (view->view == NULL) {
        CloseHandle(view->mapping);
        view->mapping = NULL;
        return false;
    }
#else
    struct stat status;

    view->fd = shm_open(name, O_RDONLY, 0);
    if (view->fd < 0) {
        return false;
    }
    if (fstat(view->fd, &status) != 0 ||
        status.st_size < (off_t)size) {
        close(view->fd);
        view->fd = -1;
        return false;
    }
    view->view = mmap(NULL, size, PROT_READ, MAP_SHARED, view->fd, 0);
    if (view->view == MAP_FAILED) {
        view->view = NULL;
        close(view->fd);
        view->fd = -1;
        return false;
    }
#endif
    return true;
}

static void test_display_close(TestDisplayView *view, size_t size)
{
    if (view->view != NULL) {
#ifdef _WIN32
        UnmapViewOfFile(view->view);
#else
        munmap(view->view, size);
#endif
        view->view = NULL;
    }
#ifdef _WIN32
    if (view->mapping != NULL) {
        CloseHandle(view->mapping);
        view->mapping = NULL;
    }
#else
    if (view->fd >= 0) {
        close(view->fd);
        view->fd = -1;
    }
#endif
}

static gpointer test_display_writer(gpointer opaque)
{
    TestDisplayWriter *writer = opaque;
    uint32_t stride = writer->width * 4;

    while (!g_atomic_int_get(&writer->stop)) {
        for (uint32_t i = 0; i < writer->width * writer->height; i++) {
            uint8_t *pixel = writer->pixels + i * 4;
            pixel[0] = (uint8_t)i;
            pixel[1] = (uint8_t)(i >> 8);
            pixel[2] = (uint8_t)(i >> 16);
            pixel[3] = 0xff;
        }
        xgrid_display_publish(writer->pixels, writer->width, writer->height,
                              stride);
        g_usleep(100);
    }
    return NULL;
}

static void test_display_counter_stress(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    char *name = test_display_name();
    TestDisplayWriter writer;
    TestDisplayView view;
    GThread *thread;
    uint32_t width = 64;
    uint32_t height = 48;
    uint32_t stride = width * 4;
    size_t size = 32 + (size_t)stride * height;
    uint64_t previous = 0;
    int success = 0;
    int torn = 0;

    g_assert_nonnull(context);
    xgrid_display_set_sink(name);

    memset(&writer, 0, sizeof(writer));
    writer.width = width;
    writer.height = height;
    writer.pixels = g_malloc0((size_t)stride * height);
    thread = g_thread_new("display-writer", test_display_writer, &writer);
    memset(&view, 0, sizeof(view));

    for (int attempt = 0; attempt < 200000 && success < 1000; attempt++) {
        uint32_t header[4];
        uint64_t counter;
        const uint8_t *base;

        if (view.view == NULL && !test_display_open(&view, name, size)) {
            g_usleep(1000);
            continue;
        }

        base = view.view;
        memcpy(header, base, sizeof(header));
        if (header[0] != 0x53444758u || header[1] != width ||
            header[2] != height || header[3] != stride) {
            continue;
        }

        counter = __atomic_load_n((const uint64_t *)(base + 16),
                                  __ATOMIC_ACQUIRE);
        if (counter == 0) {
            continue;
        }
        if (counter < previous) {
            torn++;
        }
        previous = counter;
        success++;
    }

    g_atomic_int_set(&writer.stop, 1);
    g_thread_join(thread);
    g_assert_cmpint(success, >, 0);
    g_assert_cmpint(torn, ==, 0);
    g_assert_cmpuint(previous, >, 0);

    test_display_close(&view, size);
    xgrid_context_destroy(context);
#ifndef _WIN32
    shm_unlink(name);
#endif
    g_free(writer.pixels);
    g_free(name);
}

static void test_display_counters_only(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    char *name = test_display_name();
    TestDisplayView view;
    uint32_t width = 64;
    uint32_t height = 48;
    uint32_t stride = width * 4;
    size_t size = 32;
    uint32_t header[4];
    uint64_t counter;

    g_assert_nonnull(context);
    xgrid_display_set_sink(name);
    xgrid_display_set_counters_only(true);
    g_assert_true(xgrid_display_counters_only());

    xgrid_display_publish_counters(width, height, stride);
    g_assert_true(test_display_open(&view, name, size));

    memcpy(header, view.view, sizeof(header));
    g_assert_cmpuint(header[0], ==, 0x53444758u);
    g_assert_cmpuint(header[1], ==, width);
    g_assert_cmpuint(header[2], ==, height);
    g_assert_cmpuint(header[3], ==, stride);

    counter = __atomic_load_n((const uint64_t *)((const uint8_t *)view.view + 16),
                              __ATOMIC_ACQUIRE);
    g_assert_cmpuint(counter, ==, 1);

    xgrid_display_publish_counters(width, height, stride);
    counter = __atomic_load_n((const uint64_t *)((const uint8_t *)view.view + 16),
                              __ATOMIC_ACQUIRE);
    g_assert_cmpuint(counter, ==, 2);

    test_display_close(&view, size);
    xgrid_display_set_counters_only(false);
    g_assert_false(xgrid_display_counters_only());
    xgrid_context_destroy(context);
#ifndef _WIN32
    shm_unlink(name);
#endif
    g_free(name);
}

static void test_display_publish_pixels(void)
{
    enum { W = 9, H = 3, PAD = 8, STRIDE = W * 4 + PAD,
           SINK_SIZE = 32 + STRIDE * H };
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    char *name = test_display_name();
    TestDisplayView view;
    uint8_t bgra[STRIDE * H];
    uint8_t rgba[STRIDE * H];
    uint32_t header[4];
    uint64_t counter;

    g_assert_nonnull(context);
    for (uint32_t y = 0; y < H; y++) {
        for (uint32_t x = 0; x < W; x++) {
            size_t offset = (size_t)y * STRIDE + (size_t)x * 4;
            uint8_t seed = (uint8_t)(y * 16 + x + 1);

            bgra[offset + 0] = seed;
            bgra[offset + 1] = (uint8_t)(seed + 1);
            bgra[offset + 2] = (uint8_t)(seed + 2);
            bgra[offset + 3] = (uint8_t)(seed + 3);
            rgba[offset + 0] = (uint8_t)(seed + 4);
            rgba[offset + 1] = (uint8_t)(seed + 5);
            rgba[offset + 2] = (uint8_t)(seed + 6);
            rgba[offset + 3] = (uint8_t)(seed + 7);
        }
    }

    xgrid_display_set_sink(name);
    xgrid_display_publish(bgra, W, H, STRIDE);
    g_assert_true(test_display_open(&view, name, SINK_SIZE));

    memcpy(header, view.view, sizeof(header));
    g_assert_cmpuint(header[0], ==, 0x53444758u);
    g_assert_cmpuint(header[1], ==, W);
    g_assert_cmpuint(header[2], ==, H);
    g_assert_cmpuint(header[3], ==, STRIDE);
    memcpy(&counter, (const uint8_t *)view.view + 16, sizeof(counter));
    g_assert_cmpuint(counter, ==, 1);

    for (uint32_t y = 0; y < H; y++) {
        const uint8_t *src =
            bgra + (size_t)(H - 1 - y) * STRIDE;
        const uint8_t *dst =
            (const uint8_t *)view.view + 32 + (size_t)y * STRIDE;

        g_assert_cmpmem(dst, (size_t)W * 4, src, (size_t)W * 4);
    }

    xgrid_display_publish_rgba(rgba, W, H, STRIDE);
    memcpy(&counter, (const uint8_t *)view.view + 16, sizeof(counter));
    g_assert_cmpuint(counter, ==, 2);

    for (uint32_t y = 0; y < H; y++) {
        const uint8_t *src = rgba + (size_t)y * STRIDE;
        const uint8_t *dst =
            (const uint8_t *)view.view + 32 + (size_t)y * STRIDE;

        for (uint32_t x = 0; x < W; x++) {
            g_assert_cmpuint(dst[x * 4 + 0], ==, src[x * 4 + 2]);
            g_assert_cmpuint(dst[x * 4 + 1], ==, src[x * 4 + 1]);
            g_assert_cmpuint(dst[x * 4 + 2], ==, src[x * 4 + 0]);
            g_assert_cmpuint(dst[x * 4 + 3], ==, src[x * 4 + 3]);
        }
    }

    test_display_close(&view, SINK_SIZE);
    xgrid_context_destroy(context);
#ifndef _WIN32
    shm_unlink(name);
#endif
    g_free(name);
}

static void test_display_capture_stats(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    uint32_t capture_us = 0;
    uint32_t readback_us = 0;
    uint32_t encode_us = 0;

    g_assert_nonnull(context);
    xgrid_present_note_capture(120, 100, 20);
    g_assert_true(xgrid_present_get_capture(&capture_us, &readback_us,
                                            &encode_us));
    g_assert_cmpuint(capture_us, ==, 120);
    g_assert_cmpuint(readback_us, ==, 100);
    g_assert_cmpuint(encode_us, ==, 20);

    xgrid_present_note_capture(0, 0, 0);
    g_assert_true(xgrid_present_get_capture(&capture_us, &readback_us,
                                            &encode_us));
    g_assert_cmpuint(capture_us, ==, 0);
    g_assert_cmpuint(readback_us, ==, 0);
    g_assert_cmpuint(encode_us, ==, 0);

    xgrid_context_destroy(context);
}

static void test_input_seqlock_stress(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    char *name = test_input_name();
    TestInputSection section;
    TestPadWriter pad_writer;
    TestRumbleWriter rumble_writer;
    GThread *pad_thread;
    GThread *rumble_thread;
    uint32_t values[8];
    uint8_t *rumble;
    int pad_success = 0;
    int pad_torn = 0;
    int rumble_success = 0;
    int rumble_torn = 0;

    g_assert_nonnull(context);
    g_assert_true(test_input_section_create(&section, name));
    test_input_section_init(&section);
    xgrid_input_state_set_sink(name);
    g_assert_true(xgrid_input_state_enabled());

    memset(&pad_writer, 0, sizeof(pad_writer));
    pad_writer.view = section.view;
    pad_thread = g_thread_new("pad-writer", test_pad_writer, &pad_writer);

    for (int attempt = 0; attempt < 200000 && pad_success < 1000; attempt++) {
        uint64_t publish = 0;
        if (xgrid_input_state_read(0, values, &publish)) {
            pad_success++;
            for (int i = 1; i < 7; i++) {
                if (values[i] != values[0]) {
                    pad_torn++;
                }
            }
            if ((values[7] & 1u) != 0 || publish != values[0]) {
                pad_torn++;
            }
        }
    }

    g_atomic_int_set(&pad_writer.stop, 1);
    g_thread_join(pad_thread);
    uint64_t publish = 0;
    g_assert_true(xgrid_input_state_read(0, values, &publish));
    for (int i = 1; i < 7; i++) {
        g_assert_cmpuint(values[i], ==, values[0]);
    }
    g_assert_cmpuint(publish, ==, values[0]);
    g_assert_cmpint(values[7] & 1u, ==, 0);
    g_assert_cmpint(pad_success, >, 0);
    g_assert_cmpint(pad_torn, ==, 0);

    memset(&rumble_writer, 0, sizeof(rumble_writer));
    rumble = (uint8_t *)section.view + XGRID_INPUT_HEADER + XGRID_INPUT_INPUT;
    rumble_thread = g_thread_new("rumble-writer", test_rumble_writer,
                                 &rumble_writer);

    for (int attempt = 0; attempt < 200000 && rumble_success < 1000;
         attempt++) {
        uint32_t before = __atomic_load_n((uint32_t *)(rumble + 4),
                                          __ATOMIC_ACQUIRE);
        uint16_t left;
        uint16_t right;
        uint32_t after;

        if ((before & 1u) != 0) {
            continue;
        }
        memcpy(&left, rumble, sizeof(left));
        memcpy(&right, rumble + sizeof(left), sizeof(right));
        __atomic_thread_fence(__ATOMIC_ACQUIRE);
        after = __atomic_load_n((uint32_t *)(rumble + 4), __ATOMIC_ACQUIRE);
        if (before == after) {
            rumble_success++;
            if (left != right || (after & 1u) != 0) {
                rumble_torn++;
            }
        }
    }

    g_atomic_int_set(&rumble_writer.stop, 1);
    g_thread_join(rumble_thread);
    g_assert_cmpint(rumble_success, >, 0);
    g_assert_cmpint(rumble_torn, ==, 0);

    xgrid_context_destroy(context);
    test_input_section_destroy(&section, name);
    g_free(name);
}

static void test_input_mouse(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));
    char *name = test_input_name();
    TestInputSection section;
    uint8_t *record;
    uint32_t flags = XGRID_INPUT_MOUSE_CAPTURE;
    uint32_t sequence;
    int32_t dx;
    int32_t dy;
    uint32_t buttons;

    g_assert_nonnull(context);
    g_assert_true(test_input_section_create(&section, name));
    test_input_section_init(&section);
    xgrid_input_state_set_sink(name);
    g_assert_true(xgrid_input_state_enabled());
    g_assert_false(xgrid_input_state_mouse_wanted());

    memcpy((uint8_t *)section.view + XGRID_INPUT_MOUSE_FLAGS_OFFSET, &flags,
           sizeof(flags));
    g_assert_true(xgrid_input_state_mouse_wanted());
    flags = 0;
    memcpy((uint8_t *)section.view + XGRID_INPUT_MOUSE_FLAGS_OFFSET, &flags,
           sizeof(flags));
    g_assert_false(xgrid_input_state_mouse_wanted());

    record = (uint8_t *)section.view + XGRID_INPUT_MOUSE_OFFSET;
    xgrid_input_state_mouse_move(1.5f, -0.25f);
    xgrid_input_state_mouse_move(0.75f, -1.0f);
    sequence = __atomic_load_n((uint32_t *)(record + 12), __ATOMIC_ACQUIRE);
    memcpy(&dx, record, sizeof(dx));
    memcpy(&dy, record + 4, sizeof(dy));
    memcpy(&buttons, record + 8, sizeof(buttons));
    g_assert_cmpuint(sequence & 1u, ==, 0);
    g_assert_cmpint(dx, ==, 2);
    g_assert_cmpint(dy, ==, -1);
    g_assert_cmpuint(buttons, ==, 0);

    xgrid_input_state_mouse_buttons(0xffffffffu);
    memcpy(&buttons, record + 8, sizeof(buttons));
    g_assert_cmpuint(buttons, ==, 0x1fu);

    xgrid_input_state_mouse_clear();
    memcpy(&buttons, record + 8, sizeof(buttons));
    memcpy(&dx, record, sizeof(dx));
    g_assert_cmpuint(buttons, ==, 0);
    g_assert_cmpint(dx, ==, 2);

    xgrid_context_destroy(context);
    test_input_section_destroy(&section, name);
    g_free(name);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/context/one-context", test_one_context);
    g_test_add_func("/xgrid/context/one-machine", test_one_machine_per_process);
    g_test_add_func("/xgrid/context/main-command",
                    test_main_command_requires_running_machine);
    g_test_add_func("/xgrid/context/display", test_display_belongs_to_context);
    g_test_add_func("/xgrid/context/input", test_input_belongs_to_context);
    g_test_add_func("/xgrid/context/input-stress",
                    test_input_seqlock_stress);
    g_test_add_func("/xgrid/context/input-mouse", test_input_mouse);
    g_test_add_func("/xgrid/context/display-stress",
                    test_display_counter_stress);
    g_test_add_func("/xgrid/context/display-counters",
                    test_display_counters_only);
    g_test_add_func("/xgrid/context/display-publish",
                    test_display_publish_pixels);
    g_test_add_func("/xgrid/context/display-capture",
                    test_display_capture_stats);
    g_test_add_func("/xgrid/context/private-state",
                    test_private_state_belongs_to_context);
    g_test_add_func("/xgrid/context/machine", test_machine_belongs_to_context);
    g_test_add_func("/xgrid/context/config", test_config_belongs_to_context);
    g_test_add_func("/xgrid/context/host-audio",
                    test_host_audio_belongs_to_context);

    return g_test_run();
}
