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

#ifndef HW_XBOX_NV2A_PGRAPH_VK_RENDERER_H
#define HW_XBOX_NV2A_PGRAPH_VK_RENDERER_H

#include "qemu/osdep.h"
#include "qemu/thread.h"
#include "qemu/queue.h"
#include "qemu/lru.h"
#include "hw/hw.h"
#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/nv2a_regs.h"
#include "hw/xbox/nv2a/pgraph/surface.h"
#include "hw/xbox/nv2a/pgraph/texture.h"
#include "hw/xbox/nv2a/pgraph/glsl/shaders.h"
#include "xgrid-core/display/xgrid-pvideo.h"

#include <vulkan/vulkan.h>
#include <glslang/Include/glslang_c_interface.h>
#include <volk.h>
#include <spirv_reflect.h>
#include <vk_mem_alloc.h>

/*
 * Build with Vulkan headers that predate VK_EXT_graphics_pipeline_library
 * (for example the Ubuntu 22.04 libvulkan-dev package used for the Linux x64
 * release). The extension is only enabled at runtime when the loader and
 * driver report it; these definitions mirror the Vulkan specification.
 */
#ifndef VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME
#define VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME \
    "VK_EXT_graphics_pipeline_library"
#define VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_FEATURES_EXT \
    ((VkStructureType)1000320000)
#define VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_PROPERTIES_EXT \
    ((VkStructureType)1000320001)
#define VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_LIBRARY_CREATE_INFO_EXT \
    ((VkStructureType)1000320002)

typedef enum VkGraphicsPipelineLibraryFlagBitsEXT {
    VK_GRAPHICS_PIPELINE_LIBRARY_VERTEX_INPUT_INTERFACE_BIT_EXT = 0x00000001,
    VK_GRAPHICS_PIPELINE_LIBRARY_PRE_RASTERIZATION_SHADERS_BIT_EXT = 0x00000002,
    VK_GRAPHICS_PIPELINE_LIBRARY_FRAGMENT_SHADER_BIT_EXT = 0x00000004,
    VK_GRAPHICS_PIPELINE_LIBRARY_FRAGMENT_OUTPUT_INTERFACE_BIT_EXT = 0x00000008,
    VK_GRAPHICS_PIPELINE_LIBRARY_FLAG_BITS_MAX_ENUM_EXT = 0x7FFFFFFF
} VkGraphicsPipelineLibraryFlagBitsEXT;
typedef VkFlags VkGraphicsPipelineLibraryFlagsEXT;

typedef struct VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT {
    VkStructureType sType;
    void *pNext;
    VkBool32 graphicsPipelineLibrary;
} VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT;

typedef struct VkPhysicalDeviceGraphicsPipelineLibraryPropertiesEXT {
    VkStructureType sType;
    void *pNext;
    VkBool32 graphicsPipelineLibraryFastLinking;
    VkBool32 graphicsPipelineLibraryIndependentInterpolationDecoration;
} VkPhysicalDeviceGraphicsPipelineLibraryPropertiesEXT;

typedef struct VkGraphicsPipelineLibraryCreateInfoEXT {
    VkStructureType sType;
    const void *pNext;
    VkGraphicsPipelineLibraryFlagsEXT flags;
} VkGraphicsPipelineLibraryCreateInfoEXT;
#endif

#include "debug.h"
#include "constants.h"
#include "glsl.h"
#include "overrides.h"

/*
 * Metal always enables primitive restart; MoltenVK rejects a pipeline that
 * asks to disable it.
 */
#if defined(VK_USE_PLATFORM_METAL_EXT)
#define XGRID_VK_PRIMITIVE_RESTART VK_TRUE
#else
#define XGRID_VK_PRIMITIVE_RESTART VK_FALSE
#endif

typedef struct QueueFamilyIndices {
    int queue_family;
    uint32_t queue_count;
} QueueFamilyIndices;

typedef struct MemorySyncRequirement {
    hwaddr addr, size;
} MemorySyncRequirement;

typedef struct RenderPassState {
    VkFormat color_format;
    VkFormat zeta_format;
} RenderPassState;

typedef struct RenderPass {
    RenderPassState state;
    VkRenderPass render_pass;
} RenderPass;

typedef struct PipelineKey {
    bool clear;
    RenderPassState render_pass_state;
    ShaderState shader_state;
    uint32_t regs[9];
    VkVertexInputBindingDescription binding_descriptions[NV2A_VERTEXSHADER_ATTRIBUTES];
    VkVertexInputAttributeDescription attribute_descriptions[NV2A_VERTEXSHADER_ATTRIBUTES];
} PipelineKey;

typedef struct PipelineBinding {
    LruNode node;
    PipelineKey key;
    VkPipelineLayout layout;
    VkPipeline pipeline;
    VkRenderPass render_pass;
    unsigned int draw_time;
    bool has_dynamic_line_width;
    bool usage_recorded;
    bool shared_layout;
    bool shared_pipeline;
    bool uses_interpreter_shader;
    bool async_pending;
    uint64_t async_id;
} PipelineBinding;

typedef struct PGRAPHVkDrawDynamicState {
    bool eds_valid;
    VkCullModeFlags cull_mode;
    VkFrontFace front_face;
    VkBool32 depth_test_enable;
    VkBool32 depth_write_enable;
    VkCompareOp depth_compare_op;
    VkBool32 stencil_test_enable;
    VkStencilOp stencil_fail_op;
    VkStencilOp stencil_pass_op;
    VkStencilOp stencil_depth_fail_op;
    VkCompareOp stencil_compare_op;
    uint32_t stencil_compare_mask;
    uint32_t stencil_write_mask;
    uint32_t stencil_reference;
    bool blend_valid;
    float blend_constants[4];
    bool vertex_input_valid;
    bool vertex_input_uses_interpreter;
    uint64_t vertex_input_generation;
    uint32_t num_bindings;
    uint32_t num_attributes;
    VkVertexInputBindingDescription2EXT bindings[NV2A_VERTEXSHADER_ATTRIBUTES];
    VkVertexInputAttributeDescription2EXT attributes[NV2A_VERTEXSHADER_ATTRIBUTES];
} PGRAPHVkDrawDynamicState;

enum Buffer {
    BUFFER_STAGING_DST,
    BUFFER_STAGING_SRC,
    BUFFER_COMPUTE_DST,
    BUFFER_COMPUTE_SRC,
    BUFFER_INDEX,
    BUFFER_INDEX_STAGING,
    BUFFER_VERTEX_RAM,
    BUFFER_VERTEX_INLINE,
    BUFFER_VERTEX_INLINE_STAGING,
    BUFFER_UNIFORM,
    BUFFER_UNIFORM_STAGING,
    BUFFER_COUNT
};

typedef struct StorageBuffer {
    VkBuffer buffer;
    VkBufferUsageFlags usage;
    VmaAllocationCreateInfo alloc_info;
    VmaAllocation allocation;
    VkMemoryPropertyFlags properties;
    size_t buffer_offset;
    size_t buffer_size;
    uint8_t *mapped;
} StorageBuffer;

typedef struct SurfaceBinding {
    QTAILQ_ENTRY(SurfaceBinding) entry;
    MemAccessCallback *access_cb;

    hwaddr vram_addr;

    SurfaceShape shape;
    uintptr_t dma_addr;
    uintptr_t dma_len;
    bool color;
    bool swizzle;

    unsigned int width;
    unsigned int height;
    unsigned int pitch;
    size_t size;

    bool cleared;
    int frame_time;
    int draw_time;
    bool draw_dirty;
    bool download_pending;
    bool upload_pending;

    BasicSurfaceFormatInfo fmt;
    SurfaceFormatInfo host_fmt;

    VkImage image;
    VkImageView image_view;
    VmaAllocation allocation;

    // Used for scaling
    VkImage image_scratch;
    VkImageLayout image_scratch_current_layout;
    VmaAllocation allocation_scratch;

    bool initialized;
} SurfaceBinding;

typedef struct ShaderModuleInfo {
    int refcnt;
    GByteArray *spirv;
    VkShaderModule module;
    SpvReflectShaderModule reflect_module;
    SpvReflectDescriptorSet **descriptor_sets;
    ShaderUniformLayout uniforms;
    ShaderUniformLayout push_constants;
} ShaderModuleInfo;

typedef struct ShaderModuleCacheKey {
    VkShaderStageFlagBits kind;
    union {
        struct {
            VshState state;
            GenVshGlslOptions glsl_opts;
        } vsh;
        struct {
            GeomState state;
            GenGeomGlslOptions glsl_opts;
        } geom;
        struct {
            PshState state;
            GenPshGlslOptions glsl_opts;
        } psh;
    };
} ShaderModuleCacheKey;

typedef struct ShaderModuleCacheEntry {
    LruNode node;
    ShaderModuleCacheKey key;
    ShaderModuleInfo *module_info;
} ShaderModuleCacheEntry;

typedef struct ShaderBinding {
    LruNode node;
    ShaderState state;
    struct {
        ShaderModuleInfo *module_info;
        VshUniformLocs uniform_locs;
    } vsh;
    struct {
        ShaderModuleInfo *module_info;
    } geom;
    struct {
        ShaderModuleInfo *module_info;
        PshUniformLocs uniform_locs;
    } psh;
    bool interp_fallback;
    uint32_t *interp_config;
    size_t interp_config_words;
} ShaderBinding;

typedef struct TextureKey {
    TextureShape state;
    hwaddr texture_vram_offset;
    hwaddr texture_length;
    hwaddr palette_vram_offset;
    hwaddr palette_length;
    float scale;
    uint32_t filter;
    uint32_t address;
    uint32_t border_color;
    uint32_t max_anisotropy;
    uint64_t pack_hash;
} TextureKey;

struct XGridTextureImage;

typedef struct TextureBinding {
    LruNode node;
    TextureKey key;
    VkImage image;
    VkImageLayout current_layout;
    VkImageView image_view;
    VmaAllocation allocation;
    VkSampler sampler;
    const struct XGridTextureImage *override_image;
    bool possibly_dirty;
    uint64_t hash;
    uint8_t content_hash_misses;
    bool skip_content_hash;
    unsigned int draw_time;
    uint32_t submit_time;
} TextureBinding;

typedef struct QueryReport {
    QSIMPLEQ_ENTRY(QueryReport) entry;
    bool clear;
    uint32_t parameter;
    unsigned int query_count;
    struct QueryReport *free_next;
} QueryReport;

typedef struct QueryReportPoolChunk QueryReportPoolChunk;

typedef XGridPvideoOverlayState PvideoState;

#define PGRAPH_VK_DISPLAY_SLOT_COUNT 4

typedef struct PGRAPHVkDisplaySlot {
    VkCommandBuffer command_buffer;
    VkFence fence;
    VkDescriptorSet descriptor_set;
    bool fence_pending;
    VkBuffer vga_buffer;
    VkDeviceMemory vga_memory;
    VkDeviceSize vga_buffer_size;
    uint8_t *vga_mapped;
} PGRAPHVkDisplaySlot;

typedef struct PGRAPHVkDisplayState {
    ShaderModuleInfo *display_frag;

    VkDescriptorPool descriptor_pool;
    VkDescriptorSetLayout descriptor_set_layout;

    VkPipelineLayout pipeline_layout;
    VkPipeline pipeline;

    VkRenderPass render_pass;
    VkFramebuffer framebuffer;

    VkImage image;
    VkImageView image_view;
    VkDeviceMemory memory;
    VkImageLayout image_layout;
    VkSampler sampler;
    PGRAPHVkDisplaySlot slots[PGRAPH_VK_DISPLAY_SLOT_COUNT];
    int next_slot;
    int current_slot;
    VkQueue last_submit_queue;
    VkSemaphore ready_semaphore;
    uint64_t generation;
    bool vga_valid;
    int vga_pending_slot;
    int vga_pending_width;
    int vga_pending_height;
    VkDeviceSize vga_pending_size;

    struct {
        PvideoState state[2];
        int width[2], height[2];
        VkImage image[2];
        VkImageView image_view[2];
        VmaAllocation allocation[2];
        VkSampler sampler[2];
        XGridPvideoUploadCache cache[2];
    } pvideo;

    int width, height;
    int draw_time;

    /* Published with every frame so a sink can present without GL. */
    XGridVulkanFrameInfo frame_info;
} PGRAPHVkDisplayState;

#define PGRAPH_VK_AUX_SLOT_COUNT 8

typedef struct PGRAPHVkAuxSlot {
    VkCommandBuffer command_buffer;
    VkFence fence;
    bool in_use;
} PGRAPHVkAuxSlot;

typedef struct ComputePipelineKey {
    VkFormat host_fmt;
    bool pack;
    int workgroup_size;
} ComputePipelineKey;

typedef struct ComputePipeline {
    LruNode node;
    ComputePipelineKey key;
    VkPipeline pipeline;
} ComputePipeline;

typedef struct PGRAPHVkComputeState {
    VkDescriptorPool descriptor_pool;
    VkDescriptorSetLayout descriptor_set_layout;
    VkDescriptorSet descriptor_sets[1024];
    int descriptor_set_index;
    VkPipelineLayout pipeline_layout;
    Lru pipeline_cache;
    ComputePipeline *pipeline_cache_entries;
} PGRAPHVkComputeState;

typedef struct FramebufferBinding FramebufferBinding;

typedef struct PGRAPHVkState {
    uint32_t vk_api_version;
    VkInstance instance;
    VkDebugUtilsMessengerEXT debug_messenger;
    int debug_depth;

    /* Debug capability/quirks overrides, resolved during device setup. */
    uint32_t disabled_capabilities;
    uint32_t quirks;

    bool debug_utils_extension_enabled;
    bool custom_border_color_extension_enabled;
    bool memory_budget_extension_enabled;
    bool present_id_extension_enabled;
    bool present_wait_extension_enabled;
    /*
     * True when VkImageViewCreateInfo::components may remap texture
     * components. VK_KHR_portability_subset can report this as unsupported;
     * the pixel shader then applies the same remap itself.
     */
    bool image_view_format_swizzle;
    /* True when SPIR-V 1.6 discard shaders may use OpDemoteToHelperInvocation. */
    bool shader_demote_to_helper_invocation;
    /* True when timeline semaphores are available for display handoff. */
    bool timeline_semaphore_enabled;
    /* VK_EXT_extended_dynamic_state */
    bool extended_dynamic_state;
    /* VK_EXT_vertex_input_dynamic_state */
    bool vertex_input_dynamic_state;
    /* VK_EXT_graphics_pipeline_library */
    bool graphics_pipeline_library;

    VkPhysicalDevice physical_device;
    VkPhysicalDeviceFeatures enabled_physical_device_features;
    VkPhysicalDeviceProperties device_props;
    uint32_t max_1d_compute_group_size;
    VkDevice device;
    VmaAllocator allocator;
    uint32_t allocator_last_submit_index;

    VkQueue queue;
    int queue_family;
    /* Second queue used by the display sink when the family provides one. */
    VkQueue present_queue;
    int present_queue_family;
    bool present_queue_ready;
    VkCommandPool command_pool;
    VkCommandBuffer command_buffers[2 + PGRAPH_VK_AUX_SLOT_COUNT];

    VkCommandBuffer command_buffer;
    VkSemaphore command_buffer_semaphore;
    VkFence command_buffer_fence;
    unsigned int command_buffer_start_time;
    bool in_command_buffer;
    bool command_buffer_fence_pending;
    bool command_buffer_budget_pending;
    uint32_t submit_count;

    bool in_aux_command_buffer;
    VkCommandBuffer sync_command_buffer;
    bool in_sync_command_buffer;
    PGRAPHVkAuxSlot aux_slots[PGRAPH_VK_AUX_SLOT_COUNT];
    int aux_slot_active;
    int aux_slot_next;
    int aux_slot_last_submitted;

    GHashTable *framebuffer_cache;
    FramebufferBinding *framebuffer_lru_head;
    FramebufferBinding *framebuffer_lru_tail;
    FramebufferBinding *current_framebuffer;
    unsigned int framebuffer_cache_count;
    uint64_t framebuffer_use_generation;
    bool framebuffer_dirty;

    VkRenderPass render_pass;
    GArray *render_passes; // RenderPass
    bool in_render_pass;
    bool in_draw;

    Lru pipeline_cache;
    VkPipelineCache vk_pipeline_cache;
    QemuMutex pipeline_cache_lock;
    PipelineBinding *pipeline_cache_entries;
    PipelineBinding *pipeline_binding;
    bool pipeline_binding_changed;
    VkPipelineLayout pipeline_layouts[NV2A_VERTEXSHADER_ATTRIBUTES + 1];
    PGRAPHVkDrawDynamicState draw_dynamic_state;

    VkDescriptorSetLayout descriptor_set_layout;
    GArray *descriptor_pools;
    GArray *descriptor_sets;
    int descriptor_set_index;
    VkDescriptorSet bound_descriptor_set;
    VkPipelineLayout bound_descriptor_layout;
    size_t bound_uniform_buffer_offsets[2];

    StorageBuffer storage_buffers[BUFFER_COUNT];

    MemorySyncRequirement vertex_ram_buffer_syncs[NV2A_VERTEXSHADER_ATTRIBUTES];
    size_t num_vertex_ram_buffer_syncs;
    unsigned long *uploaded_bitmap;
    size_t bitmap_size;
    bool vertex_ram_ready;

    VkVertexInputAttributeDescription vertex_attribute_descriptions[NV2A_VERTEXSHADER_ATTRIBUTES];
    int vertex_attribute_to_description_location[NV2A_VERTEXSHADER_ATTRIBUTES];
    int num_active_vertex_attribute_descriptions;

    VkVertexInputBindingDescription vertex_binding_descriptions[NV2A_VERTEXSHADER_ATTRIBUTES];
    int num_active_vertex_binding_descriptions;
    uint64_t vertex_input_generation;
    hwaddr vertex_attribute_offsets[NV2A_VERTEXSHADER_ATTRIBUTES];

    QTAILQ_HEAD(, SurfaceBinding) surfaces;
    QTAILQ_HEAD(, SurfaceBinding) invalid_surfaces;
    SurfaceBinding *color_binding, *zeta_binding;
    bool downloads_pending;
    QemuEvent downloads_complete;
    bool download_dirty_surfaces_pending;
    QemuEvent dirty_surfaces_download_complete; // common
    GArray *surface_download_batch;
    size_t surface_download_batch_bytes;
    TextureScratch surface_download_scratch;

    Lru texture_cache;
    TextureBinding *texture_cache_entries;
    TextureScratch texture_upload_scratch;
    TextureBinding *texture_bindings[NV2A_MAX_TEXTURES];
    bool texture_invalid[NV2A_MAX_TEXTURES];
    TextureBinding dummy_texture;
    bool texture_bindings_changed;
    VkFormatProperties *texture_format_properties;

    Lru shader_cache;
    ShaderBinding *shader_cache_entries;
    ShaderBinding *shader_binding;
    ShaderModuleInfo *quad_vert_module, *solid_frag_module;
    bool shader_bindings_changed;
    bool use_push_constants_for_uniform_attrs;
    int interpreter_available;
    ShaderModuleInfo *interp_vsh;
    ShaderModuleInfo *interp_psh;

    Lru shader_module_cache;
    GPtrArray *shader_module_cache_chunks;

    /*
     * Cached uniform values for the current shader binding. Only uniforms
     * whose source state changed are regenerated and copied to the module
     * UBO layout; each stage uses a dynamic UBO offset so uniform-only
     * changes do not consume descriptor sets.
     */
    size_t uniform_buffer_offsets[2];
    size_t interp_config_offset;
    size_t interp_config_size;
    bool uniform_stage_changed[2];
    bool uniform_cache_valid;
    ShaderBinding *uniform_cache_binding;
    uint64_t uniform_cache_hash;
    VshUniformValues vsh_uniform_values;
    PshUniformValues psh_uniform_values;
    SurfaceShape uniform_cache_surface_shape;
    int uniform_cache_binding_dim[6];
    unsigned int uniform_cache_surface_scale;
    uint32_t uniform_cache_primitive_mode;

    GArray *retired_pipelines;
    uint64_t next_pipeline_job_id;

    VkQueryPool query_pool;
    int max_queries_in_flight; // FIXME: Move out to constant
    int num_queries_in_flight;
    bool new_query_needed;
    bool query_in_flight;
    uint32_t zpass_pixel_count_result;
    uint64_t *query_results;
    QueryReportPoolChunk *report_chunks;
    QueryReport *report_free_list;
    QSIMPLEQ_HEAD(, QueryReport) report_queue;

    SurfaceFormatInfo kelvin_surface_zeta_vk_map[3];

    uint32_t clear_parameter;

    PGRAPHVkDisplayState display;
    PGRAPHVkComputeState compute;
} PGRAPHVkState;

static inline bool pgraph_vk_cap_disabled(const PGRAPHVkState *r,
                                          PGRAPHVkCapability capability)
{
    return (r->disabled_capabilities & PGRAPH_VK_CAP_BIT(capability)) != 0;
}

static inline bool pgraph_vk_quirk(const PGRAPHVkState *r,
                                   PGRAPHVkQuirk quirk)
{
    return (r->quirks & PGRAPH_VK_QUIRK_BIT(quirk)) != 0;
}

// renderer.c
void pgraph_vk_check_memory_budget(PGRAPHState *pg);

// debug.c
#define RGBA_RED     (float[4]){1,0,0,1}
#define RGBA_YELLOW  (float[4]){1,1,0,1}
#define RGBA_GREEN   (float[4]){0,1,0,1}
#define RGBA_BLUE    (float[4]){0,0,1,1}
#define RGBA_PINK    (float[4]){1,0,1,1}
#define RGBA_DEFAULT (float[4]){0,0,0,0}

void pgraph_vk_debug_init(void);
void pgraph_vk_insert_debug_marker(PGRAPHVkState *r, VkCommandBuffer cmd,
                                   float color[4], const char *format, ...) G_GNUC_PRINTF(4, 5);
void pgraph_vk_begin_debug_marker(PGRAPHVkState *r, VkCommandBuffer cmd,
                                  float color[4], const char *format, ...) G_GNUC_PRINTF(4, 5);
void pgraph_vk_end_debug_marker(PGRAPHVkState *r, VkCommandBuffer cmd);

// instance.c
void pgraph_vk_init_instance(PGRAPHState *pg, Error **errp);
void pgraph_vk_finalize_instance(PGRAPHState *pg);
QueueFamilyIndices pgraph_vk_find_queue_families(VkPhysicalDevice device);
uint32_t pgraph_vk_get_memory_type(PGRAPHState *pg, uint32_t type_bits,
                                   VkMemoryPropertyFlags properties);

// cache.c
GByteArray *pgraph_vk_cache_load(const char *name);
bool pgraph_vk_cache_store(const char *name, const void *data, size_t size);
void pgraph_vk_cache_writer_start(void);
void pgraph_vk_cache_writer_stop(void);
bool pgraph_vk_cache_store_async(const char *name, const void *data,
                                 size_t size);

// draw.c pipeline cache persistence
void pgraph_vk_mark_pipeline_cache_dirty(void);
void pgraph_vk_save_pipeline_cache(PGRAPHState *pg);

// glsl.c
void pgraph_vk_init_glsl_compiler(void);
void pgraph_vk_finalize_glsl_compiler(void);
GByteArray *pgraph_vk_compile_glsl_to_spv(PGRAPHVkState *r,
                                          glslang_stage_t stage,
                                          const char *glsl_source);
GByteArray *pgraph_vk_get_spv_keyed(PGRAPHVkState *r,
                                    VkShaderStageFlagBits stage,
                                    const char *glsl, uint64_t source_hash,
                                    bool background);
GByteArray *pgraph_vk_get_spv(PGRAPHVkState *r, VkShaderStageFlagBits stage,
                              const char *glsl);
VkShaderModule pgraph_vk_create_shader_module_from_spv(PGRAPHVkState *r,
                                                       GByteArray *spv);
ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl_keyed(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl,
    uint64_t source_hash, bool background);
ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl);
void pgraph_vk_ref_shader_module(ShaderModuleInfo *info);
void pgraph_vk_unref_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info);
void pgraph_vk_destroy_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info);

// buffer.c
void pgraph_vk_init_buffers(NV2AState *d);
void pgraph_vk_finalize_buffers(NV2AState *d);
bool pgraph_vk_buffer_has_space_for(PGRAPHState *pg, int index,
                                    VkDeviceSize size,
                                    VkDeviceAddress alignment);
void pgraph_vk_ensure_buffer_capacity(PGRAPHState *pg, int index,
                                      VkDeviceSize required);
void pgraph_vk_ensure_staging_space(PGRAPHState *pg, int index,
                                    VkDeviceSize size,
                                    VkDeviceAddress alignment);
VkDeviceSize pgraph_vk_append_to_buffer(PGRAPHState *pg, int index, void **data,
                                        VkDeviceSize *sizes, size_t count,
                                        VkDeviceAddress alignment);

// command.c
void pgraph_vk_init_command_buffers(PGRAPHState *pg);
void pgraph_vk_finalize_command_buffers(PGRAPHState *pg);
VkCommandBuffer pgraph_vk_begin_single_time_commands(PGRAPHState *pg);
void pgraph_vk_end_single_time_commands(PGRAPHState *pg, VkCommandBuffer cmd);
VkCommandBuffer pgraph_vk_begin_sync_commands(PGRAPHState *pg);
void pgraph_vk_end_sync_commands(PGRAPHState *pg);
void pgraph_vk_wait_last_aux_command(PGRAPHState *pg);
void pgraph_vk_wait_aux_commands(PGRAPHState *pg);
void pgraph_vk_wait_aux_in_flight(PGRAPHVkState *r);
VkDeviceSize pgraph_vk_alloc_aux_staging(PGRAPHState *pg, VkDeviceSize size);

// image.c
void pgraph_vk_transition_image_layout(PGRAPHState *pg, VkCommandBuffer cmd,
                                       VkImage image, VkFormat format,
                                       VkImageLayout oldLayout,
                                       VkImageLayout newLayout);

// vertex.c
void pgraph_vk_bind_vertex_attributes(NV2AState *d, unsigned int min_element,
                                      unsigned int max_element,
                                      bool inline_data,
                                      unsigned int inline_stride,
                                      unsigned int provoking_element);
void pgraph_vk_bind_vertex_attributes_inline(NV2AState *d);
void pgraph_vk_update_vertex_ram_buffer(PGRAPHState *pg, hwaddr offset, void *data,
                                    VkDeviceSize size);
void pgraph_vk_ensure_vertex_ram_buffer(PGRAPHState *pg);
VkDeviceSize pgraph_vk_update_vertex_inline_buffer(PGRAPHState *pg, void **data,
                                                   VkDeviceSize *sizes,
                                                   size_t count);

// surface.c
bool pgraph_vk_is_image_format_supported(VkPhysicalDevice device,
                                         VkFormat format,
                                         VkImageUsageFlags usage);
void pgraph_vk_init_surfaces(PGRAPHState *pg);
void pgraph_vk_finalize_surfaces(PGRAPHState *pg);
void pgraph_vk_surface_flush(NV2AState *d);
void pgraph_vk_process_pending_downloads(NV2AState *d);
void pgraph_vk_surface_download_if_dirty(NV2AState *d, SurfaceBinding *surface);
SurfaceBinding *pgraph_vk_surface_get_within(NV2AState *d, hwaddr addr);
void pgraph_vk_wait_for_surface_download(SurfaceBinding *e);
void pgraph_vk_download_dirty_surfaces(NV2AState *d);
unsigned int pgraph_vk_mark_surfaces_in_range_for_upload(NV2AState *d,
                                                         hwaddr start,
                                                         hwaddr size);
void pgraph_vk_download_surfaces_in_range_if_dirty(PGRAPHState *pg, hwaddr start, hwaddr size);
void pgraph_vk_upload_surface_data(NV2AState *d, SurfaceBinding *surface,
                                   bool force);
void pgraph_vk_surface_update(NV2AState *d, bool upload, bool color_write,
                              bool zeta_write);
SurfaceBinding *pgraph_vk_surface_get(NV2AState *d, hwaddr addr);
void pgraph_vk_set_surface_dirty(PGRAPHState *pg, bool color, bool zeta);
void pgraph_vk_set_surface_scale_factor(NV2AState *d, unsigned int scale);
unsigned int pgraph_vk_get_surface_scale_factor(NV2AState *d);
void pgraph_vk_reload_surface_scale_factor(PGRAPHState *pg);

// surface-compute.c
void pgraph_vk_init_compute(PGRAPHState *pg);
bool pgraph_vk_compute_needs_finish(PGRAPHVkState *r);
void pgraph_vk_compute_finish_complete(PGRAPHVkState *r);
void pgraph_vk_finalize_compute(PGRAPHState *pg);
void pgraph_vk_pack_depth_stencil(PGRAPHState *pg, SurfaceBinding *surface,
                                  VkCommandBuffer cmd, VkBuffer src,
                                  VkBuffer dst, bool downscale);
void pgraph_vk_unpack_depth_stencil(PGRAPHState *pg, SurfaceBinding *surface,
                                    VkCommandBuffer cmd, VkBuffer src,
                                    VkBuffer dst);

// display.c
void pgraph_vk_init_display(PGRAPHState *pg);
void pgraph_vk_finalize_display(PGRAPHState *pg);
bool pgraph_vk_render_display(PGRAPHState *pg);

bool pgraph_vk_has_framebuffer_surface(NV2AState *d);

/**
 * Fills @p frame with the current display image for a presentation sink.
 * Returns false when no display image exists yet.
 */
bool pgraph_vk_get_display_frame(PGRAPHState *pg, XGridFrameSurface *frame);

/**
 * Two-phase VGA/2D upload. begin() either reports a cached display frame
 * (staging == NULL) or reserves a display slot and returns its persistent
 * mapped staging buffer so the caller can run conversion outside the pgraph
 * lock; end() records and submits the copy, then fills @p frame.
 */
bool pgraph_vk_present_vga_begin(NV2AState *d, uint32_t width, uint32_t height,
                                 bool source_changed, uint8_t **staging,
                                 size_t *staging_size);
bool pgraph_vk_present_vga_end(NV2AState *d, XGridFrameSurface *frame);

/**
 * Copies the current display image into a freshly allocated RGBA8 buffer.
 * The caller owns the buffer with g_free(). Returns NULL on failure.
 */
uint8_t *pgraph_vk_read_display_pixels(PGRAPHState *pg, uint32_t *width,
                                       uint32_t *height);

// texture.c
void pgraph_vk_init_textures(PGRAPHState *pg);
void pgraph_vk_finalize_textures(PGRAPHState *pg);
void pgraph_vk_bind_textures(NV2AState *d);
void pgraph_vk_mark_textures_possibly_dirty(NV2AState *d, hwaddr addr,
                                            hwaddr size);
void pgraph_vk_trim_texture_cache(PGRAPHState *pg);

// shaders.c
void pgraph_vk_init_shaders(PGRAPHState *pg);
void pgraph_vk_finalize_shaders(PGRAPHState *pg);
void pgraph_vk_build_interpreter_shaders(PGRAPHVkState *r);
void pgraph_vk_update_descriptor_sets(PGRAPHState *pg);
void pgraph_vk_bind_shaders(PGRAPHState *pg);
void pgraph_vk_post_load(NV2AState *d);
VkShaderModule pgraph_vk_prewarm_shader_module(PGRAPHVkState *r,
                                               const ShaderState *state,
                                               VkShaderStageFlagBits stage,
                                               bool need_geometry_shader,
                                               bool background);

// reports.c
void pgraph_vk_init_reports(PGRAPHState *pg);
void pgraph_vk_finalize_reports(PGRAPHState *pg);
void pgraph_vk_clear_report_value(NV2AState *d);
void pgraph_vk_get_report(NV2AState *d, uint32_t parameter);
bool pgraph_vk_process_pending_reports(NV2AState *d);
void pgraph_vk_process_pending_reports_internal(NV2AState *d);

typedef enum FinishReason {
    VK_FINISH_REASON_VERTEX_BUFFER_DIRTY,
    VK_FINISH_REASON_SURFACE_CREATE,
    VK_FINISH_REASON_SURFACE_DOWN,
    VK_FINISH_REASON_NEED_BUFFER_SPACE,
    VK_FINISH_REASON_FRAMEBUFFER_DIRTY,
    VK_FINISH_REASON_PRESENTING,
    VK_FINISH_REASON_FLIP_STALL,
    VK_FINISH_REASON_FLUSH,
    VK_FINISH_REASON_STALLED,
} FinishReason;

static inline bool pgraph_vk_finish_defers_host_wait(FinishReason finish_reason)
{
    return finish_reason == VK_FINISH_REASON_PRESENTING ||
           finish_reason == VK_FINISH_REASON_FLIP_STALL ||
           finish_reason == VK_FINISH_REASON_STALLED;
}

// draw.c
void pgraph_vk_init_pipelines(PGRAPHState *pg);
void pgraph_vk_finalize_pipelines(PGRAPHState *pg);
void pgraph_vk_clear_surface(NV2AState *d, uint32_t parameter);
void pgraph_vk_draw_begin(NV2AState *d);
void pgraph_vk_draw_end(NV2AState *d);
void pgraph_vk_finish(PGRAPHState *pg, FinishReason why);
/* Waits for a deferred PRESENTING/FLIP_STALL submit and finishes cleanup. */
void pgraph_vk_wait_command_buffer(PGRAPHState *pg);
void pgraph_vk_flush_draw(NV2AState *d);
void pgraph_vk_begin_command_buffer(PGRAPHState *pg);
void pgraph_vk_ensure_command_buffer(PGRAPHState *pg);
void pgraph_vk_ensure_not_in_render_pass(PGRAPHState *pg);
void pgraph_vk_framebuffer_cache_remove_view(PGRAPHVkState *r,
                                             VkImageView view);

VkCommandBuffer pgraph_vk_begin_nondraw_commands(PGRAPHState *pg);
void pgraph_vk_end_nondraw_commands(PGRAPHState *pg, VkCommandBuffer cmd);

// blit.c
void pgraph_vk_image_blit(NV2AState *d);

// gpuprops.c
void pgraph_vk_determine_gpu_properties(NV2AState *d);
GPUProperties *pgraph_vk_get_gpu_properties(void);

#endif
