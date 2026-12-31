/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - guest disc-change
 * request probe. See xgrid2_disc_probe.h.
 */
#include "xgrid2_disc_probe.h"

#include <stdio.h>
#include <string.h>

void xgrid2_disc_probe_init(Xgrid2DiscProbe *probe, uint64_t boot_ns)
{
    if (probe == NULL) {
        return;
    }
    memset(probe, 0, sizeof(*probe));
    probe->boot_ns = boot_ns;
}

static bool probe_ready(const Xgrid2DiscProbe *probe, uint64_t now_ns)
{
    if (probe == NULL || now_ns < probe->boot_ns ||
        now_ns - probe->boot_ns < XGRID2_DISC_PROBE_MIN_RUNTIME_NS) {
        return false;
    }
    if (probe->suppress_until_ns != 0 &&
        now_ns < probe->suppress_until_ns) {
        return false;
    }
    return true;
}

static bool window_continues(uint64_t last_ns, uint64_t now_ns)
{
    return now_ns >= last_ns &&
           now_ns - last_ns <= XGRID2_DISC_PROBE_WINDOW_NS;
}

static bool probe_fire(Xgrid2DiscProbe *probe, uint64_t now_ns)
{
    probe->suppress_until_ns = now_ns + XGRID2_DISC_PROBE_SUPPRESS_NS;
    return true;
}

bool xgrid2_disc_probe_miss(Xgrid2DiscProbe *probe, const char *path,
                            uint64_t now_ns)
{
    if (!probe_ready(probe, now_ns) || path == NULL || path[0] == '\0') {
        return false;
    }
    if (probe->last_miss_path[0] != '\0' &&
        strcmp(probe->last_miss_path, path) == 0 &&
        window_continues(probe->last_miss_ns, now_ns)) {
        if (probe->miss_count < UINT32_MAX) {
            probe->miss_count++;
        }
    } else {
        probe->miss_count = 1;
        snprintf(probe->last_miss_path, sizeof(probe->last_miss_path), "%s",
                 path);
    }
    probe->last_miss_ns = now_ns;
    if (probe->miss_count >= XGRID2_DISC_PROBE_MISS_THRESHOLD) {
        probe->miss_count = 0;
        probe->last_miss_path[0] = '\0';
        probe->last_miss_ns = 0;
        return probe_fire(probe, now_ns);
    }
    return false;
}

bool xgrid2_disc_probe_tray(Xgrid2DiscProbe *probe, uint64_t now_ns)
{
    if (!probe_ready(probe, now_ns)) {
        return false;
    }
    if (probe->tray_count != 0 &&
        window_continues(probe->last_tray_ns, now_ns)) {
        if (probe->tray_count < UINT32_MAX) {
            probe->tray_count++;
        }
    } else {
        probe->tray_count = 1;
    }
    probe->last_tray_ns = now_ns;
    if (probe->tray_count >= XGRID2_DISC_PROBE_TRAY_THRESHOLD) {
        probe->tray_count = 0;
        probe->last_tray_ns = 0;
        return probe_fire(probe, now_ns);
    }
    return false;
}
