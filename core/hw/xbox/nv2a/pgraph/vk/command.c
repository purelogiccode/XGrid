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
#include "ui/xemu-vk-present.h"

static void create_command_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    QueueFamilyIndices indices =
        pgraph_vk_find_queue_families(r->physical_device);

    VkCommandPoolCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
        .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT,
        .queueFamilyIndex = indices.queue_family,
    };
    VK_CHECK(
        vkCreateCommandPool(r->device, &create_info, NULL, &r->command_pool));
}

static void destroy_command_pool(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    vkDestroyCommandPool(r->device, r->command_pool, NULL);
}

static void create_command_buffers(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    VkCommandBufferAllocateInfo alloc_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
        .commandPool = r->command_pool,
        .level = VK_COMMAND_BUFFER_LEVEL_PRIMARY,
        .commandBufferCount = ARRAY_SIZE(r->command_buffers),
    };
    VK_CHECK(
        vkAllocateCommandBuffers(r->device, &alloc_info, r->command_buffers));

    r->command_buffer = r->command_buffers[0];
    r->sync_command_buffer = r->command_buffers[1];

    VkFenceCreateInfo fence_info = {
        .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
        .flags = VK_FENCE_CREATE_SIGNALED_BIT,
    };
    for (int i = 0; i < PGRAPH_VK_AUX_SLOT_COUNT; i++) {
        PGRAPHVkAuxSlot *slot = &r->aux_slots[i];
        slot->command_buffer = r->command_buffers[2 + i];
        VK_CHECK(vkCreateFence(r->device, &fence_info, NULL, &slot->fence));
    }
    r->aux_slot_active = -1;
    r->aux_slot_next = 0;
    r->aux_slot_last_submitted = -1;
}

static void destroy_command_buffers(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    for (int i = 0; i < PGRAPH_VK_AUX_SLOT_COUNT; i++) {
        PGRAPHVkAuxSlot *slot = &r->aux_slots[i];
        if (slot->fence != VK_NULL_HANDLE) {
            vkDestroyFence(r->device, slot->fence, NULL);
        }
        slot->fence = VK_NULL_HANDLE;
        slot->command_buffer = VK_NULL_HANDLE;
        slot->in_use = false;
    }

    vkFreeCommandBuffers(r->device, r->command_pool,
                         ARRAY_SIZE(r->command_buffers), r->command_buffers);

    r->command_buffer = VK_NULL_HANDLE;
    r->sync_command_buffer = VK_NULL_HANDLE;
    r->aux_slot_active = -1;
    r->aux_slot_last_submitted = -1;
}

void pgraph_vk_wait_aux_in_flight(PGRAPHVkState *r)
{
    for (int i = 0; i < PGRAPH_VK_AUX_SLOT_COUNT; i++) {
        PGRAPHVkAuxSlot *slot = &r->aux_slots[i];
        if (slot->in_use) {
            VK_CHECK(vkWaitForFences(r->device, 1, &slot->fence, VK_TRUE,
                                     UINT64_MAX));
            slot->in_use = false;
        }
    }
}

void pgraph_vk_wait_aux_commands(PGRAPHState *pg)
{
    pgraph_vk_wait_aux_in_flight(pg->vk_renderer_state);
}

void pgraph_vk_wait_last_aux_command(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    int index = r->aux_slot_last_submitted;

    if (index < 0) {
        return;
    }

    PGRAPHVkAuxSlot *slot = &r->aux_slots[index];
    if (slot->in_use) {
        VK_CHECK(
            vkWaitForFences(r->device, 1, &slot->fence, VK_TRUE, UINT64_MAX));
        slot->in_use = false;
    }
    r->aux_slot_last_submitted = -1;
}

static int acquire_aux_slot(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    for (int i = 0; i < PGRAPH_VK_AUX_SLOT_COUNT; i++) {
        int index = (r->aux_slot_next + i) % PGRAPH_VK_AUX_SLOT_COUNT;
        PGRAPHVkAuxSlot *slot = &r->aux_slots[index];

        if (!slot->in_use) {
            r->aux_slot_next = (index + 1) % PGRAPH_VK_AUX_SLOT_COUNT;
            return index;
        }
        VkResult status = vkGetFenceStatus(r->device, slot->fence);
        if (status == VK_SUCCESS) {
            slot->in_use = false;
            r->aux_slot_next = (index + 1) % PGRAPH_VK_AUX_SLOT_COUNT;
            return index;
        }
        /* A busy fence is normal while the ring is full; keep scanning. */
        if (status != VK_NOT_READY) {
            VK_CHECK(status);
        }
    }

    /*
     * Every slot is still in flight. Retire the oldest one with a targeted
     * fence wait instead of draining the whole queue with vkQueueWaitIdle.
     */
    int index = r->aux_slot_next;
    PGRAPHVkAuxSlot *slot = &r->aux_slots[index];
    VK_CHECK(
        vkWaitForFences(r->device, 1, &slot->fence, VK_TRUE, UINT64_MAX));
    slot->in_use = false;
    r->aux_slot_next = (index + 1) % PGRAPH_VK_AUX_SLOT_COUNT;
    return index;
}

VkCommandBuffer pgraph_vk_begin_single_time_commands(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(!r->in_aux_command_buffer);
    assert(r->aux_slot_active < 0);

    int index = acquire_aux_slot(pg);
    PGRAPHVkAuxSlot *slot = &r->aux_slots[index];
    assert(!slot->in_use);

    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VK_CHECK(vkBeginCommandBuffer(slot->command_buffer, &begin_info));

    r->aux_slot_active = index;
    r->in_aux_command_buffer = true;
    return slot->command_buffer;
}

void pgraph_vk_end_single_time_commands(PGRAPHState *pg, VkCommandBuffer cmd)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->in_aux_command_buffer);
    assert(r->aux_slot_active >= 0);
    int index = r->aux_slot_active;
    PGRAPHVkAuxSlot *slot = &r->aux_slots[index];
    assert(cmd == slot->command_buffer);

    VK_CHECK(vkEndCommandBuffer(cmd));

    VkSubmitInfo submit_info = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .commandBufferCount = 1,
        .pCommandBuffers = &slot->command_buffer,
    };
    VK_CHECK(vkResetFences(r->device, 1, &slot->fence));
    xemu_vk_queue_lock();
    VK_CHECK(vkQueueSubmit(r->queue, 1, &submit_info, slot->fence));
    nv2a_profile_inc_counter(NV2A_PROF_QUEUE_SUBMIT_AUX);
    slot->in_use = true;
    xemu_vk_queue_unlock();

    r->aux_slot_last_submitted = index;
    r->aux_slot_active = -1;
    r->in_aux_command_buffer = false;
}

VkCommandBuffer pgraph_vk_begin_sync_commands(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(!r->in_sync_command_buffer);

    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VK_CHECK(vkBeginCommandBuffer(r->sync_command_buffer, &begin_info));
    r->in_sync_command_buffer = true;
    return r->sync_command_buffer;
}

void pgraph_vk_end_sync_commands(PGRAPHState *pg)
{
    PGRAPHVkState *r = pg->vk_renderer_state;

    assert(r->in_sync_command_buffer);
    VK_CHECK(vkEndCommandBuffer(r->sync_command_buffer));
    r->in_sync_command_buffer = false;
}

VkDeviceSize pgraph_vk_alloc_aux_staging(PGRAPHState *pg, VkDeviceSize size)
{
    PGRAPHVkState *r = pg->vk_renderer_state;
    StorageBuffer *buffer = &r->storage_buffers[BUFFER_STAGING_SRC];

    assert(size > 0);
    if (buffer->buffer_size < size) {
        pgraph_vk_ensure_buffer_capacity(pg, BUFFER_STAGING_SRC, size);
    }

    VkDeviceSize alignment = MAX(
        (VkDeviceSize)16,
        MAX(r->device_props.limits.minStorageBufferOffsetAlignment,
            r->device_props.limits.optimalBufferCopyOffsetAlignment));
    VkDeviceSize offset =
        ((buffer->buffer_offset + alignment - 1) / alignment) * alignment;

    if (offset + size > buffer->buffer_size) {
        /*
         * The staging source is a circular arena. Auxiliary submits are
         * asynchronous, so retiring their fences makes the previously written
         * ranges safe to reuse.
         */
        pgraph_vk_wait_aux_in_flight(r);
        buffer->buffer_offset = 0;
        offset = 0;
    }

    assert(offset + size <= buffer->buffer_size);
    buffer->buffer_offset = offset + size;
    return offset;
}

void pgraph_vk_init_command_buffers(PGRAPHState *pg)
{
    create_command_pool(pg);
    create_command_buffers(pg);
}

void pgraph_vk_finalize_command_buffers(PGRAPHState *pg)
{
    pgraph_vk_wait_command_buffer(pg);
    pgraph_vk_wait_aux_commands(pg);
    destroy_command_buffers(pg);
    destroy_command_pool(pg);
}
