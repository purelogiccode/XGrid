/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * SPDX-License-Identifier: LGPL-2.1-or-later
 *
 * On-disk cache for the Vulkan pipeline cache and generated SPIR-V modules.
 * Both are optional accelerators: a missing, stale or unreadable file simply
 * falls back to the normal compiler and driver path.
 *
 * Files carry a small header with the payload length and a SHA-256 digest so
 * that a truncated or corrupted file is discarded before it reaches the
 * driver. The format is private to this cache and may change at any time.
 */

#include "qemu/osdep.h"
#include "qemu/thread.h"

#include <stdio.h>

#include <glib/gstdio.h>

#include "ui/xemu-settings.h"
#include "renderer.h"

#define VK_CACHE_MAGIC "XGSVCACHE"
#define VK_CACHE_MAGIC_SIZE 8
#define VK_CACHE_VERSION 1
#define VK_CACHE_DIGEST_SIZE 32
#define VK_CACHE_HEADER_SIZE \
    (VK_CACHE_MAGIC_SIZE + 4 + 4 + 4 + VK_CACHE_DIGEST_SIZE)
#define VK_CACHE_MAX_FILE_SIZE (256 * 1024 * 1024)

static char *vk_cache_dir;
static bool vk_cache_initialized;

static void vk_cache_init(void)
{
    if (vk_cache_initialized) {
        return;
    }
    vk_cache_initialized = true;

    if (g_config.general.shader_cache_dir &&
        g_config.general.shader_cache_dir[0]) {
        vk_cache_dir = g_build_filename(g_config.general.shader_cache_dir,
                                        "vulkan-cache", NULL);
    } else {
        const char *config_path = xemu_settings_get_path();
        if (config_path != NULL && config_path[0] != '\0') {
            g_autofree char *parent = g_path_get_dirname(config_path);
            vk_cache_dir = g_build_filename(parent, "vulkan-cache", NULL);
        } else {
            vk_cache_dir = g_build_filename(xemu_settings_get_base_path(),
                                            "vulkan-cache", NULL);
        }
    }

    if (g_mkdir_with_parents(vk_cache_dir, 0700) != 0) {
        g_free(vk_cache_dir);
        vk_cache_dir = NULL;
    }
}

static void vk_cache_digest(const void *data, size_t size, guint8 *digest)
{
    g_autoptr(GChecksum) checksum = g_checksum_new(G_CHECKSUM_SHA256);
    gsize digest_size = VK_CACHE_DIGEST_SIZE;

    g_checksum_update(checksum, data, size);
    g_checksum_get_digest(checksum, digest, &digest_size);
}

static guint32 vk_cache_read_u32(const guint8 *data)
{
    guint32 value;

    memcpy(&value, data, sizeof(value));
    return GUINT32_FROM_LE(value);
}

static void vk_cache_write_u32(guint8 *data, guint32 value)
{
    value = GUINT32_TO_LE(value);
    memcpy(data, &value, sizeof(value));
}

GByteArray *pgraph_vk_cache_load(const char *name)
{
    g_autofree char *path = NULL;
    gchar *file_data = NULL;
    gsize file_size = 0;
    const guint8 *data;
    guint8 digest[VK_CACHE_DIGEST_SIZE];
    guint8 *payload;
    guint32 payload_size;
    GStatBuf stat_buf;

    vk_cache_init();
    if (vk_cache_dir == NULL || name == NULL || name[0] == '\0') {
        return NULL;
    }

    path = g_build_filename(vk_cache_dir, name, NULL);
    if (g_stat(path, &stat_buf) != 0 ||
        stat_buf.st_size <= VK_CACHE_HEADER_SIZE ||
        stat_buf.st_size > VK_CACHE_MAX_FILE_SIZE) {
        return NULL;
    }

    if (!g_file_get_contents(path, &file_data, &file_size, NULL) ||
        file_size <= VK_CACHE_HEADER_SIZE ||
        file_size > VK_CACHE_MAX_FILE_SIZE) {
        g_free(file_data);
        return NULL;
    }

    data = (const guint8 *)file_data;
    if (memcmp(data, VK_CACHE_MAGIC, VK_CACHE_MAGIC_SIZE) != 0 ||
        vk_cache_read_u32(data + VK_CACHE_MAGIC_SIZE) != VK_CACHE_VERSION) {
        g_free(file_data);
        return NULL;
    }

    payload_size = vk_cache_read_u32(data + VK_CACHE_MAGIC_SIZE + 4 + 4);
    if (payload_size != file_size - VK_CACHE_HEADER_SIZE) {
        g_free(file_data);
        return NULL;
    }

    payload = (guint8 *)data + VK_CACHE_HEADER_SIZE;
    vk_cache_digest(payload, payload_size, digest);
    if (memcmp(digest, data + VK_CACHE_MAGIC_SIZE + 4 + 4 + 4,
               VK_CACHE_DIGEST_SIZE) != 0) {
        g_free(file_data);
        return NULL;
    }

    memmove(file_data, payload, payload_size);
    return g_byte_array_new_take((guint8 *)file_data, payload_size);
}

bool pgraph_vk_cache_store(const char *name, const void *data, size_t size)
{
    g_autofree char *path = NULL;
    g_autoptr(GError) error = NULL;
    guint8 *file_data;

    vk_cache_init();
    if (vk_cache_dir == NULL || name == NULL || name[0] == '\0' ||
        data == NULL || size == 0 ||
        size > VK_CACHE_MAX_FILE_SIZE - VK_CACHE_HEADER_SIZE) {
        return false;
    }

    file_data = g_malloc(VK_CACHE_HEADER_SIZE + size);
    memcpy(file_data, VK_CACHE_MAGIC, VK_CACHE_MAGIC_SIZE);
    vk_cache_write_u32(file_data + VK_CACHE_MAGIC_SIZE, VK_CACHE_VERSION);
    vk_cache_write_u32(file_data + VK_CACHE_MAGIC_SIZE + 4, 0);
    vk_cache_write_u32(file_data + VK_CACHE_MAGIC_SIZE + 8, (guint32)size);
    vk_cache_digest(data, size, file_data + VK_CACHE_MAGIC_SIZE + 4 + 4 + 4);
    memcpy(file_data + VK_CACHE_HEADER_SIZE, data, size);

    path = g_build_filename(vk_cache_dir, name, NULL);
    if (!g_file_set_contents(path, (const gchar *)file_data,
                             VK_CACHE_HEADER_SIZE + size, &error)) {
        fprintf(stderr, "vulkan cache: could not write %s: %s\n", path,
                error->message);
        g_free(file_data);
        return false;
    }

    g_free(file_data);
    return true;
}

#define VK_CACHE_WRITER_MAX_JOBS (256u)
#define VK_CACHE_WRITER_MAX_BYTES (64u * 1024 * 1024)

typedef struct VkCacheWriteJob {
    char *name;
    guint8 *data;
    size_t size;
} VkCacheWriteJob;

typedef struct VkCacheWriter {
    QemuMutex lock;
    QemuCond cond;
    QemuThread thread;
    GQueue jobs;
    size_t queued_bytes;
    bool started;
    bool stopping;
} VkCacheWriter;

static VkCacheWriter vk_cache_writer;

static void *vk_cache_writer_thread(void *opaque)
{
    VkCacheWriter *writer = opaque;

    for (;;) {
        qemu_mutex_lock(&writer->lock);
        while (g_queue_is_empty(&writer->jobs) && !writer->stopping) {
            qemu_cond_wait(&writer->cond, &writer->lock);
        }
        VkCacheWriteJob *job = g_queue_pop_head(&writer->jobs);
        if (job) {
            writer->queued_bytes -= job->size;
        }
        bool done = job == NULL && writer->stopping;
        qemu_mutex_unlock(&writer->lock);

        if (done) {
            break;
        }
        if (job) {
            pgraph_vk_cache_store(job->name, job->data, job->size);
            g_free(job->name);
            g_free(job->data);
            g_free(job);
        }
    }
    return NULL;
}

void pgraph_vk_cache_writer_start(void)
{
    assert(!vk_cache_writer.started);

    vk_cache_init();

    qemu_mutex_init(&vk_cache_writer.lock);
    qemu_cond_init(&vk_cache_writer.cond);
    g_queue_init(&vk_cache_writer.jobs);
    vk_cache_writer.queued_bytes = 0;
    vk_cache_writer.stopping = false;
    qemu_thread_create(&vk_cache_writer.thread, "nv2a.vk.cache",
                       vk_cache_writer_thread, &vk_cache_writer,
                       QEMU_THREAD_JOINABLE);
    vk_cache_writer.started = true;
}

void pgraph_vk_cache_writer_stop(void)
{
    if (!vk_cache_writer.started) {
        return;
    }

    qemu_mutex_lock(&vk_cache_writer.lock);
    vk_cache_writer.stopping = true;
    qemu_cond_signal(&vk_cache_writer.cond);
    qemu_mutex_unlock(&vk_cache_writer.lock);

    qemu_thread_join(&vk_cache_writer.thread);
    qemu_mutex_destroy(&vk_cache_writer.lock);
    qemu_cond_destroy(&vk_cache_writer.cond);
    g_queue_clear(&vk_cache_writer.jobs);
    vk_cache_writer.queued_bytes = 0;
    vk_cache_writer.started = false;
}

bool pgraph_vk_cache_store_async(const char *name, const void *data,
                                 size_t size)
{
    VkCacheWriteJob *job;
    bool room;

    if (name == NULL || name[0] == '\0' || data == NULL || size == 0 ||
        size > VK_CACHE_MAX_FILE_SIZE - VK_CACHE_HEADER_SIZE) {
        return false;
    }
    if (!vk_cache_writer.started) {
        return pgraph_vk_cache_store(name, data, size);
    }

    /* Copy before taking the writer lock so large SPIR-V payloads cannot
     * stall the writer thread or other producers. */
    job = g_new(VkCacheWriteJob, 1);
    job->name = g_strdup(name);
    job->size = size;
    job->data = g_malloc(size);
    memcpy(job->data, data, size);

    qemu_mutex_lock(&vk_cache_writer.lock);
    room = !vk_cache_writer.stopping &&
           g_queue_get_length(&vk_cache_writer.jobs) <
               VK_CACHE_WRITER_MAX_JOBS &&
           vk_cache_writer.queued_bytes + size <= VK_CACHE_WRITER_MAX_BYTES;
    if (room) {
        g_queue_push_tail(&vk_cache_writer.jobs, job);
        vk_cache_writer.queued_bytes += size;
        qemu_cond_signal(&vk_cache_writer.cond);
    }
    qemu_mutex_unlock(&vk_cache_writer.lock);

    if (!room) {
        g_free(job->name);
        g_free(job->data);
        g_free(job);
    }
    return room;
}
