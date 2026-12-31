/*
 * Minimal QEMU/GLib compatibility subset for compiling the shared XGrid
 * modules (core/xgrid-core/block ZArchive reader and core/xgrid-core/settings
 * resolver) into Core2.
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
#ifndef TRUE
#define TRUE 1
#endif
#ifndef FALSE
#define FALSE 0
#endif

typedef size_t gsize;
typedef char gchar;
typedef unsigned char guchar;
typedef unsigned int guint;
typedef int gint;

typedef struct GString {
    char *str;
    size_t len;
    size_t allocated_len;
} GString;

static inline GString *g_string_new(const char *init)
{
    GString *string = (GString *)calloc(1, sizeof(*string));
    if (string == NULL) {
        abort();
    }
    size_t length = init != NULL ? strlen(init) : 0;
    string->allocated_len = length + 1 > 16 ? length + 1 : 16;
    string->str = (char *)malloc(string->allocated_len);
    if (string->str == NULL) {
        abort();
    }
    string->len = length;
    if (length > 0) {
        memcpy(string->str, init, length);
    }
    string->str[length] = '\0';
    return string;
}

static inline void g_string_reserve(GString *string, size_t extra)
{
    if (string->len + extra + 1 <= string->allocated_len) {
        return;
    }
    size_t next = string->allocated_len * 2;
    while (next < string->len + extra + 1) {
        next *= 2;
    }
    char *grown = (char *)realloc(string->str, next);
    if (grown == NULL) {
        abort();
    }
    string->str = grown;
    string->allocated_len = next;
}

static inline void g_string_append_len(GString *string, const char *value,
                                       size_t length)
{
    g_string_reserve(string, length);
    memcpy(string->str + string->len, value, length);
    string->len += length;
    string->str[string->len] = '\0';
}

static inline GString *g_string_append_c(GString *string, char c)
{
    g_string_append_len(string, &c, 1);
    return string;
}

static inline GString *g_string_append(GString *string, const char *value)
{
    g_string_append_len(string, value, strlen(value));
    return string;
}

static inline GString *g_string_append_printf(GString *string,
                                              const char *format, ...)
{
    va_list args;
    va_list copy;
    va_start(args, format);
    va_copy(copy, args);
    int length = vsnprintf(NULL, 0, format, copy);
    va_end(copy);
    if (length > 0) {
        g_string_reserve(string, (size_t)length);
        vsnprintf(string->str + string->len, (size_t)length + 1, format,
                  args);
        string->len += (size_t)length;
    }
    va_end(args);
    return string;
}

static inline char *g_string_free(GString *string, int free_segment)
{
    if (string == NULL) {
        return NULL;
    }
    char *data = string->str;
    if (free_segment) {
        free(data);
        data = NULL;
    }
    free(string);
    return data;
}

static inline gsize g_strlcpy(char *dest, const char *src, gsize size)
{
    size_t length = strlen(src);
    if (size != 0) {
        size_t copy = length >= size ? size - 1 : length;
        memcpy(dest, src, copy);
        dest[copy] = '\0';
    }
    return length;
}

static inline int g_snprintf(char *str, gsize size, const char *format, ...)
{
    va_list args;
    va_start(args, format);
    int result = vsnprintf(str, size, format, args);
    va_end(args);
    return result;
}

static inline long long g_ascii_strtoll(const char *nptr, char **endptr,
                                        int base)
{
    return strtoll(nptr, endptr, base);
}

static inline bool g_once_init_enter(volatile gsize *location)
{
    return __atomic_exchange_n((gsize *)location, 1, __ATOMIC_ACQ_REL) == 0;
}

static inline void g_once_init_leave(gsize *location, gsize result)
{
    __atomic_store_n(location, result, __ATOMIC_RELEASE);
}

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
