/*
 * XGrid context tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "../../xgrid-core/context/xgrid-context.h"
#include "../../xgrid-core/display/xgrid-display.h"
#include "../../xgrid-core/input/xgrid-input-state.h"

static void test_one_context(void)
{
    char error[256];
    XGridContext *first = xgrid_context_create(error, sizeof(error));
    XGridContext *second;

    g_assert_nonnull(first);
    g_assert_cmpstr(error, ==, "");
    g_assert_true(xgrid_context_current() == first);

    second = xgrid_context_create(error, sizeof(error));
    g_assert_null(second);
    g_assert_nonnull(strstr(error, "already exists"));

    xgrid_context_destroy(first);
    g_assert_null(xgrid_context_current());
}

static void test_one_machine_per_process(void)
{
    char error[256];
    XGridContext *context = xgrid_context_create(error, sizeof(error));

    g_assert_nonnull(context);
    g_assert_false(xgrid_context_machine_running(context));

    g_assert_true(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_false(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "already ran"));
    g_assert_nonnull(strstr(xgrid_context_error(context), "already ran"));

    xgrid_context_set_machine_running(context, true);
    g_assert_true(xgrid_context_machine_running(context));
    xgrid_context_set_machine_running(context, false);
    g_assert_false(xgrid_context_machine_running(context));

    xgrid_context_destroy(context);

    /*
     * A second context is allowed after teardown, but it cannot claim a
     * second machine in the same process.
     */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_context_claim_machine(context, error, sizeof(error)));
    g_assert_nonnull(strstr(error, "already ran"));
    xgrid_context_destroy(context);
}

static void test_display_belongs_to_context(void)
{
    char error[256];
    XGridContext *context;

    g_unsetenv("XGRID_DISPLAY_SHM");

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_nonnull(xgrid_context_display(context));
    g_assert_false(xgrid_display_enabled());

    xgrid_display_set_sink("xgrid-context-test");
    g_assert_true(xgrid_display_enabled());

    xgrid_context_destroy(context);

    /* A fresh context does not inherit the previous display sink. */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_display_enabled());
    xgrid_context_destroy(context);
}

static void test_input_belongs_to_context(void)
{
    char error[256];
    XGridContext *context;

    g_unsetenv("XGRID_INPUT_SHM");

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_nonnull(xgrid_context_input(context));
    g_assert_false(xgrid_input_state_enabled());

    xgrid_input_state_set_sink("xgrid-context-test");
    g_assert_true(xgrid_input_state_enabled());

    xgrid_context_destroy(context);

    /* A fresh context does not inherit the previous input sink. */
    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_false(xgrid_input_state_enabled());
    xgrid_context_destroy(context);
}

static void test_machine_belongs_to_context(void)
{
    char error[256];
    int marker = 1;
    XGridContext *context;

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_machine(context));

    xgrid_context_set_machine(context, &marker);
    g_assert_true(xgrid_context_machine(context) == &marker);
    g_assert_true(xgrid_context_machine_current() == &marker);

    xgrid_context_destroy(context);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_machine(context));
    xgrid_context_destroy(context);
}

static void test_config_belongs_to_context(void)
{
    char error[256];
    int marker = 1;
    XGridContext *context;

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_config(context));

    xgrid_context_set_config(context, &marker);
    g_assert_true(xgrid_context_config(context) == &marker);

    xgrid_context_destroy(context);

    context = xgrid_context_create(error, sizeof(error));
    g_assert_nonnull(context);
    g_assert_null(xgrid_context_config(context));
    xgrid_context_destroy(context);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);

    g_test_add_func("/xgrid/context/one-context", test_one_context);
    g_test_add_func("/xgrid/context/one-machine", test_one_machine_per_process);
    g_test_add_func("/xgrid/context/display", test_display_belongs_to_context);
    g_test_add_func("/xgrid/context/input", test_input_belongs_to_context);
    g_test_add_func("/xgrid/context/machine", test_machine_belongs_to_context);
    g_test_add_func("/xgrid/context/config", test_config_belongs_to_context);

    return g_test_run();
}
