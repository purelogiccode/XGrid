/*
 * XGrid diagnostics snapshot tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "glib/gstdio.h"
#include <utime.h>
#include "ui/xemu-os-utils.h"
#include "../../xgrid-core/diagnostics/xgrid-crash.h"
#include "../../xgrid-core/diagnostics/xgrid-diagnostics.h"
#include "../../xgrid-core/events/xgrid-events.h"
#include "xemu-version.h"

const int xemu_version_major = 0;
const int xemu_version_minor = 8;
const int xemu_version_patch = 139;
const char *xemu_version = "0.8.139";
const char *xemu_commit = "test-commit";
const char *xemu_date = "2026-12-10";

const char *xemu_get_os_info(void)
{
    return "TestOS 1.0";
}

const char *xgrid_crash_directory(void)
{
    return g_getenv("XGRID_CRASH_DIR");
}

static void test_snapshot_contains_identity_and_renderer(void)
{
    size_t length = 0;
    char *json;

    xgrid_event_init();
    xgrid_diagnostics_set_renderer("VULKAN");
    xgrid_diagnostics_set_graphics("vulkan", "0x10de", "Test GPU", "1.2.3");
    xgrid_event_log(XGRID_EVENT_ERROR, "test", "boom %d", 7);
    xgrid_event_emit_code(XGRID_EVENT_RENDERER, XGRID_EVENT_ERROR,
                          XGRID_EVENT_CODE_RENDERER_FALLBACK, "renderer", 1,
                          "renderer failed");

    json = xgrid_diagnostics_to_json(&length);

    g_assert_nonnull(json);
    g_assert_true(length > 0);
    g_assert_nonnull(strstr(json, "\"coreVersion\":\"0.8.139\""));
    g_assert_nonnull(strstr(json, "\"coreCommit\":\"test-commit\""));
    g_assert_nonnull(strstr(json, "\"os\":\"TestOS 1.0\""));
    g_assert_nonnull(strstr(json, "\"renderer\":\"VULKAN\""));
    g_assert_nonnull(strstr(json, "\"device\":\"Test GPU\""));
    g_assert_nonnull(strstr(json, "\"message\":\"boom 7\""));
    g_assert_nonnull(strstr(json, "\"events\":["));
    g_assert_nonnull(strstr(json, "\"message\":\"renderer failed\""));
    g_assert_nonnull(strstr(json, "\"level\":2"));

    g_free(json);
}

static void test_snapshot_prefers_json_crash_report(void)
{
    gchar *directory = NULL;
    gchar *dump = NULL;
    gchar *json_report = NULL;
    gchar *text_report = NULL;
    struct utimbuf times;
    char *json;
    GError *error = NULL;

    directory = g_dir_make_tmp("xgrid-diagnostics-XXXXXX", &error);
    g_assert_no_error(error);
    g_assert_nonnull(directory);

    dump = g_build_filename(directory, "xgrid-crash-1-42.dmp", NULL);
    json_report = g_build_filename(directory, "xgrid-crash-1-42.json", NULL);
    text_report = g_build_filename(directory, "xgrid-crash-1-42.txt", NULL);
    g_assert_true(g_file_set_contents(dump, "dump", -1, NULL));
    g_assert_true(g_file_set_contents(json_report, "{\"message\":\"unexpected exit\"}", -1, NULL));
    g_assert_true(g_file_set_contents(text_report, "backtrace", -1, NULL));
    times.actime = 1000000000;
    times.modtime = 1000000000;
    g_assert_cmpint(g_utime(dump, &times), ==, 0);
    g_assert_cmpint(g_utime(json_report, &times), ==, 0);
    times.modtime = 1000000010;
    g_assert_cmpint(g_utime(text_report, &times), ==, 0);

    g_setenv("XGRID_CRASH_DIR", directory, TRUE);
    json = xgrid_diagnostics_to_json(NULL);
    g_assert_nonnull(strstr(json, "\"crashReport\":"));
    g_assert_nonnull(strstr(json, "xgrid-crash-1-42.json"));
    g_free(json);

    g_unsetenv("XGRID_CRASH_DIR");
    g_free(dump);
    g_free(json_report);
    g_free(text_report);
    const gchar *names[] = {
        "xgrid-crash-1-42.dmp",
        "xgrid-crash-1-42.json",
        "xgrid-crash-1-42.txt",
    };
    for (size_t i = 0; i < G_N_ELEMENTS(names); i++) {
        gchar *path = g_build_filename(directory, names[i], NULL);
        g_remove(path);
        g_free(path);
    }
    g_rmdir(directory);
    g_free(directory);
}

static void test_snapshot_prefers_newest_crash_report(void)
{
    gchar *directory = NULL;
    gchar *old_json = NULL;
    gchar *new_text = NULL;
    struct utimbuf times;
    char *json;
    GError *error = NULL;

    directory = g_dir_make_tmp("xgrid-diagnostics-XXXXXX", &error);
    g_assert_no_error(error);
    g_assert_nonnull(directory);

    old_json = g_build_filename(directory, "xgrid-crash-1-42.json", NULL);
    new_text = g_build_filename(directory, "xgrid-crash-2-43.txt", NULL);
    g_assert_true(g_file_set_contents(old_json, "{}", -1, NULL));
    g_assert_true(g_file_set_contents(new_text, "backtrace", -1, NULL));
    times.actime = 1000000000;
    times.modtime = 1000000000;
    g_assert_cmpint(g_utime(old_json, &times), ==, 0);
    times.modtime = 1000000010;
    g_assert_cmpint(g_utime(new_text, &times), ==, 0);

    g_setenv("XGRID_CRASH_DIR", directory, TRUE);
    json = xgrid_diagnostics_to_json(NULL);
    g_assert_nonnull(strstr(json, "xgrid-crash-2-43.txt"));
    g_free(json);

    g_unsetenv("XGRID_CRASH_DIR");
    g_remove(old_json);
    g_remove(new_text);
    g_rmdir(directory);
    g_free(old_json);
    g_free(new_text);
    g_free(directory);
}

static void test_snapshot_handles_null_strings(void)
{
    char *json;

    xgrid_event_init();
    xgrid_diagnostics_set_renderer(NULL);
    xgrid_diagnostics_set_graphics(NULL, NULL, NULL, NULL);

    json = xgrid_diagnostics_to_json(NULL);

    g_assert_nonnull(json);
    g_assert_nonnull(strstr(json, "\"renderer\":\"\""));
    g_assert_nonnull(strstr(json, "\"backend\":\"\""));
    g_assert_nonnull(strstr(json, "\"vendor\":\"\""));
    g_assert_nonnull(strstr(json, "\"device\":\"\""));
    g_assert_nonnull(strstr(json, "\"version\":\"\"}"));

    g_free(json);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/diagnostics/snapshot", test_snapshot_contains_identity_and_renderer);
    g_test_add_func("/xgrid/diagnostics/crash-report", test_snapshot_prefers_json_crash_report);
    g_test_add_func("/xgrid/diagnostics/newest-crash-report",
                    test_snapshot_prefers_newest_crash_report);
    g_test_add_func("/xgrid/diagnostics/null-strings", test_snapshot_handles_null_strings);
    return g_test_run();
}
