/*
 * XGrid versioned snapshot container.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Both emulation cores wrap saved state payloads in the same versioned
 * container: a 64-byte header (magic, version, flags, uncompressed and stored
 * sizes, SHA-256 of the uncompressed payload) followed by a zlib stream.
 * Old raw save states remain readable by each core's loader; new states are
 * integrity checked before they are restored.
 */
#ifndef XGRID_SNAPSHOT_FORMAT_H
#define XGRID_SNAPSHOT_FORMAT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_SNAPSHOT_HEADER_SIZE 64u
#define XGRID_SNAPSHOT_VERSION 1u
#define XGRID_SNAPSHOT_FLAG_ZLIB 1u
#define XGRID_SNAPSHOT_MAX_ORIGINAL (2ull << 30)
#define XGRID_SNAPSHOT_MAX_STORED (1ull << 30)
#define XGRID_SNAPSHOT_DETAIL_SIZE 160u

typedef struct XGridSnapshotHeader {
    uint32_t version;
    uint32_t flags;
    uint64_t original_size;
    uint64_t stored_size;
    uint8_t sha256[32];
} XGridSnapshotHeader;

typedef struct XGridSha256 {
    uint32_t state[8];
    uint64_t bits;
    uint8_t block[64];
    size_t used;
} XGridSha256;

void xgrid_sha256_init(XGridSha256 *ctx);
void xgrid_sha256_update(XGridSha256 *ctx, const void *data, size_t len);
void xgrid_sha256_final(XGridSha256 *ctx, uint8_t digest[32]);
void xgrid_sha256_hash(const void *data, size_t len, uint8_t digest[32]);

/* True when @len bytes at @data start with the XGrid snapshot magic. */
bool xgrid_snapshot_has_magic(const uint8_t *data, size_t len);

/* Packs/unpacks the 64-byte header; unpack validates magic, version, flags
 * and size limits, describing a failure in @detail. */
bool xgrid_snapshot_header_pack(const XGridSnapshotHeader *header,
                                uint8_t out[XGRID_SNAPSHOT_HEADER_SIZE]);
bool xgrid_snapshot_header_unpack(const uint8_t *data, size_t len,
                                  XGridSnapshotHeader *header, char *detail,
                                  size_t detail_size);

/* Encodes the concatenation of @nparts buffers into one container.
 * The returned buffer and @out_len include the header; free with free(). */
bool xgrid_snapshot_encode_parts(const uint8_t *const *parts,
                                 const size_t *lengths, size_t nparts,
                                 uint8_t **out, size_t *out_len, char *detail,
                                 size_t detail_size);

/* Decodes a complete container (header followed by payload). The returned
 * uncompressed buffer is allocated with malloc() and must be freed by the
 * caller. The SHA-256 and sizes are verified before returning true. */
bool xgrid_snapshot_decode(const uint8_t *data, size_t data_len, uint8_t **out,
                           size_t *out_len, char *detail, size_t detail_size);

/* Decodes when the header and stored payload are held separately (the
 * primary core stores them in the qcow2 VM-state region). */
bool xgrid_snapshot_decode_payload(
    const uint8_t header_data[XGRID_SNAPSHOT_HEADER_SIZE],
    const uint8_t *stored, size_t stored_len, uint8_t **out, size_t *out_len,
    char *detail, size_t detail_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_SNAPSHOT_FORMAT_H */
