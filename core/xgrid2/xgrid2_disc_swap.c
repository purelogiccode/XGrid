/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - live disc change
 * request slot. See xgrid2_disc_swap.h.
 */
#include "xgrid2_disc_swap.h"

#include <pthread.h>
#include <stdio.h>
#include <string.h>

static pthread_mutex_t g_lock = PTHREAD_MUTEX_INITIALIZER;
static int g_status = XGRID_DISC_IDLE;
static Xgrid2DiscOp g_op = XGRID2_DISC_OP_NONE;
static bool g_busy;
static char g_path[XGRID2_DISC_PATH_MAX];
static char g_error[512];

void xgrid2_disc_swap_init(void)
{
    pthread_mutex_lock(&g_lock);
    g_status = XGRID_DISC_IDLE;
    g_op = XGRID2_DISC_OP_NONE;
    g_busy = false;
    g_path[0] = '\0';
    g_error[0] = '\0';
    pthread_mutex_unlock(&g_lock);
}

int xgrid2_disc_swap_status(void)
{
    pthread_mutex_lock(&g_lock);
    const int status = g_status;
    pthread_mutex_unlock(&g_lock);
    return status;
}

int xgrid2_disc_swap_error(char *out, size_t out_size)
{
    if (out == NULL || out_size == 0) {
        return -1;
    }
    pthread_mutex_lock(&g_lock);
    const int written = snprintf(out, out_size, "%s", g_error);
    pthread_mutex_unlock(&g_lock);
    return written >= 0 && (size_t)written < out_size ? 0 : -1;
}

static int request(Xgrid2DiscOp op, const char *path)
{
    if (op == XGRID2_DISC_OP_LOAD &&
        (path == NULL || path[0] == '\0' ||
         strlen(path) >= XGRID2_DISC_PATH_MAX)) {
        return -2;
    }
    pthread_mutex_lock(&g_lock);
    if (g_busy || g_op != XGRID2_DISC_OP_NONE ||
        g_status == XGRID_DISC_PENDING) {
        pthread_mutex_unlock(&g_lock);
        return -3;
    }
    g_op = op;
    g_busy = true;
    g_status = XGRID_DISC_PENDING;
    g_error[0] = '\0';
    if (op == XGRID2_DISC_OP_LOAD) {
        snprintf(g_path, sizeof(g_path), "%s", path);
    } else {
        g_path[0] = '\0';
    }
    pthread_mutex_unlock(&g_lock);
    return 0;
}

int xgrid2_disc_swap_request_load(const char *path)
{
    return request(XGRID2_DISC_OP_LOAD, path);
}

int xgrid2_disc_swap_request_eject(void)
{
    return request(XGRID2_DISC_OP_EJECT, NULL);
}

int xgrid2_disc_swap_take(char *path, size_t path_size)
{
    if (path != NULL && path_size > 0) {
        path[0] = '\0';
    }
    pthread_mutex_lock(&g_lock);
    const Xgrid2DiscOp op = g_op;
    if (op == XGRID2_DISC_OP_NONE) {
        pthread_mutex_unlock(&g_lock);
        return XGRID2_DISC_OP_NONE;
    }
    if (op == XGRID2_DISC_OP_LOAD && path != NULL && path_size > 0) {
        snprintf(path, path_size, "%s", g_path);
    }
    g_op = XGRID2_DISC_OP_NONE;
    pthread_mutex_unlock(&g_lock);
    return (int)op;
}

void xgrid2_disc_swap_complete(bool ok, const char *error)
{
    pthread_mutex_lock(&g_lock);
    g_busy = false;
    g_op = XGRID2_DISC_OP_NONE;
    g_status = ok ? XGRID_DISC_COMPLETED : XGRID_DISC_FAILED;
    snprintf(g_error, sizeof(g_error), "%s", ok ? "" : (error != NULL ? error : ""));
    if (ok) {
        g_error[0] = '\0';
    }
    pthread_mutex_unlock(&g_lock);
}
