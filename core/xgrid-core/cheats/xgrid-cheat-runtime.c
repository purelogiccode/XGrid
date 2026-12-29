/*
 * XGrid scripted cheat runtime: runs the cheat VM once per guest frame on the
 * core main loop with guest virtual-memory translation through the CPU.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/main-loop.h"
#include "block/aio.h"
#include "hw/core/cpu.h"

#include "xgrid-cheat-runtime.h"
#include "xgrid-cheats.h"

static int g_frame_pending;

static bool cheat_mem_read(void *opaque, uint32_t address, void *buffer,
                           unsigned size)
{
    CPUState *cs = opaque;

    return cpu_memory_rw_debug(cs, address, buffer, size, false) == 0;
}

static bool cheat_mem_write(void *opaque, uint32_t address, const void *buffer,
                            unsigned size)
{
    CPUState *cs = opaque;

    return cpu_memory_rw_debug(cs, address, (void *)buffer, size, true) == 0;
}

static void cheat_frame_bh(void *opaque)
{
    CPUState *cs;

    (void)opaque;
    qatomic_set(&g_frame_pending, 0);
    if (!xgrid_cheats_has_enabled()) {
        return;
    }
    cs = qemu_get_cpu(0);
    if (cs == NULL) {
        return;
    }

    XGridCheatMem memory = {
        .opaque = cs,
        .read = cheat_mem_read,
        .write = cheat_mem_write,
    };
    (void)xgrid_cheats_run(&memory);
}

void xgrid_cheat_runtime_tick(void)
{
    AioContext *context;

    if (!xgrid_cheats_has_enabled()) {
        return;
    }
    if (qatomic_xchg(&g_frame_pending, 1)) {
        return;
    }
    context = qemu_get_aio_context();
    if (context == NULL) {
        qatomic_set(&g_frame_pending, 0);
        return;
    }
    aio_bh_schedule_oneshot(context, cheat_frame_bh, NULL);
}
