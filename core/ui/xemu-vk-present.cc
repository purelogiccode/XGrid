/*
 * XGrid Vulkan presentation.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The NV2A Vulkan renderer publishes its display image as an
 * XGridFrameSurface. This sink owns the window surface, the swapchain, the
 * filter pass and the readback paths for that image.
 *
 * Synchronization: the renderer publishes the display image with a timeline
 * semaphore value when available (otherwise the display-pass fence) and the
 * presenter waits that value in its filter submit before sampling the image.
 * The presenter leaves its filter/present submission in flight and waits its
 * own fence at the start of the next frame before touching the display view,
 * descriptors, parameters, command buffer or overlay resources, so host pacing
 * overlaps the GPU work. The display handoff back to the renderer is ordered
 * through the present_done semaphore ring; this is not a shared-queue submit.
 */

#include "qemu/osdep.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-notifications.h"
#include "ui/xemu-overlay.h"
#include "ui/xemu-input.h"
#include "ui/xemu-present.hh"
#include "ui/xemu-vk-present.h"
#include "ui/xemu-window.h"
#include "xgrid-core/display/xgrid-display.h"
#include "xgrid-core/display/xgrid-frame-capture.h"
#include "xgrid-core/display/xgrid-frame.h"
#include "xgrid-core/display/xgrid-subframe.h"
#include "xgrid-core/settings/xgrid-settings.h"
#include "xgrid-core/window/xgrid-host-window.h"
#include "hw/xbox/nv2a/pgraph/vk/glsl-compile.h"

extern "C" {
#include "hw/xbox/nv2a/nv2a.h"
}

#include <volk.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#include <SDL3/SDL_filesystem.h>

#if defined(VK_USE_PLATFORM_WIN32_KHR)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#elif !defined(__APPLE__)
#if defined(VK_USE_PLATFORM_XLIB_KHR)
#include <X11/Xlib.h>
#include <X11/Xutil.h>
#endif
#if defined(VK_USE_PLATFORM_WAYLAND_KHR)
#include <wayland-client.h>
#endif
#endif
#if !defined(_WIN32)
#include <dlfcn.h>
#endif
#if defined(__APPLE__)
#include <mach-o/dyld.h>
#endif

/*
 * The SDL base path is the bundle's Resources directory on macOS, not the
 * folder that holds the core binary and its presets. Use the executable's own
 * directory first and keep SDL's path as a second candidate.
 */
static std::string xgrid_executable_directory(void)
{
#if defined(_WIN32)
    wchar_t path[32768];
    DWORD length =
        GetModuleFileNameW(NULL, path, (DWORD)(sizeof(path) / sizeof(path[0])));
    if (length > 0 && length < sizeof(path) / sizeof(path[0])) {
        path[length] = L'\0';
        gchar *utf8 = g_utf16_to_utf8((const gunichar2 *)path, -1, NULL, NULL,
                                      NULL);
        if (utf8 != NULL) {
            char *directory = g_path_get_dirname(utf8);
            std::string result = directory != NULL ? directory : "";
            g_free(directory);
            g_free(utf8);
            return result;
        }
    }
#elif defined(__APPLE__)
    uint32_t size = 0;
    _NSGetExecutablePath(NULL, &size);
    if (size > 0) {
        std::string path(size, '\0');
        if (_NSGetExecutablePath(path.data(), &size) == 0) {
            gchar *canonical = g_canonicalize_filename(path.c_str(), NULL);
            char *directory = g_path_get_dirname(canonical);
            std::string result = directory != NULL ? directory : "";
            g_free(directory);
            g_free(canonical);
            return result;
        }
    }
#else
    gchar *exe = g_file_read_link("/proc/self/exe", NULL);
    if (exe != NULL) {
        char *directory = g_path_get_dirname(exe);
        std::string result = directory != NULL ? directory : "";
        g_free(directory);
        g_free(exe);
        return result;
    }
#endif
    return std::string();
}

/*
 * XGrid loads the optional librashader runtime from XGRID_LIBRASHADER, from
 * the program's folder, or through the platform's normal library search.
 * Keeping the runtime out of the link means a build without it still runs
 * every built-in filter.
 */
#if defined(_WIN32)
#define XGRID_LIBRASHADER_NAME "librashader.dll"
typedef HMODULE XGridLibraryHandle;
static XGridLibraryHandle xgrid_library_load(const char *path)
{
    if (path == NULL || path[0] == '\0') {
        return NULL;
    }
    gunichar2 *wide = g_utf8_to_utf16(path, -1, NULL, NULL, NULL);
    HMODULE handle = wide != NULL ? LoadLibraryW((LPCWSTR)wide) : NULL;
    g_free(wide);
    return handle;
}
#elif defined(__APPLE__)
#define XGRID_LIBRASHADER_NAME "librashader.dylib"
typedef void *XGridLibraryHandle;
static XGridLibraryHandle xgrid_library_load(const char *path)
{
    return path != NULL && path[0] != '\0'
               ? dlopen(path, RTLD_LAZY | RTLD_LOCAL)
               : NULL;
}
#else
#define XGRID_LIBRASHADER_NAME "librashader.so"
typedef void *XGridLibraryHandle;
static XGridLibraryHandle xgrid_library_load(const char *path)
{
    return path != NULL && path[0] != '\0'
               ? dlopen(path, RTLD_LAZY | RTLD_LOCAL)
               : NULL;
}
#endif

static XGridLibraryHandle xgrid_librashader_open(void)
{
    const char *override_path = getenv("XGRID_LIBRASHADER");
    XGridLibraryHandle handle;

    if (override_path != NULL && override_path[0] != '\0') {
        gchar *canonical = g_canonicalize_filename(override_path, NULL);
        if (canonical != NULL &&
            g_file_test(canonical, G_FILE_TEST_IS_REGULAR)) {
            handle = xgrid_library_load(canonical);
            if (handle != NULL) {
                g_free(canonical);
                return handle;
            }
        }
        g_free(canonical);
    }

    std::string executable_dir = xgrid_executable_directory();
    const char *base = SDL_GetBasePath();
    const char *directories[2] = { executable_dir.c_str(), base };
    for (const char *directory : directories) {
        if (directory == NULL || directory[0] == '\0') {
            continue;
        }
        char *path = g_build_filename(directory, XGRID_LIBRASHADER_NAME,
                                      (const char *)NULL);
        if (g_file_test(path, G_FILE_TEST_IS_REGULAR)) {
            handle = xgrid_library_load(path);
        } else {
            handle = NULL;
        }
        g_free(path);
        if (handle != NULL) {
            return handle;
        }
    }

    return xgrid_library_load(XGRID_LIBRASHADER_NAME);
}

#define _LIBRASHADER_LOAD xgrid_librashader_open()
#define LIBRA_RUNTIME_VULKAN
#include "xgrid-core/thirdparty/librashader/librashader_ld.h"

namespace {

/* std140 layout; keep in step with PresentParams in both shaders. */
struct PresentParams {
    float color_adjust[4];
    float frame_size[2];
    float overscan;
    float fxaa;
    int32_t filter;
    int32_t pass;
    int32_t flip;
    int32_t pad1;
    float scale_offset[4];
    float tex_scale_offset[4];
    /* Overlay panel rect (x, y from the top, width, height) in pixels. */
    float overlay_rect[4];
    /* Overlay surface size and the per-pass enable flag. */
    float overlay_params[4];
    /* HDR enable flag, paper-white nits, peak-white nits and mode (0/1/2). */
    float hdr_params[4];
    /* Tone-map mode (0 clip, 1 soft) and reserved values. */
    float tone_params[4];
    /* Per-edge crop as fractions of the 640x480 reference frame. */
    float crop[4];
    /* Downsample footprint in source pixels and the pass enable flag. */
    float downsample[4];
    /*
     * Preset input flag (x) and reserved fields. When x is set the downsample
     * pass converts the display image through the DAC palette and the active
     * crop/overscan into the shader preset's console-resolution input.
     */
    float preset[4];
    /*
     * std140 gives every element of a scalar array a 16-byte stride. Store one
     * entry per vec4 slot so the shader's palette[256] indexing matches.
     */
    uint32_t palette[256 * 4];
};

static_assert(sizeof(PresentParams) == 4288, "PresentParams std140 layout");

const char *const vertex_shader = R"GLSL(
#version 450
layout(location = 0) out vec2 Texcoord;
layout(set = 0, binding = 1, std140) uniform PresentParams {
    vec4 in_ColorAdjust;
    vec4 frame_size_overscan;
    ivec4 filter_pass_flip;
    vec4 in_ScaleOffset;
    vec4 in_TexScaleOffset;
    vec4 in_OverlayRect;
    vec4 in_OverlayParams;
    vec4 in_HdrParams;
    vec4 in_ToneParams;
    vec4 in_Crop;
    vec4 in_Downsample;
    vec4 in_Preset;
    uint palette[256];
};
void main()
{
    vec2 positions[3] = vec2[](vec2(-1.0, -1.0), vec2(3.0, -1.0),
                               vec2(-1.0, 3.0));
    vec2 pos = positions[gl_VertexIndex];
    vec2 uv = pos * 0.5 + 0.5;
    if (filter_pass_flip.z != 0) {
        uv.y = 1.0 - uv.y;
    }
    Texcoord = uv * in_TexScaleOffset.xy + in_TexScaleOffset.zw;
    gl_Position = vec4(pos * in_ScaleOffset.xy + in_ScaleOffset.zw, 0.0, 1.0);
}
)GLSL";

/*
 * The body below is the same filter/colour/geometry code the GL sink runs in
 * ui/xemu-present.cc. Only the prologue differs: Vulkan bindings, the shared
 * uniform block and the fragment interface.
 */
const char *const fragment_shader = R"GLSL(
#version 450
layout(location = 0) in vec2 Texcoord;
layout(location = 0) out vec4 out_Color;
layout(set = 0, binding = 0) uniform sampler2D tex;
layout(set = 0, binding = 2) uniform sampler2D overlay_tex;
layout(set = 0, binding = 1, std140) uniform PresentParams {
    vec4 in_ColorAdjust;
    vec4 frame_size_overscan;
    ivec4 filter_pass_flip;
    vec4 in_ScaleOffset;
    vec4 in_TexScaleOffset;
    vec4 in_OverlayRect;
    vec4 in_OverlayParams;
    vec4 in_HdrParams;
    vec4 in_ToneParams;
    vec4 in_Crop;
    vec4 in_Downsample;
    vec4 in_Preset;
    uint palette[256];
};
#define in_FrameSize (frame_size_overscan.xy)
#define in_Overscan (frame_size_overscan.z)
#define in_Fxaa (frame_size_overscan.w)
#define in_PresentFilter (filter_pass_flip.x)
#define in_Pass (filter_pass_flip.y)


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
const int FILTER_SHADER_PRESET = 13;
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

vec3 srgb_to_linear(vec3 col)
{
    vec3 low = col / 12.92;
    vec3 high = pow((col + 0.055) / 1.055, vec3(2.4));
    return mix(low, high, step(vec3(0.04045), col));
}

vec3 linear_to_bt2020(vec3 col)
{
    /* Rec.709/sRGB primaries to Rec.2020, column-major. */
    const mat3 convert = mat3(0.6274, 0.0691, 0.0164,
                              0.3293, 0.9195, 0.0880,
                              0.0433, 0.0114, 0.8956);
    return convert * col;
}

vec3 pq_encode(vec3 nits)
{
    /* SMPTE ST 2084, normalized to 10,000 nits. */
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    vec3 cp = pow(max(nits / 10000.0, vec3(0.0)), vec3(m1));
    return pow((c1 + c2 * cp) / (1.0 + c3 * cp), vec3(m2));
}

/*
 * HDR output: SDR white maps to the configured paper-white level and content
 * above the peak is clipped. HDR10 is encoded as BT.2020 PQ for an
 * A2B10G10R10 swapchain; scRGB stays in linear sRGB for an RGBA16F swapchain,
 * where 1.0 is 80 nits. The FSR EASU pass writes to an SDR intermediate, so
 * only the final swapchain pass is encoded.
 */
vec4 hdr_output(vec4 col)
{
    if (in_HdrParams.x < 0.5 ||
        (in_PresentFilter == FILTER_FSR && in_Pass == 0)) {
        return col;
    }

    float paper_white = max(in_HdrParams.y, 100.0);
    float peak_white = max(in_HdrParams.z, paper_white);
    vec3 nits = srgb_to_linear(clamp(col.rgb, 0.0, 1.0)) * paper_white;
    float luma = dot(nits, vec3(0.2126, 0.7152, 0.0722));
    if (in_ToneParams.x > 0.5) {
        /*
         * Soft knee: keep the linear range, then compress highlights with a
         * rational curve whose slope is 1 at the knee and whose asymptote is
         * the peak. SDR white sits well below the knee, so ordinary content is
         * unchanged and only highlights roll off.
         */
        const float knee_ratio = 0.8;
        float knee = peak_white * knee_ratio;
        if (luma > knee) {
            float range = peak_white - knee;
            float over = luma - knee;
            nits *= (knee + range * over / (over + range)) / luma;
        }
    } else if (luma > peak_white) {
        nits *= peak_white / luma;
    }

    if (in_HdrParams.w > 1.5) {
        /* scRGB reference white is 80 nits; values above 1.0 are highlights. */
        return vec4(nits / 80.0, 1.0);
    }
    return vec4(pq_encode(linear_to_bt2020(nits)), 1.0);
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
vec3 downsample_box_mean(vec2 center_uv)
{
    vec2 size = in_FrameSize;
    vec2 span = clamp(in_Downsample.xy, vec2(1.0), vec2(24.0));
    vec2 lo = center_uv * size - 0.5 * span;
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
        ivec2 center = clamp(ivec2(floor(center_uv * size)), ivec2(0), last);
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

    vec2 uv = (gl_FragCoord.xy - in_OverlayRect.xy) / in_OverlayRect.zw;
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
        if (in_Preset.x > 0.5) {
            if (outside_border(Texcoord)) {
                out_Color = vec4(0.0, 0.0, 0.0, 1.0);
                return;
            }
            vec3 color = downsample_box_mean(crop_uv(Texcoord));
            out_Color = vec4(gamma(vec4(color, 1.0)).rgb, 1.0);
            return;
        }
        out_Color = vec4(downsample_box_mean(Texcoord), 1.0);
        return;
    }

    /*
     * A librashader preset draws the complete CRT/film picture itself. Its
     * input pass already applied the DAC palette, crop and overscan, so the
     * final pass only applies user colour adjustments, HDR output and the
     * core-drawn overlay on top of the preset result.
     */
    if (filter_mode == FILTER_SHADER_PRESET) {
        vec4 source = texture(tex, viewport_uv);
        out_Color = hdr_output(
            apply_overlay(vec4(adjust_color(source.rgb), source.a)));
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
        out_Color = hdr_output(apply_overlay(vec4(0.0, 0.0, 0.0, 1.0)));
        return;
    }

    if (filter_mode == FILTER_FSR) {
        vec4 color = in_Pass == 1
            ? vec4(adjust_color(fsr_rcas(uv)), 1.0)
            : vec4(fsr_easu(uv), 1.0);
        out_Color = in_Pass == 1 ? hdr_output(apply_overlay(color)) : color;
        return;
    }

    if (filter_mode == FILTER_CRT_CURVED) {
        uv = curve_uv(uv);
        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
            out_Color =
                hdr_output(apply_overlay(vec4(0.0, 0.0, 0.0, 1.0)));
            return;
        }
    }

    if (filter_mode == FILTER_CAS) {
        vec3 color = cas_filter(uv);
        if (in_Fxaa > 0.5) {
            color = fxaa_filter(uv, color);
        }
        out_Color =
            hdr_output(apply_overlay(vec4(adjust_color(color), 1.0)));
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
        hdr_output(apply_overlay(present_filter(
            vec4(adjust_color(color), source.a), uv)));
}

)GLSL";

const uint32_t kParamsStride = 4352;
static_assert(kParamsStride >= sizeof(PresentParams) &&
                  kParamsStride % 16 == 0,
              "PresentParams slots must stay 16-byte aligned");

/* Readback slots reused by screenshots, recording and headless captures. */
#define XEMU_VK_READBACK_SLOTS 3u

struct ReadbackSlot {
    VkBuffer buffer = VK_NULL_HANDLE;
    VkDeviceMemory memory = VK_NULL_HANDLE;
    VkCommandBuffer command = VK_NULL_HANDLE;
    VkFence fence = VK_NULL_HANDLE;
    VkDeviceSize size = 0;
    /* Asynchronous recording capture state. */
    std::atomic<bool> leased{false};
    uint8_t *rgb = nullptr;
    size_t rgb_capacity = 0;
    uint32_t capture_width = 0;
    uint32_t capture_height = 0;
    bool capture_flip = false;
    uint8_t palette[256 * 3] = {};
    int color_brightness = 0;
    int color_contrast = 0;
    int color_saturation = 0;
    int color_gamma = 100;
};

struct Presenter {
    VkInstance instance = VK_NULL_HANDLE;
    VkPhysicalDevice physical_device = VK_NULL_HANDLE;
    VkDevice device = VK_NULL_HANDLE;
    VkQueue queue = VK_NULL_HANDLE;
    uint32_t queue_family = 0;

    VkSurfaceKHR surface = VK_NULL_HANDLE;
    VkFormat swapchain_format = VK_FORMAT_UNDEFINED;
    /* 0 = SDR, 1 = HDR10 PQ, 2 = scRGB. */
    std::atomic<int> hdr_mode{0};
    /* Requested present.mode: 1 vsync, 2 mailbox, 3 immediate, 4 VRR. */
    std::atomic<uint32_t> requested_mode{0};
    /* Selected mode after fallback: 1 vsync, 2 mailbox, 3 immediate, 4 VRR. */
    std::atomic<uint32_t> active_mode{0};
    bool present_id_supported = false;
    bool present_wait_supported = false;
    uint64_t present_id = 0;
    uint32_t present_wait_failures = 0;
    VkExtent2D extent = { 0, 0 };
    VkSwapchainKHR swapchain = VK_NULL_HANDLE;
    std::vector<VkImage> images;
    std::vector<VkImageView> image_views;
    std::vector<VkFramebuffer> framebuffers;

    VkRenderPass swapchain_pass = VK_NULL_HANDLE;
    VkRenderPass fsr_pass = VK_NULL_HANDLE;
    VkPipeline swapchain_pipeline = VK_NULL_HANDLE;
    VkPipeline fsr_pipeline = VK_NULL_HANDLE;
    VkPipelineLayout pipeline_layout = VK_NULL_HANDLE;
    VkDescriptorSetLayout descriptor_layout = VK_NULL_HANDLE;
    VkDescriptorPool descriptor_pool = VK_NULL_HANDLE;
    VkDescriptorSet descriptor_sets[3] = { VK_NULL_HANDLE, VK_NULL_HANDLE,
                                           VK_NULL_HANDLE };
    VkSampler linear_sampler = VK_NULL_HANDLE;
    VkSampler nearest_sampler = VK_NULL_HANDLE;

    VkCommandPool command_pool = VK_NULL_HANDLE;
    VkCommandBuffer command_buffer = VK_NULL_HANDLE;
    VkFence fence = VK_NULL_HANDLE;
    VkSemaphore image_available = VK_NULL_HANDLE;
    VkSemaphore render_finished = VK_NULL_HANDLE;
    /* Signals the renderer that a frame's filter pass is done. */
    VkSemaphore present_done[XEMU_VK_PRESENT_DONE_MAX] = {};
    uint32_t present_done_head = 0;
    uint32_t present_done_count = 0;

    VkBuffer params_buffer = VK_NULL_HANDLE;
    VkDeviceMemory params_memory = VK_NULL_HANDLE;
    void *params_mapped = nullptr;

    /*
     * Host-visible staging slots for screenshots, recording and headless
     * readbacks. A capture uses a slot whose fence is already signaled, so it
     * never waits for the previous readback before recording the next copy.
     */
    ReadbackSlot readback[XEMU_VK_READBACK_SLOTS];
    uint32_t readback_next = 0;
    std::mutex readback_mutex;
    std::condition_variable readback_cv;
    std::atomic<bool> shutting_down{false};

    VkImage display_image = VK_NULL_HANDLE;
    VkImageView display_view = VK_NULL_HANDLE;
    uint32_t display_width = 0;
    uint32_t display_height = 0;

    VkImage fsr_image = VK_NULL_HANDLE;
    VkDeviceMemory fsr_memory = VK_NULL_HANDLE;
    VkImageView fsr_view = VK_NULL_HANDLE;
    VkFramebuffer fsr_framebuffer = VK_NULL_HANDLE;
    VkExtent2D fsr_extent = { 0, 0 };

    VkImage down_image = VK_NULL_HANDLE;
    VkDeviceMemory down_memory = VK_NULL_HANDLE;
    VkImageView down_view = VK_NULL_HANDLE;
    VkFramebuffer down_framebuffer = VK_NULL_HANDLE;
    VkExtent2D down_extent = { 0, 0 };

    /*
     * The core-drawn overlay panel. The image is recreated when the panel size
     * changes and uploaded through a host-visible staging buffer only when the
     * panel content changes.
     */
    VkImage overlay_image = VK_NULL_HANDLE;
    VkDeviceMemory overlay_memory = VK_NULL_HANDLE;
    VkImageView overlay_view = VK_NULL_HANDLE;
    VkBuffer overlay_staging = VK_NULL_HANDLE;
    VkDeviceMemory overlay_staging_memory = VK_NULL_HANDLE;
    void *overlay_staging_mapped = nullptr;
    VkDeviceSize overlay_staging_size = 0;
    uint32_t overlay_width = 0;
    uint32_t overlay_height = 0;
    uint32_t overlay_serial = 0;

    /* Optional librashader chain and its intermediate RGBA8 targets. */
    libra_instance_t libra = {};
    bool libra_checked = false;
    bool libra_available = false;
    libra_vk_filter_chain_t preset_chain = nullptr;
    bool preset_beam = false;
    std::vector<std::string> preset_param_names;
    std::vector<float> preset_param_defaults;
    std::string preset_built_path;
    std::string preset_failed_request;
    std::string preset_applied_params;
    uint64_t preset_frames = 0;
    uint64_t settings_revision_seen = UINT64_MAX;
    char preset_requested[XGRID_PRESET_PATH_MAX] = {};
    char preset_params_requested[XGRID_PRESET_PARAMS_MAX] = {};
    /*
     * The last real frame's preset input stays valid for rescanning its
     * subframes without sampling the renderer's display image again.
     */
    bool preset_cached_input_valid = false;
    int preset_cached_total = 1;
    uint32_t preset_cached_in_width = 0;
    uint32_t preset_cached_in_height = 0;
    uint32_t preset_cached_out_width = 0;
    uint32_t preset_cached_out_height = 0;
    VkExtent2D preset_cached_extent = { 0, 0 };
    float preset_cached_scale[2] = { 1.0f, 1.0f };
    int preset_cached_overscan = 0;

    VkImage preset_in_image = VK_NULL_HANDLE;
    VkDeviceMemory preset_in_memory = VK_NULL_HANDLE;
    VkImageView preset_in_view = VK_NULL_HANDLE;
    VkFramebuffer preset_in_framebuffer = VK_NULL_HANDLE;
    VkExtent2D preset_in_extent = { 0, 0 };
    VkImage preset_out_image = VK_NULL_HANDLE;
    VkDeviceMemory preset_out_memory = VK_NULL_HANDLE;
    VkImageView preset_out_view = VK_NULL_HANDLE;
    VkExtent2D preset_out_extent = { 0, 0 };
    bool preset_frame_error = false;

    bool failed = false;
    bool warned = false;
    bool logged_swapchain = false;
    bool logged_present = false;
    bool logged_readback = false;
    int last_screen_off = -1;
};

Presenter g_presenter;

/* Protects the presenter-to-renderer semaphore ring across threads. */
static GMutex g_present_done_mutex;
static gsize g_present_done_mutex_ready;

/* Serializes queue submissions when the presenter shares the renderer queue. */
static GMutex g_queue_mutex;
static gsize g_queue_mutex_ready;

static void ensure_queue_mutex(void)
{
    if (g_once_init_enter(&g_queue_mutex_ready)) {
        g_mutex_init(&g_queue_mutex);
        g_once_init_leave(&g_queue_mutex_ready, 1);
    }
}

extern "C" void xemu_vk_queue_lock(void)
{
    ensure_queue_mutex();
    g_mutex_lock(&g_queue_mutex);
}

extern "C" void xemu_vk_queue_unlock(void)
{
    g_mutex_unlock(&g_queue_mutex);
}

static void ensure_present_done_mutex(void)
{
    if (g_once_init_enter(&g_present_done_mutex_ready)) {
        g_mutex_init(&g_present_done_mutex);
        g_once_init_leave(&g_present_done_mutex_ready, 1);
    }
}

static void lock_present_done(void)
{
    ensure_present_done_mutex();
    g_mutex_lock(&g_present_done_mutex);
}

static void unlock_present_done(void)
{
    g_mutex_unlock(&g_present_done_mutex);
}

VkImage frame_image(const XGridFrameSurface *frame)
{
    return reinterpret_cast<VkImage>(static_cast<uintptr_t>(frame->handle));
}

/*
 * The shell creates the core window hidden and reparents it into its own
 * surface before showing it. A Win32 swapchain created on the pre-embed window
 * keeps presenting into a window that is no longer composed, so the first
 * swapchain is created only after the window is visible. When the shell hosts
 * the picture, the window also has to have been reparented: the embedder sets
 * WS_VISIBLE before it calls SetParent, so visibility alone is not enough.
 * Standalone runs are visible and parentless from the start.
 */
bool present_window_ready(void)
{
    XGridHostWindow *window = xemu_get_host_window();

    if (window == NULL) {
        return false;
    }

#if defined(VK_USE_PLATFORM_WIN32_KHR)
    HWND hwnd = (HWND)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_WIN32_HWND);
    /*
     * The shell hosts the picture as an owned top-level overlay, so the window
     * has no parent. Visibility is the handoff point: the swapchain must not be
     * created before the shell has positioned and shown the overlay.
     */
    return hwnd != NULL && IsWindowVisible(hwnd);
#else
    return !xgrid_host_window_is_hidden(window);
#endif
}


void log_once(const char *message)
{
    if (!g_presenter.warned) {
        g_presenter.warned = true;
        fprintf(stderr, "[vk present] %s\n", message);
    }
}

void log_error(const char *message, VkResult result)
{
    fprintf(stderr, "[vk present] %s (%d)\n", message, (int)result);
    xemu_queue_error_message(message);
}

uint32_t find_memory_type(uint32_t type_bits, VkMemoryPropertyFlags properties)
{
    VkPhysicalDeviceMemoryProperties props;
    vkGetPhysicalDeviceMemoryProperties(g_presenter.physical_device, &props);

    for (uint32_t i = 0; i < props.memoryTypeCount; i++) {
        if ((type_bits & (1u << i)) &&
            (props.memoryTypes[i].propertyFlags & properties) == properties) {
            return i;
        }
    }
    return UINT32_MAX;
}

void destroy_image(VkImage *image, VkDeviceMemory *memory, VkImageView *view)
{
    if (*view != VK_NULL_HANDLE) {
        vkDestroyImageView(g_presenter.device, *view, nullptr);
        *view = VK_NULL_HANDLE;
    }
    if (*image != VK_NULL_HANDLE) {
        vkDestroyImage(g_presenter.device, *image, nullptr);
        *image = VK_NULL_HANDLE;
    }
    if (*memory != VK_NULL_HANDLE) {
        vkFreeMemory(g_presenter.device, *memory, nullptr);
        *memory = VK_NULL_HANDLE;
    }
}

std::string join_path(const char *dir, const char *relative)
{
    if (dir == nullptr || dir[0] == '\0') {
        return relative != nullptr ? std::string(relative) : std::string();
    }
    if (relative == nullptr || relative[0] == '\0') {
        return std::string(dir);
    }
    size_t length = strlen(dir);
    bool has_separator = length > 0 &&
                         (dir[length - 1] == '/' || dir[length - 1] == '\\');
    return std::string(dir) + (has_separator ? "" : "/") + relative;
}

bool resolve_preset_path(const std::string &requested, std::string &resolved)
{
    if (requested.empty()) {
        return false;
    }
    if (g_path_is_absolute(requested.c_str()) ||
        g_file_test(requested.c_str(), G_FILE_TEST_IS_REGULAR)) {
        resolved = requested;
        return true;
    }

    std::vector<std::string> candidates;
    std::string executable_dir = xgrid_executable_directory();
    const char *base = SDL_GetBasePath();
    const char *directories[2] = { executable_dir.c_str(), base };
    for (const char *directory : directories) {
        if (directory == nullptr || directory[0] == '\0') {
            continue;
        }
        candidates.push_back(join_path(directory, requested.c_str()));
        std::string presets = join_path(directory, "presets");
        candidates.push_back(
            join_path(presets.c_str(), requested.c_str()));
    }
    const char *settings_base = xemu_settings_get_base_path();
    if (settings_base != nullptr) {
        candidates.push_back(
            join_path(join_path(settings_base, "shaders").c_str(),
                      requested.c_str()));
    }
    for (const std::string &candidate : candidates) {
        if (g_file_test(candidate.c_str(), G_FILE_TEST_IS_REGULAR)) {
            resolved = candidate;
            return true;
        }
    }
    return false;
}

void discard_library_error(libra_error_t error)
{
    if (error != nullptr) {
        g_presenter.libra.error_free(&error);
    }
}

void library_error_text(const char *what, libra_error_t error, char *why,
                        size_t size)
{
    char *message = nullptr;

    if (error != nullptr &&
        g_presenter.libra.error_write(error, &message) == 0 &&
        message != nullptr) {
        snprintf(why, size, "%s: %s", what, message);
        g_presenter.libra.error_free_string(&message);
    } else {
        snprintf(why, size, "%s failed", what);
    }
    if (error != nullptr) {
        g_presenter.libra.error_free(&error);
    }
}

bool load_library(Presenter &p)
{
    if (p.libra_checked) {
        return p.libra_available;
    }
    p.libra_checked = true;
    p.libra = librashader_load_instance();
    p.libra_available = p.libra.instance_loaded;
    if (p.libra_available) {
        fprintf(stderr,
                "[vk present] shader presets: librashader loaded "
                "(API %u, ABI %u)\n",
                (unsigned)p.libra.instance_api_version(),
                (unsigned)p.libra.instance_abi_version());
    }
    return p.libra_available;
}

void destroy_preset_chain(Presenter &p)
{
    if (p.preset_chain != nullptr) {
        if (p.libra_available) {
            if (p.device != VK_NULL_HANDLE) {
                xemu_vk_queue_lock();
                vkDeviceWaitIdle(p.device);
                xemu_vk_queue_unlock();
            }
            p.libra.vk_filter_chain_free(&p.preset_chain);
        }
        p.preset_chain = nullptr;
    }
    p.preset_beam = false;
    p.preset_cached_input_valid = false;
    p.preset_cached_total = 1;
    p.preset_built_path.clear();
    p.preset_applied_params.clear();
    p.preset_param_names.clear();
    p.preset_param_defaults.clear();
    p.preset_frames = 0;
    p.preset_frame_error = false;
}

void apply_preset_params(Presenter &p, const char *params)
{
    if (p.preset_chain == nullptr) {
        return;
    }

    for (size_t i = 0; i < p.preset_param_names.size(); i++) {
        libra_error_t error = p.libra.vk_filter_chain_set_param(
            &p.preset_chain, p.preset_param_names[i].c_str(),
            p.preset_param_defaults[i]);
        discard_library_error(error);
    }

    const char *cursor = params != nullptr ? params : "";
    while (*cursor != '\0') {
        while (*cursor == ' ' || *cursor == '\t') {
            cursor++;
        }
        const char *end = strchr(cursor, ';');
        if (end == nullptr) {
            end = cursor + strlen(cursor);
        }
        const char *equals = static_cast<const char *>(
            memchr(cursor, '=', (size_t)(end - cursor)));
        if (equals != nullptr && equals > cursor) {
            const char *name_end = equals;
            while (name_end > cursor &&
                   (name_end[-1] == ' ' || name_end[-1] == '\t')) {
                name_end--;
            }
            if (name_end > cursor) {
                std::string name(cursor, (size_t)(name_end - cursor));
                const char *value_start = equals + 1;
                while (value_start < end &&
                       (*value_start == ' ' || *value_start == '\t')) {
                    value_start++;
                }
                std::string value_text(value_start,
                                       (size_t)(end - value_start));
                char *number_end = nullptr;
                float value = strtof(value_text.c_str(), &number_end);
                while (*number_end == ' ' || *number_end == '\t') {
                    number_end++;
                }
                if (number_end != value_text.c_str() &&
                    *number_end == '\0') {
                    libra_error_t error = p.libra.vk_filter_chain_set_param(
                        &p.preset_chain, name.c_str(), value);
                    discard_library_error(error);
                }
            }
        }
        cursor = *end != '\0' ? end + 1 : end;
    }
    p.preset_applied_params = params != nullptr ? params : "";
}

bool try_build_preset(Presenter &p, const char *requested)
{
    if (requested == nullptr || requested[0] == '\0') {
        return false;
    }
    if (p.preset_failed_request == requested) {
        return false;
    }

    destroy_preset_chain(p);
    if (!load_library(p)) {
        fprintf(stderr,
                "[vk present] shader preset '%s' needs librashader (%s) beside "
                "the core; using the selected filter\n",
                requested, XGRID_LIBRASHADER_NAME);
        p.preset_failed_request = requested;
        xemu_queue_notification_warning(
            "Shader presets need librashader beside the core; using the "
            "selected filter.");
        return false;
    }

    std::string resolved;
    if (!resolve_preset_path(requested, resolved)) {
        fprintf(stderr,
                "[vk present] shader preset '%s' was not found; using the "
                "selected filter\n",
                requested);
        p.preset_failed_request = requested;
        xemu_queue_notification_warning(
            "The shader preset file was not found; using the selected "
            "filter.");
        return false;
    }

    int64_t started_at = g_get_monotonic_time();
    libra_shader_preset_t preset = nullptr;
    libra_error_t error = p.libra.preset_create(resolved.c_str(), &preset);
    if (error != nullptr) {
        char why[256];
        library_error_text("the preset", error, why, sizeof(why));
        fprintf(stderr, "[vk present] shader preset '%s': %s\n", requested,
                why);
        p.preset_failed_request = requested;
        xemu_queue_notification_warning(
            "The shader preset could not be loaded; using the selected "
            "filter.");
        return false;
    }

    std::vector<std::string> names;
    libra_preset_param_list_t list = {};
    error = p.libra.preset_get_runtime_params(&preset, &list);
    if (error == nullptr) {
        for (uint64_t i = 0; i < list.length; i++) {
            const char *name = list.parameters[i].name;
            if (name != nullptr && name[0] != '\0') {
                names.emplace_back(name);
            }
        }
        p.libra.preset_free_runtime_params(list);
    } else {
        discard_library_error(error);
    }

    VkCommandPool pool = VK_NULL_HANDLE;
    VkCommandBuffer command = VK_NULL_HANDLE;
    VkFence fence = VK_NULL_HANDLE;
    VkCommandPoolCreateInfo pool_info = {};
    pool_info.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
    pool_info.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    pool_info.queueFamilyIndex = p.queue_family;
    bool setup_ok =
        vkCreateCommandPool(p.device, &pool_info, nullptr, &pool) ==
        VK_SUCCESS;
    if (setup_ok) {
        VkCommandBufferAllocateInfo alloc_info = {};
        alloc_info.sType =
            VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
        alloc_info.commandPool = pool;
        alloc_info.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        alloc_info.commandBufferCount = 1;
        setup_ok = vkAllocateCommandBuffers(p.device, &alloc_info,
                                            &command) == VK_SUCCESS;
    }
    if (setup_ok) {
        VkFenceCreateInfo fence_info = {};
        fence_info.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
        setup_ok = vkCreateFence(p.device, &fence_info, nullptr, &fence) ==
                   VK_SUCCESS;
    }

    libra_vk_filter_chain_t chain = nullptr;
    char why[256] = "";
    if (setup_ok) {
        VkCommandBufferBeginInfo begin_info = {};
        begin_info.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        begin_info.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        setup_ok = vkBeginCommandBuffer(command, &begin_info) == VK_SUCCESS;
    }
    if (setup_ok) {
        libra_device_vk_t device = {};
        device.physical_device = p.physical_device;
        device.instance = p.instance;
        device.device = p.device;
        device.queue = p.queue;
        device.entry = vkGetInstanceProcAddr;
        filter_chain_vk_opt_t options = {};
        options.version = LIBRASHADER_CURRENT_VERSION;
        options.frames_in_flight = 3;
        options.force_no_mipmaps = false;
        options.use_dynamic_rendering = false;
        options.disable_cache = false;
        error = p.libra.vk_filter_chain_create_deferred(
            &preset, device, command, &options, &chain);
        vkEndCommandBuffer(command);
        if (error != nullptr) {
            library_error_text("the preset's passes", error, why, sizeof(why));
            setup_ok = false;
        } else if (chain == nullptr) {
            snprintf(why, sizeof(why), "the preset produced no filter chain");
            setup_ok = false;
        } else {
            VkSubmitInfo submit = {};
            submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
            submit.commandBufferCount = 1;
            submit.pCommandBuffers = &command;
            xemu_vk_queue_lock();
            VkResult result = vkQueueSubmit(p.queue, 1, &submit, fence);
            xemu_vk_queue_unlock();
            if (result != VK_SUCCESS ||
                vkWaitForFences(p.device, 1, &fence, VK_TRUE, UINT64_MAX) !=
                    VK_SUCCESS) {
                snprintf(why, sizeof(why),
                         "the preset's setup did not complete on the GPU");
                setup_ok = false;
            }
        }
    } else if (why[0] == '\0') {
        snprintf(why, sizeof(why), "no command buffer for the preset's setup");
    }

    if (fence != VK_NULL_HANDLE) {
        vkDestroyFence(p.device, fence, nullptr);
    }
    if (pool != VK_NULL_HANDLE) {
        vkDestroyCommandPool(p.device, pool, nullptr);
    }
    if (preset != nullptr) {
        p.libra.preset_free(&preset);
    }

    if (!setup_ok || chain == nullptr) {
        if (chain != nullptr) {
            p.libra.vk_filter_chain_free(&chain);
        }
        fprintf(stderr, "[vk present] shader preset '%s': %s\n", requested,
                why[0] != '\0' ? why : "could not be created");
        p.preset_failed_request = requested;
        xemu_queue_notification_warning(
            "The shader preset could not be loaded; using the selected "
            "filter.");
        return false;
    }

    p.preset_chain = chain;
    p.preset_beam = xgrid_present_preset_is_beam(requested);
    p.preset_built_path = requested;
    for (const std::string &name : names) {
        float value = 0.0f;
        error = p.libra.vk_filter_chain_get_param(&p.preset_chain,
                                                  name.c_str(), &value);
        if (error == nullptr) {
            p.preset_param_names.push_back(name);
            p.preset_param_defaults.push_back(value);
        } else {
            discard_library_error(error);
        }
    }
    apply_preset_params(p, p.preset_params_requested);

    int64_t elapsed_ms = (g_get_monotonic_time() - started_at) / 1000;
    fprintf(stderr,
            "[vk present] shader preset '%s' ready (%zu parameters, %lld ms)\n",
            requested, p.preset_param_names.size(), (long long)elapsed_ms);
    return true;
}

void sync_preset_settings(Presenter &p)
{
    if (p.preset_frame_error) {
        std::string failed = p.preset_built_path;
        destroy_preset_chain(p);
        if (!failed.empty()) {
            p.preset_failed_request = failed;
        }
    }

    uint64_t revision = xgrid_settings_revision();
    if (revision == p.settings_revision_seen) {
        return;
    }
    p.settings_revision_seen = revision;

    char path[XGRID_PRESET_PATH_MAX] = {};
    char params[XGRID_PRESET_PARAMS_MAX] = {};
    (void)xgrid_setting_get_string(XGRID_STRING_SETTING_PRESENT_PRESET, path,
                                   sizeof(path), nullptr);
    (void)xgrid_setting_get_string(XGRID_STRING_SETTING_PRESET_PARAMS, params,
                                   sizeof(params), nullptr);
    bool path_changed = strcmp(p.preset_requested, path) != 0;
    bool params_changed = strcmp(p.preset_params_requested, params) != 0;
    g_strlcpy(p.preset_requested, path, sizeof(p.preset_requested));
    g_strlcpy(p.preset_params_requested, params,
              sizeof(p.preset_params_requested));

    if (p.preset_requested[0] == '\0') {
        p.preset_failed_request.clear();
        destroy_preset_chain(p);
        return;
    }

    if (path_changed) {
        p.preset_failed_request.clear();
        destroy_preset_chain(p);
        try_build_preset(p, p.preset_requested);
    } else if (p.preset_chain == nullptr) {
        if (p.preset_failed_request != p.preset_requested) {
            try_build_preset(p, p.preset_requested);
        }
    } else if (params_changed) {
        apply_preset_params(p, p.preset_params_requested);
    }
}

void destroy_preset_targets(Presenter &p)
{
    p.preset_cached_input_valid = false;
    if (p.device == VK_NULL_HANDLE) {
        return;
    }
    if (p.preset_in_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(p.device, p.preset_in_framebuffer, nullptr);
        p.preset_in_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(&p.preset_in_image, &p.preset_in_memory, &p.preset_in_view);
    p.preset_in_extent = { 0, 0 };
    destroy_image(&p.preset_out_image, &p.preset_out_memory,
                  &p.preset_out_view);
    p.preset_out_extent = { 0, 0 };
}

bool create_color_target(Presenter &p, uint32_t width, uint32_t height,
                         VkImageUsageFlags usage, VkImage *image,
                         VkDeviceMemory *memory, VkImageView *view)
{
    VkImageCreateInfo image_info = {};
    image_info.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
    image_info.imageType = VK_IMAGE_TYPE_2D;
    image_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    image_info.extent = { width, height, 1 };
    image_info.mipLevels = 1;
    image_info.arrayLayers = 1;
    image_info.samples = VK_SAMPLE_COUNT_1_BIT;
    image_info.tiling = VK_IMAGE_TILING_OPTIMAL;
    image_info.usage = usage;
    image_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    image_info.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    if (vkCreateImage(p.device, &image_info, nullptr, image) != VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetImageMemoryRequirements(p.device, *image, &requirements);
    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex = find_memory_type(
        requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr, memory) !=
            VK_SUCCESS ||
        vkBindImageMemory(p.device, *image, *memory, 0) != VK_SUCCESS) {
        destroy_image(image, memory, view);
        return false;
    }

    VkImageViewCreateInfo view_info = {};
    view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
    view_info.image = *image;
    view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
    view_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    view_info.subresourceRange.levelCount = 1;
    view_info.subresourceRange.layerCount = 1;
    if (vkCreateImageView(p.device, &view_info, nullptr, view) !=
        VK_SUCCESS) {
        destroy_image(image, memory, view);
        return false;
    }
    return true;
}

bool ensure_preset_targets(Presenter &p, uint32_t in_width, uint32_t in_height,
                           uint32_t out_width, uint32_t out_height)
{
    if (p.preset_in_image != VK_NULL_HANDLE &&
        p.preset_in_extent.width == in_width &&
        p.preset_in_extent.height == in_height &&
        p.preset_out_image != VK_NULL_HANDLE &&
        p.preset_out_extent.width == out_width &&
        p.preset_out_extent.height == out_height) {
        return true;
    }

    if (p.preset_in_image != VK_NULL_HANDLE ||
        p.preset_out_image != VK_NULL_HANDLE) {
        xemu_vk_queue_lock();
        vkDeviceWaitIdle(p.device);
        xemu_vk_queue_unlock();
    }
    destroy_preset_targets(p);
    if (p.fsr_pass == VK_NULL_HANDLE) {
        return false;
    }

    if (!create_color_target(
            p, in_width, in_height,
            VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
            &p.preset_in_image, &p.preset_in_memory, &p.preset_in_view)) {
        destroy_preset_targets(p);
        return false;
    }
    VkFramebufferCreateInfo fb_info = {};
    fb_info.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
    fb_info.renderPass = p.fsr_pass;
    fb_info.attachmentCount = 1;
    fb_info.pAttachments = &p.preset_in_view;
    fb_info.width = in_width;
    fb_info.height = in_height;
    fb_info.layers = 1;
    if (vkCreateFramebuffer(p.device, &fb_info, nullptr,
                            &p.preset_in_framebuffer) != VK_SUCCESS ||
        !create_color_target(
            p, out_width, out_height,
            VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
            &p.preset_out_image, &p.preset_out_memory,
            &p.preset_out_view)) {
        destroy_preset_targets(p);
        return false;
    }

    p.preset_in_extent = { in_width, in_height };
    p.preset_out_extent = { out_width, out_height };
    return true;
}

void write_overlay_descriptor(VkDescriptorSet set);

/*
 * Creates the overlay image and its view. The descriptor sets point at the
 * view, so both are rewritten here. The image starts in UNDEFINED layout and
 * the first upload transitions it to SHADER_READ_ONLY_OPTIMAL.
 */
bool create_overlay_image(uint32_t width, uint32_t height)
{
    Presenter &p = g_presenter;

    destroy_image(&p.overlay_image, &p.overlay_memory, &p.overlay_view);
    p.overlay_width = 0;
    p.overlay_height = 0;
    p.overlay_serial = 0;

    VkImageCreateInfo image_info = {};
    image_info.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
    image_info.imageType = VK_IMAGE_TYPE_2D;
    image_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    image_info.extent = { width, height, 1 };
    image_info.mipLevels = 1;
    image_info.arrayLayers = 1;
    image_info.samples = VK_SAMPLE_COUNT_1_BIT;
    image_info.tiling = VK_IMAGE_TILING_OPTIMAL;
    image_info.usage =
        VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT;
    image_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    image_info.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    if (vkCreateImage(p.device, &image_info, nullptr, &p.overlay_image) !=
        VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetImageMemoryRequirements(p.device, p.overlay_image, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex =
        find_memory_type(requirements.memoryTypeBits,
                         VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr, &p.overlay_memory) !=
            VK_SUCCESS) {
        destroy_image(&p.overlay_image, &p.overlay_memory, &p.overlay_view);
        return false;
    }

    if (vkBindImageMemory(p.device, p.overlay_image, p.overlay_memory, 0) !=
        VK_SUCCESS) {
        destroy_image(&p.overlay_image, &p.overlay_memory, &p.overlay_view);
        return false;
    }

    VkImageViewCreateInfo view_info = {};
    view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
    view_info.image = p.overlay_image;
    view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
    view_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    view_info.subresourceRange.levelCount = 1;
    view_info.subresourceRange.layerCount = 1;
    if (vkCreateImageView(p.device, &view_info, nullptr, &p.overlay_view) !=
        VK_SUCCESS) {
        destroy_image(&p.overlay_image, &p.overlay_memory, &p.overlay_view);
        return false;
    }

    p.overlay_width = width;
    p.overlay_height = height;
    p.overlay_serial = 0;

    write_overlay_descriptor(p.descriptor_sets[0]);
    write_overlay_descriptor(p.descriptor_sets[1]);
    write_overlay_descriptor(p.descriptor_sets[2]);
    return true;
}

bool transition_overlay_placeholder(void)
{
    Presenter &p = g_presenter;
    VkCommandBufferAllocateInfo alloc = {};
    alloc.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
    alloc.commandPool = p.command_pool;
    alloc.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    alloc.commandBufferCount = 1;

    VkCommandBuffer cmd = VK_NULL_HANDLE;
    if (vkAllocateCommandBuffers(p.device, &alloc, &cmd) != VK_SUCCESS) {
        return false;
    }

    VkCommandBufferBeginInfo begin = {};
    begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    if (vkBeginCommandBuffer(cmd, &begin) != VK_SUCCESS) {
        vkFreeCommandBuffers(p.device, p.command_pool, 1, &cmd);
        return false;
    }

    VkImageMemoryBarrier barrier = {};
    barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
    barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    barrier.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.image = p.overlay_image;
    barrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    barrier.subresourceRange.levelCount = 1;
    barrier.subresourceRange.layerCount = 1;
    barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                         VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT, 0, 0, nullptr,
                         0, nullptr, 1, &barrier);
    vkEndCommandBuffer(cmd);

    VkFenceCreateInfo fence_info = {};
    fence_info.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
    VkFence fence = VK_NULL_HANDLE;
    if (vkCreateFence(p.device, &fence_info, nullptr, &fence) != VK_SUCCESS) {
        vkFreeCommandBuffers(p.device, p.command_pool, 1, &cmd);
        return false;
    }

    VkSubmitInfo submit = {};
    submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &cmd;
    VkResult result;
    xemu_vk_queue_lock();
    result = vkQueueSubmit(p.queue, 1, &submit, fence);
    xemu_vk_queue_unlock();
    if (result == VK_SUCCESS) {
        result = vkWaitForFences(p.device, 1, &fence, VK_TRUE, UINT64_MAX);
    }
    vkDestroyFence(p.device, fence, nullptr);
    vkFreeCommandBuffers(p.device, p.command_pool, 1, &cmd);
    return result == VK_SUCCESS;
}

bool ensure_overlay_staging(VkDeviceSize size)
{
    Presenter &p = g_presenter;

    if (p.overlay_staging != VK_NULL_HANDLE && p.overlay_staging_size >= size) {
        return true;
    }

    if (p.overlay_staging_mapped != nullptr) {
        vkUnmapMemory(p.device, p.overlay_staging_memory);
        p.overlay_staging_mapped = nullptr;
    }
    if (p.overlay_staging != VK_NULL_HANDLE) {
        vkDestroyBuffer(p.device, p.overlay_staging, nullptr);
        p.overlay_staging = VK_NULL_HANDLE;
    }
    if (p.overlay_staging_memory != VK_NULL_HANDLE) {
        vkFreeMemory(p.device, p.overlay_staging_memory, nullptr);
        p.overlay_staging_memory = VK_NULL_HANDLE;
    }
    p.overlay_staging_size = 0;

    VkBufferCreateInfo buffer_info = {};
    buffer_info.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
    buffer_info.size = size;
    buffer_info.usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT;
    buffer_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    if (vkCreateBuffer(p.device, &buffer_info, nullptr, &p.overlay_staging) !=
        VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetBufferMemoryRequirements(p.device, p.overlay_staging, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex =
        find_memory_type(requirements.memoryTypeBits,
                         VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                             VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr,
                         &p.overlay_staging_memory) != VK_SUCCESS) {
        return false;
    }

    if (vkBindBufferMemory(p.device, p.overlay_staging,
                           p.overlay_staging_memory, 0) != VK_SUCCESS ||
        vkMapMemory(p.device, p.overlay_staging_memory, 0, VK_WHOLE_SIZE, 0,
                    &p.overlay_staging_mapped) != VK_SUCCESS) {
        return false;
    }

    p.overlay_staging_size = size;
    return true;
}

/*
 * Records the upload of a changed overlay panel. Called before the render pass
 * on the frame's command buffer; the previous filter pass was waited at the
 * start of this frame, so the staging buffer and image are free.
 */
bool record_overlay_upload(VkCommandBuffer cmd, const XemuOverlayFrame *overlay)
{
    Presenter &p = g_presenter;

    if (overlay == nullptr || overlay->pixels == nullptr ||
        overlay->serial == p.overlay_serial) {
        return false;
    }

    uint32_t width = static_cast<uint32_t>(overlay->width);
    uint32_t height = static_cast<uint32_t>(overlay->height);
    if (width == 0 || height == 0) {
        return false;
    }

    if (p.overlay_image == VK_NULL_HANDLE || width != p.overlay_width ||
        height != p.overlay_height) {
        if (!create_overlay_image(width, height)) {
            return false;
        }
    }

    VkDeviceSize size = (VkDeviceSize)width * height * 4;
    if (!ensure_overlay_staging(size)) {
        return false;
    }
    memcpy(p.overlay_staging_mapped, overlay->pixels, (size_t)size);

    VkImageMemoryBarrier barrier = {};
    barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
    barrier.oldLayout = p.overlay_serial == 0
                            ? VK_IMAGE_LAYOUT_UNDEFINED
                            : VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.image = p.overlay_image;
    barrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    barrier.subresourceRange.levelCount = 1;
    barrier.subresourceRange.layerCount = 1;
    barrier.srcAccessMask = p.overlay_serial == 0
                                ? 0
                                : VK_ACCESS_SHADER_READ_BIT;
    barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;

    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                         VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0,
                         nullptr, 1, &barrier);

    VkBufferImageCopy region = {};
    region.imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    region.imageSubresource.layerCount = 1;
    region.imageExtent = { width, height, 1 };
    vkCmdCopyBufferToImage(cmd, p.overlay_staging, p.overlay_image,
                           VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);

    barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    barrier.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
    barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_TRANSFER_BIT,
                         VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT, 0, 0, nullptr,
                         0, nullptr, 1, &barrier);

    p.overlay_serial = overlay->serial;
    return true;
}

void destroy_overlay_resources()
{
    Presenter &p = g_presenter;

    if (p.overlay_staging_mapped != nullptr) {
        vkUnmapMemory(p.device, p.overlay_staging_memory);
        p.overlay_staging_mapped = nullptr;
    }
    if (p.overlay_staging != VK_NULL_HANDLE) {
        vkDestroyBuffer(p.device, p.overlay_staging, nullptr);
        p.overlay_staging = VK_NULL_HANDLE;
    }
    if (p.overlay_staging_memory != VK_NULL_HANDLE) {
        vkFreeMemory(p.device, p.overlay_staging_memory, nullptr);
        p.overlay_staging_memory = VK_NULL_HANDLE;
    }
    p.overlay_staging_size = 0;
    destroy_image(&p.overlay_image, &p.overlay_memory, &p.overlay_view);
    p.overlay_width = 0;
    p.overlay_height = 0;
    p.overlay_serial = 0;
}

void destroy_render_targets()
{
    g_presenter.present_id = 0;
    g_presenter.present_wait_failures = 0;

    for (VkFramebuffer framebuffer : g_presenter.framebuffers) {
        vkDestroyFramebuffer(g_presenter.device, framebuffer, nullptr);
    }
    g_presenter.framebuffers.clear();

    for (VkImageView view : g_presenter.image_views) {
        vkDestroyImageView(g_presenter.device, view, nullptr);
    }
    g_presenter.image_views.clear();
    g_presenter.images.clear();

    if (g_presenter.swapchain != VK_NULL_HANDLE) {
        vkDestroySwapchainKHR(g_presenter.device, g_presenter.swapchain, nullptr);
        g_presenter.swapchain = VK_NULL_HANDLE;
    }

    if (g_presenter.fsr_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(g_presenter.device, g_presenter.fsr_framebuffer,
                             nullptr);
        g_presenter.fsr_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(&g_presenter.fsr_image, &g_presenter.fsr_memory,
                  &g_presenter.fsr_view);
    g_presenter.fsr_extent = { 0, 0 };

    if (g_presenter.down_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(g_presenter.device, g_presenter.down_framebuffer,
                             nullptr);
        g_presenter.down_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(&g_presenter.down_image, &g_presenter.down_memory,
                  &g_presenter.down_view);
    g_presenter.down_extent = { 0, 0 };

    destroy_preset_targets(g_presenter);
}

VkRenderPass create_render_pass(VkFormat format, VkImageLayout final_layout)
{
    VkAttachmentDescription attachment = {};
    attachment.format = format;
    attachment.samples = VK_SAMPLE_COUNT_1_BIT;
    attachment.loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
    attachment.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    attachment.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
    attachment.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
    attachment.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    attachment.finalLayout = final_layout;

    VkAttachmentReference color = {};
    color.attachment = 0;
    color.layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

    VkSubpassDescription subpass = {};
    subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
    subpass.colorAttachmentCount = 1;
    subpass.pColorAttachments = &color;

    VkSubpassDependency dependency = {};
    dependency.srcSubpass = VK_SUBPASS_EXTERNAL;
    dependency.dstSubpass = 0;
    dependency.srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.srcAccessMask = 0;
    dependency.dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;

    VkRenderPassCreateInfo info = {};
    info.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
    info.attachmentCount = 1;
    info.pAttachments = &attachment;
    info.subpassCount = 1;
    info.pSubpasses = &subpass;
    info.dependencyCount = 1;
    info.pDependencies = &dependency;

    VkRenderPass pass = VK_NULL_HANDLE;
    if (vkCreateRenderPass(g_presenter.device, &info, nullptr, &pass) !=
        VK_SUCCESS) {
        return VK_NULL_HANDLE;
    }
    return pass;
}

VkPipeline create_pipeline(VkRenderPass pass, VkShaderModule vertex,
                           VkShaderModule fragment)
{
    VkPipelineShaderStageCreateInfo stages[2] = {};
    stages[0].sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
    stages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
    stages[0].module = vertex;
    stages[0].pName = "main";
    stages[1].sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
    stages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
    stages[1].module = fragment;
    stages[1].pName = "main";

    VkPipelineVertexInputStateCreateInfo vertex_input = {};
    vertex_input.sType =
        VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;

    VkPipelineInputAssemblyStateCreateInfo input_assembly = {};
    input_assembly.sType =
        VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
    input_assembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;

    VkPipelineViewportStateCreateInfo viewport = {};
    viewport.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
    viewport.viewportCount = 1;
    viewport.scissorCount = 1;

    VkPipelineRasterizationStateCreateInfo raster = {};
    raster.sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
    raster.polygonMode = VK_POLYGON_MODE_FILL;
    raster.cullMode = VK_CULL_MODE_NONE;
    raster.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
    raster.lineWidth = 1.0f;

    VkPipelineMultisampleStateCreateInfo multisample = {};
    multisample.sType =
        VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
    multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;

    VkPipelineColorBlendAttachmentState blend_attachment = {};
    blend_attachment.blendEnable = VK_FALSE;
    blend_attachment.colorWriteMask =
        VK_COLOR_COMPONENT_R_BIT | VK_COLOR_COMPONENT_G_BIT |
        VK_COLOR_COMPONENT_B_BIT | VK_COLOR_COMPONENT_A_BIT;

    VkPipelineColorBlendStateCreateInfo blend = {};
    blend.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
    blend.attachmentCount = 1;
    blend.pAttachments = &blend_attachment;

    VkDynamicState dynamic_states[] = { VK_DYNAMIC_STATE_VIEWPORT,
                                        VK_DYNAMIC_STATE_SCISSOR };
    VkPipelineDynamicStateCreateInfo dynamic = {};
    dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
    dynamic.dynamicStateCount = 2;
    dynamic.pDynamicStates = dynamic_states;

    VkGraphicsPipelineCreateInfo info = {};
    info.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
    info.stageCount = 2;
    info.pStages = stages;
    info.pVertexInputState = &vertex_input;
    info.pInputAssemblyState = &input_assembly;
    info.pViewportState = &viewport;
    info.pRasterizationState = &raster;
    info.pMultisampleState = &multisample;
    info.pColorBlendState = &blend;
    info.pDynamicState = &dynamic;
    info.layout = g_presenter.pipeline_layout;
    info.renderPass = pass;
    info.subpass = 0;

    VkPipeline pipeline = VK_NULL_HANDLE;
    if (vkCreateGraphicsPipelines(g_presenter.device, VK_NULL_HANDLE, 1, &info,
                                  nullptr, &pipeline) != VK_SUCCESS) {
        return VK_NULL_HANDLE;
    }
    return pipeline;
}

bool create_device_state(const XGridVulkanFrameInfo *info)
{
    Presenter &p = g_presenter;

    if (p.device == static_cast<VkDevice>(info->device)) {
        return !p.failed;
    }

    p.shutting_down.store(false, std::memory_order_release);
    p.instance = static_cast<VkInstance>(info->instance);
    p.physical_device = static_cast<VkPhysicalDevice>(info->physical_device);
    p.device = static_cast<VkDevice>(info->device);
    p.queue = info->present_queue != nullptr
                  ? static_cast<VkQueue>(info->present_queue)
                  : static_cast<VkQueue>(info->queue);
    p.queue_family = info->queue_family;
    p.present_id_supported = info->present_id_supported != 0;
    p.present_wait_supported = info->present_wait_supported != 0;

    VkCommandPoolCreateInfo pool_info = {};
    pool_info.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
    pool_info.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT |
                      VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
    pool_info.queueFamilyIndex = p.queue_family;
    if (vkCreateCommandPool(p.device, &pool_info, nullptr, &p.command_pool) !=
        VK_SUCCESS) {
        return false;
    }

    VkCommandBufferAllocateInfo cmd_info = {};
    cmd_info.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
    cmd_info.commandPool = p.command_pool;
    cmd_info.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    VkCommandBuffer command_buffers[1 + XEMU_VK_READBACK_SLOTS] = {};
    cmd_info.commandBufferCount = 1 + XEMU_VK_READBACK_SLOTS;
    if (vkAllocateCommandBuffers(p.device, &cmd_info, command_buffers) !=
        VK_SUCCESS) {
        return false;
    }
    p.command_buffer = command_buffers[0];
    for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
        p.readback[i].command = command_buffers[1 + i];
    }

    VkFenceCreateInfo fence_info = {};
    fence_info.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
    fence_info.flags = VK_FENCE_CREATE_SIGNALED_BIT;
    if (vkCreateFence(p.device, &fence_info, nullptr, &p.fence) != VK_SUCCESS) {
        return false;
    }
    for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
        if (vkCreateFence(p.device, &fence_info, nullptr,
                          &p.readback[i].fence) != VK_SUCCESS) {
            return false;
        }
    }

    VkSemaphoreCreateInfo semaphore_info = {};
    semaphore_info.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
    if (vkCreateSemaphore(p.device, &semaphore_info, nullptr,
                          &p.image_available) != VK_SUCCESS ||
        vkCreateSemaphore(p.device, &semaphore_info, nullptr,
                          &p.render_finished) != VK_SUCCESS) {
        return false;
    }
    lock_present_done();
    for (uint32_t i = 0; i < XEMU_VK_PRESENT_DONE_MAX; i++) {
        if (vkCreateSemaphore(p.device, &semaphore_info, nullptr,
                              &p.present_done[i]) != VK_SUCCESS) {
            unlock_present_done();
            return false;
        }
    }
    p.present_done_head = 0;
    p.present_done_count = 0;
    unlock_present_done();

    VkDescriptorSetLayoutBinding bindings[3] = {};
    bindings[0].binding = 0;
    bindings[0].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
    bindings[0].descriptorCount = 1;
    bindings[0].stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;
    bindings[1].binding = 1;
    bindings[1].descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER;
    bindings[1].descriptorCount = 1;
    bindings[1].stageFlags =
        VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;
    bindings[2].binding = 2;
    bindings[2].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
    bindings[2].descriptorCount = 1;
    bindings[2].stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;

    VkDescriptorSetLayoutCreateInfo layout_info = {};
    layout_info.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
    layout_info.bindingCount = 3;
    layout_info.pBindings = bindings;
    if (vkCreateDescriptorSetLayout(p.device, &layout_info, nullptr,
                                    &p.descriptor_layout) != VK_SUCCESS) {
        return false;
    }

    VkDescriptorPoolSize sizes[2] = {};
    sizes[0].type = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
    sizes[0].descriptorCount = 6;
    sizes[1].type = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER;
    sizes[1].descriptorCount = 3;

    VkDescriptorPoolCreateInfo pool_create = {};
    pool_create.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
    pool_create.maxSets = 3;
    pool_create.poolSizeCount = 2;
    pool_create.pPoolSizes = sizes;
    if (vkCreateDescriptorPool(p.device, &pool_create, nullptr,
                               &p.descriptor_pool) != VK_SUCCESS) {
        return false;
    }

    VkDescriptorSetLayout layouts[3] = { p.descriptor_layout,
                                         p.descriptor_layout,
                                         p.descriptor_layout };
    VkDescriptorSetAllocateInfo set_info = {};
    set_info.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
    set_info.descriptorPool = p.descriptor_pool;
    set_info.descriptorSetCount = 3;
    set_info.pSetLayouts = layouts;
    if (vkAllocateDescriptorSets(p.device, &set_info, p.descriptor_sets) !=
        VK_SUCCESS) {
        return false;
    }

    VkSamplerCreateInfo sampler_info = {};
    sampler_info.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
    sampler_info.addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
    sampler_info.addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
    sampler_info.addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
    sampler_info.maxLod = 0.0f;

    sampler_info.magFilter = VK_FILTER_LINEAR;
    sampler_info.minFilter = VK_FILTER_LINEAR;
    if (vkCreateSampler(p.device, &sampler_info, nullptr, &p.linear_sampler) !=
        VK_SUCCESS) {
        return false;
    }

    sampler_info.magFilter = VK_FILTER_NEAREST;
    sampler_info.minFilter = VK_FILTER_NEAREST;
    if (vkCreateSampler(p.device, &sampler_info, nullptr, &p.nearest_sampler) !=
        VK_SUCCESS) {
        return false;
    }

    VkPipelineLayoutCreateInfo pipeline_layout = {};
    pipeline_layout.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
    pipeline_layout.setLayoutCount = 1;
    pipeline_layout.pSetLayouts = &p.descriptor_layout;
    if (vkCreatePipelineLayout(p.device, &pipeline_layout, nullptr,
                               &p.pipeline_layout) != VK_SUCCESS) {
        return false;
    }

    VkBufferCreateInfo buffer_info = {};
    buffer_info.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
    buffer_info.size = kParamsStride * 3;
    buffer_info.usage = VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
    buffer_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    if (vkCreateBuffer(p.device, &buffer_info, nullptr, &p.params_buffer) !=
        VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetBufferMemoryRequirements(p.device, p.params_buffer, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex =
        find_memory_type(requirements.memoryTypeBits,
                         VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                             VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr, &p.params_memory) !=
            VK_SUCCESS) {
        return false;
    }

    vkBindBufferMemory(p.device, p.params_buffer, p.params_memory, 0);
    if (vkMapMemory(p.device, p.params_memory, 0, VK_WHOLE_SIZE, 0,
                    &p.params_mapped) != VK_SUCCESS) {
        return false;
    }
    memset(p.params_mapped, 0, kParamsStride * 3);

    /*
     * Binding 2 must always reference a valid sampled image even while the
     * overlays are off, so start with a transparent 1x1 panel and move it to
     * the sampled layout before the first draw.
     */
    if (!create_overlay_image(1, 1) || !transition_overlay_placeholder()) {
        return false;
    }
    p.overlay_serial = UINT32_MAX;

    return true;
}

bool ensure_display_view(const XGridFrameSurface *frame)
{
    Presenter &p = g_presenter;

    if (p.display_view != VK_NULL_HANDLE && p.display_image ==
            frame_image(frame)) {
        return true;
    }

    if (p.display_view != VK_NULL_HANDLE) {
        vkDestroyImageView(p.device, p.display_view, nullptr);
        p.display_view = VK_NULL_HANDLE;
    }

    p.display_image = frame_image(frame);
    p.display_width = frame->width;
    p.display_height = frame->height;

    VkImageViewCreateInfo view_info = {};
    view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
    view_info.image = p.display_image;
    view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
    view_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    view_info.subresourceRange.levelCount = 1;
    view_info.subresourceRange.layerCount = 1;

    return vkCreateImageView(p.device, &view_info, nullptr, &p.display_view) ==
           VK_SUCCESS;
}

struct FrameReady {
    VkSemaphore semaphore = VK_NULL_HANDLE;
    uint64_t value = 0;
};

FrameReady get_frame_ready(const XGridFrameSurface *frame)
{
    FrameReady ready;

    if (frame != nullptr && frame->vulkan != nullptr &&
        frame->vulkan->ready_semaphore != 0 &&
        frame->vulkan->ready_value != 0) {
        ready.semaphore = reinterpret_cast<VkSemaphore>(
            static_cast<uintptr_t>(frame->vulkan->ready_semaphore));
        ready.value = frame->vulkan->ready_value;
    }
    return ready;
}

bool wait_display_fence(const XGridFrameSurface *frame)
{
    Presenter &p = g_presenter;

    if (frame->fence == 0) {
        return true;
    }

    VkFence fence =
        reinterpret_cast<VkFence>(static_cast<uintptr_t>(frame->fence));
    VkResult result = vkWaitForFences(p.device, 1, &fence, VK_TRUE, UINT64_MAX);
    if (result != VK_SUCCESS) {
        p.failed = true;
        log_error("Vulkan display fence failed", result);
        return false;
    }
    return true;
}

/*
 * VRR is driver-paced, but keep at most two frames in flight so the CPU does
 * not run ahead of the display. The wait is optional and bounded; after three
 * timeouts the presenter falls back to the driver's own pacing.
 */
VkResult wait_for_present(void)
{
    Presenter &p = g_presenter;

    if (!p.present_wait_supported || p.requested_mode.load() != 4 ||
        p.present_wait_failures >= 3 || p.present_id <= 1) {
        return VK_SUCCESS;
    }

    VkResult result = vkWaitForPresentKHR(p.device, p.swapchain,
                                          p.present_id - 1, 100000000);
    if (result == VK_SUCCESS) {
        return result;
    }
    if (result == VK_TIMEOUT) {
        p.present_wait_failures++;
        if (p.present_wait_failures == 3) {
            fprintf(stderr, "[vk present] present wait timed out; using "
                            "driver pacing\n");
        }
        return VK_SUCCESS;
    }
    if (result == VK_ERROR_OUT_OF_DATE_KHR) {
        return result;
    }

    p.present_wait_failures++;
    if (p.present_wait_failures == 3) {
        fprintf(stderr, "[vk present] present wait failed; using driver "
                        "pacing\n");
    }
    return VK_SUCCESS;
}

static void destroy_fsr_target(Presenter &p)
{
    if (p.fsr_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(p.device, p.fsr_framebuffer, nullptr);
        p.fsr_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(&p.fsr_image, &p.fsr_memory, &p.fsr_view);
    p.fsr_extent = { 0, 0 };
}

bool ensure_fsr_target(uint32_t width, uint32_t height)
{
    Presenter &p = g_presenter;

    if (p.fsr_image != VK_NULL_HANDLE && p.fsr_extent.width == width &&
        p.fsr_extent.height == height) {
        return true;
    }

    /*
     * A previous frame may still sample or render into the target. Wait for
     * the device before destroying it; an aspect/fit change can resize the
     * target without resizing the swapchain, so ensure_swapchain's own wait is
     * not always on this path.
     */
    if (p.fsr_image != VK_NULL_HANDLE || p.fsr_framebuffer != VK_NULL_HANDLE) {
        xemu_vk_queue_lock();
        vkDeviceWaitIdle(p.device);
        xemu_vk_queue_unlock();
    }
    destroy_fsr_target(p);

    VkImageCreateInfo image_info = {};
    image_info.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
    image_info.imageType = VK_IMAGE_TYPE_2D;
    image_info.extent.width = width;
    image_info.extent.height = height;
    image_info.extent.depth = 1;
    image_info.mipLevels = 1;
    image_info.arrayLayers = 1;
    image_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    image_info.tiling = VK_IMAGE_TILING_OPTIMAL;
    image_info.usage = VK_IMAGE_USAGE_SAMPLED_BIT |
                       VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
    image_info.samples = VK_SAMPLE_COUNT_1_BIT;
    image_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    if (vkCreateImage(p.device, &image_info, nullptr, &p.fsr_image) !=
        VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetImageMemoryRequirements(p.device, p.fsr_image, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex =
        find_memory_type(requirements.memoryTypeBits,
                         VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr, &p.fsr_memory) !=
            VK_SUCCESS ||
        vkBindImageMemory(p.device, p.fsr_image, p.fsr_memory, 0) !=
            VK_SUCCESS) {
        destroy_fsr_target(p);
        return false;
    }

    VkImageViewCreateInfo view_info = {};
    view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
    view_info.image = p.fsr_image;
    view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
    view_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    view_info.subresourceRange.levelCount = 1;
    view_info.subresourceRange.layerCount = 1;
    if (vkCreateImageView(p.device, &view_info, nullptr, &p.fsr_view) !=
        VK_SUCCESS) {
        destroy_fsr_target(p);
        return false;
    }

    VkFramebufferCreateInfo fb_info = {};
    fb_info.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
    fb_info.renderPass = p.fsr_pass;
    fb_info.attachmentCount = 1;
    fb_info.pAttachments = &p.fsr_view;
    fb_info.width = width;
    fb_info.height = height;
    fb_info.layers = 1;
    if (vkCreateFramebuffer(p.device, &fb_info, nullptr, &p.fsr_framebuffer) !=
        VK_SUCCESS) {
        destroy_fsr_target(p);
        return false;
    }

    p.fsr_extent = { width, height };
    return true;
}

static void destroy_down_target(Presenter &p)
{
    if (p.down_framebuffer != VK_NULL_HANDLE) {
        vkDestroyFramebuffer(p.device, p.down_framebuffer, nullptr);
        p.down_framebuffer = VK_NULL_HANDLE;
    }
    destroy_image(&p.down_image, &p.down_memory, &p.down_view);
    p.down_extent = { 0, 0 };
}

bool ensure_down_target(uint32_t width, uint32_t height)
{
    Presenter &p = g_presenter;

    if (p.down_image != VK_NULL_HANDLE && p.down_extent.width == width &&
        p.down_extent.height == height) {
        return true;
    }

    /*
     * The previous filter may still read the target. Wait for it before
     * replacing the image or framebuffer.
     */
    if (p.down_image != VK_NULL_HANDLE || p.down_framebuffer != VK_NULL_HANDLE) {
        xemu_vk_queue_lock();
        vkDeviceWaitIdle(p.device);
        xemu_vk_queue_unlock();
    }
    destroy_down_target(p);

    VkImageCreateInfo image_info = {};
    image_info.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
    image_info.imageType = VK_IMAGE_TYPE_2D;
    image_info.extent.width = width;
    image_info.extent.height = height;
    image_info.extent.depth = 1;
    image_info.mipLevels = 1;
    image_info.arrayLayers = 1;
    image_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    image_info.tiling = VK_IMAGE_TILING_OPTIMAL;
    image_info.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    image_info.usage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                       VK_IMAGE_USAGE_SAMPLED_BIT;
    image_info.samples = VK_SAMPLE_COUNT_1_BIT;
    image_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    if (vkCreateImage(p.device, &image_info, nullptr, &p.down_image) !=
        VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetImageMemoryRequirements(p.device, p.down_image, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    alloc_info.memoryTypeIndex = find_memory_type(
        requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX ||
        vkAllocateMemory(p.device, &alloc_info, nullptr, &p.down_memory) !=
            VK_SUCCESS ||
        vkBindImageMemory(p.device, p.down_image, p.down_memory, 0) !=
            VK_SUCCESS) {
        destroy_down_target(p);
        return false;
    }

    VkImageViewCreateInfo view_info = {};
    view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
    view_info.image = p.down_image;
    view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
    view_info.format = VK_FORMAT_R8G8B8A8_UNORM;
    view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    view_info.subresourceRange.levelCount = 1;
    view_info.subresourceRange.layerCount = 1;
    if (vkCreateImageView(p.device, &view_info, nullptr, &p.down_view) !=
        VK_SUCCESS) {
        destroy_down_target(p);
        return false;
    }

    VkFramebufferCreateInfo fb_info = {};
    fb_info.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
    fb_info.renderPass = p.fsr_pass;
    fb_info.attachmentCount = 1;
    fb_info.pAttachments = &p.down_view;
    fb_info.width = width;
    fb_info.height = height;
    fb_info.layers = 1;
    if (vkCreateFramebuffer(p.device, &fb_info, nullptr, &p.down_framebuffer) !=
        VK_SUCCESS) {
        destroy_down_target(p);
        return false;
    }

    p.down_extent = { width, height };
    return true;
}

#ifdef _WIN32
/*
 * The Vulkan WSI on Windows can list HDR10 formats even while the desktop is
 * in SDR mode. Presenting PQ there looks washed out, so require the Win32
 * advanced-colour state for the monitor that owns the game window.
 */
bool display_hdr_enabled(void)
{
    XGridHostWindow *window = xemu_get_host_window();
    if (window == nullptr) {
        return false;
    }
    HWND hwnd = (HWND)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_WIN32_HWND);
    if (hwnd == nullptr) {
        return false;
    }

    HMONITOR monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
    MONITORINFOEXW monitor_info = {};
    monitor_info.cbSize = sizeof(monitor_info);
    if (!GetMonitorInfoW(monitor, &monitor_info)) {
        return false;
    }

    UINT32 path_count = 0;
    UINT32 mode_count = 0;
    if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &path_count,
                                    &mode_count) != ERROR_SUCCESS) {
        return false;
    }
    std::vector<DISPLAYCONFIG_PATH_INFO> paths(path_count);
    std::vector<DISPLAYCONFIG_MODE_INFO> modes(mode_count);
    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &path_count, paths.data(),
                           &mode_count, modes.data(),
                           nullptr) != ERROR_SUCCESS) {
        return false;
    }

    for (UINT32 i = 0; i < path_count; i++) {
        DISPLAYCONFIG_SOURCE_DEVICE_NAME source = {};
        source.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
        source.header.size = sizeof(source);
        source.header.adapterId = paths[i].sourceInfo.adapterId;
        source.header.id = paths[i].sourceInfo.id;
        if (DisplayConfigGetDeviceInfo(&source.header) != ERROR_SUCCESS ||
            lstrcmpiW(source.viewGdiDeviceName, monitor_info.szDevice) != 0) {
            continue;
        }

        DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO color = {};
        color.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
        color.header.size = sizeof(color);
        color.header.adapterId = paths[i].targetInfo.adapterId;
        color.header.id = paths[i].targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&color.header) != ERROR_SUCCESS) {
            return false;
        }
        return color.advancedColorSupported && color.advancedColorEnabled;
    }
    return false;
}
#else
bool display_hdr_enabled(void)
{
    return true;
}
#endif

VkSurfaceFormatKHR choose_surface_format(
    const std::vector<VkSurfaceFormatKHR> &formats, int requested_mode)
{
    int mode = requested_mode < 0 || requested_mode > 2 ? 0 : requested_mode;
    if (mode != 0 && !display_hdr_enabled()) {
        fprintf(stderr,
                "[vk present] HDR is not enabled for this display; using SDR\n");
        mode = 0;
    }

    if (mode == 2) {
        for (const VkSurfaceFormatKHR &format : formats) {
            if (format.format == VK_FORMAT_R16G16B16A16_SFLOAT &&
                format.colorSpace == VK_COLOR_SPACE_EXTENDED_SRGB_LINEAR_EXT) {
                g_presenter.hdr_mode = 2;
                return format;
            }
        }
        fprintf(stderr,
                "[vk present] scRGB surface format unavailable; trying HDR10\n");
        mode = 1;
    }

    if (mode == 1) {
        for (const VkSurfaceFormatKHR &format : formats) {
            if ((format.format == VK_FORMAT_A2B10G10R10_UNORM_PACK32 ||
                 format.format == VK_FORMAT_A2R10G10B10_UNORM_PACK32) &&
                format.colorSpace == VK_COLOR_SPACE_HDR10_ST2084_EXT) {
                g_presenter.hdr_mode = 1;
                return format;
            }
        }
        fprintf(stderr,
                "[vk present] HDR10 surface format unavailable; using SDR\n");
    }

    g_presenter.hdr_mode = 0;
    for (const VkSurfaceFormatKHR &format : formats) {
        if (format.format == VK_FORMAT_B8G8R8A8_UNORM &&
            format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) {
            return format;
        }
    }
    return formats[0];
}

VkCompositeAlphaFlagBitsKHR
choose_composite_alpha(const VkSurfaceCapabilitiesKHR &caps)
{
    static const VkCompositeAlphaFlagBitsKHR candidates[] = {
        VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
        VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR,
        VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
        VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR,
    };

    for (VkCompositeAlphaFlagBitsKHR candidate : candidates) {
        if (caps.supportedCompositeAlpha & candidate) {
            return candidate;
        }
    }
    return VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
}

static uint32_t present_mode_kind(int requested_mode,
                                  VkPresentModeKHR selected_mode)
{
    if (selected_mode == VK_PRESENT_MODE_IMMEDIATE_KHR) {
        /* VRR uses immediate presentation plus the driver's refresh control. */
        return requested_mode == 4 ? 4 : 3;
    }
    return selected_mode == VK_PRESENT_MODE_MAILBOX_KHR ? 2 : 1;
}

bool ensure_swapchain(int width, int height, bool force = false)
{
    Presenter &p = g_presenter;

    if (p.failed || p.surface == VK_NULL_HANDLE || width <= 0 || height <= 0) {
        return false;
    }

    VkSurfaceCapabilitiesKHR caps;
    if (vkGetPhysicalDeviceSurfaceCapabilitiesKHR(p.physical_device, p.surface,
                                                  &caps) != VK_SUCCESS) {
        return false;
    }

    VkExtent2D extent = { static_cast<uint32_t>(width),
                          static_cast<uint32_t>(height) };
    if (caps.currentExtent.width != UINT32_MAX) {
        extent = caps.currentExtent;
    } else {
        extent.width = std::min(std::max(extent.width,
                                         caps.minImageExtent.width),
                                caps.maxImageExtent.width);
        extent.height = std::min(std::max(extent.height,
                                          caps.minImageExtent.height),
                                 caps.maxImageExtent.height);
    }

    /*
     * A minimized window reports a zero current extent. Creating a swapchain
     * with a zero image extent is invalid; retry once the window is visible.
     */
    if (extent.width == 0 || extent.height == 0) {
        return false;
    }

    /*
     * present.mode: 0 auto (follow the legacy vsync toggle), 1 vsync,
     * 2 mailbox, 3 immediate, 4 VRR. VRR uses immediate presentation and lets
     * the OS/driver vary the refresh; an unsupported request falls back to the
     * next usable mode.
     */
    int requested_mode = xgrid_setting_get(XGRID_SETTING_PRESENT_MODE, nullptr);
    if (requested_mode <= 0) {
        requested_mode = g_config.display.window.vsync ? 1 : 3;
    }
    const bool mode_changed = p.requested_mode != (uint32_t)requested_mode;

    if (!force && p.swapchain != VK_NULL_HANDLE &&
        p.extent.width == extent.width && p.extent.height == extent.height &&
        !mode_changed) {
        return true;
    }
    if (mode_changed) {
        p.logged_swapchain = false;
    }

    xemu_vk_queue_lock();
    vkDeviceWaitIdle(p.device);
    xemu_vk_queue_unlock();
    destroy_render_targets();

    uint32_t format_count = 0;
    vkGetPhysicalDeviceSurfaceFormatsKHR(p.physical_device, p.surface,
                                         &format_count, nullptr);
    if (format_count == 0) {
        return false;
    }
    std::vector<VkSurfaceFormatKHR> formats(format_count);
    vkGetPhysicalDeviceSurfaceFormatsKHR(p.physical_device, p.surface,
                                         &format_count, formats.data());
    int hdr_mode = xgrid_setting_get(XGRID_SETTING_PRESENT_HDR_MODE, nullptr);
    if (hdr_mode == 0 &&
        xgrid_setting_get(XGRID_SETTING_PRESENT_HDR, nullptr) != 0) {
        hdr_mode = 1;
    }
    VkSurfaceFormatKHR surface_format =
        choose_surface_format(formats, hdr_mode);

    uint32_t image_count = caps.minImageCount + 1;
    if (caps.maxImageCount > 0 && image_count > caps.maxImageCount) {
        image_count = caps.maxImageCount;
    }

    uint32_t present_mode_count = 0;
    vkGetPhysicalDeviceSurfacePresentModesKHR(p.physical_device, p.surface,
                                               &present_mode_count, nullptr);
    std::vector<VkPresentModeKHR> present_modes(present_mode_count);
    vkGetPhysicalDeviceSurfacePresentModesKHR(p.physical_device, p.surface,
                                               &present_mode_count,
                                               present_modes.data());

    p.requested_mode = (uint32_t)requested_mode;

    VkPresentModeKHR present_mode = VK_PRESENT_MODE_FIFO_KHR;
    if (requested_mode == 2) {
        for (VkPresentModeKHR mode : present_modes) {
            if (mode == VK_PRESENT_MODE_MAILBOX_KHR) {
                present_mode = mode;
                break;
            }
        }
        if (present_mode == VK_PRESENT_MODE_FIFO_KHR) {
            for (VkPresentModeKHR mode : present_modes) {
                if (mode == VK_PRESENT_MODE_IMMEDIATE_KHR) {
                    present_mode = mode;
                    break;
                }
            }
        }
    } else if (requested_mode == 3 || requested_mode == 4) {
        for (VkPresentModeKHR mode : present_modes) {
            if (mode == VK_PRESENT_MODE_IMMEDIATE_KHR) {
                present_mode = mode;
                break;
            }
        }
        if (present_mode == VK_PRESENT_MODE_FIFO_KHR) {
            for (VkPresentModeKHR mode : present_modes) {
                if (mode == VK_PRESENT_MODE_MAILBOX_KHR) {
                    present_mode = mode;
                    break;
                }
            }
        }
    }

    if (requested_mode == 4) {
        fprintf(stderr,
                "[vk present] VRR requested; using %s presentation and the "
                "driver's variable refresh control\n",
                present_mode == VK_PRESENT_MODE_IMMEDIATE_KHR
                    ? "immediate"
                    : present_mode == VK_PRESENT_MODE_MAILBOX_KHR ? "mailbox"
                                                                  : "fifo");
    }

    p.active_mode = present_mode_kind(requested_mode, present_mode);

    VkSwapchainCreateInfoKHR swapchain_info = {};
    swapchain_info.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR;
    swapchain_info.surface = p.surface;
    swapchain_info.minImageCount = image_count;
    swapchain_info.imageFormat = surface_format.format;
    swapchain_info.imageColorSpace = surface_format.colorSpace;
    swapchain_info.imageExtent = extent;
    swapchain_info.imageArrayLayers = 1;
    swapchain_info.imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
    swapchain_info.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE;
    swapchain_info.preTransform = caps.currentTransform;
    swapchain_info.compositeAlpha = choose_composite_alpha(caps);
    swapchain_info.presentMode = present_mode;
    swapchain_info.clipped = VK_TRUE;

    if (vkCreateSwapchainKHR(p.device, &swapchain_info, nullptr,
                             &p.swapchain) != VK_SUCCESS) {
        p.swapchain = VK_NULL_HANDLE;
        return false;
    }
    p.swapchain_format = surface_format.format;
    p.extent = extent;

    uint32_t count = 0;
    vkGetSwapchainImagesKHR(p.device, p.swapchain, &count, nullptr);
    p.images.resize(count);
    vkGetSwapchainImagesKHR(p.device, p.swapchain, &count, p.images.data());

    p.image_views.resize(count, VK_NULL_HANDLE);
    p.framebuffers.resize(count, VK_NULL_HANDLE);

    for (uint32_t i = 0; i < count; i++) {
        VkImageViewCreateInfo view_info = {};
        view_info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        view_info.image = p.images[i];
        view_info.viewType = VK_IMAGE_VIEW_TYPE_2D;
        view_info.format = p.swapchain_format;
        view_info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
        view_info.subresourceRange.levelCount = 1;
        view_info.subresourceRange.layerCount = 1;
        if (vkCreateImageView(p.device, &view_info, nullptr,
                              &p.image_views[i]) != VK_SUCCESS) {
            return false;
        }
    }

    if (p.swapchain_pass == VK_NULL_HANDLE) {
        p.swapchain_pass = create_render_pass(
            p.swapchain_format, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR);        p.fsr_pass = create_render_pass(VK_FORMAT_R8G8B8A8_UNORM,
                                        VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);

        VkShaderModule vertex = xgrid_vk_compile_display_shader(
            p.device, false, vertex_shader);
        VkShaderModule fragment = xgrid_vk_compile_display_shader(
            p.device, true, fragment_shader);
        if (vertex == VK_NULL_HANDLE || fragment == VK_NULL_HANDLE) {
            if (vertex != VK_NULL_HANDLE) {
                vkDestroyShaderModule(p.device, vertex, nullptr);
            }
            if (fragment != VK_NULL_HANDLE) {
                vkDestroyShaderModule(p.device, fragment, nullptr);
            }
            log_once("display shader compilation failed");
            return false;
        }

        p.swapchain_pipeline = create_pipeline(p.swapchain_pass, vertex,
                                               fragment);
        p.fsr_pipeline = create_pipeline(p.fsr_pass, vertex, fragment);
        vkDestroyShaderModule(p.device, vertex, nullptr);
        vkDestroyShaderModule(p.device, fragment, nullptr);

        if (p.swapchain_pipeline == VK_NULL_HANDLE ||
            p.fsr_pipeline == VK_NULL_HANDLE) {
            log_once("display pipeline creation failed");
            return false;
        }
    }

    for (uint32_t i = 0; i < count; i++) {
        VkFramebufferCreateInfo fb_info = {};
        fb_info.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        fb_info.renderPass = p.swapchain_pass;
        fb_info.attachmentCount = 1;
        fb_info.pAttachments = &p.image_views[i];
        fb_info.width = extent.width;
        fb_info.height = extent.height;
        fb_info.layers = 1;
        if (vkCreateFramebuffer(p.device, &fb_info, nullptr,
                                &p.framebuffers[i]) != VK_SUCCESS) {
            return false;
        }
    }

    if (!p.logged_swapchain) {
        static const char *const requested_names[] = {
            "auto", "vsync", "mailbox", "immediate", "vrr",
        };
        const char *mode_name =
            present_mode == VK_PRESENT_MODE_IMMEDIATE_KHR
                ? "immediate"
                : present_mode == VK_PRESENT_MODE_MAILBOX_KHR ? "mailbox"
                                                              : "fifo";

        p.logged_swapchain = true;
        fprintf(stderr, "[vk present] swapchain %ux%u format=%d images=%u "
                        "mode=%s requested=%s hdr=%d wait=%d\n",
                extent.width, extent.height, (int)p.swapchain_format, count,
                mode_name, requested_names[requested_mode], p.hdr_mode.load(),
                p.present_wait_supported && requested_mode == 4 ? 1 : 0);
    }

    return true;
}

void write_overlay_descriptor(VkDescriptorSet set)
{
    Presenter &p = g_presenter;

    if (set == VK_NULL_HANDLE || p.overlay_view == VK_NULL_HANDLE) {
        return;
    }

    VkDescriptorImageInfo image_info = {};
    image_info.imageView = p.overlay_view;
    image_info.sampler = p.nearest_sampler;
    image_info.imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

    VkWriteDescriptorSet write = {};
    write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
    write.dstSet = set;
    write.dstBinding = 2;
    write.descriptorCount = 1;
    write.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
    write.pImageInfo = &image_info;

    vkUpdateDescriptorSets(p.device, 1, &write, 0, nullptr);
}

void write_descriptor(VkDescriptorSet set, VkImageView view, VkSampler sampler,
                      uint32_t offset)
{
    VkDescriptorImageInfo image_info = {};
    image_info.imageView = view;
    image_info.sampler = sampler;
    image_info.imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

    VkDescriptorBufferInfo buffer_info = {};
    buffer_info.buffer = g_presenter.params_buffer;
    buffer_info.offset = offset;
    buffer_info.range = sizeof(PresentParams);

    VkWriteDescriptorSet writes[2] = {};
    writes[0].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
    writes[0].dstSet = set;
    writes[0].dstBinding = 0;
    writes[0].descriptorCount = 1;
    writes[0].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
    writes[0].pImageInfo = &image_info;
    writes[1].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
    writes[1].dstSet = set;
    writes[1].dstBinding = 1;
    writes[1].descriptorCount = 1;
    writes[1].descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER;
    writes[1].pBufferInfo = &buffer_info;

    vkUpdateDescriptorSets(g_presenter.device, 2, writes, 0, nullptr);
    write_overlay_descriptor(set);
}

void fill_params(PresentParams *params, int filter, int pass, bool flip,
                 const float scale[2], uint32_t frame_width,
                 uint32_t frame_height, float overscan,
                 const float downsample_span[2], bool downsample_pass,
                 const XemuOverlayFrame *overlay, uint32_t surface_width,
                 uint32_t surface_height)
{
    memset(params, 0, sizeof(*params));

    int brightness = 0;
    int contrast = 0;
    int saturation = 0;
    int gamma = 100;
    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);
    params->color_adjust[0] = brightness / 100.0f;
    params->color_adjust[1] = contrast / 100.0f;
    params->color_adjust[2] = saturation / 100.0f;
    params->color_adjust[3] = gamma / 100.0f;

    params->frame_size[0] = static_cast<float>(frame_width);
    params->frame_size[1] = static_cast<float>(frame_height);
    params->overscan = overscan;
    params->fxaa = xgrid_present_fxaa() ? 1.0f : 0.0f;
    params->filter = filter;
    params->pass = pass;
    params->flip = flip ? 1 : 0;

    int crop[4] = { 0, 0, 0, 0 };
    xgrid_present_crop(&crop[0], &crop[1], &crop[2], &crop[3]);
    params->crop[0] = static_cast<float>(crop[0]) / 640.0f;
    params->crop[1] = static_cast<float>(crop[1]) / 640.0f;
    params->crop[2] = static_cast<float>(crop[2]) / 480.0f;
    params->crop[3] = static_cast<float>(crop[3]) / 480.0f;
    if (downsample_span != nullptr) {
        params->downsample[0] = downsample_span[0];
        params->downsample[1] = downsample_span[1];
    }
    params->downsample[2] = downsample_pass ? 1.0f : 0.0f;

    if ((pass == 0 && filter == XGRID_FILTER_FSR) || downsample_pass) {
        params->scale_offset[0] = 1.0f;
        params->scale_offset[1] = 1.0f;
    } else {
        params->scale_offset[0] = scale[0];
        params->scale_offset[1] = scale[1];
    }
    params->tex_scale_offset[0] = 1.0f;
    params->tex_scale_offset[1] = 1.0f;

    bool overlay_enabled =
        overlay != nullptr && !(filter == XGRID_FILTER_FSR && pass == 0) &&
        !downsample_pass;
    int image_width =
        (int)std::lround((float)surface_width * std::min(scale[0], 1.0f));
    int image_height =
        (int)std::lround((float)surface_height * std::min(scale[1], 1.0f));
    int image_x = ((int)surface_width - image_width) / 2;
    int image_y = ((int)surface_height - image_height) / 2;
    params->overlay_rect[0] =
        overlay_enabled ? (float)(overlay->x + image_x) : 0.0f;
    params->overlay_rect[1] =
        overlay_enabled ? (float)(overlay->y + image_y) : 0.0f;
    params->overlay_rect[2] = overlay_enabled ? (float)overlay->width : 0.0f;
    params->overlay_rect[3] = overlay_enabled ? (float)overlay->height : 0.0f;
    params->overlay_params[0] = (float)surface_width;
    params->overlay_params[1] = (float)surface_height;
    params->overlay_params[2] = overlay_enabled ? 1.0f : 0.0f;
    params->overlay_params[3] = 0.0f;

    params->hdr_params[0] = g_presenter.hdr_mode != 0 ? 1.0f : 0.0f;
    params->hdr_params[1] = (float)std::max(
        100, xgrid_setting_get(XGRID_SETTING_PRESENT_PAPER_WHITE, nullptr));
    params->hdr_params[2] = (float)std::max(
        400, xgrid_setting_get(XGRID_SETTING_PRESENT_PEAK_WHITE, nullptr));
    params->hdr_params[3] = (float)g_presenter.hdr_mode;
    params->tone_params[0] =
        (float)xgrid_setting_get(XGRID_SETTING_PRESENT_TONE_MAP, nullptr);

    const uint8_t *palette = nv2a_get_dac_palette();
    for (int i = 0; i < 256; i++) {
        params->palette[i * 4] = (uint32_t)palette[i * 3 + 2] << 16 |
                             (uint32_t)palette[i * 3 + 1] << 8 |
                             (uint32_t)palette[i * 3 + 0];
    }
}

void record_frame(VkCommandBuffer cmd, uint32_t image_index, bool downsample,
                  bool fsr, bool screen_off, const float scale[2],
                  uint32_t down_width, uint32_t down_height,
                  uint32_t fsr_width, uint32_t fsr_height,
                  const XemuOverlayFrame *overlay, bool preset,
                  uint32_t preset_in_width, uint32_t preset_in_height,
                  uint32_t preset_out_width, uint32_t preset_out_height,
                  uint64_t preset_frame, int total_subframes,
                  int current_subframe, bool preset_reuse_input)
{
    Presenter &p = g_presenter;

    VkCommandBufferBeginInfo begin = {};
    begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    vkBeginCommandBuffer(cmd, &begin);

    if (!screen_off) {
        (void)record_overlay_upload(cmd, overlay);
    }

    VkViewport viewport = {};
    viewport.width = static_cast<float>(p.extent.width);
    viewport.height = static_cast<float>(p.extent.height);
    viewport.minDepth = 0.0f;
    viewport.maxDepth = 1.0f;

    VkRect2D scissor = {};
    scissor.extent = p.extent;

    auto image_barrier = [&](VkImage image, VkImageLayout old_layout,
                             VkImageLayout new_layout,
                             VkAccessFlags src_access,
                             VkAccessFlags dst_access,
                             VkPipelineStageFlags src_stage,
                             VkPipelineStageFlags dst_stage) {
        VkImageMemoryBarrier barrier = {};
        barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
        barrier.oldLayout = old_layout;
        barrier.newLayout = new_layout;
        barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.image = image;
        barrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
        barrier.subresourceRange.levelCount = 1;
        barrier.subresourceRange.layerCount = 1;
        barrier.srcAccessMask = src_access;
        barrier.dstAccessMask = dst_access;
        vkCmdPipelineBarrier(cmd, src_stage, dst_stage, 0, 0, nullptr, 0,
                             nullptr, 1, &barrier);
    };

    auto draw_offscreen = [&](VkFramebuffer framebuffer, VkDescriptorSet set,
                              uint32_t target_width,
                              uint32_t target_height) {
        VkRenderPassBeginInfo pass_info = {};
        pass_info.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
        pass_info.renderPass = p.fsr_pass;
        pass_info.framebuffer = framebuffer;
        pass_info.renderArea.extent = { target_width, target_height };
        VkClearValue clear = {};
        pass_info.clearValueCount = 1;
        pass_info.pClearValues = &clear;
        vkCmdBeginRenderPass(cmd, &pass_info, VK_SUBPASS_CONTENTS_INLINE);
        vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                          p.fsr_pipeline);
        vkCmdBindDescriptorSets(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                                p.pipeline_layout, 0, 1, &set, 0, nullptr);
        VkViewport target_viewport = viewport;
        target_viewport.width = static_cast<float>(target_width);
        target_viewport.height = static_cast<float>(target_height);
        vkCmdSetViewport(cmd, 0, 1, &target_viewport);
        VkRect2D target_scissor = { { 0, 0 },
                                    { target_width, target_height } };
        vkCmdSetScissor(cmd, 0, 1, &target_scissor);
        vkCmdDraw(cmd, 3, 1, 0, 0);
        vkCmdEndRenderPass(cmd);
    };

    int fsr_input_set = 0;
    int final_set = fsr ? 1 : 0;
    bool preset_ok = false;

    if (preset && !screen_off) {
        if (!preset_reuse_input) {
            draw_offscreen(p.preset_in_framebuffer, p.descriptor_sets[0],
                           preset_in_width, preset_in_height);
            image_barrier(p.preset_in_image,
                          VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                          VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                          VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT,
                          VK_ACCESS_SHADER_READ_BIT,
                          VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
                          VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT);
        }
        image_barrier(p.preset_out_image, VK_IMAGE_LAYOUT_UNDEFINED,
                      VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, 0,
                      VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT,
                      VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                      VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT);

        libra_image_vk_t input = {
            p.preset_in_image, VK_FORMAT_R8G8B8A8_UNORM, preset_in_width,
            preset_in_height,
        };
        libra_image_vk_t output = {
            p.preset_out_image, VK_FORMAT_R8G8B8A8_UNORM, preset_out_width,
            preset_out_height,
        };
        libra_viewport_t preset_viewport = {};
        preset_viewport.width = preset_out_width;
        preset_viewport.height = preset_out_height;
        frame_vk_opt_t frame_options = {};
        frame_options.version = LIBRASHADER_CURRENT_VERSION;
        frame_options.frame_direction = 1;
        frame_options.total_subframes =
            total_subframes > 0 ? (uint32_t)total_subframes : 1u;
        frame_options.current_subframe =
            current_subframe > 0 ? (uint32_t)current_subframe : 1u;
        frame_options.frames_per_second = 60.0f;
        frame_options.color_space = LIBRA_COLOR_SPACE_SDR;
        libra_error_t error = p.libra.vk_filter_chain_frame(
            &p.preset_chain, cmd, (size_t)preset_frame, input, output,
            &preset_viewport, nullptr, &frame_options);
        if (error != nullptr) {
            char why[256];
            library_error_text("a frame", error, why, sizeof(why));
            fprintf(stderr, "[vk present] shader preset frame failed: %s\n",
                    why);
            p.preset_frame_error = true;
        } else {
            image_barrier(p.preset_out_image,
                          VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                          VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                          VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT,
                          VK_ACCESS_SHADER_READ_BIT,
                          VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
                          VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT);
            final_set = 1;
            preset_ok = true;
        }
    } else if (!preset) {
        if (downsample) {
            draw_offscreen(p.down_framebuffer, p.descriptor_sets[0],
                           down_width, down_height);
            fsr_input_set = 1;
            final_set = fsr ? 2 : 1;
        }

        if (fsr) {
            draw_offscreen(p.fsr_framebuffer,
                           p.descriptor_sets[fsr_input_set], fsr_width,
                           fsr_height);
        }
    }

    /*
     * The expanded full-screen triangle covers more than the visible window
     * when the picture is letterboxed. Clip it to the picture rectangle so the
     * bars stay black instead of showing a clamped copy of the source edge and
     * the triangle's hypotenuse.
     */
    int image_w = (int)std::lround((float)p.extent.width * scale[0]);
    int image_h = (int)std::lround((float)p.extent.height * scale[1]);
    int image_x = ((int)p.extent.width - image_w) / 2;
    int image_y = ((int)p.extent.height - image_h) / 2;
    if (image_w <= 0 || image_h <= 0) {
        image_x = 0;
        image_y = 0;
        image_w = (int)p.extent.width;
        image_h = (int)p.extent.height;
    } else {
        if (image_x < 0) {
            image_w += image_x;
            image_x = 0;
        }
        if (image_y < 0) {
            image_h += image_y;
            image_y = 0;
        }
        image_w = std::min(image_w, (int)p.extent.width - image_x);
        image_h = std::min(image_h, (int)p.extent.height - image_y);
    }
    scissor = { { image_x, image_y },
                { (uint32_t)image_w, (uint32_t)image_h } };

    VkRenderPassBeginInfo pass_info = {};
    pass_info.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
    pass_info.renderPass = p.swapchain_pass;
    pass_info.framebuffer = p.framebuffers[image_index];
    pass_info.renderArea.extent = p.extent;
    VkClearValue clear = {};
    clear.color.float32[3] = 1.0f;
    pass_info.clearValueCount = 1;
    pass_info.pClearValues = &clear;
    vkCmdBeginRenderPass(cmd, &pass_info, VK_SUBPASS_CONTENTS_INLINE);

    if (!screen_off && (!preset || preset_ok)) {
        vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                          p.swapchain_pipeline);
        vkCmdBindDescriptorSets(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                                p.pipeline_layout, 0, 1,
                                &p.descriptor_sets[final_set], 0, nullptr);
        vkCmdSetViewport(cmd, 0, 1, &viewport);
        vkCmdSetScissor(cmd, 0, 1, &scissor);
        vkCmdDraw(cmd, 3, 1, 0, 0);
    }

    vkCmdEndRenderPass(cmd);
    vkEndCommandBuffer(cmd);
}

static bool ensure_readback_slot(ReadbackSlot *slot, VkDeviceSize size)
{
    Presenter &p = g_presenter;

    if (slot->buffer != VK_NULL_HANDLE && slot->size >= size) {
        return true;
    }

    if (slot->buffer != VK_NULL_HANDLE) {
        vkDestroyBuffer(p.device, slot->buffer, nullptr);
        slot->buffer = VK_NULL_HANDLE;
    }
    if (slot->memory != VK_NULL_HANDLE) {
        vkFreeMemory(p.device, slot->memory, nullptr);
        slot->memory = VK_NULL_HANDLE;
    }
    slot->size = 0;

    VkBufferCreateInfo buffer_info = {};
    buffer_info.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
    buffer_info.size = size;
    buffer_info.usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT;
    buffer_info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;

    VkBuffer buffer = VK_NULL_HANDLE;
    if (vkCreateBuffer(p.device, &buffer_info, nullptr, &buffer) != VK_SUCCESS) {
        return false;
    }

    VkMemoryRequirements requirements;
    vkGetBufferMemoryRequirements(p.device, buffer, &requirements);

    VkMemoryAllocateInfo alloc_info = {};
    alloc_info.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    alloc_info.allocationSize = requirements.size;
    /*
     * These buffers are read by the CPU after a GPU copy. Prefer coherent
     * host-cached memory so row conversion reads stay in cache; falling back
     * to write-combined memory makes uncached byte loads an order of
     * magnitude slower for recording and the display sink.
     */
    alloc_info.memoryTypeIndex = find_memory_type(
        requirements.memoryTypeBits,
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
            VK_MEMORY_PROPERTY_HOST_COHERENT_BIT |
            VK_MEMORY_PROPERTY_HOST_CACHED_BIT);
    if (alloc_info.memoryTypeIndex == UINT32_MAX) {
        alloc_info.memoryTypeIndex =
            find_memory_type(requirements.memoryTypeBits,
                             VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                                 VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
    }
    if (alloc_info.memoryTypeIndex == UINT32_MAX) {
        vkDestroyBuffer(p.device, buffer, nullptr);
        return false;
    }

    VkDeviceMemory memory = VK_NULL_HANDLE;
    if (vkAllocateMemory(p.device, &alloc_info, nullptr, &memory) != VK_SUCCESS) {
        vkDestroyBuffer(p.device, buffer, nullptr);
        return false;
    }
    if (vkBindBufferMemory(p.device, buffer, memory, 0) != VK_SUCCESS) {
        vkDestroyBuffer(p.device, buffer, nullptr);
        vkFreeMemory(p.device, memory, nullptr);
        return false;
    }

    slot->buffer = buffer;
    slot->memory = memory;
    slot->size = size;
    return true;
}

static void record_readback_copy(VkCommandBuffer cmd, VkImage image,
                                 VkBuffer buffer, uint32_t width,
                                 uint32_t height)
{
    VkCommandBufferBeginInfo begin = {};
    begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    vkBeginCommandBuffer(cmd, &begin);

    VkImageMemoryBarrier to_src = {};
    to_src.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
    to_src.oldLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    to_src.newLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    to_src.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    to_src.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    to_src.image = image;
    to_src.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    to_src.subresourceRange.levelCount = 1;
    to_src.subresourceRange.layerCount = 1;
    to_src.srcAccessMask = VK_ACCESS_SHADER_READ_BIT;
    to_src.dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                         VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0,
                         nullptr, 1, &to_src);

    VkBufferImageCopy region = {};
    region.imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    region.imageSubresource.layerCount = 1;
    region.imageExtent = { width, height, 1 };
    vkCmdCopyImageToBuffer(cmd, image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                           buffer, 1, &region);

    VkImageMemoryBarrier to_sample = to_src;
    to_sample.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
    to_sample.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    to_sample.srcAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
    to_sample.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    vkCmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_TRANSFER_BIT,
                         VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT, 0, 0, nullptr,
                         0, nullptr, 1, &to_sample);

    vkEndCommandBuffer(cmd);
}

/*
 * The renderer's display image is the guest picture before the DAC palette
 * and the user colour adjustments, exactly like the GL surface texture. The
 * presenter applies both in its fragment shader; a readback used by a
 * screenshot, recording or the display sink must apply the same transform on
 * the CPU or it would capture a darker picture than the window shows.
 */
void apply_present_color_values(uint8_t *pixels, size_t count,
                                const uint8_t *palette, int brightness,
                                int contrast, int saturation, int gamma)
{
    if (brightness == 0 && contrast == 0 && saturation == 0 && gamma == 100) {
        uint8_t lut[3][256];
        bool identity = true;

        for (int i = 0; i < 256; i++) {
            for (int ch = 0; ch < 3; ch++) {
                uint8_t value =
                    palette != nullptr ? palette[i * 3 + ch] : (uint8_t)i;
                lut[ch][i] = value;
                identity = identity && value == i;
            }
        }
        if (identity) {
            return;
        }

        for (size_t i = 0; i < count; i++) {
            pixels[i * 4 + 0] = lut[0][pixels[i * 4 + 0]];
            pixels[i * 4 + 1] = lut[1][pixels[i * 4 + 1]];
            pixels[i * 4 + 2] = lut[2][pixels[i * 4 + 2]];
        }
        return;
    }

    const float adjust_brightness = brightness / 100.0f;
    const float adjust_contrast = 1.0f + contrast / 100.0f;
    const float adjust_saturation = 1.0f + saturation / 100.0f;
    const float display_gamma = std::max(gamma / 100.0f, 0.01f);

    /*
     * The palette, gamma, contrast and brightness steps are per-channel, so
     * fold them into one LUT. Only the saturation blend remains per pixel;
     * this keeps a non-default colour setting off the pow() path on every
     * display-sink frame.
     */
    float lut[3][256];
    for (int i = 0; i < 256; i++) {
        for (int ch = 0; ch < 3; ch++) {
            float value =
                palette != nullptr ? palette[i * 3 + ch] / 255.0f
                                   : i / 255.0f;
            value = std::pow(std::max(value, 0.0f), 1.0f / display_gamma);
            lut[ch][i] =
                (value - 0.5f) * adjust_contrast + 0.5f + adjust_brightness;
        }
    }

    for (size_t i = 0; i < count; i++) {
        float r = lut[0][pixels[i * 4 + 0]];
        float g = lut[1][pixels[i * 4 + 1]];
        float b = lut[2][pixels[i * 4 + 2]];

        float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        r = luma + (r - luma) * adjust_saturation;
        g = luma + (g - luma) * adjust_saturation;
        b = luma + (b - luma) * adjust_saturation;

        pixels[i * 4 + 0] =
            (uint8_t)std::lround(std::clamp(r, 0.0f, 1.0f) * 255.0f);
        pixels[i * 4 + 1] =
            (uint8_t)std::lround(std::clamp(g, 0.0f, 1.0f) * 255.0f);
        pixels[i * 4 + 2] =
            (uint8_t)std::lround(std::clamp(b, 0.0f, 1.0f) * 255.0f);
    }
}

void apply_present_color(uint8_t *pixels, size_t count)
{
    int brightness = 0;
    int contrast = 0;
    int saturation = 0;
    int gamma = 100;

    const uint8_t *palette = nv2a_get_dac_palette();
    xgrid_present_color(&brightness, &contrast, &saturation, &gamma);
    apply_present_color_values(pixels, count, palette, brightness, contrast,
                               saturation, gamma);
}

static ReadbackSlot *reserve_readback_slot(bool wait_if_busy, bool lease)
{
    Presenter &p = g_presenter;
    std::unique_lock<std::mutex> lock(p.readback_mutex);

    for (;;) {
        for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
            uint32_t index = (p.readback_next + i) % XEMU_VK_READBACK_SLOTS;
            ReadbackSlot *candidate = &p.readback[index];

            if (candidate->leased.load(std::memory_order_acquire)) {
                continue;
            }
            if (candidate->fence == VK_NULL_HANDLE ||
                vkGetFenceStatus(p.device, candidate->fence) == VK_SUCCESS) {
                p.readback_next = (index + 1) % XEMU_VK_READBACK_SLOTS;
                if (lease) {
                    candidate->leased.store(true, std::memory_order_release);
                }
                return candidate;
            }
        }
        if (!wait_if_busy) {
            return nullptr;
        }

        ReadbackSlot *wait_slot = nullptr;
        for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
            uint32_t index = (p.readback_next + i) % XEMU_VK_READBACK_SLOTS;
            ReadbackSlot *candidate = &p.readback[index];

            if (!candidate->leased.load(std::memory_order_acquire)) {
                wait_slot = candidate;
                break;
            }
        }
        if (wait_slot == nullptr) {
            p.readback_cv.wait(lock, [&] {
                for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
                    if (!p.readback[i].leased.load(
                            std::memory_order_acquire)) {
                        return true;
                    }
                }
                return false;
            });
            continue;
        }
        VkFence wait_fence = wait_slot->fence;
        if (wait_fence == VK_NULL_HANDLE) {
            continue;
        }
        lock.unlock();
        VkResult result =
            vkWaitForFences(p.device, 1, &wait_fence, VK_TRUE, UINT64_MAX);
        lock.lock();
        if (result != VK_SUCCESS) {
            return nullptr;
        }
    }
}

static bool read_display_pixels_to(const XGridFrameSurface *frame, bool flip,
                                   uint8_t *dst, size_t dst_size,
                                   uint32_t *width, uint32_t *height)
{
    Presenter &p = g_presenter;

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (dst == nullptr || p.failed || p.device == VK_NULL_HANDLE ||
        frame == nullptr || frame->kind != XGRID_FRAME_KIND_VULKAN_IMAGE) {
        return false;
    }

    uint32_t frame_width = frame->width;
    uint32_t frame_height = frame->height;

    if (frame_width == 0 || frame_height == 0 ||
        (uint64_t)frame_width * 4u > SIZE_MAX / frame_height) {
        return false;
    }
    size_t pixel_bytes = (size_t)frame_width * frame_height * 4u;
    if (pixel_bytes > dst_size) {
        return false;
    }

    FrameReady frame_ready = get_frame_ready(frame);
    if (frame_ready.semaphore == VK_NULL_HANDLE &&
        !wait_display_fence(frame)) {
        return false;
    }

    VkImage image = frame_image(frame);
    VkDeviceSize size = (VkDeviceSize)pixel_bytes;

    /*
     * Pick a slot whose fence is already signaled and that is not leased to
     * the recording worker. A ring of three lets the present path, recording
     * and a screenshot use different command buffers and fences.
     */
    ReadbackSlot *slot = reserve_readback_slot(true, false);
    if (slot == nullptr) {
        p.failed = true;
        return false;
    }

    if (!ensure_readback_slot(slot, size)) {
        return false;
    }

    VkBuffer buffer = slot->buffer;
    VkDeviceMemory memory = slot->memory;

    vkResetFences(p.device, 1, &slot->fence);
    record_readback_copy(slot->command, image, buffer, frame_width,
                         frame_height);

    VkSubmitInfo submit = {};
    submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &slot->command;
    VkPipelineStageFlags ready_wait_stage = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
    VkTimelineSemaphoreSubmitInfo timeline_info = {};
    if (frame_ready.semaphore != VK_NULL_HANDLE) {
        submit.waitSemaphoreCount = 1;
        submit.pWaitSemaphores = &frame_ready.semaphore;
        submit.pWaitDstStageMask = &ready_wait_stage;
        timeline_info.sType =
            VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO;
        timeline_info.waitSemaphoreValueCount = 1;
        timeline_info.pWaitSemaphoreValues = &frame_ready.value;
        submit.pNext = &timeline_info;
    }
    xemu_vk_queue_lock();
    VkResult submit_result = vkQueueSubmit(p.queue, 1, &submit, slot->fence);
    xemu_vk_queue_unlock();
    if (submit_result != VK_SUCCESS ||
        vkWaitForFences(p.device, 1, &slot->fence, VK_TRUE, UINT64_MAX) !=
            VK_SUCCESS) {
        p.failed = true;
        return false;
    }

    void *mapped = nullptr;
    bool ok = vkMapMemory(p.device, memory, 0, size, 0, &mapped) == VK_SUCCESS;
    if (ok) {
        const uint8_t *src = static_cast<const uint8_t *>(mapped);
        size_t stride = (size_t)frame_width * 4u;

        /*
         * Native 3D display images are stored bottom-up; the VGA upload and
         * the GL fallback mark the frame as already flipped. Mirror the
         * presenter's rule: flip the readback exactly when the presenter
         * would flip the picture (flip == false). Copy rows straight into the
         * destination order instead of copying and swapping in place.
         */
        if (!flip) {
            for (uint32_t y = 0; y < frame_height; y++) {
                memcpy(dst + (size_t)y * stride,
                       src + (size_t)(frame_height - 1u - y) * stride,
                       stride);
            }
        } else {
            memcpy(dst, src, pixel_bytes);
        }
        vkUnmapMemory(p.device, memory);

        apply_present_color(dst, (size_t)frame_width * frame_height);

        if (width != nullptr) {
            *width = frame_width;
        }
        if (height != nullptr) {
            *height = frame_height;
        }
    }

    return ok;
}

static bool read_display_pixels(const XGridFrameSurface *frame, bool flip,
                                std::vector<uint8_t> &pixels, uint32_t *width,
                                uint32_t *height)
{
    uint32_t frame_width;
    uint32_t frame_height;
    size_t pixel_bytes;

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (frame == nullptr || frame->width == 0 || frame->height == 0) {
        return false;
    }
    frame_width = frame->width;
    frame_height = frame->height;
    if ((uint64_t)frame_width * 4u > SIZE_MAX / frame_height) {
        return false;
    }
    pixel_bytes = (size_t)frame_width * frame_height * 4u;
    pixels.resize(pixel_bytes);
    if (!read_display_pixels_to(frame, flip, pixels.data(), pixels.size(),
                                width, height)) {
        pixels.clear();
        return false;
    }
    return true;
}

static const uint8_t *VkCaptureAcquire(void *opaque)
{
    ReadbackSlot *slot = static_cast<ReadbackSlot *>(opaque);
    Presenter &p = g_presenter;

    if (p.device == VK_NULL_HANDLE || slot->rgb == nullptr) {
        return nullptr;
    }

    for (;;) {
        if (p.shutting_down.load(std::memory_order_acquire)) {
            return nullptr;
        }
        VkResult result =
            vkWaitForFences(p.device, 1, &slot->fence, VK_TRUE, 100000000ULL);
        if (result == VK_SUCCESS) {
            break;
        }
        if (result != VK_TIMEOUT) {
            return nullptr;
        }
    }

    VkDeviceSize size = (VkDeviceSize)slot->capture_width *
                        (VkDeviceSize)slot->capture_height * 4u;
    void *mapped = nullptr;
    if (vkMapMemory(p.device, slot->memory, 0, size, 0, &mapped) !=
        VK_SUCCESS) {
        return nullptr;
    }

    uint8_t *src = static_cast<uint8_t *>(mapped);
    uint32_t width = slot->capture_width;
    uint32_t height = slot->capture_height;
    apply_present_color_values(src, (size_t)width * height, slot->palette,
                               slot->color_brightness, slot->color_contrast,
                               slot->color_saturation, slot->color_gamma);

    uint8_t *dst = slot->rgb;
    /*
     * Read one aligned 32-bit pixel per iteration instead of three byte
     * loads; even a non-cached fallback mapping then stays usable.
     */
    for (uint32_t y = 0; y < height; y++) {
        uint32_t source_y = slot->capture_flip ? y : (height - 1u - y);
        const uint32_t *source = reinterpret_cast<const uint32_t *>(
            src + (size_t)source_y * width * 4u);
        uint8_t *target = dst + (size_t)y * width * 3u;

        for (uint32_t x = 0; x < width; x++) {
            uint32_t pixel = source[x];
            target[x * 3u + 0] = static_cast<uint8_t>(pixel);
            target[x * 3u + 1] = static_cast<uint8_t>(pixel >> 8);
            target[x * 3u + 2] = static_cast<uint8_t>(pixel >> 16);
        }
    }
    vkUnmapMemory(p.device, slot->memory);
    return dst;
}

static void VkCaptureRelease(void *opaque)
{
    ReadbackSlot *slot = static_cast<ReadbackSlot *>(opaque);
    Presenter &p = g_presenter;

    {
        std::lock_guard<std::mutex> lock(p.readback_mutex);
        slot->leased.store(false, std::memory_order_release);
    }
    p.readback_cv.notify_all();
}

} // namespace

extern "C" bool xemu_vk_present_requested(void)
{
    return g_config.display.renderer == CONFIG_DISPLAY_RENDERER_VULKAN &&
           xemu_get_host_window() != NULL && !xgrid_display_enabled();
}

#if defined(VK_USE_PLATFORM_XLIB_KHR)
static bool create_xlib_surface(XGridHostWindow *window)
{
    Presenter &p = g_presenter;
    Display *display = (Display *)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_X11_DISPLAY);
    Window xwindow = (Window)(uintptr_t)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_X11_WINDOW);
    if (display == NULL || xwindow == 0) {
        return false;
    }

    VkXlibSurfaceCreateInfoKHR info = {};
    info.sType = VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR;
    info.dpy = display;
    info.window = xwindow;
    return vkCreateXlibSurfaceKHR(p.instance, &info, nullptr, &p.surface) ==
           VK_SUCCESS;
}
#endif

#if defined(VK_USE_PLATFORM_WAYLAND_KHR)
static bool create_wayland_surface(XGridHostWindow *window)
{
    Presenter &p = g_presenter;
    struct wl_display *display = (struct wl_display *)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_WAYLAND_DISPLAY);
    struct wl_surface *surface = (struct wl_surface *)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_WAYLAND_SURFACE);
    if (display == NULL || surface == NULL) {
        return false;
    }

    VkWaylandSurfaceCreateInfoKHR info = {};
    info.sType = VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR;
    info.display = display;
    info.surface = surface;
    return vkCreateWaylandSurfaceKHR(p.instance, &info, nullptr, &p.surface) ==
           VK_SUCCESS;
}
#endif

#if defined(__APPLE__) && defined(VK_USE_PLATFORM_METAL_EXT)
static bool create_metal_surface(XGridHostWindow *window)
{
    Presenter &p = g_presenter;
    void *layer = xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_METAL_LAYER);
    if (layer == NULL) {
        return false;
    }

    VkMetalSurfaceCreateInfoEXT info = {};
    info.sType = VK_STRUCTURE_TYPE_METAL_SURFACE_CREATE_INFO_EXT;
    info.pLayer = layer;
    return vkCreateMetalSurfaceEXT(p.instance, &info, nullptr, &p.surface) ==
           VK_SUCCESS;
}
#endif

extern "C" bool xemu_vk_present_create_surface(void *instance)
{
    Presenter &p = g_presenter;
    XGridHostWindow *window = xemu_get_host_window();

    if (window == NULL) {
        return false;
    }

    p.instance = static_cast<VkInstance>(instance);

#if defined(VK_USE_PLATFORM_WIN32_KHR)
    HWND hwnd = (HWND)xgrid_host_window_native(
        window, XGRID_HOST_WINDOW_NATIVE_WIN32_HWND);
    if (hwnd == NULL) {
        return false;
    }

    VkWin32SurfaceCreateInfoKHR info = {};
    info.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR;
    info.hinstance = GetModuleHandleA(NULL);
    info.hwnd = hwnd;
    return vkCreateWin32SurfaceKHR(p.instance, &info, nullptr, &p.surface) ==
           VK_SUCCESS;
#elif defined(__APPLE__) && defined(VK_USE_PLATFORM_METAL_EXT)
    return create_metal_surface(window);
#else
    const char *driver = xgrid_host_window_video_driver(window);
    bool wayland = driver != NULL && strcmp(driver, "wayland") == 0;

#if defined(VK_USE_PLATFORM_WAYLAND_KHR)
    if (wayland && create_wayland_surface(window)) {
        return true;
    }
#endif
#if defined(VK_USE_PLATFORM_XLIB_KHR)
    if (!wayland && create_xlib_surface(window)) {
        return true;
    }
#endif
    /*
     * SDL can create the window before the video driver name settles, and a
     * user can force a backend. Try the other platform property as a fallback.
     */
#if defined(VK_USE_PLATFORM_WAYLAND_KHR)
    if (!wayland && create_wayland_surface(window)) {
        return true;
    }
#endif
#if defined(VK_USE_PLATFORM_XLIB_KHR)
    if (wayland && create_xlib_surface(window)) {
        return true;
    }
#endif
    return false;
#endif
}

extern "C" bool xemu_vk_present_supports_family(void *physical_device,
                                                uint32_t family)
{
    Presenter &p = g_presenter;

    if (p.surface == VK_NULL_HANDLE) {
        return true;
    }

    VkBool32 supported = VK_FALSE;
    VkResult result = vkGetPhysicalDeviceSurfaceSupportKHR(
        static_cast<VkPhysicalDevice>(physical_device), family, p.surface,
        &supported);
    return result == VK_SUCCESS && supported == VK_TRUE;
}

struct PresentSubmission {
    bool downsample;
    bool fsr;
    bool screen_off;
    const float *scale;
    uint32_t down_width;
    uint32_t down_height;
    uint32_t fsr_width;
    uint32_t fsr_height;
    const XemuOverlayFrame *overlay;
    bool preset;
    uint32_t preset_in_width;
    uint32_t preset_in_height;
    uint32_t preset_out_width;
    uint32_t preset_out_height;
    uint64_t preset_frame;
    int total_subframes;
    int current_subframe;
    bool preset_reuse_input;
    bool signal_present_done;
};

/*
 * Records, submits and presents one prepared frame. The real guest frame
 * waits on the renderer's display-ready semaphore and hands the display image
 * back through the present_done ring; a cached preset subframe samples only
 * the presenter's own preset input, so it leaves the renderer handoff alone.
 * Returns true only after the swapchain present was queued.
 */
static bool submit_recorded_frame(const PresentSubmission &f,
                                  FrameReady frame_ready, int width, int height,
                                  bool allow_swapchain_recreate)
{
    Presenter &p = g_presenter;
    int total_subframes = f.total_subframes > 0 ? f.total_subframes : 1;
    int current_subframe = f.current_subframe > 0 ? f.current_subframe : 1;
    const float no_scale[2] = { 1.0f, 1.0f };
    const float *scale = f.scale != nullptr ? f.scale : no_scale;

    if (wait_for_present() == VK_ERROR_OUT_OF_DATE_KHR) {
        if (allow_swapchain_recreate) {
            (void)ensure_swapchain(width, height, true);
        }
        return false;
    }

    uint32_t image_index = 0;
    VkResult acquire = vkAcquireNextImageKHR(
        p.device, p.swapchain, UINT64_MAX, p.image_available, VK_NULL_HANDLE,
        &image_index);
    if (acquire == VK_ERROR_OUT_OF_DATE_KHR) {
        if (allow_swapchain_recreate) {
            (void)ensure_swapchain(width, height, true);
        }
        return false;
    }
    if (acquire != VK_SUCCESS && acquire != VK_SUBOPTIMAL_KHR) {
        p.failed = true;
        log_error("Vulkan frame acquire failed", acquire);
        return false;
    }

    if ((int)f.screen_off != p.last_screen_off) {
        p.last_screen_off = f.screen_off;
        fprintf(stderr, "[vk present] screen_off=%d\n", f.screen_off);
    }

    record_frame(p.command_buffer, image_index, f.downsample, f.fsr,
                 f.screen_off, scale, f.down_width, f.down_height,
                 f.fsr_width, f.fsr_height, f.overlay, f.preset,
                 f.preset_in_width, f.preset_in_height, f.preset_out_width,
                 f.preset_out_height, f.preset_frame, total_subframes,
                 current_subframe, f.preset_reuse_input);

    VkSemaphore wait_semaphores[2] = { p.image_available,
                                       frame_ready.semaphore };
    VkPipelineStageFlags wait_stages[2] = {
        VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
        VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
    };
    VkSemaphore signal_semaphores[2] = { p.render_finished, VK_NULL_HANDLE };
    uint64_t wait_values[2] = { 0, frame_ready.value };
    uint64_t signal_values[2] = { 0, 0 };
    VkTimelineSemaphoreSubmitInfo timeline_info = {};

    VkSubmitInfo submit = {};
    submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
    submit.waitSemaphoreCount =
        frame_ready.semaphore != VK_NULL_HANDLE ? 2 : 1;
    submit.pWaitSemaphores = wait_semaphores;
    submit.pWaitDstStageMask = wait_stages;
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &p.command_buffer;
    submit.signalSemaphoreCount = 1;
    submit.pSignalSemaphores = signal_semaphores;
    if (frame_ready.semaphore != VK_NULL_HANDLE) {
        timeline_info.sType =
            VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO;
        timeline_info.waitSemaphoreValueCount = submit.waitSemaphoreCount;
        timeline_info.pWaitSemaphoreValues = wait_values;
        submit.pNext = &timeline_info;
    }

    /*
     * Hand the display image back to the renderer. Repeated presents of the
     * same image are possible before the renderer starts its next pass, so
     * keep a small ring of semaphores instead of reusing one binary semaphore.
     * Publish the slot only after the submit succeeds; the renderer cannot
     * wait on a semaphore that has not been queued.
     */
    lock_present_done();
    bool sent_present_done = false;
    if (f.signal_present_done &&
        p.present_done_count < XEMU_VK_PRESENT_DONE_MAX) {
        uint32_t slot = (p.present_done_head + p.present_done_count) %
                        XEMU_VK_PRESENT_DONE_MAX;
        signal_semaphores[submit.signalSemaphoreCount++] = p.present_done[slot];
        sent_present_done = true;
    }
    if (frame_ready.semaphore != VK_NULL_HANDLE) {
        timeline_info.signalSemaphoreValueCount = submit.signalSemaphoreCount;
        timeline_info.pSignalSemaphoreValues = signal_values;
    }

    /*
     * Reset the fence only immediately before the submit that signals it, so
     * an early return above leaves the fence signaled for the next frame.
     */
    VkResult result = vkResetFences(p.device, 1, &p.fence);
    if (result != VK_SUCCESS) {
        unlock_present_done();
        p.failed = true;
        log_error("Vulkan present fence reset failed", result);
        return false;
    }
    xemu_vk_queue_lock();
    result = vkQueueSubmit(p.queue, 1, &submit, p.fence);
    xemu_vk_queue_unlock();
    if (result == VK_SUCCESS && sent_present_done) {
        p.present_done_count++;
    }
    unlock_present_done();
    if (result != VK_SUCCESS) {
        p.failed = true;
        log_error("Vulkan present submit failed", result);
        return false;
    }

    VkPresentInfoKHR present = {};
    present.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR;
    present.waitSemaphoreCount = 1;
    present.pWaitSemaphores = &p.render_finished;
    present.swapchainCount = 1;
    present.pSwapchains = &p.swapchain;
    present.pImageIndices = &image_index;

    uint64_t present_id_value = 0;
    VkPresentIdKHR present_id = {};
    if (p.present_id_supported) {
        present_id_value = ++p.present_id;
        present_id.sType = VK_STRUCTURE_TYPE_PRESENT_ID_KHR;
        present_id.swapchainCount = 1;
        present_id.pPresentIds = &present_id_value;
        present.pNext = &present_id;
    }

    xemu_vk_queue_lock();
    result = vkQueuePresentKHR(p.queue, &present);
    xemu_vk_queue_unlock();
    if (result == VK_ERROR_OUT_OF_DATE_KHR || result == VK_SUBOPTIMAL_KHR) {
        /* The filter pass still owns the old swapchain images. */
        (void)vkWaitForFences(p.device, 1, &p.fence, VK_TRUE, UINT64_MAX);
        if (allow_swapchain_recreate) {
            (void)ensure_swapchain(width, height, true);
        }
        return false;
    }
    if (result != VK_SUCCESS) {
        p.failed = true;
        log_error("Vulkan present failed", result);
        return false;
    }

    if (f.preset && !f.screen_off &&
        current_subframe >= total_subframes) {
        p.preset_frames++;
    }

    /*
     * The filter pass is left in flight until the start-of-frame fence wait.
     * The queue-level handoff back to the renderer is the present_done
     * semaphore above; the host pacing delay overlaps the GPU work.
     */
    if (!p.logged_present) {
        p.logged_present = true;
        fprintf(stderr, "[vk present] first frame presented\n");
    }

    return true;
}

extern "C" bool xemu_vk_present_frame(const XGridFrameSurface *frame,
                                      int width, int height, bool flip,
                                      int total_subframes,
                                      int current_subframe)
{
    Presenter &p = g_presenter;

    if (frame == nullptr || frame->kind != XGRID_FRAME_KIND_VULKAN_IMAGE ||
        frame->vulkan == nullptr || p.failed) {
        return false;
    }

    if (!create_device_state(frame->vulkan)) {
        return false;
    }

    /*
     * Reap the previous filter pass before touching the display view,
     * descriptor sets, parameter buffer, command buffer or overlay resources.
     * Waiting at the start of the next frame lets the host pacing delay
     * overlap the GPU filter and presentation work instead of blocking at the
     * end of the previous xemu_vk_present_frame() call.
     */
    VkResult fence_result =
        vkWaitForFences(p.device, 1, &p.fence, VK_TRUE, UINT64_MAX);
    if (fence_result != VK_SUCCESS) {
        p.failed = true;
        log_error("Vulkan present fence failed", fence_result);
        return false;
    }

    FrameReady frame_ready = get_frame_ready(frame);
    if (frame_ready.semaphore == VK_NULL_HANDLE &&
        !wait_display_fence(frame)) {
        return false;
    }
    if (!ensure_display_view(frame)) {
        return false;
    }

    if (p.swapchain == VK_NULL_HANDLE && !present_window_ready()) {
        return true;
    }

    if (!ensure_swapchain(width, height)) {
        return false;
    }

    sync_preset_settings(p);

    int filter = xgrid_present_filter();
    if (filter < 0) {
        filter = XGRID_FILTER_BILINEAR;
    }

    int overscan = 0;
    int integer_scale = 0;
    xgrid_present_geometry(&integer_scale, &overscan);
    if (overscan < XGRID_OVERSCAN_MIN) {
        overscan = XGRID_OVERSCAN_MIN;
    }
    if (overscan > XGRID_OVERSCAN_MAX) {
        overscan = XGRID_OVERSCAN_MAX;
    }

    int viewport_width = static_cast<int>(width + 0.5f);
    int viewport_height = static_cast<int>(height + 0.5f);
    float scale[2] = { 1.0f, 1.0f };
    xemu_present_scale(static_cast<int>(frame->width),
                       static_cast<int>(frame->height), viewport_width,
                       viewport_height, scale);

    bool preset = p.preset_chain != nullptr;
    int frame_total = total_subframes > 0 ? total_subframes : 1;
    int frame_subframe = current_subframe > 0 ? current_subframe : 1;
    if (!p.preset_beam || !preset) {
        frame_total = 1;
        frame_subframe = 1;
    }
    uint32_t preset_in_width = 1;
    uint32_t preset_in_height = 1;
    uint32_t preset_out_width = 1;
    uint32_t preset_out_height = 1;
    float preset_span[2] = { 1.0f, 1.0f };
    if (preset) {
        int surface_scale = g_config.display.quality.surface_scale;
        if (surface_scale < 1) {
            surface_scale = 1;
        } else if (surface_scale > 8) {
            surface_scale = 8;
        }
        uint32_t console_width =
            std::max(1u, frame->width / (uint32_t)surface_scale);
        uint32_t console_height =
            std::max(1u, frame->height / (uint32_t)surface_scale);
        int crop[4] = { 0, 0, 0, 0 };
        xgrid_present_crop(&crop[0], &crop[1], &crop[2], &crop[3]);
        crop[0] = std::clamp(crop[0], 0, XGRID_CROP_HORIZONTAL_MAX);
        crop[1] = std::clamp(crop[1], 0, XGRID_CROP_HORIZONTAL_MAX);
        crop[2] = std::clamp(crop[2], 0, XGRID_CROP_VERTICAL_MAX);
        crop[3] = std::clamp(crop[3], 0, XGRID_CROP_VERTICAL_MAX);
        float crop_fraction_x =
            std::max(0.1f, (640.0f - (float)crop[0] - (float)crop[1]) /
                               640.0f);
        float crop_fraction_y =
            std::max(0.1f, (480.0f - (float)crop[2] - (float)crop[3]) /
                               480.0f);
        preset_in_width = (uint32_t)std::max(
            1L, std::lround((double)console_width * crop_fraction_x));
        preset_in_height = (uint32_t)std::max(
            1L, std::lround((double)console_height * crop_fraction_y));
        preset_out_width = (uint32_t)std::max(
            1L, std::lround((double)p.extent.width * scale[0]));
        preset_out_height = (uint32_t)std::max(
            1L, std::lround((double)p.extent.height * scale[1]));
        /*
         * Positive overscan crops the source before the preset samples it, so
         * each preset input pixel covers less than one source pixel. Negative
         * overscan adds a border and stretches the visible source region, so
         * the equivalent box span grows instead.
         */
        float overscan_fraction = overscan / 100.0f;
        float zoom = overscan >= 0
            ? std::max(0.05f, 1.0f - 2.0f * overscan_fraction)
            : 1.0f / std::max(0.05f, 1.0f + 2.0f * overscan_fraction);
        preset_span[0] = std::clamp(
            (float)frame->width * crop_fraction_x /
                (float)preset_in_width * zoom,
            1.0f, 24.0f);
        preset_span[1] = std::clamp(
            (float)frame->height * crop_fraction_y /
                (float)preset_in_height * zoom,
            1.0f, 24.0f);
        if (!ensure_preset_targets(p, preset_in_width, preset_in_height,
                                   preset_out_width, preset_out_height)) {
            fprintf(stderr,
                    "xgrid: shader preset targets are unavailable; using the "
                    "selected filter\n");
            xemu_queue_notification_warning(
                "Shader preset is unavailable; using the selected filter.");
            std::string failed = p.preset_built_path;
            destroy_preset_chain(p);
            if (!failed.empty()) {
                p.preset_failed_request = failed;
            }
            preset = false;
        }
    }

    /*
     * A target-allocation failure must not leave the window black. Retry when
     * the selected filter changes, otherwise keep presenting the source with
     * the ordinary single-pass path.
     */
    static bool fsr_target_failed;
    static int fsr_target_filter = -1;
    if (filter != fsr_target_filter) {
        fsr_target_filter = filter;
        fsr_target_failed = false;
    }

    bool fsr = !preset && filter == XGRID_FILTER_FSR;

    uint32_t fsr_width = viewport_width;
    uint32_t fsr_height = viewport_height;
    if (fsr) {
        fsr_width = static_cast<uint32_t>(std::fmax(1.0, width * scale[0]));
        fsr_height = static_cast<uint32_t>(std::fmax(1.0, height * scale[1]));
        if (fsr_target_failed ||
            !ensure_fsr_target(fsr_width, fsr_height)) {
            if (!fsr_target_failed) {
                fsr_target_failed = true;
                fprintf(stderr,
                        "xgrid: FSR target is unavailable; presenting with "
                        "nearest\n");
                xemu_queue_notification_warning(
                    "FSR is unavailable; presenting with nearest scaling.");
            }
            fsr = false;
            filter = XGRID_FILTER_NEAREST;
        }
    }

    int downsample_factor = xgrid_present_downsample();
    static bool down_target_failed;
    static int down_target_factor = -1;
    if (down_target_factor != downsample_factor) {
        down_target_factor = downsample_factor;
        down_target_failed = false;
    }
    bool downsample = false;
    uint32_t down_width = frame->width;
    uint32_t down_height = frame->height;
    if (!preset && downsample_factor > 0) {
        uint32_t want_width = 640u * (uint32_t)downsample_factor;
        uint32_t want_height = 480u * (uint32_t)downsample_factor;
        uint32_t candidate_width = std::min(frame->width, want_width);
        uint32_t candidate_height = std::min(frame->height, want_height);
        if (candidate_width < frame->width ||
            candidate_height < frame->height) {
            if (!down_target_failed &&
                !ensure_down_target(candidate_width, candidate_height)) {
                down_target_failed = true;
                fprintf(stderr,
                        "xgrid: downsampling target is unavailable; "
                        "presenting the source resolution\n");
                xemu_queue_notification_warning(
                    "Downsampling is unavailable; presenting the source "
                    "resolution.");
            }
            if (!down_target_failed) {
                downsample = true;
                down_width = candidate_width;
                down_height = candidate_height;
            }
        }
    }

    uint8_t *params_base = static_cast<uint8_t *>(p.params_mapped);
    PresentParams *params0 = reinterpret_cast<PresentParams *>(params_base);
    PresentParams *params1 =
        reinterpret_cast<PresentParams *>(params_base + kParamsStride);
    PresentParams *params2 =
        reinterpret_cast<PresentParams *>(params_base + kParamsStride * 2);
    XemuOverlayFrame overlay;
    XemuOverlayFrame *overlay_ptr =
        xemu_overlay_frame(static_cast<int>(p.extent.width),
                           static_cast<int>(p.extent.height),
                           static_cast<int>(std::lround(
                               (float)p.extent.width * scale[0])),
                           static_cast<int>(std::lround(
                               (float)p.extent.height * scale[1])),
                           &overlay)
            ? &overlay
            : nullptr;

    float no_span[2] = { 1.0f, 1.0f };
    float down_span[2] = {
        (float)frame->width / (float)down_width,
        (float)frame->height / (float)down_height,
    };
    const int kPresetFilter = 13;
    if (preset) {
        fill_params(params0, kPresetFilter, 0, !flip, scale, frame->width,
                    frame->height, overscan / 100.0f, preset_span, true,
                    nullptr, p.extent.width, p.extent.height);
        params0->preset[0] = 1.0f;
        fill_params(params1, kPresetFilter, 0, false, scale, preset_out_width,
                    preset_out_height, overscan / 100.0f, no_span, false,
                    overlay_ptr, p.extent.width, p.extent.height);
        write_descriptor(p.descriptor_sets[0], p.display_view,
                         p.nearest_sampler, 0);
        write_descriptor(p.descriptor_sets[1], p.preset_out_view,
                         p.linear_sampler, kParamsStride);
    } else {
        if (downsample) {
            fill_params(params0, filter, 0, !flip, scale, frame->width,
                        frame->height, overscan / 100.0f, down_span, true,
                        overlay_ptr, p.extent.width, p.extent.height);
            if (fsr) {
                fill_params(params1, filter, 0, false, scale, down_width,
                            down_height, overscan / 100.0f, no_span, false,
                            overlay_ptr, p.extent.width, p.extent.height);
                fill_params(params2, filter, 1, false, scale, fsr_width,
                            fsr_height, overscan / 100.0f, no_span, false,
                            overlay_ptr, p.extent.width, p.extent.height);
            } else {
                fill_params(params1, filter, 0, false, scale, down_width,
                            down_height, overscan / 100.0f, no_span, false,
                            overlay_ptr, p.extent.width, p.extent.height);
            }
        } else if (fsr) {
            fill_params(params0, filter, 0, !flip, scale, frame->width,
                        frame->height, overscan / 100.0f, no_span, false,
                        overlay_ptr, p.extent.width, p.extent.height);
            fill_params(params1, filter, 1, false, scale, fsr_width,
                        fsr_height, overscan / 100.0f, no_span, false,
                        overlay_ptr, p.extent.width, p.extent.height);
        } else {
            fill_params(params0, filter, 0, !flip, scale, frame->width,
                        frame->height, overscan / 100.0f, no_span, false,
                        overlay_ptr, p.extent.width, p.extent.height);
        }

        VkSampler sampler =
            (filter == XGRID_FILTER_BILINEAR ||
             filter == XGRID_FILTER_SHARP_BILINEAR)
                ? p.linear_sampler
                : p.nearest_sampler;
        write_descriptor(p.descriptor_sets[0], p.display_view,
                         downsample ? p.nearest_sampler : sampler, 0);
        if (downsample && fsr) {
            write_descriptor(p.descriptor_sets[1], p.down_view,
                             p.nearest_sampler, kParamsStride);
            write_descriptor(p.descriptor_sets[2], p.fsr_view,
                             p.nearest_sampler, kParamsStride * 2);
        } else if (downsample) {
            write_descriptor(p.descriptor_sets[1], p.down_view, sampler,
                             kParamsStride);
        } else if (fsr) {
            write_descriptor(p.descriptor_sets[1], p.fsr_view,
                             p.nearest_sampler, kParamsStride);
        }
    }

    bool screen_off = nv2a_get_screen_off();
    PresentSubmission submission = {};
    submission.downsample = downsample;
    submission.fsr = fsr;
    submission.screen_off = screen_off;
    submission.scale = scale;
    submission.down_width = down_width;
    submission.down_height = down_height;
    submission.fsr_width = fsr_width;
    submission.fsr_height = fsr_height;
    submission.overlay = overlay_ptr;
    submission.preset = preset;
    submission.preset_in_width = preset_in_width;
    submission.preset_in_height = preset_in_height;
    submission.preset_out_width = preset_out_width;
    submission.preset_out_height = preset_out_height;
    submission.preset_frame = p.preset_frames;
    submission.total_subframes = frame_total;
    submission.current_subframe = frame_subframe;
    submission.preset_reuse_input = false;
    submission.signal_present_done = true;

    bool presented = submit_recorded_frame(submission, frame_ready, width,
                                           height, true);
    if (presented) {
        xemu_input_set_display_viewport((1.0f - scale[0]) * 0.5f,
                                        (1.0f - scale[1]) * 0.5f,
                                        scale[0], scale[1]);
    }
    if (presented && preset && !screen_off && !p.preset_frame_error) {
        p.preset_cached_input_valid = true;
        p.preset_cached_total = submission.total_subframes;
        p.preset_cached_in_width = preset_in_width;
        p.preset_cached_in_height = preset_in_height;
        p.preset_cached_out_width = preset_out_width;
        p.preset_cached_out_height = preset_out_height;
        p.preset_cached_extent = p.extent;
        p.preset_cached_scale[0] = scale[0];
        p.preset_cached_scale[1] = scale[1];
        p.preset_cached_overscan = overscan;
    } else if (presented) {
        p.preset_cached_input_valid = false;
    }
    return presented;
}

extern "C" bool xemu_vk_present_beam_active(void)
{
    Presenter &p = g_presenter;

    return p.preset_chain != nullptr && p.preset_beam;
}

extern "C" bool xemu_vk_present_preset_subframe(int total_subframes,
                                                int current_subframe)
{
    Presenter &p = g_presenter;

    if (p.failed || p.swapchain == VK_NULL_HANDLE || p.preset_chain == nullptr ||
        !p.preset_beam || !p.preset_cached_input_valid ||
        total_subframes < XGRID_SUBFRAME_MIN ||
        total_subframes > XGRID_SUBFRAME_MAX ||
        current_subframe < 1 || current_subframe > total_subframes ||
        total_subframes != p.preset_cached_total ||
        p.preset_cached_extent.width != p.extent.width ||
        p.preset_cached_extent.height != p.extent.height ||
        xgrid_settings_revision() != p.settings_revision_seen ||
        nv2a_get_screen_off()) {
        return false;
    }

    VkResult fence_result =
        vkWaitForFences(p.device, 1, &p.fence, VK_TRUE, UINT64_MAX);
    if (fence_result != VK_SUCCESS) {
        p.failed = true;
        log_error("Vulkan present fence failed", fence_result);
        return false;
    }

    uint8_t *params_base = static_cast<uint8_t *>(p.params_mapped);
    PresentParams *params1 =
        reinterpret_cast<PresentParams *>(params_base + kParamsStride);
    XemuOverlayFrame overlay;
    XemuOverlayFrame *overlay_ptr =
        xemu_overlay_frame(
            static_cast<int>(p.extent.width),
            static_cast<int>(p.extent.height),
            static_cast<int>(std::lround(
                (float)p.extent.width * p.preset_cached_scale[0])),
            static_cast<int>(std::lround(
                (float)p.extent.height * p.preset_cached_scale[1])),
            &overlay)
            ? &overlay
            : nullptr;
    float no_span[2] = { 1.0f, 1.0f };
    const int kPresetFilter = 13;
    fill_params(params1, kPresetFilter, 0, false, p.preset_cached_scale,
                p.preset_cached_out_width, p.preset_cached_out_height,
                p.preset_cached_overscan / 100.0f, no_span, false,
                overlay_ptr, p.extent.width, p.extent.height);
    write_descriptor(p.descriptor_sets[1], p.preset_out_view,
                     p.linear_sampler, kParamsStride);

    PresentSubmission submission = {};
    submission.downsample = false;
    submission.fsr = false;
    submission.screen_off = false;
    submission.scale = p.preset_cached_scale;
    submission.down_width = p.preset_cached_out_width;
    submission.down_height = p.preset_cached_out_height;
    submission.fsr_width = p.preset_cached_out_width;
    submission.fsr_height = p.preset_cached_out_height;
    submission.overlay = overlay_ptr;
    submission.preset = true;
    submission.preset_in_width = p.preset_cached_in_width;
    submission.preset_in_height = p.preset_cached_in_height;
    submission.preset_out_width = p.preset_cached_out_width;
    submission.preset_out_height = p.preset_cached_out_height;
    submission.preset_frame = p.preset_frames;
    submission.total_subframes = total_subframes;
    submission.current_subframe = current_subframe;
    submission.preset_reuse_input = true;
    submission.signal_present_done = false;

    FrameReady no_ready;
    bool presented = submit_recorded_frame(submission, no_ready, 0, 0, false);
    if (p.preset_frame_error) {
        p.preset_cached_input_valid = false;
        return false;
    }
    return presented;
}

extern "C" bool xemu_vk_present_take_present_done(uint64_t *semaphore)
{
    Presenter &p = g_presenter;
    VkSemaphore done = VK_NULL_HANDLE;

    lock_present_done();
    if (p.present_done_count > 0) {
        done = p.present_done[p.present_done_head];
        p.present_done_head =
            (p.present_done_head + 1) % XEMU_VK_PRESENT_DONE_MAX;
        p.present_done_count--;
    }
    unlock_present_done();

    if (done == VK_NULL_HANDLE) {
        return false;
    }
    if (semaphore != nullptr) {
        *semaphore = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(done));
    }
    return true;
}

extern "C" bool xemu_vk_present_read_pixels_into(
    const XGridFrameSurface *frame, bool flip, uint8_t *dst, size_t dst_size,
    uint32_t *width, uint32_t *height)
{
    uint32_t w = 0;
    uint32_t h = 0;

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (frame == nullptr || frame->vulkan == nullptr || dst == nullptr ||
        !create_device_state(frame->vulkan) ||
        !read_display_pixels_to(frame, flip, dst, dst_size, &w, &h)) {
        return false;
    }

    if (width != nullptr) {
        *width = w;
    }
    if (height != nullptr) {
        *height = h;
    }
    if (!g_presenter.logged_readback) {
        g_presenter.logged_readback = true;
        fprintf(stderr, "[vk present] readback %ux%u\n", w, h);
    }
    return true;
}

extern "C" uint8_t *xemu_vk_present_read_pixels(
    const XGridFrameSurface *frame, bool flip, uint32_t *width,
    uint32_t *height)
{
    uint32_t frame_width;
    uint32_t frame_height;
    uint32_t w = 0;
    uint32_t h = 0;
    size_t pixel_bytes;
    uint8_t *result;

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (frame == nullptr || frame->vulkan == nullptr) {
        return NULL;
    }
    frame_width = frame->width;
    frame_height = frame->height;
    if (frame_width == 0 || frame_height == 0 ||
        (uint64_t)frame_width * 4u > SIZE_MAX / frame_height) {
        return NULL;
    }
    pixel_bytes = (size_t)frame_width * frame_height * 4u;
    result = static_cast<uint8_t *>(g_try_malloc(pixel_bytes));
    if (result == nullptr) {
        return NULL;
    }
    if (!xemu_vk_present_read_pixels_into(frame, flip, result, pixel_bytes,
                                          &w, &h)) {
        g_free(result);
        return NULL;
    }
    if (width != nullptr) {
        *width = w;
    }
    if (height != nullptr) {
        *height = h;
    }
    return result;
}

extern "C" uint8_t *xemu_vk_present_read_rgb(
    const XGridFrameSurface *frame, bool flip, int *width, int *height)
{
    uint32_t w = 0;
    uint32_t h = 0;
    uint8_t *rgba = xemu_vk_present_read_pixels(frame, flip, &w, &h);

    if (width != nullptr) {
        *width = 0;
    }
    if (height != nullptr) {
        *height = 0;
    }
    if (rgba == nullptr || w == 0 || h == 0) {
        g_free(rgba);
        return nullptr;
    }

    size_t pixels = (size_t)w * h;
    uint8_t *rgb = static_cast<uint8_t *>(g_malloc(pixels * 3));
    for (size_t i = 0; i < pixels; i++) {
        rgb[i * 3 + 0] = rgba[i * 4 + 0];
        rgb[i * 3 + 1] = rgba[i * 4 + 1];
        rgb[i * 3 + 2] = rgba[i * 4 + 2];
    }
    g_free(rgba);

    if (width != nullptr) {
        *width = (int)w;
    }
    if (height != nullptr) {
        *height = (int)h;
    }
    return rgb;
}

extern "C" bool xemu_vk_present_capture(const XGridFrameSurface *frame,
                                        bool flip,
                                        struct XGridFrameCapture *capture,
                                        int *width, int *height)
{
    Presenter &p = g_presenter;
    uint32_t capture_width = 0;
    uint32_t capture_height = 0;

    if (capture == nullptr || width == nullptr || height == nullptr) {
        return false;
    }
    *width = 0;
    *height = 0;
    xgrid_frame_capture_init(capture);
    if (p.failed || p.device == VK_NULL_HANDLE || frame == nullptr ||
        frame->kind != XGRID_FRAME_KIND_VULKAN_IMAGE ||
        frame->vulkan == nullptr ||
        p.shutting_down.load(std::memory_order_acquire)) {
        return false;
    }
    if (!create_device_state(frame->vulkan)) {
        return false;
    }
    FrameReady frame_ready = get_frame_ready(frame);
    if (frame_ready.semaphore == VK_NULL_HANDLE &&
        !wait_display_fence(frame)) {
        return false;
    }

    capture_width = frame->width;
    capture_height = frame->height;
    if (capture_width == 0 || capture_height == 0) {
        return false;
    }

    VkImage image = frame_image(frame);
    VkDeviceSize size =
        (VkDeviceSize)capture_width * (VkDeviceSize)capture_height * 4u;
    size_t rgb_size = (size_t)capture_width * (size_t)capture_height * 3u;

    ReadbackSlot *slot = reserve_readback_slot(false, true);
    if (slot == nullptr) {
        return false;
    }
    if (!ensure_readback_slot(slot, size)) {
        VkCaptureRelease(slot);
        return false;
    }
    if (slot->rgb_capacity < rgb_size) {
        uint8_t *grown =
            static_cast<uint8_t *>(g_try_realloc(slot->rgb, rgb_size));
        if (grown == nullptr) {
            VkCaptureRelease(slot);
            return false;
        }
        slot->rgb = grown;
        slot->rgb_capacity = rgb_size;
    }

    slot->capture_width = capture_width;
    slot->capture_height = capture_height;
    slot->capture_flip = flip;
    const uint8_t *palette = nv2a_get_dac_palette();
    if (palette != nullptr) {
        memcpy(slot->palette, palette, sizeof(slot->palette));
    } else {
        for (int i = 0; i < 256; i++) {
            slot->palette[i * 3 + 0] = (uint8_t)i;
            slot->palette[i * 3 + 1] = (uint8_t)i;
            slot->palette[i * 3 + 2] = (uint8_t)i;
        }
    }
    slot->color_gamma = 100;
    xgrid_present_color(&slot->color_brightness, &slot->color_contrast,
                        &slot->color_saturation, &slot->color_gamma);

    record_readback_copy(slot->command, image, slot->buffer, capture_width,
                         capture_height);

    VkSubmitInfo submit = {};
    submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &slot->command;

    lock_present_done();
    if (p.present_done_count >= XEMU_VK_PRESENT_DONE_MAX) {
        unlock_present_done();
        VkCaptureRelease(slot);
        return false;
    }
    uint32_t semaphore_slot =
        (p.present_done_head + p.present_done_count) % XEMU_VK_PRESENT_DONE_MAX;
    VkSemaphore signal_semaphore = p.present_done[semaphore_slot];
    submit.signalSemaphoreCount = 1;
    submit.pSignalSemaphores = &signal_semaphore;
    VkPipelineStageFlags ready_wait_stage = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
    VkTimelineSemaphoreSubmitInfo timeline_info = {};
    uint64_t signal_value = 0;
    if (frame_ready.semaphore != VK_NULL_HANDLE) {
        submit.waitSemaphoreCount = 1;
        submit.pWaitSemaphores = &frame_ready.semaphore;
        submit.pWaitDstStageMask = &ready_wait_stage;
        timeline_info.sType =
            VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO;
        timeline_info.waitSemaphoreValueCount = 1;
        timeline_info.pWaitSemaphoreValues = &frame_ready.value;
        timeline_info.signalSemaphoreValueCount = 1;
        timeline_info.pSignalSemaphoreValues = &signal_value;
        submit.pNext = &timeline_info;
    }

    vkResetFences(p.device, 1, &slot->fence);
    xemu_vk_queue_lock();
    VkResult submit_result = vkQueueSubmit(p.queue, 1, &submit, slot->fence);
    xemu_vk_queue_unlock();
    if (submit_result == VK_SUCCESS) {
        p.present_done_count++;
    }
    unlock_present_done();

    if (submit_result != VK_SUCCESS) {
        p.failed = true;
        VkCaptureRelease(slot);
        return false;
    }

    capture->opaque = slot;
    capture->acquire = VkCaptureAcquire;
    capture->release = VkCaptureRelease;
    *width = (int)capture_width;
    *height = (int)capture_height;
    return true;
}

extern "C" bool xemu_vk_present_screenshot(const XGridFrameSurface *frame,
                                           bool flip)
{
    std::vector<uint8_t> pixels;
    uint32_t width = 0;
    uint32_t height = 0;

    if (frame == nullptr || frame->vulkan == nullptr ||
        !create_device_state(frame->vulkan) ||
        !read_display_pixels(frame, flip, pixels, &width, &height)) {
        return false;
    }

    xemu_present_save_rgb(pixels.data(), (int)width, (int)height);
    return true;
}

extern "C" bool xemu_vk_present_get_modes(uint32_t *present_mode,
                                          uint32_t *hdr_mode)
{
    Presenter &p = g_presenter;

    if (p.swapchain == VK_NULL_HANDLE) {
        return false;
    }
    if (present_mode != nullptr) {
        *present_mode = p.active_mode.load();
    }
    if (hdr_mode != nullptr) {
        *hdr_mode = (uint32_t)p.hdr_mode.load();
    }
    return true;
}

extern "C" void xemu_vk_present_release_display_image(void)
{
    /*
     * Called from the renderer while the frame mailbox excludes presentation
     * and after the device is idle, so destroying the cached view here cannot
     * race a queued present submission.
     */
    Presenter &p = g_presenter;

    p.preset_cached_input_valid = false;
    if (p.device != VK_NULL_HANDLE && p.display_view != VK_NULL_HANDLE) {
        vkDestroyImageView(p.device, p.display_view, nullptr);
    }
    p.display_view = VK_NULL_HANDLE;
    p.display_image = VK_NULL_HANDLE;
    p.display_width = 0;
    p.display_height = 0;
}

extern "C" void xemu_vk_present_cleanup(void)
{
    Presenter &p = g_presenter;

    p.shutting_down.store(true, std::memory_order_release);
    {
        std::unique_lock<std::mutex> lock(p.readback_mutex);
        p.readback_cv.wait(lock, [] {
            for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
                if (g_presenter.readback[i].leased.load(
                        std::memory_order_acquire)) {
                    return false;
                }
            }
            return true;
        });
    }

    if (p.device != VK_NULL_HANDLE) {
        xemu_vk_queue_lock();
        vkDeviceWaitIdle(p.device);
        xemu_vk_queue_unlock();
    }

    destroy_preset_chain(p);
    destroy_render_targets();
    destroy_overlay_resources();
    xemu_overlay_shutdown();

    if (p.swapchain_pass != VK_NULL_HANDLE) {
        vkDestroyRenderPass(p.device, p.swapchain_pass, nullptr);
        p.swapchain_pass = VK_NULL_HANDLE;
    }
    if (p.fsr_pass != VK_NULL_HANDLE) {
        vkDestroyRenderPass(p.device, p.fsr_pass, nullptr);
        p.fsr_pass = VK_NULL_HANDLE;
    }
    if (p.swapchain_pipeline != VK_NULL_HANDLE) {
        vkDestroyPipeline(p.device, p.swapchain_pipeline, nullptr);
        p.swapchain_pipeline = VK_NULL_HANDLE;
    }
    if (p.fsr_pipeline != VK_NULL_HANDLE) {
        vkDestroyPipeline(p.device, p.fsr_pipeline, nullptr);
        p.fsr_pipeline = VK_NULL_HANDLE;
    }
    if (p.display_view != VK_NULL_HANDLE) {
        vkDestroyImageView(p.device, p.display_view, nullptr);
        p.display_view = VK_NULL_HANDLE;
    }
    if (p.pipeline_layout != VK_NULL_HANDLE) {
        vkDestroyPipelineLayout(p.device, p.pipeline_layout, nullptr);
        p.pipeline_layout = VK_NULL_HANDLE;
    }
    if (p.descriptor_pool != VK_NULL_HANDLE) {
        vkDestroyDescriptorPool(p.device, p.descriptor_pool, nullptr);
        p.descriptor_pool = VK_NULL_HANDLE;
    }
    if (p.descriptor_layout != VK_NULL_HANDLE) {
        vkDestroyDescriptorSetLayout(p.device, p.descriptor_layout, nullptr);
        p.descriptor_layout = VK_NULL_HANDLE;
    }
    if (p.linear_sampler != VK_NULL_HANDLE) {
        vkDestroySampler(p.device, p.linear_sampler, nullptr);
        p.linear_sampler = VK_NULL_HANDLE;
    }
    if (p.nearest_sampler != VK_NULL_HANDLE) {
        vkDestroySampler(p.device, p.nearest_sampler, nullptr);
        p.nearest_sampler = VK_NULL_HANDLE;
    }
    if (p.params_mapped != nullptr) {
        vkUnmapMemory(p.device, p.params_memory);
        p.params_mapped = nullptr;
    }
    if (p.params_buffer != VK_NULL_HANDLE) {
        vkDestroyBuffer(p.device, p.params_buffer, nullptr);
        p.params_buffer = VK_NULL_HANDLE;
    }
    if (p.params_memory != VK_NULL_HANDLE) {
        vkFreeMemory(p.device, p.params_memory, nullptr);
        p.params_memory = VK_NULL_HANDLE;
    }
    for (uint32_t i = 0; i < XEMU_VK_READBACK_SLOTS; i++) {
        ReadbackSlot &slot = p.readback[i];

        if (slot.buffer != VK_NULL_HANDLE) {
            vkDestroyBuffer(p.device, slot.buffer, nullptr);
            slot.buffer = VK_NULL_HANDLE;
        }
        if (slot.memory != VK_NULL_HANDLE) {
            vkFreeMemory(p.device, slot.memory, nullptr);
            slot.memory = VK_NULL_HANDLE;
        }
        if (slot.fence != VK_NULL_HANDLE) {
            vkDestroyFence(p.device, slot.fence, nullptr);
            slot.fence = VK_NULL_HANDLE;
        }
        g_free(slot.rgb);
        slot.rgb = nullptr;
        slot.rgb_capacity = 0;
        slot.capture_width = 0;
        slot.capture_height = 0;
        slot.capture_flip = false;
        slot.leased.store(false, std::memory_order_release);
        slot.command = VK_NULL_HANDLE;
        slot.size = 0;
    }
    p.readback_next = 0;
    if (p.image_available != VK_NULL_HANDLE) {
        vkDestroySemaphore(p.device, p.image_available, nullptr);
        p.image_available = VK_NULL_HANDLE;
    }
    if (p.render_finished != VK_NULL_HANDLE) {
        vkDestroySemaphore(p.device, p.render_finished, nullptr);
        p.render_finished = VK_NULL_HANDLE;
    }
    lock_present_done();
    for (uint32_t i = 0; i < XEMU_VK_PRESENT_DONE_MAX; i++) {
        if (p.present_done[i] != VK_NULL_HANDLE) {
            vkDestroySemaphore(p.device, p.present_done[i], nullptr);
            p.present_done[i] = VK_NULL_HANDLE;
        }
    }
    p.present_done_head = 0;
    p.present_done_count = 0;
    unlock_present_done();
    if (p.fence != VK_NULL_HANDLE) {
        vkDestroyFence(p.device, p.fence, nullptr);
        p.fence = VK_NULL_HANDLE;
    }
    if (p.command_pool != VK_NULL_HANDLE) {
        vkDestroyCommandPool(p.device, p.command_pool, nullptr);
        p.command_pool = VK_NULL_HANDLE;
        p.command_buffer = VK_NULL_HANDLE;
    }
    if (p.surface != VK_NULL_HANDLE) {
        vkDestroySurfaceKHR(p.instance, p.surface, nullptr);
        p.surface = VK_NULL_HANDLE;
    }

    p.instance = VK_NULL_HANDLE;
    p.physical_device = VK_NULL_HANDLE;
    p.device = VK_NULL_HANDLE;
    p.queue = VK_NULL_HANDLE;
    p.swapchain_format = VK_FORMAT_UNDEFINED;
    p.extent = { 0, 0 };
    p.display_image = VK_NULL_HANDLE;
    p.display_width = 0;
    p.display_height = 0;
    p.failed = false;
    p.warned = false;
}
