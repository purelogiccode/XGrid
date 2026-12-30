/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - standalone pad
 * mapping.
 *
 * When no shell XGDI input section is supplied, the host reads SDL gamepads
 * and its default keyboard layout itself. These pure helpers turn one SDL
 * gamepad sample into the seven standard XGDI words and combine it with the
 * keyboard record on the same port.
 */
#ifndef XGRID2_STANDALONE_H
#define XGRID2_STANDALONE_H

#include <stdbool.h>
#include <stdint.h>

#include "xgrid2_pad.h"

#ifdef __cplusplus
extern "C" {
#endif

/* One SDL gamepad snapshot. Axes use SDL's -32768..32767 range, triggers
 * 0..32767; white/black are the left/right shoulder buttons. */
typedef struct Xgrid2GamepadSample {
    bool a, b, x, y;
    bool dpad_up, dpad_down, dpad_left, dpad_right;
    bool back, start;
    bool white, black;
    bool left_stick, right_stick;
    int16_t lx, ly, rx, ry;
    int16_t lt, rt;
} Xgrid2GamepadSample;

/* Builds the seven standard XGDI gamepad words for one sample. */
void xgrid2_standalone_pad_words(const Xgrid2GamepadSample *sample,
                                 uint32_t words[XGRID2_PAD_WORDS]);

/* Merges a second source into target: buttons combine, each stick axis keeps
 * the larger absolute value, and each trigger keeps the stronger pull. */
void xgrid2_standalone_pad_merge(uint32_t target[XGRID2_PAD_WORDS],
                                 const uint32_t source[XGRID2_PAD_WORDS]);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_STANDALONE_H */
