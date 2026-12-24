/*
 * Geforce NV2A PGRAPH Vulkan Renderer
 *
 * Copyright (c) 2024 Matt Borgerson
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

#include "renderer.h"

static bool storage_buffer_wants_mapping(const StorageBuffer *buffer)
{
    return (buffer->alloc_info.flags &
            (VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT |
             VMA_ALLOCATION_CREATE_HOST_ACCESS_SEQUENTIAL_WRITE_BIT)) != 0;
}

static void create_buffer(PGRAPHState *pg, StorageBuffer *buffer)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(buffer->buffer_size > 0);

    VkBufferCreateInfo buffer_create_info = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
        .size = buffer->buffer_size,
        .usage = buffer->usage,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    VK_CHECK(vmaCreateBuffer(r->allocator, &buffer_create_info,
                             &buffer->alloc_info, &buffer->buffer,
                             &buffer->allocation, NULL));

    buffer->mapped = NULL;
    if (storage_buffer_wants_mapping(buffer)) {
        VK_CHECK(vmaMapMemory(r->allocator, buffer->allocation,
                              (void **)&buffer->mapped));
    }
}

static void destroy_buffer(PGRAPHState *pg, StorageBuffer *buffer)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    if (buffer->allocation == NULL) {
        assert(buffer->buffer == VK_NULL_HANDLE);
        buffer->buffer_size = 0;
        buffer->buffer_offset = 0;
        buffer->mapped = NULL;
        return;
    }

    if (buffer->mapped) {
        vmaUnmapMemory(r->allocator, buffer->allocation);
        buffer->mapped = NULL;
    }
    vmaDestroyBuffer(r->allocator, buffer->buffer, buffer->allocation);
    buffer->buffer = VK_NULL_HANDLE;
    buffer->allocation = NULL;
    buffer->buffer_size = 0;
    buffer->buffer_offset = 0;
}

static VkDeviceSize storage_buffer_initial_size(int index)
{
    switch (index) {
    case BUFFER_STAGING_SRC:
    case BUFFER_STAGING_DST:
    case BUFFER_COMPUTE_SRC:
    case BUFFER_COMPUTE_DST:
    case BUFFER_VERTEX_INLINE:
    case BUFFER_VERTEX_INLINE_STAGING:
        return 1024 * 1024;
    case BUFFER_INDEX:
    case BUFFER_INDEX_STAGING:
    case BUFFER_UNIFORM:
    case BUFFER_UNIFORM_STAGING:
        return 256 * 1024;
    case BUFFER_VERTEX_RAM:
    default:
        return 4096;
    }
}

static VkDeviceSize storage_buffer_grow_size(int index, VkDeviceSize current,
                                             VkDeviceSize required)
{
    VkDeviceSize new_size =
        MAX(required, storage_buffer_initial_size(index));

    if (current > 0 && current < new_size) {
        VkDeviceSize grown = current;
        while (grown < new_size) {
            VkDeviceSize next = grown + grown / 2;
            if (next <= grown) {
                grown = new_size;
                break;
            }
            grown = next;
        }
        new_size = MAX(grown, required);
    }

    return ROUND_UP(new_size, 64 * 1024);
}

static int storage_buffer_partner(int index)
{
    switch (index) {
    case BUFFER_INDEX:
        return BUFFER_INDEX_STAGING;
    case BUFFER_INDEX_STAGING:
        return BUFFER_INDEX;
    case BUFFER_VERTEX_INLINE:
        return BUFFER_VERTEX_INLINE_STAGING;
    case BUFFER_VERTEX_INLINE_STAGING:
        return BUFFER_VERTEX_INLINE;
    case BUFFER_UNIFORM:
        return BUFFER_UNIFORM_STAGING;
    case BUFFER_UNIFORM_STAGING:
        return BUFFER_UNIFORM;
    default:
        return -1;
    }
}

static bool storage_buffer_is_staging_pair_source(int index)
{
    return index == BUFFER_INDEX_STAGING ||
           index == BUFFER_VERTEX_INLINE_STAGING ||
           index == BUFFER_UNIFORM_STAGING;
}

static void drain_buffer_replacement(PGRAPHState *pg, int index)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    switch (index) {
    case BUFFER_STAGING_SRC:
    case BUFFER_STAGING_DST:
        /*
         * Host staging buffers are read or written by asynchronous auxiliary
         * submissions. Wait those fences before replacing the allocation.
         */
        pgraph_vk_wait_aux_commands(pg);
        break;
    case BUFFER_COMPUTE_SRC:
    case BUFFER_COMPUTE_DST:
        if (r->in_command_buffer) {
            pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
        } else {
            pgraph_vk_wait_command_buffer(pg);
        }
        pgraph_vk_wait_aux_commands(pg);
        break;
    default:
        /*
         * Main command-buffer buffers are referenced by the recording or
         * submitted command buffer. Finish/wait it before replacing them.
         */
        if (r->in_command_buffer) {
            pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
        } else {
            pgraph_vk_wait_command_buffer(pg);
        }
        break;
    }
}

static void grow_buffer(PGRAPHState *pg, int index, VkDeviceSize required)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *buffer = &r->storage_buffers[index];

    if (required <= buffer->buffer_size) {
        return;
    }

    VkDeviceSize new_size =
        storage_buffer_grow_size(index, buffer->buffer_size, required);

    destroy_buffer(pg, buffer);
    buffer->buffer_size = new_size;
    buffer->buffer_offset = 0;
    create_buffer(pg, buffer);
}

void pgraph_vk_ensure_buffer_capacity(PGRAPHState *pg, int index,
                                      VkDeviceSize required)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(index >= 0 && index < BUFFER_COUNT);
    if (required == 0) {
        return;
    }

    StorageBuffer *buffer = &r->storage_buffers[index];
    if (buffer->buffer_size >= required) {
        return;
    }

    if (buffer->buffer != VK_NULL_HANDLE) {
        drain_buffer_replacement(pg, index);
    }
    grow_buffer(pg, index, required);

    if (storage_buffer_is_staging_pair_source(index)) {
        int partner = storage_buffer_partner(index);
        assert(partner >= 0);
        StorageBuffer *dst = &r->storage_buffers[partner];
        if (dst->buffer_size < buffer->buffer_size) {
            if (dst->buffer != VK_NULL_HANDLE) {
                drain_buffer_replacement(pg, partner);
            }
            grow_buffer(pg, partner, buffer->buffer_size);
        }
    }
}

void pgraph_vk_init_buffers(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    VmaAllocationCreateInfo host_alloc_create_info = {
        .usage = VMA_MEMORY_USAGE_AUTO_PREFER_HOST,
        .flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT |
                 VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT,
    };
    VmaAllocationCreateInfo device_alloc_create_info = {
        .usage = VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE,
        .flags = VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT
    };

    /*
     * All storage buffers start empty and grow to the observed high-water
     * mark on first use. This avoids reserving several GiB of host/device
     * memory before a scene has used any of it.
     */
    r->storage_buffers[BUFFER_STAGING_DST] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT,
    };
    r->storage_buffers[BUFFER_STAGING_SRC] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
    };
    r->storage_buffers[BUFFER_COMPUTE_DST] = (StorageBuffer){
        .alloc_info = device_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT |
                 VK_BUFFER_USAGE_TRANSFER_SRC_BIT |
                 VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_COMPUTE_SRC] = (StorageBuffer){
        .alloc_info = device_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT |
                 VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_INDEX] = (StorageBuffer){
        .alloc_info = device_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT |
                 VK_BUFFER_USAGE_INDEX_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_INDEX_STAGING] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
    };
    r->storage_buffers[BUFFER_VERTEX_RAM] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_VERTEX_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_VERTEX_INLINE] = (StorageBuffer){
        .alloc_info = device_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT |
                 VK_BUFFER_USAGE_VERTEX_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_VERTEX_INLINE_STAGING] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
    };
    r->storage_buffers[BUFFER_UNIFORM] = (StorageBuffer){
        .alloc_info = device_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT |
                 VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT |
                 VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
    };
    r->storage_buffers[BUFFER_UNIFORM_STAGING] = (StorageBuffer){
        .alloc_info = host_alloc_create_info,
        .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT,
    };

    r->bitmap_size = memory_region_size(d->vram) / 4096;
    r->uploaded_bitmap = bitmap_new(r->bitmap_size);
    bitmap_clear(r->uploaded_bitmap, 0, r->bitmap_size);
}

void pgraph_vk_finalize_buffers(NV2AState *d)
{
    PGRAPHState *pg = &d->pgraph;
    PGRAPHVkState *r = pg->vk_renderer_state;

    for (int i = 0; i < BUFFER_COUNT; i++) {
        destroy_buffer(pg, &r->storage_buffers[i]);
    }

    g_free(r->uploaded_bitmap);
    r->uploaded_bitmap = NULL;
}

bool pgraph_vk_buffer_has_space_for(PGRAPHState *pg, int index,
                                    VkDeviceSize size,
                                    VkDeviceAddress alignment)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *b = &r->storage_buffers[index];
    return (ROUND_UP(b->buffer_offset, alignment) + size) <= b->buffer_size;
}

void pgraph_vk_ensure_staging_space(PGRAPHState *pg, int index,
                                    VkDeviceSize size,
                                    VkDeviceAddress alignment)
{
    if (pgraph_vk_buffer_has_space_for(pg, index, size, alignment)) {
        return;
    }

    PGRAPHVkState *r = pg->vk_renderer_state;
    if (r->in_command_buffer || r->command_buffer_fence_pending) {
        pgraph_vk_finish(pg, VK_FINISH_REASON_NEED_BUFFER_SPACE);
    }

    StorageBuffer *b = &r->storage_buffers[index];
    b->buffer_offset = 0;
    pgraph_vk_ensure_buffer_capacity(pg, index, size);
}

VkDeviceSize pgraph_vk_append_to_buffer(PGRAPHState *pg, int index, void **data,
                                        VkDeviceSize *sizes, size_t count,
                                        VkDeviceAddress alignment)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkDeviceSize total_size = 0;
    for (int i = 0; i < count; i++) {
        total_size += sizes[i];
    }
    assert(pgraph_vk_buffer_has_space_for(pg, index, total_size, alignment));

    StorageBuffer *b = &r->storage_buffers[index];
    VkDeviceSize starting_offset = ROUND_UP(b->buffer_offset, alignment);

    assert(b->mapped);

    for (int i = 0; i < count; i++) {
        b->buffer_offset = ROUND_UP(b->buffer_offset, alignment);
        memcpy(b->mapped + b->buffer_offset, data[i], sizes[i]);
        b->buffer_offset += sizes[i];
    }

    return starting_offset;
}
