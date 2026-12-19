/*
 * XGrid core-side video encoder selection and shared bitstream helpers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <string.h>

#include "xgrid-record-encoder.h"

/* Backend constructors live in their own translation units. */
XGridVideoEncoder *xgrid_x264_encoder_open(int width, int height, int fps,
                                           int quality, char *error,
                                           size_t error_size);
XGridVideoEncoder *xgrid_nvenc_encoder_open(int width, int height, int fps,
                                            int quality, XGridVideoCodec codec,
                                            char *error, size_t error_size);
XGridVideoEncoder *xgrid_amf_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);
XGridVideoEncoder *xgrid_qsv_encoder_open(int width, int height, int fps,
                                          int quality, XGridVideoCodec codec,
                                          char *error, size_t error_size);
XGridVideoEncoder *xgrid_videotoolbox_encoder_open(int width, int height,
                                                   int fps, int quality,
                                                   XGridVideoCodec codec,
                                                   char *error,
                                                   size_t error_size);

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

typedef XGridVideoEncoder *(*XGridHardwareOpen)(int width, int height, int fps,
                                                int quality,
                                                XGridVideoCodec codec,
                                                char *error, size_t error_size);

static bool try_hardware(XGridVideoEncoder **encoder, XGridHardwareOpen open,
                         int width, int height, int fps, int quality,
                         XGridVideoCodec codec, char *probe_error,
                         size_t probe_error_size)
{
    char error[256] = "";

    *encoder = open(width, height, fps, quality, codec, error, sizeof(error));
    if (*encoder != NULL) {
        return true;
    }
    if (error[0] != '\0' && probe_error != NULL && probe_error_size > 0 &&
        probe_error[0] == '\0') {
        snprintf(probe_error, probe_error_size, "%s", error);
    }
    return false;
}

XGridVideoEncoder *
xgrid_video_encoder_open(int width, int height, int fps, int quality,
                         XGridRecordEncoderPreference preference, char *error,
                         size_t error_size)
{
    XGridVideoEncoder *encoder = NULL;
    char probe_error[256] = "";

    if (preference == XGRID_RECORD_ENCODER_SOFTWARE) {
        return xgrid_x264_encoder_open(width, height, fps, quality, error,
                                       error_size);
    }

    if (preference == XGRID_RECORD_ENCODER_AUTO ||
        preference == XGRID_RECORD_ENCODER_HARDWARE ||
        preference == XGRID_RECORD_ENCODER_AV1) {
        XGridVideoCodec codec = preference == XGRID_RECORD_ENCODER_AV1 ?
                                    XGRID_VIDEO_CODEC_AV1 :
                                    XGRID_VIDEO_CODEC_H264;

        if (try_hardware(&encoder, xgrid_nvenc_encoder_open, width, height, fps,
                         quality, codec, probe_error, sizeof(probe_error))) {
            return encoder;
        }
        if (try_hardware(&encoder, xgrid_amf_encoder_open, width, height, fps,
                         quality, codec, probe_error, sizeof(probe_error))) {
            return encoder;
        }
        if (try_hardware(&encoder, xgrid_qsv_encoder_open, width, height, fps,
                         quality, codec, probe_error, sizeof(probe_error))) {
            return encoder;
        }
        if (try_hardware(&encoder, xgrid_videotoolbox_encoder_open, width,
                         height, fps, quality, codec, probe_error,
                         sizeof(probe_error))) {
            return encoder;
        }
    } else {
        XGridHardwareOpen open = NULL;

        switch (preference) {
        case XGRID_RECORD_ENCODER_NVENC:
            open = xgrid_nvenc_encoder_open;
            break;
        case XGRID_RECORD_ENCODER_AMF:
            open = xgrid_amf_encoder_open;
            break;
        case XGRID_RECORD_ENCODER_QSV:
            open = xgrid_qsv_encoder_open;
            break;
        case XGRID_RECORD_ENCODER_VIDEOTOOLBOX:
            open = xgrid_videotoolbox_encoder_open;
            break;
        default:
            break;
        }
        if (open != NULL && try_hardware(&encoder, open, width, height, fps,
                                         quality, XGRID_VIDEO_CODEC_H264,
                                         probe_error, sizeof(probe_error))) {
            return encoder;
        }
    }

    encoder =
        xgrid_x264_encoder_open(width, height, fps, quality, error, error_size);
    if (encoder == NULL && probe_error[0] != '\0' && error != NULL &&
        error_size > 0) {
        char software_error[256];

        snprintf(software_error, sizeof(software_error), "%s", error);
        snprintf(error, error_size, "%s; software fallback: %s", probe_error,
                 software_error);
    }
    return encoder;
}

bool xgrid_video_encoder_encode(XGridVideoEncoder *encoder, const uint8_t *rgb,
                                int source_width, int width, int height,
                                XGridVideoEncoderOutput output, void *opaque,
                                char *error, size_t error_size)
{
    if (encoder == NULL || encoder->ops == NULL ||
        encoder->ops->encode == NULL) {
        set_error(error, error_size, "the video encoder is not open");
        return false;
    }
    return encoder->ops->encode(encoder->impl, rgb, source_width, width, height,
                                output, opaque, error, error_size);
}

bool xgrid_video_encoder_flush(XGridVideoEncoder *encoder,
                               XGridVideoEncoderOutput output, void *opaque,
                               char *error, size_t error_size)
{
    if (encoder == NULL || encoder->ops == NULL) {
        return true;
    }
    if (encoder->ops->flush == NULL) {
        return true;
    }
    return encoder->ops->flush(encoder->impl, output, opaque, error,
                               error_size);
}

void xgrid_video_encoder_request_keyframe(XGridVideoEncoder *encoder)
{
    if (encoder != NULL && encoder->ops != NULL &&
        encoder->ops->request_keyframe != NULL) {
        encoder->ops->request_keyframe(encoder->impl);
    }
}

const uint8_t *xgrid_video_encoder_extradata(XGridVideoEncoder *encoder,
                                             size_t *size)
{
    if (size != NULL) {
        *size = 0;
    }
    if (encoder == NULL || encoder->ops == NULL ||
        encoder->ops->extradata == NULL) {
        return NULL;
    }
    return encoder->ops->extradata(encoder->impl, size);
}

void xgrid_video_encoder_close(XGridVideoEncoder *encoder)
{
    if (encoder == NULL) {
        return;
    }
    if (encoder->ops != NULL && encoder->ops->close != NULL) {
        encoder->ops->close(encoder->impl);
    }
    g_free(encoder);
}

static uint8_t clamp_byte(int value)
{
    if (value < 0) {
        return 0;
    }
    if (value > 255) {
        return 255;
    }
    return (uint8_t)value;
}

void xgrid_rgb_to_i420(const uint8_t *rgb, int source_width, int width,
                       int height, uint8_t *y, int y_stride, uint8_t *u,
                       int u_stride, uint8_t *v, int v_stride)
{
    for (int row = 0; row < height; row += 2) {
        int rows = MIN(2, height - row);

        for (int column = 0; column < width; column += 2) {
            int columns = MIN(2, width - column);
            int count = rows * columns;
            int r_sum = 0;
            int g_sum = 0;
            int b_sum = 0;

            for (int dy = 0; dy < rows; dy++) {
                const uint8_t *source =
                    rgb + ((size_t)(row + dy) * source_width + column) * 3;
                uint8_t *target = y + (row + dy) * y_stride + column;

                for (int dx = 0; dx < columns; dx++) {
                    int r = source[dx * 3 + 0];
                    int g_pixel = source[dx * 3 + 1];
                    int b = source[dx * 3 + 2];
                    int luma =
                        ((66 * r + 129 * g_pixel + 25 * b + 128) >> 8) + 16;

                    target[dx] = clamp_byte(luma);
                    r_sum += r;
                    g_sum += g_pixel;
                    b_sum += b;
                }
            }

            int u_value =
                ((-38 * r_sum - 74 * g_sum + 112 * b_sum + 128 * count) /
                 (256 * count)) +
                128;
            int v_value =
                ((112 * r_sum - 94 * g_sum - 18 * b_sum + 128 * count) /
                 (256 * count)) +
                128;

            u[(row / 2) * u_stride + column / 2] = clamp_byte(u_value);
            v[(row / 2) * v_stride + column / 2] = clamp_byte(v_value);
        }
    }
}

void xgrid_rgb_to_nv12_split(const uint8_t *rgb, int source_width, int width,
                             int height, uint8_t *y, int y_stride, uint8_t *uv,
                             int uv_stride)
{
    for (int row = 0; row < height; row++) {
        uint8_t *target = y + (size_t)row * y_stride;

        for (int column = 0; column < width; column++) {
            const uint8_t *source =
                rgb + ((size_t)row * source_width + column) * 3;
            int r = source[0];
            int g_pixel = source[1];
            int b = source[2];
            int luma = ((66 * r + 129 * g_pixel + 25 * b + 128) >> 8) + 16;

            target[column] = clamp_byte(luma);
        }
    }

    for (int row = 0; row < height; row += 2) {
        int rows = MIN(2, height - row);
        uint8_t *target = uv + (size_t)(row / 2) * uv_stride;

        for (int column = 0; column < width; column += 2) {
            int columns = MIN(2, width - column);
            int count = rows * columns;
            int r_sum = 0;
            int g_sum = 0;
            int b_sum = 0;

            for (int dy = 0; dy < rows; dy++) {
                const uint8_t *source =
                    rgb + ((size_t)(row + dy) * source_width + column) * 3;

                for (int dx = 0; dx < columns; dx++) {
                    r_sum += source[dx * 3 + 0];
                    g_sum += source[dx * 3 + 1];
                    b_sum += source[dx * 3 + 2];
                }
            }

            int u_value =
                ((-38 * r_sum - 74 * g_sum + 112 * b_sum + 128 * count) /
                 (256 * count)) +
                128;
            int v_value =
                ((112 * r_sum - 94 * g_sum - 18 * b_sum + 128 * count) /
                 (256 * count)) +
                128;

            target[column] = clamp_byte(u_value);
            target[column + 1] = clamp_byte(v_value);
        }
    }
}

void xgrid_rgb_to_nv12(const uint8_t *rgb, int source_width, int width,
                       int height, uint8_t *dst, int stride)
{
    xgrid_rgb_to_nv12_split(rgb, source_width, width, height, dst, stride,
                            dst + (size_t)stride * (size_t)height, stride);
}

static bool find_start_code(const uint8_t *data, size_t size, size_t from,
                            size_t *start, size_t *prefix)
{
    for (size_t i = from; i + 3 <= size; i++) {
        if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) {
            size_t length = (i > 0 && data[i - 1] == 0) ? 4 : 3;
            *start = i + 3 - length;
            *prefix = length;
            return true;
        }
    }
    return false;
}

static bool h264_annexb_extract_sps_pps(const uint8_t *data, size_t size,
                                        uint8_t **sps, size_t *sps_size,
                                        uint8_t **pps, size_t *pps_size)
{
    size_t position = 0;

    while (position < size) {
        size_t start;
        size_t prefix;
        size_t end;

        if (!find_start_code(data, size, position, &start, &prefix)) {
            break;
        }
        end = start + prefix;
        size_t next_start;
        size_t next_prefix;
        if (find_start_code(data, size, end, &next_start, &next_prefix)) {
            end = next_start;
            while (end > start + prefix && data[end - 1] == 0) {
                end--;
            }
        } else {
            end = size;
        }
        position = end;
        if (end <= start + prefix) {
            continue;
        }
        const uint8_t *nal = data + start + prefix;
        size_t nal_size = end - (start + prefix);
        int type = nal[0] & 0x1F;

        if (type == 7 && *sps == NULL) {
            *sps = g_memdup2(nal, nal_size);
            *sps_size = nal_size;
        } else if (type == 8 && *pps == NULL) {
            *pps = g_memdup2(nal, nal_size);
            *pps_size = nal_size;
        }
    }
    return *sps != NULL && *pps != NULL;
}

bool xgrid_h264_build_avcc(const uint8_t *sps, size_t sps_size,
                           const uint8_t *pps, size_t pps_size, uint8_t **avcc,
                           size_t *avcc_size, char *error, size_t error_size)
{
    GByteArray *record;

    if (sps == NULL || pps == NULL || sps_size < 4 || sps_size > 65535 ||
        pps_size == 0 || pps_size > 65535 || avcc == NULL ||
        avcc_size == NULL) {
        set_error(error, error_size,
                  "the H.264 encoder produced invalid parameter sets");
        return false;
    }

    record = g_byte_array_new();
    guint8 header[6] = {
        1, sps[1], sps[2], sps[3], 0xFC | 3, 0xE0 | 1,
    };
    guint8 sps_length[2] = { (guint8)(sps_size >> 8), (guint8)sps_size };
    guint8 pps_count = 1;
    guint8 pps_length[2] = { (guint8)(pps_size >> 8), (guint8)pps_size };

    g_byte_array_append(record, header, sizeof(header));
    g_byte_array_append(record, sps_length, sizeof(sps_length));
    g_byte_array_append(record, sps, (guint)sps_size);
    g_byte_array_append(record, &pps_count, 1);
    g_byte_array_append(record, pps_length, sizeof(pps_length));
    g_byte_array_append(record, pps, (guint)pps_size);

    *avcc_size = record->len;
    *avcc = g_byte_array_free(record, FALSE);
    return true;
}

bool xgrid_h264_annexb_to_avcc(const uint8_t *data, size_t size, uint8_t **out,
                               size_t *out_size, bool *keyframe, uint8_t **sps,
                               size_t *sps_size, uint8_t **pps,
                               size_t *pps_size, char *error, size_t error_size)
{
    GByteArray *sample;
    size_t position = 0;
    bool saw_idr = false;

    if (data == NULL || out == NULL || out_size == NULL) {
        set_error(error, error_size, "the H.264 sample is missing");
        return false;
    }

    sample = g_byte_array_new();
    while (position < size) {
        size_t start;
        size_t prefix;
        size_t end;

        if (!find_start_code(data, size, position, &start, &prefix)) {
            break;
        }
        end = start + prefix;
        size_t next_start;
        size_t next_prefix;
        if (find_start_code(data, size, end, &next_start, &next_prefix)) {
            end = next_start;
            while (end > start + prefix && data[end - 1] == 0) {
                end--;
            }
        } else {
            end = size;
        }
        position = end;
        if (end <= start + prefix) {
            continue;
        }
        const uint8_t *nal = data + start + prefix;
        size_t nal_size = end - (start + prefix);
        int type = nal[0] & 0x1F;

        if (type == 7) {
            if (sps != NULL && *sps == NULL) {
                *sps = g_memdup2(nal, nal_size);
                if (sps_size != NULL) {
                    *sps_size = nal_size;
                }
            }
            continue;
        }
        if (type == 8) {
            if (pps != NULL && *pps == NULL) {
                *pps = g_memdup2(nal, nal_size);
                if (pps_size != NULL) {
                    *pps_size = nal_size;
                }
            }
            continue;
        }
        if (type == 9) {
            continue;
        }
        if (type == 5) {
            saw_idr = true;
        }
        guint8 length[4] = {
            (guint8)(nal_size >> 24),
            (guint8)(nal_size >> 16),
            (guint8)(nal_size >> 8),
            (guint8)nal_size,
        };
        g_byte_array_append(sample, length, sizeof(length));
        g_byte_array_append(sample, nal, (guint)nal_size);
    }

    if (sample->len == 0) {
        g_byte_array_free(sample, TRUE);
        set_error(error, error_size,
                  "the encoder produced no H.264 slice for a frame");
        return false;
    }

    *out_size = sample->len;
    *out = g_byte_array_free(sample, FALSE);
    if (keyframe != NULL) {
        *keyframe = saw_idr;
    }
    return true;
}

bool xgrid_h264_avcc_from_annexb(const uint8_t *data, size_t size,
                                 uint8_t **avcc, size_t *avcc_size, char *error,
                                 size_t error_size)
{
    uint8_t *sps = NULL;
    uint8_t *pps = NULL;
    size_t sps_size = 0;
    size_t pps_size = 0;
    bool ok;

    if (data == NULL || size == 0) {
        set_error(error, error_size, "the H.264 parameter sets are missing");
        return false;
    }
    h264_annexb_extract_sps_pps(data, size, &sps, &sps_size, &pps, &pps_size);
    if (sps == NULL || pps == NULL) {
        /* The payload may already be a raw AVCDecoderConfigurationRecord. */
        if (size >= 7 && data[0] == 1) {
            *avcc = g_memdup2(data, size);
            *avcc_size = size;
            g_free(sps);
            g_free(pps);
            return true;
        }
        set_error(error, error_size,
                  "the encoder did not provide H.264 SPS/PPS headers");
        g_free(sps);
        g_free(pps);
        return false;
    }
    ok = xgrid_h264_build_avcc(sps, sps_size, pps, pps_size, avcc, avcc_size,
                               error, error_size);
    g_free(sps);
    g_free(pps);
    return ok;
}

typedef struct XGridAv1BitReader {
    const uint8_t *data;
    size_t size;
    size_t bit;
} XGridAv1BitReader;

typedef struct XGridAv1SequenceInfo {
    unsigned profile;
    unsigned level;
    unsigned tier;
    unsigned high_bitdepth;
    unsigned twelve_bit;
    unsigned monochrome;
    unsigned subsampling_x;
    unsigned subsampling_y;
    unsigned chroma_sample_position;
} XGridAv1SequenceInfo;

static bool av1_read_bits(XGridAv1BitReader *reader, unsigned count,
                          uint32_t *value)
{
    uint32_t result = 0;

    if (count > 32 || reader->bit / 8 >= reader->size ||
        count > reader->size * 8 - reader->bit) {
        return false;
    }
    for (unsigned i = 0; i < count; i++) {
        unsigned shift = 7 - (unsigned)(reader->bit & 7);
        result =
            (result << 1) | ((reader->data[reader->bit >> 3] >> shift) & 1u);
        reader->bit++;
    }
    *value = result;
    return true;
}

static bool av1_read_uvlc(XGridAv1BitReader *reader, uint64_t *value)
{
    unsigned leading = 0;
    uint32_t bit;
    uint32_t tail = 0;

    for (;;) {
        if (!av1_read_bits(reader, 1, &bit)) {
            return false;
        }
        if (bit != 0) {
            break;
        }
        leading++;
        if (leading > 31) {
            return false;
        }
    }
    if (leading == 0) {
        *value = 0;
        return true;
    }
    if (!av1_read_bits(reader, leading, &tail)) {
        return false;
    }
    *value = ((uint64_t)1 << leading) - 1 + tail;
    return true;
}

static bool av1_parse_sequence_info(const uint8_t *data, size_t size,
                                    XGridAv1SequenceInfo *info)
{
    XGridAv1BitReader reader = { data, size, 0 };
    uint32_t profile, still, reduced;
    uint32_t timing_present = 0;
    uint32_t decoder_model_present = 0;
    uint32_t initial_display_delay_present = 0;
    uint32_t decoder_delay_bits = 0;
    uint32_t level = 0;
    uint32_t tier = 0;
    uint32_t value;

    if (!av1_read_bits(&reader, 3, &profile) ||
        !av1_read_bits(&reader, 1, &still) ||
        !av1_read_bits(&reader, 1, &reduced)) {
        return false;
    }
    (void)still;

    if (reduced) {
        if (!av1_read_bits(&reader, 5, &level)) {
            return false;
        }
    } else {
        if (!av1_read_bits(&reader, 1, &timing_present)) {
            return false;
        }
        if (timing_present) {
            if (!av1_read_bits(&reader, 32, &value) ||
                !av1_read_bits(&reader, 32, &value)) {
                return false;
            }
            uint32_t equal_picture_interval;
            if (!av1_read_bits(&reader, 1, &equal_picture_interval)) {
                return false;
            }
            if (equal_picture_interval) {
                uint64_t ticks;
                if (!av1_read_uvlc(&reader, &ticks)) {
                    return false;
                }
            }
            if (!av1_read_bits(&reader, 1, &decoder_model_present)) {
                return false;
            }
            if (decoder_model_present) {
                if (!av1_read_bits(&reader, 5, &decoder_delay_bits) ||
                    !av1_read_bits(&reader, 32, &value)) {
                    return false;
                }
                decoder_delay_bits++;
                if (!av1_read_bits(&reader, 5, &value) ||
                    !av1_read_bits(&reader, 5, &value)) {
                    return false;
                }
            }
        }
        if (!av1_read_bits(&reader, 1, &initial_display_delay_present)) {
            return false;
        }
        uint32_t operating_points_cnt_minus_1;
        if (!av1_read_bits(&reader, 5, &operating_points_cnt_minus_1)) {
            return false;
        }
        for (uint32_t i = 0; i <= operating_points_cnt_minus_1; i++) {
            uint32_t operating_point_idc;
            uint32_t seq_level_idx;
            uint32_t seq_tier = 0;

            if (!av1_read_bits(&reader, 12, &operating_point_idc) ||
                !av1_read_bits(&reader, 5, &seq_level_idx)) {
                return false;
            }
            if (seq_level_idx > 7 && !av1_read_bits(&reader, 1, &seq_tier)) {
                return false;
            }
            if (i == 0) {
                level = seq_level_idx;
                tier = seq_tier;
            }
            if (decoder_model_present) {
                uint32_t model_present;
                if (!av1_read_bits(&reader, 1, &model_present)) {
                    return false;
                }
                if (model_present &&
                    (!av1_read_bits(&reader, decoder_delay_bits, &value) ||
                     !av1_read_bits(&reader, decoder_delay_bits, &value) ||
                     !av1_read_bits(&reader, 1, &value))) {
                    return false;
                }
            }
            if (initial_display_delay_present) {
                uint32_t delay_present;
                if (!av1_read_bits(&reader, 1, &delay_present)) {
                    return false;
                }
                if (delay_present && !av1_read_bits(&reader, 4, &value)) {
                    return false;
                }
            }
        }
    }

    uint32_t width_bits, height_bits;
    uint32_t max_width, max_height;
    if (!av1_read_bits(&reader, 4, &width_bits) ||
        !av1_read_bits(&reader, 4, &height_bits)) {
        return false;
    }
    width_bits++;
    height_bits++;
    if (!av1_read_bits(&reader, width_bits, &max_width) ||
        !av1_read_bits(&reader, height_bits, &max_height)) {
        return false;
    }
    (void)max_width;
    (void)max_height;

    if (!reduced) {
        uint32_t frame_id_present;
        if (!av1_read_bits(&reader, 1, &frame_id_present)) {
            return false;
        }
        if (frame_id_present && (!av1_read_bits(&reader, 4, &value) ||
                                 !av1_read_bits(&reader, 3, &value))) {
            return false;
        }
    }

    if (!av1_read_bits(&reader, 1, &value) ||
        !av1_read_bits(&reader, 1, &value) ||
        !av1_read_bits(&reader, 1, &value)) {
        return false;
    }

    if (!reduced) {
        uint32_t order_hint;
        if (!av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &order_hint)) {
            return false;
        }
        if (order_hint && (!av1_read_bits(&reader, 1, &value) ||
                           !av1_read_bits(&reader, 1, &value))) {
            return false;
        }
        uint32_t choose_screen_content_tools;
        uint32_t force_screen_content_tools = 2;
        if (!av1_read_bits(&reader, 1, &choose_screen_content_tools)) {
            return false;
        }
        if (!choose_screen_content_tools &&
            !av1_read_bits(&reader, 1, &force_screen_content_tools)) {
            return false;
        }
        if (force_screen_content_tools > 0) {
            uint32_t choose_integer_mv;
            if (!av1_read_bits(&reader, 1, &choose_integer_mv)) {
                return false;
            }
            if (!choose_integer_mv && !av1_read_bits(&reader, 1, &value)) {
                return false;
            }
        }
        if (order_hint && !av1_read_bits(&reader, 3, &value)) {
            return false;
        }
        if (!av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &value) ||
            !av1_read_bits(&reader, 1, &value)) {
            return false;
        }
    }

    uint32_t high_bitdepth;
    uint32_t twelve_bit = 0;
    uint32_t monochrome = 0;
    uint32_t color_description_present;
    if (!av1_read_bits(&reader, 1, &high_bitdepth)) {
        return false;
    }
    if (profile == 2 && high_bitdepth &&
        !av1_read_bits(&reader, 1, &twelve_bit)) {
        return false;
    }
    if (profile != 1 && !av1_read_bits(&reader, 1, &monochrome)) {
        return false;
    }
    if (!av1_read_bits(&reader, 1, &color_description_present)) {
        return false;
    }
    uint32_t primaries = 2;
    uint32_t transfer = 2;
    uint32_t matrix = 2;
    if (color_description_present && (!av1_read_bits(&reader, 8, &primaries) ||
                                      !av1_read_bits(&reader, 8, &transfer) ||
                                      !av1_read_bits(&reader, 8, &matrix))) {
        return false;
    }

    uint32_t subsampling_x = 0;
    uint32_t subsampling_y = 0;
    uint32_t chroma_sample_position = 0;
    if (monochrome) {
        if (!av1_read_bits(&reader, 1, &value)) {
            return false;
        }
        subsampling_x = 1;
        subsampling_y = 1;
    } else if (primaries == 1 && transfer == 13 && matrix == 0) {
        /* Identity matrix (sRGB): 4:4:4 with full range. */
    } else {
        if (!av1_read_bits(&reader, 1, &value)) {
            return false;
        }
        if (profile == 0) {
            subsampling_x = 1;
            subsampling_y = 1;
        } else if (profile == 1) {
            subsampling_x = 0;
            subsampling_y = 0;
        } else if (high_bitdepth) {
            if (twelve_bit) {
                if (!av1_read_bits(&reader, 1, &subsampling_x)) {
                    return false;
                }
                if (subsampling_x &&
                    !av1_read_bits(&reader, 1, &subsampling_y)) {
                    return false;
                }
            } else {
                subsampling_x = 1;
                subsampling_y = 0;
            }
        } else {
            subsampling_x = 1;
            subsampling_y = 1;
        }
        if (subsampling_x && subsampling_y &&
            !av1_read_bits(&reader, 2, &chroma_sample_position)) {
            return false;
        }
    }

    info->profile = profile;
    info->level = level;
    info->tier = tier;
    info->high_bitdepth = high_bitdepth;
    info->twelve_bit = twelve_bit;
    info->monochrome = monochrome;
    info->subsampling_x = subsampling_x;
    info->subsampling_y = subsampling_y;
    info->chroma_sample_position = chroma_sample_position;
    return true;
}

static bool av1_scan_sequence_header(const uint8_t *data, size_t size,
                                     const uint8_t **payload,
                                     size_t *payload_size)
{
    size_t pos = 0;

    while (pos < size) {
        uint8_t header = data[pos++];
        uint32_t type = (header >> 3) & 0x0F;
        bool has_size = (header & 0x02) != 0;
        size_t obu_size;

        if ((header & 0x80) != 0) {
            return false;
        }
        if ((header & 0x04) != 0) {
            if (pos >= size) {
                return false;
            }
            pos++;
        }
        if (has_size) {
            uint64_t value = 0;
            unsigned shift = 0;
            bool complete = false;

            while (pos < size && shift < 56) {
                uint8_t byte = data[pos++];

                value |= (uint64_t)(byte & 0x7F) << shift;
                if ((byte & 0x80) == 0) {
                    complete = true;
                    break;
                }
                shift += 7;
            }
            if (!complete || value > size - pos) {
                return false;
            }
            obu_size = (size_t)value;
        } else {
            obu_size = size - pos;
        }
        if (type == 1) {
            *payload = data + pos;
            *payload_size = obu_size;
            return true;
        }
        pos += obu_size;
        if (!has_size) {
            return false;
        }
    }
    return false;
}

static void av1_append_leb128(GByteArray *buffer, size_t value)
{
    do {
        uint8_t byte = (uint8_t)(value & 0x7F);

        value >>= 7;
        if (value != 0) {
            byte |= 0x80;
        }
        g_byte_array_append(buffer, &byte, 1);
    } while (value != 0);
}

bool xgrid_av1_build_av1c(const uint8_t *data, size_t size, uint8_t **config,
                          size_t *config_size, char *error, size_t error_size)
{
    XGridAv1SequenceInfo info;
    const uint8_t *payload = data;
    size_t payload_size = size;
    const uint8_t *scanned = NULL;
    size_t scanned_size = 0;
    GByteArray *record;
    uint8_t header[4];

    if (data == NULL || size == 0 || config == NULL || config_size == NULL) {
        set_error(error, error_size, "the AV1 sequence header is missing");
        return false;
    }
    *config = NULL;
    *config_size = 0;

    if (size >= 5 && data[0] == 0x81) {
        *config = g_memdup2(data, size);
        *config_size = size;
        return true;
    }

    if (av1_scan_sequence_header(data, size, &scanned, &scanned_size) &&
        av1_parse_sequence_info(scanned, scanned_size, &info)) {
        payload = scanned;
        payload_size = scanned_size;
    } else if (!av1_parse_sequence_info(data, size, &info)) {
        set_error(error, error_size,
                  "the AV1 encoder produced an invalid sequence header");
        return false;
    }

    header[0] = 0x81;
    header[1] = (uint8_t)(((info.profile & 0x07) << 5) | (info.level & 0x1F));
    header[2] =
        (uint8_t)((info.tier ? 0x80 : 0) | (info.high_bitdepth ? 0x40 : 0) |
                  (info.twelve_bit ? 0x20 : 0) | (info.monochrome ? 0x10 : 0) |
                  (info.subsampling_x ? 0x08 : 0) |
                  (info.subsampling_y ? 0x04 : 0) |
                  (info.chroma_sample_position & 0x03));
    header[3] = 0x00;

    record = g_byte_array_new();
    g_byte_array_append(record, header, sizeof(header));
    {
        uint8_t obu_header = 0x0A; /* OBU_SEQUENCE_HEADER | has_size_field */

        g_byte_array_append(record, &obu_header, 1);
        av1_append_leb128(record, payload_size);
        g_byte_array_append(record, payload, (guint)payload_size);
    }
    *config_size = record->len;
    *config = g_byte_array_free(record, FALSE);
    return true;
}
