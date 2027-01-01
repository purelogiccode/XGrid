/*
 * XGrid core-side input recording and replay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-input-record.h. The file format is deliberately small and stable:
 *
 *   header, 128 bytes (version 2; version 1 headers are 64 bytes)
 *     uint32 magic         XGRID_INPUT_RECORD_MAGIC ("XGIR")
 *     uint16 version       2
 *     uint16 header size   128
 *     uint32 pad count     4
 *     uint32 entry size    144
 *     uint64 start frame   guest frame at record start
 *     uint32 title id      running XBE title ID, or 0
 *     uint32 flags         zero
 *     uint32 state hash    FNV-1a of guest RAM at record start, or 0
 *     uint32 reserved      zero
 *     char   core version  16 bytes, null padded
 *     char   core commit   48 bytes, null padded
 *     uint64 end frame     guest frame at record stop
 *     uint64 end offset    virtual-time offset at record stop
 *     uint8  reserved[8]   zero
 *
 *   samples, 144 bytes each, in nondecreasing guest-frame order
 *     uint64 offset        nanoseconds from record start (timeline display)
 *     uint64 frame         guest frame number
 *     uint8  pads[4][32]   the seven pad words plus a zero word per port
 *
 * Only a changed pad sample is written, so a long idle recording stays small.
 * The sequence word in each 32-byte pad record is stored as zero because it is
 * a shell update counter, not input state. Replay applies samples at the same
 * guest frames relative to the start state; the virtual-time offset is kept
 * for timeline display but does not drive playback.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/timer.h"
#include "hw/xbox/nv2a/debug.h"
#include "system/runstate.h"
#include "xemu-version.h"

#include <errno.h>
#include <stdarg.h>

#include "xgrid-input.h"
#include "xgrid-input-state.h"
#include "xgrid-input-record.h"
#include "../abi/xgrid-core-internal.h"
#include "../memory/xgrid-memory.h"

#define XGRID_INPUT_RECORD_END_FRAME_OFFSET 104u
#define XGRID_INPUT_RECORD_END_OFFSET_OFFSET 112u

_Static_assert(XGRID_INPUT_RECORD_HEADER_SIZE == 128,
               "input recording header layout");
_Static_assert(XGRID_INPUT_RECORD_LEGACY_HEADER_SIZE == 64,
               "legacy input recording header layout");
_Static_assert(XGRID_INPUT_RECORD_ENTRY_SIZE == 144,
               "input recording sample layout");
_Static_assert(XGRID_INPUT_RECORD_PADS == 4, "input recording pad count");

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

G_LOCK_DEFINE_STATIC(g_input_record_lock);

static FILE *g_record_file;
static bool g_record_active;
static int64_t g_record_base_ns;
static uint64_t g_record_last_offset;
static uint64_t g_record_entries;
static uint64_t g_record_start_frame;
static uint8_t g_record_pads[XGRID_INPUT_RECORD_PADS]
                            [XGRID_INPUT_RECORD_PAD_BYTES];

static FILE *g_play_file;
static bool g_play_active;
static bool g_play_finished;
static int64_t g_play_base_ns;
static uint64_t g_play_last_offset;
static uint64_t g_play_frame;
static uint64_t g_play_base_frame;
static uint64_t g_play_start_frame;
static uint8_t g_play_current[XGRID_INPUT_RECORD_ENTRY_SIZE];
static uint8_t g_play_next[XGRID_INPUT_RECORD_ENTRY_SIZE];
static bool g_play_next_valid;

static bool g_rerecord_active;
static bool g_rerecord_switched;
static char *g_rerecord_path;
static uint32_t g_rerecord_title_id;
static uint64_t g_rerecord_target_frame;
static bool g_play_stop_active;
static uint64_t g_play_stop_frame;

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

static void input_record_copy_text(uint8_t *destination, size_t size,
                                   const char *text)
{
    size_t length = text != NULL ? strlen(text) : 0;

    if (length >= size) {
        length = size - 1;
    }
    memset(destination, 0, size);
    if (length > 0) {
        memcpy(destination, text, length);
    }
}

static void input_record_read_text(const uint8_t *source, size_t size,
                                   char *destination)
{
    memcpy(destination, source, size);
    destination[size - 1] = '\0';
}

static uint32_t input_record_state_hash(void)
{
    uint32_t ram_size = xgrid_memory_size();
    uint32_t hash = 0;

    if (ram_size != 0 && xgrid_memory_hash(0, ram_size, &hash) != 0) {
        hash = 0;
    }
    return hash;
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

static void input_record_seed_pads_locked(void)
{
    uint32_t values[8];

    for (int pad = 0; pad < XGRID_INPUT_RECORD_PADS; pad++) {
        if (xgrid_input_state_read(pad, values, NULL)) {
            input_record_encode_pad(g_record_pads[pad], values[0],
                                    (int32_t)values[1], (int32_t)values[2],
                                    (int32_t)values[3], (int32_t)values[4],
                                    (int32_t)values[5], (int32_t)values[6]);
        }
    }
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

static void input_record_write_header(uint8_t *header, uint32_t title_id,
                                      uint32_t state_hash,
                                      uint64_t start_frame)
{
    memset(header, 0, XGRID_INPUT_RECORD_HEADER_SIZE);
    put_u32(header, XGRID_INPUT_RECORD_MAGIC);
    put_u16(header + 4, XGRID_INPUT_RECORD_VERSION);
    put_u16(header + 6, XGRID_INPUT_RECORD_HEADER_SIZE);
    put_u32(header + 8, XGRID_INPUT_RECORD_PADS);
    put_u32(header + 12, XGRID_INPUT_RECORD_ENTRY_SIZE);
    put_u64(header + 16, start_frame);
    put_u32(header + 24, title_id);
    put_u32(header + 28, 0);
    put_u32(header + 32, state_hash);
    put_u32(header + 36, 0);
    input_record_copy_text(header + 40, XGRID_INPUT_RECORD_CORE_VERSION_SIZE,
                           xemu_version);
    input_record_copy_text(header + 56, XGRID_INPUT_RECORD_CORE_COMMIT_SIZE,
                           xemu_commit);
    put_u64(header + XGRID_INPUT_RECORD_END_FRAME_OFFSET, start_frame);
    put_u64(header + XGRID_INPUT_RECORD_END_OFFSET_OFFSET, 0);
}

static bool input_record_begin_locked(const char *path, uint32_t title_id,
                                      uint32_t state_hash, uint64_t start_frame,
                                      const uint8_t *seed_pads)
{
    uint8_t header[XGRID_INPUT_RECORD_HEADER_SIZE];
    FILE *file;

    file = input_record_open(path);
    if (file == NULL) {
        input_record_set_error("Cannot open the input recording: %s",
                               strerror(errno));
        return false;
    }

    input_record_write_header(header, title_id, state_hash, start_frame);
    if (fwrite(header, 1, sizeof(header), file) != sizeof(header)) {
        input_record_set_error(
            "The input recording header could not be written: %s",
            strerror(errno));
        fclose(file);
        return false;
    }

    g_record_file = file;
    g_record_active = true;
    g_record_start_frame = start_frame;
    g_record_base_ns = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);
    g_record_last_offset = 0;
    g_record_entries = 0;
    memset(g_record_pads, 0, sizeof(g_record_pads));
    if (seed_pads != NULL) {
        memcpy(g_record_pads, seed_pads, sizeof(g_record_pads));
    } else {
        input_record_seed_pads_locked();
    }

    if (!input_record_write_sample_locked()) {
        return false;
    }
    return true;
}

bool xgrid_input_record_start(const char *path, uint32_t title_id)
{
    uint32_t state_hash;
    uint64_t frame;

    if (path == NULL || path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    state_hash = input_record_state_hash();

    G_LOCK(g_input_record_lock);

    if (g_record_active || g_play_active || g_rerecord_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    frame = qatomic_read(&g_nv2a_stats.frame_count);
    input_record_clear_error();
    if (!input_record_begin_locked(path, title_id, state_hash, frame, NULL)) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_UNLOCK(g_input_record_lock);
    return true;
}

static void input_record_patch_end_locked(void)
{
    uint8_t tail[16];
    uint64_t end_frame;
    uint64_t end_offset;

    if (g_record_file == NULL) {
        return;
    }

    end_frame = qatomic_read(&g_nv2a_stats.frame_count);
    if (end_frame < g_record_start_frame) {
        end_frame = g_record_start_frame;
    }
    end_offset = input_record_elapsed(g_record_base_ns);
    if (end_offset < g_record_last_offset) {
        end_offset = g_record_last_offset;
    }

    put_u64(tail, end_frame);
    put_u64(tail + 8, end_offset);
    if (fseek(g_record_file, XGRID_INPUT_RECORD_END_FRAME_OFFSET, SEEK_SET) !=
            0 ||
        fwrite(tail, 1, sizeof(tail), g_record_file) != sizeof(tail)) {
        input_record_set_error(
            "The input recording header could not be finalized: %s",
            strerror(errno));
    }
    if (fflush(g_record_file) != 0) {
        input_record_set_error("The input recording could not be finalized: %s",
                               strerror(errno));
    }
    fclose(g_record_file);
    g_record_file = NULL;
}

static void input_record_close_play_locked(void)
{
    if (g_play_file != NULL) {
        fclose(g_play_file);
        g_play_file = NULL;
    }
    g_play_active = false;
    g_play_finished = false;
    g_play_next_valid = false;
    g_play_stop_active = false;
    g_play_stop_frame = 0;
}

static void input_record_clear_rerecord_locked(bool stop_replay)
{
    if (stop_replay) {
        input_record_close_play_locked();
    }
    g_free(g_rerecord_path);
    g_rerecord_path = NULL;
    g_rerecord_active = false;
    g_rerecord_switched = false;
    g_rerecord_target_frame = 0;
}

void xgrid_input_record_stop(void)
{
    G_LOCK(g_input_record_lock);
    if (g_rerecord_active) {
        input_record_clear_rerecord_locked(true);
    }
    input_record_patch_end_locked();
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

static bool input_play_start_locked(const char *path, uint32_t title_id)
{
    uint8_t header[XGRID_INPUT_RECORD_HEADER_SIZE];
    uint8_t prefix[16];
    unsigned int version;
    unsigned int header_size;
    FILE *file;
    int next;

    file = fopen(path, "rb");
    if (file == NULL) {
        input_record_set_error("Cannot open the input recording: %s",
                               strerror(errno));
        return false;
    }

    if (fread(prefix, 1, sizeof(prefix), file) != sizeof(prefix)) {
        input_record_set_error("The input recording header is truncated.");
        fclose(file);
        return false;
    }

    version = get_u16(prefix + 4);
    header_size = get_u16(prefix + 6);
    if (get_u32(prefix) != XGRID_INPUT_RECORD_MAGIC ||
        !((version == XGRID_INPUT_RECORD_LEGACY_VERSION &&
           header_size == XGRID_INPUT_RECORD_LEGACY_HEADER_SIZE) ||
          (version == XGRID_INPUT_RECORD_VERSION &&
           header_size == XGRID_INPUT_RECORD_HEADER_SIZE)) ||
        get_u32(prefix + 8) != XGRID_INPUT_RECORD_PADS ||
        get_u32(prefix + 12) != XGRID_INPUT_RECORD_ENTRY_SIZE) {
        input_record_set_error(
            "The file is not an XGrid input recording this build can read.");
        fclose(file);
        return false;
    }

    memcpy(header, prefix, sizeof(prefix));
    if (fread(header + sizeof(prefix), 1,
              header_size - sizeof(prefix), file) !=
        header_size - sizeof(prefix)) {
        input_record_set_error("The input recording header is truncated.");
        fclose(file);
        return false;
    }

    if (version == XGRID_INPUT_RECORD_VERSION) {
        char core_version[XGRID_INPUT_RECORD_CORE_VERSION_SIZE];
        char core_commit[XGRID_INPUT_RECORD_CORE_COMMIT_SIZE];
        uint32_t saved_title = get_u32(header + 24);
        uint32_t state_hash = get_u32(header + 32);

        input_record_read_text(header + 40,
                               XGRID_INPUT_RECORD_CORE_VERSION_SIZE,
                               core_version);
        input_record_read_text(header + 56,
                               XGRID_INPUT_RECORD_CORE_COMMIT_SIZE,
                               core_commit);
        if (core_version[0] != '\0' &&
            strcmp(core_version, xemu_version) != 0) {
            input_record_set_error(
                "The input recording was written by core %s; this core is %s.",
                core_version, xemu_version);
            fclose(file);
            return false;
        }
        if (core_commit[0] != '\0' && strcmp(core_commit, xemu_commit) != 0) {
            input_record_set_error(
                "The input recording was written by another core build (%s); this core build is %s.",
                core_commit, xemu_commit);
            fclose(file);
            return false;
        }
        if (saved_title != 0 && title_id != 0 && saved_title != title_id) {
            input_record_set_error(
                "The input recording belongs to title %08x; the running title is %08x.",
                saved_title, title_id);
            fclose(file);
            return false;
        }
        if (state_hash != 0) {
            uint32_t current_hash = input_record_state_hash();
            if (current_hash != state_hash) {
                input_record_set_error(
                    "The current machine state does not match this input recording's save state.");
                fclose(file);
                return false;
            }
        }
    }

    g_play_file = file;
    input_record_clear_error();
    if (input_record_read_sample_locked(g_play_current) != 1) {
        if (g_input_record_error[0] == '\0') {
            input_record_set_error("The input recording has no samples.");
        }
        fclose(file);
        g_play_file = NULL;
        return false;
    }

    next = input_record_read_sample_locked(g_play_next);
    if (next < 0) {
        fclose(file);
        g_play_file = NULL;
        return false;
    }

    g_play_next_valid = next > 0;
    g_play_active = true;
    g_play_finished = next == 0;
    g_play_base_ns = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);
    g_play_base_frame = qatomic_read(&g_nv2a_stats.frame_count);
    g_play_start_frame = get_u64(header + 16);
    g_play_last_offset = get_u64(g_play_current);
    g_play_frame = get_u64(g_play_current + 8);
    g_play_stop_active = false;
    g_play_stop_frame = 0;
    input_record_clear_error();
    return true;
}

/*
 * Input timing is frame-based so a replay is independent of host speed and
 * fast-forward. The recording stores absolute guest frame numbers; they are
 * mapped onto frames elapsed since replay started.
 */
static uint64_t input_play_elapsed_frames(void)
{
    uint64_t current = qatomic_read(&g_nv2a_stats.frame_count);

    return current >= g_play_base_frame ? current - g_play_base_frame : 0;
}

static uint64_t input_play_sample_frame(const uint8_t *sample)
{
    uint64_t frame = get_u64(sample + 8);

    return frame >= g_play_start_frame ? frame - g_play_start_frame : 0;
}

bool xgrid_input_play_start(const char *path, uint32_t title_id)
{
    if (path == NULL || path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_LOCK(g_input_record_lock);

    if (g_record_active || g_play_active || g_rerecord_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    if (!input_play_start_locked(path, title_id)) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_UNLOCK(g_input_record_lock);
    return true;
}

static void input_rerecord_switch_locked(void)
{
    uint64_t frame;
    uint8_t seed_pads[XGRID_INPUT_RECORD_PADS][XGRID_INPUT_RECORD_PAD_BYTES];

    memcpy(seed_pads, g_play_current + 16, sizeof(seed_pads));
    input_record_close_play_locked();
    frame = qatomic_read(&g_nv2a_stats.frame_count);
    input_record_clear_error();
    if (!input_record_begin_locked(g_rerecord_path, g_rerecord_title_id, 0,
                                   frame, seed_pads[0])) {
        input_record_clear_rerecord_locked(false);
        return;
    }
    g_rerecord_switched = true;
}

bool xgrid_input_play_until(const char *path, uint32_t title_id,
                            uint64_t stop_frame)
{
    if (path == NULL || path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_LOCK(g_input_record_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }
    if (!input_play_start_locked(path, title_id)) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    g_play_stop_active = true;
    g_play_stop_frame = stop_frame;
    G_UNLOCK(g_input_record_lock);
    return true;
}

void xgrid_input_rerecord_tick(void)
{
    bool pause_machine = false;
    bool running = false;

    G_LOCK(g_input_record_lock);
    if (g_play_active || g_rerecord_active) {
        running = runstate_is_running();
    }
    if (running && g_play_active && g_play_stop_active) {
        if (input_play_elapsed_frames() >= g_play_stop_frame) {
            input_record_close_play_locked();
            pause_machine = true;
        }
    }
    if (running && g_rerecord_active && !g_rerecord_switched &&
        g_play_active) {
        if (input_play_elapsed_frames() >= g_rerecord_target_frame) {
            input_rerecord_switch_locked();
            if (g_rerecord_switched) {
                pause_machine = true;
            }
        }
    }
    G_UNLOCK(g_input_record_lock);

    if (pause_machine) {
        (void)xgrid_internal_set_paused(1);
    }
}

bool xgrid_input_rerecord_start(const char *old_path, const char *new_path,
                                uint64_t target_frame, uint32_t title_id)
{
    if (old_path == NULL || old_path[0] == '\0' || new_path == NULL ||
        new_path[0] == '\0') {
        G_LOCK(g_input_record_lock);
        input_record_set_error("The input recording path is empty.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    G_LOCK(g_input_record_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_record_set_error(
            "Stop the current input recording or replay first.");
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    if (!input_play_start_locked(old_path, title_id)) {
        G_UNLOCK(g_input_record_lock);
        return false;
    }

    g_rerecord_active = true;
    g_rerecord_switched = false;
    g_rerecord_path = g_strdup(new_path);
    if (g_rerecord_path == NULL) {
        input_record_set_error("Out of memory.");
        input_record_clear_rerecord_locked(true);
        G_UNLOCK(g_input_record_lock);
        return false;
    }
    g_rerecord_title_id = title_id;
    g_rerecord_target_frame = target_frame;
    if (target_frame == 0) {
        input_rerecord_switch_locked();
        if (!g_rerecord_active) {
            G_UNLOCK(g_input_record_lock);
            return false;
        }
    }
    G_UNLOCK(g_input_record_lock);
    return true;
}

void xgrid_input_play_stop(void)
{
    G_LOCK(g_input_record_lock);
    input_record_close_play_locked();
    if (g_rerecord_active && !g_rerecord_switched) {
        input_record_clear_rerecord_locked(false);
    }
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

uint64_t xgrid_input_play_offset(void)
{
    uint64_t offset;

    G_LOCK(g_input_record_lock);
    offset = g_play_last_offset;
    G_UNLOCK(g_input_record_lock);
    return offset;
}

uint64_t xgrid_input_play_elapsed(void)
{
    uint64_t elapsed = 0;

    G_LOCK(g_input_record_lock);
    if (g_play_active) {
        elapsed = input_record_elapsed(g_play_base_ns);
    } else if (g_rerecord_active && g_rerecord_switched) {
        elapsed = input_record_elapsed(g_record_base_ns);
    }
    G_UNLOCK(g_input_record_lock);
    return elapsed;
}

bool xgrid_input_play_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                           int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt)
{
    const uint8_t *sample;
    uint64_t elapsed_frames;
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

    elapsed_frames = input_play_elapsed_frames();
    while (g_play_next_valid) {
        uint64_t offset = get_u64(g_play_next);
        int next;

        if (input_play_sample_frame(g_play_next) > elapsed_frames) {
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
