/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - presenting the
 * HLE GPU's front image and the host services around it.
 *
 * Moved from xbased 1.4.10 native/app/app.h and trimmed to the interface the
 * XGrid host uses.
 */
#ifndef XGRID2_PRESENT_H
#define XGRID2_PRESENT_H

#include "native/core/nc.h"

typedef struct HleWindow HleWindow;

/* present.c - on the window's thread. */
bool nc_present_init(void);
/* A game's run starting: the picture's settings back to their defaults
 * (each run sets its own), no frame of it shown yet, its counts afresh */
void nc_present_run_reset(void);
/* The window's rows, in pixels, left black over what is drawn in it */
int nc_win_top(void);
/* A game's run over: the overlay's changes no longer held for its next frame */
void nc_present_run_end(void);
/* A savestate reload restarts the core run but keeps the picture settings. */
void nc_present_run_reload_reset(void);
/* Once per display refresh: the newest frame (or the last one) letterboxed
 * into win, waiting for the panel; false when nothing could be presented
 * (the HLE GPU not up yet, no window). */
bool nc_present_frame(HleWindow *win);
/* The presenter set up for win and its swapchain made on a thread of its
 * own, ahead of the first frame, which waits for it; _wait: done (the
 * process ending) */
void nc_present_prepare_start(HleWindow *win);
void nc_present_prepare_wait(void);
/* The picture's shape on screen: the frame's own (auto: 4:3 for 640x480),
 * 4:3, 16:9 (a widescreen title's anamorphic 640x480), or the whole window. */
enum { NC_ASPECT_AUTO, NC_ASPECT_NATIVE, NC_ASPECT_4_3, NC_ASPECT_16_9, NC_ASPECT_STRETCH };
void nc_present_set_aspect(int mode);
/* Center the picture at one frame line per window pixel instead of scaling it
 * to the window. */
void nc_present_set_center_fit(bool on);
/* The console is set to widescreen: auto shows a 4:3-sized frame as 16:9
 * (a widescreen title renders anamorphic into it). */
void nc_present_set_widescreen(bool on);
void nc_present_set_widescreen_patch(bool on);
/* Overscan as a TV's: pct percent of the frame hidden past the screen's
 * edges, the frame grown about its middle to do it; pct < 0 underscan. */
void nc_present_set_overscan(int pct);
/* The frame's borders cut off, console pixels off its left, right, top and
 * bottom edges (of 640x480; 0 none, each side on its own). */
void nc_present_set_crop(int l, int r, int t, int b);
/* FXAA over each frame before it's scaled to the window. */
void nc_present_set_fxaa(bool on);
/* Legacy presenter callback hooks; Core2 draws its overlays through the
 * generic overlay API in xgrid2_overlay.c instead of xbased's built-in OSD. */
int nc_osd_level(void);
void nc_osd_tick(uint64_t presented);
float nc_osd_fps(void);
/* A frame smaller than its place in the window: scaled up bilinearly, by AMD
 * FidelityFX Super Resolution 1, nearest, whole-multiple integer, sharp
 * bilinear, bicubic, Lanczos, Scale2x or CAS (a larger one is always averaged
 * down). */
enum {
    NC_UPSCALE_BILINEAR,
    NC_UPSCALE_FSR,
    NC_UPSCALE_NEAREST,
    NC_UPSCALE_INTEGER,
    NC_UPSCALE_SHARP_BILINEAR,
    NC_UPSCALE_BICUBIC,
    NC_UPSCALE_LANCZOS,
    NC_UPSCALE_SCALE2X,
    NC_UPSCALE_CAS,
};
void nc_present_set_upscale(int mode);
/* An "upscale=" value: "fsr", and "sgsr" (an older setting FSR replaced) as
 * FSR, "nearest", "integer", "sharp-bilinear" ("sharp"), "bicubic", "lanczos",
 * "scale2x" or "cas"; anything else bilinear. */
int nc_upscale_from_name(const char *v);
/* Downsampling: the frame, drawn at the render scale, averaged to the
 * console's resolution times k (1, 2 or 4; 0 off) before it's scaled to the
 * window. */
void nc_present_set_down(int k);
/* Frames the title presented per second over the last half second, their
 * average interval, and the last one's (ms). */
void nc_present_stats(float *fps, float *avg_ms, float *last_ms);
/* A title frame has been on screen (any thread). */
bool nc_present_shown(void);
/* The picture's visible rectangle inside the window as 0..1 fractions:
 * the left and top edges and its width and height. False before a frame. */
bool nc_present_viewport(float *x, float *y, float *w, float *h);

/* vsync.c - the panel's vsyncs to the emulated display's vblank clock (hwnd:
 * the window, on Windows: the display it is on). */
void nc_vsync_start(void *hwnd);
#if defined(_WIN32) && !defined(XBASED_UWP)
/* The window may be on another display, or the display in another mode */
void nc_vsync_look(void);
#endif
#ifdef XBASED_UWP
/* A frame presented then (the Xbox: how long after its vblank, for the lead) */
void nc_vsync_presented(uint64_t ns);
#endif

#endif
