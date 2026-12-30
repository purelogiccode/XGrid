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
#include "native/core/core.h"
#include "native/core/fold_image.h"
#include "native/core/irq.h"
#include "native/core/options.h"
#include "native/core/vm.h"
#include "native/core/xdvdfs.h"
#include "native/dev/usb.h"
#include "native/hle/hle_native.h"
#include "hw/xbox/hle/vk/swapchain.h"
#include "hw/xbox/hle/vk/window.h"

#include <SDL3/SDL.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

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
#include <unistd.h>
#endif

/* dev/apu/out.c and dev/xid.c, not in a core header */
void nc_audio_set_channels(int n);
void nc_audio_set_volume(float v);
void nc_audio_set_paused(bool on);

#define XGRID_INPUT_HEADER 16u
#define XGRID_INPUT_STRIDE 48u
#define XGRID_INPUT_PADS 4u
#define XGRID_INPUT_VERSION 4u
#define XGRID_INPUT_MAGIC 0x49444758u /* 'XGDI' */

/* XGDI pad record fields (core/xgrid-core/input/xgrid-input.h) */
static void pad_from_xgdi(NcPadState *s, uint32_t b, int32_t lx, int32_t ly, int32_t rx, int32_t ry, int32_t lt,
                          int32_t rt)
{
    memset(s, 0, sizeof(*s));
    s->analog[0] = (b & (1u << 0)) ? 255 : 0;  /* A */
    s->analog[1] = (b & (1u << 1)) ? 255 : 0;  /* B */
    s->analog[2] = (b & (1u << 2)) ? 255 : 0;  /* X */
    s->analog[3] = (b & (1u << 3)) ? 255 : 0;  /* Y */
    s->analog[4] = (b & (1u << 11)) ? 255 : 0; /* black */
    s->analog[5] = (b & (1u << 10)) ? 255 : 0; /* white */
    lt = lt < 0 ? 0 : lt > 32767 ? 32767 : lt;
    rt = rt < 0 ? 0 : rt > 32767 ? 32767 : rt;
    s->analog[6] = (uint8_t)((lt * 255 + 16383) / 32767);
    s->analog[7] = (uint8_t)((rt * 255 + 16383) / 32767);
    if (b & (1u << 5)) {
        s->buttons |= NC_PAD_DPAD_UP;
    }
    if (b & (1u << 7)) {
        s->buttons |= NC_PAD_DPAD_DOWN;
    }
    if (b & (1u << 4)) {
        s->buttons |= NC_PAD_DPAD_LEFT;
    }
    if (b & (1u << 6)) {
        s->buttons |= NC_PAD_DPAD_RIGHT;
    }
    if (b & (1u << 9)) {
        s->buttons |= NC_PAD_START;
    }
    if (b & (1u << 8)) {
        s->buttons |= NC_PAD_BACK;
    }
    if (b & (1u << 12)) {
        s->buttons |= NC_PAD_LTHUMB;
    }
    if (b & (1u << 13)) {
        s->buttons |= NC_PAD_RTHUMB;
    }
    s->lx = (int16_t)lx;
    s->ly = (int16_t)ly;
    s->rx = (int16_t)rx;
    s->ry = (int16_t)ry;
}

/* ------------------------------------------------------------------ shared */
static NcCore g_core;
static NcOptions g_opt;
static pthread_t g_core_thread;
static atomic_int g_core_state; /* 0 booting, 1 running, -1 ended */
static atomic_int g_quit;
static atomic_int g_pause_req;
static atomic_int g_step_req;
static atomic_int g_speed_req = 1;
static atomic_int g_speed_cur = 1;
static atomic_int g_fullscreen_req = -1;
static atomic_int g_fxaa_req = -1;
static atomic_int g_down_req = -1;
static char g_control_path[1024];
static char g_control_token[128];
static atomic_int g_control_stop;

static HleWindow g_win;
static char g_disc[2048];
static int g_fd = -1;
static char g_hdd[2048];
static char g_data_dir[2048];
static char g_exe_dir[2048];

/* ------------------------------------------------------------------ input */
#ifdef _WIN32
static HANDLE g_input_map;
static uint8_t *g_input_buf;
static uint32_t g_rumble_seq[4];
static bool g_input_ready;
static uint32_t g_rumble_l[4], g_rumble_r[4];

static void input_open(void)
{
    const char *name = getenv("XGRID_INPUT_SHM");
    if (!name || !name[0]) {
        return;
    }
    g_input_map = OpenFileMappingA(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
    if (!g_input_map) {
        nc_log("xgrid-xbased", "input: cannot open section %s", name);
        return;
    }
    g_input_buf = (uint8_t *)MapViewOfFile(g_input_map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, 0);
    if (!g_input_buf) {
        nc_log("xgrid-xbased", "input: cannot map section %s", name);
        CloseHandle(g_input_map);
        g_input_map = NULL;
        return;
    }
    g_input_ready = true;
    nc_log("xgrid-xbased", "input: XGDI section %s", name);
}

static void input_close(void)
{
    if (g_input_buf) {
        UnmapViewOfFile(g_input_buf);
        g_input_buf = NULL;
    }
    if (g_input_map) {
        CloseHandle(g_input_map);
        g_input_map = NULL;
    }
    g_input_ready = false;
}

static void input_read_xgdi(void)
{
    if (!g_input_ready) {
        return;
    }
    volatile uint32_t *hdr = (volatile uint32_t *)g_input_buf;
    if (hdr[0] != XGRID_INPUT_MAGIC || hdr[1] != XGRID_INPUT_VERSION) {
        return;
    }
    for (unsigned i = 0; i < XGRID_INPUT_PADS; i++) {
        uint8_t *rec = g_input_buf + XGRID_INPUT_HEADER + i * XGRID_INPUT_STRIDE;
        volatile uint32_t *w = (volatile uint32_t *)rec;
        uint32_t before = w[7];
        if (before & 1u) {
            continue;
        }
        uint32_t b = w[0];
        int32_t lx = (int32_t)w[1], ly = (int32_t)w[2], rx = (int32_t)w[3], ry = (int32_t)w[4];
        int32_t lt = (int32_t)w[5], rt = (int32_t)w[6];
        uint32_t after = w[7];
        if (before != after) {
            continue;
        }
        NcPadState s;
        pad_from_xgdi(&s, b, lx, ly, rx, ry, lt, rt);
        nc_pad_set(i, &s);

        uint16_t l = 0, r = 0;
        nc_pad_rumble(i, &l, &r);
        if (l != g_rumble_l[i] || r != g_rumble_r[i]) {
            g_rumble_l[i] = l;
            g_rumble_r[i] = r;
            volatile uint16_t *tail = (volatile uint16_t *)(rec + 32);
            tail[0] = l;
            tail[1] = r;
            g_rumble_seq[i]++;
            w[9] = g_rumble_seq[i];
        }
    }
}

static void input_set_speed(unsigned speed)
{
    if (g_input_ready && g_input_buf) {
        volatile uint32_t *hdr = (volatile uint32_t *)g_input_buf;
        if (hdr[0] == XGRID_INPUT_MAGIC && hdr[1] == XGRID_INPUT_VERSION) {
            hdr[3] = speed;
        }
    }
}
#else
static void input_open(void) {}
static void input_close(void) {}
static void input_read_xgdi(void) {}
static void input_set_speed(unsigned speed) { (void)speed; }
#endif

static void input_keyboard(void)
{
    /* Default xbased keyboard layout, for running the host without the shell. */
    const bool *k = SDL_GetKeyboardState(NULL);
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
    int lx = (k[SDL_SCANCODE_D] ? 32767 : 0) - (k[SDL_SCANCODE_A] ? 32767 : 0);
    int ly = (k[SDL_SCANCODE_W] ? 32767 : 0) - (k[SDL_SCANCODE_S] ? 32767 : 0);
    int rx = (k[SDL_SCANCODE_H] ? 32767 : 0) - (k[SDL_SCANCODE_F] ? 32767 : 0);
    int ry = (k[SDL_SCANCODE_T] ? 32767 : 0) - (k[SDL_SCANCODE_G] ? 32767 : 0);
    int lt = k[SDL_SCANCODE_U] ? 32767 : 0;
    int rt = k[SDL_SCANCODE_O] ? 32767 : 0;
    NcPadState s;
    pad_from_xgdi(&s, b, lx, ly, rx, ry, lt, rt);
    nc_pad_set(0, &s);
}

/* ---------------------------------------------------------------- control */
#ifdef _WIN32
static pthread_t g_control_thread;

static int control_send_line(SOCKET c, const char *line)
{
    size_t n = strlen(line);
    return send(c, line, (int)n, 0) == (int)n ? 0 : -1;
}

static void control_apply_command(SOCKET c, char *line)
{
    /* strip CR/LF and trailing spaces */
    size_t n = strlen(line);
    while (n && (line[n - 1] == '\n' || line[n - 1] == '\r' || line[n - 1] == ' ')) {
        line[--n] = 0;
    }
    if (n == 0) {
        return;
    }
    if (!strncmp(line, "PAUSE ", 6)) {
        atomic_store(&g_pause_req, atoi(line + 6) != 0);
        control_send_line(c, "OK\n");
    } else if (!strcmp(line, "PAUSE")) {
        control_send_line(c, "OK\n");
    } else if (!strcmp(line, "STEP")) {
        if (!atomic_load(&g_pause_req)) {
            control_send_line(c, "ERR -2\n");
        } else {
            atomic_store(&g_step_req, 1);
            control_send_line(c, "OK\n");
        }
    } else if (!strcmp(line, "SPEED")) {
        char out[64];
        snprintf(out, sizeof(out), "OK %d\n", atomic_load(&g_speed_cur));
        control_send_line(c, out);
    } else if (!strncmp(line, "SPEED ", 6)) {
        int v = atoi(line + 6);
        if (v < 1 || v > 8) {
            control_send_line(c, "ERR -2\n");
        } else {
            atomic_store(&g_speed_req, v);
            control_send_line(c, "OK\n");
        }
    } else if (!strncmp(line, "SPEED_SET ", 10)) {
        int v = atoi(line + 10);
        if (v < 1 || v > 8) {
            control_send_line(c, "ERR -2\n");
        } else {
            atomic_store(&g_speed_req, v);
            control_send_line(c, "OK\n");
        }
    } else if (!strcmp(line, "SPEED_GET")) {
        char out[64];
        snprintf(out, sizeof(out), "OK %d\n", atomic_load(&g_speed_cur));
        control_send_line(c, out);
    } else if (!strcmp(line, "STOP") || !strcmp(line, "QUIT")) {
        atomic_store(&g_quit, 1);
        atomic_store(&g_pause_req, 0);
        control_send_line(c, "OK\n");
    } else if (!strncmp(line, "WINDOW FULLSCREEN ", 18)) {
        atomic_store(&g_fullscreen_req, atoi(line + 18) != 0);
        control_send_line(c, "OK\n");
    } else if (!strncmp(line, "DISPLAY FXAA ", 13)) {
        atomic_store(&g_fxaa_req, atoi(line + 13) != 0);
        control_send_line(c, "OK\n");
    } else if (!strncmp(line, "DISPLAY DOWNSAMPLE ", 19)) {
        int v = atoi(line + 19);
        if (v == 0 || v == 1 || v == 2 || v == 4) {
            atomic_store(&g_down_req, v);
            control_send_line(c, "OK\n");
        } else {
            control_send_line(c, "ERR -2\n");
        }
    } else if (!strcmp(line, "STATS_SUBSCRIBE") || !strncmp(line, "STATS_SUBSCRIBE ", 16) ||
               !strcmp(line, "DISPLAY FILTER 0") || !strncmp(line, "DISPLAY ", 8) ||
               !strncmp(line, "EVENTS", 6) || !strcmp(line, "STATS") || !strcmp(line, "STATS_EXT")) {
        /* Known XGrid services this host does not provide yet. */
        control_send_line(c, "ERR -2\n");
    } else {
        control_send_line(c, "ERR -2\n");
    }
}

static void control_client(SOCKET c)
{
    char buf[4096];
    size_t used = 0;
    bool hello = false;
    for (;;) {
        int got = recv(c, buf + used, (int)(sizeof(buf) - 1 - used), 0);
        if (got <= 0) {
            return;
        }
        used += (size_t)got;
        buf[used] = 0;
        char *start = buf;
        for (;;) {
            char *nl = strchr(start, '\n');
            if (!nl) {
                break;
            }
            *nl = 0;
            if (!hello) {
                char expect[160];
                snprintf(expect, sizeof(expect), "HELLO %s", g_control_token);
                if (strcmp(start, expect) == 0) {
                    hello = true;
                    control_send_line(c, "OK\n");
                } else {
                    control_send_line(c, "ERR -1\n");
                    return;
                }
            } else {
                control_apply_command(c, start);
            }
            start = nl + 1;
        }
        size_t left = (size_t)(buf + used - start);
        if (left) {
            memmove(buf, start, left);
        }
        used = left;
        if (used >= sizeof(buf) - 1) {
            return;
        }
    }
}

static void *control_thread(void *arg)
{
    (void)arg;
    SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) {
        nc_log("xgrid-xbased", "control: socket failed");
        return NULL;
    }
    struct sockaddr_in addr;
    memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(s, (struct sockaddr *)&addr, sizeof(addr)) != 0 || listen(s, 1) != 0) {
        nc_log("xgrid-xbased", "control: bind/listen failed");
        closesocket(s);
        return NULL;
    }
    struct sockaddr_in bound;
    int blen = sizeof(bound);
    if (getsockname(s, (struct sockaddr *)&bound, &blen) != 0) {
        closesocket(s);
        return NULL;
    }
    unsigned port = ntohs(bound.sin_port);
    FILE *f = fopen(g_control_path, "wb");
    if (f) {
        fprintf(f, "%u", port);
        fclose(f);
    }
    while (!atomic_load(&g_control_stop) && !atomic_load(&g_quit)) {
        fd_set rfds;
        FD_ZERO(&rfds);
        FD_SET(s, &rfds);
        struct timeval tv = {0, 500000};
        int r = select(0, &rfds, NULL, NULL, &tv);
        if (r <= 0) {
            continue;
        }
        SOCKET c = accept(s, NULL, NULL);
        if (c == INVALID_SOCKET) {
            continue;
        }
        control_client(c);
        closesocket(c);
    }
    closesocket(s);
    return NULL;
}
#else
static void *control_thread(void *arg) { (void)arg; return NULL; }
#endif

static void control_start(void)
{
    const char *path = getenv("XGRID_CONTROL_FILE");
    const char *token = getenv("XGRID_CONTROL_TOKEN");
    if (!path || !path[0] || !token || !token[0]) {
        return;
    }
#ifdef _WIN32
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
#endif
    snprintf(g_control_path, sizeof(g_control_path), "%s", path);
    snprintf(g_control_token, sizeof(g_control_token), "%s", token);
    pthread_create(&g_control_thread, NULL, control_thread, NULL);
}

static void control_stop(void)
{
    if (!g_control_path[0]) {
        return;
    }
    atomic_store(&g_control_stop, 1);
    pthread_join(g_control_thread, NULL);
    remove(g_control_path);
#ifdef _WIN32
    WSACleanup();
#endif
}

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

/* xbased's dashboard OSD is not part of the host: there is no overlay yet. */
void nc_osd_set_level(int level) { (void)level; }
int nc_osd_level(void) { return 0; }
void nc_osd_set_vcpu(pthread_t t) { (void)t; }
void nc_osd_tick(uint64_t presented) { (void)presented; }
float nc_osd_fps(void) { return 0.0f; }
bool nc_osd_panel(void) { return false; }
void nc_osd_draw(void) {}

/* ------------------------------------------------------------------ files */
static void join_path(char *out, size_t n, const char *base, const char *leaf)
{
    const size_t len = strlen(base);
    const bool sep = len > 0 && (base[len - 1] == '/' || base[len - 1] == '\\');
    snprintf(out, n, "%s%s%s", base, sep ? "" : "/", leaf);
}

static void mkdir_one(const char *path)
{
#ifdef _WIN32
    _mkdir(path);
#else
    mkdir(path, 0775);
#endif
}

static void make_dirs(const char *root)
{
    char p[2400];
    mkdir_one(root);
    for (int i = 0; i <= 2; i++) {
        snprintf(p, sizeof(p), "%s/Partition%d", root, i);
        mkdir_one(p);
    }
}

static void gpu_base(void)
{
    char base[2400];
    join_path(base, sizeof(base), g_data_dir, "hle");
    mkdir_one(g_data_dir);
    mkdir_one(base);
#ifdef _WIN32
    _putenv_s("XBASED_NATIVE_BASE", base);
#else
    setenv("XBASED_NATIVE_BASE", base, 1);
#endif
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

/* ------------------------------------------------------------------- main */
static void usage(void)
{
    fprintf(stderr,
            "usage: XGridCore2 [--data-dir DIR] [--width W] [--height H] [--fullscreen]\n"
            "                       <disc.iso|.chd|.cci|folder> [xbased options: scale=2 aspect=16:9 ...]\n");
}

int main(int argc, char *argv[])
{
#ifdef _WIN32
    xb_aslr_check();
#endif
    const char *disc = NULL;
    int width = 1280, height = 720;
    bool fullscreen = false;
    const char *data_opt = NULL;
    const char *scale_opt = NULL;
    const char *aspect = NULL;
    const char *upscale = NULL;
    const char *fxaa = NULL;
    const char *down = NULL;
    bool have_pads = false;

    for (int i = 1; i < argc; i++) {
        const char *a = argv[i];
        if (!strcmp(a, "--data-dir") && i + 1 < argc) {
            data_opt = argv[++i];
        } else if (!strcmp(a, "--width") && i + 1 < argc) {
            width = atoi(argv[++i]);
        } else if (!strcmp(a, "--height") && i + 1 < argc) {
            height = atoi(argv[++i]);
        } else if (!strcmp(a, "--fullscreen")) {
            fullscreen = true;
        } else if (!strcmp(a, "--help") || !strcmp(a, "-h")) {
            usage();
            return 0;
        } else if (!strncmp(a, "--scale=", 8)) {
            scale_opt = a + 8;
        } else if (!strcmp(a, "--scale") && i + 1 < argc) {
            scale_opt = argv[++i];
        } else if (!strcmp(a, "--aspect") && i + 1 < argc) {
            aspect = argv[++i];
        } else if (!strncmp(a, "--aspect=", 9)) {
            aspect = a + 9;
        } else if (!strcmp(a, "--upscale") && i + 1 < argc) {
            upscale = argv[++i];
        } else if (!strncmp(a, "--upscale=", 10)) {
            upscale = a + 10;
        } else if (!strcmp(a, "--fxaa") && i + 1 < argc) {
            fxaa = argv[++i];
        } else if (!strncmp(a, "--fxaa=", 7)) {
            fxaa = a + 7;
        } else if (!strcmp(a, "--downsample") && i + 1 < argc) {
            down = argv[++i];
        } else if (!strncmp(a, "--downsample=", 13)) {
            down = a + 13;
        } else if (a[0] == '-' && a[1] == '-') {
            fprintf(stderr, "unknown option %s\n", a);
            usage();
            return 2;
        } else if (!disc) {
            disc = a;
        } else {
            /* xbased core options, e.g. scale=2 audio=5.1 video=... */
            if (!strncmp(a, "pads=", 5)) {
                have_pads = true;
            }
            if (!nc_option(&g_opt, a)) {
                nc_log("xgrid-xbased", "ignoring unknown option %s", a);
            }
        }
    }
    if (!disc) {
        usage();
        return 2;
    }

    snprintf(g_disc, sizeof(g_disc), "%s", disc);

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
    snprintf(g_data_dir, sizeof(g_data_dir), "%s", data);
    {
        size_t dn = strlen(g_data_dir);
        if (dn && g_data_dir[dn - 1] != '/' && g_data_dir[dn - 1] != '\\') {
            snprintf(g_data_dir + dn, sizeof(g_data_dir) - dn, "/");
        }
    }
    gpu_base();

    if (!SDL_Init(SDL_INIT_VIDEO)) {
        nc_log("xgrid-xbased", "SDL video failed: %s", SDL_GetError());
        return 1;
    }
    nc_win_thread_name("window");
    SDL_SetHint(SDL_HINT_QUIT_ON_LAST_WINDOW_CLOSE, "0");

    SDL_Window *win = SDL_CreateWindow("Console2", width, height,
                                       SDL_WINDOW_RESIZABLE | SDL_WINDOW_HIGH_PIXEL_DENSITY);
    if (!win) {
        nc_log("xgrid-xbased", "window failed: %s", SDL_GetError());
        SDL_Quit();
        return 1;
    }
    SDL_PropertiesID props = SDL_GetWindowProperties(win);
#ifdef _WIN32
    g_win.hinstance = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER, NULL);
    g_win.hwnd = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WIN32_HWND_POINTER, NULL);
#else
    g_win.hinstance = NULL;
    g_win.hwnd = NULL;
#endif
    g_win.sdl_window = win;
    win_size();
    if (fullscreen) {
        SDL_SetWindowFullscreen(win, true);
    }
    SDL_ShowWindow(win);

    char why[512] = "";
    if (!nc_hle_gpu_init(why, sizeof(why))) {
        nc_log("xgrid-xbased", "no usable Vulkan device: %s", why);
        SDL_DestroyWindow(win);
        SDL_Quit();
        return 1;
    }
    if (!nc_present_init()) {
        nc_log("xgrid-xbased", "presenter init failed");
        SDL_DestroyWindow(win);
        SDL_Quit();
        return 1;
    }
    nc_present_prepare_start(&g_win);
    nc_vsync_start(g_win.hwnd);

    if (scale_opt) {
        int scale = atoi(scale_opt);
        nc_hle_set_render_scale(scale);
    }
    if (aspect) {
        nc_present_set_aspect(!strcmp(aspect, "4:3")       ? NC_ASPECT_4_3
                              : !strcmp(aspect, "16:9")    ? NC_ASPECT_16_9
                              : !strcmp(aspect, "stretch") ? NC_ASPECT_STRETCH
                                                           : NC_ASPECT_AUTO);
    }
    if (upscale) {
        nc_present_set_upscale(nc_upscale_from_name(upscale));
    }
    if (fxaa) {
        nc_present_set_fxaa(atoi(fxaa) != 0);
    }
    if (down) {
        nc_present_set_down(atoi(down));
    }
    if (!have_pads) {
        char pads[32];
        snprintf(pads, sizeof(pads), "pads=f");
        nc_option(&g_opt, pads);
    }
    nc_options_apply(&g_opt);
    nc_present_set_widescreen(g_opt.video >= 0 && (g_opt.video & NC_VIDEO_WIDESCREEN));
    nc_audio_set_volume(1.0f);
    nc_audio_set_paused(false);
    nc_speed_set(1);

    /* The hard disk folder (xbased's memfs) and the cache drives. */
    join_path(g_hdd, sizeof(g_hdd), g_data_dir, "hdd");
    make_dirs(g_hdd);
    nc_io_cache_drives_begin(g_hdd, false);
    nc_io_set_hdd_root(g_hdd);

    /* The title's disc: a folder opens its default.xbe. */
    {
        char xbe[2400];
        const char *open_path = nc_fold_xbe_path(g_disc, xbe, sizeof(xbe)) ? xbe : g_disc;
#ifdef _WIN32
        g_fd = _open(open_path, _O_RDONLY | _O_BINARY);
#else
        g_fd = open(open_path, O_RDONLY);
#endif
        if (g_fd < 0) {
            nc_log("xgrid-xbased", "cannot open disc %s", open_path);
            nc_present_run_end();
            SDL_DestroyWindow(win);
            SDL_Quit();
            return 1;
        }
    }

    nc_log("xgrid-xbased", "disc %s, hdd %s", g_disc, g_hdd);
    nc_present_run_reset();
    input_open();
    control_start();

    nc_core_fault_install(&g_core);
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setstacksize(&attr, 16u << 20);
    pthread_create(&g_core_thread, &attr, core_thread, NULL);
    pthread_attr_destroy(&attr);
    nc_osd_set_vcpu(g_core_thread);

    bool paused_applied = false;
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
            case SDL_EVENT_WINDOW_ENTER_FULLSCREEN:
            case SDL_EVENT_WINDOW_LEAVE_FULLSCREEN:
            case SDL_EVENT_DISPLAY_CURRENT_MODE_CHANGED:
                nc_vsync_look();
                break;
#endif
            case SDL_EVENT_KEY_DOWN:
                if (ev.key.key == SDLK_ESCAPE && (ev.key.mod & SDL_KMOD_CTRL)) {
                    atomic_store(&g_quit, 1);
                }
                break;
            default:
                break;
            }
        }
        if (atomic_load(&g_quit)) {
            break;
        }

        int fs = atomic_exchange(&g_fullscreen_req, -1);
        if (fs >= 0) {
            if (!!(SDL_GetWindowFlags(win) & SDL_WINDOW_FULLSCREEN) != (fs != 0)) {
                SDL_SetWindowFullscreen(win, fs != 0);
            }
        }
        int fx = atomic_exchange(&g_fxaa_req, -1);
        if (fx >= 0) {
            nc_present_set_fxaa(fx != 0);
        }
        int dn = atomic_exchange(&g_down_req, -1);
        if (dn >= 0) {
            nc_present_set_down(dn);
        }
        int speed = atomic_load(&g_speed_req);
        if (speed != atomic_load(&g_speed_cur)) {
            atomic_store(&g_speed_cur, speed);
            nc_speed_set((unsigned)speed);
            input_set_speed((unsigned)speed);
        }

        int state = atomic_load(&g_core_state);
        if (state < 0) {
            /* The guest quit or the boot failed; the run is over. */
            if (!atomic_load(&g_quit)) {
                const char *fatal = nc_hle_fatal();
                nc_log("xgrid-xbased", "core ended: %s", fatal ? fatal : "guest quit");
                if (g_core.kernel.quit) {
                    /* a title's quit to the dashboard: the host closes */
                }
            }
            atomic_store(&g_quit, 1);
            break;
        }
        if (state == 1) {
            bool want_pause = atomic_load(&g_pause_req) != 0;
            if (want_pause != paused_applied) {
                nc_kernel_set_paused(&g_core.kernel, want_pause);
                nc_audio_set_paused(want_pause);
                paused_applied = want_pause;
            }
            if (atomic_exchange(&g_step_req, 0) && paused_applied) {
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

        /* pads: the shell's section when present, else the keyboard */
        if (g_input_buf) {
            input_read_xgdi();
        } else {
            input_keyboard();
        }

        if (g_win.width <= 0 || !nc_present_frame(&g_win)) {
            SDL_Delay(8);
        }
    }

    nc_log("xgrid-xbased", "native core: the run ends");
    nc_hle_save_caches();
    nc_core_stop(&g_core, "xgrid fallback close");
    pthread_join(g_core_thread, NULL);
    nc_core_end(&g_core, false);
    nc_core_left_wait();
    nc_io_cache_drives_end();
    nc_present_run_end();
    input_close();
    control_stop();
    SDL_DestroyWindow(win);
    SDL_Quit();
    return 0;
}
