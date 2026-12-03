/*
 * XGrid core command handlers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Handlers shared by every transport. They are registered once and call the
 * ABI operations; the dispatcher owns validation and the transports own their
 * framing.
 */

#include "qemu/osdep.h"

#include "../abi/xgrid-core.h"
#include "../abi/xgrid-core-internal.h"
#include "../media/xgrid-media.h"
#include "../settings/xgrid-settings.h"
#include "xgrid-command.h"
#include "xgrid-commands.h"

static int xgrid_cmd_pause(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_paused(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_step(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_frame_step();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_speed_get(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_get_speed();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_speed_set(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_speed(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_screenshot(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_request_screenshot();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_stop(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    xgrid_internal_request_stop();
    result->value = 0;
    return XGRID_STATUS_OK;
}

static XGridCoreStatsEx g_stats_snapshot;
static char *g_events_json;
static char *g_config_json;
static char *g_media_json;
static char g_media_error[512];
static char g_xmu_path[4096];

static int xgrid_cmd_snapshot_refresh(void *opaque,
                                            const XGridCommand *command,
                                            XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_snapshot_refresh();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_status(void *opaque,
                                           const XGridCommand *command,
                                           XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_snapshot_status();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_count(void *opaque,
                                          const XGridCommand *command,
                                          XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_snapshot_count();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_error(void *opaque,
                                          const XGridCommand *command,
                                          XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_snapshot_error();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_name(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    result->text = xgrid_internal_snapshot_name(command->args[0]);
    if (result->text == NULL) {
        result->value = -2;
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_save(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_snapshot_save(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_load(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_snapshot_load(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_delete(void *opaque,
                                           const XGridCommand *command,
                                           XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_snapshot_delete(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_disc_load(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_disc_load(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_disc_eject(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_disc_eject();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_disc_status(void *opaque,
                                       const XGridCommand *command,
                                       XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_disc_status();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_disc_error(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_disc_error();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_status(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_xmu_status();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_error(void *opaque, const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_xmu_error();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_attach(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_xmu_attach(command->args[0],
                                              command->args[1], command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_detach(void *opaque, const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_xmu_detach(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_attached(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_xmu_attached(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_xmu_path(void *opaque, const XGridCommand *command,
                                    XGridCommandResult *result)
{
    int length;

    (void)opaque;
    length = xgrid_internal_xmu_path(command->args[0], command->args[1],
                                 g_xmu_path, sizeof(g_xmu_path));
    if (length < 0) {
        result->value = -2;
    } else {
        result->text = g_xmu_path;
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_events(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    size_t length = 0;

    (void)opaque;
    g_free(g_events_json);
    g_events_json = xgrid_events_to_json(
        command->argc > 0 ? (uint32_t)command->args[0] : 0, &length);
    result->data = g_events_json;
    result->size = (uint32_t)length;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_stats(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;

    memset(&g_stats_snapshot, 0, sizeof(g_stats_snapshot));
    result->value = xgrid_internal_get_stats_ex(&g_stats_snapshot,
                                            sizeof(g_stats_snapshot));
    if (result->value == 0) {
        result->data = &g_stats_snapshot;
        result->size = MIN(g_stats_snapshot.struct_size,
                           (uint32_t)sizeof(g_stats_snapshot));
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_stats_subscribe(void *opaque,
                                     const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;

    result->value = xgrid_core_stats_subscribe(command->args[0]);
    return result->value == 0 ? XGRID_STATUS_OK : XGRID_STATUS_BAD_ARGUMENT;
}

static int xgrid_cmd_config_get(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    size_t length = 0;

    (void)opaque;
    (void)command;

    g_free(g_config_json);
    g_config_json = xgrid_setting_to_json(&length);
    result->value = 0;
    result->text = g_config_json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_config_set(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    XGridSettingKey key;
    int value;

    (void)opaque;

    if (command->text == NULL ||
        !xgrid_setting_parse(command->text, &key, &value) ||
        !xgrid_setting_set(key, value, XGRID_SETTING_COMMAND)) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    xgrid_setting_emit_one(key);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static bool xgrid_cmd_media_collect(void *opaque,
                                    const XGridMediaEntry *entry)
{
    GArray *entries = opaque;

    g_array_append_val(entries, *entry);
    return true;
}

static int xgrid_cmd_media_probe(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    XGridMediaInfo info;

    (void)opaque;

    g_free(g_media_json);
    g_media_json = NULL;
    g_media_error[0] = '\0';

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    if (!xgrid_media_probe_path(command->text, &info, g_media_error,
                                sizeof(g_media_error))) {
        g_media_json = xgrid_media_error_to_json(g_media_error, NULL);
        result->text = g_media_json;
        return XGRID_STATUS_OK;
    }

    g_media_json = xgrid_media_info_to_json(&info, NULL);
    result->text = g_media_json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_media_browse(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    XGridMediaListing listing;
    GArray *entries;

    (void)opaque;

    g_free(g_media_json);
    g_media_json = NULL;
    g_media_error[0] = '\0';

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    entries = g_array_new(FALSE, FALSE, sizeof(XGridMediaEntry));
    if (!xgrid_media_browse_path(command->text, command->args, command->argc,
                                 xgrid_cmd_media_collect, entries, &listing,
                                 g_media_error, sizeof(g_media_error))) {
        g_media_json = xgrid_media_error_to_json(g_media_error, NULL);
    } else {
        g_media_json = xgrid_media_listing_to_json(
            &listing, (const XGridMediaEntry *)entries->data, NULL);
    }
    g_array_free(entries, TRUE);
    result->text = g_media_json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_window_fullscreen(void *opaque,
                                       const XGridCommand *command,
                                       XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_fullscreen(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_config_reset(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    XGridSettingKey key;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        xgrid_setting_clear_source(XGRID_SETTING_COMMAND);
        xgrid_setting_emit_all();
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    if (!xgrid_setting_key_from_name(command->text, &key)) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    (void)xgrid_setting_clear(key, XGRID_SETTING_COMMAND);
    xgrid_setting_emit_one(key);
    result->value = 0;
    return XGRID_STATUS_OK;
}

void xgrid_commands_register(XGridCommandRegistry *registry)
{
    xgrid_command_registry_init(registry);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_PAUSE, "PAUSE", 1, 1,
                                 xgrid_cmd_pause);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_STEP, "STEP", 0, 0,
                                 xgrid_cmd_step);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SPEED_GET, "SPEED", 0, 0,
                                 xgrid_cmd_speed_get);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SPEED_SET, "SPEED", 1, 1,
                                 xgrid_cmd_speed_set);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SCREENSHOT, "SCREENSHOT", 0, 0,
                                 xgrid_cmd_screenshot);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_STOP, "STOP", 0, 0,
                                 xgrid_cmd_stop);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_REFRESH, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_refresh);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_STATUS, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_status);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_COUNT, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_count);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_ERROR, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_error);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_NAME, "SNAPSHOT", 1, 1,
                                 xgrid_cmd_snapshot_name);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_SAVE, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_save);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_LOAD, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_load);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_DELETE, "SNAPSHOT", 0, 0,
                                 xgrid_cmd_snapshot_delete);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_DISC_LOAD, "DISC", 0, 0,
                                 xgrid_cmd_disc_load);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_DISC_EJECT, "DISC", 0, 0,
                                 xgrid_cmd_disc_eject);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_DISC_STATUS, "DISC", 0, 0,
                                 xgrid_cmd_disc_status);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_DISC_ERROR, "DISC", 0, 0,
                                 xgrid_cmd_disc_error);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_STATUS, "XMU", 0, 0,
                                 xgrid_cmd_xmu_status);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_ERROR, "XMU", 0, 0,
                                 xgrid_cmd_xmu_error);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_ATTACH, "XMU", 2, 2,
                                 xgrid_cmd_xmu_attach);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_DETACH, "XMU", 2, 2,
                                 xgrid_cmd_xmu_detach);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_ATTACHED, "XMU", 2, 2,
                                 xgrid_cmd_xmu_attached);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_XMU_PATH, "XMU", 2, 2,
                                 xgrid_cmd_xmu_path);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_STATS, "STATS", 0, 0,
                                 xgrid_cmd_stats);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_STATS_SUBSCRIBE,
                                 "STATS_SUBSCRIBE", 1, 1,
                                 xgrid_cmd_stats_subscribe);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_EVENTS, "EVENTS", 0, 1,
                                 xgrid_cmd_events);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_CONFIG_GET, "CONFIG", 0, 0,
                                 xgrid_cmd_config_get);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_CONFIG_SET, "CONFIG", 0, 0,
                                 xgrid_cmd_config_set);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_CONFIG_RESET, "CONFIG", 0, 0,
                                 xgrid_cmd_config_reset);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_WINDOW_FULLSCREEN,
                                 "WINDOW", 1, 1,
                                 xgrid_cmd_window_fullscreen);
    (void)xgrid_command_registry_register_on_thread(registry,
                                 XGRID_CMD_MEDIA_PROBE, "MEDIA", 0, 0,
                                 XGRID_THREAD_MAIN, xgrid_cmd_media_probe);
    (void)xgrid_command_registry_register_on_thread(
        registry, XGRID_CMD_MEDIA_BROWSE, "MEDIA", 0,
        XGRID_MEDIA_MAX_BROWSE_DEPTH, XGRID_THREAD_MAIN,
        xgrid_cmd_media_browse);
}
