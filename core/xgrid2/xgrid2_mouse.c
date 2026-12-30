/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGDI mouse record.
 *
 * The record layout and seqlock sequence follow the primary core's
 * xgrid-input-state.c: cumulative relative X/Y motion and a five-bit held
 * button mask at XGRID_INPUT_MOUSE_OFFSET, with the sequence word at +12 odd
 * while a write is in progress and even when stable.
 */
#include "xgrid2_mouse.h"

#include <string.h>

#define XGRID2_XGDI_MAGIC 0x49444758u
#define XGRID2_MOUSE_CLAMP 10000.0f

static uint8_t *mouse_valid_record(const Xgrid2Mouse *mouse)
{
    if (mouse == NULL || mouse->section == NULL) {
        return NULL;
    }
    const uint32_t magic = __atomic_load_n(
        (const uint32_t *)(mouse->section + 0), __ATOMIC_ACQUIRE);
    const uint32_t version = __atomic_load_n(
        (const uint32_t *)(mouse->section + 4), __ATOMIC_ACQUIRE);
    if (magic != XGRID2_XGDI_MAGIC || version != XGRID_INPUT_VERSION) {
        return NULL;
    }
    return mouse->section;
}

static void mouse_write(Xgrid2Mouse *mouse)
{
    uint8_t *section = mouse_valid_record(mouse);
    if (section == NULL) {
        return;
    }
    uint8_t *record = section + XGRID_INPUT_MOUSE_OFFSET;
    uint32_t *sequence = (uint32_t *)(record + 12);
    __atomic_store_n(sequence, ++mouse->sequence, __ATOMIC_RELEASE);
    memcpy(record + 0, &mouse->total_x, sizeof(mouse->total_x));
    memcpy(record + 4, &mouse->total_y, sizeof(mouse->total_y));
    memcpy(record + 8, &mouse->buttons, sizeof(mouse->buttons));
    __atomic_store_n(sequence, ++mouse->sequence, __ATOMIC_RELEASE);
}

void xgrid2_mouse_init(Xgrid2Mouse *mouse, void *section)
{
    if (mouse == NULL) {
        return;
    }
    memset(mouse, 0, sizeof(*mouse));
    mouse->section = section;
}

bool xgrid2_mouse_capture_requested(const Xgrid2Mouse *mouse)
{
    const uint8_t *section = mouse_valid_record(mouse);
    if (section == NULL) {
        return false;
    }
    const uint32_t flags = __atomic_load_n(
        (const uint32_t *)(section + XGRID_INPUT_MOUSE_FLAGS_OFFSET),
        __ATOMIC_ACQUIRE);
    return (flags & XGRID_INPUT_MOUSE_CAPTURE) != 0;
}

void xgrid2_mouse_begin(Xgrid2Mouse *mouse)
{
    if (mouse == NULL || mouse->held) {
        return;
    }
    mouse->held = true;
    mouse->frac_x = 0.0f;
    mouse->frac_y = 0.0f;
    if (mouse->buttons != 0) {
        mouse->buttons = 0;
        mouse_write(mouse);
    }
}

void xgrid2_mouse_end(Xgrid2Mouse *mouse)
{
    if (mouse == NULL || !mouse->held) {
        return;
    }
    mouse->held = false;
    mouse->frac_x = 0.0f;
    mouse->frac_y = 0.0f;
    if (mouse->buttons != 0) {
        mouse->buttons = 0;
        mouse_write(mouse);
    }
}

void xgrid2_mouse_button(Xgrid2Mouse *mouse, unsigned button, bool down)
{
    if (mouse == NULL || !mouse->held || button < 1 || button > 5) {
        return;
    }
    const uint32_t bit = 1u << (button - 1u);
    const uint32_t next =
        down ? (mouse->buttons | bit) : (mouse->buttons & ~bit);
    if (next == mouse->buttons) {
        return;
    }
    mouse->buttons = next;
    mouse_write(mouse);
}

void xgrid2_mouse_move(Xgrid2Mouse *mouse, float dx, float dy)
{
    if (mouse == NULL || !mouse->held) {
        return;
    }
    if (dx != dx || dy != dy) {
        return;
    }
    if (dx > XGRID2_MOUSE_CLAMP) {
        dx = XGRID2_MOUSE_CLAMP;
    } else if (dx < -XGRID2_MOUSE_CLAMP) {
        dx = -XGRID2_MOUSE_CLAMP;
    }
    if (dy > XGRID2_MOUSE_CLAMP) {
        dy = XGRID2_MOUSE_CLAMP;
    } else if (dy < -XGRID2_MOUSE_CLAMP) {
        dy = -XGRID2_MOUSE_CLAMP;
    }
    mouse->frac_x += dx;
    mouse->frac_y += dy;
    const int32_t whole_x = (int32_t)mouse->frac_x;
    const int32_t whole_y = (int32_t)mouse->frac_y;
    if (whole_x == 0 && whole_y == 0) {
        return;
    }
    mouse->frac_x -= (float)whole_x;
    mouse->frac_y -= (float)whole_y;
    mouse->total_x += (uint32_t)whole_x;
    mouse->total_y += (uint32_t)whole_y;
    mouse_write(mouse);
}
