/*
 * Minimal MP4 writer for x264 H.264 samples.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "xgrid-mp4.h"

#ifdef _WIN32
#define mp4_ftell _ftelli64
#define mp4_fseek _fseeki64
#else
#define mp4_ftell ftello
#define mp4_fseek fseeko
#endif

typedef struct XGridMp4SampleInfo {
    uint32_t size;
    bool keyframe;
} XGridMp4SampleInfo;

/* Recordings can contain game audio and video; keep them owner-only. */
static FILE *mp4_open_private(const char *path)
{
    int fd = qemu_open_old(path, O_WRONLY | O_CREAT | O_TRUNC | O_BINARY, 0600);
    if (fd < 0) {
        return NULL;
    }

    FILE *file = fdopen(fd, "wb");
    if (file == NULL) {
        close(fd);
    }
    return file;
}

typedef struct XGridMp4AudioChunk {
    uint32_t frames;
    uint32_t size;
    uint64_t offset;
} XGridMp4AudioChunk;

#define XGRID_MP4_AUDIO_RATE 48000
#define XGRID_MP4_AUDIO_CHANNELS 2

struct XGridMp4Writer {
    FILE *file;
    int width;
    int height;
    int fps;
    XGridMp4Codec codec;
    uint8_t *avcc;
    size_t avcc_size;
    int64_t mdat_size_pos;
    uint64_t mdat_data_start;
    uint64_t mdat_data_size;
    GArray *samples;
    GArray *audio_chunks;
    uint32_t audio_frames;
    bool failed;
};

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

static void put_u8(GByteArray *buffer, uint8_t value)
{
    g_byte_array_append(buffer, &value, 1);
}

static void put_u16(GByteArray *buffer, uint16_t value)
{
    uint8_t bytes[2] = {
        (uint8_t)(value >> 8),
        (uint8_t)value,
    };
    g_byte_array_append(buffer, bytes, sizeof(bytes));
}

static void put_u32(GByteArray *buffer, uint32_t value)
{
    uint8_t bytes[4] = {
        (uint8_t)(value >> 24),
        (uint8_t)(value >> 16),
        (uint8_t)(value >> 8),
        (uint8_t)value,
    };
    g_byte_array_append(buffer, bytes, sizeof(bytes));
}

static void put_u64(GByteArray *buffer, uint64_t value)
{
    uint8_t bytes[8] = {
        (uint8_t)(value >> 56), (uint8_t)(value >> 48), (uint8_t)(value >> 40),
        (uint8_t)(value >> 32), (uint8_t)(value >> 24), (uint8_t)(value >> 16),
        (uint8_t)(value >> 8),  (uint8_t)value,
    };
    g_byte_array_append(buffer, bytes, sizeof(bytes));
}

static guint box_begin(GByteArray *buffer, const char *type)
{
    guint offset = buffer->len;

    put_u32(buffer, 0);
    g_byte_array_append(buffer, (const guint8 *)type, 4);
    return offset;
}

static void box_end(GByteArray *buffer, guint offset)
{
    guint32 size = buffer->len - offset;

    buffer->data[offset + 0] = (uint8_t)(size >> 24);
    buffer->data[offset + 1] = (uint8_t)(size >> 16);
    buffer->data[offset + 2] = (uint8_t)(size >> 8);
    buffer->data[offset + 3] = (uint8_t)size;
}

static guint full_box_begin(GByteArray *buffer, const char *type,
                            uint8_t version, uint32_t flags)
{
    guint offset = box_begin(buffer, type);

    put_u8(buffer, version);
    put_u8(buffer, (uint8_t)(flags >> 16));
    put_u8(buffer, (uint8_t)(flags >> 8));
    put_u8(buffer, (uint8_t)flags);
    return offset;
}

static void put_matrix(GByteArray *buffer)
{
    put_u32(buffer, 0x00010000);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0x00010000);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0x40000000);
}

static uint32_t duration_ms(size_t sample_count, int fps)
{
    uint64_t duration = (uint64_t)sample_count * 1000u;

    if (fps <= 0) {
        return 0;
    }

    duration = (duration + (uint64_t)fps / 2) / (uint64_t)fps;
    return duration > UINT32_MAX ? UINT32_MAX : (uint32_t)duration;
}

static void write_ftyp(GByteArray *buffer, XGridMp4Codec codec)
{
    guint box = box_begin(buffer, "ftyp");

    put_u32(buffer, 0x69736F6D); /* isom */
    put_u32(buffer, 0x00000200);
    put_u32(buffer, 0x69736F6D); /* isom */
    put_u32(buffer, 0x69736F32); /* iso2 */
    put_u32(buffer, codec == XGRID_MP4_CODEC_AV1 ? 0x61763031 : 0x61766331);
    put_u32(buffer, 0x6D703431); /* mp41 */
    box_end(buffer, box);
}

static void write_avc1(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint avc1 = box_begin(buffer, "avc1");
    uint8_t compressor[32] = { 0 };

    compressor[0] = 4;
    memcpy(compressor + 1, "x264", 4);

    g_byte_array_append(buffer, (const guint8 *)"\0\0\0\0\0\0", 6);
    put_u16(buffer, 1);
    g_byte_array_append(buffer,
                        (const guint8 *)"\0\0\0\0\0\0\0\0"
                                        "\0\0\0\0\0\0\0\0",
                        16);
    put_u16(buffer, (uint16_t)writer->width);
    put_u16(buffer, (uint16_t)writer->height);
    put_u32(buffer, 0x00480000);
    put_u32(buffer, 0x00480000);
    put_u32(buffer, 0);
    put_u16(buffer, 1);
    g_byte_array_append(buffer, compressor, sizeof(compressor));
    put_u16(buffer, 0x0018);
    put_u16(buffer, 0xFFFF);

    guint avcc = box_begin(buffer, "avcC");
    g_byte_array_append(buffer, writer->avcc, (guint)writer->avcc_size);
    box_end(buffer, avcc);

    box_end(buffer, avc1);
}

static void write_av01(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint av01 = box_begin(buffer, "av01");
    uint8_t compressor[32] = { 0 };

    compressor[0] = 8;
    memcpy(compressor + 1, "XGrid AV1", 8);

    g_byte_array_append(buffer, (const guint8 *)"\0\0\0\0\0\0", 6);
    put_u16(buffer, 1);
    g_byte_array_append(buffer,
                        (const guint8 *)"\0\0\0\0\0\0\0\0"
                                        "\0\0\0\0\0\0\0\0",
                        16);
    put_u16(buffer, (uint16_t)writer->width);
    put_u16(buffer, (uint16_t)writer->height);
    put_u32(buffer, 0x00480000);
    put_u32(buffer, 0x00480000);
    put_u32(buffer, 0);
    put_u16(buffer, 1);
    g_byte_array_append(buffer, compressor, sizeof(compressor));
    put_u16(buffer, 0x0018);
    put_u16(buffer, 0xFFFF);

    guint av1c = box_begin(buffer, "av1C");
    g_byte_array_append(buffer, writer->avcc, (guint)writer->avcc_size);
    box_end(buffer, av1c);

    box_end(buffer, av01);
}

static void write_stbl(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint stbl = box_begin(buffer, "stbl");
    guint32 sample_count = writer->samples->len;
    guint32 key_count = 0;

    for (guint i = 0; i < writer->samples->len; i++) {
        const XGridMp4SampleInfo *sample =
            &g_array_index(writer->samples, XGridMp4SampleInfo, i);
        if (sample->keyframe) {
            key_count++;
        }
    }

    guint stsd = full_box_begin(buffer, "stsd", 0, 0);
    put_u32(buffer, 1);
    if (writer->codec == XGRID_MP4_CODEC_AV1) {
        write_av01(buffer, writer);
    } else {
        write_avc1(buffer, writer);
    }
    box_end(buffer, stsd);

    guint stts = full_box_begin(buffer, "stts", 0, 0);
    put_u32(buffer, sample_count > 0 ? 1 : 0);
    if (sample_count > 0) {
        put_u32(buffer, sample_count);
        put_u32(buffer, 1);
    }
    box_end(buffer, stts);

    if (key_count > 0 && key_count < sample_count) {
        guint stss = full_box_begin(buffer, "stss", 0, 0);
        put_u32(buffer, key_count);
        for (guint i = 0; i < writer->samples->len; i++) {
            const XGridMp4SampleInfo *sample =
                &g_array_index(writer->samples, XGridMp4SampleInfo, i);
            if (sample->keyframe) {
                put_u32(buffer, i + 1);
            }
        }
        box_end(buffer, stss);
    }

    guint stsc = full_box_begin(buffer, "stsc", 0, 0);
    put_u32(buffer, sample_count > 0 ? 1 : 0);
    if (sample_count > 0) {
        put_u32(buffer, 1);
        put_u32(buffer, sample_count);
        put_u32(buffer, 1);
    }
    box_end(buffer, stsc);

    guint stsz = full_box_begin(buffer, "stsz", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, sample_count);
    for (guint i = 0; i < writer->samples->len; i++) {
        const XGridMp4SampleInfo *sample =
            &g_array_index(writer->samples, XGridMp4SampleInfo, i);
        put_u32(buffer, sample->size);
    }
    box_end(buffer, stsz);

    guint co64 = full_box_begin(buffer, "co64", 0, 0);
    put_u32(buffer, sample_count > 0 ? 1 : 0);
    if (sample_count > 0) {
        put_u64(buffer, writer->mdat_data_start);
    }
    box_end(buffer, co64);

    box_end(buffer, stbl);
}

static void write_minf(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint minf = box_begin(buffer, "minf");

    guint vmhd = full_box_begin(buffer, "vmhd", 0, 1);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    box_end(buffer, vmhd);

    guint dinf = box_begin(buffer, "dinf");
    guint dref = full_box_begin(buffer, "dref", 0, 0);
    put_u32(buffer, 1);
    guint url = full_box_begin(buffer, "url ", 0, 1);
    box_end(buffer, url);
    box_end(buffer, dref);
    box_end(buffer, dinf);

    write_stbl(buffer, writer);
    box_end(buffer, minf);
}

static void write_mdia(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint mdia = box_begin(buffer, "mdia");
    uint32_t sample_count = writer->samples->len;

    guint mdhd = full_box_begin(buffer, "mdhd", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, (uint32_t)writer->fps);
    put_u32(buffer, sample_count);
    put_u16(buffer, 0x55C4);
    put_u16(buffer, 0);
    box_end(buffer, mdhd);

    guint hdlr = full_box_begin(buffer, "hdlr", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0x76696465); /* vide */
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    static const uint8_t name[] = "VideoHandler";
    g_byte_array_append(buffer, name, sizeof(name));
    box_end(buffer, hdlr);

    write_minf(buffer, writer);
    box_end(buffer, mdia);
}

static void write_trak(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint trak = box_begin(buffer, "trak");
    uint32_t duration = duration_ms(writer->samples->len, writer->fps);

    guint tkhd = full_box_begin(buffer, "tkhd", 0, 3);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 1);
    put_u32(buffer, 0);
    put_u32(buffer, duration);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_matrix(buffer);
    put_u32(buffer, (uint32_t)writer->width << 16);
    put_u32(buffer, (uint32_t)writer->height << 16);
    box_end(buffer, tkhd);

    write_mdia(buffer, writer);
    box_end(buffer, trak);
}

static uint32_t audio_duration_ms(uint32_t frames)
{
    uint64_t duration = (uint64_t)frames * 1000u;

    duration = (duration + XGRID_MP4_AUDIO_RATE / 2) / XGRID_MP4_AUDIO_RATE;
    return duration > UINT32_MAX ? UINT32_MAX : (uint32_t)duration;
}

static void write_audio_stbl(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint stbl = box_begin(buffer, "stbl");
    guint stsd = full_box_begin(buffer, "stsd", 0, 0);
    put_u32(buffer, 1);
    {
        guint sowt = box_begin(buffer, "sowt");
        g_byte_array_append(buffer, (const guint8 *)"\0\0\0\0\0\0", 6);
        put_u16(buffer, 1);
        put_u16(buffer, 0);
        put_u16(buffer, 0);
        put_u32(buffer, 0);
        put_u16(buffer, XGRID_MP4_AUDIO_CHANNELS);
        put_u16(buffer, 16);
        put_u16(buffer, 0);
        put_u16(buffer, 0);
        put_u32(buffer, (uint32_t)XGRID_MP4_AUDIO_RATE << 16);
        box_end(buffer, sowt);
    }
    box_end(buffer, stsd);

    guint stts = full_box_begin(buffer, "stts", 0, 0);
    put_u32(buffer, writer->audio_frames > 0 ? 1 : 0);
    if (writer->audio_frames > 0) {
        put_u32(buffer, writer->audio_frames);
        put_u32(buffer, 1);
    }
    box_end(buffer, stts);

    guint stsc = full_box_begin(buffer, "stsc", 0, 0);
    put_u32(buffer, writer->audio_chunks->len);
    for (guint i = 0; i < writer->audio_chunks->len; i++) {
        const XGridMp4AudioChunk *chunk =
            &g_array_index(writer->audio_chunks, XGridMp4AudioChunk, i);
        put_u32(buffer, i + 1);
        put_u32(buffer, chunk->frames);
        put_u32(buffer, 1);
    }
    box_end(buffer, stsc);

    guint stsz = full_box_begin(buffer, "stsz", 0, 0);
    put_u32(buffer, 4);
    put_u32(buffer, writer->audio_frames);
    box_end(buffer, stsz);

    guint co64 = full_box_begin(buffer, "co64", 0, 0);
    put_u32(buffer, writer->audio_chunks->len);
    for (guint i = 0; i < writer->audio_chunks->len; i++) {
        const XGridMp4AudioChunk *chunk =
            &g_array_index(writer->audio_chunks, XGridMp4AudioChunk, i);
        put_u64(buffer, chunk->offset);
    }
    box_end(buffer, co64);

    box_end(buffer, stbl);
}

static void write_audio_minf(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint minf = box_begin(buffer, "minf");

    guint smhd = full_box_begin(buffer, "smhd", 0, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    box_end(buffer, smhd);

    guint dinf = box_begin(buffer, "dinf");
    guint dref = full_box_begin(buffer, "dref", 0, 0);
    put_u32(buffer, 1);
    guint url = full_box_begin(buffer, "url ", 0, 1);
    box_end(buffer, url);
    box_end(buffer, dref);
    box_end(buffer, dinf);

    write_audio_stbl(buffer, writer);
    box_end(buffer, minf);
}

static void write_audio_trak(GByteArray *buffer, const XGridMp4Writer *writer)
{
    uint32_t duration = audio_duration_ms(writer->audio_frames);
    guint trak = box_begin(buffer, "trak");

    guint tkhd = full_box_begin(buffer, "tkhd", 0, 3);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 2);
    put_u32(buffer, 0);
    put_u32(buffer, duration);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0);
    put_u16(buffer, 0x0100);
    put_u16(buffer, 0);
    put_matrix(buffer);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    box_end(buffer, tkhd);

    guint mdia = box_begin(buffer, "mdia");
    guint mdhd = full_box_begin(buffer, "mdhd", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, XGRID_MP4_AUDIO_RATE);
    put_u32(buffer, writer->audio_frames);
    put_u16(buffer, 0x55C4);
    put_u16(buffer, 0);
    box_end(buffer, mdhd);

    guint hdlr = full_box_begin(buffer, "hdlr", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0x736F756E); /* soun */
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    static const uint8_t name[] = "SoundHandler";
    g_byte_array_append(buffer, name, sizeof(name));
    box_end(buffer, hdlr);

    write_audio_minf(buffer, writer);
    box_end(buffer, mdia);
    box_end(buffer, trak);
}

static void write_moov(GByteArray *buffer, const XGridMp4Writer *writer)
{
    guint moov = box_begin(buffer, "moov");
    uint32_t duration = duration_ms(writer->samples->len, writer->fps);
    uint32_t audio_ms = audio_duration_ms(writer->audio_frames);

    if (audio_ms > duration) {
        duration = audio_ms;
    }

    guint mvhd = full_box_begin(buffer, "mvhd", 0, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 1000);
    put_u32(buffer, duration);
    put_u32(buffer, 0x00010000);
    put_u16(buffer, 0x0100);
    put_u16(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_matrix(buffer);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, 0);
    put_u32(buffer, writer->audio_frames > 0 ? 3 : 2);
    box_end(buffer, mvhd);

    write_trak(buffer, writer);
    if (writer->audio_frames > 0)
    {
        write_audio_trak(buffer, writer);
    }
    box_end(buffer, moov);
}

XGridMp4Writer *xgrid_mp4_writer_open(const char *path, int width, int height,
                                      int fps, XGridMp4Codec codec,
                                      const uint8_t *avcc, size_t avcc_size,
                                      char *error, size_t error_size)
{
    GByteArray *header = NULL;
    XGridMp4Writer *writer = NULL;
    uint8_t mdat_header[8] = { 0, 0, 0, 1, 'm', 'd', 'a', 't' };
    uint64_t zero = 0;

    if (path == NULL || path[0] == '\0' || width <= 0 || height <= 0 ||
        fps <= 0 || avcc == NULL || avcc_size == 0 ||
        (codec != XGRID_MP4_CODEC_H264 && codec != XGRID_MP4_CODEC_AV1)) {
        set_error(error, error_size, "invalid MP4 writer parameters");
        return NULL;
    }

    writer = g_new0(XGridMp4Writer, 1);
    writer->width = width;
    writer->height = height;
    writer->fps = fps;
    writer->codec = codec;
    writer->avcc = g_memdup2(avcc, avcc_size);
    writer->avcc_size = avcc_size;
    writer->samples = g_array_new(FALSE, FALSE, sizeof(XGridMp4SampleInfo));
    writer->audio_chunks =
        g_array_new(FALSE, FALSE, sizeof(XGridMp4AudioChunk));
    writer->file = mp4_open_private(path);
    if (writer->file == NULL) {
        set_error(error, error_size, "could not open %s for writing", path);
        goto fail;
    }

    header = g_byte_array_new();
    write_ftyp(header, codec);
    if (fwrite(header->data, 1, header->len, writer->file) != header->len) {
        set_error(error, error_size, "could not write the MP4 header");
        goto fail;
    }
    g_byte_array_free(header, TRUE);
    header = NULL;

    if (fwrite(mdat_header, 1, sizeof(mdat_header), writer->file) !=
        sizeof(mdat_header)) {
        set_error(error, error_size, "could not write the MP4 media header");
        goto fail;
    }

    writer->mdat_size_pos = mp4_ftell(writer->file);
    if (writer->mdat_size_pos < 0 ||
        fwrite(&zero, 1, sizeof(zero), writer->file) != sizeof(zero)) {
        set_error(error, error_size, "could not write the MP4 media header");
        goto fail;
    }

    writer->mdat_data_start = (uint64_t)mp4_ftell(writer->file);
    return writer;

fail:
    if (header != NULL) {
        g_byte_array_free(header, TRUE);
    }
    if (writer != NULL) {
        if (writer->file != NULL) {
            fclose(writer->file);
        }
        g_free(writer->avcc);
        g_array_free(writer->samples, TRUE);
        g_array_free(writer->audio_chunks, TRUE);
        g_free(writer);
    }
    remove(path);
    return NULL;
}

bool xgrid_mp4_writer_add(XGridMp4Writer *writer, const uint8_t *data,
                          size_t size, bool keyframe, char *error,
                          size_t error_size)
{
    XGridMp4SampleInfo sample;

    if (writer == NULL || writer->failed) {
        set_error(error, error_size, "the MP4 writer is not open");
        return false;
    }
    if (size == 0) {
        return true;
    }
    if (size > UINT32_MAX || data == NULL) {
        set_error(error, error_size, "the encoded sample is too large");
        return false;
    }

    if (fwrite(data, 1, size, writer->file) != size) {
        writer->failed = true;
        set_error(error, error_size, "could not write the encoded sample");
        return false;
    }

    sample.size = (uint32_t)size;
    sample.keyframe = keyframe;
    g_array_append_val(writer->samples, sample);
    writer->mdat_data_size += size;
    return true;
}

bool xgrid_mp4_writer_add_audio(XGridMp4Writer *writer,
                                const int16_t *samples, size_t frames,
                                char *error, size_t error_size)
{
    XGridMp4AudioChunk chunk;
    size_t size;
    int64_t offset;

    if (writer == NULL || writer->failed) {
        set_error(error, error_size, "the MP4 writer is not open");
        return false;
    }
    if (frames == 0) {
        return true;
    }
    if (samples == NULL || frames > UINT32_MAX / 4 ||
        writer->audio_frames > UINT32_MAX - frames) {
        set_error(error, error_size, "the audio chunk is too large");
        return false;
    }

    size = frames * 4;
    offset = mp4_ftell(writer->file);
    if (offset < 0 || fwrite(samples, 1, size, writer->file) != size) {
        writer->failed = true;
        set_error(error, error_size, "could not write the audio samples");
        return false;
    }

    chunk.frames = (uint32_t)frames;
    chunk.size = (uint32_t)size;
    chunk.offset = (uint64_t)offset;
    g_array_append_val(writer->audio_chunks, chunk);
    writer->audio_frames += (uint32_t)frames;
    writer->mdat_data_size += size;
    return true;
}

bool xgrid_mp4_writer_close(XGridMp4Writer *writer, char *error,
                            size_t error_size)
{
    GByteArray *moov;
    uint64_t mdat_size;
    bool ok;

    if (writer == NULL) {
        set_error(error, error_size, "the MP4 writer is not open");
        return false;
    }

    ok = !writer->failed;

    if (!writer->failed) {
        uint8_t mdat_size_bytes[8];
        mdat_size = 16u + writer->mdat_data_size;
        for (int i = 0; i < 8; i++) {
            mdat_size_bytes[i] = (uint8_t)(mdat_size >> (56 - i * 8));
        }
        if (mp4_fseek(writer->file, writer->mdat_size_pos, SEEK_SET) != 0 ||
            fwrite(mdat_size_bytes, 1, sizeof(mdat_size_bytes), writer->file) !=
                sizeof(mdat_size_bytes) ||
            mp4_fseek(writer->file, 0, SEEK_END) != 0) {
            set_error(error, error_size,
                      "could not finalize the MP4 media box");
            ok = false;
        }
    }

    if (ok && !writer->failed) {
        moov = g_byte_array_new();
        write_moov(moov, writer);
        if (fwrite(moov->data, 1, moov->len, writer->file) != moov->len) {
            set_error(error, error_size, "could not write the MP4 index");
            ok = false;
        }
        g_byte_array_free(moov, TRUE);
    }

    if (fflush(writer->file) != 0 && ok) {
        set_error(error, error_size, "could not flush the MP4 file");
        ok = false;
    }
    if (fclose(writer->file) != 0 && ok) {
        set_error(error, error_size, "could not close the MP4 file");
        ok = false;
    }
    writer->file = NULL;

    g_free(writer->avcc);
    g_array_free(writer->samples, TRUE);
    g_array_free(writer->audio_chunks, TRUE);
    g_free(writer);
    return ok;
}

bool xgrid_mp4_write_file(const char *path, int width, int height, int fps,
                          XGridMp4Codec codec, const uint8_t *avcc,
                          size_t avcc_size, const XGridMp4Sample *samples,
                          size_t count, const int16_t *audio,
                          size_t audio_frames, char *error,
                          size_t error_size)
{
    XGridMp4Writer *writer;

    if (samples == NULL || count == 0) {
        set_error(error, error_size, "there are no encoded frames to write");
        return false;
    }
    if (audio_frames > 0 && audio == NULL) {
        set_error(error, error_size, "the audio buffer is missing");
        return false;
    }

    writer = xgrid_mp4_writer_open(path, width, height, fps, codec, avcc,
                                   avcc_size, error, error_size);
    if (writer == NULL) {
        return false;
    }

    for (size_t i = 0; i < count; i++) {
        if (!xgrid_mp4_writer_add(writer, samples[i].data, samples[i].size,
                                  samples[i].keyframe, error, error_size)) {
            (void)xgrid_mp4_writer_close(writer, error, error_size);
            return false;
        }
    }

    for (size_t offset = 0; offset < audio_frames;
         offset += XGRID_MP4_AUDIO_RATE) {
        size_t chunk = MIN((size_t)XGRID_MP4_AUDIO_RATE,
                           audio_frames - offset);
        if (!xgrid_mp4_writer_add_audio(writer, audio + offset * 2, chunk,
                                        error, error_size)) {
            (void)xgrid_mp4_writer_close(writer, error, error_size);
            return false;
        }
    }

    return xgrid_mp4_writer_close(writer, error, error_size);
}
