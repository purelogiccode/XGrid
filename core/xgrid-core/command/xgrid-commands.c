/*
 * XGrid core command handlers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Handlers shared by every transport. They are registered once and call the
 * core operations; the dispatcher owns validation and the transports own
 * their framing.
 */

#include "qemu/osdep.h"

#include "../abi/xgrid-core-internal.h"
#include "../diagnostics/xgrid-diagnostics.h"
#include "../events/xgrid-events.h"
#include "../media/xgrid-media-cache.h"
#include "../media/xgrid-media-worker.h"
#include "../media/xgrid-media.h"
#include "../memory/xgrid-memory.h"
#include "../record/xgrid-record-encoder.h"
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
    char *name;

    (void)opaque;
    name = xgrid_internal_snapshot_name(command->args[0]);
    result->text = name;
    if (name == NULL) {
        result->value = -2;
    } else {
        result->release = g_free;
        result->release_opaque = name;
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_snapshot_size(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    int64_t size;

    (void)opaque;
    size = xgrid_internal_snapshot_size(command->args[0]);
    if (size < 0) {
        result->value = -2;
    } else {
        result->value = size > INT_MAX ? INT_MAX : (int)size;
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
    char *path = g_malloc(4096);
    int length;

    (void)opaque;
    length = xgrid_internal_xmu_path(command->args[0], command->args[1], path,
                                     4096);
    if (length < 0) {
        g_free(path);
        result->value = -2;
    } else {
        result->text = path;
        result->release = g_free;
        result->release_opaque = path;
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_events(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    size_t length = 0;
    char *json;

    (void)opaque;
    json = xgrid_events_to_json(
        command->argc > 0 ? (uint32_t)command->args[0] : 0, &length);
    result->data = json;
    result->size = (uint32_t)length;
    result->release = g_free;
    result->release_opaque = json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_stats(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    XGridCoreStatsEx *snapshot = g_new0(XGridCoreStatsEx, 1);

    (void)opaque;
    (void)command;

    result->value = xgrid_internal_get_stats_ex(snapshot, sizeof(*snapshot));
    if (result->value == 0) {
        result->data = snapshot;
        result->size = MIN(snapshot->struct_size, (uint32_t)sizeof(*snapshot));
        result->release = g_free;
        result->release_opaque = snapshot;
    } else {
        g_free(snapshot);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_diagnostics(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    size_t length = 0;
    char *json;

    (void)opaque;
    (void)command;

    json = xgrid_diagnostics_to_json(&length);
    result->value = 0;
    result->text = json;
    result->release = g_free;
    result->release_opaque = json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_stats_subscribe(void *opaque,
                                     const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;

    result->value = xgrid_internal_stats_subscribe(command->args[0]);
    return result->value == 0 ? XGRID_STATUS_OK : XGRID_STATUS_BAD_ARGUMENT;
}

static int xgrid_cmd_config_get(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    size_t length = 0;
    char *json;

    (void)opaque;
    (void)command;

    json = xgrid_setting_to_json(&length);
    result->value = 0;
    result->text = json;
    result->release = g_free;
    result->release_opaque = json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_config_set(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    XGridSettingKey key;
    XGridStringSettingKey string_key;
    const char *text_value;
    int value;

    (void)opaque;

    if (command->text == NULL) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    if (xgrid_setting_parse(command->text, &key, &value)) {
        if (!xgrid_setting_set(key, value, XGRID_SETTING_COMMAND)) {
            result->value = -2;
            return XGRID_STATUS_OK;
        }
        xgrid_setting_emit_one(key);
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    if (xgrid_setting_parse_string(command->text, &string_key, &text_value) &&
        xgrid_setting_set_string(string_key, text_value,
                                 XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_string_one(string_key);
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    result->value = -2;
    return XGRID_STATUS_OK;
}

static bool xgrid_cmd_media_collect(void *opaque,
                                    const XGridMediaEntry *entry)
{
    GArray *entries = opaque;

    g_array_append_val(entries, *entry);
    return true;
}

static char *xgrid_cmd_media_worker_failure(XGridMediaWorkerStatus status,
                                            const char *operation)
{
    if (status == XGRID_MEDIA_WORKER_TIMEOUT) {
        return xgrid_media_error_to_json(
            operation != NULL ? operation : "the media request timed out",
            NULL);
    }

    return xgrid_media_error_to_json("the media worker is not available",
                                     NULL);
}

static int xgrid_cmd_media_probe(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    XGridMediaInfo info;
    XGridMediaWorkerStatus status = XGRID_MEDIA_WORKER_UNAVAILABLE;
    char error[512];
    char *json;
    char *cache_directory;
    bool ok = false;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    cache_directory = xgrid_media_cache_default_directory();
    if (cache_directory != NULL) {
        json = xgrid_media_cache_lookup(cache_directory, command->text);
        g_free(cache_directory);
        if (json != NULL) {
            result->text = json;
            result->release = g_free;
            result->release_opaque = json;
            return XGRID_STATUS_OK;
        }
    }

    json = xgrid_media_worker_probe(command->text,
                                    XGRID_MEDIA_WORKER_TIMEOUT_MS, &ok,
                                    &status);
    if (status == XGRID_MEDIA_WORKER_UNAVAILABLE) {
        if (!xgrid_media_probe_path(command->text, &info, error,
                                    sizeof(error))) {
            json = xgrid_media_error_to_json(error, NULL);
            ok = false;
        } else {
            json = xgrid_media_info_to_json(&info, NULL);
            ok = true;
        }
    } else if (status != XGRID_MEDIA_WORKER_OK || json == NULL) {
        json = xgrid_cmd_media_worker_failure(status,
                                              "the media probe timed out");
        ok = false;
    }

    if (ok) {
        cache_directory = xgrid_media_cache_default_directory();
        if (cache_directory != NULL) {
            (void)xgrid_media_cache_store(cache_directory, command->text, json);
            g_free(cache_directory);
        }
    }

    result->text = json;
    result->release = g_free;
    result->release_opaque = json;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_media_browse(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    XGridMediaListing listing;
    XGridMediaWorkerStatus status = XGRID_MEDIA_WORKER_UNAVAILABLE;
    GArray *entries;
    char error[512];
    char *json;
    bool ok = false;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    json = xgrid_media_worker_browse(
        command->text, command->args, command->argc,
        XGRID_MEDIA_WORKER_TIMEOUT_MS, &ok, &status);
    if (status == XGRID_MEDIA_WORKER_UNAVAILABLE) {
        entries = g_array_new(FALSE, FALSE, sizeof(XGridMediaEntry));
        if (!xgrid_media_browse_path(command->text, command->args,
                                     command->argc, xgrid_cmd_media_collect,
                                     entries, &listing, error,
                                     sizeof(error))) {
            json = xgrid_media_error_to_json(error, NULL);
        } else {
            json = xgrid_media_listing_to_json(
                &listing, (const XGridMediaEntry *)entries->data, NULL);
        }
        g_array_free(entries, TRUE);
    } else if (status != XGRID_MEDIA_WORKER_OK || json == NULL) {
        json = xgrid_cmd_media_worker_failure(status,
                                              "the media browse timed out");
    }

    result->text = json;
    result->release = g_free;
    result->release_opaque = json;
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

static int xgrid_cmd_window_exclusive(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_fullscreen_exclusive(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_config_reset(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    XGridSettingKey key;
    XGridStringSettingKey string_key;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        xgrid_setting_clear_source(XGRID_SETTING_COMMAND);
        xgrid_setting_emit_all();
        for (int i = 0; i < XGRID_STRING_SETTING__COUNT; i++) {
            xgrid_setting_emit_string_one((XGridStringSettingKey)i);
        }
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    if (xgrid_setting_key_from_name(command->text, &key)) {
        (void)xgrid_setting_clear(key, XGRID_SETTING_COMMAND);
        xgrid_setting_emit_one(key);
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    if (xgrid_string_setting_key_from_name(command->text, &string_key)) {
        (void)xgrid_setting_clear_string(string_key, XGRID_SETTING_COMMAND);
        xgrid_setting_emit_string_one(string_key);
        result->value = 0;
        return XGRID_STATUS_OK;
    }

    result->value = -2;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_start(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_record_start(
            command->text, command->args[0], command->args[1],
            command->argc >= 3 ? command->args[2] :
                                 XGRID_RECORD_ENCODER_AUTO);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_stop(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    xgrid_internal_record_stop();
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_status(void *opaque, const XGridCommand *command,
                                   XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_record_is_active();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_error(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_record_error();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_extension(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_record_extension();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_record_encoder(void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_record_encoder();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_record_start(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_input_record_start(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_record_stop(void *opaque,
                                       const XGridCommand *command,
                                       XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    xgrid_internal_input_record_stop();
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_record_state(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_input_record_state();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_play_start(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_input_play_start(command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_play_stop(void *opaque,
                                     const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    xgrid_internal_input_play_stop();
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_play_state(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_input_play_state();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_error(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->text = xgrid_internal_input_error();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_info(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    XGridCoreInputInfo *info = g_new0(XGridCoreInputInfo, 1);

    (void)opaque;
    (void)command;
    result->value = xgrid_internal_input_info(info);
    if (result->value == 0) {
        result->data = info;
        result->size = sizeof(*info);
        result->release = g_free;
        result->release_opaque = info;
    } else {
        g_free(info);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_play_until(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    uint64_t frame;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0' ||
        command->argc < 2) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }
    frame = ((uint64_t)(uint32_t)command->args[0] << 32) |
            (uint64_t)(uint32_t)command->args[1];
    result->value = xgrid_internal_input_play_until(command->text, frame);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_input_rerecord_start(void *opaque,
                                          const XGridCommand *command,
                                          XGridCommandResult *result)
{
    const char *text = command->text;
    const char *separator;
    char *old_path;
    char *new_path;
    uint64_t frame;

    (void)opaque;

    if (text == NULL || (separator = strchr(text, '\n')) == NULL ||
        command->argc < 2) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    old_path = g_strndup(text, (gsize)(separator - text));
    new_path = g_strdup(separator + 1);
    frame = ((uint64_t)(uint32_t)command->args[0] << 32) |
            (uint64_t)(uint32_t)command->args[1];
    result->value =
        xgrid_internal_input_rerecord_start(old_path, new_path, frame);
    g_free(old_path);
    g_free(new_path);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_memory_size(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = (int32_t)xgrid_internal_memory_size();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_memory_read(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    uint32_t address = (uint32_t)command->args[0];
    uint32_t size = (uint32_t)command->args[1];

    (void)opaque;

    if (size == 0 || size > XGRID_MEMORY_MAX_TRANSFER) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    uint8_t *buffer = g_malloc(size);
    result->value = xgrid_internal_memory_read(address, buffer, size);
    if (result->value == 0) {
        result->data = buffer;
        result->size = size;
        result->release = g_free;
        result->release_opaque = buffer;
    } else {
        g_free(buffer);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_memory_write(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    gsize length = 0;
    guchar *data;

    (void)opaque;

    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    data = g_base64_decode(command->text, &length);
    if (data == NULL || length == 0 ||
        length > XGRID_MEMORY_MAX_TRANSFER) {
        g_free(data);
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    result->value = xgrid_internal_memory_write((uint32_t)command->args[0], data,
                                            (uint32_t)length);
    g_free(data);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_memory_hash(void *opaque, const XGridCommand *command,
                                 XGridCommandResult *result)
{
    uint32_t address = (uint32_t)command->args[0];
    uint32_t size = (uint32_t)command->args[1];
    uint32_t *hash = g_new(uint32_t, 1);

    (void)opaque;

    result->value = xgrid_internal_memory_hash(address, size, hash);
    if (result->value == 0) {
        result->data = hash;
        result->size = sizeof(*hash);
        result->release = g_free;
        result->release_opaque = hash;
    } else {
        g_free(hash);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_frame_hash(void *opaque, const XGridCommand *command,
                                XGridCommandResult *result)
{
    XGridCoreFrameHash *frame = g_new0(XGridCoreFrameHash, 1);

    (void)opaque;
    (void)command;
    result->value = xgrid_internal_frame_hash(frame);
    if (result->value == 0) {
        result->data = frame;
        result->size = sizeof(*frame);
        result->release = g_free;
        result->release_opaque = frame;
    } else {
        g_free(frame);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_cheat_clear(void *opaque,
                                 const XGridCommand *command,
                                 XGridCommandResult *result)
{
    (void)opaque;
    (void)command;
    result->value = xgrid_internal_cheat_clear();
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_cheat_add(void *opaque,
                               const XGridCommand *command,
                               XGridCommandResult *result)
{
    (void)opaque;
    if (command->text == NULL || command->text[0] == '\0') {
        result->value = -2;
    } else {
        result->value = xgrid_internal_cheat_add(
            command->args[0], command->args[1], command->text);
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_cheat_line(void *opaque,
                                const XGridCommand *command,
                                XGridCommandResult *result)
{
    char error[256] = "";

    (void)opaque;
    if (command->text == NULL) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }
    (void)xgrid_internal_cheat_line(command->args[0], command->text, error,
                                    sizeof(error));
    result->text = g_strdup(error);
    result->release = g_free;
    result->release_opaque = (void *)result->text;
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_cheat_set(void *opaque,
                               const XGridCommand *command,
                               XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_cheat_set(command->args[0],
                                             command->args[1]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_filter(void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_present_filter(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_fps_limit(void *opaque,
                                       const XGridCommand *command,
                                       XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_fps_limit(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_fps_overlay(void *opaque,
                                         const XGridCommand *command,
                                         XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_fps_overlay(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_diagnostic_overlay(
    void *opaque, const XGridCommand *command, XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_diagnostic_overlay(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_input_overlay(
    void *opaque, const XGridCommand *command, XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_input_overlay(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_stats_overlay(
    void *opaque, const XGridCommand *command, XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_stats_overlay(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_frame_skip(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_frame_skip(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_aspect(void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_present_aspect(command->args[0],
                                                  command->args[1]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_audio(void *opaque, const XGridCommand *command,
                           XGridCommandResult *result)
{
    char name[64];
    char *text = NULL;

    (void)opaque;

    if (command->argc < 1) {
        result->value = -2;
        return XGRID_STATUS_OK;
    }

    result->value = xgrid_internal_audio_command(command->args[0],
                                                 command->text, name,
                                                 sizeof(name));
    if (command->args[0] == 0 && result->value == 0) {
        text = g_strdup(name);
        result->text = text;
        result->release = g_free;
        result->release_opaque = text;
    }
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_color(void *opaque, const XGridCommand *command,
                                   XGridCommandResult *result)
{
    (void)opaque;
    result->value =
        xgrid_internal_set_color_adjust(command->args[0], command->args[1],
                                        command->args[2], command->args[3]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_geometry(void *opaque,
                                      const XGridCommand *command,
                                      XGridCommandResult *result)
{
    (void)opaque;
    result->value =
        xgrid_internal_set_geometry(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_crop(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_crop(
        command->args[0], command->args[1], command->args[2],
        command->args[3]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_anisotropy(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_anisotropy(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_fxaa(void *opaque, const XGridCommand *command,
                                  XGridCommandResult *result)
{
    (void)opaque;
    xgrid_internal_set_fxaa(command->args[0]);
    result->value = 0;
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_downsample(void *opaque,
                                        const XGridCommand *command,
                                        XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_downsample(command->args[0]);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_preset(void *opaque,
                                    const XGridCommand *command,
                                    XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_present_preset(command->text);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_preset_params(void *opaque,
                                           const XGridCommand *command,
                                           XGridCommandResult *result)
{
    (void)opaque;
    result->value = xgrid_internal_set_present_preset_params(command->text);
    return XGRID_STATUS_OK;
}

static int xgrid_cmd_present_overlay(void *opaque,
                                     const XGridCommand *command,
                                     XGridCommandResult *result)
{
    (void)opaque;
    result->value =
        xgrid_internal_set_overlay_option(command->args[0], command->args[1]);
    return XGRID_STATUS_OK;
}

void xgrid_commands_register_media(XGridCommandRegistry *registry)
{
    xgrid_command_registry_init(registry);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEDIA_PROBE,
                                 "MEDIA", 0, 0, xgrid_cmd_media_probe);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEDIA_BROWSE,
                                 "MEDIA", 0, XGRID_MEDIA_MAX_BROWSE_DEPTH,
                                 xgrid_cmd_media_browse);
}

void xgrid_commands_register(XGridCommandRegistry *registry)
{
    xgrid_commands_register_media(registry);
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
    (void)xgrid_command_registry_register(registry, XGRID_CMD_SNAPSHOT_SIZE, "SNAPSHOT", 1, 1,
                                 xgrid_cmd_snapshot_size);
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
    (void)xgrid_command_registry_register(registry, XGRID_CMD_DIAGNOSTICS,
                                 "DIAGNOSTICS", 0, 0,
                                 xgrid_cmd_diagnostics);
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
    (void)xgrid_command_registry_register(registry, XGRID_CMD_WINDOW_EXCLUSIVE,
                                 "WINDOW", 1, 1,
                                 xgrid_cmd_window_exclusive);

    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_START,
                                          "RECORD", 2, 3,
                                          xgrid_cmd_record_start);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_STOP,
                                          "RECORD", 0, 0,
                                          xgrid_cmd_record_stop);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_STATUS,
                                          "RECORD", 0, 0,
                                          xgrid_cmd_record_status);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_ERROR,
                                          "RECORD", 0, 0,
                                          xgrid_cmd_record_error);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_EXTENSION,
                                          "RECORD", 0, 0,
                                          xgrid_cmd_record_extension);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_RECORD_ENCODER,
                                          "RECORD", 0, 0,
                                          xgrid_cmd_record_encoder);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_RECORD_START, "INPUT",
                                          0, 0,
                                          xgrid_cmd_input_record_start);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_RECORD_STOP, "INPUT",
                                          0, 0,
                                          xgrid_cmd_input_record_stop);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_RECORD_STATE,
                                          "INPUT", 0, 0,
                                          xgrid_cmd_input_record_state);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_PLAY_START, "INPUT",
                                          0, 0,
                                          xgrid_cmd_input_play_start);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_PLAY_STOP, "INPUT",
                                          0, 0,
                                          xgrid_cmd_input_play_stop);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_PLAY_STATE, "INPUT",
                                          0, 0,
                                          xgrid_cmd_input_play_state);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_INPUT_ERROR,
                                          "INPUT", 0, 0,
                                          xgrid_cmd_input_error);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_INPUT_INFO,
                                          "INPUT", 0, 0,
                                          xgrid_cmd_input_info);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_RERECORD_START,
                                          "INPUT", 2, 2,
                                          xgrid_cmd_input_rerecord_start);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_INPUT_PLAY_UNTIL,
                                          "INPUT", 2, 2,
                                          xgrid_cmd_input_play_until);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEMORY_SIZE,
                                          "MEMORY", 0, 0,
                                          xgrid_cmd_memory_size);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEMORY_READ,
                                          "MEMORY", 2, 2,
                                          xgrid_cmd_memory_read);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEMORY_WRITE,
                                          "MEMORY", 1, 1,
                                          xgrid_cmd_memory_write);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_MEMORY_HASH,
                                          "MEMORY", 2, 2,
                                          xgrid_cmd_memory_hash);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_FRAME_HASH,
                                          "FRAME", 0, 0,
                                          xgrid_cmd_frame_hash);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_PRESENT_FILTER,
                                          "DISPLAY", 1, 1,
                                          xgrid_cmd_present_filter);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_FPS_LIMIT,
                                          "DISPLAY", 1, 1,
                                          xgrid_cmd_present_fps_limit);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_FPS_OVERLAY,
                                          "DISPLAY", 1, 1,
                                          xgrid_cmd_present_fps_overlay);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY, "DISPLAY", 1, 1,
        xgrid_cmd_present_diagnostic_overlay);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_INPUT_OVERLAY, "DISPLAY", 1, 1,
        xgrid_cmd_present_input_overlay);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_STATS_OVERLAY, "DISPLAY", 1, 1,
        xgrid_cmd_present_stats_overlay);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_FRAME_SKIP,
                                          "DISPLAY", 1, 1,
                                          xgrid_cmd_present_frame_skip);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_PRESENT_COLOR,
                                          "DISPLAY", 4, 4,
                                          xgrid_cmd_present_color);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_GEOMETRY,
                                          "DISPLAY", 2, 2,
                                          xgrid_cmd_present_geometry);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_ASPECT,
                                          "DISPLAY", 2, 2,
                                          xgrid_cmd_present_aspect);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_PRESENT_CROP,
                                          "DISPLAY", 4, 4,
                                          xgrid_cmd_present_crop);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_ANISOTROPY, "DISPLAY", 1, 1,
        xgrid_cmd_present_anisotropy);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_PRESENT_FXAA,
                                          "DISPLAY", 1, 1,
                                          xgrid_cmd_present_fxaa);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_DOWNSAMPLE, "DISPLAY", 1, 1,
        xgrid_cmd_present_downsample);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_PRESET, "DISPLAY", 0, 0,
        xgrid_cmd_present_preset);
    (void)xgrid_command_registry_register(
        registry, XGRID_CMD_PRESENT_PRESET_PARAMS, "DISPLAY", 0, 0,
        xgrid_cmd_present_preset_params);
    (void)xgrid_command_registry_register(registry,
                                          XGRID_CMD_PRESENT_OVERLAY,
                                          "DISPLAY", 2, 2,
                                          xgrid_cmd_present_overlay);
    (void)xgrid_command_registry_register(registry, XGRID_CMD_AUDIO, "AUDIO",
                                          1, 1, xgrid_cmd_audio);
    (void)xgrid_command_registry_register_on_thread(
        registry, XGRID_CMD_CHEAT_CLEAR, "CHEAT", 0, 0, XGRID_THREAD_MAIN,
        xgrid_cmd_cheat_clear);
    (void)xgrid_command_registry_register_on_thread(
        registry, XGRID_CMD_CHEAT_ADD, "CHEAT", 2, 2, XGRID_THREAD_MAIN,
        xgrid_cmd_cheat_add);
    (void)xgrid_command_registry_register_on_thread(
        registry, XGRID_CMD_CHEAT_LINE, "CHEAT", 1, 1, XGRID_THREAD_MAIN,
        xgrid_cmd_cheat_line);
    (void)xgrid_command_registry_register_on_thread(
        registry, XGRID_CMD_CHEAT_SET, "CHEAT", 2, 2, XGRID_THREAD_MAIN,
        xgrid_cmd_cheat_set);
}
