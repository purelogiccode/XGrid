/*
 * XGrid core-side Intel Quick Sync (oneVPL) encoder backend.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The oneVPL dispatcher is loaded at run time. Only implementations that
 * advertise hardware acceleration are considered; a host without a usable
 * Intel media engine falls back to the next encoder backend.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "../thirdparty/vpl/vpl/mfxdefs.h"
#include "../thirdparty/vpl/vpl/mfxcommon.h"
#include "../thirdparty/vpl/vpl/mfxstructures.h"
#include "../thirdparty/vpl/vpl/mfxsession.h"
#include "../thirdparty/vpl/vpl/mfxdispatcher.h"
#include "../thirdparty/vpl/vpl/mfxvideo.h"
#include "../thirdparty/vpl/vpl/mfxmemory.h"
#include "xgrid-dynlib.h"
#include "xgrid-record-encoder.h"

XGridVideoEncoder *xgrid_qsv_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);

#if defined(_WIN32) || defined(__linux__)

typedef mfxLoader(MFX_CDECL *XGridMfxLoadFn)(void);
typedef void(MFX_CDECL *XGridMfxUnloadFn)(mfxLoader);
typedef mfxConfig(MFX_CDECL *XGridMfxCreateConfigFn)(mfxLoader);
typedef mfxStatus(MFX_CDECL *XGridMfxSetConfigFilterPropertyFn)(mfxConfig,
                                                                const mfxU8 *,
                                                                mfxVariant);
typedef mfxStatus(MFX_CDECL *XGridMfxCreateSessionFn)(mfxLoader, mfxU32,
                                                      mfxSession *);
typedef mfxStatus(MFX_CDECL *XGridMfxCloseFn)(mfxSession);
typedef mfxStatus(MFX_CDECL *XGridMfxEncodeQueryFn)(mfxSession, mfxVideoParam *,
                                                    mfxVideoParam *);
typedef mfxStatus(MFX_CDECL *XGridMfxEncodeInitFn)(mfxSession, mfxVideoParam *);
typedef mfxStatus(MFX_CDECL *XGridMfxEncodeCloseFn)(mfxSession);
typedef mfxStatus(MFX_CDECL *XGridMfxEncodeGetVideoParamFn)(mfxSession,
                                                            mfxVideoParam *);
typedef mfxStatus(MFX_CDECL *XGridMfxEncodeFrameAsyncFn)(mfxSession,
                                                         mfxEncodeCtrl *,
                                                         mfxFrameSurface1 *,
                                                         mfxBitstream *,
                                                         mfxSyncPoint *);
typedef mfxStatus(MFX_CDECL *XGridMfxCoreSyncOperationFn)(mfxSession,
                                                          mfxSyncPoint, mfxU32);
typedef mfxStatus(MFX_CDECL *XGridMfxMemoryGetSurfaceForEncodeFn)(
    mfxSession, mfxFrameSurface1 **);

typedef struct XGridQsvFunctions {
    XGridMfxLoadFn load;
    XGridMfxUnloadFn unload;
    XGridMfxCreateConfigFn create_config;
    XGridMfxSetConfigFilterPropertyFn set_filter_property;
    XGridMfxCreateSessionFn create_session;
    XGridMfxCloseFn close;
    XGridMfxEncodeQueryFn encode_query;
    XGridMfxEncodeInitFn encode_init;
    XGridMfxEncodeCloseFn encode_close;
    XGridMfxEncodeGetVideoParamFn encode_get_video_param;
    XGridMfxEncodeFrameAsyncFn encode_frame_async;
    XGridMfxCoreSyncOperationFn sync_operation;
    XGridMfxMemoryGetSurfaceForEncodeFn get_surface_for_encode;
} XGridQsvFunctions;

typedef struct XGridQsv {
    void *library;
    XGridQsvFunctions functions;
    mfxLoader loader;
    mfxSession session;
    bool encoder_open;
    XGridVideoCodec codec;
    int width;
    int height;
    int fps;
    int quality;
    uint64_t frame_index;
    uint64_t output_count;
    bool force_key;
    uint8_t *bitstream_base;
    uint8_t *bitstream_data;
    size_t bitstream_size;
    mfxFrameSurface1 *pending_surface;
    uint8_t *avcc;
    size_t avcc_size;
} XGridQsv;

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

static int qsv_qp(int quality)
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

static void qsv_release_pending_surface(XGridQsv *qsv)
{
    if (qsv->pending_surface != NULL) {
        if (qsv->pending_surface->FrameInterface != NULL) {
            (void)qsv->pending_surface->FrameInterface->Release(
                qsv->pending_surface);
        }
        qsv->pending_surface = NULL;
    }
}

static void qsv_close_session(XGridQsv *qsv)
{
    if (qsv->session != NULL) {
        if (qsv->encoder_open && qsv->functions.encode_close != NULL) {
            (void)qsv->functions.encode_close(qsv->session);
        }
        if (qsv->functions.close != NULL) {
            (void)qsv->functions.close(qsv->session);
        }
        qsv->session = NULL;
        qsv->encoder_open = false;
    }
    qsv_release_pending_surface(qsv);
}

static bool qsv_emit_bitstream(XGridQsv *qsv, mfxBitstream *bitstream,
                               XGridVideoEncoderOutput output, void *opaque,
                               char *error, size_t error_size)
{
    const uint8_t *bytes;
    size_t size;
    bool keyframe;

    if (bitstream->DataLength == 0) {
        return true;
    }
    if (bitstream->Data == NULL ||
        bitstream->DataOffset > bitstream->MaxLength ||
        bitstream->DataLength > bitstream->MaxLength - bitstream->DataOffset) {
        set_error(error, error_size, "QSV returned an invalid bitstream");
        return false;
    }
    bytes = bitstream->Data + bitstream->DataOffset;
    size = (size_t)bitstream->DataLength;
    keyframe = (bitstream->FrameType & MFX_FRAMETYPE_IDR) != 0;
    if (qsv->output_count == 0) {
        keyframe = true;
    }

    if (qsv->codec == XGRID_VIDEO_CODEC_H264) {
        uint8_t *sample = NULL;
        size_t sample_size = 0;
        uint8_t *sps = NULL;
        uint8_t *pps = NULL;
        size_t sps_size = 0;
        size_t pps_size = 0;
        bool ok;

        if (!xgrid_h264_annexb_to_avcc(
                bytes, size, &sample, &sample_size, &keyframe,
                qsv->avcc == NULL ? &sps : NULL, &sps_size,
                qsv->avcc == NULL ? &pps : NULL, &pps_size, error,
                error_size)) {
            g_free(sps);
            g_free(pps);
            return false;
        }
        if (qsv->avcc == NULL && sps != NULL && pps != NULL &&
            !xgrid_h264_build_avcc(sps, sps_size, pps, pps_size, &qsv->avcc,
                                   &qsv->avcc_size, error, error_size)) {
            g_free(sps);
            g_free(pps);
            g_free(sample);
            return false;
        }
        g_free(sps);
        g_free(pps);
        if (qsv->avcc == NULL) {
            set_error(error, error_size,
                      "QSV did not provide H.264 SPS/PPS headers");
            g_free(sample);
            return false;
        }
        if (output != NULL) {
            ok = output(opaque, sample, sample_size, keyframe, error,
                        error_size);
        } else {
            ok = true;
        }
        g_free(sample);
        if (!ok) {
            return false;
        }
    } else {
        if (qsv->avcc == NULL &&
            !xgrid_av1_build_av1c(bytes, size, &qsv->avcc, &qsv->avcc_size,
                                  error, error_size)) {
            return false;
        }
        if (output != NULL &&
            !output(opaque, bytes, size, keyframe, error, error_size)) {
            return false;
        }
    }
    qsv->output_count++;
    return true;
}

static mfxStatus qsv_wait_sync(XGridQsv *qsv, mfxSyncPoint syncp)
{
    mfxStatus status;

    do {
        status = qsv->functions.sync_operation(qsv->session, syncp, 2000);
        if (status == MFX_WRN_DEVICE_BUSY) {
            g_usleep(1000);
        }
    } while (status == MFX_WRN_DEVICE_BUSY);
    return status;
}

static bool qsv_encode(void *impl, const uint8_t *rgb, int source_width,
                       int width, int height, XGridVideoEncoderOutput output,
                       void *opaque, char *error, size_t error_size)
{
    XGridQsv *qsv = impl;
    mfxFrameSurface1 *surface = NULL;
    mfxBitstream bitstream;
    mfxEncodeCtrl control;
    mfxEncodeCtrl *control_pointer = NULL;
    mfxSyncPoint syncp = NULL;
    mfxStatus status;
    bool mapped = false;
    uint32_t pitch;
    uint8_t *y;
    uint8_t *uv;

    if (qsv == NULL || qsv->session == NULL || !qsv->encoder_open) {
        set_error(error, error_size, "the QSV encoder is not open");
        return false;
    }
    if (width != qsv->width || height != qsv->height) {
        set_error(error, error_size, "the QSV picture size changed");
        return false;
    }

    status = qsv->functions.get_surface_for_encode(qsv->session, &surface);
    if (status < 0 || surface == NULL) {
        set_error(error, error_size,
                  "QSV could not obtain an input surface (%d)", (int)status);
        return false;
    }
    if (surface->Data.Y == NULL) {
        if (surface->FrameInterface == NULL ||
            surface->FrameInterface->Map == NULL) {
            set_error(error, error_size, "QSV input surface cannot be mapped");
            goto fail;
        }
        status = surface->FrameInterface->Map(surface, MFX_MAP_WRITE);
        if (status < 0) {
            set_error(error, error_size,
                      "QSV could not map an input surface (%d)", (int)status);
            goto fail;
        }
        mapped = true;
    }
    pitch = ((uint32_t)surface->Data.PitchHigh << 16) | surface->Data.PitchLow;
    y = surface->Data.Y;
    uv = surface->Data.UV;
    if (y == NULL || uv == NULL || pitch == 0) {
        set_error(error, error_size, "QSV surface has no NV12 planes");
        goto fail;
    }
    xgrid_rgb_to_nv12_split(rgb, source_width, width, height, y, (int)pitch, uv,
                            (int)pitch);
    if (mapped) {
        if (surface->FrameInterface->Unmap != NULL) {
            (void)surface->FrameInterface->Unmap(surface);
        }
        mapped = false;
    }
    surface->Data.TimeStamp =
        (mfxU64)(qsv->frame_index * 90000u / (uint64_t)MAX(1, qsv->fps));

    memset(&control, 0, sizeof(control));
    if (qsv->force_key) {
        control.FrameType =
            MFX_FRAMETYPE_I | MFX_FRAMETYPE_IDR | MFX_FRAMETYPE_REF;
        control_pointer = &control;
        qsv->force_key = false;
    }
    memset(&bitstream, 0, sizeof(bitstream));
    bitstream.Data = qsv->bitstream_data;
    bitstream.MaxLength = (mfxU32)qsv->bitstream_size;

    do {
        memset(&bitstream, 0, sizeof(bitstream));
        bitstream.Data = qsv->bitstream_data;
        bitstream.MaxLength = (mfxU32)qsv->bitstream_size;
        syncp = NULL;
        status = qsv->functions.encode_frame_async(
            qsv->session, control_pointer, surface, &bitstream, &syncp);
        if (status == MFX_WRN_DEVICE_BUSY) {
            g_usleep(1000);
        }
    } while (status == MFX_WRN_DEVICE_BUSY);

    qsv->frame_index++;

    if (status == MFX_ERR_MORE_DATA) {
        /* The runtime still owns the surface until a later output. */
        qsv_release_pending_surface(qsv);
        qsv->pending_surface = surface;
        surface = NULL;
        return true;
    }
    if (status < 0) {
        set_error(error, error_size, "QSV could not encode a frame (%d)",
                  (int)status);
        goto fail;
    }
    if (syncp != NULL) {
        status = qsv_wait_sync(qsv, syncp);
        if (status < 0) {
            set_error(error, error_size, "QSV synchronization failed (%d)",
                      (int)status);
            goto fail;
        }
    }
    qsv_release_pending_surface(qsv);
    if (syncp == NULL) {
        qsv->pending_surface = surface;
        surface = NULL;
        return true;
    }
    if (surface->FrameInterface != NULL) {
        (void)surface->FrameInterface->Release(surface);
    }
    surface = NULL;
    return qsv_emit_bitstream(qsv, &bitstream, output, opaque, error,
                              error_size);

fail:
    if (mapped && surface != NULL && surface->FrameInterface != NULL &&
        surface->FrameInterface->Unmap != NULL) {
        (void)surface->FrameInterface->Unmap(surface);
    }
    if (surface != NULL) {
        if (surface->FrameInterface != NULL) {
            (void)surface->FrameInterface->Release(surface);
        }
    }
    return false;
}

static bool qsv_flush(void *impl, XGridVideoEncoderOutput output, void *opaque,
                      char *error, size_t error_size)
{
    XGridQsv *qsv = impl;
    mfxBitstream bitstream;
    mfxSyncPoint syncp;
    mfxStatus status;

    if (qsv == NULL || qsv->session == NULL || !qsv->encoder_open) {
        return true;
    }
    for (;;) {
        memset(&bitstream, 0, sizeof(bitstream));
        bitstream.Data = qsv->bitstream_data;
        bitstream.MaxLength = (mfxU32)qsv->bitstream_size;
        syncp = NULL;
        status = qsv->functions.encode_frame_async(qsv->session, NULL, NULL,
                                                   &bitstream, &syncp);
        if (status == MFX_ERR_MORE_DATA) {
            break;
        }
        if (status == MFX_WRN_DEVICE_BUSY) {
            g_usleep(1000);
            continue;
        }
        if (status < 0) {
            set_error(error, error_size, "QSV could not drain the encoder (%d)",
                      (int)status);
            return false;
        }
        if (syncp != NULL) {
            status = qsv_wait_sync(qsv, syncp);
            if (status < 0) {
                set_error(error, error_size, "QSV synchronization failed (%d)",
                          (int)status);
                return false;
            }
            qsv_release_pending_surface(qsv);
            if (!qsv_emit_bitstream(qsv, &bitstream, output, opaque, error,
                                    error_size)) {
                return false;
            }
        }
    }
    qsv_release_pending_surface(qsv);
    return true;
}

static void qsv_request_keyframe(void *impl)
{
    XGridQsv *qsv = impl;

    if (qsv != NULL) {
        qsv->force_key = true;
    }
}

static const uint8_t *qsv_extradata(void *impl, size_t *size)
{
    XGridQsv *qsv = impl;

    if (size != NULL) {
        *size = qsv != NULL ? qsv->avcc_size : 0;
    }
    return qsv != NULL ? qsv->avcc : NULL;
}

static void qsv_close(void *impl);

static const XGridVideoEncoderOps qsv_ops = {
    .encode = qsv_encode,
    .flush = qsv_flush,
    .request_keyframe = qsv_request_keyframe,
    .extradata = qsv_extradata,
    .close = qsv_close,
};

static bool qsv_configure_session(XGridQsv *qsv, char *error, size_t error_size)
{
    mfxVideoParam parameter;
    mfxFrameInfo *frame;
    mfxStatus status;
    mfxU32 buffer_size_kb;
    size_t wanted;
    int qp = qsv_qp(qsv->quality);

    if (qsv->codec == XGRID_VIDEO_CODEC_AV1) {
        qp = MIN(255, qp * 4);
    }

    memset(&parameter, 0, sizeof(parameter));
    parameter.AsyncDepth = 1;
    parameter.IOPattern = MFX_IOPATTERN_IN_SYSTEM_MEMORY;
    frame = &parameter.mfx.FrameInfo;
    frame->FourCC = MFX_FOURCC_NV12;
    frame->Width = (mfxU16)qsv->width;
    frame->Height = (mfxU16)qsv->height;
    frame->CropX = 0;
    frame->CropY = 0;
    frame->CropW = (mfxU16)qsv->width;
    frame->CropH = (mfxU16)qsv->height;
    frame->FrameRateExtN = (mfxU32)qsv->fps;
    frame->FrameRateExtD = 1;
    frame->AspectRatioW = 1;
    frame->AspectRatioH = 1;
    frame->PicStruct = MFX_PICSTRUCT_PROGRESSIVE;
    frame->ChromaFormat = MFX_CHROMAFORMAT_YUV420;
    parameter.mfx.CodecId =
        qsv->codec == XGRID_VIDEO_CODEC_AV1 ? MFX_CODEC_AV1 : MFX_CODEC_AVC;
    parameter.mfx.CodecProfile = qsv->codec == XGRID_VIDEO_CODEC_AV1 ?
                                     MFX_PROFILE_AV1_MAIN :
                                     MFX_PROFILE_AVC_HIGH;
    parameter.mfx.CodecLevel = MFX_LEVEL_UNKNOWN;
    parameter.mfx.TargetUsage = MFX_TARGETUSAGE_BEST_SPEED;
    parameter.mfx.GopPicSize = (mfxU16)MAX(1, qsv->fps);
    parameter.mfx.GopRefDist = 1;
    parameter.mfx.GopOptFlag = MFX_GOP_CLOSED;
    parameter.mfx.IdrInterval = 1;
    parameter.mfx.RateControlMethod = MFX_RATECONTROL_CQP;
    parameter.mfx.QPI = (mfxU16)qp;
    parameter.mfx.QPP = (mfxU16)qp;
    parameter.mfx.QPB = (mfxU16)qp;

    status = qsv->functions.encode_query(qsv->session, &parameter, &parameter);
    if (status < 0) {
        set_error(error, error_size, "QSV rejected the encoder parameters (%d)",
                  (int)status);
        return false;
    }
    status = qsv->functions.encode_init(qsv->session, &parameter);
    if (status < 0) {
        set_error(error, error_size,
                  "QSV could not initialize the encoder (%d)", (int)status);
        return false;
    }
    qsv->encoder_open = true;

    buffer_size_kb = parameter.mfx.BufferSizeInKB;
    {
        mfxVideoParam current;

        memset(&current, 0, sizeof(current));
        if (qsv->functions.encode_get_video_param(qsv->session, &current) >=
                0 &&
            current.mfx.BufferSizeInKB > 0) {
            buffer_size_kb = current.mfx.BufferSizeInKB;
        }
    }
    if (buffer_size_kb == 0) {
        buffer_size_kb = 2048;
    }
    wanted = (size_t)buffer_size_kb * 1024;
    if (wanted < (size_t)qsv->width * (size_t)qsv->height * 2 + (1u << 20)) {
        wanted = (size_t)qsv->width * (size_t)qsv->height * 2 + (1u << 20);
    }
    if (wanted < (1u << 20)) {
        wanted = 1u << 20;
    }
    if (wanted > (64u << 20)) {
        wanted = 64u << 20;
    }
    qsv->bitstream_base = g_malloc0(wanted + 32);
    qsv->bitstream_data =
        (uint8_t *)(((uintptr_t)qsv->bitstream_base + 31u) & ~(uintptr_t)31u);
    qsv->bitstream_size = wanted;
    return true;
}

static bool qsv_load_functions(XGridQsv *qsv, char *error, size_t error_size)
{
    XGridQsvFunctions *functions = &qsv->functions;

    functions->load =
        (XGridMfxLoadFn)xgrid_dynlib_symbol(qsv->library, "MFXLoad");
    functions->unload =
        (XGridMfxUnloadFn)xgrid_dynlib_symbol(qsv->library, "MFXUnload");
    functions->create_config = (XGridMfxCreateConfigFn)xgrid_dynlib_symbol(
        qsv->library, "MFXCreateConfig");
    functions->set_filter_property =
        (XGridMfxSetConfigFilterPropertyFn)xgrid_dynlib_symbol(
            qsv->library, "MFXSetConfigFilterProperty");
    functions->create_session = (XGridMfxCreateSessionFn)xgrid_dynlib_symbol(
        qsv->library, "MFXCreateSession");
    functions->close =
        (XGridMfxCloseFn)xgrid_dynlib_symbol(qsv->library, "MFXClose");
    functions->encode_query = (XGridMfxEncodeQueryFn)xgrid_dynlib_symbol(
        qsv->library, "MFXVideoENCODE_Query");
    functions->encode_init = (XGridMfxEncodeInitFn)xgrid_dynlib_symbol(
        qsv->library, "MFXVideoENCODE_Init");
    functions->encode_close = (XGridMfxEncodeCloseFn)xgrid_dynlib_symbol(
        qsv->library, "MFXVideoENCODE_Close");
    functions->encode_get_video_param =
        (XGridMfxEncodeGetVideoParamFn)xgrid_dynlib_symbol(
            qsv->library, "MFXVideoENCODE_GetVideoParam");
    functions->encode_frame_async =
        (XGridMfxEncodeFrameAsyncFn)xgrid_dynlib_symbol(
            qsv->library, "MFXVideoENCODE_EncodeFrameAsync");
    functions->sync_operation =
        (XGridMfxCoreSyncOperationFn)xgrid_dynlib_symbol(
            qsv->library, "MFXVideoCORE_SyncOperation");
    functions->get_surface_for_encode =
        (XGridMfxMemoryGetSurfaceForEncodeFn)xgrid_dynlib_symbol(
            qsv->library, "MFXMemory_GetSurfaceForEncode");
    if (functions->load == NULL || functions->unload == NULL ||
        functions->create_config == NULL ||
        functions->set_filter_property == NULL ||
        functions->create_session == NULL || functions->close == NULL ||
        functions->encode_query == NULL || functions->encode_init == NULL ||
        functions->encode_close == NULL ||
        functions->encode_get_video_param == NULL ||
        functions->encode_frame_async == NULL ||
        functions->sync_operation == NULL ||
        functions->get_surface_for_encode == NULL) {
        set_error(error, error_size,
                  "the oneVPL dispatcher entry points are missing");
        return false;
    }
    return true;
}

static void qsv_close(void *impl)
{
    XGridQsv *qsv = impl;

    if (qsv == NULL) {
        return;
    }
    qsv_close_session(qsv);
    if (qsv->loader != NULL && qsv->functions.unload != NULL) {
        qsv->functions.unload(qsv->loader);
    }
    xgrid_dynlib_close(qsv->library);
    g_free(qsv->bitstream_base);
    g_free(qsv->avcc);
    g_free(qsv);
}

XGridVideoEncoder *xgrid_qsv_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size)
{
    static const char *const library_names[] = {
#ifdef _WIN32
        "libvpl-2.dll",
        "vpl.dll",
        "libmfx.dll",
#else
        "libvpl.so.2",
        "libvpl.so",
        "libmfx.so.1",
#endif
    };
    XGridQsv *qsv = g_new0(XGridQsv, 1);
    XGridVideoEncoder *encoder = NULL;
    mfxConfig config;
    mfxVariant variant;
    mfxStatus status;
    char last_error[256] = "";
    bool success = false;

    if ((width & 1) != 0 || (height & 1) != 0) {
        set_error(error, error_size,
                  "the QSV encoder needs an even picture size");
        goto fail;
    }
    qsv->codec = codec;
    qsv->width = width;
    qsv->height = height;
    qsv->fps = fps;
    qsv->quality = quality;
    qsv->force_key = true;

    qsv->library =
        xgrid_dynlib_open(library_names, G_N_ELEMENTS(library_names));
    if (qsv->library == NULL) {
        set_error(error, error_size,
                  "the oneVPL dispatcher library is not available");
        goto fail;
    }
    if (!qsv_load_functions(qsv, error, error_size)) {
        goto fail;
    }
    qsv->loader = qsv->functions.load();
    if (qsv->loader == NULL) {
        set_error(error, error_size, "oneVPL could not create a loader");
        goto fail;
    }
    config = qsv->functions.create_config(qsv->loader);
    if (config == NULL) {
        set_error(error, error_size,
                  "oneVPL could not create a loader configuration");
        goto fail;
    }
    memset(&variant, 0, sizeof(variant));
    variant.Version.Version = MFX_VARIANT_VERSION;
    variant.Type = MFX_VARIANT_TYPE_U32;
    variant.Data.U32 = MFX_IMPL_TYPE_HARDWARE;
    status = qsv->functions.set_filter_property(
        config, (const mfxU8 *)"mfxImplDescription.Impl", variant);
    if (status < 0) {
        set_error(error, error_size,
                  "oneVPL could not select a hardware implementation (%d)",
                  (int)status);
        goto fail;
    }

    for (mfxU32 index = 0; index < 16; index++) {
        mfxSession session = NULL;
        char attempt_error[256] = "";

        status = qsv->functions.create_session(qsv->loader, index, &session);
        if (status < 0 || session == NULL) {
            if (index == 0) {
                set_error(error, error_size,
                          "no QSV hardware implementation is available (%d)",
                          (int)status);
            }
            break;
        }
        qsv->session = session;
        qsv->encoder_open = false;
        if (qsv_configure_session(qsv, attempt_error, sizeof(attempt_error))) {
            success = true;
            break;
        }
        if (attempt_error[0] != '\0') {
            snprintf(last_error, sizeof(last_error), "%s", attempt_error);
        }
        qsv_close_session(qsv);
    }
    if (!success) {
        set_error(error, error_size, "%s",
                  last_error[0] != '\0' ? last_error :
                                          "no usable QSV encoder was found");
        goto fail;
    }

    encoder = g_new0(XGridVideoEncoder, 1);
    encoder->ops = &qsv_ops;
    encoder->impl = qsv;
    encoder->info.name =
        codec == XGRID_VIDEO_CODEC_AV1 ? "av1_qsv" : "h264_qsv";
    encoder->info.codec_name = codec == XGRID_VIDEO_CODEC_AV1 ? "av01" : "avc1";
    encoder->info.codec = codec;
    encoder->info.hardware = true;
    return encoder;

fail:
    qsv_close(qsv);
    return NULL;
}

#else

XGridVideoEncoder *xgrid_qsv_encoder_open(int width, int height, int fps,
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
