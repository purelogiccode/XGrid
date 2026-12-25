/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "renderer.h"
#include "pipeline-cache.h"

#define INTERPRETER_PIPELINE_CACHE_MAX 512u

typedef struct InterpreterPipelineEntry {
    bool used;
    InterpreterPipelineKey key;
    VkPipeline pipeline;
    bool has_dynamic_line_width;
} InterpreterPipelineEntry;

typedef struct InterpreterPipelineCache {
    QemuMutex lock;
    bool initialized;
    InterpreterPipelineEntry entries[INTERPRETER_PIPELINE_CACHE_MAX];
} InterpreterPipelineCache;

static InterpreterPipelineCache interpreter_pipeline_cache;

void pgraph_vk_make_interpreter_pipeline_key(const PipelineKey *source,
                                             InterpreterPipelineKey *key)
{
    memset(key, 0, sizeof(*key));
    key->render_pass_state = source->render_pass_state;
    key->polygon_front_mode = source->shader_state.geom.polygon_front_mode;
    key->primitive_mode = source->shader_state.geom.primitive_mode;
    key->blend = source->regs[PIPELINE_REG_BLEND];
    key->color_write_mask =
        source->regs[PIPELINE_REG_CONTROL_0] &
        (NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE |
         NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE |
         NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE |
         NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE);
}

void pgraph_vk_make_pipeline_key_from_interpreter(
    const InterpreterPipelineKey *key, PipelineKey *out)
{
    memset(out, 0, sizeof(*out));
    out->render_pass_state = key->render_pass_state;
    out->shader_state.geom.polygon_front_mode = key->polygon_front_mode;
    out->shader_state.geom.primitive_mode = key->primitive_mode;
    out->regs[PIPELINE_REG_BLEND] = key->blend;
    out->regs[PIPELINE_REG_CONTROL_0] = key->color_write_mask;
}

void pgraph_vk_interpreter_pipeline_cache_init(void)
{
    memset(&interpreter_pipeline_cache, 0, sizeof(interpreter_pipeline_cache));
    qemu_mutex_init(&interpreter_pipeline_cache.lock);
    interpreter_pipeline_cache.initialized = true;
}

void pgraph_vk_interpreter_pipeline_cache_finalize(VkDevice device)
{
    if (!interpreter_pipeline_cache.initialized) {
        return;
    }
    for (unsigned i = 0; i < INTERPRETER_PIPELINE_CACHE_MAX; i++) {
        InterpreterPipelineEntry *entry =
            &interpreter_pipeline_cache.entries[i];
        if (entry->used && entry->pipeline != VK_NULL_HANDLE) {
            vkDestroyPipeline(device, entry->pipeline, NULL);
        }
    }
    qemu_mutex_destroy(&interpreter_pipeline_cache.lock);
    memset(&interpreter_pipeline_cache, 0, sizeof(interpreter_pipeline_cache));
}

bool pgraph_vk_interpreter_pipeline_cache_lookup(
    const InterpreterPipelineKey *key, VkPipeline *out_pipeline,
    bool *out_has_dynamic_line_width)
{
    if (!interpreter_pipeline_cache.initialized) {
        return false;
    }

    bool found = false;
    qemu_mutex_lock(&interpreter_pipeline_cache.lock);
    for (unsigned i = 0; i < INTERPRETER_PIPELINE_CACHE_MAX; i++) {
        InterpreterPipelineEntry *entry =
            &interpreter_pipeline_cache.entries[i];
        if (entry->used &&
            memcmp(&entry->key, key, sizeof(*key)) == 0) {
            *out_pipeline = entry->pipeline;
            *out_has_dynamic_line_width = entry->has_dynamic_line_width;
            found = true;
            break;
        }
    }
    qemu_mutex_unlock(&interpreter_pipeline_cache.lock);
    return found;
}

VkPipeline pgraph_vk_interpreter_pipeline_cache_add(
    const InterpreterPipelineKey *key, VkPipeline new_pipeline,
    bool has_dynamic_line_width, bool *out_shared)
{
    *out_shared = false;
    if (!interpreter_pipeline_cache.initialized) {
        return new_pipeline;
    }

    VkPipeline result = new_pipeline;
    InterpreterPipelineEntry *free_entry = NULL;
    qemu_mutex_lock(&interpreter_pipeline_cache.lock);
    for (unsigned i = 0; i < INTERPRETER_PIPELINE_CACHE_MAX; i++) {
        InterpreterPipelineEntry *entry =
            &interpreter_pipeline_cache.entries[i];
        if (!entry->used) {
            if (free_entry == NULL) {
                free_entry = entry;
            }
            continue;
        }
        if (memcmp(&entry->key, key, sizeof(*key)) == 0) {
            result = entry->pipeline;
            *out_shared = true;
            break;
        }
    }
    if (!*out_shared && free_entry != NULL) {
        free_entry->used = true;
        free_entry->key = *key;
        free_entry->pipeline = new_pipeline;
        free_entry->has_dynamic_line_width = has_dynamic_line_width;
        *out_shared = true;
    }
    qemu_mutex_unlock(&interpreter_pipeline_cache.lock);
    return result;
}
