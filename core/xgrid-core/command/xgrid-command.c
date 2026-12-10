/*
 * XGrid core command dispatcher.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See command/xgrid-command.h. The table is small and static: the core has a
 * fixed command surface, so a dynamic allocation here would only add failure
 * paths to the one path every host operation goes through. A registry owns one
 * table; the default registry keeps the legacy wrappers buildable while the
 * context moves the product onto its own registry.
 */

#include "qemu/osdep.h"
#include "qemu/main-loop.h"
#include "qemu/thread.h"
#include "block/aio.h"

#include "xgrid-command.h"

#include "../context/xgrid-context.h"

#include <string.h>

#define XGRID_COMMAND_MAX (128u)
/* A queued MAIN command must not outlive the loop that runs it. */
#define XGRID_COMMAND_TIMEOUT_MS 5000

typedef struct XGridCommandEntry {
    const char *name;
    uint32_t min_args;
    uint32_t max_args;
    XGridCommandThread thread;
    XGridCommandHandler handler;
} XGridCommandEntry;

struct XGridCommandRegistry {
    XGridCommandEntry commands[XGRID_COMMAND_MAX];
    bool initialized;
    QemuThread main_thread;
    bool main_thread_set;
};

static XGridCommandRegistry g_default_registry;

typedef struct XGridPendingCommand {
    QemuSemaphore done;
    XGridCommandHandler handler;
    void *opaque;
    XGridCommand command;
    XGridCommandResult result;
    char *text;
    int status;
    gint refs;
} XGridPendingCommand;

void xgrid_command_result_release(XGridCommandResult *result)
{
    if (result == NULL || result->release == NULL) {
        return;
    }

    result->release(result->release_opaque);
    result->release = NULL;
    result->release_opaque = NULL;
}

static void xgrid_pending_release(XGridPendingCommand *pending)
{
    if (g_atomic_int_dec_and_test(&pending->refs)) {
        xgrid_command_result_release(&pending->result);
        qemu_sem_destroy(&pending->done);
        g_free(pending->text);
        g_free(pending);
    }
}

static void xgrid_run_pending(void *opaque)
{
    XGridPendingCommand *pending = opaque;

    pending->status = pending->handler(pending->opaque, &pending->command,
                                       &pending->result);
    qemu_sem_post(&pending->done);
    xgrid_pending_release(pending);
}

static int xgrid_command_ping(void *opaque, const XGridCommand *command,
                              XGridCommandResult *result)
{
    (void)opaque;
    (void)command;

    result->value = (int32_t)XGRID_PROTOCOL_VERSION;
    return XGRID_STATUS_OK;
}

void xgrid_command_registry_init(XGridCommandRegistry *registry)
{
    if (registry == NULL || registry->initialized) {
        return;
    }
    registry->initialized = true;

    (void)xgrid_command_registry_register(registry, XGRID_CMD_PING, "PING", 0,
                                          0, xgrid_command_ping);
}

bool xgrid_command_registry_register(XGridCommandRegistry *registry,
                                     uint32_t id, const char *name,
                                     uint32_t min_args, uint32_t max_args,
                                     XGridCommandHandler handler)
{
    return xgrid_command_registry_register_on_thread(
        registry, id, name, min_args, max_args, XGRID_THREAD_CALLER, handler);
}

bool xgrid_command_registry_register_on_thread(
    XGridCommandRegistry *registry, uint32_t id, const char *name,
    uint32_t min_args, uint32_t max_args, XGridCommandThread thread,
    XGridCommandHandler handler)
{
    if (registry == NULL || id >= XGRID_CMD__COUNT ||
        id >= XGRID_COMMAND_MAX || name == NULL || name[0] == '\0' ||
        handler == NULL || min_args > max_args ||
        max_args > XGRID_COMMAND_MAX_ARGS) {
        return false;
    }

    if (registry->commands[id].handler != NULL) {
        return false;
    }

    registry->commands[id].name = name;
    registry->commands[id].min_args = min_args;
    registry->commands[id].max_args = max_args;
    registry->commands[id].thread = thread;
    registry->commands[id].handler = handler;
    return true;
}

void xgrid_command_registry_set_main_thread(XGridCommandRegistry *registry)
{
    if (registry == NULL) {
        return;
    }

    qemu_thread_get_self(&registry->main_thread);
    registry->main_thread_set = true;
}

bool xgrid_command_registry_on_main_thread(XGridCommandRegistry *registry)
{
    return registry != NULL && registry->main_thread_set &&
           qemu_thread_is_self(&registry->main_thread);
}

int xgrid_command_registry_dispatch(XGridCommandRegistry *registry,
                                    void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result)
{
    const XGridCommandEntry *entry;

    if (registry == NULL || command == NULL || result == NULL) {
        return XGRID_STATUS_BAD_ARGUMENT;
    }

    memset(result, 0, sizeof(*result));

    if (command->version != XGRID_PROTOCOL_VERSION) {
        return XGRID_STATUS_BAD_VERSION;
    }

    if (command->id >= XGRID_CMD__COUNT || command->id >= XGRID_COMMAND_MAX) {
        return XGRID_STATUS_UNKNOWN_COMMAND;
    }

    entry = &registry->commands[command->id];
    if (entry->handler == NULL) {
        return XGRID_STATUS_UNKNOWN_COMMAND;
    }

    if (command->argc < entry->min_args || command->argc > entry->max_args) {
        return XGRID_STATUS_BAD_ARGUMENT;
    }

    if (entry->thread == XGRID_THREAD_MAIN &&
        !xgrid_command_registry_on_main_thread(registry)) {
        XGridContext *context = xgrid_context_current();

        /*
         * A queued command is run by the core main loop. Once the machine has
         * stopped there is no loop left to run it, so refuse instead of
         * waiting on an event that will never be set.
         */
        if (context != NULL && !xgrid_context_machine_running(context)) {
            return XGRID_STATUS_NOT_RUNNING;
        }

        if (qemu_get_aio_context() != NULL) {
            XGridPendingCommand *pending = g_new0(XGridPendingCommand, 1);
            int status;

            pending->handler = entry->handler;
            pending->opaque = opaque;
            pending->command = *command;
            pending->command.text = NULL;
            if (command->text != NULL) {
                pending->text = g_strdup(command->text);
                pending->command.text = pending->text;
            }
            pending->refs = 2; /* the waiter and the bottom half */
            qemu_sem_init(&pending->done, 0);
            aio_bh_schedule_oneshot(qemu_get_aio_context(),
                                    xgrid_run_pending, pending);
            if (qemu_sem_timedwait(&pending->done,
                                   XGRID_COMMAND_TIMEOUT_MS) != 0) {
                /*
                 * The loop is stopping and will not run the bottom half. Drop
                 * the waiter's reference and return instead of waiting forever;
                 * the bottom half owns the other reference and frees the
                 * request if it ever runs.
                 */
                xgrid_pending_release(pending);
                return XGRID_STATUS_NOT_RUNNING;
            }

            *result = pending->result;
            status = pending->status;
            /* The caller now owns the payload; the pending request must not
             * release it again when its refcount drops. */
            pending->result.release = NULL;
            pending->result.release_opaque = NULL;
            xgrid_pending_release(pending);
            return status;
        }
    }

    return entry->handler(opaque, command, result);
}

XGridCommandRegistry *xgrid_command_registry_create(void)
{
    XGridCommandRegistry *registry = g_malloc0(sizeof(*registry));

    xgrid_command_registry_init(registry);
    return registry;
}

void xgrid_command_registry_destroy(XGridCommandRegistry *registry)
{
    g_free(registry);
}

void xgrid_command_init(void)
{
    xgrid_command_registry_init(&g_default_registry);
}

bool xgrid_command_register(uint32_t id, const char *name, uint32_t min_args,
                            uint32_t max_args, XGridCommandHandler handler)
{
    return xgrid_command_registry_register(&g_default_registry, id, name,
                                           min_args, max_args, handler);
}

bool xgrid_command_register_on_thread(uint32_t id, const char *name,
                                      uint32_t min_args, uint32_t max_args,
                                      XGridCommandThread thread,
                                      XGridCommandHandler handler)
{
    return xgrid_command_registry_register_on_thread(
        &g_default_registry, id, name, min_args, max_args, thread, handler);
}

void xgrid_command_set_main_thread(void)
{
    XGridContext *context = xgrid_context_current();

    xgrid_command_registry_set_main_thread(
        context != NULL ? xgrid_context_commands(context) : &g_default_registry);
}

bool xgrid_command_on_main_thread(void)
{
    XGridContext *context = xgrid_context_current();

    return xgrid_command_registry_on_main_thread(
        context != NULL ? xgrid_context_commands(context) : &g_default_registry);
}

int xgrid_command_dispatch(void *opaque, const XGridCommand *command,
                           XGridCommandResult *result)
{
    return xgrid_command_registry_dispatch(&g_default_registry, opaque,
                                           command, result);
}

const char *xgrid_command_status_name(int status)
{
    switch (status) {
    case XGRID_STATUS_OK:
        return "ok";
    case XGRID_STATUS_BAD_VERSION:
        return "bad version";
    case XGRID_STATUS_UNKNOWN_COMMAND:
        return "unknown command";
    case XGRID_STATUS_BAD_ARGUMENT:
        return "bad argument";
    case XGRID_STATUS_NOT_RUNNING:
        return "not running";
    case XGRID_STATUS_BUSY:
        return "busy";
    case XGRID_STATUS_UNSUPPORTED:
        return "unsupported";
    default:
        return "unknown status";
    }
}
