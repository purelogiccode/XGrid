/*
 * XGrid runtime library loading for optional hardware encoders.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-dynlib.h"

#ifdef _WIN32
#include <windows.h>
#else
#include <dlfcn.h>
#endif

void *xgrid_dynlib_open(const char *const *names, size_t count)
{
    if (names == NULL) {
        return NULL;
    }
    for (size_t i = 0; i < count; i++) {
        if (names[i] == NULL || names[i][0] == '\0') {
            continue;
        }
#ifdef _WIN32
        HMODULE module = LoadLibraryA(names[i]);
        if (module != NULL) {
            return (void *)module;
        }
#else
        void *handle = dlopen(names[i], RTLD_NOW | RTLD_LOCAL);
        if (handle != NULL) {
            return handle;
        }
#endif
    }
    return NULL;
}

void *xgrid_dynlib_symbol(void *library, const char *name)
{
    if (library == NULL || name == NULL) {
        return NULL;
    }
#ifdef _WIN32
    return (void *)GetProcAddress((HMODULE)library, name);
#else
    return dlsym(library, name);
#endif
}

void xgrid_dynlib_close(void *library)
{
    if (library == NULL) {
        return;
    }
#ifdef _WIN32
    FreeLibrary((HMODULE)library);
#else
    dlclose(library);
#endif
}
