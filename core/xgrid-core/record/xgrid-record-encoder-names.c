/*
 * XGrid recording encoder preference names.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include <string.h>

#include "xgrid-record-encoder.h"

static const struct {
    const char *name;
    XGridRecordEncoderPreference preference;
} preference_names[] = {
    { "auto", XGRID_RECORD_ENCODER_AUTO },
    { "hardware", XGRID_RECORD_ENCODER_HARDWARE },
    { "software", XGRID_RECORD_ENCODER_SOFTWARE },
    { "x264", XGRID_RECORD_ENCODER_SOFTWARE },
    { "nvenc", XGRID_RECORD_ENCODER_NVENC },
    { "amf", XGRID_RECORD_ENCODER_AMF },
    { "qsv", XGRID_RECORD_ENCODER_QSV },
    { "videotoolbox", XGRID_RECORD_ENCODER_VIDEOTOOLBOX },
    { "av1", XGRID_RECORD_ENCODER_AV1 },
};

bool xgrid_record_encoder_parse(const char *name,
                                XGridRecordEncoderPreference *preference)
{
    if (name == NULL || preference == NULL || name[0] == '\0') {
        return false;
    }
    for (size_t i = 0; i < G_N_ELEMENTS(preference_names); i++) {
        if (g_ascii_strcasecmp(name, preference_names[i].name) == 0) {
            *preference = preference_names[i].preference;
            return true;
        }
    }
    return false;
}

const char *
xgrid_record_encoder_preference_name(XGridRecordEncoderPreference preference)
{
    for (size_t i = 0; i < G_N_ELEMENTS(preference_names); i++) {
        if (preference_names[i].preference == preference) {
            return preference_names[i].name;
        }
    }
    return "auto";
}
