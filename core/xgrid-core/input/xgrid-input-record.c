/*
 * XGrid core-side input recording and replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-input-record.h. The file format is deliberately small and stable:
 *
 *   header, 64 bytes
 *     uint32 magic         XGRID_INPUT_RECORD_MAGIC ("XGIR")
 *     uint16 version       1
 *     uint16 header size   64
 *     uint32 pad count     4
 *     uint32 entry size    144
 *     uint64 start frame   guest frame at record start
 *     uint32 title id      running XBE title ID, or 0
 *     uint32 reserved      zero
 *     uint8  reserved[32]  zero
 *
 *   samples, 144 bytes each, in nondecreasing virtual-time order
 *     uint64 offset        nanoseconds from record start
 *     uint64 frame         guest frame number
 *     uint8  pads[4][32]   the 32-byte shell-to-core part of each XGDI record
 *
 * Only a changed pad sample is written, so a long idle recording stays small.
 * The sequence word in each 32-byte pad record is stored as zero because it is
 * a shell update counter, not input state.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/timer.h"
#include "hw/xbox/nv2a/debug.h"

#include <errno.h>
#include <stdarg.h>

#include "xgrid-input.h"
#include "xgrid-input-record.h"

#define XGRID_INPUT_RECORD_PAD_BYTES XGRID_INPUT_INPUT

_Static_assert(XGRID_INPUT_RECORD_HEADER_SIZE == 64,
               "input recording header layout");
_Static_assert(XGRID_INPUT_RECORD_ENTRY_SIZE == 144,
               "input recording sample layout");

/* Recordings can contain controller input; keep them owner-only on POSIX. */
static FILE *input_record_open(const char *path)
{
    int fd = qemu_open_old(path, O_WRONLY | O_CREAT | O_TRUNC | O_BINARY, 0600);
    if (fd < 0) {
        return NULL;
    }

    FILE *file = fdopen(fd, "wb");
    if (file == NULL) {
        close(fd);
    }
    return file;
}
_Static_assert(XGRID_INPUT_RECORD_PADS == 4, "input recording pad count");

G_LOCK_DEFINE_STATIC(g_input_record_lock);

static FILE *g_record_file;
static bool g_record_active;
static int64_t g_record_base_ns;
static uint64_t g_record_last_offset;
static uint64_t g_record_entries;
static uint8_t g_record_pads[XGRID_INPUT_RECORD_PADS]
                            [XGRID_INPUT_RECORD_PAD_BYTES];

static FILE *g_play_file;
static bool g_play_active;
static bool g_play_finished;
static int64_t g_play_base_ns;
static uint64_t g_play_last_offset;
static uint64_t g_play_frame;
static uint8_t g_play_current[XGRID_INPUT_RECORD_ENTRY_SIZE];
static uint8_t g_play_next[XGRID_INPUT_RECORD_ENTRY_SIZE];
static bool g_play_next_valid;

static char g_input_record_error[512];

static void put_u16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put_u32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static void put_u64(uint8_t *p, uint64_t value)
{
    put_u32(p, (uint32_t)value);
    put_u32(p + 4, (uint32_t)(value >> 32));
}

static uint16_t get_u16(const uint8_t *p)
{
    return (uint16_t)(p[0] | ((uint16_t)p[1] << 8));
}

static uint32_t get_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint64_t get_u64(const uint8_t *p)
{
    return (uint64_t)get_u32(p) | ((uint64_t)get_u32(p + 4) << 32);
}

static void input_record_set_error(const char *format, ...) G_GNUC_PRINTF(1, 2);

static void input_record_set_error(const char *format, ...)
{
    va_list args;

    va_start(args, format);
    vsnprintf(g_input_record_error, sizeof(g_input_record_error), format, args);
    va_end(args);
}

static void input_record_clear_error(void)
{
    g_input_record_error[0] = '\0';
}

static uint64_t input_record_elapsed(int64_t base)
{
    int64_t now = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);

    if (now <= base) {
        return 0;
    }
    return (uint64_t)(now - base);
}

static void input_record_encode_pad(uint8_t *pad, uint32_t buttons, int32_t lx,
                                    int32_t ly, int32_t rx, int32_t ry,
                                    int32_t lt, int32_t rt)
{
    put_u32(pad, buttons);
    put_u32(pad + 4, (uint32_t)lx);
    put_u32(pad + 8, (uint32_t)ly);
    put_u32(pad + 12, (uint32_t)rx);
    put_u32(pad + 16, (uint32_t)ry);
    put_u32(pad + 20, (uint32_t)lt);
    put_u32(pad + 24, (uint32_t)rt);
    put_u32(pad + 28, 0);
}

static bool input_record_write_sample_locked(void)
{
    uint8_t entry[XGRID_INPUT_RECORD_ENTRY_SIZE];
    uint64_t offset = input_record_elapsed(g_record_base_ns);
    uint64_t frame = qatomic_read(&g_nv2a_stats.frame_count);

    if (offset < g_record_last_offset) {
        offset = g_record_last_offset;
    }

    memset(entry, 0, sizeof(entry));
    put_u64(entry, offset);
    put_u64(entry + 8, frame);
    memcpy(entry + 16, g_record_pads, sizeof(g_record_pads));

    if (fwrite(entry, 1, sizeof(entry), g_record_file) != sizeof(entry)) {
        input_record_set_error("The input recording could not be written: %s",
                               strerror(errno));
        fclose(g_record_file);
        g_record_file = NULL;
        g_record_active = false;
        return false;
    }

    g_record_last_offset = offset;
    g_record_entries++;
    return true;
}

bool xgrid_input_record_start(const char *path, uint32_t title_id)
{
    uint8_t header[XGRID_INPUT_RECORD_HEADER_SIZE];
    FILE *file;
    uint64_t frame;

    if (path == NULL || path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_LOCK(g_input_record_lock);

    if (g_record_active || g_play_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    file = input_record_open(path);
    if (file == NULL) {
        input_record_set_error("Cannot open the input recording: %s",
                               strerror(errno));
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    frame = qatomic_read(&g_nv2a_stats.frame_count);
    memset(header, 0, sizeof(header));
    put_u32(header, XGRID_INPUT_RECORD_MAGIC);
    put_u16(header + 4, XGRID_INPUT_RECORD_VERSION);
    put_u16(header + 6, XGRID_INPUT_RECORD_HEADER_SIZE);
    put_u32(header + 8, XGRID_INPUT_RECORD_PADS);
    put_u32(header + 12, XGRID_INPUT_RECORD_ENTRY_SIZE);
    put_u64(header + 16, frame);
    put_u32(header + 24, title_id);

    if (fwrite(header, 1, sizeof(header), file) != sizeof(header)) {
        input_record_set_error(
            "The input recording header could not be written: %s",
            strerror(errno));
        fclose(file);
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    g_record_file = file;
    g_record_active = true;
    g_record_base_ns = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);
    g_record_last_offset = 0;
    g_record_entries = 0;
    memset(g_record_pads, 0, sizeof(g_record_pads));
    input_record_clear_error();

    if (!input_record_write_sample_locked()) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_UNLOCK(g_input_record_lock);
    return true;
}

void xgrid_input_record_stop(void)
{
    G_LOCK(g_input_record_lock);
    if (g_record_file != NULL) {
        if (fflush(g_record_file) != 0) {
            input_record_set_error(
                "The input recording could not be finalized: %s",
                strerror(errno));
        }
        fclose(g_record_file);
        g_record_file = NULL;
    }
    g_record_active = false;
    G_UNLOCK(g_input_record_lock);
}

bool xgrid_input_record_active(void)
{
    bool active;

    G_LOCK(g_input_record_lock);
    active = g_record_active;
    G_UNLOCK(g_input_record_lock);
    return active;
}

uint64_t xgrid_input_record_entries(void)
{
    uint64_t entries;

    G_LOCK(g_input_record_lock);
    entries = g_record_entries;
    G_UNLOCK(g_input_record_lock);
    return entries;
}

void xgrid_input_record_observe(int pad, uint32_t buttons, int32_t lx,
                                int32_t ly, int32_t rx, int32_t ry, int32_t lt,
                                int32_t rt)
{
    uint8_t candidate[XGRID_INPUT_RECORD_PAD_BYTES];

    if (pad < 0 || pad >= XGRID_INPUT_RECORD_PADS) {
        return;
    }

    input_record_encode_pad(candidate, buttons, lx, ly, rx, ry, lt, rt);

    G_LOCK(g_input_record_lock);
    if (!g_record_active) {
        G_UNLOCK(g_input_record_lock);
        return;
    }

    if (memcmp(g_record_pads[pad], candidate, sizeof(candidate)) != 0) {
        memcpy(g_record_pads[pad], candidate, sizeof(candidate));
        input_record_write_sample_locked();
    }
    G_UNLOCK(g_input_record_lock);
}

static int input_record_read_sample_locked(uint8_t *entry)
{
    size_t got = fread(entry, 1, XGRID_INPUT_RECORD_ENTRY_SIZE, g_play_file);

    if (got == XGRID_INPUT_RECORD_ENTRY_SIZE) {
        return 1;
    }
    if (got == 0) {
        return 0;
    }

    input_record_set_error(
        "The input recording ends in the middle of a sample.");
    return -1;
}

bool xgrid_input_play_start(const char *path)
{
    uint8_t header[XGRID_INPUT_RECORD_HEADER_SIZE];
    FILE *file;
    int next;

    if (path == NULL || path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_LOCK(g_input_record_lock);

    if (g_record_active || g_play_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    file = fopen(path, "rb");
    if (file == NULL) {
        input_record_set_error("Cannot open the input recording: %s",
                               strerror(errno));
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    if (fread(header, 1, sizeof(header), file) != sizeof(header)) {
        input_record_set_error("The input recording header is truncated.");
        fclose(file);
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    if (get_u32(header) != XGRID_INPUT_RECORD_MAGIC ||
        get_u16(header + 4) != XGRID_INPUT_RECORD_VERSION ||
        get_u16(header + 6) != XGRID_INPUT_RECORD_HEADER_SIZE ||
        get_u32(header + 8) != XGRID_INPUT_RECORD_PADS ||
        get_u32(header + 12) != XGRID_INPUT_RECORD_ENTRY_SIZE) {
        input_record_set_error(
            "The file is not an XGrid input recording this build can read.");
        fclose(file);
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    g_play_file = file;
    input_record_clear_error();
    if (input_record_read_sample_locked(g_play_current) != 1) {
        if (g_input_record_error[0] == '\0') {
            input_record_set_error("The input recording has no samples.");
        }
        fclose(file);
        g_play_file = NULL;
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    next = input_record_read_sample_locked(g_play_next);
    if (next < 0) {
        fclose(file);
        g_play_file = NULL;
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    g_play_next_valid = next > 0;
    g_play_active = true;
    g_play_finished = next == 0;
    g_play_base_ns = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);
    g_play_last_offset = get_u64(g_play_current);
    g_play_frame = get_u64(g_play_current + 8);
    input_record_clear_error();

    G_UNLOCK(g_input_record_lock);
    return true;
}

void xgrid_input_play_stop(void)
{
    G_LOCK(g_input_record_lock);
    if (g_play_file != NULL) {
        fclose(g_play_file);
        g_play_file = NULL;
    }
    g_play_active = false;
    g_play_finished = false;
    g_play_next_valid = false;
    G_UNLOCK(g_input_record_lock);
}

int xgrid_input_play_state(void)
{
    int state = XGRID_INPUT_PLAY_IDLE;

    G_LOCK(g_input_record_lock);
    if (g_play_active) {
        state = g_play_finished ? XGRID_INPUT_PLAY_FINISHED :
                                  XGRID_INPUT_PLAY_ACTIVE;
    }
    G_UNLOCK(g_input_record_lock);
    return state;
}

uint64_t xgrid_input_play_frame(void)
{
    uint64_t frame;

    G_LOCK(g_input_record_lock);
    frame = g_play_frame;
    G_UNLOCK(g_input_record_lock);
    return frame;
}

bool xgrid_input_play_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                           int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt)
{
    const uint8_t *sample;
    uint64_t elapsed;
    bool active;

    if (pad < 0 || pad >= XGRID_INPUT_RECORD_PADS) {
        return false;
    }

    G_LOCK(g_input_record_lock);
    active = g_play_active;
    if (!active) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    elapsed = input_record_elapsed(g_play_base_ns);
    while (g_play_next_valid) {
        uint64_t offset = get_u64(g_play_next);
        int next;

        if (offset > elapsed) {
            break;
        }

        if (offset < g_play_last_offset) {
            input_record_set_error(
                "The input recording's sample times go backwards.");
            g_play_next_valid = false;
            g_play_finished = true;
            break;
        }

        memcpy(g_play_current, g_play_next, sizeof(g_play_current));
        g_play_last_offset = offset;
        g_play_frame = get_u64(g_play_current + 8);

        next = input_record_read_sample_locked(g_play_next);
        if (next <= 0) {
            g_play_next_valid = false;
            g_play_finished = true;
        }
    }

    if (!g_play_next_valid) {
        g_play_finished = true;
    }

    sample = g_play_current + 16 + (size_t)pad * XGRID_INPUT_RECORD_PAD_BYTES;
    if (buttons != NULL) {
        *buttons = get_u32(sample);
    }
    if (lx != NULL) {
        *lx = (int32_t)get_u32(sample + 4);
    }
    if (ly != NULL) {
        *ly = (int32_t)get_u32(sample + 8);
    }
    if (rx != NULL) {
        *rx = (int32_t)get_u32(sample + 12);
    }
    if (ry != NULL) {
        *ry = (int32_t)get_u32(sample + 16);
    }
    if (lt != NULL) {
        *lt = (int32_t)get_u32(sample + 20);
    }
    if (rt != NULL) {
        *rt = (int32_t)get_u32(sample + 24);
    }

    G_UNLOCK(g_input_record_lock);
    return true;
}

const char *xgrid_input_record_error(void)
{
    static char copy[sizeof(g_input_record_error)];

    G_LOCK(g_input_record_lock);
    memcpy(copy, g_input_record_error, sizeof(copy));
    G_UNLOCK(g_input_record_lock);
    return copy;
}
