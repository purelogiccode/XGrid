/*
 * XGrid host input contract.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "xgrid-core/input/xgrid-host-input.h"
#include "xgrid-core/input/xgrid-input.h"

static const XGridHostInputSource *host_input_source;

void xgrid_host_input_set_source(const XGridHostInputSource *source)
{
    host_input_source = source;
}

bool xgrid_host_input_read_fallback(void *opaque, int pad, XGridHostPad *out)
{
    if (out == NULL || pad < 0) {
        return false;
    }

    return host_input_source != NULL && host_input_source->read != NULL &&
           host_input_source->read(opaque, pad, out);
}

bool xgrid_host_input_read(void *opaque, int pad, XGridHostPad *out)
{
    if (out == NULL || pad < 0) {
        return false;
    }

    if (xgrid_input_enabled() &&
        xgrid_input_read(pad, &out->buttons, &out->lstick_x, &out->lstick_y,
                         &out->rstick_x, &out->rstick_y, &out->left_trigger,
                         &out->right_trigger)) {
        return true;
    }

    return xgrid_host_input_read_fallback(opaque, pad, out);
}

void xgrid_host_input_rumble(void *opaque, int pad, uint16_t left,
                             uint16_t right)
{
    if (xgrid_input_enabled()) {
        xgrid_input_write_rumble(pad, left, right);
        return;
    }

    if (host_input_source != NULL && host_input_source->rumble != NULL) {
        host_input_source->rumble(opaque, pad, left, right);
    }
}

const char *xgrid_host_input_source_name(void)
{
    if (xgrid_input_enabled()) {
        return "shared";
    }
    return host_input_source != NULL ? host_input_source->name : "none";
}
