/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - memory units.
 *
 * Core2 owns the shell's eight memory-unit slots (player-major, slot A then
 * B). Each attached card is an 8 MiB FATX image: the card is extracted into
 * a host folder for xbased's kernel file layer while attached, and the
 * folder is written back into the FATX image when the card is detached or
 * the core stops.
 */
#ifndef XGRID2_XMU_H
#define XGRID2_XMU_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_XMU_PLAYERS 4
#define XGRID2_XMU_SLOTS 2
#define XGRID2_XMU_SLOT_COUNT 8
#define XGRID2_XMU_PATH_MAX 2048
#define XGRID2_XMU_IMAGE_BYTES (8u * 1024u * 1024u)

/* xbased's kernel folder mapping and USB unit hooks. The host sets them to
 * bridge a slot to nc_io_mu_attach/nc_io_mu_detach and nc_dev_ohci_set_mu;
 * tests may leave them NULL. */
typedef struct Xgrid2XmuHooks {
    void (*attach)(int slot, const char *folder, const char *image_path);
    void (*detach)(int slot);
} Xgrid2XmuHooks;

/* Prepares the working folders under mu_dir and clears stale slot folders. */
int xgrid2_xmu_init(const char *mu_dir, char *error, size_t error_size);
void xgrid2_xmu_set_hooks(const Xgrid2XmuHooks *hooks);

/* Synchronous card operations used for launch-time attachments and tests. */
int xgrid2_xmu_attach(int player, int slot, const char *image_path,
                      char *error, size_t error_size);
int xgrid2_xmu_detach(int player, int slot, char *error, size_t error_size);

/* Control-channel requests run one at a time on a worker thread. Status is
 * one of the XGRID_XMU_* constants. */
int xgrid2_xmu_request_attach(int player, int slot, const char *image_path);
int xgrid2_xmu_request_detach(int player, int slot);
int xgrid2_xmu_status(void);
int xgrid2_xmu_error(char *out, size_t out_size);
int xgrid2_xmu_attached(int player, int slot);
int xgrid2_xmu_path(int player, int slot, char *out, size_t out_size);
void xgrid2_xmu_wait(void);

/* Writes every attached folder back to its FATX image. Called after the
 * guest stops (save-state restarts and shutdown). Returns the number of
 * cards written back. */
int xgrid2_xmu_sync_all(void);

/* Stops the worker (waiting for a pending request) and clears the working
 * folders without writing them back. */
void xgrid2_xmu_shutdown(void);

/* Validates one FATX memory-unit image without attaching it. */
int xgrid2_xmu_image_validate(const char *image_path, char *error,
                              size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_XMU_H */
