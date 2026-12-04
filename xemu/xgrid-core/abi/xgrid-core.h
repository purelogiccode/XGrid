/*
 * XGrid in-process core ABI.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell loads xgrid_core.dll and calls these functions. One process hosts
 * one machine: start() is accepted once and join() releases the thread handle
 * after the run loop stops.
 */

#ifndef XGRID_CORE_ABI_H
#define XGRID_CORE_ABI_H

#include <stddef.h>
#include <stdint.h>

#include "../memory/xgrid-memory.h"
#include "../protocol/xgrid-protocol.h"
#include "../events/xgrid-events.h"

#ifdef _WIN32
#define XGRID_CORE_EXPORT __declspec(dllexport)
#else
#define XGRID_CORE_EXPORT __attribute__((visibility("default")))
#endif

/*
 * ABI layout version. Bump it for an incompatible change to an exported
 * struct or calling convention; the shell refuses a newer core instead of
 * interpreting its memory with an older layout.
 */
#define XGRID_CORE_ABI_VERSION 2u

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Starts the machine on a background thread.
 *
 * @param config_path The xemu settings file (the shell writes it).
 * @param display_sink Shared-section name for presented frames, or NULL.
 * @param input_sink Shared-section name for port 1, or NULL.
 * @param extra_argv Additional command-line arguments, or NULL.
 * @param extra_argc Count of extra_argv entries.
 * @return 0 on success, -1 when a machine already ran, -2 for a bad path,
 *         -3 for a bad argument count.
 */
XGRID_CORE_EXPORT int xgrid_core_start(const char *config_path,
                                       const char *display_sink,
                                       const char *input_sink,
                                       const char *const *extra_argv,
                                       int extra_argc);

/** Asks the machine to power off. Safe to call from any thread. */
XGRID_CORE_EXPORT void xgrid_core_request_stop(void);

/** Returns 1 while the machine is running, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_is_running(void);

/** Returns the last run's exit status (0 before it finishes). */
XGRID_CORE_EXPORT int xgrid_core_exit_code(void);

/**
 * Joins the run thread once it has stopped and returns its exit status.
 *
 * @return The exit status, or -1 when no machine was started, -2 while the
 *         machine is still running.
 */
XGRID_CORE_EXPORT int xgrid_core_join(void);

/** Returns the core version string (for example "0.8.139"). */
XGRID_CORE_EXPORT const char *xgrid_core_version(void);

/** Returns XGRID_CORE_ABI_VERSION for this build. */
XGRID_CORE_EXPORT uint32_t xgrid_core_abi_version(void);

/**
 * Runs one host command through the shared dispatcher.
 *
 * This is the forward path for host operations: transports decode their own
 * framing and call this function instead of adding a new export. The older
 * per-feature exports remain as shims.
 *
 * @param request Validated by the dispatcher; NULL is rejected.
 * @param result Receives the status, integer value, or borrowed data/text.
 * @return A dispatcher status (XGridCommandStatus).
 */
XGRID_CORE_EXPORT int xgrid_core_command(const XGridCommand *request,
                                         XGridCommandResult *result);

/*
 * Events.
 *
 * One bounded ring carries logs, state changes and renderer notices. A host
 * can subscribe in-process with a callback, or poll by sequence number and ask
 * for each event. The callback runs on the emitting thread and must not block
 * or call back into the emitter.
 */

/** Subscribes to events; pass NULL to unsubscribe. */
XGRID_CORE_EXPORT void xgrid_core_set_event_callback(
    XGridEventCallback callback, void *opaque);

/** Returns the most recent event sequence (0 before the first event). */
XGRID_CORE_EXPORT uint32_t xgrid_core_event_sequence(void);

/**
 * Copies the event with @p sequence.
 *
 * @return 0 when copied, -1 when the sequence is no longer in the ring.
 */
XGRID_CORE_EXPORT int xgrid_core_event_get(uint32_t sequence,
                                           XGridEvent *event);

/*
 * Standalone host hooks. The separate-process control channel calls the same
 * ABI as an in-process shell, so a standalone xemu_run() marks the machine as
 * available before the channel starts and clears it on shutdown. These are not
 * exported from xgrid_core.dll and are not part of the shell ABI baseline.
 */
void xgrid_core_standalone_started(void);
void xgrid_core_standalone_stopped(void);

/*
 * Guest memory.
 *
 * These calls expose the Xbox's physical RAM to tools such as trainers,
 * achievement watchers and save editors. Requests run on the core's main loop
 * and are restricted to RAM; MMIO and device windows are never reachable.
 * Reads and writes are capped at XGRID_MEMORY_MAX_TRANSFER bytes. The hash is
 * a polling watch: compare it with the previous value to detect a change.
 */
XGRID_CORE_EXPORT uint32_t xgrid_core_memory_size(void);
XGRID_CORE_EXPORT int xgrid_core_memory_read(uint32_t address, void *buffer,
                                             uint32_t size);
XGRID_CORE_EXPORT int xgrid_core_memory_write(uint32_t address,
                                              const void *buffer,
                                              uint32_t size);
XGRID_CORE_EXPORT int xgrid_core_memory_hash(uint32_t address, uint32_t size,
                                             uint32_t *hash);

/*
 * Picture presentation.
 *
 * The core owns the picture in both presentation modes. These select the
 * core-side filter and overlays; no shell component processes pixels. The
 * separate-process path passes the initial values through XGRID_PRESENT_FILTER,
 * XGRID_FPS_OVERLAY and XGRID_DIAGNOSTIC_OVERLAY.
 */

/** Selects a presentation filter; returns -1 for an unknown value. */
XGRID_CORE_EXPORT int xgrid_core_set_present_filter(int filter);

/** Enables (non-zero) or disables the core-drawn frame-rate overlay. */
XGRID_CORE_EXPORT void xgrid_core_set_fps_overlay(int enabled);

/**
 * Enables (non-zero) or disables the core-drawn diagnostics overlay. The core
 * reports guest and output frame rates, frame times, draw calls, VRAM and the
 * audio pipeline counters from its own state; no picture data crosses this
 * interface.
 */
XGRID_CORE_EXPORT void xgrid_core_set_diagnostic_overlay(int enabled);

/**
 * Caps presented frames per second. 0 keeps the historical unlimited pace;
 * 1..1000 limits how often the core presents the latest guest picture.
 *
 * @return 0 when accepted, -1 for a value outside 0..1000.
 */
XGRID_CORE_EXPORT int xgrid_core_set_fps_limit(int fps);

/**
 * Enables (non-zero) or disables frame skipping. When on, a presenter that
 * missed a deadline drops the missed frames instead of presenting them in a
 * burst. It only applies while a frame-rate limit is set.
 */
XGRID_CORE_EXPORT void xgrid_core_set_frame_skip(int enabled);

/**
 * Selects the final-blit colour adjustments. Brightness, contrast and
 * saturation are percentages in -100..100; gamma is a percentage in 50..300
 * (100 is neutral). The shell never receives or processes picture pixels.
 *
 * @return 0 when accepted, -1 for an out-of-range value.
 */
XGRID_CORE_EXPORT int xgrid_core_set_color_adjust(int brightness, int contrast,
                                                  int saturation, int gamma);

/**
 * Selects integer scaling and overscan cropping for the final blit. Overscan
 * is the percentage cropped from every edge (0..20). Integer scaling uses the
 * largest whole multiple that fits, centred with black borders.
 *
 * @return 0 when accepted, -1 for an out-of-range overscan value.
 */
XGRID_CORE_EXPORT int xgrid_core_set_geometry(int integer_scale, int overscan);

/**
 * Sets the crash report directory before start().
 *
 * In-process hosting has to use this call: the shell changes its own
 * environment, which the loaded library's C runtime does not observe. The
 * separate-process core reads XGRID_CRASH_DIR at startup instead. A NULL or
 * empty value restores the default (the variable, then "dumps").
 */
XGRID_CORE_EXPORT void xgrid_core_set_crash_directory(const char *directory);

/**
 * Queues a screenshot of the running picture. The core writes the PNG into
 * its configured screenshot directory on the next rendered frame, so the
 * shell never receives or copies the picture.
 *
 * @return 0 when queued, -1 when no machine is running.
 */
XGRID_CORE_EXPORT int xgrid_core_request_screenshot(void);

/*
 * Recording and instant replay.
 *
 * The core captures its final composed picture and writes H.264 MP4 when the
 * build has x264, or MJPEG AVI otherwise. Live recording and the in-memory
 * replay ring are independent; both use the same frame hook. No shell
 * component receives the pixels.
 */

/** Returns the container extension this build writes: "mp4" or "avi". */
XGRID_CORE_EXPORT const char *xgrid_core_record_extension(void);

/**
 * Starts a live recording to @p path. The first frame fixes the dimensions.
 * The frame rate is limited to @p fps and frames are encoded at @p quality
 * (1..100).
 *
 * @return 0 when started, -1 when the machine is not running or the path is
 *         invalid, -2 for an unsupported rate or quality.
 */
XGRID_CORE_EXPORT int xgrid_core_record_start(const char *path, int fps,
                                              int quality);

/** Stops and finalizes the live recording, if any. */
XGRID_CORE_EXPORT void xgrid_core_record_stop(void);

/** Returns 1 while a live recording is active, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_record_is_active(void);

/**
 * Starts or replaces the replay ring, keeping up to @p seconds of encoded
 * frames at @p fps and @p quality.
 *
 * @return 0 when started, -1 when the machine is not running, -2 for an
 *         unsupported length, rate or quality.
 */
XGRID_CORE_EXPORT int xgrid_core_replay_start(int seconds, int fps,
                                              int quality);

/** Drops the replay ring and its frames. */
XGRID_CORE_EXPORT void xgrid_core_replay_stop(void);

/** Returns 1 while the replay ring is collecting frames, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_replay_is_active(void);

/** Returns the number of frames currently buffered for replay. */
XGRID_CORE_EXPORT int xgrid_core_replay_frame_count(void);

/**
 * Writes the current replay ring to @p path using this build's container.
 *
 * @return 0 when written, -1 on an invalid path or an empty ring.
 */
XGRID_CORE_EXPORT int xgrid_core_replay_save(const char *path);

/** Returns the last recording/replay error, or an empty string. */
XGRID_CORE_EXPORT const char *xgrid_core_record_error(void);

/*
 * Input recording and replay.
 *
 * The core records the four-pad XGDI stream it reads, with QEMU virtual-time
 * offsets and guest frame numbers, and replays those samples at the same
 * virtual times. The shell only selects the file and start/stop. Input
 * recording is independent of video recording, and the in-process ABI is the
 * only hosting mode that exposes it.
 *
 * A replay needs the save state that was current when recording started; the
 * shell loads that state before starting playback. Pause, frame step and
 * fast-forward all use virtual time, so they stay aligned with the recording.
 */

/** Playback state: no replay is active. */
#define XGRID_CORE_INPUT_PLAY_IDLE 0

/** Playback state: samples are being applied. */
#define XGRID_CORE_INPUT_PLAY_ACTIVE 1

/** Playback state: the last sample is held until playback is stopped. */
#define XGRID_CORE_INPUT_PLAY_FINISHED 2

/**
 * Starts recording the input stream to @p path.
 *
 * @return 0 when started, -1 for a missing path or stopped machine, -2 when
 *         another input recording or replay is active, -3 when the file could
 *         not be written.
 */
XGRID_CORE_EXPORT int xgrid_core_input_record_start(const char *path);

/** Stops and finalizes the input recording, if any. */
XGRID_CORE_EXPORT void xgrid_core_input_record_stop(void);

/** Returns 1 while an input recording is active, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_input_record_state(void);

/**
 * Starts replaying the input recording at @p path.
 *
 * @return 0 when started, -1 for a missing path or stopped machine, -2 when
 *         another input recording or replay is active, -3 when the file is not
 *         a valid recording for this build.
 */
XGRID_CORE_EXPORT int xgrid_core_input_play_start(const char *path);

/** Stops the input replay and releases its file. */
XGRID_CORE_EXPORT void xgrid_core_input_play_stop(void);

/** Returns one of the XGRID_CORE_INPUT_PLAY_* state values. */
XGRID_CORE_EXPORT int xgrid_core_input_play_state(void);

/** Returns the last input recording or replay error, or an empty string. */
XGRID_CORE_EXPORT const char *xgrid_core_input_error(void);

/*
 * Core statistics.
 *
 * A snapshot of the running machine for the shell's diagnostics page. The
 * counters are read from the core's own frame and NV2A profiling state; the
 * shell does not sample the picture.
 */
typedef struct XGridCoreStats {
    uint64_t frame_count;   /* guest flips since start */
    uint32_t frame_rate;    /* guest flips per second */
    uint32_t frame_time_us; /* last guest frame time in microseconds */
    uint32_t draw_calls;    /* last guest frame draw calls */
    uint32_t vram_bytes;    /* emulated VRAM size */
    uint32_t title_id;      /* running XBE title ID, 0 when unknown */
    uint32_t reserved;      /* zero */
    uint32_t audio_mode;    /* XGridAudioMode: 0 none, 1 shared, 2 exclusive, 3 silent */
    uint32_t audio_buffer_frames;
    uint32_t audio_frequency;
    uint32_t audio_padding_frames;
    uint64_t audio_underruns;
} XGridCoreStats;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreStats) == 56, "XGridCoreStats ABI");
#else
_Static_assert(sizeof(XGridCoreStats) == 56, "XGridCoreStats ABI");
#endif

#define XGRID_CORE_STATS_EX_VERSION 2u

/**
 * Extended statistics snapshot. The first two fields are negotiated in the
 * caller's buffer: set @c struct_size to the buffer size before the call; the
 * core writes the filled size and @c version. New fields are appended, so a
 * newer caller may pass a larger buffer and an older caller is rejected with
 * a bad-size status.
 *
 * Frame-time percentiles use the core's last 300 completed guest frames.
 * @c one_percent_low_fps is derived from the p99 frame time so a single
 * startup stall cannot collapse the whole metric.
 */
typedef struct XGridCoreStatsEx {
    uint32_t struct_size;
    uint32_t version;
    uint64_t frame_count;
    uint32_t frame_rate;
    uint32_t frame_time_us;
    uint32_t draw_calls;
    uint32_t vram_bytes;
    uint32_t title_id;
    uint32_t audio_mode;
    uint32_t audio_buffer_frames;
    uint32_t audio_frequency;
    uint32_t audio_padding_frames;
    uint64_t audio_underruns;
    uint32_t frame_time_p50_us;
    uint32_t frame_time_p95_us;
    uint32_t frame_time_p99_us;
    uint32_t frame_time_max_us;
    uint32_t one_percent_low_fps;
    uint32_t present_late_count;
    uint32_t present_late_max_us;
    uint32_t texture_uploads;
    uint32_t surface_downloads;
    uint32_t surface_uploads;
    uint32_t surface_to_texture;
    uint32_t surface_to_texture_fallbacks;
    uint32_t shader_generations;
    uint32_t pipeline_binds;
    uint32_t inline_draws;
    uint32_t reserved;
} XGridCoreStatsEx;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreStatsEx) == 128, "XGridCoreStatsEx ABI");
#else
_Static_assert(sizeof(XGridCoreStatsEx) == 128, "XGridCoreStatsEx ABI");
#endif

/**
 * Fills @p stats with the running machine's counters.
 *
 * @return 0 on success, -1 when no machine is running or @p stats is NULL.
 */
XGRID_CORE_EXPORT int xgrid_core_get_stats(XGridCoreStats *stats);

/**
 * Fills an extended statistics snapshot.
 *
 * @param stats Caller buffer; @c struct_size must be its size.
 * @param size Size of @p stats in bytes.
 * @return 0 on success, -1 when no machine is running, -2 for a buffer smaller
 *         than this build's snapshot, or -3 for a NULL buffer.
 */
XGRID_CORE_EXPORT int xgrid_core_get_stats_ex(XGridCoreStatsEx *stats,
                                              uint32_t size);

/**
 * Selects the statistics tick interval in milliseconds. 0 disables ticks.
 *
 * @return 0 on success, -1 for a value outside 0..60000.
 */
XGRID_CORE_EXPORT int xgrid_core_stats_subscribe(int interval_ms);

/**
 * Emits one statistics tick when the selected interval has elapsed.
 *
 * The display path calls this after presenting a frame; it is a no-op while
 * statistics ticks are disabled.
 */
XGRID_CORE_EXPORT void xgrid_core_stats_tick(void);

/*
 * Playback control.
 *
 * Pause, resume and single-frame step are requested from the shell's thread
 * and applied on the core's main loop: a run-state change needs the BQL, and
 * a step has to stop on the frame boundary the display path publishes.
 *
 * The shell reads the intent it asked for; a step resumes the machine and
 * pauses it again after the next frame.
 */

/**
 * Queues a pause (@p paused non-zero) or a resume (@p paused zero). A pause
 * stops the machine on the next frame the display path publishes.
 *
 * @return 0 when queued, -1 when no machine is running, -2 for a bad value.
 */
XGRID_CORE_EXPORT int xgrid_core_set_paused(int paused);

/** Returns 1 while the shell has the machine paused, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_is_paused(void);

/**
 * Runs one frame while paused and pauses again after that frame. A pause that
 * is still waiting for its frame boundary is reported the same way as a
 * running machine.
 *
 * @return 0 when queued, -1 when no machine is running, -2 when the machine
 *         is not paused (or the pause is still settling), -3 while the
 *         previous step is still running.
 */
XGRID_CORE_EXPORT int xgrid_core_frame_step(void);

/**
 * Sets the presentation pace used for fast-forward (1 is real time, up to 8).
 * The guest clock is unchanged; the vblank pace scales instead.
 *
 * @return 0 when accepted, -1 when no machine is running, -2 for a multiplier
 *         outside 1..8.
 */
XGRID_CORE_EXPORT int xgrid_core_set_speed(int multiplier);

/** Returns the current speed multiplier (1 is real time). */
XGRID_CORE_EXPORT int xgrid_core_get_speed(void);

/*
 * Xbox memory units (XMU).
 *
 * A memory unit is a FATX-formatted USB storage image attached to expansion
 * slot A or B on one of the four controller ports. The standalone emulator
 * manages cards through its menu; the shell uses these calls instead. Attach
 * and detach run on the core's main loop, where USB and block-device changes
 * are legal, so they are queued and polled like disc changes.
 *
 * Status values returned by xgrid_core_xmu_status().
 */
#define XGRID_XMU_IDLE 0
#define XGRID_XMU_PENDING 1
#define XGRID_XMU_COMPLETED 2
#define XGRID_XMU_FAILED 3

#define XGRID_XMU_PLAYERS 4
#define XGRID_XMU_SLOTS 2
#define XGRID_XMU_SLOT_A 0
#define XGRID_XMU_SLOT_B 1

/**
 * Queues attachment of a memory-unit image.
 *
 * @param player Controller port, 0..3.
 * @param slot Expansion slot, XGRID_XMU_SLOT_A or XGRID_XMU_SLOT_B.
 * @param path Writable FATX image. A path already attached to another slot
 *             is refused.
 * @return 0 when queued, -1 when no machine is running, -2 for bad arguments
 *         or an unusable image, -3 when another memory-unit request is still
 *         in flight.
 */
XGRID_CORE_EXPORT int xgrid_core_xmu_attach(int player, int slot,
                                             const char *path);

/**
 * Queues detachment of a memory unit. Same return values as the attach call.
 */
XGRID_CORE_EXPORT int xgrid_core_xmu_detach(int player, int slot);

/** Returns one of the XGRID_XMU_* status values. */
XGRID_CORE_EXPORT int xgrid_core_xmu_status(void);

/** Returns the last memory-unit request's error text, or an empty string. */
XGRID_CORE_EXPORT const char *xgrid_core_xmu_error(void);

/**
 * Reports whether a slot currently holds a card.
 *
 * @return 1 when attached, 0 when empty, -1 for an out-of-range slot.
 */
XGRID_CORE_EXPORT int xgrid_core_xmu_attached(int player, int slot);

/**
 * Copies the attached card's image path into @p buffer.
 *
 * @return The number of bytes written without the terminator, 0 when the slot
 *         is empty, or -1 for bad arguments.
 */
XGRID_CORE_EXPORT int xgrid_core_xmu_path(int player, int slot, char *buffer,
                                          size_t size);

/*
 * Disc change.
 *
 * The standalone emulator changes the inserted disc through its own menu; the
 * shell has no menu, so it queues the same block-layer operation here. The
 * request runs on the core's main loop and the shell polls the status, exactly
 * like a save-state request. The medium format follows the file extension:
 * .iso/.xiso open through the offset-aware XDVDFS driver, .cci through the
 * CCI driver, .chd and .zar through the XGrid block drivers, and everything
 * else is raw.
 *
 * Status values returned by xgrid_core_disc_status().
 */
#define XGRID_DISC_IDLE 0
#define XGRID_DISC_PENDING 1
#define XGRID_DISC_COMPLETED 2
#define XGRID_DISC_FAILED 3

/**
 * Queues a change of the inserted disc.
 *
 * @return 0 when queued, -1 when no machine is running, -2 for a bad path,
 *         -3 when another disc request is still in flight.
 */
XGRID_CORE_EXPORT int xgrid_core_disc_load(const char *path);

/**
 * Queues an eject, leaving the drive connected and empty.
 *
 * @return 0 when queued, -1 when no machine is running, -3 when another disc
 *         request is still in flight.
 */
XGRID_CORE_EXPORT int xgrid_core_disc_eject(void);

/** Returns one of the XGRID_DISC_* status values. */
XGRID_CORE_EXPORT int xgrid_core_disc_status(void);

/** Returns the last disc request's error text, or an empty string. */
XGRID_CORE_EXPORT const char *xgrid_core_disc_error(void);

/*
 * Save states.
 *
 * xemu keeps a save state as an internal snapshot of the hard disk image, so
 * the state survives the process. Snapshot work touches the block layer and
 * the renderer's GL context, which only the core's own main loop may do, so
 * every request is queued and runs there. The shell starts one request and
 * polls its status; a request is accepted only while no other one is running.
 *
 * Status values returned by xgrid_core_snapshot_status().
 */
#define XGRID_SNAPSHOT_IDLE 0
#define XGRID_SNAPSHOT_PENDING 1
#define XGRID_SNAPSHOT_COMPLETED 2
#define XGRID_SNAPSHOT_FAILED 3

/**
 * Queues a snapshot save under @p name (overwriting a snapshot of that name).
 *
 * @return 0 when queued, -1 when no machine is running, -2 for a bad name,
 *         -3 when another request is still in flight.
 */
XGRID_CORE_EXPORT int xgrid_core_snapshot_save(const char *name);

/** Queues a snapshot load. Same return values as the save call. */
XGRID_CORE_EXPORT int xgrid_core_snapshot_load(const char *name);

/** Queues a snapshot delete. Same return values as the save call. */
XGRID_CORE_EXPORT int xgrid_core_snapshot_delete(const char *name);

/**
 * Queues a refresh of the snapshot list.
 *
 * @return 0 when queued, -1 when no machine is running, -3 when another
 *         request is still in flight.
 */
XGRID_CORE_EXPORT int xgrid_core_snapshot_refresh(void);

/** Returns one of the XGRID_SNAPSHOT_* status values. */
XGRID_CORE_EXPORT int xgrid_core_snapshot_status(void);

/** Returns the last request's error text, or an empty string. */
XGRID_CORE_EXPORT const char *xgrid_core_snapshot_error(void);

/** Returns how many snapshots the last refresh found. */
XGRID_CORE_EXPORT int xgrid_core_snapshot_count(void);

/** Returns the name of snapshot @p index, or NULL when out of range. */
XGRID_CORE_EXPORT const char *xgrid_core_snapshot_name(int index);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CORE_ABI_H */
