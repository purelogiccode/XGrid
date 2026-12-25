/*
 * Geforce NV2A PGRAPH OpenGL Renderer
 *
 * Copyright (c) 2012 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2018-2024 Matt Borgerson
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

#include "qemu/fast-hash.h"
#include "hw/xbox/nv2a/nv2a_int.h"
#include "debug.h"
#include "renderer.h"

void pgraph_gl_clear_surface(NV2AState *d, uint32_t parameter)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    NV2A_DPRINTF("---------PRE CLEAR ------\n");
    pg->clearing = true;

    GLbitfield gl_mask = 0;

    bool write_color = (parameter & NV097_CLEAR_SURFACE_COLOR);
    bool write_zeta =
        (parameter & (NV097_CLEAR_SURFACE_Z | NV097_CLEAR_SURFACE_STENCIL));

    if (write_zeta) {
        GLint gl_clear_stencil;
        GLfloat gl_clear_depth;
        pgraph_get_clear_depth_stencil_value(pg, &gl_clear_depth,
                                             &gl_clear_stencil);

        if (parameter & NV097_CLEAR_SURFACE_Z) {
            gl_mask |= GL_DEPTH_BUFFER_BIT;
            glDepthMask(GL_TRUE);
            glClearDepth(gl_clear_depth);
        }
        if (parameter & NV097_CLEAR_SURFACE_STENCIL) {
            gl_mask |= GL_STENCIL_BUFFER_BIT;
            glStencilMask(0xff);
            glClearStencil(gl_clear_stencil);
        }
    }
    if (write_color) {
        gl_mask |= GL_COLOR_BUFFER_BIT;
        glColorMask((parameter & NV097_CLEAR_SURFACE_R)
                         ? GL_TRUE : GL_FALSE,
                    (parameter & NV097_CLEAR_SURFACE_G)
                         ? GL_TRUE : GL_FALSE,
                    (parameter & NV097_CLEAR_SURFACE_B)
                         ? GL_TRUE : GL_FALSE,
                    (parameter & NV097_CLEAR_SURFACE_A)
                         ? GL_TRUE : GL_FALSE);

        GLfloat rgba[4];
        pgraph_get_clear_color(pg, rgba);
        glClearColor(rgba[0], rgba[1], rgba[2], rgba[3]);
    }

    pgraph_gl_surface_update(d, true, write_color, write_zeta);

    /* FIXME: Needs confirmation */
    unsigned int xmin =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTX), NV_PGRAPH_CLEARRECTX_XMIN);
    unsigned int xmax =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTX), NV_PGRAPH_CLEARRECTX_XMAX);
    unsigned int ymin =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTY), NV_PGRAPH_CLEARRECTY_YMIN);
    unsigned int ymax =
        GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_CLEARRECTY), NV_PGRAPH_CLEARRECTY_YMAX);

    NV2A_DPRINTF(
        "------------------CLEAR 0x%x %d,%d - %d,%d  %x---------------\n",
        parameter, xmin, ymin, xmax, ymax,
        d->pgraph.regs_[NV_PGRAPH_COLORCLEARVALUE]);

    unsigned int scissor_width = xmax - xmin + 1,
                 scissor_height = ymax - ymin + 1;
    pgraph_apply_anti_aliasing_factor(pg, &xmin, &ymin);
    pgraph_apply_anti_aliasing_factor(pg, &scissor_width, &scissor_height);

    NV2A_DPRINTF("Translated clear rect to %d,%d - %d,%d\n", xmin, ymin,
                 xmin + scissor_width - 1, ymin + scissor_height - 1);

    bool full_clear = !xmin && !ymin &&
                      scissor_width >= pg->surface_binding_dim.width &&
                      scissor_height >= pg->surface_binding_dim.height;

    pgraph_apply_scaling_factor(pg, &xmin, &ymin);
    pgraph_apply_scaling_factor(pg, &scissor_width, &scissor_height);

    /* FIXME: Respect window clip?!?! */
    glEnable(GL_SCISSOR_TEST);
    glScissor(xmin, ymin, scissor_width, scissor_height);

    /* Dither */
    /* FIXME: Maybe also disable it here? + GL implementation dependent */
    if (pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0) & NV_PGRAPH_CONTROL_0_DITHERENABLE) {
        glEnable(GL_DITHER);
    } else {
        glDisable(GL_DITHER);
    }

    glClear(gl_mask);

    glDisable(GL_SCISSOR_TEST);

    pgraph_gl_invalidate_draw_state(pg);

    pgraph_gl_set_surface_dirty(pg, write_color, write_zeta);

    if (r->color_binding) {
        r->color_binding->cleared = full_clear && write_color;
    }
    if (r->zeta_binding) {
        r->zeta_binding->cleared = full_clear && write_zeta;
    }

    pg->clearing = false;
}

void pgraph_gl_invalidate_draw_state(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    r->draw_state.valid = false;
}

/*
 * Restore the fixed-function state that a display pass disables or replaces
 * when it runs in the render context. The display pass leaves blending,
 * logic op, stencil, culling, depth test and scissor test disabled and writes
 * a full color mask, so only cached enabled capabilities need re-enabling.
 */
void pgraph_gl_restore_draw_state(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;
    PGRAPHGLDrawState *s = &r->draw_state;

    if (!s->valid) {
        return;
    }

    glColorMask(s->color_mask[0], s->color_mask[1], s->color_mask[2],
                s->color_mask[3]);
    glEnable(GL_SCISSOR_TEST);
    if (s->blend) {
        glEnable(GL_BLEND);
    }
    if (s->color_logic_op) {
        glEnable(GL_COLOR_LOGIC_OP);
    }
    if (s->stencil_test) {
        glEnable(GL_STENCIL_TEST);
    }
    if (s->cull_face) {
        glEnable(GL_CULL_FACE);
    }
    if (s->depth_test) {
        glEnable(GL_DEPTH_TEST);
    }
    glViewport(s->viewport[0], s->viewport[1], s->viewport[2],
               s->viewport[3]);
}

static void draw_state_color_mask(PGRAPHGLDrawState *s, GLboolean red,
                                  GLboolean green, GLboolean blue,
                                  GLboolean alpha)
{
    bool force = !s->valid;
    if (!force && s->color_mask[0] == red && s->color_mask[1] == green &&
        s->color_mask[2] == blue && s->color_mask[3] == alpha) {
        return;
    }
    glColorMask(red, green, blue, alpha);
    s->color_mask[0] = red;
    s->color_mask[1] = green;
    s->color_mask[2] = blue;
    s->color_mask[3] = alpha;
}

static void draw_state_depth_mask(PGRAPHGLDrawState *s, GLboolean enabled)
{
    bool force = !s->valid;
    if (!force && s->depth_mask == enabled) {
        return;
    }
    glDepthMask(enabled);
    s->depth_mask = enabled;
}

static void draw_state_stencil_mask(PGRAPHGLDrawState *s, GLuint mask)
{
    bool force = !s->valid;
    if (!force && s->stencil_mask == mask) {
        return;
    }
    glStencilMask(mask);
    s->stencil_mask = mask;
}

static void draw_state_capability(PGRAPHGLDrawState *s, GLenum cap,
                                  bool enabled)
{
    bool force = !s->valid;
    bool *cached;
    switch (cap) {
    case GL_BLEND: cached = &s->blend; break;
    case GL_COLOR_LOGIC_OP: cached = &s->color_logic_op; break;
    case GL_CULL_FACE: cached = &s->cull_face; break;
    case GL_DEPTH_TEST: cached = &s->depth_test; break;
    case GL_STENCIL_TEST: cached = &s->stencil_test; break;
    case GL_DITHER: cached = &s->dither; break;
    case GL_LINE_SMOOTH: cached = &s->line_smooth; break;
    case GL_POLYGON_SMOOTH: cached = &s->polygon_smooth; break;
    default:
        g_assert_not_reached();
    }

    if (!force && *cached == enabled) {
        return;
    }
    if (enabled) {
        glEnable(cap);
    } else {
        glDisable(cap);
    }
    *cached = enabled;
}

static void draw_state_blend_func(PGRAPHGLDrawState *s, GLenum sfactor,
                                  GLenum dfactor)
{
    if (!s->valid || s->blend_sfactor != sfactor ||
        s->blend_dfactor != dfactor) {
        glBlendFunc(sfactor, dfactor);
        s->blend_sfactor = sfactor;
        s->blend_dfactor = dfactor;
    }
}

static void draw_state_blend_equation(PGRAPHGLDrawState *s, GLenum equation)
{
    if (!s->valid || s->blend_equation != equation) {
        glBlendEquation(equation);
        s->blend_equation = equation;
    }
}

static void draw_state_blend_color(PGRAPHGLDrawState *s, const GLfloat color[4])
{
    if (!s->valid || s->blend_color[0] != color[0] ||
        s->blend_color[1] != color[1] ||
        s->blend_color[2] != color[2] ||
        s->blend_color[3] != color[3]) {
        glBlendColor(color[0], color[1], color[2], color[3]);
        memcpy(s->blend_color, color, sizeof(s->blend_color));
    }
}

static void draw_state_logic_op(PGRAPHGLDrawState *s, GLenum op)
{
    if (!s->valid || s->logic_op != op) {
        glLogicOp(op);
        s->logic_op = op;
    }
}

static void draw_state_cull(PGRAPHGLDrawState *s, GLenum mode)
{
    if (!s->valid || s->cull_mode != mode) {
        glCullFace(mode);
        s->cull_mode = mode;
    }
}

static void draw_state_front_face(PGRAPHGLDrawState *s, GLenum mode)
{
    if (!s->valid || s->front_face != mode) {
        glFrontFace(mode);
        s->front_face = mode;
    }
}

static void draw_state_depth_func(PGRAPHGLDrawState *s, GLenum func)
{
    if (!s->valid || s->depth_func != func) {
        glDepthFunc(func);
        s->depth_func = func;
    }
}

static void draw_state_stencil_func(PGRAPHGLDrawState *s, GLenum func,
                                    GLint ref, GLuint mask)
{
    if (!s->valid || s->stencil_func != func || s->stencil_ref != ref ||
        s->stencil_read_mask != mask) {
        glStencilFunc(func, ref, mask);
        s->stencil_func = func;
        s->stencil_ref = ref;
        s->stencil_read_mask = mask;
    }
}

static void draw_state_stencil_op(PGRAPHGLDrawState *s, GLenum fail,
                                  GLenum zfail, GLenum zpass)
{
    if (!s->valid || s->stencil_fail != fail || s->stencil_zfail != zfail ||
        s->stencil_zpass != zpass) {
        glStencilOp(fail, zfail, zpass);
        s->stencil_fail = fail;
        s->stencil_zfail = zfail;
        s->stencil_zpass = zpass;
    }
}

static void draw_state_line_width(PGRAPHGLDrawState *s, GLfloat width)
{
    if (!s->valid || s->line_width != width) {
        glLineWidth(width);
        s->line_width = width;
    }
}

static void draw_state_viewport(PGRAPHGLDrawState *s, GLint x, GLint y,
                                GLsizei width, GLsizei height)
{
    if (!s->valid || s->viewport[0] != x || s->viewport[1] != y ||
        s->viewport[2] != width || s->viewport[3] != height) {
        glViewport(x, y, width, height);
        s->viewport[0] = x;
        s->viewport[1] = y;
        s->viewport[2] = width;
        s->viewport[3] = height;
    }
}

static void draw_state_scissor(PGRAPHGLDrawState *s, GLint x, GLint y,
                               GLsizei width, GLsizei height)
{
    if (!s->valid || s->scissor[0] != x || s->scissor[1] != y ||
        s->scissor[2] != width || s->scissor[3] != height) {
        glScissor(x, y, width, height);
        s->scissor[0] = x;
        s->scissor[1] = y;
        s->scissor[2] = width;
        s->scissor[3] = height;
    }
}

void pgraph_gl_draw_begin(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    NV2A_GL_DGROUP_BEGIN("NV097_SET_BEGIN_END: 0x%x", pg->primitive_mode);

    uint32_t control_0 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0);
    bool mask_alpha = control_0 & NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
    bool mask_red = control_0 & NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE;
    bool mask_green = control_0 & NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;
    bool mask_blue = control_0 & NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE;
    bool color_write = mask_alpha || mask_red || mask_green || mask_blue;
    bool depth_test = control_0 & NV_PGRAPH_CONTROL_0_ZENABLE;
    bool stencil_test =
        pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1) & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE;
    bool is_nop_draw = !(color_write || depth_test || stencil_test);

    pgraph_gl_surface_update(d, true, true, depth_test || stencil_test);

    if (is_nop_draw) {
        return;
    }

    assert(r->color_binding || r->zeta_binding);

    pgraph_gl_bind_textures(d);

    /*
     * Texture binding may run a surface-to-texture copy, which changes fixed
     * function state and invalidates the cache. Sample the register dirty map
     * after it and before the shader bind consumes the map.
     */
    PGRAPHGLDrawState *s = &r->draw_state;
    bool apply_all = !s->valid;
    bool control_0_dirty =
        apply_all || pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_0);
    bool control_1_dirty =
        apply_all || pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_1);
    bool control_2_dirty =
        apply_all || pgraph_is_reg_dirty(pg, NV_PGRAPH_CONTROL_2);
    bool blend_dirty = apply_all ||
        pgraph_is_reg_dirty(pg, NV_PGRAPH_BLEND) ||
        pgraph_is_reg_dirty(pg, NV_PGRAPH_BLENDCOLOR);
    bool raster_dirty = apply_all ||
        pgraph_is_reg_dirty(pg, NV_PGRAPH_SETUPRASTER) ||
        pgraph_is_reg_dirty(pg, NV_PGRAPH_ANTIALIASING);

    pgraph_gl_bind_shaders(pg);

    if (apply_all) {
        /* Polygon offset is handled in geometry and fragment shaders
         * explicitly. */
        glDisable(GL_POLYGON_OFFSET_FILL);
        glDisable(GL_POLYGON_OFFSET_LINE);
        glDisable(GL_POLYGON_OFFSET_POINT);
        glEnable(GL_DEPTH_CLAMP);
        glEnable(GL_PROGRAM_POINT_SIZE);
        /* Set first vertex convention to match Vulkan default */
        glProvokingVertex(GL_FIRST_VERTEX_CONVENTION);
        glEnable(GL_SCISSOR_TEST);
    }

    if (control_0_dirty) {
        draw_state_color_mask(s, mask_red, mask_green, mask_blue, mask_alpha);
        draw_state_depth_mask(
            s, !!(control_0 & NV_PGRAPH_CONTROL_0_ZWRITEENABLE));

        /* Dither */
        /* FIXME: GL implementation dependent */
        draw_state_capability(
            s, GL_DITHER,
            !!(control_0 & NV_PGRAPH_CONTROL_0_DITHERENABLE));

        /* Depth testing */
        draw_state_capability(s, GL_DEPTH_TEST, depth_test);
        if (depth_test) {
            uint32_t depth_func =
                GET_MASK(control_0, NV_PGRAPH_CONTROL_0_ZFUNC);
            assert(depth_func < ARRAY_SIZE(pgraph_depth_func_gl_map));
            draw_state_depth_func(s, pgraph_depth_func_gl_map[depth_func]);
        }
    }

    if (control_1_dirty) {
        draw_state_stencil_mask(
            s, GET_MASK(pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1),
                        NV_PGRAPH_CONTROL_1_STENCIL_MASK_WRITE));
        draw_state_capability(s, GL_STENCIL_TEST, stencil_test);
    }

    if (blend_dirty) {
        uint32_t blend = pgraph_reg_r(pg, NV_PGRAPH_BLEND);
        bool blend_enabled = !!(blend & NV_PGRAPH_BLEND_EN);
        draw_state_capability(s, GL_BLEND, blend_enabled);
        if (blend_enabled) {
            uint32_t sfactor = GET_MASK(blend, NV_PGRAPH_BLEND_SFACTOR);
            uint32_t dfactor = GET_MASK(blend, NV_PGRAPH_BLEND_DFACTOR);
            uint32_t equation = GET_MASK(blend, NV_PGRAPH_BLEND_EQN);
            assert(sfactor < ARRAY_SIZE(pgraph_blend_factor_gl_map));
            assert(dfactor < ARRAY_SIZE(pgraph_blend_factor_gl_map));
            assert(equation < ARRAY_SIZE(pgraph_blend_equation_gl_map));
            draw_state_blend_func(s, pgraph_blend_factor_gl_map[sfactor],
                                  pgraph_blend_factor_gl_map[dfactor]);
            draw_state_blend_equation(
                s, pgraph_blend_equation_gl_map[equation]);

            uint32_t blend_color = pgraph_reg_r(pg, NV_PGRAPH_BLENDCOLOR);
            GLfloat gl_blend_color[4];
            pgraph_argb_pack32_to_rgba_float(blend_color, gl_blend_color);
            draw_state_blend_color(s, gl_blend_color);
        }
        bool logicop_enabled = !!(blend & NV_PGRAPH_BLEND_LOGICOP_ENABLE);
        draw_state_capability(s, GL_COLOR_LOGIC_OP, logicop_enabled);
        if (logicop_enabled) {
            uint32_t logic_op = GET_MASK(blend, NV_PGRAPH_BLEND_LOGICOP);
            assert(logic_op < ARRAY_SIZE(pgraph_blend_logicop_gl_map));
            draw_state_logic_op(s, pgraph_blend_logicop_gl_map[logic_op]);
        }
    }

    if (raster_dirty) {
        uint32_t setup_raster = pgraph_reg_r(pg, NV_PGRAPH_SETUPRASTER);

        /* Face culling */
        bool cull_enabled =
            !!(setup_raster & NV_PGRAPH_SETUPRASTER_CULLENABLE);
        draw_state_capability(s, GL_CULL_FACE, cull_enabled);
        if (cull_enabled) {
            uint32_t cull_face =
                GET_MASK(setup_raster, NV_PGRAPH_SETUPRASTER_CULLCTRL);
            assert(cull_face < ARRAY_SIZE(pgraph_cull_face_gl_map));
            draw_state_cull(s, pgraph_cull_face_gl_map[cull_face]);
        }

        /* Front-face select */
        /* Winding is reverse here because clip-space y-coordinates are
         * inverted. */
        draw_state_front_face(
            s, setup_raster & NV_PGRAPH_SETUPRASTER_FRONTFACE ? GL_CW
                                                              : GL_CCW);

        bool anti_aliasing = GET_MASK(
            pgraph_reg_r(pg, NV_PGRAPH_ANTIALIASING),
            NV_PGRAPH_ANTIALIASING_ENABLE);

        /* Edge Antialiasing */
        if (!anti_aliasing &&
            (setup_raster & NV_PGRAPH_SETUPRASTER_LINESMOOTHENABLE)) {
            draw_state_capability(s, GL_LINE_SMOOTH, true);
            draw_state_line_width(
                s, MIN(r->supported_smooth_line_width_range[1],
                       pg->surface_scale_factor));
        } else {
            draw_state_capability(s, GL_LINE_SMOOTH, false);
            draw_state_line_width(
                s, MIN(r->supported_aliased_line_width_range[1],
                       pg->surface_scale_factor));
        }
        draw_state_capability(
            s, GL_POLYGON_SMOOTH,
            !anti_aliasing &&
                !!(setup_raster & NV_PGRAPH_SETUPRASTER_POLYSMOOTHENABLE));
    }

    if (stencil_test) {
        if (control_1_dirty) {
            uint32_t control_1 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1);
            uint32_t stencil_func =
                GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_FUNC);
            uint32_t stencil_ref =
                GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_REF);
            uint32_t func_mask =
                GET_MASK(control_1, NV_PGRAPH_CONTROL_1_STENCIL_MASK_READ);
            assert(stencil_func < ARRAY_SIZE(pgraph_stencil_func_gl_map));
            draw_state_stencil_func(
                s, pgraph_stencil_func_gl_map[stencil_func], stencil_ref,
                func_mask);
        }

        if (control_2_dirty) {
            uint32_t control_2 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_2);
            uint32_t op_fail =
                GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_FAIL);
            uint32_t op_zfail =
                GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZFAIL);
            uint32_t op_zpass =
                GET_MASK(control_2, NV_PGRAPH_CONTROL_2_STENCIL_OP_ZPASS);
            assert(op_fail < ARRAY_SIZE(pgraph_stencil_op_gl_map));
            assert(op_zfail < ARRAY_SIZE(pgraph_stencil_op_gl_map));
            assert(op_zpass < ARRAY_SIZE(pgraph_stencil_op_gl_map));
            draw_state_stencil_op(s, pgraph_stencil_op_gl_map[op_fail],
                                  pgraph_stencil_op_gl_map[op_zfail],
                                  pgraph_stencil_op_gl_map[op_zpass]);
        }
    }

    unsigned int vp_width = pg->surface_binding_dim.width,
                 vp_height = pg->surface_binding_dim.height;
    pgraph_apply_scaling_factor(pg, &vp_width, &vp_height);
    draw_state_viewport(s, 0, 0, vp_width, vp_height);

    /* Surface clip */
    /* FIXME: Consider moving to PSH w/ window clip */
    unsigned int xmin = pg->surface_shape.clip_x,
                 ymin = pg->surface_shape.clip_y;

    unsigned int scissor_width = pg->surface_shape.clip_width,
                 scissor_height = pg->surface_shape.clip_height;

    pgraph_apply_anti_aliasing_factor(pg, &xmin, &ymin);
    pgraph_apply_anti_aliasing_factor(pg, &scissor_width, &scissor_height);
    pgraph_apply_scaling_factor(pg, &xmin, &ymin);
    pgraph_apply_scaling_factor(pg, &scissor_width, &scissor_height);

    draw_state_scissor(s, xmin, ymin, scissor_width, scissor_height);

    s->valid = true;

    /*
     * draw_begin has now consumed these groups for this draw; the shader bind
     * above has already observed the shader-relevant ones. Leaving the bits
     * set would make every later draw look dirty.
     */
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_CONTROL_0);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_CONTROL_1);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_CONTROL_2);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_BLEND);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_BLENDCOLOR);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_SETUPRASTER);
    pgraph_clear_dirty_reg(pg, NV_PGRAPH_ANTIALIASING);

    /* Visibility testing */
    if (pg->zpass_pixel_count_enable) {
        pgraph_gl_begin_zpass_query(d);
    }
}

void pgraph_gl_draw_end(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    uint32_t control_0 = pgraph_reg_r(pg, NV_PGRAPH_CONTROL_0);
    bool mask_alpha = control_0 & NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
    bool mask_red = control_0 & NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE;
    bool mask_green = control_0 & NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;
    bool mask_blue = control_0 & NV_PGRAPH_CONTROL_0_BLUE_WRITE_ENABLE;
    bool color_write = mask_alpha || mask_red || mask_green || mask_blue;
    bool depth_test = control_0 & NV_PGRAPH_CONTROL_0_ZENABLE;
    bool stencil_test =
        pgraph_reg_r(pg, NV_PGRAPH_CONTROL_1) & NV_PGRAPH_CONTROL_1_STENCIL_TEST_ENABLE;
    bool is_nop_draw = !(color_write || depth_test || stencil_test);

    if (is_nop_draw) {
        // FIXME: Check PGRAPH register 0x880.
        // HW uses bit 11 in 0x880 to enable or disable a color/zeta limit
        // check that will raise an exception in the case that a draw should
        // modify the color and/or zeta buffer but the target(s) are masked
        // off. This check only seems to trigger during the fragment
        // processing, it is legal to attempt a draw that is entirely
        // clipped regardless of 0x880. See xemu#635 for context.
        NV2A_GL_DGROUP_END();
        return;
    }

    pgraph_gl_flush_draw(d);
    pgraph_vsh_carryover_update(pg);

    /* End of visibility testing */
    if (pg->zpass_pixel_count_enable) {
        nv2a_profile_inc_counter(NV2A_PROF_QUERY);
        glEndQuery(GL_SAMPLES_PASSED);
    }

    pg->draw_time++;
    if (r->color_binding && pgraph_color_write_enabled(pg)) {
        r->color_binding->draw_time = pg->draw_time;
    }
    if (r->zeta_binding && pgraph_zeta_write_enabled(pg)) {
        r->zeta_binding->draw_time = pg->draw_time;
    }

    pgraph_gl_set_surface_dirty(pg, color_write, depth_test || stencil_test);
    NV2A_GL_DGROUP_END();
}

void pgraph_gl_flush_draw(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (!(r->color_binding || r->zeta_binding)) {
        return;
    }
    assert(r->shader_binding);

    if (pg->draw_arrays_length) {
        NV2A_GL_DPRINTF(false, "Draw Arrays");
        nv2a_profile_inc_counter(NV2A_PROF_DRAW_ARRAYS);
        assert(pg->inline_elements_length == 0);
        assert(pg->inline_buffer_length == 0);
        assert(pg->inline_array_length == 0);

        unsigned int provoking_element =
            pg->draw_arrays_start[pg->draw_arrays_length - 1] +
            pg->draw_arrays_count[pg->draw_arrays_length - 1] - 1;
        pgraph_gl_bind_vertex_attributes(d, pg->draw_arrays_min_start,
                                      pg->draw_arrays_max_count - 1,
                                      false, 0, provoking_element);
        glMultiDrawArrays(r->shader_binding->gl_primitive_mode,
                          pg->draw_arrays_start,
                          pg->draw_arrays_count,
                          pg->draw_arrays_length);
    } else if (pg->inline_elements_length) {
        NV2A_GL_DPRINTF(false, "Inline Elements");
        nv2a_profile_inc_counter(NV2A_PROF_INLINE_ELEMENTS);
        assert(pg->inline_buffer_length == 0);
        assert(pg->inline_array_length == 0);

        uint32_t min_element = (uint32_t)-1;
        uint32_t max_element = 0;
        for (int i=0; i < pg->inline_elements_length; i++) {
            max_element = MAX(pg->inline_elements[i], max_element);
            min_element = MIN(pg->inline_elements[i], min_element);
        }

        pgraph_gl_bind_vertex_attributes(
                d, min_element, max_element, false, 0,
                pg->inline_elements[pg->inline_elements_length - 1]);

        VertexKey k;
        memset(&k, 0, sizeof(VertexKey));
        k.count = pg->inline_elements_length;
        k.gl_type = GL_UNSIGNED_INT;
        k.gl_normalize = GL_FALSE;
        k.stride = sizeof(uint32_t);
        uint64_t h = fast_hash((uint8_t*)pg->inline_elements,
                               pg->inline_elements_length * 4);

        LruNode *node = lru_lookup(&r->element_cache, h, &k);
        VertexLruNode *found = container_of(node, VertexLruNode, node);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, found->gl_buffer);
        if (!found->initialized) {
            nv2a_profile_inc_counter(NV2A_PROF_GEOM_BUFFER_UPDATE_4);
            glBufferData(GL_ELEMENT_ARRAY_BUFFER,
                         pg->inline_elements_length * 4,
                         pg->inline_elements, GL_STATIC_DRAW);
            found->initialized = true;
        } else {
            nv2a_profile_inc_counter(NV2A_PROF_GEOM_BUFFER_UPDATE_4_NOTDIRTY);
        }
        glDrawElements(r->shader_binding->gl_primitive_mode,
                       pg->inline_elements_length, GL_UNSIGNED_INT,
                       (void *)0);
    } else if (pg->inline_buffer_length) {
        NV2A_GL_DPRINTF(false, "Inline Buffer");
        nv2a_profile_inc_counter(NV2A_PROF_INLINE_BUFFERS);
        assert(pg->inline_array_length == 0);

        if (pg->compressed_attrs) {
            pg->compressed_attrs = 0;
            pgraph_gl_bind_shaders(pg);
        }

        for (int i = 0; i < NV2A_VERTEXSHADER_ATTRIBUTES; i++) {
            VertexAttribute *attr = &pg->vertex_attributes[i];
            if (attr->inline_buffer_populated) {
                nv2a_profile_inc_counter(NV2A_PROF_GEOM_BUFFER_UPDATE_3);
                glBindBuffer(GL_ARRAY_BUFFER, r->gl_inline_buffer[i]);
                glBufferData(GL_ARRAY_BUFFER,
                             pg->inline_buffer_length * sizeof(float) * 4,
                             attr->inline_buffer, GL_STREAM_DRAW);
                glVertexAttribPointer(i, 4, GL_FLOAT, GL_FALSE, 0, 0);
                glEnableVertexAttribArray(i);
                attr->inline_buffer_populated = false;
                memcpy(attr->inline_value,
                       attr->inline_buffer + (pg->inline_buffer_length - 1) * 4,
                       sizeof(attr->inline_value));
            } else {
                glDisableVertexAttribArray(i);
                glVertexAttrib4fv(i, attr->inline_value);
            }
        }

        glDrawArrays(r->shader_binding->gl_primitive_mode,
                     0, pg->inline_buffer_length);
    } else if (pg->inline_array_length) {
        NV2A_GL_DPRINTF(false, "Inline Array");
        nv2a_profile_inc_counter(NV2A_PROF_INLINE_ARRAYS);

        unsigned int index_count = pgraph_gl_bind_inline_array(d);
        glDrawArrays(r->shader_binding->gl_primitive_mode,
                     0, index_count);
    } else {
        NV2A_GL_DPRINTF(true, "EMPTY NV097_SET_BEGIN_END");
    }
}
