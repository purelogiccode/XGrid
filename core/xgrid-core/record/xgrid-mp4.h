/*
 * Minimal fragmented-free MP4 writer for x264 H.264 samples.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core writes one AVC video track and, when the recorder supplies it, one
 * PCM S16LE audio track (48 kHz, stereo, QuickTime 'sowt' sample entry).
 * Samples are stored as received by x264 in AVCC form (4-byte NAL lengths).
 * The index is written after the media data, so a live recording only needs
 * one open file and no temporary copy.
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

/** Video sample entry stored by the MP4 writer. */
typedef enum XGridMp4Codec {
    XGRID_MP4_CODEC_H264 = 0,
    XGRID_MP4_CODEC_AV1 = 1,
} XGridMp4Codec;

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
                                      int fps, XGridMp4Codec codec,
                                      const uint8_t *avcc, size_t avcc_size,
                                      char *error, size_t error_size);

/**
 * Appends one encoded AVCC sample to a live writer.
 *
 * @return True on success.
 */
bool xgrid_mp4_writer_add(XGridMp4Writer *writer, const uint8_t *data,
                          size_t size, bool keyframe, char *error,
                          size_t error_size);

/**
 * Appends PCM audio frames (48 kHz, stereo, signed 16-bit little-endian).
 * Call any number of times before closing. The audio track is written after
 * whatever media data is already in the file, so video offsets stay valid.
 *
 * @return True on success.
 */
bool xgrid_mp4_writer_add_audio(XGridMp4Writer *writer,
                                const int16_t *samples, size_t frames,
                                char *error, size_t error_size);

/** Patches the mdat size, writes the moov index and closes the file. */
bool xgrid_mp4_writer_close(XGridMp4Writer *writer, char *error,
                            size_t error_size);

/**
 * Writes a complete MP4 from samples held in memory, with optional PCM audio.
 *
 * @param audio 48 kHz stereo S16LE frames, or NULL for no audio track.
 * @param audio_frames Number of stereo frames in @p audio.
 * @return True on success.
 */
bool xgrid_mp4_write_file(const char *path, int width, int height, int fps,
                          XGridMp4Codec codec, const uint8_t *avcc,
                          size_t avcc_size, const XGridMp4Sample *samples,
                          size_t count, const int16_t *audio,
                          size_t audio_frames, char *error,
                          size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_MP4_H */
