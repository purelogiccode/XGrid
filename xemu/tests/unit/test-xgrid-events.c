/*
 * XGrid event stream tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/events/xgrid-events.h"

static bool g_seen;
static XGridEvent g_event;

static void event_callback(const XGridEvent *event, void *opaque)
{
    (void)opaque;

    g_seen = true;
    g_event = *event;
}

static void test_emit_code(void)
{
    XGridEvent event;

    xgrid_event_init();
    g_seen = false;
    xgrid_event_set_callback(event_callback, NULL);

    xgrid_event_emit_code(XGRID_EVENT_RENDERER, XGRID_EVENT_WARNING,
                          XGRID_EVENT_CODE_RENDERER_FALLBACK, "renderer", 1,
                          "fallback");
    g_assert_true(g_seen);
    g_assert_cmpint(g_event.type, ==, XGRID_EVENT_RENDERER);
    g_assert_cmpint(g_event.level, ==, XGRID_EVENT_WARNING);
    g_assert_cmpuint(g_event.code, ==, XGRID_EVENT_CODE_RENDERER_FALLBACK);
    g_assert_cmpint(g_event.value, ==, 1);
    g_assert_cmpstr(g_event.subsystem, ==, "renderer");
    g_assert_cmpstr(g_event.message, ==, "fallback");

    g_assert_true(xgrid_event_get(g_event.sequence, &event));
    g_assert_cmpuint(event.code, ==, XGRID_EVENT_CODE_RENDERER_FALLBACK);
    g_assert_cmpstr(event.message, ==, "fallback");

    xgrid_event_set_callback(NULL, NULL);
}

static void test_plain_emit_has_no_code(void)
{
    XGridEvent event;

    xgrid_event_init();
    xgrid_event_emit(XGRID_EVENT_LOG, XGRID_EVENT_INFO, "core", 0, "plain");
    g_assert_true(xgrid_event_get(xgrid_event_sequence(), &event));
    g_assert_cmpuint(event.code, ==, XGRID_EVENT_CODE_NONE);
}

static void test_json_has_code(void)
{
    size_t length = 0;
    char *json;

    xgrid_event_init();
    xgrid_event_emit_code(XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                          XGRID_EVENT_CODE_DISC_INVALID, "disc", 2,
                          "bad disc");
    json = xgrid_events_to_json(0, &length);
    g_assert_nonnull(json);
    g_assert_cmpuint(length, >, 0);
    g_assert_nonnull(strstr(json, "\"code\":4"));
    g_assert_nonnull(strstr(json, "\"value\":2"));
    g_assert_nonnull(strstr(json, "\"message\":\"bad disc\""));
    g_free(json);
}

static void test_log_helper(void)
{
    xgrid_event_init();
    g_seen = false;
    xgrid_event_set_callback(event_callback, NULL);
    g_assert_true(xgrid_event_has_callback());

    xgrid_event_log(XGRID_EVENT_WARNING, "test", "value %d", 7);
    g_assert_true(g_seen);
    g_assert_cmpint(g_event.type, ==, XGRID_EVENT_LOG);
    g_assert_cmpint(g_event.level, ==, XGRID_EVENT_WARNING);
    g_assert_cmpuint(g_event.code, ==, XGRID_EVENT_CODE_NONE);
    g_assert_cmpstr(g_event.subsystem, ==, "test");
    g_assert_cmpstr(g_event.message, ==, "value 7");

    xgrid_event_set_callback(NULL, NULL);
    g_assert_false(xgrid_event_has_callback());
}

static void test_rings_are_independent(void)
{
    XGridEventRing *first = xgrid_event_ring_create();
    XGridEventRing *second = xgrid_event_ring_create();
    XGridEvent event;

    g_assert_nonnull(first);
    g_assert_nonnull(second);

    xgrid_event_ring_emit(first, XGRID_EVENT_LOG, XGRID_EVENT_ERROR,
                          XGRID_EVENT_CODE_DISC_INVALID, "disc", 2,
                          "first");
    g_assert_cmpuint(xgrid_event_ring_sequence(first), ==, 1);
    g_assert_cmpuint(xgrid_event_ring_sequence(second), ==, 0);
    g_assert_true(xgrid_event_ring_get(first, 1, &event));
    g_assert_cmpstr(event.message, ==, "first");
    g_assert_false(xgrid_event_ring_get(second, 1, &event));

    xgrid_event_ring_destroy(first);
    xgrid_event_ring_destroy(second);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/events/code", test_emit_code);
    g_test_add_func("/xgrid/events/plain", test_plain_emit_has_no_code);
    g_test_add_func("/xgrid/events/json", test_json_has_code);
    g_test_add_func("/xgrid/events/log", test_log_helper);
    g_test_add_func("/xgrid/events/rings", test_rings_are_independent);

    return g_test_run();
}
