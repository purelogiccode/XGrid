//
// xemu core presentation
//
// Copyright (C) 2020-2022 Matt Borgerson
//
// This program is free software; you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation; either version 2 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program; if not, see <http://www.gnu.org/licenses/>.
//
// The core has no user interface. This file owns the only picture work the
// core still does on its own: the final blit, the presentation filters, the
// DAC palette and the colour/geometry adjustments, plus the screenshot and
// thumbnail readback. Menus, overlays and dialogs belong to the shell.
//
#include "qemu/osdep.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-notifications.h"
#include "ui/xemu-overlay.h"
#include "ui/xemu-present.hh"
#include "ui/xemu-widescreen.h"
#include "ui/xemu-input.h"
#include "../xgrid-core/display/xgrid-display.h"

extern "C" {
#include "hw/xbox/nv2a/nv2a.h"
}

#include <epoxy/gl.h>
#include <fpng.h>
#include <cmath>
#include <condition_variable>
#include <cstring>
#include <math.h>
#include <mutex>
#include <stdio.h>
#include <vector>

#include "../xgrid-core/display/xgrid-frame-capture.h"

typedef struct DecalShader_
{
    int flip;
    float scale;
    uint32_t time;
    GLuint prog, vao, vbo, ebo;
    GLint flipy_loc;
    GLint tex_loc;
    GLint scale_offset_loc;
    GLint tex_scale_offset_loc;
    GLint color_primary_loc;
    GLint color_secondary_loc;
    GLint color_fill_loc;
    GLint time_loc;
    GLint scale_loc;
    GLint present_filter_loc;
    GLint pass_loc;
    GLint frame_size_loc;
    GLint color_adjust_loc;
    GLint overscan_loc;
    GLint crop_loc;
    GLint fxaa_loc;
    GLint downsample_loc;
    GLint overlay_tex_loc;
    GLint overlay_rect_loc;
    GLint overlay_params_loc;
    GLint palette_loc[256];
} DecalShader;

static DecalShader *g_framebuffer_shader;

static void GetGeometry(bool *integer_scale, int *overscan);
static float GetDisplayAspectRatio(int width, int height);

/*
 * FSR 1.0 runs EASU into this full-size intermediate texture, then RCAS draws
 * the sharpened result to the real framebuffer. Both passes stay on the GPU.
 */
static GLuint g_fsr_fbo, g_fsr_tex;
static int g_fsr_width, g_fsr_height;
static bool g_fsr_unavailable;
static int g_fsr_filter_seen = -1;
static GLuint g_down_fbo, g_down_tex;
static int g_down_width, g_down_height;

class Fbo
{
public:
    static GLint vp[4];
    static GLint original_fbo;
    static bool blend;

    int w, h;
    GLuint fbo, tex;

    Fbo(int width, int height);
    ~Fbo();
    inline GLuint Texture() { return tex; }
    void Target();
    void Restore();
};

GLint Fbo::vp[4];
GLint Fbo::original_fbo;
bool Fbo::blend;

static void DeleteDecalShader(DecalShader *s)
{
    if (s == NULL) {
        return;
    }
    if (s->vbo) glDeleteBuffers(1, &s->vbo);
    if (s->ebo) glDeleteBuffers(1, &s->ebo);
    if (s->vao) glDeleteVertexArrays(1, &s->vao);
    if (s->prog) glDeleteProgram(s->prog);
    delete s;
}

static GLint GetCurrentFbo()
{
    GLint fbo;
    glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, (GLint*)&fbo);
    return fbo;
}

Fbo::Fbo(int width, int height)
{
    w = width;
    h = height;

    // Allocate the texture
    glGenTextures(1, &tex);
    glBindTexture(GL_TEXTURE_2D, tex);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_BORDER);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_BORDER);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, w, h, 0, GL_RGBA,
                 GL_UNSIGNED_BYTE, NULL);

    GLint original = GetCurrentFbo();

    // Allocate the framebuffer object
    glGenFramebuffers(1, &fbo);
    glBindFramebuffer(GL_FRAMEBUFFER, fbo);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D,
                           tex, 0);
    GLenum DrawBuffers[1] = { GL_COLOR_ATTACHMENT0 };
    glDrawBuffers(1, DrawBuffers);

    glBindFramebuffer(GL_FRAMEBUFFER, original);
}

Fbo::~Fbo()
{
    glDeleteTextures(1, &tex);
    glDeleteFramebuffers(1, &fbo);
}

void Fbo::Target()
{
    glGetIntegerv(GL_VIEWPORT, vp);

    original_fbo = GetCurrentFbo();
    blend = glIsEnabled(GL_BLEND);
    if (!blend) {
        glEnable(GL_BLEND);
    }
    glBindFramebuffer(GL_FRAMEBUFFER, fbo);
    glViewport(0, 0, w, h);
    glClearColor(0, 0, 0, 0);
    glClear(GL_COLOR_BUFFER_BIT);
}

void Fbo::Restore()
{
    if (!blend) {
        glDisable(GL_BLEND);
    }

    // Restore default framebuffer, viewport, blending function
    glBindFramebuffer(GL_FRAMEBUFFER, original_fbo);
    glViewport(vp[0], vp[1], vp[2], vp[3]);
    glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
}
static GLuint Shader(GLenum type, const char *src)
{
    char err_buf[512];
    GLuint shader = glCreateShader(type);
    assert(shader && "Failed to create shader");

    glShaderSource(shader, 1, &src, NULL);
    glCompileShader(shader);

    GLint status;
    glGetShaderiv(shader, GL_COMPILE_STATUS, &status);
    if (status != GL_TRUE) {
        glGetShaderInfoLog(shader, sizeof(err_buf), NULL, err_buf);
        fprintf(stderr,
                "Shader compilation failed: %s\n\n"
                "[Shader Source]\n"
                "%s\n",
                err_buf, src);
        assert(0);
    }

    return shader;
}

static DecalShader *NewDecalShader(void)
{
    // Allocate shader wrapper object
    DecalShader *s = new DecalShader;
    s->flip = 0;
    s->scale = 1.4;
    s->time = 0;

    const char *vert_src = R"(
#version 150 core
uniform bool in_FlipY;
uniform vec4 in_ScaleOffset;
uniform vec4 in_TexScaleOffset;
in vec2 in_Position;
in vec2 in_Texcoord;
out vec2 Texcoord;
void main() {
    vec2 t = in_Texcoord;
    if (in_FlipY) t.y = 1-t.y;
    Texcoord = t*in_TexScaleOffset.xy + in_TexScaleOffset.zw;
    gl_Position = vec4(in_Position*in_ScaleOffset.xy+in_ScaleOffset.zw, 0.0, 1.0);
}
)";
    GLuint vert = Shader(GL_VERTEX_SHADER, vert_src);
    assert(vert != 0);

    //     const char *image_frag_src = R"(
    // #version 150 core
    // uniform sampler2D tex;
    // in  vec2 Texcoord;
    // out vec4 out_Color;
    // void main() {
    //     out_Color.rgba = texture(tex, Texcoord);
    // }
    // )";

    const char *image_gamma_frag_src = R"(
#version 400 core
uniform sampler2D tex;
uniform sampler2D overlay_tex;
uniform uint palette[256];
uniform int in_PresentFilter;
uniform int in_Pass;
uniform vec2 in_FrameSize;
uniform vec4 in_ColorAdjust;
uniform float in_Overscan;
uniform vec4 in_Crop;
uniform float in_Fxaa;
uniform vec4 in_Downsample;
uniform vec4 in_OverlayRect;
uniform vec4 in_OverlayParams;
in  vec2 Texcoord;
out vec4 out_Color;

const int FILTER_NEAREST = 0;
const int FILTER_BILINEAR = 1;
const int FILTER_SCANLINE = 2;
const int FILTER_CRT = 3;
const int FILTER_SHARP_BILINEAR = 4;
const int FILTER_CRT_CURVED = 5;
const int FILTER_BICUBIC = 6;
const int FILTER_LANCZOS = 7;
const int FILTER_SCALE2X = 8;
const int FILTER_CRT_SLOT = 9;
const int FILTER_CRT_SHADOW = 10;
const int FILTER_CAS = 11;
const int FILTER_FSR = 12;
const float PI = 3.14159265358979323846;

float gamma_ch(int ch, float col)
{
    float clamped = clamp(col, 0.0, 1.0);
    return float(bitfieldExtract(palette[uint(clamped * 255.0)], ch*8, 8)) / 255.0;
}

vec4 gamma(vec4 col)
{
    return vec4(gamma_ch(0, col.r), gamma_ch(1, col.g), gamma_ch(2, col.b), col.a);
}

/*
 * User colour adjustments run after the DAC palette, so they change the
 * displayed picture without touching guest colour output. Values arrive
 * normalised from the shell: brightness/contrast/saturation are -1..1 and
 * gamma is 0.5..3.0.
 */
vec3 adjust_color(vec3 col)
{
    float brightness = in_ColorAdjust.x;
    float contrast = 1.0 + in_ColorAdjust.y;
    float saturation = 1.0 + in_ColorAdjust.z;
    float display_gamma = max(in_ColorAdjust.w, 0.01);

    col = pow(max(col, vec3(0.0)), vec3(1.0 / display_gamma));
    col = (col - 0.5) * contrast + 0.5 + brightness;
    float luma = dot(col, vec3(0.2126, 0.7152, 0.0722));
    col = mix(vec3(luma), col, saturation);
    return clamp(col, 0.0, 1.0);
}

vec2 crop_uv(vec2 uv)
{
    vec2 lo = vec2(in_Crop.x, in_Crop.z);
    vec2 hi = vec2(1.0 - in_Crop.y, 1.0 - in_Crop.w);
    float border = max(-in_Overscan, 0.0);
    float inner = max(1.0 - 2.0 * border, 1.0e-4);
    vec2 t = (uv - vec2(border)) / inner;
    if (in_Overscan > 0.0) {
        t = mix(vec2(in_Overscan), vec2(1.0 - in_Overscan), uv);
    }
    return lo + (hi - lo) * t;
}

bool outside_border(vec2 uv)
{
    if (in_Overscan >= 0.0) {
        return false;
    }
    float border = -in_Overscan;
    return any(lessThan(uv, vec2(border))) ||
           any(greaterThanEqual(uv, vec2(1.0 - border)));
}

/*
 * GPU box filter for downsampling: every target pixel averages the source
 * pixels its footprint covers, weighted by the covered area.
 */
vec3 downsample_box_mean()
{
    vec2 size = in_FrameSize;
    vec2 span = clamp(in_Downsample.xy, vec2(1.0), vec2(8.0));
    vec2 lo = Texcoord * size - 0.5 * span;
    vec2 hi = lo + span;
    ivec2 i0 = ivec2(floor(lo));
    ivec2 i1 = ivec2(ceil(hi)) - ivec2(1);
    ivec2 last = ivec2(size) - ivec2(1);
    vec3 sum = vec3(0.0);
    float weights = 0.0;

    for (int y = max(i0.y, 0); y <= min(i1.y, last.y); ++y) {
        float wy = min(hi.y, float(y + 1)) - max(lo.y, float(y));
        if (wy <= 0.0) {
            continue;
        }
        for (int x = max(i0.x, 0); x <= min(i1.x, last.x); ++x) {
            float wx = min(hi.x, float(x + 1)) - max(lo.x, float(x));
            if (wx <= 0.0) {
                continue;
            }
            float w = wx * wy;
            sum += texelFetch(tex, ivec2(x, y), 0).rgb * w;
            weights += w;
        }
    }

    if (weights <= 0.0) {
        ivec2 center = clamp(ivec2(floor(Texcoord * size)), ivec2(0), last);
        return texelFetch(tex, center, 0).rgb;
    }
    return sum / weights;
}

float edge_luma(vec3 c)
{
    return dot(c, vec3(0.2126, 0.7152, 0.0722));
}

vec2 clamp_uv(vec2 uv);

/*
 * Edge-directed anti-aliasing: find the local luma gradient and blend a
 * little across it where the neighbourhood has real contrast. Flat areas and
 * already-smooth filtering stay untouched. This is an original XGrid shader
 * pass, not a port of a GPL-3.0 FXAA implementation.
 */
vec3 fxaa_filter(vec2 uv, vec3 center)
{
    vec2 size = in_FrameSize;
    ivec2 last = ivec2(size) - ivec2(1);
    ivec2 p = clamp(ivec2(floor(uv * size)), ivec2(0), last);
    vec3 nw = gamma(texelFetch(tex, clamp(p + ivec2(-1, -1), ivec2(0), last), 0)).rgb;
    vec3 n  = gamma(texelFetch(tex, clamp(p + ivec2( 0, -1), ivec2(0), last), 0)).rgb;
    vec3 ne = gamma(texelFetch(tex, clamp(p + ivec2( 1, -1), ivec2(0), last), 0)).rgb;
    vec3 w  = gamma(texelFetch(tex, clamp(p + ivec2(-1,  0), ivec2(0), last), 0)).rgb;
    vec3 e  = gamma(texelFetch(tex, clamp(p + ivec2( 1,  0), ivec2(0), last), 0)).rgb;
    vec3 sw = gamma(texelFetch(tex, clamp(p + ivec2(-1,  1), ivec2(0), last), 0)).rgb;
    vec3 s  = gamma(texelFetch(tex, clamp(p + ivec2( 0,  1), ivec2(0), last), 0)).rgb;
    vec3 se = gamma(texelFetch(tex, clamp(p + ivec2( 1,  1), ivec2(0), last), 0)).rgb;

    float lm = edge_luma(center);
    float lnw = edge_luma(nw), ln = edge_luma(n), lne = edge_luma(ne);
    float lw = edge_luma(w), le = edge_luma(e);
    float lsw = edge_luma(sw), ls = edge_luma(s), lse = edge_luma(se);
    float lmin = min(lm, min(min(min(lnw, ln), min(lne, lw)),
                             min(min(le, lsw), min(ls, lse))));
    float lmax = max(lm, max(max(max(lnw, ln), max(lne, lw)),
                             max(max(le, lsw), max(ls, lse))));
    float range = lmax - lmin;
    if (range < 0.035) {
        return center;
    }

    float gx = (lne + 2.0 * le + lse) - (lnw + 2.0 * lw + lsw);
    float gy = (lsw + 2.0 * ls + lse) - (lnw + 2.0 * ln + lne);
    float grad = length(vec2(gx, gy));
    if (grad < 0.06) {
        return center;
    }

    vec2 dir = vec2(gx, gy) / grad;
    vec3 a = gamma(texture(tex, clamp_uv(uv + dir * (0.75 / size)))).rgb;
    vec3 b = gamma(texture(tex, clamp_uv(uv - dir * (0.75 / size)))).rgb;
    vec3 blurred = (center * 2.0 + a + b) * 0.25;
    float strength = clamp(range * 1.2, 0.0, 0.42);
    return mix(center, blurred, strength);
}

vec2 clamp_uv(vec2 uv)
{
    vec2 half_texel = vec2(0.5) / in_FrameSize;
    return clamp(uv, half_texel, vec2(1.0) - half_texel);
}

/*
 * Sharp bilinear: keep a crisp transition at source-pixel boundaries while
 * retaining a little bilinear smoothing inside each source pixel. This is a
 * single texture fetch, so it costs about the same as bilinear.
 */
vec2 sharp_bilinear_uv(vec2 uv)
{
    vec2 texel = uv * in_FrameSize;
    vec2 center = floor(texel) + 0.5;
    vec2 offset = clamp((texel - center) * 1.5, vec2(-0.5), vec2(0.5));
    return clamp_uv((center + offset) / in_FrameSize);
}

float bicubic_weight(float x)
{
    x = abs(x);
    if (x <= 1.0) {
        return (1.5 * x - 2.5) * x * x + 1.0;
    }
    if (x < 2.0) {
        return ((-0.5 * x + 2.5) * x - 4.0) * x + 2.0;
    }
    return 0.0;
}

float lanczos_weight(float x)
{
    const float a = 2.0;
    x = abs(x);
    if (x < 0.0001) {
        return 1.0;
    }
    if (x >= a) {
        return 0.0;
    }
    float px = PI * x;
    return a * sin(px) * sin(px / a) / (px * px);
}

/*
 * Four-tap separable scaling for the optional high-quality filters. The
 * filters are GPU-only: every tap is a texture fetch and the weighted sum is
 * computed in the fragment shader. No part of the picture reaches the CPU.
 */
vec4 sample_scaled(vec2 uv, int mode)
{
    vec2 pos = uv * in_FrameSize - 0.5;
    vec2 base = floor(pos);
    vec2 fraction = pos - base;
    vec4 sum = vec4(0.0);
    float total = 0.0;

    for (int y = 0; y < 4; ++y) {
        float dy = fraction.y - float(y - 1);
        float wy = mode == FILTER_BICUBIC ? bicubic_weight(dy) : lanczos_weight(dy);
        for (int x = 0; x < 4; ++x) {
            float dx = fraction.x - float(x - 1);
            float wx = mode == FILTER_BICUBIC ? bicubic_weight(dx) : lanczos_weight(dx);
            float weight = wx * wy;
            vec2 sample_uv = (base + vec2(float(x - 1), float(y - 1)) + 0.5) / in_FrameSize;
            sum += texture(tex, clamp_uv(sample_uv)) * weight;
            total += weight;
        }
    }

    return total > 0.0 ? sum / total : texture(tex, clamp_uv(uv));
}

/*
 * Fetch the texel at an integer source-pixel coordinate. The +0.5 selects the
 * texel center; the edge clamp keeps out-of-range neighbours stable.
 */
vec4 texel4(vec2 p)
{
    return texture(tex, clamp_uv((p + 0.5) / in_FrameSize));
}

/*
 * Scale2x/EPX: choose one of the four sub-pixels from the 3x3 neighbourhood.
 * All comparisons use the raw source colour; gamma is applied afterwards.
 */
vec4 scale2x_filter(vec2 uv)
{
    vec2 pos = uv * in_FrameSize - 0.5;
    vec2 base = floor(pos);
    vec2 fraction = pos - base;

    vec4 b = texel4(base + vec2( 0.0, -1.0));
    vec4 d = texel4(base + vec2(-1.0,  0.0));
    vec4 e = texel4(base);
    vec4 f = texel4(base + vec2( 1.0,  0.0));
    vec4 h = texel4(base + vec2( 0.0,  1.0));

    bool left = fraction.x < 0.5;
    bool bottom = fraction.y < 0.5;
    bool split = any(notEqual(b.rgb, h.rgb)) && any(notEqual(d.rgb, f.rgb));

    if (!split) {
        return e;
    }

    if (left && bottom) {
        return any(notEqual(d.rgb, b.rgb)) ? e : d;
    }
    if (!left && bottom) {
        return any(notEqual(b.rgb, f.rgb)) ? e : f;
    }
    if (left && !bottom) {
        return any(notEqual(d.rgb, h.rgb)) ? e : d;
    }
    return any(notEqual(h.rgb, f.rgb)) ? e : f;
}

/*
 * Contrast-adaptive sharpening: a five-tap high-pass limited to the local
 * neighbourhood so edges gain definition without bright or dark halos.
 */
vec3 cas_filter(vec2 uv)
{
    vec2 texel = 1.0 / in_FrameSize;
    vec3 center = gamma(texture(tex, uv)).rgb;
    vec3 north = gamma(texture(tex, clamp_uv(uv + vec2(0.0, texel.y)))).rgb;
    vec3 south = gamma(texture(tex, clamp_uv(uv - vec2(0.0, texel.y)))).rgb;
    vec3 east = gamma(texture(tex, clamp_uv(uv + vec2(texel.x, 0.0)))).rgb;
    vec3 west = gamma(texture(tex, clamp_uv(uv - vec2(texel.x, 0.0)))).rgb;

    vec3 low = min(min(north, south), min(east, west));
    vec3 high = max(max(north, south), max(east, west));
    vec3 blur = (north + south + east + west) * 0.25;
    vec3 sharpened = center + (center - blur) * 0.35;
    return clamp(sharpened, low, high);
}

/*
 * CRT phosphor masks. The aperture grille is vertical RGB stripes, the slot
 * mask staggers the stripes every other row, and the shadow mask uses a
 * diagonal RGB dot pattern.
 */
vec3 crt_mask(vec2 uv, int mask_mode)
{
    ivec2 p = ivec2(uv * in_FrameSize);
    int column;

    if (mask_mode == FILTER_CRT_SLOT) {
        column = (p.x + ((p.y & 1) * 2)) % 3;
    } else if (mask_mode == FILTER_CRT_SHADOW) {
        column = (p.x + p.y * 2) % 3;
    } else {
        column = p.x % 3;
    }

    if (column == 0) {
        return vec3(1.0, 1.0, 0.82);
    }
    if (column == 1) {
        return vec3(1.0, 0.82, 1.0);
    }
    return vec3(0.82, 1.0, 1.0);
}

/*
 * FSR 1.0 EASU/RCAS, adapted from AMD FidelityFX Super Resolution 1.0
 * (Copyright (c) 2021 Advanced Micro Devices, Inc., MIT license).
 * See THIRD_PARTY_NOTICES.md and xemu-patches/0027-ui-more-gpu-filters.patch.
 *
 * EASU: edge-adaptive spatial upsampling. The 12 source taps are fetched
 * directly, gamma corrected through the DAC palette, and combined with a
 * directional approximation of the Lanczos-2 kernel. The result is limited to
 * the four nearest source texels to suppress ringing.
 */
vec3 easu_texel(vec2 p)
{
    return gamma(texel4(p)).rgb;
}

void easu_set(inout vec2 dir, inout float len, vec2 fraction,
              bool s, bool t, bool u, bool v,
              float la, float lb, float lc, float ld, float le)
{
    float w = 0.0;
    if (s) {
        w = (1.0 - fraction.x) * (1.0 - fraction.y);
    } else if (t) {
        w = fraction.x * (1.0 - fraction.y);
    } else if (u) {
        w = (1.0 - fraction.x) * fraction.y;
    } else if (v) {
        w = fraction.x * fraction.y;
    }

    float dc = ld - lc;
    float cb = lc - lb;
    float lenX = max(abs(dc), abs(cb));
    lenX = lenX > 0.0 ? 1.0 / lenX : 0.0;
    float dirX = ld - lb;
    dir.x += dirX * w;
    lenX = clamp(abs(dirX) * lenX, 0.0, 1.0);
    len += lenX * lenX * w;

    float ec = le - lc;
    float ca = lc - la;
    float lenY = max(abs(ec), abs(ca));
    lenY = lenY > 0.0 ? 1.0 / lenY : 0.0;
    float dirY = le - la;
    dir.y += dirY * w;
    lenY = clamp(abs(dirY) * lenY, 0.0, 1.0);
    len += lenY * lenY * w;
}

void easu_tap(inout vec3 accum, inout float weight, vec2 off, vec2 dir,
              vec2 len, float lobe, float clip_point, vec3 color)
{
    vec2 v;
    v.x = off.x * dir.x + off.y * dir.y;
    v.y = off.x * (-dir.y) + off.y * dir.x;
    v *= len;

    float d2 = min(dot(v, v), clip_point);
    float wB = (2.0 / 5.0) * d2 - 1.0;
    float wA = lobe * d2 - 1.0;
    wB *= wB;
    wA *= wA;
    wB = (25.0 / 16.0) * wB - (25.0 / 16.0 - 1.0);
    float w = wB * wA;
    accum += color * w;
    weight += w;
}

vec3 fsr_easu(vec2 uv)
{
    vec2 pp = uv * in_FrameSize - 0.5;
    vec2 fp = floor(pp);
    vec2 fraction = pp - fp;

    vec3 b = easu_texel(fp + vec2( 0.0, -1.0));
    vec3 c = easu_texel(fp + vec2( 1.0, -1.0));
    vec3 e = easu_texel(fp + vec2(-1.0,  0.0));
    vec3 f = easu_texel(fp);
    vec3 g = easu_texel(fp + vec2( 1.0,  0.0));
    vec3 h = easu_texel(fp + vec2( 2.0,  0.0));
    vec3 i = easu_texel(fp + vec2(-1.0,  1.0));
    vec3 j = easu_texel(fp + vec2( 0.0,  1.0));
    vec3 k = easu_texel(fp + vec2( 1.0,  1.0));
    vec3 l = easu_texel(fp + vec2( 2.0,  1.0));
    vec3 n = easu_texel(fp + vec2( 0.0,  2.0));
    vec3 o = easu_texel(fp + vec2( 1.0,  2.0));

    float bL = dot(b, vec3(0.5, 1.0, 0.5));
    float cL = dot(c, vec3(0.5, 1.0, 0.5));
    float eL = dot(e, vec3(0.5, 1.0, 0.5));
    float fL = dot(f, vec3(0.5, 1.0, 0.5));
    float gL = dot(g, vec3(0.5, 1.0, 0.5));
    float hL = dot(h, vec3(0.5, 1.0, 0.5));
    float iL = dot(i, vec3(0.5, 1.0, 0.5));
    float jL = dot(j, vec3(0.5, 1.0, 0.5));
    float kL = dot(k, vec3(0.5, 1.0, 0.5));
    float lL = dot(l, vec3(0.5, 1.0, 0.5));
    float nL = dot(n, vec3(0.5, 1.0, 0.5));
    float oL = dot(o, vec3(0.5, 1.0, 0.5));

    vec2 dir = vec2(0.0);
    float len = 0.0;
    easu_set(dir, len, fraction, true,  false, false, false, bL, eL, fL, gL, jL);
    easu_set(dir, len, fraction, false, true,  false, false, cL, fL, gL, hL, kL);
    easu_set(dir, len, fraction, false, false, true,  false, fL, iL, jL, kL, nL);
    easu_set(dir, len, fraction, false, false, false, true,  gL, jL, kL, lL, oL);

    float dirR = dot(dir, dir);
    vec2 dirN = dirR < 1.0 / 32768.0
        ? vec2(1.0, 0.0)
        : dir * inversesqrt(dirR);
    len *= 0.5;
    len *= len;
    float stretch = dot(dirN, dirN) / max(abs(dirN.x), abs(dirN.y));
    vec2 len2 = vec2(1.0 + (stretch - 1.0) * len, 1.0 - 0.5 * len);
    float lobe = 0.5 + ((0.25 - 0.04) - 0.5) * len;
    float clip_point = 1.0 / lobe;

    vec3 min4 = min(min(f, g), min(j, k));
    vec3 max4 = max(max(f, g), max(j, k));
    vec3 accum = vec3(0.0);
    float weight = 0.0;

    easu_tap(accum, weight, vec2( 0.0, -1.0) - fraction, dirN, len2, lobe, clip_point, b);
    easu_tap(accum, weight, vec2( 1.0, -1.0) - fraction, dirN, len2, lobe, clip_point, c);
    easu_tap(accum, weight, vec2(-1.0,  1.0) - fraction, dirN, len2, lobe, clip_point, i);
    easu_tap(accum, weight, vec2( 0.0,  1.0) - fraction, dirN, len2, lobe, clip_point, j);
    easu_tap(accum, weight, vec2( 0.0,  0.0) - fraction, dirN, len2, lobe, clip_point, f);
    easu_tap(accum, weight, vec2(-1.0,  0.0) - fraction, dirN, len2, lobe, clip_point, e);
    easu_tap(accum, weight, vec2( 1.0,  1.0) - fraction, dirN, len2, lobe, clip_point, k);
    easu_tap(accum, weight, vec2( 2.0,  1.0) - fraction, dirN, len2, lobe, clip_point, l);
    easu_tap(accum, weight, vec2( 2.0,  0.0) - fraction, dirN, len2, lobe, clip_point, h);
    easu_tap(accum, weight, vec2( 1.0,  0.0) - fraction, dirN, len2, lobe, clip_point, g);
    easu_tap(accum, weight, vec2( 1.0,  2.0) - fraction, dirN, len2, lobe, clip_point, o);
    easu_tap(accum, weight, vec2( 0.0,  2.0) - fraction, dirN, len2, lobe, clip_point, n);

    if (weight <= 0.0) {
        return f;
    }
    return clamp(accum / weight, min4, max4);
}

/*
 * FSR 1.0 RCAS: robust contrast-adaptive sharpening. It runs as a second GPU
 * pass over the EASU result; no picture data leaves the core.
 */
vec3 fsr_rcas(vec2 uv)
{
    vec2 texel = 1.0 / in_FrameSize;
    vec3 b = texture(tex, clamp_uv(uv + vec2( 0.0,  texel.y))).rgb;
    vec3 d = texture(tex, clamp_uv(uv + vec2(-texel.x, 0.0))).rgb;
    vec3 e = texture(tex, uv).rgb;
    vec3 f = texture(tex, clamp_uv(uv + vec2( texel.x, 0.0))).rgb;
    vec3 h = texture(tex, clamp_uv(uv + vec2( 0.0, -texel.y))).rgb;

    vec3 mn4 = min(min(b, d), min(f, h));
    vec3 mx4 = max(max(b, d), max(f, h));
    vec3 hitMin = min(mn4, e) / max(4.0 * mx4, vec3(1.0e-6));
    vec3 hitMax = (1.0 - max(mx4, e)) / min(4.0 * mn4 - 4.0, vec3(-1.0e-6));
    vec3 lobeRGB = max(-hitMin, hitMax);
    float lobe = max(-0.1875, min(max(max(lobeRGB.r, lobeRGB.g), lobeRGB.b), 0.0)) * 0.87;
    float rcpL = 1.0 / (4.0 * lobe + 1.0);
    return clamp((lobe * (b + d + f + h) + e) * rcpL, 0.0, 1.0);
}

vec2 curve_uv(vec2 uv)
{
    vec2 centered = uv * 2.0 - 1.0;
    float radius = dot(centered, centered);
    centered *= 1.0 + 0.05 * radius;
    return centered * 0.5 + 0.5;
}

vec4 present_filter(vec4 col, vec2 uv)
{
    if (in_PresentFilter == FILTER_SCANLINE) {
        int y = int(uv.y * in_FrameSize.y);
        if ((y & 1) != 0) {
            col.rgb *= 0.6;
        }
    }

    /*
     * The CRT profiles use a smooth beam rather than a hard every-other-row
     * cut, then apply an aperture-grille, slot or shadow-mask column pattern.
     * They are still a few ALU operations and one texture fetch per fragment.
     */
    if (in_PresentFilter == FILTER_CRT || in_PresentFilter == FILTER_CRT_CURVED
        || in_PresentFilter == FILTER_CRT_SLOT
        || in_PresentFilter == FILTER_CRT_SHADOW) {
        float beam = fract(uv.y * in_FrameSize.y);
        col.rgb *= 0.72 + 0.28 * sin(PI * beam);
        col.rgb *= crt_mask(uv, in_PresentFilter);

        if (in_PresentFilter == FILTER_CRT_CURVED) {
            vec2 centered = uv * 2.0 - 1.0;
            float radius = dot(centered, centered);
            col.rgb *= 1.0 - 0.18 * smoothstep(0.35, 1.45, radius);
        }
    }

    return col;
}

/*
 * The overlay is a small RGBA panel the core rasterises. It is composited in
 * framebuffer space after the picture and every presentation filter, so the
 * filters never touch it and it cannot end up in a screenshot.
 */
vec4 apply_overlay(vec4 col)
{
    if (in_OverlayParams.z < 0.5) {
        return col;
    }

    vec2 p = vec2(gl_FragCoord.x, in_OverlayParams.y - gl_FragCoord.y);
    vec2 uv = (p - in_OverlayRect.xy) / in_OverlayRect.zw;
    if (uv.x < 0.0 || uv.x >= 1.0 || uv.y < 0.0 || uv.y >= 1.0) {
        return col;
    }

    vec4 overlay = texture(overlay_tex, uv);
    return vec4(mix(col.rgb, overlay.rgb, overlay.a), col.a);
}

void main()
{
    int filter_mode = in_PresentFilter;
    vec2 viewport_uv = Texcoord;

    if (in_Downsample.z > 0.5) {
        out_Color = vec4(downsample_box_mean(), 1.0);
        return;
    }

    /*
     * FSR pass 1 samples the intermediate EASU texture, which already covers
     * the cropped source region, so it must not crop a second time.
     */
    bool apply_crop = filter_mode != FILTER_FSR || in_Pass != 0;
    bool outside = apply_crop && outside_border(viewport_uv);
    vec2 uv = apply_crop ? crop_uv(viewport_uv) : viewport_uv;

    if (outside) {
        out_Color = apply_overlay(vec4(0.0, 0.0, 0.0, 1.0));
        return;
    }

    if (filter_mode == FILTER_FSR) {
        vec4 color = in_Pass == 1
            ? vec4(adjust_color(fsr_rcas(uv)), 1.0)
            : vec4(fsr_easu(uv), 1.0);
        out_Color = in_Pass == 1 ? apply_overlay(color) : color;
        return;
    }

    if (filter_mode == FILTER_CRT_CURVED) {
        uv = curve_uv(uv);
        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
            out_Color = apply_overlay(vec4(0.0, 0.0, 0.0, 1.0));
            return;
        }
    }

    if (filter_mode == FILTER_CAS) {
        vec3 color = cas_filter(uv);
        if (in_Fxaa > 0.5) {
            color = fxaa_filter(uv, color);
        }
        out_Color = apply_overlay(vec4(adjust_color(color), 1.0));
        return;
    }

    vec4 source;
    if (filter_mode == FILTER_SHARP_BILINEAR) {
        source = texture(tex, sharp_bilinear_uv(uv));
    } else if (filter_mode == FILTER_SCALE2X) {
        source = scale2x_filter(uv);
    } else if (filter_mode == FILTER_BICUBIC || filter_mode == FILTER_LANCZOS) {
        source = sample_scaled(uv, filter_mode);
    } else {
        source = texture(tex, uv);
    }

    vec3 color = gamma(source).rgb;
    if (in_Fxaa > 0.5) {
        color = fxaa_filter(uv, color);
    }
    out_Color =
        apply_overlay(present_filter(
            vec4(adjust_color(color), source.a), uv));
}
)";

    const char *frag_src = image_gamma_frag_src;
    GLuint frag = Shader(GL_FRAGMENT_SHADER, frag_src);
    assert(frag != 0);

    // Link vertex and fragment shaders
    s->prog = glCreateProgram();
    glAttachShader(s->prog, vert);
    glAttachShader(s->prog, frag);
    glBindFragDataLocation(s->prog, 0, "out_Color");
    glLinkProgram(s->prog);
    glUseProgram(s->prog);

    // Flag shaders for deletion when program is deleted
    glDeleteShader(vert);
    glDeleteShader(frag);

    s->flipy_loc = glGetUniformLocation(s->prog, "in_FlipY");
    s->scale_offset_loc = glGetUniformLocation(s->prog, "in_ScaleOffset");
    s->tex_scale_offset_loc =
        glGetUniformLocation(s->prog, "in_TexScaleOffset");
    s->tex_loc = glGetUniformLocation(s->prog, "tex");
    s->color_primary_loc = glGetUniformLocation(s->prog, "in_ColorPrimary");
    s->color_secondary_loc = glGetUniformLocation(s->prog, "in_ColorSecondary");
    s->color_fill_loc = glGetUniformLocation(s->prog, "in_ColorFill");
    s->time_loc = glGetUniformLocation(s->prog, "iTime");
    s->scale_loc = glGetUniformLocation(s->prog, "scale");
    s->present_filter_loc = glGetUniformLocation(s->prog, "in_PresentFilter");
    s->pass_loc = glGetUniformLocation(s->prog, "in_Pass");
    s->frame_size_loc = glGetUniformLocation(s->prog, "in_FrameSize");
    s->color_adjust_loc = glGetUniformLocation(s->prog, "in_ColorAdjust");
    s->overscan_loc = glGetUniformLocation(s->prog, "in_Overscan");
    s->crop_loc = glGetUniformLocation(s->prog, "in_Crop");
    s->fxaa_loc = glGetUniformLocation(s->prog, "in_Fxaa");
    s->downsample_loc = glGetUniformLocation(s->prog, "in_Downsample");
    s->overlay_tex_loc = glGetUniformLocation(s->prog, "overlay_tex");
    s->overlay_rect_loc = glGetUniformLocation(s->prog, "in_OverlayRect");
    s->overlay_params_loc = glGetUniformLocation(s->prog, "in_OverlayParams");
    for (int i = 0; i < 256; i++) {
        char name[64];
        snprintf(name, sizeof(name), "palette[%d]", i);
        s->palette_loc[i] = glGetUniformLocation(s->prog, name);
    }

    const GLfloat verts[6][4] = {
        //  x      y      s      t
        { -1.0f, -1.0f,  0.0f,  0.0f }, // BL
        { -1.0f,  1.0f,  0.0f,  1.0f }, // TL
        {  1.0f,  1.0f,  1.0f,  1.0f }, // TR
        {  1.0f, -1.0f,  1.0f,  0.0f }, // BR
    };
    const GLint indicies[] = { 0, 1, 2, 3 };

    glGenVertexArrays(1, &s->vao);
    glBindVertexArray(s->vao);

    glGenBuffers(1, &s->vbo);
    glBindBuffer(GL_ARRAY_BUFFER, s->vbo);
    glBufferData(GL_ARRAY_BUFFER, sizeof(verts), verts,  GL_STATIC_COPY);

    glGenBuffers(1, &s->ebo);
    glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, s->ebo);
    glBufferData(GL_ELEMENT_ARRAY_BUFFER, sizeof(indicies), indicies, GL_STATIC_DRAW);

    GLint loc = glGetAttribLocation(s->prog, "in_Position");
    if (loc >= 0) {
        glVertexAttribPointer(loc, 2, GL_FLOAT, GL_FALSE, 4*sizeof(GLfloat), (void*)0);
        glEnableVertexAttribArray(loc);
    }

    loc = glGetAttribLocation(s->prog, "in_Texcoord");
    if (loc >= 0) {
        glVertexAttribPointer(loc, 2, GL_FLOAT, GL_FALSE, 4*sizeof(GLfloat), (void*)(2*sizeof(GLfloat)));
        glEnableVertexAttribArray(loc);
    }

    return s;
}
void ScaleDimensions(int src_width, int src_height, int max_width, int max_height, int *out_width, int *out_height)
{
    float w_ratio = (float)max_width/(float)max_height;
    float t_ratio = (float)src_width/(float)src_height;

    if (w_ratio >= t_ratio) {
        *out_width = (float)max_width * t_ratio/w_ratio;
        *out_height = max_height;
    } else {
        *out_width = max_width;
        *out_height = (float)max_height * w_ratio/t_ratio;
    }
}

void xemu_present_scale(int src_width, int src_height, int window_width,
                        int window_height, float scale[2])
{
    int tw = src_width;
    int th = src_height;

    // Calculate scaling factors
    int fit_mode;
    __atomic_load(&g_config.display.ui.fit, &fit_mode, __ATOMIC_RELAXED);
    if (fit_mode == CONFIG_DISPLAY_UI_FIT_STRETCH) {
        // Stretch to fit
        scale[0] = 1.0;
        scale[1] = 1.0;
    } else if (fit_mode == CONFIG_DISPLAY_UI_FIT_CENTER) {
        // Centered
        float t_ratio = GetDisplayAspectRatio(tw, th);
        scale[0] = t_ratio*(float)th/(float)window_width;
        scale[1] = (float)th/(float)window_height;
    } else {
        float t_ratio = GetDisplayAspectRatio(tw, th);
        float w_ratio = (float)window_width/(float)window_height;
        if (w_ratio >= t_ratio) {
            scale[0] = t_ratio/w_ratio;
            scale[1] = 1.0;
        } else {
            scale[0] = 1.0;
            scale[1] = w_ratio/t_ratio;
        }
    }

    /*
     * Integer scaling uses the largest whole multiple of the aspect-corrected
     * picture that fits. It deliberately overrides the fit mode: the picture
     * is centred with black borders instead of being stretched. The normal
     * fractional scale is kept when the window is smaller than one multiple.
     */
    bool integer_scale;
    GetGeometry(&integer_scale, NULL);
    if (integer_scale && tw > 0 && th > 0) {
        float t_ratio = GetDisplayAspectRatio(tw, th);
        float logical_w = t_ratio * (float)th;
        float fit = fminf((float)window_width / logical_w,
                          (float)window_height / (float)th);
        int multiple = (int)floorf(fit);
        if (multiple >= 1) {
            scale[0] = logical_w * (float)multiple / (float)window_width;
            scale[1] = (float)(th * multiple) / (float)window_height;
        }
    }
}

static bool EnsureTarget(GLuint *fbo_out, GLuint *tex_out, int *width_out,
                         int *height_out, int width, int height)
{
    if (*fbo_out != 0 && *width_out == width && *height_out == height) {
        return true;
    }

    /*
     * Keep the caller's bindings intact. When the target cannot be created the
     * normal single-pass present path still has to sample the source texture.
     */
    GLint previous_fbo = GetCurrentFbo();
    GLint previous_texture = 0;
    glGetIntegerv(GL_TEXTURE_BINDING_2D, &previous_texture);

    if (*tex_out != 0) {
        glDeleteTextures(1, tex_out);
        *tex_out = 0;
    }
    if (*fbo_out != 0) {
        glDeleteFramebuffers(1, fbo_out);
        *fbo_out = 0;
    }
    *width_out = 0;
    *height_out = 0;

    glGenTextures(1, tex_out);
    glBindTexture(GL_TEXTURE_2D, *tex_out);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, width, height, 0, GL_RGBA,
                 GL_UNSIGNED_BYTE, NULL);

    glGenFramebuffers(1, fbo_out);
    glBindFramebuffer(GL_FRAMEBUFFER, *fbo_out);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
                           GL_TEXTURE_2D, *tex_out, 0);
    GLenum draw_buffers[1] = { GL_COLOR_ATTACHMENT0 };
    glDrawBuffers(1, draw_buffers);

    bool complete = *tex_out != 0 && *fbo_out != 0 &&
                    glCheckFramebufferStatus(GL_FRAMEBUFFER) ==
                        GL_FRAMEBUFFER_COMPLETE;

    glBindFramebuffer(GL_FRAMEBUFFER, previous_fbo);
    glBindTexture(GL_TEXTURE_2D, (GLuint)previous_texture);

    if (!complete) {
        if (*fbo_out != 0) {
            glDeleteFramebuffers(1, fbo_out);
            *fbo_out = 0;
        }
        if (*tex_out != 0) {
            glDeleteTextures(1, tex_out);
            *tex_out = 0;
        }
        return false;
    }

    *width_out = width;
    *height_out = height;
    return true;
}

static bool EnsureFsrTarget(int width, int height)
{
    return EnsureTarget(&g_fsr_fbo, &g_fsr_tex, &g_fsr_width, &g_fsr_height,
                        width, height);
}

static bool EnsureDownsampleTarget(int width, int height)
{
    return EnsureTarget(&g_down_fbo, &g_down_tex, &g_down_width,
                        &g_down_height, width, height);
}

static int ClampPictureValue(int value, int minimum, int maximum)
{
    return value < minimum ? minimum : value > maximum ? maximum : value;
}

static void GetColorAdjust(float values[4])
{
    int brightness = 0;
    int contrast = 0;
    int saturation = 0;
    int gamma = 100;

    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);

    values[0] = ClampPictureValue(brightness, XGRID_COLOR_MIN,
                                  XGRID_COLOR_MAX) / 100.0f;
    values[1] = ClampPictureValue(contrast, XGRID_COLOR_MIN,
                                  XGRID_COLOR_MAX) / 100.0f;
    values[2] = ClampPictureValue(saturation, XGRID_COLOR_MIN,
                                  XGRID_COLOR_MAX) / 100.0f;
    values[3] = ClampPictureValue(gamma, XGRID_GAMMA_MIN,
                                  XGRID_GAMMA_MAX) / 100.0f;
}

static void GetGeometry(bool *integer_scale, int *overscan)
{
    int integer = 0;
    int amount = 0;

    xgrid_present_geometry(&integer, &amount);

    if (integer_scale != NULL) {
        *integer_scale = integer != 0;
    }
    if (overscan != NULL) {
        *overscan = ClampPictureValue(amount, XGRID_OVERSCAN_MIN,
                                      XGRID_OVERSCAN_MAX);
    }
}

static void GetCrop(int crop[4])
{
    xgrid_present_crop(&crop[0], &crop[1], &crop[2], &crop[3]);
    crop[0] = ClampPictureValue(crop[0], 0, XGRID_CROP_HORIZONTAL_MAX);
    crop[1] = ClampPictureValue(crop[1], 0, XGRID_CROP_HORIZONTAL_MAX);
    crop[2] = ClampPictureValue(crop[2], 0, XGRID_CROP_VERTICAL_MAX);
    crop[3] = ClampPictureValue(crop[3], 0, XGRID_CROP_VERTICAL_MAX);
}

static GLuint g_overlay_texture;
static uint32_t g_overlay_texture_serial;
static bool g_overlay_offscreen;

/* A unit the guest renderer never uses (nv2a binds stages 0..3). */
#define XEMU_OVERLAY_TEXTURE_UNIT 7

/*
 * Uploads the overlay panel when its content changed. The panel is a plain
 * RGBA texture sampled in framebuffer space by the present shader. The active
 * texture unit and the unit's binding are restored so the guest renderer's
 * cached texture state is untouched.
 */
static bool OverlayPrepare(int width, int height, int picture_width,
                           int picture_height, XemuOverlayFrame *frame)
{
    if (g_overlay_offscreen) {
        return false;
    }

    if (!xemu_overlay_frame(width, height, picture_width, picture_height, frame)) {
        return false;
    }

    if (g_overlay_texture == 0) {
        glGenTextures(1, &g_overlay_texture);
        g_overlay_texture_serial = 0;
    }

    GLint previous_unit = GL_TEXTURE0;
    GLint previous_binding = 0;
    glGetIntegerv(GL_ACTIVE_TEXTURE, &previous_unit);
    glActiveTexture(GL_TEXTURE0 + XEMU_OVERLAY_TEXTURE_UNIT);
    glGetIntegerv(GL_TEXTURE_BINDING_2D, &previous_binding);
    glBindTexture(GL_TEXTURE_2D, g_overlay_texture);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

    if (g_overlay_texture_serial != frame->serial) {
        GLint previous_alignment = 4;
        GLint previous_row_length = 0;
        glGetIntegerv(GL_UNPACK_ALIGNMENT, &previous_alignment);
        glGetIntegerv(GL_UNPACK_ROW_LENGTH, &previous_row_length);
        glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
        glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, frame->width, frame->height,
                     0, GL_RGBA, GL_UNSIGNED_BYTE, frame->pixels);
        glPixelStorei(GL_UNPACK_ALIGNMENT, previous_alignment);
        glPixelStorei(GL_UNPACK_ROW_LENGTH, previous_row_length);
        g_overlay_texture_serial = frame->serial;
    }

    glActiveTexture(previous_unit);
    return true;
}

static void OverlayUniforms(DecalShader *s, bool enabled,
                            const XemuOverlayFrame *frame, int width,
                            int height, const float scale[2])
{
    if (s->overlay_tex_loc >= 0) {
        glUniform1i(s->overlay_tex_loc, XEMU_OVERLAY_TEXTURE_UNIT);
    }

    if (!enabled) {
        if (s->overlay_params_loc >= 0) {
            glUniform4f(s->overlay_params_loc, 0.0f, 0.0f, 0.0f, 0.0f);
        }
        return;
    }

    /*
     * The picture quad is centred in the window and smaller than it when the
     * aspect-fit scale has pillarboxes. gl_FragCoord is in window pixels, so
     * move the panel with the picture instead of anchoring it to the window.
     */
    float image_x = (width - width * scale[0]) * 0.5f;
    float image_y = (height - height * scale[1]) * 0.5f;
    if (image_x < 0.0f) {
        image_x = 0.0f;
    }
    if (image_y < 0.0f) {
        image_y = 0.0f;
    }
    if (s->overlay_rect_loc >= 0) {
        glUniform4f(s->overlay_rect_loc, image_x + frame->x,
                    image_y + frame->y, (float)frame->width,
                    (float)frame->height);
    }
    if (s->overlay_params_loc >= 0) {
        glUniform4f(s->overlay_params_loc, (float)width, (float)height, 1.0f,
                    0.0f);
    }
}

static void SetPresentTextureParameters(int filter)
{
    switch (filter) {
    case XGRID_FILTER_BILINEAR:
    case XGRID_FILTER_SHARP_BILINEAR:
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        break;
    default:
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        break;
    }

    /*
     * The display texture defaults to GL_REPEAT. A guest that renders fewer
     * rows than its declared VGA height, or an interlace/line-offset change,
     * can push the bottom sample outside 0..1 and wrap in stale rows. Clamp
     * instead: a presentation edge may repeat the last valid row, but it can
     * never sample the opposite edge of the frame.
     */
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
}

static void RenderFramebuffer(GLint tex, int width, int height, bool flip, float scale[2])
{
    if (g_framebuffer_shader == NULL) {
        return;
    }

    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, tex);

    /*
     * The shell selects the presentation filter. A standalone launch has no
     * selection (-1) and keeps the core's configured filter method.
     */
    int filter = xgrid_present_filter();

    if (filter < 0) {
        filter = XGRID_FILTER_BILINEAR;
    }
    if (filter != g_fsr_filter_seen) {
        g_fsr_filter_seen = filter;
        g_fsr_unavailable = false;
    }

    SetPresentTextureParameters(filter);

    int tw, th;
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_WIDTH, &tw);
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_HEIGHT, &th);

    DecalShader *s = g_framebuffer_shader;
    s->flip = flip;
    glUseProgram(s->prog);
    glBindVertexArray(s->vao);
    glUniform1i(s->tex_loc, 0);
    glUniform1i(s->present_filter_loc, filter);

    XemuOverlayFrame overlay_frame;
    int picture_width = (int)std::lround(width * scale[0]);
    int picture_height = (int)std::lround(height * scale[1]);
    bool has_overlay = OverlayPrepare(width, height, picture_width,
                                      picture_height, &overlay_frame);
    OverlayUniforms(s, false, &overlay_frame, width, height, scale);

    float color_adjust[4];
    GetColorAdjust(color_adjust);
    if (s->color_adjust_loc >= 0) {
        glUniform4f(s->color_adjust_loc, color_adjust[0], color_adjust[1],
                    color_adjust[2], color_adjust[3]);
    }

    int overscan;
    GetGeometry(NULL, &overscan);
    if (s->overscan_loc >= 0) {
        glUniform1f(s->overscan_loc, overscan / 100.0f);
    }

    int crop[4];
    GetCrop(crop);
    if (s->crop_loc >= 0) {
        glUniform4f(s->crop_loc, crop[0] / 640.0f, crop[1] / 640.0f,
                    crop[2] / 480.0f, crop[3] / 480.0f);
    }
    if (s->fxaa_loc >= 0) {
        glUniform1f(s->fxaa_loc, xgrid_present_fxaa() ? 1.0f : 0.0f);
    }
    if (s->downsample_loc >= 0) {
        glUniform4f(s->downsample_loc, 0.0f, 0.0f, 0.0f, 0.0f);
    }

    const uint8_t *palette = nv2a_get_dac_palette();
    for (int i = 0; i < 256; i++) {
        uint32_t e = (palette[i * 3 + 2] << 16) | (palette[i * 3 + 1] << 8) |
                     palette[i * 3];
        glUniform1ui(s->palette_loc[i], e);
    }

    glDisable(GL_SCISSOR_TEST);
    glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
    glClearColor(0, 0, 0, 1);
    glClear(GL_COLOR_BUFFER_BIT);

    if (nv2a_get_screen_off()) {
        return;
    }

    int source_tex = (int)tex;
    int source_width = tw;
    int source_height = th;

    /*
     * Downsampling averages the internal frame into a console-resolution
     * target (times 1, 2 or 4) before the normal presentation filters run.
     * The box average uses full texel fetches in the shader; nothing reaches
     * the CPU.
     */
    int downsample = xgrid_present_downsample();
    bool use_downsample = false;
    int down_width = tw;
    int down_height = th;
    if (downsample > 0) {
        int target_width = 640 * downsample;
        int target_height = 480 * downsample;
        down_width = std::min(tw, target_width);
        down_height = std::min(th, target_height);
        use_downsample = down_width < tw || down_height < th;
    }
    if (use_downsample) {
        static bool down_unavailable;
        static int down_failed_factor = -1;
        if (down_failed_factor != downsample) {
            down_failed_factor = downsample;
            down_unavailable = false;
        }
        if (!down_unavailable &&
            !EnsureDownsampleTarget(down_width, down_height)) {
            down_unavailable = true;
            fprintf(stderr,
                    "xgrid: downsampling target is unavailable; presenting "
                    "the source resolution\n");
        }
        if (!down_unavailable) {
            glBindTexture(GL_TEXTURE_2D, (GLuint)source_tex);
            GLint original_fbo = GetCurrentFbo();
            glBindFramebuffer(GL_FRAMEBUFFER, g_down_fbo);
            glViewport(0, 0, down_width, down_height);
            glClearColor(0, 0, 0, 1);
            glClear(GL_COLOR_BUFFER_BIT);
            glUniform1i(s->flipy_loc, 0);
            glUniform4f(s->scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
            glUniform4f(s->tex_scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
            glUniform1i(s->present_filter_loc, filter);
            glUniform1i(s->pass_loc, 0);
            glUniform2f(s->frame_size_loc, (float)tw, (float)th);
            glUniform4f(s->downsample_loc, (float)tw / (float)down_width,
                        (float)th / (float)down_height, 1.0f, 0.0f);
            OverlayUniforms(s, false, &overlay_frame, width, height, scale);
            glDrawElements(GL_TRIANGLE_FAN, 4, GL_UNSIGNED_INT, NULL);

            glBindFramebuffer(GL_FRAMEBUFFER, original_fbo);
            glViewport(0, 0, width, height);
            glUniform4f(s->downsample_loc, 0.0f, 0.0f, 0.0f, 0.0f);
            source_tex = (int)g_down_tex;
            source_width = down_width;
            source_height = down_height;
            glBindTexture(GL_TEXTURE_2D, (GLuint)source_tex);
            SetPresentTextureParameters(filter);
        }
    }

    if (filter == XGRID_FILTER_FSR) {
        int vp_w = (int)(width * scale[0] + 0.5f);
        int vp_h = (int)(height * scale[1] + 0.5f);
        if (vp_w < 1) {
            vp_w = 1;
        }
        if (vp_h < 1) {
            vp_h = 1;
        }

        if (!g_fsr_unavailable && !EnsureFsrTarget(vp_w, vp_h)) {
            g_fsr_unavailable = true;
            fprintf(stderr,
                    "xgrid: FSR target is unavailable; presenting with "
                    "nearest\n");
            xemu_queue_notification_warning(
                "FSR is unavailable; presenting with nearest scaling.");
        }

        /*
         * An unavailable intermediate target must never leave a black window.
         * Present the source with the ordinary single-pass path instead.
         */
        if (g_fsr_unavailable) {
            filter = XGRID_FILTER_NEAREST;
            glUniform1i(s->present_filter_loc, filter);
            SetPresentTextureParameters(filter);
        } else {
            glBindTexture(GL_TEXTURE_2D, (GLuint)source_tex);

            GLint original_fbo = GetCurrentFbo();

            // EASU: upscale the source into the intermediate texture.
            glBindFramebuffer(GL_FRAMEBUFFER, g_fsr_fbo);
            glViewport(0, 0, vp_w, vp_h);
            glClearColor(0, 0, 0, 1);
            glClear(GL_COLOR_BUFFER_BIT);
            glUniform1i(s->flipy_loc, 0);
            glUniform4f(s->scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
            glUniform4f(s->tex_scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
            glUniform1i(s->present_filter_loc, filter);
            glUniform1i(s->pass_loc, 0);
            glUniform2f(s->frame_size_loc, (float)source_width,
                        (float)source_height);
            glUniform4f(s->downsample_loc, 0.0f, 0.0f, 0.0f, 0.0f);
            OverlayUniforms(s, false, &overlay_frame, width, height, scale);
            glDrawElements(GL_TRIANGLE_FAN, 4, GL_UNSIGNED_INT, NULL);

            // RCAS: sharpen the EASU result while presenting it.
            glBindFramebuffer(GL_FRAMEBUFFER, original_fbo);
            glViewport(0, 0, width, height);
            glActiveTexture(GL_TEXTURE0);
            glBindTexture(GL_TEXTURE_2D, g_fsr_tex);
            glUniform1i(s->flipy_loc, s->flip);
            glUniform4f(s->scale_offset_loc, scale[0], scale[1], 0.0f, 0.0f);
            glUniform4f(s->tex_scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
            glUniform1i(s->present_filter_loc, filter);
            glUniform1i(s->pass_loc, 1);
            glUniform2f(s->frame_size_loc, (float)vp_w, (float)vp_h);
            glUniform4f(s->downsample_loc, 0.0f, 0.0f, 0.0f, 0.0f);
            OverlayUniforms(s, has_overlay, &overlay_frame, width, height,
                            scale);
            glDrawElements(GL_TRIANGLE_FAN, 4, GL_UNSIGNED_INT, NULL);
            return;
        }
    }

    glBindTexture(GL_TEXTURE_2D, (GLuint)source_tex);
    SetPresentTextureParameters(filter);
    glViewport(0, 0, width, height);
    glUniform1i(s->flipy_loc, s->flip);
    glUniform4f(s->scale_offset_loc, scale[0], scale[1], 0.0f, 0.0f);
    glUniform4f(s->tex_scale_offset_loc, 1.0f, 1.0f, 0.0f, 0.0f);
    glUniform1i(s->present_filter_loc, filter);
    glUniform1i(s->pass_loc, 0);
    glUniform2f(s->frame_size_loc, (float)source_width,
                (float)source_height);
    glUniform4f(s->downsample_loc, 0.0f, 0.0f, 0.0f, 0.0f);
    OverlayUniforms(s, has_overlay, &overlay_frame, width, height, scale);
    glDrawElements(GL_TRIANGLE_FAN, 4, GL_UNSIGNED_INT, NULL);
}

static float GetDisplayAspectRatio(int width, int height)
{
    float ratio;
    int crop[4];
    int aspect_ratio;

    __atomic_load(&g_config.display.ui.aspect_ratio, &aspect_ratio,
                  __ATOMIC_RELAXED);
    switch (aspect_ratio) {
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_NATIVE:
        ratio = (float)width / (float)height;
        break;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_16X9:
        ratio = 16.0f / 9.0f;
        break;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_4X3:
        ratio = 4.0f / 3.0f;
        break;
    case CONFIG_DISPLAY_UI_ASPECT_RATIO_AUTO:
    default:
        ratio = xemu_get_widescreen() ? 16.0f / 9.0f : 4.0f / 3.0f;
        break;
    }

    GetCrop(crop);
    float horizontal = 640.0f - (float)(crop[0] + crop[1]);
    float vertical = 480.0f - (float)(crop[2] + crop[3]);
    if (horizontal > 0.0f && vertical > 0.0f) {
        ratio *= (horizontal / 640.0f) * (480.0f / vertical);
    }
    return ratio;
}

static void RenderFramebuffer(GLint tex, int width, int height, bool flip)
{
    int tw, th;
    float scale[2];

    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, tex);
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_WIDTH, &tw);
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_HEIGHT, &th);

    xemu_present_scale(tw, th, width, height, scale);

    /*
     * Only the on-screen presentation publishes the picture's viewport for
     * pointer aiming. The capture readbacks call the scaled RenderFramebuffer
     * overload directly so a screenshot or recording does not overwrite the
     * letterboxed/pillarboxed picture rectangle with the captured frame.
     */
    if (width > 0 && height > 0) {
        float vp_w = width * scale[0];
        float vp_h = height * scale[1];
        xemu_input_set_display_viewport((width - vp_w) / (2.0f * width),
                                        (height - vp_h) / (2.0f * height),
                                        vp_w / width, vp_h / height);
    }

    RenderFramebuffer(tex, width, height, flip, scale);
}

static Fbo *g_capture_target;
static GLuint g_capture_pbo[2];
static size_t g_capture_pbo_size;
static unsigned int g_capture_pbo_next;

/*
 * Reuses one capture framebuffer and two pixel-pack buffers for screenshots,
 * thumbnails and recording. The pack buffer moves the readback off the client
 * path; the map waits for this capture, so the returned pixels still describe
 * the frame that was just rendered.
 */
static void EnsureCaptureTarget(int width, int height)
{
    if (g_capture_target != nullptr && g_capture_target->w == width &&
        g_capture_target->h == height) {
        return;
    }

    delete g_capture_target;
    g_capture_target = new Fbo(width, height);
}

static GLuint EnsureCapturePbo(size_t size)
{
    if (g_capture_pbo[0] == 0) {
        glGenBuffers(G_N_ELEMENTS(g_capture_pbo), g_capture_pbo);
    }
    if (g_capture_pbo_size != size) {
        GLint previous = 0;
        glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, &previous);
        for (size_t i = 0; i < G_N_ELEMENTS(g_capture_pbo); i++) {
            glBindBuffer(GL_PIXEL_PACK_BUFFER, g_capture_pbo[i]);
            glBufferData(GL_PIXEL_PACK_BUFFER, (GLsizeiptr)size, nullptr,
                         GL_STREAM_READ);
        }
        glBindBuffer(GL_PIXEL_PACK_BUFFER, (GLuint)previous);
        g_capture_pbo_size = size;
    }

    GLuint pbo = g_capture_pbo[g_capture_pbo_next];
    g_capture_pbo_next = (g_capture_pbo_next + 1) % G_N_ELEMENTS(g_capture_pbo);
    return pbo;
}

static bool GetCaptureDimensions(GLuint tex, int max_width, int max_height,
                                 int *out_width, int *out_height)
{
    int width, height;

    if (tex == 0) {
        return false;
    }

    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, tex);
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_WIDTH, &width);
    glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_HEIGHT, &height);
    if (width <= 0 || height <= 0) {
        return false;
    }

    width = height * GetDisplayAspectRatio(width, height);

    if (!max_width) max_width = width;
    if (!max_height) max_height = height;
    ScaleDimensions(width, height, max_width, max_height, &width, &height);
    if (width <= 0 || height <= 0) {
        return false;
    }

    *out_width = width;
    *out_height = height;
    return true;
}

static void RenderFramebufferToCapturePbo(GLuint tex, bool flip, int width,
                                          int height, GLuint pbo)
{
    EnsureCaptureTarget(width, height);
    g_capture_target->Target();
    bool blend = glIsEnabled(GL_BLEND);
    if (blend) glDisable(GL_BLEND);
    float scale[2] = {1.0, 1.0};
    /*
     * Offscreen renders serve screenshots, thumbnails and recording. The
     * overlay is a presentation feature, so it must not appear in them.
     */
    g_overlay_offscreen = true;
    RenderFramebuffer(tex, width, height, !flip, scale);
    g_overlay_offscreen = false;
    if (blend) glEnable(GL_BLEND);
    glPixelStorei(GL_PACK_ROW_LENGTH, width);
    glPixelStorei(GL_PACK_IMAGE_HEIGHT, height);
    glPixelStorei(GL_PACK_ALIGNMENT, 1);

    GLint previous_pbo = 0;
    glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, &previous_pbo);
    glBindBuffer(GL_PIXEL_PACK_BUFFER, pbo);
    glReadPixels(0, 0, width, height, GL_RGB, GL_UNSIGNED_BYTE, nullptr);
    glBindBuffer(GL_PIXEL_PACK_BUFFER, (GLuint)previous_pbo);
    g_capture_target->Restore();
}

bool RenderFramebufferToRgb(GLuint tex, bool flip, std::vector<uint8_t> &rgb,
                            int *out_width, int *out_height, int max_width,
                            int max_height)
{
    int width, height;

    if (!GetCaptureDimensions(tex, max_width, max_height, &width, &height)) {
        return false;
    }

    rgb.resize((size_t)width * (size_t)height * 3);

    GLuint pbo = EnsureCapturePbo(rgb.size());
    GLint previous_pbo = 0;
    glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, &previous_pbo);
    RenderFramebufferToCapturePbo(tex, flip, width, height, pbo);
    glBindBuffer(GL_PIXEL_PACK_BUFFER, pbo);
    void *mapped = glMapBufferRange(GL_PIXEL_PACK_BUFFER, 0,
                                    (GLsizeiptr)rgb.size(), GL_MAP_READ_BIT);
    bool read_ok = mapped != nullptr;
    if (read_ok) {
        memcpy(rgb.data(), mapped, rgb.size());
        glUnmapBuffer(GL_PIXEL_PACK_BUFFER);
    }
    glBindBuffer(GL_PIXEL_PACK_BUFFER, (GLuint)previous_pbo);

    if (!read_ok) {
        return false;
    }

    if (out_width) {
        *out_width = width;
    }
    if (out_height) {
        *out_height = height;
    }
    return true;
}

#define XEMU_GL_CAPTURE_SLOTS 3u

struct GlCaptureSlot {
    GLuint pbo = 0;
    GLsizeiptr pbo_size = 0;
    GLsync fence = nullptr;
    uint8_t *rgb = nullptr;
    size_t rgb_size = 0;
    int width = 0;
    int height = 0;
    bool pending = false;
    bool leased = false;
    bool ready = false;
    bool failed = false;
    bool discard = false;
};

static GlCaptureSlot g_gl_capture_slots[XEMU_GL_CAPTURE_SLOTS];
static std::mutex g_gl_capture_mutex;
static std::condition_variable g_gl_capture_cv;
static bool g_gl_capture_available;

static const uint8_t *GlCaptureAcquire(void *opaque)
{
    GlCaptureSlot *slot = static_cast<GlCaptureSlot *>(opaque);

    std::unique_lock<std::mutex> lock(g_gl_capture_mutex);
    g_gl_capture_cv.wait(lock, [&] {
        return slot->ready || !g_gl_capture_available;
    });
    if (!g_gl_capture_available || !slot->ready || slot->failed) {
        return nullptr;
    }
    return slot->rgb;
}

static void GlCaptureRelease(void *opaque)
{
    GlCaptureSlot *slot = static_cast<GlCaptureSlot *>(opaque);

    {
        std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
        slot->leased = false;
        slot->ready = false;
        slot->failed = false;
        if (slot->pending) {
            slot->discard = true;
        }
    }
    g_gl_capture_cv.notify_all();
}

extern "C" void xemu_present_capture_poll(void)
{
    if (!g_gl_capture_available) {
        return;
    }

    for (size_t i = 0; i < G_N_ELEMENTS(g_gl_capture_slots); i++) {
        GlCaptureSlot *slot = &g_gl_capture_slots[i];

        if (!slot->pending || slot->fence == nullptr) {
            continue;
        }

        GLenum status = glClientWaitSync(slot->fence, 0, 0);
        if (status != GL_ALREADY_SIGNALED &&
            status != GL_CONDITION_SATISFIED && status != GL_WAIT_FAILED) {
            continue;
        }

        bool failed_wait = status == GL_WAIT_FAILED;
        glDeleteSync(slot->fence);
        slot->fence = nullptr;

        bool harvest = false;
        int width = slot->width;
        int height = slot->height;
        {
            std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
            if (slot->leased && !slot->discard) {
                harvest = true;
            } else {
                slot->pending = false;
                slot->discard = false;
            }
        }
        if (!harvest) {
            g_gl_capture_cv.notify_all();
            continue;
        }

        size_t size = (size_t)width * (size_t)height * 3u;
        bool ok = !failed_wait && slot->rgb != nullptr &&
                  slot->rgb_size >= size;
        if (ok) {
            GLint previous = 0;
            glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, &previous);
            glBindBuffer(GL_PIXEL_PACK_BUFFER, slot->pbo);
            void *mapped = glMapBufferRange(
                GL_PIXEL_PACK_BUFFER, 0, (GLsizeiptr)size, GL_MAP_READ_BIT);
            if (mapped != nullptr) {
                memcpy(slot->rgb, mapped, size);
                glUnmapBuffer(GL_PIXEL_PACK_BUFFER);
            } else {
                ok = false;
            }
            glBindBuffer(GL_PIXEL_PACK_BUFFER, (GLuint)previous);
        }

        {
            std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
            slot->pending = false;
            if (slot->leased) {
                slot->ready = true;
                slot->failed = !ok;
            } else {
                slot->discard = false;
            }
        }
        g_gl_capture_cv.notify_all();
    }
}

extern "C" bool xemu_present_capture(GLuint tex, bool flip,
                                     struct XGridFrameCapture *capture,
                                     int *width, int *height)
{
    int capture_width = 0;
    int capture_height = 0;
    GlCaptureSlot *slot = nullptr;

    if (capture == nullptr || width == nullptr || height == nullptr) {
        return false;
    }
    *width = 0;
    *height = 0;
    xgrid_frame_capture_init(capture);
    if (!g_gl_capture_available ||
        !GetCaptureDimensions(tex, 0, 0, &capture_width, &capture_height)) {
        return false;
    }

    size_t size = (size_t)capture_width * (size_t)capture_height * 3u;

    for (size_t i = 0; i < G_N_ELEMENTS(g_gl_capture_slots); i++) {
        GlCaptureSlot *candidate = &g_gl_capture_slots[i];

        if (candidate->pending || candidate->fence != nullptr) {
            continue;
        }
        std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
        if (!candidate->leased) {
            candidate->leased = true;
            slot = candidate;
            break;
        }
    }
    if (slot == nullptr) {
        return false;
    }

    if (slot->rgb_size < size) {
        uint8_t *grown = static_cast<uint8_t *>(g_try_realloc(slot->rgb, size));
        if (grown == nullptr) {
            std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
            slot->leased = false;
            return false;
        }
        slot->rgb = grown;
        slot->rgb_size = size;
    }

    if (slot->pbo == 0) {
        glGenBuffers(1, &slot->pbo);
    }
    if (slot->pbo == 0) {
        std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
        slot->leased = false;
        return false;
    }
    if (slot->pbo_size < (GLsizeiptr)size) {
        GLint previous = 0;
        glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, &previous);
        glBindBuffer(GL_PIXEL_PACK_BUFFER, slot->pbo);
        glBufferData(GL_PIXEL_PACK_BUFFER, (GLsizeiptr)size, nullptr,
                     GL_STREAM_READ);
        glBindBuffer(GL_PIXEL_PACK_BUFFER, (GLuint)previous);
        slot->pbo_size = (GLsizeiptr)size;
    }

    RenderFramebufferToCapturePbo(tex, flip, capture_width, capture_height,
                                 slot->pbo);
    GLsync fence = glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (fence == nullptr) {
        std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
        slot->leased = false;
        return false;
    }
    glFlush();

    slot->fence = fence;
    slot->width = capture_width;
    slot->height = capture_height;
    {
        std::lock_guard<std::mutex> lock(g_gl_capture_mutex);
        slot->pending = true;
        slot->ready = false;
        slot->failed = false;
        slot->discard = false;
    }

    capture->opaque = slot;
    capture->acquire = GlCaptureAcquire;
    capture->release = GlCaptureRelease;
    *width = capture_width;
    *height = capture_height;
    return true;
}

static void GlCaptureCleanup(void)
{
    {
        std::unique_lock<std::mutex> lock(g_gl_capture_mutex);
        g_gl_capture_available = false;
        g_gl_capture_cv.notify_all();
        g_gl_capture_cv.wait(lock, [] {
            for (size_t i = 0; i < G_N_ELEMENTS(g_gl_capture_slots); i++) {
                if (g_gl_capture_slots[i].leased) {
                    return false;
                }
            }
            return true;
        });
    }

    for (size_t i = 0; i < G_N_ELEMENTS(g_gl_capture_slots); i++) {
        GlCaptureSlot *slot = &g_gl_capture_slots[i];

        if (slot->fence != nullptr) {
            glDeleteSync(slot->fence);
        }
        if (slot->pbo != 0) {
            glDeleteBuffers(1, &slot->pbo);
        }
        g_free(slot->rgb);
        slot->fence = nullptr;
        slot->pbo = 0;
        slot->pbo_size = 0;
        slot->rgb = nullptr;
        slot->rgb_size = 0;
        slot->width = 0;
        slot->height = 0;
        slot->pending = false;
        slot->leased = false;
        slot->ready = false;
        slot->failed = false;
        slot->discard = false;
    }
}

extern "C" uint8_t *xemu_present_read_rgb(GLuint tex, bool flip, int *width,
                                           int *height)
{
    std::vector<uint8_t> rgb;
    int w = 0;
    int h = 0;

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (!RenderFramebufferToRgb(tex, flip, rgb, &w, &h, 0, 0)) {
        return nullptr;
    }

    uint8_t *result = static_cast<uint8_t *>(g_malloc(rgb.size()));
    memcpy(result, rgb.data(), rgb.size());
    if (width != nullptr) {
        *width = w;
    }
    if (height != nullptr) {
        *height = h;
    }
    return result;
}

bool RenderFramebufferToPng(GLuint tex, bool flip, std::vector<uint8_t> &png, int max_width, int max_height)
{
    int width = 0, height = 0;
    std::vector<uint8_t> pixels;

    if (!RenderFramebufferToRgb(tex, flip, pixels, &width, &height, max_width,
                                max_height)) {
        return false;
    }

    return fpng::fpng_encode_image_to_memory(pixels.data(), width, height, 3, png);
}

static void WriteScreenshotPng(std::vector<uint8_t> &png)
{
    char fname[128];

    time_t t = time(NULL);
    struct tm tm_buf;
    struct tm *tmp;
#ifdef _WIN32
    tmp = localtime_s(&tm_buf, &t) == 0 ? &tm_buf : nullptr;
#else
    tmp = localtime_r(&t, &tm_buf);
#endif
    if (tmp) {
        strftime(fname, sizeof(fname), "xemu-%Y-%m-%d-%H-%M-%S.png", tmp);
    } else {
        strcpy(fname, "xemu.png");
    }

    const char *output_dir = g_config.general.screenshot_dir;
    if (!strlen(output_dir)) {
        output_dir = ".";
    }
    /* A core-window capture must not depend on the shell creating the folder. */
    (void)g_mkdir_with_parents(output_dir, 0755);
    // FIXME: Check for existing path
    char *path = g_strdup_printf("%s/%s", output_dir, fname);
    FILE *fd = qemu_fopen(path, "wb");
    if (fd == NULL) {
        xemu_queue_error_message(g_strdup_printf("Failed to open %s for writing",
                                                 path));
        g_free(path);
        return;
    }

    if (fwrite(png.data(), png.size(), 1, fd) != 1) {
        xemu_queue_error_message(g_strdup_printf("Failed to write %s", path));
    } else {
        char *msg = g_strdup_printf("Screenshot Saved: %s", fname);
        xemu_queue_notification(msg);
        free(msg);
    }
    fclose(fd);
    g_free(path);
}

void SaveScreenshot(GLuint tex, bool flip)
{
    std::vector<uint8_t> png;

    if (!RenderFramebufferToPng(tex, flip, png)) {
        xemu_queue_error_message("Failed to encode PNG image");
        return;
    }

    WriteScreenshotPng(png);
}

void xemu_present_save_rgb(const uint8_t *rgba, int width, int height)
{
    std::vector<uint8_t> rgb;

    if (rgba == NULL || width <= 0 || height <= 0) {
        return;
    }

    rgb.resize((size_t)width * (size_t)height * 3);
    for (size_t i = 0, pixels = (size_t)width * (size_t)height; i < pixels;
         i++) {
        rgb[i * 3 + 0] = rgba[i * 4 + 0];
        rgb[i * 3 + 1] = rgba[i * 4 + 1];
        rgb[i * 3 + 2] = rgba[i * 4 + 2];
    }

    std::vector<uint8_t> png;
    if (!fpng::fpng_encode_image_to_memory(rgb.data(), width, height, 3, png)) {
        xemu_queue_error_message("Failed to encode PNG image");
        return;
    }

    WriteScreenshotPng(png);
}

void xemu_present_init(void)
{
    g_gl_capture_available = true;
    g_framebuffer_shader = NewDecalShader();
}

void xemu_present_cleanup(void)
{
    GlCaptureCleanup();
    if (g_fsr_tex) {
        glDeleteTextures(1, &g_fsr_tex);
        g_fsr_tex = 0;
    }
    if (g_fsr_fbo) {
        glDeleteFramebuffers(1, &g_fsr_fbo);
        g_fsr_fbo = 0;
    }
    if (g_down_tex) {
        glDeleteTextures(1, &g_down_tex);
        g_down_tex = 0;
    }
    if (g_down_fbo) {
        glDeleteFramebuffers(1, &g_down_fbo);
        g_down_fbo = 0;
    }
    DeleteDecalShader(g_framebuffer_shader);
    g_framebuffer_shader = NULL;

    if (g_overlay_texture != 0) {
        glDeleteTextures(1, &g_overlay_texture);
        g_overlay_texture = 0;
        g_overlay_texture_serial = 0;
    }
    xemu_overlay_shutdown();
}

void xemu_present_frame(GLuint tex, int width, int height, bool flip)
{
    RenderFramebuffer(tex, width, height, flip);
}

extern "C" void xemu_present_save_screenshot(GLuint tex, bool flip)
{
    SaveScreenshot(tex, flip);
}
