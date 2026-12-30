/*
 * XGrid shared-section input state.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See input/xgrid-input-state.h. Windows uses a named section and POSIX hosts
 * use a shared-memory file created by the shell.
 */

#include "xgrid-input-state.h"

#include "../context/xgrid-context.h"
#include "../events/xgrid-events.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#define XGRID_INPUT_MAGIC 0x49444758u /* 'XGDI' little endian */

_Static_assert(XGRID_INPUT_STRIDE == 56, "XGDI pad record layout");
_Static_assert(XGRID_INPUT_SEQUENCE_OFFSET == 28,
               "XGDI pad sequence offset");
_Static_assert(XGRID_INPUT_PUBLISH_OFFSET == 32,
               "XGDI pad publish time offset");
_Static_assert(XGRID_INPUT_MOUSE_OFFSET == 240, "XGDI mouse record offset");
_Static_assert(XGRID_INPUT_MOUSE_FLAGS_OFFSET == 256,
               "XGDI mouse capture flag offset");
_Static_assert(XGRID_INPUT_SIZE == 272, "XGDI section layout");

struct XGridInput {
    char configured_name[256];
#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
#endif
    uint8_t *view;
    bool announced;
    bool layout_warned;
    uint32_t rumble_sequence[XGRID_INPUT_PADS];
    int32_t mouse_dx;
    int32_t mouse_dy;
    uint32_t mouse_buttons;
    uint32_t mouse_sequence;
    float mouse_fx;
    float mouse_fy;
};

XGridInput *xgrid_input_create(void)
{
    XGridInput *input = calloc(1, sizeof(*input));

#ifndef _WIN32
    if (input != NULL) {
        input->fd = -1;
    }
#endif
    return input;
}

void xgrid_input_destroy(XGridInput *input)
{
    if (input == NULL) {
        return;
    }

#ifdef _WIN32
    if (input->view != NULL) {
        UnmapViewOfFile(input->view);
    }
    if (input->mapping != NULL) {
        CloseHandle(input->mapping);
    }
#else
    if (input->view != NULL) {
        munmap(input->view, XGRID_INPUT_SIZE);
    }
    if (input->fd >= 0) {
        close(input->fd);
    }
#endif
    free(input);
}

static XGridInput *input_current(void)
{
    XGridContext *context = xgrid_context_current();

    return context != NULL ? xgrid_context_input(context) : NULL;
}

static const char *source_name(XGridInput *input)
{
    const char *configured;

    if (input->configured_name[0] != '\0') {
        return input->configured_name;
    }

    configured = getenv("XGRID_INPUT_SHM");

    if (configured == NULL || configured[0] == '\0') {
        return NULL;
    }

    return configured;
}

void xgrid_input_state_set_sink(const char *name)
{
    XGridInput *input = input_current();

    if (input == NULL) {
        return;
    }

    if (name == NULL || name[0] == '\0') {
        input->configured_name[0] = '\0';
        return;
    }

    snprintf(input->configured_name, sizeof(input->configured_name), "%s",
             name);
}

bool xgrid_input_state_enabled(void)
{
    XGridInput *input = input_current();

    return input != NULL && source_name(input) != NULL;
}

static bool ensure_open(XGridInput *input)
{
    const char *name;

    if (input->view != NULL) {
        return true;
    }

    name = source_name(input);
    if (name == NULL) {
        return false;
    }

#ifdef _WIN32
    input->mapping =
        OpenFileMappingA(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
    if (input->mapping == NULL) {
        return false;
    }

    input->view = (uint8_t *)MapViewOfFile(
        input->mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, XGRID_INPUT_SIZE);
    if (input->view == NULL) {
        CloseHandle(input->mapping);
        input->mapping = NULL;
        return false;
    }
#else
    struct stat status;

    /* The shell supplies this mapping path for the same user; it is not a
     * privilege boundary. */
    // codeql[cpp/path-injection]
    input->fd = open(name, O_RDWR | O_CLOEXEC);
    if (input->fd < 0) {
        return false;
    }

    if (fstat(input->fd, &status) != 0 ||
        status.st_size < (off_t)XGRID_INPUT_SIZE) {
        close(input->fd);
        input->fd = -1;
        return false;
    }

    void *view = mmap(NULL, XGRID_INPUT_SIZE, PROT_READ | PROT_WRITE,
                      MAP_SHARED, input->fd, 0);
    if (view == MAP_FAILED) {
        close(input->fd);
        input->fd = -1;
        return false;
    }

    input->view = (uint8_t *)view;
#endif

    return true;
}

static bool header_valid(XGridInput *input)
{
    uint32_t header[4];

    memcpy(header, input->view, sizeof(header));
    if (header[0] == XGRID_INPUT_MAGIC && header[1] == XGRID_INPUT_VERSION &&
        header[2] == XGRID_INPUT_PADS) {
        return true;
    }

    if (!input->layout_warned) {
        input->layout_warned = true;
        xgrid_event_log(
            XGRID_EVENT_WARNING, "input",
            "layout version %u does not match the core's version %u", header[1],
            XGRID_INPUT_VERSION);
    }

    return false;
}

/*
 * The shell publishes each pad with an odd/even sequence word (seqlock): the
 * sequence is incremented before the fields and again after them. Read the
 * sequence on both sides of the record and retry while it is odd or changed.
 * The publish timestamp sits inside the same seqlock window.
 */
static bool input_read_pad(const uint8_t *record, uint32_t values[8],
                           uint64_t *publish_ns)
{
    for (int attempt = 0; attempt < 4; attempt++) {
        uint32_t before =
            __atomic_load_n((const uint32_t *)(record +
                                               XGRID_INPUT_SEQUENCE_OFFSET),
                            __ATOMIC_ACQUIRE);
        uint32_t after;
        uint64_t publish;

        if ((before & 1u) != 0) {
            continue;
        }

        memcpy(values, record, sizeof(uint32_t) * 8);
        memcpy(&publish, record + XGRID_INPUT_PUBLISH_OFFSET,
               sizeof(publish));
        __atomic_thread_fence(__ATOMIC_ACQUIRE);
        after = __atomic_load_n(
            (const uint32_t *)(record + XGRID_INPUT_SEQUENCE_OFFSET),
            __ATOMIC_ACQUIRE);
        if (before == after) {
            if (publish_ns != NULL) {
                *publish_ns = publish;
            }
            return true;
        }
    }

    return false;
}

bool xgrid_input_state_read(int pad, uint32_t values[8], uint64_t *publish_ns)
{
    XGridInput *input = input_current();

    if (input == NULL || pad < 0 || pad >= XGRID_INPUT_PADS) {
        return false;
    }

    if (!ensure_open(input) || !header_valid(input)) {
        return false;
    }

    if (!input_read_pad(input->view + XGRID_INPUT_HEADER +
                            (size_t)pad * XGRID_INPUT_STRIDE,
                        values, publish_ns)) {
        return false;
    }

    if (!input->announced) {
        input->announced = true;
        xgrid_event_log(XGRID_EVENT_INFO, "input",
                        "%d pads read the shell state", XGRID_INPUT_PADS);
    }

    return true;
}

void xgrid_input_state_set_speed(int multiplier)
{
    XGridInput *input = input_current();
    uint32_t speed;

    if (multiplier < 1) {
        multiplier = 1;
    } else if (multiplier > 8) {
        multiplier = 8;
    }

    if (input == NULL || !ensure_open(input)) {
        return;
    }

    speed = (uint32_t)multiplier;
    __atomic_store_n((uint32_t *)(input->view + 12), speed, __ATOMIC_RELEASE);
}

bool xgrid_input_state_write_rumble(int pad, uint16_t left, uint16_t right)
{
    XGridInput *input = input_current();
    uint32_t sequence;
    uint8_t *output;

    if (input == NULL || pad < 0 || pad >= XGRID_INPUT_PADS) {
        return false;
    }

    if (!ensure_open(input) || !header_valid(input)) {
        return false;
    }

    output = input->view + XGRID_INPUT_HEADER +
             (size_t)pad * XGRID_INPUT_STRIDE + XGRID_INPUT_INPUT;

    /* Odd while the strengths are being written, even when they are stable. */
    sequence = ++input->rumble_sequence[pad];
    __atomic_store_n((uint32_t *)(output + 4), sequence, __ATOMIC_RELEASE);
    memcpy(output, &left, sizeof(left));
    memcpy(output + sizeof(left), &right, sizeof(right));
    sequence = ++input->rumble_sequence[pad];
    __atomic_store_n((uint32_t *)(output + 4), sequence, __ATOMIC_RELEASE);
    return true;
}

bool xgrid_input_state_mouse_wanted(void)
{
    XGridInput *input = input_current();
    uint32_t flags;

    if (input == NULL || !ensure_open(input) || !header_valid(input)) {
        return false;
    }

    flags = __atomic_load_n(
        (uint32_t *)(input->view + XGRID_INPUT_MOUSE_FLAGS_OFFSET),
        __ATOMIC_ACQUIRE);
    return (flags & XGRID_INPUT_MOUSE_CAPTURE) != 0;
}

static void mouse_write(XGridInput *input)
{
    uint8_t *record = input->view + XGRID_INPUT_MOUSE_OFFSET;
    uint32_t sequence;

    /* Odd while the record is being written, even when stable. */
    sequence = ++input->mouse_sequence;
    __atomic_store_n((uint32_t *)(record + 12), sequence, __ATOMIC_RELEASE);
    memcpy(record, &input->mouse_dx, sizeof(input->mouse_dx));
    memcpy(record + 4, &input->mouse_dy, sizeof(input->mouse_dy));
    memcpy(record + 8, &input->mouse_buttons, sizeof(input->mouse_buttons));
    sequence = ++input->mouse_sequence;
    __atomic_store_n((uint32_t *)(record + 12), sequence, __ATOMIC_RELEASE);
}

void xgrid_input_state_mouse_move(float dx, float dy)
{
    XGridInput *input = input_current();
    int32_t whole_x;
    int32_t whole_y;

    if (input == NULL || !ensure_open(input) || !header_valid(input)) {
        return;
    }

    if (dx != dx || dy != dy) {
        return;
    }
    dx = dx > 10000.0f ? 10000.0f : dx < -10000.0f ? -10000.0f : dx;
    dy = dy > 10000.0f ? 10000.0f : dy < -10000.0f ? -10000.0f : dy;
    input->mouse_fx += dx;
    input->mouse_fy += dy;
    whole_x = (int32_t)input->mouse_fx;
    whole_y = (int32_t)input->mouse_fy;
    if (whole_x == 0 && whole_y == 0) {
        return;
    }

    input->mouse_fx -= (float)whole_x;
    input->mouse_fy -= (float)whole_y;
    input->mouse_dx += whole_x;
    input->mouse_dy += whole_y;
    mouse_write(input);
}

void xgrid_input_state_mouse_buttons(uint32_t buttons)
{
    XGridInput *input = input_current();

    if (input == NULL || !ensure_open(input) || !header_valid(input)) {
        return;
    }

    buttons &= 0x1fu;
    if (input->mouse_buttons == buttons) {
        return;
    }

    input->mouse_buttons = buttons;
    mouse_write(input);
}

void xgrid_input_state_mouse_clear(void)
{
    XGridInput *input = input_current();

    if (input == NULL) {
        return;
    }

    input->mouse_fx = 0.0f;
    input->mouse_fy = 0.0f;
    if (!ensure_open(input) || !header_valid(input) ||
        input->mouse_buttons == 0) {
        return;
    }

    input->mouse_buttons = 0;
    mouse_write(input);
}
