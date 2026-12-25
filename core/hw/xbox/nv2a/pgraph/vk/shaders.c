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

#define PGRAPH_VK_DESCRIPTOR_CHUNK_SETS 1024

static void create_descriptor_pool_chunk(PGRAPHState *pg,
                                         unsigned int num_sets)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorPoolSize pool_sizes[] = {
        {
            .type = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC,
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
        .maxSets = num_sets,
    };
    VkDescriptorPool pool;
    VK_CHECK(vkCreateDescriptorPool(r->device, &pool_info, NULL, &pool));
    g_array_append_val(r->descriptor_pools, pool);

    VkDescriptorSetLayout *layouts =
        g_new(VkDescriptorSetLayout, num_sets);
    for (unsigned int i = 0; i < num_sets; i++) {
        layouts[i] = r->descriptor_set_layout;
    }
    VkDescriptorSet *sets = g_new0(VkDescriptorSet, num_sets);
    VkDescriptorSetAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
        .descriptorPool = pool,
        .descriptorSetCount = num_sets,
        .pSetLayouts = layouts,
    };
    VK_CHECK(vkAllocateDescriptorSets(r->device, &alloc_info, sets));
    g_array_append_vals(r->descriptor_sets, sets, num_sets);
    g_free(sets);
    g_free(layouts);
}

static void ensure_descriptor_set_capacity(PGRAPHState *pg,
                                           unsigned int needed)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    while (r->descriptor_sets->len < needed) {
        unsigned int add = r->descriptor_sets->len
                               ? (unsigned int)r->descriptor_sets->len
                               : PGRAPH_VK_DESCRIPTOR_CHUNK_SETS;
        create_descriptor_pool_chunk(pg, add);
    }
}

static void create_descriptor_set_layout(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorSetLayoutBinding bindings[3 + NV2A_MAX_TEXTURES];

    bindings[0] = (VkDescriptorSetLayoutBinding){
        .binding = VSH_UBO_BINDING,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC,
        .stageFlags = VK_SHADER_STAGE_VERTEX_BIT,
    };
    bindings[1] = (VkDescriptorSetLayoutBinding){
        .binding = PSH_UBO_BINDING,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC,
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

    r->descriptor_pools =
        g_array_new(false, false, sizeof(VkDescriptorPool));
    r->descriptor_sets =
        g_array_new(false, false, sizeof(VkDescriptorSet));
    ensure_descriptor_set_capacity(pg, PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
}

static void destroy_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    for (guint i = 0; i < r->descriptor_pools->len; i++) {
        VkDescriptorPool pool =
            g_array_index(r->descriptor_pools, VkDescriptorPool, i);
        if (pool != VK_NULL_HANDLE) {
            vkDestroyDescriptorPool(r->device, pool, NULL);
        }
    }
    g_array_free(r->descriptor_pools, true);
    g_array_free(r->descriptor_sets, true);
    r->descriptor_pools = NULL;
    r->descriptor_sets = NULL;
    r->descriptor_set_index = 0;
}

static void write_descriptor_set(PGRAPHState *pg, VkDescriptorSet set,
                                 ShaderUniformLayout *vsh_layout,
                                 ShaderUniformLayout *psh_layout)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    ShaderUniformLayout *layouts[] = { vsh_layout, psh_layout };
    VkDescriptorBufferInfo ubo_buffer_infos[2];
    VkDescriptorImageInfo image_infos[NV2A_MAX_TEXTURES];
    VkDescriptorBufferInfo interp_config_info = {
        .buffer = r->storage_buffers[BUFFER_UNIFORM].buffer,
        .offset = r->interp_config_offset,
        .range = r->interp_config_size,
    };
    VkWriteDescriptorSet descriptor_writes[2 + NV2A_MAX_TEXTURES + 1];

    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        ubo_buffer_infos[i] = (VkDescriptorBufferInfo){
            .buffer = r->storage_buffers[BUFFER_UNIFORM].buffer,
            .offset = 0,
            .range = layouts[i]->total_size,
        };
        descriptor_writes[i] = (VkWriteDescriptorSet){
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = set,
            .dstBinding = i == 0 ? VSH_UBO_BINDING : PSH_UBO_BINDING,
            .dstArrayElement = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC,
            .descriptorCount = 1,
            .pBufferInfo = &ubo_buffer_infos[i],
        };
    }

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        VkImageView image_view = r->texture_bindings[i]->image_view;
        VkSampler sampler = r->texture_bindings[i]->sampler;
        image_infos[i] = (VkDescriptorImageInfo){
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = image_view,
            .sampler = sampler,
        };
        descriptor_writes[2 + i] = (VkWriteDescriptorSet){
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = set,
            .dstBinding = PSH_TEX_BINDING + i,
            .dstArrayElement = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = 1,
            .pImageInfo = &image_infos[i],
        };
    }

    descriptor_writes[2 + NV2A_MAX_TEXTURES] = (VkWriteDescriptorSet){
        .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
        .dstSet = set,
        .dstBinding = INTERP_CFG_BINDING,
        .dstArrayElement = 0,
        .descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
        .descriptorCount = 1,
        .pBufferInfo = &interp_config_info,
    };

    vkUpdateDescriptorSets(r->device, ARRAY_SIZE(descriptor_writes),
                           descriptor_writes, 0, NULL);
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

    ShaderUniformLayout *layouts[] = {
        &binding->vsh.module_info->uniforms,
        &binding->psh.module_info->uniforms,
    };
    VkDeviceSize uniform_align =
        r->device_props.limits.minUniformBufferOffsetAlignment;
    VkDeviceSize storage_align =
        r->device_props.limits.minStorageBufferOffsetAlignment;
    StorageBuffer *staging = &r->storage_buffers[BUFFER_UNIFORM_STAGING];

    bool new_command = (r->descriptor_set_index == 0) ||
                       (staging->buffer_offset == 0);
    bool need_descriptor_set = new_command || r->shader_bindings_changed ||
                               r->texture_bindings_changed;
    bool upload_stage[2] = {
        new_command || r->uniform_stage_changed[0],
        new_command || r->uniform_stage_changed[1],
    };
    bool upload_config = new_command || r->shader_bindings_changed;

    if (!need_descriptor_set && !upload_stage[0] && !upload_stage[1] &&
        !upload_config) {
        return;
    }

    VkDeviceSize needed = staging->buffer_offset;
    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        if (upload_stage[i]) {
            needed = ROUND_UP(needed, uniform_align);
            needed += layouts[i]->total_size;
        }
    }
    if (upload_config) {
        needed = ROUND_UP(needed, storage_align);
        needed += config_size;
    }

    if (needed > staging->buffer_size) {
        /*
         * The uniform staging ring is full. Retire the current command
         * buffer only here (a rare space limit), or reset the ring directly
         * when no submission owns it, then populate a fresh slice.
         */
        if (r->in_command_buffer || r->command_buffer_fence_pending) {
            pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
        } else {
            staging->buffer_offset = 0;
        }
        if (!r->in_command_buffer && !r->command_buffer_fence_pending) {
            r->descriptor_set_index = 0;
        }
        new_command = true;
        need_descriptor_set = true;
        upload_stage[0] = true;
        upload_stage[1] = true;
        upload_config = true;
        needed = 0;
        for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
            needed = ROUND_UP(needed, uniform_align);
            needed += layouts[i]->total_size;
        }
        needed = ROUND_UP(needed, storage_align);
        needed += config_size;
    }

    pgraph_vk_ensure_buffer_capacity(pg, BUFFER_UNIFORM_STAGING, needed);

    for (int i = 0; i < ARRAY_SIZE(layouts); i++) {
        if (!upload_stage[i]) {
            continue;
        }
        if (layouts[i]->total_size > 0) {
            void *data = layouts[i]->allocation;
            VkDeviceSize size = layouts[i]->total_size;
            r->uniform_buffer_offsets[i] =
                pgraph_vk_append_to_buffer(pg, BUFFER_UNIFORM_STAGING, &data,
                                           &size, 1, uniform_align);
        } else {
            r->uniform_buffer_offsets[i] = 0;
        }
    }
    if (upload_config) {
        VkDeviceSize cfg_size = config_size;
        r->interp_config_offset = pgraph_vk_append_to_buffer(
            pg, BUFFER_UNIFORM_STAGING, &config_data, &cfg_size, 1,
            storage_align);
        r->interp_config_size = cfg_size;
    }
    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;

    if (need_descriptor_set) {
        ensure_descriptor_set_capacity(pg, r->descriptor_set_index + 1);
        assert(r->descriptor_set_index < (int)r->descriptor_sets->len);
        VkDescriptorSet set = g_array_index(
            r->descriptor_sets, VkDescriptorSet, r->descriptor_set_index);
        write_descriptor_set(pg, set, layouts[0], layouts[1]);
        r->descriptor_set_index++;
    }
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
                                               bool need_geometry_shader,
                                               bool background)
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

    uint64_t source_hash = fast_hash((void *)&key, sizeof(key));
    GByteArray *spirv =
        pgraph_vk_get_spv_keyed(r, key.kind, mstring_get_str(code),
                                source_hash, background);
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
    if (r->uniform_cache_binding == snode) {
        r->uniform_cache_valid = false;
        r->uniform_cache_binding = NULL;
        r->uniform_cache_hash = 0;
    }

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

    module->module_info = pgraph_vk_create_shader_module_from_glsl_keyed(
        r, module->key.kind, mstring_get_str(code), node->hash, false);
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

G_STATIC_ASSERT(sizeof(((PGRAPHState *)0)->surface_binding_dim) ==
                sizeof(((PGRAPHVkState *)0)->uniform_cache_binding_dim));

#define VSH_UNIFORM_DIRTY(uniform) (1u << (uniform))
#define PSH_UNIFORM_DIRTY(uniform) (1u << (uniform))
G_STATIC_ASSERT(VshUniform__COUNT <= 32);
G_STATIC_ASSERT(PshUniform__COUNT <= 32);

static bool dirty_reg_range(PGRAPHState *pg, unsigned int base,
                            unsigned int stride, unsigned int count)
{
    for (unsigned int i = 0; i < count; i++) {
        if (pgraph_is_reg_dirty(pg, base + i * stride)) {
            return true;
        }
    }
    return false;
}

static uint32_t vsh_uniform_used_mask(const ShaderBinding *binding)
{
    uint32_t mask = 0;
    for (int i = 0; i < VshUniform__COUNT; i++) {
        if (binding->vsh.uniform_locs[i] != -1) {
            mask |= VSH_UNIFORM_DIRTY(i);
        }
    }
    return mask;
}

static uint32_t psh_uniform_used_mask(const ShaderBinding *binding)
{
    uint32_t mask = 0;
    for (int i = 0; i < PshUniform__COUNT; i++) {
        if (binding->psh.uniform_locs[i] != -1) {
            mask |= PSH_UNIFORM_DIRTY(i);
        }
    }
    return mask;
}

static bool inline_values_differ(PGRAPHState *pg, const VshState *state,
                                 const VshUniformValues *values)
{
    int idx = 0;
    for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
        if (!(state->uniform_attrs & (1u << i))) {
            continue;
        }
        if (memcmp(pg->vertex_attributes[i].inline_value,
                   values->inlineValue[idx], 4 * sizeof(float)) != 0) {
            return true;
        }
        idx++;
    }
    return false;
}

static bool texture_scales_differ(const PGRAPHVkState *r,
                                  float scales[NV2A_MAX_TEXTURES])
{
    bool changed = false;
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        assert(r->texture_bindings[i] != NULL);
        float scale = r->texture_bindings[i]->key.scale;
        BasicColorFormatInfo f_basic =
            kelvin_color_format_info_map[r->texture_bindings[i]
                                             ->key.state.color_format];
        if (!f_basic.linear) {
            scale = 1.0f;
        }
        scales[i] = scale;
        if (memcmp(&scale, &r->psh_uniform_values.texScale[i],
                   sizeof(scale)) != 0) {
            changed = true;
        }
    }
    return changed;
}

static uint32_t vsh_uniform_dirty_mask(PGRAPHState *pg, PGRAPHVkState *r,
                                       const ShaderBinding *binding,
                                       uint32_t used)
{
    uint32_t dirty = 0;
    const VshUniformValues *cache = &r->vsh_uniform_values;

    if ((used & VSH_UNIFORM_DIRTY(VshUniform_c)) &&
        memcmp(pg->vsh_constants, cache->c, sizeof(pg->vsh_constants)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_c);
    }

    if (used & VSH_UNIFORM_DIRTY(VshUniform_clipRange)) {
        float clip[4];
        pgraph_glsl_set_clip_range_uniform_value(pg, clip);
        if (memcmp(clip, cache->clipRange[0], sizeof(clip)) != 0) {
            dirty |= VSH_UNIFORM_DIRTY(VshUniform_clipRange);
        }
    }

    if (used & VSH_UNIFORM_DIRTY(VshUniform_fogParam)) {
        uint32_t param_0 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM0);
        uint32_t param_1 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM1);
        float fog[2];
        memcpy(&fog[0], &param_0, sizeof(float));
        memcpy(&fog[1], &param_1, sizeof(float));
        if (memcmp(fog, cache->fogParam[0], sizeof(fog)) != 0) {
            dirty |= VSH_UNIFORM_DIRTY(VshUniform_fogParam);
        }
    }

    if ((used & VSH_UNIFORM_DIRTY(VshUniform_inlineValue)) &&
        inline_values_differ(pg, &binding->state.vsh, cache)) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_inlineValue);
    }

    if ((used & VSH_UNIFORM_DIRTY(VshUniform_lightInfiniteDirection)) &&
        memcmp(pg->light_infinite_direction,
               cache->lightInfiniteDirection,
               sizeof(pg->light_infinite_direction)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_lightInfiniteDirection);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_lightInfiniteHalfVector)) &&
        memcmp(pg->light_infinite_half_vector, cache->lightInfiniteHalfVector,
               sizeof(pg->light_infinite_half_vector)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_lightInfiniteHalfVector);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_lightLocalAttenuation)) &&
        memcmp(pg->light_local_attenuation, cache->lightLocalAttenuation,
               sizeof(pg->light_local_attenuation)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_lightLocalAttenuation);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_lightLocalPosition)) &&
        memcmp(pg->light_local_position, cache->lightLocalPosition,
               sizeof(pg->light_local_position)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_lightLocalPosition);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_ltc1)) &&
        memcmp(pg->ltc1, cache->ltc1, sizeof(pg->ltc1)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_ltc1);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_ltctxa)) &&
        memcmp(pg->ltctxa, cache->ltctxa, sizeof(pg->ltctxa)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_ltctxa);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_ltctxb)) &&
        memcmp(pg->ltctxb, cache->ltctxb, sizeof(pg->ltctxb)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_ltctxb);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_pointParams)) &&
        memcmp(pg->point_params, cache->pointParams,
               sizeof(pg->point_params)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_pointParams);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_specularParams)) &&
        memcmp(pg->specular_params, cache->specularParams[0],
               sizeof(vec3)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_specularParams);
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_specularParamsBack)) &&
        memcmp(pg->specular_params_back, cache->specularParamsBack[0],
               sizeof(vec3)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_specularParamsBack);
    }
    if (used & VSH_UNIFORM_DIRTY(VshUniform_surfaceSize)) {
        unsigned int aa_width = 1, aa_height = 1;
        pgraph_apply_anti_aliasing_factor(pg, &aa_width, &aa_height);
        float size[2] = {
            (float)pg->surface_binding_dim.width / aa_width,
            (float)pg->surface_binding_dim.height / aa_height,
        };
        if (memcmp(size, cache->surfaceSize[0], sizeof(size)) != 0) {
            dirty |= VSH_UNIFORM_DIRTY(VshUniform_surfaceSize);
        }
    }
    if ((used & VSH_UNIFORM_DIRTY(VshUniform_vshCarryFog)) &&
        memcmp(pg->vsh_carry_fog, cache->vshCarryFog,
               sizeof(pg->vsh_carry_fog)) != 0) {
        dirty |= VSH_UNIFORM_DIRTY(VshUniform_vshCarryFog);
    }

    return dirty;
}

static uint32_t psh_uniform_dirty_mask(PGRAPHState *pg, PGRAPHVkState *r,
                                       bool surface_changed, uint32_t used)
{
    uint32_t dirty = 0;
    const PshUniformValues *cache = &r->psh_uniform_values;

    if (used & PSH_UNIFORM_DIRTY(PshUniform_consts)) {
        bool changed =
            dirty_reg_range(pg, NV_PGRAPH_COMBINEFACTOR0, 4, 8) ||
            dirty_reg_range(pg, NV_PGRAPH_COMBINEFACTOR1, 4, 8) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SPECFOGFACTOR0) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SPECFOGFACTOR1);
        if (changed) {
            dirty |= PSH_UNIFORM_DIRTY(PshUniform_consts);
        }
    }

    if ((used & PSH_UNIFORM_DIRTY(PshUniform_alphaRef)) &&
        pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_0)) {
        dirty |= PSH_UNIFORM_DIRTY(PshUniform_alphaRef);
    }

    if (used & PSH_UNIFORM_DIRTY(PshUniform_borderColor)) {
        bool changed = dirty_reg_range(pg, NV_PGRAPH_TEXFMT0, 4, 4) ||
                       dirty_reg_range(pg, NV_PGRAPH_BORDERCOLOR0, 4, 4);
        if (changed) {
            dirty |= PSH_UNIFORM_DIRTY(PshUniform_borderColor);
        }
    }

    if (used & PSH_UNIFORM_DIRTY(PshUniform_bumpMat)) {
        for (int i = 0; i < 3; i++) {
            unsigned int offset = i * 4;
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT00 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT01 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT10 + offset) ||
                pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPMAT11 + offset)) {
                dirty |= PSH_UNIFORM_DIRTY(PshUniform_bumpMat);
                break;
            }
        }
    }
    if (used & PSH_UNIFORM_DIRTY(PshUniform_bumpOffset)) {
        for (int i = 0; i < 3; i++) {
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPOFFSET1 + i * 4)) {
                dirty |= PSH_UNIFORM_DIRTY(PshUniform_bumpOffset);
                break;
            }
        }
    }
    if (used & PSH_UNIFORM_DIRTY(PshUniform_bumpScale)) {
        for (int i = 0; i < 3; i++) {
            if (pgraph_is_reg_dirty(pg, NV_PGRAPH_BUMPSCALE1 + i * 4)) {
                dirty |= PSH_UNIFORM_DIRTY(PshUniform_bumpScale);
                break;
            }
        }
    }

    if (used & PSH_UNIFORM_DIRTY(PshUniform_clipRange)) {
        float clip[4];
        pgraph_glsl_set_clip_range_uniform_value(pg, clip);
        if (memcmp(clip, cache->clipRange[0], sizeof(clip)) != 0) {
            dirty |= PSH_UNIFORM_DIRTY(PshUniform_clipRange);
        }
    }

    if (used & PSH_UNIFORM_DIRTY(PshUniform_clipRegion)) {
        bool changed =
            surface_changed ||
            dirty_reg_range(pg, NV_PGRAPH_WINDOWCLIPX0, 4, 8) ||
            dirty_reg_range(pg, NV_PGRAPH_WINDOWCLIPY0, 4, 8);
        if (changed) {
            dirty |= PSH_UNIFORM_DIRTY(PshUniform_clipRegion);
        }
    }

    if ((used & PSH_UNIFORM_DIRTY(PshUniform_colorKey)) &&
        dirty_reg_range(pg, NV_PGRAPH_COLORKEYCOLOR0, 4, 4)) {
        dirty |= PSH_UNIFORM_DIRTY(PshUniform_colorKey);
    }

    if ((used & PSH_UNIFORM_DIRTY(PshUniform_colorKeyMask)) &&
        dirty_reg_range(pg, NV_PGRAPH_TEXFMT0, 4, 4)) {
        dirty |= PSH_UNIFORM_DIRTY(PshUniform_colorKeyMask);
    }

    if (used & (PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                PSH_UNIFORM_DIRTY(PshUniform_depthOffset))) {
        bool changed =
            surface_changed ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_0) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_SETUPRASTER) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_ZOFFSETBIAS) ||
            pgraph_is_reg_dirty(pg, NV_PGRAPH_ZOFFSETFACTOR);
        if (changed) {
            dirty |= used & (PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                             PSH_UNIFORM_DIRTY(PshUniform_depthOffset));
        }
    }

    if ((used & PSH_UNIFORM_DIRTY(PshUniform_fogColor)) &&
        pgraph_is_reg_dirty(pg, NV_PGRAPH_FOGCOLOR)) {
        dirty |= PSH_UNIFORM_DIRTY(PshUniform_fogColor);
    }

    if ((used & PSH_UNIFORM_DIRTY(PshUniform_surfaceScale)) &&
        surface_changed) {
        dirty |= PSH_UNIFORM_DIRTY(PshUniform_surfaceScale);
    }

    if (used & PSH_UNIFORM_DIRTY(PshUniform_texScale)) {
        float scales[NV2A_MAX_TEXTURES];
        if (texture_scales_differ(r, scales)) {
            dirty |= PSH_UNIFORM_DIRTY(PshUniform_texScale);
        }
    }

    return dirty;
}

static bool apply_uniforms_to_layout(ShaderUniformLayout *layout,
                                     const UniformInfo *info, int *locs,
                                     void *values, uint32_t mask,
                                     size_t count)
{
    bool changed = false;
    for (int i = 0; i < count; i++) {
        if (!(mask & (1u << i)) || locs[i] == -1) {
            continue;
        }
        uniform_copy(layout, locs[i], (char *)values + info[i].val_offs, 4,
                     (info[i].size * info[i].count) / 4);
        changed = true;
    }
    return changed;
}

static void update_shader_uniforms(PGRAPHState *pg)
{
    NV2A_VK_DGROUP_BEGIN("%s", __func__);

    PGRAPHVkState *r = pg->vk_renderer_state;
    nv2a_profile_inc_counter(NV2A_PROF_SHADER_BIND);

    assert(r->shader_binding);
    ShaderBinding *binding = r->shader_binding;
    ShaderUniformLayout *vsh_layout = &binding->vsh.module_info->uniforms;
    ShaderUniformLayout *psh_layout = &binding->psh.module_info->uniforms;

    uint32_t used_vsh = vsh_uniform_used_mask(binding);
    uint32_t used_psh = psh_uniform_used_mask(binding);
    bool cache_valid = r->uniform_cache_valid &&
                       r->uniform_cache_binding == binding &&
                       r->uniform_cache_hash == binding->node.hash;
    uint32_t dirty_vsh = 0;
    uint32_t dirty_psh = 0;
    bool surface_changed = false;

    if (!cache_valid) {
        memset(&r->vsh_uniform_values, 0, sizeof(r->vsh_uniform_values));
        memset(&r->psh_uniform_values, 0, sizeof(r->psh_uniform_values));
        dirty_vsh = used_vsh;
        dirty_psh = used_psh;
    } else {
        surface_changed =
            memcmp(&pg->surface_shape, &r->uniform_cache_surface_shape,
                   sizeof(pg->surface_shape)) != 0 ||
            memcmp(&pg->surface_binding_dim, r->uniform_cache_binding_dim,
                   sizeof(pg->surface_binding_dim)) != 0 ||
            pg->surface_scale_factor != r->uniform_cache_surface_scale ||
            pg->primitive_mode != r->uniform_cache_primitive_mode;
        dirty_vsh = vsh_uniform_dirty_mask(pg, r, binding, used_vsh);
        dirty_psh =
            psh_uniform_dirty_mask(pg, r, surface_changed, used_psh);
    }

    if (dirty_vsh != 0) {
        VshUniformLocs locs;
        for (int i = 0; i < VshUniform__COUNT; i++) {
            locs[i] = (dirty_vsh & VSH_UNIFORM_DIRTY(i)) ?
                          binding->vsh.uniform_locs[i] :
                          -1;
        }
        pgraph_glsl_set_vsh_uniform_values(pg, &binding->state.vsh, locs,
                                           &r->vsh_uniform_values);
        if (apply_uniforms_to_layout(vsh_layout, VshUniformInfo,
                                     binding->vsh.uniform_locs,
                                     &r->vsh_uniform_values, dirty_vsh,
                                     VshUniform__COUNT)) {
            r->uniform_stage_changed[0] = true;
        }
    }

    if (dirty_psh != 0) {
        PshUniformLocs locs;
        for (int i = 0; i < PshUniform__COUNT; i++) {
            locs[i] = (dirty_psh & PSH_UNIFORM_DIRTY(i)) ?
                          binding->psh.uniform_locs[i] :
                          -1;
        }
        pgraph_glsl_set_psh_uniform_values(pg, locs,
                                           &r->psh_uniform_values);
        if (dirty_psh & PSH_UNIFORM_DIRTY(PshUniform_texScale)) {
            float scales[NV2A_MAX_TEXTURES];
            texture_scales_differ(r, scales);
            memcpy(r->psh_uniform_values.texScale, scales, sizeof(scales));
        }
        if (apply_uniforms_to_layout(psh_layout, PshUniformInfo,
                                     binding->psh.uniform_locs,
                                     &r->psh_uniform_values, dirty_psh,
                                     PshUniform__COUNT)) {
            r->uniform_stage_changed[1] = true;
        }
    }

    r->uniform_cache_valid = true;
    r->uniform_cache_binding = binding;
    r->uniform_cache_hash = binding->node.hash;
    r->uniform_cache_surface_shape = pg->surface_shape;
    memcpy(r->uniform_cache_binding_dim, &pg->surface_binding_dim,
           sizeof(r->uniform_cache_binding_dim));
    r->uniform_cache_surface_scale = pg->surface_scale_factor;
    r->uniform_cache_primitive_mode = pg->primitive_mode;

    nv2a_profile_inc_counter((dirty_vsh || dirty_psh) ?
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

void pgraph_vk_post_load(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    /*
     * A snapshot replaces the guest registers without marking the dirty-reg
     * map, so the cached uniform values and shader state cannot be trusted.
     */
    pg->program_data_dirty = true;
    r->uniform_cache_valid = false;
    r->uniform_cache_binding = NULL;
    r->uniform_cache_hash = 0;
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

    pgraph_vk_cache_writer_start();
    pgraph_vk_init_glsl_compiler();
    r->uniform_cache_valid = false;
    r->uniform_cache_binding = NULL;
    r->uniform_cache_hash = 0;
    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;
    r->bound_descriptor_set = VK_NULL_HANDLE;
    r->bound_descriptor_layout = VK_NULL_HANDLE;
    r->bound_uniform_buffer_offsets[0] = 0;
    r->bound_uniform_buffer_offsets[1] = 0;
    create_descriptor_set_layout(pg);
    create_descriptor_sets(pg);
    shader_cache_init(pg);

    r->use_push_constants_for_uniform_attrs =
        (r->device_props.limits.maxPushConstantsSize >=
         MAX_UNIFORM_ATTR_VALUES_SIZE);
}

void pgraph_vk_finalize_shaders(PGRAPHState *pg)
{
    shader_cache_finalize(pg);
    finalize_interpreter_shaders(pg);
    pgraph_vk_finalize_glsl_compiler();
    pgraph_vk_cache_writer_stop();
    destroy_descriptor_sets(pg);
    destroy_descriptor_set_layout(pg);
}
