/*
 * XGrid core internal operations.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Implementations live in abi/xgrid-core.c. Command handlers call these
 * directly so the command path never goes back through a transport. The core
 * exports no C entry points: the loopback and HTTP transports decode their own
 * framing and dispatch through command/xgrid-command.h.
 */

#ifndef XGRID_CORE_INTERNAL_H
#define XGRID_CORE_INTERNAL_H

#include <stddef.h>
#include <stdint.h>

#include "xgrid-core.h"
#include "../memory/xgrid-memory.h"

/* Marks the standalone machine live; installs the display frame hook. */
void xgrid_internal_machine_started(void);
void xgrid_internal_machine_stopped(void);

int xgrid_internal_set_paused(int paused);
int xgrid_internal_frame_step(void);
int xgrid_internal_set_speed(int multiplier);
int xgrid_internal_get_speed(void);
int xgrid_internal_set_fullscreen(int mode);
int xgrid_internal_set_fullscreen_exclusive(int exclusive);
int xgrid_internal_request_screenshot(void);
void xgrid_internal_request_stop(void);

int xgrid_internal_set_present_filter(int filter);
void xgrid_internal_set_fps_overlay(int enabled);
void xgrid_internal_set_diagnostic_overlay(int enabled);
void xgrid_internal_set_input_overlay(int enabled);
void xgrid_internal_set_stats_overlay(int enabled);
int xgrid_internal_set_fps_limit(int fps);
void xgrid_internal_set_frame_skip(int enabled);
int xgrid_internal_set_color_adjust(int brightness, int contrast,
                                    int saturation, int gamma);
int xgrid_internal_set_geometry(int integer_scale, int overscan);
int xgrid_internal_set_crop(int left, int right, int top, int bottom);
int xgrid_internal_set_anisotropy(int anisotropy);
void xgrid_internal_set_fxaa(int enabled);
int xgrid_internal_set_downsample(int factor);
int xgrid_internal_set_present_preset(const char *path);
int xgrid_internal_set_present_preset_params(const char *params);
int xgrid_internal_set_overlay_option(int option, int value);

const char *xgrid_internal_record_extension(void);
int xgrid_internal_record_start(const char *path, int fps, int quality,
                                int encoder);
const char *xgrid_internal_record_encoder(void);
void xgrid_internal_record_stop(void);
int xgrid_internal_record_is_active(void);
const char *xgrid_internal_record_error(void);

int xgrid_internal_input_record_start(const char *path);
void xgrid_internal_input_record_stop(void);
int xgrid_internal_input_record_state(void);
int xgrid_internal_input_play_start(const char *path);
void xgrid_internal_input_play_stop(void);
int xgrid_internal_input_play_state(void);
int xgrid_internal_input_rerecord_start(const char *old_path,
                                        const char *new_path,
                                        uint64_t target_frame);
int xgrid_internal_input_play_until(const char *path,
                                    uint64_t stop_frame);
int xgrid_internal_input_info(XGridCoreInputInfo *info);
const char *xgrid_internal_input_error(void);

int xgrid_internal_stats_subscribe(int interval_ms);
void xgrid_internal_stats_tick(void);

uint32_t xgrid_internal_memory_size(void);
int xgrid_internal_memory_read(uint32_t address, void *buffer, uint32_t size);
int xgrid_internal_memory_write(uint32_t address, const void *buffer,
                                uint32_t size);
int xgrid_internal_memory_hash(uint32_t address, uint32_t size,
                               uint32_t *hash);
int xgrid_internal_frame_hash(XGridCoreFrameHash *frame);

int xgrid_internal_cheat_clear(void);
int xgrid_internal_cheat_add(int enabled, int once, const char *name);
int xgrid_internal_cheat_line(int index, const char *line, char *error,
                              size_t error_size);
int xgrid_internal_cheat_set(int index, int enabled);

int xgrid_internal_snapshot_save(const char *name);
int xgrid_internal_snapshot_load(const char *name);
int xgrid_internal_snapshot_delete(const char *name);
int xgrid_internal_snapshot_refresh(void);
int xgrid_internal_snapshot_status(void);
const char *xgrid_internal_snapshot_error(void);
int xgrid_internal_snapshot_count(void);
char *xgrid_internal_snapshot_name(int index);int64_t xgrid_internal_snapshot_size(int index);

int xgrid_internal_disc_load(const char *path);
int xgrid_internal_disc_eject(void);
int xgrid_internal_disc_status(void);
const char *xgrid_internal_disc_error(void);

int xgrid_internal_xmu_attach(int player, int slot, const char *path);
int xgrid_internal_xmu_detach(int player, int slot);
int xgrid_internal_xmu_status(void);
const char *xgrid_internal_xmu_error(void);
int xgrid_internal_xmu_attached(int player, int slot);
int xgrid_internal_xmu_path(int player, int slot, char *buffer, size_t size);

int xgrid_internal_get_stats(XGridCoreStats *stats);
int xgrid_internal_get_stats_ex(XGridCoreStatsEx *stats, uint32_t size);

int xgrid_internal_present_aspect(int aspect, int fit);

/*
 * Host audio control. Operation 0 returns the active backend name; 1 and 2
 * record a backend/device choice for the next launch; 3 reopens the running
 * output endpoint when the backend supports it; 4 updates the running output
 * volume limit (0..1). Returns 0 when applied now, 1 when the change needs a
 * restart, and -1/-2 for unavailable/bad requests.
 */
int xgrid_internal_audio_command(int operation, const char *value, char *name,
                                 size_t name_size);

#endif /* XGRID_CORE_INTERNAL_H */
