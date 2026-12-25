/*
 * Unit tests for Xbox NV2A Vulkan interpreter pipeline cache keys and reuse.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib.h>
#include "renderer.h"
#include "pipeline-cache.h"

static VkPipeline destroyed[1024];
static unsigned int destroy_count;

static void fake_vkDestroyPipeline(VkDevice device, VkPipeline pipeline,
                                   const VkAllocationCallbacks *allocator)
{
    (void)device;
    (void)allocator;
    g_assert_cmpuint(destroy_count, <, G_N_ELEMENTS(destroyed));
    destroyed[destroy_count++] = pipeline;
}

static void reset_fake(void)
{
    destroy_count = 0;
    memset(destroyed, 0, sizeof(destroyed));
}

static void test_interpreter_pipeline_key_canonicalization(void)
{
    PipelineKey source;
    memset(&source, 0, sizeof(source));
    source.render_pass_state.color_format = VK_FORMAT_R8G8B8A8_UNORM;
    source.render_pass_state.zeta_format = VK_FORMAT_D24_UNORM_S8_UINT;
    source.shader_state.geom.polygon_front_mode = POLY_MODE_LINE;
    source.shader_state.geom.primitive_mode = PRIM_TYPE_POLYGON;
    source.regs[PIPELINE_REG_BLEND] = 0x12345678;
    source.regs[PIPELINE_REG_CONTROL_0] =
        NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE |
        NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE | 0x100;
    source.shader_state.vsh.uniform_attrs = 0x55;
    source.regs[PIPELINE_REG_CONTROL_1] = 0xdeadbeef;
    source.regs[PIPELINE_REG_SETUPRASTER] = 0x77;

    InterpreterPipelineKey first;
    pgraph_vk_make_interpreter_pipeline_key(&source, &first);

    PipelineKey equivalent;
    memset(&equivalent, 0, sizeof(equivalent));
    equivalent.render_pass_state = source.render_pass_state;
    equivalent.shader_state.geom.polygon_front_mode = POLY_MODE_LINE;
    equivalent.shader_state.geom.primitive_mode = PRIM_TYPE_POLYGON;
    equivalent.regs[PIPELINE_REG_BLEND] = 0x12345678;
    equivalent.regs[PIPELINE_REG_CONTROL_0] =
        NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE |
        NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE;
    equivalent.shader_state.vsh.uniform_attrs = 0xaa;
    equivalent.regs[PIPELINE_REG_CONTROL_1] = 0x11111111;
    equivalent.shader_state.geom.polygon_back_mode = POLY_MODE_POINT;

    InterpreterPipelineKey second;
    pgraph_vk_make_interpreter_pipeline_key(&equivalent, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), ==, 0);

    source.regs[PIPELINE_REG_BLEND] ^= 1;
    pgraph_vk_make_interpreter_pipeline_key(&source, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), !=, 0);
    source.regs[PIPELINE_REG_BLEND] ^= 1;

    source.regs[PIPELINE_REG_CONTROL_0] ^=
        NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;
    pgraph_vk_make_interpreter_pipeline_key(&source, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), !=, 0);
    source.regs[PIPELINE_REG_CONTROL_0] ^=
        NV_PGRAPH_CONTROL_0_GREEN_WRITE_ENABLE;

    source.shader_state.geom.primitive_mode = PRIM_TYPE_TRIANGLES;
    pgraph_vk_make_interpreter_pipeline_key(&source, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), !=, 0);
    source.shader_state.geom.primitive_mode = PRIM_TYPE_POLYGON;

    source.shader_state.geom.polygon_front_mode = POLY_MODE_FILL;
    pgraph_vk_make_interpreter_pipeline_key(&source, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), !=, 0);
    source.shader_state.geom.polygon_front_mode = POLY_MODE_LINE;

    source.render_pass_state.color_format = VK_FORMAT_B8G8R8A8_UNORM;
    pgraph_vk_make_interpreter_pipeline_key(&source, &second);
    g_assert_cmpint(memcmp(&first, &second, sizeof(first)), !=, 0);

    PipelineKey canonical;
    pgraph_vk_make_pipeline_key_from_interpreter(&first, &canonical);
    g_assert_cmpuint(canonical.render_pass_state.color_format, ==,
                     VK_FORMAT_R8G8B8A8_UNORM);
    g_assert_cmpuint(canonical.render_pass_state.zeta_format, ==,
                     VK_FORMAT_D24_UNORM_S8_UINT);
    g_assert_cmpint(canonical.shader_state.geom.polygon_front_mode, ==,
                    POLY_MODE_LINE);
    g_assert_cmpint(canonical.shader_state.geom.primitive_mode, ==,
                    PRIM_TYPE_POLYGON);
    g_assert_cmphex(canonical.regs[PIPELINE_REG_BLEND], ==, 0x12345678);
    g_assert_cmphex(canonical.regs[PIPELINE_REG_CONTROL_0], ==,
                    NV_PGRAPH_CONTROL_0_RED_WRITE_ENABLE |
                        NV_PGRAPH_CONTROL_0_ALPHA_WRITE_ENABLE);
    g_assert_cmphex(canonical.regs[PIPELINE_REG_CONTROL_1], ==, 0);
    g_assert_cmpuint(canonical.shader_state.vsh.uniform_attrs, ==, 0);
}

static void test_interpreter_pipeline_cache_reuse_and_finalize(void)
{
    reset_fake();
    pgraph_vk_interpreter_pipeline_cache_init();

    InterpreterPipelineKey key;
    memset(&key, 0, sizeof(key));
    key.render_pass_state.color_format = VK_FORMAT_R8G8B8A8_UNORM;
    key.primitive_mode = PRIM_TYPE_TRIANGLES;

    VkPipeline cached = VK_NULL_HANDLE;
    bool dynamic = false;
    g_assert_false(pgraph_vk_interpreter_pipeline_cache_lookup(
        &key, &cached, &dynamic));

    bool shared = false;
    VkPipeline first = (VkPipeline)(uintptr_t)0x1001;
    g_assert_true(pgraph_vk_interpreter_pipeline_cache_add(
                      &key, first, true, &shared) == first);
    g_assert_true(shared);

    g_assert_true(pgraph_vk_interpreter_pipeline_cache_lookup(
        &key, &cached, &dynamic));
    g_assert_true(cached == first);
    g_assert_true(dynamic);

    VkPipeline duplicate = (VkPipeline)(uintptr_t)0x1002;
    g_assert_true(pgraph_vk_interpreter_pipeline_cache_add(
                      &key, duplicate, false, &shared) == first);
    g_assert_true(shared);
    vkDestroyPipeline((VkDevice)(uintptr_t)0x1, duplicate, NULL);
    g_assert_cmpuint(destroy_count, ==, 1);
    g_assert_true(destroyed[0] == duplicate);

    pgraph_vk_interpreter_pipeline_cache_finalize(
        (VkDevice)(uintptr_t)0x1);
    g_assert_cmpuint(destroy_count, ==, 2);
    g_assert_true(destroyed[1] == first);
}

static void test_interpreter_pipeline_cache_is_bounded(void)
{
    reset_fake();
    pgraph_vk_interpreter_pipeline_cache_init();

    for (unsigned i = 0; i < 512; i++) {
        InterpreterPipelineKey key;
        memset(&key, 0, sizeof(key));
        key.blend = i + 1;
        VkPipeline pipeline = (VkPipeline)(uintptr_t)(0x2000 + i);
        bool shared = false;
        g_assert_true(pgraph_vk_interpreter_pipeline_cache_add(
                          &key, pipeline, (i & 1) != 0, &shared) == pipeline);
        g_assert_true(shared);
    }

    InterpreterPipelineKey overflow_key;
    memset(&overflow_key, 0, sizeof(overflow_key));
    overflow_key.blend = 513;
    VkPipeline overflow = (VkPipeline)(uintptr_t)0x3000;
    bool shared = false;
    g_assert_true(pgraph_vk_interpreter_pipeline_cache_add(
                      &overflow_key, overflow, false, &shared) == overflow);
    g_assert_false(shared);

    VkPipeline cached = VK_NULL_HANDLE;
    bool dynamic = false;
    g_assert_false(pgraph_vk_interpreter_pipeline_cache_lookup(
        &overflow_key, &cached, &dynamic));

    vkDestroyPipeline((VkDevice)(uintptr_t)0x1, overflow, NULL);
    pgraph_vk_interpreter_pipeline_cache_finalize(
        (VkDevice)(uintptr_t)0x1);
    g_assert_cmpuint(destroy_count, ==, 513);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    vkDestroyPipeline = fake_vkDestroyPipeline;

    g_test_add_func("/nv2a/vk-pipeline-cache/interpreter-key-canonical",
                    test_interpreter_pipeline_key_canonicalization);
    g_test_add_func("/nv2a/vk-pipeline-cache/interpreter-reuse-and-finalize",
                    test_interpreter_pipeline_cache_reuse_and_finalize);
    g_test_add_func("/nv2a/vk-pipeline-cache/interpreter-cache-bounded",
                    test_interpreter_pipeline_cache_is_bounded);
    return g_test_run();
}
