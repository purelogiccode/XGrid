/*
 * XGrid core-side NVENC encoder backend.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The backend loads the NVIDIA driver's NVENC and CUDA entry points at
 * runtime, creates a private CUDA context on the encode worker, and feeds
 * NVENC's host-memory NV12 input buffers. No vendor library is linked into
 * the core, so a build on a machine without NVIDIA drivers simply falls
 * through the runtime probe to the next backend.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "xgrid-dynlib.h"
#include "xgrid-record-encoder.h"

XGridVideoEncoder *xgrid_nvenc_encoder_open(int width, int height, int fps,
                                            int quality, XGridVideoCodec codec,
                                            char *error, size_t error_size);

#if defined(_WIN32) || defined(__linux__)

#include "../thirdparty/ffnvcodec/nvEncodeAPI.h"

typedef int XGridCuResult;
typedef int XGridCuDevice;
typedef void *XGridCuContext;

typedef XGridCuResult (*XGridCuInitFn)(unsigned int flags);
typedef XGridCuResult (*XGridCuDeviceGetFn)(XGridCuDevice *device, int ordinal);
typedef XGridCuResult (*XGridCuCtxCreateFn)(XGridCuContext *context,
                                            unsigned int flags,
                                            XGridCuDevice device);
typedef XGridCuResult (*XGridCuCtxDestroyFn)(XGridCuContext context);
typedef XGridCuResult (*XGridCuCtxPushCurrentFn)(XGridCuContext context);
typedef XGridCuResult (*XGridCuCtxPopCurrentFn)(XGridCuContext *context);

typedef NVENCSTATUS (*XGridNvEncodeApiGetMaxVersionFn)(uint32_t *version);
typedef NVENCSTATUS (*XGridNvEncodeApiCreateInstanceFn)(
    NV_ENCODE_API_FUNCTION_LIST *function_list);

typedef struct XGridNvenc {
    void *nvenc_library;
    void *cuda_library;
    XGridCuInitFn cu_init;
    XGridCuDeviceGetFn cu_device_get;
    XGridCuCtxCreateFn cu_ctx_create;
    XGridCuCtxDestroyFn cu_ctx_destroy;
    XGridCuCtxPushCurrentFn cu_ctx_push_current;
    XGridCuCtxPopCurrentFn cu_ctx_pop_current;
    XGridCuContext cu_context;
    NV_ENCODE_API_FUNCTION_LIST nvenc;

    void *encoder;
    NV_ENC_INPUT_PTR input;
    NV_ENC_OUTPUT_PTR output;
    uint32_t width;
    uint32_t height;
    uint32_t pitch;
    int fps;
    int quality;
    XGridVideoCodec codec;
    uint64_t frame_index;
    bool force_idr;
    bool has_context;
    uint8_t *avcc;
    size_t avcc_size;
} XGridNvenc;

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

static bool nvenc_push_context(XGridNvenc *nv)
{
    if (nv->cu_context == NULL || nv->cu_ctx_push_current == NULL) {
        return false;
    }
    return nv->cu_ctx_push_current(nv->cu_context) == 0;
}

static void nvenc_pop_context(XGridNvenc *nv)
{
    XGridCuContext dummy;

    if (nv->cu_ctx_pop_current != NULL) {
        (void)nv->cu_ctx_pop_current(&dummy);
    }
}

static const char *nvenc_status_text(NVENCSTATUS status)
{
    switch (status) {
    case NV_ENC_SUCCESS:
        return "success";
    case NV_ENC_ERR_NO_ENCODE_DEVICE:
        return "no encode device";
    case NV_ENC_ERR_UNSUPPORTED_DEVICE:
        return "unsupported device";
    case NV_ENC_ERR_INVALID_ENCODERDEVICE:
        return "invalid encoder device";
    case NV_ENC_ERR_INVALID_DEVICE:
        return "invalid device";
    case NV_ENC_ERR_DEVICE_NOT_EXIST:
        return "device not present";
    case NV_ENC_ERR_INVALID_PARAM:
        return "invalid parameter";
    case NV_ENC_ERR_INVALID_CALL:
        return "invalid call";
    case NV_ENC_ERR_OUT_OF_MEMORY:
        return "out of memory";
    case NV_ENC_ERR_ENCODER_NOT_INITIALIZED:
        return "encoder not initialized";
    case NV_ENC_ERR_UNSUPPORTED_PARAM:
        return "unsupported parameter";
    case NV_ENC_ERR_GENERIC:
        return "generic error";
    case NV_ENC_ERR_INCOMPATIBLE_CLIENT_KEY:
        return "incompatible client key";
    case NV_ENC_ERR_UNIMPLEMENTED:
        return "unimplemented";
    case NV_ENC_ERR_ENCODER_BUSY:
        return "encoder busy";
    default:
        return "NVENC error";
    }
}

static bool nvenc_has_codec(XGridNvenc *nv, const GUID *want)
{
    uint32_t count = 0;
    GUID *guids;
    bool found = false;

    if (nv->nvenc.nvEncGetEncodeGUIDCount == NULL ||
        nv->nvenc.nvEncGetEncodeGUIDs == NULL) {
        return false;
    }
    if (nv->nvenc.nvEncGetEncodeGUIDCount(nv->encoder, &count) !=
            NV_ENC_SUCCESS ||
        count == 0) {
        return false;
    }
    guids = g_new0(GUID, count);
    if (nv->nvenc.nvEncGetEncodeGUIDs(nv->encoder, guids, count, &count) ==
        NV_ENC_SUCCESS) {
        for (uint32_t i = 0; i < count; i++) {
            if (memcmp(&guids[i], want, sizeof(GUID)) == 0) {
                found = true;
                break;
            }
        }
    }
    g_free(guids);
    return found;
}

static int nvenc_qp(int quality, XGridVideoCodec codec)
{
    int crf = 43 - (quality * 25) / 100;

    if (crf < 18) {
        crf = 18;
    }
    if (crf > 40) {
        crf = 40;
    }
    return codec == XGRID_VIDEO_CODEC_AV1 ? crf * 4 : crf;
}

static void nvenc_close(void *impl)
{
    XGridNvenc *nv = impl;

    if (nv == NULL) {
        return;
    }
    if (nv->nvenc.nvEncDestroyEncoder != NULL && nv->encoder != NULL) {
        (void)nvenc_push_context(nv);
        if (nv->input != NULL && nv->nvenc.nvEncDestroyInputBuffer != NULL) {
            (void)nv->nvenc.nvEncDestroyInputBuffer(nv->encoder, nv->input);
        }
        if (nv->output != NULL &&
            nv->nvenc.nvEncDestroyBitstreamBuffer != NULL) {
            (void)nv->nvenc.nvEncDestroyBitstreamBuffer(nv->encoder,
                                                        nv->output);
        }
        (void)nv->nvenc.nvEncDestroyEncoder(nv->encoder);
        nvenc_pop_context(nv);
    }
    if (nv->cu_ctx_destroy != NULL && nv->cu_context != NULL) {
        (void)nv->cu_ctx_destroy(nv->cu_context);
    }
    xgrid_dynlib_close(nv->nvenc_library);
    xgrid_dynlib_close(nv->cuda_library);
    g_free(nv->avcc);
    g_free(nv);
}

static bool nvenc_update_extradata(XGridNvenc *nv, char *error,
                                   size_t error_size)
{
    uint8_t header[NV_MAX_SEQ_HDR_LEN];
    NV_ENC_SEQUENCE_PARAM_PAYLOAD payload;

    if (nv->avcc != NULL && nv->avcc_size > 0) {
        return true;
    }
    memset(&payload, 0, sizeof(payload));
    memset(header, 0, sizeof(header));
    payload.version = NV_ENC_SEQUENCE_PARAM_PAYLOAD_VER;
    payload.spsppsBuffer = header;
    payload.inBufferSize = (uint32_t)sizeof(header);
    uint32_t out_size = 0;
    payload.outSPSPPSPayloadSize = &out_size;
    if (nv->nvenc.nvEncGetSequenceParams != NULL &&
        nv->nvenc.nvEncGetSequenceParams(nv->encoder, &payload) ==
            NV_ENC_SUCCESS &&
        out_size > 0 && out_size <= sizeof(header)) {
        if (nv->codec == XGRID_VIDEO_CODEC_H264) {
            if (xgrid_h264_avcc_from_annexb(header, out_size, &nv->avcc,
                                            &nv->avcc_size, error,
                                            error_size)) {
                return true;
            }
        } else if (xgrid_av1_build_av1c(header, out_size, &nv->avcc,
                                        &nv->avcc_size, error, error_size)) {
            return true;
        }
    }
    if (nv->avcc != NULL && nv->avcc_size > 0) {
        return true;
    }
    set_error(error, error_size,
              "NVENC did not provide codec configuration headers");
    return false;
}

static bool nvenc_encode(void *impl, const uint8_t *rgb, int source_width,
                         int width, int height, XGridVideoEncoderOutput output,
                         void *opaque, char *error, size_t error_size)
{
    XGridNvenc *nv = impl;
    NV_ENC_LOCK_INPUT_BUFFER lock_input;
    NV_ENC_PIC_PARAMS pic;
    NVENCSTATUS status;
    bool pushed = false;

    if (nv == NULL || nv->encoder == NULL) {
        set_error(error, error_size, "the NVENC encoder is not open");
        return false;
    }
    if ((uint32_t)width != nv->width || (uint32_t)height != nv->height) {
        set_error(error, error_size, "the NVENC picture size changed");
        return false;
    }

    pushed = nvenc_push_context(nv);
    if (!pushed) {
        set_error(error, error_size, "could not enter the CUDA context");
        return false;
    }

    memset(&lock_input, 0, sizeof(lock_input));
    lock_input.version = NV_ENC_LOCK_INPUT_BUFFER_VER;
    lock_input.inputBuffer = nv->input;
    status = nv->nvenc.nvEncLockInputBuffer(nv->encoder, &lock_input);
    if (status != NV_ENC_SUCCESS) {
        set_error(error, error_size,
                  "could not lock the NVENC input buffer: %s",
                  nvenc_status_text(status));
        nvenc_pop_context(nv);
        return false;
    }
    nv->pitch = lock_input.pitch;
    xgrid_rgb_to_nv12(rgb, source_width, width, height,
                      lock_input.bufferDataPtr, (int)lock_input.pitch);
    status = nv->nvenc.nvEncUnlockInputBuffer(nv->encoder, nv->input);
    if (status != NV_ENC_SUCCESS) {
        set_error(error, error_size,
                  "could not unlock the NVENC input buffer: %s",
                  nvenc_status_text(status));
        nvenc_pop_context(nv);
        return false;
    }

    memset(&pic, 0, sizeof(pic));
    pic.version = NV_ENC_PIC_PARAMS_VER;
    pic.inputWidth = nv->width;
    pic.inputHeight = nv->height;
    pic.inputPitch = nv->pitch;
    pic.inputBuffer = nv->input;
    pic.outputBitstream = nv->output;
    pic.bufferFmt = NV_ENC_BUFFER_FORMAT_NV12;
    pic.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
    pic.inputTimeStamp = nv->frame_index++;
    pic.inputDuration = 1;
    if (nv->force_idr) {
        pic.encodePicFlags |= NV_ENC_PIC_FLAG_FORCEIDR;
        if (nv->codec == XGRID_VIDEO_CODEC_H264) {
            pic.encodePicFlags |= NV_ENC_PIC_FLAG_OUTPUT_SPSPPS;
        }
        nv->force_idr = false;
    }

    status = nv->nvenc.nvEncEncodePicture(nv->encoder, &pic);
    if (status == NV_ENC_ERR_NEED_MORE_INPUT) {
        nvenc_pop_context(nv);
        return true;
    }
    if (status != NV_ENC_SUCCESS) {
        set_error(error, error_size, "NVENC could not encode a frame: %s",
                  nvenc_status_text(status));
        nvenc_pop_context(nv);
        return false;
    }

    NV_ENC_LOCK_BITSTREAM lock_bitstream;
    memset(&lock_bitstream, 0, sizeof(lock_bitstream));
    lock_bitstream.version = NV_ENC_LOCK_BITSTREAM_VER;
    lock_bitstream.outputBitstream = nv->output;
    lock_bitstream.doNotWait = 0;
    status = nv->nvenc.nvEncLockBitstream(nv->encoder, &lock_bitstream);
    if (status != NV_ENC_SUCCESS) {
        set_error(error, error_size, "could not lock the NVENC bitstream: %s",
                  nvenc_status_text(status));
        nvenc_pop_context(nv);
        return false;
    }

    bool ok = true;
    if (lock_bitstream.bitstreamSizeInBytes > 0) {
        if (nv->codec == XGRID_VIDEO_CODEC_H264) {
            uint8_t *sample = NULL;
            size_t sample_size = 0;
            bool keyframe = lock_bitstream.pictureType == NV_ENC_PIC_TYPE_IDR;
            if (!xgrid_h264_annexb_to_avcc(
                    lock_bitstream.bitstreamBufferPtr,
                    lock_bitstream.bitstreamSizeInBytes, &sample, &sample_size,
                    &keyframe, NULL, NULL, NULL, NULL, error, error_size)) {
                ok = false;
            } else {
                if (!nvenc_update_extradata(nv, error, error_size)) {
                    ok = false;
                } else if (output != NULL) {
                    ok = output(opaque, sample, sample_size, keyframe, error,
                                error_size);
                }
                g_free(sample);
            }
        } else if (output != NULL) {
            bool keyframe = lock_bitstream.pictureType == NV_ENC_PIC_TYPE_IDR ||
                            lock_bitstream.pictureType == NV_ENC_PIC_TYPE_I;
            if (nv->avcc == NULL) {
                set_error(error, error_size,
                          "NVENC did not provide AV1 configuration");
                ok = false;
            } else {
                ok = output(opaque, lock_bitstream.bitstreamBufferPtr,
                            lock_bitstream.bitstreamSizeInBytes, keyframe,
                            error, error_size);
            }
        }
    }
    (void)nv->nvenc.nvEncUnlockBitstream(nv->encoder, nv->output);
    nvenc_pop_context(nv);
    return ok;
}

static bool nvenc_flush(void *impl, XGridVideoEncoderOutput output,
                        void *opaque, char *error, size_t error_size)
{
    (void)impl;
    (void)output;
    (void)opaque;
    (void)error;
    (void)error_size;
    return true;
}

static void nvenc_request_keyframe(void *impl)
{
    XGridNvenc *nv = impl;

    if (nv != NULL) {
        nv->force_idr = true;
    }
}

static const uint8_t *nvenc_extradata(void *impl, size_t *size)
{
    XGridNvenc *nv = impl;

    if (size != NULL) {
        *size = nv != NULL ? nv->avcc_size : 0;
    }
    return nv != NULL ? nv->avcc : NULL;
}

static const XGridVideoEncoderOps nvenc_ops = {
    .encode = nvenc_encode,
    .flush = nvenc_flush,
    .request_keyframe = nvenc_request_keyframe,
    .extradata = nvenc_extradata,
    .close = nvenc_close,
};

XGridVideoEncoder *xgrid_nvenc_encoder_open(int width, int height, int fps,
                                            int quality, XGridVideoCodec codec,
                                            char *error, size_t error_size)
{
    static const char *const nvenc_names[] = {
#ifdef _WIN32
        "nvEncodeAPI64.dll",
        "nvEncodeAPI.dll",
#else
        "libnvidia-encode.so.1",
        "libnvidia-encode.so",
#endif
    };
    static const char *const cuda_names[] = {
#ifdef _WIN32
        "nvcuda.dll",
#else
        "libcuda.so.1",
        "libcuda.so",
#endif
    };
    XGridNvenc *nv = g_new0(XGridNvenc, 1);
    XGridVideoEncoder *result = NULL;
    XGridNvEncodeApiGetMaxVersionFn get_max_version = NULL;
    XGridNvEncodeApiCreateInstanceFn create_instance = NULL;
    uint32_t max_version = 0;
    NVENCSTATUS nv_status;
    NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS session;
    GUID codec_guid;
    NV_ENC_PRESET_CONFIG preset;
    NV_ENC_CONFIG config;
    NV_ENC_INITIALIZE_PARAMS init;
    NV_ENC_CREATE_INPUT_BUFFER create_input;
    NV_ENC_CREATE_BITSTREAM_BUFFER create_output;

    nv->codec = codec;
    nv->width = (uint32_t)width;
    nv->height = (uint32_t)height;
    nv->fps = fps;
    nv->quality = quality;
    nv->force_idr = true;

    if (codec == XGRID_VIDEO_CODEC_AV1) {
        /* AV1 is only offered when the driver reports an AV1 encoder. */
    }
    nv->nvenc_library =
        xgrid_dynlib_open(nvenc_names, G_N_ELEMENTS(nvenc_names));
    if (nv->nvenc_library == NULL) {
        set_error(error, error_size, "NVENC library is not available");
        goto fail;
    }
    nv->cuda_library = xgrid_dynlib_open(cuda_names, G_N_ELEMENTS(cuda_names));
    if (nv->cuda_library == NULL) {
        set_error(error, error_size, "CUDA driver library is not available");
        goto fail;
    }
    nv->cu_init =
        (XGridCuInitFn)xgrid_dynlib_symbol(nv->cuda_library, "cuInit");
    nv->cu_device_get = (XGridCuDeviceGetFn)xgrid_dynlib_symbol(
        nv->cuda_library, "cuDeviceGet");
    nv->cu_ctx_create = (XGridCuCtxCreateFn)xgrid_dynlib_symbol(
        nv->cuda_library, "cuCtxCreate_v2");
    if (nv->cu_ctx_create == NULL) {
        nv->cu_ctx_create = (XGridCuCtxCreateFn)xgrid_dynlib_symbol(
            nv->cuda_library, "cuCtxCreate");
    }
    nv->cu_ctx_destroy = (XGridCuCtxDestroyFn)xgrid_dynlib_symbol(
        nv->cuda_library, "cuCtxDestroy_v2");
    if (nv->cu_ctx_destroy == NULL) {
        nv->cu_ctx_destroy = (XGridCuCtxDestroyFn)xgrid_dynlib_symbol(
            nv->cuda_library, "cuCtxDestroy");
    }
    nv->cu_ctx_push_current = (XGridCuCtxPushCurrentFn)xgrid_dynlib_symbol(
        nv->cuda_library, "cuCtxPushCurrent_v2");
    nv->cu_ctx_pop_current = (XGridCuCtxPopCurrentFn)xgrid_dynlib_symbol(
        nv->cuda_library, "cuCtxPopCurrent_v2");
    if (!nv->cu_init || !nv->cu_device_get || !nv->cu_ctx_create ||
        !nv->cu_ctx_destroy || !nv->cu_ctx_push_current ||
        !nv->cu_ctx_pop_current) {
        set_error(error, error_size, "CUDA driver entry points are missing");
        goto fail;
    }
    get_max_version = (XGridNvEncodeApiGetMaxVersionFn)xgrid_dynlib_symbol(
        nv->nvenc_library, "NvEncodeAPIGetMaxSupportedVersion");
    create_instance = (XGridNvEncodeApiCreateInstanceFn)xgrid_dynlib_symbol(
        nv->nvenc_library, "NvEncodeAPICreateInstance");
    if (!get_max_version || !create_instance) {
        set_error(error, error_size, "NVENC API entry points are missing");
        goto fail;
    }
    if (get_max_version(&max_version) != NV_ENC_SUCCESS ||
        max_version < NVENCAPI_VERSION) {
        set_error(error, error_size,
                  "the installed NVIDIA driver is too old for NVENC");
        goto fail;
    }
    memset(&nv->nvenc, 0, sizeof(nv->nvenc));
    nv->nvenc.version = NV_ENCODE_API_FUNCTION_LIST_VER;
    nv_status = create_instance(&nv->nvenc);
    if (nv_status != NV_ENC_SUCCESS) {
        set_error(error, error_size, "could not create the NVENC instance: %s",
                  nvenc_status_text(nv_status));
        goto fail;
    }

    if (nv->cu_init(0) != 0) {
        set_error(error, error_size, "CUDA initialization failed");
        goto fail;
    }
    XGridCuDevice cu_device = 0;
    if (nv->cu_device_get(&cu_device, 0) != 0) {
        set_error(error, error_size, "no CUDA device is available");
        goto fail;
    }
    if (nv->cu_ctx_create(&nv->cu_context, 0, cu_device) != 0 ||
        nv->cu_context == NULL) {
        set_error(error, error_size, "could not create the CUDA context");
        goto fail;
    }
    nv->has_context = true;
    nvenc_pop_context(nv);

    if (!nvenc_push_context(nv)) {
        set_error(error, error_size, "could not enter the CUDA context");
        goto fail;
    }
    memset(&session, 0, sizeof(session));
    session.version = NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER;
    session.deviceType = NV_ENC_DEVICE_TYPE_CUDA;
    session.device = nv->cu_context;
    session.apiVersion = NVENCAPI_VERSION;
    nv_status = nv->nvenc.nvEncOpenEncodeSessionEx(&session, &nv->encoder);
    if (nv_status != NV_ENC_SUCCESS || nv->encoder == NULL) {
        set_error(error, error_size,
                  "could not open the NVENC encode session: %s",
                  nvenc_status_text(nv_status));
        nvenc_pop_context(nv);
        goto fail;
    }

    codec_guid = codec == XGRID_VIDEO_CODEC_AV1 ? NV_ENC_CODEC_AV1_GUID :
                                                  NV_ENC_CODEC_H264_GUID;
    if (!nvenc_has_codec(nv, &codec_guid)) {
        set_error(error, error_size,
                  "the NVIDIA GPU does not support this encoder");
        nvenc_pop_context(nv);
        goto fail;
    }

    memset(&preset, 0, sizeof(preset));
    preset.version = NV_ENC_PRESET_CONFIG_VER;
    preset.presetCfg.version = NV_ENC_CONFIG_VER;
    nv_status = nv->nvenc.nvEncGetEncodePresetConfigEx(
        nv->encoder, codec_guid, NV_ENC_PRESET_P4_GUID,
        NV_ENC_TUNING_INFO_LOW_LATENCY, &preset);
    if (nv_status != NV_ENC_SUCCESS) {
        set_error(error, error_size,
                  "could not query the NVENC preset configuration: %s",
                  nvenc_status_text(nv_status));
        nvenc_pop_context(nv);
        goto fail;
    }
    config = preset.presetCfg;
    config.version = NV_ENC_CONFIG_VER;
    config.profileGUID = codec == XGRID_VIDEO_CODEC_AV1 ?
                             NV_ENC_AV1_PROFILE_MAIN_GUID :
                             NV_ENC_H264_PROFILE_HIGH_GUID;
    config.gopLength = (uint32_t)MAX(1, fps);
    config.frameIntervalP = 1;
    config.frameFieldMode = NV_ENC_PARAMS_FRAME_FIELD_MODE_FRAME;
    config.rcParams.rateControlMode = NV_ENC_PARAMS_RC_CONSTQP;
    config.rcParams.constQP.qpInterP = (uint32_t)nvenc_qp(quality, codec);
    config.rcParams.constQP.qpInterB = config.rcParams.constQP.qpInterP;
    config.rcParams.constQP.qpIntra = config.rcParams.constQP.qpInterP;
    config.rcParams.enableLookahead = 0;
    config.rcParams.zeroReorderDelay = 1;
    config.rcParams.multiPass = NV_ENC_MULTI_PASS_DISABLED;
    if (codec == XGRID_VIDEO_CODEC_H264) {
        config.encodeCodecConfig.h264Config.idrPeriod = (uint32_t)MAX(1, fps);
        config.encodeCodecConfig.h264Config.outputAUD = 0;
        config.encodeCodecConfig.h264Config.repeatSPSPPS = 1;
        config.encodeCodecConfig.h264Config.chromaFormatIDC = 1;
        config.encodeCodecConfig.h264Config.outputBitDepth = NV_ENC_BIT_DEPTH_8;
        config.encodeCodecConfig.h264Config.inputBitDepth = NV_ENC_BIT_DEPTH_8;
    } else {
        config.encodeCodecConfig.av1Config.idrPeriod = (uint32_t)MAX(1, fps);
        config.encodeCodecConfig.av1Config.chromaFormatIDC = 1;
        config.encodeCodecConfig.av1Config.outputAnnexBFormat = 0;
        config.encodeCodecConfig.av1Config.repeatSeqHdr = 1;
        config.encodeCodecConfig.av1Config.matrixCoefficients =
            NV_ENC_VUI_MATRIX_COEFFS_BT709;
        config.encodeCodecConfig.av1Config.outputBitDepth = NV_ENC_BIT_DEPTH_8;
        config.encodeCodecConfig.av1Config.inputBitDepth = NV_ENC_BIT_DEPTH_8;
    }

    memset(&init, 0, sizeof(init));
    init.version = NV_ENC_INITIALIZE_PARAMS_VER;
    init.encodeGUID = codec_guid;
    init.presetGUID = NV_ENC_PRESET_P4_GUID;
    init.encodeWidth = (uint32_t)width;
    init.encodeHeight = (uint32_t)height;
    init.darWidth = (uint32_t)width;
    init.darHeight = (uint32_t)height;
    init.frameRateNum = (uint32_t)fps;
    init.frameRateDen = 1;
    init.enablePTD = 1;
    init.enableEncodeAsync = 0;
    init.tuningInfo = NV_ENC_TUNING_INFO_LOW_LATENCY;
    init.encodeConfig = &config;
    nv_status = nv->nvenc.nvEncInitializeEncoder(nv->encoder, &init);
    if (nv_status != NV_ENC_SUCCESS) {
        set_error(error, error_size,
                  "could not initialize the NVENC encoder: %s",
                  nvenc_status_text(nv_status));
        nvenc_pop_context(nv);
        goto fail;
    }

    memset(&create_input, 0, sizeof(create_input));
    create_input.version = NV_ENC_CREATE_INPUT_BUFFER_VER;
    create_input.width = (uint32_t)width;
    create_input.height = (uint32_t)height;
    create_input.bufferFmt = NV_ENC_BUFFER_FORMAT_NV12;
    nv_status = nv->nvenc.nvEncCreateInputBuffer(nv->encoder, &create_input);
    if (nv_status != NV_ENC_SUCCESS || create_input.inputBuffer == NULL) {
        set_error(error, error_size,
                  "could not create the NVENC input buffer: %s",
                  nvenc_status_text(nv_status));
        nvenc_pop_context(nv);
        goto fail;
    }
    nv->input = create_input.inputBuffer;

    memset(&create_output, 0, sizeof(create_output));
    create_output.version = NV_ENC_CREATE_BITSTREAM_BUFFER_VER;
    nv_status =
        nv->nvenc.nvEncCreateBitstreamBuffer(nv->encoder, &create_output);
    if (nv_status != NV_ENC_SUCCESS || create_output.bitstreamBuffer == NULL) {
        set_error(error, error_size,
                  "could not create the NVENC bitstream buffer: %s",
                  nvenc_status_text(nv_status));
        nvenc_pop_context(nv);
        goto fail;
    }
    nv->output = create_output.bitstreamBuffer;

    if (!nvenc_update_extradata(nv, error, error_size)) {
        nvenc_pop_context(nv);
        goto fail;
    }

    nvenc_pop_context(nv);

    result = g_new0(XGridVideoEncoder, 1);
    result->ops = &nvenc_ops;
    result->impl = nv;
    result->info.name =
        codec == XGRID_VIDEO_CODEC_AV1 ? "av1_nvenc" : "h264_nvenc";
    result->info.codec_name = codec == XGRID_VIDEO_CODEC_AV1 ? "av01" : "avc1";
    result->info.codec = codec;
    result->info.hardware = true;
    return result;

fail:
    nvenc_close(nv);
    return NULL;
}

#else

XGridVideoEncoder *xgrid_nvenc_encoder_open(int width, int height, int fps,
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
