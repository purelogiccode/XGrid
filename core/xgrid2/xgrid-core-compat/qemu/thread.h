/*
 * Minimal QEMU thread primitives for the shared XGrid decoded-block cache.
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
#ifndef XGRID_QEMU_COMPAT_THREAD_H
#define XGRID_QEMU_COMPAT_THREAD_H

#include <pthread.h>
#include <stdlib.h>

typedef pthread_mutex_t QemuMutex;
typedef pthread_cond_t QemuCond;
typedef pthread_t QemuThread;

#define QEMU_THREAD_JOINABLE 0

static inline void qemu_mutex_init(QemuMutex *mutex)
{
    pthread_mutex_init(mutex, NULL);
}

static inline void qemu_mutex_destroy(QemuMutex *mutex)
{
    pthread_mutex_destroy(mutex);
}

static inline void qemu_mutex_lock(QemuMutex *mutex)
{
    pthread_mutex_lock(mutex);
}

static inline void qemu_mutex_unlock(QemuMutex *mutex)
{
    pthread_mutex_unlock(mutex);
}

static inline void qemu_cond_init(QemuCond *cond)
{
    pthread_cond_init(cond, NULL);
}

static inline void qemu_cond_destroy(QemuCond *cond)
{
    pthread_cond_destroy(cond);
}

static inline void qemu_cond_wait(QemuCond *cond, QemuMutex *mutex)
{
    pthread_cond_wait(cond, mutex);
}

static inline void qemu_cond_signal(QemuCond *cond)
{
    pthread_cond_signal(cond);
}

static inline void qemu_cond_broadcast(QemuCond *cond)
{
    pthread_cond_broadcast(cond);
}

static inline void qemu_thread_create(QemuThread *thread, const char *name,
                                      void *(*start_routine)(void *),
                                      void *arg, int mode)
{
    (void)name;
    (void)mode;
    if (pthread_create(thread, NULL, start_routine, arg) != 0) {
        abort();
    }
}

static inline void *qemu_thread_join(QemuThread *thread)
{
    void *result = NULL;
    pthread_join(*thread, &result);
    return result;
}

#endif /* XGRID_QEMU_COMPAT_THREAD_H */
