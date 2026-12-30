/*
 * XGrid Xbox trainer (.etm/.xbtf) tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Builds synthetic trainer files and a small XBE image to pin the format
 * parser, option states, helper table patching and XBE injection stub.
 */

#include "qemu/osdep.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/trainers/xgrid-trainers.h"

#define TEST_TITLE_ID 0x4D530004u
#define TEST_OTHER_TITLE 0x4D530099u

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static uint32_t get_u32le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void build_trainer_data(uint8_t *data, size_t size, bool xbtf)
{
    memset(data, 0x90, size);
    put_u32le(data + 0x0A, 0x40); /* option states */
    put_u32le(data + 0x0E, 0x50); /* text table */
    put_u32le(data + 0x12, 0x30); /* three title ids */
    put_u32le(data + 0x30, TEST_TITLE_ID);
    put_u32le(data + 0x34, TEST_OTHER_TITLE);
    put_u32le(data + 0x38, 0);
    put_u32le(data + 0x16, xbtf ? 0xE0u : 0xC0u);
    put_u32le(data + 0x1A, xbtf ? 0xC0u : 0u); /* .xbtf entry, zero on .etm */
    put_u32le(data + 0x50, 0x68);
    put_u32le(data + 0x54, 0x78);
    put_u32le(data + 0x58, 0x88);
    put_u32le(data + 0x5C, 0xA0);
    put_u32le(data + 0x60, 0);
    memcpy(data + 0x68, "Test Trainer", 13);
    memcpy(data + 0x78, "Credits", 8);
    memcpy(data + 0x88, "Infinite Health", 16);
    memcpy(data + 0xA0, "Max Ammo", 9);
    data[0x40] = 1;
    data[0x41] = 0;
    data[0xC0] = 0x90;
    data[0xC1] = 0x90;
    data[0xC2] = 0xC3;
    if (xbtf) {
        /* Helper pointer table slots initially empty. */
        memset(data + 0xE0, 0, 24);
    }
}

static uint8_t *build_etm(size_t *size_out)
{
    const size_t size = 0x100;
    uint8_t *data = g_malloc(size);

    build_trainer_data(data, size, false);
    *size_out = size;
    return data;
}

static uint8_t *build_xbtf(size_t *size_out)
{
    const size_t data_size = 0x100;
    uint8_t *data = g_malloc(data_size);
    const char *key = "ABCDEF-G";
    const char *scroller = "Test scroller";
    const size_t prefix = 4 + strlen(key) + 1 + strlen(scroller) + 1;
    const size_t size = prefix + data_size;
    uint8_t *clear = g_malloc0(size);
    uint8_t *encrypted = g_malloc(size);

    build_trainer_data(data, data_size, true);
    clear[0] = 0x5A;
    clear[1] = 0x12;
    clear[2] = 0x34;
    clear[3] = 0x56;
    memcpy(clear + 4, key, strlen(key));
    memcpy(clear + 4 + strlen(key) + 1, scroller, strlen(scroller));
    memcpy(clear + prefix, data, data_size);
    g_free(data);

    /*
     * Invert trainer_unscramble(): each byte after the first dword is
     * (clear + running sub) XOR key byte, and the first dword is XORed with
     * the seed read from the already-encrypted tail bytes.
     */
    memcpy(encrypted, clear, size);
    uint32_t sub = 0;
    for (size_t i = 4; i < size; i++) {
        uint32_t left = (uint32_t)(size - i);
        encrypted[i] = (uint8_t)((clear[i] + (uint8_t)sub) ^ clear[0]);
        sub += 3 + left;
    }
    const uint8_t seed =
        (uint8_t)(encrypted[0x27] + encrypted[0x2F] + encrypted[0x37]);
    put_u32le(encrypted, get_u32le(clear) ^ ((uint32_t)seed * 0xFFFFFFu));
    g_free(clear);
    *size_out = size;
    return encrypted;
}

static void build_xbe(uint8_t *xbe, size_t size)
{
    const uint32_t base = 0x10000;
    const uint32_t headers = 0x400;
    const uint32_t table_offset = 0x150;
    const uint32_t section0_va = 0x11000;
    const uint32_t section0_size = 0x100;
    const uint32_t section1_va = 0x12000;
    const uint32_t section1_size = 0x100;
    const uint32_t entry = 0x11010;

    memset(xbe, 0, size);
    memcpy(xbe, "XBEH", 4);
    put_u32le(xbe + 0x104, base);
    put_u32le(xbe + 0x108, headers);
    put_u32le(xbe + 0x10C, 0x2200); /* original image end - base */
    put_u32le(xbe + 0x11C, 2);
    put_u32le(xbe + 0x120, base + table_offset);
    put_u32le(xbe + 0x128, entry ^ 0xA8FC57ABu);

    uint8_t *section0 = xbe + table_offset;
    put_u32le(section0 + 0x00, 0x06);
    put_u32le(section0 + 0x04, section0_va);
    put_u32le(section0 + 0x08, section0_size);
    put_u32le(section0 + 0x0C, 0x400);
    put_u32le(section0 + 0x10, section0_size);

    uint8_t *section1 = xbe + table_offset + 0x38;
    put_u32le(section1 + 0x00, 0x03);
    put_u32le(section1 + 0x04, section1_va);
    put_u32le(section1 + 0x08, section1_size);
    put_u32le(section1 + 0x0C, 0x500);
    put_u32le(section1 + 0x10, section1_size);

    for (uint32_t i = 0; i < section0_size; i++) {
        xbe[0x400 + i] = (uint8_t)(i * 3u + 1u);
    }
    for (uint32_t i = 0; i < section1_size; i++) {
        xbe[0x500 + i] = (uint8_t)(i * 5u + 7u);
    }
}

static void test_parse_etm(void)
{
    size_t size = 0;
    uint8_t *file = build_etm(&size);
    XGridTrainer trainer;

    g_assert_true(xgrid_trainer_load_bytes(file, size, false, &trainer));
    g_assert_false(trainer.xbtf);
    g_assert_cmpstr(trainer.name, ==, "Test Trainer");
    g_assert_cmpint(trainer.nopts, ==, 2);
    g_assert_cmpstr(trainer.labels[0], ==, "Infinite Health");
    g_assert_cmpstr(trainer.labels[1], ==, "Max Ammo");
    g_assert_cmpuint(trainer.title_ids[0], ==, TEST_TITLE_ID);
    g_assert_cmpuint(trainer.title_ids[1], ==, TEST_OTHER_TITLE);
    g_assert_cmpuint(trainer.entry_off, ==, 0xC0);
    g_assert_true(xgrid_trainer_for_title(&trainer, TEST_TITLE_ID));
    g_assert_true(xgrid_trainer_for_title(&trainer, TEST_OTHER_TITLE));
    g_assert_false(xgrid_trainer_for_title(&trainer, 0x12345678));
    g_assert_false(xgrid_trainer_for_title(&trainer, 0));
    xgrid_trainer_free(&trainer);

    g_assert_false(xgrid_trainer_load_bytes(file, 0x20, false, &trainer));
    g_assert_false(xgrid_trainer_load_bytes(file, size, false, NULL));
    g_free(file);
}

static void test_parse_xbtf(void)
{
    size_t size = 0;
    uint8_t *file = build_xbtf(&size);
    XGridTrainer trainer;

    g_assert_true(xgrid_trainer_load_bytes(file, size, true, &trainer));
    g_assert_true(trainer.xbtf);
    g_assert_cmpstr(trainer.name, ==, "Test Trainer");
    g_assert_cmpint(trainer.nopts, ==, 2);
    g_assert_cmpstr(trainer.labels[0], ==, "Infinite Health");
    g_assert_cmpstr(trainer.labels[1], ==, "Max Ammo");
    g_assert_cmpuint(trainer.entry_off, ==, 0xC0);
    g_assert_cmpuint(trainer.helper_table_off, ==, 0xE0);
    xgrid_trainer_free(&trainer);

    /* A damaged key prefix is rejected. */
    file[4 + 6] = 'x';
    g_assert_false(xgrid_trainer_load_bytes(file, size, true, &trainer));
    g_free(file);
}

static void test_load_file_and_selections(void)
{
    char *root = g_dir_make_tmp("xgrid-trainers-XXXXXX", NULL);
    g_assert_nonnull(root);
    char *etm_path = g_build_filename(root, "trainer.etm", NULL);
    char *xbtf_path = g_build_filename(root, "trainer.xbtf", NULL);
    char *selection_path = g_build_filename(root, "selected.txt", NULL);
    size_t size = 0;

    uint8_t *etm = build_etm(&size);
    g_assert_true(
        g_file_set_contents(etm_path, (const char *)etm, (gssize)size, NULL));
    g_free(etm);
    uint8_t *xbtf = build_xbtf(&size);
    g_assert_true(
        g_file_set_contents(xbtf_path, (const char *)xbtf, (gssize)size, NULL));
    g_free(xbtf);

    XGridTrainer trainer;
    g_assert_true(xgrid_trainer_load(etm_path, &trainer));
    g_assert_false(trainer.xbtf);
    xgrid_trainer_free(&trainer);
    g_assert_true(xgrid_trainer_load(xbtf_path, &trainer));
    g_assert_true(trainer.xbtf);
    xgrid_trainer_free(&trainer);

    g_assert_true(g_file_set_contents(
        selection_path,
        "C:\\Trainers\\a b.etm|101\r\n\nbad line\nC:\\x.xbtf|01\n", -1, NULL));
    size_t count = 0;
    XGridTrainerSelection *selections =
        xgrid_trainer_selections_load(selection_path, &count);
    g_assert_cmpuint(count, ==, 2);
    g_assert_cmpstr(selections[0].path, ==, "C:\\Trainers\\a b.etm");
    g_assert_cmpstr(selections[0].states, ==, "101");
    g_assert_cmpstr(selections[1].path, ==, "C:\\x.xbtf");
    g_assert_cmpstr(selections[1].states, ==, "01");
    xgrid_trainer_selections_free(selections, count);

    g_remove(etm_path);
    g_remove(selection_path);
    g_remove(xbtf_path);
    g_rmdir(root);
    g_free(selection_path);
    g_free(xbtf_path);
    g_free(etm_path);
    g_free(root);
}

static void test_inject_etm(void)
{
    size_t original_size = 0x800;
    uint8_t *xbe = g_malloc(original_size);
    build_xbe(xbe, original_size);

    size_t etm_size = 0;
    uint8_t *etm = build_etm(&etm_size);
    char *root = g_dir_make_tmp("xgrid-trainers-XXXXXX", NULL);
    char *path = g_build_filename(root, "trainer.etm", NULL);
    XGridTrainerSelection selection = { .path = path, .states = (char *)"10" };
    size_t injected = 0;
    char why[256] = "";

    g_assert_true(
        g_file_set_contents(path, (const char *)etm, (gssize)etm_size, NULL));
    g_free(etm);

    g_assert_true(xgrid_trainers_inject_xbe(&xbe, &original_size, TEST_TITLE_ID,
                                            &selection, 1, &injected, why,
                                            sizeof(why)));
    (void)why;
    g_assert_cmpuint(injected, ==, 1);
    g_assert_cmpuint(original_size, ==, 0x1000u + 0x100u + 8u + 0x100u + 33u);

    /* Header: retail-encoded entry points at the appended start stub. */
    const uint32_t block_va = 0x12000u + 0x100u;
    const uint32_t base_va = block_va + 8u;
    const uint32_t stub_va = base_va + 0x100u;
    g_assert_cmphex(get_u32le(xbe + 0x128) ^ 0xA8FC57ABu, ==, stub_va);
    g_assert_cmpuint(get_u32le(xbe + 0x10C), ==, 0x3000u);

    uint8_t *section1 = xbe + 0x150 + 0x38;
    g_assert_cmphex(get_u32le(section1 + 0x00), ==, 0x07u);
    g_assert_cmpuint(get_u32le(section1 + 0x08), ==, 0x1000u);
    g_assert_cmpuint(get_u32le(section1 + 0x0C), ==, 0x1000u);
    g_assert_cmpuint(get_u32le(section1 + 0x10), ==,
                     0x100u + 8u + 0x100u + 33u);

    /* Section raw data kept, trainer block appended with selected options. */
    uint8_t *raw = xbe + 0x1000;
    for (uint32_t i = 0; i < 0x100; i++) {
        g_assert_cmphex(raw[i], ==, (uint8_t)(i * 5u + 7u));
    }
    uint8_t *block = raw + 0x100;
    g_assert_cmphex(block[0], ==, 0x60);
    g_assert_cmphex(block[1], ==, 0xBA);
    g_assert_cmpuint(get_u32le(block + 2), ==, base_va);
    g_assert_cmphex(block[8 + 0x40], ==, 1);
    g_assert_cmphex(block[8 + 0x41], ==, 0);
    g_assert_cmphex(block[8 + 0xC0], ==, 0x90);

    uint8_t *stub = block + 8 + 0x100;
    g_assert_cmphex(stub[0], ==, 0xC7);
    g_assert_cmphex(stub[1], ==, 0x05);
    g_assert_cmpuint(get_u32le(stub + 2), ==, 0x8000000Cu);
    g_assert_cmpuint(get_u32le(stub + 6), ==, block_va);
    g_assert_cmphex(stub[10], ==, 0x60);
    g_assert_cmphex(stub[11], ==, 0xBA);
    g_assert_cmpuint(get_u32le(stub + 12), ==, base_va);
    g_assert_cmphex(stub[18], ==, 0xB9);
    g_assert_cmpuint(get_u32le(stub + 19), ==, base_va + 0xC0);
    g_assert_cmphex(stub[23], ==, 0xFF);
    g_assert_cmphex(stub[24], ==, 0xD1);
    g_assert_cmphex(stub[25], ==, 0x61);
    g_assert_cmphex(stub[26], ==, 0xB8);
    g_assert_cmpuint(get_u32le(stub + 27), ==, 0x11010u);
    g_assert_cmphex(stub[31], ==, 0xFF);
    g_assert_cmphex(stub[32], ==, 0xE0);

    /* Wrong title leaves the image untouched. */
    uint8_t *other = g_malloc(0x800);
    size_t other_len = 0x800;
    build_xbe(other, 0x800);
    g_assert_true(xgrid_trainers_inject_xbe(&other, &other_len, 0x11111111u,
                                            &selection, 1, &injected, why,
                                            sizeof(why)));
    g_assert_cmpuint(injected, ==, 0);
    g_assert_cmpuint(other_len, ==, 0x800);
    g_assert_cmphex(get_u32le(other + 0x128), ==, 0x11010u ^ 0xA8FC57ABu);
    g_free(other);

    g_free(xbe);
    g_remove(path);
    g_rmdir(root);
    g_free(path);
    g_free(root);
}

static void test_inject_xbtf_helpers(void)
{
    size_t original_size = 0x800;
    uint8_t *xbe = g_malloc(original_size);
    build_xbe(xbe, original_size);

    size_t xbtf_size = 0;
    uint8_t *xbtf = build_xbtf(&xbtf_size);
    char *root = g_dir_make_tmp("xgrid-trainers-XXXXXX", NULL);
    char *path = g_build_filename(root, "trainer.xbtf", NULL);
    XGridTrainerSelection selection = { .path = path, .states = (char *)"01" };
    size_t injected = 0;
    char why[256] = "";

    g_assert_true(
        g_file_set_contents(path, (const char *)xbtf, (gssize)xbtf_size, NULL));
    g_free(xbtf);

    g_assert_true(xgrid_trainers_inject_xbe(&xbe, &original_size, TEST_TITLE_ID,
                                            &selection, 1, &injected, why,
                                            sizeof(why)));
    g_assert_cmpuint(injected, ==, 1);
    const uint32_t base_va = 0x12000u + 0x100u + 8u;
    uint8_t *payload = xbe + 0x1000 + 0x100 + 8;
    g_assert_cmphex(payload[0x40], ==, 0);
    g_assert_cmphex(payload[0x41], ==, 1);
    const uint32_t helpers_start = base_va + 0x100u;
    g_assert_cmpuint(get_u32le(payload + 0xE0), ==, helpers_start);
    g_assert_cmpuint(get_u32le(payload + 0xE4), ==, helpers_start + 48u);
    for (int i = 0; i < 6; i++) {
        g_assert_cmpuint(get_u32le(payload + 0xE0 + 4 * i), !=, 0);
    }
    /* The hook helper's mov edx, igk argument is patched in place. */
    const uint32_t hook_igk_va = helpers_start + 48u + 33u + 43u + 403u;
    const uint32_t igk_va = helpers_start + 48u + 33u + 43u;
    g_assert_cmpuint(get_u32le(payload + 0xE0 + 4 * 3), ==, hook_igk_va);
    uint32_t hook_igk_off = (uint32_t)(hook_igk_va - base_va);
    g_assert_cmpuint(get_u32le(payload + hook_igk_off + 5), ==, igk_va);

    g_free(xbe);
    g_remove(path);
    g_rmdir(root);
    g_free(path);
    g_free(root);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/trainers/parse-etm", test_parse_etm);
    g_test_add_func("/xgrid/trainers/parse-xbtf", test_parse_xbtf);
    g_test_add_func("/xgrid/trainers/load-and-selections",
                    test_load_file_and_selections);
    g_test_add_func("/xgrid/trainers/inject-etm", test_inject_etm);
    g_test_add_func("/xgrid/trainers/inject-xbtf-helpers",
                    test_inject_xbtf_helpers);
    return g_test_run();
}
