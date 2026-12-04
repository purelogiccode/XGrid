/*
 * XGrid container fuzz pass.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Drives mutated ZArchive, CHD and CCI headers through the real block drivers.
 * The seeds are generated at run time, so the repository stores no image data.
 * Every input is opened through the block graph, read at a few offsets and then
 * browsed through the media layer; a malformed header must fail as an error,
 * never as a crash or an unbounded allocation.
 *
 * The pass is deterministic: a seed and an iteration identify one input. The
 * current input is written to $TMPDIR/xgrid-fuzz-block-current.bin before it
 * runs, so a crash leaves a replay file behind. Set
 * XGRID_FUZZ_BLOCK_ITERATIONS for a longer run or XGRID_FUZZ_BLOCK_REPLAY to
 * run one saved input. XGRID_FUZZ_BLOCK_TARGET selects zar, chd or cci for a
 * replay.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qobject/qdict.h"
#include "qemu/main-loop.h"
#include "block/block.h"
#include "system/block-backend.h"

#include <glib/gstdio.h>

#include "cci/cci.h"
#include "../../xgrid-core/media/xgrid-media.h"

#define FUZZ_DEFAULT_ITERATIONS 120
#define FUZZ_MAX_INPUT (256 * 1024)
#define FUZZ_ZAR_BLOCK 65536u
#define FUZZ_ZAR_FOOTER 144u
#define FUZZ_ZAR_RECORD 40u
#define FUZZ_ZAR_TREE_ENTRY 16u
#define FUZZ_SECTOR 2048u

typedef enum FuzzTarget {
    FUZZ_TARGET_ZAR_TREE = 0,
    FUZZ_TARGET_ZAR_ENTRY,
    FUZZ_TARGET_CHD,
    FUZZ_TARGET_CCI,
} FuzzTarget;

static const char *const fuzz_target_names[] = {
    "zar-tree",
    "zar-entry",
    "chd",
    "cci",
};

static const char *const fuzz_target_drivers[] = {
    "xgridzar",
    "xgridzar",
    "xgridchd",
    "xgridcci",
};

static uint64_t fuzz_rng_state;

static uint32_t fuzz_u32(void)
{
    fuzz_rng_state ^= fuzz_rng_state >> 12;
    fuzz_rng_state ^= fuzz_rng_state << 25;
    fuzz_rng_state ^= fuzz_rng_state >> 27;
    return (uint32_t)((fuzz_rng_state * 0x2545F4914F6CDD1Dull) >> 32);
}

static size_t fuzz_below(size_t limit)
{
    return limit == 0 ? 0 : fuzz_u32() % limit;
}

static void put_be16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)(value >> 8);
    p[1] = (uint8_t)value;
}

static void put_be32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)(value >> 24);
    p[1] = (uint8_t)(value >> 16);
    p[2] = (uint8_t)(value >> 8);
    p[3] = (uint8_t)value;
}

static void put_be64(uint8_t *p, uint64_t value)
{
    put_be32(p, (uint32_t)(value >> 32));
    put_be32(p + 4, (uint32_t)value);
}

/*
 * A ZArchive with one raw 64 KiB block (no zstd needed), one offset record and
 * either a file tree (default.xbe plus a DATA directory) or a single game.iso
 * entry. Both forms reach different paths in the driver.
 */
static uint8_t *build_zar_seed(bool tree_form, size_t *size)
{
    uint8_t names[64];
    uint8_t tree[4 * FUZZ_ZAR_TREE_ENTRY];
    size_t names_size;
    size_t tree_size;
    size_t records_offset = FUZZ_ZAR_BLOCK;
    size_t names_offset;
    size_t tree_offset;
    size_t file_size;
    uint8_t *file;
    uint8_t *footer;

    memset(names, 0, sizeof(names));
    memset(tree, 0, sizeof(tree));

    if (tree_form) {
        size_t offset = 0;

        names[offset++] = 11;
        memcpy(names + offset, "default.xbe", 11);
        offset += 11;
        names[offset++] = 4;
        memcpy(names + offset, "DATA", 4);
        offset += 4;
        names[offset++] = 8;
        memcpy(names + offset, "save.bin", 8);
        offset += 8;
        names_size = offset;

        tree_size = 4 * FUZZ_ZAR_TREE_ENTRY;
        put_be32(tree + 0, 0x7FFFFFFFu);
        put_be32(tree + 4, 1);
        put_be32(tree + 8, 2);
        put_be32(tree + 16, 0x80000000u);
        put_be32(tree + 20, 0);
        put_be32(tree + 24, 0x300);
        put_be32(tree + 32, 12);
        put_be32(tree + 36, 3);
        put_be32(tree + 40, 1);
        put_be32(tree + 48, 0x80000000u | 17);
        put_be32(tree + 52, 0);
        put_be32(tree + 56, 0);
    } else {
        names[0] = 8;
        memcpy(names + 1, "game.iso", 8);
        names_size = 9;

        tree_size = 2 * FUZZ_ZAR_TREE_ENTRY;
        put_be32(tree + 0, 0x7FFFFFFFu);
        put_be32(tree + 4, 1);
        put_be32(tree + 8, 1);
        put_be32(tree + 16, 0x80000000u);
        put_be32(tree + 20, 0);
        put_be32(tree + 24, FUZZ_ZAR_BLOCK);
    }

    names_offset = records_offset + FUZZ_ZAR_RECORD;
    tree_offset = names_offset + names_size;
    file_size = tree_offset + tree_size + FUZZ_ZAR_FOOTER;

    file = g_malloc0(file_size);
    for (uint32_t i = 0; i < 16; i++) {
        put_be16(file + records_offset + 8 + (i * 2), 0xFFFFu);
    }
    memcpy(file + names_offset, names, names_size);
    memcpy(file + tree_offset, tree, tree_size);

    footer = file + file_size - FUZZ_ZAR_FOOTER;
    put_be64(footer + 0, 0);
    put_be64(footer + 8, FUZZ_ZAR_BLOCK);
    put_be64(footer + 16, records_offset);
    put_be64(footer + 24, FUZZ_ZAR_RECORD);
    put_be64(footer + 32, names_offset);
    put_be64(footer + 40, names_size);
    put_be64(footer + 48, tree_offset);
    put_be64(footer + 56, tree_size);
    put_be64(footer + 128, file_size);
    put_be32(footer + 136, 0x61BF3A01u);
    put_be32(footer + 140, 0x169F52D6u);

    *size = file_size;
    return file;
}

/*
 * A CHD v5 with no compression: one 2 KiB hunk, an uncompressed four-byte map
 * entry that points at hunk zero. libchdr treats offset zero as a hole and
 * fills zeros, so the driver can open and read it without a payload.
 */
static uint8_t *build_chd_seed(size_t *size)
{
    const size_t header_size = 124;
    const size_t map_size = 4;
    const size_t hunk_size = FUZZ_SECTOR;
    uint8_t *chd = g_malloc0(header_size + map_size + hunk_size);

    memcpy(chd, "MComprHD", 8);
    put_be32(chd + 8, 124);
    put_be32(chd + 12, 5);
    put_be32(chd + 16, 0);
    put_be32(chd + 20, 0);
    put_be32(chd + 24, 0);
    put_be32(chd + 28, 0);
    put_be64(chd + 32, FUZZ_SECTOR);
    put_be64(chd + 40, header_size);
    put_be64(chd + 48, 0);
    put_be32(chd + 56, hunk_size);
    put_be32(chd + 60, 512);

    *size = header_size + map_size + hunk_size;
    return chd;
}

static uint8_t *build_cci_seed(const char *directory, size_t *size)
{
    char *raw_path = g_build_filename(directory, "seed.raw", NULL);
    char *base_path = g_build_filename(directory, "seed", NULL);
    char *cci_path = g_build_filename(directory, "seed.cci", NULL);
    cci_writer_options options = { 0 };
    uint8_t *raw = g_malloc0(16 * FUZZ_SECTOR);
    char *contents = NULL;
    uint8_t *cci;
    gsize length = 0;

    g_assert_true(g_file_set_contents(raw_path, (const char *)raw,
                                    16 * FUZZ_SECTOR, NULL));
    g_assert_cmpint(cci_encode_file(raw_path, base_path, &options), ==, 0);
    g_assert_true(g_file_get_contents(cci_path, &contents, &length, NULL));

    cci = (uint8_t *)contents;
    *size = (size_t)length;
    g_free(raw);
    g_remove(raw_path);
    g_remove(cci_path);
    g_free(raw_path);
    g_free(base_path);
    g_free(cci_path);
    return cci;
}

static void fuzz_mutate(uint8_t *data, size_t *size, size_t capacity)
{
    uint32_t operations = 1 + fuzz_u32() % 12;

    for (uint32_t i = 0; i < operations; i++) {
        if (*size == 0) {
            break;
        }

        switch (fuzz_u32() % 7) {
        case 0:
            data[fuzz_below(*size)] ^= (uint8_t)(1u << (fuzz_u32() % 8));
            break;
        case 1:
            data[fuzz_below(*size)] = (fuzz_u32() & 1) ? 0xFF : 0x00;
            break;
        case 2: {
            size_t offset = fuzz_below(*size > 3 ? *size - 3 : 1);
            static const uint32_t values[] = {
                0, 1, 4, 0x7FFFFFFFu, 0xFFFFFFFFu, 0x1000u, 0xFFFFu,
            };
            uint32_t value = values[fuzz_u32() % G_N_ELEMENTS(values)];

            if (offset + 4 <= *size) {
                put_be32(data + offset, value);
            }
            break;
        }
        case 3:
            *size = fuzz_below(*size + 1);
            break;
        case 4: {
            size_t length = fuzz_below(MIN(*size, 64u));
            size_t from = fuzz_below(*size - length + 1);
            size_t to = fuzz_below(*size - length + 1);

            memmove(data + to, data + from, length);
            break;
        }
        case 5:
            if (*size + 1 < capacity) {
                size_t at = fuzz_below(*size + 1);

                memmove(data + at + 1, data + at, *size - at);
                data[at] = (uint8_t)fuzz_u32();
                *size += 1;
            }
            break;
        case 6:
            if (*size > 0) {
                size_t at = fuzz_below(*size);

                memmove(data + at, data + at + 1, *size - at - 1);
                *size -= 1;
            }
            break;
        default:
            break;
        }
    }
}

static BlockBackend *fuzz_open_block(const char *driver, const char *path)
{
    QDict *options = qdict_new();
    BlockBackend *blk;
    Error *error = NULL;

    qdict_put_str(options, "driver", driver);
    qdict_put_str(options, "file.driver", "file");
    qdict_put_str(options, "file.filename", path);

    blk = blk_new_open(NULL, NULL, options, 0, &error);
    if (error != NULL) {
        if (blk == NULL && g_getenv("XGRID_FUZZ_BLOCK_VERBOSE") != NULL) {
            g_test_message("open %s failed: %s", path, error_get_pretty(error));
        }
        error_free(error);
    }
    return blk;
}

static bool fuzz_block_read(void *opaque, uint64_t offset, void *buffer,
                            size_t size)
{
    BlockBackend *blk = opaque;
    int64_t length = blk_getlength(blk);

    if (length < 0 || offset > (uint64_t)length ||
        size > (uint64_t)length - offset) {
        return false;
    }

    return blk_pread(blk, (int64_t)offset, (int64_t)size, buffer, 0) == 0;
}

static void fuzz_read_block(BlockBackend *blk)
{
    uint8_t buffer[FUZZ_SECTOR];
    int64_t length = blk_getlength(blk);

    if (length <= 0) {
        return;
    }

    (void)blk_pread(blk, 0, MIN((int64_t)sizeof(buffer), length), buffer, 0);
    if (length > (int64_t)sizeof(buffer)) {
        (void)blk_pread(blk, length - (int64_t)sizeof(buffer),
                        (int64_t)sizeof(buffer), buffer, 0);
    }
}

static bool fuzz_collect(void *opaque, const XGridMediaEntry *entry)
{
    size_t *count = opaque;

    (void)entry;
    (*count)++;
    return true;
}

static void fuzz_browse(BlockBackend *blk)
{
    int32_t indices[XGRID_MEDIA_MAX_BROWSE_DEPTH];
    uint32_t depth = fuzz_u32() % (XGRID_MEDIA_MAX_BROWSE_DEPTH + 1);
    XGridMediaInfo info;
    XGridMediaListing listing;
    char error[256];
    size_t count = 0;
    int64_t length = blk_getlength(blk);

    if (length <= 0) {
        return;
    }

    for (uint32_t i = 0; i < depth; i++) {
        indices[i] = (int32_t)(fuzz_u32() % 8);
    }

    xgrid_media_info_init(&info);
    (void)xgrid_media_probe_stream(fuzz_block_read, blk, (uint64_t)length,
                                   XGRID_MEDIA_FORMAT_ISO, &info, error,
                                   sizeof(error));
    (void)xgrid_media_browse_stream(fuzz_block_read, blk, (uint64_t)length,
                                    XGRID_MEDIA_FORMAT_ISO, indices, depth,
                                    fuzz_collect, &count, &listing, error,
                                    sizeof(error));
}

static void fuzz_container(const char *path, const char *driver,
                           const uint8_t *data, size_t size)
{
    BlockBackend *blk;

    g_assert_true(g_file_set_contents(path, (const char *)data,
                                     (gssize)size, NULL));
    blk = fuzz_open_block(driver, path);
    if (blk != NULL) {
        fuzz_read_block(blk);
        fuzz_browse(blk);
        blk_unref(blk);
    }
    g_remove(path);
}

static uint8_t *fuzz_load_file(const char *path, size_t *size)
{
    GError *error = NULL;
    char *contents = NULL;
    gsize length = 0;

    if (!g_file_get_contents(path, &contents, &length, &error)) {
        g_test_message("cannot read %s: %s", path, error->message);
        g_error_free(error);
        return NULL;
    }
    if (length > FUZZ_MAX_INPUT) {
        g_free(contents);
        return NULL;
    }

    *size = (size_t)length;
    return (uint8_t *)contents;
}

static void test_container_fuzz(void)
{
    const char *target_env = g_getenv("XGRID_FUZZ_BLOCK_TARGET");
    const char *replay = g_getenv("XGRID_FUZZ_BLOCK_REPLAY");
    const char *iterations_env = g_getenv("XGRID_FUZZ_BLOCK_ITERATIONS");
    char *directory = g_dir_make_tmp("xgrid-fuzz-block-XXXXXX", NULL);
    char *current_path = g_build_filename(g_get_tmp_dir(),
                                          "xgrid-fuzz-block-current.bin", NULL);
    char *last_path = g_build_filename(g_get_tmp_dir(),
                                       "xgrid-fuzz-block-last.txt", NULL);
    char *target_path[G_N_ELEMENTS(fuzz_target_names)];
    uint8_t *seeds[G_N_ELEMENTS(fuzz_target_names)];
    size_t seed_sizes[G_N_ELEMENTS(fuzz_target_names)];
    long iterations = FUZZ_DEFAULT_ITERATIONS;
    uint64_t seed = 0x9E3779B97F4A7C15ull;

    g_assert_nonnull(directory);
    g_test_message("container fuzz artifacts: %s, %s", current_path, last_path);

    for (size_t i = 0; i < G_N_ELEMENTS(fuzz_target_names); i++) {
        target_path[i] = g_build_filename(directory, fuzz_target_names[i], NULL);
    }

    seeds[FUZZ_TARGET_ZAR_TREE] = build_zar_seed(true, &seed_sizes[FUZZ_TARGET_ZAR_TREE]);
    seeds[FUZZ_TARGET_ZAR_ENTRY] = build_zar_seed(false, &seed_sizes[FUZZ_TARGET_ZAR_ENTRY]);
    seeds[FUZZ_TARGET_CHD] = build_chd_seed(&seed_sizes[FUZZ_TARGET_CHD]);
    seeds[FUZZ_TARGET_CCI] = build_cci_seed(directory, &seed_sizes[FUZZ_TARGET_CCI]);

    /* The unmutated seeds must open, or the pass would only test the error path. */
    for (size_t i = 0; i < G_N_ELEMENTS(fuzz_target_names); i++) {
        BlockBackend *blk;
        gsize written;

        g_assert_true(g_file_set_contents(target_path[i],
                                         (const char *)seeds[i],
                                         (gssize)seed_sizes[i], NULL));
        blk = fuzz_open_block(fuzz_target_drivers[i], target_path[i]);
        if (blk == NULL) {
            g_test_message("seed %s failed to open", fuzz_target_names[i]);
        }
        g_assert_nonnull(blk);
        written = (gsize)blk_getlength(blk);
        g_test_message("seed %s: %zu bytes, %" G_GSIZE_FORMAT " logical bytes",
                       fuzz_target_names[i], seed_sizes[i], written);
        fuzz_read_block(blk);
        blk_unref(blk);
        g_remove(target_path[i]);
    }

    if (replay != NULL) {
        size_t size = 0;
        uint8_t *data = fuzz_load_file(replay, &size);
        size_t target = 0;

        g_assert_nonnull(data);
        if (target_env != NULL) {
            for (size_t i = 0; i < G_N_ELEMENTS(fuzz_target_names); i++) {
                if (strcmp(target_env, fuzz_target_names[i]) == 0) {
                    target = i;
                }
            }
        }
        fuzz_container(target_path[target], fuzz_target_drivers[target], data,
                       size);
        g_free(data);
        goto out;
    }

    if (iterations_env != NULL) {
        long parsed = strtol(iterations_env, NULL, 10);
        if (parsed > 0 && parsed <= 1000000) {
            iterations = parsed;
        }
    }
    {
        const char *seed_env = g_getenv("XGRID_FUZZ_BLOCK_SEED");
        if (seed_env != NULL) {
            unsigned long long parsed = strtoull(seed_env, NULL, 0);
            if (parsed != 0) {
                seed = parsed;
            }
        }
    }

    for (size_t target = 0; target < G_N_ELEMENTS(fuzz_target_names); target++) {
        size_t capacity = seed_sizes[target] + 4096;

        for (long i = 0; i < iterations; i++) {
            size_t size = seed_sizes[target];
            uint8_t *data = g_malloc(capacity);
            char last[160];
            FILE *file;

            memcpy(data, seeds[target], size);
            fuzz_rng_state = seed ^ ((uint64_t)(target + 1) << 56) ^
                             (uint64_t)(i + 1) * 0x9E3779B97F4A7C15ull;
            fuzz_mutate(data, &size, capacity);

            snprintf(last, sizeof(last),
                     "target=%s seed=0x%016llx iteration=%ld size=%zu",
                     fuzz_target_names[target], (unsigned long long)seed, i,
                     size);
            g_file_set_contents(last_path, last, -1, NULL);
            file = g_fopen(current_path, "wb");
            if (file != NULL) {
                (void)fwrite(data, 1, size, file);
                fclose(file);
            }

            fuzz_container(target_path[target], fuzz_target_drivers[target],
                           data, size);
            g_free(data);
        }
    }

    g_test_message("container fuzz pass: %ld inputs per target, seed=0x%016llx",
                   iterations, (unsigned long long)seed);

out:
    for (size_t i = 0; i < G_N_ELEMENTS(fuzz_target_names); i++) {
        g_free(seeds[i]);
        g_free(target_path[i]);
    }
    g_remove(last_path);
    g_remove(current_path);
    g_rmdir(directory);
    g_free(directory);
    g_free(current_path);
    g_free(last_path);
}

static void test_rejects_oversized_hunk(void)
{
    char *path = g_build_filename(g_get_tmp_dir(),
                                  "xgrid-fuzz-chd-hunk.bin", NULL);
    size_t size;
    uint8_t *seed = build_chd_seed(&size);
    BlockBackend *blk;

    put_be32(seed + 56, 0xFFFFFFFFu);
    g_assert_true(g_file_set_contents(path, (const char *)seed, (gssize)size,
                                     NULL));
    blk = fuzz_open_block("xgridchd", path);
    g_assert_null(blk);
    g_remove(path);
    g_free(seed);
    g_free(path);
}

static void test_rejected_zar_releases_the_file(void)
{
    char *path = g_build_filename(g_get_tmp_dir(),
                                  "xgrid-fuzz-zar-bad.bin", NULL);
    uint8_t header[8] = { 0 };
    BlockBackend *blk;

    g_assert_true(g_file_set_contents(path, (const char *)header,
                                     sizeof(header), NULL));
    blk = fuzz_open_block("xgridzar", path);
    g_assert_null(blk);

    /* A leaked FILE* would keep the path locked on Windows. */
    g_assert_true(g_file_set_contents(path, (const char *)header,
                                     sizeof(header), NULL));
    g_remove(path);
    g_free(path);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/fuzz/container", test_container_fuzz);
    g_test_add_func("/xgrid/fuzz/chd-hunk", test_rejects_oversized_hunk);
    g_test_add_func("/xgrid/fuzz/zar-release",
                    test_rejected_zar_releases_the_file);

    return g_test_run();
}
