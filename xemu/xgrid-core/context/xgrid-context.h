/*
 * XGrid core context.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The context is the identity of one core instance. It owns the command
 * dispatcher, event ring, settings resolver, display sink, input sink, active
 * machine and effective configuration. Audio attaches incrementally. The
 * context also owns the process policy that QEMU's globals cannot express: one
 * machine per process.
 */

#ifndef XGRID_CONTEXT_H
#define XGRID_CONTEXT_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_CONTEXT_VERSION 1u

typedef struct XGridContext XGridContext;
typedef struct XGridCommandRegistry XGridCommandRegistry;
typedef struct XGridEventRing XGridEventRing;
typedef struct XGridSettings XGridSettings;
typedef struct XGridDisplay XGridDisplay;
typedef struct XGridInput XGridInput;

/** Releases one context-owned private state object. */
typedef void (*XGridContextPrivateDestructor)(void *state);

/**
 * Creates the process context. Only one context can exist at a time.
 *
 * @return the context, or NULL with @p error filled when one already exists.
 */
XGridContext *xgrid_context_create(char *error, size_t size);

/** Returns the current context, creating it when none exists. */
XGridContext *xgrid_context_ensure(char *error, size_t size);

/** Destroys the context. The one-machine-per-process claim is not released. */
void xgrid_context_destroy(XGridContext *context);

/** Returns the current context, or NULL before creation. */
XGridContext *xgrid_context_current(void);

/**
 * Claims the process for one machine. Succeeds once per process; a second call
 * returns false with a policy error.
 */
bool xgrid_context_claim_machine(XGridContext *context, char *error,
                                 size_t size);

/** Attaches the active machine to the context, or clears it with NULL. */
void xgrid_context_set_machine(XGridContext *context, void *machine);

/** Returns the machine attached to the context, or NULL. */
void *xgrid_context_machine(XGridContext *context);

/** Returns the machine attached to the current context, or NULL. */
void *xgrid_context_machine_current(void);

/** Attaches the effective configuration object to the context. */
void xgrid_context_set_config(XGridContext *context, void *config);

/** Returns the configuration object attached to the context, or NULL. */
void *xgrid_context_config(XGridContext *context);

/** Records whether the claimed machine is currently running. */
void xgrid_context_set_machine_running(XGridContext *context, bool running);

/** Returns true when this context has claimed the process machine. */
bool xgrid_context_machine_claimed(const XGridContext *context);

/** Returns true when the claimed machine is running. */
bool xgrid_context_machine_running(const XGridContext *context);

/** Returns the last error recorded on the context, or an empty string. */
const char *xgrid_context_error(const XGridContext *context);

/** Returns the command registry owned by the context. */
XGridCommandRegistry *xgrid_context_commands(XGridContext *context);

/** Returns the event ring owned by the context. */
XGridEventRing *xgrid_context_events(XGridContext *context);

/** Returns the settings resolver owned by the context. */
XGridSettings *xgrid_context_settings(XGridContext *context);

/** Returns the display sink state owned by the context. */
XGridDisplay *xgrid_context_display(XGridContext *context);

/** Returns the input sink state owned by the context. */
XGridInput *xgrid_context_input(XGridContext *context);

/**
 * Attaches one context-owned private state object.
 *
 * The context calls @p destroy when it is destroyed, after the public
 * subsystems have been released. One state object can be attached at a time.
 */
void xgrid_context_set_private(XGridContext *context, void *state,
                               XGridContextPrivateDestructor destroy);

/** Returns the private state object, or NULL before it is attached. */
void *xgrid_context_private(XGridContext *context);

/*
 * The default host audio backend is owned by the context. QEMU's audio mixer
 * creates and frees it; the context only keeps the handle so a second machine
 * or a test does not reuse a process-global.
 */
void xgrid_context_set_host_audio(XGridContext *context, void *backend);
void *xgrid_context_host_audio(XGridContext *context);
void *xgrid_context_host_audio_current(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CONTEXT_H */
