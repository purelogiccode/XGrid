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

#include "qemu/osdep.h"
#include "hw/display/vga_int.h"
#include "hw/xbox/nv2a/debug_gl.h"
#include "hw/xbox/nv2a/nv2a_int.h"
#include "hw/xbox/nv2a/pgraph/util.h"
#include "xgrid-core/display/xgrid-pvideo.h"
#include "renderer.h"

#include <math.h>

void pgraph_gl_init_display(NV2AState *d)
{
    struct PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    glGenTextures(1, &r->gl_display_buffer);
    r->gl_display_buffer_internal_format = 0;
    r->gl_display_buffer_width = 0;
    r->gl_display_buffer_height = 0;
    r->gl_display_buffer_format = 0;
    r->gl_display_buffer_type = 0;
    r->gl_display_fence = NULL;

    const char *vs =
        "#version 330\n"
        "void main()\n"
        "{\n"
        "    float x = -1.0 + float((gl_VertexID & 1) << 2);\n"
        "    float y = -1.0 + float((gl_VertexID & 2) << 1);\n"
        "    gl_Position = vec4(x, y, 0, 1);\n"
        "}\n";
    /* FIXME: improve interlace handling, pvideo */

    const char *fs =
        "#version 330\n"
        "uniform sampler2D tex;\n"
        "uniform bool pvideo0_enable;\n"
        "uniform sampler2D pvideo0_tex;\n"
        "uniform vec2 pvideo0_in_pos;\n"
        "uniform vec4 pvideo0_pos;\n"
        "uniform vec3 pvideo0_scale;\n"
        "uniform bool pvideo0_color_key_enable;\n"
        "uniform vec3 pvideo0_color_key;\n"
        "uniform bool pvideo1_enable;\n"
        "uniform sampler2D pvideo1_tex;\n"
        "uniform vec2 pvideo1_in_pos;\n"
        "uniform vec4 pvideo1_pos;\n"
        "uniform vec3 pvideo1_scale;\n"
        "uniform bool pvideo1_color_key_enable;\n"
        "uniform vec3 pvideo1_color_key;\n"
        "uniform vec2 display_size;\n"
        "uniform float line_offset;\n"
        "layout(location = 0) out vec4 out_Color;\n"
        "void main()\n"
        "{\n"
        "    vec2 texCoord = gl_FragCoord.xy/display_size;\n"
        "    float rel = display_size.y/textureSize(tex, 0).y/line_offset;\n"
        "    texCoord.y = rel*(1.0f - texCoord.y);\n"
        "    /*\n"
        "     * A surface can be shorter than the VGA mode (480-line content in a\n"
        "     * 576-line PAL mode is the common case). The rows below it are not\n"
        "     * part of the picture: leave the cleared black background there\n"
        "     * instead of clamping and stretching the last surface row over the\n"
        "     * bottom of the frame.\n"
        "     */\n"
        "    if (texCoord.y > 1.0f) {\n"
        "        out_Color.rgba = vec4(0.0, 0.0, 0.0, 1.0);\n"
        "    } else {\n"
        "        out_Color.rgba = texture(tex, texCoord);\n"
        "    }\n"
        "    vec2 screenCoord = gl_FragCoord.xy - 0.5;\n"
        "    if (pvideo0_enable) {\n"
        "        vec4 output_region = vec4(pvideo0_pos.xy, pvideo0_pos.xy + pvideo0_pos.zw);\n"
        "        bvec4 clip = bvec4(lessThan(screenCoord, output_region.xy),\n"
        "                           greaterThan(screenCoord, output_region.zw));\n"
        "        if (!any(clip) && (!pvideo0_color_key_enable || out_Color.rgb == pvideo0_color_key)) {\n"
        "            vec2 out_xy = (screenCoord - pvideo0_pos.xy) * pvideo0_scale.z;\n"
        "            vec2 in_st = (pvideo0_in_pos + out_xy * pvideo0_scale.xy) / textureSize(pvideo0_tex, 0);\n"
        "            in_st.y *= -1.0;\n"
        "            out_Color.rgba = texture(pvideo0_tex, in_st);\n"
        "        }\n"
        "    }\n"
        "    if (pvideo1_enable) {\n"
        "        vec4 output_region = vec4(pvideo1_pos.xy, pvideo1_pos.xy + pvideo1_pos.zw);\n"
        "        bvec4 clip = bvec4(lessThan(screenCoord, output_region.xy),\n"
        "                           greaterThan(screenCoord, output_region.zw));\n"
        "        if (!any(clip) && (!pvideo1_color_key_enable || out_Color.rgb == pvideo1_color_key)) {\n"
        "            vec2 out_xy = (screenCoord - pvideo1_pos.xy) * pvideo1_scale.z;\n"
        "            vec2 in_st = (pvideo1_in_pos + out_xy * pvideo1_scale.xy) / textureSize(pvideo1_tex, 0);\n"
        "            in_st.y *= -1.0;\n"
        "            out_Color.rgba = texture(pvideo1_tex, in_st);\n"
        "        }\n"
        "    }\n"
        "}\n";

    r->disp_rndr.prog = pgraph_gl_compile_shader(vs, fs);
    r->disp_rndr.tex_loc = glGetUniformLocation(r->disp_rndr.prog, "tex");
    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        char name[64];
        snprintf(name, sizeof(name), "pvideo%d_enable", i);
        r->disp_rndr.pvideo_enable_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_tex", i);
        r->disp_rndr.pvideo_tex_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_in_pos", i);
        r->disp_rndr.pvideo_in_pos_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_pos", i);
        r->disp_rndr.pvideo_pos_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_scale", i);
        r->disp_rndr.pvideo_scale_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_color_key_enable", i);
        r->disp_rndr.pvideo_color_key_enable_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
        snprintf(name, sizeof(name), "pvideo%d_color_key", i);
        r->disp_rndr.pvideo_color_key_loc[i] =
            glGetUniformLocation(r->disp_rndr.prog, name);
    }
    r->disp_rndr.display_size_loc = glGetUniformLocation(r->disp_rndr.prog, "display_size");
    r->disp_rndr.line_offset_loc = glGetUniformLocation(r->disp_rndr.prog, "line_offset");

    glGenVertexArrays(1, &r->disp_rndr.vao);
    glBindVertexArray(r->disp_rndr.vao);
    glGenBuffers(1, &r->disp_rndr.vbo);
    glBindBuffer(GL_ARRAY_BUFFER, r->disp_rndr.vbo);
    glBufferData(GL_ARRAY_BUFFER, 0, NULL, GL_STATIC_DRAW);
    glGenFramebuffers(1, &r->disp_rndr.fbo);
    glGenTextures(XGRID_PVIDEO_OVERLAY_COUNT, r->disp_rndr.pvideo_tex);

    /* Restore the renderer bindings overwritten while creating the display. */
    glBindVertexArray(r->gl_vertex_array);
    glBindBuffer(GL_ARRAY_BUFFER, r->gl_memory_buffer);
    glUseProgram(r->shader_binding ? r->shader_binding->gl_program : 0);
    ASSERT_NO_GL_ERROR();
}

void pgraph_gl_finalize_display(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (r->gl_display_fence != NULL) {
        glDeleteSync(r->gl_display_fence);
        r->gl_display_fence = NULL;
    }

    glDeleteTextures(1, &r->gl_display_buffer);
    r->gl_display_buffer = 0;

    glDeleteProgram(r->disp_rndr.prog);
    r->disp_rndr.prog = 0;

    glDeleteVertexArrays(1, &r->disp_rndr.vao);
    r->disp_rndr.vao = 0;

    glDeleteBuffers(1, &r->disp_rndr.vbo);
    r->disp_rndr.vbo = 0;

    glDeleteFramebuffers(1, &r->disp_rndr.fbo);
    r->disp_rndr.fbo = 0;

    glDeleteTextures(XGRID_PVIDEO_OVERLAY_COUNT, r->disp_rndr.pvideo_tex);
    memset(r->disp_rndr.pvideo_tex, 0, sizeof(r->disp_rndr.pvideo_tex));
    g_free(r->disp_rndr.pvideo_scratch);
    r->disp_rndr.pvideo_scratch = NULL;
    r->disp_rndr.pvideo_scratch_size = 0;
    memset(r->disp_rndr.pvideo_cache, 0, sizeof(r->disp_rndr.pvideo_cache));
}

static uint8_t *convert_texture_data__CR8YB8CB8YA8(uint8_t *data_out,
                                                   const uint8_t *data,
                                                   unsigned int width,
                                                   unsigned int height,
                                                   unsigned int pitch)
{
    int x, y;
    for (y = 0; y < height; y++) {
        const uint8_t *line = &data[y * pitch];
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

static void render_display_pvideo_overlay(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    XGridPvideoOverlayState states[XGRID_PVIDEO_OVERLAY_COUNT];
    bool dirty[XGRID_PVIDEO_OVERLAY_COUNT];

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        xgrid_pvideo_parse_overlay(d->pvideo.regs, i, &states[i]);
        if (states[i].enabled) {
            assert(states[i].format ==
                   NV_PVIDEO_FORMAT_COLOR_LE_CR8YB8CB8YA8);
            assert(states[i].offset +
                       (uint64_t)states[i].pitch * states[i].in_height <=
                   states[i].limit);
            hwaddr end = states[i].base + states[i].offset +
                         (uint64_t)states[i].pitch * states[i].in_height;
            assert(end <= memory_region_size(d->vram));
        }
    }

    pvideo_consume_dirty(d, states, dirty);

    for (int i = 0; i < XGRID_PVIDEO_OVERLAY_COUNT; i++) {
        XGridPvideoOverlayState *state = &states[i];
        glUniform1ui(r->disp_rndr.pvideo_enable_loc[i], state->enabled);
        if (!state->enabled) {
            continue;
        }

        unsigned int out_x = state->out_x;
        unsigned int out_y = state->out_y;
        unsigned int out_width = state->out_width;
        unsigned int out_height = state->out_height;
        pgraph_apply_scaling_factor(pg, &out_x, &out_y);
        pgraph_apply_scaling_factor(pg, &out_width, &out_height);

        // Translate for the GL viewport origin.
        out_y = MAX(r->gl_display_buffer_height - 1 - (int)(out_y + out_height),
                    0);

        int unit = 1 + i;
        pgraph_gl_active_texture(r, unit);
        pgraph_gl_bind_texture(r, GL_TEXTURE_2D,
                               r->disp_rndr.pvideo_tex[i]);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_BASE_LEVEL, 0);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        /* Hardware clamps the last input row/column at the output edge. */
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

        if (dirty[i] ||
            !xgrid_pvideo_upload_cache_matches(
                &r->disp_rndr.pvideo_cache[i], state)) {
            size_t needed =
                (size_t)state->in_width * state->in_height * 4;
            if (r->disp_rndr.pvideo_scratch_size < needed) {
                size_t new_size = needed;
                if (r->disp_rndr.pvideo_scratch_size > 0) {
                    new_size = MAX(needed, r->disp_rndr.pvideo_scratch_size +
                                               r->disp_rndr.pvideo_scratch_size /
                                                   2);
                }
                r->disp_rndr.pvideo_scratch =
                    g_realloc(r->disp_rndr.pvideo_scratch, new_size);
                r->disp_rndr.pvideo_scratch_size = new_size;
            }
            uint8_t *tex_rgba = convert_texture_data__CR8YB8CB8YA8(
                r->disp_rndr.pvideo_scratch,
                d->vram_ptr + state->base + state->offset, state->in_width,
                state->in_height, state->pitch);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, state->in_width,
                         state->in_height, 0, GL_RGBA, GL_UNSIGNED_BYTE,
                         tex_rgba);
            xgrid_pvideo_upload_cache_update(
                &r->disp_rndr.pvideo_cache[i], state);
        }
        glUniform1i(r->disp_rndr.pvideo_tex_loc[i], unit);
        glUniform2f(r->disp_rndr.pvideo_in_pos_loc[i], state->in_s / 16.f,
                    state->in_t / 8.f);
        glUniform4f(r->disp_rndr.pvideo_pos_loc[i], out_x, out_y, out_width,
                    out_height);
        glUniform3f(r->disp_rndr.pvideo_scale_loc[i], state->scale_x,
                    state->scale_y, 1.0f / pg->surface_scale_factor);
        glUniform1ui(r->disp_rndr.pvideo_color_key_enable_loc[i],
                     state->color_key_enabled);
        glUniform3f(r->disp_rndr.pvideo_color_key_loc[i],
                    ((state->color_key >> 16) & 0xFF) / 255.0f,
                    ((state->color_key >> 8) & 0xFF) / 255.0f,
                    (state->color_key & 0xFF) / 255.0f);
    }
}

static void render_display(NV2AState *d, SurfaceBinding *surface)
{
    struct PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    unsigned int width, height;
    VGADisplayParams vga_display_params;
    d->vga.get_resolution(&d->vga, (int*)&width, (int*)&height);
    d->vga.get_params(&d->vga, &vga_display_params);
    int line_offset = vga_display_params.line_offset ? surface->pitch / vga_display_params.line_offset : 1;

    /* Adjust viewport height for interlaced mode, used only in 1080i */
    if (d->vga.cr[NV_PRMCIO_INTERLACE_MODE] != NV_PRMCIO_INTERLACE_MODE_DISABLED) {
        height *= 2;
    }

    pgraph_apply_scaling_factor(pg, &width, &height);

    glBindFramebuffer(GL_FRAMEBUFFER, r->disp_rndr.fbo);
    pgraph_gl_active_texture(r, 0);
    pgraph_gl_bind_texture(r, GL_TEXTURE_2D, r->gl_display_buffer);
    bool recreate = (
        surface->fmt.gl_internal_format != r->gl_display_buffer_internal_format
        || width != r->gl_display_buffer_width
        || height != r->gl_display_buffer_height
        || surface->fmt.gl_format != r->gl_display_buffer_format
        || surface->fmt.gl_type != r->gl_display_buffer_type
        );

    if (recreate) {
        /* XXX: There's apparently a bug in some Intel OpenGL drivers for
         * Windows that will leak this texture when its orphaned after use in
         * another context, apparently regardless of which thread it's created
         * or released on.
         *
         * Driver: 27.20.100.8729 9/11/2020 W10 x64
         * Track: https://community.intel.com/t5/Graphics/OpenGL-Windows-drivers-for-Intel-HD-630-leaking-GPU-memory-when/td-p/1274423
         */
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_BASE_LEVEL, 0);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        r->gl_display_buffer_internal_format = surface->fmt.gl_internal_format;
        r->gl_display_buffer_width = width;
        r->gl_display_buffer_height = height;
        r->gl_display_buffer_format = surface->fmt.gl_format;
        r->gl_display_buffer_type = surface->fmt.gl_type;
        glTexImage2D(GL_TEXTURE_2D, 0,
            r->gl_display_buffer_internal_format,
            r->gl_display_buffer_width,
            r->gl_display_buffer_height,
            0,
            r->gl_display_buffer_format,
            r->gl_display_buffer_type,
            NULL);
    }

    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
        GL_TEXTURE_2D, r->gl_display_buffer, 0);
    GLenum DrawBuffers[1] = {GL_COLOR_ATTACHMENT0};
    glDrawBuffers(1, DrawBuffers);
    ASSERT_FRAMEBUFFER_COMPLETE();

    pgraph_gl_bind_texture(r, GL_TEXTURE_2D, surface->gl_buffer);
    /*
     * The display shader maps VGA rows into the surface and can reach just
     * past the last row when the line offset or interlace height changes.
     * Clamp so an edge sample repeats the nearest valid row instead of
     * wrapping into unrelated texture memory.
     */
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    glBindVertexArray(r->disp_rndr.vao);
    glBindBuffer(GL_ARRAY_BUFFER, r->disp_rndr.vbo);
    glUseProgram(r->disp_rndr.prog);
    glProgramUniform1i(r->disp_rndr.prog, r->disp_rndr.tex_loc, 0);
    glUniform2f(r->disp_rndr.display_size_loc, width, height);
    glUniform1f(r->disp_rndr.line_offset_loc, line_offset);
    render_display_pvideo_overlay(d);

    glViewport(0, 0, width, height);
    glColorMask(true, true, true, true);
    glDisable(GL_SCISSOR_TEST);
    glDisable(GL_BLEND);
    glDisable(GL_COLOR_LOGIC_OP);
    glDisable(GL_STENCIL_TEST);
    glDisable(GL_CULL_FACE);
    glDisable(GL_DEPTH_TEST);
    glPolygonMode(GL_FRONT_AND_BACK, GL_FILL);
    glClearColor(0.0f, 0.0f, 0.0f, 1.0f);
    glClear(GL_COLOR_BUFFER_BIT);
    glDrawArrays(GL_TRIANGLES, 0, 3);

    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
        GL_TEXTURE_2D, 0, 0);
}

static GLsync gl_fence_create(void)
{
    GLsync fence = glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (fence != NULL) {
        glFlush();
    }
    return fence;
}

void pgraph_gl_sync(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;
    VGADisplayParams vga_display_params;
    d->vga.get_params(&d->vga, &vga_display_params);

    SurfaceBinding *surface = pgraph_gl_surface_get_within(d, d->pcrtc.start + vga_display_params.line_offset);
    if (surface == NULL || !surface->color || !surface->width || !surface->height) {
        qatomic_set(&pg->sync_pending, false);
        qemu_event_set(&pg->sync_complete);
        return;
    }

    /* FIXME: Sanity check surface dimensions */

    /*
     * Do not overwrite the display texture while the sink samples it. The
     * frame is late; drop it and let the next flip publish.
     */
    if (!xgrid_frame_mailbox_begin_publish(&pg->frame_mailbox)) {
        qatomic_set(&pg->sync_pending, false);
        qemu_event_set(&pg->sync_complete);
        return;
    }

    /*
     * A successful publish reservation means no consumer holds the previous
     * display fence. Release it now, before replacing it with this frame's.
     */
    if (r->gl_display_fence != NULL) {
        glDeleteSync(r->gl_display_fence);
        r->gl_display_fence = NULL;
    }

    pgraph_gl_upload_surface_data(d, surface, !tcg_enabled());
    ASSERT_NO_GL_ERROR();

    /*
     * The display pass shares the render context so uploads, guest draws and
     * the display draw are ordered without a cross-context wait or per-frame
     * MakeCurrent calls. Restore the renderer's bindings and cached state
     * before continuing with guest draws.
     */
    unsigned int previous_texture_unit = r->active_texture_unit;
    render_display(d, surface);
    r->gl_display_fence = gl_fence_create();
    if (r->gl_display_fence == NULL) {
        glFinish();
    }
    glBindFramebuffer(GL_FRAMEBUFFER, r->gl_framebuffer);
    glBindVertexArray(r->gl_vertex_array);
    glUseProgram(r->shader_binding ? r->shader_binding->gl_program : 0);
    pgraph_gl_active_texture(r, previous_texture_unit);
    pgraph_gl_restore_draw_state(pg);
    ASSERT_NO_GL_ERROR();

    {
        XGridFrameSurface frame;
        xgrid_frame_surface_init(&frame);
        frame.kind = XGRID_FRAME_KIND_GL_TEXTURE;
        frame.handle = (intptr_t)r->gl_display_buffer;
        frame.width = r->gl_display_buffer_width;
        frame.height = r->gl_display_buffer_height;
        frame.fence = (uint64_t)(uintptr_t)r->gl_display_fence;
        xgrid_frame_mailbox_publish(&pg->frame_mailbox, &frame);
    }

    qatomic_set(&pg->sync_pending, false);
    qemu_event_set(&pg->sync_complete);
}

bool pgraph_gl_has_framebuffer_surface(NV2AState *d)
{
    VGADisplayParams vga_display_params;
    SurfaceBinding *surface;
    bool active;

    qemu_mutex_lock(&d->pgraph.lock);
    d->vga.get_params(&d->vga, &vga_display_params);
    surface = pgraph_gl_surface_get_within(
        d, d->pcrtc.start + vga_display_params.line_offset);
    active = surface != NULL && surface->color && surface->width &&
             surface->height;
    qemu_mutex_unlock(&d->pgraph.lock);
    return active;
}

bool pgraph_gl_get_framebuffer_surface(NV2AState *d, XGridFrameSurface *frame)
{
    PGRAPHState *pg = &d->pgraph;

    qemu_mutex_lock(&d->pfifo.lock);
    // FIXME: Possible race condition with pgraph, consider lock

    VGADisplayParams vga_display_params;
    d->vga.get_params(&d->vga, &vga_display_params);

    SurfaceBinding *surface = pgraph_gl_surface_get_within(
        d, d->pcrtc.start + vga_display_params.line_offset);
    if (surface == NULL || !surface->color) {
        qemu_mutex_unlock(&d->pfifo.lock);
        return false;
    }

    assert(surface->color);
    assert(surface->fmt.gl_attachment == GL_COLOR_ATTACHMENT0);
    assert(surface->fmt.gl_format == GL_RGBA
        || surface->fmt.gl_format == GL_RGB
        || surface->fmt.gl_format == GL_BGR
        || surface->fmt.gl_format == GL_BGRA
        );

    surface->frame_time = pg->frame_time;
    qemu_event_reset(&d->pgraph.sync_complete);
    qatomic_set(&pg->sync_pending, true);
    pfifo_kick(d);
    qemu_mutex_unlock(&d->pfifo.lock);
    qemu_event_wait(&d->pgraph.sync_complete);

    /*
     * The surface must come back through the mailbox so its display fence
     * stays owned while the presenter waits on it. Handing out the renderer's
     * current fence directly lets the next publish delete it under the
     * presenter.
     */
    return xgrid_frame_mailbox_acquire(&pg->frame_mailbox, frame);
}
