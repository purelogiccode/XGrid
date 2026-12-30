/*
 * XGrid texture pack support: canonical Xbox texture identity, PNG/DDS
 * replacement images and per-launch pack discovery shared by both cores.
 *
 * The module deliberately uses only the C library so the primary core and
 * Core2 can compile the same implementation.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "xgrid-texture-packs.h"

#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <dirent.h>
#ifdef _WIN32
#include <direct.h>
#include <sys/stat.h>
#define XGRID_MKDIR(path) _mkdir(path)
#else
#include <sys/stat.h>
#include <sys/types.h>
#include <unistd.h>
#define XGRID_MKDIR(path) mkdir((path), 0755)
#endif

#include "stb_image.h"
#include "stb_image_write.h"

#define XGRID_TEXTURE_PACK_MAX_FILE (64u * 1024u * 1024u)
#define XGRID_TEXTURE_PACK_MAX_DIM 4096u
#define XGRID_TEXTURE_PACK_MAX_LEVELS 16u
#define XGRID_TEXTURE_PACK_MAX_DEPTH 4u
#define XGRID_TEXTURE_PACK_MAX_FILES 65536u
#define XGRID_TEXTURE_PACK_MAX_PACKS 64u
#define XGRID_TEXTURE_PACK_MAX_DUMPS 4096u
#define XGRID_TEXTURE_PACK_PATH_MAX 4096u
#define XGRID_TEXTURE_PACK_WARNINGS 16u

typedef struct XGridTexturePackEntry {
    bool used;
    bool failed;
    uint64_t hash;
    char *path;
    XGridTextureImage *image;
} XGridTexturePackEntry;

typedef struct XGridTextureDumpEntry {
    bool used;
    uint64_t hash;
} XGridTextureDumpEntry;

struct XGridTexturePacks {
    XGridTexturePackEntry *entries;
    size_t entry_capacity;
    size_t entry_count;
    XGridTextureDumpEntry *dumps;
    size_t dump_capacity;
    size_t dump_count;
    char *dump_dir;
    char **sources;
    size_t source_count;
    unsigned warnings;
    unsigned loaded;
    bool dump_reported;
    bool load_report_capped;
};

/* ------------------------------------------------------------------ helpers */

static char *tp_strdup(const char *text)
{
    size_t length = strlen(text);
    char *copy = (char *)malloc(length + 1);
    if (copy != NULL) {
        memcpy(copy, text, length + 1);
    }
    return copy;
}

static uint32_t tp_rd16(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8);
}

static uint32_t tp_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint64_t tp_rd64(const uint8_t *p)
{
    return (uint64_t)tp_rd32(p) | ((uint64_t)tp_rd32(p + 4) << 32);
}

static bool tp_str_ends_with_ci(const char *text, const char *suffix)
{
    size_t text_len = strlen(text);
    size_t suffix_len = strlen(suffix);
    if (suffix_len > text_len) {
        return false;
    }
    for (size_t i = 0; i < suffix_len; i++) {
        if (tolower((unsigned char)text[text_len - suffix_len + i]) !=
            tolower((unsigned char)suffix[i])) {
            return false;
        }
    }
    return true;
}

static bool tp_join_path(char *out, size_t out_size, const char *dir,
                         const char *name)
{
    if (dir == NULL || name == NULL) {
        return false;
    }
    size_t dir_len = strlen(dir);
    bool separator =
        dir_len > 0 && (dir[dir_len - 1] == '/' || dir[dir_len - 1] == '\\');
    int written =
        snprintf(out, out_size, "%s%s%s", dir, separator ? "" : "/", name);
    return written > 0 && (size_t)written < out_size;
}

static bool tp_read_file(const char *path, uint8_t **data, size_t *size)
{
    *data = NULL;
    *size = 0;
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        return false;
    }
    if (fseek(file, 0, SEEK_END) != 0) {
        fclose(file);
        return false;
    }
    long length = ftell(file);
    if (length <= 0 || (uint64_t)length > XGRID_TEXTURE_PACK_MAX_FILE) {
        fclose(file);
        return false;
    }
    if (fseek(file, 0, SEEK_SET) != 0) {
        fclose(file);
        return false;
    }
    uint8_t *buffer = (uint8_t *)malloc((size_t)length);
    if (buffer == NULL) {
        fclose(file);
        return false;
    }
    if (fread(buffer, 1, (size_t)length, file) != (size_t)length) {
        free(buffer);
        fclose(file);
        return false;
    }
    fclose(file);
    *data = buffer;
    *size = (size_t)length;
    return true;
}

#if defined(__GNUC__)
#if defined(__MINGW32__)
#define TP_PRINTF_FORMAT(packs_index, format_index) \
    __attribute__((format(gnu_printf, packs_index, format_index)))
#else
#define TP_PRINTF_FORMAT(packs_index, format_index) \
    __attribute__((format(printf, packs_index, format_index)))
#endif
static void tp_warn(XGridTexturePacks *packs, const char *fmt, ...)
    TP_PRINTF_FORMAT(2, 3);
#endif

static void tp_warn(XGridTexturePacks *packs, const char *fmt, ...)
{
    if (packs != NULL && packs->warnings >= XGRID_TEXTURE_PACK_WARNINGS) {
        return;
    }
    if (packs != NULL) {
        packs->warnings++;
    }
    va_list ap;
    va_start(ap, fmt);
    fprintf(stderr, "xgrid-texture-packs: ");
    vfprintf(stderr, fmt, ap);
    fprintf(stderr, "\n");
    va_end(ap);
}

/* ----------------------------------------------------------- pixel decoding */

static uint8_t tp_expand_bits(uint32_t value, unsigned bits)
{
    if (bits == 0) {
        return 0;
    }
    if (bits >= 32) {
        return (uint8_t)(value > 255u ? 255u : value);
    }
    uint32_t max = (1u << bits) - 1u;
    if (value > max) {
        value = max;
    }
    return (uint8_t)((value * 255u + max / 2u) / max);
}

static unsigned tp_mask_shift(uint32_t mask)
{
    unsigned shift = 0;
    while (shift < 32 && ((mask >> shift) & 1u) == 0) {
        shift++;
    }
    return shift;
}

static unsigned tp_mask_bits(uint32_t mask, unsigned shift)
{
    if (mask == 0) {
        return 0;
    }
    unsigned bits = 0;
    while (shift + bits < 32 && ((mask >> (shift + bits)) & 1u) != 0) {
        bits++;
    }
    return bits;
}

static void tp_rgb565(uint32_t color, uint8_t *rgba)
{
    uint32_t r = (color >> 11) & 0x1F;
    uint32_t g = (color >> 5) & 0x3F;
    uint32_t b = color & 0x1F;
    rgba[0] = (uint8_t)((r << 3) | (r >> 2));
    rgba[1] = (uint8_t)((g << 2) | (g >> 4));
    rgba[2] = (uint8_t)((b << 3) | (b >> 2));
    rgba[3] = 0xFF;
}

static void tp_blend_rgb(const uint8_t *a, const uint8_t *b, uint32_t wa,
                         uint32_t wb, uint32_t denom, uint8_t *dst)
{
    for (unsigned i = 0; i < 3; i++) {
        dst[i] = (uint8_t)((a[i] * wa + b[i] * wb + denom / 2) / denom);
    }
    dst[3] = 0xFF;
}

static void tp_decode_dxt_block(uint32_t format, const uint8_t *block,
                                uint8_t *dst, uint32_t dst_pitch)
{
    uint8_t alpha[16];
    memset(alpha, 0xFF, sizeof(alpha));
    bool four_color = format != 0x0Cu;

    if (format == 0x0Eu) {
        uint64_t bits = tp_rd64(block);
        for (unsigned i = 0; i < 16; i++) {
            unsigned shift = i * 4;
            alpha[i] = (uint8_t)(((bits >> shift) & 0xFu) * 17u);
        }
    } else if (format == 0x0Fu) {
        uint8_t a0 = block[0];
        uint8_t a1 = block[1];
        uint8_t table[8];
        table[0] = a0;
        table[1] = a1;
        if (a0 > a1) {
            for (unsigned i = 2; i < 8; i++) {
                table[i] = (uint8_t)(((8u - i) * a0 + (i - 1u) * a1) / 7u);
            }
        } else {
            for (unsigned i = 2; i < 6; i++) {
                table[i] = (uint8_t)(((6u - i) * a0 + (i - 1u) * a1) / 5u);
            }
            table[6] = 0;
            table[7] = 0xFF;
        }
        uint64_t bits = 0;
        for (unsigned i = 0; i < 6; i++) {
            bits |= (uint64_t)block[2 + i] << (8 * i);
        }
        for (unsigned i = 0; i < 16; i++) {
            alpha[i] = table[(bits >> (i * 3)) & 7u];
        }
    }

    const uint8_t *color_block = block + ((format == 0x0Cu) ? 0 : 8);
    uint32_t c0 = tp_rd16(color_block);
    uint32_t c1 = tp_rd16(color_block + 2);
    uint32_t colors = tp_rd32(color_block + 4);
    uint8_t palette[4][4];
    tp_rgb565(c0, palette[0]);
    tp_rgb565(c1, palette[1]);
    bool opaque_four = four_color || c0 > c1;
    if (opaque_four) {
        tp_blend_rgb(palette[0], palette[1], 2, 1, 3, palette[2]);
        tp_blend_rgb(palette[0], palette[1], 1, 2, 3, palette[3]);
    } else {
        tp_blend_rgb(palette[0], palette[1], 1, 1, 2, palette[2]);
        memset(palette[3], 0, sizeof(palette[3]));
    }

    for (unsigned y = 0; y < 4; y++) {
        for (unsigned x = 0; x < 4; x++) {
            unsigned index = (colors >> (2 * (y * 4 + x))) & 3u;
            uint8_t *pixel = dst + (size_t)y * dst_pitch + (size_t)x * 4;
            memcpy(pixel, palette[index], 4);
            if (format == 0x0Cu && !opaque_four && index == 3) {
                pixel[3] = 0;
            } else {
                pixel[3] = alpha[y * 4 + x];
            }
        }
    }
}

static bool tp_decode_dxt(uint32_t format, const uint8_t *src, size_t src_size,
                          uint32_t width, uint32_t height, uint8_t *dst,
                          size_t dst_size)
{
    unsigned block_bytes = format == 0x0Cu ? 8u : 16u;
    uint64_t blocks_x = (width + 3u) / 4u;
    uint64_t blocks_y = (height + 3u) / 4u;
    uint64_t needed = blocks_x * blocks_y * block_bytes;
    if (needed > src_size || (size_t)width * height > SIZE_MAX / 4u ||
        (size_t)width * height * 4u > dst_size) {
        return false;
    }
    uint8_t decoded[16 * 4];
    for (uint32_t by = 0; by < blocks_y; by++) {
        for (uint32_t bx = 0; bx < blocks_x; bx++) {
            const uint8_t *block =
                src + ((size_t)by * blocks_x + bx) * block_bytes;
            tp_decode_dxt_block(format, block, decoded, 4 * 4);
            for (unsigned py = 0; py < 4 && by * 4 + py < height; py++) {
                for (unsigned px = 0; px < 4 && bx * 4 + px < width; px++) {
                    uint8_t *out =
                        dst +
                        ((size_t)(by * 4 + py) * width + (bx * 4 + px)) * 4;
                    memcpy(out, decoded + (py * 4 + px) * 4, 4);
                }
            }
        }
    }
    return true;
}

static uint32_t tp_normalize_format(uint32_t format)
{
    switch (format) {
    case 0x10:
        return 0x02;
    case 0x11:
        return 0x05;
    case 0x12:
        return 0x06;
    case 0x13:
        return 0x00;
    case 0x16:
        return 0x29;
    case 0x17:
        return 0x28;
    case 0x1B:
        return 0x01;
    case 0x1C:
        return 0x03;
    case 0x1D:
        return 0x04;
    case 0x1E:
        return 0x07;
    case 0x1F:
        return 0x19;
    case 0x20:
        return 0x1A;
    case 0x35:
        return 0x32;
    case 0x36:
        return 0x33;
    case 0x37:
        return 0x27;
    case 0x3D:
        return 0x38;
    case 0x3E:
        return 0x39;
    case 0x3F:
        return 0x3A;
    case 0x40:
        return 0x3B;
    case 0x41:
        return 0x3C;
    default:
        return format;
    }
}

bool xgrid_texture_format_supported(uint32_t format)
{
    switch (tp_normalize_format(format)) {
    case 0x00:
    case 0x01:
    case 0x02:
    case 0x03:
    case 0x04:
    case 0x05:
    case 0x06:
    case 0x07:
    case 0x0B:
    case 0x0C:
    case 0x0E:
    case 0x0F:
    case 0x19:
    case 0x1A:
    case 0x3A:
    case 0x3B:
    case 0x3C:
        return true;
    default:
        return false;
    }
}

static bool tp_decode_pixel(uint32_t format, const uint8_t *src,
                            size_t src_size, uint32_t width, uint32_t height,
                            uint32_t src_pitch, const uint8_t *palette,
                            uint32_t palette_entries, uint8_t *dst,
                            size_t dst_size)
{
    if (width == 0 || height == 0 || src == NULL || dst == NULL ||
        width > XGRID_TEXTURE_PACK_MAX_DIM ||
        height > XGRID_TEXTURE_PACK_MAX_DIM ||
        (size_t)width * height > SIZE_MAX / 4u ||
        (size_t)width * height * 4u > dst_size) {
        return false;
    }

    uint32_t normalized = tp_normalize_format(format);

    if (normalized == 0x0Cu || normalized == 0x0Eu || normalized == 0x0Fu) {
        return tp_decode_dxt(normalized, src, src_size, width, height, dst,
                             dst_size);
    }

    unsigned bpp;
    switch (normalized) {
    case 0x00:
    case 0x01:
    case 0x0B:
    case 0x19:
        bpp = 1;
        break;
    case 0x02:
    case 0x03:
    case 0x04:
    case 0x05:
    case 0x1A:
        bpp = 2;
        break;
    case 0x06:
    case 0x07:
    case 0x3A:
    case 0x3B:
    case 0x3C:
        bpp = 4;
        break;
    default:
        return false;
    }

    if (normalized == 0x0B && (palette == NULL || palette_entries == 0)) {
        return false;
    }

    uint64_t row_bytes = (uint64_t)width * bpp;
    if (src_pitch == 0) {
        if (row_bytes > UINT32_MAX) {
            return false;
        }
        src_pitch = (uint32_t)row_bytes;
    }
    if (src_pitch < row_bytes ||
        (height > 1 && (uint64_t)(height - 1) * src_pitch > src_size) ||
        (uint64_t)(height - 1) * src_pitch + row_bytes > src_size) {
        return false;
    }

    for (uint32_t y = 0; y < height; y++) {
        const uint8_t *row = src + (size_t)y * src_pitch;
        uint8_t *out = dst + (size_t)y * width * 4;
        for (uint32_t x = 0; x < width; x++) {
            uint8_t *pixel = out + (size_t)x * 4;
            const uint8_t *in = row + (size_t)x * bpp;
            switch (normalized) {
            case 0x00: {
                uint8_t value = in[0];
                pixel[0] = value;
                pixel[1] = value;
                pixel[2] = value;
                pixel[3] = 0xFF;
                break;
            }
            case 0x01: {
                uint8_t value = in[0];
                pixel[0] = value;
                pixel[1] = value;
                pixel[2] = value;
                pixel[3] = value;
                break;
            }
            case 0x19: {
                pixel[0] = 0xFF;
                pixel[1] = 0xFF;
                pixel[2] = 0xFF;
                pixel[3] = in[0];
                break;
            }
            case 0x1A: {
                pixel[0] = in[0];
                pixel[1] = in[0];
                pixel[2] = in[0];
                pixel[3] = in[1];
                break;
            }
            case 0x02:
            case 0x03: {
                uint32_t value = tp_rd16(in);
                uint32_t r = (value >> 10) & 0x1F;
                uint32_t g = (value >> 5) & 0x1F;
                uint32_t b = value & 0x1F;
                pixel[0] = (uint8_t)((r << 3) | (r >> 2));
                pixel[1] = (uint8_t)((g << 3) | (g >> 2));
                pixel[2] = (uint8_t)((b << 3) | (b >> 2));
                pixel[3] =
                    (normalized == 0x02 && !(value & 0x8000u)) ? 0 : 0xFF;
                break;
            }
            case 0x04: {
                uint32_t value = tp_rd16(in);
                pixel[0] = (uint8_t)(((value >> 8) & 0xFu) * 17u);
                pixel[1] = (uint8_t)(((value >> 4) & 0xFu) * 17u);
                pixel[2] = (uint8_t)((value & 0xFu) * 17u);
                pixel[3] = (uint8_t)(((value >> 12) & 0xFu) * 17u);
                break;
            }
            case 0x05: {
                uint32_t value = tp_rd16(in);
                uint32_t r = (value >> 11) & 0x1F;
                uint32_t g = (value >> 5) & 0x3F;
                uint32_t b = value & 0x1F;
                pixel[0] = (uint8_t)((r << 3) | (r >> 2));
                pixel[1] = (uint8_t)((g << 2) | (g >> 4));
                pixel[2] = (uint8_t)((b << 3) | (b >> 2));
                pixel[3] = 0xFF;
                break;
            }
            case 0x06:
            case 0x07: {
                pixel[0] = in[2];
                pixel[1] = in[1];
                pixel[2] = in[0];
                pixel[3] = normalized == 0x06 ? in[3] : 0xFF;
                break;
            }
            case 0x3A: {
                pixel[0] = in[0];
                pixel[1] = in[1];
                pixel[2] = in[2];
                pixel[3] = in[3];
                break;
            }
            case 0x3B: {
                pixel[0] = in[1];
                pixel[1] = in[2];
                pixel[2] = in[3];
                pixel[3] = in[0];
                break;
            }
            case 0x3C: {
                pixel[0] = in[3];
                pixel[1] = in[2];
                pixel[2] = in[1];
                pixel[3] = in[0];
                break;
            }
            case 0x0B: {
                uint32_t index = in[0];
                if (index >= palette_entries) {
                    return false;
                }
                const uint8_t *entry = palette + index * 4;
                pixel[0] = entry[2];
                pixel[1] = entry[1];
                pixel[2] = entry[0];
                pixel[3] = entry[3];
                break;
            }
            default:
                return false;
            }
        }
    }
    return true;
}

bool xgrid_texture_decode_rgba(uint32_t format, const uint8_t *src,
                               size_t src_size, uint32_t width, uint32_t height,
                               uint32_t src_pitch, const uint8_t *palette,
                               uint32_t palette_entries, uint8_t *dst,
                               size_t dst_size)
{
    if (!xgrid_texture_format_supported(format)) {
        return false;
    }
    return tp_decode_pixel(format, src, src_size, width, height, src_pitch,
                           palette, palette_entries, dst, dst_size);
}

uint64_t xgrid_texture_hash_rgba(const uint8_t *rgba, uint32_t width,
                                 uint32_t height)
{
    static const char magic[] = "XGTEX1";
    uint64_t hash = UINT64_C(14695981039346656037);
    const uint8_t *bytes = (const uint8_t *)magic;
    for (size_t i = 0; i < sizeof(magic) - 1; i++) {
        hash ^= bytes[i];
        hash *= UINT64_C(1099511628211);
    }
    uint8_t size_bytes[8];
    for (unsigned i = 0; i < 4; i++) {
        size_bytes[i] = (uint8_t)(width >> (8 * i));
        size_bytes[4 + i] = (uint8_t)(height >> (8 * i));
    }
    for (unsigned i = 0; i < sizeof(size_bytes); i++) {
        hash ^= size_bytes[i];
        hash *= UINT64_C(1099511628211);
    }
    if (rgba != NULL) {
        size_t count = (size_t)width * height * 4u;
        for (size_t i = 0; i < count; i++) {
            hash ^= rgba[i];
            hash *= UINT64_C(1099511628211);
        }
    }
    return hash;
}

void xgrid_texture_hash_hex(uint64_t hash, char out[17])
{
    static const char digits[] = "0123456789abcdef";
    for (unsigned i = 0; i < 16; i++) {
        out[15 - i] = digits[hash & 0xFu];
        hash >>= 4;
    }
    out[16] = '\0';
}

/* ---------------------------------------------------------------- images */

static bool tp_parse_dds(const uint8_t *data, size_t size, uint32_t *width,
                         uint32_t *height, uint8_t **pixels, char *error,
                         size_t error_size)
{
    if (size < 128 || memcmp(data, "DDS ", 4) != 0 ||
        tp_rd32(data + 4) != 124) {
        snprintf(error, error_size, "not a valid DDS file");
        return false;
    }
    uint32_t w = tp_rd32(data + 16);
    uint32_t h = tp_rd32(data + 12);
    if (w == 0 || h == 0 || w > XGRID_TEXTURE_PACK_MAX_DIM ||
        h > XGRID_TEXTURE_PACK_MAX_DIM || (size_t)w * h > SIZE_MAX / 4u) {
        snprintf(error, error_size, "DDS dimensions %ux%u are unsupported", w,
                 h);
        return false;
    }
    const uint8_t *pf = data + 76;
    if (tp_rd32(pf) != 32) {
        snprintf(error, error_size, "DDS pixel format is invalid");
        return false;
    }
    uint32_t pf_flags = tp_rd32(pf + 4);
    uint32_t fourcc = tp_rd32(pf + 8);
    uint32_t bitcount = tp_rd32(pf + 12);
    uint32_t rmask = tp_rd32(pf + 16);
    uint32_t gmask = tp_rd32(pf + 20);
    uint32_t bmask = tp_rd32(pf + 24);
    uint32_t amask = tp_rd32(pf + 28);
    const uint8_t *payload = data + 128;
    size_t payload_size = size - 128;

    uint8_t *rgba = (uint8_t *)malloc((size_t)w * h * 4u);
    if (rgba == NULL) {
        snprintf(error, error_size, "out of memory for DDS image");
        return false;
    }

    bool ok = false;
    if (pf_flags & 0x4u) { /* DDPF_FOURCC */
        uint32_t format = 0;
        if (fourcc == UINT32_C(0x31545844)) { /* "DXT1" */
            format = 0x0Cu;
        } else if (fourcc == UINT32_C(0x33545844)) { /* "DXT3" */
            format = 0x0Eu;
        } else if (fourcc == UINT32_C(0x35545844)) { /* "DXT5" */
            format = 0x0Fu;
        }
        if (format != 0) {
            ok =
                xgrid_texture_decode_rgba(format, payload, payload_size, w, h,
                                          0, NULL, 0, rgba, (size_t)w * h * 4u);
            if (!ok) {
                snprintf(error, error_size, "DDS compressed data is truncated");
            }
        } else {
            snprintf(error, error_size,
                     "DDS compression is unsupported (use DXT1/3/5)");
        }
    } else if ((pf_flags & 0x40u) && bitcount == 32 && rmask != 0 &&
               gmask != 0 && bmask != 0) { /* DDPF_RGB */
        size_t needed = (size_t)w * h * 4u;
        if (payload_size < needed) {
            snprintf(error, error_size, "DDS pixel data is truncated");
        } else {
            unsigned rshift = tp_mask_shift(rmask);
            unsigned gshift = tp_mask_shift(gmask);
            unsigned bshift = tp_mask_shift(bmask);
            unsigned ashift = tp_mask_shift(amask);
            unsigned rbits = tp_mask_bits(rmask, rshift);
            unsigned gbits = tp_mask_bits(gmask, gshift);
            unsigned bbits = tp_mask_bits(bmask, bshift);
            unsigned abits = tp_mask_bits(amask, ashift);
            ok = rbits > 0 && gbits > 0 && bbits > 0;
            if (!ok) {
                snprintf(error, error_size, "DDS channel masks are invalid");
            } else {
                for (size_t i = 0; i < (size_t)w * h; i++) {
                    uint32_t value = tp_rd32(payload + i * 4);
                    rgba[i * 4 + 0] =
                        tp_expand_bits((value & rmask) >> rshift, rbits);
                    rgba[i * 4 + 1] =
                        tp_expand_bits((value & gmask) >> gshift, gbits);
                    rgba[i * 4 + 2] =
                        tp_expand_bits((value & bmask) >> bshift, bbits);
                    rgba[i * 4 + 3] =
                        amask == 0 ?
                            0xFF :
                            tp_expand_bits((value & amask) >> ashift, abits);
                }
            }
        }
    } else {
        snprintf(error, error_size,
                 "DDS pixel format is unsupported (use 32-bit RGB(A) or "
                 "DXT1/3/5)");
    }

    if (!ok) {
        free(rgba);
        return false;
    }
    *width = w;
    *height = h;
    *pixels = rgba;
    return true;
}

static XGridTextureImage *tp_image_from_level0(uint32_t width, uint32_t height,
                                               uint8_t *pixels)
{
    XGridTextureImage *image = (XGridTextureImage *)calloc(1, sizeof(*image));
    if (image == NULL) {
        free(pixels);
        return NULL;
    }
    image->width = width;
    image->height = height;
    image->levels = 1;
    image->level[0].width = width;
    image->level[0].height = height;
    image->level[0].pixels = pixels;

    size_t total = (size_t)width * height * 4u;
    while (image->levels < XGRID_TEXTURE_PACK_MAX_LEVELS &&
           (width > 1 || height > 1)) {
        uint32_t next_w = width > 1 ? width / 2 : 1;
        uint32_t next_h = height > 1 ? height / 2 : 1;
        size_t next_bytes = (size_t)next_w * next_h * 4u;
        if (total + next_bytes > (size_t)96u * 1024u * 1024u) {
            break;
        }
        uint8_t *next = (uint8_t *)malloc(next_bytes);
        if (next == NULL) {
            xgrid_texture_image_free(image);
            return NULL;
        }
        const uint8_t *src = image->level[image->levels - 1].pixels;
        for (uint32_t y = 0; y < next_h; y++) {
            uint32_t sy0 = y * 2;
            uint32_t sy1 = sy0 + 1 < height ? sy0 + 1 : height - 1;
            for (uint32_t x = 0; x < next_w; x++) {
                uint32_t sx0 = x * 2;
                uint32_t sx1 = sx0 + 1 < width ? sx0 + 1 : width - 1;
                const uint8_t *p00 = src + ((size_t)sy0 * width + sx0) * 4;
                const uint8_t *p10 = src + ((size_t)sy0 * width + sx1) * 4;
                const uint8_t *p01 = src + ((size_t)sy1 * width + sx0) * 4;
                const uint8_t *p11 = src + ((size_t)sy1 * width + sx1) * 4;
                uint8_t *out = next + ((size_t)y * next_w + x) * 4;
                for (unsigned c = 0; c < 4; c++) {
                    unsigned sum = p00[c] + p10[c] + p01[c] + p11[c];
                    out[c] = (uint8_t)((sum + 2) / 4);
                }
            }
        }
        image->level[image->levels].width = next_w;
        image->level[image->levels].height = next_h;
        image->level[image->levels].pixels = next;
        image->levels++;
        width = next_w;
        height = next_h;
        total += next_bytes;
    }
    return image;
}

XGridTextureImage *xgrid_texture_image_load(const char *path, char *error,
                                            size_t error_size)
{
    if (error != NULL && error_size > 0) {
        error[0] = '\0';
    }
    if (path == NULL || path[0] == '\0') {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "missing image path");
        }
        return NULL;
    }
    uint8_t *data = NULL;
    size_t size = 0;
    if (!tp_read_file(path, &data, &size)) {
        if (error != NULL && error_size > 0) {
            snprintf(error, error_size, "cannot read file");
        }
        return NULL;
    }

    uint32_t width = 0;
    uint32_t height = 0;
    uint8_t *rgba = NULL;
    bool ok = false;
    if (size >= 8 && data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' &&
        data[3] == 'G') {
        int w = 0;
        int h = 0;
        int channels = 0;
        unsigned char *pixels =
            stbi_load_from_memory(data, (int)size, &w, &h, &channels, 4);
        if (pixels == NULL) {
            if (error != NULL && error_size > 0) {
                snprintf(error, error_size, "PNG decode failed: %s",
                         stbi_failure_reason() ? stbi_failure_reason() :
                                                 "invalid PNG");
            }
        } else if (w <= 0 || h <= 0 ||
                   (uint32_t)w > XGRID_TEXTURE_PACK_MAX_DIM ||
                   (uint32_t)h > XGRID_TEXTURE_PACK_MAX_DIM) {
            stbi_image_free(pixels);
            if (error != NULL && error_size > 0) {
                snprintf(error, error_size,
                         "PNG dimensions %dx%d are unsupported", w, h);
            }
        } else {
            width = (uint32_t)w;
            height = (uint32_t)h;
            rgba = (uint8_t *)pixels;
            ok = true;
        }
    } else if (size >= 4 && memcmp(data, "DDS ", 4) == 0) {
        char why[128] = "";
        ok = tp_parse_dds(data, size, &width, &height, &rgba, why, sizeof(why));
        if (!ok && error != NULL && error_size > 0) {
            snprintf(error, error_size, "%s",
                     why[0] ? why : "DDS decode failed");
        }
    } else if (error != NULL && error_size > 0) {
        snprintf(error, error_size, "not a PNG or DDS image");
    }
    free(data);
    if (!ok || rgba == NULL) {
        return NULL;
    }
    XGridTextureImage *image = tp_image_from_level0(width, height, rgba);
    if (image == NULL && error != NULL && error_size > 0) {
        snprintf(error, error_size, "out of memory building mip chain");
    }
    return image;
}

void xgrid_texture_image_free(XGridTextureImage *image)
{
    if (image == NULL) {
        return;
    }
    for (uint32_t i = 0; i < image->levels; i++) {
        free(image->level[i].pixels);
    }
    free(image);
}

/* ------------------------------------------------------------------- packs */

static size_t tp_hash_slot(uint64_t hash, size_t capacity)
{
    hash ^= hash >> 33;
    hash *= UINT64_C(0xff51afd7ed558ccd);
    hash ^= hash >> 33;
    hash *= UINT64_C(0xc4ceb9fe1a85ec53);
    hash ^= hash >> 33;
    return (size_t)hash & (capacity - 1);
}

static bool tp_entries_reserve(XGridTexturePacks *packs, size_t wanted)
{
    if (wanted <= packs->entry_capacity) {
        return true;
    }
    size_t capacity = packs->entry_capacity ? packs->entry_capacity : 256;
    while (capacity < wanted) {
        if (capacity > SIZE_MAX / 2 ||
            capacity > XGRID_TEXTURE_PACK_MAX_FILES) {
            return false;
        }
        capacity *= 2;
    }
    XGridTexturePackEntry *entries =
        (XGridTexturePackEntry *)calloc(capacity, sizeof(*entries));
    if (entries == NULL) {
        return false;
    }
    for (size_t i = 0; i < packs->entry_capacity; i++) {
        XGridTexturePackEntry *old = &packs->entries[i];
        if (!old->used) {
            continue;
        }
        size_t slot = tp_hash_slot(old->hash, capacity);
        while (entries[slot].used) {
            slot = (slot + 1) & (capacity - 1);
        }
        entries[slot] = *old;
    }
    free(packs->entries);
    packs->entries = entries;
    packs->entry_capacity = capacity;
    return true;
}

static XGridTexturePackEntry *tp_find_slot(XGridTexturePacks *packs,
                                           uint64_t hash)
{
    if (packs == NULL || packs->entry_capacity == 0) {
        return NULL;
    }
    size_t slot = tp_hash_slot(hash, packs->entry_capacity);
    size_t start = slot;
    do {
        XGridTexturePackEntry *entry = &packs->entries[slot];
        if (!entry->used) {
            return NULL;
        }
        if (entry->hash == hash) {
            return entry;
        }
        slot = (slot + 1) & (packs->entry_capacity - 1);
    } while (slot != start);
    return NULL;
}

static bool tp_parse_texture_file_name(const char *name, const char *path,
                                       uint64_t *hash)
{
    if (strlen(name) < 5) {
        return false;
    }
    if (!tp_str_ends_with_ci(name, ".png") &&
        !tp_str_ends_with_ci(name, ".dds")) {
        return false;
    }
    size_t stem_len = strlen(name) - 4;
    if (stem_len != 16) {
        return false;
    }
    uint64_t value = 0;
    for (size_t i = 0; i < 16; i++) {
        char ch = name[i];
        unsigned digit;
        if (ch >= '0' && ch <= '9') {
            digit = (unsigned)(ch - '0');
        } else if (ch >= 'a' && ch <= 'f') {
            digit = (unsigned)(ch - 'a' + 10);
        } else if (ch >= 'A' && ch <= 'F') {
            digit = (unsigned)(ch - 'A' + 10);
        } else {
            return false;
        }
        value = (value << 4) | digit;
    }
    *hash = value;
    (void)path;
    return true;
}

static void tp_add_pack_file(XGridTexturePacks *packs, const char *name,
                             const char *path)
{
    uint64_t hash;
    if (!tp_parse_texture_file_name(name, path, &hash)) {
        return;
    }
    if (packs->entry_count >= XGRID_TEXTURE_PACK_MAX_FILES) {
        return;
    }
    if (tp_find_slot(packs, hash) != NULL) {
        return; /* an earlier enabled pack wins */
    }
    if (!tp_entries_reserve(packs, packs->entry_count + 1)) {
        return;
    }
    size_t slot = tp_hash_slot(hash, packs->entry_capacity);
    while (packs->entries[slot].used) {
        slot = (slot + 1) & (packs->entry_capacity - 1);
    }
    char *copy = tp_strdup(path);
    if (copy == NULL) {
        return;
    }
    packs->entries[slot].used = true;
    packs->entries[slot].hash = hash;
    packs->entries[slot].path = copy;
    packs->entry_count++;
}

static void tp_scan_directory(XGridTexturePacks *packs, const char *directory,
                              unsigned depth)
{
    if (depth > XGRID_TEXTURE_PACK_MAX_DEPTH) {
        return;
    }
    DIR *dir = opendir(directory);
    if (dir == NULL) {
        tp_warn(packs, "cannot read '%s': %s", directory, strerror(errno));
        return;
    }
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (strcmp(entry->d_name, ".") == 0 ||
            strcmp(entry->d_name, "..") == 0) {
            continue;
        }
        char path[XGRID_TEXTURE_PACK_PATH_MAX];
        if (!tp_join_path(path, sizeof(path), directory, entry->d_name)) {
            tp_warn(packs, "a path in '%s' is too long", directory);
            continue;
        }
        struct stat st;
        if (stat(path, &st) != 0) {
            continue;
        }
        if (S_ISDIR(st.st_mode)) {
            tp_scan_directory(packs, path, depth + 1);
        } else if (S_ISREG(st.st_mode)) {
            tp_add_pack_file(packs, entry->d_name, path);
        }
    }
    closedir(dir);
}

static void tp_add_source(XGridTexturePacks *packs, const char *path)
{
    if (packs->source_count >= XGRID_TEXTURE_PACK_MAX_PACKS) {
        tp_warn(packs, "more than %u enabled packs; extra entries ignored",
                XGRID_TEXTURE_PACK_MAX_PACKS);
        return;
    }
    char *copy = tp_strdup(path);
    if (copy == NULL) {
        return;
    }
    char **sources = (char **)realloc(
        packs->sources, (packs->source_count + 1) * sizeof(*sources));
    if (sources == NULL) {
        free(copy);
        return;
    }
    packs->sources = sources;
    packs->sources[packs->source_count++] = copy;
}

XGridTexturePacks *xgrid_texture_packs_new(const char *selection_file,
                                           const char *dump_dir)
{
    XGridTexturePacks *packs = (XGridTexturePacks *)calloc(1, sizeof(*packs));
    if (packs == NULL) {
        return NULL;
    }
    if (dump_dir != NULL && dump_dir[0] != '\0') {
        packs->dump_dir = tp_strdup(dump_dir);
        if (packs->dump_dir == NULL) {
            xgrid_texture_packs_free(packs);
            return NULL;
        }
    }

    if (selection_file != NULL && selection_file[0] != '\0') {
        FILE *file = fopen(selection_file, "rb");
        if (file == NULL) {
            tp_warn(packs, "cannot read selection file '%s': %s",
                    selection_file, strerror(errno));
        } else {
            char line[4096];
            size_t before = packs->entry_count;
            while (fgets(line, sizeof(line), file) != NULL) {
                size_t len = strlen(line);
                while (len > 0 &&
                       (line[len - 1] == '\n' || line[len - 1] == '\r' ||
                        line[len - 1] == ' ' || line[len - 1] == '\t')) {
                    line[--len] = '\0';
                }
                char *start = line;
                while (*start == ' ' || *start == '\t') {
                    start++;
                }
                if (*start == '\0' || *start == '#') {
                    continue;
                }
                tp_add_source(packs, start);
                tp_scan_directory(packs, start, 0);
            }
            fclose(file);
            if (packs->entry_count > before || packs->source_count > 0) {
                fprintf(stderr,
                        "xgrid-texture-packs: %zu replacement texture(s) from "
                        "%zu pack(s)\n",
                        packs->entry_count, packs->source_count);
            }
        }
    } else if (packs->dump_dir == NULL) {
        xgrid_texture_packs_free(packs);
        return NULL;
    }

    if (packs->entry_count == 0 && packs->dump_dir == NULL) {
        xgrid_texture_packs_free(packs);
        return NULL;
    }
    return packs;
}

void xgrid_texture_packs_free(XGridTexturePacks *packs)
{
    if (packs == NULL) {
        return;
    }
    for (size_t i = 0; i < packs->entry_capacity; i++) {
        if (!packs->entries[i].used) {
            continue;
        }
        free(packs->entries[i].path);
        xgrid_texture_image_free(packs->entries[i].image);
    }
    free(packs->entries);
    for (size_t i = 0; i < packs->source_count; i++) {
        free(packs->sources[i]);
    }
    free(packs->sources);
    free(packs->dumps);
    free(packs->dump_dir);
    free(packs);
}

static XGridTexturePacks *g_packs;
static bool g_packs_initialized;

XGridTexturePacks *xgrid_texture_packs_global(void)
{
    if (!g_packs_initialized) {
        g_packs_initialized = true;
        const char *selection = getenv("XGRID_TEXTURE_PACKS_FILE");
        const char *dump = getenv("XGRID_TEXTURE_DUMP_DIR");
        if ((selection != NULL && selection[0] != '\0') ||
            (dump != NULL && dump[0] != '\0')) {
            g_packs = xgrid_texture_packs_new(selection, dump);
        }
    }
    return g_packs;
}

void xgrid_texture_packs_global_reset(void)
{
    xgrid_texture_packs_free(g_packs);
    g_packs = NULL;
    g_packs_initialized = false;
}

bool xgrid_texture_packs_active(const XGridTexturePacks *packs)
{
    return packs != NULL &&
           (packs->entry_count > 0 ||
            (packs->dump_dir != NULL && packs->dump_dir[0] != '\0'));
}

const XGridTextureImage *xgrid_texture_packs_find(XGridTexturePacks *packs,
                                                  uint64_t hash)
{
    XGridTexturePackEntry *entry = tp_find_slot(packs, hash);
    if (entry == NULL || entry->failed) {
        return NULL;
    }
    if (entry->image != NULL) {
        return entry->image;
    }
    char why[160] = "";
    XGridTextureImage *image =
        xgrid_texture_image_load(entry->path, why, sizeof(why));
    if (image == NULL) {
        entry->failed = true;
        tp_warn(packs, "%s: %s", entry->path,
                why[0] ? why : "replacement image could not be loaded");
        return NULL;
    }
    entry->image = image;
    if (packs->loaded < 16) {
        char hex[17];
        xgrid_texture_hash_hex(hash, hex);
        fprintf(stderr,
                "xgrid-texture-packs: replacement %s loaded from %s (%ux%u, "
                "%u mip level(s))\n",
                hex, entry->path, image->width, image->height, image->levels);
    } else if (!packs->load_report_capped) {
        packs->load_report_capped = true;
        fprintf(stderr,
                "xgrid-texture-packs: further replacement loads are not "
                "logged\n");
    }
    packs->loaded++;
    return image;
}

static bool tp_mkdir_recursive(const char *path)
{
    char buffer[XGRID_TEXTURE_PACK_PATH_MAX];
    if (path == NULL || path[0] == '\0' || strlen(path) >= sizeof(buffer)) {
        return false;
    }
    snprintf(buffer, sizeof(buffer), "%s", path);
    size_t len = strlen(buffer);
    for (size_t i = 1; i < len; i++) {
        if (buffer[i] == '/' || buffer[i] == '\\') {
            char saved = buffer[i];
            buffer[i] = '\0';
            if (buffer[0] != '\0') {
                (void)XGRID_MKDIR(buffer);
            }
            buffer[i] = saved;
        }
    }
    if (XGRID_MKDIR(buffer) != 0 && errno != EEXIST) {
        struct stat st;
        if (stat(buffer, &st) != 0 || !S_ISDIR(st.st_mode)) {
            return false;
        }
    }
    return true;
}

void xgrid_texture_packs_dump(XGridTexturePacks *packs, uint64_t hash,
                              const uint8_t *rgba, uint32_t width,
                              uint32_t height)
{
    if (packs == NULL || packs->dump_dir == NULL ||
        packs->dump_dir[0] == '\0' || rgba == NULL || width == 0 ||
        height == 0) {
        return;
    }
    if (packs->dump_count >= XGRID_TEXTURE_PACK_MAX_DUMPS) {
        if (!packs->dump_reported) {
            packs->dump_reported = true;
            tp_warn(packs, "texture dump limit of %u images reached",
                    XGRID_TEXTURE_PACK_MAX_DUMPS);
        }
        return;
    }
    if (packs->dump_capacity == 0) {
        packs->dump_capacity = 256;
        packs->dumps = (XGridTextureDumpEntry *)calloc(packs->dump_capacity,
                                                       sizeof(*packs->dumps));
        if (packs->dumps == NULL) {
            packs->dump_capacity = 0;
            return;
        }
    } else if ((packs->dump_count + 1) * 2 > packs->dump_capacity) {
        size_t capacity = packs->dump_capacity * 2;
        if (capacity <= XGRID_TEXTURE_PACK_MAX_DUMPS * 2) {
            XGridTextureDumpEntry *dumps =
                (XGridTextureDumpEntry *)calloc(capacity, sizeof(*dumps));
            if (dumps != NULL) {
                for (size_t i = 0; i < packs->dump_capacity; i++) {
                    if (!packs->dumps[i].used) {
                        continue;
                    }
                    size_t slot = tp_hash_slot(packs->dumps[i].hash, capacity);
                    while (dumps[slot].used) {
                        slot = (slot + 1) & (capacity - 1);
                    }
                    dumps[slot] = packs->dumps[i];
                }
                free(packs->dumps);
                packs->dumps = dumps;
                packs->dump_capacity = capacity;
            }
        }
    }
    if (packs->dump_capacity == 0) {
        return;
    }
    size_t slot = tp_hash_slot(hash, packs->dump_capacity);
    size_t start = slot;
    do {
        if (!packs->dumps[slot].used) {
            break;
        }
        if (packs->dumps[slot].hash == hash) {
            return;
        }
        slot = (slot + 1) & (packs->dump_capacity - 1);
    } while (slot != start);
    if (packs->dumps[slot].used) {
        return;
    }
    packs->dumps[slot].used = true;
    packs->dumps[slot].hash = hash;

    if (!tp_mkdir_recursive(packs->dump_dir)) {
        tp_warn(packs, "cannot create texture dump folder '%s': %s",
                packs->dump_dir, strerror(errno));
        return;
    }
    char hex[17];
    char name[32];
    xgrid_texture_hash_hex(hash, hex);
    snprintf(name, sizeof(name), "%s.png", hex);
    char path[XGRID_TEXTURE_PACK_PATH_MAX];
    if (!tp_join_path(path, sizeof(path), packs->dump_dir, name)) {
        return;
    }
    if (!stbi_write_png(path, (int)width, (int)height, 4, rgba,
                        (int)width * 4)) {
        tp_warn(packs, "cannot write texture dump '%s'", path);
        return;
    }
    packs->dump_count++;
}

size_t xgrid_texture_packs_entry_count(const XGridTexturePacks *packs)
{
    return packs != NULL ? packs->entry_count : 0;
}

size_t xgrid_texture_packs_source_count(const XGridTexturePacks *packs)
{
    return packs != NULL ? packs->source_count : 0;
}
