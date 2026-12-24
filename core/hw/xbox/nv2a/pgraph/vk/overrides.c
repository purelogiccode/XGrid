/*
 * Geforce NV2A PGRAPH Vulkan Renderer - debug capability and quirk overrides.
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

#include "qemu/osdep.h"
#include "overrides.h"

#include <stdio.h>
#include <string.h>

static const char *const g_capability_names[PGRAPH_VK_CAP__COUNT] = {
    [PGRAPH_VK_CAP_EDS1] = "eds1",
    [PGRAPH_VK_CAP_VIDS] = "vids",
    [PGRAPH_VK_CAP_GPL] = "gpl",
    [PGRAPH_VK_CAP_CBC] = "cbc",
    [PGRAPH_VK_CAP_MEMORY_BUDGET] = "mem_budget",
    [PGRAPH_VK_CAP_PRESENT_ID] = "present_id",
    [PGRAPH_VK_CAP_PRESENT_WAIT] = "present_wait",
    [PGRAPH_VK_CAP_IMAGE_VIEW_SWIZZLE] = "swizzle",
    [PGRAPH_VK_CAP_VK13] = "vk13",
};

static const char *const g_quirk_names[PGRAPH_VK_QUIRK__COUNT] = {
    [PGRAPH_VK_QUIRK_NO_EDS1] = "no_eds1",
    [PGRAPH_VK_QUIRK_NO_VIDS] = "no_vids",
    [PGRAPH_VK_QUIRK_NO_GPL] = "no_gpl",
    [PGRAPH_VK_QUIRK_NO_INTERP] = "no_interp",
    [PGRAPH_VK_QUIRK_LINEAR_DISPLAY] = "linear_display",
};

G_STATIC_ASSERT(PGRAPH_VK_CAP__COUNT <= 32);
G_STATIC_ASSERT(PGRAPH_VK_QUIRK__COUNT <= 32);

const char *pgraph_vk_capability_name(PGRAPHVkCapability capability)
{
    if ((unsigned int)capability >= PGRAPH_VK_CAP__COUNT) {
        return NULL;
    }
    return g_capability_names[capability];
}

const char *pgraph_vk_quirk_name(PGRAPHVkQuirk quirk)
{
    if ((unsigned int)quirk >= PGRAPH_VK_QUIRK__COUNT) {
        return NULL;
    }
    return g_quirk_names[quirk];
}

bool pgraph_vk_capability_from_name(const char *name,
                                    PGRAPHVkCapability *capability)
{
    if (name == NULL || capability == NULL) {
        return false;
    }

    for (unsigned int i = 0; i < PGRAPH_VK_CAP__COUNT; i++) {
        if (strcmp(name, g_capability_names[i]) == 0) {
            *capability = (PGRAPHVkCapability)i;
            return true;
        }
    }
    return false;
}

bool pgraph_vk_quirk_from_name(const char *name, PGRAPHVkQuirk *quirk)
{
    if (name == NULL || quirk == NULL) {
        return false;
    }

    for (unsigned int i = 0; i < PGRAPH_VK_QUIRK__COUNT; i++) {
        if (strcmp(name, g_quirk_names[i]) == 0) {
            *quirk = (PGRAPHVkQuirk)i;
            return true;
        }
    }
    return false;
}

uint32_t pgraph_vk_parse_disabled_capabilities(const char *spec)
{
    uint32_t disabled = 0;

    if (spec == NULL || spec[0] == '\0') {
        return 0;
    }

    g_autofree char *copy = g_strdup(spec);
    for (char *save = NULL, *token = strtok_r(copy, ", \t\r\n", &save);
         token != NULL; token = strtok_r(NULL, ", \t\r\n", &save)) {
        if (token[0] != '-' || token[1] == '\0') {
            fprintf(stderr,
                    "Vulkan: debug capability token '%s' ignored (use -name)\n",
                    token);
            continue;
        }

        const char *name = token + 1;
        if (strcmp(name, "all") == 0) {
            disabled |= PGRAPH_VK_CAP_ALL;
            continue;
        }

        PGRAPHVkCapability capability;
        if (!pgraph_vk_capability_from_name(name, &capability)) {
            fprintf(stderr, "Vulkan: unknown debug capability '%s' ignored\n",
                    name);
            continue;
        }
        disabled |= PGRAPH_VK_CAP_BIT(capability);
    }

    return disabled;
}

uint32_t pgraph_vk_apply_quirks(uint32_t defaults, const char *spec)
{
    uint32_t quirks = defaults & PGRAPH_VK_QUIRK_ALL;

    if (spec == NULL || spec[0] == '\0') {
        return quirks;
    }

    g_autofree char *copy = g_strdup(spec);
    for (char *save = NULL, *token = strtok_r(copy, ", \t\r\n", &save);
         token != NULL; token = strtok_r(NULL, ", \t\r\n", &save)) {
        const bool enable = token[0] != '-';
        const char *name =
            (token[0] == '+' || token[0] == '-') ? token + 1 : token;

        if (name[0] == '\0') {
            fprintf(stderr,
                    "Vulkan: debug quirk token '%s' ignored (use +/-name)\n",
                    token);
            continue;
        }

        if (strcmp(name, "all") == 0) {
            if (enable) {
                quirks |= PGRAPH_VK_QUIRK_ALL;
            } else {
                quirks &= ~PGRAPH_VK_QUIRK_ALL;
            }
            continue;
        }

        PGRAPHVkQuirk quirk;
        if (!pgraph_vk_quirk_from_name(name, &quirk)) {
            fprintf(stderr, "Vulkan: unknown debug quirk '%s' ignored\n", name);
            continue;
        }

        if (enable) {
            quirks |= PGRAPH_VK_QUIRK_BIT(quirk);
        } else {
            quirks &= ~PGRAPH_VK_QUIRK_BIT(quirk);
        }
    }

    return quirks;
}

static void format_mask(const char *const *names, unsigned int count,
                        uint32_t mask, char *buf, size_t size)
{
    if (buf == NULL || size == 0) {
        return;
    }

    size_t used = 0;
    for (unsigned int i = 0; i < count; i++) {
        if ((mask & (1u << i)) == 0) {
            continue;
        }
        int written = snprintf(buf + used, size - used, "%s%s",
                               used != 0 ? "," : "", names[i]);
        if (written < 0) {
            break;
        }
        if ((size_t)written >= size - used) {
            return;
        }
        used += (size_t)written;
    }

    if (used == 0) {
        snprintf(buf, size, "none");
    }
}

void pgraph_vk_format_disabled_capabilities(uint32_t disabled, char *buf,
                                            size_t size)
{
    format_mask(g_capability_names, PGRAPH_VK_CAP__COUNT,
                disabled & PGRAPH_VK_CAP_ALL, buf, size);
}

void pgraph_vk_format_quirks(uint32_t quirks, char *buf, size_t size)
{
    format_mask(g_quirk_names, PGRAPH_VK_QUIRK__COUNT,
                quirks & PGRAPH_VK_QUIRK_ALL, buf, size);
}
