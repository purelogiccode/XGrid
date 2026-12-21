/*
 * Xbox DVD authentication support for the XGrid core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_DVD_AUTH_H
#define XGRID_DVD_AUTH_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define XGRID_DVD_AUTH_MODE_SENSE_PAGE 0x3eu
#define XGRID_DVD_AUTH_MODE_SENSE_SIZE 28u
#define XGRID_DVD_AUTH_PAGE_SIZE 20u
#define XGRID_DVD_AUTH_SECURITY_SIZE 0x664u
#define XGRID_DVD_AUTH_SECURITY_MIN (0x4e3u + 256u)
#define XGRID_DVD_AUTH_KEY_SIZE 284u
#define XGRID_DVD_AUTH_CHALLENGE_COUNT 23u

/*
 * Per-drive Xbox security page state. The guest sends a MODE SELECT(10) page
 * 0x3e challenge and reads the answer back through MODE SENSE(10). The initial
 * page keeps the historical authenticated Xbox-partition response so titles
 * that only inspect MODE SENSE keep working; a MODE SELECT challenge updates
 * the page and enables the matching challenge-table response.
 */
typedef struct XGridDvdAuthState {
    uint8_t page[XGRID_DVD_AUTH_PAGE_SIZE];
    bool challenge_seen;
} XGridDvdAuthState;

void xgrid_dvd_auth_reset(XGridDvdAuthState *state);

/*
 * Fills the MODE SENSE(10) page 0x3e response (28 bytes) from @p state.
 */
void xgrid_dvd_auth_mode_sense(XGridDvdAuthState *state, uint8_t *buffer);

/*
 * Applies a MODE SELECT(10) parameter list carrying page 0x3e. Returns false
 * when the page is not an Xbox security page.
 */
bool xgrid_dvd_auth_mode_select(XGridDvdAuthState *state, const uint8_t *buffer,
                                size_t length);

/* Returns the challenge response stored in the synthetic Sphinx table. */
uint32_t xgrid_dvd_auth_challenge_response(uint8_t challenge_id);

/*
 * Builds the READ DVD STRUCTURE security sector reply for a running title.
 * The reply carries the title's XBE certificate timestamp, its SHA-1 digest
 * and a PKCS #1 signature under the compatibility key installed in the guest
 * kernel, plus a synthetic Sphinx challenge table encrypted with the key
 * basis in the same sector.
 */
bool xgrid_dvd_auth_security_sector(uint8_t *buffer, size_t length,
                                    uint32_t cert_timestamp);

/* True when the 284-byte BSAFE blob is a Microsoft Xbox public key. */
bool xgrid_dvd_auth_is_known_key(const uint8_t *blob);

/* Writes the 284-byte BSAFE public key that matches the compatibility key. */
void xgrid_dvd_auth_public_key(uint8_t *blob);

/*
 * Replaces the kernel's Microsoft public key in guest RAM with the
 * compatibility key. Safe to call repeatedly; returns false when the key
 * cannot be found.
 */
bool xgrid_dvd_auth_guest_prepare(void);

/*
 * Reads the certificate timestamp of the mounted disc's root default.xbe.
 * Returns false when the XDVDFS volume or executable cannot be parsed.
 */
struct BlockBackend;
bool xgrid_dvd_auth_disc_timestamp(struct BlockBackend *blk,
                                   uint32_t *timestamp);

#endif
