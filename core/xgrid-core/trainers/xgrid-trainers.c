/*
 * XGrid Xbox console trainer support (.etm and .xbtf files).
 *
 * The file layout follows the console scene's trainers as XBMC4Xbox reads
 * them: offsets 0x0A (option states), 0x0E (text table), 0x12 (title ids) and
 * 0x16 (entry point; .xbtf files add a helper table at 0x16 and their entry at
 * 0x1A after unscrambling). The implementation here is independent; the guest
 * helper routines are the GPL-2.0-or-later XBMC4Xbox bytes.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <glib/gstdio.h>

#include "xgrid-trainers.h"
#include "xgrid-trainer-helpers.h"

#define XGRID_TRAINER_HEADER_BYTES 0x1Eu
#define XGRID_TRAINER_BLOCK_HEADER 8u
#define XGRID_TRAINER_STUB_BYTES 33u
#define XGRID_TRAINER_MAX_XBE (64u * 1024u * 1024u)
#define XGRID_TRAINER_SECTION_PAGE 0x1000u

#define XGRID_XBE_OFFSET_BASE 0x104u
#define XGRID_XBE_OFFSET_HEADERS_SIZE 0x108u
#define XGRID_XBE_OFFSET_IMAGE_SIZE 0x10Cu
#define XGRID_XBE_OFFSET_SECTION_TABLE 0x120u
#define XGRID_XBE_OFFSET_ENTRY 0x128u
#define XGRID_XBE_OFFSET_SECTION_COUNT 0x11Cu
#define XGRID_XBE_SECTION_HEADER_SIZE 0x38u
#define XGRID_XBE_SECTION_FLAGS 0x00u
#define XGRID_XBE_SECTION_VA 0x04u
#define XGRID_XBE_SECTION_VSIZE 0x08u
#define XGRID_XBE_SECTION_RAW_OFFSET 0x0Cu
#define XGRID_XBE_SECTION_RAW_SIZE 0x10u
#define XGRID_XBE_ENTRY_KEY_RETAIL 0xA8FC57ABu
#define XGRID_XBE_ENTRY_KEY_DEBUG 0x94859D4Bu
#define XGRID_XBE_SECTION_WRITABLE 0x01u
#define XGRID_XBE_SECTION_PRELOAD 0x02u
#define XGRID_XBE_SECTION_EXECUTABLE 0x04u
#define XGRID_TRAINER_KERNEL_STORE 0x8000000Cu

static uint32_t trainer_rd32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static void trainer_wr32(uint8_t *p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

static void trainer_set_error(char *why, size_t why_size, const char *message)
{
    if (why != NULL && why_size > 0) {
        snprintf(why, why_size, "%s", message);
    }
}

static size_t trainer_strnlen(const uint8_t *p, size_t limit)
{
    size_t i = 0;

    while (i < limit && p[i] != 0) {
        i++;
    }
    return i;
}

/* An .xbtf is scrambled with the loader's key and subtrahend. */
static void trainer_unscramble(uint8_t *bytes, uint32_t size)
{
    const uint8_t seed = (uint8_t)(bytes[0x27] + bytes[0x2F] + bytes[0x37]);
    trainer_wr32(bytes, trainer_rd32(bytes) ^ (uint32_t)seed * 0xFFFFFFu);
    const uint8_t key = bytes[0];
    uint32_t sub = 0;

    for (uint32_t i = 4, left = size - 4; left != 0; i++, left--) {
        bytes[i] ^= key;
        bytes[i] = (uint8_t)(bytes[i] - (uint8_t)sub);
        sub += 3 + left;
    }
}

static bool trainer_text_at(const XGridTrainer *trainer, uint32_t offset,
                            char *out, size_t out_size)
{
    if (offset >= trainer->size || out_size == 0) {
        return false;
    }
    size_t i = 0;
    for (; i + 1 < out_size && offset + i < trainer->size &&
           trainer->data[offset + i] != 0;
         i++) {
        out[i] = (char)trainer->data[offset + i];
    }
    out[i] = '\0';
    return true;
}

bool xgrid_trainer_load_bytes(const uint8_t *file, size_t length, bool xbtf,
                              XGridTrainer *trainer)
{
    if (trainer == NULL || file == NULL || length < 0x40 ||
        length > XGRID_TRAINER_MAX_FILE_BYTES) {
        return false;
    }
    memset(trainer, 0, sizeof(*trainer));
    trainer->raw = g_try_malloc(length + 1);
    if (trainer->raw == NULL) {
        return false;
    }
    memcpy(trainer->raw, file, length);
    trainer->raw[length] = 0;
    trainer->xbtf = xbtf;
    trainer->data = trainer->raw;
    trainer->size = (uint32_t)length;

    if (xbtf) {
        trainer_unscramble(trainer->raw, (uint32_t)length);
        const size_t key_length = trainer_strnlen(trainer->raw + 4, length - 4);
        if (key_length < 7 || trainer->raw[4 + 6] != '-' ||
            4 + key_length + 1 >= length) {
            xgrid_trainer_free(trainer);
            return false;
        }
        const size_t text_offset = 4 + key_length + 1;
        const size_t text_length =
            trainer_strnlen(trainer->raw + text_offset, length - text_offset);
        const size_t data_offset = text_offset + text_length + 1;
        if (data_offset > length ||
            length - data_offset < XGRID_TRAINER_HEADER_BYTES) {
            xgrid_trainer_free(trainer);
            return false;
        }
        trainer->data = trainer->raw + data_offset;
        trainer->size = (uint32_t)(length - data_offset);
    }

    if (trainer->size < XGRID_TRAINER_HEADER_BYTES) {
        xgrid_trainer_free(trainer);
        return false;
    }

    const uint32_t texts = trainer_rd32(trainer->data + 0x0E);
    const uint32_t ids = trainer_rd32(trainer->data + 0x12);
    trainer->opts_off = trainer_rd32(trainer->data + 0x0A);
    if (texts > trainer->size || trainer->opts_off >= texts ||
        trainer->opts_off >= trainer->size || ids > trainer->size - 12) {
        xgrid_trainer_free(trainer);
        return false;
    }
    for (int i = 0; i < 3; i++) {
        trainer->title_ids[i] = trainer_rd32(trainer->data + ids + 4 * i);
    }

    const uint32_t max_texts = texts - trainer->opts_off + 2;
    for (uint32_t i = 0; i < max_texts && texts + 4 * i + 4 <= trainer->size;
         i++) {
        const uint32_t offset = trainer_rd32(trainer->data + texts + 4 * i);
        if (offset == 0) {
            break;
        }
        char text[88];
        if (!trainer_text_at(trainer, offset, text, sizeof(text))) {
            xgrid_trainer_free(trainer);
            return false;
        }
        if (i == 0) {
            snprintf(trainer->name, sizeof(trainer->name), "%s", text);
        } else if (i >= 2 && trainer->nopts < XGRID_TRAINER_MAX_OPTS) {
            snprintf(trainer->labels[trainer->nopts],
                     sizeof(trainer->labels[0]), "%s", text);
            trainer->nopts++;
        }
    }

    const uint32_t entry_a = trainer_rd32(trainer->data + 0x1A);
    const uint32_t entry_b = trainer_rd32(trainer->data + 0x16);
    if (xbtf && entry_a != 0) {
        trainer->entry_off = entry_a;
        trainer->helper_table_off = entry_b;
    } else {
        trainer->entry_off = entry_b;
        trainer->helper_table_off = 0;
    }
    if (trainer->entry_off >= trainer->size) {
        xgrid_trainer_free(trainer);
        return false;
    }
    return true;
}

bool xgrid_trainer_load(const char *path, XGridTrainer *trainer)
{
    if (path == NULL || trainer == NULL) {
        return false;
    }
    GStatBuf st;
    if (g_file_test(path, G_FILE_TEST_IS_SYMLINK) || g_stat(path, &st) != 0 ||
        !S_ISREG(st.st_mode) || st.st_size < 0x40 ||
        (uint64_t)st.st_size > XGRID_TRAINER_MAX_FILE_BYTES) {
        return false;
    }
    gchar *contents = NULL;
    gsize length = 0;
    if (!g_file_get_contents(path, &contents, &length, NULL)) {
        return false;
    }
    size_t name_length = strlen(path);
    bool xbtf = name_length > 5 &&
                g_ascii_strcasecmp(path + name_length - 5, ".xbtf") == 0;
    bool ok = xgrid_trainer_load_bytes((const uint8_t *)contents, length, xbtf,
                                       trainer);
    g_free(contents);
    return ok;
}

void xgrid_trainer_free(XGridTrainer *trainer)
{
    if (trainer != NULL) {
        g_free(trainer->raw);
        memset(trainer, 0, sizeof(*trainer));
    }
}

bool xgrid_trainer_for_title(const XGridTrainer *trainer, uint32_t title_id)
{
    if (trainer == NULL || title_id == 0) {
        return false;
    }
    for (int i = 0; i < 3; i++) {
        if (trainer->title_ids[i] == title_id) {
            return true;
        }
    }
    return false;
}

XGridTrainerSelection *xgrid_trainer_selections_load(const char *path,
                                                     size_t *count)
{
    if (count != NULL) {
        *count = 0;
    }
    if (path == NULL || path[0] == '\0') {
        return NULL;
    }
    gchar *contents = NULL;
    gsize length = 0;
    if (!g_file_get_contents(path, &contents, &length, NULL)) {
        return NULL;
    }

    XGridTrainerSelection *items =
        g_new0(XGridTrainerSelection, XGRID_TRAINER_MAX_SELECTIONS);
    size_t used = 0;
    const char *cursor = contents;
    const char *end = contents + length;
    while (cursor < end && used < XGRID_TRAINER_MAX_SELECTIONS) {
        const char *newline = memchr(cursor, '\n', (size_t)(end - cursor));
        const char *line_end = newline != NULL ? newline : end;
        size_t line_length = (size_t)(line_end - cursor);
        if (line_length > 0 && cursor[line_length - 1] == '\r') {
            line_length--;
        }
        line_end = cursor + line_length;
        if (line_length > 0) {
            const char *bar = NULL;
            for (size_t i = line_length; i > 0; i--) {
                if (cursor[i - 1] == '|') {
                    bar = cursor + i - 1;
                    break;
                }
            }
            if (bar != NULL && bar > cursor) {
                size_t path_length = (size_t)(bar - cursor);
                size_t states_length = (size_t)(line_end - bar - 1);
                bool states_ok = states_length > 0;
                for (size_t i = 0; i < states_length; i++) {
                    char c = bar[1 + i];
                    if (c != '0' && c != '1') {
                        states_ok = false;
                        break;
                    }
                }
                if (states_ok) {
                    items[used].path = g_strndup(cursor, path_length);
                    items[used].states = g_strndup(bar + 1, states_length);
                    used++;
                }
            }
        }
        cursor = newline != NULL ? newline + 1 : end;
    }
    g_free(contents);
    if (used == 0) {
        g_free(items);
        if (count != NULL) {
            *count = 0;
        }
        return NULL;
    }
    if (count != NULL) {
        *count = used;
    }
    return items;
}

void xgrid_trainer_selections_free(XGridTrainerSelection *selections,
                                   size_t count)
{
    if (selections == NULL) {
        return;
    }
    for (size_t i = 0; i < count; i++) {
        g_free(selections[i].path);
        g_free(selections[i].states);
    }
    g_free(selections);
}

typedef struct XGridTrainerBlock {
    XGridTrainer trainer;
    char *path;
    uint32_t block_va;
    uint32_t block_size;
    uint32_t helpers_size;
    bool place_helpers;
} XGridTrainerBlock;

static void trainer_write_stub(uint8_t *out, uint32_t block_va,
                               uint32_t base_va, uint32_t trainer_entry_va,
                               uint32_t next_entry)
{
    size_t n = 0;
    out[n++] = 0xC7;
    out[n++] = 0x05;
    out[n++] = 0x0C;
    out[n++] = 0x00;
    out[n++] = 0x00;
    out[n++] = 0x80;
    trainer_wr32(out + n, block_va);
    n += 4;
    out[n++] = 0x60;
    out[n++] = 0xBA;
    trainer_wr32(out + n, base_va);
    n += 4;
    out[n++] = 0x8B;
    out[n++] = 0xEA;
    out[n++] = 0xB9;
    trainer_wr32(out + n, trainer_entry_va);
    n += 4;
    out[n++] = 0xFF;
    out[n++] = 0xD1;
    out[n++] = 0x61;
    out[n++] = 0xB8;
    trainer_wr32(out + n, next_entry);
    n += 4;
    out[n++] = 0xFF;
    out[n++] = 0xE0;
    g_assert_cmpuint(n, ==, XGRID_TRAINER_STUB_BYTES);
}

static uint32_t trainer_helpers_size(bool place_helpers)
{
    if (!place_helpers) {
        return 0;
    }
    return sizeof(xgrid_trainer_toy_smbus) + sizeof(xgrid_trainer_toy_patch) +
           sizeof(xgrid_trainer_toy_hook) + sizeof(xgrid_trainer_toy_igk) +
           sizeof(xgrid_trainer_toy_hook_igk) + 1u + 3u;
}

static void trainer_copy_helper(uint8_t **cursor, uint8_t *block,
                                uint32_t block_va, const uint8_t *bytes,
                                size_t length, uint32_t *va_out)
{
    uint32_t va = block_va + (uint32_t)(*cursor - block);
    memcpy(*cursor, bytes, length);
    *cursor += length;
    if (va_out != NULL) {
        *va_out = va;
    }
}

static void trainer_build_block(XGridTrainerBlock *item, uint8_t *block,
                                uint32_t next_entry)
{
    const uint32_t block_va = item->block_va;
    const uint32_t base_va = block_va + XGRID_TRAINER_BLOCK_HEADER;
    memset(block, 0xFF, item->block_size);
    block[0] = 0x60;
    block[1] = 0xBA;
    trainer_wr32(block + 2, base_va);
    memcpy(block + XGRID_TRAINER_BLOCK_HEADER, item->trainer.data,
           item->trainer.size);
    uint8_t *payload = block + XGRID_TRAINER_BLOCK_HEADER;
    uint8_t *cursor = payload + item->trainer.size;
    if (item->place_helpers) {
        const uint32_t table_off = item->trainer.helper_table_off;
        uint32_t smbus_va = 0, patch_va = 0, hook_va = 0, igk_va = 0;
        uint32_t hook_igk_va = 0, clear_va = 0, write_va = 0;
        trainer_copy_helper(&cursor, block, block_va, xgrid_trainer_toy_smbus,
                            sizeof(xgrid_trainer_toy_smbus), &smbus_va);
        trainer_copy_helper(&cursor, block, block_va, xgrid_trainer_toy_patch,
                            sizeof(xgrid_trainer_toy_patch), &patch_va);
        trainer_copy_helper(&cursor, block, block_va, xgrid_trainer_toy_hook,
                            sizeof(xgrid_trainer_toy_hook), &hook_va);
        trainer_copy_helper(&cursor, block, block_va, xgrid_trainer_toy_igk,
                            sizeof(xgrid_trainer_toy_igk), &igk_va);
        uint8_t *hook_igk_host = cursor;
        trainer_copy_helper(&cursor, block, block_va,
                            xgrid_trainer_toy_hook_igk,
                            sizeof(xgrid_trainer_toy_hook_igk), &hook_igk_va);
        trainer_wr32(hook_igk_host + 5, igk_va);
        static const uint8_t lcd_clear[] = { 0xC3 };
        static const uint8_t lcd_write[] = { 0xC2, 0x08, 0x00 };
        trainer_copy_helper(&cursor, block, block_va, lcd_clear,
                            sizeof(lcd_clear), &clear_va);
        trainer_copy_helper(&cursor, block, block_va, lcd_write,
                            sizeof(lcd_write), &write_va);
        uint8_t *table = payload + table_off;
        const uint32_t fill[6] = { smbus_va,    patch_va, hook_va,
                                   hook_igk_va, clear_va, write_va };
        for (int i = 0; i < 6; i++) {
            if (trainer_rd32(table + 4 * i) == 0) {
                trainer_wr32(table + 4 * i, fill[i]);
            }
        }
    }

    uint32_t entry_va = base_va + item->trainer.entry_off;
    trainer_write_stub(cursor, block_va, base_va, entry_va, next_entry);
}

static void trainer_apply_states(XGridTrainerBlock *item, const char *states)
{
    if (states == NULL) {
        return;
    }
    const size_t length = strlen(states);
    uint8_t *payload = item->trainer.data;
    for (int i = 0; i < item->trainer.nopts; i++) {
        if ((uint64_t)item->trainer.opts_off + (uint32_t)i >=
            item->trainer.size) {
            break;
        }
        if ((size_t)i < length && (states[i] == '0' || states[i] == '1')) {
            payload[item->trainer.opts_off + (uint32_t)i] =
                states[i] == '1' ? 1 : 0;
        }
    }
}

static uint32_t trainer_count_enabled(const XGridTrainer *trainer)
{
    uint32_t on = 0;

    for (int i = 0; i < trainer->nopts; i++) {
        if ((uint64_t)trainer->opts_off + (uint32_t)i < trainer->size &&
            trainer->data[trainer->opts_off + (uint32_t)i] != 0) {
            on++;
        }
    }
    return on;
}

static uint32_t trainer_align_up(uint32_t value, uint32_t alignment)
{
    return (value + alignment - 1u) & ~(alignment - 1u);
}

bool xgrid_trainers_inject_xbe(uint8_t **xbe, size_t *xbe_len,
                               uint32_t title_id,
                               const XGridTrainerSelection *selections,
                               size_t selection_count, size_t *injected_count,
                               char *why, size_t why_size)
{
    if (injected_count != NULL) {
        *injected_count = 0;
    }
    if (xbe == NULL || xbe_len == NULL || *xbe == NULL) {
        trainer_set_error(why, why_size, "no executable image");
        return false;
    }
    if (selections == NULL || selection_count == 0) {
        return true;
    }
    if (*xbe_len < XGRID_TRAINER_HEADER_BYTES || memcmp(*xbe, "XBEH", 4) != 0) {
        trainer_set_error(why, why_size,
                          "the executable is not a readable XBE image");
        return false;
    }

    const uint32_t base = trainer_rd32(*xbe + XGRID_XBE_OFFSET_BASE);
    const uint32_t headers_size =
        trainer_rd32(*xbe + XGRID_XBE_OFFSET_HEADERS_SIZE);
    const uint32_t image_size =
        trainer_rd32(*xbe + XGRID_XBE_OFFSET_IMAGE_SIZE);
    const uint32_t section_count =
        trainer_rd32(*xbe + XGRID_XBE_OFFSET_SECTION_COUNT);
    const uint32_t table_va =
        trainer_rd32(*xbe + XGRID_XBE_OFFSET_SECTION_TABLE);
    const uint32_t encoded_entry = trainer_rd32(*xbe + XGRID_XBE_OFFSET_ENTRY);
    if (base == 0 || headers_size < XGRID_TRAINER_HEADER_BYTES ||
        headers_size > *xbe_len || image_size == 0 || section_count == 0 ||
        section_count > 1024 || table_va < base) {
        trainer_set_error(why, why_size,
                          "the executable's XBE header is invalid");
        return false;
    }
    const uint64_t table_offset = (uint64_t)table_va - base;
    if (table_offset > headers_size ||
        (uint64_t)section_count * XGRID_XBE_SECTION_HEADER_SIZE >
            headers_size - table_offset ||
        table_offset + (uint64_t)section_count * XGRID_XBE_SECTION_HEADER_SIZE >
            *xbe_len) {
        trainer_set_error(why, why_size,
                          "the executable's section table is invalid");
        return false;
    }

    const uint64_t image_end = (uint64_t)base + image_size;
    uint32_t entry_key = 0;
    uint32_t original_entry = 0;
    const uint32_t retail_entry = encoded_entry ^ XGRID_XBE_ENTRY_KEY_RETAIL;
    const uint32_t debug_entry = encoded_entry ^ XGRID_XBE_ENTRY_KEY_DEBUG;
    if (retail_entry >= base && retail_entry < image_end) {
        entry_key = XGRID_XBE_ENTRY_KEY_RETAIL;
        original_entry = retail_entry;
    } else if (debug_entry >= base && debug_entry < image_end) {
        entry_key = XGRID_XBE_ENTRY_KEY_DEBUG;
        original_entry = debug_entry;
    } else {
        trainer_set_error(why, why_size,
                          "the executable's entry point is invalid");
        return false;
    }

    uint32_t target_index = 0;
    uint64_t best_end = 0;
    for (uint32_t i = 0; i < section_count; i++) {
        const uint8_t *section = *xbe + (size_t)table_offset +
                                 (size_t)i * XGRID_XBE_SECTION_HEADER_SIZE;
        const uint64_t end =
            (uint64_t)trainer_rd32(section + XGRID_XBE_SECTION_VA) +
            trainer_rd32(section + XGRID_XBE_SECTION_VSIZE);
        if (i == 0 || end >= best_end) {
            best_end = end;
            target_index = i;
        }
    }
    uint8_t *target = *xbe + (size_t)table_offset +
                      (size_t)target_index * XGRID_XBE_SECTION_HEADER_SIZE;
    const uint32_t section_flags =
        trainer_rd32(target + XGRID_XBE_SECTION_FLAGS);
    const uint32_t section_va = trainer_rd32(target + XGRID_XBE_SECTION_VA);
    const uint32_t section_vsize =
        trainer_rd32(target + XGRID_XBE_SECTION_VSIZE);
    const uint32_t section_raw_off =
        trainer_rd32(target + XGRID_XBE_SECTION_RAW_OFFSET);
    const uint32_t section_raw_size =
        trainer_rd32(target + XGRID_XBE_SECTION_RAW_SIZE);
    if (section_va < base ||
        (uint64_t)section_va + section_vsize > 0x80000000u ||
        (uint64_t)section_raw_off + section_raw_size > *xbe_len ||
        section_raw_size > XGRID_TRAINER_MAX_XBE) {
        trainer_set_error(why, why_size,
                          "the executable's target section is invalid");
        return false;
    }

    XGridTrainerBlock blocks[XGRID_TRAINER_MAX_SELECTIONS];
    memset(blocks, 0, sizeof(blocks));
    size_t block_count = 0;
    const size_t limit =
        MIN(selection_count, (size_t)XGRID_TRAINER_MAX_SELECTIONS);
    for (size_t i = 0; i < limit; i++) {
        const XGridTrainerSelection *selection = &selections[i];
        if (selection->path == NULL || selection->path[0] == '\0' ||
            strchr(selection->path, '\n') != NULL) {
            continue;
        }
        XGridTrainer trainer;
        if (!xgrid_trainer_load(selection->path, &trainer)) {
            fprintf(stderr, "xgrid-trainers: %s: cannot read trainer\n",
                    selection->path);
            continue;
        }
        if (!xgrid_trainer_for_title(&trainer, title_id)) {
            fprintf(stderr,
                    "xgrid-trainers: %s: made for titles %08X %08X %08X, "
                    "not %08X, skipped\n",
                    selection->path, trainer.title_ids[0], trainer.title_ids[1],
                    trainer.title_ids[2], title_id);
            xgrid_trainer_free(&trainer);
            continue;
        }
        XGridTrainerBlock *item = &blocks[block_count++];
        item->trainer = trainer;
        item->path = g_strdup(selection->path);
        trainer_apply_states(item, selection->states);
        item->place_helpers = trainer.xbtf && trainer.helper_table_off != 0 &&
                              trainer.helper_table_off + 24 <= trainer.size;
        item->helpers_size = trainer_helpers_size(item->place_helpers);
        item->block_size = XGRID_TRAINER_BLOCK_HEADER + trainer.size +
                           item->helpers_size + XGRID_TRAINER_STUB_BYTES;
        if (item->block_size < XGRID_TRAINER_BLOCK_HEADER + trainer.size) {
            fprintf(stderr, "xgrid-trainers: %s: trainer is too large\n",
                    selection->path);
            xgrid_trainer_free(&item->trainer);
            g_free(item->path);
            block_count--;
            continue;
        }
    }

    if (block_count == 0) {
        return true;
    }

    uint64_t total_blocks = 0;
    for (size_t i = 0; i < block_count; i++) {
        total_blocks += blocks[i].block_size;
    }
    if (section_raw_size + total_blocks > XGRID_TRAINER_MAX_XBE ||
        (uint64_t)section_va + section_raw_size + total_blocks >= 0x80000000u) {
        trainer_set_error(why, why_size, "the trainer does not fit the image");
        goto fail;
    }

    uint64_t cursor_off = 0;
    for (size_t i = block_count; i > 0; i--) {
        XGridTrainerBlock *item = &blocks[i - 1];
        item->block_va = section_va + section_raw_size + (uint32_t)cursor_off;
        cursor_off += item->block_size;
    }

    uint8_t *block_data = g_try_malloc((size_t)total_blocks);
    if (block_data == NULL) {
        trainer_set_error(why, why_size, "out of memory");
        goto fail;
    }
    uint32_t chain_next = original_entry;
    uint32_t final_entry = original_entry;
    uint64_t block_pos = 0;
    for (size_t i = block_count; i > 0; i--) {
        XGridTrainerBlock *item = &blocks[i - 1];
        uint8_t *host_block = block_data + (size_t)block_pos;
        trainer_build_block(item, host_block, chain_next);
        chain_next = item->block_va + XGRID_TRAINER_BLOCK_HEADER +
                     item->trainer.size + item->helpers_size;
        final_entry = chain_next;
        fprintf(stderr,
                "xgrid-trainers: %s (%s), %u of %d options on, at %08x\n",
                item->path, item->trainer.name,
                trainer_count_enabled(&item->trainer), item->trainer.nopts,
                item->block_va + XGRID_TRAINER_BLOCK_HEADER);
        block_pos += item->block_size;
    }

    const uint32_t new_vsize =
        MAX(section_vsize,
            trainer_align_up(section_raw_size + (uint32_t)total_blocks,
                             XGRID_TRAINER_SECTION_PAGE));
    const uint64_t new_end_rel = (uint64_t)section_va + new_vsize - base;
    if (new_end_rel > UINT32_MAX) {
        g_free(block_data);
        trainer_set_error(why, why_size, "the extended image is too large");
        goto fail;
    }
    const uint64_t append_off = ((uint64_t)*xbe_len + 0xFFFu) & ~0xFFFull;
    const uint64_t new_length = append_off + section_raw_size + total_blocks;
    if (new_length > XGRID_TRAINER_MAX_XBE) {
        g_free(block_data);
        trainer_set_error(why, why_size,
                          "the extended executable is too large");
        goto fail;
    }
    uint8_t *out = g_try_malloc0((size_t)new_length);
    if (out == NULL) {
        g_free(block_data);
        trainer_set_error(why, why_size, "out of memory");
        goto fail;
    }
    memcpy(out, *xbe, *xbe_len);
    if (section_raw_size > 0) {
        memcpy(out + append_off, *xbe + section_raw_off, section_raw_size);
    }
    memcpy(out + append_off + section_raw_size, block_data,
           (size_t)total_blocks);
    g_free(block_data);

    uint8_t *new_section = out + (size_t)table_offset +
                           (size_t)target_index * XGRID_XBE_SECTION_HEADER_SIZE;
    trainer_wr32(new_section + XGRID_XBE_SECTION_FLAGS,
                 section_flags | XGRID_XBE_SECTION_WRITABLE |
                     XGRID_XBE_SECTION_PRELOAD | XGRID_XBE_SECTION_EXECUTABLE);
    trainer_wr32(new_section + XGRID_XBE_SECTION_VSIZE, new_vsize);
    trainer_wr32(new_section + XGRID_XBE_SECTION_RAW_OFFSET,
                 (uint32_t)append_off);
    trainer_wr32(new_section + XGRID_XBE_SECTION_RAW_SIZE,
                 section_raw_size + (uint32_t)total_blocks);
    if (new_end_rel > image_size) {
        trainer_wr32(out + XGRID_XBE_OFFSET_IMAGE_SIZE, (uint32_t)new_end_rel);
    }
    trainer_wr32(out + XGRID_XBE_OFFSET_ENTRY, final_entry ^ entry_key);

    for (size_t i = 0; i < block_count; i++) {
        xgrid_trainer_free(&blocks[i].trainer);
        g_free(blocks[i].path);
    }
    g_free(*xbe);
    *xbe = out;
    *xbe_len = (size_t)new_length;
    if (injected_count != NULL) {
        *injected_count = block_count;
    }
    return true;

fail:
    for (size_t i = 0; i < block_count; i++) {
        xgrid_trainer_free(&blocks[i].trainer);
        g_free(blocks[i].path);
    }
    return false;
}
