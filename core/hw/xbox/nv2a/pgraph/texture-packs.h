/*
 * XGrid texture pack identity for the NV2A renderers.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#ifndef HW_XBOX_NV2A_PGRAPH_TEXTURE_PACKS_H
#define HW_XBOX_NV2A_PGRAPH_TEXTURE_PACKS_H

#include "hw/xbox/nv2a/pgraph/texture.h"
#include "xgrid-core/textures/xgrid-texture-packs.h"

/*
 * Canonical RGBA identity of a 2D swizzled guest texture's first level, its
 * optional PNG dump, and the replacement selected by the active packs.
 * Returns 0 (and leaves *override_image NULL) when texture packs and dumping
 * are inactive or the texture cannot be represented as canonical RGBA.
 */
uint64_t pgraph_texture_pack_identity(const TextureShape *shape,
                                      const uint8_t *texture_data,
                                      const uint8_t *palette_data,
                                      size_t palette_length,
                                      const XGridTextureImage **override_image);

#endif
