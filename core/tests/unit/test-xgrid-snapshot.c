/*
 * XGrid snapshot container tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */
#include "qemu/osdep.h"
#include "xgrid-core/snapshot/xgrid-snapshot-format.h"

#include <stdlib.h>
#include <string.h>

static void hex_of(const uint8_t digest[32], char out[65])
{
    static const char digits[] = "0123456789abcdef";
    for (int i = 0; i < 32; i++) {
        out[i * 2] = digits[digest[i] >> 4];
        out[i * 2 + 1] = digits[digest[i] & 15];
    }
    out[64] = 0;
}

static void test_sha256_vectors(void)
{
    uint8_t digest[32];
    char hex[65];

    xgrid_sha256_hash("abc", 3, digest);
    hex_of(digest, hex);
    g_assert_cmpstr(hex, ==,
                    "ba7816bf8f01cfea414140de5dae2223"
                    "b00361a396177a9cb410ff61f20015ad");
    xgrid_sha256_hash("", 0, digest);
    hex_of(digest, hex);
    g_assert_cmpstr(hex, ==,
                    "e3b0c44298fc1c149afbf4c8996fb924"
                    "27ae41e4649b934ca495991b7852b855");
}

static void test_roundtrip(void)
{
    static const char small[] = "XGrid snapshot payload";
    uint8_t *encoded = NULL;
    size_t encoded_len = 0;
    char detail[XGRID_SNAPSHOT_DETAIL_SIZE];
    uint8_t *decoded = NULL;
    size_t decoded_len = 0;

    g_assert_true(xgrid_snapshot_encode_parts(
        (const uint8_t *[]){ (const uint8_t *)small }, (const size_t[]){ sizeof(small) - 1 },
        1, &encoded, &encoded_len, detail, sizeof(detail)));
    g_assert_nonnull(encoded);
    g_assert_cmpuint(encoded_len, >, XGRID_SNAPSHOT_HEADER_SIZE);
    g_assert_true(xgrid_snapshot_has_magic(encoded, encoded_len));
    XGridSnapshotHeader header;
    g_assert_true(xgrid_snapshot_header_unpack(encoded, encoded_len, &header, detail,
                                               sizeof(detail)));
    g_assert_cmpuint(header.version, ==, XGRID_SNAPSHOT_VERSION);
    g_assert_cmpuint(header.flags, ==, XGRID_SNAPSHOT_FLAG_ZLIB);
    g_assert_cmpuint(header.original_size, ==, sizeof(small) - 1);
    g_assert_cmpuint(header.stored_size, ==, encoded_len - XGRID_SNAPSHOT_HEADER_SIZE);
    g_assert_true(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                        detail, sizeof(detail)));
    g_assert_cmpuint(decoded_len, ==, sizeof(small) - 1);
    g_assert_cmpmem(decoded, decoded_len, small, sizeof(small) - 1);
    free(decoded);
    free(encoded);

    /* Multi-part input and compression of repetitive state data. */
    size_t big_len = 1u << 20;
    uint8_t *big = g_malloc(big_len);
    for (size_t i = 0; i < big_len; i++) {
        big[i] = (uint8_t)((i / 17u) & 7u);
    }
    const size_t part0 = big_len / 3;
    const size_t part1 = big_len / 6;
    const uint8_t *parts[3] = { big, big + part0, big + part0 + part1 };
    const size_t lengths[3] = { part0, part1, big_len - part0 - part1 };
    g_assert_true(xgrid_snapshot_encode_parts(parts, lengths, 3, &encoded, &encoded_len,
                                              detail, sizeof(detail)));
    g_assert_cmpuint(encoded_len, <, big_len);
    g_assert_true(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                        detail, sizeof(detail)));
    g_assert_cmpuint(decoded_len, ==, big_len);
    for (size_t i = 0; i < big_len; i++) {
        if (decoded[i] != big[i]) {
            g_assert_cmpuint(i, ==, big_len);
        }
    }
    free(decoded);
    free(encoded);
    g_free(big);

    /* Empty payload. */
    g_assert_true(xgrid_snapshot_encode_parts(NULL, NULL, 0, &encoded, &encoded_len,
                                              detail, sizeof(detail)));
    g_assert_true(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                        detail, sizeof(detail)));
    g_assert_cmpuint(decoded_len, ==, 0);
    free(decoded);
    free(encoded);
}

static void test_rejects_damage(void)
{
    uint8_t payload[4096];
    for (size_t i = 0; i < sizeof(payload); i++) {
        payload[i] = (uint8_t)(i * 37u);
    }
    uint8_t *encoded = NULL;
    size_t encoded_len = 0;
    char detail[XGRID_SNAPSHOT_DETAIL_SIZE];
    const uint8_t *payload_ptr = payload;
    const size_t payload_len = sizeof(payload);
    g_assert_true(xgrid_snapshot_encode_parts(&payload_ptr, &payload_len, 1,
                                              &encoded, &encoded_len, detail,
                                              sizeof(detail)));

    uint8_t *decoded = NULL;
    size_t decoded_len = 0;

    /* Bit flip in the stored zlib payload. */
    encoded[encoded_len - 3] ^= 0x40;
    g_assert_false(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                         detail, sizeof(detail)));
    g_assert_true(detail[0] != '\0');
    encoded[encoded_len - 3] ^= 0x40;

    /* Truncated payload and header. */
    g_assert_false(xgrid_snapshot_decode(encoded, encoded_len - 1, &decoded, &decoded_len,
                                         detail, sizeof(detail)));
    g_assert_false(xgrid_snapshot_decode(encoded, 12, &decoded, &decoded_len,
                                         detail, sizeof(detail)));

    /* Tampered digest fails the explicit integrity check. */
    uint8_t saved = encoded[35];
    encoded[35] ^= 1;
    g_assert_false(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                         detail, sizeof(detail)));
    g_assert_nonnull(strstr(detail, "integrity"));
    encoded[35] = saved;

    /* Unsupported version/flags are rejected. */
    saved = encoded[8 + 3];
    encoded[8 + 3] = 2;
    g_assert_false(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                         detail, sizeof(detail)));
    encoded[8 + 3] = saved;
    saved = encoded[15];
    encoded[15] = 2;
    g_assert_false(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                         detail, sizeof(detail)));
    encoded[15] = saved;

    /* The original container still decodes. */
    g_assert_true(xgrid_snapshot_decode(encoded, encoded_len, &decoded, &decoded_len,
                                        detail, sizeof(detail)));
    g_assert_cmpuint(decoded_len, ==, sizeof(payload));
    free(decoded);
    free(encoded);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/snapshot/sha256", test_sha256_vectors);
    g_test_add_func("/xgrid/snapshot/roundtrip", test_roundtrip);
    g_test_add_func("/xgrid/snapshot/damage", test_rejects_damage);
    return g_test_run();
}
