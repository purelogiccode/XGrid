/*
 * XGrid core command protocol.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * One request type for every host operation. Transports (the loopback control
 * channel and the optional HTTP listener) decode their own framing into these
 * structs and call the dispatcher; no transport owns a command implementation.
 *
 * The numeric values are wire values. Add new commands at the end and never
 * renumber an existing one; a removed command keeps its number reserved.
 */

#ifndef XGRID_PROTOCOL_H
#define XGRID_PROTOCOL_H

#include <stdint.h>

/** Version of the request/response layout. Bump only for a breaking change. */
#define XGRID_PROTOCOL_VERSION 1u

/** Maximum integer arguments a request can carry. */
#define XGRID_COMMAND_MAX_ARGS 4u

/** Command identifiers. */
typedef enum XGridCommandId {
    /** Returns XGRID_PROTOCOL_VERSION in the result value. */
    XGRID_CMD_PING = 0,
    /** args[0]: non-zero to pause, zero to resume. */
    XGRID_CMD_PAUSE = 1,
    /** Runs one frame while paused. */
    XGRID_CMD_STEP = 2,
    /** Returns the speed multiplier. */
    XGRID_CMD_SPEED_GET = 3,
    /** args[0]: speed multiplier, 1..8. */
    XGRID_CMD_SPEED_SET = 4,
    /** Queues a screenshot of the running picture. */
    XGRID_CMD_SCREENSHOT = 5,
    /** Asks the machine to power off. */
    XGRID_CMD_STOP = 6,
    /** Returns XGridCoreStatsEx in the result data. */
    XGRID_CMD_STATS = 7,
    /** args[0]: statistics tick interval in milliseconds, 0 disables. */
    XGRID_CMD_STATS_SUBSCRIBE = 9,
    /** args[0]: last seen sequence; returns a JSON array in the result data. */
    XGRID_CMD_EVENTS = 8,
    /** Asks the main loop to refresh the snapshot list. */
    XGRID_CMD_SNAPSHOT_REFRESH = 10,
    /** Returns one of the XGRID_SNAPSHOT_* status values. */
    XGRID_CMD_SNAPSHOT_STATUS = 11,
    /** Returns the number of snapshots found by the last refresh. */
    XGRID_CMD_SNAPSHOT_COUNT = 12,
    /** Returns the last snapshot error text in the result text. */
    XGRID_CMD_SNAPSHOT_ERROR = 13,
    /** args[0]: snapshot index; returns the name in the result text. */
    XGRID_CMD_SNAPSHOT_NAME = 14,
    /** text: snapshot name. */
    XGRID_CMD_SNAPSHOT_SAVE = 15,
    /** text: snapshot name. */
    XGRID_CMD_SNAPSHOT_LOAD = 16,
    /** text: snapshot name. */
    XGRID_CMD_SNAPSHOT_DELETE = 17,
    /** args[0]: snapshot index; returns the VM-state size in bytes. */
    XGRID_CMD_SNAPSHOT_SIZE = 18,
    /** text: disc image path. */
    XGRID_CMD_DISC_LOAD = 20,
    /** Ejects the inserted disc. */
    XGRID_CMD_DISC_EJECT = 21,
    /** Returns one of the XGRID_DISC_* status values. */
    XGRID_CMD_DISC_STATUS = 22,
    /** Returns the last disc error text in the result text. */
    XGRID_CMD_DISC_ERROR = 23,
    /** Returns one of the XGRID_XMU_* status values. */
    XGRID_CMD_XMU_STATUS = 30,
    /** Returns the last memory-unit error text in the result text. */
    XGRID_CMD_XMU_ERROR = 31,
    /** args: player, slot; text: image path. */
    XGRID_CMD_XMU_ATTACH = 32,
    /** args: player, slot. */
    XGRID_CMD_XMU_DETACH = 33,
    /** args: player, slot; value is 1 when attached. */
    XGRID_CMD_XMU_ATTACHED = 34,
    /** args: player, slot; returns the path in the result text. */
    XGRID_CMD_XMU_PATH = 35,
    /** Returns the effective configuration as JSON in the result text. */
    XGRID_CMD_CONFIG_GET = 40,
    /** text: "key=value"; selects the command layer. */
    XGRID_CMD_CONFIG_SET = 41,
    /** text: key to clear, or NULL to clear every command-layer value. */
    XGRID_CMD_CONFIG_RESET = 42,
    /** args[0]: 0 toggles, 1 enters, 2 leaves the core game window fullscreen. */
    XGRID_CMD_WINDOW_FULLSCREEN = 50,
    /** args[0]: non-zero to use exclusive fullscreen for future fullscreen entries. */
    XGRID_CMD_WINDOW_EXCLUSIVE = 51,
    /** text: disc image or XBE path; returns the probe JSON in the result text. */
    XGRID_CMD_MEDIA_PROBE = 60,
    /**
     * text: disc or FATX memory-unit image path; args: up to four directory
     * entry indices from the previous listing; returns the browse JSON.
     */
    XGRID_CMD_MEDIA_BROWSE = 61,
    /** text: destination path; args: fps, quality. */
    XGRID_CMD_RECORD_START = 70,
    /** Stops and finalizes the live recording. */
    XGRID_CMD_RECORD_STOP = 71,
    /** value is 1 while a live recording is active. */
    XGRID_CMD_RECORD_STATUS = 72,
    /** Returns the last recording error in the result text. */
    XGRID_CMD_RECORD_ERROR = 73,
    /** Returns the container extension ("mp4" or "avi") in the result text. */
    XGRID_CMD_RECORD_EXTENSION = 74,
    /** Returns the active encoder name ("x264", "nvenc", ...) or "none". */
    XGRID_CMD_RECORD_ENCODER = 75,
    /** text: destination `.xgin` path. */
    XGRID_CMD_INPUT_RECORD_START = 80,
    /** Stops and finalizes input recording. */
    XGRID_CMD_INPUT_RECORD_STOP = 81,
    /** value is 1 while input recording is active. */
    XGRID_CMD_INPUT_RECORD_STATE = 82,
    /** text: `.xgin` path. */
    XGRID_CMD_INPUT_PLAY_START = 83,
    /** Stops input replay. */
    XGRID_CMD_INPUT_PLAY_STOP = 84,
    /** Returns XGridInputPlayState (0 idle, 1 playing, 2 finished). */
    XGRID_CMD_INPUT_PLAY_STATE = 85,
    /** Returns the last input recording/replay error in the result text. */
    XGRID_CMD_INPUT_ERROR = 86,
    /** Returns XGridCoreInputInfo in the result data. */
    XGRID_CMD_INPUT_INFO = 87,
    /**
     * text: base64 "playback path\nrecording path"; args: replay-until
     * relative guest frame, high word then low word. Replays the old
     * recording for that many frames and then records live input to the new
     * path.
     */
    XGRID_CMD_INPUT_RERECORD_START = 88,
    /**
     * text: base64 path; args: stop relative guest frame, high word then low
     * word. Replays the recording and pauses the machine when that frame is
     * reached.
     */
    XGRID_CMD_INPUT_PLAY_UNTIL = 89,
    /** Returns the guest RAM size in the result value. */
    XGRID_CMD_MEMORY_SIZE = 90,
    /** args: address, size; returns the bytes in the result data. */
    XGRID_CMD_MEMORY_READ = 91,
    /** args: address; text: base64 bytes. */
    XGRID_CMD_MEMORY_WRITE = 92,
    /** args: address, size; returns the FNV hash in the result value. */
    XGRID_CMD_MEMORY_HASH = 93,
    /** Returns XGridCoreFrameHash for the next presented core frame. */
    XGRID_CMD_FRAME_HASH = 94,
    /** args[0]: presentation filter id. */
    XGRID_CMD_PRESENT_FILTER = 100,
    /** args[0]: frame-rate limit: -1 auto, 0 unlimited, 1..1000 cap. */
    XGRID_CMD_PRESENT_FPS_LIMIT = 101,
    /** args[0]: non-zero for the frame-rate overlay. */
    XGRID_CMD_PRESENT_FPS_OVERLAY = 102,
    /** args[0]: non-zero for the diagnostics overlay. */
    XGRID_CMD_PRESENT_DIAGNOSTIC_OVERLAY = 103,
    /** args[0]: non-zero to drop missed presentation deadlines. */
    XGRID_CMD_PRESENT_FRAME_SKIP = 104,
    /** args: brightness, contrast, saturation, gamma. */
    XGRID_CMD_PRESENT_COLOR = 105,
    /** args: integer scale, overscan percent (-20..20). */
    XGRID_CMD_PRESENT_GEOMETRY = 106,
    /**
     * args[0]: XGridOverlayOption; args[1]: value. Changes one core-drawn
     * overlay option live. CONFIG SET accepts the same keys for bulk use.
     */
    XGRID_CMD_PRESENT_OVERLAY = 107,
    /** args[0]: non-zero to draw the core-side input display overlay. */
    XGRID_CMD_PRESENT_INPUT_OVERLAY = 108,
    /**
     * args[0]: 0 returns the active host backend name, 1 selects a backend
     * (text), 2 selects a device (text), 3 reopens the output endpoint,
     * 4 sets output volume (text 0..1). Value 1 means the request is stored
     * for the next launch because the running QEMU audio backend cannot be
     * replaced live.
     */
    XGRID_CMD_AUDIO = 110,
    /** Returns the core diagnostics snapshot as JSON in the result text. */
    XGRID_CMD_DIAGNOSTICS = 111,
    /** args[0]: non-zero for the core-drawn 5DO-style statistics overlay. */
    XGRID_CMD_PRESENT_STATS_OVERLAY = 112,
    /** args: left, right, top, bottom crop in console pixels. */
    XGRID_CMD_PRESENT_CROP = 113,
    /** args[0]: host anisotropy override (0, 2, 4, 8 or 16). */
    XGRID_CMD_PRESENT_ANISOTROPY = 114,
    /** args[0]: non-zero to enable presentation anti-aliasing. */
    XGRID_CMD_PRESENT_FXAA = 115,
    /** args[0]: downsampling target (0 off, 1, 2 or 4). */
    XGRID_CMD_PRESENT_DOWNSAMPLE = 116,
    /** text: preset path; NULL clears the command layer. */
    XGRID_CMD_PRESENT_PRESET = 117,
    /** text: "name=value;..." preset parameters; NULL clears the command layer. */
    XGRID_CMD_PRESENT_PRESET_PARAMS = 118,
    /**
     * args: aspect mode (0 auto, 1 native, 2 4:3, 3 16:9), fit mode
     * (0 scale, 1 center, 2 stretch). Applies the picture shape live.
     */
    XGRID_CMD_PRESENT_ASPECT = 119,
    /** Clears the scripted cheat list. */
    XGRID_CMD_CHEAT_CLEAR = 120,
    /** args: enabled, once; text: cheat name; returns the new index. */
    XGRID_CMD_CHEAT_ADD = 121,
    /**
     * args[0]: cheat index; text: one code line; returns base64 error text
     * (empty when the line compiled).
     */
    XGRID_CMD_CHEAT_LINE = 122,
    /** args: cheat index, enabled; toggles a compiled cheat. */
    XGRID_CMD_CHEAT_SET = 123,
    /** Upper bound; not a command. */
    XGRID_CMD__COUNT
} XGridCommandId;

/** Dispatcher status values. */
typedef enum XGridCommandStatus {
    XGRID_STATUS_OK = 0,
    XGRID_STATUS_BAD_VERSION = 1,
    XGRID_STATUS_UNKNOWN_COMMAND = 2,
    XGRID_STATUS_BAD_ARGUMENT = 3,
    XGRID_STATUS_NOT_RUNNING = 4,
    XGRID_STATUS_BUSY = 5,
    XGRID_STATUS_UNSUPPORTED = 6,
} XGridCommandStatus;

/**
 * Thread a command must run on.
 *
 * CALLER runs wherever the host called; MAIN runs on the core's main loop and
 * the dispatcher schedules it when the caller is another thread. Handlers that
 * already queue their work on the main loop stay CALLER.
 */
typedef enum XGridCommandThread {
    XGRID_THREAD_CALLER = 0,
    XGRID_THREAD_MAIN = 1,
} XGridCommandThread;

/** One host request. */
typedef struct XGridCommand {
    uint32_t version;
    uint32_t id;
    uint32_t argc;
    int32_t args[XGRID_COMMAND_MAX_ARGS];
    /**
     * Borrowed UTF-8 argument for commands that carry a path or a name, or
     * NULL. Transports decode it; it is never serialized as a pointer.
     */
    const char *text;
} XGridCommand;

/** Releases a result payload after the transport has copied it. */
typedef void (*XGridCommandResultRelease)(void *opaque);

/**
 * One command result.
 *
 * `data` and `text` are owned by the handler until the transport calls
 * xgrid_command_result_release(). A transport that needs to keep them must copy
 * them before releasing.
 */
typedef struct XGridCommandResult {
    int32_t status;
    int32_t value;
    /** Read-only payload such as a statistics snapshot. */
    const void *data;
    uint32_t size;
    /** Read-only UTF-8 string result such as a path or an error. */
    const char *text;
    /** Optional owner release, or NULL when the payload is static. */
    XGridCommandResultRelease release;
    void *release_opaque;
} XGridCommandResult;

#endif /* XGRID_PROTOCOL_H */
