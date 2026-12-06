/*
 * XGrid core command handlers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_COMMANDS_H
#define XGRID_COMMANDS_H

typedef struct XGridCommandRegistry XGridCommandRegistry;

/** Registers every core command handler in @p registry. Idempotent. */
void xgrid_commands_register(XGridCommandRegistry *registry);

/**
 * Registers only the media probe and browse handlers. A machine-less media
 * service uses this reduced table; the running core registers everything.
 */
void xgrid_commands_register_media(XGridCommandRegistry *registry);

#endif /* XGRID_COMMANDS_H */
