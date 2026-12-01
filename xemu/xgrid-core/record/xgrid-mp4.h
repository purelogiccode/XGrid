/*
 * Minimal fragmented-free MP4 writer for x264 H.264 samples.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core writes a single AVC video track. Samples are stored as received by
 * x264 in AVCC form (4-byte NAL lengths). The index is written after the media
 * data, so a live recording only needs one open file and no temporary copy.
 */

#ifndef XGRID_MP4_H
#define XGRID_MP4_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XGridMp4Writer XGridMp4Writer;

typedef struct XGridMp4Sample {
    const uint8_t *data;
    size_t size;
    bool keyframe;
} XGridMp4Sample;

/**
 * Opens a live MP4 writer and writes the ftyp box plus an mdat placeholder.
 *
 * @param path Destination file.
 * @param width Picture width in pixels.
 * @param height Picture height in pixels.
 * @param fps Constant frame rate.
 * @param avcc AVCDecoderConfigurationRecord payload from x264.
 * @param avcc_size Size of @p avcc.
 * @param error Receives a message on failure.
 * @param error_size Size of @p error.
 * @return The writer, or NULL on failure.
 */
XGridMp4Writer *xgrid_mp4_writer_open(const char *path, int width, int height,
                                      int fps, const uint8_t *avcc,
                                      size_t avcc_size, char *error,
                                      size_t error_size);

/**
 * Appends one encoded AVCC sample to a live writer.
 *
 * @return True on success.
 */
bool xgrid_mp4_writer_add(XGridMp4Writer *writer, const uint8_t *data,
                          size_t size, bool keyframe, char *error,
                          size_t error_size);

/** Patches the mdat size, writes the moov index and closes the file. */
bool xgrid_mp4_writer_close(XGridMp4Writer *writer, char *error,
                            size_t error_size);

/**
 * Writes a complete MP4 from samples held in memory.
 *
 * @return True on success.
 */
bool xgrid_mp4_write_file(const char *path, int width, int height, int fps,
                          const uint8_t *avcc, size_t avcc_size,
                          const XGridMp4Sample *samples, size_t count,
                          char *error, size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MP4_H */
