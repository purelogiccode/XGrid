/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - presentation
 * filter mapping to xbased's built-in presenter filters.
 *
 * The shell selects the same presentation filter ids as the primary core
 * (XGRID_FILTER_*); Core2 maps them to its Vulkan presenter's upscaling and
 * CRT look parameters. Dependency-free so XGridCore2HostTests covers the
 * table without a GPU.
 */
#ifndef XGRID2_FILTER_H
#define XGRID2_FILTER_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct Xgrid2PresentFilter {
    /* Matches NC_UPSCALE_*: 0 bilinear, 1 FSR, 2 nearest, 3 integer,
       4 sharp bilinear, 5 bicubic, 6 lanczos, 7 scale2x, 8 CAS. */
    int base_upscale;
    /* 0 off, 1 soft scanlines, 2 TV, 3 arcade monitor. */
    int crt_kind;
    /* 0 aperture grille, 1 staggered slot mask, 2 shadow-mask dots. */
    int crt_mask;
    /* Scanlines, mask strength, curvature (0..0.1), darker corners. */
    float crt_look[4];
} Xgrid2PresentFilter;

/*
 * Maps an XGRID_FILTER_* id to Core2's presenter parameters. Returns false for
 * an id Core2's presenter does not implement.
 */
bool xgrid2_filter_map(int filter, Xgrid2PresentFilter *out);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_FILTER_H */
