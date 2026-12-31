/*
 * Bounded walk of the MCPX APU voice linked lists.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-voice-list.h"

unsigned int xgrid_voice_list_walk(uint16_t top, XGridVoiceListNextFn next_fn,
                                   XGridVoiceListVisitFn visit_fn, void *opaque)
{
    uint64_t seen[(XGRID_VOICE_LIST_MAX + 63) / 64] = { 0 };
    unsigned int count = 0;
    uint16_t voice = top;

    while (voice != XGRID_VOICE_LIST_END) {
        if (voice >= XGRID_VOICE_LIST_MAX) {
            break;
        }

        uint64_t bit = 1ULL << (voice & 63);
        uint64_t *word = &seen[voice >> 6];
        if (*word & bit) {
            break;
        }
        *word |= bit;
        count++;

        uint16_t next = next_fn(opaque, voice);
        if (!visit_fn(opaque, voice)) {
            break;
        }
        voice = next;
    }

    return count;
}
