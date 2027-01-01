/*
 * XGrid host input source.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See input/xgrid-input.h. The shell publishes the pad; the core publishes
 * rumble output in the same shared section. The context owns the mapping state
 * in xgrid-input-state.c; this file adds the recorder/replayer layer.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"

#include "xgrid-input.h"
#include "xgrid-input-record.h"
#include "xgrid-input-state.h"

static uint32_t g_display_seq[XGRID_INPUT_PADS];
static uint32_t g_display_values[XGRID_INPUT_PADS][7];
static int g_display_source;

G_LOCK_DEFINE_STATIC(g_input_latency_lock);
static XGridInputLatencyWindow g_input_latency;
static uint32_t g_input_latency_sequence[XGRID_INPUT_PADS];
static bool g_input_latency_seen[XGRID_INPUT_PADS];

static void input_display_update(int pad, uint32_t buttons, int32_t lx,
                                 int32_t ly, int32_t rx, int32_t ry,
                                 int32_t lt, int32_t rt, int source)
{
    uint32_t sequence = __atomic_load_n(&g_display_seq[pad],
                                        __ATOMIC_RELAXED);

    __atomic_store_n(&g_display_seq[pad], sequence + 1, __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][0], buttons, __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][1], (uint32_t)lx,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][2], (uint32_t)ly,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][3], (uint32_t)rx,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][4], (uint32_t)ry,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][5], (uint32_t)lt,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_values[pad][6], (uint32_t)rt,
                     __ATOMIC_RELAXED);
    __atomic_store_n(&g_display_source, source, __ATOMIC_RELAXED);
    __atomic_thread_fence(__ATOMIC_RELEASE);
    __atomic_store_n(&g_display_seq[pad], sequence + 2, __ATOMIC_RELEASE);
}

void xgrid_input_display_pad(int pad, XGridInputDisplayPad *out)
{
    if (out == NULL) {
        return;
    }
    out->valid = false;
    out->buttons = 0;
    out->lx = 0;
    out->ly = 0;
    out->rx = 0;
    out->ry = 0;
    out->lt = 0;
    out->rt = 0;
    if (pad < 0 || pad >= XGRID_INPUT_PADS) {
        return;
    }

    for (int attempt = 0; attempt < 4; attempt++) {
        uint32_t before = __atomic_load_n(&g_display_seq[pad],
                                          __ATOMIC_ACQUIRE);
        uint32_t values[7];

        if ((before & 1u) != 0) {
            continue;
        }
        for (int index = 0; index < 7; index++) {
            values[index] = __atomic_load_n(&g_display_values[pad][index],
                                            __ATOMIC_RELAXED);
        }
        __atomic_thread_fence(__ATOMIC_ACQUIRE);
        uint32_t after = __atomic_load_n(&g_display_seq[pad],
                                         __ATOMIC_ACQUIRE);
        if (before == after) {
            out->valid = true;
            out->buttons = values[0];
            out->lx = (int32_t)values[1];
            out->ly = (int32_t)values[2];
            out->rx = (int32_t)values[3];
            out->ry = (int32_t)values[4];
            out->lt = (int32_t)values[5];
            out->rt = (int32_t)values[6];
            return;
        }
    }
}

int xgrid_input_display_source(void)
{
    return qatomic_read(&g_display_source);
}

void xgrid_input_set_sink(const char *name)
{
    xgrid_input_state_set_sink(name);
}

bool xgrid_input_enabled(void)
{
    return xgrid_input_state_enabled();
}

bool xgrid_input_read(int pad, uint32_t *buttons, int32_t *lx, int32_t *ly,
                      int32_t *rx, int32_t *ry, int32_t *lt, int32_t *rt)
{
    uint32_t values[8];

    if (pad < 0 || pad >= XGRID_INPUT_PADS) {
        return false;
    }

    xgrid_input_rerecord_tick();
    if (xgrid_input_play_read(pad, buttons, lx, ly, rx, ry, lt, rt)) {
        input_display_update(pad,
                             buttons != NULL ? *buttons : 0,
                             lx != NULL ? *lx : 0,
                             ly != NULL ? *ly : 0,
                             rx != NULL ? *rx : 0,
                             ry != NULL ? *ry : 0,
                             lt != NULL ? *lt : 0,
                             rt != NULL ? *rt : 0, 1);
        return true;
    }

    uint64_t publish_ns = 0;
    if (!xgrid_input_state_read(pad, values, &publish_ns)) {
        return false;
    }

    uint32_t sequence = values[7];
    if (sequence != 0 && !g_input_latency_seen[pad]) {
        /* The startup state predates the emulation loop; skip it. */
        g_input_latency_seen[pad] = true;
        g_input_latency_sequence[pad] = sequence;
    }
    else if (sequence != 0 && sequence != g_input_latency_sequence[pad]) {
        g_input_latency_sequence[pad] = sequence;
        G_LOCK(g_input_latency_lock);
        (void)xgrid_input_latency_add(&g_input_latency, publish_ns,
                                      xgrid_input_host_ns());
        G_UNLOCK(g_input_latency_lock);
    }

    if (buttons != NULL) {
        *buttons = values[0];
    }

    if (lx != NULL) {
        *lx = (int32_t)values[1];
    }

    if (ly != NULL) {
        *ly = (int32_t)values[2];
    }

    if (rx != NULL) {
        *rx = (int32_t)values[3];
    }

    if (ry != NULL) {
        *ry = (int32_t)values[4];
    }

    if (lt != NULL) {
        *lt = (int32_t)values[5];
    }

    if (rt != NULL) {
        *rt = (int32_t)values[6];
    }

    input_display_update(pad, values[0], (int32_t)values[1],
                         (int32_t)values[2], (int32_t)values[3],
                         (int32_t)values[4], (int32_t)values[5],
                         (int32_t)values[6], 0);
    xgrid_input_record_observe(pad, values[0], (int32_t)values[1],
                               (int32_t)values[2], (int32_t)values[3],
                               (int32_t)values[4], (int32_t)values[5],
                               (int32_t)values[6]);
    return true;
}

void xgrid_input_set_speed(int multiplier)
{
    xgrid_input_state_set_speed(multiplier);
}

bool xgrid_input_write_rumble(int pad, uint16_t left, uint16_t right)
{
    return xgrid_input_state_write_rumble(pad, left, right);
}

bool xgrid_input_mouse_capture_requested(void)
{
    return xgrid_input_state_mouse_wanted();
}

void xgrid_input_mouse_move(float dx, float dy)
{
    xgrid_input_state_mouse_move(dx, dy);
}

void xgrid_input_mouse_buttons(uint32_t buttons)
{
    xgrid_input_state_mouse_buttons(buttons);
}

void xgrid_input_mouse_clear(void)
{
    xgrid_input_state_mouse_clear();
}

void xgrid_input_latency_get(XGridInputLatencyStats *out)
{
    if (out == NULL) {
        return;
    }

    G_LOCK(g_input_latency_lock);
    xgrid_input_latency_snapshot(&g_input_latency, out);
    G_UNLOCK(g_input_latency_lock);
}
