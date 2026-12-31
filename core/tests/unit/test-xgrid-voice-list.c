/*
 * XGrid APU voice-list walk tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/audio/xgrid-voice-list.h"

typedef struct VoiceListTest {
    uint16_t next[XGRID_VOICE_LIST_MAX];
    uint16_t visited[XGRID_VOICE_LIST_MAX];
    unsigned int visited_count;
    uint16_t stop_at;
    bool stop_enabled;
} VoiceListTest;

static uint16_t test_next(void *opaque, uint16_t voice)
{
    VoiceListTest *test = opaque;

    g_assert_cmpuint(voice, <, XGRID_VOICE_LIST_MAX);
    return test->next[voice];
}

static bool test_visit(void *opaque, uint16_t voice)
{
    VoiceListTest *test = opaque;

    g_assert_cmpuint(test->visited_count, <, XGRID_VOICE_LIST_MAX);
    test->visited[test->visited_count++] = voice;
    return !test->stop_enabled || voice != test->stop_at;
}

static void test_init(VoiceListTest *test)
{
    memset(test, 0, sizeof(*test));
    for (unsigned int i = 0; i < XGRID_VOICE_LIST_MAX; i++) {
        test->next[i] = XGRID_VOICE_LIST_END;
    }
}

static void assert_visited(const VoiceListTest *test, const uint16_t *expected,
                           unsigned int expected_count)
{
    g_assert_cmpuint(test->visited_count, ==, expected_count);
    for (unsigned int i = 0; i < expected_count; i++) {
        g_assert_cmpuint(test->visited[i], ==, expected[i]);
    }
}

static void test_linear_list(void)
{
    static const uint16_t expected[] = { 4, 9, 17 };
    VoiceListTest test;
    unsigned int count;

    test_init(&test);
    test.next[4] = 9;
    test.next[9] = 17;
    count = xgrid_voice_list_walk(4, test_next, test_visit, &test);

    g_assert_cmpuint(count, ==, 3);
    assert_visited(&test, expected, 3);

    test.visited_count = 0;
    g_assert_cmpuint(xgrid_voice_list_walk(XGRID_VOICE_LIST_END, test_next,
                                           test_visit, &test),
                     ==, 0);
    g_assert_cmpuint(test.visited_count, ==, 0);
}

static void test_cyclic_list_stops_after_unique_voices(void)
{
    static const uint16_t expected[] = { 2, 5, 7 };
    VoiceListTest test;
    unsigned int count;

    test_init(&test);
    test.next[2] = 5;
    test.next[5] = 7;
    test.next[7] = 2;
    count = xgrid_voice_list_walk(2, test_next, test_visit, &test);

    g_assert_cmpuint(count, ==, 3);
    assert_visited(&test, expected, 3);

    test_init(&test);
    test.next[6] = 6;
    count = xgrid_voice_list_walk(6, test_next, test_visit, &test);
    g_assert_cmpuint(count, ==, 1);
    g_assert_cmpuint(test.visited_count, ==, 1);
    g_assert_cmpuint(test.visited[0], ==, 6);
}

static void test_invalid_handle_stops_without_reading(void)
{
    static const uint16_t expected[] = { 3 };
    VoiceListTest test;
    unsigned int count;

    test_init(&test);
    test.next[3] = XGRID_VOICE_LIST_MAX;
    count = xgrid_voice_list_walk(3, test_next, test_visit, &test);

    g_assert_cmpuint(count, ==, 1);
    assert_visited(&test, expected, 1);

    test_init(&test);
    g_assert_cmpuint(xgrid_voice_list_walk(XGRID_VOICE_LIST_MAX, test_next,
                                           test_visit, &test),
                     ==, 0);
    g_assert_cmpuint(test.visited_count, ==, 0);
}

static void test_visit_can_end_walk_early(void)
{
    static const uint16_t expected[] = { 1, 2 };
    VoiceListTest test;
    unsigned int count;

    test_init(&test);
    test.next[1] = 2;
    test.next[2] = 3;
    test.next[3] = 4;
    test.stop_enabled = true;
    test.stop_at = 2;
    count = xgrid_voice_list_walk(1, test_next, test_visit, &test);

    g_assert_cmpuint(count, ==, 2);
    assert_visited(&test, expected, 2);
}

static void test_full_list_visits_each_voice_once(void)
{
    VoiceListTest test;
    unsigned int count;

    test_init(&test);
    for (unsigned int i = 0; i < XGRID_VOICE_LIST_MAX; i++) {
        test.next[i] =
            i + 1 < XGRID_VOICE_LIST_MAX ? i + 1 : XGRID_VOICE_LIST_END;
    }

    count = xgrid_voice_list_walk(0, test_next, test_visit, &test);
    g_assert_cmpuint(count, ==, XGRID_VOICE_LIST_MAX);
    g_assert_cmpuint(test.visited_count, ==, XGRID_VOICE_LIST_MAX);
    for (unsigned int i = 0; i < XGRID_VOICE_LIST_MAX; i++) {
        g_assert_cmpuint(test.visited[i], ==, i);
    }
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/voice-list/linear", test_linear_list);
    g_test_add_func("/xgrid/voice-list/cyclic",
                    test_cyclic_list_stops_after_unique_voices);
    g_test_add_func("/xgrid/voice-list/invalid",
                    test_invalid_handle_stops_without_reading);
    g_test_add_func("/xgrid/voice-list/early-stop",
                    test_visit_can_end_walk_early);
    g_test_add_func("/xgrid/voice-list/full",
                    test_full_list_visits_each_voice_once);
    return g_test_run();
}
