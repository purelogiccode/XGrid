/*
 * Unit tests for Xbox NV2A OpenGL Z-pass report completion
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "renderer.h"

typedef struct FakeGlReportState {
    GLuint next_query;
    unsigned int gen_queries;
    unsigned int delete_queries;
    unsigned int query_result_calls;
    unsigned int query_available_calls;
    unsigned int fence_creates;
    unsigned int client_waits;
    unsigned int sync_deletes;
    bool fence_ready;
    GLenum forced_wait_status;
    GLuint query_available;
    GLuint query_results[32];

    unsigned int report_count;
    uint32_t report_parameters[8];
    uint32_t report_results[8];
} FakeGlReportState;

static FakeGlReportState fake;
static unsigned char fake_fences[8];

static void fake_glGenQueries(GLsizei n, GLuint *ids)
{
    g_assert_nonnull(ids);
    fake.gen_queries++;
    for (GLsizei i = 0; i < n; i++) {
        ids[i] = fake.next_query++;
    }
}

static void fake_glDeleteQueries(GLsizei n, const GLuint *ids)
{
    (void)ids;
    fake.delete_queries += (unsigned int)n;
}

static void fake_glBeginQuery(GLenum target, GLuint id)
{
    g_assert_cmpuint(target, ==, GL_SAMPLES_PASSED);
    g_assert_cmpuint(id, !=, 0);
}

static void fake_glGetQueryObjectuiv(GLuint id, GLenum pname, GLuint *params)
{
    g_assert_nonnull(params);
    g_assert_cmpuint(id, >, 0);
    g_assert_cmpuint(id, <, G_N_ELEMENTS(fake.query_results));

    if (pname == GL_QUERY_RESULT_AVAILABLE) {
        fake.query_available_calls++;
        *params = fake.query_available;
    } else {
        g_assert_cmpuint(pname, ==, GL_QUERY_RESULT);
        fake.query_result_calls++;
        *params = fake.query_results[id];
    }
}

static GLsync fake_glFenceSync(GLenum condition, GLbitfield flags)
{
    g_assert_cmpuint(condition, ==, GL_SYNC_GPU_COMMANDS_COMPLETE);
    g_assert_cmpuint(flags, ==, 0);
    GLsync fence =
        (GLsync)&fake_fences[fake.fence_creates % G_N_ELEMENTS(fake_fences)];
    fake.fence_creates++;
    return fence;
}

static GLenum fake_glClientWaitSync(GLsync sync, GLbitfield flags,
                                    GLuint64 timeout)
{
    g_assert_nonnull(sync);
    g_assert_cmpuint(flags, ==, GL_SYNC_FLUSH_COMMANDS_BIT);
    g_assert_cmpuint(timeout, ==, 0);
    fake.client_waits++;
    if (fake.forced_wait_status != 0) {
        return fake.forced_wait_status;
    }
    return fake.fence_ready ? GL_ALREADY_SIGNALED : GL_TIMEOUT_EXPIRED;
}

static void fake_glDeleteSync(GLsync sync)
{
    g_assert_nonnull(sync);
    fake.sync_deletes++;
}

void pgraph_write_zpass_pixel_cnt_report(NV2AState *d, uint32_t parameter,
                                         uint32_t result)
{
    (void)d;
    g_assert_cmpuint(fake.report_count, <,
                     G_N_ELEMENTS(fake.report_parameters));
    fake.report_parameters[fake.report_count] = parameter;
    fake.report_results[fake.report_count] = result;
    fake.report_count++;
}

/*
 * Route reports.c's GL calls through the deterministic fakes while keeping
 * the real epoxy declarations/types from renderer.h.
 */
#undef glGenQueries
#define glGenQueries fake_glGenQueries
#undef glDeleteQueries
#define glDeleteQueries fake_glDeleteQueries
#undef glBeginQuery
#define glBeginQuery fake_glBeginQuery
#undef glGetQueryObjectuiv
#define glGetQueryObjectuiv fake_glGetQueryObjectuiv
#undef glFenceSync
#define glFenceSync fake_glFenceSync
#undef glClientWaitSync
#define glClientWaitSync fake_glClientWaitSync
#undef glDeleteSync
#define glDeleteSync fake_glDeleteSync

#include "hw/xbox/nv2a/pgraph/gl/reports.c"

static void reset_fake_gl(void)
{
    memset(&fake, 0, sizeof(fake));
    fake.next_query = 1;
    fake.query_available = 1;
}

static NV2AState *create_report_state(unsigned int scale)
{
    NV2AState *d = g_new0(NV2AState, 1);
    PGRAPHGLState *r = g_new0(PGRAPHGLState, 1);

    d->pgraph.gl_renderer_state = r;
    d->pgraph.surface_scale_factor = scale;
    pgraph_gl_init_reports(d);
    return d;
}

static void destroy_report_state(NV2AState *d)
{
    PGRAPHGLState *r = d->pgraph.gl_renderer_state;

    pgraph_gl_finalize_reports(&d->pgraph);
    qemu_event_destroy(&r->report_drain_complete);
    g_free(r);
    g_free(d);
}

static void test_fence_poll_retires_report_and_recycles_queries(void)
{
    const uint32_t parameter = 0x00123456 | (1u << 24);
    reset_fake_gl();
    NV2AState *d = create_report_state(2);
    PGRAPHGLState *r = d->pgraph.gl_renderer_state;

    fake.query_results[1] = 40;
    fake.query_results[2] = 60;
    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_get_report(d, parameter);

    g_assert_cmpuint(fake.fence_creates, ==, 1);
    g_assert_false(QSIMPLEQ_EMPTY(&r->report_queue));

    /* Pending fences retire through one fence wait, not every query. */
    g_assert_true(pgraph_gl_process_pending_reports(d));
    g_assert_true(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.client_waits, ==, 2);
    g_assert_cmpuint(fake.query_available_calls, ==, 0);
    g_assert_cmpuint(fake.query_result_calls, ==, 0);
    g_assert_cmpuint(fake.report_count, ==, 0);

    fake.fence_ready = true;
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.client_waits, ==, 3);
    g_assert_cmpuint(fake.query_available_calls, ==, 0);
    g_assert_cmpuint(fake.query_result_calls, ==, 2);
    g_assert_cmpuint(fake.sync_deletes, ==, 1);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmpuint(fake.report_parameters[0], ==, parameter);
    g_assert_cmpuint(fake.report_results[0], ==, 25);
    g_assert_true(QSIMPLEQ_EMPTY(&r->report_queue));
    g_assert_cmpuint(r->gl_zpass_pixel_count_query_count, ==, 0);
    g_assert_cmpuint(r->gl_zpass_pixel_count_query_pool_count, ==, 2);

    /* Completed report queries return to the pooled allocation path. */
    pgraph_gl_begin_zpass_query(d);
    g_assert_cmpuint(fake.gen_queries, ==, 2);
    g_assert_cmpuint(r->gl_zpass_pixel_count_query_count, ==, 1);

    destroy_report_state(d);
}

static void test_fence_error_falls_back_to_query_availability(void)
{
    reset_fake_gl();
    NV2AState *d = create_report_state(1);

    fake.forced_wait_status = GL_WAIT_FAILED;
    fake.query_available = 0;
    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_get_report(d, 0x10 | (1u << 24));

    g_assert_true(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.client_waits, ==, 1);
    g_assert_cmpuint(fake.query_available_calls, ==, 1);
    g_assert_cmpuint(fake.report_count, ==, 0);

    fake.query_available = 1;
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.query_available_calls, ==, 2);
    g_assert_cmpuint(fake.report_count, ==, 1);

    destroy_report_state(d);
}

static void test_empty_report_completes_without_a_fence(void)
{
    reset_fake_gl();
    NV2AState *d = create_report_state(1);

    pgraph_gl_get_report(d, 0x20 | (1u << 24));
    g_assert_cmpuint(fake.fence_creates, ==, 0);
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.client_waits, ==, 0);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmpuint(fake.report_results[0], ==, 0);

    destroy_report_state(d);
}

static void test_report_drain_ignores_pending_fence(void)
{
    reset_fake_gl();
    NV2AState *d = create_report_state(1);
    PGRAPHGLState *r = d->pgraph.gl_renderer_state;

    fake.query_results[1] = 7;
    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_get_report(d, 0x30 | (1u << 24));

    qatomic_set(&r->report_drain_pending, true);
    qemu_event_reset(&r->report_drain_complete);
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.client_waits, ==, 0);
    g_assert_cmpuint(fake.query_result_calls, ==, 1);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmpuint(fake.report_results[0], ==, 7);
    g_assert_false(qatomic_read(&r->report_drain_pending));
    qemu_event_wait(&r->report_drain_complete);

    destroy_report_state(d);
}

static void test_clear_report_value_resets_result(void)
{
    reset_fake_gl();
    NV2AState *d = create_report_state(1);
    PGRAPHGLState *r = d->pgraph.gl_renderer_state;

    fake.query_results[1] = 12;
    fake.fence_ready = true;
    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_get_report(d, 0x40 | (1u << 24));
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(fake.report_results[0], ==, 12);

    pgraph_gl_begin_zpass_query(d);
    pgraph_gl_clear_report_value(d);
    g_assert_false(pgraph_gl_process_pending_reports(d));
    g_assert_cmpuint(r->zpass_pixel_count_result, ==, 0);
    g_assert_cmpuint(r->gl_zpass_pixel_count_query_pool_count, ==, 1);

    destroy_report_state(d);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/nv2a/gl-reports/fence-poll-recycles-queries",
                    test_fence_poll_retires_report_and_recycles_queries);
    g_test_add_func("/nv2a/gl-reports/fence-error-fallback",
                    test_fence_error_falls_back_to_query_availability);
    g_test_add_func("/nv2a/gl-reports/empty-report",
                    test_empty_report_completes_without_a_fence);
    g_test_add_func("/nv2a/gl-reports/drain-ignores-fence",
                    test_report_drain_ignores_pending_fence);
    g_test_add_func("/nv2a/gl-reports/clear-resets-result",
                    test_clear_report_value_resets_result);
    return g_test_run();
}
