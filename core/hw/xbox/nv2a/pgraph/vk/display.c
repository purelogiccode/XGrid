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

#include "renderer.h"
#include "xgrid-core/display/xgrid-pvideo.h"
#include "ui/xemu-vk-present.h"
#include <math.h>

static uint8_t *convert_texture_data__CR8YB8CB8YA8(uint8_t *data_out,
                                                   const uint8_t *data_in,
                                                   unsigned int width,
                                                   unsigned int height,
                                                   unsigned int pitch)
{
    int x, y;
    for (y = 0; y < height; y++) {
        const uint8_t *line = &data_in[y * pitch];
        const uint32_t row_offset = y * width;
        for (x = 0; x < width; x++) {
            uint8_t *pixel = &data_out[(row_offset + x) * 4];
            convert_yuy2_to_rgb(line, x, &pixel[0], &pixel[1], &pixel[2]);
            pixel[3] = 255;
        }
    }
    return data_out;
}

static void pvideo_consume_dirty(NV2AState *d,
                                 const XGridPvideoOverlayState *states,
                                 bool *dirty)
{
    hwaddr start[XGRID_PVIDEO_OVERLAY_COUNT] = { 0 };
    hwaddr size[XGRID_PVIDEO_OVERLAY_COUNT] = { 0 };
    bool active[XGRID_PVIDEO_OVERLAY_COUNT] = { false };
    hwaddr vram_size = memory_region_size(d->vram);

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        dirty[i] = false;
        if (!states[i].enabled) {
            continue;
        }

        start[i] = states[i].base + states[i].offset;
        uint64_t bytes = (uint64_t)states[i].pitch * states[i].in_height;
        if (bytes == 0) {
            bytes = (uint64_t)states[i].in_width * 2 * states[i].in_height;
        }
        if (start[i] >= vram_size) {
            continue;
        }
        if (bytes > vram_size - start[i]) {
            bytes = vram_size - start[i];
        }
        size[i] = bytes;
        if (size[i] == 0) {
            continue;
        }
        active[i] = true;
        dirty[i] = memory_region_test_and_clear_dirty(
            d->vram, start[i], size[i], DIRTY_MEMORY_PVIDEO);
    }

    /*
     * The dirty bits were consumed per range; if the two overlays overlap,
     * a change in the overlap makes both overlays conservatively dirty.
     */
    if (active[0] && active[1]) {
        hwaddr end0 = start[0] + size[0];
        hwaddr end1 = start[1] + size[1];
        if (start[0] < end1 && start[1] < end0 && (dirty[0] || dirty[1])) {
            dirty[0] = true;
            dirty[1] = true;
        }
    }
}

static void destroy_pvideo_image(PGRAPHState *pg, int index)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;

    pgraph_vk_wait_aux_in_flight(r);

    if (d->pvideo.sampler[index] != VK_NULL_HANDLE) {
        vkDestroySampler(r->device, d->pvideo.sampler[index], NULL);
        d->pvideo.sampler[index] = VK_NULL_HANDLE;
    }

    if (d->pvideo.image_view[index] != VK_NULL_HANDLE) {
        vkDestroyImageView(r->device, d->pvideo.image_view[index], NULL);
        d->pvideo.image_view[index] = VK_NULL_HANDLE;
    }

    if (d->pvideo.image[index] != VK_NULL_HANDLE) {
        vmaDestroyImage(r->allocator, d->pvideo.image[index],
                        d->pvideo.allocation[index]);
        d->pvideo.image[index] = VK_NULL_HANDLE;
        d->pvideo.allocation[index] = VK_NULL_HANDLE;
    }
}

static void create_pvideo_image(PGRAPHState *pg, int index, int width,
                                int height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;

    if (d->pvideo.image[index] != VK_NULL_HANDLE &&
        d->pvideo.width[index] == width &&
        d->pvideo.height[index] == height &&
        d->pvideo.image_view[index] != VK_NULL_HANDLE &&
        d->pvideo.sampler[index] != VK_NULL_HANDLE) {
        return;
    }

    destroy_pvideo_image(pg, index);

    VkImageCreateInfo image_create_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .imageType = VK_IMAGE_TYPE_2D,
        .extent.width = width,
        .extent.height = height,
        .extent.depth = 1,
        .mipLevels = 1,
        .arrayLayers = 1,
        .format = VK_FORMAT_R8G8B8A8_UNORM,
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        .usage = VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .flags = 0,
    };
    VmaAllocationCreateInfo alloc_create_info = {
        .usage = VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE,
    };
    VK_CHECK(vmaCreateImage(r->allocator, &image_create_info,
                            &alloc_create_info, &d->pvideo.image[index],
                            &d->pvideo.allocation[index], NULL));

    VkImageViewCreateInfo image_view_create_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
        .image = d->pvideo.image[index],
        .viewType = VK_IMAGE_VIEW_TYPE_2D,
        .format = VK_FORMAT_R8G8B8A8_UNORM,
        .subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .subresourceRange.baseMipLevel = 0,
        .subresourceRange.levelCount = image_create_info.mipLevels,
        .subresourceRange.baseArrayLayer = 0,
        .subresourceRange.layerCount = image_create_info.arrayLayers,
    };
    VK_CHECK(vkCreateImageView(r->device, &image_view_create_info, NULL,
                               &d->pvideo.image_view[index]));

    VkSamplerCreateInfo sampler_create_info = {
        .sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
        .magFilter = VK_FILTER_LINEAR,
        .minFilter = VK_FILTER_NEAREST,
        .addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .borderColor = VK_BORDER_COLOR_INT_OPAQUE_WHITE,
        .mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST,
    };
    VK_CHECK(vkCreateSampler(r->device, &sampler_create_info, NULL,
                             &d->pvideo.sampler[index]));

    d->pvideo.width[index] = width;
    d->pvideo.height[index] = height;
}

static void upload_pvideo_image(PGRAPHState *pg, int index,
                                const XGridPvideoOverlayState *state)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;

    create_pvideo_image(pg, index, state->in_width, state->in_height);

    // FIXME: Dirty tracking. We don't necessarily need to upload so much.

    // Copy texture data to mapped device buffer
    VkDeviceSize image_size =
        (VkDeviceSize)state->in_width * state->in_height * 4;
    VkDeviceSize staging_offset =
        pgraph_vk_alloc_aux_staging(pg, image_size);

    StorageBuffer *staging = &r->storage_buffers[BUFFER_STAGING_SRC];
    assert(staging->mapped);
    uint8_t *mapped_memory_ptr = staging->mapped;

    convert_texture_data__CR8YB8CB8YA8(
        mapped_memory_ptr + staging_offset,
        d->vram_ptr + state->base + state->offset, state->in_width,
        state->in_height, state->pitch);

    vmaFlushAllocation(r->allocator, staging->allocation, staging_offset,
                       image_size);

    // FIXME: Merge with display renderer command buffer

    VkCommandBuffer cmd = pgraph_vk_begin_single_time_commands(pg);

    VkBufferMemoryBarrier host_barrier = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER,
        .srcAccessMask = VK_ACCESS_HOST_WRITE_BIT,
        .dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .buffer = r->storage_buffers[BUFFER_STAGING_SRC].buffer,
        .size = VK_WHOLE_SIZE
    };
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_HOST_BIT,
                         VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 1,
                         &host_barrier, 0, NULL);

    pgraph_vk_transition_image_layout(
        pg, cmd, disp->pvideo.image[index], VK_FORMAT_R8_UNORM,
        VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL);

    VkBufferImageCopy region = {
        .bufferOffset = staging_offset,
        .bufferRowLength = 0,
        .bufferImageHeight = 0,
        .imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .imageSubresource.mipLevel = 0,
        .imageSubresource.baseArrayLayer = 0,
        .imageSubresource.layerCount = 1,
        .imageOffset = (VkOffset3D){ 0, 0, 0 },
        .imageExtent = (VkExtent3D){ state->in_width, state->in_height, 1 },
    };
    vkCmdCopyBufferToImage(cmd, r->storage_buffers[BUFFER_STAGING_SRC].buffer,
                           disp->pvideo.image[index],
                           VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);

    pgraph_vk_transition_image_layout(pg, cmd, disp->pvideo.image[index],
                                      VK_FORMAT_R8G8B8A8_UNORM,
                                      VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    pgraph_vk_end_single_time_commands(pg, cmd);
}

static const char *display_frag_glsl =
    "#version 450\n"
    "layout(binding = 0) uniform sampler2D tex;\n"
    "layout(binding = 1) uniform sampler2D pvideo0_tex;\n"
    "layout(binding = 2) uniform sampler2D pvideo1_tex;\n"
    "layout(push_constant, std430) uniform PushConstants {\n"
    "    float line_offset;\n"
    "    float pvideo_screen_scale;\n"
    "    vec2 display_size;\n"
    "    vec4 pvideo0_pos;\n"
    "    vec4 pvideo0_scale;\n"
    "    vec4 pvideo1_pos;\n"
    "    vec4 pvideo1_scale;\n"
    "    vec2 pvideo0_in_pos;\n"
    "    vec2 pvideo1_in_pos;\n"
    "    uint pvideo0_color_key;\n"
    "    uint pvideo1_color_key;\n"
    "    uint pvideo_flags;\n"
    "};\n"
    "layout(location = 0) out vec4 out_Color;\n"
    "vec3 pvideo_color_key(uint packed) {\n"
    "    return vec3(float((packed >> 16) & 0xFFu), float((packed >> 8) & 0xFFu),\n"
    "                float(packed & 0xFFu)) / 255.0;\n"
    "}\n"
    "void main()\n"
    "{\n"
    "    vec2 tex_coord = gl_FragCoord.xy/display_size;\n"
    "    float rel = display_size.y/textureSize(tex, 0).y/line_offset;\n"
    "    tex_coord.y = 1 + rel*(tex_coord.y - 1);\n"
    "    tex_coord.y = 1 - tex_coord.y;\n" // GL compat
    "    out_Color.rgba = texture(tex, tex_coord);\n"
    "    vec2 screen_coord = vec2(gl_FragCoord.x, display_size.y - gl_FragCoord.y) * pvideo_screen_scale;\n"
    "    if ((pvideo_flags & 1u) != 0u) {\n"
    "        vec4 output_region = vec4(pvideo0_pos.xy, pvideo0_pos.xy + pvideo0_pos.zw);\n"
    "        bvec4 clip = bvec4(lessThan(screen_coord, output_region.xy),\n"
    "                           greaterThan(screen_coord, output_region.zw));\n"
    "        if (!any(clip) && (((pvideo_flags & 2u) == 0u) || out_Color.rgb == pvideo_color_key(pvideo0_color_key))) {\n"
    "            vec2 out_xy = screen_coord - pvideo0_pos.xy;\n"
    "            vec2 in_st = (pvideo0_in_pos + out_xy * pvideo0_scale.xy) / textureSize(pvideo0_tex, 0);\n"
    "            out_Color.rgba = texture(pvideo0_tex, in_st);\n"
    "        }\n"
    "    }\n"
    "    if ((pvideo_flags & 4u) != 0u) {\n"
    "        vec4 output_region = vec4(pvideo1_pos.xy, pvideo1_pos.xy + pvideo1_pos.zw);\n"
    "        bvec4 clip = bvec4(lessThan(screen_coord, output_region.xy),\n"
    "                           greaterThan(screen_coord, output_region.zw));\n"
    "        if (!any(clip) && (((pvideo_flags & 8u) == 0u) || out_Color.rgb == pvideo_color_key(pvideo1_color_key))) {\n"
    "            vec2 out_xy = screen_coord - pvideo1_pos.xy;\n"
    "            vec2 in_st = (pvideo1_in_pos + out_xy * pvideo1_scale.xy) / textureSize(pvideo1_tex, 0);\n"
    "            out_Color.rgba = texture(pvideo1_tex, in_st);\n"
    "        }\n"
    "    }\n"
    "}\n";

static void create_descriptor_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorPoolSize pool_sizes = {
        .type = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
        .descriptorCount = 3 * PGRAPH_VK_DISPLAY_SLOT_COUNT,
    };

    VkDescriptorPoolCreateInfo pool_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
        .poolSizeCount = 1,
        .pPoolSizes = &pool_sizes,
        .maxSets = PGRAPH_VK_DISPLAY_SLOT_COUNT,
        .flags = VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT,
    };
    VK_CHECK(vkCreateDescriptorPool(r->device, &pool_info, NULL,
                                    &r->display.descriptor_pool));
}

static void destroy_descriptor_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyDescriptorPool(r->device, r->display.descriptor_pool, NULL);
    r->display.descriptor_pool = VK_NULL_HANDLE;
}

static void create_descriptor_set_layout(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorSetLayoutBinding bindings[3];

    for (int i = 0; i < ARRAY_SIZE(bindings); i++) {
        bindings[i] = (VkDescriptorSetLayoutBinding){
            .binding = i,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        };
    }
    VkDescriptorSetLayoutCreateInfo layout_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
        .bindingCount = ARRAY_SIZE(bindings),
        .pBindings = bindings,
    };
    VK_CHECK(vkCreateDescriptorSetLayout(r->device, &layout_info, NULL,
                                         &r->display.descriptor_set_layout));
}

static void destroy_descriptor_set_layout(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyDescriptorSetLayout(r->device, r->display.descriptor_set_layout,
                                 NULL);
    r->display.descriptor_set_layout = VK_NULL_HANDLE;
}

static void create_descriptor_sets(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDescriptorSetLayout layouts[PGRAPH_VK_DISPLAY_SLOT_COUNT];
    VkDescriptorSet sets[PGRAPH_VK_DISPLAY_SLOT_COUNT];

    for (int i = 0; i < PGRAPH_VK_DISPLAY_SLOT_COUNT; i++) {
        layouts[i] = r->display.descriptor_set_layout;
    }

    VkDescriptorSetAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
        .descriptorPool = r->display.descriptor_pool,
        .descriptorSetCount = ARRAY_SIZE(layouts),
        .pSetLayouts = layouts,
    };
    VK_CHECK(vkAllocateDescriptorSets(r->device, &alloc_info, sets));

    for (int i = 0; i < PGRAPH_VK_DISPLAY_SLOT_COUNT; i++) {
        r->display.slots[i].descriptor_set = sets[i];
    }
}

static void create_render_pass(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkAttachmentDescription attachment;

    VkAttachmentReference color_reference;
    attachment = (VkAttachmentDescription){
        .format = VK_FORMAT_R8G8B8A8_UNORM,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .loadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE,
        .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
        .stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE,
        .stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE,
        .initialLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        .finalLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
    };
    color_reference = (VkAttachmentReference){
        0, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL
    };

    VkSubpassDependency dependency = {
        .srcSubpass = VK_SUBPASS_EXTERNAL,
    };

    dependency.srcStageMask |=
        VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.dstStageMask |=
        VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.dstAccessMask |= VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;

    VkSubpassDescription subpass = {
        .pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS,
        .colorAttachmentCount = 1,
        .pColorAttachments = &color_reference,
    };

    VkRenderPassCreateInfo renderpass_create_info = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO,
        .attachmentCount = 1,
        .pAttachments = &attachment,
        .subpassCount = 1,
        .pSubpasses = &subpass,
        .dependencyCount = 1,
        .pDependencies = &dependency,
    };
    VK_CHECK(vkCreateRenderPass(r->device, &renderpass_create_info, NULL,
                                &r->display.render_pass));
}

static void destroy_render_pass(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    vkDestroyRenderPass(r->device, r->display.render_pass, NULL);
    r->display.render_pass = VK_NULL_HANDLE;
}

static void create_display_pipeline(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    r->display.display_frag =
        pgraph_vk_create_shader_module_from_glsl(
            r, VK_SHADER_STAGE_FRAGMENT_BIT, display_frag_glsl);

    VkPipelineShaderStageCreateInfo shader_stages[] = {
        (VkPipelineShaderStageCreateInfo){
            .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .stage = VK_SHADER_STAGE_VERTEX_BIT,
            .module = r->quad_vert_module->module,
            .pName = "main",
        },
        (VkPipelineShaderStageCreateInfo){
            .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
            .module = r->display.display_frag->module,
            .pName = "main",
        },
     };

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
        .depthTestEnable = VK_FALSE,
        .depthCompareOp = VK_COMPARE_OP_ALWAYS,
        .depthBoundsTestEnable = VK_FALSE,
    };

    VkPipelineColorBlendAttachmentState color_blend_attachment = {
        .colorWriteMask = VK_COLOR_COMPONENT_R_BIT | VK_COLOR_COMPONENT_G_BIT |
                          VK_COLOR_COMPONENT_B_BIT | VK_COLOR_COMPONENT_A_BIT,
        .blendEnable = VK_FALSE,
    };

    VkPipelineColorBlendStateCreateInfo color_blending = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
        .logicOpEnable = VK_FALSE,
        .logicOp = VK_LOGIC_OP_COPY,
        .attachmentCount = 1,
        .pAttachments = &color_blend_attachment,
    };

    VkDynamicState dynamic_states[] = { VK_DYNAMIC_STATE_VIEWPORT,
                                        VK_DYNAMIC_STATE_SCISSOR };
    VkPipelineDynamicStateCreateInfo dynamic_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
        .dynamicStateCount = 2,
        .pDynamicStates = dynamic_states,
    };

    VkPushConstantRange push_constant_range = {
        .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        .offset = 0,
        .size = r->display.display_frag->push_constants.total_size,
    };

    VkPipelineLayoutCreateInfo pipeline_layout_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
        .setLayoutCount = 1,
        .pSetLayouts = &r->display.descriptor_set_layout,
        .pushConstantRangeCount = 1,
        .pPushConstantRanges = &push_constant_range,
    };
    VK_CHECK(vkCreatePipelineLayout(r->device, &pipeline_layout_info, NULL,
                                    &r->display.pipeline_layout));

    VkGraphicsPipelineCreateInfo pipeline_info = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .stageCount = ARRAY_SIZE(shader_stages),
        .pStages = shader_stages,
        .pVertexInputState = &vertex_input,
        .pInputAssemblyState = &input_assembly,
        .pViewportState = &viewport_state,
        .pRasterizationState = &rasterizer,
        .pMultisampleState = &multisampling,
        .pDepthStencilState = r->zeta_binding ? &depth_stencil : NULL,
        .pColorBlendState = &color_blending,
        .pDynamicState = &dynamic_state,
        .layout = r->display.pipeline_layout,
        .renderPass = r->display.render_pass,
        .subpass = 0,
        .basePipelineHandle = VK_NULL_HANDLE,
    };
    qemu_mutex_lock(&r->pipeline_cache_lock);
    VkResult create_result = vkCreateGraphicsPipelines(
        r->device, r->vk_pipeline_cache, 1, &pipeline_info, NULL,
        &r->display.pipeline);
    qemu_mutex_unlock(&r->pipeline_cache_lock);
    VK_CHECK(create_result);
    pgraph_vk_mark_pipeline_cache_dirty();
}

static void destroy_display_pipeline(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyPipeline(r->device, r->display.pipeline, NULL);
    r->display.pipeline = VK_NULL_HANDLE;

    vkDestroyPipelineLayout(r->device, r->display.pipeline_layout, NULL);
    r->display.pipeline_layout = VK_NULL_HANDLE;

    pgraph_vk_destroy_shader_module(r, r->display.display_frag);
    r->display.display_frag = NULL;
}

static void create_frame_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkFramebufferCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
        .renderPass = r->display.render_pass,
        .attachmentCount = 1,
        .pAttachments = &r->display.image_view,
        .width = r->display.width,
        .height = r->display.height,
        .layers = 1,
    };
    VK_CHECK(vkCreateFramebuffer(r->device, &create_info, NULL,
                                 &r->display.framebuffer));
}

static void destroy_frame_buffer(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    vkDestroyFramebuffer(r->device, r->display.framebuffer, NULL);
    r->display.framebuffer = NULL;
}

static void destroy_current_display_image(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;

    if (d->image == VK_NULL_HANDLE) {
        return;
    }

    pgraph_vk_wait_aux_in_flight(r);

    destroy_frame_buffer(pg);

    xemu_vk_present_release_display_image();
    vkDestroyImageView(r->device, d->image_view, NULL);
    d->image_view = VK_NULL_HANDLE;

    vkDestroyImage(r->device, d->image, NULL);
    d->image = VK_NULL_HANDLE;

    vkFreeMemory(r->device, d->memory, NULL);
    d->memory = VK_NULL_HANDLE;

    d->image_layout = VK_IMAGE_LAYOUT_UNDEFINED;
    d->draw_time = 0;
    d->vga_valid = false;
    d->vga_pending_slot = -1;
}

static void wait_display_slots(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;

    for (int i = 0; i < PGRAPH_VK_DISPLAY_SLOT_COUNT; i++) {
        PGRAPHVkDisplaySlot *slot = &disp->slots[i];
        if (slot->fence_pending) {
            VK_CHECK(vkWaitForFences(r->device, 1, &slot->fence, VK_TRUE,
                                     UINT64_MAX));
            slot->fence_pending = false;
        }
    }
}

static int acquire_display_slot(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;
    int index = disp->next_slot;
    PGRAPHVkDisplaySlot *slot = &disp->slots[index];

    if (slot->fence_pending) {
        VkResult status = vkGetFenceStatus(r->device, slot->fence);
        if (status == VK_NOT_READY) {
            VK_CHECK(vkWaitForFences(r->device, 1, &slot->fence, VK_TRUE,
                                     UINT64_MAX));
        } else {
            VK_CHECK(status);
        }
        slot->fence_pending = false;
    }

    disp->next_slot = (index + 1) % PGRAPH_VK_DISPLAY_SLOT_COUNT;
    return index;
}

static void destroy_slot_vga_buffer(PGRAPHVkState *r,
                                    PGRAPHVkDisplaySlot *slot)
{
    if (slot->vga_mapped != NULL) {
        vkUnmapMemory(r->device, slot->vga_memory);
        slot->vga_mapped = NULL;
    }
    if (slot->vga_buffer != VK_NULL_HANDLE) {
        vkDestroyBuffer(r->device, slot->vga_buffer, NULL);
        slot->vga_buffer = VK_NULL_HANDLE;
    }
    if (slot->vga_memory != VK_NULL_HANDLE) {
        vkFreeMemory(r->device, slot->vga_memory, NULL);
        slot->vga_memory = VK_NULL_HANDLE;
    }
    slot->vga_buffer_size = 0;
}

static bool ensure_slot_vga_buffer(PGRAPHState *pg, PGRAPHVkDisplaySlot *slot,
                                   VkDeviceSize size)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (slot->vga_buffer != VK_NULL_HANDLE && slot->vga_mapped != NULL &&
        slot->vga_buffer_size >= size) {
        return true;
    }

    destroy_slot_vga_buffer(r, slot);

    VkBuffer buffer = VK_NULL_HANDLE;
    VkDeviceMemory memory = VK_NULL_HANDLE;
    void *mapped = NULL;

    VkBufferCreateInfo buffer_info = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
        .size = size,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    if (vkCreateBuffer(r->device, &buffer_info, NULL, &buffer) != VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetBufferMemoryRequirements(r->device, buffer, &requirements);
    VkMemoryAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .allocationSize = requirements.size,
        .memoryTypeIndex = pgraph_vk_get_memory_type(
            pg, requirements.memoryTypeBits,
            VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                VK_MEMORY_PROPERTY_HOST_COHERENT_BIT),
    };
    if (alloc_info.memoryTypeIndex == 0xFFFFFFFFu ||
        vkAllocateMemory(r->device, &alloc_info, NULL, &memory) != VK_SUCCESS) {
        vkDestroyBuffer(r->device, buffer, NULL);
        return false;
    }
    if (vkBindBufferMemory(r->device, buffer, memory, 0) != VK_SUCCESS ||
        vkMapMemory(r->device, memory, 0, size, 0, &mapped) != VK_SUCCESS) {
        if (mapped != NULL) {
            vkUnmapMemory(r->device, memory);
        }
        vkDestroyBuffer(r->device, buffer, NULL);
        vkFreeMemory(r->device, memory, NULL);
        return false;
    }

    slot->vga_buffer = buffer;
    slot->vga_memory = memory;
    slot->vga_buffer_size = size;
    slot->vga_mapped = mapped;
    return true;
}

static void create_display_image(PGRAPHState *pg, int width, int height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;

    if (r->display.image != VK_NULL_HANDLE) {
        wait_display_slots(pg);
        /*
         * The presenter samples this image on another queue. Recreating it is
         * a rare resolution/mode change, so drain the device before freeing
         * the old image and its view.
         */
        xemu_vk_queue_lock();
        vkDeviceWaitIdle(r->device);
        xemu_vk_queue_unlock();
        destroy_current_display_image(pg);
    }

    /*
     * The display image is sampled, written as a colour attachment and read
     * back. Linear tiling is preferred when the format supports all three:
     * the NVIDIA driver loses the device on an optimal-tiled display image in
     * this render pass. Optimal tiling remains the fallback for formats that
     * cannot be linear colour attachments, and can be selected for A/B tests
     * with the linear_display quirk off.
     */
    const VkFormatFeatureFlags display_features =
        VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT |
        VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT |
        VK_FORMAT_FEATURE_TRANSFER_SRC_BIT |
        VK_FORMAT_FEATURE_TRANSFER_DST_BIT;
    VkFormatProperties format_properties;
    vkGetPhysicalDeviceFormatProperties(r->physical_device,
                                        VK_FORMAT_R8G8B8A8_UNORM,
                                        &format_properties);
    const bool linear_supported =
        (format_properties.linearTilingFeatures & display_features) ==
        display_features;
    const bool optimal_supported =
        (format_properties.optimalTilingFeatures & display_features) ==
        display_features;
    VkImageTiling tiling;
    if (pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_LINEAR_DISPLAY)) {
        tiling = linear_supported ? VK_IMAGE_TILING_LINEAR
                                  : VK_IMAGE_TILING_OPTIMAL;
    } else {
        tiling = optimal_supported ? VK_IMAGE_TILING_OPTIMAL
                                   : VK_IMAGE_TILING_LINEAR;
    }

    // Create image
    VkImageCreateInfo image_create_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .imageType = VK_IMAGE_TYPE_2D,
        .extent.width = width,
        .extent.height = height,
        .extent.depth = 1,
        .mipLevels = 1,
        .arrayLayers = 1,
        .format = VK_FORMAT_R8G8B8A8_UNORM,
        .tiling = tiling,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        .usage = VK_IMAGE_USAGE_SAMPLED_BIT |
                 VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                 VK_IMAGE_USAGE_TRANSFER_SRC_BIT |
                 VK_IMAGE_USAGE_TRANSFER_DST_BIT,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };

    VK_CHECK(vkCreateImage(r->device, &image_create_info, NULL, &d->image));

    // Allocate and bind image memory
    VkMemoryRequirements memory_requirements;
    vkGetImageMemoryRequirements(r->device, d->image, &memory_requirements);

    VkMemoryAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .allocationSize = memory_requirements.size,
        .memoryTypeIndex =
            pgraph_vk_get_memory_type(pg, memory_requirements.memoryTypeBits,
                                      VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT),
    };
    VK_CHECK(vkAllocateMemory(r->device, &alloc_info, NULL, &d->memory));
    VK_CHECK(vkBindImageMemory(r->device, d->image, d->memory, 0));

    // Create Image View
    VkImageViewCreateInfo image_view_create_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
        .image = d->image,
        .viewType = VK_IMAGE_VIEW_TYPE_2D,
        .format = image_create_info.format,
        .subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .subresourceRange.levelCount = 1,
        .subresourceRange.layerCount = 1,
    };
    VK_CHECK(vkCreateImageView(r->device, &image_view_create_info, NULL,
                               &d->image_view));

    d->width = image_create_info.extent.width;
    d->height = image_create_info.extent.height;
    d->image_layout = VK_IMAGE_LAYOUT_UNDEFINED;
    d->vga_valid = false;
    d->vga_pending_slot = -1;

    create_frame_buffer(pg);
}

static void update_descriptor_set(PGRAPHState *pg, int slot_index,
                                  SurfaceBinding *surface)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkDescriptorSet descriptor_set =
        r->display.slots[slot_index].descriptor_set;

    VkDescriptorImageInfo image_infos[3];
    VkWriteDescriptorSet descriptor_writes[3];

    // Display surface
    image_infos[0] = (VkDescriptorImageInfo){
        .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
        .imageView = surface->image_view,
        .sampler = r->display.sampler,
    };
    descriptor_writes[0] = (VkWriteDescriptorSet){
        .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
        .dstSet = descriptor_set,
        .dstBinding = 0,
        .dstArrayElement = 0,
        .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
        .descriptorCount = 1,
        .pImageInfo = &image_infos[0],
    };

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        int binding = 1 + i;
        if (r->display.pvideo.state[i].enabled) {
            assert(r->display.pvideo.image_view[i] != VK_NULL_HANDLE);
            assert(r->display.pvideo.sampler[i] != VK_NULL_HANDLE);
            image_infos[binding] = (VkDescriptorImageInfo){
                .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                .imageView = r->display.pvideo.image_view[i],
                .sampler = r->display.pvideo.sampler[i],
            };
        } else {
            image_infos[binding] = (VkDescriptorImageInfo){
                .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                .imageView = r->dummy_texture.image_view,
                .sampler = r->dummy_texture.sampler,
            };
        }
        descriptor_writes[binding] = (VkWriteDescriptorSet){
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = descriptor_set,
            .dstBinding = binding,
            .dstArrayElement = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = 1,
            .pImageInfo = &image_infos[binding],
        };
    }

    vkUpdateDescriptorSets(r->device, ARRAY_SIZE(descriptor_writes),
                           descriptor_writes, 0, NULL);
}

static PvideoState get_pvideo_state(PGRAPHState *pg, int index)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PvideoState state;

    xgrid_pvideo_parse_overlay(d->pvideo.regs, index, &state);

    if (state.enabled) {
        /* TODO: support other color formats */
        assert(state.format == NV_PVIDEO_FORMAT_COLOR_LE_CR8YB8CB8YA8);
        assert(state.offset + (uint64_t)state.pitch * state.in_height <=
               state.limit);
        hwaddr end = state.base + state.offset +
                     (uint64_t)state.pitch * state.in_height;
        assert(end <= memory_region_size(d->vram));
    }

    return state;
}

static void update_uniforms(PGRAPHState *pg, SurfaceBinding *surface)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;
    ShaderUniformLayout *l = &r->display.display_frag->push_constants;

    int display_size_loc = uniform_index(l, "display_size");  // FIXME: Cache
    uniform2f(l, display_size_loc, r->display.width, r->display.height);

    VGADisplayParams vga_display_params;
    d->vga.get_params(&d->vga, &vga_display_params);
    int line_offset = vga_display_params.line_offset ?
                          surface->pitch / vga_display_params.line_offset :
                          1;
    int line_offset_loc = uniform_index(l, "line_offset");
    uniform1f(l, line_offset_loc, line_offset);

    uniform1f(l, uniform_index(l, "pvideo_screen_scale"),
              1.0f / pg->surface_scale_factor);

    uint32_t pvideo_flags = 0;
    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        PvideoState *pvideo = &r->display.pvideo.state[i];
        if (!pvideo->enabled) {
            continue;
        }
        pvideo_flags |= 1u << (i * 2);
        if (pvideo->color_key_enabled) {
            pvideo_flags |= 1u << (i * 2 + 1);
        }
        char name[64];
        snprintf(name, sizeof(name), "pvideo%d_in_pos", i);
        uniform2f(l, uniform_index(l, name), pvideo->in_s / 16.f,
                  pvideo->in_t / 8.f);
        snprintf(name, sizeof(name), "pvideo%d_pos", i);
        uniform4f(l, uniform_index(l, name), pvideo->out_x, pvideo->out_y,
                  pvideo->out_width, pvideo->out_height);
        snprintf(name, sizeof(name), "pvideo%d_scale", i);
        uniform4f(l, uniform_index(l, name), pvideo->scale_x, pvideo->scale_y,
                  1.0f, 1.0f);
        snprintf(name, sizeof(name), "pvideo%d_color_key", i);
        uint32_t color_key = pvideo->color_key;
        uniform1uiv(l, uniform_index(l, name), 1, &color_key);
    }
    uniform1uiv(l, uniform_index(l, "pvideo_flags"), 1, &pvideo_flags);
}

static VkCommandBuffer begin_display_commands(PGRAPHState *pg, int slot_index)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;
    PGRAPHVkDisplaySlot *slot = &disp->slots[slot_index];

    assert(!slot->fence_pending);

    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VK_CHECK(vkBeginCommandBuffer(slot->command_buffer, &begin_info));
    return slot->command_buffer;
}

static void end_display_commands(PGRAPHState *pg, int slot_index,
                                 VkCommandBuffer cmd, VkQueue queue)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;
    PGRAPHVkDisplaySlot *slot = &disp->slots[slot_index];

    VK_CHECK(vkEndCommandBuffer(cmd));
    VK_CHECK(vkResetFences(r->device, 1, &slot->fence));

    /*
     * The presenter samples the display image on its own queue. Wait for the
     * previous filter pass before this pass overwrites the image; the host
     * fence wait alone is not a queue-level dependency.
     */
    VkSemaphore present_wait[XEMU_VK_PRESENT_DONE_MAX];
    VkPipelineStageFlags present_wait_stages[XEMU_VK_PRESENT_DONE_MAX];
    uint64_t present_wait_values[XEMU_VK_PRESENT_DONE_MAX] = { 0 };
    uint32_t present_wait_count = 0;
    uint64_t present_done = 0;

    while (present_wait_count < XEMU_VK_PRESENT_DONE_MAX &&
           xemu_vk_present_take_present_done(&present_done)) {
        present_wait[present_wait_count] = (VkSemaphore)(uintptr_t)present_done;
        present_wait_stages[present_wait_count] =
            VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
        present_wait_count++;
    }

    VkSubmitInfo submit_info = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .waitSemaphoreCount = present_wait_count,
        .pWaitSemaphores = present_wait_count ? present_wait : NULL,
        .pWaitDstStageMask = present_wait_count ? present_wait_stages : NULL,
        .commandBufferCount = 1,
        .pCommandBuffers = &cmd,
    };

    VkTimelineSemaphoreSubmitInfo timeline_info = {
        .sType = VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO,
    };
    uint64_t ready_value = disp->generation + 1;
    if (r->timeline_semaphore_enabled) {
        timeline_info.waitSemaphoreValueCount = present_wait_count;
        timeline_info.pWaitSemaphoreValues =
            present_wait_count ? present_wait_values : NULL;
        timeline_info.signalSemaphoreValueCount = 1;
        timeline_info.pSignalSemaphoreValues = &ready_value;
        submit_info.pNext = &timeline_info;
        submit_info.signalSemaphoreCount = 1;
        submit_info.pSignalSemaphores = &disp->ready_semaphore;
    }

    xemu_vk_queue_lock();
    VK_CHECK(vkQueueSubmit(queue, 1, &submit_info, slot->fence));
    xemu_vk_queue_unlock();

    if (r->timeline_semaphore_enabled) {
        disp->generation = ready_value;
    }
    slot->fence_pending = true;
    disp->current_slot = slot_index;
    disp->last_submit_queue = queue;
    nv2a_profile_inc_counter(NV2A_PROF_QUEUE_SUBMIT_5);
}

static void render_display(PGRAPHState *pg, SurfaceBinding *surface)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *disp = &r->display;

    if (r->in_command_buffer &&
        surface->draw_time >= r->command_buffer_start_time) {
        pgraph_vk_finish(pg, VK_FINISH_REASON_PRESENTING);
    }

    if (disp->current_slot >= 0 && disp->last_submit_queue != r->queue) {
        /*
         * A preceding VGA display pass submitted on the present queue still
         * owns the shared display image; drain it before 3D display work.
         */
        wait_display_slots(pg);
    }

    pgraph_vk_upload_surface_data(d, surface, !tcg_enabled());

    XGridPvideoOverlayState states[XGRID_PVIDEO_OVERLAY_COUNT];
    bool dirty[XGRID_PVIDEO_OVERLAY_COUNT];
    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        states[i] = get_pvideo_state(pg, i);
    }
    pvideo_consume_dirty(d, states, dirty);

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        disp->pvideo.state[i] = states[i];
        if (!states[i].enabled) {
            continue;
        }
        if (dirty[i] || !xgrid_pvideo_upload_cache_matches(
                             &disp->pvideo.cache[i], &states[i])) {
            upload_pvideo_image(pg, i, &states[i]);
            xgrid_pvideo_upload_cache_update(&disp->pvideo.cache[i],
                                             &states[i]);
        }
    }

    update_uniforms(pg, surface);

    if (!r->timeline_semaphore_enabled) {
        wait_display_slots(pg);
    }

    int slot_index = acquire_display_slot(pg);
    PGRAPHVkDisplaySlot *slot = &disp->slots[slot_index];
    update_descriptor_set(pg, slot_index, surface);

    VkCommandBuffer cmd = begin_display_commands(pg, slot_index);
    pgraph_vk_begin_debug_marker(r, cmd, RGBA_YELLOW,
        "Display Surface %08"HWADDR_PRIx, surface->vram_addr);

    pgraph_vk_transition_image_layout(pg, cmd, surface->image,
                                      surface->host_fmt.vk_format,
                                      VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    pgraph_vk_transition_image_layout(
        pg, cmd, disp->image, VK_FORMAT_R8G8B8A8_UNORM,
        disp->image_layout, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
    disp->image_layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

    VkRenderPassBeginInfo render_pass_begin_info = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
        .renderPass = disp->render_pass,
        .framebuffer = disp->framebuffer,
        .renderArea.extent.width = disp->width,
        .renderArea.extent.height = disp->height,
    };
    vkCmdBeginRenderPass(cmd, &render_pass_begin_info,
                         VK_SUBPASS_CONTENTS_INLINE);
    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                      disp->pipeline);

    vkCmdBindDescriptorSets(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                            disp->pipeline_layout, 0, 1, &slot->descriptor_set,
                            0, NULL);

    VkViewport viewport = {
        .width = disp->width,
        .height = disp->height,
        .minDepth = 0.0,
        .maxDepth = 1.0,
    };
    vkCmdSetViewport(cmd, 0, 1, &viewport);

    VkRect2D scissor = {
        .extent.width = disp->width,
        .extent.height = disp->height,
    };
    vkCmdSetScissor(cmd, 0, 1, &scissor);

    vkCmdPushConstants(cmd, disp->pipeline_layout, VK_SHADER_STAGE_FRAGMENT_BIT,
                       0, disp->display_frag->push_constants.total_size,
                       disp->display_frag->push_constants.allocation);

    vkCmdDraw(cmd, 3, 1, 0, 0);

    vkCmdEndRenderPass(cmd);

#if 0
    VkImageCopy region = {
        .srcSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .srcSubresource.layerCount = 1,
        .dstSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .dstSubresource.layerCount = 1,
        .extent.width = surface->width,
        .extent.height = surface->height,
        .extent.depth = 1,
    };
    pgraph_apply_scaling_factor(pg, &region.extent.width,
                                &region.extent.height);

    vkCmdCopyImage(cmd, surface->image,
                   VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, disp->image,
                   VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
#endif

    pgraph_vk_transition_image_layout(pg, cmd, surface->image,
                                      surface->host_fmt.vk_format,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                                      VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);

    pgraph_vk_transition_image_layout(pg, cmd, disp->image,
                                      VK_FORMAT_R8G8B8A8_UNORM,
                                      VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    disp->image_layout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

    pgraph_vk_end_debug_marker(r, cmd);
    end_display_commands(pg, slot_index, cmd, r->queue);
    disp->vga_valid = false;

    disp->draw_time = surface->draw_time;
}

static void create_surface_sampler(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkSamplerCreateInfo sampler_create_info = {
        .sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
        .magFilter = VK_FILTER_NEAREST,
        .minFilter = VK_FILTER_NEAREST,
        .addressModeU = VK_SAMPLER_ADDRESS_MODE_REPEAT,
        .addressModeV = VK_SAMPLER_ADDRESS_MODE_REPEAT,
        .addressModeW = VK_SAMPLER_ADDRESS_MODE_REPEAT,
        .anisotropyEnable = VK_FALSE,
        .borderColor = VK_BORDER_COLOR_INT_OPAQUE_WHITE,
        .unnormalizedCoordinates = VK_FALSE,
        .compareEnable = VK_FALSE,
        .compareOp = VK_COMPARE_OP_ALWAYS,
        .mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST,
    };

    VK_CHECK(vkCreateSampler(r->device, &sampler_create_info, NULL,
                             &r->display.sampler));
}

static void destroy_surface_sampler(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroySampler(r->device, r->display.sampler, NULL);
    r->display.sampler = VK_NULL_HANDLE;
}

void pgraph_vk_init_display(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    create_descriptor_pool(pg);
    create_descriptor_set_layout(pg);
    create_descriptor_sets(pg);
    create_render_pass(pg);
    create_display_pipeline(pg);
    create_surface_sampler(pg);

    r->display.next_slot = 0;
    r->display.current_slot = -1;
    r->display.last_submit_queue = VK_NULL_HANDLE;
    r->display.image_layout = VK_IMAGE_LAYOUT_UNDEFINED;
    r->display.generation = 0;
    r->display.ready_semaphore = VK_NULL_HANDLE;
    r->display.vga_valid = false;
    r->display.vga_pending_slot = -1;
    r->display.vga_pending_width = 0;
    r->display.vga_pending_height = 0;
    r->display.vga_pending_size = 0;

    VkFenceCreateInfo fence_info = {
        .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
        .flags = VK_FENCE_CREATE_SIGNALED_BIT,
    };
    VkCommandBufferAllocateInfo command_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
        .commandPool = r->command_pool,
        .level = VK_COMMAND_BUFFER_LEVEL_PRIMARY,
        .commandBufferCount = PGRAPH_VK_DISPLAY_SLOT_COUNT,
    };
    VkCommandBuffer command_buffers[PGRAPH_VK_DISPLAY_SLOT_COUNT];
    VK_CHECK(vkAllocateCommandBuffers(r->device, &command_info,
                                      command_buffers));
    for (int i = 0; i < PGRAPH_VK_DISPLAY_SLOT_COUNT; i++) {
        PGRAPHVkDisplaySlot *slot = &r->display.slots[i];
        slot->command_buffer = command_buffers[i];
        slot->fence_pending = false;
        slot->vga_buffer = VK_NULL_HANDLE;
        slot->vga_memory = VK_NULL_HANDLE;
        slot->vga_buffer_size = 0;
        slot->vga_mapped = NULL;
        VK_CHECK(vkCreateFence(r->device, &fence_info, NULL, &slot->fence));
    }

    if (r->timeline_semaphore_enabled) {
        VkSemaphoreTypeCreateInfo type_info = {
            .sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO,
            .semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE,
            .initialValue = 0,
        };
        VkSemaphoreCreateInfo semaphore_info = {
            .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
            .pNext = &type_info,
        };
        VK_CHECK(vkCreateSemaphore(r->device, &semaphore_info, NULL,
                                   &r->display.ready_semaphore));
    }
}

void pgraph_vk_finalize_display(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    wait_display_slots(pg);
    xemu_vk_queue_lock();
    vkDeviceWaitIdle(r->device);
    xemu_vk_queue_unlock();

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        destroy_pvideo_image(pg, i);
    }

    if (r->display.image != VK_NULL_HANDLE) {
        destroy_current_display_image(pg);
    }

    VkCommandBuffer command_buffers[PGRAPH_VK_DISPLAY_SLOT_COUNT];
    for (int i = 0; i < PGRAPH_VK_DISPLAY_SLOT_COUNT; i++) {
        PGRAPHVkDisplaySlot *slot = &r->display.slots[i];
        command_buffers[i] = slot->command_buffer;
        slot->command_buffer = VK_NULL_HANDLE;
        destroy_slot_vga_buffer(r, slot);
        if (slot->fence != VK_NULL_HANDLE) {
            vkDestroyFence(r->device, slot->fence, NULL);
            slot->fence = VK_NULL_HANDLE;
        }
        slot->descriptor_set = VK_NULL_HANDLE;
        slot->fence_pending = false;
    }
    vkFreeCommandBuffers(r->device, r->command_pool,
                         PGRAPH_VK_DISPLAY_SLOT_COUNT, command_buffers);

    if (r->display.ready_semaphore != VK_NULL_HANDLE) {
        vkDestroySemaphore(r->device, r->display.ready_semaphore, NULL);
        r->display.ready_semaphore = VK_NULL_HANDLE;
    }
    r->display.current_slot = -1;
    r->display.vga_valid = false;
    r->display.vga_pending_slot = -1;

    destroy_surface_sampler(pg);
    destroy_display_pipeline(pg);
    destroy_render_pass(pg);
    destroy_descriptor_set_layout(pg);
    destroy_descriptor_pool(pg);
}

bool pgraph_vk_has_framebuffer_surface(NV2AState *d)
{
    VGADisplayParams vga_display_params;
    SurfaceBinding *surface;
    bool active;

    qemu_mutex_lock(&d->pgraph.lock);
    d->vga.get_params(&d->vga, &vga_display_params);
    surface = pgraph_vk_surface_get_within(
        d, d->pcrtc.start + vga_display_params.line_offset);
    active = surface != NULL && surface->color && surface->width &&
             surface->height;
    qemu_mutex_unlock(&d->pgraph.lock);
    return active;
}

bool pgraph_vk_render_display(PGRAPHState *pg)
{
    NV2AState *d = container_of(pg, NV2AState, pgraph);
    PGRAPHVkState *r = pg->vk_renderer_state;

    VGADisplayParams vga_display_params;
    d->vga.get_params(&d->vga, &vga_display_params);

    SurfaceBinding *surface = pgraph_vk_surface_get_within(
        d, d->pcrtc.start + vga_display_params.line_offset);
    if (surface == NULL || !surface->color || !surface->width ||
        !surface->height) {
        return false;
    }

    unsigned int width = 0, height = 0;
    d->vga.get_resolution(&d->vga, (int *)&width, (int *)&height);

    /* Adjust viewport height for interlaced mode, used only in 1080i */
    if (d->vga.cr[NV_PRMCIO_INTERLACE_MODE] != NV_PRMCIO_INTERLACE_MODE_DISABLED) {
        height *= 2;
    }

    pgraph_apply_scaling_factor(pg, &width, &height);

    PGRAPHVkDisplayState *disp = &r->display;
    if (!disp->image || disp->width != width || disp->height != height) {
        create_display_image(pg, width, height);
    }

    render_display(pg, surface);
    return true;
}

static void update_frame_info(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    XGridVulkanFrameInfo *info = &r->display.frame_info;

    info->version = XGRID_VULKAN_FRAME_INFO_VERSION;
    info->layout = XGRID_FRAME_LAYOUT_SHADER_READ_ONLY;
    info->queue_family = r->queue_family;
    info->instance = r->instance;
    info->physical_device = r->physical_device;
    info->device = r->device;
    info->queue = r->queue;
    info->present_queue = r->present_queue_ready ? r->present_queue : NULL;
    info->present_id_supported = r->present_id_extension_enabled ? 1 : 0;
    info->present_wait_supported = r->present_wait_extension_enabled ? 1 : 0;
    info->ready_semaphore =
        r->timeline_semaphore_enabled
            ? (uint64_t)(uintptr_t)r->display.ready_semaphore
            : 0;
    info->ready_value = r->timeline_semaphore_enabled ? r->display.generation : 0;
}

bool pgraph_vk_get_display_frame(PGRAPHState *pg, XGridFrameSurface *frame)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;

    if (d->image == VK_NULL_HANDLE || d->width <= 0 || d->height <= 0) {
        return false;
    }

    update_frame_info(pg);

    frame->kind = XGRID_FRAME_KIND_VULKAN_IMAGE;
    frame->format = XGRID_FRAME_FORMAT_RGBA8;
    frame->width = (uint32_t)d->width;
    frame->height = (uint32_t)d->height;
    frame->stride = (uint32_t)d->width * 4;
    frame->handle = (intptr_t)d->image;
    frame->fence = d->current_slot >= 0
                       ? (uint64_t)(uintptr_t)d->slots[d->current_slot].fence
                       : 0;
    frame->vulkan = &d->frame_info;
    return true;
}

bool pgraph_vk_present_vga_begin(NV2AState *d, uint32_t width, uint32_t height,
                                 bool source_changed, uint8_t **staging,
                                 size_t *staging_size)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (staging == NULL || staging_size == NULL) {
        return false;
    }
    *staging = NULL;
    *staging_size = 0;
    if (r == NULL || r->device == VK_NULL_HANDLE || width == 0 || height == 0) {
        return false;
    }

    PGRAPHVkDisplayState *disp = &r->display;
    disp->vga_pending_slot = -1;

    if (disp->image != VK_NULL_HANDLE && disp->width == (int)width &&
        disp->height == (int)height && !source_changed && disp->vga_valid) {
        return true;
    }

    if (disp->image == VK_NULL_HANDLE || disp->width != (int)width ||
        disp->height != (int)height) {
        create_display_image(pg, (int)width, (int)height);
    }

    VkDeviceSize size = (VkDeviceSize)width * height * 4;
    int slot_index = acquire_display_slot(pg);
    PGRAPHVkDisplaySlot *slot = &disp->slots[slot_index];
    if (!ensure_slot_vga_buffer(pg, slot, size)) {
        return false;
    }

    disp->vga_pending_slot = slot_index;
    disp->vga_pending_width = (int)width;
    disp->vga_pending_height = (int)height;
    disp->vga_pending_size = size;
    *staging = slot->vga_mapped;
    *staging_size = (size_t)slot->vga_buffer_size;
    return true;
}

bool pgraph_vk_present_vga_end(NV2AState *d, XGridFrameSurface *surface)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (r == NULL || surface == NULL) {
        return false;
    }

    PGRAPHVkDisplayState *disp = &r->display;
    int slot_index = disp->vga_pending_slot;
    if (slot_index < 0) {
        return pgraph_vk_get_display_frame(pg, surface);
    }
    disp->vga_pending_slot = -1;

    if (slot_index >= PGRAPH_VK_DISPLAY_SLOT_COUNT ||
        disp->image == VK_NULL_HANDLE) {
        return false;
    }

    PGRAPHVkDisplaySlot *slot = &disp->slots[slot_index];
    uint32_t width = (uint32_t)disp->vga_pending_width;
    uint32_t height = (uint32_t)disp->vga_pending_height;
    VkDeviceSize size = disp->vga_pending_size;

    VkCommandBuffer cmd = begin_display_commands(pg, slot_index);
    VkBufferMemoryBarrier host_barrier = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER,
        .srcAccessMask = VK_ACCESS_HOST_WRITE_BIT,
        .dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .buffer = slot->vga_buffer,
        .offset = 0,
        .size = size,
    };
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_HOST_BIT,
                         VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 1,
                         &host_barrier, 0, NULL);

    pgraph_vk_transition_image_layout(
        pg, cmd, disp->image, VK_FORMAT_R8G8B8A8_UNORM, disp->image_layout,
        VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL);
    disp->image_layout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    VkBufferImageCopy region = {
        .imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .imageSubresource.layerCount = 1,
        .imageExtent.width = width,
        .imageExtent.height = height,
        .imageExtent.depth = 1,
    };
    vkCmdCopyBufferToImage(cmd, slot->vga_buffer, disp->image,
                           VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    pgraph_vk_transition_image_layout(pg, cmd, disp->image,
                                      VK_FORMAT_R8G8B8A8_UNORM,
                                      VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    disp->image_layout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    end_display_commands(pg, slot_index, cmd,
                         r->present_queue_ready ? r->present_queue : r->queue);
    disp->vga_valid = true;

    if (!pgraph_vk_get_display_frame(pg, surface)) {
        return false;
    }

    static bool logged_vga;
    if (!logged_vga) {
        logged_vga = true;
        fprintf(stderr, "[vk present] vga frame %ux%u\n", width, height);
    }
    return true;
}

uint8_t *pgraph_vk_read_display_pixels(PGRAPHState *pg, uint32_t *width,
                                       uint32_t *height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkDisplayState *d = &r->display;
    VkBuffer buffer = VK_NULL_HANDLE;
    VkDeviceMemory memory = VK_NULL_HANDLE;
    VkDeviceSize size;
    uint8_t *pixels = NULL;

    if (d->image == VK_NULL_HANDLE || d->width <= 0 || d->height <= 0) {
        return NULL;
    }

    wait_display_slots(pg);

    size = (VkDeviceSize)d->width * d->height * 4;

    VkBufferCreateInfo buffer_info = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
        .size = size,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    VK_CHECK(vkCreateBuffer(r->device, &buffer_info, NULL, &buffer));

    VkMemoryRequirements requirements;
    vkGetBufferMemoryRequirements(r->device, buffer, &requirements);

    VkMemoryAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .allocationSize = requirements.size,
        .memoryTypeIndex = pgraph_vk_get_memory_type(
            pg, requirements.memoryTypeBits,
            VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                VK_MEMORY_PROPERTY_HOST_COHERENT_BIT),
    };
    VK_CHECK(vkAllocateMemory(r->device, &alloc_info, NULL, &memory));
    VK_CHECK(vkBindBufferMemory(r->device, buffer, memory, 0));

    VkCommandBuffer cmd = pgraph_vk_begin_single_time_commands(pg);
    pgraph_vk_transition_image_layout(pg, cmd, d->image,
                                      VK_FORMAT_R8G8B8A8_UNORM,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                                      VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL);

    VkBufferImageCopy region = {
        .imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .imageSubresource.layerCount = 1,
        .imageExtent.width = (uint32_t)d->width,
        .imageExtent.height = (uint32_t)d->height,
        .imageExtent.depth = 1,
    };
    vkCmdCopyImageToBuffer(cmd, d->image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                           buffer, 1, &region);

    pgraph_vk_transition_image_layout(pg, cmd, d->image,
                                      VK_FORMAT_R8G8B8A8_UNORM,
                                      VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                                      VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    pgraph_vk_end_single_time_commands(pg, cmd);
    pgraph_vk_wait_last_aux_command(pg);

    void *mapped = NULL;
    if (vkMapMemory(r->device, memory, 0, size, 0, &mapped) == VK_SUCCESS) {
        pixels = g_malloc(size);
        memcpy(pixels, mapped, size);
        vkUnmapMemory(r->device, memory);
        if (width != NULL) {
            *width = (uint32_t)d->width;
        }
        if (height != NULL) {
            *height = (uint32_t)d->height;
        }
    }

    vkDestroyBuffer(r->device, buffer, NULL);
    vkFreeMemory(r->device, memory, NULL);
    return pixels;
}
