/*
 * XGrid control-line parser tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/control/xgrid-control-parse.h"
#include "../../xgrid-core/record/xgrid-record-encoder.h"

typedef struct TestCase {
    const char *line;
    uint32_t id;
    uint32_t argc;
    int32_t args[XGRID_COMMAND_MAX_ARGS];
    const char *text;
    XGridControlResultKind result;
    bool quit;
} TestCase;

static const TestCase valid_cases[] = {
    { "PING", XGRID_CMD_PING, 0, { 0 }, NULL, XGRID_CONTROL_RESULT_INT,
      false },
    { "QUIT", 0, 0, { 0 }, NULL, XGRID_CONTROL_RESULT_PLAIN, true },
    { "STEP", XGRID_CMD_STEP, 0, { 0 }, NULL, XGRID_CONTROL_RESULT_PLAIN,
      false },
    { "PAUSE 0", XGRID_CMD_PAUSE, 1, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "PAUSE 1", XGRID_CMD_PAUSE, 1, { 1 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "SPEED", XGRID_CMD_SPEED_GET, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_INT, false },
    { "SPEED -150", XGRID_CMD_SPEED_SET, 1, { -150 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "CONFIG", XGRID_CMD_CONFIG_GET, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "CONFIG SET display.filter=2", XGRID_CMD_CONFIG_SET, 0, { 0 },
      "display.filter=2", XGRID_CONTROL_RESULT_PLAIN, false },
    { "CONFIG RESET", XGRID_CMD_CONFIG_RESET, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "CONFIG RESET display.filter", XGRID_CMD_CONFIG_RESET, 0, { 0 },
      "display.filter", XGRID_CONTROL_RESULT_PLAIN, false },
    { "SNAPSHOT SAVE c2F2ZTE=", XGRID_CMD_SNAPSHOT_SAVE, 0, { 0 }, "save1",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "SNAPSHOT NAME 3", XGRID_CMD_SNAPSHOT_NAME, 1, { 3 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "SNAPSHOT SIZE 3", XGRID_CMD_SNAPSHOT_SIZE, 1, { 3 }, NULL,
      XGRID_CONTROL_RESULT_INT, false },
    { "SNAPSHOT ERROR", XGRID_CMD_SNAPSHOT_ERROR, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "XMU ATTACH 1:2:aGVsbG8=", XGRID_CMD_XMU_ATTACH, 2, { 1, 2 }, "hello",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "XMU PATH 0:3", XGRID_CMD_XMU_PATH, 2, { 0, 3 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "DISC LOAD aGVsbG8=", XGRID_CMD_DISC_LOAD, 0, { 0 }, "hello",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "MEDIA PROBE aGVsbG8=", XGRID_CMD_MEDIA_PROBE, 0, { 0 }, "hello",
      XGRID_CONTROL_RESULT_STRING, false },
    { "MEDIA BROWSE aGVsbG8= 1 2", XGRID_CMD_MEDIA_BROWSE, 2, { 1, 2 },
      "hello", XGRID_CONTROL_RESULT_STRING, false },
    { "RECORD START aGVsbG8= 60 80", XGRID_CMD_RECORD_START, 3,
      { 60, 80, XGRID_RECORD_ENCODER_AUTO }, "hello",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "RECORD START aGVsbG8= 60 80 nvenc", XGRID_CMD_RECORD_START, 3,
      { 60, 80, XGRID_RECORD_ENCODER_NVENC }, "hello",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "RECORD ENCODER", XGRID_CMD_RECORD_ENCODER, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "INPUT RECORD START aGVsbG8=", XGRID_CMD_INPUT_RECORD_START, 0, { 0 },
      "hello", XGRID_CONTROL_RESULT_PLAIN, false },
    { "INPUT PLAY STOP", XGRID_CMD_INPUT_PLAY_STOP, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "INPUT INFO", XGRID_CMD_INPUT_INFO, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_DATA, false },
    { "INPUT PLAY UNTIL aGVsbG8= 0 100", XGRID_CMD_INPUT_PLAY_UNTIL, 2,
      { 0, 100 }, "hello", XGRID_CONTROL_RESULT_PLAIN, false },
    { "INPUT RERECORD START aGVsbG8= 0 100",
      XGRID_CMD_INPUT_RERECORD_START, 2, { 0, 100 }, "hello",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "FRAME HASH", XGRID_CMD_FRAME_HASH, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_DATA, false },
    { "MEMORY READ 4096 1024", XGRID_CMD_MEMORY_READ, 2, { 4096, 1024 },
      NULL, XGRID_CONTROL_RESULT_DATA, false },
    { "MEMORY WRITE 4096 deadbeef", XGRID_CMD_MEMORY_WRITE, 1, { 4096 },
      "deadbeef", XGRID_CONTROL_RESULT_PLAIN, false },
    { "AUDIO DEVICE foo bar", XGRID_CMD_AUDIO, 1, { 2 }, "foo bar",
      XGRID_CONTROL_RESULT_INT, false },
    { "AUDIO DEVICE", XGRID_CMD_AUDIO, 1, { 2 }, "",
      XGRID_CONTROL_RESULT_INT, false },
    { "AUDIO VOLUME 0.5", XGRID_CMD_AUDIO, 1, { 4 }, "0.5",
      XGRID_CONTROL_RESULT_INT, false },
    { "DISPLAY COLOR -1 0 1 500", XGRID_CMD_PRESENT_COLOR, 4,
      { -1, 0, 1, 500 }, NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY GEOMETRY 1 -20", XGRID_CMD_PRESENT_GEOMETRY, 2, { 1, -20 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY ASPECT 4x3 center", XGRID_CMD_PRESENT_ASPECT, 2, { 2, 1 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY ASPECT 16:9 stretch", XGRID_CMD_PRESENT_ASPECT, 2, { 3, 2 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY CROP 96 96 72 72", XGRID_CMD_PRESENT_CROP, 4,
      { 96, 96, 72, 72 }, NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY ANISOTROPY 16", XGRID_CMD_PRESENT_ANISOTROPY, 1, { 16 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY FXAA 1", XGRID_CMD_PRESENT_FXAA, 1, { 1 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY DOWNSAMPLE 4", XGRID_CMD_PRESENT_DOWNSAMPLE, 1, { 4 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY PRESET", XGRID_CMD_PRESENT_PRESET, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY PRESET Y3J0L2NydC1sb3R0ZXMuc2xhbmdw",
      XGRID_CMD_PRESENT_PRESET, 0, { 0 }, "crt/crt-lottes.slangp",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY PRESET-PARAMS", XGRID_CMD_PRESENT_PRESET_PARAMS, 0, { 0 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY PRESET-PARAMS c2hhZG93TWFzaz0xLjU=",
      XGRID_CMD_PRESENT_PRESET_PARAMS, 0, { 0 }, "shadowMask=1.5",
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-POSITION 3", XGRID_CMD_PRESENT_OVERLAY, 2, { 0, 3 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-SCALE 2", XGRID_CMD_PRESENT_OVERLAY, 2, { 1, 2 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-OPACITY 80", XGRID_CMD_PRESENT_OVERLAY, 2, { 2, 80 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-DETAIL 2", XGRID_CMD_PRESENT_OVERLAY, 2, { 3, 2 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-INTERVAL 500", XGRID_CMD_PRESENT_OVERLAY, 2,
      { 4, 500 }, NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY OVERLAY-MARGIN 24", XGRID_CMD_PRESENT_OVERLAY, 2, { 5, 24 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY FPS -1", XGRID_CMD_PRESENT_FPS_LIMIT, 1, { -1 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY INPUT-OVERLAY 1", XGRID_CMD_PRESENT_INPUT_OVERLAY, 1, { 1 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "DISPLAY STATS-OVERLAY 1", XGRID_CMD_PRESENT_STATS_OVERLAY, 1, { 1 },
      NULL, XGRID_CONTROL_RESULT_PLAIN, false },
    { "EVENTS 9", XGRID_CMD_EVENTS, 1, { 9 }, NULL,
      XGRID_CONTROL_RESULT_DATA, false },
    { "STATS", XGRID_CMD_STATS, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_DATA, false },
    { "DIAGNOSTICS", XGRID_CMD_DIAGNOSTICS, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_STRING, false },
    { "STATS_SUBSCRIBE 100", XGRID_CMD_STATS_SUBSCRIBE, 1, { 100 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "WINDOW FULLSCREEN 2", XGRID_CMD_WINDOW_FULLSCREEN, 1, { 2 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "WINDOW EXCLUSIVE 1", XGRID_CMD_WINDOW_EXCLUSIVE, 1, { 1 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "WINDOW EXCLUSIVE 0", XGRID_CMD_WINDOW_EXCLUSIVE, 1, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "CHEAT CLEAR", XGRID_CMD_CHEAT_CLEAR, 0, { 0 }, NULL,
      XGRID_CONTROL_RESULT_PLAIN, false },
    { "CHEAT ADD 0 1 QW1tbw==", XGRID_CMD_CHEAT_ADD, 2, { 0, 1 }, "Ammo",
      XGRID_CONTROL_RESULT_INT, false },
    { "CHEAT LINE 3 dzMyIDB4MTAwMCAx", XGRID_CMD_CHEAT_LINE, 1, { 3 },
      "w32 0x1000 1", XGRID_CONTROL_RESULT_STRING, false },
    { "CHEAT SET 2 1", XGRID_CMD_CHEAT_SET, 2, { 2, 1 }, NULL,
      XGRID_CONTROL_RESULT_INT, false },
};

static const char *invalid_cases[] = {
    "",
    "   ",
    "bogus",
    "PING 1",
    "PAUSE 2",
    "PAUSE ",
    "PAUSE 1 2",
    "SPEED x",
    "CONFIG SET",
    "CONFIG NOPE",
    "SNAPSHOT SAVE",
    "SNAPSHOT SAVE !!!",
    "SNAPSHOT NAME -1",
    "SNAPSHOT NAME 1x",
    "SNAPSHOT SIZE -1",
    "SNAPSHOT SIZE 1x",
    "XMU ATTACH 1:2",
    "XMU ATTACH 1:2:",
    "MEDIA BROWSE aGVsbG8= -1",
    "MEDIA PROBE aGVsbG8= 1",
    "RECORD START aGVsbG8= 0 80",
    "RECORD START aGVsbG8= 60 101",
    "RECORD START aGVsbG8= 121 80",
    "RECORD START aGVsbG8= 60 80 bogus",
    "MEMORY READ 0 0",
    "MEMORY READ 4294967296 1",
    "MEMORY HASH 0 0",
    "DISPLAY FILTER 13",
    "DISPLAY FPS 1001",
    "DISPLAY FPS -2",
    "DISPLAY OVERLAY 2",
    "DISPLAY COLOR 1 2 3",
    "DISPLAY GEOMETRY 2 10",
    "DISPLAY GEOMETRY 1 -21",
    "DISPLAY GEOMETRY 1 21",
    "DISPLAY ASPECT 4x3 stretchy",
    "DISPLAY ASPECT 5x4 scale",
    "DISPLAY ASPECT auto",
    "DISPLAY CROP 97 0 0 0",
    "DISPLAY CROP 0 0 73 0",
    "DISPLAY CROP 0 0 0",
    "DISPLAY ANISOTROPY 3",
    "DISPLAY ANISOTROPY 32",
    "DISPLAY FXAA 2",
    "DISPLAY DOWNSAMPLE 3",
    "DISPLAY PRESET !!!",
    "DISPLAY PRESET aGVsbG8= extra",
    "DISPLAY PRESET-PARAMS !!!",
    "DISPLAY PRESET-UNKNOWN 1",
    "DISPLAY OVERLAY-POSITION 4",
    "DISPLAY OVERLAY-SCALE 5",
    "DISPLAY OVERLAY-OPACITY 10",
    "DISPLAY OVERLAY-DETAIL 3",
    "DISPLAY OVERLAY-INTERVAL 99",
    "DISPLAY OVERLAY-MARGIN 97",
    "DISPLAY INPUT-OVERLAY 2",
    "DISPLAY STATS-OVERLAY 2",
    "DISPLAY OVERLAY-UNKNOWN 1",
    "FRAME HASH 1",
    "INPUT PLAY UNTIL aGVsbG8= 0",
    "INPUT RERECORD START aGVsbG8= 0",
    "AUDIO REOPEN x",
    "AUDIO VOLUME",
    "AUDIO VOLUME 0.5 extra",
    "WINDOW FULLSCREEN 3",
    "WINDOW EXCLUSIVE 2",
    "WINDOW EXCLUSIVE",
    "WINDOW 2",
    "DIAGNOSTICS 1",
    "STATS_SUBSCRIBE 60001",
    "EVENTS -1",
    "CHEAT",
    "CHEAT CLEAR 1",
    "CHEAT ADD 0 1",
    "CHEAT ADD 2 1 QW1tbw==",
    "CHEAT ADD 0 2 QW1tbw==",
    "CHEAT ADD 0 1 !!!",
    "CHEAT LINE 1",
    "CHEAT LINE -1 QW1tbw==",
    "CHEAT LINE 1 !!!",
    "CHEAT SET 1 2",
    "CHEAT SET -1 1",
    "CHEAT SET 1",
    "CHEAT UNKNOWN",
};

static void test_valid_lines(void)
{
    for (size_t i = 0; i < G_N_ELEMENTS(valid_cases); i++) {
        const TestCase *test = &valid_cases[i];
        XGridControlRequest request;

        g_assert_cmpint(xgrid_control_parse_line(test->line, &request), ==, 0);
        g_assert_cmpuint(request.id, ==, test->id);
        g_assert_cmpuint(request.argc, ==, test->argc);
        g_assert_cmpint(request.result, ==, test->result);
        g_assert_cmpint(request.quit, ==, test->quit);
        for (uint32_t arg = 0; arg < test->argc; arg++) {
            g_assert_cmpint(request.args[arg], ==, test->args[arg]);
        }
        if (test->text == NULL) {
            g_assert_null(request.text);
        } else {
            g_assert_cmpstr(request.text, ==, test->text);
        }

        xgrid_control_request_clear(&request);
        g_assert_null(request.text);
    }
}

static void test_invalid_lines(void)
{
    for (size_t i = 0; i < G_N_ELEMENTS(invalid_cases); i++) {
        XGridControlRequest request;

        g_assert_cmpint(xgrid_control_parse_line(invalid_cases[i], &request),
                        ==, -1);
        g_assert_null(request.text);
    }
}

static void test_null_line(void)
{
    XGridControlRequest request;

    g_assert_cmpint(xgrid_control_parse_line(NULL, &request), ==, -1);
    g_assert_cmpint(xgrid_control_parse_line("PING", NULL), ==, -1);
}

static void test_ignores_surrounding_space(void)
{
    XGridControlRequest request;

    g_assert_cmpint(xgrid_control_parse_line("  \tPING\r\n ", &request), ==, 0);
    g_assert_cmpuint(request.id, ==, XGRID_CMD_PING);
    xgrid_control_request_clear(&request);
}

static uint64_t fuzz_state;

static uint32_t fuzz_next(void)
{
    fuzz_state ^= fuzz_state >> 12;
    fuzz_state ^= fuzz_state << 25;
    fuzz_state ^= fuzz_state >> 27;
    return (uint32_t)((fuzz_state * 0x2545F4914F6CDD1Dull) >> 32);
}

static void test_mutated_lines(void)
{
    static const char *seeds[] = {
        "PING",
        "PAUSE 1",
        "CONFIG SET display.filter=2",
        "SNAPSHOT SAVE c2F2ZTE=",
        "XMU ATTACH 1:2:aGVsbG8=",
        "MEDIA BROWSE aGVsbG8= 1 2",
        "RECORD START aGVsbG8= 60 80",
        "MEMORY WRITE 4096 deadbeef",
        "AUDIO DEVICE foo bar",
        "DISPLAY COLOR -1 0 1 500",
        "WINDOW FULLSCREEN 2",
    };
    uint8_t buffer[256];

    fuzz_state = 0x9E3779B97F4A7C15ull;

    for (uint32_t iteration = 0; iteration < 50000; iteration++) {
        const char *seed = seeds[fuzz_next() % G_N_ELEMENTS(seeds)];
        size_t length = strlen(seed);
        uint32_t operations = 1 + fuzz_next() % 8;

        memcpy(buffer, seed, length);
        for (uint32_t op = 0; op < operations; op++) {
            switch (fuzz_next() % 5) {
            case 0:
                if (length > 0) {
                    buffer[fuzz_next() % length] ^= (uint8_t)(1u << (fuzz_next() % 8));
                }
                break;
            case 1:
                if (length > 0) {
                    buffer[fuzz_next() % length] = (uint8_t)fuzz_next();
                }
                break;
            case 2:
                if (length + 1 < sizeof(buffer)) {
                    size_t at = fuzz_next() % (length + 1);
                    memmove(buffer + at + 1, buffer + at, length - at);
                    buffer[at] = (uint8_t)fuzz_next();
                    length++;
                }
                break;
            case 3:
                if (length > 0) {
                    size_t at = fuzz_next() % length;
                    memmove(buffer + at, buffer + at + 1, length - at - 1);
                    length--;
                }
                break;
            case 4:
                length = fuzz_next() % (length + 1);
                break;
            default:
                break;
            }
        }
        if (length == sizeof(buffer)) {
            length--;
        }
        buffer[length] = '\0';

        {
            XGridControlRequest request;

            if (xgrid_control_parse_line((const char *)buffer, &request) == 0) {
                g_assert_cmpuint(request.argc, <=, XGRID_COMMAND_MAX_ARGS);
                xgrid_control_request_clear(&request);
            }
        }
    }
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/control/valid", test_valid_lines);
    g_test_add_func("/xgrid/control/invalid", test_invalid_lines);
    g_test_add_func("/xgrid/control/null", test_null_line);
    g_test_add_func("/xgrid/control/space", test_ignores_surrounding_space);
    g_test_add_func("/xgrid/control/mutated", test_mutated_lines);

    return g_test_run();
}
