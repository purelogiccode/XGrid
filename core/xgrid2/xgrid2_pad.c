/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - shell pad mapping.
 */
#include "xgrid2_pad.h"

#include <math.h>
#include <string.h>

#define XGRID2_LIGHTGUN_MOVE_SPEED 4.0f /* full deflection crosses in 0.5 s */
#define XGRID2_LIGHTGUN_RELOAD_OFF_MS 150
#define XGRID2_LIGHTGUN_RELOAD_FIRE_MS 30
#define XGRID2_LIGHTGUN_MAX_STEP_MS 100

static int16_t clamp_i16(int32_t value)
{
    if (value < INT16_MIN) {
        return INT16_MIN;
    }
    if (value > INT16_MAX) {
        return INT16_MAX;
    }
    return (int16_t)value;
}

static int32_t clamp_trigger(int32_t value)
{
    if (value < 0) {
        return 0;
    }
    if (value > 32767) {
        return 32767;
    }
    return value;
}

static uint8_t trigger_byte(int32_t value)
{
    return (uint8_t)(clamp_trigger(value) >> 7);
}

void xgrid2_pad_from_words(NcPadState *out,
                           const uint32_t words[XGRID2_PAD_WORDS])
{
    if (out == NULL || words == NULL) {
        return;
    }
    const uint32_t b = words[0];
    NcPadState s;
    memset(&s, 0, sizeof(s));
    s.analog[0] = (b & (1u << 0)) ? 0xff : 0; /* A */
    s.analog[1] = (b & (1u << 1)) ? 0xff : 0; /* B */
    s.analog[2] = (b & (1u << 2)) ? 0xff : 0; /* X */
    s.analog[3] = (b & (1u << 3)) ? 0xff : 0; /* Y */
    s.analog[4] = (b & (1u << 11)) ? 0xff : 0; /* black */
    s.analog[5] = (b & (1u << 10)) ? 0xff : 0; /* white */
    s.analog[6] = trigger_byte((int32_t)words[5]);
    s.analog[7] = trigger_byte((int32_t)words[6]);
    if (b & (1u << 5)) {
        s.buttons |= NC_PAD_DPAD_UP;
    }
    if (b & (1u << 7)) {
        s.buttons |= NC_PAD_DPAD_DOWN;
    }
    if (b & (1u << 4)) {
        s.buttons |= NC_PAD_DPAD_LEFT;
    }
    if (b & (1u << 6)) {
        s.buttons |= NC_PAD_DPAD_RIGHT;
    }
    if (b & (1u << 9)) {
        s.buttons |= NC_PAD_START;
    }
    if (b & (1u << 8)) {
        s.buttons |= NC_PAD_BACK;
    }
    if (b & (1u << 12)) {
        s.buttons |= NC_PAD_LTHUMB;
    }
    if (b & (1u << 13)) {
        s.buttons |= NC_PAD_RTHUMB;
    }
    s.lx = clamp_i16((int32_t)words[1]);
    s.ly = clamp_i16((int32_t)words[2]);
    s.rx = clamp_i16((int32_t)words[3]);
    s.ry = clamp_i16((int32_t)words[4]);
    *out = s;
}

void xgrid2_sbc_from_words(NcSbcState *out, uint8_t *flags,
                           const uint32_t words[XGRID2_PAD_WORDS])
{
    if (out == NULL || words == NULL) {
        return;
    }
    NcSbcState s;
    memset(&s, 0, sizeof(s));
    s.buttons = (uint64_t)words[0] | ((uint64_t)(words[1] & 0xffu) << 32);
    s.aim_x = (uint8_t)(words[1] >> 8);
    s.aim_y = (uint8_t)(words[1] >> 16);
    s.tuner = (uint8_t)((words[1] >> 24) & 0x0fu);
    s.rotation = (int16_t)(words[2] & 0xffffu);
    s.sight_x = (int16_t)(words[2] >> 16);
    s.sight_y = (int16_t)(words[3] & 0xffffu);
    s.gear = (int8_t)((words[3] >> 16) & 0xffu);
    s.pedal[0] = (uint16_t)(words[4] & 0xffffu);
    s.pedal[1] = (uint16_t)(words[4] >> 16);
    s.pedal[2] = (uint16_t)(words[5] & 0xffffu);
    if (flags != NULL) {
        *flags = (uint8_t)((words[3] >> 24) & 0xffu);
    }
    *out = s;
}

void xgrid2_sbc_to_words(const NcSbcState *state, uint8_t flags,
                         uint32_t words[XGRID2_PAD_WORDS])
{
    if (words == NULL) {
        return;
    }
    memset(words, 0, XGRID2_PAD_WORDS * sizeof(uint32_t));
    if (state == NULL) {
        return;
    }
    const uint64_t b = state->buttons;
    words[0] = (uint32_t)b;
    words[1] = ((uint32_t)(b >> 32) & 0xffu) | ((uint32_t)state->aim_x << 8) |
               ((uint32_t)state->aim_y << 16) |
               ((uint32_t)(state->tuner & 0x0fu) << 24);
    words[2] =
        (uint16_t)state->rotation | ((uint32_t)(uint16_t)state->sight_x << 16);
    words[3] = (uint16_t)state->sight_y |
               ((uint32_t)(uint8_t)state->gear << 16) | ((uint32_t)flags << 24);
    words[4] = (uint32_t)state->pedal[0] | ((uint32_t)state->pedal[1] << 16);
    words[5] = (uint32_t)state->pedal[2];
}

static float clamp_unit(float value)
{
    if (!(value == value)) {
        return 0.0f;
    }
    if (value < -1.0f) {
        return -1.0f;
    }
    if (value > 1.0f) {
        return 1.0f;
    }
    return value;
}

static uint8_t aim_byte(float value)
{
    const float scaled = (value + 1.0f) * 127.5f;
    if (scaled < 0.0f) {
        return 0;
    }
    if (scaled > 255.0f) {
        return 255;
    }
    return (uint8_t)lroundf(scaled);
}

void xgrid2_sbc_apply_pointer(Xgrid2SbcPointerState *pointer_state,
                              NcSbcState *state, uint8_t flags,
                              const Xgrid2PadPointer *pointer)
{
    if (pointer_state == NULL || state == NULL || pointer == NULL ||
        !pointer->over_picture) {
        if (pointer_state != NULL) {
            pointer_state->active = false;
            pointer_state->initialized = false;
        }
        return;
    }
    const bool moved = !pointer_state->initialized ||
                       fabsf(pointer->x - pointer_state->x) > 0.004f ||
                       fabsf(pointer->y - pointer_state->y) > 0.004f;
    if (moved || pointer->left || pointer->right || pointer->middle) {
        pointer_state->active = true;
    }
    pointer_state->x = pointer->x;
    pointer_state->y = pointer->y;
    pointer_state->initialized = true;

    if ((flags & XGRID_XID_SBC_FLAG_PAD_AIM) != 0) {
        pointer_state->active = false;
    } else if (pointer_state->active) {
        state->aim_x = aim_byte(pointer->x);
        state->aim_y = aim_byte(pointer->y);
    }
    if (pointer->left) {
        state->buttons |= 1ull << 0;
    }
    if (pointer->middle) {
        state->buttons |= 1ull << 1;
    }
    if (pointer->right) {
        state->buttons |= 1ull << 2;
    }
}

void xgrid2_lightgun_update(Xgrid2LightgunState *state, int64_t now_ms,
                            const Xgrid2LightgunSample *sample,
                            Xgrid2LightgunOutput *out)
{
    if (state == NULL || sample == NULL || out == NULL) {
        return;
    }
    float x = state->x;
    float y = state->y;
    bool aim_on = false;

    if (sample->pointer_over_picture) {
        x = clamp_unit(sample->pointer_x);
        y = clamp_unit(sample->pointer_y);
        state->controller_active = false;
        aim_on = true;
    } else {
        if (fabsf(sample->move_x) > 0.1f || fabsf(sample->move_y) > 0.1f) {
            state->controller_active = true;
        }
        if (state->controller_active) {
            int64_t dt_ms = 0;
            if (state->last_ms != 0 && now_ms > state->last_ms) {
                dt_ms = now_ms - state->last_ms;
                if (dt_ms > XGRID2_LIGHTGUN_MAX_STEP_MS) {
                    dt_ms = XGRID2_LIGHTGUN_MAX_STEP_MS;
                }
            }
            x = clamp_unit(x + sample->move_x * XGRID2_LIGHTGUN_MOVE_SPEED *
                                   ((float)dt_ms / 1000.0f));
            y = clamp_unit(y + sample->move_y * XGRID2_LIGHTGUN_MOVE_SPEED *
                                   ((float)dt_ms / 1000.0f));
            aim_on = true;
        }
    }

    state->x = x;
    state->y = y;
    state->last_ms = now_ms;

    const bool reload = sample->pointer_reload || sample->pad_reload;
    if (reload && !state->reload_was_down) {
        state->off_from_ms = now_ms;
        state->off_until_ms = now_ms + XGRID2_LIGHTGUN_RELOAD_OFF_MS;
    }
    state->reload_was_down = reload;

    const bool off = reload || now_ms < state->off_until_ms;
    const bool fire =
        sample->pointer_trigger || sample->pad_trigger ||
        (off && now_ms - state->off_from_ms >= XGRID2_LIGHTGUN_RELOAD_FIRE_MS);
    const bool on = aim_on && !off;
    int16_t lx = 0;
    int16_t ly = 0;

    if (on) {
        lx = (int16_t)lroundf(x * 32767.0f);
        ly = (int16_t)lroundf(-y * 32767.0f);
        if (lx == 0 && ly == 0) {
            lx = 1;
        }
    }

    out->lx = lx;
    out->ly = ly;
    out->on_screen = on;
    out->trigger = fire;
}

void xgrid2_pad_lightgun_from_words(NcPadState *out,
                                    const uint32_t words[XGRID2_PAD_WORDS],
                                    const Xgrid2PadPointer *pointer,
                                    Xgrid2LightgunState *runtime,
                                    int64_t now_ms)
{
    if (out == NULL || words == NULL || runtime == NULL) {
        return;
    }
    Xgrid2LightgunSample sample;
    memset(&sample, 0, sizeof(sample));
    if (pointer != NULL) {
        sample.pointer_over_picture = pointer->over_picture;
        sample.pointer_x = pointer->x;
        sample.pointer_y = pointer->y;
        sample.pointer_trigger = pointer->left;
        sample.pointer_reload = pointer->right;
    }
    const int32_t rx = clamp_i16((int32_t)words[3]);
    const int32_t ry = clamp_i16((int32_t)words[4]);
    sample.move_x = (float)rx / 32767.0f;
    sample.move_y = -(float)ry / 32767.0f;
    const int32_t lt = clamp_trigger((int32_t)words[5]);
    const int32_t rt = clamp_trigger((int32_t)words[6]);
    sample.pad_trigger = (words[0] & (1u << 0)) != 0 || rt > 8192;
    sample.pad_reload = lt > 8192;

    Xgrid2LightgunOutput gun;
    memset(&gun, 0, sizeof(gun));
    xgrid2_lightgun_update(runtime, now_ms, &sample, &gun);

    NcPadState s;
    memset(&s, 0, sizeof(s));
    const uint32_t b = words[0];
    if (b & (1u << 5)) {
        s.buttons |= NC_PAD_DPAD_UP;
    }
    if (b & (1u << 7)) {
        s.buttons |= NC_PAD_DPAD_DOWN;
    }
    if (b & (1u << 4)) {
        s.buttons |= NC_PAD_DPAD_LEFT;
    }
    if (b & (1u << 6)) {
        s.buttons |= NC_PAD_DPAD_RIGHT;
    }
    if (b & (1u << 9)) {
        s.buttons |= NC_PAD_START;
    }
    if (b & (1u << 8)) {
        s.buttons |= NC_PAD_BACK;
    }
    if (gun.on_screen) {
        s.buttons |= NC_PAD_GUN_ONSCREEN;
    }
    s.analog[0] = gun.trigger ? 0xff : 0;
    s.analog[1] = (b & (1u << 1)) ? 0xff : 0; /* B */
    s.analog[2] = (b & (1u << 2)) ? 0xff : 0; /* X */
    s.analog[3] = (b & (1u << 3)) ? 0xff : 0; /* Y */
    s.analog[4] = (b & (1u << 11)) ? 0xff : 0; /* black */
    s.analog[5] = (b & (1u << 10)) ? 0xff : 0; /* white */
    s.lx = gun.lx;
    s.ly = gun.ly;
    *out = s;
}
