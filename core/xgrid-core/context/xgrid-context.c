/*
 * XGrid core context.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include "../command/xgrid-command.h"
#include "../display/xgrid-display.h"
#include "../events/xgrid-events.h"
#include "../input/xgrid-input-state.h"
#include "../settings/xgrid-settings.h"
#include "xgrid-context.h"

#include <string.h>

struct XGridContext {
    uint32_t version;
    bool machine_claimed;
    bool machine_running;
    char error[256];

    /*
     * Subsystems attach here as they are moved out of process globals.
     * Settings, display, input, machine, configuration, commands, events and
     * the default host audio backend are context-owned; the QEMU audio driver
     * registry remains in the audio module.
     */
    XGridSettings *settings;
    void *config;
    void *machine;
    XGridDisplay *display;
    XGridInput *input;
    void *audio;
    XGridCommandRegistry *commands;
    XGridEventRing *events;
    void *private_state;
    XGridContextPrivateDestructor private_destroy;
};

static QemuMutex g_context_lock;
static gsize g_context_lock_once;
static XGridContext *g_current;
static bool g_machine_claimed;

static void xgrid_context_init(void)
{
    if (g_once_init_enter(&g_context_lock_once)) {
        qemu_mutex_init(&g_context_lock);
        g_once_init_leave(&g_context_lock_once, 1);
    }
}

static void set_error(char *error, size_t size, const char *message)
{
    if (error != NULL && size > 0) {
        snprintf(error, size, "%s", message != NULL ? message : "");
    }
}

XGridContext *xgrid_context_create(char *error, size_t size)
{
    XGridContext *context;

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    if (g_current != NULL) {
        qemu_mutex_unlock(&g_context_lock);
        set_error(error, size, "a core context already exists in this process");
        return NULL;
    }

    context = g_malloc0(sizeof(*context));
    context->version = XGRID_CONTEXT_VERSION;
    context->commands = xgrid_command_registry_create();
    context->events = xgrid_event_ring_create();
    context->settings = xgrid_settings_create();
    context->display = xgrid_display_create();
    context->input = xgrid_input_create();
    xgrid_event_select_ring(context->events);
    xgrid_settings_select(context->settings);
    g_current = context;
    qemu_mutex_unlock(&g_context_lock);
    set_error(error, size, "");
    return context;
}

XGridContext *xgrid_context_ensure(char *error, size_t size)
{
    XGridContext *context = xgrid_context_current();

    return context != NULL ? context : xgrid_context_create(error, size);
}

void xgrid_context_destroy(XGridContext *context)
{
    if (context == NULL) {
        return;
    }

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    if (g_current == context) {
        g_current = NULL;
        xgrid_event_select_ring(NULL);
        xgrid_settings_select(NULL);
    }
    qemu_mutex_unlock(&g_context_lock);

    xgrid_command_registry_destroy(context->commands);
    xgrid_event_ring_destroy(context->events);
    xgrid_settings_destroy(context->settings);
    xgrid_display_destroy(context->display);
    xgrid_input_destroy(context->input);
    if (context->private_destroy != NULL) {
        context->private_destroy(context->private_state);
    }
    g_free(context);
}

XGridContext *xgrid_context_current(void)
{
    XGridContext *context;

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    context = g_current;
    qemu_mutex_unlock(&g_context_lock);
    return context;
}

bool xgrid_context_claim_machine(XGridContext *context, char *error,
                                 size_t size)
{
    bool claimed = true;

    if (context == NULL) {
        set_error(error, size, "no core context");
        return false;
    }

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    if (g_machine_claimed) {
        claimed = false;
    } else {
        g_machine_claimed = true;
        context->machine_claimed = true;
    }
    if (!claimed) {
        snprintf(context->error, sizeof(context->error), "%s",
                 "a machine already ran in this process");
    }
    qemu_mutex_unlock(&g_context_lock);

    if (!claimed) {
        set_error(error, size, "a machine already ran in this process");
        return false;
    }

    set_error(error, size, "");
    return true;
}

void xgrid_context_set_machine(XGridContext *context, void *machine)
{
    if (context != NULL) {
        context->machine = machine;
    }
}

void *xgrid_context_machine(XGridContext *context)
{
    return context != NULL ? context->machine : NULL;
}

void *xgrid_context_machine_current(void)
{
    return xgrid_context_machine(xgrid_context_current());
}

void xgrid_context_set_config(XGridContext *context, void *config)
{
    if (context != NULL) {
        context->config = config;
    }
}

void *xgrid_context_config(XGridContext *context)
{
    return context != NULL ? context->config : NULL;
}

void xgrid_context_set_machine_running(XGridContext *context, bool running)
{
    if (context == NULL) {
        return;
    }

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    context->machine_running = running;
    qemu_mutex_unlock(&g_context_lock);
}

bool xgrid_context_machine_running(const XGridContext *context)
{
    bool running;

    if (context == NULL) {
        return false;
    }

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    running = context->machine_running;
    qemu_mutex_unlock(&g_context_lock);
    return running;
}

bool xgrid_context_machine_claimed(const XGridContext *context)
{
    bool claimed;

    if (context == NULL) {
        return false;
    }

    xgrid_context_init();
    qemu_mutex_lock(&g_context_lock);
    claimed = context->machine_claimed;
    qemu_mutex_unlock(&g_context_lock);
    return claimed;
}

const char *xgrid_context_error(const XGridContext *context)
{
    if (context == NULL) {
        return "";
    }

    return context->error;
}

XGridCommandRegistry *xgrid_context_commands(XGridContext *context)
{
    return context != NULL ? context->commands : NULL;
}

XGridEventRing *xgrid_context_events(XGridContext *context)
{
    return context != NULL ? context->events : NULL;
}

XGridSettings *xgrid_context_settings(XGridContext *context)
{
    return context != NULL ? context->settings : NULL;
}

XGridDisplay *xgrid_context_display(XGridContext *context)
{
    return context != NULL ? context->display : NULL;
}

XGridInput *xgrid_context_input(XGridContext *context)
{
    return context != NULL ? context->input : NULL;
}

void xgrid_context_set_private(XGridContext *context, void *state,
                               XGridContextPrivateDestructor destroy)
{
    if (context == NULL) {
        return;
    }

    context->private_state = state;
    context->private_destroy = destroy;
}

void *xgrid_context_private(XGridContext *context)
{
    return context != NULL ? context->private_state : NULL;
}

void xgrid_context_set_host_audio(XGridContext *context, void *backend)
{
    if (context != NULL) {
        context->audio = backend;
    }
}

void *xgrid_context_host_audio(XGridContext *context)
{
    return context != NULL ? context->audio : NULL;
}

void *xgrid_context_host_audio_current(void)
{
    return xgrid_context_host_audio(xgrid_context_current());
}
