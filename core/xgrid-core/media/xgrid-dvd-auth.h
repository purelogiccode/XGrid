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
#define XGRID_DVD_AUTH_SECURITY_SIZE 0x664u
#define XGRID_DVD_AUTH_SECURITY_MIN (0x4e3u + 256u)
#define XGRID_DVD_AUTH_KEY_SIZE 284u

/*
 * Fills the MODE SENSE(10) page 0x3e response (28 bytes) with the
 * authenticated Xbox partition state.
 */
void xgrid_dvd_auth_mode_sense(uint8_t *buffer);

/*
 * Builds the READ DVD STRUCTURE security sector reply for a running title.
 * The reply carries the title's XBE certificate timestamp, its SHA-1 digest
 * and a PKCS #1 signature under the compatibility key installed in the guest
 * kernel.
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
