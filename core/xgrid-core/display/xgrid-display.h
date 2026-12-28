/*
 * XGrid host display integration.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core owns the picture. It paints directly into its own top-level game
 * window and publishes frames only for headless runs and benchmarks
 * (XGRID_DISPLAY_SHM). Presentation filters and the frame-rate
 * overlay are core features: the shell only selects them. Windows uses a named
 * file mapping for the sink; other hosts use a POSIX shared-memory object.
 *
 * Layout (little endian):
 *   uint32 magic   'XGDS'
 *   uint32 width
 *   uint32 height
 *   uint32 stride  bytes per row
 *   uint64 frame   increments once per published frame
 *   pixel data     width x height BGRA, top row first
 *
 * In counters mode the section is only the 32-byte header; a reader that only
 * counts frames never pays for a readback or a pixel copy.
 */

#ifndef XGRID_DISPLAY_H
#define XGRID_DISPLAY_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XGridDisplay XGridDisplay;

/** Creates the display sink state owned by one core context. */
XGridDisplay *xgrid_display_create(void);

/** Releases the sink mapping and frees the display state. */
void xgrid_display_destroy(XGridDisplay *display);

/** Presentation filters implemented by the core's final blit shader. */
typedef enum XGridPresentFilter {
    XGRID_FILTER_NEAREST = 0,
    XGRID_FILTER_BILINEAR = 1,
    XGRID_FILTER_SCANLINE = 2,
    XGRID_FILTER_CRT = 3,
    XGRID_FILTER_SHARP_BILINEAR = 4,
    XGRID_FILTER_CRT_CURVED = 5,
    XGRID_FILTER_BICUBIC = 6,
    XGRID_FILTER_LANCZOS = 7,
    XGRID_FILTER_SCALE2X = 8,
    XGRID_FILTER_CRT_SLOT = 9,
    XGRID_FILTER_CRT_SHADOW = 10,
    XGRID_FILTER_CAS = 11,
    XGRID_FILTER_FSR = 12,
} XGridPresentFilter;

/**
 * Selects the presentation filter. Safe to call before or during a run.
 * Returns -1 for an unknown filter.
 */
int xgrid_present_set_filter(int filter);

/**
 * Returns the active filter. The command, environment, TOML or default layer
 * decided it; there is no "not selected" value.
 */
int xgrid_present_filter(void);

/** Enables or disables the core-drawn frame-rate overlay. */
void xgrid_present_set_overlay(bool enabled);

/** Returns true when the core should draw the frame-rate overlay. */
bool xgrid_present_overlay(void);

/** Enables or disables the core-drawn diagnostics overlay. */
void xgrid_present_set_diagnostic_overlay(bool enabled);

/** Returns true when the core should draw the diagnostics overlay. */
bool xgrid_present_diagnostic_overlay(void);

/** Enables or disables the core-drawn input display overlay. */
void xgrid_present_set_input_overlay(bool enabled);

/** Returns true when the core should draw the input display overlay. */
bool xgrid_present_input_overlay(void);

/** Enables or disables the core-drawn 5DO-style statistics overlay. */
void xgrid_present_set_stats_overlay(bool enabled);

/** Returns true when the core should draw the statistics overlay. */
bool xgrid_present_stats_overlay(void);

/**
 * Returns true when the render thread should hash the next presented frame,
 * and writes the request generation to @p generation.
 */
bool xgrid_display_frame_hash_pending(uint64_t *generation);

/**
 * Delivers the hash computed by the render thread for one request.
 *
 * A zero width or height reports that the core could not read the frame.
 */
void xgrid_display_report_frame_hash(uint32_t hash, uint64_t frame_count,
                                     uint32_t width, uint32_t height,
                                     uint64_t generation);

/**
 * Waits for the next presented frame and returns its core-side hash.
 * Returns 0 on success, -1 on timeout or unreadable frame and -2 when another
 * request is already pending.
 */
int xgrid_display_request_frame_hash(uint32_t *hash, uint64_t *frame_count,
                                     uint32_t *width, uint32_t *height,
                                     int timeout_ms);

/** Selectable overlay corners. */
typedef enum XGridOverlayPosition {
    XGRID_OVERLAY_TOP_LEFT = 0,
    XGRID_OVERLAY_TOP_RIGHT = 1,
    XGRID_OVERLAY_BOTTOM_LEFT = 2,
    XGRID_OVERLAY_BOTTOM_RIGHT = 3,
} XGridOverlayPosition;

/** One runtime-adjustable overlay option. */
typedef enum XGridOverlayOption {
    /** Corner: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right. */
    XGRID_OVERLAY_OPTION_POSITION = 0,
    /** Glyph scale: 0 automatic, 1..4 fixed. */
    XGRID_OVERLAY_OPTION_SCALE,
    /** Panel background opacity, 20..100 percent. */
    XGRID_OVERLAY_OPTION_OPACITY,
    /** Detail: 0 compact, 1 standard graphs, 2 every graph. */
    XGRID_OVERLAY_OPTION_DETAIL,
    /** Minimum panel update interval, 100..2000 ms. */
    XGRID_OVERLAY_OPTION_INTERVAL,
    /** Distance from the picture edge, 0..96 pixels. */
    XGRID_OVERLAY_OPTION_MARGIN,
    XGRID_OVERLAY_OPTION_COUNT,
} XGridOverlayOption;

/** Resolved overlay style read by the core's rasteriser. */
typedef struct XGridPresentOverlayOptions {
    int position;
    int scale;
    int opacity;
    int detail;
    int interval_ms;
    int margin;
} XGridPresentOverlayOptions;

/** Reads the effective overlay style. A NULL output is ignored. */
void xgrid_present_overlay_options(XGridPresentOverlayOptions *options);

/**
 * Selects one overlay option in the command layer and emits its config event.
 *
 * Returns -1 for an unknown option or a value outside its range.
 */
int xgrid_present_set_overlay_option(int option, int value);

/** Records one presentation that missed its deadline. */
void xgrid_present_note_late(uint32_t late_us);

/** Reads the accumulated late-presentation count and worst lateness. */
void xgrid_present_get_late(uint64_t *count, uint32_t *max_us);

/**
 * Records the last capture path cost in microseconds: the whole path, the
 * GPU-to-CPU readback and the encoder call. A capture is a screenshot, a
 * recording frame or a headless pixel publication; counters-only publication
 * has no capture cost.
 */
void xgrid_present_note_capture(uint32_t capture_us, uint32_t readback_us,
                                uint32_t encode_us);

/** Reads the last capture path cost; returns false when no display exists. */
bool xgrid_present_get_capture(uint32_t *capture_us, uint32_t *readback_us,
                               uint32_t *encode_us);

/** Brightness, contrast and saturation use a -100..100 percentage range. */
#define XGRID_COLOR_MIN (-100)
#define XGRID_COLOR_MAX 100
/** Display gamma is expressed as a percentage; 100 is neutral. */
#define XGRID_GAMMA_MIN 50
#define XGRID_GAMMA_MAX 300
/** Overscan is a signed percentage in -20..20; negative values add a border. */
#define XGRID_OVERSCAN_MIN (-20)
#define XGRID_OVERSCAN_MAX 20
/** Per-edge crop limits in console pixels (640x480 reference frame). */
#define XGRID_CROP_HORIZONTAL_MAX 96
#define XGRID_CROP_VERTICAL_MAX 72
/** Highest host-forced anisotropic filtering sample count. */
#define XGRID_ANISOTROPY_MAX 16
/** Highest chosen downsampling factor (the console resolution times it). */
#define XGRID_DOWNSAMPLE_MAX 4

/**
 * Selects the picture colour adjustments applied by the final blit after the
 * DAC palette. Brightness, contrast and saturation are percentages in
 * -100..100; gamma is a percentage in 50..300 (100 is neutral).
 *
 * Returns -1 for a value outside those ranges. Safe to call before or during
 * a run; the next presented frame uses the new values.
 */
int xgrid_present_set_color(int brightness, int contrast, int saturation,
                            int gamma);

/**
 * Reads the live colour adjustments. The command, TOML or default layer
 * decided them.
 */
bool xgrid_present_color(int *brightness, int *contrast, int *saturation,
                         int *gamma);

/**
 * Selects integer scaling and overscan for the final blit. Integer scaling
 * uses the largest whole multiple of the aspect-corrected picture that fits,
 * centred with black borders. Positive overscan crops that percentage from
 * every edge; negative overscan (down to -20) adds an underscan border of that
 * percentage instead.
 *
 * Returns -1 for an overscan value outside -20..20.
 */
int xgrid_present_set_geometry(int integer_scale, int overscan);

/**
 * Reads the live geometry selection. The command, TOML or default layer
 * decided it.
 */
bool xgrid_present_geometry(int *integer_scale, int *overscan);

/**
 * Selects per-edge cropping in console pixels of the 640x480 reference frame.
 * Left/right accept 0..96 and top/bottom accept 0..72; the cropped region
 * fills the picture area without being stretched.
 *
 * Returns -1 for any value outside its range.
 */
int xgrid_present_set_crop(int left, int right, int top, int bottom);

/** Reads the live per-edge crop. NULL outputs are ignored. */
void xgrid_present_crop(int *left, int *right, int *top, int *bottom);

/**
 * Selects host-forced anisotropic filtering. 0 keeps only the guest's own
 * request; 2, 4, 8 and 16 raise mipmapped linear-filtered textures to at
 * least that level, capped by the renderer's device limit.
 *
 * Returns -1 for any value other than 0, 2, 4, 8 or 16.
 */
int xgrid_present_set_anisotropy(int anisotropy);

/** Reads the live host anisotropy override (0, 2, 4, 8 or 16). */
int xgrid_present_anisotropy(void);

/** Enables or disables anti-aliasing on the final presentation path. */
void xgrid_present_set_fxaa(bool enabled);

/** Returns true when anti-aliasing is enabled. */
bool xgrid_present_fxaa(void);

/**
 * Selects the downsampling target: 0 off, or 1, 2, 4 for the console's
 * resolution times that factor. The renderer averages the internal frame down
 * to that resolution on the GPU before presenting it.
 *
 * Returns -1 for any value other than 0, 1, 2 or 4.
 */
int xgrid_present_set_downsample(int factor);

/** Reads the live downsampling target. */
int xgrid_present_downsample(void);

/**
 * Selects a libretro/Vulkan shader preset (.slangp) for the final picture.
 * An empty string or NULL disables the preset at the command layer (use
 * CONFIG RESET to fall back to the environment, TOML or default). Relative
 * paths are resolved
 * beside the core (including its presets folder) and in the user's settings
 * shaders folder. The preset runs on the Vulkan presentation path when the
 * optional librashader runtime is available; other paths keep the selected
 * built-in filter.
 *
 * Returns -1 when the path is longer than XGRID_PRESET_PATH_MAX - 1 bytes.
 */
int xgrid_present_set_preset(const char *path);

/** Copies the live preset path (empty when disabled). Returns false when no buffer is given. */
bool xgrid_present_preset(char *out, size_t size);

/**
 * Selects the preset tuning text: semicolon-separated "name=value" pairs, for
 * example "hardScan=-8;shadowMask=1.5". NULL or an empty string restores every
 * parameter to the preset's default at the command layer.
 *
 * Returns -1 when the text is longer than XGRID_PRESET_PARAMS_MAX - 1 bytes.
 */
int xgrid_present_set_preset_params(const char *params);

/** Copies the live preset tuning text. Returns false when no buffer is given. */
bool xgrid_present_preset_params(char *out, size_t size);

/** Auto frame-rate limit: follow the active display refresh. */
#define XGRID_FRAME_LIMIT_AUTO (-1)
/** Highest fixed frame-rate limit accepted by the presentation settings. */
#define XGRID_FRAME_LIMIT_MAX 1000
/** Auto fallback when the display refresh is unknown or invalid. */
#define XGRID_FRAME_LIMIT_FALLBACK 60

/**
 * Selects the presentation frame-rate limit. 0 means unlimited (the render
 * thread presents as often as the host allows); -1 means Auto, which resolves
 * to the active display refresh and re-resolves when the display or fullscreen
 * mode changes; 1..1000 caps presented frames per second. The guest's own
 * clock and vblank pace are unchanged: the limit only decides how often the
 * core samples and presents the latest picture.
 *
 * Returns -1 for a value outside -1..1000.
 */
int xgrid_present_set_frame_limit(int fps);

/**
 * Returns the configured frame-rate limit: -1 Auto, 0 unlimited or 1..1000.
 * The DISPLAY command or XGRID_FPS_LIMIT selects it; an unconfigured launch is
 * unlimited so the core keeps its historical behavior.
 */
int xgrid_present_frame_limit(void);

/**
 * Resolves a configured frame-rate limit to the effective cap in frames per
 * second. Fixed limits pass through, 0 stays unlimited, and Auto (-1) rounds
 * display_hz to the nearest whole Hz (clamped to 1..1000). Auto falls back to
 * XGRID_FRAME_LIMIT_FALLBACK (60) while the display refresh is unknown or
 * unusable (display_hz < 1) and re-resolves on the next call after the display
 * reports one.
 */
int xgrid_present_resolve_frame_limit(int configured, double display_hz);

/**
 * Enables or disables frame skipping. With skipping on, a presenter that
 * missed a deadline drops the backlog and resumes at the next interval instead
 * of presenting the missed frames in a burst. It has no effect while the frame
 * limit is unlimited.
 */
void xgrid_present_set_frame_skip(bool enabled);

/** Returns true when missed presentations may be dropped. */
bool xgrid_present_frame_skip(void);

/**
 * Selects the shared-section sink by name instead of the environment. Used by
 * tests and tools that do not set XGRID_DISPLAY_SHM.
 */
void xgrid_display_set_sink(const char *name);

/**
 * Returns true when a shared-section sink was requested in the environment.
 */
bool xgrid_display_enabled(void);

/**
 * Called after a frame has been published, so the core can react to a new
 * picture (a single-frame step stops here). May run on any thread.
 */
typedef void (*XGridDisplayFrameCallback)(void *opaque);

/** Registers the frame callback, or clears it with NULL. */
void xgrid_display_set_frame_callback(XGridDisplayFrameCallback callback,
                                      void *opaque);

/**
 * Copies one BGRA frame into the shared section, top row first.
 *
 * The section is created on the first call and recreated when the geometry
 * changes. Safe to call when the sink is disabled (it does nothing).
 */
void xgrid_display_publish(const void *pixels, uint32_t width, uint32_t height,
                           uint32_t stride);

/**
 * Copies one RGBA frame into the shared section, converting to the section's
 * BGRA layout with the top row first. Used by backends that read their own
 * frame surface instead of glReadPixels.
 */
void xgrid_display_publish_rgba(const void *pixels, uint32_t width,
                                uint32_t height, uint32_t stride);

/**
 * Selects counters-only publication. The section then contains just the
 * 32-byte header, and publish calls skip every pixel copy. A reader that only
 * needs the frame counter (a headless benchmark) uses this so the core does
 * not pay for a readback, a format conversion or a shared-memory copy.
 */
void xgrid_display_set_counters_only(bool enabled);

/** Returns true when the sink publishes the header without pixels. */
bool xgrid_display_counters_only(void);

/**
 * Publishes one frame counter and header without pixels. The geometry must be
 * non-zero so a counter reader can validate the section; the core calls this
 * instead of a readback when counters-only mode is selected.
 */
void xgrid_display_publish_counters(uint32_t width, uint32_t height,
                                    uint32_t stride);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_DISPLAY_H */
