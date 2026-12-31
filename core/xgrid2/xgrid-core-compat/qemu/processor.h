/*
 * Minimal QEMU processor compatibility subset for the shared XGrid runtime
 * settings resolver compiled into Core2.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#ifndef XGRID_QEMU_COMPAT_PROCESSOR_H
#define XGRID_QEMU_COMPAT_PROCESSOR_H

static inline void cpu_relax(void)
{
}

#endif /* XGRID_QEMU_COMPAT_PROCESSOR_H */
