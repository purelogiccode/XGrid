/*
 * XGrid memory-unit (XMU) manager.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "ui/xemu-input.h"
#include "xgrid-xmu.h"

static QemuMutex g_xmu_lock;
static gsize g_xmu_lock_once;

/* Guarded by g_xmu_lock. */
static bool g_attached[XGRID_XMU_PLAYERS][XGRID_XMU_SLOTS];
static char g_paths[XGRID_XMU_PLAYERS][XGRID_XMU_SLOTS][XGRID_XMU_PATH_MAX];

static void xgrid_xmu_lock(void)
{
    if (g_once_init_enter(&g_xmu_lock_once)) {
        qemu_mutex_init(&g_xmu_lock);
        g_once_init_leave(&g_xmu_lock_once, 1);
    }
    qemu_mutex_lock(&g_xmu_lock);
}

static void xgrid_xmu_unlock(void)
{
    qemu_mutex_unlock(&g_xmu_lock);
}

static bool xgrid_xmu_slot_valid(int player, int slot)
{
    return player >= 0 && player < XGRID_XMU_PLAYERS &&
           slot >= 0 && slot < XGRID_XMU_SLOTS;
}

static void xgrid_xmu_set_error(char *error, size_t error_size,
                                const char *message)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", message);
    }
}

void xgrid_xmu_note_attached(int player, int slot, const char *path)
{
    if (!xgrid_xmu_slot_valid(player, slot)) {
        return;
    }

    xgrid_xmu_lock();
    g_attached[player][slot] = path != NULL && path[0] != '\0';
    snprintf(g_paths[player][slot], sizeof(g_paths[player][slot]), "%s",
             g_attached[player][slot] ? path : "");
    xgrid_xmu_unlock();
}

void xgrid_xmu_note_detached(int player, int slot)
{
    if (!xgrid_xmu_slot_valid(player, slot)) {
        return;
    }

    xgrid_xmu_lock();
    g_attached[player][slot] = false;
    g_paths[player][slot][0] = '\0';
    xgrid_xmu_unlock();
}

bool xgrid_xmu_query_attached(int player, int slot)
{
    bool attached;

    if (!xgrid_xmu_slot_valid(player, slot)) {
        return false;
    }

    xgrid_xmu_lock();
    attached = g_attached[player][slot];
    xgrid_xmu_unlock();
    return attached;
}

int xgrid_xmu_query_path(int player, int slot, char *buffer, size_t size)
{
    size_t length;

    if (!xgrid_xmu_slot_valid(player, slot) || buffer == NULL || size == 0) {
        return -1;
    }

    xgrid_xmu_lock();
    length = strlen(g_paths[player][slot]);
    if (length >= size) {
        length = size - 1;
    }
    memcpy(buffer, g_paths[player][slot], length);
    buffer[length] = '\0';
    xgrid_xmu_unlock();

    return (int)length;
}

void xgrid_xmu_reset(void)
{
    xgrid_xmu_lock();
    memset(g_attached, 0, sizeof(g_attached));
    memset(g_paths, 0, sizeof(g_paths));
    xgrid_xmu_unlock();
}

static int xgrid_xmu_find_path_owner(const char *path)
{
    int player;
    int slot;

    for (player = 0; player < XGRID_XMU_PLAYERS; player++) {
        for (slot = 0; slot < XGRID_XMU_SLOTS; slot++) {
            if (g_attached[player][slot] &&
                strcmp(g_paths[player][slot], path) == 0) {
                return player * XGRID_XMU_SLOTS + slot;
            }
        }
    }

    return -1;
}

bool xgrid_xmu_attach(int player, int slot, const char *path, char *error,
                      size_t error_size)
{
    ControllerState *controller;
    char current[XGRID_XMU_PATH_MAX];
    bool slot_attached;
    int owner;

    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }

    if (!xgrid_xmu_slot_valid(player, slot)) {
        xgrid_xmu_set_error(error, error_size, "Invalid memory-card slot.");
        return false;
    }

    if (path == NULL || path[0] == '\0') {
        xgrid_xmu_set_error(error, error_size, "No memory-card image was chosen.");
        return false;
    }

    if (qemu_access(path, R_OK | W_OK) != 0) {
        xgrid_xmu_set_error(
            error, error_size,
            "The memory-card image is missing or not writable.");
        return false;
    }

    controller = xemu_input_get_bound(player);
    if (controller == NULL) {
        xgrid_xmu_set_error(
            error, error_size,
            "No controller is bound to that player. Connect a pad first.");
        return false;
    }

    xgrid_xmu_lock();
    slot_attached = g_attached[player][slot];
    snprintf(current, sizeof(current), "%s",
             slot_attached ? g_paths[player][slot] : "");
    owner = xgrid_xmu_find_path_owner(path);
    xgrid_xmu_unlock();

    if (slot_attached) {
        if (strcmp(current, path) == 0) {
            /* Already mounted; re-binding would race the old file handle. */
            return true;
        }
        xgrid_xmu_set_error(
            error, error_size,
            "Eject the current memory card before attaching another one.");
        return false;
    }

    if (owner >= 0) {
        int owner_player = owner / XGRID_XMU_SLOTS;
        int owner_slot = owner % XGRID_XMU_SLOTS;
        char message[160];

        snprintf(message, sizeof(message),
                 "That memory card is already attached to Player %d slot %c.",
                 owner_player + 1, 'A' + owner_slot);
        xgrid_xmu_set_error(error, error_size, message);
        return false;
    }

    if (controller->peripheral_types[slot] != PERIPHERAL_XMU) {
        if (controller->peripheral_types[slot] == PERIPHERAL_XBLC) {
            xemu_input_unbind_xblc(player, slot);
        }
        if (controller->peripherals[slot] != NULL) {
            g_free(controller->peripherals[slot]);
            controller->peripherals[slot] = NULL;
        }
        controller->peripheral_types[slot] = PERIPHERAL_XMU;
    }

    if (controller->peripherals[slot] == NULL) {
        controller->peripherals[slot] = g_malloc0(sizeof(XmuState));
    }

    if (!xemu_input_bind_xmu(player, slot, path, false)) {
        xgrid_xmu_set_error(
            error, error_size,
            "The memory card could not be attached. It may be in use or the image could not be opened.");
        return false;
    }

    return true;
}

bool xgrid_xmu_detach(int player, int slot, char *error, size_t error_size)
{
    ControllerState *controller;

    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }

    if (!xgrid_xmu_slot_valid(player, slot)) {
        xgrid_xmu_set_error(error, error_size, "Invalid memory-card slot.");
        return false;
    }

    controller = xemu_input_get_bound(player);
    if (controller == NULL) {
        xgrid_xmu_note_detached(player, slot);
        return true;
    }

    xemu_input_unbind_xmu(player, slot);
    xgrid_xmu_note_detached(player, slot);

    if (controller->peripheral_types[slot] == PERIPHERAL_XMU) {
        g_free(controller->peripherals[slot]);
        controller->peripherals[slot] = NULL;
        controller->peripheral_types[slot] = PERIPHERAL_NONE;
        xemu_save_peripheral_settings(player, slot, PERIPHERAL_NONE, NULL);
    }

    return true;
}
