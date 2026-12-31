/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - live disc change
 * request slot.
 *
 * The shell's DISC LOAD/EJECT commands arrive on a control thread, while the
 * guest and its disc are owned by the main loop. This module holds the one
 * outstanding request, the status and error the shell polls, and hands the
 * request to the main loop to run at the guest CPU's pause point.
 */
#ifndef XGRID2_DISC_SWAP_H
#define XGRID2_DISC_SWAP_H

#include <stdbool.h>
#include <stddef.h>

#include "xgrid-core/abi/xgrid-core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID2_DISC_PATH_MAX 2048u

typedef enum Xgrid2DiscOp {
    XGRID2_DISC_OP_NONE = 0,
    XGRID2_DISC_OP_LOAD = 1,
    XGRID2_DISC_OP_EJECT = 2,
} Xgrid2DiscOp;

/** Resets the request slot (status Idle, empty error). */
void xgrid2_disc_swap_init(void);

/** Returns the last request's state (XGRID_DISC_IDLE/PENDING/COMPLETED/FAILED). */
int xgrid2_disc_swap_status(void);

/** Copies the last request's error text. Returns 0 on success, -1 if out is
 *  too small or invalid. */
int xgrid2_disc_swap_error(char *out, size_t out_size);

/** Queues an insert of the disc at path. Returns 0, -2 for an invalid path,
 *  -3 when a request is already in progress. */
int xgrid2_disc_swap_request_load(const char *path);

/** Queues an eject. Returns 0, or -3 when a request is already in progress. */
int xgrid2_disc_swap_request_eject(void);

/** Main loop: takes a queued request (op), copies its path for an insert and
 *  returns the operation. XGRID2_DISC_OP_NONE when none is queued; the slot
 *  stays busy until xgrid2_disc_swap_complete. */
int xgrid2_disc_swap_take(char *path, size_t path_size);

/** Main loop: reports the taken request's outcome. */
void xgrid2_disc_swap_complete(bool ok, const char *error);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_DISC_SWAP_H */
