/*
 * Geforce NV2A PGRAPH OpenGL Renderer
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2018-2024 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include <hw/xbox/nv2a/nv2a_int.h>
#include "renderer.h"

static unsigned int next_query_capacity(unsigned int capacity,
                                        unsigned int needed)
{
    unsigned int next = capacity < 16 ? 16 : capacity;

    while (next < needed) {
        if (next > UINT_MAX / 2) {
            return needed;
        }
        next *= 2;
    }
    return next;
}

static GLuint zpass_query_acquire(PGRAPHGLState *r)
{
    if (r->gl_zpass_pixel_count_query_pool_count > 0) {
        return r->gl_zpass_pixel_count_query_pool[
            --r->gl_zpass_pixel_count_query_pool_count];
    }

    GLuint query = 0;
    glGenQueries(1, &query);
    return query;
}

static void zpass_query_recycle(PGRAPHGLState *r, const GLuint *queries,
                                unsigned int count)
{
    if (count == 0) {
        return;
    }

    unsigned int needed = r->gl_zpass_pixel_count_query_pool_count + count;
    if (needed > r->gl_zpass_pixel_count_query_pool_capacity) {
        r->gl_zpass_pixel_count_query_pool_capacity =
            next_query_capacity(r->gl_zpass_pixel_count_query_pool_capacity,
                                needed);
        r->gl_zpass_pixel_count_query_pool =
            g_renew(GLuint, r->gl_zpass_pixel_count_query_pool,
                    r->gl_zpass_pixel_count_query_pool_capacity);
    }

    memcpy(r->gl_zpass_pixel_count_query_pool +
               r->gl_zpass_pixel_count_query_pool_count,
           queries, sizeof(GLuint) * count);
    r->gl_zpass_pixel_count_query_pool_count = needed;
}

void pgraph_gl_begin_zpass_query(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (r->gl_zpass_pixel_count_query_count ==
        r->gl_zpass_pixel_count_query_capacity) {
        r->gl_zpass_pixel_count_query_capacity =
            next_query_capacity(r->gl_zpass_pixel_count_query_capacity,
                                r->gl_zpass_pixel_count_query_count + 1);
        r->gl_zpass_pixel_count_queries =
            g_renew(GLuint, r->gl_zpass_pixel_count_queries,
                    r->gl_zpass_pixel_count_query_capacity);
    }

    GLuint query = zpass_query_acquire(r);
    r->gl_zpass_pixel_count_queries[
        r->gl_zpass_pixel_count_query_count++] = query;
    glBeginQuery(GL_SAMPLES_PASSED, query);
}

static void process_pending_report(NV2AState *d, QueryReport *report)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (report->clear) {
        r->zpass_pixel_count_result = 0;
        return;
    }

    uint8_t type = GET_MASK(report->parameter, NV097_GET_REPORT_TYPE);
    assert(type == NV097_GET_REPORT_TYPE_ZPASS_PIXEL_CNT);

    /* FIXME: Multisampling affects this (both: OGL and Xbox GPU),
     *        not sure if CLEARs also count
     */
    /* FIXME: What about clipping regions etc? */
    for (int i = 0; i < report->query_count; i++) {
        GLuint gl_query_result = 0;
        glGetQueryObjectuiv(report->queries[i], GL_QUERY_RESULT, &gl_query_result);
        gl_query_result /= pg->surface_scale_factor * pg->surface_scale_factor;
        r->zpass_pixel_count_result += gl_query_result;
    }

    if (report->query_count) {
        zpass_query_recycle(r, report->queries, report->query_count);
        g_free(report->queries);
    }

    if (report->fence != NULL) {
        glDeleteSync(report->fence);
        report->fence = NULL;
    }

    pgraph_write_zpass_pixel_cnt_report(d, report->parameter, r->zpass_pixel_count_result);
}

static bool report_queries_available(QueryReport *report)
{
    if (report->query_count == 0) {
        return true;
    }

    /*
     * A fence recorded after the report's queries tells us when the whole
     * batch has completed without querying every occlusion query object on
     * each poll. GL_SYNC_FLUSH_COMMANDS_BIT submits pending draws so a report
     * issued between flips still makes progress.
     */
    if (report->fence != NULL) {
        GLenum status = glClientWaitSync(report->fence,
                                         GL_SYNC_FLUSH_COMMANDS_BIT, 0);
        if (status == GL_ALREADY_SIGNALED ||
            status == GL_CONDITION_SATISFIED) {
            return true;
        }
        if (status == GL_TIMEOUT_EXPIRED) {
            return false;
        }
        /* Unexpected fence error: fall back to query availability. */
    }

    for (int i = 0; i < report->query_count; i++) {
        GLuint available = 0;
        glGetQueryObjectuiv(report->queries[i], GL_QUERY_RESULT_AVAILABLE,
                            &available);
        if (!available) {
            return false;
        }
    }

    return true;
}

bool pgraph_gl_process_pending_reports(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;
    QueryReport *report;

    /*
     * A save waits for this drain and may run after the FIFO is halted, so
     * finish every queued report even when a query is still in flight. Normal
     * ticks only retire reports whose results are available; the pfifo thread
     * polls until they are.
     */
    bool drain = qatomic_read(&r->report_drain_pending);

    while ((report = QSIMPLEQ_FIRST(&r->report_queue)) != NULL) {
        if (!drain && !report->clear &&
            !report_queries_available(report)) {
            return true;
        }

        process_pending_report(d, report);
        QSIMPLEQ_REMOVE_HEAD(&r->report_queue, entry);
        g_free(report);
    }

    if (drain) {
        qatomic_set(&r->report_drain_pending, false);
        qemu_event_set(&r->report_drain_complete);
    }

    return false;
}

void pgraph_gl_clear_report_value(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    /* FIXME: Does this have a value in parameter? Also does this (also?) modify
     *        the report memory block?
     */
    if (r->gl_zpass_pixel_count_query_count) {
        zpass_query_recycle(r, r->gl_zpass_pixel_count_queries,
                            r->gl_zpass_pixel_count_query_count);
        r->gl_zpass_pixel_count_query_count = 0;
    }

    QueryReport *report = g_new0(QueryReport, 1);
    report->clear = true;
    QSIMPLEQ_INSERT_TAIL(&r->report_queue, report, entry);
}

void pgraph_gl_init_reports(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    QSIMPLEQ_INIT(&r->report_queue);
    qatomic_set(&r->report_drain_pending, false);
    qemu_event_init(&r->report_drain_complete, false);
}

void pgraph_gl_get_report(NV2AState *d, uint32_t parameter)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    QueryReport *report = g_new0(QueryReport, 1);
    report->clear = false;
    report->parameter = parameter;
    report->query_count = r->gl_zpass_pixel_count_query_count;
    if (report->query_count) {
        report->queries = g_new(GLuint, report->query_count);
        memcpy(report->queries, r->gl_zpass_pixel_count_queries,
               sizeof(GLuint) * report->query_count);
        report->fence = glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
    } else {
        report->queries = NULL;
    }
    QSIMPLEQ_INSERT_TAIL(&r->report_queue, report, entry);

    r->gl_zpass_pixel_count_query_count = 0;
}

void pgraph_gl_finalize_reports(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    QueryReport *report, *next;
    QSIMPLEQ_FOREACH_SAFE (report, &r->report_queue, entry, next) {
        if (report->fence != NULL) {
            glDeleteSync(report->fence);
        }
        if (!report->clear && report->query_count) {
            glDeleteQueries(report->query_count, report->queries);
            g_free(report->queries);
        }
        QSIMPLEQ_REMOVE_HEAD(&r->report_queue, entry);
        g_free(report);
    }

    if (r->gl_zpass_pixel_count_query_count) {
        glDeleteQueries(r->gl_zpass_pixel_count_query_count,
                        r->gl_zpass_pixel_count_queries);
    }
    g_free(r->gl_zpass_pixel_count_queries);
    r->gl_zpass_pixel_count_queries = NULL;
    r->gl_zpass_pixel_count_query_count = 0;
    r->gl_zpass_pixel_count_query_capacity = 0;

    if (r->gl_zpass_pixel_count_query_pool_count) {
        glDeleteQueries(r->gl_zpass_pixel_count_query_pool_count,
                        r->gl_zpass_pixel_count_query_pool);
    }
    g_free(r->gl_zpass_pixel_count_query_pool);
    r->gl_zpass_pixel_count_query_pool = NULL;
    r->gl_zpass_pixel_count_query_pool_count = 0;
    r->gl_zpass_pixel_count_query_pool_capacity = 0;
}
