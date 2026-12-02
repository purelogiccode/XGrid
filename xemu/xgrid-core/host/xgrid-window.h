/*
 * XGrid native window handle.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The renderer needs a native window for its platform surface, but it must not
 * depend on SDL. The host publishes the handle once after creating the window;
 * Vulkan presenters read it when they create VkSurfaceKHR.
 */

#ifndef XGRID_WINDOW_H
#define XGRID_WINDOW_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Native windowing system behind the core window. */
typedef enum XGridWindowKind {
    XGRID_WINDOW_NONE = 0,
    /** display is an HINSTANCE and handle is an HWND. */
    XGRID_WINDOW_WIN32 = 1,
    /** display is a Display* and handle is an X11 Window. */
    XGRID_WINDOW_X11 = 2,
    /** display is a wl_display* and handle is a wl_surface*. */
    XGRID_WINDOW_WAYLAND = 3,
} XGridWindowKind;

/** One native window. All fields are opaque to the renderer. */
typedef struct XGridWindow {
    uint32_t kind;
    uint32_t reserved;
    void *display;
    uintptr_t handle;
} XGridWindow;

/**
 * Publishes the core window. Call once after SDL creates it and before the
 * renderer creates its instance. A second call replaces the handle.
 */
void xgrid_window_set_native(uint32_t kind, void *display, uintptr_t handle);

/** Copies the published handle. Returns false when none is available. */
bool xgrid_window_get_native(XGridWindow *window);

/** Clears the published handle at shutdown. */
void xgrid_window_clear_native(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_WINDOW_H */
