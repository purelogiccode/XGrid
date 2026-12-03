/*
 * XGrid host display sink.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See display/xgrid-display.h. Windows publishes into a named file mapping;
 * other hosts use a POSIX shared-memory object. Both carry the same 32-byte
 * header and top-down BGRA frame, so the shell reads either one the same way.
 */

#include "xgrid-display.h"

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

static char g_configured_name[256];
static XGridDisplayFrameCallback g_frame_callback;
static void *g_frame_callback_opaque;

static void *g_view;
static uint32_t g_capacity;
static uint32_t g_width;
static uint32_t g_height;
static uint32_t g_stride;
static uint64_t g_frame;

/* Presentation lateness is written by the render thread every frame. */
static atomic_uint_fast64_t g_present_late_count = ATOMIC_VAR_INIT(0);
static atomic_uint g_present_late_max_us = ATOMIC_VAR_INIT(0);

#define XGRID_FRAME_LIMIT_MAX 1000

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

void xgrid_present_note_late(uint32_t late_us)
{
    unsigned int previous;

    if (late_us == 0) {
        return;
    }

    atomic_fetch_add_explicit(&g_present_late_count, 1, memory_order_relaxed);
    previous = atomic_load_explicit(&g_present_late_max_us, memory_order_relaxed);
    while (late_us > previous &&
           !atomic_compare_exchange_weak_explicit(
               &g_present_late_max_us, &previous, late_us,
               memory_order_relaxed, memory_order_relaxed)) {
    }
}

void xgrid_present_get_late(uint64_t *count, uint32_t *max_us)
{
    if (count != NULL) {
        *count = atomic_load_explicit(&g_present_late_count,
                                      memory_order_relaxed);
    }
    if (max_us != NULL) {
        *max_us = atomic_load_explicit(&g_present_late_max_us,
                                       memory_order_relaxed);
    }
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
    if (brightness != NULL) {
        *brightness =
            xgrid_setting_get(XGRID_SETTING_PRESENT_BRIGHTNESS, NULL);
    }
    if (contrast != NULL) {
        *contrast = xgrid_setting_get(XGRID_SETTING_PRESENT_CONTRAST, NULL);
    }
    if (saturation != NULL) {
        *saturation =
            xgrid_setting_get(XGRID_SETTING_PRESENT_SATURATION, NULL);
    }
    if (gamma != NULL) {
        *gamma = xgrid_setting_get(XGRID_SETTING_PRESENT_GAMMA, NULL);
    }
    return true;
}

int xgrid_present_set_geometry(int integer_scale, int overscan)
{
    if (overscan < 0 || overscan > XGRID_OVERSCAN_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_INTEGER_SCALE,
                          integer_scale != 0 ? 1 : 0);
    xgrid_present_setting(XGRID_SETTING_PRESENT_OVERSCAN, overscan);
    return 0;
}

bool xgrid_present_geometry(int *integer_scale, int *overscan)
{
    if (integer_scale != NULL) {
        *integer_scale =
            xgrid_setting_get(XGRID_SETTING_PRESENT_INTEGER_SCALE, NULL) != 0;
    }
    if (overscan != NULL) {
        *overscan = xgrid_setting_get(XGRID_SETTING_PRESENT_OVERSCAN, NULL);
    }
    return true;
}

int xgrid_present_set_frame_limit(int fps)
{
    if (fps < 0 || fps > XGRID_FRAME_LIMIT_MAX) {
        return -1;
    }

    xgrid_present_setting(XGRID_SETTING_PRESENT_FPS_LIMIT, fps);
    return 0;
}

int xgrid_present_frame_limit(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FPS_LIMIT, NULL);
}

void xgrid_present_set_frame_skip(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_PRESENT_FRAME_SKIP, enabled ? 1 : 0);
}

bool xgrid_present_frame_skip(void)
{
    return xgrid_setting_get(XGRID_SETTING_PRESENT_FRAME_SKIP, NULL) != 0;
}

static const char *sink_name(void)
{
    static char name[256];
    const char *configured;

    if (g_configured_name[0] != '\0') {
        return g_configured_name;
    }

    configured = getenv("XGRID_DISPLAY_SHM");

    if (configured == NULL || configured[0] == '\0') {
        return NULL;
    }

    snprintf(name, sizeof(name), "%s", configured);
    return name;
}

#ifdef _WIN32

static HANDLE g_mapping;

static void platform_release_section(bool unlink_object)
{
    (void)unlink_object;

    if (g_view != NULL) {
        UnmapViewOfFile(g_view);
        g_view = NULL;
    }

    if (g_mapping != NULL) {
        CloseHandle(g_mapping);
        g_mapping = NULL;
    }

    g_capacity = 0;
}

static bool platform_map_section(uint32_t size, uint32_t width,
                                 uint32_t height, uint32_t stride)
{
    const char *name = sink_name();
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

    g_mapping = mapping;
    g_view = view;
    return true;
}

#else

static int g_fd = -1;
static char g_mapped_name[256];
static bool g_cleanup_registered;

static void platform_release_section(bool unlink_object)
{
    if (g_view != NULL) {
        munmap(g_view, g_capacity);
        g_view = NULL;
    }

    if (g_fd >= 0) {
        close(g_fd);
        g_fd = -1;
    }

    if (unlink_object && g_mapped_name[0] != '\0') {
        shm_unlink(g_mapped_name);
        g_mapped_name[0] = '\0';
    }

    g_capacity = 0;
}

static void platform_cleanup(void)
{
    platform_release_section(true);
}

static bool platform_map_section(uint32_t size, uint32_t width,
                                 uint32_t height, uint32_t stride)
{
    const char *name = sink_name();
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

    g_fd = fd;
    g_view = view;
    snprintf(g_mapped_name, sizeof(g_mapped_name), "%s", name);
    return true;
}

#endif /* _WIN32 */

void xgrid_display_set_sink(const char *name)
{
    if (name == NULL || name[0] == '\0') {
        g_configured_name[0] = '\0';
        return;
    }

    snprintf(g_configured_name, sizeof(g_configured_name), "%s", name);
}

bool xgrid_embed_enabled(void)
{
    /*
     * The shell sets the ABI value for in-process hosting (Windows) and
     * XGRID_EMBED for the separate-process hosts. Linux X11 reparents the SDL
     * window into the shell; macOS remains a separate window until the core
     * can be hosted in-process there.
     */
    return xgrid_setting_get(XGRID_SETTING_EMBED, NULL) != 0;
}

void xgrid_present_set_embed(bool enabled)
{
    xgrid_present_setting(XGRID_SETTING_EMBED, enabled ? 1 : 0);
}

bool xgrid_display_enabled(void)
{
    return sink_name() != NULL;
}

void xgrid_display_set_frame_callback(XGridDisplayFrameCallback callback,
                                      void *opaque)
{
    g_frame_callback = callback;
    g_frame_callback_opaque = opaque;
}

static bool map_section(uint32_t width, uint32_t height, uint32_t stride)
{
    uint32_t size;
    const char *name = sink_name();

    if (name == NULL || stride == 0) {
        return false;
    }

    if (height != 0 &&
        (uint64_t)stride > (0xFFFFFFFFu - XGRID_DISPLAY_HEADER) / height) {
        return false;
    }

    size = XGRID_DISPLAY_HEADER + stride * height;

    if (g_view != NULL && g_capacity >= size && g_width == width &&
        g_height == height) {
        return true;
    }

    if (g_view != NULL) {
        platform_release_section(false);
    }

    if (!platform_map_section(size, width, height, stride)) {
        return false;
    }

    g_capacity = size;
    g_width = width;
    g_height = height;
    g_stride = stride;
    g_frame = 0;
    return true;
}

void xgrid_display_publish(const void *pixels, uint32_t width, uint32_t height,
                           uint32_t stride)
{
    const uint8_t *source = (const uint8_t *)pixels;
    uint8_t *base;

    if (pixels == NULL || width == 0 || height == 0 ||
        (uint64_t)stride < (uint64_t)width * 4) {
        return;
    }

    if (!map_section(width, height, stride)) {
        return;
    }

    base = (uint8_t *)g_view;
    memcpy(base + 0, &(uint32_t){XGRID_DISPLAY_MAGIC}, 4);
    memcpy(base + 4, &width, 4);
    memcpy(base + 8, &height, 4);
    memcpy(base + 12, &stride, 4);

    /*
     * glReadPixels returns the framebuffer bottom-up (the GL origin is the
     * lower-left corner); the shell draws the pixels top-down, so the rows are
     * written in reverse. A whole-buffer memcpy here presents every frame
     * upside down - the boot animation hides it, a text overlay does not.
     */
    for (uint32_t row = 0; row < height; row++) {
        memcpy(base + XGRID_DISPLAY_HEADER + (size_t)row * stride,
               source + (size_t)(height - 1 - row) * stride,
               (size_t)width * 4);
    }

    /* Pixels first, then the counter, so a reader never sees a torn frame
     * without also seeing the matching count. */
    g_frame++;
    memcpy(base + 16, &g_frame, 8);

    if (g_frame_callback != NULL) {
        g_frame_callback(g_frame_callback_opaque);
    }
}

void xgrid_display_publish_rgba(const void *pixels, uint32_t width,
                                uint32_t height, uint32_t stride)
{
    const uint8_t *source = (const uint8_t *)pixels;
    uint8_t *base;

    if (pixels == NULL || width == 0 || height == 0 ||
        (uint64_t)stride < (uint64_t)width * 4) {
        return;
    }

    if (!map_section(width, height, stride)) {
        return;
    }

    base = (uint8_t *)g_view;
    memcpy(base + 0, &(uint32_t){XGRID_DISPLAY_MAGIC}, 4);
    memcpy(base + 4, &width, 4);
    memcpy(base + 8, &height, 4);
    memcpy(base + 12, &stride, 4);

    /* The reader expects BGRA; the source is RGBA with the top row first. */
    for (uint32_t row = 0; row < height; row++) {
        const uint8_t *src = source + (size_t)row * stride;
        uint8_t *dst = base + XGRID_DISPLAY_HEADER + (size_t)row * stride;
        for (uint32_t x = 0; x < width; x++) {
            dst[0] = src[2];
            dst[1] = src[1];
            dst[2] = src[0];
            dst[3] = src[3];
            src += 4;
            dst += 4;
        }
    }

    g_frame++;
    memcpy(base + 16, &g_frame, 8);

    if (g_frame_callback != NULL) {
        g_frame_callback(g_frame_callback_opaque);
    }
}
