/*
 * XGrid lifecycle tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/events/xgrid-events.h"
#include "../../xgrid-core/lifecycle/xgrid-lifecycle.h"

typedef struct TestState {
    XGridLifecyclePhase order[XGRID_LIFECYCLE__COUNT];
    int count;
    bool fail_create;
} TestState;

static bool seen_event;
static XGridEvent last_event;

static void event_callback(const XGridEvent *event, void *opaque)
{
    (void)opaque;

    seen_event = true;
    last_event = *event;
}

static void record(TestState *state, XGridLifecyclePhase phase)
{
    state->order[state->count++] = phase;
}

static bool parse_step(void *opaque, char *error, size_t size)
{
    TestState *state = opaque;

    record(state, XGRID_LIFECYCLE_PARSE);
    (void)error;
    (void)size;
    return true;
}

static bool configure_step(void *opaque, char *error, size_t size)
{
    TestState *state = opaque;

    record(state, XGRID_LIFECYCLE_CONFIGURE);
    (void)error;
    (void)size;
    return true;
}

static bool create_step(void *opaque, char *error, size_t size)
{
    TestState *state = opaque;

    record(state, XGRID_LIFECYCLE_CREATE);
    if (state->fail_create) {
        snprintf(error, size, "boom");
        return false;
    }
    return true;
}

static bool run_step(void *opaque, char *error, size_t size)
{
    TestState *state = opaque;

    record(state, XGRID_LIFECYCLE_RUN);
    (void)error;
    (void)size;
    return true;
}

static bool stop_step(void *opaque, char *error, size_t size)
{
    TestState *state = opaque;

    record(state, XGRID_LIFECYCLE_STOP);
    (void)error;
    (void)size;
    return true;
}

static XGridLifecycleOps make_ops(TestState *state)
{
    XGridLifecycleOps ops = {
        .parse = parse_step,
        .configure = configure_step,
        .create = create_step,
        .run = run_step,
        .stop = stop_step,
        .opaque = state,
    };

    return ops;
}

static void test_order(void)
{
    TestState state = { 0 };
    XGridLifecycleOps ops = make_ops(&state);
    char error[256];

    xgrid_event_init();
    g_assert_true(xgrid_lifecycle_run(&ops, error, sizeof(error)));
    g_assert_cmpstr(error, ==, "");
    g_assert_cmpint(state.count, ==, XGRID_LIFECYCLE__COUNT);
    for (int i = 0; i < XGRID_LIFECYCLE__COUNT; i++) {
        g_assert_cmpint(state.order[i], ==, i);
    }
}

static void test_failure_stops(void)
{
    TestState state = { .fail_create = true };
    XGridLifecycleOps ops = make_ops(&state);
    char error[256];

    xgrid_event_init();
    seen_event = false;
    xgrid_event_set_callback(event_callback, NULL);

    g_assert_false(xgrid_lifecycle_run(&ops, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "create"));
    g_assert_nonnull(strstr(error, "boom"));
    g_assert_cmpint(state.count, ==, 4);
    g_assert_cmpint(state.order[0], ==, XGRID_LIFECYCLE_PARSE);
    g_assert_cmpint(state.order[1], ==, XGRID_LIFECYCLE_CONFIGURE);
    g_assert_cmpint(state.order[2], ==, XGRID_LIFECYCLE_CREATE);
    g_assert_cmpint(state.order[3], ==, XGRID_LIFECYCLE_STOP);

    g_assert_true(seen_event);
    g_assert_cmpint(last_event.type, ==, XGRID_EVENT_STATE);
    g_assert_cmpint(last_event.level, ==, XGRID_EVENT_ERROR);
    g_assert_cmpuint(last_event.code, ==, XGRID_EVENT_CODE_LIFECYCLE_FAILED);
    g_assert_nonnull(strstr(last_event.message, "create: boom"));

    xgrid_event_set_callback(NULL, NULL);
}

static void test_requires_all_steps(void)
{
    XGridLifecycleOps ops = { 0 };
    char error[256];

    g_assert_false(xgrid_lifecycle_run(&ops, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "requires"));
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/lifecycle/order", test_order);
    g_test_add_func("/xgrid/lifecycle/failure", test_failure_stops);
    g_test_add_func("/xgrid/lifecycle/incomplete", test_requires_all_steps);

    return g_test_run();
}
