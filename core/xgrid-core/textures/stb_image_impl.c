/*
 * Single translation unit for the vendored stb_image PNG decoder used by the
 * shared texture pack loader.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#define STB_IMAGE_IMPLEMENTATION
#define STBI_ONLY_PNG
#define STBI_NO_STDIO
#define STBI_FAILURE_USERMSG
#include "stb_image.h"
