/*
 * Geforce NV2A PGRAPH OpenGL Renderer
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2018-2025 Matt Borgerson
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

#ifndef HW_XBOX_NV2A_PGRAPH_GL_RENDERER_H
#define HW_XBOX_NV2A_PGRAPH_GL_RENDERER_H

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

#include "gloffscreen.h"
#include "constants.h"

#define PGRAPH_GL_DOWNLOAD_PBO_COUNT 8
#define PGRAPH_GL_TEXTURE_TARGET_COUNT 4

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

    GLuint gl_buffer;
    SurfaceFormatInfo fmt;
} SurfaceBinding;

typedef struct TextureBinding {
    unsigned int refcnt;
    int draw_time;
    uint64_t data_hash;
    uint8_t content_hash_misses;
    bool skip_content_hash;
    unsigned int scale;
    unsigned int min_filter;
    unsigned int mag_filter;
    uint32_t lod_bias;
    unsigned int addru;
    unsigned int addrv;
    unsigned int addrp;
    unsigned int max_anisotropy;
    uint32_t border_color;
    bool border_color_set;
    GLenum gl_target;
    GLuint gl_texture;
} TextureBinding;

typedef struct ShaderModuleCacheKey {
    GLenum kind;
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
    GLuint gl_shader;
} ShaderModuleCacheEntry;

typedef struct ShaderUniformLocs {
    PshUniformLocs psh;
    VshUniformLocs vsh;
} ShaderUniformLocs;

#define PGRAPH_GL_UNIFORM_CACHE_SLOTS 32

typedef struct ShaderBinding {
    LruNode node;
    bool initialized;
    bool sampler_uniforms_set;

    ShaderState state;
    GLuint gl_program;
    GLenum gl_primitive_mode;
    ShaderUniformLocs uniform_locs;
} ShaderBinding;

/*
 * Cached values uploaded to a GL program. Uniform values are program object
 * state and persist across glUseProgram switches, so keeping a small bounded
 * table keyed by ShaderBinding lets alternating programs compare against their
 * own last upload and skip re-uploading unchanged VSH values (and compare-only
 * GL error checks). PSH values are re-evaluated on a program switch because
 * their register dirty flags are shared; a fixed slot table avoids growing
 * every shader cache entry by several kilobytes.
 */
typedef struct PGRAPHGLUniformCacheSlot {
    ShaderBinding *binding;
    uint64_t hash;
    uint64_t stamp;
    bool valid;
    VshUniformValues vsh;
    PshUniformValues psh;
    SurfaceShape surface_shape;
    int binding_dim[6];
    unsigned int surface_scale;
    uint32_t primitive_mode;
} PGRAPHGLUniformCacheSlot;

typedef struct VertexKey {
    size_t count;
    size_t stride;
    hwaddr addr;

    GLboolean gl_normalize;
    GLuint gl_type;
} VertexKey;

typedef struct VertexLruNode {
    LruNode node;
    VertexKey key;
    bool initialized;

    GLuint gl_buffer;
} VertexLruNode;

typedef struct TextureKey {
    TextureShape state;
    hwaddr texture_vram_offset;
    hwaddr texture_length;
    hwaddr palette_vram_offset;
    hwaddr palette_length;
} TextureKey;

typedef struct TextureLruNode {
    LruNode node;
    TextureKey key;
    TextureBinding *binding;
    bool possibly_dirty;
} TextureLruNode;

typedef struct QueryReport {
    QSIMPLEQ_ENTRY(QueryReport) entry;
    bool clear;
    uint32_t parameter;
    unsigned int query_count;
    GLuint *queries;
    GLsync fence;
} QueryReport;

typedef struct PGRAPHGLDrawState {
    bool valid;

    bool color_mask[4];
    bool depth_mask;
    GLuint stencil_mask;

    bool blend;
    GLenum blend_sfactor;
    GLenum blend_dfactor;
    GLenum blend_equation;
    GLfloat blend_color[4];
    bool color_logic_op;
    GLenum logic_op;

    bool cull_face;
    GLenum cull_mode;
    GLenum front_face;

    bool depth_test;
    GLenum depth_func;

    bool stencil_test;
    GLenum stencil_func;
    GLint stencil_ref;
    GLuint stencil_read_mask;
    GLenum stencil_fail;
    GLenum stencil_zfail;
    GLenum stencil_zpass;

    bool dither;
    bool line_smooth;
    GLfloat line_width;
    bool polygon_smooth;

    GLint viewport[4];
    GLint scissor[4];
} PGRAPHGLDrawState;

typedef struct PGRAPHGLState {
    GLuint gl_framebuffer;
    GLuint gl_display_buffer;
    GLint gl_display_buffer_internal_format;
    GLsizei gl_display_buffer_width;
    GLsizei gl_display_buffer_height;
    GLenum gl_display_buffer_format;
    GLenum gl_display_buffer_type;
    GLsync gl_display_fence;

    Lru element_cache;
    GPtrArray *element_cache_chunks;
    GLuint gl_inline_array_buffer;
    GLuint gl_memory_buffer;
    GLuint gl_vertex_array;
    GLuint gl_inline_buffer[NV2A_VERTEXSHADER_ATTRIBUTES];

    QTAILQ_HEAD(, SurfaceBinding) surfaces;
    SurfaceBinding *color_binding, *zeta_binding;
    bool downloads_pending;
    QemuEvent downloads_complete;
    bool download_dirty_surfaces_pending;
    QemuEvent dirty_surfaces_download_complete; // common
    TextureScratch surface_download_scratch;
    TextureScratch surface_download_fallback_scratch;
    TextureScratch surface_upload_scratch;
    GLuint surface_download_pbos[PGRAPH_GL_DOWNLOAD_PBO_COUNT];
    size_t surface_download_pbo_sizes[PGRAPH_GL_DOWNLOAD_PBO_COUNT];

    TextureBinding *texture_binding[NV2A_MAX_TEXTURES];
    unsigned int active_texture_unit;
    GLuint bound_textures[NV2A_MAX_TEXTURES][PGRAPH_GL_TEXTURE_TARGET_COUNT];
    Lru texture_cache;
    TextureLruNode *texture_cache_entries;
    TextureScratch texture_upload_scratch;

    Lru shader_cache;
    GPtrArray *shader_cache_chunks;
    ShaderBinding *shader_binding;
    QemuMutex shader_cache_lock;
    QemuCond shader_cache_cond;
    QemuThread shader_disk_thread;
    bool shader_worker_started;
    bool shader_worker_stopping;
    bool shader_worker_preload_done;
    bool shader_worker_busy;
    bool shader_preload_cancel;
    GHashTable *shader_preload_table;
    GArray *shader_preload_hashes;
    GQueue shader_write_jobs;
    size_t shader_write_job_bytes;

    PGRAPHGLUniformCacheSlot uniform_cache[PGRAPH_GL_UNIFORM_CACHE_SLOTS];
    uint64_t uniform_cache_clock;

    Lru shader_module_cache;
    GPtrArray *shader_module_cache_chunks;

    unsigned int zpass_pixel_count_result;
    unsigned int gl_zpass_pixel_count_query_count;
    unsigned int gl_zpass_pixel_count_query_capacity;
    GLuint *gl_zpass_pixel_count_queries;
    GLuint *gl_zpass_pixel_count_query_pool;
    unsigned int gl_zpass_pixel_count_query_pool_count;
    unsigned int gl_zpass_pixel_count_query_pool_capacity;
    QSIMPLEQ_HEAD(, QueryReport) report_queue;
    bool report_drain_pending;
    QemuEvent report_drain_complete;

    bool shader_cache_writeback_pending;
    QemuEvent shader_cache_writeback_complete;

    struct s2t_rndr {
        GLuint fbo, vao, vbo, prog;
        GLuint tex_loc, surface_size_loc;
    } s2t_rndr;

    struct disp_rndr {
        GLuint fbo, vao, vbo, prog;
        GLuint display_size_loc;
        GLuint line_offset_loc;
        GLuint tex_loc;
        GLuint pvideo_tex[2];
        GLint pvideo_enable_loc[2];
        GLint pvideo_tex_loc[2];
        GLint pvideo_in_pos_loc[2];
        GLint pvideo_pos_loc[2];
        GLint pvideo_scale_loc[2];
        GLint pvideo_color_key_enable_loc[2];
        GLint pvideo_color_key_loc[2];
        GLint palette_loc[256];
        uint8_t *pvideo_scratch;
        size_t pvideo_scratch_size;
        XGridPvideoUploadCache pvideo_cache[XGRID_PVIDEO_OVERLAY_COUNT];
    } disp_rndr;

    GLfloat supported_aliased_line_width_range[2];
    GLfloat supported_smooth_line_width_range[2];

    struct supported_extensions {
        GLboolean texture_filter_anisotropic;
    } supported_extensions;

    /*
     * Fixed-function state applied by the last draw. The PGRAPH register
     * dirty map tells draw_begin which groups changed; this cache also covers
     * GL state changed outside a draw (clears and surface-to-texture copies)
     * through pgraph_gl_invalidate_draw_state().
     */
    PGRAPHGLDrawState draw_state;
} PGRAPHGLState;

extern GloContext *g_nv2a_context_render;
extern GloContext *g_nv2a_context_shader;

unsigned int pgraph_gl_bind_inline_array(NV2AState *d);
void pgraph_gl_bind_shaders(PGRAPHState *pg);
void pgraph_gl_uniform_cache_reset(PGRAPHGLState *r);
void pgraph_gl_bind_textures(NV2AState *d);
void pgraph_gl_active_texture(PGRAPHGLState *r, unsigned int unit);
void pgraph_gl_bind_texture(PGRAPHGLState *r, GLenum target, GLuint texture);
void pgraph_gl_forget_texture(PGRAPHGLState *r, GLuint texture);
GLuint pgraph_gl_bound_texture(const PGRAPHGLState *r, GLenum target);
void pgraph_gl_bind_vertex_attributes(NV2AState *d, unsigned int min_element, unsigned int max_element, bool inline_data, unsigned int inline_stride, unsigned int provoking_element);
bool pgraph_gl_check_surface_to_texture_compatibility(const SurfaceBinding *surface, const TextureShape *shape);
GLuint pgraph_gl_compile_shader(const char *vs_src, const char *fs_src);
void pgraph_gl_download_dirty_surfaces(NV2AState *d);
void pgraph_gl_clear_report_value(NV2AState *d);
void pgraph_gl_clear_surface(NV2AState *d, uint32_t parameter);
void pgraph_gl_draw_begin(NV2AState *d);
void pgraph_gl_draw_end(NV2AState *d);
void pgraph_gl_flush_draw(NV2AState *d);
void pgraph_gl_get_report(NV2AState *d, uint32_t parameter);
void pgraph_gl_begin_zpass_query(NV2AState *d);
void pgraph_gl_image_blit(NV2AState *d);
void pgraph_gl_mark_textures_possibly_dirty(NV2AState *d, hwaddr addr, hwaddr size);
bool pgraph_gl_process_pending_reports(NV2AState *d);
void pgraph_gl_reset_after_load(NV2AState *d);
void pgraph_gl_surface_flush(NV2AState *d);
void pgraph_gl_surface_update(NV2AState *d, bool upload, bool color_write, bool zeta_write);
void pgraph_gl_sync(NV2AState *d);
void pgraph_gl_invalidate_memory_buffer(NV2AState *d);
void pgraph_gl_init_display(NV2AState *d);
void pgraph_gl_invalidate_draw_state(PGRAPHState *pg);
void pgraph_gl_restore_draw_state(PGRAPHState *pg);
void pgraph_gl_finalize_display(PGRAPHState *pg);
void pgraph_gl_init_reports(NV2AState *d);
void pgraph_gl_finalize_reports(PGRAPHState *pg);
void pgraph_gl_init_shaders(PGRAPHState *pg);
void pgraph_gl_finalize_shaders(PGRAPHState *pg);
void pgraph_gl_init_surfaces(PGRAPHState *pg);
void pgraph_gl_finalize_surfaces(PGRAPHState *pg);
void pgraph_gl_init_textures(NV2AState *d);
void pgraph_gl_finalize_textures(PGRAPHState *pg);
void pgraph_gl_init_buffers(NV2AState *d);
void pgraph_gl_finalize_buffers(PGRAPHState *pg);
void pgraph_gl_process_pending_downloads(NV2AState *d);
void pgraph_gl_reload_surface_scale_factor(PGRAPHState *pg);
void pgraph_gl_render_surface_to_texture(NV2AState *d, SurfaceBinding *surface, TextureBinding *texture, TextureShape *texture_shape, int texture_unit);
void pgraph_gl_set_surface_dirty(PGRAPHState *pg, bool color, bool zeta);
void pgraph_gl_surface_download_if_dirty(NV2AState *d, SurfaceBinding *surface);
SurfaceBinding *pgraph_gl_surface_get(NV2AState *d, hwaddr addr);
SurfaceBinding *pgraph_gl_surface_get_within(NV2AState *d, hwaddr addr);
void pgraph_gl_surface_invalidate(NV2AState *d, SurfaceBinding *e);
void pgraph_gl_unbind_surface(NV2AState *d, bool color);
unsigned int pgraph_gl_mark_surfaces_in_range_for_upload(NV2AState *d,
                                                         hwaddr start,
                                                         hwaddr size);
void pgraph_gl_download_surfaces_in_range_if_dirty(PGRAPHState *pg,
                                                   hwaddr start, hwaddr size);
void pgraph_gl_upload_surface_data(NV2AState *d, SurfaceBinding *surface, bool force);
void pgraph_gl_shader_cache_to_disk(PGRAPHState *pg, ShaderBinding *snode);
void pgraph_gl_shader_write_cache_reload_list(PGRAPHState *pg);
void pgraph_gl_set_surface_scale_factor(NV2AState *d, unsigned int scale);
unsigned int pgraph_gl_get_surface_scale_factor(NV2AState *d);
bool pgraph_gl_get_framebuffer_surface(NV2AState *d, XGridFrameSurface *frame);
bool pgraph_gl_has_framebuffer_surface(NV2AState *d);
/**  Note: The caller must set up a clean GL context before invoking. */
void pgraph_gl_determine_gpu_properties(void);
GPUProperties *pgraph_gl_get_gpu_properties(void);

#endif
