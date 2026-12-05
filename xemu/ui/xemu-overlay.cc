/*
 * XGrid core-drawn presentation overlay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See ui/xemu-overlay.h. The panel is rasterised on the CPU with the VGA font
 * the console already ships, then uploaded once per change by the presenter.
 * Text and background are drawn into a small RGBA bitmap; no part of the
 * console picture is read, copied or modified here.
 */

#include "qemu/osdep.h"

#include <stdio.h>
#include <string.h>

#include "ui/xemu-overlay.h"
#include "ui/xemu-settings.h"
#include "ui/vgafont.h"
#include "../xgrid-core/display/xgrid-display.h"

extern "C" {
#include "../xgrid-core/abi/xgrid-core-internal.h"
}

#define XEMU_OVERLAY_FONT_WIDTH 8
#define XEMU_OVERLAY_FONT_HEIGHT 16
#define XEMU_OVERLAY_MARGIN 12
#define XEMU_OVERLAY_PADDING 8
#define XEMU_OVERLAY_LINE_GAP 2
#define XEMU_OVERLAY_STATS_INTERVAL_US (250 * 1000)
#define XEMU_OVERLAY_FPS_INTERVAL_US (500 * 1000)

static uint8_t *g_pixels;
static int g_pixels_width;
static int g_pixels_height;
static uint32_t g_serial;
static char g_last_text[2048];
static int g_last_scale;

static int64_t g_last_present_us;
static int64_t g_fps_window_us;
static uint32_t g_fps_frames;
static double g_present_fps;
static double g_present_frame_ms;

static XGridCoreStatsEx g_stats;
static bool g_stats_valid;
static int64_t g_stats_sample_us;

static int overlay_scale(int surface_height)
{
    if (surface_height >= 1600) {
        return 3;
    }
    if (surface_height >= 900) {
        return 2;
    }
    return 1;
}

static const char *overlay_renderer_name(void)
{
    switch (g_config.display.renderer) {
    case CONFIG_DISPLAY_RENDERER_OPENGL:
        return "OpenGL";
    case CONFIG_DISPLAY_RENDERER_VULKAN:
        return "Vulkan";
    case CONFIG_DISPLAY_RENDERER_NULL:
        return "NULL";
    default:
        return "unknown";
    }
}

static const char *overlay_audio_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "WASAPI shared";
    case 2:
        return "WASAPI exclusive";
    case 3:
        return "silent";
    default:
        return "none";
    }
}

static const char *overlay_present_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "vsync";
    case 2:
        return "mailbox";
    case 3:
        return "immediate";
    case 4:
        return "VRR";
    default:
        return "auto";
    }
}

static const char *overlay_hdr_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "HDR10";
    case 2:
        return "scRGB";
    default:
        return "SDR";
    }
}

static void overlay_count_present(int64_t now)
{
    if (g_last_present_us != 0) {
        double delta_ms = (now - g_last_present_us) / 1000.0;
        g_present_frame_ms = g_present_frame_ms == 0.0
                                 ? delta_ms
                                 : g_present_frame_ms * 0.9 + delta_ms * 0.1;
    }
    g_last_present_us = now;

    if (g_fps_window_us == 0) {
        g_fps_window_us = now;
    }
    g_fps_frames++;
    int64_t elapsed = now - g_fps_window_us;
    if (elapsed >= XEMU_OVERLAY_FPS_INTERVAL_US) {
        g_present_fps = g_fps_frames * 1000000.0 / (double)elapsed;
        g_fps_frames = 0;
        g_fps_window_us = now;
    }
}

static void overlay_sample_stats(int64_t now)
{
    if (g_stats_valid && now - g_stats_sample_us < XEMU_OVERLAY_STATS_INTERVAL_US) {
        return;
    }

    XGridCoreStatsEx stats;
    memset(&stats, 0, sizeof(stats));
    if (xgrid_internal_get_stats_ex(&stats, sizeof(stats)) == 0) {
        g_stats = stats;
        g_stats_valid = true;
        g_stats_sample_us = now;
    }
}

static void overlay_diagnostics_text(char *text, size_t size)
{
    const XGridCoreStatsEx *stats = &g_stats;

    if (!g_stats_valid) {
        snprintf(text, size, "Diagnostics\nCollecting core statistics...");
        return;
    }

    double guest_frame_ms = stats->frame_time_us > 0
                                ? stats->frame_time_us / 1000.0
                                : (stats->frame_rate > 0
                                       ? 1000.0 / stats->frame_rate
                                       : 0.0);
    char refresh[16];
    if (stats->display_hz > 0) {
        snprintf(refresh, sizeof(refresh), "%u Hz", stats->display_hz);
    } else {
        snprintf(refresh, sizeof(refresh), "unknown");
    }

    snprintf(text, size,
             "Diagnostics\n"
             "Guest (CPU/game) FPS   %u\n"
             "Output (present) FPS   %.1f\n"
             "Display refresh        %s\n"
             "Presentation           %s / %s\n"
             "Guest frame time       %.2f ms  (p95 %.2f, p99 %.2f)\n"
             "Guest 1%% low          %u FPS\n"
             "Present frame time     %.2f ms  late %u (max %u us)\n"
             "Draw calls             %u\n"
             "VRAM                   %u MB\n"
             "Renderer               %s\n"
             "Audio                  %s\n"
             "Audio format           %u Hz / %u frames\n"
             "Audio queued           %u frames  underruns %llu\n"
             "Work                   tex %u  surf %u/%u  s2t %u/%u\n"
             "Shader/pipeline        %u/%u  inline %u\n"
             "Guest frames           %llu",
             stats->frame_rate, g_present_fps, refresh,
             overlay_present_name(stats->present_mode),
             overlay_hdr_name(stats->hdr_mode), guest_frame_ms,
             stats->frame_time_p95_us / 1000.0,
             stats->frame_time_p99_us / 1000.0, stats->one_percent_low_fps,
             g_present_frame_ms, stats->present_late_count,
             stats->present_late_max_us, stats->draw_calls,
             stats->vram_bytes / (1024u * 1024u), overlay_renderer_name(),
             overlay_audio_name(stats->audio_mode), stats->audio_frequency,
             stats->audio_buffer_frames, stats->audio_padding_frames,
             (unsigned long long)stats->audio_underruns,
             stats->texture_uploads, stats->surface_downloads,
             stats->surface_uploads, stats->surface_to_texture,
             stats->surface_to_texture_fallbacks, stats->shader_generations,
             stats->pipeline_binds, stats->inline_draws,
             (unsigned long long)stats->frame_count);
}

static void overlay_fps_text(char *text, size_t size)
{
    snprintf(text, size, "%.0f FPS  %.1f ms", g_present_fps,
             g_present_frame_ms);
}

static int overlay_line_count(const char *text)
{
    int lines = 1;

    for (const char *p = text; *p != '\0'; p++) {
        if (*p == '\n') {
            lines++;
        }
    }
    return lines;
}

static int overlay_max(int a, int b)
{
    return a > b ? a : b;
}

static int overlay_text_width(const char *text)
{
    int widest = 0;
    int current = 0;

    for (const char *p = text; *p != '\0'; p++) {
        if (*p == '\n') {
            widest = overlay_max(widest, current);
            current = 0;
        } else {
            current++;
        }
    }
    return overlay_max(widest, current);
}

static void overlay_fill(uint8_t *pixels, int width, int x, int y, int w, int h,
                         uint8_t r, uint8_t g, uint8_t b, uint8_t a)
{
    for (int row = y; row < y + h; row++) {
        uint8_t *dst = pixels + ((size_t)row * width + x) * 4;
        for (int col = 0; col < w; col++) {
            dst[col * 4 + 0] = r;
            dst[col * 4 + 1] = g;
            dst[col * 4 + 2] = b;
            dst[col * 4 + 3] = a;
        }
    }
}

static void overlay_draw_glyph(uint8_t *pixels, int width, int x, int y,
                               int scale, unsigned char ch)
{
    const uint8_t *glyph = vgafont16 + (size_t)ch * XEMU_OVERLAY_FONT_HEIGHT;

    for (int row = 0; row < XEMU_OVERLAY_FONT_HEIGHT; row++) {
        uint8_t bits = glyph[row];
        for (int col = 0; col < XEMU_OVERLAY_FONT_WIDTH; col++) {
            if ((bits & (1u << (XEMU_OVERLAY_FONT_WIDTH - 1 - col))) == 0) {
                continue;
            }
            overlay_fill(pixels, width, x + col * scale, y + row * scale,
                         scale, scale, 255, 255, 255, 255);
        }
    }
}

static void overlay_rasterise(const char *text, int scale)
{
    int padding = XEMU_OVERLAY_PADDING * scale;
    int glyph_w = XEMU_OVERLAY_FONT_WIDTH * scale;
    int glyph_h = XEMU_OVERLAY_FONT_HEIGHT * scale;
    int line_step = glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
    int lines = overlay_line_count(text);
    int width = overlay_text_width(text) * glyph_w + padding * 2;
    int height = lines * line_step - XEMU_OVERLAY_LINE_GAP * scale +
                 padding * 2;

    if (width != g_pixels_width || height != g_pixels_height ||
        g_pixels == NULL) {
        g_free(g_pixels);
        g_pixels = static_cast<uint8_t *>(
            g_malloc0((size_t)width * height * 4));
        g_pixels_width = width;
        g_pixels_height = height;
    }

    overlay_fill(g_pixels, width, 0, 0, width, height, 0, 0, 0, 190);

    int line = 0;
    const char *cursor = text;
    while (cursor != NULL) {
        const char *end = strchr(cursor, '\n');
        int length = end != NULL ? (int)(end - cursor) : (int)strlen(cursor);
        int x = padding;
        int y = padding + line * line_step;

        for (int i = 0; i < length; i++) {
            unsigned char ch = (unsigned char)cursor[i];
            if (ch >= 32 && ch < 128) {
                overlay_draw_glyph(g_pixels, width, x, y, scale, ch);
            }
            x += glyph_w;
        }

        line++;
        cursor = end != NULL ? end + 1 : NULL;
    }

    g_serial++;
}

bool xemu_overlay_frame(int surface_width, int surface_height,
                        XemuOverlayFrame *frame)
{
    bool fps = xgrid_present_overlay();
    bool diagnostics = xgrid_present_diagnostic_overlay();
    int64_t now = g_get_monotonic_time();

    if (frame == NULL) {
        return false;
    }

    overlay_count_present(now);

    if (!fps && !diagnostics) {
        return false;
    }

    if (surface_width <= 0 || surface_height <= 0) {
        return false;
    }

    int scale = overlay_scale(surface_height);
    char text[2048];

    if (diagnostics) {
        overlay_sample_stats(now);
        overlay_diagnostics_text(text, sizeof(text));
    } else {
        overlay_fps_text(text, sizeof(text));
    }

    /*
     * A narrow window must not clip the panel. Reduce the glyph scale until
     * the panel fits, down to the native 8x16 font.
     */
    int columns = overlay_text_width(text);
    int unscaled_width =
        columns * XEMU_OVERLAY_FONT_WIDTH + 2 * XEMU_OVERLAY_PADDING;
    while (scale > 1 &&
           unscaled_width * scale > surface_width - 2 * XEMU_OVERLAY_MARGIN) {
        scale--;
    }

    /*
     * Rebuild only when the content or the scale changed. The serial drives
     * the presenter's texture upload, so an unchanged panel is free.
     */
    if (strcmp(g_last_text, text) != 0 || g_last_scale != scale ||
        g_pixels == NULL) {
        overlay_rasterise(text, scale);
        snprintf(g_last_text, sizeof(g_last_text), "%s", text);
        g_last_scale = scale;
    }

    frame->pixels = g_pixels;
    frame->width = g_pixels_width;
    frame->height = g_pixels_height;
    frame->x = XEMU_OVERLAY_MARGIN;
    frame->y = XEMU_OVERLAY_MARGIN;
    frame->serial = g_serial;
    return true;
}

void xemu_overlay_shutdown(void)
{
    g_free(g_pixels);
    g_pixels = NULL;
    g_pixels_width = 0;
    g_pixels_height = 0;
    g_last_text[0] = '\0';
    g_last_scale = 0;
    g_stats_valid = false;
    g_last_present_us = 0;
    g_fps_window_us = 0;
    g_fps_frames = 0;
    g_present_fps = 0.0;
    g_present_frame_ms = 0.0;
}
