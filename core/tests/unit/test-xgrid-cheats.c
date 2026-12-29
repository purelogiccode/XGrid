/*
 * XGrid scripted cheat VM tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <math.h>

#include "../../xgrid-core/cheats/xgrid-cheats.h"

#define TEST_MEMORY_SIZE 0x10000u

typedef struct FakeMemory {
    uint8_t data[TEST_MEMORY_SIZE];
    bool mapped[TEST_MEMORY_SIZE];
    unsigned read_calls;
    unsigned write_calls;
} FakeMemory;

static FakeMemory g_memory;

static void fake_reset(void)
{
    memset(&g_memory, 0, sizeof(g_memory));
    memset(g_memory.mapped, 1, sizeof(g_memory.mapped));
    xgrid_cheats_reset();
}

static bool fake_read(void *opaque, uint32_t address, void *buffer,
                      unsigned size)
{
    FakeMemory *memory = opaque;

    memory->read_calls++;
    if (address > TEST_MEMORY_SIZE || size > TEST_MEMORY_SIZE - address) {
        return false;
    }
    for (unsigned i = 0; i < size; i++) {
        if (!memory->mapped[address + i]) {
            return false;
        }
    }
    memcpy(buffer, memory->data + address, size);
    return true;
}

static bool fake_write(void *opaque, uint32_t address, const void *buffer,
                       unsigned size)
{
    FakeMemory *memory = opaque;

    memory->write_calls++;
    if (address > TEST_MEMORY_SIZE || size > TEST_MEMORY_SIZE - address) {
        return false;
    }
    for (unsigned i = 0; i < size; i++) {
        if (!memory->mapped[address + i]) {
            return false;
        }
    }
    memcpy(memory->data + address, buffer, size);
    return true;
}

static unsigned run_cheats(void)
{
    XGridCheatMem memory = {
        .opaque = &g_memory,
        .read = fake_read,
        .write = fake_write,
    };
    return xgrid_cheats_run(&memory);
}

static void put_u32(uint32_t address, uint32_t value)
{
    g_memory.data[address] = (uint8_t)value;
    g_memory.data[address + 1] = (uint8_t)(value >> 8);
    g_memory.data[address + 2] = (uint8_t)(value >> 16);
    g_memory.data[address + 3] = (uint8_t)(value >> 24);
}

static uint32_t get_u32(uint32_t address)
{
    return (uint32_t)g_memory.data[address] |
           ((uint32_t)g_memory.data[address + 1] << 8) |
           ((uint32_t)g_memory.data[address + 2] << 16) |
           ((uint32_t)g_memory.data[address + 3] << 24);
}

static void put_float(uint32_t address, float value)
{
    uint32_t bits;
    memcpy(&bits, &value, sizeof(bits));
    put_u32(address, bits);
}

static int add_script(const char *name, bool enabled, bool once,
                      const char *const *lines, size_t line_count)
{
    int index = xgrid_cheat_add(name, enabled, once);
    g_assert_cmpint(index, >=, 0);
    for (size_t i = 0; i < line_count; i++) {
        char error[128] = "";
        g_assert_true(
            xgrid_cheat_add_line(index, lines[i], error, sizeof(error)));
        g_assert_cmpstr(error, ==, "");
    }
    return index;
}

static void test_writes_and_widths(void)
{
    static const char *const lines[] = {
        "w8 0x1000 0x12", "w16 0x1002 0x3456", "w32 0x1004 0x89ABCDEF",
        "wf 0x1008 1.5",  "w8 0x1010 -1",      "w32 0x1014 -1",
    };

    fake_reset();
    add_script("widths", true, false, lines, G_N_ELEMENTS(lines));
    g_assert_cmpuint(run_cheats(), ==, 16u);
    g_assert_cmphex(g_memory.data[0x1000], ==, 0x12);
    g_assert_cmphex(g_memory.data[0x1002], ==, 0x56);
    g_assert_cmphex(g_memory.data[0x1003], ==, 0x34);
    g_assert_cmphex(get_u32(0x1004), ==, 0x89ABCDEFu);
    float value;
    uint32_t bits = get_u32(0x1008);
    memcpy(&value, &bits, sizeof(value));
    g_assert_cmpfloat(value, ==, 1.5f);
    g_assert_cmphex(g_memory.data[0x1010], ==, 0xFF);
    g_assert_cmphex(get_u32(0x1014), ==, 0xFFFFFFFFu);

    unsigned writes = g_memory.write_calls;
    g_assert_cmpuint(run_cheats(), ==, 0u);
    g_assert_cmpuint(g_memory.write_calls, ==, writes);
}

static void test_conditions(void)
{
    static const char *const lines[] = {
        "if32 0x2000 == 5",
        "  w32 0x2010 111",
        "  if8 0x2004 != 7",
        "    w8 0x2014 22",
        "  else",
        "    w8 0x2015 33",
        "  end",
        "else",
        "  w32 0x2018 999",
        "end",
        "if32 0x2020 != 0x0E",
        "  w8 0x2030 1",
        "end",
        "if32 0x2020 < 0x10",
        "  w8 0x2031 2",
        "end",
        "if32 0x2020 > 0x0E",
        "  w8 0x2032 3",
        "end",
        "if32 0x2020 <= 0x0F",
        "  w8 0x2033 4",
        "end",
        "if32 0x2020 >= 0x0F",
        "  w8 0x2034 5",
        "end",
        "if32 0x2020 & 0x0F",
        "  w8 0x2035 6",
        "end",
        "iff 0x2040 > 2.0",
        "  w8 0x2044 7",
        "end",
        "iff 0x2040 < 2.0",
        "  w8 0x2045 8",
        "else",
        "  w8 0x2046 9",
        "end",
    };

    fake_reset();
    put_u32(0x2000, 5);
    g_memory.data[0x2004] = 0;
    put_u32(0x2020, 0x0F);
    put_float(0x2040, 2.5f);
    add_script("conditions", true, false, lines, G_N_ELEMENTS(lines));

    (void)run_cheats();
    g_assert_cmpuint(get_u32(0x2010), ==, 111);
    g_assert_cmphex(g_memory.data[0x2014], ==, 22);
    g_assert_cmphex(g_memory.data[0x2015], ==, 0);
    g_assert_cmpuint(get_u32(0x2018), ==, 0);
    for (unsigned i = 0; i < 6; i++) {
        g_assert_cmphex(g_memory.data[0x2030 + i], ==, i + 1);
    }
    g_assert_cmphex(g_memory.data[0x2044], ==, 7);
    g_assert_cmphex(g_memory.data[0x2045], ==, 0);
    g_assert_cmphex(g_memory.data[0x2046], ==, 9);

    put_u32(0x2000, 6);
    (void)run_cheats();
    g_assert_cmpuint(get_u32(0x2018), ==, 999);
    g_assert_cmpuint(get_u32(0x2010), ==, 111);

    put_u32(0x2000, 5);
    g_memory.data[0x2004] = 7;
    (void)run_cheats();
    g_assert_cmphex(g_memory.data[0x2015], ==, 33);
    g_assert_cmphex(g_memory.data[0x2014], ==, 22);
}

static void test_pointer_chains(void)
{
    static const char *const lines[] = {
        "w32 [[0x3000]+4]+0x10 0x11223344",
        "w8 [0x3500]-0x10 0xAA",
        "w8 [0x3700] 0x55",
        "w8 0x4000 0x66",
    };

    fake_reset();
    put_u32(0x3000, 0x3200);
    put_u32(0x3204, 0x3400);
    put_u32(0x3500, 0x3600);
    memset(g_memory.mapped + 0x4000, 0, 4);
    int index = add_script("pointers", true, false, lines, G_N_ELEMENTS(lines));
    (void)run_cheats();
    g_assert_cmphex(get_u32(0x3410), ==, 0x11223344u);
    g_assert_cmphex(g_memory.data[0x35F0], ==, 0xAA);
    g_assert_cmphex(g_memory.data[0x4000], ==, 0);
    g_assert_cmpuint(xgrid_cheat_misses(index), ==, 2u);

    memset(g_memory.mapped + 0x4000, 1, 4);
    (void)run_cheats();
    g_assert_cmphex(g_memory.data[0x4000], ==, 0x66);
}

static void test_once_semantics(void)
{
    static const char *const lines[] = {
        "w32 0x5000 0x12345678",
    };

    fake_reset();
    int once = add_script("once", true, true, lines, G_N_ELEMENTS(lines));
    g_assert_cmpuint(run_cheats(), ==, 4u);
    g_assert_cmpuint(get_u32(0x5000), ==, 0x12345678u);
    g_assert_cmpuint(run_cheats(), ==, 0u);

    put_u32(0x5000, 0);
    g_assert_cmpuint(run_cheats(), ==, 0u);
    xgrid_cheat_set_enabled(once, false);
    xgrid_cheat_set_enabled(once, true);
    g_assert_cmpuint(run_cheats(), ==, 4u);
    g_assert_cmpuint(get_u32(0x5000), ==, 0x12345678u);

    fake_reset();
    static const char *const retry_lines[] = {
        "w8 0x6000 1",
    };
    int retry =
        add_script("retry", true, true, retry_lines, G_N_ELEMENTS(retry_lines));
    g_memory.mapped[0x6000] = false;
    g_assert_cmpuint(run_cheats(), ==, 0u);
    g_assert_cmpuint(xgrid_cheat_misses(retry), ==, 1u);
    g_memory.mapped[0x6000] = true;
    g_assert_cmpuint(run_cheats(), ==, 1u);
    g_assert_cmpuint(run_cheats(), ==, 0u);
    g_memory.data[0x6000] = 0;
    g_assert_cmpuint(run_cheats(), ==, 0u);
}

static void test_parse_errors(void)
{
    char error[128] = "";
    fake_reset();
    int index = xgrid_cheat_add("parse", false, false);
    g_assert_cmpint(index, >=, 0);

    g_assert_false(
        xgrid_cheat_add_line(index, "bogus 0x1000 1", error, sizeof(error)));
    g_assert_true(error[0] != '\0');
    g_assert_false(
        xgrid_cheat_add_line(index, "w32 0x1000", error, sizeof(error)));
    g_assert_false(
        xgrid_cheat_add_line(index, "w32 [0x1000 1", error, sizeof(error)));
    g_assert_false(
        xgrid_cheat_add_line(index, "w8 0x1000 0x100", error, sizeof(error)));
    g_assert_false(xgrid_cheat_add_line(index, "wf 0x1000 1.0 extra", error,
                                        sizeof(error)));
    g_assert_false(
        xgrid_cheat_add_line(index, "iff 0x1000 & 1.0", error, sizeof(error)));
    g_assert_false(
        xgrid_cheat_add_line(index, "w8 0x1000 1 extra", error, sizeof(error)));

    g_assert_true(
        xgrid_cheat_add_line(index, "# comment", error, sizeof(error)));
    g_assert_true(xgrid_cheat_add_line(index, "   ", error, sizeof(error)));
    g_assert_true(xgrid_cheat_add_line(index, "w8 0x1000 1 # note", error,
                                       sizeof(error)));
    g_assert_cmpstr(error, ==, "");

    for (int i = 0; i < XGRID_CHEAT_DEPTH_MAX; i++) {
        g_assert_true(xgrid_cheat_add_line(index, "if8 0x1000 == 1", error,
                                           sizeof(error)));
    }
    g_assert_false(
        xgrid_cheat_add_line(index, "if8 0x1000 == 1", error, sizeof(error)));
    g_assert_true(error[0] != '\0');
    for (int i = 0; i < XGRID_CHEAT_DEPTH_MAX; i++) {
        g_assert_true(xgrid_cheat_add_line(index, "end", error, sizeof(error)));
    }
    g_assert_false(xgrid_cheat_add_line(index, "end", error, sizeof(error)));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/cheats/writes-widths", test_writes_and_widths);
    g_test_add_func("/xgrid/cheats/conditions", test_conditions);
    g_test_add_func("/xgrid/cheats/pointer-chains", test_pointer_chains);
    g_test_add_func("/xgrid/cheats/once", test_once_semantics);
    g_test_add_func("/xgrid/cheats/parse-errors", test_parse_errors);
    return g_test_run();
}
