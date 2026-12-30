/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - core-drawn
 * presentation overlay panel.
 *
 * The shell only selects the FPS, diagnostics, statistics and input-display
 * overlays and their style. This module owns the text, CPU rasteriser and
 * placement; the host uploads the RGBA panel through xbased's own overlay
 * texture/triangle API, so every pixel stays in the core process.
 */
#ifndef XGRID2_OVERLAY_H
#define XGRID2_OVERLAY_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "xgrid-core/abi/xgrid-core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_OVERLAY_PADS 4u
#define XGRID2_OVERLAY_TEXT_MAX 4096u

/** One runtime-adjustable overlay style option (same wire order as the core). */
typedef enum Xgrid2OverlayOption {
    XGRID2_OVERLAY_OPTION_POSITION = 0,
    XGRID2_OVERLAY_OPTION_SCALE = 1,
    XGRID2_OVERLAY_OPTION_OPACITY = 2,
    XGRID2_OVERLAY_OPTION_DETAIL = 3,
    XGRID2_OVERLAY_OPTION_INTERVAL = 4,
    XGRID2_OVERLAY_OPTION_MARGIN = 5,
    XGRID2_OVERLAY_OPTION_COUNT = 6,
} Xgrid2OverlayOption;

typedef struct Xgrid2OverlayOptions {
    int position;    /* 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right */
    int scale;       /* 0 automatic, 1..4 fixed */
    int opacity;     /* panel background, 20..100 percent */
    int detail;      /* 0 compact, 1 standard, 2 full */
    int interval_ms; /* minimum panel rebuild interval, 100..2000 ms */
    int margin;      /* distance from the picture edge, 0..96 pixels */
} Xgrid2OverlayOptions;

typedef struct Xgrid2OverlayPad {
    bool valid;
    uint32_t buttons;
    int32_t lx, ly, rx, ry, lt, rt;
} Xgrid2OverlayPad;

typedef struct Xgrid2OverlayInput {
    bool fps;
    bool diagnostics;
    bool stats;
    bool input;
    const XGridCoreStatsEx *stats_snapshot;
    bool stats_valid;
    double present_fps;
    double present_ms;
    int speed;
    bool replay;
    uint64_t replay_frame;
    const uint32_t *frame_samples_us; /* chronological, newest last */
    uint32_t frame_sample_count;
    Xgrid2OverlayPad pads[XGRID2_OVERLAY_PADS];
} Xgrid2OverlayInput;

typedef struct Xgrid2OverlayCanvas {
    uint8_t *pixels;
    int width;
    int height;
    uint32_t serial;
} Xgrid2OverlayCanvas;

/** Initializes the default overlay style (top-left, automatic scale, 75% opacity, standard detail, 250 ms, 12 px margin). */
void xgrid2_overlay_options_init(Xgrid2OverlayOptions *options);

/** Returns true when option/value is a valid overlay style pair. */
bool xgrid2_overlay_option_valid(int option, int value);

/** Sets one overlay option. Returns false for an invalid option or value. */
bool xgrid2_overlay_options_set(Xgrid2OverlayOptions *options, int option,
                                int value);

/** Reads one overlay option, or 0 for an unknown option or NULL. */
int xgrid2_overlay_option_get(const Xgrid2OverlayOptions *options, int option);

/** Returns true when at least one overlay is enabled. */
bool xgrid2_overlay_active(const Xgrid2OverlayInput *input);

/** Formats the panel text for the active overlays. Returns its length. */
size_t xgrid2_overlay_format(const Xgrid2OverlayInput *input, char *text,
                             size_t size, bool *stats_mode_out);

/**
 * Rasterises the panel into the reusable canvas and computes its window
 * placement. Returns false when no overlay is active or memory is exhausted.
 */
bool xgrid2_overlay_render(Xgrid2OverlayCanvas *canvas,
                           const Xgrid2OverlayInput *input,
                           const Xgrid2OverlayOptions *options,
                           int surface_width, int surface_height, int *out_x,
                           int *out_y);

/** Releases the canvas pixel buffer. */
void xgrid2_overlay_canvas_free(Xgrid2OverlayCanvas *canvas);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_OVERLAY_H */
