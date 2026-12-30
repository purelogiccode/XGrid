/*
 * Minimal QEMU/GLib compatibility subset for compiling the shared XGrid
 * ZArchive reader (core/xgrid-core/block) into Core2.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#ifndef XGRID_QEMU_COMPAT_OSDEP_H
#define XGRID_QEMU_COMPAT_OSDEP_H

#include <assert.h>
#include <ctype.h>
#include <errno.h>
#include <inttypes.h>
#include <limits.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>

#ifndef MIN
#define MIN(a, b) (((a) < (b)) ? (a) : (b))
#endif
#ifndef MAX
#define MAX(a, b) (((a) > (b)) ? (a) : (b))
#endif
#ifndef G_N_ELEMENTS
#define G_N_ELEMENTS(array) (sizeof(array) / sizeof((array)[0]))
#endif

void *xgrid_compat_malloc(size_t size);
void *xgrid_compat_malloc0(size_t size);
void *xgrid_compat_malloc_n(size_t count, size_t size);
void *xgrid_compat_alloc0_n(size_t count, size_t size);
void *xgrid_compat_try_malloc(size_t size);
void *xgrid_compat_try_malloc0(size_t size);
void *xgrid_compat_try_alloc0_n(size_t count, size_t size);
void *xgrid_compat_try_realloc_n(void *ptr, size_t count, size_t size);
int xgrid_compat_ascii_tolower(int c);
int xgrid_compat_ascii_strcasecmp(const char *left, const char *right);

#define g_malloc(size) xgrid_compat_malloc(size)
#define g_malloc0(size) xgrid_compat_malloc0(size)
#define g_malloc_n(count, size) xgrid_compat_malloc_n((count), (size))
#define g_new0(type, count) \
    ((type *)xgrid_compat_alloc0_n((size_t)(count), sizeof(type)))
#define g_try_malloc(size) xgrid_compat_try_malloc(size)
#define g_try_malloc0(size) xgrid_compat_try_malloc0(size)
#define g_try_new0(type, count) \
    ((type *)xgrid_compat_try_alloc0_n((size_t)(count), sizeof(type)))
#define g_try_renew(type, ptr, count) \
    ((type *)xgrid_compat_try_realloc_n((ptr), (size_t)(count), sizeof(type)))
#define g_free(ptr) free(ptr)
#define g_getenv(name) getenv(name)
#define g_assert_not_reached() abort()
#define g_ascii_tolower(c) xgrid_compat_ascii_tolower(c)
#define g_ascii_strcasecmp(left, right) \
    xgrid_compat_ascii_strcasecmp((left), (right))

#endif /* XGRID_QEMU_COMPAT_OSDEP_H */
