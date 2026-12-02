/*
 * XGrid Vulkan presenter.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The NV2A Vulkan renderer draws the composed display image. This file owns
 * the platform swapchain, the final filter pass and presentation. It registers
 * a frame sink, so the render loop presents a VkImage without a GL bridge.
 */

#include "qemu/osdep.h"

#include <math.h>

#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/pgraph/pgraph.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-screenshot.h"
#include "ui/xemu-widescreen.h"
#include "xgrid-core/display/xgrid-display.h"
#include "xgrid-core/display/xgrid-frame-sink.h"
#include "xgrid-core/events/xgrid-events.h"
#include "xgrid-core/settings/xgrid-settings.h"

#include "present-shader.h"
#include "renderer.h"

#define PRESENTER_MAX_IMAGES 8
#define PRESENTER_FRAMES 1

typedef struct PresentPush {
    float scale[2];
    int32_t view_pass;
} PresentPush;

typedef struct PresentParams {
    int32_t present_filter;
    float frame_size[2];
    float color_adjust[4];
    float overscan;
    float padding[3];
} PresentParams;

typedef struct PresentTarget {
    VkFormat format;
    VkRenderPass render_pass;
    VkPipeline pipeline;
} PresentTarget;

typedef struct PGRAPHVkPresenter {
    VkSwapchainKHR swapchain;
    VkFormat format;
    VkColorSpaceKHR color_space;
    VkExtent2D extent;
    uint32_t image_count;
    VkImage images[PRESENTER_MAX_IMAGES];
    VkImageView views[PRESENTER_MAX_IMAGES];
    VkFramebuffer framebuffers[PRESENTER_MAX_IMAGES];
    VkSemaphore render_finished[PRESENTER_MAX_IMAGES];
    bool swapchain_dirty;

    PresentTarget target;
    VkPipelineLayout pipeline_layout;
    VkDescriptorSetLayout descriptor_set_layout;
    VkDescriptorPool descriptor_pool;
    VkDescriptorSet source_set;
    VkDescriptorSet fsr_set;
    VkSampler sampler;
    VkShaderModule vertex_shader;
    VkShaderModule fragment_shader;

    VkBuffer params_buffer[PRESENTER_FRAMES];
    VkDeviceMemory params_memory[PRESENTER_FRAMES];
    PresentParams *params_mapped[PRESENTER_FRAMES];
    VkBuffer palette_buffer[PRESENTER_FRAMES];
    VkDeviceMemory palette_memory[PRESENTER_FRAMES];
    uint32_t *palette_mapped[PRESENTER_FRAMES];

    VkCommandBuffer command_buffers[PRESENTER_FRAMES];
    VkSemaphore image_available[PRESENTER_FRAMES];
    intptr_t bound_view;

    VkImage fsr_image;
    VkImageView fsr_view;
    VkDeviceMemory fsr_memory;
    VkFramebuffer fsr_framebuffer;
    VkExtent2D fsr_extent;

    VkImage readback_image;
    VkImageView readback_view;
    VkDeviceMemory readback_memory;
    VkFramebuffer readback_framebuffer;
    VkExtent2D readback_extent;
    VkBuffer readback_buffer;
    VkDeviceMemory readback_memory_host;
    void *readback_mapped;
    size_t readback_size;

    /* Software/VGA surface uploaded when NV2A has no hardware surface. */
    VkImage vga_image;
    VkImageView vga_view;
    VkDeviceMemory vga_memory;
    VkExtent2D vga_extent;
    VkBuffer vga_buffer;
    VkDeviceMemory vga_buffer_memory;
    void *vga_mapped;
    size_t vga_size;
    bool vga_flip;

    bool active;
} PGRAPHVkPresenter;

static const char *const present_vertex_glsl =
    "#version 450\n"
    "layout(push_constant) uniform PresentPush {\n"
    "    vec2 scale;\n"
    "    int view_pass;\n"
    "} push;\n"
    "layout(location = 0) out vec2 Texcoord;\n"
    "void main()\n"
    "{\n"
    "    vec2 pos = vec2(float((gl_VertexIndex << 1) & 2),\n"
    "                    float(gl_VertexIndex & 2));\n"
    "    Texcoord = pos;\n"
    "    gl_Position = vec4((pos * 2.0 - 1.0) * push.scale, 0.0, 1.0);\n"
    "}\n";

static bool upload_vga_frame(PGRAPHState *pg, PGRAPHVkPresenter *p,
                             const XGridFrameSurface *frame, bool flip);

static uint32_t find_memory_type(PGRAPHState *pg, uint32_t bits,
                                 VkMemoryPropertyFlags properties)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkPhysicalDeviceMemoryProperties memory;

    vkGetPhysicalDeviceMemoryProperties(r->physical_device, &memory);
    for (uint32_t i = 0; i < memory.memoryTypeCount; i++) {
        if ((bits & (1u << i)) &&
            (memory.memoryTypes[i].propertyFlags & properties) == properties) {
            return i;
        }
    }

    return UINT32_MAX;
}

static bool create_buffer(PGRAPHState *pg, VkDeviceSize size,
                          VkBufferUsageFlags usage,
                          VkMemoryPropertyFlags properties, VkBuffer *buffer,
                          VkDeviceMemory *memory, void **mapped)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkBufferCreateInfo buffer_info = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
        .size = size,
        .usage = usage,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    VkMemoryRequirements requirements;
    uint32_t type;

    if (vkCreateBuffer(r->device, &buffer_info, NULL, buffer) != VK_SUCCESS) {
        return false;
    }

    vkGetBufferMemoryRequirements(r->device, *buffer, &requirements);
    type = find_memory_type(pg, requirements.memoryTypeBits, properties);
    if (type == UINT32_MAX) {
        vkDestroyBuffer(r->device, *buffer, NULL);
        *buffer = VK_NULL_HANDLE;
        return false;
    }

    VkMemoryAllocateInfo allocate_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .allocationSize = requirements.size,
        .memoryTypeIndex = type,
    };
    if (vkAllocateMemory(r->device, &allocate_info, NULL, memory) !=
        VK_SUCCESS) {
        vkDestroyBuffer(r->device, *buffer, NULL);
        *buffer = VK_NULL_HANDLE;
        return false;
    }

    vkBindBufferMemory(r->device, *buffer, *memory, 0);
    if (mapped != NULL &&
        vkMapMemory(r->device, *memory, 0, VK_WHOLE_SIZE, 0, mapped) !=
            VK_SUCCESS) {
        *mapped = NULL;
    }
    return true;
}

static bool create_image(PGRAPHState *pg, VkFormat format, uint32_t width,
                         uint32_t height, VkImageUsageFlags usage,
                         VkImage *image, VkDeviceMemory *memory,
                         VkImageView *view)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkImageCreateInfo image_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .imageType = VK_IMAGE_TYPE_2D,
        .extent = { width, height, 1 },
        .mipLevels = 1,
        .arrayLayers = 1,
        .format = format,
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        .usage = usage,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    VkMemoryRequirements requirements;
    uint32_t type;

    if (vkCreateImage(r->device, &image_info, NULL, image) != VK_SUCCESS) {
        return false;
    }

    vkGetImageMemoryRequirements(r->device, *image, &requirements);
    type = find_memory_type(pg, requirements.memoryTypeBits,
                            VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
    if (type == UINT32_MAX) {
        vkDestroyImage(r->device, *image, NULL);
        *image = VK_NULL_HANDLE;
        return false;
    }

    VkMemoryAllocateInfo allocate_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .allocationSize = requirements.size,
        .memoryTypeIndex = type,
    };
    if (vkAllocateMemory(r->device, &allocate_info, NULL, memory) !=
        VK_SUCCESS) {
        vkDestroyImage(r->device, *image, NULL);
        *image = VK_NULL_HANDLE;
        return false;
    }

    vkBindImageMemory(r->device, *image, *memory, 0);

    VkImageViewCreateInfo view_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
        .image = *image,
        .viewType = VK_IMAGE_VIEW_TYPE_2D,
        .format = format,
        .subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .subresourceRange.levelCount = 1,
        .subresourceRange.layerCount = 1,
    };
    if (vkCreateImageView(r->device, &view_info, NULL, view) != VK_SUCCESS) {
        vkDestroyImage(r->device, *image, NULL);
        vkFreeMemory(r->device, *memory, NULL);
        *image = VK_NULL_HANDLE;
        *memory = VK_NULL_HANDLE;
        return false;
    }

    return true;
}

static void destroy_image(PGRAPHVkState *r, VkImage *image,
                          VkDeviceMemory *memory, VkImageView *view)
{
    if (*view != VK_NULL_HANDLE) {
        vkDestroyImageView(r->device, *view, NULL);
        *view = VK_NULL_HANDLE;
    }
    if (*image != VK_NULL_HANDLE) {
        vkDestroyImage(r->device, *image, NULL);
        *image = VK_NULL_HANDLE;
    }
    if (*memory != VK_NULL_HANDLE) {
        vkFreeMemory(r->device, *memory, NULL);
        *memory = VK_NULL_HANDLE;
    }
}

static void destroy_target(PGRAPHVkState *r, PresentTarget *target)
{
    if (target->pipeline != VK_NULL_HANDLE) {
        vkDestroyPipeline(r->device, target->pipeline, NULL);
        target->pipeline = VK_NULL_HANDLE;
    }
    if (target->render_pass != VK_NULL_HANDLE) {
        vkDestroyRenderPass(r->device, target->render_pass, NULL);
        target->render_pass = VK_NULL_HANDLE;
    }
}

static bool create_render_target(PGRAPHState *pg, PresentTarget *target,
                                 VkFormat format)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;

    destroy_target(r, target);
    target->format = format;

    VkAttachmentDescription attachment = {
        .format = format,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR,
        .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
        .stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE,
        .stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        .finalLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
    };
    VkAttachmentReference reference = {
        .attachment = 0,
        .layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
    };
    VkSubpassDescription subpass = {
        .pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS,
        .colorAttachmentCount = 1,
        .pColorAttachments = &reference,
    };
    VkSubpassDependency dependency = {
        .srcSubpass = VK_SUBPASS_EXTERNAL,
        .dstSubpass = 0,
        .srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
        .dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
        .srcAccessMask = 0,
        .dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT,
    };
    VkRenderPassCreateInfo render_pass_info = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO,
        .attachmentCount = 1,
        .pAttachments = &attachment,
        .subpassCount = 1,
        .pSubpasses = &subpass,
        .dependencyCount = 1,
        .pDependencies = &dependency,
    };
    if (vkCreateRenderPass(r->device, &render_pass_info, NULL,
                           &target->render_pass) != VK_SUCCESS) {
        return false;
    }

    VkPipelineShaderStageCreateInfo stages[2] = {
        {
            .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .stage = VK_SHADER_STAGE_VERTEX_BIT,
            .module = p->vertex_shader,
            .pName = "main",
        },
        {
            .sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
            .module = p->fragment_shader,
            .pName = "main",
        },
    };
    VkPipelineVertexInputStateCreateInfo vertex_input = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO,
    };
    VkPipelineInputAssemblyStateCreateInfo input_assembly = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
        .topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST,
    };
    VkPipelineViewportStateCreateInfo viewport_state = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
        .viewportCount = 1,
        .scissorCount = 1,
    };
    VkPipelineRasterizationStateCreateInfo rasterization = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
        .polygonMode = VK_POLYGON_MODE_FILL,
        .cullMode = VK_CULL_MODE_NONE,
        .frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE,
        .lineWidth = 1.0f,
    };
    VkPipelineMultisampleStateCreateInfo multisample = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
        .rasterizationSamples = VK_SAMPLE_COUNT_1_BIT,
    };
    VkPipelineColorBlendAttachmentState blend_attachment = {
        .colorWriteMask = VK_COLOR_COMPONENT_R_BIT |
                          VK_COLOR_COMPONENT_G_BIT |
                          VK_COLOR_COMPONENT_B_BIT |
                          VK_COLOR_COMPONENT_A_BIT,
    };
    VkPipelineColorBlendStateCreateInfo blend = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
        .attachmentCount = 1,
        .pAttachments = &blend_attachment,
    };
    VkDynamicState dynamic_states[] = {
        VK_DYNAMIC_STATE_VIEWPORT,
        VK_DYNAMIC_STATE_SCISSOR,
    };
    VkPipelineDynamicStateCreateInfo dynamic = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
        .dynamicStateCount = ARRAY_SIZE(dynamic_states),
        .pDynamicStates = dynamic_states,
    };
    VkGraphicsPipelineCreateInfo pipeline_info = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .stageCount = ARRAY_SIZE(stages),
        .pStages = stages,
        .pVertexInputState = &vertex_input,
        .pInputAssemblyState = &input_assembly,
        .pViewportState = &viewport_state,
        .pRasterizationState = &rasterization,
        .pMultisampleState = &multisample,
        .pColorBlendState = &blend,
        .pDynamicState = &dynamic,
        .layout = p->pipeline_layout,
        .renderPass = target->render_pass,
        .subpass = 0,
    };

    return vkCreateGraphicsPipelines(r->device, VK_NULL_HANDLE, 1,
                                     &pipeline_info, NULL,
                                     &target->pipeline) == VK_SUCCESS;
}

static void destroy_swapchain(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;

    if (p == NULL || p->swapchain == VK_NULL_HANDLE) {
        return;
    }

    vkDeviceWaitIdle(r->device);
    for (uint32_t i = 0; i < p->image_count; i++) {
        if (p->framebuffers[i] != VK_NULL_HANDLE) {
            vkDestroyFramebuffer(r->device, p->framebuffers[i], NULL);
            p->framebuffers[i] = VK_NULL_HANDLE;
        }
        if (p->views[i] != VK_NULL_HANDLE) {
            vkDestroyImageView(r->device, p->views[i], NULL);
            p->views[i] = VK_NULL_HANDLE;
        }
        if (p->render_finished[i] != VK_NULL_HANDLE) {
            vkDestroySemaphore(r->device, p->render_finished[i], NULL);
            p->render_finished[i] = VK_NULL_HANDLE;
        }
    }
    vkDestroySwapchainKHR(r->device, p->swapchain, NULL);
    p->swapchain = VK_NULL_HANDLE;
    p->image_count = 0;
}

static bool choose_surface_format(PGRAPHVkState *r, VkSurfaceFormatKHR *format)
{
    uint32_t count = 0;
    VkSurfaceFormatKHR *formats;

    if (vkGetPhysicalDeviceSurfaceFormatsKHR(r->physical_device, r->surface,
                                             &count, NULL) != VK_SUCCESS ||
        count == 0) {
        return false;
    }

    formats = g_malloc_n(count, sizeof(*formats));
    vkGetPhysicalDeviceSurfaceFormatsKHR(r->physical_device, r->surface,
                                         &count, formats);

    *format = formats[0];
    for (uint32_t i = 0; i < count; i++) {
        if (formats[i].format == VK_FORMAT_B8G8R8A8_UNORM ||
            formats[i].format == VK_FORMAT_R8G8B8A8_UNORM) {
            *format = formats[i];
            break;
        }
    }
    g_free(formats);
    return true;
}

static VkPresentModeKHR choose_present_mode(PGRAPHVkState *r)
{
    uint32_t count = 0;
    VkPresentModeKHR *modes;

    if (vkGetPhysicalDeviceSurfacePresentModesKHR(r->physical_device,
                                                  r->surface, &count,
                                                  NULL) != VK_SUCCESS ||
        count == 0) {
        return VK_PRESENT_MODE_FIFO_KHR;
    }

    modes = g_malloc_n(count, sizeof(*modes));
    vkGetPhysicalDeviceSurfacePresentModesKHR(r->physical_device, r->surface,
                                              &count, modes);

    VkPresentModeKHR chosen = VK_PRESENT_MODE_FIFO_KHR;
    for (uint32_t i = 0; i < count; i++) {
        if (modes[i] == VK_PRESENT_MODE_MAILBOX_KHR) {
            chosen = modes[i];
            break;
        }
    }
    if (chosen == VK_PRESENT_MODE_FIFO_KHR) {
        for (uint32_t i = 0; i < count; i++) {
            if (modes[i] == VK_PRESENT_MODE_IMMEDIATE_KHR) {
                chosen = modes[i];
                break;
            }
        }
    }
    g_free(modes);
    return chosen;
}

static bool create_swapchain(PGRAPHState *pg, int width, int height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;
    VkSurfaceCapabilitiesKHR capabilities;
    VkSurfaceFormatKHR surface_format;
    VkExtent2D extent;
    uint32_t image_count;
    VkImage *images;
    VkResult result;

    if (r->surface == VK_NULL_HANDLE || width <= 0 || height <= 0) {
        return false;
    }

    result = vkGetPhysicalDeviceSurfaceCapabilitiesKHR(
        r->physical_device, r->surface, &capabilities);
    if (result != VK_SUCCESS) {
        return false;
    }
    if (!choose_surface_format(r, &surface_format)) {
        return false;
    }

    if (capabilities.currentExtent.width != UINT32_MAX) {
        extent = capabilities.currentExtent;
    } else {
        extent.width = CLAMP((uint32_t)width, capabilities.minImageExtent.width,
                             capabilities.maxImageExtent.width);
        extent.height = CLAMP((uint32_t)height,
                              capabilities.minImageExtent.height,
                              capabilities.maxImageExtent.height);
    }
    if (extent.width == 0 || extent.height == 0) {
        return false;
    }

    image_count = capabilities.minImageCount + 2;
    if (capabilities.maxImageCount > 0 &&
        image_count > capabilities.maxImageCount) {
        image_count = capabilities.maxImageCount;
    }
    if (image_count > PRESENTER_MAX_IMAGES) {
        image_count = PRESENTER_MAX_IMAGES;
    }

    VkSwapchainCreateInfoKHR create_info = {
        .sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
        .surface = r->surface,
        .minImageCount = image_count,
        .imageFormat = surface_format.format,
        .imageColorSpace = surface_format.colorSpace,
        .imageExtent = extent,
        .imageArrayLayers = 1,
        .imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT,
        .imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .preTransform = capabilities.currentTransform,
        .compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
        .presentMode = choose_present_mode(r),
        .clipped = VK_TRUE,
        .oldSwapchain = VK_NULL_HANDLE,
    };

    result = vkCreateSwapchainKHR(r->device, &create_info, NULL, &p->swapchain);
    if (result != VK_SUCCESS) {
        p->swapchain = VK_NULL_HANDLE;
        return false;
    }

    if (p->target.format != surface_format.format ||
        p->target.render_pass == VK_NULL_HANDLE) {
        if (!create_render_target(pg, &p->target, surface_format.format)) {
            destroy_swapchain(pg);
            return false;
        }
    }

    p->format = surface_format.format;
    p->color_space = surface_format.colorSpace;
    p->extent = extent;
    p->image_count = 0;
    result = vkGetSwapchainImagesKHR(r->device, p->swapchain, &p->image_count,
                                     NULL);
    if (result != VK_SUCCESS || p->image_count == 0 ||
        p->image_count > PRESENTER_MAX_IMAGES) {
        destroy_swapchain(pg);
        return false;
    }

    images = g_malloc_n(p->image_count, sizeof(*images));
    result = vkGetSwapchainImagesKHR(r->device, p->swapchain, &p->image_count,
                                     images);
    if (result != VK_SUCCESS) {
        g_free(images);
        destroy_swapchain(pg);
        return false;
    }

    for (uint32_t i = 0; i < p->image_count; i++) {
        p->images[i] = images[i];

        VkImageViewCreateInfo view_info = {
            .sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
            .image = images[i],
            .viewType = VK_IMAGE_VIEW_TYPE_2D,
            .format = p->format,
            .subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
            .subresourceRange.levelCount = 1,
            .subresourceRange.layerCount = 1,
        };
        if (vkCreateImageView(r->device, &view_info, NULL, &p->views[i]) !=
            VK_SUCCESS) {
            g_free(images);
            destroy_swapchain(pg);
            return false;
        }

        VkFramebufferCreateInfo framebuffer_info = {
            .sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
            .renderPass = p->target.render_pass,
            .attachmentCount = 1,
            .pAttachments = &p->views[i],
            .width = p->extent.width,
            .height = p->extent.height,
            .layers = 1,
        };
        if (vkCreateFramebuffer(r->device, &framebuffer_info, NULL,
                                &p->framebuffers[i]) != VK_SUCCESS) {
            g_free(images);
            destroy_swapchain(pg);
            return false;
        }

        VkSemaphoreCreateInfo semaphore_info = {
            .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
        };
        if (vkCreateSemaphore(r->device, &semaphore_info, NULL,
                              &p->render_finished[i]) != VK_SUCCESS) {
            g_free(images);
            destroy_swapchain(pg);
            return false;
        }
    }

    g_free(images);
    p->swapchain_dirty = false;
    fprintf(stderr, "Vulkan presenter: swapchain %ux%u (%u images, mode %d)\n",
            p->extent.width, p->extent.height, p->image_count,
            (int)create_info.presentMode);
    return true;
}

static void transition_image(PGRAPHVkState *r, VkCommandBuffer cmd,
                             VkImage image, VkImageLayout from,
                             VkImageLayout to, bool is_swapchain)
{
    VkImageMemoryBarrier barrier = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
        .oldLayout = from,
        .newLayout = to,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .image = image,
        .subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .subresourceRange.levelCount = 1,
        .subresourceRange.layerCount = 1,
    };
    VkPipelineStageFlags src_stage = VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
    VkPipelineStageFlags dst_stage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;

    if (from == VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL) {
        barrier.srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
        src_stage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    } else if (from == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL) {
        barrier.srcAccessMask = VK_ACCESS_SHADER_READ_BIT;
        src_stage = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
    } else if (from == VK_IMAGE_LAYOUT_PRESENT_SRC_KHR) {
        barrier.srcAccessMask = 0;
        src_stage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    }

    if (to == VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL) {
        barrier.dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
        dst_stage = VK_PIPELINE_STAGE_TRANSFER_BIT;
    } else if (to == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL) {
        barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
        dst_stage = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
    } else if (to == VK_IMAGE_LAYOUT_PRESENT_SRC_KHR) {
        barrier.dstAccessMask = 0;
        dst_stage = VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT;
    } else {
        barrier.dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
    }

    vkCmdPipelineBarrier(cmd, src_stage, dst_stage, 0, 0, NULL, 0, NULL, 1,
                         &barrier);
}

static void update_params(PGRAPHState *pg, PGRAPHVkPresenter *p,
                          const XGridFrameSurface *frame, uint32_t slot)
{
    PresentParams *params = p->params_mapped[slot];
    const uint8_t *palette = nv2a_get_dac_palette();
    int brightness = 0;
    int contrast = 0;
    int saturation = 0;
    int gamma = 100;
    int overscan = 0;

    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);
    (void)xgrid_present_geometry(NULL, &overscan);

    params->present_filter = xgrid_present_filter();
    params->frame_size[0] = (float)frame->width;
    params->frame_size[1] = (float)frame->height;
    params->color_adjust[0] = brightness / 100.0f;
    params->color_adjust[1] = contrast / 100.0f;
    params->color_adjust[2] = saturation / 100.0f;
    params->color_adjust[3] = gamma / 100.0f;
    params->overscan = overscan / 100.0f;

    for (int i = 0; i < 256; i++) {
        p->palette_mapped[slot][i] = (palette[i * 3 + 2] << 16) |
                                     (palette[i * 3 + 1] << 8) |
                                     palette[i * 3];
    }
}

static float display_aspect_ratio(int width, int height)
{
    switch (g_config.display.ui.aspect_ratio) {
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_NATIVE:
        return (float)width / (float)height;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_16X9:
        return 16.0f / 9.0f;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_4X3:
        return 4.0f / 3.0f;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_AUTO:
    default:
        return xemu_get_widescreen() ? 16.0f / 9.0f : 4.0f / 3.0f;
    }
}

static void compute_scale(int width, int height, int tw, int th, float scale[2])
{
    if (g_config.display.ui.fit == CONFIG_DISPLAY_UI_FIT_STRETCH) {
        scale[0] = 1.0f;
        scale[1] = 1.0f;
    } else if (g_config.display.ui.fit == CONFIG_DISPLAY_UI_FIT_CENTER) {
        float ratio = display_aspect_ratio(tw, th);
        scale[0] = ratio * (float)th / (float)width;
        scale[1] = (float)th / (float)height;
    } else {
        float ratio = display_aspect_ratio(tw, th);
        float window_ratio = (float)width / (float)height;
        if (window_ratio >= ratio) {
            scale[0] = ratio / window_ratio;
            scale[1] = 1.0f;
        } else {
            scale[0] = 1.0f;
            scale[1] = window_ratio / ratio;
        }
    }

    int integer_scale = 0;
    (void)xgrid_present_geometry(&integer_scale, NULL);
    if (integer_scale && tw > 0 && th > 0) {
        float ratio = display_aspect_ratio(tw, th);
        float logical_w = ratio * (float)th;
        float fit = fminf((float)width / logical_w, (float)height / (float)th);
        int multiple = (int)floorf(fit);
        if (multiple >= 1) {
            scale[0] = logical_w * (float)multiple / (float)width;
            scale[1] = (float)(th * multiple) / (float)height;
        }
    }
}

static bool ensure_fsr_target(PGRAPHState *pg, PGRAPHVkPresenter *p,
                              uint32_t width, uint32_t height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (p->fsr_image != VK_NULL_HANDLE && p->fsr_extent.width == width &&
        p->fsr_extent.height == height) {
        return true;
    }

    if (p->fsr_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(r->device, p->fsr_framebuffer, NULL);
        p->fsr_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(r, &p->fsr_image, &p->fsr_memory, &p->fsr_view);

    if (!create_image(pg, p->target.format, width, height,
                      VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                          VK_IMAGE_USAGE_SAMPLED_BIT,
                      &p->fsr_image, &p->fsr_memory, &p->fsr_view)) {
        return false;
    }

    VkFramebufferCreateInfo framebuffer_info = {
        .sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
        .renderPass = p->target.render_pass,
        .attachmentCount = 1,
        .pAttachments = &p->fsr_view,
        .width = width,
        .height = height,
        .layers = 1,
    };
    if (vkCreateFramebuffer(r->device, &framebuffer_info, NULL,
                            &p->fsr_framebuffer) != VK_SUCCESS) {
        return false;
    }

    p->fsr_extent = (VkExtent2D){ width, height };
    return true;
}

static void record_draw(PGRAPHState *pg, PGRAPHVkPresenter *p,
                        VkCommandBuffer cmd, VkFramebuffer framebuffer,
                        VkExtent2D extent, VkDescriptorSet descriptor_set,
                        float scale_x, float scale_y, int pass)
{
    VkClearValue clear = {
        .color = { .float32 = { 0.0f, 0.0f, 0.0f, 1.0f } },
    };
    VkRenderPassBeginInfo begin = {
        .sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
        .renderPass = p->target.render_pass,
        .framebuffer = framebuffer,
        .renderArea.extent = extent,
        .clearValueCount = 1,
        .pClearValues = &clear,
    };
    PresentPush push = {
        .scale = { scale_x, scale_y },
        .view_pass = pass,
    };
    VkViewport viewport = {
        .width = (float)extent.width,
        .height = (float)extent.height,
        .minDepth = 0.0f,
        .maxDepth = 1.0f,
    };
    VkRect2D scissor = { .extent = extent };

    vkCmdBeginRenderPass(cmd, &begin, VK_SUBPASS_CONTENTS_INLINE);
    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, p->target.pipeline);
    vkCmdBindDescriptorSets(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                            p->pipeline_layout, 0, 1, &descriptor_set, 0, NULL);
    vkCmdPushConstants(cmd, p->pipeline_layout,
                       VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT,
                       0, sizeof(push), &push);
    vkCmdSetViewport(cmd, 0, 1, &viewport);
    vkCmdSetScissor(cmd, 0, 1, &scissor);
    vkCmdDraw(cmd, 3, 1, 0, 0);
    vkCmdEndRenderPass(cmd);
}

static bool ensure_readback_target(PGRAPHState *pg, PGRAPHVkPresenter *p,
                                   uint32_t width, uint32_t height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (p->readback_image != VK_NULL_HANDLE &&
        p->readback_extent.width == width &&
        p->readback_extent.height == height) {
        return true;
    }

    vkDeviceWaitIdle(r->device);
    if (p->readback_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(r->device, p->readback_framebuffer, NULL);
        p->readback_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(r, &p->readback_image, &p->readback_memory, &p->readback_view);
    if (p->readback_mapped != NULL) {
        vkUnmapMemory(r->device, p->readback_memory_host);
        p->readback_mapped = NULL;
    }
    if (p->readback_buffer != VK_NULL_HANDLE) {
        vkDestroyBuffer(r->device, p->readback_buffer, NULL);
        p->readback_buffer = VK_NULL_HANDLE;
    }
    if (p->readback_memory_host != VK_NULL_HANDLE) {
        vkFreeMemory(r->device, p->readback_memory_host, NULL);
        p->readback_memory_host = VK_NULL_HANDLE;
    }

    if (!create_image(pg, p->target.format, width, height,
                      VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                          VK_IMAGE_USAGE_TRANSFER_SRC_BIT,
                      &p->readback_image, &p->readback_memory,
                      &p->readback_view)) {
        return false;
    }

    VkFramebufferCreateInfo framebuffer_info = {
        .sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
        .renderPass = p->target.render_pass,
        .attachmentCount = 1,
        .pAttachments = &p->readback_view,
        .width = width,
        .height = height,
        .layers = 1,
    };
    if (vkCreateFramebuffer(r->device, &framebuffer_info, NULL,
                            &p->readback_framebuffer) != VK_SUCCESS) {
        return false;
    }

    p->readback_size = (size_t)width * height * 4;
    if (!create_buffer(pg, p->readback_size, VK_BUFFER_USAGE_TRANSFER_DST_BIT,
                       VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                           VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                       &p->readback_buffer, &p->readback_memory_host,
                       &p->readback_mapped)) {
        return false;
    }

    p->readback_extent = (VkExtent2D){ width, height };
    return true;
}

static bool render_readback(PGRAPHState *pg, const XGridFrameSurface *frame,
                            int width, int height)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;
    int filter;
    float scale[2];

    if (p == NULL || !p->active || frame == NULL || width <= 0 || height <= 0) {
        return false;
    }

    vkDeviceWaitIdle(r->device);
    if (!ensure_readback_target(pg, p, (uint32_t)width, (uint32_t)height)) {
        return false;
    }

    if (frame->kind == XGRID_FRAME_KIND_MEMORY) {
        if (!upload_vga_frame(pg, p, frame, p->vga_flip)) {
            return false;
        }
    }

    update_params(pg, p, frame, 0);

    if (frame->kind != XGRID_FRAME_KIND_MEMORY &&
        p->bound_view != frame->view) {
        VkDescriptorImageInfo image_info = {
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = (VkImageView)frame->view,
            .sampler = p->sampler,
        };
        VkWriteDescriptorSet write = {
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = p->source_set,
            .dstBinding = 0,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .pImageInfo = &image_info,
        };
        vkUpdateDescriptorSets(r->device, 1, &write, 0, NULL);
        p->bound_view = frame->view;
    }

    VkCommandBuffer cmd = p->command_buffers[0];
    vkResetCommandBuffer(cmd, 0);
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    vkBeginCommandBuffer(cmd, &begin_info);

    filter = xgrid_present_filter();
    compute_scale(width, height, (int)frame->width, (int)frame->height, scale);

    transition_image(r, cmd, p->readback_image, VK_IMAGE_LAYOUT_UNDEFINED,
                     VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, false);

    if (filter == XGRID_FILTER_FSR && frame->width > 0 && frame->height > 0) {
        uint32_t fsr_width = MAX(1u, (uint32_t)(frame->width * scale[0] + 0.5f));
        uint32_t fsr_height =
            MAX(1u, (uint32_t)(frame->height * scale[1] + 0.5f));
        if (!ensure_fsr_target(pg, p, fsr_width, fsr_height)) {
            vkEndCommandBuffer(cmd);
            return false;
        }

        VkDescriptorImageInfo fsr_info = {
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = p->fsr_view,
            .sampler = p->sampler,
        };
        VkWriteDescriptorSet fsr_write = {
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = p->fsr_set,
            .dstBinding = 0,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .pImageInfo = &fsr_info,
        };
        vkUpdateDescriptorSets(r->device, 1, &fsr_write, 0, NULL);

        transition_image(r, cmd, p->fsr_image, VK_IMAGE_LAYOUT_UNDEFINED,
                         VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, false);
        record_draw(pg, p, cmd, p->fsr_framebuffer, p->fsr_extent,
                    p->source_set, 1.0f, 1.0f, 0);
        transition_image(r, cmd, p->fsr_image,
                         VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                         VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, false);
        record_draw(pg, p, cmd, p->readback_framebuffer,
                    p->readback_extent, p->fsr_set, scale[0], scale[1], 1);
    } else {
        record_draw(pg, p, cmd, p->readback_framebuffer, p->readback_extent,
                    p->source_set, scale[0], scale[1], 0);
    }

    transition_image(r, cmd, p->readback_image,
                     VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                     VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, false);

    VkBufferImageCopy region = {
        .imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .imageSubresource.layerCount = 1,
        .imageExtent = { p->readback_extent.width, p->readback_extent.height,
                         1 },
    };
    vkCmdCopyImageToBuffer(cmd, p->readback_image,
                           VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                           p->readback_buffer, 1, &region);
    vkEndCommandBuffer(cmd);

    VkSubmitInfo submit = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .commandBufferCount = 1,
        .pCommandBuffers = &cmd,
    };
    if (vkQueueSubmit(r->queue, 1, &submit, VK_NULL_HANDLE) != VK_SUCCESS) {
        return false;
    }
    vkQueueWaitIdle(r->queue);
    return true;
}

static bool sink_read_bgra(void *opaque, const XGridFrameSurface *frame,
                           bool flip, void **pixels, int *width, int *height,
                           int *stride)
{
    PGRAPHState *pg = opaque;
    PGRAPHVkPresenter *p = pg->vk_renderer_state->presenter;
    void *copy;
    size_t size;
    (void)flip;

    if (p == NULL || p->extent.width == 0 || p->extent.height == 0 ||
        pixels == NULL) {
        return false;
    }

    if (!render_readback(pg, frame, p->extent.width, p->extent.height)) {
        return false;
    }

    size = (size_t)p->extent.width * p->extent.height * 4;
    copy = g_malloc(size);
    memcpy(copy, p->readback_mapped, size);
    *pixels = copy;
    if (width != NULL) {
        *width = (int)p->extent.width;
    }
    if (height != NULL) {
        *height = (int)p->extent.height;
    }
    if (stride != NULL) {
        *stride = (int)p->extent.width * 4;
    }
    return true;
}

static bool sink_save_screenshot(void *opaque, const XGridFrameSurface *frame,
                                 bool flip)
{
    PGRAPHState *pg = opaque;
    PGRAPHVkPresenter *p = pg->vk_renderer_state->presenter;
    (void)flip;

    if (p == NULL || p->extent.width == 0 || p->extent.height == 0) {
        return false;
    }
    if (!render_readback(pg, frame, p->extent.width, p->extent.height)) {
        return false;
    }

    bool ok = xemu_screenshot_save_bgra(p->readback_mapped, p->extent.width,
                                        p->extent.height, false);
    return ok;
}

static bool sink_thumbnail_png(void *opaque, const XGridFrameSurface *frame,
                               void **png, size_t *size)
{
    PGRAPHState *pg = opaque;
    PGRAPHVkPresenter *p = pg->vk_renderer_state->presenter;
    uint32_t width;
    uint32_t height;
    float scale;

    if (p == NULL || p->extent.width == 0 || p->extent.height == 0) {
        return false;
    }

    width = p->extent.width;
    height = p->extent.height;
    scale = MIN(320.0f / (float)width, 240.0f / (float)height);
    if (scale < 1.0f) {
        width = MAX(1u, (uint32_t)(width * scale));
        height = MAX(1u, (uint32_t)(height * scale));
    }

    if (!render_readback(pg, frame, width, height)) {
        return false;
    }

    return xemu_screenshot_encode_bgra(p->readback_mapped, width, height, false,
                                       png, size);
}

static bool upload_vga_frame(PGRAPHState *pg, PGRAPHVkPresenter *p,
                             const XGridFrameSurface *frame, bool flip)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    uint32_t width = frame->width;
    uint32_t height = frame->height;
    size_t size = (size_t)width * height * 4;
    const uint8_t *source = frame->memory;
    uint8_t *dest;

    if (source == NULL || width == 0 || height == 0) {
        return false;
    }

    vkDeviceWaitIdle(r->device);

    if (p->vga_image == VK_NULL_HANDLE || p->vga_extent.width != width ||
        p->vga_extent.height != height) {
        destroy_image(r, &p->vga_image, &p->vga_memory, &p->vga_view);
        if (p->vga_mapped != NULL) {
            vkUnmapMemory(r->device, p->vga_buffer_memory);
            p->vga_mapped = NULL;
        }
        if (p->vga_buffer != VK_NULL_HANDLE) {
            vkDestroyBuffer(r->device, p->vga_buffer, NULL);
            p->vga_buffer = VK_NULL_HANDLE;
        }
        if (p->vga_buffer_memory != VK_NULL_HANDLE) {
            vkFreeMemory(r->device, p->vga_buffer_memory, NULL);
            p->vga_buffer_memory = VK_NULL_HANDLE;
        }

        if (!create_image(pg, VK_FORMAT_R8G8B8A8_UNORM, width, height,
                          VK_IMAGE_USAGE_SAMPLED_BIT |
                              VK_IMAGE_USAGE_TRANSFER_DST_BIT,
                          &p->vga_image, &p->vga_memory, &p->vga_view) ||
            !create_buffer(pg, size, VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
                           VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                               VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                           &p->vga_buffer, &p->vga_buffer_memory,
                           &p->vga_mapped)) {
            return false;
        }

        p->vga_extent = (VkExtent2D){ width, height };
        p->vga_size = size;
    }

    dest = p->vga_mapped;
    for (uint32_t y = 0; y < height; y++) {
        uint32_t source_y = flip ? height - 1 - y : y;

        if (frame->format == XGRID_FRAME_FORMAT_BGRA8) {
            const uint8_t *row = source + (size_t)source_y * frame->stride;
            uint8_t *out = dest + (size_t)y * width * 4;
            for (uint32_t x = 0; x < width; x++) {
                out[x * 4 + 0] = row[x * 4 + 2];
                out[x * 4 + 1] = row[x * 4 + 1];
                out[x * 4 + 2] = row[x * 4 + 0];
                out[x * 4 + 3] = 0xFF;
            }
        } else if (frame->format == XGRID_FRAME_FORMAT_BGR565) {
            const uint16_t *row =
                (const uint16_t *)(source + (size_t)source_y * frame->stride);
            uint8_t *out = dest + (size_t)y * width * 4;
            for (uint32_t x = 0; x < width; x++) {
                uint16_t pixel = row[x];
                uint8_t r = ((pixel >> 11) & 0x1F) * 255 / 31;
                uint8_t g = ((pixel >> 5) & 0x3F) * 255 / 63;
                uint8_t b = (pixel & 0x1F) * 255 / 31;
                out[x * 4 + 0] = r;
                out[x * 4 + 1] = g;
                out[x * 4 + 2] = b;
                out[x * 4 + 3] = 0xFF;
            }
        } else {
            return false;
        }
    }

    VkCommandBuffer cmd = p->command_buffers[0];
    vkResetCommandBuffer(cmd, 0);
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    vkBeginCommandBuffer(cmd, &begin_info);
    transition_image(r, cmd, p->vga_image, VK_IMAGE_LAYOUT_UNDEFINED,
                     VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, false);
    VkBufferImageCopy region = {
        .imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .imageSubresource.layerCount = 1,
        .imageExtent = { width, height, 1 },
    };
    vkCmdCopyBufferToImage(cmd, p->vga_buffer, p->vga_image,
                           VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    transition_image(r, cmd, p->vga_image,
                     VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                     VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, false);
    vkEndCommandBuffer(cmd);

    VkSubmitInfo submit = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .commandBufferCount = 1,
        .pCommandBuffers = &cmd,
    };
    if (vkQueueSubmit(r->queue, 1, &submit, VK_NULL_HANDLE) != VK_SUCCESS) {
        return false;
    }
    vkQueueWaitIdle(r->queue);

    VkDescriptorImageInfo image_info = {
        .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
        .imageView = p->vga_view,
        .sampler = p->sampler,
    };
    VkWriteDescriptorSet write = {
        .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
        .dstSet = p->source_set,
        .dstBinding = 0,
        .descriptorCount = 1,
        .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
        .pImageInfo = &image_info,
    };
    vkUpdateDescriptorSets(r->device, 1, &write, 0, NULL);
    p->bound_view = (intptr_t)p->vga_view;
    p->vga_flip = flip;
    return true;
}

static bool present_frame(PGRAPHState *pg, const XGridFrameSurface *frame,
                          int width, int height, bool flip)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;
    uint32_t image_index;
    VkResult result;

    if (p == NULL || !p->active || frame == NULL) {
        return false;
    }
    if (frame->kind == XGRID_FRAME_KIND_MEMORY) {
        if (!upload_vga_frame(pg, p, frame, flip)) {
            return false;
        }
    } else if (frame->kind != XGRID_FRAME_KIND_VULKAN_IMAGE ||
               frame->handle == 0) {
        return false;
    }

    if (p->swapchain == VK_NULL_HANDLE || p->swapchain_dirty ||
        p->extent.width != (uint32_t)width ||
        p->extent.height != (uint32_t)height) {
        destroy_swapchain(pg);
        if (!create_swapchain(pg, width, height)) {
            return false;
        }
    }

    vkQueueWaitIdle(r->queue);

    result = vkAcquireNextImageKHR(r->device, p->swapchain, 100000000ull,
                                   p->image_available[0], VK_NULL_HANDLE,
                                   &image_index);

    if (result == VK_TIMEOUT) {
        return false;
    }
    if (result == VK_ERROR_OUT_OF_DATE_KHR) {
        p->swapchain_dirty = true;
        return false;
    }
    if (result != VK_SUCCESS && result != VK_SUBOPTIMAL_KHR) {
        return false;
    }

    update_params(pg, p, frame, 0);

    if (p->bound_view != frame->view) {
        VkDescriptorImageInfo image_info = {
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = (VkImageView)frame->view,
            .sampler = p->sampler,
        };
        VkWriteDescriptorSet write = {
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = p->source_set,
            .dstBinding = 0,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .pImageInfo = &image_info,
        };
        vkUpdateDescriptorSets(r->device, 1, &write, 0, NULL);
        p->bound_view = frame->view;
    }

    VkCommandBuffer cmd = p->command_buffers[0];
    vkResetCommandBuffer(cmd, 0);
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    vkBeginCommandBuffer(cmd, &begin_info);

    int filter = xgrid_present_filter();
    float scale[2];
    compute_scale(width, height, (int)frame->width, (int)frame->height, scale);

    VkImage swapchain_image = p->images[image_index];
    transition_image(r, cmd, swapchain_image, VK_IMAGE_LAYOUT_UNDEFINED,
                     VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, true);

    if (filter == XGRID_FILTER_FSR && frame->width > 0 && frame->height > 0) {
        uint32_t fsr_width = MAX(1u, (uint32_t)(frame->width * scale[0] + 0.5f));
        uint32_t fsr_height =
            MAX(1u, (uint32_t)(frame->height * scale[1] + 0.5f));
        if (!ensure_fsr_target(pg, p, fsr_width, fsr_height)) {
            vkEndCommandBuffer(cmd);
            return false;
        }

        /* Update the FSR descriptor set if the intermediate image changed. */
        VkDescriptorImageInfo fsr_info = {
            .imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
            .imageView = p->fsr_view,
            .sampler = p->sampler,
        };
        VkWriteDescriptorSet fsr_write = {
            .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            .dstSet = p->fsr_set,
            .dstBinding = 0,
            .descriptorCount = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .pImageInfo = &fsr_info,
        };
        vkUpdateDescriptorSets(r->device, 1, &fsr_write, 0, NULL);

        transition_image(r, cmd, p->fsr_image, VK_IMAGE_LAYOUT_UNDEFINED,
                         VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, false);
        record_draw(pg, p, cmd, p->fsr_framebuffer, p->fsr_extent,
                    p->source_set, 1.0f, 1.0f, 0);
        transition_image(r, cmd, p->fsr_image,
                         VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                         VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, false);
        record_draw(pg, p, cmd, p->framebuffers[image_index], p->extent,
                    p->fsr_set, scale[0], scale[1], 1);
    } else {
        record_draw(pg, p, cmd, p->framebuffers[image_index], p->extent,
                    p->source_set, scale[0], scale[1], 0);
    }

    transition_image(r, cmd, swapchain_image,
                     VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                     VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, true);
    vkEndCommandBuffer(cmd);

    VkPipelineStageFlags wait_stage =
        VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    VkSubmitInfo submit = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .waitSemaphoreCount = 1,
        .pWaitSemaphores = &p->image_available[0],
        .pWaitDstStageMask = &wait_stage,
        .commandBufferCount = 1,
        .pCommandBuffers = &cmd,
        .signalSemaphoreCount = 1,
        .pSignalSemaphores = &p->render_finished[image_index],
    };
    if (vkQueueSubmit(r->queue, 1, &submit, VK_NULL_HANDLE) != VK_SUCCESS) {
        return false;
    }

    VkPresentInfoKHR present = {
        .sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR,
        .waitSemaphoreCount = 1,
        .pWaitSemaphores = &p->render_finished[image_index],
        .swapchainCount = 1,
        .pSwapchains = &p->swapchain,
        .pImageIndices = &image_index,
    };
    result = vkQueuePresentKHR(r->queue, &present);
    if (result == VK_ERROR_OUT_OF_DATE_KHR || result == VK_SUBOPTIMAL_KHR) {
        p->swapchain_dirty = true;
    }

    static bool logged_first_frame;
    if (!logged_first_frame) {
        logged_first_frame = true;
        fprintf(stderr,
                "Vulkan presenter: first frame %dx%d filter=%d scale=%.3f,%.3f\n",
                frame->width, frame->height, filter, scale[0], scale[1]);
    }
    return true;
}

static bool sink_present(void *opaque, const XGridFrameSurface *frame,
                         int width, int height, bool flip)
{
    PGRAPHState *pg = opaque;
    return present_frame(pg, frame, width, height, flip);
}

static XGridFrameSink g_vulkan_sink = {
    .version = XGRID_FRAME_SINK_VERSION,
    .present = sink_present,
    .save_screenshot = sink_save_screenshot,
    .read_bgra = sink_read_bgra,
    .thumbnail_png = sink_thumbnail_png,
};

static bool create_presenter_resources(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;

    GByteArray *spv = pgraph_vk_compile_glsl_to_spv(
        r, GLSLANG_STAGE_VERTEX, present_vertex_glsl);
    if (spv == NULL) {
        return false;
    }
    p->vertex_shader = pgraph_vk_create_shader_module_from_spv(r, spv);
    g_byte_array_unref(spv);

    spv = pgraph_vk_compile_glsl_to_spv(
        r, GLSLANG_STAGE_FRAGMENT, xgrid_vk_present_filter_glsl);
    if (spv == NULL) {
        return false;
    }
    p->fragment_shader = pgraph_vk_create_shader_module_from_spv(r, spv);
    g_byte_array_unref(spv);

    VkDescriptorSetLayoutBinding bindings[3] = {
        {
            .binding = 0,
            .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = 1,
            .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        },
        {
            .binding = 1,
            .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
            .descriptorCount = 1,
            .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        },
        {
            .binding = 2,
            .descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            .descriptorCount = 1,
            .stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT,
        },
    };
    VkDescriptorSetLayoutCreateInfo layout_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
        .bindingCount = ARRAY_SIZE(bindings),
        .pBindings = bindings,
    };
    if (vkCreateDescriptorSetLayout(r->device, &layout_info, NULL,
                                    &p->descriptor_set_layout) != VK_SUCCESS) {
        return false;
    }

    VkPushConstantRange push_range = {
        .stageFlags = VK_SHADER_STAGE_VERTEX_BIT |
                      VK_SHADER_STAGE_FRAGMENT_BIT,
        .offset = 0,
        .size = sizeof(PresentPush),
    };
    VkPipelineLayoutCreateInfo pipeline_layout_info = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
        .setLayoutCount = 1,
        .pSetLayouts = &p->descriptor_set_layout,
        .pushConstantRangeCount = 1,
        .pPushConstantRanges = &push_range,
    };
    if (vkCreatePipelineLayout(r->device, &pipeline_layout_info, NULL,
                               &p->pipeline_layout) != VK_SUCCESS) {
        return false;
    }

    VkDescriptorPoolSize pool_sizes[] = {
        {
            .type = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            .descriptorCount = 4,
        },
        {
            .type = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
            .descriptorCount = 4,
        },
        {
            .type = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            .descriptorCount = 4,
        },
    };
    VkDescriptorPoolCreateInfo pool_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
        .maxSets = 4,
        .poolSizeCount = ARRAY_SIZE(pool_sizes),
        .pPoolSizes = pool_sizes,
    };
    if (vkCreateDescriptorPool(r->device, &pool_info, NULL,
                               &p->descriptor_pool) != VK_SUCCESS) {
        return false;
    }

    VkDescriptorSetAllocateInfo set_info = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
        .descriptorPool = p->descriptor_pool,
        .descriptorSetCount = 1,
        .pSetLayouts = &p->descriptor_set_layout,
    };
    if (vkAllocateDescriptorSets(r->device, &set_info, &p->source_set) !=
        VK_SUCCESS) {
        return false;
    }
    if (vkAllocateDescriptorSets(r->device, &set_info, &p->fsr_set) !=
        VK_SUCCESS) {
        return false;
    }

    VkSamplerCreateInfo sampler_info = {
        .sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
        .magFilter = VK_FILTER_LINEAR,
        .minFilter = VK_FILTER_LINEAR,
        .mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST,
        .addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .maxLod = 1.0f,
    };
    if (vkCreateSampler(r->device, &sampler_info, NULL, &p->sampler) !=
        VK_SUCCESS) {
        return false;
    }

    for (int i = 0; i < PRESENTER_FRAMES; i++) {
        if (!create_buffer(pg, sizeof(PresentParams),
                           VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT,
                           VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                               VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                           &p->params_buffer[i], &p->params_memory[i],
                           (void **)&p->params_mapped[i])) {
            return false;
        }
        if (!create_buffer(pg, sizeof(uint32_t) * 256,
                           VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
                           VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                               VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                           &p->palette_buffer[i], &p->palette_memory[i],
                           (void **)&p->palette_mapped[i])) {
            return false;
        }

        VkDescriptorBufferInfo params_info = {
            .buffer = p->params_buffer[i],
            .offset = 0,
            .range = sizeof(PresentParams),
        };
        VkDescriptorBufferInfo palette_info = {
            .buffer = p->palette_buffer[i],
            .offset = 0,
            .range = sizeof(uint32_t) * 256,
        };
        VkWriteDescriptorSet writes[2] = {
            {
                .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                .dstSet = p->source_set,
                .dstBinding = 1,
                .descriptorCount = 1,
                .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
                .pBufferInfo = &params_info,
            },
            {
                .sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                .dstSet = p->source_set,
                .dstBinding = 2,
                .descriptorCount = 1,
                .descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
                .pBufferInfo = &palette_info,
            },
        };
        vkUpdateDescriptorSets(r->device, ARRAY_SIZE(writes), writes, 0, NULL);
        writes[0].dstSet = p->fsr_set;
        writes[1].dstSet = p->fsr_set;
        vkUpdateDescriptorSets(r->device, ARRAY_SIZE(writes), writes, 0, NULL);

        VkCommandBufferAllocateInfo command_info = {
            .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
            .commandPool = r->command_pool,
            .level = VK_COMMAND_BUFFER_LEVEL_PRIMARY,
            .commandBufferCount = 1,
        };
        if (vkAllocateCommandBuffers(r->device, &command_info,
                                     &p->command_buffers[i]) != VK_SUCCESS) {
            return false;
        }

        VkSemaphoreCreateInfo semaphore_info = {
            .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
        };
        if (vkCreateSemaphore(r->device, &semaphore_info, NULL,
                              &p->image_available[i]) != VK_SUCCESS) {
            return false;
        }
    }

    return true;
}

void pgraph_vk_init_present(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (r->surface == VK_NULL_HANDLE) {
        return;
    }

    PGRAPHVkPresenter *p = g_malloc0(sizeof(*p));
    r->presenter = p;

    if (!create_presenter_resources(pg)) {
        fprintf(stderr, "Vulkan presenter: failed to create resources\n");
        pgraph_vk_finalize_present(pg);
        return;
    }

    p->active = true;
    p->swapchain_dirty = true;
    g_vulkan_sink.opaque = pg;
    xgrid_frame_sink_register(&g_vulkan_sink);
    fprintf(stderr, "Vulkan presenter: sink registered\n");
    xgrid_event_emit(XGRID_EVENT_RENDERER, XGRID_EVENT_INFO, "vulkan", 0,
                     "swapchain presenter ready");
}

void pgraph_vk_finalize_present(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    PGRAPHVkPresenter *p = r->presenter;

    if (p == NULL) {
        return;
    }

    xgrid_frame_sink_register(NULL);
    if (p->active) {
        vkDeviceWaitIdle(r->device);
    }

    destroy_swapchain(pg);
    destroy_target(r, &p->target);
    if (p->fsr_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(r->device, p->fsr_framebuffer, NULL);
    }
    destroy_image(r, &p->fsr_image, &p->fsr_memory, &p->fsr_view);
    destroy_image(r, &p->vga_image, &p->vga_memory, &p->vga_view);
    if (p->vga_mapped != NULL) {
        vkUnmapMemory(r->device, p->vga_buffer_memory);
        p->vga_mapped = NULL;
    }
    if (p->vga_buffer != VK_NULL_HANDLE) {
        vkDestroyBuffer(r->device, p->vga_buffer, NULL);
    }
    if (p->vga_buffer_memory != VK_NULL_HANDLE) {
        vkFreeMemory(r->device, p->vga_buffer_memory, NULL);
    }

    for (int i = 0; i < PRESENTER_FRAMES; i++) {
        if (p->params_mapped[i] != NULL) {
            vkUnmapMemory(r->device, p->params_memory[i]);
        }
        if (p->params_buffer[i] != VK_NULL_HANDLE) {
            vkDestroyBuffer(r->device, p->params_buffer[i], NULL);
        }
        if (p->params_memory[i] != VK_NULL_HANDLE) {
            vkFreeMemory(r->device, p->params_memory[i], NULL);
        }
        if (p->palette_mapped[i] != NULL) {
            vkUnmapMemory(r->device, p->palette_memory[i]);
        }
        if (p->palette_buffer[i] != VK_NULL_HANDLE) {
            vkDestroyBuffer(r->device, p->palette_buffer[i], NULL);
        }
        if (p->palette_memory[i] != VK_NULL_HANDLE) {
            vkFreeMemory(r->device, p->palette_memory[i], NULL);
        }
        if (p->image_available[i] != VK_NULL_HANDLE) {
            vkDestroySemaphore(r->device, p->image_available[i], NULL);
        }
    }

    if (p->sampler != VK_NULL_HANDLE) {
        vkDestroySampler(r->device, p->sampler, NULL);
    }
    if (p->descriptor_pool != VK_NULL_HANDLE) {
        vkDestroyDescriptorPool(r->device, p->descriptor_pool, NULL);
    }
    if (p->pipeline_layout != VK_NULL_HANDLE) {
        vkDestroyPipelineLayout(r->device, p->pipeline_layout, NULL);
    }
    if (p->descriptor_set_layout != VK_NULL_HANDLE) {
        vkDestroyDescriptorSetLayout(r->device, p->descriptor_set_layout,
                                     NULL);
    }
    if (p->vertex_shader != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, p->vertex_shader, NULL);
    }
    if (p->fragment_shader != VK_NULL_HANDLE) {
        vkDestroyShaderModule(r->device, p->fragment_shader, NULL);
    }

    g_free(p);
    r->presenter = NULL;
}
