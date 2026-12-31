/*
 * XGrid core data types.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core is a standalone process and exports no C entry points. Every host
 * operation enters through the command dispatcher (command/xgrid-command.h);
 * the loopback and HTTP transports decode their own framing and call it.
 * The types here describe the payloads a transport receives back: the
 * statistics snapshot and the feature status values. Their layout is a wire
 * contract for the control channel, so append fields and bump the matching
 * version instead of reordering.
 */

#ifndef XGRID_CORE_H
#define XGRID_CORE_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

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

/** Live input-recording/replay status returned by INPUT INFO. */
typedef struct XGridCoreInputInfo {
    uint32_t play_state;
    uint32_t record_active;
    uint64_t play_elapsed_ns;
    uint64_t play_frame;
    uint64_t play_offset_ns;
    uint64_t record_entries;
} XGridCoreInputInfo;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreInputInfo) == 40, "XGridCoreInputInfo layout");
#else
_Static_assert(sizeof(XGridCoreInputInfo) == 40, "XGridCoreInputInfo layout");
#endif

/** Hash of one presented core frame; returned by FRAME HASH. */
typedef struct XGridCoreFrameHash {
    uint64_t frame_count;
    uint32_t hash;
    uint32_t width;
    uint32_t height;
    uint32_t reserved;
} XGridCoreFrameHash;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreFrameHash) == 24, "XGridCoreFrameHash layout");
#else
_Static_assert(sizeof(XGridCoreFrameHash) == 24, "XGridCoreFrameHash layout");
#endif

/*
 * Statistics snapshot.
 *
 * The STATS command returns XGridCoreStatsEx in the result data. The layout is
 * negotiated by the caller's buffer size so new fields can be appended without
 * a new command.
 */
typedef struct XGridCoreStats {
    uint64_t frame_count;   /* guest flips since start */
    uint32_t frame_rate;    /* guest flips per second */
    uint32_t frame_time_us; /* last guest frame time in microseconds */
    uint32_t draw_calls;    /* last guest frame draw calls */
    uint32_t vram_bytes;    /* emulated VRAM size */
    uint32_t title_id;      /* running XBE title ID, 0 when unknown */
    uint32_t reserved;      /* zero */
    uint32_t audio_mode;    /* 0 none, 1 WASAPI shared, 2 WASAPI exclusive, 3 WASAPI silent, 4 SDL */
    uint32_t audio_buffer_frames;
    uint32_t audio_frequency;
    uint32_t audio_padding_frames;
    uint64_t audio_underruns;
} XGridCoreStats;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreStats) == 56, "XGridCoreStats wire layout");
#else
_Static_assert(sizeof(XGridCoreStats) == 56, "XGridCoreStats wire layout");
#endif

#define XGRID_CORE_STATS_EX_VERSION 11u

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
    uint32_t audio_mode;    /* 0 none, 1 WASAPI shared, 2 WASAPI exclusive, 3 WASAPI silent, 4 SDL */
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
    uint32_t shader_compile_us;     /* last GL shader/program compile */
    uint32_t pipeline_compile_us;   /* last Vulkan pipeline creation */
    uint32_t record_queue_depth;    /* frames waiting for the encode worker */
    uint32_t record_dropped_frames; /* frames dropped by a full queue */
    uint32_t audio_period_frames;   /* negotiated WASAPI engine period */
    uint32_t display_hz;            /* current monitor refresh, 0 when unknown */
    uint32_t reserved2;             /* zero */
    uint32_t present_mode;          /* 1 vsync, 2 mailbox, 3 immediate, 4 vrr */
    uint32_t hdr_mode;              /* 0 SDR, 1 HDR10, 2 scRGB */
    uint32_t shader_cache_hits;     /* shader binding cache hits */
    uint32_t shader_cache_misses;   /* shader binding cache misses (compiled) */
    uint32_t shader_cache_evictions;
    uint32_t pipeline_cache_hits;   /* Vulkan pipeline cache hits */
    uint32_t pipeline_cache_misses; /* Vulkan pipeline cache misses (created) */
    uint32_t pipeline_cache_evictions;
    int32_t frame_rate_limit;       /* -1 auto, 0 unlimited, 1..1000 cap */
    uint32_t effective_frame_rate_limit; /* resolved limit, 0 unlimited */
    uint64_t presented_frames;      /* presented frames counted since start */
    uint32_t presented_samples;     /* intervals in the rolling cadence window */
    uint32_t presented_p50_us;      /* presented-frame interval p50 */
    uint32_t presented_p95_us;      /* presented-frame interval p95 */
    uint32_t presented_p99_us;      /* presented-frame interval p99 */
    uint32_t presented_max_us;      /* longest presented-frame interval */
    uint32_t presented_mean_us;     /* mean presented-frame interval */
    uint32_t input_latency_samples; /* samples in the rolling input window */
    uint32_t input_latency_p50_us;  /* shell publish to controller poll p50 */
    uint32_t input_latency_p95_us;
    uint32_t input_latency_p99_us;
    uint32_t input_latency_max_us;
    uint32_t input_latency_last_us; /* latest input delivery sample */
} XGridCoreStatsEx;

#if defined(__cplusplus)
static_assert(sizeof(XGridCoreStatsEx) == 264, "XGridCoreStatsEx wire layout");
#else
_Static_assert(sizeof(XGridCoreStatsEx) == 264, "XGridCoreStatsEx wire layout");
#endif

/** Saturates a 64-bit counter for the 32-bit statistics wire fields. */
static inline uint32_t xgrid_stats_saturate_u32(uint64_t value)
{
    return value > UINT32_MAX ? UINT32_MAX : (uint32_t)value;
}

/*
 * Command-owned features.
 *
 * Playback, presentation, screenshots, recording/replay, input recording, save
 * states, disc changes, memory units, media probing and statistics all run
 * through the command dispatcher. Their request and result payloads are defined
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

#endif /* XGRID_CORE_H */
