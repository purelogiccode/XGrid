/*
 * XGrid core-side x264 encoder backend.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * x264 is the software fallback for H.264 MP4 recording. It supplies AVCC
 * samples and the AVCDecoderConfigurationRecord already in the format the MP4
 * writer stores.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include <x264.h>

#include "xgrid-record-encoder.h"

typedef struct XGridX264Encoder {
    x264_t *encoder;
    x264_param_t param;
    x264_picture_t picture;
    int width;
    int height;
    int fps;
    int quality;
    int64_t frame_index;
    uint8_t *avcc;
    size_t avcc_size;
    bool picture_allocated;
    bool force_idr;
} XGridX264Encoder;

static void set_error(char *error, size_t error_size, const char *format, ...)
    G_GNUC_PRINTF(3, 4);

static void set_error(char *error, size_t error_size, const char *format, ...)
{
    va_list args;

    if (error == NULL || error_size == 0) {
        return;
    }
    va_start(args, format);
    vsnprintf(error, error_size, format, args);
    va_end(args);
}

static int record_crf(int quality)
{
    int crf = 43 - (quality * 25) / 100;

    if (crf < 18) {
        return 18;
    }
    if (crf > 40) {
        return 40;
    }
    return crf;
}

static bool build_avcc(x264_nal_t *nals, int count, uint8_t **avcc,
                       size_t *avcc_size)
{
    const uint8_t *sps = NULL;
    const uint8_t *pps = NULL;
    int sps_size = 0;
    int pps_size = 0;

    for (int i = 0; i < count; i++) {
        x264_nal_t *nal = &nals[i];

        if (nal->i_payload <= 4) {
            continue;
        }
        const uint8_t *data = nal->p_payload + 4;
        int size = nal->i_payload - 4;
        int type = data[0] & 0x1F;

        if (type == 7 && sps == NULL) {
            sps = data;
            sps_size = size;
        } else if (type == 8 && pps == NULL) {
            pps = data;
            pps_size = size;
        }
    }

    if (sps == NULL || pps == NULL || sps_size < 4) {
        return false;
    }
    return xgrid_h264_build_avcc(sps, (size_t)sps_size, pps, (size_t)pps_size,
                                 avcc, avcc_size, NULL, 0);
}

static bool build_sample(x264_nal_t *nals, int count, uint8_t **data,
                         size_t *size)
{
    GByteArray *sample = g_byte_array_new();

    for (int i = 0; i < count; i++) {
        x264_nal_t *nal = &nals[i];
        int type = (nal->i_payload > 4 ? nal->p_payload[4] & 0x1F : -1);

        if (type == 7 || type == 8 || type == 9 || nal->i_payload <= 4) {
            continue;
        }
        g_byte_array_append(sample, nal->p_payload, nal->i_payload);
    }

    if (sample->len == 0) {
        g_byte_array_free(sample, TRUE);
        return false;
    }
    *size = sample->len;
    *data = g_byte_array_free(sample, FALSE);
    return true;
}

static void x264_close(void *impl)
{
    XGridX264Encoder *x264 = impl;

    if (x264 == NULL) {
        return;
    }
    if (x264->encoder != NULL) {
        x264_encoder_close(x264->encoder);
    }
    if (x264->picture_allocated) {
        x264_picture_clean(&x264->picture);
    }
    g_free(x264->avcc);
    g_free(x264);
}

static bool x264_encode(void *impl, const uint8_t *rgb, int source_width,
                        int width, int height, XGridVideoEncoderOutput output,
                        void *opaque, char *error, size_t error_size)
{
    XGridX264Encoder *x264 = impl;
    x264_picture_t result;
    x264_nal_t *nals = NULL;
    int nal_count = 0;
    uint8_t *data = NULL;
    size_t size = 0;
    bool keyframe;
    int bytes;

    if (x264 == NULL || x264->encoder == NULL) {
        set_error(error, error_size, "the x264 encoder is not open");
        return false;
    }
    if (x264->width != width || x264->height != height) {
        set_error(error, error_size, "the encoded picture size changed");
        return false;
    }

    xgrid_rgb_to_i420(rgb, source_width, width, height,
                      x264->picture.img.plane[0], x264->picture.img.i_stride[0],
                      x264->picture.img.plane[1], x264->picture.img.i_stride[1],
                      x264->picture.img.plane[2],
                      x264->picture.img.i_stride[2]);
    x264->picture.i_pts = x264->frame_index++;
    x264->picture.i_type = x264->force_idr ? X264_TYPE_IDR : X264_TYPE_AUTO;
    x264->force_idr = false;

    bytes = x264_encoder_encode(x264->encoder, &nals, &nal_count,
                                &x264->picture, &result);
    if (bytes < 0) {
        set_error(error, error_size, "x264 could not encode a frame");
        return false;
    }
    if (bytes == 0) {
        return true;
    }

    keyframe = result.b_keyframe != 0;
    if (!build_sample(nals, nal_count, &data, &size)) {
        set_error(error, error_size,
                  "x264 produced no video slice for a frame");
        return false;
    }
    bool ok = output(opaque, data, size, keyframe, error, error_size);
    g_free(data);
    return ok;
}

static bool x264_flush(void *impl, XGridVideoEncoderOutput output, void *opaque,
                       char *error, size_t error_size)
{
    XGridX264Encoder *x264 = impl;

    if (x264 == NULL || x264->encoder == NULL) {
        return true;
    }
    while (x264_encoder_delayed_frames(x264->encoder) > 0) {
        x264_picture_t result;
        x264_nal_t *nals = NULL;
        int nal_count = 0;
        uint8_t *data = NULL;
        size_t size = 0;

        if (x264_encoder_encode(x264->encoder, &nals, &nal_count, NULL,
                                &result) < 0 ||
            !build_sample(nals, nal_count, &data, &size)) {
            break;
        }
        bool ok = output(opaque, data, size, result.b_keyframe != 0, error,
                         error_size);
        g_free(data);
        if (!ok) {
            return false;
        }
    }
    return true;
}

static void x264_request_keyframe(void *impl)
{
    XGridX264Encoder *x264 = impl;

    if (x264 != NULL) {
        x264->force_idr = true;
    }
}

static const uint8_t *x264_extradata(void *impl, size_t *size)
{
    XGridX264Encoder *x264 = impl;

    if (x264 == NULL) {
        if (size != NULL) {
            *size = 0;
        }
        return NULL;
    }
    if (size != NULL) {
        *size = x264->avcc_size;
    }
    return x264->avcc;
}

static const XGridVideoEncoderOps x264_ops = {
    .encode = x264_encode,
    .flush = x264_flush,
    .request_keyframe = x264_request_keyframe,
    .extradata = x264_extradata,
    .close = x264_close,
};

XGridVideoEncoder *xgrid_x264_encoder_open(int width, int height, int fps,
                                           int quality, char *error,
                                           size_t error_size);

XGridVideoEncoder *xgrid_x264_encoder_open(int width, int height, int fps,
                                           int quality, char *error,
                                           size_t error_size)
{
    XGridX264Encoder *x264;
    XGridVideoEncoder *encoder;
    x264_nal_t *nals = NULL;
    int nal_count = 0;

    if ((width & 1) != 0 || (height & 1) != 0) {
        set_error(error, error_size,
                  "the H.264 encoder needs an even picture size");
        return NULL;
    }

    x264 = g_new0(XGridX264Encoder, 1);
    x264->width = width;
    x264->height = height;
    x264->fps = fps;
    x264->quality = quality;
    x264->force_idr = true;

    if (x264_param_default_preset(&x264->param, "veryfast", "zerolatency") <
        0) {
        set_error(error, error_size,
                  "x264 could not initialize its encoder parameters");
        x264_close(x264);
        return NULL;
    }

    x264->param.i_width = width;
    x264->param.i_height = height;
    x264->param.i_csp = X264_CSP_I420;
    x264->param.i_fps_num = fps;
    x264->param.i_fps_den = 1;
    x264->param.b_vfr_input = 0;
    x264->param.b_annexb = 0;
    x264->param.b_aud = 0;
    x264->param.i_bframe = 0;
    x264->param.i_keyint_max = MAX(1, fps);
    x264->param.i_keyint_min = MAX(1, fps / 2);
    x264->param.rc.i_rc_method = X264_RC_CRF;
    x264->param.rc.f_rf_constant = record_crf(quality);
    x264->param.rc.f_rf_constant_max = record_crf(quality);
    x264->param.vui.b_fullrange = 0;
    x264->param.i_log_level = X264_LOG_ERROR;

    if (x264_param_apply_profile(&x264->param, "high") < 0) {
        set_error(error, error_size, "x264 rejected the H.264 High profile");
        x264_close(x264);
        return NULL;
    }

    x264->encoder = x264_encoder_open(&x264->param);
    if (x264->encoder == NULL) {
        set_error(error, error_size, "x264 could not open the encoder");
        x264_close(x264);
        return NULL;
    }
    if (x264_picture_alloc(&x264->picture, X264_CSP_I420, width, height) < 0) {
        set_error(error, error_size,
                  "x264 could not allocate the picture buffer");
        x264_close(x264);
        return NULL;
    }
    x264->picture_allocated = true;
    if (x264_encoder_headers(x264->encoder, &nals, &nal_count) < 0 ||
        !build_avcc(nals, nal_count, &x264->avcc, &x264->avcc_size)) {
        set_error(error, error_size, "x264 could not produce SPS/PPS headers");
        x264_close(x264);
        return NULL;
    }

    encoder = g_new0(XGridVideoEncoder, 1);
    encoder->ops = &x264_ops;
    encoder->impl = x264;
    encoder->info.name = "x264";
    encoder->info.codec_name = "avc1";
    encoder->info.codec = XGRID_VIDEO_CODEC_H264;
    encoder->info.hardware = false;
    return encoder;
}
