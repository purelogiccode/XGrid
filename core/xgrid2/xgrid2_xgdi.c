/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - XGDI v5 shared
 * input section access.
 *
 * See xgrid2_xgdi.h and core/xgrid-core/input/xgrid-input.h for the layout.
 * The pad records are written by the shell with an odd/even sequence; rumble
 * tail writes use the same protocol so the shell's reader never accepts a
 * half-written pair.
 */
#include "xgrid2_xgdi.h"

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

#define XGRID2_XGDI_MAGIC 0x49444758u

void xgrid2_xgdi_init(Xgrid2Xgdi *xgdi)
{
    if (xgdi == NULL) {
        return;
    }
    memset(xgdi, 0, sizeof(*xgdi));
#ifndef _WIN32
    xgdi->fd = -1;
#endif
    pthread_mutex_init(&xgdi->latency_lock, NULL);
}

bool xgrid2_xgdi_open(Xgrid2Xgdi *xgdi, const char *name)
{
    if (xgdi == NULL || name == NULL || name[0] == '\0') {
        return false;
    }
    if (xgdi->section != NULL) {
        return true;
    }
#ifdef _WIN32
    HANDLE mapping =
        OpenFileMappingA(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
    if (mapping == NULL) {
        return false;
    }
    void *view = MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0,
                               XGRID_INPUT_SIZE);
    if (view == NULL) {
        CloseHandle(mapping);
        return false;
    }
    xgdi->mapping = mapping;
    xgdi->section = (uint8_t *)view;
#else
    int fd = open(name, O_RDWR | O_CLOEXEC);
    if (fd < 0) {
        return false;
    }
    struct stat status;
    if (fstat(fd, &status) != 0 ||
        status.st_size < (off_t)XGRID_INPUT_SIZE) {
        close(fd);
        return false;
    }
    void *view = mmap(NULL, XGRID_INPUT_SIZE, PROT_READ | PROT_WRITE,
                      MAP_SHARED, fd, 0);
    if (view == MAP_FAILED) {
        close(fd);
        return false;
    }
    xgdi->fd = fd;
    xgdi->section = (uint8_t *)view;
#endif
    memset(xgdi->sequence, 0, sizeof(xgdi->sequence));
    memset(xgdi->sequence_seen, 0, sizeof(xgdi->sequence_seen));
    for (unsigned pad = 0; pad < XGRID_INPUT_PADS; pad++) {
        uint8_t *tail = xgdi->section + XGRID_INPUT_HEADER +
                        (size_t)pad * XGRID_INPUT_STRIDE + XGRID_INPUT_INPUT;
        memcpy(&xgdi->rumble_left[pad], tail,
               sizeof(xgdi->rumble_left[pad]));
        memcpy(&xgdi->rumble_right[pad], tail + sizeof(uint16_t),
               sizeof(xgdi->rumble_right[pad]));
        xgdi->rumble_sequence[pad] = __atomic_load_n(
            (const uint32_t *)(tail + 4), __ATOMIC_ACQUIRE);
    }
    pthread_mutex_lock(&xgdi->latency_lock);
    memset(&xgdi->latency, 0, sizeof(xgdi->latency));
    pthread_mutex_unlock(&xgdi->latency_lock);
    return true;
}

void xgrid2_xgdi_close(Xgrid2Xgdi *xgdi)
{
    if (xgdi == NULL || xgdi->section == NULL) {
        return;
    }
#ifdef _WIN32
    UnmapViewOfFile(xgdi->section);
    if (xgdi->mapping != NULL) {
        CloseHandle((HANDLE)xgdi->mapping);
        xgdi->mapping = NULL;
    }
#else
    munmap(xgdi->section, XGRID_INPUT_SIZE);
    if (xgdi->fd >= 0) {
        close(xgdi->fd);
        xgdi->fd = -1;
    }
#endif
    xgdi->section = NULL;
}

void xgrid2_xgdi_destroy(Xgrid2Xgdi *xgdi)
{
    if (xgdi == NULL) {
        return;
    }
    xgrid2_xgdi_close(xgdi);
    pthread_mutex_destroy(&xgdi->latency_lock);
}

bool xgrid2_xgdi_ready(const Xgrid2Xgdi *xgdi)
{
    return xgdi != NULL && xgdi->section != NULL;
}

void *xgrid2_xgdi_section(Xgrid2Xgdi *xgdi)
{
    return xgdi != NULL ? xgdi->section : NULL;
}

static bool xgdi_header_valid(const uint8_t *section)
{
    const uint32_t magic =
        __atomic_load_n((const uint32_t *)(section + 0), __ATOMIC_ACQUIRE);
    const uint32_t version =
        __atomic_load_n((const uint32_t *)(section + 4), __ATOMIC_ACQUIRE);
    const uint32_t pads =
        __atomic_load_n((const uint32_t *)(section + 8), __ATOMIC_ACQUIRE);
    return magic == XGRID2_XGDI_MAGIC && version == XGRID_INPUT_VERSION &&
           pads == XGRID_INPUT_PADS;
}

static bool xgdi_read_record(const uint8_t *section, unsigned pad,
                             uint32_t words[XGRID2_XGDI_PAD_WORDS],
                             uint64_t *publish_ns, uint32_t *sequence)
{
    const uint8_t *record =
        section + XGRID_INPUT_HEADER + (size_t)pad * XGRID_INPUT_STRIDE;
    for (int attempt = 0; attempt < 4; attempt++) {
        uint32_t before = __atomic_load_n(
            (const uint32_t *)(record + XGRID_INPUT_SEQUENCE_OFFSET),
            __ATOMIC_ACQUIRE);
        if ((before & 1u) != 0) {
            continue;
        }
        memcpy(words, record, sizeof(uint32_t) * XGRID2_XGDI_PAD_WORDS);
        uint64_t publish = 0;
        memcpy(&publish, record + XGRID_INPUT_PUBLISH_OFFSET,
               sizeof(publish));
        __atomic_thread_fence(__ATOMIC_ACQUIRE);
        uint32_t after = __atomic_load_n(
            (const uint32_t *)(record + XGRID_INPUT_SEQUENCE_OFFSET),
            __ATOMIC_ACQUIRE);
        if (before == after) {
            *publish_ns = publish;
            *sequence = after;
            return true;
        }
    }
    return false;
}

bool xgrid2_xgdi_read(Xgrid2Xgdi *xgdi, unsigned pad, Xgrid2XgdiPad *out)
{
    if (xgdi == NULL || xgdi->section == NULL || out == NULL ||
        pad >= XGRID_INPUT_PADS) {
        return false;
    }
    memset(out, 0, sizeof(*out));
    if (!xgdi_header_valid(xgdi->section)) {
        return false;
    }
    uint32_t words[XGRID2_XGDI_PAD_WORDS];
    uint64_t publish_ns = 0;
    uint32_t sequence = 0;
    if (!xgdi_read_record(xgdi->section, pad, words, &publish_ns,
                          &sequence)) {
        return false;
    }
    memcpy(out->words, words, sizeof(out->words));
    out->publish_ns = publish_ns;
    out->valid = true;
    if (sequence != 0 && !xgdi->sequence_seen[pad]) {
        /* The startup state predates the emulation loop; skip it. */
        xgdi->sequence_seen[pad] = true;
        xgdi->sequence[pad] = sequence;
    } else if (sequence != 0 && sequence != xgdi->sequence[pad]) {
        xgdi->sequence[pad] = sequence;
        pthread_mutex_lock(&xgdi->latency_lock);
        (void)xgrid_input_latency_add(&xgdi->latency, publish_ns,
                                      xgrid_input_host_ns());
        pthread_mutex_unlock(&xgdi->latency_lock);
        out->updated = true;
    }
    return true;
}

bool xgrid2_xgdi_write_rumble(Xgrid2Xgdi *xgdi, unsigned pad,
                              uint16_t left, uint16_t right)
{
    if (xgdi == NULL || xgdi->section == NULL || pad >= XGRID_INPUT_PADS ||
        !xgdi_header_valid(xgdi->section)) {
        return false;
    }
    if (xgdi->rumble_left[pad] == left && xgdi->rumble_right[pad] == right) {
        return false;
    }
    xgdi->rumble_left[pad] = left;
    xgdi->rumble_right[pad] = right;
    uint8_t *tail = xgdi->section + XGRID_INPUT_HEADER +
                    (size_t)pad * XGRID_INPUT_STRIDE + XGRID_INPUT_INPUT;
    uint32_t *sequence = (uint32_t *)(tail + 4);
    uint32_t odd = ++xgdi->rumble_sequence[pad];
    if ((odd & 1u) == 0) {
        odd = ++xgdi->rumble_sequence[pad];
    }
    __atomic_store_n(sequence, odd, __ATOMIC_RELEASE);
    memcpy(tail, &left, sizeof(left));
    memcpy(tail + sizeof(left), &right, sizeof(right));
    uint32_t even = ++xgdi->rumble_sequence[pad];
    if ((even & 1u) != 0) {
        even = ++xgdi->rumble_sequence[pad];
    }
    __atomic_store_n(sequence, even, __ATOMIC_RELEASE);
    return true;
}

bool xgrid2_xgdi_set_speed(Xgrid2Xgdi *xgdi, unsigned speed)
{
    if (xgdi == NULL || xgdi->section == NULL ||
        !xgdi_header_valid(xgdi->section)) {
        return false;
    }
    if (speed < 1) {
        speed = 1;
    } else if (speed > 8) {
        speed = 8;
    }
    __atomic_store_n((uint32_t *)(xgdi->section + 12), (uint32_t)speed,
                     __ATOMIC_RELEASE);
    return true;
}

void xgrid2_xgdi_latency(Xgrid2Xgdi *xgdi, XGridInputLatencyStats *out)
{
    if (out == NULL) {
        return;
    }
    memset(out, 0, sizeof(*out));
    if (xgdi == NULL) {
        return;
    }
    pthread_mutex_lock(&xgdi->latency_lock);
    xgrid_input_latency_snapshot(&xgdi->latency, out);
    pthread_mutex_unlock(&xgdi->latency_lock);
}
