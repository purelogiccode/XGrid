/*
 * Unit tests for the Xbox NV2A Vulkan SPIR-V memory cache and worker.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "hw/xbox/nv2a/nv2a_int.h"
#include "renderer.h"
#include "ui/xemu-settings.h"

static struct config test_config;

struct config *xemu_config(void)
{
    return &test_config;
}

typedef enum FakeCacheLoadMode {
    FAKE_CACHE_LOAD_MISS,
    FAKE_CACHE_LOAD_HIT,
    FAKE_CACHE_LOAD_CORRUPT,
} FakeCacheLoadMode;

static struct {
    FakeCacheLoadMode load_mode;
    GByteArray *load_data;
    unsigned int load_calls;
    unsigned int store_calls;
    unsigned int compile_calls;
    char *last_name;
    size_t last_store_size;
    QemuThread load_thread;
} fake;

static GMutex fake_block_mutex;
static GCond fake_block_cond;
static bool fake_block_compile;
static bool fake_compile_blocked;
static bool fake_release_compile;

static GMutex fake_done_mutex;
static GCond fake_done_cond;

static void reset_fake(void)
{
    g_free(fake.last_name);
    fake.last_name = NULL;
    fake.load_mode = FAKE_CACHE_LOAD_MISS;
    fake.load_data = NULL;
    fake.load_calls = 0;
    fake.store_calls = 0;
    fake.compile_calls = 0;
    fake.last_store_size = 0;
}

GByteArray *pgraph_vk_cache_load(const char *name)
{
    fake.load_calls++;
    g_free(fake.last_name);
    fake.last_name = g_strdup(name);
    qemu_thread_get_self(&fake.load_thread);

    switch (fake.load_mode) {
    case FAKE_CACHE_LOAD_MISS:
        return NULL;
    case FAKE_CACHE_LOAD_CORRUPT: {
        GByteArray *spirv = g_byte_array_new();
        const guint8 bad[] = { 0x01, 0x02, 0x03, 0x04 };
        g_byte_array_append(spirv, bad, sizeof(bad));
        return spirv;
    }
    case FAKE_CACHE_LOAD_HIT:
        return g_byte_array_new_take(g_memdup2(fake.load_data->data,
                                               fake.load_data->len),
                                     fake.load_data->len);
    }
    g_assert_not_reached();
}

bool pgraph_vk_cache_store_async(const char *name, const void *data,
                                 size_t size)
{
    (void)name;
    (void)data;
    fake.store_calls++;
    fake.last_store_size = size;
    return true;
}

int64_t nv2a_profile_compile_begin(void)
{
    if (fake_block_compile) {
        g_mutex_lock(&fake_block_mutex);
        fake_compile_blocked = true;
        g_cond_broadcast(&fake_block_cond);
        while (!fake_release_compile) {
            g_cond_wait(&fake_block_cond, &fake_block_mutex);
        }
        g_mutex_unlock(&fake_block_mutex);
    }
    fake.compile_calls++;
    return 0;
}

void nv2a_profile_shader_compile_end(int64_t start_us)
{
    (void)start_us;
}

void xgrid_event_emit_code(uint32_t type, uint32_t level, uint32_t code,
                           const char *subsystem, int32_t value,
                           const char *message)
{
    (void)type;
    (void)level;
    (void)code;
    (void)subsystem;
    (void)value;
    (void)message;
}

#include "hw/xbox/nv2a/pgraph/vk/glsl.c"

static QemuThread main_thread;

static bool same_thread(const QemuThread *a, const QemuThread *b)
{
#ifdef _WIN32
    return a->tid == b->tid;
#else
    return pthread_equal(a->thread, b->thread) != 0;
#endif
}

static void assert_valid_spirv(const GByteArray *spirv)
{
    g_assert_nonnull(spirv);
    g_assert_cmpuint(spirv->len, >=, sizeof(uint32_t));
    g_assert_cmpuint(spirv->len % sizeof(uint32_t), ==, 0);
    g_assert_cmphex(((const uint32_t *)spirv->data)[0], ==, 0x07230203u);
}

static const char *const trivial_vertex_glsl =
    "#version 450\n"
    "void main()\n"
    "{\n"
    "    gl_Position = vec4(0.0);\n"
    "}\n";

static void test_spv_cache_worker_compile_and_memory_hit(void)
{
    PGRAPHVkState *r = g_new0(PGRAPHVkState, 1);
    r->vk_api_version = VK_API_VERSION_1_1;

    reset_fake();
    fake.load_mode = FAKE_CACHE_LOAD_MISS;
    GByteArray *first = pgraph_vk_get_spv_keyed(
        r, VK_SHADER_STAGE_VERTEX_BIT, trivial_vertex_glsl,
        0x1111222233334444ULL, false);
    assert_valid_spirv(first);
    g_assert_cmpuint(fake.load_calls, ==, 1);
    g_assert_cmpuint(fake.compile_calls, ==, 1);
    g_assert_cmpuint(fake.store_calls, ==, 1);
    g_assert_cmpuint(fake.last_store_size, ==, first->len);
    g_assert_nonnull(fake.last_name);
    g_assert_true(g_str_has_prefix(fake.last_name, "spirv-"));
    g_assert_true(g_str_has_suffix(fake.last_name, ".spv"));
    g_assert_false(same_thread(&fake.load_thread, &main_thread));

    GByteArray *second = pgraph_vk_get_spv_keyed(
        r, VK_SHADER_STAGE_VERTEX_BIT, trivial_vertex_glsl,
        0x1111222233334444ULL, true);
    g_assert_true(second == first);
    g_assert_cmpuint(fake.load_calls, ==, 1);
    g_assert_cmpuint(fake.compile_calls, ==, 1);
    g_assert_cmpuint(fake.store_calls, ==, 1);

    g_byte_array_unref(second);
    g_byte_array_unref(first);
    g_free(r);
}

static void test_spv_cache_disk_hit_skips_compile(void)
{
    PGRAPHVkState *r = g_new0(PGRAPHVkState, 1);
    r->vk_api_version = VK_API_VERSION_1_1;

    GByteArray *spirv = g_byte_array_new();
    const uint32_t words[] = { 0x07230203u, 0x00010000u, 0, 1 };
    g_byte_array_append(spirv, (const guint8 *)words, sizeof(words));

    reset_fake();
    fake.load_mode = FAKE_CACHE_LOAD_HIT;
    fake.load_data = spirv;
    GByteArray *loaded = pgraph_vk_get_spv_keyed(
        r, VK_SHADER_STAGE_FRAGMENT_BIT, trivial_vertex_glsl,
        0x5555666677778888ULL, false);
    assert_valid_spirv(loaded);
    g_assert_cmpuint(loaded->len, ==, sizeof(words));
    g_assert_cmpuint(fake.load_calls, ==, 1);
    g_assert_cmpuint(fake.compile_calls, ==, 0);
    g_assert_cmpuint(fake.store_calls, ==, 0);

    GByteArray *again = pgraph_vk_get_spv_keyed(
        r, VK_SHADER_STAGE_FRAGMENT_BIT, trivial_vertex_glsl,
        0x5555666677778888ULL, false);
    g_assert_true(again == loaded);
    g_assert_cmpuint(fake.load_calls, ==, 1);

    g_byte_array_unref(again);
    g_byte_array_unref(loaded);
    g_byte_array_unref(spirv);
    g_free(r);
}

static void test_spv_cache_corrupt_disk_entry_recompiles(void)
{
    PGRAPHVkState *r = g_new0(PGRAPHVkState, 1);
    r->vk_api_version = VK_API_VERSION_1_1;

    reset_fake();
    fake.load_mode = FAKE_CACHE_LOAD_CORRUPT;
    GByteArray *spirv = pgraph_vk_get_spv_keyed(
        r, VK_SHADER_STAGE_VERTEX_BIT, trivial_vertex_glsl,
        0x9999aaaabbbbccccULL, false);
    assert_valid_spirv(spirv);
    g_assert_cmpuint(fake.load_calls, ==, 1);
    g_assert_cmpuint(fake.compile_calls, ==, 1);
    g_assert_cmpuint(fake.store_calls, ==, 1);
    g_byte_array_unref(spirv);
    g_free(r);
}

typedef struct FakeRequest {
    PGRAPHVkState *r;
    VkShaderStageFlagBits stage;
    const char *glsl;
    uint64_t hash;
    bool background;
    GByteArray *result;
    bool done;
} FakeRequest;

static void *fake_request_thread(void *opaque)
{
    FakeRequest *request = opaque;
    request->result = pgraph_vk_get_spv_keyed(
        request->r, request->stage, request->glsl, request->hash,
        request->background);
    g_mutex_lock(&fake_done_mutex);
    request->done = true;
    g_cond_broadcast(&fake_done_cond);
    g_mutex_unlock(&fake_done_mutex);
    return NULL;
}

static void wait_fake_request(FakeRequest *request)
{
    g_mutex_lock(&fake_done_mutex);
    while (!request->done) {
        g_cond_wait(&fake_done_cond, &fake_done_mutex);
    }
    g_mutex_unlock(&fake_done_mutex);
}

static void test_spv_cache_lookup_not_blocked_by_compile(void)
{
    PGRAPHVkState *r = g_new0(PGRAPHVkState, 1);
    r->vk_api_version = VK_API_VERSION_1_1;

    GByteArray *disk_data = g_byte_array_new();
    const uint32_t words[] = { 0x07230203u, 0x00010000u, 0, 1 };
    g_byte_array_append(disk_data, (const guint8 *)words, sizeof(words));

    reset_fake();
    fake.load_mode = FAKE_CACHE_LOAD_MISS;
    fake_block_compile = true;
    fake_compile_blocked = false;
    fake_release_compile = false;

    FakeRequest compile_request = {
        .r = r,
        .stage = VK_SHADER_STAGE_VERTEX_BIT,
        .glsl = trivial_vertex_glsl,
        .hash = 0xaaaaaaaaaaaaaaaaULL,
        .background = true,
    };
    QemuThread compile_thread;
    qemu_thread_create(&compile_thread, "fake.spv.compile",
                       fake_request_thread, &compile_request,
                       QEMU_THREAD_JOINABLE);

    g_mutex_lock(&fake_block_mutex);
    while (!fake_compile_blocked) {
        g_cond_wait(&fake_block_cond, &fake_block_mutex);
    }
    g_mutex_unlock(&fake_block_mutex);

    fake.load_mode = FAKE_CACHE_LOAD_HIT;
    fake.load_data = disk_data;
    fake.load_calls = 0;
    fake.compile_calls = 0;
    fake.store_calls = 0;

    FakeRequest hit_request = {
        .r = r,
        .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
        .glsl = trivial_vertex_glsl,
        .hash = 0xbbbbbbbbbbbbbbbbULL,
        .background = false,
    };
    QemuThread hit_thread;
    qemu_thread_create(&hit_thread, "fake.spv.hit", fake_request_thread,
                       &hit_request, QEMU_THREAD_JOINABLE);
    wait_fake_request(&hit_request);
    qemu_thread_join(&hit_thread);
    assert_valid_spirv(hit_request.result);
    g_assert_cmpuint(fake.load_calls, ==, 1);
    g_assert_cmpuint(fake.compile_calls, ==, 0);
    g_assert_cmpuint(fake.store_calls, ==, 0);
    g_byte_array_unref(hit_request.result);

    g_mutex_lock(&fake_block_mutex);
    fake_release_compile = true;
    g_cond_broadcast(&fake_block_cond);
    g_mutex_unlock(&fake_block_mutex);
    wait_fake_request(&compile_request);
    qemu_thread_join(&compile_thread);
    assert_valid_spirv(compile_request.result);
    g_assert_cmpuint(fake.compile_calls, ==, 1);
    g_assert_cmpuint(fake.store_calls, ==, 1);
    g_byte_array_unref(compile_request.result);

    fake_block_compile = false;
    fake.load_data = NULL;
    reset_fake();
    g_byte_array_unref(disk_data);
    g_free(r);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_mutex_init(&fake_block_mutex);
    g_cond_init(&fake_block_cond);
    g_mutex_init(&fake_done_mutex);
    g_cond_init(&fake_done_cond);
    qemu_thread_get_self(&main_thread);
    pgraph_vk_init_glsl_compiler();

    g_test_add_func("/nv2a/vk-spv-cache/worker-compile-and-memory-hit",
                    test_spv_cache_worker_compile_and_memory_hit);
    g_test_add_func("/nv2a/vk-spv-cache/disk-hit-skips-compile",
                    test_spv_cache_disk_hit_skips_compile);
    g_test_add_func("/nv2a/vk-spv-cache/corrupt-disk-entry-recompiles",
                    test_spv_cache_corrupt_disk_entry_recompiles);
    g_test_add_func("/nv2a/vk-spv-cache/lookup-not-blocked-by-compile",
                    test_spv_cache_lookup_not_blocked_by_compile);

    int result = g_test_run();
    pgraph_vk_finalize_glsl_compiler();
    reset_fake();
    g_mutex_clear(&fake_block_mutex);
    g_cond_clear(&fake_block_cond);
    g_mutex_clear(&fake_done_mutex);
    g_cond_clear(&fake_done_cond);
    return result;
}
