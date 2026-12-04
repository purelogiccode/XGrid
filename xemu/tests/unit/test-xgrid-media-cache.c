/*
 * XGrid media probe cache tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>

#include "../../xgrid-core/media/xgrid-media-cache.h"

static void remove_directory(const char *path)
{
    GDir *directory = g_dir_open(path, 0, NULL);
    const char *name;

    if (directory != NULL) {
        while ((name = g_dir_read_name(directory)) != NULL) {
            char *entry = g_build_filename(path, name, NULL);
            g_remove(entry);
            g_free(entry);
        }
        g_dir_close(directory);
    }
    g_rmdir(path);
}

static void test_cache_round_trip(void)
{
    const char *json = "{\"format\":\"xiso\",\"title\":\"cache test\"}";
    GError *error = NULL;
    char *cache_directory = g_dir_make_tmp("xgrid-media-cache-XXXXXX", &error);
    char *media_directory;
    char *media_path;
    char *cached;

    g_assert_no_error(error);
    g_assert_nonnull(cache_directory);
    media_directory = g_dir_make_tmp("xgrid-media-file-XXXXXX", &error);
    g_assert_no_error(error);
    g_assert_nonnull(media_directory);

    media_path = g_build_filename(media_directory, "disc.iso", NULL);
    g_assert_true(g_file_set_contents(media_path, "header-one", -1, NULL));

    g_assert_null(xgrid_media_cache_lookup(cache_directory, media_path));
    g_assert_true(xgrid_media_cache_store(cache_directory, media_path, json));

    cached = xgrid_media_cache_lookup(cache_directory, media_path);
    g_assert_nonnull(cached);
    g_assert_cmpstr(cached, ==, json);
    g_free(cached);

    /* Same size, different header: the content key must change. */
    g_assert_true(g_file_set_contents(media_path, "header-two", -1, NULL));
    g_assert_null(xgrid_media_cache_lookup(cache_directory, media_path));

    /* A different size is a miss even if the header happens to match. */
    g_assert_true(g_file_set_contents(media_path, "header-one-plus", -1, NULL));
    g_assert_null(xgrid_media_cache_lookup(cache_directory, media_path));

    /* Invalid result payloads never enter the cache. */
    g_assert_false(xgrid_media_cache_store(cache_directory, media_path,
                                           "not-json"));

    g_free(media_path);
    remove_directory(cache_directory);
    remove_directory(media_directory);
    g_free(cache_directory);
    g_free(media_directory);
}

static void test_default_directory(void)
{
    char *directory = xgrid_media_cache_default_directory();

    g_assert_nonnull(directory);
    g_assert_nonnull(strstr(directory, "xgrid"));
    g_free(directory);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/media-cache/round-trip", test_cache_round_trip);
    g_test_add_func("/xgrid/media-cache/default-directory",
                    test_default_directory);
    return g_test_run();
}
