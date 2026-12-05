/*
 * XGrid core window access.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core owns the SDL window. Presentation backends that need the native
 * handle (Vulkan surfaces, embedding) obtain it here instead of reaching into
 * ui/xemu.c.
 */

#ifndef XEMU_WINDOW_H
#define XEMU_WINDOW_H

#include <SDL3/SDL_video.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Returns the core's main window, or NULL before it is created. */
SDL_Window *xemu_get_main_window(void);

/**
 * Returns the current display refresh rate in Hz for the monitor that owns the
 * core window, or 0 when the platform or display mode does not report one.
 */
double xemu_get_window_refresh_hz(void);

/** Requests the core window toggles its fullscreen state. */
#define XEMU_FULLSCREEN_TOGGLE 0

/** Requests the core window enters fullscreen. */
#define XEMU_FULLSCREEN_ENTER 1

/** Requests the core window leaves fullscreen. */
#define XEMU_FULLSCREEN_LEAVE 2

/**
 * Queues a fullscreen change for the core's own window.
 *
 * Safe to call from any thread; the window loop applies it on the window
 * thread. A request without a window (headless runs) is dropped there.
 *
 * @param mode One of the XEMU_FULLSCREEN_* values.
 * @return True when the request was queued.
 */
bool xemu_request_fullscreen(int mode);

#ifdef __cplusplus
}
#endif

#endif /* XEMU_WINDOW_H */
