/*
 * XGrid media worker.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See xgrid-media-worker.h. One bounded worker parses a cold MEDIA PROBE or
 * MEDIA BROWSE on a private thread. The media readers own their file handles
 * and never touch the block graph, so a large CHD, CCI or ZArchive does not
 * stall the guest or the core main loop.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include "../events/xgrid-events.h"
#include "xgrid-media-image.h"
#include "xgrid-media-worker.h"

typedef struct XGridMediaJob {
    gint refs;
    QemuSemaphore done;
    bool browse;
    bool media_ok;
    char *path;
    int32_t indices[XGRID_MEDIA_MAX_BROWSE_DEPTH];
    uint32_t depth;
    char *json;
    struct XGridMediaJob *next;
} XGridMediaJob;

typedef struct XGridMediaWorker {
    GMutex lock;
    GCond cond;
    GThread *thread;
    XGridMediaJob *head;
    XGridMediaJob *tail;
    bool stopping;
} XGridMediaWorker;

static XGridMediaWorker *g_media_worker;
static gsize g_media_worker_once;

static void media_job_unref(XGridMediaJob *job)
{
    if (job == NULL) {
        return;
    }

    if (g_atomic_int_dec_and_test(&job->refs)) {
        qemu_sem_destroy(&job->done);
        g_free(job->json);
        g_free(job->path);
        g_free(job);
    }
}

static void media_emit_progress(const char *path, int percent)
{
    xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                          XGRID_EVENT_CODE_MEDIA_PROGRESS, "media", percent,
                          path);
}

static bool media_collect_entry(void *opaque, const XGridMediaEntry *entry)
{
    GArray *entries = opaque;

    g_array_append_val(entries, *entry);
    return true;
}

static int media_test_delay_ms(void)
{
    const char *text = getenv("XGRID_MEDIA_WORKER_TEST_DELAY_MS");

    if (text == NULL || text[0] == '\0') {
        return 0;
    }

    return atoi(text);
}

static void media_run_job(XGridMediaJob *job)
{
    XGridMediaInfo info;
    XGridMediaListing listing;
    GArray *entries;
    char error[512] = "";
    bool ok;
    int delay_ms = media_test_delay_ms();

    if (delay_ms > 0) {
        g_usleep((gulong)delay_ms * 1000u);
    }

    media_emit_progress(job->path, 0);
    media_emit_progress(job->path, 50);

    if (!job->browse) {
        ok = xgrid_media_image_probe(job->path, &info, error, sizeof(error));
        job->media_ok = ok;
        job->json = ok ? xgrid_media_info_to_json(&info, NULL) :
                         xgrid_media_error_to_json(error, NULL);
    } else {
        entries = g_array_new(FALSE, FALSE, sizeof(XGridMediaEntry));
        ok = xgrid_media_image_browse(job->path, job->indices, job->depth,
                                      media_collect_entry, entries, &listing,
                                      error, sizeof(error));
        job->media_ok = ok;
        job->json =
            ok ? xgrid_media_listing_to_json(
                     &listing, (const XGridMediaEntry *)entries->data, NULL) :
                 xgrid_media_error_to_json(error, NULL);
        g_array_free(entries, TRUE);
    }

    media_emit_progress(job->path, 100);
}

static gpointer media_worker_thread(gpointer opaque)
{
    XGridMediaWorker *worker = opaque;

    for (;;) {
        XGridMediaJob *job;

        g_mutex_lock(&worker->lock);
        while (worker->head == NULL && !worker->stopping) {
            g_cond_wait(&worker->cond, &worker->lock);
        }
        if (worker->head == NULL && worker->stopping) {
            g_mutex_unlock(&worker->lock);
            break;
        }

        job = worker->head;
        worker->head = job->next;
        if (worker->head == NULL) {
            worker->tail = NULL;
        }
        g_mutex_unlock(&worker->lock);

        media_run_job(job);
        qemu_sem_post(&job->done);
        media_job_unref(job);
    }

    return NULL;
}

static XGridMediaWorker *media_worker_get(void)
{
    if (g_once_init_enter(&g_media_worker_once)) {
        XGridMediaWorker *worker = g_new0(XGridMediaWorker, 1);

        g_mutex_init(&worker->lock);
        g_cond_init(&worker->cond);
        worker->thread =
            g_thread_new("xgrid-media", media_worker_thread, worker);
        g_media_worker = worker;
        g_once_init_leave(&g_media_worker_once, 1);
    }

    return g_media_worker;
}

static void media_job_enqueue(XGridMediaWorker *worker, XGridMediaJob *job)
{
    g_mutex_lock(&worker->lock);
    if (worker->tail != NULL) {
        worker->tail->next = job;
    } else {
        worker->head = job;
    }
    worker->tail = job;
    g_cond_broadcast(&worker->cond);
    g_mutex_unlock(&worker->lock);
}

static bool media_job_submit(XGridMediaJob *job, int timeout_ms, bool *media_ok,
                             XGridMediaWorkerStatus *status)
{
    XGridMediaWorker *worker = media_worker_get();

    *media_ok = false;
    *status = XGRID_MEDIA_WORKER_OK;

    if (worker == NULL) {
        *status = XGRID_MEDIA_WORKER_UNAVAILABLE;
        media_job_unref(job);
        return false;
    }

    g_atomic_int_inc(&job->refs);

    if (timeout_ms < 0) {
        timeout_ms = 0;
    }

    media_job_enqueue(worker, job);
    if (qemu_sem_timedwait(&job->done, timeout_ms) != 0 &&
        qemu_sem_timedwait(&job->done, 0) != 0) {
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_WARNING,
                              XGRID_EVENT_CODE_MEDIA_TIMEOUT, "media", 0,
                              job->path);
        *status = XGRID_MEDIA_WORKER_TIMEOUT;
        media_job_unref(job);
        return false;
    }

    *media_ok = job->media_ok;
    return true;
}

static XGridMediaJob *media_job_new(bool browse, const char *path,
                                    const int32_t *indices, uint32_t depth)
{
    XGridMediaJob *job = g_new0(XGridMediaJob, 1);

    job->refs = 1;
    job->browse = browse;
    job->path = g_strdup(path);
    qemu_sem_init(&job->done, 0);
    if (indices != NULL && depth > 0) {
        job->depth = MIN(depth, XGRID_MEDIA_MAX_BROWSE_DEPTH);
        memcpy(job->indices, indices, job->depth * sizeof(job->indices[0]));
    }

    return job;
}

char *xgrid_media_worker_probe(const char *path, int timeout_ms, bool *media_ok,
                               XGridMediaWorkerStatus *status)
{
    XGridMediaJob *job;
    char *json;

    if (path == NULL || path[0] == '\0') {
        *status = XGRID_MEDIA_WORKER_UNAVAILABLE;
        return NULL;
    }

    job = media_job_new(false, path, NULL, 0);
    if (!media_job_submit(job, timeout_ms, media_ok, status)) {
        return NULL;
    }

    json = job->json;
    job->json = NULL;
    media_job_unref(job);
    return json;
}

char *xgrid_media_worker_browse(const char *path, const int32_t *indices,
                                uint32_t depth, int timeout_ms, bool *media_ok,
                                XGridMediaWorkerStatus *status)
{
    XGridMediaJob *job;
    char *json;

    if (path == NULL || path[0] == '\0') {
        *status = XGRID_MEDIA_WORKER_UNAVAILABLE;
        return NULL;
    }

    job = media_job_new(true, path, indices, depth);
    if (!media_job_submit(job, timeout_ms, media_ok, status)) {
        return NULL;
    }

    json = job->json;
    job->json = NULL;
    media_job_unref(job);
    return json;
}
