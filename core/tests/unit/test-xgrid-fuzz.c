/*
 * XGrid parser fuzz pass.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The media parsers are fed mutated XBE, XDVDFS and FATX images through the
 * renderer-neutral stream interface, so the run needs no block backend, no
 * firmware and no GPU. The pass is deterministic: a seed and an iteration
 * identify one input exactly. The current input is written to
 * $TMPDIR/xgrid-fuzz-current.bin before it runs, so a crash leaves a replay
 * file behind. Set XGRID_FUZZ_ITERATIONS for a longer run, XGRID_FUZZ_SEED to
 * explore another sequence, or XGRID_FUZZ_REPLAY to run one saved input.
 */

#include "qemu/osdep.h"
#include "qapi/error.h"
#include "qemu/main-loop.h"
#include "block/block.h"

#include <glib/gstdio.h>

#include "../../xgrid-core/media/xgrid-media.h"

#define FUZZ_DEFAULT_ITERATIONS 2000
#define FUZZ_MAX_INPUT (256 * 1024)
#define FUZZ_SECTOR 2048u
#define FUZZ_VOLUME_SECTORS 64u
#define FUZZ_VOLUME_SIZE (FUZZ_VOLUME_SECTORS * FUZZ_SECTOR)
#define FUZZ_XBE_HEADERS_SIZE 0x300u
#define FUZZ_XBE_CERT_OFFSET 0x180u

static uint64_t fuzz_rng_state;

static uint32_t fuzz_u32(void)
{
    /* xorshift64*: deterministic, no platform state. */
    fuzz_rng_state ^= fuzz_rng_state >> 12;
    fuzz_rng_state ^= fuzz_rng_state << 25;
    fuzz_rng_state ^= fuzz_rng_state >> 27;
    return (uint32_t)((fuzz_rng_state * 0x2545F4914F6CDD1Dull) >> 32);
}

static size_t fuzz_below(size_t limit)
{
    return limit == 0 ? 0 : fuzz_u32() % limit;
}

static void put_u16le(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}

static void put_u32le(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static uint8_t *build_xbe_seed(size_t *size)
{
    uint8_t *xbe = g_malloc0(FUZZ_XBE_HEADERS_SIZE);
    uint8_t *cert = xbe + FUZZ_XBE_CERT_OFFSET;

    put_u32le(xbe, XGRID_MEDIA_XBE_MAGIC);
    put_u32le(xbe + 0x104u, 0x10000u);
    put_u32le(xbe + 0x108u, FUZZ_XBE_HEADERS_SIZE);
    put_u32le(xbe + 0x10Cu, FUZZ_XBE_HEADERS_SIZE);
    put_u32le(xbe + 0x114u, 0x11223344u);
    put_u32le(xbe + 0x118u, 0x10000u + FUZZ_XBE_CERT_OFFSET);

    put_u32le(cert, 0x1D0u);
    put_u32le(cert + 0x08u, 0x4D530004u);
    cert[0x0Cu] = 'd';
    cert[0x0Eu] = 'e';
    cert[0x10u] = 'f';
    cert[0x12u] = 'a';
    cert[0x14u] = 'u';
    cert[0x16u] = 'l';
    cert[0x18u] = 't';
    put_u32le(cert + 0x9Cu, 0x00000002u);
    put_u32le(cert + 0xA0u, 0x00000001u);
    put_u32le(cert + 0xA8u, 0);
    put_u32le(cert + 0xACu, 1);

    *size = FUZZ_XBE_HEADERS_SIZE;
    return xbe;
}

static void put_entry(uint8_t *entry, const char *name, uint32_t start,
                      uint32_t length, uint8_t attributes, uint16_t left,
                      uint16_t right)
{
    put_u16le(entry, left);
    put_u16le(entry + 2, right);
    put_u32le(entry + 4, start);
    put_u32le(entry + 8, length);
    entry[12] = attributes;
    entry[13] = (uint8_t)strlen(name);
    memcpy(entry + 14, name, strlen(name));
}

static uint8_t *build_xdvdfs_seed(size_t *size)
{
    uint8_t *volume = g_malloc0(FUZZ_VOLUME_SIZE);
    uint8_t *descriptor = volume + 32 * FUZZ_SECTOR;
    uint8_t *root = volume + 33 * FUZZ_SECTOR;
    uint8_t *xbe = volume + 40 * FUZZ_SECTOR;

    memcpy(descriptor, "MICROSOFT*XBOX*MEDIA", 20);
    memcpy(descriptor + 0x7EC, "MICROSOFT*XBOX*MEDIA", 20);
    put_u32le(descriptor + 20, 33);
    put_u32le(descriptor + 24, FUZZ_SECTOR);

    put_entry(root, "default.xbe", 40, FUZZ_XBE_HEADERS_SIZE, 0, 0, 0);
    {
        size_t xbe_size;
        uint8_t *seed = build_xbe_seed(&xbe_size);
        memcpy(xbe, seed, MIN(xbe_size, FUZZ_VOLUME_SIZE - 40 * FUZZ_SECTOR));
        g_free(seed);
    }

    *size = FUZZ_VOLUME_SIZE;
    return volume;
}

static uint8_t *build_fatx_seed(size_t *size)
{
    uint8_t *volume = g_malloc0(128 * 512);
    uint8_t *fat = volume + 512;
    uint8_t *root = volume + 9 * 512;

    put_u32le(volume, XGRID_MEDIA_FATX_MAGIC);
    put_u32le(volume + 8, 4);
    put_u16le(fat, 0xFFF8u);
    put_u16le(fat + 2, 0xFFFFu);
    put_u16le(fat + 4, 0xFFFFu);

    root[0] = 5;
    root[1] = 0x10;
    memcpy(root + 2, "UDATA", 5);
    put_u32le(root + 44, 2);
    put_u32le(root + 48, 0);
    root[64] = 0xFF;

    root[512 + 0] = 12;
    root[512 + 1] = 0x20;
    memcpy(root + 512 + 2, "00000001.sav", 12);
    put_u32le(root + 512 + 44, 3);
    put_u32le(root + 512 + 48, 64);
    root[512 + 64] = 0xFF;

    *size = 128 * 512;
    return volume;
}

static bool fuzz_read(void *opaque, uint64_t offset, void *buffer, size_t size)
{
    struct {
        const uint8_t *data;
        size_t size;
    } *stream = opaque;

    if (offset > stream->size || size > stream->size - offset) {
        return false;
    }

    memcpy(buffer, stream->data + offset, size);
    return true;
}

static bool fuzz_collect(void *opaque, const XGridMediaEntry *entry)
{
    size_t *count = opaque;

    (void)entry;
    (*count)++;
    return true;
}

static void fuzz_run(const uint8_t *data, size_t size)
{
    struct {
        const uint8_t *data;
        size_t size;
    } stream = { data, size };
    XGridMediaInfo info;
    XGridMediaListing listing;
    char error[256];
    size_t count = 0;

    memset(&info, 0, sizeof(info));
    xgrid_media_info_init(&info);
    (void)xgrid_media_parse_xbe_headers(data, size, &info, error,
                                        sizeof(error));

    (void)xgrid_media_probe_stream(fuzz_read, &stream, size,
                                   XGRID_MEDIA_FORMAT_ISO, &info, error,
                                   sizeof(error));
    (void)xgrid_media_probe_stream(fuzz_read, &stream, size,
                                   XGRID_MEDIA_FORMAT_RAW, &info, error,
                                   sizeof(error));

    for (uint32_t depth = 0; depth < 4; depth++) {
        int32_t indices[XGRID_MEDIA_MAX_BROWSE_DEPTH];

        for (uint32_t i = 0; i < depth; i++) {
            /* Half the paths are valid-looking, half are hostile. */
            indices[i] = (int32_t)(fuzz_u32() % 8) - 2;
        }
        (void)xgrid_media_browse_stream(fuzz_read, &stream, size,
                                        XGRID_MEDIA_FORMAT_ISO, indices, depth,
                                        fuzz_collect, &count, &listing, error,
                                        sizeof(error));
        (void)xgrid_media_browse_stream(fuzz_read, &stream, size,
                                        XGRID_MEDIA_FORMAT_RAW, indices, depth,
                                        fuzz_collect, &count, &listing, error,
                                        sizeof(error));
    }
}

static void fuzz_mutate(uint8_t *data, size_t *size, size_t capacity)
{
    uint32_t ops = 1 + fuzz_u32() % 12;

    for (uint32_t i = 0; i < ops; i++) {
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
                0, 1, 0x7FFFFFFFu, 0xFFFFFFFFu, 0x1000u, 0xFFFFu,
            };
            uint32_t value = values[fuzz_u32() % G_N_ELEMENTS(values)];
            if (offset + 4 <= *size) {
                put_u32le(data + offset, value);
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

static void test_media_fuzz(void)
{
    uint8_t *seeds[3];
    size_t seed_sizes[3];
    char *current_path = g_build_filename(g_get_tmp_dir(),
                                          "xgrid-fuzz-current.bin", NULL);
    char *last_path = g_build_filename(g_get_tmp_dir(),
                                       "xgrid-fuzz-last.txt", NULL);
    long iterations = FUZZ_DEFAULT_ITERATIONS;
    uint64_t seed = 0x9E3779B97F4A7C15ull;
    const char *replay = g_getenv("XGRID_FUZZ_REPLAY");
    const char *iterations_env = g_getenv("XGRID_FUZZ_ITERATIONS");
    const char *seed_env = g_getenv("XGRID_FUZZ_SEED");

    g_test_message("fuzz artifacts: %s, %s", current_path, last_path);

    seeds[0] = build_xbe_seed(&seed_sizes[0]);
    seeds[1] = build_xdvdfs_seed(&seed_sizes[1]);
    seeds[2] = build_fatx_seed(&seed_sizes[2]);

    if (replay != NULL) {
        size_t size = 0;
        uint8_t *data = fuzz_load_file(replay, &size);
        g_assert_nonnull(data);
        fuzz_run(data, size);
        g_free(data);
        g_free(seeds[0]);
        g_free(seeds[1]);
        g_free(seeds[2]);
        g_free(current_path);
        g_free(last_path);
        return;
    }

    if (iterations_env != NULL) {
        long parsed = strtol(iterations_env, NULL, 10);
        if (parsed > 0 && parsed <= 100000000) {
            iterations = parsed;
        }
    }
    if (seed_env != NULL) {
        unsigned long long parsed = strtoull(seed_env, NULL, 0);
        if (parsed != 0) {
            seed = parsed;
        }
    }

    /*
     * Saved crash inputs are plain files under tests/unit/fuzz-corpus. Meson
     * exports G_TEST_SRCDIR, so the unit run replays them before mutating.
     */
    {
        const char *source_dir = g_getenv("G_TEST_SRCDIR");
        char *corpus = source_dir != NULL
                           ? g_build_filename(source_dir, "fuzz-corpus", NULL)
                           : NULL;
        GDir *directory = corpus != NULL ? g_dir_open(corpus, 0, NULL) : NULL;

        if (directory != NULL) {
            const char *name;
            size_t replayed = 0;

            while ((name = g_dir_read_name(directory)) != NULL) {
                char *path;
                size_t size = 0;
                uint8_t *data;

                if (!g_str_has_suffix(name, ".bin")) {
                    continue;
                }
                path = g_build_filename(corpus, name, NULL);
                data = fuzz_load_file(path, &size);
                if (data != NULL) {
                    fuzz_run(data, size);
                    g_free(data);
                    replayed++;
                }
                g_free(path);
            }
            g_dir_close(directory);
            g_test_message("fuzz corpus: %zu saved input(s)", replayed);
        }
        g_free(corpus);
    }

    for (long i = 0; i < iterations; i++) {
        size_t base = i % 3;
        size_t capacity = seed_sizes[base] + 4096;
        size_t size = seed_sizes[base];
        uint8_t *data = g_malloc(capacity);
        char last[128];
        FILE *file;

        memcpy(data, seeds[base], size);
        fuzz_rng_state = seed ^ (uint64_t)(i + 1) * 0x9E3779B97F4A7C15ull;
        fuzz_mutate(data, &size, capacity);

        snprintf(last, sizeof(last), "seed=0x%016llx iteration=%ld size=%zu",
                 (unsigned long long)seed, i, size);
        g_file_set_contents(last_path, last, -1, NULL);
        file = g_fopen(current_path, "wb");
        if (file != NULL) {
            (void)fwrite(data, 1, size, file);
            fclose(file);
        }

        fuzz_run(data, size);
        g_free(data);
    }

    g_test_message("fuzz pass: %ld inputs, seed=0x%016llx", iterations,
                   (unsigned long long)seed);

    g_free(seeds[0]);
    g_free(seeds[1]);
    g_free(seeds[2]);
    g_free(current_path);
    g_free(last_path);
}

int main(int argc, char **argv)
{
    bdrv_init();
    qemu_init_main_loop(&error_abort);

    g_test_init(&argc, &argv, NULL);
    g_test_add_func("/xgrid/fuzz/media", test_media_fuzz);

    return g_test_run();
}
