/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * Copyright (c) 2024 Matt Borgerson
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

#include "renderer.h"

#define PGRAPH_VK_REPORT_CHUNK_SIZE 64

typedef struct QueryReportPoolChunk {
    struct QueryReportPoolChunk *next;
    QueryReport reports[PGRAPH_VK_REPORT_CHUNK_SIZE];
} QueryReportPoolChunk;

static void add_report_chunk(PGRAPHVkState *r)
{
    QueryReportPoolChunk *chunk = g_new0(QueryReportPoolChunk, 1);

    chunk->next = r->report_chunks;
    r->report_chunks = chunk;
    for (int i = PGRAPH_VK_REPORT_CHUNK_SIZE - 1; i >= 0; i--) {
        QueryReport *report = &chunk->reports[i];
        report->free_next = r->report_free_list;
        r->report_free_list = report;
    }
}

static QueryReport *acquire_report(PGRAPHVkState *r)
{
    if (r->report_free_list == NULL) {
        add_report_chunk(r);
    }

    QueryReport *report = r->report_free_list;
    r->report_free_list = report->free_next;
    report->free_next = NULL;
    report->clear = false;
    report->parameter = 0;
    report->query_count = 0;
    return report;
}

static void release_report(PGRAPHVkState *r, QueryReport *report)
{
    report->free_next = r->report_free_list;
    r->report_free_list = report;
}

void pgraph_vk_init_reports(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    QSIMPLEQ_INIT(&r->report_queue);
    r->num_queries_in_flight = 0;
    r->max_queries_in_flight = 1024;
    r->new_query_needed = false;
    r->query_in_flight = false;
    r->zpass_pixel_count_result = 0;
    r->report_chunks = NULL;
    r->report_free_list = NULL;
    r->query_results = g_new0(uint64_t, r->max_queries_in_flight);
    add_report_chunk(r);

    VkQueryPoolCreateInfo pool_create_info = (VkQueryPoolCreateInfo){
        .sType = VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO,
        .queryType = VK_QUERY_TYPE_OCCLUSION,
        .queryCount = r->max_queries_in_flight,
    };
    VK_CHECK(
        vkCreateQueryPool(r->device, &pool_create_info, NULL, &r->query_pool));
}

void pgraph_vk_finalize_reports(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    QSIMPLEQ_INIT(&r->report_queue);
    r->report_free_list = NULL;

    QueryReportPoolChunk *chunk = r->report_chunks;
    while (chunk != NULL) {
        QueryReportPoolChunk *next = chunk->next;
        g_free(chunk);
        chunk = next;
    }
    r->report_chunks = NULL;

    g_free(r->query_results);
    r->query_results = NULL;

    vkDestroyQueryPool(r->device, r->query_pool, NULL);
}

void pgraph_vk_clear_report_value(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    QueryReport *report = acquire_report(r);
    report->clear = true;
    report->query_count = r->num_queries_in_flight;
    QSIMPLEQ_INSERT_TAIL(&r->report_queue, report, entry);

    r->new_query_needed = true;
}

void pgraph_vk_get_report(NV2AState *d, uint32_t parameter)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    uint8_t type = GET_MASK(parameter, NV097_GET_REPORT_TYPE);
    assert(type == NV097_GET_REPORT_TYPE_ZPASS_PIXEL_CNT);

    QueryReport *report = acquire_report(r);
    report->parameter = parameter;
    report->query_count = r->num_queries_in_flight;
    QSIMPLEQ_INSERT_TAIL(&r->report_queue, report, entry);

    r->new_query_needed = true;
}

void pgraph_vk_process_pending_reports_internal(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    NV2A_VK_DGROUP_BEGIN("Processing queries");

    assert(!r->in_command_buffer);
    assert(r->num_queries_in_flight >= 0);
    assert(r->num_queries_in_flight <= r->max_queries_in_flight);

    // Fetch all query results after the producing fence has signaled.
    if (r->num_queries_in_flight > 0) {
        VK_CHECK(vkGetQueryPoolResults(
            r->device, r->query_pool, 0, r->num_queries_in_flight,
            (size_t)r->num_queries_in_flight * sizeof(uint64_t),
            r->query_results, sizeof(uint64_t), VK_QUERY_RESULT_64_BIT));
    }

    // Write out queries
    int num_results_counted = 0;
    const int result_divisor =
        pg->surface_scale_factor * pg->surface_scale_factor;

    QueryReport *report;
    while ((report = QSIMPLEQ_FIRST(&r->report_queue)) != NULL) {
        assert(report->query_count >= num_results_counted);
        assert(report->query_count <= r->num_queries_in_flight);

        while (num_results_counted < report->query_count) {
            r->zpass_pixel_count_result +=
                r->query_results[num_results_counted++];
        }

        if (report->clear) {
            NV2A_VK_DPRINTF("Cleared");
            r->zpass_pixel_count_result = 0;
        } else {
            pgraph_write_zpass_pixel_cnt_report(
                d, report->parameter,
                r->zpass_pixel_count_result / result_divisor);
        }

        QSIMPLEQ_REMOVE_HEAD(&r->report_queue, entry);
        release_report(r, report);
    }

    // Add remaining results
    while (num_results_counted < r->num_queries_in_flight) {
        r->zpass_pixel_count_result +=
            r->query_results[num_results_counted++];
    }

    r->num_queries_in_flight = 0;
    NV2A_VK_DGROUP_END();
}

bool pgraph_vk_process_pending_reports(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    uint32_t *dma_get = &d->pfifo.regs[NV_PFIFO_CACHE1_DMA_GET];
    uint32_t *dma_put = &d->pfifo.regs[NV_PFIFO_CACHE1_DMA_PUT];

    if (*dma_get != *dma_put || QSIMPLEQ_EMPTY(&r->report_queue)) {
        return false;
    }

    if (r->in_command_buffer) {
        pgraph_vk_finish(pg, VK_FINISH_REASON_STALLED);
    }

    /*
     * A deferred PRESENTING, FLIP_STALL or report submit owns the query
     * results until its fence signals. Poll without blocking the PFIFO thread
     * so an unrelated upload or present wait cannot hold up guest MMIO.
     */
    if (!r->command_buffer_fence_pending) {
        return false;
    }

    VkResult status = vkGetFenceStatus(r->device, r->command_buffer_fence);
    if (status == VK_NOT_READY) {
        return true;
    }
    VK_CHECK(status);

    pgraph_vk_wait_command_buffer(pg);
    return false;
}
