/*
 * xemu SDL display driver
 *
 * Copyright (c) 2020-2025 Matt Borgerson
 *
 * Based on sdl2.c, sdl2-gl.c
 *
 * Copyright (c) 2003 Fabrice Bellard
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in
 * all copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 * THE SOFTWARE.
 */
/* Ported SDL 1.2 code to 2.0 by Dave Airlie. */

#include "qemu/osdep.h"
#include "qemu/module.h"
#include "qemu/atomic.h"
#include "qemu/audio.h"
#include "qemu/thread.h"
#include "qemu/main-loop.h"
#include "qemu/rcu.h"
#include "qemu-version.h"
#include "qapi/error.h"
#include "qapi/qapi-commands-block.h"
#include "block/aio.h"
#include "qobject/qdict.h"
#include "ui/console.h"
#include "ui/input.h"
#include "ui/kbd-state.h"
#include "system/runstate.h"
#include "system/runstate-action.h"
#include "system/system.h"
#include "system/cpu-timers.h"
#include "xemu-present.hh"
#include "../xgrid-core/events/xgrid-events.h"
#include "../xgrid-core/cpu/xgrid-cpu-pace.h"
#include "../xgrid-core/display/xgrid-display.h"
#include "../xgrid-core/display/xgrid-speed.h"
#include "../xgrid-core/display/xgrid-frame-sink.h"
#include "../xgrid-core/display/xgrid-subframe.h"
#include "../xgrid-core/record/xgrid-record.h"
#include "../xgrid-core/command/xgrid-command.h"
#include "../xgrid-core/context/xgrid-context.h"
#include "../xgrid-core/lifecycle/xgrid-lifecycle.h"
#include "../xgrid-core/window/xgrid-host-window.h"
#include "../xgrid-core/block/xgrid-mods-runtime.h"
#include "../xgrid-core/settings/xgrid-settings.h"
#include "../xgrid-core/media/xgrid-media-service.h"
#include "xemu-input.h"
#include "xemu-vk-present.h"
#include "xemu-window.h"
#include "xemu-settings.h"
#include "xemu-snapshots.h"
#include "xemu-version.h"
#include "xemu-os-utils.h"
#include "xemu-run.h"
#include "../xgrid-core/abi/xgrid-core-internal.h"
#include "../xgrid-core/control/xgrid-control.h"
#include "../xgrid-core/input/xgrid-input.h"

#include "data/xgrid-icon.png.h"

#include "hw/xbox/smbus.h" // For eject, drive tray
#include "hw/xbox/nv2a/nv2a.h"
#include "hw/xbox/nv2a/debug.h"
#include "hw/xbox/nv2a/debug_gl.h"
#include "ui/xemu-notifications.h"
#include "ui/xemu-overlay.h"

#include <stb_image.h>
#include <locale.h>
#include <math.h>
#include <SDL3/SDL.h>
#if defined(__APPLE__)
#include <SDL3/SDL_metal.h>
#endif

#ifdef _WIN32
#include <windows.h>
#include "win32-dxgi-present.h"
#endif

#include "../xgrid-core/display/xgrid-display.h"
#include "../xgrid-core/diagnostics/xgrid-crash.h"
#include "../xgrid-core/diagnostics/xgrid-diagnostics.h"

#ifndef DEBUG_XEMU_C
#define DEBUG_XEMU_C 0
#endif

#if DEBUG_XEMU_C
#define DPRINTF(...) fprintf(stderr, __VA_ARGS__)
#else
#define DPRINTF(...)
#endif

uint64_t vblank_interval_ns = 16666666LL;
bool use_vblank_timer_thread = true;

/*
 * XGrid: fast-forward scales the vblank pace and the guest's virtual clock
 * together. The shell and the core window's Space handler both request a
 * multiplier; the requested value is published atomically immediately so the
 * vblank thread, present loop, overlay and speed readback agree, while the
 * virtual-clock scale itself is applied on the main loop where timers and the
 * vCPU may safely observe it.
 */
static int xemu_speed_multiplier = 1;

static void xemu_apply_speed_scale(void *opaque)
{
    int multiplier;
    (void)opaque;

    /*
     * Read the latest request rather than a captured value: one-shot BHs are
     * queued LIFO, so several quick toggles must all converge on the final
     * atomic request instead of letting an older BH win last.
     */
    multiplier = xgrid_speed_clamp(qatomic_read(&xemu_speed_multiplier));
    xgrid_input_set_speed(multiplier);

    /*
     * Guest timers run on QEMU_CLOCK_VIRTUAL. Scaling that clock is what makes
     * the machine itself faster; the vblank pace below only matches the
     * display refresh to it.
     */
    cpus_set_virtual_clock_scale(multiplier);
}

void xemu_set_speed_multiplier(int multiplier)
{
    multiplier = xgrid_speed_clamp(multiplier);
    qatomic_set(&xemu_speed_multiplier, multiplier);
    xemu_apply_speed_scale(NULL);
}

void xemu_request_speed_multiplier(int multiplier)
{
    multiplier = xgrid_speed_clamp(multiplier);
    qatomic_set(&xemu_speed_multiplier, multiplier);
    /* Publish the speed for the shell's shared-section readback immediately. */
    xgrid_input_set_speed(multiplier);

    AioContext *context = qemu_get_aio_context();
    if (context != NULL) {
        aio_bh_schedule_oneshot(context, xemu_apply_speed_scale, NULL);
    } else {
        xemu_apply_speed_scale(NULL);
    }
}

int xemu_get_speed_multiplier(void)
{
    return qatomic_read(&xemu_speed_multiplier);
}

static int64_t vblank_interval_current_ns(void)
{
    uint64_t interval = nv2a_get_refresh_interval_ns();

    if (interval == 0) {
        interval = vblank_interval_ns;
    }
    return interval / qatomic_read(&xemu_speed_multiplier);
}

#ifdef _WIN32
/*
 * The shell has no ABI into a separate core process. It powers the same
 * fast-forward control by posting this registered message to the core window;
 * a window message needs no shared section.
 */
#define XGRID_SPEED_MESSAGE_NAME L"XGrid.SetSpeed"

static UINT xgrid_speed_message;

bool xgrid_speed_message_handle(void *opaque)
{
    MSG *msg = opaque;

    if (xgrid_speed_message != 0 && msg->message == xgrid_speed_message) {
        int multiplier = (int)msg->wParam;
        if (multiplier >= XGRID_SPEED_MIN &&
            multiplier <= XGRID_SPEED_MAX) {
            xemu_request_speed_multiplier(multiplier);
        }
        return true;
    }

    return false;
}

static bool xgrid_speed_message_hook(void *userdata, MSG *msg)
{
    (void)userdata;
    return !xgrid_speed_message_handle(msg);
}

static void xgrid_speed_message_register(void)
{
    xgrid_speed_message = RegisterWindowMessageW(XGRID_SPEED_MESSAGE_NAME);
    if (xgrid_speed_message != 0) {
        SDL_SetWindowsMessageHook(xgrid_speed_message_hook, NULL);
    }
}
#endif

struct xemu_console {
    DisplayChangeListener dcl;
    DisplaySurface *surface;
    DisplayOptions *opts;
    SDL_Window *real_window;
    int idx;
    int hidden;
    int ignore_hotkeys;
    SDL_GLContext winctx;
    QKbdState *kbd;
    uint32_t vga_surface_generation;
    uint32_t vga_presented_generation;
    uint32_t vga_handled_generation;
    uint64_t guest_flip_seen;
    uint64_t state_update_seen;

    /* Persistent OpenGL texture for the VGA/2D fallback path. */
    GLuint vga_texture;
    DisplaySurface *vga_texture_surface;
    int vga_texture_width;
    int vga_texture_height;
    int vga_texture_stride;
    pixman_format_code_t vga_texture_format;
    const void *vga_texture_data;
};

#ifdef _WIN32
#include "nvapi.h"
// Provide hint to prefer high-performance graphics for hybrid systems
// https://gpuopen.com/learn/amdpowerxpressrequesthighperformance/
__declspec(dllexport) DWORD AmdPowerXpressRequestHighPerformance = 1;
// https://docs.nvidia.com/gameworks/content/technologies/desktop/optimus.htm
__declspec(dllexport) DWORD NvOptimusEnablement = 1;
#endif

static int num_outputs;
static struct xemu_console *scon_list;
static SDL_Surface *guest_sprite_surface;
static int gui_grab; /* if true, all keyboard/mouse events are grabbed */
static bool alt_grab;
static bool ctrl_grab;
static int gui_saved_grab;
static int gui_fullscreen;
static int gui_fullscreen_request = -1;
static int gui_grab_code = SDL_KMOD_LALT | SDL_KMOD_LCTRL;
static SDL_Cursor *sdl_cursor_normal;
static SDL_Cursor *sdl_cursor_hidden;
static int absolute_enabled;
static int guest_cursor;
static int guest_x, guest_y;
static SDL_Cursor *guest_sprite;
static Notifier mouse_mode_notifier;
static SDL_Window *m_window;
static int m_window_refresh_hz;
#if defined(__APPLE__)
static SDL_MetalView m_metal_view;
#endif

SDL_Window *xemu_get_main_window(void)
{
    return m_window;
}

static void update_window_refresh_hz(void)
{
    int hz = 0;

    if (m_window != NULL) {
        SDL_DisplayID display = SDL_GetDisplayForWindow(m_window);
        const SDL_DisplayMode *mode = SDL_GetCurrentDisplayMode(display);
        if (mode != NULL && mode->refresh_rate > 0.0f) {
            hz = (int)(mode->refresh_rate + 0.5f);
        }
    }

    qatomic_set(&m_window_refresh_hz, hz);
}

double xemu_get_window_refresh_hz(void)
{
    return qatomic_read(&m_window_refresh_hz);
}

XGridHostWindow *xemu_get_host_window(void)
{
    return (XGridHostWindow *)m_window;
}

void *xgrid_host_window_native(XGridHostWindow *window,
                               XGridHostWindowNative kind)
{
    SDL_Window *sdl = (SDL_Window *)window;

    if (sdl == NULL) {
        return NULL;
    }

    switch (kind) {
    case XGRID_HOST_WINDOW_NATIVE_WIN32_HWND:
        return SDL_GetPointerProperty(SDL_GetWindowProperties(sdl),
                                      SDL_PROP_WINDOW_WIN32_HWND_POINTER,
                                      NULL);
    case XGRID_HOST_WINDOW_NATIVE_X11_DISPLAY:
        return SDL_GetPointerProperty(SDL_GetWindowProperties(sdl),
                                      SDL_PROP_WINDOW_X11_DISPLAY_POINTER,
                                      NULL);
    case XGRID_HOST_WINDOW_NATIVE_X11_WINDOW:
        return (void *)(uintptr_t)SDL_GetNumberProperty(
            SDL_GetWindowProperties(sdl), SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0);
    case XGRID_HOST_WINDOW_NATIVE_WAYLAND_DISPLAY:
        return SDL_GetPointerProperty(SDL_GetWindowProperties(sdl),
                                      SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER,
                                      NULL);
    case XGRID_HOST_WINDOW_NATIVE_WAYLAND_SURFACE:
        return SDL_GetPointerProperty(SDL_GetWindowProperties(sdl),
                                      SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER,
                                      NULL);
    case XGRID_HOST_WINDOW_NATIVE_COCOA_WINDOW:
        return SDL_GetPointerProperty(SDL_GetWindowProperties(sdl),
                                      SDL_PROP_WINDOW_COCOA_WINDOW_POINTER,
                                      NULL);
    case XGRID_HOST_WINDOW_NATIVE_METAL_LAYER:
#if defined(__APPLE__)
        if (m_metal_view == NULL) {
            m_metal_view = SDL_Metal_CreateView(sdl);
        }
        return m_metal_view != NULL ? SDL_Metal_GetLayer(m_metal_view) : NULL;
#else
        return NULL;
#endif
    default:
        return NULL;
    }
}

const char *xgrid_host_window_video_driver(XGridHostWindow *window)
{
    (void)window;
    return SDL_GetCurrentVideoDriver();
}

bool xgrid_host_window_get_size(XGridHostWindow *window, int *width,
                                int *height)
{
    return window != NULL && SDL_GetWindowSize((SDL_Window *)window, width,
                                               height);
}

bool xgrid_host_window_get_pixel_size(XGridHostWindow *window, int *width,
                                      int *height)
{
    return window != NULL &&
           SDL_GetWindowSizeInPixels((SDL_Window *)window, width, height);
}

bool xgrid_host_window_is_hidden(XGridHostWindow *window)
{
    return window == NULL ||
           (SDL_GetWindowFlags((SDL_Window *)window) & SDL_WINDOW_HIDDEN) != 0;
}

void xgrid_host_window_show(XGridHostWindow *window)
{
    if (window != NULL) {
        SDL_ShowWindow((SDL_Window *)window);
    }
}

void xgrid_host_window_hide(XGridHostWindow *window)
{
    if (window != NULL) {
        SDL_HideWindow((SDL_Window *)window);
    }
}

void xgrid_host_window_focus(XGridHostWindow *window)
{
    if (window != NULL) {
        SDL_RaiseWindow((SDL_Window *)window);
    }
}

void xgrid_host_window_set_title(XGridHostWindow *window, const char *title)
{
    if (window != NULL) {
        SDL_SetWindowTitle((SDL_Window *)window, title);
    }
}

bool xgrid_host_window_set_fullscreen(XGridHostWindow *window, bool fullscreen)
{
    return window != NULL &&
           SDL_SetWindowFullscreen((SDL_Window *)window, fullscreen);
}

static SDL_GLContext m_context;
static QemuSemaphore display_init_sem;
static QemuSemaphore display_shutdown_sem;
static QEMUTimer *vblank_timer;
static QemuThread vblank_thread;
static bool qemu_exiting;
static int exit_status;
static bool xemu_stop_requested;

void tcg_register_init_ctx(void); // tcg.c

#if DEBUG_XEMU_C
static uint64_t lock_held_acc;
static uint64_t lock_start;
#endif

static void xemu_main_loop_lock(void)
{
    qemu_mutex_lock_main_loop();
    bql_lock();
#if DEBUG_XEMU_C
    lock_start = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
#endif
}

static void xemu_main_loop_unlock(void)
{
#if DEBUG_XEMU_C
    lock_held_acc += qemu_clock_get_ns(QEMU_CLOCK_REALTIME) - lock_start;
#endif
    bql_unlock();
    qemu_mutex_unlock_main_loop();
}

/*
 * The shell asks for a screenshot through the ABI. The frame path owns the
 * display texture, so the request is latched here and served after the next
 * presented frame.
 */
static int screenshot_pending;

/*
 * The GL present path hands the display texture back to the renderer one
 * frame later. This fence covers the draw that samples it, so the mailbox is
 * not released while the GPU may still be reading the texture.
 */
static GLsync g_present_sync;

/*
 * Reusable CPU pixels for the full-pixel display sink and TAS frame hashing.
 * The render loop serializes both users, so one grow-only buffer avoids
 * allocating and freeing a full frame on every publication.
 */
static uint8_t *g_pixel_scratch;
static size_t g_pixel_scratch_size;

static uint8_t *xemu_pixel_scratch(size_t size)
{
    if (size == 0) {
        return NULL;
    }
    if (g_pixel_scratch_size < size) {
        uint8_t *grown = g_try_realloc(g_pixel_scratch, size);
        if (grown == NULL) {
            return NULL;
        }
        g_pixel_scratch = grown;
        g_pixel_scratch_size = size;
    }
    return g_pixel_scratch;
}

void xemu_request_screenshot(void)
{
    qatomic_set(&screenshot_pending, 1);
    nv2a_note_display_update();
}

static struct xemu_console *get_scon_from_window(uint32_t window_id)
{
    int i;
    for (i = 0; i < num_outputs; i++) {
        if (scon_list[i].real_window == SDL_GetWindowFromID(window_id)) {
            return &scon_list[i];
        }
    }
    return NULL;
}

static void window_resize(struct xemu_console *scon)
{
    if (!scon->real_window) {
        return;
    }

    SDL_SetWindowSize(scon->real_window,
                      surface_width(scon->surface),
                      surface_height(scon->surface));
}

static void hide_cursor(struct xemu_console *scon)
{
    if (scon->opts->has_show_cursor && scon->opts->show_cursor) {
        return;
    }

    SDL_HideCursor();
    SDL_SetCursor(sdl_cursor_hidden);

    if (!qemu_input_is_absolute(scon->dcl.con)) {
        SDL_SetWindowRelativeMouseMode(scon->real_window, true);
    }
}

static void show_cursor(struct xemu_console *scon)
{
    if (scon->opts->has_show_cursor && scon->opts->show_cursor) {
        return;
    }

    if (!qemu_input_is_absolute(scon->dcl.con)) {
        SDL_SetWindowRelativeMouseMode(scon->real_window, false);
    }

    if (guest_cursor &&
        (gui_grab || qemu_input_is_absolute(scon->dcl.con) || absolute_enabled)) {
        SDL_SetCursor(guest_sprite);
    } else {
        SDL_SetCursor(sdl_cursor_normal);
    }

    SDL_ShowCursor();
}

static void grab_start(struct xemu_console *scon)
{
}

static void grab_end(struct xemu_console *scon)
{
    SDL_SetWindowKeyboardGrab(scon->real_window, false);
    SDL_SetWindowMouseGrab(scon->real_window, false);
    gui_grab = 0;
    show_cursor(scon);
}

static void absolute_mouse_grab(struct xemu_console *scon)
{
    float mouse_x, mouse_y;
    int scr_w, scr_h;
    SDL_GetMouseState(&mouse_x, &mouse_y);
    SDL_GetWindowSize(scon->real_window, &scr_w, &scr_h);
    if (mouse_x > 0 && mouse_x < scr_w - 1 &&
        mouse_y > 0 && mouse_y < scr_h - 1) {
        grab_start(scon);
    }
}

static void mouse_mode_change(Notifier *notify, void *data)
{
    if (qemu_input_is_absolute(scon_list[0].dcl.con)) {
        if (!absolute_enabled) {
            absolute_enabled = 1;
            SDL_SetWindowRelativeMouseMode(scon_list[0].real_window, false);
            absolute_mouse_grab(&scon_list[0]);
        }
    } else if (absolute_enabled) {
        if (!gui_fullscreen) {
            grab_end(&scon_list[0]);
        }
        absolute_enabled = 0;
    }
}

static void send_mouse_event(struct xemu_console *scon, int dx, int dy,
                                 int x, int y, int state)
{
    static uint32_t bmap[INPUT_BUTTON__MAX] = {
        [INPUT_BUTTON_LEFT]       = SDL_BUTTON_MASK(SDL_BUTTON_LEFT),
        [INPUT_BUTTON_MIDDLE]     = SDL_BUTTON_MASK(SDL_BUTTON_MIDDLE),
        [INPUT_BUTTON_RIGHT]      = SDL_BUTTON_MASK(SDL_BUTTON_RIGHT),
    };
    static uint32_t prev_state;

    if (prev_state != state) {
        qemu_input_update_buttons(scon->dcl.con, bmap, prev_state, state);
        prev_state = state;
    }

    if (qemu_input_is_absolute(scon->dcl.con)) {
        qemu_input_queue_abs(scon->dcl.con, INPUT_AXIS_X,
                             x, 0, surface_width(scon->surface));
        qemu_input_queue_abs(scon->dcl.con, INPUT_AXIS_Y,
                             y, 0, surface_height(scon->surface));
    } else {
        if (guest_cursor) {
            x -= guest_x;
            y -= guest_y;
            guest_x += x;
            guest_y += y;
            dx = x;
            dy = y;
        }
        qemu_input_queue_rel(scon->dcl.con, INPUT_AXIS_X, dx);
        qemu_input_queue_rel(scon->dcl.con, INPUT_AXIS_Y, dy);
    }
    qemu_input_event_sync();
}

static void set_full_screen(struct xemu_console *scon, bool set)
{
    gui_fullscreen = set;

    if (gui_fullscreen) {
        const SDL_DisplayMode *mode = NULL;
        SDL_DisplayMode **modes = NULL;
        bool exclusive;
        __atomic_load(&g_config.display.window.fullscreen_exclusive, &exclusive,
                      __ATOMIC_RELAXED);
        if (exclusive) {
            SDL_DisplayID display = SDL_GetDisplayForWindow(scon->real_window);
            if (display) {
                int num_modes = 0;
                modes = SDL_GetFullscreenDisplayModes(display, &num_modes);
                if (modes && num_modes > 0) {
                    // First mode is the highest resolution, typically the native resolution
                    mode = modes[0];
                }
            }
            if (mode) {
                fprintf(stderr, "Selected exclusive fullscreen mode: %dx%d pixel_density=%f refresh_rate=%f\n", mode->w, mode->h, mode->pixel_density, mode->refresh_rate);
            } else {
                fprintf(stderr, "Failed to get fullscreen display mode: %s\n", SDL_GetError());
            }
        }
        SDL_SetWindowFullscreenMode(scon->real_window, mode);
        SDL_free(modes);
        SDL_SetWindowFullscreen(scon->real_window, true);
        update_window_refresh_hz();
        gui_saved_grab = gui_grab;
        grab_start(scon);
    } else {
        if (!gui_saved_grab) {
            grab_end(scon);
        }
        SDL_SetWindowFullscreen(scon->real_window, false);
        update_window_refresh_hz();
    }
}

static void toggle_full_screen(struct xemu_console *scon)
{
    set_full_screen(scon, !gui_fullscreen);
}

bool xemu_request_fullscreen(int mode)
{
    if (mode < XEMU_FULLSCREEN_TOGGLE || mode > XEMU_FULLSCREEN_LEAVE) {
        return false;
    }

    qatomic_set(&gui_fullscreen_request, mode);
    return true;
}

static void apply_fullscreen_request(void)
{
    int mode = qatomic_xchg(&gui_fullscreen_request, -1);

    if (mode < XEMU_FULLSCREEN_TOGGLE || mode > XEMU_FULLSCREEN_LEAVE ||
        num_outputs <= 0 || scon_list == NULL ||
        scon_list[0].real_window == NULL) {
        return;
    }

    switch (mode) {
    case XEMU_FULLSCREEN_TOGGLE:
        toggle_full_screen(&scon_list[0]);
        break;
    case XEMU_FULLSCREEN_ENTER:
        if (!gui_fullscreen) {
            toggle_full_screen(&scon_list[0]);
        }
        break;
    case XEMU_FULLSCREEN_LEAVE:
        if (gui_fullscreen) {
            toggle_full_screen(&scon_list[0]);
        }
        break;
    default:
        break;
    }
}

static int get_mod_state(void)
{
    SDL_Keymod mod = SDL_GetModState();

    if (alt_grab) {
        return (mod & (gui_grab_code | SDL_KMOD_LSHIFT)) ==
            (gui_grab_code | SDL_KMOD_LSHIFT);
    } else if (ctrl_grab) {
        return (mod & SDL_KMOD_RCTRL) == SDL_KMOD_RCTRL;
    } else {
        return (mod & gui_grab_code) == gui_grab_code;
    }
}

static void process_key(struct xemu_console *scon, SDL_KeyboardEvent *ev)
{
    int qcode;

    if (ev->scancode >= qemu_input_map_usb_to_qcode_len) {
        return;
    }
    qcode = qemu_input_map_usb_to_qcode[ev->scancode];
    qkbd_state_key_event(scon->kbd, qcode, ev->type == SDL_EVENT_KEY_DOWN);
}

static bool xgrid_speed_key_down;

/* Mouse-to-stick capture state for the shared input sink. A click in the
 * game window takes the mouse when the shell asks for it; Esc or losing
 * focus lets it go. */
static bool xgrid_mouse_held;
static SDL_Window *xgrid_mouse_window;
static uint32_t xgrid_mouse_buttons;

static uint32_t xgrid_mouse_button_bit(Uint8 button)
{
    return button >= 1 && button <= 5 ? 1u << (button - 1) : 0u;
}

static bool xgrid_mouse_button_event(SDL_Event *ev, bool down)
{
    struct xemu_console *scon = get_scon_from_window(ev->button.windowID);

    if (scon == NULL || scon->real_window == NULL) {
        return false;
    }

    if (xgrid_mouse_held) {
        if (xgrid_mouse_window != scon->real_window) {
            return false;
        }

        uint32_t bit = xgrid_mouse_button_bit(ev->button.button);
        if (bit != 0) {
            if (down) {
                xgrid_mouse_buttons |= bit;
            } else {
                xgrid_mouse_buttons &= ~bit;
            }
            xgrid_input_mouse_buttons(xgrid_mouse_buttons);
        }
        return true;
    }

    if (down && xgrid_input_mouse_capture_requested()) {
        xgrid_mouse_held = true;
        xgrid_mouse_window = scon->real_window;
        xgrid_mouse_buttons = 0;
        SDL_SetWindowRelativeMouseMode(xgrid_mouse_window, true);
        xgrid_input_mouse_clear();
        return true;
    }

    return false;
}

static bool xgrid_mouse_motion_event(SDL_Event *ev)
{
    if (!xgrid_mouse_held) {
        return false;
    }

    SDL_Window *window = SDL_GetWindowFromID(ev->motion.windowID);
    if (window != xgrid_mouse_window) {
        return false;
    }

    xgrid_input_mouse_move(ev->motion.xrel, ev->motion.yrel);
    return true;
}

static void xgrid_mouse_capture_release(void)
{
    if (!xgrid_mouse_held) {
        return;
    }

    xgrid_mouse_held = false;
    xgrid_mouse_buttons = 0;
    if (xgrid_mouse_window != NULL) {
        SDL_SetWindowRelativeMouseMode(xgrid_mouse_window, false);
    }
    xgrid_mouse_window = NULL;
    xgrid_input_mouse_clear();
}

static void handle_keydown(SDL_Event *ev)
{
    int win;
    struct xemu_console *scon = get_scon_from_window(ev->key.windowID);
    if (scon == NULL) return;
    int gui_key_modifier_pressed = get_mod_state();
    int gui_keysym = 0;

    /*
     * XGrid: forward the shell shortcuts the game window receives to the
     * control channel, so quick save/load, recording, pause and frame step
     * work while the game window has focus. The values match the shell's
     * CoreHostShortcut constants.
     */
    if (!gui_key_modifier_pressed && !ev->key.repeat) {
        int shell_shortcut = 0;
        switch (ev->key.scancode) {
        case SDL_SCANCODE_F6:
            shell_shortcut = 1;
            break;
        case SDL_SCANCODE_F7:
            shell_shortcut = 2;
            break;
        case SDL_SCANCODE_F9:
            shell_shortcut = 3;
            break;
        case SDL_SCANCODE_P:
            shell_shortcut = 4;
            break;
        case SDL_SCANCODE_F10:
            shell_shortcut = 5;
            break;
        default:
            break;
        }
        if (shell_shortcut != 0) {
            xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_SHORTCUT, "ui",
                                  shell_shortcut,
                                  "Shell shortcut pressed in the game window");
            return;
        }
    }

    /*
     * XGrid: Space is reserved for fast-forward. The shell normally receives
     * it, but the core's own window also gets it when it has focus (standalone
     * launches, Linux/macOS and a focusable Chihiro picture). Cycle the same
     * 1x -> 4x -> 8x -> 1x pace and consume the key so the guest never sees it.
     */
    if (!gui_key_modifier_pressed && ev->key.scancode == SDL_SCANCODE_SPACE) {
        if (!ev->key.repeat) {
            xemu_request_speed_multiplier(
                xgrid_speed_next_cycle(xemu_get_speed_multiplier()));
            xgrid_speed_key_down = true;
        }
        return;
    }

    /*
     * XGrid: F8 saves a screenshot from the core window too. The shell owns
     * the same shortcut when it has focus; the core serves its own request
     * after the next present, so the picture is never read by the shell.
     */
    if (!gui_key_modifier_pressed && ev->key.scancode == SDL_SCANCODE_F8) {
        if (!ev->key.repeat) {
            xemu_request_screenshot();
        }
        return;
    }

    /*
     * XGrid: the shell normally owns F11, but the core window receives the
     * key when it has focus (separate-window launches). Queue the same
     * fullscreen change the WINDOW_FULLSCREEN command uses; changing the SDL
     * window state inside the key handler would block the event loop.
     */
    if (!gui_key_modifier_pressed && ev->key.scancode == SDL_SCANCODE_F11) {
        if (!ev->key.repeat) {
            xemu_request_fullscreen(XEMU_FULLSCREEN_TOGGLE);
        }
        return;
    }

    /*
     * XGrid: Alt+Enter is the conventional fullscreen toggle and Esc drives
     * the shell's own Esc sequence (pause, stop and show the library, then
     * close). The core window consumes both: it leaves fullscreen itself and
     * tells the shell, which owns the pause and shutdown steps. A windowed
     * core still forwards Esc so the sequence works from either window.
     */
    if ((ev->key.mod & SDL_KMOD_ALT) != 0 &&
        ev->key.scancode == SDL_SCANCODE_RETURN) {
        if (!ev->key.repeat) {
            xemu_request_fullscreen(XEMU_FULLSCREEN_TOGGLE);
        }
        return;
    }

    if (ev->key.scancode == SDL_SCANCODE_ESCAPE) {
        if (xgrid_mouse_held) {
            /* The first Esc releases a captured mouse, like the in-game menu. */
            if (!ev->key.repeat) {
                xgrid_mouse_capture_release();
            }
            return;
        }
        if (!ev->key.repeat) {
            if (gui_fullscreen) {
                xemu_request_fullscreen(XEMU_FULLSCREEN_LEAVE);
            }
            xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_ESCAPE, "ui", 0,
                                  "Escape pressed in the game window");
        }
        return;
    }

    if (!scon->ignore_hotkeys && gui_key_modifier_pressed && !ev->key.repeat) {
        switch (ev->key.scancode) {
        case SDL_SCANCODE_2:
        case SDL_SCANCODE_3:
        case SDL_SCANCODE_4:
        case SDL_SCANCODE_5:
        case SDL_SCANCODE_6:
        case SDL_SCANCODE_7:
        case SDL_SCANCODE_8:
        case SDL_SCANCODE_9:
            if (gui_grab) {
                grab_end(scon);
            }

            win = ev->key.scancode - SDL_SCANCODE_1;
            if (win < num_outputs) {
                scon_list[win].hidden = !scon_list[win].hidden;
                if (scon_list[win].real_window) {
                    if (scon_list[win].hidden) {
                        SDL_HideWindow(scon_list[win].real_window);
                    } else {
                        SDL_ShowWindow(scon_list[win].real_window);
                    }
                }
                gui_keysym = 1;
            }
            break;
        case SDL_SCANCODE_F:
            toggle_full_screen(scon);
            gui_keysym = 1;
            break;
        case SDL_SCANCODE_G:
            gui_keysym = 1;
            if (!gui_grab) {
                grab_start(scon);
            } else if (!gui_fullscreen) {
                grab_end(scon);
            }
            break;
        case SDL_SCANCODE_U:
            window_resize(scon);
            gui_keysym = 1;
            break;
        default:
            break;
        }
    }
    if (!gui_keysym) {
        process_key(scon, &ev->key);
    }
}

static void handle_keyup(SDL_Event *ev)
{
    struct xemu_console *scon = get_scon_from_window(ev->key.windowID);
    if (!scon) return;

    if (xgrid_speed_key_down && ev->key.scancode == SDL_SCANCODE_SPACE) {
        xgrid_speed_key_down = false;
        return;
    }

    scon->ignore_hotkeys = false;
    process_key(scon, &ev->key);
}

static void handle_mousemotion(SDL_Event *ev)
{
    int max_x, max_y;
    struct xemu_console *scon = get_scon_from_window(ev->motion.windowID);

    if (!scon || !qemu_console_is_graphic(scon->dcl.con)) {
        return;
    }

    if (qemu_input_is_absolute(scon->dcl.con) || absolute_enabled) {
        int scr_w, scr_h;
        SDL_GetWindowSize(scon->real_window, &scr_w, &scr_h);
        max_x = scr_w - 1;
        max_y = scr_h - 1;
        if (gui_grab && !gui_fullscreen
            && (ev->motion.x == 0 || ev->motion.y == 0 ||
                ev->motion.x == max_x || ev->motion.y == max_y)) {
            grab_end(scon);
        }
        if (!gui_grab &&
            (ev->motion.x > 0 && ev->motion.x < max_x &&
             ev->motion.y > 0 && ev->motion.y < max_y)) {
            grab_start(scon);
        }
    }
    if (gui_grab || qemu_input_is_absolute(scon->dcl.con) || absolute_enabled) {
        send_mouse_event(scon, ev->motion.xrel, ev->motion.yrel,
                             ev->motion.x, ev->motion.y, ev->motion.state);
    }
}

static void handle_mousebutton(SDL_Event *ev)
{
    int buttonstate = SDL_GetMouseState(NULL, NULL);
    SDL_MouseButtonEvent *bev;
    struct xemu_console *scon = get_scon_from_window(ev->button.windowID);

    if (!scon || !qemu_console_is_graphic(scon->dcl.con)) {
        return;
    }

    bev = &ev->button;
    if (!gui_grab && !qemu_input_is_absolute(scon->dcl.con)) {
        if (ev->type == SDL_EVENT_MOUSE_BUTTON_UP && bev->button == SDL_BUTTON_LEFT) {
            /* start grabbing all events */
            grab_start(scon);
        }
    } else {
        if (ev->type == SDL_EVENT_MOUSE_BUTTON_DOWN) {
            buttonstate |= SDL_BUTTON_MASK(bev->button);
        } else {
            buttonstate &= ~SDL_BUTTON_MASK(bev->button);
        }
        send_mouse_event(scon, 0, 0, bev->x, bev->y, buttonstate);
    }
}

static void handle_mousewheel(SDL_Event *ev)
{
    struct xemu_console *scon = get_scon_from_window(ev->wheel.windowID);
    SDL_MouseWheelEvent *wev = &ev->wheel;
    InputButton btn;

    if (!scon || !qemu_console_is_graphic(scon->dcl.con)) {
        return;
    }

    if (wev->y > 0) {
        btn = INPUT_BUTTON_WHEEL_UP;
    } else if (wev->y < 0) {
        btn = INPUT_BUTTON_WHEEL_DOWN;
    } else {
        return;
    }

    qemu_input_queue_btn(scon->dcl.con, btn, true);
    qemu_input_event_sync();
    qemu_input_queue_btn(scon->dcl.con, btn, false);
    qemu_input_event_sync();
}

static void handle_windowevent(SDL_Event *ev)
{
    struct xemu_console *scon = get_scon_from_window(ev->window.windowID);
    bool allow_close = true;

    if (!scon) {
        return;
    }

    switch (ev->type) {
    case SDL_EVENT_WINDOW_DISPLAY_CHANGED:
    case SDL_EVENT_WINDOW_ENTER_FULLSCREEN:
    case SDL_EVENT_WINDOW_LEAVE_FULLSCREEN:
        update_window_refresh_hz();
        break;
    case SDL_EVENT_WINDOW_RESIZED:
        {
            QemuUIInfo info;
            memset(&info, 0, sizeof(info));
            info.width = ev->window.data1;
            info.height = ev->window.data2;
            dpy_set_ui_info(scon->dcl.con, &info, true);

            if (!gui_fullscreen) {
                g_config.display.window.last_width = ev->window.data1;
                g_config.display.window.last_height = ev->window.data2;
            }

#ifdef _WIN32
            if (win32_dxgi_present_is_active()) {
                int width;
                int height;
                if (!SDL_GetWindowSizeInPixels(scon->real_window, &width,
                                               &height)) {
                    fprintf(stderr, "SDL_GetWindowSizeInPixels failed "
                                    "responding to resize event.\n");
                } else {
                    win32_dxgi_present_resize(width, height);
                }
            }
#endif
        }
        break;
#ifdef _WIN32
    case SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
        if (win32_dxgi_present_is_active()) {
            win32_dxgi_present_resize(ev->window.data1, ev->window.data2);
        }
        break;
#endif

    case SDL_EVENT_WINDOW_FOCUS_GAINED:
        if (!gui_grab && (qemu_input_is_absolute(scon->dcl.con) || absolute_enabled)) {
            absolute_mouse_grab(scon);
        }
        /* If a new console window opened using a hotkey receives the
         * focus, SDL sends another KEYDOWN event to the new window,
         * closing the console window immediately after.
         *
         * Work around this by ignoring further hotkey events until a
         * key is released.
         */
        scon->ignore_hotkeys = get_mod_state();
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                              XGRID_EVENT_CODE_HOST_FOCUS, "ui", 1,
                              "Game window focused");
        break;
    case SDL_EVENT_WINDOW_MOUSE_ENTER:
        if (!gui_grab && (qemu_input_is_absolute(scon->dcl.con) || absolute_enabled)) {
            absolute_mouse_grab(scon);
        }
        break;
    case SDL_EVENT_WINDOW_FOCUS_LOST:
        if (gui_grab && !gui_fullscreen) {
            grab_end(scon);
        }
        if (xgrid_mouse_held && xgrid_mouse_window == scon->real_window) {
            xgrid_mouse_capture_release();
        }
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                              XGRID_EVENT_CODE_HOST_FOCUS, "ui", 0,
                              "Game window lost focus");
        break;
    case SDL_EVENT_WINDOW_MINIMIZED:
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                              XGRID_EVENT_CODE_HOST_MINIMIZE, "ui", 1,
                              "Game window minimized");
        break;
    case SDL_EVENT_WINDOW_RESTORED:
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                              XGRID_EVENT_CODE_HOST_MINIMIZE, "ui", 0,
                              "Game window restored");
        break;
    case SDL_EVENT_WINDOW_CLOSE_REQUESTED:
        if (qemu_console_is_graphic(scon->dcl.con)) {
            if (scon->opts->has_window_close && !scon->opts->window_close) {
                allow_close = false;
            }
            if (allow_close) {
                shutdown_action = SHUTDOWN_ACTION_POWEROFF;
                qemu_system_shutdown_request(SHUTDOWN_CAUSE_HOST_UI);
            }
        } else {
            SDL_HideWindow(scon->real_window);
            scon->hidden = true;
        }
        break;
    case SDL_EVENT_WINDOW_SHOWN:
        scon->hidden = false;
        break;
    case SDL_EVENT_WINDOW_HIDDEN:
        scon->hidden = true;
        break;
    }
}

static void mouse_warp(DisplayChangeListener *dcl,
                       int x, int y, bool on)
{
    struct xemu_console *scon = container_of(dcl, struct xemu_console, dcl);

    if (!qemu_console_is_graphic(scon->dcl.con)) {
        return;
    }

    if (on) {
        if (!guest_cursor) {
            show_cursor(scon);
        }
        if (gui_grab || qemu_input_is_absolute(scon->dcl.con) || absolute_enabled) {
            SDL_SetCursor(guest_sprite);
            if (!qemu_input_is_absolute(scon->dcl.con) && !absolute_enabled) {
                SDL_WarpMouseInWindow(scon->real_window, x, y);
            }
        }
    } else if (gui_grab) {
        hide_cursor(scon);
    }
    guest_cursor = on;
    guest_x = x, guest_y = y;
}

/*
 * SDL3 3.4.20 can fault in its color-surface conversion when the guest
 * defines certain cursors. Build a monochrome mask from the QEMU RGBA image
 * instead: it keeps the pointer silhouette and hotspot without entering the
 * crashing color-cursor path.
 */
static SDL_Cursor *create_guest_cursor(const QEMUCursor *c)
{
    if (c->width == 0 || c->height == 0 || c->width > 128 || c->height > 128) {
        return NULL;
    }

    size_t stride = ((size_t)c->width + 7) / 8;
    size_t bytes = stride * (size_t)c->height;
    Uint8 *data = SDL_calloc(1, bytes);
    Uint8 *mask = SDL_calloc(1, bytes);
    if (data == NULL || mask == NULL) {
        SDL_free(data);
        SDL_free(mask);
        return NULL;
    }

    for (int y = 0; y < c->height; y++) {
        for (int x = 0; x < c->width; x++) {
            uint32_t pixel = c->data[(size_t)y * c->width + x];
            uint8_t r = (uint8_t)(pixel & 0xff);
            uint8_t g = (uint8_t)((pixel >> 8) & 0xff);
            uint8_t b = (uint8_t)((pixel >> 16) & 0xff);
            uint8_t a = (uint8_t)((pixel >> 24) & 0xff);
            if (a < 64) {
                continue;
            }

            size_t bit = (size_t)y * stride + (size_t)(x / 8);
            uint8_t value = (uint8_t)(1u << (7 - (x % 8)));
            mask[bit] |= value;
            unsigned int luminance =
                (unsigned int)r * 299u + (unsigned int)g * 587u
                + (unsigned int)b * 114u;
            if (luminance >= 128000u) {
                data[bit] |= value;
            }
        }
    }

    SDL_Cursor *cursor = SDL_CreateCursor(
        data, mask, c->width, c->height, c->hot_x, c->hot_y);
    SDL_free(data);
    SDL_free(mask);
    return cursor;
}

static void mouse_define(DisplayChangeListener *dcl,
                             QEMUCursor *c)
{

    if (guest_sprite) {
        SDL_DestroyCursor(guest_sprite);
        guest_sprite = NULL;
    }

    if (guest_sprite_surface) {
        SDL_DestroySurface(guest_sprite_surface);
        guest_sprite_surface = NULL;
    }

    guest_sprite = create_guest_cursor(c);
    if (guest_sprite == NULL) {
        guest_sprite = SDL_CreateSystemCursor(SDL_SYSTEM_CURSOR_DEFAULT);
    }
    if (guest_sprite == NULL) {
        fprintf(stderr, "Failed to make cursor from %p\n", c);
        return;
    }

    if (guest_cursor &&
        (gui_grab || qemu_input_is_absolute(dcl->con) || absolute_enabled)) {
        SDL_SetCursor(guest_sprite);
    }
}

static bool xb_surface_gl_prepare_texture(struct xemu_console *scon,
                                          DisplaySurface *surface,
                                          uint32_t vga_generation)
{
    bool layout_changed;
    bool upload;

    assert(QEMU_IS_ALIGNED(surface_stride(surface), surface_bytes_per_pixel(surface)));

    layout_changed =
        scon->vga_texture == 0 || scon->vga_texture_surface != surface ||
        scon->vga_texture_width != surface_width(surface) ||
        scon->vga_texture_height != surface_height(surface) ||
        scon->vga_texture_stride != surface_stride(surface) ||
        scon->vga_texture_format != surface_format(surface) ||
        scon->vga_texture_data != surface_data(surface);
    upload = layout_changed ||
             scon->vga_presented_generation != vga_generation;

    if (!upload && scon->vga_texture != 0) {
        return true;
    }

    switch (surface_format(surface)) {
    case PIXMAN_BE_b8g8r8x8:
    case PIXMAN_BE_b8g8r8a8:
        surface->glformat = GL_BGRA_EXT;
        surface->gltype = GL_UNSIGNED_BYTE;
        break;
    case PIXMAN_BE_x8r8g8b8:
    case PIXMAN_BE_a8r8g8b8:
        surface->glformat = GL_RGBA;
        surface->gltype = GL_UNSIGNED_BYTE;
        break;
    case PIXMAN_r5g6b5:
        surface->glformat = GL_RGB;
        surface->gltype = GL_UNSIGNED_SHORT_5_6_5;
        break;
    default:
        g_assert_not_reached();
    }

    if (scon->vga_texture == 0) {
        glGenTextures(1, &scon->vga_texture);
        if (scon->vga_texture == 0) {
            return false;
        }
    }
    glBindTexture(GL_TEXTURE_2D, scon->vga_texture);
    glPixelStorei(GL_UNPACK_ROW_LENGTH_EXT,
                  surface_stride(surface) / surface_bytes_per_pixel(surface));
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGB,
                 surface_width(surface),
                 surface_height(surface),
                 0, surface->glformat, surface->gltype,
                 surface_data(surface));
    glPixelStorei(GL_UNPACK_ROW_LENGTH_EXT, 0);

    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);

    scon->vga_texture_surface = surface;
    scon->vga_texture_width = surface_width(surface);
    scon->vga_texture_height = surface_height(surface);
    scon->vga_texture_stride = surface_stride(surface);
    scon->vga_texture_format = surface_format(surface);
    scon->vga_texture_data = surface_data(surface);
    scon->vga_presented_generation = vga_generation;
    return true;
}

static uint32_t xgrid_frame_format_from_pixman(pixman_format_code_t format)
{
    switch (format) {
    case PIXMAN_BE_b8g8r8x8:
    case PIXMAN_BE_b8g8r8a8:
        return XGRID_FRAME_FORMAT_BGRA8;
    case PIXMAN_BE_x8r8g8b8:
    case PIXMAN_BE_a8r8g8b8:
        return XGRID_FRAME_FORMAT_RGBA8;
    case PIXMAN_r5g6b5:
        return XGRID_FRAME_FORMAT_RGB565;
    default:
        return XGRID_FRAME_FORMAT_UNKNOWN;
    }
}

static bool xb_console_gl_check_format(DisplayChangeListener *dcl,
                                       pixman_format_code_t format)
{
    switch (format) {
    case PIXMAN_BE_b8g8r8x8:
    case PIXMAN_BE_b8g8r8a8:
    case PIXMAN_r5g6b5:
        return true;
    default:
        return false;
    }
}

static void gl_switch(DisplayChangeListener *dcl,
                      DisplaySurface *new_surface)
{
    struct xemu_console *scon = container_of(dcl, struct xemu_console, dcl);
    scon->surface = new_surface;
    qatomic_fetch_add(&scon->vga_surface_generation, 1);
    nv2a_note_display_update();
}

static void gl_gfx_update(DisplayChangeListener *dcl, int x, int y, int w, int h)
{
    (void)x;
    (void)y;
    (void)w;
    (void)h;
    struct xemu_console *scon = container_of(dcl, struct xemu_console, dcl);
    qatomic_fetch_add(&scon->vga_surface_generation, 1);
    nv2a_note_display_update();
}

static float update_avg(float avg, float ms, float r) {
    if (fabs(avg-ms) > 0.25*avg) avg = ms;
    else avg = avg*(1.0-r)+ms*r;
    return avg;
}

static float fps = 1.0;

static void update_fps(void)
{
    static float avg = 1.0;
    static int64_t last_update = 0;
    int64_t now = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
    if (!last_update) {
        last_update = now;
        return;
    }
    float ms = ((float)(now-last_update)/1000000.0);
    last_update = now;
    avg = update_avg(avg, ms, 0.5);
    fps = 1000.0/avg;
    /* DPRINTF is compiled out in release builds; keep the metric used. */
    (void)fps;
}

static void process_vblank(struct xemu_console *scon)
{
    assert(bql_locked());

    update_fps();

#if 0
    static uint64_t last_ns = 0;
    uint64_t now_ns = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
    uint64_t delta_ns = last_ns ? now_ns - last_ns : 0;
    fprintf(stderr, "%s delta_ns=%"PRId64"\n", __func__, delta_ns);
    last_ns = now_ns;
#endif

    graphic_hw_update(scon->dcl.con);
}

static void vblank_timer_callback(void *opaque)
{
    struct xemu_console *scon = (struct xemu_console *)opaque;

    int64_t now = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
    process_vblank(scon);
    timer_mod_ns(vblank_timer, now + vblank_interval_current_ns());
}

static void *vblank_timer_thread(void *opaque)
{
    struct xemu_console *scon = (struct xemu_console *)opaque;
    int64_t next_vblank = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);

    while (!qatomic_read(&qemu_exiting)) {
        // Schedule next vblank at fixed interval (absolute deadline)
        int64_t interval_ns = vblank_interval_current_ns();
        next_vblank += interval_ns;

        // Wait until deadline
        int64_t now = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
        if (now < next_vblank) {
            SDL_DelayPrecise(next_vblank - now);
        } else if (now > next_vblank + interval_ns) {
            // We've fallen behind by more than one frame, reset to avoid
            // rapid-fire catch-up
            next_vblank = now;
        }

        if (!qatomic_read(&qemu_exiting)) {
            xemu_main_loop_lock();
            process_vblank(scon);
            xemu_main_loop_unlock();
        }
    }

    return NULL;
}

#if DEBUG_XEMU_C
static void report_stats(void)
{
    uint64_t now = qemu_clock_get_ms(QEMU_CLOCK_REALTIME);
    static uint64_t last_reported = 0;
    static int num_frames = 0;
    uint64_t delta_ms = now - last_reported;
    num_frames += 1;
    if (delta_ms >= 1000) {
        DPRINTF("[[ ");
        DPRINTF("vblank @%fHz avg", fps);
        DPRINTF(" - bql %"PRId64"ns/iter, %g%% time avg", lock_held_acc/num_frames, (double)lock_held_acc/(double)(delta_ms * 10000.0));
        DPRINTF(" ]]\n");
        lock_held_acc = 0;
        last_reported = now;
        num_frames = 0;
    }
}
#endif

/*
 * XGrid presentation pacing.
 *
 * The guest's vblank thread decides when new guest frames exist; this loop
 * decides how often the core presents the latest one. With a limit the loop
 * waits for the next deadline, and frame skipping can drop a missed backlog so
 * a slow host is not presented a burst of stale frames. Unlimited and idle
 * screens wait for a new guest frame/update; the counters-only benchmark sink
 * keeps the historical every-iteration presentation pace.
 *
 * The limit scales with fast-forward: a 60 fps choice presents up to 240 fps at
 * 4x so fast-forward still looks like fast-forward instead of a 60 fps slideshow.
 */
static int64_t present_next_ns;
static int64_t present_interval_ns;

/* Subframe state shared with the frame sink while one guest frame is drawn. */
static XGridSubframeState g_present_subframe;
static int g_present_subframe_total = 1;
static int g_present_subframe_current = 1;

static int64_t present_target_interval_ns(int limit)
{
    int speed = qatomic_read(&xemu_speed_multiplier);
    int64_t effective = (int64_t)limit * (speed > 0 ? speed : 1);

    if (effective <= 0) {
        return 0;
    }
    if (effective > 1000) {
        effective = 1000;
    }

    return 1000000000LL / effective;
}

static void present_reconfigure(int64_t interval_ns)
{
    if (interval_ns == present_interval_ns) {
        return;
    }

    present_interval_ns = interval_ns;
    present_next_ns = 0;
}

static int64_t present_delay_ns(int64_t now)
{
    if (present_interval_ns <= 0) {
        return 0;
    }
    if (present_next_ns == 0) {
        present_next_ns = now;
    }

    return present_next_ns > now ? present_next_ns - now : 0;
}

static bool present_due(int64_t now, uint32_t *late_us)
{
    *late_us = 0;
    if (present_interval_ns <= 0) {
        return true;
    }
    if (present_next_ns == 0) {
        present_next_ns = now;
    }
    if (now < present_next_ns) {
        return false;
    }

    if (now > present_next_ns) {
        uint64_t late = (uint64_t)(now - present_next_ns) / 1000u;
        *late_us = (uint32_t)MIN(late, UINT32_MAX);
    }

    /*
     * More than one whole interval late means the host missed a frame. With
     * skipping on, move the deadline to now and drop the backlog; otherwise
     * leave it in the past so the next iterations catch up immediately.
     */
    if (xgrid_present_frame_skip() &&
        now - present_next_ns >= present_interval_ns) {
        present_next_ns = now;
    }

    return true;
}

static void present_advance(int64_t now)
{
    if (present_interval_ns <= 0) {
        present_next_ns = 0;
        return;
    }

    present_next_ns += present_interval_ns;

    if (xgrid_present_frame_skip() && present_next_ns < now) {
        present_next_ns = now + present_interval_ns;
    }
}

static void present_skip(int64_t now)
{
    if (present_interval_ns <= 0) {
        present_next_ns = 0;
        return;
    }
    if (present_next_ns == 0) {
        present_next_ns = now;
    }
    present_next_ns += present_interval_ns;
    if (present_next_ns <= now) {
        present_next_ns = now + present_interval_ns;
    }
}

static bool xemu_wait_display_update(uint64_t generation, int timeout_ms)
{
    if (nv2a_current_machine() == NULL) {
        SDL_DelayPrecise((int64_t)timeout_ms * 1000000LL);
        return false;
    }
    return nv2a_wait_for_display_update(generation, timeout_ms);
}

/*
 * The core-owned sink. It dispatches by frame kind: GL frames go through the
 * GL filter/present pass, Vulkan frames through the Vulkan presenter. The
 * render loop does not change when a backend is added.
 */
static bool xemu_frame_sink_present(void *opaque,
                                    const XGridFrameSurface *frame, int width,
                                    int height, bool flip)
{
    (void)opaque;

    if (frame == NULL) {
        return false;
    }

    if (frame->kind == XGRID_FRAME_KIND_VULKAN_IMAGE) {
        return xemu_vk_present_frame(frame, width, height, flip,
                                     g_present_subframe_total,
                                     g_present_subframe_current);
    }

    if (frame->kind != XGRID_FRAME_KIND_GL_TEXTURE) {
        return false;
    }

    xemu_present_frame((GLuint)frame->handle, width, height, flip);
    return true;
}

static bool xemu_frame_sink_screenshot(void *opaque,
                                       const XGridFrameSurface *frame,
                                       bool flip)
{
    (void)opaque;

    if (frame == NULL) {
        return false;
    }

    if (frame->kind == XGRID_FRAME_KIND_VULKAN_IMAGE) {
        return xemu_vk_present_screenshot(frame, flip);
    }

    if (frame->kind != XGRID_FRAME_KIND_GL_TEXTURE) {
        return false;
    }

    xemu_present_save_screenshot((GLuint)frame->handle, flip);
    return true;
}

static uint8_t *xemu_frame_sink_read_rgb(void *opaque,
                                         const XGridFrameSurface *frame,
                                         bool flip, int *width, int *height)
{
    (void)opaque;

    if (frame == NULL) {
        return NULL;
    }

    if (frame->kind == XGRID_FRAME_KIND_VULKAN_IMAGE) {
        return xemu_vk_present_read_rgb(frame, flip, width, height);
    }

    if (frame->kind != XGRID_FRAME_KIND_GL_TEXTURE) {
        return NULL;
    }

    return xemu_present_read_rgb((GLuint)frame->handle, flip, width, height);
}

static bool xemu_frame_sink_capture(void *opaque,
                                    const XGridFrameSurface *frame, bool flip,
                                    XGridFrameCapture *capture, int *width,
                                    int *height)
{
    (void)opaque;

    if (frame == NULL || capture == NULL || width == NULL || height == NULL) {
        return false;
    }
    *width = 0;
    *height = 0;
    xgrid_frame_capture_init(capture);

    if (frame->kind == XGRID_FRAME_KIND_VULKAN_IMAGE) {
        return xemu_vk_present_capture(frame, flip, capture, width, height);
    }

    if (frame->kind != XGRID_FRAME_KIND_GL_TEXTURE) {
        return false;
    }

    return xemu_present_capture((GLuint)frame->handle, flip, capture, width,
                                height);
}

static void xemu_frame_sink_capture_poll(void *opaque)
{
    (void)opaque;
    xemu_present_capture_poll();
}

static const XGridFrameSink g_xemu_frame_sink = {
    .version = XGRID_FRAME_SINK_VERSION,
    .present = xemu_frame_sink_present,
    .save_screenshot = xemu_frame_sink_screenshot,
    .read_rgb = xemu_frame_sink_read_rgb,
    .capture = xemu_frame_sink_capture,
    .capture_poll = xemu_frame_sink_capture_poll,
};

static uint32_t xgrid_hash_rgb(uint32_t hash, const uint8_t *pixels,
                               size_t pixel_count)
{
    for (size_t i = 0; i < pixel_count * 3; i++) {
        hash = (hash ^ pixels[i]) * 16777619u;
    }
    return hash;
}

static uint32_t xgrid_hash_rgba(uint32_t hash, const uint8_t *pixels,
                                size_t pixel_count)
{
    for (size_t i = 0; i < pixel_count; i++) {
        hash = (hash ^ pixels[i * 4 + 0]) * 16777619u;
        hash = (hash ^ pixels[i * 4 + 1]) * 16777619u;
        hash = (hash ^ pixels[i * 4 + 2]) * 16777619u;
    }
    return hash;
}

/*
 * Hashes the core-owned picture for a TAS determinism check. The pixels are
 * read inside the core and only the 32-bit hash leaves it.
 */
static bool xgrid_hash_frame_surface(const XGridFrameSurface *surface,
                                     bool flip, uint32_t *hash, uint32_t *width,
                                     uint32_t *height)
{
    const uint32_t offset = 2166136261u;

    *hash = 0;
    *width = 0;
    *height = 0;
    if (surface == NULL) {
        return false;
    }

    if (surface->kind == XGRID_FRAME_KIND_MEMORY) {
        uint64_t pixel_bytes =
            (uint64_t)surface->width * surface->height * 4u;
        size_t converted_size = 0;
        uint8_t *rgba;

        if (surface->width == 0 || surface->height == 0 ||
            pixel_bytes > SIZE_MAX) {
            return false;
        }
        rgba = xemu_pixel_scratch((size_t)pixel_bytes);
        if (rgba == NULL ||
            !xgrid_frame_convert_rgba8_to(surface, rgba,
                                          (size_t)pixel_bytes,
                                          &converted_size) ||
            converted_size == 0) {
            return false;
        }
        *hash = xgrid_hash_rgba(offset, rgba, converted_size / 4);
        *width = surface->width;
        *height = surface->height;
        return true;
    }

    int read_width = 0;
    int read_height = 0;
    uint8_t *rgb = xgrid_frame_sink_read_rgb(surface, flip, &read_width,
                                              &read_height);
    if (rgb == NULL || read_width <= 0 || read_height <= 0) {
        g_free(rgb);
        return false;
    }
    *hash = xgrid_hash_rgb(offset, rgb, (size_t)read_width * read_height);
    *width = (uint32_t)read_width;
    *height = (uint32_t)read_height;
    g_free(rgb);
    return true;
}

static bool xemu_poll_present_sync(struct xemu_console *scon)
{
    if (g_present_sync == NULL) {
        return true;
    }
    if (scon->winctx == NULL) {
        glDeleteSync(g_present_sync);
        g_present_sync = NULL;
        nv2a_release_framebuffer_surface();
        return true;
    }

    SDL_GL_MakeCurrent(scon->real_window, scon->winctx);
    GLenum status =
        glClientWaitSync(g_present_sync, GL_SYNC_FLUSH_COMMANDS_BIT, 0);
    if (status == GL_ALREADY_SIGNALED ||
        status == GL_CONDITION_SATISFIED || status == GL_WAIT_FAILED) {
        glDeleteSync(g_present_sync);
        g_present_sync = NULL;
        nv2a_release_framebuffer_surface();
        return true;
    }
    return false;
}

static void xemu_mark_display_consumed(struct xemu_console *scon,
                                       uint64_t state_generation,
                                       uint64_t flip_generation,
                                       uint32_t vga_generation)
{
    scon->state_update_seen = state_generation;
    scon->guest_flip_seen = flip_generation;
    scon->vga_handled_generation = vga_generation;
}

/**
 * Renders the main interface. Usually called from the main thread,
 * but may sometimes be called from another thread.
 *
 * Returns true when the picture was presented. A concurrent render (the
 * resize/expose watch) reports false so the pacer still owns the deadline.
 * @p request_render allows a host-side renderer sync when no fresh mailbox
 * frame exists; false is used for VGA/2D updates so they never redraw an
 * unchanged 3D surface.
 */
static bool gl_render_frame(struct xemu_console *scon, bool request_render)
{
    static bool rendering;
    if (qatomic_xchg(&rendering, true) || qatomic_read(&qemu_exiting)) {
        return false;
    }

    if (!xemu_poll_present_sync(scon)) {
        /* The previous present is still sampling the texture. */
        qatomic_set(&rendering, false);
        return false;
    }

    uint64_t state_generation = nv2a_get_state_update_generation();
    uint64_t flip_generation = nv2a_get_guest_flip_generation();
    uint32_t vga_generation = qatomic_read(&scon->vga_surface_generation);

    bool flip_required = false;

    /* XXX: Note that this bypasses the usual VGA path in order to quickly
     * get the surface. This is simple and fast, at the cost of accuracy.
     * Ideally, this should go through the VGA code and opportunistically pull
     * the surface like this, but handle the VGA logic as well. For now, just
     * use this fast path to handle the common case.
     *
     * In the event the surface is not found in the surface cache, e.g. when
     * the guest code isn't using HW accelerated rendering, but just blitting
     * to the framebuffer, fall back to the VGA path.
     */
    XGridFrameSurface frame_surface;
    bool have_surface =
        nv2a_get_framebuffer_surface(&frame_surface, request_render);
    bool vulkan_frame =
        have_surface && frame_surface.kind == XGRID_FRAME_KIND_VULKAN_IMAGE;
    GLuint tex = (have_surface && !vulkan_frame) ? (GLuint)frame_surface.handle
                                                 : 0;

    /*
     * A Vulkan launch can still hit the VGA/2D path before the guest uses a
     * 3D surface. Upload that frame through the Vulkan backend instead of
     * falling back to a GL texture and the GL presenter.
     */
    if (!vulkan_frame && !have_surface && scon->surface != NULL &&
        g_config.display.renderer == CONFIG_DISPLAY_RENDERER_VULKAN) {
        XGridFrameSurface source;
        xgrid_frame_surface_init(&source);
        source.kind = XGRID_FRAME_KIND_MEMORY;
        source.format =
            xgrid_frame_format_from_pixman(surface_format(scon->surface));
        source.width = surface_width(scon->surface);
        source.height = surface_height(scon->surface);
        source.stride = surface_stride(scon->surface);
        source.size = (size_t)source.stride * source.height;
        source.memory = surface_data(scon->surface);
        bool source_changed =
            vga_generation != scon->vga_presented_generation;
        if (source.format != XGRID_FRAME_FORMAT_UNKNOWN &&
            nv2a_present_vga_frame(&source, source_changed,
                                   &frame_surface)) {
            vulkan_frame = true;
            flip_required = true;
            scon->vga_presented_generation = vga_generation;
        }
    }

    if (!vulkan_frame && scon->winctx == NULL) {
        /* A Vulkan launch must never enter the GL path without a context. */
        nv2a_release_framebuffer_surface();
        xemu_mark_display_consumed(scon, state_generation, flip_generation,
                                   vga_generation);
        qatomic_set(&rendering, false);
        return false;
    }

    if (!vulkan_frame) {
        SDL_GL_MakeCurrent(scon->real_window, scon->winctx);
        ASSERT_NO_GL_ERROR();

        /*
         * The renderer publishes a fence after its display draw. Order the
         * window context's sampling, screenshot/readback and capture commands
         * after that draw without blocking the CPU here. The renderer keeps
         * fence ownership until the mailbox is released.
         */
        if (frame_surface.fence != 0) {
            glWaitSync((GLsync)(uintptr_t)frame_surface.fence, 0,
                       GL_TIMEOUT_IGNORED);
        }

        if (tex == 0) {
            xemu_main_loop_lock();
            if (scon->surface != NULL &&
                xb_surface_gl_prepare_texture(scon, scon->surface,
                                              vga_generation)) {
                tex = scon->vga_texture;
            }
            xemu_main_loop_unlock();
            if (tex == 0) {
                nv2a_release_framebuffer_surface();
                xemu_mark_display_consumed(scon, state_generation,
                                           flip_generation, vga_generation);
                qatomic_set(&rendering, false);
                return false;
            }
            flip_required = true;
        }

        if (frame_surface.kind == XGRID_FRAME_KIND_NONE) {
            /* The VGA fallback is a plain GL texture as well. */
            frame_surface.kind = XGRID_FRAME_KIND_GL_TEXTURE;
            frame_surface.handle = (intptr_t)tex;
        }

        /*
         * A clear only covers the scissor rectangle and only writes enabled
         * color channels. The HUD and guest paths leave both in arbitrary
         * states, and a native presentation target that is only partly
         * cleared shows whatever the driver left in it. Reset the full-target
         * state before the clear so every presented frame starts from a known
         * opaque black surface.
         */
        glDisable(GL_SCISSOR_TEST);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);

#ifdef _WIN32
        if (win32_dxgi_present_is_active()) {
            win32_dxgi_present_begin_frame();
        }
#endif

        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }

    /* FIXME: Finer locking. Event handlers in segments of the code expect
     * to be running on the main thread with the BQL. For now, acquire the
     * lock and perform rendering, but release before swap to avoid
     * possible lengthy blocking (for vsync).
     */
    xemu_main_loop_lock();
    int present_w = 0, present_h = 0;
    SDL_GetWindowSizeInPixels(m_window, &present_w, &present_h);
    bool take_screenshot = qatomic_xchg(&screenshot_pending, 0) != 0;
    if (vulkan_frame) {
        /*
         * Keep the BQL off the Vulkan present. The guest keeps running while
         * the sink waits for the GPU; the frame mailbox holds the display
         * image, so the renderer cannot overwrite it meanwhile.
         */
        xemu_main_loop_unlock();
        if (present_w > 0 && present_h > 0) {
            (void)xgrid_frame_sink_present(&frame_surface, present_w, present_h,
                                           flip_required);
        }
        if (take_screenshot) {
            (void)xgrid_frame_sink_screenshot(&frame_surface, flip_required);
        }
    } else {
        if (present_w > 0 && present_h > 0) {
            (void)xgrid_frame_sink_present(&frame_surface, present_w, present_h,
                                           flip_required);
        }
        if (take_screenshot) {
            (void)xgrid_frame_sink_screenshot(&frame_surface, flip_required);
        }
        xemu_main_loop_unlock();
    }

    uint64_t frame_hash_generation = 0;
    if (xgrid_display_frame_hash_pending(&frame_hash_generation)) {
        uint32_t frame_hash = 0;
        uint32_t frame_hash_width = 0;
        uint32_t frame_hash_height = 0;
        bool hashed = xgrid_hash_frame_surface(
            &frame_surface, flip_required, &frame_hash, &frame_hash_width,
            &frame_hash_height);
        xgrid_display_report_frame_hash(
            hashed ? frame_hash : 0,
            qatomic_read(&g_nv2a_stats.frame_count),
            hashed ? frame_hash_width : 0, hashed ? frame_hash_height : 0,
            frame_hash_generation);
    }

    /*
     * Recording samples the same core-owned picture as a screenshot. The BQL is
     * already released and the GL context is current. The sink submits an
     * asynchronous GPU readback into its capture ring; the encode worker waits
     * for the slot and encodes it, so the render thread neither allocates nor
     * waits for the sampled frame.
     */
    if (!vulkan_frame) {
        xgrid_frame_sink_capture_poll();
    }
    bool capture_noted = false;
    if (xgrid_record_wants_frame()) {
        int64_t capture_start = g_get_monotonic_time();
        XGridFrameCapture capture;
        int record_width = 0;
        int record_height = 0;

        if (xgrid_frame_sink_capture(&frame_surface, flip_required, &capture,
                                     &record_width, &record_height)) {
            int64_t readback_done = g_get_monotonic_time();
            (void)xgrid_record_add_capture(&capture, record_width,
                                           record_height, 0);
            int64_t encode_done = g_get_monotonic_time();
            xgrid_present_note_capture((uint32_t)(encode_done - capture_start),
                                       (uint32_t)(readback_done -
                                                  capture_start),
                                       (uint32_t)(encode_done - readback_done));
        } else {
            int64_t capture_done;
            xgrid_record_skip_frame();
            capture_done = g_get_monotonic_time();
            xgrid_present_note_capture((uint32_t)(capture_done - capture_start),
                                       (uint32_t)(capture_done - capture_start),
                                       0);
        }
        capture_noted = true;
    }

    if (xgrid_display_enabled()) {
        if (xgrid_display_counters_only()) {
            /*
             * A benchmark reads only the frame counter. Publish the header
             * without a GPU readback or a pixel copy; the core still renders
             * into its hidden window, so the guest sees the same picture.
             */
            if (present_w > 0 && present_h > 0) {
                xgrid_display_publish_counters((uint32_t)present_w,
                                               (uint32_t)present_h,
                                               (uint32_t)present_w * 4);
            }
        } else if (vulkan_frame) {
            int64_t capture_start = g_get_monotonic_time();
            uint32_t sink_w = frame_surface.width;
            uint32_t sink_h = frame_surface.height;
            uint64_t pixel_bytes =
                (uint64_t)sink_w * sink_h * 4u;
            uint8_t *sink_pixels =
                pixel_bytes > 0 && pixel_bytes <= SIZE_MAX
                    ? xemu_pixel_scratch((size_t)pixel_bytes)
                    : NULL;
            if (sink_pixels != NULL &&
                xemu_vk_present_read_pixels_into(&frame_surface, flip_required,
                                                 sink_pixels,
                                                 (size_t)pixel_bytes, &sink_w,
                                                 &sink_h)) {
                xgrid_display_publish_rgba(sink_pixels, sink_w, sink_h,
                                           sink_w * 4);
            }
            if (!capture_noted) {
                int64_t capture_done = g_get_monotonic_time();
                xgrid_present_note_capture((uint32_t)(capture_done -
                                                       capture_start),
                                           (uint32_t)(capture_done -
                                                      capture_start),
                                           0);
            }
        } else {
            int64_t capture_start = g_get_monotonic_time();
            int sink_w = 0, sink_h = 0;
            SDL_GetWindowSizeInPixels(m_window, &sink_w, &sink_h);
            if (sink_w > 0 && sink_h > 0) {
                uint64_t pixel_bytes =
                    (uint64_t)sink_w * (uint64_t)sink_h * 4u;
                uint8_t *sink_pixels =
                    pixel_bytes <= SIZE_MAX
                        ? xemu_pixel_scratch((size_t)pixel_bytes)
                        : NULL;
                if (sink_pixels != NULL) {
                    glPixelStorei(GL_PACK_ALIGNMENT, 4);
                    glReadPixels(0, 0, sink_w, sink_h, GL_BGRA,
                                 GL_UNSIGNED_BYTE, sink_pixels);
                    xgrid_display_publish(sink_pixels, (uint32_t)sink_w,
                                          (uint32_t)sink_h,
                                          (uint32_t)sink_w * 4);
                }
            }
            if (!capture_noted) {
                int64_t capture_done = g_get_monotonic_time();
                xgrid_present_note_capture((uint32_t)(capture_done -
                                                       capture_start),
                                           (uint32_t)(capture_done -
                                                      capture_start),
                                           0);
            }
        }
    }

    /*
     * Keep the frame mailbox held through the headless readback. For GL,
     * release it on the frame after the present draw's fence signals instead
     * of draining the whole context with glFinish().
     */
    bool defer_release = false;
    if (!vulkan_frame && scon->winctx != NULL) {
        SDL_GL_MakeCurrent(scon->real_window, scon->winctx);
        g_present_sync = glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
        if (g_present_sync != NULL) {
            glFlush();
            defer_release = true;
        }
    }
    if (!defer_release) {
        nv2a_release_framebuffer_surface();
    }

    if (!vulkan_frame) {
#ifdef _WIN32
        if (win32_dxgi_present_is_active()) {
            win32_dxgi_present_end_frame(g_config.display.window.vsync);
        } else {
            static bool warned = false;
            if (!warned && !xemu_vk_present_requested()) {
                fprintf(stderr,
                        "win32_dxgi present failed or unavailable, falling back "
                        "to SDL_GL_SwapWindow\n");
                warned = true;
            }
            SDL_GL_SwapWindow(scon->real_window);
        }
#else
        SDL_GL_SwapWindow(scon->real_window);
#endif
    }
    if (!vulkan_frame) {
        ASSERT_NO_GL_ERROR();
    }

    xgrid_internal_stats_tick();
    xemu_mark_display_consumed(scon, state_generation, flip_generation,
                               vga_generation);
    qatomic_set(&rendering, false);

#if DEBUG_XEMU_C
    report_stats();
#endif
    return true;
}

static bool event_watch_callback(void *userdata, SDL_Event *event)
{
    struct xemu_console *scon = (struct xemu_console *)userdata;

    if (event->type == SDL_EVENT_WINDOW_RESIZED) {
#ifdef _WIN32
        if (win32_dxgi_present_is_active()) {
            int width;
            int height;
            if (!SDL_GetWindowSizeInPixels(scon->real_window, &width,
                                           &height)) {
                fprintf(stderr, "SDL_GetWindowSizeInPixels failed "
                                "responding to resize event.\n");
            } else {
                win32_dxgi_present_resize(width, height);
            }
        }
#endif
        gl_render_frame(scon, true);
    } else if (event->type == SDL_EVENT_WINDOW_EXPOSED) {
        gl_render_frame(scon, true);
    }

    return true; // Ignored
}

static void poll_events(struct xemu_console *scon)
{
    SDL_Event ev1, *ev = &ev1;
    bool allow_close = true;

    while (SDL_PollEvent(ev)) {
        xemu_main_loop_lock();

        xemu_input_process_sdl_events(ev);

        switch (ev->type) {
        case SDL_EVENT_KEY_DOWN:
            handle_keydown(ev);
            break;
        case SDL_EVENT_KEY_UP:
            handle_keyup(ev);
            break;
        case SDL_EVENT_QUIT:
            if (scon->opts->has_window_close && !scon->opts->window_close) {
                allow_close = false;
            }
            if (allow_close) {
                shutdown_action = SHUTDOWN_ACTION_POWEROFF;
                qemu_system_shutdown_request(SHUTDOWN_CAUSE_HOST_UI);
            }
            break;
        case SDL_EVENT_MOUSE_MOTION:
            if (!xgrid_mouse_motion_event(ev)) {
                handle_mousemotion(ev);
            }
            break;
        case SDL_EVENT_MOUSE_BUTTON_DOWN:
        case SDL_EVENT_MOUSE_BUTTON_UP:
            if (!xgrid_mouse_button_event(ev, ev->type == SDL_EVENT_MOUSE_BUTTON_DOWN)) {
                handle_mousebutton(ev);
            }
            break;
        case SDL_EVENT_MOUSE_WHEEL:
            handle_mousewheel(ev);
            break;
        case SDL_EVENT_DISPLAY_CURRENT_MODE_CHANGED:
            update_window_refresh_hz();
            break;
        case SDL_EVENT_WINDOW_FIRST ... SDL_EVENT_WINDOW_LAST:
            handle_windowevent(ev);
            break;
        default:
            break;
        }

        xemu_main_loop_unlock();
    }

    if (xgrid_mouse_held && !xgrid_input_mouse_capture_requested()) {
        xgrid_mouse_capture_release();
    }

    xemu_main_loop_lock();
    xemu_input_update_controllers();
    xemu_main_loop_unlock();
}

static bool xemu_vk_window_requested(void)
{
    /*
     * The core opens its own top-level window. A Vulkan launch must not create
     * a GL context at all.
     */
    return g_config.display.renderer == CONFIG_DISPLAY_RENDERER_VULKAN;
}

static const char *display_renderer_name(void)
{
    switch (g_config.display.renderer) {
    case CONFIG_DISPLAY_RENDERER_OPENGL:
        return "OPENGL";
    case CONFIG_DISPLAY_RENDERER_VULKAN:
        return "VULKAN";
    case CONFIG_DISPLAY_RENDERER_NULL:
        return "NULL";
    default:
        return "UNKNOWN";
    }
}

static bool display_very_early_init(DisplayOptions *o)
{
    nv2a_context_select_renderer();

#ifdef __linux__
    /* SDL3 falls back to XWayland on compositors without fifo-v1 [1],
     * breaking HiDPI. Swap may block when occluded, but the BQL is released
     * before swap so emulation is unaffected.
     *
     * [1] https://github.com/libsdl-org/SDL/pull/9383
     */
    SDL_SetHint(SDL_HINT_VIDEO_DRIVER, "wayland,x11");
#endif

    if (!SDL_Init(SDL_INIT_VIDEO)) {
        fprintf(stderr, "Failed to initialize SDL video subsystem: %s\n",
                SDL_GetError());
        return false;
    }

#ifdef _WIN32
    xgrid_speed_message_register();
#endif

#ifdef SDL_HINT_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR /* only available since SDL 2.0.8 */
    SDL_SetHint(SDL_HINT_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR, "0");
#endif
    SDL_SetHint(SDL_HINT_VIDEO_MINIMIZE_ON_FOCUS_LOSS, "0");

    const bool vulkan_window = xemu_vk_window_requested();

    // Initialize rendering context
    if (!vulkan_window) {
        SDL_GL_SetAttribute(SDL_GL_RED_SIZE, 8);
        SDL_GL_SetAttribute(SDL_GL_GREEN_SIZE, 8);
        SDL_GL_SetAttribute(SDL_GL_BLUE_SIZE, 8);
        SDL_GL_SetAttribute(SDL_GL_ALPHA_SIZE, 8);
        SDL_GL_SetAttribute(SDL_GL_DEPTH_SIZE, 24);
        SDL_GL_SetAttribute(SDL_GL_STENCIL_SIZE, 8);
        SDL_GL_SetAttribute(SDL_GL_CONTEXT_MAJOR_VERSION, 4);
        SDL_GL_SetAttribute(SDL_GL_CONTEXT_MINOR_VERSION, 0);
        SDL_GL_SetAttribute(
            SDL_GL_CONTEXT_PROFILE_MASK,
            SDL_GL_CONTEXT_PROFILE_CORE);
        SDL_GL_SetAttribute(SDL_GL_DOUBLEBUFFER, 1);
    }

    char *title = g_strdup("Console");

    // Decide window size
    int min_window_width = 640;
    int min_window_height = 480;
    int window_width = min_window_width;
    int window_height = min_window_height;

    const int res_table[][2] = {
        {640,  480},
        {720,  480},
        {1280, 720},
        {1280, 800},
        {1280, 960},
        {1920, 1080},
        {2560, 1440},
        {2560, 1600},
        {2560, 1920},
        {3840, 2160}
    };

    if (g_config.display.window.startup_size == CONFIG_DISPLAY_WINDOW_STARTUP_SIZE_LAST_USED) {
        window_width  = g_config.display.window.last_width;
        window_height = g_config.display.window.last_height;
    } else {
        window_width  = res_table[g_config.display.window.startup_size-1][0];
        window_height = res_table[g_config.display.window.startup_size-1][1];
    }

    if (window_width < min_window_width) {
        window_width = min_window_width;
    }
    if (window_height < min_window_height) {
        window_height = min_window_height;
    }

    SDL_WindowFlags window_flags = (SDL_WindowFlags)(
        (vulkan_window ? SDL_WINDOW_VULKAN : SDL_WINDOW_OPENGL) |
        SDL_WINDOW_RESIZABLE | SDL_WINDOW_HIGH_PIXEL_DENSITY);

    /* A headless display-sink run keeps its window hidden; the product path
     * opens a normal top-level game window the shell can focus. */
    bool xgrid_hidden = xgrid_display_enabled();
    if (xgrid_hidden) {
        window_flags |= SDL_WINDOW_HIDDEN;
    }

    // Create main window
    m_window = SDL_CreateWindow(
        title, window_width, window_height,
        window_flags);
    if (m_window == NULL) {
        fprintf(stderr, "Failed to create main window: %s\n", SDL_GetError());
        SDL_Quit();
        return false;
    }
    g_free(title);
    /* The shell locates the separate console window by this exact title. */
    SDL_SetWindowTitle(m_window, "Console");
    SDL_SetWindowMinimumSize(m_window, min_window_width, min_window_height);
    update_window_refresh_hz();
    if (xgrid_display_enabled()) {
        /* The shell presents the picture; keep the context but hide the window. */
        SDL_HideWindow(m_window);
    }

    const SDL_DisplayMode *disp_mode = SDL_GetCurrentDisplayMode(SDL_GetDisplayForWindow(m_window));
    if (disp_mode && (disp_mode->w < window_width || disp_mode->h < window_height)) {
        SDL_SetWindowSize(m_window, min_window_width, min_window_height);
        SDL_SetWindowPosition(m_window, SDL_WINDOWPOS_CENTERED, SDL_WINDOWPOS_CENTERED);
    }

    if (!vulkan_window) {
        m_context = SDL_GL_CreateContext(m_window);

        if (m_context != NULL && epoxy_gl_version() < 40) {
            SDL_GL_MakeCurrent(NULL, NULL);
            SDL_GL_DestroyContext(m_context);
            m_context = NULL;
        }

        if (m_context == NULL) {
            SDL_ShowSimpleMessageBox(SDL_MESSAGEBOX_ERROR,
                "Unable to create OpenGL context",
                "Unable to create OpenGL context. This usually means the\r\n"
                "graphics device on this system does not support OpenGL 4.0.\r\n"
                "\r\n"
                "xemu cannot continue and will now exit.",
                m_window);
            SDL_DestroyWindow(m_window);
            SDL_Quit();
            return false;
        }
    }

    int width, height, channels = 0;
    stbi_set_flip_vertically_on_load(0);
    unsigned char *icon_data = stbi_load_from_memory(xgrid_icon_data, xgrid_icon_size, &width, &height, &channels, 4);
    if (icon_data) {
        SDL_Surface *icon = SDL_CreateSurfaceFrom(width, height, SDL_PIXELFORMAT_RGBA32, icon_data, width*4);
        if (icon) {
            SDL_SetWindowIcon(m_window, icon);
        }
        // Note: Retaining the memory allocated by stbi_load. It's used in place
        // by the SDL surface.
    }

    fprintf(stderr, "CPU: %s\n", xemu_get_cpu_info());
    fprintf(stderr, "OS_Version: %s\n", xemu_get_os_info());
    if (m_context != NULL) {
        fprintf(stderr, "GL_VENDOR: %s\n", glGetString(GL_VENDOR));
        fprintf(stderr, "GL_RENDERER: %s\n", glGetString(GL_RENDERER));
        fprintf(stderr, "GL_VERSION: %s\n", glGetString(GL_VERSION));
        fprintf(stderr, "GL_SHADING_LANGUAGE_VERSION: %s\n",
                glGetString(GL_SHADING_LANGUAGE_VERSION));
        xgrid_diagnostics_set_graphics(
            "opengl", (const char *)glGetString(GL_VENDOR),
            (const char *)glGetString(GL_RENDERER),
            (const char *)glGetString(GL_VERSION));
    }

    // Initialize the selected backend's early context now. The name is known
    // before init so a renderer that fails still appears in diagnostics.
    xgrid_diagnostics_set_renderer(display_renderer_name());
    nv2a_context_init();
    if (m_context != NULL) {
        SDL_GL_MakeCurrent(NULL, NULL);
    }
    return true;
}

static void display_early_init(DisplayOptions *o)
{
    assert(o->type == DISPLAY_TYPE_XEMU);
    const bool vulkan_renderer =
        g_config.display.renderer == CONFIG_DISPLAY_RENDERER_VULKAN;
    display_opengl = !vulkan_renderer;

    if (m_context != NULL) {
        SDL_GL_MakeCurrent(m_window, m_context);
        SDL_GL_SetSwapInterval(g_config.display.window.vsync ? 1 : 0);
    }
#ifdef _WIN32
    if (!vulkan_renderer) {
        win32_dxgi_present_init(xemu_get_host_window());
    }
#endif
    if (!vulkan_renderer) {
        xemu_present_init();
    }
    xgrid_frame_sink_register(&g_xemu_frame_sink);
}

static const DisplayChangeListenerOps dcl_gl_ops = {
    .dpy_name                = "xemu-gl",
    .dpy_gfx_switch          = gl_switch,
    .dpy_gfx_update          = gl_gfx_update,
    .dpy_gfx_check_format    = xb_console_gl_check_format,
    .dpy_mouse_set           = mouse_warp,
    .dpy_cursor_define       = mouse_define,
};

static void display_init(DisplayState *ds, DisplayOptions *o)
{
    uint8_t data = 0;
    int i;

    assert(o->type == DISPLAY_TYPE_XEMU);
    if (m_context != NULL) {
        SDL_GL_MakeCurrent(m_window, m_context);
    }

    gui_fullscreen = o->has_full_screen && o->full_screen;
    gui_fullscreen |= g_config.display.window.fullscreen_on_startup;

    num_outputs = 1;
    scon_list = g_new0(struct xemu_console, num_outputs);
    for (i = 0; i < num_outputs; i++) {
        QemuConsole *con = qemu_console_lookup_by_index(i);
        assert(con != NULL);
        if (!qemu_console_is_graphic(con) &&
            qemu_console_get_index(con) != 0) {
            scon_list[i].hidden = true;
        }
        scon_list[i].idx = i;
        scon_list[i].opts = o;
        scon_list[i].dcl.ops = &dcl_gl_ops;
        scon_list[i].dcl.con = con;
        scon_list[i].kbd = qkbd_state_init(con);
        scon_list[i].vga_surface_generation = 1;
        scon_list[i].vga_presented_generation = 0;
        register_displaychangelistener(&scon_list[i].dcl);

#if defined(SDL_VIDEO_DRIVER_WINDOWS)
        HWND hwnd = (HWND)SDL_GetPointerProperty(SDL_GetWindowProperties(scon_list[i].real_window), SDL_PROP_WINDOW_WIN32_HWND_POINTER, NULL);
        if (hwnd) {
            qemu_console_set_window_id(con, (uintptr_t)hwnd);
        }
#elif defined(SDL_VIDEO_DRIVER_X11)
        Window xwindow = (Window)SDL_GetNumberProperty(SDL_GetWindowProperties(scon_list[i].real_window), SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0);
        if (xwindow) {
            qemu_console_set_window_id(con, xwindow);
        }
#endif
    }

    scon_list[0].real_window = m_window;
    scon_list[0].winctx = m_context;

    mouse_mode_notifier.notify = mouse_mode_change;
    qemu_add_mouse_mode_change_notifier(&mouse_mode_notifier);

    sdl_cursor_hidden = SDL_CreateCursor(&data, &data, 8, 1, 0, 0);
    sdl_cursor_normal = SDL_GetCursor();

    // SDL_PollEvent may block during main window resize or drag operations.
    // Register event watch to handle rendering during these operations.
    SDL_AddEventWatch(event_watch_callback, &scon_list[0]);

    if (use_vblank_timer_thread) {
        qemu_thread_create(&vblank_thread, "vblank-timer", vblank_timer_thread,
                           &scon_list[0], QEMU_THREAD_JOINABLE);
    } else {
        vblank_timer = timer_new_ns(QEMU_CLOCK_REALTIME, vblank_timer_callback, &scon_list[0]);
        timer_mod_ns(vblank_timer,
                     qemu_clock_get_ns(QEMU_CLOCK_REALTIME) +
                         vblank_interval_current_ns());
    }

    /* Tell main thread to go ahead and create the app and enter the run loop */
    if (m_context != NULL) {
        SDL_GL_MakeCurrent(NULL, NULL);
    }
    qemu_sem_post(&display_init_sem);
}

static void display_finalize(void)
{
    if (use_vblank_timer_thread) {
        qemu_thread_join(&vblank_thread);
    }

    SDL_RemoveEventWatch(event_watch_callback, &scon_list[0]);
    xemu_vk_present_cleanup();
    g_free(g_pixel_scratch);
    g_pixel_scratch = NULL;
    g_pixel_scratch_size = 0;
#ifdef _WIN32
    win32_dxgi_present_cleanup();
#endif
    if (m_context != NULL) {
        if (g_present_sync != NULL) {
            SDL_GL_MakeCurrent(m_window, m_context);
            glClientWaitSync(g_present_sync, GL_SYNC_FLUSH_COMMANDS_BIT,
                             1000000000);
            glDeleteSync(g_present_sync);
            g_present_sync = NULL;
        }
        nv2a_release_framebuffer_surface();
        if (scon_list != NULL && scon_list[0].vga_texture != 0) {
            glDeleteTextures(1, &scon_list[0].vga_texture);
            scon_list[0].vga_texture = 0;
        }
        xemu_present_cleanup();
        SDL_GL_MakeCurrent(NULL, NULL);
        SDL_GL_DestroyContext(m_context);
        m_context = NULL;
    }
#if defined(__APPLE__)
    if (m_metal_view != NULL) {
        SDL_Metal_DestroyView(m_metal_view);
        m_metal_view = NULL;
    }
#endif
    SDL_DestroyWindow(m_window);
    SDL_Quit();
}

static QemuDisplay qemu_display_xemu = {
    .type       = DISPLAY_TYPE_XEMU,
    .early_init = display_early_init,
    .init       = display_init,
};

static void register_xemu_display(void)
{
    qemu_display_register(&qemu_display_xemu);
}

type_init(register_xemu_display);

int gArgc;
char **gArgv;

static void *qemu_main(void *opaque)
{
    qemu_init(gArgc, gArgv);
    if (!xemu_chihiro_mode()) {
        xgrid_mods_runtime_refresh(g_config.sys.files.dvd_path);
    }
    exit_status = qemu_main_loop();
    qatomic_set(&qemu_exiting, true);
    bql_unlock();
    qemu_mutex_unlock_main_loop();

    qemu_sem_wait(&display_shutdown_sem);
    bql_lock();
    qemu_cleanup(exit_status);
    bql_unlock();

    return NULL;
}

#ifdef _WIN32
static const wchar_t *get_executable_name(void)
{
    static wchar_t exe_name[MAX_PATH] = { 0 };
    static bool initialized = false;

    if (!initialized) {
        wchar_t full_path[MAX_PATH];
        DWORD length = GetModuleFileNameW(NULL, full_path, MAX_PATH);
        if (length == 0 || length == MAX_PATH) {
            return NULL;
        }

        wchar_t *last_slash = wcsrchr(full_path, L'\\');
        if (last_slash) {
            wcsncpy_s(exe_name, MAX_PATH, last_slash + 1, _TRUNCATE);
        } else {
            wcsncpy_s(exe_name, MAX_PATH, full_path, _TRUNCATE);
        }

        initialized = true;
    }

    return exe_name;
}

static void setup_nvidia_profile(void)
{
    const wchar_t *exe_name = get_executable_name();
    if (exe_name == NULL) {
        fprintf(stderr, "Failed to get current executable name\n");
        return;
    }

    if (nvapi_init()) {
        nvapi_setup_profile((NvApiProfileOpts){
            .profile_name = L"XGridCore",
            .executable_name = exe_name,
            .threaded_optimization = false,
            .present_method = OGL_CPL_PREFER_DXPRESENT_PREFER_DISABLED,
        });
        nvapi_finalize();
    }
}
#endif

static void init_sdl_app_metadata(void)
{
    SDL_SetAppMetadataProperty(SDL_PROP_APP_METADATA_NAME_STRING, "XGridCore");
    SDL_SetAppMetadataProperty(SDL_PROP_APP_METADATA_VERSION_STRING,
                               xemu_version);
    SDL_SetAppMetadataProperty(SDL_PROP_APP_METADATA_IDENTIFIER_STRING,
                               "app.xgrid.xgridcore");
    SDL_SetAppMetadataProperty(SDL_PROP_APP_METADATA_URL_STRING,
                               "https://github.com/purelogiccode/XGrid");
}

int main(int argc, char **argv)
{
    setlocale(LC_NUMERIC, "C");

#ifdef _WIN32
    if (AttachConsole(ATTACH_PARENT_PROCESS)) {
        // Launched with a console. If stdout and stderr are not associated with
        // an output stream, redirect to parent console.
        if (_fileno(stdout) == -2) {
            freopen("CONOUT$", "w+", stdout);
        }
        if (_fileno(stderr) == -2) {
            freopen("CONOUT$", "w+", stderr);
        }
    } else {
        // Launched without a console. Redirect stdout and stderr to a log file.
        HANDLE logfile = CreateFileA("xgrid.log",
            GENERIC_WRITE, FILE_SHARE_WRITE|FILE_SHARE_READ,
            NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
        if (logfile != INVALID_HANDLE_VALUE) {
            freopen("xgrid.log", "a", stdout);
            freopen("xgrid.log", "a", stderr);
        }
    }

    _set_error_mode(_OUT_TO_STDERR);
#endif

    return xemu_run(argc, argv);
}

static int xgrid_settings_clamp(int value, int minimum, int maximum)
{
    return value < minimum ? minimum : value > maximum ? maximum : value;
}

/*
 * TOML is the persisted layer. Only keys the file actually stores are fed;
 * everything else falls through to the built-in default.
 */
static void xgrid_settings_load_toml(void)
{
    const struct display *display = &g_config.display;

    xgrid_setting_set(XGRID_SETTING_PRESENT_FILTER,
                      display->filtering == CONFIG_DISPLAY_FILTERING_LINEAR
                          ? XGRID_FILTER_BILINEAR
                          : XGRID_FILTER_NEAREST,
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_BRIGHTNESS,
                      xgrid_settings_clamp(display->color.brightness,
                                           XGRID_COLOR_MIN, XGRID_COLOR_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_CONTRAST,
                      xgrid_settings_clamp(display->color.contrast,
                                           XGRID_COLOR_MIN, XGRID_COLOR_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_SATURATION,
                      xgrid_settings_clamp(display->color.saturation,
                                           XGRID_COLOR_MIN, XGRID_COLOR_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_GAMMA,
                      xgrid_settings_clamp(display->color.gamma,
                                           XGRID_GAMMA_MIN, XGRID_GAMMA_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_INTEGER_SCALE,
                      display->geometry.integer_scale ? 1 : 0,
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_OVERSCAN,
                      xgrid_settings_clamp(display->geometry.overscan,
                                           XGRID_OVERSCAN_MIN,
                                           XGRID_OVERSCAN_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_LEFT,
                      xgrid_settings_clamp(display->geometry.cropl, 0,
                                           XGRID_CROP_HORIZONTAL_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_RIGHT,
                      xgrid_settings_clamp(display->geometry.cropr, 0,
                                           XGRID_CROP_HORIZONTAL_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_TOP,
                      xgrid_settings_clamp(display->geometry.cropt, 0,
                                           XGRID_CROP_VERTICAL_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_CROP_BOTTOM,
                      xgrid_settings_clamp(display->geometry.cropb, 0,
                                           XGRID_CROP_VERTICAL_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_FXAA,
                      display->quality.fxaa ? 1 : 0, XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_DOWNSAMPLE,
                      xgrid_settings_clamp(display->quality.downsample, 0,
                                           XGRID_DOWNSAMPLE_MAX),
                      XGRID_SETTING_TOML);
    xgrid_setting_set(XGRID_SETTING_PRESENT_ANISOTROPY,
                      xgrid_settings_clamp(display->quality.aniso, 0,
                                           XGRID_ANISOTROPY_MAX),
                      XGRID_SETTING_TOML);
    if (display->quality.shader_preset != NULL &&
        display->quality.shader_preset[0] != '\0' &&
        !xgrid_setting_set_string(XGRID_STRING_SETTING_PRESENT_PRESET,
                                  display->quality.shader_preset,
                                  XGRID_SETTING_TOML)) {
        fprintf(stderr, "xgrid: ignoring display.quality.shader_preset: "
                        "value is too long\n");
    }
    if (display->quality.shader_preset_params != NULL &&
        display->quality.shader_preset_params[0] != '\0' &&
        !xgrid_setting_set_string(XGRID_STRING_SETTING_PRESET_PARAMS,
                                  display->quality.shader_preset_params,
                                  XGRID_SETTING_TOML)) {
        fprintf(stderr, "xgrid: ignoring display.quality.shader_preset_params: "
                        "value is too long\n");
    }
}

/*
 * `-xgrid-config key=value` is the launch-argument layer, one generic option
 * for every runtime setting. The pair is removed from argv before QEMU parses
 * the command line, like -config_path.
 */
static void xgrid_settings_parse_arguments(int argc, char **argv)
{
    for (int i = 1; i < argc; i++) {
        XGridSettingKey key;
        XGridStringSettingKey string_key;
        int value;

        if (argv[i] == NULL || strcmp(argv[i], "-xgrid-config") != 0) {
            continue;
        }

        if (i + 1 < argc && argv[i + 1] != NULL) {
            const char *argument = argv[i + 1];
            const char *text_value = NULL;
            bool accepted =
                (xgrid_setting_parse(argument, &key, &value) &&
                 xgrid_setting_set(key, value, XGRID_SETTING_LAUNCH)) ||
                (xgrid_setting_parse_string(argument, &string_key,
                                            &text_value) &&
                 xgrid_setting_set_string(string_key, text_value,
                                          XGRID_SETTING_LAUNCH));

            if (!accepted) {
                char message[XGRID_EVENT_MESSAGE_MAX];

                fprintf(stderr, "xgrid: ignoring settings argument '%s'\n",
                        argument);
                g_snprintf(message, sizeof(message),
                           "ignoring settings argument '%s'", argument);
                xgrid_event_emit(XGRID_EVENT_LOG, XGRID_EVENT_WARNING,
                                 "config", 0, message);
            }
            argv[i + 1] = NULL;
        }
        argv[i] = NULL;
    }
}

/*
 * Runs one machine to completion. `main` calls it for the standalone binary.
 * QEMU's global state is single-use, so a process may call this exactly once.
 */
typedef struct XemuRunState {
    int argc;
    char **argv;
    bool display_initialized;
    bool thread_created;
    bool standalone_live;
    bool control_started;
    bool stop_sent;
    int exit_status;
    QemuThread thread;
    struct xemu_console *scon;
} XemuRunState;

static bool xemu_lifecycle_parse(void *opaque, char *error, size_t size)
{
    XemuRunState *state = opaque;
    char policy_error[256];
    XGridContext *context;

    context = xgrid_context_ensure(policy_error, sizeof(policy_error));
    if (context == NULL) {
        snprintf(error, size, "%s", policy_error);
        return false;
    }

    if (!xgrid_context_machine_claimed(context) &&
        !xgrid_context_claim_machine(context, policy_error,
                                     sizeof(policy_error))) {
        xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_ERROR,
                              XGRID_EVENT_CODE_MACHINE_CLAIMED, "core", -1,
                              policy_error);
        snprintf(error, size, "%s", policy_error);
        return false;
    }
    xgrid_context_set_machine_running(context, true);

    xgrid_event_init();
    xgrid_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO, "core", 0,
                     "starting");

    fprintf(stderr, "xemu_version: %s\n", xemu_version);
    fprintf(stderr, "xemu_commit: %s\n", xemu_commit);
    fprintf(stderr, "xemu_date: %s\n", xemu_date);

    init_sdl_app_metadata();

    gArgc = state->argc;
    gArgv = state->argv;

    for (int i = 1; i < state->argc; i++) {
        if (state->argv[i] != NULL &&
            strcmp(state->argv[i], "-config_path") == 0) {
            state->argv[i] = NULL;
            if (i < state->argc - 1 && state->argv[i + 1] != NULL) {
                xemu_settings_set_path(state->argv[i + 1]);
                state->argv[i + 1] = NULL;
            }
            break;
        }
    }

    if (!xemu_settings_load()) {
        const char *err_msg = xemu_settings_get_error_message();

        fprintf(stderr, "%s", err_msg);
        SDL_ShowSimpleMessageBox(SDL_MESSAGEBOX_ERROR,
            "Failed to load xemu config file", err_msg,
            m_window);
        SDL_Quit();
        snprintf(error, size, "%s", err_msg);
        return false;
    }
    atexit(xemu_settings_save);
    return true;
}

static bool xemu_lifecycle_configure(void *opaque, char *error, size_t size)
{
    XemuRunState *state = opaque;

    (void)error;
    (void)size;

    xgrid_settings_load_toml();
    xgrid_settings_parse_arguments(state->argc, state->argv);
    xgrid_setting_emit_all();
    {
        unsigned cpu_clock_mhz = 0;
        if (g_config.perf.cpu_clock == CONFIG_PERF_CPU_CLOCK_STOCK) {
            cpu_clock_mhz = 733;
        } else if (g_config.perf.cpu_clock == CONFIG_PERF_CPU_CLOCK_BOOST) {
            cpu_clock_mhz = 1400;
        }
        xgrid_cpu_pace_configure(cpu_clock_mhz);
        if (cpu_clock_mhz != 0) {
            fprintf(stderr, "xgrid: CPU clock cap %u MHz (%s)\n",
                    cpu_clock_mhz,
                    cpu_clock_mhz == 733 ? "stock Xbox" : "modded console");
        }
    }
    xgrid_display_set_counters_only(
        xgrid_setting_get(XGRID_SETTING_PRESENT_SINK_MODE, NULL) != 0);

#ifdef _WIN32
    if (g_config.display.setup_nvidia_profile) {
        setup_nvidia_profile();
    }
#endif

    return true;
}

static bool xemu_lifecycle_create(void *opaque, char *error, size_t size)
{
    XemuRunState *state = opaque;

    if (!display_very_early_init(NULL)) {
        snprintf(error, size, "display initialization failed");
        return false;
    }
    state->display_initialized = true;

    qemu_sem_init(&display_init_sem, 0);
    qemu_sem_init(&display_shutdown_sem, 0);
    qemu_thread_create(&state->thread, "qemu_main", qemu_main,
                       NULL, QEMU_THREAD_JOINABLE);
    state->thread_created = true;
    qemu_sem_wait(&display_init_sem);
    fprintf(stderr, "xgrid-core: machine ready\n");

    /*
     * The standalone run opens a loopback control channel when the shell
     * provides one. The machine is also live for the core's own diagnostics
     * overlay, which reads the same statistics without a host.
     */
    {
        const char *control_file = getenv("XGRID_CONTROL_FILE");
        const char *control_token = getenv("XGRID_CONTROL_TOKEN");

        xgrid_internal_machine_started();
        state->standalone_live = true;
        if (control_file != NULL && control_file[0] != '\0' &&
            control_token != NULL && control_token[0] != '\0') {
            state->control_started =
                xgrid_control_start(control_file, control_token);
        }
    }

    gui_grab = 0;
    if (gui_fullscreen) {
        grab_start(0);
        set_full_screen(&scon_list[0], gui_fullscreen);
    }

    /*
     * FIXME: May want to create a callback mechanism for main QEMU thread
     * to just run functions to avoid TLS bugs and locking issues.
     */
    tcg_register_init_ctx();
    qemu_set_current_aio_context(qemu_get_aio_context());

    xemu_main_loop_lock();
    xemu_input_init();
    xemu_main_loop_unlock();

    state->scon = &scon_list[0];
    return true;
}

static bool xemu_lifecycle_run(void *opaque, char *error, size_t size)
{
    XemuRunState *state = opaque;
    struct xemu_console *scon = state->scon;
    uint64_t settings_revision = xgrid_settings_revision();
    int64_t next_no_flip_probe_ns = 0;
    bool present_recover_pending = false;

    (void)error;
    (void)size;

    while (!qatomic_read(&qemu_exiting)) {
        if (!state->stop_sent && qatomic_read(&xemu_stop_requested)) {
            state->stop_sent = true;
            qemu_system_shutdown_request(SHUTDOWN_CAUSE_HOST_UI);
        }
        apply_fullscreen_request();
        poll_events(scon);
        if (m_context != NULL) {
            xgrid_frame_sink_capture_poll();
        }
        xgrid_internal_stats_tick();
        bool counters_only = xgrid_display_counters_only();
        if (!counters_only) {
            /* Reap a signaled GL present fence while the loop is otherwise idle. */
            (void)xemu_poll_present_sync(scon);
        }

        /*
         * Pace presentation from the core, never from the frontend. The
         * guest keeps running at its own pace; the limit only decides how
         * often the latest guest picture is sampled and presented. The CRT
         * beam simulator needs every display refresh while it scans a frame.
         */
        int frame_limit = xgrid_present_resolve_frame_limit(
            xgrid_present_frame_limit(), xemu_get_window_refresh_hz());
        int64_t configured_interval =
            frame_limit > 0 ? present_target_interval_ns(frame_limit) : 0;
        uint64_t guest_interval_ns = nv2a_get_refresh_interval_ns();
        int beam_subframes = 0;
        if (!counters_only && xemu_vk_present_beam_active()) {
            beam_subframes = xgrid_present_subframe_count(
                xemu_get_window_refresh_hz(), guest_interval_ns,
                xemu_get_speed_multiplier());
        }
        xgrid_subframe_configure(&g_present_subframe, beam_subframes,
                                 guest_interval_ns);
        if (xgrid_subframe_active(&g_present_subframe) &&
            !g_present_subframe.has_frame) {
            present_recover_pending = true;
        }
        int64_t desired_interval =
            xgrid_subframe_active(&g_present_subframe)
                ? (int64_t)xgrid_present_refresh_interval_ns(
                      xemu_get_window_refresh_hz())
                : configured_interval;
        present_reconfigure(desired_interval);
        int64_t now = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
        int64_t delay = present_delay_ns(now);
        if (delay > 0) {
            SDL_DelayPrecise(delay);
            now = qemu_clock_get_ns(QEMU_CLOCK_REALTIME);
        }

        /*
         * The counters-only benchmark sink measures presentation throughput
         * and counts every published frame, so it keeps presenting even when
         * the guest picture is unchanged.
         */
        if (counters_only) {
            uint32_t late_us = 0;
            if (present_due(now, &late_us)) {
                if (late_us > 0) {
                    xgrid_present_note_late(late_us);
                }
                if (gl_render_frame(scon, true)) {
                    present_advance(now);
                }
            }
            continue;
        }

        uint64_t current_settings = xgrid_settings_revision();
        bool settings_changed = current_settings != settings_revision;
        uint64_t update_generation = nv2a_get_display_update_generation();
        uint64_t state_generation = nv2a_get_state_update_generation();
        uint64_t flip_generation = nv2a_get_guest_flip_generation();
        uint32_t vga_generation =
            qatomic_read(&scon->vga_surface_generation);
        bool flip_update = flip_generation != scon->guest_flip_seen;
        bool vga_update = vga_generation != scon->vga_handled_generation;
        bool other_update = state_generation != scon->state_update_seen;
        uint64_t frame_hash_generation;
        bool screenshot_request =
            qatomic_read(&screenshot_pending) != 0;
        bool frame_hash_request =
            xgrid_display_frame_hash_pending(&frame_hash_generation);
        bool record_request = xgrid_record_wants_frame();
        bool overlay_due = xemu_overlay_refresh_due();
        bool probe_due =
            flip_generation == 0 && now >= next_no_flip_probe_ns;
        bool forced = settings_changed || screenshot_request ||
                      frame_hash_request || record_request || overlay_due ||
                      probe_due || present_recover_pending;

        /*
         * Some still scenes draw 3D content without ever submitting a flip;
         * keep an initial/low-rate probe for them until the title flips once.
         */
        if (probe_due) {
            next_no_flip_probe_ns = now + 250000000LL;
        }

        bool has_3d_surface = (flip_update || vga_update) &&
                              nv2a_has_framebuffer_surface();

        /*
         * VGA/2D dirty notifications can coincide with 3D rendering because
         * surface writes also mark the VGA dirty client. Consume them without
         * presenting unless there is no active 3D display surface.
         */
        if (vga_update && !flip_update && !other_update && !forced &&
            has_3d_surface) {
            scon->vga_handled_generation = vga_generation;
            vga_update = false;
        }

        /*
         * A VGA-mode title can call the flip method without the 2D surface
         * changing. Let the VGA dirty generation drive presentation instead
         * of re-presenting the same 2D picture twice.
         */
        if (flip_update && !vga_update && !other_update && !forced &&
            !has_3d_surface) {
            scon->guest_flip_seen = flip_generation;
            flip_update = false;
        }

        bool has_content = flip_update || other_update || vga_update || forced;
        bool request_render = forced || other_update ||
                              (flip_update && has_3d_surface);
        bool subframe_new_frame =
            flip_update || other_update || vga_update || settings_changed ||
            screenshot_request || frame_hash_request || record_request ||
            probe_due || present_recover_pending;

        if (xgrid_subframe_active(&g_present_subframe)) {
            uint32_t late_us = 0;
            if (!present_due(now, &late_us)) {
                continue;
            }
            int subframe = 1;
            int total_subframes = g_present_subframe.total_subframes;
            XGridSubframeAction action = xgrid_subframe_next(
                &g_present_subframe, subframe_new_frame, now, &subframe,
                &total_subframes);
            if (action == XGRID_SUBFRAME_HOLD) {
                present_skip(now);
                continue;
            }
            if (action == XGRID_SUBFRAME_NEW_FRAME) {
                if (!xemu_poll_present_sync(scon)) {
                    xemu_wait_display_update(update_generation, 1);
                    continue;
                }
                g_present_subframe_total = total_subframes;
                g_present_subframe_current = 1;
                bool presented = gl_render_frame(scon, request_render);
                g_present_subframe_total = 1;
                g_present_subframe_current = 1;
                if (presented) {
                    if (late_us > 0) {
                        xgrid_present_note_late(late_us);
                    }
                    xgrid_subframe_advance(&g_present_subframe, action, now);
                    present_recover_pending = false;
                    if (settings_changed) {
                        settings_revision = current_settings;
                    }
                    present_advance(now);
                } else {
                    present_skip(now);
                }
                continue;
            }
            bool presented =
                xemu_poll_present_sync(scon) &&
                xemu_vk_present_preset_subframe(total_subframes, subframe);
            if (presented) {
                if (late_us > 0) {
                    xgrid_present_note_late(late_us);
                }
                xgrid_subframe_advance(&g_present_subframe, action, now);
                present_advance(now);
            } else {
                xgrid_subframe_reset(&g_present_subframe);
                present_recover_pending = true;
                present_skip(now);
            }
            continue;
        }

        if (present_interval_ns > 0) {
            uint32_t late_us = 0;
            if (!present_due(now, &late_us)) {
                continue;
            }
            if (!has_content) {
                present_skip(now);
                continue;
            }
            if (!xemu_poll_present_sync(scon)) {
                xemu_wait_display_update(update_generation, 1);
                continue;
            }
            bool presented = gl_render_frame(scon, request_render);
            if (presented) {
                present_recover_pending = false;
                if (late_us > 0) {
                    xgrid_present_note_late(late_us);
                }
            }
            if (settings_changed) {
                settings_revision = current_settings;
            }
            present_advance(now);
            continue;
        }

        if (!has_content) {
            int timeout_ms = xgrid_record_is_active() ? 2 : 16;
            xemu_wait_display_update(update_generation, timeout_ms);
            continue;
        }
        if (!xemu_poll_present_sync(scon)) {
            xemu_wait_display_update(update_generation, 1);
            continue;
        }
        bool presented = gl_render_frame(scon, request_render);
        if (presented) {
            present_recover_pending = false;
        }
        if (settings_changed) {
            settings_revision = current_settings;
        }
        if (!presented) {
            xemu_wait_display_update(update_generation, 1);
        }
    }

    return true;
}

static bool xemu_lifecycle_stop(void *opaque, char *error, size_t size)
{
    XemuRunState *state = opaque;

    (void)error;
    (void)size;

    /*
     * The display loop has exited, so no new MAIN command can be queued. Clear
     * this before joining the control thread; a command already in flight is
     * still bounded by the dispatcher timeout.
     */
    xgrid_context_set_machine_running(xgrid_context_current(), false);

    if (state->control_started) {
        xgrid_control_stop();
    }
    if (state->standalone_live) {
        xgrid_internal_machine_stopped();
    }

    xgrid_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO, "core", exit_status,
                     "stopped");

    if (state->thread_created) {
        qemu_sem_post(&display_shutdown_sem);
        qemu_thread_join(&state->thread);
    }
    if (state->display_initialized) {
        display_finalize();
    }
    state->exit_status = exit_status;
    return true;
}

int xemu_run(int argc, char **argv)
{
    XemuRunState state = {
        .argc = argc,
        .argv = argv,
        .exit_status = 1,
    };
    XGridLifecycleOps ops = {
        .parse = xemu_lifecycle_parse,
        .configure = xemu_lifecycle_configure,
        .create = xemu_lifecycle_create,
        .run = xemu_lifecycle_run,
        .stop = xemu_lifecycle_stop,
        .opaque = &state,
    };
    char error[256];

    setlocale(LC_NUMERIC, "C");

    /*
     * One handler covers the standalone core: it is gone before the shell can
     * ask. The report goes to $XGRID_CRASH_DIR, or "dumps" in the working
     * directory.
     */
    xgrid_crash_handler_install();

    /*
     * Build-time probe: list the audio drivers this binary actually
     * registered. It must not initialize SDL/GL, so it runs before the
     * display path. module_call_init registers the QOM type init functions
     * that audio_driver_register() lives in.
     */
    for (int i = 1; i < argc; i++) {
        if (argv[i] != NULL && strcmp(argv[i], "-audio-drivers") == 0) {
            module_call_init(MODULE_INIT_QOM);
            audio_help();
            return 0;
        }
        if (argv[i] != NULL && strcmp(argv[i], "-renderers") == 0) {
            pgraph_renderers_print();
            return 0;
        }
        if (argv[i] != NULL && strcmp(argv[i], "-media-service") == 0) {
            return xgrid_media_service_run();
        }
    }

    if (!xgrid_lifecycle_run(&ops, error, sizeof(error))) {
        fprintf(stderr, "xgrid: %s\n", error[0] != '\0' ? error
                                                         : "launch failed");
        return 1;
    }

    return state.exit_status;
}
void xemu_request_shutdown(void)
{
    qatomic_set(&xemu_stop_requested, true);
}
