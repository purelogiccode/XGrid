/*
 * xbased native core - Xbox scene .etm/.xbtf trainer file tests.
 *
 * Builds synthetic trainer files and checks their option metadata, title id
 * matching and .xbtf unscrambling through the core's xcheat loader.
 */
#include "native/core/nc.h"
#include "native/core/xcheat.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

struct NcKernel;

uint32_t nc_mm_contig_alloc(struct NcKernel *k, uint32_t size)
{
    (void)k;
    (void)size;
    return 0;
}

void nc_log(const char *tag, const char *fmt, ...)
{
    (void)tag;
    (void)fmt;
}

static void put32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void build_trainer_data(uint8_t *data, size_t size, bool xbtf)
{
    memset(data, 0x90, size);
    put32(data + 0x0A, 0x40);
    put32(data + 0x0E, 0x50);
    put32(data + 0x12, 0x30);
    put32(data + 0x30, 0x4D530004u);
    put32(data + 0x34, 0x4D539999u);
    put32(data + 0x38, 0);
    put32(data + 0x16, xbtf ? 0xE0u : 0xC0u);
    put32(data + 0x1A, xbtf ? 0xC0u : 0u);
    put32(data + 0x50, 0x68);
    put32(data + 0x54, 0x78);
    put32(data + 0x58, 0x88);
    put32(data + 0x5C, 0xA0);
    put32(data + 0x60, 0);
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
        memset(data + 0xE0, 0, 24);
    }
}

static void scramble(uint8_t *encrypted, const uint8_t *clear, size_t size)
{
    memcpy(encrypted, clear, size);
    uint32_t sub = 0;
    for (size_t i = 4; i < size; i++) {
        uint32_t left = (uint32_t)(size - i);
        encrypted[i] = (uint8_t)((clear[i] + (uint8_t)sub) ^ clear[0]);
        sub += 3 + left;
    }
    uint8_t seed =
        (uint8_t)(encrypted[0x27] + encrypted[0x2F] + encrypted[0x37]);
    put32(encrypted, get32(clear) ^ ((uint32_t)seed * 0xFFFFFFu));
}

static bool write_file(const char *path, const uint8_t *data, size_t size)
{
    FILE *fp = fopen(path, "wb");
    if (!fp) {
        return false;
    }
    bool ok = fwrite(data, 1, size, fp) == size;
    fclose(fp);
    return ok;
}

static int failures;

#define CHECK(cond)                                                          \
    do {                                                                     \
        if (!(cond)) {                                                       \
            fprintf(stderr, "%s:%d: check failed: %s\n", __FILE__, __LINE__, \
                    #cond);                                                  \
            failures++;                                                      \
        }                                                                    \
    } while (0)

static void test_etm(void)
{
    uint8_t data[0x100];
    build_trainer_data(data, sizeof(data), false);
    const char *tmp = getenv("TMP");
    if (!tmp || !tmp[0]) {
        tmp = getenv("TEMP");
    }
    if (!tmp || !tmp[0]) {
        tmp = ".";
    }
    char path[1024];
    snprintf(path, sizeof(path), "%s/xcheat_test_%d.etm", tmp, (int)getpid());
    CHECK(write_file(path, data, sizeof(data)));

    NcXCheat trainer;
    CHECK(nc_xcheat_load(path, &trainer));
    CHECK(!trainer.xbtf);
    CHECK(!strcmp(trainer.name, "Test Trainer"));
    CHECK(trainer.nopts == 2);
    CHECK(!strcmp(trainer.labels[0], "Infinite Health"));
    CHECK(!strcmp(trainer.labels[1], "Max Ammo"));
    CHECK(trainer.title_ids[0] == 0x4D530004u);
    CHECK(trainer.title_ids[1] == 0x4D539999u);
    CHECK(nc_xcheat_for_title(&trainer, 0x4D530004u));
    CHECK(nc_xcheat_for_title(&trainer, 0x4D539999u));
    CHECK(!nc_xcheat_for_title(&trainer, 0x12345678u));
    CHECK(!nc_xcheat_for_title(&trainer, 0));
    nc_xcheat_free(&trainer);

    data[0x0E] = 0xFF;
    data[0x0F] = 0xFF;
    data[0x10] = 0xFF;
    data[0x11] = 0xFF;
    CHECK(write_file(path, data, sizeof(data)));
    CHECK(!nc_xcheat_load(path, &trainer));
    remove(path);
}

static void test_xbtf(void)
{
    const char *key = "ABCDEF-G";
    const char *scroller = "Test scroller";
    const size_t data_size = 0x100;
    const size_t prefix = 4 + strlen(key) + 1 + strlen(scroller) + 1;
    const size_t size = prefix + data_size;
    uint8_t clear[0x160];
    uint8_t encrypted[0x160];
    memset(clear, 0, sizeof(clear));
    clear[0] = 0x5A;
    clear[1] = 0x12;
    clear[2] = 0x34;
    clear[3] = 0x56;
    memcpy(clear + 4, key, strlen(key));
    memcpy(clear + 4 + strlen(key) + 1, scroller, strlen(scroller));
    build_trainer_data(clear + prefix, data_size, true);
    scramble(encrypted, clear, size);

    const char *tmp = getenv("TMP");
    if (!tmp || !tmp[0]) {
        tmp = getenv("TEMP");
    }
    if (!tmp || !tmp[0]) {
        tmp = ".";
    }
    char path[1024];
    snprintf(path, sizeof(path), "%s/xcheat_test_%d.xbtf", tmp, (int)getpid());
    CHECK(write_file(path, encrypted, size));

    NcXCheat trainer;
    CHECK(nc_xcheat_load(path, &trainer));
    CHECK(trainer.xbtf);
    CHECK(!strcmp(trainer.name, "Test Trainer"));
    CHECK(trainer.nopts == 2);
    CHECK(!strcmp(trainer.labels[0], "Infinite Health"));
    CHECK(!strcmp(trainer.labels[1], "Max Ammo"));
    CHECK(trainer.title_ids[0] == 0x4D530004u);
    nc_xcheat_free(&trainer);

    encrypted[4 + 6] = (uint8_t)'x';
    CHECK(write_file(path, encrypted, size));
    CHECK(!nc_xcheat_load(path, &trainer));
    remove(path);

    nc_xcheat_set("C:/does-not-exist.etm", "10");
    nc_xcheat_end();
}

int main(void)
{
    test_etm();
    test_xbtf();
    if (failures != 0) {
        fprintf(stderr, "xcheat_test: %d failure(s)\n", failures);
        return 1;
    }
    printf("PASS xcheat_test\n");
    return 0;
}
