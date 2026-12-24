/*
 * XGrid shader cache file format tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/gl/xgrid-shader-cache.h"

#define TEST_STATE_SIZE 32
#define TEST_PROGRAM_SIZE 64

static GByteArray *make_record(void)
{
    guint8 state[TEST_STATE_SIZE];
    guint8 program[TEST_PROGRAM_SIZE];

    for (size_t i = 0; i < sizeof(state); i++) {
        state[i] = (guint8)(i * 7 + 1);
    }
    for (size_t i = 0; i < sizeof(program); i++) {
        program[i] = (guint8)(i * 11 + 3);
    }

    return xgrid_shader_cache_serialize(
        "xgrid-test", "Test Vendor", "4.0 Test", 0x12345678u, state,
        sizeof(state), program, sizeof(program));
}

static XGridShaderCacheResult parse_record(const guint8 *data, size_t size,
                                           guint8 *state, size_t state_size,
                                           size_t max_program_size,
                                           uint32_t *format, guint8 **program,
                                           size_t *program_size)
{
    return xgrid_shader_cache_parse(
        data, size, "xgrid-test", "Test Vendor", "4.0 Test", state, state_size,
        max_program_size, format, program, program_size);
}

static void assert_invalid(const guint8 *data, size_t size,
                           guint8 *state, size_t state_size)
{
    uint32_t format = 0;
    guint8 *program = NULL;
    size_t program_size = 0;

    g_assert_cmpuint(parse_record(data, size, state, state_size,
                                  XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE, &format,
                                  &program, &program_size),
                     ==, XGRID_SHADER_CACHE_INVALID);
    g_assert_null(program);
    g_assert_cmpuint(program_size, ==, 0);
}

static void test_roundtrip(void)
{
    GByteArray *record = make_record();
    guint8 state[TEST_STATE_SIZE] = { 0 };
    guint8 *program = NULL;
    size_t program_size = 0;
    uint32_t format = 0;

    g_assert_nonnull(record);
    g_assert_cmpuint(parse_record(record->data, record->len, state,
                                  sizeof(state), XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE,
                                  &format, &program, &program_size),
                     ==, XGRID_SHADER_CACHE_OK);
    g_assert_cmpuint(format, ==, 0x12345678u);
    g_assert_cmpuint(program_size, ==, TEST_PROGRAM_SIZE);
    g_assert_nonnull(program);
    for (size_t i = 0; i < sizeof(state); i++) {
        g_assert_cmpuint(state[i], ==, (guint8)(i * 7 + 1));
    }
    for (size_t i = 0; i < program_size; i++) {
        g_assert_cmpuint(program[i], ==, (guint8)(i * 11 + 3));
    }
    g_free(program);
    g_byte_array_free(record, TRUE);
}

static void test_policy_violations(void)
{
    GByteArray *record = make_record();
    guint8 state[TEST_STATE_SIZE];
    guint8 *program = NULL;
    size_t program_size = 0;
    uint32_t format = 0;

    g_assert_cmpuint(parse_record(record->data, record->len, state,
                                  sizeof(state), XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE,
                                  &format, &program, &program_size),
                     ==, XGRID_SHADER_CACHE_OK);
    g_free(program);
    program = NULL;

    /* A smaller budget skips the record without treating it as corrupt. */
    g_assert_cmpuint(parse_record(record->data, record->len, state,
                                  sizeof(state), TEST_PROGRAM_SIZE - 1,
                                  &format, &program, &program_size),
                     ==, XGRID_SHADER_CACHE_TOO_LARGE);
    g_assert_null(program);
    g_assert_cmpuint(program_size, ==, 0);

    /* Wrong state layout, wrong metadata, truncation and trailing bytes. */
    assert_invalid(record->data, record->len, state, sizeof(state) - 1);
    g_assert_cmpuint(xgrid_shader_cache_parse(
                         record->data, record->len, "wrong", "Test Vendor",
                         "4.0 Test", state, sizeof(state),
                         XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE, &format, &program,
                         &program_size),
                     ==, XGRID_SHADER_CACHE_INVALID);
    assert_invalid(record->data, record->len - 1, state, sizeof(state));
    assert_invalid(record->data, 0, state, sizeof(state));

    g_byte_array_append(record, (const guint8 *)"X", 1);
    assert_invalid(record->data, record->len, state, sizeof(state));
    g_byte_array_free(record, TRUE);
}

static void test_corrupt_lengths(void)
{
    GByteArray *record = make_record();
    guint8 state[TEST_STATE_SIZE];
    guint8 *program = NULL;
    size_t program_size = 0;
    uint32_t format = 0;
    size_t program_length_offset;
    uint64_t bad_length;
    size_t bad_program_size;
    size_t stored_size = TEST_PROGRAM_SIZE;

    g_assert_nonnull(record);

    /* First metadata length must not drive an oversized allocation. */
    bad_length = (uint64_t)XGRID_SHADER_CACHE_MAX_METADATA_SIZE + 1;
    memcpy(record->data, &bad_length, sizeof(bad_length));
    assert_invalid(record->data, record->len, state, sizeof(state));
    g_byte_array_free(record, TRUE);

    /* An oversized program length is rejected before allocation. */
    record = make_record();
    g_assert_nonnull(record);
    program_length_offset = record->len - TEST_PROGRAM_SIZE - sizeof(size_t);
    bad_program_size = (size_t)XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE + 1;
    memcpy(record->data + program_length_offset, &bad_program_size,
           sizeof(bad_program_size));
    assert_invalid(record->data, record->len, state, sizeof(state));

    memcpy(record->data + program_length_offset, &stored_size,
           sizeof(stored_size));
    g_assert_cmpuint(parse_record(record->data, record->len, state,
                                  sizeof(state), XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE,
                                  &format, &program, &program_size),
                     ==, XGRID_SHADER_CACHE_OK);
    g_free(program);
    g_byte_array_free(record, TRUE);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/shader-cache/roundtrip", test_roundtrip);
    g_test_add_func("/xgrid/shader-cache/policy",
                    test_policy_violations);
    g_test_add_func("/xgrid/shader-cache/corrupt-lengths",
                    test_corrupt_lengths);
    return g_test_run();
}
