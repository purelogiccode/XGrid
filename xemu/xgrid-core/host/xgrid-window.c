/*
 * XGrid native window handle.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include "xgrid-window.h"

#include <string.h>

static QemuMutex g_window_lock;
static gsize g_window_lock_once;
static XGridWindow g_window;

static void xgrid_window_init(void)
{
    if (g_once_init_enter(&g_window_lock_once)) {
        qemu_mutex_init(&g_window_lock);
        g_once_init_leave(&g_window_lock_once, 1);
    }
}

void xgrid_window_set_native(uint32_t kind, void *display, uintptr_t handle)
{
    xgrid_window_init();
    qemu_mutex_lock(&g_window_lock);
    g_window.kind = kind;
    g_window.reserved = 0;
    g_window.display = display;
    g_window.handle = handle;
    qemu_mutex_unlock(&g_window_lock);
}

bool xgrid_window_get_native(XGridWindow *window)
{
    bool available;

    if (window == NULL) {
        return false;
    }

    xgrid_window_init();
    qemu_mutex_lock(&g_window_lock);
    *window = g_window;
    available = g_window.kind != XGRID_WINDOW_NONE &&
                g_window.handle != 0;
    qemu_mutex_unlock(&g_window_lock);
    return available;
}

void xgrid_window_clear_native(void)
{
    xgrid_window_init();
    qemu_mutex_lock(&g_window_lock);
    memset(&g_window, 0, sizeof(g_window));
    qemu_mutex_unlock(&g_window_lock);
}
