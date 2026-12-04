/*
 * XGrid core command dispatcher.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See protocol/xgrid-protocol.h. Handlers are registered once, before the
 * machine starts, and must be safe on the caller's thread: a command that
 * needs the main loop or the core thread queues the work itself.
 */

#ifndef XGRID_COMMAND_H
#define XGRID_COMMAND_H

#include <stdbool.h>

#include "../protocol/xgrid-protocol.h"

/**
 * Handles one request. `opaque` is the value passed to dispatch.
 *
 * Returns a dispatcher status. A handler that reports a feature-level code
 * stores it in `result->value` and returns XGRID_STATUS_OK.
 */
typedef int (*XGridCommandHandler)(void *opaque,
                                   const XGridCommand *command,
                                   XGridCommandResult *result);

/** One independent command table, owner of the registered handlers. */
typedef struct XGridCommandRegistry XGridCommandRegistry;

/** Creates and initializes a registry, or NULL on allocation failure. */
XGridCommandRegistry *xgrid_command_registry_create(void);

/** Destroys a registry created by xgrid_command_registry_create(). */
void xgrid_command_registry_destroy(XGridCommandRegistry *registry);

/** Registers the built-in PING command. Idempotent. */
void xgrid_command_registry_init(XGridCommandRegistry *registry);

/** Registers one command in @p registry. */
bool xgrid_command_registry_register(XGridCommandRegistry *registry,
                                     uint32_t id, const char *name,
                                     uint32_t min_args, uint32_t max_args,
                                     XGridCommandHandler handler);

/** Registers one command with an explicit thread requirement. */
bool xgrid_command_registry_register_on_thread(
    XGridCommandRegistry *registry, uint32_t id, const char *name,
    uint32_t min_args, uint32_t max_args, XGridCommandThread thread,
    XGridCommandHandler handler);

/** Records the calling thread as the main loop for @p registry. */
void xgrid_command_registry_set_main_thread(XGridCommandRegistry *registry);

/** Returns true when the calling thread is @p registry's main loop. */
bool xgrid_command_registry_on_main_thread(XGridCommandRegistry *registry);

/** Validates and runs one command in @p registry. */
int xgrid_command_registry_dispatch(XGridCommandRegistry *registry,
                                    void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result);

/**
 * Releases a result payload after the transport has copied it.
 *
 * Safe on a zeroed result and on a result without an owner. The handler keeps
 * ownership until this call, so a transport must copy `text` and `data` first.
 */
void xgrid_command_result_release(XGridCommandResult *result);

/** Registers the built-in commands. Idempotent. */
void xgrid_command_init(void);

/**
 * Registers one command. Registration happens before start and is not
 * thread-safe with dispatch.
 *
 * @return true when registered, false for an out-of-range id, an empty name,
 *         inverted argument bounds or a duplicate id.
 */
bool xgrid_command_register(uint32_t id, const char *name, uint32_t min_args,
                            uint32_t max_args, XGridCommandHandler handler);

/**
 * Registers one command with an explicit thread requirement.
 *
 * A MAIN command is scheduled on the core's main loop when the caller is
 * another thread; CALLER commands run inline.
 */
bool xgrid_command_register_on_thread(uint32_t id, const char *name,
                                      uint32_t min_args, uint32_t max_args,
                                      XGridCommandThread thread,
                                      XGridCommandHandler handler);

/**
 * Records the calling thread as the core main loop. Call once from the thread
 * that runs the main loop, before dispatching MAIN commands.
 */
void xgrid_command_set_main_thread(void);

/** Returns true when the calling thread is the recorded main loop thread. */
bool xgrid_command_on_main_thread(void);

/**
 * Validates and runs one command.
 *
 * @return A dispatcher status; XGRID_STATUS_OK means the handler ran.
 */
int xgrid_command_dispatch(void *opaque, const XGridCommand *command,
                           XGridCommandResult *result);

/** Returns a stable name for a dispatcher status. */
const char *xgrid_command_status_name(int status);

#endif /* XGRID_COMMAND_H */
