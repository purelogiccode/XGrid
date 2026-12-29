/*
 * QEMU Xbox EEPROM Generation (MCPX Version 1.0)
 *
 * Copyright (c) 2020 Mike Davis
 * Copyright (c) 2024 Ryan Wendland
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

#include "eeprom_generation.h"
#include "util/sha1.h"
#include "util/rc4.h"

static uint32_t xbox_eeprom_crc(uint8_t *data, size_t len)
{
    uint32_t high = 0;
    uint32_t low = 0;
    for (int i = 0; i < len / 4; i++) {
        uint32_t val = le32_to_cpu(((uint32_t *)data)[i]);
        uint64_t sum = ((uint64_t)high << 32) | low;

        high = (sum + val) >> 32;
        low += val;
    }
    return ~(high + low);
}

static void xbox_sha1_reset(SHA1Context *ctx, XboxEEPROMVersion ver, bool first)
{
    ctx->msg_blk_index = 0;
    ctx->computed = false;
    ctx->length = 512;

    // https://web.archive.org/web/20040618164907/http://www.xbox-linux.org/down/The%20Middle%20Message-1a.pdf
    switch (ver) {
    case XBOX_EEPROM_VERSION_D:
        if (first) {
            sha1_fill(ctx, 0x85F9E51A, 0xE04613D2, 0x6D86A50C, 0x77C32E3C,
                      0x4BD717A4);
        } else {
            sha1_fill(ctx, 0x5D7A9C6B, 0xE1922BEB, 0xB82CCDBC, 0x3137AB34,
                      0x486B52B3);
        }
        break;
    case XBOX_EEPROM_VERSION_R2:
        if (first) {
            sha1_fill(ctx, 0x39B06E79, 0xC9BD25E8, 0xDBC6B498, 0x40B4389D,
                      0x86BBD7ED);
        } else {
            sha1_fill(ctx, 0x9B49BED3, 0x84B430FC, 0x6B8749CD, 0xEBFE5FE5,
                      0xD96E7393);
        }
        break;
    case XBOX_EEPROM_VERSION_R3:
        if (first) {
            sha1_fill(ctx, 0x8058763A, 0xF97D4E0E, 0x865A9762, 0x8A3D920D,
                      0x08995B2C);
        } else {
            sha1_fill(ctx, 0x01075307, 0xA2f1E037, 0x1186EEEA, 0x88DA9992,
                      0x168A5609);
        }
        break;
    default: // default to 1.0 version
        if (first) {
            sha1_fill(ctx, 0x72127625, 0x336472B9, 0xBE609BEA, 0xF55E226B,
                      0x99958DAC);
        } else {
            sha1_fill(ctx, 0x76441D41, 0x4DE82659, 0x2E8EF85E, 0xB256FACA,
                      0xC4FE2DE8);
        }
    }
}

static void xbox_sha1_compute(SHA1Context *ctx, XboxEEPROMVersion ver,
                              uint8_t *data, size_t len, uint8_t *hash)
{
    xbox_sha1_reset(ctx, ver, true);
    sha1_input(ctx, data, len);
    sha1_result(ctx, ctx->msg_blk);
    xbox_sha1_reset(ctx, ver, false);
    sha1_input(ctx, ctx->msg_blk, 20);
    sha1_result(ctx, hash);
}

static bool xbox_eeprom_region_valid(uint32_t region)
{
    return region == XBOX_EEPROM_REGION_NORTH_AMERICA ||
           region == XBOX_EEPROM_REGION_JAPAN ||
           region == XBOX_EEPROM_REGION_EUROPE ||
           region == XBOX_EEPROM_REGION_MANUFACTURING;
}

static bool xbox_eeprom_video_standard_valid(uint32_t standard)
{
    return standard == XBOX_EEPROM_VIDEO_STANDARD_NTSC_M ||
           standard == XBOX_EEPROM_VIDEO_STANDARD_NTSC_J ||
           standard == XBOX_EEPROM_VIDEO_STANDARD_PAL_I ||
           standard == XBOX_EEPROM_VIDEO_STANDARD_PAL_M;
}

static bool xbox_eeprom_language_valid(uint32_t language)
{
    return language >= XBOX_EEPROM_LANGUAGE_ENGLISH &&
           language <= XBOX_EEPROM_LANGUAGE_PORTUGUESE;
}

static uint32_t xbox_eeprom_default_video_standard(uint32_t region)
{
    switch (region) {
    case XBOX_EEPROM_REGION_JAPAN:
        return XBOX_EEPROM_VIDEO_STANDARD_NTSC_J;
    case XBOX_EEPROM_REGION_EUROPE:
        return XBOX_EEPROM_VIDEO_STANDARD_PAL_I;
    default:
        return XBOX_EEPROM_VIDEO_STANDARD_NTSC_M;
    }
}

static bool xbox_eeprom_dvd_region_valid(uint32_t region)
{
    return region <= XBOX_EEPROM_DVD_REGION_INTERNATIONAL;
}

#define EEPROM_USER_LANGUAGE_OFFSET 0x2C
#define EEPROM_USER_VIDEO_FLAGS_OFFSET 0x30
#define EEPROM_USER_AUDIO_FLAGS_OFFSET 0x34
#define EEPROM_USER_DVD_REGION_OFFSET 0x58

static uint32_t xbox_eeprom_user_value(const XboxEEPROM *e, size_t offset)
{
    return (uint32_t)ldl_le_p(e->user_section + offset);
}

static void xbox_eeprom_set_user_value(XboxEEPROM *e, size_t offset,
                                       uint32_t value)
{
    stl_le_p(e->user_section + offset, value);
}

static uint32_t xbox_eeprom_audio_mask(uint32_t value, uint32_t mask)
{
    mask &= XBOX_EEPROM_AUDIO_FLAGS_MASK;
    /* Mode 3 is not a defined audio output mode; ignore it. */
    if ((value & XBOX_EEPROM_AUDIO_MODE_MASK) ==
        XBOX_EEPROM_AUDIO_MODE_MASK) {
        mask &= ~XBOX_EEPROM_AUDIO_MODE_MASK;
    }
    return mask;
}

static bool xbox_eeprom_merge_masked(uint32_t *field, uint32_t value,
                                     uint32_t mask)
{
    uint32_t merged = (*field & ~mask) | (value & mask);

    if (merged == *field) {
        return false;
    }
    *field = merged;
    return true;
}

static void xbox_eeprom_encrypt_security(XboxEEPROM *e, XboxEEPROMVersion ver)
{
    RC4Context rctx;
    SHA1Context sctx;
    uint8_t seed[20];

    xbox_sha1_compute(&sctx, ver, e->confounder, 0x1C, e->hash);
    xbox_sha1_compute(&sctx, ver, e->hash, sizeof(e->hash), seed);
    rc4_init(&rctx, seed, sizeof(seed));
    rc4_crypt(&rctx, e->confounder, 0x1C);
}

/*
 * A real EEPROM may have been written by any kernel key version. Decrypt the
 * security block with each one and accept the version whose HMAC matches, so a
 * supplied EEPROM keeps working instead of being re-encrypted with the wrong
 * key.
 */
static bool xbox_eeprom_decrypt_security(XboxEEPROM *e,
                                         XboxEEPROMVersion *detected)
{
    static const XboxEEPROMVersion versions[] = {
        XBOX_EEPROM_VERSION_R1,
        XBOX_EEPROM_VERSION_R2,
        XBOX_EEPROM_VERSION_R3,
        XBOX_EEPROM_VERSION_D,
    };

    for (size_t i = 0; i < ARRAY_SIZE(versions); i++) {
        XboxEEPROM candidate = *e;
        SHA1Context sctx;
        RC4Context rctx;
        uint8_t seed[20];
        uint8_t hash[20];

        xbox_sha1_compute(&sctx, versions[i], e->hash, sizeof(e->hash), seed);
        rc4_init(&rctx, seed, sizeof(seed));
        rc4_crypt(&rctx, candidate.confounder, 0x1C);
        xbox_sha1_compute(&sctx, versions[i], candidate.confounder, 0x1C, hash);

        if (memcmp(hash, e->hash, sizeof(hash)) == 0) {
            *e = candidate;
            *detected = versions[i];
            return true;
        }
    }

    return false;
}

static bool xbox_eeprom_read(const char *file, XboxEEPROM *e)
{
    FILE *fd = qemu_fopen(file, "rb");
    if (fd == NULL) {
        return false;
    }

    size_t read = fread(e, 1, sizeof(*e), fd);
    int extra = fgetc(fd);
    fclose(fd);

    return read == sizeof(*e) && extra == EOF;
}

static bool xbox_eeprom_write(const char *file, const XboxEEPROM *e)
{
    FILE *fd = qemu_fopen(file, "wb");
    if (fd == NULL) {
        return false;
    }

    bool success = fwrite(e, sizeof(*e), 1, fd) == 1;
    if (fclose(fd) != 0) {
        success = false;
    }
    return success;
}

bool xbox_eeprom_generate_profile(const char *file, XboxEEPROMVersion ver,
                                  const XboxEEPROMProfile *profile)
{
    XboxEEPROM e;
    uint32_t region = profile != NULL && profile->region != 0 ?
                          profile->region :
                          XBOX_EEPROM_REGION_NORTH_AMERICA;
    uint32_t language = profile != NULL && profile->language != 0 ?
                            profile->language :
                            XBOX_EEPROM_LANGUAGE_ENGLISH;
    uint32_t video_standard = profile != NULL && profile->video_standard != 0 ?
                                  profile->video_standard :
                                  xbox_eeprom_default_video_standard(region);
    uint32_t video_flags = 0;
    uint32_t audio_flags = XBOX_EEPROM_AUDIO_MODE_STEREO;
    uint32_t dvd_region = XBOX_EEPROM_DVD_REGION_FREE;

    if (!xbox_eeprom_region_valid(region)) {
        region = XBOX_EEPROM_REGION_NORTH_AMERICA;
    }
    if (!xbox_eeprom_language_valid(language)) {
        language = XBOX_EEPROM_LANGUAGE_ENGLISH;
    }
    if (!xbox_eeprom_video_standard_valid(video_standard)) {
        video_standard = xbox_eeprom_default_video_standard(region);
    }
    if (profile != NULL) {
        uint32_t mask = profile->video_flags_mask &
                        XBOX_EEPROM_VIDEO_FLAGS_MASK;
        xbox_eeprom_merge_masked(&video_flags, profile->video_flags, mask);
        mask = xbox_eeprom_audio_mask(profile->audio_flags,
                                      profile->audio_flags_mask);
        xbox_eeprom_merge_masked(&audio_flags, profile->audio_flags, mask);
        if (profile->dvd_region_set &&
            xbox_eeprom_dvd_region_valid(profile->dvd_region)) {
            dvd_region = profile->dvd_region;
        }
    }

    memset(&e, 0, sizeof(e));

    // set the profile's region and video standard
    e.region = cpu_to_le32(region);
    e.video_standard = cpu_to_le32(video_standard);

    // randomize hardware information
    qcrypto_random_bytes(e.confounder, sizeof(e.confounder), &error_fatal);
    qcrypto_random_bytes(e.hdd_key, sizeof(e.hdd_key), &error_fatal);
    qcrypto_random_bytes(e.online_key, sizeof(e.online_key), &error_fatal);
    memcpy(e.mac, "\x00\x50\xF2", 3);
    qcrypto_random_bytes(e.mac + 3, sizeof(e.mac) - 3, &error_fatal);
    qcrypto_random_bytes(e.serial, sizeof(e.serial), &error_fatal);
    for (int i = 0; i < sizeof(e.serial); i++) {
        e.serial[i] = '0' + (e.serial[i] % 10);
    }

    // FIXME: temporarily set default London (GMT+0) time zone
    memcpy(e.user_section,
           "\x00\x00\x00\x00\x47\x4D\x54\x00\x42\x53\x54\x00"
           "\x00\x00\x00\x00\x00\x00\x00\x00\x0A\x05\x00\x02\x03\x05\x00\x01"
           "\x00\x00"
           "\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\xC4\xFF\xFF\xFF",
           44);
    xbox_eeprom_set_user_value(&e, EEPROM_USER_LANGUAGE_OFFSET, language);
    xbox_eeprom_set_user_value(&e, EEPROM_USER_VIDEO_FLAGS_OFFSET,
                               video_flags);
    xbox_eeprom_set_user_value(&e, EEPROM_USER_AUDIO_FLAGS_OFFSET,
                               audio_flags);
    xbox_eeprom_set_user_value(&e, EEPROM_USER_DVD_REGION_OFFSET, dvd_region);

    // update checksums
    e.checksum = cpu_to_le32(xbox_eeprom_crc(e.serial, 0x2C));
    e.user_checksum = cpu_to_le32(xbox_eeprom_crc(e.user_section, 0x5C));

    // encrypt security section
    xbox_eeprom_encrypt_security(&e, ver);

    // save to file
    return xbox_eeprom_write(file, &e);
}

bool xbox_eeprom_generate(const char *file, XboxEEPROMVersion ver)
{
    return xbox_eeprom_generate_profile(file, ver, NULL);
}

bool xbox_eeprom_apply_profile(const char *file,
                               const XboxEEPROMProfile *profile)
{
    XboxEEPROM e;
    XboxEEPROMVersion ver;
    bool region_changed = false;
    bool video_changed = false;
    bool user_changed = false;

    if (profile == NULL) {
        return true;
    }

    if (!xbox_eeprom_read(file, &e)) {
        return false;
    }

    if (!xbox_eeprom_decrypt_security(&e, &ver)) {
        return false;
    }

    if (profile->region != 0 && xbox_eeprom_region_valid(profile->region) &&
        le32_to_cpu(e.region) != profile->region) {
        e.region = cpu_to_le32(profile->region);
        region_changed = true;
    }

    if (profile->video_standard != 0 &&
        xbox_eeprom_video_standard_valid(profile->video_standard) &&
        le32_to_cpu(e.video_standard) != profile->video_standard) {
        e.video_standard = cpu_to_le32(profile->video_standard);
        video_changed = true;
    }

    if (profile->language != 0 &&
        xbox_eeprom_language_valid(profile->language)) {
        uint32_t language = xbox_eeprom_user_value(
            &e, EEPROM_USER_LANGUAGE_OFFSET);
        if (xbox_eeprom_merge_masked(&language, profile->language,
                                     UINT32_MAX)) {
            xbox_eeprom_set_user_value(&e, EEPROM_USER_LANGUAGE_OFFSET,
                                       language);
            user_changed = true;
        }
    }

    if (profile->video_flags_mask != 0) {
        uint32_t flags = xbox_eeprom_user_value(
            &e, EEPROM_USER_VIDEO_FLAGS_OFFSET);
        uint32_t mask = profile->video_flags_mask &
                        XBOX_EEPROM_VIDEO_FLAGS_MASK;
        if (xbox_eeprom_merge_masked(&flags, profile->video_flags, mask)) {
            xbox_eeprom_set_user_value(&e, EEPROM_USER_VIDEO_FLAGS_OFFSET,
                                       flags);
            user_changed = true;
        }
    }

    if (profile->audio_flags_mask != 0) {
        uint32_t flags = xbox_eeprom_user_value(
            &e, EEPROM_USER_AUDIO_FLAGS_OFFSET);
        uint32_t mask = xbox_eeprom_audio_mask(profile->audio_flags,
                                               profile->audio_flags_mask);
        if (mask != 0 &&
            xbox_eeprom_merge_masked(&flags, profile->audio_flags, mask)) {
            xbox_eeprom_set_user_value(&e, EEPROM_USER_AUDIO_FLAGS_OFFSET,
                                       flags);
            user_changed = true;
        }
    }

    if (profile->dvd_region_set &&
        xbox_eeprom_dvd_region_valid(profile->dvd_region)) {
        uint32_t region = xbox_eeprom_user_value(
            &e, EEPROM_USER_DVD_REGION_OFFSET);
        if (xbox_eeprom_merge_masked(&region, profile->dvd_region,
                                     UINT32_MAX)) {
            xbox_eeprom_set_user_value(&e, EEPROM_USER_DVD_REGION_OFFSET,
                                       region);
            user_changed = true;
        }
    }

    if (!region_changed && !video_changed && !user_changed) {
        return true;
    }

    if (video_changed) {
        e.checksum = cpu_to_le32(xbox_eeprom_crc(e.serial, 0x2C));
    }
    if (user_changed) {
        e.user_checksum = cpu_to_le32(xbox_eeprom_crc(e.user_section, 0x5C));
    }

    /*
     * The struct holds the decrypted security block. Re-encrypt even when only
     * the video standard or language changed; otherwise those fields would be
     * written next to a plaintext key block.
     */
    xbox_eeprom_encrypt_security(&e, ver);

    return xbox_eeprom_write(file, &e);
}
