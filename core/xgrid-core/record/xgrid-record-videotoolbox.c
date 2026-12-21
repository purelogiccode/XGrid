/*
 * XGrid core-side Apple VideoToolbox encoder backend.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * H.264 is encoded by a hardware-accelerated VideoToolbox compression session
 * using an NV12 IOSurface pixel buffer. The session emits AVCC samples and an
 * H.264 format description that is converted to an AVCDecoderConfiguration-
 * Record. Other codecs are rejected so the runtime probe can fall through.
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "xgrid-record-encoder.h"

XGridVideoEncoder *xgrid_videotoolbox_encoder_open(int width, int height,
                                                   int fps, int quality,
                                                   XGridVideoCodec codec,
                                                   char *error,
                                                   size_t error_size);

#ifdef __APPLE__

#include <CoreFoundation/CoreFoundation.h>
#include <CoreMedia/CoreMedia.h>
#include <CoreVideo/CoreVideo.h>
#include <VideoToolbox/VideoToolbox.h>

typedef struct XGridVtSample {
    uint8_t *data;
    size_t size;
    bool keyframe;
} XGridVtSample;

typedef struct XGridVideotoolbox {
    VTCompressionSessionRef session;
    CVPixelBufferRef pixel_buffer;
    GMutex lock;
    GQueue *samples;
    bool failed;
    char failure[256];
    int width;
    int height;
    int fps;
    int quality;
    uint64_t frame_index;
    bool force_key;
    uint8_t *avcc;
    size_t avcc_size;
} XGridVideotoolbox;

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

static void vt_sample_free(gpointer data)
{
    XGridVtSample *sample = data;

    if (sample != NULL) {
        g_free(sample->data);
        g_free(sample);
    }
}

static void vt_fail_locked(XGridVideotoolbox *vt, const char *message)
{
    if (!vt->failed) {
        vt->failed = true;
        snprintf(vt->failure, sizeof(vt->failure), "%s", message);
    }
}

static bool vt_build_extradata_locked(XGridVideotoolbox *vt,
                                      CMFormatDescriptionRef format)
{
    const uint8_t *sps = NULL;
    const uint8_t *pps = NULL;
    size_t sps_size = 0;
    size_t pps_size = 0;
    size_t parameter_count = 0;
    int nal_header_length = 0;
    OSStatus status;

    if (vt->avcc != NULL && vt->avcc_size != 0) {
        return true;
    }
    if (format == NULL ||
        CMFormatDescriptionGetMediaSubType(format) != kCMVideoCodecType_H264) {
        return false;
    }
    status = CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
        format, 0, &sps, &sps_size, &parameter_count, &nal_header_length);
    if (status != noErr || parameter_count < 2 || sps == NULL ||
        sps_size == 0) {
        return false;
    }
    status = CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
        format, 1, &pps, &pps_size, &parameter_count, &nal_header_length);
    if (status != noErr || pps == NULL || pps_size == 0) {
        return false;
    }
    return xgrid_h264_build_avcc(sps, sps_size, pps, pps_size, &vt->avcc,
                                 &vt->avcc_size, NULL, 0);
}

static void vt_output_callback(void *opaque, void *source_frame,
                               OSStatus status, VTEncodeInfoFlags flags,
                               CMSampleBufferRef sample_buffer)
{
    XGridVideotoolbox *vt = opaque;
    CMFormatDescriptionRef format;
    CMBlockBufferRef block;
    CFArrayRef attachments;
    bool keyframe = true;
    size_t size;
    uint8_t *copy;
    OSStatus copy_status;

    (void)source_frame;

    if ((flags & kVTEncodeInfo_FrameDropped) != 0) {
        return;
    }

    if (status != noErr || sample_buffer == NULL) {
        g_mutex_lock(&vt->lock);
        {
            char message[128];

            snprintf(message, sizeof(message),
                     "VideoToolbox could not encode a frame (%d)", (int)status);
            vt_fail_locked(vt, message);
        }
        g_mutex_unlock(&vt->lock);
        return;
    }

    block = CMSampleBufferGetDataBuffer(sample_buffer);
    if (block == NULL) {
        g_mutex_lock(&vt->lock);
        vt_fail_locked(vt, "VideoToolbox returned an empty sample");
        g_mutex_unlock(&vt->lock);
        return;
    }
    size = CMBlockBufferGetDataLength(block);
    if (size == 0) {
        return;
    }
    copy = g_malloc(size);
    copy_status = CMBlockBufferCopyDataBytes(block, 0, size, copy);
    if (copy_status != noErr) {
        g_free(copy);
        g_mutex_lock(&vt->lock);
        vt_fail_locked(vt, "VideoToolbox sample copy failed");
        g_mutex_unlock(&vt->lock);
        return;
    }

    attachments = CMSampleBufferGetSampleAttachmentsArray(sample_buffer, false);
    if (attachments != NULL && CFArrayGetCount(attachments) > 0) {
        CFDictionaryRef dictionary =
            (CFDictionaryRef)CFArrayGetValueAtIndex(attachments, 0);
        CFBooleanRef not_sync =
            CFDictionaryGetValue(dictionary, kCMSampleAttachmentKey_NotSync);

        if (not_sync != NULL && CFBooleanGetValue(not_sync)) {
            keyframe = false;
        }
    }
    format = CMSampleBufferGetFormatDescription(sample_buffer);

    g_mutex_lock(&vt->lock);
    if (!vt_build_extradata_locked(vt, format)) {
        vt_fail_locked(vt, "VideoToolbox did not provide H.264 headers");
        g_mutex_unlock(&vt->lock);
        g_free(copy);
        return;
    }
    {
        XGridVtSample *sample = g_new0(XGridVtSample, 1);

        sample->data = copy;
        sample->size = size;
        sample->keyframe = keyframe;
        g_queue_push_tail(vt->samples, sample);
    }
    g_mutex_unlock(&vt->lock);
}

static bool vt_emit_samples(XGridVideotoolbox *vt,
                            XGridVideoEncoderOutput output, void *opaque,
                            char *error, size_t error_size)
{
    GQueue pending;

    g_queue_init(&pending);
    g_mutex_lock(&vt->lock);
    if (vt->failed) {
        set_error(error, error_size, "%s",
                  vt->failure[0] != '\0' ? vt->failure :
                                           "VideoToolbox encoding failed");
        g_mutex_unlock(&vt->lock);
        return false;
    }
    while (vt->samples->length > 0) {
        g_queue_push_tail(&pending, g_queue_pop_head(vt->samples));
    }
    g_mutex_unlock(&vt->lock);

    while (pending.length > 0) {
        XGridVtSample *sample = g_queue_pop_head(&pending);
        bool ok = true;

        if (output != NULL) {
            ok = output(opaque, sample->data, sample->size, sample->keyframe,
                        error, error_size);
        }
        vt_sample_free(sample);
        if (!ok) {
            g_queue_clear_full(&pending, vt_sample_free);
            return false;
        }
    }
    return true;
}

static void vt_close(void *impl)
{
    XGridVideotoolbox *vt = impl;

    if (vt == NULL) {
        return;
    }
    if (vt->session != NULL) {
        (void)VTCompressionSessionCompleteFrames(vt->session, kCMTimeInvalid);
        VTCompressionSessionInvalidate(vt->session);
        CFRelease(vt->session);
        vt->session = NULL;
    }
    if (vt->pixel_buffer != NULL) {
        CVPixelBufferRelease(vt->pixel_buffer);
        vt->pixel_buffer = NULL;
    }
    g_mutex_lock(&vt->lock);
    g_queue_free_full(vt->samples, vt_sample_free);
    vt->samples = NULL;
    g_mutex_unlock(&vt->lock);
    g_mutex_clear(&vt->lock);
    g_free(vt->avcc);
    g_free(vt);
}

static bool vt_encode(void *impl, const uint8_t *rgb, int source_width,
                      int width, int height, XGridVideoEncoderOutput output,
                      void *opaque, char *error, size_t error_size)
{
    XGridVideotoolbox *vt = impl;
    CFDictionaryRef frame_properties = NULL;
    CMTime presentation_time;
    CMTime duration;
    OSStatus status;
    CVReturn lock_status;
    uint8_t *y;
    uint8_t *uv;
    size_t y_pitch;
    size_t uv_pitch;

    if (vt == NULL || vt->session == NULL) {
        set_error(error, error_size, "the VideoToolbox encoder is not open");
        return false;
    }
    if (width != vt->width || height != vt->height) {
        set_error(error, error_size, "the VideoToolbox picture size changed");
        return false;
    }
    lock_status = CVPixelBufferLockBaseAddress(vt->pixel_buffer, 0);
    if (lock_status != kCVReturnSuccess) {
        set_error(error, error_size,
                  "VideoToolbox could not lock the pixel buffer (%d)",
                  (int)lock_status);
        return false;
    }
    y = CVPixelBufferGetBaseAddressOfPlane(vt->pixel_buffer, 0);
    uv = CVPixelBufferGetBaseAddressOfPlane(vt->pixel_buffer, 1);
    y_pitch = CVPixelBufferGetBytesPerRowOfPlane(vt->pixel_buffer, 0);
    uv_pitch = CVPixelBufferGetBytesPerRowOfPlane(vt->pixel_buffer, 1);
    if (y == NULL || uv == NULL || y_pitch == 0 || uv_pitch == 0) {
        CVPixelBufferUnlockBaseAddress(vt->pixel_buffer, 0);
        set_error(error, error_size,
                  "VideoToolbox pixel buffer has no NV12 planes");
        return false;
    }
    xgrid_rgb_to_nv12_split(rgb, source_width, width, height, y, (int)y_pitch,
                            uv, (int)uv_pitch);
    CVPixelBufferUnlockBaseAddress(vt->pixel_buffer, 0);

    if (vt->force_key) {
        const void *keys[] = { kVTEncodeFrameOptionKey_ForceKeyFrame };
        const void *values[] = { kCFBooleanTrue };

        frame_properties = CFDictionaryCreate(kCFAllocatorDefault, keys, values,
                                              1, &kCFTypeDictionaryKeyCallBacks,
                                              &kCFTypeDictionaryValueCallBacks);
        if (frame_properties == NULL) {
            set_error(error, error_size,
                      "VideoToolbox could not create frame properties");
            return false;
        }
    }

    presentation_time =
        CMTimeMake((int64_t)vt->frame_index, (int32_t)MAX(1, vt->fps));
    duration = CMTimeMake(1, (int32_t)MAX(1, vt->fps));
    status = VTCompressionSessionEncodeFrame(
        vt->session, vt->pixel_buffer, presentation_time, duration,
        frame_properties, (void *)(uintptr_t)vt->frame_index, NULL);
    if (frame_properties != NULL) {
        CFRelease(frame_properties);
    }
    if (status != noErr) {
        set_error(error, error_size,
                  "VideoToolbox could not encode a frame (%d)", (int)status);
        return false;
    }
    vt->frame_index++;
    vt->force_key = false;

    /*
     * Keep the encoder interface synchronous: wait for the frame's output
     * callback before returning so the caller can immediately inspect the
     * session extradata and container state.
     */
    status = VTCompressionSessionCompleteFrames(vt->session, kCMTimeInvalid);
    if (status != noErr) {
        set_error(error, error_size,
                  "VideoToolbox could not complete a frame (%d)", (int)status);
        return false;
    }
    return vt_emit_samples(vt, output, opaque, error, error_size);
}

static bool vt_flush(void *impl, XGridVideoEncoderOutput output, void *opaque,
                     char *error, size_t error_size)
{
    XGridVideotoolbox *vt = impl;
    OSStatus status;

    if (vt == NULL || vt->session == NULL) {
        return true;
    }
    status = VTCompressionSessionCompleteFrames(vt->session, kCMTimeInvalid);
    if (status != noErr) {
        set_error(error, error_size,
                  "VideoToolbox could not flush the encoder (%d)", (int)status);
        return false;
    }
    return vt_emit_samples(vt, output, opaque, error, error_size);
}

static void vt_request_keyframe(void *impl)
{
    XGridVideotoolbox *vt = impl;

    if (vt != NULL) {
        vt->force_key = true;
    }
}

static const uint8_t *vt_extradata(void *impl, size_t *size)
{
    XGridVideotoolbox *vt = impl;

    if (size != NULL) {
        *size = vt != NULL ? vt->avcc_size : 0;
    }
    return vt != NULL ? vt->avcc : NULL;
}

static const XGridVideoEncoderOps vt_ops = {
    .encode = vt_encode,
    .flush = vt_flush,
    .request_keyframe = vt_request_keyframe,
    .extradata = vt_extradata,
    .close = vt_close,
};

static bool vt_set_number_property(VTCompressionSessionRef session,
                                   CFStringRef key, CFNumberType type,
                                   const void *value, char *error,
                                   size_t error_size)
{
    CFNumberRef number = CFNumberCreate(kCFAllocatorDefault, type, value);
    OSStatus status;

    if (number == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not allocate a property value");
        return false;
    }
    status = VTSessionSetProperty(session, key, number);
    CFRelease(number);
    if (status != noErr) {
        set_error(error, error_size,
                  "VideoToolbox rejected an encoder property (%d)",
                  (int)status);
        return false;
    }
    return true;
}

XGridVideoEncoder *xgrid_videotoolbox_encoder_open(int width, int height,
                                                   int fps, int quality,
                                                   XGridVideoCodec codec,
                                                   char *error,
                                                   size_t error_size)
{
    XGridVideotoolbox *vt;
    CFMutableDictionaryRef encoder_spec = NULL;
    CFDictionaryRef empty_attributes = NULL;
    CFDictionaryRef pixel_attributes = NULL;
    OSStatus status;
    int key_interval;
    double bits_per_second;
    int64_t bitrate;
    float expected_rate;

    if (codec != XGRID_VIDEO_CODEC_H264) {
        set_error(error, error_size,
                  "VideoToolbox AV1 encoding is not available");
        return NULL;
    }
    if ((width & 1) != 0 || (height & 1) != 0) {
        set_error(error, error_size,
                  "the VideoToolbox encoder needs an even picture size");
        return NULL;
    }

    vt = g_new0(XGridVideotoolbox, 1);
    vt->width = width;
    vt->height = height;
    vt->fps = fps;
    vt->quality = quality;
    vt->force_key = true;
    g_mutex_init(&vt->lock);
    vt->samples = g_queue_new();

    encoder_spec = CFDictionaryCreateMutable(kCFAllocatorDefault, 0,
                                             &kCFTypeDictionaryKeyCallBacks,
                                             &kCFTypeDictionaryValueCallBacks);
    if (encoder_spec == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not create the encoder specification");
        goto fail;
    }
    CFDictionarySetValue(
        encoder_spec,
        kVTVideoEncoderSpecification_EnableHardwareAcceleratedVideoEncoder,
        kCFBooleanTrue);

    status = VTCompressionSessionCreate(
        kCFAllocatorDefault, width, height, kCMVideoCodecType_H264,
        encoder_spec, NULL, NULL, vt_output_callback, vt, &vt->session);
    CFRelease(encoder_spec);
    encoder_spec = NULL;
    if (status != noErr || vt->session == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not create a compression session (%d)",
                  (int)status);
        goto fail;
    }

    if (VTSessionSetProperty(vt->session, kVTCompressionPropertyKey_RealTime,
                             kCFBooleanTrue) != noErr ||
        VTSessionSetProperty(vt->session,
                             kVTCompressionPropertyKey_AllowFrameReordering,
                             kCFBooleanFalse) != noErr) {
        set_error(error, error_size,
                  "VideoToolbox rejected the low-latency properties");
        goto fail;
    }
    key_interval = MAX(1, fps);
    if (!vt_set_number_property(
            vt->session, kVTCompressionPropertyKey_MaxKeyFrameInterval,
            kCFNumberSInt32Type, &key_interval, error, error_size)) {
        goto fail;
    }
    expected_rate = (float)MAX(1, fps);
    if (!vt_set_number_property(
            vt->session, kVTCompressionPropertyKey_ExpectedFrameRate,
            kCFNumberFloat32Type, &expected_rate, error, error_size)) {
        goto fail;
    }
    status = VTSessionSetProperty(vt->session,
                                  kVTCompressionPropertyKey_ProfileLevel,
                                  kVTProfileLevel_H264_High_AutoLevel);
    if (status != noErr) {
        set_error(error, error_size,
                  "VideoToolbox rejected the H.264 High profile (%d)",
                  (int)status);
        goto fail;
    }
    bits_per_second = (double)width * (double)height * (double)MAX(1, fps) *
                      (0.03 + 0.0015 * (double)quality);
    if (bits_per_second < 500000.0) {
        bits_per_second = 500000.0;
    }
    if (bits_per_second > 50000000.0) {
        bits_per_second = 50000000.0;
    }
    bitrate = (int64_t)bits_per_second;
    {
        CFNumberRef number =
            CFNumberCreate(kCFAllocatorDefault, kCFNumberSInt64Type, &bitrate);

        if (number != NULL) {
            (void)VTSessionSetProperty(
                vt->session, kVTCompressionPropertyKey_AverageBitRate, number);
            CFRelease(number);
        }
    }

    empty_attributes = CFDictionaryCreate(kCFAllocatorDefault, NULL, NULL, 0,
                                          &kCFTypeDictionaryKeyCallBacks,
                                          &kCFTypeDictionaryValueCallBacks);
    if (empty_attributes == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not create pixel buffer attributes");
        goto fail;
    }
    {
        const void *keys[] = { kCVPixelBufferIOSurfacePropertiesKey };
        const void *values[] = { empty_attributes };

        pixel_attributes = CFDictionaryCreate(kCFAllocatorDefault, keys, values,
                                              1, &kCFTypeDictionaryKeyCallBacks,
                                              &kCFTypeDictionaryValueCallBacks);
    }
    CFRelease(empty_attributes);
    empty_attributes = NULL;
    if (pixel_attributes == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not create pixel buffer attributes");
        goto fail;
    }
    status =
        CVPixelBufferCreate(kCFAllocatorDefault, width, height,
                            kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
                            pixel_attributes, &vt->pixel_buffer);
    CFRelease(pixel_attributes);
    pixel_attributes = NULL;
    if (status != kCVReturnSuccess || vt->pixel_buffer == NULL) {
        set_error(error, error_size,
                  "VideoToolbox could not create an NV12 pixel buffer (%d)",
                  (int)status);
        goto fail;
    }

    {
        XGridVideoEncoder *encoder = g_new0(XGridVideoEncoder, 1);

        encoder->ops = &vt_ops;
        encoder->impl = vt;
        encoder->info.name = "h264_videotoolbox";
        encoder->info.codec_name = "avc1";
        encoder->info.codec = XGRID_VIDEO_CODEC_H264;
        encoder->info.hardware = true;
        return encoder;
    }

fail:
    if (encoder_spec != NULL) {
        CFRelease(encoder_spec);
    }
    if (empty_attributes != NULL) {
        CFRelease(empty_attributes);
    }
    if (pixel_attributes != NULL) {
        CFRelease(pixel_attributes);
    }
    vt_close(vt);
    return NULL;
}

#else

XGridVideoEncoder *xgrid_videotoolbox_encoder_open(int width, int height,
                                                   int fps, int quality,
                                                   XGridVideoCodec codec,
                                                   char *error,
                                                   size_t error_size)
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
