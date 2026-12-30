/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - headless display sink.
 *
 * Publishes the 32-byte shared-memory header read by XGrid's headless and
 * benchmark runner (core/xgrid-core/display/xgrid-display.h):
 *   uint32 magic 'XGDS', width, height, stride; uint64 frame counter.
 * Core2's sink is counters-only: the shell's headless path never reads pixels
 * from this section (screenshots and recordings use the core's own capture).
 */
#ifndef XGRID2_DISPLAY_H
#define XGRID2_DISPLAY_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Opens the named shared section (Windows file mapping or POSIX shm object).
 * An empty or NULL name disables the sink. Returns true when it is ready. */
bool xgrid2_display_open(const char *name);

/* Publishes one frame counter with the current geometry. */
void xgrid2_display_publish(uint32_t width, uint32_t height, uint64_t frame);

/* Releases the shared section. Safe to call more than once. */
void xgrid2_display_close(void);

/* True while a display section is mapped. */
bool xgrid2_display_ready(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_DISPLAY_H */
