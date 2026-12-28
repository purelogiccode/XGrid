/*
 * XGrid 5DO-style statistics overlay data and formatting.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See diagnostics/xgrid-stats-overlay.h. The module is deliberately free of
 * presenter and shell dependencies so the cadence math and panel text can be
 * unit-tested without a machine or a GPU.
 */

#include "qemu/osdep.h"

#include <stdio.h>
#include <string.h>

#include "xgrid-stats-overlay.h"

static int cadence_compare_u32(const void *left, const void *right)
{
    uint32_t a = *(const uint32_t *)left;
    uint32_t b = *(const uint32_t *)right;

    return (a > b) - (a < b);
}

void xgrid_stats_cadence_reset(XGridStatsCadence *cadence)
{
    if (cadence == NULL) {
        return;
    }

    memset(cadence->intervals_us, 0, sizeof(cadence->intervals_us));
    cadence->next = 0;
    cadence->count = 0;
    cadence->has_last = false;
    cadence->last_us = 0;
}

bool xgrid_stats_cadence_add(XGridStatsCadence *cadence, int64_t now_us)
{
    int64_t delta_us;

    if (cadence == NULL) {
        return false;
    }
    if (!cadence->has_last) {
        cadence->last_us = now_us;
        cadence->has_last = true;
        return false;
    }
    if (now_us <= cadence->last_us) {
        return false;
    }

    delta_us = now_us - cadence->last_us;
    cadence->last_us = now_us;

    if (delta_us > XGRID_STATS_CADENCE_MAX_INTERVAL_US) {
        cadence->next = 0;
        cadence->count = 0;
        return false;
    }

    cadence->intervals_us[cadence->next] = (uint32_t)delta_us;
    cadence->next = (cadence->next + 1) % XGRID_STATS_CADENCE_CAPACITY;
    if (cadence->count < XGRID_STATS_CADENCE_CAPACITY) {
        cadence->count++;
    }
    return true;
}

bool xgrid_stats_cadence_snapshot(const XGridStatsCadence *cadence,
                                  double target_ms,
                                  XGridStatsCadenceSnapshot *snapshot)
{
    uint32_t sorted[XGRID_STATS_CADENCE_CAPACITY];
    uint64_t total_us = 0;
    double threshold;
    uint32_t dropped = 0;

    if (snapshot != NULL) {
        memset(snapshot, 0, sizeof(*snapshot));
    }
    if (cadence == NULL || snapshot == NULL || cadence->count < 2) {
        return false;
    }

    for (uint32_t i = 0; i < cadence->count; i++) {
        sorted[i] = cadence->intervals_us[i];
        total_us += sorted[i];
    }
    qsort(sorted, cadence->count, sizeof(sorted[0]), cadence_compare_u32);

    snapshot->samples = cadence->count;
    snapshot->mean_ms = total_us / 1000.0 / (double)cadence->count;
    snapshot->p50_ms = sorted[(cadence->count - 1) * 50 / 100] / 1000.0;
    snapshot->p95_ms = sorted[(cadence->count - 1) * 95 / 100] / 1000.0;
    snapshot->p99_ms = sorted[(cadence->count - 1) * 99 / 100] / 1000.0;
    snapshot->max_ms = sorted[cadence->count - 1] / 1000.0;
    snapshot->hertz =
        snapshot->mean_ms > 0.0 ? 1000.0 / snapshot->mean_ms : 0.0;

    if (target_ms > 0.0) {
        threshold = target_ms * XGRID_STATS_CADENCE_DROP_RATIO;
        for (uint32_t i = 0; i < cadence->count; i++) {
            if (sorted[i] / 1000.0 > threshold) {
                dropped++;
            }
        }
    }
    snapshot->dropped = dropped;
    return true;
}

uint32_t xgrid_stats_cadence_copy(const XGridStatsCadence *cadence,
                                  double *samples_ms, uint32_t capacity)
{
    uint32_t count;
    uint32_t start;
    uint32_t skip;

    if (cadence == NULL || samples_ms == NULL || capacity == 0) {
        return 0;
    }

    count = cadence->count < capacity ? cadence->count : capacity;
    if (count == 0) {
        return 0;
    }

    start = cadence->count < XGRID_STATS_CADENCE_CAPACITY ? 0 : cadence->next;
    skip = cadence->count - count;
    for (uint32_t i = 0; i < count; i++) {
        uint32_t index = (start + skip + i) % XGRID_STATS_CADENCE_CAPACITY;
        samples_ms[i] = cadence->intervals_us[index] / 1000.0;
    }
    return count;
}

double xgrid_stats_overlay_target_fps(const XGridCoreStatsEx *stats,
                                      int speed_multiplier)
{
    double target = 0.0;

    if (stats != NULL) {
        if (stats->effective_frame_rate_limit > 0) {
            target = (double)stats->effective_frame_rate_limit;
        } else if (stats->display_hz > 0) {
            target = (double)stats->display_hz;
        } else if (stats->frame_rate > 0) {
            target = (double)stats->frame_rate;
        }
    }
    if (target <= 0.0) {
        target = 60.0;
    }
    if (speed_multiplier < 1) {
        speed_multiplier = 1;
    }
    return target * speed_multiplier;
}

static const char *stats_audio_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "shared";
    case 2:
        return "exclusive";
    case 3:
        return "silent";
    default:
        return "none";
    }
}

static const char *stats_present_name(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "vsync";
    case 2:
        return "mailbox";
    case 3:
        return "immediate";
    case 4:
        return "vrr";
    default:
        return "auto";
    }
}

static const char *stats_hdr_suffix(uint32_t mode)
{
    switch (mode) {
    case 1:
        return "+hdr10";
    case 2:
        return "+scrg";
    default:
        return "";
    }
}

void xgrid_stats_overlay_format(char *text, size_t size,
                                const XGridStatsOverlayView *view)
{
    const XGridCoreStatsEx *stats;
    char line1[160];
    char line2[160];
    char line3[160];
    char host[32];

    if (text == NULL || size == 0) {
        return;
    }
    text[0] = '\0';
    if (view == NULL || !view->stats_valid || view->stats == NULL) {
        snprintf(text, size, "Stats  collecting core statistics...");
        return;
    }

    stats = view->stats;
    if (view->cadence_valid && view->cadence != NULL &&
        view->cadence->samples >= 2) {
        snprintf(line2, sizeof(line2),
                 "p50 %5.2f  p95 %5.2f  p99 %5.2f  max %5.2f ms  "
                 "drop %2u  %5.1f Hz",
                 view->cadence->p50_ms, view->cadence->p95_ms,
                 view->cadence->p99_ms, view->cadence->max_ms,
                 view->cadence->dropped, view->cadence->hertz);
    } else {
        snprintf(line2, sizeof(line2), "collecting frame times...");
    }

    if (view->host_valid) {
        snprintf(host, sizeof(host), "%u%%", view->host_cpu_percent);
    } else {
        snprintf(host, sizeof(host), "--%%");
    }

    snprintf(line1, sizeof(line1),
             " %5.1f/%5.2f fps  guest %u  display %uHz %s%s  late %u",
             view->presented_fps, view->target_fps, stats->frame_rate,
             stats->display_hz, stats_present_name(stats->present_mode),
             stats_hdr_suffix(stats->hdr_mode), stats->present_late_count);
    snprintf(line3, sizeof(line3),
             "guest %5.1f ms  present %5.2f ms  audio %s  %llu under  "
             "host %s",
             stats->frame_time_us / 1000.0, view->presented_ms,
             stats_audio_name(stats->audio_mode),
             (unsigned long long)stats->audio_underruns, host);

    snprintf(text, size, "%s\n%s\n%s", line1, line2, line3);
}
