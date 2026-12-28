/*
 * XGrid host display sink.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See display/xgrid-display.h. Windows publishes into a named file mapping;
 * other hosts use a POSIX shared-memory object. Both carry the same 32-byte
 * header and top-down BGRA frame, so the shell reads either one the same way.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include "xgrid-display.h"
#include "xgrid-frame.h"
#include "../context/xgrid-context.h"
#include "../settings/xgrid-settings.h"

#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <fcntl.h>
#include <sys/mman.h>
#include <unistd.h>
#endif

#define XGRID_DISPLAY_MAGIC 0x53444758u /* 'XGDS' little endian */
#define XGRID_DISPLAY_HEADER 32u

struct XGridDisplay {
    char configured_name[256];
    XGridDisplayFrameCallback frame_callback;
    void *frame_callback_opaque;

    void *view;
    uint32_t capacity;
    uint32_t width;
    uint32_t height;
    uint32_t stride;
    uint64_t frame;
    bool counters_only;

    /* Presentation lateness is written by the render thread every frame. */
    atomic_uint_fast64_t present_late_count;
    atomic_uint present_late_max_us;

    /* Last capture path cost: total, readback and encode, in microseconds. */
    atomic_uint capture_us;
    atomic_uint readback_us;
    atomic_uint encode_us;

    /* One outstanding core-frame hash request for the render thread. */
    QemuMutex frame_hash_mutex;
    QemuCond frame_hash_cond;
    bool frame_hash_lock_ready;
    bool frame_hash_pending;
    bool frame_hash_success;
    uint64_t frame_hash_generation;
    uint64_t frame_hash_result_frame;
    uint32_t frame_hash_hash;
    uint32_t frame_hash_width;
    uint32_t frame_hash_height;
    atomic_bool frame_hash_requested;

#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
#endif
    char mapped_name[256];
};

static XGridDisplay *g_process_display;

static void platform_release_section(XGridDisplay *display, bool unlink_object);

XGridDisplay *xgrid_display_create(void)
{
    XGridDisplay *display = calloc(1, sizeof(*display));

    if (display == NULL) {
        return NULL;
    }

    atomic_init(&display->present_late_count, 0);
    atomic_init(&display->present_late_max_us, 0);
    atomic_init(&display->capture_us, 0);
    atomic_init(&display->readback_us, 0);
    atomic_init(&display->encode_us, 0);
    atomic_init(&display->frame_hash_requested, false);
    qemu_mutex_init(&display->frame_hash_mutex);
    qemu_cond_init(&display->frame_hash_cond);
    display->frame_hash_lock_ready = true;
#ifndef _WIN32
    display->fd = -1;
#endif
    g_process_display = display;
    return display;
}

void xgrid_display_destroy(XGridDisplay *display)
{
    if (display == NULL) {
        return;
    }

    platform_release_section(display, true);
    if (display->frame_hash_lock_ready) {
        qemu_cond_destroy(&display->frame_hash_cond);
        qemu_mutex_destroy(&display->frame_hash_mutex);
    }
    if (g_process_display == display) {
        g_process_display = NULL;
    }
    free(display);
}

static XGridDisplay *display_current(void)
{
    XGridContext *context = xgrid_context_current();

    return context != NULL ? xgrid_context_display(context) : NULL;
}

static void xgrid_present_setting(XGridSettingKey key, int value)
{
    char error[256];

    (void)xgrid_context_ensure(error, sizeof(error));
    if (xgrid_setting_set(key, value, XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_one(key);
    }
}

int xgrid_present_set_filter(int filter)
{
    if (filter < XGRID_FILTER_NEAREST || filter > XGRID_FILTER_FSR) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_FILTER, filter);
    return 0;
}

int xgrid_present_filter(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FILTER, NULL);
}

void xgrid_present_set_overlay(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_FPS_OVERLAY, enabled ? 1 : 0);
}

bool xgrid_present_overlay(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_OVERLAY, NULL) != 0;
}

void xgrid_present_set_diagnostic_overlay(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY,
                          enabled ? 1 : 0);
}

bool xgrid_present_diagnostic_overlay(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY, NULL) !=
           0;
}

void xgrid_present_set_input_overlay(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_INPUT_OVERLAY, enabled ? 1 : 0);
}

bool xgrid_present_input_overlay(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_INPUT_OVERLAY, NULL) != 0;
}

void xgrid_present_set_stats_overlay(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_STATS_OVERLAY,
                          enabled ? 1 : 0);
}

bool xgrid_present_stats_overlay(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_STATS_OVERLAY, NULL) != 0;
}

bool xgrid_display_frame_hash_pending(uint64_t *generation)
{
    XGridDisplay *display = display_current();
    bool pending;

    if (display == NULL ||
        !atomic_load_explicit(&display->frame_hash_requested,
                              memory_order_acquire)) {
        return false;
    }

    qemu_mutex_lock(&display->frame_hash_mutex);
    pending = display->frame_hash_pending;
    if (pending && generation != NULL) {
        *generation = display->frame_hash_generation;
    }
    qemu_mutex_unlock(&display->frame_hash_mutex);
    return pending;
}

void xgrid_display_report_frame_hash(uint32_t hash, uint64_t frame_count,
                                     uint32_t width, uint32_t height,
                                     uint64_t generation)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        return;
    }

    qemu_mutex_lock(&display->frame_hash_mutex);
    if (display->frame_hash_pending &&
        display->frame_hash_generation == generation) {
        display->frame_hash_success = width > 0 && height > 0;
        display->frame_hash_hash = hash;
        display->frame_hash_result_frame = frame_count;
        display->frame_hash_width = width;
        display->frame_hash_height = height;
        display->frame_hash_pending = false;
        atomic_store_explicit(&display->frame_hash_requested, false,
                              memory_order_release);
        qemu_cond_broadcast(&display->frame_hash_cond);
    }
    qemu_mutex_unlock(&display->frame_hash_mutex);
}

int xgrid_display_request_frame_hash(uint32_t *hash, uint64_t *frame_count,
                                     uint32_t *width, uint32_t *height,
                                     int timeout_ms)
{
    XGridDisplay *display = display_current();
    int64_t deadline;
    int status = 0;

    if (display == NULL) {
        return -1;
    }
    if (timeout_ms <= 0) {
        timeout_ms = 2000;
    }

    qemu_mutex_lock(&display->frame_hash_mutex);
    if (display->frame_hash_pending) {
        qemu_mutex_unlock(&display->frame_hash_mutex);
        return -2;
    }

    display->frame_hash_generation++;
    display->frame_hash_pending = true;
    display->frame_hash_success = false;
    atomic_store_explicit(&display->frame_hash_requested, true,
                          memory_order_release);
    deadline = g_get_monotonic_time() + (int64_t)timeout_ms * 1000;

    while (display->frame_hash_pending) {
        int64_t remaining = deadline - g_get_monotonic_time();
        if (remaining <= 0) {
            display->frame_hash_pending = false;
            atomic_store_explicit(&display->frame_hash_requested, false,
                                  memory_order_release);
            status = -1;
            break;
        }
        qemu_cond_timedwait(&display->frame_hash_cond,
                            &display->frame_hash_mutex,
                            (int)MAX(1, (remaining + 999) / 1000));
    }

    if (status == 0 && !display->frame_hash_success) {
        status = -1;
    }
    if (status == 0) {
        if (hash != NULL) {
            *hash = display->frame_hash_hash;
        }
        if (frame_count != NULL) {
            *frame_count = display->frame_hash_result_frame;
        }
        if (width != NULL) {
            *width = display->frame_hash_width;
        }
        if (height != NULL) {
            *height = display->frame_hash_height;
        }
    }
    qemu_mutex_unlock(&display->frame_hash_mutex);
    return status;
}

void xgrid_present_overlay_options(XGridPresentOverlayOptions *options)
{
    int values[XGRID_SETTING__COUNT];

    if (options == NULL) {
        return;
    }

    xgrid_setting_snapshot(values);
    options->position = values[XGRID_SETTING_PRESENT_OVERLAY_POSITION];
    options->scale = values[XGRID_SETTING_PRESENT_OVERLAY_SCALE];
    options->opacity = values[XGRID_SETTING_PRESENT_OVERLAY_OPACITY];
    options->detail = values[XGRID_SETTING_PRESENT_OVERLAY_DETAIL];
    options->interval_ms = values[XGRID_SETTING_PRESENT_OVERLAY_INTERVAL];
    options->margin = values[XGRID_SETTING_PRESENT_OVERLAY_MARGIN];
}

int xgrid_present_set_overlay_option(int option, int value)
{
    XGridSettingKey key;

    switch (option) {
    case XGRID_OVERLAY_OPTION_POSITION:
        key = XGRID_SETTING_PRESENT_OVERLAY_POSITION;
        break;
    case XGRID_OVERLAY_OPTION_SCALE:
        key = XGRID_SETTING_PRESENT_OVERLAY_SCALE;
        break;
    case XGRID_OVERLAY_OPTION_OPACITY:
        key = XGRID_SETTING_PRESENT_OVERLAY_OPACITY;
        break;
    case XGRID_OVERLAY_OPTION_DETAIL:
        key = XGRID_SETTING_PRESENT_OVERLAY_DETAIL;
        break;
    case XGRID_OVERLAY_OPTION_INTERVAL:
        key = XGRID_SETTING_PRESENT_OVERLAY_INTERVAL;
        break;
    case XGRID_OVERLAY_OPTION_MARGIN:
        key = XGRID_SETTING_PRESENT_OVERLAY_MARGIN;
        break;
    default:
        return -1;
    }

    if (!xgrid_setting_set(key, value, XGRID_SETTING_COMMAND)) {
        return -1;
    }

    xgrid_setting_emit_one(key);
    return 0;
}

void xgrid_present_note_late(uint32_t late_us)
{
    XGridDisplay *display = display_current();
    unsigned int previous;

    if (display == NULL || late_us == 0) {
        return;
    }

    atomic_fetch_add_explicit(&display->present_late_count, 1,
                              memory_order_relaxed);
    previous = atomic_load_explicit(&display->present_late_max_us,
                                    memory_order_relaxed);
    while (late_us > previous &&
           !atomic_compare_exchange_weak_explicit(
               &display->present_late_max_us, &previous, late_us,
               memory_order_relaxed, memory_order_relaxed)) {
    }
}

void xgrid_present_get_late(uint64_t *count, uint32_t *max_us)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        if (count != NULL) {
            *count = 0;
        }
        if (max_us != NULL) {
            *max_us = 0;
        }
        return;
    }

    if (count != NULL) {
        *count = atomic_load_explicit(&display->present_late_count,
                                      memory_order_relaxed);
    }
    if (max_us != NULL) {
        *max_us = atomic_load_explicit(&display->present_late_max_us,
                                       memory_order_relaxed);
    }
}

void xgrid_present_note_capture(uint32_t capture_us, uint32_t readback_us,
                                uint32_t encode_us)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        return;
    }

    atomic_store_explicit(&display->capture_us, capture_us,
                          memory_order_relaxed);
    atomic_store_explicit(&display->readback_us, readback_us,
                          memory_order_relaxed);
    atomic_store_explicit(&display->encode_us, encode_us,
                          memory_order_relaxed);
}

bool xgrid_present_get_capture(uint32_t *capture_us, uint32_t *readback_us,
                               uint32_t *encode_us)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        return false;
    }

    if (capture_us != NULL) {
        *capture_us = atomic_load_explicit(&display->capture_us,
                                           memory_order_relaxed);
    }
    if (readback_us != NULL) {
        *readback_us = atomic_load_explicit(&display->readback_us,
                                            memory_order_relaxed);
    }
    if (encode_us != NULL) {
        *encode_us = atomic_load_explicit(&display->encode_us,
                                          memory_order_relaxed);
    }
    return true;
}

int xgrid_present_set_color(int brightness, int contrast, int saturation,
                            int gamma)
{
    if (brightness < XGRID_COLOR_MIN || brightness > XGRID_COLOR_MAX ||
        contrast < XGRID_COLOR_MIN || contrast > XGRID_COLOR_MAX ||
        saturation < XGRID_COLOR_MIN || saturation > XGRID_COLOR_MAX ||
        gamma < XGRID_GAMMA_MIN || gamma > XGRID_GAMMA_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_BRIGHTNESS, brightness);
    xgrid_present_setting(XGRID_SETTING_PRESENT_CONTRAST, contrast);
    xgrid_present_setting(XGRID_SETTING_PRESENT_SATURATION, saturation);
    xgrid_present_setting(XGRID_SETTING_PRESENT_GAMMA, gamma);
    return 0;
}

bool xgrid_present_color(int *brightness, int *contrast, int *saturation,
                         int *gamma)
{
    int values[XGRID_SETTING__COUNT];

    if (brightness == NULL && contrast == NULL && saturation == NULL &&
        gamma == NULL) {
        return true;
    }

    xgrid_setting_snapshot(values);
    if (brightness != NULL) {
        *brightness = values[XGRID_SETTING_PRESENT_BRIGHTNESS];
    }
    if (contrast != NULL) {
        *contrast = values[XGRID_SETTING_PRESENT_CONTRAST];
    }
    if (saturation != NULL) {
        *saturation = values[XGRID_SETTING_PRESENT_SATURATION];
    }
    if (gamma != NULL) {
        *gamma = values[XGRID_SETTING_PRESENT_GAMMA];
    }
    return true;
}

int xgrid_present_set_geometry(int integer_scale, int overscan)
{
    if (overscan < XGRID_OVERSCAN_MIN || overscan > XGRID_OVERSCAN_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_INTEGER_SCALE,
                          integer_scale != 0 ? 1 : 0);
    xgrid_present_setting(XGRID_SETTING_PRESENT_OVERSCAN, overscan);
    return 0;
}

bool xgrid_present_geometry(int *integer_scale, int *overscan)
{
    int values[XGRID_SETTING__COUNT];

    if (integer_scale == NULL && overscan == NULL) {
        return true;
    }

    xgrid_setting_snapshot(values);
    if (integer_scale != NULL) {
        *integer_scale =
            values[XGRID_SETTING_PRESENT_INTEGER_SCALE] != 0;
    }
    if (overscan != NULL) {
        *overscan = values[XGRID_SETTING_PRESENT_OVERSCAN];
    }
    return true;
}

int xgrid_present_set_crop(int left, int right, int top, int bottom)
{
    if (left < 0 || left > XGRID_CROP_HORIZONTAL_MAX ||
        right < 0 || right > XGRID_CROP_HORIZONTAL_MAX ||
        top < 0 || top > XGRID_CROP_VERTICAL_MAX ||
        bottom < 0 || bottom > XGRID_CROP_VERTICAL_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_CROP_LEFT, left);
    xgrid_present_setting(XGRID_SETTING_PRESENT_CROP_RIGHT, right);
    xgrid_present_setting(XGRID_SETTING_PRESENT_CROP_TOP, top);
    xgrid_present_setting(XGRID_SETTING_PRESENT_CROP_BOTTOM, bottom);
    return 0;
}

void xgrid_present_crop(int *left, int *right, int *top, int *bottom)
{
    int values[XGRID_SETTING__COUNT];

    if (left == NULL && right == NULL && top == NULL && bottom == NULL) {
        return;
    }

    xgrid_setting_snapshot(values);
    if (left != NULL) {
        *left = values[XGRID_SETTING_PRESENT_CROP_LEFT];
    }
    if (right != NULL) {
        *right = values[XGRID_SETTING_PRESENT_CROP_RIGHT];
    }
    if (top != NULL) {
        *top = values[XGRID_SETTING_PRESENT_CROP_TOP];
    }
    if (bottom != NULL) {
        *bottom = values[XGRID_SETTING_PRESENT_CROP_BOTTOM];
    }
}

int xgrid_present_set_anisotropy(int anisotropy)
{
    if (anisotropy != 0 && anisotropy != 2 && anisotropy != 4 &&
        anisotropy != 8 && anisotropy != 16) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_ANISOTROPY, anisotropy);
    return 0;
}

int xgrid_present_anisotropy(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_ANISOTROPY, NULL);
}

void xgrid_present_set_fxaa(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_FXAA, enabled ? 1 : 0);
}

bool xgrid_present_fxaa(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FXAA, NULL) != 0;
}

int xgrid_present_set_downsample(int factor)
{
    if (factor != 0 && factor != 1 && factor != 2 && factor != 4) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_DOWNSAMPLE, factor);
    return 0;
}

int xgrid_present_downsample(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_DOWNSAMPLE, NULL);
}

static void xgrid_present_ensure_context(void)
{
    char error[256];

    (void)xgrid_context_ensure(error, sizeof(error));
}

int xgrid_present_set_preset(const char *path)
{
    xgrid_present_ensure_context();

    if (path == NULL) {
        path = "";
    }
    if (strlen(path) >= XGRID_PRESET_PATH_MAX) {
        return -1;
    }
    if (xgrid_setting_set_string(XGRID_STRING_SETTING_PRESENT_PRESET, path,
                                 XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_string_one(XGRID_STRING_SETTING_PRESENT_PRESET);
    }
    return 0;
}

bool xgrid_present_preset(char *out, size_t size)
{
    return xgrid_setting_get_string(XGRID_STRING_SETTING_PRESENT_PRESET, out,
                                    size, NULL);
}

int xgrid_present_set_preset_params(const char *params)
{
    xgrid_present_ensure_context();

    if (params == NULL) {
        params = "";
    }
    if (strlen(params) >= XGRID_PRESET_PARAMS_MAX) {
        return -1;
    }
    if (xgrid_setting_set_string(XGRID_STRING_SETTING_PRESET_PARAMS, params,
                                 XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_string_one(XGRID_STRING_SETTING_PRESET_PARAMS);
    }
    return 0;
}

bool xgrid_present_preset_params(char *out, size_t size)
{
    return xgrid_setting_get_string(XGRID_STRING_SETTING_PRESET_PARAMS, out,
                                    size, NULL);
}

int xgrid_present_set_frame_limit(int fps)
{
    if (fps < XGRID_FRAME_LIMIT_AUTO || fps > XGRID_FRAME_LIMIT_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_FPS_LIMIT, fps);
    return 0;
}

int xgrid_present_frame_limit(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, NULL);
}

int xgrid_present_resolve_frame_limit(int configured, double display_hz)
{
    int resolved;

    if (configured > 0) {
        return configured <= XGRID_FRAME_LIMIT_MAX ? configured : 0;
    }
    if (configured != XGRID_FRAME_LIMIT_AUTO) {
        return 0;
    }
    if (!(display_hz >= 1.0)) {
        return XGRID_FRAME_LIMIT_FALLBACK;
    }
    if (display_hz >= (double)XGRID_FRAME_LIMIT_MAX) {
        return XGRID_FRAME_LIMIT_MAX;
    }

    resolved = (int)(display_hz + 0.5);
    return resolved > 0 ? resolved : XGRID_FRAME_LIMIT_FALLBACK;
}

void xgrid_present_set_frame_skip(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_FRAME_SKIP, enabled ? 1 : 0);
}

bool xgrid_present_frame_skip(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FRAME_SKIP, NULL) != 0;
}

static const char *sink_name(XGridDisplay *display)
{
    const char *configured;

    if (display != NULL && display->configured_name[0] != '\0') {
        return display->configured_name;
    }

    configured = getenv("XGRID_DISPLAY_SHM");

    if (configured == NULL || configured[0] == '\0') {
        return NULL;
    }

    return configured;
}

#ifdef _WIN32

static void platform_release_section(XGridDisplay *display, bool unlink_object)
{
    (void)unlink_object;

    if (display->view != NULL) {
        UnmapViewOfFile(display->view);
        display->view = NULL;
    }

    if (display->mapping != NULL) {
        CloseHandle(display->mapping);
        display->mapping = NULL;
    }

    display->capacity = 0;
}

static bool platform_map_section(XGridDisplay *display, uint32_t size,
                                 uint32_t width, uint32_t height,
                                 uint32_t stride)
{
    const char *name = sink_name(display);
    HANDLE mapping;
    void *view;

    (void)width;
    (void)height;
    (void)stride;

    if (name == NULL) {
        return false;
    }

    mapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
                                 size, name);
    if (mapping == NULL) {
        return false;
    }

    view = MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0, size);
    if (view == NULL) {
        CloseHandle(mapping);
        return false;
    }

    display->mapping = mapping;
    display->view = view;
    return true;
}

#else

static bool g_cleanup_registered;

static void platform_release_section(XGridDisplay *display, bool unlink_object)
{
    if (display->view != NULL) {
        munmap(display->view, display->capacity);
        display->view = NULL;
    }

    if (display->fd >= 0) {
        close(display->fd);
        display->fd = -1;
    }

    if (unlink_object && display->mapped_name[0] != '\0') {
        shm_unlink(display->mapped_name);
        display->mapped_name[0] = '\0';
    }

    display->capacity = 0;
}

static void platform_cleanup(void)
{
    if (g_process_display != NULL) {
        platform_release_section(g_process_display, true);
    }
}

static bool platform_map_section(XGridDisplay *display, uint32_t size,
                                 uint32_t width, uint32_t height,
                                 uint32_t stride)
{
    const char *name = sink_name(display);
    int fd;
    void *view;

    (void)width;
    (void)height;
    (void)stride;

    if (name == NULL) {
        return false;
    }

    if (!g_cleanup_registered) {
        atexit(platform_cleanup);
        g_cleanup_registered = true;
    }

    fd = shm_open(name, O_CREAT | O_RDWR, 0600);
    if (fd < 0) {
        return false;
    }

    if (ftruncate(fd, (off_t)size) != 0) {
        close(fd);
        return false;
    }

    view = mmap(NULL, size, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    if (view == MAP_FAILED) {
        close(fd);
        return false;
    }

    display->fd = fd;
    display->view = view;
    snprintf(display->mapped_name, sizeof(display->mapped_name), "%s", name);
    return true;
}

#endif /* _WIN32 */

void xgrid_display_set_sink(const char *name)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        return;
    }

    if (name == NULL || name[0] == '\0') {
        display->configured_name[0] = '\0';
        return;
    }

    snprintf(display->configured_name, sizeof(display->configured_name), "%s",
             name);
}

bool xgrid_display_enabled(void)
{
    XGridDisplay *display = display_current();

    return display != NULL && sink_name(display) != NULL;
}

void xgrid_display_set_frame_callback(XGridDisplayFrameCallback callback,
                                      void *opaque)
{
    XGridDisplay *display = display_current();

    if (display == NULL) {
        return;
    }

    display->frame_callback = callback;
    display->frame_callback_opaque = opaque;
}

static bool map_section(XGridDisplay *display, uint32_t width, uint32_t height,
                        uint32_t stride)
{
    uint32_t size;
    uint32_t pixel_bytes = 0;
    const char *name = sink_name(display);

    if (name == NULL || stride == 0) {
        return false;
    }

    if (!display->counters_only) {
        if (height != 0 &&
            (uint64_t)stride >
                (0xFFFFFFFFu - XGRID_DISPLAY_HEADER) / height) {
            return false;
        }
        pixel_bytes = stride * height;
    }

    size = XGRID_DISPLAY_HEADER + pixel_bytes;

    if (display->view != NULL && display->capacity >= size &&
        display->width == width && display->height == height &&
        strcmp(display->mapped_name, name) == 0) {
        return true;
    }

    if (display->view != NULL) {
        platform_release_section(display, false);
    }

    if (!platform_map_section(display, size, width, height, stride)) {
        return false;
    }

    display->capacity = size;
    display->width = width;
    display->height = height;
    display->stride = stride;
    display->frame = 0;
    snprintf(display->mapped_name, sizeof(display->mapped_name), "%s", name);
    return true;
}

static bool map_and_write_header(XGridDisplay *display, uint32_t width,
                                 uint32_t height, uint32_t stride,
                                 uint8_t **base)
{
    if (display == NULL || width == 0 || height == 0 ||
        (uint64_t)stride < (uint64_t)width * 4) {
        return false;
    }

    if (!map_section(display, width, height, stride)) {
        return false;
    }

    *base = (uint8_t *)display->view;
    memcpy(*base + 0, &(uint32_t){XGRID_DISPLAY_MAGIC}, 4);
    memcpy(*base + 4, &width, 4);
    memcpy(*base + 8, &height, 4);
    memcpy(*base + 12, &stride, 4);
    return true;
}

/*
 * Pixels first, then the counter, so a reader never sees a torn frame without
 * also seeing the matching count. The release fence orders the pixel stores
 * before the counter on weakly ordered hosts. In counters-only mode there are
 * no pixels, but the same fence keeps the header stores ordered.
 */
static void publish_frame_counter(XGridDisplay *display)
{
    uint8_t *base = (uint8_t *)display->view;

    atomic_thread_fence(memory_order_release);
    display->frame++;
    memcpy(base + 16, &display->frame, 8);

    if (display->frame_callback != NULL) {
        display->frame_callback(display->frame_callback_opaque);
    }
}

void xgrid_display_set_counters_only(bool enabled)
{
    XGridDisplay *display = display_current();

    if (display == NULL || display->counters_only == enabled) {
        return;
    }

    /*
     * Drop the old section so the next publication maps the new size. The
     * POSIX object is not unlinked: a reader holding the old mapping keeps it
     * until it remaps or disposes, and the next map reuses the same name.
     */
    if (display->view != NULL) {
        platform_release_section(display, false);
    }

    display->counters_only = enabled;
}

bool xgrid_display_counters_only(void)
{
    XGridDisplay *display = display_current();

    return display != NULL && display->counters_only;
}

void xgrid_display_publish_counters(uint32_t width, uint32_t height,
                                    uint32_t stride)
{
    XGridDisplay *display = display_current();
    uint8_t *base;

    if (display == NULL || !display->counters_only) {
        return;
    }

    if (map_and_write_header(display, width, height, stride, &base)) {
        publish_frame_counter(display);
    }
}

void xgrid_display_publish(const void *pixels, uint32_t width, uint32_t height,
                           uint32_t stride)
{
    XGridDisplay *display = display_current();
    const uint8_t *source = (const uint8_t *)pixels;
    uint8_t *base;

    if (display == NULL || pixels == NULL || width == 0 || height == 0 ||
        (uint64_t)stride < (uint64_t)width * 4) {
        return;
    }

    if (!map_and_write_header(display, width, height, stride, &base)) {
        return;
    }

    if (!display->counters_only) {
        /*
         * glReadPixels returns the framebuffer bottom-up (the GL origin is the
         * lower-left corner); the shell draws the pixels top-down, so the rows
         * are written in reverse. A whole-buffer memcpy here presents every
         * frame upside down - the boot animation hides it, a text overlay does
         * not.
         */
        for (uint32_t row = 0; row < height; row++) {
            memcpy(base + XGRID_DISPLAY_HEADER + (size_t)row * stride,
                   source + (size_t)(height - 1 - row) * stride,
                   (size_t)width * 4);
        }
    }

    publish_frame_counter(display);
}

void xgrid_display_publish_rgba(const void *pixels, uint32_t width,
                                uint32_t height, uint32_t stride)
{
    XGridDisplay *display = display_current();
    const uint8_t *source = (const uint8_t *)pixels;
    uint8_t *base;

    if (display == NULL || pixels == NULL || width == 0 || height == 0 ||
        (uint64_t)stride < (uint64_t)width * 4) {
        return;
    }

    if (!map_and_write_header(display, width, height, stride, &base)) {
        return;
    }

    if (!display->counters_only) {
        /* The reader expects BGRA; the source is RGBA with the top row first. */
        for (uint32_t row = 0; row < height; row++) {
            xgrid_frame_row_rgba8_to_bgra8(
                base + XGRID_DISPLAY_HEADER + (size_t)row * stride,
                source + (size_t)row * stride, width);
        }
    }

    publish_frame_counter(display);
}
