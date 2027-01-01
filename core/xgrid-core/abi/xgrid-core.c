/*
 * XGrid core operations.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core is a standalone process. This file owns the state behind the
 * command handlers: playback queued on the main loop, save states, disc
 * changes, memory units, host audio, statistics and the guest-memory fast
 * path. Command handlers call the xgrid_internal_* functions directly; the
 * only host entry point is the command dispatcher used by the loopback and
 * HTTP transports.
 *
 * One process hosts one machine; the standalone run marks it live with
 * xgrid_internal_machine_started() and clears it on shutdown.
 */

#include "qemu/osdep.h"
#include "qemu/atomic.h"
#include "qemu/main-loop.h"
#include "qemu/thread.h"
#include "qemu/timer.h"
#include "block/aio.h"
#include "qapi/error.h"
#include "qapi/qapi-commands-block.h"
#include "system/runstate.h"
#include "ui/xemu-overlay.h"
#include "ui/xemu-run.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-snapshots.h"
#include "ui/xemu-vk-present.h"
#include "ui/xemu-window.h"
#include "hw/xbox/smbus.h"
#include "hw/xbox/nv2a/nv2a.h"
#include "hw/xbox/nv2a/debug.h"
#include "xemu-xbe.h"
#include "xgrid-core.h"
#include "../display/xgrid-display.h"
#include "../context/xgrid-context.h"
#include "xgrid-core-internal.h"
#include "../events/xgrid-events.h"
#include "../input/xgrid-input.h"
#include "../input/xgrid-input-record.h"
#include "../record/xgrid-record.h"
#include "../block/xgrid-folder-image.h"
#include "../block/xgrid-mods-runtime.h"
#include "../cheats/xgrid-cheat-runtime.h"
#include "../cheats/xgrid-cheats.h"
#include "../xmu/xgrid-xmu.h"
#ifdef CONFIG_AUDIO_WASAPI
#include "audio/wasapi.h"
#endif
#include "audio/audio_int.h"


typedef enum XGridSnapshotRequest {
    XGRID_SNAPSHOT_REQUEST_NONE = 0,
    XGRID_SNAPSHOT_REQUEST_SAVE,
    XGRID_SNAPSHOT_REQUEST_LOAD,
    XGRID_SNAPSHOT_REQUEST_DELETE,
    XGRID_SNAPSHOT_REQUEST_REFRESH,
} XGridSnapshotRequest;

typedef enum XGridXmuRequest {
    XGRID_XMU_REQUEST_NONE = 0,
    XGRID_XMU_REQUEST_ATTACH,
    XGRID_XMU_REQUEST_DETACH,
} XGridXmuRequest;

typedef enum XGridDiscRequest {
    XGRID_DISC_REQUEST_NONE = 0,
    XGRID_DISC_REQUEST_LOAD,
    XGRID_DISC_REQUEST_EJECT,
} XGridDiscRequest;

/*
 * State owned by the core context, not by this translation unit; the macros
 * below give the existing code a short name while every value is still owned
 * and destroyed by the context.
 */
typedef struct XGridCoreAbiState {
    bool running;
    int stats_interval_ms;
    gint64 stats_next_us;

    QemuMutex snapshot_mutex;
    bool snapshot_mutex_ready;
    XGridSnapshotRequest snapshot_request;
    char *snapshot_request_name;
    int snapshot_status;
    char snapshot_error[1024];
    char **snapshot_names;
    int64_t *snapshot_sizes;
    int snapshot_count;

    int paused;
    int vm_paused;
    int pause_pending;
    int step_pending;
    int step_armed;
    QEMUTimer *step_timer;

    QemuMutex xmu_mutex;
    bool xmu_mutex_ready;
    XGridXmuRequest xmu_request;
    int xmu_request_player;
    int xmu_request_slot;
    char *xmu_request_path;
    int xmu_status;
    char xmu_error[1024];

    QemuMutex disc_mutex;
    bool disc_mutex_ready;
    XGridDiscRequest disc_request;
    char *disc_request_path;
    int disc_status;
    char disc_error[1024];
} XGridCoreAbiState;

static XGridContext *xgrid_core_ensure_context_ex(char *error, size_t size);
static void xgrid_core_abi_destroy(void *opaque);
static void xgrid_core_display_frame(void *opaque);
static void xgrid_core_cancel_frame_timer(void);
static void xgrid_core_xmu_reset(void);
static XGridCoreAbiState *g_abi_state;

static XGridCoreAbiState *xgrid_core_abi_state(void)
{
    if (g_abi_state == NULL) {
        XGridContext *context = xgrid_core_ensure_context_ex(NULL, 0);
        if (context == NULL) {
            g_error("xgrid-core: the core context is unavailable");
        }
    }
    return g_abi_state;
}

#define g_running (xgrid_core_abi_state()->running)
#define g_stats_interval_ms (xgrid_core_abi_state()->stats_interval_ms)
#define g_stats_next_us (xgrid_core_abi_state()->stats_next_us)

#define g_snapshot_mutex (xgrid_core_abi_state()->snapshot_mutex)
#define g_snapshot_mutex_ready (xgrid_core_abi_state()->snapshot_mutex_ready)
#define g_snapshot_request (xgrid_core_abi_state()->snapshot_request)
#define g_snapshot_request_name (xgrid_core_abi_state()->snapshot_request_name)
#define g_snapshot_status (xgrid_core_abi_state()->snapshot_status)
#define g_snapshot_error (xgrid_core_abi_state()->snapshot_error)
#define g_snapshot_names (xgrid_core_abi_state()->snapshot_names)
#define g_snapshot_sizes (xgrid_core_abi_state()->snapshot_sizes)
#define g_snapshot_count (xgrid_core_abi_state()->snapshot_count)

#define g_paused (xgrid_core_abi_state()->paused)
#define g_vm_paused (xgrid_core_abi_state()->vm_paused)
#define g_pause_pending (xgrid_core_abi_state()->pause_pending)
#define g_step_pending (xgrid_core_abi_state()->step_pending)
#define g_step_armed (xgrid_core_abi_state()->step_armed)
#define g_step_timer (xgrid_core_abi_state()->step_timer)

#define g_xmu_mutex (xgrid_core_abi_state()->xmu_mutex)
#define g_xmu_mutex_ready (xgrid_core_abi_state()->xmu_mutex_ready)
#define g_xmu_request (xgrid_core_abi_state()->xmu_request)
#define g_xmu_request_player (xgrid_core_abi_state()->xmu_request_player)
#define g_xmu_request_slot (xgrid_core_abi_state()->xmu_request_slot)
#define g_xmu_request_path (xgrid_core_abi_state()->xmu_request_path)
#define g_xmu_status (xgrid_core_abi_state()->xmu_status)
#define g_xmu_error (xgrid_core_abi_state()->xmu_error)

#define g_disc_mutex (xgrid_core_abi_state()->disc_mutex)
#define g_disc_mutex_ready (xgrid_core_abi_state()->disc_mutex_ready)
#define g_disc_request (xgrid_core_abi_state()->disc_request)
#define g_disc_request_path (xgrid_core_abi_state()->disc_request_path)
#define g_disc_status (xgrid_core_abi_state()->disc_status)
#define g_disc_error (xgrid_core_abi_state()->disc_error)

static XGridContext *xgrid_core_ensure_context_ex(char *error, size_t size)
{
    XGridContext *context = xgrid_context_ensure(error, size);

    if (context == NULL) {
        return NULL;
    }

    if (xgrid_context_private(context) == NULL) {
        XGridCoreAbiState *state = g_malloc0(sizeof(*state));
        xgrid_context_set_private(context, state, xgrid_core_abi_destroy);
        g_abi_state = state;
    } else {
        g_abi_state = xgrid_context_private(context);
    }

    return context;
}

static void xgrid_core_abi_destroy(void *opaque)
{
    XGridCoreAbiState *state = opaque;

    if (state == NULL) {
        return;
    }

    if (state->snapshot_mutex_ready) {
        qemu_mutex_destroy(&state->snapshot_mutex);
    }
    if (state->xmu_mutex_ready) {
        qemu_mutex_destroy(&state->xmu_mutex);
    }
    if (state->disc_mutex_ready) {
        qemu_mutex_destroy(&state->disc_mutex);
    }

    g_free(state->snapshot_request_name);
    if (state->snapshot_names != NULL) {
        for (int i = 0; i < state->snapshot_count; i++) {
            g_free(state->snapshot_names[i]);
        }
        g_free(state->snapshot_names);
    }
    g_free(state->snapshot_sizes);
    g_free(state->xmu_request_path);
    g_free(state->disc_request_path);

    if (g_abi_state == state) {
        g_abi_state = NULL;
    }
    g_free(state);
}

void xgrid_internal_machine_started(void)
{
    /*
     * The standalone run owns the display loop, so this is the point where
     * the pause/step frame hook becomes live. The display and input sinks
     * themselves come from XGRID_DISPLAY_SHM and XGRID_INPUT_SHM.
     */
    xgrid_display_set_frame_callback(xgrid_core_display_frame, NULL);
    xgrid_cheats_reset();
    qatomic_set(&g_running, true);
}

void xgrid_internal_machine_stopped(void)
{
    qatomic_set(&g_running, false);
    xgrid_display_set_frame_callback(NULL, NULL);
    xgrid_cheats_reset();
    xgrid_core_xmu_reset();
}

/*
 * Save states.
 *
 * The request is queued from the shell's thread and runs as a bottom half on
 * the core's main loop: snapshot save/load touches the block layer (which
 * asserts it is on the main thread) and the snapshot thumbnail reads the
 * renderer's framebuffer, whose GL context lives on that same loop.
 */
static void xgrid_core_snapshot_lock(void)
{
    if (!g_snapshot_mutex_ready) {
        qemu_mutex_init(&g_snapshot_mutex);
        g_snapshot_mutex_ready = true;
    }
    qemu_mutex_lock(&g_snapshot_mutex);
}

static void xgrid_core_snapshot_unlock(void)
{
    qemu_mutex_unlock(&g_snapshot_mutex);
}

static void xgrid_core_snapshot_set_failed(const char *message, bool emit_event)
{
    const char *text =
        message != NULL && message[0] != '\0' ? message : "Snapshot failed";

    xgrid_core_snapshot_lock();
    g_snapshot_status = XGRID_SNAPSHOT_FAILED;
    snprintf(g_snapshot_error, sizeof(g_snapshot_error), "%s", text);
    g_snapshot_request = XGRID_SNAPSHOT_REQUEST_NONE;
    g_snapshot_request_name = NULL;
    xgrid_core_snapshot_unlock();

    /*
     * A list refresh can run before the block layer exposes the HDD; the
     * shell retries it and reports the final result from the status fields.
     * Do not turn every retry into an error event (and a bug report).
     */
    if (emit_event) {
        xgrid_event_emit_code(XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                              XGRID_EVENT_CODE_SNAPSHOT_MISMATCH, "snapshot",
                              XGRID_SNAPSHOT_FAILED, text);
    }
}

static void xgrid_core_snapshot_set_completed(void)
{
    xgrid_core_snapshot_lock();
    g_snapshot_status = XGRID_SNAPSHOT_COMPLETED;
    g_snapshot_error[0] = '\0';
    g_snapshot_request = XGRID_SNAPSHOT_REQUEST_NONE;
    g_snapshot_request_name = NULL;
    xgrid_core_snapshot_unlock();
}

static void xgrid_core_snapshot_free_names(void)
{
    if (g_snapshot_names != NULL) {
        for (int i = 0; i < g_snapshot_count; i++) {
            g_free(g_snapshot_names[i]);
        }
        g_free(g_snapshot_names);
        g_snapshot_names = NULL;
    }
    g_free(g_snapshot_sizes);
    g_snapshot_sizes = NULL;
    g_snapshot_count = 0;
}

/* Runs on the core's main loop, with the BQL held. */
static void xgrid_core_snapshot_run(void *opaque)
{
    assert(bql_locked());
    XGridSnapshotRequest request;
    char *name;
    Error *err = NULL;

    (void)opaque;

    xgrid_core_snapshot_lock();
    request = g_snapshot_request;
    name = g_snapshot_request_name;
    xgrid_core_snapshot_unlock();

    switch (request) {
    case XGRID_SNAPSHOT_REQUEST_SAVE:
        xemu_snapshots_save(name, &err);
        break;

    case XGRID_SNAPSHOT_REQUEST_LOAD: {
        /*
         * The reference stops the machine for the restore and only restarts it
         * when the load succeeded. A failed load must not leave the shell with
         * a frozen guest, so the machine is resumed here.
         *
         * A snapshot does not record the shell's pause intent. If the shell
         * asked for a pause, stop the machine before restoring and keep it
         * stopped afterwards; otherwise a snapshot saved while running would
         * resume underneath a paused shell and change RAM during TAS checks.
         */
        bool was_running = runstate_is_running();
        bool pause_requested = qatomic_read(&g_paused) != 0;

        if (pause_requested && was_running) {
            vm_stop(RUN_STATE_PAUSED);
        }

        xemu_snapshots_load(name, &err);

        if (pause_requested) {
            if (runstate_is_running()) {
                vm_stop(RUN_STATE_PAUSED);
            }
            xgrid_core_cancel_frame_timer();
            qatomic_set(&g_pause_pending, 0);
            qatomic_set(&g_step_armed, 0);
            qatomic_set(&g_step_pending, 0);
            qatomic_set(&g_vm_paused, 1);
        } else {
            if (!runstate_is_running() && (err == NULL || was_running)) {
                vm_start();
            }
            qatomic_set(&g_vm_paused, 0);
        }
        break;
    }

    case XGRID_SNAPSHOT_REQUEST_DELETE:
        xemu_snapshots_delete(name, &err);
        break;

    case XGRID_SNAPSHOT_REQUEST_REFRESH: {
        QEMUSnapshotInfo *info = NULL;
        int count = xemu_snapshots_list(&info, NULL, &err);
        if (!err && count >= 0) {
            char **names = count > 0 ? g_new0(char *, count) : NULL;
            int64_t *sizes = count > 0 ? g_new0(int64_t, count) : NULL;
            for (int i = 0; i < count; i++) {
                names[i] = g_strdup(info[i].name);
                sizes[i] = info[i].vm_state_size;
            }
            xgrid_core_snapshot_lock();
            xgrid_core_snapshot_free_names();
            g_snapshot_names = names;
            g_snapshot_sizes = sizes;
            g_snapshot_count = count;
            xgrid_core_snapshot_unlock();
        }
        break;
    }

    case XGRID_SNAPSHOT_REQUEST_NONE:
        break;
    }

    if (err != NULL) {
        char *message = g_strdup(error_get_pretty(err));
        error_free(err);
        xgrid_core_snapshot_set_failed(message,
                                       request != XGRID_SNAPSHOT_REQUEST_REFRESH);
        g_free(message);
    } else if (request != XGRID_SNAPSHOT_REQUEST_NONE) {
        xgrid_core_snapshot_set_completed();
    }

    g_free(name);
}

static int xgrid_core_snapshot_request_start(XGridSnapshotRequest request,
                                             const char *name)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }
    if (qemu_get_aio_context() == NULL) {
        /* The core thread has not set up its main loop yet; retry later. */
        return -1;
    }
    if (request != XGRID_SNAPSHOT_REQUEST_REFRESH &&
        (name == NULL || name[0] == '\0')) {
        return -2;
    }
    if (name != NULL && strlen(name) > 255) {
        return -2;
    }

    xgrid_core_snapshot_lock();
    if (g_snapshot_request != XGRID_SNAPSHOT_REQUEST_NONE) {
        xgrid_core_snapshot_unlock();
        return -3;
    }

    g_snapshot_request = request;
    g_snapshot_request_name = name != NULL ? g_strdup(name) : NULL;
    g_snapshot_status = XGRID_SNAPSHOT_PENDING;
    g_snapshot_error[0] = '\0';
    xgrid_core_snapshot_unlock();

    aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_core_snapshot_run,
                            NULL);
    return 0;
}

/*
 * Playback control.
 *
 * Pause, resume and frame step change the machine's run state, which needs
 * the BQL, so they are queued as bottom halves on the core's main loop like
 * the snapshot requests.
 *
 * A pause lands on a frame boundary: the machine keeps running until the
 * display path publishes the next frame, then stops there. A step resumes
 * from that boundary and stops the same way after the next frame. A timer
 * covers a launch where no frame is published (the display sink is off, or
 * the window is gone).
 *
 * g_paused is the shell's intent; g_vm_paused is what the core applied. A
 * snapshot load stops the machine for the restore and a step runs it for one
 * frame, so neither may be mistaken for the shell's pause.
 */
#define XGRID_FRAME_TIMEOUT_MS 50

static void xgrid_core_stop_on_timeout(void *opaque);

static void xgrid_core_cancel_frame_timer(void)
{
    if (g_step_timer != NULL) {
        timer_del(g_step_timer);
    }
}

static void xgrid_core_arm_frame_timer(void)
{
    if (g_step_timer == NULL) {
        g_step_timer = timer_new_ms(QEMU_CLOCK_REALTIME,
                                    xgrid_core_stop_on_timeout, NULL);
    }
    timer_mod(g_step_timer,
              qemu_clock_get_ms(QEMU_CLOCK_REALTIME) + XGRID_FRAME_TIMEOUT_MS);
}

static void xgrid_core_mark_stopped(void)
{
    if (runstate_is_running()) {
        vm_stop(RUN_STATE_PAUSED);
    }
    qatomic_set(&g_vm_paused, 1);
}

/* Runs on the main loop after the frame that ends a pause request. */
static void xgrid_core_stop_for_pause(void *opaque)
{
    (void)opaque;
    xgrid_core_cancel_frame_timer();
    if (qatomic_read(&g_paused) && !qatomic_read(&g_vm_paused)) {
        xgrid_core_mark_stopped();
    }
}

/* Runs on the main loop after the frame that ends a step. */
static void xgrid_core_stop_for_step(void *opaque)
{
    (void)opaque;
    xgrid_core_cancel_frame_timer();
    qatomic_set(&g_step_pending, 0);
    if (qatomic_read(&g_paused) && !qatomic_read(&g_vm_paused)) {
        xgrid_core_mark_stopped();
    }
}

/*
 * Runs on the main loop when the frame never arrived (no display sink, so the
 * core renders into its own window and publishes nothing). A timer may not
 * delete itself, so this only updates the flags.
 */
static void xgrid_core_stop_on_timeout(void *opaque)
{
    (void)opaque;

    qatomic_set(&g_pause_pending, 0);
    qatomic_set(&g_step_armed, 0);
    qatomic_set(&g_step_pending, 0);
    if (qatomic_read(&g_paused)) {
        xgrid_core_mark_stopped();
    }
}

/* Runs on the display path, possibly on the vblank thread. */
static void xgrid_core_display_frame(void *opaque)
{
    AioContext *context;

    (void)opaque;

    context = qemu_get_aio_context();
    if (context == NULL) {
        return;
    }

    if (qatomic_xchg(&g_pause_pending, 0)) {
        aio_bh_schedule_oneshot(context, xgrid_core_stop_for_pause, NULL);
    } else if (qatomic_xchg(&g_step_armed, 0)) {
        aio_bh_schedule_oneshot(context, xgrid_core_stop_for_step, NULL);
    }
    xgrid_cheat_runtime_tick();
}

static void xgrid_core_apply_pause(void *opaque)
{
    (void)opaque;

    /* A pause or resume cancels any frame wait that is still running. */
    xgrid_core_cancel_frame_timer();
    qatomic_set(&g_pause_pending, 0);
    qatomic_set(&g_step_armed, 0);
    qatomic_set(&g_step_pending, 0);

    if (qatomic_read(&g_paused)) {
        /*
         * Reconcile with the QEMU run state instead of trusting g_vm_paused
         * alone: a snapshot restore or a failed step can resume the VM while
         * the recorded pause flag still says it is stopped.
         */
        if (qatomic_read(&g_vm_paused) && !runstate_is_running()) {
            return;
        }

        if (xgrid_display_enabled() && runstate_is_running()) {
            /* Stop on the next frame boundary the display path publishes. */
            xgrid_core_arm_frame_timer();
            qatomic_set(&g_pause_pending, 1);
        } else {
            xgrid_core_mark_stopped();
        }
    } else {
        qatomic_set(&g_vm_paused, 0);
        if (!runstate_is_running()) {
            vm_start();
        }
    }
}

static void xgrid_core_start_step(void *opaque)
{
    (void)opaque;

    if (!qatomic_read(&g_paused) || !qatomic_read(&g_vm_paused)) {
        qatomic_set(&g_step_pending, 0);
        return;
    }

    xgrid_core_arm_frame_timer();
    qatomic_set(&g_step_armed, 1);
    qatomic_set(&g_vm_paused, 0);
    vm_start();
}

/*
 * Memory units.
 *
 * Attaching or detaching a card creates or removes a usb-storage device on a
 * controller expansion slot. That is a main-loop operation, so the request is
 * queued from the shell's thread and runs as a bottom half like a disc change.
 */
static void xgrid_core_xmu_lock(void)
{
    if (!g_xmu_mutex_ready) {
        qemu_mutex_init(&g_xmu_mutex);
        g_xmu_mutex_ready = true;
    }
    qemu_mutex_lock(&g_xmu_mutex);
}

static void xgrid_core_xmu_unlock(void)
{
    qemu_mutex_unlock(&g_xmu_mutex);
}

/* Runs on the core's main loop, with the BQL held. */
static void xgrid_core_xmu_run(void *opaque)
{
    XGridXmuRequest request;
    char *path;
    char error[1024] = "";
    int player;
    int slot;
    bool ok = false;

    (void)opaque;

    xgrid_core_xmu_lock();
    request = g_xmu_request;
    player = g_xmu_request_player;
    slot = g_xmu_request_slot;
    path = g_xmu_request_path;
    g_xmu_request = XGRID_XMU_REQUEST_NONE;
    g_xmu_request_path = NULL;
    xgrid_core_xmu_unlock();

    switch (request) {
    case XGRID_XMU_REQUEST_ATTACH:
        ok = xgrid_xmu_attach(player, slot, path, error, sizeof(error));
        break;

    case XGRID_XMU_REQUEST_DETACH:
        ok = xgrid_xmu_detach(player, slot, error, sizeof(error));
        break;

    case XGRID_XMU_REQUEST_NONE:
        break;
    }

    xgrid_core_xmu_lock();
    g_xmu_status = ok ? XGRID_XMU_COMPLETED : XGRID_XMU_FAILED;
    snprintf(g_xmu_error, sizeof(g_xmu_error), "%s",
             ok ? "" : error[0] != '\0' ? error : "Memory-card request failed.");
    xgrid_core_xmu_unlock();

    g_free(path);
}

static int xgrid_core_xmu_request_start(XGridXmuRequest request, int player,
                                        int slot, const char *path)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }
    if (qemu_get_aio_context() == NULL) {
        /* The core thread has not set up its main loop yet; retry later. */
        return -1;
    }
    if (player < 0 || player >= XGRID_XMU_PLAYERS ||
        slot < 0 || slot >= XGRID_XMU_SLOTS) {
        return -2;
    }
    if (request == XGRID_XMU_REQUEST_ATTACH &&
        (path == NULL || path[0] == '\0' || strlen(path) > 4095)) {
        return -2;
    }
    if (request == XGRID_XMU_REQUEST_ATTACH &&
        qemu_access(path, R_OK | W_OK) != 0) {
        return -2;
    }

    xgrid_core_xmu_lock();
    if (g_xmu_request != XGRID_XMU_REQUEST_NONE) {
        xgrid_core_xmu_unlock();
        return -3;
    }

    g_xmu_request = request;
    g_xmu_request_player = player;
    g_xmu_request_slot = slot;
    g_xmu_request_path = path != NULL ? g_strdup(path) : NULL;
    g_xmu_status = XGRID_XMU_PENDING;
    g_xmu_error[0] = '\0';
    xgrid_core_xmu_unlock();

    aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_core_xmu_run, NULL);
    return 0;
}

static void xgrid_core_xmu_reset(void)
{
    char *path;

    xgrid_core_xmu_lock();
    g_xmu_request = XGRID_XMU_REQUEST_NONE;
    path = g_xmu_request_path;
    g_xmu_request_path = NULL;
    g_xmu_status = XGRID_XMU_IDLE;
    g_xmu_error[0] = '\0';
    xgrid_core_xmu_unlock();

    g_free(path);
    xgrid_xmu_reset();
}

/*
 * Disc change.
 *
 * The request slot accepts one operation at a time and runs as a bottom half
 * on the core's main loop, where the block layer expects it. The medium format
 * follows the file extension: a CHD or ZArchive needs the XGrid block driver,
 * while ISO/XISO images are raw.
 */
static void xgrid_core_disc_lock(void)
{
    if (!g_disc_mutex_ready) {
        qemu_mutex_init(&g_disc_mutex);
        g_disc_mutex_ready = true;
    }
    qemu_mutex_lock(&g_disc_mutex);
}

static void xgrid_core_disc_unlock(void)
{
    qemu_mutex_unlock(&g_disc_mutex);
}

static void xgrid_core_disc_set_failed(const char *message)
{
    const char *text =
        message != NULL && message[0] != '\0' ? message : "Disc change failed";

    xgrid_core_disc_lock();
    g_disc_status = XGRID_DISC_FAILED;
    snprintf(g_disc_error, sizeof(g_disc_error), "%s", text);
    xgrid_core_disc_unlock();

    xgrid_event_emit_code(XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                          XGRID_EVENT_CODE_DISC_INVALID, "disc",
                          XGRID_DISC_FAILED, text);
}

static const char *xgrid_core_disc_format(const char *path)
{
    size_t length = strlen(path);

    if (length > 4 && g_ascii_strcasecmp(path + length - 4, ".chd") == 0) {
        return "xgridchd";
    }
    if (length > 4 && g_ascii_strcasecmp(path + length - 4, ".zar") == 0) {
        return "xgridzar";
    }
    if (length > 4 && g_ascii_strcasecmp(path + length - 4, ".iso") == 0) {
        return "xgridiso";
    }
    if (length > 5 && g_ascii_strcasecmp(path + length - 5, ".xiso") == 0) {
        return "xgridiso";
    }
    if (length > 4 && g_ascii_strcasecmp(path + length - 4, ".cci") == 0) {
        return "xgridcci";
    }

    return "raw";
}

static void xgrid_core_disc_change(const char *path, Error **errp)
{
    Error *err = NULL;
    char folder_xbe[4096];
    const char *medium = path;
    const char *format;

    if (xgrid_folder_resolve_default_xbe(path, folder_xbe,
                                         sizeof(folder_xbe))) {
        medium = folder_xbe;
        format = "xgridfolder";
    } else {
        format = xgrid_core_disc_format(path);
    }

    /* The tray cycle makes Xbox software notice the new medium. */
    xbox_smc_eject_button();
    xemu_settings_set_string(&g_config.sys.files.dvd_path, "");

    qmp_blockdev_change_medium("ide0-cd1", NULL, medium, format, false, false,
                               false, 0, &err);
    if (err != NULL) {
        error_propagate(errp, err);
    } else {
        xemu_settings_set_string(&g_config.sys.files.dvd_path, path);
        xgrid_mods_runtime_refresh(path);
    }

    xbox_smc_update_tray_state();
}

static void xgrid_core_disc_eject_medium(Error **errp)
{
    Error *err = NULL;

    xbox_smc_eject_button();
    xemu_settings_set_string(&g_config.sys.files.dvd_path, "");

    qmp_eject("ide0-cd1", NULL, true, false, &err);
    if (err != NULL) {
        error_propagate(errp, err);
    } else {
        xgrid_mods_runtime_refresh(NULL);
    }

    xbox_smc_update_tray_state();
}

/* Runs on the core's main loop, with the BQL held. */
static void xgrid_core_disc_run(void *opaque)
{
    assert(bql_locked());
    XGridDiscRequest request;
    char *path;
    Error *err = NULL;

    (void)opaque;

    xgrid_core_disc_lock();
    request = g_disc_request;
    path = g_disc_request_path;
    g_disc_request = XGRID_DISC_REQUEST_NONE;
    g_disc_request_path = NULL;
    xgrid_core_disc_unlock();

    switch (request) {
    case XGRID_DISC_REQUEST_LOAD:
        xgrid_core_disc_change(path, &err);
        break;

    case XGRID_DISC_REQUEST_EJECT:
        xgrid_core_disc_eject_medium(&err);
        break;

    case XGRID_DISC_REQUEST_NONE:
        break;
    }

    if (err != NULL) {
        char *message = g_strdup(error_get_pretty(err));
        error_free(err);
        xgrid_core_disc_set_failed(message);
        g_free(message);
    } else if (request != XGRID_DISC_REQUEST_NONE) {
        xgrid_core_disc_lock();
        g_disc_status = XGRID_DISC_COMPLETED;
        g_disc_error[0] = '\0';
        xgrid_core_disc_unlock();
    }

    g_free(path);
}

static int xgrid_core_disc_request_start(XGridDiscRequest request,
                                         const char *path)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }
    if (qemu_get_aio_context() == NULL) {
        /* The core thread has not set up its main loop yet; retry later. */
        return -1;
    }
    if (request == XGRID_DISC_REQUEST_LOAD && path == NULL) {
        return -2;
    }
    if (path != NULL && (path[0] == '\0' || strlen(path) > 4095)) {
        return -2;
    }

    xgrid_core_disc_lock();
    if (g_disc_request != XGRID_DISC_REQUEST_NONE) {
        xgrid_core_disc_unlock();
        return -3;
    }

    g_disc_request = request;
    g_disc_request_path = path != NULL ? g_strdup(path) : NULL;
    g_disc_status = XGRID_DISC_PENDING;
    g_disc_error[0] = '\0';
    xgrid_core_disc_unlock();

    aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_core_disc_run, NULL);
    return 0;
}

/** Selects the core-side presentation filter (see XGridPresentFilter). */
int xgrid_internal_set_present_filter(int filter)
{
    return xgrid_present_set_filter(filter);
}

/** Turns the core-drawn frame-rate overlay on or off. */
void xgrid_internal_set_fps_overlay(int enabled)
{
    xgrid_present_set_overlay(enabled != 0);
}

/** Turns the core-drawn diagnostics overlay on or off. */
void xgrid_internal_set_diagnostic_overlay(int enabled)
{
    xgrid_present_set_diagnostic_overlay(enabled != 0);
}

/** Turns the core-drawn input display overlay on or off. */
void xgrid_internal_set_input_overlay(int enabled)
{
    xgrid_present_set_input_overlay(enabled != 0);
}

/** Turns the core-drawn 5DO-style statistics overlay on or off. */
void xgrid_internal_set_stats_overlay(int enabled)
{
    xgrid_present_set_stats_overlay(enabled != 0);
}

/** Caps presented frames per second (-1 auto, 0 unlimited, 1..1000 cap). */
int xgrid_internal_set_fps_limit(int fps)
{
    return xgrid_present_set_frame_limit(fps);
}

/** Enables or disables dropping missed presentation deadlines. */
void xgrid_internal_set_frame_skip(int enabled)
{
    xgrid_present_set_frame_skip(enabled != 0);
}

/** Selects the final-blit colour adjustments. */
int xgrid_internal_set_color_adjust(int brightness, int contrast,
                                    int saturation, int gamma)
{
    return xgrid_present_set_color(brightness, contrast, saturation, gamma);
}

/** Selects integer scaling and overscan. */
int xgrid_internal_set_geometry(int integer_scale, int overscan)
{
    return xgrid_present_set_geometry(integer_scale, overscan);
}

/** Applies the aspect-ratio and fit-mode selection to the running presenter. */
int xgrid_internal_present_aspect(int aspect, int fit)
{
    int aspect_value;
    int fit_value;

    switch (aspect) {
    case 0:
        aspect_value = CONFIG_DISPLAY_UI_ASPECT_RATIO_AUTO;
        break;
    case 1:
        aspect_value = CONFIG_DISPLAY_UI_ASPECT_RATIO_NATIVE;
        break;
    case 2:
        aspect_value = CONFIG_DISPLAY_UI_ASPECT_RATIO_4X3;
        break;
    case 3:
        aspect_value = CONFIG_DISPLAY_UI_ASPECT_RATIO_16X9;
        break;
    default:
        return -2;
    }

    switch (fit) {
    case 0:
        fit_value = CONFIG_DISPLAY_UI_FIT_SCALE;
        break;
    case 1:
        fit_value = CONFIG_DISPLAY_UI_FIT_CENTER;
        break;
    case 2:
        fit_value = CONFIG_DISPLAY_UI_FIT_STRETCH;
        break;
    default:
        return -2;
    }

    __atomic_store(&g_config.display.ui.aspect_ratio, &aspect_value,
                   __ATOMIC_RELAXED);
    __atomic_store(&g_config.display.ui.fit, &fit_value, __ATOMIC_RELAXED);
    return 0;
}

/** Selects per-edge picture cropping in console pixels. */
int xgrid_internal_set_crop(int left, int right, int top, int bottom)
{
    return xgrid_present_set_crop(left, right, top, bottom);
}

/** Selects host-forced anisotropic filtering. */
int xgrid_internal_set_anisotropy(int anisotropy)
{
    return xgrid_present_set_anisotropy(anisotropy);
}

/** Enables or disables presentation anti-aliasing. */
void xgrid_internal_set_fxaa(int enabled)
{
    xgrid_present_set_fxaa(enabled != 0);
}

/** Selects the downsampling target. */
int xgrid_internal_set_downsample(int factor)
{
    return xgrid_present_set_downsample(factor);
}

/** Selects or clears the Vulkan shader preset path. */
int xgrid_internal_set_present_preset(const char *path)
{
    return xgrid_present_set_preset(path);
}

/** Selects or clears the Vulkan shader preset parameters. */
int xgrid_internal_set_present_preset_params(const char *params)
{
    return xgrid_present_set_preset_params(params);
}

/** Selects one core-drawn overlay option. */
int xgrid_internal_set_overlay_option(int option, int value)
{
    return xgrid_present_set_overlay_option(option, value);
}

/** Queues a screenshot of the running picture. */
int xgrid_internal_request_screenshot(void)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }
    xemu_request_screenshot();
    return 0;
}

const char *xgrid_internal_record_extension(void)
{
    return xgrid_record_file_extension();
}

int xgrid_internal_record_start(const char *path, int fps, int quality,
                                int encoder)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    if (fps < 1 || fps > 120 || quality < 1 || quality > 100 ||
        encoder < XGRID_RECORD_ENCODER_AUTO ||
        encoder > XGRID_RECORD_ENCODER_AV1) {
        return -2;
    }

    return xgrid_record_start_with_encoder(
               path, fps, quality, (XGridRecordEncoderPreference)encoder) ?
               0 :
               -1;
}

const char *xgrid_internal_record_encoder(void)
{
    return xgrid_record_encoder_name();
}

void xgrid_internal_record_stop(void)
{
    xgrid_record_stop();
}

int xgrid_internal_record_is_active(void)
{
    return xgrid_record_is_active() ? 1 : 0;
}

const char *xgrid_internal_record_error(void)
{
    return xgrid_record_last_error();
}

int xgrid_internal_cheat_clear(void)
{
    xgrid_cheats_reset();
    return 0;
}

int xgrid_internal_cheat_add(int enabled, int once, const char *name)
{
    return xgrid_cheat_add(name, enabled != 0, once != 0);
}

int xgrid_internal_cheat_line(int index, const char *line, char *error,
                              size_t error_size)
{
    return xgrid_cheat_add_line(index, line, error, error_size) ? 0 : -2;
}

int xgrid_internal_cheat_set(int index, int enabled)
{
    if (index < 0 || index >= xgrid_cheat_count()) {
        return -2;
    }
    xgrid_cheat_set_enabled(index, enabled != 0);
    return 0;
}

static uint32_t xgrid_core_title_id(void)
{
    struct xbe *xbe = xemu_get_xbe_info();

    return xbe != NULL && xbe->cert != NULL ? xbe->cert->m_titleid : 0;
}

int xgrid_internal_input_record_start(const char *path)
{
    if (path == NULL || path[0] == '\0' || !qatomic_read(&g_running)) {
        return -1;
    }
    if (xgrid_input_record_active() ||
        xgrid_input_play_state() != XGRID_CORE_INPUT_PLAY_IDLE) {
        return -2;
    }

    return xgrid_input_record_start(path, xgrid_core_title_id()) ? 0 : -3;
}

void xgrid_internal_input_record_stop(void)
{
    xgrid_input_record_stop();
}

int xgrid_internal_input_record_state(void)
{
    return xgrid_input_record_active() ? 1 : 0;
}

int xgrid_internal_input_play_start(const char *path)
{
    if (path == NULL || path[0] == '\0' || !qatomic_read(&g_running)) {
        return -1;
    }
    if (xgrid_input_record_active() ||
        xgrid_input_play_state() != XGRID_CORE_INPUT_PLAY_IDLE) {
        return -2;
    }

    return xgrid_input_play_start(path, xgrid_core_title_id()) ? 0 : -3;
}

void xgrid_internal_input_play_stop(void)
{
    xgrid_input_play_stop();
}

int xgrid_internal_input_play_state(void)
{
    return xgrid_input_play_state();
}

int xgrid_internal_input_rerecord_start(const char *old_path,
                                        const char *new_path,
                                        uint64_t target_frame)
{
    if (old_path == NULL || old_path[0] == '\0' || new_path == NULL ||
        new_path[0] == '\0' || !qatomic_read(&g_running)) {
        return -1;
    }
    if (xgrid_input_record_active() ||
        xgrid_input_play_state() != XGRID_CORE_INPUT_PLAY_IDLE) {
        return -2;
    }

    return xgrid_input_rerecord_start(old_path, new_path, target_frame,
                                      xgrid_core_title_id())
               ? 0
               : -3;
}

int xgrid_internal_input_play_until(const char *path,
                                    uint64_t stop_frame)
{
    if (path == NULL || path[0] == '\0' || !qatomic_read(&g_running)) {
        return -1;
    }
    if (xgrid_input_record_active() ||
        xgrid_input_play_state() != XGRID_CORE_INPUT_PLAY_IDLE) {
        return -2;
    }

    return xgrid_input_play_until(path, xgrid_core_title_id(), stop_frame)
               ? 0
               : -3;
}

int xgrid_internal_input_info(XGridCoreInputInfo *info)
{
    if (info == NULL) {
        return -1;
    }

    memset(info, 0, sizeof(*info));
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    info->play_state = (uint32_t)xgrid_input_play_state();
    info->record_active = xgrid_input_record_active() ? 1u : 0u;
    info->play_elapsed_ns = xgrid_input_play_elapsed();
    info->play_frame = xgrid_input_play_frame();
    info->play_offset_ns = xgrid_input_play_offset();
    info->record_entries = xgrid_input_record_entries();
    return 0;
}

const char *xgrid_internal_input_error(void)
{
    return xgrid_input_record_error();
}

int xgrid_internal_stats_subscribe(int interval_ms)
{
    if (interval_ms < 0 || interval_ms > 60000) {
        return -1;
    }

    qatomic_set(&g_stats_interval_ms, interval_ms);
    qatomic_set(&g_stats_next_us,
                g_get_monotonic_time() + (gint64)interval_ms * 1000);
    return 0;
}

void xgrid_internal_stats_tick(void)
{
    int interval = qatomic_read(&g_stats_interval_ms);
    gint64 now;
    gint64 next;

    if (!qatomic_read(&g_running)) {
        return;
    }

    /*
     * The render loop runs even when the guest does not poll its
     * controllers, so this is the periodic tick that closes a bounded replay
     * and switches a rerecord from replay to recording at the cut point.
     */
    xgrid_input_rerecord_tick();

    if (interval <= 0) {
        return;
    }

    now = g_get_monotonic_time();
    next = qatomic_read(&g_stats_next_us);
    if (now < next) {
        return;
    }

    qatomic_set(&g_stats_next_us, now + (gint64)interval * 1000);
    xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_INFO,
                          XGRID_EVENT_CODE_STATS_TICK, "stats", interval,
                          "stats tick");
}

int xgrid_internal_get_stats(XGridCoreStats *stats)
{
    struct xbe *xbe;
    unsigned int history;

    if (stats == NULL) {
        return -1;
    }

    memset(stats, 0, sizeof(*stats));
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    history = (g_nv2a_stats.frame_ptr + NV2A_PROF_NUM_FRAMES - 1) %
              NV2A_PROF_NUM_FRAMES;
    stats->frame_count = qatomic_read(&g_nv2a_stats.frame_count);
    stats->frame_rate = qatomic_read(&g_nv2a_stats.increment_fps);
    stats->frame_time_us = (uint32_t)MAX(
        0, g_nv2a_stats.frame_history[history].frame_us > 0
               ? g_nv2a_stats.frame_history[history].frame_us
               : g_nv2a_stats.frame_history[history].mspf_us > 0
                     ? g_nv2a_stats.frame_history[history].mspf_us
                     : g_nv2a_stats.frame_history[history].mspf * 1000);
    stats->draw_calls = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_DRAW_ARRAYS));
    stats->vram_bytes = nv2a_get_vram_size();

    xbe = xemu_get_xbe_info();
    if (xbe != NULL && xbe->cert != NULL) {
        stats->title_id = xbe->cert->m_titleid;
    }

#ifdef CONFIG_AUDIO_WASAPI
    WasapiAudioStats audio;
    if (wasapi_audio_get_stats(&audio) && audio.active) {
        stats->audio_mode = audio.mode;
        stats->audio_buffer_frames = audio.buffer_frames;
        stats->audio_frequency = audio.frequency;
        stats->audio_padding_frames = audio.padding_frames;
        stats->audio_underruns = audio.underruns;
    }
#endif

    return 0;
}

static int xgrid_stats_compare_u32(const void *left, const void *right)
{
    uint32_t a = *(const uint32_t *)left;
    uint32_t b = *(const uint32_t *)right;

    return (a > b) - (a < b);
}

static void xgrid_stats_frame_percentiles(XGridCoreStatsEx *stats)
{
    uint32_t values[NV2A_PROF_NUM_FRAMES];
    unsigned int ptr = qatomic_read(&g_nv2a_stats.frame_ptr);
    unsigned int count = 0;

    for (unsigned int i = 0; i < NV2A_PROF_NUM_FRAMES; i++) {
        unsigned int index =
            (ptr + NV2A_PROF_NUM_FRAMES - 1 - i) % NV2A_PROF_NUM_FRAMES;
        int frame_us = g_nv2a_stats.frame_history[index].frame_us;

        if (frame_us <= 0) {
            frame_us = g_nv2a_stats.frame_history[index].mspf_us;
        }
        if (frame_us <= 0) {
            frame_us = MAX(0, g_nv2a_stats.frame_history[index].mspf) * 1000;
        }
        if (frame_us > 0) {
            values[count++] = (uint32_t)frame_us;
        }
    }

    if (count == 0) {
        return;
    }

    qsort(values, count, sizeof(values[0]), xgrid_stats_compare_u32);

    stats->frame_time_p50_us = values[(count - 1) * 50 / 100];
    stats->frame_time_p95_us = values[(count - 1) * 95 / 100];
    stats->frame_time_p99_us = values[(count - 1) * 99 / 100];
    stats->frame_time_max_us = values[count - 1];
    stats->one_percent_low_fps = stats->frame_time_p99_us > 0
                                     ? (1000000u + stats->frame_time_p99_us / 2) /
                                           stats->frame_time_p99_us
                                     : 0;
}

int xgrid_internal_get_stats_ex(XGridCoreStatsEx *stats,
                                              uint32_t size)
{
    XGridCoreStats base;
    unsigned int filled;
    uint64_t late_count = 0;
    uint32_t late_max_us = 0;
    uint32_t capture_us = 0;
    uint32_t readback_us = 0;
    uint32_t encode_us = 0;
    uint32_t present_mode = 0;
    uint32_t hdr_mode = 0;
    XemuOverlayCadence cadence;
    double refresh_hz;

    if (stats == NULL) {
        return -3;
    }
    if (size < sizeof(XGridCoreStatsEx)) {
        return -2;
    }
    if (xgrid_internal_get_stats(&base) != 0) {
        return -1;
    }

    filled = MIN(size, (uint32_t)sizeof(*stats));
    memset(stats, 0, filled);
    stats->struct_size = filled;
    stats->version = XGRID_CORE_STATS_EX_VERSION;
    stats->frame_count = base.frame_count;
    stats->frame_rate = base.frame_rate;
    stats->frame_time_us = base.frame_time_us;
    stats->draw_calls = base.draw_calls;
    stats->vram_bytes = base.vram_bytes;
    stats->title_id = base.title_id;
    stats->audio_mode = base.audio_mode;
    stats->audio_buffer_frames = base.audio_buffer_frames;
    stats->audio_frequency = base.audio_frequency;
    stats->audio_padding_frames = base.audio_padding_frames;
    stats->audio_underruns = base.audio_underruns;

    refresh_hz = xemu_get_window_refresh_hz();
    if (refresh_hz > 0.0) {
        stats->display_hz = (uint32_t)(refresh_hz + 0.5);
    }
    if (xemu_vk_present_get_modes(&present_mode, &hdr_mode)) {
        stats->present_mode = present_mode;
        stats->hdr_mode = hdr_mode;
    }

    xgrid_stats_frame_percentiles(stats);
    xgrid_present_get_late(&late_count, &late_max_us);
    stats->present_late_count = xgrid_stats_saturate_u32(late_count);
    stats->present_late_max_us = late_max_us;
    stats->frame_rate_limit = xgrid_present_frame_limit();
    stats->effective_frame_rate_limit = (uint32_t)
        xgrid_present_resolve_frame_limit(stats->frame_rate_limit,
                                          refresh_hz);

    xemu_overlay_present_cadence(&cadence);
    stats->presented_frames = cadence.frames;
    stats->presented_samples = cadence.samples;
    stats->presented_p50_us = cadence.p50_us;
    stats->presented_p95_us = cadence.p95_us;
    stats->presented_p99_us = cadence.p99_us;
    stats->presented_max_us = cadence.max_us;
    stats->presented_mean_us = cadence.mean_us;

    XGridInputLatencyStats input_latency;
    xgrid_input_latency_get(&input_latency);
    stats->input_latency_samples = input_latency.samples;
    stats->input_latency_p50_us = input_latency.p50_us;
    stats->input_latency_p95_us = input_latency.p95_us;
    stats->input_latency_p99_us = input_latency.p99_us;
    stats->input_latency_max_us = input_latency.max_us;
    stats->input_latency_last_us = input_latency.last_us;

    stats->texture_uploads = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_TEX_UPLOAD));
    stats->surface_downloads = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_SURF_DOWNLOAD));
    stats->surface_uploads = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_SURF_UPLOAD));
    stats->surface_to_texture = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_SURF_TO_TEX));
    stats->surface_to_texture_fallbacks = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_SURF_TO_TEX_FALLBACK));
    stats->shader_generations = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_SHADER_GEN));
    stats->pipeline_binds = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_PIPELINE_BIND));
    stats->inline_draws = (uint32_t)MAX(
        0, nv2a_profile_get_counter_value(NV2A_PROF_INLINE_BUFFERS) +
               nv2a_profile_get_counter_value(NV2A_PROF_INLINE_ARRAYS) +
               nv2a_profile_get_counter_value(NV2A_PROF_INLINE_ELEMENTS));

    xgrid_present_get_capture(&capture_us, &readback_us, &encode_us);
    stats->capture_us = capture_us;
    stats->readback_us = readback_us;
    stats->encode_us = encode_us;
    stats->shader_compile_us = qatomic_read(&g_nv2a_stats.shader_compile_us);
    stats->pipeline_compile_us =
        qatomic_read(&g_nv2a_stats.pipeline_compile_us);
    stats->shader_cache_hits = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.shader_cache_hits));
    stats->shader_cache_misses = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.shader_cache_misses));
    stats->shader_cache_evictions = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.shader_cache_evictions));
    stats->pipeline_cache_hits = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.pipeline_cache_hits));
    stats->pipeline_cache_misses = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.pipeline_cache_misses));
    stats->pipeline_cache_evictions = xgrid_stats_saturate_u32(
        qatomic_read(&g_nv2a_stats.pipeline_cache_evictions));

    uint32_t record_depth = 0;
    uint64_t record_dropped = 0;
    xgrid_record_queue_info(&record_depth, &record_dropped);
    stats->record_queue_depth = record_depth;
    stats->record_dropped_frames = xgrid_stats_saturate_u32(record_dropped);

#ifdef CONFIG_AUDIO_WASAPI
    WasapiAudioStats audio;
    if (wasapi_audio_get_stats(&audio) && audio.active) {
        stats->audio_period_frames = audio.period_frames;
    }
#endif

    return 0;
}

/*
 * Host audio control. QEMU builds one audio backend at startup and the APU
 * voices are attached to it, so a different backend or device can only be
 * selected by the next launch. The running WASAPI endpoint can still be
 * re-resolved, which is what operation 3 asks for.
 */
int xgrid_internal_audio_command(int operation, const char *value, char *name,
                                 size_t name_size)
{
    AudioBackend *backend = xgrid_context_host_audio_current();

    if (name != NULL && name_size > 0) {
        name[0] = '\0';
    }

    switch (operation) {
    case 0:
        if (backend != NULL && backend->drv != NULL &&
            backend->drv->name != NULL) {
            if (name != NULL && name_size > 0) {
                snprintf(name, name_size, "%s", backend->drv->name);
            }
        }
        return 0;
    case 1:
        if (value == NULL || value[0] == '\0') {
            return -2;
        }
        /* Stored by the shell's settings; the core reports the restart. */
        return 1;
    case 2:
        /* An empty or missing device selects the system default. */
        return 1;
    case 3:
#ifdef CONFIG_AUDIO_WASAPI
        return wasapi_audio_reopen() ? 0 : -1;
#else
        return -1;
#endif
    case 4: {
        char *end = NULL;
        double volume;

        if (value == NULL || value[0] == '\0') {
            return -2;
        }
        volume = g_ascii_strtod(value, &end);
        if (end == value || *end != '\0' ||
            !(volume >= 0.0 && volume <= 1.0)) {
            return -2;
        }
        float limit = (float)volume;
        __atomic_store(&g_config.audio.volume_limit, &limit, __ATOMIC_RELAXED);
        return 0;
    }
    default:
        return -2;
    }
}

/** Asks the machine to power off. Safe to call from any thread. */
static void xgrid_core_request_shutdown(void *opaque)
{
    (void)opaque;
    qemu_system_shutdown_request(SHUTDOWN_CAUSE_HOST_UI);
}

void xgrid_internal_request_stop(void)
{
    if (!qatomic_read(&g_running)) {
        return;
    }

    /*
     * The UI loop also watches xemu_stop_requested, but that loop can be
     * blocked in a window/swap call while paused. Queue the QEMU shutdown on
     * the main loop as well, so the machine stops even when the window path
     * is not consuming the flag.
     */
    AioContext *context = qemu_get_aio_context();
    if (context != NULL) {
        aio_bh_schedule_oneshot(context, xgrid_core_request_shutdown, NULL);
    }

    xemu_request_shutdown();
}

uint32_t xgrid_internal_memory_size(void)
{
    if (!qatomic_read(&g_running)) {
        return 0;
    }
    return xgrid_memory_size();
}

int xgrid_internal_memory_read(uint32_t address, void *buffer, uint32_t size)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_read(address, buffer, size);
}

int xgrid_internal_memory_write(uint32_t address, const void *buffer,
                                uint32_t size)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_write(address, buffer, size);
}

int xgrid_internal_memory_hash(uint32_t address, uint32_t size, uint32_t *hash)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_hash(address, size, hash);
}

int xgrid_internal_frame_hash(XGridCoreFrameHash *frame)
{
    int status;

    if (frame == NULL) {
        return -1;
    }
    memset(frame, 0, sizeof(*frame));
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    status = xgrid_display_request_frame_hash(
        &frame->hash, &frame->frame_count, &frame->width, &frame->height,
        2000);
    return status == 0 ? 0 : -1;
}

/** Queues a pause or a resume. */
int xgrid_internal_set_paused(int paused)
{
    if (paused != 0 && paused != 1) {
        return -2;
    }
    if (!qatomic_read(&g_running) || qemu_get_aio_context() == NULL) {
        return -1;
    }

    qatomic_set(&g_paused, paused);
    aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_core_apply_pause,
                            NULL);
    return 0;
}

/** Runs one frame while paused and pauses again. */
int xgrid_internal_frame_step(void)
{
    if (!qatomic_read(&g_running) || qemu_get_aio_context() == NULL) {
        return -1;
    }
    if (!qatomic_read(&g_paused)) {
        return -2;
    }
    if (!qatomic_read(&g_vm_paused)) {
        /* The pause is still waiting for its frame boundary. */
        return -2;
    }
    if (qatomic_xchg(&g_step_pending, 1)) {
        return -3;
    }

    aio_bh_schedule_oneshot(qemu_get_aio_context(), xgrid_core_start_step,
                            NULL);
    return 0;
}

/*
 * Fast-forward requests go through xemu_request_speed_multiplier: the
 * requested multiplier is published atomically right away for readback and
 * pacing, and the virtual-clock scale update is coalesced onto the core's
 * main loop. Rapid toggles therefore always leave the latest request applied.
 */
/** Sets the presentation and guest-clock speed multiplier (1..8). */
int xgrid_internal_set_speed(int multiplier)
{
    if (multiplier < 1 || multiplier > 8) {
        return -2;
    }
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    xemu_request_speed_multiplier(multiplier);
    return 0;
}

/** Returns the current speed multiplier (1 is real time). */
int xgrid_internal_get_speed(void)
{
    return xemu_get_speed_multiplier();
}

/**
 * Queues a fullscreen change for the core's own window and returns without
 * waiting. The window loop applies the request; a headless run has no window
 * and drops it. Mode values match the protocol command: 0 toggles, 1 enters,
 * 2 leaves.
 */
int xgrid_internal_set_fullscreen(int mode)
{
    if (mode < 0 || mode > 2) {
        return -2;
    }
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    return xemu_request_fullscreen(mode) ? 0 : -1;
}

/** Updates whether future fullscreen entries use exclusive display modes. */
int xgrid_internal_set_fullscreen_exclusive(int exclusive)
{
    bool value = exclusive != 0;

    __atomic_store(&g_config.display.window.fullscreen_exclusive, &value,
                   __ATOMIC_RELAXED);
    return 0;
}

/** Queues attachment of a memory-unit image. */
int xgrid_internal_xmu_attach(int player, int slot,
                                            const char *path)
{
    return xgrid_core_xmu_request_start(XGRID_XMU_REQUEST_ATTACH, player, slot,
                                        path);
}

/** Queues detachment of a memory unit. */
int xgrid_internal_xmu_detach(int player, int slot)
{
    return xgrid_core_xmu_request_start(XGRID_XMU_REQUEST_DETACH, player, slot,
                                        NULL);
}

/** Returns one of the XGRID_XMU_* status values. */
int xgrid_internal_xmu_status(void)
{
    int status;

    xgrid_core_xmu_lock();
    status = g_xmu_status;
    xgrid_core_xmu_unlock();
    return status;
}

/** Returns the last memory-unit request's error text, or an empty string. */
const char *xgrid_internal_xmu_error(void)
{
    static char copy[sizeof(g_xmu_error)];

    xgrid_core_xmu_lock();
    snprintf(copy, sizeof(copy), "%s", g_xmu_error);
    xgrid_core_xmu_unlock();
    return copy;
}

/** Reports whether a slot currently holds a card. */
int xgrid_internal_xmu_attached(int player, int slot)
{
    if (player < 0 || player >= XGRID_XMU_PLAYERS ||
        slot < 0 || slot >= XGRID_XMU_SLOTS) {
        return -1;
    }

    return xgrid_xmu_query_attached(player, slot) ? 1 : 0;
}

/** Copies the attached card's image path into the caller's buffer. */
int xgrid_internal_xmu_path(int player, int slot, char *buffer,
                                          size_t size)
{
    if (player < 0 || player >= XGRID_XMU_PLAYERS ||
        slot < 0 || slot >= XGRID_XMU_SLOTS) {
        return -1;
    }

    return xgrid_xmu_query_path(player, slot, buffer, size);
}

/** Queues a change of the inserted disc. */
int xgrid_internal_disc_load(const char *path)
{
    return xgrid_core_disc_request_start(XGRID_DISC_REQUEST_LOAD, path);
}

/** Queues an eject, leaving the drive connected and empty. */
int xgrid_internal_disc_eject(void)
{
    return xgrid_core_disc_request_start(XGRID_DISC_REQUEST_EJECT, NULL);
}

/** Returns one of the XGRID_DISC_* status values. */
int xgrid_internal_disc_status(void)
{
    int status;

    xgrid_core_disc_lock();
    status = g_disc_status;
    xgrid_core_disc_unlock();
    return status;
}

/** Returns the last disc request's error text, or an empty string. */
const char *xgrid_internal_disc_error(void)
{
    static char copy[sizeof(g_disc_error)];

    xgrid_core_disc_lock();
    snprintf(copy, sizeof(copy), "%s", g_disc_error);
    xgrid_core_disc_unlock();
    return copy;
}

/** Queues a snapshot save under @p name. */
int xgrid_internal_snapshot_save(const char *name)
{
    return xgrid_core_snapshot_request_start(XGRID_SNAPSHOT_REQUEST_SAVE, name);
}

/** Queues a snapshot load. */
int xgrid_internal_snapshot_load(const char *name)
{
    return xgrid_core_snapshot_request_start(XGRID_SNAPSHOT_REQUEST_LOAD, name);
}

/** Queues a snapshot delete. */
int xgrid_internal_snapshot_delete(const char *name)
{
    return xgrid_core_snapshot_request_start(XGRID_SNAPSHOT_REQUEST_DELETE,
                                             name);
}

/** Queues a refresh of the snapshot list. */
int xgrid_internal_snapshot_refresh(void)
{
    return xgrid_core_snapshot_request_start(XGRID_SNAPSHOT_REQUEST_REFRESH,
                                             NULL);
}

/** Returns one of the XGRID_SNAPSHOT_* status values. */
int xgrid_internal_snapshot_status(void)
{
    int status;

    xgrid_core_snapshot_lock();
    status = g_snapshot_status;
    xgrid_core_snapshot_unlock();
    return status;
}

/** Returns the last request's error text, or an empty string. */
const char *xgrid_internal_snapshot_error(void)
{
    /*
     * The shell asks from one thread; the copy keeps the text intact while
     * the core publishes the next request's result.
     */
    static char copy[sizeof(g_snapshot_error)];

    xgrid_core_snapshot_lock();
    snprintf(copy, sizeof(copy), "%s", g_snapshot_error);
    xgrid_core_snapshot_unlock();
    return copy;
}

/** Returns how many snapshots the last refresh found. */
int xgrid_internal_snapshot_count(void)
{
    int count;

    xgrid_core_snapshot_lock();
    count = g_snapshot_count;
    xgrid_core_snapshot_unlock();
    return count;
}

/** Returns a copy of snapshot @p index's name, or NULL when out of range. */
char *xgrid_internal_snapshot_name(int index)
{
    char *name = NULL;

    xgrid_core_snapshot_lock();
    if (index >= 0 && index < g_snapshot_count) {
        name = g_strdup(g_snapshot_names[index]);
    }
    xgrid_core_snapshot_unlock();
    return name;
}

/** Returns the VM-state size of snapshot @p index, or -1 when out of range. */
int64_t xgrid_internal_snapshot_size(int index)
{
    int64_t size = -1;

    xgrid_core_snapshot_lock();
    if (index >= 0 && index < g_snapshot_count) {
        size = g_snapshot_sizes[index];
    }
    xgrid_core_snapshot_unlock();
    return size;
}
