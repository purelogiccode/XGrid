/*
 * XGrid screenshot encoding.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The Vulkan presenter reads its filtered picture back as BGRA. These helpers
 * convert it without touching GL and reuse the same file naming and fpng
 * encoder as the GL screenshot path.
 */

#ifndef XEMU_SCREENSHOT_H
#define XEMU_SCREENSHOT_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Writes one BGRA picture to the configured screenshot folder. */
bool xemu_screenshot_save_bgra(const void *pixels, int width, int height,
                               bool flip);

/**
 * Encodes one BGRA picture as PNG. The caller owns the returned buffer
 * (g_free) and receives its size.
 */
bool xemu_screenshot_encode_bgra(const void *pixels, int width, int height,
                                 bool flip, void **png, size_t *size);

#ifdef __cplusplus
}
#endif

#endif /* XEMU_SCREENSHOT_H */
