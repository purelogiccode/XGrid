/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - headless display sink.
 */
#include "xgrid2_display.h"

#include <stdio.h>
#include <string.h>

#ifdef _WIN32
#include <windows.h>
#else
#include <fcntl.h>
#include <sys/mman.h>
#include <unistd.h>
#endif

#define XGRID2_DISPLAY_HEADER 32u
#define XGRID2_DISPLAY_MAGIC 0x53444758u /* 'XGDS' little endian */
#define XGRID2_DISPLAY_MAX_DIMENSION 16384u

static struct {
    bool ready;
#ifdef _WIN32
    HANDLE mapping;
#else
    int fd;
    char name[128];
#endif
    void *view;
} g_display;

#ifndef _WIN32
static void unlink_at_exit(void)
{
    if (g_display.name[0] != '\0') {
        shm_unlink(g_display.name);
    }
}
#endif

bool xgrid2_display_open(const char *name)
{
    if (g_display.ready) {
        return true;
    }
    if (name == NULL || name[0] == '\0') {
        return false;
    }
#ifdef _WIN32
    g_display.mapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL,
                                           PAGE_READWRITE, 0,
                                           XGRID2_DISPLAY_HEADER, name);
    if (g_display.mapping == NULL) {
        return false;
    }
    g_display.view = MapViewOfFile(g_display.mapping, FILE_MAP_WRITE, 0, 0,
                                   XGRID2_DISPLAY_HEADER);
    if (g_display.view == NULL) {
        CloseHandle(g_display.mapping);
        g_display.mapping = NULL;
        return false;
    }
#else
    if (strlen(name) >= sizeof(g_display.name)) {
        return false;
    }
    g_display.fd = shm_open(name, O_CREAT | O_RDWR, 0600);
    if (g_display.fd < 0) {
        return false;
    }
    if (ftruncate(g_display.fd, (off_t)XGRID2_DISPLAY_HEADER) != 0) {
        close(g_display.fd);
        g_display.fd = -1;
        return false;
    }
    g_display.view = mmap(NULL, XGRID2_DISPLAY_HEADER,
                          PROT_READ | PROT_WRITE, MAP_SHARED, g_display.fd, 0);
    if (g_display.view == MAP_FAILED) {
        g_display.view = NULL;
        close(g_display.fd);
        g_display.fd = -1;
        return false;
    }
    snprintf(g_display.name, sizeof(g_display.name), "%s", name);
#endif
    memset(g_display.view, 0, XGRID2_DISPLAY_HEADER);
    g_display.ready = true;
    return true;
}

void xgrid2_display_publish(uint32_t width, uint32_t height, uint64_t frame)
{
    if (!g_display.ready || g_display.view == NULL || width == 0 ||
        height == 0 || width > XGRID2_DISPLAY_MAX_DIMENSION ||
        height > XGRID2_DISPLAY_MAX_DIMENSION) {
        return;
    }
    const uint32_t stride = width * 4u;
    const uint32_t magic = XGRID2_DISPLAY_MAGIC;
    uint8_t *base = (uint8_t *)g_display.view;
    memcpy(base + 4, &width, sizeof(width));
    memcpy(base + 8, &height, sizeof(height));
    memcpy(base + 12, &stride, sizeof(stride));
    memcpy(base + 0, &magic, sizeof(magic));
    __atomic_thread_fence(__ATOMIC_RELEASE);
    __atomic_store_n((uint64_t *)(base + 16), frame, __ATOMIC_RELEASE);
}

void xgrid2_display_close(void)
{
    if (!g_display.ready) {
        return;
    }
#ifdef _WIN32
    if (g_display.view != NULL) {
        UnmapViewOfFile(g_display.view);
        g_display.view = NULL;
    }
    if (g_display.mapping != NULL) {
        CloseHandle(g_display.mapping);
        g_display.mapping = NULL;
    }
#else
    if (g_display.view != NULL) {
        munmap(g_display.view, XGRID2_DISPLAY_HEADER);
        g_display.view = NULL;
    }
    if (g_display.fd >= 0) {
        close(g_display.fd);
        g_display.fd = -1;
    }
    if (g_display.name[0] != '\0') {
        shm_unlink(g_display.name);
        g_display.name[0] = '\0';
    }
#endif
    g_display.ready = false;
}

bool xgrid2_display_ready(void)
{
    return g_display.ready;
}
