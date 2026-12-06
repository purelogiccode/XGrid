/*
 * XGrid machine-less media service.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The normal core owns one machine and starts the control channel after the
 * machine is created. The shell also needs MEDIA PROBE and MEDIA BROWSE while
 * no game is running (library scans and the pre-launch identity), and those
 * readers never touch the guest. This mode creates the core context and the
 * control channel without QEMU, a display or a guest, registers only the two
 * media handlers, and waits until the host kills the process.
 */

#ifndef XGRID_MEDIA_SERVICE_H
#define XGRID_MEDIA_SERVICE_H

/**
 * Runs the media service until SIGINT/SIGTERM or the host terminates the
 * process. Reads XGRID_CONTROL_FILE and XGRID_CONTROL_TOKEN.
 *
 * @return Process exit code (0 on a clean signal shutdown).
 */
int xgrid_media_service_run(void);

#endif /* XGRID_MEDIA_SERVICE_H */
