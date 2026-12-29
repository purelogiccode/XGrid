/*
 * XGrid scripted cheat virtual machine.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Implements the community cheat-script model: width/float writes, nested
 * if/else/end conditions, pointer chains and once/per-frame semantics. Guest
 * memory is accessed through callbacks so the VM is testable without a CPU.
 */

#ifndef XGRID_CHEATS_H
#define XGRID_CHEATS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_CHEAT_MAX 256
#define XGRID_CHEAT_MAX_OPS 8192
#define XGRID_CHEAT_MAX_LINE 1024
#define XGRID_CHEAT_PTR_MAX 4
#define XGRID_CHEAT_DEPTH_MAX 8

typedef struct XGridCheatMem {
    void *opaque;
    /* false: the virtual address is not mapped */
    bool (*read)(void *opaque, uint32_t address, void *buffer, unsigned size);
    bool (*write)(void *opaque, uint32_t address, const void *buffer,
                  unsigned size);
} XGridCheatMem;

void xgrid_cheats_reset(void);

/* Adds a cheat; returns its index, or -1 when the table is full. */
int xgrid_cheat_add(const char *name, bool enabled, bool once);

/* Appends one code line to @p index. */
bool xgrid_cheat_add_line(int index, const char *line, char *error,
                          size_t error_size);

void xgrid_cheat_set_enabled(int index, bool enabled);
bool xgrid_cheat_enabled(int index);
int xgrid_cheat_count(void);
const char *xgrid_cheat_name(int index);
uint64_t xgrid_cheat_misses(int index);

/* Runs every enabled cheat once; returns the number of bytes written. */
unsigned xgrid_cheats_run(const XGridCheatMem *mem);

/* True while at least one cheat is enabled (for the frame hook fast path). */
bool xgrid_cheats_has_enabled(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CHEATS_H */
