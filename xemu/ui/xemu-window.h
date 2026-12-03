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

/** Returns true when the core is hosted in-process by the shell. */
bool xemu_is_library_mode(void);

#ifdef __cplusplus
}
#endif

#endif /* XEMU_WINDOW_H */
