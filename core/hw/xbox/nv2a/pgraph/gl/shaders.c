/*
 * Geforce NV2A PGRAPH OpenGL Renderer
 *
 * Copyright (c) 2015 espes
 * Copyright (c) 2015 Jannik Vogel
 * Copyright (c) 2020-2025 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "qemu/osdep.h"
#include "qemu/fast-hash.h"
#include "qemu/mstring.h"
#include <glib/gstdio.h>

#include "xemu-version.h"
#include "ui/xemu-settings.h"
#include "hw/xbox/nv2a/debug_gl.h"
#include "hw/xbox/nv2a/pgraph/util.h"
#include "xgrid-core/gl/xgrid-shader-cache.h"
#include "debug.h"
#include "renderer.h"

/*
 * Background preloading and cache writes are both bounded: a large per-title
 * cache must not turn into unbounded memory or queue growth.
 */
#define SHADER_PRELOAD_MAX_ENTRIES 512
#define SHADER_PRELOAD_MAX_PROGRAM_BYTES (64 * 1024 * 1024)
#define SHADER_CACHE_WRITER_MAX_JOBS 128
#define SHADER_CACHE_WRITER_MAX_BYTES (64 * 1024 * 1024)

typedef struct ShaderPreloadEntry {
    uint64_t hash;
    bool cancelled;
    bool ready;
    bool started;
    bool requested;
    ShaderState state;
    GLenum program_format;
    void *program;
    size_t program_size;
    GLuint gl_program;
    ShaderUniformLocs uniform_locs;
} ShaderPreloadEntry;

typedef struct ShaderCacheWriteJob {
    uint64_t hash;
    ShaderState state;
    GLenum program_format;
    void *program;
    size_t program_size;
} ShaderCacheWriteJob;

static bool shader_parallel_compile_supported(void)
{
    static int supported = -1;

    if (supported < 0) {
        supported = glo_check_extension("GL_ARB_parallel_shader_compile") ||
                    glo_check_extension("GL_KHR_parallel_shader_compile");
    }
    return supported;
}

static void shader_wait_program_completion(GLuint program)
{
    if (!shader_parallel_compile_supported()) {
        return;
    }

    unsigned int spins = 0;
    for (;;) {
        GLint complete = GL_FALSE;
        glGetProgramiv(program, GL_COMPLETION_STATUS_KHR, &complete);
        if (complete) {
            return;
        }
        if (++spins < 32) {
            g_thread_yield();
        } else {
            g_usleep(100);
        }
    }
}

static void shader_abort_on_compile_failure(GLuint shader, const char *name)
{
    GLint compiled = 0;

    glGetShaderiv(shader, GL_COMPILE_STATUS, &compiled);
    if (compiled) {
        return;
    }

    GLchar *log = NULL;
    GLint log_length = 0;
    glGetShaderiv(shader, GL_INFO_LOG_LENGTH, &log_length);
    log = g_malloc0(MAX(log_length, 1) * sizeof(GLchar));
    glGetShaderInfoLog(shader, log_length, NULL, log);
    fprintf(stderr, "nv2a: %s compilation failed: %s\n", name, log);
    g_free(log);
    abort();
}

static GLenum get_gl_primitive_mode(enum ShaderPolygonMode polygon_mode, enum ShaderPrimitiveMode primitive_mode)
{
    switch (primitive_mode) {
    case PRIM_TYPE_POINTS: return GL_POINTS;
    case PRIM_TYPE_LINES: return GL_LINES;
    case PRIM_TYPE_LINE_LOOP: return GL_LINE_LOOP;
    case PRIM_TYPE_LINE_STRIP: return GL_LINE_STRIP;
    case PRIM_TYPE_TRIANGLES: return GL_TRIANGLES;
    case PRIM_TYPE_TRIANGLE_STRIP: return GL_TRIANGLE_STRIP;
    case PRIM_TYPE_TRIANGLE_FAN: return GL_TRIANGLE_FAN;
    case PRIM_TYPE_QUADS: return GL_LINES_ADJACENCY;
    case PRIM_TYPE_QUAD_STRIP: return GL_LINE_STRIP_ADJACENCY;
    case PRIM_TYPE_POLYGON:
        if (polygon_mode == POLY_MODE_LINE) {
            return GL_LINE_LOOP;
        } else if (polygon_mode == POLY_MODE_FILL) {
            return GL_TRIANGLE_FAN;
        }

        assert(!"PRIM_TYPE_POLYGON with invalid polygon_mode");
        return 0;
    default:
        assert(!"Invalid primitive_mode");
        return 0;
    }
}

static GLuint create_gl_shader(GLenum gl_shader_type,
                               const char *code,
                               const char *name)
{
    NV2A_GL_DGROUP_BEGIN("Creating new %s", name);

    NV2A_DPRINTF("compile new %s, code:\n%s\n", name, code);

    GLuint shader = glCreateShader(gl_shader_type);
    glShaderSource(shader, 1, &code, 0);
    glCompileShader(shader);

    /*
     * With parallel shader compile available the driver may compile this
     * shader in the background. Do not query COMPILE_STATUS here: that would
     * serialize each stage. Anything that links the shader waits once for the
     * program and reports compile failures there.
     */
    if (!shader_parallel_compile_supported()) {
        shader_abort_on_compile_failure(shader, name);
    }

    NV2A_GL_DGROUP_END();

    return shader;
}

static void set_texture_sampler_uniforms(ShaderBinding *binding)
{
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        char samplerName[16];
        snprintf(samplerName, sizeof(samplerName), "texSamp%d", i);
        GLint texSampLoc =
            glGetUniformLocation(binding->gl_program, samplerName);
        if (texSampLoc >= 0) {
            glUniform1i(texSampLoc, i);
        }
    }
    binding->sampler_uniforms_set = true;
}

static void update_shader_uniform_locs(GLuint gl_program,
                                       ShaderUniformLocs *locs)
{
    char tmp[64];

    for (int i = 0; i < ARRAY_SIZE(locs->vsh); i++) {
        const char *name = VshUniformInfo[i].name;
        if (VshUniformInfo[i].count > 1) {
            snprintf(tmp, sizeof(tmp), "%s[0]", name);
            name = tmp;
        }
        locs->vsh[i] = glGetUniformLocation(gl_program, name);
    }

    for (int i = 0; i < ARRAY_SIZE(locs->psh); i++) {
        const char *name = PshUniformInfo[i].name;
        if (PshUniformInfo[i].count > 1) {
            snprintf(tmp, sizeof(tmp), "%s[0]", name);
            name = tmp;
        }
        locs->psh[i] = glGetUniformLocation(gl_program, name);
    }
}

static void shader_module_cache_entry_init(Lru *lru, LruNode *node,
                                           const void *key)
{
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    memcpy(&module->key, key, sizeof(ShaderModuleCacheKey));

    const char *kind_str;
    MString *code;

    switch (module->key.kind) {
    case GL_VERTEX_SHADER:
        kind_str = "vertex shader";
        code = pgraph_glsl_gen_vsh(&module->key.vsh.state,
                                   module->key.vsh.glsl_opts);
        break;
    case GL_GEOMETRY_SHADER:
        kind_str = "geometry shader";
        code = pgraph_glsl_gen_geom(&module->key.geom.state,
                                    module->key.geom.glsl_opts);
        break;
    case GL_FRAGMENT_SHADER:
        kind_str = "fragment shader";
        code = pgraph_glsl_gen_psh(&module->key.psh.state,
                                   module->key.psh.glsl_opts);
        break;
    default:
        assert(!"Invalid shader module kind");
        kind_str = "unknown";
        code = NULL;
    }

    module->gl_shader =
        create_gl_shader(module->key.kind, mstring_get_str(code), kind_str);
    mstring_unref(code);
}

static void shader_module_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    glDeleteShader(module->gl_shader);
}

static bool shader_module_cache_entry_compare(Lru *lru, LruNode *node,
                                              const void *key)
{
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    return memcmp(&module->key, key, sizeof(ShaderModuleCacheKey));
}

static GLuint get_shader_module_for_key(PGRAPHGLState *r,
                                        const ShaderModuleCacheKey *key)
{
    uint64_t hash = fast_hash((void *)key, sizeof(ShaderModuleCacheKey));
    LruNode *node = lru_lookup(&r->shader_module_cache, hash, key);
    ShaderModuleCacheEntry *module =
        container_of(node, ShaderModuleCacheEntry, node);
    return module->gl_shader;
}

static void generate_shaders(PGRAPHGLState *r, ShaderBinding *binding)
{
    int64_t compile_start = nv2a_profile_compile_begin();
    GLuint program = glCreateProgram();

    ShaderState *state = &binding->state;
    ShaderModuleCacheKey key;
    GLuint modules[3];
    const char *module_names[3];
    int module_count = 0;

    bool need_geometry_shader = pgraph_glsl_need_geom(&state->geom);
    if (need_geometry_shader) {
        memset(&key, 0, sizeof(key));
        key.kind = GL_GEOMETRY_SHADER;
        key.geom.state = state->geom;
        modules[module_count] = get_shader_module_for_key(r, &key);
        module_names[module_count] = "geometry shader";
        glAttachShader(program, modules[module_count]);
        module_count++;
    }

    /* create the vertex shader */
    memset(&key, 0, sizeof(key));
    key.kind = GL_VERTEX_SHADER;
    key.vsh.state = state->vsh;
    key.vsh.glsl_opts.prefix_outputs = need_geometry_shader;
    modules[module_count] = get_shader_module_for_key(r, &key);
    module_names[module_count] = "vertex shader";
    glAttachShader(program, modules[module_count]);
    module_count++;

    /* generate a fragment shader from register combiners */
    memset(&key, 0, sizeof(key));
    key.kind = GL_FRAGMENT_SHADER;
    key.psh.state = state->psh;
    modules[module_count] = get_shader_module_for_key(r, &key);
    module_names[module_count] = "fragment shader";
    glAttachShader(program, modules[module_count]);
    module_count++;

    /* link the program; with parallel compile this waits for all stages once */
    glLinkProgram(program);
    shader_wait_program_completion(program);
    GLint linked = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &linked);
    if(!linked) {
        for (int i = 0; i < module_count; i++) {
            shader_abort_on_compile_failure(modules[i], module_names[i]);
        }
        GLchar log[2048];
        glGetProgramInfoLog(program, 2048, NULL, log);
        fprintf(stderr, "nv2a: shader linking failed: %s\n", log);
        abort();
    }

    glUseProgram(program);

    binding->gl_program = program;
    binding->gl_primitive_mode = get_gl_primitive_mode(
        state->geom.polygon_front_mode, state->geom.primitive_mode);
    binding->initialized = true;

    set_texture_sampler_uniforms(binding);

    /* validate the program */
    GLint valid = 0;
    glValidateProgram(program);
    glGetProgramiv(program, GL_VALIDATE_STATUS, &valid);
    if (!valid) {
        GLchar log[1024];
        glGetProgramInfoLog(program, 1024, NULL, log);
        fprintf(stderr, "nv2a: shader validation failed: %s\n", log);
        abort();
    }

    update_shader_uniform_locs(binding->gl_program, &binding->uniform_locs);
    /*
     * Validation above saw sampler assignments, but leave them for the first
     * bind pass to install once after shader-cache export.
     */
    binding->sampler_uniforms_set = false;
    nv2a_profile_shader_compile_end(compile_start);
}

static char *shader_gl_vendor = NULL;
static char *shader_gl_version = NULL;

static const char *shader_get_cache_root(void)
{
    if (g_config.general.shader_cache_dir && g_config.general.shader_cache_dir[0]) {
        return g_config.general.shader_cache_dir;
    }
    return xemu_settings_get_base_path();
}

static void shader_create_cache_folder(void)
{
    const char *cache_root = shader_get_cache_root();
    g_mkdir_with_parents(cache_root, 0700);
    char *shader_path = g_strdup_printf("%s/shaders", cache_root);
    g_mkdir_with_parents(shader_path, 0700);
    g_free(shader_path);
}

static char *shader_get_lru_cache_path(void)
{
    return g_strdup_printf("%s/shader_cache_list", shader_get_cache_root());
}

static char *shader_get_bin_directory(uint64_t hash)
{
    return g_strdup_printf("%s/shaders/%04x", shader_get_cache_root(),
                           (uint32_t)(hash >> 48));
}

static char *shader_get_binary_path(const char *shader_bin_dir, uint64_t hash)
{
    uint64_t bin_mask = (uint64_t)0xffff << 48;
    return g_strdup_printf("%s/%012" PRIx64, shader_bin_dir, hash & ~bin_mask);
}

static void shader_write_lru_list_entry_to_disk(Lru *lru, LruNode *node,
                                                void *opaque)
{
    GByteArray *lru_list = (GByteArray *)opaque;

    if (!lru_is_node_in_use(lru, node)) {
        return;
    }
    g_byte_array_append(lru_list, (const guint8 *)&node->hash,
                        sizeof(node->hash));
}

static void shader_cache_flush_worker(PGRAPHGLState *r)
{
    if (!r->shader_worker_started) {
        return;
    }

    qemu_mutex_lock(&r->shader_cache_lock);
    qatomic_set(&r->shader_preload_cancel, true);
    qemu_cond_broadcast(&r->shader_cache_cond);
    while (!r->shader_worker_preload_done || r->shader_worker_busy ||
           !g_queue_is_empty(&r->shader_write_jobs)) {
        qemu_cond_broadcast(&r->shader_cache_cond);
        qemu_cond_wait(&r->shader_cache_cond, &r->shader_cache_lock);
    }
    qemu_mutex_unlock(&r->shader_cache_lock);
}

void pgraph_gl_shader_write_cache_reload_list(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (!g_config.perf.cache_shaders) {
        qatomic_set(&r->shader_cache_writeback_pending, false);
        qemu_event_set(&r->shader_cache_writeback_complete);
        return;
    }

    char *shader_lru_path = shader_get_lru_cache_path();
    shader_cache_flush_worker(r);

    GByteArray *lru_list = g_byte_array_new();
    LruNode *node;
    QTAILQ_FOREACH(node, &r->shader_cache.global, next_global) {
        shader_write_lru_list_entry_to_disk(&r->shader_cache, node, lru_list);
    }

    GError *error = NULL;
    if (!g_file_set_contents(shader_lru_path, (const char *)lru_list->data,
                             lru_list->len, &error)) {
        fprintf(stderr, "nv2a: Failed to write shader LRU cache %s: %s\n",
                shader_lru_path, error != NULL ? error->message : "unknown error");
        g_clear_error(&error);
    }
    g_byte_array_unref(lru_list);
    g_free(shader_lru_path);

    lru_flush(&r->shader_cache);

    qatomic_set(&r->shader_cache_writeback_pending, false);
    qemu_event_set(&r->shader_cache_writeback_complete);
}

static bool shader_load_program_binary(GLenum program_format,
                                       const void *program, size_t program_size,
                                       GLuint *out_program,
                                       ShaderUniformLocs *out_locs)
{
    GLuint gl_program = glCreateProgram();

    while (glGetError() != GL_NO_ERROR) {
        /* Clear any stale error left by another subsystem. */
    }
    glProgramBinary(gl_program, program_format, program, (GLsizei)program_size);
    GLint gl_error = glGetError();
    if (gl_error != GL_NO_ERROR) {
        NV2A_DPRINTF(
            "failed to load shader binary from disk: GL error code %d\n",
            gl_error);
        glDeleteProgram(gl_program);
        return false;
    }

    GLint link_status = GL_FALSE;
    glGetProgramiv(gl_program, GL_LINK_STATUS, &link_status);
    if (!link_status) {
        NV2A_DPRINTF(
            "failed to load shader binary from disk: link status is FALSE\n");
        glDeleteProgram(gl_program);
        return false;
    }

    update_shader_uniform_locs(gl_program, out_locs);
    *out_program = gl_program;
    return true;
}

static XGridShaderCacheResult shader_read_cache_file(
    const char *shader_path, size_t max_program_size, ShaderState *out_state,
    GLenum *out_program_format, void **out_program, size_t *out_program_size)
{
    GStatBuf cache_stat;
    gchar *contents = NULL;
    gsize length = 0;
    uint32_t program_format = 0;
    guint8 *program = NULL;
    size_t program_size = 0;
    XGridShaderCacheResult result;

    *out_program = NULL;
    *out_program_size = 0;

    if (g_stat(shader_path, &cache_stat) != 0 || cache_stat.st_size <= 0) {
        return XGRID_SHADER_CACHE_INVALID;
    }

    size_t metadata_overhead =
        3 * (sizeof(uint64_t) + XGRID_SHADER_CACHE_MAX_METADATA_SIZE) +
        sizeof(uint32_t) + sizeof(ShaderState) + sizeof(size_t);
    if ((uint64_t)cache_stat.st_size >
        metadata_overhead + XGRID_SHADER_CACHE_MAX_PROGRAM_SIZE) {
        return XGRID_SHADER_CACHE_INVALID;
    }
    if ((uint64_t)cache_stat.st_size > metadata_overhead + max_program_size) {
        return XGRID_SHADER_CACHE_TOO_LARGE;
    }

    if (!g_file_get_contents(shader_path, &contents, &length, NULL)) {
        return XGRID_SHADER_CACHE_INVALID;
    }

    result = xgrid_shader_cache_parse(
        (const guint8 *)contents, (size_t)length, xemu_version, shader_gl_vendor,
        shader_gl_version, out_state, sizeof(*out_state), max_program_size,
        &program_format, &program, &program_size);
    g_free(contents);

    if (result != XGRID_SHADER_CACHE_OK) {
        g_free(program);
        return result;
    }

    *out_program_format = (GLenum)program_format;
    *out_program = program;
    *out_program_size = program_size;
    return XGRID_SHADER_CACHE_OK;
}

static void shader_preload_entry_free(gpointer data)
{
    ShaderPreloadEntry *entry = data;

    if (entry->gl_program != 0) {
        glDeleteProgram(entry->gl_program);
    }
    g_free(entry->program);
    g_free(entry);
}

static void shader_preload_mark_cancelled(PGRAPHGLState *r, uint64_t hash)
{
    qemu_mutex_lock(&r->shader_cache_lock);
    ShaderPreloadEntry *entry =
        g_hash_table_lookup(r->shader_preload_table, &hash);
    if (entry && !entry->ready) {
        entry->cancelled = true;
    }
    qemu_cond_broadcast(&r->shader_cache_cond);
    qemu_mutex_unlock(&r->shader_cache_lock);
}

static bool shader_preload_choose(PGRAPHGLState *r, uint64_t *out_hash)
{
    ShaderPreloadEntry *chosen = NULL;

    qemu_mutex_lock(&r->shader_cache_lock);
    for (int pass = 0; pass < 2 && chosen == NULL; pass++) {
        for (guint i = 0; i < r->shader_preload_hashes->len; i++) {
            uint64_t hash =
                g_array_index(r->shader_preload_hashes, uint64_t, i);
            ShaderPreloadEntry *entry =
                g_hash_table_lookup(r->shader_preload_table, &hash);
            if (!entry || entry->started || entry->cancelled || entry->ready) {
                continue;
            }
            if (pass == 0 && !entry->requested) {
                continue;
            }
            chosen = entry;
            break;
        }
    }
    if (chosen != NULL) {
        chosen->started = true;
        *out_hash = chosen->hash;
    }
    qemu_mutex_unlock(&r->shader_cache_lock);
    return chosen != NULL;
}

static void shader_preload_from_disk(PGRAPHGLState *r)
{
    size_t program_bytes = 0;

    if (r->shader_preload_hashes == NULL) {
        return;
    }

    for (;;) {
        if (qatomic_read(&r->shader_preload_cancel) ||
            qatomic_read(&r->shader_worker_stopping)) {
            break;
        }

        uint64_t hash;
        if (!shader_preload_choose(r, &hash)) {
            break;
        }

        char *shader_bin_dir = shader_get_bin_directory(hash);
        char *shader_path = shader_get_binary_path(shader_bin_dir, hash);
        g_free(shader_bin_dir);

        ShaderState state;
        GLenum program_format = 0;
        void *program = NULL;
        size_t program_size = 0;
        size_t budget = SHADER_PRELOAD_MAX_PROGRAM_BYTES - program_bytes;
        XGridShaderCacheResult read_result = shader_read_cache_file(
            shader_path, budget, &state, &program_format, &program,
            &program_size);
        if (read_result == XGRID_SHADER_CACHE_TOO_LARGE) {
            g_free(program);
            g_free(shader_path);
            shader_preload_mark_cancelled(r, hash);
            continue;
        }
        if (read_result != XGRID_SHADER_CACHE_OK ||
            fast_hash((uint8_t *)&state, sizeof(state)) != hash) {
            qemu_unlink(shader_path);
            g_free(shader_path);
            g_free(program);
            shader_preload_mark_cancelled(r, hash);
            continue;
        }
        g_free(shader_path);

        program_bytes += program_size;

        if (g_nv2a_context_shader != NULL) {
            GLuint gl_program = 0;
            ShaderUniformLocs locs = { 0 };
            bool gl_loaded = shader_load_program_binary(program_format, program,
                                                        program_size,
                                                        &gl_program, &locs);
            g_free(program);
            if (!gl_loaded) {
                char *bin_dir = shader_get_bin_directory(hash);
                char *path = shader_get_binary_path(bin_dir, hash);
                g_free(bin_dir);
                qemu_unlink(path);
                g_free(path);
                shader_preload_mark_cancelled(r, hash);
                continue;
            }

            bool discard = false;
            qemu_mutex_lock(&r->shader_cache_lock);
            ShaderPreloadEntry *entry =
                g_hash_table_lookup(r->shader_preload_table, &hash);
            if (!entry || entry->cancelled) {
                discard = true;
            } else {
                entry->state = state;
                entry->program_format = program_format;
                entry->program_size = program_size;
                entry->gl_program = gl_program;
                entry->uniform_locs = locs;
                entry->ready = true;
            }
            qemu_cond_broadcast(&r->shader_cache_cond);
            qemu_mutex_unlock(&r->shader_cache_lock);
            if (discard) {
                glDeleteProgram(gl_program);
            }
        } else {
            bool discard = false;
            qemu_mutex_lock(&r->shader_cache_lock);
            ShaderPreloadEntry *entry =
                g_hash_table_lookup(r->shader_preload_table, &hash);
            if (!entry || entry->cancelled) {
                discard = true;
            } else {
                entry->state = state;
                entry->program_format = program_format;
                entry->program_size = program_size;
                entry->program = program;
                entry->ready = true;
                program = NULL;
            }
            qemu_cond_broadcast(&r->shader_cache_cond);
            qemu_mutex_unlock(&r->shader_cache_lock);
            g_free(program);
            (void)discard;
        }
    }
}

static bool shader_preload_take(PGRAPHGLState *r, uint64_t hash,
                                const ShaderState *state,
                                GLuint *out_program,
                                ShaderUniformLocs *out_locs)
{
    if (r->shader_preload_table == NULL) {
        return false;
    }

    GLuint gl_program = 0;
    ShaderUniformLocs locs = { 0 };
    void *program = NULL;
    GLenum program_format = 0;
    size_t program_size = 0;
    bool have_raw_program = false;

    qemu_mutex_lock(&r->shader_cache_lock);
    for (;;) {
        ShaderPreloadEntry *entry =
            g_hash_table_lookup(r->shader_preload_table, &hash);
        if (!entry || entry->cancelled) {
            qemu_mutex_unlock(&r->shader_cache_lock);
            return false;
        }
        if (entry->ready) {
            if (memcmp(&entry->state, state, sizeof(ShaderState)) != 0) {
                qemu_mutex_unlock(&r->shader_cache_lock);
                return false;
            }
            if (entry->gl_program != 0) {
                gl_program = entry->gl_program;
                entry->gl_program = 0;
                locs = entry->uniform_locs;
                uint64_t key = entry->hash;
                g_hash_table_remove(r->shader_preload_table, &key);
            } else if (entry->program != NULL) {
                have_raw_program = true;
                program = entry->program;
                program_format = entry->program_format;
                program_size = entry->program_size;
                entry->program = NULL;
                uint64_t key = entry->hash;
                g_hash_table_remove(r->shader_preload_table, &key);
            }
            break;
        }
        if (r->shader_worker_preload_done || !r->shader_worker_started ||
            qatomic_read(&r->shader_preload_cancel)) {
            entry->cancelled = true;
            qemu_cond_broadcast(&r->shader_cache_cond);
            qemu_mutex_unlock(&r->shader_cache_lock);
            return false;
        }
        entry->requested = true;
        qemu_cond_broadcast(&r->shader_cache_cond);
        qemu_cond_wait(&r->shader_cache_cond, &r->shader_cache_lock);
    }
    qemu_mutex_unlock(&r->shader_cache_lock);

    if (gl_program != 0) {
        *out_program = gl_program;
        *out_locs = locs;
        return true;
    }
    if (have_raw_program) {
        bool loaded = shader_load_program_binary(program_format, program,
                                                 program_size, &gl_program,
                                                 &locs);
        g_free(program);
        if (!loaded) {
            char *bin_dir = shader_get_bin_directory(hash);
            char *path = shader_get_binary_path(bin_dir, hash);
            g_free(bin_dir);
            qemu_unlink(path);
            g_free(path);
            return false;
        }
        *out_program = gl_program;
        *out_locs = locs;
        return true;
    }
    return false;
}

static void shader_write_cache_job(const ShaderCacheWriteJob *job)
{
    char *shader_bin = shader_get_bin_directory(job->hash);
    char *shader_path = shader_get_binary_path(shader_bin, job->hash);

    qemu_mkdir(shader_bin);
    g_free(shader_bin);

    GByteArray *shader_file = xgrid_shader_cache_serialize(
        xemu_version, shader_gl_vendor, shader_gl_version,
        (uint32_t)job->program_format, &job->state, sizeof(job->state),
        job->program, job->program_size);
    if (shader_file == NULL) {
        fprintf(stderr, "nv2a: Failed to encode shader cache file %s\n",
                shader_path);
        g_free(shader_path);
        return;
    }

    GError *error = NULL;
    if (!g_file_set_contents(shader_path, (const char *)shader_file->data,
                             shader_file->len, &error)) {
        fprintf(stderr, "nv2a: Failed to write shader binary file to %s: %s\n",
                shader_path, error != NULL ? error->message : "unknown error");
        g_clear_error(&error);
        qemu_unlink(shader_path);
    }
    g_byte_array_unref(shader_file);
    g_free(shader_path);
}

static void *shader_worker_thread(void *arg)
{
    PGRAPHState *pg = arg;
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (r->shader_preload_table != NULL) {
        if (g_nv2a_context_shader != NULL) {
            glo_set_current(g_nv2a_context_shader);
        }
        shader_preload_from_disk(r);
        if (g_nv2a_context_shader != NULL) {
            glo_set_current(NULL);
        }
    }

    qemu_mutex_lock(&r->shader_cache_lock);
    r->shader_worker_preload_done = true;
    qemu_cond_broadcast(&r->shader_cache_cond);

    for (;;) {
        while (g_queue_is_empty(&r->shader_write_jobs) &&
               !r->shader_worker_stopping) {
            r->shader_worker_busy = false;
            qemu_cond_broadcast(&r->shader_cache_cond);
            qemu_cond_wait(&r->shader_cache_cond, &r->shader_cache_lock);
        }

        ShaderCacheWriteJob *job = g_queue_pop_head(&r->shader_write_jobs);
        if (job == NULL) {
            if (r->shader_worker_stopping) {
                break;
            }
            continue;
        }

        r->shader_write_job_bytes -= job->program_size;
        r->shader_worker_busy = true;
        qemu_mutex_unlock(&r->shader_cache_lock);

        shader_write_cache_job(job);
        g_free(job->program);
        g_free(job);

        qemu_mutex_lock(&r->shader_cache_lock);
        r->shader_worker_busy = false;
        qemu_cond_broadcast(&r->shader_cache_cond);
    }

    r->shader_worker_busy = false;
    qemu_mutex_unlock(&r->shader_cache_lock);
    return NULL;
}

static void pgraph_gl_uniform_cache_forget(PGRAPHGLState *r,
                                            ShaderBinding *binding)
{
    for (int i = 0; i < PGRAPH_GL_UNIFORM_CACHE_SLOTS; i++) {
        PGRAPHGLUniformCacheSlot *slot = &r->uniform_cache[i];
        if (slot->binding == binding) {
            slot->binding = NULL;
            slot->hash = 0;
            slot->stamp = 0;
            slot->valid = false;
        }
    }
}

void pgraph_gl_uniform_cache_reset(PGRAPHGLState *r)
{
    memset(r->uniform_cache, 0, sizeof(r->uniform_cache));
    r->uniform_cache_clock = 0;
}

static PGRAPHGLUniformCacheSlot *pgraph_gl_uniform_cache_acquire(
    PGRAPHGLState *r, ShaderBinding *binding)
{
    PGRAPHGLUniformCacheSlot *replace = &r->uniform_cache[0];

    for (int i = 0; i < PGRAPH_GL_UNIFORM_CACHE_SLOTS; i++) {
        PGRAPHGLUniformCacheSlot *slot = &r->uniform_cache[i];
        if (slot->binding == binding) {
            slot->stamp = ++r->uniform_cache_clock;
            return slot;
        }
        if (slot->binding == NULL) {
            replace = slot;
        } else if (replace->binding != NULL &&
                   slot->stamp < replace->stamp) {
            replace = slot;
        }
    }

    replace->binding = binding;
    replace->hash = binding->node.hash;
    replace->stamp = ++r->uniform_cache_clock;
    replace->valid = false;
    return replace;
}

static void shader_cache_entry_init(Lru *lru, LruNode *node, const void *state)
{
    PGRAPHGLState *r = container_of(lru, PGRAPHGLState, shader_cache);
    ShaderBinding *binding = container_of(node, ShaderBinding, node);
    memcpy(&binding->state, state, sizeof(ShaderState));
    binding->initialized = false;
    binding->sampler_uniforms_set = false;
    binding->gl_program = 0;
    binding->gl_primitive_mode = 0;
    pgraph_gl_uniform_cache_forget(r, binding);
}

static void shader_cache_entry_post_evict(Lru *lru, LruNode *node)
{
    PGRAPHGLState *r = container_of(lru, PGRAPHGLState, shader_cache);
    ShaderBinding *binding = container_of(node, ShaderBinding, node);

    qatomic_inc(&g_nv2a_stats.shader_cache_evictions);
    pgraph_gl_uniform_cache_forget(r, binding);

    if (binding->gl_program != 0) {
        glDeleteProgram(binding->gl_program);
    }
    binding->gl_program = 0;
    binding->initialized = false;
    binding->sampler_uniforms_set = false;
    memset(&binding->state, 0, sizeof(ShaderState));
}

static bool shader_cache_entry_compare(Lru *lru, LruNode *node, const void *key)
{
    ShaderBinding *binding = container_of(node, ShaderBinding, node);
    return memcmp(&binding->state, key, sizeof(ShaderState));
}

#ifndef XGRID_SHADER_CACHE_MAX_ENTRIES
#define XGRID_SHADER_CACHE_MAX_ENTRIES (50 * 1024)
#endif
#define SHADER_CACHE_INITIAL_SIZE 256
#define SHADER_MODULE_CACHE_INITIAL_SIZE 256

static bool shader_cache_grow(Lru *lru)
{
    PGRAPHGLState *r = container_of(lru, PGRAPHGLState, shader_cache);
    size_t total = lru->num_used + lru->num_free;
    if (total >= XGRID_SHADER_CACHE_MAX_ENTRIES) {
        return false;
    }

    size_t add = MIN(total ? total : SHADER_CACHE_INITIAL_SIZE,
                     XGRID_SHADER_CACHE_MAX_ENTRIES - total);
    ShaderBinding *entries = g_malloc0_n(add, sizeof(ShaderBinding));
    assert(entries != NULL);
    g_ptr_array_add(r->shader_cache_chunks, entries);
    for (size_t i = 0; i < add; i++) {
        lru_add_free(lru, &entries[i].node);
    }
    return true;
}

static bool shader_module_cache_grow(Lru *lru)
{
    PGRAPHGLState *r =
        container_of(lru, PGRAPHGLState, shader_module_cache);
    size_t total = lru->num_used + lru->num_free;
    if (total >= XGRID_SHADER_CACHE_MAX_ENTRIES) {
        return false;
    }

    size_t add = MIN(total ? total : SHADER_MODULE_CACHE_INITIAL_SIZE,
                     XGRID_SHADER_CACHE_MAX_ENTRIES - total);
    ShaderModuleCacheEntry *entries =
        g_malloc0_n(add, sizeof(ShaderModuleCacheEntry));
    assert(entries != NULL);
    g_ptr_array_add(r->shader_module_cache_chunks, entries);
    for (size_t i = 0; i < add; i++) {
        lru_add_free(lru, &entries[i].node);
    }
    return true;
}

static void shader_preload_enqueue_hashes(PGRAPHGLState *r)
{
    char *shader_lru_path = shader_get_lru_cache_path();
    FILE *lru_shaders_list = qemu_fopen(shader_lru_path, "rb");
    g_free(shader_lru_path);
    if (!lru_shaders_list) {
        return;
    }

    uint64_t hash;
    while (r->shader_preload_hashes->len < SHADER_PRELOAD_MAX_ENTRIES &&
           fread(&hash, sizeof(uint64_t), 1, lru_shaders_list) == 1) {
        if (g_hash_table_contains(r->shader_preload_table, &hash)) {
            continue;
        }

        ShaderPreloadEntry *entry = g_new0(ShaderPreloadEntry, 1);
        entry->hash = hash;
        g_hash_table_insert(r->shader_preload_table, &entry->hash, entry);
        g_array_append_val(r->shader_preload_hashes, hash);
    }
    fclose(lru_shaders_list);
}

void pgraph_gl_init_shaders(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    qemu_mutex_init(&r->shader_cache_lock);
    qemu_cond_init(&r->shader_cache_cond);
    g_queue_init(&r->shader_write_jobs);
    qemu_event_init(&r->shader_cache_writeback_complete, false);

    if (!shader_gl_vendor) {
        const char *vendor = (const char *)glGetString(GL_VENDOR);
        shader_gl_vendor = g_strdup(vendor != NULL ? vendor : "");
    }
    if (!shader_gl_version) {
        const char *version = (const char *)glGetString(GL_VERSION);
        shader_gl_version = g_strdup(version != NULL ? version : "");
    }

    shader_create_cache_folder();

    lru_init(&r->shader_cache);
    r->shader_cache_chunks = g_ptr_array_new_with_free_func(g_free);
    r->shader_cache.init_node = shader_cache_entry_init;
    r->shader_cache.compare_nodes = shader_cache_entry_compare;
    r->shader_cache.post_node_evict = shader_cache_entry_post_evict;
    r->shader_cache.grow = shader_cache_grow;
    assert(shader_cache_grow(&r->shader_cache));

    if (g_config.perf.cache_shaders) {
        r->shader_preload_table = g_hash_table_new_full(
            g_int64_hash, g_int64_equal, NULL, shader_preload_entry_free);
        r->shader_preload_hashes =
            g_array_new(FALSE, FALSE, sizeof(uint64_t));
        shader_preload_enqueue_hashes(r);
        r->shader_worker_preload_done = false;
        r->shader_worker_busy = false;
        r->shader_worker_stopping = false;
        qatomic_set(&r->shader_preload_cancel, false);
        qemu_thread_create(&r->shader_disk_thread, "nv2a.gl.shader",
                           shader_worker_thread, pg, QEMU_THREAD_JOINABLE);
        r->shader_worker_started = true;
    }

    lru_init(&r->shader_module_cache);
    r->shader_module_cache_chunks =
        g_ptr_array_new_with_free_func(g_free);
    r->shader_module_cache.init_node = shader_module_cache_entry_init;
    r->shader_module_cache.compare_nodes = shader_module_cache_entry_compare;
    r->shader_module_cache.post_node_evict = shader_module_cache_entry_post_evict;
    r->shader_module_cache.grow = shader_module_cache_grow;
    assert(shader_module_cache_grow(&r->shader_module_cache));
}

void pgraph_gl_finalize_shaders(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    // Clear out shader cache
    pgraph_gl_shader_write_cache_reload_list(pg); // FIXME: also flushes, rename for clarity

    if (r->shader_worker_started) {
        qemu_mutex_lock(&r->shader_cache_lock);
        qatomic_set(&r->shader_preload_cancel, true);
        r->shader_worker_stopping = true;
        qemu_cond_broadcast(&r->shader_cache_cond);
        qemu_mutex_unlock(&r->shader_cache_lock);
        qemu_thread_join(&r->shader_disk_thread);
        r->shader_worker_started = false;
    }

    if (r->shader_preload_table != NULL) {
        g_hash_table_destroy(r->shader_preload_table);
        r->shader_preload_table = NULL;
    }
    if (r->shader_preload_hashes != NULL) {
        g_array_free(r->shader_preload_hashes, true);
        r->shader_preload_hashes = NULL;
    }

    lru_flush(&r->shader_cache);
    g_ptr_array_free(r->shader_cache_chunks, true);
    r->shader_cache_chunks = NULL;

    lru_flush(&r->shader_module_cache);
    g_ptr_array_free(r->shader_module_cache_chunks, true);
    r->shader_module_cache_chunks = NULL;

    qemu_cond_destroy(&r->shader_cache_cond);
    qemu_mutex_destroy(&r->shader_cache_lock);
}

void pgraph_gl_shader_cache_to_disk(PGRAPHState *pg, ShaderBinding *binding)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    if (!g_config.perf.cache_shaders || !r->shader_worker_started) {
        return;
    }

    GLint program_size = 0;
    glGetProgramiv(binding->gl_program, GL_PROGRAM_BINARY_LENGTH, &program_size);

    /* program_size might be zero on some systems, if no binary formats are supported */
    if (program_size <= 0) {
        return;
    }

    void *program = g_malloc(program_size);
    GLenum program_format = 0;
    GLsizei program_size_copied = 0;
    glGetProgramBinary(binding->gl_program, program_size, &program_size_copied,
                       &program_format, program);
    ASSERT_NO_GL_ERROR();

    if (program_size_copied <= 0) {
        g_free(program);
        return;
    }

    ShaderCacheWriteJob *job = g_new0(ShaderCacheWriteJob, 1);
    job->hash = binding->node.hash;
    job->state = binding->state;
    job->program_format = program_format;
    job->program = program;
    job->program_size = (size_t)program_size_copied;

    bool queued = false;
    qemu_mutex_lock(&r->shader_cache_lock);
    if (g_queue_get_length(&r->shader_write_jobs) <
            SHADER_CACHE_WRITER_MAX_JOBS &&
        r->shader_write_job_bytes + job->program_size <=
            SHADER_CACHE_WRITER_MAX_BYTES) {
        g_queue_push_tail(&r->shader_write_jobs, job);
        r->shader_write_job_bytes += job->program_size;
        qemu_cond_signal(&r->shader_cache_cond);
        queued = true;
    }
    qemu_mutex_unlock(&r->shader_cache_lock);

    if (!queued) {
        g_free(job->program);
        g_free(job);
    }
}

#define VSH_UNIFORM_DIRTY(uniform) (1u << (uniform))
#define PSH_UNIFORM_DIRTY(uniform) (1u << (uniform))

static bool apply_uniform_updates(const UniformInfo *info, int *locs,
                                  void *values, void *cache,
                                  bool compare_cache, size_t count)
{
    bool changed = false;

    for (int i = 0; i < count; i++) {
        if (locs[i] == -1) {
            continue;
        }

        void *value = (char*)values + info[i].val_offs;
        size_t bytes = info[i].size * info[i].count;

        if (compare_cache && cache != NULL &&
            memcmp(value, (char*)cache + info[i].val_offs, bytes) == 0) {
            continue;
        }

        changed = true;
        switch (info[i].type) {
        case UniformElementType_uint:
            glUniform1uiv(locs[i], info[i].count, value);
            break;
        case UniformElementType_int:
            glUniform1iv(locs[i], info[i].count, value);
            break;
        case UniformElementType_ivec2:
            glUniform2iv(locs[i], info[i].count, value);
            break;
        case UniformElementType_ivec4:
            glUniform4iv(locs[i], info[i].count, value);
            break;
        case UniformElementType_float:
            glUniform1fv(locs[i], info[i].count, value);
            break;
        case UniformElementType_vec2:
            glUniform2fv(locs[i], info[i].count, value);
            break;
        case UniformElementType_vec3:
            glUniform3fv(locs[i], info[i].count, value);
            break;
        case UniformElementType_vec4:
            glUniform4fv(locs[i], info[i].count, value);
            break;
        case UniformElementType_mat2:
            glUniformMatrix2fv(locs[i], info[i].count, GL_FALSE, value);
            break;
        default:
            g_assert_not_reached();
        }

        if (cache != NULL) {
            memcpy((char*)cache + info[i].val_offs, value, bytes);
        }
    }

#ifdef XEMU_DEBUG_BUILD
    /*
     * Development builds keep the immediate check after a changed batch.
     * Release builds drain the GL error queue at frame boundaries in
     * pgraph_gl_flip_stall() and renderer finalization instead; glGetError()
     * is too expensive to poll for every hot uniform update.
     */
    if (changed) {
        ASSERT_NO_GL_ERROR();
    }
#endif
    return changed || !compare_cache;
}

static void update_shader_uniforms(PGRAPHState *pg, ShaderBinding *binding,
                                   bool binding_changed)
{
    PGRAPHGLState *r = pg->gl_renderer_state;
    PGRAPHGLUniformCacheSlot *cache =
        pgraph_gl_uniform_cache_acquire(r, binding);

    if (cache->hash != binding->node.hash) {
        cache->hash = binding->node.hash;
        cache->valid = false;
    }
    bool cache_valid = cache->valid;

    uint32_t used_vsh =
        pgraph_glsl_vsh_uniform_used_mask(binding->uniform_locs.vsh);
    uint32_t used_psh =
        pgraph_glsl_psh_uniform_used_mask(binding->uniform_locs.psh);

    float texture_scales[NV2A_MAX_TEXTURES] = { 0 };
    for (int i = 0; i < NV2A_MAX_TEXTURES; i++) {
        if (r->texture_binding[i] != NULL) {
            texture_scales[i] = r->texture_binding[i]->scale;
        }
    }

    uint32_t dirty_vsh;
    uint32_t dirty_psh;
    if (!cache_valid) {
        dirty_vsh = used_vsh;
        dirty_psh = used_psh;
    } else {
        dirty_vsh = pgraph_glsl_vsh_uniform_dirty_mask(
            pg, &binding->state.vsh, &cache->vsh, used_vsh);
        if (binding_changed) {
            /*
             * PSH dirty masks rely on per-register dirty flags that bindings
             * bound in between may have cleared. Recompute every used PSH
             * uniform when the program changes; apply_uniform_updates() still
             * compares the values and skips unchanged uploads.
             */
            dirty_psh = used_psh;
        } else {
            bool surface_changed =
                memcmp(&pg->surface_shape, &cache->surface_shape,
                       sizeof(pg->surface_shape)) != 0 ||
                memcmp(&pg->surface_binding_dim, cache->binding_dim,
                       sizeof(pg->surface_binding_dim)) != 0 ||
                pg->surface_scale_factor != cache->surface_scale ||
                pg->primitive_mode != cache->primitive_mode;
            dirty_psh = pgraph_glsl_psh_uniform_dirty_mask(
                pg, surface_changed, &cache->psh, used_psh, texture_scales);
        }
    }

    bool dirty = false;
    if (dirty_vsh != 0) {
        VshUniformLocs locs;
        for (int i = 0; i < VshUniform__COUNT; i++) {
            locs[i] = (dirty_vsh & VSH_UNIFORM_DIRTY(i)) ?
                          binding->uniform_locs.vsh[i] : -1;
        }

        VshUniformValues vsh_values;
        if (cache_valid) {
            memcpy(&vsh_values, &cache->vsh, sizeof(vsh_values));
        } else {
            memset(&vsh_values, 0, sizeof(vsh_values));
        }
        pgraph_glsl_set_vsh_uniform_values(pg, &binding->state.vsh, locs,
                                           &vsh_values);
        dirty |= apply_uniform_updates(
            VshUniformInfo, locs, &vsh_values, &cache->vsh, cache_valid,
            VshUniform__COUNT);
    }

    if (dirty_psh != 0) {
        PshUniformLocs locs;
        for (int i = 0; i < PshUniform__COUNT; i++) {
            locs[i] = (dirty_psh & PSH_UNIFORM_DIRTY(i)) ?
                          binding->uniform_locs.psh[i] : -1;
        }

        PshUniformValues psh_values;
        if (cache_valid) {
            memcpy(&psh_values, &cache->psh, sizeof(psh_values));
        } else {
            memset(&psh_values, 0, sizeof(psh_values));
        }
        pgraph_glsl_set_psh_uniform_values(pg, locs, &psh_values);
        if (dirty_psh & PSH_UNIFORM_DIRTY(PshUniform_texScale)) {
            memcpy(psh_values.texScale, texture_scales,
                   sizeof(texture_scales));
        }
        dirty |= apply_uniform_updates(
            PshUniformInfo, locs, &psh_values, &cache->psh, cache_valid,
            PshUniform__COUNT);
    }

    cache->valid = true;
    cache->hash = binding->node.hash;
    cache->surface_shape = pg->surface_shape;
    memcpy(cache->binding_dim, &pg->surface_binding_dim,
           sizeof(cache->binding_dim));
    cache->surface_scale = pg->surface_scale_factor;
    cache->primitive_mode = pg->primitive_mode;

    nv2a_profile_inc_counter(dirty ? NV2A_PROF_SHADER_UBO_DIRTY
                                   : NV2A_PROF_SHADER_UBO_NOTDIRTY);
}

void pgraph_gl_bind_shaders(PGRAPHState *pg)
{
    PGRAPHGLState *r = pg->gl_renderer_state;

    bool binding_changed = false;
    if (r->shader_binding &&
        !pgraph_glsl_check_shader_state_dirty(pg, &r->shader_binding->state)) {
        nv2a_profile_inc_counter(NV2A_PROF_SHADER_BIND_NOTDIRTY);
        goto update_uniforms;
    }

    ShaderBinding *old_binding = r->shader_binding;
    ShaderState state = pgraph_glsl_get_shader_state(pg);

    NV2A_GL_DGROUP_BEGIN("%s (%s)", __func__,
                         state.vsh.is_fixed_function ? "FF" : "PROG");

    uint64_t shader_state_hash =
        fast_hash((uint8_t *)&state, sizeof(ShaderState));

    LruNode *node = lru_lookup(&r->shader_cache, shader_state_hash, &state);
    ShaderBinding *binding = container_of(node, ShaderBinding, node);

    bool binding_was_initialized = binding->initialized;
    if (binding_was_initialized) {
        qatomic_inc(&g_nv2a_stats.shader_cache_hits);
    } else {
        GLuint preloaded_program = 0;
        ShaderUniformLocs preloaded_locs = { 0 };
        if (shader_preload_take(r, shader_state_hash, &state,
                                &preloaded_program, &preloaded_locs)) {
            binding->gl_program = preloaded_program;
            binding->uniform_locs = preloaded_locs;
            binding->gl_primitive_mode = get_gl_primitive_mode(
                state.geom.polygon_front_mode, state.geom.primitive_mode);
            binding->initialized = true;
            qatomic_inc(&g_nv2a_stats.shader_cache_hits);
        } else {
            qatomic_inc(&g_nv2a_stats.shader_cache_misses);
            nv2a_profile_inc_counter(NV2A_PROF_SHADER_GEN);
            generate_shaders(r, binding);
            if (g_config.perf.cache_shaders) {
                pgraph_gl_shader_cache_to_disk(pg, binding);
            }
        }
    }
    assert(binding->initialized);
    r->shader_binding = binding;
    pg->program_data_dirty = false;

    binding_changed = (r->shader_binding != old_binding);
    if (binding_changed) {
        nv2a_profile_inc_counter(NV2A_PROF_SHADER_BIND);
    }
    if (!binding_was_initialized) {
        pgraph_gl_uniform_cache_forget(r, binding);
    }
    if (binding_changed || !binding_was_initialized) {
        glUseProgram(r->shader_binding->gl_program);
        if (!r->shader_binding->sampler_uniforms_set) {
            set_texture_sampler_uniforms(r->shader_binding);
        }
    }

    NV2A_GL_DGROUP_END();

update_uniforms:
    assert(r->shader_binding);
    assert(r->shader_binding->initialized);
    update_shader_uniforms(pg, r->shader_binding, binding_changed);
    pgraph_clear_dirty_reg_map(pg);
}

GLuint pgraph_gl_compile_shader(const char *vs_src, const char *fs_src)
{
    GLint status;
    char err_buf[512];

    // Compile vertex shader
    GLuint vs = glCreateShader(GL_VERTEX_SHADER);
    glShaderSource(vs, 1, &vs_src, NULL);
    glCompileShader(vs);

    // Compile fragment shader
    GLuint fs = glCreateShader(GL_FRAGMENT_SHADER);
    glShaderSource(fs, 1, &fs_src, NULL);
    glCompileShader(fs);

    // Link vertex and fragment shaders
    GLuint prog = glCreateProgram();
    glAttachShader(prog, vs);
    glAttachShader(prog, fs);
    glLinkProgram(prog);
    shader_wait_program_completion(prog);

    glGetProgramiv(prog, GL_LINK_STATUS, &status);
    if (status != GL_TRUE) {
        glGetShaderiv(vs, GL_COMPILE_STATUS, &status);
        if (status != GL_TRUE) {
            glGetShaderInfoLog(vs, sizeof(err_buf), NULL, err_buf);
            err_buf[sizeof(err_buf)-1] = '\0';
            fprintf(stderr, "Vertex shader compilation failed: %s\n", err_buf);
            exit(1);
        }
        glGetShaderiv(fs, GL_COMPILE_STATUS, &status);
        if (status != GL_TRUE) {
            glGetShaderInfoLog(fs, sizeof(err_buf), NULL, err_buf);
            err_buf[sizeof(err_buf)-1] = '\0';
            fprintf(stderr, "Fragment shader compilation failed: %s\n", err_buf);
            exit(1);
        }
        glGetProgramInfoLog(prog, sizeof(err_buf), NULL, err_buf);
        err_buf[sizeof(err_buf)-1] = '\0';
        fprintf(stderr, "Shader linking failed: %s\n", err_buf);
        exit(1);
    }

    glUseProgram(prog);

    // Flag shaders for deletion (will still be retained for lifetime of prog)
    glDeleteShader(vs);
    glDeleteShader(fs);

    return prog;
}
