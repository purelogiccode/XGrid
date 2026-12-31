/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later).
 *
 * Boots one title with the xbased native core and presents its own window,
 * with the XGrid contracts: a window titled "Console2", the XGDI shared-memory
 * input, and the loopback control channel (HELLO, PAUSE, SPEED, STOP and the
 * picture options). It has no dashboard, menus or dialogs: the XGrid shell
 * owns the user interface and the core owns every emulated pixel.
 */
#include "present.h"
#include "xgrid2_audio.h"
#include "xgrid2_cli.h"
#include "xgrid2_control.h"
#include "xgrid2_disc_probe.h"
#include "xgrid2_disc_swap.h"
#include "xgrid2_display.h"
#include "xgrid2_events.h"
#include "xgrid2_filter.h"
#include "xgrid2_frame_hash.h"
#include "xgrid2_hotkeys.h"
#include "xgrid2_http.h"
#include "xgrid2_input.h"
#include "xgrid2_layout.h"
#include "xgrid2_media_path.h"
#include "xgrid2_memory.h"
#include "xgrid2_mods.h"
#include "xgrid2_mouse.h"
#include "xgrid2_overlay.h"
#include "xgrid2_pacing.h"
#include "xgrid2_pad.h"
#include "xgrid2_preset.h"
#include "xgrid2_record.h"
#include "xgrid2_server.h"
#include "xgrid2_session.h"
#include "xgrid2_standalone.h"
#include "xgrid2_state.h"
#include "xgrid2_xgdi.h"
#include "xgrid2_xmu.h"
#include "xgrid-core/abi/xgrid-core.h"
#include "xgrid-core/display/xgrid-display.h"
#include "xgrid-core/display/xgrid-speed.h"
#include "xgrid-core/input/xgrid-input-latency.h"
#include "xgrid-core/settings/xgrid-settings.h"
#include "native/core/cheats.h"
#include "native/core/core.h"
#include "native/core/disc_cache.h"
#include "native/core/fold_image.h"
#include "native/core/irq.h"
#include "native/core/mods.h"
#include "native/core/options.h"
#include "native/cpu/cpu_pace.h"
#include "native/core/vm.h"
#include "native/core/xdvdfs.h"
#include "native/dev/apu/out_stats.h"
#include "native/dev/dev.h"
#include "native/dev/usb.h"
#include "native/hle/hle_native.h"
#include "native/state/save.h"
#include "hw/xbox/hle/calib.h"
#include "hw/xbox/hle/host.h"
#include "hw/xbox/hle/vk/back.h"
#include "hw/xbox/hle/vk/display.h"
#include "hw/xbox/hle/vk/swapchain.h"
#include "hw/xbox/hle/vk/window.h"

#include <SDL3/SDL.h>
#include <errno.h>
#include <limits.h>
#include <pthread.h>
#include <signal.h>
#include <stdarg.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>

#ifdef _WIN32
#include <io.h>
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include "win_aslr.h"
#include <direct.h>
#else
#include <errno.h>
#include <fcntl.h>
#include <sys/mman.h>
#include <unistd.h>
void nc_win_thread_name(const char *name);
#endif

/* dev/apu/out.c and dev/xid.c, not in a core header */
void nc_audio_set_channels(int n);
void nc_audio_set_volume(float v);
void nc_audio_set_paused(bool on);
void nc_audio_set_wav(const char *path);
void nc_audio_close_wav(void);
void nc_audio_record_start(const char *path);
void nc_audio_record_stop(void);
void nc_audio_set_device(const char *name);
bool nc_audio_reopen(void);

#define XGRID_INPUT_MAGIC 0x49444758u /* 'XGDI' */

static int g_pad_kind[4]; /* NC_XID_* per player, set before boot */

/* XGDI pad record fields (core/xgrid-core/input/xgrid-input.h) */
static void input_words_from_record(const Xgrid2InputPad *in,
                                    uint32_t words[XGRID2_PAD_WORDS])
{
    words[0] = in->buttons;
    words[1] = (uint32_t)in->lx;
    words[2] = (uint32_t)in->ly;
    words[3] = (uint32_t)in->rx;
    words[4] = (uint32_t)in->ry;
    words[5] = (uint32_t)in->lt;
    words[6] = (uint32_t)in->rt;
}

static void input_record_from_words(const uint32_t words[XGRID2_PAD_WORDS],
                                    Xgrid2InputPad *out)
{
    out->buttons = words[0];
    out->lx = (int32_t)words[1];
    out->ly = (int32_t)words[2];
    out->rx = (int32_t)words[3];
    out->ry = (int32_t)words[4];
    out->lt = (int32_t)words[5];
    out->rt = (int32_t)words[6];
}

static void pad_to_xgdi(const NcPadState *s, Xgrid2InputPad *out)
{
    uint32_t b = 0;
    if (s->analog[0] != 0) b |= 1u << 0;
    if (s->analog[1] != 0) b |= 1u << 1;
    if (s->analog[2] != 0) b |= 1u << 2;
    if (s->analog[3] != 0) b |= 1u << 3;
    if (s->buttons & NC_PAD_DPAD_LEFT) b |= 1u << 4;
    if (s->buttons & NC_PAD_DPAD_UP) b |= 1u << 5;
    if (s->buttons & NC_PAD_DPAD_RIGHT) b |= 1u << 6;
    if (s->buttons & NC_PAD_DPAD_DOWN) b |= 1u << 7;
    if (s->buttons & NC_PAD_BACK) b |= 1u << 8;
    if (s->buttons & NC_PAD_START) b |= 1u << 9;
    if (s->analog[5] != 0) b |= 1u << 10;
    if (s->analog[4] != 0) b |= 1u << 11;
    if (s->buttons & NC_PAD_LTHUMB) b |= 1u << 12;
    if (s->buttons & NC_PAD_RTHUMB) b |= 1u << 13;
    out->buttons = b;
    out->lx = s->lx;
    out->ly = s->ly;
    out->rx = s->rx;
    out->ry = s->ry;
    out->lt = (int32_t)(((uint32_t)s->analog[6] * 32767u + 127u) / 255u);
    out->rt = (int32_t)(((uint32_t)s->analog[7] * 32767u + 127u) / 255u);
}

static void pad_from_record(const Xgrid2InputPad *in, unsigned player,
                            NcPadState *s)
{
    uint32_t words[XGRID2_PAD_WORDS];
    input_words_from_record(in, words);
    xgrid2_pad_from_words(s, words);
    if (player < XGRID_INPUT_PADS && g_pad_kind[player] == NC_XID_GUN &&
        (in->lx != 0 || in->ly != 0)) {
        s->buttons |= NC_PAD_GUN_ONSCREEN;
    }
}

/* ------------------------------------------------------------------ shared */
static NcCore g_core;
static pthread_t g_core_thread;
static bool g_core_thread_started;
#define XGRID2_MAX_EXTRA_OPTIONS 64
static char *g_extra_args[XGRID2_MAX_EXTRA_OPTIONS];
static int g_extra_argc;
static bool g_have_pads;
static unsigned g_cpu_clock_mhz;
static atomic_int g_core_state; /* 0 booting, 1 running, -1 ended */
static atomic_int g_quit;
static atomic_int g_pause_req;
static atomic_int g_paused_applied;
static pthread_mutex_t g_pause_lock = PTHREAD_MUTEX_INITIALIZER;
static atomic_int g_step_req;
static atomic_int g_speed_req = 1;
static atomic_int g_speed_cur = 1;
static atomic_int g_fullscreen_req = -1;
static atomic_int g_fullscreen_exclusive;
static atomic_int g_media_service_only;
static atomic_int g_overlay_fps;
static atomic_int g_overlay_diagnostics;
static atomic_int g_overlay_stats;
static atomic_int g_overlay_input;
static atomic_int g_overlay_option_atomic[XGRID2_OVERLAY_OPTION_COUNT];
static Xgrid2OverlayPad g_overlay_pads[XGRID2_OVERLAY_PADS];
static pthread_mutex_t g_overlay_pads_lock = PTHREAD_MUTEX_INITIALIZER;
static atomic_int g_stats_interval_ms;
static atomic_uint_fast64_t g_stats_next_ns;
static atomic_int g_frame_rate_limit = -1;
static atomic_int g_frame_skip;
static uint64_t g_present_next_ns;
static uint64_t g_present_interval_ns;
static uint32_t g_ram_mb = 64;
static atomic_uint g_title_id;
static atomic_uint g_display_hz;
static atomic_uint g_osd_presented; /* (present stats hook) */
static bool g_headless_sink;
static uint64_t g_sink_last_frame;
static atomic_uint_fast64_t g_input_hook_last_ns;

static HleWindow g_win;
static char g_disc[2048];
static int g_fd = -1;
static char g_hdd[2048];
static char g_data_dir[2048];
static char g_exe_dir[2048];
static char g_mu_dir[2048];
static char g_state_dir[2048];
static char g_screenshot_dir[2048];
static char g_core_version[64] = "1.4.10";
static char g_core_build[64] = "";
static int g_render_scale = 1;
static int g_anisotropy_setting;
static _Atomic float g_audio_volume = 1.0f;
static Xgrid2Audio g_audio;
static int g_voice_workers = -1;

static void host_audio_set_device(const char *name, void *context)
{
    (void)context;
    nc_audio_set_device(name);
}

static bool host_audio_reopen(void *context)
{
    (void)context;
    return nc_audio_reopen();
}

static void host_audio_set_volume(float volume, void *context)
{
    (void)context;
    atomic_store_explicit(&g_audio_volume, volume, memory_order_relaxed);
    nc_audio_set_volume(volume);
}

static const Xgrid2AudioHost g_audio_host = {
    .set_device = host_audio_set_device,
    .reopen = host_audio_reopen,
    .set_volume = host_audio_set_volume,
    .context = NULL,
};
static Xgrid2ModsResult g_mods;
static char g_mods_dir[2048];
/* The last run booted the Xbox dashboard from the hard disk, whether the
 * running boot's image has been classified yet, and how many runs this
 * process has started (the first one needs no title-change event). */
static bool g_run_is_dashboard;
static bool g_run_mode_seen;
static unsigned g_run_generation;

static void xmu_hook_attach(int slot, const char *folder, const char *image_path)
{
    nc_io_mu_attach(slot, folder);
    nc_dev_ohci_set_mu(slot, image_path);
}

static void xmu_hook_detach(int slot)
{
    nc_dev_ohci_set_mu(slot, NULL);
    nc_io_mu_detach(slot);
}

/* --------------------------------------------------------- live picture */
typedef struct HostDisplayPending {
    bool dirty;
    int fxaa;          /* -1 no change */
    int down;          /* -1 no change */
    bool crop_set;
    int crop[4];
    bool geometry_set;
    int integer_scale;
    int overscan;
    bool aspect_set;
    int aspect;
    int fit;
    bool anisotropy_set;
    int anisotropy;
    bool filter_set;
    int filter_id;
} HostDisplayPending;

static pthread_mutex_t g_display_lock = PTHREAD_MUTEX_INITIALIZER;
static HostDisplayPending g_display_pending = {
    .fxaa = -1,
    .down = -1,
};
static int g_base_upscale = NC_UPSCALE_BILINEAR;
static bool g_integer_scale;
static int g_crt_kind;
static int g_crt_mask;
static float g_crt_look[4] = { 0.65f, 0.22f, 0.06f, 1.0f };
static char g_preset_path[512];
static char g_preset_resolved[2400];
static bool g_preset_signal;
static bool g_preset_beam;
static int g_preset_subframes = 1;
static uint64_t g_preset_beam_bad_ns;
static bool g_preset_beam_told;
static uint32_t g_preset_state_seq;
static pthread_mutex_t g_preset_lock = PTHREAD_MUTEX_INITIALIZER;
static bool g_preset_pending;
static bool g_preset_pending_signal;
static char g_preset_pending_path[2400];
static char g_preset_params[4096];

/* ------------------------------------------------------------ screenshots */
enum {
    HOST_CAPTURE_NONE = 0,
    HOST_CAPTURE_SCREENSHOT,
    HOST_CAPTURE_HASH,
    HOST_CAPTURE_RECORD,
};
static pthread_mutex_t g_shot_lock = PTHREAD_MUTEX_INITIALIZER;
static int g_capture_owner;
static bool g_shot_pending;
static char g_shot_path[2048];
static char g_shot_name[256];
static uint64_t g_shot_deadline_ns;

/* Frame hash: FRAME HASH waits for the main loop's presenter capture. */
static pthread_mutex_t g_hash_lock = PTHREAD_MUTEX_INITIALIZER;
static bool g_hash_requested;
static bool g_hash_issued;
static bool g_hash_done;
static uint64_t g_hash_generation;
static uint64_t g_hash_done_generation;
static uint64_t g_hash_deadline_ns;
static char g_hash_path[512];
static bool g_hash_ok;
static uint32_t g_hash_value;
static uint32_t g_hash_width;
static uint32_t g_hash_height;
static uint64_t g_hash_frame;

/* ---------------------------------------------------------- event timing */
static pthread_mutex_t g_cadence_lock = PTHREAD_MUTEX_INITIALIZER;
#define HOST_CADENCE_MAX 240u
static uint32_t g_cadence_us[HOST_CADENCE_MAX];
static uint32_t g_cadence_count;
static uint32_t g_cadence_next;
static uint64_t g_cadence_last_ns;
static uint64_t g_cadence_last_presented;

static uint64_t mono_ns(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000000ull + (uint64_t)ts.tv_nsec;
}

static Xgrid2DiscProbe g_disc_probe;

/* Called by xbased's HLE file/tray paths on the guest CPU thread. */
static void disc_probe_hook(void *opaque, int kind, const char *path)
{
    (void)opaque;
    const uint64_t now = mono_ns();
    if (kind == NC_DISC_PROBE_EJECT) {
        static uint64_t last_eject_ns;
        if (last_eject_ns != 0 && now - last_eject_ns < 1000000000ull) {
            return;
        }
        last_eject_ns = now;
        xgrid2_event_emit(
            XGRID_EVENT_STATE, XGRID_EVENT_INFO,
            XGRID_EVENT_CODE_DISC_SWAP_REQUEST, "disc", 1,
            "The game asked for the disc tray to be opened.");
        return;
    }
    bool request;
    if (kind == NC_DISC_PROBE_TRAY) {
        request = xgrid2_disc_probe_tray(&g_disc_probe, now);
    } else {
        request = xgrid2_disc_probe_miss(&g_disc_probe, path, now);
    }
    if (!request) {
        return;
    }
    xgrid2_event_emit(
        XGRID_EVENT_STATE, XGRID_EVENT_INFO,
        XGRID_EVENT_CODE_DISC_SWAP_REQUEST, "disc", 0,
        kind == NC_DISC_PROBE_TRAY
            ? "The game is waiting for the disc tray."
            : "The game asked for a file that is not on this disc.");
}

static pthread_mutex_t g_present_stats_lock = PTHREAD_MUTEX_INITIALIZER;
static Xgrid2PresentStats g_present_stats;

static void present_stats_reset(void)
{
    pthread_mutex_lock(&g_present_stats_lock);
    xgrid2_present_stats_reset(&g_present_stats);
    pthread_mutex_unlock(&g_present_stats_lock);
}

static void present_stats_note(uint64_t late_ns)
{
    if (late_ns == 0) {
        return;
    }
    pthread_mutex_lock(&g_present_stats_lock);
    xgrid2_present_stats_note(&g_present_stats, late_ns);
    pthread_mutex_unlock(&g_present_stats_lock);
}

static void present_stats_snapshot(Xgrid2PresentStats *out)
{
    pthread_mutex_lock(&g_present_stats_lock);
    *out = g_present_stats;
    pthread_mutex_unlock(&g_present_stats_lock);
}

static void present_pace_reset(void)
{
    g_present_next_ns = 0;
    g_present_interval_ns = 0;
}

static bool present_pace_due(bool beam_active, uint64_t *wait_ns,
                             uint64_t *late_ns)
{
    *wait_ns = 0;
    *late_ns = 0;
    const int limit = beam_active ? XGRID2_FRAME_LIMIT_AUTO
                                  : atomic_load(&g_frame_rate_limit);
    const unsigned speed = beam_active ? 1u : (unsigned)atomic_load(&g_speed_cur);
    const uint64_t interval = xgrid2_present_interval_ns(
        limit, atomic_load(&g_display_hz), speed);
    if (interval != g_present_interval_ns) {
        g_present_interval_ns = interval;
        g_present_next_ns = 0;
    }
    if (interval == 0) {
        g_present_next_ns = 0;
        return true;
    }
    const uint64_t now = mono_ns();
    if (g_present_next_ns == 0) {
        g_present_next_ns = now;
    }
    if (now < g_present_next_ns) {
        *wait_ns = g_present_next_ns - now;
        return false;
    }
    if (now > g_present_next_ns) {
        *late_ns = now - g_present_next_ns;
    }
    if (atomic_load(&g_frame_skip) && now - g_present_next_ns >= interval) {
        g_present_next_ns = now;
    }
    return true;
}

static void present_pace_after(bool presented)
{
    if (g_present_interval_ns == 0) {
        g_present_next_ns = 0;
        return;
    }
    const uint64_t now = mono_ns();
    if (!presented) {
        if (g_present_next_ns == 0) {
            g_present_next_ns = now;
        }
        g_present_next_ns += g_present_interval_ns;
        if (g_present_next_ns <= now) {
            g_present_next_ns = now + g_present_interval_ns;
        }
        return;
    }
    g_present_next_ns += g_present_interval_ns;
    if (atomic_load(&g_frame_skip) && g_present_next_ns < now) {
        g_present_next_ns = now + g_present_interval_ns;
    }
}

/* ------------------------------------------------------------------ input */
static Xgrid2Xgdi g_xgdi;
static Xgrid2Mouse g_mouse;
static Xgrid2LightgunState g_lightgun[XGRID_INPUT_PADS];
static Xgrid2SbcPointerState g_sbc_pointer[XGRID_INPUT_PADS];

typedef struct StandaloneGamepad {
    SDL_Gamepad *handle;
    SDL_JoystickID id;
    uint16_t rumble_l, rumble_r;
    uint64_t rumble_at_ns;
} StandaloneGamepad;

static StandaloneGamepad g_standalone_gamepads[XGRID_INPUT_PADS];
static bool g_standalone_gamepads_ready;

static void input_open(void)
{
    xgrid2_xgdi_init(&g_xgdi);
    const char *name = getenv("XGRID_INPUT_SHM");
    if (!name || !name[0]) {
        return;
    }
    if (!xgrid2_xgdi_open(&g_xgdi, name)) {
        nc_log("xgrid-xbased", "input: cannot open or map section %s", name);
        return;
    }
    xgrid2_mouse_init(&g_mouse, xgrid2_xgdi_section(&g_xgdi));
    nc_log("xgrid-xbased", "input: XGDI section %s", name);
}

static void mouse_capture_begin(SDL_Window *win)
{
    if (win == NULL) {
        return;
    }
    SDL_SetWindowRelativeMouseMode(win, true);
    xgrid2_mouse_begin(&g_mouse);
}

static void mouse_capture_release(SDL_Window *win)
{
    if (!g_mouse.held) {
        return;
    }
    if (win != NULL) {
        SDL_SetWindowRelativeMouseMode(win, false);
    }
    xgrid2_mouse_end(&g_mouse);
}

static void mouse_button_event(const SDL_Event *ev, bool down, SDL_Window *win)
{
    if (win == NULL || ev->button.windowID != SDL_GetWindowID(win)) {
        return;
    }
    if (g_mouse.held) {
        xgrid2_mouse_button(&g_mouse, ev->button.button, down);
        return;
    }
    if (down && xgrid2_mouse_capture_requested(&g_mouse)) {
        mouse_capture_begin(win);
    }
}

static void mouse_motion_event(const SDL_Event *ev, SDL_Window *win)
{
    if (win == NULL || !g_mouse.held ||
        ev->motion.windowID != SDL_GetWindowID(win)) {
        return;
    }
    xgrid2_mouse_move(&g_mouse, ev->motion.xrel, ev->motion.yrel);
}

static void input_close(void)
{
    mouse_capture_release(NULL);
    xgrid2_mouse_init(&g_mouse, NULL);
    xgrid2_xgdi_destroy(&g_xgdi);
}

static void overlay_capture_pad(unsigned pad, uint32_t buttons, int32_t lx,
                                int32_t ly, int32_t rx, int32_t ry, int32_t lt,
                                int32_t rt)
{
    if (pad >= XGRID2_OVERLAY_PADS) {
        return;
    }
    pthread_mutex_lock(&g_overlay_pads_lock);
    Xgrid2OverlayPad *p = &g_overlay_pads[pad];
    p->valid = true;
    p->buttons = buttons;
    p->lx = lx;
    p->ly = ly;
    p->rx = rx;
    p->ry = ry;
    p->lt = lt;
    p->rt = rt;
    pthread_mutex_unlock(&g_overlay_pads_lock);
}

static void input_pointer_sample(Xgrid2PadPointer *out)
{
    memset(out, 0, sizeof(*out));
    SDL_Window *focus = SDL_GetMouseFocus();
    if (focus == NULL || focus != g_win.sdl_window || g_mouse.held) {
        return;
    }
    float mx = 0.0f, my = 0.0f;
    const Uint32 buttons = SDL_GetMouseState(&mx, &my);
    out->left = (buttons & SDL_BUTTON_LMASK) != 0;
    out->middle = (buttons & SDL_BUTTON_MMASK) != 0;
    out->right = (buttons & SDL_BUTTON_RMASK) != 0;
    int ww = 0, wh = 0;
    float vx, vy, vw, vh;
    if (!SDL_GetWindowSize(focus, &ww, &wh) || ww <= 0 || wh <= 0 ||
        !nc_present_viewport(&vx, &vy, &vw, &vh)) {
        return;
    }
    const float nx = (mx / (float)ww - vx) / vw;
    const float ny = (my / (float)wh - vy) / vh;
    if (nx < 0.0f || nx > 1.0f || ny < 0.0f || ny > 1.0f) {
        return;
    }
    out->over_picture = true;
    out->x = nx * 2.0f - 1.0f;
    out->y = ny * 2.0f - 1.0f;
}

static bool input_wants_pointer(void)
{
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        if (g_pad_kind[i] == NC_XID_GUN || g_pad_kind[i] == NC_XID_SBC) {
            return true;
        }
    }
    return false;
}

static void input_apply_words(unsigned player,
                              const uint32_t words[XGRID2_PAD_WORDS],
                              const Xgrid2PadPointer *pointer, int64_t now_ms)
{
    if (player >= XGRID_INPUT_PADS) {
        return;
    }
    NcPadState pad;
    if (g_pad_kind[player] == NC_XID_SBC) {
        NcSbcState sbc;
        uint8_t flags = 0;
        xgrid2_sbc_from_words(&sbc, &flags, words);
        xgrid2_sbc_apply_pointer(&g_sbc_pointer[player], &sbc, flags, pointer);
        nc_sbc_set(player, &sbc);
        return;
    }
    if (g_pad_kind[player] == NC_XID_GUN) {
        xgrid2_pad_lightgun_from_words(&pad, words, pointer,
                                       &g_lightgun[player], now_ms);
        nc_pad_set(player, &pad);
        return;
    }
    xgrid2_pad_from_words(&pad, words);
    nc_pad_set(player, &pad);
}

static void input_reset_pointer_state(void)
{
    memset(g_lightgun, 0, sizeof(g_lightgun));
    memset(g_sbc_pointer, 0, sizeof(g_sbc_pointer));
}

static void input_reset_runtime(void)
{
    input_reset_pointer_state();
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        if (g_pad_kind[i] != NC_XID_SBC) {
            continue;
        }
        NcSbcState neutral;
        memset(&neutral, 0, sizeof(neutral));
        neutral.aim_x = 128;
        neutral.aim_y = 128;
        neutral.gear = -1;
        nc_sbc_set(i, &neutral);
    }
}

static void input_after_state_load(void)
{
    input_reset_pointer_state();
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        if (g_pad_kind[i] != NC_XID_SBC) {
            continue;
        }
        uint8_t switches = 0;
        uint8_t tuner = 0;
        int8_t gear = -1;
        if (nc_sbc_restored(i, &switches, &gear, &tuner)) {
            nc_log("xgrid-xbased", "sbc %u: restored switches %02x gear %d tuner %u",
                   i + 1, switches, (int)gear, tuner);
        }
    }
}

static void input_read_xgdi(void)
{
    if (!xgrid2_xgdi_ready(&g_xgdi)) {
        return;
    }
    Xgrid2PadPointer pointer;
    if (input_wants_pointer()) {
        input_pointer_sample(&pointer);
    } else {
        memset(&pointer, 0, sizeof(pointer));
    }
    const int64_t now_ms = (int64_t)(mono_ns() / 1000000ull);
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        Xgrid2XgdiPad pad;
        if (!xgrid2_xgdi_read(&g_xgdi, i, &pad)) {
            continue;
        }
        input_apply_words(i, pad.words, &pointer, now_ms);
        uint16_t l = 0, r = 0;
        nc_pad_rumble(i, &l, &r);
        (void)xgrid2_xgdi_write_rumble(&g_xgdi, i, l, r);
    }
}

static void input_set_speed(unsigned speed)
{
    (void)xgrid2_xgdi_set_speed(&g_xgdi, speed);
}

static void input_keyboard_words(const bool *k,
                                 uint32_t words[XGRID2_PAD_WORDS])
{
    /* Default xbased keyboard layout, for running the host without the shell. */
    memset(words, 0, XGRID2_PAD_WORDS * sizeof(uint32_t));
    if (!k) {
        return;
    }
    uint32_t b = 0;
    if (k[SDL_SCANCODE_K]) b |= 1u << 0;
    if (k[SDL_SCANCODE_L]) b |= 1u << 1;
    if (k[SDL_SCANCODE_J]) b |= 1u << 2;
    if (k[SDL_SCANCODE_I]) b |= 1u << 3;
    if (k[SDL_SCANCODE_LEFT]) b |= 1u << 4;
    if (k[SDL_SCANCODE_UP]) b |= 1u << 5;
    if (k[SDL_SCANCODE_RIGHT]) b |= 1u << 6;
    if (k[SDL_SCANCODE_DOWN]) b |= 1u << 7;
    if (k[SDL_SCANCODE_BACKSPACE]) b |= 1u << 8;
    if (k[SDL_SCANCODE_RETURN]) b |= 1u << 9;
    if (k[SDL_SCANCODE_Q]) b |= 1u << 10;
    if (k[SDL_SCANCODE_E]) b |= 1u << 11;
    if (k[SDL_SCANCODE_LSHIFT]) b |= 1u << 12;
    if (k[SDL_SCANCODE_SPACE]) b |= 1u << 13;
    const int32_t lx =
        (k[SDL_SCANCODE_D] ? 32767 : 0) - (k[SDL_SCANCODE_A] ? 32767 : 0);
    const int32_t ly =
        (k[SDL_SCANCODE_W] ? 32767 : 0) - (k[SDL_SCANCODE_S] ? 32767 : 0);
    const int32_t rx =
        (k[SDL_SCANCODE_H] ? 32767 : 0) - (k[SDL_SCANCODE_F] ? 32767 : 0);
    const int32_t ry =
        (k[SDL_SCANCODE_T] ? 32767 : 0) - (k[SDL_SCANCODE_G] ? 32767 : 0);
    words[0] = b;
    words[1] = (uint32_t)lx;
    words[2] = (uint32_t)ly;
    words[3] = (uint32_t)rx;
    words[4] = (uint32_t)ry;
    words[5] = k[SDL_SCANCODE_U] ? 32767u : 0u;
    words[6] = k[SDL_SCANCODE_O] ? 32767u : 0u;
}

static void standalone_gamepad_close(unsigned slot)
{
    StandaloneGamepad *gamepad = &g_standalone_gamepads[slot];
    if (gamepad->handle != NULL) {
        SDL_CloseGamepad(gamepad->handle);
    }
    memset(gamepad, 0, sizeof(*gamepad));
}

static void input_standalone_scan(void)
{
    if (!g_standalone_gamepads_ready) {
        return;
    }
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        StandaloneGamepad *gamepad = &g_standalone_gamepads[i];
        if (gamepad->handle != NULL && !SDL_GamepadConnected(gamepad->handle)) {
            standalone_gamepad_close(i);
        }
    }

    int count = 0;
    SDL_JoystickID *ids = SDL_GetGamepads(&count);
    if (ids == NULL) {
        return;
    }
    for (int n = 0; n < count; n++) {
        bool known = false;
        for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
            if (g_standalone_gamepads[i].handle != NULL &&
                g_standalone_gamepads[i].id == ids[n]) {
                known = true;
                break;
            }
        }
        if (known) {
            continue;
        }

        unsigned slot = XGRID_INPUT_PADS;
        for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
            if (g_pad_kind[i] != NC_XID_SBC &&
                g_standalone_gamepads[i].handle == NULL) {
                slot = i;
                break;
            }
        }
        if (slot == XGRID_INPUT_PADS) {
            continue;
        }

        SDL_Gamepad *handle = SDL_OpenGamepad(ids[n]);
        if (handle == NULL) {
            nc_log("xgrid-xbased", "input: gamepad %d could not open: %s",
                   (int)ids[n], SDL_GetError());
            continue;
        }
        StandaloneGamepad *gamepad = &g_standalone_gamepads[slot];
        gamepad->handle = handle;
        gamepad->id = ids[n];
        const char *name = SDL_GetGamepadName(handle);
        nc_log("xgrid-xbased", "input: gamepad %u: %s", slot + 1,
               name != NULL ? name : "unknown");
    }
    SDL_free(ids);
}

static void input_standalone_open(void)
{
    if (xgrid2_xgdi_ready(&g_xgdi)) {
        return;
    }
    if (!SDL_InitSubSystem(SDL_INIT_GAMEPAD)) {
        nc_log("xgrid-xbased", "input: SDL gamepads unavailable (%s)",
               SDL_GetError());
        return;
    }
    g_standalone_gamepads_ready = true;
    input_standalone_scan();
}

static void input_standalone_close(void)
{
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        standalone_gamepad_close(i);
    }
    if (g_standalone_gamepads_ready) {
        SDL_QuitSubSystem(SDL_INIT_GAMEPAD);
        g_standalone_gamepads_ready = false;
    }
}

static void standalone_gamepad_read(const StandaloneGamepad *gamepad,
                                    Xgrid2GamepadSample *sample)
{
    SDL_Gamepad *g = gamepad->handle;
    memset(sample, 0, sizeof(*sample));
    sample->a = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_SOUTH);
    sample->b = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_EAST);
    sample->x = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_WEST);
    sample->y = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_NORTH);
    sample->dpad_up = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_DPAD_UP);
    sample->dpad_down = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_DPAD_DOWN);
    sample->dpad_left = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_DPAD_LEFT);
    sample->dpad_right = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_DPAD_RIGHT);
    sample->back = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_BACK);
    sample->start = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_START);
    sample->white = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_LEFT_SHOULDER);
    sample->black = SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER);
    sample->left_stick =
        SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_LEFT_STICK);
    sample->right_stick =
        SDL_GetGamepadButton(g, SDL_GAMEPAD_BUTTON_RIGHT_STICK);
    sample->lx = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_LEFTX);
    sample->ly = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_LEFTY);
    sample->rx = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_RIGHTX);
    sample->ry = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_RIGHTY);
    sample->lt = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_LEFT_TRIGGER);
    sample->rt = SDL_GetGamepadAxis(g, SDL_GAMEPAD_AXIS_RIGHT_TRIGGER);
}

static void input_standalone_poll(void)
{
    const bool *keys = SDL_GetKeyboardState(NULL);
    uint32_t keyboard_words[XGRID2_PAD_WORDS];
    input_keyboard_words(keys, keyboard_words);

    Xgrid2PadPointer pointer;
    if (input_wants_pointer()) {
        input_pointer_sample(&pointer);
    } else {
        memset(&pointer, 0, sizeof(pointer));
    }

    const uint64_t now_ns = mono_ns();
    const int64_t now_ms = (int64_t)(now_ns / 1000000ull);
    for (unsigned p = 0; p < XGRID_INPUT_PADS; p++) {
        if (g_pad_kind[p] == NC_XID_SBC) {
            continue;
        }

        uint32_t words[XGRID2_PAD_WORDS];
        if (p == 0) {
            memcpy(words, keyboard_words, sizeof(words));
        } else {
            memset(words, 0, sizeof(words));
        }

        StandaloneGamepad *gamepad = &g_standalone_gamepads[p];
        if (gamepad->handle != NULL) {
            Xgrid2GamepadSample sample;
            standalone_gamepad_read(gamepad, &sample);
            uint32_t pad_words[XGRID2_PAD_WORDS];
            xgrid2_standalone_pad_words(&sample, pad_words);
            if (p == 0) {
                xgrid2_standalone_pad_merge(words, pad_words);
            } else {
                memcpy(words, pad_words, sizeof(pad_words));
            }
        }
        input_apply_words(p, words, &pointer, now_ms);

        if (gamepad->handle != NULL) {
            uint16_t l = 0, r = 0;
            nc_pad_rumble(p, &l, &r);
            if (l != gamepad->rumble_l || r != gamepad->rumble_r ||
                ((l != 0 || r != 0) &&
                 now_ns - gamepad->rumble_at_ns >= 500000000ull)) {
                SDL_RumbleGamepad(gamepad->handle, l, r,
                                  (l != 0 || r != 0) ? 1000 : 0);
                gamepad->rumble_l = l;
                gamepad->rumble_r = r;
                gamepad->rumble_at_ns = now_ns;
            }
        }
    }
}

/* --------------------------------------------------- input record/replay */
static uint32_t memory_size_bytes(void);
static int memory_hash_range(uint32_t address, uint32_t size, uint32_t *hash);

static void input_hook_apply_pause(void)
{
    pthread_mutex_lock(&g_pause_lock);
    atomic_store(&g_pause_req, 1);
    nc_pause_set(true);
    nc_audio_set_paused(true);
    atomic_store(&g_paused_applied, 1);
    pthread_mutex_unlock(&g_pause_lock);
}

/* Runs on the guest's controller poll: record what the guest reads, or
 * replace it with the recorded sample at the same guest frame. */
static void input_report_hook(unsigned player, NcPadState *state)
{
    if (player >= XGRID2_INPUT_PADS || state == NULL) {
        return;
    }
    const uint64_t now = mono_ns();
    const uint64_t frame = hle_disp_stats().presented;
    const bool pause_now = xgrid2_input_tick(frame, true, now);
    atomic_store(&g_input_hook_last_ns, now);

    Xgrid2InputPad pads[XGRID2_INPUT_PADS];
    if (xgrid2_input_play_read(frame, pads)) {
        const Xgrid2InputPad *pad = &pads[player];
        pad_from_record(pad, player, state);
        overlay_capture_pad(player, pad->buttons, pad->lx, pad->ly, pad->rx,
                            pad->ry, pad->lt, pad->rt);
    } else {
        Xgrid2InputPad pad;
        pad_to_xgdi(state, &pad);
        xgrid2_input_observe_pad(player, &pad, frame, now);
        overlay_capture_pad(player, pad.buttons, pad.lx, pad.ly, pad.rx,
                            pad.ry, pad.lt, pad.rt);
    }
    if (pause_now) {
        input_hook_apply_pause();
    }
}

/* Runs on the guest's controller poll for a Steel Battalion port: record what
 * the guest reads, or replace it with the recorded sample at the same frame. */
static void input_sbc_report_hook(unsigned player, NcSbcState *state)
{
    if (player >= XGRID2_INPUT_PADS || state == NULL) {
        return;
    }
    const uint64_t now = mono_ns();
    const uint64_t frame = hle_disp_stats().presented;
    const bool pause_now = xgrid2_input_tick(frame, true, now);
    atomic_store(&g_input_hook_last_ns, now);

    Xgrid2InputPad pads[XGRID2_INPUT_PADS];
    uint32_t words[XGRID2_PAD_WORDS];
    if (xgrid2_input_play_read(frame, pads)) {
        input_words_from_record(&pads[player], words);
        uint8_t flags = 0;
        xgrid2_sbc_from_words(state, &flags, words);
        overlay_capture_pad(player, words[0], (int32_t)words[1],
                            (int32_t)words[2], (int32_t)words[3],
                            (int32_t)words[4], (int32_t)words[5],
                            (int32_t)words[6]);
    } else {
        xgrid2_sbc_to_words(state, 0, words);
        Xgrid2InputPad pad;
        input_record_from_words(words, &pad);
        xgrid2_input_observe_pad(player, &pad, frame, now);
        overlay_capture_pad(player, words[0], (int32_t)words[1],
                            (int32_t)words[2], (int32_t)words[3],
                            (int32_t)words[4], (int32_t)words[5],
                            (int32_t)words[6]);
    }
    if (pause_now) {
        input_hook_apply_pause();
    }
}

static uint32_t input_state_hash(void)
{
    uint32_t size = memory_size_bytes();
    uint32_t hash = 0;
    if (size != 0 && memory_hash_range(0, size, &hash) != XGRID2_MEMORY_OK) {
        hash = 0;
    }
    return hash;
}

static void input_live_pads(Xgrid2InputPad pads[XGRID2_INPUT_PADS])
{
    for (unsigned i = 0; i < XGRID2_INPUT_PADS; i++) {
        if (g_pad_kind[i] == NC_XID_SBC) {
            NcSbcState state;
            if (!nc_sbc_get(i, &state)) {
                memset(&state, 0, sizeof(state));
            }
            uint32_t words[XGRID2_PAD_WORDS];
            xgrid2_sbc_to_words(&state, 0, words);
            input_record_from_words(words, &pads[i]);
            continue;
        }
        NcPadState state;
        if (!nc_pad_get(i, &state)) {
            memset(&state, 0, sizeof(state));
        }
        pad_to_xgdi(&state, &pads[i]);
    }
}

static void input_hook_install(void)
{
    atomic_store(&g_input_hook_last_ns, 0);
    nc_xid_set_input_hook(input_report_hook);
    nc_xid_set_sbc_input_hook(input_sbc_report_hook);
}

/* ---------------------------------------------------------------- control */
/* The control channel implementation is below the file and presentation helpers. */

/* ----------------------------------------------------------------- window */
static void win_size(void)
{
    int pw = 0, ph = 0;
    if (!g_win.sdl_window || !SDL_GetWindowSizeInPixels(g_win.sdl_window, &pw, &ph) || pw <= 0 || ph <= 0) {
        return;
    }
    g_win.width = pw;
    g_win.height = ph;
    g_win.top = 0;
}

int nc_win_top(void)
{
    return g_win.top;
}

/* xbased's built-in dashboard OSD is not used: Core2 draws all overlays from
 * xgrid2_overlay.c through the presenter's generic overlay API. The old
 * frame-rate hooks stay as stubs for the trimmed presenter interface. */
void nc_osd_set_level(int level) { (void)level; }
int nc_osd_level(void) { return 0; }
void nc_osd_set_vcpu(pthread_t t) { (void)t; }
void nc_osd_tick(uint64_t presented) { (void)presented; }
float nc_osd_fps(void)
{
    float fps = 0.0f, avg_ms = 0.0f, last_ms = 0.0f;
    nc_present_stats(&fps, &avg_ms, &last_ms);
    return fps;
}
bool nc_osd_panel(void) { return false; }
void nc_osd_draw(void) {}

/* ------------------------------------------------------------------ files */
static void join_path(char *out, size_t n, const char *base, const char *leaf)
{
    const size_t len = strlen(base);
    const bool sep = len > 0 && (base[len - 1] == '/' || base[len - 1] == '\\');
    snprintf(out, n, "%s%s%s", base, sep ? "" : "/", leaf);
}

static void gpu_base(void)
{
    char base[2400];
    join_path(base, sizeof(base), g_data_dir, "hle");
#ifdef _WIN32
    _putenv_s("XBASED_NATIVE_BASE", base);
#else
    setenv("XBASED_NATIVE_BASE", base, 1);
#endif
}

static bool file_exists(const char *path)
{
    struct stat st;
    return path != NULL && stat(path, &st) == 0 && S_ISREG(st.st_mode);
}

static void load_manifest_identity(void)
{
    char path[2400];
    join_path(path, sizeof(path), g_exe_dir, "xgrid-core.json");
    FILE *f = fopen(path, "rb");
    if (!f) {
        return;
    }
    char text[4096];
    const size_t n = fread(text, 1, sizeof(text) - 1, f);
    fclose(f);
    text[n] = '\0';

    static const struct {
        const char *key;
        char *out;
        size_t out_size;
    } fields[] = {
        { "\"version\"", g_core_version, sizeof(g_core_version) },
        { "\"build\"", g_core_build, sizeof(g_core_build) },
    };
    for (size_t i = 0; i < sizeof(fields) / sizeof(fields[0]); i++) {
        const char *at = strstr(text, fields[i].key);
        if (!at) {
            continue;
        }
        at = strchr(at + strlen(fields[i].key), ':');
        if (!at) {
            continue;
        }
        at = strchr(at + 1, '"');
        if (!at) {
            continue;
        }
        at++;
        const char *end = strchr(at, '"');
        if (!end || end == at) {
            continue;
        }
        size_t len = (size_t)(end - at);
        if (len >= fields[i].out_size) {
            len = fields[i].out_size - 1;
        }
        memcpy(fields[i].out, at, len);
        fields[i].out[len] = '\0';
    }
}

static void update_display_hz(void)
{
    if (!g_win.sdl_window) {
        return;
    }
    const SDL_DisplayMode *mode = NULL;
    if ((SDL_GetWindowFlags(g_win.sdl_window) & SDL_WINDOW_FULLSCREEN) != 0) {
        mode = SDL_GetWindowFullscreenMode(g_win.sdl_window);
    }
    if (!mode) {
        const SDL_DisplayID display = SDL_GetDisplayForWindow(g_win.sdl_window);
        mode = display ? SDL_GetCurrentDisplayMode(display) : NULL;
    }
    if (mode && mode->refresh_rate > 0.0f) {
        atomic_store(&g_display_hz, (uint32_t)(mode->refresh_rate + 0.5f));
    }
}

/* Enter or leave fullscreen on the window's current display. Exclusive
 * fullscreen selects the display's largest mode (refresh descending within
 * one resolution, matching the primary core); an unavailable mode or failed
 * switch falls back to borderless desktop fullscreen. */
static void apply_fullscreen(SDL_Window *win, bool fullscreen, bool exclusive)
{
    if (!win) {
        return;
    }
    if (fullscreen) {
        if (exclusive) {
            const SDL_DisplayID display = SDL_GetDisplayForWindow(win);
            int count = 0;
            SDL_DisplayMode **modes =
                display ? SDL_GetFullscreenDisplayModes(display, &count) : NULL;
            const SDL_DisplayMode *mode = modes && count > 0 ? modes[0] : NULL;
            char reason[256] = "";
            bool entered = false;
            if (mode && SDL_SetWindowFullscreenMode(win, mode)) {
                nc_log("xgrid-xbased",
                       "fullscreen: exclusive %dx%d@%.0fHz",
                       mode->w, mode->h, (double)mode->refresh_rate);
                SDL_free(modes);
                entered = SDL_SetWindowFullscreen(win, true);
                if (!entered) {
                    snprintf(reason, sizeof(reason), "%s", SDL_GetError());
                    nc_log("xgrid-xbased",
                           "fullscreen: exclusive switch failed: %s; using borderless",
                           reason);
                }
            } else {
                snprintf(reason, sizeof(reason), "%s", SDL_GetError());
                nc_log("xgrid-xbased",
                       "fullscreen: exclusive mode unavailable: %s; using borderless",
                       reason);
                SDL_free(modes);
            }
            if (!entered) {
                SDL_SetWindowFullscreenMode(win, NULL);
                if (!SDL_SetWindowFullscreen(win, true)) {
                    nc_log("xgrid-xbased", "fullscreen: enter failed: %s", SDL_GetError());
                }
            }
        } else {
            SDL_SetWindowFullscreenMode(win, NULL);
            if (!SDL_SetWindowFullscreen(win, true)) {
                nc_log("xgrid-xbased", "fullscreen: enter failed: %s", SDL_GetError());
            }
        }
    } else if (!SDL_SetWindowFullscreen(win, false)) {
        nc_log("xgrid-xbased", "fullscreen: leave failed: %s", SDL_GetError());
    }
    update_display_hz();
}

/* ------------------------------------------------------------ statistics */
static void cadence_observe(void)
{
    const uint64_t presented = hle_disp_stats().presented;
    const uint64_t last_presented = atomic_load(&g_osd_presented);
    if (presented <= last_presented) {
        return;
    }
    const uint64_t now = mono_ns();
    pthread_mutex_lock(&g_cadence_lock);
    if (g_cadence_last_presented != 0 && g_cadence_last_ns != 0 &&
        now > g_cadence_last_ns && presented > g_cadence_last_presented) {
        const uint64_t delta_count = presented - g_cadence_last_presented;
        const uint64_t interval_us = (now - g_cadence_last_ns) / 1000u / delta_count;
        if (interval_us > 0 && interval_us <= UINT32_MAX) {
            g_cadence_us[g_cadence_next % HOST_CADENCE_MAX] = (uint32_t)interval_us;
            g_cadence_next++;
            if (g_cadence_count < HOST_CADENCE_MAX) {
                g_cadence_count++;
            }
        }
    }
    g_cadence_last_presented = presented;
    g_cadence_last_ns = now;
    pthread_mutex_unlock(&g_cadence_lock);
    atomic_store(&g_osd_presented, presented);
}

static int compare_u32(const void *a, const void *b)
{
    const uint32_t x = *(const uint32_t *)a;
    const uint32_t y = *(const uint32_t *)b;
    return x < y ? -1 : x > y ? 1 : 0;
}

static void fill_stats(XGridCoreStatsEx *stats)
{
    memset(stats, 0, sizeof(*stats));
    stats->struct_size = sizeof(*stats);
    stats->version = XGRID_CORE_STATS_EX_VERSION;

    const HleDispStats disp = hle_disp_stats();
    stats->frame_count = disp.presented;
    stats->presented_frames = disp.presented;
    float fps = 0.0f, avg_ms = 0.0f, last_ms = 0.0f;
    nc_present_stats(&fps, &avg_ms, &last_ms);
    if (fps > 0.0f) {
        stats->frame_rate = (uint32_t)(fps + 0.5f);
    }
    if (last_ms > 0.0f) {
        stats->frame_time_us = (uint32_t)(last_ms * 1000.0f + 0.5f);
    }
    stats->vram_bytes = g_ram_mb << 20;
    stats->title_id = atomic_load(&g_title_id);
    NcAudioStats audio;
    nc_audio_get_stats(&audio);
    if (audio.active && SDL_GetCurrentAudioDriver() != NULL) {
        stats->audio_mode = 4u; /* SDL output */
        stats->audio_frequency = 48000;
        stats->audio_buffer_frames = audio.buffer_frames;
        stats->audio_padding_frames = audio.queued_frames;
        stats->audio_period_frames = audio.period_frames;
        stats->audio_underruns = audio.underruns;
    }
    Xgrid2PresentStats present;
    present_stats_snapshot(&present);
    stats->present_late_count = xgrid_stats_saturate_u32(present.late_count);
    stats->present_late_max_us = present.late_max_us;
    stats->display_hz = atomic_load(&g_display_hz);
    stats->present_mode = hle_present_get_present_mode();
    stats->hdr_mode = hle_present_get_hdr_mode();

    uint32_t samples[HOST_CADENCE_MAX];
    uint32_t count;
    pthread_mutex_lock(&g_cadence_lock);
    count = g_cadence_count;
    if (count > 0) {
        memcpy(samples, g_cadence_us, (size_t)count * sizeof(samples[0]));
    }
    pthread_mutex_unlock(&g_cadence_lock);
    stats->presented_samples = count;
    if (count > 0) {
        qsort(samples, count, sizeof(samples[0]), compare_u32);
        uint64_t sum = 0;
        for (uint32_t i = 0; i < count; i++) {
            sum += samples[i];
        }
        stats->presented_p50_us = samples[(count - 1u) * 50u / 100u];
        stats->presented_p95_us = samples[(count - 1u) * 95u / 100u];
        stats->presented_p99_us = samples[(count - 1u) * 99u / 100u];
        stats->presented_max_us = samples[count - 1u];
        stats->presented_mean_us = (uint32_t)(sum / count);
        /* Core2 presents each guest flip (frame_count = presented), so the same
         * rolling interval window serves the guest-frame statistics the shell's
         * benchmark, diagnostics and Activity pages read. */
        stats->frame_time_p50_us = stats->presented_p50_us;
        stats->frame_time_p95_us = stats->presented_p95_us;
        stats->frame_time_p99_us = stats->presented_p99_us;
        stats->frame_time_max_us = stats->presented_max_us;
        if (stats->presented_p99_us > 0) {
            stats->one_percent_low_fps = 1000000u / stats->presented_p99_us;
        }
    }

    const int limit = atomic_load(&g_frame_rate_limit);
    stats->frame_rate_limit = limit;
    stats->effective_frame_rate_limit =
        xgrid2_frame_limit_resolve(limit, atomic_load(&g_display_hz));

    XGridInputLatencyStats input_latency;
    xgrid2_xgdi_latency(&g_xgdi, &input_latency);
    stats->input_latency_samples = input_latency.samples;
    stats->input_latency_p50_us = input_latency.p50_us;
    stats->input_latency_p95_us = input_latency.p95_us;
    stats->input_latency_p99_us = input_latency.p99_us;
    stats->input_latency_max_us = input_latency.max_us;
    stats->input_latency_last_us = input_latency.last_us;
}

/* ----------------------------------------------------------- core overlays */
static Xgrid2OverlayCanvas g_overlay_canvas;
static uint32_t g_overlay_texture;
static int g_overlay_texture_w;
static int g_overlay_texture_h;
static bool g_overlay_visible;
static uint32_t g_overlay_last_hash;
static int g_overlay_last_x;
static int g_overlay_last_y;
static int g_overlay_last_w;
static int g_overlay_last_h;
static int g_overlay_last_flags;
static Xgrid2OverlayOptions g_overlay_last_options;
static bool g_overlay_last_options_valid;
static int g_overlay_last_surface_w;
static int g_overlay_last_surface_h;
static uint64_t g_overlay_last_render_ns;

static void overlay_store_options(const Xgrid2OverlayOptions *options)
{
    for (int i = 0; i < XGRID2_OVERLAY_OPTION_COUNT; i++) {
        atomic_store(&g_overlay_option_atomic[i],
                     xgrid2_overlay_option_get(options, i));
    }
}

static void overlay_load_options(Xgrid2OverlayOptions *options)
{
    xgrid2_overlay_options_init(options);
    for (int i = 0; i < XGRID2_OVERLAY_OPTION_COUNT; i++) {
        const int value = atomic_load(&g_overlay_option_atomic[i]);
        (void)xgrid2_overlay_options_set(options, i, value);
    }
}

static void overlay_set_option(int option, int value)
{
    if (!xgrid2_overlay_option_valid(option, value)) {
        return;
    }
    atomic_store(&g_overlay_option_atomic[option], value);
}

static uint32_t overlay_copy_samples(uint32_t *out, uint32_t capacity)
{
    if (out == NULL || capacity == 0) {
        return 0;
    }
    uint32_t take = 0;
    pthread_mutex_lock(&g_cadence_lock);
    const uint32_t total = g_cadence_count;
    take = total < capacity ? total : capacity;
    if (take > 0 && g_cadence_next >= total) {
        const uint32_t first = g_cadence_next - total;
        const uint32_t skip = total - take;
        for (uint32_t i = 0; i < take; i++) {
            out[i] =
                g_cadence_us[(first + skip + i) % HOST_CADENCE_MAX];
        }
    } else {
        take = 0;
    }
    pthread_mutex_unlock(&g_cadence_lock);
    return take;
}

static uint32_t overlay_pixel_hash(const uint8_t *data, size_t size)
{
    uint32_t hash = 2166136261u;
    for (size_t i = 0; i < size; i++) {
        hash ^= data[i];
        hash *= 16777619u;
    }
    return hash;
}

static void overlay_runtime_update(void)
{
    if (g_win.width <= 0 || g_win.height <= 0) {
        return;
    }
    const bool fps = atomic_load(&g_overlay_fps) != 0;
    const bool diagnostics = atomic_load(&g_overlay_diagnostics) != 0;
    const bool stats = atomic_load(&g_overlay_stats) != 0;
    const bool input_enabled = atomic_load(&g_overlay_input) != 0;
    if (!fps && !diagnostics && !stats && !input_enabled) {
        if (g_overlay_visible) {
            hle_present_set_overlay(NULL, 0, NULL, 0, 0);
            g_overlay_visible = false;
            g_overlay_last_hash = 0;
            g_overlay_last_options_valid = false;
        }
        return;
    }

    Xgrid2OverlayOptions options;
    overlay_load_options(&options);
    const int flags = (fps ? 1 : 0) | (diagnostics ? 2 : 0) |
                      (stats ? 4 : 0) | (input_enabled ? 8 : 0);
    const uint64_t now = mono_ns();
    const bool changed =
        !g_overlay_visible || flags != g_overlay_last_flags ||
        g_win.width != g_overlay_last_surface_w ||
        g_win.height != g_overlay_last_surface_h ||
        !g_overlay_last_options_valid ||
        memcmp(&options, &g_overlay_last_options, sizeof(options)) != 0;
    if (!changed) {
        const uint64_t interval =
            (uint64_t)(options.interval_ms > 0 ? options.interval_ms : 250) *
            1000000ull;
        if (now - g_overlay_last_render_ns < interval) {
            return;
        }
    }

    XGridCoreStatsEx stats_snapshot;
    fill_stats(&stats_snapshot);
    float present_fps = 0.0f, avg_ms = 0.0f, last_ms = 0.0f;
    nc_present_stats(&present_fps, &avg_ms, &last_ms);
    uint32_t samples[HOST_CADENCE_MAX];
    const uint32_t sample_count =
        overlay_copy_samples(samples, HOST_CADENCE_MAX);

    Xgrid2OverlayInput overlay;
    memset(&overlay, 0, sizeof(overlay));
    overlay.fps = fps;
    overlay.diagnostics = diagnostics;
    overlay.stats = stats;
    overlay.input = input_enabled;
    overlay.stats_snapshot = &stats_snapshot;
    overlay.stats_valid = true;
    overlay.present_fps =
        present_fps > 0.0f
            ? (double)present_fps
            : (stats_snapshot.presented_mean_us > 0
                   ? 1000000.0 / (double)stats_snapshot.presented_mean_us
                   : 0.0);
    overlay.present_ms = avg_ms > 0.0f ? (double)avg_ms : (double)last_ms;
    overlay.speed = atomic_load(&g_speed_cur);
    pthread_mutex_lock(&g_overlay_pads_lock);
    memcpy(overlay.pads, g_overlay_pads, sizeof(overlay.pads));
    pthread_mutex_unlock(&g_overlay_pads_lock);
    overlay.frame_samples_us = samples;
    overlay.frame_sample_count = sample_count;

    g_overlay_last_render_ns = now;
    int x = 0, y = 0;
    if (!xgrid2_overlay_render(&g_overlay_canvas, &overlay, &options,
                               g_win.width, g_win.height, &x, &y)) {
        return;
    }
    const size_t bytes = (size_t)g_overlay_canvas.width *
                         (size_t)g_overlay_canvas.height * 4u;
    const uint32_t hash = overlay_pixel_hash(g_overlay_canvas.pixels, bytes);
    const bool geometry_changed =
        !g_overlay_visible || x != g_overlay_last_x || y != g_overlay_last_y ||
        g_overlay_canvas.width != g_overlay_last_w ||
        g_overlay_canvas.height != g_overlay_last_h;
    bool pixels_changed = geometry_changed || hash != g_overlay_last_hash;
    bool texture_recreated = false;

    if (g_overlay_texture == 0 || g_overlay_texture_w != g_overlay_canvas.width ||
        g_overlay_texture_h != g_overlay_canvas.height) {
        if (g_overlay_texture != 0) {
            hle_ov_tex_free(g_overlay_texture);
            g_overlay_texture = 0;
        }
        g_overlay_texture = hle_ov_tex_new((uint32_t)g_overlay_canvas.width,
                                           (uint32_t)g_overlay_canvas.height);
        if (g_overlay_texture == 0) {
            return;
        }
        g_overlay_texture_w = g_overlay_canvas.width;
        g_overlay_texture_h = g_overlay_canvas.height;
        texture_recreated = true;
        pixels_changed = true;
    }
    if (pixels_changed) {
        hle_ov_tex_put(g_overlay_texture, 0, 0,
                       (uint32_t)g_overlay_canvas.width,
                       (uint32_t)g_overlay_canvas.height,
                       g_overlay_canvas.pixels,
                       (uint32_t)(g_overlay_canvas.width * 4));
    }
    if (geometry_changed || texture_recreated) {
        const float x0 = (float)x;
        const float y0 = (float)y;
        const float x1 = (float)(x + g_overlay_canvas.width);
        const float y1 = (float)(y + g_overlay_canvas.height);
        const uint32_t white = 0xFFFFFFFFu;
        const HleOvVert verts[6] = {
            { x0, y0, 0.0f, 0.0f, white },
            { x1, y0, 1.0f, 0.0f, white },
            { x1, y1, 1.0f, 1.0f, white },
            { x0, y0, 0.0f, 0.0f, white },
            { x1, y1, 1.0f, 1.0f, white },
            { x0, y1, 0.0f, 1.0f, white },
        };
        HleOvCmd cmd;
        memset(&cmd, 0, sizeof(cmd));
        cmd.tex = g_overlay_texture;
        cmd.blend = HLE_OV_BLEND;
        cmd.clip[0] = x;
        cmd.clip[1] = y;
        cmd.clip[2] = g_overlay_canvas.width;
        cmd.clip[3] = g_overlay_canvas.height;
        cmd.first = 0;
        cmd.count = 6;
        cmd.target = 0;
        hle_present_set_overlay(verts, 6, &cmd, 1, 0);
    }

    g_overlay_visible = true;
    g_overlay_last_hash = hash;
    g_overlay_last_x = x;
    g_overlay_last_y = y;
    g_overlay_last_w = g_overlay_canvas.width;
    g_overlay_last_h = g_overlay_canvas.height;
    g_overlay_last_flags = flags;
    g_overlay_last_options = options;
    g_overlay_last_options_valid = true;
    g_overlay_last_surface_w = g_win.width;
    g_overlay_last_surface_h = g_win.height;
}

static void overlay_runtime_shutdown(void)
{
    if (g_overlay_visible) {
        hle_present_set_overlay(NULL, 0, NULL, 0, 0);
        g_overlay_visible = false;
    }
    if (g_overlay_texture != 0) {
        hle_ov_tex_free(g_overlay_texture);
        g_overlay_texture = 0;
        g_overlay_texture_w = 0;
        g_overlay_texture_h = 0;
    }
    xgrid2_overlay_canvas_free(&g_overlay_canvas);
}

/* --------------------------------------------------------- diagnostics JSON */
static char *json_quote_dup(const char *text)
{
    const char *s = text != NULL ? text : "";
    size_t n = 2;
    for (const char *p = s; *p; p++) {
        n += (unsigned char)*p < 0x20 ? 6u : 1u;
    }
    char *out = malloc(n + 1u);
    if (!out) {
        return NULL;
    }
    size_t at = 0;
    out[at++] = '"';
    for (const unsigned char *p = (const unsigned char *)s; *p; p++) {
        if (*p == '"' || *p == '\\') {
            out[at++] = '\\';
            out[at++] = (char)*p;
        } else if (*p < 0x20) {
            at += (size_t)snprintf(out + at, 8, "\\u%04x", (unsigned)*p);
        } else {
            out[at++] = (char)*p;
        }
    }
    out[at++] = '"';
    out[at] = '\0';
    return out;
}

static char *build_diagnostics_json(void)
{
    char *version = json_quote_dup(g_core_version[0] ? g_core_version : "1.4.10");
    char *build = json_quote_dup(g_core_build);
    char *date = json_quote_dup(__DATE__);
    const char *os = "Windows";
    const char *cpu = "x86_64";
#if defined(__linux__)
    os = "Linux";
#elif defined(__APPLE__)
    os = "macOS";
#endif
#if defined(__aarch64__)
    cpu = "ARM64";
#endif
    char *os_q = json_quote_dup(os);
    char *cpu_q = json_quote_dup(cpu);
    char *renderer = json_quote_dup("Vulkan");
    char *backend = json_quote_dup("vulkan");
    char *vendor = json_quote_dup("");
    char *device = json_quote_dup(hle_back_gpu_name());
    char *graphics_version = json_quote_dup("");
    char *crash = json_quote_dup("");
    size_t events_len = 0;
    char *events = xgrid2_events_recent_json(24, &events_len);
    if (!events) {
        events = strdup("[]");
    }

    char *out = NULL;
    if (version && build && date && os_q && cpu_q && renderer && backend &&
        vendor && device && graphics_version && crash && events) {
        const char *fmt =
            "{\"version\":1,\"coreVersion\":%s,\"coreCommit\":%s,"
            "\"coreDate\":%s,\"os\":%s,\"cpu\":%s,\"renderer\":%s,"
            "\"graphics\":{\"backend\":%s,\"vendor\":%s,\"device\":%s,"
            "\"version\":%s},\"crashReport\":%s,\"events\":%s}";
        int n = snprintf(NULL, 0, fmt, version, build, date, os_q, cpu_q,
                         renderer, backend, vendor, device, graphics_version,
                         crash, events);
        if (n >= 0) {
            out = malloc((size_t)n + 1u);
            if (out) {
                snprintf(out, (size_t)n + 1u, fmt, version, build, date, os_q,
                         cpu_q, renderer, backend, vendor, device,
                         graphics_version, crash, events);
            }
        }
    }
    free(version);
    free(build);
    free(date);
    free(os_q);
    free(cpu_q);
    free(renderer);
    free(backend);
    free(vendor);
    free(device);
    free(graphics_version);
    free(crash);
    free(events);
    return out;
}

/* ------------------------------------------------------------- screenshots */
static int screenshot_request(void)
{
    pthread_mutex_lock(&g_shot_lock);
    if (g_shot_pending || g_capture_owner != HOST_CAPTURE_NONE) {
        pthread_mutex_unlock(&g_shot_lock);
        return -2;
    }
    if (g_screenshot_dir[0] == '\0') {
        pthread_mutex_unlock(&g_shot_lock);
        return -2;
    }
    if (!xgrid2_layout_mkdir_p(g_screenshot_dir, NULL, 0)) {
        pthread_mutex_unlock(&g_shot_lock);
        return -2;
    }

    const time_t now = time(NULL);
    struct tm tmv;
    memset(&tmv, 0, sizeof(tmv));
#ifdef _WIN32
    localtime_s(&tmv, &now);
#else
    localtime_r(&now, &tmv);
#endif
    char stem[64];
    strftime(stem, sizeof(stem), "xemu-%Y-%m-%d-%H-%M-%S", &tmv);
    char path[2048];
    char name[256];
    snprintf(name, sizeof(name), "%s.png", stem);
    join_path(path, sizeof(path), g_screenshot_dir, name);
    for (int suffix = 1; file_exists(path) && suffix < 1000; suffix++) {
        snprintf(name, sizeof(name), "%s-%d.png", stem, suffix);
        join_path(path, sizeof(path), g_screenshot_dir, name);
    }
    if (strlen(path) >= 512 || file_exists(path)) {
        pthread_mutex_unlock(&g_shot_lock);
        return -2;
    }
    snprintf(g_shot_path, sizeof(g_shot_path), "%s", path);
    snprintf(g_shot_name, sizeof(g_shot_name), "%s", name);
    g_shot_deadline_ns = mono_ns() + 5000000000ull;
    g_shot_pending = true;
    g_capture_owner = HOST_CAPTURE_SCREENSHOT;
    hle_present_shot_game(g_shot_path);
    pthread_mutex_unlock(&g_shot_lock);
    nc_log("xgrid-xbased", "screenshot: %s", path);
    return 0;
}

/* Polls the presenter's single picture capture. Screenshots and FRAME HASH
 * share xbased's capture path, so their control-thread requests are issued
 * one at a time and this loop only collects the result. */
static void screenshot_poll(void)
{
    char path[2048];
    char name[256];
    bool pending;
    pthread_mutex_lock(&g_shot_lock);
    pending = g_shot_pending;
    snprintf(path, sizeof(path), "%s", g_shot_path);
    snprintf(name, sizeof(name), "%s", g_shot_name);
    const uint64_t deadline = g_shot_deadline_ns;
    pthread_mutex_unlock(&g_shot_lock);
    if (!pending) {
        return;
    }

    char why[160] = "";
    const int end = hle_present_shot_end(path, why, sizeof(why));
    if (end > 0) {
        nc_log("xgrid-xbased", "screenshot: saved %s", path);
        xgrid2_event_log(XGRID_EVENT_INFO, "screenshot",
                         "Screenshot Saved: %s", name);
        pthread_mutex_lock(&g_shot_lock);
        g_shot_pending = false;
        if (g_capture_owner == HOST_CAPTURE_SCREENSHOT) {
            g_capture_owner = HOST_CAPTURE_NONE;
        }
        pthread_mutex_unlock(&g_shot_lock);
    } else if (end < 0 || mono_ns() >= deadline) {
        const char *reason = end < 0 && why[0] ? why : "no picture shown in 5 s";
        nc_log("xgrid-xbased", "screenshot: not saved (%s)", reason);
        xgrid2_event_log(XGRID_EVENT_ERROR, "screenshot",
                         "Screenshot failed: %s", reason);
        pthread_mutex_lock(&g_shot_lock);
        g_shot_pending = false;
        if (g_capture_owner == HOST_CAPTURE_SCREENSHOT) {
            g_capture_owner = HOST_CAPTURE_NONE;
        }
        pthread_mutex_unlock(&g_shot_lock);
    }
}

static void frame_hash_service(void)
{
    char path[512];
    uint64_t generation;
    uint64_t deadline;
    pthread_mutex_lock(&g_hash_lock);
    if (!g_hash_requested || !g_hash_issued) {
        pthread_mutex_unlock(&g_hash_lock);
        return;
    }
    snprintf(path, sizeof(path), "%s", g_hash_path);
    generation = g_hash_generation;
    deadline = g_hash_deadline_ns;
    pthread_mutex_unlock(&g_hash_lock);

    char why[160] = "";
    const int end = hle_present_shot_end(path, why, sizeof(why));
    if (end == 0 && mono_ns() < deadline) {
        return;
    }

    uint32_t hash = 0;
    uint32_t width = 0;
    uint32_t height = 0;
    bool ok = false;
    char error[160] = "";
    if (end > 0) {
        ok = xgrid2_frame_hash_bmp_file(path, &hash, &width, &height, error,
                                        sizeof(error));
    } else if (end < 0) {
        snprintf(error, sizeof(error), "%s",
                 why[0] ? why : "the presenter could not capture the frame");
    } else {
        snprintf(error, sizeof(error),
                 "no presented frame was captured in time");
    }
    remove(path);
    if (!ok) {
        nc_log("xgrid-xbased", "frame hash: %s",
               error[0] != '\0' ? error : "failed");
    }

    const uint64_t frame = hle_disp_stats().presented;
    pthread_mutex_lock(&g_shot_lock);
    if (g_capture_owner == HOST_CAPTURE_HASH) {
        g_capture_owner = HOST_CAPTURE_NONE;
    }
    pthread_mutex_unlock(&g_shot_lock);
    pthread_mutex_lock(&g_hash_lock);
    g_hash_ok = ok;
    g_hash_value = hash;
    g_hash_width = width;
    g_hash_height = height;
    g_hash_frame = frame;
    g_hash_requested = false;
    g_hash_issued = false;
    g_hash_done = true;
    g_hash_done_generation = generation;
    pthread_mutex_unlock(&g_hash_lock);
}

/* Synchronous FRAME HASH for the control thread; the main loop does the
 * capture and hashes the pixels inside the core. */
static int frame_hash_request(XGridCoreFrameHash *frame)
{
    if (frame == NULL) {
        return -1;
    }
    memset(frame, 0, sizeof(*frame));
    pthread_mutex_lock(&g_hash_lock);
    if (g_hash_requested || g_hash_issued) {
        pthread_mutex_unlock(&g_hash_lock);
        return -2;
    }
    if (g_state_dir[0] == '\0') {
        pthread_mutex_unlock(&g_hash_lock);
        return -1;
    }
    const uint64_t generation = g_hash_generation + 1u;
    char path[512];
    const int written =
        snprintf(path, sizeof(path), "%s/frame-hash-%llu-%llu.bmp",
                 g_state_dir, (unsigned long long)generation,
                 (unsigned long long)mono_ns());
    if (written <= 0 || (size_t)written >= sizeof(path) || written >= 512) {
        pthread_mutex_unlock(&g_hash_lock);
        return -1;
    }
    g_hash_generation = generation;
    snprintf(g_hash_path, sizeof(g_hash_path), "%s", path);
    g_hash_requested = true;
    g_hash_issued = false;
    g_hash_done = false;
    g_hash_done_generation = 0;
    g_hash_ok = false;
    const uint64_t deadline = mono_ns() + 2000000000ull;
    g_hash_deadline_ns = deadline;
    pthread_mutex_unlock(&g_hash_lock);

    /* Issue the capture once the presenter is not already taking a
     * screenshot, matching the screenshot control-thread path. */
    for (;;) {
        if (mono_ns() >= deadline) {
            pthread_mutex_lock(&g_hash_lock);
            if (g_hash_requested && !g_hash_issued) {
                g_hash_requested = false;
            }
            pthread_mutex_unlock(&g_hash_lock);
            return -1;
        }
        bool issued = false;
        pthread_mutex_lock(&g_shot_lock);
        if (!g_shot_pending && g_capture_owner == HOST_CAPTURE_NONE) {
            hle_present_shot_game(g_hash_path);
            g_capture_owner = HOST_CAPTURE_HASH;
            pthread_mutex_lock(&g_hash_lock);
            g_hash_issued = true;
            pthread_mutex_unlock(&g_hash_lock);
            issued = true;
        }
        pthread_mutex_unlock(&g_shot_lock);
        if (issued) {
            break;
        }
        SDL_Delay(2);
    }

    for (;;) {
        pthread_mutex_lock(&g_hash_lock);
        if (g_hash_done && g_hash_done_generation == generation) {
            const bool ok = g_hash_ok;
            if (ok) {
                frame->hash = g_hash_value;
                frame->width = g_hash_width;
                frame->height = g_hash_height;
                frame->frame_count = g_hash_frame;
            }
            pthread_mutex_unlock(&g_hash_lock);
            return ok ? 0 : -1;
        }
        if (mono_ns() >= deadline) {
            if (g_hash_requested && !g_hash_issued) {
                g_hash_requested = false;
            }
            pthread_mutex_unlock(&g_hash_lock);
            return -1;
        }
        pthread_mutex_unlock(&g_hash_lock);
        SDL_Delay(2);
    }
}

/* ------------------------------------------------ video recording capture */
static bool record_capture_request_cb(const char *path, int quality,
                                      void *context)
{
    (void)context;
    pthread_mutex_lock(&g_shot_lock);
    if (g_shot_pending || g_capture_owner != HOST_CAPTURE_NONE) {
        pthread_mutex_unlock(&g_shot_lock);
        return false;
    }
    hle_present_shot_game_quality(path, quality);
    g_capture_owner = HOST_CAPTURE_RECORD;
    pthread_mutex_unlock(&g_shot_lock);
    return true;
}

static int record_capture_poll_cb(const char *path, char *why,
                                  size_t why_size, void *context)
{
    (void)context;
    const int end = hle_present_shot_end(path, why, why_size);
    if (end != 0) {
        pthread_mutex_lock(&g_shot_lock);
        if (g_capture_owner == HOST_CAPTURE_RECORD) {
            g_capture_owner = HOST_CAPTURE_NONE;
        }
        pthread_mutex_unlock(&g_shot_lock);
    }
    return end;
}

static void record_capture_release_cb(void *context)
{
    (void)context;
    pthread_mutex_lock(&g_shot_lock);
    if (g_capture_owner == HOST_CAPTURE_RECORD) {
        g_capture_owner = HOST_CAPTURE_NONE;
    }
    pthread_mutex_unlock(&g_shot_lock);
}

static void record_audio_start_cb(const char *path, void *context)
{
    (void)context;
    nc_audio_record_start(path);
}

static void record_audio_stop_cb(void *context)
{
    (void)context;
    nc_audio_record_stop();
}

static void record_host_configure(void)
{
    const Xgrid2RecordCaptureOps ops = {
        .request = record_capture_request_cb,
        .poll = record_capture_poll_cb,
        .release = record_capture_release_cb,
        .audio_start = record_audio_start_cb,
        .audio_stop = record_audio_stop_cb,
    };
    xgrid2_record_configure(&ops, NULL);
}

/* ---------------------------------------------------------- live picture */
static void filter_apply_style(const Xgrid2PresentFilter *mapped)
{
    g_base_upscale = mapped->base_upscale;
    g_crt_kind = mapped->crt_kind;
    g_crt_mask = mapped->crt_mask;
    memcpy(g_crt_look, mapped->crt_look, sizeof(g_crt_look));
    hle_present_set_crt(g_crt_kind);
    hle_present_set_crt_mask(g_crt_mask);
    hle_present_set_crt_look(g_crt_look);
}

static void apply_display_pending(void)
{
    HostDisplayPending p;
    pthread_mutex_lock(&g_display_lock);
    p = g_display_pending;
    memset(&g_display_pending, 0, sizeof(g_display_pending));
    g_display_pending.fxaa = -1;
    g_display_pending.down = -1;
    pthread_mutex_unlock(&g_display_lock);
    if (!p.dirty) {
        return;
    }

    if (p.filter_set) {
        Xgrid2PresentFilter mapped;
        if (xgrid2_filter_map(p.filter_id, &mapped)) {
            filter_apply_style(&mapped);
        }
    }
    if (p.geometry_set) {
        g_integer_scale = p.integer_scale != 0;
        nc_present_set_overscan(p.overscan);
    }
    if (p.crop_set) {
        nc_present_set_crop(p.crop[0], p.crop[1], p.crop[2], p.crop[3]);
    }
    if (p.aspect_set) {
        int aspect = p.aspect;
        bool center = p.fit == 1 && aspect != NC_ASPECT_STRETCH;
        if (p.fit == 2) {
            aspect = NC_ASPECT_STRETCH;
            center = false;
        }
        nc_present_set_aspect(aspect);
        nc_present_set_center_fit(center);
    }
    if (p.fxaa >= 0) {
        nc_present_set_fxaa(p.fxaa != 0);
    }
    if (p.down >= 0) {
        nc_present_set_down(p.down);
    }
    if (p.anisotropy_set) {
        g_anisotropy_setting = p.anisotropy;
        nc_hle_set_anisotropy(g_anisotropy_setting);
    }
    if (p.filter_set || p.geometry_set) {
        nc_present_set_upscale(g_integer_scale ? NC_UPSCALE_INTEGER : g_base_upscale);
    }
}

static bool resolve_preset_path(const char *path, char *out, size_t out_size,
                                bool *signal)
{
    if (signal != NULL) {
        *signal = false;
    }
    if (path == NULL || path[0] == '\0') {
        return false;
    }
    const char *target = path;
    bool alias_signal = false;
    const char *alias = xgrid2_preset_alias_path(path, &alias_signal);
    if (alias != NULL) {
        target = alias;
        if (signal != NULL) {
            *signal = alias_signal;
        }
    }
    if (file_exists(target)) {
        snprintf(out, out_size, "%s", target);
        return true;
    }
    char candidate[2400];
    join_path(candidate, sizeof(candidate), g_data_dir, "shaders");
    char joined[2400];
    join_path(joined, sizeof(joined), candidate, target);
    if (file_exists(joined)) {
        snprintf(out, out_size, "%s", joined);
        return true;
    }
    join_path(candidate, sizeof(candidate), g_exe_dir, "shaders");
    join_path(joined, sizeof(joined), candidate, target);
    if (file_exists(joined)) {
        snprintf(out, out_size, "%s", joined);
        return true;
    }
    return false;
}

static void preset_apply(void)
{
    char sig[1200] = "";
    char tube[1200] = "";
    if (!g_preset_beam || g_preset_subframes > 1) {
        if (g_preset_signal) {
            snprintf(sig, sizeof(sig), "%s", g_preset_resolved);
        } else {
            snprintf(tube, sizeof(tube), "%s", g_preset_resolved);
        }
    }
    hle_present_set_subframes(
        (uint32_t)(g_preset_subframes > 1 ? g_preset_subframes : 1));
    hle_present_set_presets(sig, tube);
    nc_dev_nv2a_set_lock_max(g_preset_beam ? 8 : 4);
}

static void preset_set_resolved(const char *resolved, bool signal)
{
    snprintf(g_preset_resolved, sizeof(g_preset_resolved), "%s",
             resolved != NULL ? resolved : "");
    g_preset_signal = signal;
    g_preset_beam = !signal && xgrid2_preset_is_beam(g_preset_resolved);
    g_preset_subframes = 1;
    g_preset_beam_bad_ns = 0;
    g_preset_beam_told = false;
    preset_apply();
}

static void preset_poll_pending(void)
{
    pthread_mutex_lock(&g_preset_lock);
    const bool pending = g_preset_pending;
    const bool signal = g_preset_pending_signal;
    char path[2400];
    if (pending) {
        snprintf(path, sizeof(path), "%s", g_preset_pending_path);
        g_preset_pending = false;
    }
    pthread_mutex_unlock(&g_preset_lock);
    if (pending) {
        preset_set_resolved(path, signal);
    }
}

static void preset_tick(void)
{
    char why[300] = "";
    uint32_t seq = 0;
    const int state = hle_present_presets_state(why, sizeof(why), &seq);
    if (seq != g_preset_state_seq) {
        g_preset_state_seq = seq;
        if (state < 0 && why[0] != '\0') {
            xgrid2_event_log(XGRID_EVENT_ERROR, "present",
                             "Shader preset failed: %s", why);
        }
    }
    if (!g_preset_beam) {
        return;
    }
    const int speed = atomic_load(&g_speed_cur);
    if (speed != 1) {
        if (g_preset_subframes > 1) {
            g_preset_subframes = 1;
            g_preset_beam_bad_ns = 0;
            preset_apply();
        }
        return;
    }
    const unsigned refreshes = nc_dev_nv2a_vblank_refreshes();
    const int subframes = xgrid2_preset_subframe_count(
        true, speed, refreshes);
    const uint64_t now = mono_ns();
    if (subframes > 1) {
        g_preset_beam_bad_ns = 0;
        if (g_preset_subframes != subframes) {
            g_preset_subframes = subframes;
            nc_log("xgrid-xbased",
                   "CRT beam simulator: %d refreshes a frame", subframes);
            preset_apply();
        }
        return;
    }
    if (g_preset_beam_bad_ns == 0) {
        g_preset_beam_bad_ns = now;
    }
    const uint64_t wait_ns =
        g_preset_subframes > 1 ? 1500000000ull : 4000000000ull;
    if (now - g_preset_beam_bad_ns < wait_ns) {
        return;
    }
    if (g_preset_subframes > 1) {
        g_preset_subframes = 1;
        preset_apply();
    }
    if (!g_preset_beam_told) {
        g_preset_beam_told = true;
        nc_log("xgrid-xbased",
               "CRT beam simulator: off, the vblank keeps to %u of the display's refreshes "
               "(needs 2-8: a multiple of 60 Hz from 120 to 480 Hz for 60 Hz games, no G-Sync or FreeSync)",
               refreshes);
        xgrid2_event_log(XGRID_EVENT_WARNING, "present",
                         "CRT beam simulator is off: the display refresh does not fit 2-8 subframes");
    }
}

/* ------------------------------------------------------------- settings */
static XGridSettingKey overlay_option_setting_key(int option)
{
    switch (option) {
    case XGRID2_OVERLAY_OPTION_POSITION:
        return XGRID_SETTING_PRESENT_OVERLAY_POSITION;
    case XGRID2_OVERLAY_OPTION_SCALE:
        return XGRID_SETTING_PRESENT_OVERLAY_SCALE;
    case XGRID2_OVERLAY_OPTION_OPACITY:
        return XGRID_SETTING_PRESENT_OVERLAY_OPACITY;
    case XGRID2_OVERLAY_OPTION_DETAIL:
        return XGRID_SETTING_PRESENT_OVERLAY_DETAIL;
    case XGRID2_OVERLAY_OPTION_INTERVAL:
        return XGRID_SETTING_PRESENT_OVERLAY_INTERVAL;
    case XGRID2_OVERLAY_OPTION_MARGIN:
        return XGRID_SETTING_PRESENT_OVERLAY_MARGIN;
    default:
        return XGRID_SETTING__COUNT;
    }
}

static int overlay_setting_option(XGridSettingKey key)
{
    switch (key) {
    case XGRID_SETTING_PRESENT_OVERLAY_POSITION:
        return XGRID2_OVERLAY_OPTION_POSITION;
    case XGRID_SETTING_PRESENT_OVERLAY_SCALE:
        return XGRID2_OVERLAY_OPTION_SCALE;
    case XGRID_SETTING_PRESENT_OVERLAY_OPACITY:
        return XGRID2_OVERLAY_OPTION_OPACITY;
    case XGRID_SETTING_PRESENT_OVERLAY_DETAIL:
        return XGRID2_OVERLAY_OPTION_DETAIL;
    case XGRID_SETTING_PRESENT_OVERLAY_INTERVAL:
        return XGRID2_OVERLAY_OPTION_INTERVAL;
    case XGRID_SETTING_PRESENT_OVERLAY_MARGIN:
        return XGRID2_OVERLAY_OPTION_MARGIN;
    default:
        return -1;
    }
}

static void setting_set_command_int(XGridSettingKey key, int value)
{
    if (xgrid_setting_set(key, value, XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_one(key);
    }
}

static void setting_set_command_string(XGridStringSettingKey key,
                                       const char *value)
{
    if (xgrid_setting_set_string(key, value, XGRID_SETTING_COMMAND)) {
        xgrid_setting_emit_string_one(key);
    }
}

static void setting_set_base_int(XGridSettingKey key, int value)
{
    (void)xgrid_setting_set(key, value, XGRID_SETTING_TOML);
}

static void setting_set_base_string(XGridStringSettingKey key,
                                    const char *value)
{
    (void)xgrid_setting_set_string(key, value, XGRID_SETTING_TOML);
}

static void config_seed_launch_environment(const Xgrid2CliOptions *cli,
                                           int filter_id,
                                           const int color_vals[4],
                                           const int crop_vals[4],
                                           bool overscan_set, int overscan_val,
                                           bool anisotropy_set,
                                           int anisotropy_val,
                                           int present_mode_val)
{
    int base_filter = filter_id;
    if (base_filter < 0) {
        if (cli->upscale != NULL && !strcmp(cli->upscale, "nearest")) {
            base_filter = XGRID_FILTER_NEAREST;
        } else if (cli->upscale != NULL && !strcmp(cli->upscale, "fsr")) {
            base_filter = XGRID_FILTER_FSR;
        } else {
            base_filter = XGRID_FILTER_BILINEAR;
        }
    }
    setting_set_base_int(XGRID_SETTING_PRESENT_FILTER, base_filter);
    setting_set_base_int(XGRID_SETTING_PRESENT_FPS_LIMIT,
                         XGRID2_FRAME_LIMIT_AUTO);
    setting_set_base_int(XGRID_SETTING_PRESENT_FRAME_SKIP, 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_FPS_OVERLAY, 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY, 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_INPUT_OVERLAY, 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_STATS_OVERLAY, 0);
    setting_set_base_int(
        XGRID_SETTING_PRESENT_INTEGER_SCALE,
        cli->upscale != NULL && !strcmp(cli->upscale, "integer") ? 1 : 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERSCAN,
                         overscan_set ? overscan_val : 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_BRIGHTNESS, color_vals[0]);
    setting_set_base_int(XGRID_SETTING_PRESENT_CONTRAST, color_vals[1]);
    setting_set_base_int(XGRID_SETTING_PRESENT_SATURATION, color_vals[2]);
    setting_set_base_int(XGRID_SETTING_PRESENT_GAMMA, color_vals[3]);
    const char *sink_name = getenv("XGRID_DISPLAY_SHM");
    setting_set_base_int(XGRID_SETTING_PRESENT_SINK_MODE,
                         sink_name != NULL && sink_name[0] != '\0' ? 1 : 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_MODE, present_mode_val);
    setting_set_base_int(XGRID_SETTING_PRESENT_HDR,
                         cli->hdr_mode != 0 ? 1 : 0);
    setting_set_base_int(XGRID_SETTING_PRESENT_HDR_MODE, cli->hdr_mode);
    setting_set_base_int(XGRID_SETTING_PRESENT_PAPER_WHITE, cli->paper_white);
    setting_set_base_int(XGRID_SETTING_PRESENT_PEAK_WHITE, cli->peak_white);
    setting_set_base_int(XGRID_SETTING_PRESENT_TONE_MAP, cli->tone_map);
    Xgrid2OverlayOptions options;
    xgrid2_overlay_options_init(&options);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_POSITION,
                         options.position);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_SCALE,
                         options.scale);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_OPACITY,
                         options.opacity);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_DETAIL,
                         options.detail);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_INTERVAL,
                         options.interval_ms);
    setting_set_base_int(XGRID_SETTING_PRESENT_OVERLAY_MARGIN,
                         options.margin);
    setting_set_base_int(XGRID_SETTING_PRESENT_CROP_LEFT, crop_vals[0]);
    setting_set_base_int(XGRID_SETTING_PRESENT_CROP_RIGHT, crop_vals[1]);
    setting_set_base_int(XGRID_SETTING_PRESENT_CROP_TOP, crop_vals[2]);
    setting_set_base_int(XGRID_SETTING_PRESENT_CROP_BOTTOM, crop_vals[3]);
    setting_set_base_int(XGRID_SETTING_PRESENT_ANISOTROPY,
                         anisotropy_set ? anisotropy_val : 0);
    int fxaa_value = cli->fxaa != NULL ? (atoi(cli->fxaa) != 0) : 0;
    setting_set_base_int(XGRID_SETTING_PRESENT_FXAA, fxaa_value);
    int downsample_value = cli->downsample != NULL ? atoi(cli->downsample) : 0;
    if (downsample_value != 0 && downsample_value != 1 &&
        downsample_value != 2 && downsample_value != 4) {
        downsample_value = 0;
    }
    setting_set_base_int(XGRID_SETTING_PRESENT_DOWNSAMPLE, downsample_value);
    setting_set_base_string(XGRID_STRING_SETTING_PRESENT_PRESET,
                            cli->preset != NULL ? cli->preset : "");
    setting_set_base_string(XGRID_STRING_SETTING_PRESET_PARAMS,
                            cli->preset_params != NULL ? cli->preset_params
                                                       : "");
}

static void config_apply_pacing_overlays(void)
{
    int values[XGRID_SETTING__COUNT];
    xgrid_setting_snapshot(values);
    atomic_store(&g_frame_rate_limit, values[XGRID_SETTING_PRESENT_FPS_LIMIT]);
    atomic_store(&g_frame_skip,
                 values[XGRID_SETTING_PRESENT_FRAME_SKIP] != 0 ? 1 : 0);
    atomic_store(&g_overlay_fps,
                 values[XGRID_SETTING_PRESENT_FPS_OVERLAY] != 0 ? 1 : 0);
    atomic_store(&g_overlay_diagnostics,
                 values[XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY] != 0 ? 1 : 0);
    atomic_store(&g_overlay_stats,
                 values[XGRID_SETTING_PRESENT_STATS_OVERLAY] != 0 ? 1 : 0);
    atomic_store(&g_overlay_input,
                 values[XGRID_SETTING_PRESENT_INPUT_OVERLAY] != 0 ? 1 : 0);
    Xgrid2OverlayOptions options;
    xgrid2_overlay_options_init(&options);
    options.position = values[XGRID_SETTING_PRESENT_OVERLAY_POSITION];
    options.scale = values[XGRID_SETTING_PRESENT_OVERLAY_SCALE];
    options.opacity = values[XGRID_SETTING_PRESENT_OVERLAY_OPACITY];
    options.detail = values[XGRID_SETTING_PRESENT_OVERLAY_DETAIL];
    options.interval_ms = values[XGRID_SETTING_PRESENT_OVERLAY_INTERVAL];
    options.margin = values[XGRID_SETTING_PRESENT_OVERLAY_MARGIN];
    overlay_store_options(&options);
}

static void config_apply_int_key(XGridSettingKey key)
{
    int values[XGRID_SETTING__COUNT];
    xgrid_setting_snapshot(values);
    switch (key) {
    case XGRID_SETTING_PRESENT_FILTER: {
        Xgrid2PresentFilter mapped;
        if (xgrid2_filter_map(values[key], &mapped)) {
            pthread_mutex_lock(&g_display_lock);
            g_display_pending.filter_set = true;
            g_display_pending.filter_id = values[key];
            g_display_pending.dirty = true;
            pthread_mutex_unlock(&g_display_lock);
        }
        break;
    }
    case XGRID_SETTING_PRESENT_FPS_LIMIT:
        atomic_store(&g_frame_rate_limit, values[key]);
        break;
    case XGRID_SETTING_PRESENT_FRAME_SKIP:
        atomic_store(&g_frame_skip, values[key] != 0 ? 1 : 0);
        break;
    case XGRID_SETTING_PRESENT_FPS_OVERLAY:
        atomic_store(&g_overlay_fps, values[key] != 0 ? 1 : 0);
        break;
    case XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY:
        atomic_store(&g_overlay_diagnostics, values[key] != 0 ? 1 : 0);
        break;
    case XGRID_SETTING_PRESENT_INPUT_OVERLAY:
        atomic_store(&g_overlay_input, values[key] != 0 ? 1 : 0);
        break;
    case XGRID_SETTING_PRESENT_STATS_OVERLAY:
        atomic_store(&g_overlay_stats, values[key] != 0 ? 1 : 0);
        break;
    case XGRID_SETTING_PRESENT_INTEGER_SCALE:
    case XGRID_SETTING_PRESENT_OVERSCAN:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.geometry_set = true;
        g_display_pending.integer_scale =
            values[XGRID_SETTING_PRESENT_INTEGER_SCALE] != 0 ? 1 : 0;
        g_display_pending.overscan = values[XGRID_SETTING_PRESENT_OVERSCAN];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_SETTING_PRESENT_BRIGHTNESS:
    case XGRID_SETTING_PRESENT_CONTRAST:
    case XGRID_SETTING_PRESENT_SATURATION:
    case XGRID_SETTING_PRESENT_GAMMA: {
        HleCalib calib = {
            .limited = 0,
            .bright = values[XGRID_SETTING_PRESENT_BRIGHTNESS],
            .contrast = values[XGRID_SETTING_PRESENT_CONTRAST],
            .sat = values[XGRID_SETTING_PRESENT_SATURATION],
            .gamma = values[XGRID_SETTING_PRESENT_GAMMA],
        };
        hle_present_set_calib(&calib);
        break;
    }
    case XGRID_SETTING_PRESENT_MODE:
        hle_present_set_present_mode(values[key]);
        break;
    case XGRID_SETTING_PRESENT_HDR:
    case XGRID_SETTING_PRESENT_HDR_MODE:
    case XGRID_SETTING_PRESENT_PAPER_WHITE:
    case XGRID_SETTING_PRESENT_PEAK_WHITE:
    case XGRID_SETTING_PRESENT_TONE_MAP: {
        const int hdr_mode = values[XGRID_SETTING_PRESENT_HDR] != 0
                                 ? values[XGRID_SETTING_PRESENT_HDR_MODE]
                                 : 0;
        hle_present_set_hdr(hdr_mode,
                            values[XGRID_SETTING_PRESENT_PAPER_WHITE],
                            values[XGRID_SETTING_PRESENT_PEAK_WHITE],
                            values[XGRID_SETTING_PRESENT_TONE_MAP]);
        break;
    }
    case XGRID_SETTING_PRESENT_OVERLAY_POSITION:
    case XGRID_SETTING_PRESENT_OVERLAY_SCALE:
    case XGRID_SETTING_PRESENT_OVERLAY_OPACITY:
    case XGRID_SETTING_PRESENT_OVERLAY_DETAIL:
    case XGRID_SETTING_PRESENT_OVERLAY_INTERVAL:
    case XGRID_SETTING_PRESENT_OVERLAY_MARGIN: {
        const int option = overlay_setting_option(key);
        if (option >= 0) {
            overlay_set_option(option, values[key]);
        }
        break;
    }
    case XGRID_SETTING_PRESENT_CROP_LEFT:
    case XGRID_SETTING_PRESENT_CROP_RIGHT:
    case XGRID_SETTING_PRESENT_CROP_TOP:
    case XGRID_SETTING_PRESENT_CROP_BOTTOM:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.crop_set = true;
        g_display_pending.crop[0] = values[XGRID_SETTING_PRESENT_CROP_LEFT];
        g_display_pending.crop[1] = values[XGRID_SETTING_PRESENT_CROP_RIGHT];
        g_display_pending.crop[2] = values[XGRID_SETTING_PRESENT_CROP_TOP];
        g_display_pending.crop[3] = values[XGRID_SETTING_PRESENT_CROP_BOTTOM];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_SETTING_PRESENT_ANISOTROPY:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.anisotropy_set = true;
        g_display_pending.anisotropy = values[key];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_SETTING_PRESENT_FXAA:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.fxaa = values[key] != 0 ? 1 : 0;
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_SETTING_PRESENT_DOWNSAMPLE:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.down = values[key];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_SETTING_PRESENT_SINK_MODE:
    default:
        break;
    }
}

static void config_apply_string_key(XGridStringSettingKey key)
{
    char value[XGRID_PRESET_PARAMS_MAX] = "";
    (void)xgrid_setting_get_string(key, value, sizeof(value), NULL);
    if (key == XGRID_STRING_SETTING_PRESENT_PRESET) {
        char resolved[2400] = "";
        bool signal = false;
        if (value[0] != '\0') {
            if (!resolve_preset_path(value, resolved, sizeof(resolved),
                                     &signal)) {
                resolved[0] = '\0';
                signal = false;
            }
        }
        pthread_mutex_lock(&g_preset_lock);
        snprintf(g_preset_pending_path, sizeof(g_preset_pending_path), "%s",
                 resolved);
        g_preset_pending_signal = signal;
        g_preset_pending = true;
        pthread_mutex_unlock(&g_preset_lock);
        snprintf(g_preset_path, sizeof(g_preset_path), "%s", value);
    } else if (key == XGRID_STRING_SETTING_PRESET_PARAMS) {
        hle_present_set_preset_params(NULL, value);
        snprintf(g_preset_params, sizeof(g_preset_params), "%s", value);
    }
}

static void config_apply_all_keys(void)
{
    for (int i = 0; i < (int)XGRID_SETTING__COUNT; i++) {
        config_apply_int_key((XGridSettingKey)i);
    }
    for (int i = 0; i < (int)XGRID_STRING_SETTING__COUNT; i++) {
        config_apply_string_key((XGridStringSettingKey)i);
    }
}

/* -------------------------------------------------------------- save state */
typedef enum Xgrid2SnapshotOp {
    XGRID2_SNAPSHOT_OP_NONE = 0,
    XGRID2_SNAPSHOT_OP_REFRESH,
    XGRID2_SNAPSHOT_OP_SAVE,
    XGRID2_SNAPSHOT_OP_LOAD,
    XGRID2_SNAPSHOT_OP_DELETE,
} Xgrid2SnapshotOp;

static pthread_mutex_t g_snapshot_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t g_snapshot_cv = PTHREAD_COND_INITIALIZER;
/* Serializes a snapshot save's machine hold with a live disc change. */
static pthread_mutex_t g_guest_ops_lock = PTHREAD_MUTEX_INITIALIZER;
static int g_snapshot_status = XGRID_SNAPSHOT_IDLE;
static char g_snapshot_error[512];
static Xgrid2Snapshot *g_snapshot_items;
static size_t g_snapshot_count;
static bool g_snapshot_busy;
static bool g_snapshot_shutdown;
static bool g_snapshot_worker_started;
static pthread_t g_snapshot_worker;
static Xgrid2SnapshotOp g_snapshot_op = XGRID2_SNAPSHOT_OP_NONE;
static char g_snapshot_op_name[300];

/* LOAD hand-off between the snapshot worker and the main thread. */
static bool g_snapshot_reload_requested;
static char g_snapshot_reload_request_path[2048];
static bool g_snapshot_reload_result_ready;
static bool g_snapshot_reload_result_ok;
static char g_snapshot_reload_result_error[512];

static int snapshot_get_status(void)
{
    pthread_mutex_lock(&g_snapshot_lock);
    const int status = g_snapshot_status;
    pthread_mutex_unlock(&g_snapshot_lock);
    return status;
}

static bool snapshot_is_busy(void)
{
    pthread_mutex_lock(&g_snapshot_lock);
    const bool busy = g_snapshot_busy || g_snapshot_op != XGRID2_SNAPSHOT_OP_NONE;
    pthread_mutex_unlock(&g_snapshot_lock);
    return busy;
}

static int snapshot_get_count(void)
{
    pthread_mutex_lock(&g_snapshot_lock);
    const size_t count = g_snapshot_count;
    pthread_mutex_unlock(&g_snapshot_lock);
    return count > (size_t)INT_MAX ? INT_MAX : (int)count;
}

static char *snapshot_dup_error(void)
{
    pthread_mutex_lock(&g_snapshot_lock);
    char *copy = strdup(g_snapshot_error);
    pthread_mutex_unlock(&g_snapshot_lock);
    return copy;
}

static char *snapshot_dup_name(int index)
{
    char *copy = NULL;
    pthread_mutex_lock(&g_snapshot_lock);
    if (index >= 0 && (size_t)index < g_snapshot_count) {
        copy = strdup(g_snapshot_items[index].name);
    }
    pthread_mutex_unlock(&g_snapshot_lock);
    return copy;
}

static int snapshot_get_size(int index)
{
    pthread_mutex_lock(&g_snapshot_lock);
    long long size = -1;
    if (index >= 0 && (size_t)index < g_snapshot_count) {
        size = g_snapshot_items[index].size;
    }
    pthread_mutex_unlock(&g_snapshot_lock);
    if (size < 0) {
        return -1;
    }
    return size > INT_MAX ? INT_MAX : (int)size;
}

static int snapshot_request(Xgrid2SnapshotOp op, const char *name)
{
    const int state = atomic_load(&g_core_state);
    if (op == XGRID2_SNAPSHOT_OP_REFRESH) {
        if (state < 0) {
            return -1;
        }
    } else if (state != 1) {
        return -1;
    }
    if (op != XGRID2_SNAPSHOT_OP_REFRESH && op != XGRID2_SNAPSHOT_OP_SAVE &&
        op != XGRID2_SNAPSHOT_OP_LOAD && op != XGRID2_SNAPSHOT_OP_DELETE) {
        return -2;
    }
    if (op != XGRID2_SNAPSHOT_OP_REFRESH &&
        (name == NULL || !xgrid2_snapshot_name_valid(name))) {
        return -2;
    }
    if (!g_snapshot_worker_started) {
        return -1;
    }

    pthread_mutex_lock(&g_snapshot_lock);
    if (g_snapshot_shutdown) {
        pthread_mutex_unlock(&g_snapshot_lock);
        return -1;
    }
    if (g_snapshot_busy || g_snapshot_op != XGRID2_SNAPSHOT_OP_NONE) {
        pthread_mutex_unlock(&g_snapshot_lock);
        return -3;
    }
    g_snapshot_busy = true;
    g_snapshot_status = XGRID_SNAPSHOT_PENDING;
    g_snapshot_error[0] = '\0';
    g_snapshot_op = op;
    if (op == XGRID2_SNAPSHOT_OP_REFRESH || name == NULL) {
        g_snapshot_op_name[0] = '\0';
    } else {
        snprintf(g_snapshot_op_name, sizeof(g_snapshot_op_name), "%s", name);
    }
    pthread_cond_broadcast(&g_snapshot_cv);
    pthread_mutex_unlock(&g_snapshot_lock);
    return 0;
}

static bool snapshot_do_refresh(char *err, size_t err_size)
{
    Xgrid2Snapshot *items = NULL;
    size_t count = 0;
    if (xgrid2_snapshot_list(g_state_dir, &items, &count) != 0) {
        snprintf(err, err_size, "Could not list the save states.");
        return false;
    }
    pthread_mutex_lock(&g_snapshot_lock);
    Xgrid2Snapshot *old = g_snapshot_items;
    const size_t old_count = g_snapshot_count;
    g_snapshot_items = items;
    g_snapshot_count = count;
    pthread_mutex_unlock(&g_snapshot_lock);
    xgrid2_snapshot_list_free(old, old_count);
    return true;
}

static bool snapshot_do_save(const char *name, char *err, size_t err_size)
{
    char path[2048];
    if (g_state_dir[0] == '\0' ||
        xgrid2_snapshot_build_path(g_state_dir, name, path, sizeof(path)) != 0) {
        snprintf(err, err_size, "Could not save the state: the name or folder is invalid.");
        return false;
    }
    if (strlen(path) >= 512) {
        snprintf(err, err_size, "Could not save the state: the folder path is too long.");
        return false;
    }
    if (atomic_load(&g_core_state) != 1) {
        snprintf(err, err_size, "Could not save the state: no game is running.");
        return false;
    }
    if (!xgrid2_layout_mkdir_p(g_state_dir, NULL, 0)) {
        snprintf(err, err_size,
                 "Could not save the state: the save-state folder is unavailable.");
        return false;
    }
    const char *reason = nc_state_save_begin(path);
    if (reason == NULL) {
        reason = nc_state_save_finish();
    }
    if (reason != NULL) {
        snprintf(err, err_size, "Could not save the state: %s", reason);
        nc_log("xgrid-xbased", "savestate %s: %s", name, reason);
        return false;
    }
    nc_log("xgrid-xbased", "savestate %s: saved", name);
    return true;
}

static bool snapshot_do_delete(const char *name, char *err, size_t err_size)
{
    char path[2048];
    if (g_state_dir[0] == '\0' ||
        xgrid2_snapshot_build_path(g_state_dir, name, path, sizeof(path)) != 0) {
        snprintf(err, err_size, "Could not delete the state: the name or folder is invalid.");
        return false;
    }
    if (!file_exists(path)) {
        snprintf(err, err_size, "The save state does not exist.");
        return false;
    }
    if (remove(path) != 0) {
        snprintf(err, err_size, "Could not delete the state: %s", strerror(errno));
        return false;
    }
    nc_log("xgrid-xbased", "savestate %s: deleted", name);
    return true;
}

static bool snapshot_do_load(const char *name, char *err, size_t err_size)
{
    char path[2048];
    if (g_state_dir[0] == '\0' ||
        xgrid2_snapshot_build_path(g_state_dir, name, path, sizeof(path)) != 0) {
        snprintf(err, err_size, "Could not load the state: the name or folder is invalid.");
        return false;
    }
    if (strlen(path) >= 512) {
        snprintf(err, err_size, "Could not load the state: the folder path is too long.");
        return false;
    }
    const char *reason = nc_state_compat(path);
    if (reason != NULL) {
        snprintf(err, err_size, "Could not load the state: %s", reason);
        nc_log("xgrid-xbased", "savestate %s: %s", name, reason);
        return false;
    }

    pthread_mutex_lock(&g_snapshot_lock);
    if (g_snapshot_shutdown || atomic_load(&g_quit) ||
        atomic_load(&g_core_state) != 1) {
        pthread_mutex_unlock(&g_snapshot_lock);
        snprintf(err, err_size, "Could not load the state: the game is not running.");
        return false;
    }
    snprintf(g_snapshot_reload_request_path, sizeof(g_snapshot_reload_request_path),
             "%s", path);
    g_snapshot_reload_requested = true;
    g_snapshot_reload_result_ready = false;
    g_snapshot_reload_result_ok = false;
    g_snapshot_reload_result_error[0] = '\0';
    pthread_cond_broadcast(&g_snapshot_cv);
    while (!g_snapshot_reload_result_ready && !g_snapshot_shutdown &&
           !atomic_load(&g_quit)) {
        pthread_cond_wait(&g_snapshot_cv, &g_snapshot_lock);
    }
    const bool ready = g_snapshot_reload_result_ready;
    const bool ok = g_snapshot_reload_result_ok;
    char detail[sizeof(g_snapshot_reload_result_error)];
    snprintf(detail, sizeof(detail), "%s", g_snapshot_reload_result_error);
    g_snapshot_reload_result_ready = false;
    g_snapshot_reload_requested = false;
    pthread_mutex_unlock(&g_snapshot_lock);

    if (!ready) {
        snprintf(err, err_size, "Could not load the state: the emulator is stopping.");
        return false;
    }
    if (!ok) {
        snprintf(err, err_size, "%s", detail[0] ? detail : "Could not load the state.");
        return false;
    }
    nc_log("xgrid-xbased", "savestate %s: loaded", name);
    return true;
}

static bool snapshot_run_op(Xgrid2SnapshotOp op, const char *name,
                            char *err, size_t err_size)
{
    switch (op) {
    case XGRID2_SNAPSHOT_OP_REFRESH:
        return snapshot_do_refresh(err, err_size);
    case XGRID2_SNAPSHOT_OP_SAVE:
        return snapshot_do_save(name, err, err_size);
    case XGRID2_SNAPSHOT_OP_LOAD:
        return snapshot_do_load(name, err, err_size);
    case XGRID2_SNAPSHOT_OP_DELETE:
        return snapshot_do_delete(name, err, err_size);
    case XGRID2_SNAPSHOT_OP_NONE:
    default:
        snprintf(err, err_size, "The save-state request is invalid.");
        return false;
    }
}

static void *snapshot_worker_main(void *arg)
{
    (void)arg;
    for (;;) {
        pthread_mutex_lock(&g_snapshot_lock);
        while (!g_snapshot_shutdown && g_snapshot_op == XGRID2_SNAPSHOT_OP_NONE) {
            pthread_cond_wait(&g_snapshot_cv, &g_snapshot_lock);
        }
        if (g_snapshot_shutdown && g_snapshot_op == XGRID2_SNAPSHOT_OP_NONE) {
            pthread_mutex_unlock(&g_snapshot_lock);
            break;
        }
        const Xgrid2SnapshotOp op = g_snapshot_op;
        char name[sizeof(g_snapshot_op_name)];
        snprintf(name, sizeof(name), "%s", g_snapshot_op_name);
        pthread_mutex_unlock(&g_snapshot_lock);

        char err[512] = "";
        if (op == XGRID2_SNAPSHOT_OP_SAVE) {
            pthread_mutex_lock(&g_guest_ops_lock);
        }
        const bool ok = snapshot_run_op(op, name, err, sizeof(err));
        if (op == XGRID2_SNAPSHOT_OP_SAVE) {
            pthread_mutex_unlock(&g_guest_ops_lock);
        }
        if (!ok && op != XGRID2_SNAPSHOT_OP_REFRESH) {
            xgrid2_event_emit(XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                              XGRID_EVENT_CODE_SNAPSHOT_MISMATCH, "snapshot",
                              XGRID_SNAPSHOT_FAILED, err);
        }

        pthread_mutex_lock(&g_snapshot_lock);
        g_snapshot_status = ok ? XGRID_SNAPSHOT_COMPLETED : XGRID_SNAPSHOT_FAILED;
        snprintf(g_snapshot_error, sizeof(g_snapshot_error), "%s", ok ? "" : err);
        g_snapshot_op = XGRID2_SNAPSHOT_OP_NONE;
        g_snapshot_op_name[0] = '\0';
        g_snapshot_busy = false;
        pthread_cond_broadcast(&g_snapshot_cv);
        pthread_mutex_unlock(&g_snapshot_lock);
    }
    return NULL;
}

static void snapshot_worker_start(void)
{
    if (pthread_create(&g_snapshot_worker, NULL, snapshot_worker_main, NULL) == 0) {
        g_snapshot_worker_started = true;
    } else {
        nc_log("xgrid-xbased", "snapshot worker failed to start");
    }
}

static void snapshot_worker_stop(void)
{
    pthread_mutex_lock(&g_snapshot_lock);
    g_snapshot_shutdown = true;
    if (g_snapshot_op == XGRID2_SNAPSHOT_OP_LOAD) {
        g_snapshot_reload_requested = false;
        g_snapshot_reload_result_ok = false;
        snprintf(g_snapshot_reload_result_error,
                 sizeof(g_snapshot_reload_result_error),
                 "Could not load the state: the emulator is stopping.");
        g_snapshot_reload_result_ready = true;
    }
    pthread_cond_broadcast(&g_snapshot_cv);
    pthread_mutex_unlock(&g_snapshot_lock);
    if (g_snapshot_worker_started) {
        pthread_join(g_snapshot_worker, NULL);
        g_snapshot_worker_started = false;
    }
    pthread_mutex_lock(&g_snapshot_lock);
    Xgrid2Snapshot *old = g_snapshot_items;
    const size_t old_count = g_snapshot_count;
    g_snapshot_items = NULL;
    g_snapshot_count = 0;
    pthread_mutex_unlock(&g_snapshot_lock);
    xgrid2_snapshot_list_free(old, old_count);
}

static bool snapshot_take_reload_request(char *path, size_t path_size)
{
    bool have = false;
    pthread_mutex_lock(&g_snapshot_lock);
    if (g_snapshot_reload_requested) {
        snprintf(path, path_size, "%s", g_snapshot_reload_request_path);
        g_snapshot_reload_requested = false;
        have = true;
    }
    pthread_mutex_unlock(&g_snapshot_lock);
    return have;
}

static void snapshot_complete_reload(bool ok, const char *error)
{
    pthread_mutex_lock(&g_snapshot_lock);
    g_snapshot_reload_result_ok = ok;
    snprintf(g_snapshot_reload_result_error,
             sizeof(g_snapshot_reload_result_error), "%s",
             error != NULL ? error : "");
    g_snapshot_reload_result_ready = true;
    pthread_cond_broadcast(&g_snapshot_cv);
    pthread_mutex_unlock(&g_snapshot_lock);
}

/* ----------------------------------------------------------- guest memory */
/* The run's lifecycle takes the lock too, so a request never reads or writes
 * guest RAM while the VM is being torn down or replaced. */
static pthread_mutex_t g_memory_lock = PTHREAD_MUTEX_INITIALIZER;

static uint32_t memory_size_bytes(void)
{
    pthread_mutex_lock(&g_memory_lock);
    uint32_t size = 0;
    if (atomic_load(&g_core_state) == 1 && g_core.vm.phys != NULL) {
        size = g_core.vm.ram_size;
    }
    pthread_mutex_unlock(&g_memory_lock);
    return size;
}

static int memory_read_bytes(uint32_t address, void *buffer, uint32_t size)
{
    pthread_mutex_lock(&g_memory_lock);
    int status = XGRID2_MEMORY_NOT_READY;
    if (atomic_load(&g_core_state) == 1 && g_core.vm.phys != NULL) {
        status = xgrid2_memory_range_check(g_core.vm.ram_size, address, size,
                                           XGRID2_MEMORY_MAX_TRANSFER);
        if (status == XGRID2_MEMORY_OK) {
            memcpy(buffer, g_core.vm.phys + address, size);
        }
    }
    pthread_mutex_unlock(&g_memory_lock);
    return status;
}

static int memory_write_bytes(uint32_t address, const void *buffer, uint32_t size)
{
    pthread_mutex_lock(&g_memory_lock);
    int status = XGRID2_MEMORY_NOT_READY;
    if (atomic_load(&g_core_state) == 1 && g_core.vm.phys != NULL) {
        status = xgrid2_memory_range_check(g_core.vm.ram_size, address, size,
                                           XGRID2_MEMORY_MAX_TRANSFER);
        if (status == XGRID2_MEMORY_OK) {
            memcpy(g_core.vm.phys + address, buffer, size);
            hle_host_mem_set_dirty(address, size);
        }
    }
    pthread_mutex_unlock(&g_memory_lock);
    return status;
}

static int memory_hash_range(uint32_t address, uint32_t size, uint32_t *hash)
{
    pthread_mutex_lock(&g_memory_lock);
    int status = XGRID2_MEMORY_NOT_READY;
    if (atomic_load(&g_core_state) == 1 && g_core.vm.phys != NULL) {
        status = xgrid2_memory_range_check(g_core.vm.ram_size, address, size, 0);
        if (status == XGRID2_MEMORY_OK) {
            *hash = xgrid2_memory_hash(g_core.vm.phys + address, size);
        }
    }
    pthread_mutex_unlock(&g_memory_lock);
    return status;
}

/* ---------------------------------------------------------------- control */
static void control_reply_error(char **reply)
{
    *reply = strdup("ERR -2\n");
}

static bool control_apply_command(const char *line, char **reply, bool *close_connection)
{
    Xgrid2ControlRequest req;
    if (xgrid2_control_parse_line(line, &req) != 0) {
        control_reply_error(reply);
        *close_connection = false;
        return true;
    }
    if (atomic_load(&g_media_service_only) &&
        req.id != XGRID_CMD_MEDIA_PROBE && req.id != XGRID_CMD_MEDIA_BROWSE) {
        xgrid2_control_request_clear(&req);
        control_reply_error(reply);
        *close_connection = false;
        return true;
    }

    Xgrid2ControlResponse resp = {0};
    XGridCoreStatsEx stats;
    XGridCoreInputInfo input_info;
    XGridCoreFrameHash frame_hash_value;
    char input_error[512];
    char record_error[512];
    char disc_error[512];
    char xmu_text[XGRID2_XMU_PATH_MAX];
    uint32_t memory_hash_value = 0;
    char *owned_json = NULL;
    void *owned_bytes = NULL;
    const int state = atomic_load(&g_core_state);

    switch (req.id) {
    case XGRID_CMD_CONFIG_GET:
        owned_json = xgrid_setting_to_json(NULL);
        if (owned_json == NULL) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_CONFIG_SET: {
        if (req.text == NULL || req.text[0] == '\0') {
            resp.status = -2;
            break;
        }
        XGridSettingKey int_key;
        XGridStringSettingKey string_key;
        const char *string_value = NULL;
        int int_value = 0;
        if (xgrid_setting_parse(req.text, &int_key, &int_value)) {
            setting_set_command_int(int_key, int_value);
            config_apply_int_key(int_key);
            break;
        }
        if (!xgrid_setting_parse_string(req.text, &string_key,
                                        &string_value)) {
            resp.status = -2;
            break;
        }
        if (string_key == XGRID_STRING_SETTING_PRESENT_PRESET &&
            string_value[0] != '\0') {
            char resolved[2400];
            bool signal = false;
            if (!resolve_preset_path(string_value, resolved,
                                     sizeof(resolved), &signal)) {
                resp.status = -2;
                break;
            }
        }
        setting_set_command_string(string_key, string_value);
        config_apply_string_key(string_key);
        break;
    }
    case XGRID_CMD_CONFIG_RESET:
        if (req.text == NULL || req.text[0] == '\0') {
            xgrid_setting_clear_source(XGRID_SETTING_COMMAND);
            xgrid_setting_emit_all();
            for (int i = 0; i < (int)XGRID_STRING_SETTING__COUNT; i++) {
                xgrid_setting_emit_string_one((XGridStringSettingKey)i);
            }
            config_apply_all_keys();
            break;
        }
        {
            XGridSettingKey int_key;
            XGridStringSettingKey string_key;
            if (xgrid_setting_key_from_name(req.text, &int_key)) {
                (void)xgrid_setting_clear(int_key, XGRID_SETTING_COMMAND);
                xgrid_setting_emit_one(int_key);
                config_apply_int_key(int_key);
            } else if (xgrid_string_setting_key_from_name(req.text,
                                                          &string_key)) {
                (void)xgrid_setting_clear_string(string_key,
                                                 XGRID_SETTING_COMMAND);
                xgrid_setting_emit_string_one(string_key);
                config_apply_string_key(string_key);
            } else {
                resp.status = -2;
            }
        }
        break;
    case XGRID_CMD_PING:
        resp.value = XGRID_PROTOCOL_VERSION;
        break;
    case XGRID_CMD_PAUSE:
        if (state != 1) {
            resp.status = -1;
        } else {
            atomic_store(&g_pause_req, req.args[0] != 0);
        }
        break;
    case XGRID_CMD_STEP:
        if (state != 1) {
            resp.status = -1;
        } else if (!atomic_load(&g_pause_req) || !atomic_load(&g_paused_applied)) {
            resp.status = -2;
        } else if (atomic_exchange(&g_step_req, 1)) {
            resp.status = -3;
        }
        break;
    case XGRID_CMD_SPEED_GET:
        resp.value = atomic_load(&g_speed_cur);
        break;
    case XGRID_CMD_SPEED_SET:
        if (req.args[0] < 1 || req.args[0] > 8) {
            resp.status = -2;
        } else if (state != 1) {
            resp.status = -1;
        } else {
            atomic_store(&g_speed_req, req.args[0]);
        }
        break;
    case XGRID_CMD_STOP:
        atomic_store(&g_quit, 1);
        atomic_store(&g_pause_req, 0);
        break;
    case XGRID_CMD_WINDOW_FULLSCREEN:
        atomic_store(&g_fullscreen_req, req.args[0]);
        break;
    case XGRID_CMD_WINDOW_EXCLUSIVE:
        atomic_store(&g_fullscreen_exclusive, req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_SCREENSHOT:
        resp.status = state == 1 ? screenshot_request() : -1;
        break;
    case XGRID_CMD_RECORD_START:
        if (state != 1) {
            resp.status = -1;
        } else if (req.text == NULL || req.text[0] == '\0' || req.argc < 3) {
            resp.status = -2;
        } else if (!xgrid2_record_start(req.text, req.args[0], req.args[1],
                                        req.args[2])) {
            resp.status = -1;
        }
        break;
    case XGRID_CMD_RECORD_STOP:
        xgrid2_record_stop();
        break;
    case XGRID_CMD_RECORD_STATUS:
        resp.value = xgrid2_record_active() ? 1 : 0;
        break;
    case XGRID_CMD_RECORD_ERROR:
        xgrid2_record_error_copy(record_error, sizeof(record_error));
        owned_json = strdup(record_error);
        if (owned_json == NULL) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_RECORD_EXTENSION:
        resp.text = xgrid2_record_extension();
        break;
    case XGRID_CMD_RECORD_ENCODER:
        resp.text = xgrid2_record_encoder();
        break;
    case XGRID_CMD_STATS:
        fill_stats(&stats);
        resp.data = &stats;
        resp.size = sizeof(stats);
        break;
    case XGRID_CMD_STATS_SUBSCRIBE: {
        const int interval = req.args[0];
        atomic_store(&g_stats_interval_ms, interval);
        atomic_store(&g_stats_next_ns, interval > 0 ? mono_ns() + (uint64_t)interval * 1000000ull : 0);
        break;
    }
    case XGRID_CMD_EVENTS: {
        size_t length = 0;
        const uint32_t after = req.argc > 0 ? (uint32_t)req.args[0] : 0u;
        owned_json = xgrid2_events_to_json(after, &length);
        if (!owned_json) {
            resp.status = -1;
        } else {
            resp.data = owned_json;
            resp.size = length;
        }
        break;
    }
    case XGRID_CMD_DIAGNOSTICS:
        owned_json = build_diagnostics_json();
        if (!owned_json) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_AUDIO:
        if (req.argc != 1) {
            resp.status = -2;
            break;
        }
        switch (req.args[0]) {
        case 0:
            resp.text = "sdl";
            break;
        case 1:
            if (req.text == NULL || req.text[0] == '\0') {
                resp.status = -2;
            } else {
                /* The backend is fixed at launch; choices apply next time. */
                resp.value = 1;
            }
            break;
        case 2:
            if (req.text == NULL || req.text[0] == '\0') {
                if (!xgrid2_audio_clear_device(&g_audio, &g_audio_host)) {
                    resp.status = -2;
                } else {
                    resp.value = 1;
                }
            } else if (!xgrid2_audio_set_device(&g_audio, req.text, &g_audio_host)) {
                resp.status = -2;
            } else {
                resp.value = 1;
            }
            break;
        case 3:
            resp.value = xgrid2_audio_reopen(&g_audio_host) ? 0 : -1;
            break;
        case 4: {
            char *end = NULL;
            errno = 0;
            const double volume = req.text != NULL ? strtod(req.text, &end) : 0.0;
            if (req.text == NULL || end == req.text || *end != '\0'
                || errno != 0 || !(volume >= 0.0 && volume <= 1.0)
                || !xgrid2_audio_set_volume(&g_audio_host, (float)volume)) {
                resp.status = -2;
            } else {
                resp.value = 1;
            }
            break;
        }
        default:
            resp.status = -2;
            break;
        }
        break;
    case XGRID_CMD_PRESENT_FXAA:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.fxaa = req.args[0];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_FXAA,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_DOWNSAMPLE:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.down = req.args[0];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_DOWNSAMPLE, req.args[0]);
        break;
    case XGRID_CMD_PRESENT_CROP:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.crop_set = true;
        for (int i = 0; i < 4; i++) {
            g_display_pending.crop[i] = req.args[i];
        }
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_CROP_LEFT,
                                req.args[0]);
        setting_set_command_int(XGRID_SETTING_PRESENT_CROP_RIGHT,
                                req.args[1]);
        setting_set_command_int(XGRID_SETTING_PRESENT_CROP_TOP, req.args[2]);
        setting_set_command_int(XGRID_SETTING_PRESENT_CROP_BOTTOM,
                                req.args[3]);
        break;
    case XGRID_CMD_PRESENT_GEOMETRY:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.geometry_set = true;
        g_display_pending.integer_scale = req.args[0];
        g_display_pending.overscan = req.args[1];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_INTEGER_SCALE,
                                req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_OVERSCAN, req.args[1]);
        break;
    case XGRID_CMD_PRESENT_ASPECT:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.aspect_set = true;
        g_display_pending.aspect = req.args[0];
        g_display_pending.fit = req.args[1];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        break;
    case XGRID_CMD_PRESENT_ANISOTROPY:
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.anisotropy_set = true;
        g_display_pending.anisotropy = req.args[0];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_ANISOTROPY,
                                req.args[0]);
        break;
    case XGRID_CMD_PRESENT_FILTER: {
        Xgrid2PresentFilter mapped;
        if (!xgrid2_filter_map(req.args[0], &mapped)) {
            resp.status = -2;
            break;
        }
        pthread_mutex_lock(&g_display_lock);
        g_display_pending.filter_set = true;
        g_display_pending.filter_id = req.args[0];
        g_display_pending.dirty = true;
        pthread_mutex_unlock(&g_display_lock);
        setting_set_command_int(XGRID_SETTING_PRESENT_FILTER, req.args[0]);
        break;
    }
    case XGRID_CMD_PRESENT_COLOR: {
        const int32_t brightness = req.args[0];
        const int32_t contrast = req.args[1];
        const int32_t saturation = req.args[2];
        const int32_t gamma = req.args[3];
        if (brightness < -100 || brightness > 100 ||
            contrast < -100 || contrast > 100 ||
            saturation < -100 || saturation > 100 ||
            gamma < 50 || gamma > 300) {
            resp.status = -2;
            break;
        }
        HleCalib calib = {
            .limited = 0,
            .bright = brightness,
            .contrast = contrast,
            .sat = saturation,
            .gamma = gamma,
        };
        hle_present_set_calib(&calib);
        setting_set_command_int(XGRID_SETTING_PRESENT_BRIGHTNESS, brightness);
        setting_set_command_int(XGRID_SETTING_PRESENT_CONTRAST, contrast);
        setting_set_command_int(XGRID_SETTING_PRESENT_SATURATION, saturation);
        setting_set_command_int(XGRID_SETTING_PRESENT_GAMMA, gamma);
        break;
    }
    case XGRID_CMD_PRESENT_FPS_OVERLAY:
        atomic_store(&g_overlay_fps, req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_FPS_OVERLAY,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY:
        atomic_store(&g_overlay_diagnostics, req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_DIAGNOSTIC_OVERLAY,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_INPUT_OVERLAY:
        atomic_store(&g_overlay_input, req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_INPUT_OVERLAY,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_STATS_OVERLAY:
        atomic_store(&g_overlay_stats, req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_STATS_OVERLAY,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_OVERLAY: {
        if (req.argc != 2 ||
            !xgrid2_overlay_option_valid(req.args[0], req.args[1])) {
            resp.status = -2;
            break;
        }
        overlay_set_option(req.args[0], req.args[1]);
        XGridSettingKey overlay_key =
            overlay_option_setting_key(req.args[0]);
        if (overlay_key < XGRID_SETTING__COUNT) {
            setting_set_command_int(overlay_key, req.args[1]);
        }
        break;
    }
    case XGRID_CMD_PRESENT_FPS_LIMIT:
        atomic_store(&g_frame_rate_limit, req.args[0]);
        setting_set_command_int(XGRID_SETTING_PRESENT_FPS_LIMIT, req.args[0]);
        break;
    case XGRID_CMD_PRESENT_FRAME_SKIP:
        atomic_store(&g_frame_skip, req.args[0] != 0 ? 1 : 0);
        setting_set_command_int(XGRID_SETTING_PRESENT_FRAME_SKIP,
                                req.args[0] != 0 ? 1 : 0);
        break;
    case XGRID_CMD_PRESENT_PRESET: {
        char resolved[2400];
        bool signal = false;
        if (req.text == NULL || req.text[0] == '\0') {
            resolved[0] = '\0';
        } else if (strlen(req.text) > 511 ||
                   !resolve_preset_path(req.text, resolved, sizeof(resolved),
                                        &signal)) {
            resp.status = -2;
            break;
        }
        pthread_mutex_lock(&g_preset_lock);
        snprintf(g_preset_pending_path, sizeof(g_preset_pending_path), "%s",
                 resolved);
        g_preset_pending_signal = signal;
        g_preset_pending = true;
        pthread_mutex_unlock(&g_preset_lock);
        snprintf(g_preset_path, sizeof(g_preset_path), "%s",
                 req.text != NULL ? req.text : "");
        setting_set_command_string(XGRID_STRING_SETTING_PRESENT_PRESET,
                                   req.text != NULL ? req.text : "");
        break;
    }
    case XGRID_CMD_PRESENT_PRESET_PARAMS: {
        if (req.text != NULL && strlen(req.text) > 4095) {
            resp.status = -2;
            break;
        }
        hle_present_set_preset_params(NULL, req.text != NULL ? req.text : "");
        snprintf(g_preset_params, sizeof(g_preset_params), "%s",
                 req.text != NULL ? req.text : "");
        setting_set_command_string(XGRID_STRING_SETTING_PRESET_PARAMS,
                                   req.text != NULL ? req.text : "");
        break;
    }
    case XGRID_CMD_SNAPSHOT_REFRESH:
        resp.status = snapshot_request(XGRID2_SNAPSHOT_OP_REFRESH, NULL);
        break;
    case XGRID_CMD_SNAPSHOT_STATUS:
        resp.value = snapshot_get_status();
        break;
    case XGRID_CMD_SNAPSHOT_COUNT:
        resp.value = snapshot_get_count();
        break;
    case XGRID_CMD_SNAPSHOT_ERROR:
        owned_json = snapshot_dup_error();
        if (owned_json == NULL) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_SNAPSHOT_NAME:
        owned_json = snapshot_dup_name(req.args[0]);
        if (owned_json == NULL) {
            resp.status = -2;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_SNAPSHOT_SIZE: {
        const int size = snapshot_get_size(req.args[0]);
        if (size < 0) {
            resp.status = -2;
        } else {
            resp.value = size;
        }
        break;
    }
    case XGRID_CMD_SNAPSHOT_SAVE:
        resp.status = snapshot_request(XGRID2_SNAPSHOT_OP_SAVE, req.text);
        break;
    case XGRID_CMD_SNAPSHOT_LOAD:
        resp.status = snapshot_request(XGRID2_SNAPSHOT_OP_LOAD, req.text);
        break;
    case XGRID_CMD_SNAPSHOT_DELETE:
        resp.status = snapshot_request(XGRID2_SNAPSHOT_OP_DELETE, req.text);
        break;
    case XGRID_CMD_DISC_STATUS:
        resp.value = xgrid2_disc_swap_status();
        break;
    case XGRID_CMD_DISC_ERROR:
        if (xgrid2_disc_swap_error(disc_error, sizeof(disc_error)) != 0) {
            resp.status = -1;
        } else {
            resp.text = disc_error;
        }
        break;
    case XGRID_CMD_DISC_LOAD:
        resp.status = state == 1
                          ? xgrid2_disc_swap_request_load(req.text)
                          : -1;
        break;
    case XGRID_CMD_DISC_EJECT:
        resp.status = state == 1 ? xgrid2_disc_swap_request_eject() : -1;
        break;
    case XGRID_CMD_XMU_STATUS:
        resp.value = xgrid2_xmu_status();
        break;
    case XGRID_CMD_XMU_ERROR:
        if (xgrid2_xmu_error(xmu_text, sizeof(xmu_text)) != 0) {
            resp.status = -1;
        } else {
            resp.text = xmu_text;
        }
        break;
    case XGRID_CMD_XMU_ATTACH:
        resp.status = xgrid2_xmu_request_attach(req.args[0], req.args[1],
                                                req.text);
        break;
    case XGRID_CMD_XMU_DETACH:
        resp.status = xgrid2_xmu_request_detach(req.args[0], req.args[1]);
        break;
    case XGRID_CMD_XMU_ATTACHED:
        resp.value = xgrid2_xmu_attached(req.args[0], req.args[1]);
        break;
    case XGRID_CMD_XMU_PATH:
        if (xgrid2_xmu_path(req.args[0], req.args[1], xmu_text,
                            sizeof(xmu_text)) != 0) {
            resp.status = -2;
        } else {
            resp.text = xmu_text;
        }
        break;
    case XGRID_CMD_MEMORY_SIZE:
        resp.value = (int32_t)memory_size_bytes();
        break;
    case XGRID_CMD_MEMORY_READ: {
        const uint32_t address = (uint32_t)req.args[0];
        const uint32_t size = (uint32_t)req.args[1];
        if (size == 0 || size > XGRID2_MEMORY_MAX_TRANSFER) {
            resp.status = XGRID2_MEMORY_BAD_RANGE;
            break;
        }
        uint8_t *buffer = malloc(size);
        if (buffer == NULL) {
            resp.status = XGRID2_MEMORY_NOT_READY;
            break;
        }
        const int status = memory_read_bytes(address, buffer, size);
        if (status != XGRID2_MEMORY_OK) {
            free(buffer);
            resp.status = status;
            break;
        }
        owned_bytes = buffer;
        resp.data = buffer;
        resp.size = size;
        break;
    }
    case XGRID_CMD_MEMORY_WRITE: {
        if (req.data == NULL || req.data_length == 0 ||
            req.data_length > XGRID2_MEMORY_MAX_TRANSFER) {
            resp.status = XGRID2_MEMORY_BAD_RANGE;
            break;
        }
        const int status = memory_write_bytes((uint32_t)req.args[0], req.data,
                                              (uint32_t)req.data_length);
        if (status != XGRID2_MEMORY_OK) {
            resp.status = status;
        }
        break;
    }
    case XGRID_CMD_MEMORY_HASH: {
        const int status = memory_hash_range((uint32_t)req.args[0],
                                             (uint32_t)req.args[1],
                                             &memory_hash_value);
        if (status != XGRID2_MEMORY_OK) {
            resp.status = status;
            break;
        }
        resp.data = &memory_hash_value;
        resp.size = sizeof(memory_hash_value);
        break;
    }
    case XGRID_CMD_CHEAT_CLEAR:
        if (state != 1) {
            resp.status = -1;
            break;
        }
        pthread_mutex_lock(&g_memory_lock);
        if (atomic_load(&g_core_state) == 1) {
            nc_cheats_reset();
        } else {
            resp.status = -1;
        }
        pthread_mutex_unlock(&g_memory_lock);
        break;
    case XGRID_CMD_CHEAT_ADD: {
        const int enabled = req.args[0] != 0;
        const int once = req.args[1] != 0;
        if (state != 1 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -1;
            break;
        }
        pthread_mutex_lock(&g_memory_lock);
        if (atomic_load(&g_core_state) == 1) {
            resp.value = nc_cheat_add(req.text, enabled != 0, once != 0);
        } else {
            resp.status = -1;
        }
        pthread_mutex_unlock(&g_memory_lock);
        break;
    }
    case XGRID_CMD_CHEAT_LINE: {
        if (state != 1 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -1;
            break;
        }
        char error[256] = "";
        pthread_mutex_lock(&g_memory_lock);
        if (atomic_load(&g_core_state) != 1) {
            resp.status = -1;
        } else {
            const int index = req.args[0];
            const int count = (int)nc_cheat_count();
            if (index < 0 || index >= count) {
                snprintf(error, sizeof(error), "no such cheat");
            } else if (index != count - 1) {
                snprintf(error, sizeof(error),
                         "lines must follow the cheat just added");
            } else {
                (void)nc_cheat_line(req.text, error, sizeof(error));
            }
        }
        pthread_mutex_unlock(&g_memory_lock);
        if (resp.status != 0) {
            break;
        }
        owned_json = strdup(error);
        if (owned_json == NULL) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    }
    case XGRID_CMD_CHEAT_SET: {
        if (state != 1) {
            resp.status = -1;
            break;
        }
        const int index = req.args[0];
        const int enabled = req.args[1] != 0;
        pthread_mutex_lock(&g_memory_lock);
        if (atomic_load(&g_core_state) != 1) {
            resp.status = -1;
        } else if (index < 0 || index >= (int)nc_cheat_count()) {
            resp.value = -2;
        } else {
            nc_cheat_set(index, enabled != 0);
            resp.value = 0;
        }
        pthread_mutex_unlock(&g_memory_lock);
        break;
    }
    case XGRID_CMD_MEDIA_PROBE:
    case XGRID_CMD_MEDIA_BROWSE: {
        char *json = req.id == XGRID_CMD_MEDIA_PROBE
                         ? xgrid2_media_probe_path_json(req.text, NULL)
                         : xgrid2_media_browse_path_json(
                               req.text, req.args, req.argc, NULL);
        if (json == NULL) {
            resp.status = -1;
        } else {
            owned_json = json;
            resp.text = json;
        }
        break;
    }
    case XGRID_CMD_INPUT_RECORD_START: {
        if (state != 1 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -1;
            break;
        }
        if (xgrid2_input_record_active() ||
            xgrid2_input_play_state() != XGRID2_INPUT_PLAY_IDLE) {
            resp.status = -2;
            break;
        }
        Xgrid2InputPad seed[XGRID2_INPUT_PADS];
        input_live_pads(seed);
        const uint64_t now = mono_ns();
        if (!xgrid2_input_record_start(
                req.text, atomic_load(&g_title_id), input_state_hash(),
                hle_disp_stats().presented, now, seed)) {
            resp.status = -3;
        }
        break;
    }
    case XGRID_CMD_INPUT_RECORD_STOP:
        xgrid2_input_record_stop(hle_disp_stats().presented, mono_ns());
        break;
    case XGRID_CMD_INPUT_RECORD_STATE:
        resp.value = xgrid2_input_record_active() ? 1 : 0;
        break;
    case XGRID_CMD_INPUT_ERROR:
        xgrid2_input_error_copy(input_error, sizeof(input_error));
        owned_json = strdup(input_error);
        if (owned_json == NULL) {
            resp.status = -1;
        } else {
            resp.text = owned_json;
        }
        break;
    case XGRID_CMD_INPUT_PLAY_START: {
        if (state != 1 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -1;
            break;
        }
        if (xgrid2_input_record_active() ||
            xgrid2_input_play_state() != XGRID2_INPUT_PLAY_IDLE) {
            resp.status = -2;
            break;
        }
        if (!xgrid2_input_play_start(
                req.text, atomic_load(&g_title_id), input_state_hash(),
                hle_disp_stats().presented, mono_ns())) {
            resp.status = -3;
        }
        break;
    }
    case XGRID_CMD_INPUT_PLAY_STOP:
        xgrid2_input_play_stop();
        break;
    case XGRID_CMD_INPUT_PLAY_STATE:
        resp.value = xgrid2_input_play_state();
        break;
    case XGRID_CMD_INPUT_INFO:
        if (state != 1) {
            resp.status = -1;
            break;
        }
        xgrid2_input_info(&input_info, mono_ns());
        resp.data = &input_info;
        resp.size = sizeof(input_info);
        break;
    case XGRID_CMD_INPUT_PLAY_UNTIL: {
        if (req.argc < 2 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -2;
            break;
        }
        if (state != 1) {
            resp.status = -1;
            break;
        }
        if (xgrid2_input_record_active() ||
            xgrid2_input_play_state() != XGRID2_INPUT_PLAY_IDLE) {
            resp.status = -2;
            break;
        }
        const uint64_t stop_frame =
            ((uint64_t)(uint32_t)req.args[0] << 32) |
            (uint64_t)(uint32_t)req.args[1];
        if (!xgrid2_input_play_until(
                req.text, atomic_load(&g_title_id), input_state_hash(),
                hle_disp_stats().presented, mono_ns(), stop_frame)) {
            resp.status = -3;
        }
        break;
    }
    case XGRID_CMD_INPUT_RERECORD_START: {
        if (req.argc < 2 || req.text == NULL || req.text[0] == '\0') {
            resp.status = -2;
            break;
        }
        const char *separator = strchr(req.text, '\n');
        if (separator == NULL || separator == req.text ||
            separator[1] == '\0') {
            resp.status = -2;
            break;
        }
        if (state != 1) {
            resp.status = -1;
            break;
        }
        if (xgrid2_input_record_active() ||
            xgrid2_input_play_state() != XGRID2_INPUT_PLAY_IDLE) {
            resp.status = -2;
            break;
        }
        const uint64_t target_frame =
            ((uint64_t)(uint32_t)req.args[0] << 32) |
            (uint64_t)(uint32_t)req.args[1];
        const size_t old_length = (size_t)(separator - req.text);
        char *old_path = malloc(old_length + 1u);
        char *new_path = strdup(separator + 1);
        bool started = false;
        if (old_path != NULL) {
            memcpy(old_path, req.text, old_length);
            old_path[old_length] = '\0';
        }
        if (old_path != NULL && new_path != NULL && new_path[0] != '\0') {
            started = xgrid2_input_rerecord_start(
                old_path, new_path, target_frame, atomic_load(&g_title_id),
                input_state_hash(), hle_disp_stats().presented, mono_ns());
        }
        free(old_path);
        free(new_path);
        if (!started) {
            resp.status = -3;
        }
        break;
    }
    case XGRID_CMD_FRAME_HASH: {
        if (state != 1) {
            resp.status = -1;
            break;
        }
        const int hash_status = frame_hash_request(&frame_hash_value);
        if (hash_status != 0) {
            resp.status = hash_status;
            break;
        }
        resp.data = &frame_hash_value;
        resp.size = sizeof(frame_hash_value);
        break;
    }
    default:
        resp.status = -2;
        break;
    }

    if (req.quit_connection) {
        resp.status = 0;
    }
    *close_connection = req.quit_connection != 0;
    int format_rc = 0;
    if (xgrid2_control_format_response(&req, &resp, reply) != 0) {
        format_rc = -1;
    }
    free(owned_json);
    free(owned_bytes);
    xgrid2_control_request_clear(&req);
    if (format_rc != 0) {
        control_reply_error(reply);
    }
    return true;
}

static pthread_mutex_t g_control_command_lock = PTHREAD_MUTEX_INITIALIZER;

/* Both the line connection and the HTTP listener dispatch through here so
 * their commands are serialized and share the same media-service gating. */
static bool control_execute_line(const char *line, char **reply,
                                 bool *close_connection)
{
    pthread_mutex_lock(&g_control_command_lock);
    const bool ok = control_apply_command(line, reply, close_connection);
    pthread_mutex_unlock(&g_control_command_lock);
    return ok;
}

static char *control_http_execute(const char *line, void *opaque)
{
    (void)opaque;
    char *reply = NULL;
    bool close_connection = false;
    if (!control_execute_line(line, &reply, &close_connection)) {
        free(reply);
        return NULL;
    }
    return reply;
}

static char *control_server_execute(const char *line, bool *close_connection,
                                    void *opaque)
{
    (void)opaque;
    char *reply = NULL;
    if (!control_execute_line(line, &reply, close_connection)) {
        free(reply);
        return NULL;
    }
    return reply;
}

static bool control_start(void)
{
    const char *path = getenv("XGRID_CONTROL_FILE");
    const char *token = getenv("XGRID_CONTROL_TOKEN");
    if (!path || !path[0] || !token || !token[0]) {
        return false;
    }
    if (!xgrid2_server_start(path, token, control_server_execute, NULL)) {
        nc_log("xgrid-xbased", "control: the line listener could not start");
        return false;
    }
    if (!xgrid2_http_start(path, token, control_http_execute, NULL)) {
        nc_log("xgrid-xbased", "control: the HTTP transport could not start");
    }
    return true;
}

static void control_stop(void)
{
    xgrid2_http_stop();
    xgrid2_server_stop();
}

static void media_service_signal(int signal_number)
{
    (void)signal_number;
    atomic_store(&g_quit, 1);
}

static int media_service_run(void)
{
    const char *path = getenv("XGRID_CONTROL_FILE");
    const char *token = getenv("XGRID_CONTROL_TOKEN");
    if (!path || !path[0] || !token || !token[0]) {
        fprintf(stderr, "xgrid: the media service needs XGRID_CONTROL_FILE and XGRID_CONTROL_TOKEN\n");
        return 1;
    }
    atomic_store(&g_media_service_only, 1);
    if (!control_start()) {
        fprintf(stderr, "xgrid: the media service control channel could not start\n");
        control_stop();
        return 1;
    }
    signal(SIGINT, media_service_signal);
    signal(SIGTERM, media_service_signal);
    fprintf(stderr, "xgrid-core: media service ready\n");
    fflush(stderr);
    while (!atomic_load(&g_quit)) {
#ifdef _WIN32
        Sleep(100);
#else
        usleep(100000);
#endif
    }
    control_stop();
    return 0;
}

/* ------------------------------------------------------------------- core */
static void *core_thread(void *arg)
{
    (void)arg;
    nc_disc_run_thread();
    if (!nc_core_boot(&g_core, g_fd)) {
        nc_log("xgrid-xbased", "core: boot failed: %s", nc_hle_fatal() ? nc_hle_fatal() : "no reason");
        if (!nc_hle_fatal()) {
            nc_hle_set_fatal(NC_FATAL_BOOT, "The game stopped while starting.");
        }
        atomic_store(&g_core_state, -1);
        return NULL;
    }
    atomic_store(&g_core_state, 1);
    nc_core_run(&g_core);
    nc_log("xgrid-xbased", "core: stopped");
    atomic_store(&g_core_state, -1);
    return NULL;
}

static void core_apply_options(const char *load_path, bool relaunch,
                               bool dashboard)
{
    NcOptions opt;
    bool have_mods = false;
    nc_options_init(&opt);
    if (g_cpu_clock_mhz != 0) {
        nc_log("xgrid-xbased", "CPU clock cap: %u MHz (%s)",
               g_cpu_clock_mhz,
               g_cpu_clock_mhz == 733 ? "stock Xbox" : "modded console");
    } else {
        nc_log("xgrid-xbased", "CPU clock cap: off");
    }
    for (int i = 0; i < g_extra_argc; i++) {
        if (!nc_option(&opt, g_extra_args[i])) {
            nc_log("xgrid-xbased", "ignoring unknown option %s", g_extra_args[i]);
        }
        if (strncmp(g_extra_args[i], "mods=", 5) == 0) {
            have_mods = true;
        }
    }
    if (!have_mods && g_mods.manifest_path != NULL && g_mods.manifest_path[0] != '\0') {
        char mod_option[2400];
        const int written = snprintf(mod_option, sizeof(mod_option), "mods=%s", g_mods.manifest_path);
        if (written > 0 && (size_t)written < sizeof(mod_option)) {
            if (!nc_option(&opt, mod_option)) {
                nc_log("xgrid-xbased", "ignoring mods manifest option");
            }
        } else {
            nc_log("xgrid-xbased", "mods manifest path is too long");
        }
    }
    if (!g_have_pads) {
        nc_option(&opt, "pads=f");
    }
    if (g_voice_workers >= 0) {
        char worker_option[32];
        snprintf(worker_option, sizeof(worker_option), "workers=%d", g_voice_workers);
        nc_option(&opt, worker_option);
    }
    const char *audio_device = xgrid2_audio_device(&g_audio);
    if (audio_device[0] != '\0') {
        char device_option[300];
        snprintf(device_option, sizeof(device_option), "audio-device=%s", audio_device);
        nc_option(&opt, device_option);
    }
    if (relaunch) {
        nc_core_set_relaunch(true);
    }
    if (dashboard) {
        nc_core_set_dashboard(true);
    }
    if (load_path != NULL && load_path[0] != '\0') {
        nc_core_set_loadstate(load_path);
    }
    nc_state_set_core_version(g_core_version[0] ? g_core_version : "1.4.10");
    nc_options_apply(&opt);
    bool widescreen = opt.video >= 0 && (opt.video & NC_VIDEO_WIDESCREEN);
    if (opt.profile.video_flags_mask & NC_CONSOLE_FLAG_WIDESCREEN) {
        widescreen = (opt.profile.video_flags & NC_CONSOLE_FLAG_WIDESCREEN) != 0;
    }
    nc_present_set_widescreen(widescreen);
    const char *ram = getenv("NC_RAM_MB");
    g_ram_mb = ram != NULL && atoi(ram) == 128 ? 128 : 64;
}

static int core_open_disc_path_fd(const char *path)
{
    char xbe[2400];
    const char *open_path = nc_fold_xbe_path(path, xbe, sizeof(xbe)) ? xbe : path;
#ifdef _WIN32
    return _open(open_path, _O_RDONLY | _O_BINARY);
#else
    return open(open_path, O_RDONLY);
#endif
}

static int core_open_disc_fd(void)
{
    return core_open_disc_path_fd(g_disc);
}

/* Opens the inserted disc for a new boot when one is in the tray. A dashboard
 * boot has no disc, so *fd_out stays -1 and true is returned. */
static bool core_open_inserted_disc(int *fd_out, char *err, size_t err_size)
{
    *fd_out = -1;
    if (g_disc[0] == '\0') {
        return true;
    }
    const int fd = core_open_disc_fd();
    if (fd < 0) {
        snprintf(err, err_size, "Could not reopen the game image: %s",
                 strerror(errno));
        return false;
    }
    *fd_out = fd;
    return true;
}

/* --------------------------------------------------------------- mods */
static bool mods_disc_read_file(void *opaque, const char *disc_path, uint8_t **data_out, size_t *length_out)
{
    NcDisc *disc = opaque;
    NcDiscFile file;
    if (!nc_disc_find(disc, disc_path, &file) || (file.attr & 0x10) || file.size > XGRID2_MODS_MAX_FILE) {
        return false;
    }
    uint8_t *data = malloc(file.size > 0 ? file.size : 1u);
    if (data == NULL) {
        return false;
    }
    if (file.size > 0 && !nc_disc_read(disc, &file, 0, data, file.size)) {
        free(data);
        return false;
    }
    *data_out = data;
    *length_out = file.size;
    return true;
}

static void mods_prepare_for_disc(const char *disc_path, Xgrid2ModsResult *result)
{
    memset(result, 0, sizeof(*result));
    if (disc_path == NULL || disc_path[0] == '\0' || g_mods_dir[0] == '\0' ||
        !xgrid2_mods_root_ready(g_mods_dir)) {
        return;
    }
    const int fd = core_open_disc_path_fd(disc_path);
    if (fd < 0) {
        nc_log("xgrid-mods", "cannot open the game image to resolve mods");
        return;
    }
    NcDisc probe;
    memset(&probe, 0, sizeof(probe));
    if (!nc_disc_open(&probe, fd)) {
#ifdef _WIN32
        _close(fd);
#else
        close(fd);
#endif
        nc_log("xgrid-mods", "the game image has no readable disc volume; mods skipped");
        return;
    }
    uint8_t *xbe_data = NULL;
    size_t xbe_len = 0;
    if (!mods_disc_read_file(&probe, "default.xbe", &xbe_data, &xbe_len)) {
        nc_log("xgrid-mods", "cannot read default.xbe to resolve mods; mods skipped");
    } else {
        Xgrid2ModsDisc disc = {
            .opaque = &probe,
            .read_file = mods_disc_read_file,
        };
        char error[512] = "";
        if (!xgrid2_mods_prepare(g_mods_dir, g_data_dir, xbe_data, xbe_len,
                                 &disc, result, error, sizeof(error))) {
            nc_log("xgrid-mods", "%s", error);
        }
        free(xbe_data);
    }
    nc_disc_close(&probe);
}

static bool core_launch_run(int fd, const char *load_path, bool relaunch,
                            bool dashboard, char *err, size_t err_size)
{
    pthread_mutex_lock(&g_memory_lock);
    core_apply_options(load_path, relaunch, dashboard);
    atomic_store(&g_core_state, 0);
    atomic_store(&g_paused_applied, 0);
    atomic_store(&g_step_req, 0);
    atomic_store(&g_title_id, 0);
    atomic_store(&g_osd_presented, 0);
    atomic_store(&g_input_hook_last_ns, 0);
    g_run_mode_seen = false;
    g_run_generation++;
    input_reset_runtime();
    present_pace_reset();
    present_stats_reset();
    nc_present_run_reload_reset();
    pthread_mutex_lock(&g_cadence_lock);
    g_cadence_count = 0;
    g_cadence_next = 0;
    g_cadence_last_ns = 0;
    g_cadence_last_presented = 0;
    pthread_mutex_unlock(&g_cadence_lock);
    nc_hle_set_render_scale(g_render_scale);
    nc_hle_set_anisotropy(g_anisotropy_setting);
    nc_audio_set_volume(atomic_load_explicit(&g_audio_volume, memory_order_relaxed));
    nc_io_set_hdd_root(g_hdd);
    xgrid2_disc_probe_init(&g_disc_probe, mono_ns());
    nc_io_set_disc_probe_hook(disc_probe_hook, NULL);
    /* Keep a loaded state paused when the load was requested from a paused
     * machine: the guest stops at the loaded kernel entry before touching
     * RAM, so TAS recordings bound to the snapshot hash match on reload. */
    const bool start_paused = atomic_load(&g_pause_req) != 0;
    nc_pause_set(start_paused);
    nc_audio_set_paused(start_paused);
    atomic_store(&g_paused_applied, start_paused ? 1 : 0);
    nc_speed_set((unsigned)atomic_load(&g_speed_req));

    g_fd = fd;
    nc_core_fault_install(&g_core);
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setstacksize(&attr, 16u << 20);
    const int rc = pthread_create(&g_core_thread, &attr, core_thread, NULL);
    pthread_attr_destroy(&attr);
    if (rc != 0) {
        if (fd >= 0) {
#ifdef _WIN32
            _close(fd);
#else
            close(fd);
#endif
        }
        g_fd = -1;
        nc_io_set_disc_probe_hook(NULL, NULL);
        atomic_store(&g_core_state, -1);
        snprintf(err, err_size, "The game process could not start.");
        pthread_mutex_unlock(&g_memory_lock);
        return false;
    }
    g_core_thread_started = true;
    nc_osd_set_vcpu(g_core_thread);
    pthread_mutex_unlock(&g_memory_lock);
    return true;
}

static void core_teardown_run(const char *why, bool relaunch_handoff)
{
    xgrid2_xmu_wait();
    pthread_mutex_lock(&g_memory_lock);
    if (!g_core_thread_started) {
        pthread_mutex_unlock(&g_memory_lock);
        return;
    }
    xgrid2_input_shutdown(hle_disp_stats().presented, mono_ns());
    nc_core_stop(&g_core, why);
    pthread_join(g_core_thread, NULL);
    g_core_thread_started = false;
    nc_core_end(&g_core, relaunch_handoff);
    nc_io_closes_wait(-1);
    nc_core_left_wait();
    nc_io_set_disc_probe_hook(NULL, NULL);
    pthread_mutex_unlock(&g_memory_lock);
    /* Keep the memory-unit working copies across an in-session relaunch and
     * write them back when the session ends. */
    if (!relaunch_handoff) {
        (void)xgrid2_xmu_sync_all();
    }
}

static bool core_launch_fresh_run(char *err, size_t err_size)
{
    int fd = -1;
    if (!core_open_inserted_disc(&fd, err, err_size)) {
        return false;
    }
    if (!g_run_is_dashboard && fd < 0) {
        snprintf(err, err_size, "No disc is inserted.");
        return false;
    }
    return core_launch_run(fd, NULL, false, g_run_is_dashboard, err,
                           err_size);
}

static bool core_restart_run(const char *load_path, char *err, size_t err_size)
{
    int fd = -1;
    if (!core_open_inserted_disc(&fd, err, err_size)) {
        return false;
    }
    core_teardown_run(load_path != NULL && load_path[0] != '\0'
                          ? "a state to load"
                          : "a restart",
                      false);
    return core_launch_run(fd, load_path, false, fd < 0, err, err_size);
}

static void handle_reload_work(bool *reload_boot)
{
    const int state = atomic_load(&g_core_state);
    if (*reload_boot) {
        if (state == 1) {
            *reload_boot = false;
            input_after_state_load();
            snapshot_complete_reload(true, NULL);
        } else if (state < 0) {
            const char *fatal = nc_hle_fatal();
            char reason[512];
            snprintf(reason, sizeof(reason), "%s",
                     fatal != NULL && fatal[0] != '\0'
                         ? fatal
                         : "The save state could not be loaded.");
            *reload_boot = false;
            core_teardown_run("a state to load", false);
            snapshot_complete_reload(false, reason);
            char recover_err[512];
            if (!core_launch_fresh_run(recover_err, sizeof(recover_err))) {
                nc_log("xgrid-xbased", "state load recovery failed: %s", recover_err);
                xgrid2_event_log(XGRID_EVENT_ERROR, "core", "The core stopped: %s",
                                 recover_err);
                atomic_store(&g_quit, 1);
            }
        }
        return;
    }

    char path[2048];
    if (!snapshot_take_reload_request(path, sizeof(path))) {
        return;
    }
    if (state != 1) {
        snapshot_complete_reload(false,
                                 "Could not load the state: the game is not running.");
        return;
    }
    char err[512];
    if (!core_restart_run(path, err, sizeof(err))) {
        snapshot_complete_reload(false, err);
        return;
    }
    *reload_boot = true;
}

static void disc_swap_failed(const char *message)
{
    const char *text = message != NULL && message[0] != '\0'
                           ? message
                           : "The disc could not be changed.";
    xgrid2_disc_swap_complete(false, text);
    xgrid2_event_emit(XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                      XGRID_EVENT_CODE_DISC_INVALID, "disc",
                      XGRID_DISC_FAILED, text);
}

static void service_disc_swap(void)
{
    if (snapshot_is_busy() || pthread_mutex_trylock(&g_guest_ops_lock) != 0) {
        return;
    }
    char path[XGRID2_DISC_PATH_MAX] = "";
    const int op = xgrid2_disc_swap_take(path, sizeof(path));
    if (op == XGRID2_DISC_OP_NONE) {
        pthread_mutex_unlock(&g_guest_ops_lock);
        return;
    }
    if (atomic_load(&g_core_state) != 1) {
        disc_swap_failed("The game is not running.");
        pthread_mutex_unlock(&g_guest_ops_lock);
        return;
    }
    if (op == XGRID2_DISC_OP_EJECT) {
        char err[512] = "";
        if (!nc_core_disc_swap(&g_core, -1, err, sizeof(err))) {
            disc_swap_failed(err);
        } else {
            g_disc[0] = '\0';
            nc_log("xgrid-xbased", "disc: ejected");
            xgrid2_disc_swap_complete(true, NULL);
        }
        pthread_mutex_unlock(&g_guest_ops_lock);
        return;
    }
    if (op != XGRID2_DISC_OP_LOAD || path[0] == '\0') {
        disc_swap_failed("The disc request is invalid.");
        pthread_mutex_unlock(&g_guest_ops_lock);
        return;
    }
    const int fd = core_open_disc_path_fd(path);
    if (fd < 0) {
        char message[512];
        snprintf(message, sizeof(message), "Could not open the disc image: %s",
                 strerror(errno));
        disc_swap_failed(message);
        pthread_mutex_unlock(&g_guest_ops_lock);
        return;
    }
    Xgrid2ModsResult new_mods;
    mods_prepare_for_disc(path, &new_mods);
    nc_mods_set_manifest(new_mods.manifest_path != NULL
                             ? new_mods.manifest_path
                             : "");
    char err[512] = "";
    if (nc_core_disc_swap(&g_core, fd, err, sizeof(err))) {
        xgrid2_mods_free(&g_mods);
        g_mods = new_mods;
        snprintf(g_disc, sizeof(g_disc), "%s", path);
        nc_log("xgrid-xbased", "disc: changed to %s", g_disc);
        xgrid2_disc_swap_complete(true, NULL);
    } else {
        nc_mods_set_manifest(g_mods.manifest_path != NULL
                                 ? g_mods.manifest_path
                                 : "");
        xgrid2_mods_free(&new_mods);
        disc_swap_failed(err);
    }
    pthread_mutex_unlock(&g_guest_ops_lock);
}

static Xgrid2HostKey host_key_from_scancode(SDL_Scancode scancode)
{
    switch (scancode) {
    case SDL_SCANCODE_F6:
        return XGRID2_HOST_KEY_F6;
    case SDL_SCANCODE_F7:
        return XGRID2_HOST_KEY_F7;
    case SDL_SCANCODE_F8:
        return XGRID2_HOST_KEY_F8;
    case SDL_SCANCODE_F9:
        return XGRID2_HOST_KEY_F9;
    case SDL_SCANCODE_F10:
        return XGRID2_HOST_KEY_F10;
    case SDL_SCANCODE_F11:
        return XGRID2_HOST_KEY_F11;
    case SDL_SCANCODE_SPACE:
        return XGRID2_HOST_KEY_SPACE;
    case SDL_SCANCODE_P:
        return XGRID2_HOST_KEY_P;
    case SDL_SCANCODE_RETURN:
        return XGRID2_HOST_KEY_RETURN;
    default:
        return XGRID2_HOST_KEY_OTHER;
    }
}

static void handle_window_key(const SDL_KeyboardEvent *key, SDL_Window *win)
{
    if (key->scancode == SDL_SCANCODE_ESCAPE) {
        if (key->repeat) {
            return;
        }
        if (g_mouse.held) {
            mouse_capture_release(win);
            return;
        }
        if ((key->mod & SDL_KMOD_CTRL) != 0) {
            atomic_store(&g_quit, 1);
            return;
        }
        if ((SDL_GetWindowFlags(win) & SDL_WINDOW_FULLSCREEN) != 0) {
            atomic_store(&g_fullscreen_req, 2);
        }
        xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                          XGRID_EVENT_CODE_HOST_ESCAPE, "ui", 0,
                          "Escape pressed in the game window");
        return;
    }

    const Xgrid2HostKeyAction action = xgrid2_host_key_action(
        host_key_from_scancode(key->scancode),
        (key->mod & SDL_KMOD_CTRL) != 0,
        (key->mod & SDL_KMOD_ALT) != 0,
        (key->mod & SDL_KMOD_GUI) != 0,
        key->repeat != 0);
    switch (action.action) {
    case XGRID2_HOST_ACTION_SHORTCUT:
        xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                          XGRID_EVENT_CODE_HOST_SHORTCUT, "ui",
                          action.shortcut,
                          "Shell shortcut pressed in the game window");
        break;
    case XGRID2_HOST_ACTION_SCREENSHOT:
        (void)screenshot_request();
        break;
    case XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE:
        atomic_store(&g_fullscreen_req, 0);
        break;
    case XGRID2_HOST_ACTION_SPEED_CYCLE:
        atomic_store(&g_speed_req,
                     xgrid_speed_next_cycle(atomic_load(&g_speed_cur)));
        break;
    default:
        break;
    }
}

/* ------------------------------------------------------------------- main */
static void usage(void)
{
    fprintf(stderr,
            "usage: XGridCore2 [--data-dir DIR] [--screenshot-dir DIR] [--state-dir DIR]\n"
            "                       [--mods-dir DIR] [--texture-packs FILE]\n"
            "                       [--texture-dump-dir DIR]\n"
            "                       [--width W] [--height H] [--fullscreen]\n"
            "                       [--fullscreen-exclusive] [--scale N]\n"
            "                       [--aspect auto|native|4:3|16:9|stretch]\n"
            "                       [--fit scale|center|stretch] [--upscale NAME]\n"
            "                       [--fxaa 0|1] [--downsample 0|1|2|4] [--vsync 0|1]\n"
            "                       [--present-mode auto|vsync|mailbox|immediate|vrr]\n"
            "                       [--hdr-mode off|hdr10|scrg] [--paper-white N]\n"
            "                       [--peak-white N] [--tone-map clip|soft]\n"
            "                       [--filter ID] [--color B C S G] [--crop L R T B]\n"
            "                       [--overscan N] [--anisotropy N] [--preset PATH]\n"
            "                       [--preset-params TEXT] [--vulkan-device NAME]\n"
            "                       [--controller-kinds K,K,K,K] [--cpu-clock off|stock|boost]\n"
            "                       [--media-readahead 0..4] [--volume 0..1]\n"
            "                       [--mu PLAYER:SLOT:PATH] (repeatable; 8 MiB FATX card)\n"
            "                       [--audio-wav PATH] [--audio-device NAME] [--voice-workers N]\n"
            "                       [--dashboard] <disc.iso|.chd|.cci|folder|none>\n"
            "                       [xbased options: scale=2 audio=5.1 ...]\n"
            "       XGridCore2 -media-service (XGRID_CONTROL_FILE/TOKEN in the environment)\n");
}

static int parse_controller_kinds(const char *text)
{
    char copy[128];
    snprintf(copy, sizeof(copy), "%s", text);
    int parsed = 0;
    char *save = NULL;
    for (char *part = strtok_r(copy, ",", &save); part && parsed < 4;
         part = strtok_r(NULL, ",", &save), parsed++) {
        if (!strcmp(part, "gamepad") || !strcmp(part, "controller_s")) {
            g_pad_kind[parsed] = NC_XID_GAMEPAD;
        } else if (!strcmp(part, "steering_wheel")) {
            g_pad_kind[parsed] = NC_XID_WHEEL;
        } else if (!strcmp(part, "light_gun")) {
            g_pad_kind[parsed] = NC_XID_GUN;
        } else if (!strcmp(part, "steel_battalion")) {
            g_pad_kind[parsed] = NC_XID_SBC;
        } else {
            return -1;
        }
        nc_xid_set_kind((unsigned)parsed, g_pad_kind[parsed]);
    }
    return parsed == 4 ? 0 : -1;
}

int main(int argc, char *argv[])
{
#ifndef _WIN32
    signal(SIGPIPE, SIG_IGN);
#endif
#ifdef _WIN32
    xb_aslr_check();
#endif
    Xgrid2CliOptions cli;
    char cli_error[256] = "";
    if (xgrid2_cli_parse(argc, argv, &cli, cli_error, sizeof(cli_error)) != 0) {
        fprintf(stderr, "%s\n",
                cli_error[0] ? cli_error : "invalid command line");
        usage();
        return 2;
    }
    if (cli.help) {
        usage();
        return 0;
    }
    if (cli.media_service) {
        return media_service_run();
    }
    if (!cli.disc && !cli.dashboard) {
        usage();
        return 2;
    }

    const char *disc = cli.disc;
    const bool dashboard_launch = cli.dashboard;
    int width = cli.width, height = cli.height;
    bool fullscreen = cli.fullscreen;
    atomic_store(&g_fullscreen_exclusive, cli.fullscreen_exclusive ? 1 : 0);
    const char *data_opt = cli.data_dir;
    const char *screenshot_opt = cli.screenshot_dir;
    const char *state_opt = cli.state_dir;
    const char *mods_opt = cli.mods_dir;
    const char *texture_packs_opt = cli.texture_packs;
    const char *texture_dump_dir_opt = cli.texture_dump_dir;
    if (texture_packs_opt != NULL) {
#ifdef _WIN32
        _putenv_s("XGRID_TEXTURE_PACKS_FILE", texture_packs_opt);
#else
        setenv("XGRID_TEXTURE_PACKS_FILE", texture_packs_opt, 1);
#endif
    }
    if (texture_dump_dir_opt != NULL) {
#ifdef _WIN32
        _putenv_s("XGRID_TEXTURE_DUMP_DIR", texture_dump_dir_opt);
#else
        setenv("XGRID_TEXTURE_DUMP_DIR", texture_dump_dir_opt, 1);
#endif
    }
    const char *scale_opt = cli.scale;
    const char *aspect = cli.aspect;
    const char *fit = cli.fit;
    const char *upscale = cli.upscale;
    const char *vsync_opt = cli.vsync;
    const char *present_mode_opt = cli.present_mode;
    const char *filter_opt = cli.filter;
    const char *color_opt[4] = { cli.color[0], cli.color[1], cli.color[2], cli.color[3] };
    const char *crop_opt[4] = { cli.crop[0], cli.crop[1], cli.crop[2], cli.crop[3] };
    const char *overscan_opt = cli.overscan;
    const char *anisotropy_opt = cli.anisotropy;
    const char *vulkan_device_opt = cli.vulkan_device;
    const char *controller_kinds_opt = cli.controller_kinds;
    const char *cpu_clock_opt = cli.cpu_clock;
    const char *volume_opt = cli.volume;
    const char *audio_wav_opt = cli.audio_wav;
    const char *audio_device_opt = cli.audio_device;
    const char *voice_workers_opt = cli.voice_workers;

    g_have_pads = cli.have_pads;
    if (cpu_clock_opt != NULL && strcmp(cpu_clock_opt, "stock") == 0) {
        g_cpu_clock_mhz = 733;
    } else if (cpu_clock_opt != NULL && strcmp(cpu_clock_opt, "boost") == 0) {
        g_cpu_clock_mhz = 1400;
    }
    nc_cpu_pace_set_mhz(g_cpu_clock_mhz);
    nc_disc_cache_set_readahead((unsigned)cli.media_readahead);
    for (int i = 0; i < cli.extra_count; i++) {
        if (g_extra_argc >= XGRID2_MAX_EXTRA_OPTIONS) {
            fprintf(stderr, "too many core options\n");
            return 2;
        }
        g_extra_args[g_extra_argc] = strdup(cli.extra[i]);
        if (g_extra_args[g_extra_argc] == NULL) {
            fprintf(stderr, "out of memory\n");
            return 1;
        }
        g_extra_argc++;
    }

    if (controller_kinds_opt != NULL && parse_controller_kinds(controller_kinds_opt) != 0) {
        fprintf(stderr, "unknown controller kind in %s\n", controller_kinds_opt);
        return 2;
    }

    int color_vals[4] = { 0, 0, 0, 100 };
    int crop_vals[4] = { 0, 0, 0, 0 };
    int overscan_val = 0;
    bool overscan_set = false;
    int anisotropy_val = 0;
    bool anisotropy_set = false;
    double volume_val = 1.0;
    int filter_id = -1;
    if (filter_opt != NULL) {
        filter_id = atoi(filter_opt);
        Xgrid2PresentFilter mapped;
        if (!xgrid2_filter_map(filter_id, &mapped)) {
            fprintf(stderr, "unsupported presentation filter %s\n", filter_opt);
            return 2;
        }
    }
    const int vsync_val = vsync_opt != NULL && !strcmp(vsync_opt, "0") ? 0 : 1;
    int present_mode_val = 0;
    if (present_mode_opt != NULL) {
        if (!strcmp(present_mode_opt, "vsync")) {
            present_mode_val = 1;
        } else if (!strcmp(present_mode_opt, "mailbox")) {
            present_mode_val = 2;
        } else if (!strcmp(present_mode_opt, "immediate")) {
            present_mode_val = 3;
        } else if (!strcmp(present_mode_opt, "vrr")) {
            present_mode_val = 4;
        } else if (strcmp(present_mode_opt, "auto")) {
            fprintf(stderr, "invalid --present-mode value\n");
            return 2;
        }
    }
    if (color_opt[0] != NULL) {
        for (int i = 0; i < 4; i++) {
            color_vals[i] = atoi(color_opt[i]);
        }
        if (color_vals[0] < -100 || color_vals[0] > 100 ||
            color_vals[1] < -100 || color_vals[1] > 100 ||
            color_vals[2] < -100 || color_vals[2] > 100 ||
            color_vals[3] < 50 || color_vals[3] > 300) {
            fprintf(stderr, "invalid --color values\n");
            return 2;
        }
    }
    if (crop_opt[0] != NULL) {
        for (int i = 0; i < 4; i++) {
            crop_vals[i] = atoi(crop_opt[i]);
        }
        if (crop_vals[0] < 0 || crop_vals[0] > 96 || crop_vals[1] < 0 || crop_vals[1] > 96 ||
            crop_vals[2] < 0 || crop_vals[2] > 72 || crop_vals[3] < 0 || crop_vals[3] > 72) {
            fprintf(stderr, "invalid --crop values\n");
            return 2;
        }
    }
    if (overscan_opt != NULL) {
        overscan_set = true;
        overscan_val = atoi(overscan_opt);
        if (overscan_val < -20 || overscan_val > 20) {
            fprintf(stderr, "invalid --overscan value\n");
            return 2;
        }
    }
    if (anisotropy_opt != NULL) {
        anisotropy_set = true;
        anisotropy_val = atoi(anisotropy_opt);
        if (anisotropy_val != 0 && anisotropy_val != 2 && anisotropy_val != 4 &&
            anisotropy_val != 8 && anisotropy_val != 16) {
            fprintf(stderr, "invalid --anisotropy value\n");
            return 2;
        }
    }
    if (volume_opt != NULL) {
        volume_val = atof(volume_opt);
        if (!(volume_val >= 0.0 && volume_val <= 1.0)) {
            fprintf(stderr, "invalid --volume value\n");
            return 2;
        }
    }
    if (audio_wav_opt != NULL) {
        if (audio_wav_opt[0] == '\0') {
            fprintf(stderr, "invalid --audio-wav path\n");
            return 2;
        }
        if (getenv("SDL_AUDIODRIVER") == NULL) {
#ifdef _WIN32
            _putenv_s("SDL_AUDIODRIVER", "dummy");
#else
            setenv("SDL_AUDIODRIVER", "dummy", 1);
#endif
        }
        nc_audio_set_wav(audio_wav_opt);
    }
    if (audio_device_opt != NULL) {
        if (!xgrid2_audio_device_valid(audio_device_opt)) {
            fprintf(stderr, "invalid --audio-device value\n");
            return 2;
        }
        xgrid2_audio_init(&g_audio, audio_device_opt);
    }
    if (voice_workers_opt != NULL) {
        char *end = NULL;
        errno = 0;
        const long value = strtol(voice_workers_opt, &end, 10);
        if (errno != 0 || end == voice_workers_opt || *end != '\0' || value < 0 || value > 64) {
            fprintf(stderr, "invalid --voice-workers value\n");
            return 2;
        }
        g_voice_workers = (int)value;
    }
    config_seed_launch_environment(&cli, filter_id, color_vals, crop_vals,
                                   overscan_set, overscan_val,
                                   anisotropy_set, anisotropy_val,
                                   present_mode_val);
    char resolved_preset[2400] = "";
    bool have_resolved_preset = false;
    bool preset_signal = false;

    if (dashboard_launch) {
        g_disc[0] = '\0';
    } else {
        snprintf(g_disc, sizeof(g_disc), "%s", disc);
    }

    /* Guest low 4 GiB before SDL and any DLL that hooks low addresses. */
    nc_vm_reserve_early();

    const char *exe = SDL_GetBasePath();
    if (exe) {
        snprintf(g_exe_dir, sizeof(g_exe_dir), "%s", exe);
        SDL_free((void *)exe);
    }
    const char *data = data_opt ? data_opt : getenv("XGRID_XBASED_DATA");
    if (!data || !data[0]) {
        data = g_exe_dir[0] ? g_exe_dir : ".";
    }
    Xgrid2Layout layout;
    char layout_error[512] = "";
    if (xgrid2_layout_prepare(data, screenshot_opt, state_opt, &layout,
                              layout_error, sizeof(layout_error)) != 0) {
        fprintf(stderr, "data folder: %s\n",
                layout_error[0] ? layout_error : "could not prepare the Core2 data folder");
        return 1;
    }
    snprintf(g_data_dir, sizeof(g_data_dir), "%s", layout.data_dir);
    snprintf(g_screenshot_dir, sizeof(g_screenshot_dir), "%s", layout.screenshot_dir);
    snprintf(g_state_dir, sizeof(g_state_dir), "%s", layout.state_dir);
    snprintf(g_mu_dir, sizeof(g_mu_dir), "%s", layout.mu_dir);
    snprintf(g_hdd, sizeof(g_hdd), "%s", layout.hdd_dir);
    load_manifest_identity();
    xgrid2_input_configure(g_core_version, g_core_build);
    char preset_value[XGRID_PRESET_PATH_MAX] = "";
    xgrid_setting_get_string(XGRID_STRING_SETTING_PRESENT_PRESET,
                             preset_value, sizeof(preset_value), NULL);
    if (preset_value[0] != '\0') {
        if (!resolve_preset_path(preset_value, resolved_preset,
                                 sizeof(resolved_preset), &preset_signal)) {
            fprintf(stderr, "shader preset not found: %s\n", preset_value);
            return 2;
        }
        have_resolved_preset = true;
    }
    int setting_values[XGRID_SETTING__COUNT];
    xgrid_setting_snapshot(setting_values);
    filter_id = setting_values[XGRID_SETTING_PRESENT_FILTER];
    color_vals[0] = setting_values[XGRID_SETTING_PRESENT_BRIGHTNESS];
    color_vals[1] = setting_values[XGRID_SETTING_PRESENT_CONTRAST];
    color_vals[2] = setting_values[XGRID_SETTING_PRESENT_SATURATION];
    color_vals[3] = setting_values[XGRID_SETTING_PRESENT_GAMMA];
    crop_vals[0] = setting_values[XGRID_SETTING_PRESENT_CROP_LEFT];
    crop_vals[1] = setting_values[XGRID_SETTING_PRESENT_CROP_RIGHT];
    crop_vals[2] = setting_values[XGRID_SETTING_PRESENT_CROP_TOP];
    crop_vals[3] = setting_values[XGRID_SETTING_PRESENT_CROP_BOTTOM];
    overscan_set = true;
    overscan_val = setting_values[XGRID_SETTING_PRESENT_OVERSCAN];
    anisotropy_set = true;
    anisotropy_val = setting_values[XGRID_SETTING_PRESENT_ANISOTROPY];
    present_mode_val = setting_values[XGRID_SETTING_PRESENT_MODE];
    gpu_base();
    config_apply_pacing_overlays();

    if (!SDL_Init(SDL_INIT_VIDEO)) {
        nc_log("xgrid-xbased", "SDL video failed: %s", SDL_GetError());
        return 1;
    }
    nc_win_thread_name("window");
    SDL_SetHint(SDL_HINT_QUIT_ON_LAST_WINDOW_CLOSE, "0");
    const char *sink_name = getenv("XGRID_DISPLAY_SHM");
    g_headless_sink = xgrid2_display_open(sink_name);
    if (g_headless_sink) {
        nc_log("xgrid-xbased", "display sink: counters-only %s", sink_name);
    } else if (sink_name != NULL && sink_name[0] != '\0') {
        nc_log("xgrid-xbased", "display sink: could not open %s", sink_name);
    }

    Uint32 window_flags = SDL_WINDOW_RESIZABLE | SDL_WINDOW_HIGH_PIXEL_DENSITY;
    if (g_headless_sink) {
        window_flags |= SDL_WINDOW_HIDDEN;
    }
    SDL_Window *win = SDL_CreateWindow("Console2", width, height, window_flags);
    if (!win) {
        nc_log("xgrid-xbased", "window failed: %s", SDL_GetError());
        xgrid2_display_close();
        SDL_Quit();
        return 1;
    }
#ifdef _WIN32
    SDL_PropertiesID props = SDL_GetWindowProperties(win);
    g_win.hinstance = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER, NULL);
    g_win.hwnd = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WIN32_HWND_POINTER, NULL);
#else
    g_win.hinstance = NULL;
    g_win.hwnd = NULL;
#endif
    g_win.sdl_window = win;
    win_size();
    if (g_headless_sink) {
        SDL_HideWindow(win);
    } else {
        if (fullscreen) {
            apply_fullscreen(win, true, atomic_load(&g_fullscreen_exclusive) != 0);
        }
        SDL_ShowWindow(win);
    }
    update_display_hz();

    if (vulkan_device_opt != NULL && vulkan_device_opt[0] != '\0') {
#ifdef _WIN32
        _putenv_s("XBASED_GPU", vulkan_device_opt);
#else
        setenv("XBASED_GPU", vulkan_device_opt, 1);
#endif
    }

    char why[512] = "";
    if (!nc_hle_gpu_init(why, sizeof(why))) {
        nc_log("xgrid-xbased", "no usable Vulkan device: %s", why);
        xgrid2_display_close();
        SDL_DestroyWindow(win);
        SDL_Quit();
        return 1;
    }
    if (!nc_present_init()) {
        nc_log("xgrid-xbased", "presenter init failed");
        xgrid2_display_close();
        SDL_DestroyWindow(win);
        SDL_Quit();
        return 1;
    }
    hle_present_set_vsync(vsync_val);
    hle_present_set_present_mode(present_mode_val);
    const int hdr_enabled = setting_values[XGRID_SETTING_PRESENT_HDR] != 0;
    const int hdr_mode_value =
        hdr_enabled ? setting_values[XGRID_SETTING_PRESENT_HDR_MODE] : 0;
    const int paper_white_value =
        setting_values[XGRID_SETTING_PRESENT_PAPER_WHITE];
    const int peak_white_value =
        setting_values[XGRID_SETTING_PRESENT_PEAK_WHITE];
    const int tone_map_value =
        setting_values[XGRID_SETTING_PRESENT_TONE_MAP];
    hle_present_set_hdr(hdr_mode_value, paper_white_value, peak_white_value,
                        tone_map_value);
    const char *present_mode_name = present_mode_val == 1 ? "vsync"
                                    : present_mode_val == 2 ? "mailbox"
                                    : present_mode_val == 3 ? "immediate"
                                    : present_mode_val == 4 ? "vrr"
                                                            : "auto";
    nc_log("xgrid-xbased", "present: vsync %s, present mode %s, HDR %s (paper %d nits, peak %d nits, tone %s)",
           vsync_val ? "on" : "off",
           present_mode_name,
           hdr_mode_value == 2 ? "scRGB" : hdr_mode_value == 1 ? "HDR10" : "off",
           paper_white_value, peak_white_value,
           tone_map_value ? "soft" : "clip");
    nc_present_prepare_start(&g_win);
    nc_vsync_start(g_win.hwnd);

    if (scale_opt) {
        g_render_scale = atoi(scale_opt);
    }
    int aspect_mode = NC_ASPECT_AUTO;
    if (aspect) {
        aspect_mode = !strcmp(aspect, "native")    ? NC_ASPECT_NATIVE
                      : !strcmp(aspect, "4:3")     ? NC_ASPECT_4_3
                      : !strcmp(aspect, "16:9")    ? NC_ASPECT_16_9
                      : !strcmp(aspect, "stretch") ? NC_ASPECT_STRETCH
                                                   : NC_ASPECT_AUTO;
    }
    if (fit && !strcmp(fit, "stretch")) {
        aspect_mode = NC_ASPECT_STRETCH;
    }
    nc_present_set_aspect(aspect_mode);
    nc_present_set_center_fit(fit && !strcmp(fit, "center") &&
                              aspect_mode != NC_ASPECT_STRETCH);
    if (upscale) {
        if (!strcmp(upscale, "integer")) {
            g_integer_scale = true;
            g_base_upscale = NC_UPSCALE_BILINEAR;
        } else {
            g_base_upscale = nc_upscale_from_name(upscale);
        }
    }
    if (filter_id >= 0) {
        Xgrid2PresentFilter mapped;
        if (xgrid2_filter_map(filter_id, &mapped)) {
            g_base_upscale = mapped.base_upscale;
            g_crt_kind = mapped.crt_kind;
            g_crt_mask = mapped.crt_mask;
            memcpy(g_crt_look, mapped.crt_look, sizeof(g_crt_look));
        }
    }
    g_integer_scale =
        setting_values[XGRID_SETTING_PRESENT_INTEGER_SCALE] != 0;
    nc_present_set_upscale(g_integer_scale ? NC_UPSCALE_INTEGER : g_base_upscale);
    hle_present_set_crt(g_crt_kind);
    hle_present_set_crt_mask(g_crt_mask);
    hle_present_set_crt_look(g_crt_look);
    nc_present_set_crop(crop_vals[0], crop_vals[1], crop_vals[2], crop_vals[3]);
    nc_present_set_overscan(overscan_val);
    {
        HleCalib calib = {
            .limited = 0,
            .bright = color_vals[0],
            .contrast = color_vals[1],
            .sat = color_vals[2],
            .gamma = color_vals[3],
        };
        hle_present_set_calib(&calib);
    }
    g_anisotropy_setting = anisotropy_val;
    char preset_params_value[XGRID_PRESET_PARAMS_MAX] = "";
    xgrid_setting_get_string(XGRID_STRING_SETTING_PRESET_PARAMS,
                             preset_params_value, sizeof(preset_params_value),
                             NULL);
    hle_present_set_preset_params(NULL, preset_params_value);
    snprintf(g_preset_params, sizeof(g_preset_params), "%s",
             preset_params_value);
    snprintf(g_preset_path, sizeof(g_preset_path), "%s", preset_value);
    preset_set_resolved(have_resolved_preset ? resolved_preset : "",
                        have_resolved_preset && preset_signal);
    nc_present_set_fxaa(setting_values[XGRID_SETTING_PRESENT_FXAA] != 0);
    nc_present_set_down(setting_values[XGRID_SETTING_PRESENT_DOWNSAMPLE]);
    atomic_store_explicit(&g_audio_volume, (float)volume_val, memory_order_relaxed);

    /* The hard disk folder (xbased's memfs), memory unit and cache drives. */
    nc_io_cache_drives_begin(g_hdd, false);

    /* The title's disc: a folder opens its default.xbe. The dashboard boot
     * leaves the tray empty. */
    if (dashboard_launch) {
        g_fd = -1;
    } else {
        g_fd = core_open_disc_fd();
        if (g_fd < 0) {
            nc_log("xgrid-xbased", "cannot open disc %s", g_disc);
            nc_present_run_end();
            xgrid2_display_close();
            SDL_DestroyWindow(win);
            SDL_Quit();
            return 1;
        }
    }

    if (dashboard_launch) {
        nc_log("xgrid-xbased", "dashboard, hdd %s", g_hdd);
    } else {
        nc_log("xgrid-xbased", "disc %s, hdd %s", g_disc, g_hdd);
    }
    {
        static const Xgrid2XmuHooks k_xmu_hooks = {
            .attach = xmu_hook_attach,
            .detach = xmu_hook_detach,
        };
        char xmu_error[1024] = "";
        if (xgrid2_xmu_init(layout.mu_dir, xmu_error, sizeof(xmu_error)) != 0) {
            fprintf(stderr, "memory units: %s\n", xmu_error[0] ? xmu_error : "could not initialize");
            nc_present_run_end();
            xgrid2_display_close();
            SDL_DestroyWindow(win);
            SDL_Quit();
            return 1;
        }
        xgrid2_xmu_set_hooks(&k_xmu_hooks);
        for (int i = 0; i < cli.memory_unit_count; i++) {
            const Xgrid2MemoryUnitArg *arg = &cli.memory_units[i];
            if (xgrid2_xmu_attach(arg->player, arg->slot, arg->path,
                                  xmu_error, sizeof(xmu_error)) != 0) {
                fprintf(stderr, "memory unit %d:%d: %s\n", arg->player, arg->slot,
                        xmu_error[0] ? xmu_error : "could not attach");
                nc_log("xgrid-xmu", "memory unit %d:%d: %s", arg->player, arg->slot,
                       xmu_error[0] ? xmu_error : "could not attach");
                xgrid2_xmu_shutdown();
                nc_present_run_end();
                xgrid2_display_close();
                SDL_DestroyWindow(win);
                SDL_Quit();
                return 1;
            }
            nc_log("xgrid-xmu", "memory unit %d:%d: %s", arg->player, arg->slot,
                   arg->path);
        }
    }
    const char *mods_dir = mods_opt != NULL ? mods_opt : getenv("XGRID_MODS_DIR");
    snprintf(g_mods_dir, sizeof(g_mods_dir), "%s", mods_dir != NULL ? mods_dir : "");
    mods_prepare_for_disc(g_disc, &g_mods);
    xgrid2_disc_swap_init();
    input_open();
    input_standalone_open();
    input_hook_install();
    record_host_configure();
    snapshot_worker_start();
    (void)control_start();
    g_run_is_dashboard = dashboard_launch;
    g_run_mode_seen = false;
    if (dashboard_launch) {
        xgrid2_event_log(XGRID_EVENT_INFO, "core", "Booting the Xbox dashboard.");
    }
    char launch_err[512];
    if (!core_launch_run(g_fd, NULL, false, dashboard_launch, launch_err,
                         sizeof(launch_err))) {
        nc_log("xgrid-xbased", "core: %s", launch_err);
        xgrid2_mods_free(&g_mods);
        xgrid2_xmu_shutdown();
        control_stop();
        snapshot_worker_stop();
        input_close();
        input_standalone_close();
        nc_io_cache_drives_end();
        nc_audio_close_wav();
        nc_present_run_end();
        xgrid2_display_close();
        SDL_DestroyWindow(win);
        SDL_Quit();
        return 1;
    }

    bool reload_boot = false;
    while (!atomic_load(&g_quit)) {
        SDL_Event ev;
        while (SDL_PollEvent(&ev)) {
            switch (ev.type) {
            case SDL_EVENT_QUIT:
            case SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                atomic_store(&g_quit, 1);
                break;
            case SDL_EVENT_WINDOW_RESIZED:
            case SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
                win_size();
                break;
#if defined(_WIN32) && !defined(XBASED_UWP)
            case SDL_EVENT_WINDOW_DISPLAY_CHANGED:
                update_display_hz();
                nc_vsync_look();
                break;
            case SDL_EVENT_WINDOW_ENTER_FULLSCREEN:
            case SDL_EVENT_WINDOW_LEAVE_FULLSCREEN:
            case SDL_EVENT_DISPLAY_CURRENT_MODE_CHANGED:
                update_display_hz();
                nc_vsync_look();
                break;
#endif
            case SDL_EVENT_GAMEPAD_ADDED:
            case SDL_EVENT_GAMEPAD_REMOVED:
                input_standalone_scan();
                break;
            case SDL_EVENT_AUDIO_DEVICE_ADDED:
            case SDL_EVENT_AUDIO_DEVICE_REMOVED:
                if (atomic_load(&g_core_state) == 1) {
                    (void)nc_audio_reopen();
                }
                break;
            case SDL_EVENT_WINDOW_FOCUS_GAINED:
                xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_FOCUS, "ui", 1,
                                  "Game window focused");
                break;
            case SDL_EVENT_WINDOW_FOCUS_LOST:
                mouse_capture_release(win);
                xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_FOCUS, "ui", 0,
                                  "Game window lost focus");
                break;
            case SDL_EVENT_WINDOW_MINIMIZED:
                xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_MINIMIZE, "ui", 1,
                                  "Game window minimized");
                break;
            case SDL_EVENT_WINDOW_RESTORED:
                xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_HOST_MINIMIZE, "ui", 0,
                                  "Game window restored");
                break;
            case SDL_EVENT_MOUSE_BUTTON_DOWN:
                mouse_button_event(&ev, true, win);
                break;
            case SDL_EVENT_MOUSE_BUTTON_UP:
                mouse_button_event(&ev, false, win);
                break;
            case SDL_EVENT_MOUSE_MOTION:
                mouse_motion_event(&ev, win);
                break;
            case SDL_EVENT_KEY_DOWN:
                handle_window_key(&ev.key, win);
                break;
            default:
                break;
            }
        }
        if (atomic_load(&g_quit)) {
            break;
        }
        if (g_mouse.held && !xgrid2_mouse_capture_requested(&g_mouse)) {
            mouse_capture_release(win);
        }

        int fs = atomic_exchange(&g_fullscreen_req, -1);
        if (fs >= 0) {
            const bool current = (SDL_GetWindowFlags(win) & SDL_WINDOW_FULLSCREEN) != 0;
            const bool want = fs == 0 ? !current : fs == 1;
            if (current != want) {
                apply_fullscreen(win, want, atomic_load(&g_fullscreen_exclusive) != 0);
            }
        }
        apply_display_pending();
        preset_poll_pending();
        preset_tick();
        screenshot_poll();
        frame_hash_service();
        xgrid2_record_tick(mono_ns());

        if (atomic_load(&g_quit)) {
            break;
        }
        handle_reload_work(&reload_boot);
        if (atomic_load(&g_quit)) {
            break;
        }

        const int stats_interval = atomic_load(&g_stats_interval_ms);
        if (stats_interval > 0) {
            const uint64_t now = mono_ns();
            uint64_t next = atomic_load(&g_stats_next_ns);
            if (next == 0 || now >= next) {
                xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                  XGRID_EVENT_CODE_STATS_TICK, "stats",
                                  stats_interval, "stats tick");
                atomic_store(&g_stats_next_ns,
                             now + (uint64_t)stats_interval * 1000000ull);
            }
        }

        const int speed = atomic_load(&g_speed_req);
        if (speed != atomic_load(&g_speed_cur)) {
            atomic_store(&g_speed_cur, speed);
            nc_speed_set((unsigned)speed);
            input_set_speed((unsigned)speed);
        }

        const int state = atomic_load(&g_core_state);
        if (state < 0) {
            const bool host_quit = atomic_load(&g_quit) != 0;
            const char *fatal = nc_hle_fatal();
            const bool had_fatal = fatal != NULL && fatal[0] != '\0';
            const bool relaunch = g_core.kernel.relaunch;
            const bool returned = nc_ex_returned_to_dashboard();
            const Xgrid2RunEnd action = xgrid2_run_end_action(
                host_quit, had_fatal, relaunch, returned);
            if (!host_quit) {
                nc_log("xgrid-xbased", "core ended: %s",
                       had_fatal ? fatal
                                 : action == XGRID2_RUN_END_RELAUNCH
                                       ? "relaunch requested"
                                       : action == XGRID2_RUN_END_DASHBOARD
                                             ? "returned to the dashboard"
                                             : "guest quit");
            }
            if (action == XGRID2_RUN_END_QUIT) {
                if (had_fatal && !host_quit) {
                    xgrid2_event_log(XGRID_EVENT_ERROR, "core",
                                     "The core stopped: %s", fatal);
                }
                atomic_store(&g_quit, 1);
                break;
            }
            char err[512];
            if (action == XGRID2_RUN_END_RELAUNCH) {
                int fd = -1;
                if (!core_open_inserted_disc(&fd, err, sizeof(err))) {
                    core_teardown_run("the title's relaunch", false);
                    nc_log("xgrid-xbased", "relaunch failed: %s", err);
                    xgrid2_event_log(XGRID_EVENT_ERROR, "core",
                                     "The core stopped: %s", err);
                    atomic_store(&g_quit, 1);
                    break;
                }
                core_teardown_run("the title's relaunch", true);
                xgrid2_event_log(XGRID_EVENT_INFO, "core",
                                 "The title requested a relaunch.");
                if (!core_launch_run(fd, NULL, true, fd < 0, err,
                                     sizeof(err))) {
                    nc_kernel_handoff_drop();
                    nc_log("xgrid-xbased", "relaunch failed: %s", err);
                    xgrid2_event_log(XGRID_EVENT_ERROR, "core",
                                     "The core stopped: %s", err);
                    atomic_store(&g_quit, 1);
                    break;
                }
                continue;
            }
            /* The guest returned to the firmware: boot the dashboard again
             * in the same process. */
            int fd = -1;
            if (!core_open_inserted_disc(&fd, err, sizeof(err))) {
                core_teardown_run("back to the dashboard", false);
                nc_log("xgrid-xbased", "dashboard return failed: %s", err);
                xgrid2_event_log(XGRID_EVENT_ERROR, "core",
                                 "The core stopped: %s", err);
                atomic_store(&g_quit, 1);
                break;
            }
            core_teardown_run("back to the dashboard", false);
            xgrid2_event_log(XGRID_EVENT_INFO, "core",
                             "The title returned to the dashboard.");
            if (!core_launch_run(fd, NULL, false, true, err, sizeof(err))) {
                nc_log("xgrid-xbased", "dashboard return failed: %s", err);
                xgrid2_event_log(XGRID_EVENT_ERROR, "core",
                                 "The core stopped: %s", err);
                atomic_store(&g_quit, 1);
                break;
            }
            continue;
        }
        if (state == 1 && !g_run_mode_seen) {
            g_run_mode_seen = true;
            g_run_is_dashboard =
                strcmp(g_core.kernel.image_path, NC_DASHBOARD_PATH) == 0;
            if (g_run_generation > 1) {
                const uint32_t title_id = g_core.kernel.title_id;
                char message[XGRID_EVENT_MESSAGE_MAX];
                if (g_run_is_dashboard) {
                    snprintf(message, sizeof(message),
                             "The Xbox dashboard is running (title %08x).",
                             title_id);
                    xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                      XGRID_EVENT_CODE_DASHBOARD_SHOWN, "core",
                                      (int32_t)title_id, message);
                } else {
                    snprintf(message, sizeof(message),
                             "Program running: %s (title %08x).",
                             g_core.kernel.image_path[0]
                                 ? g_core.kernel.image_path
                                 : "\\Device\\CdRom0\\default.xbe",
                             title_id);
                    xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                                      XGRID_EVENT_CODE_TITLE_CHANGED, "core",
                                      (int32_t)title_id, message);
                }
            }
        }
        if (state == 1 && !atomic_load(&g_title_id) && g_core.kernel.title_id != 0) {
            atomic_store(&g_title_id, g_core.kernel.title_id);
        }
        if (state == 1) {
            pthread_mutex_lock(&g_pause_lock);
            const bool want_pause = atomic_load(&g_pause_req) != 0;
            if (want_pause != (atomic_load(&g_paused_applied) != 0)) {
                nc_kernel_set_paused(&g_core.kernel, want_pause);
                nc_audio_set_paused(want_pause);
                atomic_store(&g_paused_applied, want_pause ? 1 : 0);
            }
            pthread_mutex_unlock(&g_pause_lock);
            if (atomic_exchange(&g_step_req, 0) && atomic_load(&g_paused_applied)) {
                nc_kernel_set_paused(&g_core.kernel, false);
                for (int i = 0; i < 300 && atomic_load(&g_core_state) == 1; i++) {
                    if (nc_present_frame(&g_win)) {
                        break;
                    }
                    SDL_Delay(1);
                }
                nc_kernel_set_paused(&g_core.kernel, true);
            }
        }
        if (state == 1) {
            service_disc_swap();
        }

        /* pads: the shell's section when present, else keyboard and SDL pads */
        if (xgrid2_xgdi_ready(&g_xgdi)) {
            input_read_xgdi();
        } else {
            input_standalone_poll();
        }
        if (state == 1 && !atomic_load(&g_paused_applied)) {
            const uint64_t now = mono_ns();
            const uint64_t last_hook = atomic_load(&g_input_hook_last_ns);
            if (last_hook == 0 || now - last_hook > 500000000ull) {
                if (xgrid2_input_tick(hle_disp_stats().presented, true, now)) {
                    atomic_store(&g_pause_req, 1);
                }
            }
        }

        bool presented = false;
        if (g_win.width > 0) {
            overlay_runtime_update();
            uint64_t wait_ns = 0;
            uint64_t late_ns = 0;
            if (present_pace_due(g_preset_subframes > 1, &wait_ns, &late_ns)) {
                presented = nc_present_frame(&g_win);
                if (presented) {
                    present_stats_note(late_ns);
                }
                present_pace_after(presented);
                if (!presented) {
                    SDL_Delay(8);
                }
            } else {
                if (wait_ns > 4000000ull) {
                    wait_ns = 4000000ull;
                }
                const struct timespec ts = { 0, (long)wait_ns };
                clock_nanosleep(CLOCK_MONOTONIC, 0, &ts, NULL);
            }
        } else {
            present_pace_reset();
            SDL_Delay(8);
        }
        cadence_observe();
        if (g_headless_sink) {
            const uint64_t frame = hle_disp_stats().presented;
            if (frame != g_sink_last_frame && g_win.width > 0 && g_win.height > 0) {
                xgrid2_display_publish((uint32_t)g_win.width, (uint32_t)g_win.height, frame);
                g_sink_last_frame = frame;
            }
        }
    }

    mouse_capture_release(win);
    nc_log("xgrid-xbased", "native core: the run ends");
    nc_hle_save_caches();
    control_stop();
    xgrid2_record_shutdown();
    snapshot_worker_stop();
    xgrid2_xmu_wait();
    core_teardown_run("xgrid fallback close", false);
    xgrid2_xmu_shutdown();
    nc_audio_close_wav();
    xgrid2_mods_free(&g_mods);
    nc_io_cache_drives_end();
    overlay_runtime_shutdown();
    nc_present_run_end();
    input_close();
    input_standalone_close();
    for (int i = 0; i < g_extra_argc; i++) {
        free(g_extra_args[i]);
        g_extra_args[i] = NULL;
    }
    g_extra_argc = 0;
    xgrid2_display_close();
    SDL_DestroyWindow(win);
    SDL_Quit();
    return 0;
}
