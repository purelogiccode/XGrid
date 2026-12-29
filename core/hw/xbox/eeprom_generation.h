/*
 * QEMU Xbox EEPROM Generation (MCPX Version 1.0)
 *
 * Copyright (c) 2020 Mike Davis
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

#ifndef HW_EEPROM_GENERATION_H
#define HW_EEPROM_GENERATION_H

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "crypto/random.h"
#include "include/qemu/bswap.h"

#pragma pack(push, 1)
typedef struct XboxEEPROM {
    uint8_t hash[20];
    uint8_t confounder[8];
    uint8_t hdd_key[16];
    uint32_t region;
    uint32_t checksum;
    uint8_t serial[12];
    uint8_t mac[6];
    uint16_t padding;
    uint8_t online_key[16];
    uint32_t video_standard;
    uint32_t padding2;
    uint32_t user_checksum;
    uint8_t user_section[156];
} XboxEEPROM;
#pragma pack(pop)

typedef enum {
    // debug kernels
    XBOX_EEPROM_VERSION_D,
    // retail v1.0 kernels
    XBOX_EEPROM_VERSION_R1,
    // retail v1.1-1.4 kernels
    XBOX_EEPROM_VERSION_R2,
    // retail v1.6 kernels
    XBOX_EEPROM_VERSION_R3
} XboxEEPROMVersion;

/* Xbox EEPROM region field (offset 0x2C, RC4 protected). */
#define XBOX_EEPROM_REGION_NORTH_AMERICA 0x00000001u
#define XBOX_EEPROM_REGION_JAPAN 0x00000002u
#define XBOX_EEPROM_REGION_EUROPE 0x00000004u
#define XBOX_EEPROM_REGION_MANUFACTURING 0x80000000u

/* Xbox EEPROM language ID (offset 0x90, user section). */
#define XBOX_EEPROM_LANGUAGE_ENGLISH 1u
#define XBOX_EEPROM_LANGUAGE_JAPANESE 2u
#define XBOX_EEPROM_LANGUAGE_GERMAN 3u
#define XBOX_EEPROM_LANGUAGE_FRENCH 4u
#define XBOX_EEPROM_LANGUAGE_SPANISH 5u
#define XBOX_EEPROM_LANGUAGE_ITALIAN 6u
#define XBOX_EEPROM_LANGUAGE_KOREAN 7u
#define XBOX_EEPROM_LANGUAGE_CHINESE 8u
#define XBOX_EEPROM_LANGUAGE_PORTUGUESE 9u

/* Xbox EEPROM video standard field (offset 0x58). */
#define XBOX_EEPROM_VIDEO_STANDARD_NTSC_M 0x00400100u
#define XBOX_EEPROM_VIDEO_STANDARD_NTSC_J 0x00400200u
#define XBOX_EEPROM_VIDEO_STANDARD_PAL_I 0x00800300u
#define XBOX_EEPROM_VIDEO_STANDARD_PAL_M 0x00400400u

/* Xbox EEPROM user video flags (offset 0x94, user section). */
#define XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN 0x00010000u
#define XBOX_EEPROM_VIDEO_FLAG_720P 0x00020000u
#define XBOX_EEPROM_VIDEO_FLAG_1080I 0x00040000u
#define XBOX_EEPROM_VIDEO_FLAG_480P 0x00080000u
#define XBOX_EEPROM_VIDEO_FLAG_LETTERBOX 0x00100000u
#define XBOX_EEPROM_VIDEO_FLAG_PAL60 0x00400000u
#define XBOX_EEPROM_VIDEO_ASPECT_MASK \
    (XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN | XBOX_EEPROM_VIDEO_FLAG_LETTERBOX)
#define XBOX_EEPROM_VIDEO_FLAGS_MASK \
    (XBOX_EEPROM_VIDEO_ASPECT_MASK | XBOX_EEPROM_VIDEO_FLAG_480P | \
     XBOX_EEPROM_VIDEO_FLAG_720P | XBOX_EEPROM_VIDEO_FLAG_1080I | \
     XBOX_EEPROM_VIDEO_FLAG_PAL60)

/* Xbox EEPROM user audio flags (offset 0x98, user section). */
#define XBOX_EEPROM_AUDIO_MODE_STEREO 0u
#define XBOX_EEPROM_AUDIO_MODE_MONO 1u
#define XBOX_EEPROM_AUDIO_MODE_SURROUND 2u
#define XBOX_EEPROM_AUDIO_MODE_MASK 0x00000003u
#define XBOX_EEPROM_AUDIO_FLAG_AC3 0x00010000u
#define XBOX_EEPROM_AUDIO_FLAG_DTS 0x00020000u
#define XBOX_EEPROM_AUDIO_FLAGS_MASK \
    (XBOX_EEPROM_AUDIO_MODE_MASK | XBOX_EEPROM_AUDIO_FLAG_AC3 | \
     XBOX_EEPROM_AUDIO_FLAG_DTS)

/* Xbox EEPROM DVD playback region (offset 0xBC, user section). */
#define XBOX_EEPROM_DVD_REGION_FREE 0u
#define XBOX_EEPROM_DVD_REGION_1 1u
#define XBOX_EEPROM_DVD_REGION_2 2u
#define XBOX_EEPROM_DVD_REGION_3 3u
#define XBOX_EEPROM_DVD_REGION_4 4u
#define XBOX_EEPROM_DVD_REGION_5 5u
#define XBOX_EEPROM_DVD_REGION_6 6u
#define XBOX_EEPROM_DVD_REGION_7 7u
#define XBOX_EEPROM_DVD_REGION_INTERNATIONAL 8u

typedef struct XboxEEPROMProfile {
    /*
     * Zero means keep the current value (when applying) or use the default
     * (when generating). The shell resolves its "auto" choices to concrete
     * values before launch.
     */
    uint32_t region;
    uint32_t language;
    uint32_t video_standard;

    /*
     * Bitfields replace only the bits selected by the matching mask; bits
     * outside the mask keep the existing value (when applying) or the default
     * (when generating). This lets a profile override one video or audio flag
     * while preserving the others.
     */
    uint32_t video_flags;
    uint32_t video_flags_mask;
    uint32_t audio_flags;
    uint32_t audio_flags_mask;

    uint32_t dvd_region;
    bool dvd_region_set;
} XboxEEPROMProfile;

bool xbox_eeprom_generate(const char *file, XboxEEPROMVersion ver);

/* Generates a new EEPROM with the profile's console settings. */
bool xbox_eeprom_generate_profile(const char *file, XboxEEPROMVersion ver,
                                  const XboxEEPROMProfile *profile);

/*
 * Applies the profile to an existing EEPROM without changing its serial, MAC,
 * HDD key or online key. The security block is decrypted and re-encrypted with
 * the version already used by the file.
 */
bool xbox_eeprom_apply_profile(const char *file,
                               const XboxEEPROMProfile *profile);

#endif
