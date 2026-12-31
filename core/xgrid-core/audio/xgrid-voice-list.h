/*
 * Bounded walk of the MCPX APU voice linked lists.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_VOICE_LIST_H
#define XGRID_VOICE_LIST_H

#include <stdbool.h>
#include <stdint.h>

#define XGRID_VOICE_LIST_END 0xFFFFu
#define XGRID_VOICE_LIST_MAX 256u

/** Reads the next voice handle after @p voice, or XGRID_VOICE_LIST_END. */
typedef uint16_t (*XGridVoiceListNextFn)(void *opaque, uint16_t voice);

/**
 * Called for each unique valid voice in order. Returning false ends the walk
 * without visiting the rest of the list.
 */
typedef bool (*XGridVoiceListVisitFn)(void *opaque, uint16_t voice);

/**
 * Walks a guest-controlled 16-bit APU voice linked list once.
 *
 * Stops at the end sentinel, an out-of-range handle, a repeated handle (a
 * cycle), or after every possible voice was visited. A malformed list cannot
 * stall the caller or process the same voice twice.
 *
 * @return Number of unique valid voices visited.
 */
unsigned int xgrid_voice_list_walk(uint16_t top, XGridVoiceListNextFn next_fn,
                                   XGridVoiceListVisitFn visit_fn,
                                   void *opaque);

#endif /* XGRID_VOICE_LIST_H */
