/*
 * QEMU Mixing engine header
 *
 * Copyright (c) 2004-2005 Vassili Karpov (malc)
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in
 * all copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 * THE SOFTWARE.
 */

#ifndef QEMU_MIXENG_H
#define QEMU_MIXENG_H

#define MIXENG_MAX_CHANNELS 6

/*
 * Layouts the mixing engine carries: mono, stereo and 5.1 (FL FR C LFE BL BR).
 * A stereo or mono stream leaves the unused channels zero.
 */
static inline int mixeng_channel_layout_index(int nchannels)
{
    return nchannels == 6 ? 2 : nchannels == 2 ? 1 : 0;
}

#ifdef FLOAT_MIXENG
typedef float mixeng_real;
struct mixeng_volume {
    int mute;
    union {
        struct { mixeng_real l, r; };
        mixeng_real v[MIXENG_MAX_CHANNELS];
    };
};
struct st_sample {
    union {
        struct { mixeng_real l, r; };
        mixeng_real ch[MIXENG_MAX_CHANNELS];
    };
};
#else
struct mixeng_volume {
    int mute;
    union {
        struct { int64_t l, r; };
        int64_t v[MIXENG_MAX_CHANNELS];
    };
};
struct st_sample {
    union {
        struct { int64_t l, r; };
        int64_t ch[MIXENG_MAX_CHANNELS];
    };
};
#endif

typedef void (t_sample) (struct st_sample *dst, const void *src, int samples);
typedef void (f_sample) (void *dst, const struct st_sample *src, int samples);

/* indices: [layout: mono/stereo/5.1][signed][swap endianness][8, 16 or 32-bits] */
extern t_sample *mixeng_conv[3][2][2][3];
extern f_sample *mixeng_clip[3][2][2][3];

/* indices: [layout: mono/stereo/5.1][swap endianness] */
extern t_sample *mixeng_conv_float[3][2];
extern f_sample *mixeng_clip_float[3][2];

void *st_rate_start (int inrate, int outrate);
void st_rate_flow(void *opaque, st_sample *ibuf, st_sample *obuf,
                  size_t *isamp, size_t *osamp);
void st_rate_flow_mix(void *opaque, st_sample *ibuf, st_sample *obuf,
                      size_t *isamp, size_t *osamp);
void st_rate_stop (void *opaque);
uint32_t st_rate_frames_out(void *opaque, uint32_t frames_in);
uint32_t st_rate_frames_in(void *opaque, uint32_t frames_out);
void mixeng_clear (struct st_sample *buf, int len);
void mixeng_volume (struct st_sample *buf, int len, struct mixeng_volume *vol,
                    int channels);

#endif /* QEMU_MIXENG_H */
