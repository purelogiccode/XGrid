/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - host CLI parser.
 *
 * Separates XGridCore2's own launch flags from the positional disc and the
 * xbased core options that follow it. The parser has no SDL or xbased
 * dependency so the launch contract is covered by XGridCore2HostTests.
 */
#ifndef XGRID2_CLI_H
#define XGRID2_CLI_H

#include <stdbool.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_CLI_MAX_EXTRA_OPTIONS 64
#define XGRID2_CLI_MAX_MEMORY_UNITS 8

typedef struct Xgrid2MemoryUnitArg {
    int player;                  /* 0..3 */
    int slot;                    /* 0 or 1: expansion slot A or B */
    const char *path;            /* 8 MiB FATX image */
} Xgrid2MemoryUnitArg;

typedef struct Xgrid2CliOptions {
    bool help;
    bool media_service;
    bool dashboard;
    bool fullscreen;
    bool fullscreen_exclusive;
    bool have_pads;
    const char *disc;
    const char *data_dir;
    const char *screenshot_dir;
    const char *state_dir;
    const char *mods_dir;
    const char *texture_packs;
    const char *texture_dump_dir;
    int width;
    int height;
    const char *scale;
    const char *aspect;
    const char *fit;
    const char *upscale;
    const char *fxaa;
    const char *downsample;
    const char *vsync;
    const char *present_mode;
    const char *filter;
    const char *color[4];
    const char *crop[4];
    const char *overscan;
    const char *anisotropy;
    const char *preset;
    const char *preset_params;
    const char *vulkan_device;
    const char *controller_kinds;
    const char *cpu_clock;           /* off, stock or boost */
    const char *volume;
    const char *audio_wav;
    const char *audio_device;
    const char *voice_workers;
    int hdr_mode;                    /* 0 SDR, 1 HDR10, 2 scRGB */
    int paper_white;                 /* 100..1000 nits */
    int peak_white;                  /* 400..4000 nits */
    int tone_map;                    /* 0 clip, 1 soft */
    int media_readahead;             /* 0 off, 1..4 ahead window, default 2 */
    Xgrid2MemoryUnitArg memory_units[XGRID2_CLI_MAX_MEMORY_UNITS];
    int memory_unit_count;
    const char *extra[XGRID2_CLI_MAX_EXTRA_OPTIONS];
    int extra_count;
} Xgrid2CliOptions;

/* Parses argv (argv[0] is the executable). Returns 0 on success, including
 * --help, or -1 with an error message for an invalid command line. */
int xgrid2_cli_parse(int argc, char *const argv[], Xgrid2CliOptions *out,
                     char *error, size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_CLI_H */
