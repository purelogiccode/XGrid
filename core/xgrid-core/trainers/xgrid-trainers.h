/*
 * XGrid Xbox console trainer support (.etm and .xbtf files).
 *
 * The format is the one EvolutionX, XBMC4Xbox and the Xored launcher used:
 * guest x86 code for up to three title ids with an option list, run once
 * before the game's entry point. This module parses the file and injects the
 * selected options into an XBE image as a new mapped region reached through a
 * start stub. The helper routines .xbtf files call are copied from the
 * GPL-2.0-or-later XBMC4Xbox trainer loader (see xgrid-trainer-helpers.h).
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef XGRID_TRAINERS_H
#define XGRID_TRAINERS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XGRID_TRAINER_MAX_OPTS 100
#define XGRID_TRAINER_MAX_SELECTIONS 8
#define XGRID_TRAINER_MAX_FILE_BYTES (1024u * 1024u)

typedef struct XGridTrainer {
    /* The file's bytes, with an .xbtf unscrambled. */
    uint8_t *raw;
    /* The trainer body (an .xbtf's past its key and scroller text). */
    uint8_t *data;
    uint32_t size;
    bool xbtf;
    uint32_t opts_off;
    int nopts;
    char name[88];
    char labels[XGRID_TRAINER_MAX_OPTS][88];
    uint32_t title_ids[3];
    uint32_t entry_off;
    /* An .xbtf's helper pointer table, or 0 when it has none. */
    uint32_t helper_table_off;
} XGridTrainer;

/* One trainer selection read from the shell's launch file. */
typedef struct XGridTrainerSelection {
    char *path;
    char *states;
} XGridTrainerSelection;

/* Reads and validates a trainer file from disk or memory. */
bool xgrid_trainer_load(const char *path, XGridTrainer *trainer);
bool xgrid_trainer_load_bytes(const uint8_t *file, size_t length, bool xbtf,
                              XGridTrainer *trainer);
void xgrid_trainer_free(XGridTrainer *trainer);

/* True when one of the trainer's title ids matches @p title_id. */
bool xgrid_trainer_for_title(const XGridTrainer *trainer, uint32_t title_id);

/*
 * Reads the shell's text selection file. Each line is
 * "<absolute path>|<states>" where states is a string of 0 and 1 characters
 * (one per option). Missing or unreadable files return NULL with *count 0.
 */
XGridTrainerSelection *xgrid_trainer_selections_load(const char *path,
                                                     size_t *count);
void xgrid_trainer_selections_free(XGridTrainerSelection *selections,
                                   size_t count);

/*
 * Injects every selected trainer that targets @p title_id into the XBE
 * buffer. On success with *injected_count > 0, *xbe and *xbe_len are replaced
 * by a new buffer; otherwise the input is unchanged. Returns false with a
 * readable @p why when the XBE cannot accept the requested injection.
 */
bool xgrid_trainers_inject_xbe(uint8_t **xbe, size_t *xbe_len,
                               uint32_t title_id,
                               const XGridTrainerSelection *selections,
                               size_t selection_count, size_t *injected_count,
                               char *why, size_t why_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_TRAINERS_H */
