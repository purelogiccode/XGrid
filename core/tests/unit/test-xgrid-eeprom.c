/*
 * XGrid Xbox EEPROM profile tests.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"
#include <glib/gstdio.h>
#include "qemu/bswap.h"
#include "crypto/random.h"

#include "../../hw/xbox/eeprom_generation.h"

#define EEPROM_USER_LANGUAGE 0x2C
#define EEPROM_USER_VIDEO_FLAGS 0x30
#define EEPROM_USER_AUDIO_FLAGS 0x34
#define EEPROM_USER_DVD_REGION 0x58
#define EEPROM_USER_UNKNOWN 0x5C

static uint32_t test_eeprom_crc(const uint8_t *data, size_t len)
{
    uint32_t high = 0;
    uint32_t low = 0;

    for (size_t i = 0; i + 4 <= len; i += 4) {
        uint32_t value = ldl_le_p(data + i);
        uint64_t sum = ((uint64_t)high << 32) | low;

        high = (sum + value) >> 32;
        low += value;
    }
    return ~(high + low);
}

static uint32_t user_value(const XboxEEPROM *e, size_t offset)
{
    return ldl_le_p(e->user_section + offset);
}

static void read_eeprom(const char *path, XboxEEPROM *e)
{
    gchar *contents = NULL;
    gsize length = 0;
    GError *error = NULL;

    g_assert_true(g_file_get_contents(path, &contents, &length, &error));
    g_assert_no_error(error);
    g_assert_cmpuint(length, ==, sizeof(*e));
    memcpy(e, contents, sizeof(*e));
    g_free(contents);
}

static void remove_eeprom(const char *path, const char *directory)
{
    g_remove(path);
    g_rmdir(directory);
}

static void test_generate_profile_fields(void)
{
    g_autofree char *directory = g_dir_make_tmp("xgrid-eeprom-XXXXXX", NULL);
    g_autofree char *path = NULL;
    XboxEEPROMProfile profile = {
        .region = XBOX_EEPROM_REGION_EUROPE,
        .language = XBOX_EEPROM_LANGUAGE_FRENCH,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_PAL_I,
        .video_flags = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                       XBOX_EEPROM_VIDEO_FLAG_480P |
                       XBOX_EEPROM_VIDEO_FLAG_PAL60,
        .video_flags_mask = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                            XBOX_EEPROM_VIDEO_FLAG_480P |
                            XBOX_EEPROM_VIDEO_FLAG_LETTERBOX |
                            XBOX_EEPROM_VIDEO_FLAG_PAL60,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_SURROUND |
                       XBOX_EEPROM_AUDIO_FLAG_AC3,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_FLAGS_MASK,
        .dvd_region = XBOX_EEPROM_DVD_REGION_2,
        .dvd_region_set = true,
    };
    XboxEEPROM e;

    g_assert_nonnull(directory);
    path = g_build_filename(directory, "eeprom.bin", NULL);
    g_assert_cmpuint(sizeof(XboxEEPROM), ==, 0x100);

    g_assert_true(xbox_eeprom_generate_profile(path, XBOX_EEPROM_VERSION_R2,
                                               &profile));
    read_eeprom(path, &e);

    g_assert_cmpuint(le32_to_cpu(e.video_standard), ==,
                     XBOX_EEPROM_VIDEO_STANDARD_PAL_I);
    g_assert_cmpuint(user_value(&e, EEPROM_USER_LANGUAGE), ==,
                     XBOX_EEPROM_LANGUAGE_FRENCH);
    g_assert_cmpuint(user_value(&e, EEPROM_USER_VIDEO_FLAGS), ==,
                     XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                     XBOX_EEPROM_VIDEO_FLAG_480P |
                     XBOX_EEPROM_VIDEO_FLAG_PAL60);
    g_assert_cmpuint(user_value(&e, EEPROM_USER_AUDIO_FLAGS), ==,
                     XBOX_EEPROM_AUDIO_MODE_SURROUND |
                     XBOX_EEPROM_AUDIO_FLAG_AC3);
    g_assert_cmpuint(user_value(&e, EEPROM_USER_DVD_REGION), ==,
                     XBOX_EEPROM_DVD_REGION_2);
    g_assert_cmpuint(le32_to_cpu(e.checksum), ==,
                     test_eeprom_crc(e.serial, 0x2C));
    g_assert_cmpuint(le32_to_cpu(e.user_checksum), ==,
                     test_eeprom_crc(e.user_section, 0x5C));
    /* The unexposed bytes keep their generated zero value. */
    for (size_t i = EEPROM_USER_UNKNOWN;
         i < sizeof(e.user_section); i++) {
        g_assert_cmpuint(e.user_section[i], ==, 0);
    }

    remove_eeprom(path, directory);
}

static void test_apply_masked_flags_preserves_identity(void)
{
    g_autofree char *directory = g_dir_make_tmp("xgrid-eeprom-XXXXXX", NULL);
    g_autofree char *path = NULL;
    XboxEEPROMProfile generated = {
        .region = XBOX_EEPROM_REGION_NORTH_AMERICA,
        .language = XBOX_EEPROM_LANGUAGE_ENGLISH,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_NTSC_M,
        .video_flags = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                       XBOX_EEPROM_VIDEO_FLAG_720P,
        .video_flags_mask = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                            XBOX_EEPROM_VIDEO_FLAG_720P,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_STEREO |
                       XBOX_EEPROM_AUDIO_FLAG_AC3,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_MODE_MASK |
                            XBOX_EEPROM_AUDIO_FLAG_AC3,
        .dvd_region = XBOX_EEPROM_DVD_REGION_1,
        .dvd_region_set = true,
    };
    XboxEEPROMProfile update = {
        .language = XBOX_EEPROM_LANGUAGE_JAPANESE,
        .video_flags = XBOX_EEPROM_VIDEO_FLAG_480P,
        .video_flags_mask = XBOX_EEPROM_VIDEO_FLAG_720P |
                            XBOX_EEPROM_VIDEO_FLAG_LETTERBOX |
                            XBOX_EEPROM_VIDEO_FLAG_480P,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_MONO |
                       XBOX_EEPROM_AUDIO_FLAG_DTS,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_MODE_MASK |
                            XBOX_EEPROM_AUDIO_FLAG_AC3 |
                            XBOX_EEPROM_AUDIO_FLAG_DTS,
        .dvd_region = XBOX_EEPROM_DVD_REGION_4,
        .dvd_region_set = true,
    };
    XboxEEPROM before;
    XboxEEPROM after;
    uint8_t security_before[0x30];

    g_assert_nonnull(directory);
    path = g_build_filename(directory, "eeprom.bin", NULL);
    g_assert_true(xbox_eeprom_generate_profile(path, XBOX_EEPROM_VERSION_R2,
                                               &generated));
    read_eeprom(path, &before);
    memcpy(security_before, &before, sizeof(security_before));

    g_assert_true(xbox_eeprom_apply_profile(path, &update));
    read_eeprom(path, &after);

    /* Identity and security block survive a user-section-only update. */
    g_assert_cmpmem(&before, sizeof(security_before), &after,
                    sizeof(security_before));
    g_assert_cmpmem(before.serial, sizeof(before.serial), after.serial,
                    sizeof(after.serial));
    g_assert_cmpmem(before.mac, sizeof(before.mac), after.mac,
                    sizeof(after.mac));
    g_assert_cmpmem(before.online_key, sizeof(before.online_key),
                    after.online_key, sizeof(after.online_key));
    g_assert_cmpuint(le32_to_cpu(after.video_standard), ==,
                     XBOX_EEPROM_VIDEO_STANDARD_NTSC_M);
    g_assert_cmpuint(le32_to_cpu(after.checksum), ==,
                     le32_to_cpu(before.checksum));

    /* The masked update keeps bits outside its mask. */
    g_assert_cmpuint(user_value(&after, EEPROM_USER_LANGUAGE), ==,
                     XBOX_EEPROM_LANGUAGE_JAPANESE);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_VIDEO_FLAGS), ==,
                     XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN |
                     XBOX_EEPROM_VIDEO_FLAG_480P);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_AUDIO_FLAGS), ==,
                     XBOX_EEPROM_AUDIO_MODE_MONO |
                     XBOX_EEPROM_AUDIO_FLAG_DTS);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_DVD_REGION), ==,
                     XBOX_EEPROM_DVD_REGION_4);
    g_assert_cmpmem(before.user_section, EEPROM_USER_LANGUAGE,
                    after.user_section, EEPROM_USER_LANGUAGE);
    g_assert_cmpmem(before.user_section + EEPROM_USER_UNKNOWN,
                    sizeof(before.user_section) - EEPROM_USER_UNKNOWN,
                    after.user_section + EEPROM_USER_UNKNOWN,
                    sizeof(after.user_section) - EEPROM_USER_UNKNOWN);
    g_assert_cmpuint(le32_to_cpu(after.user_checksum), ==,
                     test_eeprom_crc(after.user_section, 0x5C));

    remove_eeprom(path, directory);
}

static void test_apply_region_updates_factory_checksum(void)
{
    g_autofree char *directory = g_dir_make_tmp("xgrid-eeprom-XXXXXX", NULL);
    g_autofree char *path = NULL;
    XboxEEPROMProfile generated = {
        .region = XBOX_EEPROM_REGION_NORTH_AMERICA,
        .language = XBOX_EEPROM_LANGUAGE_ENGLISH,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_NTSC_M,
    };
    XboxEEPROMProfile region_update = {
        .region = XBOX_EEPROM_REGION_JAPAN,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_NTSC_J,
    };
    XboxEEPROMProfile language_update = {
        .language = XBOX_EEPROM_LANGUAGE_GERMAN,
    };
    XboxEEPROM before;
    XboxEEPROM region_changed;
    XboxEEPROM language_changed;
    uint8_t security_after_region[0x30];

    g_assert_nonnull(directory);
    path = g_build_filename(directory, "eeprom.bin", NULL);
    g_assert_true(xbox_eeprom_generate_profile(path, XBOX_EEPROM_VERSION_R2,
                                               &generated));
    read_eeprom(path, &before);

    g_assert_true(xbox_eeprom_apply_profile(path, &region_update));
    read_eeprom(path, &region_changed);

    g_assert_cmpuint(le32_to_cpu(region_changed.video_standard), ==,
                     XBOX_EEPROM_VIDEO_STANDARD_NTSC_J);
    g_assert_cmpuint(le32_to_cpu(region_changed.checksum), ==,
                     test_eeprom_crc(region_changed.serial, 0x2C));
    g_assert_cmpmem(before.serial, sizeof(before.serial),
                    region_changed.serial, sizeof(region_changed.serial));
    g_assert_cmpmem(before.mac, sizeof(before.mac), region_changed.mac,
                    sizeof(region_changed.mac));
    g_assert_cmpmem(before.online_key, sizeof(before.online_key),
                    region_changed.online_key, sizeof(region_changed.online_key));
    g_assert_true(memcmp(&before, &region_changed, 0x30) != 0);

    /* The changed security block is still decryptable with the same version
     * and keeps the identity, so a later user update leaves it identical. */
    memcpy(security_after_region, &region_changed, 0x30);
    g_assert_true(xbox_eeprom_apply_profile(path, &language_update));
    read_eeprom(path, &language_changed);
    g_assert_cmpuint(user_value(&language_changed, EEPROM_USER_LANGUAGE), ==,
                     XBOX_EEPROM_LANGUAGE_GERMAN);
    g_assert_cmpmem(security_after_region, sizeof(security_after_region),
                    &language_changed, sizeof(security_after_region));
    g_assert_cmpmem(region_changed.serial, sizeof(region_changed.serial),
                    language_changed.serial, sizeof(language_changed.serial));
    g_assert_cmpmem(region_changed.mac, sizeof(region_changed.mac),
                    language_changed.mac, sizeof(language_changed.mac));
    g_assert_cmpmem(region_changed.online_key,
                    sizeof(region_changed.online_key),
                    language_changed.online_key,
                    sizeof(language_changed.online_key));

    remove_eeprom(path, directory);
}

static void test_apply_ignores_invalid_profile_fields(void)
{
    g_autofree char *directory = g_dir_make_tmp("xgrid-eeprom-XXXXXX", NULL);
    g_autofree char *path = NULL;
    XboxEEPROMProfile generated = {
        .region = XBOX_EEPROM_REGION_NORTH_AMERICA,
        .language = XBOX_EEPROM_LANGUAGE_ENGLISH,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_NTSC_M,
        .video_flags = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN,
        .video_flags_mask = XBOX_EEPROM_VIDEO_FLAG_WIDESCREEN,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_STEREO,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_MODE_MASK,
        .dvd_region = XBOX_EEPROM_DVD_REGION_1,
        .dvd_region_set = true,
    };
    XboxEEPROMProfile invalid = {
        .region = 0x10,
        .language = 99,
        .video_standard = 0x12345678,
        .video_flags = XBOX_EEPROM_VIDEO_FLAG_LETTERBOX,
        .video_flags_mask = 0xFFFFFFFFu,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_MASK,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_MODE_MASK,
        .dvd_region = 99,
        .dvd_region_set = true,
    };
    XboxEEPROM before;
    XboxEEPROM after;

    g_assert_nonnull(directory);
    path = g_build_filename(directory, "eeprom.bin", NULL);
    g_assert_true(xbox_eeprom_generate_profile(path, XBOX_EEPROM_VERSION_R1,
                                               &generated));
    read_eeprom(path, &before);

    g_assert_true(xbox_eeprom_apply_profile(path, &invalid));
    read_eeprom(path, &after);
    /* Only the mask's valid video bits are applied; invalid values drop. */
    g_assert_cmpuint(user_value(&after, EEPROM_USER_VIDEO_FLAGS), ==,
                     XBOX_EEPROM_VIDEO_FLAG_LETTERBOX);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_LANGUAGE), ==,
                     XBOX_EEPROM_LANGUAGE_ENGLISH);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_AUDIO_FLAGS), ==,
                     XBOX_EEPROM_AUDIO_MODE_STEREO);
    g_assert_cmpuint(user_value(&after, EEPROM_USER_DVD_REGION), ==,
                     XBOX_EEPROM_DVD_REGION_1);
    g_assert_cmpuint(le32_to_cpu(after.video_standard), ==,
                     XBOX_EEPROM_VIDEO_STANDARD_NTSC_M);
    g_assert_cmpmem(before.user_section, EEPROM_USER_VIDEO_FLAGS,
                    after.user_section, EEPROM_USER_VIDEO_FLAGS);
    g_assert_cmpmem(&before, 0x30, &after, 0x30);

    /* A null profile is a no-op and does not fail. */
    g_assert_true(xbox_eeprom_apply_profile(path, NULL));

    remove_eeprom(path, directory);
}

static void test_apply_every_key_version(void)
{
    static const XboxEEPROMVersion versions[] = {
        XBOX_EEPROM_VERSION_R1,
        XBOX_EEPROM_VERSION_R2,
        XBOX_EEPROM_VERSION_R3,
        XBOX_EEPROM_VERSION_D,
    };
    g_autofree char *directory = g_dir_make_tmp("xgrid-eeprom-XXXXXX", NULL);
    g_autofree char *path = NULL;
    XboxEEPROMProfile generated = {
        .region = XBOX_EEPROM_REGION_EUROPE,
        .language = XBOX_EEPROM_LANGUAGE_ENGLISH,
        .video_standard = XBOX_EEPROM_VIDEO_STANDARD_PAL_I,
    };
    XboxEEPROMProfile update = {
        .language = XBOX_EEPROM_LANGUAGE_GERMAN,
        .audio_flags = XBOX_EEPROM_AUDIO_MODE_SURROUND |
                       XBOX_EEPROM_AUDIO_FLAG_AC3,
        .audio_flags_mask = XBOX_EEPROM_AUDIO_MODE_MASK |
                            XBOX_EEPROM_AUDIO_FLAG_AC3,
    };

    g_assert_nonnull(directory);
    path = g_build_filename(directory, "eeprom.bin", NULL);

    for (size_t i = 0; i < G_N_ELEMENTS(versions); i++) {
        XboxEEPROM before;
        XboxEEPROM after;

        g_assert_true(xbox_eeprom_generate_profile(path, versions[i],
                                                   &generated));
        read_eeprom(path, &before);
        g_assert_true(xbox_eeprom_apply_profile(path, &update));
        read_eeprom(path, &after);
        g_assert_cmpuint(user_value(&after, EEPROM_USER_LANGUAGE), ==,
                         XBOX_EEPROM_LANGUAGE_GERMAN);
        g_assert_cmpuint(user_value(&after, EEPROM_USER_AUDIO_FLAGS), ==,
                         XBOX_EEPROM_AUDIO_MODE_SURROUND |
                         XBOX_EEPROM_AUDIO_FLAG_AC3);
        g_assert_cmpmem(&before, 0x30, &after, 0x30);
        g_assert_cmpmem(before.serial, sizeof(before.serial), after.serial,
                        sizeof(after.serial));
        g_assert_cmpmem(before.mac, sizeof(before.mac), after.mac,
                        sizeof(after.mac));
        g_assert_cmpmem(before.online_key, sizeof(before.online_key),
                        after.online_key, sizeof(after.online_key));
    }

    remove_eeprom(path, directory);
}

int main(int argc, char **argv)
{
    g_test_init(&argc, &argv, NULL);
    g_assert_cmpint(qcrypto_random_init(NULL), ==, 0);

    g_test_add_func("/xgrid/eeprom/generate-profile",
                    test_generate_profile_fields);
    g_test_add_func("/xgrid/eeprom/apply-masked",
                    test_apply_masked_flags_preserves_identity);
    g_test_add_func("/xgrid/eeprom/apply-region",
                    test_apply_region_updates_factory_checksum);
    g_test_add_func("/xgrid/eeprom/apply-invalid",
                    test_apply_ignores_invalid_profile_fields);
    g_test_add_func("/xgrid/eeprom/key-versions",
                    test_apply_every_key_version);

    return g_test_run();
}
