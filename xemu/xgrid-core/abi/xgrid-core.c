/*
 * XGrid in-process core ABI.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The shell loads xgrid_core.dll and calls these functions. The machine runs
 * on its own thread, exactly like the standalone binary's QEMU thread plus UI
 * loop; frames and pad state keep using the shared sections in
 * xgrid-core/display and xgrid-core/input.
 *
 * A process hosts one machine. QEMU keeps global state that is initialised
 * once, so start() is accepted once and join() releases the thread handle
 * after the run loop has stopped. A DLL (not the EXE) is the load target: the
 * Windows loader initialises the CRT of a DLL, which an EXE loaded with
 * LoadLibrary does not do.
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
#include "ui/xemu-run.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-snapshots.h"
#include "ui/xemu-window.h"
#include "hw/xbox/smbus.h"
#include "hw/xbox/nv2a/nv2a.h"
#include "hw/xbox/nv2a/debug.h"
#include "xemu-version.h"
#include "xemu-xbe.h"
#include "xgrid-core.h"
#include "../display/xgrid-display.h"
#include "../diagnostics/xgrid-crash.h"
#include "../context/xgrid-context.h"
#include "../command/xgrid-command.h"
#include "xgrid-core-internal.h"
#include "../command/xgrid-commands.h"
#include "../events/xgrid-events.h"
#include "../input/xgrid-input.h"
#include "../input/xgrid-input-record.h"
#include "../record/xgrid-record.h"
#include "../xmu/xgrid-xmu.h"
#ifdef CONFIG_AUDIO_WASAPI
#include "audio/wasapi.h"
#endif

/* The shell's default stack is smaller than a TCG thread wants. */
#define XGRID_CORE_THREAD_STACK (8u * 1024u * 1024u)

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
 * The in-process host's mutable state. It belongs to the core context, not to
 * this translation unit; the macros below give the existing code a short name
 * while every value is still owned and destroyed by the context.
 */
typedef struct XGridCoreAbiState {
    QemuThread thread;
    bool thread_created;
    bool started;
    bool running;
    int stats_interval_ms;
    gint64 stats_next_us;
    int exit_code;
    int requested_speed;
    char **argv;
    int argc;

    QemuMutex snapshot_mutex;
    bool snapshot_mutex_ready;
    XGridSnapshotRequest snapshot_request;
    char *snapshot_request_name;
    int snapshot_status;
    char snapshot_error[1024];
    char **snapshot_names;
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
static XGridCoreAbiState *g_abi_state;

static XGridCoreAbiState *xgrid_core_abi_state(void)
{
    if (g_abi_state == NULL) {
        XGridContext *context = xgrid_core_ensure_context_ex(NULL, 0);
        if (context == NULL) {
            g_error("xgrid-core: the ABI context is unavailable");
        }
    }
    return g_abi_state;
}

#define g_thread (xgrid_core_abi_state()->thread)
#define g_thread_created (xgrid_core_abi_state()->thread_created)
#define g_started (xgrid_core_abi_state()->started)
#define g_running (xgrid_core_abi_state()->running)
#define g_stats_interval_ms (xgrid_core_abi_state()->stats_interval_ms)
#define g_stats_next_us (xgrid_core_abi_state()->stats_next_us)
#define g_exit_code (xgrid_core_abi_state()->exit_code)
#define g_requested_speed (xgrid_core_abi_state()->requested_speed)
#define g_argv (xgrid_core_abi_state()->argv)
#define g_argc (xgrid_core_abi_state()->argc)

#define g_snapshot_mutex (xgrid_core_abi_state()->snapshot_mutex)
#define g_snapshot_mutex_ready (xgrid_core_abi_state()->snapshot_mutex_ready)
#define g_snapshot_request (xgrid_core_abi_state()->snapshot_request)
#define g_snapshot_request_name (xgrid_core_abi_state()->snapshot_request_name)
#define g_snapshot_status (xgrid_core_abi_state()->snapshot_status)
#define g_snapshot_error (xgrid_core_abi_state()->snapshot_error)
#define g_snapshot_names (xgrid_core_abi_state()->snapshot_names)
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

static XGridContext *xgrid_core_ensure_context(void)
{
    return xgrid_core_ensure_context_ex(NULL, 0);
}

static XGridContext *xgrid_core_ensure_context_ex(char *error, size_t size)
{
    XGridContext *context = xgrid_context_ensure(error, size);

    if (context == NULL) {
        return NULL;
    }

    if (xgrid_context_private(context) == NULL) {
        XGridCoreAbiState *state = g_malloc0(sizeof(*state));
        state->requested_speed = 1;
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
    g_free(state->xmu_request_path);
    g_free(state->disc_request_path);

    if (state->argv != NULL) {
        for (int i = 0; i < state->argc; i++) {
            g_free(state->argv[i]);
        }
        g_free(state->argv);
    }

    if (g_abi_state == state) {
        g_abi_state = NULL;
    }
    g_free(state);
}

static void *xgrid_core_thread(void *opaque)
{
    int status = xemu_run(g_argc, g_argv, true);

    qatomic_set(&g_exit_code, status);
    qatomic_set(&g_running, false);
    xgrid_context_set_machine_running(xgrid_context_current(), false);
    return NULL;
}

void xgrid_core_standalone_started(void)
{
    qatomic_set(&g_running, true);
}

void xgrid_core_standalone_stopped(void)
{
    qatomic_set(&g_running, false);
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
         */
        bool was_running = runstate_is_running();
        xemu_snapshots_load(name, &err);
        if (err != NULL && was_running && !runstate_is_running()) {
            vm_start();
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
            for (int i = 0; i < count; i++) {
                names[i] = g_strdup(info[i].name);
            }
            xgrid_core_snapshot_lock();
            xgrid_core_snapshot_free_names();
            g_snapshot_names = names;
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
        if (qatomic_read(&g_vm_paused)) {
            return;
        }

        if (xgrid_display_enabled()) {
            /* Stop on the next frame boundary the display path publishes. */
            xgrid_core_arm_frame_timer();
            qatomic_set(&g_pause_pending, 1);
        } else {
            xgrid_core_mark_stopped();
        }
    } else {
        if (!runstate_is_running()) {
            vm_start();
        }
        qatomic_set(&g_vm_paused, 0);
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

    /* The tray cycle makes Xbox software notice the new medium. */
    xbox_smc_eject_button();
    xemu_settings_set_string(&g_config.sys.files.dvd_path, "");

    qmp_blockdev_change_medium("ide0-cd1", NULL, path,
                               xgrid_core_disc_format(path), false, false,
                               false, 0, &err);
    if (err != NULL) {
        error_propagate(errp, err);
    } else {
        xemu_settings_set_string(&g_config.sys.files.dvd_path, path);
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
                                       int extra_argc)
{
    if (g_started) {
        return -1;
    }
    if (config_path == NULL || config_path[0] == '\0') {
        return -2;
    }
    if (extra_argc < 0 || (extra_argc > 0 && extra_argv == NULL)) {
        return -3;
    }

    {
        char policy_error[256];
        XGridContext *context = xgrid_core_ensure_context_ex(
            policy_error, sizeof(policy_error));

        if (context == NULL) {
            xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_ERROR,
                                  XGRID_EVENT_CODE_MACHINE_CLAIMED, "core", -1,
                                  policy_error);
            return -1;
        }

        if (!xgrid_context_claim_machine(context, policy_error,
                                         sizeof(policy_error))) {
            xgrid_event_emit_code(XGRID_EVENT_STATE, XGRID_EVENT_ERROR,
                                  XGRID_EVENT_CODE_MACHINE_CLAIMED, "core", -1,
                                  policy_error);
            return -1;
        }

        xgrid_context_set_machine_running(context, true);
    }

    xgrid_core_snapshot_lock();
    g_snapshot_status = XGRID_SNAPSHOT_IDLE;
    g_snapshot_error[0] = '\0';
    g_snapshot_request = XGRID_SNAPSHOT_REQUEST_NONE;
    xgrid_core_snapshot_unlock();

    xgrid_core_disc_lock();
    g_disc_status = XGRID_DISC_IDLE;
    g_disc_error[0] = '\0';
    g_disc_request = XGRID_DISC_REQUEST_NONE;
    xgrid_core_disc_unlock();

    xgrid_core_xmu_reset();

    /*
     * The host owns the process streams: redirecting them here would capture
     * the shell's own output as well, because a loaded library shares them.
     */
    qatomic_set(&g_paused, 0);
    qatomic_set(&g_vm_paused, 0);
    qatomic_set(&g_pause_pending, 0);
    qatomic_set(&g_step_pending, 0);
    qatomic_set(&g_step_armed, 0);
    qatomic_set(&g_requested_speed, 1);
    xemu_set_speed_multiplier(1);
    xgrid_display_set_frame_callback(xgrid_core_display_frame, NULL);
    xgrid_display_set_sink(display_sink);
    xgrid_input_set_sink(input_sink);

    g_argc = 3 + extra_argc;
    g_argv = g_new0(char *, g_argc + 1);
    g_argv[0] = g_strdup("xemu");
    g_argv[1] = g_strdup("-config_path");
    g_argv[2] = g_strdup(config_path);
    for (int i = 0; i < extra_argc; i++) {
        g_argv[3 + i] = g_strdup(extra_argv[i] != NULL ? extra_argv[i] : "");
    }
    g_argv[g_argc] = NULL;

    g_started = true;
    qatomic_set(&g_exit_code, 0);
    qatomic_set(&g_running, true);
#ifdef _WIN32
    qemu_thread_stack_size = XGRID_CORE_THREAD_STACK;
#endif
    qemu_thread_create(&g_thread, "xgrid-core", xgrid_core_thread, NULL,
                       QEMU_THREAD_JOINABLE);
    g_thread_created = true;
    return 0;
}

/** Selects the core-side presentation filter (see XGridPresentFilter). */
XGRID_CORE_EXPORT int xgrid_core_set_present_filter(int filter)
{
    return xgrid_present_set_filter(filter);
}

/** Turns the core-drawn frame-rate overlay on or off. */
XGRID_CORE_EXPORT void xgrid_core_set_fps_overlay(int enabled)
{
    xgrid_present_set_overlay(enabled != 0);
}

/** Turns the core-drawn diagnostics overlay on or off. */
XGRID_CORE_EXPORT void xgrid_core_set_diagnostic_overlay(int enabled)
{
    xgrid_present_set_diagnostic_overlay(enabled != 0);
}

/** Caps presented frames per second (0 is unlimited). */
XGRID_CORE_EXPORT int xgrid_core_set_fps_limit(int fps)
{
    return xgrid_present_set_frame_limit(fps);
}

/** Enables or disables dropping missed presentation deadlines. */
XGRID_CORE_EXPORT void xgrid_core_set_frame_skip(int enabled)
{
    xgrid_present_set_frame_skip(enabled != 0);
}

/** Selects the final-blit colour adjustments. */
XGRID_CORE_EXPORT int xgrid_core_set_color_adjust(int brightness, int contrast,
                                                  int saturation, int gamma)
{
    return xgrid_present_set_color(brightness, contrast, saturation, gamma);
}

/** Selects integer scaling and overscan cropping. */
XGRID_CORE_EXPORT int xgrid_core_set_geometry(int integer_scale, int overscan)
{
    return xgrid_present_set_geometry(integer_scale, overscan);
}

/** Sets the crash report directory before start(). */
XGRID_CORE_EXPORT void xgrid_core_set_crash_directory(const char *directory)
{
    xgrid_crash_set_directory(directory);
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

XGRID_CORE_EXPORT const char *xgrid_core_record_extension(void)
{
    return xgrid_record_file_extension();
}

XGRID_CORE_EXPORT int xgrid_core_record_start(const char *path, int fps,
                                              int quality)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    if (fps < 1 || fps > 120 || quality < 1 || quality > 100) {
        return -2;
    }

    return xgrid_record_start(path, fps, quality) ? 0 : -1;
}

XGRID_CORE_EXPORT void xgrid_core_record_stop(void)
{
    xgrid_record_stop();
}

XGRID_CORE_EXPORT int xgrid_core_record_is_active(void)
{
    return xgrid_record_is_active() ? 1 : 0;
}

XGRID_CORE_EXPORT int xgrid_core_replay_start(int seconds, int fps,
                                              int quality)
{
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    if (seconds < 1 || seconds > 120 || fps < 1 || fps > 120 ||
        quality < 1 || quality > 100) {
        return -2;
    }

    return xgrid_replay_start(seconds, fps, quality) ? 0 : -1;
}

XGRID_CORE_EXPORT void xgrid_core_replay_stop(void)
{
    xgrid_replay_stop();
}

XGRID_CORE_EXPORT int xgrid_core_replay_is_active(void)
{
    return xgrid_replay_is_active() ? 1 : 0;
}

XGRID_CORE_EXPORT int xgrid_core_replay_frame_count(void)
{
    return xgrid_replay_frame_count();
}

XGRID_CORE_EXPORT int xgrid_core_replay_save(const char *path)
{
    return xgrid_replay_save(path) ? 0 : -1;
}

XGRID_CORE_EXPORT const char *xgrid_core_record_error(void)
{
    return xgrid_record_last_error();
}

static uint32_t xgrid_core_title_id(void)
{
    struct xbe *xbe = xemu_get_xbe_info();

    return xbe != NULL && xbe->cert != NULL ? xbe->cert->m_titleid : 0;
}

XGRID_CORE_EXPORT int xgrid_core_input_record_start(const char *path)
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

XGRID_CORE_EXPORT void xgrid_core_input_record_stop(void)
{
    xgrid_input_record_stop();
}

XGRID_CORE_EXPORT int xgrid_core_input_record_state(void)
{
    return xgrid_input_record_active() ? 1 : 0;
}

XGRID_CORE_EXPORT int xgrid_core_input_play_start(const char *path)
{
    if (path == NULL || path[0] == '\0' || !qatomic_read(&g_running)) {
        return -1;
    }
    if (xgrid_input_record_active() ||
        xgrid_input_play_state() != XGRID_CORE_INPUT_PLAY_IDLE) {
        return -2;
    }

    return xgrid_input_play_start(path) ? 0 : -3;
}

XGRID_CORE_EXPORT void xgrid_core_input_play_stop(void)
{
    xgrid_input_play_stop();
}

XGRID_CORE_EXPORT int xgrid_core_input_play_state(void)
{
    return xgrid_input_play_state();
}

XGRID_CORE_EXPORT const char *xgrid_core_input_error(void)
{
    return xgrid_input_record_error();
}

XGRID_CORE_EXPORT int xgrid_core_stats_subscribe(int interval_ms)
{
    if (interval_ms < 0 || interval_ms > 60000) {
        return -1;
    }

    qatomic_set(&g_stats_interval_ms, interval_ms);
    qatomic_set(&g_stats_next_us,
                g_get_monotonic_time() + (gint64)interval_ms * 1000);
    return 0;
}

XGRID_CORE_EXPORT void xgrid_core_stats_tick(void)
{
    int interval = qatomic_read(&g_stats_interval_ms);
    gint64 now;
    gint64 next;

    if (interval <= 0 || !qatomic_read(&g_running)) {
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

    xgrid_stats_frame_percentiles(stats);
    xgrid_present_get_late(&late_count, &late_max_us);
    stats->present_late_count = (uint32_t)MIN(late_count, UINT32_MAX);
    stats->present_late_max_us = late_max_us;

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

    return 0;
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

/** Returns 1 while the machine is running, 0 otherwise. */
XGRID_CORE_EXPORT int xgrid_core_is_running(void)
{
    return qatomic_read(&g_running) ? 1 : 0;
}

/** Returns the last run's exit status (0 before it finishes). */
XGRID_CORE_EXPORT int xgrid_core_exit_code(void)
{
    return qatomic_read(&g_exit_code);
}

/**
 * Joins the run thread once it has stopped and returns its exit status.
 *
 * @return The exit status, or -1 when no machine was started, -2 while the
 *         machine is still running.
 */
XGRID_CORE_EXPORT int xgrid_core_join(void)
{
    if (!g_thread_created) {
        return -1;
    }
    if (qatomic_read(&g_running)) {
        return -2;
    }

    qemu_thread_join(&g_thread);
    g_thread_created = false;
    xgrid_core_xmu_reset();
    return qatomic_read(&g_exit_code);
}

/** Returns the core version string (for example "0.8.139"). */
XGRID_CORE_EXPORT const char *xgrid_core_version(void)
{
    return xemu_version;
}

/** Returns the ABI layout version the shell must match. */
XGRID_CORE_EXPORT uint32_t xgrid_core_abi_version(void)
{
    return XGRID_CORE_ABI_VERSION;
}

typedef struct XGridCommandResultCopy {
    char *text;
    void *data;
} XGridCommandResultCopy;

static void xgrid_command_result_copy_free(gpointer opaque)
{
    XGridCommandResultCopy *copy = opaque;

    g_free(copy->text);
    g_free(copy->data);
    g_free(copy);
}

/*
 * The in-process caller reads the result after xgrid_core_command returns, so
 * an owned payload is copied into thread-local storage and released from the
 * handler. The copy stays valid until the next command on the same thread,
 * matching the documented "copy before the next request" rule.
 */
static GPrivate g_command_result_copy =
    G_PRIVATE_INIT(xgrid_command_result_copy_free);

/** Runs one host command through the shared dispatcher. */
XGRID_CORE_EXPORT int xgrid_core_command(const XGridCommand *request,
                                         XGridCommandResult *result)
{
    XGridContext *context = xgrid_core_ensure_context();
    XGridCommandRegistry *registry;
    int status;

    if (context == NULL) {
        return XGRID_STATUS_UNSUPPORTED;
    }

    /* Registration is idempotent; this also makes PING work before start. */
    registry = xgrid_context_commands(context);
    xgrid_commands_register(registry);
    status = xgrid_command_registry_dispatch(registry, NULL, request, result);

    if (result != NULL && result->release != NULL) {
        XGridCommandResultCopy *copy = g_private_get(&g_command_result_copy);

        if (copy == NULL) {
            copy = g_new0(XGridCommandResultCopy, 1);
            g_private_set(&g_command_result_copy, copy);
        }

        g_free(copy->text);
        g_free(copy->data);
        copy->text = result->text != NULL ? g_strdup(result->text) : NULL;
        copy->data = result->data != NULL && result->size > 0
                         ? g_memdup2(result->data, result->size)
                         : NULL;

        xgrid_command_result_release(result);
        result->text = copy->text;
        result->data = copy->data;
        if (copy->data == NULL) {
            result->size = 0;
        }
    }

    return status;
}

static XGridEventRing *xgrid_core_event_ring(void)
{
    return xgrid_context_events(xgrid_core_ensure_context());
}

/** Subscribes to the core event ring. */
XGRID_CORE_EXPORT void xgrid_core_set_event_callback(
    XGridEventCallback callback, void *opaque)
{
    xgrid_event_ring_set_callback(xgrid_core_event_ring(), callback, opaque);
}

/** Returns the most recent event sequence. */
XGRID_CORE_EXPORT uint32_t xgrid_core_event_sequence(void)
{
    return xgrid_event_ring_sequence(xgrid_core_event_ring());
}

/** Copies one event by sequence. */
XGRID_CORE_EXPORT int xgrid_core_event_get(uint32_t sequence,
                                           XGridEvent *event)
{
    return xgrid_event_ring_get(xgrid_core_event_ring(), sequence, event) ? 0
                                                                         : -1;
}

XGRID_CORE_EXPORT uint32_t xgrid_core_memory_size(void)
{
    if (!qatomic_read(&g_running)) {
        return 0;
    }
    return xgrid_memory_size();
}

XGRID_CORE_EXPORT int xgrid_core_memory_read(uint32_t address, void *buffer,
                                             uint32_t size)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_read(address, buffer, size);
}

XGRID_CORE_EXPORT int xgrid_core_memory_write(uint32_t address,
                                              const void *buffer,
                                              uint32_t size)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_write(address, buffer, size);
}

XGRID_CORE_EXPORT int xgrid_core_memory_hash(uint32_t address, uint32_t size,
                                             uint32_t *hash)
{
    if (!qatomic_read(&g_running)) {
        return XGRID_MEMORY_NOT_READY;
    }
    return xgrid_memory_hash(address, size, hash);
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

/** Returns 1 while the shell has the machine paused. */
XGRID_CORE_EXPORT int xgrid_core_is_paused(void)
{
    return qatomic_read(&g_running) && qatomic_read(&g_paused) ? 1 : 0;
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
 * Fast-forward changes QEMU's virtual clock scaling, which timer and vCPU
 * threads read while the guest runs. Apply it on the core's main loop so the
 * scale is updated with the same locking discipline as every other guest-time
 * change instead of racing the vCPU from the shell's thread. The request is
 * atomic, so a rapid toggle still ends at the last value the shell chose.
 */
static void xgrid_core_apply_speed(void *opaque)
{
    (void)opaque;
    xemu_set_speed_multiplier(qatomic_read(&g_requested_speed));
}

/** Sets the presentation pace used for fast-forward. */
int xgrid_internal_set_speed(int multiplier)
{
    if (multiplier < 1 || multiplier > 8) {
        return -2;
    }
    if (!qatomic_read(&g_running)) {
        return -1;
    }

    qatomic_set(&g_requested_speed, multiplier);

    AioContext *context = qemu_get_aio_context();
    if (context != NULL) {
        aio_bh_schedule_oneshot(context, xgrid_core_apply_speed, NULL);
    } else {
        xemu_set_speed_multiplier(multiplier);
    }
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

/*
 * Public ABI shims.
 *
 * The dispatcher is the only implementation path; these keep the flat call
 * shape for the shell and older hosts. A dispatcher-level failure can only be
 * a programming error here, so it maps to the "no machine" status.
 */
static int xgrid_dispatch_value(uint32_t id, const int32_t *args, uint32_t argc)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = id,
        .argc = argc,
    };
    XGridCommandResult result;

    for (uint32_t i = 0; i < argc; i++) {
        command.args[i] = args[i];
    }

    return xgrid_core_command(&command, &result) == XGRID_STATUS_OK
               ? result.value
               : -1;
}

/** Queues a pause or a resume. */
XGRID_CORE_EXPORT int xgrid_core_set_paused(int paused)
{
    int32_t value = paused;
    return xgrid_dispatch_value(XGRID_CMD_PAUSE, &value, 1);
}

/** Runs one frame while paused and pauses again. */
XGRID_CORE_EXPORT int xgrid_core_frame_step(void)
{
    return xgrid_dispatch_value(XGRID_CMD_STEP, NULL, 0);
}

/** Sets the presentation pace used for fast-forward. */
XGRID_CORE_EXPORT int xgrid_core_set_speed(int multiplier)
{
    int32_t value = multiplier;
    return xgrid_dispatch_value(XGRID_CMD_SPEED_SET, &value, 1);
}

/** Returns the current speed multiplier (1 is real time). */
XGRID_CORE_EXPORT int xgrid_core_get_speed(void)
{
    return xgrid_dispatch_value(XGRID_CMD_SPEED_GET, NULL, 0);
}

/** Queues a screenshot of the running picture. */
XGRID_CORE_EXPORT int xgrid_core_request_screenshot(void)
{
    return xgrid_dispatch_value(XGRID_CMD_SCREENSHOT, NULL, 0);
}

/** Asks the machine to power off. */
XGRID_CORE_EXPORT void xgrid_core_request_stop(void)
{
    (void)xgrid_dispatch_value(XGRID_CMD_STOP, NULL, 0);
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

/** Returns the name of snapshot @p index, or NULL when out of range. */
const char *xgrid_internal_snapshot_name(int index)
{
    const char *name = NULL;

    xgrid_core_snapshot_lock();
    if (index >= 0 && index < g_snapshot_count) {
        name = g_snapshot_names[index];
    }
    xgrid_core_snapshot_unlock();
    return name;
}

/*
 * Public ABI shims for snapshots, discs, memory units and statistics.
 *
 * These build one dispatcher request and copy the result back into the flat
 * ABI shape. The handlers call the internal functions above, so the command
 * path never re-enters the dispatcher.
 */
static int xgrid_dispatch_request(uint32_t id, const int32_t *args,
                                  uint32_t argc, const char *text,
                                  XGridCommandResult *result)
{
    XGridCommand command = {
        .version = XGRID_PROTOCOL_VERSION,
        .id = id,
        .argc = argc,
        .text = text,
    };

    for (uint32_t i = 0; i < argc; i++) {
        command.args[i] = args[i];
    }

    return xgrid_core_command(&command, result);
}

static int xgrid_dispatch_only(uint32_t id, const int32_t *args, uint32_t argc,
                               const char *text)
{
    XGridCommandResult result;

    return xgrid_dispatch_request(id, args, argc, text, &result) ==
                   XGRID_STATUS_OK
               ? result.value
               : -1;
}

static const char *xgrid_dispatch_string(uint32_t id, const int32_t *args,
                                         uint32_t argc)
{
    XGridCommandResult result;

    if (xgrid_dispatch_request(id, args, argc, NULL, &result) !=
            XGRID_STATUS_OK ||
        result.value != 0) {
        return NULL;
    }
    return result.text;
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_save(const char *name)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_SAVE, NULL, 0, name);
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_load(const char *name)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_LOAD, NULL, 0, name);
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_delete(const char *name)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_DELETE, NULL, 0, name);
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_refresh(void)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_REFRESH, NULL, 0, NULL);
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_status(void)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_STATUS, NULL, 0, NULL);
}

XGRID_CORE_EXPORT const char *xgrid_core_snapshot_error(void)
{
    const char *text =
        xgrid_dispatch_string(XGRID_CMD_SNAPSHOT_ERROR, NULL, 0);
    return text != NULL ? text : "";
}

XGRID_CORE_EXPORT int xgrid_core_snapshot_count(void)
{
    return xgrid_dispatch_only(XGRID_CMD_SNAPSHOT_COUNT, NULL, 0, NULL);
}

XGRID_CORE_EXPORT const char *xgrid_core_snapshot_name(int index)
{
    int32_t value = index;

    return xgrid_dispatch_string(XGRID_CMD_SNAPSHOT_NAME, &value, 1);
}

XGRID_CORE_EXPORT int xgrid_core_disc_load(const char *path)
{
    return xgrid_dispatch_only(XGRID_CMD_DISC_LOAD, NULL, 0, path);
}

XGRID_CORE_EXPORT int xgrid_core_disc_eject(void)
{
    return xgrid_dispatch_only(XGRID_CMD_DISC_EJECT, NULL, 0, NULL);
}

XGRID_CORE_EXPORT int xgrid_core_disc_status(void)
{
    return xgrid_dispatch_only(XGRID_CMD_DISC_STATUS, NULL, 0, NULL);
}

XGRID_CORE_EXPORT const char *xgrid_core_disc_error(void)
{
    const char *text = xgrid_dispatch_string(XGRID_CMD_DISC_ERROR, NULL, 0);
    return text != NULL ? text : "";
}

XGRID_CORE_EXPORT int xgrid_core_xmu_attach(int player, int slot,
                                            const char *path)
{
    int32_t args[2] = { player, slot };

    return xgrid_dispatch_only(XGRID_CMD_XMU_ATTACH, args, 2, path);
}

XGRID_CORE_EXPORT int xgrid_core_xmu_detach(int player, int slot)
{
    int32_t args[2] = { player, slot };

    return xgrid_dispatch_only(XGRID_CMD_XMU_DETACH, args, 2, NULL);
}

XGRID_CORE_EXPORT int xgrid_core_xmu_status(void)
{
    return xgrid_dispatch_only(XGRID_CMD_XMU_STATUS, NULL, 0, NULL);
}

XGRID_CORE_EXPORT const char *xgrid_core_xmu_error(void)
{
    const char *text = xgrid_dispatch_string(XGRID_CMD_XMU_ERROR, NULL, 0);
    return text != NULL ? text : "";
}

XGRID_CORE_EXPORT int xgrid_core_xmu_attached(int player, int slot)
{
    int32_t args[2] = { player, slot };

    return xgrid_dispatch_only(XGRID_CMD_XMU_ATTACHED, args, 2, NULL);
}

XGRID_CORE_EXPORT int xgrid_core_xmu_path(int player, int slot, char *buffer,
                                          size_t size)
{
    int32_t args[2] = { player, slot };
    const char *text;
    size_t length;
    size_t copied;

    if (buffer == NULL || size == 0) {
        return -1;
    }

    text = xgrid_dispatch_string(XGRID_CMD_XMU_PATH, args, 2);
    if (text == NULL) {
        return -1;
    }

    length = strlen(text);
    copied = MIN(length, size - 1);
    memcpy(buffer, text, copied);
    buffer[copied] = '\0';
    return (int)copied;
}

XGRID_CORE_EXPORT int xgrid_core_get_stats(XGridCoreStats *stats)
{
    XGridCommandResult result;
    const XGridCoreStatsEx *extended;

    if (stats == NULL) {
        return -1;
    }

    memset(stats, 0, sizeof(*stats));
    if (xgrid_dispatch_request(XGRID_CMD_STATS, NULL, 0, NULL, &result) !=
            XGRID_STATUS_OK ||
        result.value != 0 || result.data == NULL) {
        return -1;
    }

    extended = result.data;
    stats->frame_count = extended->frame_count;
    stats->frame_rate = extended->frame_rate;
    stats->frame_time_us = extended->frame_time_us;
    stats->draw_calls = extended->draw_calls;
    stats->vram_bytes = extended->vram_bytes;
    stats->title_id = extended->title_id;
    stats->audio_mode = extended->audio_mode;
    stats->audio_buffer_frames = extended->audio_buffer_frames;
    stats->audio_frequency = extended->audio_frequency;
    stats->audio_padding_frames = extended->audio_padding_frames;
    stats->audio_underruns = extended->audio_underruns;
    return 0;
}

XGRID_CORE_EXPORT int xgrid_core_get_stats_ex(XGridCoreStatsEx *stats,
                                              uint32_t size)
{
    XGridCommandResult result;
    const XGridCoreStatsEx *extended;
    uint32_t filled;

    if (stats == NULL) {
        return -3;
    }
    if (size < sizeof(*stats)) {
        return -2;
    }
    if (xgrid_dispatch_request(XGRID_CMD_STATS, NULL, 0, NULL, &result) !=
            XGRID_STATUS_OK ||
        result.value != 0 || result.data == NULL) {
        return -1;
    }

    extended = result.data;
    filled = MIN(size, extended->struct_size);
    memset(stats, 0, filled);
    memcpy(stats, extended, filled);
    return 0;
}
