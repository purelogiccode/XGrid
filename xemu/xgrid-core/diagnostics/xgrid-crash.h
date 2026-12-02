/*
 * XGrid core crash reports.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core is the only component that can describe its own death: in-process
 * hosting shares the shell's process, and a separate-process core is already
 * gone by the time the shell notices. The handler therefore runs inside the
 * crashing process.
 *
 * Windows writes a minidump (MiniDumpWriteDump) plus a one-page text summary.
 * Linux and macOS write a backtrace summary and then re-raise the signal with
 * the default handler, so the host's core-dump policy still applies.
 *
 * Reports go to $XGRID_CRASH_DIR, or "dumps" in the working directory when it
 * is unset. The shell sets the variable to <data>/xemu/dumps for both hosting
 * modes.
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
 * Sets the report directory. The in-process ABI calls this before start, where
 * the shell's environment is not visible to the library's CRT; the
 * separate-process core uses XGRID_CRASH_DIR instead. A NULL or empty value
 * restores the environment/default lookup.
 */
void xgrid_crash_set_directory(const char *directory);

#endif /* XGRID_CRASH_H */
