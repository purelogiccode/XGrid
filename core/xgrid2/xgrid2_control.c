/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGrid control
 * channel line parser and response encoder.
 */
#include "xgrid2_control.h"
#include "xgrid2_media.h"
#include "xgrid2_memory.h"
#include "xgrid2_overlay.h"
#include "xgrid2_record.h"
#include "xgrid-core/record/xgrid-record-encoder.h"

#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define XGRID2_CONTROL_MAX_TOKENS 8

static const char k_b64[] =
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

static int b64_value(unsigned char c)
{
    if (c >= 'A' && c <= 'Z') {
        return c - 'A';
    }
    if (c >= 'a' && c <= 'z') {
        return c - 'a' + 26;
    }
    if (c >= '0' && c <= '9') {
        return c - '0' + 52;
    }
    if (c == '+') {
        return 62;
    }
    if (c == '/') {
        return 63;
    }
    return -1;
}

char *xgrid2_base64_encode(const void *data, size_t length)
{
    const unsigned char *in = data;
    const size_t groups = (length + 2u) / 3u;
    char *out = malloc(groups * 4u + 1u);
    if (out == NULL) {
        return NULL;
    }

    size_t at = 0;
    for (size_t i = 0; i < length; i += 3u) {
        const uint32_t a = in[i];
        const uint32_t b = i + 1u < length ? in[i + 1u] : 0;
        const uint32_t c = i + 2u < length ? in[i + 2u] : 0;
        const uint32_t v = (a << 16) | (b << 8) | c;
        out[at++] = k_b64[(v >> 18) & 63u];
        out[at++] = k_b64[(v >> 12) & 63u];
        out[at++] = i + 1u < length ? k_b64[(v >> 6) & 63u] : '=';
        out[at++] = i + 2u < length ? k_b64[v & 63u] : '=';
    }
    out[at] = '\0';
    return out;
}

unsigned char *xgrid2_base64_decode(const char *text, size_t *length_out)
{
    if (length_out != NULL) {
        *length_out = 0;
    }
    if (text == NULL) {
        return NULL;
    }

    size_t n = strlen(text);
    if (n == 0) {
        unsigned char *empty = malloc(1);
        if (empty != NULL) {
            empty[0] = 0;
        }
        return empty;
    }
    if ((n & 3u) != 0) {
        return NULL;
    }

    const size_t max = (n / 4u) * 3u;
    unsigned char *out = malloc(max + 1u);
    if (out == NULL) {
        return NULL;
    }

    size_t at = 0;
    for (size_t i = 0; i < n; i += 4u) {
        const int a = b64_value((unsigned char)text[i]);
        const int b = b64_value((unsigned char)text[i + 1u]);
        const unsigned char cch = (unsigned char)text[i + 2u];
        const unsigned char dch = (unsigned char)text[i + 3u];
        const bool pad_c = cch == '=';
        const bool pad_d = dch == '=';
        if (a < 0 || b < 0 || (pad_c && !pad_d) ||
            (!pad_c && b64_value(cch) < 0) || (!pad_d && b64_value(dch) < 0) ||
            ((pad_c || pad_d) && i + 4u != n)) {
            free(out);
            return NULL;
        }
        const int c = pad_c ? 0 : b64_value(cch);
        const int d = pad_d ? 0 : b64_value(dch);
        const uint32_t v = ((uint32_t)a << 18) | ((uint32_t)b << 12) |
                           ((uint32_t)c << 6) | (uint32_t)d;
        out[at++] = (unsigned char)((v >> 16) & 0xffu);
        if (!pad_c) {
            out[at++] = (unsigned char)((v >> 8) & 0xffu);
        }
        if (!pad_d) {
            out[at++] = (unsigned char)(v & 0xffu);
        }
    }

    out[at] = 0;
    if (length_out != NULL) {
        *length_out = at;
    }
    return out;
}

static bool parse_i32(const char *text, int32_t minimum, int32_t maximum,
                      int32_t *value)
{
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    errno = 0;
    char *end = NULL;
    long long parsed = strtoll(text, &end, 10);
    if (errno != 0 || end == text || *end != '\0' || parsed < minimum ||
        parsed > maximum) {
        return false;
    }
    *value = (int32_t)parsed;
    return true;
}

static bool parse_u32(const char *text, uint32_t maximum, uint32_t *value)
{
    if (text == NULL || text[0] == '\0' || text[0] == '-' || text[0] == '+') {
        return false;
    }
    errno = 0;
    char *end = NULL;
    unsigned long long parsed = strtoull(text, &end, 10);
    if (errno != 0 || end == text || *end != '\0' || parsed > maximum) {
        return false;
    }
    *value = (uint32_t)parsed;
    return true;
}

static char *decode_arg(const char *text)
{
    if (text == NULL || text[0] == '\0') {
        return NULL;
    }
    size_t length = 0;
    unsigned char *raw = xgrid2_base64_decode(text, &length);
    if (raw == NULL) {
        return NULL;
    }
    if (memchr(raw, '\0', length) != NULL) {
        free(raw);
        return NULL;
    }
    return (char *)raw;
}

static int parse_simple(Xgrid2ControlRequest *request, uint32_t id,
                        Xgrid2ControlResultKind result)
{
    request->id = id;
    request->argc = 0;
    request->result = result;
    return 0;
}

static bool parse_present_aspect(const char *text, int32_t *out)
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

static bool parse_present_fit(const char *text, int32_t *out)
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

static int parse_display(char **parts, int count,
                         Xgrid2ControlRequest *request)
{
    if (count == 4 && strcmp(parts[1], "ASPECT") == 0) {
        int32_t aspect;
        int32_t fit;
        if (!parse_present_aspect(parts[2], &aspect) ||
            !parse_present_fit(parts[3], &fit)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_ASPECT;
        request->argc = 2;
        request->args[0] = aspect;
        request->args[1] = fit;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "FXAA") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_FXAA;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "DOWNSAMPLE") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 4, &v) || (v != 0 && v != 1 && v != 2 && v != 4)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_DOWNSAMPLE;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 6 && strcmp(parts[1], "CROP") == 0) {
        int32_t l, r, t, b;
        if (!parse_i32(parts[2], 0, 96, &l) || !parse_i32(parts[3], 0, 96, &r) ||
            !parse_i32(parts[4], 0, 72, &t) || !parse_i32(parts[5], 0, 72, &b)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_CROP;
        request->argc = 4;
        request->args[0] = l;
        request->args[1] = r;
        request->args[2] = t;
        request->args[3] = b;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 4 && strcmp(parts[1], "GEOMETRY") == 0) {
        int32_t integer, overscan;
        if (!parse_i32(parts[2], 0, 1, &integer) ||
            !parse_i32(parts[3], -20, 20, &overscan)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_GEOMETRY;
        request->argc = 2;
        request->args[0] = integer;
        request->args[1] = overscan;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "ANISOTROPY") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 16, &v) ||
            (v != 0 && v != 2 && v != 4 && v != 8 && v != 16)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_ANISOTROPY;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 6 && strcmp(parts[1], "COLOR") == 0) {
        for (int i = 0; i < 4; i++) {
            if (!parse_i32(parts[2 + i], -1000, 1000, &request->args[i])) {
                return -1;
            }
        }
        request->id = XGRID_CMD_PRESENT_COLOR;
        request->argc = 4;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "FILTER") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 12, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_FILTER;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "OVERLAY") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_FPS_OVERLAY;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "DIAGNOSTIC") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "INPUT-OVERLAY") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_INPUT_OVERLAY;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "STATS-OVERLAY") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_STATS_OVERLAY;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3) {
        static const struct {
            const char *name;
            int32_t option;
        } overlay_options[] = {
            { "OVERLAY-POSITION", XGRID2_OVERLAY_OPTION_POSITION },
            { "OVERLAY-SCALE", XGRID2_OVERLAY_OPTION_SCALE },
            { "OVERLAY-OPACITY", XGRID2_OVERLAY_OPTION_OPACITY },
            { "OVERLAY-DETAIL", XGRID2_OVERLAY_OPTION_DETAIL },
            { "OVERLAY-INTERVAL", XGRID2_OVERLAY_OPTION_INTERVAL },
            { "OVERLAY-MARGIN", XGRID2_OVERLAY_OPTION_MARGIN },
        };
        for (size_t i = 0;
             i < sizeof(overlay_options) / sizeof(overlay_options[0]); i++) {
            if (strcmp(parts[1], overlay_options[i].name) != 0) {
                continue;
            }
            int32_t v;
            if (!parse_i32(parts[2], 0, INT32_MAX, &v) ||
                !xgrid2_overlay_option_valid(overlay_options[i].option, v)) {
                return -1;
            }
            request->id = XGRID_CMD_PRESENT_OVERLAY;
            request->argc = 2;
            request->args[0] = overlay_options[i].option;
            request->args[1] = v;
            request->result = XGRID2_RESULT_PLAIN;
            return 0;
        }
    }

    if (count == 3 && strcmp(parts[1], "FPS") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], -1, 1000, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_FPS_LIMIT;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 3 && strcmp(parts[1], "FRAMESKIP") == 0) {
        int32_t v;
        if (!parse_i32(parts[2], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_FRAME_SKIP;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 2 && strcmp(parts[1], "PRESET") == 0) {
        request->id = XGRID_CMD_PRESENT_PRESET;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (count == 3 && strcmp(parts[1], "PRESET") == 0) {
        char *path = decode_arg(parts[2]);
        if (path == NULL || path[0] == '\0') {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_PRESET;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    if (count == 2 && strcmp(parts[1], "PRESET-PARAMS") == 0) {
        request->id = XGRID_CMD_PRESENT_PRESET_PARAMS;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (count == 3 && strcmp(parts[1], "PRESET-PARAMS") == 0) {
        char *params = decode_arg(parts[2]);
        if (params == NULL || params[0] == '\0') {
            free(params);
            return -1;
        }
        request->id = XGRID_CMD_PRESENT_PRESET_PARAMS;
        request->text = params;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }

    /* Commands outside this subset return ERR -2 through the dispatcher. */
    return -1;
}

static int parse_snapshot(char **parts, int count,
                          Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "REFRESH") == 0) {
        return parse_simple(request, XGRID_CMD_SNAPSHOT_REFRESH, XGRID2_RESULT_PLAIN);
    }
    if (count == 2 && strcmp(parts[1], "STATUS") == 0) {
        return parse_simple(request, XGRID_CMD_SNAPSHOT_STATUS, XGRID2_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "COUNT") == 0) {
        return parse_simple(request, XGRID_CMD_SNAPSHOT_COUNT, XGRID2_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return parse_simple(request, XGRID_CMD_SNAPSHOT_ERROR, XGRID2_RESULT_STRING);
    }
    if (count == 3 &&
        (strcmp(parts[1], "NAME") == 0 || strcmp(parts[1], "SIZE") == 0)) {
        int32_t index;
        if (!parse_i32(parts[2], 0, INT32_MAX, &index)) {
            return -1;
        }
        request->id = strcmp(parts[1], "NAME") == 0
                          ? XGRID_CMD_SNAPSHOT_NAME
                          : XGRID_CMD_SNAPSHOT_SIZE;
        request->argc = 1;
        request->args[0] = index;
        request->result = strcmp(parts[1], "NAME") == 0
                              ? XGRID2_RESULT_STRING
                              : XGRID2_RESULT_INT;
        return 0;
    }
    if (count == 3 &&
        (strcmp(parts[1], "SAVE") == 0 || strcmp(parts[1], "LOAD") == 0 ||
         strcmp(parts[1], "DELETE") == 0)) {
        char *name = decode_arg(parts[2]);
        if (name == NULL) {
            return -1;
        }
        if (name[0] == '\0') {
            free(name);
            return -1;
        }
        request->text = name;
        request->id = strcmp(parts[1], "SAVE") == 0
                          ? XGRID_CMD_SNAPSHOT_SAVE
                          : strcmp(parts[1], "LOAD") == 0
                                ? XGRID_CMD_SNAPSHOT_LOAD
                                : XGRID_CMD_SNAPSHOT_DELETE;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    return -1;
}

static int parse_disc(char **parts, int count,
                      Xgrid2ControlRequest *request)
{
    if (count < 2) {
        return -1;
    }
    if (count == 2 && strcmp(parts[1], "STATUS") == 0) {
        return parse_simple(request, XGRID_CMD_DISC_STATUS, XGRID2_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return parse_simple(request, XGRID_CMD_DISC_ERROR, XGRID2_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "EJECT") == 0) {
        return parse_simple(request, XGRID_CMD_DISC_EJECT, XGRID2_RESULT_PLAIN);
    }
    if (count == 3 && strcmp(parts[1], "LOAD") == 0) {
        char *path = decode_arg(parts[2]);
        if (path == NULL || path[0] == '\0') {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_DISC_LOAD;
        request->argc = 0;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    return -1;
}

static bool parse_xmu_slot(const char *text, int32_t *player, int32_t *slot,
                           const char **rest)
{
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    const char *p = text;
    int64_t player_value = 0;
    bool digits = false;
    while (*p >= '0' && *p <= '9') {
        player_value = player_value * 10 + (*p - '0');
        if (player_value > INT32_MAX) {
            return false;
        }
        digits = true;
        p++;
    }
    if (!digits || *p != ':') {
        return false;
    }
    p++;
    int64_t slot_value = 0;
    digits = false;
    while (*p >= '0' && *p <= '9') {
        slot_value = slot_value * 10 + (*p - '0');
        if (slot_value > INT32_MAX) {
            return false;
        }
        digits = true;
        p++;
    }
    if (!digits) {
        return false;
    }
    if (rest != NULL) {
        if (*p != ':') {
            return false;
        }
        *rest = p + 1;
    } else if (*p != '\0') {
        return false;
    }
    *player = (int32_t)player_value;
    *slot = (int32_t)slot_value;
    return true;
}

static int parse_xmu(char **parts, int count, Xgrid2ControlRequest *request)
{
    if (count < 2) {
        return -1;
    }
    if (count == 2 && strcmp(parts[1], "STATUS") == 0) {
        return parse_simple(request, XGRID_CMD_XMU_STATUS, XGRID2_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return parse_simple(request, XGRID_CMD_XMU_ERROR, XGRID2_RESULT_STRING);
    }
    if (count != 3) {
        return -1;
    }
    int32_t player = 0;
    int32_t slot = 0;
    if (strcmp(parts[1], "ATTACH") == 0) {
        const char *encoded = NULL;
        if (!parse_xmu_slot(parts[2], &player, &slot, &encoded) ||
            encoded == NULL || encoded[0] == '\0') {
            return -1;
        }
        char *path = decode_arg(encoded);
        if (path == NULL || path[0] == '\0') {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_XMU_ATTACH;
        request->argc = 2;
        request->args[0] = player;
        request->args[1] = slot;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (!parse_xmu_slot(parts[2], &player, &slot, NULL)) {
        return -1;
    }
    if (strcmp(parts[1], "DETACH") == 0) {
        request->id = XGRID_CMD_XMU_DETACH;
        request->result = XGRID2_RESULT_PLAIN;
    } else if (strcmp(parts[1], "ATTACHED") == 0) {
        request->id = XGRID_CMD_XMU_ATTACHED;
        request->result = XGRID2_RESULT_INT;
    } else if (strcmp(parts[1], "PATH") == 0) {
        request->id = XGRID_CMD_XMU_PATH;
        request->result = XGRID2_RESULT_STRING;
    } else {
        return -1;
    }
    request->argc = 2;
    request->args[0] = player;
    request->args[1] = slot;
    return 0;
}

static int parse_memory(char **parts, int count,
                        Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "SIZE") == 0) {
        return parse_simple(request, XGRID_CMD_MEMORY_SIZE, XGRID2_RESULT_INT);
    }
    if (count != 4) {
        return -1;
    }
    if (strcmp(parts[1], "READ") == 0) {
        uint32_t address;
        uint32_t size;
        if (!parse_u32(parts[2], UINT32_MAX, &address) ||
            !parse_u32(parts[3], XGRID2_MEMORY_MAX_TRANSFER, &size) || size == 0) {
            return -1;
        }
        request->id = XGRID_CMD_MEMORY_READ;
        request->argc = 2;
        request->args[0] = (int32_t)address;
        request->args[1] = (int32_t)size;
        request->result = XGRID2_RESULT_DATA;
        return 0;
    }
    if (strcmp(parts[1], "WRITE") == 0) {
        uint32_t address;
        if (!parse_u32(parts[2], UINT32_MAX, &address)) {
            return -1;
        }
        size_t length = 0;
        unsigned char *data = xgrid2_base64_decode(parts[3], &length);
        if (data == NULL || length == 0 ||
            length > XGRID2_MEMORY_MAX_TRANSFER) {
            free(data);
            return -1;
        }
        request->id = XGRID_CMD_MEMORY_WRITE;
        request->argc = 1;
        request->args[0] = (int32_t)address;
        request->data = data;
        request->data_length = length;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[1], "HASH") == 0) {
        uint32_t address;
        uint32_t size;
        if (!parse_u32(parts[2], UINT32_MAX, &address) ||
            !parse_u32(parts[3], UINT32_MAX, &size) || size == 0) {
            return -1;
        }
        request->id = XGRID_CMD_MEMORY_HASH;
        request->argc = 2;
        request->args[0] = (int32_t)address;
        request->args[1] = (int32_t)size;
        request->result = XGRID2_RESULT_DATA;
        return 0;
    }
    return -1;
}

static int parse_cheat(char **parts, int count,
                       Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "CLEAR") == 0) {
        return parse_simple(request, XGRID_CMD_CHEAT_CLEAR, XGRID2_RESULT_PLAIN);
    }
    if (count == 5 && strcmp(parts[1], "ADD") == 0) {
        int32_t enabled;
        int32_t once;
        if (!parse_i32(parts[2], 0, 1, &enabled) ||
            !parse_i32(parts[3], 0, 1, &once)) {
            return -1;
        }
        char *name = decode_arg(parts[4]);
        if (name == NULL || name[0] == '\0') {
            free(name);
            return -1;
        }
        request->id = XGRID_CMD_CHEAT_ADD;
        request->argc = 2;
        request->args[0] = enabled;
        request->args[1] = once;
        request->text = name;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    if (count == 4 && strcmp(parts[1], "LINE") == 0) {
        uint32_t index;
        if (!parse_u32(parts[2], INT32_MAX, &index)) {
            return -1;
        }
        char *line = decode_arg(parts[3]);
        if (line == NULL || line[0] == '\0') {
            free(line);
            return -1;
        }
        request->id = XGRID_CMD_CHEAT_LINE;
        request->argc = 1;
        request->args[0] = (int32_t)index;
        request->text = line;
        request->result = XGRID2_RESULT_STRING;
        return 0;
    }
    if (count == 4 && strcmp(parts[1], "SET") == 0) {
        uint32_t index;
        int32_t enabled;
        if (!parse_u32(parts[2], INT32_MAX, &index) ||
            !parse_i32(parts[3], 0, 1, &enabled)) {
            return -1;
        }
        request->id = XGRID_CMD_CHEAT_SET;
        request->argc = 2;
        request->args[0] = (int32_t)index;
        request->args[1] = enabled;
        /* The shell reads the result as an integer status (0 or -2). */
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    return -1;
}

static char *join_parts(char **parts, int start, int count)
{
    size_t length = 0;
    for (int i = start; i < count; i++) {
        length += strlen(parts[i]);
        if (i + 1 < count) {
            length++;
        }
    }
    char *out = malloc(length + 1u);
    if (out == NULL) {
        return NULL;
    }
    size_t at = 0;
    for (int i = start; i < count; i++) {
        const size_t n = strlen(parts[i]);
        memcpy(out + at, parts[i], n);
        at += n;
        if (i + 1 < count) {
            out[at++] = ' ';
        }
    }
    out[at] = '\0';
    return out;
}

static int parse_audio(char **parts, int count,
                       Xgrid2ControlRequest *request)
{
    if (count == 1) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 0;
        request->result = XGRID2_RESULT_STRING;
        return 0;
    }
    if (count == 2 && strcmp(parts[1], "REOPEN") == 0) {
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 3;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    if (count == 3 && strcmp(parts[1], "BACKEND") == 0) {
        char *name = strdup(parts[2]);
        if (name == NULL) {
            return -1;
        }
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 1;
        request->text = name;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    if (count == 3 && strcmp(parts[1], "VOLUME") == 0) {
        char *value = strdup(parts[2]);
        if (value == NULL) {
            return -1;
        }
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 4;
        request->text = value;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    if (count == 2 && strcmp(parts[1], "DEVICE") == 0) {
        char *empty = strdup("");
        if (empty == NULL) {
            return -1;
        }
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 2;
        request->text = empty;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    if (count >= 3 && strcmp(parts[1], "DEVICE") == 0) {
        char *name = join_parts(parts, 2, count);
        if (name == NULL) {
            return -1;
        }
        request->id = XGRID_CMD_AUDIO;
        request->argc = 1;
        request->args[0] = 2;
        request->text = name;
        request->result = XGRID2_RESULT_INT;
        return 0;
    }
    return -1;
}

static int parse_media(char **parts, int count,
                       Xgrid2ControlRequest *request)
{
    int32_t indices[XGRID2_MEDIA_MAX_BROWSE_DEPTH];
    uint32_t depth = 0;
    uint32_t id;

    if (count < 3) {
        return -1;
    }
    if (strcmp(parts[1], "PROBE") == 0 && count == 3) {
        id = XGRID_CMD_MEDIA_PROBE;
    } else if (strcmp(parts[1], "BROWSE") == 0) {
        depth = (uint32_t)(count - 3);
        if (depth > XGRID2_MEDIA_MAX_BROWSE_DEPTH) {
            return -1;
        }
        for (uint32_t i = 0; i < depth; i++) {
            if (!parse_i32(parts[3 + i], 0, INT32_MAX, &indices[i])) {
                return -1;
            }
        }
        id = XGRID_CMD_MEDIA_BROWSE;
    } else {
        return -1;
    }

    char *path = decode_arg(parts[2]);
    if (path == NULL) {
        return -1;
    }
    request->id = id;
    request->argc = depth;
    for (uint32_t i = 0; i < depth; i++) {
        request->args[i] = indices[i];
    }
    request->text = path;
    request->result = XGRID2_RESULT_STRING;
    return 0;
}

static int parse_input(char **parts, int count,
                       Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return parse_simple(request, XGRID_CMD_INPUT_ERROR, XGRID2_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "INFO") == 0) {
        return parse_simple(request, XGRID_CMD_INPUT_INFO, XGRID2_RESULT_DATA);
    }
    if (count == 3 && strcmp(parts[1], "RECORD") == 0) {
        if (strcmp(parts[2], "STOP") == 0) {
            return parse_simple(request, XGRID_CMD_INPUT_RECORD_STOP,
                                XGRID2_RESULT_PLAIN);
        }
        if (strcmp(parts[2], "STATE") == 0) {
            return parse_simple(request, XGRID_CMD_INPUT_RECORD_STATE,
                                XGRID2_RESULT_INT);
        }
        return -1;
    }
    if (count == 4 && strcmp(parts[1], "RECORD") == 0 &&
        strcmp(parts[2], "START") == 0) {
        char *path = decode_arg(parts[3]);
        if (path == NULL || path[0] == '\0') {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_INPUT_RECORD_START;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (count == 3 && strcmp(parts[1], "PLAY") == 0) {
        if (strcmp(parts[2], "STOP") == 0) {
            return parse_simple(request, XGRID_CMD_INPUT_PLAY_STOP,
                                XGRID2_RESULT_PLAIN);
        }
        if (strcmp(parts[2], "STATE") == 0) {
            return parse_simple(request, XGRID_CMD_INPUT_PLAY_STATE,
                                XGRID2_RESULT_INT);
        }
        return -1;
    }
    if (count == 4 && strcmp(parts[1], "PLAY") == 0 &&
        strcmp(parts[2], "START") == 0) {
        char *path = decode_arg(parts[3]);
        if (path == NULL || path[0] == '\0') {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_INPUT_PLAY_START;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (count == 6 && strcmp(parts[1], "PLAY") == 0 &&
        strcmp(parts[2], "UNTIL") == 0) {
        uint32_t high;
        uint32_t low;
        char *path = decode_arg(parts[3]);
        if (path == NULL || path[0] == '\0' ||
            !parse_u32(parts[4], UINT32_MAX, &high) ||
            !parse_u32(parts[5], UINT32_MAX, &low)) {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_INPUT_PLAY_UNTIL;
        request->argc = 2;
        request->args[0] = (int32_t)high;
        request->args[1] = (int32_t)low;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (count == 6 && strcmp(parts[1], "RERECORD") == 0 &&
        strcmp(parts[2], "START") == 0) {
        uint32_t high;
        uint32_t low;
        char *paths = decode_arg(parts[3]);
        if (paths == NULL || paths[0] == '\0' ||
            !parse_u32(parts[4], UINT32_MAX, &high) ||
            !parse_u32(parts[5], UINT32_MAX, &low)) {
            free(paths);
            return -1;
        }
        request->id = XGRID_CMD_INPUT_RERECORD_START;
        request->argc = 2;
        request->args[0] = (int32_t)high;
        request->args[1] = (int32_t)low;
        request->text = paths;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    return -1;
}

static int parse_frame(char **parts, int count,
                       Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "HASH") == 0) {
        return parse_simple(request, XGRID_CMD_FRAME_HASH, XGRID2_RESULT_DATA);
    }
    return -1;
}

static bool ascii_equal_ci(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0') {
        unsigned char ca = (unsigned char)*a++;
        unsigned char cb = (unsigned char)*b++;
        if (ca >= 'A' && ca <= 'Z') {
            ca = (unsigned char)(ca - 'A' + 'a');
        }
        if (cb >= 'A' && cb <= 'Z') {
            cb = (unsigned char)(cb - 'A' + 'a');
        }
        if (ca != cb) {
            return false;
        }
    }
    return *a == '\0' && *b == '\0';
}

static bool parse_record_encoder(const char *text, int32_t *preference)
{
    static const struct {
        const char *name;
        XGridRecordEncoderPreference preference;
    } names[] = {
        { "auto", XGRID_RECORD_ENCODER_AUTO },
        { "hardware", XGRID_RECORD_ENCODER_HARDWARE },
        { "software", XGRID_RECORD_ENCODER_SOFTWARE },
        { "x264", XGRID_RECORD_ENCODER_SOFTWARE },
        { "nvenc", XGRID_RECORD_ENCODER_NVENC },
        { "amf", XGRID_RECORD_ENCODER_AMF },
        { "qsv", XGRID_RECORD_ENCODER_QSV },
        { "videotoolbox", XGRID_RECORD_ENCODER_VIDEOTOOLBOX },
        { "av1", XGRID_RECORD_ENCODER_AV1 },
    };
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    for (size_t i = 0; i < sizeof(names) / sizeof(names[0]); i++) {
        if (ascii_equal_ci(text, names[i].name)) {
            *preference = (int32_t)names[i].preference;
            return true;
        }
    }
    return false;
}

static int parse_record(char **parts, int count,
                        Xgrid2ControlRequest *request)
{
    if (count == 2 && strcmp(parts[1], "STOP") == 0) {
        return parse_simple(request, XGRID_CMD_RECORD_STOP,
                            XGRID2_RESULT_PLAIN);
    }
    if (count == 2 && strcmp(parts[1], "STATUS") == 0) {
        return parse_simple(request, XGRID_CMD_RECORD_STATUS,
                            XGRID2_RESULT_INT);
    }
    if (count == 2 && strcmp(parts[1], "ERROR") == 0) {
        return parse_simple(request, XGRID_CMD_RECORD_ERROR,
                            XGRID2_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "EXTENSION") == 0) {
        return parse_simple(request, XGRID_CMD_RECORD_EXTENSION,
                            XGRID2_RESULT_STRING);
    }
    if (count == 2 && strcmp(parts[1], "ENCODER") == 0) {
        return parse_simple(request, XGRID_CMD_RECORD_ENCODER,
                            XGRID2_RESULT_STRING);
    }
    if ((count == 5 || count == 6) && strcmp(parts[1], "START") == 0) {
        uint32_t fps;
        uint32_t quality;
        int32_t preference = XGRID_RECORD_ENCODER_AUTO;
        char *path = decode_arg(parts[2]);
        bool valid = path != NULL && path[0] != '\0' &&
                     parse_u32(parts[3], XGRID2_RECORD_MAX_FPS, &fps) &&
                     fps >= 1 &&
                     parse_u32(parts[4], 100, &quality) && quality >= 1 &&
                     (count == 5 ||
                      parse_record_encoder(parts[5], &preference));
        if (!valid) {
            free(path);
            return -1;
        }
        request->id = XGRID_CMD_RECORD_START;
        request->argc = 3;
        request->args[0] = (int32_t)fps;
        request->args[1] = (int32_t)quality;
        request->args[2] = preference;
        request->text = path;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    return -1;
}

static int parse_command(char **parts, int count,
                         Xgrid2ControlRequest *request)
{
    if (count < 1 || parts[0][0] == '\0') {
        return -1;
    }

    if (strcmp(parts[0], "CONFIG") == 0) {
        if (count == 1) {
            return parse_simple(request, XGRID_CMD_CONFIG_GET,
                                XGRID2_RESULT_STRING);
        }
        if (count == 2 && strcmp(parts[1], "RESET") == 0) {
            return parse_simple(request, XGRID_CMD_CONFIG_RESET,
                                XGRID2_RESULT_PLAIN);
        }
        if (count == 3 && strcmp(parts[1], "SET") == 0) {
            request->id = XGRID_CMD_CONFIG_SET;
            request->text = strdup(parts[2]);
            if (request->text == NULL) {
                return -1;
            }
            request->result = XGRID2_RESULT_PLAIN;
            return 0;
        }
        if (count == 3 && strcmp(parts[1], "RESET") == 0) {
            request->id = XGRID_CMD_CONFIG_RESET;
            request->text = strdup(parts[2]);
            if (request->text == NULL) {
                return -1;
            }
            request->result = XGRID2_RESULT_PLAIN;
            return 0;
        }
        return -1;
    }
    if (strcmp(parts[0], "PING") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_PING, XGRID2_RESULT_INT);
    }
    if (strcmp(parts[0], "STOP") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_STOP, XGRID2_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "QUIT") == 0 && count == 1) {
        if (parse_simple(request, XGRID_CMD_STOP, XGRID2_RESULT_PLAIN) != 0) {
            return -1;
        }
        request->quit_connection = 1;
        return 0;
    }
    if (strcmp(parts[0], "PAUSE") == 0 && count == 2) {
        int32_t v;
        if (!parse_i32(parts[1], 0, 1, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_PAUSE;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[0], "STEP") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_STEP, XGRID2_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "SPEED") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_SPEED_GET, XGRID2_RESULT_INT);
    }
    if ((strcmp(parts[0], "SPEED") == 0 && count == 2) ||
        (strcmp(parts[0], "SPEED_SET") == 0 && count == 2)) {
        int32_t v;
        if (!parse_i32(parts[1], INT32_MIN, INT32_MAX, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_SPEED_SET;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[0], "SPEED_GET") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_SPEED_GET, XGRID2_RESULT_INT);
    }
    if (strcmp(parts[0], "SCREENSHOT") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_SCREENSHOT, XGRID2_RESULT_PLAIN);
    }
    if (strcmp(parts[0], "STATS") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_STATS, XGRID2_RESULT_DATA);
    }
    if (strcmp(parts[0], "STATS_EXT") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_STATS, XGRID2_RESULT_DATA);
    }
    if (strcmp(parts[0], "DIAGNOSTICS") == 0 && count == 1) {
        return parse_simple(request, XGRID_CMD_DIAGNOSTICS, XGRID2_RESULT_STRING);
    }
    if (strcmp(parts[0], "STATS_SUBSCRIBE") == 0 && count == 2) {
        int32_t v;
        if (!parse_i32(parts[1], 0, 60000, &v)) {
            return -1;
        }
        request->id = XGRID_CMD_STATS_SUBSCRIBE;
        request->argc = 1;
        request->args[0] = v;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[0], "EVENTS") == 0 && (count == 1 || count == 2)) {
        int32_t after = 0;
        if (count == 2 && !parse_i32(parts[1], 0, INT32_MAX, &after)) {
            return -1;
        }
        request->id = XGRID_CMD_EVENTS;
        request->argc = count == 2 ? 1 : 0;
        request->args[0] = after;
        request->result = XGRID2_RESULT_DATA;
        return 0;
    }
    if (strcmp(parts[0], "WINDOW") == 0 && count == 3 &&
        strcmp(parts[1], "FULLSCREEN") == 0) {
        int32_t mode;
        if (!parse_i32(parts[2], 0, 2, &mode)) {
            return -1;
        }
        request->id = XGRID_CMD_WINDOW_FULLSCREEN;
        request->argc = 1;
        request->args[0] = mode;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[0], "WINDOW") == 0 && count == 3 &&
        strcmp(parts[1], "EXCLUSIVE") == 0) {
        int32_t mode;
        if (!parse_i32(parts[2], 0, 1, &mode)) {
            return -1;
        }
        request->id = XGRID_CMD_WINDOW_EXCLUSIVE;
        request->argc = 1;
        request->args[0] = mode;
        request->result = XGRID2_RESULT_PLAIN;
        return 0;
    }
    if (strcmp(parts[0], "AUDIO") == 0) {
        return parse_audio(parts, count, request);
    }
    if (strcmp(parts[0], "DISPLAY") == 0) {
        return parse_display(parts, count, request);
    }
    if (strcmp(parts[0], "SNAPSHOT") == 0) {
        return parse_snapshot(parts, count, request);
    }
    if (strcmp(parts[0], "DISC") == 0) {
        return parse_disc(parts, count, request);
    }
    if (strcmp(parts[0], "XMU") == 0) {
        return parse_xmu(parts, count, request);
    }
    if (strcmp(parts[0], "MEMORY") == 0) {
        return parse_memory(parts, count, request);
    }
    if (strcmp(parts[0], "CHEAT") == 0) {
        return parse_cheat(parts, count, request);
    }
    if (strcmp(parts[0], "MEDIA") == 0) {
        return parse_media(parts, count, request);
    }
    if (strcmp(parts[0], "INPUT") == 0) {
        return parse_input(parts, count, request);
    }
    if (strcmp(parts[0], "FRAME") == 0) {
        return parse_frame(parts, count, request);
    }
    if (strcmp(parts[0], "RECORD") == 0) {
        return parse_record(parts, count, request);
    }

    return -1;
}

int xgrid2_control_parse_line(const char *line, Xgrid2ControlRequest *request)
{
    if (line == NULL || request == NULL) {
        return -1;
    }
    memset(request, 0, sizeof(*request));
    request->result = XGRID2_RESULT_PLAIN;

    char *copy = strdup(line);
    if (copy == NULL) {
        return -1;
    }

    char *start = copy;
    while (*start != '\0' && isspace((unsigned char)*start)) {
        start++;
    }
    size_t length = strlen(start);
    while (length > 0 && isspace((unsigned char)start[length - 1])) {
        start[--length] = '\0';
    }
    if (length == 0) {
        free(copy);
        return -1;
    }

    char *parts[XGRID2_CONTROL_MAX_TOKENS];
    int count = 0;
    char *p = start;
    while (*p != '\0') {
        while (*p != '\0' && isspace((unsigned char)*p)) {
            p++;
        }
        if (*p == '\0') {
            break;
        }
        if (count >= XGRID2_CONTROL_MAX_TOKENS) {
            free(copy);
            return -1;
        }
        parts[count++] = p;
        while (*p != '\0' && !isspace((unsigned char)*p)) {
            p++;
        }
        if (*p != '\0') {
            *p++ = '\0';
        }
    }

    const int rc = parse_command(parts, count, request);
    free(copy);
    if (rc != 0) {
        xgrid2_control_request_clear(request);
        return -1;
    }
    return 0;
}

void xgrid2_control_request_clear(Xgrid2ControlRequest *request)
{
    if (request == NULL) {
        return;
    }
    free(request->text);
    free(request->data);
    memset(request, 0, sizeof(*request));
}

static int append_encoded(char **line_out, const void *data, size_t length)
{
    char *encoded = xgrid2_base64_encode(data, length);
    if (encoded == NULL) {
        return -1;
    }
    const size_t n = strlen(encoded);
    char *line = malloc(n + 5u);
    if (line == NULL) {
        free(encoded);
        return -1;
    }
    memcpy(line, "OK ", 3);
    memcpy(line + 3, encoded, n);
    line[n + 3] = '\n';
    line[n + 4] = '\0';
    free(encoded);
    *line_out = line;
    return 0;
}

int xgrid2_control_format_response(const Xgrid2ControlRequest *request,
                                   const Xgrid2ControlResponse *response,
                                   char **line_out)
{
    if (request == NULL || response == NULL || line_out == NULL) {
        return -1;
    }
    *line_out = NULL;

    if (response->status != 0) {
        char buf[64];
        const int n = snprintf(buf, sizeof(buf), "ERR %d\n", (int)response->status);
        if (n <= 0) {
            return -1;
        }
        char *line = malloc((size_t)n + 1u);
        if (line == NULL) {
            return -1;
        }
        memcpy(line, buf, (size_t)n + 1u);
        *line_out = line;
        return 0;
    }

    switch (request->result) {
    case XGRID2_RESULT_INT: {
        char buf[64];
        const int n = snprintf(buf, sizeof(buf), "OK %d\n", (int)response->value);
        if (n <= 0) {
            return -1;
        }
        char *line = malloc((size_t)n + 1u);
        if (line == NULL) {
            return -1;
        }
        memcpy(line, buf, (size_t)n + 1u);
        *line_out = line;
        return 0;
    }
    case XGRID2_RESULT_STRING: {
        const char *text = response->text != NULL ? response->text : "";
        return append_encoded(line_out, text, strlen(text));
    }
    case XGRID2_RESULT_DATA: {
        const void *data = response->data != NULL ? response->data : "";
        return append_encoded(line_out, data, response->size);
    }
    case XGRID2_RESULT_PLAIN:
    default: {
        char *line = malloc(4);
        if (line == NULL) {
            return -1;
        }
        memcpy(line, "OK\n", 4);
        *line_out = line;
        return 0;
    }
    }
}
