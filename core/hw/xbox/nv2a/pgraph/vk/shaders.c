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
#include "qemu/mstring.h"
#include "renderer.h"
#include "hw/xbox/nv2a/pgraph/glsl/interp.h"

#define VSH_UBO_BINDING 0
#define PSH_UBO_BINDING 1
#define PSH_TEX_BINDING 2
#define INTERP_CFG_BINDING PGRAPH_INTERP_CFG_BINDING

const size_t MAX_UNIFORM_ATTR_VALUES_SIZE = NV2A_VERTEXSHADER_ATTRIBUTES * 4 * sizeof(float);

static void create_descriptor_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    size_t num_sets = ARRAY_SIZE(r->descriptor_sets);

    VkDescriptorPoolSize pool_sizes[] = {
        {
            .type = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
            .descriptorCount = 2 * num_sets,
        },
        {
            .type = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = NV2A_MAX_TEXTURES * num_sets,
        },
        {
            .type = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            .descriptorCount = num_sets,
        },
    };

    VkDescriptorPoolCreateInfo pool_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
        .poolSizeCount = ARRAY_SIZE(pool_sizes),
        .pPoolSizes = pool_sizes,
        .maxSets = ARRAY_SIZE(r->descriptor_sets),
        .flags = VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT,
    };
    VK_CHECK(vkCreateDescriptorPool(r->device, &pool_info, NULL,
                                    &r->descriptor_pool));
}

static void destroy_descriptor_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyDescriptorPool(r->device, r->descriptor_pool, NULL);
    r->descriptor_pool = VK_NULL_HANDLE;
}

static void create_descriptor_set_layout(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorSetLayoutBinding bindings[3 + NV2A_MAX_TEXTURES];

    bindings[0] = (VkDescriptorSetLayoutBinding){
        .binding = VSH_UBO_BINDING,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
        .stageFlags = VK_SHADER_STAGE_VERTEX_BIT,
    };
    bindings[1] = (VkDescriptorSetLayoutBinding){
        .binding = PSH_UBO_BINDING,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
        .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
    };
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        bindings[2 + i] = (VkDescriptorSetLayoutBinding){
            .binding = PSH_TEX_BINDING + i,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        };
    }
    bindings[2 + NV2A_MAX_TEXTURES] = (VkDescriptorSetLayoutBinding){
        .binding = INTERP_CFG_BINDING,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
        .stageFlags = VK_SHADER_STAGE_VERTEX_BIT |
                      VK_SHADER_STAGE_FRAGMENT_BIT,
    };
    VkDescriptorSetLayoutCreateInfo layout_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
        .bindingCount = ARRAY_SIZE(bindings),
        .pBindings = bindings,
    };
    VK_CHECK(vkCreateDescriptorSetLayout(r->device, &layout_info, NULL,
                                         &r->descriptor_set_layout));
}

static void destroy_descriptor_set_layout(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyDescriptorSetLayout(r->device, r->descriptor_set_layout, NULL);
    r->descriptor_set_layout = VK_NULL_HANDLE;
}

static void create_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorSetLayout layouts[ARRAY_SIZE(r->descriptor_sets)];
    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        layouts[i] = r->descriptor_set_layout;
    }

    VkDescriptorSetAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
        .descriptorPool = r->descriptor_pool,
        .descriptorSetCount = ARRAY_SIZE(r->descriptor_sets),
        .pSetLayouts = layouts,
    };
    VK_CHECK(
        vkAllocateDescriptorSets(r->device, &alloc_info, r->descriptor_sets));
}

static void destroy_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkFreeDescriptorSets(r->device, r->descriptor_pool,
                         ARRAY_SIZE(r->descriptor_sets), r->descriptor_sets);
    for (int i = 0; i < ARRAY_SIZE(r->descriptor_sets); i++) {
        r->descriptor_sets[i] = VK_NULL_HANDLE;
    }
}

void pgraph_vk_update_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    ShaderBinding *binding = r->shader_binding;
    bool has_interp_config = binding->interp_fallback &&
                             binding->interp_config != NULL &&
                             binding->interp_config_words != 0;
    uint32_t dummy_config = 0;
    void *config_data = has_interp_config ? binding->interp_config :
                                            &dummy_config;
    VkDeviceSize config_size =
        has_interp_config ?
            (VkDeviceSize)binding->interp_config_words * sizeof(uint32_t) :
            sizeof(dummy_config);

    bool need_uniform_write =
        r->uniforms_changed || r->shader_bindings_changed ||
        !r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset;

    if (!(r->shader_bindings_changed || r->texture_bindings_changed ||
          (r->descriptor_set_index == 0) || need_uniform_write)) {
        return; // Nothing changed
    }

    ShaderUniformLayout *layouts[] = { &binding->vsh.module_info->uniforms,
                                       &binding->psh.module_info->uniforms };
    VkDeviceSize uniform_align =
        r->device_props.limits.minUniformBufferOffsetAlignment;
    VkDeviceSize storage_align =
        r->device_props.limits.minStorageBufferOffsetAlignment;
    VkDeviceSize ubo_buffer_total_size = config_size;
    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        ubo_buffer_total_size += layouts[i]->total_size + 2 * uniform_align;
    }
    ubo_buffer_total_size += 2 * storage_align;

    bool need_descriptor_write_reset =
        (r->descriptor_set_index >= ARRAY_SIZE(r->descriptor_sets));

    if (need_descriptor_write_reset) {
        pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
        need_uniform_write = true;
    }

    if (need_uniform_write &&
        !pgraph_vk_buffer_has_space_for(
            pg, BUFFER_UNIFORM_STAGING, ubo_buffer_total_size,
            MAX(uniform_align, storage_align))) {
        if (r->in_command_buffer || r->command_buffer_fence_pending) {
            pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
        } else {
            r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset = 0;
        }
        need_uniform_write = true;
    }

    VkWriteDescriptorSet descriptor_writes[2 + NV2A_MAX_TEXTURES + 1];

    assert(r->descriptor_set_index < ARRAY_SIZE(r->descriptor_sets));

    if (need_uniform_write) {
        pgraph_vk_ensure_buffer_capacity(pg, BUFFER_UNIFORM_STAGING,
                                         ubo_buffer_total_size);
        for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
            void *data = layouts[i]->allocation;
            VkDeviceSize size = layouts[i]->total_size;
            r->uniform_buffer_offsets[i] = pgraph_vk_append_to_buffer(
                pg, BUFFER_UNIFORM_STAGING, &data, &size, 1, uniform_align);
        }
        VkDeviceSize cfg_size = config_size;
        r->interp_config_offset = pgraph_vk_append_to_buffer(
            pg, BUFFER_UNIFORM_STAGING, &config_data, &cfg_size, 1,
            storage_align);
        r->interp_config_size = cfg_size;

        r->uniforms_changed = false;
    }

    VkDescriptorBufferInfo ubo_buffer_infos[2];
    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        ubo_buffer_infos[i] = (VkDescriptorBufferInfo){
            .buffer = r->storage_buffers[BUFFER_UNIFORM].buffer,
            .offset = r->uniform_buffer_offsets[i],
            .range = layouts[i]->total_size,
        };
        descriptor_writes[i] = (VkWriteDescriptorSet){
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = r->descriptor_sets[r->descriptor_set_index],
            .dstBinding = i == 0 ? VSH_UBO_BINDING : PSH_UBO_BINDING,
            .dstArrayElement = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
            .descriptorCount = 1,
            .pBufferInfo = &ubo_buffer_infos[i],
        };
    }

    VkDescriptorImageInfo image_infos[NV2A_MAX_TEXTURES];
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        image_infos[i] = (VkDescriptorImageInfo){
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = r->texture_bindings[i]->image_view,
            .sampler = r->texture_bindings[i]->sampler,
        };
        descriptor_writes[2 + i] = (VkWriteDescriptorSet){
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = r->descriptor_sets[r->descriptor_set_index],
            .dstBinding = PSH_TEX_BINDING + i,
            .dstArrayElement = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = 1,
            .pImageInfo = &image_infos[i],
        };
    }

    VkDescriptorBufferInfo interp_config_info = {
        .buffer = r->storage_buffers[BUFFER_UNIFORM].buffer,
        .offset = r->interp_config_offset,
        .range = r->interp_config_size,
    };
    descriptor_writes[2 + NV2A_MAX_TEXTURES] = (VkWriteDescriptorSet){
        .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
        .dstSet = r->descriptor_sets[r->descriptor_set_index],
        .dstBinding = INTERP_CFG_BINDING,
        .dstArrayElement = 0,
        .descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
        .descriptorCount = 1,
        .pBufferInfo = &interp_config_info,
    };

    vkUpdateDescriptorSets(r->device, ARRAY_SIZE(descriptor_writes),
                           descriptor_writes, 0, NULL);

    r->descriptor_set_index++;
}

static void update_shader_uniform_locs(ShaderBinding *binding)
{
    for (int i = 0; i < ARRAY_SIZE(binding->vsh.uniform_locs); i++) {
        binding->vsh.uniform_locs[i] = uniform_index(
            &binding->vsh.module_info->uniforms, VshUniformInfo[i].name);
    }

    for (int i = 0; i < ARRAY_SIZE(binding->psh.uniform_locs); i++) {
        binding->psh.uniform_locs[i] = uniform_index(
            &binding->psh.module_info->uniforms, PshUniformInfo[i].name);
    }
}

static ShaderModuleInfo *
get_and_ref_shader_module_for_key(PGRAPHVkState *r,
                                  const ShaderModuleCacheKey *key)
{
    uint64_t hash = fast_hash((void *)key, sizeof(ShaderModuleCacheKey));
    LruNode *node = lru_lookup(&r->shader_module_cache, hash, key);
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    pgraph_vk_ref_shader_module(module->module_info);
    return module->module_info;
}

static void build_shader_module_key(PGRAPHVkState *r,
                                   const ShaderState *state,
                                   VkShaderStageFlagBits kind,
                                   bool need_geometry_shader,
                                   ShaderModuleCacheKey *key)
{
    memset(key, 0, sizeof(*key));
    key->kind = kind;
    switch (kind) {
    case VK_SHADER_STAGE_GEOMETRY_BIT:
        key->geom.state = state->geom;
        key->geom.glsl_opts.vulkan = true;
        break;
    case VK_SHADER_STAGE_VERTEX_BIT:
        key->vsh.state = state->vsh;
        key->vsh.glsl_opts.vulkan = true;
        key->vsh.glsl_opts.prefix_outputs = need_geometry_shader;
        key->vsh.glsl_opts.use_push_constants_for_uniform_attrs =
            r->use_push_constants_for_uniform_attrs;
        key->vsh.glsl_opts.ubo_binding = VSH_UBO_BINDING;
        break;
    case VK_SHADER_STAGE_FRAGMENT_BIT:
        key->psh.state = state->psh;
        key->psh.glsl_opts.vulkan = true;
        key->psh.glsl_opts.texture_component_swizzle =
            !r->image_view_format_swizzle;
        key->psh.glsl_opts.ubo_binding = PSH_UBO_BINDING;
        key->psh.glsl_opts.tex_binding = PSH_TEX_BINDING;
        break;
    default:
        assert(!"Invalid shader module kind");
    }
}

static void shader_cache_entry_init(Lru *lru, LruNode *node, const void *state)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, shader_cache);
    ShaderBinding *binding = container_of(node, ShaderBinding, node);
    memcpy(&binding->state, state, sizeof(ShaderState));

    binding->interp_fallback = false;
    binding->interp_config = NULL;
    binding->interp_config_words = 0;

    NV2A_VK_DPRINTF("cache miss");
    nv2a_profile_inc_counter(NV2A_PROF_SHADER_GEN);

    ShaderModuleCacheKey key;

    bool need_geometry_shader =
        r->enabled_physical_device_features.geometryShader &&
        pgraph_glsl_need_geom(&binding->state.geom);

    if (qatomic_load_acquire(&r->interpreter_available) &&
        pgraph_glsl_interp_can_use(&binding->state)) {
        uint32_t *config = g_new0(uint32_t, PGRAPH_INTERP_CFG_WORDS);
        if (pgraph_glsl_interp_build_config(
                &binding->state, r->use_push_constants_for_uniform_attrs,
                config, PGRAPH_INTERP_CFG_WORDS)) {
            binding->interp_fallback = true;
            binding->interp_config = config;
            binding->interp_config_words = PGRAPH_INTERP_CFG_WORDS;
            binding->geom.module_info = NULL;
            binding->vsh.module_info = r->interp_vsh;
            binding->psh.module_info = r->interp_psh;
            pgraph_vk_ref_shader_module(binding->vsh.module_info);
            pgraph_vk_ref_shader_module(binding->psh.module_info);
            update_shader_uniform_locs(binding);
            return;
        }
        g_free(config);
    }

    if (need_geometry_shader) {
        build_shader_module_key(r, &binding->state,
                                VK_SHADER_STAGE_GEOMETRY_BIT, true, &key);
        binding->geom.module_info = get_and_ref_shader_module_for_key(r, &key);
    } else {
        binding->geom.module_info = NULL;
    }

    build_shader_module_key(r, &binding->state, VK_SHADER_STAGE_VERTEX_BIT,
                            need_geometry_shader, &key);
    binding->vsh.module_info = get_and_ref_shader_module_for_key(r, &key);

    build_shader_module_key(r, &binding->state, VK_SHADER_STAGE_FRAGMENT_BIT,
                            need_geometry_shader, &key);
    binding->psh.module_info = get_and_ref_shader_module_for_key(r, &key);

    update_shader_uniform_locs(binding);
}

VkShaderModule pgraph_vk_prewarm_shader_module(PGRAPHVkState *r,
                                               const ShaderState *state,
                                               VkShaderStageFlagBits stage,
                                               bool need_geometry_shader)
{
    ShaderModuleCacheKey key;
    build_shader_module_key(r, state, stage, need_geometry_shader, &key);

    MString *code;
    switch (key.kind) {
    case VK_SHADER_STAGE_VERTEX_BIT:
        code = pgraph_glsl_gen_vsh(&key.vsh.state, key.vsh.glsl_opts);
        break;
    case VK_SHADER_STAGE_GEOMETRY_BIT:
        code = pgraph_glsl_gen_geom(&key.geom.state, key.geom.glsl_opts);
        break;
    case VK_SHADER_STAGE_FRAGMENT_BIT:
        code = pgraph_glsl_gen_psh(&key.psh.state, key.psh.glsl_opts);
        break;
    default:
        return VK_NULL_HANDLE;
    }

    GByteArray *spirv =
        pgraph_vk_get_spv(r, key.kind, mstring_get_str(code));
    mstring_unref(code);
    if (spirv == NULL) {
        return VK_NULL_HANDLE;
    }

    VkShaderModuleCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
        .codeSize = spirv->len,
        .pCode = (uint32_t *)spirv->data,
    };
    VkShaderModule module = VK_NULL_HANDLE;
    VkResult result =
        vkCreateShaderModule(r->device, &create_info, NULL, &module);
    g_byte_array_unref(spirv);
    return result == VK_SUCCESS ? module : VK_NULL_HANDLE;
}

static void shader_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, shader_cache);
    ShaderBinding *snode = container_of(node, ShaderBinding, node);

    qatomic_inc(&g_nv2a_stats.shader_cache_evictions);

    ShaderModuleInfo *modules[] = {
        snode->vsh.module_info,
        snode->geom.module_info,
        snode->psh.module_info,
    };
    for (int i = 0; i < ARRAY_SIZE(modules); i++) {
        if (modules[i]) {
            pgraph_vk_unref_shader_module(r, modules[i]);
            modules[i] = NULL;
        }
    }
    g_free(snode->interp_config);
    snode->interp_config = NULL;
    snode->interp_config_words = 0;
    snode->interp_fallback = false;
}

static bool shader_cache_entry_compare(Lru *lru, LruNode *node, const void *key)
{
    ShaderBinding *snode = container_of(node, ShaderBinding, node);
    return memcmp(&snode->state, key, sizeof(ShaderState));
}

static void shader_module_cache_entry_init(Lru *lru, LruNode *node,
                                           const void *key)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, shader_module_cache);
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    memcpy(&module->key, key, sizeof(ShaderModuleCacheKey));

    MString *code;

    switch (module->key.kind) {
    case VK_SHADER_STAGE_VERTEX_BIT:
        code = pgraph_glsl_gen_vsh(&module->key.vsh.state,
                                   module->key.vsh.glsl_opts);
        break;
    case VK_SHADER_STAGE_GEOMETRY_BIT:
        code = pgraph_glsl_gen_geom(&module->key.geom.state,
                                    module->key.geom.glsl_opts);
        break;
    case VK_SHADER_STAGE_FRAGMENT_BIT:
        code = pgraph_glsl_gen_psh(&module->key.psh.state,
                                   module->key.psh.glsl_opts);
        break;
    default:
        assert(!"Invalid shader module kind");
        code = NULL;
    }

    module->module_info = pgraph_vk_create_shader_module_from_glsl(
        r, module->key.kind, mstring_get_str(code));
    pgraph_vk_ref_shader_module(module->module_info);
    mstring_unref(code);
}

static void shader_module_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, shader_module_cache);
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    pgraph_vk_unref_shader_module(r, module->module_info);
    module->module_info = NULL;
}

static bool shader_module_cache_entry_compare(Lru *lru, LruNode *node,
                                              const void *key)
{
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    return memcmp(&module->key, key, sizeof(ShaderModuleCacheKey));
}

#ifndef XGRID_SHADER_CACHE_MAX_ENTRIES
#define XGRID_SHADER_CACHE_MAX_ENTRIES (50 * 1024)
#endif
#define SHADER_MODULE_CACHE_INITIAL_SIZE 512

static bool shader_module_cache_grow(Lru *lru)
{
    PGRAPHVkState *r = container_of(lru, PGRAPHVkState, shader_module_cache);
    size_t total = lru->num_used + lru->num_free;
    if (total >= XGRID_SHADER_CACHE_MAX_ENTRIES) {
        return false;
    }

    size_t add = MIN(total ? total : SHADER_MODULE_CACHE_INITIAL_SIZE,
                     XGRID_SHADER_CACHE_MAX_ENTRIES - total);
    ShaderModuleCacheEntry *entries =
        g_malloc0_n(add, sizeof(ShaderModuleCacheEntry));
    assert(entries != NULL);
    g_ptr_array_add(r->shader_module_cache_chunks, entries);
    for (size_t i = 0; i < add; i++) {
        lru_add_free(lru, &entries[i].node);
    }
    return true;
}

static void shader_cache_init(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    const size_t shader_cache_size = 1024;
    lru_init(&r->shader_cache);
    r->shader_cache_entries = g_malloc_n(shader_cache_size, sizeof(ShaderBinding));
    assert(r->shader_cache_entries != NULL);
    for (int i = 0; i < shader_cache_size; i++) {
        lru_add_free(&r->shader_cache, &r->shader_cache_entries[i].node);
    }
    r->shader_cache.init_node = shader_cache_entry_init;
    r->shader_cache.compare_nodes = shader_cache_entry_compare;
    r->shader_cache.post_node_evict = shader_cache_entry_post_evict;

    lru_init(&r->shader_module_cache);
    r->shader_module_cache_chunks =
        g_ptr_array_new_with_free_func(g_free);
    r->shader_module_cache.init_node = shader_module_cache_entry_init;
    r->shader_module_cache.compare_nodes = shader_module_cache_entry_compare;
    r->shader_module_cache.post_node_evict =
        shader_module_cache_entry_post_evict;
    r->shader_module_cache.grow = shader_module_cache_grow;
    assert(shader_module_cache_grow(&r->shader_module_cache));
}

static void shader_cache_finalize(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    lru_flush(&r->shader_cache);
    g_free(r->shader_cache_entries);
    r->shader_cache_entries = NULL;

    lru_flush(&r->shader_module_cache);
    g_ptr_array_free(r->shader_module_cache_chunks, true);
    r->shader_module_cache_chunks = NULL;
}

static bool shader_cache_contains(PGRAPHVkState *r, uint64_t hash,
                                   const ShaderState *state)
{
    unsigned int bin = lru_hash_to_bin(&r->shader_cache, hash);
    LruNode *iter;

    QTAILQ_FOREACH(iter, &r->shader_cache.bins[bin], next_bin) {
        if (iter->hash == hash &&
            !r->shader_cache.compare_nodes(&r->shader_cache, iter, state)) {
            return true;
        }
    }

    return false;
}

static ShaderBinding *get_shader_binding_for_state(PGRAPHVkState *r,
                                                   const ShaderState *state)
{
    uint64_t hash = fast_hash((void *)state, sizeof(*state));
    bool hit = shader_cache_contains(r, hash, state);
    LruNode *node = lru_lookup(&r->shader_cache, hash, state);
    ShaderBinding *binding = container_of(node, ShaderBinding, node);
    if (hit) {
        qatomic_inc(&g_nv2a_stats.shader_cache_hits);
    } else {
        qatomic_inc(&g_nv2a_stats.shader_cache_misses);
    }
    NV2A_VK_DPRINTF("shader state hash: %016" PRIx64 " %p", hash, binding);
    return binding;
}

static void apply_uniform_updates(ShaderUniformLayout *layout,
                                  const UniformInfo *info, int *locs,
                                  void *values, size_t count)
{
    for (int i = 0; i < count; i++) {
        if (locs[i] != -1) {
            uniform_copy(layout, locs[i], (char*)values + info[i].val_offs,
                         4, (info[i].size * info[i].count) / 4);
        }
    }
}

// FIXME: Dirty tracking
static void update_shader_uniforms(PGRAPHState *pg)
{
    NV2A_VK_DGROUP_BEGIN("%s", __func__);

    PGRAPHVkState *r = pg->vk_renderer_state;
    nv2a_profile_inc_counter(NV2A_PROF_SHADER_BIND);

    assert(r->shader_binding);
    ShaderBinding *binding = r->shader_binding;
    ShaderUniformLayout *layouts[] = { &binding->vsh.module_info->uniforms,
                                       &binding->psh.module_info->uniforms };

    VshUniformValues vsh_values;
    memset(&vsh_values, 0, sizeof(vsh_values));
    pgraph_glsl_set_vsh_uniform_values(pg, &binding->state.vsh,
                                  binding->vsh.uniform_locs, &vsh_values);
    apply_uniform_updates(&binding->vsh.module_info->uniforms, VshUniformInfo,
                          binding->vsh.uniform_locs, &vsh_values,
                          VshUniform__COUNT);

    PshUniformValues psh_values;
    memset(&psh_values, 0, sizeof(psh_values));
    pgraph_glsl_set_psh_uniform_values(pg, binding->psh.uniform_locs,
                                       &psh_values);
    for (int i = 0; i < 4; i++) {
        assert(r->texture_bindings[i] != NULL);
        float scale = r->texture_bindings[i]->key.scale;

        BasicColorFormatInfo f_basic =
            kelvin_color_format_info_map[pg->vk_renderer_state
                                             ->texture_bindings[i]
                                             ->key.state.color_format];
        if (!f_basic.linear) {
            scale = 1.0;
        }

        psh_values.texScale[i] = scale;
    }
    apply_uniform_updates(&binding->psh.module_info->uniforms, PshUniformInfo,
                          binding->psh.uniform_locs, &psh_values,
                          PshUniform__COUNT);

    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        uint64_t hash =
            fast_hash(layouts[i]->allocation, layouts[i]->total_size);
        r->uniforms_changed |= (hash != r->uniform_buffer_hashes[i]);
        r->uniform_buffer_hashes[i] = hash;
    }

    nv2a_profile_inc_counter(r->uniforms_changed ?
                                 NV2A_PROF_SHADER_UBO_DIRTY :
                                 NV2A_PROF_SHADER_UBO_NOTDIRTY);

    NV2A_VK_DGROUP_END();
}

static uint8_t vk_component_swizzle_source(VkComponentSwizzle component,
                                           uint8_t identity)
{
    switch (component) {
    case VK_COMPONENT_SWIZZLE_IDENTITY:
        return identity;
    case VK_COMPONENT_SWIZZLE_R:
        return PSH_TEX_SWIZZLE_R;
    case VK_COMPONENT_SWIZZLE_G:
        return PSH_TEX_SWIZZLE_G;
    case VK_COMPONENT_SWIZZLE_B:
        return PSH_TEX_SWIZZLE_B;
    case VK_COMPONENT_SWIZZLE_A:
        return PSH_TEX_SWIZZLE_A;
    case VK_COMPONENT_SWIZZLE_ONE:
        return PSH_TEX_SWIZZLE_ONE;
    case VK_COMPONENT_SWIZZLE_ZERO:
        return PSH_TEX_SWIZZLE_ZERO;
    default:
        return identity;
    }
}

/*
 * The portability subset can report image-view component swizzling as
 * unsupported. Copy the image-view mapping into the shader state so the
 * generated pixel shader can apply it after each texture fetch.
 */
static void apply_texture_component_swizzles(PGRAPHState *pg, PshState *psh)
{
    for (int i = 0; i < 4; i++) {
        uint32_t tex_fmt = pgraph_reg_r(pg, NV_PGRAPH_TEXFMT0 + i * 4);
        unsigned int color_format =
            GET_MASK(tex_fmt, NV_PGRAPH_TEXFMT0_COLOR);
        VkColorFormatInfo vkf = kelvin_color_format_vk_map[color_format];

        psh->tex_swizzle[i][0] =
            vk_component_swizzle_source(vkf.component_map.r,
                                        PSH_TEX_SWIZZLE_R);
        psh->tex_swizzle[i][1] =
            vk_component_swizzle_source(vkf.component_map.g,
                                        PSH_TEX_SWIZZLE_G);
        psh->tex_swizzle[i][2] =
            vk_component_swizzle_source(vkf.component_map.b,
                                        PSH_TEX_SWIZZLE_B);
        psh->tex_swizzle[i][3] =
            vk_component_swizzle_source(vkf.component_map.a,
                                        PSH_TEX_SWIZZLE_A);
    }
}

void pgraph_vk_bind_shaders(PGRAPHState *pg)
{
    NV2A_VK_DGROUP_BEGIN("%s", __func__);

    PGRAPHVkState *r = pg->vk_renderer_state;

    r->shader_bindings_changed = false;

    if (!r->shader_binding ||
        pgraph_glsl_check_shader_state_dirty(pg, &r->shader_binding->state)) {
        ShaderState new_state = pgraph_glsl_get_shader_state(pg);
        if (!r->image_view_format_swizzle) {
            apply_texture_component_swizzles(pg, &new_state.psh);
        }
        if (!r->shader_binding || memcmp(&r->shader_binding->state, &new_state,
                                         sizeof(ShaderState))) {
            r->shader_binding = get_shader_binding_for_state(r, &new_state);
            r->shader_bindings_changed = true;
        }
    } else {
        nv2a_profile_inc_counter(NV2A_PROF_SHADER_BIND_NOTDIRTY);
    }

    update_shader_uniforms(pg);

    NV2A_VK_DGROUP_END();
}

void pgraph_vk_build_interpreter_shaders(PGRAPHVkState *r)
{
    if (qatomic_load_acquire(&r->interpreter_available)) {
        return;
    }
    if (pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_INTERP)) {
        return;
    }
    if (!(r->extended_dynamic_state && r->vertex_input_dynamic_state &&
          r->graphics_pipeline_library)) {
        return;
    }

    GenInterpGlslOptions opts = {
        .smooth_shading = true,
        .use_push_constants = r->use_push_constants_for_uniform_attrs,
        .vsh_ubo_binding = VSH_UBO_BINDING,
        .psh_ubo_binding = PSH_UBO_BINDING,
        .psh_tex_binding = PSH_TEX_BINDING,
        .config_binding = INTERP_CFG_BINDING,
    };

    MString *vsh_code = pgraph_glsl_gen_interp_vsh(&opts);
    ShaderModuleInfo *vsh = pgraph_vk_create_shader_module_from_glsl(
        r, VK_SHADER_STAGE_VERTEX_BIT, mstring_get_str(vsh_code));
    mstring_unref(vsh_code);

    MString *psh_code = pgraph_glsl_gen_interp_psh(&opts);
    ShaderModuleInfo *psh = pgraph_vk_create_shader_module_from_glsl(
        r, VK_SHADER_STAGE_FRAGMENT_BIT, mstring_get_str(psh_code));
    mstring_unref(psh_code);

    if (!vsh || !psh) {
        if (vsh) {
            pgraph_vk_destroy_shader_module(r, vsh);
        }
        if (psh) {
            pgraph_vk_destroy_shader_module(r, psh);
        }
        return;
    }

    pgraph_vk_ref_shader_module(vsh);
    pgraph_vk_ref_shader_module(psh);
    r->interp_vsh = vsh;
    r->interp_psh = psh;
    qatomic_store_release(&r->interpreter_available, 1);
}

static void finalize_interpreter_shaders(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (r->interp_vsh) {
        pgraph_vk_unref_shader_module(r, r->interp_vsh);
        r->interp_vsh = NULL;
    }
    if (r->interp_psh) {
        pgraph_vk_unref_shader_module(r, r->interp_psh);
        r->interp_psh = NULL;
    }
    qatomic_store_release(&r->interpreter_available, 0);
}

void pgraph_vk_init_shaders(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    r->interpreter_available = 0;
    r->interp_vsh = NULL;
    r->interp_psh = NULL;

    if (pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_INTERP)) {
        fprintf(stderr,
                "Vulkan: hybrid interpreter disabled (quirk no_interp)\n");
    }

    pgraph_vk_init_glsl_compiler();
    pgraph_vk_cache_writer_start();
    create_descriptor_pool(pg);
    create_descriptor_set_layout(pg);
    create_descriptor_sets(pg);
    shader_cache_init(pg);

    r->use_push_constants_for_uniform_attrs =
        (r->device_props.limits.maxPushConstantsSize >=
         MAX_UNIFORM_ATTR_VALUES_SIZE);
}

void pgraph_vk_finalize_shaders(PGRAPHState *pg)
{
    pgraph_vk_cache_writer_stop();
    shader_cache_finalize(pg);
    finalize_interpreter_shaders(pg);
    destroy_descriptor_sets(pg);
    destroy_descriptor_set_layout(pg);
    destroy_descriptor_pool(pg);
    pgraph_vk_finalize_glsl_compiler();
}
