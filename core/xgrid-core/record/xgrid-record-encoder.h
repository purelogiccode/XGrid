/*
 * XGrid core-side video encoder backends.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The MP4 recorder talks to this interface instead of a specific codec
 * library. A runtime probe selects a hardware encoder when one is usable on
 * the current driver and falls back to x264. Every backend converts its
 * bitstream to the ISO BMFF form stored by the MP4 writer.
 */

#ifndef XGRID_RECORD_ENCODER_H
#define XGRID_RECORD_ENCODER_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Codec carried by the MP4 video track. */
typedef enum XGridVideoCodec {
    XGRID_VIDEO_CODEC_H264 = 0,
    XGRID_VIDEO_CODEC_AV1 = 1,
} XGridVideoCodec;

/** Requested encoder selection for a recording. */
typedef enum XGridRecordEncoderPreference {
    XGRID_RECORD_ENCODER_AUTO = 0,
    XGRID_RECORD_ENCODER_HARDWARE,
    XGRID_RECORD_ENCODER_SOFTWARE,
    XGRID_RECORD_ENCODER_NVENC,
    XGRID_RECORD_ENCODER_AMF,
    XGRID_RECORD_ENCODER_QSV,
    XGRID_RECORD_ENCODER_VIDEOTOOLBOX,
    XGRID_RECORD_ENCODER_AV1,
} XGridRecordEncoderPreference;

/** Receives one encoded sample. The buffer is only valid during the call. */
typedef bool (*XGridVideoEncoderOutput)(void *opaque, const uint8_t *data,
                                        size_t size, bool keyframe, char *error,
                                        size_t error_size);

typedef struct XGridVideoEncoderInfo {
    const char *name;
    const char *codec_name;
    XGridVideoCodec codec;
    bool hardware;
} XGridVideoEncoderInfo;

typedef struct XGridVideoEncoderOps {
    bool (*encode)(void *impl, const uint8_t *rgb, int source_width, int width,
                   int height, XGridVideoEncoderOutput output, void *opaque,
                   char *error, size_t error_size);
    bool (*flush)(void *impl, XGridVideoEncoderOutput output, void *opaque,
                  char *error, size_t error_size);
    void (*request_keyframe)(void *impl);
    const uint8_t *(*extradata)(void *impl, size_t *size);
    void (*close)(void *impl);
} XGridVideoEncoderOps;

typedef struct XGridVideoEncoder {
    const XGridVideoEncoderOps *ops;
    void *impl;
    XGridVideoEncoderInfo info;
} XGridVideoEncoder;

/** Parses a control-line encoder name, returning false when unknown. */
bool xgrid_record_encoder_parse(const char *name,
                                XGridRecordEncoderPreference *preference);

/** Returns the stable control-line name of a preference. */
const char *
xgrid_record_encoder_preference_name(XGridRecordEncoderPreference preference);

/** Opens the best available backend for the preference. */
XGridVideoEncoder *
xgrid_video_encoder_open(int width, int height, int fps, int quality,
                         XGridRecordEncoderPreference preference, char *error,
                         size_t error_size);

bool xgrid_video_encoder_encode(XGridVideoEncoder *encoder, const uint8_t *rgb,
                                int source_width, int width, int height,
                                XGridVideoEncoderOutput output, void *opaque,
                                char *error, size_t error_size);

bool xgrid_video_encoder_flush(XGridVideoEncoder *encoder,
                               XGridVideoEncoderOutput output, void *opaque,
                               char *error, size_t error_size);

void xgrid_video_encoder_request_keyframe(XGridVideoEncoder *encoder);

const uint8_t *xgrid_video_encoder_extradata(XGridVideoEncoder *encoder,
                                             size_t *size);

void xgrid_video_encoder_close(XGridVideoEncoder *encoder);

/* Common RGB conversion used by the software and hardware backends. */
void xgrid_rgb_to_i420(const uint8_t *rgb, int source_width, int width,
                       int height, uint8_t *y, int y_stride, uint8_t *u,
                       int u_stride, uint8_t *v, int v_stride);

void xgrid_rgb_to_nv12(const uint8_t *rgb, int source_width, int width,
                       int height, uint8_t *dst, int stride);

/* Converts to separate NV12 luma and interleaved chroma planes. */
void xgrid_rgb_to_nv12_split(const uint8_t *rgb, int source_width, int width,
                             int height, uint8_t *y, int y_stride, uint8_t *uv,
                             int uv_stride);

/*
 * Builds an AV1CodecConfigurationRecord (the av1C box payload) from an OBU
 * stream or a raw sequence header payload. Returns the 4-byte record header
 * followed by the sequence-header configuration OBU.
 */
bool xgrid_av1_build_av1c(const uint8_t *data, size_t size, uint8_t **config,
                          size_t *config_size, char *error, size_t error_size);

/*
 * Converts an Annex B access unit into the length-prefixed AVCC form stored
 * in MP4 samples, dropping parameter-set and AUD NAL units. When sps and pps
 * are supplied and not yet seen, it records the first parameter sets so the
 * caller can build the AVCDecoderConfigurationRecord.
 */
bool xgrid_h264_annexb_to_avcc(const uint8_t *data, size_t size, uint8_t **out,
                               size_t *out_size, bool *keyframe, uint8_t **sps,
                               size_t *sps_size, uint8_t **pps,
                               size_t *pps_size, char *error,
                               size_t error_size);

/* Builds an AVCDecoderConfigurationRecord from Annex B SPS/PPS payloads. */
bool xgrid_h264_build_avcc(const uint8_t *sps, size_t sps_size,
                           const uint8_t *pps, size_t pps_size, uint8_t **avcc,
                           size_t *avcc_size, char *error, size_t error_size);
bool xgrid_h264_avcc_from_annexb(const uint8_t *data, size_t size,
                                 uint8_t **avcc, size_t *avcc_size, char *error,
                                 size_t error_size);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_RECORD_ENCODER_H */
