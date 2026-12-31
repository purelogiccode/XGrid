/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - guest disc-change
 * request probe.
 *
 * Multi-disc titles wait for the next disc either by polling the virtual tray
 * state or by repeatedly looking for a file that only the next disc carries.
 * This dependency-free state machine turns sustained polling into one
 * rate-limited request event without firing on ordinary startup probes.
 */
#ifndef XGRID2_DISC_PROBE_H
#define XGRID2_DISC_PROBE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_DISC_PROBE_MIN_RUNTIME_NS (10ull * 1000000000ull)
#define XGRID2_DISC_PROBE_WINDOW_NS (8ull * 1000000000ull)
#define XGRID2_DISC_PROBE_SUPPRESS_NS (60ull * 1000000000ull)
#define XGRID2_DISC_PROBE_MISS_THRESHOLD 3u
#define XGRID2_DISC_PROBE_TRAY_THRESHOLD 5u
#define XGRID2_DISC_PROBE_PATH_MAX 256u

typedef struct Xgrid2DiscProbe {
    uint64_t boot_ns;
    uint64_t suppress_until_ns;
    uint64_t last_miss_ns;
    char last_miss_path[XGRID2_DISC_PROBE_PATH_MAX];
    uint32_t miss_count;
    uint64_t last_tray_ns;
    uint32_t tray_count;
} Xgrid2DiscProbe;

/** Initializes the probe for a core run whose boot began at boot_ns. */
void xgrid2_disc_probe_init(Xgrid2DiscProbe *probe, uint64_t boot_ns);

/**
 * Records a guest attempt to open a disc path that is not present. Returns
 * true when the repeated same-path probes should prompt for the next disc.
 */
bool xgrid2_disc_probe_miss(Xgrid2DiscProbe *probe, const char *path,
                            uint64_t now_ns);

/**
 * Records a guest read of the virtual tray state. Returns true when repeated
 * tray polling should prompt for the next disc.
 */
bool xgrid2_disc_probe_tray(Xgrid2DiscProbe *probe, uint64_t now_ns);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_DISC_PROBE_H */
