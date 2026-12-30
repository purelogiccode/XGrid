/*
 * xbased native core - ZArchive disc images (zar_image.h).
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#include "native/core/zar_image.h"
#include "native/core/fold_image.h"
#include "native/core/nc.h"

#include <pthread.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>

#ifdef NC_HAVE_ZAR
#include "xgrid-zar-image.h"

#define MAX_ZARS 4

typedef struct Zar {
    int fd;
    XGridZarImage *image;
} Zar;

static Zar g_zar[MAX_ZARS] = {{-1, NULL}, {-1, NULL}, {-1, NULL}, {-1, NULL}};
static pthread_mutex_t g_mu = PTHREAD_MUTEX_INITIALIZER;

static Zar *find(int fd)
{
    for (int i = 0; i < MAX_ZARS; i++) {
        if (fd >= 0 && g_zar[i].fd == fd) {
            return &g_zar[i];
        }
    }
    return NULL;
}

static bool has_zar_extension(const char *path)
{
    const size_t length = strlen(path);
    return length >= 4 && strcasecmp(path + length - 4, ".zar") == 0;
}

bool nc_zar_attach(int fd)
{
    if (fd < 0) {
        return false;
    }
    pthread_mutex_lock(&g_mu);
    const bool already = find(fd) != NULL;
    pthread_mutex_unlock(&g_mu);
    if (already) {
        return true;
    }

    char path[1024];
    if (!nc_fold_fd_path(fd, path, sizeof(path))) {
        return false;
    }
    Error *err = NULL;
    XGridZarImage *image = xgrid_zar_image_open(path, &err);
    if (image == NULL) {
        if (err != NULL) {
            if (has_zar_extension(path)) {
                nc_log("xbased-native", "disc: %s", error_get_pretty(err));
            }
            error_free(err);
        }
        return false;
    }
    const uint64_t size = xgrid_zar_image_size(image);

    pthread_mutex_lock(&g_mu);
    if (find(fd) != NULL) {
        pthread_mutex_unlock(&g_mu);
        xgrid_zar_image_close(image);
        return true;
    }
    Zar *slot = NULL;
    for (int i = 0; i < MAX_ZARS && slot == NULL; i++) {
        slot = g_zar[i].fd < 0 ? &g_zar[i] : NULL;
    }
    if (slot != NULL) {
        slot->fd = fd;
        slot->image = image;
    }
    pthread_mutex_unlock(&g_mu);

    if (slot == NULL) {
        xgrid_zar_image_close(image);
        nc_log("xbased-native", "disc: too many ZArchive images open");
        return false;
    }
    nc_log("xbased-native", "disc: ZArchive image, %llu MiB",
           (unsigned long long)(size >> 20));
    return true;
}

void nc_zar_detach(int fd)
{
    XGridZarImage *image = NULL;
    pthread_mutex_lock(&g_mu);
    Zar *slot = find(fd);
    if (slot != NULL) {
        image = slot->image;
        slot->image = NULL;
        slot->fd = -1;
    }
    pthread_mutex_unlock(&g_mu);
    xgrid_zar_image_close(image);
}

bool nc_zar_is(int fd)
{
    pthread_mutex_lock(&g_mu);
    const bool present = find(fd) != NULL;
    pthread_mutex_unlock(&g_mu);
    return present;
}

uint64_t nc_zar_size(int fd)
{
    pthread_mutex_lock(&g_mu);
    Zar *slot = find(fd);
    XGridZarImage *image = slot != NULL ? slot->image : NULL;
    pthread_mutex_unlock(&g_mu);
    return image != NULL ? xgrid_zar_image_size(image) : 0;
}

bool nc_zar_read(int fd, void *buf, size_t len, uint64_t off)
{
    pthread_mutex_lock(&g_mu);
    Zar *slot = find(fd);
    XGridZarImage *image = slot != NULL ? slot->image : NULL;
    pthread_mutex_unlock(&g_mu);
    if (image == NULL) {
        return false;
    }
    const uint64_t size = xgrid_zar_image_size(image);
    if (off > size || len > size - off) {
        return false;
    }
    return len == 0 || xgrid_zar_image_read(image, off, buf, len) == 0;
}

#else /* !NC_HAVE_ZAR */

bool nc_zar_attach(int fd)
{
    (void)fd;
    return false;
}

void nc_zar_detach(int fd)
{
    (void)fd;
}

bool nc_zar_is(int fd)
{
    (void)fd;
    return false;
}

uint64_t nc_zar_size(int fd)
{
    (void)fd;
    return 0;
}

bool nc_zar_read(int fd, void *buf, size_t len, uint64_t off)
{
    (void)fd;
    (void)buf;
    (void)len;
    (void)off;
    return false;
}

#endif /* NC_HAVE_ZAR */
