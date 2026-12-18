/*
 * XGrid runtime library loading for optional hardware encoders.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_DYNLIB_H
#define XGRID_DYNLIB_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Opens the first loadable library name, or returns NULL. */
void *xgrid_dynlib_open(const char *const *names, size_t count);

/* Resolves one symbol, or returns NULL. */
void *xgrid_dynlib_symbol(void *library, const char *name);

/* Closes a library handle that is not NULL. */
void xgrid_dynlib_close(void *library);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_DYNLIB_H */
