/*
 * Xbox DVD authentication integration for the XGrid core.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include "exec/memattrs.h"
#include "hw/boards.h"
#include "qemu/log.h"
#include "system/address-spaces.h"
#include "system/block-backend.h"

#include "xgrid-dvd-auth.h"

#define XGRID_DVD_AUTH_MAX_PATCHES 8u
#define XGRID_DVD_AUTH_SCAN_CHUNK (1024u * 1024u)

typedef struct XGridDvdAuthGuestKeys {
    unsigned int count;
    uint64_t addresses[XGRID_DVD_AUTH_MAX_PATCHES];
} XGridDvdAuthGuestKeys;

static XGridDvdAuthGuestKeys g_guest_keys;

static uint16_t read_le16(const uint8_t *p)
{
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}

static uint32_t read_le32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static bool guest_read(uint64_t address, void *buffer, size_t length)
{
    return address_space_read(&address_space_memory, address,
                              MEMTXATTRS_UNSPECIFIED, buffer,
                              length) == MEMTX_OK;
}

static bool guest_write(uint64_t address, const void *buffer, size_t length)
{
    return address_space_write(&address_space_memory, address,
                               MEMTXATTRS_UNSPECIFIED, buffer,
                               length) == MEMTX_OK;
}

bool xgrid_dvd_auth_guest_prepare(void)
{
    uint8_t public_key[XGRID_DVD_AUTH_KEY_SIZE];
    MachineState *machine = current_machine;
    uint64_t ram_size;
    uint8_t *chunk;
    uint64_t base = 0;
    bool found = false;

    xgrid_dvd_auth_public_key(public_key);

    if (g_guest_keys.count > 0) {
        bool valid = true;
        for (unsigned int i = 0; i < g_guest_keys.count; i++) {
            uint8_t current[XGRID_DVD_AUTH_KEY_SIZE];
            if (!guest_read(g_guest_keys.addresses[i], current,
                            sizeof(current)) ||
                memcmp(current, public_key, sizeof(current)) != 0) {
                valid = false;
                break;
            }
        }
        if (valid) {
            return true;
        }
        g_guest_keys.count = 0;
    }

    if (machine == NULL || machine->ram_size == 0) {
        return false;
    }
    ram_size = machine->ram_size;
    chunk = g_malloc(XGRID_DVD_AUTH_SCAN_CHUNK);

    while (base < ram_size) {
        size_t length =
            (size_t)MIN((uint64_t)XGRID_DVD_AUTH_SCAN_CHUNK, ram_size - base);
        if (guest_read(base, chunk, length) &&
            length >= XGRID_DVD_AUTH_KEY_SIZE) {
            for (size_t i = 0; i + XGRID_DVD_AUTH_KEY_SIZE <= length; i++) {
                if (chunk[i] != 'R' || chunk[i + 1] != 'S' ||
                    chunk[i + 2] != 'A' || chunk[i + 3] != '1' ||
                    !xgrid_dvd_auth_is_known_key(chunk + i)) {
                    continue;
                }
                if (!guest_write(base + i, public_key, sizeof(public_key))) {
                    continue;
                }
                if (g_guest_keys.count < XGRID_DVD_AUTH_MAX_PATCHES) {
                    g_guest_keys.addresses[g_guest_keys.count++] = base + i;
                }
                found = true;
                i += XGRID_DVD_AUTH_KEY_SIZE - 1;
            }
        }
        if (base + length >= ram_size) {
            break;
        }
        base += length - (XGRID_DVD_AUTH_KEY_SIZE - 1);
    }

    g_free(chunk);
    if (!found) {
        g_guest_keys.count = 0;
        qemu_log_mask(LOG_GUEST_ERROR,
                      "xgrid-dvd-auth: kernel public key was not found\n");
    }
    return found;
}

static int disc_pread(BlockBackend *blk, uint64_t offset, int64_t length,
                      void *buffer)
{
    /*
     * BdrvRequestFlags is a bitmask whose enumerators start at 0x1; QEMU's
     * block API uses 0 for "no request flags".
     */
    // NOLINTNEXTLINE(clang-analyzer-optin.core.EnumCastOutOfRange)
    BdrvRequestFlags flags = (BdrvRequestFlags)0;
    return blk_pread(blk, (int64_t)offset, length, buffer, flags);
}

static bool read_disc_sector(struct BlockBackend *blk, uint64_t lba,
                             uint8_t *sector)
{
    return disc_pread(blk, lba * 2048, 2048, sector) == 0;
}

static bool find_root_file(const uint8_t *table, size_t table_size, int offset,
                           int depth, uint32_t *start, uint32_t *size)
{
    uint16_t left;
    uint16_t right;
    uint8_t attributes;
    uint8_t name_length;

    if (depth > 64 || offset < 0 || (size_t)offset + 14 > table_size) {
        return false;
    }

    left = read_le16(table + offset);
    if (left == 0xffffu) {
        int next = offset + (2048 - (offset % 2048));
        if ((size_t)next >= table_size) {
            return false;
        }
        return find_root_file(table, table_size, next, depth + 1, start, size);
    }

    right = read_le16(table + offset + 2);
    attributes = table[offset + 12];
    name_length = table[offset + 13];
    if ((size_t)offset + 14 + name_length > table_size) {
        return false;
    }

    if (left != 0 && find_root_file(table, table_size, (int)left * 4, depth + 1,
                                    start, size)) {
        return true;
    }
    if ((attributes & 0x10) == 0 && name_length == 11 &&
        g_ascii_strncasecmp((const char *)table + offset + 14, "default.xbe",
                            11) == 0) {
        *start = read_le32(table + offset + 4);
        *size = read_le32(table + offset + 8);
        return true;
    }
    if (right != 0 && find_root_file(table, table_size, (int)right * 4,
                                     depth + 1, start, size)) {
        return true;
    }
    return false;
}

bool xgrid_dvd_auth_disc_timestamp(struct BlockBackend *blk,
                                   uint32_t *timestamp)
{
    uint8_t sector[2048];
    int64_t length;
    uint32_t root_sector;
    uint32_t root_size;
    uint64_t table_size;
    uint8_t *table;
    uint32_t xbe_start = 0;
    uint32_t xbe_size = 0;
    uint32_t base_address;
    uint32_t cert_address;
    uint32_t cert_offset;
    uint8_t cert_header[8];

    if (blk == NULL || timestamp == NULL) {
        return false;
    }
    length = blk_getlength(blk);
    if (length < (int64_t)(33 * 2048)) {
        return false;
    }
    if (!read_disc_sector(blk, 32, sector)) {
        return false;
    }
    if (memcmp(sector, "MICROSOFT*XBOX*MEDIA", 20) != 0 ||
        memcmp(sector + 2028, "MICROSOFT*XBOX*MEDIA", 20) != 0) {
        return false;
    }

    root_sector = read_le32(sector + 20);
    root_size = read_le32(sector + 24);
    if (root_size == 0 || root_size > 1024 * 1024) {
        return false;
    }
    table_size = ((uint64_t)root_size + 2047) & ~(uint64_t)2047;
    if ((uint64_t)root_sector * 2048 + table_size > (uint64_t)length) {
        return false;
    }
    table = g_malloc(table_size);
    if (disc_pread(blk, (uint64_t)root_sector * 2048, (int64_t)table_size,
                   table) != 0) {
        g_free(table);
        return false;
    }
    bool found =
        find_root_file(table, (size_t)table_size, 0, 0, &xbe_start, &xbe_size);
    g_free(table);
    if (!found || xbe_size < 0x11c ||
        (uint64_t)xbe_start * 2048 + 2048 > (uint64_t)length) {
        return false;
    }
    if (!read_disc_sector(blk, xbe_start, sector)) {
        return false;
    }
    if (memcmp(sector, "XBEH", 4) != 0) {
        return false;
    }

    base_address = read_le32(sector + 0x104);
    cert_address = read_le32(sector + 0x118);
    if (cert_address < base_address) {
        return false;
    }
    cert_offset = cert_address - base_address;
    if ((uint64_t)cert_offset + sizeof(cert_header) > xbe_size ||
        (uint64_t)xbe_start * 2048 + cert_offset + sizeof(cert_header) >
            (uint64_t)length) {
        return false;
    }
    if (disc_pread(blk, (uint64_t)xbe_start * 2048 + cert_offset,
                   sizeof(cert_header), cert_header) != 0) {
        return false;
    }
    *timestamp = read_le32(cert_header + 4);
    return true;
}
