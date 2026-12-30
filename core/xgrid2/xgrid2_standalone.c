/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - standalone pad
 * mapping.
 */
#include "xgrid2_standalone.h"

#include <string.h>

static uint32_t trigger_word(int16_t value)
{
    return (uint32_t)(int32_t)(value < 0 ? 0 : value);
}

static int32_t dominant_axis(int32_t current, int32_t added)
{
    const int64_t current_abs = current < 0 ? -(int64_t)current : (int64_t)current;
    const int64_t added_abs = added < 0 ? -(int64_t)added : (int64_t)added;
    return added_abs > current_abs ? added : current;
}

void xgrid2_standalone_pad_words(const Xgrid2GamepadSample *sample,
                                 uint32_t words[XGRID2_PAD_WORDS])
{
    if (words == NULL) {
        return;
    }
    memset(words, 0, XGRID2_PAD_WORDS * sizeof(uint32_t));
    if (sample == NULL) {
        return;
    }

    uint32_t b = 0;
    if (sample->a) b |= 1u << 0;
    if (sample->b) b |= 1u << 1;
    if (sample->x) b |= 1u << 2;
    if (sample->y) b |= 1u << 3;
    if (sample->dpad_left) b |= 1u << 4;
    if (sample->dpad_up) b |= 1u << 5;
    if (sample->dpad_right) b |= 1u << 6;
    if (sample->dpad_down) b |= 1u << 7;
    if (sample->back) b |= 1u << 8;
    if (sample->start) b |= 1u << 9;
    if (sample->white) b |= 1u << 10;
    if (sample->black) b |= 1u << 11;
    if (sample->left_stick) b |= 1u << 12;
    if (sample->right_stick) b |= 1u << 13;

    words[0] = b;
    words[1] = (uint32_t)(int32_t)sample->lx;
    words[2] = (uint32_t)(int32_t)sample->ly;
    words[3] = (uint32_t)(int32_t)sample->rx;
    words[4] = (uint32_t)(int32_t)sample->ry;
    words[5] = trigger_word(sample->lt);
    words[6] = trigger_word(sample->rt);
}

void xgrid2_standalone_pad_merge(uint32_t target[XGRID2_PAD_WORDS],
                                 const uint32_t source[XGRID2_PAD_WORDS])
{
    if (target == NULL || source == NULL) {
        return;
    }
    target[0] |= source[0];
    for (unsigned i = 1; i <= 4; i++) {
        target[i] = (uint32_t)dominant_axis((int32_t)target[i],
                                            (int32_t)source[i]);
    }
    if (source[5] > target[5]) {
        target[5] = source[5];
    }
    if (source[6] > target[6]) {
        target[6] = source[6];
    }
}
