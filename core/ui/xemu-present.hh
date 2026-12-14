//
// xemu core presentation
//
// Copyright (C) 2020-2022 Matt Borgerson
//
// This program is free software; you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation; either version 2 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program; if not, see <http://www.gnu.org/licenses/>.
//
#pragma once

#include <epoxy/gl.h>
#include <stdbool.h>
#include <stdint.h>

#include "../xgrid-core/display/xgrid-frame-capture.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Final blit: presentation filter, DAC palette and colour/geometry. */
void xemu_present_init(void);
void xemu_present_cleanup(void);
void xemu_present_frame(GLuint tex, int width, int height, bool flip);

/* Writes the current picture to the configured screenshot folder. */
void xemu_present_save_screenshot(GLuint tex, bool flip);

/*
 * Copies the composed picture to a newly allocated top-down RGB8 buffer.
 * The caller owns the buffer with g_free().
 */
uint8_t *xemu_present_read_rgb(GLuint tex, bool flip, int *width, int *height);

/*
 * Starts an asynchronous capture into the GL PBO ring. The render thread only
 * renders the capture target and submits the read; capture_poll() harvests a
 * finished slot without waiting. Used by recording.
 */
bool xemu_present_capture(GLuint tex, bool flip, XGridFrameCapture *capture,
                          int *width, int *height);
void xemu_present_capture_poll(void);

#ifdef __cplusplus
}
#endif

#ifdef __cplusplus
#include <cstdint>
#include <vector>

/* Core-side screenshots and save-state thumbnails. */
bool RenderFramebufferToRgb(GLuint tex, bool flip, std::vector<uint8_t> &rgb,
                            int *width, int *height, int max_width = 0,
                            int max_height = 0);
bool RenderFramebufferToPng(GLuint tex, bool flip, std::vector<uint8_t> &png,
                            int max_width = 0, int max_height = 0);
void SaveScreenshot(GLuint tex, bool flip);
void ScaleDimensions(int src_width, int src_height, int max_width,
                     int max_height, int *out_width, int *out_height);
#endif

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Computes the final-blit scale for a source picture in a window, applying the
 * configured fit, aspect ratio, integer scaling and overscan.
 */
void xemu_present_scale(int src_width, int src_height, int window_width,
                        int window_height, float scale[2]);

/**
 * Encodes RGBA pixels (top row first) as PNG and writes the screenshot to the
 * configured folder. Used by backends that read their own frame surface.
 */
void xemu_present_save_rgb(const uint8_t *rgba, int width, int height);

#ifdef __cplusplus
}
#endif
