/*
 * XGrid Xbox DVD authentication tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "qemu/bswap.h"

#include "../../xgrid-core/media/xgrid-dvd-auth.h"

static const uint8_t k_expected_digest[20] = {
    0x53, 0xcb, 0x3f, 0xb1, 0xfc, 0x56, 0x28, 0x64, 0x4d, 0xa6,
    0x9c, 0x37, 0xe6, 0x81, 0x2b, 0xe8, 0x08, 0xd7, 0x27, 0xce,
};

static const uint8_t k_expected_signature[256] = {
    0x24, 0xb0, 0xa8, 0x13, 0x21, 0x8e, 0x5d, 0x43, 0x65, 0xc1, 0x9a, 0x5b,
    0xbb, 0xf1, 0x3b, 0xd5, 0x25, 0x98, 0xfc, 0x72, 0xa9, 0x1f, 0x40, 0x5d,
    0xca, 0x60, 0x2d, 0x49, 0x75, 0x23, 0xa6, 0xc1, 0x57, 0x48, 0x9f, 0xec,
    0x4d, 0x99, 0x81, 0x70, 0x04, 0x4e, 0x44, 0x62, 0x8e, 0xc1, 0x80, 0x9e,
    0x57, 0x28, 0xc1, 0xc2, 0x88, 0x61, 0x53, 0x77, 0xe1, 0x29, 0x62, 0x03,
    0x1e, 0xfb, 0x2b, 0xed, 0x97, 0x77, 0x56, 0xab, 0x46, 0x8c, 0xfa, 0x12,
    0x24, 0xc0, 0xbe, 0xf2, 0xc3, 0x3b, 0x31, 0x2d, 0xd2, 0x02, 0x7f, 0xaf,
    0x97, 0x7f, 0x8b, 0x79, 0xcf, 0x00, 0x9d, 0x5f, 0x06, 0x9b, 0x82, 0x97,
    0x71, 0x1e, 0x95, 0x3e, 0xda, 0xbb, 0x7b, 0x96, 0xc6, 0x9e, 0x96, 0xd0,
    0x73, 0x87, 0x4a, 0xa1, 0x5f, 0xde, 0x95, 0xbb, 0x52, 0x79, 0x62, 0xb2,
    0xde, 0xf0, 0x67, 0x0f, 0x51, 0x8a, 0xf2, 0xb3, 0x87, 0xae, 0x12, 0xa9,
    0x41, 0x0b, 0x9c, 0x09, 0xe7, 0xda, 0xb0, 0xfa, 0x72, 0x46, 0xa2, 0xcd,
    0x8d, 0x67, 0x83, 0x3a, 0x02, 0x94, 0xf3, 0xcf, 0x6f, 0x9e, 0xbd, 0xa2,
    0xce, 0x91, 0xbb, 0x0e, 0x37, 0x96, 0x7c, 0xb8, 0x9a, 0x4a, 0x80, 0xcc,
    0xb3, 0xd8, 0xe6, 0xa9, 0x77, 0x9a, 0xcf, 0xbd, 0xe4, 0xa6, 0x83, 0xf1,
    0xc4, 0xe9, 0xa0, 0x29, 0x43, 0x9e, 0xae, 0xe9, 0x2d, 0x29, 0x1a, 0xd7,
    0x8c, 0xea, 0xfd, 0x09, 0xda, 0x0e, 0x61, 0x91, 0x41, 0x23, 0xd1, 0x54,
    0x09, 0xb3, 0x18, 0xc1, 0xe6, 0x67, 0x1b, 0x25, 0x8d, 0xca, 0x10, 0x6b,
    0x50, 0x69, 0x11, 0x8d, 0x1b, 0x05, 0x73, 0x0e, 0x26, 0x73, 0x10, 0xb8,
    0x79, 0x48, 0xfd, 0x9b, 0xa7, 0x26, 0x06, 0x24, 0xd4, 0xc0, 0xb6, 0x5a,
    0x1e, 0x85, 0x28, 0xeb, 0xb1, 0xe5, 0x12, 0x87, 0x75, 0xd6, 0xb2, 0x5b,
    0xe8, 0xec, 0x00, 0x2e,
};

static void test_mode_sense_page(void)
{
    XGridDvdAuthState state;
    uint8_t buffer[XGRID_DVD_AUTH_MODE_SENSE_SIZE];
    uint8_t select[XGRID_DVD_AUTH_MODE_SENSE_SIZE];
    uint32_t response;

    xgrid_dvd_auth_reset(&state);
    memset(buffer, 0xaa, sizeof(buffer));
    xgrid_dvd_auth_mode_sense(&state, buffer);

    g_assert_cmpuint(buffer[0], ==, 0);
    g_assert_cmpuint(buffer[1], ==, XGRID_DVD_AUTH_MODE_SENSE_SIZE - 2);
    g_assert_cmpuint(buffer[2], ==, 0x70);
    g_assert_cmpuint(buffer[8], ==, XGRID_DVD_AUTH_MODE_SENSE_PAGE);
    g_assert_cmpuint(buffer[9], ==, 0x12);
    g_assert_cmpuint(buffer[10], ==, 1);
    g_assert_cmpuint(buffer[11], ==, 1);
    g_assert_cmpuint(buffer[12], ==, 1);
    g_assert_cmpuint(buffer[13], ==, 0xd1);
    g_assert_cmpuint(buffer[14], ==, 2);
    g_assert_cmpuint(ldl_le_p(buffer + 20), ==, 0);

    memset(select, 0, sizeof(select));
    select[1] = XGRID_DVD_AUTH_MODE_SENSE_SIZE - 2;
    select[8] = XGRID_DVD_AUTH_MODE_SENSE_PAGE;
    select[9] = XGRID_DVD_AUTH_PAGE_SIZE - 2;
    select[10] = 0;
    select[15] = 7;
    stl_le_p(select + 16, 0x12345678u);
    g_assert_true(xgrid_dvd_auth_mode_select(&state, select, sizeof(select)));

    xgrid_dvd_auth_mode_sense(&state, buffer);
    response = xgrid_dvd_auth_challenge_response(7);
    g_assert_cmpuint(buffer[10], ==, 0);
    g_assert_cmpuint(buffer[12], ==, 1);
    g_assert_cmpuint(buffer[15], ==, 7);
    g_assert_cmpuint(ldl_le_p(buffer + 16), ==, 0x12345678u);
    g_assert_cmpuint(ldl_le_p(buffer + 20), ==, response);
    g_assert_cmpuint(response, !=, 0);

    select[10] = 1;
    g_assert_true(xgrid_dvd_auth_mode_select(&state, select, sizeof(select)));
    xgrid_dvd_auth_mode_sense(&state, buffer);
    g_assert_cmpuint(buffer[10], ==, 1);
    g_assert_cmpuint(ldl_le_p(buffer + 20), ==, response);

    select[8] = 0x3d;
    g_assert_false(xgrid_dvd_auth_mode_select(&state, select, sizeof(select)));
}

static void rc4_crypt(uint8_t *data, size_t length, const uint8_t *key,
                      size_t key_length)
{
    uint8_t s[256];
    uint8_t i;
    uint8_t j = 0;

    for (unsigned int n = 0; n < 256; n++) {
        s[n] = (uint8_t)n;
    }
    for (unsigned int n = 0; n < 256; n++) {
        j = (uint8_t)(j + s[n] + key[n % key_length]);
        uint8_t tmp = s[n];
        s[n] = s[j];
        s[j] = tmp;
    }
    i = 0;
    j = 0;
    for (size_t n = 0; n < length; n++) {
        i = (uint8_t)(i + 1);
        j = (uint8_t)(j + s[i]);
        uint8_t tmp = s[i];
        s[i] = s[j];
        s[j] = tmp;
        data[n] ^= s[(uint8_t)(s[i] + s[j])];
    }
}

static void test_challenge_table(void)
{
    uint8_t buffer[XGRID_DVD_AUTH_SECURITY_SIZE];
    uint8_t key[20];
    gsize key_length = sizeof(key);
    GChecksum *checksum;
    uint8_t *table;

    memset(buffer, 0, sizeof(buffer));
    g_assert_true(xgrid_dvd_auth_security_sector(
        buffer, sizeof(buffer), 0x3fb8c76fu));
    g_assert_cmpuint(buffer[772], ==, 1);
    g_assert_cmpuint(buffer[773], ==, XGRID_DVD_AUTH_CHALLENGE_COUNT);

    checksum = g_checksum_new(G_CHECKSUM_SHA1);
    g_assert_nonnull(checksum);
    g_checksum_update(checksum, buffer + 1187, 44);
    g_checksum_get_digest(checksum, key, &key_length);
    g_checksum_free(checksum);
    g_assert_cmpuint(key_length, ==, sizeof(key));

    table = buffer + 774;
    rc4_crypt(table, XGRID_DVD_AUTH_CHALLENGE_COUNT * 11, key, 7);
    for (unsigned int i = 0; i < XGRID_DVD_AUTH_CHALLENGE_COUNT; i++) {
        const uint8_t *entry = table + i * 11;
        g_assert_cmpuint(entry[0], ==, 1);
        g_assert_cmpuint(entry[1], ==, i);
        g_assert_cmpuint(ldl_le_p(entry + 7),
                         ==, xgrid_dvd_auth_challenge_response(i));
    }
}

static void test_security_sector(void)
{
    uint8_t buffer[XGRID_DVD_AUTH_SECURITY_SIZE];
    const uint32_t timestamp = 0x3fb8c76fu;

    memset(buffer, 0xaa, sizeof(buffer));
    g_assert_true(
        xgrid_dvd_auth_security_sector(buffer, sizeof(buffer), timestamp));
    g_assert_cmpuint(buffer[0], ==, 0x06);
    g_assert_cmpuint(buffer[1], ==, 0x62);
    g_assert_cmpuint(buffer[0x4ab], ==, 0x6f);
    g_assert_cmpuint(buffer[0x4ac], ==, 0xc7);
    g_assert_cmpuint(buffer[0x4ad], ==, 0xb8);
    g_assert_cmpuint(buffer[0x4ae], ==, 0x3f);
    g_assert_true(memcmp(buffer + 0x4cf, k_expected_digest,
                         sizeof(k_expected_digest)) == 0);
    g_assert_true(memcmp(buffer + 0x4e3, k_expected_signature,
                         sizeof(k_expected_signature)) == 0);

    g_assert_false(xgrid_dvd_auth_security_sector(
        buffer, XGRID_DVD_AUTH_SECURITY_MIN - 1, timestamp));
}

static void test_public_key(void)
{
    uint8_t blob[XGRID_DVD_AUTH_KEY_SIZE];

    memset(blob, 0, sizeof(blob));
    xgrid_dvd_auth_public_key(blob);

    g_assert_true(memcmp(blob, "RSA1", 4) == 0);
    g_assert_cmpuint(ldl_le_p(blob + 4), ==, 0x108);
    g_assert_cmpuint(ldl_le_p(blob + 8), ==, 2048);
    g_assert_cmpuint(ldl_le_p(blob + 12), ==, 255);
    g_assert_cmpuint(ldl_le_p(blob + 16), ==, 65537);
    g_assert_false(xgrid_dvd_auth_is_known_key(blob));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/dvd-auth/mode-sense", test_mode_sense_page);
    g_test_add_func("/xgrid/dvd-auth/challenge-table", test_challenge_table);
    g_test_add_func("/xgrid/dvd-auth/security-sector", test_security_sector);
    g_test_add_func("/xgrid/dvd-auth/public-key", test_public_key);
    return g_test_run();
}
