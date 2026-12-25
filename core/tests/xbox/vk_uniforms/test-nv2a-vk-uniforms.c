/*
 * Unit tests for Xbox NV2A Vulkan uniform caching, dynamic UBO descriptor
 * updates and descriptor pool growth.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "renderer.h"
#include "hw/xbox/nv2a/pgraph/glsl/interp.h"

NV2AStats g_nv2a_stats;
int nv2a_vk_dgroup_indent;

DEF_UNIFORM_INFO_ARR(VshUniform, VSH_UNIFORM_DECL_X)
DEF_UNIFORM_INFO_ARR(PshUniform, PSH_UNIFORM_DECL_X)

const BasicColorFormatInfo kelvin_color_format_info_map[66] = {
    [NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8R8G8B8] = { 4, false },
    [NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8R8G8B8] = { 4, true },
};

static unsigned int vsh_set_calls;
static unsigned int psh_set_calls;

static struct {
    unsigned int get_spv_keyed_calls;
    VkShaderStageFlagBits last_spv_stage;
    uint64_t last_spv_hash;
    bool last_spv_background;
    unsigned int create_module_keyed_calls;
    VkShaderStageFlagBits last_module_stage;
    uint64_t last_module_hash;
    bool last_module_background;
    char *last_module_glsl;
} fake_spv;

static ShaderModuleInfo fake_module_info;

static void test_set_clip_range(PGRAPHState *pg, float clip[4])
{
    uint32_t zmin = pgraph_reg_r(pg, NV_PGRAPH_ZCLIPMIN);
    uint32_t zmax = pgraph_reg_r(pg, NV_PGRAPH_ZCLIPMAX);

    clip[0] = (float)pg->surface_shape.zeta_format;
    clip[1] = (float)pg->surface_shape.z_format;
    memcpy(&clip[2], &zmin, sizeof(float));
    memcpy(&clip[3], &zmax, sizeof(float));
}

void pgraph_glsl_set_clip_range_uniform_value(PGRAPHState *pg,
                                              float clipRange[4])
{
    test_set_clip_range(pg, clipRange);
}

void pgraph_glsl_set_vsh_uniform_values(PGRAPHState *pg, const VshState *state,
                                        const VshUniformLocs locs,
                                        VshUniformValues *values)
{
    vsh_set_calls++;

    if (locs[VshUniform_c] != -1) {
        memcpy(values->c, pg->vsh_constants, sizeof(values->c));
    }
    if (locs[VshUniform_clipRange] != -1) {
        test_set_clip_range(pg, values->clipRange[0]);
    }
    if (locs[VshUniform_fogParam] != -1) {
        uint32_t param_0 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM0);
        uint32_t param_1 = pgraph_reg_r(pg, NV_PGRAPH_FOGPARAM1);
        float fog[2];
        memcpy(&fog[0], &param_0, sizeof(float));
        memcpy(&fog[1], &param_1, sizeof(float));
        memcpy(values->fogParam[0], fog, sizeof(fog));
    }
    if (locs[VshUniform_pointParams] != -1) {
        memcpy(values->pointParams, pg->point_params,
               sizeof(values->pointParams));
    }
    if (locs[VshUniform_inlineValue] != -1) {
        int idx = 0;
        for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
            if (!(state->uniform_attrs & (1u << i))) {
                continue;
            }
            memcpy(values->inlineValue[idx],
                   pg->vertex_attributes[i].inline_value, 4 * sizeof(float));
            idx++;
        }
    }
    if (locs[VshUniform_surfaceSize] != -1) {
        unsigned int aa_width = 1, aa_height = 1;
        pgraph_apply_anti_aliasing_factor(pg, &aa_width, &aa_height);
        values->surfaceSize[0][0] =
            (float)pg->surface_binding_dim.width / aa_width;
        values->surfaceSize[0][1] =
            (float)pg->surface_binding_dim.height / aa_height;
    }
    if (locs[VshUniform_vshCarryFog] != -1) {
        memcpy(values->vshCarryFog, pg->vsh_carry_fog,
               sizeof(values->vshCarryFog));
    }
    if (locs[VshUniform_ltctxa] != -1) {
        memcpy(values->ltctxa, pg->ltctxa, sizeof(values->ltctxa));
    }
    if (locs[VshUniform_ltctxb] != -1) {
        memcpy(values->ltctxb, pg->ltctxb, sizeof(values->ltctxb));
    }
    if (locs[VshUniform_ltc1] != -1) {
        memcpy(values->ltc1, pg->ltc1, sizeof(values->ltc1));
    }
    if (locs[VshUniform_lightInfiniteHalfVector] != -1) {
        memcpy(values->lightInfiniteHalfVector, pg->light_infinite_half_vector,
               sizeof(values->lightInfiniteHalfVector));
    }
    if (locs[VshUniform_lightInfiniteDirection] != -1) {
        memcpy(values->lightInfiniteDirection, pg->light_infinite_direction,
               sizeof(values->lightInfiniteDirection));
    }
    if (locs[VshUniform_lightLocalPosition] != -1) {
        memcpy(values->lightLocalPosition, pg->light_local_position,
               sizeof(values->lightLocalPosition));
    }
    if (locs[VshUniform_lightLocalAttenuation] != -1) {
        memcpy(values->lightLocalAttenuation, pg->light_local_attenuation,
               sizeof(values->lightLocalAttenuation));
    }
    if (locs[VshUniform_specularParams] != -1) {
        memcpy(values->specularParams[0], pg->specular_params,
               sizeof(values->specularParams[0]));
    }
    if (locs[VshUniform_specularParamsBack] != -1) {
        memcpy(values->specularParamsBack[0], pg->specular_params_back,
               sizeof(values->specularParamsBack[0]));
    }
}

void pgraph_glsl_set_psh_uniform_values(PGRAPHState *pg,
                                        const PshUniformLocs locs,
                                        PshUniformValues *values)
{
    psh_set_calls++;

    if (locs[PshUniform_consts] != -1) {
        for (int i = 0; i < 9; i++) {
            uint32_t constant[2];
            if (i == 8) {
                constant[0] = pgraph_reg_r(pg, NV_PGRAPH_SPECFOGFACTOR0);
                constant[1] = pgraph_reg_r(pg, NV_PGRAPH_SPECFOGFACTOR1);
            } else {
                constant[0] =
                    pgraph_reg_r(pg, NV_PGRAPH_COMBINEFACTOR0 + i * 4);
                constant[1] =
                    pgraph_reg_r(pg, NV_PGRAPH_COMBINEFACTOR1 + i * 4);
            }
            for (int j = 0; j < 2; j++) {
                pgraph_argb_pack32_to_rgba_float(constant[j],
                                                 values->consts[i * 2 + j]);
            }
        }
    }
    if (locs[PshUniform_alphaRef] != -1) {
        values->alphaRef[0] = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0) &
                              NV_PGRAPH_CONTROL_0_ALPHAREF;
    }
    if (locs[PshUniform_borderColor] != -1) {
        for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
            uint32_t tex_fmt = pgraph_reg_r(pg, NV_PGRAPH_TEXFMT0 + i * 4);
            unsigned int color_format =
                GET_MASK(tex_fmt, NV_PGRAPH_TEXFMT0_COLOR);
            uint32_t border_color =
                pgraph_reg_r(pg, NV_PGRAPH_BORDERCOLOR0 + i * 4);
            pgraph_texture_border_color_to_rgba_float(
                color_format, border_color, values->borderColor[i]);
        }
    }
    if (locs[PshUniform_colorKey] != -1) {
        for (int i = 0; i < 4; i++) {
            values->colorKey[i] =
                pgraph_reg_r(pg, NV_PGRAPH_COLORKEYCOLOR0 + i * 4);
        }
    }
    if (locs[PshUniform_colorKeyMask] != -1) {
        for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
            values->colorKeyMask[i] =
                pgraph_reg_r(pg, NV_PGRAPH_TEXFMT0 + i * 4);
        }
    }
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        if (i > 0 && locs[PshUniform_bumpMat] != -1) {
            uint32_t m[4];
            m[0] = pgraph_reg_r(pg, NV_PGRAPH_BUMPMAT00 + 4 * (i - 1));
            m[1] = pgraph_reg_r(pg, NV_PGRAPH_BUMPMAT01 + 4 * (i - 1));
            m[2] = pgraph_reg_r(pg, NV_PGRAPH_BUMPMAT10 + 4 * (i - 1));
            m[3] = pgraph_reg_r(pg, NV_PGRAPH_BUMPMAT11 + 4 * (i - 1));
            for (int j = 0; j < 4; j++) {
                memcpy(&values->bumpMat[i][j], &m[j], sizeof(float));
            }
        }
        if (i > 0 && locs[PshUniform_bumpScale] != -1) {
            uint32_t v = pgraph_reg_r(pg, NV_PGRAPH_BUMPSCALE1 + (i - 1) * 4);
            memcpy(&values->bumpScale[i], &v, sizeof(float));
        }
        if (i > 0 && locs[PshUniform_bumpOffset] != -1) {
            uint32_t v = pgraph_reg_r(pg, NV_PGRAPH_BUMPOFFSET1 + (i - 1) * 4);
            memcpy(&values->bumpOffset[i], &v, sizeof(float));
        }
        if (locs[PshUniform_texScale] != -1) {
            values->texScale[0] = 1.0f;
        }
    }
    if (locs[PshUniform_fogColor] != -1) {
        uint32_t fog_color = pgraph_reg_r(pg, NV_PGRAPH_FOGCOLOR);
        values->fogColor[0][0] =
            GET_MASK(fog_color, NV_PGRAPH_FOGCOLOR_RED) / 255.0f;
        values->fogColor[0][1] =
            GET_MASK(fog_color, NV_PGRAPH_FOGCOLOR_GREEN) / 255.0f;
        values->fogColor[0][2] =
            GET_MASK(fog_color, NV_PGRAPH_FOGCOLOR_BLUE) / 255.0f;
        values->fogColor[0][3] =
            GET_MASK(fog_color, NV_PGRAPH_FOGCOLOR_ALPHA) / 255.0f;
    }
    if (locs[PshUniform_clipRange] != -1) {
        test_set_clip_range(pg, values->clipRange[0]);
    }
    if (locs[PshUniform_depthOffset] != -1) {
        float value;
        uint32_t raw = pgraph_reg_r(pg, NV_PGRAPH_ZOFFSETBIAS);
        memcpy(&value, &raw, sizeof(float));
        values->depthOffset[0] = value;
    }
    if (locs[PshUniform_depthFactor] != -1) {
        float value;
        uint32_t raw = pgraph_reg_r(pg, NV_PGRAPH_ZOFFSETFACTOR);
        memcpy(&value, &raw, sizeof(float));
        values->depthFactor[0] = value;
    }
    if (locs[PshUniform_surfaceScale] != -1) {
        unsigned int wscale = 1, hscale = 1;
        pgraph_apply_anti_aliasing_factor(pg, &wscale, &hscale);
        pgraph_apply_scaling_factor(pg, &wscale, &hscale);
        values->surfaceScale[0][0] = wscale;
        values->surfaceScale[0][1] = hscale;
    }
    if (locs[PshUniform_clipRegion] != -1) {
        for (int i = 0; i < 8; i++) {
            uint32_t x = pgraph_reg_r(pg, NV_PGRAPH_WINDOWCLIPX0 + i * 4);
            uint32_t y = pgraph_reg_r(pg, NV_PGRAPH_WINDOWCLIPY0 + i * 4);
            values->clipRegion[i][0] = x;
            values->clipRegion[i][1] = y;
            values->clipRegion[i][2] =
                x + pg->surface_shape.anti_aliasing + pg->surface_scale_factor;
            values->clipRegion[i][3] = y;
        }
    }
}

static MString *fake_gen_vsh(const VshState *state, GenVshGlslOptions glsl_opts)
{
    (void)state;
    (void)glsl_opts;
    return mstring_from_str("#version 450\nvoid main() {}\n");
}

static MString *fake_gen_geom(const GeomState *state,
                              GenGeomGlslOptions glsl_opts)
{
    (void)state;
    (void)glsl_opts;
    return mstring_from_str("#version 450\nvoid main() {}\n");
}

static MString *fake_gen_psh(const PshState *state, GenPshGlslOptions glsl_opts)
{
    (void)state;
    (void)glsl_opts;
    return mstring_from_str("#version 450\nvoid main() {}\n");
}

static MString *fake_gen_interp_vsh(const GenInterpGlslOptions *opts)
{
    (void)opts;
    return mstring_from_str("#version 450\nvoid main() {}\n");
}

static MString *fake_gen_interp_psh(const GenInterpGlslOptions *opts)
{
    (void)opts;
    return mstring_from_str("#version 450\nvoid main() {}\n");
}

MString *pgraph_glsl_gen_vsh(const VshState *state, GenVshGlslOptions glsl_opts)
{
    return fake_gen_vsh(state, glsl_opts);
}

MString *pgraph_glsl_gen_geom(const GeomState *state,
                              GenGeomGlslOptions glsl_opts)
{
    return fake_gen_geom(state, glsl_opts);
}

MString *pgraph_glsl_gen_psh(const PshState *state, GenPshGlslOptions glsl_opts)
{
    return fake_gen_psh(state, glsl_opts);
}

MString *pgraph_glsl_gen_interp_vsh(const GenInterpGlslOptions *opts)
{
    return fake_gen_interp_vsh(opts);
}

MString *pgraph_glsl_gen_interp_psh(const GenInterpGlslOptions *opts)
{
    return fake_gen_interp_psh(opts);
}

bool pgraph_glsl_need_geom(const GeomState *state)
{
    (void)state;
    return false;
}

bool pgraph_glsl_interp_can_use(const ShaderState *state)
{
    (void)state;
    return false;
}

bool pgraph_glsl_interp_build_config(const ShaderState *state,
                                     bool use_push_constants, uint32_t *config,
                                     size_t config_words)
{
    (void)state;
    (void)use_push_constants;
    (void)config;
    (void)config_words;
    return false;
}

void pgraph_glsl_set_geom_state(PGRAPHState *pg, GeomState *geom)
{
    (void)pg;
    (void)geom;
}

void pgraph_glsl_set_vsh_state(PGRAPHState *pg, VshState *state)
{
    (void)pg;
    (void)state;
}

void pgraph_glsl_set_psh_state(PGRAPHState *pg, PshState *state)
{
    (void)pg;
    (void)state;
}

void xgrid_event_emit_code(uint32_t type, uint32_t level, uint32_t code,
                           const char *subsystem, int32_t value,
                           const char *message)
{
    (void)type;
    (void)level;
    (void)code;
    (void)subsystem;
    (void)value;
    (void)message;
}

void pgraph_vk_init_glsl_compiler(void)
{
}

void pgraph_vk_finalize_glsl_compiler(void)
{
}

GByteArray *pgraph_vk_compile_glsl_to_spv(PGRAPHVkState *r,
                                          glslang_stage_t stage,
                                          const char *glsl_source)
{
    (void)r;
    (void)stage;
    (void)glsl_source;
    return NULL;
}

GByteArray *pgraph_vk_get_spv_keyed(PGRAPHVkState *r,
                                    VkShaderStageFlagBits stage,
                                    const char *glsl, uint64_t source_hash,
                                    bool background)
{
    (void)r;
    (void)glsl;
    fake_spv.get_spv_keyed_calls++;
    fake_spv.last_spv_stage = stage;
    fake_spv.last_spv_hash = source_hash;
    fake_spv.last_spv_background = background;
    return NULL;
}

GByteArray *pgraph_vk_get_spv(PGRAPHVkState *r, VkShaderStageFlagBits stage,
                              const char *glsl)
{
    (void)r;
    (void)stage;
    (void)glsl;
    return NULL;
}

VkShaderModule pgraph_vk_create_shader_module_from_spv(PGRAPHVkState *r,
                                                       GByteArray *spv)
{
    (void)r;
    (void)spv;
    return VK_NULL_HANDLE;
}

ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl_keyed(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl,
    uint64_t source_hash, bool background)
{
    (void)r;
    fake_spv.create_module_keyed_calls++;
    fake_spv.last_module_stage = stage;
    fake_spv.last_module_hash = source_hash;
    fake_spv.last_module_background = background;
    g_free(fake_spv.last_module_glsl);
    fake_spv.last_module_glsl = g_strdup(glsl);
    return &fake_module_info;
}

ShaderModuleInfo *pgraph_vk_create_shader_module_from_glsl(
    PGRAPHVkState *r, VkShaderStageFlagBits stage, const char *glsl)
{
    (void)r;
    (void)stage;
    (void)glsl;
    return &fake_module_info;
}

void pgraph_vk_ref_shader_module(ShaderModuleInfo *info)
{
    (void)info;
}

void pgraph_vk_unref_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info)
{
    (void)r;
    (void)info;
}

void pgraph_vk_destroy_shader_module(PGRAPHVkState *r, ShaderModuleInfo *info)
{
    (void)r;
    (void)info;
}

void pgraph_vk_cache_writer_start(void)
{
}

void pgraph_vk_cache_writer_stop(void)
{
}

typedef struct FakeDescriptorState {
    unsigned int create_layout_calls;
    unsigned int destroy_layout_calls;
    unsigned int create_pool_calls;
    unsigned int destroy_pool_calls;
    unsigned int allocate_sets_calls;
    unsigned int update_sets_calls;
    unsigned int finish_calls;
    FinishReason last_finish_reason;

    VkDescriptorSetLayoutBinding last_bindings[16];
    unsigned int last_binding_count;

    VkDescriptorPoolSize last_pool_sizes[4];
    unsigned int last_pool_size_count;
    uint32_t last_pool_max_sets;

    uint32_t last_allocate_count;
    VkDescriptorPool last_allocate_pool;

    unsigned int last_write_count;
    VkWriteDescriptorSet last_writes[8];
    VkDescriptorBufferInfo last_buffers[8];
    VkDescriptorImageInfo last_images[8];

    unsigned int allocated_sets;
} FakeDescriptorState;

static FakeDescriptorState fake;

static VkResult fake_vkCreateDescriptorSetLayout(
    VkDevice device, const VkDescriptorSetLayoutCreateInfo *create_info,
    const VkAllocationCallbacks *allocator, VkDescriptorSetLayout *set_layout)
{
    (void)device;
    (void)allocator;
    g_assert_nonnull(create_info);
    g_assert_nonnull(set_layout);
    fake.create_layout_calls++;
    fake.last_binding_count = create_info->bindingCount;
    g_assert_cmpuint(create_info->bindingCount, <=,
                     G_N_ELEMENTS(fake.last_bindings));
    memcpy(fake.last_bindings, create_info->pBindings,
           create_info->bindingCount * sizeof(VkDescriptorSetLayoutBinding));
    *set_layout =
        (VkDescriptorSetLayout)(uintptr_t)(0x3000 + fake.create_layout_calls);
    return VK_SUCCESS;
}

static void
fake_vkDestroyDescriptorSetLayout(VkDevice device,
                                  VkDescriptorSetLayout descriptor_set_layout,
                                  const VkAllocationCallbacks *allocator)
{
    (void)device;
    (void)allocator;
    g_assert_nonnull(descriptor_set_layout);
    fake.destroy_layout_calls++;
}

static VkResult fake_vkCreateDescriptorPool(
    VkDevice device, const VkDescriptorPoolCreateInfo *create_info,
    const VkAllocationCallbacks *allocator, VkDescriptorPool *descriptor_pool)
{
    (void)device;
    (void)allocator;
    g_assert_nonnull(create_info);
    g_assert_nonnull(descriptor_pool);
    fake.create_pool_calls++;
    fake.last_pool_size_count = create_info->poolSizeCount;
    g_assert_cmpuint(create_info->poolSizeCount, <=,
                     G_N_ELEMENTS(fake.last_pool_sizes));
    memcpy(fake.last_pool_sizes, create_info->pPoolSizes,
           create_info->poolSizeCount * sizeof(VkDescriptorPoolSize));
    fake.last_pool_max_sets = create_info->maxSets;
    g_assert_cmpuint(create_info->flags, ==, 0);
    *descriptor_pool =
        (VkDescriptorPool)(uintptr_t)(0x1000 + fake.create_pool_calls);
    return VK_SUCCESS;
}

static void fake_vkDestroyDescriptorPool(VkDevice device,
                                         VkDescriptorPool descriptor_pool,
                                         const VkAllocationCallbacks *allocator)
{
    (void)device;
    (void)allocator;
    g_assert_nonnull(descriptor_pool);
    fake.destroy_pool_calls++;
}

static VkResult
fake_vkAllocateDescriptorSets(VkDevice device,
                              const VkDescriptorSetAllocateInfo *allocate_info,
                              VkDescriptorSet *descriptor_sets)
{
    (void)device;
    g_assert_nonnull(allocate_info);
    g_assert_nonnull(descriptor_sets);
    fake.allocate_sets_calls++;
    fake.last_allocate_count = allocate_info->descriptorSetCount;
    fake.last_allocate_pool = allocate_info->descriptorPool;
    for (uint32_t i = 0; i < allocate_info->descriptorSetCount; i++) {
        g_assert_cmphex((uintptr_t)allocate_info->pSetLayouts[i], !=, 0);
        descriptor_sets[i] =
            (VkDescriptorSet)(uintptr_t)(0x2000 + fake.allocated_sets + i);
    }
    fake.allocated_sets += allocate_info->descriptorSetCount;
    return VK_SUCCESS;
}

static void
fake_vkUpdateDescriptorSets(VkDevice device, uint32_t descriptor_write_count,
                            const VkWriteDescriptorSet *descriptor_writes,
                            uint32_t descriptor_copy_count,
                            const VkCopyDescriptorSet *descriptor_copies)
{
    (void)device;
    (void)descriptor_copies;
    g_assert_cmpuint(descriptor_copy_count, ==, 0);
    fake.update_sets_calls++;
    fake.last_write_count = descriptor_write_count;
    g_assert_cmpuint(descriptor_write_count, <=,
                     G_N_ELEMENTS(fake.last_writes));
    for (uint32_t i = 0; i < descriptor_write_count; i++) {
        fake.last_writes[i] = descriptor_writes[i];
        g_assert_cmpuint(descriptor_writes[i].descriptorCount, ==, 1);
        if (descriptor_writes[i].pBufferInfo) {
            fake.last_buffers[i] = descriptor_writes[i].pBufferInfo[0];
            fake.last_writes[i].pBufferInfo = &fake.last_buffers[i];
        }
        if (descriptor_writes[i].pImageInfo) {
            fake.last_images[i] = descriptor_writes[i].pImageInfo[0];
            fake.last_writes[i].pImageInfo = &fake.last_images[i];
        }
    }
}

static VkResult fake_vkCreateShaderModule(
    VkDevice device, const VkShaderModuleCreateInfo *create_info,
    const VkAllocationCallbacks *allocator, VkShaderModule *shader_module)
{
    (void)device;
    (void)create_info;
    (void)allocator;
    *shader_module = (VkShaderModule)(uintptr_t)0x4000;
    return VK_SUCCESS;
}

void pgraph_vk_ensure_buffer_capacity(PGRAPHState *pg, int index,
                                      VkDeviceSize required)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *b = &r->storage_buffers[index];

    if (required > b->buffer_size) {
        b->mapped = g_realloc(b->mapped, required);
        memset(b->mapped + b->buffer_size, 0, required - b->buffer_size);
        b->buffer_size = required;
    }
}

VkDeviceSize pgraph_vk_append_to_buffer(PGRAPHState *pg, int index, void **data,
                                        VkDeviceSize *sizes, size_t count,
                                        VkDeviceAddress alignment)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *b = &r->storage_buffers[index];
    VkDeviceSize total_size = 0;

    for (size_t i = 0; i < count; i++) {
        total_size += sizes[i];
    }
    VkDeviceSize start = ROUND_UP(b->buffer_offset, alignment);
    g_assert_cmpuint(start + total_size, <=, b->buffer_size);
    VkDeviceSize offset = start;
    for (size_t i = 0; i < count; i++) {
        memcpy(b->mapped + offset, data[i], sizes[i]);
        offset += sizes[i];
    }
    b->buffer_offset = offset;
    return start;
}

void pgraph_clear_dirty_reg_map(PGRAPHState *pg)
{
    memset(pg->regs_dirty, 0, sizeof(pg->regs_dirty));
}

void pgraph_vk_finish(PGRAPHState *pg, FinishReason why)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    fake.finish_calls++;
    fake.last_finish_reason = why;
    r->in_command_buffer = false;
    r->command_buffer_fence_pending = false;
    r->descriptor_set_index = 0;
    r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset = 0;
}

#include "hw/xbox/nv2a/pgraph/glsl/shaders.c"
#include "hw/xbox/nv2a/pgraph/vk/shaders.c"

typedef struct TestState {
    NV2AState d;
    PGRAPHVkState r;
    ShaderBinding binding;
    TextureBinding textures[NV2A_MAX_TEXTURES];
} TestState;

static void layout_add_all(ShaderUniformLayout *layout, const UniformInfo *info,
                           size_t count)
{
    layout->num_uniforms = count;
    layout->uniforms = g_new0(ShaderUniform, count);
    size_t offset = 0;
    for (size_t i = 0; i < count; i++) {
        offset = ROUND_UP(offset, 16);
        size_t element_size = info[i].size;
        layout->uniforms[i] = (ShaderUniform){
            .name = strdup(info[i].name),
            .dim_v = element_size / sizeof(float),
            .dim_a = info[i].count,
            .align = 16,
            .stride = element_size,
            .offset = offset,
        };
        offset += element_size * info[i].count;
    }
    layout->total_size = offset;
    layout->allocation = g_malloc0(offset);
}

static void layout_free(ShaderUniformLayout *layout)
{
    for (size_t i = 0; i < layout->num_uniforms; i++) {
        free((void *)layout->uniforms[i].name);
    }
    g_free(layout->uniforms);
    g_free(layout->allocation);
    memset(layout, 0, sizeof(*layout));
}

static TestState *test_state_new(void)
{
    TestState *ts = g_new0(TestState, 1);
    memset(ts, 0, sizeof(*ts));
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;

    pg->vk_renderer_state = r;
    r->device = (VkDevice)(uintptr_t)0x1;
    r->device_props.limits.minUniformBufferOffsetAlignment = 16;
    r->device_props.limits.minStorageBufferOffsetAlignment = 16;
    pg->surface_scale_factor = 1;
    pg->primitive_mode = PRIM_TYPE_TRIANGLES;
    pg->surface_shape.anti_aliasing =
        NV097_SET_SURFACE_FORMAT_ANTI_ALIASING_CENTER_1;
    pg->surface_shape.zeta_format = NV097_SET_SURFACE_FORMAT_ZETA_Z16;
    pg->surface_binding_dim.width = 640;
    pg->surface_binding_dim.height = 480;
    pg->vsh_carry_fog[3] = 1.0f;

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        ts->textures[i].key.scale = 1.0f;
        ts->textures[i].key.state.color_format =
            NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8R8G8B8;
        ts->textures[i].image_view = (VkImageView)(uintptr_t)(0x5000 + i);
        ts->textures[i].sampler = (VkSampler)(uintptr_t)(0x6000 + i);
        r->texture_bindings[i] = &ts->textures[i];
    }

    ts->binding.node.hash = 0xabc123;
    ts->binding.state.vsh.uniform_attrs = 1;
    for (int i = 0; i < VshUniform__COUNT; i++) {
        ts->binding.vsh.uniform_locs[i] = i + 1;
    }
    for (int i = 0; i < PshUniform__COUNT; i++) {
        ts->binding.psh.uniform_locs[i] = i + 1;
    }
    ts->binding.vsh.module_info = g_new0(ShaderModuleInfo, 1);
    ts->binding.psh.module_info = g_new0(ShaderModuleInfo, 1);
    layout_add_all(&ts->binding.vsh.module_info->uniforms, VshUniformInfo,
                   VshUniform__COUNT);
    layout_add_all(&ts->binding.psh.module_info->uniforms, PshUniformInfo,
                   PshUniform__COUNT);
    r->shader_binding = &ts->binding;
    return ts;
}

static void test_state_destroy(TestState *ts)
{
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;

    if (r->descriptor_sets) {
        destroy_descriptor_sets(pg);
    }
    if (r->descriptor_set_layout) {
        destroy_descriptor_set_layout(pg);
    }
    layout_free(&ts->binding.vsh.module_info->uniforms);
    layout_free(&ts->binding.psh.module_info->uniforms);
    g_free(ts->binding.vsh.module_info);
    g_free(ts->binding.psh.module_info);
    g_free(ts->binding.interp_config);
    for (int i = 0; i < G_N_ELEMENTS(r->storage_buffers); i++) {
        g_free(r->storage_buffers[i].mapped);
    }
    g_free(ts);
}

static void reset_fake(void)
{
    memset(&fake, 0, sizeof(fake));
}

static void reset_uniform_spies(void)
{
    vsh_set_calls = 0;
    psh_set_calls = 0;
}

static void test_uniform_cache_updates_only_changed_stages(void)
{
    TestState *ts = test_state_new();
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;

    reset_uniform_spies();

    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 1);
    g_assert_cmpuint(psh_set_calls, ==, 1);
    g_assert_true(r->uniform_stage_changed[0]);
    g_assert_true(r->uniform_stage_changed[1]);
    g_assert_true(r->uniform_cache_valid);
    g_assert_true(r->uniform_cache_binding == &ts->binding);

    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;
    reset_uniform_spies();
    pgraph_clear_dirty_reg_map(pg);

    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 0);
    g_assert_cmpuint(psh_set_calls, ==, 0);
    g_assert_false(r->uniform_stage_changed[0]);
    g_assert_false(r->uniform_stage_changed[1]);

    pg->vsh_carry_fog[2] = 0.75f;
    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 1);
    g_assert_cmpuint(psh_set_calls, ==, 0);
    g_assert_true(r->uniform_stage_changed[0]);
    g_assert_false(r->uniform_stage_changed[1]);

    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;
    reset_uniform_spies();
    pgraph_clear_dirty_reg_map(pg);
    pgraph_reg_w(pg, NV_PGRAPH_FOGCOLOR, 0x80402010);
    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 0);
    g_assert_cmpuint(psh_set_calls, ==, 1);
    g_assert_false(r->uniform_stage_changed[0]);
    g_assert_true(r->uniform_stage_changed[1]);
    g_assert_cmpfloat(r->psh_uniform_values.fogColor[0][0], >, 0.0f);

    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;
    reset_uniform_spies();
    pgraph_clear_dirty_reg_map(pg);
    pg->surface_scale_factor = 2;
    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 0);
    g_assert_cmpuint(psh_set_calls, ==, 1);
    g_assert_true(r->uniform_stage_changed[1]);
    g_assert_cmpint(r->psh_uniform_values.surfaceScale[0][0], ==, 2);

    r->uniform_stage_changed[0] = false;
    r->uniform_stage_changed[1] = false;
    reset_uniform_spies();
    pgraph_clear_dirty_reg_map(pg);
    pgraph_vk_post_load(&ts->d);
    g_assert_true(pg->program_data_dirty);
    g_assert_false(r->uniform_cache_valid);
    update_shader_uniforms(pg);
    g_assert_cmpuint(vsh_set_calls, ==, 1);
    g_assert_cmpuint(psh_set_calls, ==, 1);
    g_assert_true(r->uniform_stage_changed[0]);
    g_assert_true(r->uniform_stage_changed[1]);

    reset_uniform_spies();
    r->uniform_cache_valid = true;
    r->uniform_cache_binding = &ts->binding;
    r->uniform_cache_hash = ts->binding.node.hash;
    ShaderModuleInfo *vsh_module = ts->binding.vsh.module_info;
    ShaderModuleInfo *psh_module = ts->binding.psh.module_info;
    ts->binding.vsh.module_info = NULL;
    ts->binding.psh.module_info = NULL;
    qatomic_set(&g_nv2a_stats.shader_cache_evictions, 0);
    shader_cache_entry_post_evict(&r->shader_cache, &ts->binding.node);
    g_assert_false(r->uniform_cache_valid);
    g_assert_null(r->uniform_cache_binding);
    g_assert_cmpuint(qatomic_read(&g_nv2a_stats.shader_cache_evictions), ==, 1);
    ts->binding.vsh.module_info = vsh_module;
    ts->binding.psh.module_info = psh_module;

    test_state_destroy(ts);
}

static void test_uniform_dirty_masks_cover_sources(void)
{
    TestState *ts = test_state_new();
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;
    const uint32_t used_vsh = pgraph_glsl_vsh_uniform_used_mask(ts->binding.vsh.uniform_locs);
    const uint32_t used_psh = pgraph_glsl_psh_uniform_used_mask(ts->binding.psh.uniform_locs);
    float texture_scales[NV2A_MAX_TEXTURES];
    get_texture_scales(r, texture_scales);

    update_shader_uniforms(pg);
    pgraph_clear_dirty_reg_map(pg);

    g_assert_true(used_vsh & VSH_UNIFORM_DIRTY(VshUniform_c));
    g_assert_true(used_psh & PSH_UNIFORM_DIRTY(PshUniform_consts));

#define CLEAR_DIRTY()                   \
    do {                                \
        pgraph_clear_dirty_reg_map(pg); \
    } while (0)

    pg->vsh_constants[0][0] ^= 1;
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_c));
    pg->vsh_constants[0][0] ^= 1;

    pgraph_reg_w(pg, NV_PGRAPH_FOGPARAM0, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_fogParam));
    pgraph_reg_w(pg, NV_PGRAPH_FOGPARAM0, 0);

    pg->vertex_attributes[0].inline_value[1] = 0.5f;
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_inlineValue));
    pg->vertex_attributes[0].inline_value[1] = 0.0f;

    pg->surface_binding_dim.width = 1280;
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_surfaceSize));
    pg->surface_binding_dim.width = 640;

    pg->vsh_carry_fog[0] = 0.25f;
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_vshCarryFog));
    pg->vsh_carry_fog[0] = 0.0f;

    pg->light_infinite_direction[0][0] = 2.0f;
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_lightInfiniteDirection));
    pg->light_infinite_direction[0][0] = 0.0f;

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_ZCLIPMIN, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_vsh_uniform_dirty_mask(pg, &ts->binding.state.vsh, &r->vsh_uniform_values, used_vsh), ==,
                    VSH_UNIFORM_DIRTY(VshUniform_clipRange));
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_clipRange));
    pgraph_reg_w(pg, NV_PGRAPH_ZCLIPMIN, 0);

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_COMBINEFACTOR0 + 12, 0x11223344);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_consts));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_SPECFOGFACTOR1, 0x55667788);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_consts));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_CONTROL_0, 0x00000011);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_alphaRef) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_TEXFMT0, 0x00000011);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_borderColor) |
                        PSH_UNIFORM_DIRTY(PshUniform_colorKeyMask));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_BORDERCOLOR0, 0x12345678);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_borderColor));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_BUMPMAT00 + 4, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_bumpMat));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_BUMPOFFSET1 + 8, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_bumpOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_BUMPSCALE1 + 4, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_bumpScale));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_WINDOWCLIPX0 + 4, 0x12340012);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_clipRegion));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_WINDOWCLIPY0 + 8, 0x12340012);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_clipRegion));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_COLORKEYCOLOR0 + 12, 0x12345678);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_colorKey));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_ZOFFSETBIAS, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_ZOFFSETFACTOR, 0x3f800000);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_CONTROL_0, 0x00000022);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_alphaRef) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_SETUPRASTER, 0x00000001);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset));

    CLEAR_DIRTY();
    pgraph_reg_w(pg, NV_PGRAPH_FOGCOLOR, 0x80402010);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_fogColor));

    CLEAR_DIRTY();
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, true, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_clipRegion) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthFactor) |
                        PSH_UNIFORM_DIRTY(PshUniform_depthOffset) |
                        PSH_UNIFORM_DIRTY(PshUniform_surfaceScale));

    ts->textures[0].key.scale = 2.0f;
    get_texture_scales(r, texture_scales);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_texScale));
    r->psh_uniform_values.texScale[0] = 2.0f;
    ts->textures[0].key.state.color_format =
        NV097_SET_TEXTURE_FORMAT_COLOR_SZ_A8R8G8B8;
    get_texture_scales(r, texture_scales);
    g_assert_cmphex(pgraph_glsl_psh_uniform_dirty_mask(pg, false, &r->psh_uniform_values, used_psh, texture_scales), ==,
                    PSH_UNIFORM_DIRTY(PshUniform_texScale));
    ts->textures[0].key.state.color_format =
        NV097_SET_TEXTURE_FORMAT_COLOR_LU_IMAGE_A8R8G8B8;
    ts->textures[0].key.scale = 1.0f;
    r->psh_uniform_values.texScale[0] = 1.0f;

#undef CLEAR_DIRTY

    test_state_destroy(ts);
}

static TestState *setup_descriptor_test(void)
{
    TestState *ts = test_state_new();
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;

    ts->binding.interp_fallback = true;
    ts->binding.interp_config = g_new0(uint32_t, 2);
    ts->binding.interp_config_words = 2;

    r->storage_buffers[BUFFER_UNIFORM].buffer = (VkBuffer)(uintptr_t)0x7000;
    r->storage_buffers[BUFFER_UNIFORM].buffer_size = 64 * 1024;
    r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_size = 64 * 1024;
    r->storage_buffers[BUFFER_UNIFORM_STAGING].mapped =
        g_malloc0(r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_size);

    create_descriptor_set_layout(pg);
    create_descriptor_sets(pg);

    g_assert_cmpuint(fake.create_layout_calls, ==, 1);
    g_assert_cmpuint(fake.last_binding_count, ==, 2 + NV2A_MAX_TEXTURES + 1);
    const VkDescriptorSetLayoutBinding *bindings = fake.last_bindings;
    g_assert_cmpuint(bindings[0].binding, ==, VSH_UBO_BINDING);
    g_assert_cmpuint(bindings[0].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    g_assert_cmpuint(bindings[0].stageFlags, ==, VK_SHADER_STAGE_VERTEX_BIT);
    g_assert_cmpuint(bindings[1].binding, ==, PSH_UBO_BINDING);
    g_assert_cmpuint(bindings[1].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    g_assert_cmpuint(bindings[1].stageFlags, ==, VK_SHADER_STAGE_FRAGMENT_BIT);
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        g_assert_cmpuint(bindings[2 + i].binding, ==, PSH_TEX_BINDING + i);
        g_assert_cmpuint(bindings[2 + i].descriptorType, ==,
                         VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER);
        g_assert_cmpuint(bindings[2 + i].stageFlags, ==,
                         VK_SHADER_STAGE_FRAGMENT_BIT);
    }
    g_assert_cmpuint(bindings[2 + NV2A_MAX_TEXTURES].binding, ==,
                     INTERP_CFG_BINDING);
    g_assert_cmpuint(bindings[2 + NV2A_MAX_TEXTURES].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_STORAGE_BUFFER);
    g_assert_cmpuint(bindings[2 + NV2A_MAX_TEXTURES].stageFlags, ==,
                     VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT);

    g_assert_cmpuint(fake.create_pool_calls, ==, 1);
    g_assert_cmpuint(fake.last_pool_max_sets, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(fake.last_pool_size_count, ==, 3);
    g_assert_cmpuint(fake.last_pool_sizes[0].type, ==,
                     VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    g_assert_cmpuint(fake.last_pool_sizes[0].descriptorCount, ==,
                     2 * PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(fake.last_pool_sizes[1].type, ==,
                     VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER);
    g_assert_cmpuint(fake.last_pool_sizes[1].descriptorCount, ==,
                     NV2A_MAX_TEXTURES * PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(fake.last_pool_sizes[2].type, ==,
                     VK_DESCRIPTOR_TYPE_STORAGE_BUFFER);
    g_assert_cmpuint(fake.last_pool_sizes[2].descriptorCount, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(fake.allocate_sets_calls, ==, 1);
    g_assert_cmpuint(fake.last_allocate_count, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(r->descriptor_sets->len, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(r->descriptor_pools->len, ==, 1);
    return ts;
}

static void check_descriptor_writes(PGRAPHState *pg, VkDescriptorSet set)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    ShaderBinding *binding = r->shader_binding;
    ShaderUniformLayout *vsh = &binding->vsh.module_info->uniforms;
    ShaderUniformLayout *psh = &binding->psh.module_info->uniforms;

    g_assert_cmpuint(fake.last_write_count, ==, 2 + NV2A_MAX_TEXTURES + 1);
    g_assert_cmphex((uintptr_t)fake.last_writes[0].dstSet, ==, (uintptr_t)set);
    g_assert_cmpuint(fake.last_writes[0].dstBinding, ==, VSH_UBO_BINDING);
    g_assert_cmpuint(fake.last_writes[0].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    g_assert_cmpuint(fake.last_buffers[0].offset, ==, 0);
    g_assert_cmpuint(fake.last_buffers[0].range, ==, vsh->total_size);
    g_assert_cmphex((uintptr_t)fake.last_buffers[0].buffer, ==,
                    (uintptr_t)r->storage_buffers[BUFFER_UNIFORM].buffer);
    g_assert_cmpuint(fake.last_writes[1].dstBinding, ==, PSH_UBO_BINDING);
    g_assert_cmpuint(fake.last_writes[1].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC);
    g_assert_cmpuint(fake.last_buffers[1].offset, ==, 0);
    g_assert_cmpuint(fake.last_buffers[1].range, ==, psh->total_size);

    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        g_assert_cmpuint(fake.last_writes[2 + i].dstBinding, ==,
                         PSH_TEX_BINDING + i);
        g_assert_cmpuint(fake.last_writes[2 + i].descriptorType, ==,
                         VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER);
        g_assert_cmphex((uintptr_t)fake.last_images[2 + i].imageView, ==,
                        (uintptr_t)r->texture_bindings[i]->image_view);
        g_assert_cmphex((uintptr_t)fake.last_images[2 + i].sampler, ==,
                        (uintptr_t)r->texture_bindings[i]->sampler);
    }
    g_assert_cmpuint(fake.last_writes[6].dstBinding, ==, INTERP_CFG_BINDING);
    g_assert_cmpuint(fake.last_writes[6].descriptorType, ==,
                     VK_DESCRIPTOR_TYPE_STORAGE_BUFFER);
    g_assert_cmpuint(fake.last_buffers[6].offset, ==, r->interp_config_offset);
    g_assert_cmpuint(fake.last_buffers[6].range, ==, 8);
}

static void test_descriptor_dynamic_offsets_and_pool_growth(void)
{
    reset_fake();
    TestState *ts = setup_descriptor_test();
    PGRAPHState *pg = &ts->d.pgraph;
    PGRAPHVkState *r = &ts->r;
    VkDescriptorSet set0 =
        g_array_index(r->descriptor_sets, VkDescriptorSet, 0);

    r->descriptor_set_index = 0;
    r->shader_bindings_changed = true;
    r->texture_bindings_changed = true;
    r->uniform_stage_changed[0] = true;
    r->uniform_stage_changed[1] = true;
    pgraph_vk_update_descriptor_sets(pg);

    g_assert_cmpuint(r->descriptor_set_index, ==, 1);
    g_assert_cmpuint(fake.update_sets_calls, ==, 1);
    check_descriptor_writes(pg, set0);
    g_assert_cmpuint(r->uniform_buffer_offsets[0] % 16, ==, 0);
    g_assert_cmpuint(r->uniform_buffer_offsets[1] % 16, ==, 0);
    g_assert_cmpuint(r->interp_config_offset % 16, ==, 0);
    g_assert_cmpuint(r->uniform_buffer_offsets[1], >,
                     r->uniform_buffer_offsets[0]);
    g_assert_cmpuint(r->interp_config_offset, >, r->uniform_buffer_offsets[1]);
    g_assert_false(r->uniform_stage_changed[0]);
    g_assert_false(r->uniform_stage_changed[1]);

    VkDeviceSize offset0 = r->uniform_buffer_offsets[0];
    VkDeviceSize offset1 = r->uniform_buffer_offsets[1];
    VkDeviceSize config_offset = r->interp_config_offset;
    size_t staging_offset =
        r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset;

    r->shader_bindings_changed = false;
    r->texture_bindings_changed = false;
    r->uniform_stage_changed[0] = true;
    pgraph_vk_update_descriptor_sets(pg);

    g_assert_cmpuint(r->descriptor_set_index, ==, 1);
    g_assert_cmpuint(fake.update_sets_calls, ==, 1);
    g_assert_cmpuint(r->uniform_buffer_offsets[0], >, offset0);
    g_assert_cmpuint(r->uniform_buffer_offsets[1], ==, offset1);
    g_assert_cmpuint(r->interp_config_offset, ==, config_offset);
    g_assert_cmpuint(r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset,
                     >, staging_offset);
    g_assert_false(r->uniform_stage_changed[0]);

    staging_offset = r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset;
    offset0 = r->uniform_buffer_offsets[0];
    pgraph_vk_update_descriptor_sets(pg);
    g_assert_cmpuint(fake.update_sets_calls, ==, 1);
    g_assert_cmpuint(r->descriptor_set_index, ==, 1);
    g_assert_cmpuint(r->uniform_buffer_offsets[0], ==, offset0);
    g_assert_cmpuint(r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset,
                     ==, staging_offset);

    VkDescriptorSet set1 =
        g_array_index(r->descriptor_sets, VkDescriptorSet, 1);
    ts->textures[3].image_view = (VkImageView)(uintptr_t)0x9999;
    r->texture_bindings_changed = true;
    pgraph_vk_update_descriptor_sets(pg);
    g_assert_cmpuint(r->descriptor_set_index, ==, 2);
    g_assert_cmpuint(fake.update_sets_calls, ==, 2);
    check_descriptor_writes(pg, set1);
    g_assert_cmpuint(r->uniform_buffer_offsets[0], ==, offset0);

    VkDeviceSize saved_vsh = r->uniform_buffer_offsets[0];
    VkDeviceSize saved_psh = r->uniform_buffer_offsets[1];
    VkDeviceSize saved_config = r->interp_config_offset;
    VkDescriptorSet set2 =
        g_array_index(r->descriptor_sets, VkDescriptorSet, 2);
    r->texture_bindings_changed = false;
    r->shader_bindings_changed = true;
    r->uniform_stage_changed[0] = true;
    r->uniform_stage_changed[1] = true;
    pgraph_vk_update_descriptor_sets(pg);
    g_assert_cmpuint(r->descriptor_set_index, ==, 3);
    g_assert_cmpuint(fake.update_sets_calls, ==, 3);
    check_descriptor_writes(pg, set2);
    g_assert_cmpuint(r->uniform_buffer_offsets[0], >, saved_vsh);
    g_assert_cmpuint(r->uniform_buffer_offsets[1], >, saved_psh);
    g_assert_cmpuint(r->interp_config_offset, >, saved_config);

    r->shader_bindings_changed = false;
    r->descriptor_set_index = PGRAPH_VK_DESCRIPTOR_CHUNK_SETS;
    r->shader_bindings_changed = true;
    r->uniform_stage_changed[0] = true;
    r->uniform_stage_changed[1] = true;
    unsigned int update_calls = fake.update_sets_calls;
    pgraph_vk_update_descriptor_sets(pg);

    g_assert_cmpuint(fake.finish_calls, ==, 0);
    g_assert_cmpuint(fake.create_pool_calls, ==, 2);
    g_assert_cmpuint(fake.allocate_sets_calls, ==, 2);
    g_assert_cmpuint(fake.last_pool_max_sets, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(r->descriptor_pools->len, ==, 2);
    g_assert_cmpuint(r->descriptor_sets->len, ==,
                     2 * PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmpuint(r->descriptor_set_index, ==,
                     PGRAPH_VK_DESCRIPTOR_CHUNK_SETS + 1);
    g_assert_cmpuint(fake.update_sets_calls, ==, update_calls + 1);
    VkDescriptorSet grown_set = g_array_index(
        r->descriptor_sets, VkDescriptorSet, PGRAPH_VK_DESCRIPTOR_CHUNK_SETS);
    g_assert_cmphex((uintptr_t)grown_set, >=,
                    (uintptr_t)(0x2000 + PGRAPH_VK_DESCRIPTOR_CHUNK_SETS));
    check_descriptor_writes(pg, grown_set);

    r->shader_bindings_changed = false;
    r->in_command_buffer = true;
    r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset =
        r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_size - 1;
    r->uniform_stage_changed[0] = true;
    r->uniform_stage_changed[1] = true;
    pgraph_vk_update_descriptor_sets(pg);

    g_assert_cmpuint(fake.finish_calls, ==, 1);
    g_assert_cmpint(fake.last_finish_reason, ==,
                    VK_FINISH_REASON_NEED_BUFFER_SPACE);
    g_assert_cmpuint(r->descriptor_set_index, ==, 1);
    g_assert_false(r->uniform_stage_changed[0]);
    g_assert_false(r->uniform_stage_changed[1]);
    g_assert_cmpuint(r->uniform_buffer_offsets[0], ==, 0);
    g_assert_cmpuint(r->uniform_buffer_offsets[1], >, 0);
    g_assert_cmpuint(r->interp_config_offset, >, r->uniform_buffer_offsets[1]);
    g_assert_true(r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_offset <=
                  r->storage_buffers[BUFFER_UNIFORM_STAGING].buffer_size);

    destroy_descriptor_sets(pg);
    g_assert_cmpuint(fake.destroy_pool_calls, ==, 2);
    g_assert_null(r->descriptor_pools);
    g_assert_null(r->descriptor_sets);
    g_assert_cmpuint(r->descriptor_set_index, ==, 0);
    destroy_descriptor_set_layout(pg);
    g_assert_cmpuint(fake.destroy_layout_calls, ==, 1);

    test_state_destroy(ts);
}

static void reset_fake_spv(void)
{
    g_free(fake_spv.last_module_glsl);
    memset(&fake_spv, 0, sizeof(fake_spv));
}

static void test_shader_module_keys_and_prewarm_priority(void)
{
    TestState *ts = test_state_new();
    PGRAPHVkState *r = &ts->r;
    ShaderState state;
    memset(&state, 0, sizeof(state));
    r->enabled_physical_device_features.geometryShader = VK_FALSE;
    r->use_push_constants_for_uniform_attrs = true;
    r->image_view_format_swizzle = true;

    ShaderModuleCacheKey key;
    build_shader_module_key(r, &state, VK_SHADER_STAGE_VERTEX_BIT, false,
                            &key);
    uint64_t expected_hash = fast_hash((void *)&key, sizeof(key));

    reset_fake_spv();
    ShaderModuleCacheEntry entry;
    memset(&entry, 0, sizeof(entry));
    entry.node.hash = 0x1122334455667788ULL;
    shader_module_cache_entry_init(&r->shader_module_cache, &entry.node,
                                   &key);
    g_assert_cmpuint(fake_spv.create_module_keyed_calls, ==, 1);
    g_assert_true(fake_spv.last_module_hash == entry.node.hash);
    g_assert_cmpuint(fake_spv.last_module_stage, ==, key.kind);
    g_assert_false(fake_spv.last_module_background);
    g_assert_cmpstr(fake_spv.last_module_glsl, ==,
                    "#version 450\nvoid main() {}\n");

    reset_fake_spv();
    VkShaderModule module = pgraph_vk_prewarm_shader_module(
        r, &state, VK_SHADER_STAGE_VERTEX_BIT, false, true);
    g_assert_true(module == VK_NULL_HANDLE);
    g_assert_cmpuint(fake_spv.get_spv_keyed_calls, ==, 1);
    g_assert_true(fake_spv.last_spv_hash == expected_hash);
    g_assert_cmpuint(fake_spv.last_spv_stage, ==,
                     VK_SHADER_STAGE_VERTEX_BIT);
    g_assert_true(fake_spv.last_spv_background);

    reset_fake_spv();
    module = pgraph_vk_prewarm_shader_module(
        r, &state, VK_SHADER_STAGE_VERTEX_BIT, false, false);
    g_assert_true(module == VK_NULL_HANDLE);
    g_assert_cmpuint(fake_spv.get_spv_keyed_calls, ==, 1);
    g_assert_false(fake_spv.last_spv_background);

    reset_fake_spv();
    test_state_destroy(ts);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    vkCreateDescriptorSetLayout = fake_vkCreateDescriptorSetLayout;
    vkDestroyDescriptorSetLayout = fake_vkDestroyDescriptorSetLayout;
    vkCreateDescriptorPool = fake_vkCreateDescriptorPool;
    vkDestroyDescriptorPool = fake_vkDestroyDescriptorPool;
    vkAllocateDescriptorSets = fake_vkAllocateDescriptorSets;
    vkUpdateDescriptorSets = fake_vkUpdateDescriptorSets;
    vkCreateShaderModule = fake_vkCreateShaderModule;

    g_test_add_func("/nv2a/vk-uniforms/cache-only-changed-stages",
                    test_uniform_cache_updates_only_changed_stages);
    g_test_add_func("/nv2a/vk-uniforms/dirty-masks-cover-sources",
                    test_uniform_dirty_masks_cover_sources);
    g_test_add_func("/nv2a/vk-uniforms/dynamic-offsets-and-pool-growth",
                    test_descriptor_dynamic_offsets_and_pool_growth);
    g_test_add_func("/nv2a/vk-uniforms/shader-module-keys-and-prewarm-priority",
                    test_shader_module_keys_and_prewarm_priority);
    return g_test_run();
}
