/*
 * XGrid core run entry point.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The standalone binary owns one run loop. QEMU's global state is single-use,
 * so xemu_run() may be called at most once per process.
 */

#ifndef XEMU_RUN_H
#define XEMU_RUN_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Runs one machine to completion.
 *
 * @param argc Argument count, including the program name.
 * @param argv Arguments; "-config_path <file>" selects the settings file.
 * @return The QEMU exit status.
 */
int xemu_run(int argc, char **argv);

/**
 * Asks the run loop to power the machine off at its next iteration. Safe to
 * call from any thread, including before xemu_run() has started.
 */
void xemu_request_shutdown(void);

/**
 * Sets the vblank pace and guest virtual-clock multiplier used by the shell's
 * fast-forward control. 1 is real time; 4 is four times faster. Safe to call
 * from any thread while the machine runs.
 */
void xemu_set_speed_multiplier(int multiplier);

/**
 * Publishes a speed request immediately for the vblank pace, overlay and
 * readback, then applies the virtual-clock scale on the main loop. Safe to
 * call from any thread that is not holding the BQL.
 */
void xemu_request_speed_multiplier(int multiplier);

/** Returns the current vblank pace multiplier (1 is real time). */
int xemu_get_speed_multiplier(void);

#ifdef _WIN32
/**
 * Handles the shell's registered fast-forward window message.
 *
 * @param message A pointer to the Win32 MSG retrieved by SDL.
 * @return True when the message was the fast-forward request and was consumed.
 */
bool xgrid_speed_message_handle(void *message);
#endif

#ifdef __cplusplus
}
#endif

#endif /* XEMU_RUN_H */
