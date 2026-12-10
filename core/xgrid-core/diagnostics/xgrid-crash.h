/*
 * XGrid core crash reports.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core is the only component that can describe its own death: a separate
 * process is already gone by the time the shell notices. The handler
 * therefore runs inside the crashing process.
 *
 * Windows writes a minidump (MiniDumpWriteDump) plus a one-page text summary.
 * Linux and macOS write a backtrace summary and then re-raise the signal with
 * the default handler, so the host's core-dump policy still applies.
 *
 * Reports go to $XGRID_CRASH_DIR, or "dumps" in the working directory when it
 * is unset. The shell sets the variable to <data>/xemu/dumps.
 */

#ifndef XGRID_CRASH_H
#define XGRID_CRASH_H

/**
 * Installs the process-wide crash handler. Safe to call once per process;
 * later calls do nothing. When XGRID_CRASH_TEST is set, the first call
 * crashes the process on purpose so a build can prove the report path works.
 */
void xgrid_crash_handler_install(void);

/**
 * Returns the directory crash reports are written to. The core calls the
 * handler install path before using this; a host may also call it directly.
 */
const char *xgrid_crash_directory(void);

#endif /* XGRID_CRASH_H */
