/*
 * XGrid core command dispatcher.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See command/xgrid-command.h. The table is small and static: the core has a
 * fixed command surface, so a dynamic allocation here would only add failure
 * paths to the one path every host operation goes through.
 */

#include "qemu/osdep.h"
#include "qemu/main-loop.h"
#include "qemu/thread.h"
#include "block/aio.h"

#include "xgrid-command.h"

#include <string.h>

#define XGRID_COMMAND_MAX (64u)

typedef struct XGridCommandEntry {
    const char *name;
    uint32_t min_args;
    uint32_t max_args;
    XGridCommandThread thread;
    XGridCommandHandler handler;
} XGridCommandEntry;

static XGridCommandEntry g_commands[XGRID_COMMAND_MAX];
static bool g_initialized;
static QemuThread g_main_thread;
static bool g_main_thread_set;

typedef struct XGridPendingCommand {
    QemuEvent done;
    XGridCommandHandler handler;
    void *opaque;
    const XGridCommand *command;
    XGridCommandResult *result;
    int status;
} XGridPendingCommand;

void xgrid_command_set_main_thread(void)
{
    qemu_thread_get_self(&g_main_thread);
    g_main_thread_set = true;
}

bool xgrid_command_on_main_thread(void)
{
    return g_main_thread_set && qemu_thread_is_self(&g_main_thread);
}

static void xgrid_run_pending(void *opaque)
{
    XGridPendingCommand *pending = opaque;

    pending->status = pending->handler(pending->opaque, pending->command,
                                       pending->result);
    qemu_event_set(&pending->done);
}

static int xgrid_command_ping(void *opaque, const XGridCommand *command,
                              XGridCommandResult *result)
{
    (void)opaque;
    (void)command;

    result->value = (int32_t)XGRID_PROTOCOL_VERSION;
    return XGRID_STATUS_OK;
}

void xgrid_command_init(void)
{
    if (g_initialized) {
        return;
    }
    g_initialized = true;

    (void)xgrid_command_register(XGRID_CMD_PING, "PING", 0, 0,
                                 xgrid_command_ping);
}

bool xgrid_command_register(uint32_t id, const char *name, uint32_t min_args,
                            uint32_t max_args, XGridCommandHandler handler)
{
    return xgrid_command_register_on_thread(id, name, min_args, max_args,
                                            XGRID_THREAD_CALLER, handler);
}

bool xgrid_command_register_on_thread(uint32_t id, const char *name,
                                      uint32_t min_args, uint32_t max_args,
                                      XGridCommandThread thread,
                                      XGridCommandHandler handler)
{
    if (id >= XGRID_CMD__COUNT || id >= XGRID_COMMAND_MAX ||
        name == NULL || name[0] == '\0' || handler == NULL ||
        min_args > max_args || max_args > XGRID_COMMAND_MAX_ARGS) {
        return false;
    }

    if (g_commands[id].handler != NULL) {
        return false;
    }

    g_commands[id].name = name;
    g_commands[id].min_args = min_args;
    g_commands[id].max_args = max_args;
    g_commands[id].thread = thread;
    g_commands[id].handler = handler;
    return true;
}

int xgrid_command_dispatch(void *opaque, const XGridCommand *command,
                           XGridCommandResult *result)
{
    const XGridCommandEntry *entry;

    if (command == NULL || result == NULL) {
        return XGRID_STATUS_BAD_ARGUMENT;
    }

    memset(result, 0, sizeof(*result));

    if (command->version != XGRID_PROTOCOL_VERSION) {
        return XGRID_STATUS_BAD_VERSION;
    }

    if (command->id >= XGRID_CMD__COUNT || command->id >= XGRID_COMMAND_MAX) {
        return XGRID_STATUS_UNKNOWN_COMMAND;
    }

    entry = &g_commands[command->id];
    if (entry->handler == NULL) {
        return XGRID_STATUS_UNKNOWN_COMMAND;
    }

    if (command->argc < entry->min_args || command->argc > entry->max_args) {
        return XGRID_STATUS_BAD_ARGUMENT;
    }

    if (entry->thread == XGRID_THREAD_MAIN &&
        !xgrid_command_on_main_thread() && qemu_get_aio_context() != NULL) {
        XGridPendingCommand pending = {
            .handler = entry->handler,
            .opaque = opaque,
            .command = command,
            .result = result,
        };

        qemu_event_init(&pending.done, false);
        aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_run_pending,
                                &pending);
        qemu_event_wait(&pending.done);
        qemu_event_destroy(&pending.done);
        return pending.status;
    }

    return entry->handler(opaque, command, result);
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
