/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * Copyright (c) 2026 XGrid contributors
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2.1 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#ifndef HW_XBOX_NV2A_PGRAPH_VK_OVERRIDES_H
#define HW_XBOX_NV2A_PGRAPH_VK_OVERRIDES_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/*
 * Debug-only Vulkan capability and driver-quirk overrides.
 *
 * These are read once during device initialization. A capability override
 * turns a detected feature off so the corresponding fallback can be tested.
 * A quirk override changes the default driver workarounds. Neither changes
 * normal rendering unless selected.
 */
typedef enum PGRAPHVkCapability {
    PGRAPH_VK_CAP_EDS1 = 0,
    PGRAPH_VK_CAP_VIDS,
    PGRAPH_VK_CAP_GPL,
    PGRAPH_VK_CAP_CBC,
    PGRAPH_VK_CAP_MEMORY_BUDGET,
    PGRAPH_VK_CAP_PRESENT_ID,
    PGRAPH_VK_CAP_PRESENT_WAIT,
    PGRAPH_VK_CAP_IMAGE_VIEW_SWIZZLE,
    PGRAPH_VK_CAP_VK13,
    PGRAPH_VK_CAP__COUNT,
} PGRAPHVkCapability;

typedef enum PGRAPHVkQuirk {
    PGRAPH_VK_QUIRK_NO_EDS1 = 0,
    PGRAPH_VK_QUIRK_NO_VIDS,
    PGRAPH_VK_QUIRK_NO_GPL,
    PGRAPH_VK_QUIRK_NO_INTERP,
    PGRAPH_VK_QUIRK_LINEAR_DISPLAY,
    PGRAPH_VK_QUIRK__COUNT,
} PGRAPHVkQuirk;

#define PGRAPH_VK_CAP_BIT(capability) (1u << (capability))
#define PGRAPH_VK_CAP_ALL ((1u << PGRAPH_VK_CAP__COUNT) - 1u)
#define PGRAPH_VK_QUIRK_BIT(quirk) (1u << (quirk))
#define PGRAPH_VK_QUIRK_ALL ((1u << PGRAPH_VK_QUIRK__COUNT) - 1u)

const char *pgraph_vk_capability_name(PGRAPHVkCapability capability);
const char *pgraph_vk_quirk_name(PGRAPHVkQuirk quirk);
bool pgraph_vk_capability_from_name(const char *name,
                                    PGRAPHVkCapability *capability);
bool pgraph_vk_quirk_from_name(const char *name, PGRAPHVkQuirk *quirk);

/*
 * Parses a comma- or space-separated list of capabilities to disable, each
 * written as "-name" ("-all" disables every capability). Returns the disabled
 * capability mask. Unknown or malformed tokens are logged and ignored.
 */
uint32_t pgraph_vk_parse_disabled_capabilities(const char *spec);

/*
 * Applies quirk overrides to the driver default mask. Tokens are separated by
 * commas or spaces: "+name" or "name" enables a quirk, "-name" disables it,
 * and "all"/"+all"/"-all" operate on every quirk. Returns the effective mask.
 * Unknown or malformed tokens are logged and ignored.
 */
uint32_t pgraph_vk_apply_quirks(uint32_t defaults, const char *spec);

/*
 * Formats masks as comma-separated names, or "none" when empty.
 * The output is always NUL-terminated when size is non-zero.
 */
void pgraph_vk_format_disabled_capabilities(uint32_t disabled, char *buf,
                                            size_t size);
void pgraph_vk_format_quirks(uint32_t quirks, char *buf, size_t size);

#endif /* HW_XBOX_NV2A_PGRAPH_VK_OVERRIDES_H */
