/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGDI v5 shared
 * input section access.
 *
 * The shell publishes four pad records and a core-to-shell rumble tail in a
 * 272-byte section (a Windows named mapping or a POSIX shared-memory file).
 * This module owns opening/mapping that section, seqlock reads of the pad
 * records, the rolling publish-to-poll latency window, speed/rumble writes
 * and cleanup, shared by the game host and the dependency-free host tests.
 */
#ifndef XGRID2_XGDI_H
#define XGRID2_XGDI_H

#include <pthread.h>
#include <stdbool.h>
#include <stdint.h>

#include "xgrid-core/input/xgrid-input.h"
#include "xgrid-core/input/xgrid-input-latency.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_XGDI_PAD_WORDS 7u

/* One pad snapshot returned by xgrid2_xgdi_read(). */
typedef struct Xgrid2XgdiPad {
    uint32_t words[XGRID2_XGDI_PAD_WORDS];
    uint64_t publish_ns;
    bool valid;
    bool updated;
} Xgrid2XgdiPad;

typedef struct Xgrid2Xgdi {
    uint8_t *section;
#ifdef _WIN32
    void *mapping;
#else
    int fd;
#endif
    uint32_t sequence[XGRID_INPUT_PADS];
    bool sequence_seen[XGRID_INPUT_PADS];
    uint32_t rumble_sequence[XGRID_INPUT_PADS];
    uint16_t rumble_left[XGRID_INPUT_PADS];
    uint16_t rumble_right[XGRID_INPUT_PADS];
    pthread_mutex_t latency_lock;
    XGridInputLatencyWindow latency;
} Xgrid2Xgdi;

/* Initializes an instance (including its latency lock). */
void xgrid2_xgdi_init(Xgrid2Xgdi *xgdi);

/* Opens and maps an existing XGDI section by name. */
bool xgrid2_xgdi_open(Xgrid2Xgdi *xgdi, const char *name);

/* Unmaps and closes the section, keeping the instance initialized. */
void xgrid2_xgdi_close(Xgrid2Xgdi *xgdi);

/* Releases the mapping and destroys the latency lock. */
void xgrid2_xgdi_destroy(Xgrid2Xgdi *xgdi);

/* Returns true while a section is mapped. */
bool xgrid2_xgdi_ready(const Xgrid2Xgdi *xgdi);

/* Returns the mapped section for the mouse record writer, or NULL. */
void *xgrid2_xgdi_section(Xgrid2Xgdi *xgdi);

/*
 * Reads one pad record with the odd/even sequence check. `updated` is set
 * when the shell sequence changed and a latency sample was recorded. Returns
 * false while the section is missing, has the wrong layout or is mid-write.
 */
bool xgrid2_xgdi_read(Xgrid2Xgdi *xgdi, unsigned pad, Xgrid2XgdiPad *out);

/*
 * Writes one pad's rumble strengths with the odd/even sequence protocol.
 * Returns false when nothing changed or the section is unavailable.
 */
bool xgrid2_xgdi_write_rumble(Xgrid2Xgdi *xgdi, unsigned pad,
                              uint16_t left, uint16_t right);

/* Publishes the core speed multiplier (clamped to 1..8) in the header. */
bool xgrid2_xgdi_set_speed(Xgrid2Xgdi *xgdi, unsigned speed);

/* Copies the rolling input delivery latency snapshot. */
void xgrid2_xgdi_latency(Xgrid2Xgdi *xgdi, XGridInputLatencyStats *out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_XGDI_H */
