/*
 * XGrid versioned snapshot container.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */
#include "xgrid-snapshot-format.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <zlib.h>

#define SNAPSHOT_MAGIC_LEN 8u
static const uint8_t k_snapshot_magic[SNAPSHOT_MAGIC_LEN] = {
    'X', 'G', 'S', 'N', 'A', 'P', '0', '1',
};

#define SNAPSHOT_COMPRESS_LEVEL 3
#define SNAPSHOT_CHUNK (64u << 10)

static void set_detail(char *detail, size_t detail_size, const char *text)
{
    if (detail != NULL && detail_size > 0) {
        snprintf(detail, detail_size, "%s", text);
    }
}

static void put_be32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v >> 24);
    p[1] = (uint8_t)(v >> 16);
    p[2] = (uint8_t)(v >> 8);
    p[3] = (uint8_t)v;
}

static void put_be64(uint8_t *p, uint64_t v)
{
    put_be32(p, (uint32_t)(v >> 32));
    put_be32(p + 4, (uint32_t)v);
}

static uint32_t get_be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) |
           ((uint32_t)p[2] << 8) | (uint32_t)p[3];
}

static uint64_t get_be64(const uint8_t *p)
{
    return ((uint64_t)get_be32(p) << 32) | get_be32(p + 4);
}

/* ---- SHA-256 ------------------------------------------------------------- */

static const uint32_t k_sha256_round[64] = {
    0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u, 0x3956c25bu,
    0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u, 0xd807aa98u, 0x12835b01u,
    0x243185beu, 0x550c7dc3u, 0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u,
    0xc19bf174u, 0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu,
    0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau, 0x983e5152u,
    0xa831c66du, 0xb00327c8u, 0xbf597fc7u, 0xc6e00bf3u, 0xd5a79147u,
    0x06ca6351u, 0x14292967u, 0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu,
    0x53380d13u, 0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
    0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u, 0xd192e819u,
    0xd6990624u, 0xf40e3585u, 0x106aa070u, 0x19a4c116u, 0x1e376c08u,
    0x2748774cu, 0x34b0bcb5u, 0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu,
    0x682e6ff3u, 0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u,
    0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u,
};

static uint32_t rotr32(uint32_t v, unsigned n)
{
    return (v >> n) | (v << (32u - n));
}

static void sha256_block(XGridSha256 *ctx, const uint8_t block[64])
{
    uint32_t w[64];
    for (unsigned i = 0; i < 16; i++) {
        const uint8_t *p = block + i * 4;
        w[i] = ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) |
               ((uint32_t)p[2] << 8) | (uint32_t)p[3];
    }
    for (unsigned i = 16; i < 64; i++) {
        const uint32_t s0 =
            rotr32(w[i - 15], 7) ^ rotr32(w[i - 15], 18) ^ (w[i - 15] >> 3);
        const uint32_t s1 =
            rotr32(w[i - 2], 17) ^ rotr32(w[i - 2], 19) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    uint32_t a = ctx->state[0], b = ctx->state[1], c = ctx->state[2],
             d = ctx->state[3], e = ctx->state[4], f = ctx->state[5],
             g = ctx->state[6], h = ctx->state[7];
    for (unsigned i = 0; i < 64; i++) {
        const uint32_t s1 = rotr32(e, 6) ^ rotr32(e, 11) ^ rotr32(e, 25);
        const uint32_t ch = (e & f) ^ (~e & g);
        const uint32_t t1 = h + s1 + ch + k_sha256_round[i] + w[i];
        const uint32_t s0 = rotr32(a, 2) ^ rotr32(a, 13) ^ rotr32(a, 22);
        const uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
        const uint32_t t2 = s0 + maj;
        h = g;
        g = f;
        f = e;
        e = d + t1;
        d = c;
        c = b;
        b = a;
        a = t1 + t2;
    }
    ctx->state[0] += a;
    ctx->state[1] += b;
    ctx->state[2] += c;
    ctx->state[3] += d;
    ctx->state[4] += e;
    ctx->state[5] += f;
    ctx->state[6] += g;
    ctx->state[7] += h;
}

void xgrid_sha256_init(XGridSha256 *ctx)
{
    memset(ctx, 0, sizeof(*ctx));
    ctx->state[0] = 0x6a09e667u;
    ctx->state[1] = 0xbb67ae85u;
    ctx->state[2] = 0x3c6ef372u;
    ctx->state[3] = 0xa54ff53au;
    ctx->state[4] = 0x510e527fu;
    ctx->state[5] = 0x9b05688cu;
    ctx->state[6] = 0x1f83d9abu;
    ctx->state[7] = 0x5be0cd19u;
}

void xgrid_sha256_update(XGridSha256 *ctx, const void *data, size_t len)
{
    const uint8_t *p = data;
    ctx->bits += (uint64_t)len * 8u;
    while (len > 0) {
        const size_t take = len < sizeof(ctx->block) - ctx->used ?
                                len :
                                sizeof(ctx->block) - ctx->used;
        memcpy(ctx->block + ctx->used, p, take);
        ctx->used += take;
        p += take;
        len -= take;
        if (ctx->used == sizeof(ctx->block)) {
            sha256_block(ctx, ctx->block);
            ctx->used = 0;
        }
    }
}

void xgrid_sha256_final(XGridSha256 *ctx, uint8_t digest[32])
{
    const uint64_t bits = ctx->bits;
    ctx->block[ctx->used++] = 0x80;
    if (ctx->used > 56) {
        memset(ctx->block + ctx->used, 0, sizeof(ctx->block) - ctx->used);
        sha256_block(ctx, ctx->block);
        ctx->used = 0;
    }
    memset(ctx->block + ctx->used, 0, 56 - ctx->used);
    for (unsigned i = 0; i < 8; i++) {
        ctx->block[56 + i] = (uint8_t)(bits >> (56u - i * 8u));
    }
    sha256_block(ctx, ctx->block);
    for (unsigned i = 0; i < 8; i++) {
        digest[i * 4] = (uint8_t)(ctx->state[i] >> 24);
        digest[i * 4 + 1] = (uint8_t)(ctx->state[i] >> 16);
        digest[i * 4 + 2] = (uint8_t)(ctx->state[i] >> 8);
        digest[i * 4 + 3] = (uint8_t)ctx->state[i];
    }
    memset(ctx, 0, sizeof(*ctx));
}

void xgrid_sha256_hash(const void *data, size_t len, uint8_t digest[32])
{
    XGridSha256 ctx;
    xgrid_sha256_init(&ctx);
    xgrid_sha256_update(&ctx, data, len);
    xgrid_sha256_final(&ctx, digest);
}

/* ---- container ----------------------------------------------------------- */

bool xgrid_snapshot_has_magic(const uint8_t *data, size_t len)
{
    return data != NULL && len >= SNAPSHOT_MAGIC_LEN &&
           memcmp(data, k_snapshot_magic, SNAPSHOT_MAGIC_LEN) == 0;
}

bool xgrid_snapshot_header_pack(const XGridSnapshotHeader *header,
                                uint8_t out[XGRID_SNAPSHOT_HEADER_SIZE])
{
    if (header == NULL || out == NULL ||
        header->version != XGRID_SNAPSHOT_VERSION ||
        header->flags != XGRID_SNAPSHOT_FLAG_ZLIB ||
        header->original_size > XGRID_SNAPSHOT_MAX_ORIGINAL ||
        header->stored_size > XGRID_SNAPSHOT_MAX_STORED) {
        return false;
    }
    memcpy(out, k_snapshot_magic, SNAPSHOT_MAGIC_LEN);
    put_be32(out + 8, header->version);
    put_be32(out + 12, header->flags);
    put_be64(out + 16, header->original_size);
    put_be64(out + 24, header->stored_size);
    memcpy(out + 32, header->sha256, 32);
    return true;
}

bool xgrid_snapshot_header_unpack(const uint8_t *data, size_t len,
                                  XGridSnapshotHeader *header, char *detail,
                                  size_t detail_size)
{
    if (data == NULL || len < XGRID_SNAPSHOT_HEADER_SIZE ||
        !xgrid_snapshot_has_magic(data, len)) {
        set_detail(detail, detail_size, "not an XGrid snapshot container");
        return false;
    }
    if (header == NULL) {
        set_detail(detail, detail_size, "missing header output");
        return false;
    }
    header->version = get_be32(data + 8);
    header->flags = get_be32(data + 12);
    header->original_size = get_be64(data + 16);
    header->stored_size = get_be64(data + 24);
    memcpy(header->sha256, data + 32, 32);
    if (header->version != XGRID_SNAPSHOT_VERSION) {
        set_detail(detail, detail_size,
                   "unsupported snapshot container version");
        return false;
    }
    if (header->flags != XGRID_SNAPSHOT_FLAG_ZLIB) {
        set_detail(detail, detail_size,
                   "unsupported snapshot compression flags");
        return false;
    }
    if (header->original_size > XGRID_SNAPSHOT_MAX_ORIGINAL) {
        set_detail(detail, detail_size, "snapshot original size is too large");
        return false;
    }
    if (header->stored_size > XGRID_SNAPSHOT_MAX_STORED ||
        header->stored_size > SIZE_MAX) {
        set_detail(detail, detail_size, "snapshot stored size is too large");
        return false;
    }
    return true;
}

typedef struct OutBuffer {
    uint8_t *data;
    size_t len;
    size_t cap;
} OutBuffer;

static bool out_reserve(OutBuffer *out, size_t extra)
{
    if (out->len + extra <= out->cap) {
        return true;
    }
    size_t cap = out->cap ? out->cap : SNAPSHOT_CHUNK;
    while (cap < out->len + extra) {
        if (cap > SIZE_MAX / 2) {
            return false;
        }
        cap *= 2;
    }
    uint8_t *next = realloc(out->data, cap);
    if (next == NULL) {
        return false;
    }
    out->data = next;
    out->cap = cap;
    return true;
}

bool xgrid_snapshot_encode_parts(const uint8_t *const *parts,
                                 const size_t *lengths, size_t nparts,
                                 uint8_t **out, size_t *out_len, char *detail,
                                 size_t detail_size)
{
    if (out == NULL || out_len == NULL ||
        (nparts > 0 && (parts == NULL || lengths == NULL))) {
        set_detail(detail, detail_size, "invalid encoder arguments");
        return false;
    }
    *out = NULL;
    *out_len = 0;
    uint64_t original = 0;
    for (size_t i = 0; i < nparts; i++) {
        if (lengths[i] > XGRID_SNAPSHOT_MAX_ORIGINAL - original) {
            set_detail(detail, detail_size, "snapshot payload is too large");
            return false;
        }
        original += lengths[i];
    }
    uint8_t digest[32];
    XGridSha256 sha;
    xgrid_sha256_init(&sha);
    for (size_t i = 0; i < nparts; i++) {
        if (lengths[i] != 0) {
            xgrid_sha256_update(&sha, parts[i], lengths[i]);
        }
    }
    xgrid_sha256_final(&sha, digest);

    OutBuffer buf = { 0 };
    if (!out_reserve(&buf, XGRID_SNAPSHOT_HEADER_SIZE + 1024)) {
        set_detail(detail, detail_size, "out of memory");
        return false;
    }
    buf.len = XGRID_SNAPSHOT_HEADER_SIZE;

    z_stream z;
    memset(&z, 0, sizeof(z));
    if (deflateInit(&z, SNAPSHOT_COMPRESS_LEVEL) != Z_OK) {
        set_detail(detail, detail_size, "zlib initialisation failed");
        free(buf.data);
        return false;
    }
    bool ok = true;
    for (size_t i = 0; ok && i < nparts; i++) {
        const uint8_t *p = parts[i];
        size_t left = lengths[i];
        while (ok && left > 0) {
            const size_t take = left > (1u << 30) ? (1u << 30) : left;
            z.next_in = (Bytef *)(uintptr_t)p;
            z.avail_in = (uInt)take;
            while (ok && z.avail_in > 0) {
                if (!out_reserve(&buf, SNAPSHOT_CHUNK)) {
                    ok = false;
                    break;
                }
                z.next_out = buf.data + buf.len;
                z.avail_out = (uInt)(buf.cap - buf.len < SNAPSHOT_CHUNK ?
                                         buf.cap - buf.len :
                                         SNAPSHOT_CHUNK);
                const int rc = deflate(&z, Z_NO_FLUSH);
                if (rc != Z_OK) {
                    set_detail(detail, detail_size,
                               "snapshot compression failed");
                    ok = false;
                    break;
                }
                buf.len = (size_t)(z.next_out - buf.data);
            }
            p += take;
            left -= take;
        }
    }
    while (ok) {
        if (!out_reserve(&buf, SNAPSHOT_CHUNK)) {
            set_detail(detail, detail_size, "out of memory");
            ok = false;
            break;
        }
        z.next_out = buf.data + buf.len;
        z.avail_out =
            (uInt)(buf.cap - buf.len < SNAPSHOT_CHUNK ? buf.cap - buf.len :
                                                        SNAPSHOT_CHUNK);
        const int rc = deflate(&z, Z_FINISH);
        buf.len = (size_t)(z.next_out - buf.data);
        if (rc == Z_STREAM_END) {
            break;
        }
        if (rc != Z_OK && rc != Z_BUF_ERROR) {
            set_detail(detail, detail_size, "snapshot compression failed");
            ok = false;
            break;
        }
    }
    deflateEnd(&z);
    if (!ok) {
        free(buf.data);
        return false;
    }
    XGridSnapshotHeader header;
    header.version = XGRID_SNAPSHOT_VERSION;
    header.flags = XGRID_SNAPSHOT_FLAG_ZLIB;
    header.original_size = original;
    header.stored_size = buf.len - XGRID_SNAPSHOT_HEADER_SIZE;
    memcpy(header.sha256, digest, sizeof(digest));
    if (!xgrid_snapshot_header_pack(&header, buf.data)) {
        set_detail(detail, detail_size, "snapshot header is invalid");
        free(buf.data);
        return false;
    }
    *out = buf.data;
    *out_len = buf.len;
    return true;
}

bool xgrid_snapshot_decode_payload(
    const uint8_t header_data[XGRID_SNAPSHOT_HEADER_SIZE],
    const uint8_t *stored, size_t stored_len, uint8_t **out, size_t *out_len,
    char *detail, size_t detail_size)
{
    if (out == NULL || out_len == NULL) {
        set_detail(detail, detail_size, "invalid decoder arguments");
        return false;
    }
    *out = NULL;
    *out_len = 0;
    XGridSnapshotHeader header;
    if (!xgrid_snapshot_header_unpack(header_data, XGRID_SNAPSHOT_HEADER_SIZE,
                                      &header, detail, detail_size)) {
        return false;
    }
    if (header.stored_size != stored_len) {
        set_detail(detail, detail_size,
                   "stored size does not match the payload");
        return false;
    }
    if (stored_len > 0 && stored == NULL) {
        set_detail(detail, detail_size, "missing stored payload");
        return false;
    }
    const size_t original = (size_t)header.original_size;
    /* One spare byte lets inflate reach the stream end when the output is
       exactly full; any extra produced byte is rejected below. */
    uint8_t *plain = malloc(original + 1);
    if (plain == NULL) {
        set_detail(detail, detail_size, "out of memory");
        return false;
    }
    z_stream z;
    memset(&z, 0, sizeof(z));
    if (inflateInit(&z) != Z_OK) {
        set_detail(detail, detail_size, "zlib initialisation failed");
        free(plain);
        return false;
    }
    bool ok = false;
    z.next_in = (Bytef *)(uintptr_t)stored;
    z.avail_in = (uInt)(stored_len > UINT32_MAX ? UINT32_MAX : stored_len);
    size_t consumed = (size_t)z.avail_in;
    size_t produced = 0;
    for (;;) {
        if (z.avail_in == 0 && consumed < stored_len) {
            const size_t left = stored_len - consumed;
            const size_t take = left > UINT32_MAX ? UINT32_MAX : left;
            z.next_in = (Bytef *)(uintptr_t)(stored + consumed);
            z.avail_in = (uInt)take;
            consumed += take;
        }
        if (produced > original) {
            set_detail(detail, detail_size,
                       "snapshot is larger than its header");
            break;
        }
        z.next_out = plain + produced;
        const size_t room = original + 1 - produced;
        z.avail_out = (uInt)(room > UINT32_MAX ? UINT32_MAX : room);
        const int rc = inflate(&z, Z_NO_FLUSH);
        produced = (size_t)(z.next_out - plain);
        if (produced > original) {
            set_detail(detail, detail_size,
                       "snapshot is larger than its header");
            break;
        }
        if (rc == Z_STREAM_END) {
            ok = produced == original && z.avail_in == 0 &&
                 consumed == stored_len;
            if (!ok) {
                set_detail(detail, detail_size,
                           "snapshot size or trailing data does not match");
            }
            break;
        }
        if (rc != Z_OK) {
            set_detail(detail, detail_size, "compressed snapshot is damaged");
            break;
        }
        if (z.avail_out != 0 && (z.avail_in == 0 && consumed == stored_len)) {
            set_detail(detail, detail_size, "compressed snapshot is truncated");
            break;
        }
    }
    inflateEnd(&z);
    if (ok) {
        uint8_t digest[32];
        xgrid_sha256_hash(plain, original, digest);
        if (memcmp(digest, header.sha256, sizeof(digest)) != 0) {
            set_detail(detail, detail_size,
                       "integrity check failed (SHA-256 mismatch)");
            ok = false;
        }
    }
    if (!ok) {
        free(plain);
        return false;
    }
    *out = plain;
    *out_len = original;
    return true;
}

bool xgrid_snapshot_decode(const uint8_t *data, size_t data_len, uint8_t **out,
                           size_t *out_len, char *detail, size_t detail_size)
{
    if (out == NULL || out_len == NULL) {
        set_detail(detail, detail_size, "invalid decoder arguments");
        return false;
    }
    *out = NULL;
    *out_len = 0;
    if (data == NULL || data_len < XGRID_SNAPSHOT_HEADER_SIZE) {
        set_detail(detail, detail_size, "snapshot container is truncated");
        return false;
    }
    return xgrid_snapshot_decode_payload(data,
                                         data + XGRID_SNAPSHOT_HEADER_SIZE,
                                         data_len - XGRID_SNAPSHOT_HEADER_SIZE,
                                         out, out_len, detail, detail_size);
}
