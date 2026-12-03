/*
 * XGrid Vulkan display shader compiler.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The presentation sink lives in ui/ and cannot reach the NV2A renderer state,
 * so the GLSL compiler is exposed as one device-level function. It shares the
 * renderer's glslang initialization and resource limits.
 */

#ifndef XGRID_VK_GLSL_COMPILE_H
#define XGRID_VK_GLSL_COMPILE_H

#include <stdbool.h>
#include <vulkan/vulkan.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Compiles one display shader and creates a VkShaderModule on @p device.
 * Returns VK_NULL_HANDLE on failure.
 */
VkShaderModule xgrid_vk_compile_display_shader(VkDevice device, bool fragment,
                                               const char *source);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_VK_GLSL_COMPILE_H */
