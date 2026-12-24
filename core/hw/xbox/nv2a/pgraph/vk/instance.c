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
#include "ui/xemu-settings.h"
#include "ui/xemu-vk-present.h"
#include "renderer.h"
#include "xemu-version.h"
#include "xgrid-core/diagnostics/xgrid-diagnostics.h"

/*
 * The portability-subset structure lives in vulkan_beta.h, which vulkan.h
 * only pulls in when beta extensions are enabled. Include it directly so the
 * image-view format swizzle capability can be queried.
 */
#include <vulkan/vulkan_beta.h>

/*
 * vulkan_core.h hides the portability-subset structure type behind
 * VK_ENABLE_BETA_EXTENSIONS. The extension is released, so use its registered
 * value when the header does not expose it.
 */
#ifndef VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PORTABILITY_SUBSET_FEATURES_KHR
#define VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PORTABILITY_SUBSET_FEATURES_KHR \
    ((VkStructureType)1000163000)
#endif

#define VkExtensionPropertiesArray GArray
#define StringArray GArray

static bool enable_validation = false;

static char const *const validation_layers[] = {
    "VK_LAYER_KHRONOS_validation",
};

static VKAPI_ATTR VkBool32 VKAPI_CALL debugCallback(
    VkDebugUtilsMessageSeverityFlagBitsEXT messageSeverity,
    VkDebugUtilsMessageTypeFlagsEXT messageType,
    const VkDebugUtilsMessengerCallbackDataEXT *pCallbackData, void *pUserData)
{
    fprintf(stderr, "[vk] %s\n", pCallbackData->pMessage);

    if ((messageType & VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT) &&
        (messageSeverity & (VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT |
                            VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT))) {
        assert(!g_config.display.vulkan.assert_on_validation_msg);
    }
    return VK_FALSE;
}

static bool check_validation_layer_support(void)
{
    uint32_t num_available_layers;
    vkEnumerateInstanceLayerProperties(&num_available_layers, NULL);

    g_autofree VkLayerProperties *available_layers =
        g_malloc_n(num_available_layers, sizeof(VkLayerProperties));
    vkEnumerateInstanceLayerProperties(&num_available_layers, available_layers);

    for (int i = 0; i < ARRAY_SIZE(validation_layers); i++) {
        bool found = false;
        for (int j = 0; j < num_available_layers; j++) {
            if (!strcmp(validation_layers[i], available_layers[j].layerName)) {
                found = true;
                break;
            }
        }
        if (!found) {
            fprintf(stderr, "desired validation layer not found: %s\n",
                    validation_layers[i]);
            return false;
        }
    }

    return true;
}

static VkExtensionPropertiesArray *
get_available_instance_extensions(PGRAPHState *pg)
{
    uint32_t num_extensions = 0;

    VK_CHECK(
        vkEnumerateInstanceExtensionProperties(NULL, &num_extensions, NULL));

    VkExtensionPropertiesArray *extensions = g_array_sized_new(
        FALSE, FALSE, sizeof(VkExtensionProperties), num_extensions);

    g_array_set_size(extensions, num_extensions);
    VK_CHECK(vkEnumerateInstanceExtensionProperties(
        NULL, &num_extensions, (VkExtensionProperties *)extensions->data));

    return extensions;
}

static bool
is_extension_available(VkExtensionPropertiesArray *available_extensions,
                       const char *extension_name)
{
    for (int i = 0; i < available_extensions->len; i++) {
        VkExtensionProperties *e =
            &g_array_index(available_extensions, VkExtensionProperties, i);
        if (!strcmp(e->extensionName, extension_name)) {
            return true;
        }
    }

    return false;
}

static bool
add_extension_if_available(VkExtensionPropertiesArray *available_extensions,
                           StringArray *enabled_extension_names,
                           const char *desired_extension_name)
{
    if (is_extension_available(available_extensions, desired_extension_name)) {
        g_array_append_val(enabled_extension_names, desired_extension_name);
        return true;
    }

    fprintf(stderr, "Warning: extension not available: %s\n",
            desired_extension_name);
    return false;
}

static bool
add_optional_instance_extension_names(PGRAPHState *pg,
                                      VkExtensionPropertiesArray *available_extensions,
                                      StringArray *enabled_extension_names)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    bool portability_enumeration = false;

    r->debug_utils_extension_enabled =
        g_config.display.vulkan.validation_layers &&
        add_extension_if_available(available_extensions, enabled_extension_names,
                                   VK_EXT_DEBUG_UTILS_EXTENSION_NAME);

#if defined(VK_USE_PLATFORM_METAL_EXT) && \
    defined(VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME)
    /*
     * MoltenVK exposes a portability-subset device. The loader only returns it
     * when the instance opts into portability enumeration.
     */
    portability_enumeration = add_extension_if_available(
        available_extensions, enabled_extension_names,
        VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME);
#endif

    /*
     * A window surface is only needed when the display sink presents the
     * Vulkan image itself. Headless runs and the shared-section sink do not
     * create one.
     */
    if (xemu_vk_present_requested()) {
        static const char *const surface_extensions[] = {
            VK_KHR_SURFACE_EXTENSION_NAME,
            VK_EXT_SWAPCHAIN_COLOR_SPACE_EXTENSION_NAME,
#if defined(VK_USE_PLATFORM_WIN32_KHR)
            VK_KHR_WIN32_SURFACE_EXTENSION_NAME,
#endif
#if defined(VK_USE_PLATFORM_XLIB_KHR)
            VK_KHR_XLIB_SURFACE_EXTENSION_NAME,
#endif
#if defined(VK_USE_PLATFORM_WAYLAND_KHR)
            VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME,
#endif
#if defined(VK_USE_PLATFORM_METAL_EXT)
            VK_EXT_METAL_SURFACE_EXTENSION_NAME,
#endif
        };

        for (int i = 0; i < ARRAY_SIZE(surface_extensions); i++) {
            if (is_extension_available(available_extensions,
                                       surface_extensions[i])) {
                g_array_append_val(enabled_extension_names,
                                   surface_extensions[i]);
            }
        }
    }

    return portability_enumeration;
}

#if defined(VK_API_VERSION_1_4)
#define MAX_VK_API_VERSION VK_API_VERSION_1_4
#elif defined(VK_API_VERSION_1_3)
#define MAX_VK_API_VERSION VK_API_VERSION_1_3
#else
#define MAX_VK_API_VERSION VK_API_VERSION_1_2
#endif

static bool create_instance(PGRAPHState *pg, Error **errp)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkResult result;

    result = volkInitialize();
    if (result != VK_SUCCESS) {
        error_setg(errp, "volkInitialize failed");
        return false;
    }

    uint32_t instance_version = VK_API_VERSION_1_0;
    if (vkEnumerateInstanceVersion) {
        vkEnumerateInstanceVersion(&instance_version);
        instance_version = MIN(instance_version, MAX_VK_API_VERSION);
    }
    if (instance_version < VK_API_VERSION_1_1) {
        error_setg(errp, "Vulkan 1.1 or higher is required");
        return false;
    }
    if (pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_VK13) &&
        instance_version > VK_API_VERSION_1_2) {
        instance_version = VK_API_VERSION_1_2;
    }
    r->vk_api_version = instance_version;

    VkApplicationInfo app_info = {
        .sType = VK_STRUCTURE_TYPE_APPLICATION_INFO,
        .pApplicationName = "xemu",
        .applicationVersion = VK_MAKE_VERSION(
            xemu_version_major, xemu_version_minor, xemu_version_patch),
        .pEngineName = "No Engine",
        .engineVersion = VK_MAKE_VERSION(1, 0, 0),
        .apiVersion = r->vk_api_version,
    };

    g_autoptr(VkExtensionPropertiesArray) available_extensions =
        get_available_instance_extensions(pg);

    g_autoptr(StringArray) enabled_extension_names =
        g_array_new(FALSE, FALSE, sizeof(char *));

    bool portability_enumeration =
        add_optional_instance_extension_names(pg, available_extensions,
                                              enabled_extension_names);

    if (enabled_extension_names->len > 0) {
        fprintf(stderr, "Enabled instance extensions:\n");
        for (int i = 0; i < enabled_extension_names->len; i++) {
            fprintf(stderr, "- %s\n",
                    g_array_index(enabled_extension_names, char *, i));
        }
    }

    VkInstanceCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
        .pApplicationInfo = &app_info,
        .enabledExtensionCount = enabled_extension_names->len,
        .ppEnabledExtensionNames =
            enabled_extension_names->len > 0
                ? &g_array_index(enabled_extension_names, const char *, 0)
                : NULL,
    };

#if defined(VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME)
    if (portability_enumeration) {
        create_info.flags |= VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
    }
#endif

    enable_validation = g_config.display.vulkan.validation_layers;

    VkValidationFeatureEnableEXT enables[] = {
        VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT,
        // VK_VALIDATION_FEATURE_ENABLE_BEST_PRACTICES_EXT,
    };

    VkValidationFeaturesEXT validationFeatures = {
        .sType = VK_STRUCTURE_TYPE_VALIDATION_FEATURES_EXT,
        .enabledValidationFeatureCount = ARRAY_SIZE(enables),
        .pEnabledValidationFeatures = enables,
    };

    if (enable_validation) {
        if (check_validation_layer_support()) {
            fprintf(stderr, "Warning: Validation layers enabled. Expect "
                            "performance impact.\n");
            create_info.enabledLayerCount = ARRAY_SIZE(validation_layers);
            create_info.ppEnabledLayerNames = validation_layers;
            create_info.pNext = &validationFeatures;
        } else {
            fprintf(stderr, "Warning: validation layers not available\n");
            enable_validation = false;
        }
    }

    result = vkCreateInstance(&create_info, NULL, &r->instance);
    if (result != VK_SUCCESS) {
        error_setg(errp, "Failed to create instance (%d)", result);
        return false;
    }

    volkLoadInstance(r->instance);

    if (xemu_vk_present_requested() &&
        !xemu_vk_present_create_surface(r->instance)) {
        fprintf(stderr, "[vk] window surface unavailable; Vulkan presentation "
                        "is disabled for this run\n");
    }

    if (r->debug_utils_extension_enabled) {
        VkDebugUtilsMessengerCreateInfoEXT messenger_info = {
            .sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT,
            .messageSeverity = VK_DEBUG_UTILS_MESSAGE_SEVERITY_VERBOSE_BIT_EXT |
                               VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT |
                               VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT,
            .messageType = VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT |
                           VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT |
                           VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT,
            .pfnUserCallback = debugCallback,
        };
        VK_CHECK(vkCreateDebugUtilsMessengerEXT(r->instance, &messenger_info,
                                                NULL, &r->debug_messenger));
    }

    return true;
}

static bool is_queue_family_indicies_complete(QueueFamilyIndices indices)
{
    return indices.queue_family >= 0;
}

QueueFamilyIndices pgraph_vk_find_queue_families(VkPhysicalDevice device)
{
    QueueFamilyIndices indices = {
        .queue_family = -1,
    };

    uint32_t num_queue_families = 0;
    vkGetPhysicalDeviceQueueFamilyProperties(device, &num_queue_families, NULL);

    g_autofree VkQueueFamilyProperties *queue_families =
        g_malloc_n(num_queue_families, sizeof(VkQueueFamilyProperties));
    vkGetPhysicalDeviceQueueFamilyProperties(device, &num_queue_families,
                                             queue_families);

    for (int i = 0; i < num_queue_families; i++) {
        VkQueueFamilyProperties queueFamily = queue_families[i];
        // FIXME: Support independent graphics, compute queues
        int required_flags = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
        if ((queueFamily.queueFlags & required_flags) != required_flags) {
            continue;
        }
        if (!xemu_vk_present_supports_family(device, i)) {
            continue;
        }
        indices.queue_family = i;
        indices.queue_count = queueFamily.queueCount;
        break;
    }

    return indices;
}

static VkExtensionPropertiesArray *
get_available_device_extensions(VkPhysicalDevice device)
{
    uint32_t num_extensions = 0;

    VK_CHECK(vkEnumerateDeviceExtensionProperties(device, NULL, &num_extensions,
                                                  NULL));

    VkExtensionPropertiesArray *extensions = g_array_sized_new(
        FALSE, FALSE, sizeof(VkExtensionProperties), num_extensions);

    g_array_set_size(extensions, num_extensions);
    VK_CHECK(vkEnumerateDeviceExtensionProperties(
        device, NULL, &num_extensions,
        (VkExtensionProperties *)extensions->data));

    return extensions;
}

static StringArray *get_required_device_extension_names(void)
{
    StringArray *extensions = g_array_new(FALSE, FALSE, sizeof(char *));

    if (xemu_vk_present_requested()) {
        const char *swapchain = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
        g_array_append_val(extensions, swapchain);
    }

    return extensions;
}

static bool vk_intel_windows_driver_before(
    const VkPhysicalDeviceProperties *props, uint32_t rel_limit,
    uint32_t build_limit)
{
#ifdef _WIN32
    if (props->vendorID == 0x8086) {
        const uint32_t rel = props->driverVersion >> 14;
        const uint32_t build = props->driverVersion & 0x3FFFu;
        return rel < rel_limit || (rel == rel_limit && build < build_limit);
    }
#endif
    (void)props;
    (void)rel_limit;
    (void)build_limit;
    return false;
}

static bool vk_vids_uncached_driver(const VkPhysicalDeviceProperties *props)
{
#ifdef _WIN32
    return props->vendorID == 0x1002;
#else
    (void)props;
    return false;
#endif
}

static bool vk_amd_own_driver(PGRAPHVkState *r)
{
    if (r->device_props.vendorID != 0x1002) {
        return false;
    }
    if (r->vk_api_version >= VK_API_VERSION_1_2 &&
        vkGetPhysicalDeviceProperties2 != NULL) {
        VkPhysicalDeviceDriverProperties driver_props = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES,
        };
        VkPhysicalDeviceProperties2 props2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2,
            .pNext = &driver_props,
        };
        vkGetPhysicalDeviceProperties2(r->physical_device, &props2);
        return driver_props.driverID == VK_DRIVER_ID_AMD_PROPRIETARY ||
               driver_props.driverID == VK_DRIVER_ID_AMD_OPEN_SOURCE;
    }
#ifdef _WIN32
    return true;
#else
    return false;
#endif
}

static const char *vk_debug_caps_spec(void)
{
    const char *env = getenv("XGRID_VK_DEBUG_CAPS");
    if (env != NULL && env[0] != '\0') {
        return env;
    }
    return g_config.display.vulkan.debug_caps;
}

static const char *vk_debug_quirks_spec(void)
{
    const char *env = getenv("XGRID_VK_DEBUG_QUIRKS");
    if (env != NULL && env[0] != '\0') {
        return env;
    }
    return g_config.display.vulkan.debug_quirks;
}

static void init_debug_capabilities(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    r->disabled_capabilities = pgraph_vk_parse_disabled_capabilities(
        vk_debug_caps_spec());
    if (r->disabled_capabilities != 0) {
        char names[160];
        pgraph_vk_format_disabled_capabilities(r->disabled_capabilities, names,
                                               sizeof(names));
        fprintf(stderr, "Vulkan: debug capabilities disabled: %s\n", names);
    }
}

static void init_debug_quirks(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    uint32_t defaults = PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_LINEAR_DISPLAY);

    if (vk_intel_windows_driver_before(&r->device_props, 100, 9684)) {
        defaults |= PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_EDS1);
    }
    if (vk_intel_windows_driver_before(&r->device_props, 101, 7092) ||
        vk_vids_uncached_driver(&r->device_props)) {
        defaults |= PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_VIDS);
    }
    if (vk_amd_own_driver(r)) {
        defaults |= PGRAPH_VK_QUIRK_BIT(PGRAPH_VK_QUIRK_NO_GPL);
    }

    const char *spec = vk_debug_quirks_spec();
    r->quirks = pgraph_vk_apply_quirks(defaults, spec);

    char active[128];
    pgraph_vk_format_quirks(r->quirks, active, sizeof(active));
    if (spec != NULL && spec[0] != '\0') {
        char driver_defaults[128];
        pgraph_vk_format_quirks(defaults, driver_defaults,
                                sizeof(driver_defaults));
        fprintf(stderr,
                "Vulkan: quirks: %s (driver defaults: %s; overrides: %s)\n",
                active, driver_defaults, spec);
    } else {
        fprintf(stderr, "Vulkan: quirks: %s\n", active);
    }
}

static void add_optional_device_extension_names(
    PGRAPHState *pg, VkExtensionPropertiesArray *available_extensions,
    StringArray *enabled_extension_names)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    const bool has_eds1 = is_extension_available(
        available_extensions, VK_EXT_EXTENDED_DYNAMIC_STATE_EXTENSION_NAME);
    const bool has_vids = is_extension_available(
        available_extensions, VK_EXT_VERTEX_INPUT_DYNAMIC_STATE_EXTENSION_NAME);
    const bool has_gpl = is_extension_available(
        available_extensions, VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME);
    const bool has_pipeline_library = is_extension_available(
        available_extensions, VK_KHR_PIPELINE_LIBRARY_EXTENSION_NAME);

    const bool eds1_banned =
        pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_EDS1) ||
        pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_EDS1);
    const bool vids_banned =
        pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_VIDS) ||
        pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_VIDS);
    const bool gpl_banned =
        pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_GPL) ||
        pgraph_vk_quirk(r, PGRAPH_VK_QUIRK_NO_GPL);

    VkPhysicalDeviceExtendedDynamicStateFeaturesEXT eds1_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTENDED_DYNAMIC_STATE_FEATURES_EXT,
    };
    VkPhysicalDeviceVertexInputDynamicStateFeaturesEXT vids_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VERTEX_INPUT_DYNAMIC_STATE_FEATURES_EXT,
    };
    VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT gpl_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_FEATURES_EXT,
    };

    void *feature_next = NULL;
    const bool query_eds1 = has_eds1 && !eds1_banned;
    const bool query_vids = has_vids && !vids_banned;
    const bool query_gpl =
        has_gpl && has_pipeline_library && !gpl_banned;
    if (query_eds1) {
        eds1_features.pNext = feature_next;
        feature_next = &eds1_features;
    }
    if (query_vids) {
        vids_features.pNext = feature_next;
        feature_next = &vids_features;
    }
    if (query_gpl) {
        gpl_features.pNext = feature_next;
        feature_next = &gpl_features;
    }
    if (feature_next != NULL && vkGetPhysicalDeviceFeatures2 != NULL) {
        VkPhysicalDeviceFeatures2 feature_query = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
            .pNext = feature_next,
        };
        vkGetPhysicalDeviceFeatures2(r->physical_device, &feature_query);
    }

    r->extended_dynamic_state =
        query_eds1 && eds1_features.extendedDynamicState == VK_TRUE &&
        add_extension_if_available(
            available_extensions, enabled_extension_names,
            VK_EXT_EXTENDED_DYNAMIC_STATE_EXTENSION_NAME);

    r->vertex_input_dynamic_state =
        query_vids && vids_features.vertexInputDynamicState == VK_TRUE &&
        add_extension_if_available(
            available_extensions, enabled_extension_names,
            VK_EXT_VERTEX_INPUT_DYNAMIC_STATE_EXTENSION_NAME);

    bool gpl_ok = false;
    if (query_gpl && gpl_features.graphicsPipelineLibrary == VK_TRUE &&
        vkGetPhysicalDeviceProperties2 != NULL) {
        VkPhysicalDeviceGraphicsPipelineLibraryPropertiesEXT gpl_props = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_PROPERTIES_EXT,
        };
        VkPhysicalDeviceProperties2 props2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2,
            .pNext = &gpl_props,
        };
        vkGetPhysicalDeviceProperties2(r->physical_device, &props2);
        gpl_ok = gpl_props.graphicsPipelineLibraryFastLinking == VK_TRUE;
    }
    if (gpl_ok &&
        add_extension_if_available(available_extensions,
                                   enabled_extension_names,
                                   VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME) &&
        add_extension_if_available(available_extensions,
                                   enabled_extension_names,
                                   VK_KHR_PIPELINE_LIBRARY_EXTENSION_NAME)) {
        r->graphics_pipeline_library = true;
    } else {
        r->graphics_pipeline_library = false;
    }
    fprintf(stderr,
            "Vulkan: extended dynamic state: %s; dynamic vertex input: %s; "
            "pipeline libraries: %s\n",
            r->extended_dynamic_state ? "on" : "off",
            r->vertex_input_dynamic_state ? "on" : "off",
            r->graphics_pipeline_library ? "on" : "off");

    r->custom_border_color_extension_enabled =
        !pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_CBC) &&
        add_extension_if_available(available_extensions, enabled_extension_names,
                                   VK_EXT_CUSTOM_BORDER_COLOR_EXTENSION_NAME);

    r->memory_budget_extension_enabled =
        !pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_MEMORY_BUDGET) &&
        add_extension_if_available(available_extensions,
                                   enabled_extension_names,
                                   VK_EXT_MEMORY_BUDGET_EXTENSION_NAME);

    if (xemu_vk_present_requested() &&
        !pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_PRESENT_ID) &&
        is_extension_available(available_extensions,
                               VK_KHR_PRESENT_ID_EXTENSION_NAME)) {
        const char *present_id = VK_KHR_PRESENT_ID_EXTENSION_NAME;
        g_array_append_val(enabled_extension_names, present_id);
        r->present_id_extension_enabled = true;

        if (!pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_PRESENT_WAIT) &&
            is_extension_available(available_extensions,
                                   VK_KHR_PRESENT_WAIT_EXTENSION_NAME)) {
            const char *present_wait = VK_KHR_PRESENT_WAIT_EXTENSION_NAME;
            g_array_append_val(enabled_extension_names, present_wait);
            r->present_wait_extension_enabled = true;
        }
    }
}

static bool check_device_support_required_extensions(VkPhysicalDevice device)
{
    g_autoptr(VkExtensionPropertiesArray) available_extensions =
        get_available_device_extensions(device);

    if (xemu_vk_present_requested() &&
        !is_extension_available(available_extensions,
                                VK_KHR_SWAPCHAIN_EXTENSION_NAME)) {
        fprintf(stderr, "required device extension not found: %s\n",
                VK_KHR_SWAPCHAIN_EXTENSION_NAME);
        return false;
    }

    return true;
}

static bool check_device_support_required_formats(VkPhysicalDevice device)
{
    const VkFormatFeatureFlags required_features =
        VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT | VK_FORMAT_FEATURE_TRANSFER_DST_BIT;
    bool all_supported = true;

    for (int i = 0; i < ARRAY_SIZE(kelvin_color_format_vk_map); i++) {
        VkFormat format = kelvin_color_format_vk_map[i].vk_format;
        if (format == VK_FORMAT_UNDEFINED) {
            continue;
        }
        VkFormatProperties props;
        vkGetPhysicalDeviceFormatProperties(device, format, &props);
        if ((props.optimalTilingFeatures & required_features) !=
            required_features) {
            fprintf(stderr,
                    "required texture format not supported: 0x%02x "
                    "(VkFormat %d)\n",
                    i, format);
            all_supported = false;
        }
    }

    for (int i = 0; i < ARRAY_SIZE(kelvin_surface_color_format_vk_map); i++) {
        const SurfaceFormatInfo *f = &kelvin_surface_color_format_vk_map[i];
        if (f->host_bytes_per_pixel &&
            !pgraph_vk_is_image_format_supported(device, f->vk_format,
                                                 f->usage)) {
            fprintf(stderr,
                    "required surface format not supported: 0x%02x "
                    "(VkFormat %d)\n",
                    i, f->vk_format);
            all_supported = false;
        }
    }

    if (!pgraph_vk_is_image_format_supported(device, zeta_d16.vk_format,
                                             zeta_d16.usage)) {
        fprintf(stderr, "required depth format not supported: VkFormat %d\n",
                zeta_d16.vk_format);
        all_supported = false;
    }

    // Either depth-stencil format is acceptable; surface init picks one.
    if (!pgraph_vk_is_image_format_supported(device,
                                             zeta_d24_unorm_s8_uint.vk_format,
                                             zeta_d24_unorm_s8_uint.usage) &&
        !pgraph_vk_is_image_format_supported(
            device, zeta_d32_sfloat_s8_uint.vk_format,
            zeta_d32_sfloat_s8_uint.usage)) {
        fprintf(stderr,
                "no supported depth-stencil format (VkFormat %d or %d)\n",
                zeta_d24_unorm_s8_uint.vk_format,
                zeta_d32_sfloat_s8_uint.vk_format);
        all_supported = false;
    }

    return all_supported;
}

static bool is_device_compatible(VkPhysicalDevice device)
{
    VkPhysicalDeviceProperties props;
    vkGetPhysicalDeviceProperties(device, &props);
    if (props.apiVersion < VK_API_VERSION_1_1) {
        return false;
    }

    QueueFamilyIndices indices = pgraph_vk_find_queue_families(device);

    return is_queue_family_indicies_complete(indices) &&
           check_device_support_required_extensions(device) &&
           check_device_support_required_formats(device);
    // FIXME: Check vram
}

static bool select_physical_device(PGRAPHState *pg, Error **errp)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkResult result;

    uint32_t num_physical_devices = 0;

    result =
        vkEnumeratePhysicalDevices(r->instance, &num_physical_devices, NULL);
    if (result != VK_SUCCESS || num_physical_devices == 0) {
        error_setg(errp, "Failed to find GPUs with Vulkan support");
        return false;
    }

    g_autofree VkPhysicalDevice *devices =
        g_malloc_n(num_physical_devices, sizeof(VkPhysicalDevice));
    vkEnumeratePhysicalDevices(r->instance, &num_physical_devices, devices);

    const char *preferred_device = g_config.display.vulkan.preferred_physical_device;
    int preferred_device_index = -1;

    fprintf(stderr, "Available physical devices:\n");
    for (int i = 0; i < num_physical_devices; i++) {
        vkGetPhysicalDeviceProperties(devices[i], &r->device_props);
        bool is_preferred =
            preferred_device &&
            !strcmp(r->device_props.deviceName, preferred_device);
        if (is_preferred) {
            preferred_device_index = i;
        }
        fprintf(stderr, "- %s%s\n", r->device_props.deviceName,
                is_preferred ? " *" : "");
    }

    r->physical_device = VK_NULL_HANDLE;

    if (preferred_device_index >= 0 &&
        is_device_compatible(devices[preferred_device_index])) {
        r->physical_device = devices[preferred_device_index];
    } else {
        for (int i = 0; i < num_physical_devices; i++) {
            if (is_device_compatible(devices[i])) {
                r->physical_device = devices[i];
                break;
            }
        }
    }
    if (r->physical_device == VK_NULL_HANDLE) {
        error_setg(errp, "Failed to find a suitable GPU");
        return false;
    }

    vkGetPhysicalDeviceProperties(r->physical_device, &r->device_props);
    r->max_1d_compute_group_size =
        MIN(r->device_props.limits.maxComputeWorkGroupSize[0],
            r->device_props.limits.maxComputeWorkGroupInvocations);
    xemu_settings_set_string(&g_config.display.vulkan.preferred_physical_device,
                             r->device_props.deviceName);
    r->vk_api_version = MIN(r->vk_api_version, r->device_props.apiVersion);

    {
        char vendor[16];
        char version[48];

        g_snprintf(vendor, sizeof(vendor), "0x%04x",
                   r->device_props.vendorID);
        g_snprintf(version, sizeof(version), "%u.%u.%u",
                   VK_VERSION_MAJOR(r->device_props.driverVersion),
                   VK_VERSION_MINOR(r->device_props.driverVersion),
                   VK_VERSION_PATCH(r->device_props.driverVersion));
        xgrid_diagnostics_set_graphics("vulkan", vendor,
                                       r->device_props.deviceName, version);
    }

    fprintf(stderr,
            "Selected physical device: %s\n"
            "- Vendor: %x, Device: %x\n"
            "- Driver Version: %d.%d.%d\n",
            r->device_props.deviceName,
            r->device_props.vendorID,
            r->device_props.deviceID,
            VK_VERSION_MAJOR(r->device_props.driverVersion),
            VK_VERSION_MINOR(r->device_props.driverVersion),
            VK_VERSION_PATCH(r->device_props.driverVersion));

    return true;
}

static bool create_logical_device(PGRAPHState *pg, Error **errp)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkResult result;

    init_debug_quirks(pg);

    QueueFamilyIndices indices =
        pgraph_vk_find_queue_families(r->physical_device);

    g_autoptr(VkExtensionPropertiesArray) available_extensions =
        get_available_device_extensions(r->physical_device);

    g_autoptr(StringArray) enabled_extension_names =
        get_required_device_extension_names();

    /*
     * MoltenVK advertises the portability subset on the physical device. The
     * extension is required when advertised; conformant implementations do not
     * list it, so this stays quiet there.
     */
    static const char *const portability_subset =
        VK_KHR_PORTABILITY_SUBSET_EXTENSION_NAME;
    bool portability_subset_enabled =
        is_extension_available(available_extensions, portability_subset);
    if (portability_subset_enabled) {
        g_array_append_val(enabled_extension_names, portability_subset);
    }

    add_optional_device_extension_names(pg, available_extensions,
                                        enabled_extension_names);

    fprintf(stderr, "Enabled device extensions:\n");
    for (int i = 0; i < enabled_extension_names->len; i++) {
        fprintf(stderr, "- %s\n",
                g_array_index(enabled_extension_names, char *, i));
    }

    float queuePriority[2] = { 1.0f, 1.0f };
    uint32_t queue_count = 1;

    /*
     * Presentation and headless readback run on their own queue so they never
     * submit to the renderer's queue from the display thread. When the family
     * only exposes one queue the presenter shares it; the renderer is idle at
     * the publish point.
     */
    if (indices.queue_count > 1) {
        queue_count = 2;
    }

    VkDeviceQueueCreateInfo queue_create_info = {
        .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
        .queueFamilyIndex = indices.queue_family,
        .queueCount = queue_count,
        .pQueuePriorities = queuePriority,
    };

    // Check device features
    VkPhysicalDeviceFeatures physical_device_features;
    vkGetPhysicalDeviceFeatures(r->physical_device, &physical_device_features);
    memset(&r->enabled_physical_device_features, 0,
           sizeof(r->enabled_physical_device_features));

    struct {
        const char *name;
        VkBool32 available, *enabled;
        bool required;
    } desired_features[] = {
        // clang-format off
        #define F(n, req) { \
            .name = #n, \
            .available = physical_device_features.n, \
            .enabled = &r->enabled_physical_device_features.n, \
            .required = req, \
        }
        F(depthClamp, true),
        F(fillModeNonSolid, false),
        F(geometryShader, false),
        F(logicOp, false),
        F(occlusionQueryPrecise, true),
        F(samplerAnisotropy, false),
        F(shaderClipDistance, true),
        F(shaderTessellationAndGeometryPointSize, false),
        F(wideLines, false),
        #undef F
        // clang-format on
    };

    bool all_required_features_available = true;
    for (int i = 0; i < ARRAY_SIZE(desired_features); i++) {
        if (desired_features[i].required &&
            desired_features[i].available != VK_TRUE) {
            fprintf(stderr,
                    "Error: Device does not support required feature %s\n",
                    desired_features[i].name);
            all_required_features_available = false;
        }
        *desired_features[i].enabled = desired_features[i].available;
    }

    if (!all_required_features_available) {
        error_setg(errp, "Device does not support required features");
        return false;
    }

    if (portability_subset_enabled) {
        VkPhysicalDevicePortabilitySubsetFeaturesKHR portability_features = {
            .sType =
                VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PORTABILITY_SUBSET_FEATURES_KHR,
        };
        VkPhysicalDeviceFeatures2 features2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
            .pNext = &portability_features,
        };

        vkGetPhysicalDeviceFeatures2(r->physical_device, &features2);
        r->image_view_format_swizzle =
            portability_features.imageViewFormatSwizzle == VK_TRUE;
    }

    if (pgraph_vk_cap_disabled(r, PGRAPH_VK_CAP_IMAGE_VIEW_SWIZZLE)) {
        r->image_view_format_swizzle = false;
    }
    if (!r->image_view_format_swizzle) {
        fprintf(stderr,
                "Vulkan: image-view component swizzle is unavailable or "
                "disabled; the pixel shader applies the texture swizzle\n");
    }

    void *next_struct = NULL;

    if (r->present_id_extension_enabled) {
        VkPhysicalDevicePresentIdFeaturesKHR available_id = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR,
        };
        VkPhysicalDevicePresentWaitFeaturesKHR available_wait = {
            .sType =
                VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_WAIT_FEATURES_KHR,
            .pNext = &available_id,
        };
        VkPhysicalDeviceFeatures2 features2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
            .pNext = &available_wait,
        };

        vkGetPhysicalDeviceFeatures2(r->physical_device, &features2);
        if (!available_id.presentId) {
            r->present_id_extension_enabled = false;
            r->present_wait_extension_enabled = false;
        } else if (!available_wait.presentWait) {
            r->present_wait_extension_enabled = false;
        }
    }

    VkPhysicalDevicePresentIdFeaturesKHR present_id_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR,
        .presentId = VK_TRUE,
    };
    VkPhysicalDevicePresentWaitFeaturesKHR present_wait_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_WAIT_FEATURES_KHR,
        .presentWait = VK_TRUE,
    };
    if (r->present_wait_extension_enabled) {
        present_wait_features.pNext = next_struct;
        next_struct = &present_wait_features;
    }
    if (r->present_id_extension_enabled) {
        present_id_features.pNext = next_struct;
        next_struct = &present_id_features;
    }

    VkPhysicalDeviceExtendedDynamicStateFeaturesEXT eds1_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTENDED_DYNAMIC_STATE_FEATURES_EXT,
        .extendedDynamicState = VK_TRUE,
    };
    VkPhysicalDeviceVertexInputDynamicStateFeaturesEXT vids_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VERTEX_INPUT_DYNAMIC_STATE_FEATURES_EXT,
        .vertexInputDynamicState = VK_TRUE,
    };
    VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT gpl_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_FEATURES_EXT,
        .graphicsPipelineLibrary = VK_TRUE,
    };
    if (r->extended_dynamic_state) {
        eds1_features.pNext = next_struct;
        next_struct = &eds1_features;
    }
    if (r->vertex_input_dynamic_state) {
        vids_features.pNext = next_struct;
        next_struct = &vids_features;
    }
    if (r->graphics_pipeline_library) {
        gpl_features.pNext = next_struct;
        next_struct = &gpl_features;
    }

    r->shader_demote_to_helper_invocation = false;
#ifdef VK_API_VERSION_1_3
    /*
     * SPIR-V 1.6, used for Vulkan 1.3 and newer, lowers `discard` to
     * OpDemoteToHelperInvocation. Enable the matching core feature so the
     * fragment shaders generated by the GLSL compiler validate; otherwise
     * fall back to the SPIR-V 1.5 target that emits OpKill.
     */
    VkPhysicalDeviceVulkan13Features vulkan13_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES,
    };
    if (r->vk_api_version >= VK_API_VERSION_1_3) {
        VkPhysicalDeviceVulkan13Features available_vulkan13_features = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES,
        };
        VkPhysicalDeviceFeatures2 features2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
            .pNext = &available_vulkan13_features,
        };

        vkGetPhysicalDeviceFeatures2(r->physical_device, &features2);
        if (available_vulkan13_features.shaderDemoteToHelperInvocation) {
            vulkan13_features.shaderDemoteToHelperInvocation = VK_TRUE;
            r->shader_demote_to_helper_invocation = true;
        } else {
            fprintf(stderr,
                    "Warning: shaderDemoteToHelperInvocation is unavailable; "
                    "compiling older SPIR-V for discard shaders\n");
        }
    }

    if (r->shader_demote_to_helper_invocation) {
        vulkan13_features.pNext = next_struct;
        next_struct = &vulkan13_features;
    }
#endif

    VkPhysicalDeviceCustomBorderColorFeaturesEXT custom_border_features;
    if (r->custom_border_color_extension_enabled) {
        custom_border_features = (VkPhysicalDeviceCustomBorderColorFeaturesEXT){
            .sType =
                VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_CUSTOM_BORDER_COLOR_FEATURES_EXT,
            .customBorderColors = VK_TRUE,
            .pNext = next_struct,
        };
        next_struct = &custom_border_features;
    }

    r->timeline_semaphore_enabled = false;
#ifdef VK_API_VERSION_1_2
    VkPhysicalDeviceVulkan12Features timeline_features = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES,
    };
    if (r->vk_api_version >= VK_API_VERSION_1_2) {
        VkPhysicalDeviceVulkan12Features available_vulkan12_features = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES,
        };
        VkPhysicalDeviceFeatures2 features2 = {
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
            .pNext = &available_vulkan12_features,
        };

        vkGetPhysicalDeviceFeatures2(r->physical_device, &features2);
        if (available_vulkan12_features.timelineSemaphore) {
            timeline_features.timelineSemaphore = VK_TRUE;
            r->timeline_semaphore_enabled = true;
        } else {
            fprintf(stderr,
                    "Warning: timelineSemaphore is unavailable; waiting on "
                    "display fences at the handoff\n");
        }
    }
    if (r->timeline_semaphore_enabled) {
        timeline_features.pNext = next_struct;
        next_struct = &timeline_features;
    }
#endif

    VkDeviceCreateInfo device_create_info = {
        .sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
        .queueCreateInfoCount = 1,
        .pQueueCreateInfos = &queue_create_info,
        .pEnabledFeatures = &r->enabled_physical_device_features,
        .enabledExtensionCount = enabled_extension_names->len,
        .ppEnabledExtensionNames =
            enabled_extension_names->len > 0
                ? &g_array_index(enabled_extension_names, const char *, 0)
                : NULL,
        .pNext = next_struct,
    };

    /*
     * Device layers are legacy and were never valid for validation; the
     * instance layer above is the supported path. MoltenVK rejects a non-zero
     * device layer count.
     */
    result = vkCreateDevice(r->physical_device, &device_create_info, NULL,
                            &r->device);
    if (result != VK_SUCCESS) {
        error_setg(errp, "Failed to create logical device (%d)", result);
        return false;
    }

    volkLoadDevice(r->device);

    vkGetDeviceQueue(r->device, indices.queue_family, 0, &r->queue);
    r->queue_family = indices.queue_family;

    if (queue_count > 1) {
        vkGetDeviceQueue(r->device, indices.queue_family, 1,
                         &r->present_queue);
        r->present_queue_family = indices.queue_family;
        r->present_queue_ready = true;
    }

    fprintf(stderr,
            "Vulkan: capabilities: vk13=%s swizzle=%s cbc=%s mem_budget=%s "
            "present_id=%s present_wait=%s\n",
            r->shader_demote_to_helper_invocation ? "on" : "off",
            r->image_view_format_swizzle ? "on" : "off",
            r->custom_border_color_extension_enabled ? "on" : "off",
            r->memory_budget_extension_enabled ? "on" : "off",
            r->present_id_extension_enabled ? "on" : "off",
            r->present_wait_extension_enabled ? "on" : "off");

    return true;
}

uint32_t pgraph_vk_get_memory_type(PGRAPHState *pg, uint32_t type_bits,
                                   VkMemoryPropertyFlags properties)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkPhysicalDeviceMemoryProperties prop;
    vkGetPhysicalDeviceMemoryProperties(r->physical_device, &prop);
    for (uint32_t i = 0; i < prop.memoryTypeCount; i++) {
        if ((prop.memoryTypes[i].propertyFlags & properties) == properties &&
            type_bits & (1 << i)) {
            return i;
        }
    }
    return 0xFFFFFFFF; // Unable to find memoryType
}

static bool init_allocator(PGRAPHState *pg, Error **errp)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    VkResult result;

    VmaAllocatorCreateInfo create_info = {
        .flags = (r->memory_budget_extension_enabled ?
                      VMA_ALLOCATOR_CREATE_EXT_MEMORY_BUDGET_BIT :
                      0),
        .vulkanApiVersion = r->vk_api_version,
        .instance = r->instance,
        .physicalDevice = r->physical_device,
        .device = r->device,
    };

    VmaVulkanFunctions vulkan_functions;
    VkResult res = vmaImportVulkanFunctionsFromVolk(&create_info, &vulkan_functions);
    if (res != VK_SUCCESS) {
        error_setg(errp, "vmaImportVulkanFunctionsFromVolk failed");
        return false;
    }
    create_info.pVulkanFunctions = &vulkan_functions;

    result = vmaCreateAllocator(&create_info, &r->allocator);
    if (result != VK_SUCCESS) {
        error_setg(errp, "vmaCreateAllocator failed");
        return false;
    }

    return true;
}

void pgraph_vk_init_instance(PGRAPHState *pg, Error **errp)
{
    init_debug_capabilities(pg);

    if (create_instance(pg, errp) &&
        select_physical_device(pg, errp) &&
        create_logical_device(pg, errp) &&
        init_allocator(pg, errp)) {
        return;
    }

    pgraph_vk_finalize_instance(pg);

    const char *msg = "Failed to initialize Vulkan renderer";
    if (*errp) {
        error_prepend(errp, "%s: ", msg);
    } else {
        error_setg(errp, "%s", msg);
    }
}

void pgraph_vk_finalize_instance(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (r->device != VK_NULL_HANDLE) {
        pgraph_vk_wait_command_buffer(pg);
    }

    /* The presenter owns the swapchain, surface and its device objects. */
    xemu_vk_present_cleanup();

    if (r->allocator != VK_NULL_HANDLE) {
        vmaDestroyAllocator(r->allocator);
        r->allocator = VK_NULL_HANDLE;
    }

    if (r->device != VK_NULL_HANDLE) {
        vkDestroyDevice(r->device, NULL);
        r->device = VK_NULL_HANDLE;
    }

    if (r->debug_messenger != VK_NULL_HANDLE) {
        vkDestroyDebugUtilsMessengerEXT(r->instance, r->debug_messenger, NULL);
        r->debug_messenger = VK_NULL_HANDLE;
    }

    if (r->instance != VK_NULL_HANDLE) {
        vkDestroyInstance(r->instance, NULL);
        r->instance = VK_NULL_HANDLE;
    }

    volkFinalize();
}
