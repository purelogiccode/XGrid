/*
 * QEMU Geforce NV2A implementation
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2020-2021 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#ifndef HW_NV2A_H
#define HW_NV2A_H

#include "../../../xgrid-core/display/xgrid-frame.h"

struct NV2AState;

/** Returns the machine attached to the current core context, or NULL. */
struct NV2AState *nv2a_current_machine(void);

void nv2a_init(PCIBus *bus, int devfn, MemoryRegion *ram);
/* Chihiro: name the running game for shader-cache tagging. The XGrid core
 * keeps no per-game shader tag yet, so this is a no-op. */
void nv2a_set_game_name(const char *name, const char *before);
/** Resolves the configured renderer to one that is compiled in. */
void nv2a_context_select_renderer(void);
/** Prints the compiled renderer ids, one per line, for build manifests. */
void pgraph_renderers_print(void);
void nv2a_context_init(void);
bool nv2a_get_framebuffer_surface(XGridFrameSurface *surface,
                                  bool request_render);
/** Returns true when a 3D surface currently covers the display scanout. */
bool nv2a_has_framebuffer_surface(void);
/** Wakes the presentation loop without implying a picture change. */
void nv2a_note_display_update(void);
/** Returns the monotonic wake generation for the wait below. */
uint64_t nv2a_get_display_update_generation(void);
/** Returns the monotonic generation of renderer state changes that need a redraw. */
uint64_t nv2a_get_state_update_generation(void);
/** Returns the monotonic guest frame-flip generation. */
uint64_t nv2a_get_guest_flip_generation(void);
/**
 * Waits up to @p timeout_ms for a display update newer than @p generation.
 * Returns true when the generation changed.
 */
bool nv2a_wait_for_display_update(uint64_t generation, int timeout_ms);
/**
 * Uploads a CPU-side VGA/2D frame and publishes the backend display image.
 * The source uses XGRID_FRAME_KIND_MEMORY and one of the RGBA/BGRA/RGB565
 * formats. @p source_changed is false when the caller knows the source pixels
 * are unchanged since the last successful publish. Returns false when the
 * selected backend has no VGA path.
 */
bool nv2a_present_vga_frame(const XGridFrameSurface *source,
                            bool source_changed, XGridFrameSurface *surface);
void nv2a_release_framebuffer_surface(void);
void nv2a_set_surface_scale_factor(unsigned int scale);
unsigned int nv2a_get_surface_scale_factor(void);
const uint8_t *nv2a_get_dac_palette(void);
int nv2a_get_screen_off(void);
unsigned int nv2a_get_vram_size(void);
uint64_t nv2a_get_refresh_interval_ns(void);

#endif
