/*
 * Minimal QEMU Error API for the shared XGrid ZArchive reader.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#ifndef XGRID_QEMU_COMPAT_ERROR_H
#define XGRID_QEMU_COMPAT_ERROR_H

#include <stdarg.h>

typedef struct Error {
    char *msg;
} Error;

void error_setg(Error **errp, const char *fmt, ...);
void error_setg_errno(Error **errp, int errnum, const char *fmt, ...);
const char *error_get_pretty(const Error *err);
void error_free(Error *err);

#endif /* XGRID_QEMU_COMPAT_ERROR_H */
