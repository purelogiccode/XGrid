/*
 * Unit tests for Xbox NV2A Vulkan Z-pass report storage and polling
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "renderer.h"

int nv2a_vk_dgroup_indent;

typedef struct FakeVkReportState {
    unsigned int create_pool_calls;
    unsigned int destroy_pool_calls;
    unsigned int get_results_calls;
    unsigned int fence_status_calls;
    unsigned int finish_calls;
    FinishReason last_finish_reason;
    unsigned int wait_command_buffer_calls;
    VkResult fence_status;
    VkQueryResultFlags last_query_flags;
    size_t last_results_size;
    VkDeviceSize last_results_stride;
    uint64_t query_results[16];

    unsigned int report_count;
    uint32_t report_parameters[256];
    uint32_t report_results[256];
} FakeVkReportState;

static FakeVkReportState fake;

static VkResult fake_vkCreateQueryPool(VkDevice device,
                                       const VkQueryPoolCreateInfo *create_info,
                                       const VkAllocationCallbacks *allocator,
                                       VkQueryPool *query_pool)
{
    (void)device;
    (void)allocator;
    g_assert_nonnull(create_info);
    g_assert_cmpuint(create_info->sType, ==,
                     VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO);
    g_assert_cmpuint(create_info->queryType, ==, VK_QUERY_TYPE_OCCLUSION);
    g_assert_cmpuint(create_info->queryCount, >, 0);
    fake.create_pool_calls++;
    *query_pool = (VkQueryPool)(uintptr_t)0x1234;
    return VK_SUCCESS;
}

static void fake_vkDestroyQueryPool(VkDevice device, VkQueryPool query_pool,
                                    const VkAllocationCallbacks *allocator)
{
    (void)device;
    (void)allocator;
    g_assert_cmphex((uintptr_t)query_pool, ==, 0x1234);
    fake.destroy_pool_calls++;
}

static VkResult
fake_vkGetQueryPoolResults(VkDevice device, VkQueryPool query_pool,
                           uint32_t first_query, uint32_t query_count,
                           size_t data_size, void *data, VkDeviceSize stride,
                           VkQueryResultFlags flags)
{
    (void)device;
    g_assert_cmphex((uintptr_t)query_pool, ==, 0x1234);
    g_assert_cmpuint(first_query, ==, 0);
    g_assert_cmpuint(query_count, >, 0);
    g_assert_cmpuint(query_count, <=, G_N_ELEMENTS(fake.query_results));
    g_assert_cmpuint(data_size, ==, query_count * sizeof(uint64_t));
    g_assert_cmpuint(stride, ==, sizeof(uint64_t));
    g_assert_nonnull(data);

    fake.get_results_calls++;
    fake.last_query_flags = flags;
    fake.last_results_size = data_size;
    fake.last_results_stride = stride;
    memcpy(data, fake.query_results,
           MIN(data_size, sizeof(fake.query_results)));
    return VK_SUCCESS;
}

static VkResult fake_vkGetFenceStatus(VkDevice device, VkFence fence)
{
    (void)device;
    g_assert_nonnull(fence);
    fake.fence_status_calls++;
    return fake.fence_status;
}

void pgraph_vk_finish(PGRAPHState *pg, FinishReason why)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    g_assert_true(r->in_command_buffer);
    fake.finish_calls++;
    fake.last_finish_reason = why;
    r->in_command_buffer = false;
    r->command_buffer_fence_pending = true;
}

void pgraph_vk_wait_command_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    NV2AState *d = container_of(pg, NV2AState, pgraph);

    g_assert_true(r->command_buffer_fence_pending);
    g_assert_false(r->in_command_buffer);
    fake.wait_command_buffer_calls++;
    r->command_buffer_fence_pending = false;
    pgraph_vk_process_pending_reports_internal(d);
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

void xgrid_event_emit_code(uint32_t type, uint32_t level, uint32_t code,
                           const char *subsystem, int32_t value,
                           const char *message)
{
    (void)type;
    (void)level;
    (void)code;
    (void)subsystem;
    (void)value;
    (void)message;
    g_assert_not_reached();
}

static void reset_fake(void)
{
    memset(&fake, 0, sizeof(fake));
    fake.fence_status = VK_NOT_READY;
}

static NV2AState *create_report_state(unsigned int scale)
{
    NV2AState *d = g_new0(NV2AState, 1);
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = g_new0(PGRAPHVkState, 1);

    pg->vk_renderer_state = r;
    pg->surface_scale_factor = scale;
    r->device = (VkDevice)(uintptr_t)0x1;
    r->command_buffer_fence = (VkFence)(uintptr_t)0x2;
    pgraph_vk_init_reports(pg);
    return d;
}

static void destroy_report_state(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    pgraph_vk_finalize_reports(pg);
    g_free(r);
    g_free(d);
}

static uint32_t report_parameter(unsigned int offset)
{
    return offset | (NV097_GET_REPORT_TYPE_ZPASS_PIXEL_CNT << 24);
}

static void test_query_results_and_report_nodes_are_reused(void)
{
    reset_fake();
    NV2AState *d = create_report_state(2);
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    g_assert_nonnull(r->query_results);
    g_assert_nonnull(r->report_chunks);
    uint64_t *query_results = r->query_results;
    QueryReportPoolChunk *initial_chunk = r->report_chunks;

    fake.query_results[0] = 40;
    fake.query_results[1] = 60;
    r->num_queries_in_flight = 2;
    pgraph_vk_get_report(d, report_parameter(0x10));
    QueryReport *first_node = QSIMPLEQ_FIRST(&r->report_queue);
    g_assert_nonnull(first_node);

    pgraph_vk_process_pending_reports_internal(d);

    g_assert_cmpuint(fake.get_results_calls, ==, 1);
    g_assert_cmpuint(fake.last_query_flags, ==, VK_QUERY_RESULT_64_BIT);
    g_assert_cmpuint(fake.last_results_size, ==, 2 * sizeof(uint64_t));
    g_assert_cmpuint(fake.last_results_stride, ==, sizeof(uint64_t));
    g_assert_true(r->query_results == query_results);
    g_assert_true(QSIMPLEQ_EMPTY(&r->report_queue));
    g_assert_cmpuint(r->num_queries_in_flight, ==, 0);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmphex(fake.report_parameters[0], ==, report_parameter(0x10));
    g_assert_cmpuint(fake.report_results[0], ==, 25);

    /* The next report reuses both the result buffer and the report node. */
    fake.report_count = 0;
    fake.query_results[0] = 16;
    r->num_queries_in_flight = 1;
    pgraph_vk_get_report(d, report_parameter(0x20));
    g_assert_true(QSIMPLEQ_FIRST(&r->report_queue) == first_node);
    pgraph_vk_process_pending_reports_internal(d);

    g_assert_cmpuint(fake.get_results_calls, ==, 2);
    g_assert_true(r->query_results == query_results);
    g_assert_true(r->report_chunks == initial_chunk);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmphex(fake.report_parameters[0], ==, report_parameter(0x20));
    g_assert_cmpuint(fake.report_results[0], ==, 29);

    destroy_report_state(d);
    g_assert_cmpuint(fake.destroy_pool_calls, ==, 1);
}

static void test_deferred_report_finish_polls_fence(void)
{
    reset_fake();
    NV2AState *d = create_report_state(1);
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    fake.query_results[0] = 12;
    r->num_queries_in_flight = 1;
    r->in_command_buffer = true;
    pgraph_vk_get_report(d, report_parameter(0x30));

    /* A report inside an active command buffer submits asynchronously. */
    g_assert_true(pgraph_vk_process_pending_reports(d));
    g_assert_cmpuint(fake.finish_calls, ==, 1);
    g_assert_cmpuint(fake.last_finish_reason, ==, VK_FINISH_REASON_STALLED);
    g_assert_cmpuint(fake.wait_command_buffer_calls, ==, 0);
    g_assert_cmpuint(fake.fence_status_calls, ==, 1);
    g_assert_cmpuint(fake.report_count, ==, 0);
    g_assert_false(r->in_command_buffer);
    g_assert_true(r->command_buffer_fence_pending);

    /* While the fence is pending, poll without blocking the PFIFO thread. */
    g_assert_true(pgraph_vk_process_pending_reports(d));
    g_assert_cmpuint(fake.finish_calls, ==, 1);
    g_assert_cmpuint(fake.wait_command_buffer_calls, ==, 0);
    g_assert_cmpuint(fake.fence_status_calls, ==, 2);
    g_assert_cmpuint(fake.report_count, ==, 0);

    fake.fence_status = VK_SUCCESS;
    g_assert_false(pgraph_vk_process_pending_reports(d));
    g_assert_cmpuint(fake.wait_command_buffer_calls, ==, 1);
    g_assert_cmpuint(fake.report_count, ==, 1);
    g_assert_cmphex(fake.report_parameters[0], ==, report_parameter(0x30));
    g_assert_cmpuint(fake.report_results[0], ==, 12);
    g_assert_cmpuint(r->num_queries_in_flight, ==, 0);
    g_assert_false(r->command_buffer_fence_pending);

    destroy_report_state(d);
}

static void test_reports_accumulate_and_clear(void)
{
    reset_fake();
    NV2AState *d = create_report_state(1);
    PGRAPHVkState *r = d->pgraph.vk_renderer_state;

    fake.query_results[0] = 10;
    fake.query_results[1] = 20;
    fake.query_results[2] = 30;
    r->num_queries_in_flight = 2;
    pgraph_vk_get_report(d, report_parameter(0x40));
    r->num_queries_in_flight = 3;
    pgraph_vk_get_report(d, report_parameter(0x50));
    pgraph_vk_clear_report_value(d);

    pgraph_vk_process_pending_reports_internal(d);

    g_assert_cmpuint(fake.report_count, ==, 2);
    g_assert_cmphex(fake.report_parameters[0], ==, report_parameter(0x40));
    g_assert_cmpuint(fake.report_results[0], ==, 30);
    g_assert_cmphex(fake.report_parameters[1], ==, report_parameter(0x50));
    g_assert_cmpuint(fake.report_results[1], ==, 60);
    g_assert_cmpuint(r->zpass_pixel_count_result, ==, 0);
    g_assert_true(QSIMPLEQ_EMPTY(&r->report_queue));

    destroy_report_state(d);
}

static void test_report_pool_grows_past_chunk_size(void)
{
    reset_fake();
    NV2AState *d = create_report_state(1);
    PGRAPHVkState *r = d->pgraph.vk_renderer_state;
    QueryReportPoolChunk *initial_chunk = r->report_chunks;

    const unsigned int count = 130;
    for (unsigned int i = 0; i < count; i++) {
        pgraph_vk_get_report(d, report_parameter(i * 16));
    }
    g_assert_nonnull(initial_chunk);
    g_assert_true(r->report_chunks != initial_chunk);

    pgraph_vk_process_pending_reports_internal(d);

    g_assert_cmpuint(fake.get_results_calls, ==, 0);
    g_assert_cmpuint(fake.report_count, ==, count);
    for (unsigned int i = 0; i < count; i++) {
        g_assert_cmphex(fake.report_parameters[i], ==,
                        report_parameter(i * 16));
        g_assert_cmpuint(fake.report_results[i], ==, 0);
    }
    g_assert_true(QSIMPLEQ_EMPTY(&r->report_queue));

    destroy_report_state(d);
}

static void test_busy_fifo_defers_report_finish(void)
{
    reset_fake();
    NV2AState *d = create_report_state(1);
    PGRAPHVkState *r = d->pgraph.vk_renderer_state;

    d->pfifo.regs[NV_PFIFO_CACHE1_DMA_GET] = 0;
    d->pfifo.regs[NV_PFIFO_CACHE1_DMA_PUT] = 4;
    r->in_command_buffer = true;
    pgraph_vk_get_report(d, report_parameter(0x60));

    g_assert_false(pgraph_vk_process_pending_reports(d));
    g_assert_cmpuint(fake.finish_calls, ==, 0);
    g_assert_cmpuint(fake.fence_status_calls, ==, 0);

    destroy_report_state(d);
}

static void test_report_finish_reasons_defer(void)
{
    g_assert_true(
        pgraph_vk_finish_defers_host_wait(VK_FINISH_REASON_PRESENTING));
    g_assert_true(
        pgraph_vk_finish_defers_host_wait(VK_FINISH_REASON_FLIP_STALL));
    g_assert_true(pgraph_vk_finish_defers_host_wait(VK_FINISH_REASON_STALLED));
    g_assert_false(pgraph_vk_finish_defers_host_wait(VK_FINISH_REASON_FLUSH));
    g_assert_false(
        pgraph_vk_finish_defers_host_wait(VK_FINISH_REASON_NEED_BUFFER_SPACE));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    vkCreateQueryPool = fake_vkCreateQueryPool;
    vkDestroyQueryPool = fake_vkDestroyQueryPool;
    vkGetQueryPoolResults = fake_vkGetQueryPoolResults;
    vkGetFenceStatus = fake_vkGetFenceStatus;

    g_test_add_func("/nv2a/vk-reports/pool-and-results-reused",
                    test_query_results_and_report_nodes_are_reused);
    g_test_add_func("/nv2a/vk-reports/deferred-finish-polls-fence",
                    test_deferred_report_finish_polls_fence);
    g_test_add_func("/nv2a/vk-reports/accumulate-and-clear",
                    test_reports_accumulate_and_clear);
    g_test_add_func("/nv2a/vk-reports/pool-grows-past-chunk",
                    test_report_pool_grows_past_chunk_size);
    g_test_add_func("/nv2a/vk-reports/busy-fifo-defers-finish",
                    test_busy_fifo_defers_report_finish);
    g_test_add_func("/nv2a/vk-reports/finish-reasons-defer",
                    test_report_finish_reasons_defer);
    return g_test_run();
}
