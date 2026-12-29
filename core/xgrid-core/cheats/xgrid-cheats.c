/*
 * XGrid scripted cheat virtual machine.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"

#include <ctype.h>
#include <errno.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>

#include "xgrid-cheats.h"

enum {
    CHEAT_OP_WRITE = 0,
    CHEAT_OP_IF = 1,
    CHEAT_OP_ELSE = 2,
    CHEAT_OP_END = 3,
};

enum {
    CHEAT_CMP_EQ = 0,
    CHEAT_CMP_NE = 1,
    CHEAT_CMP_LT = 2,
    CHEAT_CMP_GT = 3,
    CHEAT_CMP_LE = 4,
    CHEAT_CMP_GE = 5,
    CHEAT_CMP_AND = 6,
};

typedef struct XGridCheatAddress {
    uint32_t base;
    uint8_t steps;
    int32_t offset[XGRID_CHEAT_PTR_MAX];
} XGridCheatAddress;

typedef struct XGridCheatOp {
    uint8_t kind;
    uint8_t width;
    uint8_t is_float;
    uint8_t comparison;
    XGridCheatAddress address;
    uint32_t value;
} XGridCheatOp;

typedef struct XGridCheat {
    char *name;
    bool enabled;
    bool once;
    uint64_t generation;
    uint64_t done_generation;
    uint64_t misses;
    unsigned depth;
    GArray *ops;
} XGridCheat;

static XGridCheat g_cheats[XGRID_CHEAT_MAX];
static int g_cheat_count;
static int g_op_count;
static int g_has_enabled;

static const char *cheat_skip_ws(const char *p)
{
    while (*p == ' ' || *p == '\t') {
        p++;
    }
    return p;
}

static bool cheat_fail(char *error, size_t error_size, const char *message)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", message);
    }
    return false;
}

static bool cheat_parse_number(const char **cursor, int64_t *out)
{
    const char *p = cheat_skip_ws(*cursor);
    bool negative = false;

    if (*p == '+' || *p == '-') {
        negative = *p == '-';
        p++;
        p = cheat_skip_ws(p);
    }

    bool hex = p[0] == '0' && (p[1] == 'x' || p[1] == 'X');
    if (hex) {
        p += 2;
    }

    uint64_t value = 0;
    bool any = false;
    while (true) {
        unsigned digit;
        if (hex) {
            if (!g_ascii_isxdigit((unsigned char)*p)) {
                break;
            }
            digit =
                (unsigned)(g_ascii_isdigit((unsigned char)*p) ?
                               *p - '0' :
                               g_ascii_tolower((unsigned char)*p) - 'a' + 10);
        } else {
            if (!g_ascii_isdigit((unsigned char)*p)) {
                break;
            }
            digit = (unsigned)(*p - '0');
        }
        any = true;
        value = value * (hex ? 16u : 10u) + digit;
        if (value > UINT32_MAX) {
            return false;
        }
        p++;
    }
    if (!any) {
        return false;
    }

    *out = negative ? -(int64_t)value : (int64_t)value;
    *cursor = p;
    return true;
}

static bool cheat_parse_address(const char **cursor, XGridCheatAddress *address)
{
    const char *p = cheat_skip_ws(*cursor);
    unsigned open = 0;

    while (*p == '[') {
        open++;
        p++;
        p = cheat_skip_ws(p);
    }
    if (open > XGRID_CHEAT_PTR_MAX) {
        return false;
    }

    int64_t base;
    if (!cheat_parse_number(&p, &base) || base < 0 || base > UINT32_MAX) {
        return false;
    }
    memset(address, 0, sizeof(*address));
    address->base = (uint32_t)base;
    address->steps = (uint8_t)open;

    for (unsigned i = 0; i < open; i++) {
        p = cheat_skip_ws(p);
        if (*p != ']') {
            return false;
        }
        p++;
        p = cheat_skip_ws(p);
        if (*p == '+' || *p == '-') {
            int64_t offset;
            if (!cheat_parse_number(&p, &offset) || offset < INT32_MIN ||
                offset > INT32_MAX) {
                return false;
            }
            address->offset[i] = (int32_t)offset;
        }
    }

    *cursor = p;
    return true;
}

static bool cheat_parse_int_value(const char **cursor, unsigned width,
                                  uint32_t *out)
{
    int64_t value;
    if (!cheat_parse_number(cursor, &value)) {
        return false;
    }
    int64_t maximum =
        width == 4 ? (int64_t)UINT32_MAX : ((int64_t)1 << (8 * width)) - 1;
    if (value > maximum || value < -(maximum / 2 + 1)) {
        return false;
    }
    *out = (uint32_t)value & (uint32_t)maximum;
    return true;
}

static bool cheat_parse_float_value(const char **cursor, uint32_t *out)
{
    const char *p = cheat_skip_ws(*cursor);
    char *end = NULL;
    errno = 0;
    float value = strtof(p, &end);
    if (end == p) {
        return false;
    }
    memcpy(out, &value, sizeof(value));
    *cursor = end;
    return true;
}

static bool cheat_parse_comparison(const char **cursor, uint8_t *comparison)
{
    static const struct {
        const char *text;
        uint8_t comparison;
    } tokens[] = {
        { "==", CHEAT_CMP_EQ }, { "!=", CHEAT_CMP_NE }, { "<=", CHEAT_CMP_LE },
        { ">=", CHEAT_CMP_GE }, { "<", CHEAT_CMP_LT },  { ">", CHEAT_CMP_GT },
        { "&", CHEAT_CMP_AND },
    };
    const char *p = cheat_skip_ws(*cursor);

    for (size_t i = 0; i < G_N_ELEMENTS(tokens); i++) {
        size_t length = strlen(tokens[i].text);
        if (strncmp(p, tokens[i].text, length) == 0) {
            *comparison = tokens[i].comparison;
            *cursor = p + length;
            return true;
        }
    }
    return false;
}

static bool cheat_line_parse(XGridCheat *cheat, const char *line, char *error,
                             size_t error_size)
{
    if (line == NULL) {
        return cheat_fail(error, error_size, "missing code line");
    }
    if (strlen(line) >= XGRID_CHEAT_MAX_LINE) {
        return cheat_fail(error, error_size, "code line is too long");
    }

    const char *p = cheat_skip_ws(line);
    if (*p == '\0' || *p == '#') {
        return true;
    }

    char word[8];
    size_t word_length = 0;
    while (*p != '\0' && *p != ' ' && *p != '\t') {
        if (word_length + 1 >= sizeof(word)) {
            return cheat_fail(error, error_size, "unknown code");
        }
        word[word_length++] = (char)g_ascii_tolower((unsigned char)*p++);
    }
    word[word_length] = '\0';

    XGridCheatOp op;
    memset(&op, 0, sizeof(op));
    unsigned depth = cheat->depth;

    if (strcmp(word, "else") == 0 || strcmp(word, "end") == 0) {
        if (depth == 0) {
            return cheat_fail(error, error_size, "no if to close");
        }
        op.kind = strcmp(word, "else") == 0 ? CHEAT_OP_ELSE : CHEAT_OP_END;
        if (op.kind == CHEAT_OP_END) {
            depth--;
        }
    } else {
        bool is_if = word[0] == 'i' && word[1] == 'f';
        const char *suffix = word + (is_if ? 2 : 1);
        if (!is_if && word[0] != 'w') {
            return cheat_fail(error, error_size, "unknown code");
        }
        op.kind = is_if ? CHEAT_OP_IF : CHEAT_OP_WRITE;
        if (strcmp(suffix, "8") == 0) {
            op.width = 1;
        } else if (strcmp(suffix, "16") == 0) {
            op.width = 2;
        } else if (strcmp(suffix, "32") == 0) {
            op.width = 4;
        } else if (strcmp(suffix, "f") == 0) {
            op.width = 4;
            op.is_float = 1;
        } else {
            return cheat_fail(error, error_size, "unknown code");
        }

        if (!cheat_parse_address(&p, &op.address)) {
            return cheat_fail(error, error_size, "bad address");
        }
        if (is_if && !cheat_parse_comparison(&p, &op.comparison)) {
            return cheat_fail(error, error_size, "bad comparison");
        }
        if (is_if && op.is_float && op.comparison == CHEAT_CMP_AND) {
            return cheat_fail(error, error_size, "& compares integer values");
        }
        bool value_ok = op.is_float ?
                            cheat_parse_float_value(&p, &op.value) :
                            cheat_parse_int_value(&p, op.width, &op.value);
        if (!value_ok) {
            return cheat_fail(error, error_size, "bad value");
        }
        if (is_if) {
            if (depth >= XGRID_CHEAT_DEPTH_MAX) {
                return cheat_fail(error, error_size, "ifs nested too deep");
            }
            depth++;
        }
    }

    p = cheat_skip_ws(p);
    if (*p != '\0' && *p != '#') {
        return cheat_fail(error, error_size, "extra text");
    }
    if (g_op_count >= XGRID_CHEAT_MAX_OPS) {
        return cheat_fail(error, error_size, "too many code lines");
    }

    g_array_append_val(cheat->ops, op);
    g_op_count++;
    cheat->depth = depth;
    cheat->done_generation = 0;
    return true;
}

static void cheat_clear_state(XGridCheat *cheat)
{
    g_free(cheat->name);
    cheat->name = NULL;
    if (cheat->ops != NULL) {
        g_array_free(cheat->ops, TRUE);
        cheat->ops = NULL;
    }
}

void xgrid_cheats_reset(void)
{
    for (int i = 0; i < g_cheat_count; i++) {
        cheat_clear_state(&g_cheats[i]);
    }
    memset(g_cheats, 0, sizeof(g_cheats));
    g_cheat_count = 0;
    g_op_count = 0;
    qatomic_set(&g_has_enabled, 0);
}

static void cheat_update_hint(void)
{
    int enabled = 0;
    for (int i = 0; i < g_cheat_count; i++) {
        enabled += g_cheats[i].enabled;
    }
    qatomic_set(&g_has_enabled, enabled > 0);
}

int xgrid_cheat_add(const char *name, bool enabled, bool once)
{
    if (g_cheat_count >= XGRID_CHEAT_MAX) {
        return -1;
    }

    XGridCheat *cheat = &g_cheats[g_cheat_count];
    memset(cheat, 0, sizeof(*cheat));
    cheat->name = g_strdup(name != NULL && name[0] != '\0' ? name : "cheat");
    cheat->enabled = enabled;
    cheat->once = once;
    cheat->generation = enabled ? 1 : 0;
    cheat->ops = g_array_new(FALSE, FALSE, sizeof(XGridCheatOp));
    g_cheat_count++;
    cheat_update_hint();
    return g_cheat_count - 1;
}

bool xgrid_cheat_add_line(int index, const char *line, char *error,
                          size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (index < 0 || index >= g_cheat_count) {
        return cheat_fail(error, error_size, "no such cheat");
    }
    return cheat_line_parse(&g_cheats[index], line, error, error_size);
}

void xgrid_cheat_set_enabled(int index, bool enabled)
{
    if (index < 0 || index >= g_cheat_count) {
        return;
    }
    XGridCheat *cheat = &g_cheats[index];
    if (cheat->enabled == enabled) {
        return;
    }
    if (enabled) {
        __atomic_fetch_add(&cheat->generation, 1, __ATOMIC_ACQ_REL);
    }
    cheat->enabled = enabled;
    cheat_update_hint();
}

bool xgrid_cheat_enabled(int index)
{
    return index >= 0 && index < g_cheat_count && g_cheats[index].enabled;
}

int xgrid_cheat_count(void)
{
    return g_cheat_count;
}

const char *xgrid_cheat_name(int index)
{
    return index >= 0 && index < g_cheat_count ? g_cheats[index].name : "";
}

uint64_t xgrid_cheat_misses(int index)
{
    return index >= 0 && index < g_cheat_count ? g_cheats[index].misses : 0;
}

bool xgrid_cheats_has_enabled(void)
{
    return qatomic_read(&g_has_enabled) != 0;
}

static bool cheat_resolve(const XGridCheatMem *mem,
                          const XGridCheatAddress *address, uint32_t *result)
{
    uint32_t value = address->base;

    for (unsigned i = 0; i < address->steps; i++) {
        uint8_t bytes[4];
        if (!mem->read(mem->opaque, value, bytes, sizeof(bytes))) {
            return false;
        }
        uint32_t pointer = (uint32_t)bytes[0] | ((uint32_t)bytes[1] << 8) |
                           ((uint32_t)bytes[2] << 16) |
                           ((uint32_t)bytes[3] << 24);
        if (pointer == 0) {
            return false;
        }
        value = pointer + (uint32_t)address->offset[i];
    }
    *result = value;
    return true;
}

static uint32_t cheat_load_value(const uint8_t *bytes, unsigned width)
{
    uint32_t value = 0;
    for (unsigned i = 0; i < width; i++) {
        value |= (uint32_t)bytes[i] << (8 * i);
    }
    return value;
}

static bool cheat_compare(const XGridCheatOp *op, uint32_t current)
{
    if (op->is_float) {
        float a;
        float b;
        memcpy(&a, &current, sizeof(a));
        memcpy(&b, &op->value, sizeof(b));
        switch (op->comparison) {
        case CHEAT_CMP_EQ:
            return a == b;
        case CHEAT_CMP_NE:
            return a != b;
        case CHEAT_CMP_LT:
            return a < b;
        case CHEAT_CMP_GT:
            return a > b;
        case CHEAT_CMP_LE:
            return a <= b;
        default:
            return a >= b;
        }
    }

    switch (op->comparison) {
    case CHEAT_CMP_EQ:
        return current == op->value;
    case CHEAT_CMP_NE:
        return current != op->value;
    case CHEAT_CMP_LT:
        return current < op->value;
    case CHEAT_CMP_GT:
        return current > op->value;
    case CHEAT_CMP_LE:
        return current <= op->value;
    case CHEAT_CMP_GE:
        return current >= op->value;
    default:
        return (current & op->value) == op->value;
    }
}

static unsigned cheat_run_one(XGridCheat *cheat, const XGridCheatMem *mem)
{
    struct {
        bool outer;
        bool taken;
    } stack[XGRID_CHEAT_DEPTH_MAX];
    unsigned depth = 0;
    bool active = true;
    unsigned written = 0;

    for (guint i = 0; i < cheat->ops->len; i++) {
        const XGridCheatOp *op = &g_array_index(cheat->ops, XGridCheatOp, i);
        switch (op->kind) {
        case CHEAT_OP_IF: {
            bool taken = false;
            if (depth >= XGRID_CHEAT_DEPTH_MAX) {
                return written;
            }
            if (active) {
                uint32_t address;
                uint8_t bytes[4];
                if (cheat_resolve(mem, &op->address, &address) &&
                    mem->read(mem->opaque, address, bytes, op->width)) {
                    taken =
                        cheat_compare(op, cheat_load_value(bytes, op->width));
                } else {
                    cheat->misses++;
                }
            }
            stack[depth].outer = active;
            stack[depth].taken = taken;
            depth++;
            active = active && taken;
            break;
        }
        case CHEAT_OP_ELSE:
            if (depth > 0) {
                active = stack[depth - 1].outer && !stack[depth - 1].taken;
            }
            break;
        case CHEAT_OP_END:
            if (depth > 0) {
                active = stack[--depth].outer;
            }
            break;
        default: {
            if (!active) {
                break;
            }
            uint32_t address;
            uint8_t current[4];
            uint8_t next[4];
            for (unsigned k = 0; k < op->width; k++) {
                next[k] = (uint8_t)(op->value >> (8 * k));
            }
            if (!cheat_resolve(mem, &op->address, &address) ||
                !mem->read(mem->opaque, address, current, op->width)) {
                cheat->misses++;
                break;
            }
            if (memcmp(current, next, op->width) != 0) {
                if (mem->write(mem->opaque, address, next, op->width)) {
                    written += op->width;
                } else {
                    cheat->misses++;
                }
            }
            break;
        }
        }
    }
    return written;
}

unsigned xgrid_cheats_run(const XGridCheatMem *mem)
{
    unsigned written = 0;

    if (mem == NULL || mem->read == NULL || mem->write == NULL) {
        return 0;
    }

    for (int i = 0; i < g_cheat_count; i++) {
        XGridCheat *cheat = &g_cheats[i];
        if (!cheat->enabled) {
            continue;
        }
        uint64_t generation =
            __atomic_load_n(&cheat->generation, __ATOMIC_ACQUIRE);
        if (cheat->once && cheat->done_generation == generation) {
            continue;
        }
        uint64_t misses_before = cheat->misses;
        written += cheat_run_one(cheat, mem);
        if (cheat->misses == misses_before) {
            cheat->done_generation = generation;
        }
    }
    return written;
}
