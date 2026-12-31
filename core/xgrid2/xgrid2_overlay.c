/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - core-drawn
 * presentation overlay panel.
 *
 * The shell selects FPS, diagnostics, statistics and input-display overlays
 * and their style; this module formats the text, rasterises the RGBA panel on
 * the CPU with the VGA 8x16 font table (core/ui/vgafont.h, GPL-2.0-or-later)
 * and places it in the game window. Layout follows core/ui/xemu-overlay.cc
 * (GPL-2.0-or-later, same project), adapted to the counters Core2 tracks.
 */
#include "xgrid2_overlay.h"

#include "ui/vgafont.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define OV_FONT_WIDTH 8
#define OV_FONT_HEIGHT 16
#define OV_PADDING 8
#define OV_LINE_GAP 2
#define OV_GRAPH_HEIGHT 34
#define OV_STATS_GRAPH_HEIGHT 52
#define OV_GRAPH_MIN_WIDTH 260
#define OV_STATS_GRAPH_MIN_WIDTH 300
#define OV_GRAPH_GAP 10
#define OV_DEFAULT_TARGET_FPS 60.0
#define OV_LINE_MAX 512

static int ov_clamp_int(int value, int minimum, int maximum)
{
    if (value < minimum) {
        return minimum;
    }
    if (value > maximum) {
        return maximum;
    }
    return value;
}

static int ov_max_int(int a, int b)
{
    return a > b ? a : b;
}

void xgrid2_overlay_options_init(Xgrid2OverlayOptions *options)
{
    if (options == NULL) {
        return;
    }
    options->position = 0;
    options->scale = 0;
    options->opacity = 75;
    options->detail = 1;
    options->interval_ms = 250;
    options->margin = 12;
}

bool xgrid2_overlay_option_valid(int option, int value)
{
    switch (option) {
    case XGRID2_OVERLAY_OPTION_POSITION:
        return value >= 0 && value <= 3;
    case XGRID2_OVERLAY_OPTION_SCALE:
        return value >= 0 && value <= 4;
    case XGRID2_OVERLAY_OPTION_OPACITY:
        return value >= 20 && value <= 100;
    case XGRID2_OVERLAY_OPTION_DETAIL:
        return value >= 0 && value <= 2;
    case XGRID2_OVERLAY_OPTION_INTERVAL:
        return value >= 100 && value <= 2000;
    case XGRID2_OVERLAY_OPTION_MARGIN:
        return value >= 0 && value <= 96;
    default:
        return false;
    }
}

bool xgrid2_overlay_options_set(Xgrid2OverlayOptions *options, int option,
                                int value)
{
    if (options == NULL || !xgrid2_overlay_option_valid(option, value)) {
        return false;
    }
    switch (option) {
    case XGRID2_OVERLAY_OPTION_POSITION:
        options->position = value;
        break;
    case XGRID2_OVERLAY_OPTION_SCALE:
        options->scale = value;
        break;
    case XGRID2_OVERLAY_OPTION_OPACITY:
        options->opacity = value;
        break;
    case XGRID2_OVERLAY_OPTION_DETAIL:
        options->detail = value;
        break;
    case XGRID2_OVERLAY_OPTION_INTERVAL:
        options->interval_ms = value;
        break;
    case XGRID2_OVERLAY_OPTION_MARGIN:
        options->margin = value;
        break;
    default:
        return false;
    }
    return true;
}

int xgrid2_overlay_option_get(const Xgrid2OverlayOptions *options, int option)
{
    if (options == NULL) {
        return 0;
    }
    switch (option) {
    case XGRID2_OVERLAY_OPTION_POSITION:
        return options->position;
    case XGRID2_OVERLAY_OPTION_SCALE:
        return options->scale;
    case XGRID2_OVERLAY_OPTION_OPACITY:
        return options->opacity;
    case XGRID2_OVERLAY_OPTION_DETAIL:
        return options->detail;
    case XGRID2_OVERLAY_OPTION_INTERVAL:
        return options->interval_ms;
    case XGRID2_OVERLAY_OPTION_MARGIN:
        return options->margin;
    default:
        return 0;
    }
}

bool xgrid2_overlay_active(const Xgrid2OverlayInput *input)
{
    return input != NULL &&
           (input->fps || input->diagnostics || input->stats || input->input);
}

static const char *overlay_audio_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "shared";
    case 2:
        return "exclusive";
    case 3:
        return "silent";
    case 4:
        return "sdl";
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
        return "vrr";
    default:
        return "auto";
    }
}

static double overlay_target_fps(const Xgrid2OverlayInput *input)
{
    double target = 0.0;
    if (input->stats_valid && input->stats_snapshot != NULL) {
        const XGridCoreStatsEx *stats = input->stats_snapshot;
        if (stats->effective_frame_rate_limit > 0) {
            target = (double)stats->effective_frame_rate_limit;
        } else if (stats->display_hz > 0) {
            target = (double)stats->display_hz;
        } else if (stats->frame_rate > 0) {
            target = (double)stats->frame_rate;
        }
    }
    if (target <= 0.0) {
        target = OV_DEFAULT_TARGET_FPS;
    }
    int speed = input->speed < 1 ? 1 : input->speed;
    return target * speed;
}

static void overlay_limit_text(int32_t limit, uint32_t effective, char *out,
                               size_t size)
{
    char requested[32];
    char resolved[32];
    if (limit < 0) {
        snprintf(requested, sizeof(requested), "auto");
    } else if (limit == 0) {
        snprintf(requested, sizeof(requested), "unlimited");
    } else {
        snprintf(requested, sizeof(requested), "%d fps", limit);
    }
    if (effective == 0) {
        snprintf(resolved, sizeof(resolved), "unlimited");
    } else {
        snprintf(resolved, sizeof(resolved), "%u fps", effective);
    }
    snprintf(out, size, "%s -> %s", requested, resolved);
}

static void overlay_format_fps(const Xgrid2OverlayInput *input, char *text,
                               size_t size)
{
    snprintf(text, size, "%.0f FPS  %.1f ms", input->present_fps,
             input->present_ms);
}

static void overlay_format_diagnostics(const Xgrid2OverlayInput *input,
                                       char *text, size_t size, int detail)
{
    if (!input->stats_valid || input->stats_snapshot == NULL) {
        snprintf(text, size, "Diagnostics\nCollecting core statistics...");
        return;
    }
    const XGridCoreStatsEx *stats = input->stats_snapshot;
    if (detail == 0) {
        snprintf(text, size,
                 "Diagnostics  %u fps  %.1f ms\n"
                 "Frames  %llu  late %u\n"
                 "Audio  %s  %llu under",
                 stats->frame_rate, stats->frame_time_us / 1000.0,
                 (unsigned long long)stats->frame_count,
                 stats->present_late_count, overlay_audio_name(stats->audio_mode),
                 (unsigned long long)stats->audio_underruns);
        return;
    }
    char limit[80];
    overlay_limit_text(stats->frame_rate_limit,
                       stats->effective_frame_rate_limit, limit, sizeof(limit));
    snprintf(text, size,
             "Diagnostics  %u fps  %.1f ms\n"
             "Cadence  p50 %.1f  p95 %.1f  p99 %.1f  max %.1f ms\n"
             "Low  %u fps  samples %u  limit %s\n"
             "Display  %u Hz  %s\n"
             "Audio  %s  %u Hz  %llu under\n"
             "Core  %u MB RAM  title %08X\n"
             "Frames  %llu  late %u",
             stats->frame_rate, stats->frame_time_us / 1000.0,
             stats->presented_p50_us / 1000.0,
             stats->presented_p95_us / 1000.0,
             stats->presented_p99_us / 1000.0,
             stats->presented_max_us / 1000.0, stats->one_percent_low_fps,
             stats->presented_samples, limit, stats->display_hz,
             overlay_present_name(stats->present_mode),
             overlay_audio_name(stats->audio_mode), stats->audio_frequency,
             (unsigned long long)stats->audio_underruns,
             stats->vram_bytes >> 20, stats->title_id,
             (unsigned long long)stats->frame_count,
             stats->present_late_count);
}

static void overlay_format_stats(const Xgrid2OverlayInput *input, char *text,
                                 size_t size)
{
    if (!input->stats_valid || input->stats_snapshot == NULL) {
        snprintf(text, size, "Stats  collecting core statistics...");
        return;
    }
    const XGridCoreStatsEx *stats = input->stats_snapshot;
    const double target = overlay_target_fps(input);
    const double target_ms = target > 0.0 ? 1000.0 / target : 1000.0 / 60.0;
    uint32_t dropped = 0;
    if (input->frame_samples_us != NULL) {
        for (uint32_t i = 0; i < input->frame_sample_count; i++) {
            if (input->frame_samples_us[i] > (uint32_t)(target_ms * 1500.0)) {
                dropped++;
            }
        }
    }
    char line1[192];
    char line2[192];
    char line3[192];
    snprintf(line1, sizeof(line1),
             " %5.1f/%5.1f fps  core %u  display %uHz %s  late %u",
             input->present_fps, target, stats->frame_rate, stats->display_hz,
             overlay_present_name(stats->present_mode),
             stats->present_late_count);
    if (stats->presented_samples >= 2 && stats->presented_mean_us > 0) {
        const double cadence_hz = 1000000.0 / (double)stats->presented_mean_us;
        snprintf(line2, sizeof(line2),
                 "p50 %5.2f  p95 %5.2f  p99 %5.2f  max %5.2f ms  drop %2u  %5.1f Hz",
                 stats->presented_p50_us / 1000.0,
                 stats->presented_p95_us / 1000.0,
                 stats->presented_p99_us / 1000.0,
                 stats->presented_max_us / 1000.0, dropped, cadence_hz);
    } else {
        snprintf(line2, sizeof(line2), "collecting frame times...");
    }
    snprintf(line3, sizeof(line3),
             "frame %5.1f ms  present %5.2f ms  audio %s  %llu under",
             stats->frame_time_us / 1000.0, input->present_ms,
             overlay_audio_name(stats->audio_mode),
             (unsigned long long)stats->audio_underruns);
    snprintf(text, size, "%s\n%s\n%s", line1, line2, line3);
}

static void overlay_format_input(const Xgrid2OverlayInput *input, char *text,
                                 size_t size)
{
    static const char names[16] = "ABXYLURDKSWB34G";
    char header[64];
    if (input->replay) {
        snprintf(header, sizeof(header), "Input replay  frame %llu",
                 (unsigned long long)input->replay_frame);
    } else {
        snprintf(header, sizeof(header), "Input live");
    }
    size_t used = 0;
    int written = snprintf(text, size, "%s", header);
    if (written > 0) {
        used = (size_t)written;
        if (used >= size) {
            used = size > 0 ? size - 1 : 0;
        }
    }
    for (int port = 0; port < (int)XGRID2_OVERLAY_PADS; port++) {
        char line[160];
        const Xgrid2OverlayPad *pad = &input->pads[port];
        if (!pad->valid) {
            snprintf(line, sizeof(line), "P%d --", port + 1);
        } else {
            char flags[16];
            for (int bit = 0; bit < 15; bit++) {
                flags[bit] = (pad->buttons & (1u << bit)) != 0 ? names[bit]
                                                               : '-';
            }
            flags[15] = '\0';
            snprintf(line, sizeof(line),
                     "P%d %s LX%+06d LY%+06d RX%+06d RY%+06d LT%05d RT%05d",
                     port + 1, flags, pad->lx, pad->ly, pad->rx, pad->ry,
                     pad->lt, pad->rt);
        }
        if (used < size) {
            int added = snprintf(text + used, size - used, "\n%s", line);
            if (added > 0) {
                size_t count = (size_t)added;
                used = count < size - used ? used + count : size - 1;
            }
        }
    }
}

size_t xgrid2_overlay_format(const Xgrid2OverlayInput *input, char *text,
                             size_t size, bool *stats_mode_out)
{
    if (stats_mode_out != NULL) {
        *stats_mode_out = input != NULL && input->stats;
    }
    if (text == NULL || size == 0) {
        return 0;
    }
    text[0] = '\0';
    if (input == NULL || !xgrid2_overlay_active(input)) {
        return 0;
    }

    char primary[XGRID2_OVERLAY_TEXT_MAX];
    primary[0] = '\0';
    if (input->stats) {
        overlay_format_stats(input, primary, sizeof(primary));
    } else if (input->diagnostics) {
        int detail = 1;
        /* The caller's detail is applied to the formatted text by
         * xgrid2_overlay_format_with_detail through the static helper below;
         * this entry point is the default standard view. */
        overlay_format_diagnostics(input, primary, sizeof(primary), detail);
    } else if (input->fps) {
        overlay_format_fps(input, primary, sizeof(primary));
    }

    if (input->input) {
        char input_text[1024];
        overlay_format_input(input, input_text, sizeof(input_text));
        if (primary[0] != '\0') {
            snprintf(text, size, "%s\n%s", primary, input_text);
        } else {
            snprintf(text, size, "%s", input_text);
        }
    } else {
        snprintf(text, size, "%s", primary);
    }
    return strlen(text);
}

typedef struct OverlayStyle {
    int scale;
    int opacity;
    int detail;
} OverlayStyle;

static int overlay_auto_scale(int surface_height)
{
    if (surface_height >= 1600) {
        return 3;
    }
    if (surface_height >= 900) {
        return 2;
    }
    return 1;
}

static int overlay_count_lines(const char *text)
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
            widest = ov_max_int(widest, current);
            current = 0;
        } else {
            current++;
        }
    }
    return ov_max_int(widest, current);
}

static int overlay_graph_count(const Xgrid2OverlayInput *input, int detail)
{
    if (detail <= 0) {
        return 0;
    }
    if (!input->stats && !input->diagnostics && !input->fps && !input->input) {
        return 0;
    }
    return detail >= 2 ? 2 : 1;
}

static void overlay_metrics(const Xgrid2OverlayInput *input, const char *text,
                            int scale, int detail, int *width, int *height)
{
    const int padding = OV_PADDING * scale;
    const int glyph_height = OV_FONT_HEIGHT * scale;
    const int line_step = glyph_height + OV_LINE_GAP * scale;
    const int lines = overlay_count_lines(text);
    int content_width =
        overlay_text_width(text) * OV_FONT_WIDTH * scale;
    int graphs = overlay_graph_count(input, detail);
    const int graph_min_width = input->stats ? OV_STATS_GRAPH_MIN_WIDTH
                                             : OV_GRAPH_MIN_WIDTH;
    if (graphs > 0) {
        content_width = ov_max_int(content_width, graph_min_width * scale);
    }
    *width = content_width + padding * 2;
    *height = padding * 2 + lines * line_step - OV_LINE_GAP * scale;
    if (graphs > 0) {
        if (input->stats) {
            *height += (OV_GRAPH_GAP + OV_STATS_GRAPH_HEIGHT) * scale;
        } else {
            *height += graphs *
                       (OV_GRAPH_GAP * scale + line_step +
                        OV_GRAPH_HEIGHT * scale);
        }
    }
}

static void overlay_fill(uint8_t *pixels, int width, int height, int x, int y,
                         int w, int h, uint8_t r, uint8_t g, uint8_t b,
                         uint8_t a)
{
    if (pixels == NULL || width <= 0 || height <= 0 || w <= 0 || h <= 0) {
        return;
    }
    int x0 = x < 0 ? 0 : x;
    int y0 = y < 0 ? 0 : y;
    int x1 = x + w > width ? width : x + w;
    int y1 = y + h > height ? height : y + h;
    if (x1 <= x0 || y1 <= y0) {
        return;
    }
    for (int row = y0; row < y1; row++) {
        uint8_t *dst = pixels + ((size_t)row * (size_t)width + (size_t)x0) * 4u;
        for (int col = x0; col < x1; col++) {
            dst[0] = r;
            dst[1] = g;
            dst[2] = b;
            dst[3] = a;
            dst += 4;
        }
    }
}

static void overlay_draw_glyph(uint8_t *pixels, int width, int height, int x,
                               int y, int scale, unsigned char ch)
{
    const uint8_t *glyph = vgafont16 + (size_t)ch * OV_FONT_HEIGHT;
    for (int row = 0; row < OV_FONT_HEIGHT; row++) {
        uint8_t bits = glyph[row];
        for (int col = 0; col < OV_FONT_WIDTH; col++) {
            if ((bits & (1u << (OV_FONT_WIDTH - 1 - col))) == 0) {
                continue;
            }
            overlay_fill(pixels, width, height, x + col * scale,
                         y + row * scale, scale, scale, 255, 255, 255, 255);
        }
    }
}

static void overlay_draw_text(uint8_t *pixels, int width, int height, int x,
                              int y, int scale, const char *text)
{
    const int glyph_width = OV_FONT_WIDTH * scale;
    int cursor = x;
    for (const char *p = text; *p != '\0'; p++) {
        unsigned char ch = (unsigned char)*p;
        if (ch >= 32 && ch < 128) {
            overlay_draw_glyph(pixels, width, height, cursor, y, scale, ch);
        }
        cursor += glyph_width;
    }
}

static void overlay_draw_graph(uint8_t *pixels, int width, int height, int x,
                               int y, int graph_width, int graph_height,
                               int scale, const uint32_t *samples,
                               uint32_t count, bool rate_mode,
                               double guide_value, double target_value)
{
    if (graph_width < 2 || graph_height < 2 * scale) {
        return;
    }
    overlay_fill(pixels, width, height, x, y, graph_width, graph_height, 20, 22,
                 26, 255);
    overlay_fill(pixels, width, height, x, y, graph_width, scale, 80, 84, 92,
                 255);
    overlay_fill(pixels, width, height, x, y + graph_height - scale,
                 graph_width, scale, 80, 84, 92, 255);
    overlay_fill(pixels, width, height, x, y, scale, graph_height, 80, 84, 92,
                 255);
    overlay_fill(pixels, width, height, x + graph_width - scale, y, scale,
                 graph_height, 80, 84, 92, 255);

    double maximum = guide_value > 0.0 ? guide_value : 1.0;
    double sample_max = 0.0;
    if (samples != NULL) {
        for (uint32_t i = 0; i < count; i++) {
            double value = rate_mode
                               ? (samples[i] > 0
                                      ? 1000000.0 / (double)samples[i]
                                      : 0.0)
                               : (double)samples[i] / 1000.0;
            if (value > sample_max) {
                sample_max = value;
            }
        }
    }
    if (sample_max > maximum) {
        maximum = sample_max;
    }
    if (maximum <= 0.0) {
        maximum = 1.0;
    }
    const double guide = rate_mode ? target_value : guide_value;
    if (guide > maximum) {
        maximum = guide;
    }
    if (guide > 0.0 && guide < maximum) {
        int guide_y = y + graph_height - scale -
                      (int)(guide * (double)(graph_height - 2 * scale) /
                            maximum);
        for (int dotted = 0; dotted < graph_width; dotted += 4 * scale) {
            overlay_fill(pixels, width, height, x + dotted, guide_y,
                         ov_max_int(1, scale), ov_max_int(1, scale), 255, 200,
                         64, 255);
        }
    }
    if (count < 2) {
        return;
    }
    for (int column = 0; column < graph_width; column++) {
        uint32_t index =
            (uint32_t)((int64_t)column * (int64_t)(count - 1) /
                       (graph_width - 1));
        double value = rate_mode
                           ? (samples[index] > 0
                                  ? 1000000.0 / (double)samples[index]
                                  : 0.0)
                           : (double)samples[index] / 1000.0;
        int sample_y = y + graph_height - scale -
                       (int)(value * (double)(graph_height - 2 * scale) /
                             maximum);
        sample_y = ov_clamp_int(sample_y, y + scale,
                                y + graph_height - scale - 1);
        bool late = target_value > 0.0 &&
                    ((rate_mode && value < target_value * 0.5) ||
                     (!rate_mode && value > target_value * 1.5));
        uint8_t r = late ? 255 : (rate_mode ? 96 : 127);
        uint8_t g = late ? 107 : (rate_mode ? 196 : 212);
        uint8_t b = late ? 107 : 255;
        overlay_fill(pixels, width, height, x + column, sample_y, 1,
                     ov_max_int(1, y + graph_height - scale - sample_y), r, g,
                     b, 255);
    }
}

static size_t overlay_format_with_detail(const Xgrid2OverlayInput *input,
                                         const OverlayStyle *style,
                                         char *text, size_t size,
                                         bool *stats_mode_out)
{
    if (stats_mode_out != NULL) {
        *stats_mode_out = input != NULL && input->stats;
    }
    if (text == NULL || size == 0) {
        return 0;
    }
    text[0] = '\0';
    if (input == NULL || !xgrid2_overlay_active(input)) {
        return 0;
    }
    char primary[XGRID2_OVERLAY_TEXT_MAX];
    primary[0] = '\0';
    if (input->stats) {
        overlay_format_stats(input, primary, sizeof(primary));
    } else if (input->diagnostics) {
        overlay_format_diagnostics(input, primary, sizeof(primary),
                                   style->detail);
    } else if (input->fps) {
        overlay_format_fps(input, primary, sizeof(primary));
    }
    if (input->input) {
        char input_text[1024];
        overlay_format_input(input, input_text, sizeof(input_text));
        if (primary[0] != '\0') {
            snprintf(text, size, "%s\n%s", primary, input_text);
        } else {
            snprintf(text, size, "%s", input_text);
        }
    } else {
        snprintf(text, size, "%s", primary);
    }
    return strlen(text);
}

bool xgrid2_overlay_render(Xgrid2OverlayCanvas *canvas,
                           const Xgrid2OverlayInput *input,
                           const Xgrid2OverlayOptions *options,
                           int surface_width, int surface_height, int *out_x,
                           int *out_y)
{
    if (canvas == NULL || input == NULL || options == NULL ||
        surface_width <= 0 || surface_height <= 0 ||
        !xgrid2_overlay_active(input)) {
        return false;
    }
    Xgrid2OverlayOptions safe = *options;
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_POSITION,
                                     safe.position)) {
        safe.position = 0;
    }
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_SCALE,
                                     safe.scale)) {
        safe.scale = 0;
    }
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_OPACITY,
                                     safe.opacity)) {
        safe.opacity = 75;
    }
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_DETAIL,
                                     safe.detail)) {
        safe.detail = 1;
    }
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_INTERVAL,
                                     safe.interval_ms)) {
        safe.interval_ms = 250;
    }
    if (!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_MARGIN,
                                     safe.margin)) {
        safe.margin = 12;
    }
    if (!input->stats && !input->diagnostics && input->fps &&
        safe.detail < 2) {
        safe.detail = 0;
    }
    if (!input->stats && !input->diagnostics && !input->fps && input->input &&
        safe.detail < 2) {
        safe.detail = 0;
    }

    OverlayStyle style;
    style.scale = safe.scale > 0 ? safe.scale
                                 : overlay_auto_scale(surface_height);
    style.opacity = safe.opacity;
    style.detail = safe.detail;

    char text[XGRID2_OVERLAY_TEXT_MAX];
    bool stats_mode = false;
    overlay_format_with_detail(input, &style, text, sizeof(text), &stats_mode);

    int scale = style.scale;
    int width = 0;
    int height = 0;
    overlay_metrics(input, text, scale, style.detail, &width, &height);
    while (scale > 1 &&
           (width + 2 * safe.margin > surface_width ||
            height + 2 * safe.margin > surface_height)) {
        scale--;
        overlay_metrics(input, text, scale, style.detail, &width, &height);
    }
    if (width <= 0 || height <= 0) {
        return false;
    }
    style.scale = scale;

    size_t bytes = (size_t)width * (size_t)height * 4u;
    if (canvas->pixels == NULL || canvas->width != width ||
        canvas->height != height) {
        uint8_t *grown = realloc(canvas->pixels, bytes);
        if (grown == NULL) {
            return false;
        }
        canvas->pixels = grown;
        canvas->width = width;
        canvas->height = height;
    }

    uint8_t alpha =
        (uint8_t)ov_clamp_int(style.opacity * 255 / 100, 0, 255);
    overlay_fill(canvas->pixels, width, height, 0, 0, width, height, 0, 0, 0,
                 alpha);

    const int padding = OV_PADDING * scale;
    const int glyph_height = OV_FONT_HEIGHT * scale;
    const int line_step = glyph_height + OV_LINE_GAP * scale;
    const int lines = overlay_count_lines(text);
    int line = 0;
    const char *cursor = text;
    while (cursor != NULL && line < lines) {
        const char *end = strchr(cursor, '\n');
        size_t length = end != NULL ? (size_t)(end - cursor) : strlen(cursor);
        char line_text[OV_LINE_MAX];
        size_t copied = length < sizeof(line_text) - 1
                            ? length
                            : sizeof(line_text) - 1;
        memcpy(line_text, cursor, copied);
        line_text[copied] = '\0';
        overlay_draw_text(canvas->pixels, width, height, padding,
                          padding + line * line_step, scale, line_text);
        line++;
        cursor = end != NULL ? end + 1 : NULL;
    }

    const int graphs = overlay_graph_count(input, style.detail);
    if (graphs > 0) {
        const int graph_width = width - 2 * padding;
        const double target_fps = overlay_target_fps(input);
        const double target_ms =
            target_fps > 0.0 ? 1000.0 / target_fps : 1000.0 / 60.0;
        int y = padding + lines * line_step - OV_LINE_GAP * scale;
        if (stats_mode) {
            y += OV_GRAPH_GAP * scale;
            overlay_draw_graph(canvas->pixels, width, height, padding, y,
                               graph_width, OV_STATS_GRAPH_HEIGHT * scale,
                               scale, input->frame_samples_us,
                               input->frame_sample_count, false, target_ms,
                               target_ms);
        } else {
            for (int graph = 0; graph < graphs; graph++) {
                char label[64];
                y += OV_GRAPH_GAP * scale;
                if (graph == 0) {
                    double frame_ms = 0.0;
                    if (input->stats_valid && input->stats_snapshot != NULL) {
                        frame_ms = input->stats_snapshot->frame_time_us /
                                   1000.0;
                    }
                    snprintf(label, sizeof(label), "Frame time  %.1f ms",
                             frame_ms);
                } else {
                    snprintf(label, sizeof(label), "Present rate  %.1f fps",
                             input->present_fps);
                }
                overlay_draw_text(canvas->pixels, width, height, padding, y,
                                  scale, label);
                y += line_step;
                overlay_draw_graph(canvas->pixels, width, height, padding, y,
                                   graph_width, OV_GRAPH_HEIGHT * scale, scale,
                                   input->frame_samples_us,
                                   input->frame_sample_count, graph > 0,
                                   graph > 0 ? target_fps : 16.7,
                                   graph > 0 ? target_fps : target_ms);
                y += OV_GRAPH_HEIGHT * scale;
            }
        }
    }

    int x = safe.margin;
    int y_pos = safe.margin;
    if (safe.position == 1 || safe.position == 3) {
        x = surface_width - width - safe.margin;
    }
    if (safe.position == 2 || safe.position == 3) {
        y_pos = surface_height - height - safe.margin;
    }
    if (x < 0) {
        x = 0;
    }
    if (y_pos < 0) {
        y_pos = 0;
    }
    if (out_x != NULL) {
        *out_x = x;
    }
    if (out_y != NULL) {
        *out_y = y_pos;
    }
    canvas->serial++;
    return true;
}

void xgrid2_overlay_canvas_free(Xgrid2OverlayCanvas *canvas)
{
    if (canvas == NULL) {
        return;
    }
    free(canvas->pixels);
    memset(canvas, 0, sizeof(*canvas));
}
