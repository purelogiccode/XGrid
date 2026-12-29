/*
 * XGrid scripted cheat runtime.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_CHEAT_RUNTIME_H
#define XGRID_CHEAT_RUNTIME_H

#ifdef __cplusplus
extern "C" {
#endif

/* Called on the display path once per published frame. */
void xgrid_cheat_runtime_tick(void);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CHEAT_RUNTIME_H */
