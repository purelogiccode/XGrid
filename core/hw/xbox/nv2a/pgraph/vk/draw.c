/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * Copyright (c) 2024-2025 Matt Borgerson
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

#include "qemu/osdep.h"
#include "qemu/fast-hash.h"
#include "hw/xbox/nv2a/pgraph/glsl/interp.h"
#include "renderer.h"
#include "pipeline-cache.h"
#include "ui/xemu-vk-present.h"
#include <math.h>

static void init_pipeline_layouts(PGRAPHVkState *r);
static void finalize_pipeline_layouts(PGRAPHVkState *r);
static void gpl_parts_init(void);
static void gpl_parts_finalize(VkDevice device);
static void init_framebuffer_cache(PGRAPHVkState *r);
static void finalize_framebuffer_cache(PGRAPHVkState *r);

void pgraph_vk_draw_begin(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;

    NV2A_VK_DPRINTF("NV097_SET_BEGIN_END: 0x%x", d->pgraph.primitive_mode);

    uint32_t control_0 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0);
    bool mask_alpha = control_0 & NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
    bool mask_red = control_0 & NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE;
    bool mask_green = control_0 & NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;
    bool mask_blue = control_0 & NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE;
    bool color_write = mask_alpha || mask_red || mask_green || mask_blue;
    bool depth_test = control_0 & NV_PGRAPH_CONTROL_0_ZENABLE;
    bool stencil_test =
        pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1) & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE;
    bool is_nop_draw = !(color_write || depth_test || stencil_test);

    pgraph_vk_surface_update(d, true, true, depth_test || stencil_test);

    if (is_nop_draw) {
        NV2A_VK_DPRINTF("nop!");
        return;
    }
}

static bool fan_topology(PGRAPHState *pg)
{
    /*
     * Read the live PGRAPH state. This runs before begin_pre_draw() refreshes
     * the shader binding, so the binding can still describe the previous
     * primitive and would leave this fan unexpanded.
     */
    int polygon_mode = GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_SETUPRASTER),
                                NV_PGRAPH_SETUPRASTER_FRONTFACEMODE);
    int primitive_mode = pg->primitive_mode;

    return primitive_mode == PRIM_TYPE_TRIANGLE_FAN ||
           (primitive_mode == PRIM_TYPE_POLYGON &&
            polygon_mode == POLY_MODE_FILL);
}

static uint32_t fan_index_count(uint32_t vertex_count)
{
    return vertex_count >= 3 ? (vertex_count - 2) * 3 : 0;
}

static void write_fan_indices(uint32_t *indices, uint32_t base,
                              uint32_t vertex_count)
{
    for (uint32_t i = 1; i + 1 < vertex_count; i++) {
        uint32_t offset = (i - 1) * 3;
        indices[offset + 0] = base;
        indices[offset + 1] = base + i;
        indices[offset + 2] = base + i + 1;
    }
}

static void write_fan_indices_from_elements(uint32_t *indices,
                                            const uint32_t *elements,
                                            uint32_t element_count)
{
    for (uint32_t i = 1; i + 1 < element_count; i++) {
        uint32_t offset = (i - 1) * 3;
        indices[offset + 0] = elements[0];
        indices[offset + 1] = elements[i];
        indices[offset + 2] = elements[i + 1];
    }
}

static VkPrimitiveTopology pipeline_key_topology(const PipelineKey *key)
{
    int polygon_mode = key->shader_state.geom.polygon_front_mode;
    int primitive_mode = key->shader_state.geom.primitive_mode;

    if (primitive_mode == PRIM_TYPE_TRIANGLE_FAN ||
        (primitive_mode == PRIM_TYPE_POLYGON &&
         polygon_mode == POLY_MODE_FILL)) {
        /* The fan is submitted as an indexed triangle list. */
        return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
    }

    switch (primitive_mode) {
    case PRIM_TYPE_POINTS:
        return VK_PRIMITIVE_TOPOLOGY_POINT_LIST;
    case PRIM_TYPE_LINES:
        return VK_PRIMITIVE_TOPOLOGY_LINE_LIST;
    case PRIM_TYPE_LINE_LOOP:
        return VK_PRIMITIVE_TOPOLOGY_LINE_STRIP;
    case PRIM_TYPE_LINE_STRIP:
        return VK_PRIMITIVE_TOPOLOGY_LINE_STRIP;
    case PRIM_TYPE_TRIANGLES:
        return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
    case PRIM_TYPE_TRIANGLE_STRIP:
        return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP;
    case PRIM_TYPE_TRIANGLE_FAN:
        return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_FAN;
    case PRIM_TYPE_QUADS:
        return VK_PRIMITIVE_TOPOLOGY_LINE_LIST_WITH_ADJACENCY;
    case PRIM_TYPE_QUAD_STRIP:
        return VK_PRIMITIVE_TOPOLOGY_LINE_STRIP_WITH_ADJACENCY;
    case PRIM_TYPE_POLYGON:
        if (polygon_mode == POLY_MODE_LINE) {
            return VK_PRIMITIVE_TOPOLOGY_LINE_STRIP;
        } else if (polygon_mode == POLY_MODE_FILL) {
            return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_FAN;
        }
        assert(!"PRIM_TYPE_POLYGON with invalid polygon_mode");
        return 0;
    default:
        assert(!"Invalid primitive_mode");
        return 0;
    }
}

static void pipeline_cache_entry_init(Lru *lru, LruNode *node,
                                      const void *state)
{
    PipelineBinding *snode = container_of(node, PipelineBinding, node);
    snode->layout = VK_NULL_HANDLE;
    snode->pipeline = VK_NULL_HANDLE;
    snode->draw_time = 0;
    snode->has_dynamic_line_width = false;
    snode->usage_recorded = false;
    snode->shared_layout = false;
    snode->shared_pipeline = false;
    snode->uses_interpreter_shader = false;
    snode->async_pending = false;
    snode->async_id = 0;
}

static void pipeline_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, pipeline_cache);
    PipelineBinding *snode = container_of(node, PipelineBinding, node);

    assert((!r->in_command_buffer ||
            snode->draw_time < r->command_buffer_start_time) &&
           "Pipeline evicted while in use!");

    qatomic_inc(&g_nv2a_stats.pipeline_cache_evictions);

    if (snode->pipeline != VK_NULL_HANDLE && !snode->shared_pipeline) {
        vkDestroyPipeline(r->device, snode->pipeline, NULL);
    }
    snode->pipeline = VK_NULL_HANDLE;
    snode->shared_pipeline = false;
    snode->uses_interpreter_shader = false;
    snode->async_pending = false;
    snode->async_id = 0;

    if (!snode->shared_layout && snode->layout != VK_NULL_HANDLE) {
        vkDestroyPipelineLayout(r->device, snode->layout, NULL);
    }
    snode->layout = VK_NULL_HANDLE;
}

static bool pipeline_cache_entry_compare(Lru *lru, LruNode *node,
                                         const void *key)
{
    PipelineBinding *snode = container_of(node, PipelineBinding, node);
    return memcmp(&snode->key, key, sizeof(PipelineKey));
}

static void pgraph_vk_invalidate_draw_dynamic_state(PGRAPHVkState *r)
{
    r->draw_dynamic_state.eds_valid = false;
    r->draw_dynamic_state.blend_valid = false;
    r->draw_dynamic_state.vertex_input_valid = false;
    r->bound_descriptor_set = VK_NULL_HANDLE;
    r->bound_descriptor_layout = VK_NULL_HANDLE;
}

/*
 * Pipeline-cache snapshots are merged into a scratch cache, serialized and
 * written to disk by a worker thread so driver serialization/merge locks and
 * multi-megabyte cache writes never stall the render thread.  Pipeline usage
 * serialization is built on the same worker from the generation-protected
 * usage table instead of copying pipeline keys on the render thread.
 */
typedef struct PipelineCacheSaver {
    QemuMutex lock;
    QemuCond cond;
    QemuThread thread;
    PGRAPHVkState *r;
    bool pipeline_requested;
    bool usage_requested;
    bool pipeline_pending;
    bool usage_pending;
    bool started;
    bool stopping;
} PipelineCacheSaver;

#define PIPELINE_CACHE_SAVE_INTERVAL_US (10 * 1000 * 1000)

static PipelineCacheSaver pipeline_cache_saver;
static bool pipeline_cache_dirty;
static int64_t pipeline_cache_last_save_us;

static QemuMutex pipeline_usage_lock;
static uint64_t pipeline_usage_generation;

static void prewarm_init(PGRAPHVkState *r, GByteArray *cache_data);
static void prewarm_shutdown(PGRAPHVkState *r);
static void prewarm_record_pipeline(const PipelineKey *key,
                                    uint32_t num_bindings,
                                    uint32_t num_attributes);
static void pipeline_cache_save_usage(void);
static GByteArray *prewarm_usage_snapshot_locked(void);
static void prewarm_process_results(PGRAPHState *pg);
static bool prewarm_enqueue_live(const PipelineKey *key,
                                 uint32_t num_bindings,
                                 uint32_t num_attributes, uint64_t id);
static bool pipeline_usage_dirty;

static void pipeline_cache_write_snapshot(VkDevice device,
                                          VkPipelineCache snapshot)
{
    size_t size = 0;
    g_autofree void *data = NULL;

    if (vkGetPipelineCacheData(device, snapshot, &size, NULL) == VK_SUCCESS &&
        size > 0) {
        data = g_malloc(size);
        if (vkGetPipelineCacheData(device, snapshot, &size, data) !=
                VK_SUCCESS ||
            size == 0) {
            size = 0;
        }
    }
    vkDestroyPipelineCache(device, snapshot, NULL);
    if (size > 0) {
        pgraph_vk_cache_store("pipeline-cache.bin", data, size);
    }
}

static VkPipelineCache pipeline_cache_snapshot_live(PGRAPHVkState *r)
{
    VkPipelineCacheCreateInfo cache_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO,
    };
    VkPipelineCache snapshot = VK_NULL_HANDLE;

    if (vkCreatePipelineCache(r->device, &cache_info, NULL, &snapshot) !=
        VK_SUCCESS) {
        return VK_NULL_HANDLE;
    }
    qemu_mutex_lock(&r->pipeline_cache_lock);
    VkResult result =
        vkMergePipelineCaches(r->device, snapshot, 1, &r->vk_pipeline_cache);
    qemu_mutex_unlock(&r->pipeline_cache_lock);
    if (result != VK_SUCCESS) {
        vkDestroyPipelineCache(r->device, snapshot, NULL);
        return VK_NULL_HANDLE;
    }
    return snapshot;
}

static void *pipeline_cache_save_thread(void *opaque)
{
    PipelineCacheSaver *saver = opaque;

    for (;;) {
        qemu_mutex_lock(&saver->lock);
        while (!saver->pipeline_requested && !saver->usage_requested &&
               !saver->stopping) {
            qemu_cond_wait(&saver->cond, &saver->lock);
        }
        bool do_pipeline = saver->pipeline_requested;
        bool do_usage = saver->usage_requested;
        saver->pipeline_requested = false;
        saver->usage_requested = false;
        bool done = !do_pipeline && !do_usage && saver->stopping;
        qemu_mutex_unlock(&saver->lock);

        if (done) {
            break;
        }
        if (do_pipeline) {
            VkPipelineCache snapshot =
                pipeline_cache_snapshot_live(saver->r);
            if (snapshot != VK_NULL_HANDLE) {
                pipeline_cache_write_snapshot(saver->r->device, snapshot);
            }
        }
        if (do_usage) {
            pipeline_cache_save_usage();
        }
        if (do_pipeline || do_usage) {
            qemu_mutex_lock(&saver->lock);
            if (do_pipeline) {
                saver->pipeline_pending = false;
            }
            if (do_usage) {
                saver->usage_pending = false;
            }
            qemu_mutex_unlock(&saver->lock);
        }
    }
    return NULL;
}

static void pipeline_cache_saver_start(PGRAPHVkState *r)
{
    assert(!pipeline_cache_saver.started);

    pipeline_cache_saver.r = r;
    pipeline_cache_saver.pipeline_requested = false;
    pipeline_cache_saver.usage_requested = false;
    pipeline_cache_saver.pipeline_pending = false;
    pipeline_cache_saver.usage_pending = false;
    pipeline_cache_saver.stopping = false;
    qemu_mutex_init(&pipeline_cache_saver.lock);
    qemu_cond_init(&pipeline_cache_saver.cond);
    qemu_thread_create(&pipeline_cache_saver.thread, "nv2a.vk.pcache",
                       pipeline_cache_save_thread, &pipeline_cache_saver,
                       QEMU_THREAD_JOINABLE);
    pipeline_cache_saver.started = true;
}

static void pipeline_cache_saver_stop(void)
{
    if (!pipeline_cache_saver.started) {
        return;
    }

    qemu_mutex_lock(&pipeline_cache_saver.lock);
    pipeline_cache_saver.stopping = true;
    qemu_cond_signal(&pipeline_cache_saver.cond);
    qemu_mutex_unlock(&pipeline_cache_saver.lock);

    qemu_thread_join(&pipeline_cache_saver.thread);
    qemu_mutex_destroy(&pipeline_cache_saver.lock);
    qemu_cond_destroy(&pipeline_cache_saver.cond);
    pipeline_cache_saver.started = false;
    pipeline_cache_saver.pipeline_requested = false;
    pipeline_cache_saver.usage_requested = false;
    pipeline_cache_saver.pipeline_pending = false;
    pipeline_cache_saver.usage_pending = false;
    pipeline_cache_saver.r = NULL;
}

static void init_pipeline_cache(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    g_autoptr(GByteArray) cache_data =
        pgraph_vk_cache_load("pipeline-cache.bin");

    VkPipelineCacheCreateInfo cache_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO,
        .flags = 0,
        .initialDataSize = cache_data ? cache_data->len : 0,
        .pInitialData = cache_data ? cache_data->data : NULL,
        .pNext = NULL,
    };
    VkResult result = vkCreatePipelineCache(r->device, &cache_info, NULL,
                                            &r->vk_pipeline_cache);
    if (result != VK_SUCCESS && cache_data != NULL) {
        /* A cache from another driver or a corrupt file must only cost a
         * rebuild, never the machine. */
        cache_info.initialDataSize = 0;
        cache_info.pInitialData = NULL;
        result = vkCreatePipelineCache(r->device, &cache_info, NULL,
                                       &r->vk_pipeline_cache);
    }
    VK_CHECK(result);

    const size_t pipeline_cache_size = 2048;
    lru_init(&r->pipeline_cache);
    r->pipeline_cache_entries =
        g_malloc_n(pipeline_cache_size, sizeof(PipelineBinding));
    assert(r->pipeline_cache_entries != NULL);
    for (int i = 0; i < pipeline_cache_size; i++) {
        lru_add_free(&r->pipeline_cache, &r->pipeline_cache_entries[i].node);
    }

    r->pipeline_cache.init_node = pipeline_cache_entry_init;
    r->pipeline_cache.compare_nodes = pipeline_cache_entry_compare;
    r->pipeline_cache.post_node_evict = pipeline_cache_entry_post_evict;

    pipeline_cache_dirty = false;
    pipeline_cache_last_save_us = 0;
    r->retired_pipelines =
        g_array_new(false, false, sizeof(VkPipeline));
    r->next_pipeline_job_id = 1;
    qemu_mutex_init(&r->pipeline_cache_lock);
    qemu_mutex_init(&pipeline_usage_lock);
    pipeline_cache_saver_start(r);
    pgraph_vk_interpreter_pipeline_cache_init();
    if (r->graphics_pipeline_library) {
        gpl_parts_init();
    }
    prewarm_init(r, cache_data);
}

static void finalize_pipeline_cache(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    pipeline_cache_saver_stop();
    prewarm_shutdown(r);

    lru_flush(&r->pipeline_cache);
    g_free(r->pipeline_cache_entries);
    r->pipeline_cache_entries = NULL;

    if (r->retired_pipelines) {
        for (guint i = 0; i < r->retired_pipelines->len; i++) {
            VkPipeline pipeline =
                g_array_index(r->retired_pipelines, VkPipeline, i);
            vkDestroyPipeline(r->device, pipeline, NULL);
        }
        g_array_free(r->retired_pipelines, true);
        r->retired_pipelines = NULL;
    }

    pgraph_vk_interpreter_pipeline_cache_finalize(r->device);
    if (r->graphics_pipeline_library) {
        gpl_parts_finalize(r->device);
    }

    if (pipeline_cache_dirty && r->vk_pipeline_cache != VK_NULL_HANDLE) {
        VkPipelineCache snapshot = pipeline_cache_snapshot_live(r);
        if (snapshot != VK_NULL_HANDLE) {
            pipeline_cache_write_snapshot(r->device, snapshot);
        }
    }
    pipeline_cache_dirty = false;
    pipeline_cache_last_save_us = 0;

    if (r->vk_pipeline_cache != VK_NULL_HANDLE) {
        vkDestroyPipelineCache(r->device, r->vk_pipeline_cache, NULL);
        r->vk_pipeline_cache = VK_NULL_HANDLE;
    }
    qemu_mutex_destroy(&r->pipeline_cache_lock);
    qemu_mutex_destroy(&pipeline_usage_lock);
}

void pgraph_vk_mark_pipeline_cache_dirty(void)
{
    pipeline_cache_dirty = true;
}

void pgraph_vk_save_pipeline_cache(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    int64_t now;

    if (r == NULL || r->vk_pipeline_cache == VK_NULL_HANDLE ||
        !pipeline_cache_saver.started) {
        return;
    }

    qemu_mutex_lock(&pipeline_usage_lock);
    bool usage_dirty = pipeline_usage_dirty;
    qemu_mutex_unlock(&pipeline_usage_lock);
    if (!pipeline_cache_dirty && !usage_dirty) {
        return;
    }

    now = g_get_monotonic_time();
    if (pipeline_cache_last_save_us != 0 &&
        now - pipeline_cache_last_save_us <
            PIPELINE_CACHE_SAVE_INTERVAL_US) {
        return;
    }

    qemu_mutex_lock(&pipeline_cache_saver.lock);
    bool request_pipeline =
        pipeline_cache_dirty && !pipeline_cache_saver.pipeline_pending;
    bool request_usage =
        usage_dirty && !pipeline_cache_saver.usage_pending;
    if (request_pipeline) {
        pipeline_cache_saver.pipeline_requested = true;
        pipeline_cache_saver.pipeline_pending = true;
        pipeline_cache_dirty = false;
    }
    if (request_usage) {
        pipeline_cache_saver.usage_requested = true;
        pipeline_cache_saver.usage_pending = true;
    }
    if (request_pipeline || request_usage) {
        pipeline_cache_last_save_us = now;
        qemu_cond_signal(&pipeline_cache_saver.cond);
    }
    qemu_mutex_unlock(&pipeline_cache_saver.lock);
}

static char const *const quad_glsl =
    "#version 450\n"
    "void main()\n"
    "{\n"
    "    float x = -1.0 + float((gl_VertexIndex & 1) << 2);\n"
    "    float y = -1.0 + float((gl_VertexIndex & 2) << 1);\n"
    "    gl_Position = vec4(x, y, 0, 1);\n"
    "}\n";

static char const *const solid_frag_glsl =
    "#version 450\n"
    "layout(location = 0) out vec4 fragColor;\n"
    "void main()\n"
    "{\n"
    "    fragColor = vec4(1.0);"
    "}\n";

static void init_clear_shaders(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    r->quad_vert_module = pgraph_vk_create_shader_module_from_glsl(
        r, VK_SHADER_STAGE_VERTEX_BIT, quad_glsl);
    r->solid_frag_module = pgraph_vk_create_shader_module_from_glsl(
        r, VK_SHADER_STAGE_FRAGMENT_BIT, solid_frag_glsl);
}

static void finalize_clear_shaders(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    pgraph_vk_destroy_shader_module(r, r->quad_vert_module);
    pgraph_vk_destroy_shader_module(r, r->solid_frag_module);
}

static void init_render_passes(PGRAPHVkState *r)
{
    r->render_passes = g_array_new(false, false, sizeof(RenderPass));
}

static void finalize_render_passes(PGRAPHVkState *r)
{
    for (int i = 0; i < r->render_passes->len; i++) {
        RenderPass *p = &g_array_index(r->render_passes, RenderPass, i);
        vkDestroyRenderPass(r->device, p->render_pass, NULL);
    }
    g_array_free(r->render_passes, true);
    r->render_passes = NULL;
}

void pgraph_vk_init_pipelines(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    init_pipeline_layouts(r);
    init_clear_shaders(pg);
    init_pipeline_cache(pg);
    init_render_passes(r);
    init_framebuffer_cache(r);

    VkSemaphoreCreateInfo semaphore_info = {
        .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO
    };
    VK_CHECK(vkCreateSemaphore(r->device, &semaphore_info, NULL,
                               &r->command_buffer_semaphore));

    VkFenceCreateInfo fence_info = {
        .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
    };
    VK_CHECK(
        vkCreateFence(r->device, &fence_info, NULL, &r->command_buffer_fence));
}

void pgraph_vk_finalize_pipelines(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    finalize_clear_shaders(pg);
    finalize_pipeline_cache(pg);
    finalize_pipeline_layouts(r);
    finalize_framebuffer_cache(r);
    finalize_render_passes(r);

    vkDestroyFence(r->device, r->command_buffer_fence, NULL);
    vkDestroySemaphore(r->device, r->command_buffer_semaphore, NULL);
}

static void init_render_pass_state(PGRAPHState *pg, RenderPassState *state)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    state->color_format = r->color_binding ?
                              r->color_binding->host_fmt.vk_format :
                              VK_FORMAT_UNDEFINED;
    state->zeta_format = r->zeta_binding ? r->zeta_binding->host_fmt.vk_format :
                                           VK_FORMAT_UNDEFINED;
}

static VkResult create_render_pass_device(VkDevice device,
                                          const RenderPassState *state,
                                          VkRenderPass *out_render_pass)
{
    NV2A_VK_DPRINTF("Creating render pass");

    VkAttachmentDescription attachments[2];
    int num_attachments = 0;

    bool color = state->color_format != VK_FORMAT_UNDEFINED;
    bool zeta = state->zeta_format != VK_FORMAT_UNDEFINED;

    VkAttachmentReference color_reference;
    if (color) {
        attachments[num_attachments] = (VkAttachmentDescription){
            .format = state->color_format,
            .samples = VK_SAMPLE_COUNT_1_BIT,
            .loadOp = VK_ATTACHMENT_LOAD_OP_LOAD,
            .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
            .stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE,
            .stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE,
            .initialLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
            .finalLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        };
        color_reference = (VkAttachmentReference){
            num_attachments, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL
        };
        num_attachments++;
    }

    VkAttachmentReference depth_reference;
    if (zeta) {
        attachments[num_attachments] = (VkAttachmentDescription){
            .format = state->zeta_format,
            .samples = VK_SAMPLE_COUNT_1_BIT,
            .loadOp = VK_ATTACHMENT_LOAD_OP_LOAD,
            .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
            .stencilLoadOp = VK_ATTACHMENT_LOAD_OP_LOAD,
            .stencilStoreOp = VK_ATTACHMENT_STORE_OP_STORE,
            .initialLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL,
            .finalLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL,
        };
        depth_reference = (VkAttachmentReference){
            num_attachments, VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL,
        };
        num_attachments++;
    }

    VkSubpassDependency dependency = {
        .srcSubpass = VK_SUBPASS_EXTERNAL,
    };

    if (color) {
        dependency.srcStageMask |=
            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
        dependency.srcAccessMask |= VK_ACCESS_COLOR_ATTACHMENT_READ_BIT |
                                    VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
        dependency.dstStageMask |=
            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
        dependency.dstAccessMask |= VK_ACCESS_COLOR_ATTACHMENT_READ_BIT |
                                    VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
    }

    if (zeta) {
        dependency.srcStageMask |=
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT |
            VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        dependency.srcAccessMask |=
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        dependency.dstStageMask |=
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT |
            VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        dependency.dstAccessMask |=
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
    }

    VkSubpassDescription subpass = {
        .pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS,
        .colorAttachmentCount = color ? 1 : 0,
        .pColorAttachments = color ? &color_reference : NULL,
        .pDepthStencilAttachment = zeta ? &depth_reference : NULL,
    };

    VkRenderPassCreateInfo renderpass_create_info = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO,
        .attachmentCount = num_attachments,
        .pAttachments = attachments,
        .subpassCount = 1,
        .pSubpasses = &subpass,
        .dependencyCount = 1,
        .pDependencies = &dependency,
    };
    return vkCreateRenderPass(device, &renderpass_create_info, NULL,
                              out_render_pass);
}

static VkRenderPass add_new_render_pass(PGRAPHVkState *r, RenderPassState *state)
{
    RenderPass new_pass;
    memcpy(&new_pass.state, state, sizeof(*state));
    VK_CHECK(create_render_pass_device(r->device, state,
                                       &new_pass.render_pass));
    g_array_append_vals(r->render_passes, &new_pass, 1);
    return new_pass.render_pass;
}

static VkRenderPass get_render_pass(PGRAPHVkState *r, RenderPassState *state)
{
    for (int i = 0; i < r->render_passes->len; i++) {
        RenderPass *p = &g_array_index(r->render_passes, RenderPass, i);
        if (!memcmp(&p->state, state, sizeof(*state))) {
            return p->render_pass;
        }
    }
    return add_new_render_pass(r, state);
}

static uint32_t pipeline_capability_mask(const PGRAPHVkState *r)
{
    uint32_t mask = 0;
    if (r->extended_dynamic_state) {
        mask |= 1u << 0;
    }
    if (r->vertex_input_dynamic_state) {
        mask |= 1u << 1;
    }
    if (r->graphics_pipeline_library) {
        mask |= 1u << 2;
    }
    if (r->enabled_physical_device_features.wideLines) {
        mask |= 1u << 3;
    }
    if (r->enabled_physical_device_features.geometryShader) {
        mask |= 1u << 4;
    }
    if (r->enabled_physical_device_features.logicOp) {
        mask |= 1u << 5;
    }
    return mask;
}

static void init_pipeline_layouts(PGRAPHVkState *r)
{
    const int max_attrs = r->use_push_constants_for_uniform_attrs
                              ? NV2A_VERTEXSHADER_ATTRIBUTES
                              : 0;
    for (int i = 0; i <= max_attrs; i++) {
        VkPushConstantRange range;
        VkPipelineLayoutCreateInfo info = {
            .sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
            .setLayoutCount = 1,
            .pSetLayouts = &r->descriptor_set_layout,
        };
        if (i > 0) {
            range = (VkPushConstantRange){
                .stageFlags = VK_SHADER_STAGE_VERTEX_BIT,
                .offset = 0,
                .size = (uint32_t)(i * 4 * sizeof(float)),
            };
            info.pushConstantRangeCount = 1;
            info.pPushConstantRanges = &range;
        }
        VK_CHECK(vkCreatePipelineLayout(r->device, &info, NULL,
                                        &r->pipeline_layouts[i]));
    }
}

static void finalize_pipeline_layouts(PGRAPHVkState *r)
{
    for (int i = 0; i <= NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        if (r->pipeline_layouts[i] != VK_NULL_HANDLE) {
            vkDestroyPipelineLayout(r->device, r->pipeline_layouts[i], NULL);
            r->pipeline_layouts[i] = VK_NULL_HANDLE;
        }
    }
}

static VkPipelineLayout pipeline_layout_for_key(PGRAPHVkState *r,
                                                const PipelineKey *key)
{
    int attrs = 0;
    if (r->use_push_constants_for_uniform_attrs) {
        attrs = __builtin_popcount(key->shader_state.vsh.uniform_attrs);
        if (attrs > NV2A_VERTEXSHADER_ATTRIBUTES) {
            attrs = 0;
        }
    }
    return r->pipeline_layouts[attrs];
}

enum {
    GPL_PART_VI,
    GPL_PART_PRE,
    GPL_PART_FS,
    GPL_PART_OUT,
    GPL_PART_COUNT,
};

#define GPL_PART_TABLE_SIZE 4096u

typedef struct GplPartCache {
    QemuMutex lock;
    bool initialized;
    uint64_t hashes[GPL_PART_COUNT][GPL_PART_TABLE_SIZE];
    VkPipeline pipelines[GPL_PART_COUNT][GPL_PART_TABLE_SIZE];
    uint32_t counts[GPL_PART_COUNT];
} GplPartCache;

static GplPartCache gpl_part_cache;

static void gpl_parts_init(void)
{
    memset(&gpl_part_cache, 0, sizeof(gpl_part_cache));
    qemu_mutex_init(&gpl_part_cache.lock);
    gpl_part_cache.initialized = true;
}

static void gpl_parts_finalize(VkDevice device)
{
    if (!gpl_part_cache.initialized) {
        return;
    }
    for (unsigned kind = 0; kind < GPL_PART_COUNT; kind++) {
        for (unsigned i = 0; i < GPL_PART_TABLE_SIZE; i++) {
            if (gpl_part_cache.hashes[kind][i] != 0) {
                vkDestroyPipeline(device, gpl_part_cache.pipelines[kind][i],
                                  NULL);
            }
        }
    }
    qemu_mutex_destroy(&gpl_part_cache.lock);
    memset(&gpl_part_cache, 0, sizeof(gpl_part_cache));
}

static uint64_t gpl_part_hash(const void *key, size_t size)
{
    uint64_t hash = fast_hash(key, size);
    return hash ? hash : 1;
}

typedef struct GplViKey {
    VkPrimitiveTopology topology;
    uint32_t num_bindings;
    uint32_t num_attributes;
    VkVertexInputBindingDescription bindings[NV2A_VERTEXSHADER_ATTRIBUTES];
    VkVertexInputAttributeDescription attributes[NV2A_VERTEXSHADER_ATTRIBUTES];
} GplViKey;

typedef struct GplPreKey {
    VshState vsh;
    GeomState geom;
    RenderPassState render_pass_state;
    VkCullModeFlags cull_mode;
    VkFrontFace front_face;
    VkPolygonMode polygon_mode;
    uint32_t push_attrs;
    uint32_t interpreter;
} GplPreKey;

typedef struct GplFsKey {
    PshState psh;
    RenderPassState render_pass_state;
    uint32_t push_attrs;
    uint32_t control_0;
    uint32_t control_1;
    uint32_t control_2;
    uint32_t interpreter;
} GplFsKey;

typedef struct GplOutKey {
    RenderPassState render_pass_state;
    uint32_t blend;
    uint32_t color_write_mask;
    uint32_t push_attrs;
    uint32_t color;
} GplOutKey;

static VkPipeline gpl_part_get(PGRAPHVkState *r, VkPipelineCache cache,
                               unsigned kind, uint64_t hash,
                               const VkGraphicsPipelineCreateInfo *ci)
{
    const uint32_t mask = GPL_PART_TABLE_SIZE - 1;
    if (!gpl_part_cache.initialized) {
        return VK_NULL_HANDLE;
    }

    qemu_mutex_lock(&gpl_part_cache.lock);
    for (uint32_t n = 0, i = (uint32_t)hash & mask; n < GPL_PART_TABLE_SIZE;
         n++, i = (i + 1) & mask) {
        const uint64_t stored = gpl_part_cache.hashes[kind][i];
        if (stored == 0) {
            break;
        }
        if (stored == hash) {
            VkPipeline pipeline = gpl_part_cache.pipelines[kind][i];
            qemu_mutex_unlock(&gpl_part_cache.lock);
            return pipeline;
        }
    }
    const bool room =
        gpl_part_cache.counts[kind] < (GPL_PART_TABLE_SIZE * 3) / 4;
    qemu_mutex_unlock(&gpl_part_cache.lock);
    if (!room) {
        return VK_NULL_HANDLE;
    }

    VkPipeline pipeline = VK_NULL_HANDLE;
    if (vkCreateGraphicsPipelines(r->device, cache, 1, ci, NULL, &pipeline) !=
        VK_SUCCESS) {
        return VK_NULL_HANDLE;
    }

    qemu_mutex_lock(&gpl_part_cache.lock);
    VkPipeline existing = VK_NULL_HANDLE;
    uint32_t insert = GPL_PART_TABLE_SIZE;
    for (uint32_t n = 0, i = (uint32_t)hash & mask; n < GPL_PART_TABLE_SIZE;
         n++, i = (i + 1) & mask) {
        const uint64_t stored = gpl_part_cache.hashes[kind][i];
        if (stored == hash) {
            existing = gpl_part_cache.pipelines[kind][i];
            break;
        }
        if (stored == 0) {
            insert = i;
            break;
        }
    }
    if (existing != VK_NULL_HANDLE) {
        qemu_mutex_unlock(&gpl_part_cache.lock);
        vkDestroyPipeline(r->device, pipeline, NULL);
        return existing;
    }
    if (insert == GPL_PART_TABLE_SIZE ||
        gpl_part_cache.counts[kind] >= (GPL_PART_TABLE_SIZE * 3) / 4) {
        qemu_mutex_unlock(&gpl_part_cache.lock);
        vkDestroyPipeline(r->device, pipeline, NULL);
        return VK_NULL_HANDLE;
    }
    gpl_part_cache.hashes[kind][insert] = hash;
    gpl_part_cache.pipelines[kind][insert] = pipeline;
    gpl_part_cache.counts[kind]++;
    qemu_mutex_unlock(&gpl_part_cache.lock);
    return pipeline;
}

static bool create_pipeline_gpl(
    PGRAPHVkState *r, VkPipelineCache cache, const PipelineKey *key,
    VkRenderPass render_pass, VkPipelineLayout layout,
    const VkPipelineVertexInputStateCreateInfo *vertex_input,
    const VkPipelineInputAssemblyStateCreateInfo *input_assembly,
    const VkPipelineViewportStateCreateInfo *viewport,
    const VkPipelineRasterizationStateCreateInfo *rasterizer,
    const VkPipelineMultisampleStateCreateInfo *multisampling,
    const VkPipelineDepthStencilStateCreateInfo *depth_stencil,
    const VkPipelineColorBlendStateCreateInfo *color_blending,
    const VkPipelineDynamicStateCreateInfo *dynamic_state,
    const VkPipelineShaderStageCreateInfo *vertex_stage,
    const VkPipelineShaderStageCreateInfo *geom_stage,
    const VkPipelineShaderStageCreateInfo *fragment_stage,
    bool interpreter, VkPipeline *out_pipeline)
{
    const uint32_t push_attrs =
        !r->use_push_constants_for_uniform_attrs ? 0 :
        interpreter ? NV2A_VERTEXSHADER_ATTRIBUTES :
                      (uint32_t)__builtin_popcount(
                          key->shader_state.vsh.uniform_attrs);
    const bool color =
        key->render_pass_state.color_format != VK_FORMAT_UNDEFINED;

    GplViKey vi_key;
    memset(&vi_key, 0, sizeof(vi_key));
    vi_key.topology = input_assembly->topology;
    if (!r->vertex_input_dynamic_state) {
        vi_key.num_bindings = MIN(vertex_input->vertexBindingDescriptionCount,
                                  (uint32_t)NV2A_VERTEXSHADER_ATTRIBUTES);
        vi_key.num_attributes =
            MIN(vertex_input->vertexAttributeDescriptionCount,
                (uint32_t)NV2A_VERTEXSHADER_ATTRIBUTES);
        memcpy(vi_key.bindings, vertex_input->pVertexBindingDescriptions,
               vi_key.num_bindings * sizeof(vi_key.bindings[0]));
        memcpy(vi_key.attributes, vertex_input->pVertexAttributeDescriptions,
               vi_key.num_attributes * sizeof(vi_key.attributes[0]));
    }

    GplPreKey pre_key;
    memset(&pre_key, 0, sizeof(pre_key));
    if (!interpreter) {
        pre_key.vsh = key->shader_state.vsh;
        pre_key.geom = key->shader_state.geom;
    }
    pre_key.render_pass_state = key->render_pass_state;
    pre_key.polygon_mode = rasterizer->polygonMode;
    pre_key.push_attrs = push_attrs;
    pre_key.interpreter = interpreter ? 1u : 0u;
    if (!r->extended_dynamic_state) {
        pre_key.cull_mode = rasterizer->cullMode;
        pre_key.front_face = rasterizer->frontFace;
    }

    GplFsKey fs_key;
    memset(&fs_key, 0, sizeof(fs_key));
    if (!interpreter) {
        fs_key.psh = key->shader_state.psh;
    }
    fs_key.render_pass_state = key->render_pass_state;
    fs_key.push_attrs = push_attrs;
    fs_key.interpreter = interpreter ? 1u : 0u;
    if (!r->extended_dynamic_state) {
        fs_key.control_0 = key->regs[PIPELINE_REG_CONTROL_0];
        fs_key.control_1 = key->regs[PIPELINE_REG_CONTROL_1];
        fs_key.control_2 = key->regs[PIPELINE_REG_CONTROL_2];
    }

    GplOutKey out_key;
    memset(&out_key, 0, sizeof(out_key));
    out_key.render_pass_state = key->render_pass_state;
    out_key.blend = key->regs[PIPELINE_REG_BLEND];
    out_key.color_write_mask =
        color_blending->attachmentCount > 0
            ? color_blending->pAttachments[0].colorWriteMask
            : 0;
    out_key.push_attrs = push_attrs;
    out_key.color = color ? 1 : 0;

    VkPipelineShaderStageCreateInfo pre_stages[2];
    pre_stages[0] = *vertex_stage;
    uint32_t pre_stage_count = 1;
    if (geom_stage != NULL && geom_stage->module != VK_NULL_HANDLE) {
        pre_stages[1] = *geom_stage;
        pre_stage_count = 2;
    }
    VkPipelineShaderStageCreateInfo fs_stage = *fragment_stage;

    VkGraphicsPipelineLibraryCreateInfoEXT vi_lib = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_LIBRARY_CREATE_INFO_EXT,
        .flags = VK_GRAPHICS_PIPELINE_LIBRARY_VERTEX_INPUT_INTERFACE_BIT_EXT,
    };
    VkGraphicsPipelineCreateInfo vi_ci = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &vi_lib,
        .flags = VK_PIPELINE_CREATE_LIBRARY_BIT_KHR,
        .pVertexInputState = vertex_input,
        .pInputAssemblyState = input_assembly,
        .pDynamicState = dynamic_state,
    };

    VkGraphicsPipelineLibraryCreateInfoEXT pre_lib = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_LIBRARY_CREATE_INFO_EXT,
        .flags = VK_GRAPHICS_PIPELINE_LIBRARY_PRE_RASTERIZATION_SHADERS_BIT_EXT,
    };
    VkGraphicsPipelineCreateInfo pre_ci = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &pre_lib,
        .flags = VK_PIPELINE_CREATE_LIBRARY_BIT_KHR,
        .stageCount = pre_stage_count,
        .pStages = pre_stages,
        .pViewportState = viewport,
        .pRasterizationState = rasterizer,
        .pDynamicState = dynamic_state,
        .layout = layout,
        .renderPass = render_pass,
        .subpass = 0,
    };

    VkGraphicsPipelineLibraryCreateInfoEXT fs_lib = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_LIBRARY_CREATE_INFO_EXT,
        .flags = VK_GRAPHICS_PIPELINE_LIBRARY_FRAGMENT_SHADER_BIT_EXT,
    };
    VkGraphicsPipelineCreateInfo fs_ci = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &fs_lib,
        .flags = VK_PIPELINE_CREATE_LIBRARY_BIT_KHR,
        .stageCount = 1,
        .pStages = &fs_stage,
        .pMultisampleState = multisampling,
        .pDepthStencilState = depth_stencil,
        .pDynamicState = dynamic_state,
        .layout = layout,
        .renderPass = render_pass,
        .subpass = 0,
    };

    VkGraphicsPipelineLibraryCreateInfoEXT out_lib = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_LIBRARY_CREATE_INFO_EXT,
        .flags = VK_GRAPHICS_PIPELINE_LIBRARY_FRAGMENT_OUTPUT_INTERFACE_BIT_EXT,
    };
    VkGraphicsPipelineCreateInfo out_ci = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &out_lib,
        .flags = VK_PIPELINE_CREATE_LIBRARY_BIT_KHR,
        .pColorBlendState = color_blending,
        .pMultisampleState = multisampling,
        .pDynamicState = dynamic_state,
        .layout = layout,
        .renderPass = render_pass,
        .subpass = 0,
    };

    VkPipeline libs[GPL_PART_COUNT] = { VK_NULL_HANDLE };
    libs[GPL_PART_VI] =
        gpl_part_get(r, cache, GPL_PART_VI,
                     gpl_part_hash(&vi_key, sizeof(vi_key)), &vi_ci);
    if (libs[GPL_PART_VI] == VK_NULL_HANDLE) {
        return false;
    }
    libs[GPL_PART_PRE] = gpl_part_get(
        r, cache, GPL_PART_PRE, gpl_part_hash(&pre_key, sizeof(pre_key)),
        &pre_ci);
    if (libs[GPL_PART_PRE] == VK_NULL_HANDLE) {
        return false;
    }
    libs[GPL_PART_FS] =
        gpl_part_get(r, cache, GPL_PART_FS,
                     gpl_part_hash(&fs_key, sizeof(fs_key)), &fs_ci);
    if (libs[GPL_PART_FS] == VK_NULL_HANDLE) {
        return false;
    }
    libs[GPL_PART_OUT] =
        gpl_part_get(r, cache, GPL_PART_OUT,
                     gpl_part_hash(&out_key, sizeof(out_key)), &out_ci);
    if (libs[GPL_PART_OUT] == VK_NULL_HANDLE) {
        return false;
    }

    VkPipelineLibraryCreateInfoKHR library_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_LIBRARY_CREATE_INFO_KHR,
        .libraryCount = GPL_PART_COUNT,
        .pLibraries = libs,
    };
    VkGraphicsPipelineCreateInfo link_info = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &library_info,
        .layout = layout,
        .basePipelineHandle = VK_NULL_HANDLE,
        .basePipelineIndex = -1,
    };
    VkPipeline pipeline = VK_NULL_HANDLE;
    if (vkCreateGraphicsPipelines(r->device, cache, 1, &link_info, NULL,
                                  &pipeline) != VK_SUCCESS) {
        return false;
    }
    *out_pipeline = pipeline;
    return true;
}

static bool create_pipeline_from_key(PGRAPHVkState *r, VkPipelineCache cache,
                                     const PipelineKey *key,
                                     uint32_t num_bindings,
                                     uint32_t num_attributes,
                                     VkShaderModule vsh_module,
                                     VkShaderModule geom_module,
                                     VkShaderModule psh_module,
                                     VkRenderPass render_pass,
                                     VkPipelineLayout *out_layout,
                                     VkPipeline *out_pipeline,
                                     bool *out_has_dynamic_line_width,
                                     bool interpreter)
{
    bool color = key->render_pass_state.color_format != VK_FORMAT_UNDEFINED;
    bool zeta = key->render_pass_state.zeta_format != VK_FORMAT_UNDEFINED;
    const bool eds1 = r->extended_dynamic_state;
    const bool vids = r->vertex_input_dynamic_state;
    uint32_t control_0 = key->regs[PIPELINE_REG_CONTROL_0];
    uint32_t control_1 = key->regs[PIPELINE_REG_CONTROL_1];
    uint32_t control_2 = key->regs[PIPELINE_REG_CONTROL_2];
    uint32_t blend = key->regs[PIPELINE_REG_BLEND];
    bool depth_test = !eds1 && (control_0 & NV_PGRAPH_CONTROL_0_ZENABLE);
    bool depth_write =
        !eds1 && !!(control_0 & NV_PGRAPH_CONTROL_0_ZWRITEENABLE);
    bool stencil_test =
        !eds1 && (control_1 & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE);

    VkPipelineShaderStageCreateInfo vertex_stage = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
        .stage = VK_SHADER_STAGE_VERTEX_BIT,
        .module = vsh_module,
        .pName = "main",
    };
    VkPipelineShaderStageCreateInfo geom_stage = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
        .stage = VK_SHADER_STAGE_GEOMETRY_BIT,
        .module = geom_module,
        .pName = "main",
    };
    VkPipelineShaderStageCreateInfo fragment_stage = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
        .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
        .module = psh_module,
        .pName = "main",
    };

    int num_active_shader_stages = 0;
    VkPipelineShaderStageCreateInfo shader_stages[3];
    shader_stages[num_active_shader_stages++] = vertex_stage;
    if (geom_module != VK_NULL_HANDLE) {
        shader_stages[num_active_shader_stages++] = geom_stage;
    }
    shader_stages[num_active_shader_stages++] = fragment_stage;

    VkPipelineVertexInputStateCreateInfo vertex_input = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO,
        .vertexBindingDescriptionCount = vids ? 0 : num_bindings,
        .pVertexBindingDescriptions = vids ? NULL : key->binding_descriptions,
        .vertexAttributeDescriptionCount = vids ? 0 : num_attributes,
        .pVertexAttributeDescriptions =
            vids ? NULL : key->attribute_descriptions,
    };

    VkPrimitiveTopology topology = pipeline_key_topology(key);
    VkPipelineInputAssemblyStateCreateInfo input_assembly = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
        .topology = topology,
        .primitiveRestartEnable = XGRID_VK_PRIMITIVE_RESTART,
    };

    VkPipelineViewportStateCreateInfo viewport_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
        .viewportCount = 1,
        .scissorCount = 1,
    };

    VkPipelineRasterizationStateCreateInfo rasterizer = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
        .depthClampEnable = VK_TRUE,
        .rasterizerDiscardEnable = VK_FALSE,
        .polygonMode = pgraph_polygon_mode_vk_map[key->shader_state.geom
                                                      .polygon_front_mode],
        .lineWidth = 1.0f,
        .frontFace = VK_FRONT_FACE_CLOCKWISE,
        .depthBiasEnable = VK_FALSE,
    };

    if (!eds1) {
        rasterizer.frontFace =
            (key->regs[PIPELINE_REG_SETUPRASTER] &
             NV_PGRAPH_SETUPRASTER_FRONTFACE) ?
                VK_FRONT_FACE_COUNTER_CLOCKWISE :
                VK_FRONT_FACE_CLOCKWISE;
        if (key->regs[PIPELINE_REG_SETUPRASTER] &
            NV_PGRAPH_SETUPRASTER_CULLENABLE) {
            uint32_t cull_face = GET_MASK(
                key->regs[PIPELINE_REG_SETUPRASTER],
                NV_PGRAPH_SETUPRASTER_CULLCTRL);
            assert(cull_face < ARRAY_SIZE(pgraph_cull_face_vk_map));
            rasterizer.cullMode = pgraph_cull_face_vk_map[cull_face];
        } else {
            rasterizer.cullMode = VK_CULL_MODE_NONE;
        }
    } else {
        rasterizer.cullMode = VK_CULL_MODE_NONE;
    }

    VkPipelineMultisampleStateCreateInfo multisampling = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
        .sampleShadingEnable = VK_FALSE,
        .rasterizationSamples = VK_SAMPLE_COUNT_1_BIT,
    };

    VkPipelineDepthStencilStateCreateInfo depth_stencil = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO,
        .depthWriteEnable = depth_write ? VK_TRUE : VK_FALSE,
        .front = { VK_STENCIL_OP_KEEP, VK_STENCIL_OP_KEEP,
                   VK_STENCIL_OP_KEEP, VK_COMPARE_OP_ALWAYS, 0xFF, 0xFF, 0 },
        .back = { VK_STENCIL_OP_KEEP, VK_STENCIL_OP_KEEP,
                  VK_STENCIL_OP_KEEP, VK_COMPARE_OP_ALWAYS, 0xFF, 0xFF, 0 },
    };

    if (depth_test) {
        depth_stencil.depthTestEnable = VK_TRUE;
        uint32_t depth_func =
            GET_MASK(control_0, NV_PGRAPH_CONTROL_0_ZFUNC);
        assert(depth_func < ARRAY_SIZE(pgraph_depth_func_vk_map));
        depth_stencil.depthCompareOp = pgraph_depth_func_vk_map[depth_func];
    }

    if (stencil_test) {
        depth_stencil.stencilTestEnable = VK_TRUE;
        uint32_t stencil_func =
            GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_FUNC);
        uint32_t stencil_ref =
            GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_REF);
        uint32_t mask_read =
            GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_MASK_READ);
        uint32_t mask_write =
            GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_MASK_WRITE);
        uint32_t op_fail =
            GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_FAIL);
        uint32_t op_zfail =
            GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZFAIL);
        uint32_t op_zpass =
            GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZPASS);

        assert(stencil_func < ARRAY_SIZE(pgraph_stencil_func_vk_map));
        assert(op_fail < ARRAY_SIZE(pgraph_stencil_op_vk_map));
        assert(op_zfail < ARRAY_SIZE(pgraph_stencil_op_vk_map));
        assert(op_zpass < ARRAY_SIZE(pgraph_stencil_op_vk_map));

        depth_stencil.front.failOp = pgraph_stencil_op_vk_map[op_fail];
        depth_stencil.front.passOp = pgraph_stencil_op_vk_map[op_zpass];
        depth_stencil.front.depthFailOp = pgraph_stencil_op_vk_map[op_zfail];
        depth_stencil.front.compareOp =
            pgraph_stencil_func_vk_map[stencil_func];
        depth_stencil.front.compareMask = mask_read;
        depth_stencil.front.writeMask = mask_write;
        depth_stencil.front.reference = stencil_ref;
        depth_stencil.back = depth_stencil.front;
    }

    VkColorComponentFlags write_mask = 0;
    if (control_0 & NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE)
        write_mask |= VK_COLOR_COMPONENT_R_BIT;
    if (control_0 & NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE)
        write_mask |= VK_COLOR_COMPONENT_G_BIT;
    if (control_0 & NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE)
        write_mask |= VK_COLOR_COMPONENT_B_BIT;
    if (control_0 & NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE)
        write_mask |= VK_COLOR_COMPONENT_A_BIT;

    VkPipelineColorBlendAttachmentState color_blend_attachment = {
        .colorWriteMask = write_mask,
    };

    if (blend & NV_PGRAPH_BLEND_EN) {
        color_blend_attachment.blendEnable = VK_TRUE;

        uint32_t sfactor = GET_MASK(blend, NV_PGRAPH_BLEND_SFACTOR);
        uint32_t dfactor = GET_MASK(blend, NV_PGRAPH_BLEND_DFACTOR);
        assert(sfactor < ARRAY_SIZE(pgraph_blend_factor_vk_map));
        assert(dfactor < ARRAY_SIZE(pgraph_blend_factor_vk_map));
        color_blend_attachment.srcColorBlendFactor =
            pgraph_blend_factor_vk_map[sfactor];
        color_blend_attachment.dstColorBlendFactor =
            pgraph_blend_factor_vk_map[dfactor];
        color_blend_attachment.srcAlphaBlendFactor =
            pgraph_blend_factor_vk_map[sfactor];
        color_blend_attachment.dstAlphaBlendFactor =
            pgraph_blend_factor_vk_map[dfactor];

        uint32_t equation = GET_MASK(blend, NV_PGRAPH_BLEND_EQN);
        assert(equation < ARRAY_SIZE(pgraph_blend_equation_vk_map));
        color_blend_attachment.colorBlendOp =
            pgraph_blend_equation_vk_map[equation];
        color_blend_attachment.alphaBlendOp =
            pgraph_blend_equation_vk_map[equation];
    }

    VkBool32 logic_op_enable = VK_FALSE;
    VkLogicOp logic_op = VK_LOGIC_OP_COPY;
    if (color && (blend & NV_PGRAPH_BLEND_LOGICOP_ENABLE) &&
        r->enabled_physical_device_features.logicOp) {
        uint32_t nv_logic_op = GET_MASK(blend, NV_PGRAPH_BLEND_LOGICOP);
        assert(nv_logic_op < ARRAY_SIZE(pgraph_blend_logicop_vk_map));
        logic_op_enable = VK_TRUE;
        logic_op = pgraph_blend_logicop_vk_map[nv_logic_op];
        color_blend_attachment.blendEnable = VK_FALSE;
    }

    VkPipelineColorBlendStateCreateInfo color_blending = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
        .logicOpEnable = logic_op_enable,
        .logicOp = logic_op,
        .attachmentCount = color ? 1 : 0,
        .pAttachments = color ? &color_blend_attachment : NULL,
        .blendConstants = { 0.0f, 0.0f, 0.0f, 0.0f },
    };

    VkDynamicState dynamic_states[16];
    int num_dynamic_states = 0;
    dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_VIEWPORT;
    dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_SCISSOR;
    dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_BLEND_CONSTANTS;
    bool has_dynamic_line_width =
        r->enabled_physical_device_features.wideLines == VK_TRUE;
    if (has_dynamic_line_width) {
        dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_LINE_WIDTH;
    }
    if (eds1) {
        dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_CULL_MODE;
        dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_FRONT_FACE;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_DEPTH_TEST_ENABLE;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_DEPTH_WRITE_ENABLE;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_DEPTH_COMPARE_OP;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_STENCIL_TEST_ENABLE;
        dynamic_states[num_dynamic_states++] = VK_DYNAMIC_STATE_STENCIL_OP;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_STENCIL_COMPARE_MASK;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_STENCIL_WRITE_MASK;
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_STENCIL_REFERENCE;
    }
    if (vids) {
        dynamic_states[num_dynamic_states++] =
            VK_DYNAMIC_STATE_VERTEX_INPUT_EXT;
    }
    assert(num_dynamic_states <= ARRAY_SIZE(dynamic_states));

    VkPipelineDynamicStateCreateInfo dynamic_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
        .dynamicStateCount = num_dynamic_states,
        .pDynamicStates = dynamic_states,
    };

    VkPipelineLayout layout =
        interpreter ?
            (r->use_push_constants_for_uniform_attrs ?
                 r->pipeline_layouts[NV2A_VERTEXSHADER_ATTRIBUTES] :
                 r->pipeline_layouts[0]) :
            pipeline_layout_for_key(r, key);
    if (layout == VK_NULL_HANDLE) {
        return false;
    }

    if (r->graphics_pipeline_library &&
        create_pipeline_gpl(
            r, cache, key, render_pass, layout, &vertex_input,
            &input_assembly, &viewport_state, &rasterizer, &multisampling,
            &depth_stencil, &color_blending, &dynamic_state, &vertex_stage,
            geom_module != VK_NULL_HANDLE ? &geom_stage : NULL,
            &fragment_stage, interpreter, out_pipeline)) {
        *out_layout = layout;
        if (out_has_dynamic_line_width) {
            *out_has_dynamic_line_width = has_dynamic_line_width;
        }
        return true;
    }

    VkGraphicsPipelineCreateInfo pipeline_create_info = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .stageCount = num_active_shader_stages,
        .pStages = shader_stages,
        .pVertexInputState = &vertex_input,
        .pInputAssemblyState = &input_assembly,
        .pViewportState = &viewport_state,
        .pRasterizationState = &rasterizer,
        .pMultisampleState = &multisampling,
        .pDepthStencilState = zeta ? &depth_stencil : NULL,
        .pColorBlendState = &color_blending,
        .pDynamicState = &dynamic_state,
        .layout = layout,
        .renderPass = render_pass,
        .subpass = 0,
        .basePipelineHandle = VK_NULL_HANDLE,
        .basePipelineIndex = -1,
    };
    VkPipeline pipeline = VK_NULL_HANDLE;
    if (vkCreateGraphicsPipelines(r->device, cache, 1, &pipeline_create_info,
                                  NULL, &pipeline) != VK_SUCCESS) {
        return false;
    }

    *out_layout = layout;
    *out_pipeline = pipeline;
    if (out_has_dynamic_line_width) {
        *out_has_dynamic_line_width = has_dynamic_line_width;
    }
    return true;
}

static bool create_interpreter_pipeline_for_key(
    PGRAPHVkState *r, VkPipelineCache cache,
    const InterpreterPipelineKey *interp_key, VkRenderPass render_pass,
    VkPipeline *out_pipeline, bool *out_has_dynamic_line_width)
{
    if (!qatomic_load_acquire(&r->interpreter_available) ||
        r->interp_vsh == NULL || r->interp_psh == NULL) {
        return false;
    }

    PipelineKey key;
    pgraph_vk_make_pipeline_key_from_interpreter(interp_key, &key);
    VkPipelineLayout layout = VK_NULL_HANDLE;
    return create_pipeline_from_key(
        r, cache, &key, 0, 0, r->interp_vsh->module, VK_NULL_HANDLE,
        r->interp_psh->module, render_pass, &layout, out_pipeline,
        out_has_dynamic_line_width, true);
}

static bool get_or_create_interpreter_pipeline(
    PGRAPHVkState *r, const InterpreterPipelineKey *interp_key,
    VkRenderPass render_pass, VkPipeline *out_pipeline, bool *out_shared,
    bool *out_has_dynamic_line_width)
{
    if (pgraph_vk_interpreter_pipeline_cache_lookup(interp_key, out_pipeline,
                                          out_has_dynamic_line_width)) {
        *out_shared = true;
        return true;
    }

    VkPipeline pipeline = VK_NULL_HANDLE;
    bool has_dynamic_line_width = false;
    int64_t pipeline_start = nv2a_profile_compile_begin();
    qemu_mutex_lock(&r->pipeline_cache_lock);
    bool created = create_interpreter_pipeline_for_key(
        r, r->vk_pipeline_cache, interp_key, render_pass, &pipeline,
        &has_dynamic_line_width);
    qemu_mutex_unlock(&r->pipeline_cache_lock);
    nv2a_profile_pipeline_compile_end(pipeline_start);
    if (!created) {
        if (pipeline != VK_NULL_HANDLE) {
            vkDestroyPipeline(r->device, pipeline, NULL);
        }
        return false;
    }

    pgraph_vk_mark_pipeline_cache_dirty();
    bool shared = false;
    VkPipeline result = pgraph_vk_interpreter_pipeline_cache_add(
        interp_key, pipeline, has_dynamic_line_width, &shared);
    if (result != pipeline) {
        vkDestroyPipeline(r->device, pipeline, NULL);
    }
    *out_pipeline = result;
    *out_shared = shared;
    *out_has_dynamic_line_width = has_dynamic_line_width;
    return true;
}

#define PIPELINE_RECORD_MAGIC 0x50525658u
#define PIPELINE_RECORD_VERSION 2u
#define PIPELINE_RECORD_MAX 512u
#define PIPELINE_RECORD_FILE "pipeline-usage.bin"
#define PREWARM_THREADS 2u

static uint32_t pipeline_record_caps;

typedef struct PipelineRecordHeader {
    uint32_t magic;
    uint32_t version;
    uint32_t count;
    uint32_t reserved;
} PipelineRecordHeader;

typedef struct PipelineRecordEntry {
    PipelineKey key;
    uint32_t num_bindings;
    uint32_t num_attributes;
} PipelineRecordEntry;

typedef struct PipelineUsageEntry {
    PipelineRecordEntry record;
    uint64_t hash;
    uint64_t last_use;
} PipelineUsageEntry;

static struct {
    PipelineUsageEntry entries[PIPELINE_RECORD_MAX];
    uint32_t count;
    uint64_t clock;
} pipeline_usage;

typedef struct PipelineJob {
    PipelineRecordEntry record;
    InterpreterPipelineKey interp_key;
    uint64_t id;
    bool interp_init;
    bool interp_pipeline;
} PipelineJob;

typedef struct PrebuiltPipeline {
    PipelineKey key;
    uint64_t hash;
    VkPipeline pipeline;
    VkPipelineLayout layout;
    bool has_dynamic_line_width;
    uint64_t id;
} PrebuiltPipeline;

typedef struct PrewarmWorker {
    PGRAPHVkState *r;
    VkPipelineCache cache;
    QemuThread thread;
} PrewarmWorker;

typedef struct PipelinePrewarm {
    QemuMutex lock;
    QemuCond cond;
    PrewarmWorker workers[PREWARM_THREADS];
    GQueue jobs;
    GQueue interp_jobs;
    GQueue live_jobs;
    GQueue results;
    int result_count;
    bool started;
    bool stopping;
    bool interp_ready;
    bool compiled_any;
} PipelinePrewarm;

#define PIPELINE_JOB_QUEUE_MAX 4096u

static PipelinePrewarm pipeline_prewarm;

static PrebuiltPipeline *prewarm_build_pipeline(PrewarmWorker *worker,
                                                const PipelineJob *job,
                                                bool *out_compiled)
{
    PGRAPHVkState *r = worker->r;
    *out_compiled = false;

    if (job->interp_init) {
        pgraph_vk_build_interpreter_shaders(r);
        return NULL;
    }
    if (job->interp_pipeline) {
        if (!qatomic_load_acquire(&r->interpreter_available)) {
            return NULL;
        }
        VkPipeline cached_pipeline = VK_NULL_HANDLE;
        bool cached_dynamic_line_width = false;
        if (pgraph_vk_interpreter_pipeline_cache_lookup(
                &job->interp_key, &cached_pipeline,
                &cached_dynamic_line_width)) {
            return NULL;
        }
        VkRenderPass render_pass = VK_NULL_HANDLE;
        if (create_render_pass_device(r->device,
                                      &job->interp_key.render_pass_state,
                                      &render_pass) != VK_SUCCESS) {
            return NULL;
        }
        VkPipeline pipeline = VK_NULL_HANDLE;
        bool has_dynamic_line_width = false;
        bool created = create_interpreter_pipeline_for_key(
            r, worker->cache, &job->interp_key, render_pass, &pipeline,
            &has_dynamic_line_width);
        vkDestroyRenderPass(r->device, render_pass, NULL);
        if (!created) {
            if (pipeline != VK_NULL_HANDLE) {
                vkDestroyPipeline(r->device, pipeline, NULL);
            }
            return NULL;
        }
        *out_compiled = true;
        bool shared = false;
        VkPipeline result = pgraph_vk_interpreter_pipeline_cache_add(
            &job->interp_key, pipeline, has_dynamic_line_width, &shared);
        if (result != pipeline) {
            vkDestroyPipeline(r->device, pipeline, NULL);
        } else if (!shared) {
            vkDestroyPipeline(r->device, result, NULL);
        }
        return NULL;
    }
    const PipelineRecordEntry *entry = &job->record;
    const PipelineKey *key = &entry->key;
    VkShaderModule vsh = VK_NULL_HANDLE;
    VkShaderModule geom = VK_NULL_HANDLE;
    VkShaderModule psh = VK_NULL_HANDLE;
    VkRenderPass render_pass = VK_NULL_HANDLE;
    VkPipelineLayout layout = VK_NULL_HANDLE;
    VkPipeline pipeline = VK_NULL_HANDLE;
    bool has_dynamic_line_width = false;
    PrebuiltPipeline *result = NULL;

    if (key->clear ||
        entry->num_bindings > ARRAY_SIZE(key->binding_descriptions) ||
        entry->num_attributes > ARRAY_SIZE(key->attribute_descriptions)) {
        goto out;
    }

    bool need_geometry_shader =
        r->enabled_physical_device_features.geometryShader &&
        pgraph_glsl_need_geom(&key->shader_state.geom);

    vsh = pgraph_vk_prewarm_shader_module(
        r, &key->shader_state, VK_SHADER_STAGE_VERTEX_BIT,
        need_geometry_shader, true);
    if (vsh == VK_NULL_HANDLE) {
        goto out;
    }
    if (need_geometry_shader) {
        geom = pgraph_vk_prewarm_shader_module(
            r, &key->shader_state, VK_SHADER_STAGE_GEOMETRY_BIT, true, true);
        if (geom == VK_NULL_HANDLE) {
            goto out;
        }
    }
    psh = pgraph_vk_prewarm_shader_module(
        r, &key->shader_state, VK_SHADER_STAGE_FRAGMENT_BIT, false, true);
    if (psh == VK_NULL_HANDLE) {
        goto out;
    }

    if (create_render_pass_device(r->device, &key->render_pass_state,
                                  &render_pass) != VK_SUCCESS) {
        goto out;
    }

    if (!create_pipeline_from_key(
            r, worker->cache, key, entry->num_bindings,
            entry->num_attributes, vsh, geom, psh, render_pass, &layout,
            &pipeline, &has_dynamic_line_width, false)) {
        goto out;
    }

    result = g_new0(PrebuiltPipeline, 1);
    result->key = *key;
    result->hash = fast_hash((void *)key, sizeof(*key));
    result->pipeline = pipeline;
    result->layout = layout;
    result->has_dynamic_line_width = has_dynamic_line_width;
    result->id = job->id;
    pipeline = VK_NULL_HANDLE;

out:
    if (pipeline != VK_NULL_HANDLE) {
        vkDestroyPipeline(r->device, pipeline, NULL);
    }
    if (render_pass != VK_NULL_HANDLE) {
        vkDestroyRenderPass(r->device, render_pass, NULL);
    }
    if (geom != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, geom, NULL);
    }
    if (vsh != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, vsh, NULL);
    }
    if (psh != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, psh, NULL);
    }
    if (result == NULL && job->id != 0 &&
        !key->clear &&
        entry->num_bindings <= ARRAY_SIZE(key->binding_descriptions) &&
        entry->num_attributes <= ARRAY_SIZE(key->attribute_descriptions)) {
        result = g_new0(PrebuiltPipeline, 1);
        result->key = *key;
        result->hash = fast_hash((void *)key, sizeof(*key));
        result->id = job->id;
    }
    if (result != NULL) {
        *out_compiled = result->pipeline != VK_NULL_HANDLE;
    }
    return result;
}

static void *prewarm_worker_thread(void *opaque)
{
    PrewarmWorker *worker = opaque;
    PipelinePrewarm *pw = &pipeline_prewarm;

    for (;;) {
        qemu_mutex_lock(&pw->lock);
        PipelineJob *job = NULL;
        while (!pw->stopping && job == NULL) {
            if (!g_queue_is_empty(&pw->live_jobs)) {
                job = g_queue_pop_head(&pw->live_jobs);
                break;
            }
            if (pw->interp_ready &&
                !g_queue_is_empty(&pw->interp_jobs)) {
                job = g_queue_pop_head(&pw->interp_jobs);
                break;
            }
            if (!g_queue_is_empty(&pw->jobs)) {
                job = g_queue_pop_head(&pw->jobs);
                break;
            }
            qemu_cond_wait(&pw->cond, &pw->lock);
        }
        if (pw->stopping) {
            qemu_mutex_unlock(&pw->lock);
            break;
        }
        qemu_mutex_unlock(&pw->lock);

        bool compiled = false;
        PrebuiltPipeline *result =
            prewarm_build_pipeline(worker, job, &compiled);
        bool was_interp_init = job->interp_init;
        g_free(job);
        if (was_interp_init) {
            qemu_mutex_lock(&pw->lock);
            pw->interp_ready = true;
            qemu_cond_broadcast(&pw->cond);
            qemu_mutex_unlock(&pw->lock);
        }
        if (result != NULL || compiled) {
            qemu_mutex_lock(&pw->lock);
            if (result != NULL) {
                g_queue_push_tail(&pw->results, result);
                qatomic_inc(&pw->result_count);
            }
            if (compiled) {
                pw->compiled_any = true;
            }
            qemu_mutex_unlock(&pw->lock);
        }
    }
    return NULL;
}

static void prewarm_load_usage(void)
{
    GByteArray *data = pgraph_vk_cache_load(PIPELINE_RECORD_FILE);
    if (data == NULL) {
        return;
    }

    PipelineRecordHeader header;
    if (data->len < sizeof(header)) {
        g_byte_array_unref(data);
        return;
    }
    memcpy(&header, data->data, sizeof(header));
    if (header.magic != PIPELINE_RECORD_MAGIC ||
        header.version != PIPELINE_RECORD_VERSION ||
        header.reserved != pipeline_record_caps ||
        header.count > PIPELINE_RECORD_MAX ||
        data->len != sizeof(header) +
                         (size_t)header.count * sizeof(PipelineRecordEntry)) {
        g_byte_array_unref(data);
        return;
    }

    const guint8 *p = data->data + sizeof(header);
    for (uint32_t i = 0; i < header.count; i++) {
        PipelineJob *job = g_new0(PipelineJob, 1);
        memcpy(&job->record, p, sizeof(job->record));
        p += sizeof(job->record);
        g_queue_push_tail(&pipeline_prewarm.jobs, job);
    }
    g_byte_array_unref(data);
}

#define INTERPRETER_PIPELINE_PREWARM_MAX 256u

static bool prewarm_interpreter_supported(const PGRAPHVkState *r)
{
    return !pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_INTERP) &&
           r->extended_dynamic_state && r->vertex_input_dynamic_state &&
           r->graphics_pipeline_library;
}

static void prewarm_enqueue_interpreter_jobs(void)
{
    GPtrArray *seen = g_ptr_array_new_with_free_func(g_free);
    for (GList *link = pipeline_prewarm.jobs.head; link != NULL;
         link = link->next) {
        if (seen->len >= INTERPRETER_PIPELINE_PREWARM_MAX) {
            break;
        }
        const PipelineJob *recorded = link->data;
        const PipelineKey *key = &recorded->record.key;
        if (key->clear || !pgraph_glsl_interp_can_use(&key->shader_state)) {
            continue;
        }
        InterpreterPipelineKey interp_key;
        pgraph_vk_make_interpreter_pipeline_key(key, &interp_key);
        bool duplicate = false;
        for (guint i = 0; i < seen->len; i++) {
            if (memcmp(seen->pdata[i], &interp_key,
                       sizeof(interp_key)) == 0) {
                duplicate = true;
                break;
            }
        }
        if (duplicate) {
            continue;
        }
        InterpreterPipelineKey *saved =
            g_new(InterpreterPipelineKey, 1);
        *saved = interp_key;
        g_ptr_array_add(seen, saved);

        PipelineJob *job = g_new0(PipelineJob, 1);
        job->interp_key = interp_key;
        job->interp_pipeline = true;
        g_queue_push_tail(&pipeline_prewarm.interp_jobs, job);
    }
    g_ptr_array_free(seen, true);
}

static void prewarm_init(PGRAPHVkState *r, GByteArray *cache_data)
{
    qemu_mutex_lock(&pipeline_usage_lock);
    memset(&pipeline_usage, 0, sizeof(pipeline_usage));
    pipeline_usage_dirty = false;
    pipeline_usage_generation = 0;
    pipeline_record_caps = pipeline_capability_mask(r);
    qemu_mutex_unlock(&pipeline_usage_lock);
    memset(&pipeline_prewarm, 0, sizeof(pipeline_prewarm));

    qemu_mutex_init(&pipeline_prewarm.lock);
    qemu_cond_init(&pipeline_prewarm.cond);
    g_queue_init(&pipeline_prewarm.jobs);
    g_queue_init(&pipeline_prewarm.interp_jobs);
    g_queue_init(&pipeline_prewarm.live_jobs);
    g_queue_init(&pipeline_prewarm.results);

    prewarm_load_usage();
    bool interp_supported = prewarm_interpreter_supported(r);
    pipeline_prewarm.interp_ready = !interp_supported;
    if (interp_supported) {
        prewarm_enqueue_interpreter_jobs();
        PipelineJob *interp_job = g_new0(PipelineJob, 1);
        interp_job->interp_init = true;
        g_queue_push_head(&pipeline_prewarm.live_jobs, interp_job);
    }

    for (uint32_t i = 0; i < PREWARM_THREADS; i++) {
        PrewarmWorker *worker = &pipeline_prewarm.workers[i];
        worker->r = r;

        VkPipelineCacheCreateInfo cache_info = {
            .sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO,
            .flags = 0,
            .initialDataSize = cache_data ? cache_data->len : 0,
            .pInitialData = cache_data ? cache_data->data : NULL,
            .pNext = NULL,
        };
        VkResult result = vkCreatePipelineCache(r->device, &cache_info, NULL,
                                                &worker->cache);
        if (result != VK_SUCCESS && cache_data != NULL) {
            cache_info.initialDataSize = 0;
            cache_info.pInitialData = NULL;
            result = vkCreatePipelineCache(r->device, &cache_info, NULL,
                                           &worker->cache);
        }
        VK_CHECK(result);

        char name[32];
        snprintf(name, sizeof(name), "nv2a.vk.prewarm%u", i);
        qemu_thread_create(&worker->thread, name, prewarm_worker_thread,
                           worker, QEMU_THREAD_JOINABLE);
    }
    pipeline_prewarm.started = true;
}

static void prewarm_record_pipeline(const PipelineKey *key,
                                    uint32_t num_bindings,
                                    uint32_t num_attributes)
{
    uint64_t hash = fast_hash((void *)key, sizeof(*key));

    qemu_mutex_lock(&pipeline_usage_lock);
    uint64_t now = ++pipeline_usage.clock;
    uint32_t i;

    for (i = 0; i < pipeline_usage.count; i++) {
        PipelineUsageEntry *entry = &pipeline_usage.entries[i];
        if (entry->hash == hash &&
            memcmp(&entry->record.key, key, sizeof(*key)) == 0) {
            entry->record.num_bindings = num_bindings;
            entry->record.num_attributes = num_attributes;
            entry->last_use = now;
            pipeline_usage_dirty = true;
            pipeline_usage_generation++;
            qemu_mutex_unlock(&pipeline_usage_lock);
            return;
        }
    }

    uint32_t slot;
    if (pipeline_usage.count < PIPELINE_RECORD_MAX) {
        slot = pipeline_usage.count++;
    } else {
        slot = 0;
        for (i = 1; i < PIPELINE_RECORD_MAX; i++) {
            if (pipeline_usage.entries[i].last_use <
                pipeline_usage.entries[slot].last_use) {
                slot = i;
            }
        }
    }

    pipeline_usage_dirty = true;
    pipeline_usage_generation++;

    PipelineUsageEntry *entry = &pipeline_usage.entries[slot];
    entry->record.key = *key;
    entry->record.num_bindings = num_bindings;
    entry->record.num_attributes = num_attributes;
    entry->hash = hash;
    entry->last_use = now;
    qemu_mutex_unlock(&pipeline_usage_lock);
}

static PrebuiltPipeline *prewarm_take_result(uint64_t hash,
                                             const PipelineKey *key)
{
    PrebuiltPipeline *found = NULL;

    if (qatomic_read(&pipeline_prewarm.result_count) == 0) {
        return NULL;
    }

    qemu_mutex_lock(&pipeline_prewarm.lock);
    GList *link = pipeline_prewarm.results.head;
    while (link != NULL) {
        PrebuiltPipeline *candidate = link->data;
        if (candidate->pipeline != VK_NULL_HANDLE &&
            candidate->hash == hash &&
            memcmp(&candidate->key, key, sizeof(*key)) == 0) {
            found = candidate;
            g_queue_delete_link(&pipeline_prewarm.results, link);
            qatomic_dec(&pipeline_prewarm.result_count);
            break;
        }
        link = link->next;
    }
    qemu_mutex_unlock(&pipeline_prewarm.lock);
    return found;
}

static bool prewarm_enqueue_live(const PipelineKey *key,
                                 uint32_t num_bindings,
                                 uint32_t num_attributes, uint64_t id)
{
    if (!pipeline_prewarm.started) {
        return false;
    }

    qemu_mutex_lock(&pipeline_prewarm.lock);
    bool room =
        g_queue_get_length(&pipeline_prewarm.jobs) +
            g_queue_get_length(&pipeline_prewarm.live_jobs) <
        PIPELINE_JOB_QUEUE_MAX;
    if (room) {
        PipelineJob *job = g_new0(PipelineJob, 1);
        job->record.key = *key;
        job->record.num_bindings = num_bindings;
        job->record.num_attributes = num_attributes;
        job->id = id;
        g_queue_push_tail(&pipeline_prewarm.live_jobs, job);
        qemu_cond_signal(&pipeline_prewarm.cond);
    }
    qemu_mutex_unlock(&pipeline_prewarm.lock);
    return room;
}

static void drain_retired_pipelines(PGRAPHVkState *r)
{
    if (!r->retired_pipelines || r->retired_pipelines->len == 0) {
        return;
    }
    for (guint i = 0; i < r->retired_pipelines->len; i++) {
        VkPipeline pipeline =
            g_array_index(r->retired_pipelines, VkPipeline, i);
        vkDestroyPipeline(r->device, pipeline, NULL);
    }
    g_array_set_size(r->retired_pipelines, 0);
}

static void retire_pipeline(PGRAPHVkState *r, VkPipeline pipeline)
{
    if (pipeline == VK_NULL_HANDLE) {
        return;
    }
    if (!r->retired_pipelines) {
        vkDestroyPipeline(r->device, pipeline, NULL);
        return;
    }
    g_array_append_val(r->retired_pipelines, pipeline);
}

static void prewarm_process_results(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    if (qatomic_read(&pipeline_prewarm.result_count) == 0) {
        return;
    }

    GQueue done = G_QUEUE_INIT;
    qemu_mutex_lock(&pipeline_prewarm.lock);
    GList *link = pipeline_prewarm.results.head;
    while (link != NULL) {
        GList *next = link->next;
        PrebuiltPipeline *candidate = link->data;
        if (candidate->id != 0) {
            g_queue_delete_link(&pipeline_prewarm.results, link);
            qatomic_dec(&pipeline_prewarm.result_count);
            g_queue_push_tail(&done, candidate);
        }
        link = next;
    }
    qemu_mutex_unlock(&pipeline_prewarm.lock);

    PrebuiltPipeline *result;
    while ((result = g_queue_pop_head(&done)) != NULL) {
        PipelineBinding *found = NULL;
        unsigned int bin = lru_hash_to_bin(&r->pipeline_cache,
                                           result->hash);
        LruNode *iter;
        QTAILQ_FOREACH(iter, &r->pipeline_cache.bins[bin], next_bin) {
            if (iter->hash != result->hash) {
                continue;
            }
            PipelineBinding *snode =
                container_of(iter, PipelineBinding, node);
            if (memcmp(&snode->key, &result->key, sizeof(PipelineKey)) ==
                0) {
                found = snode;
                break;
            }
        }

        if (found != NULL && found->async_pending &&
            found->async_id == result->id) {
            if (result->pipeline != VK_NULL_HANDLE) {
                VkPipeline old = found->pipeline;
                bool old_shared_pipeline = found->shared_pipeline;
                found->pipeline = result->pipeline;
                found->layout = result->layout;
                found->shared_layout = true;
                found->shared_pipeline = false;
                found->has_dynamic_line_width =
                    result->has_dynamic_line_width;
                found->uses_interpreter_shader = false;
                found->async_pending = false;
                found->async_id = 0;
                if (r->pipeline_binding == found) {
                    r->pipeline_binding_changed = true;
                }
                if (!old_shared_pipeline) {
                    retire_pipeline(r, old);
                }
                result->pipeline = VK_NULL_HANDLE;
            } else {
                found->async_pending = false;
                found->async_id = 0;
                fprintf(stderr,
                        "nv2a: async specialized pipeline build failed; "
                        "keeping interpreter pipeline\n");
            }
        }

        if (result->pipeline != VK_NULL_HANDLE) {
            vkDestroyPipeline(r->device, result->pipeline, NULL);
        }
        g_free(result);
    }
}

static GByteArray *prewarm_usage_snapshot_locked(void)
{
    if (pipeline_usage.count == 0) {
        return NULL;
    }

    PipelineRecordHeader header = {
        .magic = PIPELINE_RECORD_MAGIC,
        .version = PIPELINE_RECORD_VERSION,
        .count = pipeline_usage.count,
        .reserved = pipeline_record_caps,
    };
    size_t size = sizeof(header) +
                  (size_t)pipeline_usage.count *
                      sizeof(PipelineRecordEntry);
    GByteArray *data = g_byte_array_sized_new(size);
    g_byte_array_append(data, (const guint8 *)&header, sizeof(header));
    uint32_t order[PIPELINE_RECORD_MAX];
    for (uint32_t i = 0; i < pipeline_usage.count; i++) {
        order[i] = i;
    }
    for (uint32_t i = 1; i < pipeline_usage.count; i++) {
        uint32_t index = order[i];
        uint64_t last_use = pipeline_usage.entries[index].last_use;
        uint32_t j = i;
        while (j > 0 &&
               pipeline_usage.entries[order[j - 1]].last_use < last_use) {
            order[j] = order[j - 1];
            j--;
        }
        order[j] = index;
    }
    for (uint32_t i = 0; i < pipeline_usage.count; i++) {
        g_byte_array_append(
            data,
            (const guint8 *)&pipeline_usage.entries[order[i]].record,
            sizeof(PipelineRecordEntry));
    }
    return data;
}

static void pipeline_cache_save_usage(void)
{
    qemu_mutex_lock(&pipeline_usage_lock);
    uint64_t generation = pipeline_usage_generation;
    bool dirty = pipeline_usage_dirty;
    GByteArray *data = dirty ? prewarm_usage_snapshot_locked() : NULL;
    qemu_mutex_unlock(&pipeline_usage_lock);

    bool saved = true;
    if (data != NULL) {
        saved = pgraph_vk_cache_store(PIPELINE_RECORD_FILE, data->data,
                                      data->len);
        g_byte_array_unref(data);
    }

    qemu_mutex_lock(&pipeline_usage_lock);
    if (saved && pipeline_usage_generation == generation) {
        pipeline_usage_dirty = false;
    }
    qemu_mutex_unlock(&pipeline_usage_lock);
}

static void prewarm_persist_usage(void)
{
    qemu_mutex_lock(&pipeline_usage_lock);
    GByteArray *data = prewarm_usage_snapshot_locked();
    qemu_mutex_unlock(&pipeline_usage_lock);
    if (data != NULL) {
        pgraph_vk_cache_store(PIPELINE_RECORD_FILE, data->data, data->len);
        g_byte_array_unref(data);
    }
    qemu_mutex_lock(&pipeline_usage_lock);
    pipeline_usage_dirty = false;
    qemu_mutex_unlock(&pipeline_usage_lock);
}

static void prewarm_shutdown(PGRAPHVkState *r)
{
    if (pipeline_prewarm.started) {
        qemu_mutex_lock(&pipeline_prewarm.lock);
        pipeline_prewarm.stopping = true;
        qemu_cond_broadcast(&pipeline_prewarm.cond);
        qemu_mutex_unlock(&pipeline_prewarm.lock);

        for (uint32_t i = 0; i < PREWARM_THREADS; i++) {
            qemu_thread_join(&pipeline_prewarm.workers[i].thread);
        }

        VkPipelineCache caches[PREWARM_THREADS];
        uint32_t num_caches = 0;
        for (uint32_t i = 0; i < PREWARM_THREADS; i++) {
            if (pipeline_prewarm.workers[i].cache != VK_NULL_HANDLE) {
                caches[num_caches++] = pipeline_prewarm.workers[i].cache;
            }
        }
        if (pipeline_prewarm.compiled_any && num_caches > 0 &&
            r->vk_pipeline_cache != VK_NULL_HANDLE) {
            qemu_mutex_lock(&r->pipeline_cache_lock);
            VkResult merge_result =
                vkMergePipelineCaches(r->device, r->vk_pipeline_cache,
                                      num_caches, caches);
            qemu_mutex_unlock(&r->pipeline_cache_lock);
            if (merge_result == VK_SUCCESS) {
                pipeline_cache_dirty = true;
            }
        }
        for (uint32_t i = 0; i < PREWARM_THREADS; i++) {
            if (pipeline_prewarm.workers[i].cache != VK_NULL_HANDLE) {
                vkDestroyPipelineCache(
                    r->device, pipeline_prewarm.workers[i].cache, NULL);
                pipeline_prewarm.workers[i].cache = VK_NULL_HANDLE;
            }
        }

        PipelineJob *job;
        while ((job = g_queue_pop_head(&pipeline_prewarm.live_jobs)) !=
               NULL) {
            g_free(job);
        }
        while ((job = g_queue_pop_head(&pipeline_prewarm.interp_jobs)) !=
               NULL) {
            g_free(job);
        }
        while ((job = g_queue_pop_head(&pipeline_prewarm.jobs)) != NULL) {
            g_free(job);
        }
        PrebuiltPipeline *result;
        while ((result = g_queue_pop_head(&pipeline_prewarm.results)) !=
               NULL) {
            if (result->pipeline != VK_NULL_HANDLE) {
                vkDestroyPipeline(r->device, result->pipeline, NULL);
            }
            g_free(result);
        }
        g_queue_clear(&pipeline_prewarm.jobs);
        g_queue_clear(&pipeline_prewarm.interp_jobs);
        g_queue_clear(&pipeline_prewarm.live_jobs);
        g_queue_clear(&pipeline_prewarm.results);
        qemu_mutex_destroy(&pipeline_prewarm.lock);
        qemu_cond_destroy(&pipeline_prewarm.cond);
        pipeline_prewarm.started = false;
        pipeline_prewarm.result_count = 0;
    }

    prewarm_persist_usage();
    qemu_mutex_lock(&pipeline_usage_lock);
    memset(&pipeline_usage, 0, sizeof(pipeline_usage));
    pipeline_usage_dirty = false;
    qemu_mutex_unlock(&pipeline_usage_lock);
}

#define PGRAPH_VK_FRAMEBUFFER_CACHE_MAX 128

typedef struct FramebufferKey {
    VkRenderPass render_pass;
    VkImageView color_view;
    VkImageView zeta_view;
    uint32_t width;
    uint32_t height;
} FramebufferKey;

struct FramebufferBinding {
    FramebufferKey key;
    VkFramebuffer framebuffer;
    uint64_t last_used_generation;
    FramebufferBinding *prev;
    FramebufferBinding *next;
};

static guint framebuffer_key_hash(gconstpointer data)
{
    const FramebufferBinding *entry = data;
    uint64_t h = (uintptr_t)entry->key.render_pass;
    h = (h * 0x9e3779b97f4a7c15ULL) ^ (uintptr_t)entry->key.color_view;
    h = (h * 0x9e3779b97f4a7c15ULL) ^ (uintptr_t)entry->key.zeta_view;
    h = (h * 0x9e3779b97f4a7c15ULL) ^
        ((uint64_t)entry->key.width << 32) ^ entry->key.height;
    h ^= h >> 32;
    return (guint)h;
}

static gboolean framebuffer_key_equal(gconstpointer a, gconstpointer b)
{
    const FramebufferBinding *entry_a = a;
    const FramebufferBinding *entry_b = b;
    return entry_a->key.render_pass == entry_b->key.render_pass &&
           entry_a->key.color_view == entry_b->key.color_view &&
           entry_a->key.zeta_view == entry_b->key.zeta_view &&
           entry_a->key.width == entry_b->key.width &&
           entry_a->key.height == entry_b->key.height;
}

static void init_framebuffer_cache(PGRAPHVkState *r)
{
    r->framebuffer_cache = g_hash_table_new(framebuffer_key_hash,
                                           framebuffer_key_equal);
    r->framebuffer_lru_head = NULL;
    r->framebuffer_lru_tail = NULL;
    r->current_framebuffer = NULL;
    r->framebuffer_cache_count = 0;
    r->framebuffer_use_generation = 0;
}

static void framebuffer_cache_unlink(PGRAPHVkState *r,
                                     FramebufferBinding *entry)
{
    if (entry->prev) {
        entry->prev->next = entry->next;
    } else {
        r->framebuffer_lru_head = entry->next;
    }
    if (entry->next) {
        entry->next->prev = entry->prev;
    } else {
        r->framebuffer_lru_tail = entry->prev;
    }
    entry->prev = NULL;
    entry->next = NULL;
}

static void framebuffer_cache_append(PGRAPHVkState *r,
                                     FramebufferBinding *entry)
{
    entry->prev = r->framebuffer_lru_tail;
    entry->next = NULL;
    if (r->framebuffer_lru_tail) {
        r->framebuffer_lru_tail->next = entry;
    } else {
        r->framebuffer_lru_head = entry;
    }
    r->framebuffer_lru_tail = entry;
}

static void framebuffer_lru_touch(PGRAPHVkState *r,
                                  FramebufferBinding *entry)
{
    if (r->framebuffer_lru_tail == entry) {
        return;
    }
    framebuffer_cache_unlink(r, entry);
    framebuffer_cache_append(r, entry);
}

static void framebuffer_cache_remove(PGRAPHVkState *r,
                                     FramebufferBinding *entry)
{
    assert(entry != NULL);
    framebuffer_cache_unlink(r, entry);
    if (r->current_framebuffer == entry) {
        r->current_framebuffer = NULL;
    }
    g_hash_table_remove(r->framebuffer_cache, entry);
    if (entry->framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(r->device, entry->framebuffer, NULL);
    }
    g_free(entry);
    r->framebuffer_cache_count--;
}

static bool framebuffer_entry_gpu_in_use(const PGRAPHVkState *r,
                                         const FramebufferBinding *entry)
{
    return (r->in_command_buffer || r->command_buffer_fence_pending) &&
           entry->last_used_generation == r->framebuffer_use_generation;
}

static bool framebuffer_entry_can_evict(const PGRAPHVkState *r,
                                        const FramebufferBinding *entry)
{
    if (entry == r->current_framebuffer) {
        return false;
    }
    return !framebuffer_entry_gpu_in_use(r, entry);
}

static void finalize_framebuffer_cache(PGRAPHVkState *r)
{
    if (!r->framebuffer_cache) {
        return;
    }
    while (r->framebuffer_lru_head) {
        framebuffer_cache_remove(r, r->framebuffer_lru_head);
    }
    g_hash_table_destroy(r->framebuffer_cache);
    r->framebuffer_cache = NULL;
}

void pgraph_vk_framebuffer_cache_remove_view(PGRAPHVkState *r,
                                             VkImageView view)
{
    if (!r->framebuffer_cache || view == VK_NULL_HANDLE) {
        return;
    }

    bool current_removed = false;
    FramebufferBinding *entry = r->framebuffer_lru_head;
    while (entry) {
        FramebufferBinding *next = entry->next;
        if ((entry->key.color_view == view ||
             entry->key.zeta_view == view) &&
            !framebuffer_entry_gpu_in_use(r, entry)) {
            if (r->current_framebuffer == entry) {
                current_removed = true;
            }
            framebuffer_cache_remove(r, entry);
        }
        entry = next;
    }
    if (current_removed) {
        r->framebuffer_dirty = true;
    }
}

static void create_frame_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->color_binding || r->zeta_binding);

    VkImageView attachments[2];
    int attachment_count = 0;

    if (r->color_binding) {
        attachments[attachment_count++] = r->color_binding->image_view;
    }
    if (r->zeta_binding) {
        attachments[attachment_count++] = r->zeta_binding->image_view;
    }

    SurfaceBinding *binding = r->color_binding ? : r->zeta_binding;

    VkFramebufferCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
        .renderPass = r->render_pass,
        .attachmentCount = attachment_count,
        .pAttachments = attachments,
        .width = binding->width,
        .height = binding->height,
        .layers = 1,
    };
    pgraph_apply_scaling_factor(pg, &create_info.width, &create_info.height);

    FramebufferBinding probe = { 0 };
    probe.key.render_pass = r->render_pass;
    probe.key.color_view = r->color_binding ?
                               r->color_binding->image_view :
                               VK_NULL_HANDLE;
    probe.key.zeta_view = r->zeta_binding ?
                              r->zeta_binding->image_view :
                              VK_NULL_HANDLE;
    probe.key.width = create_info.width;
    probe.key.height = create_info.height;

    uint64_t use_generation = r->framebuffer_use_generation +
                              (r->in_command_buffer ? 0 : 1);
    FramebufferBinding *entry =
        g_hash_table_lookup(r->framebuffer_cache, &probe);
    if (entry) {
        entry->last_used_generation = use_generation;
        framebuffer_lru_touch(r, entry);
        r->current_framebuffer = entry;
        return;
    }

    while (r->framebuffer_cache_count >= PGRAPH_VK_FRAMEBUFFER_CACHE_MAX) {
        FramebufferBinding *victim = r->framebuffer_lru_head;
        while (victim && !framebuffer_entry_can_evict(r, victim)) {
            victim = victim->next;
        }
        if (!victim) {
            break;
        }
        framebuffer_cache_remove(r, victim);
    }

    NV2A_VK_DPRINTF("Creating framebuffer");
    entry = g_new0(FramebufferBinding, 1);
    entry->key = probe.key;
    VK_CHECK(vkCreateFramebuffer(r->device, &create_info, NULL,
                                 &entry->framebuffer));
    entry->last_used_generation = use_generation;
    g_hash_table_insert(r->framebuffer_cache, entry, entry);
    framebuffer_cache_append(r, entry);
    r->framebuffer_cache_count++;
    r->current_framebuffer = entry;
}

static void create_clear_pipeline(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    NV2A_VK_DGROUP_BEGIN("Creating clear pipeline");

    PipelineKey key;
    memset(&key, 0, sizeof(key));
    key.clear = true;
    init_render_pass_state(pg, &key.render_pass_state);

    key.regs[0] = r->clear_parameter;

    uint64_t hash = fast_hash((void *)&key, sizeof(key));
    LruNode *node = lru_lookup(&r->pipeline_cache, hash, &key);
    PipelineBinding *snode = container_of(node, PipelineBinding, node);

    if (snode->pipeline != VK_NULL_HANDLE) {
        NV2A_VK_DPRINTF("Cache hit");
        qatomic_inc(&g_nv2a_stats.pipeline_cache_hits);
        r->pipeline_binding_changed = r->pipeline_binding != snode;
        r->pipeline_binding = snode;
        NV2A_VK_DGROUP_END();
        return;
    }

    NV2A_VK_DPRINTF("Cache miss");
    qatomic_inc(&g_nv2a_stats.pipeline_cache_misses);
    nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_GEN);
    memcpy(&snode->key, &key, sizeof(key));

    bool clear_any_color_channels =
        r->clear_parameter & NV097_CLEAR_SURFACE_COLOR;
    bool clear_all_color_channels =
        (r->clear_parameter & NV097_CLEAR_SURFACE_COLOR) ==
        (NV097_CLEAR_SURFACE_R | NV097_CLEAR_SURFACE_G | NV097_CLEAR_SURFACE_B |
         NV097_CLEAR_SURFACE_A);
    bool partial_color_clear =
        clear_any_color_channels && !clear_all_color_channels;

    int num_active_shader_stages = 0;
    VkPipelineShaderStageCreateInfo shader_stages[2];
    shader_stages[num_active_shader_stages++] =
        (VkPipelineShaderStageCreateInfo){
            .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .stage = VK_SHADER_STAGE_VERTEX_BIT,
            .module = r->quad_vert_module->module,
            .pName = "main",
        };
    if (partial_color_clear) {
        shader_stages[num_active_shader_stages++] =
            (VkPipelineShaderStageCreateInfo){
                .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
                .module = r->solid_frag_module->module,
                .pName = "main",
            };
     }

    VkPipelineVertexInputStateCreateInfo vertex_input = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO,
    };

    VkPipelineInputAssemblyStateCreateInfo input_assembly = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
        .topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST,
        .primitiveRestartEnable = XGRID_VK_PRIMITIVE_RESTART,
    };

    VkPipelineViewportStateCreateInfo viewport_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
        .viewportCount = 1,
        .scissorCount = 1,
    };

    VkPipelineRasterizationStateCreateInfo rasterizer = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
        .depthClampEnable = VK_FALSE,
        .rasterizerDiscardEnable = VK_FALSE,
        .polygonMode = VK_POLYGON_MODE_FILL,
        .lineWidth = 1.0f,
        .cullMode = VK_CULL_MODE_BACK_BIT,
        .frontFace = VK_FRONT_FACE_CLOCKWISE,
        .depthBiasEnable = VK_FALSE,
    };

    VkPipelineMultisampleStateCreateInfo multisampling = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
        .sampleShadingEnable = VK_FALSE,
        .rasterizationSamples = VK_SAMPLE_COUNT_1_BIT,
    };

    VkPipelineDepthStencilStateCreateInfo depth_stencil = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO,
        .depthTestEnable = VK_TRUE,
        .depthWriteEnable =
            (r->clear_parameter & NV097_CLEAR_SURFACE_Z) ? VK_TRUE : VK_FALSE,
        .depthCompareOp = VK_COMPARE_OP_ALWAYS,
        .depthBoundsTestEnable = VK_FALSE,
    };

    if (r->clear_parameter & NV097_CLEAR_SURFACE_STENCIL) {
        depth_stencil.stencilTestEnable = VK_TRUE;
        depth_stencil.front.failOp = VK_STENCIL_OP_REPLACE;
        depth_stencil.front.passOp = VK_STENCIL_OP_REPLACE;
        depth_stencil.front.depthFailOp = VK_STENCIL_OP_REPLACE;
        depth_stencil.front.compareOp = VK_COMPARE_OP_ALWAYS;
        depth_stencil.front.compareMask = 0xff;
        depth_stencil.front.writeMask = 0xff;
        depth_stencil.front.reference = 0xff;
        depth_stencil.back = depth_stencil.front;
    }

    VkColorComponentFlags write_mask = 0;
    if (r->clear_parameter & NV097_CLEAR_SURFACE_R)
        write_mask |= VK_COLOR_COMPONENT_R_BIT;
    if (r->clear_parameter & NV097_CLEAR_SURFACE_G)
        write_mask |= VK_COLOR_COMPONENT_G_BIT;
    if (r->clear_parameter & NV097_CLEAR_SURFACE_B)
        write_mask |= VK_COLOR_COMPONENT_B_BIT;
    if (r->clear_parameter & NV097_CLEAR_SURFACE_A)
        write_mask |= VK_COLOR_COMPONENT_A_BIT;

    VkPipelineColorBlendAttachmentState color_blend_attachment = {
        .colorWriteMask = write_mask,
        .blendEnable = VK_TRUE,
        .colorBlendOp = VK_BLEND_OP_ADD,
        .dstColorBlendFactor = VK_BLEND_FACTOR_ZERO,
        .srcColorBlendFactor = VK_BLEND_FACTOR_CONSTANT_COLOR,
        .alphaBlendOp = VK_BLEND_OP_ADD,
        .dstAlphaBlendFactor = VK_BLEND_FACTOR_ZERO,
        .srcAlphaBlendFactor = VK_BLEND_FACTOR_CONSTANT_ALPHA,
    };

    VkPipelineColorBlendStateCreateInfo color_blending = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
        .logicOpEnable = VK_FALSE,
        .logicOp = VK_LOGIC_OP_COPY,
        .attachmentCount = r->color_binding ? 1 : 0,
        .pAttachments = r->color_binding ? &color_blend_attachment : NULL,
    };

    VkDynamicState dynamic_states[] = { VK_DYNAMIC_STATE_VIEWPORT,
                                        VK_DYNAMIC_STATE_SCISSOR,
                                        VK_DYNAMIC_STATE_BLEND_CONSTANTS };
    VkPipelineDynamicStateCreateInfo dynamic_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
        .dynamicStateCount = partial_color_clear ? 3 : 2,
        .pDynamicStates = dynamic_states,
    };

    VkPipelineLayoutCreateInfo pipeline_layout_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
    };

    VkPipelineLayout layout;
    VK_CHECK(vkCreatePipelineLayout(r->device, &pipeline_layout_info, NULL,
                                    &layout));

    VkGraphicsPipelineCreateInfo pipeline_info = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .stageCount = num_active_shader_stages,
        .pStages = shader_stages,
        .pVertexInputState = &vertex_input,
        .pInputAssemblyState = &input_assembly,
        .pViewportState = &viewport_state,
        .pRasterizationState = &rasterizer,
        .pMultisampleState = &multisampling,
        .pDepthStencilState = r->zeta_binding ? &depth_stencil : NULL,
        .pColorBlendState = &color_blending,
        .pDynamicState = &dynamic_state,
        .layout = layout,
        .renderPass = get_render_pass(r, &key.render_pass_state),
        .subpass = 0,
        .basePipelineHandle = VK_NULL_HANDLE,
    };

    VkPipeline pipeline;
    int64_t pipeline_start = nv2a_profile_compile_begin();
    qemu_mutex_lock(&r->pipeline_cache_lock);
    VkResult create_result = vkCreateGraphicsPipelines(
        r->device, r->vk_pipeline_cache, 1, &pipeline_info, NULL, &pipeline);
    qemu_mutex_unlock(&r->pipeline_cache_lock);
    VK_CHECK(create_result);
    nv2a_profile_pipeline_compile_end(pipeline_start);
    pgraph_vk_mark_pipeline_cache_dirty();

    snode->pipeline = pipeline;
    snode->layout = layout;
    snode->shared_layout = false;
    snode->render_pass = pipeline_info.renderPass;
    snode->has_dynamic_line_width = false;
    snode->draw_time = pg->draw_time;

    r->pipeline_binding = snode;
    r->pipeline_binding_changed = true;

    NV2A_VK_DGROUP_END();
}

static bool check_render_pass_dirty(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    assert(r->pipeline_binding);

    RenderPassState state;
    init_render_pass_state(pg, &state);

    return memcmp(&state, &r->pipeline_binding->key.render_pass_state,
                  sizeof(state)) != 0;
}

// Quickly check for any state changes that would require more analysis
static bool check_pipeline_dirty(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (!r->pipeline_binding || r->shader_bindings_changed ||
        r->texture_bindings_changed || check_render_pass_dirty(pg)) {
        return true;
    }

    unsigned int regs[5];
    int num_regs = 0;
    regs[num_regs++] = NV_PGRAPH_BLEND;
    regs[num_regs++] = NV_PGRAPH_CONTROL_0;
    if (!r->extended_dynamic_state) {
        regs[num_regs++] = NV_PGRAPH_CONTROL_1;
        regs[num_regs++] = NV_PGRAPH_CONTROL_2;
        regs[num_regs++] = NV_PGRAPH_SETUPRASTER;
    }

    for (int i = 0; i < num_regs; i++) {
        if (pgraph_is_reg_dirty(pg, regs[i])) {
            return true;
        }
    }

    // FIXME: Use dirty bits instead
    if (!r->vertex_input_dynamic_state &&
        (memcmp(r->vertex_attribute_descriptions,
                r->pipeline_binding->key.attribute_descriptions,
                r->num_active_vertex_attribute_descriptions *
                    sizeof(r->vertex_attribute_descriptions[0])) ||
         memcmp(r->vertex_binding_descriptions,
                r->pipeline_binding->key.binding_descriptions,
                r->num_active_vertex_binding_descriptions *
                    sizeof(r->vertex_binding_descriptions[0])))) {
        return true;
    }

    nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_NOTDIRTY);

    return false;
}

static void init_pipeline_key(PGRAPHState *pg, PipelineKey *key)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    memset(key, 0, sizeof(*key));
    init_render_pass_state(pg, &key->render_pass_state);
    memcpy(&key->shader_state, &r->shader_binding->state, sizeof(ShaderState));
    if (!r->vertex_input_dynamic_state) {
        memcpy(key->binding_descriptions, r->vertex_binding_descriptions,
               sizeof(key->binding_descriptions[0]) *
                   r->num_active_vertex_binding_descriptions);
        memcpy(key->attribute_descriptions, r->vertex_attribute_descriptions,
               sizeof(key->attribute_descriptions[0]) *
                   r->num_active_vertex_attribute_descriptions);
    }

    const int regs[] = {
        NV_PGRAPH_BLEND,       NV_PGRAPH_BLENDCOLOR,  NV_PGRAPH_CONTROL_0,
        NV_PGRAPH_CONTROL_1,   NV_PGRAPH_CONTROL_2,   NV_PGRAPH_CONTROL_3,
        NV_PGRAPH_SETUPRASTER, NV_PGRAPH_ZOFFSETBIAS, NV_PGRAPH_ZOFFSETFACTOR,
    };
    assert(ARRAY_SIZE(regs) == ARRAY_SIZE(key->regs));
    for (int i = 0; i < ARRAY_SIZE(regs); i++) {
        key->regs[i] = pgraph_reg_r(pg, regs[i]);
    }

    /* Blend constants are always dynamic. */
    key->regs[PIPELINE_REG_BLENDCOLOR] = 0;
    /* Unused by the pipeline. */
    key->regs[PIPELINE_REG_CONTROL_3] = 0;
    key->regs[PIPELINE_REG_ZOFFSETBIAS] = 0;
    key->regs[PIPELINE_REG_ZOFFSETFACTOR] = 0;

    if (r->extended_dynamic_state) {
        key->regs[PIPELINE_REG_CONTROL_0] &=
            NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE |
            NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE |
            NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE |
            NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
        key->regs[PIPELINE_REG_CONTROL_1] = 0;
        key->regs[PIPELINE_REG_CONTROL_2] = 0;
        key->regs[PIPELINE_REG_SETUPRASTER] = 0;
    }
}

static void create_pipeline_sync_fallback(PGRAPHState *pg,
                                          const PipelineKey *key,
                                          uint32_t num_bindings,
                                          uint32_t num_attributes,
                                          VkRenderPass render_pass,
                                          VkPipelineLayout *out_layout,
                                          VkPipeline *out_pipeline,
                                          bool *out_has_dynamic_line_width)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    bool need_geometry_shader =
        r->enabled_physical_device_features.geometryShader &&
        pgraph_glsl_need_geom(&key->shader_state.geom);
    VkShaderModule vsh = pgraph_vk_prewarm_shader_module(
        r, &key->shader_state, VK_SHADER_STAGE_VERTEX_BIT,
        need_geometry_shader, false);
    VkShaderModule geom = VK_NULL_HANDLE;
    VkShaderModule psh = VK_NULL_HANDLE;
    bool created = false;

    if (vsh == VK_NULL_HANDLE) {
        goto out;
    }
    if (need_geometry_shader) {
        geom = pgraph_vk_prewarm_shader_module(
            r, &key->shader_state, VK_SHADER_STAGE_GEOMETRY_BIT, true,
            false);
        if (geom == VK_NULL_HANDLE) {
            goto out;
        }
    }
    psh = pgraph_vk_prewarm_shader_module(
        r, &key->shader_state, VK_SHADER_STAGE_FRAGMENT_BIT, false, false);
    if (psh == VK_NULL_HANDLE) {
        goto out;
    }

    int64_t pipeline_start = nv2a_profile_compile_begin();
    qemu_mutex_lock(&r->pipeline_cache_lock);
    created = create_pipeline_from_key(
        r, r->vk_pipeline_cache, key, num_bindings, num_attributes, vsh,
        geom, psh, render_pass, out_layout, out_pipeline,
        out_has_dynamic_line_width, false);
    qemu_mutex_unlock(&r->pipeline_cache_lock);
    nv2a_profile_pipeline_compile_end(pipeline_start);

out:
    if (geom != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, geom, NULL);
    }
    if (vsh != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, vsh, NULL);
    }
    if (psh != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, psh, NULL);
    }
    if (!created) {
        fprintf(stderr, "nv2a: Failed to create Vulkan pipeline\n");
        abort();
    }
}

static void create_pipeline(PGRAPHState *pg)
{
    NV2A_VK_DGROUP_BEGIN("Creating pipeline");

    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;

    pgraph_vk_bind_textures(d);
    pgraph_vk_bind_shaders(pg);
    prewarm_process_results(pg);

    // FIXME: If nothing was dirty, don't even try creating the key or hashing.
    //        Just use the same pipeline.
    bool pipeline_dirty = check_pipeline_dirty(pg);

    pgraph_clear_dirty_reg_map(pg);
    // FIXME: We could clear less

    if (r->pipeline_binding && !pipeline_dirty) {
        NV2A_VK_DPRINTF("Cache hit");
        NV2A_VK_DGROUP_END();
        return;
    }

    PipelineKey key;
    init_pipeline_key(pg, &key);
    uint64_t hash = fast_hash((void *)&key, sizeof(key));

    LruNode *node = lru_lookup(&r->pipeline_cache, hash, &key);
    PipelineBinding *snode = container_of(node, PipelineBinding, node);
    if (snode->pipeline != VK_NULL_HANDLE) {
        NV2A_VK_DPRINTF("Cache hit");
        qatomic_inc(&g_nv2a_stats.pipeline_cache_hits);
        if (!snode->usage_recorded) {
            prewarm_record_pipeline(
                &key, r->num_active_vertex_binding_descriptions,
                r->num_active_vertex_attribute_descriptions);
            snode->usage_recorded = true;
        }
        if (r->pipeline_binding != snode) {
            r->pipeline_binding_changed = true;
        }
        r->pipeline_binding = snode;
        NV2A_VK_DGROUP_END();
        return;
    }

    memcpy(&snode->key, &key, sizeof(key));
    snode->uses_interpreter_shader = false;
    snode->shared_pipeline = false;
    snode->async_pending = false;
    snode->async_id = 0;

    uint32_t num_bindings = r->num_active_vertex_binding_descriptions;
    uint32_t num_attributes = r->num_active_vertex_attribute_descriptions;
    VkRenderPass render_pass = get_render_pass(r, &key.render_pass_state);

    PrebuiltPipeline *prebuilt = prewarm_take_result(hash, &key);
    if (prebuilt != NULL) {
        qatomic_inc(&g_nv2a_stats.pipeline_cache_hits);
        snode->pipeline = prebuilt->pipeline;
        snode->layout = prebuilt->layout;
        snode->shared_layout = true;
        snode->shared_pipeline = false;
        snode->render_pass = render_pass;
        snode->has_dynamic_line_width = prebuilt->has_dynamic_line_width;
        snode->draw_time = pg->draw_time;
        g_free(prebuilt);
    } else if (r->shader_binding->interp_fallback &&
               qatomic_load_acquire(&r->interpreter_available)) {
        qatomic_inc(&g_nv2a_stats.pipeline_cache_misses);
        nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_GEN);

        VkPipelineLayout layout =
            r->use_push_constants_for_uniform_attrs ?
                r->pipeline_layouts[NV2A_VERTEXSHADER_ATTRIBUTES] :
                r->pipeline_layouts[0];
        InterpreterPipelineKey interp_key;
        pgraph_vk_make_interpreter_pipeline_key(&key, &interp_key);

        VkPipeline pipeline = VK_NULL_HANDLE;
        bool shared_pipeline = false;
        bool has_dynamic_line_width = false;
        bool created = get_or_create_interpreter_pipeline(
            r, &interp_key, render_pass, &pipeline, &shared_pipeline,
            &has_dynamic_line_width);
        if (created) {
            snode->pipeline = pipeline;
            snode->layout = layout;
            snode->shared_layout = true;
            snode->shared_pipeline = shared_pipeline;
            snode->render_pass = render_pass;
            snode->has_dynamic_line_width = has_dynamic_line_width;
            snode->draw_time = pg->draw_time;
            snode->uses_interpreter_shader = true;

            uint64_t id = r->next_pipeline_job_id++;
            if (prewarm_enqueue_live(&key, num_bindings, num_attributes,
                                     id)) {
                snode->async_pending = true;
                snode->async_id = id;
            }
        } else {
            create_pipeline_sync_fallback(
                pg, &key, num_bindings, num_attributes, render_pass,
                &layout, &pipeline, &has_dynamic_line_width);
            pgraph_vk_mark_pipeline_cache_dirty();
            snode->pipeline = pipeline;
            snode->layout = layout;
            snode->shared_layout = true;
            snode->shared_pipeline = false;
            snode->render_pass = render_pass;
            snode->has_dynamic_line_width = has_dynamic_line_width;
            snode->draw_time = pg->draw_time;
        }
    } else {
        NV2A_VK_DPRINTF("Cache miss");
        qatomic_inc(&g_nv2a_stats.pipeline_cache_misses);
        nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_GEN);

        VkShaderModule geom_module =
            (r->shader_binding->geom.module_info &&
             r->enabled_physical_device_features.geometryShader) ?
                r->shader_binding->geom.module_info->module :
                VK_NULL_HANDLE;
        VkPipelineLayout layout = VK_NULL_HANDLE;
        VkPipeline pipeline = VK_NULL_HANDLE;
        bool has_dynamic_line_width = false;
        int64_t pipeline_start = nv2a_profile_compile_begin();
        qemu_mutex_lock(&r->pipeline_cache_lock);
        bool created = create_pipeline_from_key(
            r, r->vk_pipeline_cache, &key, num_bindings, num_attributes,
            r->shader_binding->vsh.module_info->module, geom_module,
            r->shader_binding->psh.module_info->module, render_pass, &layout,
            &pipeline, &has_dynamic_line_width, false);
        qemu_mutex_unlock(&r->pipeline_cache_lock);
        nv2a_profile_pipeline_compile_end(pipeline_start);
        if (!created) {
            fprintf(stderr, "nv2a: Failed to create Vulkan pipeline\n");
            abort();
        }
        pgraph_vk_mark_pipeline_cache_dirty();

        snode->pipeline = pipeline;
        snode->layout = layout;
        snode->shared_layout = true;
        snode->shared_pipeline = false;
        snode->render_pass = render_pass;
        snode->has_dynamic_line_width = has_dynamic_line_width;
        snode->draw_time = pg->draw_time;
    }

    if (!snode->usage_recorded) {
        prewarm_record_pipeline(&key, num_bindings, num_attributes);
        snode->usage_recorded = true;
    }

    r->pipeline_binding = snode;
    r->pipeline_binding_changed = true;

    NV2A_VK_DGROUP_END();
}

static void push_vertex_attr_values(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (!r->use_push_constants_for_uniform_attrs) {
        return;
    }

    // FIXME: Partial updates

    float values[NV2A_VERTEXSHADER_ATTRIBUTES][4];
    int num_uniform_attrs = 0;

    pgraph_get_inline_values(pg, r->shader_binding->state.vsh.uniform_attrs,
                             values, &num_uniform_attrs);

    if (num_uniform_attrs > 0) {
        vkCmdPushConstants(r->command_buffer, r->pipeline_binding->layout,
                           VK_SHADER_STAGE_VERTEX_BIT, 0,
                           num_uniform_attrs * 4 * sizeof(float),
                           &values);
    }
}

static void bind_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    assert(r->descriptor_set_index >= 1);
    assert(r->descriptor_set_index <= (int)r->descriptor_sets->len);

    VkDescriptorSet set = g_array_index(
        r->descriptor_sets, VkDescriptorSet, r->descriptor_set_index - 1);
    VkPipelineLayout layout = r->pipeline_binding->layout;
    if (r->bound_descriptor_set == set &&
        r->bound_descriptor_layout == layout &&
        r->bound_uniform_buffer_offsets[0] == r->uniform_buffer_offsets[0] &&
        r->bound_uniform_buffer_offsets[1] == r->uniform_buffer_offsets[1]) {
        return;
    }

    assert(r->uniform_buffer_offsets[0] <= UINT32_MAX);
    assert(r->uniform_buffer_offsets[1] <= UINT32_MAX);
    uint32_t offsets[2] = {
        (uint32_t)r->uniform_buffer_offsets[0],
        (uint32_t)r->uniform_buffer_offsets[1],
    };
    vkCmdBindDescriptorSets(r->command_buffer, VK_PIPELINE_BIND_POINT_GRAPHICS,
                            layout, 0, 1, &set, ARRAY_SIZE(offsets), offsets);
    r->bound_descriptor_set = set;
    r->bound_descriptor_layout = layout;
    r->bound_uniform_buffer_offsets[0] = r->uniform_buffer_offsets[0];
    r->bound_uniform_buffer_offsets[1] = r->uniform_buffer_offsets[1];
}

static void begin_query(PGRAPHVkState *r)
{
    assert(r->in_command_buffer);
    assert(r->in_render_pass);
    assert(!r->query_in_flight);

    // FIXME: We should handle this. Make the query buffer bigger, but at least
    // flush current queries.
    assert(r->num_queries_in_flight < r->max_queries_in_flight);

    nv2a_profile_inc_counter(NV2A_PROF_QUERY);
    vkCmdBeginQuery(r->command_buffer, r->query_pool, r->num_queries_in_flight,
                    VK_QUERY_CONTROL_PRECISE_BIT);

    r->query_in_flight = true;
    r->new_query_needed = false;
    r->num_queries_in_flight++;
}

static void end_query(PGRAPHVkState *r)
{
    assert(r->in_command_buffer);
    assert(r->in_render_pass);
    assert(r->query_in_flight);

    vkCmdEndQuery(r->command_buffer, r->query_pool,
                  r->num_queries_in_flight - 1);
    r->query_in_flight = false;
}

static void sync_staging_buffer(PGRAPHState *pg, VkCommandBuffer cmd,
                                int index_src, int index_dst)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *b_src = &r->storage_buffers[index_src];
    StorageBuffer *b_dst = &r->storage_buffers[index_dst];

    if (!b_src->buffer_offset) {
        return;
    }

    VkBufferCopy copy_region = { .size = b_src->buffer_offset };
    vkCmdCopyBuffer(cmd, b_src->buffer, b_dst->buffer, 1, &copy_region);

    VkAccessFlags dst_access_mask;
    VkPipelineStageFlags dst_stage_mask;

    switch (index_dst) {
    case BUFFER_INDEX:
        dst_access_mask = VK_ACCESS_INDEX_READ_BIT;
        dst_stage_mask = VK_PIPELINE_STAGE_VERTEX_INPUT_BIT;
        break;
    case BUFFER_VERTEX_INLINE:
        dst_access_mask = VK_ACCESS_VERTEX_ATTRIBUTE_READ_BIT;
        dst_stage_mask = VK_PIPELINE_STAGE_VERTEX_INPUT_BIT;
        break;
    case BUFFER_UNIFORM:
        dst_access_mask =
            VK_ACCESS_UNIFORM_READ_BIT | VK_ACCESS_SHADER_READ_BIT;
        dst_stage_mask = VK_PIPELINE_STAGE_VERTEX_SHADER_BIT |
                         VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        break;
    default:
        assert(0);
        break;
    }

    VkBufferMemoryBarrier barrier = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER,
        .srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT,
        .dstAccessMask = dst_access_mask,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .buffer = b_dst->buffer,
        .size = b_src->buffer_offset
    };
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_TRANSFER_BIT, dst_stage_mask, 0,
                         0, NULL, 1, &barrier, 0, NULL);

    b_src->buffer_offset = 0;
}

static void flush_memory_buffer(PGRAPHState *pg, VkCommandBuffer cmd)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *buffer = &r->storage_buffers[BUFFER_VERTEX_RAM];

    if (buffer->buffer == VK_NULL_HANDLE) {
        bitmap_clear(r->uploaded_bitmap, 0, r->bitmap_size);
        return;
    }

    size_t bit = find_next_bit(r->uploaded_bitmap, r->bitmap_size, 0);
    while (bit < r->bitmap_size) {
        size_t end_bit =
            find_next_zero_bit(r->uploaded_bitmap, r->bitmap_size, bit);
        VkDeviceSize offset = (VkDeviceSize)bit * TARGET_PAGE_SIZE;
        VkDeviceSize end = MIN((VkDeviceSize)end_bit * TARGET_PAGE_SIZE,
                               buffer->buffer_size);
        if (end > offset) {
            VkDeviceSize size = end - offset;
            VK_CHECK(vmaFlushAllocation(r->allocator, buffer->allocation,
                                        offset, size));

            VkBufferMemoryBarrier barrier = {
                .sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER,
                .srcAccessMask = VK_ACCESS_HOST_WRITE_BIT,
                .dstAccessMask = VK_ACCESS_VERTEX_ATTRIBUTE_READ_BIT,
                .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
                .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
                .buffer = buffer->buffer,
                .offset = offset,
                .size = size,
            };

            vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_HOST_BIT,
                                 VK_PIPELINE_STAGE_VERTEX_INPUT_BIT, 0, 0,
                                 NULL, 1, &barrier, 0, NULL);
        }
        bit = find_next_bit(r->uploaded_bitmap, r->bitmap_size, end_bit);
    }

    bitmap_clear(r->uploaded_bitmap, 0, r->bitmap_size);
}

static void begin_render_pass(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->in_command_buffer);
    assert(!r->in_render_pass);

    nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_RENDERPASSES);

    unsigned int vp_width = pg->surface_binding_dim.width,
                 vp_height = pg->surface_binding_dim.height;
    pgraph_apply_scaling_factor(pg, &vp_width, &vp_height);

    assert(r->current_framebuffer != NULL);
    r->current_framebuffer->last_used_generation =
        r->framebuffer_use_generation;
    framebuffer_lru_touch(r, r->current_framebuffer);

    VkRenderPassBeginInfo render_pass_begin_info = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
        .renderPass = r->render_pass,
        .framebuffer = r->current_framebuffer->framebuffer,
        .renderArea.extent.width = vp_width,
        .renderArea.extent.height = vp_height,
        .clearValueCount = 0,
        .pClearValues = NULL,
    };
    vkCmdBeginRenderPass(r->command_buffer, &render_pass_begin_info,
                         VK_SUBPASS_CONTENTS_INLINE);
    r->in_render_pass = true;

}

static void end_render_pass(PGRAPHVkState *r)
{
    if (r->in_render_pass) {
        if (r->query_in_flight) {
            end_query(r);
        }
        vkCmdEndRenderPass(r->command_buffer);
        r->in_render_pass = false;
    }
}

const enum NV2A_PROF_COUNTERS_ENUM finish_reason_to_counter_enum[] = {
    [VK_FINISH_REASON_VERTEX_BUFFER_DIRTY] = NV2A_PROF_FINISH_VERTEX_BUFFER_DIRTY,
    [VK_FINISH_REASON_SURFACE_CREATE] = NV2A_PROF_FINISH_SURFACE_CREATE,
    [VK_FINISH_REASON_SURFACE_DOWN] = NV2A_PROF_FINISH_SURFACE_DOWN,
    [VK_FINISH_REASON_NEED_BUFFER_SPACE] = NV2A_PROF_FINISH_NEED_BUFFER_SPACE,
    [VK_FINISH_REASON_FRAMEBUFFER_DIRTY] = NV2A_PROF_FINISH_FRAMEBUFFER_DIRTY,
    [VK_FINISH_REASON_PRESENTING] = NV2A_PROF_FINISH_PRESENTING,
    [VK_FINISH_REASON_FLIP_STALL] = NV2A_PROF_FINISH_FLIP_STALL,
    [VK_FINISH_REASON_FLUSH] = NV2A_PROF_FINISH_FLUSH,
    [VK_FINISH_REASON_STALLED] = NV2A_PROF_FINISH_STALLED,
};

void pgraph_vk_wait_command_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (!r->command_buffer_fence_pending) {
        return;
    }

    VK_CHECK(vkWaitForFences(r->device, 1, &r->command_buffer_fence,
                             VK_TRUE, UINT64_MAX));
    r->command_buffer_fence_pending = false;
    r->descriptor_set_index = 0;
    if (!r->in_command_buffer) {
        drain_retired_pipelines(r);
    }

    if (r->command_buffer_budget_pending) {
        r->command_buffer_budget_pending = false;
        pgraph_vk_check_memory_budget(pg);
    }

    NV2AState *d = container_of(pg, NV2AState, pgraph);
    pgraph_vk_process_pending_reports_internal(d);
    pgraph_vk_compute_finish_complete(r);
}

void pgraph_vk_finish(PGRAPHState *pg, FinishReason finish_reason)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    bool deferred_cleanup = false;
    bool submitted = false;
    bool defer_wait = pgraph_vk_finish_defers_host_wait(finish_reason);

    assert(!r->in_draw);
    assert(r->debug_depth == 0);

    /*
     * A PRESENTING, FLIP_STALL or report STALLED submit is left in flight so
     * the display pass can queue behind it without a host wait. The deferred
     * fence is reaped only when the command buffer or its resources are
     * reused. Every other finish drains the previous submit before it reuses
     * them.
     */
    if (!defer_wait) {
        deferred_cleanup = r->command_buffer_fence_pending;
        pgraph_vk_wait_command_buffer(pg);
    }

    if (r->in_command_buffer) {
        nv2a_profile_inc_counter(finish_reason_to_counter_enum[finish_reason]);

        if (r->in_render_pass) {
            end_render_pass(r);
        }
        VK_CHECK(vkEndCommandBuffer(r->command_buffer));

        VkCommandBuffer cmd = pgraph_vk_begin_sync_commands(pg);
        sync_staging_buffer(pg, cmd, BUFFER_INDEX_STAGING, BUFFER_INDEX);
        sync_staging_buffer(pg, cmd, BUFFER_VERTEX_INLINE_STAGING,
                                BUFFER_VERTEX_INLINE);
        sync_staging_buffer(pg, cmd, BUFFER_UNIFORM_STAGING, BUFFER_UNIFORM);
        flush_memory_buffer(pg, cmd);
        pgraph_vk_end_sync_commands(pg);

        VkPipelineStageFlags wait_stage = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
        VkSubmitInfo submit_infos[] = {
            {
                .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
                .commandBufferCount = 1,
                .pCommandBuffers = &r->sync_command_buffer,
                .signalSemaphoreCount = 1,
                .pSignalSemaphores = &r->command_buffer_semaphore,
            },
            {

                .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
                .commandBufferCount = 1,
                .pCommandBuffers = &r->command_buffer,
                .waitSemaphoreCount = 1,
                .pWaitSemaphores = &r->command_buffer_semaphore,
                .pWaitDstStageMask = &wait_stage,
            }
        };
        nv2a_profile_inc_counter(NV2A_PROF_QUEUE_SUBMIT);
        vkResetFences(r->device, 1, &r->command_buffer_fence);
        xemu_vk_queue_lock();
        VK_CHECK(vkQueueSubmit(r->queue, ARRAY_SIZE(submit_infos), submit_infos,
                               r->command_buffer_fence));
        xemu_vk_queue_unlock();
        r->submit_count += 1;

        bool check_budget = false;

        // Periodically check memory budget
        const int max_num_submits_before_budget_update = 5;
        if (finish_reason == VK_FINISH_REASON_FLIP_STALL ||
            (r->submit_count - r->allocator_last_submit_index) >
                max_num_submits_before_budget_update) {

            // VMA queries budget via vmaSetCurrentFrameIndex
            vmaSetCurrentFrameIndex(r->allocator, r->submit_count);
            r->allocator_last_submit_index = r->submit_count;
            check_budget = true;
        }

        r->in_command_buffer = false;
        submitted = true;

        if (defer_wait) {
            /*
             * The display pass may be submitted on the same queue immediately
             * after a PRESENTING submit, and a frame-end FLIP_STALL or report
             * request must not stall the guest/PFIFO thread. Defer the host
             * wait and resource reuse to the next command-buffer use.
             */
            r->command_buffer_fence_pending = true;
            r->command_buffer_budget_pending = check_budget;
        } else {
            VK_CHECK(vkWaitForFences(r->device, 1, &r->command_buffer_fence,
                                     VK_TRUE, UINT64_MAX));
            r->descriptor_set_index = 0;
            drain_retired_pipelines(r);

            if (check_budget) {
                pgraph_vk_check_memory_budget(pg);
            }
        }
    }

    if (!r->command_buffer_fence_pending && (submitted || !deferred_cleanup)) {
        NV2AState *d = container_of(pg, NV2AState, pgraph);
        pgraph_vk_process_pending_reports_internal(d);
        pgraph_vk_compute_finish_complete(r);
    }
}

void pgraph_vk_begin_command_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    assert(!r->in_command_buffer);

    pgraph_vk_wait_command_buffer(pg);

    VkCommandBufferBeginInfo command_buffer_begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VK_CHECK(vkBeginCommandBuffer(r->command_buffer,
                                  &command_buffer_begin_info));
    vkCmdResetQueryPool(r->command_buffer, r->query_pool, 0,
                        r->max_queries_in_flight);
    r->command_buffer_start_time = pg->draw_time;
    r->framebuffer_use_generation++;
    r->in_command_buffer = true;
    pgraph_vk_invalidate_draw_dynamic_state(r);
}

// FIXME: Refactor below

void pgraph_vk_ensure_command_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (!r->in_command_buffer) {
        pgraph_vk_begin_command_buffer(pg);
    }
}

void pgraph_vk_ensure_not_in_render_pass(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    end_render_pass(r);
}

VkCommandBuffer pgraph_vk_begin_nondraw_commands(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    pgraph_vk_ensure_command_buffer(pg);
    pgraph_vk_ensure_not_in_render_pass(pg);
    pgraph_vk_invalidate_draw_dynamic_state(r);
    return r->command_buffer;
}

void pgraph_vk_end_nondraw_commands(PGRAPHState *pg, VkCommandBuffer cmd)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    assert(cmd == r->command_buffer);
}

// FIXME: Add more metrics for determining command buffer 'fullness' and
// conservatively flush. Unfortunately there doesn't appear to be a good
// way to determine what the actual maximum capacity of a command buffer
// is, but we are obviously not supposed to endlessly append to one command
// buffer. For other reasons though (like descriptor set amount, surface
// changes, etc) we do flush often.

static void begin_pre_draw(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    /*
     * A deferred PRESENTING submit owns the framebuffers and descriptor sets
     * until its fence signals. Reap it before this draw decides whether it
     * needs a new framebuffer.
     */
    pgraph_vk_wait_command_buffer(pg);

    assert(r->color_binding || r->zeta_binding);
    assert(!r->color_binding || r->color_binding->initialized);
    assert(!r->zeta_binding || r->zeta_binding->initialized);

    if (pg->clearing) {
        create_clear_pipeline(pg);
    } else {
        create_pipeline(pg);
    }

    bool render_pass_dirty = r->pipeline_binding->render_pass != r->render_pass;

    if (r->framebuffer_dirty || render_pass_dirty) {
        pgraph_vk_ensure_not_in_render_pass(pg);
    }
    if (render_pass_dirty) {
        r->render_pass = r->pipeline_binding->render_pass;
    }
    if (r->framebuffer_dirty || render_pass_dirty ||
        !r->current_framebuffer) {
        create_frame_buffer(pg);
        r->framebuffer_dirty = false;
    }
    if (!pg->clearing) {
        pgraph_vk_update_descriptor_sets(pg);
    }

    pgraph_vk_ensure_command_buffer(pg);
}

static float clamp_line_width_to_device_limits(PGRAPHState *pg, float width)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    float min_width = r->device_props.limits.lineWidthRange[0];
    float max_width = r->device_props.limits.lineWidthRange[1];
    float granularity = r->device_props.limits.lineWidthGranularity;

    if (granularity != 0.0f) {
        float steps = roundf((width - min_width) / granularity);
        width = min_width + steps * granularity;
    }
    return fminf(fmaxf(min_width, width), max_width);
}

static void apply_draw_dynamic_state(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDrawDynamicState *ds = &r->draw_dynamic_state;
    VkCommandBuffer cmd = r->command_buffer;

    if (r->extended_dynamic_state) {
        uint32_t setup_raster = pgraph_reg_r(pg, NV_PGRAPH_SETUPRASTER);
        uint32_t control_0 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0);
        uint32_t control_1 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1);
        uint32_t control_2 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_2);

        VkCullModeFlags cull_mode = VK_CULL_MODE_NONE;
        if (setup_raster & NV_PGRAPH_SETUPRASTER_CULLENABLE) {
            uint32_t cull_face = GET_MASK(
                setup_raster, NV_PGRAPH_SETUPRASTER_CULLCTRL);
            assert(cull_face < ARRAY_SIZE(pgraph_cull_face_vk_map));
            cull_mode = pgraph_cull_face_vk_map[cull_face];
        }
        VkFrontFace front_face =
            (setup_raster & NV_PGRAPH_SETUPRASTER_FRONTFACE) ?
                VK_FRONT_FACE_COUNTER_CLOCKWISE :
                VK_FRONT_FACE_CLOCKWISE;

        VkBool32 depth_test =
            !!(control_0 & NV_PGRAPH_CONTROL_0_ZENABLE);
        VkBool32 depth_write =
            !!(control_0 & NV_PGRAPH_CONTROL_0_ZWRITEENABLE);
        VkCompareOp depth_compare_op = VK_COMPARE_OP_ALWAYS;
        if (depth_test) {
            uint32_t depth_func =
                GET_MASK(control_0, NV_PGRAPH_CONTROL_0_ZFUNC);
            assert(depth_func < ARRAY_SIZE(pgraph_depth_func_vk_map));
            depth_compare_op = pgraph_depth_func_vk_map[depth_func];
        }

        VkBool32 stencil_test =
            !!(control_1 & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE);
        VkStencilOp fail_op = VK_STENCIL_OP_KEEP;
        VkStencilOp pass_op = VK_STENCIL_OP_KEEP;
        VkStencilOp depth_fail_op = VK_STENCIL_OP_KEEP;
        VkCompareOp stencil_compare_op = VK_COMPARE_OP_ALWAYS;
        uint32_t mask_read = 0xFF;
        uint32_t mask_write = 0xFF;
        uint32_t stencil_ref = 0;
        if (stencil_test) {
            uint32_t stencil_func =
                GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_FUNC);
            stencil_ref =
                GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_REF);
            mask_read = GET_MASK(
                control_1, NV_PGRAPH_CONTROL_1_STENCIL_MASK_READ);
            mask_write = GET_MASK(
                control_1, NV_PGRAPH_CONTROL_1_STENCIL_MASK_WRITE);
            uint32_t op_fail = GET_MASK(
                control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_FAIL);
            uint32_t op_zfail = GET_MASK(
                control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZFAIL);
            uint32_t op_zpass = GET_MASK(
                control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZPASS);
            assert(stencil_func < ARRAY_SIZE(pgraph_stencil_func_vk_map));
            assert(op_fail < ARRAY_SIZE(pgraph_stencil_op_vk_map));
            assert(op_zfail < ARRAY_SIZE(pgraph_stencil_op_vk_map));
            assert(op_zpass < ARRAY_SIZE(pgraph_stencil_op_vk_map));
            fail_op = pgraph_stencil_op_vk_map[op_fail];
            pass_op = pgraph_stencil_op_vk_map[op_zpass];
            depth_fail_op = pgraph_stencil_op_vk_map[op_zfail];
            stencil_compare_op = pgraph_stencil_func_vk_map[stencil_func];
        }

        if (!ds->eds_valid || ds->cull_mode != cull_mode ||
            ds->front_face != front_face ||
            ds->depth_test_enable != depth_test ||
            ds->depth_write_enable != depth_write ||
            ds->depth_compare_op != depth_compare_op ||
            ds->stencil_test_enable != stencil_test ||
            ds->stencil_fail_op != fail_op ||
            ds->stencil_pass_op != pass_op ||
            ds->stencil_depth_fail_op != depth_fail_op ||
            ds->stencil_compare_op != stencil_compare_op ||
            ds->stencil_compare_mask != mask_read ||
            ds->stencil_write_mask != mask_write ||
            ds->stencil_reference != stencil_ref) {
            vkCmdSetCullMode(cmd, cull_mode);
            vkCmdSetFrontFace(cmd, front_face);
            vkCmdSetDepthTestEnable(cmd, depth_test);
            vkCmdSetDepthWriteEnable(cmd, depth_write);
            vkCmdSetDepthCompareOp(cmd, depth_compare_op);
            vkCmdSetStencilTestEnable(cmd, stencil_test);
            vkCmdSetStencilOp(cmd, VK_STENCIL_FACE_FRONT_AND_BACK, fail_op,
                              pass_op, depth_fail_op, stencil_compare_op);
            vkCmdSetStencilCompareMask(cmd, VK_STENCIL_FACE_FRONT_AND_BACK,
                                       mask_read);
            vkCmdSetStencilWriteMask(cmd, VK_STENCIL_FACE_FRONT_AND_BACK,
                                     mask_write);
            vkCmdSetStencilReference(cmd, VK_STENCIL_FACE_FRONT_AND_BACK,
                                     stencil_ref);
            ds->cull_mode = cull_mode;
            ds->front_face = front_face;
            ds->depth_test_enable = depth_test;
            ds->depth_write_enable = depth_write;
            ds->depth_compare_op = depth_compare_op;
            ds->stencil_test_enable = stencil_test;
            ds->stencil_fail_op = fail_op;
            ds->stencil_pass_op = pass_op;
            ds->stencil_depth_fail_op = depth_fail_op;
            ds->stencil_compare_op = stencil_compare_op;
            ds->stencil_compare_mask = mask_read;
            ds->stencil_write_mask = mask_write;
            ds->stencil_reference = stencil_ref;
            ds->eds_valid = true;
        }
    }

    float blend_constants[4];
    pgraph_argb_pack32_to_rgba_float(
        pgraph_reg_r(pg, NV_PGRAPH_BLENDCOLOR), blend_constants);
    if (!ds->blend_valid ||
        memcmp(ds->blend_constants, blend_constants,
               sizeof(blend_constants)) != 0) {
        vkCmdSetBlendConstants(cmd, blend_constants);
        memcpy(ds->blend_constants, blend_constants,
               sizeof(blend_constants));
        ds->blend_valid = true;
    }

    bool uses_interpreter =
        r->pipeline_binding && r->pipeline_binding->uses_interpreter_shader;
    if (r->vertex_input_dynamic_state &&
        (!ds->vertex_input_valid ||
         ds->vertex_input_generation != r->vertex_input_generation ||
         ds->vertex_input_uses_interpreter != uses_interpreter)) {
        VkVertexInputBindingDescription2EXT bindings[NV2A_VERTEXSHADER_ATTRIBUTES];
        VkVertexInputAttributeDescription2EXT attributes[NV2A_VERTEXSHADER_ATTRIBUTES];
        uint32_t nb = MIN((uint32_t)r->num_active_vertex_binding_descriptions,
                          (uint32_t)NV2A_VERTEXSHADER_ATTRIBUTES);
        uint32_t na = MIN((uint32_t)r->num_active_vertex_attribute_descriptions,
                          (uint32_t)NV2A_VERTEXSHADER_ATTRIBUTES);
        for (uint32_t i = 0; i < nb; i++) {
            const VkVertexInputBindingDescription *src =
                &r->vertex_binding_descriptions[i];
            bindings[i] = (VkVertexInputBindingDescription2EXT){
                .sType = VK_STRUCTURE_TYPE_VERTEX_INPUT_BINDING_DESCRIPTION_2_EXT,
                .binding = src->binding,
                .stride = src->stride,
                .inputRate = src->inputRate,
                .divisor = 1,
            };
        }
        for (uint32_t i = 0; i < na; i++) {
            const VkVertexInputAttributeDescription *src =
                &r->vertex_attribute_descriptions[i];
            attributes[i] = (VkVertexInputAttributeDescription2EXT){
                .sType = VK_STRUCTURE_TYPE_VERTEX_INPUT_ATTRIBUTE_DESCRIPTION_2_EXT,
                .location = src->location,
                .binding = src->binding,
                .format = src->format,
                .offset = src->offset,
            };
        }
        uint32_t out_nb = nb;
        uint32_t out_na = na;
        if (uses_interpreter && na < NV2A_VERTEXSHADER_ATTRIBUTES &&
            nb < NV2A_VERTEXSHADER_ATTRIBUTES) {
            bool have_location[NV2A_VERTEXSHADER_ATTRIBUTES] = { false };
            for (uint32_t i = 0; i < na; i++) {
                uint32_t loc = attributes[i].location;
                if (loc < NV2A_VERTEXSHADER_ATTRIBUTES) {
                    have_location[loc] = true;
                }
            }
            uint32_t dummy_binding = nb;
            bindings[out_nb++] = (VkVertexInputBindingDescription2EXT){
                .sType = VK_STRUCTURE_TYPE_VERTEX_INPUT_BINDING_DESCRIPTION_2_EXT,
                .binding = dummy_binding,
                .stride = 0,
                .inputRate = VK_VERTEX_INPUT_RATE_VERTEX,
                .divisor = 1,
            };
            for (uint32_t loc = 0; loc < NV2A_VERTEXSHADER_ATTRIBUTES; loc++) {
                if (!have_location[loc]) {
                    attributes[out_na++] =
                        (VkVertexInputAttributeDescription2EXT){
                            .sType = VK_STRUCTURE_TYPE_VERTEX_INPUT_ATTRIBUTE_DESCRIPTION_2_EXT,
                            .location = loc,
                            .binding = dummy_binding,
                            .format = VK_FORMAT_R32G32B32A32_SFLOAT,
                            .offset = 0,
                        };
                }
            }
        }
        if (!ds->vertex_input_valid || ds->num_bindings != out_nb ||
            ds->num_attributes != out_na ||
            memcmp(ds->bindings, bindings,
                   out_nb * sizeof(bindings[0])) != 0 ||
            memcmp(ds->attributes, attributes,
                   out_na * sizeof(attributes[0])) != 0) {
            vkCmdSetVertexInputEXT(cmd, out_nb, bindings, out_na,
                                   attributes);
            memcpy(ds->bindings, bindings, out_nb * sizeof(bindings[0]));
            memcpy(ds->attributes, attributes,
                   out_na * sizeof(attributes[0]));
            ds->num_bindings = out_nb;
            ds->num_attributes = out_na;
        }
        ds->vertex_input_generation = r->vertex_input_generation;
        ds->vertex_input_uses_interpreter = uses_interpreter;
        ds->vertex_input_valid = true;
    }
}

static void begin_draw(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->in_command_buffer);

    if (pg->clearing) {
        end_render_pass(r);
    }

    bool must_bind_pipeline = r->pipeline_binding_changed;

    if (!r->in_render_pass) {
        begin_render_pass(pg);
        must_bind_pipeline = true;
    }

    // Visibility testing
    bool query_needed = !pg->clearing && pg->zpass_pixel_count_enable;
    if (r->query_in_flight && (!query_needed || r->new_query_needed)) {
        end_query(r);
    }
    if (query_needed && !r->query_in_flight) {
        begin_query(r);
    }

    if (must_bind_pipeline) {
        nv2a_profile_inc_counter(NV2A_PROF_PIPELINE_BIND);
        vkCmdBindPipeline(r->command_buffer, VK_PIPELINE_BIND_POINT_GRAPHICS,
                          r->pipeline_binding->pipeline);
        r->pipeline_binding->draw_time = pg->draw_time;

        unsigned int vp_width = pg->surface_binding_dim.width,
                     vp_height = pg->surface_binding_dim.height;
        pgraph_apply_scaling_factor(pg, &vp_width, &vp_height);

        VkViewport viewport = {
            .width = vp_width,
            .height = vp_height,
            .minDepth = 0.0,
            .maxDepth = 1.0,
        };
        vkCmdSetViewport(r->command_buffer, 0, 1, &viewport);

        /* Surface clip */
        /* FIXME: Consider moving to PSH w/ window clip */
        unsigned int xmin = pg->surface_shape.clip_x,
                     ymin = pg->surface_shape.clip_y;

        unsigned int scissor_width = pg->surface_shape.clip_width,
                     scissor_height = pg->surface_shape.clip_height;

        pgraph_apply_anti_aliasing_factor(pg, &xmin, &ymin);
        pgraph_apply_anti_aliasing_factor(pg, &scissor_width, &scissor_height);

        pgraph_apply_scaling_factor(pg, &xmin, &ymin);
        pgraph_apply_scaling_factor(pg, &scissor_width, &scissor_height);

        VkRect2D scissor = {
            .offset.x = xmin,
            .offset.y = ymin,
            .extent.width = scissor_width,
            .extent.height = scissor_height,
        };
        vkCmdSetScissor(r->command_buffer, 0, 1, &scissor);

        if (r->pipeline_binding->has_dynamic_line_width) {
            float line_width =
                clamp_line_width_to_device_limits(pg, pg->surface_scale_factor);
            vkCmdSetLineWidth(r->command_buffer, line_width);
        }
    }

    if (!pg->clearing) {
        apply_draw_dynamic_state(pg);
        bind_descriptor_sets(pg);
        push_vertex_attr_values(pg);
    }

    r->in_draw = true;
}

static void end_draw(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->in_command_buffer);
    assert(r->in_render_pass);

    if (pg->clearing) {
        end_render_pass(r);
    }

    r->in_draw = false;
}

void pgraph_vk_draw_end(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    uint32_t control_0 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0);
    bool mask_alpha = control_0 & NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
    bool mask_red = control_0 & NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE;
    bool mask_green = control_0 & NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;
    bool mask_blue = control_0 & NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE;
    bool color_write = mask_alpha || mask_red || mask_green || mask_blue;
    bool depth_test = control_0 & NV_PGRAPH_CONTROL_0_ZENABLE;
    bool stencil_test =
        pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1) & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE;
    bool is_nop_draw = !(color_write || depth_test || stencil_test);

    if (is_nop_draw) {
        // FIXME: Check PGRAPH register 0x880.
        // HW uses bit 11 in 0x880 to enable or disable a color/zeta limit
        // check that will raise an exception in the case that a draw should
        // modify the color and/or zeta buffer but the target(s) are masked
        // off. This check only seems to trigger during the fragment
        // processing, it is legal to attempt a draw that is entirely
        // clipped regardless of 0x880. See xemu#635 for context.
        NV2A_VK_DPRINTF("nop draw!\n");
        return;
    }

    pgraph_vk_flush_draw(d);
    pgraph_vsh_carryover_update(pg);

    pg->draw_time++;
    if (r->color_binding && pgraph_color_write_enabled(pg)) {
        r->color_binding->draw_time = pg->draw_time;
    }
    if (r->zeta_binding && pgraph_zeta_write_enabled(pg)) {
        r->zeta_binding->draw_time = pg->draw_time;
    }

    pgraph_vk_set_surface_dirty(pg, color_write, depth_test || stencil_test);
}

static int compare_memory_sync_requirement_by_addr(const void *p1,
                                                   const void *p2)
{
    const MemorySyncRequirement *l = p1, *r = p2;
    if (l->addr < r->addr)
        return -1;
    if (l->addr > r->addr)
        return 1;
    return 0;
}

static void sync_vertex_ram_buffer(PGRAPHState *pg)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (r->num_vertex_ram_buffer_syncs == 0) {
        return;
    }

    // Align sync requirements to page boundaries
    NV2A_VK_DGROUP_BEGIN("Sync vertex RAM buffer");

    bool vertex_ram_was_ready = r->vertex_ram_ready;
    pgraph_vk_ensure_vertex_ram_buffer(pg);

    for (int i = 0; i < r->num_vertex_ram_buffer_syncs; i++) {
        NV2A_VK_DPRINTF("Need to sync vertex memory @%" HWADDR_PRIx
                        ", %" HWADDR_PRIx " bytes",
                        r->vertex_ram_buffer_syncs[i].addr,
                        r->vertex_ram_buffer_syncs[i].size);

        hwaddr start_addr =
            r->vertex_ram_buffer_syncs[i].addr & TARGET_PAGE_MASK;
        hwaddr end_addr = r->vertex_ram_buffer_syncs[i].addr +
                          r->vertex_ram_buffer_syncs[i].size;
        end_addr = ROUND_UP(end_addr, TARGET_PAGE_SIZE);

        NV2A_VK_DPRINTF("- %d: %08" HWADDR_PRIx " %zd bytes"
                          " -> %08" HWADDR_PRIx " %zd bytes", i,
                        r->vertex_ram_buffer_syncs[i].addr,
                        r->vertex_ram_buffer_syncs[i].size, start_addr,
                        end_addr - start_addr);

        r->vertex_ram_buffer_syncs[i].addr = start_addr;
        r->vertex_ram_buffer_syncs[i].size = end_addr - start_addr;
    }

    // Sort the requirements in increasing order of addresses
    qsort(r->vertex_ram_buffer_syncs, r->num_vertex_ram_buffer_syncs,
          sizeof(MemorySyncRequirement),
          compare_memory_sync_requirement_by_addr);

    // Merge overlapping/adjacent requests to minimize number of tests
    MemorySyncRequirement merged[16];
    int num_syncs = 1;

    merged[0] = r->vertex_ram_buffer_syncs[0];

    for (int i = 1; i < r->num_vertex_ram_buffer_syncs; i++) {
        MemorySyncRequirement *p = &merged[num_syncs - 1];
        MemorySyncRequirement *t = &r->vertex_ram_buffer_syncs[i];

        if (t->addr <= (p->addr + p->size)) {
            // Merge with previous
            hwaddr p_end_addr = p->addr + p->size;
            hwaddr t_end_addr = t->addr + t->size;
            hwaddr new_end_addr = MAX(p_end_addr, t_end_addr);
            p->size = new_end_addr - p->addr;
        } else {
            merged[num_syncs++] = *t;
        }
    }

    if (num_syncs < r->num_vertex_ram_buffer_syncs) {
        NV2A_VK_DPRINTF("Reduced to %d sync checks", num_syncs);
    }

    for (int i = 0; i < num_syncs; i++) {
        hwaddr addr = merged[i].addr;
        VkDeviceSize size = merged[i].size;

        NV2A_VK_DPRINTF("- %d: %08"HWADDR_PRIx" %zd bytes", i, addr, size);

        if (memory_region_test_and_clear_dirty(d->vram, addr, size,
                                               DIRTY_MEMORY_NV2A)) {
            NV2A_VK_DPRINTF("Memory dirty. Synchronizing...");
            if (vertex_ram_was_ready) {
                pgraph_vk_update_vertex_ram_buffer(pg, addr,
                                                   d->vram_ptr + addr, size);
            }
        }
    }

    r->num_vertex_ram_buffer_syncs = 0;

    NV2A_VK_DGROUP_END();
}

void pgraph_vk_clear_surface(NV2AState *d, uint32_t parameter)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    nv2a_profile_inc_counter(NV2A_PROF_CLEAR);

    bool write_color = (parameter & NV097_CLEAR_SURFACE_COLOR);
    bool write_zeta =
        (parameter & (NV097_CLEAR_SURFACE_Z | NV097_CLEAR_SURFACE_STENCIL));

    pg->clearing = true;

    // FIXME: If doing a full surface clear, mark the surface for full clear
    // and we can just do the clear as part of the surface load.
    pgraph_vk_surface_update(d, true, write_color, write_zeta);

    SurfaceBinding *binding = r->color_binding ?: r->zeta_binding;
    if (!binding) {
        /* Nothing bound to clear */
        pg->clearing = false;
        return;
    }

    r->clear_parameter = parameter;

    uint32_t clearrectx = pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTX);
    uint32_t clearrecty = pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTY);

    unsigned int xmin = GET_MASK(clearrectx, NV_PGRAPH_CLEARRECTX_XMIN);
    unsigned int xmax = GET_MASK(clearrectx, NV_PGRAPH_CLEARRECTX_XMAX);
    unsigned int ymin = GET_MASK(clearrecty, NV_PGRAPH_CLEARRECTY_YMIN);
    unsigned int ymax = GET_MASK(clearrecty, NV_PGRAPH_CLEARRECTY_YMAX);

    NV2A_VK_DGROUP_BEGIN("CLEAR min=(%d,%d) max=(%d,%d)%s%s", xmin, ymin, xmax,
                         ymax, write_color ? " color" : "",
                         write_zeta ? " zeta" : "");

    begin_pre_draw(pg);
    pgraph_vk_begin_debug_marker(r, r->command_buffer,
        RGBA_BLUE, "Clear %08" HWADDR_PRIx,
        binding->vram_addr);
    begin_draw(pg);

    // FIXME: What does hardware do when min >= max?
    // FIXME: What does hardware do when min >= surface size?
    xmin = MIN(xmin, binding->width - 1);
    ymin = MIN(ymin, binding->height - 1);
    xmax = MAX(xmin, MIN(xmax, binding->width - 1));
    ymax = MAX(ymin, MIN(ymax, binding->height - 1));

    unsigned int scissor_width = MAX(0, xmax - xmin + 1);
    unsigned int scissor_height = MAX(0, ymax - ymin + 1);

    pgraph_apply_anti_aliasing_factor(pg, &xmin, &ymin);
    pgraph_apply_anti_aliasing_factor(pg, &scissor_width, &scissor_height);

    pgraph_apply_scaling_factor(pg, &xmin, &ymin);
    pgraph_apply_scaling_factor(pg, &scissor_width, &scissor_height);

    VkClearRect clear_rect = {
        .rect = {
            .offset = { .x = xmin, .y = ymin },
            .extent = { .width = scissor_width, .height = scissor_height },
        },
        .baseArrayLayer = 0,
        .layerCount = 1,
    };

    int num_attachments = 0;
    VkClearAttachment attachments[2];

    if (write_color && r->color_binding) {
        const bool clear_all_color_channels =
            (parameter & NV097_CLEAR_SURFACE_COLOR) ==
            (NV097_CLEAR_SURFACE_R | NV097_CLEAR_SURFACE_G |
             NV097_CLEAR_SURFACE_B | NV097_CLEAR_SURFACE_A);

        if (clear_all_color_channels) {
            attachments[num_attachments] = (VkClearAttachment){
                .aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
                .colorAttachment = 0,
            };
            pgraph_get_clear_color(
                pg, attachments[num_attachments].clearValue.color.float32);
            num_attachments++;
        } else {
            float blend_constants[4];
            pgraph_get_clear_color(pg, blend_constants);
            vkCmdSetScissor(r->command_buffer, 0, 1, &clear_rect.rect);
            vkCmdSetBlendConstants(r->command_buffer, blend_constants);
            vkCmdDraw(r->command_buffer, 3, 1, 0, 0);
        }
    }

    if (write_zeta && r->zeta_binding) {
        int stencil_value = 0;
        float depth_value = 1.0;
        pgraph_get_clear_depth_stencil_value(pg, &depth_value, &stencil_value);

        VkImageAspectFlags aspect = 0;
        if (parameter & NV097_CLEAR_SURFACE_Z) {
            aspect |= VK_IMAGE_ASPECT_DEPTH_BIT;
        }
        if ((parameter & NV097_CLEAR_SURFACE_STENCIL) &&
            (r->zeta_binding->host_fmt.aspect & VK_IMAGE_ASPECT_STENCIL_BIT)) {
            aspect |= VK_IMAGE_ASPECT_STENCIL_BIT;
        }

        attachments[num_attachments++] = (VkClearAttachment){
            .aspectMask = aspect,
            .clearValue.depthStencil.depth = depth_value,
            .clearValue.depthStencil.stencil = stencil_value,
        };
    }

    if (num_attachments) {
        vkCmdClearAttachments(r->command_buffer, num_attachments, attachments,
                              1, &clear_rect);
    }
    end_draw(pg);
    pgraph_vk_end_debug_marker(r, r->command_buffer);

    pgraph_vk_invalidate_draw_dynamic_state(r);
    pg->clearing = false;

    pgraph_vk_set_surface_dirty(pg, write_color, write_zeta);

    NV2A_VK_DGROUP_END();
}

#if 0
static void pgraph_vk_debug_attrs(NV2AState *d)
{
    for (int vertex_idx = 0; vertex_idx < pg->draw_arrays_count[i]; vertex_idx++) {
        NV2A_VK_DGROUP_BEGIN("Vertex %d+%d", pg->draw_arrays_start[i], vertex_idx);
        for (int attr_idx = 0; attr_idx < NV2A_VERTEXSHADER_ATTRIBUTES; attr_idx++) {
            VertexAttribute *attr = &pg->vertex_attributes[attr_idx];
            if (attr->count) {
                char *p = (char *)d->vram_ptr + r->attribute_offsets[attr_idx] + (pg->draw_arrays_start[i] + vertex_idx) * attr->stride;
                NV2A_VK_DGROUP_BEGIN("Attribute %d data at %tx", attr_idx, (ptrdiff_t)(p - (char*)d->vram_ptr));
                for (int count_idx = 0; count_idx < attr->count; count_idx++) {
                    switch (attr->format) {
                    case NV097_SET_VERTEX_DATA_ARRAY_FORMAT_TYPE_F:
                        NV2A_VK_DPRINTF("[%d] %f", count_idx, *(float*)p);
                        p += sizeof(float);
                        break;
                    default:
                        assert(0);
                        break;
                    }
                }
                NV2A_VK_DGROUP_END();
            }
        }
        NV2A_VK_DGROUP_END();
    }
}
#endif

static void bind_vertex_buffer(PGRAPHState *pg, uint16_t inline_map,
                               VkDeviceSize offset)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkBuffer buffers[NV2A_VERTEXSHADER_ATTRIBUTES];
    VkDeviceSize offsets[NV2A_VERTEXSHADER_ATTRIBUTES];
    uint32_t count = r->num_active_vertex_binding_descriptions;

    bool needs_vertex_ram = false;
    for (uint32_t i = 0; i < count; i++) {
        int attr_idx = r->vertex_attribute_descriptions[i].location;
        if (!(inline_map & (1 << attr_idx))) {
            needs_vertex_ram = true;
            break;
        }
    }
    if (r->pipeline_binding && r->pipeline_binding->uses_interpreter_shader &&
        count < NV2A_VERTEXSHADER_ATTRIBUTES &&
        r->num_active_vertex_attribute_descriptions <
            NV2A_VERTEXSHADER_ATTRIBUTES) {
        needs_vertex_ram = true;
    }
    if (needs_vertex_ram) {
        pgraph_vk_ensure_vertex_ram_buffer(pg);
    }

    for (uint32_t i = 0; i < count; i++) {
        int attr_idx = r->vertex_attribute_descriptions[i].location;
        int buffer_idx = (inline_map & (1 << attr_idx)) ? BUFFER_VERTEX_INLINE :
                                                          BUFFER_VERTEX_RAM;
        buffers[i] = r->storage_buffers[buffer_idx].buffer;
        offsets[i] = offset + r->vertex_attribute_offsets[attr_idx];
    }

    if (r->pipeline_binding && r->pipeline_binding->uses_interpreter_shader &&
        count < NV2A_VERTEXSHADER_ATTRIBUTES &&
        r->num_active_vertex_attribute_descriptions <
            NV2A_VERTEXSHADER_ATTRIBUTES) {
        buffers[count] = r->storage_buffers[BUFFER_VERTEX_RAM].buffer;
        offsets[count] = 0;
        count++;
    }

    if (count == 0) {
        return;
    }

    vkCmdBindVertexBuffers(r->command_buffer, 0, count, buffers, offsets);
}

static void bind_inline_vertex_buffer(PGRAPHState *pg, VkDeviceSize offset)
{
    bind_vertex_buffer(pg, 0xffff, offset);
}

void pgraph_vk_set_surface_dirty(PGRAPHState *pg, bool color, bool zeta)
{
    NV2A_DPRINTF("pgraph_set_surface_dirty(%d, %d) -- %d %d\n", color, zeta,
                 pgraph_color_write_enabled(pg), pgraph_zeta_write_enabled(pg));

    PGRAPHVkState *r = pg->vk_renderer_state;

    /* FIXME: Does this apply to CLEARs too? */
    color = color && pgraph_color_write_enabled(pg);
    zeta = zeta && pgraph_zeta_write_enabled(pg);
    pg->surface_color.draw_dirty |= color;
    pg->surface_zeta.draw_dirty |= zeta;

    if (r->color_binding) {
        r->color_binding->draw_dirty |= color;
        r->color_binding->frame_time = pg->frame_time;
        r->color_binding->cleared = false;
    }

    if (r->zeta_binding) {
        r->zeta_binding->draw_dirty |= zeta;
        r->zeta_binding->frame_time = pg->frame_time;
        r->zeta_binding->cleared = false;
    }
}

static bool ensure_buffer_space(PGRAPHState *pg, int index, VkDeviceSize size)
{
    if (!pgraph_vk_buffer_has_space_for(pg, index, size, 1)) {
        pgraph_vk_ensure_staging_space(pg, index, size, 1);
        return true;
    }

    return false;
}

static uint32_t *reserve_index_staging(PGRAPHState *pg, size_t size,
                                       VkDeviceSize *offset)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *buffer = &r->storage_buffers[BUFFER_INDEX_STAGING];

    nv2a_profile_inc_counter(NV2A_PROF_GEOM_BUFFER_UPDATE_2);
    assert(buffer->mapped);
    assert(buffer->buffer_offset + size <= buffer->buffer_size);
    assert((buffer->buffer_offset & (sizeof(uint32_t) - 1)) == 0);
    assert((size & (sizeof(uint32_t) - 1)) == 0);

    *offset = buffer->buffer_offset;
    buffer->buffer_offset += size;
    return (uint32_t *)(buffer->mapped + *offset);
}

static void get_size_and_count_for_format(VkFormat fmt, size_t *size, size_t *count)
{
    static const struct {
        size_t size;
        size_t count;
    } table[] = {
        [VK_FORMAT_R8_UNORM] =              { 1, 1 },
        [VK_FORMAT_R8G8_UNORM] =            { 1, 2 },
        [VK_FORMAT_R8G8B8_UNORM] =          { 1, 3 },
        [VK_FORMAT_R8G8B8A8_UNORM] =        { 1, 4 },
        [VK_FORMAT_R16_SNORM] =             { 2, 1 },
        [VK_FORMAT_R16G16_SNORM] =          { 2, 2 },
        [VK_FORMAT_R16G16B16_SNORM] =       { 2, 3 },
        [VK_FORMAT_R16G16B16A16_SNORM] =    { 2, 4 },
        [VK_FORMAT_R16_SSCALED] =           { 2, 1 },
        [VK_FORMAT_R16G16_SSCALED] =        { 2, 2 },
        [VK_FORMAT_R16G16B16_SSCALED] =     { 2, 3 },
        [VK_FORMAT_R16G16B16A16_SSCALED] =  { 2, 4 },
        [VK_FORMAT_R32_SFLOAT] =            { 4, 1 },
        [VK_FORMAT_R32G32_SFLOAT] =         { 4, 2 },
        [VK_FORMAT_R32G32B32_SFLOAT] =      { 4, 3 },
        [VK_FORMAT_R32G32B32A32_SFLOAT] =   { 4, 4 },
        [VK_FORMAT_R32_SINT] =              { 4, 1 },
    };

    assert(fmt < ARRAY_SIZE(table));
    assert(table[fmt].size);

    *size = table[fmt].size;
    *count = table[fmt].count;
}

typedef struct VertexBufferRemap {
    uint16_t attributes;
    size_t buffer_space_required;
    struct {
        VkDeviceAddress offset;
        VkDeviceSize old_stride;
        VkDeviceSize new_stride;
    } map[NV2A_VERTEXSHADER_ATTRIBUTES];
} VertexBufferRemap;

static VertexBufferRemap remap_unaligned_attributes(PGRAPHState *pg,
                                                    uint32_t num_vertices)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VertexBufferRemap remap = {0};

    VkDeviceAddress output_offset = 0;

    for (int attr_id = 0; attr_id < NV2A_VERTEXSHADER_ATTRIBUTES; attr_id++) {
        int desc_loc = r->vertex_attribute_to_description_location[attr_id];
        if (desc_loc < 0) {
            continue;
        }

        VkVertexInputBindingDescription *desc =
            &r->vertex_binding_descriptions[desc_loc];
        VkVertexInputAttributeDescription *attr =
            &r->vertex_attribute_descriptions[desc_loc];

        size_t element_size, element_count;
        get_size_and_count_for_format(attr->format, &element_size, &element_count);

        bool offset_valid =
            (r->vertex_attribute_offsets[attr_id] % element_size == 0);
        bool stride_valid = (desc->stride % element_size == 0);

        if (offset_valid && stride_valid) {
            continue;
        }

        remap.attributes |= 1 << attr_id;
        remap.map[attr_id].offset = ROUND_UP(output_offset, element_size);
        remap.map[attr_id].old_stride = desc->stride;
        remap.map[attr_id].new_stride = element_size * element_count;

        // fprintf(stderr,
        //         "attr %02d remapped: "
        //         "%08" HWADDR_PRIx "->%08" HWADDR_PRIx " "
        //         "stride=%d->%zd\n",
        //         attr_id, r->vertex_attribute_offsets[attr_id],
        //         remap.map[attr_id].offset,
        //         remap.map[attr_id].old_stride,
        //         remap.map[attr_id].new_stride);

        output_offset =
            remap.map[attr_id].offset + remap.map[attr_id].new_stride * num_vertices;
        if (desc->stride != remap.map[attr_id].new_stride) {
            desc->stride = remap.map[attr_id].new_stride;
            r->vertex_input_generation++;
        }
    }

    remap.buffer_space_required = output_offset;

    // reserve space
    if (remap.attributes) {
        StorageBuffer *buffer = &r->storage_buffers[BUFFER_VERTEX_INLINE_STAGING];
        VkDeviceSize starting_offset = ROUND_UP(buffer->buffer_offset, 16);
        size_t total_space_required =
            (starting_offset - buffer->buffer_offset) + remap.buffer_space_required;
        ensure_buffer_space(pg, BUFFER_VERTEX_INLINE_STAGING, total_space_required);
        buffer->buffer_offset = ROUND_UP(buffer->buffer_offset, 16);
    }

    return remap;
}

static void copy_remapped_attributes_to_inline_buffer(PGRAPHState *pg,
                                                      VertexBufferRemap remap,
                                                      uint32_t start_vertex,
                                                      uint32_t num_vertices)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *buffer = &r->storage_buffers[BUFFER_VERTEX_INLINE_STAGING];

    if (!remap.attributes) {
        return;
    }

    assert(buffer->buffer_offset + remap.buffer_space_required <=
           buffer->buffer_size);

    // FIXME: SIMD memcpy
    // FIXME: Caching
    // FIXME: Account for only what is drawn
    assert(start_vertex == 0);
    assert(buffer->mapped);

    // Copy vertex data
    for (int attr_id = 0; attr_id < NV2A_VERTEXSHADER_ATTRIBUTES; attr_id++) {
        if (!(remap.attributes & (1 << attr_id))) {
            continue;
        }

        VkDeviceSize attr_buffer_offset =
            buffer->buffer_offset + remap.map[attr_id].offset;

        uint8_t *out_ptr = buffer->mapped + attr_buffer_offset;
        uint8_t *in_ptr = d->vram_ptr + r->vertex_attribute_offsets[attr_id];

        for (int vertex_id = 0; vertex_id < num_vertices; vertex_id++) {
            memcpy(out_ptr, in_ptr, remap.map[attr_id].new_stride);
            out_ptr += remap.map[attr_id].new_stride;
            in_ptr += remap.map[attr_id].old_stride;
        }

        r->vertex_attribute_offsets[attr_id] = attr_buffer_offset;
    }


    buffer->buffer_offset += remap.buffer_space_required;
}

void pgraph_vk_flush_draw(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;
    bool convert_fan = fan_topology(pg);

    if (!(r->color_binding || r->zeta_binding)) {
        NV2A_VK_DPRINTF("No binding present!!!\n");
        return;
    }

    r->num_vertex_ram_buffer_syncs = 0;

    if (pg->draw_arrays_length) {
        NV2A_VK_DGROUP_BEGIN("Draw Arrays");
        nv2a_profile_inc_counter(NV2A_PROF_DRAW_ARRAYS);

        assert(pg->inline_elements_length == 0);
        assert(pg->inline_buffer_length == 0);
        assert(pg->inline_array_length == 0);

        unsigned int provoking_element =
            pg->draw_arrays_start[pg->draw_arrays_length - 1] +
            pg->draw_arrays_count[pg->draw_arrays_length - 1] - 1;
        pgraph_vk_bind_vertex_attributes(d, pg->draw_arrays_min_start,
                                         pg->draw_arrays_max_count - 1, false,
                                         0, provoking_element);
        uint32_t min_element = INT_MAX;
        uint32_t max_element = 0;
        for (int i = 0; i < pg->draw_arrays_length; i++) {
            min_element = MIN(pg->draw_arrays_start[i], min_element);
            max_element = MAX(max_element, pg->draw_arrays_start[i] + pg->draw_arrays_count[i]);
        }
        sync_vertex_ram_buffer(pg);
        VertexBufferRemap remap = remap_unaligned_attributes(pg, max_element);

        VkDeviceSize fan_buffer_offset = 0;
        if (convert_fan) {
            uint32_t total_indices = 0;
            uint32_t position = 0;

            for (int i = 0; i < pg->draw_arrays_length; i++) {
                total_indices +=
                    fan_index_count(pg->draw_arrays_count[i]);
            }
            if (total_indices > 0) {
                ensure_buffer_space(pg, BUFFER_INDEX_STAGING,
                                    total_indices * sizeof(uint32_t));
                uint32_t *indices = reserve_index_staging(
                    pg, total_indices * sizeof(uint32_t),
                    &fan_buffer_offset);
                for (int i = 0; i < pg->draw_arrays_length; i++) {
                    uint32_t index_count =
                        fan_index_count(pg->draw_arrays_count[i]);
                    if (index_count > 0) {
                        write_fan_indices(indices + position,
                                          pg->draw_arrays_start[i],
                                          pg->draw_arrays_count[i]);
                        position += index_count;
                    }
                }
                assert(position == total_indices);
            }
        }

        begin_pre_draw(pg);
        copy_remapped_attributes_to_inline_buffer(pg, remap, 0, max_element);
        pgraph_vk_begin_debug_marker(r, r->command_buffer, RGBA_BLUE,
                                     "Draw Arrays");
        begin_draw(pg);
        bind_vertex_buffer(pg, remap.attributes, 0);
        {
            uint32_t first_index = 0;
            for (int i = 0; i < pg->draw_arrays_length; i++) {
                uint32_t start = pg->draw_arrays_start[i],
                         count = pg->draw_arrays_count[i];
                NV2A_VK_DPRINTF("- [%d] Start:%d Count:%d", i, start, count);
                if (convert_fan) {
                    uint32_t index_count = fan_index_count(count);
                    if (index_count == 0) {
                        continue;
                    }
                    vkCmdBindIndexBuffer(
                        r->command_buffer,
                        r->storage_buffers[BUFFER_INDEX].buffer,
                        fan_buffer_offset + first_index * sizeof(uint32_t),
                        VK_INDEX_TYPE_UINT32);
                    vkCmdDrawIndexed(r->command_buffer, index_count, 1, 0, 0, 0);
                    first_index += index_count;
                } else {
                    vkCmdDraw(r->command_buffer, count, 1, start, 0);
                }
            }
        }
        end_draw(pg);
        pgraph_vk_end_debug_marker(r, r->command_buffer);

        NV2A_VK_DGROUP_END();
    } else if (pg->inline_elements_length) {
        NV2A_VK_DGROUP_BEGIN("Inline Elements");
        assert(pg->inline_buffer_length == 0);
        assert(pg->inline_array_length == 0);

        nv2a_profile_inc_counter(NV2A_PROF_INLINE_ELEMENTS);

        uint32_t index_count = pg->inline_elements_length;
        size_t index_data_size;

        if (convert_fan) {
            index_count =
                fan_index_count(pg->inline_elements_length);
            if (index_count == 0) {
                NV2A_VK_DGROUP_END();
                return;
            }
        }
        index_data_size = index_count * sizeof(uint32_t);

        ensure_buffer_space(pg, BUFFER_INDEX_STAGING, index_data_size);

        uint32_t min_element = (uint32_t)-1;
        uint32_t max_element = 0;
        for (int i = 0; i < pg->inline_elements_length; i++) {
            max_element = MAX(pg->inline_elements[i], max_element);
            min_element = MIN(pg->inline_elements[i], min_element);
        }
        pgraph_vk_bind_vertex_attributes(
            d, min_element, max_element, false, 0,
            pg->inline_elements[pg->inline_elements_length - 1]);
        sync_vertex_ram_buffer(pg);
        VertexBufferRemap remap = remap_unaligned_attributes(pg, max_element + 1);

        begin_pre_draw(pg);
        copy_remapped_attributes_to_inline_buffer(pg, remap, 0, max_element + 1);
        VkDeviceSize buffer_offset;
        uint32_t *index_out =
            reserve_index_staging(pg, index_data_size, &buffer_offset);
        if (convert_fan) {
            write_fan_indices_from_elements(
                index_out, pg->inline_elements, pg->inline_elements_length);
        } else {
            memcpy(index_out, pg->inline_elements, index_data_size);
        }
        pgraph_vk_begin_debug_marker(r, r->command_buffer, RGBA_BLUE,
                                     "Inline Elements");
        begin_draw(pg);
        bind_vertex_buffer(pg, remap.attributes, 0);
        vkCmdBindIndexBuffer(r->command_buffer,
                             r->storage_buffers[BUFFER_INDEX].buffer,
                             buffer_offset, VK_INDEX_TYPE_UINT32);
        vkCmdDrawIndexed(r->command_buffer, index_count, 1, 0, 0, 0);
        end_draw(pg);
        pgraph_vk_end_debug_marker(r, r->command_buffer);

        NV2A_VK_DGROUP_END();
    } else if (pg->inline_buffer_length) {
        NV2A_VK_DGROUP_BEGIN("Inline Buffer");
        nv2a_profile_inc_counter(NV2A_PROF_INLINE_BUFFERS);
        assert(pg->inline_array_length == 0);

        size_t vertex_data_size = pg->inline_buffer_length * sizeof(float) * 4;
        void *data[NV2A_VERTEXSHADER_ATTRIBUTES];
        size_t sizes[NV2A_VERTEXSHADER_ATTRIBUTES];
        size_t offset = 0;
        uint32_t fan_count = 0;
        VkDeviceSize fan_offset = 0;

        if (convert_fan) {
            fan_count = fan_index_count(pg->inline_buffer_length);
            if (fan_count == 0) {
                NV2A_VK_DGROUP_END();
                return;
            }
            ensure_buffer_space(pg, BUFFER_INDEX_STAGING,
                                fan_count * sizeof(uint32_t));
        }

        pgraph_vk_bind_vertex_attributes_inline(d);
        for (int i = 0; i < r->num_active_vertex_attribute_descriptions; i++) {
            int attr_index = r->vertex_attribute_descriptions[i].location;

            VertexAttribute *attr = &pg->vertex_attributes[attr_index];
            r->vertex_attribute_offsets[attr_index] = offset;

            data[i] = attr->inline_buffer;
            sizes[i] = vertex_data_size;

            attr->inline_buffer_populated = false;
            offset += vertex_data_size;
        }
        ensure_buffer_space(pg, BUFFER_VERTEX_INLINE_STAGING, offset);

        begin_pre_draw(pg);
        VkDeviceSize buffer_offset = pgraph_vk_update_vertex_inline_buffer(
            pg, data, sizes, r->num_active_vertex_attribute_descriptions);
        if (convert_fan) {
            uint32_t *fan_indices = reserve_index_staging(
                pg, fan_count * sizeof(uint32_t), &fan_offset);
            write_fan_indices(fan_indices, 0, pg->inline_buffer_length);
        }
        pgraph_vk_begin_debug_marker(r, r->command_buffer, RGBA_BLUE,
                                     "Inline Buffer");
        begin_draw(pg);
        bind_inline_vertex_buffer(pg, buffer_offset);
        if (convert_fan) {
            vkCmdBindIndexBuffer(r->command_buffer,
                                 r->storage_buffers[BUFFER_INDEX].buffer,
                                 fan_offset, VK_INDEX_TYPE_UINT32);
            vkCmdDrawIndexed(r->command_buffer, fan_count, 1, 0, 0, 0);
        } else {
            vkCmdDraw(r->command_buffer, pg->inline_buffer_length, 1, 0, 0);
        }
        end_draw(pg);
        pgraph_vk_end_debug_marker(r, r->command_buffer);

        NV2A_VK_DGROUP_END();
    } else if (pg->inline_array_length) {
        NV2A_VK_DGROUP_BEGIN("Inline Array");
        nv2a_profile_inc_counter(NV2A_PROF_INLINE_ARRAYS);

        VkDeviceSize inline_array_data_size = pg->inline_array_length * 4;
        ensure_buffer_space(pg, BUFFER_VERTEX_INLINE_STAGING,
                               inline_array_data_size);

        unsigned int offset = 0;
        for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
            VertexAttribute *attr = &pg->vertex_attributes[i];
            if (attr->count == 0) {
                continue;
            }

            /* FIXME: Double check */
            offset = ROUND_UP(offset, attr->size);
            attr->inline_array_offset = offset;
            NV2A_DPRINTF("bind inline attribute %d size=%d, count=%d\n", i,
                         attr->size, attr->count);
            offset += attr->size * attr->count;
            offset = ROUND_UP(offset, attr->size);
        }

        unsigned int vertex_size = offset;
        unsigned int index_count = pg->inline_array_length * 4 / vertex_size;
        uint32_t fan_count = 0;
        VkDeviceSize fan_offset = 0;

        if (convert_fan) {
            fan_count = fan_index_count(index_count);
            if (fan_count == 0) {
                NV2A_VK_DGROUP_END();
                return;
            }
            ensure_buffer_space(pg, BUFFER_INDEX_STAGING,
                                fan_count * sizeof(uint32_t));
        }

        NV2A_DPRINTF("draw inline array %d, %d\n", vertex_size, index_count);
        pgraph_vk_bind_vertex_attributes(d, 0, index_count - 1, true,
                                         vertex_size, index_count - 1);

        begin_pre_draw(pg);
        void *inline_array_data = pg->inline_array;
        VkDeviceSize buffer_offset = pgraph_vk_update_vertex_inline_buffer(
            pg, &inline_array_data, &inline_array_data_size, 1);
        if (convert_fan) {
            uint32_t *fan_indices = reserve_index_staging(
                pg, fan_count * sizeof(uint32_t), &fan_offset);
            write_fan_indices(fan_indices, 0, index_count);
        }
        pgraph_vk_begin_debug_marker(r, r->command_buffer, RGBA_BLUE,
                                     "Inline Array");
        begin_draw(pg);
        bind_inline_vertex_buffer(pg, buffer_offset);
        if (convert_fan) {
            vkCmdBindIndexBuffer(r->command_buffer,
                                 r->storage_buffers[BUFFER_INDEX].buffer,
                                 fan_offset, VK_INDEX_TYPE_UINT32);
            vkCmdDrawIndexed(r->command_buffer, fan_count, 1, 0, 0, 0);
        } else {
            vkCmdDraw(r->command_buffer, index_count, 1, 0, 0);
        }
        end_draw(pg);
        pgraph_vk_end_debug_marker(r, r->command_buffer);
        NV2A_VK_DGROUP_END();
    } else {
        NV2A_VK_DPRINTF("EMPTY NV097_SET_BEGIN_END");
    }
}
