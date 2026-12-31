/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - host CLI parser.
 */
#include "xgrid2_cli.h"

#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static void cli_error(char *error, size_t error_size, const char *message)
{
    if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "%s", message);
    }
}

static bool present_mode_valid(const char *value)
{
    return value != NULL &&
           (!strcmp(value, "auto") || !strcmp(value, "vsync") ||
            !strcmp(value, "mailbox") || !strcmp(value, "immediate") ||
            !strcmp(value, "vrr"));
}

static bool cpu_clock_valid(const char *value)
{
    return value != NULL &&
           (!strcmp(value, "off") || !strcmp(value, "stock") ||
            !strcmp(value, "boost"));
}

static bool parse_int_range(const char *text, int lo, int hi, int *out)
{
    if (text == NULL || text[0] == '\0') {
        return false;
    }
    char *end = NULL;
    errno = 0;
    const long value = strtol(text, &end, 10);
    if (errno != 0 || end == text || *end != '\0' || value < lo || value > hi) {
        return false;
    }
    *out = (int)value;
    return true;
}

/* --mu PLAYER:SLOT:PATH (the image path may itself contain colons). */
static bool parse_memory_unit(const char *text, int *player, int *slot,
                              const char **path)
{
    if (text == NULL || text[0] < '0' || text[0] > '3' || text[1] != ':' ||
        text[2] < '0' || text[2] > '1' || text[3] != ':' ||
        text[4] == '\0') {
        return false;
    }
    if (strlen(text) >= 1900u) {
        return false;
    }
    *player = text[0] - '0';
    *slot = text[2] - '0';
    *path = text + 4;
    return true;
}

int xgrid2_cli_parse(int argc, char *const argv[], Xgrid2CliOptions *out,
                     char *error, size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (out == NULL) {
        cli_error(error, error_size, "no CLI output");
        return -1;
    }
    memset(out, 0, sizeof(*out));
    out->width = 1280;
    out->height = 720;
    out->paper_white = 200;
    out->peak_white = 1000;
    out->media_readahead = 2;

    for (int i = 1; i < argc; i++) {
        const char *a = argv[i];
        if (!strcmp(a, "-media-service") || !strcmp(a, "--media-service")) {
            out->media_service = true;
        } else if (!strcmp(a, "--") && i + 1 < argc) {
            /* everything after -- is the disc and core options */
            i++;
            if (!out->disc) {
                out->disc = argv[i];
            }
        } else if (!strcmp(a, "--data-dir") && i + 1 < argc) {
            out->data_dir = argv[++i];
        } else if (!strcmp(a, "--screenshot-dir") && i + 1 < argc) {
            out->screenshot_dir = argv[++i];
        } else if (!strcmp(a, "--state-dir") && i + 1 < argc) {
            out->state_dir = argv[++i];
        } else if (!strcmp(a, "--mods-dir") && i + 1 < argc) {
            out->mods_dir = argv[++i];
        } else if ((!strcmp(a, "--texture-packs") && i + 1 < argc) ||
                   !strncmp(a, "--texture-packs=", 16)) {
            out->texture_packs = a[15] == '=' ? a + 16 : argv[++i];
            if (out->texture_packs[0] == '\0') {
                cli_error(error, error_size, "invalid --texture-packs path");
                return -1;
            }
        } else if ((!strcmp(a, "--texture-dump-dir") && i + 1 < argc) ||
                   !strncmp(a, "--texture-dump-dir=", 19)) {
            out->texture_dump_dir = a[18] == '=' ? a + 19 : argv[++i];
            if (out->texture_dump_dir[0] == '\0') {
                cli_error(error, error_size, "invalid --texture-dump-dir path");
                return -1;
            }
        } else if (!strcmp(a, "--width") && i + 1 < argc) {
            out->width = atoi(argv[++i]);
        } else if (!strcmp(a, "--height") && i + 1 < argc) {
            out->height = atoi(argv[++i]);
        } else if (!strcmp(a, "--dashboard")) {
            out->dashboard = true;
        } else if (!strcmp(a, "--fullscreen")) {
            out->fullscreen = true;
        } else if (!strcmp(a, "--fullscreen-exclusive")) {
            out->fullscreen_exclusive = true;
        } else if (!strcmp(a, "--help") || !strcmp(a, "-h")) {
            out->help = true;
            return 0;
        } else if (!strcmp(a, "--scale") && i + 1 < argc) {
            out->scale = argv[++i];
        } else if (!strncmp(a, "--scale=", 8)) {
            out->scale = a + 8;
        } else if (!strcmp(a, "--aspect") && i + 1 < argc) {
            out->aspect = argv[++i];
        } else if (!strncmp(a, "--aspect=", 9)) {
            out->aspect = a + 9;
        } else if ((!strcmp(a, "--fit") && i + 1 < argc) ||
                   !strncmp(a, "--fit=", 6)) {
            out->fit = a[5] == '=' ? a + 6 : argv[++i];
            if (strcmp(out->fit, "scale") && strcmp(out->fit, "center") &&
                strcmp(out->fit, "stretch")) {
                cli_error(error, error_size, "invalid --fit value");
                return -1;
            }
        } else if (!strcmp(a, "--upscale") && i + 1 < argc) {
            out->upscale = argv[++i];
        } else if (!strncmp(a, "--upscale=", 10)) {
            out->upscale = a + 10;
        } else if (!strcmp(a, "--fxaa") && i + 1 < argc) {
            out->fxaa = argv[++i];
        } else if (!strncmp(a, "--fxaa=", 7)) {
            out->fxaa = a + 7;
        } else if (!strcmp(a, "--downsample") && i + 1 < argc) {
            out->downsample = argv[++i];
        } else if (!strncmp(a, "--downsample=", 13)) {
            out->downsample = a + 13;
        } else if (!strcmp(a, "--vsync") && i + 1 < argc) {
            out->vsync = argv[++i];
            if (strcmp(out->vsync, "0") && strcmp(out->vsync, "1")) {
                cli_error(error, error_size, "invalid --vsync value");
                return -1;
            }
        } else if (!strncmp(a, "--vsync=", 8)) {
            out->vsync = a + 8;
            if (strcmp(out->vsync, "0") && strcmp(out->vsync, "1")) {
                cli_error(error, error_size, "invalid --vsync value");
                return -1;
            }
        } else if ((!strcmp(a, "--present-mode") && i + 1 < argc) ||
                   !strncmp(a, "--present-mode=", 15)) {
            out->present_mode = a[14] == '=' ? a + 15 : argv[++i];
            if (!present_mode_valid(out->present_mode)) {
                cli_error(error, error_size, "invalid --present-mode value");
                return -1;
            }
        } else if (!strcmp(a, "--filter") && i + 1 < argc) {
            out->filter = argv[++i];
        } else if (!strcmp(a, "--color") && i + 4 < argc) {
            for (int k = 0; k < 4; k++) {
                out->color[k] = argv[++i];
            }
        } else if (!strcmp(a, "--crop") && i + 4 < argc) {
            for (int k = 0; k < 4; k++) {
                out->crop[k] = argv[++i];
            }
        } else if (!strcmp(a, "--overscan") && i + 1 < argc) {
            out->overscan = argv[++i];
        } else if (!strcmp(a, "--anisotropy") && i + 1 < argc) {
            out->anisotropy = argv[++i];
        } else if (!strcmp(a, "--preset") && i + 1 < argc) {
            out->preset = argv[++i];
        } else if (!strcmp(a, "--preset-params") && i + 1 < argc) {
            out->preset_params = argv[++i];
        } else if (!strcmp(a, "--vulkan-device") && i + 1 < argc) {
            out->vulkan_device = argv[++i];
        } else if (!strncmp(a, "--vulkan-device=", 16)) {
            out->vulkan_device = a + 16;
        } else if (!strcmp(a, "--controller-kinds") && i + 1 < argc) {
            out->controller_kinds = argv[++i];
        } else if ((!strcmp(a, "--cpu-clock") && i + 1 < argc) ||
                   !strncmp(a, "--cpu-clock=", 12)) {
            const char *value = a[11] == '=' ? a + 12 : argv[++i];
            if (!cpu_clock_valid(value)) {
                cli_error(error, error_size, "invalid --cpu-clock value");
                return -1;
            }
            out->cpu_clock = value;
        } else if ((!strcmp(a, "--media-readahead") && i + 1 < argc) ||
                   !strncmp(a, "--media-readahead=", 18)) {
            const char *value = a[17] == '=' ? a + 18 : argv[++i];
            if (!parse_int_range(value, 0, 4, &out->media_readahead)) {
                cli_error(error, error_size,
                          "invalid --media-readahead value (expected 0 to 4)");
                return -1;
            }
        } else if (!strcmp(a, "--volume") && i + 1 < argc) {
            out->volume = argv[++i];
        } else if (!strcmp(a, "--audio-wav") && i + 1 < argc) {
            out->audio_wav = argv[++i];
        } else if (!strncmp(a, "--audio-wav=", 12)) {
            out->audio_wav = a + 12;
        } else if (!strcmp(a, "--audio-device") && i + 1 < argc) {
            out->audio_device = argv[++i];
        } else if (!strncmp(a, "--audio-device=", 15)) {
            out->audio_device = a + 15;
        } else if (!strcmp(a, "--voice-workers") && i + 1 < argc) {
            out->voice_workers = argv[++i];
        } else if (!strncmp(a, "--voice-workers=", 16)) {
            out->voice_workers = a + 16;
        } else if ((!strcmp(a, "--hdr-mode") && i + 1 < argc) ||
                   !strncmp(a, "--hdr-mode=", 11)) {
            const char *value = a[10] == '=' ? a + 11 : argv[++i];
            if (!strcmp(value, "off") || !strcmp(value, "sdr")) {
                out->hdr_mode = 0;
            } else if (!strcmp(value, "hdr10")) {
                out->hdr_mode = 1;
            } else if (!strcmp(value, "scrg")) {
                out->hdr_mode = 2;
            } else {
                cli_error(error, error_size, "invalid --hdr-mode value");
                return -1;
            }
        } else if ((!strcmp(a, "--paper-white") && i + 1 < argc) ||
                   !strncmp(a, "--paper-white=", 14)) {
            const char *value = a[13] == '=' ? a + 14 : argv[++i];
            if (!parse_int_range(value, 100, 1000, &out->paper_white)) {
                cli_error(error, error_size, "invalid --paper-white value");
                return -1;
            }
        } else if ((!strcmp(a, "--peak-white") && i + 1 < argc) ||
                   !strncmp(a, "--peak-white=", 13)) {
            const char *value = a[12] == '=' ? a + 13 : argv[++i];
            if (!parse_int_range(value, 400, 4000, &out->peak_white)) {
                cli_error(error, error_size, "invalid --peak-white value");
                return -1;
            }
        } else if ((!strcmp(a, "--tone-map") && i + 1 < argc) ||
                   !strncmp(a, "--tone-map=", 11)) {
            const char *value = a[10] == '=' ? a + 11 : argv[++i];
            if (!strcmp(value, "clip")) {
                out->tone_map = 0;
            } else if (!strcmp(value, "soft")) {
                out->tone_map = 1;
            } else {
                cli_error(error, error_size, "invalid --tone-map value");
                return -1;
            }
        } else if (!strcmp(a, "--mu") || !strncmp(a, "--mu=", 5)) {
            if (i + 1 >= argc && !strncmp(a, "--mu", 4) && a[4] == '\0') {
                cli_error(error, error_size, "missing --mu value");
                return -1;
            }
            const char *value = a[4] == '=' ? a + 5 : argv[++i];
            int player = 0;
            int slot = 0;
            const char *path = NULL;
            if (!parse_memory_unit(value, &player, &slot, &path)) {
                cli_error(error, error_size, "invalid --mu value (expected PLAYER:SLOT:PATH)");
                return -1;
            }
            if (out->memory_unit_count >= XGRID2_CLI_MAX_MEMORY_UNITS) {
                cli_error(error, error_size, "too many --mu values");
                return -1;
            }
            for (int m = 0; m < out->memory_unit_count; m++) {
                if (out->memory_units[m].player == player &&
                    out->memory_units[m].slot == slot) {
                    cli_error(error, error_size, "duplicate --mu slot");
                    return -1;
                }
            }
            out->memory_units[out->memory_unit_count].player = player;
            out->memory_units[out->memory_unit_count].slot = slot;
            out->memory_units[out->memory_unit_count].path = path;
            out->memory_unit_count++;
        } else if (a[0] == '-' && a[1] == '-') {
            if (error != NULL && error_size > 0) {
                snprintf(error, error_size, "unknown option %s", a);
            }
            return -1;
        } else if (!out->disc) {
            out->disc = a;
        } else {
            if (!strncmp(a, "pads=", 5)) {
                out->have_pads = true;
            }
            if (out->extra_count >= XGRID2_CLI_MAX_EXTRA_OPTIONS) {
                cli_error(error, error_size, "too many core options");
                return -1;
            }
            out->extra[out->extra_count++] = a;
        }
    }
    if (out->dashboard && out->disc != NULL && strcmp(out->disc, "none") != 0) {
        cli_error(error, error_size,
                  "--dashboard cannot be combined with a disc image");
        return -1;
    }
    return 0;
}
