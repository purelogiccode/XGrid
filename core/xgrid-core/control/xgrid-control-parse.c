/*
 * XGrid control-line parser.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * This file validates one line of the shell protocol and maps it to a command
 * id. It never touches a socket or the command registry, which keeps the
 * hostile-input surface testable on its own.
 */

#include "qemu/osdep.h"

#include <glib.h>

#include "../display/xgrid-display.h"
#include "../media/xgrid-media.h"
#include "../memory/xgrid-memory.h"
#include "../protocol/xgrid-protocol.h"
#include "../record/xgrid-record.h"
#include "xgrid-control-parse.h"

#define CONTROL_TOKEN_MAX 7

static char *control_decode_arg(const char *text)
{
    gsize length = 0;
    guchar *raw;
    char *decoded;

    if (text == NULL || text[0] == '\0') {
        return NULL;
    }

    raw = g_base64_decode(text, &length);
    if (raw == NULL) {
        return NULL;
    }

    decoded = g_strndup((const char *)raw, length);
    g_free(raw);
    return decoded;
}

static bool control_parse_u32(const char *text, uint32_t maximum,
                              uint32_t *value)
{
    char *end = NULL;
    guint64 parsed;

    if (text == NULL || text[0] == '\0') {
        return false;
    }

    parsed = g_ascii_strtoull(text, &end, 10);
    if (end == text || *end != '\0' || parsed > maximum) {
        return false;
    }

    *value = (uint32_t)parsed;
    return true;
}

static bool control_parse_i32(const char *text, int32_t minimum,
                              int32_t maximum, int32_t *value)
{
    char *end = NULL;
    gint64 parsed;

    if (text == NULL || text[0] == '\0') {
        return false;
    }

    parsed = g_ascii_strtoll(text, &end, 10);
    if (end == text || *end != '\0' || parsed < minimum || parsed > maximum) {
        return false;
    }

    *value = (int32_t)parsed;
    return true;
}

static char *control_decode_path(const char *text)
{
    char *path = control_decode_arg(text);

    if (path == NULL || path[0] == '\0') {
        g_free(path);
        return NULL;
    }

    return path;
}

static bool control_parse_simple(XGridControlRequest *request, uint32_t id,
                                 XGridControlResultKind kind)
{
    request->id = id;
    request->argc = 0;
    request->result = kind;
    return true;
}

static bool control_parse_xmu_slot(const char *text, int *player, int *slot,
                                   const char **rest)
{
    char *end = NULL;
    long player_value;
    long slot_value;

    if (text == NULL) {
        return false;
    }

    player_value = g_ascii_strtoll(text, &end, 10);
    if (end == text || *end != ':' || player_value < 0 ||
        player_value > G_MAXINT) {
        return false;
    }

    text = end + 1;
    slot_value = g_ascii_strtoll(text, &end, 10);
    if (end == text || slot_value < 0 || slot_value > G_MAXINT) {
        return false;
    }

    if (rest != NULL) {
        if (*end != ':') {
            return false;
        }
        *rest = end + 1;
    } else if (*end != '\0') {
        return false;
    }

    *player = (int)player_value;
    *slot = (int)slot_value;
    return true;
}

static bool control_parse_snapshot(char **parts, int count,
                                   XGridControlRequest *request)
{
    const char *action;

    if (count < 2) {
        return false;
    }

    action = parts[1];
    if (strcmp(action, "REFRESH") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_SNAPSHOT_REFRESH,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }

    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_SNAPSHOT_STATUS,
                                    XGRID_CONTROL_RESULT_INT);
    }

    if (strcmp(action, "COUNT") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_SNAPSHOT_COUNT,
                                    XGRID_CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_SNAPSHOT_ERROR,
                                    XGRID_CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "NAME") == 0 && count == 3) {
        char *end = NULL;
        long index = g_ascii_strtoll(parts[2], &end, 10);

        if (end == parts[2] || *end != '\0' || index < 0 || index > G_MAXINT) {
            return false;
        }

        request->id = XGRID_CMD_SNAPSHOT_NAME;
        request->argc = 1;
        request->args[0] = (int32_t)index;
        request->result = XGRID_CONTROL_RESULT_STRING;
        return true;
    }

    if (strcmp(action, "SIZE") == 0 && count == 3) {
        char *end = NULL;
        long index = g_ascii_strtoll(parts[2], &end, 10);

        if (end == parts[2] || *end != '\0' || index < 0 || index > G_MAXINT) {
            return false;
        }

        request->id = XGRID_CMD_SNAPSHOT_SIZE;
        request->argc = 1;
        request->args[0] = (int32_t)index;
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    if (count != 3) {
        return false;
    }

    {
        char *name = control_decode_arg(parts[2]);
        uint32_t id;

        if (name == NULL || name[0] == '\0') {
            g_free(name);
            return false;
        }

        if (strcmp(action, "SAVE") == 0) {
            id = XGRID_CMD_SNAPSHOT_SAVE;
        } else if (strcmp(action, "LOAD") == 0) {
            id = XGRID_CMD_SNAPSHOT_LOAD;
        } else if (strcmp(action, "DELETE") == 0) {
            id = XGRID_CMD_SNAPSHOT_DELETE;
        } else {
            g_free(name);
            return false;
        }

        request->id = id;
        request->argc = 0;
        request->text = name;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }
}

static bool control_parse_xmu(char **parts, int count,
                              XGridControlRequest *request)
{
    const char *action;

    if (count < 2) {
        return false;
    }

    action = parts[1];
    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_XMU_STATUS,
                                    XGRID_CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_XMU_ERROR,
                                    XGRID_CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "ATTACH") == 0 && count == 3) {
        const char *encoded;
        char *path;
        int player;
        int slot;

        if (!control_parse_xmu_slot(parts[2], &player, &slot, &encoded) ||
            encoded[0] == '\0') {
            return false;
        }

        path = control_decode_arg(encoded);
        if (path == NULL || path[0] == '\0') {
            g_free(path);
            return false;
        }

        request->id = XGRID_CMD_XMU_ATTACH;
        request->argc = 2;
        request->args[0] = player;
        request->args[1] = slot;
        request->text = path;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if ((strcmp(action, "DETACH") == 0 ||
         strcmp(action, "ATTACHED") == 0 ||
         strcmp(action, "PATH") == 0) &&
        count == 3) {
        int player;
        int slot;

        if (!control_parse_xmu_slot(parts[2], &player, &slot, NULL)) {
            return false;
        }

        if (strcmp(action, "DETACH") == 0) {
            request->id = XGRID_CMD_XMU_DETACH;
            request->result = XGRID_CONTROL_RESULT_PLAIN;
        } else if (strcmp(action, "ATTACHED") == 0) {
            request->id = XGRID_CMD_XMU_ATTACHED;
            request->result = XGRID_CONTROL_RESULT_INT;
        } else {
            request->id = XGRID_CMD_XMU_PATH;
            request->result = XGRID_CONTROL_RESULT_STRING;
        }

        request->argc = 2;
        request->args[0] = player;
        request->args[1] = slot;
        return true;
    }

    return false;
}

static bool control_parse_disc(char **parts, int count,
                               XGridControlRequest *request)
{
    const char *action;

    if (count < 2) {
        return false;
    }

    action = parts[1];
    if (strcmp(action, "EJECT") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_DISC_EJECT,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }

    if (strcmp(action, "STATUS") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_DISC_STATUS,
                                    XGRID_CONTROL_RESULT_INT);
    }

    if (strcmp(action, "ERROR") == 0 && count == 2) {
        return control_parse_simple(request, XGRID_CMD_DISC_ERROR,
                                    XGRID_CONTROL_RESULT_STRING);
    }

    if (strcmp(action, "LOAD") == 0 && count == 3) {
        char *path = control_decode_path(parts[2]);

        if (path == NULL) {
            return false;
        }

        request->id = XGRID_CMD_DISC_LOAD;
        request->argc = 0;
        request->text = path;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    return false;
}

static bool control_parse_media(char **parts, int count,
                                XGridControlRequest *request)
{
    int32_t indices[XGRID_MEDIA_MAX_BROWSE_DEPTH];
    uint32_t depth = 0;
    uint32_t id;
    char *path;

    if (count < 3) {
        return false;
    }

    if (strcmp(parts[1], "PROBE") == 0 && count == 3) {
        id = XGRID_CMD_MEDIA_PROBE;
    } else if (strcmp(parts[1], "BROWSE") == 0) {
        depth = (uint32_t)(count - 3);
        if (depth > XGRID_MEDIA_MAX_BROWSE_DEPTH) {
            return false;
        }

        for (uint32_t i = 0; i < depth; i++) {
            char *end = NULL;
            long value = g_ascii_strtoll(parts[3 + i], &end, 10);

            if (end == parts[3 + i] || *end != '\0' || value < 0 ||
                value > G_MAXINT) {
                return false;
            }

            indices[i] = (int32_t)value;
        }
        id = XGRID_CMD_MEDIA_BROWSE;
    } else {
        return false;
    }

    path = control_decode_path(parts[2]);
    if (path == NULL) {
        return false;
    }

    request->id = id;
    request->argc = depth;
    for (uint32_t i = 0; i < depth; i++) {
        request->args[i] = indices[i];
    }
    request->text = path;
    request->result = XGRID_CONTROL_RESULT_STRING;
    return true;
}

static bool control_parse_record(char **parts, int count,
                                 XGridControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "STOP") == 0) {
        return control_parse_simple(request, XGRID_CMD_RECORD_STOP,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }
    if (count == 2 && strcmp(parts[1], "STATUS") == 0) {
        return control_parse_simple(request, XGRID_CMD_RECORD_STATUS,
                                    XGRID_CONTROL_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return control_parse_simple(request, XGRID_CMD_RECORD_ERROR,
                                    XGRID_CONTROL_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "EXTENSION") == 0) {
        return control_parse_simple(request, XGRID_CMD_RECORD_EXTENSION,
                                    XGRID_CONTROL_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "ENCODER") == 0) {
        return control_parse_simple(request, XGRID_CMD_RECORD_ENCODER,
                                    XGRID_CONTROL_RESULT_STRING);
    }
    if ((count == 5 || count == 6) && strcmp(parts[1], "START") == 0) {
        uint32_t fps;
        uint32_t quality;
        XGridRecordEncoderPreference preference = XGRID_RECORD_ENCODER_AUTO;
        char *path = control_decode_path(parts[2]);

        if (!control_parse_u32(parts[3], XGRID_RECORD_MAX_FPS, &fps) ||
            fps < 1 || !control_parse_u32(parts[4], 100, &quality) ||
            quality < 1 || path == NULL ||
            (count == 6 &&
             !xgrid_record_encoder_parse(parts[5], &preference))) {
            g_free(path);
            return false;
        }

        request->id = XGRID_CMD_RECORD_START;
        request->argc = 3;
        request->args[0] = (int32_t)fps;
        request->args[1] = (int32_t)quality;
        request->args[2] = (int32_t)preference;
        request->text = path;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    return false;
}

static bool control_parse_input(char **parts, int count,
                                XGridControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return control_parse_simple(request, XGRID_CMD_INPUT_ERROR,
                                    XGRID_CONTROL_RESULT_STRING);
    }

    if (count >= 3 && strcmp(parts[1], "RECORD") == 0) {
        if (count == 3 && strcmp(parts[2], "STOP") == 0) {
            return control_parse_simple(request, XGRID_CMD_INPUT_RECORD_STOP,
                                        XGRID_CONTROL_RESULT_PLAIN);
        }
        if (count == 3 && strcmp(parts[2], "STATE") == 0) {
            return control_parse_simple(request, XGRID_CMD_INPUT_RECORD_STATE,
                                        XGRID_CONTROL_RESULT_INT);
        }
        if (count == 4 && strcmp(parts[2], "START") == 0) {
            char *path = control_decode_path(parts[3]);

            if (path == NULL) {
                return false;
            }

            request->id = XGRID_CMD_INPUT_RECORD_START;
            request->argc = 0;
            request->text = path;
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
    }

    if (count >= 3 && strcmp(parts[1], "PLAY") == 0) {
        if (count == 3 && strcmp(parts[2], "STOP") == 0) {
            return control_parse_simple(request, XGRID_CMD_INPUT_PLAY_STOP,
                                        XGRID_CONTROL_RESULT_PLAIN);
        }
        if (count == 3 && strcmp(parts[2], "STATE") == 0) {
            return control_parse_simple(request, XGRID_CMD_INPUT_PLAY_STATE,
                                        XGRID_CONTROL_RESULT_INT);
        }
        if (count == 4 && strcmp(parts[2], "START") == 0) {
            char *path = control_decode_path(parts[3]);

            if (path == NULL) {
                return false;
            }

            request->id = XGRID_CMD_INPUT_PLAY_START;
            request->argc = 0;
            request->text = path;
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
        if (count == 6 && strcmp(parts[2], "UNTIL") == 0) {
            char *path = control_decode_path(parts[3]);
            uint32_t high;
            uint32_t low;

            if (path == NULL ||
                !control_parse_u32(parts[4], UINT32_MAX, &high) ||
                !control_parse_u32(parts[5], UINT32_MAX, &low)) {
                g_free(path);
                return false;
            }

            request->id = XGRID_CMD_INPUT_PLAY_UNTIL;
            request->argc = 2;
            request->args[0] = (int32_t)high;
            request->args[1] = (int32_t)low;
            request->text = path;
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
    }

    if (count == 2 && strcmp(parts[1], "INFO") == 0) {
        return control_parse_simple(request, XGRID_CMD_INPUT_INFO,
                                    XGRID_CONTROL_RESULT_DATA);
    }

    if (count == 6 && strcmp(parts[1], "RERECORD") == 0 &&
        strcmp(parts[2], "START") == 0) {
        uint32_t high;
        uint32_t low;
        char *paths = control_decode_path(parts[3]);

        if (paths == NULL ||
            !control_parse_u32(parts[4], UINT32_MAX, &high) ||
            !control_parse_u32(parts[5], UINT32_MAX, &low)) {
            g_free(paths);
            return false;
        }

        request->id = XGRID_CMD_INPUT_RERECORD_START;
        request->argc = 2;
        request->args[0] = (int32_t)high;
        request->args[1] = (int32_t)low;
        request->text = paths;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    return false;
}

static bool control_parse_frame(char **parts, int count,
                                XGridControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "HASH") == 0) {
        return control_parse_simple(request, XGRID_CMD_FRAME_HASH,
                                    XGRID_CONTROL_RESULT_DATA);
    }

    return false;
}

static bool control_parse_memory(char **parts, int count,
                                 XGridControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "SIZE") == 0) {
        return control_parse_simple(request, XGRID_CMD_MEMORY_SIZE,
                                    XGRID_CONTROL_RESULT_INT);
    }

    if (count == 4 && strcmp(parts[1], "READ") == 0) {
        uint32_t address;
        uint32_t size;

        if (!control_parse_u32(parts[2], UINT32_MAX, &address) ||
            !control_parse_u32(parts[3], XGRID_MEMORY_MAX_TRANSFER, &size) ||
            size == 0) {
            return false;
        }

        request->id = XGRID_CMD_MEMORY_READ;
        request->argc = 2;
        request->args[0] = (int32_t)address;
        request->args[1] = (int32_t)size;
        request->result = XGRID_CONTROL_RESULT_DATA;
        return true;
    }

    if (count == 4 && strcmp(parts[1], "WRITE") == 0) {
        uint32_t address;

        if (!control_parse_u32(parts[2], UINT32_MAX, &address)) {
            return false;
        }

        request->id = XGRID_CMD_MEMORY_WRITE;
        request->argc = 1;
        request->args[0] = (int32_t)address;
        request->text = g_strdup(parts[3]);
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 4 && strcmp(parts[1], "HASH") == 0) {
        uint32_t address;
        uint32_t size;

        if (!control_parse_u32(parts[2], UINT32_MAX, &address) ||
            !control_parse_u32(parts[3], UINT32_MAX, &size) || size == 0) {
            return false;
        }

        request->id = XGRID_CMD_MEMORY_HASH;
        request->argc = 2;
        request->args[0] = (int32_t)address;
        request->args[1] = (int32_t)size;
        request->result = XGRID_CONTROL_RESULT_DATA;
        return true;
    }

    return false;
}

static bool control_parse_cheat(char **parts, int count,
                                XGridControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "CLEAR") == 0) {
        return control_parse_simple(request, XGRID_CMD_CHEAT_CLEAR,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }

    if (count == 5 && strcmp(parts[1], "ADD") == 0) {
        int32_t enabled;
        int32_t once;
        char *name;

        if (!control_parse_i32(parts[2], 0, 1, &enabled) ||
            !control_parse_i32(parts[3], 0, 1, &once)) {
            return false;
        }
        name = control_decode_arg(parts[4]);
        if (name == NULL || name[0] == '\0') {
            g_free(name);
            return false;
        }
        request->id = XGRID_CMD_CHEAT_ADD;
        request->argc = 2;
        request->args[0] = enabled;
        request->args[1] = once;
        request->text = name;
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    if (count == 4 && strcmp(parts[1], "LINE") == 0) {
        uint32_t index;
        char *line;

        if (!control_parse_u32(parts[2], G_MAXINT, &index)) {
            return false;
        }
        line = control_decode_arg(parts[3]);
        if (line == NULL || line[0] == '\0') {
            g_free(line);
            return false;
        }
        request->id = XGRID_CMD_CHEAT_LINE;
        request->argc = 1;
        request->args[0] = (int32_t)index;
        request->text = line;
        request->result = XGRID_CONTROL_RESULT_STRING;
        return true;
    }

    if (count == 4 && strcmp(parts[1], "SET") == 0) {
        uint32_t index;
        int32_t enabled;

        if (!control_parse_u32(parts[2], G_MAXINT, &index) ||
            !control_parse_i32(parts[3], 0, 1, &enabled)) {
            return false;
        }
        request->id = XGRID_CMD_CHEAT_SET;
        request->argc = 2;
        request->args[0] = (int32_t)index;
        request->args[1] = enabled;
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    return false;
}

static bool control_parse_audio(char **parts, int count,
                                XGridControlRequest *request)
{
    if (count == 1) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 0;
        request->result = XGRID_CONTROL_RESULT_STRING;
        return true;
    }

    if (count == 2 && strcmp(parts[1], "REOPEN") == 0) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 3;
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "BACKEND") == 0) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 1;
        request->text = g_strdup(parts[2]);
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "VOLUME") == 0) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 4;
        request->text = g_strdup(parts[2]);
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    if (count >= 2 && strcmp(parts[1], "DEVICE") == 0) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 2;
        request->text = count == 2 ? g_strdup("")
                                   : g_strjoinv(" ", parts + 2);
        request->result = XGRID_CONTROL_RESULT_INT;
        return true;
    }

    return false;
}

static bool control_parse_present_aspect(const char *text, int32_t *out)
{
    if (strcmp(text, "auto") == 0) {
        *out = 0;
    } else if (strcmp(text, "native") == 0) {
        *out = 1;
    } else if (strcmp(text, "4x3") == 0 || strcmp(text, "4:3") == 0) {
        *out = 2;
    } else if (strcmp(text, "16x9") == 0 || strcmp(text, "16:9") == 0) {
        *out = 3;
    } else {
        return false;
    }
    return true;
}

static bool control_parse_present_fit(const char *text, int32_t *out)
{
    if (strcmp(text, "scale") == 0) {
        *out = 0;
    } else if (strcmp(text, "center") == 0) {
        *out = 1;
    } else if (strcmp(text, "stretch") == 0) {
        *out = 2;
    } else {
        return false;
    }
    return true;
}

static bool control_parse_display(char **parts, int count,
                                  XGridControlRequest *request)
{
    int32_t args[XGRID_COMMAND_MAX_ARGS];

    if (count == 4 && strcmp(parts[1], "ASPECT") == 0) {
        int32_t aspect;
        int32_t fit;
        if (!control_parse_present_aspect(parts[2], &aspect) ||
            !control_parse_present_fit(parts[3], &fit)) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_ASPECT;
        request->argc = 2;
        request->args[0] = aspect;
        request->args[1] = fit;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "FILTER") == 0) {
        if (!control_parse_i32(parts[2], 0, XGRID_FILTER_FSR, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_FILTER;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "FPS") == 0) {
        if (!control_parse_i32(parts[2], -1, 1000, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_FPS_LIMIT;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "OVERLAY") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_FPS_OVERLAY;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "DIAGNOSTIC") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "INPUT-OVERLAY") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_INPUT_OVERLAY;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "STATS-OVERLAY") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_STATS_OVERLAY;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "FRAMESKIP") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_FRAME_SKIP;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 6 && strcmp(parts[1], "COLOR") == 0) {
        for (int i = 0; i < 4; i++) {
            if (!control_parse_i32(parts[2 + i], -1000, 1000, &args[i])) {
                return false;
            }
        }
        request->id = XGRID_CMD_PRESENT_COLOR;
        request->argc = 4;
        for (int i = 0; i < 4; i++) {
            request->args[i] = args[i];
        }
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 4 && strcmp(parts[1], "GEOMETRY") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0]) ||
            !control_parse_i32(parts[3], XGRID_OVERSCAN_MIN,
                               XGRID_OVERSCAN_MAX, &args[1])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_GEOMETRY;
        request->argc = 2;
        request->args[0] = args[0];
        request->args[1] = args[1];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 6 && strcmp(parts[1], "CROP") == 0) {
        if (!control_parse_i32(parts[2], 0, XGRID_CROP_HORIZONTAL_MAX,
                               &args[0]) ||
            !control_parse_i32(parts[3], 0, XGRID_CROP_HORIZONTAL_MAX,
                               &args[1]) ||
            !control_parse_i32(parts[4], 0, XGRID_CROP_VERTICAL_MAX,
                               &args[2]) ||
            !control_parse_i32(parts[5], 0, XGRID_CROP_VERTICAL_MAX,
                               &args[3])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_CROP;
        request->argc = 4;
        for (int i = 0; i < 4; i++) {
            request->args[i] = args[i];
        }
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "ANISOTROPY") == 0) {
        if (!control_parse_i32(parts[2], 0, XGRID_ANISOTROPY_MAX, &args[0]) ||
            (args[0] != 0 && args[0] != 2 && args[0] != 4 &&
             args[0] != 8 && args[0] != 16)) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_ANISOTROPY;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "FXAA") == 0) {
        if (!control_parse_i32(parts[2], 0, 1, &args[0])) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_FXAA;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "DOWNSAMPLE") == 0) {
        if (!control_parse_i32(parts[2], 0, XGRID_DOWNSAMPLE_MAX, &args[0]) ||
            (args[0] != 0 && args[0] != 1 && args[0] != 2 &&
             args[0] != 4)) {
            return false;
        }
        request->id = XGRID_CMD_PRESENT_DOWNSAMPLE;
        request->argc = 1;
        request->args[0] = args[0];
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 2 && strcmp(parts[1], "PRESET") == 0) {
        request->id = XGRID_CMD_PRESENT_PRESET;
        request->argc = 0;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "PRESET") == 0) {
        char *path = control_decode_arg(parts[2]);

        if (path == NULL || path[0] == '\0') {
            g_free(path);
            return false;
        }
        request->id = XGRID_CMD_PRESENT_PRESET;
        request->text = path;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 2 && strcmp(parts[1], "PRESET-PARAMS") == 0) {
        request->id = XGRID_CMD_PRESENT_PRESET_PARAMS;
        request->argc = 0;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    if (count == 3 && strcmp(parts[1], "PRESET-PARAMS") == 0) {
        char *params = control_decode_arg(parts[2]);

        if (params == NULL || params[0] == '\0') {
            g_free(params);
            return false;
        }
        request->id = XGRID_CMD_PRESENT_PRESET_PARAMS;
        request->text = params;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    {
        static const struct {
            const char *name;
            int32_t option;
            int32_t minimum;
            int32_t maximum;
        } overlay_options[] = {
            { "OVERLAY-POSITION", 0, 0, 3 },
            { "OVERLAY-SCALE", 1, 0, 4 },
            { "OVERLAY-OPACITY", 2, 20, 100 },
            { "OVERLAY-DETAIL", 3, 0, 2 },
            { "OVERLAY-INTERVAL", 4, 100, 2000 },
            { "OVERLAY-MARGIN", 5, 0, 96 },
        };

        if (count == 3) {
            for (size_t i = 0; i < G_N_ELEMENTS(overlay_options); i++) {
                if (strcmp(parts[1], overlay_options[i].name) != 0) {
                    continue;
                }
                if (!control_parse_i32(parts[2], overlay_options[i].minimum,
                                       overlay_options[i].maximum, &args[1])) {
                    return false;
                }
                request->id = XGRID_CMD_PRESENT_OVERLAY;
                request->argc = 2;
                request->args[0] = overlay_options[i].option;
                request->args[1] = args[1];
                request->result = XGRID_CONTROL_RESULT_PLAIN;
                return true;
            }
        }
    }

    return false;
}

static bool control_parse_command(char **parts, int count,
                                  XGridControlRequest *request)
{
    if (strcmp(parts[0], "CONFIG") == 0) {
        if (count == 1) {
            return control_parse_simple(request, XGRID_CMD_CONFIG_GET,
                                        XGRID_CONTROL_RESULT_STRING);
        }
        if (count == 2 && strcmp(parts[1], "RESET") == 0) {
            return control_parse_simple(request, XGRID_CMD_CONFIG_RESET,
                                        XGRID_CONTROL_RESULT_PLAIN);
        }
        if (count == 3 && strcmp(parts[1], "SET") == 0) {
            request->id = XGRID_CMD_CONFIG_SET;
            request->argc = 0;
            request->text = g_strdup(parts[2]);
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
        if (count == 3 && strcmp(parts[1], "RESET") == 0) {
            request->id = XGRID_CMD_CONFIG_RESET;
            request->argc = 0;
            request->text = g_strdup(parts[2]);
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
        return false;
    }

    if (strcmp(parts[0], "PING") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_PING,
                                    XGRID_CONTROL_RESULT_INT);
    }
    if (strcmp(parts[0], "STOP") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_STOP,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "QUIT") == 0 && count == 1) {
        request->quit = true;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }
    if (strcmp(parts[0], "PAUSE") == 0 && count == 2) {
        char *end = NULL;
        long paused = g_ascii_strtoll(parts[1], &end, 10);

        if (end == parts[1] || *end != '\0' ||
            (paused != 0 && paused != 1)) {
            return false;
        }

        request->id = XGRID_CMD_PAUSE;
        request->argc = 1;
        request->args[0] = (int32_t)paused;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }
    if (strcmp(parts[0], "STEP") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_STEP,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "SPEED") == 0 && count <= 2) {
        if (count == 1) {
            return control_parse_simple(request, XGRID_CMD_SPEED_GET,
                                        XGRID_CONTROL_RESULT_INT);
        }

        {
            char *end = NULL;
            long speed = g_ascii_strtoll(parts[1], &end, 10);

            if (end == parts[1] || *end != '\0') {
                return false;
            }

            request->id = XGRID_CMD_SPEED_SET;
            request->argc = 1;
            request->args[0] = (int32_t)speed;
            request->result = XGRID_CONTROL_RESULT_PLAIN;
            return true;
        }
    }
    if (strcmp(parts[0], "SNAPSHOT") == 0) {
        return control_parse_snapshot(parts, count, request);
    }
    if (strcmp(parts[0], "DISC") == 0) {
        return control_parse_disc(parts, count, request);
    }
    if (strcmp(parts[0], "MEDIA") == 0) {
        return control_parse_media(parts, count, request);
    }
    if (strcmp(parts[0], "RECORD") == 0) {
        return control_parse_record(parts, count, request);
    }
    if (strcmp(parts[0], "INPUT") == 0) {
        return control_parse_input(parts, count, request);
    }
    if (strcmp(parts[0], "MEMORY") == 0) {
        return control_parse_memory(parts, count, request);
    }
    if (strcmp(parts[0], "FRAME") == 0) {
        return control_parse_frame(parts, count, request);
    }
    if (strcmp(parts[0], "DISPLAY") == 0) {
        return control_parse_display(parts, count, request);
    }
    if (strcmp(parts[0], "AUDIO") == 0) {
        return control_parse_audio(parts, count, request);
    }
    if (strcmp(parts[0], "CHEAT") == 0) {
        return control_parse_cheat(parts, count, request);
    }
    if (strcmp(parts[0], "XMU") == 0) {
        return control_parse_xmu(parts, count, request);
    }
    if (strcmp(parts[0], "SCREENSHOT") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_SCREENSHOT,
                                    XGRID_CONTROL_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "EVENTS") == 0 && count <= 2) {
        if (count == 2) {
            char *end = NULL;
            long value = g_ascii_strtoll(parts[1], &end, 10);

            if (end == parts[1] || *end != '\0' || value < 0 ||
                value > G_MAXINT) {
                return false;
            }

            request->args[0] = (int32_t)value;
            request->argc = 1;
        }
        request->id = XGRID_CMD_EVENTS;
        request->result = XGRID_CONTROL_RESULT_DATA;
        return true;
    }
    if (strcmp(parts[0], "STATS") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_STATS,
                                    XGRID_CONTROL_RESULT_DATA);
    }
    if (strcmp(parts[0], "DIAGNOSTICS") == 0 && count == 1) {
        return control_parse_simple(request, XGRID_CMD_DIAGNOSTICS,
                                    XGRID_CONTROL_RESULT_STRING);
    }
    if (strcmp(parts[0], "STATS_SUBSCRIBE") == 0 && count == 2) {
        char *end = NULL;
        long interval = g_ascii_strtoll(parts[1], &end, 10);

        if (end == parts[1] || *end != '\0' || interval < 0 ||
            interval > 60000) {
            return false;
        }

        request->id = XGRID_CMD_STATS_SUBSCRIBE;
        request->argc = 1;
        request->args[0] = (int32_t)interval;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }
    if (strcmp(parts[0], "WINDOW") == 0 && count == 3 &&
        strcmp(parts[1], "FULLSCREEN") == 0) {
        char *end = NULL;
        long mode = g_ascii_strtoll(parts[2], &end, 10);

        if (end == parts[2] || *end != '\0' || mode < 0 || mode > 2) {
            return false;
        }

        request->id = XGRID_CMD_WINDOW_FULLSCREEN;
        request->argc = 1;
        request->args[0] = (int32_t)mode;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }
    if (strcmp(parts[0], "WINDOW") == 0 && count == 3 &&
        strcmp(parts[1], "EXCLUSIVE") == 0) {
        char *end = NULL;
        long mode = g_ascii_strtoll(parts[2], &end, 10);

        if (end == parts[2] || *end != '\0' || mode < 0 || mode > 1) {
            return false;
        }

        request->id = XGRID_CMD_WINDOW_EXCLUSIVE;
        request->argc = 1;
        request->args[0] = (int32_t)mode;
        request->result = XGRID_CONTROL_RESULT_PLAIN;
        return true;
    }

    return false;
}

int xgrid_control_parse_line(const char *line, XGridControlRequest *request)
{
    char *copy;
    char **parts;
    int count;
    bool valid;

    if (line == NULL || request == NULL) {
        return -1;
    }

    memset(request, 0, sizeof(*request));
    request->result = XGRID_CONTROL_RESULT_PLAIN;

    copy = g_strdup(line);
    g_strstrip(copy);
    parts = g_strsplit(copy, " ", CONTROL_TOKEN_MAX);
    count = g_strv_length(parts);

    valid = count > 0 && parts[0][0] != '\0' &&
            control_parse_command(parts, count, request);

    g_strfreev(parts);
    g_free(copy);

    if (!valid) {
        xgrid_control_request_clear(request);
        return -1;
    }

    return 0;
}

void xgrid_control_request_clear(XGridControlRequest *request)
{
    if (request == NULL) {
        return;
    }

    g_free(request->text);
    memset(request, 0, sizeof(*request));
}
