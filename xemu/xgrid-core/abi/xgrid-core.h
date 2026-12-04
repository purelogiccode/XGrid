/*
 * XGrid in-process core ABI.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell loads xgrid_core.dll and calls these functions. Host features use
 * one command dispatcher (xgrid_core_command); the flat exports are the
 * lifecycle, the event transport, the crash directory, the in-process guest
 * memory fast path and the core-side statistics tick hook. One process hosts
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
#define XGRID_CORE_ABI_VERSION 3u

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
 * This is the only path for host operations: transports decode their own
 * framing and call this function instead of adding a new export.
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
 * Crash reports.
 *
 * The core writes its own report because only the crashing process can
 * describe its exit. The event ring carries the report path; no picture or
 * guest state crosses this call.
 */

/**
 * Sets the crash report directory before start().
 *
 * In-process hosting has to use this call: the shell changes its own
 * environment, which the loaded library's C runtime does not observe. The
 * separate-process core reads XGRID_CRASH_DIR at startup instead. A NULL or
 * empty value restores the default (the variable, then "dumps").
 */
XGRID_CORE_EXPORT void xgrid_core_set_crash_directory(const char *directory);

/*
 * Input recording and replay.
 *
 * The core records the four-pad XGDI stream it reads, with QEMU virtual-time
 * offsets and guest frame numbers, and replays those samples at the same
 * virtual times. The INPUT command selects start/stop and reports the state;
 * a replay needs the save state that was current when recording started.
 */

/** Playback state: no replay is active. */
#define XGRID_CORE_INPUT_PLAY_IDLE 0

/** Playback state: samples are being applied. */
#define XGRID_CORE_INPUT_PLAY_ACTIVE 1

/** Playback state: the last sample is held until playback is stopped. */
#define XGRID_CORE_INPUT_PLAY_FINISHED 2

/*
 * Statistics snapshot.
 *
 * The STATS command returns XGridCoreStatsEx in the result data; the shell's
 * Activity page and headless reports read it. The layout is negotiated by the
 * caller's buffer size so new fields can be appended without a new command.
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

#define XGRID_CORE_STATS_EX_VERSION 3u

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
    uint32_t capture_us;     /* last capture path total */
    uint32_t readback_us;    /* last GPU-to-CPU readback */
    uint32_t encode_us;      /* last encoder call */
    uint32_t reserved;       /* zero */
} XGridCoreStatsEx;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreStatsEx) == 144, "XGridCoreStatsEx ABI");
#else
_Static_assert(sizeof(XGridCoreStatsEx) == 144, "XGridCoreStatsEx ABI");
#endif

/**
 * Emits one statistics tick when the selected interval has elapsed.
 *
 * The display path calls this after presenting a frame; it is a no-op while
 * statistics ticks are disabled. This is a core-side render hook, not a host
 * operation.
 */
XGRID_CORE_EXPORT void xgrid_core_stats_tick(void);

/*
 * Command-owned features.
 *
 * Playback, presentation, screenshots, recording/replay, input recording, save
 * states, disc changes, memory units, media probing and statistics all run
 * through xgrid_core_command(). Their request and result payloads are defined
 * in protocol/xgrid-protocol.h. The numeric status values below are the
 * `value` of the matching command result.
 */

/* XGRID_CMD_SNAPSHOT_STATUS result values. */
#define XGRID_SNAPSHOT_IDLE 0
#define XGRID_SNAPSHOT_PENDING 1
#define XGRID_SNAPSHOT_COMPLETED 2
#define XGRID_SNAPSHOT_FAILED 3

/* XGRID_CMD_DISC_STATUS result values. */
#define XGRID_DISC_IDLE 0
#define XGRID_DISC_PENDING 1
#define XGRID_DISC_COMPLETED 2
#define XGRID_DISC_FAILED 3

/* XGRID_CMD_XMU_STATUS result values. */
#define XGRID_XMU_IDLE 0
#define XGRID_XMU_PENDING 1
#define XGRID_XMU_COMPLETED 2
#define XGRID_XMU_FAILED 3

#define XGRID_XMU_PLAYERS 4
#define XGRID_XMU_SLOTS 2
#define XGRID_XMU_SLOT_A 0
#define XGRID_XMU_SLOT_B 1

#ifdef __cplusplus
}
#endif

#endif /* XGRID_CORE_ABI_H */
