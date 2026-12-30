/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - presentation
 * filter mapping to xbased's built-in presenter filters.
 */
#include "xgrid2_filter.h"

#include "xgrid-core/display/xgrid-display.h"

#include <string.h>

static void set_look(Xgrid2PresentFilter *out, float scan, float mask,
                     float curve, float corners)
{
    out->crt_look[0] = scan;
    out->crt_look[1] = mask;
    out->crt_look[2] = curve;
    out->crt_look[3] = corners;
}

bool xgrid2_filter_map(int filter, Xgrid2PresentFilter *out)
{
    if (out == NULL) {
        return false;
    }
    Xgrid2PresentFilter mapped;
    memset(&mapped, 0, sizeof(mapped));
    switch (filter) {
    case XGRID_FILTER_NEAREST:
        mapped.base_upscale = 2; /* NC_UPSCALE_NEAREST */
        break;
    case XGRID_FILTER_BILINEAR:
        mapped.base_upscale = 0; /* NC_UPSCALE_BILINEAR */
        break;
    case XGRID_FILTER_SCANLINE:
        mapped.base_upscale = 0;
        mapped.crt_kind = 1; /* soft scanlines */
        set_look(&mapped, 0.30f, 0.00f, 0.00f, 0.00f);
        break;
    case XGRID_FILTER_CRT:
        mapped.base_upscale = 0;
        mapped.crt_kind = 2; /* TV beam and aperture grille */
        set_look(&mapped, 0.50f, 0.18f, 0.00f, 0.00f);
        break;
    case XGRID_FILTER_CRT_CURVED:
        mapped.base_upscale = 0;
        mapped.crt_kind = 2;
        set_look(&mapped, 0.50f, 0.18f, 0.035f, 1.00f);
        break;
    case XGRID_FILTER_CRT_SLOT:
        mapped.base_upscale = 0;
        mapped.crt_kind = 3; /* arcade monitor beam */
        mapped.crt_mask = 1; /* staggered slot mask */
        set_look(&mapped, 0.65f, 0.22f, 0.00f, 0.00f);
        break;
    case XGRID_FILTER_CRT_SHADOW:
        mapped.base_upscale = 0;
        mapped.crt_kind = 3;
        mapped.crt_mask = 2; /* shadow-mask dot triad */
        set_look(&mapped, 0.65f, 0.22f, 0.00f, 0.00f);
        break;
    /* The additional upscale filters are selected by base_upscale alone. */
    case XGRID_FILTER_SHARP_BILINEAR:
        mapped.base_upscale = 4; /* NC_UPSCALE_SHARP_BILINEAR */
        break;
    case XGRID_FILTER_BICUBIC:
        mapped.base_upscale = 5; /* NC_UPSCALE_BICUBIC */
        break;
    case XGRID_FILTER_LANCZOS:
        mapped.base_upscale = 6; /* NC_UPSCALE_LANCZOS */
        break;
    case XGRID_FILTER_SCALE2X:
        mapped.base_upscale = 7; /* NC_UPSCALE_SCALE2X */
        break;
    case XGRID_FILTER_CAS:
        mapped.base_upscale = 8; /* NC_UPSCALE_CAS */
        break;
    case XGRID_FILTER_FSR:
        mapped.base_upscale = 1; /* NC_UPSCALE_FSR */
        break;
    default:
        return false;
    }
    *out = mapped;
    return true;
}
