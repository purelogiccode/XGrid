/*
 * XGrid core-side AMD AMF encoder backend.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The AMF runtime (amfrt64) is loaded at run time so the core does not link
 * against a vendor SDK. The backend feeds host NV12 surfaces to an AMF H.264
 * or AV1 component and converts its bitstream to the form stored in MP4.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "../thirdparty/amf/AMF/core/Factory.h"
#include "../thirdparty/amf/AMF/core/Buffer.h"
#include "../thirdparty/amf/AMF/core/Plane.h"
#include "../thirdparty/amf/AMF/components/VideoEncoderAV1.h"
#include "../thirdparty/amf/AMF/components/VideoEncoderVCE.h"
#include "xgrid-dynlib.h"
#include "xgrid-record-encoder.h"

XGridVideoEncoder *xgrid_amf_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);

#if defined(_WIN32) || defined(__linux__)

typedef struct XGridAmf {
    void *library;
    AMFFactory *factory;
    AMFContext *context;
    AMFComponent *component;
    XGridVideoCodec codec;
    int width;
    int height;
    int fps;
    int quality;
    uint64_t frame_index;
    bool force_key;
    uint8_t *avcc;
    size_t avcc_size;
} XGridAmf;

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

static int amf_qp(int quality)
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

static int amf_qindex(int quality)
{
    return amf_qp(quality) * 4;
}

static AMF_RESULT amf_set_int64(AMFComponent *component, const wchar_t *name,
                                amf_int64 value)
{
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignInt64(&variant, value);
    if (result == AMF_OK) {
        result = component->pVtbl->SetProperty(component, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static AMF_RESULT amf_set_bool(AMFComponent *component, const wchar_t *name,
                               amf_bool value)
{
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignBool(&variant, value);
    if (result == AMF_OK) {
        result = component->pVtbl->SetProperty(component, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static AMF_RESULT amf_set_size(AMFComponent *component, const wchar_t *name,
                               amf_int32 width, amf_int32 height)
{
    AMFSize size = AMFConstructSize(width, height);
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignSize(&variant, &size);
    if (result == AMF_OK) {
        result = component->pVtbl->SetProperty(component, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static AMF_RESULT amf_set_rate(AMFComponent *component, const wchar_t *name,
                               amf_uint32 numerator, amf_uint32 denominator)
{
    AMFRate rate = AMFConstructRate(numerator, denominator);
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignRate(&variant, &rate);
    if (result == AMF_OK) {
        result = component->pVtbl->SetProperty(component, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static AMF_RESULT amf_surface_set_int64(AMFSurface *surface,
                                        const wchar_t *name, amf_int64 value)
{
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignInt64(&variant, value);
    if (result == AMF_OK) {
        result = surface->pVtbl->SetProperty(surface, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static AMF_RESULT amf_surface_set_bool(AMFSurface *surface, const wchar_t *name,
                                       amf_bool value)
{
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result = AMFVariantAssignBool(&variant, value);
    if (result == AMF_OK) {
        result = surface->pVtbl->SetProperty(surface, name, variant);
    }
    AMFVariantClear(&variant);
    return result;
}

static bool amf_get_int64(AMFData *data, const wchar_t *name, amf_int64 *value)
{
    AMFVariantStruct variant;
    AMF_RESULT result;

    AMFVariantInit(&variant);
    result =
        ((AMFPropertyStorage *)data)
            ->pVtbl->GetProperty((AMFPropertyStorage *)data, name, &variant);
    if (result == AMF_OK && variant.type == AMF_VARIANT_INT64) {
        *value = variant.int64Value;
    }
    AMFVariantClear(&variant);
    return result == AMF_OK;
}

static AMFBuffer *amf_get_buffer_property(AMFPropertyStorage *storage,
                                          const wchar_t *name)
{
    AMFVariantStruct variant;
    AMFBuffer *buffer = NULL;

    AMFVariantInit(&variant);
    if (storage->pVtbl->GetProperty(storage, name, &variant) == AMF_OK &&
        variant.type == AMF_VARIANT_INTERFACE && variant.pInterface != NULL) {
        AMFGuid guid = IID_AMFBuffer();

        if (variant.pInterface->pVtbl->QueryInterface(
                variant.pInterface, &guid, (void **)&buffer) != AMF_OK) {
            buffer = NULL;
        }
    }
    AMFVariantClear(&variant);
    return buffer;
}

static bool amf_try_extradata_buffer(XGridAmf *amf, AMFBuffer *buffer)
{
    const uint8_t *bytes;
    amf_size length;

    if (buffer == NULL) {
        return false;
    }
    bytes = buffer->pVtbl->GetNative(buffer);
    length = buffer->pVtbl->GetSize(buffer);
    if (bytes == NULL || length == 0) {
        return false;
    }
    if (amf->codec == XGRID_VIDEO_CODEC_H264) {
        return xgrid_h264_avcc_from_annexb(bytes, (size_t)length, &amf->avcc,
                                           &amf->avcc_size, NULL, 0);
    }
    return xgrid_av1_build_av1c(bytes, (size_t)length, &amf->avcc,
                                &amf->avcc_size, NULL, 0);
}

static bool amf_emit_buffer(XGridAmf *amf, AMFData *data,
                            XGridVideoEncoderOutput output, void *opaque,
                            char *error, size_t error_size)
{
    AMFBuffer *buffer = NULL;
    AMFGuid guid = IID_AMFBuffer();
    const uint8_t *bytes;
    size_t size;
    bool keyframe = false;
    bool ok = false;

    if (data == NULL ||
        data->pVtbl->QueryInterface(data, &guid, (void **)&buffer) != AMF_OK ||
        buffer == NULL) {
        set_error(error, error_size, "AMF returned an invalid output buffer");
        if (data != NULL) {
            data->pVtbl->Release(data);
        }
        return false;
    }
    bytes = buffer->pVtbl->GetNative(buffer);
    size = (size_t)buffer->pVtbl->GetSize(buffer);
    if (bytes == NULL || size == 0) {
        set_error(error, error_size, "AMF returned an empty encoded frame");
        buffer->pVtbl->Release(buffer);
        data->pVtbl->Release(data);
        return false;
    }

    if (amf->codec == XGRID_VIDEO_CODEC_H264) {
        amf_int64 output_type = -1;
        uint8_t *sample = NULL;
        size_t sample_size = 0;
        uint8_t *sps = NULL;
        uint8_t *pps = NULL;
        size_t sps_size = 0;
        size_t pps_size = 0;

        amf_get_int64(data, AMF_VIDEO_ENCODER_OUTPUT_DATA_TYPE, &output_type);
        keyframe = output_type == AMF_VIDEO_ENCODER_OUTPUT_DATA_TYPE_IDR;
        if (!xgrid_h264_annexb_to_avcc(
                bytes, size, &sample, &sample_size, &keyframe,
                amf->avcc == NULL ? &sps : NULL, &sps_size,
                amf->avcc == NULL ? &pps : NULL, &pps_size, error,
                error_size)) {
            g_free(sps);
            g_free(pps);
            goto out;
        }
        if (amf->avcc == NULL && sps != NULL && pps != NULL) {
            if (!xgrid_h264_build_avcc(sps, sps_size, pps, pps_size, &amf->avcc,
                                       &amf->avcc_size, error, error_size)) {
                g_free(sps);
                g_free(pps);
                g_free(sample);
                goto out;
            }
        }
        g_free(sps);
        g_free(pps);
        if (amf->avcc == NULL) {
            AMFBuffer *extra = amf_get_buffer_property(
                (AMFPropertyStorage *)data, AMF_VIDEO_ENCODER_EXTRADATA);

            if (extra != NULL) {
                (void)amf_try_extradata_buffer(amf, extra);
                extra->pVtbl->Release(extra);
            }
            if (amf->avcc == NULL) {
                set_error(error, error_size,
                          "AMF did not provide H.264 SPS/PPS headers");
                g_free(sample);
                goto out;
            }
        }
        ok = output == NULL ||
             output(opaque, sample, sample_size, keyframe, error, error_size);
        g_free(sample);
    } else {
        amf_int64 frame_type = -1;

        amf_get_int64(data, AMF_VIDEO_ENCODER_AV1_OUTPUT_FRAME_TYPE,
                      &frame_type);
        keyframe = frame_type == AMF_VIDEO_ENCODER_AV1_OUTPUT_FRAME_TYPE_KEY;
        if (amf->avcc == NULL) {
            if (!xgrid_av1_build_av1c(bytes, size, &amf->avcc, &amf->avcc_size,
                                      NULL, 0)) {
                AMFBuffer *extra =
                    amf_get_buffer_property((AMFPropertyStorage *)data,
                                            AMF_VIDEO_ENCODER_AV1_EXTRA_DATA);
                if (extra == NULL) {
                    extra = amf_get_buffer_property(
                        (AMFPropertyStorage *)amf->component,
                        AMF_VIDEO_ENCODER_AV1_EXTRA_DATA);
                }
                if (extra != NULL) {
                    (void)amf_try_extradata_buffer(amf, extra);
                    extra->pVtbl->Release(extra);
                }
            }
            if (amf->avcc == NULL) {
                set_error(error, error_size,
                          "AMF did not provide the AV1 sequence header");
                goto out;
            }
        }
        ok = output == NULL ||
             output(opaque, bytes, size, keyframe, error, error_size);
    }

out:
    buffer->pVtbl->Release(buffer);
    data->pVtbl->Release(data);
    return ok;
}

static bool amf_poll_output(XGridAmf *amf, XGridVideoEncoderOutput output,
                            void *opaque, bool drain, char *error,
                            size_t error_size)
{
    int idle = 0;

    for (;;) {
        AMFData *data = NULL;
        AMF_RESULT result =
            amf->component->pVtbl->QueryOutput(amf->component, &data);

        if (data != NULL) {
            idle = 0;
            if (!amf_emit_buffer(amf, data, output, opaque, error,
                                 error_size)) {
                return false;
            }
            continue;
        }
        if (!drain) {
            return true;
        }
        if (result == AMF_EOF) {
            return true;
        }
        if (result != AMF_OK && result != AMF_REPEAT &&
            result != AMF_NEED_MORE_INPUT) {
            set_error(error, error_size,
                      "AMF output query failed with error %d", (int)result);
            return false;
        }
        if (++idle > 2000) {
            return true;
        }
        g_usleep(1000);
    }
}

static void amf_close(void *impl)
{
    XGridAmf *amf = impl;

    if (amf == NULL) {
        return;
    }
    if (amf->component != NULL) {
        (void)amf->component->pVtbl->Terminate(amf->component);
        amf->component->pVtbl->Release(amf->component);
    }
    if (amf->context != NULL) {
        (void)amf->context->pVtbl->Terminate(amf->context);
        amf->context->pVtbl->Release(amf->context);
    }
    xgrid_dynlib_close(amf->library);
    g_free(amf->avcc);
    g_free(amf);
}

static bool amf_encode(void *impl, const uint8_t *rgb, int source_width,
                       int width, int height, XGridVideoEncoderOutput output,
                       void *opaque, char *error, size_t error_size)
{
    XGridAmf *amf = impl;
    AMFSurface *surface = NULL;
    AMFPlane *plane_y;
    AMFPlane *plane_uv;
    uint8_t *y;
    uint8_t *uv;
    int y_pitch;
    int uv_pitch;
    AMF_RESULT result;

    if (amf == NULL || amf->component == NULL) {
        set_error(error, error_size, "the AMF encoder is not open");
        return false;
    }
    if (width != amf->width || height != amf->height) {
        set_error(error, error_size, "the AMF picture size changed");
        return false;
    }

    result = amf->context->pVtbl->AllocSurface(amf->context, AMF_MEMORY_HOST,
                                               AMF_SURFACE_NV12, width, height,
                                               &surface);
    if (result != AMF_OK || surface == NULL) {
        set_error(error, error_size,
                  "AMF could not allocate an input surface (%d)", (int)result);
        return false;
    }
    plane_y = surface->pVtbl->GetPlane(surface, AMF_PLANE_Y);
    plane_uv = surface->pVtbl->GetPlane(surface, AMF_PLANE_UV);
    if (plane_y == NULL || plane_uv == NULL) {
        set_error(error, error_size, "AMF returned an invalid NV12 surface");
        goto fail;
    }
    y = plane_y->pVtbl->GetNative(plane_y);
    uv = plane_uv->pVtbl->GetNative(plane_uv);
    y_pitch = plane_y->pVtbl->GetHPitch(plane_y);
    uv_pitch = plane_uv->pVtbl->GetHPitch(plane_uv);
    if (y == NULL || uv == NULL || y_pitch <= 0 || uv_pitch <= 0) {
        set_error(error, error_size, "AMF could not map the input surface");
        goto fail;
    }
    xgrid_rgb_to_nv12_split(rgb, source_width, width, height, y, y_pitch, uv,
                            uv_pitch);
    surface->pVtbl->SetPts(surface, (amf_pts)amf->frame_index++);
    surface->pVtbl->SetFrameType(surface, AMF_FRAME_PROGRESSIVE);

    if (amf->force_key) {
        amf->force_key = false;
        if (amf->codec == XGRID_VIDEO_CODEC_H264) {
            (void)amf_surface_set_int64(surface,
                                        AMF_VIDEO_ENCODER_FORCE_PICTURE_TYPE,
                                        AMF_VIDEO_ENCODER_PICTURE_TYPE_IDR);
            (void)amf_surface_set_bool(surface, AMF_VIDEO_ENCODER_INSERT_SPS,
                                       1);
            (void)amf_surface_set_bool(surface, AMF_VIDEO_ENCODER_INSERT_PPS,
                                       1);
        } else {
            (void)amf_surface_set_bool(
                surface, AMF_VIDEO_ENCODER_AV1_FORCE_INSERT_SEQUENCE_HEADER, 1);
            (void)amf_surface_set_int64(
                surface, AMF_VIDEO_ENCODER_AV1_FORCE_FRAME_TYPE,
                AMF_VIDEO_ENCODER_AV1_FORCE_FRAME_TYPE_KEY);
        }
    }

    result =
        amf->component->pVtbl->SubmitInput(amf->component, (AMFData *)surface);
    while (result == AMF_INPUT_FULL) {
        if (!amf_poll_output(amf, output, opaque, false, error, error_size)) {
            goto fail;
        }
        result = amf->component->pVtbl->SubmitInput(amf->component,
                                                    (AMFData *)surface);
    }
    surface->pVtbl->Release(surface);
    surface = NULL;
    if (result != AMF_OK && result != AMF_NEED_MORE_INPUT) {
        set_error(error, error_size, "AMF could not submit a frame (%d)",
                  (int)result);
        return false;
    }
    return amf_poll_output(amf, output, opaque, false, error, error_size);

fail:
    if (surface != NULL) {
        surface->pVtbl->Release(surface);
    }
    return false;
}

static bool amf_flush(void *impl, XGridVideoEncoderOutput output, void *opaque,
                      char *error, size_t error_size)
{
    XGridAmf *amf = impl;
    AMF_RESULT result;

    if (amf == NULL || amf->component == NULL) {
        return true;
    }
    for (int attempt = 0; attempt < 2000; attempt++) {
        result = amf->component->pVtbl->Drain(amf->component);
        if (result == AMF_OK) {
            return amf_poll_output(amf, output, opaque, true, error,
                                   error_size);
        }
        if (result != AMF_INPUT_FULL) {
            set_error(error, error_size, "AMF could not drain the encoder (%d)",
                      (int)result);
            return false;
        }
        if (!amf_poll_output(amf, output, opaque, false, error, error_size)) {
            return false;
        }
        g_usleep(1000);
    }
    return true;
}

static void amf_request_keyframe(void *impl)
{
    XGridAmf *amf = impl;

    if (amf != NULL) {
        amf->force_key = true;
    }
}

static const uint8_t *amf_extradata(void *impl, size_t *size)
{
    XGridAmf *amf = impl;

    if (size != NULL) {
        *size = amf != NULL ? amf->avcc_size : 0;
    }
    return amf != NULL ? amf->avcc : NULL;
}

static const XGridVideoEncoderOps amf_ops = {
    .encode = amf_encode,
    .flush = amf_flush,
    .request_keyframe = amf_request_keyframe,
    .extradata = amf_extradata,
    .close = amf_close,
};

static bool amf_configure(XGridAmf *amf, char *error, size_t error_size)
{
    AMFComponent *component = amf->component;
    AMF_RESULT result;
    int fps = amf->fps;
    int qp = amf_qp(amf->quality);
    int qindex = amf_qindex(amf->quality);

    if (amf->codec == XGRID_VIDEO_CODEC_H264) {
        result = amf_set_size(component, AMF_VIDEO_ENCODER_FRAMESIZE,
                              amf->width, amf->height);
        if (result == AMF_OK) {
            result = amf_set_rate(component, AMF_VIDEO_ENCODER_FRAMERATE,
                                  (amf_uint32)fps, 1);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_USAGE,
                                   AMF_VIDEO_ENCODER_USAGE_LOW_LATENCY);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_PROFILE,
                                   AMF_VIDEO_ENCODER_PROFILE_HIGH);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD,
                AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD_CONSTANT_QP);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_QP_I, qp);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_QP_P, qp);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_QP_B, qp);
        }
        if (result == AMF_OK) {
            result =
                amf_set_int64(component, AMF_VIDEO_ENCODER_B_PIC_PATTERN, 0);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_MAX_CONSECUTIVE_BPICTURES, 0);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_IDR_PERIOD,
                                   MAX(1, fps));
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_OUTPUT_MODE,
                                   AMF_VIDEO_ENCODER_OUTPUT_MODE_FRAME);
        }
        if (result == AMF_OK) {
            (void)amf_set_bool(component, AMF_VIDEO_ENCODER_LOWLATENCY_MODE, 1);
        }
    } else {
        result = amf_set_size(component, AMF_VIDEO_ENCODER_AV1_FRAMESIZE,
                              amf->width, amf->height);
        if (result == AMF_OK) {
            result = amf_set_rate(component, AMF_VIDEO_ENCODER_AV1_FRAMERATE,
                                  (amf_uint32)fps, 1);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_AV1_USAGE,
                                   AMF_VIDEO_ENCODER_AV1_USAGE_LOW_LATENCY);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_AV1_PROFILE,
                                   AMF_VIDEO_ENCODER_AV1_PROFILE_MAIN);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_RATE_CONTROL_METHOD,
                AMF_VIDEO_ENCODER_AV1_RATE_CONTROL_METHOD_CONSTANT_QP);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component,
                                   AMF_VIDEO_ENCODER_AV1_Q_INDEX_INTRA, qindex);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component,
                                   AMF_VIDEO_ENCODER_AV1_Q_INDEX_INTER, qindex);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_Q_INDEX_INTER_B, qindex);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_MAX_CONSECUTIVE_BPICTURES, 0);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component,
                                   AMF_VIDEO_ENCODER_AV1_B_PIC_PATTERN, 0);
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_AV1_GOP_SIZE,
                                   MAX(1, fps));
        }
        if (result == AMF_OK) {
            result = amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_INTRA_PERIOD, MAX(1, fps));
        }
        if (result == AMF_OK) {
            result = amf_set_int64(component, AMF_VIDEO_ENCODER_AV1_OUTPUT_MODE,
                                   AMF_VIDEO_ENCODER_AV1_OUTPUT_MODE_FRAME);
        }
        if (result == AMF_OK) {
            (void)amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_HEADER_INSERTION_MODE,
                AMF_VIDEO_ENCODER_AV1_HEADER_INSERTION_MODE_KEY_FRAME_ALIGNED);
            (void)amf_set_int64(
                component, AMF_VIDEO_ENCODER_AV1_ENCODING_LATENCY_MODE,
                AMF_VIDEO_ENCODER_AV1_ENCODING_LATENCY_MODE_LOWEST_LATENCY);
        }
    }
    if (result != AMF_OK) {
        set_error(error, error_size, "AMF rejected an encoder property (%d)",
                  (int)result);
        return false;
    }

    result = component->pVtbl->Init(component, AMF_SURFACE_NV12, amf->width,
                                    amf->height);
    if (result != AMF_OK) {
        set_error(error, error_size,
                  "AMF could not initialize the encoder (%d)", (int)result);
        return false;
    }
    return true;
}

XGridVideoEncoder *xgrid_amf_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size)
{
    static const char *const library_names[] = {
#ifdef _WIN32
        "amfrt64.dll",
        "amfrt32.dll",
#else
        "libamfrt64.so.1",
        "libamfrt64.so",
#endif
    };
    XGridAmf *amf = g_new0(XGridAmf, 1);
    XGridVideoEncoder *encoder = NULL;
    AMFInit_Fn init = NULL;
    const wchar_t *component_id;
    AMF_RESULT result;

    if ((width & 1) != 0 || (height & 1) != 0) {
        set_error(error, error_size,
                  "the AMF encoder needs an even picture size");
        goto fail;
    }
    amf->codec = codec;
    amf->width = width;
    amf->height = height;
    amf->fps = fps;
    amf->quality = quality;
    amf->force_key = true;

    amf->library =
        xgrid_dynlib_open(library_names, G_N_ELEMENTS(library_names));
    if (amf->library == NULL) {
        set_error(error, error_size,
                  "the AMF runtime library is not available");
        goto fail;
    }
    init = (AMFInit_Fn)xgrid_dynlib_symbol(amf->library, "AMFInit");
    if (init == NULL) {
        set_error(error, error_size, "the AMF runtime entry point is missing");
        goto fail;
    }
    result = init(AMF_FULL_VERSION, &amf->factory);
    if (result != AMF_OK || amf->factory == NULL) {
        set_error(error, error_size, "AMF initialization failed (%d)",
                  (int)result);
        goto fail;
    }
    result = amf->factory->pVtbl->CreateContext(amf->factory, &amf->context);
    if (result != AMF_OK || amf->context == NULL) {
        set_error(error, error_size, "AMF could not create a context (%d)",
                  (int)result);
        goto fail;
    }
    component_id = codec == XGRID_VIDEO_CODEC_AV1 ? AMFVideoEncoder_AV1 :
                                                    AMFVideoEncoderVCE_AVC;
    result = amf->factory->pVtbl->CreateComponent(
        amf->factory, amf->context, component_id, &amf->component);
    if (result != AMF_OK || amf->component == NULL) {
        set_error(error, error_size,
                  "AMF could not create the %s encoder component (%d)",
                  codec == XGRID_VIDEO_CODEC_AV1 ? "AV1" : "H.264",
                  (int)result);
        goto fail;
    }
    if (!amf_configure(amf, error, error_size)) {
        goto fail;
    }

    encoder = g_new0(XGridVideoEncoder, 1);
    encoder->ops = &amf_ops;
    encoder->impl = amf;
    encoder->info.name =
        codec == XGRID_VIDEO_CODEC_AV1 ? "av1_amf" : "h264_amf";
    encoder->info.codec_name = codec == XGRID_VIDEO_CODEC_AV1 ? "av01" : "avc1";
    encoder->info.codec = codec;
    encoder->info.hardware = true;
    return encoder;

fail:
    amf_close(amf);
    return NULL;
}

#else

XGridVideoEncoder *xgrid_amf_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size)
{
    (void)width;
    (void)height;
    (void)fps;
    (void)quality;
    (void)codec;
    (void)error;
    (void)error_size;
    return NULL;
}

#endif
