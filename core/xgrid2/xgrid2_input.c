/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - input recording
 * and frame-aligned replay.
 *
 * File format and replay rules follow core/xgrid-core/input/xgrid-input-record.c
 * (GPL-2.0-or-later, same project):
 *
 *   header, 128 bytes (version 2; legacy version 1 headers are 64 bytes)
 *     uint32 magic "XGIR", uint16 version, uint16 header size
 *     uint32 pad count 4, uint32 entry size 144
 *     uint64 start frame, uint32 title id, uint32 flags
 *     uint32 state hash, uint32 reserved
 *     char core version[16], char core commit[48]
 *     uint64 end frame, uint64 end offset, uint8 reserved[8]
 *   samples, 144 bytes each: uint64 offset, uint64 frame, 4 x 32-byte pads.
 */
#include "xgrid2_input.h"

#include <errno.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define INPUT_MAGIC 0x52494758u /* "XGIR" */
#define INPUT_VERSION 2u
#define INPUT_LEGACY_VERSION 1u
#define INPUT_HEADER_SIZE 128u
#define INPUT_LEGACY_HEADER_SIZE 64u
#define INPUT_ENTRY_SIZE 144u
#define INPUT_PAD_BYTES 32u
#define INPUT_CORE_VERSION_SIZE 16u
#define INPUT_CORE_COMMIT_SIZE 48u
#define INPUT_END_FRAME_OFFSET 104u
#define INPUT_END_OFFSET_OFFSET 112u

static pthread_mutex_t g_input_lock = PTHREAD_MUTEX_INITIALIZER;

static char g_core_version[INPUT_CORE_VERSION_SIZE] = "1.4.10";
static char g_core_commit[INPUT_CORE_COMMIT_SIZE] = "";

static FILE *g_record_file;
static bool g_record_active;
static uint64_t g_record_base_ns;
static uint64_t g_record_last_offset;
static uint64_t g_record_last_frame;
static uint64_t g_record_entries;
static uint64_t g_record_start_frame;
static uint8_t g_record_pads[XGRID2_INPUT_PADS][INPUT_PAD_BYTES];

static FILE *g_play_file;
static bool g_play_active;
static bool g_play_finished;
static uint64_t g_play_base_ns;
static uint64_t g_play_last_offset;
static uint64_t g_play_frame;
static uint64_t g_play_base_frame;
static uint64_t g_play_start_frame;
static uint8_t g_play_current[INPUT_ENTRY_SIZE];
static uint8_t g_play_next[INPUT_ENTRY_SIZE];
static bool g_play_next_valid;

static bool g_rerecord_active;
static bool g_rerecord_switched;
static char *g_rerecord_path;
static uint32_t g_rerecord_title_id;
static uint64_t g_rerecord_target_frame;
static bool g_play_stop_active;
static uint64_t g_play_stop_frame;

static char g_input_error[512];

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

static void input_set_error(const char *format, ...)
{
    va_list args;
    va_start(args, format);
    vsnprintf(g_input_error, sizeof(g_input_error), format, args);
    va_end(args);
}

static void input_clear_error(void)
{
    g_input_error[0] = '\0';
}

static uint64_t input_elapsed(uint64_t base_ns, uint64_t now_ns)
{
    return now_ns > base_ns ? now_ns - base_ns : 0;
}

static void input_copy_text(uint8_t *destination, size_t size,
                            const char *text)
{
    size_t length = text != NULL ? strlen(text) : 0;
    if (length >= size) {
        length = size > 0 ? size - 1 : 0;
    }
    memset(destination, 0, size);
    if (length > 0) {
        memcpy(destination, text, length);
    }
}

static void input_read_text(const uint8_t *source, size_t size, char *out)
{
    memcpy(out, source, size);
    out[size > 0 ? size - 1 : 0] = '\0';
}

static void input_encode_pad(uint8_t *pad, const Xgrid2InputPad *state)
{
    put_u32(pad, state->buttons);
    put_u32(pad + 4, (uint32_t)state->lx);
    put_u32(pad + 8, (uint32_t)state->ly);
    put_u32(pad + 12, (uint32_t)state->rx);
    put_u32(pad + 16, (uint32_t)state->ry);
    put_u32(pad + 20, (uint32_t)state->lt);
    put_u32(pad + 24, (uint32_t)state->rt);
    put_u32(pad + 28, 0);
}

static void input_decode_pad(const uint8_t *pad, Xgrid2InputPad *state)
{
    state->buttons = get_u32(pad);
    state->lx = (int32_t)get_u32(pad + 4);
    state->ly = (int32_t)get_u32(pad + 8);
    state->rx = (int32_t)get_u32(pad + 12);
    state->ry = (int32_t)get_u32(pad + 16);
    state->lt = (int32_t)get_u32(pad + 20);
    state->rt = (int32_t)get_u32(pad + 24);
}

static void input_encode_pads(uint8_t out[XGRID2_INPUT_PADS][INPUT_PAD_BYTES],
                              const Xgrid2InputPad pads[XGRID2_INPUT_PADS])
{
    for (unsigned i = 0; i < XGRID2_INPUT_PADS; i++) {
        if (pads != NULL) {
            input_encode_pad(out[i], &pads[i]);
        } else {
            memset(out[i], 0, INPUT_PAD_BYTES);
        }
    }
}

void xgrid2_input_configure(const char *core_version, const char *core_commit)
{
    pthread_mutex_lock(&g_input_lock);
    input_copy_text((uint8_t *)g_core_version, sizeof(g_core_version),
                    core_version);
    input_copy_text((uint8_t *)g_core_commit, sizeof(g_core_commit),
                    core_commit);
    pthread_mutex_unlock(&g_input_lock);
}

static void input_write_header(uint8_t *header, uint32_t title_id,
                               uint32_t state_hash, uint64_t start_frame)
{
    memset(header, 0, INPUT_HEADER_SIZE);
    put_u32(header, INPUT_MAGIC);
    put_u16(header + 4, INPUT_VERSION);
    put_u16(header + 6, INPUT_HEADER_SIZE);
    put_u32(header + 8, XGRID2_INPUT_PADS);
    put_u32(header + 12, INPUT_ENTRY_SIZE);
    put_u64(header + 16, start_frame);
    put_u32(header + 24, title_id);
    put_u32(header + 28, 0);
    put_u32(header + 32, state_hash);
    put_u32(header + 36, 0);
    input_copy_text(header + 40, INPUT_CORE_VERSION_SIZE, g_core_version);
    input_copy_text(header + 56, INPUT_CORE_COMMIT_SIZE, g_core_commit);
    put_u64(header + INPUT_END_FRAME_OFFSET, start_frame);
    put_u64(header + INPUT_END_OFFSET_OFFSET, 0);
}

static bool input_write_sample_locked(uint64_t frame, uint64_t now_ns)
{
    uint8_t entry[INPUT_ENTRY_SIZE];
    uint64_t offset = input_elapsed(g_record_base_ns, now_ns);

    if (offset < g_record_last_offset) {
        offset = g_record_last_offset;
    }
    if (frame < g_record_last_frame) {
        frame = g_record_last_frame;
    }
    memset(entry, 0, sizeof(entry));
    put_u64(entry, offset);
    put_u64(entry + 8, frame);
    memcpy(entry + 16, g_record_pads, sizeof(g_record_pads));

    if (g_record_file == NULL ||
        fwrite(entry, 1, sizeof(entry), g_record_file) != sizeof(entry)) {
        input_set_error("The input recording could not be written: %s",
                        strerror(errno));
        if (g_record_file != NULL) {
            fclose(g_record_file);
            g_record_file = NULL;
        }
        g_record_active = false;
        return false;
    }
    g_record_last_offset = offset;
    g_record_last_frame = frame;
    g_record_entries++;
    return true;
}

static bool input_record_begin_locked(
    const char *path, uint32_t title_id, uint32_t state_hash, uint64_t frame,
    uint64_t now_ns, const uint8_t seed[XGRID2_INPUT_PADS][INPUT_PAD_BYTES])
{
    uint8_t header[INPUT_HEADER_SIZE];
    FILE *file = fopen(path, "wb");
    if (file == NULL) {
        input_set_error("Cannot open the input recording: %s",
                        strerror(errno));
        return false;
    }
    input_write_header(header, title_id, state_hash, frame);
    if (fwrite(header, 1, sizeof(header), file) != sizeof(header)) {
        input_set_error("The input recording header could not be written: %s",
                        strerror(errno));
        fclose(file);
        return false;
    }
    g_record_file = file;
    g_record_active = true;
    g_record_start_frame = frame;
    g_record_base_ns = now_ns;
    g_record_last_offset = 0;
    g_record_last_frame = frame;
    g_record_entries = 0;
    if (seed != NULL) {
        memcpy(g_record_pads, seed, sizeof(g_record_pads));
    } else {
        memset(g_record_pads, 0, sizeof(g_record_pads));
    }
    return input_write_sample_locked(frame, now_ns);
}

bool xgrid2_input_record_start(const char *path, uint32_t title_id,
                               uint32_t state_hash, uint64_t frame,
                               uint64_t now_ns,
                               const Xgrid2InputPad pads[XGRID2_INPUT_PADS])
{
    if (path == NULL || path[0] == '\0') {
        pthread_mutex_lock(&g_input_lock);
        input_set_error("The input recording path is empty.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    pthread_mutex_lock(&g_input_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_set_error("Stop the current input recording or replay first.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    uint8_t seed[XGRID2_INPUT_PADS][INPUT_PAD_BYTES];
    input_encode_pads(seed, pads);
    input_clear_error();
    bool ok = input_record_begin_locked(path, title_id, state_hash, frame,
                                        now_ns, seed);
    pthread_mutex_unlock(&g_input_lock);
    return ok;
}

static void input_close_play_locked(void)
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

static void input_clear_rerecord_locked(bool stop_replay)
{
    if (stop_replay) {
        input_close_play_locked();
    }
    free(g_rerecord_path);
    g_rerecord_path = NULL;
    g_rerecord_active = false;
    g_rerecord_switched = false;
    g_rerecord_target_frame = 0;
}

static void input_record_finalize_locked(uint64_t frame, uint64_t now_ns)
{
    if (g_record_file == NULL) {
        return;
    }
    uint64_t end_frame = frame;
    if (end_frame < g_record_start_frame) {
        end_frame = g_record_start_frame;
    }
    uint64_t end_offset = input_elapsed(g_record_base_ns, now_ns);
    if (end_offset < g_record_last_offset) {
        end_offset = g_record_last_offset;
    }
    uint8_t tail[16];
    put_u64(tail, end_frame);
    put_u64(tail + 8, end_offset);
    if (fseek(g_record_file, INPUT_END_FRAME_OFFSET, SEEK_SET) != 0 ||
        fwrite(tail, 1, sizeof(tail), g_record_file) != sizeof(tail)) {
        input_set_error("The input recording header could not be finalized: %s",
                        strerror(errno));
    }
    if (fflush(g_record_file) != 0) {
        input_set_error("The input recording could not be finalized: %s",
                        strerror(errno));
    }
    fclose(g_record_file);
    g_record_file = NULL;
}

void xgrid2_input_record_stop(uint64_t frame, uint64_t now_ns)
{
    pthread_mutex_lock(&g_input_lock);
    if (g_rerecord_active) {
        input_clear_rerecord_locked(true);
    }
    input_record_finalize_locked(frame, now_ns);
    g_record_active = false;
    pthread_mutex_unlock(&g_input_lock);
}

bool xgrid2_input_record_active(void)
{
    pthread_mutex_lock(&g_input_lock);
    bool active = g_record_active;
    pthread_mutex_unlock(&g_input_lock);
    return active;
}

uint64_t xgrid2_input_record_entries(void)
{
    pthread_mutex_lock(&g_input_lock);
    uint64_t entries = g_record_entries;
    pthread_mutex_unlock(&g_input_lock);
    return entries;
}

void xgrid2_input_observe_pad(unsigned pad, const Xgrid2InputPad *state,
                              uint64_t frame, uint64_t now_ns)
{
    if (pad >= XGRID2_INPUT_PADS || state == NULL) {
        return;
    }
    uint8_t candidate[INPUT_PAD_BYTES];
    input_encode_pad(candidate, state);
    pthread_mutex_lock(&g_input_lock);
    if (!g_record_active) {
        pthread_mutex_unlock(&g_input_lock);
        return;
    }
    if (memcmp(g_record_pads[pad], candidate, sizeof(candidate)) != 0) {
        memcpy(g_record_pads[pad], candidate, sizeof(candidate));
        (void)input_write_sample_locked(frame, now_ns);
    }
    pthread_mutex_unlock(&g_input_lock);
}

static int input_read_sample_locked(uint8_t *entry)
{
    size_t got = fread(entry, 1, INPUT_ENTRY_SIZE, g_play_file);
    if (got == INPUT_ENTRY_SIZE) {
        return 1;
    }
    if (got == 0) {
        return 0;
    }
    input_set_error("The input recording ends in the middle of a sample.");
    return -1;
}

static bool input_play_start_locked(const char *path, uint32_t title_id,
                                    uint32_t state_hash, uint64_t frame,
                                    uint64_t now_ns)
{
    uint8_t header[INPUT_HEADER_SIZE];
    uint8_t prefix[16];
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        input_set_error("Cannot open the input recording: %s",
                        strerror(errno));
        return false;
    }
    if (fread(prefix, 1, sizeof(prefix), file) != sizeof(prefix)) {
        input_set_error("The input recording header is truncated.");
        fclose(file);
        return false;
    }
    unsigned version = get_u16(prefix + 4);
    unsigned header_size = get_u16(prefix + 6);
    if (get_u32(prefix) != INPUT_MAGIC ||
        !((version == INPUT_LEGACY_VERSION &&
           header_size == INPUT_LEGACY_HEADER_SIZE) ||
          (version == INPUT_VERSION && header_size == INPUT_HEADER_SIZE)) ||
        get_u32(prefix + 8) != XGRID2_INPUT_PADS ||
        get_u32(prefix + 12) != INPUT_ENTRY_SIZE) {
        input_set_error(
            "The file is not an XGrid input recording this build can read.");
        fclose(file);
        return false;
    }
    memcpy(header, prefix, sizeof(prefix));
    if (fread(header + sizeof(prefix), 1, header_size - sizeof(prefix), file) !=
        header_size - sizeof(prefix)) {
        input_set_error("The input recording header is truncated.");
        fclose(file);
        return false;
    }
    if (version == INPUT_VERSION) {
        char core_version[INPUT_CORE_VERSION_SIZE];
        char core_commit[INPUT_CORE_COMMIT_SIZE];
        uint32_t saved_title = get_u32(header + 24);
        uint32_t saved_hash = get_u32(header + 32);
        input_read_text(header + 40, INPUT_CORE_VERSION_SIZE, core_version);
        input_read_text(header + 56, INPUT_CORE_COMMIT_SIZE, core_commit);
        if (core_version[0] != '\0' &&
            strcmp(core_version, g_core_version) != 0) {
            input_set_error(
                "The input recording was written by core %s; this core is %s.",
                core_version, g_core_version);
            fclose(file);
            return false;
        }
        if (core_commit[0] != '\0' && strcmp(core_commit, g_core_commit) != 0) {
            input_set_error(
                "The input recording was written by another core build (%s); this core build is %s.",
                core_commit, g_core_commit);
            fclose(file);
            return false;
        }
        if (saved_title != 0 && title_id != 0 && saved_title != title_id) {
            input_set_error(
                "The input recording belongs to title %08x; the running title is %08x.",
                saved_title, title_id);
            fclose(file);
            return false;
        }
        if (saved_hash != 0 && saved_hash != state_hash) {
            input_set_error(
                "The current machine state does not match this input recording's save state.");
            fclose(file);
            return false;
        }
    }
    g_play_file = file;
    input_clear_error();
    if (input_read_sample_locked(g_play_current) != 1) {
        if (g_input_error[0] == '\0') {
            input_set_error("The input recording has no samples.");
        }
        fclose(file);
        g_play_file = NULL;
        return false;
    }
    int next = input_read_sample_locked(g_play_next);
    if (next < 0) {
        fclose(file);
        g_play_file = NULL;
        return false;
    }
    g_play_next_valid = next > 0;
    g_play_active = true;
    g_play_finished = next == 0;
    g_play_base_ns = now_ns;
    g_play_base_frame = frame;
    g_play_start_frame = get_u64(header + 16);
    g_play_last_offset = get_u64(g_play_current);
    g_play_frame = get_u64(g_play_current + 8);
    g_play_stop_active = false;
    g_play_stop_frame = 0;
    return true;
}

static uint64_t input_play_elapsed_frames_locked(uint64_t frame)
{
    return frame >= g_play_base_frame ? frame - g_play_base_frame : 0;
}

static uint64_t input_play_sample_frame_locked(const uint8_t *sample)
{
    uint64_t frame = get_u64(sample + 8);
    return frame >= g_play_start_frame ? frame - g_play_start_frame : 0;
}

bool xgrid2_input_play_start(const char *path, uint32_t title_id,
                             uint32_t state_hash, uint64_t frame,
                             uint64_t now_ns)
{
    if (path == NULL || path[0] == '\0') {
        pthread_mutex_lock(&g_input_lock);
        input_set_error("The input recording path is empty.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    pthread_mutex_lock(&g_input_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_set_error("Stop the current input recording or replay first.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    bool ok = input_play_start_locked(path, title_id, state_hash, frame, now_ns);
    pthread_mutex_unlock(&g_input_lock);
    return ok;
}

bool xgrid2_input_play_until(const char *path, uint32_t title_id,
                             uint32_t state_hash, uint64_t frame,
                             uint64_t now_ns, uint64_t stop_frame)
{
    if (path == NULL || path[0] == '\0') {
        pthread_mutex_lock(&g_input_lock);
        input_set_error("The input recording path is empty.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    pthread_mutex_lock(&g_input_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_set_error("Stop the current input recording or replay first.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    if (!input_play_start_locked(path, title_id, state_hash, frame, now_ns)) {
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    g_play_stop_active = true;
    g_play_stop_frame = stop_frame;
    pthread_mutex_unlock(&g_input_lock);
    return true;
}

static bool input_rerecord_switch_locked(uint64_t frame, uint64_t now_ns)
{
    uint8_t seed[XGRID2_INPUT_PADS][INPUT_PAD_BYTES];
    memcpy(seed, g_play_current + 16, sizeof(seed));
    char *path = g_rerecord_path;
    uint32_t title = g_rerecord_title_id;
    input_close_play_locked();
    input_clear_error();
    if (!input_record_begin_locked(path, title, 0, frame, now_ns, seed)) {
        input_clear_rerecord_locked(false);
        return false;
    }
    g_rerecord_switched = true;
    return true;
}

bool xgrid2_input_rerecord_start(const char *old_path, const char *new_path,
                                 uint64_t target_frame, uint32_t title_id,
                                 uint32_t state_hash, uint64_t frame,
                                 uint64_t now_ns)
{
    if (old_path == NULL || old_path[0] == '\0' || new_path == NULL ||
        new_path[0] == '\0') {
        pthread_mutex_lock(&g_input_lock);
        input_set_error("The input recording path is empty.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    pthread_mutex_lock(&g_input_lock);
    if (g_record_active || g_play_active || g_rerecord_active) {
        input_set_error("Stop the current input recording or replay first.");
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    if (!input_play_start_locked(old_path, title_id, state_hash, frame,
                                 now_ns)) {
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    g_rerecord_active = true;
    g_rerecord_switched = false;
    g_rerecord_path = strdup(new_path);
    if (g_rerecord_path == NULL) {
        input_set_error("Out of memory.");
        input_clear_rerecord_locked(true);
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    g_rerecord_title_id = title_id;
    g_rerecord_target_frame = target_frame;
    if (target_frame == 0 && !input_rerecord_switch_locked(frame, now_ns)) {
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    pthread_mutex_unlock(&g_input_lock);
    return true;
}

void xgrid2_input_play_stop(void)
{
    pthread_mutex_lock(&g_input_lock);
    input_close_play_locked();
    if (g_rerecord_active && !g_rerecord_switched) {
        input_clear_rerecord_locked(false);
    }
    pthread_mutex_unlock(&g_input_lock);
}

int xgrid2_input_play_state(void)
{
    pthread_mutex_lock(&g_input_lock);
    int state = XGRID2_INPUT_PLAY_IDLE;
    if (g_play_active) {
        state = g_play_finished ? XGRID2_INPUT_PLAY_FINISHED
                                : XGRID2_INPUT_PLAY_ACTIVE;
    }
    pthread_mutex_unlock(&g_input_lock);
    return state;
}

uint64_t xgrid2_input_play_frame(void)
{
    pthread_mutex_lock(&g_input_lock);
    uint64_t frame = g_play_frame;
    pthread_mutex_unlock(&g_input_lock);
    return frame;
}

uint64_t xgrid2_input_play_offset(void)
{
    pthread_mutex_lock(&g_input_lock);
    uint64_t offset = g_play_last_offset;
    pthread_mutex_unlock(&g_input_lock);
    return offset;
}

uint64_t xgrid2_input_play_elapsed(uint64_t now_ns)
{
    uint64_t elapsed = 0;
    pthread_mutex_lock(&g_input_lock);
    if (g_play_active) {
        elapsed = input_elapsed(g_play_base_ns, now_ns);
    } else if (g_rerecord_active && g_rerecord_switched) {
        elapsed = input_elapsed(g_record_base_ns, now_ns);
    }
    pthread_mutex_unlock(&g_input_lock);
    return elapsed;
}

bool xgrid2_input_play_read(uint64_t frame,
                            Xgrid2InputPad pads[XGRID2_INPUT_PADS])
{
    pthread_mutex_lock(&g_input_lock);
    if (!g_play_active) {
        pthread_mutex_unlock(&g_input_lock);
        return false;
    }
    uint64_t elapsed_frames = input_play_elapsed_frames_locked(frame);
    while (g_play_next_valid) {
        if (input_play_sample_frame_locked(g_play_next) > elapsed_frames) {
            break;
        }
        uint64_t offset = get_u64(g_play_next);
        if (offset < g_play_last_offset) {
            input_set_error(
                "The input recording's sample times go backwards.");
            g_play_next_valid = false;
            g_play_finished = true;
            break;
        }
        memcpy(g_play_current, g_play_next, sizeof(g_play_current));
        g_play_last_offset = offset;
        g_play_frame = get_u64(g_play_current + 8);
        int next = input_read_sample_locked(g_play_next);
        if (next <= 0) {
            g_play_next_valid = false;
            g_play_finished = true;
        }
    }
    if (!g_play_next_valid) {
        g_play_finished = true;
    }
    for (unsigned i = 0; i < XGRID2_INPUT_PADS; i++) {
        const uint8_t *pad = g_play_current + 16 + (size_t)i * INPUT_PAD_BYTES;
        input_decode_pad(pad, &pads[i]);
    }
    pthread_mutex_unlock(&g_input_lock);
    return true;
}

bool xgrid2_input_tick(uint64_t frame, bool running, uint64_t now_ns)
{
    bool pause_machine = false;
    pthread_mutex_lock(&g_input_lock);
    if (running && g_play_active && g_play_stop_active) {
        if (input_play_elapsed_frames_locked(frame) >= g_play_stop_frame) {
            input_close_play_locked();
            pause_machine = true;
        }
    }
    if (running && g_rerecord_active && !g_rerecord_switched &&
        g_play_active) {
        if (input_play_elapsed_frames_locked(frame) >=
            g_rerecord_target_frame) {
            if (input_rerecord_switch_locked(frame, now_ns)) {
                pause_machine = true;
            }
        }
    }
    pthread_mutex_unlock(&g_input_lock);
    return pause_machine;
}

void xgrid2_input_info(XGridCoreInputInfo *info, uint64_t now_ns)
{
    if (info == NULL) {
        return;
    }
    int state;
    bool record_active;
    uint64_t elapsed;
    uint64_t play_frame;
    uint64_t play_offset;
    uint64_t entries;
    pthread_mutex_lock(&g_input_lock);
    state = XGRID2_INPUT_PLAY_IDLE;
    if (g_play_active) {
        state = g_play_finished ? XGRID2_INPUT_PLAY_FINISHED
                                : XGRID2_INPUT_PLAY_ACTIVE;
    }
    record_active = g_record_active;
    elapsed = g_play_active
                  ? input_elapsed(g_play_base_ns, now_ns)
                  : (g_rerecord_active && g_rerecord_switched
                         ? input_elapsed(g_record_base_ns, now_ns)
                         : 0);
    play_frame = g_play_frame;
    play_offset = g_play_last_offset;
    entries = g_record_entries;
    pthread_mutex_unlock(&g_input_lock);
    memset(info, 0, sizeof(*info));
    info->play_state = (uint32_t)state;
    info->record_active = record_active ? 1u : 0u;
    info->play_elapsed_ns = elapsed;
    info->play_frame = play_frame;
    info->play_offset_ns = play_offset;
    info->record_entries = entries;
}

void xgrid2_input_error_copy(char *out, size_t size)
{
    if (out == NULL || size == 0) {
        return;
    }
    pthread_mutex_lock(&g_input_lock);
    snprintf(out, size, "%s", g_input_error);
    pthread_mutex_unlock(&g_input_lock);
}

void xgrid2_input_shutdown(uint64_t frame, uint64_t now_ns)
{
    pthread_mutex_lock(&g_input_lock);
    if (g_rerecord_active) {
        input_clear_rerecord_locked(true);
    }
    input_record_finalize_locked(frame, now_ns);
    g_record_active = false;
    input_close_play_locked();
    pthread_mutex_unlock(&g_input_lock);
}
