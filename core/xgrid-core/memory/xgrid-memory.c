/*
 * XGrid guest memory access.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "block/aio.h"
#include "exec/memattrs.h"
#include "hw/boards.h"
#include "qemu/main-loop.h"
#include "qemu/thread.h"
#include "system/address-spaces.h"
#include "system/memory.h"

#include "xgrid-memory.h"

#define XGRID_MEMORY_TIMEOUT_MS 5000
#define XGRID_MEMORY_HASH_CHUNK 4096
#define XGRID_MEMORY_FNV_OFFSET 2166136261u
#define XGRID_MEMORY_FNV_PRIME 16777619u

typedef enum XGridMemoryOp {
    XGRID_MEMORY_OP_READ,
    XGRID_MEMORY_OP_WRITE,
    XGRID_MEMORY_OP_HASH,
} XGridMemoryOp;

typedef struct XGridMemoryRequest {
    XGridMemoryOp op;
    uint32_t address;
    uint32_t size;
    uint8_t *data;
    uint32_t hash;
    int status;
    QemuSemaphore done;
} XGridMemoryRequest;

static void xgrid_memory_execute(void *opaque)
{
    XGridMemoryRequest *req = opaque;

    switch (req->op) {
    case XGRID_MEMORY_OP_READ:
        req->status =
            address_space_read(&address_space_memory, req->address,
                               MEMTXATTRS_UNSPECIFIED, req->data,
                               req->size) == MEMTX_OK
                ? XGRID_MEMORY_OK
                : XGRID_MEMORY_FAULT;
        break;
    case XGRID_MEMORY_OP_WRITE:
        req->status =
            address_space_write(&address_space_memory, req->address,
                                MEMTXATTRS_UNSPECIFIED, req->data,
                                req->size) == MEMTX_OK
                ? XGRID_MEMORY_OK
                : XGRID_MEMORY_FAULT;
        break;
    case XGRID_MEMORY_OP_HASH: {
        uint8_t chunk[XGRID_MEMORY_HASH_CHUNK];
        uint32_t offset = 0;
        uint32_t hash = XGRID_MEMORY_FNV_OFFSET;

        req->status = XGRID_MEMORY_OK;
        while (offset < req->size) {
            uint32_t amount = MIN((uint32_t)sizeof(chunk), req->size - offset);
            hwaddr address = (hwaddr)req->address + offset;

            if (address_space_read(&address_space_memory, address,
                                   MEMTXATTRS_UNSPECIFIED, chunk,
                                   amount) != MEMTX_OK) {
                req->status = XGRID_MEMORY_FAULT;
                break;
            }
            for (uint32_t i = 0; i < amount; i++) {
                hash ^= chunk[i];
                hash *= XGRID_MEMORY_FNV_PRIME;
            }
            offset += amount;
        }
        if (req->status == XGRID_MEMORY_OK) {
            req->hash = hash;
        }
        break;
    }
    default:
        req->status = XGRID_MEMORY_BAD_ARGUMENT;
        break;
    }

    qemu_sem_post(&req->done);
}

static int xgrid_memory_validate(uint32_t address, uint32_t size,
                                 uint32_t max_size)
{
    MachineState *machine = current_machine;

    if (machine == NULL || qemu_get_aio_context() == NULL) {
        return XGRID_MEMORY_NOT_READY;
    }
    if (size > max_size) {
        return XGRID_MEMORY_BAD_RANGE;
    }
    if ((uint64_t)address + size > (uint64_t)machine->ram_size) {
        return XGRID_MEMORY_BAD_RANGE;
    }
    return XGRID_MEMORY_OK;
}

/*
 * Waits for the main loop to run the request. On timeout the request and its
 * semaphore are deliberately leaked: the bottom half may still be queued and
 * must not touch freed memory. A timeout means the core loop is wedged, which
 * is already a fatal condition for the session.
 */
static int xgrid_memory_submit(XGridMemoryRequest *req)
{
    AioContext *context = qemu_get_aio_context();

    if (context == NULL) {
        return XGRID_MEMORY_NOT_READY;
    }

    qemu_sem_init(&req->done, 0);
    aio_bh_schedule_oneshot(context, xgrid_memory_execute, req);
    if (qemu_sem_timedwait(&req->done, XGRID_MEMORY_TIMEOUT_MS) != 0) {
        return XGRID_MEMORY_TIMEOUT;
    }

    qemu_sem_destroy(&req->done);
    return XGRID_MEMORY_OK;
}

uint32_t xgrid_memory_size(void)
{
    MachineState *machine = current_machine;

    if (machine == NULL || machine->ram_size > UINT32_MAX) {
        return 0;
    }
    return (uint32_t)machine->ram_size;
}

int xgrid_memory_read(uint32_t address, void *buffer, uint32_t size)
{
    XGridMemoryRequest *req;
    int status;

    if (size == 0) {
        return XGRID_MEMORY_OK;
    }
    if (buffer == NULL) {
        return XGRID_MEMORY_BAD_ARGUMENT;
    }

    status = xgrid_memory_validate(address, size, XGRID_MEMORY_MAX_TRANSFER);
    if (status != XGRID_MEMORY_OK) {
        return status;
    }

    req = g_malloc0(sizeof(*req));
    req->op = XGRID_MEMORY_OP_READ;
    req->address = address;
    req->size = size;
    req->data = g_malloc(size);

    status = xgrid_memory_submit(req);
    if (status == XGRID_MEMORY_TIMEOUT) {
        return status;
    }
    if (status == XGRID_MEMORY_OK) {
        if (req->status == XGRID_MEMORY_OK) {
            memcpy(buffer, req->data, size);
        }
        status = req->status;
    }

    g_free(req->data);
    g_free(req);
    return status;
}

int xgrid_memory_write(uint32_t address, const void *buffer, uint32_t size)
{
    XGridMemoryRequest *req;
    int status;

    if (size == 0) {
        return XGRID_MEMORY_OK;
    }
    if (buffer == NULL) {
        return XGRID_MEMORY_BAD_ARGUMENT;
    }

    status = xgrid_memory_validate(address, size, XGRID_MEMORY_MAX_TRANSFER);
    if (status != XGRID_MEMORY_OK) {
        return status;
    }

    req = g_malloc0(sizeof(*req));
    req->op = XGRID_MEMORY_OP_WRITE;
    req->address = address;
    req->size = size;
    req->data = g_malloc(size);
    memcpy(req->data, buffer, size);

    status = xgrid_memory_submit(req);
    if (status == XGRID_MEMORY_TIMEOUT) {
        return status;
    }
    if (status == XGRID_MEMORY_OK) {
        status = req->status;
    }

    g_free(req->data);
    g_free(req);
    return status;
}

int xgrid_memory_hash(uint32_t address, uint32_t size, uint32_t *hash)
{
    XGridMemoryRequest *req;
    int status;

    if (hash == NULL) {
        return XGRID_MEMORY_BAD_ARGUMENT;
    }
    if (size == 0) {
        *hash = XGRID_MEMORY_FNV_OFFSET;
        return XGRID_MEMORY_OK;
    }

    status = xgrid_memory_validate(address, size, UINT32_MAX);
    if (status != XGRID_MEMORY_OK) {
        return status;
    }

    req = g_malloc0(sizeof(*req));
    req->op = XGRID_MEMORY_OP_HASH;
    req->address = address;
    req->size = size;

    status = xgrid_memory_submit(req);
    if (status == XGRID_MEMORY_TIMEOUT) {
        return status;
    }
    if (status == XGRID_MEMORY_OK) {
        if (req->status == XGRID_MEMORY_OK) {
            *hash = req->hash;
        }
        status = req->status;
    }

    g_free(req);
    return status;
}
