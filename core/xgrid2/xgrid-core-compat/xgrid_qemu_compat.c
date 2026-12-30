/*
 * Minimal QEMU/GLib compatibility subset for the shared XGrid ZArchive reader
 * compiled into Core2.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#include "qemu/osdep.h"
#include "qapi/error.h"

#include <stdarg.h>

void *xgrid_compat_malloc(size_t size)
{
    void *ptr = malloc(size ? size : 1);
    if (ptr == NULL) {
        abort();
    }
    return ptr;
}

void *xgrid_compat_malloc0(size_t size)
{
    void *ptr = calloc(1, size ? size : 1);
    if (ptr == NULL) {
        abort();
    }
    return ptr;
}

void *xgrid_compat_malloc_n(size_t count, size_t size)
{
    if (size != 0 && count > SIZE_MAX / size) {
        abort();
    }
    return xgrid_compat_malloc(count * size);
}

void *xgrid_compat_alloc0_n(size_t count, size_t size)
{
    if (size != 0 && count > SIZE_MAX / size) {
        abort();
    }
    return xgrid_compat_malloc0(count * size);
}

void *xgrid_compat_try_malloc(size_t size)
{
    return malloc(size);
}

void *xgrid_compat_try_malloc0(size_t size)
{
    return calloc(1, size);
}

void *xgrid_compat_try_alloc0_n(size_t count, size_t size)
{
    if (size != 0 && count > SIZE_MAX / size) {
        return NULL;
    }
    return calloc(count, size);
}

void *xgrid_compat_try_realloc_n(void *ptr, size_t count, size_t size)
{
    if (size != 0 && count > SIZE_MAX / size) {
        return NULL;
    }
    return realloc(ptr, count * size);
}

int xgrid_compat_ascii_tolower(int c)
{
    return c >= 'A' && c <= 'Z' ? c - 'A' + 'a' : c;
}

int xgrid_compat_ascii_strcasecmp(const char *left, const char *right)
{
    const unsigned char *a = (const unsigned char *)left;
    const unsigned char *b = (const unsigned char *)right;

    while (*a != '\0' && *b != '\0') {
        int ca = xgrid_compat_ascii_tolower(*a);
        int cb = xgrid_compat_ascii_tolower(*b);
        if (ca != cb) {
            return ca - cb;
        }
        a++;
        b++;
    }
    return (int)*a - (int)*b;
}

static void error_set(Error **errp, int errnum, const char *fmt, va_list ap)
{
    if (errp == NULL) {
        return;
    }
    error_free(*errp);
    *errp = NULL;

    va_list copy;
    va_copy(copy, ap);
    int length = vsnprintf(NULL, 0, fmt, copy);
    va_end(copy);
    if (length < 0) {
        return;
    }

    size_t suffix = 0;
    if (errnum != 0) {
        suffix = 2 + strlen(strerror(errnum));
    }
    char *message = malloc((size_t)length + suffix + 1);
    if (message == NULL) {
        return;
    }
    vsnprintf(message, (size_t)length + 1, fmt, ap);
    if (errnum != 0) {
        snprintf(message + length, suffix + 1, ": %s", strerror(errnum));
    }

    Error *err = malloc(sizeof(*err));
    if (err == NULL) {
        free(message);
        return;
    }
    err->msg = message;
    *errp = err;
}

void error_setg(Error **errp, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    error_set(errp, 0, fmt, ap);
    va_end(ap);
}

void error_setg_errno(Error **errp, int errnum, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    error_set(errp, errnum, fmt, ap);
    va_end(ap);
}

const char *error_get_pretty(const Error *err)
{
    return err != NULL && err->msg != NULL ? err->msg : "";
}

void error_free(Error *err)
{
    if (err == NULL) {
        return;
    }
    free(err->msg);
    free(err);
}
