/*
 * XGrid fallback core host on xbased - control protocol parser tests.
 *
 * Standalone test for the dependency-free line parser/response encoder.
 */
#include "xgrid2_control.h"
#include "xgrid2_memory.h"
#include "xgrid2_state.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#include <direct.h>
#include <process.h>
#define TEST_MKDIR(path) _mkdir(path)
#define TEST_RMDIR(path) _rmdir(path)
#define TEST_PID() ((unsigned)_getpid())
#else
#include <sys/stat.h>
#include <unistd.h>
#define TEST_MKDIR(path) mkdir(path, 0700)
#define TEST_RMDIR(path) rmdir(path)
#define TEST_PID() ((unsigned)getpid())
#endif

static int g_failures;

#define CHECK(cond)                                                                                \
    do {                                                                                           \
        if (!(cond)) {                                                                             \
            fprintf(stderr, "%s:%d: check failed: %s\n", __FILE__, __LINE__, #cond);               \
            g_failures++;                                                                          \
        }                                                                                          \
    } while (0)

static void test_base64(void)
{
    const char *text = "hello world";
    char *encoded = xgrid2_base64_encode(text, strlen(text));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        CHECK(strcmp(encoded, "aGVsbG8gd29ybGQ=") == 0);
        size_t length = 0;
        unsigned char *decoded = xgrid2_base64_decode(encoded, &length);
        CHECK(decoded != NULL && length == strlen(text));
        CHECK(decoded != NULL && memcmp(decoded, text, length) == 0);
        free(decoded);
        free(encoded);
    }
    CHECK(xgrid2_base64_decode("not-base64", NULL) == NULL);
}

static void test_parse_simple(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("PING", &req) == 0);
    CHECK(req.id == XGRID_CMD_PING && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("PAUSE 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PAUSE && req.args[0] == 1 && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("PAUSE 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("SPEED 8", &req) == 0);
    CHECK(req.id == XGRID_CMD_SPEED_SET && req.args[0] == 8);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SPEED_GET", &req) == 0);
    CHECK(req.id == XGRID_CMD_SPEED_GET && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("QUIT", &req) == 0);
    CHECK(req.quit_connection == 1);
    xgrid2_control_request_clear(&req);
}

static void test_stats_and_events(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("STATS", &req) == 0);
    CHECK(req.id == XGRID_CMD_STATS && req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("STATS_SUBSCRIBE 100", &req) == 0);
    CHECK(req.id == XGRID_CMD_STATS_SUBSCRIBE && req.args[0] == 100);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("STATS_SUBSCRIBE 60001", &req) != 0);
    CHECK(xgrid2_control_parse_line("EVENTS 12", &req) == 0);
    CHECK(req.id == XGRID_CMD_EVENTS && req.argc == 1 && req.args[0] == 12 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DIAGNOSTICS", &req) == 0);
    CHECK(req.id == XGRID_CMD_DIAGNOSTICS && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
}

static void test_display(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("DISPLAY FXAA 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FXAA && req.args[0] == 1);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY DOWNSAMPLE 4", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_DOWNSAMPLE && req.args[0] == 4);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY DOWNSAMPLE 3", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY CROP 1 2 3 4", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_CROP && req.argc == 4 && req.args[2] == 3);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY CROP 97 0 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY GEOMETRY 1 -20", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_GEOMETRY && req.args[0] == 1 && req.args[1] == -20);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ANISOTROPY 8", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_ANISOTROPY && req.args[0] == 8);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY ANISOTROPY 3", &req) != 0);
    CHECK(xgrid2_control_parse_line("DISPLAY COLOR -100 50 0 300", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_COLOR && req.args[3] == 300);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY FILTER 12", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FILTER && req.args[0] == 12);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("DISPLAY OVERLAY 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_PRESENT_FPS_OVERLAY && req.args[0] == 1);
    xgrid2_control_request_clear(&req);

    char *encoded = xgrid2_base64_encode("crt/crt-geom.slangp", 19);
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "DISPLAY PRESET %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_PRESENT_PRESET && req.text != NULL);
        CHECK(req.text != NULL && strcmp(req.text, "crt/crt-geom.slangp") == 0);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
}

static void test_snapshot(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("SNAPSHOT REFRESH", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_REFRESH && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT STATUS", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_STATUS && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT COUNT", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_COUNT && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT ERROR", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_ERROR && req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT NAME 3", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_NAME && req.argc == 1 && req.args[0] == 3 &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT SIZE 2", &req) == 0);
    CHECK(req.id == XGRID_CMD_SNAPSHOT_SIZE && req.args[0] == 2 &&
          req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("SNAPSHOT NAME -1", &req) != 0);

    char *encoded = xgrid2_base64_encode("xgrid-slot-4D530002-1", strlen("xgrid-slot-4D530002-1"));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "SNAPSHOT SAVE %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_SAVE && req.text != NULL);
        CHECK(req.text != NULL && strcmp(req.text, "xgrid-slot-4D530002-1") == 0);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "SNAPSHOT LOAD %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_LOAD && req.text != NULL);
        xgrid2_control_request_clear(&req);

        snprintf(line, sizeof(line), "SNAPSHOT DELETE %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_SNAPSHOT_DELETE && req.text != NULL);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
    CHECK(xgrid2_control_parse_line("SNAPSHOT SAVE not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("SNAPSHOT UNKNOWN", &req) != 0);

    CHECK(xgrid2_snapshot_name_valid("xgrid-slot-4D530002-1"));
    CHECK(xgrid2_snapshot_name_valid("xgrid-session_backup.1"));
    CHECK(!xgrid2_snapshot_name_valid(""));
    CHECK(!xgrid2_snapshot_name_valid("../escape"));
    CHECK(!xgrid2_snapshot_name_valid("a/b"));
    CHECK(!xgrid2_snapshot_name_valid("a b"));
    CHECK(!xgrid2_snapshot_name_valid(".hidden"));
    char path[128];
    CHECK(xgrid2_snapshot_build_path("/data/states", "xgrid-session", path, sizeof(path)) == 0);
    CHECK(strcmp(path, "/data/states/xgrid-session.hxs") == 0);
    CHECK(xgrid2_snapshot_build_path("/data/states/", "xgrid-session", path, sizeof(path)) == 0);
    CHECK(strcmp(path, "/data/states/xgrid-session.hxs") == 0);
    CHECK(xgrid2_snapshot_build_path("/data/states", "../escape", path, sizeof(path)) != 0);

    const char *tmp = getenv("TEMP");
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = getenv("TMPDIR");
    }
    if (tmp == NULL || tmp[0] == '\0') {
        tmp = ".";
    }
    char dir[512];
    snprintf(dir, sizeof(dir), "%s/xgrid2-state-test-%u", tmp, TEST_PID());
    if (TEST_MKDIR(dir) == 0) {
        static const char *const files[][2] = { { "b-slot", "12345" },
                                                { "a-slot", "x" } };
        char full[1024];
        for (size_t i = 0; i < 2; i++) {
            CHECK(xgrid2_snapshot_build_path(dir, files[i][0], full, sizeof(full)) == 0);
            FILE *f = fopen(full, "wb");
            CHECK(f != NULL);
            if (f != NULL) {
                CHECK(fwrite(files[i][1], 1, strlen(files[i][1]), f) == strlen(files[i][1]));
                fclose(f);
            }
        }
        char note[640];
        snprintf(note, sizeof(note), "%s/notes.txt", dir);
        FILE *other = fopen(note, "wb");
        CHECK(other != NULL);
        if (other != NULL) {
            fputs("ignore", other);
            fclose(other);
        }

        Xgrid2Snapshot *items = NULL;
        size_t count = 0;
        CHECK(xgrid2_snapshot_list(dir, &items, &count) == 0);
        CHECK(count == 2);
        if (count == 2) {
            CHECK(strcmp(items[0].name, "a-slot") == 0 && items[0].size == 1);
            CHECK(strcmp(items[1].name, "b-slot") == 0 && items[1].size == 5);
        }
        xgrid2_snapshot_list_free(items, count);

        for (size_t i = 0; i < 2; i++) {
            CHECK(xgrid2_snapshot_build_path(dir, files[i][0], full, sizeof(full)) == 0);
            remove(full);
        }
        remove(note);
        TEST_RMDIR(dir);
    }
}

static void test_memory(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("MEMORY SIZE", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_SIZE && req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 4096 64", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_READ && req.argc == 2 &&
          req.args[0] == 4096 && req.args[1] == 64 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 4294967295 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_READ &&
          (uint32_t)req.args[0] == UINT32_MAX && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("MEMORY READ 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0 1048577", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ -1 4", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0 4x", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY READ 0", &req) != 0);

    const unsigned char payload[] = { 0x00, 0x5a, 0x00, 0xff };
    char *encoded = xgrid2_base64_encode(payload, sizeof(payload));
    CHECK(encoded != NULL);
    if (encoded != NULL) {
        char line[256];
        snprintf(line, sizeof(line), "MEMORY WRITE 4096 %s", encoded);
        CHECK(xgrid2_control_parse_line(line, &req) == 0);
        CHECK(req.id == XGRID_CMD_MEMORY_WRITE && req.argc == 1 &&
              req.args[0] == 4096 && req.result == XGRID2_RESULT_PLAIN);
        CHECK(req.data != NULL && req.data_length == sizeof(payload));
        CHECK(req.data != NULL &&
              memcmp(req.data, payload, sizeof(payload)) == 0);
        xgrid2_control_request_clear(&req);
        free(encoded);
    }
    CHECK(xgrid2_control_parse_line("MEMORY WRITE 4096 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY WRITE -1 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY WRITE 4096", &req) != 0);

    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 67108864", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_HASH && req.argc == 2 &&
          req.args[0] == 0 && req.args[1] == 67108864 &&
          req.result == XGRID2_RESULT_DATA);
    xgrid2_control_request_clear(&req);
    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("MEMORY HASH 0 4294967295", &req) == 0);
    CHECK(req.id == XGRID_CMD_MEMORY_HASH &&
          (uint32_t)req.args[1] == UINT32_MAX);
    xgrid2_control_request_clear(&req);

    const uint32_t ram = 64u << 20;
    CHECK(xgrid2_memory_range_check(ram, 0, 16, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_OK);
    CHECK(xgrid2_memory_range_check(ram, ram - 4, 4, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_OK);
    CHECK(xgrid2_memory_range_check(ram, ram - 4, 5, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(ram, UINT32_MAX, 1, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(ram, 0, XGRID2_MEMORY_MAX_TRANSFER + 1,
                                    XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_BAD_RANGE);
    CHECK(xgrid2_memory_range_check(0, 0, 1, XGRID2_MEMORY_MAX_TRANSFER) ==
          XGRID2_MEMORY_NOT_READY);
    CHECK(xgrid2_memory_hash("", 0) == 0x811c9dc5u);
    CHECK(xgrid2_memory_hash("hello", 5) == 0x4f9f2cabu);
}

static void test_audio(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("AUDIO", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 0 &&
          req.result == XGRID2_RESULT_STRING);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO REOPEN", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 3 &&
          req.result == XGRID2_RESULT_INT);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO BACKEND sdl", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 1 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "sdl") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO DEVICE USB Headset", &req) == 0);
    CHECK(req.id == XGRID_CMD_AUDIO && req.argc == 1 && req.args[0] == 2 &&
          req.result == XGRID2_RESULT_INT);
    CHECK(req.text != NULL && strcmp(req.text, "USB Headset") == 0);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("AUDIO BACKEND", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO DEVICE", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO REOPEN extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO BACKEND sdl extra", &req) != 0);
    CHECK(xgrid2_control_parse_line("AUDIO UNKNOWN", &req) != 0);
}

static void test_cheat(void)
{
    Xgrid2ControlRequest req;
    CHECK(xgrid2_control_parse_line("CHEAT CLEAR", &req) == 0);
    CHECK(req.id == XGRID_CMD_CHEAT_CLEAR && req.result == XGRID2_RESULT_PLAIN);
    xgrid2_control_request_clear(&req);

    char *name = xgrid2_base64_encode("Infinite health", strlen("Infinite health"));
    char *line = xgrid2_base64_encode("w16 0x00100000 100", strlen("w16 0x00100000 100"));
    CHECK(name != NULL && line != NULL);
    if (name != NULL && line != NULL) {
        char command[256];
        snprintf(command, sizeof(command), "CHEAT ADD 1 0 %s", name);
        CHECK(xgrid2_control_parse_line(command, &req) == 0);
        CHECK(req.id == XGRID_CMD_CHEAT_ADD && req.result == XGRID2_RESULT_INT);
        CHECK(req.argc == 2 && req.args[0] == 1 && req.args[1] == 0);
        CHECK(req.text != NULL && strcmp(req.text, "Infinite health") == 0);
        xgrid2_control_request_clear(&req);

        snprintf(command, sizeof(command), "CHEAT LINE 3 %s", line);
        CHECK(xgrid2_control_parse_line(command, &req) == 0);
        CHECK(req.id == XGRID_CMD_CHEAT_LINE && req.result == XGRID2_RESULT_STRING);
        CHECK(req.argc == 1 && req.args[0] == 3);
        CHECK(req.text != NULL && strcmp(req.text, "w16 0x00100000 100") == 0);
        xgrid2_control_request_clear(&req);
        free(name);
        free(line);
    }

    CHECK(xgrid2_control_parse_line("CHEAT SET 2 1", &req) == 0);
    CHECK(req.id == XGRID_CMD_CHEAT_SET && req.result == XGRID2_RESULT_INT);
    CHECK(req.argc == 2 && req.args[0] == 2 && req.args[1] == 1);
    xgrid2_control_request_clear(&req);

    CHECK(xgrid2_control_parse_line("CHEAT ADD 2 0 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 2 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 0 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT ADD 1 0", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT LINE -1 eA==", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT LINE 0 not-base64", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT SET 2 2", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT SET -1 1", &req) != 0);
    CHECK(xgrid2_control_parse_line("CHEAT UNKNOWN", &req) != 0);
}

static void test_format_response(void)
{
    Xgrid2ControlRequest req;
    Xgrid2ControlResponse resp = {0};
    char *line = NULL;

    memset(&req, 0, sizeof(req));
    req.result = XGRID2_RESULT_INT;
    resp.value = 4;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK 4\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_PLAIN;
    resp.status = -2;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "ERR -2\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_STRING;
    resp.status = 0;
    resp.text = "sdl";
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK c2Rs\n") == 0);
    free(line);

    line = NULL;
    req.result = XGRID2_RESULT_DATA;
    resp.text = NULL;
    resp.data = "ab";
    resp.size = 2;
    CHECK(xgrid2_control_format_response(&req, &resp, &line) == 0);
    CHECK(line != NULL && strcmp(line, "OK YWI=\n") == 0);
    free(line);
}

int main(void)
{
    test_base64();
    test_parse_simple();
    test_stats_and_events();
    test_display();
    test_snapshot();
    test_memory();
    test_audio();
    test_cheat();
    test_format_response();
    if (g_failures != 0) {
        fprintf(stderr, "%d control protocol check(s) failed\n", g_failures);
        return 1;
    }
    printf("XGridCore2 control protocol tests passed\n");
    return 0;
}
