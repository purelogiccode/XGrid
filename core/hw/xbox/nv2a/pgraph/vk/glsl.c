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

#include "ui/xemu-settings.h"
#include "qemu/fast-hash.h"
#include "renderer.h"
#include "glsl-compile.h"

#include <assert.h>
#include <glslang/Include/glslang_c_interface.h>
#include <stdio.h>

/* Bump when the GLSL source generator or compiler settings change. */
#define VK_SPV_CACHE_KEY_VERSION 3

static void spv_cache_init(void);
static void spv_cache_finalize(void);
static glslang_stage_t
vk_shader_stage_to_glslang_stage(VkShaderStageFlagBits stage);
static GByteArray *compile_glsl_to_spv_impl(glslang_stage_t stage,
                                            const char *glsl_source,
                                            uint32_t vk_api_version,
                                            bool demote_to_helper_invocation);

static const glslang_resource_t
    resource_limits = { .max_lights = 32,
                        .max_clip_planes = 6,
                        .max_texture_units = 32,
                        .max_texture_coords = 32,
                        .max_vertex_attribs = 64,
                        .max_vertex_uniform_components = 4096,
                        .max_varying_floats = 64,
                        .max_vertex_texture_image_units = 32,
                        .max_combined_texture_image_units = 80,
                        .max_texture_image_units = 32,
                        .max_fragment_uniform_components = 4096,
                        .max_draw_buffers = 32,
                        .max_vertex_uniform_vectors = 128,
                        .max_varying_vectors = 8,
                        .max_fragment_uniform_vectors = 16,
                        .max_vertex_output_vectors = 16,
                        .max_fragment_input_vectors = 15,
                        .min_program_texel_offset = -8,
                        .max_program_texel_offset = 7,
                        .max_clip_distances = 8,
                        .max_compute_work_group_count_x = 65535,
                        .max_compute_work_group_count_y = 65535,
                        .max_compute_work_group_count_z = 65535,
                        .max_compute_work_group_size_x = 1024,
                        .max_compute_work_group_size_y = 1024,
                        .max_compute_work_group_size_z = 64,
                        .max_compute_uniform_components = 1024,
                        .max_compute_texture_image_units = 16,
                        .max_compute_image_uniforms = 8,
                        .max_compute_atomic_counters = 8,
                        .max_compute_atomic_counter_buffers = 1,
                        .max_varying_components = 60,
                        .max_vertex_output_components = 64,
                        .max_geometry_input_components = 64,
                        .max_geometry_output_components = 128,
                        .max_fragment_input_components = 128,
                        .max_image_units = 8,
                        .max_combined_image_units_and_fragment_outputs = 8,
                        .max_combined_shader_output_resources = 8,
                        .max_image_samples = 0,
                        .max_vertex_image_uniforms = 0,
                        .max_tess_control_image_uniforms = 0,
                        .max_tess_evaluation_image_uniforms = 0,
                        .max_geometry_image_uniforms = 0,
                        .max_fragment_image_uniforms = 8,
                        .max_combined_image_uniforms = 8,
                        .max_geometry_texture_image_units = 16,
                        .max_geometry_output_vertices = 256,
                        .max_geometry_total_output_components = 1024,
                        .max_geometry_uniform_components = 1024,
                        .max_geometry_varying_components = 64,
                        .max_tess_control_input_components = 128,
                        .max_tess_control_output_components = 128,
                        .max_tess_control_texture_image_units = 16,
                        .max_tess_control_uniform_components = 1024,
                        .max_tess_control_total_output_components = 4096,
                        .max_tess_evaluation_input_components = 128,
                        .max_tess_evaluation_output_components = 128,
                        .max_tess_evaluation_texture_image_units = 16,
                        .max_tess_evaluation_uniform_components = 1024,
                        .max_tess_patch_components = 120,
                        .max_patch_vertices = 32,
                        .max_tess_gen_level = 64,
                        .max_viewports = 16,
                        .max_vertex_atomic_counters = 0,
                        .max_tess_control_atomic_counters = 0,
                        .max_tess_evaluation_atomic_counters = 0,
                        .max_geometry_atomic_counters = 0,
                        .max_fragment_atomic_counters = 8,
                        .max_combined_atomic_counters = 8,
                        .max_atomic_counter_bindings = 1,
                        .max_vertex_atomic_counter_buffers = 0,
                        .max_tess_control_atomic_counter_buffers = 0,
                        .max_tess_evaluation_atomic_counter_buffers = 0,
                        .max_geometry_atomic_counter_buffers = 0,
                        .max_fragment_atomic_counter_buffers = 1,
                        .max_combined_atomic_counter_buffers = 1,
                        .max_atomic_counter_buffer_size = 16384,
                        .max_transform_feedback_buffers = 4,
                        .max_transform_feedback_interleaved_components = 64,
                        .max_cull_distances = 8,
                        .max_combined_clip_and_cull_distances = 8,
                        .max_samples = 4,
                        .max_mesh_output_vertices_nv = 256,
                        .max_mesh_output_primitives_nv = 512,
                        .max_mesh_work_group_size_x_nv = 32,
                        .max_mesh_work_group_size_y_nv = 1,
                        .max_mesh_work_group_size_z_nv = 1,
                        .max_task_work_group_size_x_nv = 32,
                        .max_task_work_group_size_y_nv = 1,
                        .max_task_work_group_size_z_nv = 1,
                        .max_mesh_view_count_nv = 4,
                        .maxDualSourceDrawBuffersEXT = 1,
                        .limits = {
                            .non_inductive_for_loops = 1,
                            .while_loops = 1,
                            .do_while_loops = 1,
                            .general_uniform_indexing = 1,
                            .general_attribute_matrix_vector_indexing = 1,
                            .general_varying_indexing = 1,
                            .general_sampler_indexing = 1,
                            .general_variable_indexing = 1,
                            .general_constant_matrix_vector_indexing = 1,
                        } };

static QemuMutex glslang_compile_lock;

void pgraph_vk_init_glsl_compiler(void)
{
    qemu_mutex_init(&glslang_compile_lock);
    glslang_initialize_process();
    spv_cache_init();
}

void pgraph_vk_finalize_glsl_compiler(void)
{
    spv_cache_finalize();
    glslang_finalize_process();
    qemu_mutex_destroy(&glslang_compile_lock);
}

static GByteArray *compile_glsl_to_spv_impl(glslang_stage_t stage,
                                            const char *glsl_source,
                                            uint32_t vk_api_version,
                                            bool demote_to_helper_invocation)
{
    qemu_mutex_lock(&glslang_compile_lock);
    glslang_target_client_version_t client_version;
    glslang_target_language_version_t target_spv;

#ifdef VK_API_VERSION_1_4
    if (demote_to_helper_invocation &&
        vk_api_version >= VK_API_VERSION_1_4) {
        client_version = GLSLANG_TARGET_VULKAN_1_4;
        target_spv = GLSLANG_TARGET_SPV_1_6;
    } else
#endif
#ifdef VK_API_VERSION_1_3
    if (demote_to_helper_invocation &&
        vk_api_version >= VK_API_VERSION_1_3) {
        client_version = GLSLANG_TARGET_VULKAN_1_3;
        target_spv = GLSLANG_TARGET_SPV_1_6;
    } else
#endif
    if (vk_api_version >= VK_API_VERSION_1_2) {
        client_version = GLSLANG_TARGET_VULKAN_1_2;
        target_spv = GLSLANG_TARGET_SPV_1_5;
    } else {
        client_version = GLSLANG_TARGET_VULKAN_1_1;
        target_spv = GLSLANG_TARGET_SPV_1_3;
    }

    const glslang_input_t input = {
        .language = GLSLANG_SOURCE_GLSL,
        .stage = stage,
        .client = GLSLANG_CLIENT_VULKAN,
        .client_version = client_version,
        .target_language = GLSLANG_TARGET_SPV,
        .target_language_version = target_spv,
        .code = glsl_source,
        .default_version = 460,
        .default_profile = GLSLANG_NO_PROFILE,
        .force_default_version_and_profile = false,
        .forward_compatible = false,
        .messages = GLSLANG_MSG_DEFAULT_BIT,
        .resource = &resource_limits,
    };

    glslang_shader_t *shader = glslang_shader_create(&input);

    if (!glslang_shader_preprocess(shader, &input)) {
        fprintf(stderr,
                "GLSL preprocessing failed\n"
                "[INFO]: %s\n"
                "[DEBUG]: %s\n"
                "%s\n",
                glslang_shader_get_info_log(shader),
                glslang_shader_get_info_debug_log(shader), input.code);
        assert(!"glslang preprocess failed");
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return NULL;
    }

    if (!glslang_shader_parse(shader, &input)) {
        fprintf(stderr,
                "GLSL parsing failed\n"
                "[INFO]: %s\n"
                "[DEBUG]: %s\n"
                "%s\n",
                glslang_shader_get_info_log(shader),
                glslang_shader_get_info_debug_log(shader),
                glslang_shader_get_preprocessed_code(shader));
        assert(!"glslang parse failed");
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return NULL;
    }

    glslang_program_t *program = glslang_program_create();
    glslang_program_add_shader(program, shader);

    if (!glslang_program_link(program, GLSLANG_MSG_SPV_RULES_BIT |
                                           GLSLANG_MSG_VULKAN_RULES_BIT)) {
        fprintf(stderr,
                "GLSL linking failed\n"
                "[INFO]: %s\n"
                "[DEBUG]: %s\n",
                glslang_program_get_info_log(program),
                glslang_program_get_info_debug_log(program));
        assert(!"glslang link failed");
        glslang_program_delete(program);
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return NULL;
    }

    glslang_spv_options_t spv_options = {
        .validate = true,
    };

    if (g_config.display.vulkan.debug_shaders) {
        spv_options.disable_optimizer = true;
        spv_options.generate_debug_info = true;
        spv_options.emit_nonsemantic_shader_debug_info = true;
        spv_options.emit_nonsemantic_shader_debug_source = true;

        // XXX: Note emit_nonsemantic_shader_debug_source actually does nothing
        // as of 2024.07.25. To actually get glsl source embedded in spv, we
        // must do the following...
        //
        // ref: https://github.com/KhronosGroup/glslang/issues/3252
        glslang_program_add_source_text(program, input.stage, input.code,
                                        strlen(input.code));
    }
    glslang_program_SPIRV_generate_with_options(program, stage, &spv_options);

    const char *spirv_messages = glslang_program_SPIRV_get_messages(program);
    if (spirv_messages) {
        printf("%s\b", spirv_messages);
    }

    size_t num_program_bytes =
        glslang_program_SPIRV_get_size(program) * sizeof(uint32_t);

    guint8 *data = g_malloc(num_program_bytes);
    glslang_program_SPIRV_get(program, (unsigned int *)data);

    glslang_program_delete(program);
    glslang_shader_delete(shader);
    qemu_mutex_unlock(&glslang_compile_lock);

    return g_byte_array_new_take(data, num_program_bytes);
}

GByteArray *pgraph_vk_compile_glsl_to_spv(PGRAPHVkState *r,
                                          glslang_stage_t stage,
                                          const char *glsl_source)
{
    return compile_glsl_to_spv_impl(stage, glsl_source, r->vk_api_version,
                                    r->shader_demote_to_helper_invocation);
}

VkShaderModule pgraph_vk_create_shader_module_from_spv(PGRAPHVkState *r, GByteArray *spv)
{
    VkShaderModuleCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
        .codeSize = spv->len,
        .pCode = (uint32_t *)spv->data,
    };
    VkShaderModule module;
    VK_CHECK(
        vkCreateShaderModule(r->device, &create_info, NULL, &module));
    return module;
}

static void block_to_uniforms(const SpvReflectBlockVariable *block, ShaderUniformLayout *layout)
{
    assert(!layout->uniforms);

    layout->num_uniforms = block->member_count;
    layout->uniforms = g_malloc0_n(block->member_count, sizeof(ShaderUniform));
    layout->total_size = block->size;
    layout->allocation = g_malloc0(block->size);

    for (uint32_t k = 0; k < block->member_count; ++k) {
        const SpvReflectBlockVariable *member = &block->members[k];

        assert(member->array.dims_count < 2);

        int dim = 1;
        for (int i = 0; i < member->array.dims_count; i++) {
            dim *= member->array.dims[i];
        }
        int stride = MAX(member->array.stride, member->numeric.matrix.stride);
        if (member->numeric.matrix.column_count) {
            dim *= member->numeric.matrix.column_count;
            if (member->array.stride) {
                stride =
                    member->array.stride / member->numeric.matrix.column_count;
            }
        }
        layout->uniforms[k] = (ShaderUniform){
            .name = strdup(member->name),
            .offset = member->offset,
            .dim_v = MAX(1, member->numeric.vector.component_count),
            .dim_a = dim,
            .stride = stride,
        };

        // fprintf(stderr, "<%s offset=%zd dim_v=%zd dim_a=%zd stride=%zd>\n",
        //     layout->uniforms[k].name,
        //     layout->uniforms[k].offset,
        //     layout->uniforms[k].dim_v,
        //     layout->uniforms[k].dim_a,
        //     layout->uniforms[k].stride
        //     );
    }
    // fprintf(stderr, "--\n");
}

static void init_layout_from_spv(ShaderModuleInfo *info)
{
    SpvReflectResult result = spvReflectCreateShaderModule(
        info->spirv->len, info->spirv->data, &info->reflect_module);
    assert(result == SPV_REFLECT_RESULT_SUCCESS &&
           "Failed to create SPIR-V shader module");

    uint32_t descriptor_set_count = 0;
    result = spvReflectEnumerateDescriptorSets(&info->reflect_module,
                                               &descriptor_set_count, NULL);
    assert(result == SPV_REFLECT_RESULT_SUCCESS &&
           "Failed to enumerate descriptor sets");

    info->descriptor_sets =
        g_malloc_n(descriptor_set_count, sizeof(SpvReflectDescriptorSet *));
    result = spvReflectEnumerateDescriptorSets(
        &info->reflect_module, &descriptor_set_count, info->descriptor_sets);
    assert(result == SPV_REFLECT_RESULT_SUCCESS &&
           "Failed to enumerate descriptor sets");

    info->uniforms.num_uniforms = 0;
    info->uniforms.uniforms = NULL;

    for (uint32_t i = 0; i < descriptor_set_count; ++i) {
        const SpvReflectDescriptorSet *descriptor_set =
            info->descriptor_sets[i];
        for (uint32_t j = 0; j < descriptor_set->binding_count; ++j) {
            const SpvReflectDescriptorBinding *binding =
                descriptor_set->bindings[j];
            if (binding->descriptor_type !=
                SPV_REFLECT_DESCRIPTOR_TYPE_UNIFORM_BUFFER) {
                continue;
            }

            const SpvReflectBlockVariable *block = &binding->block;
            block_to_uniforms(block, &info->uniforms);
        }
    }

    info->push_constants.num_uniforms = 0;
    info->push_constants.uniforms = NULL;
    assert(info->reflect_module.push_constant_block_count < 2);
    if (info->reflect_module.push_constant_block_count) {
        block_to_uniforms(&info->reflect_module.push_constant_blocks[0],
                          &info->push_constants);
    }
}

static glslang_stage_t vk_shader_stage_to_glslang_stage(VkShaderStageFlagBits stage)
{
    switch (stage) {
    case VK_SHADER_STAGE_GEOMETRY_BIT:
        return GLSLANG_STAGE_GEOMETRY;
    case VK_SHADER_STAGE_VERTEX_BIT:
        return GLSLANG_STAGE_VERTEX;
    case VK_SHADER_STAGE_FRAGMENT_BIT:
        return GLSLANG_STAGE_FRAGMENT;
    case VK_SHADER_STAGE_COMPUTE_BIT:
        return GLSLANG_STAGE_COMPUTE;
    default:
        g_assert_not_reached();
    }
}

#define VK_SPV_MEM_CACHE_MAX_ENTRIES 4096u
#define VK_SPV_MEM_CACHE_MAX_BYTES (128u * 1024 * 1024)

typedef struct SpvCacheKey {
    uint64_t source_hash;
    uint32_t version;
    uint32_t stage;
    uint32_t vk_api_version;
    uint32_t flags;
} SpvCacheKey;

typedef enum SpvCachePhase {
    SPV_CACHE_PHASE_LOOKUP,
    SPV_CACHE_PHASE_COMPILE,
} SpvCachePhase;

typedef struct SpvCacheEntry {
    SpvCacheKey key;
    char *glsl;
    GByteArray *spirv;
    SpvCachePhase phase;
    bool done;
    bool high_priority;
    bool running;
    bool queued;
    GList *queue_link;
    int refcnt;
    QTAILQ_ENTRY(SpvCacheEntry) lru_next;
} SpvCacheEntry;

typedef struct SpvCacheState {
    QemuMutex lock;
    QemuCond work_cond;
    QemuCond done_cond;
    GHashTable *entries;
    GQueue lookup_queue;
    GQueue compile_queue;
    QTAILQ_HEAD(, SpvCacheEntry) lru;
    QemuThread lookup_thread;
    QemuThread compile_thread;
    bool started;
    bool stopping;
    size_t entry_count;
    size_t total_bytes;
} SpvCacheState;

static SpvCacheState spv_cache;

static guint spv_cache_key_hash(gconstpointer data)
{
    const SpvCacheKey *key = data;
    uint64_t hash = fast_hash((const guint8 *)key, sizeof(*key));
    return (guint)(hash ^ (hash >> 32));
}

static gboolean spv_cache_key_equal(gconstpointer a, gconstpointer b)
{
    return memcmp(a, b, sizeof(SpvCacheKey)) == 0;
}

static void spv_cache_entry_unref_locked(SpvCacheEntry *entry)
{
    assert(entry->refcnt > 0);
    if (--entry->refcnt == 0) {
        g_free(entry->glsl);
        if (entry->spirv != NULL) {
            g_byte_array_unref(entry->spirv);
        }
        g_free(entry);
    }
}

static bool spv_cache_is_valid(const GByteArray *spirv)
{
    return spirv != NULL && spirv->len >= sizeof(uint32_t) &&
           spirv->len % sizeof(uint32_t) == 0 &&
           ((const uint32_t *)spirv->data)[0] == 0x07230203u;
}

static char *spv_cache_name_for_key(const SpvCacheKey *key, const char *glsl)
{
    g_autoptr(GChecksum) checksum = g_checksum_new(G_CHECKSUM_SHA256);
    g_autofree char *header = g_strdup_printf(
        "%u:%u:%u:%d:", key->version, key->stage, key->vk_api_version,
        (key->flags & 1u) != 0);

    g_checksum_update(checksum, (const guchar *)header, strlen(header));
    g_checksum_update(checksum, (const guchar *)glsl, strlen(glsl));
    return g_strdup_printf("spirv-%s.spv", g_checksum_get_string(checksum));
}

static void spv_cache_evict_locked(void)
{
    while (spv_cache.entry_count > VK_SPV_MEM_CACHE_MAX_ENTRIES ||
           spv_cache.total_bytes > VK_SPV_MEM_CACHE_MAX_BYTES) {
        SpvCacheEntry *victim = QTAILQ_LAST(&spv_cache.lru);
        if (victim == NULL) {
            break;
        }
        QTAILQ_REMOVE(&spv_cache.lru, victim, lru_next);
        spv_cache.entry_count--;
        spv_cache.total_bytes -= victim->spirv->len;
        g_hash_table_remove(spv_cache.entries, &victim->key);
        spv_cache_entry_unref_locked(victim);
    }
}

static GQueue *spv_cache_phase_queue_locked(SpvCachePhase phase)
{
    return phase == SPV_CACHE_PHASE_LOOKUP ? &spv_cache.lookup_queue :
                                             &spv_cache.compile_queue;
}

static void spv_cache_enqueue_locked(SpvCacheEntry *entry, SpvCachePhase phase)
{
    GQueue *queue = spv_cache_phase_queue_locked(phase);

    entry->phase = phase;
    entry->queued = true;
    if (entry->high_priority) {
        g_queue_push_head(queue, entry);
        entry->queue_link = queue->head;
    } else {
        g_queue_push_tail(queue, entry);
        entry->queue_link = queue->tail;
    }
    qemu_cond_broadcast(&spv_cache.work_cond);
}

static void spv_cache_promote_locked(SpvCacheEntry *entry)
{
    if (entry->high_priority) {
        return;
    }
    entry->high_priority = true;
    if (!entry->queued || entry->running || entry->queue_link == NULL) {
        return;
    }
    GQueue *queue = spv_cache_phase_queue_locked(entry->phase);
    g_queue_delete_link(queue, entry->queue_link);
    g_queue_push_head(queue, entry);
    entry->queue_link = queue->head;
}

static void spv_cache_complete_locked(SpvCacheEntry *entry, GByteArray *spirv)
{
    entry->spirv = spirv;
    entry->done = true;
    entry->running = false;
    entry->queued = false;
    if (spirv != NULL) {
        QTAILQ_INSERT_HEAD(&spv_cache.lru, entry, lru_next);
        spv_cache.entry_count++;
        spv_cache.total_bytes += spirv->len;
        spv_cache_evict_locked();
    } else {
        g_hash_table_remove(spv_cache.entries, &entry->key);
        spv_cache_entry_unref_locked(entry);
    }
    qemu_cond_broadcast(&spv_cache.done_cond);
}

static void spv_cache_lookup_process(SpvCacheEntry *entry)
{
    g_autofree char *name = spv_cache_name_for_key(&entry->key, entry->glsl);
    GByteArray *spirv = pgraph_vk_cache_load(name);
    if (spirv != NULL && !spv_cache_is_valid(spirv)) {
        g_byte_array_unref(spirv);
        spirv = NULL;
    }

    qemu_mutex_lock(&spv_cache.lock);
    entry->running = false;
    if (spirv != NULL || spv_cache.stopping) {
        spv_cache_complete_locked(entry, spirv);
        spv_cache_entry_unref_locked(entry);
        qemu_mutex_unlock(&spv_cache.lock);
        return;
    }
    spv_cache_enqueue_locked(entry, SPV_CACHE_PHASE_COMPILE);
    spv_cache_entry_unref_locked(entry);
    qemu_mutex_unlock(&spv_cache.lock);
}

static void spv_cache_compile_process(SpvCacheEntry *entry)
{
    glslang_stage_t stage = vk_shader_stage_to_glslang_stage(
        (VkShaderStageFlagBits)entry->key.stage);
    int64_t compile_start = nv2a_profile_compile_begin();
    GByteArray *spirv = compile_glsl_to_spv_impl(
        stage, entry->glsl, entry->key.vk_api_version,
        (entry->key.flags & 1u) != 0);
    nv2a_profile_shader_compile_end(compile_start);
    if (spirv != NULL && spirv->len != 0) {
        g_autofree char *name =
            spv_cache_name_for_key(&entry->key, entry->glsl);
        pgraph_vk_cache_store_async(name, spirv->data, spirv->len);
    } else if (spirv != NULL) {
        g_byte_array_unref(spirv);
        spirv = NULL;
    }

    qemu_mutex_lock(&spv_cache.lock);
    entry->running = false;
    spv_cache_complete_locked(entry, spirv);
    spv_cache_entry_unref_locked(entry);
    qemu_mutex_unlock(&spv_cache.lock);
}

static void *spv_cache_worker_thread(void *opaque)
{
    bool is_compile = opaque != NULL;
    GQueue *queue = is_compile ? &spv_cache.compile_queue :
                                 &spv_cache.lookup_queue;

    for (;;) {
        qemu_mutex_lock(&spv_cache.lock);
        while (!spv_cache.stopping && g_queue_is_empty(queue)) {
            qemu_cond_wait(&spv_cache.work_cond, &spv_cache.lock);
        }
        if (spv_cache.stopping) {
            SpvCacheEntry *entry;
            while ((entry = g_queue_pop_head(queue)) != NULL) {
                entry->queued = false;
                entry->queue_link = NULL;
                spv_cache_complete_locked(entry, NULL);
            }
            qemu_mutex_unlock(&spv_cache.lock);
            break;
        }
        SpvCacheEntry *entry = g_queue_pop_head(queue);
        entry->queued = false;
        entry->queue_link = NULL;
        entry->running = true;
        entry->refcnt++;
        qemu_mutex_unlock(&spv_cache.lock);

        if (is_compile) {
            spv_cache_compile_process(entry);
        } else {
            spv_cache_lookup_process(entry);
        }
    }
    return NULL;
}

static void spv_cache_init(void)
{
    memset(&spv_cache, 0, sizeof(spv_cache));
    qemu_mutex_init(&spv_cache.lock);
    qemu_cond_init(&spv_cache.work_cond);
    qemu_cond_init(&spv_cache.done_cond);
    spv_cache.entries =
        g_hash_table_new(spv_cache_key_hash, spv_cache_key_equal);
    g_queue_init(&spv_cache.lookup_queue);
    g_queue_init(&spv_cache.compile_queue);
    QTAILQ_INIT(&spv_cache.lru);
    qemu_thread_create(&spv_cache.lookup_thread, "nv2a.vk.spvl",
                       spv_cache_worker_thread, (void *)(uintptr_t)0,
                       QEMU_THREAD_JOINABLE);
    qemu_thread_create(&spv_cache.compile_thread, "nv2a.vk.spvc",
                       spv_cache_worker_thread, (void *)(uintptr_t)1,
                       QEMU_THREAD_JOINABLE);
    spv_cache.started = true;
}

static void spv_cache_finalize(void)
{
    if (!spv_cache.started) {
        return;
    }

    qemu_mutex_lock(&spv_cache.lock);
    spv_cache.stopping = true;
    qemu_cond_broadcast(&spv_cache.work_cond);
    qemu_cond_broadcast(&spv_cache.done_cond);
    qemu_mutex_unlock(&spv_cache.lock);
    qemu_thread_join(&spv_cache.lookup_thread);
    qemu_thread_join(&spv_cache.compile_thread);

    GPtrArray *entries = g_ptr_array_new();
    GHashTableIter iter;
    gpointer value;
    g_hash_table_iter_init(&iter, spv_cache.entries);
    while (g_hash_table_iter_next(&iter, NULL, &value)) {
        g_ptr_array_add(entries, value);
    }
    g_hash_table_destroy(spv_cache.entries);
    spv_cache.entries = NULL;
    g_queue_clear(&spv_cache.lookup_queue);
    g_queue_clear(&spv_cache.compile_queue);
    for (guint i = 0; i < entries->len; i++) {
        spv_cache_entry_unref_locked(g_ptr_array_index(entries, i));
    }
    g_ptr_array_free(entries, true);

    spv_cache.entry_count = 0;
    spv_cache.total_bytes = 0;
    spv_cache.started = false;
    qemu_mutex_destroy(&spv_cache.lock);
    qemu_cond_destroy(&spv_cache.work_cond);
    qemu_cond_destroy(&spv_cache.done_cond);
}

static GByteArray *spv_cache_request(PGRAPHVkState *r,
                                     VkShaderStageFlagBits stage,
                                     const char *glsl, uint64_t source_hash,
                                     bool background)
{
    SpvCacheKey key;
    memset(&key, 0, sizeof(key));
    key.source_hash = source_hash;
    key.version = VK_SPV_CACHE_KEY_VERSION;
    key.stage = (uint32_t)stage;
    key.vk_api_version = r->vk_api_version;
    key.flags = r->shader_demote_to_helper_invocation ? 1u : 0u;

    if (!spv_cache.started) {
        g_autofree char *name = spv_cache_name_for_key(&key, glsl);
        GByteArray *spirv = pgraph_vk_cache_load(name);
        if (spirv != NULL && !spv_cache_is_valid(spirv)) {
            g_byte_array_unref(spirv);
            spirv = NULL;
        }
        if (spirv == NULL) {
            glslang_stage_t glslang_stage =
                vk_shader_stage_to_glslang_stage(stage);
            int64_t compile_start = nv2a_profile_compile_begin();
            spirv = compile_glsl_to_spv_impl(
                glslang_stage, glsl, r->vk_api_version,
                r->shader_demote_to_helper_invocation);
            nv2a_profile_shader_compile_end(compile_start);
            if (spirv != NULL && spirv->len != 0) {
                pgraph_vk_cache_store_async(name, spirv->data, spirv->len);
            }
        }
        return spirv;
    }

    qemu_mutex_lock(&spv_cache.lock);
    SpvCacheEntry *entry = g_hash_table_lookup(spv_cache.entries, &key);
    if (entry != NULL && entry->done) {
        if (entry->spirv != NULL) {
            QTAILQ_REMOVE(&spv_cache.lru, entry, lru_next);
            QTAILQ_INSERT_HEAD(&spv_cache.lru, entry, lru_next);
            GByteArray *spirv = g_byte_array_ref(entry->spirv);
            qemu_mutex_unlock(&spv_cache.lock);
            return spirv;
        }
        g_hash_table_remove(spv_cache.entries, &entry->key);
        spv_cache_entry_unref_locked(entry);
        entry = NULL;
    }

    if (entry == NULL) {
        entry = g_new0(SpvCacheEntry, 1);
        entry->key = key;
        entry->glsl = g_strdup(glsl);
        entry->refcnt = 1;
        entry->high_priority = !background;
        g_hash_table_insert(spv_cache.entries, &entry->key, entry);
        spv_cache_enqueue_locked(entry, SPV_CACHE_PHASE_LOOKUP);
    } else if (!background) {
        spv_cache_promote_locked(entry);
    }

    entry->refcnt++;
    while (!entry->done) {
        qemu_cond_wait(&spv_cache.done_cond, &spv_cache.lock);
    }
    GByteArray *spirv =
        entry->spirv != NULL ? g_byte_array_ref(entry->spirv) : NULL;
    spv_cache_entry_unref_locked(entry);
    qemu_mutex_unlock(&spv_cache.lock);
    return spirv;
}

static uint64_t spv_source_hash(const char *glsl)
{
    return fast_hash((const uint8_t *)glsl, strlen(glsl));
}

GByteArray *pgraph_vk_get_spv_keyed(PGRAPHVkState *r,
                                    VkShaderStageFlagBits stage,
                                    const char *glsl, uint64_t source_hash,
                                    bool background)
{
    return spv_cache_request(r, stage, glsl, source_hash, background);
}

GByteArray *pgraph_vk_get_spv(PGRAPHVkState *r, VkShaderStageFlagBits stage,
                              const char *glsl)
{
    return pgraph_vk_get_spv_keyed(r, stage, glsl, spv_source_hash(glsl),
                                   false);
}

ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl_keyed(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl,
    uint64_t source_hash, bool background)
{
    ShaderModuleInfo *info = g_malloc0(sizeof(*info));
    info->refcnt = 0;

    info->spirv =
        pgraph_vk_get_spv_keyed(r, stage, glsl, source_hash, background);
    assert(info->spirv != NULL);

    info->module = pgraph_vk_create_shader_module_from_spv(r, info->spirv);
    init_layout_from_spv(info);
    return info;
}

ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl)
{
    return pgraph_vk_create_shader_module_from_glsl_keyed(
        r, stage, glsl, spv_source_hash(glsl), false);
}

static void finalize_uniform_layout(ShaderUniformLayout *layout)
{
    for (int i = 0; i < layout->num_uniforms; i++) {
        free((void*)layout->uniforms[i].name);
    }
    if (layout->uniforms) {
        g_free(layout->uniforms);
    }
}

void pgraph_vk_ref_shader_module(ShaderModuleInfo *info)
{
    info->refcnt++;
}

void pgraph_vk_unref_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info)
{
    assert(info->refcnt >= 1);

    info->refcnt--;
    if (info->refcnt == 0) {
        pgraph_vk_destroy_shader_module(r, info);
    }
}

void pgraph_vk_destroy_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info)
{
    assert(info->refcnt == 0);
    finalize_uniform_layout(&info->uniforms);
    finalize_uniform_layout(&info->push_constants);
    free(info->descriptor_sets);
    spvReflectDestroyShaderModule(&info->reflect_module);
    vkDestroyShaderModule(r->device, info->module, NULL);
    g_byte_array_unref(info->spirv);
    g_free(info);
}
/*
 * Device-level display shader compilation for the presentation sink.
 *
 * This mirrors the renderer's GLSL path but returns a VkShaderModule directly:
 * the sink has no PGRAPHVkState and does not need reflection or the shader
 * cache. It targets Vulkan 1.1 / SPIR-V 1.3, the renderer's minimum.
 */
VkShaderModule xgrid_vk_compile_display_shader(VkDevice device, bool fragment,
                                               const char *source)
{
    qemu_mutex_lock(&glslang_compile_lock);
    const glslang_input_t input = {
        .language = GLSLANG_SOURCE_GLSL,
        .stage = fragment ? GLSLANG_STAGE_FRAGMENT : GLSLANG_STAGE_VERTEX,
        .client = GLSLANG_CLIENT_VULKAN,
        .client_version = GLSLANG_TARGET_VULKAN_1_1,
        .target_language = GLSLANG_TARGET_SPV,
        .target_language_version = GLSLANG_TARGET_SPV_1_3,
        .code = source,
        .default_version = 460,
        .default_profile = GLSLANG_NO_PROFILE,
        .force_default_version_and_profile = false,
        .forward_compatible = false,
        .messages = GLSLANG_MSG_DEFAULT_BIT,
        .resource = &resource_limits,
    };

    glslang_shader_t *shader = glslang_shader_create(&input);
    if (!glslang_shader_preprocess(shader, &input)) {
        fprintf(stderr, "display GLSL preprocessing failed\n[INFO]: %s\n",
                glslang_shader_get_info_log(shader));
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return VK_NULL_HANDLE;
    }

    if (!glslang_shader_parse(shader, &input)) {
        fprintf(stderr, "display GLSL parsing failed\n[INFO]: %s\n",
                glslang_shader_get_info_log(shader));
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return VK_NULL_HANDLE;
    }

    glslang_program_t *program = glslang_program_create();
    glslang_program_add_shader(program, shader);

    if (!glslang_program_link(program, GLSLANG_MSG_SPV_RULES_BIT |
                                           GLSLANG_MSG_VULKAN_RULES_BIT)) {
        fprintf(stderr, "display GLSL linking failed\n[INFO]: %s\n",
                glslang_program_get_info_log(program));
        glslang_program_delete(program);
        glslang_shader_delete(shader);
        qemu_mutex_unlock(&glslang_compile_lock);
        return VK_NULL_HANDLE;
    }

    VkShaderModule module = VK_NULL_HANDLE;
    glslang_spv_options_t spv_options = { .validate = true };
    glslang_program_SPIRV_generate_with_options(program, input.stage,
                                                &spv_options);

    size_t num_bytes =
        glslang_program_SPIRV_get_size(program) * sizeof(uint32_t);
    uint32_t *words = g_malloc(num_bytes);
    glslang_program_SPIRV_get(program, (unsigned int *)words);

    VkShaderModuleCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
        .codeSize = num_bytes,
        .pCode = words,
    };
    if (vkCreateShaderModule(device, &create_info, NULL, &module) !=
        VK_SUCCESS) {
        fprintf(stderr, "display shader module creation failed\n");
        module = VK_NULL_HANDLE;
    }

    g_free(words);
    glslang_program_delete(program);
    glslang_shader_delete(shader);
    qemu_mutex_unlock(&glslang_compile_lock);
    return module;
}
