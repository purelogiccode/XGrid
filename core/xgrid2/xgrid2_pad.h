/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - shell pad mapping.
 *
 * The shell publishes each Xbox port as seven XGDI words: a standard gamepad
 * record, or the seven packed Steel Battalion words of SbcPadState. These pure
 * helpers turn those words into xbased's NcPadState/NcSbcState and reproduce
 * the primary core's pointer aim for light guns and Steel Battalion ports.
 */
#ifndef XGRID2_PAD_H
#define XGRID2_PAD_H

#include <stdbool.h>
#include <stdint.h>

#include "native/dev/usb.h"
#include "xgrid-core/input/xgrid-xid.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_PAD_WORDS 7u

/* The pointer over the core's picture and its buttons. Coordinates are -1..1
 * (left to right, top to bottom). */
typedef struct Xgrid2PadPointer {
    bool over_picture;
    float x;
    float y;
    bool left;
    bool middle;
    bool right;
} Xgrid2PadPointer;

/* Light-gun aim/reload state, matching the primary core's state machine. */
typedef struct Xgrid2LightgunState {
    float x; /* -1..1, left to right */
    float y; /* -1..1, top to bottom */
    bool controller_active;
    bool reload_was_down;
    int64_t last_ms;
    int64_t off_from_ms;
    int64_t off_until_ms;
} Xgrid2LightgunState;

typedef struct Xgrid2LightgunSample {
    bool pointer_over_picture;
    float pointer_x;
    float pointer_y;
    bool pointer_trigger;
    bool pointer_reload;
    float move_x;
    float move_y;
    bool pad_trigger;
    bool pad_reload;
} Xgrid2LightgunSample;

typedef struct Xgrid2LightgunOutput {
    int16_t lx;
    int16_t ly;
    bool on_screen;
    bool trigger;
} Xgrid2LightgunOutput;

/* Steel Battalion pointer-aim state (right stick or pointer). */
typedef struct Xgrid2SbcPointerState {
    bool active;
    bool initialized;
    float x;
    float y;
} Xgrid2SbcPointerState;

/* Decodes one standard XGDI gamepad record (also used by the steering wheel).
 */
void xgrid2_pad_from_words(NcPadState *out,
                           const uint32_t words[XGRID2_PAD_WORDS]);

/* Decodes/encodes the seven Steel Battalion XGDI words. `flags` is optional on
 * decode; see XGRID_XID_SBC_FLAG_*. */
void xgrid2_sbc_from_words(NcSbcState *out, uint8_t *flags,
                           const uint32_t words[XGRID2_PAD_WORDS]);
void xgrid2_sbc_to_words(const NcSbcState *state, uint8_t flags,
                         uint32_t words[XGRID2_PAD_WORDS]);

/* Applies pointer aiming and pointer buttons to an SBC state like the primary
 * core: pointer motion activates aiming until the pad-aim flag is set, and the
 * pointer's left/middle/right buttons press SBC buttons 0/1/2. */
void xgrid2_sbc_apply_pointer(Xgrid2SbcPointerState *pointer_state,
                              NcSbcState *state, uint8_t flags,
                              const Xgrid2PadPointer *pointer);

/* Advances one light gun's aim and reload state. */
void xgrid2_lightgun_update(Xgrid2LightgunState *state, int64_t now_ms,
                            const Xgrid2LightgunSample *sample,
                            Xgrid2LightgunOutput *out);

/* Builds the NcPadState xbased reports for a light-gun port from the shell's
 * gamepad words, the pointer and the port's light-gun runtime state. */
void xgrid2_pad_lightgun_from_words(NcPadState *out,
                                    const uint32_t words[XGRID2_PAD_WORDS],
                                    const Xgrid2PadPointer *pointer,
                                    Xgrid2LightgunState *runtime,
                                    int64_t now_ms);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_PAD_H */
