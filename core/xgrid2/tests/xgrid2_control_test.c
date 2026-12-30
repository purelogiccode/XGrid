/*
 * XGrid fallback core host on xbased - control protocol parser tests.
 *
 * Standalone test for the dependency-free line parser/response encoder.
 */
#include "xgrid2_control.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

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
    test_format_response();
    if (g_failures != 0) {
        fprintf(stderr, "%d control protocol check(s) failed\n", g_failures);
        return 1;
    }
    printf("XGridCore2 control protocol tests passed\n");
    return 0;
}
