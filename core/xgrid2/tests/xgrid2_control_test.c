/*
 * XGrid fallback core host on xbased - control protocol parser tests.
 *
 * Standalone test for the dependency-free line parser/response encoder.
 */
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
#include "xgrid2_media.h"
#include "xgrid2_memory.h"
#include "xgrid2_mods.h"
#include "xgrid2_mouse.h"
#include "xgrid2_overlay.h"
#include "xgrid2_pacing.h"
#include "xgrid2_pad.h"
#include "xgrid2_preset.h"
#include "xgrid2_record.h"
#include "xgrid2_server.h"
#include "xgrid2_standalone.h"
#include "xgrid2_state.h"
#include "xgrid2_xgdi.h"
#include "xgrid2_session.h"
#include "xgrid2_xmu.h"
#include "xgrid-core/input/xgrid-input-latency.h"
#include "xgrid-core/settings/xgrid-settings.h"
#include "native/core/console_profile.h"
#include "native/cpu/cpu_pace.h"

#include <dirent.h>
#include <errno.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <direct.h>
#include <process.h>
#include <windows.h>
#define TEST_MKDIR(path) _mkdir(path)
#define TEST_RMDIR(path) _rmdir(path)
#define TEST_PID() ((unsigned)_getpid())
typedef SOCKET TestSocket;
#define TEST_INVALID_SOCKET INVALID_SOCKET
#define test_socket_close closesocket
#define test_socket_error() WSAGetLastError()
#define TEST_EINTR WSAEINTR
#else
#include <arpa/inet.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <sys/mman.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <unistd.h>
#define TEST_MKDIR(path) mkdir(path, 0700)
#define TEST_RMDIR(path) rmdir(path)
#define TEST_PID() ((unsigned)getpid())
typedef int TestSocket;
#define TEST_INVALID_SOCKET (-1)
#define test_socket_close close
#define test_socket_error() errno
#define TEST_EINTR EINTR
#endif

static int g_failures;

#define CHECK(cond)                                                                                \
    do {                                                                                           \
        if (!(cond)) {                                                                             \
            fprintf(stderr, "%s:%d: check failed: %s\n", __FILE__, __LINE__, #cond);               \
            g_failures++;                                                                          \
        }                                                                                          \
    } while (0)

static void test_base64(void)
{
    const char *text = "hello world";
    char *encoded = xgrid2_base64_encode(text, strlen(text));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        CHECK(strcmp(encoded, "aGVsbG8gd29ybGQ=") == 0);
        size_t length = 0;
        unsigned char *decoded = xgrid2_base64_decode(encoded, &length);
        CHECK(decoded != NULL && length == strlen(text));
        CHECK(decoded != NULL && memcmp(decoded, text, length) == 0);
        free(decoded);
        free(encoded);
    }
    CHECK(xgrid2_base64_decode("not-base64", NULL) == NULL);
}

static void test_parse_simple(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("PING", &req) == 0);
    CHECK(req.id == XGRID_CMD_PING && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("PAUSE 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PAUSE && req.args[0] == 1 && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("PAUSE 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("SPEED 8", &req) == 0);
    CHECK(req.id == XGRID_CMD_SPEED_SET && req.args[0] == 8);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SPEED_GET", &req) == 0);
    CHECK(req.id == XGRID_CMD_SPEED_GET && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("QUIT", &req) == 0);
    CHECK(req.quit_connection == 1);
    xgrid2_control_request_clear(&req);
}

static void test_cli_parse(void)
{
    Xgrid2CliOptions cli;
    char error[256] = "";

    char *minimal[] = { "XGridCore2", "game.iso" };
    CHECK(xgrid2_cli_parse(2, minimal, &cli, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(cli.disc != NULL && strcmp(cli.disc, "game.iso") == 0);
    CHECK(cli.width == 1280 && cli.height == 720);
    CHECK(cli.media_readahead == 2);
    CHECK(!cli.help && !cli.media_service && !cli.dashboard && !cli.fullscreen);
    CHECK(!cli.fullscreen_exclusive);
    CHECK(cli.vsync == NULL && cli.fit == NULL);
    CHECK(cli.extra_count == 0 && !cli.have_pads);

    char *all[] = {
        "XGridCore2",
        "--data-dir", "data",
        "--screenshot-dir", "shots",
        "--state-dir", "states",
        "--mods-dir", "mods",
        "--texture-packs", "packs.txt",
        "--texture-dump-dir=dumps",
        "--width", "960",
        "--height", "540",
        "--fullscreen",
        "--fullscreen-exclusive",
        "--scale=2",
        "--aspect", "16:9",
        "--fit", "center",
        "--upscale=fsr",
        "--fxaa", "1",
        "--downsample=2",
        "--vsync", "0",
        "--present-mode", "mailbox",
        "--hdr-mode", "scrg",
        "--paper-white", "300",
        "--peak-white=1500",
        "--tone-map", "soft",
        "--filter", "5",
        "--color", "10", "-20", "30", "140",
        "--crop", "4", "5", "6", "7",
        "--overscan", "-8",
        "--anisotropy", "16",
        "--preset", "crt/crt-geom.slangp",
        "--preset-params", "CRTgamma=2.4",
        "--vulkan-device=AMD Radeon RX 7900 XTX",
        "--controller-kinds", "gamepad,steering_wheel,light_gun,steel_battalion",
        "--cpu-clock", "stock",
        "--media-readahead", "3",
        "--volume", "0.5",
        "--audio-wav", "capture.wav",
        "--audio-device", "Speakers",
        "--voice-workers", "4",
        "--mu", "0:0:C:\\cards\\player1-a.img",
        "--mu=3:1:cards/player4-b.img",
        "game.chd",
        "ram=128",
        "pads=f",
    };
    CHECK(xgrid2_cli_parse((int)(sizeof(all) / sizeof(all[0])), all, &cli,
                           error, sizeof(error)) == 0);
    CHECK(cli.data_dir != NULL && strcmp(cli.data_dir, "data") == 0);
    CHECK(cli.screenshot_dir != NULL && strcmp(cli.screenshot_dir, "shots") == 0);
    CHECK(cli.state_dir != NULL && strcmp(cli.state_dir, "states") == 0);
    CHECK(cli.mods_dir != NULL && strcmp(cli.mods_dir, "mods") == 0);
    CHECK(cli.texture_packs != NULL && strcmp(cli.texture_packs, "packs.txt") == 0);
    CHECK(cli.texture_dump_dir != NULL && strcmp(cli.texture_dump_dir, "dumps") == 0);
    CHECK(cli.width == 960 && cli.height == 540 && cli.fullscreen);
    CHECK(cli.fullscreen_exclusive);
    CHECK(cli.scale != NULL && strcmp(cli.scale, "2") == 0);
    CHECK(cli.aspect != NULL && strcmp(cli.aspect, "16:9") == 0);
    CHECK(cli.fit != NULL && strcmp(cli.fit, "center") == 0);
    CHECK(cli.upscale != NULL && strcmp(cli.upscale, "fsr") == 0);
    CHECK(cli.fxaa != NULL && strcmp(cli.fxaa, "1") == 0);
    CHECK(cli.downsample != NULL && strcmp(cli.downsample, "2") == 0);
    CHECK(cli.vsync != NULL && strcmp(cli.vsync, "0") == 0);
    CHECK(cli.present_mode != NULL && strcmp(cli.present_mode, "mailbox") == 0);
    CHECK(cli.hdr_mode == 2);
    CHECK(cli.paper_white == 300 && cli.peak_white == 1500 && cli.tone_map == 1);
    CHECK(cli.filter != NULL && strcmp(cli.filter, "5") == 0);
    CHECK(cli.color[0] != NULL && strcmp(cli.color[0], "10") == 0);
    CHECK(cli.color[3] != NULL && strcmp(cli.color[3], "140") == 0);
    CHECK(cli.crop[0] != NULL && strcmp(cli.crop[0], "4") == 0);
    CHECK(cli.crop[3] != NULL && strcmp(cli.crop[3], "7") == 0);
    CHECK(cli.overscan != NULL && strcmp(cli.overscan, "-8") == 0);
    CHECK(cli.anisotropy != NULL && strcmp(cli.anisotropy, "16") == 0);
    CHECK(cli.preset != NULL && strcmp(cli.preset, "crt/crt-geom.slangp") == 0);
    CHECK(cli.preset_params != NULL && strcmp(cli.preset_params, "CRTgamma=2.4") == 0);
    CHECK(cli.vulkan_device != NULL &&
          strcmp(cli.vulkan_device, "AMD Radeon RX 7900 XTX") == 0);
    CHECK(cli.controller_kinds != NULL &&
          strcmp(cli.controller_kinds, "gamepad,steering_wheel,light_gun,steel_battalion") == 0);
    CHECK(cli.cpu_clock != NULL && strcmp(cli.cpu_clock, "stock") == 0);
    CHECK(cli.media_readahead == 3);
    CHECK(cli.volume != NULL && strcmp(cli.volume, "0.5") == 0);
    CHECK(cli.audio_wav != NULL && strcmp(cli.audio_wav, "capture.wav") == 0);
    CHECK(cli.audio_device != NULL && strcmp(cli.audio_device, "Speakers") == 0);
    CHECK(cli.voice_workers != NULL && strcmp(cli.voice_workers, "4") == 0);
    CHECK(cli.memory_unit_count == 2);
    CHECK(cli.memory_units[0].player == 0 && cli.memory_units[0].slot == 0 &&
          strcmp(cli.memory_units[0].path, "C:\\cards\\player1-a.img") == 0);
    CHECK(cli.memory_units[1].player == 3 && cli.memory_units[1].slot == 1 &&
          strcmp(cli.memory_units[1].path, "cards/player4-b.img") == 0);
    CHECK(cli.disc != NULL && strcmp(cli.disc, "game.chd") == 0);
    CHECK(cli.extra_count == 2);
    CHECK(strcmp(cli.extra[0], "ram=128") == 0);
    CHECK(strcmp(cli.extra[1], "pads=f") == 0);
    CHECK(cli.have_pads && !cli.dashboard);

    char *dashboard[] = { "XGridCore2", "--dashboard" };
    CHECK(xgrid2_cli_parse(2, dashboard, &cli, error, sizeof(error)) == 0);
    CHECK(cli.dashboard && cli.disc == NULL && cli.extra_count == 0);
    char *dashboard_none[] = { "XGridCore2", "--dashboard", "none", "ram=64" };
    CHECK(xgrid2_cli_parse(4, dashboard_none, &cli, error, sizeof(error)) == 0);
    CHECK(cli.dashboard && cli.disc != NULL && strcmp(cli.disc, "none") == 0);
    CHECK(cli.extra_count == 1 && strcmp(cli.extra[0], "ram=64") == 0);
    char *dashboard_disc[] = { "XGridCore2", "--dashboard", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(3, dashboard_disc, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--dashboard") != NULL);

    char *vsync_eq[] = { "XGridCore2", "--vsync=1", "game.iso" };
    CHECK(xgrid2_cli_parse(3, vsync_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.vsync != NULL && strcmp(cli.vsync, "1") == 0);
    CHECK(cli.disc != NULL && strcmp(cli.disc, "game.iso") == 0);

    char *bad_vsync[] = { "XGridCore2", "--vsync=2", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(3, bad_vsync, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--vsync") != NULL);

    char *present_eq[] = { "XGridCore2", "--present-mode=immediate", "game.iso" };
    CHECK(xgrid2_cli_parse(3, present_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.present_mode != NULL && strcmp(cli.present_mode, "immediate") == 0);
    char *bad_present[] = { "XGridCore2", "--present-mode=scanline", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(3, bad_present, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--present-mode") != NULL);

    char *cpu_clock_eq[] = { "XGridCore2", "--cpu-clock=boost", "game.iso" };
    CHECK(xgrid2_cli_parse(3, cpu_clock_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.cpu_clock != NULL && strcmp(cli.cpu_clock, "boost") == 0);
    char *bad_cpu_clock[] = { "XGridCore2", "--cpu-clock", "turbo", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_cpu_clock, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--cpu-clock") != NULL);

    char *readahead_eq[] = { "XGridCore2", "--media-readahead=0", "game.iso" };
    CHECK(xgrid2_cli_parse(3, readahead_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.media_readahead == 0);
    char *readahead_space[] = { "XGridCore2", "--media-readahead", "4", "game.iso" };
    CHECK(xgrid2_cli_parse(4, readahead_space, &cli, error, sizeof(error)) == 0);
    CHECK(cli.media_readahead == 4);
    char *bad_readahead[] = { "XGridCore2", "--media-readahead", "5", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_readahead, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--media-readahead") != NULL);

    char *hdr_defaults[] = { "XGridCore2", "game.iso" };
    CHECK(xgrid2_cli_parse(2, hdr_defaults, &cli, error, sizeof(error)) == 0);
    CHECK(cli.hdr_mode == 0 && cli.paper_white == 200 && cli.peak_white == 1000 && cli.tone_map == 0);
    char *hdr_eq[] = { "XGridCore2", "--hdr-mode=hdr10", "--paper-white=400",
                       "--peak-white=1200", "--tone-map=clip", "game.iso" };
    CHECK(xgrid2_cli_parse(6, hdr_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.hdr_mode == 1 && cli.paper_white == 400 && cli.peak_white == 1200 && cli.tone_map == 0);
    char *hdr_off[] = { "XGridCore2", "--hdr-mode", "off", "--tone-map", "soft", "game.iso" };
    CHECK(xgrid2_cli_parse(6, hdr_off, &cli, error, sizeof(error)) == 0);
    CHECK(cli.hdr_mode == 0 && cli.tone_map == 1);
    char *bad_hdr[] = { "XGridCore2", "--hdr-mode", "dolby", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_hdr, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--hdr-mode") != NULL);
    char *bad_paper[] = { "XGridCore2", "--paper-white", "99", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_paper, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--paper-white") != NULL);
    char *bad_peak[] = { "XGridCore2", "--peak-white", "399", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_peak, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--peak-white") != NULL);
    char *bad_tone[] = { "XgridCore2", "--tone-map", "hable", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_tone, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--tone-map") != NULL);

    char *fit_eq[] = { "XGridCore2", "--fit=stretch", "--aspect=native", "game.iso" };
    CHECK(xgrid2_cli_parse(4, fit_eq, &cli, error, sizeof(error)) == 0);
    CHECK(cli.fit != NULL && strcmp(cli.fit, "stretch") == 0);
    CHECK(cli.aspect != NULL && strcmp(cli.aspect, "native") == 0);
    char *bad_fit[] = { "XGridCore2", "--fit=zoom", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(3, bad_fit, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--fit") != NULL);

    char *dashdash[] = { "XGridCore2", "--", "game.iso", "ram=64" };
    CHECK(xgrid2_cli_parse(4, dashdash, &cli, error, sizeof(error)) == 0);
    CHECK(cli.disc != NULL && strcmp(cli.disc, "game.iso") == 0);
    CHECK(cli.extra_count == 1 && strcmp(cli.extra[0], "ram=64") == 0);

    char *xcheat[] = {
        "XGridCore2",
        "game.iso",
        "xcheat=C:\\trainers\\4D530004\\test.etm|10",
    };
    CHECK(xgrid2_cli_parse(3, xcheat, &cli, error, sizeof(error)) == 0);
    CHECK(cli.disc != NULL && strcmp(cli.disc, "game.iso") == 0);
    CHECK(cli.extra_count == 1 &&
          strcmp(cli.extra[0], "xcheat=C:\\trainers\\4D530004\\test.etm|10") == 0);

    char *help[] = { "XGridCore2", "--help", "--bogus" };
    CHECK(xgrid2_cli_parse(3, help, &cli, error, sizeof(error)) == 0);
    CHECK(cli.help);

    char *service[] = { "XGridCore2", "-media-service" };
    CHECK(xgrid2_cli_parse(2, service, &cli, error, sizeof(error)) == 0);
    CHECK(cli.media_service && cli.disc == NULL);

    char *empty[] = { "XGridCore2" };
    CHECK(xgrid2_cli_parse(1, empty, &cli, error, sizeof(error)) == 0);
    CHECK(cli.disc == NULL);

    char *unknown[] = { "XGridCore2", "--bogus" };
    CHECK(xgrid2_cli_parse(2, unknown, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--bogus") != NULL);

    char *missing[] = { "XGridCore2", "--width" };
    CHECK(xgrid2_cli_parse(2, missing, &cli, error, sizeof(error)) != 0);

    char *bad_mu_slot[] = { "XGridCore2", "--mu", "0:2:card.img", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(4, bad_mu_slot, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "--mu") != NULL);
    char *bad_mu_player[] = { "XGridCore2", "--mu=4:0:card.img", "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(3, bad_mu_player, &cli, error, sizeof(error)) != 0);
    char *bad_mu_path[] = { "XGridCore2", "--mu", "0:0:", "game.iso" };
    CHECK(xgrid2_cli_parse(4, bad_mu_path, &cli, error, sizeof(error)) != 0);
    char *duplicate_mu[] = { "XGridCore2", "--mu", "1:0:a.img", "--mu", "1:0:b.img",
                             "game.iso" };
    error[0] = '\0';
    CHECK(xgrid2_cli_parse(6, duplicate_mu, &cli, error, sizeof(error)) != 0);
    CHECK(strstr(error, "duplicate") != NULL);
    char *missing_mu[] = { "XGridCore2", "--mu" };
    CHECK(xgrid2_cli_parse(2, missing_mu, &cli, error, sizeof(error)) != 0);

    char *many[XGRID2_CLI_MAX_EXTRA_OPTIONS + 6];
    many[0] = "XGridCore2";
    many[1] = "game.iso";
    for (int i = 0; i < XGRID2_CLI_MAX_EXTRA_OPTIONS + 1; i++) {
        many[2 + i] = "ram=64";
    }
    CHECK(xgrid2_cli_parse(XGRID2_CLI_MAX_EXTRA_OPTIONS + 3, many, &cli,
                           error, sizeof(error)) != 0);
    CHECK(strstr(error, "too many core options") != NULL);
}

static void test_session_run_end(void)
{
    CHECK(xgrid2_run_end_action(false, false, false, false) ==
          XGRID2_RUN_END_QUIT);
    CHECK(xgrid2_run_end_action(false, false, true, false) ==
          XGRID2_RUN_END_RELAUNCH);
    CHECK(xgrid2_run_end_action(false, false, false, true) ==
          XGRID2_RUN_END_DASHBOARD);
    CHECK(xgrid2_run_end_action(false, false, true, true) ==
          XGRID2_RUN_END_RELAUNCH);
    CHECK(xgrid2_run_end_action(true, false, true, true) ==
          XGRID2_RUN_END_QUIT);
    CHECK(xgrid2_run_end_action(false, true, true, true) ==
          XGRID2_RUN_END_QUIT);
}

static void test_disc_parse(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("DISC STATUS", &req) == 0);
    CHECK(req.id == XGRID_CMD_DISC_STATUS && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("DISC ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_DISC_ERROR && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("DISC EJECT", &req) == 0);
    CHECK(req.id == XGRID_CMD_DISC_EJECT && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);

    const char *path = "C:\\games\\disc iso.chd";
    char *encoded = xgrid2_base64_encode(path, strlen(path));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "DISC LOAD %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_DISC_LOAD &&
              req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }

    CHECK(xgrid2_control_parse_line("DISC LOAD not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISC LOAD", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISC EJECT extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISC UNKNOWN", &req) != 0);
}

static void test_xmu_parse(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("XMU STATUS", &req) == 0);
    CHECK(req.id == XGRID_CMD_XMU_STATUS && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("XMU ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_XMU_ERROR && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("XMU DETACH 2:1", &req) == 0);
    CHECK(req.id == XGRID_CMD_XMU_DETACH && req.result == XGRID2_RESULT_PLAIN);
    CHECK(req.argc == 2 && req.args[0] == 2 && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("XMU ATTACHED 0:1", &req) == 0);
    CHECK(req.id == XGRID_CMD_XMU_ATTACHED && req.result == XGRID2_RESULT_INT);
    CHECK(req.argc == 2 && req.args[0] == 0 && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("XMU PATH 3:0", &req) == 0);
    CHECK(req.id == XGRID_CMD_XMU_PATH && req.result == XGRID2_RESULT_STRING);
    CHECK(req.argc == 2 && req.args[0] == 3 && req.args[1] == 0);
    xgrid2_control_request_clear(&req);

    const char *path = "C:\\cards\\player1-a.img";
    char *encoded = xgrid2_base64_encode(path, strlen(path));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "XMU ATTACH 1:0:%s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_XMU_ATTACH &&
              req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.argc == 2 && req.args[0] == 1 && req.args[1] == 0);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "XMU ATTACH 1:0:%s:extra", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        free(encoded);
    }

    CHECK(xgrid2_control_parse_line("XMU ATTACH 1:0", &req) != 0);
    CHECK(xgrid2_control_parse_line("XMU ATTACH 1:0:not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("XMU DETACH 1", &req) != 0);
    CHECK(xgrid2_control_parse_line("XMU DETACH -1:0", &req) != 0);
    CHECK(xgrid2_control_parse_line("XMU ATTACHED 0:1:extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("XMU UNKNOWN 0:0", &req) != 0);
}

static void test_stats_and_events(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("STATS", &req) == 0);
    CHECK(req.id == XGRID_CMD_STATS && req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("STATS_SUBSCRIBE 100", &req) == 0);
    CHECK(req.id == XGRID_CMD_STATS_SUBSCRIBE && req.args[0] == 100);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("STATS_SUBSCRIBE 60001", &req) != 0);
    CHECK(xgrid2_control_parse_line("EVENTS 12", &req) == 0);
    CHECK(req.id == XGRID_CMD_EVENTS && req.argc == 1 && req.args[0] == 12 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DIAGNOSTICS", &req) == 0);
    CHECK(req.id == XGRID_CMD_DIAGNOSTICS && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    xgrid2_event_emit(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                      XGRID_EVENT_CODE_HOST_SHORTCUT, "ui", 4,
                      "Shell shortcut pressed in the game window");
    size_t length = 0;
    char *json = xgrid2_events_recent_json(8, &length);
    CHECK(json != NULL && length > 0);
    if (json != NULL) {
        CHECK(strstr(json, "\"code\":17") != NULL);
        CHECK(strstr(json, "\"value\":4") != NULL);
        CHECK(strstr(json, "\"subsystem\":\"ui\"") != NULL);
        CHECK(strstr(json, "Shell shortcut pressed in the game window") != NULL);
        free(json);
    }
}

static void test_beam_subframes(void)
{
    CHECK(xgrid2_preset_is_beam("subframe-bfi/crt-beam-simulator.slangp"));
    CHECK(xgrid2_preset_is_beam("C:\\presets\\subframe-bfi\\crt-beam-simulator.slangp"));
    CHECK(xgrid2_preset_is_beam("C:/X/CRT-BEAM-SIMULATOR.SLANGP"));
    CHECK(xgrid2_preset_is_beam("crt/crt-beam-simulator.slangp"));
    CHECK(!xgrid2_preset_is_beam("crt/crt-beam-simulator.slang"));
    CHECK(!xgrid2_preset_is_beam("crt/crt-lottes.slangp"));
    CHECK(!xgrid2_preset_is_beam(""));
    CHECK(!xgrid2_preset_is_beam(NULL));

    CHECK(xgrid2_preset_subframe_count(true, 1, 2) == 2);
    CHECK(xgrid2_preset_subframe_count(true, 1, 8) == 8);
    CHECK(xgrid2_preset_subframe_count(true, 1, 1) == 1);
    CHECK(xgrid2_preset_subframe_count(true, 1, 9) == 1);
    CHECK(xgrid2_preset_subframe_count(true, 1, 0) == 1);
    CHECK(xgrid2_preset_subframe_count(true, 4, 4) == 1);
    CHECK(xgrid2_preset_subframe_count(false, 1, 4) == 1);

    bool signal = false;
    const char *alias = xgrid2_preset_alias_path(
        "signal/ntsc-composite.slangp", &signal);
    CHECK(alias != NULL && signal &&
          strcmp(alias, "ntsc/shaders/decoupled-guest/decoupled-guest-advanced-ntsc 1-Composite.slangp") == 0);
    alias = xgrid2_preset_alias_path("SIGNAL\\NTSC-SVIDEO.SLANGP", &signal);
    CHECK(alias != NULL && signal &&
          strcmp(alias, "ntsc/decoupled-guest-advanced-ntsc 0-Svideo.slangp") == 0);
    alias = xgrid2_preset_alias_path("signal/ntsc-rf.slangp", &signal);
    CHECK(alias != NULL && signal &&
          strcmp(alias, "ntsc/decoupled-guest-advanced-ntsc 2-RF.slangp") == 0);
    alias = xgrid2_preset_alias_path("signal/pal-composite.slangp", &signal);
    CHECK(alias != NULL && signal &&
          strcmp(alias, "pal/shaders/decoupled-guest/decoupled-guest-advanced-pal 2-Composite.slangp") == 0);
    CHECK(xgrid2_preset_alias_path("crt/crt-lottes.slangp", &signal) == NULL && !signal);
    CHECK(xgrid2_preset_alias_path(NULL, &signal) == NULL && !signal);
}

static void test_host_hotkeys(void)
{
    Xgrid2HostKeyAction action =
        xgrid2_host_key_action(XGRID2_HOST_KEY_F6, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SHORTCUT && action.shortcut == 1);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F7, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SHORTCUT && action.shortcut == 2);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F9, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SHORTCUT && action.shortcut == 3);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_P, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SHORTCUT && action.shortcut == 4);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F10, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SHORTCUT && action.shortcut == 5);

    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F8, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SCREENSHOT);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F11, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_SPACE, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_SPEED_CYCLE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_RETURN, false, true, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_RETURN, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);

    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F6, false, false, false, true);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F6, true, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_F8, false, false, true, false);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_SPACE, false, true, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);
    action = xgrid2_host_key_action(XGRID2_HOST_KEY_OTHER, false, false, false, false);
    CHECK(action.action == XGRID2_HOST_ACTION_NONE);
}

static void test_display(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("DISPLAY FXAA 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FXAA && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("WINDOW EXCLUSIVE 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_WINDOW_EXCLUSIVE && req.argc == 1 && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("WINDOW EXCLUSIVE 0", &req) == 0);
    CHECK(req.id == XGRID_CMD_WINDOW_EXCLUSIVE && req.args[0] == 0);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("WINDOW EXCLUSIVE 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("WINDOW EXCLUSIVE", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY DOWNSAMPLE 4", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_DOWNSAMPLE && req.args[0] == 4);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY DOWNSAMPLE 3", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY CROP 1 2 3 4", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_CROP && req.argc == 4 && req.args[2] == 3);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY CROP 97 0 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY GEOMETRY 1 -20", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_GEOMETRY && req.args[0] == 1 && req.args[1] == -20);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT auto scale", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_ASPECT && req.argc == 2 &&
          req.args[0] == 0 && req.args[1] == 0);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT 4x3 center", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_ASPECT && req.args[0] == 2 &&
          req.args[1] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT 16:9 stretch", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_ASPECT && req.args[0] == 3 &&
          req.args[1] == 2);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT 4:3 native", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT 5x4 scale", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT 4x3 stretchy", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT auto", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY ASPECT auto scale extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY ANISOTROPY 8", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_ANISOTROPY && req.args[0] == 8);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ANISOTROPY 3", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY COLOR -100 50 0 300", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_COLOR && req.args[3] == 300);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FILTER 12", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FILTER && req.args[0] == 12);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FPS_OVERLAY && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY DIAGNOSTIC 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY DIAGNOSTIC 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY INPUT-OVERLAY 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_INPUT_OVERLAY && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY STATS-OVERLAY 0", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_STATS_OVERLAY && req.args[0] == 0);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-POSITION 3", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.argc == 2 &&
          req.args[0] == 0 && req.args[1] == 3);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-SCALE 4", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.args[0] == 1 && req.args[1] == 4);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-OPACITY 20", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.args[0] == 2 && req.args[1] == 20);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-OPACITY 19", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-DETAIL 2", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.args[0] == 3 && req.args[1] == 2);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-DETAIL 3", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-INTERVAL 2000", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.args[0] == 4 && req.args[1] == 2000);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-INTERVAL 99", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-MARGIN 96", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_OVERLAY && req.args[0] == 5 && req.args[1] == 96);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-MARGIN 97", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY-UNKNOWN 1", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY FPS -1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FPS_LIMIT && req.args[0] == -1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FPS 0", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FPS_LIMIT && req.args[0] == 0);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FPS 1000", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FPS_LIMIT && req.args[0] == 1000);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FPS -2", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY FPS 1001", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY FRAMESKIP 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FRAME_SKIP && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FRAMESKIP 0", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FRAME_SKIP && req.args[0] == 0);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FRAMESKIP 2", &req) != 0);

    char *encoded = xgrid2_base64_encode("crt/crt-geom.slangp", 19);
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "DISPLAY PRESET %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_PRESENT_PRESET && req.text != NULL);
        CHECK(req.text != NULL && strcmp(req.text, "crt/crt-geom.slangp") == 0);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
}

static void test_snapshot(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("SNAPSHOT REFRESH", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_REFRESH && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT STATUS", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_STATUS && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT COUNT", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_COUNT && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_ERROR && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT NAME 3", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_NAME && req.argc == 1 && req.args[0] == 3 &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT SIZE 2", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_SIZE && req.args[0] == 2 &&
          req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT NAME -1", &req) != 0);

    char *encoded = xgrid2_base64_encode("xgrid-slot-4D530002-1", strlen("xgrid-slot-4D530002-1"));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "SNAPSHOT SAVE %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_SAVE && req.text != NULL);
        CHECK(req.text != NULL && strcmp(req.text, "xgrid-slot-4D530002-1") == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "SNAPSHOT LOAD %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_LOAD && req.text != NULL);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "SNAPSHOT DELETE %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_DELETE && req.text != NULL);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
    CHECK(xgrid2_control_parse_line("SNAPSHOT SAVE not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("SNAPSHOT UNKNOWN", &req) != 0);

    CHECK(xgrid2_snapshot_name_valid("xgrid-slot-4D530002-1"));
    CHECK(xgrid2_snapshot_name_valid("xgrid-session_backup.1"));
    CHECK(!xgrid2_snapshot_name_valid(""));
    CHECK(!xgrid2_snapshot_name_valid("../escape"));
    CHECK(!xgrid2_snapshot_name_valid("a/b"));
    CHECK(!xgrid2_snapshot_name_valid("a b"));
    CHECK(!xgrid2_snapshot_name_valid(".hidden"));
    char path[128];
    CHECK(xgrid2_snapshot_build_path("/data/states", "xgrid-session", path, sizeof(path)) == 0);
    CHECK(strcmp(path, "/data/states/xgrid-session.hxs") == 0);
    CHECK(xgrid2_snapshot_build_path("/data/states/", "xgrid-session", path, sizeof(path)) == 0);
    CHECK(strcmp(path, "/data/states/xgrid-session.hxs") == 0);
    CHECK(xgrid2_snapshot_build_path("/data/states", "../escape", path, sizeof(path)) != 0);

    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char dir[512];
    snprintf(dir, sizeof(dir), "%s/xgrid2-state-test-%u", tmp, TEST_PID());
    if (TEST_MKDIR(dir) == 0) {
        static const char *const files[][2] = { { "b-slot", "12345" },
                                                { "a-slot", "x" } };
        char full[1024];
        for (size_t i = 0; i < 2; i++) {
            CHECK(xgrid2_snapshot_build_path(dir, files[i][0], full, sizeof(full)) == 0);
            FILE *f = fopen(full, "wb");
            CHECK(f != NULL);
            if (f != NULL) {
                CHECK(fwrite(files[i][1], 1, strlen(files[i][1]), f) == strlen(files[i][1]));
                fclose(f);
            }
        }
        char note[640];
        snprintf(note, sizeof(note), "%s/notes.txt", dir);
        FILE *other = fopen(note, "wb");
        CHECK(other != NULL);
        if (other != NULL) {
            fputs("ignore", other);
            fclose(other);
        }

        char directory_state[1024];
        snprintf(directory_state, sizeof(directory_state), "%s/c-slot.hxs", dir);
        CHECK(TEST_MKDIR(directory_state) == 0);

        Xgrid2Snapshot *items = NULL;
        size_t count = 0;
        CHECK(xgrid2_snapshot_list(dir, &items, &count) == 0);
        CHECK(count == 2);
        if (count == 2) {
            CHECK(strcmp(items[0].name, "a-slot") == 0 && items[0].size == 1);
            CHECK(strcmp(items[1].name, "b-slot") == 0 && items[1].size == 5);
        }
        xgrid2_snapshot_list_free(items, count);

        for (size_t i = 0; i < 2; i++) {
            CHECK(xgrid2_snapshot_build_path(dir, files[i][0], full, sizeof(full)) == 0);
            remove(full);
        }
        remove(note);
        TEST_RMDIR(directory_state);
        TEST_RMDIR(dir);
    }
}

static void test_memory(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("MEMORY SIZE", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_SIZE && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 4096 64", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_READ && req.argc == 2 &&
          req.args[0] == 4096 && req.args[1] == 64 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 4294967295 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_READ &&
          (uint32_t)req.args[0] == UINT32_MAX && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0 1048577", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ -1 4", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0 4x", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0", &req) != 0);

    const unsigned char payload[] = { 0x00, 0x5a, 0x00, 0xff };
    char *encoded = xgrid2_base64_encode(payload, sizeof(payload));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "MEMORY WRITE 4096 %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_MEMORY_WRITE && req.argc == 1 &&
              req.args[0] == 4096 && req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.data != NULL && req.data_length == sizeof(payload));
        CHECK(req.data != NULL &&
              memcmp(req.data, payload, sizeof(payload)) == 0);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
    CHECK(xgrid2_control_parse_line("MEMORY WRITE 4096 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY WRITE -1 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY WRITE 4096", &req) != 0);

    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 67108864", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_HASH && req.argc == 2 &&
          req.args[0] == 0 && req.args[1] == 67108864 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 4294967295", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_HASH &&
          (uint32_t)req.args[1] == UINT32_MAX);
    xgrid2_control_request_clear(&req);

    const uint32_t ram = 64u << 20;
    CHECK(xgrid2_memory_range_check(ram, 0, 16, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_OK);
    CHECK(xgrid2_memory_range_check(ram, ram - 4, 4, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_OK);
    CHECK(xgrid2_memory_range_check(ram, ram - 4, 5, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(ram, UINT32_MAX, 1, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(ram, 0, XGRID2_MEMORY_MAX_TRANSFER + 1,
                                    XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(0, 0, 1, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_NOT_READY);
    CHECK(xgrid2_memory_hash("", 0) == 0x811c9dc5u);
    CHECK(xgrid2_memory_hash("hello", 5) == 0x4f9f2cabu);
}

static void test_audio(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("AUDIO", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 0 &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO REOPEN", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 3 &&
          req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO BACKEND sdl", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 1 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "sdl") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO DEVICE USB Headset", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 2 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "USB Headset") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO DEVICE", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 2 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO VOLUME 0.5", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 4 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "0.5") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO BACKEND", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO REOPEN extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO BACKEND sdl extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO VOLUME", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO VOLUME 0.5 extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO UNKNOWN", &req) != 0);
}

typedef struct TestAudioHost {
    char device[256];
    float volume;
    int set_calls;
    int reopen_calls;
    int set_volume_calls;
    bool reopen_result;
} TestAudioHost;

static void test_audio_host_set_device(const char *name, void *context)
{
    TestAudioHost *host = context;
    host->set_calls++;
    snprintf(host->device, sizeof(host->device), "%s", name);
}

static bool test_audio_host_reopen(void *context)
{
    TestAudioHost *host = context;
    host->reopen_calls++;
    return host->reopen_result;
}

static void test_audio_host_set_volume(float volume, void *context)
{
    TestAudioHost *host = context;
    host->set_volume_calls++;
    host->volume = volume;
}

static void test_audio_module(void)
{
    CHECK(!xgrid2_audio_device_valid(NULL));
    CHECK(!xgrid2_audio_device_valid(""));
    CHECK(!xgrid2_audio_device_valid("USB,Headset"));
    CHECK(!xgrid2_audio_device_valid("USB\nHeadset"));
    CHECK(!xgrid2_audio_device_valid("USB\rHeadset"));
    char too_long[XGRID2_AUDIO_DEVICE_MAX + 2];
    memset(too_long, 'a', sizeof(too_long) - 1u);
    too_long[sizeof(too_long) - 1u] = '\0';
    CHECK(!xgrid2_audio_device_valid(too_long));
    too_long[XGRID2_AUDIO_DEVICE_MAX] = '\0';
    CHECK(xgrid2_audio_device_valid(too_long));
    CHECK(xgrid2_audio_device_valid("Speakers (USB Audio)"));

    Xgrid2Audio audio;
    TestAudioHost state;
    memset(&state, 0, sizeof(state));
    const Xgrid2AudioHost host = {
        .set_device = test_audio_host_set_device,
        .reopen = test_audio_host_reopen,
        .set_volume = test_audio_host_set_volume,
        .context = &state,
    };

    xgrid2_audio_init(&audio, NULL);
    CHECK(strcmp(xgrid2_audio_device(&audio), "") == 0);
    CHECK(strcmp(xgrid2_audio_device(NULL), "") == 0);
    xgrid2_audio_init(&audio, "USB Headset");
    CHECK(strcmp(xgrid2_audio_device(&audio), "USB Headset") == 0);
    xgrid2_audio_init(&audio, "bad,device");
    CHECK(strcmp(xgrid2_audio_device(&audio), "") == 0);

    CHECK(xgrid2_audio_set_device(&audio, "Speakers (USB Audio)", &host));
    CHECK(strcmp(xgrid2_audio_device(&audio), "Speakers (USB Audio)") == 0);
    CHECK(state.set_calls == 1);
    CHECK(strcmp(state.device, "Speakers (USB Audio)") == 0);

    CHECK(!xgrid2_audio_set_device(&audio, "", &host));
    CHECK(!xgrid2_audio_set_device(&audio, "bad\nname", &host));
    CHECK(strcmp(xgrid2_audio_device(&audio), "Speakers (USB Audio)") == 0);
    CHECK(state.set_calls == 1);

    CHECK(xgrid2_audio_clear_device(&audio, &host));
    CHECK(strcmp(xgrid2_audio_device(&audio), "") == 0);
    CHECK(state.set_calls == 2);
    CHECK(strcmp(state.device, "") == 0);
    CHECK(xgrid2_audio_clear_device(&audio, NULL));
    CHECK(!xgrid2_audio_clear_device(NULL, &host));

    CHECK(xgrid2_audio_set_volume(&host, 0.5f));
    CHECK(state.set_volume_calls == 1);
    CHECK(state.volume > 0.49f && state.volume < 0.51f);
    CHECK(!xgrid2_audio_set_volume(&host, -0.1f));
    CHECK(!xgrid2_audio_set_volume(&host, 1.1f));
    CHECK(state.set_volume_calls == 1);
    CHECK(!xgrid2_audio_set_volume(NULL, 0.5f));

    state.reopen_result = true;
    CHECK(xgrid2_audio_reopen(&host));
    CHECK(state.reopen_calls == 1);
    state.reopen_result = false;
    CHECK(!xgrid2_audio_reopen(&host));
    CHECK(state.reopen_calls == 2);
    CHECK(!xgrid2_audio_reopen(NULL));
    const Xgrid2AudioHost empty_host = {0};
    CHECK(!xgrid2_audio_reopen(&empty_host));
    CHECK(!xgrid2_audio_set_volume(&empty_host, 0.5f));
}

static void test_cheat(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("CHEAT CLEAR", &req) == 0);
    CHECK(req.id == XGRID_CMD_CHEAT_CLEAR && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);

    char *name = xgrid2_base64_encode("Infinite health", strlen("Infinite health"));
    char *line = xgrid2_base64_encode("w16 0x00100000 100", strlen("w16 0x00100000 100"));
    CHECK(name != NULL && line != NULL);
    if (name != NULL && line != NULL) {
        char command[256];
        snprintf(command, sizeof(command), "CHEAT ADD 1 0 %s", name);
        CHECK(xgrid2_control_parse_line(command, &req) == 0);
        CHECK(req.id == XGRID_CMD_CHEAT_ADD && req.result == XGRID2_RESULT_INT);
        CHECK(req.argc == 2 && req.args[0] == 1 && req.args[1] == 0);
        CHECK(req.text != NULL && strcmp(req.text, "Infinite health") == 0);
        xgrid2_control_request_clear(&req);

        snprintf(command, sizeof(command), "CHEAT LINE 3 %s", line);
        CHECK(xgrid2_control_parse_line(command, &req) == 0);
        CHECK(req.id == XGRID_CMD_CHEAT_LINE && req.result == XGRID2_RESULT_STRING);
        CHECK(req.argc == 1 && req.args[0] == 3);
        CHECK(req.text != NULL && strcmp(req.text, "w16 0x00100000 100") == 0);
        xgrid2_control_request_clear(&req);
        free(name);
        free(line);
    }

    CHECK(xgrid2_control_parse_line("CHEAT SET 2 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_CHEAT_SET && req.result == XGRID2_RESULT_INT);
    CHECK(req.argc == 2 && req.args[0] == 2 && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CHEAT ADD 2 0 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 2 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 0 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT LINE -1 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT LINE 0 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT SET 2 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT SET -1 1", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT UNKNOWN", &req) != 0);
}

static void test_put_u32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)(value & 0xFFu);
    p[1] = (uint8_t)((value >> 8) & 0xFFu);
    p[2] = (uint8_t)((value >> 16) & 0xFFu);
    p[3] = (uint8_t)((value >> 24) & 0xFFu);
}

static void test_mkdir_p(const char *path)
{
    char buffer[1024];
    snprintf(buffer, sizeof(buffer), "%s", path);
    for (char *p = buffer + 1; *p != '\0'; p++) {
        if (*p == '/' || *p == '\\') {
            char saved = *p;
            *p = '\0';
            TEST_MKDIR(buffer);
            *p = saved;
        }
    }
    TEST_MKDIR(buffer);
}

static void test_write_file(const char *path, const void *data, size_t length)
{
    FILE *file = fopen(path, "wb");
    CHECK(file != NULL);
    if (file != NULL) {
        CHECK(length == 0 || fwrite(data, 1, length, file) == length);
        fclose(file);
    }
}

static void test_write_text(const char *path, const char *text)
{
    test_write_file(path, text, strlen(text));
}

static bool test_read_all(const char *path, uint8_t **out, size_t *length_out)
{
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        return false;
    }
    fseek(file, 0, SEEK_END);
    long size = ftell(file);
    if (size < 0 || size > (1 << 20)) {
        fclose(file);
        return false;
    }
    fseek(file, 0, SEEK_SET);
    uint8_t *data = malloc((size_t)size + 1u);
    if (data == NULL) {
        fclose(file);
        return false;
    }
    if (size > 0 && fread(data, 1, (size_t)size, file) != (size_t)size) {
        free(data);
        fclose(file);
        return false;
    }
    fclose(file);
    data[size] = 0;
    *out = data;
    *length_out = (size_t)size;
    return true;
}

static void test_remove_tree(const char *path)
{
    DIR *dir = opendir(path);
    if (dir != NULL) {
        struct dirent *entry;
        while ((entry = readdir(dir)) != NULL) {
            if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0) {
                continue;
            }
            char child[1024];
            snprintf(child, sizeof(child), "%s/%s", path, entry->d_name);
            struct stat st;
            if (stat(child, &st) == 0 && S_ISDIR(st.st_mode)) {
                test_remove_tree(child);
            } else {
                remove(child);
            }
        }
        closedir(dir);
        TEST_RMDIR(path);
    } else {
        remove(path);
    }
}

static void test_build_xbe(uint8_t *xbe, size_t size, uint32_t title_id,
                           uint32_t version, uint32_t region)
{
    memset(xbe, 0x11, size);
    memcpy(xbe, "XBEH", 4);
    test_put_u32(xbe + 0x104, 0x10000);
    test_put_u32(xbe + 0x108, 0x200);
    test_put_u32(xbe + 0x118, 0x10180);
    test_put_u32(xbe + 0x11C, 1);
    test_put_u32(xbe + 0x120, 0x10150);
    test_put_u32(xbe + 0x188, title_id);
    test_put_u32(xbe + 0x220, region);
    test_put_u32(xbe + 0x22C, version);
    test_put_u32(xbe + 0x150 + 0x04, 0x11000);
    test_put_u32(xbe + 0x150 + 0x0C, 0x300);
    test_put_u32(xbe + 0x150 + 0x10, 0x100);
    xbe[0x310] = 0x74;
    xbe[0x311] = 0x05;
    xbe[0x312] = 0x11;
    xbe[0x313] = 0x22;
    xbe[0x320] = 0x01;
    xbe[0x321] = 0x02;
    xbe[0x322] = 0x03;
    xbe[0x323] = 0x04;
    xbe[0x330] = 0x00;
    xbe[0x331] = 0x00;
    xbe[0x332] = 0x00;
    xbe[0x340] = 0xAA;
    xbe[0x341] = 0xBB;
}

typedef struct TestModsDisc {
    uint8_t other[0x400];
} TestModsDisc;

static bool test_mods_read_file(void *opaque, const char *disc_path,
                                uint8_t **data_out, size_t *length_out)
{
    TestModsDisc *disc = opaque;
    if (strcmp(disc_path, "other.xbe") != 0) {
        return false;
    }
    uint8_t *data = malloc(sizeof(disc->other));
    if (data == NULL) {
        return false;
    }
    memcpy(data, disc->other, sizeof(disc->other));
    *data_out = data;
    *length_out = sizeof(disc->other);
    return true;
}

static bool manifest_find_file(const char *manifest, const char *disc_path,
                               char *out, size_t out_size)
{
    const char *line = manifest;
    while (*line != '\0') {
        const char *end = strchr(line, '\n');
        size_t length = end != NULL ? (size_t)(end - line) : strlen(line);
        if (length > 5 && strncmp(line, "file\t", 5) == 0) {
            const char *path_start = line + 5;
            const char *tab = memchr(path_start, '\t', length - 5);
            if (tab != NULL) {
                size_t path_len = (size_t)(tab - path_start);
                if (path_len == strlen(disc_path) &&
                    strncmp(path_start, disc_path, path_len) == 0) {
                    size_t host_start = (size_t)(tab + 1 - line);
                    if (host_start < length && length - host_start < out_size) {
                        memcpy(out, line + host_start, length - host_start);
                        out[length - host_start] = '\0';
                        return true;
                    }
                }
            }
        }
        if (end == NULL) {
            break;
        }
        line = end + 1;
    }
    return false;
}

static void test_mods(void)
{
    uint8_t xbe[0x400];
    test_build_xbe(xbe, sizeof(xbe), 0x4D530002u, 1u, 1u);
    uint32_t title_id = 0, version = 0, region = 0;
    CHECK(xgrid2_mods_xbe_identity(xbe, sizeof(xbe), &title_id, &version, &region));
    CHECK(title_id == 0x4D530002u && version == 1u && region == 1u);
    CHECK(!xgrid2_mods_xbe_identity(xbe, 0x100, &title_id, &version, &region));

    char normalized[128];
    CHECK(xgrid2_mods_normalize_disc_path("media\\sub/file.bin", normalized, sizeof(normalized)));
    CHECK(strcmp(normalized, "media/sub/file.bin") == 0);
    CHECK(!xgrid2_mods_normalize_disc_path("../escape", normalized, sizeof(normalized)));
    CHECK(!xgrid2_mods_normalize_disc_path("/absolute", normalized, sizeof(normalized)));
    CHECK(!xgrid2_mods_normalize_disc_path("too_long_segment_abcdefghijklmnopqrstuvwxyz0123456789", normalized,
                                           sizeof(normalized)));

    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char root[1024];
    snprintf(root, sizeof(root), "%s/xgrid2-mods-test-%u", tmp, TEST_PID());
    test_remove_tree(root);
    test_mkdir_p(root);
    char mods[1024], staging[1024];
    snprintf(mods, sizeof(mods), "%s/mods", root);
    snprintf(staging, sizeof(staging), "%s/staging", root);
    test_mkdir_p(mods);
    test_mkdir_p(staging);

    char path[1024];
    snprintf(path, sizeof(path), "%s/4D530002.1", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002.1/01-lines", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002.1/01-lines/files/media", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002.1/01-lines/mod.txt", mods);
    test_write_text(path,
                    "name: Lines\n"
                    "refresh: 120\n"
                    "[default.xbe]\n"
                    "0x00011010: 74 05 -> 90 90\n"
                    "[other.xbe]\n"
                    "0x00011010: 11 -> 22\n"
                    "[$u\\default.xbe]\n"
                    "0x00020010: 01 02 -> 03 04\n");
    snprintf(path, sizeof(path), "%s/4D530002.1/01-lines/files/media/hello.txt", mods);
    test_write_text(path, "hello");

    const uint8_t ips[] = {
        'P', 'A', 'T', 'C', 'H',
        0x00, 0x03, 0x12, 0x00, 0x02, 0xAA, 0xBB,
        'E', 'O', 'F'
    };
    snprintf(path, sizeof(path), "%s/4D530002.1/02-ips.ips", mods);
    test_write_file(path, ips, sizeof(ips));
    snprintf(path, sizeof(path), "%s/4D530002.1/03-jmp.JMP", mods);
    test_write_text(path,
                    "version=4D530002\n"
                    "region=NTSC\n"
                    "# test\n"
                    "0x00000320: 05 06 07 08\n");
    snprintf(path, sizeof(path), "%s/4D530002.1/04-refresh", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002.1/04-refresh/mod.txt", mods);
    test_write_text(path, "refresh: 90\n");
    snprintf(path, sizeof(path), "%s/4D530002.1/05-bad.ips", mods);
    test_write_text(path, "PATCHnot-a-valid-ips");

    /* A title folder mod with the same name as a version folder mod loses. */
    snprintf(path, sizeof(path), "%s/4D530002/01-lines", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002/01-lines/mod.txt", mods);
    test_write_text(path, "[default.xbe]\n0x00011040: 77\n");

    /* Root JMP matching the title id, plus a non-matching one. */
    snprintf(path, sizeof(path), "%s/04-root.JMP", mods);
    test_write_text(path, "version=4D530002\n0x00000330: 0A 0B\n");
    snprintf(path, sizeof(path), "%s/05-other.JMP", mods);
    test_write_text(path, "version=4D530003\n0x00000330: 0C 0D\n");

    /* A later folder mod with another refresh and an added file. */
    snprintf(path, sizeof(path), "%s/4D530002.1/06-extra/files/extra", mods);
    test_mkdir_p(path);
    snprintf(path, sizeof(path), "%s/4D530002.1/06-extra/mod.txt", mods);
    test_write_text(path, "refresh: 90\n[default.xbe]\n0x00011032: 09\n");
    snprintf(path, sizeof(path), "%s/4D530002.1/06-extra/files/extra/data.bin", mods);
    test_write_text(path, "extra");

    TestModsDisc probe;
    memset(&probe, 0, sizeof(probe));
    test_build_xbe(probe.other, sizeof(probe.other), 0x4D530002u, 1u, 1u);
    probe.other[0x310] = 0x11;
    Xgrid2ModsDisc disc = { .opaque = &probe, .read_file = test_mods_read_file };

    Xgrid2ModsResult result;
    char error[256] = "";
    CHECK(xgrid2_mods_prepare(mods, staging, xbe, sizeof(xbe), &disc, &result,
                              error, sizeof(error)));
    CHECK(result.title_id == 0x4D530002u && result.version == 1u);
    CHECK(result.refresh_hz == 120u);
    CHECK(result.update_patch_count == 1u);
    CHECK(result.file_count == 4u);
    CHECK(result.manifest_path != NULL && result.staging_dir != NULL);

    uint8_t *manifest = NULL;
    size_t manifest_len = 0;
    CHECK(result.manifest_path != NULL && test_read_all(result.manifest_path, &manifest, &manifest_len));
    if (manifest != NULL) {
        CHECK(strstr((char *)manifest, "file\tdefault.xbe\t") != NULL);
        CHECK(strstr((char *)manifest, "file\tother.xbe\t") != NULL);
        CHECK(strstr((char *)manifest, "file\textra/data.bin\t") != NULL);
        CHECK(strstr((char *)manifest, "refresh\t120\n") != NULL);
        CHECK(strstr((char *)manifest, "patch\t$u\\default.xbe\t01-lines\t0x00020010: 01 02 -> 03 04") != NULL);
        CHECK(strstr((char *)manifest, "version=4D530003") == NULL);

        char staged_default[1024] = "";
        char staged_other[1024] = "";
        char host_extra[1024] = "";
        CHECK(manifest_find_file((char *)manifest, "default.xbe", staged_default, sizeof(staged_default)));
        CHECK(manifest_find_file((char *)manifest, "other.xbe", staged_other, sizeof(staged_other)));
        CHECK(manifest_find_file((char *)manifest, "extra/data.bin", host_extra, sizeof(host_extra)));
        CHECK(strstr(host_extra, "06-extra/files/extra/data.bin") != NULL);

        uint8_t *staged = NULL;
        size_t staged_len = 0;
        CHECK(staged_default[0] != '\0' && test_read_all(staged_default, &staged, &staged_len));
        if (staged != NULL) {
            CHECK(staged_len == sizeof(xbe));
            CHECK(staged[0x310] == 0x90 && staged[0x311] == 0x90);
            CHECK(staged[0x312] == 0xAA && staged[0x313] == 0xBB);
            CHECK(staged[0x320] == 0x05 && staged[0x321] == 0x06 &&
                  staged[0x322] == 0x07 && staged[0x323] == 0x08);
            CHECK(staged[0x330] == 0x0A && staged[0x331] == 0x0B);
            CHECK(staged[0x332] == 0x09);
            CHECK(staged[0x340] == 0xAA && staged[0x341] == 0xBB);
            free(staged);
        }
        staged = NULL;
        staged_len = 0;
        CHECK(staged_other[0] != '\0' && test_read_all(staged_other, &staged, &staged_len));
        if (staged != NULL) {
            CHECK(staged_len == sizeof(probe.other));
            CHECK(staged[0x310] == 0x22);
            free(staged);
        }
        free(manifest);
    }

    char staging_copy[1024];
    snprintf(staging_copy, sizeof(staging_copy), "%s", result.staging_dir != NULL ? result.staging_dir : "");
    xgrid2_mods_free(&result);
    CHECK(result.manifest_path == NULL && result.staging_dir == NULL);
    struct stat check;
    if (staging_copy[0] != '\0') {
        CHECK(stat(staging_copy, &check) != 0);
    }

    /* Missing or empty roots do nothing. */
    char empty_mods[1024];
    snprintf(empty_mods, sizeof(empty_mods), "%s/empty-mods", root);
    test_mkdir_p(empty_mods);
    Xgrid2ModsResult empty;
    CHECK(xgrid2_mods_prepare(empty_mods, staging, xbe, sizeof(xbe), NULL, &empty, error, sizeof(error)));
    CHECK(empty.manifest_path == NULL && empty.staging_dir == NULL);
    xgrid2_mods_free(&empty);
    CHECK(xgrid2_mods_prepare(NULL, staging, xbe, sizeof(xbe), NULL, &empty, error, sizeof(error)));
    CHECK(empty.manifest_path == NULL);
    xgrid2_mods_free(&empty);

    test_remove_tree(root);
}

static void test_pacing(void)
{
    CHECK(xgrid2_frame_limit_resolve(-1, 0) == 60u);
    CHECK(xgrid2_frame_limit_resolve(-1, 60) == 60u);
    CHECK(xgrid2_frame_limit_resolve(-1, 144) == 144u);
    CHECK(xgrid2_frame_limit_resolve(-1, 2000) == 1000u);
    CHECK(xgrid2_frame_limit_resolve(0, 60) == 0u);
    CHECK(xgrid2_frame_limit_resolve(30, 60) == 30u);
    CHECK(xgrid2_frame_limit_resolve(1000, 60) == 1000u);
    CHECK(xgrid2_frame_limit_resolve(1001, 60) == 0u);
    CHECK(xgrid2_frame_limit_resolve(-2, 60) == 0u);

    CHECK(xgrid2_present_interval_ns(0, 60, 1) == 0);
    CHECK(xgrid2_present_interval_ns(-1, 60, 1) == 1000000000ull / 60u);
    CHECK(xgrid2_present_interval_ns(60, 144, 1) == 1000000000ull / 60u);
    CHECK(xgrid2_present_interval_ns(60, 60, 4) == 1000000000ull / 240u);
    CHECK(xgrid2_present_interval_ns(600, 60, 4) == 1000000000ull / 1000u);
    CHECK(xgrid2_present_interval_ns(30, 60, 0) == 1000000000ull / 30u);
    CHECK(xgrid2_present_interval_ns(-1, 0, 1) == 1000000000ull / 60u);

    CHECK(xgrid2_present_late_us(0) == 0u);
    CHECK(xgrid2_present_late_us(999) == 0u);
    CHECK(xgrid2_present_late_us(1000) == 1u);
    CHECK(xgrid2_present_late_us(UINT64_MAX) == UINT32_MAX);
    Xgrid2PresentStats present;
    memset(&present, 0, sizeof(present));
    xgrid2_present_stats_reset(&present);
    xgrid2_present_late_us(0);
    xgrid2_present_stats_reset(NULL);
    xgrid2_present_stats_note(NULL, 1000000);
    xgrid2_present_stats_note(&present, 999);
    CHECK(present.late_count == 0 && present.late_max_us == 0);
    xgrid2_present_stats_note(&present, 1500);
    CHECK(present.late_count == 1 && present.late_max_us == 1);
    xgrid2_present_stats_note(&present, 12500000);
    CHECK(present.late_count == 2 && present.late_max_us == 12500);
    xgrid2_present_stats_note(&present, 2000);
    CHECK(present.late_count == 3 && present.late_max_us == 12500);
    xgrid2_present_stats_note(&present, UINT64_MAX);
    CHECK(present.late_count == 4 && present.late_max_us == UINT32_MAX);
    xgrid2_present_stats_reset(&present);
    CHECK(present.late_count == 0 && present.late_max_us == 0);
}

typedef struct TestMediaStream {
    const uint8_t *data;
    size_t size;
} TestMediaStream;

static bool test_media_read(void *opaque, uint64_t offset, void *buffer,
                            size_t size)
{
    const TestMediaStream *stream = opaque;
    if (offset > stream->size || size > stream->size - offset) {
        return false;
    }
    memcpy(buffer, stream->data + offset, size);
    return true;
}

static void test_put_u16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)(value & 0xFFu);
    p[1] = (uint8_t)((value >> 8) & 0xFFu);
}

static bool test_dir_exists(const char *path)
{
    char copy[1024];
    snprintf(copy, sizeof(copy), "%s", path);
    size_t length = strlen(copy);
    while (length > 1 && (copy[length - 1] == '/' || copy[length - 1] == '\\')) {
        copy[--length] = '\0';
    }
    struct stat st;
    return stat(copy, &st) == 0 && S_ISDIR(st.st_mode);
}

static void test_layout(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char root[1024];
    snprintf(root, sizeof(root), "%s/xgrid2-layout-test-%u", tmp, TEST_PID());
    test_remove_tree(root);
    test_mkdir_p(root);

    char data[1024], screenshot[1024], state[1024];
    snprintf(data, sizeof(data), "%s/data", root);
    snprintf(screenshot, sizeof(screenshot), "%s/captures", root);
    snprintf(state, sizeof(state), "%s/states", root);

    Xgrid2Layout layout;
    char error[256] = "";
    CHECK(xgrid2_layout_prepare(data, NULL, NULL, &layout, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(test_dir_exists(layout.data_dir));
    CHECK(test_dir_exists(layout.screenshot_dir));
    CHECK(test_dir_exists(layout.state_dir));
    CHECK(test_dir_exists(layout.mu_dir));
    CHECK(test_dir_exists(layout.hdd_dir));
    CHECK(test_dir_exists(layout.hle_dir));
    CHECK(test_dir_exists(layout.shaders_dir));
    CHECK(strstr(layout.screenshot_dir, "screenshots") != NULL);
    CHECK(strstr(layout.state_dir, "savestates") != NULL);

    char partition[1024];
    for (int i = 0; i <= 2; i++) {
        snprintf(partition, sizeof(partition), "%s/Partition%d", layout.hdd_dir, i);
        CHECK(test_dir_exists(partition));
    }

    CHECK(xgrid2_layout_prepare(data, screenshot, state, &layout, error, sizeof(error)) == 0);
    CHECK(strcmp(layout.screenshot_dir, screenshot) == 0);
    CHECK(strcmp(layout.state_dir, state) == 0);
    CHECK(test_dir_exists(screenshot));
    CHECK(test_dir_exists(state));

    /* A regular file where the data folder belongs is a clear error. */
    char blocking[1024];
    snprintf(blocking, sizeof(blocking), "%s/not-a-folder", root);
    test_write_text(blocking, "x");
    CHECK(xgrid2_layout_prepare(blocking, NULL, NULL, &layout, error, sizeof(error)) != 0);
    CHECK(error[0] != '\0');
    CHECK(xgrid2_layout_prepare("", NULL, NULL, &layout, error, sizeof(error)) != 0);

    test_remove_tree(root);
}

static int g_xmu_hook_attach_count;
static int g_xmu_hook_detach_count;
static int g_xmu_hook_last_slot;
static char g_xmu_hook_last_folder[1024];
static char g_xmu_hook_last_image[1024];

static void test_xmu_hook_attach(int slot, const char *folder, const char *image_path)
{
    g_xmu_hook_attach_count++;
    g_xmu_hook_last_slot = slot;
    snprintf(g_xmu_hook_last_folder, sizeof(g_xmu_hook_last_folder), "%s", folder);
    snprintf(g_xmu_hook_last_image, sizeof(g_xmu_hook_last_image), "%s", image_path);
}

static void test_xmu_hook_detach(int slot)
{
    g_xmu_hook_detach_count++;
    g_xmu_hook_last_slot = slot;
}

static void test_make_blank_fatx(const char *path, uint32_t cluster_sectors)
{
    const size_t size = XGRID2_XMU_IMAGE_BYTES;
    uint8_t *image = calloc(1, size);
    CHECK(image != NULL);
    if (image == NULL) {
        return;
    }
    memcpy(image, "FATX", 4);
    test_put_u32(image + 4, 0x5842534Du);
    test_put_u32(image + 8, cluster_sectors);
    test_put_u32(image + 12, 1);
    memset(image + 16, 0xFF, 4096 - 16);
    test_put_u16(image + 4096, 0xFFF8u);
    test_put_u16(image + 4098, 0xFFFFu);
    const uint64_t cluster_bytes = (uint64_t)cluster_sectors * 512u;
    const uint64_t fat_entries = size / cluster_bytes + 1u;
    uint64_t fat_bytes = fat_entries * 2u;
    if (fat_bytes % 4096u != 0) {
        fat_bytes += 4096u - (fat_bytes % 4096u);
    }
    const uint64_t data_start = (8u + fat_bytes / 512u) * 512u;
    if (data_start < size) {
        image[data_start] = 0xFFu;
    }
    test_write_file(path, image, size);
    free(image);
}

static void test_xmu(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char root[1024];
    snprintf(root, sizeof(root), "%s/xgrid2-xmu-test-%u", tmp, TEST_PID());
    test_remove_tree(root);
    test_mkdir_p(root);

    char cards[1024];
    char mu_dir[1024];
    snprintf(cards, sizeof(cards), "%s/cards", root);
    snprintf(mu_dir, sizeof(mu_dir), "%s/mu", root);
    test_mkdir_p(cards);
    test_mkdir_p(mu_dir);

    char card_a[1024];
    char card_b[1024];
    char card_32[1024];
    char bad_size[1024];
    char corrupt[1024];
    snprintf(card_a, sizeof(card_a), "%s/player1-a.img", cards);
    snprintf(card_b, sizeof(card_b), "%s/player4-b.img", cards);
    snprintf(card_32, sizeof(card_32), "%s/player2-a.img", cards);
    snprintf(bad_size, sizeof(bad_size), "%s/small.img", cards);
    snprintf(corrupt, sizeof(corrupt), "%s/corrupt.img", cards);
    test_make_blank_fatx(card_a, 4u);
    test_make_blank_fatx(card_b, 4u);
    test_make_blank_fatx(card_32, 32u);
    test_write_text(bad_size, "not an image");
    {
        size_t size = XGRID2_XMU_IMAGE_BYTES;
        uint8_t *bad = calloc(1, size);
        CHECK(bad != NULL);
        if (bad != NULL) {
            memcpy(bad, "XXXX", 4);
            test_write_file(corrupt, bad, size);
            free(bad);
        }
    }

    char error[1024] = "";
    CHECK(xgrid2_xmu_image_validate(card_a, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(xgrid2_xmu_image_validate(card_32, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_image_validate(corrupt, error, sizeof(error)) != 0);
    CHECK(strstr(error, "FATX") != NULL);
    CHECK(xgrid2_xmu_image_validate(bad_size, error, sizeof(error)) != 0);
    CHECK(strstr(error, "8 MiB") != NULL);
    CHECK(xgrid2_xmu_image_validate(NULL, error, sizeof(error)) != 0);

    CHECK(xgrid2_xmu_init(mu_dir, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    g_xmu_hook_attach_count = 0;
    g_xmu_hook_detach_count = 0;
    const Xgrid2XmuHooks hooks = {
        .attach = test_xmu_hook_attach,
        .detach = test_xmu_hook_detach,
    };
    xgrid2_xmu_set_hooks(&hooks);
    CHECK(xgrid2_xmu_attached(0, 0) == 0);
    char path[1024] = "";
    CHECK(xgrid2_xmu_path(0, 0, path, sizeof(path)) == 0 && path[0] == '\0');
    CHECK(xgrid2_xmu_attached(4, 0) == -1);
    CHECK(xgrid2_xmu_path(0, 2, path, sizeof(path)) == -1);

    CHECK(xgrid2_xmu_attach(0, 0, card_a, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(xgrid2_xmu_attached(0, 0) == 1);
    CHECK(xgrid2_xmu_path(0, 0, path, sizeof(path)) == 0 &&
          strcmp(path, card_a) == 0);
    CHECK(g_xmu_hook_attach_count == 1 && g_xmu_hook_last_slot == 0);
    CHECK(strcmp(g_xmu_hook_last_image, card_a) == 0);
    char slot0[1024];
    snprintf(slot0, sizeof(slot0), "%s/slot0", mu_dir);
    CHECK(strcmp(g_xmu_hook_last_folder, slot0) == 0);
    CHECK(test_dir_exists(slot0));
    CHECK(xgrid2_xmu_status() == XGRID_XMU_COMPLETED);

    /* Idempotent attach, and conflicts with an attached slot or another slot. */
    CHECK(xgrid2_xmu_attach(0, 0, card_a, error, sizeof(error)) == 0);
    CHECK(g_xmu_hook_attach_count == 1);
    error[0] = '\0';
    CHECK(xgrid2_xmu_attach(0, 1, card_a, error, sizeof(error)) != 0);
    CHECK(strstr(error, "already attached") != NULL);
    error[0] = '\0';
    CHECK(xgrid2_xmu_attach(0, 0, card_b, error, sizeof(error)) != 0);
    CHECK(strstr(error, "Eject") != NULL);
    CHECK(xgrid2_xmu_attached(0, 0) == 1);

    /* Guest-style saves in the extracted folder. */
    char save_dir[1024];
    char save_path[1024];
    char nested_dir[1024];
    char nested_path[1024];
    char empty_path[1024];
    snprintf(save_dir, sizeof(save_dir), "%s/4D530004", slot0);
    test_mkdir_p(save_dir);
    snprintf(save_path, sizeof(save_path), "%s/SAVE.DAT", save_dir);
    uint8_t save_data[5000];
    for (size_t i = 0; i < sizeof(save_data); i++) {
        save_data[i] = (uint8_t)(i * 37u + 11u);
    }
    test_write_file(save_path, save_data, sizeof(save_data));
    snprintf(empty_path, sizeof(empty_path), "%s/EMPTY", save_dir);
    test_write_file(empty_path, NULL, 0);
    snprintf(nested_dir, sizeof(nested_dir), "%s/sub", save_dir);
    test_mkdir_p(nested_dir);
    snprintf(nested_path, sizeof(nested_path), "%s/UNIT.BIN", nested_dir);
    uint8_t nested_data[700];
    for (size_t i = 0; i < sizeof(nested_data); i++) {
        nested_data[i] = (uint8_t)(0xA5u ^ (uint8_t)i);
    }
    test_write_file(nested_path, nested_data, sizeof(nested_data));

    CHECK(xgrid2_xmu_sync_all() == 1);
    CHECK(xgrid2_xmu_detach(0, 0, error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(xgrid2_xmu_attached(0, 0) == 0);
    CHECK(g_xmu_hook_detach_count == 1);
    CHECK(!test_dir_exists(slot0));
    CHECK(xgrid2_xmu_image_validate(card_a, error, sizeof(error)) == 0);
    /* A second detach on an empty slot succeeds. */
    CHECK(xgrid2_xmu_detach(0, 0, error, sizeof(error)) == 0);

    CHECK(xgrid2_xmu_attach(0, 0, card_a, error, sizeof(error)) == 0);
    uint8_t *read_back = NULL;
    size_t read_len = 0;
    CHECK(test_read_all(save_path, &read_back, &read_len));
    CHECK(read_len == sizeof(save_data) &&
          memcmp(read_back, save_data, sizeof(save_data)) == 0);
    free(read_back);
    read_back = NULL;
    read_len = 0;
    CHECK(test_read_all(nested_path, &read_back, &read_len));
    CHECK(read_len == sizeof(nested_data) &&
          memcmp(read_back, nested_data, sizeof(nested_data)) == 0);
    free(read_back);
    struct stat st;
    CHECK(stat(empty_path, &st) == 0 && st.st_size == 0);

    /* A second card in another player's slot, then an asynchronous request. */
    CHECK(xgrid2_xmu_attach(3, 1, card_b, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_attached(3, 1) == 1);
    CHECK(xgrid2_xmu_attached(3, 0) == 0);
    CHECK(xgrid2_xmu_detach(3, 1, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_attached(3, 1) == 0);
    CHECK(xgrid2_xmu_request_attach(2, 1, card_b) == 0);
    xgrid2_xmu_wait();
    CHECK(xgrid2_xmu_status() == XGRID_XMU_COMPLETED);
    CHECK(xgrid2_xmu_attached(2, 1) == 1);
    CHECK(xgrid2_xmu_path(2, 1, path, sizeof(path)) == 0 &&
          strcmp(path, card_b) == 0);
    char error_text[1024] = "";
    CHECK(xgrid2_xmu_error(error_text, sizeof(error_text)) == 0 && error_text[0] == '\0');
    CHECK(xgrid2_xmu_request_detach(2, 1) == 0);
    xgrid2_xmu_wait();
    CHECK(xgrid2_xmu_status() == XGRID_XMU_COMPLETED);
    CHECK(xgrid2_xmu_attached(2, 1) == 0);

    /* Bad images fail without changing the slot state. */
    error[0] = '\0';
    CHECK(xgrid2_xmu_attach(1, 0, corrupt, error, sizeof(error)) != 0);
    CHECK(strstr(error, "FATX") != NULL);
    CHECK(xgrid2_xmu_attached(1, 0) == 0);
    CHECK(xgrid2_xmu_request_attach(0, 2, card_a) == -2);
    CHECK(xgrid2_xmu_request_attach(1, 0, corrupt) == 0);
    xgrid2_xmu_wait();
    CHECK(xgrid2_xmu_status() == XGRID_XMU_FAILED);
    CHECK(xgrid2_xmu_error(error_text, sizeof(error_text)) == 0 &&
          strstr(error_text, "FATX") != NULL);
    CHECK(xgrid2_xmu_attached(1, 0) == 0);
    CHECK(xgrid2_xmu_request_attach(1, 0, bad_size) == 0);
    xgrid2_xmu_wait();
    CHECK(xgrid2_xmu_status() == XGRID_XMU_FAILED);
    CHECK(xgrid2_xmu_error(error_text, sizeof(error_text)) == 0 &&
          strstr(error_text, "8 MiB") != NULL);
    char missing_path[1024];
    snprintf(missing_path, sizeof(missing_path), "%s/missing.img", cards);
    CHECK(xgrid2_xmu_request_attach(1, 0, missing_path) == -2);

    /* A 16 KiB-cluster card (xbased's legacy geometry) round-trips too. */
    CHECK(xgrid2_xmu_attach(1, 0, card_32, error, sizeof(error)) == 0);
    char slot2[1024];
    snprintf(slot2, sizeof(slot2), "%s/slot2", mu_dir);
    char big_path[1024];
    snprintf(big_path, sizeof(big_path), "%s/BIG32.BIN", slot2);
    uint8_t big_data[40000];
    for (size_t i = 0; i < sizeof(big_data); i++) {
        big_data[i] = (uint8_t)(i * 13u + 7u);
    }
    test_write_file(big_path, big_data, sizeof(big_data));
    CHECK(xgrid2_xmu_detach(1, 0, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_attach(1, 0, card_32, error, sizeof(error)) == 0);
    read_back = NULL;
    read_len = 0;
    CHECK(test_read_all(big_path, &read_back, &read_len));
    CHECK(read_len == sizeof(big_data) && memcmp(read_back, big_data, sizeof(big_data)) == 0);
    free(read_back);

    /* Shutdown writes attached cards back and removes the working folders. */
    xgrid2_xmu_shutdown();
    CHECK(xgrid2_xmu_attached(0, 0) == 0);
    CHECK(xgrid2_xmu_attached(1, 0) == 0);
    CHECK(!test_dir_exists(slot0));
    CHECK(!test_dir_exists(slot2));
    CHECK(xgrid2_xmu_image_validate(card_a, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_image_validate(card_32, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_init(mu_dir, error, sizeof(error)) == 0);
    xgrid2_xmu_set_hooks(&hooks);
    CHECK(xgrid2_xmu_attach(0, 0, card_a, error, sizeof(error)) == 0);
    CHECK(xgrid2_xmu_detach(0, 0, error, sizeof(error)) == 0);
    xgrid2_xmu_shutdown();

    /* Init clears a stale slot folder left by a crashed run. */
    test_mkdir_p(slot0);
    char stale[1024];
    snprintf(stale, sizeof(stale), "%s/junk.txt", slot0);
    test_write_text(stale, "stale");
    CHECK(xgrid2_xmu_init(mu_dir, error, sizeof(error)) == 0);
    CHECK(!test_dir_exists(slot0));

    xgrid2_xmu_shutdown();
    test_remove_tree(root);
}

static void test_media_parse(void)
{
    Xgrid2ControlRequest req;
    const char *path = "C:/games/Test Disc.iso";
    char *encoded = xgrid2_base64_encode(path, strlen(path));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[512];
        snprintf(line, sizeof(line), "MEDIA PROBE %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_MEDIA_PROBE && req.argc == 0 &&
              req.result == XGRID2_RESULT_STRING);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "MEDIA BROWSE %s 0 2 1", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_MEDIA_BROWSE && req.argc == 3 &&
              req.args[0] == 0 && req.args[1] == 2 && req.args[2] == 1);
        CHECK(req.result == XGRID2_RESULT_STRING);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "MEDIA BROWSE %s -1", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "MEDIA BROWSE %s 0 1 2 3 4", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "MEDIA PROBE %s extra", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "MEDIA UNKNOWN %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        free(encoded);
    }
    CHECK(xgrid2_control_parse_line("MEDIA PROBE", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEDIA PROBE not-base64", &req) != 0);
}

static void test_media(void)
{
    uint8_t xbe[0x400];
    test_build_xbe(xbe, sizeof(xbe), 0x4D530002u, 1u, 1u);
    test_put_u32(xbe + 0x108, 0x300);
    test_put_u32(xbe + 0x10C, 0x10000);
    test_put_u32(xbe + 0x114, 0x12345678u);
    test_put_u32(xbe + 0x21C, 2u);
    test_put_u32(xbe + 0x228, 0u);
    memset(xbe + 0x18C, 0, 80);
    memcpy(xbe + 0x18C, "H\0a\0l\0o\0", 8);

    TestMediaStream stream = { .data = xbe, .size = sizeof(xbe) };
    size_t length = 0;
    char *json = xgrid2_media_probe_json(test_media_read, &stream, stream.size,
                                         "xbe", &length);
    CHECK(json != NULL);
    if (json != NULL) {
        CHECK(length == strlen(json));
        CHECK(strstr(json, "\"ok\":true") != NULL);
        CHECK(strstr(json, "\"format\":\"xbe\"") != NULL);
        CHECK(strstr(json, "\"titleName\":\"Halo\"") != NULL);
        char expected_title[64];
        snprintf(expected_title, sizeof(expected_title), "\"titleId\":%u",
                 0x4D530002u);
        CHECK(strstr(json, expected_title) != NULL);
        CHECK(strstr(json, "\"allowedMedia\":2") != NULL);
        CHECK(strstr(json, "\"multiDisc\":false") != NULL);
        free(json);
    }
    json = xgrid2_media_browse_json(test_media_read, &stream, stream.size,
                                    "xbe", NULL, 0, &length);
    CHECK(json != NULL);
    if (json != NULL) {
        CHECK(strstr(json, "\"ok\":false") != NULL);
        CHECK(strstr(json, "no directory to browse") != NULL);
        free(json);
    }
    uint8_t bad[0x200];
    memset(bad, 0, sizeof(bad));
    TestMediaStream bad_stream = { .data = bad, .size = sizeof(bad) };
    json = xgrid2_media_probe_json(test_media_read, &bad_stream,
                                   bad_stream.size, "iso", &length);
    CHECK(json != NULL);
    if (json != NULL) {
        CHECK(strstr(json, "\"ok\":false") != NULL);
        CHECK(strstr(json, "\"error\"") != NULL);
        free(json);
    }

    /* A minimal XISO with default.xbe in the root directory. */
    const size_t sectors = 40;
    const size_t image_size = sectors * 2048u;
    uint8_t *image = calloc(1, image_size);
    CHECK(image != NULL);
    if (image != NULL) {
        uint8_t *descriptor = image + 32u * 2048u;
        memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
        test_put_u32(descriptor + 20, 33);
        test_put_u32(descriptor + 24, 2048);
        memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
        uint8_t *root = image + 33u * 2048u;
        test_put_u32(root + 4, 34);
        test_put_u32(root + 8, sizeof(xbe));
        root[12] = 0;
        root[13] = 11;
        memcpy(root + 14, "default.xbe", 11);
        memcpy(image + 34u * 2048u, xbe, sizeof(xbe));

        TestMediaStream iso = { .data = image, .size = image_size };
        json = xgrid2_media_probe_json(test_media_read, &iso, iso.size, "iso",
                                       &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":true") != NULL);
            CHECK(strstr(json, "\"format\":\"iso\"") != NULL);
            CHECK(strstr(json, "\"streamSize\":81920") != NULL);
            CHECK(strstr(json, "\"partitionOffset\":0") != NULL);
            CHECK(strstr(json, "\"leadingPartition\":false") != NULL);
            CHECK(strstr(json, "\"titleName\":\"Halo\"") != NULL);
            free(json);
        }
        json = xgrid2_media_browse_json(test_media_read, &iso, iso.size, "iso",
                                        NULL, 0, &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":true") != NULL);
            CHECK(strstr(json, "\"fileSystem\":\"xdvdfs\"") != NULL);
            CHECK(strstr(json, "\"count\":1") != NULL);
            CHECK(strstr(json, "\"entries\":[{\"name\":\"default.xbe\"") != NULL);
            CHECK(strstr(json, "\"start\":34") != NULL);
            CHECK(strstr(json, "\"directory\":false") != NULL);
            free(json);
        }
        const int32_t zero[1] = { 0 };
        json = xgrid2_media_browse_json(test_media_read, &iso, iso.size, "iso",
                                        zero, 1, &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":false") != NULL);
            CHECK(strstr(json, "not a directory") != NULL);
            free(json);
        }
        const int32_t missing[1] = { 5 };
        json = xgrid2_media_browse_json(test_media_read, &iso, iso.size, "iso",
                                        missing, 1, &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":false") != NULL);
            CHECK(strstr(json, "out of range") != NULL);
            free(json);
        }
        free(image);
    }

    /* Root directory table skipping a sector pad with the 0xFFFF sentinel. */
    {
        const size_t sectors = 41;
        const size_t image_size = sectors * 2048u;
        uint8_t *sentinel_image = calloc(1, image_size);
        CHECK(sentinel_image != NULL);
        if (sentinel_image != NULL) {
            uint8_t *descriptor = sentinel_image + 32u * 2048u;
            memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
            test_put_u32(descriptor + 20, 33);
            test_put_u32(descriptor + 24, 2048u * 2u);
            memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
            uint8_t *root = sentinel_image + 33u * 2048u;
            test_put_u16(root, 0xFFFFu);
            uint8_t *second = root + 2048u;
            test_put_u32(second + 4, 36);
            test_put_u32(second + 8, sizeof(xbe));
            second[12] = 0;
            second[13] = 11;
            memcpy(second + 14, "default.xbe", 11);
            memcpy(sentinel_image + 36u * 2048u, xbe, sizeof(xbe));

            TestMediaStream iso = { .data = sentinel_image, .size = image_size };
            json = xgrid2_media_probe_json(test_media_read, &iso, iso.size,
                                           "iso", &length);
            CHECK(json != NULL);
            if (json != NULL) {
                CHECK(strstr(json, "\"ok\":true") != NULL);
                CHECK(strstr(json, "\"titleName\":\"Halo\"") != NULL);
                free(json);
            }
            json = xgrid2_media_browse_json(test_media_read, &iso, iso.size,
                                            "iso", NULL, 0, &length);
            CHECK(json != NULL);
            if (json != NULL) {
                CHECK(strstr(json, "\"ok\":true") != NULL);
                CHECK(strstr(json, "\"count\":1") != NULL);
                CHECK(strstr(json, "\"name\":\"default.xbe\"") != NULL);
                free(json);
            }
            free(sentinel_image);
        }
    }

    /* A minimal FATX volume with a root directory and one subdirectory. */
    const size_t fatx_size = 24u * 512u;
    uint8_t *fatx = calloc(1, fatx_size);
    CHECK(fatx != NULL);
    if (fatx != NULL) {
        test_put_u32(fatx, 0x58544146u);
        test_put_u32(fatx + 8, 1);
        test_put_u16(fatx + 8u * 512u + 2, 0xFFFFu);
        uint8_t *root = fatx + 16u * 512u;
        root[0] = 9;
        root[1] = 0;
        memcpy(root + 2, "hello.txt", 9);
        test_put_u32(root + 44, 2);
        test_put_u32(root + 48, 5);
        uint8_t *sub_entry = root + 64;
        sub_entry[0] = 3;
        sub_entry[1] = 0x10;
        memcpy(sub_entry + 2, "sub", 3);
        test_put_u32(sub_entry + 44, 3);
        sub_entry[64] = 0;
        root[128] = 0xFF;
        uint8_t *sub = fatx + (16u + 2u) * 512u;
        sub[0] = 9;
        sub[1] = 0;
        memcpy(sub + 2, "inner.bin", 9);
        sub[64] = 0xFF;

        TestMediaStream fatx_stream = { .data = fatx, .size = fatx_size };
        json = xgrid2_media_browse_json(test_media_read, &fatx_stream,
                                        fatx_stream.size, "raw", NULL, 0,
                                        &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":true") != NULL);
            CHECK(strstr(json, "\"fileSystem\":\"fatx\"") != NULL);
            CHECK(strstr(json, "\"count\":2") != NULL);
            CHECK(strstr(json, "\"name\":\"hello.txt\"") != NULL);
            CHECK(strstr(json, "\"name\":\"sub\"") != NULL);
            CHECK(strstr(json, "\"directory\":true") != NULL);
            free(json);
        }
        const int32_t sub_index[1] = { 1 };
        json = xgrid2_media_browse_json(test_media_read, &fatx_stream,
                                        fatx_stream.size, "raw", sub_index, 1,
                                        &length);
        CHECK(json != NULL);
        if (json != NULL) {
            CHECK(strstr(json, "\"ok\":true") != NULL);
            CHECK(strstr(json, "\"count\":1") != NULL);
            CHECK(strstr(json, "\"name\":\"inner.bin\"") != NULL);
            free(json);
        }
        free(fatx);
    }
}

static void test_overlay(void)
{
    Xgrid2OverlayOptions options;
    xgrid2_overlay_options_init(&options);
    CHECK(options.position == 0 && options.scale == 0 && options.opacity == 75 &&
          options.detail == 1 && options.interval_ms == 250 && options.margin == 12);
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_POSITION, 3));
    CHECK(!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_POSITION, 4));
    CHECK(!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_OPACITY, 19));
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_OPACITY, 20));
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_SCALE, 0));
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_SCALE, 4));
    CHECK(!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_DETAIL, 3));
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_INTERVAL, 100));
    CHECK(!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_INTERVAL, 99));
    CHECK(xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_MARGIN, 96));
    CHECK(!xgrid2_overlay_option_valid(XGRID2_OVERLAY_OPTION_MARGIN, 97));
    CHECK(xgrid2_overlay_options_set(&options, XGRID2_OVERLAY_OPTION_POSITION, 3));
    CHECK(options.position == 3);
    CHECK(xgrid2_overlay_option_get(&options, XGRID2_OVERLAY_OPTION_POSITION) == 3);
    CHECK(!xgrid2_overlay_options_set(&options, XGRID2_OVERLAY_OPTION_DETAIL, 3));
    CHECK(options.detail == 1);

    XGridCoreStatsEx stats;
    memset(&stats, 0, sizeof(stats));
    stats.struct_size = sizeof(stats);
    stats.version = XGRID_CORE_STATS_EX_VERSION;
    stats.frame_rate = 60;
    stats.frame_time_us = 16667;
    stats.frame_count = 1234;
    stats.presented_samples = 3;
    stats.presented_p50_us = 16600;
    stats.presented_p95_us = 17000;
    stats.presented_p99_us = 18000;
    stats.presented_max_us = 20000;
    stats.presented_mean_us = 16700;
    stats.display_hz = 60;
    stats.present_mode = 1;
    stats.audio_mode = 4;
    stats.audio_frequency = 48000;
    stats.frame_rate_limit = -1;
    stats.effective_frame_rate_limit = 60;
    stats.vram_bytes = 64u << 20;
    stats.title_id = 0x4D530002u;

    static const uint32_t samples[] = { 16667, 16667, 20000, 16667 };
    Xgrid2OverlayInput input;
    memset(&input, 0, sizeof(input));
    input.present_fps = 59.8;
    input.present_ms = 16.7;
    input.speed = 1;
    input.frame_samples_us = samples;
    input.frame_sample_count = 4;
    input.stats_snapshot = &stats;
    input.stats_valid = true;
    input.pads[0].valid = true;
    input.pads[0].buttons = (1u << 0) | (1u << 9);
    input.pads[0].lx = 123;
    input.pads[0].ly = -45;
    input.pads[0].lt = 100;
    input.pads[0].rt = 200;

    char text[XGRID2_OVERLAY_TEXT_MAX];
    bool stats_mode = false;
    CHECK(!xgrid2_overlay_active(&input));
    CHECK(xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode) == 0);
    CHECK(!stats_mode);

    input.fps = true;
    CHECK(xgrid2_overlay_active(&input));
    xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode);
    CHECK(!stats_mode && strstr(text, "FPS") != NULL && strstr(text, "ms") != NULL);

    input.fps = false;
    input.diagnostics = true;
    xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode);
    CHECK(!stats_mode && strstr(text, "Diagnostics") != NULL &&
          strstr(text, "Cadence") != NULL && strstr(text, "limit") != NULL &&
          strstr(text, "Audio  sdl") != NULL);
    input.diagnostics = false;
    input.stats = true;
    xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode);
    CHECK(stats_mode && strstr(text, "p50") != NULL &&
          strstr(text, "present") != NULL && strstr(text, "/") != NULL);
    int newlines = 0;
    for (const char *p = text; *p != '\0'; p++) {
        if (*p == '\n') {
            newlines++;
        }
    }
    CHECK(newlines == 2);
    input.stats = false;
    input.input = true;
    xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode);
    CHECK(!stats_mode && strstr(text, "Input live") != NULL &&
          strstr(text, "P1 A") != NULL && strstr(text, "P2 --") != NULL);
    input.replay = true;
    input.replay_frame = 42;
    xgrid2_overlay_format(&input, text, sizeof(text), &stats_mode);
    CHECK(strstr(text, "Input replay  frame 42") != NULL);
    input.replay = false;

    Xgrid2OverlayCanvas canvas;
    memset(&canvas, 0, sizeof(canvas));
    input.input = false;
    input.diagnostics = true;
    xgrid2_overlay_options_init(&options);
    options.detail = 1;
    int x = -1, y = -1;
    CHECK(xgrid2_overlay_render(&canvas, &input, &options, 1280, 720, &x, &y));
    CHECK(canvas.pixels != NULL && canvas.width > 0 && canvas.height > 0);
    CHECK(x == 12 && y == 12);
    CHECK(canvas.pixels[3] == (uint8_t)(75 * 255 / 100));
    int white = 0;
    int graph = 0;
    const size_t pixels = (size_t)canvas.width * (size_t)canvas.height;
    for (size_t i = 0; i < pixels; i++) {
        const uint8_t *p = canvas.pixels + i * 4u;
        if (p[0] == 255 && p[1] == 255 && p[2] == 255 && p[3] == 255) {
            white++;
        }
        if (p[0] == 20 && p[1] == 22 && p[2] == 26 && p[3] == 255) {
            graph++;
        }
    }
    CHECK(white > 100);
    CHECK(graph > 1000);
    const int full_height = canvas.height;
    options.position = 3;
    CHECK(xgrid2_overlay_render(&canvas, &input, &options, 1280, 720, &x, &y));
    CHECK(x == 1280 - canvas.width - 12);
    CHECK(y == 720 - canvas.height - 12);
    options.position = 0;
    options.detail = 0;
    CHECK(xgrid2_overlay_render(&canvas, &input, &options, 1280, 720, &x, &y));
    CHECK(canvas.height < full_height);
    options.scale = 4;
    options.detail = 1;
    CHECK(xgrid2_overlay_render(&canvas, &input, &options, 640, 360, &x, &y));
    CHECK(canvas.width <= 640 - 24 && canvas.height <= 360 - 24);
    CHECK(x >= 0 && y >= 0);
    input.diagnostics = false;
    CHECK(!xgrid2_overlay_render(&canvas, &input, &options, 1280, 720, &x, &y));
    xgrid2_overlay_canvas_free(&canvas);
    CHECK(canvas.pixels == NULL && canvas.width == 0 && canvas.height == 0);
}

static void test_input_parse(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("INPUT ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_ERROR && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("INPUT INFO", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_INFO && req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("INPUT RECORD STOP", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_RECORD_STOP && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("INPUT RECORD STATE", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_RECORD_STATE && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("INPUT PLAY STOP", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_PLAY_STOP && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("INPUT PLAY STATE", &req) == 0);
    CHECK(req.id == XGRID_CMD_INPUT_PLAY_STATE && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("FRAME HASH", &req) == 0);
    CHECK(req.id == XGRID_CMD_FRAME_HASH && req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("FRAME OTHER", &req) != 0);
    CHECK(xgrid2_control_parse_line("INPUT UNKNOWN", &req) != 0);
    CHECK(xgrid2_control_parse_line("INPUT RECORD START", &req) != 0);
    CHECK(xgrid2_control_parse_line("INPUT RECORD START not-base64", &req) != 0);

    const char *path = "C:/data/recordings/input.xgin";
    char *encoded = xgrid2_base64_encode(path, strlen(path));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[512];
        snprintf(line, sizeof(line), "INPUT RECORD START %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_INPUT_RECORD_START && req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "INPUT PLAY START %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_INPUT_PLAY_START && req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "INPUT PLAY UNTIL %s 1 2", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_INPUT_PLAY_UNTIL && req.argc == 2 &&
              req.args[0] == 1 && req.args[1] == 2 &&
              req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        const char *paths = "C:/old.xgin\nC:/new.xgin";
        char *encoded_paths = xgrid2_base64_encode(paths, strlen(paths));
        CHECK(encoded_paths != NULL);
        if (encoded_paths != NULL) {
            snprintf(line, sizeof(line), "INPUT RERECORD START %s 4294967295 7",
                     encoded_paths);
            CHECK(xgrid2_control_parse_line(line, &req) == 0);
            CHECK(req.id == XGRID_CMD_INPUT_RERECORD_START && req.argc == 2 &&
                  (uint32_t)req.args[0] == UINT32_MAX && req.args[1] == 7 &&
                  req.result == XGRID2_RESULT_PLAIN);
            CHECK(req.text != NULL && strcmp(req.text, paths) == 0);
            xgrid2_control_request_clear(&req);
            snprintf(line, sizeof(line), "INPUT RERECORD START %s -1 2",
                     encoded_paths);
            CHECK(xgrid2_control_parse_line(line, &req) != 0);
            free(encoded_paths);
        }
        snprintf(line, sizeof(line), "INPUT PLAY UNTIL %s 1", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "INPUT PLAY UNTIL %s 1 x", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        free(encoded);
    }
}

static uint32_t test_read_le32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint64_t test_read_le64(const uint8_t *p)
{
    return (uint64_t)test_read_le32(p) |
           ((uint64_t)test_read_le32(p + 4) << 32);
}

static void test_display_sink(void)
{
    CHECK(!xgrid2_display_ready());
    CHECK(!xgrid2_display_open(NULL));
    CHECK(!xgrid2_display_open(""));
    CHECK(!xgrid2_display_ready());

    char name[96];
#ifdef _WIN32
    snprintf(name, sizeof(name), "Local\\XGridDisplayTest-%u", TEST_PID());
#else
    snprintf(name, sizeof(name), "/xgrid-disp-test-%u", TEST_PID());
#endif
    CHECK(xgrid2_display_open(name));
    CHECK(xgrid2_display_ready());
    xgrid2_display_publish(640, 480, 42);

    const uint8_t *view = NULL;
#ifdef _WIN32
    HANDLE map = OpenFileMappingA(FILE_MAP_READ, FALSE, name);
    CHECK(map != NULL);
    if (map != NULL) {
        view = (const uint8_t *)MapViewOfFile(map, FILE_MAP_READ, 0, 0, 32);
    }
#else
    int fd = shm_open(name, O_RDONLY, 0);
    CHECK(fd >= 0);
    if (fd >= 0) {
        void *mapped = mmap(NULL, 32, PROT_READ, MAP_SHARED, fd, 0);
        if (mapped != MAP_FAILED) {
            view = (const uint8_t *)mapped;
        }
    }
#endif
    CHECK(view != NULL);
    if (view != NULL) {
        CHECK(test_read_le32(view) == 0x53444758u);
        CHECK(test_read_le32(view + 4) == 640);
        CHECK(test_read_le32(view + 8) == 480);
        CHECK(test_read_le32(view + 12) == 2560);
        CHECK(test_read_le64(view + 16) == 42);
        xgrid2_display_publish(800, 600, 43);
        CHECK(test_read_le32(view + 4) == 800);
        CHECK(test_read_le32(view + 8) == 600);
        CHECK(test_read_le32(view + 12) == 3200);
        CHECK(test_read_le64(view + 16) == 43);
        xgrid2_display_publish(0, 0, 99);
        CHECK(test_read_le64(view + 16) == 43);
    }
#ifdef _WIN32
    if (view != NULL) {
        UnmapViewOfFile(view);
    }
    if (map != NULL) {
        CloseHandle(map);
    }
#else
    if (view != NULL) {
        munmap((void *)view, 32);
    }
    if (fd >= 0) {
        close(fd);
    }
#endif
    xgrid2_display_close();
    CHECK(!xgrid2_display_ready());
    xgrid2_display_publish(100, 100, 50);
}

static void test_input_module(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char dir[512];
    snprintf(dir, sizeof(dir), "%s/xgrid2-input-test-%u", tmp, TEST_PID());
    if (TEST_MKDIR(dir) != 0) {
        return;
    }
    char record_path[640];
    char tail_path[640];
    char shutdown_path[640];
    snprintf(record_path, sizeof(record_path), "%s/input.xgin", dir);
    snprintf(tail_path, sizeof(tail_path), "%s/tail.xgin", dir);
    snprintf(shutdown_path, sizeof(shutdown_path), "%s/shutdown.xgin", dir);

    Xgrid2InputPad pads[XGRID2_INPUT_PADS];
    memset(pads, 0, sizeof(pads));
    xgrid2_input_configure("testcore", "testbuild");
    xgrid2_input_shutdown(0, 0);
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_IDLE);
    CHECK(!xgrid2_input_record_active());

    CHECK(xgrid2_input_record_start(record_path, 0x4D530002u, 0xAABBCCDDu,
                                    100, 1000000000ull, pads));
    CHECK(xgrid2_input_record_active());
    CHECK(xgrid2_input_record_entries() == 1);
    CHECK(!xgrid2_input_record_start(record_path, 0, 0, 100, 1000000000ull,
                                     pads));
    xgrid2_input_observe_pad(0, &pads[0], 101, 1010000000ull);
    CHECK(xgrid2_input_record_entries() == 1);
    pads[0].buttons = 1;
    xgrid2_input_observe_pad(0, &pads[0], 101, 1010000000ull);
    CHECK(xgrid2_input_record_entries() == 2);
    xgrid2_input_observe_pad(0, &pads[0], 102, 1020000000ull);
    CHECK(xgrid2_input_record_entries() == 2);
    pads[1].buttons = 2;
    xgrid2_input_observe_pad(1, &pads[1], 103, 1030000000ull);
    CHECK(xgrid2_input_record_entries() == 3);
    xgrid2_input_record_stop(110, 1100000000ull);
    CHECK(!xgrid2_input_record_active());

    FILE *file = fopen(record_path, "rb");
    CHECK(file != NULL);
    if (file != NULL) {
        uint8_t data[128 + 144 * 4];
        const size_t got = fread(data, 1, sizeof(data), file);
        fclose(file);
        CHECK(got == 128 + 144 * 3);
        if (got == 128 + 144 * 3) {
            CHECK(test_read_le32(data) == 0x52494758u);
            CHECK((uint16_t)(data[4] | (data[5] << 8)) == 2);
            CHECK((uint16_t)(data[6] | (data[7] << 8)) == 128);
            CHECK(test_read_le32(data + 8) == 4);
            CHECK(test_read_le32(data + 12) == 144);
            CHECK(test_read_le64(data + 16) == 100);
            CHECK(test_read_le32(data + 24) == 0x4D530002u);
            CHECK(test_read_le32(data + 32) == 0xAABBCCDDu);
            CHECK(strcmp((const char *)data + 40, "testcore") == 0);
            CHECK(strcmp((const char *)data + 56, "testbuild") == 0);
            CHECK(test_read_le64(data + 104) == 110);
            CHECK(test_read_le64(data + 112) == 100000000ull);
            CHECK(test_read_le64(data + 128) == 0);
            CHECK(test_read_le64(data + 128 + 8) == 100);
            CHECK(test_read_le64(data + 128 + 144) == 10000000ull);
            CHECK(test_read_le64(data + 128 + 144 + 8) == 101);
            CHECK(test_read_le32(data + 128 + 144 + 16) == 1);
            CHECK(test_read_le64(data + 128 + 288) == 30000000ull);
            CHECK(test_read_le64(data + 128 + 288 + 8) == 103);
            CHECK(test_read_le32(data + 128 + 288 + 16) == 1);
            CHECK(test_read_le32(data + 128 + 288 + 16 + 32) == 2);
        }
    }

    CHECK(!xgrid2_input_play_start(record_path, 0x4D530003u, 0xAABBCCDDu, 50,
                                   2000000000ull));
    char error[512];
    xgrid2_input_error_copy(error, sizeof(error));
    CHECK(strstr(error, "belongs to title") != NULL);
    CHECK(!xgrid2_input_play_start(record_path, 0x4D530002u, 0xAABBCCDEu, 50,
                                   2000000000ull));
    xgrid2_input_error_copy(error, sizeof(error));
    CHECK(strstr(error, "does not match") != NULL);

    xgrid2_input_configure("othercore", "testbuild");
    CHECK(!xgrid2_input_play_start(record_path, 0x4D530002u, 0xAABBCCDDu, 50,
                                   2000000000ull));
    xgrid2_input_error_copy(error, sizeof(error));
    CHECK(strstr(error, "othercore") != NULL);
    xgrid2_input_configure("testcore", "testbuild");

    CHECK(xgrid2_input_play_start(record_path, 0x4D530002u, 0xAABBCCDDu, 50,
                                  2000000000ull));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_ACTIVE);
    XGridCoreInputInfo info;
    xgrid2_input_info(&info, 2100000000ull);
    CHECK(info.play_state == XGRID2_INPUT_PLAY_ACTIVE &&
          info.record_active == 0 && info.play_elapsed_ns == 100000000ull &&
          info.play_frame == 100 && info.record_entries == 3);
    Xgrid2InputPad replay[XGRID2_INPUT_PADS];
    CHECK(xgrid2_input_play_read(50, replay));
    CHECK(replay[0].buttons == 0 && replay[1].buttons == 0);
    CHECK(xgrid2_input_play_read(51, replay));
    CHECK(replay[0].buttons == 1 && replay[1].buttons == 0);
    CHECK(!xgrid2_input_tick(51, true, 2100000000ull));
    CHECK(xgrid2_input_play_read(53, replay));
    CHECK(replay[0].buttons == 1 && replay[1].buttons == 2);
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_FINISHED);
    CHECK(xgrid2_input_play_read(60, replay));
    CHECK(replay[1].buttons == 2);
    xgrid2_input_play_stop();
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_IDLE);
    CHECK(!xgrid2_input_play_read(60, replay));

    CHECK(xgrid2_input_play_until(record_path, 0x4D530002u, 0xAABBCCDDu, 10,
                                  3000000000ull, 2));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_ACTIVE);
    CHECK(!xgrid2_input_tick(11, true, 3100000000ull));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_ACTIVE);
    CHECK(xgrid2_input_tick(12, true, 3200000000ull));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_IDLE);
    CHECK(!xgrid2_input_play_read(12, replay));
    CHECK(!xgrid2_input_tick(13, true, 3300000000ull));

    CHECK(xgrid2_input_rerecord_start(record_path, tail_path, 1, 0x4D530002u,
                                      0xAABBCCDDu, 20, 4000000000ull));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_ACTIVE);
    CHECK(!xgrid2_input_record_active());
    CHECK(!xgrid2_input_tick(20, true, 4000000000ull));
    CHECK(xgrid2_input_play_read(20, replay));
    CHECK(xgrid2_input_tick(21, true, 4500000000ull));
    CHECK(xgrid2_input_play_state() == XGRID2_INPUT_PLAY_IDLE);
    CHECK(xgrid2_input_record_active());
    CHECK(xgrid2_input_record_entries() == 1);
    pads[2].buttons = 4;
    xgrid2_input_observe_pad(2, &pads[2], 22, 4600000000ull);
    CHECK(xgrid2_input_record_entries() == 2);
    xgrid2_input_record_stop(30, 5000000000ull);
    CHECK(!xgrid2_input_record_active());
    file = fopen(tail_path, "rb");
    CHECK(file != NULL);
    if (file != NULL) {
        uint8_t data[128 + 144 * 2];
        const size_t got = fread(data, 1, sizeof(data), file);
        fclose(file);
        CHECK(got == 128 + 144 * 2);
        if (got == 128 + 144 * 2) {
            CHECK(test_read_le64(data + 16) == 21);
            CHECK(test_read_le32(data + 32) == 0);
            CHECK(test_read_le64(data + 104) == 30);
            CHECK(test_read_le64(data + 128 + 8) == 21);
            CHECK(test_read_le64(data + 128 + 144 + 8) == 22);
            CHECK(test_read_le32(data + 128 + 144 + 16 + 64) == 4);
        }
    }

    CHECK(xgrid2_input_record_start(shutdown_path, 0x4D530002u, 0x11223344u,
                                    7, 6000000000ull, pads));
    xgrid2_input_shutdown(42, 6500000000ull);
    CHECK(!xgrid2_input_record_active());
    file = fopen(shutdown_path, "rb");
    CHECK(file != NULL);
    if (file != NULL) {
        uint8_t header[128];
        const size_t got = fread(header, 1, sizeof(header), file);
        fclose(file);
        CHECK(got == sizeof(header));
        if (got == sizeof(header)) {
            CHECK(test_read_le64(header + 16) == 7);
            CHECK(test_read_le64(header + 104) == 42);
            CHECK(test_read_le64(header + 112) == 500000000ull);
        }
    }
    remove(record_path);
    remove(tail_path);
    remove(shutdown_path);
    TEST_RMDIR(dir);
}

static uint32_t test_window_u32(const void *base, size_t offset)
{
    uint32_t value;
    memcpy(&value, (const uint8_t *)base + offset, sizeof(value));
    return value;
}

static void test_mouse_module(void)
{
    union {
        uint8_t bytes[XGRID_INPUT_SIZE];
        uint32_t words[XGRID_INPUT_SIZE / sizeof(uint32_t)];
    } section;
    memset(&section, 0, sizeof(section));
    section.bytes[0] = 'X';
    section.bytes[1] = 'G';
    section.bytes[2] = 'D';
    section.bytes[3] = 'I';
    uint32_t version = XGRID_INPUT_VERSION;
    memcpy(section.bytes + 4, &version, sizeof(version));

    Xgrid2Mouse mouse;
    xgrid2_mouse_init(&mouse, section.bytes);
    CHECK(!xgrid2_mouse_capture_requested(&mouse));
    CHECK(!mouse.held);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == 0);

    uint32_t capture = XGRID_INPUT_MOUSE_CAPTURE;
    memcpy(section.bytes + XGRID_INPUT_MOUSE_FLAGS_OFFSET, &capture,
           sizeof(capture));
    CHECK(xgrid2_mouse_capture_requested(&mouse));

    /* Motion while released is ignored. */
    xgrid2_mouse_move(&mouse, 4.0f, -2.0f);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == 0);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == 0);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == 0);

    xgrid2_mouse_begin(&mouse);
    CHECK(mouse.held);
    xgrid2_mouse_move(&mouse, 0.5f, 0.25f);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == 0);
    xgrid2_mouse_move(&mouse, 0.75f, 0.5f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == 1);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == 0);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == 2);

    xgrid2_mouse_move(&mouse, -3.25f, 1.0f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == -2);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == 1);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == 4);

    /* Fractions carry across calls; NaN is ignored; large input clamps. */
    xgrid2_mouse_move(&mouse, 0.5f, 0.5f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == -2);
    xgrid2_mouse_move(&mouse, 0.5f, 0.5f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == -1);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == 2);
    volatile float zero = 0.0f;
    xgrid2_mouse_move(&mouse, zero / zero, 1.0f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == -1);
    xgrid2_mouse_move(&mouse, 20000.0f, -20000.0f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == 9999);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == -9997);

    /* Buttons: 1..5 map to bits 0..4; out-of-range and released ignored. */
    xgrid2_mouse_button(&mouse, 0, true);
    xgrid2_mouse_button(&mouse, 6, true);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 0);
    xgrid2_mouse_button(&mouse, 1, true);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 1);
    xgrid2_mouse_button(&mouse, 3, true);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 5);
    xgrid2_mouse_button(&mouse, 5, true);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 0x15);
    xgrid2_mouse_button(&mouse, 1, false);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 0x14);

    /* End releases and clears buttons; totals stay cumulative and floor. */
    xgrid2_mouse_end(&mouse);
    CHECK(!mouse.held);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 0);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == 9999);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 4) == -9997);
    const uint32_t stopped = test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12);
    xgrid2_mouse_move(&mouse, 5.0f, 5.0f);
    xgrid2_mouse_button(&mouse, 2, true);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 8) == 0);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == stopped);

    /* Re-entering capture starts with no held buttons or carried fraction. */
    xgrid2_mouse_begin(&mouse);
    xgrid2_mouse_move(&mouse, 0.5f, 0.0f);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == stopped);
    xgrid2_mouse_move(&mouse, 0.5f, 0.0f);
    CHECK((int32_t)test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET) == 10000);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == stopped + 2);

    /* A wrong magic or version makes the writer and flag reader inert. */
    Xgrid2Mouse bad;
    xgrid2_mouse_init(&bad, section.bytes);
    uint32_t bad_magic = 0;
    memcpy(section.bytes, &bad_magic, sizeof(bad_magic));
    CHECK(!xgrid2_mouse_capture_requested(&bad));
    xgrid2_mouse_begin(&bad);
    xgrid2_mouse_move(&bad, 1.0f, 1.0f);
    CHECK(test_window_u32(section.bytes, XGRID_INPUT_MOUSE_OFFSET + 12) == stopped + 2);
    xgrid2_mouse_init(&bad, NULL);
    CHECK(!xgrid2_mouse_capture_requested(&bad));
    xgrid2_mouse_end(&bad);
}

typedef struct TestXgdiSection {
    uint8_t *bytes;
#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
    char path[512];
#endif
} TestXgdiSection;

static bool test_xgdi_section_open(TestXgdiSection *section, const char *name)
{
    memset(section, 0, sizeof(*section));
#ifndef _WIN32
    section->fd = -1;
#endif
#ifdef _WIN32
    section->mapping = CreateFileMappingA(
        INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, XGRID_INPUT_SIZE, name);
    if (section->mapping == NULL) {
        return false;
    }
    section->bytes = (uint8_t *)MapViewOfFile(
        section->mapping, FILE_MAP_ALL_ACCESS, 0, 0, XGRID_INPUT_SIZE);
    if (section->bytes == NULL) {
        CloseHandle(section->mapping);
        section->mapping = NULL;
        return false;
    }
#else
    snprintf(section->path, sizeof(section->path), "%s", name);
    remove(name);
    section->fd = open(name, O_CREAT | O_RDWR | O_TRUNC, 0600);
    if (section->fd < 0) {
        return false;
    }
    if (ftruncate(section->fd, (off_t)XGRID_INPUT_SIZE) != 0) {
        close(section->fd);
        section->fd = -1;
        remove(name);
        return false;
    }
    void *view = mmap(NULL, XGRID_INPUT_SIZE, PROT_READ | PROT_WRITE,
                      MAP_SHARED, section->fd, 0);
    if (view == MAP_FAILED) {
        close(section->fd);
        section->fd = -1;
        remove(name);
        return false;
    }
    section->bytes = (uint8_t *)view;
#endif
    memset(section->bytes, 0, XGRID_INPUT_SIZE);
    return true;
}

static void test_xgdi_section_close(TestXgdiSection *section)
{
    if (section->bytes == NULL) {
        return;
    }
#ifdef _WIN32
    UnmapViewOfFile(section->bytes);
    if (section->mapping != NULL) {
        CloseHandle(section->mapping);
        section->mapping = NULL;
    }
#else
    munmap(section->bytes, XGRID_INPUT_SIZE);
    if (section->fd >= 0) {
        close(section->fd);
        section->fd = -1;
    }
    if (section->path[0] != '\0') {
        remove(section->path);
        section->path[0] = '\0';
    }
#endif
    section->bytes = NULL;
}

static uint16_t test_window_u16(const void *base, size_t offset)
{
    uint16_t value;
    memcpy(&value, (const uint8_t *)base + offset, sizeof(value));
    return value;
}

static void test_xgdi_module(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char name[512];
#ifdef _WIN32
    snprintf(name, sizeof(name), "Local\\XGridInputTest-%u", TEST_PID());
#else
    snprintf(name, sizeof(name), "%s/xgrid2-xgdi-test-%u.shm", tmp,
             TEST_PID());
#endif
    TestXgdiSection section;
    CHECK(test_xgdi_section_open(&section, name));
    if (section.bytes == NULL) {
        return;
    }

    Xgrid2Xgdi xgdi;
    xgrid2_xgdi_init(&xgdi);
    CHECK(!xgrid2_xgdi_ready(&xgdi));
    CHECK(xgrid2_xgdi_section(&xgdi) == NULL);
    CHECK(!xgrid2_xgdi_open(&xgdi, NULL));
    CHECK(!xgrid2_xgdi_open(&xgdi, ""));
    CHECK(!xgrid2_xgdi_open(&xgdi, "/xgrid2-missing-xgdi-section"));
    CHECK(xgrid2_xgdi_open(&xgdi, name));
    CHECK(xgrid2_xgdi_ready(&xgdi));
    CHECK(xgrid2_xgdi_section(&xgdi) != NULL);
    CHECK(xgrid2_xgdi_open(&xgdi, name));

    const uint32_t words[XGRID2_XGDI_PAD_WORDS] = {
        0x1111u, 0x2222u, 0x3333u, 0x4444u, 0x5555u, 0x6666u, 0x7777u};
    uint32_t header[3] = {0x49444758u, XGRID_INPUT_VERSION,
                          XGRID_INPUT_PADS};
    memcpy(section.bytes, header, sizeof(header));
    uint8_t *record = section.bytes + XGRID_INPUT_HEADER;
    uint64_t publish = xgrid_input_host_ns();
    uint32_t sequence = 2;
    memcpy(record, words, sizeof(words));
    memcpy(record + XGRID_INPUT_PUBLISH_OFFSET, &publish, sizeof(publish));
    memcpy(record + XGRID_INPUT_SEQUENCE_OFFSET, &sequence,
           sizeof(sequence));

    Xgrid2XgdiPad pad;
    CHECK(xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(pad.valid && !pad.updated);
    CHECK(pad.publish_ns == publish);
    CHECK(memcmp(pad.words, words, sizeof(words)) == 0);
    CHECK(!xgrid2_xgdi_read(&xgdi, XGRID_INPUT_PADS, &pad));
    CHECK(!xgrid2_xgdi_read(NULL, 0, &pad));

    /* The first sequence after open is the startup state, not latency. */
    XGridInputLatencyStats stats;
    xgrid2_xgdi_latency(&xgdi, &stats);
    CHECK(stats.samples == 0);

    uint64_t now = xgrid_input_host_ns();
    uint64_t changed_publish = now > 2000000ull ? now - 2000000ull : now / 2;
    uint32_t changed_words[XGRID2_XGDI_PAD_WORDS];
    memcpy(changed_words, words, sizeof(changed_words));
    changed_words[0] = 0x1234u;
    sequence = 4;
    memcpy(record, changed_words, sizeof(changed_words));
    memcpy(record + XGRID_INPUT_PUBLISH_OFFSET, &changed_publish,
           sizeof(changed_publish));
    memcpy(record + XGRID_INPUT_SEQUENCE_OFFSET, &sequence,
           sizeof(sequence));
    CHECK(xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(pad.valid && pad.updated && pad.words[0] == 0x1234u);
    CHECK(pad.publish_ns == changed_publish);
    xgrid2_xgdi_latency(&xgdi, &stats);
    CHECK(stats.samples == 1);
    CHECK(stats.last_us >= 1000u);

    /* Same sequence is steady; an odd sequence is mid-write. */
    CHECK(xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(pad.valid && !pad.updated);
    xgrid2_xgdi_latency(&xgdi, &stats);
    CHECK(stats.samples == 1);
    sequence = 5;
    changed_words[0] = 0x2345u;
    memcpy(record, changed_words, sizeof(changed_words));
    memcpy(record + XGRID_INPUT_SEQUENCE_OFFSET, &sequence,
           sizeof(sequence));
    CHECK(!xgrid2_xgdi_read(&xgdi, 0, &pad));
    sequence = 6;
    memcpy(record + XGRID_INPUT_SEQUENCE_OFFSET, &sequence,
           sizeof(sequence));
    CHECK(xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(pad.valid && pad.updated && pad.words[0] == 0x2345u);
    xgrid2_xgdi_latency(&xgdi, &stats);
    CHECK(stats.samples == 2);

    /* Bad header magic: reads, speed and rumble are inert. */
    uint32_t bad_magic = 0;
    memcpy(section.bytes, &bad_magic, sizeof(bad_magic));
    CHECK(!xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(!xgrid2_xgdi_set_speed(&xgdi, 4));
    CHECK(!xgrid2_xgdi_write_rumble(&xgdi, 0, 1, 2));
    memcpy(section.bytes, header, sizeof(header));
    bad_magic = XGRID_INPUT_VERSION + 1u;
    memcpy(section.bytes + 4, &bad_magic, sizeof(bad_magic));
    CHECK(!xgrid2_xgdi_read(&xgdi, 0, &pad));
    memcpy(section.bytes, header, sizeof(header));

    /* Speed clamps to 1..8 in the header's fourth word. */
    CHECK(xgrid2_xgdi_set_speed(&xgdi, 4));
    CHECK(test_window_u32(section.bytes, 12) == 4);
    CHECK(xgrid2_xgdi_set_speed(&xgdi, 0));
    CHECK(test_window_u32(section.bytes, 12) == 1);
    CHECK(xgrid2_xgdi_set_speed(&xgdi, 99));
    CHECK(test_window_u32(section.bytes, 12) == 8);

    /* Rumble writes complete an odd/even seqlock and skip repeats. */
    const size_t tail0 = XGRID_INPUT_HEADER + XGRID_INPUT_INPUT;
    CHECK(xgrid2_xgdi_write_rumble(&xgdi, 0, 0x1234, 0x5678));
    CHECK(test_window_u32(section.bytes, tail0 + 4) == 2);
    CHECK(test_window_u16(section.bytes, tail0) == 0x1234);
    CHECK(test_window_u16(section.bytes, tail0 + 2) == 0x5678);
    CHECK(!xgrid2_xgdi_write_rumble(&xgdi, 0, 0x1234, 0x5678));
    CHECK(test_window_u32(section.bytes, tail0 + 4) == 2);
    CHECK(xgrid2_xgdi_write_rumble(&xgdi, 0, 0, 0xffff));
    CHECK(test_window_u32(section.bytes, tail0 + 4) == 4);
    CHECK(test_window_u16(section.bytes, tail0) == 0);
    CHECK(test_window_u16(section.bytes, tail0 + 2) == 0xffff);
    const size_t tail1 = XGRID_INPUT_HEADER + XGRID_INPUT_STRIDE +
                         XGRID_INPUT_INPUT;
    CHECK(xgrid2_xgdi_write_rumble(&xgdi, 1, 7, 9));
    CHECK(test_window_u32(section.bytes, tail1 + 4) == 2);
    CHECK(!xgrid2_xgdi_write_rumble(&xgdi, XGRID_INPUT_PADS, 1, 2));

    /* Reopening an existing section resets tracking and keeps values. */
    xgrid2_xgdi_close(&xgdi);
    CHECK(!xgrid2_xgdi_ready(&xgdi));
    CHECK(xgrid2_xgdi_open(&xgdi, name));
    CHECK(xgrid2_xgdi_read(&xgdi, 0, &pad));
    CHECK(pad.valid && !pad.updated);
    CHECK(xgrid2_xgdi_write_rumble(&xgdi, 0, 0x1111, 0x2222));
    CHECK(test_window_u32(section.bytes, tail0 + 4) == 6);
    xgrid2_xgdi_destroy(&xgdi);

    test_xgdi_section_close(&section);
}

static void test_input_latency_window(void)
{
    XGridInputLatencyWindow window;
    XGridInputLatencyStats stats;
    memset(&window, 0, sizeof(window));

    /* Startup state (no timestamp yet) is not a latency sample. */
    const uint64_t now = xgrid_input_host_ns();
    CHECK(now >= 1000000);
    CHECK(!xgrid_input_latency_add(&window, 0, now));
    CHECK(xgrid_input_latency_add(&window, now - 1000000, now));
    xgrid_input_latency_snapshot(&window, &stats);
    CHECK(stats.samples == 1);
    CHECK(stats.last_us == 1000);
    CHECK(stats.last_us == stats.max_us);
    CHECK(stats.p50_us <= stats.p95_us && stats.p95_us <= stats.p99_us);
}

static void test_pad_mapping(void)
{
    const uint32_t words[XGRID2_PAD_WORDS] = {
        (1u << 0) | (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4) |
            (1u << 5) | (1u << 6) | (1u << 7) | (1u << 8) | (1u << 9) |
            (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13) |
            (1u << 14),
        (uint32_t)-1234, 5678, 40000u, (uint32_t)-40000, 32767, 255,
    };
    NcPadState pad;
    xgrid2_pad_from_words(&pad, words);
    CHECK(pad.buttons == (NC_PAD_DPAD_UP | NC_PAD_DPAD_DOWN |
                          NC_PAD_DPAD_LEFT | NC_PAD_DPAD_RIGHT |
                          NC_PAD_START | NC_PAD_BACK | NC_PAD_LTHUMB |
                          NC_PAD_RTHUMB));
    for (int i = 0; i < 6; i++) {
        CHECK(pad.analog[i] == 0xff);
    }
    CHECK(pad.analog[6] == 0xff && pad.analog[7] == 1);
    CHECK(pad.lx == -1234 && pad.ly == 5678);
    CHECK(pad.rx == 32767 && pad.ry == -32768);

    /* Guide is not part of the XID gamepad digital word. */
    const uint32_t guide_only[XGRID2_PAD_WORDS] = {1u << 14, 0, 0, 0, 0, 0, 0};
    xgrid2_pad_from_words(&pad, guide_only);
    CHECK(pad.buttons == 0 && pad.analog[0] == 0);

    /* Shell SBC packing round-trips through xbased's NcSbcState. */
    const uint32_t sbc_words[XGRID2_PAD_WORDS] = {
        (1u << 0) | (1u << 31),
        (1u << 6) | (128u << 8) | (200u << 16) | (15u << 24),
        (uint16_t)-12345 | ((uint32_t)(uint16_t)32767 << 16),
        (uint16_t)-32768 | (0xfeu << 16) | (1u << 24),
        0x56781234u,
        0x00009abcu,
        0xdeadbeefu,
    };
    NcSbcState sbc;
    uint8_t flags = 0xff;
    xgrid2_sbc_from_words(&sbc, &flags, sbc_words);
    CHECK(sbc.buttons == ((1ull << 0) | (1ull << 31) | (1ull << 38)));
    CHECK(sbc.aim_x == 128 && sbc.aim_y == 200 && sbc.tuner == 15);
    CHECK(sbc.rotation == -12345 && sbc.sight_x == 32767);
    CHECK(sbc.sight_y == -32768 && sbc.gear == -2);
    CHECK(sbc.pedal[0] == 0x1234 && sbc.pedal[1] == 0x5678);
    CHECK(sbc.pedal[2] == 0x9abc && flags == 0x01);
    uint32_t back[XGRID2_PAD_WORDS];
    xgrid2_sbc_to_words(&sbc, flags, back);
    for (int i = 0; i < 6; i++) {
        CHECK(back[i] == sbc_words[i]);
    }
    CHECK(back[6] == 0);

    /* SBC pointer aim follows the primary core's activation/flag rules. */
    Xgrid2SbcPointerState pointer_state = {0};
    NcSbcState aimed = {0};
    aimed.aim_x = 128;
    aimed.aim_y = 128;
    aimed.gear = -1;
    Xgrid2PadPointer pointer;
    memset(&pointer, 0, sizeof(pointer));
    pointer.over_picture = true;
    pointer.x = 0.5f;
    pointer.y = -0.25f;
    pointer.left = true;
    xgrid2_sbc_apply_pointer(&pointer_state, &aimed, 0, &pointer);
    CHECK(pointer_state.active && pointer_state.initialized);
    CHECK(aimed.aim_x == 191 && aimed.aim_y == 96);
    CHECK((aimed.buttons & 1u) != 0);

    aimed.buttons = 0;
    pointer.left = false;
    pointer.middle = true;
    pointer.right = true;
    xgrid2_sbc_apply_pointer(&pointer_state, &aimed, 0, &pointer);
    CHECK((aimed.buttons & 7u) == 6u);

    NcSbcState pad_aim = {0};
    pad_aim.aim_x = 200;
    pad_aim.aim_y = 100;
    pointer.middle = false;
    pointer.right = false;
    pointer.left = true;
    pointer_state.active = false;
    xgrid2_sbc_apply_pointer(&pointer_state, &pad_aim,
                             XGRID_XID_SBC_FLAG_PAD_AIM, &pointer);
    CHECK(pad_aim.aim_x == 200 && pad_aim.aim_y == 100);
    CHECK((pad_aim.buttons & 1u) != 0);
    CHECK(!pointer_state.active);

    pointer.over_picture = false;
    pointer.left = false;
    xgrid2_sbc_apply_pointer(&pointer_state, &aimed, 0, &pointer);
    CHECK(!pointer_state.active && !pointer_state.initialized);

    /* Light-gun pointer aim, center disambiguation, movement and reload. */
    Xgrid2LightgunState gun_state = {0};
    Xgrid2LightgunSample sample;
    memset(&sample, 0, sizeof(sample));
    Xgrid2LightgunOutput gun;
    sample.pointer_over_picture = true;
    sample.pointer_x = 0.25f;
    sample.pointer_y = -0.5f;
    sample.pointer_trigger = true;
    xgrid2_lightgun_update(&gun_state, 1000, &sample, &gun);
    CHECK(gun.on_screen && gun.trigger);
    CHECK(gun.lx == 8192 && gun.ly == 16384);
    sample.pointer_x = 0.0f;
    sample.pointer_y = 0.0f;
    sample.pointer_trigger = false;
    xgrid2_lightgun_update(&gun_state, 1016, &sample, &gun);
    CHECK(gun.on_screen && !gun.trigger && gun.lx == 1 && gun.ly == 0);
    sample.pointer_over_picture = false;
    xgrid2_lightgun_update(&gun_state, 1032, &sample, &gun);
    CHECK(!gun.on_screen && gun.lx == 0 && gun.ly == 0);

    memset(&gun_state, 0, sizeof(gun_state));
    memset(&sample, 0, sizeof(sample));
    sample.move_x = 0.5f;
    sample.move_y = 0.5f;
    xgrid2_lightgun_update(&gun_state, 1000, &sample, &gun);
    CHECK(gun.on_screen && gun.lx == 1 && gun.ly == 0);
    for (int64_t ms = 1016; ms <= 1516; ms += 100) {
        xgrid2_lightgun_update(&gun_state, ms, &sample, &gun);
    }
    xgrid2_lightgun_update(&gun_state, 1516, &sample, &gun);
    CHECK(gun.on_screen && gun.lx == 32767 && gun.ly == -32767);
    sample.move_x = 0.0f;
    sample.move_y = 0.0f;
    xgrid2_lightgun_update(&gun_state, 1548, &sample, &gun);
    CHECK(gun.on_screen && gun.lx == 32767);

    memset(&gun_state, 0, sizeof(gun_state));
    memset(&sample, 0, sizeof(sample));
    sample.pointer_over_picture = true;
    sample.pointer_x = 0.2f;
    sample.pointer_y = 0.2f;
    xgrid2_lightgun_update(&gun_state, 1000, &sample, &gun);
    CHECK(gun.on_screen && !gun.trigger);
    sample.pointer_reload = true;
    xgrid2_lightgun_update(&gun_state, 1016, &sample, &gun);
    CHECK(!gun.on_screen && !gun.trigger && gun.lx == 0 && gun.ly == 0);
    xgrid2_lightgun_update(&gun_state, 1046, &sample, &gun);
    CHECK(!gun.on_screen && gun.trigger);
    xgrid2_lightgun_update(&gun_state, 1166, &sample, &gun);
    CHECK(!gun.on_screen && gun.trigger);
    sample.pointer_reload = false;
    xgrid2_lightgun_update(&gun_state, 1167, &sample, &gun);
    CHECK(gun.on_screen && !gun.trigger);

    /* xbased light-gun reports: trigger in A, B/X/Y/black/white, aim and
     * on-screen bit, with no stick-click digital bits. */
    const uint32_t gun_words[XGRID2_PAD_WORDS] = {
        (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4) | (1u << 5) |
            (1u << 6) | (1u << 7) | (1u << 8) | (1u << 9) | (1u << 10) |
            (1u << 11) | (1u << 12) | (1u << 13),
        0,
        0,
        0,
        0,
        0,
        0,
    };
    memset(&gun_state, 0, sizeof(gun_state));
    memset(&pointer, 0, sizeof(pointer));
    pointer.over_picture = true;
    pointer.x = 0.25f;
    pointer.y = -0.5f;
    pointer.left = true;
    xgrid2_pad_lightgun_from_words(&pad, gun_words, &pointer, &gun_state,
                                   2000);
    CHECK(pad.buttons == (NC_PAD_DPAD_UP | NC_PAD_DPAD_DOWN |
                          NC_PAD_DPAD_LEFT | NC_PAD_DPAD_RIGHT |
                          NC_PAD_START | NC_PAD_BACK | NC_PAD_GUN_ONSCREEN));
    CHECK(pad.analog[0] == 0xff && pad.analog[1] == 0xff &&
          pad.analog[2] == 0xff && pad.analog[3] == 0xff);
    CHECK(pad.analog[4] == 0xff && pad.analog[5] == 0xff);
    CHECK(pad.analog[6] == 0 && pad.analog[7] == 0);
    CHECK(pad.lx == 8192 && pad.ly == 16384 && pad.rx == 0 && pad.ry == 0);

    /* Center is (1, 0); off-screen clears the bit and gives (0, 0). */
    pointer.left = false;
    pointer.x = 0.0f;
    pointer.y = 0.0f;
    xgrid2_pad_lightgun_from_words(&pad, gun_words, &pointer, &gun_state,
                                   2016);
    CHECK(pad.buttons == (NC_PAD_DPAD_UP | NC_PAD_DPAD_DOWN |
                          NC_PAD_DPAD_LEFT | NC_PAD_DPAD_RIGHT |
                          NC_PAD_START | NC_PAD_BACK | NC_PAD_GUN_ONSCREEN));
    CHECK(pad.lx == 1 && pad.ly == 0);

    /* Right stick movement aims off-picture; triggers/reloads come from the
     * shell pad words too. */
    const uint32_t move_words[XGRID2_PAD_WORDS] = {
        0, 0, 0, 16384, 0, 0, 9000,
    };
    memset(&gun_state, 0, sizeof(gun_state));
    memset(&pointer, 0, sizeof(pointer));
    xgrid2_pad_lightgun_from_words(&pad, move_words, &pointer, &gun_state,
                                   3000);
    CHECK((pad.buttons & NC_PAD_GUN_ONSCREEN) != 0);
    xgrid2_pad_lightgun_from_words(&pad, move_words, &pointer, &gun_state,
                                   3030);
    CHECK(pad.lx > 1);
    CHECK(pad.analog[0] == 0xff); /* right trigger fires */

    const uint32_t reload_words[XGRID2_PAD_WORDS] = {
        0, 0, 0, 0, 0, 20000, 0,
    };
    memset(&gun_state, 0, sizeof(gun_state));
    pointer.over_picture = true;
    pointer.x = 0.2f;
    pointer.y = 0.2f;
    xgrid2_pad_lightgun_from_words(&pad, reload_words, &pointer, &gun_state,
                                   4000);
    CHECK((pad.buttons & NC_PAD_GUN_ONSCREEN) == 0 && pad.analog[0] == 0 &&
          pad.lx == 0 && pad.ly == 0);
    xgrid2_pad_lightgun_from_words(&pad, reload_words, &pointer, &gun_state,
                                   4016);
    CHECK((pad.buttons & NC_PAD_GUN_ONSCREEN) == 0 && pad.analog[0] == 0 &&
          pad.lx == 0 && pad.ly == 0);
    xgrid2_pad_lightgun_from_words(&pad, reload_words, &pointer, &gun_state,
                                   4046);
    CHECK((pad.buttons & NC_PAD_GUN_ONSCREEN) == 0 && pad.analog[0] == 0xff);
}

static void test_standalone_mapping(void)
{
    uint32_t words[XGRID2_PAD_WORDS];
    Xgrid2GamepadSample sample;
    memset(&sample, 0, sizeof(sample));
    xgrid2_standalone_pad_words(&sample, words);
    for (unsigned i = 0; i < XGRID2_PAD_WORDS; i++) {
        CHECK(words[i] == 0);
    }
    xgrid2_standalone_pad_words(NULL, words);
    CHECK(words[0] == 0 && words[6] == 0);

    sample.a = true;
    sample.y = true;
    sample.dpad_left = true;
    sample.dpad_down = true;
    sample.back = true;
    sample.start = true;
    sample.white = true;
    sample.black = true;
    sample.left_stick = true;
    sample.right_stick = true;
    sample.lx = -12345;
    sample.ly = 23456;
    sample.rx = -32768;
    sample.ry = 32767;
    sample.lt = 0;
    sample.rt = 32767;
    xgrid2_standalone_pad_words(&sample, words);

    const uint32_t expected_buttons = (1u << 0) | (1u << 3) | (1u << 4) |
                                      (1u << 7) | (1u << 8) | (1u << 9) |
                                      (1u << 10) | (1u << 11) | (1u << 12) |
                                      (1u << 13);
    CHECK(words[0] == expected_buttons);
    CHECK((int32_t)words[1] == -12345);
    CHECK((int32_t)words[2] == 23456);
    CHECK((int32_t)words[3] == -32768);
    CHECK((int32_t)words[4] == 32767);
    CHECK(words[5] == 0);
    CHECK(words[6] == 32767);

    NcPadState pad;
    xgrid2_pad_from_words(&pad, words);
    CHECK(pad.buttons == (NC_PAD_DPAD_LEFT | NC_PAD_DPAD_DOWN |
                          NC_PAD_START | NC_PAD_BACK | NC_PAD_LTHUMB |
                          NC_PAD_RTHUMB));
    CHECK(pad.analog[0] == 0xff && pad.analog[3] == 0xff);
    CHECK(pad.analog[4] == 0xff && pad.analog[5] == 0xff);
    CHECK(pad.analog[6] == 0 && pad.analog[7] == 0xff);
    CHECK(pad.lx == -12345 && pad.ly == 23456);
    CHECK(pad.rx == -32768 && pad.ry == 32767);

    sample.lt = -10;
    sample.rt = -1;
    xgrid2_standalone_pad_words(&sample, words);
    CHECK(words[5] == 0 && words[6] == 0);

    uint32_t target[XGRID2_PAD_WORDS] = {
        1u << 0, 1000, (uint32_t)(int32_t)-8000, 0, 0, 5000, 0,
    };
    const uint32_t source[XGRID2_PAD_WORDS] = {
        1u << 1, (uint32_t)(int32_t)-3000, 12000,
        (uint32_t)(int32_t)-1, (uint32_t)(int32_t)-32768, 4000, 32767,
    };
    xgrid2_standalone_pad_merge(target, source);
    CHECK(target[0] == ((1u << 0) | (1u << 1)));
    CHECK((int32_t)target[1] == -3000);
    CHECK((int32_t)target[2] == 12000);
    CHECK((int32_t)target[3] == -1);
    CHECK((int32_t)target[4] == -32768);
    CHECK(target[5] == 5000);
    CHECK(target[6] == 32767);
    xgrid2_standalone_pad_merge(NULL, source);
    xgrid2_standalone_pad_merge(target, NULL);
}

static void test_frame_hash(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char dir[512];
    snprintf(dir, sizeof(dir), "%s/xgrid2-frame-test-%u", tmp, TEST_PID());
    if (TEST_MKDIR(dir) != 0) {
        return;
    }
    char path[640];
    snprintf(path, sizeof(path), "%s/top.bmp", dir);

    uint8_t top[54 + 16];
    memset(top, 0, sizeof(top));
    top[0] = 'B';
    top[1] = 'M';
    test_put_u32(top + 2, (uint32_t)sizeof(top));
    test_put_u32(top + 10, 54);
    test_put_u32(top + 14, 40);
    test_put_u32(top + 18, 2);
    test_put_u32(top + 22, (uint32_t)-2);
    top[26] = 1;
    top[28] = 32;
    static const uint8_t pixels[4][4] = {
        { 1, 2, 3, 0 }, { 4, 5, 6, 0 }, { 7, 8, 9, 0 }, { 10, 11, 12, 0 },
    };
    memcpy(top + 54, pixels, 16);
    test_write_file(path, top, sizeof(top));

    uint32_t hash = 0;
    uint32_t width = 0;
    uint32_t height = 0;
    char error[160] = "";
    CHECK(xgrid2_frame_hash_bmp_file(path, &hash, &width, &height, error,
                                     sizeof(error)));
    CHECK(width == 2 && height == 2);
    uint32_t expected = 2166136261u;
    for (size_t i = 0; i < 4; i++) {
        expected = (expected ^ pixels[i][2]) * 16777619u;
        expected = (expected ^ pixels[i][1]) * 16777619u;
        expected = (expected ^ pixels[i][0]) * 16777619u;
    }
    CHECK(hash == expected);
    CHECK(xgrid2_frame_hash_bmp_file(path, &hash, &width, &height, error,
                                     sizeof(error)));

    /* Bottom-up rows in the file must hash identically to top-down. */
    snprintf(path, sizeof(path), "%s/bottom.bmp", dir);
    uint8_t bottom[54 + 16];
    memcpy(bottom, top, sizeof(bottom));
    test_put_u32(bottom + 22, 2);
    memcpy(bottom + 54, pixels[2], 8);
    memcpy(bottom + 62, pixels[0], 8);
    test_write_file(path, bottom, sizeof(bottom));
    uint32_t bottom_hash = 0;
    CHECK(xgrid2_frame_hash_bmp_file(path, &bottom_hash, &width, &height,
                                     error, sizeof(error)));
    CHECK(bottom_hash == expected && width == 2 && height == 2);

    uint8_t bad[54];
    memset(bad, 0, sizeof(bad));
    bad[0] = 'B';
    bad[1] = 'M';
    snprintf(path, sizeof(path), "%s/bad.bmp", dir);
    test_write_file(path, bad, sizeof(bad));
    error[0] = '\0';
    CHECK(!xgrid2_frame_hash_bmp_file(path, &hash, &width, &height, error,
                                      sizeof(error)));
    CHECK(error[0] != '\0' && width == 0 && height == 0);
    CHECK(!xgrid2_frame_hash_bmp_file(NULL, &hash, &width, &height, error,
                                      sizeof(error)));

    remove(path);
    snprintf(path, sizeof(path), "%s/top.bmp", dir);
    remove(path);
    snprintf(path, sizeof(path), "%s/bottom.bmp", dir);
    remove(path);
    TEST_RMDIR(dir);
}

static void test_console_profile(void)
{
    NcConsoleProfile p;
    nc_console_profile_init(&p);
    CHECK(p.region == NC_CONSOLE_REGION_AUTO);
    CHECK(p.video_standard == NC_CONSOLE_VIDEO_AUTO);
    CHECK(p.video_flags_mask == 0);
    CHECK(p.pal60 == -1);
    CHECK(p.dvd_region == -1);
    CHECK(p.audio_mode == -1);
    CHECK(!p.audio_profile_set);
    CHECK(!nc_console_profile_option(&p, "scale=2"));

    CHECK(nc_console_profile_option(&p, "region=europe"));
    CHECK(nc_console_profile_option(&p, "videostd=pal_i"));
    CHECK(nc_console_profile_option(&p, "videoaspect=widescreen"));
    CHECK(nc_console_profile_option(&p, "p480=1"));
    CHECK(nc_console_profile_option(&p, "p720=0"));
    CHECK(nc_console_profile_option(&p, "i1080=1"));
    CHECK(nc_console_profile_option(&p, "pal60=auto"));
    CHECK(nc_console_profile_option(&p, "dvdregion=region_2"));
    CHECK(nc_console_profile_option(&p, "consoleaudio=surround"));
    CHECK(nc_console_profile_option(&p, "ac3=on"));
    CHECK(nc_console_profile_option(&p, "dts=off"));
    CHECK(p.region == NC_CONSOLE_REGION_EU);
    CHECK(p.video_standard == NC_CONSOLE_VIDEO_PAL_I);
    CHECK(p.video_flags ==
          (NC_CONSOLE_FLAG_WIDESCREEN | NC_CONSOLE_FLAG_480P | NC_CONSOLE_FLAG_1080I));
    CHECK(p.video_flags_mask == NC_CONSOLE_FLAG_VIDEO_MASK);
    CHECK(p.pal60 == 2);
    CHECK(p.dvd_region == 2);
    CHECK(p.audio_mode == (int)NC_CONSOLE_AUDIO_SURROUND);
    CHECK(p.ac3 == 1 && p.dts == 0);
    CHECK(p.audio_profile_set);

    /* Only the requested video flags change; the stored others stay. */
    NcConsoleProfile flags;
    nc_console_profile_init(&flags);
    CHECK(nc_console_profile_option(&flags, "videoaspect=normal"));
    CHECK(nc_console_profile_option(&flags, "p720=1"));
    CHECK(nc_console_profile_option(&flags, "p480=0"));
    CHECK(nc_console_profile_video_flags(
              &flags, NC_CONSOLE_FLAG_WIDESCREEN | NC_CONSOLE_FLAG_480P |
                          NC_CONSOLE_FLAG_1080I) ==
          (NC_CONSOLE_FLAG_1080I | NC_CONSOLE_FLAG_720P));
    CHECK(nc_console_profile_option(&flags, "p720=2"));
    CHECK(flags.video_flags == NC_CONSOLE_FLAG_720P);
    CHECK(nc_console_profile_option(&flags, "videoaspect=auto"));
    CHECK((flags.video_flags_mask & NC_CONSOLE_FLAG_ASPECT_MASK) == 0);

    /* Invalid values are ignored but still own their key. */
    CHECK(nc_console_profile_option(&flags, "region=mars"));
    CHECK(flags.region == NC_CONSOLE_REGION_AUTO);
    CHECK(nc_console_profile_option(&flags, "dvdregion=9"));

    /* DVD regions: legacy recomputes, auto keeps, explicit overrides. */
    NcConsoleProfile dvd;
    nc_console_profile_init(&dvd);
    CHECK(nc_console_profile_dvd_region(&dvd, 5, true, false) == 2);
    CHECK(nc_console_profile_dvd_region(&dvd, 5, false, false) == 1);
    CHECK(nc_console_profile_option(&dvd, "dvdregion=auto"));
    CHECK(nc_console_profile_dvd_region(&dvd, 5, true, false) == 5);
    CHECK(nc_console_profile_dvd_region(&dvd, 5, true, true) == 2);
    CHECK(nc_console_profile_option(&dvd, "dvdregion=free"));
    CHECK(nc_console_profile_dvd_region(&dvd, 5, true, false) == 0);

    /* Audio flags: legacy audio= behavior, keep, and explicit bits. */
    NcConsoleProfile audio;
    nc_console_profile_init(&audio);
    CHECK(nc_console_profile_audio_flags(&audio, 0x20001u, false) == 0);
    CHECK(nc_console_profile_audio_flags(&audio, 0x20001u, true) == 0x10002u);
    CHECK(nc_console_profile_option(&audio, "consoleaudio=auto"));
    CHECK(audio.audio_profile_set);
    CHECK(nc_console_profile_audio_flags(&audio, 0x20001u, true) == 0x20001u);
    CHECK(nc_console_profile_option(&audio, "consoleaudio=mono"));
    CHECK(nc_console_profile_option(&audio, "ac3=0"));
    CHECK(nc_console_profile_option(&audio, "dts=1"));
    CHECK(nc_console_profile_audio_flags(&audio, 0x10002u, true) ==
          (NC_CONSOLE_AUDIO_MONO | NC_CONSOLE_AUDIO_DTS));
    CHECK(nc_console_profile_option(&audio, "ac3=auto"));
    CHECK(nc_console_profile_option(&audio, "dts=auto"));
    CHECK(nc_console_profile_audio_flags(&audio, 0x10002u, true) ==
          (NC_CONSOLE_AUDIO_MONO | NC_CONSOLE_AUDIO_AC3));
}

static void test_presentation_filter(void)
{
    Xgrid2PresentFilter f;
    CHECK(!xgrid2_filter_map(0, NULL));
    CHECK(!xgrid2_filter_map(-1, &f));
    CHECK(!xgrid2_filter_map(13, &f));
    CHECK(!xgrid2_filter_map(99, &f));

    CHECK(xgrid2_filter_map(0, &f));
    CHECK(f.base_upscale == 2 && f.crt_kind == 0 && f.crt_mask == 0);
    CHECK(xgrid2_filter_map(1, &f));
    CHECK(f.base_upscale == 0 && f.crt_kind == 0);
    CHECK(xgrid2_filter_map(12, &f));
    CHECK(f.base_upscale == 1 && f.crt_kind == 0);
    CHECK(xgrid2_filter_map(4, &f));
    CHECK(f.base_upscale == 4 && f.crt_kind == 0 && f.crt_mask == 0);
    CHECK(xgrid2_filter_map(6, &f));
    CHECK(f.base_upscale == 5 && f.crt_kind == 0 && f.crt_mask == 0);
    CHECK(xgrid2_filter_map(7, &f));
    CHECK(f.base_upscale == 6 && f.crt_kind == 0 && f.crt_mask == 0);
    CHECK(xgrid2_filter_map(8, &f));
    CHECK(f.base_upscale == 7 && f.crt_kind == 0 && f.crt_mask == 0);
    CHECK(xgrid2_filter_map(11, &f));
    CHECK(f.base_upscale == 8 && f.crt_kind == 0 && f.crt_mask == 0);

    CHECK(xgrid2_filter_map(2, &f));
    CHECK(f.base_upscale == 0 && f.crt_kind == 1 && f.crt_mask == 0);
    CHECK(f.crt_look[0] > 0.299f && f.crt_look[0] < 0.301f);
    CHECK(f.crt_look[1] == 0.0f && f.crt_look[2] == 0.0f &&
          f.crt_look[3] == 0.0f);

    CHECK(xgrid2_filter_map(3, &f));
    CHECK(f.base_upscale == 0 && f.crt_kind == 2 && f.crt_mask == 0);
    CHECK(f.crt_look[1] > 0.17f && f.crt_look[2] == 0.0f &&
          f.crt_look[3] == 0.0f);

    Xgrid2PresentFilter curved;
    CHECK(xgrid2_filter_map(5, &curved));
    CHECK(curved.crt_kind == 2 && curved.crt_mask == 0);
    CHECK(curved.crt_look[2] > 0.03f && curved.crt_look[3] == 1.0f);
    CHECK(curved.crt_look[0] == f.crt_look[0]);

    CHECK(xgrid2_filter_map(9, &f));
    CHECK(f.crt_kind == 3 && f.crt_mask == 1);
    CHECK(f.crt_look[0] > 0.64f && f.crt_look[1] > 0.21f);
    Xgrid2PresentFilter slot = f;
    CHECK(xgrid2_filter_map(10, &f));
    CHECK(f.crt_kind == 3 && f.crt_mask == 2);
    CHECK(f.crt_look[0] == slot.crt_look[0] &&
          f.crt_look[1] == slot.crt_look[1]);
    CHECK(slot.crt_mask != f.crt_mask);
}

static bool test_has_bytes(const uint8_t *data, size_t length,
                           const char *needle)
{
    const size_t n = strlen(needle);
    if (n == 0 || length < n) {
        return false;
    }
    for (size_t i = 0; i + n <= length; i++) {
        if (memcmp(data + i, needle, n) == 0) {
            return true;
        }
    }
    return false;
}

static void test_record_parse(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("RECORD STOP", &req) == 0);
    CHECK(req.id == XGRID_CMD_RECORD_STOP && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("RECORD STATUS", &req) == 0);
    CHECK(req.id == XGRID_CMD_RECORD_STATUS && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("RECORD ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_RECORD_ERROR &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("RECORD EXTENSION", &req) == 0);
    CHECK(req.id == XGRID_CMD_RECORD_EXTENSION &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("RECORD ENCODER", &req) == 0);
    CHECK(req.id == XGRID_CMD_RECORD_ENCODER &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    const char *path = "C:/data/recordings/video.avi";
    char *encoded = xgrid2_base64_encode(path, strlen(path));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[512];
        snprintf(line, sizeof(line), "RECORD START %s 30 80 hardware", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_RECORD_START && req.argc == 3 &&
              req.args[0] == 30 && req.args[1] == 80 && req.args[2] == 1 &&
              req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.text != NULL && strcmp(req.text, path) == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "RECORD START %s 60 90", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_RECORD_START && req.argc == 3 &&
              req.args[0] == 60 && req.args[1] == 90 && req.args[2] == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "RECORD START %s 0 80 auto", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "RECORD START %s 121 80 auto", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "RECORD START %s 30 0 auto", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "RECORD START %s 30 101 auto", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "RECORD START %s 30 80 bogus", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        snprintf(line, sizeof(line), "RECORD START not-base64 30 80 auto");
        CHECK(xgrid2_control_parse_line(line, &req) != 0);
        CHECK(xgrid2_control_parse_line("RECORD UNKNOWN", &req) != 0);
        free(encoded);
    }
}

typedef struct TestRecordOps {
    int requests;
    int polls;
    int releases;
    int audio_starts;
    int audio_stops;
    int width;
    int height;
    int fail_poll;
} TestRecordOps;

static bool test_record_request(const char *path, int quality, void *opaque)
{
    TestRecordOps *ops = opaque;
    ops->requests++;
    CHECK(quality == 75);
    uint8_t jpeg[64];
    size_t at = 0;
    jpeg[at++] = 0xff;
    jpeg[at++] = 0xd8;
    jpeg[at++] = 0xff;
    jpeg[at++] = 0xc0;
    jpeg[at++] = 0x00;
    jpeg[at++] = 0x11;
    jpeg[at++] = 0x08;
    jpeg[at++] = (uint8_t)(ops->height >> 8);
    jpeg[at++] = (uint8_t)ops->height;
    jpeg[at++] = (uint8_t)(ops->width >> 8);
    jpeg[at++] = (uint8_t)ops->width;
    jpeg[at++] = 0x03;
    jpeg[at++] = 1;
    jpeg[at++] = 0x22;
    jpeg[at++] = 0;
    jpeg[at++] = 2;
    jpeg[at++] = 0x11;
    jpeg[at++] = 1;
    jpeg[at++] = 3;
    jpeg[at++] = 0x11;
    jpeg[at++] = 1;
    jpeg[at++] = 0xff;
    jpeg[at++] = 0xd9;
    test_write_file(path, jpeg, at);
    return true;
}

static int test_record_poll(const char *path, char *why, size_t why_size,
                            void *opaque)
{
    TestRecordOps *ops = opaque;
    ops->polls++;
    (void)path;
    if (ops->fail_poll) {
        snprintf(why, why_size, "test capture failure");
        return -1;
    }
    return 1;
}

static void test_record_release(void *opaque)
{
    TestRecordOps *ops = opaque;
    ops->releases++;
}

static void test_record_audio_start(const char *path, void *opaque)
{
    TestRecordOps *ops = opaque;
    ops->audio_starts++;
    int16_t pcm[2400 * 2];
    for (int i = 0; i < 2400; i++) {
        pcm[i * 2] = (int16_t)(i * 3);
        pcm[i * 2 + 1] = (int16_t)(-i * 2);
    }
    test_write_file(path, pcm, sizeof(pcm));
}

static void test_record_audio_stop(void *opaque)
{
    TestRecordOps *ops = opaque;
    ops->audio_stops++;
}

static void test_record_module(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char dir[512];
    snprintf(dir, sizeof(dir), "%s/xgrid2-record-test-%u", tmp, TEST_PID());
    if (TEST_MKDIR(dir) != 0) {
        return;
    }
    char path[640];
    char fail_path[640];
    char audio_path[700];
    snprintf(path, sizeof(path), "%s/recording.avi", dir);
    snprintf(fail_path, sizeof(fail_path), "%s/failed.avi", dir);
    snprintf(audio_path, sizeof(audio_path), "%s.audio.tmp", path);

    TestRecordOps state = { .width = 64, .height = 32 };
    const Xgrid2RecordCaptureOps ops = {
        .request = test_record_request,
        .poll = test_record_poll,
        .release = test_record_release,
        .audio_start = test_record_audio_start,
        .audio_stop = test_record_audio_stop,
    };
    xgrid2_record_shutdown();
    xgrid2_record_configure(&ops, &state);
    CHECK(strcmp(xgrid2_record_extension(), "avi") == 0);
    CHECK(strcmp(xgrid2_record_encoder(), "mjpeg") == 0);
    CHECK(!xgrid2_record_start(path, 0, 75, 0));
    CHECK(!xgrid2_record_start(path, 10, 0, 0));
    CHECK(!xgrid2_record_start(path, 10, 101, 0));
    CHECK(!xgrid2_record_start(path, 10, 75, 9));
    CHECK(!xgrid2_record_start("", 10, 75, 0));
    char long_record_path[1100];
    memset(long_record_path, 'a', sizeof(long_record_path) - 1);
    long_record_path[sizeof(long_record_path) - 1] = '\0';
    CHECK(!xgrid2_record_start(long_record_path, 10, 75, 0));

    const uint8_t stale_audio[8] = { 1, 1, 1, 1, 1, 1, 1, 1 };
    test_write_file(audio_path, stale_audio, sizeof(stale_audio));
    CHECK(xgrid2_record_start(path, 10, 75, 1));
    FILE *stale = fopen(audio_path, "rb");
    CHECK(stale == NULL);
    if (stale != NULL) {
        fclose(stale);
    }
    CHECK(xgrid2_record_active());
    char error[256] = "used";
    xgrid2_record_error_copy(error, sizeof(error));
    CHECK(error[0] == '\0');
    CHECK(!xgrid2_record_start(path, 10, 75, 0));

    const uint64_t start = 1000000000ull;
    xgrid2_record_tick(start);
    CHECK(state.requests == 1 && state.releases == 0);
    xgrid2_record_tick(start + 1000000ull);
    CHECK(state.polls == 1 && state.releases == 1 && state.audio_starts == 1);

    xgrid2_record_tick(start + 100000000ull);
    CHECK(state.requests == 2);
    xgrid2_record_tick(start + 101000000ull);
    CHECK(state.releases == 2);

    xgrid2_record_tick(start + 200000000ull);
    CHECK(state.requests == 3);
    xgrid2_record_tick(start + 201000000ull);
    CHECK(state.releases == 3);

    xgrid2_record_stop();
    CHECK(!xgrid2_record_active());
    xgrid2_record_tick(start + 250000000ull);
    CHECK(state.audio_stops == 1 && state.releases == 3);

    uint8_t *data = NULL;
    size_t length = 0;
    CHECK(test_read_all(path, &data, &length));
    if (data != NULL) {
        CHECK(length > 200);
        CHECK(memcmp(data, "RIFF", 4) == 0);
        CHECK(memcmp(data + 8, "AVI ", 4) == 0);
        size_t idx_at = 0;
        for (size_t i = 0; i + 4 <= length; i++) {
            if (memcmp(data + i, "idx1", 4) == 0) {
                idx_at = i;
                break;
            }
        }
        CHECK(idx_at > 0);
        int video_chunks = 0;
        int audio_chunks = 0;
        for (size_t i = 0; idx_at > 0 && i + 4 <= idx_at; i++) {
            if (memcmp(data + i, "00dc", 4) == 0) {
                video_chunks++;
            }
            if (memcmp(data + i, "01wb", 4) == 0) {
                audio_chunks++;
            }
        }
        CHECK(video_chunks == 3);
        CHECK(audio_chunks >= 1);
        CHECK(test_has_bytes(data, length, "MJPG"));
        uint32_t scale = 0;
        uint32_t rate = 0;
        for (size_t i = 0; i + 36 <= length; i++) {
            if (memcmp(data + i, "strh", 4) == 0 &&
                memcmp(data + i + 8, "vids", 4) == 0) {
                const uint8_t *field = data + i + 28;
                scale = (uint32_t)field[0] |
                        ((uint32_t)field[1] << 8) |
                        ((uint32_t)field[2] << 16) |
                        ((uint32_t)field[3] << 24);
                field = data + i + 32;
                rate = (uint32_t)field[0] |
                       ((uint32_t)field[1] << 8) |
                       ((uint32_t)field[2] << 16) |
                       ((uint32_t)field[3] << 24);
                break;
            }
        }
        CHECK(scale == 1000);
        CHECK(rate >= 12047 && rate <= 12049);
        free(data);
    }

    state.fail_poll = 1;
    CHECK(xgrid2_record_start(fail_path, 10, 75, 0));
    xgrid2_record_tick(start + 1000000000ull);
    xgrid2_record_tick(start + 1001000000ull);
    xgrid2_record_tick(start + 1002000000ull);
    CHECK(!xgrid2_record_active());
    CHECK(state.releases == 4);
    xgrid2_record_error_copy(error, sizeof(error));
    CHECK(strstr(error, "test capture failure") != NULL);
    CHECK(!xgrid2_record_start(fail_path, 10, 75, 0) ||
          xgrid2_record_active());
    xgrid2_record_stop();
    xgrid2_record_tick(start + 1100000000ull);

    xgrid2_record_shutdown();
    remove(path);
    remove(fail_path);
    remove(audio_path);
    snprintf(audio_path, sizeof(audio_path), "%s.audio.tmp", fail_path);
    remove(audio_path);
    test_remove_tree(dir);
}

static void test_cpu_pace(void)
{
    nc_cpu_pace_set_mhz(0);
    CHECK(nc_cpu_pace_mhz() == 0);
    nc_cpu_pace_set_mhz(733);
    CHECK(nc_cpu_pace_mhz() == 733);
    nc_cpu_pace_set_mhz(1400);
    CHECK(nc_cpu_pace_mhz() == 1400);
    nc_cpu_pace_set_mhz(1234);
    CHECK(nc_cpu_pace_mhz() == 0);

    CHECK(nc_cpu_pace_ps_per_insn(0) == 0);
    CHECK(nc_cpu_pace_ps_per_insn(733) == 1977);
    CHECK(nc_cpu_pace_ps_per_insn(1400) == 1035);

    NcCpuPace pace;
    nc_cpu_pace_reset(&pace, 733);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 1000000ull) == 0);
    uint64_t due = nc_cpu_pace_refill(&pace, 4096, 1000000ull);
    CHECK(due == 1008097ull);
    CHECK(pace.frac_ps == 792);
    due = nc_cpu_pace_refill(&pace, 4096, 1008097ull);
    CHECK(due == 1016195ull);
    CHECK(pace.frac_ps == 584);

    nc_cpu_pace_reset(&pace, 1400);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 0ull) == 0);
    due = nc_cpu_pace_refill(&pace, 4096, 0ull);
    CHECK(due == 4239ull);
    CHECK(pace.frac_ps == 360);

    nc_cpu_pace_reset(&pace, 733);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 0ull) == 0);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 10000000ull) == 0);
    CHECK(pace.due_ns == 10000000ull);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 10000000ull) == 10008098ull);

    nc_cpu_pace_reset(&pace, 0);
    CHECK(nc_cpu_pace_refill(&pace, 4096, 10000000ull) == 0);

    /* Leave the process-wide setting disabled for any later test. */
    nc_cpu_pace_set_mhz(0);
    CHECK(nc_cpu_pace_mhz() == 0);
}

typedef struct TestHttpState {
    atomic_int calls;
} TestHttpState;

static char *test_http_ok_base64(const char *text)
{
    char *encoded = xgrid2_base64_encode(text, strlen(text));
    if (encoded == NULL) {
        return NULL;
    }
    const size_t size = strlen(encoded) + 5u;
    char *line = malloc(size);
    if (line != NULL) {
        snprintf(line, size, "OK %s\n", encoded);
    }
    free(encoded);
    return line;
}

static char *test_http_execute_line(const char *line, void *opaque)
{
    TestHttpState *state = opaque;
    atomic_fetch_add_explicit(&state->calls, 1, memory_order_relaxed);
    if (strcmp(line, "PING") == 0) {
        return strdup("OK 1\n");
    }
    if (strcmp(line, "STATS") == 0) {
        static const unsigned char binary[] = { 0xD0u, 0x00u, 0x01u };
        char *encoded = xgrid2_base64_encode(binary, sizeof(binary));
        if (encoded == NULL) {
            return NULL;
        }
        const size_t size = strlen(encoded) + 5u;
        char *response = malloc(size);
        if (response != NULL) {
            snprintf(response, size, "OK %s\n", encoded);
        }
        free(encoded);
        return response;
    }
    if (strcmp(line, "CONFIG") == 0) {
        return strdup("ERR -2\n");
    }
    if (strcmp(line, "EVENTS 0") == 0) {
        return test_http_ok_base64("[{\"sequence\":3}]");
    }
    if (strcmp(line, "EVENTS 12") == 0) {
        return test_http_ok_base64("[]");
    }
    if (strcmp(line, "ECHO") == 0) {
        return test_http_ok_base64("hello world\n");
    }
    return strdup("ERR -2\n");
}

static void test_http_protocol(void)
{
    char *json = xgrid2_http_response_envelope("OK\n");
    CHECK(json != NULL && strcmp(json, "{\"ok\":true}") == 0);
    free(json);
    json = xgrid2_http_response_envelope("OK");
    CHECK(json != NULL && strcmp(json, "{\"ok\":true}") == 0);
    free(json);
    json = xgrid2_http_response_envelope("OK 4\n");
    CHECK(json != NULL && strcmp(json, "{\"ok\":true,\"value\":4}") == 0);
    free(json);
    json = xgrid2_http_response_envelope("ERR -2\n");
    CHECK(json != NULL && strcmp(json, "{\"ok\":false,\"status\":-2}") == 0);
    free(json);
    json = xgrid2_http_response_envelope("WHAT\n");
    CHECK(json != NULL &&
          strcmp(json, "{\"ok\":false,\"error\":\"unexpected response\"}") == 0);
    free(json);
    json = xgrid2_http_response_envelope(NULL);
    CHECK(json != NULL &&
          strcmp(json, "{\"ok\":false,\"error\":\"no response\"}") == 0);
    free(json);

    char *encoded = xgrid2_base64_encode("sdl", 3);
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[128];
        snprintf(line, sizeof(line), "OK %s\n", encoded);
        json = xgrid2_http_response_envelope(line);
        CHECK(json != NULL && strcmp(json, "{\"ok\":true,\"text\":\"sdl\"}") == 0);
        free(json);
        free(encoded);
    }

    const char *event_json = "[{\"sequence\":3}]";
    encoded = xgrid2_base64_encode(event_json, strlen(event_json));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "OK %s\n", encoded);
        json = xgrid2_http_response_envelope(line);
        CHECK(json != NULL &&
              strcmp(json, "{\"ok\":true,\"json\":[{\"sequence\":3}]}") == 0);
        free(json);
        size_t length = 0;
        char *raw = xgrid2_http_response_json(line, &length);
        CHECK(raw != NULL && length == strlen(event_json) &&
              strcmp(raw, event_json) == 0);
        free(raw);
        free(encoded);
    }

    encoded = xgrid2_base64_encode("hello", 5);
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[128];
        snprintf(line, sizeof(line), "OK %s\n", encoded);
        size_t length = 99;
        char *raw = xgrid2_http_response_json(line, &length);
        CHECK(raw == NULL && length == 0);
        free(encoded);
    }

    const unsigned char binary[] = { 0xD0, 0x00, 0x01 };
    encoded = xgrid2_base64_encode(binary, sizeof(binary));
    CHECK(encoded != NULL && strcmp(encoded, "0AAB") == 0);
    if (encoded != NULL) {
        char line[128];
        snprintf(line, sizeof(line), "OK %s\n", encoded);
        json = xgrid2_http_response_envelope(line);
        CHECK(json != NULL &&
              strcmp(json, "{\"ok\":true,\"data\":\"0AAB\"}") == 0);
        free(json);
        free(encoded);
    }

    const char *escaped_text = "a\"b\nc";
    encoded = xgrid2_base64_encode(escaped_text, strlen(escaped_text));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[128];
        snprintf(line, sizeof(line), "OK %s\n", encoded);
        json = xgrid2_http_response_envelope(line);
        CHECK(json != NULL &&
              strcmp(json, "{\"ok\":true,\"text\":\"a\\\"b\\nc\"}") == 0);
        free(json);
        free(encoded);
    }

    size_t raw_length = 99;
    CHECK(xgrid2_http_response_json("ERR -2\n", &raw_length) == NULL);
    CHECK(raw_length == 0);
}

static uint64_t test_http_now_us(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000ull + (uint64_t)ts.tv_nsec / 1000ull;
}

static bool test_socket_send_all(TestSocket s, const char *data, size_t length)
{
    size_t sent = 0;
    while (sent < length) {
        int result = (int)send(s, data + sent, (int)(length - sent), 0);
        if (result <= 0) {
            return false;
        }
        sent += (size_t)result;
    }
    return true;
}

static char *test_http_request(int port, const char *request, int *status_out)
{
    if (status_out != NULL) {
        *status_out = 0;
    }
    TestSocket s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == TEST_INVALID_SOCKET) {
        return NULL;
    }
    struct sockaddr_in address;
    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_port = htons((unsigned short)port);
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (connect(s, (struct sockaddr *)&address, sizeof(address)) != 0 ||
        !test_socket_send_all(s, request, strlen(request))) {
        test_socket_close(s);
        return NULL;
    }
    size_t capacity = 4096;
    size_t used = 0;
    char *response = malloc(capacity);
    if (response == NULL) {
        test_socket_close(s);
        return NULL;
    }
    response[0] = '\0';
    bool complete = false;
    const uint64_t deadline = test_http_now_us() + 5000000ull;
    while (test_http_now_us() < deadline) {
        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(s, &read_fds);
        struct timeval timeout = {0, 200000};
#ifdef _WIN32
        int ready = select(0, &read_fds, NULL, NULL, &timeout);
#else
        int ready = select((int)s + 1, &read_fds, NULL, NULL, &timeout);
#endif
        if (ready < 0) {
            if (test_socket_error() == TEST_EINTR) {
                continue;
            }
            break;
        }
        if (ready == 0) {
            continue;
        }
        if (used + 1u >= capacity) {
            size_t next = capacity * 2u;
            char *grown = realloc(response, next);
            if (grown == NULL) {
                break;
            }
            response = grown;
            capacity = next;
        }
        int received =
            (int)recv(s, response + used, (int)(capacity - used - 1u), 0);
        if (received < 0) {
            if (test_socket_error() == TEST_EINTR) {
                continue;
            }
            break;
        }
        if (received == 0) {
            complete = true;
            break;
        }
        used += (size_t)received;
        response[used] = '\0';
    }
    test_socket_close(s);
    if (!complete) {
        free(response);
        return NULL;
    }
    int status = 0;
    if (sscanf(response, "HTTP/1.1 %d", &status) == 1 &&
        status_out != NULL) {
        *status_out = status;
    }
    return response;
}

static const char *test_http_body(const char *response)
{
    const char *separator = strstr(response, "\r\n\r\n");
    return separator != NULL ? separator + 4 : "";
}

static bool test_http_header_contains(const char *response, const char *needle)
{
    const char *separator = strstr(response, "\r\n\r\n");
    if (separator == NULL) {
        return false;
    }
    const size_t header_length = (size_t)(separator - response) + 4u;
    const char *found = strstr(response, needle);
    return found != NULL && (size_t)(found - response) < header_length;
}

static void test_http_listener(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char root[1024];
    char port_file[1024];
    char http_file[1100];
    snprintf(root, sizeof(root), "%s/xgrid2-http-test-%u", tmp, TEST_PID());
    test_remove_tree(root);
    test_mkdir_p(root);
    snprintf(port_file, sizeof(port_file), "%s/control.port", root);
    snprintf(http_file, sizeof(http_file), "%s.http", port_file);
    remove(http_file);

#ifdef _WIN32
    WSADATA wsa;
    CHECK(WSAStartup(MAKEWORD(2, 2), &wsa) == 0);
#endif

    TestHttpState state;
    atomic_init(&state.calls, 0);
    CHECK(xgrid2_http_start(port_file, "test-token", test_http_execute_line,
                            &state));

    int port = 0;
    FILE *file = fopen(http_file, "rb");
    CHECK(file != NULL);
    if (file != NULL) {
        char text[32] = "";
        CHECK(fgets(text, sizeof(text), file) != NULL);
        port = atoi(text);
        fclose(file);
    }
    CHECK(port > 0 && port < 65536);

    if (port > 0) {
        int status = 0;
        char *response = test_http_request(
            port,
            "GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response), "{\"ok\":true}") == 0);
        free(response);

        response = test_http_request(
            port,
            "GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "X-XGrid-Token: test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200);
        free(response);
        CHECK(atomic_load(&state.calls) == 0);

        response = test_http_request(
            port,
            "GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer wrong\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 401 &&
              test_http_header_contains(response, "WWW-Authenticate: Bearer") &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"missing or invalid token\"}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 0);

        response = test_http_request(
            port,
            "GET /stats HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response),
                     "{\"ok\":true,\"data\":\"0AAB\"}") == 0 &&
              test_http_header_contains(response,
                                        "Content-Type: application/json"));
        free(response);
        CHECK(atomic_load(&state.calls) == 1);

        response = test_http_request(
            port,
            "GET /config HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"status\":-2}") == 0);
        free(response);

        response = test_http_request(
            port,
            "GET /events?after=0 HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response), "[{\"sequence\":3}]") == 0 &&
              test_http_header_contains(response,
                                        "Content-Type: application/json"));
        free(response);
        CHECK(atomic_load(&state.calls) == 3);

        response = test_http_request(
            port,
            "GET /events?after=12 HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response), "[]") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 4);

        response = test_http_request(
            port,
            "GET /events?after=abc HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 400 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"invalid after value\"}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 4);

        response = test_http_request(
            port,
            "POST /command HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\nContent-Length: 4\r\n\r\nPING",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response),
                     "{\"ok\":true,\"value\":1}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 5);

        response = test_http_request(
            port,
            "POST /command HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\nContent-Length: 8\r\n\r\n  ECHO  ",
            &status);
        CHECK(response != NULL && status == 200 &&
              strcmp(test_http_body(response),
                     "{\"ok\":true,\"text\":\"hello world\"}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 6);

        response = test_http_request(
            port,
            "POST /command HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\nContent-Length: 0\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 400 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"empty command body\"}") == 0);
        free(response);

        response = test_http_request(
            port,
            "POST /command HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\nContent-Length: 3\r\n\r\n   ",
            &status);
        CHECK(response != NULL && status == 400 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"empty command body\"}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 6);

        response = test_http_request(
            port,
            "GET /unknown HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 404 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"not found\"}") == 0);
        free(response);

        response = test_http_request(
            port,
            "GET /health HTTP/2.0\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 400 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"unsupported HTTP version\"}") == 0);
        free(response);

        response = test_http_request(
            port,
            "POST /command HTTP/1.1\r\nHost: 127.0.0.1\r\n"
            "Authorization: Bearer test-token\r\nContent-Length: 9000\r\n\r\n",
            &status);
        CHECK(response != NULL && status == 400 &&
              strcmp(test_http_body(response),
                     "{\"ok\":false,\"error\":\"malformed HTTP request\"}") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 6);
    }

    xgrid2_http_stop();
    file = fopen(http_file, "rb");
    CHECK(file == NULL);
    if (file != NULL) {
        fclose(file);
    }

    if (port > 0) {
        CHECK(xgrid2_http_start(port_file, "test-token", test_http_execute_line,
                                &state));
        int new_port = 0;
        file = fopen(http_file, "rb");
        CHECK(file != NULL);
        if (file != NULL) {
            char text[32] = "";
            if (fgets(text, sizeof(text), file) != NULL) {
                new_port = atoi(text);
            }
            fclose(file);
        }
        CHECK(new_port > 0 && new_port < 65536);
        if (new_port > 0) {
            int status = 0;
            char *response = test_http_request(
                new_port,
                "GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n"
                "X-XGrid-Token: test-token\r\n\r\n",
                &status);
            CHECK(response != NULL && status == 200);
            free(response);
        }
        xgrid2_http_stop();
    }

#ifdef _WIN32
    WSACleanup();
#endif
    test_remove_tree(root);
}

typedef struct TestServerState {
    atomic_int calls;
    char last[64];
} TestServerState;

static char *test_server_execute_line(const char *line,
                                      bool *close_connection, void *opaque)
{
    TestServerState *state = opaque;
    atomic_fetch_add_explicit(&state->calls, 1, memory_order_relaxed);
    snprintf(state->last, sizeof(state->last), "%s", line);
    if (strcmp(line, "PING") == 0) {
        return strdup("OK 1\n");
    }
    if (strcmp(line, "ECHO") == 0) {
        return strdup("OK c29tZXh0\n");
    }
    if (strcmp(line, "QUIT") == 0) {
        *close_connection = true;
        return strdup("OK\n");
    }
    return strdup("ERR -2\n");
}

static char *test_line_exchange(int port, const char *request)
{
    TestSocket s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == TEST_INVALID_SOCKET) {
        return NULL;
    }
    struct sockaddr_in address;
    memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_port = htons((unsigned short)port);
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (connect(s, (struct sockaddr *)&address, sizeof(address)) != 0 ||
        !test_socket_send_all(s, request, strlen(request))) {
        test_socket_close(s);
        return NULL;
    }
    size_t capacity = 1024;
    size_t used = 0;
    char *response = malloc(capacity);
    if (response == NULL) {
        test_socket_close(s);
        return NULL;
    }
    response[0] = '\0';
    bool complete = false;
    const uint64_t deadline = test_http_now_us() + 5000000ull;
    while (test_http_now_us() < deadline) {
        fd_set read_fds;
        FD_ZERO(&read_fds);
        FD_SET(s, &read_fds);
        struct timeval timeout = {0, 200000};
#ifdef _WIN32
        int ready = select(0, &read_fds, NULL, NULL, &timeout);
#else
        int ready = select((int)s + 1, &read_fds, NULL, NULL, &timeout);
#endif
        if (ready < 0) {
            if (test_socket_error() == TEST_EINTR) {
                continue;
            }
            break;
        }
        if (ready == 0) {
            continue;
        }
        if (used + 1u >= capacity) {
            size_t next = capacity * 2u;
            char *grown = realloc(response, next);
            if (grown == NULL) {
                break;
            }
            response = grown;
            capacity = next;
        }
        int received =
            (int)recv(s, response + used, (int)(capacity - used - 1u), 0);
        if (received < 0) {
            if (test_socket_error() == TEST_EINTR) {
                continue;
            }
            break;
        }
        if (received == 0) {
            complete = true;
            break;
        }
        used += (size_t)received;
        response[used] = '\0';
    }
    test_socket_close(s);
    if (!complete) {
        free(response);
        return NULL;
    }
    return response;
}

static int test_read_port_file(const char *path)
{
    int port = 0;
    FILE *file = fopen(path, "rb");
    if (file != NULL) {
        char text[32] = "";
        if (fgets(text, sizeof(text), file) != NULL) {
            port = atoi(text);
        }
        fclose(file);
    }
    return port;
}

static void test_server_listener(void)
{
    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char root[1024];
    char port_file[1024];
    snprintf(root, sizeof(root), "%s/xgrid2-server-test-%u", tmp, TEST_PID());
    test_remove_tree(root);
    test_mkdir_p(root);
    snprintf(port_file, sizeof(port_file), "%s/control.port", root);
    remove(port_file);

#ifdef _WIN32
    WSADATA wsa;
    CHECK(WSAStartup(MAKEWORD(2, 2), &wsa) == 0);
#endif

    TestServerState state;
    atomic_init(&state.calls, 0);
    state.last[0] = '\0';
    CHECK(!xgrid2_server_start(NULL, "test-token",
                               test_server_execute_line, &state));
    CHECK(!xgrid2_server_start(port_file, "",
                               test_server_execute_line, &state));
    char long_token[200];
    memset(long_token, 'x', sizeof(long_token) - 1u);
    long_token[sizeof(long_token) - 1u] = '\0';
    CHECK(!xgrid2_server_start(port_file, long_token,
                               test_server_execute_line, &state));
    CHECK(!xgrid2_server_start(port_file, "test-token", NULL, &state));

    CHECK(xgrid2_server_start(port_file, "test-token",
                              test_server_execute_line, &state));
    CHECK(xgrid2_server_start(port_file, "test-token",
                              test_server_execute_line, &state));
    int port = test_read_port_file(port_file);
    CHECK(port > 0 && port < 65536);

    if (port > 0) {
        char *response = test_line_exchange(port, "HELLO wrong\r\n");
        CHECK(response != NULL && strcmp(response, "ERR -1\n") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 0);

        response = test_line_exchange(
            port, "HELLO test-token\r\nPING\r\nECHO\nBAD\r\nQUIT\r\n");
        CHECK(response != NULL &&
              strcmp(response, "OK\nOK 1\nOK c29tZXh0\nERR -2\nOK\n") == 0);
        free(response);
        CHECK(atomic_load(&state.calls) == 4);
        CHECK(strcmp(state.last, "QUIT") == 0);
    }

    xgrid2_server_stop();
    FILE *file = fopen(port_file, "rb");
    CHECK(file == NULL);
    if (file != NULL) {
        fclose(file);
    }

    CHECK(xgrid2_server_start(port_file, "test-token",
                              test_server_execute_line, &state));
    int second_port = test_read_port_file(port_file);
    CHECK(second_port > 0 && second_port < 65536);
    if (second_port > 0) {
        char *response =
            test_line_exchange(second_port, "HELLO test-token\r\nPING\r\nQUIT\r\n");
        CHECK(response != NULL && strcmp(response, "OK\nOK 1\nOK\n") == 0);
        free(response);
    }
    xgrid2_server_stop();
    file = fopen(port_file, "rb");
    CHECK(file == NULL);
    if (file != NULL) {
        fclose(file);
    }

#ifdef _WIN32
    WSACleanup();
#endif
    test_remove_tree(root);
}

static void test_config_parse(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("CONFIG", &req) == 0);
    CHECK(req.id == XGRID_CMD_CONFIG_GET &&
          req.result == XGRID2_RESULT_STRING && req.text == NULL);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CONFIG SET present.filter=crt", &req) == 0);
    CHECK(req.id == XGRID_CMD_CONFIG_SET &&
          req.result == XGRID2_RESULT_PLAIN && req.text != NULL &&
          strcmp(req.text, "present.filter=crt") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CONFIG RESET", &req) == 0);
    CHECK(req.id == XGRID_CMD_CONFIG_RESET &&
          req.result == XGRID2_RESULT_PLAIN && req.text == NULL);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CONFIG RESET present.filter", &req) == 0);
    CHECK(req.id == XGRID_CMD_CONFIG_RESET &&
          req.result == XGRID2_RESULT_PLAIN && req.text != NULL &&
          strcmp(req.text, "present.filter") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CONFIG SET", &req) != 0);
    CHECK(xgrid2_control_parse_line("CONFIG SET a b", &req) != 0);
    CHECK(xgrid2_control_parse_line("CONFIG UNKNOWN", &req) != 0);
    CHECK(xgrid2_control_parse_line("CONFIG RESET a b", &req) != 0);
}

static void test_config_settings_compat(void)
{
    xgrid_setting_reset();

    XGridSettingKey key;
    XGridStringSettingKey string_key;
    const char *string_value = NULL;
    int value = 0;
    CHECK(xgrid_setting_parse("present.filter=crt", &key, &value));
    CHECK(key == XGRID_SETTING_PRESENT_FILTER && value == 3);
    CHECK(xgrid_setting_parse("present.brightness=12", &key, &value));
    CHECK(key == XGRID_SETTING_PRESENT_BRIGHTNESS && value == 12);
    CHECK(!xgrid_setting_parse("present.unknown=1", &key, &value));
    CHECK(!xgrid_setting_parse("present.brightness=999", &key, &value));

    CHECK(xgrid_setting_set(XGRID_SETTING_PRESENT_BRIGHTNESS, 10,
                            XGRID_SETTING_TOML));
    CHECK(xgrid_setting_set(XGRID_SETTING_PRESENT_BRIGHTNESS, 25,
                            XGRID_SETTING_COMMAND));
    XGridSettingSource source = XGRID_SETTING_DEFAULT;
    CHECK(xgrid_setting_get(XGRID_SETTING_PRESENT_BRIGHTNESS, &source) == 25);
    CHECK(source == XGRID_SETTING_COMMAND);
    char *json = xgrid_setting_to_json(NULL);
    CHECK(json != NULL && strstr(json, "\"version\":1,\"settings\":[") != NULL);
    CHECK(json != NULL &&
          strstr(json, "{\"key\":\"present.brightness\",\"value\":25,"
                       "\"source\":\"command\"}") != NULL);
    free(json);
    CHECK(xgrid_setting_clear(XGRID_SETTING_PRESENT_BRIGHTNESS,
                              XGRID_SETTING_COMMAND));
    CHECK(xgrid_setting_get(XGRID_SETTING_PRESENT_BRIGHTNESS, &source) == 10);
    CHECK(source == XGRID_SETTING_TOML);

    CHECK(xgrid_setting_parse_string(
        "present.preset=crt/crt-lottes.slangp", &string_key, &string_value));
    CHECK(string_key == XGRID_STRING_SETTING_PRESENT_PRESET &&
          strcmp(string_value, "crt/crt-lottes.slangp") == 0);
    CHECK(xgrid_setting_set_string(XGRID_STRING_SETTING_PRESENT_PRESET,
                                   string_value, XGRID_SETTING_COMMAND));
    char preset[128] = "";
    CHECK(xgrid_setting_get_string(XGRID_STRING_SETTING_PRESENT_PRESET, preset,
                                   sizeof(preset), &source));
    CHECK(strcmp(preset, "crt/crt-lottes.slangp") == 0);
    CHECK(source == XGRID_SETTING_COMMAND);
    CHECK(!xgrid_setting_parse_string("present.unknown=x", &string_key,
                                      &string_value));

    uint32_t before = xgrid2_event_sequence();
    xgrid_setting_emit_one(XGRID_SETTING_PRESENT_BRIGHTNESS);
    size_t events_length = 0;
    char *events = xgrid2_events_to_json(before, &events_length);
    CHECK(events != NULL && events_length > 0);
    if (events != NULL) {
        CHECK(strstr(events, "\"type\":4") != NULL);
        CHECK(strstr(events, "present.brightness") != NULL);
        free(events);
    }
    xgrid_setting_reset();
}

static void test_disc_swap_module(void)
{
    xgrid2_disc_swap_init();
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_IDLE);
    char error[512] = "x";
    CHECK(xgrid2_disc_swap_error(error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    CHECK(xgrid2_disc_swap_error(NULL, 0) != 0);
    CHECK(xgrid2_disc_swap_request_load(NULL) == -2);
    CHECK(xgrid2_disc_swap_request_load("") == -2);
    char long_path[XGRID2_DISC_PATH_MAX + 8];
    memset(long_path, 'a', sizeof(long_path) - 1);
    long_path[sizeof(long_path) - 1] = '\0';
    CHECK(xgrid2_disc_swap_request_load(long_path) == -2);

    CHECK(xgrid2_disc_swap_request_load("C:\\games\\disc 2.chd") == 0);
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_PENDING);
    CHECK(xgrid2_disc_swap_request_eject() == -3);
    CHECK(xgrid2_disc_swap_request_load("other.iso") == -3);
    char path[XGRID2_DISC_PATH_MAX] = "";
    CHECK(xgrid2_disc_swap_take(path, sizeof(path)) == XGRID2_DISC_OP_LOAD);
    CHECK(strcmp(path, "C:\\games\\disc 2.chd") == 0);
    CHECK(xgrid2_disc_swap_take(path, sizeof(path)) == XGRID2_DISC_OP_NONE);
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_PENDING);
    CHECK(xgrid2_disc_swap_request_eject() == -3);
    xgrid2_disc_swap_complete(true, NULL);
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_COMPLETED);
    CHECK(xgrid2_disc_swap_error(error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');

    CHECK(xgrid2_disc_swap_request_eject() == 0);
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_PENDING);
    CHECK(xgrid2_disc_swap_take(path, sizeof(path)) == XGRID2_DISC_OP_EJECT);
    CHECK(path[0] == '\0');
    xgrid2_disc_swap_complete(false, "bad disc");
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_FAILED);
    CHECK(xgrid2_disc_swap_error(error, sizeof(error)) == 0);
    CHECK(strcmp(error, "bad disc") == 0);
    xgrid2_disc_swap_complete(false, NULL);
    CHECK(xgrid2_disc_swap_error(error, sizeof(error)) == 0);
    CHECK(error[0] == '\0');
    xgrid2_disc_swap_init();
    CHECK(xgrid2_disc_swap_status() == XGRID_DISC_IDLE);
}

static void test_disc_probe_module(void)
{
    Xgrid2DiscProbe probe;
    const uint64_t boot = 1000000000ull;
    const uint64_t ready = boot + XGRID2_DISC_PROBE_MIN_RUNTIME_NS;

    xgrid2_disc_probe_init(&probe, boot);
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe", ready - 1));
    CHECK(!xgrid2_disc_probe_miss(NULL, "\\x", ready));
    CHECK(!xgrid2_disc_probe_miss(&probe, NULL, ready));
    CHECK(!xgrid2_disc_probe_miss(&probe, "", ready));

    /* Three probes of the same missing path in one window fire once. */
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe", ready));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                  ready + 1000000000ull));
    CHECK(xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                 ready + 2000000000ull));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                  ready + 3000000000ull));
    /* A different path starts a new count instead of adding to it. */
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\other", ready + 61000000000ull));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                  ready + 62000000000ull));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                  ready + 63000000000ull));
    CHECK(xgrid2_disc_probe_miss(&probe, "\\game\\disc2.xbe",
                                 ready + 64000000000ull));

    /* Gaps beyond the window restart the count. */
    xgrid2_disc_probe_init(&probe, boot);
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x", ready));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x",
                                  ready + XGRID2_DISC_PROBE_WINDOW_NS + 1));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x",
                                  ready + XGRID2_DISC_PROBE_WINDOW_NS + 2));
    CHECK(xgrid2_disc_probe_miss(&probe, "\\x",
                                 ready + XGRID2_DISC_PROBE_WINDOW_NS + 3));

    /* Five tray-state reads in the same window fire after the cooldown. */
    xgrid2_disc_probe_init(&probe, boot);
    for (unsigned i = 0; i < XGRID2_DISC_PROBE_TRAY_THRESHOLD - 1u; i++) {
        CHECK(!xgrid2_disc_probe_tray(&probe, ready + i * 1000ull));
    }
    CHECK(xgrid2_disc_probe_tray(&probe, ready + 10000ull));
    CHECK(!xgrid2_disc_probe_tray(&probe, ready + 20000ull));
    /* The suppression also covers the miss counter. */
    const uint64_t suppressed_until =
        ready + 10000ull + XGRID2_DISC_PROBE_SUPPRESS_NS;
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x", suppressed_until - 1));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x", suppressed_until));
    CHECK(!xgrid2_disc_probe_miss(&probe, "\\x", suppressed_until + 1));
    CHECK(xgrid2_disc_probe_miss(&probe, "\\x", suppressed_until + 2));
    /* A tray poll gap longer than the window restarts its count. */
    xgrid2_disc_probe_init(&probe, boot);
    for (unsigned i = 0; i < XGRID2_DISC_PROBE_TRAY_THRESHOLD - 1u; i++) {
        CHECK(!xgrid2_disc_probe_tray(&probe, ready + i * 1000ull));
    }
    CHECK(!xgrid2_disc_probe_tray(
        &probe, ready + (XGRID2_DISC_PROBE_TRAY_THRESHOLD - 1u) * 1000ull
                    + XGRID2_DISC_PROBE_WINDOW_NS + 1));
}

static void test_format_response(void)
{
    Xgrid2ControlRequest req;
    Xgrid2ControlResponse resp = {0};
    char *line = NULL;

    memset(&req, 0, sizeof(req));
    req.result = XGRID2_RESULT_INT;
    resp.value = 4;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK 4\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_PLAIN;
    resp.status = -2;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "ERR -2\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_STRING;
    resp.status = 0;
    resp.text = "sdl";
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK c2Rs\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_DATA;
    resp.text = NULL;
    resp.data = "ab";
    resp.size = 2;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK YWI=\n") == 0);
    free(line);
}

int main(void)
{
    test_base64();
    test_parse_simple();
    test_cli_parse();
    test_session_run_end();
    test_disc_parse();
    test_disc_swap_module();
    test_xmu_parse();
    test_stats_and_events();
    test_beam_subframes();
    test_host_hotkeys();
    test_display();
    test_snapshot();
    test_memory();
    test_audio();
    test_audio_module();
    test_cheat();
    test_mods();
    test_pacing();
    test_layout();
    test_xmu();
    test_display_sink();
    test_media_parse();
    test_media();
    test_overlay();
    test_input_parse();
    test_input_module();
    test_input_latency_window();
    test_mouse_module();
    test_xgdi_module();
    test_disc_probe_module();
    test_pad_mapping();
    test_standalone_mapping();
    test_frame_hash();
    test_console_profile();
    test_presentation_filter();
    test_record_parse();
    test_record_module();
    test_cpu_pace();
    test_format_response();
    test_config_parse();
    test_config_settings_compat();
    test_http_protocol();
    test_http_listener();
    test_server_listener();
    if (g_failures != 0) {
        fprintf(stderr, "%d control protocol check(s) failed\n", g_failures);
        return 1;
    }
    printf("XGridCore2 control protocol tests passed\n");
    return 0;
}
