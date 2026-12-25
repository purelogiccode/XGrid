/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef HW_XBOX_NV2A_PGRAPH_VK_PIPELINE_CACHE_H
#define HW_XBOX_NV2A_PGRAPH_VK_PIPELINE_CACHE_H

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "renderer.h"

enum {
    PIPELINE_REG_BLEND,
    PIPELINE_REG_BLENDCOLOR,
    PIPELINE_REG_CONTROL_0,
    PIPELINE_REG_CONTROL_1,
    PIPELINE_REG_CONTROL_2,
    PIPELINE_REG_CONTROL_3,
    PIPELINE_REG_SETUPRASTER,
    PIPELINE_REG_ZOFFSETBIAS,
    PIPELINE_REG_ZOFFSETFACTOR,
    PIPELINE_REG_COUNT,
};

/*
 * The interpreter pipeline ignores the shader program (it uses the shared
 * interpreter modules) and most pipeline state is covered by dynamic state or
 * GPL parts.  This compact key captures the static state that remains.
 */
typedef struct InterpreterPipelineKey {
    RenderPassState render_pass_state;
    int polygon_front_mode;
    int primitive_mode;
    uint32_t blend;
    uint32_t color_write_mask;
} InterpreterPipelineKey;

void pgraph_vk_make_interpreter_pipeline_key(
    const PipelineKey *source, InterpreterPipelineKey *key);
void pgraph_vk_make_pipeline_key_from_interpreter(
    const InterpreterPipelineKey *key, PipelineKey *out);
void pgraph_vk_interpreter_pipeline_cache_init(void);
void pgraph_vk_interpreter_pipeline_cache_finalize(VkDevice device);
bool pgraph_vk_interpreter_pipeline_cache_lookup(
    const InterpreterPipelineKey *key, VkPipeline *out_pipeline,
    bool *out_has_dynamic_line_width);
VkPipeline pgraph_vk_interpreter_pipeline_cache_add(
    const InterpreterPipelineKey *key, VkPipeline new_pipeline,
    bool has_dynamic_line_width, bool *out_shared);

#endif
