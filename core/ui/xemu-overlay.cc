/*
 * XGrid core-drawn presentation overlay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See ui/xemu-overlay.h. The panel is rasterised on the CPU with the VGA font
 * the console already ships, then uploaded once per change by the presenter.
 * Text, background and the frame-time/frame-rate traces are drawn into a small
 * RGBA bitmap; no part of the console picture is read, copied or modified here.
 */

#include "qemu/osdep.h"

#include <atomic>
#include <stdio.h>
#include <string.h>

#include "ui/xemu-overlay.h"
#include "ui/xemu-run.h"
#include "ui/xemu-settings.h"
#include "ui/vgafont.h"
#include "../xgrid-core/display/xgrid-display.h"
#include "../xgrid-core/display/xgrid-speed.h"
#include "../xgrid-core/diagnostics/xgrid-graphs.h"
#include "../xgrid-core/diagnostics/xgrid-host-usage.h"
#include "../xgrid-core/diagnostics/xgrid-stats-overlay.h"
#include "../xgrid-core/input/xgrid-input-record.h"

extern "C" {
#include "../xgrid-core/abi/xgrid-core-internal.h"
}

#define XEMU_OVERLAY_FONT_WIDTH 8
#define XEMU_OVERLAY_FONT_HEIGHT 16
#define XEMU_OVERLAY_PADDING 8
#define XEMU_OVERLAY_LINE_GAP 2
#define XEMU_OVERLAY_GRAPH_HEIGHT 34
#define XEMU_OVERLAY_STATS_GRAPH_HEIGHT 52
#define XEMU_OVERLAY_GRAPH_MIN_WIDTH 260
#define XEMU_OVERLAY_STATS_GRAPH_MIN_WIDTH 300
#define XEMU_OVERLAY_GRAPH_GAP 10
#define XEMU_OVERLAY_FRAME_SAMPLE_MAX 65535
#define XEMU_OVERLAY_STATS_INTERVAL_US (250 * 1000)
#define XEMU_OVERLAY_FPS_INTERVAL_US (500 * 1000)
#define XEMU_OVERLAY_HOST_INTERVAL_US (500 * 1000)
/* Default target used before the core reports a display refresh or limit. */
#define XEMU_OVERLAY_DEFAULT_TARGET_FPS 60.0
/* How long the "Normal speed" badge stays after leaving fast-forward. */
#define XEMU_OVERLAY_SPEED_NOTICE_US (2000 * 1000)

typedef struct OverlayStyle {
    int scale;
    int opacity;
    int detail;
} OverlayStyle;

static uint8_t *g_pixels;
static int g_pixels_width;
static int g_pixels_height;
static uint32_t g_serial;
static char g_last_text[4096];
static OverlayStyle g_last_style;
static int64_t g_last_render_us;
static bool g_speed_initialized;
static int g_last_speed = XGRID_SPEED_MIN;
static int64_t g_speed_changed_us;

static int64_t g_last_present_us;
static int64_t g_last_overlay_present_us;
static int64_t g_fps_window_us;
static uint32_t g_fps_frames;
static double g_present_fps;
static double g_present_frame_ms;

static XGridCoreStatsEx g_stats;
static bool g_stats_valid;
static int64_t g_stats_sample_us;

static XGridHostUsage g_host_usage;
static int64_t g_host_sample_us;

static XGridGraph g_frame_graph;
static XGridGraph g_fps_graph;
static uint64_t g_graph_generation;
static uint64_t g_last_graph_generation;
static bool g_overlay_visible;

static XGridStatsCadence g_stats_cadence;
static XGridStatsCadenceSnapshot g_stats_cadence_snapshot;
static bool g_stats_cadence_snapshot_valid;
static bool g_stats_cadence_sampled;

/* Seqlock publication of the rolling cadence for the control thread. */
static int64_t g_published_cadence_us;
static std::atomic<uint32_t> g_published_seq{0};
static std::atomic<uint64_t> g_published_frames{0};
static std::atomic<uint32_t> g_published_samples{0};
static std::atomic<uint32_t> g_published_p50_us{0};
static std::atomic<uint32_t> g_published_p95_us{0};
static std::atomic<uint32_t> g_published_p99_us{0};
static std::atomic<uint32_t> g_published_max_us{0};
static std::atomic<uint32_t> g_published_mean_us{0};
static bool g_stats_was_enabled;
static double g_stats_target_fps = XEMU_OVERLAY_DEFAULT_TARGET_FPS;
static double g_stats_target_ms =
    1000.0 / XEMU_OVERLAY_DEFAULT_TARGET_FPS;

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

static int overlay_max(int a, int b)
{
    return a > b ? a : b;
}

static int overlay_clamp(int value, int minimum, int maximum)
{
    return value < minimum ? minimum : value > maximum ? maximum : value;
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

static uint16_t overlay_clamp_sample(double value)
{
    if (!(value > 0.0)) {
        return 0;
    }
    if (value >= XEMU_OVERLAY_FRAME_SAMPLE_MAX) {
        return XEMU_OVERLAY_FRAME_SAMPLE_MAX;
    }
    return (uint16_t)(value + 0.5);
}

static uint32_t overlay_cadence_us(double value_ms)
{
    double value_us = value_ms * 1000.0;
    if (!(value_us > 0.0)) {
        return 0;
    }
    if (value_us >= (double)UINT32_MAX) {
        return UINT32_MAX;
    }
    return (uint32_t)(value_us + 0.5);
}

static void overlay_publish_cadence(int64_t now)
{
    if (g_published_cadence_us != 0 &&
        now - g_published_cadence_us < XEMU_OVERLAY_STATS_INTERVAL_US) {
        return;
    }
    g_published_cadence_us = now;

    XGridStatsCadenceSnapshot snapshot;
    bool valid =
        xgrid_stats_cadence_snapshot(&g_stats_cadence, 0.0, &snapshot);
    uint32_t seq = g_published_seq.load(std::memory_order_relaxed);
    g_published_seq.store(seq + 1u, std::memory_order_relaxed);
    std::atomic_thread_fence(std::memory_order_release);
    if (!valid) {
        g_published_samples.store(0, std::memory_order_relaxed);
    } else {
        g_published_p50_us.store(overlay_cadence_us(snapshot.p50_ms),
                                 std::memory_order_relaxed);
        g_published_p95_us.store(overlay_cadence_us(snapshot.p95_ms),
                                 std::memory_order_relaxed);
        g_published_p99_us.store(overlay_cadence_us(snapshot.p99_ms),
                                 std::memory_order_relaxed);
        g_published_max_us.store(overlay_cadence_us(snapshot.max_ms),
                                 std::memory_order_relaxed);
        g_published_mean_us.store(overlay_cadence_us(snapshot.mean_ms),
                                  std::memory_order_relaxed);
        g_published_samples.store(snapshot.samples,
                                  std::memory_order_relaxed);
    }
    g_published_seq.store(seq + 2u, std::memory_order_release);
}

static void overlay_count_present(int64_t now)
{
    if (g_last_present_us != 0) {
        double delta_ms = (now - g_last_present_us) / 1000.0;
        g_present_frame_ms = g_present_frame_ms == 0.0 ?
                                 delta_ms :
                                 g_present_frame_ms * 0.9 + delta_ms * 0.1;
    }
    g_last_present_us = now;
    g_published_frames.fetch_add(1, std::memory_order_relaxed);

    if (g_fps_window_us == 0) {
        g_fps_window_us = now;
    }
    g_fps_frames++;
    int64_t elapsed = now - g_fps_window_us;
    if (elapsed >= XEMU_OVERLAY_FPS_INTERVAL_US) {
        g_present_fps = g_fps_frames * 1000000.0 / (double)elapsed;
        g_fps_frames = 0;
        g_fps_window_us = now;
        xgrid_graph_push(&g_fps_graph,
                         overlay_clamp_sample(g_present_fps * 10.0));
        g_graph_generation++;
    }
    xgrid_stats_cadence_add(&g_stats_cadence, now);
    overlay_publish_cadence(now);
}

static void overlay_sample_stats(int64_t now)
{
    if (g_stats_valid &&
        now - g_stats_sample_us < XEMU_OVERLAY_STATS_INTERVAL_US) {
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

static void overlay_sample_host(int64_t now)
{
    if (g_host_sample_us != 0 &&
        now - g_host_sample_us < XEMU_OVERLAY_HOST_INTERVAL_US) {
        return;
    }

    XGridHostUsage usage;
    if (xgrid_host_usage_sample(&usage)) {
        g_host_usage = usage;
        g_host_sample_us = now;
    }
}

static double overlay_guest_frame_ms(void)
{
    if (g_stats_valid && g_stats.frame_time_us > 0) {
        return g_stats.frame_time_us / 1000.0;
    }

    if (g_stats_valid && g_stats.frame_rate > 0) {
        return 1000.0 / g_stats.frame_rate;
    }

    return g_present_frame_ms;
}

static void overlay_push_frame_sample(void)
{
    double value;

    if (g_stats_valid && g_stats.frame_time_us > 0) {
        value = g_stats.frame_time_us / 100.0;
    } else {
        value = g_present_frame_ms * 10.0;
    }

    xgrid_graph_push(&g_frame_graph, overlay_clamp_sample(value));
    g_graph_generation++;
}

static void overlay_diagnostics_text(char *text, size_t size, int detail)
{
    const XGridCoreStatsEx *stats = &g_stats;

    if (!g_stats_valid) {
        snprintf(text, size, "Diagnostics\nCollecting core statistics...");
        return;
    }

    double guest_frame_ms = overlay_guest_frame_ms();
    char refresh[16];
    if (stats->display_hz > 0) {
        snprintf(refresh, sizeof(refresh), "%u Hz", stats->display_hz);
    } else {
        snprintf(refresh, sizeof(refresh), "unknown");
    }

    char host[48] = "";
    if (g_host_usage.valid) {
        snprintf(host, sizeof(host), "  host %u%% cpu",
                 g_host_usage.cpu_percent);
    }

    if (detail == 0) {
        snprintf(text, size,
                 "Diagnostics  %u fps  %.1f ms%s\n"
                 "Frames  %llu  late %u\n"
                 "Audio  %s  %llu under",
                 stats->frame_rate, guest_frame_ms, host,
                 (unsigned long long)stats->frame_count,
                 stats->present_late_count,
                 overlay_audio_name(stats->audio_mode),
                 (unsigned long long)stats->audio_underruns);
        return;
    }

    snprintf(
        text, size,
        "Diagnostics  %u fps  %.1f ms\n"
        "Output  %.1f fps  %.2f ms  late %u\n"
        "Guest  p95 %.1f  p99 %.1f  low %u\n"
        "Display  %s  %s  %s\n"
        "Draws  %u  VRAM %u MB  %s\n"
        "Audio  %s  %u Hz  %u queued  %llu under\n"
        "Work  tex %u  surf %u/%u  s2t %u/%u  shader %u/%u\n"
        "Host  %u%% cpu  %u threads\n"
        "Frames  %llu",
        stats->frame_rate, guest_frame_ms, g_present_fps, g_present_frame_ms,
        stats->present_late_count, stats->frame_time_p95_us / 1000.0,
        stats->frame_time_p99_us / 1000.0, stats->one_percent_low_fps, refresh,
        overlay_present_name(stats->present_mode),
        overlay_hdr_name(stats->hdr_mode), stats->draw_calls,
        stats->vram_bytes / (1024u * 1024u), overlay_renderer_name(),
        overlay_audio_name(stats->audio_mode), stats->audio_frequency,
        stats->audio_padding_frames, (unsigned long long)stats->audio_underruns,
        stats->texture_uploads, stats->surface_downloads,
        stats->surface_uploads, stats->surface_to_texture,
        stats->surface_to_texture_fallbacks, stats->shader_generations,
        stats->pipeline_binds, g_host_usage.cpu_percent,
        g_host_usage.thread_count, (unsigned long long)stats->frame_count);
}

static void overlay_fps_text(char *text, size_t size)
{
    snprintf(text, size, "%.0f FPS  %.1f ms", g_present_fps,
             g_present_frame_ms);
}

static void overlay_input_text(char *text, size_t size)
{
    char header[64];
    size_t used = 0;
    uint64_t frame = xgrid_input_play_frame();

    if (text == NULL || size == 0) {
        return;
    }
    text[0] = '\0';

    if (xgrid_input_play_state() != 0) {
        snprintf(header, sizeof(header), "Input replay  frame %llu",
                 (unsigned long long)frame);
    } else {
        snprintf(header, sizeof(header), "Input live");
    }
    {
        int written = snprintf(text, size, "%s", header);
        if (written > 0) {
            used = (size_t)written;
            if (used >= size) {
                used = size - 1;
            }
        }
    }

    for (int port = 0; port < XGRID_INPUT_PADS; port++) {
        static const char names[16] = "ABXYLURDKSWB34G";
        XGridInputDisplayPad pad;
        char flags[16];
        char line[160];

        xgrid_input_display_pad(port, &pad);
        if (!pad.valid) {
            snprintf(line, sizeof(line), "P%d --", port + 1);
        } else {
            for (int bit = 0; bit < 15; bit++) {
                flags[bit] = (pad.buttons & (1u << bit)) != 0 ? names[bit]
                                                              : '-';
            }
            flags[15] = '\0';
            snprintf(line, sizeof(line),
                     "P%d %s LX%+06d LY%+06d RX%+06d RY%+06d LT%05d RT%05d",
                     port + 1, flags, pad.lx, pad.ly, pad.rx, pad.ry, pad.lt,
                     pad.rt);
        }

        if (used < size) {
            int written = snprintf(text + used, size - used, "\n%s", line);
            if (written > 0) {
                size_t added = (size_t)written;
                used = added < size - used ? used + added : size - 1;
            }
        }
    }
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
            overlay_fill(pixels, width, x + col * scale, y + row * scale, scale,
                         scale, 255, 255, 255, 255);
        }
    }
}

static void overlay_draw_text(uint8_t *pixels, int width, int x, int y,
                              int scale, const char *text)
{
    int glyph_w = XEMU_OVERLAY_FONT_WIDTH * scale;
    int cursor = x;

    for (const char *p = text; *p != '\0'; p++) {
        unsigned char ch = (unsigned char)*p;

        if (ch >= 32 && ch < 128) {
            overlay_draw_glyph(pixels, width, cursor, y, scale, ch);
        }
        cursor += glyph_w;
    }
}

static void overlay_draw_graph(uint8_t *pixels, int width, int x, int y,
                               int graph_width, int graph_height,
                               const XGridGraph *graph, uint16_t floor,
                               uint16_t guide, int scale, uint8_t r, uint8_t g,
                               uint8_t b)
{
    uint32_t count = xgrid_graph_count(graph);
    uint16_t maximum = xgrid_graph_max(graph);

    if (maximum < floor) {
        maximum = floor;
    }
    if (maximum == 0) {
        maximum = 1;
    }

    if (graph_width < 2 || graph_height < 2 * scale) {
        return;
    }

    overlay_fill(pixels, width, x, y, graph_width, graph_height, 20, 22, 26,
                 255);
    overlay_fill(pixels, width, x, y, graph_width, scale, 80, 84, 92, 255);
    overlay_fill(pixels, width, x, y + graph_height - scale, graph_width, scale,
                 80, 84, 92, 255);
    overlay_fill(pixels, width, x, y, scale, graph_height, 80, 84, 92, 255);
    overlay_fill(pixels, width, x + graph_width - scale, y, scale, graph_height,
                 80, 84, 92, 255);

    if (guide > 0 && guide < maximum) {
        int guide_y =
            y + graph_height - scale -
            (int)((int64_t)guide * (graph_height - 2 * scale) / maximum);
        for (int dotted = 0; dotted < graph_width; dotted += 4 * scale) {
            overlay_fill(pixels, width, x + dotted, guide_y,
                         overlay_max(1, scale), overlay_max(1, scale), 90, 96,
                         110, 255);
        }
    }

    if (count < 2) {
        return;
    }

    int previous = -1;
    for (int column = 0; column < graph_width; column++) {
        uint32_t index =
            (uint32_t)((int64_t)column * (count - 1) / (graph_width - 1));
        uint16_t value = xgrid_graph_at(graph, index);
        int sample_y =
            y + graph_height - scale -
            (int)((int64_t)value * (graph_height - 2 * scale) / maximum);
        sample_y =
            overlay_clamp(sample_y, y + scale, y + graph_height - scale - 1);

        if (previous < 0) {
            previous = sample_y;
        }

        int top = previous < sample_y ? previous : sample_y;
        int bottom = previous < sample_y ? sample_y : previous;
        overlay_fill(pixels, width, x + column, top, 1,
                     overlay_max(1, bottom - top + 1), r, g, b, 255);
        previous = sample_y;
    }
}

static int overlay_graph_y(double value, double ceiling, int y,
                           int graph_height, int scale)
{
    double normalized = value / ceiling;

    if (!(normalized > 0.0)) {
        normalized = 0.0;
    }
    if (normalized > 1.0) {
        normalized = 1.0;
    }
    return overlay_clamp(
        y + graph_height - scale -
            (int)(normalized * (graph_height - 2 * scale)),
        y + scale, y + graph_height - scale - 1);
}

static void overlay_draw_cadence_graph(uint8_t *pixels, int width, int x,
                                       int y, int graph_width, int graph_height,
                                       int scale, double target_ms)
{
    double samples[XGRID_STATS_CADENCE_CAPACITY];
    uint32_t count;
    double maximum = 0.0;
    double floor_ms = target_ms > 0.0
                          ? target_ms * 2.0
                          : 1000.0 / XEMU_OVERLAY_DEFAULT_TARGET_FPS * 2.0;
    double ceiling;
    double threshold = target_ms > 0.0
                           ? target_ms * XGRID_STATS_CADENCE_DROP_RATIO
                           : 1.0e9;
    int stroke = overlay_max(1, scale / 2);

    if (graph_width < 2 || graph_height < 2 * scale) {
        return;
    }

    overlay_fill(pixels, width, x, y, graph_width, graph_height, 20, 22, 26,
                 255);
    overlay_fill(pixels, width, x, y + graph_height / 3, graph_width, stroke,
                 60, 64, 72, 255);
    overlay_fill(pixels, width, x, y + (graph_height * 2) / 3, graph_width,
                 stroke, 60, 64, 72, 255);

    count = xgrid_stats_cadence_copy(&g_stats_cadence, samples,
                                     XGRID_STATS_CADENCE_CAPACITY);
    for (uint32_t i = 0; i < count; i++) {
        if (samples[i] > maximum) {
            maximum = samples[i];
        }
    }
    ceiling = overlay_max(floor_ms, maximum > 1000.0 ? 1000.0 : maximum);
    if (ceiling <= 0.0) {
        ceiling = 1.0;
    }

    if (target_ms > 0.0 && target_ms < ceiling) {
        int target_y = overlay_graph_y(target_ms, ceiling, y, graph_height,
                                       scale);
        for (int dotted = 0; dotted < graph_width; dotted += 4 * scale) {
            overlay_fill(pixels, width, x + dotted, target_y,
                         overlay_max(1, scale), overlay_max(1, scale), 255, 209,
                         102, 255);
        }
    }

    if (count < 2) {
        return;
    }

    int previous = -1;
    for (int column = 0; column < graph_width; column++) {
        uint32_t index =
            (uint32_t)((int64_t)column * (count - 1) / (graph_width - 1));
        double value = samples[index];
        int sample_y =
            overlay_graph_y(value, ceiling, y, graph_height, scale);

        if (previous < 0) {
            previous = sample_y;
        }

        int top = previous < sample_y ? previous : sample_y;
        int bottom = previous < sample_y ? sample_y : previous;
        if (value > threshold) {
            overlay_fill(pixels, width, x + column, top, 1,
                         overlay_max(1, bottom - top + 1), 255, 107, 107, 255);
        } else {
            overlay_fill(pixels, width, x + column, top, 1,
                         overlay_max(1, bottom - top + 1), 127, 212, 255, 255);
        }
        previous = sample_y;
    }
}

static void overlay_stats_text(char *text, size_t size)
{
    XGridStatsOverlayView view;

    memset(&view, 0, sizeof(view));
    view.stats = &g_stats;
    view.stats_valid = g_stats_valid;
    view.cadence = &g_stats_cadence_snapshot;
    view.cadence_valid = g_stats_cadence_snapshot_valid;
    view.presented_fps = g_present_fps;
    view.presented_ms = g_present_frame_ms;
    view.target_fps = g_stats_target_fps;
    view.host_cpu_percent = g_host_usage.cpu_percent;
    view.host_valid = g_host_usage.valid;
    xgrid_stats_overlay_format(text, size, &view);
}

static int overlay_graph_count(int detail)
{
    if (detail <= 0) {
        return 0;
    }
    return detail >= 2 ? 2 : 1;
}

static void overlay_text_metrics(const char *text, int scale, int detail,
                                 bool stats_mode, int *width, int *height)
{
    int padding = XEMU_OVERLAY_PADDING * scale;
    int glyph_h = XEMU_OVERLAY_FONT_HEIGHT * scale;
    int line_step = glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
    int lines = overlay_line_count(text);
    int content_width =
        overlay_text_width(text) * XEMU_OVERLAY_FONT_WIDTH * scale;
    int graphs = stats_mode ? (detail > 0 ? 1 : 0)
                            : overlay_graph_count(detail);
    int graph_min_width = stats_mode ? XEMU_OVERLAY_STATS_GRAPH_MIN_WIDTH
                                     : XEMU_OVERLAY_GRAPH_MIN_WIDTH;

    if (graphs > 0) {
        content_width = overlay_max(content_width, graph_min_width * scale);
    }

    *width = content_width + padding * 2;
    *height = padding * 2 + lines * line_step - XEMU_OVERLAY_LINE_GAP * scale;
    if (graphs > 0) {
        if (stats_mode) {
            *height += XEMU_OVERLAY_GRAPH_GAP * scale +
                       XEMU_OVERLAY_STATS_GRAPH_HEIGHT * scale;
        } else {
            int graph_height = XEMU_OVERLAY_GRAPH_HEIGHT * scale;
            int label_height = glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
            *height += graphs * (XEMU_OVERLAY_GRAPH_GAP * scale + label_height +
                                 graph_height);
        }
    }
}

static void overlay_rasterise(const char *text, const OverlayStyle *style,
                              bool stats_mode)
{
    int scale = style->scale;
    int padding = XEMU_OVERLAY_PADDING * scale;
    int glyph_h = XEMU_OVERLAY_FONT_HEIGHT * scale;
    int line_step = glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
    int lines = overlay_line_count(text);
    int width;
    int height;

    overlay_text_metrics(text, scale, style->detail, stats_mode, &width,
                         &height);

    if (width != g_pixels_width || height != g_pixels_height ||
        g_pixels == NULL) {
        g_free(g_pixels);
        g_pixels =
            static_cast<uint8_t *>(g_malloc0((size_t)width * height * 4));
        g_pixels_width = width;
        g_pixels_height = height;
    }

    uint8_t alpha = (uint8_t)overlay_clamp(style->opacity * 255 / 100, 0, 255);
    overlay_fill(g_pixels, width, 0, 0, width, height, 0, 0, 0, alpha);

    int line = 0;
    const char *cursor = text;
    while (cursor != NULL) {
        const char *end = strchr(cursor, '\n');
        int length = end != NULL ? (int)(end - cursor) : (int)strlen(cursor);
        char line_text[512];
        int available = (int)sizeof(line_text) - 1;
        int copied = length < available ? length : available;

        memcpy(line_text, cursor, (size_t)copied);
        line_text[copied] = '\0';
        overlay_draw_text(g_pixels, width, padding, padding + line * line_step,
                          scale, line_text);

        line++;
        cursor = end != NULL ? end + 1 : NULL;
    }

    int y = padding + lines * line_step - XEMU_OVERLAY_LINE_GAP * scale;
    int graph_width = width - padding * 2;

    if (stats_mode) {
        if (style->detail > 0) {
            y += XEMU_OVERLAY_GRAPH_GAP * scale;
            overlay_draw_cadence_graph(g_pixels, width, padding, y,
                                       graph_width,
                                       XEMU_OVERLAY_STATS_GRAPH_HEIGHT * scale,
                                       scale, g_stats_target_ms);
        }
        g_serial++;
        return;
    }

    int graphs = overlay_graph_count(style->detail);
    int graph_height = XEMU_OVERLAY_GRAPH_HEIGHT * scale;

    if (graphs >= 1) {
        char label[64];
        y += XEMU_OVERLAY_GRAPH_GAP * scale;
        snprintf(label, sizeof(label), "Guest frame time  %.1f ms",
                 overlay_guest_frame_ms());
        overlay_draw_text(g_pixels, width, padding, y, scale, label);
        y += glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
        overlay_draw_graph(g_pixels, width, padding, y, graph_width,
                           graph_height, &g_frame_graph, 200, 166, scale, 255,
                           198, 92);
        y += graph_height;
    }

    if (graphs >= 2) {
        char label[64];
        y += XEMU_OVERLAY_GRAPH_GAP * scale;
        snprintf(label, sizeof(label), "Output frame rate  %.1f fps",
                 g_present_fps);
        overlay_draw_text(g_pixels, width, padding, y, scale, label);
        y += glyph_h + XEMU_OVERLAY_LINE_GAP * scale;
        overlay_draw_graph(g_pixels, width, padding, y, graph_width,
                           graph_height, &g_fps_graph, 600, 600, scale, 96, 196,
                           255);
    }

    g_serial++;
}

static void overlay_speed_text(char *text, size_t size, int multiplier)
{
    xgrid_speed_format_label(text, size, multiplier);
}

bool xemu_overlay_refresh_due(void)
{
    int64_t now = g_get_monotonic_time();
    bool fps = xgrid_present_overlay();
    bool diagnostics = xgrid_present_diagnostic_overlay();
    bool stats = xgrid_present_stats_overlay();
    bool input = xgrid_present_input_overlay();
    int speed = xgrid_speed_clamp(xemu_get_speed_multiplier());
    bool speed_changed = !g_speed_initialized || speed != g_last_speed;
    bool speed_notice =
        speed > XGRID_SPEED_MIN ||
        (g_speed_changed_us != 0 &&
         now - g_speed_changed_us < XEMU_OVERLAY_SPEED_NOTICE_US);
    bool active = fps || diagnostics || stats || input || speed_notice;

    if (!active) {
        /*
         * One more presentation clears a badge or panel that was visible
         * before it went away.
         */
        return g_overlay_visible;
    }
    if (g_pixels == NULL || !g_overlay_visible || speed_changed) {
        return true;
    }

    XGridPresentOverlayOptions options;
    xgrid_present_overlay_options(&options);
    int interval_ms = options.interval_ms > 0 ? options.interval_ms : 250;
    return now - g_last_overlay_present_us >= (int64_t)interval_ms * 1000;
}

bool xemu_overlay_frame(int surface_width, int surface_height,
                        int picture_width, int picture_height,
                        XemuOverlayFrame *frame)
{
    bool fps = xgrid_present_overlay();
    bool diagnostics = xgrid_present_diagnostic_overlay();
    bool stats = xgrid_present_stats_overlay();
    bool input = xgrid_present_input_overlay();
    int64_t now = g_get_monotonic_time();

    if (frame == NULL) {
        return false;
    }

    int speed = xgrid_speed_clamp(xemu_get_speed_multiplier());
    bool speed_changed = !g_speed_initialized || speed != g_last_speed;
    if (speed_changed) {
        g_speed_initialized = true;
        g_last_speed = speed;
        g_speed_changed_us = now;
    }
    /*
     * Fast-forward keeps its badge visible for the whole run. Returning to
     * normal time shows the normal badge briefly so the change is visible
     * without leaving a permanent panel over ordinary play.
     */
    bool speed_notice =
        speed > XGRID_SPEED_MIN ||
        now - g_speed_changed_us < XEMU_OVERLAY_SPEED_NOTICE_US;

    overlay_count_present(now);

    if (!fps && !diagnostics && !stats && !input && !speed_notice) {
        g_overlay_visible = false;
        g_stats_was_enabled = false;
        return false;
    }

    if (surface_width <= 0 || surface_height <= 0) {
        return false;
    }

    g_last_overlay_present_us = now;
    bool overlay_shown = g_overlay_visible;
    g_overlay_visible = true;
    bool stats_mode = stats;
    bool speed_only = !fps && !diagnostics && !stats && !input;

    XGridPresentOverlayOptions options;
    xgrid_present_overlay_options(&options);

    OverlayStyle style;
    style.scale =
        options.scale > 0 ? options.scale : overlay_scale(surface_height);
    style.opacity = overlay_clamp(options.opacity, 20, 100);
    style.detail = overlay_clamp(options.detail, 0, 2);
    if (speed_only) {
        /* The speed badge is always a compact one-line panel. */
        style.detail = 0;
    } else if (!stats_mode) {
        if (!diagnostics && !fps && style.detail < 2) {
            /* An input-only panel stays compact. */
            style.detail = 0;
        } else if (!diagnostics && style.detail < 2) {
            /* The one-line frame-rate overlay stays compact unless Detail is
             * Full. */
            style.detail = 0;
        }
    }

    bool diagnostics_graphs =
        !stats_mode && overlay_graph_count(style.detail) > 0;
    bool stats_graph = stats_mode && style.detail > 0;
    bool graphs = diagnostics_graphs;

    bool style_changed = style.scale != g_last_style.scale ||
                         style.opacity != g_last_style.opacity ||
                         style.detail != g_last_style.detail;
    bool due = g_pixels == NULL || g_last_render_us == 0 || !overlay_shown ||
               speed_changed ||
               now - g_last_render_us >= (int64_t)options.interval_ms * 1000;

    if (stats_mode || diagnostics || graphs) {
        overlay_sample_stats(now);
    }
    if (stats_mode || diagnostics) {
        overlay_sample_host(now);
    }
    if (graphs) {
        overlay_push_frame_sample();
    }

    if (stats_mode) {
        double target_fps = xgrid_stats_overlay_target_fps(
            g_stats_valid ? &g_stats : NULL, speed);
        g_stats_target_fps = target_fps;
        g_stats_target_ms = 1000.0 / target_fps;
        if (due || !g_stats_was_enabled || !g_stats_cadence_sampled) {
            g_stats_cadence_snapshot_valid = xgrid_stats_cadence_snapshot(
                &g_stats_cadence, g_stats_target_ms,
                &g_stats_cadence_snapshot);
            g_stats_cadence_sampled = true;
        }
    }
    g_stats_was_enabled = stats_mode;

    char speed_label[64];
    overlay_speed_text(speed_label, sizeof(speed_label), speed);

    char text[4096];
    char primary[2048];

    if (stats_mode) {
        char stats_text[XGRID_STATS_OVERLAY_TEXT_MAX];

        overlay_stats_text(stats_text, sizeof(stats_text));
        if (speed_notice) {
            g_strlcpy(primary, speed_label, sizeof(primary));
            g_strlcat(primary, "\n", sizeof(primary));
            g_strlcat(primary, stats_text, sizeof(primary));
        } else {
            g_strlcpy(primary, stats_text, sizeof(primary));
        }
    } else if (diagnostics || fps) {
        char detail_text[2048];

        if (diagnostics) {
            overlay_diagnostics_text(detail_text, sizeof(detail_text),
                                     style.detail);
        } else {
            overlay_fps_text(detail_text, sizeof(detail_text));
        }
        g_strlcpy(primary, speed_label, sizeof(primary));
        g_strlcat(primary, "\n", sizeof(primary));
        g_strlcat(primary, detail_text, sizeof(primary));
    } else if (speed_notice) {
        g_strlcpy(primary, speed_label, sizeof(primary));
    } else {
        primary[0] = '\0';
    }

    if (input) {
        char input_text[2048];

        overlay_input_text(input_text, sizeof(input_text));
        if (primary[0] != '\0') {
            g_strlcpy(text, primary, sizeof(text));
            g_strlcat(text, "\n", sizeof(text));
            g_strlcat(text, input_text, sizeof(text));
        } else {
            g_strlcpy(text, input_text, sizeof(text));
        }
    } else {
        g_strlcpy(text, primary, sizeof(text));
    }

    int unscaled_width;
    int unscaled_height;
    overlay_text_metrics(text, 1, style.detail, stats_mode, &unscaled_width,
                         &unscaled_height);
    int margin = overlay_clamp(options.margin, 0, 96);

    /*
     * A narrow window must not clip the panel. Reduce the glyph scale until
     * the panel fits, down to the native 8x16 font.
     */
    while (style.scale > 1 &&
           (unscaled_width * style.scale > surface_width - 2 * margin ||
            unscaled_height * style.scale > surface_height - 2 * margin)) {
        style.scale--;
    }

    bool changed = strcmp(g_last_text, text) != 0;
    bool graphs_changed = stats_mode
                              ? stats_graph
                              : (graphs && g_graph_generation !=
                                                g_last_graph_generation);

    /*
     * Rebuild only when the panel is due and the content, style or visible
     * graph history changed. The serial drives the presenter's texture
     * upload, so an unchanged panel is free.
     */
    if (g_pixels == NULL || style_changed ||
        (due && (changed || graphs_changed))) {
        overlay_rasterise(text, &style, stats_mode);
        snprintf(g_last_text, sizeof(g_last_text), "%s", text);
        g_last_style = style;
        g_last_graph_generation = g_graph_generation;
        g_last_render_us = now;
    }

    int x = margin;
    int y = margin;
    if (options.position == 1 || options.position == 3) {
        x = picture_width - g_pixels_width - margin;
    }
    if (options.position == 2 || options.position == 3) {
        y = picture_height - g_pixels_height - margin;
    }

    frame->pixels = g_pixels;
    frame->width = g_pixels_width;
    frame->height = g_pixels_height;
    frame->x = x < 0 ? 0 : x;
    frame->y = y < 0 ? 0 : y;
    frame->serial = g_serial;
    return true;
}

void xemu_overlay_present_cadence(XemuOverlayCadence *out)
{
    if (out == NULL) {
        return;
    }
    out->frames = g_published_frames.load(std::memory_order_relaxed);
    for (;;) {
        uint32_t seq = g_published_seq.load(std::memory_order_acquire);
        if ((seq & 1u) != 0) {
            continue;
        }
        uint32_t samples =
            g_published_samples.load(std::memory_order_relaxed);
        uint32_t p50 =
            g_published_p50_us.load(std::memory_order_relaxed);
        uint32_t p95 =
            g_published_p95_us.load(std::memory_order_relaxed);
        uint32_t p99 =
            g_published_p99_us.load(std::memory_order_relaxed);
        uint32_t max =
            g_published_max_us.load(std::memory_order_relaxed);
        uint32_t mean =
            g_published_mean_us.load(std::memory_order_relaxed);
        std::atomic_thread_fence(std::memory_order_acquire);
        if (g_published_seq.load(std::memory_order_acquire) != seq) {
            continue;
        }
        out->samples = samples;
        if (samples < 2) {
            out->p50_us = 0;
            out->p95_us = 0;
            out->p99_us = 0;
            out->max_us = 0;
            out->mean_us = 0;
        } else {
            out->p50_us = p50;
            out->p95_us = p95;
            out->p99_us = p99;
            out->max_us = max;
            out->mean_us = mean;
        }
        return;
    }
}

void xemu_overlay_shutdown(void)
{
    g_free(g_pixels);
    g_pixels = NULL;
    g_pixels_width = 0;
    g_pixels_height = 0;
    g_last_text[0] = '\0';
    memset(&g_last_style, 0, sizeof(g_last_style));
    g_last_render_us = 0;
    g_speed_initialized = false;
    g_last_speed = XGRID_SPEED_MIN;
    g_speed_changed_us = 0;
    g_graph_generation = 0;
    g_last_graph_generation = 0;
    g_overlay_visible = false;
    g_stats_valid = false;
    g_last_present_us = 0;
    g_last_overlay_present_us = 0;
    g_fps_window_us = 0;
    g_fps_frames = 0;
    g_present_fps = 0.0;
    g_present_frame_ms = 0.0;
    memset(&g_host_usage, 0, sizeof(g_host_usage));
    g_host_sample_us = 0;
    xgrid_graph_reset(&g_frame_graph);
    xgrid_graph_reset(&g_fps_graph);
    xgrid_stats_cadence_reset(&g_stats_cadence);
    memset(&g_stats_cadence_snapshot, 0, sizeof(g_stats_cadence_snapshot));
    g_stats_cadence_snapshot_valid = false;
    g_stats_cadence_sampled = false;
    g_published_cadence_us = 0;
    g_published_seq.store(0, std::memory_order_relaxed);
    g_published_frames.store(0, std::memory_order_relaxed);
    g_published_samples.store(0, std::memory_order_relaxed);
    g_published_p50_us.store(0, std::memory_order_relaxed);
    g_published_p95_us.store(0, std::memory_order_relaxed);
    g_published_p99_us.store(0, std::memory_order_relaxed);
    g_published_max_us.store(0, std::memory_order_relaxed);
    g_published_mean_us.store(0, std::memory_order_relaxed);
    g_stats_was_enabled = false;
    g_stats_target_fps = XEMU_OVERLAY_DEFAULT_TARGET_FPS;
    g_stats_target_ms = 1000.0 / XEMU_OVERLAY_DEFAULT_TARGET_FPS;
}
