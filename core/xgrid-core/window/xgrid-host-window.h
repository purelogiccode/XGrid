/*
 * XGrid host window contract.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core's SDL window is the implementation; presentation backends ask for
 * native handles, size, visibility and fullscreen through this interface
 * instead of reading SDL properties themselves. `ui/xemu.c` implements it.
 */

#ifndef XGRID_HOST_WINDOW_H
#define XGRID_HOST_WINDOW_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Opaque host window. */
typedef struct XGridHostWindow XGridHostWindow;

/** Native handles a presenter may request. */
typedef enum XGridHostWindowNative {
    XGRID_HOST_WINDOW_NATIVE_WIN32_HWND = 0,
    XGRID_HOST_WINDOW_NATIVE_X11_DISPLAY = 1,
    XGRID_HOST_WINDOW_NATIVE_X11_WINDOW = 2,
    XGRID_HOST_WINDOW_NATIVE_WAYLAND_DISPLAY = 3,
    XGRID_HOST_WINDOW_NATIVE_WAYLAND_SURFACE = 4,
    XGRID_HOST_WINDOW_NATIVE_COCOA_WINDOW = 5,
    XGRID_HOST_WINDOW_NATIVE_METAL_LAYER = 6,
} XGridHostWindowNative;

/** Returns the core's host window, or NULL before it is created. */
XGridHostWindow *xemu_get_host_window(void);

/**
 * Returns a native handle for the window, or NULL when the platform does not
 * provide it. The Metal layer is created on first use.
 */
void *xgrid_host_window_native(XGridHostWindow *window,
                               XGridHostWindowNative kind);

/** Returns the SDL video driver name ("windows", "x11", "wayland", "cocoa"). */
const char *xgrid_host_window_video_driver(XGridHostWindow *window);

/** Returns the logical window size. */
bool xgrid_host_window_get_size(XGridHostWindow *window, int *width,
                                int *height);

/** Returns the pixel (drawable) size. */
bool xgrid_host_window_get_pixel_size(XGridHostWindow *window, int *width,
                                      int *height);

/** Returns true when the window is hidden. */
bool xgrid_host_window_is_hidden(XGridHostWindow *window);

/** Shows, hides, focuses or titles the window. */
void xgrid_host_window_show(XGridHostWindow *window);
void xgrid_host_window_hide(XGridHostWindow *window);
void xgrid_host_window_focus(XGridHostWindow *window);
void xgrid_host_window_set_title(XGridHostWindow *window, const char *title);

/** Enters or leaves fullscreen. */
bool xgrid_host_window_set_fullscreen(XGridHostWindow *window, bool fullscreen);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_HOST_WINDOW_H */
